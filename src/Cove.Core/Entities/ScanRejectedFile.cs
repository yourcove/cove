namespace Cove.Core.Entities;

/// <summary>
/// A file the scan refused to import, with the size and modified time it had then. A later scan leaves the file alone
/// while both still match instead of validating it again, and tries it again as soon as either changes. The row goes
/// when the file validates, disappears, or leaves the scan's scope.
/// </summary>
public sealed class ScanRejectedFile
{
    /// <summary>Stored (forward-slash) path, the same form as <see cref="BaseFileEntity.Path"/>.</summary>
    public string Path { get; set; } = string.Empty;
    public long Size { get; set; }
    /// <summary>Normalized like <see cref="BaseFileEntity.ModTime"/>: UTC, whole seconds.</summary>
    public DateTime ModTime { get; set; }
    public string? Reason { get; set; }
    public DateTime RejectedAt { get; set; } = DateTime.UtcNow;
}
