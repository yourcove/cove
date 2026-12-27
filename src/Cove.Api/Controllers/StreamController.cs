using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Cove.Api.Http;
using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.Common;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Services;

namespace Cove.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[RequiresPermission(Permissions.StreamRead)]
[AllowShareLinkAccess]
public class StreamController(IStreamService streamService, IThumbnailService thumbnailService, ITranscodeService transcodeService, CoveContext db, ThumbnailService? generatedAssets = null) : ControllerBase
{
    // Portrait-style headroom around a detection box. Long-standing default for face covers; callers
    // that must distinguish neighbouring detections pass a smaller context (see GetDetectionCrop).
    private const double DefaultDetectionCropContext = DetectionCropRenderer.DefaultContext;

    /// <param name="audioTrack">
    /// Zero-based position of the one audio track to serve. MP4 and QuickTime files only: any other file
    /// answers 422, and plays the track through the transcode endpoints instead.
    /// </param>
    [HttpGet("video/{videoId:int}")]
    public async Task<IActionResult> StreamVideo(int videoId, CancellationToken ct, [FromQuery] int? fileId = null, [FromQuery] int? audioTrack = null)
    {
        var result = await streamService.GetVideoStream(videoId, ct, fileId);
        if (result == null) return NotFound();

        var (stream, contentType, fileSize) = result.Value;
        if (audioTrack is { } track)
        {
            Mp4AudioTrackSelectionStatus status;
            Stream? selected = null;
            try
            {
                (status, selected) = await Mp4AudioTrackSelector.SelectAsync(stream, track, ct);
            }
            finally
            {
                if (selected == null) await stream.DisposeAsync();
            }
            if (status == Mp4AudioTrackSelectionStatus.NoSuchTrack) return NoSuchAudioTrack(track);
            if (selected == null) return UnprocessableEntity("An audio track of this file can only be chosen in a transcode");
            stream = selected;
        }

        Response.Headers["Accept-Ranges"] = "bytes";

        if (fileSize.HasValue)
            return File(stream, contentType, enableRangeProcessing: true);

        return File(stream, contentType);
    }

    [HttpGet("video/{videoId:int}/screenshot")]
    public async Task<IActionResult> GetScreenshot(int videoId, [FromQuery] double? seconds, CancellationToken ct)
    {
        var result = await streamService.GetVideoScreenshot(videoId, seconds, ct);
        if (result == null) return NotFound();

        var (stream, contentType, useLongCache) = result.Value;
        if (useLongCache) MediaCache.Stable(Response); else MediaCache.None(Response);
        // The screenshot can be the video's custom cover blob, served with its stored content type.
        UntrustedContentHeaders.Apply(Response);
        return File(stream, contentType);
    }

    /// <summary>
    /// A stereoscopic card for a VR video: the scene's centre as each eye sees it, side by side (each
    /// half 16:9), from the cover's moment. Made by the generate job with covers; 404 until then and
    /// for non-VR videos. Nothing is generated on request.
    /// </summary>
    [HttpGet("video/{videoId:int}/vr-card")]
    public IActionResult GetVrCard(int videoId)
    {
        var assets = generatedAssets ?? HttpContext.RequestServices.GetRequiredService<ThumbnailService>();
        if (!assets.HasVrCard(videoId)) return NotFound();
        var stream = FileReadRace.TryOpenRead(assets.GetVrCardPath(videoId), bufferSize: 8192, pathWasObserved: true);
        if (stream == null) return NotFound();
        MediaCache.Stable(Response);
        return File(stream, "image/jpeg");
    }

    /// <summary>
    /// A VR video's stereoscopic preview clip (both eyes' flat views side by side). Made by the
    /// generate job with previews; 404 until then and for non-VR videos. Nothing is generated on request.
    /// </summary>
    [HttpGet("video/{videoId:int}/vr-preview")]
    public IActionResult GetVrPreview(int videoId)
    {
        var assets = generatedAssets ?? HttpContext.RequestServices.GetRequiredService<ThumbnailService>();
        if (!assets.HasVrPreview(videoId)) return NotFound();
        var stream = FileReadRace.TryOpenRead(assets.GetVrPreviewPath(videoId), bufferSize: 8192, pathWasObserved: true);
        if (stream == null) return NotFound();
        MediaCache.Stable(Response);
        return File(stream, "video/mp4", enableRangeProcessing: true);
    }

    [HttpGet("video/{videoId:int}/preview")]
    public IActionResult GetPreview(int videoId)
    {
        var path = GetExistingPreviewPath(videoId);
        if (path == null) return NotFound();

        var stream = FileReadRace.TryOpenRead(path, pathWasObserved: true);
        if (stream == null) return NotFound();

        SetPreviewHeaders();
        return File(stream, "video/mp4", enableRangeProcessing: true);
    }

    [HttpHead("video/{videoId:int}/preview")]
    public IActionResult HeadPreview(int videoId)
    {
        var path = GetExistingPreviewPath(videoId);
        if (path == null) return NotFound();

        using var stream = FileReadRace.TryOpenRead(path, pathWasObserved: true);
        if (stream == null) return NotFound();

        SetPreviewHeaders();
        Response.ContentType = "video/mp4";
        Response.ContentLength = stream.Length;
        return Ok();
    }

    [HttpGet("video/{videoId:int}/preview/status")]
    public IActionResult GetPreviewStatus(int videoId)
    {
        return Ok(new { available = GetExistingPreviewPath(videoId) != null });
    }

    private string? GetExistingPreviewPath(int videoId)
    {
        var sourceVideoId = db is null ? videoId : ResolveSourceVideoId(videoId);
        if (!sourceVideoId.HasValue) return null;

        var path = thumbnailService.GetPreviewPath(sourceVideoId.Value);
        return System.IO.File.Exists(path) ? path : null;
    }

    private void SetPreviewHeaders()
    {
        MediaCache.Stable(Response);
        Response.Headers["Accept-Ranges"] = "bytes";
    }

    [HttpGet("video/{videoId:int}/sprite")]
    public IActionResult GetSprite(int videoId)
    {
        var sourceVideoId = db is null ? videoId : ResolveSourceVideoId(videoId);
        if (!sourceVideoId.HasValue) return NotFound();

        var path = thumbnailService.GetSpritePath(sourceVideoId.Value);
        if (!System.IO.File.Exists(path)) return NotFound();

        var stream = FileReadRace.TryOpenRead(path, bufferSize: 8192, pathWasObserved: true);
        if (stream == null) return NotFound();

        MediaCache.Stable(Response);
        return File(stream, "image/jpeg");
    }

    [HttpGet("video/{videoId:int}/vtt/thumbs")]
    public IActionResult GetSpriteVtt(int videoId)
    {
        var sourceVideoId = db is null ? videoId : ResolveSourceVideoId(videoId);
        if (!sourceVideoId.HasValue) return NotFound();

        var path = thumbnailService.GetSpriteVttPath(sourceVideoId.Value);
        if (!System.IO.File.Exists(path)) return NotFound();

        var stream = FileReadRace.TryOpenRead(path, bufferSize: 8192, pathWasObserved: true);
        if (stream == null) return NotFound();

        MediaCache.Stable(Response);
        return File(stream, "text/vtt");
    }

    [HttpGet("image/{imageId:int}")]
    public async Task<IActionResult> GetImage(int imageId, CancellationToken ct)
    {
        var result = await thumbnailService.GetImageStreamAsync(imageId, ct);
        if (result == null) return NotFound();

        var (stream, contentType, supportsRangeRequests) = result.Value;

        MediaCache.Stable(Response);
        // Library files are untrusted: an SVG opened directly must not run script on Cove's origin.
        UntrustedContentHeaders.Apply(Response);

        if (supportsRangeRequests)
        {
            Response.Headers["Accept-Ranges"] = "bytes";
            return File(stream, contentType, enableRangeProcessing: true);
        }

        return File(stream, contentType);
    }

    [HttpGet("image/{imageId:int}/thumbnail")]
    public async Task<IActionResult> GetImageThumbnail(int imageId, [FromQuery] int? max, CancellationToken ct)
    {
        var result = await thumbnailService.GetImageThumbnailStreamAsync(imageId, max ?? 0, ct);
        if (result == null) return NotFound();

        var (stream, contentType, supportsRangeRequests) = result.Value;
        MediaCache.Stable(Response);
        // Thumbnails of SVG sources are the SVG itself, so they need the same protection.
        UntrustedContentHeaders.Apply(Response);

        if (supportsRangeRequests)
        {
            Response.Headers["Accept-Ranges"] = "bytes";
            return File(stream, contentType, enableRangeProcessing: true);
        }

        return File(stream, contentType);
    }

    /// <summary>
    /// A crop of the frame around a detection. <paramref name="context"/> scales how much surrounding
    /// frame is included, as a multiple of the detection box: the default 1.8 is a portrait-style crop
    /// with headroom, suited to cover images. Callers that need to tell adjacent detections apart —
    /// picking one face out of several in the same shot — should ask for something near 1.0, since the
    /// extra context readily pulls a neighbouring face into the frame.
    /// </summary>
    [HttpGet("detection/{detectionId:int}/crop")]
    public async Task<IActionResult> GetDetectionCrop(int detectionId, [FromQuery] int? max, [FromQuery] double? context, CancellationToken ct)
    {
        var detection = await db.VisibleDetections()
            .AsNoTracking()
            .FirstOrDefaultAsync(item => item.Id == detectionId, ct);
        if (detection is null) return NotFound();

        if (detection.HostType == DetectionHostType.Video)
        {
            var frame = await DetectionFrame.OpenAsync(db, thumbnailService, detection, ct);
            if (frame is not null)
            {
                await using (frame)
                    return await BuildDetectionCropResultAsync(detection, frame, max, context, longCache: true, ct);
            }

            // The frame cannot be made (source offline, no FFmpeg): crop the closest stand-in, cached only
            // briefly so the crop from the real frame replaces it once that can be made.
            var result = await streamService.GetVideoScreenshot(detection.HostId, detection.ObservedAtSec, ct);
            if (result is null) return NotFound();

            await using var stream = result.Value.stream;
            return await BuildDetectionCropResultAsync(detection, stream, max, context, longCache: false, ct);
        }

        if (detection.HostType == DetectionHostType.Image)
        {
            var result = await thumbnailService.GetImageStreamAsync(detection.HostId, ct);
            if (result is null) return NotFound();

            await using var stream = result.Value.stream;
            return await BuildDetectionCropResultAsync(detection, stream, max, context, longCache: true, ct);
        }

        return NotFound();
    }

    [HttpGet("video/{videoId:int}/caption/{captionId:int}")]
    public async Task<IActionResult> GetCaption(int videoId, int captionId, CancellationToken ct, [FromQuery] string? format = null)
    {
        var sourceVideoId = await ResolveSourceVideoIdAsync(videoId, ct);
        if (!sourceVideoId.HasValue) return NotFound();

        var caption = await db.VideoCaptions
            .Include(c => c.File)
            .FirstOrDefaultAsync(c => c.Id == captionId && c.File != null
                && db.Videos.Any(s => s.Id == sourceVideoId.Value && s.Files.Any(f => f.Id == c.FileId)), ct);

        if (caption?.File == null) return NotFound();

        var videoDir = Path.GetDirectoryName(caption.File.Path);
        if (videoDir == null) return NotFound();

        var captionPath = Path.Combine(videoDir, caption.Filename);
        if (!System.IO.File.Exists(captionPath)) return NotFound();

        var isSubRip = string.Equals(caption.CaptionType, "srt", StringComparison.OrdinalIgnoreCase);
        var stream = FileReadRace.TryOpenRead(captionPath, bufferSize: 8192, pathWasObserved: true);
        if (stream == null) return NotFound();

        MediaCache.Replaceable(Response);
        if (isSubRip && string.Equals(format, "vtt", StringComparison.OrdinalIgnoreCase))
        {
            Response.ContentType = "text/vtt; charset=utf-8";
            await using (stream)
                await SubRipCaptions.WriteWebVttAsync(stream, Response.Body, ct);
            return new EmptyResult();
        }

        return File(stream, isSubRip ? "application/x-subrip" : "text/vtt");
    }

    [HttpGet("video/{videoId:int}/captions")]
    public async Task<IActionResult> GetCaptions(int videoId, CancellationToken ct)
    {
        var sourceVideoId = await ResolveSourceVideoIdAsync(videoId, ct);
        if (!sourceVideoId.HasValue) return NotFound();

        var video = await db.Videos
            .Include(s => s.Files).ThenInclude(f => f.Captions)
            .FirstOrDefaultAsync(s => s.Id == sourceVideoId.Value, ct);

        if (video == null) return NotFound();

        var captions = video.Files
            .SelectMany(f => f.Captions)
            .Select(c => new { c.Id, c.LanguageCode, c.CaptionType, c.Filename })
            .ToList();

        return Ok(captions);
    }

    /// <summary>A subtitle track inside the video file, as WebVTT. The first request for a large file can take minutes.</summary>
    /// <param name="track">Zero-based position among the file's subtitle tracks. A track that holds pictures answers 422.</param>
    [HttpGet("video/{videoId:int}/subtitles/{track:int}")]
    public async Task<IActionResult> GetSubtitleTrack(int videoId, int track, [FromServices] SubtitleTrackService subtitles, CancellationToken ct, [FromQuery] int? fileId = null)
    {
        var file = await GetVideoFileAsync(videoId, fileId, ct);
        if (file == null) return NotFound();
        var path = FilesystemPaths.ToNativePath(file.Path);
        if (!System.IO.File.Exists(path)) return NotFound();

        var (status, webVtt) = await subtitles.GetWebVttAsync(file, path, track, ct);
        if (status == SubtitleTrackStatus.NoSuchTrack) return BadRequest($"The file has no subtitle track {track}");
        if (status == SubtitleTrackStatus.NotText) return UnprocessableEntity("The subtitle track holds pictures, not text");
        var stream = webVtt == null ? null : FileReadRace.TryOpenRead(webVtt, bufferSize: 8192, pathWasObserved: true);
        if (stream == null) return StatusCode(503, "The subtitles could not be read — check the server log");

        MediaCache.Replaceable(Response);
        return File(stream, "text/vtt; charset=utf-8");
    }

    // ===== Transcoding / HLS =====

    [HttpGet("video/{videoId:int}/transcode")]
    public async Task<IActionResult> TranscodeVideo(int videoId, [FromQuery] string? resolution, [FromQuery] double? start, CancellationToken ct, [FromQuery] int? fileId = null, [FromQuery] int? audioTrack = null)
    {
        var selected = await GetVideoFileAsync(videoId, fileId, ct);
        if (selected == null) return NotFound();
        var filePath = FilesystemPaths.ToNativePath(selected.Path);
        if (!System.IO.File.Exists(filePath)) return NotFound();
        if (audioTrack is { } track && !MayHaveAudioTrack(selected, track)) return NoSuchAudioTrack(track);

        var startSeconds = start.HasValue && double.IsFinite(start.Value) ? Math.Max(0, start.Value) : 0;
        var stream = await transcodeService.TranscodeToMp4Async(filePath, resolution, startSeconds, ct, audioTrack);
        // null = FFmpeg missing or the encode produced no output (e.g. a hardware-acceleration
        // pipeline that can't run on this host). Either way the server log has the FFmpeg error;
        // return a real failure status so the player doesn't sit on a dead 200 stream.
        if (stream == null) return StatusCode(503, "Transcoding failed — check the server log and your hardware-acceleration setting");

        Response.Headers["Accept-Ranges"] = "none";
        return File(stream, "video/mp4");
    }

    [HttpGet("video/{videoId:int}/hls/master.m3u8")]
    public async Task<IActionResult> GetHlsMasterPlaylist(int videoId, CancellationToken ct, [FromQuery] int? fileId = null)
    {
        var sourceVideoId = await ResolveSourceVideoIdAsync(videoId, ct);
        if (!sourceVideoId.HasValue) return NotFound();

        var selectedFileId = fileId ?? await db.Videos.Where(v => v.Id == sourceVideoId.Value).Select(v => v.PrimaryFileId).SingleOrDefaultAsync(ct);
        var file = await db.VideoFiles.SingleOrDefaultAsync(f => f.Id == selectedFileId && f.VideoId == sourceVideoId.Value, ct);
        if (file == null) return NotFound();

        var resolutions = transcodeService.GetAvailableResolutions(file.Width, file.Height);
        if (resolutions.Length == 0)
            resolutions = ["original"];

        // Build master playlist
        var lines = new List<string> { "#EXTM3U" };
        foreach (var res in resolutions)
        {
            var bw = res switch { "240p" => 400000, "360p" => 800000, "480p" => 1200000, "720p" => 2500000, "1080p" => 5000000, "1440p" => 8000000, "4K" => 15000000, _ => 5000000 };
            lines.Add($"#EXT-X-STREAM-INF:BANDWIDTH={bw},RESOLUTION={GetResForLabel(res)},NAME=\"{res}\"");
            lines.Add(AppendMediaAuthQuery(AppendFileQuery($"/api/stream/video/{videoId}/hls/{res}.m3u8", selectedFileId)));
        }

        MediaCache.Revalidate(Response);
        return Content(string.Join("\n", lines), "application/vnd.apple.mpegurl");
    }

    [HttpGet("video/{videoId:int}/hls/{profile}.m3u8")]
    public async Task<IActionResult> GetHlsPlaylist(int videoId, string profile, CancellationToken ct, [FromQuery] int? fileId = null, [FromQuery] double? start = null, [FromQuery] int? audioTrack = null)
    {
        // The profile becomes an output path and an ffmpeg argument, so only known ladder names pass.
        if (!TranscodeService.IsHlsProfile(profile)) return NotFound();

        var selected = await GetVideoFileAsync(videoId, fileId, ct);
        if (selected is null) return NotFound();
        var filePath = FilesystemPaths.ToNativePath(selected.Path);
        if (!System.IO.File.Exists(filePath)) return NotFound();

        if (audioTrack is { } track && !MayHaveAudioTrack(selected, track)) return NoSuchAudioTrack(track);

        var resolution = profile == "original" ? null : profile;
        var startSeconds = start.HasValue && double.IsFinite(start.Value) ? Math.Max(0, start.Value) : 0;
        var cacheId = -selected.Id;
        var manifest = await transcodeService.GenerateHlsManifestAsync(cacheId, filePath, resolution, startSeconds, ct, audioTrack);
        if (manifest == null) return StatusCode(503, "HLS generation failed — FFmpeg not found or error occurred");

        manifest = RewriteHlsSegmentUrls(manifest, videoId, resolution ?? "original", selected.Id);

        MediaCache.Revalidate(Response);
        return Content(manifest, "application/vnd.apple.mpegurl");
    }

    [HttpGet("video/{videoId:int}/hls/segment/{segment}")]
    public async Task<IActionResult> GetHlsSegment(int videoId, string segment, CancellationToken ct, [FromQuery] int? fileId = null)
    {
        var selected = await GetVideoFileAsync(videoId, fileId, ct);
        if (selected is null) return NotFound();
        var stream = await transcodeService.GetHlsSegmentAsync(-selected.Id, segment, ct);
        if (stream == null) return NotFound();

        MediaCache.Stable(Response);
        return File(stream, "video/mp2t");
    }

    [HttpGet("video/{videoId:int}/resolutions")]
    public async Task<IActionResult> GetAvailableResolutions(int videoId, CancellationToken ct, [FromQuery] int? fileId = null)
    {
        var sourceVideoId = await ResolveSourceVideoIdAsync(videoId, ct);
        if (!sourceVideoId.HasValue) return NotFound();

        var selectedFileId = fileId ?? await db.Videos.Where(v => v.Id == sourceVideoId.Value).Select(v => v.PrimaryFileId).SingleOrDefaultAsync(ct);
        var file = await db.VideoFiles.SingleOrDefaultAsync(f => f.Id == selectedFileId && f.VideoId == sourceVideoId.Value, ct);
        if (file == null) return NotFound();

        return Ok(transcodeService.GetAvailableResolutions(file.Width, file.Height));
    }

    private BadRequestObjectResult NoSuchAudioTrack(int audioTrack)
        => BadRequest($"The file has no audio track {audioTrack}");

    /// <summary>False when the scanned tracks rule the position out. A file scanned before tracks were read is left to ffmpeg.</summary>
    private static bool MayHaveAudioTrack(VideoFile file, int audioTrack)
        => audioTrack >= 0 && (file.ProbeMetadata?.AudioTracks is not { } tracks || audioTrack < tracks.Count);

    private async Task<VideoFile?> GetVideoFileAsync(int videoId, int? fileId, CancellationToken ct)
    {
        var sourceVideoId = await ResolveSourceVideoIdAsync(videoId, ct);
        if (!sourceVideoId.HasValue) return null;
        var selectedFileId = fileId ?? await db.Videos.Where(v => v.Id == sourceVideoId.Value).Select(v => v.PrimaryFileId).SingleOrDefaultAsync(ct);
        return await db.VideoFiles.SingleOrDefaultAsync(f => f.Id == selectedFileId && f.VideoId == sourceVideoId.Value, ct);
    }

    private string RewriteHlsSegmentUrls(string manifest, int videoId, string profile, int? fileId)
    {
        var segmentPrefix = profile + "_";
        var apiPrefix = $"/api/stream/video/{videoId}/hls/segment/";
        var lines = manifest.Replace("\r\n", "\n").Split('\n');
        for (var index = 0; index < lines.Length; index++)
        {
            var line = lines[index].TrimEnd('\r');
            if (line.StartsWith(segmentPrefix, StringComparison.Ordinal))
                lines[index] = AppendMediaAuthQuery(AppendFileQuery(apiPrefix + line, fileId));
        }

        return string.Join("\n", lines);
    }

    private static string AppendFileQuery(string url, int? fileId)
        => fileId.HasValue ? url + (url.Contains('?') ? "&" : "?") + $"fileId={fileId.Value}" : url;

    private string AppendMediaAuthQuery(string url)
    {
        var query = Request.Query;
        var values = new List<string>();
        AddQueryValue(values, query, "access_token");
        AddQueryValue(values, query, "share_token");
        AddQueryValue(values, query, "share_password");
        if (values.Count == 0)
            return url;

        var separator = url.Contains('?', StringComparison.Ordinal) ? '&' : '?';
        return url + separator + string.Join('&', values);
    }

    private static void AddQueryValue(List<string> values, IQueryCollection query, string key)
    {
        if (!query.TryGetValue(key, out var rawValues))
            return;

        foreach (var rawValue in rawValues)
        {
            if (string.IsNullOrEmpty(rawValue))
                continue;

            values.Add($"{Uri.EscapeDataString(key)}={Uri.EscapeDataString(rawValue)}");
        }
    }

    private int? ResolveSourceVideoId(int videoId)
        => db.Videos.AsNoTracking()
            .Where(video => video.Id == videoId)
            .Select(video => (int?)(video.ParentVideoId ?? video.Id))
            .FirstOrDefault();

    private async Task<int?> ResolveSourceVideoIdAsync(int videoId, CancellationToken ct)
    {
        var video = await db.Videos.AsNoTracking()
            .Where(item => item.Id == videoId)
            .Select(item => new { item.Id, item.ParentVideoId })
            .FirstOrDefaultAsync(ct);

        return video?.ParentVideoId ?? video?.Id;
    }

    private async Task<IActionResult> BuildDetectionCropResultAsync(Detection detection, Stream sourceStream, int? max, double? context, bool longCache, CancellationToken ct)
    {
        var output = await DetectionCropRenderer.RenderAsync(detection, sourceStream, max, context, ct);
        if (output is null)
            return NotFound();

        if (longCache) MediaCache.Stable(Response); else MediaCache.StandIn(Response);
        return File(output, "image/jpeg");
    }

    private static string GetResForLabel(string label) => label switch
    {
        "240p" => "426x240",
        "360p" => "640x360",
        "480p" => "854x480",
        "720p" => "1280x720",
        "1080p" => "1920x1080",
        "1440p" => "2560x1440",
        "4K" => "3840x2160",
        _ => "1920x1080"
    };
}
