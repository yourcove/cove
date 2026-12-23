using Cove.Api.Services.Health.Checks;
using Cove.Core.Auth;
using Cove.Core.Common;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Api.Services.Health.Fixes;

/// <summary>
/// Deletes the records under an offline subfolder of a library folder once the user confirms that the subfolder is gone.
/// Cove cannot tell a deleted subfolder from an unplugged drive, so Clean and the other fixes leave its records alone.
/// Records with a file elsewhere lose only the files under the subfolder. Nothing is remembered: a folder that comes back
/// is scanned like any other.
/// </summary>
internal sealed class ConfirmFolderRemovedFix : IHealthFix
{
    public HealthFixDescriptor Descriptor { get; } = new(
        HealthFixIds.ConfirmFolderRemoved,
        "Folder was removed",
        "Confirm that the folder is gone for good and delete the library records (and their metadata) of everything that was in it. Do not use this for a drive that is only disconnected.",
        Destructive: true,
        RunsInBackground: true,
        RequiredPermission: Permissions.LibraryClean,
        RequiresInput: false);

    public async Task ExecuteAsync(HealthFixContext context, IReadOnlyList<FileHealthIssue> issues, IHealthFixOutcomeSink outcomes, IJobProgress progress, CancellationToken ct)
    {
        var logger = context.Services.GetService<ILogger<ConfirmFolderRemovedFix>>() ?? (ILogger)NullLogger.Instance;
        foreach (var issue in issues)
        {
            ct.ThrowIfCancellationRequested();
            try
            {
                await RemoveAsync(context, issue, outcomes, logger, ct);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Folders confirmed earlier in the batch keep their own outcome.
                logger.LogWarning(ex, "Could not remove the records of a folder confirmed as removed (issue {IssueId})", issue.Id);
                outcomes.Failed(issue.Id, ex.Message);
            }
        }
    }

    private static async Task RemoveAsync(HealthFixContext context, FileHealthIssue issue, IHealthFixOutcomeSink outcomes, ILogger logger, CancellationToken ct)
    {
        var db = context.Db;
        var roots = Availability(context);
        if (WhyNotConfirmable(roots, issue.Path) is { } reason)
        {
            outcomes.Skipped(issue.Id, reason);
            return;
        }

        var folder = issue.Path!;
        var fileIds = new List<int>();
        var entities = new Dictionary<string, List<int>>();
        var refresh = new Dictionary<string, List<int>>();
        foreach (var kind in LibraryFileInspector.Kinds)
        {
            var whole = entities[kind] = [];
            var partial = refresh[kind] = [];
            foreach (var chunk in (await LibraryFileInspector.EntityIdsUnderAsync(db, kind, folder, ct)).Chunk(LibraryFileInspector.BatchSize))
            {
                await LibraryFileInspector.InspectAsync(db, kind, [], roots, batch =>
                {
                    foreach (var result in batch.Entities)
                    {
                        var gone = result.OfflineFiles.Where(file => IsFolder(file.Folder, folder)).Select(file => file.File.Id).ToHashSet();
                        if (gone.Count == 0) continue;
                        // As in Clean, a folder gallery goes with its folder, and any other record once it has no file left. A
                        // file in another offline folder may still exist, so it keeps the record.
                        var removeWhole = result.Entity.Folder is not null
                            ? gone.Contains(0)
                            : result.Entity.Files.All(file => gone.Contains(file.Id) || result.MissingFiles.Contains(file));
                        if (removeWhole)
                        {
                            whole.Add(result.Entity.Id);
                            continue;
                        }
                        fileIds.AddRange(gone.Where(id => id != 0));
                        partial.Add(result.Entity.Id);
                    }
                    return Task.CompletedTask;
                }, NullProgress.Instance, ct, entityIds: chunk);
            }
        }

        // The drive may have been reconnected, or the whole library folder disconnected, while the records were inspected.
        var recheck = Availability(context);
        if (WhyNotConfirmable(recheck, folder) is { } changed)
        {
            outcomes.Skipped(issue.Id, changed);
            return;
        }
        // Another drive lost meanwhile makes the files on it look missing, and with them records that must be kept.
        if (roots.FoldersLostBy(recheck) is { Count: > 0 } lost)
        {
            outcomes.Skipped(issue.Id, $"The folder {lost[0].Path} became missing, empty or unreadable while the records were checked; nothing was removed. Reconnect it and try again.");
            return;
        }

        var scopeFactory = context.Services.GetRequiredService<IServiceScopeFactory>();
        var deletion = new BulkDeletionExecutionContext();
        var now = DateTime.UtcNow;
        var removed = 0;
        var failed = 0;
        foreach (var (kind, ids) in entities.Where(entry => entry.Value.Count > 0))
        {
            var result = await LibraryRecordRemover.DeleteEntitiesAsync(scopeFactory, kind, ids, deletion, logger, null, ct, context.Principal);
            removed += result.Removed.Count;
            failed += result.Failed.Count;
            await FileHealthIssueStore.ResolveForEntitiesAsync(db, kind, result.Removed, null, FileHealthIssueStore.RecordRemovedReason, now, CancellationToken.None);
        }
        if (fileIds.Count > 0)
        {
            await LibraryRecordRemover.DeleteFilesAsync(db, fileIds, ct);
            await FileHealthIssueStore.ResolveForFilesAsync(db, fileIds, null, FileHealthIssueStore.RecordRemovedReason, now, CancellationToken.None);
            foreach (var (kind, ids) in refresh.Where(entry => entry.Value.Count > 0))
                await LibraryRecordRemover.RefreshSummariesAsync(db, kind, ids, ct);
        }
        logger.LogInformation("Folder confirmed as removed: removed {Removed} records and {Files} files of surviving records; {Failed} records failed", removed, fileIds.Count, failed);
        if (failed > 0) outcomes.Failed(issue.Id, $"{failed:N0} records could not be removed; see the server log, then try again.");
        else outcomes.Succeeded(issue.Id);
    }

    /// <summary>Derived counts are recomputed once per job, not per folder: the recompute walks the whole library.</summary>
    public async Task FinalizeAsync(HealthFixContext context, int succeeded, IJobProgress progress, CancellationToken ct)
    {
        if (succeeded > 0)
            await LibraryRecordRemover.RecomputeCountsAsync(context.Db, progress, ct);
    }

    private static LibraryRootAvailability Availability(HealthFixContext context)
        => LibraryRootAvailability.FromConfiguration(context.Services.GetService<CoveConfiguration>() ?? new CoveConfiguration());

    private static bool IsFolder(LibraryRootAvailability.Root folder, string path)
        => folder.IsSubfolder && folder.Path.Equals(LibraryRootAvailability.Normalize(path), FilesystemPaths.PathComparison);

    private static string? WhyNotConfirmable(LibraryRootAvailability roots, string? path)
        => roots.UnreachableFolderFor(path, isFolder: true) switch
        {
            null => "The folder can be read again or is no longer in a library folder; nothing was removed. Check again.",
            var offline when IsFolder(offline, path!) => null,
            var offline => $"The library folder {offline.Path} is missing, empty or cannot be read, so whether the folder is gone is unknown; nothing was removed.",
        };
}
