using Cove.Api.Services;
using Cove.Core.Services;

namespace Cove.Tests;

/// <summary>
/// The check that runs before a pHash-equivalent file replaces the primary of a video with timed
/// content: it must accept a re-encode on the same clock, refuse footage that has moved by a step or
/// more, and say "cannot tell" rather than guess on footage that does not change.
/// </summary>
public class VideoTimelineCheckTests
{
    private const double Center = 60;

    [Theory]
    [InlineData(0)]
    [InlineData(.04)]
    public void AReencodeOnTheSameClockIsAligned(double frameJitterSeconds)
    {
        var (source, target) = ProbeSamples(shiftSeconds: frameJitterSeconds);
        Assert.Equal(TimelineProbeOutcome.Aligned, VideoTimelineCheck.Evaluate(source, target));
    }

    [Theory]
    [InlineData(.2)]
    [InlineData(.3)]
    [InlineData(.4)]
    [InlineData(-.5)]
    [InlineData(1)]
    [InlineData(2)]
    public void FootageClearlyShiftedByAStepOrMoreIsMisaligned(double shiftSeconds)
    {
        var (source, target) = ProbeSamples(shiftSeconds);
        Assert.Equal(TimelineProbeOutcome.Misaligned, VideoTimelineCheck.Evaluate(source, target));
    }

    [Fact]
    public void FootageThatMatchesNowhereNearbyIsInconclusive()
    {
        var (source, target) = ProbeSamples(shiftSeconds: 9);
        Assert.Equal(TimelineProbeOutcome.Inconclusive, VideoTimelineCheck.Evaluate(source, target));
    }

    [Fact]
    public void AStillShotWithEncodingNoiseCannotVouchForTheTimeline()
    {
        var source = Range(Center - 3, Center + 3).Select(time => Frame(time, Center, noiseSeed: 1)).ToList();
        var target = Range(Center - 5, Center + 5).Select(time => Frame(time, Center, noiseSeed: 2)).ToList();
        Assert.Equal(TimelineProbeOutcome.Inconclusive, VideoTimelineCheck.Evaluate(source, target));
    }

    [Fact]
    public void BlankFramesAreInconclusive()
    {
        var (source, target) = ProbeSamples(shiftSeconds: 0);
        Assert.Equal(TimelineProbeOutcome.Inconclusive, VideoTimelineCheck.Evaluate(
            source.Select(sample => sample with { Contrast = 0 }).ToList(), target));
    }

    [Fact]
    public void AnyMisalignedStretchOutweighsAlignedOnesAndTwoAlignedStretchesConfirm()
    {
        const TimelineProbeOutcome aligned = TimelineProbeOutcome.Aligned, unclear = TimelineProbeOutcome.Inconclusive;
        Assert.Equal(TimelineVerdict.Confirmed, VideoTimelineCheck.Decide([aligned, unclear, aligned]));
        Assert.Equal(TimelineVerdict.Misaligned, VideoTimelineCheck.Decide([aligned, aligned, TimelineProbeOutcome.Misaligned]));
        Assert.Equal(TimelineVerdict.Undetermined, VideoTimelineCheck.Decide([aligned, unclear, unclear]));
        Assert.Equal(TimelineVerdict.Undetermined, VideoTimelineCheck.Decide([]));
    }

    /// <summary>
    /// In footage where little moves, a sub-step shift shows only as a shallow dip, which a low-bitrate
    /// encode of slow motion also produces at the same timestamps. Neither is confirmed, and neither is
    /// refused: both keep their timestamps with the dialog's warning.
    /// </summary>
    [Theory]
    [InlineData(.3)]
    [InlineData(-.3)]
    [InlineData(0)]
    public void InFootageWhereLittleMovesAShallowDipIsNeitherConfirmedNorRefused(double shiftSeconds)
    {
        var outcomes = new[] { 40d, 60, 80 }.Select(center =>
        {
            var (source, target) = ProbeSamples(shiftSeconds, center, lowMotion: true);
            return VideoTimelineCheck.Evaluate(source, target);
        }).ToList();
        var verdict = VideoTimelineCheck.Decide(outcomes);
        Assert.NotEqual(TimelineVerdict.Misaligned, verdict);
        if (shiftSeconds != 0) Assert.Equal(TimelineVerdict.Undetermined, verdict);
    }

    [Fact]
    public void StillShotsWithEncodingNoiseAreNeverCalledMisaligned()
    {
        var outcomes = new[] { 40d, 60, 80 }.Select(center =>
        {
            var source = Range(center - 3, center + 3).Select(time => Frame(time, center, noiseSeed: 1)).ToList();
            var target = Range(center - 5, center + 5).Select(time => Frame(time, center, noiseSeed: 2)).ToList();
            return VideoTimelineCheck.Evaluate(source, target);
        }).ToList();
        Assert.Equal(TimelineVerdict.Undetermined, VideoTimelineCheck.Decide(outcomes));
    }

    [Fact]
    public void ProbesWidenTheReplacementByTheSearchRadiusOnTheSameClock()
    {
        var probes = VideoTimelineCheck.PlanProbes(600, 600.5);
        Assert.Equal([150d, 300d, 450d], probes.Select(probe => (probe.Source.StartSec + probe.Source.EndSec) / 2));
        Assert.All(probes, probe =>
        {
            Assert.Equal(VideoTimelineCheck.HalfWindowSeconds * 2, probe.Source.EndSec - probe.Source.StartSec, 6);
            Assert.Equal(probe.Source.StartSec - VideoTimelineCheck.SearchRadiusSeconds, probe.Target.StartSec, 6);
            Assert.Equal(probe.Source.EndSec + VideoTimelineCheck.SearchRadiusSeconds, probe.Target.EndSec, 6);
        });
    }

    [Theory]
    [InlineData(6.5)]
    [InlineData(12.5)]
    [InlineData(17)]
    public void ProbesOfShortFilesStayInsideBothFilesAndOnTheSourceClock(double duration)
    {
        var probes = VideoTimelineCheck.PlanProbes(duration, duration);
        Assert.NotEmpty(probes);
        Assert.Equal(probes.Count, probes.Distinct().Count());
        Assert.All(probes, probe =>
        {
            Assert.InRange(probe.Source.StartSec, 0, duration);
            Assert.InRange(probe.Target.StartSec, 0, probe.Source.StartSec);
            Assert.True(probe.Source.EndSec <= duration && probe.Target.EndSec <= duration);
            var lead = (probe.Source.StartSec - probe.Target.StartSec) / VideoTimelineCheck.Step;
            Assert.Equal(Math.Round(lead), lead, 6);
        });
    }

    [Fact]
    public void FilesTooShortToSampleGetNoProbesAndTinyFilesAreSampledOnce()
    {
        Assert.Single(VideoTimelineCheck.PlanProbes(3, 3));
        Assert.Empty(VideoTimelineCheck.PlanProbes(1, 1));
        Assert.Empty(VideoTimelineCheck.PlanProbes(0, 60));
        Assert.Empty(VideoTimelineCheck.PlanProbes(double.NaN, 60));
    }

    /// <summary>
    /// A stretch of the current file and the wider stretch of the replacement read around it. The
    /// replacement shows the current file's footage from <paramref name="shiftSeconds"/> earlier, with
    /// a little encoding noise, so a positive shift is an added intro.
    /// </summary>
    private static (List<AlignmentSample> Source, List<AlignmentSample> Target) ProbeSamples(double shiftSeconds, double center = Center, bool lowMotion = false)
    {
        var source = Range(center - 3, center + 3).Select(time => Frame(time, time, noiseSeed: lowMotion ? 3 : null, lowMotion)).ToList();
        var target = Range(center - 5, center + 5).Select(time => Frame(time, time - shiftSeconds, noiseSeed: 1, lowMotion)).ToList();
        return (source, target);
    }

    /// <summary>
    /// One sampled frame. Low-motion footage is a still, grainy picture in which only two of the 144
    /// cells change, so a shift shows only as a shallow dip in the costs.
    /// </summary>
    private static AlignmentSample Frame(double sampledAt, double contentTime, int? noiseSeed, bool lowMotion = false)
    {
        var bytes = lowMotion ? LowMotionFootage(contentTime) : Footage(contentTime);
        var grain = lowMotion ? 8 : 4;
        if (noiseSeed is { } seed)
        {
            var noise = new Random(seed * 100_003 + (int)Math.Round(sampledAt / VideoTimelineCheck.Step));
            for (var index = 0; index < bytes.Length; index++)
                bytes[index] = (byte)Math.Clamp(bytes[index] + noise.Next(-grain, grain + 1), 0, 255);
        }
        return new(sampledAt, 0, 40, "", Convert.ToBase64String(bytes));
    }

    private static byte[] LowMotionFootage(double time)
    {
        var bytes = Keyframe(-1);
        var moving = Footage(time);
        bytes[40] = moving[40];
        bytes[41] = moving[41];
        return bytes;
    }

    /// <summary>
    /// Footage that changes smoothly and never repeats: each cell blends between random keyframes one
    /// second apart, so nearby moments look alike and distant ones do not, as in real video.
    /// </summary>
    private static byte[] Footage(double time)
    {
        var second = (int)Math.Floor(time);
        var blend = time - second;
        var from = Keyframe(second);
        var to = Keyframe(second + 1);
        var bytes = new byte[from.Length];
        for (var index = 0; index < bytes.Length; index++)
            bytes[index] = (byte)Math.Round(from[index] + (to[index] - from[index]) * blend);
        return bytes;
    }

    private static byte[] Keyframe(int second)
    {
        var bytes = new byte[144];
        new Random(second).NextBytes(bytes);
        return bytes;
    }

    private static IEnumerable<double> Range(double start, double end)
    {
        for (var index = 0; start + index * VideoTimelineCheck.Step < end - 1e-9; index++)
            yield return Math.Round(start + index * VideoTimelineCheck.Step, 6);
    }
}
