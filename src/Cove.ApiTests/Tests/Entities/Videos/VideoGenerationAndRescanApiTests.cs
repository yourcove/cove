using Cove.ApiTests.Infrastructure;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities.Auth;
using Cove.Core.Interfaces;

namespace Cove.ApiTests.Tests.Entities.Videos;

public sealed class VideoGenerationAndRescanApiTests(
    ITestOutputHelper output,
    CoveApiTestFixture fixture) : ApiTest(output, fixture)
{
    [Fact]
    [CoversEndpoint("POST", "/api/videos/{id:int}/generate-screenshot")]
    [CoversEndpoint("POST", "/api/videos/{id:int}/cover/from-frame")]
    [CoversEndpoint("POST", "/api/videos/{id:int}/rescan")]
    public async Task GivenDecodableVideo_WhenFramesAndRescanAreRequested_ThenGeneratedCoverAndFileMetricsPersist()
    {
        var ffmpegCapabilities = await AsUser().GetFfmpegCapabilitiesAsync(TestContext.Current.CancellationToken);
        ffmpegCapabilities.FfmpegFound.Should().BeTrue();
        ffmpegCapabilities.FfmpegPath.Should().NotBeNullOrWhiteSpace();
        var ffmpegPath = ffmpegCapabilities.FfmpegPath!;
        var fileName = $"generated-video-{Guid.NewGuid():N}.mp4";
        var sourcePath = await AsTestFileSystem().CreateSyntheticVideoAsync(ffmpegPath, fileName, width: 160, height: 120, durationSeconds: 2, color: "red", cancellationToken: TestContext.Current.CancellationToken);
        var video = await AsUser(ApiTestUsers.Eva).CreateVideoFromFileAsync(sourcePath, TestContext.Current.CancellationToken);
        var originalFile = video.Files.Should().ContainSingle().Which;
        originalFile.Width.Should().Be(160);
        originalFile.Height.Should().Be(120);
        originalFile.Duration.Should().BeApproximately(2, 0.1);
        var metadataOnly = await AsUser().CreateVideoAsync($"Screenshot no-file {Guid.NewGuid():N}", TestContext.Current.CancellationToken);
        var missingId = int.MaxValue - video.Id;

        var viewerUsername = $"video-generation-viewer-{Guid.NewGuid():N}";
        await AsUser().CreateUserAsync(new CreateUserRequest(
            viewerUsername,
            ApiTestUsers.Password,
            Roles: [BuiltinRoles.Viewer]), TestContext.Current.CancellationToken);
        using var viewerSession = await AsUser().CreateAuthSessionAsync(viewerUsername, ApiTestUsers.Password, TestContext.Current.CancellationToken);
        var historyBeforeForbidden = (await AsUser().GetJobHistoryAsync(TestContext.Current.CancellationToken)).Select(job => job.Id).ToArray();
        var forbiddenScreenshot = () => viewerSession.Client.GenerateVideoScreenshotAsync(video.Id, 0.5);
        var forbiddenCover = () => viewerSession.Client.SetVideoCoverFromFrameAsync(video.Id, 0.5);
        var forbiddenRescan = () => viewerSession.Client.RescanVideoAsync(video.Id);
        await forbiddenScreenshot.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*returned 403 (Forbidden)*");
        await forbiddenCover.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*returned 403 (Forbidden)*");
        await forbiddenRescan.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*returned 403 (Forbidden)*");
        (await AsUser().GetJobHistoryAsync(TestContext.Current.CancellationToken)).Select(job => job.Id).Should().Equal(historyBeforeForbidden);
        (await AsUser().GetVideoByIdAsync(video.Id, TestContext.Current.CancellationToken)).ImagePath.Should().BeNull();

        var missingScreenshot = () => AsUser().GenerateVideoScreenshotAsync(missingId, 0.5);
        var missingCover = () => AsUser().SetVideoCoverFromFrameAsync(missingId, 0.5);
        var missingRescan = () => AsUser().RescanVideoAsync(missingId);
        var noFileRescan = () => AsUser().RescanVideoAsync(metadataOnly.Id);
        await missingScreenshot.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*returned 404 (NotFound)*");
        await missingCover.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*returned 404 (NotFound)*");
        await missingRescan.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*returned 404 (NotFound)*");
        await noFileRescan.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*returned 400 (BadRequest)*");
        (await AsUser().GetJobHistoryAsync(TestContext.Current.CancellationToken)).Select(job => job.Id).Should().Equal(historyBeforeForbidden);

        (await AsUser(ApiTestUsers.Eva).GenerateVideoScreenshotAsync(video.Id, 0.5, TestContext.Current.CancellationToken)).Success
            .Should().BeTrue();
        var generated = await AsUser().GetGeneratedVideoScreenshotAsync(video.Id, 0.5, TestContext.Current.CancellationToken);
        generated.MediaType.Should().Be("image/jpeg");
        generated.CacheControl.Should().Be("public, max-age=86400");
        generated.Bytes.Should().NotBeEmpty();
        ApiTestImages.Size(generated.Bytes).Should().Be((160, 120));

        (await AsUser(ApiTestUsers.Eva).SetVideoCoverFromFrameAsync(video.Id, 0.5, TestContext.Current.CancellationToken)).Success
            .Should().BeTrue();
        var covered = await AsUser().GetVideoByIdAsync(video.Id, TestContext.Current.CancellationToken);
        covered.ImagePath.Should().StartWith($"/api/videos/{video.Id}/image?max=1280&v=");
        var cover = await AsUser().GetGeneratedVideoScreenshotAsync(video.Id, seconds: null, cancellationToken: TestContext.Current.CancellationToken);
        var timestampedAfterCover = await AsUser().GetGeneratedVideoScreenshotAsync(video.Id, 0.5, TestContext.Current.CancellationToken);
        cover.MediaType.Should().Be("image/jpeg");
        cover.CacheControl.Should().Contain("no-cache");
        cover.Bytes.Should().Equal(timestampedAfterCover.Bytes);

        var originalSize = new FileInfo(sourcePath).Length;
        await AsTestFileSystem().CreateSyntheticVideoAsync(ffmpegPath, fileName, width: 320, height: 180, durationSeconds: 3, color: "blue", cancellationToken: TestContext.Current.CancellationToken);
        new FileInfo(sourcePath).Length.Should().NotBe(originalSize);
        var jobId = await AsUser(ApiTestUsers.Eva).RescanVideoAsync(video.Id, TestContext.Current.CancellationToken);
        var completed = await AsUser().WaitForTerminalJobAsync(jobId, TestContext.Current.CancellationToken);
        completed.Id.Should().Be(jobId);
        completed.Type.Should().Be("scan");
        completed.Status.Should().Be(JobStatus.Completed);
        completed.Error.Should().BeNull();

        var rescanned = await AsUser().GetVideoByIdAsync(video.Id, TestContext.Current.CancellationToken);
        var rescannedFile = rescanned.Files.Should().ContainSingle().Which;
        rescannedFile.Id.Should().Be(originalFile.Id);
        rescannedFile.Path.Should().Be(sourcePath);
        rescannedFile.Width.Should().Be(320);
        rescannedFile.Height.Should().Be(180);
        rescannedFile.Duration.Should().BeApproximately(3, 0.1);
        rescannedFile.Size.Should().Be(new FileInfo(sourcePath).Length).And.NotBe(originalFile.Size);
        rescanned.ImagePath.Should().Be(covered.ImagePath);
    }

    [Fact]
    [CoversEndpoint("GET", "/api/stream/video/{videoid:int}/transcode")]
    [CoversEndpoint("GET", "/api/stream/video/{videoid:int}/hls/{profile}.m3u8")]
    public async Task GivenDecodableVideo_WhenLiveTranscodeAndHlsAreRead_ThenEncodedMediaAndSegmentsAreReturned()
    {
        var ffmpegCapabilities = await AsUser().GetFfmpegCapabilitiesAsync(TestContext.Current.CancellationToken);
        ffmpegCapabilities.FfmpegFound.Should().BeTrue();
        ffmpegCapabilities.FfmpegPath.Should().NotBeNullOrWhiteSpace();
        var sourcePath = await AsTestFileSystem().CreateSyntheticVideoAsync(ffmpegCapabilities.FfmpegPath!, $"stream-transcode-{Guid.NewGuid():N}.mp4", width: 160, height: 120, durationSeconds: 2, color: "green", cancellationToken: TestContext.Current.CancellationToken);
        var video = await AsUser(ApiTestUsers.Eva).CreateVideoFromFileAsync(sourcePath, TestContext.Current.CancellationToken);
        var metadataOnly = await AsUser().CreateVideoAsync($"Transcode no-file {Guid.NewGuid():N}", TestContext.Current.CancellationToken);
        var missingId = int.MaxValue - video.Id;

        var noRoleUsername = $"stream-transcode-no-role-{Guid.NewGuid():N}";
        await AsUser().CreateUserAsync(new CreateUserRequest(
            noRoleUsername,
            ApiTestUsers.Password,
            Roles: []), TestContext.Current.CancellationToken);
        using var noRoleSession = await AsUser().CreateAuthSessionAsync(noRoleUsername, ApiTestUsers.Password, TestContext.Current.CancellationToken);
        var forbiddenTranscode = () => noRoleSession.Client.TranscodeVideoAsync(video.Id, resolution: null, start: null);
        var forbiddenHls = () => noRoleSession.Client.GetHlsProfileAsync(video.Id, "original", propagateAccessToken: false);
        await forbiddenTranscode.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*returned 403 (Forbidden)*");
        await forbiddenHls.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*returned 403 (Forbidden)*");

        var missingTranscode = () => AsUser().TranscodeVideoAsync(missingId, resolution: null, start: null);
        var noFileHls = () => AsUser().GetHlsProfileAsync(metadataOnly.Id, "original", propagateAccessToken: false);
        await missingTranscode.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*returned 404 (NotFound)*");
        await noFileHls.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*returned 404 (NotFound)*");

        var transcoded = await AsUser(ApiTestUsers.Eva).TranscodeVideoAsync(video.Id, resolution: "240p", start: 0.25, cancellationToken: TestContext.Current.CancellationToken);
        transcoded.MediaType.Should().Be("video/mp4");
        transcoded.CacheControl.Should().BeNull();
        transcoded.AcceptRanges.Should().Equal("none");
        transcoded.Bytes.Should().HaveCountGreaterThan(1_024);
        global::System.Text.Encoding.ASCII.GetString(transcoded.Bytes, 4, 4).Should().Be("ftyp");
        ContainsAscii(transcoded.Bytes, "moov").Should().BeTrue();
        ContainsAscii(transcoded.Bytes, "moof").Should().BeTrue();
        ContainsAscii(transcoded.Bytes, "mdat").Should().BeTrue();

        var hls = await AsUser(ApiTestUsers.Eva).GetHlsProfileAsync(video.Id, "original", propagateAccessToken: true, cancellationToken: TestContext.Current.CancellationToken);
        hls.MediaType.Should().Be("application/vnd.apple.mpegurl");
        hls.CacheControl.Should().Be("no-cache");
        hls.Text.Contains(Uri.EscapeDataString(AsUser(ApiTestUsers.Eva).AccessToken), StringComparison.Ordinal)
            .Should().BeTrue();
        var sanitizedPlaylist = hls.Text.Replace(
            Uri.EscapeDataString(AsUser(ApiTestUsers.Eva).AccessToken),
            "<access-token>");
        sanitizedPlaylist.Should().StartWith("#EXTM3U\n");
        sanitizedPlaylist.Should().Contain("#EXT-X-ENDLIST");
        sanitizedPlaylist.Should().NotContain("ignored=");
        var segmentUrl = sanitizedPlaylist
            .Replace("\r\n", "\n")
            .Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Single(line => line.StartsWith($"/api/stream/video/{video.Id}/hls/segment/", StringComparison.Ordinal));
        segmentUrl.Should().EndWith($"?fileId={video.PrimaryFileId}&access_token=<access-token>");
        var segmentName = segmentUrl.Split('?', 2)[0].Split('/').Last();
        segmentName.Should().Be("original_s0_0000.ts");

        var segment = await AsUser().GetHlsSegmentAsync(video.Id, segmentName, TestContext.Current.CancellationToken);
        segment.MediaType.Should().Be("video/mp2t");
        segment.CacheControl.Should().Be("public, max-age=86400");
        segment.Bytes.Should().NotBeEmpty();
        segment.Bytes[0].Should().Be(0x47);
    }

    [Fact]
    [CoversEndpoint("GET", "/api/stream/video/{videoid:int}")]
    public async Task GivenVideoWithSeveralAudioTracks_WhenOneIsRequested_ThenOnlyThatTrackIsServed()
    {
        var ct = TestContext.Current.CancellationToken;
        var ffmpegCapabilities = await AsUser().GetFfmpegCapabilitiesAsync(ct);
        var name = $"audio-tracks-{Guid.NewGuid():N}";
        var mp4 = await AsTestFileSystem().CreateMultiAudioVideoAsync(ffmpegCapabilities.FfmpegPath!, $"{name}.mp4", ct);
        var mkv = await AsTestFileSystem().CreateMultiAudioVideoAsync(ffmpegCapabilities.FfmpegPath!, $"{name}.mkv", ct);
        var video = await AsUser(ApiTestUsers.Eva).CreateVideoFromFileAsync(mp4, ct);
        var matroska = await AsUser(ApiTestUsers.Eva).CreateVideoFromFileAsync(mkv, ct);
        var original = await File.ReadAllBytesAsync(mp4, ct);

        var (status, second) = await AsUser().ReadVideoAudioTrackAsync(video.Id, 1, cancellationToken: ct);

        status.Should().Be(global::System.Net.HttpStatusCode.OK);
        second.Should().HaveCount(original.Length);
        CountAscii(original, "trak").Should().Be(3);
        CountAscii(second, "trak").Should().Be(2);

        var from = original.AsSpan().IndexOf("moov"u8);
        var (rangeStatus, part) = await AsUser().ReadVideoAudioTrackAsync(video.Id, 1, new(from, from + 2_000), cancellationToken: ct);
        rangeStatus.Should().Be(global::System.Net.HttpStatusCode.PartialContent);
        part.Should().Equal(second[from..(from + 2_001)]);

        foreach (var endpoint in new[] { "", "/transcode", "/hls/original.m3u8" })
        {
            foreach (var missing in new[] { -1, 2 })
            {
                var (missingStatus, _) = await AsUser().ReadVideoAudioTrackAsync(video.Id, missing, endpoint: endpoint, cancellationToken: ct);
                missingStatus.Should().Be(global::System.Net.HttpStatusCode.BadRequest, "{0} has no track {1}", endpoint, missing);
            }
        }

        var (directMatroska, _) = await AsUser().ReadVideoAudioTrackAsync(matroska.Id, 1, cancellationToken: ct);
        directMatroska.Should().Be(global::System.Net.HttpStatusCode.UnprocessableEntity);
        var (transcodedMatroska, transcoded) = await AsUser().ReadVideoAudioTrackAsync(matroska.Id, 1, endpoint: "/transcode", cancellationToken: ct);
        transcodedMatroska.Should().Be(global::System.Net.HttpStatusCode.OK);
        CountAscii(transcoded, "trak").Should().Be(2);
    }

    private static int CountAscii(byte[] bytes, string value)
        => bytes.AsSpan().Count(global::System.Text.Encoding.ASCII.GetBytes(value));

    private static bool ContainsAscii(byte[] bytes, string value)
        => bytes.AsSpan().IndexOf(global::System.Text.Encoding.ASCII.GetBytes(value)) >= 0;
}
