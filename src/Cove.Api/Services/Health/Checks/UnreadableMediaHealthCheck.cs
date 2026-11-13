using System.Runtime.CompilerServices;
using Cove.Core.Common;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services.Health.Checks;

/// <summary>
/// Probes media files with the same validator the scan uses, so a file the scan would refuse to
/// import (ffprobe rejects it, or its container is shorter than it declares) surfaces as an issue.
/// Probing a whole library is slow, so by default only open issues are re-probed; the scan validates new and changed files itself, and the <c>probeMode</c> option <c>full</c> probes every media file.
/// </summary>
internal sealed class UnreadableMediaHealthCheck(IScanFileValidator validator) : IHealthCheck
{
    public const string ProbeInvalidCode = "probe-invalid";
    public const string ProbeFailedCode = "probe-failed";
    public const string ContainerTruncatedCode = "container-truncated";
    public const string ProbeModeOption = "probeMode";
    public const string OpenIssuesOnlyMode = "openIssuesOnly";
    public const string FullMode = "full";

    // Remove record is deliberately absent: it only removes records whose files are gone, and these files exist.
    internal static readonly string[] Fixes = [HealthFixIds.Reprobe, HealthFixIds.Ignore];

    public HealthCheckDescriptor Descriptor { get; } = new(
        HealthCheckIds.UnreadableMedia,
        "Unreadable media",
        "Video, audio and image files that exist on disk but cannot be read: ffprobe rejects them or their container is truncated.",
        [HealthEntityKinds.Video, HealthEntityKinds.Audio, HealthEntityKinds.Image],
        Fixes);

    // Member-initialized (not a positional record) so EF can compose the paging filter over the projection.
    private sealed class Candidate
    {
        public required string EntityKind { get; init; }
        public int EntityId { get; init; }
        public int FileId { get; init; }
        public required string Path { get; init; }
    }

    public async IAsyncEnumerable<HealthFinding> ExecuteAsync(HealthCheckContext context, IJobProgress progress, [EnumeratorCancellation] CancellationToken ct)
    {
        var mode = context.Option(ProbeModeOption) ?? OpenIssuesOnlyMode;
        var probed = new HashSet<int>();
        // A file on an unreachable library folder cannot be probed. Its issues stay as recorded and it is not swept.
        context.PreservedPaths.AddRange(context.Roots.UnreachableRoots().Select(root => root.Path));

        // Every open issue is re-probed in every mode, so a completed run closes exactly the ones that
        // recovered and never one it merely did not look at.
        var openQuery = context.Db.FileHealthIssues.AsNoTracking()
            .Where(issue => issue.CheckId == HealthCheckIds.UnreadableMedia && issue.Status == FileHealthIssueStatus.Open);
        var openCount = await openQuery.CountAsync(ct);
        var index = 0;
        long? afterId = null;
        while (true)
        {
        var open = await openQuery.Where(issue => afterId == null || issue.Id > afterId).OrderBy(issue => issue.Id).Take(LibraryFileInspector.BatchSize).ToListAsync(ct);
        if (open.Count == 0) break;
        afterId = open[^1].Id;
        foreach (var issue in open)
        {
            ct.ThrowIfCancellationRequested();
            progress.Report(0.4 * index++ / Math.Max(openCount, 1), $"Re-probing {openCount} unreadable files");
            if (issue.Path is not null && (!context.InScope(issue.Path) || context.Roots.UnreachableRootFor(issue.Path) is not null)) continue;
            var candidate = await LoadCandidateAsync(context.Db, issue.FileId, ct);
            if (candidate is null)
            {
                // Archive entries cannot be probed; keep their issue as recorded rather than closing it.
                if (issue.FileId > 0 && await context.Db.Set<BaseFileEntity>().AsNoTracking().AnyAsync(file => file.Id == issue.FileId, ct))
                    yield return new HealthFinding(issue.EntityKind, issue.EntityId, issue.FileId, issue.Code, issue.Path, issue.Detail, issue.DataJson, issue.ApplicableFixes);
                continue;
            }
            probed.Add(candidate.FileId);
            var finding = await ProbeAsync(candidate, ct);
            if (finding is not null) yield return finding;
        }
        }

        // Anything but an explicit full sweep only re-probes open issues, so an unknown or retired mode never turns into a slow library-wide probe.
        if (mode != FullMode)
        {
            progress.Report(1, $"Re-probed {openCount} unreadable files");
            yield break;
        }

        var total = 0;
        var checkedCount = 0;
        await foreach (var candidate in EnumerateCandidatesAsync(context, ct))
        {
            ct.ThrowIfCancellationRequested();
            total++;
            if (context.Roots.UnreachableRootFor(candidate.Path) is not null || !probed.Add(candidate.FileId)) continue;
            checkedCount++;
            if (checkedCount % 25 == 0)
                progress.Report(0.7, $"Probed {checkedCount} media files ({total} inspected)");
            var finding = await ProbeAsync(candidate, ct);
            if (finding is not null) yield return finding;
        }
        progress.Report(1, $"Probed {checkedCount} media files");
    }

    private static async IAsyncEnumerable<Candidate> EnumerateCandidatesAsync(HealthCheckContext context, [EnumeratorCancellation] CancellationToken ct)
    {
        var db = context.Db;
        var sources = new (string Kind, IQueryable<Candidate> Query)[]
        {
            (HealthEntityKinds.Video, db.VideoFiles.AsNoTracking().Where(file => file.VideoId != null && file.ZipFileId == null)
                .Select(file => new Candidate { EntityKind = HealthEntityKinds.Video, EntityId = file.VideoId!.Value, FileId = file.Id, Path = file.Path })),
            (HealthEntityKinds.Audio, db.AudioFiles.AsNoTracking().Where(file => file.AudioId != null && file.ZipFileId == null)
                .Select(file => new Candidate { EntityKind = HealthEntityKinds.Audio, EntityId = file.AudioId!.Value, FileId = file.Id, Path = file.Path })),
            (HealthEntityKinds.Image, db.ImageFiles.AsNoTracking().Where(file => file.ImageId != null && file.ZipFileId == null)
                .Select(file => new Candidate { EntityKind = HealthEntityKinds.Image, EntityId = file.ImageId!.Value, FileId = file.Id, Path = file.Path })),
        };
        foreach (var (_, query) in sources)
        {
            int? afterId = null;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var page = await query.Where(file => afterId == null || file.FileId > afterId)
                    .OrderBy(file => file.FileId).Take(LibraryFileInspector.BatchSize).ToListAsync(ct);
                if (page.Count == 0) break;
                afterId = page[^1].FileId;
                foreach (var candidate in page)
                    if (context.InScope(candidate.Path))
                        yield return candidate;
            }
        }
    }

    private static async Task<Candidate?> LoadCandidateAsync(CoveContext db, int fileId, CancellationToken ct)
    {
        if (fileId == 0) return null;
        var video = await db.VideoFiles.AsNoTracking().Where(file => file.Id == fileId && file.VideoId != null && file.ZipFileId == null)
            .Select(file => new Candidate { EntityKind = HealthEntityKinds.Video, EntityId = file.VideoId!.Value, FileId = file.Id, Path = file.Path }).FirstOrDefaultAsync(ct);
        if (video is not null) return video;
        var audio = await db.AudioFiles.AsNoTracking().Where(file => file.Id == fileId && file.AudioId != null && file.ZipFileId == null)
            .Select(file => new Candidate { EntityKind = HealthEntityKinds.Audio, EntityId = file.AudioId!.Value, FileId = file.Id, Path = file.Path }).FirstOrDefaultAsync(ct);
        if (audio is not null) return audio;
        return await db.ImageFiles.AsNoTracking().Where(file => file.Id == fileId && file.ImageId != null && file.ZipFileId == null)
            .Select(file => new Candidate { EntityKind = HealthEntityKinds.Image, EntityId = file.ImageId!.Value, FileId = file.Id, Path = file.Path }).FirstOrDefaultAsync(ct);
    }

    private async Task<HealthFinding?> ProbeAsync(Candidate candidate, CancellationToken ct)
    {
        var nativePath = FilesystemPaths.ToNativePath(candidate.Path);
        var info = new FileInfo(nativePath);
        // Missing files belong to the missing-files check.
        if (!info.Exists) return null;
        var kind = candidate.EntityKind switch
        {
            HealthEntityKinds.Video => ScanMediaKind.Video,
            HealthEntityKinds.Audio => ScanMediaKind.Audio,
            _ => ScanMediaKind.Image,
        };
        var validation = await validator.ValidateAsync(nativePath, info.Length, ScanPath.NormalizeFileModTime(info.LastWriteTimeUtc), kind, ct);
        if (validation.Status is ScanFileValidationStatus.Ready or ScanFileValidationStatus.Deferred)
            return null;
        return Describe(candidate.EntityKind, candidate.EntityId, candidate.FileId, candidate.Path, validation);
    }

    /// <summary>Turns a validator verdict into a finding; shared with the scan's passive recording.</summary>
    internal static HealthFinding Describe(string entityKind, int entityId, int fileId, string path, ScanFileValidationResult validation)
    {
        var reason = validation.Reason ?? "the file could not be validated";
        var code = reason.Contains("shorter than", StringComparison.OrdinalIgnoreCase) ? ContainerTruncatedCode
            : validation.Status == ScanFileValidationStatus.Invalid ? ProbeInvalidCode
            : ProbeFailedCode;
        return new HealthFinding(entityKind, entityId, fileId, code, path, reason, null, Fixes);
    }

    public async Task<HealthFinding?> ReprobeAsync(HealthCheckContext context, FileHealthIssue issue, CancellationToken ct)
    {
        var candidate = await LoadCandidateAsync(context.Db, issue.FileId, ct);
        if (candidate is null) return null;
        // The file cannot be probed while its library folder is unreachable, so the issue stays as recorded.
        if (context.Roots.UnreachableRootFor(candidate.Path) is not null)
            return new HealthFinding(issue.EntityKind, issue.EntityId, issue.FileId, issue.Code, issue.Path, issue.Detail, issue.DataJson, issue.ApplicableFixes);
        return await ProbeAsync(candidate, ct);
    }
}
