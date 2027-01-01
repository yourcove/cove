using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Cove.Core.Common;
using Cove.Core.Entities;
using Cove.Core.Helpers;
using Cove.Core.Interfaces;
using Cove.Data;

namespace Cove.Api.Services;

internal sealed partial class ScanVideoProcessor(
    CoveConfiguration config,
    IFingerprintService fingerprintService,
    IMediaProbeService mediaProbeService,
    ScanFolderResolver folderResolver,
    ScanFileIdentityService fileIdentity,
    ILogger logger)
{
    internal async Task<(VideoFile File, bool Relinked, bool Moved)> ProcessAsync(
        CoveContext db,
        string path,
        int? videoId,
        CancellationToken ct,
        FileStat? fileStat = null,
        Dictionary<string, Folder>? folderCache = null,
        bool syncCaptions = true,
        bool knownNew = false,
        ScanCaptionIndex? captionFilesByDir = null,
        int? parentFolderId = null,
        bool contentChanged = false,
        bool forceMetadataProbe = false,
        ScanOperationOptions? scanOptions = null,
        MoveDetectionIndex? moveIndex = null,
        string? videoProbeJson = null,
        bool titleFromFilename = true)
    {
        var stat = fileStat ?? ScanPath.GetFileStat(path);
        var dirPath = ScanPath.NormalizeStoredFolderPath(Path.GetDirectoryName(path) ?? path);
        var folderId = parentFolderId ?? (await folderResolver.EnsureAsync(db, dirPath, ct, folderCache)).Id;

        var basename = Path.GetFileName(path);
        // When the scan index already established this is a brand-new file, the lookup is
        // guaranteed to miss — skip the round-trip and go straight to insert.
        VideoFile? existing = null;
        if (!knownNew)
        {
            var existingQuery = syncCaptions
                ? db.VideoFiles.Include(file => file.Captions).Include(file => file.Fingerprints)
                : db.VideoFiles.Include(file => file.Fingerprints);
            existing = await existingQuery.FirstOrDefaultAsync(f => f.ParentFolderId == folderId && f.Basename == basename, ct);
        }

        // Also consult entities added in this unit of work but not yet saved. Without this, a file
        // enumerated twice in the same batch (or a stale knownNew hint) would insert a second row and
        // violate the unique (ParentFolderId, Basename) index, aborting the whole SaveChanges batch.
        existing ??= db.VideoFiles.Local.FirstOrDefault(f => f.ParentFolderId == folderId && f.Basename == basename);

        Video? targetVideo = null;
        if (videoId.HasValue)
        {
            targetVideo = await db.Videos.FirstOrDefaultAsync(s => s.Id == videoId.Value, ct)
                ?? throw new InvalidOperationException($"Video {videoId.Value} was not found for downloaded media import");

            if (titleFromFilename && string.IsNullOrWhiteSpace(targetVideo.Title))
                targetVideo.Title = Path.GetFileNameWithoutExtension(path);
        }

        if (existing != null)
        {
            existing.Size = stat.Size;
            existing.ModTime = stat.ModTime;

            if (targetVideo != null)
            {
                existing.VideoId = targetVideo.Id;
            }

            // Re-probe when the bytes changed in place (re-encode/replacement) or when metadata was
            // never captured (e.g. FFprobe was unavailable on the initial scan).
            if (contentChanged || forceMetadataProbe || NeedsMetadataProbe(existing))
            {
                if (videoProbeJson != null)
                    await ApplyProbeJsonAsync(existing, videoProbeJson, path, ct);
                else
                    await ProbeVideoAsync(existing, path, ct);
            }

            if (contentChanged)
            {
                await fileIdentity.RefreshChangedFingerprintsAsync(
                    existing, path,
                    md5Enabled: config.CalculateMd5 || scanOptions?.GenerateMd5 == true,
                    moveIndex,
                    ct);
            }

            if (syncCaptions)
            {
                SyncVideoCaptions(existing, path, captionFilesByDir);
            }

            return (existing, false, false);
        }

        // No row at this path. Before creating a fresh entity, check whether this file's content already
        // exists in the library: a MOVE (re-point the now-missing record) or a DUPLICATE (attach as an
        // additional file of the existing video), rather than creating a separate duplicate entity.
        if (targetVideo == null && moveIndex is { Enabled: true })
        {
            var (match, isMove) = await fileIdentity.MatchExistingAsync(db.VideoFiles, path, folderId, basename, stat, moveIndex, ct);
            if (match != null)
            {
                if (isMove)
                {
                    if (syncCaptions)
                        SyncVideoCaptions(match, path, captionFilesByDir);
                    logger.LogTrace("Re-linked moved video file to {NewPath} (previously {OldPath})", path, match.Path);
                    return (match, true, true);
                }

                // Duplicate: identical content already on disk — add this file to the same video entity.
                var duplicateFile = new VideoFile
                {
                    Basename = basename,
                    ParentFolderId = folderId,
                    Size = stat.Size,
                    ModTime = stat.ModTime,
                    Format = Path.GetExtension(path).TrimStart('.').ToLowerInvariant(),
                    VideoId = match.VideoId,
                };
                db.VideoFiles.Add(duplicateFile);
                await EnrichVideoFileAsync(duplicateFile, path, ct, captionFilesByDir, videoProbeJson, moveIndex);
                logger.LogTrace("Attached duplicate video file {NewPath} to existing video {VideoId}", path, match.VideoId);
                return (duplicateFile, true, false);
            }
        }

        // Create video file entry
        var videoFile = new VideoFile
        {
            Basename = basename,
            ParentFolderId = folderId,
            Size = stat.Size,
            ModTime = stat.ModTime,
            Format = Path.GetExtension(path).TrimStart('.').ToLowerInvariant(),
            VideoId = targetVideo?.Id
        };

        Video? newVideo = null;
        if (targetVideo == null)
        {
            // Intentionally leave Title null on scan. Storing the filename as the title makes it
            // impossible to filter for entities that have no real title; the UI falls back to the
            // file basename for display when Title is null.
            newVideo = new Video
            {
                Files = [videoFile],
            };

            db.Videos.Add(newVideo);
        }
        else
        {
            db.VideoFiles.Add(videoFile);
            if (!targetVideo.PrimaryFileId.HasValue)
                targetVideo.PrimaryFile = videoFile;
        }

        await EnrichVideoFileAsync(videoFile, path, ct, captionFilesByDir, videoProbeJson, moveIndex);

        // Only new videos: an existing one may already carry a user's explicit IsVr choice.
        // The layout itself is left unset so it keeps following detection until someone overrides it.
        if (newVideo != null && VrDescriptorDetector.DetectFromFileName(path) != null)
            newVideo.IsVr = true;

        logger.LogTrace("Added video file for {Path}", path);
        return (videoFile, false, false);
    }

    private async Task EnrichVideoFileAsync(
        VideoFile videoFile,
        string path,
        CancellationToken ct,
        ScanCaptionIndex? captionFilesByDir = null,
        string? videoProbeJson = null,
        MoveDetectionIndex? moveIndex = null)
    {
        // Probe with FFprobe for metadata
        if (videoProbeJson != null)
            await ApplyProbeJsonAsync(videoFile, videoProbeJson, path, ct);
        else
            await ProbeVideoAsync(videoFile, path, ct);

        // Compute oshash fingerprint
        var oshash = await ScanFileIdentityService.ComputeOshashAsync(path, moveIndex, ct);
        if (oshash != null)
        {
            videoFile.Fingerprints.Add(new FileFingerprint
            {
                Type = "oshash",
                Value = oshash
            });
        }

        if (config.CalculateMd5)
        {
            var md5 = await fingerprintService.ComputeMd5Async(path, ct);
            if (!string.IsNullOrWhiteSpace(md5))
            {
                videoFile.Fingerprints.Add(new FileFingerprint
                {
                    Type = "md5",
                    Value = md5,
                });
            }
        }

        SyncVideoCaptions(videoFile, path, captionFilesByDir);
    }

    private static void SyncVideoCaptions(
        VideoFile videoFile,
        string path,
        ScanCaptionIndex? captionFilesByDir = null)
    {
        var sidecars = DiscoverCaptionSidecars(path, captionFilesByDir);
        var expected = sidecars.ToDictionary(item => item.Filename, StringComparer.OrdinalIgnoreCase);

        foreach (var existing in videoFile.Captions.ToList())
        {
            if (!expected.TryGetValue(existing.Filename, out var sidecar))
            {
                videoFile.Captions.Remove(existing);
                continue;
            }

            existing.LanguageCode = sidecar.LanguageCode;
            existing.CaptionType = sidecar.CaptionType;
        }

        var existingFilenames = videoFile.Captions
            .Select(item => item.Filename)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        foreach (var sidecar in sidecars)
        {
            if (existingFilenames.Contains(sidecar.Filename))
                continue;

            videoFile.Captions.Add(new VideoCaption
            {
                LanguageCode = sidecar.LanguageCode,
                CaptionType = sidecar.CaptionType,
                Filename = sidecar.Filename,
            });
        }
    }

    private static List<CaptionSidecar> DiscoverCaptionSidecars(
        string path,
        ScanCaptionIndex? captionFilesByDir = null)
    {
        var videoDir = Path.GetDirectoryName(path);
        if (videoDir == null || !Directory.Exists(videoDir))
            return [];

        var captionFiles = captionFilesByDir?.Find(path)
            ?? Directory.EnumerateFiles(videoDir)
                .Where(file => file.EndsWith(".vtt", StringComparison.OrdinalIgnoreCase)
                    || file.EndsWith(".srt", StringComparison.OrdinalIgnoreCase))
                .Order(StringComparer.OrdinalIgnoreCase)
                .ToList();

        if (captionFiles.Count == 0)
            return [];

        var prefix = Path.Combine(videoDir, Path.GetFileNameWithoutExtension(path));
        return captionFiles
            .Where(captionFile => captionFile.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
            .Select(captionFile =>
            {
                var captionFilename = Path.GetFileName(captionFile);
                var ext = Path.GetExtension(captionFile).TrimStart('.').ToLowerInvariant();
                var langCode = "00";
                var nameWithoutExt = Path.GetFileNameWithoutExtension(captionFile);
                var parts = nameWithoutExt.Split('.');
                if (parts.Length >= 2)
                {
                    var candidate = parts[^1];
                    if (candidate.Length is 2 or 3)
                        langCode = candidate.ToLowerInvariant();
                }

                return new CaptionSidecar(captionFilename, langCode, ext);
            })
            .OrderBy(item => item.Filename, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private void TryDeleteGeneratedFile(string path)
    {
        try
        {
            if (File.Exists(path))
                File.Delete(path);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            logger.LogWarning(ex, "Failed to delete stale generated asset {Path}", path);
        }
    }

    /// <summary>
    /// Version of what <see cref="ApplyFfprobeMetadata"/> reads. Raise it when a release reads a new value or
    /// corrects how an existing one is read: the next scan then re-probes every unchanged video file whose
    /// <see cref="VideoFileProbeMetadata.ProbeVersion"/> is older, without refreshing fingerprints or assets.
    /// Version 1 chooses the frame rate from the average rate instead of trusting the nominal rate. Version 2
    /// reads the codec tag, profile, level, pixel format and bit depth, colour transfer and primaries, video
    /// stream bit rate, field order, index position and audio and subtitle tracks. Version 3 no longer takes
    /// the chapter list of an MP4 or QuickTime file for a subtitle track.
    /// </summary>
    internal const int CurrentProbeVersion = 3;

    /// <summary>
    /// The version whose result the stored details equal. Version 3 differs from version 2 only for files with a
    /// <c>mov_text</c> track, the codec under which chapter lists were stored, so version 2 details without one are
    /// as good as version 3 and a large library does not have to be probed again for the few files that have one.
    /// </summary>
    internal static int EffectiveProbeVersion(int probeVersion, IEnumerable<VideoFileSubtitleTrack>? subtitleTracks)
        => probeVersion == 2 && subtitleTracks?.Any(track => track.Codec == MovTextCodec) != true ? 3 : probeVersion;

    /// <summary>Whether the stored subtitle tracks are free of chapter lists, and so have their right positions.</summary>
    internal static bool HasReliableSubtitleTracks(VideoFileProbeMetadata metadata)
        => EffectiveProbeVersion(metadata.ProbeVersion, metadata.SubtitleTracks) >= 3;

    private const string MovTextCodec = "mov_text";

    /// <summary>
    /// Whether an ffprobe stream is a subtitle track. The probe ignores chapters, and ffprobe then reports the
    /// text track that holds the chapter titles of an MP4 as a subtitle. Its tag is <c>text</c>; subtitles use <c>tx3g</c>.
    /// </summary>
    internal static bool IsSubtitleStream(JsonElement stream)
        => ReadKnownString(stream, "codec_type") == "subtitle"
           && !(ReadKnownString(stream, "codec_name") == MovTextCodec && ReadKnownString(stream, "codec_tag_string") == "text");

    // ffprobe's nominal rate is sometimes the container timebase (16000, 12800, 90000) rather than a frame
    // rate. Nothing a library holds plays this fast; Matroska reports exactly 1000 for its millisecond timebase.
    private const double MaxPlausibleFrameRate = 1000;

    // A nominal rate within this fraction of the average is the same rate, kept for its exact value.
    private const double NominalFrameRateTolerance = 0.02;

    internal static bool NeedsMetadataProbe(VideoFile videoFile)
        => NeedsMetadataProbe(videoFile.Width, videoFile.Height, videoFile.Duration,
            EffectiveProbeVersion(videoFile.ProbeMetadata.ProbeVersion, videoFile.ProbeMetadata.SubtitleTracks));

    internal static bool NeedsMetadataProbe(int width, int height, double duration, int effectiveProbeVersion)
        => !HasCoreMetadata(width, height, duration) || effectiveProbeVersion < CurrentProbeVersion;

    internal static bool HasCoreMetadata(int width, int height, double duration)
        => width > 0 && height > 0 && duration > 0;

    private async Task ProbeVideoAsync(VideoFile videoFile, string path, CancellationToken ct)
    {
        var result = await mediaProbeService.ProbeAsync(path, ct);
        if (result.Status == MediaProbeStatus.Success && result.Json != null)
            await ApplyProbeJsonAsync(videoFile, result.Json, path, ct);
    }

    private static async Task ApplyProbeJsonAsync(VideoFile videoFile, string json, string path, CancellationToken ct)
    {
        if (ApplyFfprobeMetadata(videoFile, json))
            videoFile.ProbeMetadata.IndexAtStart = await Mp4IndexLocator.IsIndexAtStartAsync(path, ct);
    }

    /// <summary>
    /// Apply ffprobe's -show_format/-show_streams JSON onto a <see cref="VideoFile"/>. Always overwrites
    /// (using local "first stream seen" flags rather than gating on the current field values), so
    /// re-probing an already-populated file after an in-place re-encode updates the stored codec,
    /// resolution, framerate, duration, and bitrate instead of silently keeping the stale values.
    /// Returns whether ffprobe read the file as MP4 or QuickTime, whose index position it does not report.
    /// </summary>
    internal static bool ApplyFfprobeMetadata(VideoFile videoFile, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var root = doc.RootElement;
        var isIsoMedia = false;

        // Extract format duration
        if (root.TryGetProperty("format", out var format))
        {
            // ffprobe names one demuxer for the whole family: "mov,mp4,m4a,3gp,3g2,mj2".
            isIsoMedia = ReadKnownString(format, "format_name")?.Split(',').Contains("mov") == true;
            if (format.TryGetProperty("duration", out var dur) && double.TryParse(dur.GetString(), System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var duration))
                videoFile.Duration = duration;
            if (format.TryGetProperty("bit_rate", out var br) && long.TryParse(br.GetString(), out var bitrate))
                videoFile.BitRate = bitrate;
        }

        var metadata = new VideoFileProbeMetadata { ProbeVersion = CurrentProbeVersion, AudioTracks = [], SubtitleTracks = [] };
        if (root.TryGetProperty("streams", out var streams))
        {
            var sawVideoStream = false;
            var sawAudioStream = false;
            foreach (var stream in streams.EnumerateArray())
            {
                var codecType = stream.TryGetProperty("codec_type", out var ct2) ? ct2.GetString() : null;
                if (codecType == "audio")
                    metadata.AudioTracks.Add(ReadAudioTrack(stream));
                else if (IsSubtitleStream(stream))
                    metadata.SubtitleTracks.Add(ReadSubtitleTrack(stream));

                if (codecType == "video" && !sawVideoStream)
                {
                    sawVideoStream = true;
                    ReadVideoStreamDetails(stream, metadata);
                    // Written as a pair: one axis from a rotated probe and the other from a stale
                    // one would describe no real picture.
                    if (stream.TryGetProperty("width", out var w) && stream.TryGetProperty("height", out var h))
                    {
                        var (displayWidth, displayHeight) = FfprobeDisplayOrientation.Apply(stream, w.GetInt32(), h.GetInt32());
                        videoFile.Width = displayWidth;
                        videoFile.Height = displayHeight;
                    }
                    if (stream.TryGetProperty("codec_name", out var cn)) videoFile.VideoCodec = cn.GetString() ?? "";
                    videoFile.FrameRate = SelectFrameRate(
                        ParsePlausibleFrameRate(stream, "r_frame_rate"),
                        ParsePlausibleFrameRate(stream, "avg_frame_rate"));
                }
                else if (codecType == "audio" && !sawAudioStream)
                {
                    sawAudioStream = true;
                    if (stream.TryGetProperty("codec_name", out var acn)) videoFile.AudioCodec = acn.GetString() ?? "";
                }
            }
        }

        videoFile.ProbeMetadata = metadata;
        return isIsoMedia;
    }

    private static void ReadVideoStreamDetails(JsonElement stream, VideoFileProbeMetadata metadata)
    {
        // Matroska and MPEG-TS carry no four-character tag; ffprobe then prints byte values such as [0][0][0][0].
        // QuickTime tags can end in a space ("raw "), so the tag is read untrimmed.
        metadata.VideoCodecTag = stream.TryGetProperty("codec_tag_string", out var tag) && tag.ValueKind == JsonValueKind.String
            && tag.GetString() is { Length: 4 } tagText && !tagText.Contains('[') && !string.IsNullOrWhiteSpace(tagText) ? tagText : null;
        metadata.VideoProfile = ReadKnownString(stream, "profile");
        // ffprobe reports -99 when the level is unknown. Level 0 is AV1 level 2.0, but no H.264 or HEVC level.
        metadata.VideoLevel = stream.TryGetProperty("level", out var level) && level.ValueKind == JsonValueKind.Number
            && level.TryGetInt32(out var levelValue) && (levelValue > 0 || (levelValue == 0 && ReadKnownString(stream, "codec_name") == "av1"))
            ? levelValue
            : null;
        metadata.PixelFormat = ReadKnownString(stream, "pix_fmt");
        metadata.BitDepth = ReadPositiveInt(stream, "bits_per_raw_sample") ?? BitDepthFromPixelFormat(metadata.PixelFormat);
        metadata.ColorTransfer = ReadKnownString(stream, "color_transfer");
        metadata.ColorPrimaries = ReadKnownString(stream, "color_primaries");
        metadata.VideoBitRate = ReadPositiveLong(stream, "bit_rate");
        metadata.FieldOrder = ReadKnownString(stream, "field_order");
    }

    private static VideoFileAudioTrack ReadAudioTrack(JsonElement stream) => new()
    {
        Codec = ReadKnownString(stream, "codec_name") ?? string.Empty,
        Profile = ReadKnownString(stream, "profile"),
        Channels = ReadPositiveInt(stream, "channels"),
        ChannelLayout = ReadKnownString(stream, "channel_layout"),
        SampleRate = ReadPositiveInt(stream, "sample_rate"),
        BitRate = ReadPositiveLong(stream, "bit_rate"),
        Language = ReadTag(stream, "language"),
        Title = ReadTag(stream, "title"),
        IsDefault = ReadDisposition(stream, "default"),
        IsCommentary = ReadDisposition(stream, "comment"),
        IsDub = ReadDisposition(stream, "dub"),
        IsOriginal = ReadDisposition(stream, "original"),
        IsHearingImpaired = ReadDisposition(stream, "hearing_impaired"),
        IsVisualImpaired = ReadDisposition(stream, "visual_impaired"),
    };

    private static VideoFileSubtitleTrack ReadSubtitleTrack(JsonElement stream) => new()
    {
        Codec = ReadKnownString(stream, "codec_name") ?? string.Empty,
        Language = ReadTag(stream, "language"),
        Title = ReadTag(stream, "title"),
        IsDefault = ReadDisposition(stream, "default"),
        IsForced = ReadDisposition(stream, "forced"),
        IsCommentary = ReadDisposition(stream, "comment"),
        IsDub = ReadDisposition(stream, "dub"),
        IsOriginal = ReadDisposition(stream, "original"),
        IsHearingImpaired = ReadDisposition(stream, "hearing_impaired"),
        IsVisualImpaired = ReadDisposition(stream, "visual_impaired"),
    };

    // ffprobe writes "unknown" for values it could not determine; "und" is the undetermined language code.
    private static string? ReadKnownString(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String)
            return null;
        var text = value.GetString()?.Trim();
        return string.IsNullOrEmpty(text) || text is "unknown" or "und" ? null : text;
    }

    private static string? ReadTag(JsonElement stream, string tag)
    {
        if (!stream.TryGetProperty("tags", out var tags) || tags.ValueKind != JsonValueKind.Object)
            return null;
        // Some Matroska muxers write tag names in upper case (LANGUAGE).
        foreach (var property in tags.EnumerateObject())
        {
            if (string.Equals(property.Name, tag, StringComparison.OrdinalIgnoreCase))
                return ReadKnownString(tags, property.Name);
        }
        return null;
    }

    private static bool ReadDisposition(JsonElement stream, string flag)
        => stream.TryGetProperty("disposition", out var disposition)
            && disposition.ValueKind == JsonValueKind.Object
            && disposition.TryGetProperty(flag, out var value)
            && value.ValueKind == JsonValueKind.Number
            && value.TryGetInt32(out var set) && set != 0;

    // ffprobe writes some numbers as JSON numbers (channels, level) and others as strings (sample_rate, bit_rate).
    private static long? ReadPositiveLong(JsonElement element, string property)
    {
        if (!element.TryGetProperty(property, out var value))
            return null;
        long number;
        if (value.ValueKind == JsonValueKind.Number)
        {
            if (!value.TryGetInt64(out number))
                return null;
        }
        else if (value.ValueKind != JsonValueKind.String
            || !long.TryParse(value.GetString(), System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out number))
        {
            return null;
        }
        return number > 0 ? number : null;
    }

    private static int? ReadPositiveInt(JsonElement element, string property)
        => ReadPositiveLong(element, property) is { } number && number <= int.MaxValue ? (int)number : null;

    /// <summary>
    /// HEVC and VP9 streams carry no <c>bits_per_raw_sample</c>, so their depth comes from the pixel format name
    /// (<c>yuv420p10le</c>, <c>p010le</c>). The common planar and semi-planar formats without a depth are 8-bit.
    /// </summary>
    internal static int? BitDepthFromPixelFormat(string? pixelFormat)
    {
        if (string.IsNullOrEmpty(pixelFormat))
            return null;
        var match = PixelFormatBitDepth().Match(pixelFormat);
        if (match.Success)
            return int.Parse(match.Groups[1].Value, System.Globalization.CultureInfo.InvariantCulture);
        return pixelFormat is "yuv420p" or "yuvj420p" or "yuv422p" or "yuvj422p" or "yuv444p" or "yuvj444p" or "yuv440p" or "yuvj440p"
            or "yuv411p" or "yuvj411p" or "yuv410p" or "nv12" or "nv21" or "nv16" or "nv24" or "gray"
            ? 8
            : null;
    }

    [GeneratedRegex(@"^(?:yuva?4[0-4]{2}p|gbra?p|gray|p[024])(\d{1,2})(?:le|be)$")]
    private static partial Regex PixelFormatBitDepth();

    /// <summary>
    /// Chooses the stored frame rate from ffprobe's nominal (<c>r_frame_rate</c>) and average
    /// (<c>avg_frame_rate</c>) rates, each already null when missing or implausible. The nominal rate is kept
    /// when it agrees with the average, so a constant-rate file keeps its exact value (24000/1001, not
    /// 23.9761…). Otherwise the average wins: the nominal rate is then a field rate (MPEG-1 reports 59.94 for
    /// 29.97 fps) or a variable-rate file's ceiling. Returns 0, which readers treat as unknown, when neither
    /// rate is usable, as for an MJPEG stream reporting a 90000 timebase and no average.
    /// </summary>
    internal static double SelectFrameRate(double? nominal, double? average)
    {
        if (nominal is { } n && average is { } a && Math.Abs(n - a) <= a * NominalFrameRateTolerance)
            return n;
        return average ?? nominal ?? 0;
    }

    private static double? ParsePlausibleFrameRate(JsonElement stream, string property)
    {
        if (!stream.TryGetProperty(property, out var value) || value.ValueKind != JsonValueKind.String)
            return null;
        var parts = (value.GetString() ?? "").Split('/');
        if (parts.Length != 2
            || !double.TryParse(parts[0], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var num)
            || !double.TryParse(parts[1], System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var den)
            || den <= 0)
            return null;
        var rate = num / den;
        return rate > 0 && rate < MaxPlausibleFrameRate ? rate : null;
    }


    private sealed record CaptionSidecar(string Filename, string LanguageCode, string CaptionType);
}
