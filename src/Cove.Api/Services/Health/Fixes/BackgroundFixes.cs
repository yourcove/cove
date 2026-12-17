using System.Text.Json;
using Cove.Api.Services.Health.Checks;
using Cove.Core.Auth;
using Cove.Core.Common;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services.Health.Fixes;

/// <summary>Re-runs the originating check against one issue and resolves it when the problem is gone.</summary>
// Fixes take the checks directly rather than the registry: the registry is built from the fixes, so a
// registry dependency here would be circular.
internal sealed class ReprobeFix(IEnumerable<IHealthCheck> checks) : IHealthFix
{
    public HealthFixDescriptor Descriptor { get; } = new(
        HealthFixIds.Reprobe,
        "Check again",
        "Re-run the check for this item. The issue resolves if the problem is gone, otherwise the details are refreshed.",
        Destructive: false,
        RunsInBackground: true,
        RequiredPermission: Permissions.JobsRun,
        RequiresInput: false);

    public Task ExecuteAsync(HealthFixContext context, IReadOnlyList<FileHealthIssue> issues, IHealthFixOutcomeSink outcomes, IJobProgress progress, CancellationToken ct)
        => ReprobeAll(checks, context, issues, outcomes, ct);

    internal static async Task ReprobeAll(IEnumerable<IHealthCheck> checks, HealthFixContext context, IReadOnlyList<FileHealthIssue> issues, IHealthFixOutcomeSink outcomes, CancellationToken ct)
    {
        var checkContext = new HealthCheckContext(context.Services, context.Db, [], null, new Dictionary<string, string>());
        foreach (var issue in issues)
        {
            ct.ThrowIfCancellationRequested();
            var check = checks.FirstOrDefault(candidate => candidate.Descriptor.Id == issue.CheckId);
            if (check is null)
            {
                outcomes.Failed(issue.Id, "The originating check is not registered.");
                continue;
            }
            // Nothing under an unreachable library folder can be confirmed or ruled out; say so instead of
            // reporting the old finding as still present. The folder's own issue is probed normally.
            if (issue.EntityKind != HealthEntityKinds.LibraryPath && checkContext.Roots.UnreachableRootFor(issue.Path) is { } offline)
            {
                outcomes.Skipped(issue.Id, $"Not checked: the library folder {offline.Path} is missing, empty or cannot be read.");
                continue;
            }
            HealthFinding? finding;
            try
            {
                finding = await check.ReprobeAsync(checkContext, issue, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                outcomes.Failed(issue.Id, ex.Message);
                continue;
            }
            if (finding is null)
            {
                outcomes.Succeeded(issue.Id);
                continue;
            }
            await context.Db.FileHealthIssues.Where(item => item.Id == issue.Id).ExecuteUpdateAsync(update => update
                .SetProperty(item => item.Detail, FileHealthIssueStore.Truncate(finding.Detail, 2_000))
                .SetProperty(item => item.DataJson, FileHealthIssueStore.Truncate(finding.DataJson, 8_000))
                .SetProperty(item => item.ApplicableFixes, finding.ApplicableFixes.ToArray())
                .SetProperty(item => item.LastSeenAt, DateTime.UtcNow), CancellationToken.None);
            outcomes.Failed(issue.Id, $"Still present: {finding.Detail ?? finding.Code}");
        }
    }
}

/// <summary>Regenerates the cover, preview, sprite or VR stereo assets a video is missing.</summary>
internal sealed class RegenerateAssetsFix(IThumbnailService thumbnails) : IHealthFix
{
    public HealthFixDescriptor Descriptor { get; } = new(
        HealthFixIds.RegenerateAssets,
        "Regenerate assets",
        "Generate the missing cover, preview, sprite sheet or VR stereo assets for the video.",
        Destructive: false,
        RunsInBackground: true,
        RequiredPermission: Permissions.JobsRun,
        RequiresInput: false);

    public async Task ExecuteAsync(HealthFixContext context, IReadOnlyList<FileHealthIssue> issues, IHealthFixOutcomeSink outcomes, IJobProgress progress, CancellationToken ct)
    {
        foreach (var issue in issues)
        {
            ct.ThrowIfCancellationRequested();
            if (issue.EntityKind != HealthEntityKinds.Video)
            {
                outcomes.Failed(issue.Id, "Only video assets can be regenerated.");
                continue;
            }
            var video = await context.Db.Videos.AsNoTracking().Where(item => item.Id == issue.EntityId)
                .Select(item => new { item.Id, item.ImageBlobId, item.IsVr }).FirstOrDefaultAsync(ct);
            if (video is null)
            {
                outcomes.Succeeded(issue.Id, "The video no longer exists.");
                continue;
            }
            var kinds = MissingAssetsHealthCheck.DeserializeKinds(issue.DataJson);
            var failed = new List<string>();
            try
            {
                if (kinds.Contains(MissingAssetsHealthCheck.Cover) && string.IsNullOrWhiteSpace(video.ImageBlobId)
                    && !await thumbnails.RegenerateVideoThumbnailAsync(video.Id, null, ct))
                    failed.Add(MissingAssetsHealthCheck.Cover);
                if (kinds.Contains(MissingAssetsHealthCheck.Preview) && !await thumbnails.RegenerateVideoPreviewAsync(video.Id, ct))
                    failed.Add(MissingAssetsHealthCheck.Preview);
                if (kinds.Contains(MissingAssetsHealthCheck.VrStereo) && video.IsVr
                    && (!await thumbnails.GenerateVrCardAsync(video.Id, overwrite: true, ct) | !await thumbnails.GenerateVrPreviewAsync(video.Id, overwrite: true, ct)))
                    failed.Add(MissingAssetsHealthCheck.VrStereo);
                if (kinds.Contains(MissingAssetsHealthCheck.Sprite) && !await thumbnails.RegenerateVideoSpriteAsync(video.Id, ct))
                    failed.Add(MissingAssetsHealthCheck.Sprite);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                outcomes.Failed(issue.Id, ex.Message);
                continue;
            }
            // Generation reports success optimistically; the file on disk is what counts.
            var stillMissing = new List<string>();
            if (kinds.Contains(MissingAssetsHealthCheck.Cover) && string.IsNullOrWhiteSpace(video.ImageBlobId) && !File.Exists(thumbnails.GetThumbnailPathForVideo(video.Id)))
                stillMissing.Add(MissingAssetsHealthCheck.Cover);
            if (kinds.Contains(MissingAssetsHealthCheck.Preview) && !File.Exists(thumbnails.GetPreviewPath(video.Id)))
                stillMissing.Add(MissingAssetsHealthCheck.Preview);
            if (kinds.Contains(MissingAssetsHealthCheck.Sprite) && (!File.Exists(thumbnails.GetSpritePath(video.Id)) || !File.Exists(thumbnails.GetSpriteVttPath(video.Id))))
                stillMissing.Add(MissingAssetsHealthCheck.Sprite);
            if (kinds.Contains(MissingAssetsHealthCheck.VrStereo) && video.IsVr && (!thumbnails.HasVrCard(video.Id) || !thumbnails.HasVrPreview(video.Id)))
                stillMissing.Add(MissingAssetsHealthCheck.VrStereo);
            var problems = failed.Union(stillMissing).ToList();
            if (problems.Count == 0)
                outcomes.Succeeded(issue.Id);
            else
                outcomes.Failed(issue.Id, $"Could not generate {string.Join(", ", problems)}; the file may be unreadable.");
        }
    }
}

/// <summary>Waits for an in-memory scan job to finish so a fix can re-verify its issues afterwards.</summary>
internal static class ScanJobWaiter
{
    public static async Task<JobInfo?> WaitAsync(IJobService jobService, string jobId, CancellationToken ct)
    {
        while (true)
        {
            var job = jobService.GetJob(jobId);
            if (job is null || job.Status is not (JobStatus.Pending or JobStatus.Running))
                return job;
            await Task.Delay(TimeSpan.FromSeconds(2), ct);
        }
    }
}

/// <summary>Scans the chosen library folders so move detection can relink files that were moved within the library.</summary>
// IScanService is scoped, so it is resolved from the execution scope rather than injected into this singleton.
internal sealed class RescanLibraryFix(IJobService jobService, IEnumerable<IHealthCheck> checks) : IHealthFix
{
    private sealed record Input(IReadOnlyList<string>? Paths);

    public HealthFixDescriptor Descriptor { get; } = new(
        HealthFixIds.RescanLibrary,
        "Rescan library",
        "Scan the library (or chosen folders) so a file that moved to another library folder is relinked by its fingerprint. Files moved outside the library are not found.",
        Destructive: false,
        RunsInBackground: true,
        RequiredPermission: Permissions.LibraryScan,
        RequiresInput: false);

    /// <summary>The scan covers every selected issue, so it runs once per job; the batches only verify what it relinked.</summary>
    public async Task PrepareAsync(HealthFixContext context, IJobProgress progress, CancellationToken ct)
    {
        List<string>? paths = null;
        if (!string.IsNullOrWhiteSpace(context.InputJson))
        {
            var input = JsonSerializer.Deserialize<Input>(context.InputJson, JsonOptions.Web);
            paths = input?.Paths?.Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => FilesystemPaths.ToNativePath(path)).ToList();
            if (paths is { Count: 0 }) paths = null;
        }
        progress.Report(0.05, paths is null ? "Scanning the library" : $"Scanning {paths.Count} folders");
        var scanService = context.Services.GetRequiredService<IScanService>();
        var jobId = scanService.StartScan(new ScanOperationOptions { Paths = paths });
        var job = await ScanJobWaiter.WaitAsync(jobService, jobId, ct);
        if (job is { Status: JobStatus.Failed or JobStatus.Cancelled })
            throw new InvalidOperationException(string.IsNullOrWhiteSpace(job.Error) ? $"The scan ended with status {job.Status}." : $"The scan ended with status {job.Status}: {job.Error}");
    }

    public Task ExecuteAsync(HealthFixContext context, IReadOnlyList<FileHealthIssue> issues, IHealthFixOutcomeSink outcomes, IJobProgress progress, CancellationToken ct)
        => ReprobeFix.ReprobeAll(checks, context, issues, outcomes, ct);
}
