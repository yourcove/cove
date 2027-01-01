using System.Runtime.CompilerServices;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services.Health.Checks;

/// <summary>
/// Finds file rows whose bytes are gone, entities that lost every file, and file rows without a
/// parent entity. Uses the same inspector as the legacy clean job so both agree.
/// </summary>
internal sealed class MissingFilesHealthCheck : IHealthCheck
{
    public const string MissingFileCode = "missing-file";
    public const string OrphanCode = "orphan";
    public const string DanglingFileCode = "dangling-file";
    /// <summary>
    /// A record an older import wrote for an archive entry without linking it to the archive. The bytes
    /// exist, but the scanner no longer recognizes the row and usually re-imported the entry as a new,
    /// linked record, which makes this one a leftover duplicate.
    /// </summary>
    public const string UnlinkedArchiveEntryCode = "unlinked-archive-entry";
    /// <summary>
    /// Every leftover <see cref="UnlinkedArchiveEntryCode"/> record inside one archive the library knows, reported once
    /// against the archive (and its gallery) instead of once per entry. A zip gallery holds dozens or hundreds of
    /// entries, so per-entry issues buried the list without adding anything to act on.
    /// </summary>
    public const string LeftoverArchiveEntriesCode = "leftover-archive-entries";
    /// <summary>
    /// A configured library folder, or a first-level subfolder of one that holds records, that cannot be reached. Reported
    /// once instead of one missing file per record under it.
    /// Not reported for folders marked as possibly offline.
    /// </summary>
    public const string LibraryPathOfflineCode = "library-path-offline";
    private static readonly string[] OfflineRootFixes = [HealthFixIds.Reprobe, HealthFixIds.Ignore];
    // A library folder that is gone for good is removed in the settings; a subfolder has no setting, so its issue offers the fix.
    private static readonly string[] OfflineSubfolderFixes = [HealthFixIds.Reprobe, HealthFixIds.ConfirmFolderRemoved, HealthFixIds.Ignore];

    /// <summary>One leftover archive-entry file row. <see cref="WholeEntity"/> marks an entity whose files are all leftovers.</summary>
    internal sealed record LeftoverEntry(string Kind, int EntityId, LibraryFileInspector.InspectedFile File, bool WholeEntity);

    // Ordered as the UI offers them: verification first, destructive removal last.
    private static readonly string[] MissingFileFixes = [HealthFixIds.Reprobe, HealthFixIds.RescanLibrary, HealthFixIds.RelinkManually, HealthFixIds.RemoveRecord, HealthFixIds.Ignore];
    private static readonly string[] OrphanFixes = [HealthFixIds.Reprobe, HealthFixIds.RescanLibrary, HealthFixIds.RemoveRecord, HealthFixIds.Ignore];
    private static readonly string[] OrphanSingleFileFixes = [HealthFixIds.Reprobe, HealthFixIds.RescanLibrary, HealthFixIds.RelinkManually, HealthFixIds.RemoveRecord, HealthFixIds.Ignore];
    private static readonly string[] DanglingFixes = [HealthFixIds.Reprobe, HealthFixIds.RemoveRecord, HealthFixIds.Ignore];
    private static readonly string[] LeftoverWithTwinFixes = [HealthFixIds.Reprobe, HealthFixIds.RemoveRecord, HealthFixIds.Ignore];
    private static readonly string[] LeftoverWithoutTwinFixes = [HealthFixIds.Reprobe, HealthFixIds.RescanLibrary, HealthFixIds.RemoveRecord, HealthFixIds.Ignore];

    public HealthCheckDescriptor Descriptor { get; } = new(
        HealthCheckIds.MissingFiles,
        "Missing files",
        "Library records whose files no longer exist on disk, entities that lost every file, and file rows without an owner.",
        [HealthEntityKinds.Video, HealthEntityKinds.Image, HealthEntityKinds.Audio, HealthEntityKinds.Text, HealthEntityKinds.Gallery, HealthEntityKinds.File],
        [HealthFixIds.Reprobe, HealthFixIds.RescanLibrary, HealthFixIds.RelinkManually, HealthFixIds.RemoveRecord, HealthFixIds.ConfirmFolderRemoved, HealthFixIds.Ignore]);

    public async IAsyncEnumerable<HealthFinding> ExecuteAsync(HealthCheckContext context, IJobProgress progress, [EnumeratorCancellation] CancellationToken ct)
    {
        // Leftovers are collected across every kind and batch so each archive is reported once, however its
        // entries are spread over inspection pages.
        var leftovers = new List<LeftoverEntry>();
        // Records the inspector could not judge because the library folder or subfolder that holds them is unreachable, counted per folder.
        var offlineRecords = new Dictionary<string, int>(Cove.Core.Common.FilesystemPaths.PathComparer);
        foreach (var kind in LibraryFileInspector.Kinds)
        {
            var pending = new List<HealthFinding>();
            await LibraryFileInspector.InspectAsync(context.Db, kind, context.IncludePaths, context.Roots, batch =>
            {
                foreach (var result in batch.Entities)
                {
                    pending.AddRange(Classify(kind, result, leftovers));
                    foreach (var folder in result.OfflineFiles.Select(file => file.Folder).Distinct())
                        offlineRecords[folder.Path] = offlineRecords.GetValueOrDefault(folder.Path) + 1;
                }
                return Task.CompletedTask;
            }, progress, ct);
            foreach (var finding in pending)
                yield return finding;
        }
        foreach (var finding in await DescribeLeftoversAsync(context.Db, leftovers, ct))
            yield return finding;

        foreach (var root in context.Roots.UnreachableRoots().Where(root => RootInScope(context, root.Path)).Concat(context.Roots.UnreachableSubfolders()))
        {
            // Issues already recorded under the folder stay as they are until the folder can be checked again.
            context.PreservedPaths.Add(root.Path);
            if (!root.MayBeOffline)
                yield return DescribeOfflineRoot(root, offlineRecords.GetValueOrDefault(root.Path));
        }

        await foreach (var (fileId, path) in LibraryRecordRemover.EnumerateDanglingAsync(context.Db, context.IncludePaths, ct))
            yield return new HealthFinding(HealthEntityKinds.File, fileId, fileId, DanglingFileCode, path,
                "The file row has no owning entity.", null, DanglingFixes);
    }

    /// <summary>Whether a run limited to some folders covers <paramref name="rootPath"/> or a folder inside it.</summary>
    private static bool RootInScope(HealthCheckContext context, string rootPath)
        => context.IncludePaths.Count == 0
            || GeneratePathFilter.Contains(rootPath, context.IncludePaths)
            || context.IncludePaths.Any(path => GeneratePathFilter.Contains(path, [rootPath]));

    internal static HealthFinding DescribeOfflineRoot(LibraryRootAvailability.Root root, int records)
    {
        var subject = $"Cove cannot read this {(root.IsSubfolder ? "subfolder of a library folder" : "library folder")}: it is missing, empty or not readable" + records switch
        {
            0 => ".",
            1 => ", so the 1 record under it was not checked.",
            _ => $", so the {records:N0} records under it were not checked.",
        };
        var advice = root.IsSubfolder
            ? " If you moved or renamed it inside the library, scan the library. If you deleted or emptied it on purpose, use \"Folder was removed\" to delete its records."
            : " If it is disconnected on purpose, turn on \"May be offline\" for the folder under Settings → Library → Paths & Storage; if you no longer use it, remove it there.";
        return new HealthFinding(HealthEntityKinds.LibraryPath, 0, 0, LibraryPathOfflineCode, root.Path,
            subject + " Nothing under it is reported missing or removed until it can be read again. Reconnect the drive or share and check again." + advice,
            $"{{\"records\":{records}}}", root.IsSubfolder ? OfflineSubfolderFixes : OfflineRootFixes, LibraryRootAvailability.SubjectKey(root.Path));
    }

    /// <summary>Ids of leftover files for which their archive already has a linked row for the same entry.</summary>
    private static async Task<HashSet<int>> LoadLinkedTwinsAsync(CoveContext db, int archiveId, string archivePath, IEnumerable<LeftoverEntry> entries, CancellationToken ct)
    {
        // A linked row's basename is the entry's full path inside the archive (folder/001.jpg), not just its file name.
        var linkedEntries = (await db.Set<BaseFileEntity>().AsNoTracking().Where(file => file.ZipFileId == archiveId)
            .Select(file => file.Basename).ToListAsync(ct)).Select(name => name.Replace('\\', '/')).ToHashSet(StringComparer.OrdinalIgnoreCase);
        return entries.Where(entry => EntryPathInArchive(entry.File.Path, archivePath) is { } inner && linkedEntries.Contains(inner))
            .Select(entry => entry.File.Id).ToHashSet();
    }

    /// <summary>The entry's path relative to its archive, with '/' separators, or null when it is not inside that archive.</summary>
    internal static string? EntryPathInArchive(string path, string archivePath)
    {
        var normalized = path.Replace('\\', '/');
        var prefix = archivePath.Replace('\\', '/') + "/";
        return normalized.Length > prefix.Length && normalized.StartsWith(prefix, StringComparison.Ordinal) ? normalized[prefix.Length..] : null;
    }

    private sealed record ArchiveRow(int Id, string Path, int? GalleryId);

    /// <summary>
    /// Turns leftover entries into findings: one per archive the library has a row for, attached to the gallery that
    /// owns the archive when there is one, and the older per-entry findings for archives the library does not know.
    /// </summary>
    internal static async Task<List<HealthFinding>> DescribeLeftoversAsync(CoveContext db, IReadOnlyList<LeftoverEntry> leftovers, CancellationToken ct)
    {
        var findings = new List<HealthFinding>();
        if (leftovers.Count == 0) return findings;
        var byArchive = leftovers
            .GroupBy(entry => LibraryFileInspector.TryGetArchivePrefix(entry.File.Path, out var archive) ? archive : string.Empty, StringComparer.Ordinal)
            .ToList();
        var rows = await LoadArchiveRowsAsync(db, byArchive.Select(group => group.Key).Where(path => path.Length > 0), ct);
        foreach (var group in byArchive)
        {
            ct.ThrowIfCancellationRequested();
            if (rows.TryGetValue(group.Key, out var row))
            {
                var twins = await LoadLinkedTwinsAsync(db, row.Id, row.Path, group, ct);
                findings.Add(DescribeArchive(row.GalleryId is int galleryId ? HealthEntityKinds.Gallery : HealthEntityKinds.File,
                    row.GalleryId ?? row.Id, row.Id, row.Path, group.ToList(), twins));
                continue;
            }
            // Without an archive row there is nothing to attach a grouped issue to, and no linked twin can exist.
            foreach (var entity in group.GroupBy(entry => (entry.Kind, entry.EntityId, entry.WholeEntity)))
            {
                if (entity.Key.WholeEntity)
                    findings.Add(DescribeLeftover(entity.Key.Kind, entity.Key.EntityId, 0, entity.First().File.Path, hasTwin: false));
                else
                    findings.AddRange(entity.Select(entry => DescribeLeftover(entry.Kind, entry.EntityId, entry.File.Id, entry.File.Path, hasTwin: false)));
            }
        }
        return findings;
    }

    private static async Task<Dictionary<string, ArchiveRow>> LoadArchiveRowsAsync(CoveContext db, IEnumerable<string> archivePaths, CancellationToken ct)
    {
        var rows = new Dictionary<string, ArchiveRow>(StringComparer.Ordinal);
        foreach (var paths in archivePaths.Distinct(StringComparer.Ordinal).Chunk(LibraryFileInspector.BatchSize))
        {
            var files = await db.Set<BaseFileEntity>().AsNoTracking().Where(file => paths.Contains(file.Path))
                .OrderBy(file => file.Id).Select(file => new { file.Id, file.Path }).ToListAsync(ct);
            var ids = files.Select(file => file.Id).ToArray();
            var galleries = await db.GalleryFiles.AsNoTracking().Where(file => ids.Contains(file.Id) && file.GalleryId != null)
                .ToDictionaryAsync(file => file.Id, file => file.GalleryId, ct);
            foreach (var file in files)
                rows.TryAdd(file.Path, new ArchiveRow(file.Id, file.Path, galleries.GetValueOrDefault(file.Id)));
        }
        return rows;
    }

    private static HealthFinding DescribeArchive(string kind, int entityId, int archiveId, string archivePath, IReadOnlyList<LeftoverEntry> entries, IReadOnlySet<int> twins)
    {
        var count = entries.Count;
        var twinned = entries.Count(entry => twins.Contains(entry.File.Id));
        var records = entries.Select(entry => (entry.Kind, entry.EntityId)).Distinct().Count();
        var subject = count == 1
            ? "An older import recorded 1 entry of this archive without linking it to the archive."
            : $"An older import recorded {count:N0} entries of this archive without linking them to the archive.";
        var outcome = twinned == count
            ? count == 1
                ? " The scanner has since imported the entry as a linked record, so the old one is a leftover duplicate."
                : " The scanner has since imported every entry as a linked record, so these are leftover duplicates."
            : twinned == 0
                ? " No linked record of these entries exists yet; rescanning the archive imports them properly."
                : $" The scanner has since imported {twinned:N0} of them as linked records; the other {count - twinned:N0} have no linked record yet, so rescan the archive before removing them.";
        return new HealthFinding(kind, entityId, archiveId, LeftoverArchiveEntriesCode, archivePath, subject + outcome,
            $"{{\"entries\":{count},\"records\":{records},\"linkedTwins\":{twinned}}}",
            twinned == count ? LeftoverWithTwinFixes : LeftoverWithoutTwinFixes);
    }

    /// <summary>
    /// Re-inspects every record that still points inside <paramref name="archivePath"/> without an archive link and
    /// returns its leftover entries, so fixes act on the archive as it is now rather than on what a run once saw.
    /// </summary>
    internal static async Task<List<LeftoverEntry>> InspectArchiveAsync(CoveContext db, string archivePath, LibraryRootAvailability roots, CancellationToken ct)
    {
        var entries = new List<LeftoverEntry>();
        foreach (var kind in LibraryFileInspector.Kinds)
        {
            // StartsWith narrows the scan in SQL; the exact archive match below drops siblings such as set.zip2/.
            var ids = await (kind switch
            {
                HealthEntityKinds.Video => db.VideoFiles.Where(file => file.ZipFileId == null && file.VideoId != null && file.Path.StartsWith(archivePath)).Select(file => file.VideoId!.Value),
                HealthEntityKinds.Image => db.ImageFiles.Where(file => file.ZipFileId == null && file.ImageId != null && file.Path.StartsWith(archivePath)).Select(file => file.ImageId!.Value),
                HealthEntityKinds.Audio => db.AudioFiles.Where(file => file.ZipFileId == null && file.AudioId != null && file.Path.StartsWith(archivePath)).Select(file => file.AudioId!.Value),
                HealthEntityKinds.Text => db.TextFiles.Where(file => file.ZipFileId == null && file.TextDocumentId != null && file.Path.StartsWith(archivePath)).Select(file => file.TextDocumentId!.Value),
                HealthEntityKinds.Gallery => db.GalleryFiles.Where(file => file.ZipFileId == null && file.GalleryId != null && file.Path.StartsWith(archivePath)).Select(file => file.GalleryId!.Value),
                _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Unknown library entity kind"),
            }).Distinct().ToListAsync(ct);
            foreach (var chunk in ids.Chunk(LibraryFileInspector.BatchSize))
            {
                await LibraryFileInspector.InspectAsync(db, kind, [], roots, batch =>
                {
                    foreach (var result in batch.Entities)
                        Classify(kind, result, entries);
                    return Task.CompletedTask;
                }, NullProgress.Instance, ct, entityIds: chunk);
            }
        }
        entries.RemoveAll(entry => !LibraryFileInspector.TryGetArchivePrefix(entry.File.Path, out var archive) || !string.Equals(archive, archivePath, StringComparison.Ordinal));
        return entries;
    }

    private static HealthFinding DescribeLeftover(string kind, int entityId, int fileId, string? path, bool hasTwin)
        => new(kind, entityId, fileId, UnlinkedArchiveEntryCode, path,
            hasTwin
                ? "An older import recorded this archive entry without linking it to its archive. The scanner has since imported the same entry as a linked record, so this one is a leftover duplicate."
                : "An older import recorded this archive entry without linking it to its archive. No linked record of the entry exists yet; rescanning the archive imports it properly.",
            hasTwin ? "{\"linkedTwin\":true}" : "{\"linkedTwin\":false}",
            hasTwin ? LeftoverWithTwinFixes : LeftoverWithoutTwinFixes);

    /// <summary>
    /// Returns the orphan and missing-file findings of one entity and appends its leftover archive entries to
    /// <paramref name="leftovers"/>, which are reported per archive once inspection is complete.
    /// </summary>
    private static List<HealthFinding> Classify(string kind, LibraryFileInspector.InspectedEntityResult result, List<LeftoverEntry> leftovers)
    {
        var findings = new List<HealthFinding>();
        var leftoverIds = result.UnlinkedArchiveEntries.Select(file => file.Id).ToHashSet();
        // An entity whose files are all leftover archive entries is a leftover, not an orphan: its bytes exist,
        // only the record is stale.
        if (result.Orphan && result.Entity.Files.Count > 0 && result.Entity.Files.All(file => leftoverIds.Contains(file.Id)))
        {
            leftovers.AddRange(result.Entity.Files.Select(file => new LeftoverEntry(kind, result.Entity.Id, file, WholeEntity: true)));
            return findings;
        }
        if (result.Orphan)
        {
            var path = result.Entity.Files.FirstOrDefault()?.Path ?? result.Entity.Folder?.Path;
            var detail = result.Entity.Folder is not null && result.Entity.Files.Count == 0
                ? "The gallery folder no longer exists."
                : result.Entity.Files.Count == 1 ? "Its only file is missing." : $"All {result.Entity.Files.Count} files are missing.";
            findings.Add(new HealthFinding(kind, result.Entity.Id, 0, OrphanCode, path, detail, null,
                result.Entity.Files.Count == 1 ? OrphanSingleFileFixes : OrphanFixes));
            return findings;
        }
        leftovers.AddRange(result.UnlinkedArchiveEntries.Select(file => new LeftoverEntry(kind, result.Entity.Id, file, WholeEntity: false)));
        foreach (var file in result.MissingFiles.Where(file => !leftoverIds.Contains(file.Id)))
            findings.Add(new HealthFinding(kind, result.Entity.Id, file.Id, MissingFileCode, file.Path,
                file.ZipFileId is null ? "The file no longer exists on disk." : "The archive containing this entry no longer exists.", null, MissingFileFixes));
        return findings;
    }

    public async Task<HealthFinding?> ReprobeAsync(HealthCheckContext context, FileHealthIssue issue, CancellationToken ct)
    {
        switch (issue.Code)
        {
            case LibraryPathOfflineCode:
            {
                // Closes once the folder is reachable again, marked as possibly offline, or no longer a library folder.
                var root = context.Roots.RootFor(issue.Path);
                if (root is not null && !LibraryRootAvailability.Normalize(issue.Path!).Equals(root.Path, Cove.Core.Common.FilesystemPaths.PathComparison))
                {
                    // A subfolder's issue also closes once no record is left under it, such as after a scan relinked moved files.
                    if (root.MayBeOffline || context.Roots.UnreachableFolderFor(issue.Path, isFolder: true) is not { } offline) return null;
                    // The whole library folder is offline, which says nothing new about the subfolder.
                    if (!offline.IsSubfolder) return Refresh(issue);
                    // A former library folder deeper inside one is not judged on its own; the folder around it gets its own issue.
                    if (!offline.Path.Equals(LibraryRootAvailability.Normalize(issue.Path!), Cove.Core.Common.FilesystemPaths.PathComparison)) return null;
                    var records = 0;
                    foreach (var kind in LibraryFileInspector.Kinds)
                        records += (await LibraryFileInspector.EntityIdsUnderAsync(context.Db, kind, offline.Path, ct)).Count;
                    return records > 0 ? DescribeOfflineRoot(offline, records) : null;
                }
                return root is not null && LibraryRootAvailability.Normalize(issue.Path!).Equals(root.Path, Cove.Core.Common.FilesystemPaths.PathComparison)
                    && !root.MayBeOffline && !context.Roots.IsReachable(root)
                    ? Refresh(issue) : null;
            }
            case DanglingFileCode:
            {
                var stillDangling = await context.Db.Set<BaseFileEntity>().AsNoTracking().AnyAsync(file => file.Id == issue.FileId, ct)
                    && await LibraryRecordRemover.EnumerateDanglingAsync(context.Db, [], ct).AnyAsync(file => file.Id == issue.FileId, ct);
                return stillDangling ? Refresh(issue) : null;
            }
            case LeftoverArchiveEntriesCode:
            {
                var archivePath = await context.Db.Set<BaseFileEntity>().AsNoTracking().Where(file => file.Id == issue.FileId)
                    .Select(file => file.Path).FirstOrDefaultAsync(ct);
                // Once the archive is gone its entries are ordinary missing files, which the next run reports as such.
                if (string.IsNullOrEmpty(archivePath)) return null;
                // An archive on an unreachable library folder is unknown, not gone.
                if (context.Roots.UnreachableFolderFor(archivePath) is not null) return Refresh(issue);
                if (!File.Exists(archivePath)) return null;
                var entries = await InspectArchiveAsync(context.Db, archivePath, context.Roots, ct);
                if (entries.Count == 0) return null;
                var twins = await LoadLinkedTwinsAsync(context.Db, issue.FileId, archivePath, entries, ct);
                return DescribeArchive(issue.EntityKind, issue.EntityId, issue.FileId, archivePath, entries, twins);
            }
            case UnlinkedArchiveEntryCode when issue.FileId != 0:
            case MissingFileCode:
                return await LibraryFileInspector.FileExistsAsync(context.Db, issue.FileId, ct) ? null
                    : await context.Db.Set<BaseFileEntity>().AsNoTracking().AnyAsync(file => file.Id == issue.FileId, ct) ? Refresh(issue) : null;
            case UnlinkedArchiveEntryCode:
            case OrphanCode:
            {
                if (!LibraryFileInspector.Kinds.Contains(issue.EntityKind)) return null;
                HealthFinding? current = null;
                var found = false;
                var query = LibraryFileInspector.Query(context.Db, issue.EntityKind).Where(entity => entity.Id == issue.EntityId);
                if (!await query.AnyAsync(ct)) return null;
                await LibraryFileInspector.InspectAsync(context.Db, issue.EntityKind, [], context.Roots, batch =>
                {
                    foreach (var result in batch.Entities.Where(result => result.Entity.Id == issue.EntityId))
                    {
                        found = true;
                        // While part of the record sits on an unreachable folder the issue can be neither confirmed nor closed.
                        current = result.Orphan || result.OfflineFiles.Count > 0 ? Refresh(issue) : null;
                    }
                    return Task.CompletedTask;
                }, NullProgress.Instance, ct, entityId: issue.EntityId);
                return found ? current : null;
            }
            default:
                return null;
        }
    }

    private static HealthFinding Refresh(FileHealthIssue issue)
        => new(issue.EntityKind, issue.EntityId, issue.FileId, issue.Code, issue.Path, issue.Detail, issue.DataJson, issue.ApplicableFixes, issue.SubjectKey);
}

internal sealed class NullProgress : IJobProgress
{
    public static readonly NullProgress Instance = new();
    public void Report(double progress, string? subTask = null) { }
}
