using System.Security.Cryptography;
using System.Text;
using Cove.Core.Common;
using Cove.Core.Interfaces;

namespace Cove.Api.Services;

/// <summary>
/// Which configured library folders can be reached right now. A record is judged against the most specific
/// library folder that contains it. When that folder is unreachable (an unplugged drive, an unmounted share),
/// the record's files are unknown rather than missing, so nothing may be deleted or reported missing for them.
/// </summary>
/// <remarks>
/// A folder counts as unreachable when it does not exist, cannot be listed, or is empty. An empty folder is
/// what an unmounted mount point or an unbound container volume looks like, and a library folder that really
/// is empty has no records to lose. Each folder is probed once per instance.
/// <para>
/// A library folder can also hold one mount point per drive. Unplugging one leaves the library folder readable, so
/// the first-level subfolder that holds a record is judged the same way: while it is missing, empty or unreadable, its
/// records are unknown. That is also what a subfolder deleted on purpose looks like, which only the user can tell.
/// </para>
/// </remarks>
internal sealed class LibraryRootAvailability
{
    /// <summary>A configured library folder or, with <paramref name="IsSubfolder"/>, a first-level subfolder of one.</summary>
    public sealed record Root(string Path, bool MayBeOffline, bool IsSubfolder = false);

    private readonly IReadOnlyList<Root> roots;
    private readonly Func<string, bool> probe;
    private readonly Dictionary<string, bool> reachable = new(FilesystemPaths.PathComparer);
    private readonly Dictionary<string, Root> subfolders = new(FilesystemPaths.PathComparer);

    public LibraryRootAvailability(IEnumerable<Root> roots, Func<string, bool>? probe = null)
    {
        this.roots = roots
            .Select(root => root with { Path = CanonicalRoot(root.Path) })
            .Where(root => root.Path.Length > 0)
            .DistinctBy(root => root.Path, FilesystemPaths.PathComparer)
            // Longest first so the first containing root is the most specific one.
            .OrderByDescending(root => root.Path.Length)
            .ToList();
        this.probe = probe ?? ProbeDirectory;
    }

    public static LibraryRootAvailability FromConfiguration(CoveConfiguration config, Func<string, bool>? probe = null)
        => new(config.CovePaths.Select(path => new Root(path.Path, path.MayBeOffline)), probe);

    /// <summary>Every configured root, most specific first.</summary>
    public IReadOnlyList<Root> Roots => roots;

    /// <summary>The most specific configured root containing <paramref name="path"/>, comparing whole path components.</summary>
    public Root? RootFor(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var candidate = Normalize(path);
        return roots.FirstOrDefault(root => IsUnderNormalized(candidate, root.Path));
    }

    /// <summary>Whether <paramref name="path"/> is <paramref name="rootPath"/> or inside it, by whole path components and the platform's case rules.</summary>
    public static bool IsUnder(string path, string rootPath) => IsUnderNormalized(Normalize(path), Normalize(rootPath));

    private static bool IsUnderNormalized(string candidate, string rootPath)
        => candidate.Equals(rootPath, FilesystemPaths.PathComparison)
            || (candidate.StartsWith(rootPath, FilesystemPaths.PathComparison)
                && (rootPath.EndsWith('/') || (candidate.Length > rootPath.Length && candidate[rootPath.Length] == '/')));

    /// <summary>
    /// A configured root in the form the scanner stores paths under it (absolute, with "." and ".." resolved), so a
    /// root typed as "/mnt/./usb" or relative still matches the records scanned from it.
    /// </summary>
    private static string CanonicalRoot(string path)
    {
        if (string.IsNullOrWhiteSpace(path)) return string.Empty;
        var canonical = ScanPath.TryCanonicalizeStoredFolderPath(path.Trim());
        // A bare filesystem root canonicalizes to "" (or "C:"); keep its separator.
        if (canonical is null) return Normalize(path.Trim());
        if (canonical.Length == 0) return "/";
        if (canonical.Length == 2 && canonical[1] == ':') return canonical + "/";
        return Normalize(canonical);
    }

    public bool IsReachable(Root root)
    {
        if (!reachable.TryGetValue(root.Path, out var result))
            reachable[root.Path] = result = SafeProbe(root.Path);
        return result;
    }

    /// <summary>
    /// The unreachable folder that holds <paramref name="path"/>: its library folder, or else the first-level subfolder
    /// of that library folder. Null when both can be reached or the path is under no library folder. A path directly in a
    /// library folder names a file unless <paramref name="isFolder"/> says that it is the subfolder itself.
    /// </summary>
    public Root? UnreachableFolderFor(string? path, bool isFolder = false)
    {
        if (RootFor(path) is not { } root) return null;
        if (!IsReachable(root)) return root;
        return SubfolderFor(root, Normalize(path!), isFolder) is { } subfolder && !IsReachable(subfolder) ? subfolder : null;
    }

    /// <summary>
    /// Folders this instance could reach that <paramref name="recheck"/> cannot. Files under a folder that was
    /// disconnected after it was probed look missing, so nothing may be deleted on the strength of an inspection that lost one.
    /// </summary>
    public IReadOnlyList<Root> FoldersLostBy(LibraryRootAvailability recheck)
        => roots.Concat(subfolders.Values).Where(folder => IsReachable(folder) && !recheck.IsReachable(folder)).ToList();

    /// <summary>The first-level subfolders judged so far that could not be reached.</summary>
    public IReadOnlyList<Root> UnreachableSubfolders() => subfolders.Values.Where(folder => !IsReachable(folder)).ToList();

    private Root? SubfolderFor(Root root, string candidate, bool isFolder)
    {
        var start = root.Path.EndsWith('/') ? root.Path.Length : root.Path.Length + 1;
        if (candidate.Length <= start) return null;
        var end = candidate.IndexOf('/', start);
        if (end < 0 && !isFolder) return null;
        var path = end < 0 ? candidate : candidate[..end];
        // Entries of an archive are stored as if the archive were a folder; a missing archive is a missing file.
        if (LibraryFileInspector.ArchiveExtensions.Any(extension => path.EndsWith(extension, StringComparison.OrdinalIgnoreCase))) return null;
        if (!subfolders.TryGetValue(path, out var subfolder))
            subfolders[path] = subfolder = new Root(path, root.MayBeOffline, IsSubfolder: true);
        return subfolder;
    }

    /// <summary>Configured roots that cannot be reached now, most specific first.</summary>
    public IReadOnlyList<Root> UnreachableRoots() => roots.Where(root => !IsReachable(root)).ToList();

    /// <summary>
    /// A stable key for a path that has no library row, such as a root or a file the scan refused, so its issue keeps
    /// its identity across runs: 64 hex characters of the SHA-256 of the normalized path, case-folded where paths are.
    /// </summary>
    public static string SubjectKey(string path)
    {
        var normalized = Normalize(path);
        if (FilesystemPaths.PathComparison == StringComparison.OrdinalIgnoreCase) normalized = normalized.ToUpperInvariant();
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(normalized)));
    }

    /// <summary>
    /// Forward slashes without a trailing separator, except for a bare filesystem root such as "/" or "C:/". Spaces stay:
    /// a folder name may end in one.
    /// </summary>
    internal static string Normalize(string path)
    {
        var normalized = path.Replace('\\', '/');
        while (normalized.Length > 1 && normalized.EndsWith('/') && !(normalized.Length == 3 && normalized[1] == ':'))
            normalized = normalized[..^1];
        return normalized;
    }

    private bool SafeProbe(string path)
    {
        try
        {
            return probe(path);
        }
        catch (Exception)
        {
            return false;
        }
    }

    private static bool ProbeDirectory(string path)
    {
        var native = FilesystemPaths.ToNativePath(path);
        return Directory.Exists(native) && Directory.EnumerateFileSystemEntries(native).Any();
    }
}
