using Cove.Api.Services;
using Cove.Core.DTOs;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using Cove.Tests.Postgres;
using Cove.TestSupport;
using Npgsql;
using DatabaseController = Cove.Api.Controllers.DatabaseController;
using RestoreConfigResultDto = Cove.Api.Controllers.RestoreConfigResultDto;

namespace Cove.Tests;

[CollectionDefinition("Managed Postgres integration", DisableParallelization = true)]
public sealed class ManagedPostgresIntegrationCollection;

[Collection("Managed Postgres integration")]
public class BackupServiceIntegrationTests
{
    [Fact]
    public async Task ConfigBackupAndRestore_RestoresConfigAndCreatesPreRestoreSnapshot()
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), $"cove_config_backup_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataRoot);

        try
        {
            var configPath = Path.Combine(dataRoot, "cove-config.json");
            await File.WriteAllTextAsync(configPath, "{\"title\":\"before\"}", TestContext.Current.CancellationToken);

            var service = new BackupService(new NullJobService(), new CoveConfiguration(), NullLogger<BackupService>.Instance, dataRoot);
            var backup = await service.CreateConfigBackupAsync("integration_test", TestContext.Current.CancellationToken);

            Assert.NotNull(backup);
            Assert.True(File.Exists(backup.BackupPath));
            Assert.True(backup.SizeBytes > 0);

            await File.WriteAllTextAsync(configPath, "{\"title\":\"after\"}", TestContext.Current.CancellationToken);

            await service.RestoreConfigBackupAsync(backup.BackupPath, TestContext.Current.CancellationToken);

            Assert.Equal("{\"title\":\"before\"}", await File.ReadAllTextAsync(configPath, TestContext.Current.CancellationToken));
            var latestBackup = await service.GetLatestConfigBackupPathAsync(TestContext.Current.CancellationToken);
            Assert.NotNull(latestBackup);
            Assert.Contains("pre_restore", Path.GetFileName(latestBackup));
            Assert.Equal("{\"title\":\"after\"}", await File.ReadAllTextAsync(latestBackup, TestContext.Current.CancellationToken));
        }
        finally
        {
            try
            {
                Directory.Delete(dataRoot, recursive: true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public async Task RestoreConfig_AppliesRestoredConfigToLiveConfigAndLaterSavesKeepIt()
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), $"cove_config_restore_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataRoot);

        try
        {
            var ct = TestContext.Current.CancellationToken;
            var live = new CoveConfiguration();
            var configService = new ConfigService(live, NullLogger<ConfigService>.Instance, Path.Combine(dataRoot, "cove-config.json"));
            var backupService = new BackupService(new NullJobService(), live, NullLogger<BackupService>.Instance, dataRoot);
            var controller = new DatabaseController(backupService, live, NullLogger<DatabaseController>.Instance, configService);
            await configService.SaveCurrentConfigAsync();

            // A backup written by another instance: a library path and settings the fresh install lacks.
            var backupPath = Path.Combine(dataRoot, "restore-source.json");
            var otherInstance = new ConfigService(new CoveConfiguration(), NullLogger<ConfigService>.Instance, backupPath);
            await otherInstance.UpdateConfigAsync(cfg => cfg with
            {
                CovePaths = [new CovePathDto { Path = "/media/restored" }],
                MaxParallelTasks = 7,
                Port = cfg.Port + 1,
            });

            var action = await controller.RestoreConfig(new RestoreBackupRequestDto(backupPath), null!, null!, ct);

            var ok = Assert.IsType<OkObjectResult>(action);
            var response = Assert.IsType<RestoreConfigResultDto>(ok.Value);
            Assert.Equal("Config restored and applied.", response.Message);
            Assert.Equal(["/media/restored"], live.CovePaths.Select(path => path.Path));
            Assert.Equal(7, live.MaxParallelTasks);

            // Any later save persists the live config; it must not put the pre-restore config back.
            await configService.UpdateUiConfigAsync(ui => ui);
            var saved = await configService.LoadSavedConfigAsync();
            Assert.NotNull(saved);
            Assert.Equal(["/media/restored"], saved.CovePaths.Select(path => path.Path));
            Assert.Equal(7, saved.MaxParallelTasks);
        }
        finally
        {
            try
            {
                Directory.Delete(dataRoot, recursive: true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public async Task RestoreConfig_RejectsInvalidBackupWithoutReplacingConfig()
    {
        var dataRoot = Path.Combine(Path.GetTempPath(), $"cove_config_restore_{Guid.NewGuid():N}");
        Directory.CreateDirectory(dataRoot);

        try
        {
            var ct = TestContext.Current.CancellationToken;
            var live = new CoveConfiguration();
            var configPath = Path.Combine(dataRoot, "cove-config.json");
            var configService = new ConfigService(live, NullLogger<ConfigService>.Instance, configPath);
            var backupService = new BackupService(new NullJobService(), live, NullLogger<BackupService>.Instance, dataRoot);
            var controller = new DatabaseController(backupService, live, NullLogger<DatabaseController>.Instance, configService);
            await configService.SaveCurrentConfigAsync();
            var before = await File.ReadAllTextAsync(configPath, ct);
            var backupPath = Path.Combine(dataRoot, "not-a-config.json");
            await File.WriteAllTextAsync(backupPath, "not json", ct);

            var action = await controller.RestoreConfig(new RestoreBackupRequestDto(backupPath), null!, null!, ct);

            Assert.IsType<BadRequestObjectResult>(action);
            Assert.Equal(before, await File.ReadAllTextAsync(configPath, ct));
        }
        finally
        {
            try
            {
                Directory.Delete(dataRoot, recursive: true);
            }
            catch
            {
            }
        }
    }

    [Fact]
    public async Task RestoreDatabase_CreatesPreRestoreBackupBeforeRestore()
    {
        var backupService = new RecordingBackupService();
        var config = new CoveConfiguration();
        var configService = new ConfigService(
            config,
            NullLogger<ConfigService>.Instance,
            Path.Combine(Path.GetTempPath(), $"cove_config_unused_{Guid.NewGuid():N}", "cove-config.json"));
        var controller = new DatabaseController(backupService, config, NullLogger<DatabaseController>.Instance, configService);

        var action = await controller.RestoreDatabase(new RestoreBackupRequestDto("restore.sql"), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(action.Result);
        var response = Assert.IsType<RestoreBackupResultDto>(ok.Value);
        Assert.Equal("restore.sql", response.BackupPath);
        Assert.Equal("pre-restore.sql", response.PreRestoreBackupPath);
        Assert.Equal(["backup:pre_restore", "restore:restore.sql"], backupService.Calls);
    }

    [RequiresPostgres]
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateBackupAndRestore_RestoresDatabaseToBackupPoint(bool custom)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await PostgreSqlTestDatabase.CreateAsync(ct);
        var connectionString = database.ConnectionString;
        var config = new CoveConfiguration { DatabaseConnectionString = connectionString };
        var root = Directory.CreateTempSubdirectory();
        try
        {
            await using (var conn = new NpgsqlConnection(connectionString))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);

                await ExecuteNonQueryAsync(conn, "CREATE TABLE IF NOT EXISTS backup_probe (id integer GENERATED ALWAYS AS IDENTITY PRIMARY KEY, name text NOT NULL);");
                await ExecuteNonQueryAsync(conn, "INSERT INTO backup_probe (name) VALUES ('before backup');");
            }

            var service = new BackupService(new NullJobService(), config, NullLogger<BackupService>.Instance, root.FullName);
            var backup = await service.CreateBackupAsync("integration_test", TestContext.Current.CancellationToken);
            var backupPath = backup.BackupPath;

            Assert.True(File.Exists(backupPath));
            Assert.True(backup.SizeBytes > 0);
            Assert.Equal(backupPath, await service.GetLatestBackupPathAsync(TestContext.Current.CancellationToken));

            if (custom)
            {
                var db = new NpgsqlConnectionStringBuilder(connectionString);
                var tool = Path.Combine(Environment.GetEnvironmentVariable("PG_BIN") ?? "", OperatingSystem.IsWindows() ? "pg_dump.exe" : "pg_dump");
                var start = new System.Diagnostics.ProcessStartInfo(tool)
                {
                    ArgumentList = { "--format=custom", "--file", backupPath, "--host", db.Host!, "--port", db.Port.ToString(), "--username", db.Username!, db.Database! },
                    Environment = { ["PGPASSWORD"] = db.Password },
                };
                using var process = System.Diagnostics.Process.Start(start)!;
                await process.WaitForExitAsync(ct);
                Assert.Equal(0, process.ExitCode);
            }
            else
            {
                // Older backups have the unconditional pg_dump 17+ setting.
                var sql = await File.ReadAllTextAsync(backupPath, ct);
                Assert.DoesNotContain("SET transaction_timeout = 0;", sql);
                await File.WriteAllTextAsync(backupPath, sql.Replace("SET client_encoding", "SET transaction_timeout = 0;\nSET client_encoding"), ct);
            }

            await using (var conn = new NpgsqlConnection(connectionString))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);
                await ExecuteNonQueryAsync(conn, "INSERT INTO backup_probe (name) VALUES ('after backup');");
                var namesBeforeRestore = await ReadProbeNamesAsync(conn);
                Assert.Equal(["before backup", "after backup"], namesBeforeRestore);
            }

            var controller = new DatabaseController(service, config, NullLogger<DatabaseController>.Instance,
                new ConfigService(config, NullLogger<ConfigService>.Instance, Path.Combine(root.FullName, "config.json")));
            var action = await controller.RestoreDatabase(new RestoreBackupRequestDto(backupPath), ct);
            var result = Assert.IsType<RestoreBackupResultDto>(Assert.IsType<OkObjectResult>(action.Result).Value);
            await AssertRowsAsync("before backup");

            await service.RestoreBackupAsync(result.PreRestoreBackupPath!, ct);
            await AssertRowsAsync("before backup", "after backup");

            async Task AssertRowsAsync(params string[] expected)
            {
                await using var conn = new NpgsqlConnection(connectionString);
                await conn.OpenAsync(ct);
                Assert.Equal(expected, await ReadProbeNamesAsync(conn));
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [RequiresPostgres]
    [Fact]
    public async Task RestoreDatabase_WithCrossTableForeignKeys_DropsAndRecreatesCleanly()
    {
        // Repro for the reported restore failure ("cannot drop constraint PK_tags ... because other
        // objects depend on it"). A plain `pg_dump --clean` script drops constraints by their *current*
        // name. When the live database carries differently-named legacy constraints (e.g. a Stash import
        // left `FK_scene_tags_tags_TagId` where the model now expects `FK_video_tags_tags_TagId`), the
        // dump's `DROP CONSTRAINT IF EXISTS "FK_video_..."` is a no-op, the legacy FK survives, and the
        // later `DROP CONSTRAINT "PK_tags"` then fails. The restore must reset the schema first so every
        // constraint is removed regardless of its name. We simulate the mismatch by renaming the FK on
        // the live DB after the backup is taken.
        var ct = TestContext.Current.CancellationToken;
        await using var database = await PostgreSqlTestDatabase.CreateAsync(ct);
        var connectionString = database.ConnectionString;
        var config = new CoveConfiguration { DatabaseConnectionString = connectionString };
        var root = Directory.CreateTempSubdirectory();
        try
        {
            await using (var conn = new NpgsqlConnection(connectionString))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);
                // A parent table whose PK is referenced by FKs on other tables — mirrors tags <- video_tags.
                await ExecuteNonQueryAsync(conn, "CREATE TABLE tags (id integer GENERATED ALWAYS AS IDENTITY CONSTRAINT \"PK_tags\" PRIMARY KEY, name text NOT NULL);");
                await ExecuteNonQueryAsync(conn, "CREATE TABLE video_tags (video_id integer NOT NULL, tag_id integer NOT NULL CONSTRAINT \"FK_video_tags_tags_TagId\" REFERENCES tags (id));");
                await ExecuteNonQueryAsync(conn, "INSERT INTO tags (name) VALUES ('keep');");
                await ExecuteNonQueryAsync(conn, "INSERT INTO video_tags (video_id, tag_id) VALUES (1, 1);");
            }

            var service = new BackupService(new NullJobService(), config, NullLogger<BackupService>.Instance, root.FullName);
            var backup = await service.CreateBackupAsync("fk_integration_test", TestContext.Current.CancellationToken);
            var backupPath = backup.BackupPath;
            Assert.True(File.Exists(backupPath));

            await using (var conn = new NpgsqlConnection(connectionString))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);
                // Rename the FK to a legacy name the backup script won't know to drop, reproducing the
                // live-vs-dump constraint-name mismatch from the bug report.
                await ExecuteNonQueryAsync(conn, "ALTER TABLE video_tags RENAME CONSTRAINT \"FK_video_tags_tags_TagId\" TO \"FK_scene_tags_tags_TagId\";");
                // Mutate after the backup so we can confirm the restore actually replaced the data.
                await ExecuteNonQueryAsync(conn, "INSERT INTO tags (name) VALUES ('added after backup');");
            }

            // Without the schema reset this throws ("cannot drop constraint PK_tags ...").
            await service.RestoreBackupAsync(backupPath, TestContext.Current.CancellationToken);

            await using (var conn = new NpgsqlConnection(connectionString))
            {
                await conn.OpenAsync(TestContext.Current.CancellationToken);
                await using var cmd = conn.CreateCommand();
                cmd.CommandText = "SELECT name FROM tags ORDER BY id";
                var names = new List<string>();
                await using var reader = await cmd.ExecuteReaderAsync(TestContext.Current.CancellationToken);
                while (await reader.ReadAsync(TestContext.Current.CancellationToken))
                    names.Add(reader.GetString(0));
                Assert.Equal(["keep"], names);
            }
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [RequiresPostgres]
    [Fact]
    public async Task RestoreDatabase_RejectsMissingHistoryAndReturnsRecoveryPath()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await PostgreSqlTestDatabase.CreateAsync(ct);
        var config = new CoveConfiguration { DatabaseConnectionString = database.ConnectionString };
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var service = new BackupService(new NullJobService(), config, NullLogger<BackupService>.Instance, root.FullName);
            var controller = new DatabaseController(service, config, NullLogger<DatabaseController>.Instance,
                new ConfigService(config, NullLogger<ConfigService>.Instance, Path.Combine(root.FullName, "config.json")));
            await using (var conn = new NpgsqlConnection(database.ConnectionString))
            {
                await conn.OpenAsync(ct);
                await ExecuteNonQueryAsync(conn, "CREATE TABLE backup_probe(id int, name text);");
            }
            var backup = await service.CreateBackupAsync("unrelated", ct);
            await using (var conn = new NpgsqlConnection(database.ConnectionString))
            {
                await conn.OpenAsync(ct);
                await ExecuteNonQueryAsync(conn, """
                    CREATE TABLE "__EFMigrationsHistory" (id int);
                    INSERT INTO "__EFMigrationsHistory" VALUES (1);
                    INSERT INTO backup_probe VALUES (1, 'keep');
                    """);
            }

            var action = await controller.RestoreDatabase(new RestoreBackupRequestDto(backup.BackupPath), ct);
            var result = Assert.IsType<UnprocessableEntityObjectResult>(action.Result);
            var response = System.Text.Json.JsonSerializer.SerializeToElement(result.Value);
            Assert.True(File.Exists(response.GetProperty("preRestoreBackupPath").GetString()));

            await using var check = new NpgsqlConnection(database.ConnectionString);
            await check.OpenAsync(ct);
            Assert.Equal(["keep"], await ReadProbeNamesAsync(check));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [RequiresPostgres]
    [Theory]
    [InlineData("SET nonexistent_restore_setting = 0;")]
    [InlineData("SELECT 1 / 0;")]
    [InlineData("COMMIT;")]
    [InlineData("")]
    public async Task RestoreFailure_PreservesExistingRows(string failure)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await PostgreSqlTestDatabase.CreateAsync(ct);
        var config = new CoveConfiguration { DatabaseConnectionString = database.ConnectionString };
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var service = new BackupService(new NullJobService(), config, NullLogger<BackupService>.Instance, root.FullName);
            await using (var conn = new NpgsqlConnection(database.ConnectionString))
            {
                await conn.OpenAsync(ct);
                await ExecuteNonQueryAsync(conn, "CREATE TABLE backup_probe(id int, name text); INSERT INTO backup_probe VALUES (1, 'keep');");
            }

            var backup = await service.CreateBackupAsync("test", ct);
            await using (var conn = new NpgsqlConnection(database.ConnectionString))
            {
                await conn.OpenAsync(ct);
                await ExecuteNonQueryAsync(conn, "INSERT INTO backup_probe VALUES (2, 'added after backup');");
            }

            var sql = await File.ReadAllTextAsync(backup.BackupPath, ct);
            var marker = failure.StartsWith("SET", StringComparison.Ordinal)
                ? "SET statement_timeout" : "-- PostgreSQL database dump complete";
            Assert.Contains(marker, sql);
            await File.WriteAllTextAsync(backup.BackupPath, failure == "" ? sql[..sql.IndexOf(marker, StringComparison.Ordinal)] : sql.Replace(marker, failure + "\n" + marker), ct);
            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.RestoreBackupAsync(backup.BackupPath, ct));
            if (failure.StartsWith("SELECT", StringComparison.Ordinal))
                Assert.Contains("division by zero", exception.Message);
            if (failure.StartsWith("SET", StringComparison.Ordinal))
                Assert.Contains("nonexistent_restore_setting", exception.Message);

            await using var check = new NpgsqlConnection(database.ConnectionString);
            await check.OpenAsync(ct);
            Assert.Equal(["keep", "added after backup"], await ReadProbeNamesAsync(check));
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    private static async Task ExecuteNonQueryAsync(NpgsqlConnection conn, string sql)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = sql;
        await cmd.ExecuteNonQueryAsync();
    }

    private static async Task<string[]> ReadProbeNamesAsync(NpgsqlConnection conn)
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = "SELECT name FROM backup_probe ORDER BY id";

        var names = new List<string>();
        await using var reader = await cmd.ExecuteReaderAsync();
        while (await reader.ReadAsync())
            names.Add(reader.GetString(0));

        return [.. names];
    }

    private sealed class NullJobService : IJobService
    {
        public string Enqueue(string type, string description, Func<IJobProgress, CancellationToken, Task> work, bool exclusive = true)
            => throw new NotSupportedException();

        public bool Cancel(string jobId) => false;

        public bool ReorderQueued(string jobId, string? beforeJobId) => false;

        public JobInfo? GetJob(string jobId) => null;

        public IReadOnlyList<JobInfo> GetAllJobs() => [];

        public IReadOnlyList<JobInfo> GetJobHistory() => [];
    }

    private sealed class RecordingBackupService : IBackupService
    {
        public List<string> Calls { get; } = [];

        public Task<BackupResultDto> CreateBackupAsync(string? reason = null, CancellationToken ct = default)
        {
            Calls.Add($"backup:{reason}");
            return Task.FromResult(new BackupResultDto("pre-restore.sql", 12, "20260419_000000"));
        }

        public string StartBackup() => throw new NotSupportedException();

        public Task RestoreBackupAsync(string backupPath, CancellationToken ct = default)
        {
            Calls.Add($"restore:{backupPath}");
            return Task.CompletedTask;
        }

        public Task<string?> GetLatestBackupPathAsync(CancellationToken ct = default) => Task.FromResult<string?>(null);

        public Task<ConfigBackupResultDto?> CreateConfigBackupAsync(string? reason = null, CancellationToken ct = default) => Task.FromResult<ConfigBackupResultDto?>(null);

        public Task RestoreConfigBackupAsync(string backupPath, CancellationToken ct = default) => Task.CompletedTask;

        public Task<string?> GetLatestConfigBackupPathAsync(CancellationToken ct = default) => Task.FromResult<string?>(null);
    }
}
