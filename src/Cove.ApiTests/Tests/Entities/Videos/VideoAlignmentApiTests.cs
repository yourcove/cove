using System.Diagnostics;
using System.Globalization;
using System.Net;
using Cove.Api.Controllers;
using Cove.ApiTests.Builders;
using Cove.ApiTests.Infrastructure;
using Cove.Core.DTOs;

namespace Cove.ApiTests.Tests.Entities.Videos;

public sealed class VideoAlignmentApiTests(ITestOutputHelper output, CoveApiTestFixture fixture) : ApiTest(output, fixture)
{
    // Large, slowly changing shapes: a fraction of a second barely moves the pHash, but sampled frames show it.
    private const string SlowPattern = "mandelbrot=size=160x90:rate=25";

    [Fact]
    [CoversEndpoint("GET", "/api/videos/{videoId:int}/alignments")]
    [CoversEndpoint("POST", "/api/videos/{videoId:int}/alignments/assess")]
    [CoversEndpoint("POST", "/api/videos/{videoId:int}/alignments/analyze")]
    [CoversEndpoint("POST", "/api/videos/{videoId:int}/alignments/preview")]
    [CoversEndpoint("POST", "/api/videos/{videoId:int}/alignments/apply")]
    public async Task GivenEquivalentFiles_WhenPrimaryChanges_ThenNoAlignmentStateIsPersisted()
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = AsUser();
        var ffmpeg = (await owner.GetFfmpegCapabilitiesAsync(ct)).FfmpegPath!;
        var sourcePath = await CreateTestPatternVideoAsync(ffmpeg, AsTestFileSystem().LibraryPath, "primary-source.mp4", 18, ct);
        var targetPath = await CreateTestPatternVideoAsync(ffmpeg, AsTestFileSystem().LibraryPath, "primary-target.mp4", 32, ct);
        var source = await owner.CreateVideoFromFileAsync(sourcePath, ct);
        var target = await owner.CreateVideoFromFileAsync(targetPath, ct);
        await owner.MergeVideosAsync(source, ct, target);
        var merged = await owner.GetVideoByIdAsync(source.Id, ct);
        var sourceFileId = merged.PrimaryFileId!.Value;
        var targetFileId = merged.Files.Single(file => file.Id != sourceFileId).Id;
        var child = await owner.CreateVideoAsync(new VideoBuilder().WithTitle("Timed child").Build() with
        { ParentVideoId = source.Id, ClipStartSec = 2, ClipEndSec = 5 }, ct);

        var assessment = await owner.AssessVideoAlignmentAsync(source.Id, targetFileId, ct);
        assessment.GetProperty("equivalent").GetBoolean().Should().BeTrue();
        assessment.GetProperty("dependencyCount").GetInt32().Should().Be(1);
        var analysis = await owner.AnalyzeVideoAlignmentAsync(source.Id, new AnalyzeVideoAlignment(sourceFileId, targetFileId), ct);
        analysis.TryGetProperty("source", out _).Should().BeFalse();
        analysis.TryGetProperty("target", out _).Should().BeFalse();
        var anchors = analysis.GetProperty("anchors").EnumerateArray()
            .Select(anchor => new Cove.Core.Services.AlignmentAnchor(anchor.GetProperty("sourceSec").GetDouble(), anchor.GetProperty("targetSec").GetDouble(), anchor.GetProperty("section").GetInt32()))
            .ToList();
        anchors.Should().HaveCountGreaterThanOrEqualTo(2);
        var sourceDuration = merged.Files.Single(file => file.Id == sourceFileId).Duration;
        var targetDuration = merged.Files.Single(file => file.Id == targetFileId).Duration;
        var preview = await owner.PreviewVideoAlignmentAsync(source.Id, new ReviewVideoAlignment(sourceFileId, targetFileId, sourceDuration, targetDuration, anchors), ct);
        var comparison = preview.GetProperty("comparisons").EnumerateArray().Should().ContainSingle().Which;
        comparison.GetProperty("kind").GetString().Should().Be("clip");
        comparison.GetProperty("sourceThumbnail").GetString().Should().NotBeNullOrWhiteSpace();
        comparison.GetProperty("targetThumbnail").GetString().Should().NotBeNullOrWhiteSpace();
        await owner.ApplyVideoAlignmentAsync(source.Id, new VideoSetPrimaryFileDto(targetFileId, ExpectedPrimaryFileId: sourceFileId), ct);

        var updated = await owner.GetVideoByIdAsync(source.Id, ct);
        updated.PrimaryFileId.Should().Be(targetFileId);
        updated.Files.Select(file => file.Id).Should().Equal(targetFileId, sourceFileId);
        var updatedChild = await owner.GetVideoByIdAsync(child.Id, ct);
        updatedChild.ClipStartSec.Should().Be(2);
        updatedChild.Files.Select(file => file.Id).Should().Equal(targetFileId, sourceFileId);
        var state = await owner.GetVideoAlignmentsAsync(source.Id, ct);
        state.TryGetProperty("reviews", out _).Should().BeFalse();
        state.TryGetProperty("references", out _).Should().BeFalse();
        await owner.AssertResponseAsync(HttpMethod.Post, $"/api/videos/{source.Id}/alignments/apply", HttpStatusCode.Conflict,
            new VideoSetPrimaryFileDto(sourceFileId, ExpectedPrimaryFileId: sourceFileId), ct);
        await AsAnonymous().AssertResponseAsync($"/api/videos/{source.Id}/alignments", HttpStatusCode.Unauthorized, ct);
    }

    [Fact]
    [CoversEndpoint("POST", "/api/videos/{videoId:int}/alignments/assess")]
    [CoversEndpoint("POST", "/api/videos/{videoId:int}/alignments/apply")]
    public async Task GivenByteIdenticalCopy_WhenPrimaryChanges_ThenTimestampsAreKeptWithoutComputingPhashes()
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = AsUser();
        var ffmpeg = (await owner.GetFfmpegCapabilitiesAsync(ct)).FfmpegPath!;
        var library = AsTestFileSystem().LibraryPath;
        var sourcePath = await CreateTestPatternVideoAsync(ffmpeg, library, "identical-source.mp4", 18, ct);
        var copyPath = Path.Combine(library, "identical-copy.mp4");
        File.Copy(sourcePath, copyPath);
        File.SetLastWriteTimeUtc(copyPath, DateTime.UtcNow.AddMinutes(-1));
        var (video, sourceFileId, copyFileId) = await CreateTwoFileVideoAsync(owner, sourcePath, copyPath, ct);
        var child = await owner.CreateVideoAsync(new VideoBuilder().WithTitle("Timed child").Build() with
        { ParentVideoId = video.Id, ClipStartSec = 2, ClipEndSec = 5 }, ct);

        var assessment = await owner.AssessVideoAlignmentAsync(video.Id, copyFileId, ct);
        await owner.ApplyVideoAlignmentAsync(video.Id, new VideoSetPrimaryFileDto(copyFileId, ExpectedPrimaryFileId: sourceFileId), ct);

        assessment.GetProperty("match").GetString().Should().Be("identical");
        assessment.GetProperty("equivalent").GetBoolean().Should().BeTrue();
        var updated = await owner.GetVideoByIdAsync(video.Id, ct);
        updated.PrimaryFileId.Should().Be(copyFileId);
        updated.Files.SelectMany(file => file.Fingerprints).Should().NotContain(fingerprint => fingerprint.Type == "phash");
        (await owner.GetVideoByIdAsync(child.Id, ct)).ClipStartSec.Should().Be(2);
    }

    [Fact]
    [CoversEndpoint("POST", "/api/videos/{videoId:int}/alignments/assess")]
    [CoversEndpoint("POST", "/api/videos/{videoId:int}/alignments/apply")]
    public async Task GivenReencodeAndShiftedCopyWithMatchingPhashes_WhenPrimaryChangesDirectly_ThenOnlyTheReencodeKeepsTimestamps()
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = AsUser();
        var ffmpeg = (await owner.GetFfmpegCapabilitiesAsync(ct)).FfmpegPath!;
        var library = AsTestFileSystem().LibraryPath;
        var sourcePath = await CreateTestPatternVideoAsync(ffmpeg, library, "timeline-source.mp4", 18, ct, SlowPattern, duration: 30);
        var reencodePath = await CreateTestPatternVideoAsync(ffmpeg, library, "timeline-reencode.mp4", 26, ct, SlowPattern, duration: 30);
        // The same footage starting 0.4 seconds later, with the same running time: the pHash still matches.
        var shiftedPath = await CreateTestPatternVideoAsync(ffmpeg, library, "timeline-shifted.mp4", 18, ct, SlowPattern, duration: 30, startOffset: .4);
        var (video, sourceFileId, otherFileIds) = await CreateMultiFileVideoAsync(owner, sourcePath, [reencodePath, shiftedPath], ct);
        var (reencodeFileId, shiftedFileId) = (otherFileIds[0], otherFileIds[1]);
        var child = await owner.CreateVideoAsync(new VideoBuilder().WithTitle("Timed child").Build() with
        { ParentVideoId = video.Id, ClipStartSec = 10, ClipEndSec = 14 }, ct);

        var shifted = await owner.AssessVideoAlignmentAsync(video.Id, shiftedFileId, ct);
        shifted.GetProperty("match").GetString().Should().Be("misaligned");
        shifted.GetProperty("equivalent").GetBoolean().Should().BeFalse();
        await owner.AssertResponseAsync(HttpMethod.Post, $"/api/videos/{video.Id}/alignments/apply", HttpStatusCode.Conflict,
            new VideoSetPrimaryFileDto(shiftedFileId, ExpectedPrimaryFileId: sourceFileId), ct);

        var reencode = await owner.AssessVideoAlignmentAsync(video.Id, reencodeFileId, ct);
        reencode.GetProperty("match").GetString().Should().Be("timeline");
        reencode.GetProperty("equivalent").GetBoolean().Should().BeTrue();
        await owner.ApplyVideoAlignmentAsync(video.Id, new VideoSetPrimaryFileDto(reencodeFileId, ExpectedPrimaryFileId: sourceFileId), ct);

        (await owner.GetVideoByIdAsync(video.Id, ct)).PrimaryFileId.Should().Be(reencodeFileId);
        (await owner.GetVideoByIdAsync(child.Id, ct)).ClipStartSec.Should().Be(10);
    }

    private static async Task<(Cove.Core.DTOs.VideoDto Video, int PrimaryFileId, int OtherFileId)> CreateTwoFileVideoAsync(
        CoveClient owner, string primaryPath, string otherPath, CancellationToken ct)
    {
        var (video, primaryFileId, otherFileIds) = await CreateMultiFileVideoAsync(owner, primaryPath, [otherPath], ct);
        return (video, primaryFileId, otherFileIds[0]);
    }

    /// <summary>Imports each file as a video and merges them into the first, whose file stays primary.</summary>
    private static async Task<(Cove.Core.DTOs.VideoDto Video, int PrimaryFileId, int[] OtherFileIds)> CreateMultiFileVideoAsync(
        CoveClient owner, string primaryPath, string[] otherPaths, CancellationToken ct)
    {
        var primary = await owner.CreateVideoFromFileAsync(primaryPath, ct);
        var others = new List<Cove.Core.DTOs.VideoDto>();
        foreach (var path in otherPaths) others.Add(await owner.CreateVideoFromFileAsync(path, ct));
        await owner.MergeVideosAsync(primary, ct, [.. others]);
        var merged = await owner.GetVideoByIdAsync(primary.Id, ct);
        var otherFileIds = otherPaths.Select(path => merged.Files.Single(file => file.Basename == Path.GetFileName(path)).Id).ToArray();
        return (merged, merged.PrimaryFileId!.Value, otherFileIds);
    }

    private static async Task<string> CreateTestPatternVideoAsync(string ffmpegPath, string directory, string fileName, int crf, CancellationToken cancellationToken,
        string pattern = "testsrc2=size=160x90:rate=2", double duration = 12, double startOffset = 0)
    {
        var path = Path.Combine(directory, fileName);
        var startInfo = new ProcessStartInfo { FileName = ffmpegPath, RedirectStandardError = true, UseShellExecute = false, CreateNoWindow = true };
        if (OperatingSystem.IsLinux())
        {
            var ffmpegDirectory = Path.GetDirectoryName(ffmpegPath)!;
            startInfo.Environment.TryGetValue("LD_LIBRARY_PATH", out var inherited);
            startInfo.Environment["LD_LIBRARY_PATH"] = string.IsNullOrWhiteSpace(inherited) ? ffmpegDirectory : $"{ffmpegDirectory}{Path.PathSeparator}{inherited}";
        }
        string Number(double value) => value.ToString(CultureInfo.InvariantCulture);
        // The pattern never ends, so a start offset simply skips its opening; -t keeps the running time.
        string[] shift = startOffset > 0 ? ["-ss", Number(startOffset)] : [];
        foreach (var argument in new[] { "-nostdin", "-hide_banner", "-loglevel", "error", "-y", "-f", "lavfi", "-i", pattern }.Concat(shift).Concat(["-t", Number(duration)])
                     .Concat(["-threads", "1", "-c:v", "libx264", "-preset", "ultrafast", "-crf", crf.ToString(CultureInfo.InvariantCulture), "-pix_fmt", "yuv420p", "-movflags", "+faststart", "-an", path]))
            startInfo.ArgumentList.Add(argument);
        using var process = Process.Start(startInfo) ?? throw new InvalidOperationException("FFmpeg could not be started.");
        var error = process.StandardError.ReadToEndAsync(cancellationToken);
        await process.WaitForExitAsync(cancellationToken);
        if (process.ExitCode != 0) throw new InvalidOperationException(await error);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-1));
        return path;
    }
}
