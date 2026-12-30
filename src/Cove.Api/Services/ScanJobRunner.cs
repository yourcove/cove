using System.Collections.Concurrent;
using System.Diagnostics;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Cove.Core.Common;
using Cove.Core.Entities;
using Cove.Core.Events;
using Cove.Api.Services.Health;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Plugins;
using ExtJobProgress = Cove.Plugins.IJobProgress;

namespace Cove.Api.Services;

internal sealed class ScanJobRunner(
    IJobService jobService,
    IServiceScopeFactory scopeFactory,
    CoveConfiguration config,
    IEventBus eventBus,
    ExtensionManager extensionManager,
    IScanFileValidator fileValidator,
    ScanDiscoveryService discoveryService,
    ScanAssetGenerationService assetGenerationService,
    ScanFolderResolver folderResolver,
    ScanVideoProcessor videoProcessor,
    ScanImageProcessor imageProcessor,
    ScanGalleryProcessor galleryProcessor,
    ScanAudioProcessor audioProcessor,
    ScanTextProcessor textProcessor,
    ILogger logger,
    PhysicalFileAccessCoordinator physicalFileCoordinator)
{
    private const int ScanSaveBatchSize = 50;
    private static readonly TimeSpan ScanCommandTimeout = TimeSpan.FromMinutes(5);

    private int ResolveMaxParallelism()
    {
        var configured = config.MaxParallelTasks;
        if (configured == -1) return Environment.ProcessorCount;
        if (configured <= 0) return 1;
        return configured;
    }

    internal string Start(ScanOperationOptions? options = null)
    {
        options ??= new ScanOperationOptions();

        return jobService.Enqueue("scan", "Scanning library", async (progress, ct) =>
        {
            using var scanLease = await physicalFileCoordinator.AcquireReadAsync(ct);
            var cfg = config;
            var scanStopwatch = Stopwatch.StartNew();
            using var discovery = await discoveryService.DiscoverAsync(options, progress, ct);
            var scanTargets = discovery.Targets;

            if (scanTargets.Count == 0)
                return;

            var files = discovery.Files;
            var videoExts = discovery.Extensions.Video;
            var imageExts = discovery.Extensions.Image;
            var galleryExts = discovery.Extensions.Gallery;
            var audioExts = discovery.Extensions.Audio;
            var textExts = discovery.Extensions.Text;
            var directoryScanContext = discovery.DirectoryScanContext;
            var rejectedFiles = discovery.RejectedFiles;
            using var stagingScope = scopeFactory.CreateScope();
            var stagingDb = stagingScope.ServiceProvider.GetRequiredService<CoveContext>();
            // Per-directory cache of caption sidecar files (.vtt/.srt), shared across workers,
            // so each directory is enumerated once per scan instead of once per video.
            using var captionFilesByDir = new ScanCaptionIndex(stagingDb, ct);

            // Written from multiple scan workers, so these must be concurrent collections.
            using var processedVideoPaths = new ScanDiskCollection<string>(stagingDb, path => path, FilesystemPaths.PathComparer, ScanSortKey.Filesystem, FilesystemPaths.PathComparer, ct);
            using var changedVideoIds = new ScanDiskCollection<int>(stagingDb, id => id.ToString(System.Globalization.CultureInfo.InvariantCulture), ct: ct);
            using var processedImagePaths = new ScanDiskCollection<string>(stagingDb, path => path, FilesystemPaths.PathComparer, ScanSortKey.Filesystem, FilesystemPaths.PathComparer, ct);
            using var processedAudioPaths = new ScanDiskCollection<string>(stagingDb, path => path, FilesystemPaths.PathComparer, ScanSortKey.Filesystem, FilesystemPaths.PathComparer, ct);
            using var processedTextPaths = new ScanDiskCollection<string>(stagingDb, path => path, FilesystemPaths.PathComparer, ScanSortKey.Filesystem, FilesystemPaths.PathComparer, ct);

            void AddAssetCandidate(ExistingFileKind kind, string path)
            {
                switch (kind)
                {
                    case ExistingFileKind.Video:
                        processedVideoPaths.TryAdd(path);
                        break;
                    case ExistingFileKind.Image:
                        processedImagePaths.TryAdd(path);
                        break;
                    case ExistingFileKind.Audio:
                        processedAudioPaths.TryAdd(path);
                        break;
                    case ExistingFileKind.Text:
                        processedTextPaths.TryAdd(path);
                        break;
                }
            }

            var importedCount = 0;
            var updatedCount = 0;
            var invalidMediaSkippedCount = 0;
            var deferredFileCount = 0;
            var failedCount = 0;
            var assetGenerationFailureCount = 0;
            // Health state noticed in passing; flushed once at the end so the parallel loop stays free of extra writes.
            var unreadableFiles = new ConcurrentBag<(string Path, ScanMediaKind Kind, ScanFileValidationResult Validation)>();
            var validatedKnownPaths = new ConcurrentBag<string>();
            var validatedNewPaths = new ConcurrentBag<string>();
            var corruptContentPaths = new ConcurrentDictionary<string, byte>(FilesystemPaths.PathComparer);
            var relinkedEntities = new ConcurrentBag<(string Kind, int EntityId)>();
            var knownRejectedCount = 0;
            var processedCount = 0;
            var progressLock = new object();

            void ReportFileStatus(string message)
            {
                lock (progressLock)
                    progress.Report(0.15 + 0.70 * processedCount / files.Count, message);
            }

            if (files.Count > 0)
            {
                // Phase 2: Process files
                using var scope = scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                // The default 30s Npgsql command timeout is too tight for a full library scan: loading
                // the existing file index and the large batched saves below can exceed it on big/busy
                // libraries, surfacing as RetryLimitExceeded -> TimeoutException and aborting the scan.
                // Scan is a background job, so allow generous time per command. Guarded because the
                // in-memory provider used by tests is non-relational and would throw here.
                if (db.Database.IsRelational())
                    db.Database.SetCommandTimeout(ScanCommandTimeout);
                void PublishScanEntityEvent(string entityType, int entityId, bool isUpdate)
                {
                    var eventType = entityType switch
                    {
                        "Video" => isUpdate ? EventType.VideoUpdated : EventType.VideoCreated,
                        "Image" => isUpdate ? EventType.ImageUpdated : EventType.ImageCreated,
                        "Gallery" => isUpdate ? EventType.GalleryUpdated : EventType.GalleryCreated,
                        "Audio" => isUpdate ? EventType.AudioUpdated : EventType.AudioCreated,
                        "Text" => isUpdate ? EventType.TextUpdated : EventType.TextCreated,
                        _ => EventType.ScanCompleted,
                    };

                    eventBus.Publish(new EntityEvent(eventType, entityType, entityId));
                }

                var skippedUnchangedCount = 0;
                var changedOrNewCount = 0;
                var newFileCount = 0;
                var metadataProbeCount = 0;
                var sizeChangedCount = 0;
                var modTimeChangedCount = 0;
                var rescanForcedCount = 0;
                var typeMismatchCount = 0;
                var processStopwatch = Stopwatch.StartNew();
                var lastProcessProgressAt = DateTime.MinValue;

                // Called from multiple workers, so it is fully guarded.
                void ReportProcessingProgress(bool force, string? path = null)
                {
                    lock (progressLock)
                    {
                        var now = DateTime.UtcNow;
                        if (!force && processedCount % 1000 != 0 && (now - lastProcessProgressAt).TotalSeconds < 1)
                            return;

                        lastProcessProgressAt = now;
                        var message = $"Checking media files ({processedCount:N0}/{files.Count:N0}; {skippedUnchangedCount:N0} unchanged, {changedOrNewCount:N0} changed/new)";
                        if (knownRejectedCount > 0)
                            message = message[..^1] + $", {knownRejectedCount:N0} still unusable)";
                        if (!string.IsNullOrWhiteSpace(path))
                            message += $": {Path.GetFileName(path)}";
                        ReportFileStatus(message);
                    }
                }

                // Phase 2a: classify every discovered file against the in-memory index.
                // This is cheap (no DB, and no I/O except box headers of files remembered
                // as truncated MP4) so it stays single-threaded; it skips
                // unchanged files and collects only the ones that actually need work.
                using var filesToProcess = new ScanDiskCollection<ScanWorkItem>(
                    db,
                    work => work.File.StoredPath,
                    FilesystemPaths.PathComparer,
                    ScanSortKey.OrdinalIgnoreCase,
                    StringComparer.OrdinalIgnoreCase,
                    ct);
                // Shared by classification and folder resolution so the library-wide index is built at most once.
                var canonicalFolders = new ScanCanonicalFolderIndex(logger);
                foreach (var filePage in files.Chunk(256))
                {
                    // The existing-file index matches by exact stored path, so first rename any folder stored under
                    // a differently-normalized path (e.g. Stash-migrated) to the path discovery produced; otherwise
                    // its files are classified as new and re-inserted into the same folder.
                    await folderResolver.AdoptCanonicalStoredPathsAsync(
                        db,
                        filePage.Select(file => ScanPath.NormalizeStoredFolderPath(Path.GetDirectoryName(file.Path) ?? file.Path))
                            .Distinct(FilesystemPaths.PathComparer)
                            .ToArray(),
                        canonicalFolders,
                        ct);
                    var existingFiles = await ScanExistingFileIndex.LoadAsync(db, filePage, videoExts, imageExts, galleryExts, audioExts, textExts, logger, ct);
                    foreach (var file in filePage)
                    {
                        ct.ThrowIfCancellationRequested();

                        // An earlier scan refused this file and it has the same size and modified time, so validating
                        // it again would only repeat the verdict. It no longer keeps its directory from being verified.
                        void SkipKnownRejection()
                        {
                            knownRejectedCount++;
                            processedCount++;
                            ReportProcessingProgress(false);
                        }

                        // True only when the file's bytes are known to have changed on disk:
                        // its metadata, identity hash, and derived assets must be refreshed, not just its
                        // size/modtime. Forced and missing-metadata probes are handled separately and do
                        // not invalidate fingerprints or generated assets.
                        var contentChanged = false;
                        var forceMetadataProbe = false;
                        var probeVersionRefresh = false;
                        var isKnownFile = existingFiles.TryGetValue(file.StoredPath, out var existingFile);
                        var unchangedRejection = await rejectedFiles.IsUnchangedRejectionAsync(file, ct);
                        if (isKnownFile)
                        {
                            var changeReason = ScanExistingFileIndex.GetChangeReason(existingFile!, file, options.Rescan);
                            var onlyProbeVersionOutdated = changeReason == ScanFileChangeReason.MetadataProbe && existingFile!.OnlyProbeVersionOutdated;
                            // A file that is only due for a newer probe, such as an incomplete download, was already refused in this very state. It keeps
                            // the metadata it was imported with and counts as unchanged. Its probe version stays outdated, so it is still
                            // re-probed once it changes or its rejection no longer stands.
                            // The same goes for every such file when the library is set not to update details after an upgrade.
                            if (onlyProbeVersionOutdated && (unchangedRejection || !directoryScanContext.UpdateOutdatedVideos))
                                changeReason = ScanFileChangeReason.Unchanged;
                            // An imported file that was rejected in another state and is now back as the library knows it, for
                            // example restored from a backup with its original time: nothing says the restored bytes are good, and
                            // skipping it would leave the rejection and its File Health issue standing. Validate it once.
                            if (changeReason == ScanFileChangeReason.Unchanged && !unchangedRejection && rejectedFiles.IsRemembered(file.StoredPath))
                                changeReason = ScanFileChangeReason.RescanForced;
                            if (changeReason == ScanFileChangeReason.Unchanged)
                            {
                                if (options.IncludeUnchangedFilesInAssetGeneration)
                                    AddAssetCandidate(existingFile!.Kind, file.Path);
                                skippedUnchangedCount++;
                                processedCount++;
                                ReportProcessingProgress(false);
                                continue; // Not modified and metadata present, skip
                            }

                            if (unchangedRejection)
                            {
                                SkipKnownRejection();
                                continue;
                            }

                            switch (changeReason)
                            {
                                case ScanFileChangeReason.MetadataProbe:
                                    metadataProbeCount++;
                                    probeVersionRefresh = onlyProbeVersionOutdated;
                                    break;
                                case ScanFileChangeReason.SizeChanged:
                                    sizeChangedCount++;
                                    contentChanged = true;
                                    break;
                                case ScanFileChangeReason.ModTimeChanged:
                                    modTimeChangedCount++;
                                    contentChanged = true;
                                    break;
                                case ScanFileChangeReason.RescanForced:
                                    rescanForcedCount++;
                                    forceMetadataProbe = true;
                                    break;
                            }

                            TraceKnownFileClassified(
                                file.StoredPath,
                                existingFile!.Kind,
                                changeReason,
                                existingFile.Size,
                                file.Size);

                            var expectedKind = ScanExistingFileIndex.GetExpectedKind(
                                file.Extension,
                                videoExts,
                                imageExts,
                                galleryExts,
                                audioExts,
                                textExts);
                            if (existingFile!.Kind != ExistingFileKind.Unknown
                                && expectedKind != ExistingFileKind.Unknown
                                && existingFile.Kind != expectedKind)
                            {
                                directoryScanContext.MarkRequiresConfirmation(file.Path);
                                typeMismatchCount++;
                                logger.LogWarning(
                                    "Skipping changed scan path because it already exists as {ExistingKind} but extension maps to {ExpectedKind}: {Path}",
                                    existingFile.Kind,
                                    expectedKind,
                                    file.Path);
                                processedCount++;
                                ReportProcessingProgress(false);
                                continue;
                            }
                        }
                        else
                        {
                            if (unchangedRejection)
                            {
                                SkipKnownRejection();
                                continue;
                            }

                            newFileCount++;
                            TraceNewFileClassified(file.StoredPath);
                        }

                        directoryScanContext.MarkRequiresConfirmation(file.Path);
                        changedOrNewCount++;
                        filesToProcess.Add(new ScanWorkItem(file, isKnownFile, contentChanged, forceMetadataProbe, probeVersionRefresh));
                    }

                }

                // Load the compact identity key set once, and only when discovery found new paths that
                // could be moves or duplicates. Workers can then reject impossible matches in memory,
                // reserving fingerprint candidate queries for actual hash matches.
                var moveIndexStopwatch = Stopwatch.StartNew();
                var moveIndex = await MoveDetectionIndex.LoadAsync(
                    db,
                    config.EnableMoveDetection && newFileCount > 0,
                    ct);
                if (moveIndex.Enabled)
                {
                    logger.LogInformation(
                        "Move/rename detection enabled for this scan. Loaded {FingerprintCount} stored identity fingerprints in {ElapsedMs} ms.",
                        moveIndex.KnownFingerprintCount,
                        moveIndexStopwatch.ElapsedMilliseconds);
                }

                // Resolve every parent folder once, up front, into a shared id map. Workers then look
                // folders up in memory instead of each re-querying (and re-locking) the Folders table,
                // and the batched save path below stays free of incidental folder writes. Only the
                // directories this scan touches are resolved; the library-wide canonical-path index is
                // built only if one of them has no folder under its exact stored path.
                using var directoryPaths = new ScanDiskCollection<string>(db, path => path, FilesystemPaths.PathComparer, ScanSortKey.DirectoryDepth, ScanDirectoryDepthComparer.Instance, ct);
                using var directoryIds = new ScanDiskCollection<ResolvedScanFolder>(db, folder => folder.Path, FilesystemPaths.PathComparer, ScanSortKey.Filesystem, FilesystemPaths.PathComparer, ct);
                foreach (var work in filesToProcess)
                {
                    ct.ThrowIfCancellationRequested();
                    directoryPaths.Add(ScanPath.NormalizeStoredFolderPath(Path.GetDirectoryName(work.File.Path) ?? work.File.Path));
                }
                foreach (var directoryPage in directoryPaths.Chunk(256))
                {
                    var resolved = await folderResolver.ResolvePathsAsync(db, directoryPage, canonicalFolders, ct);
                    foreach (var pair in resolved) directoryIds.Add(new ResolvedScanFolder(pair.Key, pair.Value));
                    db.ChangeTracker.Clear();
                }
                const int workPageSize = 256;
                var maxParallelism = Math.Clamp(ResolveMaxParallelism(), 1, workPageSize);
                if (filesToProcess.Count > 0)
                    ReportFileStatus($"Processing {filesToProcess.Count:N0} changed/new file(s) using up to {Math.Min(maxParallelism, filesToProcess.Count)} worker(s)...");

                foreach (var workPage in filesToProcess.Chunk(workPageSize))
                {
                    // Phase 2b: process the changed/new files across a fixed pool of workers.
                    // Concurrency is capped at the configured maximum so the UI and other jobs
                    // are not starved (a value of 1 reproduces the original sequential path).
                    // Each worker owns its own DbContext because EF contexts are not thread-safe;
                    // shared state is updated via thread-safe primitives. Workers commit in batches
                    // (ScanSaveBatchSize) to amortise Postgres commit overhead; a failed batch is
                    // retried one file at a time so a single bad file can never abort its neighbours.
                    if (workPage.Length > 0)
                    {
                        // Never spin up more workers (each opens its own DB connection) than there
                        // is work for, but otherwise honour the configured concurrency ceiling.
                        var workerCount = Math.Min(maxParallelism, workPage.Length);

                        var workQueue = new ConcurrentQueue<ScanWorkItem>(workPage);

                        int? ResolveFolderId(DiscoveredFile file)
                        {
                            var dir = ScanPath.NormalizeStoredFolderPath(Path.GetDirectoryName(file.Path) ?? file.Path);
                            return directoryIds.TryGet(new ResolvedScanFolder(dir, 0), out var folder) ? folder!.Id : null;
                        }

                        async Task RunScanWorkerAsync()
                        {
                            using var workerScope = scopeFactory.CreateScope();
                            var workerDb = workerScope.ServiceProvider.GetRequiredService<CoveContext>();
                            // Batched commits can exceed the default 30s command timeout on large/busy
                            // libraries; give scan workers a generous timeout to avoid spurious abort.
                            if (workerDb.Database.IsRelational())
                                workerDb.Database.SetCommandTimeout(ScanCommandTimeout);

                            // The current un-committed batch, plus the entity events to publish once it commits.
                            var batchItems = new List<ScanWorkItem>(ScanSaveBatchSize);
                            var batchEvents = new List<Action>(ScanSaveBatchSize);

                            // Stage one file's entities into the worker context (no save). Appends the event
                            // to fire once persisted. Galleries are excluded here as they commit internally.
                            async Task<bool> StageAsync(ScanWorkItem work, List<Action> events)
                            {
                                var file = work.File;
                                var isKnownFile = work.IsKnownFile;
                                var contentChanged = work.ContentChanged;
                                var folderId = ResolveFolderId(file);
                                var kind = ScanExistingFileIndex.GetExpectedKind(file.Extension, videoExts, imageExts, galleryExts, audioExts, textExts);
                                var validation = await fileValidator.ValidateAsync(
                                    file.Path,
                                    file.Size,
                                    file.ObservedModTime,
                                    ScanExistingFileIndex.ToMediaKind(kind),
                                    ct);
                                if (!RecordValidationOutcome(file, ScanExistingFileIndex.ToMediaKind(kind), validation, isKnownFile, work.ProbeVersionRefresh))
                                    return false;

                                if (videoExts.Contains(file.Extension))
                                {
                                    var (videoFile, relinked, moved) = await videoProcessor.ProcessAsync(workerDb, file.Path, null, ct, file.Stat, null, syncCaptions: true, knownNew: !isKnownFile, captionFilesByDir: captionFilesByDir, parentFolderId: folderId, contentChanged: contentChanged, forceMetadataProbe: work.ForceMetadataProbe, scanOptions: options, moveIndex: moveIndex, videoProbeJson: validation.ProbeJson);
                                    // A re-probe that changed nothing but the probe version is not an update of the video. Replacing
                                    // only the owned probe document leaves the file row itself unchanged.
                                    var onlyProbeVersionRefreshed = work.ProbeVersionRefresh
                                        && workerDb.Entry(videoFile).State == EntityState.Unchanged
                                        && !workerDb.ChangeTracker.Entries<VideoCaption>()
                                            .Any(caption => caption.State != EntityState.Unchanged && caption.Entity.FileId == videoFile.Id);
                                    events.Add(() =>
                                    {
                                        if (!isKnownFile || contentChanged || work.ForceMetadataProbe
                                            || (work.ProbeVersionRefresh && options.IncludeUnchangedFilesInAssetGeneration))
                                            processedVideoPaths.TryAdd(file.Path);
                                        if (onlyProbeVersionRefreshed) return;
                                        RecordPersistedFile(isKnownFile || moved);
                                        if (!videoFile.VideoId.HasValue) return;
                                        PublishScanEntityEvent("Video", videoFile.VideoId.Value, isKnownFile || relinked);
                                        if (moved) relinkedEntities.Add((HealthEntityKinds.Video, videoFile.VideoId.Value));
                                        if (contentChanged)
                                            changedVideoIds.TryAdd(videoFile.VideoId.Value);
                                    });
                                }
                                else if (imageExts.Contains(file.Extension))
                                {
                                    var (image, relinked, moved) = await imageProcessor.ProcessAsync(
                                        workerDb,
                                        file.Path,
                                        null,
                                        ct,
                                        file.Stat,
                                        null,
                                        knownNew: !isKnownFile,
                                        parentFolderId: folderId,
                                        contentChanged: contentChanged,
                                        scanOptions: options,
                                        moveIndex: moveIndex,
                                        validatedWidth: validation.Width,
                                        validatedHeight: validation.Height);
                                    events.Add(() =>
                                    {
                                        if (!isKnownFile || contentChanged || work.ForceMetadataProbe)
                                            processedImagePaths.TryAdd(file.Path);
                                        RecordPersistedFile(isKnownFile || moved);
                                        PublishScanEntityEvent("Image", image.Id, isKnownFile || relinked);
                                        if (moved) relinkedEntities.Add((HealthEntityKinds.Image, image.Id));
                                    });
                                }
                                else if (audioExts.Contains(file.Extension))
                                {
                                    var (audio, relinked, moved) = await audioProcessor.ProcessAsync(workerDb, file.Path, null, ct, file.Stat, null, knownNew: !isKnownFile, parentFolderId: folderId, contentChanged: contentChanged, scanOptions: options, moveIndex: moveIndex, mediaProbeJson: validation.ProbeJson);
                                    events.Add(() =>
                                    {
                                        if (!isKnownFile || contentChanged || work.ForceMetadataProbe)
                                            processedAudioPaths.TryAdd(file.Path);
                                        RecordPersistedFile(isKnownFile || moved);
                                        PublishScanEntityEvent("Audio", audio.Id, isKnownFile || relinked);
                                        if (moved) relinkedEntities.Add((HealthEntityKinds.Audio, audio.Id));
                                    });
                                }
                                else if (textExts.Contains(file.Extension))
                                {
                                    var (textDocument, relinked, moved) = await textProcessor.ProcessAsync(workerDb, file.Path, null, ct, file.Stat, null, knownNew: !isKnownFile, parentFolderId: folderId, contentChanged: contentChanged, scanOptions: options, moveIndex: moveIndex);
                                    events.Add(() =>
                                    {
                                        if (!isKnownFile || contentChanged || work.ForceMetadataProbe)
                                            processedTextPaths.TryAdd(file.Path);
                                        RecordPersistedFile(isKnownFile || moved);
                                        PublishScanEntityEvent("Text", textDocument.Id, isKnownFile || relinked);
                                        if (moved) relinkedEntities.Add((HealthEntityKinds.Text, textDocument.Id));
                                    });
                                }

                                return true;
                            }

                            // Process a single item in its own transaction. Used for galleries (which commit
                            // internally) and as the fallback when a batch save fails.
                            async Task ProcessSingleAsync(ScanWorkItem work)
                            {
                                var file = work.File;
                                var isKnownFile = work.IsKnownFile;
                                try
                                {
                                    if (galleryExts.Contains(file.Extension))
                                    {
                                        var validation = await fileValidator.ValidateAsync(
                                            file.Path,
                                            file.Size,
                                            file.ObservedModTime,
                                            ScanMediaKind.Gallery,
                                            ct);
                                        if (!RecordValidationOutcome(file, ScanMediaKind.Gallery, validation, isKnownFile))
                                            return;

                                        var gallery = await galleryProcessor.ProcessAsync(workerDb, file.Path, null, ct, file.Stat, null, parentFolderId: ResolveFolderId(file), prevalidatedEntries: validation.GalleryEntries, contentChanged: work.ContentChanged);
                                        await workerDb.SaveChangesAsync(ct);
                                        RecordPersistedFile(isKnownFile);
                                        PublishScanEntityEvent("Gallery", gallery.Id, isKnownFile);
                                    }
                                    else
                                    {
                                        var events = new List<Action>(1);
                                        var staged = await StageAsync(work, events);
                                        if (!staged)
                                            return;
                                        await workerDb.SaveChangesAsync(ct);
                                        foreach (var publish in events)
                                            publish();
                                    }
                                }
                                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                                {
                                    directoryScanContext.MarkRequiresConfirmation(file.Path);
                                    RememberCorruptContent(file, isKnownFile, ex);
                                    Interlocked.Increment(ref failedCount);
                                    logger.LogError(ex, "Error processing file: {Path}", file.Path);
                                }
                                finally
                                {
                                    workerDb.ChangeTracker.Clear();
                                }
                            }

                            // Commit the staged batch. On failure, discard it and retry each item individually
                            // so one bad row can't fail the whole group.
                            async Task FlushBatchAsync()
                            {
                                if (batchItems.Count == 0)
                                    return;

                                try
                                {
                                    await workerDb.SaveChangesAsync(ct);
                                    TraceScanBatchCommitted(batchItems.Count);
                                    workerDb.ChangeTracker.Clear();
                                    foreach (var publish in batchEvents)
                                        publish();
                                    batchItems.Clear();
                                    batchEvents.Clear();
                                }
                                catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                                {
                                    logger.LogWarning(ex, "Batched scan save of {Count} file(s) failed; retrying individually.", batchItems.Count);
                                    workerDb.ChangeTracker.Clear();
                                    var retryItems = batchItems.ToList();
                                    batchItems.Clear();
                                    batchEvents.Clear();
                                    foreach (var retry in retryItems)
                                        await ProcessSingleAsync(retry);
                                }
                            }

                            while (workQueue.TryDequeue(out var item))
                            {
                                if (ct.IsCancellationRequested)
                                    break;

                                var file = item.File;

                                if (galleryExts.Contains(file.Extension))
                                {
                                    // Galleries commit internally, so flush any pending batch first to keep
                                    // ordering and error isolation intact.
                                    await FlushBatchAsync();
                                    await ProcessSingleAsync(item);
                                }
                                else
                                {
                                    try
                                    {
                                        var staged = await StageAsync(item, batchEvents);
                                        if (staged)
                                        {
                                            batchItems.Add(item);
                                            if (batchItems.Count >= ScanSaveBatchSize)
                                                await FlushBatchAsync();
                                        }
                                    }
                                    catch (Exception ex) when (ex is not OperationCanceledException || !ct.IsCancellationRequested)
                                    {
                                        // Staging threw mid-item, leaving partial tracked state. Drop the
                                        // whole pending batch, count this file as failed, and re-stage the
                                        // previously-good items one at a time. Rare: the hot path (new files,
                                        // ffprobe errors are swallowed internally) does not throw here.
                                        directoryScanContext.MarkRequiresConfirmation(file.Path);
                                        RememberCorruptContent(file, item.IsKnownFile, ex);
                                        Interlocked.Increment(ref failedCount);
                                        logger.LogError(ex, "Error processing file: {Path}", file.Path);
                                        workerDb.ChangeTracker.Clear();
                                        var good = batchItems.ToList();
                                        batchItems.Clear();
                                        batchEvents.Clear();
                                        foreach (var recovered in good)
                                            await ProcessSingleAsync(recovered);
                                    }
                                }

                                Interlocked.Increment(ref processedCount);
                                ReportProcessingProgress(false, file.Path);
                            }

                            await FlushBatchAsync();
                        }

                        var workers = new Task[workerCount];
                        for (var workerIndex = 0; workerIndex < workerCount; workerIndex++)
                            workers[workerIndex] = RunScanWorkerAsync();
                        await Task.WhenAll(workers);
                        ct.ThrowIfCancellationRequested();
                    }

                }

                ReportProcessingProgress(true);

                logger.LogInformation(
                    "Scan phase processing completed in {ElapsedMs} ms. Checked {CheckedCount} files; skipped {SkippedCount} unchanged; processed {ChangedOrNewCount} changed/new; left {KnownRejectedCount} previously rejected and unchanged; imported={ImportedCount}, updated={UpdatedCount}, invalidMediaSkipped={InvalidMediaSkippedCount}, deferred={DeferredFileCount}, new={NewFileCount}, metadataProbe={MetadataProbeCount}, sizeChanged={SizeChangedCount}, modTimeChanged={ModTimeChangedCount}, rescanForced={RescanForcedCount}, typeMismatch={TypeMismatchCount}, failed={FailedCount}.",
                    processStopwatch.ElapsedMilliseconds,
                    processedCount,
                    skippedUnchangedCount,
                    changedOrNewCount,
                    knownRejectedCount,
                    importedCount,
                    updatedCount,
                    invalidMediaSkippedCount,
                    deferredFileCount,
                    newFileCount,
                    metadataProbeCount,
                    sizeChangedCount,
                    modTimeChangedCount,
                    rescanForcedCount,
                    typeMismatchCount,
                    failedCount);

                // Phase 3: Create galleries from folders (if enabled)
                var phaseStopwatch = Stopwatch.StartNew();
                if (cfg.CreateGalleriesFromFolders || discovery.HasForceGalleryHints)
                {
                    progress.Report(0.90, "Creating galleries from folders...");
                    await CreateGalleriesFromFoldersAsync(db, cfg.CreateGalleriesFromFolders, ct);
                }
                logger.LogInformation("Scan phase folder galleries completed in {ElapsedMs} ms.", phaseStopwatch.ElapsedMilliseconds);

                phaseStopwatch.Restart();

                var assetSummary = await assetGenerationService.GenerateRequestedAssetsAsync(
                    db,
                    progress,
                    processedVideoPaths,
                    processedImagePaths,
                    processedAudioPaths,
                    processedTextPaths,
                    changedVideoIds,
                    options,
                    ResolveMaxParallelism(),
                    ct);
                assetGenerationFailureCount += assetSummary.FailedItems;
                logger.LogInformation("Scan phase asset generation completed in {ElapsedMs} ms.", phaseStopwatch.ElapsedMilliseconds);
            }

            await discoveryService.PersistDirectoryScanStatesAsync(directoryScanContext, ct);

            // Phase 5: Extension scan participants
            var participants = extensionManager.GetScanParticipants()
                .Select(participant => (
                    Participant: participant,
                    Execution: extensionManager.CaptureExtensionExecution(participant)))
                .ToList();
            if (participants.Count > 0)
            {
                var scanPathInfos = scanTargets
                    .Select(t => new ScanPathInfo(t.Path, t.ExcludeVideo, t.ExcludeImage, t.ExcludeAudio, t.IsFile, t.ExcludeText))
                    .ToList();

                for (var i = 0; i < participants.Count; i++)
                {
                    var participant = participants[i];
                    var participantProgress = new ScopedProgress(progress,
                        rangeStart: 0.95 + (0.05 * i / participants.Count),
                        rangeEnd: 0.95 + (0.05 * (i + 1) / participants.Count));

                    try
                    {
                        logger.LogInformation("Running scan participant: {Name}", participant.Participant.Name);
                        // Overlay-aware scope so a runtime extension participant can resolve its own services.
                        using var participantScope = extensionManager.CreateExtensionScope(participant.Execution);
                        var scanContext = new ScanContext(scanPathInfos, participantProgress, participantScope.ServiceProvider, options.Rescan);
                        await participant.Participant.ScanAsync(scanContext, ct);
                    }
                    catch (Exception ex)
                    {
                        logger.LogError(ex, "Extension scan participant {Name} failed", participant.Participant.Name);
                    }
                }
            }

            var healthStopwatch = Stopwatch.StartNew();
            var healthRecorded = await FileHealthIssueRecorder.RunAsync(scopeFactory, async recorder =>
            {
                await recorder.RecordUnreadablePathsAsync(unreadableFiles.ToArray(), ct);
                await recorder.RecordValidatedPathsAsync(
                    validatedKnownPaths.Where(path => !corruptContentPaths.ContainsKey(path)).ToArray(),
                    ct,
                    validatedNewPaths.Where(path => !corruptContentPaths.ContainsKey(path)).ToArray());
                await recorder.RecordRelinkedEntitiesAsync(relinkedEntities.ToArray(), ct);
            });
            logger.LogInformation("Scan phase file health recording completed in {ElapsedMs} ms.", healthStopwatch.ElapsedMilliseconds);

            // Saved only after File Health has its findings: once a rejection is remembered, later scans leave the file alone
            // and would never report it. A scan that stops before this point validates the same files again next time. One
            // whose findings could not be recorded keeps no verdict either, but still writes that those files, and the ones
            // it could not validate, are to be tried again; without that an older rejection of such a file would stand.
            if (!healthRecorded)
                logger.LogWarning("File Health could not record this scan's findings, so the files it rejected are not remembered and will be validated again by the next scan.");
            await rejectedFiles.SaveAsync(scopeFactory, directoryScanContext, healthRecorded, logger, ct);

            var completionSummary = $"Scan complete: {importedCount:N0} imported, {updatedCount:N0} updated, {FormatCount(invalidMediaSkippedCount, "invalid media file", "invalid media files")} skipped, {FormatCount(deferredFileCount, "unsettled file", "unsettled files")} deferred, {FormatCount(failedCount, "file failure", "file failures")}, {FormatCount(assetGenerationFailureCount, "asset generation failure", "asset generation failures")}.";
            if (knownRejectedCount > 0)
                completionSummary += $" {FormatCount(knownRejectedCount, "previously rejected file", "previously rejected files")} unchanged and left alone.";
            progress.Report(1, completionSummary);
            logger.LogInformation("Scan completed. {Summary} Processed {Count} core files, {ParticipantCount} extension participant(s)", completionSummary, files.Count, participants.Count);
            logger.LogInformation("Scan total elapsed time: {ElapsedMs} ms", scanStopwatch.ElapsedMilliseconds);
            eventBus.Publish(new CoveEvent(EventType.ScanCompleted));

            // Importing found the content itself broken, such as a zip whose entries cannot be read. That is a property of
            // the bytes, so the file is not worth another attempt until it changes. It passed validation first, so it is
            // reported to File Health here and taken back out of the validated paths, which would close that issue again.
            // File Health reports a file the scan refused only while the library does not know its path, so the rejection
            // of a known file is not remembered: it would be left alone without anything showing why.
            void RememberCorruptContent(DiscoveredFile file, bool isKnownFile, Exception ex)
            {
                if (ex is not InvalidDataException)
                {
                    Retry(file);
                    return;
                }

                corruptContentPaths.TryAdd(file.StoredPath, 0);
                unreadableFiles.Add((file.StoredPath, MediaKindOf(file), ScanFileValidationResult.Invalid(ex.Message)));
                if (isKnownFile)
                    Retry(file);
                else
                    rejectedFiles.Reject(file, ex.Message);
            }

            // The file was not validated to a verdict worth remembering, so no older verdict may stand and the next scan has
            // to reach the file again. Taking the directory's checkpoint away is not enough for that: a scan pointed at the
            // file alone observes no directory, and a file the library knows and sees as unchanged is not validated just
            // because its directory is listed. The retry entry is what makes the next scan validate it.
            void Retry(DiscoveredFile file)
            {
                rejectedFiles.Retry(file, "the last scan could not finish validating this file");
                directoryScanContext.MarkMustBeRevisited(file.Path);
            }

            ScanMediaKind MediaKindOf(DiscoveredFile file)
                => galleryExts.Contains(file.Extension) ? ScanMediaKind.Gallery
                    : imageExts.Contains(file.Extension) ? ScanMediaKind.Image
                    : audioExts.Contains(file.Extension) ? ScanMediaKind.Audio
                    : textExts.Contains(file.Extension) ? ScanMediaKind.Text
                    : ScanMediaKind.Video;

            void RecordPersistedFile(bool isKnownFile)
            {
                if (isKnownFile)
                    Interlocked.Increment(ref updatedCount);
                else
                    Interlocked.Increment(ref importedCount);
            }

            bool RecordValidationOutcome(DiscoveredFile file, ScanMediaKind mediaKind, ScanFileValidationResult validation, bool isKnownFile = false, bool probeVersionRefresh = false)
            {
                switch (validation.Status)
                {
                    case ScanFileValidationStatus.Ready:
                        rejectedFiles.Forget(file.StoredPath);
                        if (isKnownFile) validatedKnownPaths.Add(file.StoredPath);
                        else validatedNewPaths.Add(file.StoredPath);
                        return true;
                    case ScanFileValidationStatus.Deferred:
                        directoryScanContext.MarkRequiresConfirmation(file.Path);
                        // An empty file stays empty until its size changes; other deferrals are about timing and must be retried.
                        var emptyFile = validation.Reason == ScanFileValidator.EmptyFileReason;
                        if (emptyFile)
                            rejectedFiles.Reject(file, validation.Reason);
                        else
                            Retry(file);
                        Interlocked.Increment(ref deferredFileCount);
                        logger.LogInformation(
                            emptyFile
                                ? "Deferring empty scan file; it will be retried when its size or modified time changes. Path={Path}, Reason={Reason}"
                                : "Deferring unsettled scan file; it will be retried on the next scan. Path={Path}, Reason={Reason}",
                            file.Path,
                            validation.Reason);
                        ReportFileStatus($"Deferred unsettled file {Path.GetFileName(file.Path)}: {validation.Reason}");
                        return false;
                    case ScanFileValidationStatus.Invalid:
                        directoryScanContext.MarkRequiresConfirmation(file.Path);
                        // An unchanged imported file that is only due for a newer probe would otherwise be probed on every scan
                        // when ffprobe always reports the same errors in it, where before it was skipped.
                        var remembered = validation.ContentConfirmed || (probeVersionRefresh && validation.ProbeCompletedWithErrors);
                        if (remembered)
                            rejectedFiles.Reject(file, validation.Reason);
                        else
                            Retry(file);
                        unreadableFiles.Add((file.StoredPath, mediaKind, validation));
                        Interlocked.Increment(ref invalidMediaSkippedCount);
                        logger.LogWarning(
                            remembered
                                ? "Skipping invalid media file; it will be retried when its size or modified time changes. Path={Path}, Reason={Reason}"
                                : "Skipping media file whose rejection may not be about its content; it will be retried on the next scan. Path={Path}, Reason={Reason}",
                            file.Path,
                            validation.Reason);
                        ReportFileStatus($"Skipped invalid media file {Path.GetFileName(file.Path)}: {validation.Reason}");
                        return false;
                    default:
                        directoryScanContext.MarkRequiresConfirmation(file.Path);
                        // This attempt reached no verdict, so an older one must not stand either: after a forced rescan that
                        // could not probe the file, ordinary scans would otherwise keep leaving it alone.
                        Retry(file);
                        unreadableFiles.Add((file.StoredPath, mediaKind, validation));
                        Interlocked.Increment(ref failedCount);
                        logger.LogError("Unable to validate scan file. Path={Path}, Reason={Reason}", file.Path, validation.Reason);
                        ReportFileStatus($"Failed to validate {Path.GetFileName(file.Path)}: {validation.Reason}");
                        return false;
                }
            }
        });
    }

    private static string FormatCount(int count, string singular, string plural)
        => $"{count:N0} {(count == 1 ? singular : plural)}";

    /// <summary>
    /// Create folder-based galleries for folders that contain images but have no gallery yet.
    /// </summary>
    private async Task CreateGalleriesFromFoldersAsync(CoveContext db, bool createAllEligibleFolders, CancellationToken ct)
    {
        int? afterFolder = null;
        while (true)
        {
            var query = db.Folders.AsNoTracking().Where(folder =>
                db.ImageFiles.Any(file => file.ParentFolderId == folder.Id && file.ZipFileId == null && file.ImageId != null)
                && !db.Galleries.Any(gallery => gallery.FolderId == folder.Id));
            if (afterFolder.HasValue) query = query.Where(folder => folder.Id > afterFolder.Value);
            var folders = await query.OrderBy(folder => folder.Id).Take(256).ToListAsync(ct);
            if (folders.Count == 0) return;
            afterFolder = folders[^1].Id;
            foreach (var folder in folders)
            {
                if (!ShouldCreateFolderGallery(folder.Path, createAllEligibleFolders)) continue;
                await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    db.ChangeTracker.Clear();
                    if (await db.Galleries.AnyAsync(existing => existing.FolderId == folder.Id, ct)) return;
                    await using var transaction = db.Database.IsRelational() ? await db.Database.BeginTransactionAsync(ct) : null;
                    var gallery = new Gallery { FolderId = folder.Id };
                    db.Galleries.Add(gallery);
                    await db.SaveChangesAsync(ct);
                    var galleryId = gallery.Id;
                    db.ChangeTracker.Clear();
                    int? afterImage = null;
                    var count = 0;
                    while (true)
                    {
                        var imageQuery = db.ImageFiles.AsNoTracking().Where(file => file.ParentFolderId == folder.Id
                            && file.ZipFileId == null && file.ImageId != null).Select(file => file.ImageId!.Value).Distinct();
                        if (afterImage.HasValue) imageQuery = imageQuery.Where(id => id > afterImage.Value);
                        var imageIds = await imageQuery.OrderBy(id => id).Take(256).ToListAsync(ct);
                        if (imageIds.Count == 0) break;
                        afterImage = imageIds[^1];
                        foreach (var imageId in imageIds) db.Set<ImageGallery>().Add(new ImageGallery { ImageId = imageId, GalleryId = galleryId });
                        await db.SaveChangesAsync(ct);
                        db.ChangeTracker.Clear();
                        count += imageIds.Count;
                    }
                    if (transaction != null) await transaction.CommitAsync(ct);
                    TraceFolderGalleryCreated(folder.Path, count);
                    eventBus.Publish(new EntityEvent(EventType.GalleryCreated, "Gallery", galleryId));
                });
            }
        }
    }

    private static bool ShouldCreateFolderGallery(string folderPath, bool createAllEligibleFolders)
    {
        if (File.Exists(Path.Combine(folderPath, ".nogallery")))
            return false;

        return createAllEligibleFolders || File.Exists(Path.Combine(folderPath, ".forcegallery"));
    }

    private void TraceKnownFileClassified(
        string path,
        ExistingFileKind mediaType,
        ScanFileChangeReason reason,
        long oldBytes,
        long newBytes)
        => logger.LogTrace(
            "Classified known {MediaType} file {Path} as {Reason}; oldBytes={OldBytes}, newBytes={NewBytes}",
            mediaType,
            path,
            reason,
            oldBytes,
            newBytes);

    private void TraceNewFileClassified(string path)
        => logger.LogTrace("Classified file {Path} as new", path);

    private void TraceScanBatchCommitted(int fileCount)
        => logger.LogTrace("Committed scan batch containing {FileCount} files", fileCount);

    private void TraceFolderGalleryCreated(string path, int imageCount)
        => logger.LogTrace("Created folder gallery for {Path} with {ImageCount} images", path, imageCount);

    private readonly record struct ScanWorkItem(
        DiscoveredFile File,
        bool IsKnownFile,
        bool ContentChanged,
        bool ForceMetadataProbe,
        // True when an outdated probe version is the only reason to process the file.
        bool ProbeVersionRefresh = false);

    private sealed class ScopedProgress(Cove.Core.Interfaces.IJobProgress parent, double rangeStart, double rangeEnd) : ExtJobProgress
    {
        public void Report(double percent, string? message = null)
        {
            var mapped = rangeStart + (percent / 100.0) * (rangeEnd - rangeStart);
            parent.Report(mapped * 100, message);
        }
    }
}
