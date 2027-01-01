using System.ComponentModel;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.Extensions.Logging;
using Cove.Core.Interfaces;
using Cove.Core.DTOs;
using Npgsql;
using Cove.Data;

namespace Cove.Api.Services;

public class BackupService(
    IJobService jobService,
    CoveConfiguration config,
    ILogger<BackupService> logger,
    string? dataRootOverride = null,
    MaintenanceState? maintenance = null) : IBackupService
{
    private string DataRoot => dataRootOverride ?? CoveDefaultPaths.GetDataRoot();

    // Prefer an explicit configured backup location (Docker maps this to the /backups bind mount so
    // backups aren't lost with the container). Tests pass dataRootOverride and rely on the fallback.
    private string BackupDir => dataRootOverride == null && !string.IsNullOrWhiteSpace(config.BackupPath)
        ? CoveDefaultPaths.ResolveDataPath(config.BackupPath)
        : Path.Combine(DataRoot, "backups");

    public async Task<BackupResultDto> CreateBackupAsync(string? reason = null, CancellationToken ct = default)
    {
        var backupDir = BackupDir;
        Directory.CreateDirectory(backupDir);

        var timestamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
        var suffix = ToFileSafeToken(reason);
        var prefix = $"cove_backup_{timestamp}_{Guid.NewGuid():N}";
        var fileName = string.IsNullOrEmpty(suffix)
            ? $"{prefix}.sql"
            : $"{prefix}_{suffix}.sql";
        var backupPath = Path.Combine(backupDir, fileName);

        await RunPgDumpAsync(backupPath, ct);
        logger.LogInformation("Database backup created at {Path}", backupPath);
        return new BackupResultDto(backupPath, new FileInfo(backupPath).Length, timestamp);
    }

    public string StartBackup()
    {
        return jobService.Enqueue("backup", "Backing up database", async (progress, ct) =>
        {
            progress.Report(0.1, "Starting backup...");

            progress.Report(0.3, "Running pg_dump...");
            await CreateBackupAsync("manual", ct);
            progress.Report(1.0, "Backup complete");
        }, exclusive: true);
    }

    public async Task RestoreBackupAsync(string backupPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(backupPath))
            throw new ArgumentException("Backup path is required.", nameof(backupPath));

        if (!File.Exists(backupPath))
            throw new FileNotFoundException($"Backup file not found: {backupPath}", backupPath);

        var work = Directory.CreateTempSubdirectory("cove-restore-");
        try
        {
            var script = Path.Combine(work.FullName, "restore.sql");
            var source = backupPath;
            await using (var input = File.OpenRead(backupPath))
            {
                var magic = new byte[5];
                if (await input.ReadAsync(magic, ct) == magic.Length && magic.AsSpan().SequenceEqual("PGDMP"u8))
                {
                    source = Path.Combine(work.FullName, "archive.sql");
                    await RenderArchiveAsync(backupPath, source, ct);
                }
            }

            await PrepareScriptAsync(source, script, ct);
            await RestoreScriptAsync(script, ct);
            logger.LogInformation("Database restored from {Path}", backupPath);
        }
        finally
        {
            try
            {
                work.Delete(recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogWarning(ex, "Failed to clean up restore files in {Path}", work.FullName);
            }
        }
    }

    private async Task RestoreScriptAsync(string script, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(GetConfiguredConnectionString());

        // Signal maintenance for the whole restore: the schema is dropped and rebuilt, so concurrent
        // requests would otherwise hit missing tables. Middleware short-circuits them to 503 instead.
        using var maintenanceScope = maintenance?.BeginRestore();

        NpgsqlConnection.ClearAllPools();
        await TerminateDatabaseConnectionsAsync(builder, ct);

        try
        {
            await RunPsqlRestoreAsync(builder, script, ct);
        }
        finally
        {
            NpgsqlConnection.ClearAllPools();
            // The restored database has its own users, so the owner has to be looked up again.
            Cove.Data.Auth.OwnerAccounts.Invalidate();
        }
    }

    public Task<string?> GetLatestBackupPathAsync(CancellationToken ct = default)
    {
        var backupDir = BackupDir;
        if (!Directory.Exists(backupDir))
            return Task.FromResult<string?>(null);

        var latest = Directory.EnumerateFiles(backupDir, "cove_backup_*")
            .OrderByDescending(path => File.GetLastWriteTimeUtc(path))
            .FirstOrDefault();
        return Task.FromResult(latest);
    }

    private string ConfigSourcePath => Path.Combine(DataRoot, "cove-config.json");

    public Task<ConfigBackupResultDto?> CreateConfigBackupAsync(string? reason = null, CancellationToken ct = default)
    {
        var source = ConfigSourcePath;
        if (!File.Exists(source))
        {
            logger.LogDebug("Config backup skipped: no config file at {Path}", source);
            return Task.FromResult<ConfigBackupResultDto?>(null);
        }

        var backupDir = BackupDir;
        Directory.CreateDirectory(backupDir);
        var timestamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
        var suffix = ToFileSafeToken(reason);
        var fileName = string.IsNullOrEmpty(suffix)
            ? $"cove_config_{timestamp}.json"
            : $"cove_config_{timestamp}_{suffix}.json";
        var dest = Path.Combine(backupDir, fileName);

        File.Copy(source, dest, overwrite: true);
        var info = new FileInfo(dest);
        logger.LogInformation("Config backup created at {Path}", dest);
        return Task.FromResult<ConfigBackupResultDto?>(new ConfigBackupResultDto(dest, info.Length, timestamp));
    }

    public async Task RestoreConfigBackupAsync(string backupPath, CancellationToken ct = default)
    {
        if (string.IsNullOrWhiteSpace(backupPath))
            throw new ArgumentException("Config backup path is required.", nameof(backupPath));
        if (!File.Exists(backupPath))
            throw new FileNotFoundException($"Config backup not found: {backupPath}", backupPath);

        var dest = ConfigSourcePath;
        Directory.CreateDirectory(Path.GetDirectoryName(dest)!);

        // The caller names the file, so it must not choose which ffmpeg Cove runs after a restart.
        var savedPaths = SavedFfmpegPaths.TryRead(dest);
        if (savedPaths is null)
            logger.LogWarning("{Path} is malformed, so the restore cannot keep its FFmpeg and FFprobe paths; set them again if you use a custom build", dest);
        string restored;
        try
        {
            restored = (savedPaths ?? SavedFfmpegPaths.None).ReplaceIn(await File.ReadAllTextAsync(backupPath, ct));
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Config file is not valid Cove config JSON: {backupPath}", ex);
        }

        // Snapshot the current config (if any) before overwriting so the user can revert.
        if (File.Exists(dest))
            await CreateConfigBackupAsync("pre_restore", ct);

        await File.WriteAllTextAsync(dest, restored, ct);
        logger.LogInformation("Config restored from {Path}", backupPath);
    }

    public Task<string?> GetLatestConfigBackupPathAsync(CancellationToken ct = default)
    {
        var backupDir = BackupDir;
        if (!Directory.Exists(backupDir))
            return Task.FromResult<string?>(null);

        var latest = Directory.EnumerateFiles(backupDir, "cove_config_*")
            .OrderByDescending(path => File.GetLastWriteTimeUtc(path))
            .FirstOrDefault();

        return Task.FromResult(latest);
    }

    private async Task RunPgDumpAsync(string backupPath, CancellationToken ct)
    {
        var builder = new NpgsqlConnectionStringBuilder(GetConfiguredConnectionString());
        var startInfo = CreateToolStartInfo("pg_dump", builder.Password);

        startInfo.ArgumentList.Add("--format=plain");
        startInfo.ArgumentList.Add("--encoding=UTF8");
        startInfo.ArgumentList.Add("--clean");
        startInfo.ArgumentList.Add("--if-exists");
        startInfo.ArgumentList.Add("--no-owner");
        startInfo.ArgumentList.Add("--no-privileges");
        AddConnectionArguments(startInfo, builder);
        startInfo.ArgumentList.Add("--file");
        var raw = Path.Combine(BackupDir, $".{Guid.NewGuid():N}.dump");
        var prepared = raw + ".sql";
        startInfo.ArgumentList.Add(raw);
        try
        {
            await RunToolAsync(startInfo, ct);
            await PrepareScriptAsync(raw, prepared, ct);
            File.Move(prepared, backupPath);
        }
        finally
        {
            File.Delete(raw);
            File.Delete(prepared);
        }
    }

    private async Task RenderArchiveAsync(string backupPath, string destination, CancellationToken ct)
    {
        // Render offline so both formats use the same compatibility and transaction guarantees.
        var startInfo = CreateToolStartInfo("pg_restore", null);
        startInfo.ArgumentList.Add("--clean");
        startInfo.ArgumentList.Add("--if-exists");
        startInfo.ArgumentList.Add("--no-owner");
        startInfo.ArgumentList.Add("--no-privileges");
        startInfo.ArgumentList.Add("--file");
        startInfo.ArgumentList.Add(destination);
        startInfo.ArgumentList.Add(backupPath);
        await RunToolAsync(startInfo, ct);
    }

    private static async Task PrepareScriptAsync(string source, string destination, CancellationToken ct)
    {
        using var reader = new StreamReader(source, new UTF8Encoding(false, true));
        await using var writer = new StreamWriter(destination);
        var header = false;
        var prologue = true;
        var complete = false;
        var copying = false;
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            if (copying)
            {
                copying = line != @"\.";
            }
            else if (line == "-- PostgreSQL database dump")
                header = true;
            else if (line == "-- PostgreSQL database dump complete")
                complete = true;
            else if (line.StartsWith("COPY ", StringComparison.Ordinal) && line.EndsWith(" FROM stdin;", StringComparison.Ordinal))
                copying = true;
            else if (prologue && line == "SET transaction_timeout = 0;")
            {
                // pg_dump 17+ emits this even for older source servers. Keep the setting on
                // servers that implement it, including when a backup is replayed outside Cove.
                line = "SELECT pg_catalog.set_config('transaction_timeout', '0', false) " +
                       "WHERE pg_catalog.current_setting('transaction_timeout', true) IS NOT NULL;";
            }
            else if (line.StartsWith("SET client_encoding", StringComparison.Ordinal))
                prologue = false;
            else if ((line.StartsWith('\\') && !line.StartsWith(@"\restrict ", StringComparison.Ordinal)
                     && !line.StartsWith(@"\unrestrict ", StringComparison.Ordinal))
                     || line.Trim().Equals("COMMIT;", StringComparison.OrdinalIgnoreCase)
                     || line.Trim().Equals("ROLLBACK;", StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Use a single-database pg_dump without transaction or connection commands.");

            await writer.WriteLineAsync(line.AsMemory(), ct);
        }

        if (!header || prologue || copying || !complete)
            throw new InvalidOperationException("Expected a complete PostgreSQL dump. Check the backup for truncation and retry.");
    }

    private async Task RunPsqlRestoreAsync(NpgsqlConnectionStringBuilder builder, string backupPath, CancellationToken ct)
    {
        var startInfo = CreateToolStartInfo("psql", builder.Password);
        startInfo.ArgumentList.Add("--no-psqlrc");
        startInfo.ArgumentList.Add("--single-transaction");
        startInfo.ArgumentList.Add("--set=ON_ERROR_STOP=1");
        AddConnectionArguments(startInfo, builder);
        // Legacy FK names can differ from the dump. Reset and replay in the SAME transaction.
        startInfo.ArgumentList.Add("--command");
        startInfo.ArgumentList.Add("""
            SELECT pg_catalog.set_config('cove.require_history',
                (pg_catalog.to_regclass('public."__EFMigrationsHistory"') IS NOT NULL)::text, true);
            DROP SCHEMA IF EXISTS public CASCADE;
            CREATE SCHEMA public;
            """);
        startInfo.ArgumentList.Add("--file");
        startInfo.ArgumentList.Add(backupPath);
        startInfo.ArgumentList.Add("--command");
        startInfo.ArgumentList.Add("""
            DO $check$
            BEGIN
                IF NOT EXISTS (SELECT FROM pg_catalog.pg_tables WHERE schemaname = 'public') THEN
                    RAISE EXCEPTION 'Backup contains no public tables';
                END IF;
                IF pg_catalog.current_setting('cove.require_history')::boolean THEN
                    IF NOT EXISTS (SELECT FROM public."__EFMigrationsHistory") THEN
                        RAISE EXCEPTION 'Backup has no Cove migration history. Use a full database backup including data.';
                    END IF;
                END IF;
            END $check$;
            """);
        await RunToolAsync(startInfo, ct);
    }

    private async Task RunToolAsync(ProcessStartInfo startInfo, CancellationToken ct)
    {
        try
        {
            using var process = Process.Start(startInfo);
            if (process == null)
                throw new InvalidOperationException($"Failed to start {startInfo.FileName}.");

            var stderrTask = process.StandardError.ReadToEndAsync(ct);
            var stdoutTask = process.StandardOutput.ReadToEndAsync(ct);

            try
            {
                await process.WaitForExitAsync(ct);
            }
            catch (OperationCanceledException)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync(CancellationToken.None);
                throw;
            }

            var stderr = await stderrTask;
            var stdout = await stdoutTask;
            if (process.ExitCode != 0)
            {
                var errorOutput = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                throw new InvalidOperationException($"{Path.GetFileName(startInfo.FileName)} failed: {errorOutput.Trim()}".Trim());
            }
        }
        catch (Win32Exception ex)
        {
            throw new InvalidOperationException(
                $"Unable to start {Path.GetFileName(startInfo.FileName)}. Ensure PostgreSQL client tools are installed and available on PATH.",
                ex);
        }
    }

    private ProcessStartInfo CreateToolStartInfo(string toolName, string? password)
    {
        var startInfo = new ProcessStartInfo
        {
            FileName = ResolveToolPath(toolName),
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true,
        };

        if (!string.IsNullOrEmpty(password))
            startInfo.Environment["PGPASSWORD"] = password;

        return startInfo;
    }

    private static void AddConnectionArguments(ProcessStartInfo startInfo, NpgsqlConnectionStringBuilder builder)
    {
        var host = string.IsNullOrWhiteSpace(builder.Host) ? "localhost" : builder.Host;
        var username = GetRequiredUsername(builder);
        var database = GetRequiredDatabaseName(builder);

        startInfo.ArgumentList.Add("--host");
        startInfo.ArgumentList.Add(host);
        startInfo.ArgumentList.Add("--port");
        startInfo.ArgumentList.Add(builder.Port.ToString());
        startInfo.ArgumentList.Add("--username");
        startInfo.ArgumentList.Add(username);
        startInfo.ArgumentList.Add("--dbname");
        startInfo.ArgumentList.Add(database);
    }

    private string ResolveToolPath(string toolName)
    {
        var executableName = OperatingSystem.IsWindows() && !toolName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase)
            ? toolName + ".exe"
            : toolName;

        var managedDataPath = string.IsNullOrWhiteSpace(config.Postgres.DataPath)
            ? CoveDefaultPaths.GetDataRoot()
            : CoveDefaultPaths.ResolveDataPath(config.Postgres.DataPath);
        var managedCandidate = Path.Combine(managedDataPath, "pgsql", "bin", executableName);
        if (File.Exists(managedCandidate))
            return managedCandidate;

        var defaultManagedCandidate = Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            "cove",
            "pgsql",
            "bin",
            executableName);
        if (!string.Equals(defaultManagedCandidate, managedCandidate, StringComparison.OrdinalIgnoreCase)
            && File.Exists(defaultManagedCandidate))
        {
            return defaultManagedCandidate;
        }

        var pgBin = Environment.GetEnvironmentVariable("PG_BIN");
        if (!string.IsNullOrWhiteSpace(pgBin))
        {
            var directCandidate = Path.Combine(pgBin, executableName);
            if (File.Exists(directCandidate))
                return directCandidate;
        }

        var pathValue = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var dir in pathValue.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var candidate = Path.Combine(dir, executableName);
            if (File.Exists(candidate))
                return candidate;
        }

        if (OperatingSystem.IsWindows())
        {
            foreach (var root in new[]
                     {
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFiles),
                         Environment.GetFolderPath(Environment.SpecialFolder.ProgramFilesX86),
                     }.Where(path => !string.IsNullOrWhiteSpace(path)))
            {
                var postgresRoot = Path.Combine(root, "PostgreSQL");
                if (!Directory.Exists(postgresRoot))
                    continue;

                foreach (var versionDir in Directory.EnumerateDirectories(postgresRoot))
                {
                    var candidate = Path.Combine(versionDir, "bin", executableName);
                    if (File.Exists(candidate))
                        return candidate;
                }
            }
        }

        return executableName;
    }

    private async Task TerminateDatabaseConnectionsAsync(NpgsqlConnectionStringBuilder builder, CancellationToken ct)
    {
        var databaseName = GetRequiredDatabaseName(builder);
        var maintenanceDatabase = string.Equals(databaseName, "postgres", StringComparison.OrdinalIgnoreCase)
            ? "template1"
            : "postgres";

        var maintenanceBuilder = new NpgsqlConnectionStringBuilder(builder.ConnectionString)
        {
            Database = maintenanceDatabase,
            Pooling = false,
        };

        await using var conn = CoveNpgsql.CreateDedicatedConnection(maintenanceBuilder.ConnectionString);
        await conn.OpenAsync(ct);

        await using var cmd = conn.CreateCommand();
        cmd.CommandText = @"
            SELECT pg_terminate_backend(pid)
            FROM pg_stat_activity
            WHERE datname = @database AND pid <> pg_backend_pid();";
        cmd.Parameters.AddWithValue("database", databaseName);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    private static string GetRequiredDatabaseName(NpgsqlConnectionStringBuilder builder)
    {
        if (string.IsNullOrWhiteSpace(builder.Database))
            throw new InvalidOperationException("Database name is missing from the PostgreSQL connection string.");

        return builder.Database;
    }

    private static string GetRequiredUsername(NpgsqlConnectionStringBuilder builder)
    {
        if (string.IsNullOrWhiteSpace(builder.Username))
            throw new InvalidOperationException("Username is missing from the PostgreSQL connection string.");

        return builder.Username;
    }

    private string GetConfiguredConnectionString()
    {
        if (!string.IsNullOrWhiteSpace(config.DatabaseConnectionString))
            return config.DatabaseConnectionString;

        if (!string.IsNullOrWhiteSpace(config.Postgres.ConnectionString))
            return config.Postgres.ConnectionString;

        if (config.Postgres.Managed)
        {
            return $"Host=127.0.0.1;Port={config.Postgres.Port};Database={config.Postgres.Database};Username=postgres;Trust Server Certificate=true;Timeout=15;Command Timeout=30";
        }

        throw new InvalidOperationException("PostgreSQL connection string is not configured.");
    }

    private static string? ToFileSafeToken(string? reason)
    {
        if (string.IsNullOrWhiteSpace(reason))
            return null;

        var builder = new StringBuilder(reason.Length);
        foreach (var character in reason)
        {
            if (char.IsLetterOrDigit(character))
            {
                builder.Append(char.ToLowerInvariant(character));
            }
            else if (builder.Length == 0 || builder[^1] != '_')
            {
                builder.Append('_');
            }
        }

        var sanitized = builder.ToString().Trim('_');
        return string.IsNullOrEmpty(sanitized) ? null : sanitized;
    }
}
