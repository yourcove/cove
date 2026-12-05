using System.Globalization;
using Cove.Api.Services.Health.Checks;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services.Health;

/// <summary>
/// Applies fixes to issues. Inline fixes run within the request; background fixes claim their
/// rows atomically and hand them to a non-exclusive worker job, so several workers can coexist.
/// </summary>
public sealed class FileHealthFixService(
    CoveContext db,
    IJobService jobService,
    IServiceScopeFactory scopeFactory,
    HealthCheckRegistry registry,
    IServiceProvider services,
    ILogger<FileHealthFixService>? logger = null)
{
    internal const string WorkerJobType = "file-health-fix";
    internal const int MaximumIssuesPerRequest = 50_000;
    internal const int WorkerBatchSize = 100;
    internal const string LostWorkerError = "The fix stopped before this issue was processed. Nothing further was changed; apply it again.";
    private const string ClaimPrefix = "~";

    public HealthFixDescriptor? Describe(string fixId) => registry.DescribeFix(fixId);

    public async Task<FileHealthFixResult> ApplyAsync(string fixId, FileHealthFixRequest request, CovePrincipal? principal, CancellationToken ct)
    {
        var fix = registry.GetFix(fixId) ?? throw new ArgumentException($"Unknown fix: {fixId}.");
        await ReconcileLostWorkersAsync(ct);
        var ids = await ResolveIssueIdsAsync(request, principal?.Has(Permissions.FilesRead) == true || principal?.Has(Permissions.All) == true, ct);
        if (ids.Length == 0)
            return new FileHealthFixResult(0, 0, [], null);

        var candidates = await db.FileHealthIssues.AsNoTracking()
            .Where(issue => ids.Contains(issue.Id))
            .Select(issue => new { issue.Id, issue.Status, issue.ApplicableFixes, issue.LastFixStatus })
            .ToListAsync(ct);
        var skipped = new List<FileHealthSkippedIssue>();
        var eligible = new List<long>();
        var found = candidates.ToDictionary(issue => issue.Id);
        foreach (var id in ids)
        {
            if (!found.TryGetValue(id, out var issue))
            {
                skipped.Add(new FileHealthSkippedIssue(id, "The issue no longer exists."));
                continue;
            }
            if (issue.Status == FileHealthIssueStatus.Resolved)
                skipped.Add(new FileHealthSkippedIssue(id, "The issue is already resolved."));
            else if (issue.Status == FileHealthIssueStatus.Ignored && fixId != HealthFixIds.Ignore && fixId != HealthFixIds.RemoveRecord)
                skipped.Add(new FileHealthSkippedIssue(id, "The issue is ignored; restore it first."));
            else if (!issue.ApplicableFixes.Contains(fixId, StringComparer.Ordinal))
                skipped.Add(new FileHealthSkippedIssue(id, "This fix does not apply to the issue."));
            else if (issue.LastFixStatus is FileHealthFixStatus.Queued or FileHealthFixStatus.Processing)
                skipped.Add(new FileHealthSkippedIssue(id, "Another fix is still running for the issue."));
            else
                eligible.Add(id);
        }
        if (eligible.Count == 0)
            return new FileHealthFixResult(0, 0, skipped, null);

        if (!fix.Descriptor.RunsInBackground)
            return await ApplyInlineAsync(fix, eligible, request.Input, principal, skipped, ct);

        var claim = ClaimPrefix + Guid.NewGuid().ToString("N")[..31];
        var queuedAt = DateTime.UtcNow;
        var claimed = 0;
        foreach (var chunk in eligible.Chunk(FileHealthIssueStore.BatchSize))
        {
            claimed += await db.FileHealthIssues
                .Where(issue => chunk.Contains(issue.Id)
                    && issue.Status != FileHealthIssueStatus.Resolved
                    && (issue.LastFixStatus == null || issue.LastFixStatus == FileHealthFixStatus.Succeeded || issue.LastFixStatus == FileHealthFixStatus.Failed))
                .ExecuteUpdateAsync(update => update
                    .SetProperty(issue => issue.LastFixStatus, FileHealthFixStatus.Queued)
                    .SetProperty(issue => issue.LastFixId, fixId)
                    .SetProperty(issue => issue.LastFixError, (string?)null)
                    .SetProperty(issue => issue.LastFixAt, queuedAt)
                    .SetProperty(issue => issue.FixJobId, claim), ct);
        }
        if (claimed == 0)
            return new FileHealthFixResult(0, 0, skipped, null);

        var jobIdSource = new TaskCompletionSource<string>(TaskCreationOptions.RunContinuationsAsynchronously);
        string jobId;
        try
        {
            jobId = jobService.EnqueueFor(
                JobOwner.FromPrincipal(principal),
                WorkerJobType,
                $"Applying fix: {fix.Descriptor.DisplayName}",
                CreateWorker(scopeFactory, fixId, claim, jobIdSource.Task, request.Input, principal),
                "/file-health",
                exclusive: false);
        }
        catch
        {
            await ReleaseClaimAsync(db, claim, FileHealthFixStatus.Failed, LostWorkerError, CancellationToken.None);
            jobIdSource.TrySetCanceled();
            throw;
        }
        jobIdSource.TrySetResult(jobId);
        await db.FileHealthIssues.Where(issue => issue.FixJobId == claim)
            .ExecuteUpdateAsync(update => update.SetProperty(issue => issue.FixJobId, jobId), CancellationToken.None);
        return new FileHealthFixResult(claimed, 0, skipped, jobId);
    }

    private async Task<FileHealthFixResult> ApplyInlineAsync(IHealthFix fix, List<long> eligible, string? input, CovePrincipal? principal, List<FileHealthSkippedIssue> skipped, CancellationToken ct)
    {
        var issues = await db.FileHealthIssues.Where(issue => eligible.Contains(issue.Id)).ToListAsync(ct);
        var sink = new OutcomeSink();
        var context = new HealthFixContext(services, db, principal, input);
        await fix.PrepareAsync(context, NullProgress.Instance, ct);
        await fix.ExecuteAsync(context, issues, sink, NullProgress.Instance, ct);
        db.ChangeTracker.Clear();
        if (fix.Descriptor.Id == HealthFixIds.Ignore)
            return new FileHealthFixResult(0, issues.Count, skipped, null);
        var applied = await RecordOutcomesAsync(db, fix.Descriptor.Id, sink, DateTime.UtcNow, ct);
        await fix.FinalizeAsync(context, applied, NullProgress.Instance, ct);
        skipped.AddRange(sink.SkippedIssues);
        return new FileHealthFixResult(0, applied, skipped, null);
    }

    /// <summary>Resolves a request to concrete issue ids, capped to keep one request bounded.</summary>
    internal async Task<long[]> ResolveIssueIdsAsync(FileHealthFixRequest request, bool searchPaths, CancellationToken ct)
    {
        if (!request.All)
            return (request.IssueIds ?? []).Distinct().Take(MaximumIssuesPerRequest).ToArray();
        var filter = request.Filter ?? new FileHealthIssueFilter();
        var hidden = FileHealthSettings.DisabledCheckIds(services.GetService<CoveConfiguration>(), registry.CheckIds);
        var query = FileHealthIssueQuery.Apply(db.FileHealthIssues.AsNoTracking(), filter with { Status = filter.Status ?? FileHealthIssueStatus.Open }, searchPaths, hidden);
        return await query.OrderBy(issue => issue.Id).Select(issue => issue.Id).Take(MaximumIssuesPerRequest).ToArrayAsync(ct);
    }

    /// <summary>Marks issues whose worker job is no longer alive as failed so they can be retried. Returns how many changed.</summary>
    public async Task<int> ReconcileLostWorkersAsync(CancellationToken ct)
    {
        var jobIds = await db.FileHealthIssues.AsNoTracking()
            .Where(issue => issue.FixJobId != null && (issue.LastFixStatus == FileHealthFixStatus.Queued || issue.LastFixStatus == FileHealthFixStatus.Processing))
            .Select(issue => issue.FixJobId!)
            .Distinct()
            .ToListAsync(ct);
        // Rows another path resolved keep no claim; anything still marked in flight without one is stale.
        var released = await db.FileHealthIssues
            .Where(issue => issue.FixJobId == null && (issue.LastFixStatus == FileHealthFixStatus.Queued || issue.LastFixStatus == FileHealthFixStatus.Processing))
            .ExecuteUpdateAsync(update => update
                .SetProperty(issue => issue.LastFixStatus, FileHealthFixStatus.Failed)
                .SetProperty(issue => issue.LastFixError, LostWorkerError), ct);
        foreach (var jobId in jobIds)
        {
            if (jobId.StartsWith(ClaimPrefix, StringComparison.Ordinal)) continue;
            var job = jobService.GetJob(jobId);
            if (job is { Status: JobStatus.Pending or JobStatus.Running }) continue;
            released += await ReleaseClaimAsync(db, jobId, FileHealthFixStatus.Failed, LostWorkerError, ct);
        }
        return released;
    }

    private static Task<int> ReleaseClaimAsync(CoveContext context, string claim, FileHealthFixStatus status, string? error, CancellationToken ct)
        => context.FileHealthIssues
            .Where(issue => issue.FixJobId == claim && (issue.LastFixStatus == FileHealthFixStatus.Queued || issue.LastFixStatus == FileHealthFixStatus.Processing))
            .ExecuteUpdateAsync(update => update
                .SetProperty(issue => issue.LastFixStatus, status)
                .SetProperty(issue => issue.LastFixError, error)
                .SetProperty(issue => issue.FixJobId, (string?)null), ct);

    private static Func<IJobProgress, CancellationToken, Task> CreateWorker(
        IServiceScopeFactory scopeFactory,
        string fixId,
        string claim,
        Task<string> jobIdTask,
        string? input,
        CovePrincipal? principal)
        => async (progress, ct) =>
        {
            var jobId = await jobIdTask;
            var succeeded = 0;
            var failed = 0;
            var skipped = 0;
            try
            {
                using (var scope = scopeFactory.CreateScope())
                {
                    scope.ServiceProvider.GetRequiredService<ICurrentPrincipalAccessor>().Set(principal);
                    var scopedDb = scope.ServiceProvider.GetRequiredService<CoveContext>();
                    var fix = scope.ServiceProvider.GetRequiredService<HealthCheckRegistry>().GetFix(fixId) ?? throw new InvalidOperationException($"Fix {fixId} is no longer registered.");
                    try
                    {
                        await fix.PrepareAsync(new HealthFixContext(scope.ServiceProvider, scopedDb, principal, input), progress, ct);
                    }
                    catch (Exception ex) when (ex is not OperationCanceledException)
                    {
                        // Nothing was attempted for any issue, so each one carries the reason and can be retried.
                        // The request may not have swapped the claim token for the job id yet, so both are released.
                        var message = FileHealthIssueStore.Truncate(ex.Message, 2_000);
                        await ReleaseClaimAsync(scopedDb, jobId, FileHealthFixStatus.Failed, message, CancellationToken.None);
                        await ReleaseClaimAsync(scopedDb, claim, FileHealthFixStatus.Failed, message, CancellationToken.None);
                        throw;
                    }
                }
                var total = 0;
                while (true)
                {
                    ct.ThrowIfCancellationRequested();
                    using var scope = scopeFactory.CreateScope();
                    var accessor = scope.ServiceProvider.GetRequiredService<ICurrentPrincipalAccessor>();
                    accessor.Set(principal);
                    var scopedDb = scope.ServiceProvider.GetRequiredService<CoveContext>();
                    var scopedRegistry = scope.ServiceProvider.GetRequiredService<HealthCheckRegistry>();
                    var fix = scopedRegistry.GetFix(fixId) ?? throw new InvalidOperationException($"Fix {fixId} is no longer registered.");
                    // The worker starts immediately, possibly before the request swapped the claim token for the
                    // job id, so rows are matched on either.
                    var batch = await scopedDb.FileHealthIssues
                        .Where(issue => (issue.FixJobId == jobId || issue.FixJobId == claim) && issue.LastFixStatus == FileHealthFixStatus.Queued)
                        .OrderBy(issue => issue.Id)
                        .Take(WorkerBatchSize)
                        .ToListAsync(ct);
                    if (batch.Count == 0) break;
                    if (total == 0)
                        total = await scopedDb.FileHealthIssues.CountAsync(issue => issue.FixJobId == jobId || issue.FixJobId == claim, ct);
                    var batchIds = batch.Select(issue => issue.Id).ToArray();
                    await scopedDb.FileHealthIssues.Where(issue => batchIds.Contains(issue.Id))
                        .ExecuteUpdateAsync(update => update
                            .SetProperty(issue => issue.LastFixStatus, FileHealthFixStatus.Processing)
                            .SetProperty(issue => issue.FixJobId, jobId), ct);
                    progress.Report((double)(succeeded + failed + skipped) / Math.Max(total, 1),
                        $"Applying {fix.Descriptor.DisplayName} ({(succeeded + failed + skipped).ToString(CultureInfo.InvariantCulture)}/{total.ToString(CultureInfo.InvariantCulture)})");

                    var sink = new OutcomeSink();
                    var context = new HealthFixContext(scope.ServiceProvider, scopedDb, principal, input);
                    try
                    {
                        await fix.ExecuteAsync(context, batch, sink, progress, ct);
                    }
                    catch (OperationCanceledException) when (ct.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        scope.ServiceProvider.GetService<ILogger<FileHealthFixService>>()?.LogWarning(ex, "Fix {FixId} failed for a batch of issues.", fixId);
                        foreach (var issue in batch)
                            if (!sink.Has(issue.Id)) sink.Failed(issue.Id, ex.Message);
                    }
                    foreach (var issue in batch)
                        if (!sink.Has(issue.Id)) sink.Failed(issue.Id, "The fix did not report an outcome for this issue.");
                    scopedDb.ChangeTracker.Clear();
                    await RecordOutcomesAsync(scopedDb, fixId, sink, DateTime.UtcNow, CancellationToken.None);
                    succeeded += sink.SucceededCount;
                    failed += sink.FailedCount;
                    skipped += sink.SkippedIssues.Count;
                }
            }
            catch (OperationCanceledException)
            {
                using var scope = scopeFactory.CreateScope();
                await ReleaseClaimAsync(scope.ServiceProvider.GetRequiredService<CoveContext>(), jobId, FileHealthFixStatus.Failed, "The fix was cancelled before this issue was processed.", CancellationToken.None);
                throw;
            }
            catch
            {
                using var scope = scopeFactory.CreateScope();
                await ReleaseClaimAsync(scope.ServiceProvider.GetRequiredService<CoveContext>(), jobId, FileHealthFixStatus.Failed, LostWorkerError, CancellationToken.None);
                throw;
            }
            finally
            {
                // Batches that completed already changed the library, so the finalize step (for example the
                // derived-count recompute) must run even when the job stopped early; it cannot be cancelled.
                if (succeeded > 0)
                {
                    using var scope = scopeFactory.CreateScope();
                    var accessor = scope.ServiceProvider.GetRequiredService<ICurrentPrincipalAccessor>();
                    accessor.Set(principal);
                    var fix = scope.ServiceProvider.GetRequiredService<HealthCheckRegistry>().GetFix(fixId);
                    if (fix is not null)
                        await fix.FinalizeAsync(new HealthFixContext(scope.ServiceProvider, scope.ServiceProvider.GetRequiredService<CoveContext>(), principal, input), succeeded, progress, CancellationToken.None);
                }
            }
            var summary = $"Fixed {succeeded.ToString(CultureInfo.InvariantCulture)} issues";
            if (failed > 0) summary += $", {failed.ToString(CultureInfo.InvariantCulture)} failed";
            if (skipped > 0) summary += $", {skipped.ToString(CultureInfo.InvariantCulture)} skipped";
            progress.SetSummary(summary);
        };

    /// <summary>Persists per-issue outcomes; success resolves the issue with a fixed:&lt;id&gt; reason.</summary>
    internal static async Task<int> RecordOutcomesAsync(CoveContext context, string fixId, OutcomeSink sink, DateTime now, CancellationToken ct)
    {
        var applied = 0;
        var fixedReason = FileHealthIssueStore.FixedReason(fixId);
        foreach (var (issueId, note) in sink.Succeeded_)
        {
            applied += await context.FileHealthIssues.Where(issue => issue.Id == issueId).ExecuteUpdateAsync(update => update
                .SetProperty(issue => issue.Status, FileHealthIssueStatus.Resolved)
                .SetProperty(issue => issue.ResolvedAt, now)
                .SetProperty(issue => issue.ResolvedReason, fixedReason)
                .SetProperty(issue => issue.LastFixId, fixId)
                .SetProperty(issue => issue.LastFixStatus, FileHealthFixStatus.Succeeded)
                .SetProperty(issue => issue.LastFixError, note)
                .SetProperty(issue => issue.LastFixAt, now)
                .SetProperty(issue => issue.FixJobId, (string?)null), ct);
        }
        foreach (var (issueId, error) in sink.Failed_)
        {
            var message = FileHealthIssueStore.Truncate(error, 2_000);
            await context.FileHealthIssues.Where(issue => issue.Id == issueId).ExecuteUpdateAsync(update => update
                .SetProperty(issue => issue.LastFixId, fixId)
                .SetProperty(issue => issue.LastFixStatus, FileHealthFixStatus.Failed)
                .SetProperty(issue => issue.LastFixError, message)
                .SetProperty(issue => issue.LastFixAt, now)
                .SetProperty(issue => issue.FixJobId, (string?)null), ct);
        }
        foreach (var skippedIssue in sink.SkippedIssues)
        {
            var message = FileHealthIssueStore.Truncate(skippedIssue.Reason, 2_000);
            await context.FileHealthIssues.Where(issue => issue.Id == skippedIssue.IssueId).ExecuteUpdateAsync(update => update
                .SetProperty(issue => issue.LastFixId, fixId)
                .SetProperty(issue => issue.LastFixStatus, FileHealthFixStatus.Failed)
                .SetProperty(issue => issue.LastFixError, message)
                .SetProperty(issue => issue.LastFixAt, now)
                .SetProperty(issue => issue.FixJobId, (string?)null), ct);
        }
        return applied;
    }

    internal sealed class OutcomeSink : IHealthFixOutcomeSink
    {
        private readonly HashSet<long> seen = [];
        internal readonly List<(long IssueId, string? Note)> Succeeded_ = [];
        internal readonly List<(long IssueId, string Error)> Failed_ = [];
        internal readonly List<FileHealthSkippedIssue> SkippedIssues = [];

        public int SucceededCount => Succeeded_.Count;
        public int FailedCount => Failed_.Count;
        public bool Has(long issueId) => seen.Contains(issueId);

        public void Succeeded(long issueId, string? note = null)
        {
            if (seen.Add(issueId)) Succeeded_.Add((issueId, note));
        }

        public void Failed(long issueId, string error)
        {
            if (seen.Add(issueId)) Failed_.Add((issueId, error));
        }

        public void Skipped(long issueId, string reason)
        {
            if (seen.Add(issueId)) SkippedIssues.Add(new FileHealthSkippedIssue(issueId, reason));
        }
    }
}

/// <summary>Shared filter translation for the issue list, summary and bulk fixes.</summary>
internal static class FileHealthIssueQuery
{
    /// <summary>Applies <paramref name="filter"/>. Issues of <paramref name="disabledCheckIds"/> are left out unless the filter asks for them.</summary>
    public static IQueryable<FileHealthIssue> Apply(IQueryable<FileHealthIssue> query, FileHealthIssueFilter filter, bool searchPaths = true, IReadOnlyCollection<string>? disabledCheckIds = null)
    {
        if (!string.IsNullOrWhiteSpace(filter.CheckId)) query = query.Where(issue => issue.CheckId == filter.CheckId);
        else if (!filter.IncludeDisabledChecks && disabledCheckIds is { Count: > 0 })
        {
            var disabled = disabledCheckIds.ToArray();
            query = query.Where(issue => !disabled.Contains(issue.CheckId));
        }
        if (filter.Status is { } status) query = query.Where(issue => issue.Status == status);
        if (!string.IsNullOrWhiteSpace(filter.Code)) query = query.Where(issue => issue.Code == filter.Code);
        if (!string.IsNullOrWhiteSpace(filter.EntityKind)) query = query.Where(issue => issue.EntityKind == filter.EntityKind);
        if (filter.EntityId is { } entityId) query = query.Where(issue => issue.EntityId == entityId);
        if (!string.IsNullOrWhiteSpace(filter.Query))
        {
            var escaped = filter.Query.Trim().Replace("\\", "\\\\").Replace("%", "\\%").Replace("_", "\\_");
            var pattern = $"%{escaped}%";
            // Path and detail both hold paths (detail quotes ffprobe and IO errors), so callers without file read
            // access get no search at all rather than a way to probe for paths.
            query = searchPaths
                ? query.Where(issue => (issue.Path != null && EF.Functions.Like(issue.Path, pattern, "\\"))
                    || (issue.Detail != null && EF.Functions.Like(issue.Detail, pattern, "\\")))
                : query.Where(_ => false);
        }
        if (!string.IsNullOrWhiteSpace(filter.FixId))
        {
            var fixId = filter.FixId;
            query = query.Where(issue => issue.ApplicableFixes.Contains(fixId));
        }
        if (filter.Fixable is { } fixable)
        {
            // "Fixable" means an automatic fix beyond merely acknowledging the issue.
            // Expressed with count and contains because a predicate lambda over the array does not translate on PostgreSQL.
            query = fixable
                ? query.Where(issue => issue.ApplicableFixes.Count() > 1 || (issue.ApplicableFixes.Count() == 1 && !issue.ApplicableFixes.Contains(HealthFixIds.Ignore)))
                : query.Where(issue => issue.ApplicableFixes.Count() == 0 || (issue.ApplicableFixes.Count() == 1 && issue.ApplicableFixes.Contains(HealthFixIds.Ignore)));
        }
        if (filter.FixFailed is { } fixFailed)
            query = fixFailed ? query.Where(issue => issue.LastFixStatus == FileHealthFixStatus.Failed) : query.Where(issue => issue.LastFixStatus != FileHealthFixStatus.Failed);
        return query;
    }
}
