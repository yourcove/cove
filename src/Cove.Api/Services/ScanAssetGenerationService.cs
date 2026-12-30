using Cove.Api.Services.Health;
using Cove.Api.Services.Health.Checks;
using Cove.Core.Common;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cove.Api.Services;

/// <summary>
/// Generates optional thumbnails and fingerprints after scan persistence has completed.
/// </summary>
internal sealed class ScanAssetGenerationService(
    IServiceScopeFactory scopeFactory,
    IFingerprintService fingerprintService,
    IThumbnailService thumbnailService,
    ILogger logger)
{
    public async Task<AssetGenerationSummary> GenerateRequestedAssetsAsync(
        CoveContext db,
        IJobProgress progress,
        IReadOnlyCollection<string> processedVideoPaths,
        IReadOnlyCollection<string> processedImagePaths,
        IReadOnlyCollection<string> processedAudioPaths,
        IReadOnlyCollection<string> processedTextPaths,
        IReadOnlyCollection<int> changedVideoIds,
        ScanOperationOptions options,
        int maxParallelism,
        CancellationToken ct)
    {
        var generateVideoAssets = options.GenerateCovers || options.GeneratePreviews || options.GenerateSprites || options.GenerateVrStereo || options.GeneratePhashes || options.GenerateMd5;
        var generateImageAssets = options.GenerateImagePhashes || options.GenerateImageThumbnails || options.GenerateMd5;
        var generateAudioAssets = options.GenerateAudioPhashes || options.GenerateMd5;
        var generateTextAssets = options.GenerateTextPhashes || options.GenerateMd5;

        if ((!generateVideoAssets && !generateImageAssets && !generateAudioAssets && !generateTextAssets)
            || (processedVideoPaths.Count == 0 && processedImagePaths.Count == 0 && processedAudioPaths.Count == 0 && processedTextPaths.Count == 0))
        {
            return new AssetGenerationSummary(0);
        }

        var failedItems = 0;

        if (generateVideoAssets && processedVideoPaths.Count > 0)
        {
            var phase = new AssetProgress(progress, "Generating video assets", processedVideoPaths.Count, 0.92, 0.98);
            phase.Start();

            using var representedVideos = new ScanDiskCollection<int>(db, id => id.ToString(System.Globalization.CultureInfo.InvariantCulture), ct: ct);
            await foreach (var candidateFiles in ReadSelectedFileBatchesAsync(db, db.VideoFiles.Include(file => file.ParentFolder).Include(file => file.Fingerprints).Include(file => file.Video), processedVideoPaths, ct))
            {
                var processedVideoFiles = candidateFiles
                    .Where(file => processedVideoPaths.Contains(ScanPath.Normalize(FilesystemPaths.ToNativePath(file.Path))))
                    .Where(file => file.VideoId.HasValue && file.VideoId.Value != 0)
                    .ToList();
                var representativeFileIds = processedVideoFiles
                    .GroupBy(file => file.VideoId)
                    .Where(group => representedVideos.TryAdd(group.Key!.Value))
                    .ToDictionary(group => group.Key!.Value, group => group.First().Id);
                var videoFiles = processedVideoFiles
                    .Where(file =>
                    {
                        var videoId = file.VideoId!.Value;
                        var contentChanged = changedVideoIds.Contains(videoId);
                        var isRepresentative = representativeFileIds.TryGetValue(videoId, out var representativeId) && representativeId == file.Id;
                        return (isRepresentative && options.GenerateCovers
                                && string.IsNullOrWhiteSpace(file.Video?.ImageBlobId)
                                && (contentChanged || !File.Exists(thumbnailService.GetThumbnailPathForVideo(videoId))))
                            || (isRepresentative && options.GeneratePreviews && (contentChanged || !File.Exists(thumbnailService.GetPreviewPath(videoId))))
                            || (isRepresentative && options.GenerateSprites && (contentChanged || !File.Exists(thumbnailService.GetSpritePath(videoId)) || !File.Exists(thumbnailService.GetSpriteVttPath(videoId))))
                            || (isRepresentative && options.GenerateVrStereo && file.Video?.IsVr == true
                                && (contentChanged || !thumbnailService.HasVrCard(videoId) || !thumbnailService.HasVrPreview(videoId)))
                            || (options.GeneratePhashes && !file.Fingerprints.Any(fp => fp.Type == "phash" && !string.IsNullOrWhiteSpace(fp.Value)))
                            || (options.GenerateMd5 && !file.Fingerprints.Any(fp => fp.Type == "md5" && !string.IsNullOrWhiteSpace(fp.Value)));
                    })
                    .ToList();

                // Paths with up-to-date assets still count as checked.
                phase.Advance(candidateFiles.Count - videoFiles.Count);
                var failed = 0;

                // Health state is collected here and written once after the loop; the loop itself must stay free of extra DB round trips.
                var assetFailures = new System.Collections.Concurrent.ConcurrentBag<FileHealthIssueRecorder.AssetFailure>();
                var assetSuccesses = new System.Collections.Concurrent.ConcurrentBag<int>();
                await phase.RunAsync(videoFiles, maxParallelism, ct, async (videoFile, token) =>
                {
                    var videoId = videoFile.VideoId!.Value;
                    var thumbnailPath = thumbnailService.GetThumbnailPathForVideo(videoId);
                    var previewPath = thumbnailService.GetPreviewPath(videoId);
                    var spritePath = thumbnailService.GetSpritePath(videoId);
                    var spriteVttPath = thumbnailService.GetSpriteVttPath(videoId);
                    var contentChanged = changedVideoIds.Contains(videoId);
                    var isRepresentative = representativeFileIds.TryGetValue(videoId, out var representativeId) && representativeId == videoFile.Id;
                    var needsCover = isRepresentative && options.GenerateCovers
                        && string.IsNullOrWhiteSpace(videoFile.Video?.ImageBlobId)
                        && (contentChanged || !File.Exists(thumbnailPath));
                    var needsPreview = isRepresentative && options.GeneratePreviews && (contentChanged || !File.Exists(previewPath));
                    var needsSprite = isRepresentative && options.GenerateSprites && (contentChanged || !File.Exists(spritePath) || !File.Exists(spriteVttPath));
                    var wantsVrStereo = isRepresentative && options.GenerateVrStereo && videoFile.Video?.IsVr == true;
                    var needsVrCard = wantsVrStereo && (contentChanged || !thumbnailService.HasVrCard(videoId));
                    var needsVrPreview = wantsVrStereo && (contentChanged || !thumbnailService.HasVrPreview(videoId));
                    var failedThisVideo = false;


                    // Isolate each video: a single corrupt/locked file (e.g. an ffmpeg decode failure or an
                    // IO error computing MD5) must not abort the whole batch. Parallel.ForEachAsync cancels
                    // all workers on the first unhandled exception, which is why one bad file previously
                    // poisoned the entire generation run. Swallow per-file errors and keep going; only real
                    // cancellation propagates.
                    try
                    {
                        if (options.GenerateCovers && string.IsNullOrWhiteSpace(videoFile.Video?.ImageBlobId))
                        {
                            if (needsCover)
                            {
                                if (contentChanged)
                                    failedThisVideo |= !await thumbnailService.RegenerateVideoThumbnailAsync(videoId, null, token);
                                else
                                    await thumbnailService.GenerateVideoThumbnailAsync(videoId, null, token);
                            }
                        }
                        if (options.GeneratePreviews)
                        {
                            if (needsPreview)
                            {
                                if (contentChanged)
                                    failedThisVideo |= !await thumbnailService.RegenerateVideoPreviewAsync(videoId, token);
                                else
                                    await thumbnailService.GenerateVideoPreviewAsync(videoId, token);
                            }
                        }
                        if (options.GenerateSprites)
                        {
                            if (needsSprite)
                            {
                                if (contentChanged)
                                    failedThisVideo |= !await thumbnailService.RegenerateVideoSpriteAsync(videoId, token);
                                else
                                    await thumbnailService.GenerateVideoSpriteAsync(videoId, token);
                            }
                        }
                        // The stereoscopic card and clip a headset shows, beside the one-eye ones above.
                        if (needsVrCard)
                            failedThisVideo |= !await thumbnailService.GenerateVrCardAsync(videoId, overwrite: contentChanged, token);
                        if (needsVrPreview)
                            failedThisVideo |= !await thumbnailService.GenerateVrPreviewAsync(videoId, overwrite: contentChanged, token);
                        if (options.GeneratePhashes
                            && !videoFile.Fingerprints.Any(fp => fp.Type == "phash" && !string.IsNullOrWhiteSpace(fp.Value)))
                        {
                            var filePath = FilesystemPaths.ToNativePath(videoFile.Path);
                            var phash = await fingerprintService.ComputeVideoPhashAsync(filePath, videoFile.Duration, token);
                            if (!string.IsNullOrWhiteSpace(phash))
                            {
                                using var innerScope = scopeFactory.CreateScope();
                                var innerDb = innerScope.ServiceProvider.GetRequiredService<CoveContext>();
                                var existing = await innerDb.FileFingerprints.FirstOrDefaultAsync(fp => fp.FileId == videoFile.Id && fp.Type == "phash", token);
                                if (existing != null)
                                {
                                    existing.Value = phash;
                                }
                                else
                                {
                                    innerDb.FileFingerprints.Add(new FileFingerprint
                                    {
                                        FileId = videoFile.Id,
                                        Type = "phash",
                                        Value = phash,
                                    });
                                }
                                await innerDb.SaveChangesAsync(token);
                            }
                            else
                            {
                                failedThisVideo = true;
                            }
                        }
                        if (options.GenerateMd5
                            && !videoFile.Fingerprints.Any(fp => fp.Type == "md5" && !string.IsNullOrWhiteSpace(fp.Value)))
                        {
                            var filePath = FilesystemPaths.ToNativePath(videoFile.Path);
                            var md5 = await fingerprintService.ComputeMd5Async(filePath, token);
                            if (!string.IsNullOrWhiteSpace(md5))
                            {
                                using var innerScope = scopeFactory.CreateScope();
                                var innerDb = innerScope.ServiceProvider.GetRequiredService<CoveContext>();
                                var existing = await innerDb.FileFingerprints.FirstOrDefaultAsync(fp => fp.FileId == videoFile.Id && fp.Type == "md5", token);
                                if (existing != null)
                                {
                                    existing.Value = md5;
                                }
                                else
                                {
                                    innerDb.FileFingerprints.Add(new FileFingerprint
                                    {
                                        FileId = videoFile.Id,
                                        Type = "md5",
                                        Value = md5,
                                    });
                                }
                                await innerDb.SaveChangesAsync(token);
                            }
                            else
                            {
                                failedThisVideo = true;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failedThisVideo = true;
                        logger.LogWarning(ex, "Failed generating assets for video {VideoId}; skipping", videoId);
                    }

                    if ((needsCover && !File.Exists(thumbnailPath))
                        || (needsPreview && !File.Exists(previewPath))
                        || (needsSprite && (!File.Exists(spritePath) || !File.Exists(spriteVttPath))))
                    {
                        failedThisVideo = true;
                    }

                    if (failedThisVideo)
                        Interlocked.Increment(ref failed);

                    var requestedAssetKinds = new List<string>(4);
                    if (needsCover) requestedAssetKinds.Add(MissingAssetsHealthCheck.Cover);
                    if (needsPreview) requestedAssetKinds.Add(MissingAssetsHealthCheck.Preview);
                    if (needsSprite) requestedAssetKinds.Add(MissingAssetsHealthCheck.Sprite);
                    if (needsVrCard || needsVrPreview) requestedAssetKinds.Add(MissingAssetsHealthCheck.VrStereo);
                    if (requestedAssetKinds.Count > 0)
                    {
                        if (failedThisVideo) assetFailures.Add(new FileHealthIssueRecorder.AssetFailure(videoId, videoFile.Path, requestedAssetKinds, null));
                        else assetSuccesses.Add(videoId);
                    }
                });
                if (!assetFailures.IsEmpty || !assetSuccesses.IsEmpty)
                {
                    await FileHealthIssueRecorder.RunAsync(scopeFactory, async recorder =>
                    {
                        await recorder.RecordAssetFailuresAsync(assetFailures.ToArray(), ct);
                        await recorder.RecordAssetsGeneratedAsync(assetSuccesses.ToArray(), ct);
                    });
                }

                if (failed > 0)
                    logger.LogWarning("Video asset generation completed with {Failed} failed of {Total} video files", failed, videoFiles.Count);
                failedItems += failed;
            }
        }

        if (generateImageAssets && processedImagePaths.Count > 0)
        {
            var phase = new AssetProgress(progress, "Generating image assets", processedImagePaths.Count, 0.98, 0.99);
            phase.Start();

            await foreach (var candidateFiles in ReadSelectedFileBatchesAsync(db, db.ImageFiles.Include(file => file.ParentFolder).Include(file => file.Fingerprints), processedImagePaths, ct))
            {
                var imageFiles = candidateFiles
                    .Where(file => processedImagePaths.Contains(ScanPath.Normalize(FilesystemPaths.ToNativePath(file.Path))))
                    .ToList();

                var failed = 0;
                await phase.RunAsync(imageFiles, maxParallelism, ct, async (imageFile, token) =>
                {
                    var failedThisImage = false;

                    if (imageFile.ParentFolder == null)
                        return;

                    // Isolate each image so one unreadable/corrupt file can't abort the whole batch.
                    try
                    {
                        if (options.GenerateImageThumbnails && imageFile.ImageId.HasValue)
                        {
                            if (!await thumbnailService.GenerateImageThumbnailAsync(imageFile.ImageId.Value, overwrite: false, ct: token))
                                failedThisImage = true;
                        }

                        if (options.GenerateImagePhashes
                            && !imageFile.Fingerprints.Any(fp => fp.Type == "phash" && !string.IsNullOrWhiteSpace(fp.Value)))
                        {
                            var filePath = FilesystemPaths.ToNativePath(imageFile.Path);
                            var phash = await fingerprintService.ComputeImagePhashAsync(filePath, token);
                            if (!string.IsNullOrWhiteSpace(phash))
                            {
                                using var innerScope = scopeFactory.CreateScope();
                                var innerDb = innerScope.ServiceProvider.GetRequiredService<CoveContext>();
                                var existing = await innerDb.FileFingerprints.FirstOrDefaultAsync(fp => fp.FileId == imageFile.Id && fp.Type == "phash", token);
                                if (existing != null)
                                {
                                    existing.Value = phash;
                                }
                                else
                                {
                                    innerDb.FileFingerprints.Add(new FileFingerprint
                                    {
                                        FileId = imageFile.Id,
                                        Type = "phash",
                                        Value = phash,
                                    });
                                }
                                await innerDb.SaveChangesAsync(token);
                            }
                            else
                            {
                                failedThisImage = true;
                            }
                        }

                        if (options.GenerateMd5
                            && !imageFile.Fingerprints.Any(fp => fp.Type == "md5" && !string.IsNullOrWhiteSpace(fp.Value)))
                        {
                            var filePath = FilesystemPaths.ToNativePath(imageFile.Path);
                            var md5 = await fingerprintService.ComputeMd5Async(filePath, token);
                            if (!string.IsNullOrWhiteSpace(md5))
                            {
                                using var innerScope = scopeFactory.CreateScope();
                                var innerDb = innerScope.ServiceProvider.GetRequiredService<CoveContext>();
                                var existing = await innerDb.FileFingerprints.FirstOrDefaultAsync(fp => fp.FileId == imageFile.Id && fp.Type == "md5", token);
                                if (existing != null)
                                {
                                    existing.Value = md5;
                                }
                                else
                                {
                                    innerDb.FileFingerprints.Add(new FileFingerprint
                                    {
                                        FileId = imageFile.Id,
                                        Type = "md5",
                                        Value = md5,
                                    });
                                }
                                await innerDb.SaveChangesAsync(token);
                            }
                            else
                            {
                                failedThisImage = true;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failedThisImage = true;
                        logger.LogWarning(ex, "Failed generating assets for image {ImageId}; skipping", imageFile.ImageId);
                    }

                    if (failedThisImage)
                        Interlocked.Increment(ref failed);
                });

                if (failed > 0)
                    logger.LogWarning("Image asset generation completed with {Failed} failed of {Total} images", failed, imageFiles.Count);
                failedItems += failed;
            }
        }

        if (generateAudioAssets && processedAudioPaths.Count > 0)
        {
            var phase = new AssetProgress(progress, "Generating audio fingerprints", processedAudioPaths.Count, 0.99, 0.992);
            phase.Start();

            await foreach (var candidateFiles in ReadSelectedFileBatchesAsync(db, db.AudioFiles.Include(file => file.ParentFolder).Include(file => file.Fingerprints), processedAudioPaths, ct))
            {
                var audioFiles = candidateFiles
                    .Where(file => processedAudioPaths.Contains(ScanPath.Normalize(FilesystemPaths.ToNativePath(file.Path))))
                    .ToList();

                var failed = 0;
                await phase.RunAsync(audioFiles, maxParallelism, ct, async (audioFile, token) =>
                {
                    var failedThisAudio = false;

                    if (audioFile.ParentFolder == null)
                        return;

                    // Isolate each audio file so one unreadable/corrupt file can't abort the whole batch.
                    try
                    {
                        var filePath = FilesystemPaths.ToNativePath(audioFile.Path);
                        if (options.GenerateAudioPhashes
                            && !audioFile.Fingerprints.Any(fp => fp.Type == "phash" && !string.IsNullOrWhiteSpace(fp.Value)))
                        {
                            var phash = await fingerprintService.ComputeAudioPhashAsync(filePath, token);
                            if (!string.IsNullOrWhiteSpace(phash))
                            {
                                using var innerScope = scopeFactory.CreateScope();
                                var innerDb = innerScope.ServiceProvider.GetRequiredService<CoveContext>();
                                var existing = await innerDb.FileFingerprints.FirstOrDefaultAsync(fp => fp.FileId == audioFile.Id && fp.Type == "phash", token);
                                if (existing != null) existing.Value = phash;
                                else innerDb.FileFingerprints.Add(new FileFingerprint { FileId = audioFile.Id, Type = "phash", Value = phash });
                                await innerDb.SaveChangesAsync(token);
                            }
                            else
                            {
                                failedThisAudio = true;
                            }
                        }

                        if (options.GenerateMd5
                            && !audioFile.Fingerprints.Any(fp => fp.Type == "md5" && !string.IsNullOrWhiteSpace(fp.Value)))
                        {
                            var md5 = await fingerprintService.ComputeMd5Async(filePath, token);
                            if (!string.IsNullOrWhiteSpace(md5))
                            {
                                using var innerScope = scopeFactory.CreateScope();
                                var innerDb = innerScope.ServiceProvider.GetRequiredService<CoveContext>();
                                var existing = await innerDb.FileFingerprints.FirstOrDefaultAsync(fp => fp.FileId == audioFile.Id && fp.Type == "md5", token);
                                if (existing != null) existing.Value = md5;
                                else innerDb.FileFingerprints.Add(new FileFingerprint { FileId = audioFile.Id, Type = "md5", Value = md5 });
                                await innerDb.SaveChangesAsync(token);
                            }
                            else
                            {
                                failedThisAudio = true;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failedThisAudio = true;
                        logger.LogWarning(ex, "Failed generating audio fingerprints for file {FileId}; skipping", audioFile.Id);
                    }

                    if (failedThisAudio)
                        Interlocked.Increment(ref failed);
                });

                if (failed > 0)
                    logger.LogWarning("Audio fingerprint generation completed with {Failed} failed of {Total} files", failed, audioFiles.Count);
                failedItems += failed;
            }
        }

        if (generateTextAssets && processedTextPaths.Count > 0)
        {
            var phase = new AssetProgress(progress, "Generating text fingerprints", processedTextPaths.Count, 0.992, 0.994);
            phase.Start();

            await foreach (var candidateFiles in ReadSelectedFileBatchesAsync(db, db.TextFiles.Include(file => file.ParentFolder).Include(file => file.Fingerprints), processedTextPaths, ct))
            {
                var textFiles = candidateFiles
                    .Where(file => processedTextPaths.Contains(ScanPath.Normalize(FilesystemPaths.ToNativePath(file.Path))))
                    .ToList();

                var failed = 0;
                await phase.RunAsync(textFiles, maxParallelism, ct, async (textFile, token) =>
                {
                    var failedThisText = false;

                    if (textFile.ParentFolder == null)
                        return;

                    // Isolate each text file so one unreadable/corrupt file can't abort the whole batch.
                    try
                    {
                        var filePath = FilesystemPaths.ToNativePath(textFile.Path);
                        if (options.GenerateTextPhashes
                            && !textFile.Fingerprints.Any(fp => fp.Type == "phash" && !string.IsNullOrWhiteSpace(fp.Value)))
                        {
                            var phash = await fingerprintService.ComputeTextPhashAsync(filePath, token);
                            if (!string.IsNullOrWhiteSpace(phash))
                            {
                                using var innerScope = scopeFactory.CreateScope();
                                var innerDb = innerScope.ServiceProvider.GetRequiredService<CoveContext>();
                                var existing = await innerDb.FileFingerprints.FirstOrDefaultAsync(fp => fp.FileId == textFile.Id && fp.Type == "phash", token);
                                if (existing != null) existing.Value = phash;
                                else innerDb.FileFingerprints.Add(new FileFingerprint { FileId = textFile.Id, Type = "phash", Value = phash });
                                await innerDb.SaveChangesAsync(token);
                            }
                            else
                            {
                                failedThisText = true;
                            }
                        }

                        if (options.GenerateMd5
                            && !textFile.Fingerprints.Any(fp => fp.Type == "md5" && !string.IsNullOrWhiteSpace(fp.Value)))
                        {
                            var md5 = await fingerprintService.ComputeMd5Async(filePath, token);
                            if (!string.IsNullOrWhiteSpace(md5))
                            {
                                using var innerScope = scopeFactory.CreateScope();
                                var innerDb = innerScope.ServiceProvider.GetRequiredService<CoveContext>();
                                var existing = await innerDb.FileFingerprints.FirstOrDefaultAsync(fp => fp.FileId == textFile.Id && fp.Type == "md5", token);
                                if (existing != null) existing.Value = md5;
                                else innerDb.FileFingerprints.Add(new FileFingerprint { FileId = textFile.Id, Type = "md5", Value = md5 });
                                await innerDb.SaveChangesAsync(token);
                            }
                            else
                            {
                                failedThisText = true;
                            }
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception ex)
                    {
                        failedThisText = true;
                        logger.LogWarning(ex, "Failed generating text fingerprints for file {FileId}; skipping", textFile.Id);
                    }

                    if (failedThisText)
                        Interlocked.Increment(ref failed);
                });

                if (failed > 0)
                    logger.LogWarning("Text fingerprint generation completed with {Failed} failed of {Total} files", failed, textFiles.Count);
                failedItems += failed;
            }
        }

        return new AssetGenerationSummary(failedItems);
    }

    private sealed class AssetProgress(IJobProgress progress, string label, int total, double start, double end)
    {
        private readonly object gate = new();
        private int completed;

        public void Start() => progress.Report(start, $"{label}...");

        public void Advance(int count)
        {
            if (count == 0) return;
            // Publish in completion order even when multiple workers finish together.
            lock (gate)
            {
                completed += count;
                progress.Report(start + (end - start) * completed / total, $"{label} ({completed}/{total} files checked)");
            }
        }

        public Task RunAsync<T>(IEnumerable<T> files, int parallelism, CancellationToken ct, Func<T, CancellationToken, Task> work)
            => Parallel.ForEachAsync(files, new ParallelOptions { MaxDegreeOfParallelism = parallelism, CancellationToken = ct },
                async (file, token) =>
                {
                    await work(file, token);
                    Advance(1);
                });
    }

    private static async IAsyncEnumerable<List<TFile>> ReadSelectedFileBatchesAsync<TFile>(
        CoveContext db, IQueryable<TFile> query, IReadOnlyCollection<string> paths,
        [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct) where TFile : BaseFileEntity
    {
        using var directories = new ScanDiskCollection<string>(db, path => path, FilesystemPaths.PathComparer, ScanSortKey.Filesystem, FilesystemPaths.PathComparer, ct);
        foreach (var path in paths)
        {
            ct.ThrowIfCancellationRequested();
            var directory = Path.GetDirectoryName(path);
            if (!string.IsNullOrWhiteSpace(directory)) directories.Add(ScanPath.NormalizeStoredFolderPath(directory));
        }
        foreach (var folderPage in directories.Chunk(256))
        {
            int? after = null;
            while (true)
            {
                var pageQuery = query.AsNoTracking().Where(file => file.ParentFolder != null && folderPage.Contains(file.ParentFolder.Path));
                if (after.HasValue) pageQuery = pageQuery.Where(file => file.Id > after.Value);
                var page = await pageQuery.OrderBy(file => file.Id).Take(256)
                    .Select(file => new { file.Id, file.Path }).ToListAsync(ct);
                if (page.Count == 0) break;
                after = page[^1].Id;
                var ids = page.Where(file => paths.Contains(ScanPath.Normalize(FilesystemPaths.ToNativePath(file.Path))))
                    .Select(file => file.Id).ToArray();
                if (ids.Length > 0)
                    yield return await query.AsNoTracking().Where(file => ids.Contains(file.Id)).OrderBy(file => file.Id).ToListAsync(ct);
            }
        }
    }

}

internal sealed record AssetGenerationSummary(int FailedItems);
