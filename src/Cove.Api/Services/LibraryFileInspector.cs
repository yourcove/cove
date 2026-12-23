using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services;

/// <summary>
/// Walks library entities in bounded pages and reports which of their files are missing on disk.
/// Shared by the legacy clean job and the missing-files health check so both classify identically:
/// a virtual archive entry exists when its backing archive exists, a folder-backed gallery is
/// orphaned when its folder is gone, and clips (which share their parent's file) are never inspected.
/// </summary>
internal static class LibraryFileInspector
{
    internal const int BatchSize = CleanPlan.BatchSize;
    /// <summary>Archive kinds whose entries the library stores as files with the archive as a path segment.</summary>
    internal static readonly string[] ArchiveExtensions = [".zip", ".cbz"];
    internal static readonly string[] Kinds = ["video", "image", "audio", "text", "gallery"];

    internal sealed record InspectedFile(int Id, string Path, int? ZipFileId);
    internal sealed record InspectedFolder(string Path, int? ZipFileId);

    internal sealed class InspectedEntity
    {
        public int Id { get; init; }
        public List<InspectedFile> Files { get; init; } = [];
        public InspectedFolder? Folder { get; init; }
    }

    /// <summary>One entity's outcome. <see cref="Refresh"/> marks audio/text whose summary must be recomputed after pruning files.</summary>
    /// <remarks>
    /// <see cref="UnlinkedArchiveEntries"/> is the subset of <see cref="MissingFiles"/> whose path runs through an
    /// archive that exists on disk although the row carries no archive link. Older imports wrote such rows;
    /// the bytes are reachable, but the library no longer recognizes the record. They stay in
    /// <see cref="MissingFiles"/> so the clean job behaves as it always has.
    /// <para>
    /// <see cref="OfflineFiles"/> are files (or the gallery folder, as a pseudo file with id 0) under a library folder, or a
    /// first-level subfolder of one, that cannot be reached. Whether they exist is unknown, so they are never in <see cref="MissingFiles"/>, and an entity
    /// with any of them is never an orphan.
    /// </para>
    /// </remarks>
    internal sealed record InspectedEntityResult(
        InspectedEntity Entity,
        IReadOnlyList<InspectedFile> MissingFiles,
        bool Orphan,
        bool Refresh,
        IReadOnlyList<InspectedFile> UnlinkedArchiveEntries,
        IReadOnlyList<OfflineFile> OfflineFiles);

    /// <summary>A file that could not be judged, and the unreachable folder that holds it.</summary>
    internal sealed record OfflineFile(InspectedFile File, LibraryRootAvailability.Root Folder);

    internal sealed record InspectionBatch(string Kind, IReadOnlyList<InspectedEntityResult> Entities, int Checked, int Total);

    internal static IQueryable<InspectedEntity> Query(CoveContext db, string kind) => kind switch
    {
        // Clips use their parent's file; a fileless clip must never be classified as an orphan.
        "video" => db.Videos.AsNoTracking().Where(video => video.ParentVideoId == null)
            .Select(video => new InspectedEntity { Id = video.Id, Files = video.Files.Select(file => new InspectedFile(file.Id, file.Path, file.ZipFileId)).ToList() }),
        "image" => db.Images.AsNoTracking()
            .Select(image => new InspectedEntity { Id = image.Id, Files = image.Files.Select(file => new InspectedFile(file.Id, file.Path, file.ZipFileId)).ToList() }),
        "audio" => db.Audios.AsNoTracking()
            .Select(audio => new InspectedEntity { Id = audio.Id, Files = audio.Files.Select(file => new InspectedFile(file.Id, file.Path, file.ZipFileId)).ToList() }),
        "text" => db.TextDocuments.AsNoTracking()
            .Select(text => new InspectedEntity { Id = text.Id, Files = text.Files.Select(file => new InspectedFile(file.Id, file.Path, file.ZipFileId)).ToList() }),
        "gallery" => db.Galleries.AsNoTracking()
            .Select(gallery => new InspectedEntity
            {
                Id = gallery.Id,
                Files = gallery.Files.Select(file => new InspectedFile(file.Id, file.Path, file.ZipFileId)).ToList(),
                Folder = gallery.Folder == null ? null : new InspectedFolder(gallery.Folder.Path, gallery.Folder.ZipFileId),
            }),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown library entity kind"),
    };

    internal static async Task InspectAsync(
        CoveContext db,
        string kind,
        IReadOnlyList<string> paths,
        LibraryRootAvailability roots,
        Func<InspectionBatch, Task> onBatch,
        IJobProgress progress,
        CancellationToken ct,
        int? entityId = null,
        IReadOnlyCollection<int>? entityIds = null)
    {
        var query = Query(db, kind);
        if (entityId is int singleId) query = query.Where(entity => entity.Id == singleId);
        if (entityIds is not null)
        {
            var ids = entityIds.ToArray();
            query = query.Where(entity => ids.Contains(entity.Id));
        }
        int? afterId = null;
        var checkedCount = 0;
        var total = await query.CountAsync(ct);
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var batch = await query.Where(entity => afterId == null || entity.Id > afterId)
                .OrderBy(entity => entity.Id).Take(BatchSize).ToListAsync(ct);
            if (batch.Count == 0) break;
            afterId = batch[^1].Id;
            var archives = await LoadArchivePathsAsync(db,
                batch.SelectMany(entity => entity.Files.Select(file => file.ZipFileId).Append(entity.Folder?.ZipFileId)), ct);
            // Cache only this batch's checks, including shared archive backing paths.
            var existence = new Dictionary<string, bool>(StringComparer.Ordinal);
            bool Exists(string path)
            {
                if (string.IsNullOrEmpty(path)) return false;
                if (!existence.TryGetValue(path, out var found)) existence[path] = found = File.Exists(path);
                return found;
            }
            string PhysicalPath(string path, int? archiveId) => archiveId is int id && archives.TryGetValue(id, out var archive) ? archive : path;
            bool InScope(string path, int? archiveId) => GeneratePathFilter.Contains(PhysicalPath(path, archiveId), paths);
            bool FileExists(InspectedFile file) => file.ZipFileId is int id ? archives.TryGetValue(id, out var archive) && Exists(archive) : Exists(file.Path);
            LibraryRootAvailability.Root? OfflineFolder(string path, int? archiveId, bool isFolder = false)
                => InScope(path, archiveId) ? roots.UnreachableFolderFor(PhysicalPath(path, archiveId), isFolder && archiveId is null) : null;
            var results = new List<InspectedEntityResult>(batch.Count);
            foreach (var entity in batch)
            {
                ct.ThrowIfCancellationRequested();
                var offline = new List<OfflineFile>();
                foreach (var file in entity.Files)
                    if (OfflineFolder(file.Path, file.ZipFileId) is { } offlineFolder) offline.Add(new OfflineFile(file, offlineFolder));
                var offlineIds = offline.Select(item => item.File.Id).ToHashSet();
                var missing = entity.Files.Where(file => !offlineIds.Contains(file.Id) && InScope(file.Path, file.ZipFileId) && !FileExists(file)).ToList();
                var missingIds = missing.Select(file => file.Id).ToHashSet();
                var orphan = offline.Count == 0 && (paths.Count == 0 || missingIds.Count > 0) && entity.Files.All(file => missingIds.Contains(file.Id));
                if (kind == "gallery")
                {
                    if (entity.Folder is { } folder)
                    {
                        if (OfflineFolder(folder.Path, folder.ZipFileId, isFolder: true) is { } offlineFolder)
                        {
                            offline.Add(new OfflineFile(new InspectedFile(0, folder.Path, folder.ZipFileId), offlineFolder));
                            orphan = false;
                        }
                        else
                            orphan = InScope(folder.Path, folder.ZipFileId)
                                && !(folder.ZipFileId is int id ? archives.TryGetValue(id, out var archive) && Exists(archive) : Directory.Exists(folder.Path));
                    }
                    else
                        orphan = offline.Count == 0 && entity.Files.Count > 0 && missingIds.Count > 0 && entity.Files.All(file => missingIds.Contains(file.Id));
                }
                var refresh = !orphan && missingIds.Count > 0 && kind is "audio" or "text";
                var unlinked = missing.Where(file => file.ZipFileId is null && ArchivePrefixExists(file.Path, Exists)).ToList();
                results.Add(new InspectedEntityResult(entity, missing, orphan, refresh, unlinked, offline));
            }
            checkedCount += batch.Count;
            await onBatch(new InspectionBatch(kind, results, checkedCount, total));
            progress.Report((double)checkedCount / Math.Max(total, 1), $"Checking {kind} records ({checkedCount}/{total})");
        }
    }

    /// <summary>
    /// The entities of a kind with a file, a gallery folder or a backing archive inside <paramref name="folder"/>, so a
    /// caller can inspect those instead of the whole library. Matches without regard to case, so it can return more.
    /// </summary>
    internal static Task<List<int>> EntityIdsUnderAsync(CoveContext db, string kind, string folder, CancellationToken ct)
    {
        const string escape = "\\";
        var self = folder.Replace(escape, escape + escape).Replace("%", escape + "%").Replace("_", escape + "_");
        var inside = self + "/%";
        var archives = db.Set<BaseFileEntity>().Where(file => EF.Functions.ILike(file.Path, inside, escape)).Select(file => (int?)file.Id);
        var ids = kind switch
        {
            "video" => db.VideoFiles.Where(file => file.VideoId != null && (EF.Functions.ILike(file.Path, inside, escape) || archives.Contains(file.ZipFileId))).Select(file => file.VideoId!.Value),
            "image" => db.ImageFiles.Where(file => file.ImageId != null && (EF.Functions.ILike(file.Path, inside, escape) || archives.Contains(file.ZipFileId))).Select(file => file.ImageId!.Value),
            "audio" => db.AudioFiles.Where(file => file.AudioId != null && (EF.Functions.ILike(file.Path, inside, escape) || archives.Contains(file.ZipFileId))).Select(file => file.AudioId!.Value),
            "text" => db.TextFiles.Where(file => file.TextDocumentId != null && (EF.Functions.ILike(file.Path, inside, escape) || archives.Contains(file.ZipFileId))).Select(file => file.TextDocumentId!.Value),
            "gallery" => db.GalleryFiles.Where(file => file.GalleryId != null && (EF.Functions.ILike(file.Path, inside, escape) || archives.Contains(file.ZipFileId))).Select(file => file.GalleryId!.Value)
                .Union(db.Galleries.Where(gallery => gallery.Folder != null && (EF.Functions.ILike(gallery.Folder.Path, self, escape)
                    || EF.Functions.ILike(gallery.Folder.Path, inside, escape) || archives.Contains(gallery.Folder.ZipFileId))).Select(gallery => gallery.Id)),
            _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown library entity kind"),
        };
        return ids.Distinct().ToListAsync(ct);
    }

    /// <summary>
    /// When a path has an archive as one of its directory segments (<c>/library/set.zip/1.jpg</c>), returns
    /// whether that archive exists. Paths with no archive segment return false.
    /// </summary>
    internal static bool ArchivePrefixExists(string path, Func<string, bool> exists)
        => TryGetArchivePrefix(path, out var prefix) && exists(prefix);

    /// <summary>Finds the innermost directory segment of a path that names an archive.</summary>
    internal static bool TryGetArchivePrefix(string path, out string prefix)
    {
        prefix = string.Empty;
        if (string.IsNullOrEmpty(path)) return false;
        var normalized = path.Replace('\\', '/');
        var end = normalized.LastIndexOf('/');
        while (end > 0)
        {
            var candidate = normalized[..end];
            if (ArchiveExtensions.Any(extension => candidate.EndsWith(extension, StringComparison.OrdinalIgnoreCase)))
            {
                prefix = candidate;
                return true;
            }
            end = normalized.LastIndexOf('/', end - 1);
        }
        return false;
    }

    /// <summary>Resolves the backing archive path of each referenced zip file id.</summary>
    internal static async Task<Dictionary<int, string>> LoadArchivePathsAsync(CoveContext db, IEnumerable<int?> zipFileIds, CancellationToken ct)
    {
        var archiveIds = zipFileIds.OfType<int>().Distinct().ToArray();
        var archives = new Dictionary<int, string>();
        foreach (var ids in archiveIds.Chunk(BatchSize))
            foreach (var archive in await db.Set<BaseFileEntity>().AsNoTracking().Where(file => ids.Contains(file.Id))
                .Select(file => new { file.Id, file.Path }).ToListAsync(ct))
                archives[archive.Id] = archive.Path;
        return archives;
    }

    /// <summary>Whether a stored file row's bytes are reachable, looking through its backing archive when it is a virtual entry.</summary>
    internal static async Task<bool> FileExistsAsync(CoveContext db, int fileId, CancellationToken ct)
    {
        var path = await PhysicalPathAsync(db, fileId, ct);
        return !string.IsNullOrEmpty(path) && File.Exists(path);
    }

    /// <summary>The on-disk path holding a file row's bytes: the row's own path, or its backing archive for a virtual entry.</summary>
    internal static async Task<string?> PhysicalPathAsync(CoveContext db, int fileId, CancellationToken ct)
    {
        var file = await db.Set<BaseFileEntity>().AsNoTracking().Where(item => item.Id == fileId)
            .Select(item => new { item.Path, item.ZipFileId }).FirstOrDefaultAsync(ct);
        if (file is null) return null;
        if (file.ZipFileId is int zipId)
            return await db.Set<BaseFileEntity>().AsNoTracking().Where(item => item.Id == zipId).Select(item => item.Path).FirstOrDefaultAsync(ct);
        return file.Path;
    }
}
