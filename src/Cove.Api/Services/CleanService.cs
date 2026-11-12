using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Cove.Core.Interfaces;
using Cove.Data;

namespace Cove.Api.Services;

public class CleanService(
    IJobService jobService,
    IServiceScopeFactory scopeFactory,
    ILogger<CleanService> logger) : ICleanService
{
    public string StartClean(bool dryRun = false, IReadOnlyList<string>? paths = null)
    {
        var scopedPaths = GeneratePathFilter.Normalize(paths);
        return jobService.Enqueue("clean", dryRun ? "Cleaning (dry run)" : "Cleaning library", async (progress, ct) =>
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            await using var plan = await CleanPlan.CreateAsync(ct);

            foreach (var kind in LibraryFileInspector.Kinds)
            {
                await LibraryFileInspector.InspectAsync(db, kind, scopedPaths, async batch =>
                {
                    await plan.AddAsync("files", batch.Entities.SelectMany(entity => entity.MissingFiles.Select(file => file.Id)), ct);
                    await plan.AddAsync(kind, batch.Entities.Where(entity => entity.Orphan).Select(entity => entity.Entity.Id), ct);
                    var refresh = batch.Entities.Where(entity => entity.Refresh).Select(entity => entity.Entity.Id).ToList();
                    if (refresh.Count > 0) await plan.AddAsync($"refresh-{kind}", refresh, ct);
                }, progress, ct);
            }

            var missing = await plan.CountAsync("files", ct);
            var videos = await plan.CountAsync("video", ct);
            var images = await plan.CountAsync("image", ct);
            var galleries = await plan.CountAsync("gallery", ct);
            var audios = await plan.CountAsync("audio", ct);
            var texts = await plan.CountAsync("text", ct);
            logger.LogInformation("Clean found {MissingFiles} missing files, {Videos} orphaned videos, {Images} orphaned images, {Galleries} orphaned galleries, {Audios} orphaned audios, {Texts} orphaned texts",
                missing, videos, images, galleries, audios, texts);
            if (dryRun)
            {
                logger.LogInformation("Dry run - no changes made");
                return;
            }

            // Finish all filesystem/archive inspection before changing the destination. Deleting a
            // backing archive early would otherwise change decisions for later virtual entries.
            // Orphans are deleted by the service behind a user's bulk delete so polymorphic rows (tag
            // applications, segments, group items, provenance), custom field values, cover blobs and
            // generated files go with them and extensions receive the Deleted events.
            var removal = new OrphanRemoval(videos + images + galleries + audios + texts);
            await DeleteOrphansAsync(plan, "video", BulkDeletionEntityKind.Video, removal, progress, ct);
            await DeleteOrphansAsync(plan, "image", BulkDeletionEntityKind.Image, removal, progress, ct);
            await DeleteOrphansAsync(plan, "gallery", BulkDeletionEntityKind.Gallery, removal, progress, ct);
            await DeleteOrphansAsync(plan, "audio", BulkDeletionEntityKind.Audio, removal, progress, ct);
            await DeleteOrphansAsync(plan, "text", BulkDeletionEntityKind.Text, removal, progress, ct);

            // Orphans took their own files with them; this prunes missing files of surviving entities.
            // Shot boundaries of pruned files go with them: a file that vanished from disk may have been
            // replaced or lost, and nothing here can tell which.
            var pruned = 0;
            await foreach (var ids in plan.ReadAsync("files", ct))
                pruned += await LibraryRecordRemover.DeleteFilesAsync(db, ids, ct);
            foreach (var kind in new[] { "audio", "text" })
                await foreach (var ids in plan.ReadAsync($"refresh-{kind}", ct))
                    await LibraryRecordRemover.RefreshSummariesAsync(db, kind, ids, ct);

            var dangling = await LibraryRecordRemover.DeleteDanglingAsync(db, scopedPaths, ct);
            var recomputed = 0;
            if (pruned + removal.Removed + dangling > 0)
                recomputed = await LibraryRecordRemover.RecomputeCountsAsync(db, progress, ct);
            logger.LogInformation("Clean completed: removed {Removed} of {Orphans} orphaned items ({Failed} failed), {Files} missing files of surviving items, {DanglingFiles} dangling files; recomputed {Recomputed} entity counts",
                removal.Removed, removal.Total, removal.Failed, pruned, dangling, recomputed);
            if (removal.Failed > 0)
                progress.SetSummary($"Removed {removal.Removed} of {removal.Total} orphaned items; {removal.Failed} could not be removed (see log)");
        }, exclusive: false);
    }

    private sealed class OrphanRemoval(int total)
    {
        public int Total { get; } = total;
        public int Removed { get; set; }
        public int Failed { get; set; }
        public int Processed { get; set; }
        public BulkDeletionExecutionContext Context { get; } = new();
    }

    private async Task DeleteOrphansAsync(CleanPlan plan, string kind, BulkDeletionEntityKind entityKind,
        OrphanRemoval removal, IJobProgress progress, CancellationToken ct)
    {
        await foreach (var ids in plan.ReadAsync(kind, ct))
        {
            var result = await LibraryRecordRemover.DeleteEntitiesAsync(scopeFactory, kind, ids, removal.Context, logger, count =>
            {
                removal.Processed += count;
                progress.Report((double)removal.Processed / Math.Max(removal.Total, 1),
                    $"Removing orphaned items ({removal.Processed}/{removal.Total})");
            }, ct);
            removal.Removed += result.Removed.Count;
            removal.Failed += result.Failed.Count;
            if (result.Failed.Count == 0) continue;
            // Keep the failed entities' file rows so the next clean still classifies them as orphans
            // (a fileless entity is never an orphan in a path-scoped clean).
            using var lookupScope = scopeFactory.CreateScope();
            var lookupDb = lookupScope.ServiceProvider.GetRequiredService<CoveContext>();
            foreach (var id in result.Failed)
                await plan.RemoveAsync("files", await OwnedFileIds(lookupDb, entityKind, id).ToListAsync(ct), ct);
        }
    }

    private static IQueryable<int> OwnedFileIds(CoveContext db, BulkDeletionEntityKind kind, int id) => kind switch
    {
        BulkDeletionEntityKind.Video => db.VideoFiles.AsNoTracking().Where(file => file.VideoId == id).Select(file => file.Id),
        BulkDeletionEntityKind.Image => db.ImageFiles.AsNoTracking().Where(file => file.ImageId == id).Select(file => file.Id),
        BulkDeletionEntityKind.Gallery => db.GalleryFiles.AsNoTracking().Where(file => file.GalleryId == id).Select(file => file.Id),
        BulkDeletionEntityKind.Audio => db.AudioFiles.AsNoTracking().Where(file => file.AudioId == id).Select(file => file.Id),
        BulkDeletionEntityKind.Text => db.TextFiles.AsNoTracking().Where(file => file.TextDocumentId == id).Select(file => file.Id),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, null),
    };
}
