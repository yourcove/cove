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
    FileHealthLastFix? LastFix);

public sealed record FileHealthStatusCounts(int Open, int Ignored, int Resolved, int FixFailed);

public sealed record FileHealthIssuePage(
    IReadOnlyList<FileHealthIssueView> Items,
    int TotalCount,
    int Page,
    int PerPage,
    FileHealthStatusCounts Counts);

public sealed record FileHealthCheckSummary(string CheckId, int Open, int Ignored, int FixFailed, IReadOnlyDictionary<string, int> OpenByCode);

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
    bool? FixFailed = null);

public sealed record FileHealthRelinkRequest(string NewPath);

/// <summary>Either explicit issue ids, or every issue matching <see cref="Filter"/> when <see cref="All"/> is true.</summary>
public sealed record FileHealthFixRequest(
    IReadOnlyList<long>? IssueIds = null,
    bool All = false,
    FileHealthIssueFilter? Filter = null,
    string? Input = null);

public sealed record FileHealthSkippedIssue(long IssueId, string Reason);

public sealed record FileHealthFixResult(int Queued, int Applied, IReadOnlyList<FileHealthSkippedIssue> Skipped, string? JobId);
