namespace Cove.Core.Entities;

public enum FileHealthRunStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Cancelled,
    Interrupted,
}

public enum FileHealthIssueStatus
{
    Open,
    Ignored,
    Resolved,
}

/// <summary>Outcome of the most recent fix applied to an issue.</summary>
public enum FileHealthFixStatus
{
    Queued,
    Processing,
    Succeeded,
    Failed,
}

/// <summary>One manual execution of a set of file health checks.</summary>
public sealed class FileHealthRun
{
    public Guid Id { get; set; } = Guid.NewGuid();
    public string? OwnerKey { get; set; }
    public string? JobId { get; set; }
    /// <summary>Check identifiers executed by this run, in execution order.</summary>
    public string[] CheckIds { get; set; } = [];
    /// <summary>Library folders a candidate's file must be at or below. Empty means the whole library.</summary>
    public string[] IncludePaths { get; set; } = [];
    /// <summary>Check options as JSON, for example the unreadable-media probe mode.</summary>
    public string? OptionsJson { get; set; }
    public FileHealthRunStatus Status { get; set; } = FileHealthRunStatus.Pending;
    public string? Error { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public DateTime ExpiresAt { get; set; } = DateTime.UtcNow.AddDays(30);
    public ICollection<FileHealthRunCheck> Checks { get; set; } = [];
}

/// <summary>Per-check status and counters for one run.</summary>
public sealed class FileHealthRunCheck
{
    public int Id { get; set; }
    public Guid RunId { get; set; }
    public string CheckId { get; set; } = string.Empty;
    public FileHealthRunStatus Status { get; set; } = FileHealthRunStatus.Pending;
    public string? Error { get; set; }
    public int Scanned { get; set; }
    public int NewCount { get; set; }
    public int StillPresentCount { get; set; }
    public int ResolvedCount { get; set; }
    public DateTime? StartedAt { get; set; }
    public DateTime? CompletedAt { get; set; }
    public FileHealthRun? Run { get; set; }
}

/// <summary>
/// A long-lived problem detected for a library entity or file row. Issues carry no foreign key to
/// the entity they describe because a fix may delete that row; the issue then records why it closed.
/// </summary>
public sealed class FileHealthIssue
{
    public long Id { get; set; }
    public string CheckId { get; set; } = string.Empty;
    /// <summary>video, image, audio, text, gallery, file for rows without a parent entity, or a non-row subject such as unimported or library-path.</summary>
    public string EntityKind { get; set; } = string.Empty;
    public int EntityId { get; set; }
    /// <summary>The file row the issue is about, or 0 when it concerns the entity as a whole.</summary>
    public int FileId { get; set; }
    /// <summary>
    /// Identity of a subject that is not a library row, such as a file the scan refused to import or a configured
    /// library folder: a hash of its normalized path, with <see cref="Path"/> holding the path itself. Null for issues
    /// about an entity or file row, which are identified by <see cref="EntityId"/> and <see cref="FileId"/>.
    /// </summary>
    public string? SubjectKey { get; set; }
    /// <summary>Check-specific sub-type such as missing-file, orphan or container-truncated.</summary>
    public string Code { get; set; } = string.Empty;
    /// <summary>Path at detection time; survives deletion of the file row.</summary>
    public string? Path { get; set; }
    public string? Detail { get; set; }
    public string? DataJson { get; set; }
    /// <summary>Fix identifiers that apply to this specific finding, computed at detection time.</summary>
    public string[] ApplicableFixes { get; set; } = [];
    public FileHealthIssueStatus Status { get; set; } = FileHealthIssueStatus.Open;
    /// <summary>Why the issue closed: fixed:&lt;fixId&gt;, auto:not-found, auto:validated, auto:relinked, auto:record-removed or user.</summary>
    public string? ResolvedReason { get; set; }
    public DateTime FirstSeenAt { get; set; } = DateTime.UtcNow;
    public Guid? FirstSeenRunId { get; set; }
    public DateTime LastSeenAt { get; set; } = DateTime.UtcNow;
    public Guid? LastSeenRunId { get; set; }
    public DateTime? ResolvedAt { get; set; }
    public DateTime? IgnoredAt { get; set; }
    public string? LastFixId { get; set; }
    public FileHealthFixStatus? LastFixStatus { get; set; }
    public string? LastFixError { get; set; }
    public DateTime? LastFixAt { get; set; }
    /// <summary>Durable claim held by the fix worker processing this issue.</summary>
    public string? FixJobId { get; set; }
}

/// <summary>
/// The last verdict the Unreadable media check got for a library file, with the size and modified time the file had then.
/// A full probe skips a file that read fine and has not changed since, so a sweep that stopped continues where it left
/// off and a repeated sweep only probes what changed. The row goes with its file.
/// </summary>
public sealed class FileHealthProbe
{
    public int FileId { get; set; }
    public long Size { get; set; }
    /// <summary>Normalized like <see cref="BaseFileEntity.ModTime"/>: UTC, whole seconds.</summary>
    public DateTime ModTime { get; set; }
    public bool Readable { get; set; }
    public DateTime ProbedAt { get; set; } = DateTime.UtcNow;
}

/// <summary>
/// What a file health check last counted of its progress through the library, such as how many media files Unreadable
/// media has probed since they last changed. Counting that takes a pass over every media file, so it happens after a run
/// and the summary reads the result here.
/// </summary>
public sealed class FileHealthCheckState
{
    public string CheckId { get; set; } = string.Empty;
    /// <summary>The check's own JSON; the API reads it as its coverage record.</summary>
    public string? CoverageJson { get; set; }
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
