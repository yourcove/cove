namespace Cove.Core.Entities;

/// <summary>
/// A file the scan refused to import, with the size and modified time it had then. A later scan leaves the file alone
/// while both still match instead of validating it again, and tries it again as soon as either changes or a later version
/// of Cove accepts its container. The row goes when the file validates or is gone from a directory a scan lists in full.
/// </summary>
public sealed class ScanRejectedFile
{
    /// <summary>Stored (forward-slash) path, the same form as <see cref="BaseFileEntity.Path"/>.</summary>
    public string Path { get; set; } = string.Empty;
    /// <summary>
    /// The <see cref="Size"/> of an entry that carries no verdict: the scan could not finish validating the file, so the
    /// entry only makes the next scan try it again. No file has this size, so such an entry never matches.
    /// </summary>
    public const long RetrySize = -1;
    public long Size { get; set; }
    /// <summary>UTC, at the filesystem's precision down to microseconds. Unlike <see cref="BaseFileEntity.ModTime"/> it is not rounded to whole seconds, so a rewrite within the same second is noticed.</summary>
    public DateTime ModTime { get; set; }
    public string? Reason { get; set; }
    public DateTime RejectedAt { get; set; } = DateTime.UtcNow;
}
