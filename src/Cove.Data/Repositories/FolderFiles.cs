using System.Linq.Expressions;
using Cove.Core.Common;
using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace Cove.Data.Repositories;

/// <summary>The files in any of several folders or below them, for filters on a file's folder.</summary>
/// <remarks>
/// The folders are resolved to ids first. PostgreSQL has no statistics for a condition on a computed path, so it
/// expected a few thousand files under a drive that held millions, and fetched their videos one at a time. It can
/// estimate a list of folder ids, for one folder as well as for whole drives, because files.ParentFolderId has
/// statistics. A file's Path is always its folder's Path and its name, so both find the same files. The name of an
/// image in a zip archive can hold folders of its own, "chapter/01.jpg" in the folder "comic.zip#virtual".
/// </remarks>
internal sealed class FolderFiles
{
    // Matching folders are sent as ids up to this many. Above it the filter covers so much of the library that
    // PostgreSQL also plans a subquery on the folders well, and the list itself becomes slow to send and plan.
    internal const int SubqueryThreshold = 100_000;

    private const string ZipFolderSuffix = "#virtual";

    private readonly IQueryable<int>? _folderSubquery;
    private readonly int[] _folderIds;
    private readonly int[] _fileIds;

    private FolderFiles(IQueryable<int>? folderSubquery, int[] folderIds, int[] fileIds)
        => (_folderSubquery, _folderIds, _fileIds) = (folderSubquery, folderIds, fileIds);

    /// <param name="folders">Normalized with forward slashes and no trailing slash, except on a root.</param>
    public static async Task<FolderFiles> FindAsync(CoveContext db, IReadOnlyCollection<string> folders, CancellationToken ct, int subqueryThreshold = SubqueryThreshold)
    {
        var matchingFolders = db.Folders.Where(AnyOf(folders.Select(FolderIsOrIsUnder)));
        // Only counted against the cap, so the order is irrelevant; it keeps EF from warning about an unordered Take.
        var folderIds = await matchingFolders.Select(folder => folder.Id).OrderBy(id => id).Take(subqueryThreshold + 1).ToArrayAsync(ct);
        // The value can also be the full path of a file, which counts as being under itself.
        var fileIds = await FileIdsAtAsync(db, folders, ct);
        foreach (var folder in folders.Where(folder => folder.Contains($"{ZipFolderSuffix}/", StringComparison.OrdinalIgnoreCase)))
            fileIds = [.. fileIds.Union(await ZipFileIdsUnderAsync(db, folder, ct))];
        return new(folderIds.Length > subqueryThreshold ? matchingFolders.Select(folder => folder.Id) : null, folderIds, fileIds);
    }

    /// <summary>The files of <paramref name="files"/> that are in one of the folders or below it.</summary>
    public IQueryable<TFile> Among<TFile>(IQueryable<TFile> files) where TFile : BaseFileEntity
    {
        if (_folderSubquery != null)
            return files.Where(file => _folderSubquery.Contains(file.ParentFolderId) || _fileIds.Contains(file.Id));
        return _fileIds.Length > 0
            ? files.Where(file => _folderIds.Contains(file.ParentFolderId) || _fileIds.Contains(file.Id))
            : files.Where(file => _folderIds.Contains(file.ParentFolderId));
    }

    private static Expression<Func<T, bool>> AnyOf<T>(IEnumerable<Expression<Func<T, bool>>> conditions)
        => conditions.Aggregate((left, right) => Expression.Lambda<Func<T, bool>>(
            Expression.OrElse(left.Body, ReplacingExpressionVisitor.Replace(right.Parameters[0], left.Parameters[0], right.Body)),
            left.Parameters));

    private static Expression<Func<Folder, bool>> FolderIsOrIsUnder(string path)
    {
        // A drive root is stored with or without its slash.
        var exact = path.Length > 1 ? path.TrimEnd('/') : path;
        var prefix = path.EndsWith('/') ? path : $"{path}/";
        if (FilesystemPaths.PathComparison == StringComparison.OrdinalIgnoreCase)
        {
            exact = exact.ToLowerInvariant();
            prefix = prefix.ToLowerInvariant();
            return folder => folder.Path.Replace("\\", "/").ToLower() == exact
                || folder.Path.Replace("\\", "/").ToLower().StartsWith(prefix);
        }
        return folder => folder.Path.Replace("\\", "/") == exact
            || folder.Path.Replace("\\", "/").StartsWith(prefix);
    }

    /// <summary>
    /// Ids of the files whose full path is one of <paramref name="paths"/>. The parent folders are found first, so
    /// the files are read through the index on folder and name; comparing the computed path would read every file.
    /// </summary>
    private static async Task<int[]> FileIdsAtAsync(CoveContext db, IReadOnlyCollection<string> paths, CancellationToken ct)
    {
        var ignoreCase = FilesystemPaths.PathComparison == StringComparison.OrdinalIgnoreCase;
        string Fold(string value) => ignoreCase ? value.ToLowerInvariant() : value;
        var parents = new List<string>();
        var names = new List<string>();
        foreach (var path in paths.Where(path => !path.EndsWith('/')))
        {
            var slash = path.LastIndexOf('/');
            var parent = slash < 0 ? "" : Fold(path[..slash]);
            parents.Add(parent);
            // A drive root is stored with or without its slash.
            parents.Add($"{parent}/");
            names.Add(Fold(path[(slash + 1)..]));
        }

        var parentIds = await (ignoreCase
                ? db.Folders.Where(folder => parents.Contains(folder.Path.Replace("\\", "/").ToLower()))
                : db.Folders.Where(folder => parents.Contains(folder.Path.Replace("\\", "/"))))
            .Select(folder => folder.Id).ToArrayAsync(ct);
        if (parentIds.Length == 0)
            return [];

        var files = db.Set<BaseFileEntity>().Where(file => parentIds.Contains(file.ParentFolderId));
        files = ignoreCase
            ? files.Where(file => names.Contains(file.Basename.ToLower()))
            : files.Where(file => names.Contains(file.Basename));
        var candidates = await files.Select(file => new { file.Id, file.Path }).ToListAsync(ct);
        // With several paths, a name can also be found in the folder of another one.
        var wanted = paths.Select(Fold).ToHashSet(StringComparer.Ordinal);
        return [.. candidates.Where(file => wanted.Contains(Fold(file.Path.Replace('\\', '/')))).Select(file => file.Id)];
    }

    /// <summary>Ids of the files in a zip archive that are at <paramref name="path"/>, or below it as a folder in the archive.</summary>
    /// <remarks>Some archives made on Windows separate the folders in a name with backslashes.</remarks>
    private static async Task<int[]> ZipFileIdsUnderAsync(CoveContext db, string path, CancellationToken ct)
    {
        var end = path.LastIndexOf($"{ZipFolderSuffix}/", StringComparison.OrdinalIgnoreCase) + ZipFolderSuffix.Length;
        var archive = path[..end];
        var name = path[(end + 1)..];
        if (FilesystemPaths.PathComparison == StringComparison.OrdinalIgnoreCase)
        {
            archive = archive.ToLowerInvariant();
            name = name.ToLowerInvariant();
            return await db.Set<BaseFileEntity>()
                .Where(file => file.ParentFolder!.Path.Replace("\\", "/").ToLower() == archive
                    && (file.Basename.Replace("\\", "/").ToLower() == name || file.Basename.Replace("\\", "/").ToLower().StartsWith(name + "/")))
                .Select(file => file.Id).ToArrayAsync(ct);
        }
        return await db.Set<BaseFileEntity>()
            .Where(file => file.ParentFolder!.Path.Replace("\\", "/") == archive
                && (file.Basename.Replace("\\", "/") == name || file.Basename.Replace("\\", "/").StartsWith(name + "/")))
            .Select(file => file.Id).ToArrayAsync(ct);
    }
}
