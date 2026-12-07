using System.Runtime.CompilerServices;
using System.Text.Json;
using Cove.Api.Services.Health.Fixes;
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
    // No rescan: once a repaired file reads, the next scan imports it, and a whole-library scan is a heavy way to get there.
    internal static readonly string[] UnimportedFixes = [HealthFixIds.Reprobe, HealthFixIds.Ignore];

    public HealthCheckDescriptor Descriptor { get; } = new(
        HealthCheckIds.UnreadableMedia,
        "Unreadable media",
        "Media files that exist on disk but cannot be read: ffprobe rejects them or their container is truncated. Includes files the scan refused to import, which are not in the library.",
        [HealthEntityKinds.Video, HealthEntityKinds.Audio, HealthEntityKinds.Image, HealthEntityKinds.Unimported],
        Fixes);

    // Member-initialized (not a positional record) so EF can compose the paging filter over the projection.
    private sealed class Candidate
    {
        public required string EntityKind { get; init; }
        public int EntityId { get; init; }
        public int FileId { get; init; }
        public required string Path { get; init; }
    }

    // Only a full sweep probes files that have no issue yet; the default mode re-probes the known ones.
    public bool CoversLibrary(IReadOnlyDictionary<string, string> options)
        => options.GetValueOrDefault(ProbeModeOption) == FullMode;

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
            if (issue.EntityKind == HealthEntityKinds.Unimported)
            {
                if (await ProbeUnimportedAsync(context, issue, ct) is { } unimported) yield return unimported;
                continue;
            }
            var candidate = await LoadCandidateAsync(context.Db, issue.FileId, ct);
            if (candidate is null)
            {
                // Archive entries cannot be probed; keep their issue as recorded rather than closing it.
                if (issue.FileId > 0 && await context.Db.Set<BaseFileEntity>().AsNoTracking().AnyAsync(file => file.Id == issue.FileId, ct))
                    yield return new HealthFinding(issue.EntityKind, issue.EntityId, issue.FileId, issue.Code, issue.Path, issue.Detail, issue.DataJson, issue.ApplicableFixes, issue.SubjectKey);
                continue;
            }
            probed.Add(candidate.FileId);
            var finding = await ProbeAsync(candidate, ct, issue);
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

    /// <summary>
    /// Validates a library file now. A validator that fails (no ffprobe, a timeout, a read error) says nothing about the
    /// file, so it never opens an issue, and an issue being re-probed stays as recorded rather than changing or closing.
    /// </summary>
    private async Task<HealthFinding?> ProbeAsync(Candidate candidate, CancellationToken ct, FileHealthIssue? existing = null)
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
        if (validation.Status != ScanFileValidationStatus.Invalid)
            return existing is null ? null : Keep(existing);
        return Describe(candidate.EntityKind, candidate.EntityId, candidate.FileId, candidate.Path, validation);
    }

    private static HealthFinding Keep(FileHealthIssue issue)
        => new(issue.EntityKind, issue.EntityId, issue.FileId, issue.Code, issue.Path, issue.Detail, issue.DataJson, issue.ApplicableFixes, issue.SubjectKey);

    /// <summary>Turns a validator verdict into a finding; shared with the scan's passive recording.</summary>
    internal static HealthFinding Describe(string entityKind, int entityId, int fileId, string path, ScanFileValidationResult validation)
    {
        var reason = validation.Reason ?? "the file could not be validated";
        var code = reason.Contains("shorter than", StringComparison.OrdinalIgnoreCase) ? ContainerTruncatedCode
            : validation.Status == ScanFileValidationStatus.Invalid ? ProbeInvalidCode
            : ProbeFailedCode;
        return new HealthFinding(entityKind, entityId, fileId, code, path, reason, null, Fixes);
    }

    private sealed record UnimportedData(string? MediaKind);

    /// <summary>A file the scan refused to import. It has no row, so it is keyed by its path and links to nothing.</summary>
    internal static HealthFinding DescribeUnimported(string path, ScanMediaKind mediaKind, ScanFileValidationResult validation)
    {
        var finding = Describe(HealthEntityKinds.Unimported, 0, 0, path, validation);
        var reason = (finding.Detail ?? string.Empty).TrimEnd('.');
        if (reason.Length > 0) reason = char.ToUpperInvariant(reason[0]) + reason[1..];
        return finding with
        {
            Detail = $"{reason}. The scan skipped this file, so it is not in the library; it is tried again on every scan.",
            DataJson = JsonSerializer.Serialize(new UnimportedData(mediaKind.ToString()), JsonOptions.Web),
            ApplicableFixes = UnimportedFixes,
            SubjectKey = LibraryRootAvailability.SubjectKey(path),
        };
    }

    /// <summary>
    /// Re-validates a file the scan refused. The issue closes once the file is readable, gone, imported (its row is then
    /// probed like any other), or no longer something a scan would try: outside every library folder, or left out by the
    /// folder's media types, the exclude patterns or an ignore file. It stays as recorded while its folder is unreachable
    /// or when the validator itself fails, which says nothing about the file.
    /// </summary>
    private async Task<HealthFinding?> ProbeUnimportedAsync(HealthCheckContext context, FileHealthIssue issue, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(issue.Path) || context.Roots.RootFor(issue.Path) is not { } root) return null;
        if (!context.Roots.IsReachable(root))
            return new HealthFinding(issue.EntityKind, 0, 0, issue.Code, issue.Path, issue.Detail, issue.DataJson, issue.ApplicableFixes, issue.SubjectKey);
        var config = context.Services.GetService<CoveConfiguration>() ?? new CoveConfiguration();
        if (!ScanDiscoveryService.WouldScan(config, issue.Path)) return null;
        if (await context.Db.Set<BaseFileEntity>().AsNoTracking().AnyAsync(file => file.Path == issue.Path, ct)) return null;
        var nativePath = FilesystemPaths.ToNativePath(issue.Path);
        var info = new FileInfo(nativePath);
        if (!info.Exists) return null;
        var kind = ReadMediaKind(issue.DataJson) ?? ScanMediaKind.Video;
        var validation = await validator.ValidateAsync(nativePath, info.Length, ScanPath.NormalizeFileModTime(info.LastWriteTimeUtc), kind, ct);
        return validation.Status switch
        {
            ScanFileValidationStatus.Ready or ScanFileValidationStatus.Deferred => null,
            ScanFileValidationStatus.Invalid => DescribeUnimported(issue.Path, kind, validation),
            _ => new HealthFinding(issue.EntityKind, 0, 0, issue.Code, issue.Path, issue.Detail, issue.DataJson, issue.ApplicableFixes, issue.SubjectKey),
        };
    }

    internal static ScanMediaKind? ReadMediaKind(string? dataJson)
    {
        if (string.IsNullOrWhiteSpace(dataJson)) return null;
        try
        {
            var data = JsonSerializer.Deserialize<UnimportedData>(dataJson, JsonOptions.Web);
            return Enum.TryParse<ScanMediaKind>(data?.MediaKind, ignoreCase: true, out var kind) ? kind : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<HealthFinding?> ReprobeAsync(HealthCheckContext context, FileHealthIssue issue, CancellationToken ct)
    {
        if (issue.EntityKind == HealthEntityKinds.Unimported) return await ProbeUnimportedAsync(context, issue, ct);
        var candidate = await LoadCandidateAsync(context.Db, issue.FileId, ct);
        if (candidate is null) return null;
        // The file cannot be probed while its library folder is unreachable, so the issue stays as recorded.
        if (context.Roots.UnreachableRootFor(candidate.Path) is not null)
            return Keep(issue);
        return await ProbeAsync(candidate, ct, issue);
    }
}
