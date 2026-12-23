using Cove.Api.Services.Health.Checks;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Api.Services.Health.Fixes;

/// <summary>
/// Deletes library records whose files are gone, the way the clean job does, but only for the selected issues:
/// missing file rows directly, whole entities through <see cref="BulkEntityDeletionService"/> so their dependent rows
/// and generated files go with them. Every file is re-verified as still missing before anything is deleted.
/// </summary>
internal sealed class RemoveRecordFix : IHealthFix
{
    public HealthFixDescriptor Descriptor { get; } = new(
        HealthFixIds.RemoveRecord,
        "Remove record",
        "Delete the library record (and its metadata) for a file that no longer exists. Files on disk are never touched.",
        Destructive: true,
        RunsInBackground: true,
        RequiredPermission: Permissions.LibraryClean,
        RequiresInput: false);

    public async Task ExecuteAsync(HealthFixContext context, IReadOnlyList<FileHealthIssue> issues, IHealthFixOutcomeSink outcomes, IJobProgress progress, CancellationToken ct)
    {
        var db = context.Db;
        // A file under an unreachable library folder or subfolder may well exist; its record is never removed while the folder is offline.
        var roots = LibraryRootAvailability.FromConfiguration(context.Services.GetService<CoveConfiguration>() ?? new CoveConfiguration());
        static string OfflineReason(LibraryRootAvailability.Root root)
            => $"The folder {root.Path} is missing, empty or cannot be read, so whether the file exists is unknown; nothing was removed."
                + (root.IsSubfolder ? " If you deleted the folder on purpose, " + (root.MayBeOffline ? "turn off \"May be offline\" for its library folder, " : "") + "run the check again and use \"Folder was removed\" on the folder's own issue." : "");
        var fileIds = new List<int>();
        var fileIssues = new List<FileHealthIssue>();
        var orphans = new Dictionary<string, List<(int EntityId, FileHealthIssue Issue)>>();
        var refresh = new Dictionary<string, HashSet<int>>();
        // Grouped archive issues: the entities removed whole, and the issues to report once everything is deleted.
        var archiveEntities = new Dictionary<string, HashSet<int>>();
        var archiveIssues = new List<FileHealthIssue>();

        foreach (var issue in issues)
        {
            ct.ThrowIfCancellationRequested();
            if (issue.Code == MissingFilesHealthCheck.LeftoverArchiveEntriesCode)
            {
                var archivePath = await db.Set<BaseFileEntity>().AsNoTracking().Where(file => file.Id == issue.FileId)
                    .Select(file => file.Path).FirstOrDefaultAsync(ct);
                // Without the archive, "leftover" can no longer be told apart from "missing"; let a fresh run classify the records.
                if (string.IsNullOrEmpty(archivePath) || !File.Exists(archivePath))
                {
                    outcomes.Skipped(issue.Id, "The archive is gone; run the check again before removing anything.");
                    continue;
                }
                var entries = await MissingFilesHealthCheck.InspectArchiveAsync(db, archivePath, roots, ct);
                if (entries.Count == 0)
                {
                    outcomes.Succeeded(issue.Id, "The leftover records were already gone.");
                    continue;
                }
                foreach (var entry in entries)
                {
                    if (entry.WholeEntity)
                    {
                        (archiveEntities.TryGetValue(entry.Kind, out var whole) ? whole : archiveEntities[entry.Kind] = []).Add(entry.EntityId);
                        continue;
                    }
                    fileIds.Add(entry.File.Id);
                    if (entry.Kind is HealthEntityKinds.Audio or HealthEntityKinds.Text)
                        (refresh.TryGetValue(entry.Kind, out var set) ? set : refresh[entry.Kind] = []).Add(entry.EntityId);
                }
                archiveIssues.Add(issue);
                continue;
            }
            // A leftover archive entry is removed like a missing file, or like an orphan when it names the whole entity.
            var code = issue.Code == MissingFilesHealthCheck.UnlinkedArchiveEntryCode
                ? issue.FileId == 0 ? MissingFilesHealthCheck.OrphanCode : MissingFilesHealthCheck.MissingFileCode
                : issue.Code;
            switch (code)
            {
                case MissingFilesHealthCheck.MissingFileCode:
                case MissingFilesHealthCheck.DanglingFileCode:
                    if (issue.FileId == 0)
                    {
                        outcomes.Failed(issue.Id, "The issue does not name a file row.");
                        break;
                    }
                    if (!await db.Set<BaseFileEntity>().AsNoTracking().AnyAsync(file => file.Id == issue.FileId, ct))
                    {
                        outcomes.Succeeded(issue.Id, "The record was already gone.");
                        break;
                    }
                    if (roots.UnreachableFolderFor(await LibraryFileInspector.PhysicalPathAsync(db, issue.FileId, ct)) is { } offlineRoot
                        && code == MissingFilesHealthCheck.MissingFileCode)
                    {
                        outcomes.Skipped(issue.Id, OfflineReason(offlineRoot));
                        break;
                    }
                    // A row without an owning entity is removed whether or not its file exists, as Clean removes it: the file
                    // stays on disk, and the next scan imports it again as a proper record.
                    if (code == MissingFilesHealthCheck.MissingFileCode && await LibraryFileInspector.FileExistsAsync(db, issue.FileId, ct))
                    {
                        outcomes.Skipped(issue.Id, "The file exists again; nothing was removed.");
                        break;
                    }
                    fileIds.Add(issue.FileId);
                    fileIssues.Add(issue);
                    if (issue.EntityKind is HealthEntityKinds.Audio or HealthEntityKinds.Text)
                        (refresh.TryGetValue(issue.EntityKind, out var set) ? set : refresh[issue.EntityKind] = []).Add(issue.EntityId);
                    break;
                case MissingFilesHealthCheck.OrphanCode:
                    if (!LibraryFileInspector.Kinds.Contains(issue.EntityKind))
                    {
                        outcomes.Failed(issue.Id, "Unknown entity kind.");
                        break;
                    }
                    var stillOrphan = false;
                    var exists = false;
                    LibraryRootAvailability.Root? orphanOfflineRoot = null;
                    await LibraryFileInspector.InspectAsync(db, issue.EntityKind, [], roots, batch =>
                    {
                        foreach (var result in batch.Entities)
                        {
                            exists = true;
                            stillOrphan = result.Orphan;
                            orphanOfflineRoot = result.OfflineFiles.FirstOrDefault()?.Folder;
                        }
                        return Task.CompletedTask;
                    }, NullProgress.Instance, ct, entityId: issue.EntityId);
                    if (!exists)
                    {
                        outcomes.Succeeded(issue.Id, "The record was already gone.");
                        break;
                    }
                    if (orphanOfflineRoot is not null)
                    {
                        outcomes.Skipped(issue.Id, OfflineReason(orphanOfflineRoot));
                        break;
                    }
                    if (!stillOrphan)
                    {
                        outcomes.Skipped(issue.Id, "At least one file exists again; nothing was removed.");
                        break;
                    }
                    (orphans.TryGetValue(issue.EntityKind, out var list) ? list : orphans[issue.EntityKind] = []).Add((issue.EntityId, issue));
                    break;
                default:
                    outcomes.Failed(issue.Id, "This fix only removes records reported by the missing-files check.");
                    break;
            }
        }

        var now = DateTime.UtcNow;
        if (fileIds.Count > 0)
        {
            await LibraryRecordRemover.DeleteFilesAsync(db, fileIds.Distinct().ToArray(), ct);
            foreach (var issue in fileIssues)
                outcomes.Succeeded(issue.Id);
            await FileHealthIssueStore.ResolveForFilesAsync(db, fileIds, null, FileHealthIssueStore.RecordRemovedReason, now, CancellationToken.None);
        }
        // Whole entities are removed the way Clean removes orphans, so their dependent rows and generated files go too.
        var scopeFactory = context.Services.GetRequiredService<IServiceScopeFactory>();
        var logger = context.Services.GetService<ILogger<RemoveRecordFix>>() ?? (ILogger)NullLogger.Instance;
        var deletion = new BulkDeletionExecutionContext();
        foreach (var (kind, entries) in orphans)
        {
            var result = await LibraryRecordRemover.DeleteEntitiesAsync(scopeFactory, kind, entries.Select(entry => entry.EntityId).ToArray(),
                deletion, logger, null, ct, context.Principal);
            var failed = result.Failed.ToHashSet();
            foreach (var (entityId, issue) in entries)
            {
                if (failed.Contains(entityId)) outcomes.Failed(issue.Id, "The record could not be removed; see the server log.");
                else outcomes.Succeeded(issue.Id);
            }
            await FileHealthIssueStore.ResolveForEntitiesAsync(db, kind, result.Removed, null, FileHealthIssueStore.RecordRemovedReason, now, CancellationToken.None);
        }
        var archiveFailed = false;
        foreach (var (kind, ids) in archiveEntities)
        {
            var result = await LibraryRecordRemover.DeleteEntitiesAsync(scopeFactory, kind, ids.ToArray(), deletion, logger, null, ct, context.Principal);
            archiveFailed |= result.Failed.Count > 0;
            await FileHealthIssueStore.ResolveForEntitiesAsync(db, kind, result.Removed, null, FileHealthIssueStore.RecordRemovedReason, now, CancellationToken.None);
        }
        foreach (var issue in archiveIssues)
        {
            // Entries of several archives can share a page, so a failure is reported on every archive issue of the run.
            if (archiveFailed) outcomes.Failed(issue.Id, "Some leftover records could not be removed; see the server log, then check again.");
            else outcomes.Succeeded(issue.Id);
        }
        foreach (var (kind, ids) in refresh)
        {
            // Entities removed as orphans no longer need a summary; refreshing a deleted id is a no-op.
            await LibraryRecordRemover.RefreshSummariesAsync(db, kind, ids.ToArray(), ct);
        }
    }

    /// <summary>Derived counts are recomputed once per job, not per batch: the recompute walks the whole library.</summary>
    public async Task FinalizeAsync(HealthFixContext context, int succeeded, IJobProgress progress, CancellationToken ct)
    {
        if (succeeded > 0)
            await LibraryRecordRemover.RecomputeCountsAsync(context.Db, progress, ct);
    }
}
