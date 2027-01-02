namespace Cove.Core.Interfaces;

public class CoveConfiguration
{
    public List<CovePath> CovePaths { get; set; } = [];
    public string DatabaseConnectionString { get; set; } = string.Empty;
    public string GeneratedPath { get; set; } = CoveDefaultPaths.GetDataSubdirectory("generated");
    public string CachePath { get; set; } = CoveDefaultPaths.GetDataSubdirectory("cache");
    // Where database/config backups are written. Empty => DataRoot/backups (back-compat). In Docker
    // this is pointed at the dedicated /backups bind mount so backups survive `docker compose down -v`.
    public string BackupPath { get; set; } = string.Empty;
    public string? FfmpegPath { get; set; }
    public string? FfprobePath { get; set; }
    public string Host { get; set; } = "0.0.0.0";
    public int Port { get; set; } = 5073;

    public const int DefaultRequestTimeoutSeconds = 15;
    public const int MaxRequestTimeoutSeconds = 3600;

    /// <summary>
    /// How long the browser waits for a normal request, in seconds; 0 means no limit. Any other value is moved
    /// into the range from the default to <see cref="MaxRequestTimeoutSeconds"/>. The database keeps its own limit.
    /// </summary>
    public int RequestTimeoutSeconds
    {
        get => _requestTimeoutSeconds;
        set => _requestTimeoutSeconds = value == 0 ? 0 : Math.Clamp(value, DefaultRequestTimeoutSeconds, MaxRequestTimeoutSeconds);
    }

    private int _requestTimeoutSeconds = DefaultRequestTimeoutSeconds;

    // Default for a fresh install: leave ~3 logical processors free for the UI and the
    // rest of the system, and use the rest. On a typical 8-core/16-thread machine that
    // is 13; floored at 1 so low-core machines still work. Users can override this.
    public int MaxParallelTasks { get; set; } = System.Math.Max(1, System.Environment.ProcessorCount - 3);
    // Reserve headroom for the OS, PostgreSQL and other jobs. This is a ceiling on
    // resident vector blocks, not a reservation at startup.
    public static int VisualSearchMemoryLimitMb => (int)Math.Clamp(
        GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (4L * 1024 * 1024) * 3, 64L, int.MaxValue);
    private int _visualSearchMemoryMb = (int)Math.Min(8192L,
        GC.GetGCMemoryInfo().TotalAvailableMemoryBytes / (4L * 1024 * 1024));
    public int VisualSearchMemoryMb
    {
        get => Volatile.Read(ref _visualSearchMemoryMb);
        set => Volatile.Write(ref _visualSearchMemoryMb, Math.Clamp(value, 0, VisualSearchMemoryLimitMb));
    }
    public int MaxConcurrentDownloads { get; set; } = 3;
    /// <summary>Highest frame height a download may ask for when a request wants the best available quality. 0 means no limit.</summary>
    public int MaxDownloadHeight { get; set; }
    public List<DownloaderPathOverride> DownloaderPathOverrides { get; set; } = [];
    // Site logins downloaders use for content that requires a signed-in account (e.g. higher resolutions).
    public List<DownloaderSiteCredential> DownloaderSiteCredentials { get; set; } = [];
    public bool CalculateMd5 { get; set; }
    // When enabled (default), a scan that finds a file at a new path first checks whether its content
    // (byte-identical oshash) already exists in the library. If a matching record's old location is gone,
    // the file MOVED/was renamed and that record is re-pointed (keeping its entity, tags, fingerprints).
    // If an identical file still exists on disk, the new file is a DUPLICATE and is attached as an extra
    // file of that existing entity rather than creating a separate one. Only matches byte-identical files;
    // disable to force every new path to be treated as a brand-new entity.
    public bool EnableMoveDetection { get; set; } = true;
    /// <summary>
    /// Whether a scan reads the technical details of an unchanged video again when a new release reads more of
    /// them or reads them better. A very large library can turn this off. The videos keep the version of their
    /// details, so they catch up at the first scan after it is turned on again.
    /// </summary>
    public bool UpdateVideoDetailsAfterUpgrade { get; set; } = true;
    public List<string> VideoExtensions { get; set; } = [".m4v", ".mp4", ".mov", ".wmv", ".avi", ".mpg", ".mpeg", ".rmvb", ".rm", ".flv", ".asf", ".mkv", ".webm", ".f4v"];
    public List<string> ImageExtensions { get; set; } = [".png", ".jpg", ".jpeg", ".gif", ".webp", ".avif"];
    public List<string> GalleryExtensions { get; set; } = [".zip", ".cbz"];
    public List<string> AudioExtensions { get; set; } = [".mp3", ".m4a", ".m4b", ".flac", ".wav", ".ogg", ".oga", ".opus", ".aac", ".alac", ".aif", ".aiff", ".wma", ".mka", ".weba", ".amr"];
    public List<string> TextExtensions { get; set; } = [".txt", ".md", ".markdown", ".pdf", ".epub", ".rtf", ".nfo", ".log", ".srt", ".vtt", ".ass", ".ssa", ".lrc", ".html", ".htm"];
    public List<string> ExcludePatterns { get; set; } = [];
    public List<string> ExcludeImagePatterns { get; set; } = [];
    public List<string> ExcludeGalleryPatterns { get; set; } = [];
    public bool CreateGalleriesFromFolders { get; set; }
    public bool WriteImageThumbnails { get; set; } = true;
    public bool CreateImageClipsFromVideos { get; set; }
    public string GalleryCoverRegex { get; set; } = "(poster|cover|folder|board)\\.[^\\.]+$";
    public bool DeleteGeneratedDefault { get; set; } = true;
    // Transcoding / hardware acceleration
    public int MaxStreamingTranscodeSize { get; set; } // 0 = original
    // Unified hardware-acceleration policy. "off" = CPU only; "auto" = detect and use the best verified
    // accelerator, always falling back to CPU; or a specific accelerator: "nvenc", "qsv", "vaapi", "amf",
    // "videotoolbox". Drives BOTH the video encoder (live transcode + preview generation) AND in-process
    // ("managed") hardware decode. Replaces the old EnableFfmpegHwAccel + TranscodeHardwareAcceleration split.
    public string HardwareAcceleration { get; set; } = "auto";
    // Max concurrent hardware-encode sessions. Consumer NVENC GPUs cap simultaneous encode sessions;
    // 0 = use the built-in safe default. Software (libx264) encodes are never throttled.
    public int HardwareEncodeSessionLimit { get; set; }
    // Optional raw ffmpeg overrides for power users. FfmpegInputArgs = decode/input side (e.g. a specific
    // -hwaccel); FfmpegOutputArgs = encode side for live transcode. Empty => Cove builds them automatically
    // from HardwareAcceleration. Replaces the old Transcode/LiveTranscode Input/Output args quartet.
    public string? FfmpegInputArgs { get; set; }
    public string? FfmpegOutputArgs { get; set; }
    // Preview generation
    public string PreviewPreset { get; set; } = "slow"; // ultrafast, veryfast, fast, medium, slow, slower, veryslow
    public string PreviewAudio { get; set; } = "false"; // true, false
    // Logging
    public string LogLevel { get; set; } = "Info"; // Trace, Debug, Info, Warning, Error
    public InterfaceConfig Interface { get; set; } = new();
    public UiConfig Ui { get; set; } = new();
    public ScrapingConfig Scraping { get; set; } = new();
    public AuthConfig Auth { get; set; } = new();
    public PostgresConfig Postgres { get; set; } = new();
    public UpdatesConfig Updates { get; set; } = new();
    public FileHealthConfig FileHealth { get; set; } = new();
    public List<string> ExtensionPaths { get; set; } = [CoveDefaultPaths.GetDataSubdirectory("plugins")];
    public Dictionary<string, Dictionary<string, object?>> PluginConfigurations { get; set; } = [];
    public HashSet<string> DisabledPlugins { get; set; } = [];
}

public class CovePath
{
    public string Path { get; set; } = string.Empty;
    public bool ExcludeVideo { get; set; }
    public bool ExcludeImage { get; set; }
    public bool ExcludeAudio { get; set; }
    public bool ExcludeText { get; set; }
    /// <summary>
    /// The folder lives on an external or network drive that is regularly disconnected. File Health does not
    /// report the folder as a problem while it cannot be reached.
    /// </summary>
    public bool MayBeOffline { get; set; }
}

/// <summary>Which File Health checks run and where their issues show.</summary>
public class FileHealthConfig
{
    /// <summary>Per-check settings keyed by check id. A check without an entry is enabled and shown on videos.</summary>
    public Dictionary<string, FileHealthCheckConfig> Checks { get; set; } = [];
}

public class FileHealthCheckConfig
{
    /// <summary>The check can be run, and scans and generation record its findings.</summary>
    public bool Enabled { get; set; } = true;
    /// <summary>Open issues of the check appear on video cards and video pages. Has no effect while the check is disabled.</summary>
    public bool ShowOnVideos { get; set; } = true;
    /// <summary>When the check was last turned back on. Its issues not seen since then are stale.</summary>
    public DateTime? EnabledAt { get; set; }
}

public class DownloaderPathOverride
{
    public string DownloaderId { get; set; } = string.Empty;
    public string? Site { get; set; }
    public string Path { get; set; } = string.Empty;
}

public class DownloaderSiteCredential
{
    public string Id { get; set; } = Guid.NewGuid().ToString("n");
    // Host the login applies to (e.g. "pornhub.com"); it also covers subdomains.
    public string Site { get; set; } = string.Empty;
    public string Username { get; set; } = string.Empty;
    public string Password { get; set; } = string.Empty;
    // When the downloader settings holding this login were last saved. Downloaders that pause a login after a
    // failed sign-in treat a newer save as the person saying "try again".
    public DateTime? SavedAt { get; set; }
}

public class AuthConfig
{
    public bool Enabled { get; set; }
    public string? Username { get; set; }
    public string? HashedPassword { get; set; } // bcrypt hash
    public string? ApiKey { get; set; }
    public string JwtSecret { get; set; } = GenerateJwtSecret();
    public int AccessTokenMinutes { get; set; } = 15;
    public int RefreshTokenDays { get; set; } = 30;
    public bool AllowAnonymousShareLinks { get; set; } = true;
    public List<string> KnownProxies { get; set; } = [];
    /// <summary>
    /// Hostnames that are considered trusted even when auth is disabled. When the
    /// request's Host (or X-Forwarded-Host) matches one of these, the auth-disabled
    /// failsafe is not tripped, regardless of the client IP. This lets an operator
    /// intentionally run Cove with authentication disabled behind a trusted reverse
    /// proxy on a custom public hostname. Supports exact hostnames, a leading
    /// wildcard ("*.example.com" matches subdomains), or "*" to trust any host.
    /// </summary>
    public List<string> TrustedHosts { get; set; } = [];
    /// <summary>
    /// When true, every controller action MUST declare a permission policy via
    /// [RequiresPermission], [AllowWithoutPermission], or [AllowAnonymous]; actions
    /// without any are rejected with 403.
    /// </summary>
    public bool EnforceDefaultDeny { get; set; } = true;

    private static string GenerateJwtSecret()
        => Convert.ToBase64String(System.Security.Cryptography.RandomNumberGenerator.GetBytes(32));
}

public class PostgresConfig
{
    public bool Managed { get; set; } = true; // If true, app manages its own PG instance
    public string? DataPath { get; set; } // Where to store PG data when managed
    public int Port { get; set; } = 5433; // Use non-default port to avoid conflicts
    public string Database { get; set; } = "cove";
    public string? ConnectionString { get; set; } // Override: use external PG

    /// <summary>
    /// Where the managed PostgreSQL downloads its binaries from on first run: the manifest of a
    /// "Build PostgreSQL Payload" release. Unset means the release on Cove's own GitHub repository for
    /// the PostgreSQL version this build manages; set it to test a payload before publishing it.
    /// </summary>
    public string? PayloadManifestUrl { get; set; }

    /// <summary>
    /// Memory the managed PostgreSQL keeps for caching database pages (its <c>shared_buffers</c>), in MB.
    /// More keeps a large library's lists fast after other work has pushed them out of the operating
    /// system's file cache, at the cost of that memory being held while Cove runs. Applied on restart.
    /// </summary>
    public int SharedBuffersMb { get; set; } = DefaultSharedBuffersMb;

    public const int DefaultSharedBuffersMb = 128;
    public const int MinSharedBuffersMb = 32;
    public const int MaxSharedBuffersMb = 32768;
}

/// <summary>
/// Cove's own update checks and, for native installs, applying updates. The feed URLs are read from
/// <c>Cove:Updates:FeedBaseUrl</c> / <c>Cove:Updates:ApiBaseUrl</c> configuration and are not persisted here.
/// </summary>
public class UpdatesConfig
{
    public bool CheckEnabled { get; set; } = true;
    /// <summary>"auto" (follow the running build), "stable", "prerelease", or "nightly".</summary>
    public string Channel { get; set; } = "auto";
    public int CheckIntervalHours { get; set; } = 12;
    /// <summary>Server-wide switch for the "update available" banner.</summary>
    public bool ShowBanner { get; set; } = true;
    /// <summary>"off", "safe" (same major version and no new database migrations), or "all".</summary>
    public string AutoUpdate { get; set; } = "off";
    /// <summary>Local time window "HH:mm-HH:mm" in which an automatic update may start.</summary>
    public string AutoUpdateWindow { get; set; } = "03:00-05:00";
}

public class InterfaceConfig
{
    public static readonly string[] LegacyDefaultMenuItems =
    [
        "videos",
        "images",
        "performers",
        "galleries",
        "studios",
        "tags",
        "groups",
        "audios",
        "texts"
    ];

    public static readonly string[] SegmentsDefaultMenuItems =
    [
        "videos",
        "segments",
        "images",
        "performers",
        "galleries",
        "studios",
        "tags",
        "groups"
    ];

    public static readonly string[] FacesDefaultMenuItems =
    [
        "videos",
        "segments",
        "images",
        "faces",
        "performers",
        "galleries",
        "studios",
        "tags",
        "groups"
    ];

    public static readonly string[] DefaultMenuItems =
    [
        "videos",
        "images",
        "audios",
        "texts",
        "galleries",
        "segments",
        "performers",
        "tags",
        "groups",
        "studios"
    ];

    public string? Language { get; set; } = "en-US";
    public List<string> MenuItems { get; set; } = [.. DefaultMenuItems];
    public bool HandyConnectionEnabled { get; set; }
    public string? HandyKey { get; set; }
    public int? DefaultDurationForImages { get; set; }
    public bool DisableDropdownCreatePerformer { get; set; }
    public bool DisableDropdownCreateStudio { get; set; }
    public bool DisableDropdownCreateTag { get; set; }
}

public class UiConfig
{
    public string? Title { get; set; }
    public string? FaviconPath { get; set; }
    /// <summary>Path or uploaded asset used as the app logo in the top-left of the navbar. Null = built-in Cove logo.</summary>
    public string? LogoPath { get; set; }
    public bool TroubleshootingModeEnabled { get; set; }
    /// <summary>
    /// Hides adult-oriented fields and features in the interface, for libraries that hold no adult content.
    /// It only changes what the interface shows: stored data and the API are unaffected.
    /// </summary>
    public bool SfwMode { get; set; }
    public bool AbbreviateCounters { get; set; }
    public RatingSystemOptions RatingSystemOptions { get; set; } = new();
    public bool ShowStudioAsText { get; set; }
    public string? CustomCss { get; set; }
    public string? CustomJs { get; set; }
    public bool EnableCSSCustomization { get; set; }
    public bool EnableJSCustomization { get; set; }
    public string? CustomLocalesPath { get; set; }
    // Video Player
    public bool AutostartVideo { get; set; } = true;
    public bool AutostartVideoOnPlaySelected { get; set; } = true;
    public bool AutoplayOnListClick { get; set; }
    public int MaxLoopDuration { get; set; }
    public bool AlwaysResumeOnPlayback { get; set; } = true;
    public double PlayerVideoStartPercent { get; set; }
    public double PlayerVideoStartMinDuration { get; set; }
    public bool ContinuePlaylistDefault { get; set; }
    public bool ShowAbLoopControls { get; set; } = true;
    /// <summary>Shows the row of sprite thumbnails under the video detail player.</summary>
    public bool ShowScrubberSprites { get; set; } = true;
    // Search and lists
    /// <summary>Typing a search switches a list to relevance order. Off keeps the list's current sort.</summary>
    public bool SortSearchesByRelevance { get; set; } = true;
    // Preview
    public bool SoundOnPreview { get; set; }
    public double PreviewSegmentDuration { get; set; } = 0.75;
    public int PreviewSegments { get; set; } = 12;
    public string PreviewExcludeStart { get; set; } = "0";
    public string PreviewExcludeEnd { get; set; } = "0";
    // Wall
    public bool WallShowTitle { get; set; } = true;
    public int WallPlayback { get; set; } = 1; // 0=Audio, 1=Silent
    public string WallPreviewType { get; set; } = "video";
    public string ImageObjectFit { get; set; } = "contain";
    public string VideoObjectFit { get; set; } = "cover";
    public string FeedVideoSource { get; set; } = "preview";
    public bool FeedVideoSound { get; set; }
    public double FeedVideoStartPercent { get; set; }
    public double FeedVideoStartMinDuration { get; set; }
    // Lightbox
    public bool DeleteFileDefault { get; set; }
    public int SlideshowDelay { get; set; } = 5000;
    // Video list
    public bool NoBrowser { get; set; }
    public bool NotificationsEnabled { get; set; } = true;
    public Dictionary<string, string> KeybindingOverrides { get; set; } = [];
}

public enum RatingSystemType
{
    Stars,
    Decimal,
}

public enum RatingStarPrecision
{
    Full,
    Half,
    Quarter,
    Tenth,
}

public class RatingSystemOptions
{
    public RatingSystemType Type { get; set; } = RatingSystemType.Stars;
    public RatingStarPrecision StarPrecision { get; set; } = RatingStarPrecision.Full;
}

public class ScrapingConfig
{
    public List<string> ScraperDirectories { get; set; } = [CoveDefaultPaths.GetDataSubdirectory("scrapers")];
    public List<MetadataServerInstance> MetadataServers { get; set; } = [];
    public List<ScraperPreference> ScraperPreferences { get; set; } = [];
    public IdentifyDefaultsConfig IdentifyDefaults { get; set; } = new();
    public ScrapeApplyDefaultsConfig ScrapeApplyDefaults { get; set; } = new();
    public MetadataBatchDefaultsConfig MetadataBatchDefaults { get; set; } = new();
}

public class ScraperPreference
{
    public string EntityType { get; set; } = string.Empty;
    public string Site { get; set; } = string.Empty;
    public string ScraperId { get; set; } = string.Empty;
}

public class IdentifyDefaultsConfig
{
    public bool CreateTags { get; set; } = true;
    public bool CreatePerformers { get; set; } = true;
    public bool CreateStudios { get; set; } = true;
    public bool MarkOrganized { get; set; }
    // The confidence, in percent, a candidate must reach before a research run applies it without a
    // person looking. One number replaces the three guards below.
    public int AutoApplyMinConfidence { get; set; } = 95;
    // What a research run does when the same scene is found on several metadata servers, which are
    // tried in the order they are configured or selected: IdentifyMultipleServerModes.
    public string MultipleServers { get; set; } = IdentifyMultipleServerModes.FillGaps;
    // No longer read. Kept so saved configuration still loads and shipped extensions still bind;
    // confidence (AutoApplyMinConfidence) decides instead.
    public int? AutoApplyMinFingerprintMatches { get; set; } = 4;
    public int? AutoApplyMaxDurationDifferenceSeconds { get; set; } = 5;
    public int? AutoApplyMaxPhashDistance { get; set; }
}

public static class IdentifyMultipleServerModes
{
    /// <summary>Everything from the first server that has the scene; the others are only linked.</summary>
    public const string First = "first";
    /// <summary>The first server's record, with fields it leaves empty filled from the next.</summary>
    public const string FillGaps = "fill-gaps";
    /// <summary>As fill-gaps, and tags, performers and URLs from every server are combined.</summary>
    public const string Merge = "merge";

    public static string Normalize(string? value) => value?.Trim().ToLowerInvariant() switch
    {
        First => First,
        Merge => Merge,
        _ => FillGaps,
    };
}

public class ScrapeApplyDefaultsConfig
{
    public bool CreateMissingTags { get; set; }
    public bool CreateMissingPerformers { get; set; }
    public bool CreateMissingStudio { get; set; }
    public bool MarkOrganized { get; set; }
    public bool HydratePerformers { get; set; }
}

public class MetadataBatchDefaultsConfig
{
    public bool RefreshAlreadyTagged { get; set; }
    public bool CreateParentStudios { get; set; } = true;
    public List<string> ExcludeFields { get; set; } = [];
}

public class MetadataServerInstance
{
    public string Endpoint { get; set; } = string.Empty;
    public string ApiKey { get; set; } = string.Empty;
    public string Name { get; set; } = string.Empty;
    public int MaxRequestsPerMinute { get; set; } = 240;

    /// <summary>The User-Agent sent to this server; empty sends Cove's own.</summary>
    public string UserAgent { get; set; } = string.Empty;
}

public static class CoveDefaultPaths
{
    public const string DataRootEnvironmentVariable = "COVE_HOME";

    public static string GetDataRoot()
    {
        var configured = Environment.GetEnvironmentVariable(DataRootEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(configured))
            return Path.GetFullPath(Environment.ExpandEnvironmentVariables(configured.Trim()));

        // On Linux and macOS this is $XDG_DATA_HOME or $HOME/.local/share, and empty when neither is set
        // (a container console entered with no HOME, for example). The relative "cove" that Path.Combine
        // would then give resolves against each process's own working directory, so Cove and the
        // PostgreSQL tools it runs would each look for the data somewhere else.
        var localAppData = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);
        if (string.IsNullOrWhiteSpace(localAppData))
            throw new InvalidOperationException(
                $"Cove cannot find a home directory for its data: neither {DataRootEnvironmentVariable} nor HOME is set. " +
                $"Set {DataRootEnvironmentVariable} to the directory Cove should keep its data in.");

        return Path.Combine(localAppData, "cove");
    }

    public static string GetDataSubdirectory(string name)
    {
        return Path.Combine(GetDataRoot(), name);
    }

    public static string ResolveDataPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
            return GetDataRoot();

        var expanded = Environment.ExpandEnvironmentVariables(path.Trim());
        return Path.IsPathRooted(expanded)
            ? Path.GetFullPath(expanded)
            : Path.GetFullPath(Path.Combine(GetDataRoot(), expanded));
    }
}

