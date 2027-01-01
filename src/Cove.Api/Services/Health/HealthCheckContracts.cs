using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;

namespace Cove.Api.Services.Health;

/// <summary>Identifiers of the built-in checks. Extensions will later contribute their own.</summary>
internal static class HealthCheckIds
{
    public const string MissingFiles = "missing-files";
    public const string UnreadableMedia = "unreadable-media";
    public const string MissingAssets = "missing-assets";
}

/// <summary>Identifiers of the built-in fixes. Fix ids are global so several checks can share one.</summary>
internal static class HealthFixIds
{
    public const string RemoveRecord = "remove-record";
    public const string ConfirmFolderRemoved = "confirm-folder-removed";
    public const string RescanLibrary = "rescan-library";
    public const string RelinkManually = "relink-manually";
    public const string Ignore = "ignore";
    public const string Reprobe = "re-probe";
    public const string RegenerateAssets = "regenerate-assets";
}

internal static class HealthEntityKinds
{
    public const string Video = "video";
    public const string Image = "image";
    public const string Audio = "audio";
    public const string Text = "text";
    public const string Gallery = "gallery";
    /// <summary>A file row without a parent entity.</summary>
    public const string File = "file";
    /// <summary>A configured library folder or a first-level subfolder of one. Its subject key is <see cref="LibraryRootAvailability.SubjectKey"/> of the folder path.</summary>
    public const string LibraryPath = "library-path";
    /// <summary>A file under a library folder that the scan refused to import, so it has no row. Keyed like a library folder.</summary>
    public const string Unimported = "unimported";

    /// <summary>Kinds whose issues are about a path rather than a row: entity and file ids are 0 and the subject key identifies them.</summary>
    public static bool IsPathSubject(string kind) => kind is LibraryPath or Unimported;
}

internal static class FileHealthMigration
{
    /// <summary>The latest migration the file health tables need, so recovery never queries columns that do not exist yet.</summary>
    public const string Id = "20261113111757_AddFileHealthSubjectKey";
}

/// <summary>
/// One problem a check found. <paramref name="FileId"/> is 0 when the finding concerns the entity as a whole. A finding about a
/// path without a row (<see cref="HealthEntityKinds.IsPathSubject"/>) has entity and file id 0 and a <paramref name="SubjectKey"/>.
/// </summary>
internal sealed record HealthFinding(
    string EntityKind,
    int EntityId,
    int FileId,
    string Code,
    string? Path,
    string? Detail,
    string? DataJson,
    IReadOnlyList<string> ApplicableFixes,
    string? SubjectKey = null);

public sealed record HealthFixDescriptor(
    string Id,
    string DisplayName,
    string Description,
    bool Destructive,
    bool RunsInBackground,
    string RequiredPermission,
    bool RequiresInput);

public sealed record HealthCheckDescriptor(
    string Id,
    string DisplayName,
    string Description,
    IReadOnlyList<string> EntityKinds,
    IReadOnlyList<string> SupportedFixIds);

/// <summary>
/// Services available to a check while it executes. Checks resolve what they need from
/// <see cref="Services"/> so the interface itself stays free of host types and can later be
/// exposed to extensions.
/// </summary>
internal sealed class HealthCheckContext(
    IServiceProvider services,
    CoveContext db,
    IReadOnlyList<string> includePaths,
    Guid? runId,
    IReadOnlyDictionary<string, string> options)
{
    public IServiceProvider Services { get; } = services;
    public CoveContext Db { get; } = db;
    /// <summary>Normalized library folders the run is limited to; empty means the whole library.</summary>
    public IReadOnlyList<string> IncludePaths { get; } = includePaths;
    public Guid? RunId { get; } = runId;
    public IReadOnlyDictionary<string, string> Options { get; } = options;

    public string? Option(string key) => Options.TryGetValue(key, out var value) ? value : null;
    public bool InScope(string path) => IncludePaths.Count == 0 || GeneratePathFilter.Contains(path, IncludePaths);

    private LibraryRootAvailability? roots;
    /// <summary>Reachability of the configured library folders, probed once per context.</summary>
    public LibraryRootAvailability Roots => roots ??= LibraryRootAvailability.FromConfiguration(
        Services.GetService<CoveConfiguration>() ?? new CoveConfiguration());

    /// <summary>
    /// Folders whose existing issues a check could not verify this run, such as a library folder or subfolder that
    /// cannot be reached. A completed run leaves unseen issues under them open instead of closing them.
    /// </summary>
    public List<string> PreservedPaths { get; } = [];

    /// <summary>
    /// What each file the run probed added to it, by kind of file (<c>video</c>, <c>image</c>), with the files probed at once
    /// sharing the time. Set by checks that measure their pace.
    /// </summary>
    public Dictionary<string, FileHealthPace> ProbePace { get; } = new(StringComparer.Ordinal);
    /// <summary>
    /// The same for files the run skipped because they had not changed since they were last checked: skipping still reads
    /// each file's size and modified time, which on a large library or slow storage takes long too.
    /// </summary>
    public Dictionary<string, FileHealthPace> SkipPace { get; } = new(StringComparer.Ordinal);
}

internal interface IHealthCheck
{
    HealthCheckDescriptor Descriptor { get; }

    /// <summary>Streams every finding in scope. Findings not reported by a completed run close automatically.</summary>
    IAsyncEnumerable<HealthFinding> ExecuteAsync(HealthCheckContext context, IJobProgress progress, CancellationToken ct);

    /// <summary>
    /// Re-verifies one issue. Returns the refreshed finding while the problem persists, or null once
    /// it no longer applies (which resolves the issue).
    /// </summary>
    Task<HealthFinding?> ReprobeAsync(HealthCheckContext context, FileHealthIssue issue, CancellationToken ct);

    /// <summary>
    /// Issue codes a completed run may close because it would have re-reported them. Null means every
    /// code of the check; an empty set means the run's options narrowed it so nothing closes automatically.
    /// </summary>
    IReadOnlyCollection<string>? ClosableCodes(HealthCheckContext context) => null;

    /// <summary>
    /// Whether a completed run over the whole library with these options looked at the whole library, so that finding
    /// nothing means there is nothing to find. A mode that only re-checks known issues does not.
    /// </summary>
    bool CoversLibrary(IReadOnlyDictionary<string, string> options) => true;

    /// <summary>
    /// Whether a run with these options changes how much of the library the check has covered, so that the run should
    /// count it again with <see cref="CountCoverageAsync"/> when it ends.
    /// </summary>
    bool RecountsCoverage(IReadOnlyDictionary<string, string> options) => false;

    /// <summary>
    /// How many of the files the check covers it has checked since they last changed, for a check that keeps track. This
    /// can take a pass over the whole library, so runs call it when they end and the summary reads what they stored.
    /// </summary>
    Task<FileHealthCheckCoverage?> CountCoverageAsync(CoveContext db, CancellationToken ct) => Task.FromResult<FileHealthCheckCoverage?>(null);
}

internal sealed class HealthFixContext(
    IServiceProvider services,
    CoveContext db,
    CovePrincipal? principal,
    string? inputJson)
{
    public IServiceProvider Services { get; } = services;
    public CoveContext Db { get; } = db;
    public CovePrincipal? Principal { get; } = principal;
    /// <summary>Caller-provided JSON for fixes that require input, such as the new path for a relink.</summary>
    public string? InputJson { get; } = inputJson;
}

/// <summary>Collects per-issue outcomes of one fix execution.</summary>
internal interface IHealthFixOutcomeSink
{
    void Succeeded(long issueId, string? note = null);
    void Failed(long issueId, string error);
    void Skipped(long issueId, string reason);
}

internal interface IHealthFix
{
    HealthFixDescriptor Descriptor { get; }

    /// <summary>
    /// Runs once before the first batch, for work the whole job shares, such as a library scan. Throwing fails every
    /// issue of the job with the exception message, and no batch runs.
    /// </summary>
    Task PrepareAsync(HealthFixContext context, IJobProgress progress, CancellationToken ct) => Task.CompletedTask;

    /// <summary>Applies the fix to issues that all list this fix as applicable, reporting each outcome.</summary>
    Task ExecuteAsync(HealthFixContext context, IReadOnlyList<FileHealthIssue> issues, IHealthFixOutcomeSink outcomes, IJobProgress progress, CancellationToken ct);

    /// <summary>Runs once after a worker has processed every batch, for work that is expensive to repeat per batch.</summary>
    Task FinalizeAsync(HealthFixContext context, int succeeded, IJobProgress progress, CancellationToken ct) => Task.CompletedTask;
}

/// <summary>
/// Registry of checks and fixes. Both are discovered through dependency injection so a later
/// extension point only has to register additional implementations.
/// </summary>
public sealed class HealthCheckRegistry
{
    private readonly Dictionary<string, IHealthCheck> checks;
    private readonly Dictionary<string, IHealthFix> fixes;

    internal HealthCheckRegistry(IEnumerable<IHealthCheck> checks, IEnumerable<IHealthFix> fixes)
    {
        this.checks = checks.ToDictionary(check => check.Descriptor.Id, StringComparer.Ordinal);
        this.fixes = fixes.ToDictionary(fix => fix.Descriptor.Id, StringComparer.Ordinal);
        Checks = this.checks.Values.Select(check => check.Descriptor).ToArray();
        Fixes = this.fixes.Values.Select(fix => fix.Descriptor).ToArray();
    }

    public IReadOnlyList<HealthCheckDescriptor> Checks { get; }
    public IReadOnlyList<HealthFixDescriptor> Fixes { get; }
    public IEnumerable<string> CheckIds => checks.Keys;

    internal IHealthCheck? GetCheck(string id) => checks.GetValueOrDefault(id);
    internal IHealthFix? GetFix(string id) => fixes.GetValueOrDefault(id);
    public HealthFixDescriptor? DescribeFix(string id) => fixes.TryGetValue(id, out var fix) ? fix.Descriptor : null;
}
