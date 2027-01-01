using Cove.Api.Services;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Tests;

public sealed class SubtitleTrackServiceTests : IDisposable
{
    private const string TwoTextTracksAndAPicture = """
        { "streams": [
            { "index": 0, "codec_type": "video", "codec_name": "h264" },
            { "index": 1, "codec_type": "subtitle", "codec_name": "mov_text", "codec_tag_string": "text" },
            { "index": 2, "codec_type": "subtitle", "codec_name": "subrip" },
            { "index": 3, "codec_type": "subtitle", "codec_name": "hdmv_pgs_subtitle" },
            { "index": 4, "codec_type": "subtitle", "codec_name": "ass" }
        ] }
        """;

    private readonly string _root = Directory.CreateTempSubdirectory("cove-subtitle-service-").FullName;
    private readonly FakeProbe _probe = new();

    [Fact]
    public async Task OnePassConvertsAllTextTracks_AndLaterRequestsUseTheResult()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The ffmpeg stand-in is a shell script.");
        var service = CreateService();
        var file = CreateVideo(1);

        var first = await GetAsync(service, file, 0);
        Assert.Equal(SubtitleTrackStatus.Ready, first.Status);
        Assert.Equal("WEBVTT 0:2", (await File.ReadAllTextAsync(first.Path!, TestContext.Current.CancellationToken)).Trim());
        var third = await GetAsync(service, file, 2);
        Assert.Equal("WEBVTT 0:4", (await File.ReadAllTextAsync(third.Path!, TestContext.Current.CancellationToken)).Trim());
        Assert.Equal(SubtitleTrackStatus.NotText, (await GetAsync(service, file, 1)).Status);
        Assert.Equal(SubtitleTrackStatus.NoSuchTrack, (await GetAsync(service, file, 3)).Status);

        Assert.Equal(1, FfmpegRuns());
        Assert.Empty(Directory.EnumerateFileSystemEntries(Path.Combine(_root, "generated", "tmp")));
    }

    [Fact]
    public async Task StoredTracksAnswerForMissingAndPictureTracksWithoutReadingTheFile()
    {
        var service = CreateService();
        var file = CreateVideo(1);
        file.ProbeMetadata = new VideoFileProbeMetadata
        {
            ProbeVersion = ScanVideoProcessor.CurrentProbeVersion,
            SubtitleTracks = [new VideoFileSubtitleTrack { Codec = "hdmv_pgs_subtitle" }],
        };

        Assert.Equal(SubtitleTrackStatus.NotText, (await GetAsync(service, file, 0)).Status);
        Assert.Equal(SubtitleTrackStatus.NoSuchTrack, (await GetAsync(service, file, 1)).Status);
        Assert.Equal(SubtitleTrackStatus.NoSuchTrack, (await GetAsync(service, file, -1)).Status);
        Assert.Empty(_probe.Paths);
    }

    [Fact]
    public async Task AReplacedFileIsConvertedAgain_AndItsOldResultsAreDeleted()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The ffmpeg stand-in is a shell script.");
        var service = CreateService();
        var file = CreateVideo(1);
        var old = await GetAsync(service, file, 0);
        await File.WriteAllTextAsync(file.Path, "another video", TestContext.Current.CancellationToken);

        var replaced = await GetAsync(service, file, 0);

        Assert.NotEqual(old.Path, replaced.Path);
        Assert.False(File.Exists(old.Path));
        Assert.True(File.Exists(replaced.Path));
    }

    [Fact]
    public async Task AFailedConversionIsTriedAgain()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The ffmpeg stand-in is a shell script.");
        var service = CreateService();
        var file = CreateVideo(1);
        var failFlag = Path.Combine(_root, "fail");
        await File.WriteAllTextAsync(failFlag, "", TestContext.Current.CancellationToken);

        Assert.Equal(SubtitleTrackStatus.Failed, (await GetAsync(service, file, 0)).Status);
        File.Delete(failFlag);
        Assert.Equal(SubtitleTrackStatus.Ready, (await GetAsync(service, file, 0)).Status);
    }

    [Fact]
    public async Task AStartedExtractionGoesOnWithoutAViewer_ButAWaitingOneIsSkipped()
    {
        Assert.SkipWhen(OperatingSystem.IsWindows(), "The ffmpeg stand-in is a shell script.");
        var ct = TestContext.Current.CancellationToken;
        var service = CreateService();
        _probe.Gate = new TaskCompletionSource();
        using var leave = CancellationTokenSource.CreateLinkedTokenSource(ct);
        VideoFile[] files = [CreateVideo(1), CreateVideo(2), CreateVideo(3), CreateVideo(4)];
        // Two run at a time, so the third waits.
        var started = files[..2].Select(file => service.GetWebVttAsync(file, file.Path, 0, leave.Token)).ToList();
        while (_probe.Paths.Count < 2) await Task.Delay(10, ct);
        var skipped = service.GetWebVttAsync(files[2], files[2].Path, 0, leave.Token);
        var current = service.GetWebVttAsync(files[3], files[3].Path, 0, ct);

        await leave.CancelAsync();
        foreach (var request in started.Append(skipped))
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => request);
        _probe.Gate.SetResult();

        Assert.Equal(SubtitleTrackStatus.Ready, (await current).Status);
        Assert.Equal(SubtitleTrackStatus.Ready, (await GetAsync(service, files[0], 0)).Status);
        Assert.DoesNotContain(files[2].Path, _probe.Paths);
        // A skipped video can still be asked for later.
        Assert.Equal(SubtitleTrackStatus.Ready, (await GetAsync(service, files[2], 0)).Status);
    }

    private static Task<(SubtitleTrackStatus Status, string? Path)> GetAsync(SubtitleTrackService service, VideoFile file, int track)
        => service.GetWebVttAsync(file, file.Path, track, TestContext.Current.CancellationToken);

    private int FfmpegRuns() => File.ReadAllLines(Path.Combine(_root, "runs")).Length;

    private VideoFile CreateVideo(int id)
    {
        var path = Path.Combine(_root, $"{id}.mkv");
        File.WriteAllText(path, "video");
        return new VideoFile { Id = id, VideoId = id, Path = path };
    }

    private SubtitleTrackService CreateService()
    {
        var ffmpeg = Path.Combine(_root, "ffmpeg");
        // Writes the mapped stream into each output, as "-map 0:2 -c:s webvtt -f webvtt <output>".
        File.WriteAllText(ffmpeg, $$"""
            #!/bin/sh
            echo run >> '{{_root}}/runs'
            [ -e '{{_root}}/fail' ] && exit 1
            while [ $# -gt 0 ]; do
              if [ "$1" = "-map" ]; then echo "WEBVTT $2" > "$7"; shift 6; fi
              shift
            done
            """.ReplaceLineEndings("\n"));
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(ffmpeg, UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.UserExecute);
        return new SubtitleTrackService(
            new CoveConfiguration { GeneratedPath = Path.Combine(_root, "generated"), FfmpegPath = ffmpeg },
            _probe,
            new RunningApplication(),
            NullLogger<SubtitleTrackService>.Instance);
    }

    public void Dispose() => Directory.Delete(_root, recursive: true);

    private sealed class FakeProbe : IMediaProbeService
    {
        private readonly List<string> _paths = [];

        public TaskCompletionSource? Gate { get; set; }

        public IReadOnlyList<string> Paths
        {
            get { lock (_paths) return [.. _paths]; }
        }

        public async Task<MediaProbeResult> ProbeAsync(string path, CancellationToken ct = default)
        {
            lock (_paths) _paths.Add(path);
            if (Gate != null) await Gate.Task.WaitAsync(ct);
            return MediaProbeResult.Succeeded(TwoTextTracksAndAPicture);
        }
    }

    private sealed class RunningApplication : IHostApplicationLifetime
    {
        public CancellationToken ApplicationStarted => CancellationToken.None;
        public CancellationToken ApplicationStopping => CancellationToken.None;
        public CancellationToken ApplicationStopped => CancellationToken.None;
        public void StopApplication() { }
    }
}
