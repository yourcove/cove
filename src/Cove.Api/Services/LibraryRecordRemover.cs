using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services;

/// <summary>
/// Deletes library records whose files are gone, in the order the schema requires: owned file rows
/// first (parent cascades use SetNull for files), then parents, then audio/text summaries are
/// refreshed and dangling file rows without a parent are pruned. Shared by the legacy clean job and
/// the remove-record health fix.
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

    /// <summary>Deletes parent entities of one kind together with the file rows they still own.</summary>
    internal static async Task<int> DeleteParentsAsync(CoveContext db, string kind, IReadOnlyCollection<int> entityIds, CancellationToken ct)
    {
        var deleted = 0;
        foreach (var ids in entityIds.Chunk(LibraryFileInspector.BatchSize))
        {
            switch (kind)
            {
                case "video":
                    await db.VideoFiles.Where(file => file.VideoId.HasValue && ids.Contains(file.VideoId.Value)).ExecuteDeleteAsync(ct);
                    deleted += await db.Videos.Where(entity => ids.Contains(entity.Id)).ExecuteDeleteAsync(ct);
                    break;
                case "image":
                    await db.ImageFiles.Where(file => file.ImageId.HasValue && ids.Contains(file.ImageId.Value)).ExecuteDeleteAsync(ct);
                    deleted += await db.Images.Where(entity => ids.Contains(entity.Id)).ExecuteDeleteAsync(ct);
                    break;
                case "gallery":
                    await db.GalleryFiles.Where(file => file.GalleryId.HasValue && ids.Contains(file.GalleryId.Value)).ExecuteDeleteAsync(ct);
                    deleted += await db.Galleries.Where(entity => ids.Contains(entity.Id)).ExecuteDeleteAsync(ct);
                    break;
                case "audio":
                    await db.AudioFiles.Where(file => file.AudioId.HasValue && ids.Contains(file.AudioId.Value)).ExecuteDeleteAsync(ct);
                    deleted += await db.Audios.Where(entity => ids.Contains(entity.Id)).ExecuteDeleteAsync(ct);
                    break;
                case "text":
                    await db.TextFiles.Where(file => file.TextDocumentId.HasValue && ids.Contains(file.TextDocumentId.Value)).ExecuteDeleteAsync(ct);
                    deleted += await db.TextDocuments.Where(entity => ids.Contains(entity.Id)).ExecuteDeleteAsync(ct);
                    break;
                default:
                    throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown library entity kind");
            }
        }
        return deleted;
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
