using System.ComponentModel.DataAnnotations.Schema;

namespace Cove.Core.Entities;

public class Folder
{
    public int Id { get; set; }
    public string Path { get; set; } = string.Empty;
    public int? ParentFolderId { get; set; }
    public int? ZipFileId { get; set; }
    public DateTime ModTime { get; set; }
    public DateTime? ScanVerifiedAt { get; set; }
    public string? ScanSignature { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    // Navigation
    public Folder? ParentFolder { get; set; }
    public ICollection<Folder> SubFolders { get; set; } = [];
    public ICollection<BaseFileEntity> Files { get; set; } = [];
}

public abstract class BaseFileEntity
{
    public int Id { get; set; }
    public string Basename { get; set; } = string.Empty;
    public int ParentFolderId { get; set; }
    public int? ZipFileId { get; set; }
    public long Size { get; set; }
    public DateTime ModTime { get; set; }
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    // Denormalized full path (forward-slash form). Populated by CoveContext.SaveChanges
    // from ParentFolder.Path + "/" + Basename. Stored + btree-indexed so list endpoints
    // can sort/filter on path with an index instead of a per-row correlated subquery.
    public string Path { get; set; } = string.Empty;

    // Navigation
    public Folder? ParentFolder { get; set; }
    public ICollection<FileFingerprint> Fingerprints { get; set; } = [];

    public static string ComputePath(string? folderPath, string basename)
    {
        if (string.IsNullOrEmpty(folderPath))
            return basename;
        var normalized = folderPath.Replace('\\', '/');
        if (normalized.EndsWith('/'))
            return normalized + basename;
        return normalized + "/" + basename;
    }
}

public class VideoFile : BaseFileEntity
{
    public string Format { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }
    public double Duration { get; set; }
    public string VideoCodec { get; set; } = string.Empty;
    public string AudioCodec { get; set; } = string.Empty;
    public double FrameRate { get; set; }
    public long BitRate { get; set; }

    // Stream details beyond the columns above, kept as one JSON document so new values can be added
    // without a schema change.
    public VideoFileProbeMetadata ProbeMetadata { get; set; } = new();

    // Set when generation determined the source cannot be read — almost always an incomplete
    // download whose container still advertises the full duration. Generation skips such files
    // instead of spending tens of seconds per asset re-discovering the same failure on every run.
    // SourceUnreadableSize records the file size the verdict was made against: if the file later
    // changes size (the download finished, the file was replaced), the verdict no longer applies
    // and generation re-evaluates it.
    public DateTime? SourceUnreadableAt { get; set; }
    public string? SourceUnreadableReason { get; set; }
    public long? SourceUnreadableSize { get; set; }

    /// <summary>True when a previous generation run found this exact file unreadable.</summary>
    [NotMapped]
    public bool IsSourceKnownUnreadable
        => SourceUnreadableAt.HasValue && SourceUnreadableSize == Size;

    // FK to Video
    public int? VideoId { get; set; }
    public Video? Video { get; set; }

    // Navigation
    public ICollection<VideoCaption> Captions { get; set; } = [];
}

/// <summary>
/// Stream details read by ffprobe for a <see cref="VideoFile"/>, stored as a JSON document.
/// </summary>
public class VideoFileProbeMetadata
{
    /// <summary>
    /// The scanner's probe version when these values were read. A scan re-probes an unchanged file whose
    /// version is older than the current one, so a release that reads new or corrected values refreshes
    /// existing files without a forced rescan. 0 means the file was probed before probe versions existed.
    /// A file that cannot be re-probed, such as an incomplete download, keeps its values and its older version.
    /// </summary>
    public int ProbeVersion { get; set; }

    // Each value below is null when ffprobe did not report it or the file was probed by a version that did not
    // read it. The video values describe the same stream as VideoFile.VideoCodec.

    /// <summary>The video stream's codec tag, such as <c>hvc1</c>, <c>hev1</c> or <c>avc1</c>.</summary>
    public string? VideoCodecTag { get; set; }

    /// <summary>The codec profile as ffprobe names it, such as <c>Main 10</c> or <c>High</c>.</summary>
    public string? VideoProfile { get; set; }

    /// <summary>
    /// The codec level as ffprobe reports it: 41 for H.264 level 4.1, 30 times the level for HEVC (153 is 5.1),
    /// and AV1's seq_level_idx, where 0 is level 2.0.
    /// </summary>
    public int? VideoLevel { get; set; }

    /// <summary>The decoded pixel format, such as <c>yuv420p</c> or <c>yuv420p10le</c>.</summary>
    public string? PixelFormat { get; set; }

    /// <summary>Bits per colour sample: 8, 10 or 12.</summary>
    public int? BitDepth { get; set; }

    /// <summary>The transfer characteristic: <c>smpte2084</c> (HDR10/PQ) and <c>arib-std-b67</c> (HLG) mark HDR.</summary>
    public string? ColorTransfer { get; set; }

    /// <summary>The colour primaries, such as <c>bt709</c> or <c>bt2020</c>.</summary>
    public string? ColorPrimaries { get; set; }

    /// <summary>The video stream's own bit rate in bits per second, when the container records it.</summary>
    public long? VideoBitRate { get; set; }

    /// <summary>The field order: <c>progressive</c>, or <c>tt</c>, <c>bb</c>, <c>tb</c> or <c>bt</c> for interlaced video.</summary>
    public string? FieldOrder { get; set; }

    /// <summary>
    /// For MP4 and QuickTime files, whether the index (the <c>moov</c> box) precedes the media data, which lets
    /// playback start without first reading the end of the file. Null for other containers.
    /// </summary>
    public bool? IndexAtStart { get; set; }

    /// <summary>The file's audio streams in container order; empty when it has none.</summary>
    public List<VideoFileAudioTrack>? AudioTracks { get; set; }

    /// <summary>The file's embedded subtitle streams in container order; empty when it has none.</summary>
    public List<VideoFileSubtitleTrack>? SubtitleTracks { get; set; }
}

/// <summary>An audio stream inside a <see cref="VideoFile"/>.</summary>
public class VideoFileAudioTrack
{
    public string Codec { get; set; } = string.Empty;
    public string? Profile { get; set; }
    public int? Channels { get; set; }
    public string? ChannelLayout { get; set; }
    public int? SampleRate { get; set; }
    public long? BitRate { get; set; }
    /// <summary>The stream's language tag, usually an ISO 639-2 code such as <c>eng</c>.</summary>
    public string? Language { get; set; }
    public string? Title { get; set; }
    public bool IsDefault { get; set; }
    /// <summary>The file marks the track as commentary.</summary>
    public bool IsCommentary { get; set; }
    /// <summary>The file marks the track as dubbed or translated.</summary>
    public bool IsDub { get; set; }
    /// <summary>The file marks the track as the original language.</summary>
    public bool IsOriginal { get; set; }
    /// <summary>The file marks the track as made for people who are deaf or hard of hearing.</summary>
    public bool IsHearingImpaired { get; set; }
    /// <summary>The file marks the track as made for people who are blind or have low vision, such as an audio description.</summary>
    public bool IsVisualImpaired { get; set; }
}

/// <summary>An embedded subtitle stream inside a <see cref="VideoFile"/>.</summary>
public class VideoFileSubtitleTrack
{
    /// <summary>The subtitle codec, such as <c>mov_text</c>, <c>subrip</c>, <c>ass</c> or <c>hdmv_pgs_subtitle</c>.</summary>
    public string Codec { get; set; } = string.Empty;
    /// <summary>The stream's language tag, usually an ISO 639-2 code such as <c>eng</c>.</summary>
    public string? Language { get; set; }
    public string? Title { get; set; }
    public bool IsDefault { get; set; }
    public bool IsForced { get; set; }
    /// <summary>The file marks the track as commentary.</summary>
    public bool IsCommentary { get; set; }
    /// <summary>The file marks the track as dubbed or translated.</summary>
    public bool IsDub { get; set; }
    /// <summary>The file marks the track as the original language.</summary>
    public bool IsOriginal { get; set; }
    /// <summary>The file marks the track as made for people who are deaf or hard of hearing.</summary>
    public bool IsHearingImpaired { get; set; }
    /// <summary>The file marks the track as made for people who are blind or have low vision, such as an audio description.</summary>
    public bool IsVisualImpaired { get; set; }
}

public class ImageFile : BaseFileEntity
{
    public string Format { get; set; } = string.Empty;
    public int Width { get; set; }
    public int Height { get; set; }

    // FK to Image
    public int? ImageId { get; set; }
    public Image? Image { get; set; }
}

public class GalleryFile : BaseFileEntity
{
    // FK to Gallery
    public int? GalleryId { get; set; }
    public Gallery? Gallery { get; set; }
}

public class AudioFile : BaseFileEntity
{
    public string Format { get; set; } = string.Empty;
    public double Duration { get; set; }
    public string AudioCodec { get; set; } = string.Empty;
    public long BitRate { get; set; }
    public int? SampleRate { get; set; }
    public int? Channels { get; set; }
    public bool HasVideoTrack { get; set; }

    // FK to Audio
    public int? AudioId { get; set; }
    public Audio? Audio { get; set; }
}

public class TextFile : BaseFileEntity
{
    public string Format { get; set; } = string.Empty;
    public int? PageCount { get; set; }
    public int? WordCount { get; set; }
    public string? ExcerptText { get; set; }

    // FK to Text document
    public int? TextDocumentId { get; set; }
    public TextDocument? TextDocument { get; set; }
}

public class FileFingerprint
{
    public int Id { get; set; }
    public int FileId { get; set; }
    public string Type { get; set; } = string.Empty; // "oshash", "md5", "phash"
    public string Value { get; set; } = string.Empty;
    public BaseFileEntity? File { get; set; }
}

public class VideoCaption
{
    public int Id { get; set; }
    public int FileId { get; set; }
    public string LanguageCode { get; set; } = "00"; // ISO 639-1 or "00" for unknown
    public string CaptionType { get; set; } = "vtt"; // "vtt" or "srt"
    public string Filename { get; set; } = string.Empty; // Sidecar caption filename
    public VideoFile? File { get; set; }
}
