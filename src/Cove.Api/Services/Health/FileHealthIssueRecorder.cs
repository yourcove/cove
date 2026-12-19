using Cove.Api.Services.Health.Checks;
using Cove.Core.Entities;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services.Health;

/// <summary>
/// Lets scans and asset generation record problems they notice in passing, and clear issues that
/// stopped applying, without a health run. Every method swallows failures: recording health must
/// never break the job that observed it.
/// </summary>
public sealed class FileHealthIssueRecorder(CoveContext db, IThumbnailService thumbnails, ILogger<FileHealthIssueRecorder>? logger = null, Cove.Core.Interfaces.CoveConfiguration? config = null)
{
    public sealed record UnreadableFile(string EntityKind, int EntityId, int FileId, string Path, ScanFileValidationResult Validation);

    /// <summary>Runs a recording action in its own scope so callers outside a request (singletons, job workers) can use it.</summary>
    /// <returns>False when the action threw or any recording inside it failed, so a caller can avoid relying on it.</returns>
    public static async Task<bool> RunAsync(IServiceScopeFactory scopeFactory, Func<FileHealthIssueRecorder, Task> action)
    {
        try
        {
            using var scope = scopeFactory.CreateScope();
            var recorder = scope.ServiceProvider.GetRequiredService<FileHealthIssueRecorder>();
            await action(recorder);
            return !recorder.RecordingFailed;
        }
        catch (Exception ex)
        {
            using var scope = scopeFactory.CreateScope();
            scope.ServiceProvider.GetService<ILogger<FileHealthIssueRecorder>>()?.LogDebug(ex, "Failed to record file health state.");
            return false;
        }
    }

    /// <summary>Set when a recording was attempted and failed. Failures are logged and not thrown, so this is how a caller learns of one.</summary>
    public bool RecordingFailed { get; private set; }

    public Task RecordUnreadableAsync(IReadOnlyList<UnreadableFile> files, CancellationToken ct)
        => RecordFindingsAsync(HealthCheckIds.UnreadableMedia,
            files.Select(file => UnreadableMediaHealthCheck.Describe(file.EntityKind, file.EntityId, file.FileId, file.Path, file.Validation)).ToList(), ct);

    private async Task RecordFindingsAsync(string checkId, IReadOnlyList<HealthFinding> findings, CancellationToken ct)
    {
        // A disabled check records nothing new. Resolving issues that stopped applying is not gated, so its issues stay accurate.
        if (findings.Count == 0 || !FileHealthSettings.IsEnabled(config, checkId)) return;
        try
        {
            await FileHealthIssueStore.UpsertAsync(db, checkId, findings, null, DateTime.UtcNow, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RecordingFailed = true;
            logger?.LogWarning(ex, "Failed to record {CheckId} issues.", checkId);
        }
    }

    /// <summary>Closes issues about files the scan refused to import, now that these paths validated.</summary>
    private async Task ResolveUnimportedAsync(IReadOnlyList<string> paths, string reason, CancellationToken ct)
    {
        if (paths.Count == 0) return;
        try
        {
            // Refused files are few and a scan validates many paths, so look the open issues up once and match in memory.
            var open = await db.FileHealthIssues.AsNoTracking()
                .Where(issue => issue.CheckId == HealthCheckIds.UnreadableMedia && issue.EntityKind == HealthEntityKinds.Unimported
                    && issue.SubjectKey != null && issue.Status != FileHealthIssueStatus.Resolved)
                .Select(issue => new { issue.Id, issue.SubjectKey })
                .ToDictionaryAsync(issue => issue.SubjectKey!, issue => issue.Id, StringComparer.Ordinal, ct);
            if (open.Count == 0) return;
            var ids = paths.Select(path => open.GetValueOrDefault(LibraryRootAvailability.SubjectKey(path))).Where(id => id != 0).Distinct().ToArray();
            foreach (var chunk in ids.Chunk(FileHealthIssueStore.BatchSize))
                await FileHealthIssueStore.ResolveAsync(db, db.FileHealthIssues.Where(issue => chunk.Contains(issue.Id)), reason, DateTime.UtcNow, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RecordingFailed = true;
            logger?.LogWarning(ex, "Failed to resolve issues of files the scan has now imported.");
        }
    }

    /// <summary>A file the scan validated and imported successfully is readable and current.</summary>
    public async Task RecordValidatedAsync(IReadOnlyCollection<int> fileIds, CancellationToken ct)
    {
        if (fileIds.Count == 0) return;
        try
        {
            foreach (var chunk in fileIds.Chunk(FileHealthIssueStore.BatchSize))
                await FileHealthIssueStore.ResolveForFilesAsync(db, chunk, [HealthCheckIds.UnreadableMedia],
                    FileHealthIssueStore.ValidatedReason, DateTime.UtcNow, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RecordingFailed = true;
            logger?.LogWarning(ex, "Failed to resolve validated file issues.");
        }
    }

    public sealed record AssetFailure(int VideoId, string? Path, IReadOnlyList<string> RequestedKinds, string? Error);

    public Task RecordAssetFailureAsync(int videoId, string? path, IReadOnlyList<string> requestedKinds, string? error, CancellationToken ct)
        => RecordAssetFailuresAsync([new AssetFailure(videoId, path, requestedKinds, error)], ct);

    /// <summary>Jobs collect failures and record them in one batch so the parallel generation loop stays free of writes.</summary>
    public async Task RecordAssetFailuresAsync(IReadOnlyList<AssetFailure> failures, CancellationToken ct)
    {
        if (failures.Count == 0 || !FileHealthSettings.IsEnabled(config, HealthCheckIds.MissingAssets)) return;
        try
        {
            var findings = failures.Select(failure =>
            {
                var kinds = failure.RequestedKinds.Count == 0 ? MissingAssetsHealthCheck.AllAssetKinds : failure.RequestedKinds;
                return new HealthFinding(HealthEntityKinds.Video, failure.VideoId, 0, MissingAssetsHealthCheck.GenerationFailedCode, failure.Path,
                    string.IsNullOrWhiteSpace(failure.Error) ? $"Generating {MissingAssetsHealthCheck.Describe(kinds)} failed." : $"Generating {MissingAssetsHealthCheck.Describe(kinds)} failed: {failure.Error}",
                    MissingAssetsHealthCheck.SerializeKinds(kinds), MissingAssetsHealthCheck.Fixes);
            }).ToList();
            await FileHealthIssueStore.UpsertAsync(db, HealthCheckIds.MissingAssets, findings, null, DateTime.UtcNow, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RecordingFailed = true;
            logger?.LogWarning(ex, "Failed to record an asset generation failure.");
        }
    }

    /// <summary>Assets were (re)generated; issues close only once every asset they name exists on disk.</summary>
    public async Task RecordAssetsGeneratedAsync(IReadOnlyCollection<int> videoIds, CancellationToken ct)
    {
        if (videoIds.Count == 0) return;
        try
        {
            var check = new MissingAssetsHealthCheck(thumbnails);
            foreach (var chunk in videoIds.Chunk(FileHealthIssueStore.BatchSize))
            {
                var open = await db.FileHealthIssues.AsNoTracking()
                    .Where(issue => issue.CheckId == HealthCheckIds.MissingAssets && issue.EntityKind == HealthEntityKinds.Video
                        && chunk.Contains(issue.EntityId) && issue.Status != FileHealthIssueStatus.Resolved)
                    .Select(issue => new { issue.Id, issue.EntityId, issue.DataJson })
                    .ToListAsync(ct);
                if (open.Count == 0) continue;
                var openIds = open.Select(issue => issue.EntityId).Distinct().ToArray();
                var blobs = await db.Videos.AsNoTracking().Where(video => openIds.Contains(video.Id))
                    .Select(video => new { video.Id, video.ImageBlobId, IsVr = video.IsVr && !(video.VrProjection == Cove.Core.Enums.VrProjection.Flat && video.VrStereoMode == Cove.Core.Enums.VrStereoMode.Mono) }).ToDictionaryAsync(video => video.Id, ct);
                var resolved = open.Where(issue => check.MissingKinds(issue.EntityId, blobs.GetValueOrDefault(issue.EntityId)?.ImageBlobId, blobs.GetValueOrDefault(issue.EntityId)?.IsVr == true, MissingAssetsHealthCheck.DeserializeKinds(issue.DataJson)).Count == 0)
                    .Select(issue => issue.Id).ToArray();
                if (resolved.Length > 0)
                    await FileHealthIssueStore.ResolveAsync(db, db.FileHealthIssues.Where(issue => resolved.Contains(issue.Id)), FileHealthIssueStore.GeneratedReason, DateTime.UtcNow, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RecordingFailed = true;
            logger?.LogWarning(ex, "Failed to resolve generated asset issues.");
        }
    }

    /// <summary>The scan re-pointed a missing file row at a new path, so it and its entity are no longer missing.</summary>
    public async Task RecordRelinkedAsync(string entityKind, int entityId, int fileId, CancellationToken ct)
    {
        try
        {
            var now = DateTime.UtcNow;
            await FileHealthIssueStore.ResolveForFilesAsync(db, [fileId], [HealthCheckIds.MissingFiles], FileHealthIssueStore.RelinkedReason, now, ct);
            await FileHealthIssueStore.ResolveAsync(db, db.FileHealthIssues.Where(issue => issue.CheckId == HealthCheckIds.MissingFiles
                && issue.Code == MissingFilesHealthCheck.OrphanCode && issue.EntityKind == entityKind && issue.EntityId == entityId
                && issue.Status != FileHealthIssueStatus.Resolved), FileHealthIssueStore.RelinkedReason, now, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RecordingFailed = true;
            logger?.LogWarning(ex, "Failed to resolve relinked file issues.");
        }
    }

    /// <summary>
    /// Scan validation verdicts keyed by stored path; rows are resolved here so the scan loop never queries for them. A path
    /// with no row at all is a file the scan refused to import, recorded as a <see cref="HealthEntityKinds.Unimported"/> issue.
    /// </summary>
    public async Task RecordUnreadablePathsAsync(IReadOnlyList<(string Path, ScanMediaKind Kind, ScanFileValidationResult Validation)> files, CancellationToken ct)
    {
        if (files.Count == 0) return;
        try
        {
            var latest = files.GroupBy(file => file.Path, Cove.Core.Common.FilesystemPaths.PathComparer).ToDictionary(group => group.Key, group => group.Last(), Cove.Core.Common.FilesystemPaths.PathComparer);
            var byPath = latest.ToDictionary(pair => pair.Key, pair => pair.Value.Validation, Cove.Core.Common.FilesystemPaths.PathComparer);
            var unimported = new List<HealthFinding>();
            var unreadable = new List<UnreadableFile>();
            foreach (var chunk in byPath.Keys.Chunk(FileHealthIssueStore.BatchSize))
            {
                foreach (var file in await db.VideoFiles.AsNoTracking().Where(file => chunk.Contains(file.Path) && file.VideoId != null)
                    .Select(file => new { file.Id, EntityId = file.VideoId!.Value, file.Path }).ToListAsync(ct))
                    unreadable.Add(new UnreadableFile(HealthEntityKinds.Video, file.EntityId, file.Id, file.Path, byPath[file.Path]));
                foreach (var file in await db.AudioFiles.AsNoTracking().Where(file => chunk.Contains(file.Path) && file.AudioId != null)
                    .Select(file => new { file.Id, EntityId = file.AudioId!.Value, file.Path }).ToListAsync(ct))
                    unreadable.Add(new UnreadableFile(HealthEntityKinds.Audio, file.EntityId, file.Id, file.Path, byPath[file.Path]));
                foreach (var file in await db.ImageFiles.AsNoTracking().Where(file => chunk.Contains(file.Path) && file.ImageId != null)
                    .Select(file => new { file.Id, EntityId = file.ImageId!.Value, file.Path }).ToListAsync(ct))
                    unreadable.Add(new UnreadableFile(HealthEntityKinds.Image, file.EntityId, file.Id, file.Path, byPath[file.Path]));
                // Any row, including an archive the library already knows, means the path was imported before.
                var known = (await db.Set<BaseFileEntity>().AsNoTracking().Where(file => chunk.Contains(file.Path)).Select(file => file.Path).ToListAsync(ct))
                    .ToHashSet(Cove.Core.Common.FilesystemPaths.PathComparer);
                // Only a file the validator rejected outright. A probe that failed (ffprobe missing or timed out, a read error)
                // says nothing about the file, and the scan retries it anyway.
                unimported.AddRange(chunk.Where(path => !known.Contains(path) && latest[path].Validation.Status == ScanFileValidationStatus.Invalid)
                    .Select(path => UnreadableMediaHealthCheck.DescribeUnimported(path, latest[path].Kind, latest[path].Validation)));
            }
            // A failed probe says nothing about an imported file either: with ffprobe missing it would mark every file the scan touches.
            await RecordUnreadableAsync(unreadable.Where(file => file.Validation.Status == ScanFileValidationStatus.Invalid).ToList(), ct);
            await RecordFindingsAsync(HealthCheckIds.UnreadableMedia, unimported, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RecordingFailed = true;
            logger?.LogWarning(ex, "Failed to record unreadable media issues from a scan.");
        }
    }

    /// <summary>
    /// Known paths the scan validated close their file issues; every validated path, known or newly imported, closes the
    /// issue recorded when an earlier scan refused it.
    /// </summary>
    public async Task RecordValidatedPathsAsync(IReadOnlyList<string> storedPaths, CancellationToken ct, IReadOnlyList<string>? importedPaths = null)
    {
        await ResolveUnimportedAsync([.. storedPaths, .. importedPaths ?? []], FileHealthIssueStore.ValidatedReason, ct);
        if (storedPaths.Count == 0) return;
        try
        {
            foreach (var chunk in storedPaths.Distinct(Cove.Core.Common.FilesystemPaths.PathComparer).Chunk(FileHealthIssueStore.BatchSize))
            {
                var ids = await db.Set<BaseFileEntity>().AsNoTracking().Where(file => chunk.Contains(file.Path)).Select(file => file.Id).ToListAsync(ct);
                await RecordValidatedAsync(ids, ct);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RecordingFailed = true;
            logger?.LogWarning(ex, "Failed to resolve validated file issues from a scan.");
        }
    }

    /// <summary>The scan relinked moved files of these entities, so their missing-file and orphan issues are moot.</summary>
    public async Task RecordRelinkedEntitiesAsync(IReadOnlyList<(string Kind, int EntityId)> entities, CancellationToken ct)
    {
        if (entities.Count == 0) return;
        try
        {
            foreach (var group in entities.GroupBy(entity => entity.Kind))
                foreach (var chunk in group.Select(entity => entity.EntityId).Distinct().Chunk(FileHealthIssueStore.BatchSize))
                    await FileHealthIssueStore.ResolveForEntitiesAsync(db, group.Key, chunk, [HealthCheckIds.MissingFiles], FileHealthIssueStore.RelinkedReason, DateTime.UtcNow, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RecordingFailed = true;
            logger?.LogWarning(ex, "Failed to resolve relinked file issues from a scan.");
        }
    }

    /// <summary>An entity was deleted through another path; its issues are moot.</summary>
    public async Task ResolveForEntitiesAsync(string entityKind, IReadOnlyCollection<int> entityIds, CancellationToken ct)
    {
        if (entityIds.Count == 0) return;
        try
        {
            foreach (var chunk in entityIds.Chunk(FileHealthIssueStore.BatchSize))
                await FileHealthIssueStore.ResolveForEntitiesAsync(db, entityKind, chunk, null, FileHealthIssueStore.RecordRemovedReason, DateTime.UtcNow, ct);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            RecordingFailed = true;
            logger?.LogWarning(ex, "Failed to resolve issues of deleted entities.");
        }
    }
}