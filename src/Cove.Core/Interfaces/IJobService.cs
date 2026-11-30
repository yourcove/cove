using System.Collections.Concurrent;
using System.ComponentModel;
using System.Globalization;
using System.Text.Json.Serialization;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Events;

namespace Cove.Core.Interfaces;

public enum JobStatus
{
    Pending,
    Running,
    Completed,
    Failed,
    Cancelled
}

public enum JobUnitOutcome
{
    Succeeded,
    Failed,
    Skipped,
}

// System.Text.Json needs the attribute once the record has a second public constructor.
[method: JsonConstructor]
public record JobInfo(
    string Id,
    string Type,
    string Description,
    JobStatus Status,
    double Progress,
    string? SubTask,
    DateTime StartedAt,
    DateTime? CompletedAt,
    string? Error,
    int? UnitsTotal = null,
    int? UnitsCompleted = null,
    int? UnitsSucceeded = null,
    int? UnitsFailed = null,
    int? UnitsSkipped = null,
    string? Summary = null,
    // Server-computed estimate of seconds remaining (null when not yet known / stalled / not running),
    // and the UTC timestamp it was computed at so clients can count it down smoothly between updates.
    double? EtaSeconds = null,
    DateTime? UpdatedAt = null,
    string? ResultUrl = null)
{
    // Binary-compatibility shims for extensions compiled against Cove 1.3, before ResultUrl was appended
    // to the primary constructor.
    [EditorBrowsable(EditorBrowsableState.Never)]
    public JobInfo(
        string Id, string Type, string Description, JobStatus Status, double Progress, string? SubTask,
        DateTime StartedAt, DateTime? CompletedAt, string? Error, int? UnitsTotal, int? UnitsCompleted,
        int? UnitsSucceeded, int? UnitsFailed, int? UnitsSkipped, string? Summary, double? EtaSeconds,
        DateTime? UpdatedAt)
        : this(Id, Type, Description, Status, Progress, SubTask, StartedAt, CompletedAt, Error, UnitsTotal,
            UnitsCompleted, UnitsSucceeded, UnitsFailed, UnitsSkipped, Summary, EtaSeconds, UpdatedAt, null)
    {
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void Deconstruct(
        out string Id, out string Type, out string Description, out JobStatus Status, out double Progress,
        out string? SubTask, out DateTime StartedAt, out DateTime? CompletedAt, out string? Error,
        out int? UnitsTotal, out int? UnitsCompleted, out int? UnitsSucceeded, out int? UnitsFailed,
        out int? UnitsSkipped, out string? Summary, out double? EtaSeconds, out DateTime? UpdatedAt)
        => Deconstruct(out Id, out Type, out Description, out Status, out Progress, out SubTask, out StartedAt,
            out CompletedAt, out Error, out UnitsTotal, out UnitsCompleted, out UnitsSucceeded, out UnitsFailed,
            out UnitsSkipped, out Summary, out EtaSeconds, out UpdatedAt, out _);
}

public sealed record JobOwner(string Key)
{
    public static JobOwner? FromPrincipal(CovePrincipal? principal)
    {
        if (principal is null || principal.Kind is PrincipalKind.Anonymous or PrincipalKind.System)
            return null;

        if (principal.UserId is int userId)
            return new($"user:{userId.ToString(CultureInfo.InvariantCulture)}");

        return principal.TokenId is Guid tokenId
            ? new($"token:{tokenId:N}")
            : null;
    }
}

// System.Text.Json needs the attribute once the record has a second public constructor.
[method: JsonConstructor]
public record JobBatchResult(
    int TotalUnits,
    int SucceededUnits,
    int FailedUnits,
    int SkippedUnits,
    IReadOnlyList<string> FailedUnitIds,
    IReadOnlyList<string> SkippedUnitIds)
{
    // Binary-compatibility shims for extensions compiled against Cove 1.3, before SkippedUnitIds was
    // appended to the primary constructor.
    [EditorBrowsable(EditorBrowsableState.Never)]
    public JobBatchResult(int TotalUnits, int SucceededUnits, int FailedUnits, int SkippedUnits, IReadOnlyList<string> FailedUnitIds)
        : this(TotalUnits, SucceededUnits, FailedUnits, SkippedUnits, FailedUnitIds, [])
    {
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void Deconstruct(out int TotalUnits, out int SucceededUnits, out int FailedUnits, out int SkippedUnits, out IReadOnlyList<string> FailedUnitIds)
        => Deconstruct(out TotalUnits, out SucceededUnits, out FailedUnits, out SkippedUnits, out FailedUnitIds, out _);

    public int CompletedUnits => SucceededUnits + FailedUnits + SkippedUnits;

    public string Summary => FailedUnits > 0 || SkippedUnits > 0
        ? $"{SucceededUnits} succeeded, {FailedUnits} failed, {SkippedUnits} skipped"
        : $"{SucceededUnits} of {TotalUnits} units succeeded";
}

/// <summary>
/// How <see cref="IJobService.RunItemsAsync"/> runs a job's items. New settings are added here as
/// properties, so the method's signature never has to change.
/// </summary>
public sealed class JobItemsOptions<T>
{
    /// <summary>How many items are worked on at once.</summary>
    public int MaxInFlight { get; init; } = 1;

    /// <summary>The id an item's unit is tracked under; its position in the list when not given.</summary>
    public Func<T, int, string>? UnitId { get; init; }

    /// <summary>What an item is called in the job's item list.</summary>
    public Func<T, string?>? Label { get; init; }

    /// <summary>
    /// What the job says it is doing, such as "Researching video"; the runner adds "3/120". Nothing
    /// is reported when it is not given, for a job that words its own progress.
    /// </summary>
    public string? ProgressLabel { get; init; }

    /// <summary>
    /// How often one item is run when the host's storage dropped out under it, the first run
    /// included. An item that fails for a reason of its own is never run again.
    /// </summary>
    public int AttemptsPerItem { get; init; } = 3;
}

/// <summary>
/// The host's knowledge of its own storage going away under a job (the database restarting, say),
/// which <see cref="IJobService.RunItemsAsync"/> waits out rather than counting against the items.
/// </summary>
public interface IJobOutageGuard
{
    /// <summary>What a job shows while it waits, such as "Waiting for the database".</summary>
    string WaitingMessage { get; }

    /// <summary>Whether the failure is the storage being unavailable, not the item being at fault.</summary>
    bool IsOutage(Exception exception);

    /// <summary>Returns once the storage answers again. Throws when it has waited as long as it will.</summary>
    Task WaitUntilAvailableAsync(CancellationToken ct);
}

public interface IJobService
{
    /// <summary>
    /// Enqueue a job. Exclusive jobs (default) run sequentially through the queue.
    /// Non-exclusive jobs run immediately as concurrent background tasks.
    /// The work callback can outlive its originating request: do not capture scoped services or
    /// HttpContext. Create a fresh scope inside the callback and honor its cancellation token.
    /// </summary>
    string Enqueue(string type, string description, Func<IJobProgress, CancellationToken, Task> work, bool exclusive = true);
    string EnqueueWithResult(
        string type,
        string description,
        Func<IJobProgress, CancellationToken, Task> work,
        string resultUrl,
        bool exclusive = true)
        => Enqueue(type, description, work, exclusive);
    string EnqueueOwned(
        JobOwner owner,
        string type,
        string description,
        Func<IJobProgress, CancellationToken, Task> work,
        string? resultUrl = null,
        bool exclusive = true)
        => Enqueue(type, description, work, exclusive);
    string EnqueueFor(
        JobOwner? owner,
        string type,
        string description,
        Func<IJobProgress, CancellationToken, Task> work,
        string? resultUrl = null,
        bool exclusive = true)
        => owner is null
            ? resultUrl is null
                ? Enqueue(type, description, work, exclusive)
                : EnqueueWithResult(type, description, work, resultUrl, exclusive)
            : EnqueueOwned(owner, type, description, work, resultUrl, exclusive);
    bool Cancel(string jobId);
    bool CancelFor(JobOwner? owner, string jobId, bool includeAll)
        => includeAll && Cancel(jobId);
    bool ReorderQueued(string jobId, string? beforeJobId);
    bool ReorderQueuedFor(JobOwner? owner, string jobId, string? beforeJobId, bool includeAll)
        => includeAll && ReorderQueued(jobId, beforeJobId);
    JobInfo? GetJob(string jobId);
    JobInfo? GetJobFor(JobOwner? owner, string jobId, bool includeAll)
        => includeAll ? GetJob(jobId) : null;
    IReadOnlyList<JobInfo> GetAllJobs();
    IReadOnlyList<JobInfo> GetAllJobsFor(JobOwner? owner, bool includeAll)
        => includeAll ? GetAllJobs() : [];
    IReadOnlyList<JobInfo> GetJobHistory();
    IReadOnlyList<JobInfo> GetJobHistoryFor(JobOwner? owner, bool includeAll)
        => includeAll ? GetJobHistory() : [];

    /// <summary>The host's outage guard; null where there is none, and then nothing is waited for.</summary>
    IJobOutageGuard? OutageGuard => null;

    /// <summary>
    /// Runs a job that does the same work on many items: each item is tracked as a unit, progress is
    /// reported, and one item failing does not end the run. When the host's storage drops out under
    /// an item, the run waits for it to come back and runs that item again, so the work must be safe
    /// to run twice: take what it needs afresh each time rather than keep state from the last call.
    /// An outage that outlasts the attempts or the wait ends the run with that error.
    /// </summary>
    async Task<JobBatchResult> RunItemsAsync<T>(
        IEnumerable<T> items,
        Func<T, IJobUnit, CancellationToken, Task> work,
        IJobProgress progress,
        JobItemsOptions<T>? options = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(items);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(progress);

        options ??= new JobItemsOptions<T>();
        var list = items as IReadOnlyList<T> ?? items.ToList();
        var total = list.Count;
        var guard = OutageGuard;
        var attempts = Math.Max(1, options.AttemptsPerItem);
        var started = 0;
        // An outage that does not end is not any one item's failure. RunBatchAsync records whatever an
        // item throws against that item and moves on, so stopping the run goes through cancellation.
        Exception? stopped = null;
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);

        progress.DeclareUnitCount(total);
        try
        {
            return await RunBatchAsync(list, options.MaxInFlight, RunItemAsync, progress, options.UnitId, options.Label, stop.Token);
        }
        catch (OperationCanceledException) when (stopped != null && !ct.IsCancellationRequested)
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(stopped);
            throw;
        }

        async Task RunItemAsync(T item, IJobUnit unit, CancellationToken token)
        {
            var number = Interlocked.Increment(ref started);
            void Report(string? prefix)
            {
                if (options.ProgressLabel != null)
                    progress.Report((double)number / total, $"{prefix}{options.ProgressLabel} {number}/{total}");
            }

            for (var attempt = 1; ; attempt++)
            {
                Report(null);
                try
                {
                    await work(item, unit, token);
                    return;
                }
                catch (Exception ex) when (guard != null && !token.IsCancellationRequested && guard.IsOutage(ex))
                {
                    try
                    {
                        if (attempt >= attempts)
                            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(ex);
                        Report($"{guard.WaitingMessage}: ");
                        await guard.WaitUntilAvailableAsync(token);
                    }
                    catch (Exception failure) when (failure is not OperationCanceledException)
                    {
                        Interlocked.CompareExchange(ref stopped, failure, null);
                        if (unit.Outcome is null)
                            unit.Complete(JobUnitOutcome.Failed, failure.Message);
                        stop.Cancel();
                        throw new OperationCanceledException(stop.Token);
                    }
                }
            }
        }
    }

    async Task<JobBatchResult> RunBatchAsync<T>(
        IEnumerable<T> units,
        int maxInFlight,
        Func<T, IJobUnit, CancellationToken, Task> work,
        IJobProgress progress,
        Func<T, int, string>? unitIdFactory = null,
        Func<T, string?>? labelFactory = null,
        CancellationToken ct = default)
    {
        ArgumentNullException.ThrowIfNull(units);
        ArgumentNullException.ThrowIfNull(work);
        ArgumentNullException.ThrowIfNull(progress);

        var items = units as IReadOnlyList<T> ?? units.ToList();
        if (items.Count == 0)
        {
            progress.Report(1d, "No work items.");
            return new JobBatchResult(0, 0, 0, 0, [], []);
        }

        const int maxReportedFailures = 100;
        var failedUnitIds = new ConcurrentQueue<string>();
        var skippedUnitIds = new ConcurrentQueue<string>();
        var succeeded = 0;
        var failed = 0;
        var skipped = 0;
        var nextIndex = -1;

        var workerCount = Math.Min(items.Count, Math.Max(1, maxInFlight));
        // Schedule every fixed worker before awaiting it. Calling RunWorkerAsync directly here lets a
        // callback that completes synchronously (for example, CPU-bound pHash comparison) drain the
        // entire sequence while the task list is still being enumerated, effectively reducing the
        // configured parallelism to one.
        var tasks = Enumerable.Range(0, workerCount)
            .Select(_ => Task.Run(RunWorkerAsync, ct))
            .ToArray();
        await Task.WhenAll(tasks);

        return new JobBatchResult(items.Count, succeeded, failed, skipped, failedUnitIds.ToArray(), skippedUnitIds.ToArray());

        async Task RunWorkerAsync()
        {
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var index = Interlocked.Increment(ref nextIndex);
                if (index >= items.Count)
                    return;

                await RunUnitAsync(items[index], index);
            }
        }

        async Task RunUnitAsync(T item, int index)
        {
            var unitId = unitIdFactory?.Invoke(item, index) ?? index.ToString(CultureInfo.InvariantCulture);
            var label = labelFactory?.Invoke(item) ?? item?.ToString();
            using var unit = progress.StartUnit(unitId, label);

            try
            {
                await work(item, unit, ct);
                if (unit.Outcome is null)
                    unit.Complete(JobUnitOutcome.Succeeded);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                if (unit.Outcome is null)
                    unit.Complete(JobUnitOutcome.Failed, ex.Message);
            }

            switch (unit.Outcome ?? JobUnitOutcome.Succeeded)
            {
                case JobUnitOutcome.Succeeded:
                    Interlocked.Increment(ref succeeded);
                    break;
                case JobUnitOutcome.Failed:
                    var failureNumber = Interlocked.Increment(ref failed);
                    if (failureNumber <= maxReportedFailures)
                        failedUnitIds.Enqueue(unitId);
                    break;
                case JobUnitOutcome.Skipped:
                    var skipNumber = Interlocked.Increment(ref skipped);
                    if (skipNumber <= maxReportedFailures)
                        skippedUnitIds.Enqueue(unitId);
                    break;
            }
        }
    }
}

public interface IJobProgress
{
    void Report(double progress, string? subTask = null);

    void SetSummary(string summary) => Report(1d, summary);

    void DeclareUnitCount(int totalUnits) { }

    void DeclareUnits(IEnumerable<(string UnitId, string? Label)> units) { }

    IJobUnit StartUnit(string unitId, string? label = null) => new NullJobUnit(unitId, label);
}

public interface IJobUnit : IDisposable
{
    JobUnitOutcome? Outcome { get; }

    void Report(double progress, string? message = null);

    void Complete(JobUnitOutcome outcome, string? message = null);
}

public sealed class NullJobUnit(string unitId, string? label = null) : IJobUnit
{
    public string UnitId { get; } = unitId;

    public string? Label { get; } = label;

    public JobUnitOutcome? Outcome { get; private set; }

    public void Report(double progress, string? message = null)
    {
    }

    public void Complete(JobUnitOutcome outcome, string? message = null)
    {
        Outcome ??= outcome;
    }

    public void Dispose()
    {
    }
}

public sealed class ScanOperationOptions
{
    public List<string>? Paths { get; init; }
    /// <summary>
    /// Includes otherwise unchanged discovered files in the requested asset-generation pass.
    /// Intended for narrowly scoped internal workflows whose files were imported before the scan job starts.
    /// </summary>
    public bool IncludeUnchangedFilesInAssetGeneration { get; init; }
    public bool GenerateCovers { get; init; }
    public bool GeneratePreviews { get; init; }
    public bool GenerateSprites { get; init; }
    /// <summary>For VR videos, also make the stereoscopic cover and preview clip a headset shows.</summary>
    public bool GenerateVrStereo { get; init; }
    public bool GeneratePhashes { get; init; }
    public bool GenerateMd5 { get; init; }
    public bool GenerateImageThumbnails { get; init; }
    public bool GenerateImagePhashes { get; init; }
    public bool GenerateAudioPhashes { get; init; }
    public bool GenerateTextPhashes { get; init; }
    public bool Rescan { get; init; }
}

public interface IScanService
{
    string StartScan(ScanOperationOptions? options = null);
    Task<int> ImportDownloadedVideoAsync(string path, int? videoId, CancellationToken ct = default);
    Task<int> ImportDownloadedImageAsync(string path, int? imageId, CancellationToken ct = default);
    Task<int> ImportDownloadedGalleryAsync(string path, int? galleryId, CancellationToken ct = default);
    Task<int> ImportDownloadedAudioAsync(string path, int? audioId, CancellationToken ct = default);
    Task<int> ImportDownloadedTextAsync(string path, int? textDocumentId, CancellationToken ct = default);
}

public interface ICleanService
{
    string StartClean(bool dryRun = false, IReadOnlyList<string>? paths = null);

    // Binary-compatibility shim for extensions compiled against Cove 1.3 and earlier, before
    // `paths` was appended. See the note on IVideoRepository.FindAsync.
    [EditorBrowsable(EditorBrowsableState.Never)]
    string StartClean(bool dryRun) => StartClean(dryRun, null);
}

public interface IBackupService
{
    Task<BackupResultDto> CreateBackupAsync(string? reason = null, CancellationToken ct = default);
    string StartBackup();
    Task RestoreBackupAsync(string backupPath, CancellationToken ct = default);
    Task<string?> GetLatestBackupPathAsync(CancellationToken ct = default);
    Task<ConfigBackupResultDto?> CreateConfigBackupAsync(string? reason = null, CancellationToken ct = default);
    Task RestoreConfigBackupAsync(string backupPath, CancellationToken ct = default);
    Task<string?> GetLatestConfigBackupPathAsync(CancellationToken ct = default);
}

public interface IStreamService
{
    Task<(Stream stream, string contentType, long? fileSize)?> GetVideoStream(int videoId, CancellationToken ct = default);
    Task<(Stream stream, string contentType, long? fileSize)?> GetVideoStream(int videoId, CancellationToken ct, int? fileId)
        => GetVideoStream(videoId, ct);
    Task<(Stream stream, string contentType, bool useLongCache)?> GetVideoScreenshot(int videoId, double? seconds, CancellationToken ct = default);
}
