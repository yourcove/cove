using System.Runtime.CompilerServices;
using System.Text.Json;
using Cove.Api.Services.Health.Fixes;
using Cove.Core.Common;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Cove.Api.Services.Health.Checks;

/// <summary>
/// Probes media files with the same validator the scan uses, so a file the scan would refuse to
/// import (ffprobe rejects it, or its container is shorter than it declares) surfaces as an issue.
/// Probing a whole library is slow, so by default only open issues are re-probed; the scan validates new and changed files itself, and the <c>probeMode</c> option <c>full</c> probes every media file.
/// A full probe probes several files at once and remembers each verdict (<see cref="FileHealthProbe"/>), so it skips a file that read fine and
/// has not changed since, unless <c>reprobeUnchanged</c> is <c>true</c>. A full probe that stops therefore continues where it left off.
/// </summary>
internal sealed class UnreadableMediaHealthCheck(IScanFileValidator validator) : IHealthCheck
{
    public const string ProbeInvalidCode = "probe-invalid";
    public const string ProbeFailedCode = "probe-failed";
    public const string ContainerTruncatedCode = "container-truncated";
    public const string ProbeModeOption = "probeMode";
    public const string OpenIssuesOnlyMode = "openIssuesOnly";
    public const string FullMode = "full";
    /// <summary>With <c>true</c>, a full probe also probes files that read fine and have not changed since their last probe.</summary>
    public const string ReprobeUnchangedOption = "reprobeUnchanged";
    /// <summary>
    /// The media kinds a full probe sweeps, comma-separated from <c>video</c>, <c>audio</c> and <c>image</c>; absent means
    /// all of them. Open issues are re-probed whatever their kind.
    /// </summary>
    public const string ProbeKindsOption = "probeKinds";
    internal static readonly string[] MediaKinds = [HealthEntityKinds.Video, HealthEntityKinds.Audio, HealthEntityKinds.Image];

    // Remove record is deliberately absent: it only removes records whose files are gone, and these files exist.
    internal static readonly string[] Fixes = [HealthFixIds.Reprobe, HealthFixIds.Ignore];
    // No rescan: once a repaired file reads, the next scan imports it, and a whole-library scan is a heavy way to get there.
    internal static readonly string[] UnimportedFixes = [HealthFixIds.Reprobe, HealthFixIds.Ignore];

    public HealthCheckDescriptor Descriptor { get; } = new(
        HealthCheckIds.UnreadableMedia,
        "Unreadable media",
        "Media files that exist on disk but cannot be read: ffprobe rejects them or their container is truncated. Includes files the scan refused to import, which are not in the library.",
        [HealthEntityKinds.Video, HealthEntityKinds.Audio, HealthEntityKinds.Image, HealthEntityKinds.Unimported],
        Fixes);

    // Member-initialized (not a positional record) so EF can compose the paging filter over the projection.
    private sealed class Candidate
    {
        public required string EntityKind { get; init; }
        public int EntityId { get; init; }
        public int FileId { get; init; }
        public required string Path { get; init; }
    }

    /// <summary>
    /// What probing one file found. <paramref name="Probe"/> is the verdict to remember, set only when the validator could
    /// tell whether the file reads; <paramref name="Skipped"/> means the file read fine before and has not changed since.
    /// <paramref name="Kind"/> and <paramref name="Elapsed"/> say what kind of file it was and how long probing it took.
    /// </summary>
    private readonly record struct ProbeOutcome(HealthFinding? Finding, FileHealthProbe? Probe = null, bool Skipped = false, string? Kind = null, TimeSpan Elapsed = default);

    /// <summary>A full probe only measures its pace for a kind once it has probed this many files of it; a pace from a handful of files says little.</summary>
    internal const int MinimumPaceSample = 20;

    /// <summary>
    /// How much of a run's progress re-probing the open issues takes; the sweep, when the run has one, takes the rest. The
    /// two share it by file, so a library with few open issues does not start its sweep part way along. A sweep that has no
    /// total, as when it is limited to folders, gets a fixed share.
    /// </summary>
    internal static double ReprobeShare(bool sweeps, int openCount, int sweepTotal)
        => !sweeps ? 1 : sweepTotal > 0 ? (double)openCount / (openCount + sweepTotal) : 0.4;

    // Only a full sweep of every media kind probes all the files that have no issue yet; the default mode re-probes the known ones.
    public bool CoversLibrary(IReadOnlyDictionary<string, string> options)
        => options.GetValueOrDefault(ProbeModeOption) == FullMode && ProbeKinds(options).Count == MediaKinds.Length;

    /// <summary>The media kinds a full probe sweeps. An option naming no known kind sweeps them all rather than nothing.</summary>
    internal static IReadOnlyList<string> ProbeKinds(IReadOnlyDictionary<string, string> options)
    {
        var requested = options.GetValueOrDefault(ProbeKindsOption)?.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries) ?? [];
        var kinds = MediaKinds.Where(kind => requested.Contains(kind, StringComparer.OrdinalIgnoreCase)).ToList();
        return kinds.Count == 0 ? MediaKinds : kinds;
    }

    public async IAsyncEnumerable<HealthFinding> ExecuteAsync(HealthCheckContext context, IJobProgress progress, [EnumeratorCancellation] CancellationToken ct)
    {
        var mode = context.Option(ProbeModeOption) ?? OpenIssuesOnlyMode;
        var probed = new HashSet<int>();
        var reprobed = new List<FileHealthProbe>();
        // A file on an unreachable library folder cannot be probed. Its issues stay as recorded and it is not swept.
        context.PreservedPaths.AddRange(context.Roots.UnreachableRoots().Select(root => root.Path));

        // Every open issue is re-probed in every mode, so a completed run closes exactly the ones that
        // recovered and never one it merely did not look at.
        var openQuery = context.Db.FileHealthIssues.AsNoTracking()
            .Where(issue => issue.CheckId == HealthCheckIds.UnreadableMedia && issue.Status == FileHealthIssueStatus.Open);
        var openCount = await openQuery.CountAsync(ct);
        var kinds = ProbeKinds(context.Options);
        // A run limited to folders does not count what is in them up front, so its sweep has no total.
        var total = mode == FullMode && context.IncludePaths.Count == 0 ? await CountCandidatesAsync(context.Db, kinds, ct) : 0;
        var reprobeShare = ReprobeShare(mode == FullMode, openCount, total);
        var index = 0;
        long? afterId = null;
        while (true)
        {
        var open = await openQuery.Where(issue => afterId == null || issue.Id > afterId).OrderBy(issue => issue.Id).Take(LibraryFileInspector.BatchSize).ToListAsync(ct);
        if (open.Count == 0) break;
        afterId = open[^1].Id;
        foreach (var issue in open)
        {
            ct.ThrowIfCancellationRequested();
            progress.Report(reprobeShare * index++ / Math.Max(openCount, 1),$"Re-probing {openCount} unreadable files");
            if (issue.Path is not null && !context.InScope(issue.Path)) continue;
            if (context.Roots.UnreachableFolderFor(issue.Path) is { } offline)
            {
                if (offline.IsSubfolder && !context.PreservedPaths.Contains(offline.Path)) context.PreservedPaths.Add(offline.Path);
                continue;
            }
            if (issue.EntityKind == HealthEntityKinds.Unimported)
            {
                if (await ProbeUnimportedAsync(context, issue, ct) is { } unimported) yield return unimported;
                continue;
            }
            var candidate = await LoadCandidateAsync(context.Db, issue.FileId, ct);
            if (candidate is null)
            {
                // Archive entries cannot be probed; keep their issue as recorded rather than closing it.
                if (issue.FileId > 0 && await context.Db.Set<BaseFileEntity>().AsNoTracking().AnyAsync(file => file.Id == issue.FileId, ct))
                    yield return new HealthFinding(issue.EntityKind, issue.EntityId, issue.FileId, issue.Code, issue.Path, issue.Detail, issue.DataJson, issue.ApplicableFixes, issue.SubjectKey);
                continue;
            }
            probed.Add(candidate.FileId);
            var outcome = await ProbeAsync(candidate, ct, issue);
            if (outcome.Probe is not null) reprobed.Add(outcome.Probe);
            if (outcome.Finding is not null) yield return outcome.Finding;
        }
        }
        await RememberAsync(context.Db, reprobed, ct);

        // Anything but an explicit full sweep only re-probes open issues, so an unknown or retired mode never turns into a slow library-wide probe.
        if (mode != FullMode)
        {
            progress.Report(1, $"Re-probed {openCount} unreadable files");
            yield break;
        }

        // Probing waits on storage far more than on the CPU, so files are probed several at a time, as many as the scan
        // validates at once. A file that read fine and has not changed since is skipped unless the run asks otherwise;
        // every verdict is saved page by page, so a sweep that stops continues where it left off.
        var reprobeUnchanged = string.Equals(context.Option(ReprobeUnchangedOption), "true", StringComparison.OrdinalIgnoreCase);
        var parallelism = MaxParallelism(context);
        var finished = 0;
        var probedCount = 0;
        var skipped = 0;
        var probeTime = new Dictionary<string, (int Files, double Seconds)>(StringComparer.Ordinal);
        var skipTime = new Dictionary<string, (int Files, double Seconds)>(StringComparer.Ordinal);
        // A rolling window rather than page by page: one slow file (a cold disk, a 30-second ffprobe timeout) holds up only
        // its own slot. Probes touch no database; every query and save stays on this loop, one at a time, as the context needs.
        var inFlight = new List<Task<ProbeOutcome>>(parallelism);
        var done = new List<ProbeOutcome>();
        try
        {
            await foreach (var page in EnumerateCandidatePagesAsync(context, kinds, ct))
            {
                var work = page.Where(candidate => context.Roots.UnreachableFolderFor(candidate.Path) is null && probed.Add(candidate.FileId)).ToList();
                if (work.Count == 0) continue;
                var ids = work.Select(candidate => candidate.FileId).ToList();
                var known = reprobeUnchanged
                    ? new Dictionary<int, FileHealthProbe>()
                    : await context.Db.FileHealthProbes.AsNoTracking().Where(probe => ids.Contains(probe.FileId) && probe.Readable).ToDictionaryAsync(probe => probe.FileId, ct);
                foreach (var candidate in work)
                {
                    while (inFlight.Count >= parallelism)
                        await CollectAsync(inFlight, done);
                    var readBefore = known.GetValueOrDefault(candidate.FileId);
                    // Off this loop: even the file's stat can block for a while on slow storage.
                    inFlight.Add(Task.Run(() => TimedProbeAsync(candidate, readBefore, ct), ct));
                    if (done.Count < LibraryFileInspector.BatchSize) continue;
                    foreach (var finding in await SettleAsync()) yield return finding;
                }
            }
            while (inFlight.Count > 0)
                await CollectAsync(inFlight, done);
            foreach (var finding in await SettleAsync()) yield return finding;
        }
        finally
        {
            // Stopped early: let the probes still running finish before the context goes away.
            if (inFlight.Count > 0)
                await Task.WhenAll(inFlight).ContinueWith(_ => { }, CancellationToken.None, TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        progress.Report(1, $"Checked {probedCount:N0} media files, skipped {skipped:N0} unchanged");

        // Saves the finished verdicts, reports progress and hands back what they found.
        async Task<List<HealthFinding>> SettleAsync()
        {
            await RememberAsync(context.Db, done.Where(outcome => outcome.Probe is not null).Select(outcome => outcome.Probe!).ToList(), ct);
            finished += done.Count;
            skipped += done.Count(outcome => outcome.Skipped);
            probedCount += done.Count(outcome => !outcome.Skipped);
            // The time a probe or a skip takes, shared among those that run at once, is how long each file adds to a full
            // probe. Probes count only files the validator gave a verdict on; skips still read each file's size and date.
            Measure(done.Where(outcome => outcome.Probe is not null), probeTime, context.ProbePace);
            Measure(done.Where(outcome => outcome.Skipped), skipTime, context.SkipPace);
            progress.Report(total > 0 ? reprobeShare + (1 - reprobeShare) * Math.Min(1, (double)finished / total) : 0.7,
                total > 0
                    ? $"Checked {probedCount:N0} media files, skipped {skipped:N0} unchanged ({finished:N0} of {total:N0})"
                    : $"Checked {probedCount:N0} media files, skipped {skipped:N0} unchanged");
            var findings = done.Where(outcome => outcome.Finding is not null).Select(outcome => outcome.Finding!).ToList();
            done.Clear();
            return findings;
        }

        void Measure(IEnumerable<ProbeOutcome> outcomes, Dictionary<string, (int Files, double Seconds)> time, Dictionary<string, FileHealthPace> measured)
        {
            foreach (var outcome in outcomes.Where(outcome => outcome.Kind is not null))
            {
                var (files, seconds) = time.GetValueOrDefault(outcome.Kind!);
                time[outcome.Kind!] = (files + 1, seconds + outcome.Elapsed.TotalSeconds);
            }
            foreach (var (kind, (files, seconds)) in time)
                if (files >= MinimumPaceSample) measured[kind] = new FileHealthPace(seconds / files / parallelism, files);
        }
    }

    /// <summary>Waits for a probe in <paramref name="inFlight"/> to finish and moves every finished one to <paramref name="done"/>.</summary>
    private static async Task CollectAsync(List<Task<ProbeOutcome>> inFlight, List<ProbeOutcome> done)
    {
        await Task.WhenAny(inFlight);
        for (var index = inFlight.Count - 1; index >= 0; index--)
        {
            if (!inFlight[index].IsCompleted) continue;
            done.Add(await inFlight[index]);
            inFlight.RemoveAt(index);
        }
    }

    private static int MaxParallelism(HealthCheckContext context)
    {
        var configured = (context.Services.GetService<CoveConfiguration>() ?? new CoveConfiguration()).MaxParallelTasks;
        return configured == -1 ? Environment.ProcessorCount : Math.Max(1, configured);
    }

    /// <summary>Saves verdicts for later sweeps. They only spare work, so one that cannot be saved (its file was just removed, say) is dropped.</summary>
    private static async Task RememberAsync(CoveContext db, IReadOnlyList<FileHealthProbe> probes, CancellationToken ct)
    {
        if (probes.Count == 0) return;
        var ids = probes.Select(probe => probe.FileId).ToArray();
        var sizes = probes.Select(probe => probe.Size).ToArray();
        var modTimes = probes.Select(probe => probe.ModTime).ToArray();
        var readable = probes.Select(probe => probe.Readable).ToArray();
        var probedAt = probes.Select(probe => probe.ProbedAt).ToArray();
        try
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO file_health_probes ("FileId", "Size", "ModTime", "Readable", "ProbedAt")
                SELECT item.file_id, item.size, item.mod_time, item.readable, item.probed_at
                FROM unnest({ids}, {sizes}, {modTimes}, {readable}, {probedAt}) AS item(file_id, size, mod_time, readable, probed_at)
                WHERE EXISTS (SELECT 1 FROM files WHERE files."Id" = item.file_id)
                ON CONFLICT ("FileId") DO UPDATE SET "Size" = excluded."Size", "ModTime" = excluded."ModTime",
                    "Readable" = excluded."Readable", "ProbedAt" = excluded."ProbedAt"
                """, ct);
        }
        catch (PostgresException ex) when (ex.SqlState == PostgresErrorCodes.ForeignKeyViolation)
        {
            // A file removed between the check and the insert; the batch is dropped and the next sweep probes again.
        }
    }

    /// <summary>The library files of one media kind that a full probe covers: those that belong to an entity and are not inside an archive.</summary>
    private static IQueryable<Candidate> CandidateQuery(CoveContext db, string kind) => kind switch
    {
        HealthEntityKinds.Video => db.VideoFiles.AsNoTracking().Where(file => file.VideoId != null && file.ZipFileId == null)
            .Select(file => new Candidate { EntityKind = HealthEntityKinds.Video, EntityId = file.VideoId!.Value, FileId = file.Id, Path = file.Path }),
        HealthEntityKinds.Audio => db.AudioFiles.AsNoTracking().Where(file => file.AudioId != null && file.ZipFileId == null)
            .Select(file => new Candidate { EntityKind = HealthEntityKinds.Audio, EntityId = file.AudioId!.Value, FileId = file.Id, Path = file.Path }),
        HealthEntityKinds.Image => db.ImageFiles.AsNoTracking().Where(file => file.ImageId != null && file.ZipFileId == null)
            .Select(file => new Candidate { EntityKind = HealthEntityKinds.Image, EntityId = file.ImageId!.Value, FileId = file.Id, Path = file.Path }),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a media kind."),
    };

    private static async Task<int> CountCandidatesAsync(CoveContext db, IReadOnlyList<string> kinds, CancellationToken ct)
    {
        var total = 0;
        foreach (var kind in kinds)
            total += await CandidateQuery(db, kind).CountAsync(ct);
        return total;
    }

    // Only a full probe adds verdicts that count, whatever kinds it sweeps; the default mode re-probes files that are already unreadable.
    public bool RecountsCoverage(IReadOnlyDictionary<string, string> options) => options.GetValueOrDefault(ProbeModeOption) == FullMode;

    /// <summary>
    /// Media files a full probe covers, and how many of them were probed since they last changed: the stored verdict
    /// matches the size and modified time the library has for the file. Files without a verdict yet count as unprobed.
    /// A file Missing files has found gone is left out: there is nothing on disk to probe.
    /// </summary>
    public async Task<FileHealthCheckCoverage?> CountCoverageAsync(CoveContext db, CancellationToken ct)
    {
        // Missing files reports a lost file by its id, and an entity that lost every file as a whole (file id 0). Two
        // separate conditions rather than one with OR, so the database can match each with an anti-join on a large library.
        var missing = db.FileHealthIssues.Where(issue => issue.CheckId == HealthCheckIds.MissingFiles && issue.Status == FileHealthIssueStatus.Open
            && issue.Code == MissingFilesHealthCheck.MissingFileCode);
        var orphaned = db.FileHealthIssues.Where(issue => issue.CheckId == HealthCheckIds.MissingFiles && issue.Status == FileHealthIssueStatus.Open
            && issue.Code == MissingFilesHealthCheck.OrphanCode);
        // Counted kind by kind, so a person can see what a probe limited to some kinds has left.
        var counts = new List<FileHealthCoverageCount>(MediaKinds.Length);
        foreach (var kind in MediaKinds)
        {
            var files = CoverageQuery(db, kind).Where(file => !missing.Any(issue => issue.FileId == file.Id)
                && !orphaned.Any(issue => issue.EntityKind == kind && issue.EntityId == file.OwnerId));
            // Both numbers in one pass over the kind's files. A left join rather than EXISTS inside the count, which the database
            // could only run as one index lookup per file; the join lets it match the verdicts in bulk.
            var count = await (
                    from file in files
                    join probe in db.FileHealthProbes on file.Id equals probe.FileId into verdicts
                    from probe in verdicts.DefaultIfEmpty()
                    select new { Current = probe != null && probe.Size == file.Size && probe.ModTime == file.ModTime })
                .GroupBy(_ => 1)
                .Select(group => new { Total = group.Count(), Probed = group.Count(item => item.Current) })
                .FirstOrDefaultAsync(ct);
            counts.Add(new FileHealthCoverageCount(kind, count?.Probed ?? 0, count?.Total ?? 0));
        }
        return new FileHealthCheckCoverage(counts.Sum(count => count.Checked), counts.Sum(count => count.Total), Kinds: counts);
    }

    // Member-initialized (not a positional record) so EF can compose the filters over the projection.
    private sealed class CoverageFile
    {
        public int Id { get; init; }
        public long Size { get; init; }
        public DateTime ModTime { get; init; }
        public int OwnerId { get; init; }
    }

    /// <summary>The same files as <see cref="CandidateQuery"/>, with what coverage compares against a stored verdict.</summary>
    private static IQueryable<CoverageFile> CoverageQuery(CoveContext db, string kind) => kind switch
    {
        HealthEntityKinds.Video => db.VideoFiles.AsNoTracking().Where(file => file.VideoId != null && file.ZipFileId == null)
            .Select(file => new CoverageFile { Id = file.Id, Size = file.Size, ModTime = file.ModTime, OwnerId = file.VideoId!.Value }),
        HealthEntityKinds.Audio => db.AudioFiles.AsNoTracking().Where(file => file.AudioId != null && file.ZipFileId == null)
            .Select(file => new CoverageFile { Id = file.Id, Size = file.Size, ModTime = file.ModTime, OwnerId = file.AudioId!.Value }),
        HealthEntityKinds.Image => db.ImageFiles.AsNoTracking().Where(file => file.ImageId != null && file.ZipFileId == null)
            .Select(file => new CoverageFile { Id = file.Id, Size = file.Size, ModTime = file.ModTime, OwnerId = file.ImageId!.Value }),
        _ => throw new ArgumentOutOfRangeException(nameof(kind), kind, "Not a media kind."),
    };

    private static async IAsyncEnumerable<List<Candidate>> EnumerateCandidatePagesAsync(HealthCheckContext context, IReadOnlyList<string> kinds, [EnumeratorCancellation] CancellationToken ct)
    {
        foreach (var kind in kinds)
        {
            var query = CandidateQuery(context.Db, kind);
            int? afterId = null;
            while (true)
            {
                ct.ThrowIfCancellationRequested();
                var page = await query.Where(file => afterId == null || file.FileId > afterId)
                    .OrderBy(file => file.FileId).Take(LibraryFileInspector.BatchSize).ToListAsync(ct);
                if (page.Count == 0) break;
                afterId = page[^1].FileId;
                yield return page.Where(candidate => context.InScope(candidate.Path)).ToList();
            }
        }
    }

    private static async Task<Candidate?> LoadCandidateAsync(CoveContext db, int fileId, CancellationToken ct)
    {
        if (fileId == 0) return null;
        var video = await db.VideoFiles.AsNoTracking().Where(file => file.Id == fileId && file.VideoId != null && file.ZipFileId == null)
            .Select(file => new Candidate { EntityKind = HealthEntityKinds.Video, EntityId = file.VideoId!.Value, FileId = file.Id, Path = file.Path }).FirstOrDefaultAsync(ct);
        if (video is not null) return video;
        var audio = await db.AudioFiles.AsNoTracking().Where(file => file.Id == fileId && file.AudioId != null && file.ZipFileId == null)
            .Select(file => new Candidate { EntityKind = HealthEntityKinds.Audio, EntityId = file.AudioId!.Value, FileId = file.Id, Path = file.Path }).FirstOrDefaultAsync(ct);
        if (audio is not null) return audio;
        return await db.ImageFiles.AsNoTracking().Where(file => file.Id == fileId && file.ImageId != null && file.ZipFileId == null)
            .Select(file => new Candidate { EntityKind = HealthEntityKinds.Image, EntityId = file.ImageId!.Value, FileId = file.Id, Path = file.Path }).FirstOrDefaultAsync(ct);
    }

    /// <summary>Probes a file for a full probe and notes its kind and how long it took, for the pace the run measures.</summary>
    private async Task<ProbeOutcome> TimedProbeAsync(Candidate candidate, FileHealthProbe? readBefore, CancellationToken ct)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        var outcome = await ProbeAsync(candidate, ct, readBefore: readBefore);
        return outcome with { Kind = candidate.EntityKind, Elapsed = System.Diagnostics.Stopwatch.GetElapsedTime(started) };
    }

    /// <summary>
    /// Validates a library file now. A validator that fails (no ffprobe, a timeout, a read error) says nothing about the
    /// file, so it never opens an issue, and an issue being re-probed stays as recorded rather than changing or closing.
    /// </summary>
    /// <remarks>
    /// With <paramref name="readBefore"/>, a file that still has the size and modified time it had when it last read fine
    /// is not probed again. The returned <see cref="ProbeOutcome.Probe"/> carries the verdict only when the validator
    /// could tell: a file that is still being written, or a validator that failed, leaves no verdict to remember.
    /// </remarks>
    private async Task<ProbeOutcome> ProbeAsync(Candidate candidate, CancellationToken ct, FileHealthIssue? existing = null, FileHealthProbe? readBefore = null)
    {
        var nativePath = FilesystemPaths.ToNativePath(candidate.Path);
        var info = new FileInfo(nativePath);
        // Missing files belong to the missing-files check.
        if (!info.Exists) return default;
        // The validator compares this time with the file once more to catch a file that changed while it was read, so it
        // gets the time exactly as the filesystem reports it; the stored verdict uses the library's whole-second form.
        var observedModTime = info.LastWriteTimeUtc;
        var modTime = ScanPath.NormalizeFileModTime(observedModTime);
        if (readBefore is not null && readBefore.Size == info.Length && readBefore.ModTime == modTime)
            return new ProbeOutcome(null, Skipped: true);
        var kind = candidate.EntityKind switch
        {
            HealthEntityKinds.Video => ScanMediaKind.Video,
            HealthEntityKinds.Audio => ScanMediaKind.Audio,
            _ => ScanMediaKind.Image,
        };
        var validation = await validator.ValidateAsync(nativePath, info.Length, observedModTime, kind, ct);
        var verdict = validation.Status is ScanFileValidationStatus.Ready or ScanFileValidationStatus.Invalid
            ? new FileHealthProbe { FileId = candidate.FileId, Size = info.Length, ModTime = modTime, Readable = validation.Status == ScanFileValidationStatus.Ready, ProbedAt = DateTime.UtcNow }
            : null;
        if (validation.Status is ScanFileValidationStatus.Ready or ScanFileValidationStatus.Deferred)
            return new ProbeOutcome(null, verdict);
        if (validation.Status != ScanFileValidationStatus.Invalid)
            return new ProbeOutcome(existing is null ? null : Keep(existing));
        return new ProbeOutcome(Describe(candidate.EntityKind, candidate.EntityId, candidate.FileId, candidate.Path, validation), verdict);
    }

    private static HealthFinding Keep(FileHealthIssue issue)
        => new(issue.EntityKind, issue.EntityId, issue.FileId, issue.Code, issue.Path, issue.Detail, issue.DataJson, issue.ApplicableFixes, issue.SubjectKey);

    /// <summary>Turns a validator verdict into a finding; shared with the scan's passive recording.</summary>
    internal static HealthFinding Describe(string entityKind, int entityId, int fileId, string path, ScanFileValidationResult validation)
    {
        var reason = validation.Reason ?? "the file could not be validated";
        var code = reason.Contains("shorter than", StringComparison.OrdinalIgnoreCase) ? ContainerTruncatedCode
            : validation.Status == ScanFileValidationStatus.Invalid ? ProbeInvalidCode
            : ProbeFailedCode;
        return new HealthFinding(entityKind, entityId, fileId, code, path, reason, null, Fixes);
    }

    private sealed record UnimportedData(string? MediaKind);

    /// <summary>A file the scan refused to import. It has no row, so it is keyed by its path and links to nothing.</summary>
    internal static HealthFinding DescribeUnimported(string path, ScanMediaKind mediaKind, ScanFileValidationResult validation)
    {
        var finding = Describe(HealthEntityKinds.Unimported, 0, 0, path, validation);
        var reason = (finding.Detail ?? string.Empty).TrimEnd('.');
        if (reason.Length > 0) reason = char.ToUpperInvariant(reason[0]) + reason[1..];
        // A scan remembers a verdict on the file's content and leaves the file alone until it changes; anything else it retries.
        var retry = validation is { Status: ScanFileValidationStatus.Invalid, ContentConfirmed: true }
            ? "it is tried again when its size or modified time changes, or on a forced rescan"
            : "it is tried again on every scan";
        return finding with
        {
            Detail = $"{reason}. The scan skipped this file, so it is not in the library; {retry}.",
            DataJson = JsonSerializer.Serialize(new UnimportedData(mediaKind.ToString()), JsonOptions.Web),
            ApplicableFixes = UnimportedFixes,
            SubjectKey = LibraryRootAvailability.SubjectKey(path),
        };
    }

    /// <summary>
    /// Re-validates a file the scan refused. The issue closes once the file is readable, gone, imported (its row is then
    /// probed like any other), or no longer something a scan would try: outside every library folder, or left out by the
    /// folder's media types, the exclude patterns or an ignore file. It stays as recorded while its folder is unreachable
    /// or when the validator itself fails, which says nothing about the file. It also stays while the scan remembers
    /// refusing the file as it is now, even if validation passes, because the scan will not import it. A remembered
    /// truncation that the container check no longer finds does not count, because the scan tries that file again.
    /// </summary>
    private async Task<HealthFinding?> ProbeUnimportedAsync(HealthCheckContext context, FileHealthIssue issue, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(issue.Path) || context.Roots.RootFor(issue.Path) is null) return null;
        if (context.Roots.UnreachableFolderFor(issue.Path) is not null)
            return new HealthFinding(issue.EntityKind, 0, 0, issue.Code, issue.Path, issue.Detail, issue.DataJson, issue.ApplicableFixes, issue.SubjectKey);
        var config = context.Services.GetService<CoveConfiguration>() ?? new CoveConfiguration();
        if (!ScanDiscoveryService.WouldScan(config, issue.Path)) return null;
        if (await context.Db.Set<BaseFileEntity>().AsNoTracking().AnyAsync(file => file.Path == issue.Path, ct)) return null;
        var nativePath = FilesystemPaths.ToNativePath(issue.Path);
        var info = new FileInfo(nativePath);
        if (!info.Exists) return null;
        var kind = ReadMediaKind(issue.DataJson) ?? ScanMediaKind.Video;
        var validation = await validator.ValidateAsync(nativePath, info.Length, info.LastWriteTimeUtc, kind, ct);
        // Validation does not read everything importing does: an archive can list its images and still fail when they are
        // extracted. While the scan remembers refusing this very file, it stays out of the library, so the issue stays too,
        // unless the scan would try the file again because its container check now accepts it.
        if (validation.Status == ScanFileValidationStatus.Ready
            && await context.Db.ScanRejectedFiles.AsNoTracking().FirstOrDefaultAsync(file => file.Path == issue.Path, ct) is { } rejection
            && ScanRejectedFileIndex.IsSameFile(rejection, info.Length, info.LastWriteTimeUtc)
            && await ScanRejectedFileIndex.StillStandsAsync(rejection, nativePath, ct))
        {
            return new HealthFinding(issue.EntityKind, 0, 0, issue.Code, issue.Path, issue.Detail, issue.DataJson, issue.ApplicableFixes, issue.SubjectKey);
        }

        return validation.Status switch
        {
            ScanFileValidationStatus.Ready or ScanFileValidationStatus.Deferred => null,
            ScanFileValidationStatus.Invalid => DescribeUnimported(issue.Path, kind, validation),
            _ => new HealthFinding(issue.EntityKind, 0, 0, issue.Code, issue.Path, issue.Detail, issue.DataJson, issue.ApplicableFixes, issue.SubjectKey),
        };
    }

    internal static ScanMediaKind? ReadMediaKind(string? dataJson)
    {
        if (string.IsNullOrWhiteSpace(dataJson)) return null;
        try
        {
            var data = JsonSerializer.Deserialize<UnimportedData>(dataJson, JsonOptions.Web);
            return Enum.TryParse<ScanMediaKind>(data?.MediaKind, ignoreCase: true, out var kind) ? kind : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    public async Task<HealthFinding?> ReprobeAsync(HealthCheckContext context, FileHealthIssue issue, CancellationToken ct)
    {
        if (issue.EntityKind == HealthEntityKinds.Unimported) return await ProbeUnimportedAsync(context, issue, ct);
        var candidate = await LoadCandidateAsync(context.Db, issue.FileId, ct);
        if (candidate is null) return null;
        // The file cannot be probed while its library folder is unreachable, so the issue stays as recorded.
        if (context.Roots.UnreachableFolderFor(candidate.Path) is not null)
            return Keep(issue);
        var outcome = await ProbeAsync(candidate, ct, issue);
        if (outcome.Probe is not null) await RememberAsync(context.Db, [outcome.Probe], ct);
        return outcome.Finding;
    }
}
