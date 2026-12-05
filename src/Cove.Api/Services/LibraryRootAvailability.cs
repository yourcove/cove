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
/// </remarks>
internal sealed class LibraryRootAvailability
{
    public sealed record Root(string Path, bool MayBeOffline);

    private readonly IReadOnlyList<Root> roots;
    private readonly Func<string, bool> probe;
    private readonly Dictionary<string, bool> reachable = new(FilesystemPaths.PathComparer);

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
        if (canonical is null) return Normalize(path);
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

    /// <summary>The unreachable root that holds <paramref name="path"/>, or null when the path is under a reachable root or none.</summary>
    public Root? UnreachableRootFor(string? path)
        => RootFor(path) is { } root && !IsReachable(root) ? root : null;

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

    /// <summary>Forward slashes without a trailing separator, except for a bare filesystem root such as "/" or "C:/".</summary>
    internal static string Normalize(string path)
    {
        var normalized = path.Trim().Replace('\\', '/');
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
