using Cove.Core.Entities;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services.Health;

/// <summary>Upserts findings into long-lived issues and closes issues that stopped applying.</summary>
internal static class FileHealthIssueStore
{
    internal const int BatchSize = 256;
    public const string NotFoundReason = "auto:not-found";
    public const string ValidatedReason = "auto:validated";
    public const string RelinkedReason = "auto:relinked";
    public const string RecordRemovedReason = "auto:record-removed";
    public const string GeneratedReason = "auto:generated";
    public const string UserReason = "user";
    public static string FixedReason(string fixId) => $"fixed:{fixId}";

    internal sealed record UpsertCounts(int New, int StillPresent);

    /// <summary>
    /// Records a batch of findings for one check. Open and ignored issues are refreshed, resolved
    /// issues reopen as a recurrence, and unknown findings become new open issues.
    /// </summary>
    public static async Task<UpsertCounts> UpsertAsync(
        CoveContext db,
        string checkId,
        IReadOnlyList<HealthFinding> findings,
        Guid? runId,
        DateTime now,
        CancellationToken ct)
    {
        var created = 0;
        var refreshed = 0;
        // A path issue needs its key to be told apart from the others at entity 0; a row issue must not have one.
        if (findings.FirstOrDefault(finding => HealthEntityKinds.IsPathSubject(finding.EntityKind) != (finding.SubjectKey is not null)) is { } unkeyed)
            throw new ArgumentException($"A {unkeyed.EntityKind} finding needs a subject key exactly when its kind is a path.", nameof(findings));
        foreach (var batch in findings.Chunk(BatchSize))
        {
            var entityIds = batch.Where(finding => finding.SubjectKey is null).Select(finding => finding.EntityId).Distinct().ToArray();
            var subjectKeys = batch.Select(finding => finding.SubjectKey).OfType<string>().Distinct().ToArray();
            var existing = await db.FileHealthIssues
                .Where(issue => issue.CheckId == checkId
                    && ((issue.SubjectKey == null && entityIds.Contains(issue.EntityId)) || (issue.SubjectKey != null && subjectKeys.Contains(issue.SubjectKey))))
                .ToListAsync(ct);
            var index = existing.ToDictionary(issue => Key(issue));
            foreach (var finding in batch.DistinctBy(finding => Key(finding)))
            {
                var fixes = finding.ApplicableFixes.ToArray();
                if (index.TryGetValue(Key(finding), out var issue))
                {
                    if (issue.Status == FileHealthIssueStatus.Resolved)
                    {
                        issue.Status = FileHealthIssueStatus.Open;
                        issue.FirstSeenAt = now;
                        issue.FirstSeenRunId = runId;
                        issue.ResolvedAt = null;
                        issue.ResolvedReason = null;
                        issue.LastFixId = null;
                        issue.LastFixStatus = null;
                        issue.LastFixError = null;
                        issue.LastFixAt = null;
                        issue.FixJobId = null;
                        created++;
                    }
                    else
                    {
                        refreshed++;
                    }
                    issue.Code = finding.Code;
                    issue.LastSeenAt = now;
                    issue.LastSeenRunId = runId ?? issue.LastSeenRunId;
                    issue.Path = Truncate(finding.Path, 4_096) ?? issue.Path;
                    issue.Detail = Truncate(finding.Detail, 2_000);
                    issue.DataJson = Truncate(finding.DataJson, 8_000);
                    issue.ApplicableFixes = fixes;
                    continue;
                }
                db.FileHealthIssues.Add(new FileHealthIssue
                {
                    CheckId = checkId,
                    EntityKind = finding.EntityKind,
                    EntityId = finding.EntityId,
                    FileId = finding.FileId,
                    SubjectKey = finding.SubjectKey,
                    Code = finding.Code,
                    Path = Truncate(finding.Path, 4_096),
                    Detail = Truncate(finding.Detail, 2_000),
                    DataJson = Truncate(finding.DataJson, 8_000),
                    ApplicableFixes = fixes,
                    Status = FileHealthIssueStatus.Open,
                    FirstSeenAt = now,
                    FirstSeenRunId = runId,
                    LastSeenAt = now,
                    LastSeenRunId = runId,
                });
                created++;
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
        return new UpsertCounts(created, refreshed);
    }

    // Mirrors the two unique indexes. A path issue is one issue per path whatever its code, so a file whose verdict changes
    // between scans keeps a single issue; row issues are distinct per code.
    private static (string Kind, int EntityId, int FileId, string? Code, string? SubjectKey) Key(FileHealthIssue issue)
        => issue.SubjectKey is null ? (issue.EntityKind, issue.EntityId, issue.FileId, issue.Code, null) : (issue.EntityKind, 0, 0, null, issue.SubjectKey);

    private static (string Kind, int EntityId, int FileId, string? Code, string? SubjectKey) Key(HealthFinding finding)
        => finding.SubjectKey is null ? (finding.EntityKind, finding.EntityId, finding.FileId, finding.Code, null) : (finding.EntityKind, 0, 0, null, finding.SubjectKey);

    /// <summary>
    /// Closes open issues of a check that a completed run did not report again, within the run's scope. Issues under
    /// <paramref name="preservedPaths"/> stay open because the run could not look at them; the library-folder issue
    /// that explains why is still closed normally. An issue seen since <paramref name="checkStartedAt"/> stays open
    /// too: a scan or generate job running alongside recorded it, possibly about something the run never looks at.
    /// </summary>
    public static async Task<int> ResolveUnseenAsync(
        CoveContext db,
        string checkId,
        Guid runId,
        IReadOnlyList<string> includePaths,
        IReadOnlyCollection<string>? closableCodes,
        DateTime now,
        CancellationToken ct,
        DateTime checkStartedAt,
        IReadOnlyList<string>? preservedPaths = null)
    {
        preservedPaths ??= [];
        // Only codes the run could have re-reported may close; an empty set closes nothing.
        if (closableCodes is { Count: 0 }) return 0;
        var unseen = db.FileHealthIssues.Where(issue => issue.CheckId == checkId
            && issue.Status == FileHealthIssueStatus.Open
            && (issue.LastSeenRunId == null || issue.LastSeenRunId != runId)
            && issue.LastSeenAt < checkStartedAt);
        if (closableCodes is not null)
        {
            var codes = closableCodes.ToArray();
            unseen = unseen.Where(issue => codes.Contains(issue.Code));
        }
        if (includePaths.Count == 0 && preservedPaths.Count == 0)
            return await ResolveAsync(db, unseen, NotFoundReason, now, ct);

        var resolved = 0;
        long? afterId = null;
        while (true)
        {
            var page = await unseen.AsNoTracking().Where(issue => afterId == null || issue.Id > afterId)
                .OrderBy(issue => issue.Id).Take(BatchSize).Select(issue => new { issue.Id, issue.Path, issue.EntityKind }).ToListAsync(ct);
            if (page.Count == 0) return resolved;
            afterId = page[^1].Id;
            var ids = page
                .Where(issue => includePaths.Count == 0 || (issue.Path != null && GeneratePathFilter.Contains(issue.Path, includePaths)))
                .Where(issue => preservedPaths.Count == 0 || issue.EntityKind == HealthEntityKinds.LibraryPath
                    || issue.Path == null || !preservedPaths.Any(root => LibraryRootAvailability.IsUnder(issue.Path, root)))
                .Select(issue => issue.Id).ToArray();
            if (ids.Length > 0)
                resolved += await ResolveAsync(db, db.FileHealthIssues.Where(issue => ids.Contains(issue.Id)), NotFoundReason, now, ct);
        }
    }

    public static Task<int> ResolveForFilesAsync(CoveContext db, IReadOnlyCollection<int> fileIds, string[]? checkIds, string reason, DateTime now, CancellationToken ct)
    {
        var ids = fileIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0) return Task.FromResult(0);
        var query = db.FileHealthIssues.Where(issue => ids.Contains(issue.FileId) && issue.Status != FileHealthIssueStatus.Resolved);
        if (checkIds is { Length: > 0 }) query = query.Where(issue => checkIds.Contains(issue.CheckId));
        return ResolveAsync(db, query, reason, now, ct);
    }

    public static Task<int> ResolveForEntitiesAsync(CoveContext db, string entityKind, IReadOnlyCollection<int> entityIds, string[]? checkIds, string reason, DateTime now, CancellationToken ct)
    {
        var ids = entityIds.Distinct().ToArray();
        if (ids.Length == 0) return Task.FromResult(0);
        var query = db.FileHealthIssues.Where(issue => issue.EntityKind == entityKind && ids.Contains(issue.EntityId) && issue.Status != FileHealthIssueStatus.Resolved);
        if (checkIds is { Length: > 0 }) query = query.Where(issue => checkIds.Contains(issue.CheckId));
        return ResolveAsync(db, query, reason, now, ct);
    }

    public static async Task<int> ResolveAsync(CoveContext db, IQueryable<FileHealthIssue> issues, string reason, DateTime now, CancellationToken ct)
    {
        if (db.Database.IsRelational())
        {
            return await issues.ExecuteUpdateAsync(update => update
                .SetProperty(issue => issue.Status, FileHealthIssueStatus.Resolved)
                .SetProperty(issue => issue.ResolvedAt, now)
                .SetProperty(issue => issue.ResolvedReason, reason)
                .SetProperty(issue => issue.FixJobId, (string?)null)
                // A resolved issue must not stay "queued" for a worker that will never see it again.
                .SetProperty(issue => issue.LastFixStatus, issue => issue.LastFixStatus == FileHealthFixStatus.Queued || issue.LastFixStatus == FileHealthFixStatus.Processing ? null : issue.LastFixStatus), ct);
        }
        var list = await issues.ToListAsync(ct);
        foreach (var issue in list)
        {
            issue.Status = FileHealthIssueStatus.Resolved;
            issue.ResolvedAt = now;
            issue.ResolvedReason = reason;
            issue.FixJobId = null;
            if (issue.LastFixStatus is FileHealthFixStatus.Queued or FileHealthFixStatus.Processing) issue.LastFixStatus = null;
        }
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        return list.Count;
    }
    /// <summary>
    /// Deletes resolved issues older than the run retention. Issues belong to no run, so expiring runs never
    /// removes them; without this every finding ever closed would stay in the table. Open and ignored issues are kept.
    /// </summary>
    public static async Task<int> PruneResolvedAsync(CoveContext db, DateTime now, CancellationToken ct)
    {
        var cutoff = now - FileHealthRunService.RunRetention;
        var stale = db.FileHealthIssues.Where(issue => issue.Status == FileHealthIssueStatus.Resolved && issue.ResolvedAt < cutoff);
        if (db.Database.IsRelational())
            return await stale.ExecuteDeleteAsync(ct);
        var list = await stale.ToListAsync(ct);
        db.FileHealthIssues.RemoveRange(list);
        await db.SaveChangesAsync(ct);
        return list.Count;
    }

    internal static string? Truncate(string? value, int max)
        => value is null || value.Length <= max ? value : value[..max];
}
