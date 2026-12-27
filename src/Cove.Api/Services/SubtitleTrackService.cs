using System.Globalization;
using System.Text.Json;
using Cove.Core.Entities;
using Cove.Core.Interfaces;

namespace Cove.Api.Services;

public enum SubtitleTrackStatus
{
    /// <summary>The track is available as a WebVTT file.</summary>
    Ready,

    /// <summary>The file has no subtitle track with the requested number.</summary>
    NoSuchTrack,

    /// <summary>The track holds pictures instead of text, so it cannot become WebVTT.</summary>
    NotText,

    /// <summary>The file could not be read or converted.</summary>
    Failed,
}

/// <summary>
/// Converts the subtitle tracks inside a video file to WebVTT, the only format browsers show. Subtitles are
/// spread through the whole file, and formats such as Matroska have no index of them, so ffmpeg may have to
/// read all of it. One pass therefore converts every text track, and the results are kept.
/// </summary>
public sealed class SubtitleTrackService(
    CoveConfiguration config,
    IMediaProbeService mediaProbe,
    IHostApplicationLifetime lifetime,
    ILogger<SubtitleTrackService> logger)
{
    internal const string DirectoryName = "subtitles";

    // A very large file on a slow disk takes long. The limit is for storage that stops answering, which would
    // otherwise keep a slot for good.
    private static readonly TimeSpan ExtractionTimeout = TimeSpan.FromHours(2);

    private readonly SemaphoreSlim _slots = new(2);
    // Also the lock for the entries and their waiters.
    private readonly Dictionary<string, Extraction> _extractions = new(StringComparer.Ordinal);

    private sealed class Extraction
    {
        public int Waiters;
        public Task<IReadOnlyList<SubtitleTrackStatus>?> Result = null!;
    }

    /// <summary>
    /// Gets the WebVTT file of the subtitle track at the zero-based position <paramref name="track"/> in
    /// <see cref="VideoFileProbeMetadata.SubtitleTracks"/>. Requests for the same file share one extraction. One
    /// that has started goes on when the viewer leaves, so that its work is not lost.
    /// </summary>
    public async Task<(SubtitleTrackStatus Status, string? Path)> GetWebVttAsync(VideoFile file, string path, int track, CancellationToken ct)
    {
        if (track < 0) return (SubtitleTrackStatus.NoSuchTrack, null);
        if (file.ProbeMetadata is { SubtitleTracks: { } stored } metadata && ScanVideoProcessor.HasReliableSubtitleTracks(metadata))
        {
            var known = track < stored.Count ? StatusOf(stored[track].Codec) : SubtitleTrackStatus.NoSuchTrack;
            if (known != SubtitleTrackStatus.Ready) return (known, null);
        }

        // The size and time are part of the name, so the results of a replaced file are not used for the new one.
        var info = new FileInfo(path);
        var owner = string.Create(CultureInfo.InvariantCulture, $"{file.VideoId ?? 0}_{file.Id}_");
        var prefix = owner + string.Create(CultureInfo.InvariantCulture, $"{info.Length:x}-{info.LastWriteTimeUtc.Ticks:x}_");
        var output = Path.Combine(OutputDirectory, FileName(prefix, track));
        if (File.Exists(output)) return (SubtitleTrackStatus.Ready, output);

        Extraction? extraction;
        lock (_extractions)
        {
            if (!_extractions.TryGetValue(prefix, out extraction))
            {
                var added = extraction = _extractions[prefix] = new Extraction();
                added.Result = Task.Run(() => RunAsync(added, path, owner, prefix), CancellationToken.None);
            }
            extraction.Waiters++;
        }

        IReadOnlyList<SubtitleTrackStatus>? tracks;
        try
        {
            tracks = await extraction.Result.WaitAsync(ct);
        }
        finally
        {
            lock (_extractions) extraction.Waiters--;
        }

        if (tracks == null) return (SubtitleTrackStatus.Failed, null);
        if (track >= tracks.Count) return (SubtitleTrackStatus.NoSuchTrack, null);
        return (tracks[track], tracks[track] == SubtitleTrackStatus.Ready ? output : null);
    }

    private string OutputDirectory => Path.Combine(config.GeneratedPath, DirectoryName);

    private static string FileName(string prefix, int track) => prefix + track.ToString(CultureInfo.InvariantCulture) + ".vtt";

    private static SubtitleTrackStatus StatusOf(string codec)
        => VideoConversionPlanner.TextSubtitleCodecs.Contains(codec) ? SubtitleTrackStatus.Ready : SubtitleTrackStatus.NotText;

    private async Task<IReadOnlyList<SubtitleTrackStatus>?> RunAsync(Extraction extraction, string path, string owner, string prefix)
    {
        var ct = lifetime.ApplicationStopping;
        try
        {
            await _slots.WaitAsync(ct);
            try
            {
                lock (_extractions)
                {
                    // A viewer who skips through a queue must not wait for the videos they skipped.
                    if (extraction.Waiters == 0)
                    {
                        _extractions.Remove(prefix);
                        return null;
                    }
                }
                return await ExtractAsync(path, owner, prefix, ct);
            }
            finally
            {
                _slots.Release();
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or System.ComponentModel.Win32Exception or JsonException)
        {
            logger.LogWarning(ex, "Subtitle extraction failed for {Path}", path);
            return null;
        }
        finally
        {
            // A finished extraction is on disk, and a failed one may be tried again. A new one can already have
            // taken the place of an abandoned one.
            lock (_extractions)
            {
                if (_extractions.GetValueOrDefault(prefix) == extraction) _extractions.Remove(prefix);
            }
        }
    }

    /// <summary>Returns the state of each subtitle track, or null when the file could not be read or converted.</summary>
    private async Task<IReadOnlyList<SubtitleTrackStatus>?> ExtractAsync(string path, string owner, string prefix, CancellationToken ct)
    {
        var ffmpeg = FfmpegExecutableLocator.FindFfmpeg(config);
        var probe = await mediaProbe.ProbeAsync(path, ct);
        if (ffmpeg == null || probe.Status != MediaProbeStatus.Success || probe.Json == null)
        {
            logger.LogWarning("Cannot read the subtitle tracks of {Path}: {Reason}", path, ffmpeg == null ? "FFmpeg was not found" : probe.Status);
            return null;
        }

        var streams = ReadSubtitleStreams(probe.Json);
        var result = streams.Select(stream => StatusOf(stream.Codec)).ToList();
        var textTracks = Enumerable.Range(0, streams.Count).Where(track => result[track] == SubtitleTrackStatus.Ready).ToList();
        if (textTracks.TrueForAll(track => File.Exists(Path.Combine(OutputDirectory, FileName(prefix, track))))) return result;

        var workDirectory = Path.Combine(config.GeneratedPath, "tmp", $"subtitles_{Guid.NewGuid():N}");
        try
        {
            Directory.CreateDirectory(workDirectory);
            // One track that cannot be decoded must not fail the others, so no share of errors is too high.
            var arguments = new List<string> { "-v", "error", "-nostdin", "-y", "-max_error_rate", "1", "-i", path };
            foreach (var track in textTracks)
            {
                arguments.AddRange(
                [
                    "-map", string.Create(CultureInfo.InvariantCulture, $"0:{streams[track].Index}"),
                    "-c:s", "webvtt", "-f", "webvtt", Path.Combine(workDirectory, FileName(prefix, track)),
                ]);
            }

            var process = await FfmpegProcessRunner.RunAsync(ffmpeg, arguments, ExtractionTimeout, ct);
            if (process.TimedOut || process.ExitCode != 0)
            {
                logger.LogWarning("Subtitle extraction failed ({Reason}) for {Path}: {Error}",
                    process.TimedOut ? "timed out" : $"exit {process.ExitCode}", path, process.StandardError.Length > 500 ? process.StandardError[^500..] : process.StandardError);
                return null;
            }

            Directory.CreateDirectory(OutputDirectory);
            foreach (var track in textTracks)
                File.Move(Path.Combine(workDirectory, FileName(prefix, track)), Path.Combine(OutputDirectory, FileName(prefix, track)), overwrite: true);
            foreach (var stale in Directory.EnumerateFiles(OutputDirectory, owner + "*.vtt").Where(file => !Path.GetFileName(file).StartsWith(prefix, StringComparison.Ordinal)))
                File.Delete(stale);
            return result;
        }
        finally
        {
            try
            {
                Directory.Delete(workDirectory, recursive: true);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                logger.LogDebug(ex, "Could not delete {Directory}", workDirectory);
            }
        }
    }

    /// <summary>The subtitle streams in the order the scanner stores them, with their index in the file.</summary>
    private static List<(int Index, string Codec)> ReadSubtitleStreams(string probeJson)
    {
        using var document = JsonDocument.Parse(probeJson);
        var result = new List<(int, string)>();
        if (!document.RootElement.TryGetProperty("streams", out var streams)) return result;
        foreach (var stream in streams.EnumerateArray())
        {
            if (ScanVideoProcessor.IsSubtitleStream(stream) && stream.TryGetProperty("index", out var index))
                result.Add((index.GetInt32(), stream.TryGetProperty("codec_name", out var codec) ? codec.GetString() ?? string.Empty : string.Empty));
        }
        return result;
    }
}
