using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cove.Api.Services;

/// <summary>
/// Deletes library records whose files are gone: missing file rows of surviving entities, whole entities through
/// <see cref="BulkEntityDeletionService"/>, then audio/text summaries are refreshed and dangling file rows without a
/// parent are pruned. Shared by the clean job and the remove-record health fix, so both remove a record the same way.
/// </summary>
internal static class LibraryRecordRemover
{
    internal sealed record RemovalResult(int Files, int Videos, int Images, int Galleries, int Audios, int Texts, int Dangling)
    {
        public int Total => Files + Videos + Images + Galleries + Audios + Texts + Dangling;
    }

    internal static async Task<int> DeleteFilesAsync(CoveContext db, IReadOnlyCollection<int> fileIds, CancellationToken ct)
    {
        var deleted = 0;
        foreach (var ids in fileIds.Chunk(LibraryFileInspector.BatchSize))
            deleted += await db.Set<BaseFileEntity>().Where(file => ids.Contains(file.Id)).ExecuteDeleteAsync(ct);
        return deleted;
    }

    internal sealed record EntityRemovalResult(IReadOnlyList<int> Removed, IReadOnlyList<int> Failed);

    internal static BulkDeletionEntityKind DeletionKind(string kind) => kind switch
    {
        "video" => BulkDeletionEntityKind.Video,
        "image" => BulkDeletionEntityKind.Image,
        "gallery" => BulkDeletionEntityKind.Gallery,
        "audio" => BulkDeletionEntityKind.Audio,
        "text" => BulkDeletionEntityKind.Text,
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown library entity kind"),
    };

    /// <summary>
    /// Removes whole library entities the way a user's bulk delete does, so their tag applications, segments, group
    /// items, provenance, custom field values, cover blobs and generated files go with them, their clips are removed as
    /// descendants, and extensions receive the Deleted events. Files on disk are never touched. Each page is one
    /// transaction; when it fails, its entities are removed one at a time so a failing entity is isolated. An entity
    /// removed concurrently is in neither list.
    /// </summary>
    internal static async Task<EntityRemovalResult> DeleteEntitiesAsync(
        IServiceScopeFactory scopeFactory, string kind, IReadOnlyList<int> ids, BulkDeletionExecutionContext context,
        ILogger logger, Action<int>? processed, CancellationToken ct, Cove.Core.Auth.CovePrincipal? principal = null)
    {
        var entityKind = DeletionKind(kind);
        var removed = new List<int>();
        var failed = new List<int>();
        foreach (var page in ids.Distinct().Chunk(LibraryFileInspector.BatchSize))
        {
            // A fresh scope per page keeps the change tracker bounded.
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            var deletion = scope.ServiceProvider.GetRequiredService<BulkEntityDeletionService>();
            if (BulkEntityDeletionService.SupportsBatchDeletion(entityKind))
            {
                // Cancellation is observed between pages only: a deletion runs its post-commit cleanup to completion.
                ct.ThrowIfCancellationRequested();
                try
                {
                    removed.AddRange(await deletion.DeleteBatchAsync(entityKind, page, context, deleteFiles: false, deleteGenerated: true, CancellationToken.None, authorizationPrincipal: principal));
                    processed?.Invoke(page.Length);
                    continue;
                }
                catch (Exception ex)
                {
                    // Nothing in the page was deleted. One at a time isolates the entity that fails and resolves a race
                    // with a concurrent deletion.
                    logger.LogInformation(ex, "Could not remove a page of {Count} {Kind} records together; removing them one at a time", page.Length, kind);
                }
            }
            foreach (var id in page)
            {
                ct.ThrowIfCancellationRequested();
                try
                {
                    // The files are gone from disk, but their generated files are now useless. False means the entity
                    // was removed concurrently.
                    if (await deletion.DeleteAsync(entityKind, id, context, deleteFiles: false, deleteGenerated: true, CancellationToken.None, authorizationPrincipal: principal))
                        removed.Add(id);
                }
                catch (Exception ex)
                {
                    failed.Add(id);
                    // A failed save leaves its staged changes tracked, and the next deletion's save in this scope would
                    // replay them, deleting this entity without its cleanup.
                    db.ChangeTracker.Clear();
                    logger.LogWarning(ex, "Could not remove {Kind} record {Id}", kind, id);
                }
                processed?.Invoke(1);
            }
        }
        return new EntityRemovalResult(removed, failed);
    }

    /// <summary>Recomputes the denormalized summary of audio or text entities that lost some, but not all, of their files.</summary>
    internal static async Task RefreshSummariesAsync(CoveContext db, string kind, IReadOnlyCollection<int> entityIds, CancellationToken ct)
    {
        foreach (var ids in entityIds.Chunk(LibraryFileInspector.BatchSize))
        {
            switch (kind)
            {
                case "audio":
                    var audios = await db.Audios.Include(audio => audio.Files).Where(audio => ids.Contains(audio.Id)).ToListAsync(ct);
                    foreach (var audio in audios) ScanAudioProcessor.RefreshAudioSummary(audio);
                    break;
                case "text":
                    var texts = await db.TextDocuments.Include(text => text.Files).Where(text => ids.Contains(text.Id)).ToListAsync(ct);
                    foreach (var text in texts) ScanTextProcessor.RefreshTextSummary(text);
                    break;
                default:
                    return;
            }
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
        }
    }

    /// <summary>Deletes file rows of every kind whose parent entity is gone, optionally limited to the given paths.</summary>
    internal static async Task<int> DeleteDanglingAsync(CoveContext db, IReadOnlyList<string> paths, CancellationToken ct)
        => await DeleteDanglingAsync(db.VideoFiles.Where(file => file.VideoId == null), paths, ct)
            + await DeleteDanglingAsync(db.ImageFiles.Where(file => file.ImageId == null), paths, ct)
            + await DeleteDanglingAsync(db.GalleryFiles.Where(file => file.GalleryId == null), paths, ct)
            + await DeleteDanglingAsync(db.AudioFiles.Where(file => file.AudioId == null), paths, ct)
            + await DeleteDanglingAsync(db.TextFiles.Where(file => file.TextDocumentId == null), paths, ct);

    private static async Task<int> DeleteDanglingAsync<TFile>(IQueryable<TFile> query, IReadOnlyList<string> paths, CancellationToken ct)
        where TFile : BaseFileEntity
    {
        if (paths.Count == 0) return await query.ExecuteDeleteAsync(ct);
        var deleted = 0;
        int? afterId = null;
        while (true)
        {
            var page = await query.AsNoTracking().Where(file => afterId == null || file.Id > afterId)
                .OrderBy(file => file.Id).Take(LibraryFileInspector.BatchSize).Select(file => new { file.Id, file.Path }).ToListAsync(ct);
            if (page.Count == 0) return deleted;
            afterId = page[^1].Id;
            var ids = page.Where(file => GeneratePathFilter.Contains(file.Path, paths)).Select(file => file.Id).ToArray();
            if (ids.Length > 0) deleted += await query.Where(file => ids.Contains(file.Id)).ExecuteDeleteAsync(ct);
        }
    }

    /// <summary>Enumerates dangling file rows (no parent entity) of every kind, in scope, as (fileId, path) pairs.</summary>
    internal static async IAsyncEnumerable<(int Id, string Path)> EnumerateDanglingAsync(
        CoveContext db, IReadOnlyList<string> paths, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        IQueryable<BaseFileEntity>[] queries =
        [
            db.VideoFiles.Where(file => file.VideoId == null),
            db.ImageFiles.Where(file => file.ImageId == null),
            db.GalleryFiles.Where(file => file.GalleryId == null),
            db.AudioFiles.Where(file => file.AudioId == null),
            db.TextFiles.Where(file => file.TextDocumentId == null),
        ];
        foreach (var query in queries)
        {
            int? afterId = null;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var page = await query.AsNoTracking().Where(file => afterId == null || file.Id > afterId)
                    .OrderBy(file => file.Id).Take(LibraryFileInspector.BatchSize).Select(file => new { file.Id, file.Path }).ToListAsync(ct);
                if (page.Count == 0) break;
                afterId = page[^1].Id;
                foreach (var file in page)
                    if (paths.Count == 0 || GeneratePathFilter.Contains(file.Path, paths))
                        yield return (file.Id, file.Path);
            }
        }
    }

    internal static async Task<int> RecomputeCountsAsync(CoveContext db, IJobProgress progress, CancellationToken ct)
    {
        progress.Report(1d, "Recomputing library counts");
        return await db.RecomputeAllDerivedCountsAsync(cancellationToken: ct);
    }
}
