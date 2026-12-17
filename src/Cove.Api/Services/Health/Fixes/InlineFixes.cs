using System.Text.Json;
using Cove.Api.Services.Health.Checks;
using Cove.Core.Auth;
using Cove.Core.Common;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Api.Services.Health.Fixes;

/// <summary>Acknowledges an issue without changing the library.</summary>
internal sealed class IgnoreFix : IHealthFix
{
    public HealthFixDescriptor Descriptor { get; } = new(
        HealthFixIds.Ignore,
        "Ignore",
        "Keep the record and hide the issue. Runs never reopen an ignored issue; restore it to review it again.",
        Destructive: false,
        RunsInBackground: false,
        RequiredPermission: Permissions.LibraryClean,
        RequiresInput: false);

    public async Task ExecuteAsync(HealthFixContext context, IReadOnlyList<FileHealthIssue> issues, IHealthFixOutcomeSink outcomes, IJobProgress progress, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        foreach (var issue in issues)
        {
            issue.Status = FileHealthIssueStatus.Ignored;
            issue.IgnoredAt = now;
        }
        await context.Db.SaveChangesAsync(ct);
        // Ignoring is not a resolution and not a failure, so no outcome is recorded; the service counts the issues as applied.
        _ = outcomes;
    }
}

internal static class JsonOptions
{
    public static readonly JsonSerializerOptions Web = new(JsonSerializerDefaults.Web);
}

/// <summary>Points a missing file row at a path the user chose, after verifying it is the same bytes.</summary>
internal sealed class RelinkFileFix : IHealthFix
{
    public HealthFixDescriptor Descriptor { get; } = new(
        HealthFixIds.RelinkManually,
        "Relink to a new path",
        "Point the record at a file you locate yourself. The file must have the same size and, when known, the same fingerprint.",
        Destructive: false,
        RunsInBackground: false,
        RequiredPermission: Permissions.LibraryClean,
        RequiresInput: true);

    public async Task ExecuteAsync(HealthFixContext context, IReadOnlyList<FileHealthIssue> issues, IHealthFixOutcomeSink outcomes, IJobProgress progress, CancellationToken ct)
    {
        if (issues.Count != 1)
        {
            foreach (var issue in issues) outcomes.Skipped(issue.Id, "Relink one issue at a time.");
            return;
        }
        var target = issues[0];
        var input = string.IsNullOrWhiteSpace(context.InputJson) ? null : JsonSerializer.Deserialize<FileHealthRelinkRequest>(context.InputJson, JsonOptions.Web);
        if (input is null || string.IsNullOrWhiteSpace(input.NewPath))
        {
            outcomes.Failed(target.Id, "A new path is required.");
            return;
        }
        // Resolve relative segments first so "../" cannot escape the containment check below.
        var nativePath = Path.GetFullPath(FilesystemPaths.ToNativePath(input.NewPath.Trim()));
        // Relinking may only point inside the configured library; otherwise the fix would double as a
        // filesystem probe and could expose arbitrary files through the media endpoints.
        var roots = GeneratePathFilter.Normalize(context.Services.GetRequiredService<CoveConfiguration>().CovePaths.Select(root => root.Path));
        if (roots.Count == 0 || !GeneratePathFilter.Contains(nativePath, roots))
        {
            outcomes.Failed(target.Id, "The new path must be inside a configured library folder.");
            return;
        }
        var info = new FileInfo(nativePath);
        if (!info.Exists)
        {
            outcomes.Failed(target.Id, "The new path does not exist.");
            return;
        }

        var db = context.Db;
        var fileId = target.FileId;
        if (fileId == 0)
        {
            // An orphan with exactly one file relinks that file.
            var entityFiles = await EntityFileIdsAsync(db, target.EntityKind, target.EntityId, ct);
            if (entityFiles.Count != 1)
            {
                outcomes.Failed(target.Id, "Only entities with a single file can be relinked.");
                return;
            }
            fileId = entityFiles[0];
        }
        var file = await db.Set<BaseFileEntity>().Include(item => item.Fingerprints).FirstOrDefaultAsync(item => item.Id == fileId, ct);
        if (file is null)
        {
            outcomes.Failed(target.Id, "The file record no longer exists.");
            return;
        }
        if (file.ZipFileId is not null)
        {
            outcomes.Failed(target.Id, "Entries inside archives cannot be relinked; relink the archive's own record instead.");
            return;
        }
        if (await LibraryFileInspector.FileExistsAsync(db, fileId, ct))
        {
            outcomes.Skipped(target.Id, "The original file exists again; nothing to relink.");
            return;
        }
        if (file.Size != info.Length)
        {
            outcomes.Failed(target.Id, $"Size mismatch: the record expects {file.Size:N0} bytes but the file has {info.Length:N0}.");
            return;
        }
        var storedOshash = file.Fingerprints.FirstOrDefault(fingerprint => fingerprint.Type == "oshash" && !string.IsNullOrWhiteSpace(fingerprint.Value))?.Value;
        string? note = null;
        if (storedOshash is not null)
        {
            var oshash = await ScanFileIdentityService.ComputeOshashAsync(nativePath, ct);
            if (!string.Equals(oshash, storedOshash, StringComparison.OrdinalIgnoreCase))
            {
                outcomes.Failed(target.Id, "Fingerprint mismatch: the file at the new path has different content.");
                return;
            }
        }
        else
        {
            note = "Relinked by size only; no fingerprint was recorded for the original file.";
        }

        var folderResolver = new ScanFolderResolver(context.Services.GetService<ILogger<ScanFolderResolver>>() ?? NullLogger<ScanFolderResolver>.Instance);
        var folder = await folderResolver.EnsureAsync(db, Path.GetDirectoryName(nativePath) ?? nativePath, ct);
        // Another record already owns the new path, typically because the moved file was scanned again as a new record.
        // Relinking would collide with it, so the user decides which record to keep.
        if (await db.Set<BaseFileEntity>().AsNoTracking().AnyAsync(other => other.Id != file.Id && other.ParentFolderId == folder.Id && other.Basename == info.Name, ct))
        {
            outcomes.Failed(target.Id, "Another library record already uses the new path. Remove one of the two records, or merge them, instead of relinking.");
            return;
        }
        file.ParentFolderId = folder.Id;
        file.ParentFolder = folder;
        file.Basename = info.Name;
        file.ModTime = ScanPath.NormalizeFileModTime(info.LastWriteTimeUtc);
        file.UpdatedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        // Sibling issues about the same missing bytes are moot now.
        var now = DateTime.UtcNow;
        await FileHealthIssueStore.ResolveForFilesAsync(db, [fileId], [HealthCheckIds.MissingFiles], FileHealthIssueStore.RelinkedReason, now, ct);
        if (target.EntityKind != HealthEntityKinds.File)
            await FileHealthIssueStore.ResolveAsync(db, db.FileHealthIssues.Where(issue => issue.Id != target.Id
                && issue.CheckId == HealthCheckIds.MissingFiles && issue.Code == MissingFilesHealthCheck.OrphanCode
                && issue.EntityKind == target.EntityKind && issue.EntityId == target.EntityId
                && issue.Status != FileHealthIssueStatus.Resolved), FileHealthIssueStore.RelinkedReason, now, ct);
        outcomes.Succeeded(target.Id, note);
    }

    internal static async Task<List<int>> EntityFileIdsAsync(Data.CoveContext db, string kind, int entityId, CancellationToken ct) => kind switch
    {
        HealthEntityKinds.Video => await db.VideoFiles.AsNoTracking().Where(file => file.VideoId == entityId).Select(file => file.Id).ToListAsync(ct),
        HealthEntityKinds.Image => await db.ImageFiles.AsNoTracking().Where(file => file.ImageId == entityId).Select(file => file.Id).ToListAsync(ct),
        HealthEntityKinds.Audio => await db.AudioFiles.AsNoTracking().Where(file => file.AudioId == entityId).Select(file => file.Id).ToListAsync(ct),
        HealthEntityKinds.Text => await db.TextFiles.AsNoTracking().Where(file => file.TextDocumentId == entityId).Select(file => file.Id).ToListAsync(ct),
        HealthEntityKinds.Gallery => await db.GalleryFiles.AsNoTracking().Where(file => file.GalleryId == entityId).Select(file => file.Id).ToListAsync(ct),
        _ => [],
    };
}
