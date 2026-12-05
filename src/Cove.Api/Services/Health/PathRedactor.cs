using Cove.Core.Common;

namespace Cove.Api.Services.Health;

/// <summary>
/// Replaces known paths in free text such as ffprobe messages, IO errors and fix outcomes, so text shown to someone
/// who may not see paths does not reveal them. Each path is replaced whole by a stand-in file name, its folder by
/// "[folder]" and its file name by the stand-in; configured library folders become "[library folder]". The stored,
/// native and forward-slash forms of every path are matched, without case.
/// </summary>
internal sealed class PathRedactor
{
    /// <summary>Leaves text as it is.</summary>
    public static PathRedactor None { get; } = new([], string.Empty);

    private readonly IReadOnlyList<(string Find, string Replace)> replacements;

    public PathRedactor(IEnumerable<string?> paths, string fileNameReplacement, IEnumerable<string?>? libraryFolders = null)
    {
        // Library folders go first, so a file's folder that is itself a library folder is named as one.
        var found = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string find, string replace) => found.TryAdd(find, replace);
        foreach (var folder in Known(libraryFolders ?? []))
            foreach (var form in Forms(folder.TrimEnd('/', '\\')))
                if (form.Length > 3) Add(form, "[library folder]");
        foreach (var path in Known(paths))
        {
            foreach (var form in Forms(path))
            {
                Add(form, fileNameReplacement);
                var folder = Path.GetDirectoryName(form);
                // A bare filesystem root ("/", "C:\") is not a name, and replacing it would mangle every separator.
                if (folder is { Length: > 3 }) Add(folder, "[folder]");
                var name = Path.GetFileName(form);
                if (name.Length > 0) Add(name, fileNameReplacement);
            }
        }
        // Longest first, so a whole path is replaced before the folder or name inside it.
        replacements = found.Select(pair => (pair.Key, pair.Value)).OrderByDescending(pair => pair.Key.Length).ToList();
    }

    public string? Text(string? value)
    {
        if (value is null) return null;
        foreach (var (find, replace) in replacements)
            value = value.Replace(find, replace, StringComparison.OrdinalIgnoreCase);
        return value;
    }

    private static IEnumerable<string> Known(IEnumerable<string?> paths)
        => paths.Where(path => !string.IsNullOrWhiteSpace(path)).Select(path => path!).Distinct(StringComparer.OrdinalIgnoreCase);

    private static IEnumerable<string> Forms(string path)
        => new[] { path, FilesystemPaths.ToNativePath(path), path.Replace('\\', '/') }.Distinct();
}
