using System.Text.Json;
using Cove.Api.Services.Health.Fixes;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Cove.Api.Services.Health;

/// <summary>Thrown when a run cannot start because another one is still pending or running.</summary>
public sealed class FileHealthRunActiveException(Guid runId) : InvalidOperationException("A file health run is already in progress.")
{
    public Guid RunId { get; } = runId;
}

public sealed class FileHealthRunService(
    CoveContext db,
    IJobService jobService,
    IServiceScopeFactory scopeFactory,
    HealthCheckRegistry registry,
    CoveConfiguration? config = null)
{
    internal const string JobType = "file-health";
    internal static readonly TimeSpan RunRetention = TimeSpan.FromDays(30);
    internal const int MaximumScopePathCharacters = 1_048_576;

    public async Task<FileHealthRunStarted> StartAsync(JobOwner? owner, CovePrincipal? principal, FileHealthRunRequest request, CancellationToken ct)
    {
        var checkIds = NormalizeCheckIds(request.CheckIds);
        var includePaths = NormalizeScopePaths(request.IncludePaths);
        var options = request.Options?.Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && pair.Value is not null)
            .ToDictionary(pair => pair.Key.Trim(), pair => pair.Value!.Trim(), StringComparer.Ordinal) ?? [];

        var optionsJson = options.Count == 0 ? null : JsonSerializer.Serialize(options);
        if (optionsJson is { Length: > 4_000 })
            throw new ArgumentException("Run options exceed the 4,000-character limit.");

        // Two simultaneous starts would both pass the active-run check and then race each other's
        // upserts and auto-resolution, so the check and insert are serialized behind a transaction-scoped
        // advisory lock. The transaction goes through the execution strategy, which the retrying
        // PostgreSQL strategy requires for user-initiated transactions.
        var runId = Guid.NewGuid();
        var strategy = db.Database.CreateExecutionStrategy();
        // The retrying strategy may replay the block after a lost commit acknowledgement; the pre-assigned
        // id lets it verify whether the run already exists instead of inserting a second one.
        var run = await strategy.ExecuteAsync(runId, async (_, id, _) =>
        {
            db.ChangeTracker.Clear();
            await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
            if (db.Database.IsNpgsql())
                await db.Database.ExecuteSqlRawAsync("select pg_advisory_xact_lock(hashtext('cove-file-health-run'))", ct);
            var active = await db.FileHealthRuns.AsNoTracking()
                .Where(item => item.Status == FileHealthRunStatus.Pending || item.Status == FileHealthRunStatus.Running)
                .Select(item => new { item.Id, item.JobId })
                .FirstOrDefaultAsync(ct);
            if (active is not null)
            {
                // A run whose in-memory job vanished (crash, cancelled before start) must not block forever.
                var job = active.JobId is null ? null : jobService.GetJob(active.JobId);
                if (job is { Status: JobStatus.Pending or JobStatus.Running })
                    throw new FileHealthRunActiveException(active.Id);
                await db.FileHealthRuns.Where(item => item.Id == active.Id)
                    .ExecuteUpdateAsync(update => update
                        .SetProperty(item => item.Status, FileHealthRunStatus.Interrupted)
                        .SetProperty(item => item.CompletedAt, DateTime.UtcNow)
                        .SetProperty(item => item.Error, "The run stopped before it completed."), ct);
            }

            var created = new FileHealthRun
            {
                Id = id,
                OwnerKey = owner?.Key,
                CheckIds = checkIds,
                IncludePaths = includePaths,
                OptionsJson = optionsJson,
                Status = FileHealthRunStatus.Pending,
                ExpiresAt = DateTime.UtcNow.Add(RunRetention),
                Checks = checkIds.Select(checkId => new FileHealthRunCheck { CheckId = checkId }).ToList(),
            };
            db.FileHealthRuns.Add(created);
            await db.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            return created;
        }, async (_, id, _) => new ExecutionResult<FileHealthRun>(
            await db.FileHealthRuns.AsNoTracking().AnyAsync(item => item.Id == id, ct),
            await db.FileHealthRuns.Include(item => item.Checks).FirstOrDefaultAsync(item => item.Id == id, ct) ?? new FileHealthRun { Id = id }), ct);

        var resultUrl = $"/file-health?run={run.Id:D}";
        var jobId = jobService.EnqueueFor(owner, JobType, "Checking file health", CreateWork(scopeFactory, run.Id, principal), resultUrl, exclusive: false);
        run.JobId = jobId;
        // The job is already observable; persist its durable link even if the request disconnects.
        await db.SaveChangesAsync(CancellationToken.None);
        return new FileHealthRunStarted(run.Id, jobId);
    }

    private static Func<IJobProgress, CancellationToken, Task> CreateWork(IServiceScopeFactory scopeFactory, Guid runId, CovePrincipal? principal)
        => async (progress, ct) =>
        {
            using var scope = scopeFactory.CreateScope();
            var accessor = scope.ServiceProvider.GetRequiredService<ICurrentPrincipalAccessor>();
            var previous = accessor.Current;
            accessor.Set(principal);
            try
            {
                await scope.ServiceProvider.GetRequiredService<FileHealthExecutionService>().ExecuteAsync(runId, progress, ct);
            }
            finally
            {
                accessor.Set(previous);
            }
        };

    internal string[] NormalizeCheckIds(IReadOnlyList<string>? requested)
    {
        var known = registry.CheckIds.ToArray();
        if (requested is null || requested.Count == 0)
        {
            var enabled = known.Where(id => FileHealthSettings.IsEnabled(config, id)).ToArray();
            return enabled.Length > 0 ? enabled : throw new ArgumentException("Every file health check is turned off in the File Health settings.");
        }
        var ids = requested.Select(id => id?.Trim() ?? string.Empty).Where(id => id.Length > 0).Distinct(StringComparer.Ordinal).ToArray();
        var unknown = ids.Where(id => !known.Contains(id, StringComparer.Ordinal)).ToArray();
        if (unknown.Length > 0)
            throw new ArgumentException($"Unknown health check: {string.Join(", ", unknown)}.");
        var disabled = ids.Where(id => !FileHealthSettings.IsEnabled(config, id)).ToArray();
        if (disabled.Length > 0)
            throw new ArgumentException($"Turned off in the File Health settings: {string.Join(", ", disabled)}.");
        // Keep registry order so runs are predictable regardless of request order.
        return known.Where(id => ids.Contains(id, StringComparer.Ordinal)).ToArray();
    }

    internal static string[] NormalizeScopePaths(IReadOnlyList<string>? paths)
    {
        var normalized = GeneratePathFilter.Normalize(paths);
        if (normalized.Sum(path => path.Length) > MaximumScopePathCharacters)
            throw new ArgumentException($"Scope paths exceed the {MaximumScopePathCharacters:N0}-character total limit.");
        return normalized.ToArray();
    }

    internal static IReadOnlyDictionary<string, string> ParseOptions(string? optionsJson)
    {
        if (string.IsNullOrWhiteSpace(optionsJson)) return new Dictionary<string, string>();
        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(optionsJson) ?? new Dictionary<string, string>();
        }
        catch (JsonException)
        {
            return new Dictionary<string, string>();
        }
    }
}

public sealed class FileHealthExecutionService(
    CoveContext db,
    IServiceProvider services,
    HealthCheckRegistry registry,
    ILogger<FileHealthExecutionService>? logger = null)
{
    public async Task ExecuteAsync(Guid runId, IJobProgress progress, CancellationToken ct)
    {
        try
        {
            var now = DateTime.UtcNow;
            var expired = db.FileHealthRuns.Where(run => run.Id != runId && run.ExpiresAt < now
                && run.Status != FileHealthRunStatus.Pending && run.Status != FileHealthRunStatus.Running);
            if (db.Database.IsRelational())
                await expired.ExecuteDeleteAsync(ct);
            else
            {
                db.FileHealthRuns.RemoveRange(await expired.ToListAsync(ct));
                await db.SaveChangesAsync(ct);
            }
            await FileHealthIssueStore.PruneResolvedAsync(db, now, ct);

            var run = await db.FileHealthRuns.Include(item => item.Checks).FirstOrDefaultAsync(item => item.Id == runId, ct)
                ?? throw new InvalidOperationException("The file health run no longer exists.");
            run.Status = FileHealthRunStatus.Running;
            run.StartedAt = DateTime.UtcNow;
            run.Error = null;
            await db.SaveChangesAsync(ct);

            var options = FileHealthRunService.ParseOptions(run.OptionsJson);
            var includePaths = run.IncludePaths;
            var checks = run.Checks.OrderBy(check => check.Id).ToList();
            var failures = 0;
            for (var index = 0; index < checks.Count; index++)
            {
                ct.ThrowIfCancellationRequested();
                var runCheck = checks[index];
                var check = registry.GetCheck(runCheck.CheckId);
                var scoped = new ScopedProgress(progress, (double)index / checks.Count, (double)(index + 1) / checks.Count);
                if (check is null)
                {
                    await MarkCheckAsync(runCheck.Id, FileHealthRunStatus.Failed, "The check is not registered.", ct);
                    failures++;
                    continue;
                }
                await MarkCheckAsync(runCheck.Id, FileHealthRunStatus.Running, null, ct);
                try
                {
                    var counts = await RunCheckAsync(check, runId, includePaths, options, scoped, ct);
                    await db.FileHealthRunChecks.Where(item => item.Id == runCheck.Id).ExecuteUpdateAsync(update => update
                        .SetProperty(item => item.Status, FileHealthRunStatus.Completed)
                        .SetProperty(item => item.CompletedAt, DateTime.UtcNow)
                        .SetProperty(item => item.NewCount, counts.New)
                        .SetProperty(item => item.StillPresentCount, counts.StillPresent)
                        .SetProperty(item => item.ResolvedCount, counts.Resolved)
                        .SetProperty(item => item.Scanned, counts.Scanned), ct);
                }
                catch (OperationCanceledException) when (ct.IsCancellationRequested)
                {
                    await MarkCheckAsync(runCheck.Id, FileHealthRunStatus.Cancelled, null, CancellationToken.None);
                    throw;
                }
                catch (Exception ex)
                {
                    logger?.LogWarning(ex, "File health check {CheckId} failed.", runCheck.CheckId);
                    failures++;
                    await MarkCheckAsync(runCheck.Id, FileHealthRunStatus.Failed, ex.Message, CancellationToken.None);
                }
            }

            var completed = checks.Count - failures;
            await SetTerminalStatusAsync(runId, failures > 0 ? FileHealthRunStatus.Failed : FileHealthRunStatus.Completed,
                failures > 0 ? $"{failures} of {checks.Count} checks failed." : null);
            var openCount = await db.FileHealthIssues.CountAsync(issue => issue.Status == FileHealthIssueStatus.Open, CancellationToken.None);
            progress.Report(1, $"{openCount:N0} open file health issues");
        }
        catch (OperationCanceledException)
        {
            await SetTerminalStatusAsync(runId, FileHealthRunStatus.Cancelled, null);
            throw;
        }
        catch (Exception ex)
        {
            await SetTerminalStatusAsync(runId, FileHealthRunStatus.Failed, ex.Message);
            throw;
        }
    }

    private sealed record CheckCounts(int New, int StillPresent, int Resolved, int Scanned);

    private async Task<CheckCounts> RunCheckAsync(IHealthCheck check, Guid runId, string[] includePaths, IReadOnlyDictionary<string, string> options, IJobProgress progress, CancellationToken ct)
    {
        var context = new HealthCheckContext(services, db, includePaths, runId, options);
        var startedAt = DateTime.UtcNow;
        var buffer = new List<HealthFinding>(FileHealthIssueStore.BatchSize);
        var created = 0;
        var refreshed = 0;
        var scanned = 0;
        // A run that changes the check's coverage counts it again when it ends, even when it was stopped: a long full probe
        // is often stopped on purpose, and what it got through is still covered.
        try
        {
            await foreach (var finding in check.ExecuteAsync(context, progress, ct))
            {
                scanned++;
                buffer.Add(finding);
                if (buffer.Count < FileHealthIssueStore.BatchSize) continue;
                var counts = await FileHealthIssueStore.UpsertAsync(db, check.Descriptor.Id, buffer, runId, DateTime.UtcNow, ct);
                created += counts.New;
                refreshed += counts.StillPresent;
                buffer.Clear();
            }
            if (buffer.Count > 0)
            {
                var counts = await FileHealthIssueStore.UpsertAsync(db, check.Descriptor.Id, buffer, runId, DateTime.UtcNow, ct);
                created += counts.New;
                refreshed += counts.StillPresent;
            }
            ct.ThrowIfCancellationRequested();
            var resolved = await FileHealthIssueStore.ResolveUnseenAsync(db, check.Descriptor.Id, runId, includePaths, check.ClosableCodes(context), DateTime.UtcNow, ct, startedAt, context.PreservedPaths);
            return new CheckCounts(created, refreshed, resolved, scanned);
        }
        finally
        {
            await RecountAfterRunAsync(check, options, context, progress, ct);
        }
    }

    /// <summary>How long a run that is stopped may keep counting coverage before it gives up, so stopping never waits on a long count.</summary>
    internal static readonly TimeSpan StoppedRecountLimit = TimeSpan.FromMinutes(2);

    /// <summary>
    /// Counts coverage after a run that changed it, including a stopped run, since a long full probe is often stopped on
    /// purpose and what it got through is still covered. A check with no readable count stored is counted after any run, so a
    /// new or upgraded library shows its numbers without waiting for a full probe; for a check that keeps no count that costs
    /// nothing. Never throws: it runs while the run ends.
    /// </summary>
    private async Task RecountAfterRunAsync(IHealthCheck check, IReadOnlyDictionary<string, string> options, HealthCheckContext context, IJobProgress progress, CancellationToken runToken)
    {
        // The count may take long on a large library. Stopping the run, before or during the count, leaves it
        // StoppedRecountLimit to finish, so a stop is never held up for long.
        using var limit = new CancellationTokenSource();
        using var stop = runToken.Register(() => limit.CancelAfter(StoppedRecountLimit));
        try
        {
            if (!check.RecountsCoverage(options))
            {
                var stored = await db.FileHealthCheckStates.AsNoTracking().Where(state => state.CheckId == check.Descriptor.Id)
                    .Select(state => state.CoverageJson).FirstOrDefaultAsync(limit.Token);
                if (ParseCoverage(stored) is not null) return;
            }
            progress.Report(1, "Counting the files checked so far");
            await RecordCoverageAsync(check, context, limit.Token);
        }
        catch (Exception ex)
        {
            logger?.LogWarning(ex, "Could not count what file health check {CheckId} has covered.", check.Descriptor.Id);
        }
    }

    /// <summary>
    /// Counts how far the check has got and stores it for the summary, with the paces <paramref name="context"/> measured for
    /// each kind of file blended into the stored ones; a pace the run did not measure stays as stored. Only the summary's numbers depend
    /// on this, so callers log a failure rather than fail the run.
    /// </summary>
    internal async Task RecordCoverageAsync(IHealthCheck check, HealthCheckContext? context, CancellationToken ct)
    {
        // No command timeout: the count reads every media file, which on a library of tens of millions of files takes far longer
        // than an ordinary query may, and a query that timed out would be retried from the start. Stopping the run bounds it.
        var previousTimeout = db.Database.GetCommandTimeout();
        db.Database.SetCommandTimeout(0);
        try
        {
            // Stamped before counting: a file that changes during a long count is not claimed as covered after it changed.
            var countedAt = DateTime.UtcNow;
            var coverage = await check.CountCoverageAsync(db, ct);
            if (coverage?.Kinds is { } kinds)
            {
                var storedJson = await db.FileHealthCheckStates.AsNoTracking().Where(state => state.CheckId == check.Descriptor.Id)
                    .Select(state => state.CoverageJson).FirstOrDefaultAsync(ct);
                var stored = ParseCoverage(storedJson)?.Kinds ?? [];
                coverage = coverage with
                {
                    Kinds = kinds.Select(count =>
                    {
                        var before = stored.FirstOrDefault(item => item.Kind == count.Kind);
                        return count with
                        {
                            ProbePace = Blend(context?.ProbePace, count.Kind, before?.ProbePace),
                            SkipPace = Blend(context?.SkipPace, count.Kind, before?.SkipPace),
                        };
                    }).ToList(),
                };
            }
            var json = coverage is null ? null : JsonSerializer.Serialize(coverage with { CountedAt = countedAt }, JsonOptions.Web);
            var now = DateTime.UtcNow;
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO file_health_check_states ("CheckId", "CoverageJson", "UpdatedAt") VALUES ({check.Descriptor.Id}, {json}, {now})
                ON CONFLICT ("CheckId") DO UPDATE SET "CoverageJson" = excluded."CoverageJson", "UpdatedAt" = excluded."UpdatedAt"
                """, ct);
        }
        finally
        {
            db.Database.SetCommandTimeout(previousTimeout);
        }
    }

    private static FileHealthPace? Blend(IReadOnlyDictionary<string, FileHealthPace>? measured, string kind, FileHealthPace? stored)
        => measured?.GetValueOrDefault(kind) is { } pace ? pace.BlendInto(stored) : stored;

    /// <summary>Reads coverage stored by <see cref="RecordCoverageAsync"/>; anything unreadable counts as never counted.</summary>
    internal static FileHealthCheckCoverage? ParseCoverage(string? json)
    {
        if (string.IsNullOrWhiteSpace(json)) return null;
        try
        {
            return JsonSerializer.Deserialize<FileHealthCheckCoverage>(json, JsonOptions.Web);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private Task<int> MarkCheckAsync(int runCheckId, FileHealthRunStatus status, string? error, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var message = error == null ? null : FileHealthIssueStore.Truncate(error, 2_000);
        var query = db.FileHealthRunChecks.Where(item => item.Id == runCheckId);
        return status == FileHealthRunStatus.Running
            ? query.ExecuteUpdateAsync(update => update
                .SetProperty(item => item.Status, status)
                .SetProperty(item => item.Error, message)
                .SetProperty(item => item.StartedAt, now), ct)
            : query.ExecuteUpdateAsync(update => update
                .SetProperty(item => item.Status, status)
                .SetProperty(item => item.Error, message)
                .SetProperty(item => item.CompletedAt, now), ct);
    }

    private async Task SetTerminalStatusAsync(Guid runId, FileHealthRunStatus status, string? error)
    {
        var now = DateTime.UtcNow;
        await db.FileHealthRuns.Where(run => run.Id == runId).ExecuteUpdateAsync(update => update
            .SetProperty(run => run.Status, status)
            .SetProperty(run => run.CompletedAt, now)
            .SetProperty(run => run.Error, error == null ? null : FileHealthIssueStore.Truncate(error, 2_000)), CancellationToken.None);
        await db.FileHealthRunChecks.Where(check => check.RunId == runId
                && (check.Status == FileHealthRunStatus.Pending || check.Status == FileHealthRunStatus.Running))
            .ExecuteUpdateAsync(update => update
                .SetProperty(check => check.Status, status == FileHealthRunStatus.Completed ? FileHealthRunStatus.Failed : status)
                .SetProperty(check => check.CompletedAt, now), CancellationToken.None);
    }
}

/// <summary>Startup recovery: in-memory jobs do not survive a restart, so runs and fixes they owned are marked interrupted.</summary>
public sealed class FileHealthRecoveryService(
    IServiceScopeFactory scopeFactory,
    ILogger<FileHealthRecoveryService> logger) : BackgroundService
{
    internal const string InterruptedRunError = "The server stopped before this run completed.";
    internal const string InterruptedFixError = "Cove restarted before this fix finished. Nothing further was changed; apply it again.";

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        await Task.Yield();
        try
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            var applied = await db.Database.GetAppliedMigrationsAsync(stoppingToken);
            if (!applied.Contains(FileHealthMigration.Id, StringComparer.Ordinal))
                return;
            await RecoverAsync(db, DateTime.UtcNow, stoppingToken);
        }
        catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
        {
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to recover file health runs during startup.");
        }
    }

    internal static async Task RecoverAsync(CoveContext db, DateTime now, CancellationToken ct)
    {
        await db.FileHealthRuns
            .Where(run => run.Status == FileHealthRunStatus.Pending || run.Status == FileHealthRunStatus.Running)
            .ExecuteUpdateAsync(update => update
                .SetProperty(run => run.Status, FileHealthRunStatus.Interrupted)
                .SetProperty(run => run.CompletedAt, now)
                .SetProperty(run => run.Error, InterruptedRunError), ct);
        await db.FileHealthRunChecks
            .Where(check => check.Status == FileHealthRunStatus.Pending || check.Status == FileHealthRunStatus.Running)
            .ExecuteUpdateAsync(update => update
                .SetProperty(check => check.Status, FileHealthRunStatus.Interrupted)
                .SetProperty(check => check.CompletedAt, now), ct);
        await db.FileHealthIssues
            .Where(issue => issue.LastFixStatus == FileHealthFixStatus.Queued || issue.LastFixStatus == FileHealthFixStatus.Processing)
            .ExecuteUpdateAsync(update => update
                .SetProperty(issue => issue.LastFixStatus, FileHealthFixStatus.Failed)
                .SetProperty(issue => issue.LastFixError, InterruptedFixError)
                .SetProperty(issue => issue.FixJobId, (string?)null), ct);
        await db.FileHealthRuns.Where(run => run.ExpiresAt < now).ExecuteDeleteAsync(ct);
        await FileHealthIssueStore.PruneResolvedAsync(db, now, ct);
    }
}

/// <summary>Maps a child's 0..1 progress into a slice of the parent's range.</summary>
internal sealed class ScopedProgress(IJobProgress parent, double rangeStart, double rangeEnd) : IJobProgress
{
    public void Report(double progress, string? subTask = null)
        => parent.Report(rangeStart + Math.Clamp(progress, 0, 1) * (rangeEnd - rangeStart), subTask);
}
