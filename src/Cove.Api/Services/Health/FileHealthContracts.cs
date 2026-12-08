using Cove.Core.Entities;

namespace Cove.Api.Services.Health;

public sealed record FileHealthRunRequest(
    IReadOnlyList<string>? CheckIds = null,
    IReadOnlyList<string>? IncludePaths = null,
    IReadOnlyDictionary<string, string>? Options = null);

public sealed record FileHealthRunStarted(Guid RunId, string JobId);

public sealed record FileHealthCheckInfo(
    string Id,
    string DisplayName,
    string Description,
    IReadOnlyList<string> EntityKinds,
    IReadOnlyList<string> SupportedFixes);

public sealed record FileHealthFixInfo(
    string Id,
    string DisplayName,
    string Description,
    bool Destructive,
    bool RunsInBackground,
    string RequiredPermission,
    bool RequiresInput);

public sealed record FileHealthCatalog(IReadOnlyList<FileHealthCheckInfo> Checks, IReadOnlyList<FileHealthFixInfo> Fixes);

public sealed record FileHealthRunCheckInfo(
    string CheckId,
    FileHealthRunStatus Status,
    string? Error,
    int Scanned,
    int NewCount,
    int StillPresentCount,
    int ResolvedCount,
    DateTime? StartedAt,
    DateTime? CompletedAt);

public sealed record FileHealthRunInfo(
    Guid Id,
    string? JobId,
    FileHealthRunStatus Status,
    string? Error,
    IReadOnlyList<string> CheckIds,
    IReadOnlyList<string> IncludePaths,
    IReadOnlyDictionary<string, string> Options,
    DateTime CreatedAt,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    IReadOnlyList<FileHealthRunCheckInfo> Checks);

public sealed record FileHealthLastFix(string FixId, FileHealthFixStatus Status, string? Error, DateTime? At, string? JobId);

public sealed record FileHealthIssueView(
    long Id,
    string CheckId,
    string EntityKind,
    int EntityId,
    int? FileId,
    string? EntityTitle,
    string Code,
    string? Path,
    string? Detail,
    string? Data,
    IReadOnlyList<string> ApplicableFixes,
    FileHealthIssueStatus Status,
    string? ResolvedReason,
    DateTime FirstSeenAt,
    DateTime LastSeenAt,
    DateTime? ResolvedAt,
    DateTime? IgnoredAt,
    FileHealthLastFix? LastFix,
    /// <summary>The check was turned back on after this issue was last seen, so it may no longer apply until the check runs again.</summary>
    bool Stale = false);

public sealed record FileHealthStatusCounts(int Open, int Ignored, int Resolved, int FixFailed);

public sealed record FileHealthIssuePage(
    IReadOnlyList<FileHealthIssueView> Items,
    int TotalCount,
    int Page,
    int PerPage,
    FileHealthStatusCounts Counts);

/// <param name="LastCheckedAt">
/// When the check last finished a run over the whole library since it was last turned on, or null when it has not, so
/// that zero open issues can be told apart from a check that never looked. Runs limited to some folders, and runs whose
/// options only re-check known issues (Unreadable media without a full probe), do not count,
/// and neither do issues that scans and generation jobs record outside a run.
/// </param>
/// <param name="Coverage">
/// How much of the library the check had looked at when a run last counted it, for a check that keeps track; null otherwise,
/// and null until a run has counted it.
/// </param>
public sealed record FileHealthCheckSummary(string CheckId, int Open, int Ignored, int FixFailed, IReadOnlyDictionary<string, int> OpenByCode, bool Enabled = true, bool ShowOnVideos = true, DateTime? LastCheckedAt = null, FileHealthCheckCoverage? Coverage = null);

/// <summary>
/// Of <paramref name="Total"/> files a check covers, <paramref name="Checked"/> were checked since they last changed, as
/// counted at <paramref name="CountedAt"/>. Files the library gains or changes after that are not in these numbers.
/// <paramref name="Kinds"/> splits the numbers by kind of file, for a check that covers several.
/// </summary>
public sealed record FileHealthCheckCoverage(int Checked, int Total, DateTime? CountedAt = null, IReadOnlyList<FileHealthCoverageCount>? Kinds = null);


public sealed record FileHealthSummary(int Open, int Ignored, int FixFailed, IReadOnlyList<FileHealthCheckSummary> Checks, FileHealthRunInfo? LastRun, FileHealthRunInfo? ActiveRun);

public sealed record FileHealthIssueFilter(
    string? CheckId = null,
    FileHealthIssueStatus? Status = null,
    string? Code = null,
    string? EntityKind = null,
    int? EntityId = null,
    string? Query = null,
    bool? Fixable = null,
    string? FixId = null,
    bool? FixFailed = null,
    /// <summary>Also list issues of checks turned off in the settings. Naming a check in <see cref="CheckId"/> includes it either way.</summary>
    bool IncludeDisabledChecks = false);

public sealed record FileHealthRelinkRequest(string NewPath);

/// <summary>Either explicit issue ids, or every issue matching <see cref="Filter"/> when <see cref="All"/> is true.</summary>
public sealed record FileHealthFixRequest(
    IReadOnlyList<long>? IssueIds = null,
    bool All = false,
    FileHealthIssueFilter? Filter = null,
    string? Input = null);

public sealed record FileHealthSkippedIssue(long IssueId, string Reason);

public sealed record FileHealthFixResult(int Queued, int Applied, IReadOnlyList<FileHealthSkippedIssue> Skipped, string? JobId);

public sealed record FileHealthCheckSettingsView(string CheckId, bool Enabled, bool ShowOnVideos, DateTime? EnabledAt);

/// <summary>The File Health settings of every registered check.</summary>
public sealed record FileHealthSettingsView(IReadOnlyList<FileHealthCheckSettingsView> Checks);

/// <summary>One check's settings; a flag left out (null) keeps its current value.</summary>
public sealed record FileHealthCheckSettingsUpdate(string CheckId, bool? Enabled = null, bool? ShowOnVideos = null);

/// <summary>A partial update: checks left out keep their settings.</summary>
public sealed record FileHealthSettingsUpdate(IReadOnlyList<FileHealthCheckSettingsUpdate>? Checks = null);

/// <summary>
/// The part of a check's coverage that is one kind of file, such as <c>video</c> or <c>image</c>, with the pace the check's
/// runs measured for it: <paramref name="ProbePace"/> for files a run checks and <paramref name="SkipPace"/> for files it skips
/// as unchanged. Either is null until a run has measured it.
/// </summary>
public sealed record FileHealthCoverageCount(string Kind, int Checked, int Total, FileHealthPace? ProbePace = null, FileHealthPace? SkipPace = null);

/// <summary>
/// What each file adds to a run, with the files a run handles at once sharing the time, so a number of files times
/// <paramref name="SecondsPerFile"/> estimates how long a run over them takes. <paramref name="Files"/> is how many files it
/// was measured over, which weighs it against later measurements.
/// </summary>
public sealed record FileHealthPace(double SecondsPerFile, int Files)
{
    /// <summary>
    /// The most files a stored pace counts as when a new one is blended in. A measurement over a few new files barely moves
    /// a pace measured over thousands, while a later sweep over many files soon outweighs it, so the pace follows changes in
    /// the storage or the number of parallel tasks.
    /// </summary>
    public const int MaximumWeight = 10_000;

    /// <summary>Blends this measurement into a stored pace, weighting each by its number of files.</summary>
    public FileHealthPace BlendInto(FileHealthPace? stored)
    {
        if (stored is null || stored.Files <= 0) return this;
        var weight = Math.Min(stored.Files, MaximumWeight);
        return new FileHealthPace((stored.SecondsPerFile * weight + SecondsPerFile * Files) / (weight + Files), Math.Min(weight + Files, MaximumWeight));
    }
}
