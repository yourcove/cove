using Cove.Core.Common;
using Cove.Core.Entities;
using Cove.Core.Services;
using Microsoft.Extensions.Caching.Memory;

namespace Cove.Api.Services;

/// <summary>How one sampled stretch of two files compares on a shared clock.</summary>
public enum TimelineProbeOutcome
{
    /// <summary>The frames match at the same timestamps and visibly stop matching when shifted.</summary>
    Aligned,
    /// <summary>The frames match clearly better at another offset than at the same timestamps.</summary>
    Misaligned,
    /// <summary>Too static, too dark, too different or too short to tell a shift from no shift.</summary>
    Inconclusive,
}

/// <summary>What the sampled stretches together say about two files' timelines.</summary>
public enum TimelineVerdict
{
    /// <summary>At least two stretches line up at the same timestamps and none disagrees.</summary>
    Confirmed,
    /// <summary>At least one stretch matches better at another offset: the footage has moved.</summary>
    Misaligned,
    /// <summary>The frames could not be read or compared clearly enough to say either way.</summary>
    Undetermined,
}

/// <summary>
/// Checks that two files whose pHashes and durations match also share a timeline. The video pHash
/// samples 25 tiny frames from 5% to 95% of the running time, so it can miss a trimmed intro or a
/// shift of a fraction of a second, and the duration tolerance lets a second of either through. This
/// reads a few short stretches of both files at the same timestamps and looks for the offset at which
/// they match best. It sees a shift that reaches the sampled stretches, at 25%, 50% and 75% of the
/// running time; a cut after the last stretch goes unnoticed, as it does for the pHash.
/// </summary>
public static class VideoTimelineCheck
{
    /// <summary>
    /// Seconds between samples. Footage clearly offset by a step or more is refused; the check confirms the
    /// timelines agree to within about half a step.
    /// </summary>
    public const double Step = .2;
    /// <summary>Half the length of each stretch read from the current primary file.</summary>
    public const double HalfWindowSeconds = 3;
    /// <summary>The largest shift searched for.</summary>
    public const double SearchRadiusSeconds = 2;

    private static readonly double[] ProbePositions = [.25, .5, .75];
    private const double MatchLimit = .08;
    private const double DistinctOffsetSeconds = .6;
    /// <summary>How much worse matches this far away must be for a dip in the costs to mean anything.</summary>
    private const double DistinctCostRatio = 1.2;
    private const int MinimumComparedSamples = 10;
    private const int RequiredAlignedProbes = 2;

    public sealed record Probe(AlignedRange Source, AlignedRange Target);

    /// <summary>
    /// One stretch per probe position: the source stretch, and the target stretch widened by the search
    /// radius so that shifted matches are visible. The target stretch starts a whole number of steps
    /// before the source stretch, so both are sampled on the same clock. Positions that clamp to the
    /// same stretch of a short file are read once; files too short to sample get no probes.
    /// </summary>
    public static List<Probe> PlanProbes(double sourceDuration, double targetDuration)
    {
        if (!double.IsFinite(sourceDuration) || !double.IsFinite(targetDuration) || sourceDuration <= 0 || targetDuration <= 0) return [];
        var shared = Math.Min(sourceDuration, targetDuration);
        var radiusSteps = (int)Math.Round(SearchRadiusSeconds / Step);
        var probes = new List<Probe>();
        foreach (var position in ProbePositions)
        {
            var center = shared * position;
            var sourceStart = Math.Max(0, center - HalfWindowSeconds);
            var sourceEnd = Math.Min(shared, center + HalfWindowSeconds);
            if (sourceEnd - sourceStart < MinimumComparedSamples * Step) continue;
            var leadSteps = Math.Min(radiusSteps, (int)Math.Floor(sourceStart / Step + 1e-9));
            var targetStart = Math.Round(sourceStart - leadSteps * Step, 6);
            var targetEnd = Math.Min(targetDuration, sourceEnd + SearchRadiusSeconds);
            var probe = new Probe(new(sourceStart, sourceEnd), new(targetStart, targetEnd));
            if (!probes.Contains(probe)) probes.Add(probe);
        }
        return probes;
    }

    /// <summary>
    /// Any stretch that matches clearly better elsewhere means the footage moved. Otherwise two stretches
    /// that line up confirm the timeline, and anything less leaves it undetermined. A shallow dip away
    /// from zero is not treated as a shift: a low-bitrate encode of slow motion lags behind its source
    /// by a frame or two in exactly that way, and refusing it would block the most common replacement.
    /// </summary>
    public static TimelineVerdict Decide(IEnumerable<TimelineProbeOutcome> outcomes)
    {
        var list = outcomes.ToList();
        if (list.Contains(TimelineProbeOutcome.Misaligned)) return TimelineVerdict.Misaligned;
        return list.Count(outcome => outcome == TimelineProbeOutcome.Aligned) >= RequiredAlignedProbes
            ? TimelineVerdict.Confirmed
            : TimelineVerdict.Undetermined;
    }

    /// <summary>Compares one source stretch with the wider target stretch read around it.</summary>
    public static TimelineProbeOutcome Evaluate(IReadOnlyList<AlignmentSample> source, IReadOnlyList<AlignmentSample> target)
    {
        var radiusSteps = (int)Math.Round(SearchRadiusSeconds / Step);
        var costs = new Dictionary<int, double>();
        for (var shift = -radiusSteps; shift <= radiusSteps; shift++)
        {
            if (Cost(source, target, shift * Step) is { } cost) costs[shift] = cost;
        }
        if (!costs.TryGetValue(0, out var unshifted)) return TimelineProbeOutcome.Inconclusive;

        // Footage that matches clearly better a step or more away has moved, whether or not it also
        // looks similar in place.
        var best = costs.MinBy(pair => pair.Value);
        if (best.Key != 0 && best.Value < unshifted * .8) return TimelineProbeOutcome.Misaligned;
        // Cropped, graded or badly degraded copies may never match closely; that says nothing either way.
        if (unshifted > MatchLimit) return TimelineProbeOutcome.Inconclusive;

        // A shift must be visible for "no shift" to mean anything: a still or fading shot matches at
        // every offset, so it cannot vouch for the timeline.
        return best.Key == 0 && StandsOut(costs, 0, unshifted)
            ? TimelineProbeOutcome.Aligned
            : TimelineProbeOutcome.Inconclusive;
    }

    /// <summary>True when every shift at least <see cref="DistinctOffsetSeconds"/> away matches clearly worse.</summary>
    private static bool StandsOut(Dictionary<int, double> costs, int at, double cost)
    {
        var distant = costs.Where(pair => Math.Abs((pair.Key - at) * Step) >= DistinctOffsetSeconds - 1e-9).Select(pair => pair.Value).ToList();
        return distant.Count > 0 && distant.Min() >= Math.Max(cost * DistinctCostRatio, cost + .0005);
    }

    /// <summary>Mean visual distance between source samples and the target samples <paramref name="offset"/> later.</summary>
    private static double? Cost(IReadOnlyList<AlignmentSample> source, IReadOnlyList<AlignmentSample> target, double offset)
    {
        double total = 0;
        var compared = 0;
        foreach (var sample in source)
        {
            if (sample.Contrast < 8 || string.IsNullOrEmpty(sample.Descriptor)) continue;
            var wanted = sample.TimeSec + offset;
            AlignmentSample? match = null;
            var closest = double.PositiveInfinity;
            foreach (var candidate in target)
            {
                var gap = Math.Abs(candidate.TimeSec - wanted);
                if (gap < closest) { closest = gap; match = candidate; }
            }
            if (match is null || closest > Step / 4 || match.Contrast < 8 || string.IsNullOrEmpty(match.Descriptor)) continue;
            var a = Convert.FromBase64String(sample.Descriptor);
            var b = Convert.FromBase64String(match.Descriptor);
            if (a.Length != b.Length || a.Length == 0) continue;
            double squared = 0;
            for (var index = 0; index < a.Length; index++) { var difference = a[index] - b[index]; squared += difference * difference; }
            total += Math.Sqrt(squared / a.Length) / 255;
            compared++;
        }
        return compared >= MinimumComparedSamples ? total / compared : null;
    }
}

/// <summary>
/// Runs <see cref="VideoTimelineCheck"/> on two files and remembers a verdict reached from their frames
/// for an hour, so the apply step after an assessment does not decode the files again.
/// </summary>
public sealed class VideoTimelineConfirmation(VideoAlignmentExtractor extractor, IMemoryCache cache, ILogger<VideoTimelineConfirmation> logger)
{
    private sealed record CacheKey(int SourceId, long SourceSize, DateTime SourceModTime, double SourceDuration,
        int TargetId, long TargetSize, DateTime TargetModTime, double TargetDuration);

    public async Task<TimelineVerdict> CheckAsync(VideoFile source, VideoFile target, CancellationToken ct)
    {
        var key = new CacheKey(source.Id, source.Size, source.ModTime, source.Duration, target.Id, target.Size, target.ModTime, target.Duration);
        if (cache.TryGetValue(key, out TimelineVerdict cached)) return cached;

        var sourcePath = FilesystemPaths.ToNativePath(source.Path);
        var targetPath = FilesystemPaths.ToNativePath(target.Path);
        var probes = VideoTimelineCheck.PlanProbes(source.Duration, target.Duration);
        if (probes.Count == 0 || !File.Exists(sourcePath) || !File.Exists(targetPath)) return TimelineVerdict.Undetermined;

        var outcomes = new List<TimelineProbeOutcome>();
        foreach (var probe in probes)
        {
            if (await SampleAsync(sourcePath, targetPath, probe, source.Id, target.Id, ct) is not { } samples)
                return TimelineVerdict.Undetermined; // Not cached: a missing FFmpeg or a busy disk says nothing about the files.
            var outcome = VideoTimelineCheck.Evaluate(samples.Source, samples.Target);
            outcomes.Add(outcome);
            if (outcome == TimelineProbeOutcome.Misaligned) break;
        }

        var verdict = VideoTimelineCheck.Decide(outcomes);
        logger.LogInformation("Timeline check for files {SourceFileId} and {TargetFileId}: {Outcomes} → {Verdict}",
            source.Id, target.Id, string.Join(", ", outcomes), verdict);
        cache.Set(key, verdict, TimeSpan.FromHours(1));
        return verdict;
    }

    private async Task<(List<AlignmentSample> Source, List<AlignmentSample> Target)?> SampleAsync(
        string sourcePath, string targetPath, VideoTimelineCheck.Probe probe, int sourceId, int targetId, CancellationToken ct)
    {
        // A failure or timeout on one side stops the other instead of letting it run to its own timeout.
        using var pair = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var sourceSamples = extractor.ExtractRangeAsync(sourcePath, probe.Source, VideoTimelineCheck.Step, pair.Token);
        var targetSamples = extractor.ExtractRangeAsync(targetPath, probe.Target, VideoTimelineCheck.Step, pair.Token);
        try
        {
            var first = await Task.WhenAny(sourceSamples, targetSamples);
            if (!first.IsCompletedSuccessfully) await pair.CancelAsync();
            await Task.WhenAll(sourceSamples, targetSamples);
            return (await sourceSamples, await targetSamples);
        }
        catch (Exception) when (ct.IsCancellationRequested) { throw new OperationCanceledException(ct); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException
            or OperationCanceledException or System.ComponentModel.Win32Exception)
        {
            var failure = sourceSamples.Exception?.GetBaseException() ?? targetSamples.Exception?.GetBaseException() ?? ex;
            logger.LogWarning(failure, "Could not sample files {SourceFileId} and {TargetFileId} to check for a shared timeline", sourceId, targetId);
            return null;
        }
    }
}
