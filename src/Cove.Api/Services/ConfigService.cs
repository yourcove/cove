using System.Text.Json;
using System.Text.Json.Serialization;
using Cove.Core.DTOs;
using Cove.Core.Interfaces;

namespace Cove.Api.Services;

/// <summary>
/// Persists user-editable configuration to a JSON file alongside the app.
/// The config file is loaded at startup and merged with appsettings.json,
/// with the user config taking precedence, except for the ffmpeg paths (see <see cref="SavedFfmpegPaths"/>).
/// </summary>
public class ConfigService
{
    private readonly CoveConfiguration _config;
    private readonly ILogger<ConfigService> _logger;
    private readonly string _configPath;
    private readonly JsonSerializerOptions _jsonOpts = new()
    {
        WriteIndented = true,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };
    private readonly SemaphoreSlim _lock = new(1, 1);
    // The paths last read from the file, so a save does not lose them when a hand edit left it malformed.
    private SavedFfmpegPaths _savedFfmpegPaths = SavedFfmpegPaths.None;

    public ConfigService(CoveConfiguration config, ILogger<ConfigService> logger)
        : this(config, logger, Path.Combine(CoveDefaultPaths.GetDataRoot(), "cove-config.json"))
    {
    }

    internal ConfigService(
        CoveConfiguration config,
        ILogger<ConfigService> logger,
        string configPath)
    {
        _config = config;
        _logger = logger;
        _configPath = configPath;
        Directory.CreateDirectory(Path.GetDirectoryName(configPath)
            ?? throw new ArgumentException("The configuration path requires a parent directory.", nameof(configPath)));
    }

    public string ConfigPath => _configPath;

    private static readonly HashSet<string> ValidHardwareAccelerations = new(StringComparer.OrdinalIgnoreCase)
    { "off", "auto", "nvenc", "qsv", "vaapi", "amf", "videotoolbox" };

    private static string NormalizeHardwareAcceleration(string? value)
    {
        var v = value?.Trim().ToLowerInvariant();
        if (string.IsNullOrEmpty(v)) return "auto";
        // Back-compat: the old encoder setting used "none" to mean "auto-detect a hardware encoder".
        if (v == "none") return "auto";
        return ValidHardwareAccelerations.Contains(v) ? v : "auto";
    }

    /// <summary>Derive the unified HardwareAcceleration value from a legacy saved config. The old model
    /// pinned an encoder via TranscodeHardwareAcceleration ("none" meant auto-detect) and toggled in-process
    /// decode separately via EnableFfmpegHwAccel; the unified "auto" covers both (and always falls back to
    /// CPU), so a legacy pin maps straight across and everything else becomes "auto".</summary>
    private static string? MigrateLegacyHardwareAcceleration(CoveConfigDto dto)
    {
#pragma warning disable CS0618 // legacy fields read only for one-time migration
        return string.IsNullOrWhiteSpace(dto.TranscodeHardwareAcceleration) ? null : dto.TranscodeHardwareAcceleration;
#pragma warning restore CS0618
    }

    private static string? FirstNonBlank(params string?[] values)
    {
        foreach (var v in values)
            if (!string.IsNullOrWhiteSpace(v)) return v;
        return null;
    }

    private static List<DownloaderSiteCredential> BuildDownloaderSiteCredentials(
        IEnumerable<DownloaderSiteCredentialDto> submitted,
        IEnumerable<DownloaderSiteCredential> stored)
    {
        var storedPasswords = stored
            .Where(credential => !string.IsNullOrEmpty(credential.Id))
            .GroupBy(credential => credential.Id, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.First().Password, StringComparer.Ordinal);
        var savedAt = DateTime.UtcNow;

        return submitted
            .Where(credential => !string.IsNullOrWhiteSpace(credential.Site) && !string.IsNullOrWhiteSpace(credential.Username))
            .Select(credential =>
            {
                var id = string.IsNullOrWhiteSpace(credential.Id) ? Guid.NewGuid().ToString("n") : credential.Id.Trim();
                // The config API never returns passwords, so a save without one keeps the password stored for this login.
                var password = !string.IsNullOrEmpty(credential.Password)
                    ? credential.Password
                    : storedPasswords.GetValueOrDefault(id, string.Empty);
                return new DownloaderSiteCredential
                {
                    Id = id,
                    Site = credential.Site.Trim(),
                    Username = credential.Username.Trim(),
                    Password = password,
                    SavedAt = savedAt,
                };
            })
            .ToList();
    }

    /// <summary>Get the current effective configuration as a DTO.</summary>
    public CoveConfigDto GetConfig()
    {
        var cfg = _config;
        return new CoveConfigDto
        {
            CovePaths = cfg.CovePaths.Select(p => new CovePathDto
            {
                Path = p.Path,
                ExcludeVideo = p.ExcludeVideo,
                ExcludeImage = p.ExcludeImage,
                ExcludeAudio = p.ExcludeAudio,
                ExcludeText = p.ExcludeText,
                MayBeOffline = p.MayBeOffline,
            }).ToList(),
            GeneratedPath = cfg.GeneratedPath,
            CachePath = cfg.CachePath,
            Host = cfg.Host,
            Port = cfg.Port,
            DatabaseCacheMb = cfg.Postgres.SharedBuffersMb,
            VisualSearchMemoryMb = cfg.VisualSearchMemoryMb,
            RequestTimeoutSeconds = cfg.RequestTimeoutSeconds,
            MaxParallelTasks = cfg.MaxParallelTasks,
            MaxConcurrentDownloads = cfg.MaxConcurrentDownloads,
            MaxDownloadHeight = cfg.MaxDownloadHeight,
            DownloaderPathOverrides = cfg.DownloaderPathOverrides
                .Select(overridePath => new DownloaderPathOverrideDto
                {
                    DownloaderId = overridePath.DownloaderId,
                    Site = overridePath.Site,
                    Path = overridePath.Path,
                })
                .ToList(),
            DownloaderSiteCredentials = cfg.DownloaderSiteCredentials
                .Select(credential => new DownloaderSiteCredentialDto
                {
                    Id = credential.Id,
                    Site = credential.Site,
                    Username = credential.Username,
                    Password = credential.Password,
                    HasPassword = !string.IsNullOrEmpty(credential.Password),
                })
                .ToList(),
            CalculateMd5 = cfg.CalculateMd5,
            FfmpegPath = cfg.FfmpegPath,
            FfprobePath = cfg.FfprobePath,
            MaxStreamingTranscodeSize = cfg.MaxStreamingTranscodeSize,
            HardwareAcceleration = cfg.HardwareAcceleration,
            HardwareEncodeSessionLimit = cfg.HardwareEncodeSessionLimit,
            FfmpegInputArgs = cfg.FfmpegInputArgs,
            FfmpegOutputArgs = cfg.FfmpegOutputArgs,
            PreviewPreset = cfg.PreviewPreset,
            PreviewAudio = cfg.PreviewAudio,
            VideoExtensions = cfg.VideoExtensions,
            ImageExtensions = cfg.ImageExtensions,
            GalleryExtensions = cfg.GalleryExtensions,
            AudioExtensions = cfg.AudioExtensions,
            TextExtensions = cfg.TextExtensions,
            ExcludePatterns = cfg.ExcludePatterns,
            ExcludeImagePatterns = cfg.ExcludeImagePatterns,
            ExcludeGalleryPatterns = cfg.ExcludeGalleryPatterns,
            CreateGalleriesFromFolders = cfg.CreateGalleriesFromFolders,
            UpdateVideoDetailsAfterUpgrade = cfg.UpdateVideoDetailsAfterUpgrade,
            WriteImageThumbnails = cfg.WriteImageThumbnails,
            CreateImageClipsFromVideos = cfg.CreateImageClipsFromVideos,
            GalleryCoverRegex = cfg.GalleryCoverRegex,
            DeleteGeneratedDefault = cfg.DeleteGeneratedDefault,
            LogLevel = cfg.LogLevel,
            Interface = new InterfaceConfigDto
            {
                Language = cfg.Interface.Language,
                MenuItems = NormalizeMenuItems(cfg.Interface.MenuItems),
                HandyConnectionEnabled = cfg.Interface.HandyConnectionEnabled,
                HandyKey = cfg.Interface.HandyKey,
                DefaultDurationForImages = cfg.Interface.DefaultDurationForImages,
                DisableDropdownCreatePerformer = cfg.Interface.DisableDropdownCreatePerformer,
                DisableDropdownCreateStudio = cfg.Interface.DisableDropdownCreateStudio,
                DisableDropdownCreateTag = cfg.Interface.DisableDropdownCreateTag,
            },
            Ui = GetUiConfig(),
            Security = new SecurityConfigDto
            {
                Enabled = cfg.Auth.Enabled,
                Username = cfg.Auth.Username,
                AllowAnonymousShareLinks = cfg.Auth.AllowAnonymousShareLinks,
                EnforceDefaultDeny = cfg.Auth.EnforceDefaultDeny,
                KnownProxies = cfg.Auth.KnownProxies,
                TrustedHosts = cfg.Auth.TrustedHosts,
            },
            Scraping = new ScrapingConfigDto
            {
                ScraperDirectories = cfg.Scraping.ScraperDirectories,
                MetadataServers = cfg.Scraping.MetadataServers
                    .Select(box => new MetadataServerDto
                    {
                        Endpoint = box.Endpoint,
                        ApiKey = box.ApiKey,
                        Name = box.Name,
                        MaxRequestsPerMinute = box.MaxRequestsPerMinute,
                        UserAgent = box.UserAgent,
                    })
                    .ToList(),
                ScraperPreferences = cfg.Scraping.ScraperPreferences
                    .Select(preference => new ScraperPreferenceDto
                    {
                        EntityType = preference.EntityType,
                        Site = preference.Site,
                        ScraperId = preference.ScraperId,
                    })
                    .ToList(),
                IdentifyDefaults = new IdentifyDefaultsConfigDto
                {
                    CreateTags = cfg.Scraping.IdentifyDefaults.CreateTags,
                    CreatePerformers = cfg.Scraping.IdentifyDefaults.CreatePerformers,
                    CreateStudios = cfg.Scraping.IdentifyDefaults.CreateStudios,
                    MarkOrganized = cfg.Scraping.IdentifyDefaults.MarkOrganized,
                    AutoApplyMinConfidence = Math.Clamp(cfg.Scraping.IdentifyDefaults.AutoApplyMinConfidence, 0, 100),
                    MultipleServers = IdentifyMultipleServerModes.Normalize(cfg.Scraping.IdentifyDefaults.MultipleServers),
                    AutoApplyMinFingerprintMatches = cfg.Scraping.IdentifyDefaults.AutoApplyMinFingerprintMatches,
                    AutoApplyMaxDurationDifferenceSeconds = cfg.Scraping.IdentifyDefaults.AutoApplyMaxDurationDifferenceSeconds,
                    AutoApplyMaxPhashDistance = cfg.Scraping.IdentifyDefaults.AutoApplyMaxPhashDistance,
                },
                ScrapeApplyDefaults = new ScrapeApplyDefaultsConfigDto
                {
                    CreateMissingTags = cfg.Scraping.ScrapeApplyDefaults.CreateMissingTags,
                    CreateMissingPerformers = cfg.Scraping.ScrapeApplyDefaults.CreateMissingPerformers,
                    CreateMissingStudio = cfg.Scraping.ScrapeApplyDefaults.CreateMissingStudio,
                    MarkOrganized = cfg.Scraping.ScrapeApplyDefaults.MarkOrganized,
                    HydratePerformers = cfg.Scraping.ScrapeApplyDefaults.HydratePerformers,
                },
                MetadataBatchDefaults = new MetadataBatchDefaultsConfigDto
                {
                    RefreshAlreadyTagged = cfg.Scraping.MetadataBatchDefaults.RefreshAlreadyTagged,
                    CreateParentStudios = cfg.Scraping.MetadataBatchDefaults.CreateParentStudios,
                    ExcludeFields = [.. cfg.Scraping.MetadataBatchDefaults.ExcludeFields],
                },
            },
            Updates = GetUpdatesConfig(),
            FileHealth = GetFileHealthConfig(),
            PluginConfigurations = cfg.PluginConfigurations,
            DisabledPlugins = [.. cfg.DisabledPlugins],
        };
    }

    public UpdatesConfigDto GetUpdatesConfig()
    {
        var updates = _config.Updates;
        return new UpdatesConfigDto
        {
            CheckEnabled = updates.CheckEnabled,
            Channel = updates.Channel,
            CheckIntervalHours = updates.CheckIntervalHours,
            ShowBanner = updates.ShowBanner,
            AutoUpdate = updates.AutoUpdate,
            AutoUpdateWindow = updates.AutoUpdateWindow,
        };
    }

    /// <summary>
    /// Atomically update only the update settings. The general config save ignores this section, so it
    /// is changed only by callers that hold the update permission.
    /// </summary>
    public async Task<UpdatesConfigDto> UpdateUpdatesConfigAsync(Func<UpdatesConfigDto, UpdatesConfigDto> update)
    {
        ArgumentNullException.ThrowIfNull(update);

        await _lock.WaitAsync();
        try
        {
            var updated = update(GetUpdatesConfig())
                ?? throw new InvalidOperationException("The update configuration update returned null.");
            _config.Updates = NormalizeUpdatesConfig(updated);

            await PersistCurrentConfigAsync();
            return GetUpdatesConfig();
        }
        finally
        {
            _lock.Release();
        }
    }

    internal static UpdatesConfig NormalizeUpdatesConfig(UpdatesConfigDto dto)
    {
        var defaults = new UpdatesConfig();
        var channel = dto.Channel?.Trim().ToLowerInvariant();
        var autoUpdate = dto.AutoUpdate?.Trim().ToLowerInvariant();
        return new UpdatesConfig
        {
            CheckEnabled = dto.CheckEnabled,
            Channel = channel is "auto" or "stable" or "prerelease" or "nightly" ? channel : defaults.Channel,
            CheckIntervalHours = dto.CheckIntervalHours is >= 1 and <= 168 ? dto.CheckIntervalHours : defaults.CheckIntervalHours,
            ShowBanner = dto.ShowBanner,
            AutoUpdate = autoUpdate is "off" or "safe" or "all" ? autoUpdate : defaults.AutoUpdate,
            AutoUpdateWindow = Cove.Api.Updates.UpdatePolicy.TryParseWindow(dto.AutoUpdateWindow, out _, out _)
                ? dto.AutoUpdateWindow!.Trim()
                : defaults.AutoUpdateWindow,
        };
    }

    public FileHealthConfigDto GetFileHealthConfig()
    {
        var health = _config.FileHealth;
        return new FileHealthConfigDto
        {
            Checks = health.Checks.ToDictionary(
                pair => pair.Key,
                pair => new FileHealthCheckConfigDto { Enabled = pair.Value.Enabled, ShowOnVideos = pair.Value.ShowOnVideos, EnabledAt = pair.Value.EnabledAt },
                StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// Atomically update only the File Health settings. The general config save ignores this section so a
    /// settings page holding an older copy cannot revert it.
    /// </summary>
    public async Task<FileHealthConfigDto> UpdateFileHealthConfigAsync(Func<FileHealthConfigDto, FileHealthConfigDto> update)
    {
        ArgumentNullException.ThrowIfNull(update);

        await _lock.WaitAsync();
        try
        {
            var updated = update(GetFileHealthConfig())
                ?? throw new InvalidOperationException("The File Health configuration update returned null.");
            _config.FileHealth = NormalizeFileHealthConfig(updated, _config.FileHealth);

            await PersistCurrentConfigAsync();
            return GetFileHealthConfig();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Stamps <c>EnabledAt</c> when a check goes from off to on
    /// relative to <paramref name="previous"/>. An API update (<paramref name="replacesWholeSection"/> false) never takes
    /// the time from the caller, and checks it leaves out keep their settings. Applying a stored config or a backup
    /// (true) replaces the section and keeps its stored times unless a check turns on.
    /// </summary>
    internal static FileHealthConfig NormalizeFileHealthConfig(FileHealthConfigDto dto, FileHealthConfig? previous, DateTime? now = null, bool replacesWholeSection = false)
    {
        var checks = new Dictionary<string, FileHealthCheckConfig>(StringComparer.Ordinal);
        foreach (var (id, settings) in dto.Checks ?? [])
        {
            if (string.IsNullOrWhiteSpace(id) || settings is null) continue;
            var key = id.Trim();
            var before = previous?.Checks.GetValueOrDefault(key);
            var turnedOn = settings.Enabled && before is { Enabled: false };
            checks[key] = new FileHealthCheckConfig
            {
                Enabled = settings.Enabled,
                ShowOnVideos = settings.ShowOnVideos,
                EnabledAt = turnedOn ? now ?? DateTime.UtcNow
                    : replacesWholeSection ? settings.EnabledAt ?? before?.EnabledAt
                    : before?.EnabledAt,
            };
        }
        // A check left out of an update keeps what it had.
        if (previous is not null && !replacesWholeSection)
            foreach (var (id, settings) in previous.Checks)
                checks.TryAdd(id, settings);
        // A replacement without an entry for a check that was off turns it back on (the default), so that counts too.
        if (previous is not null && replacesWholeSection)
            foreach (var id in previous.Checks.Where(pair => !pair.Value.Enabled).Select(pair => pair.Key))
                checks.TryAdd(id, new FileHealthCheckConfig { EnabledAt = now ?? DateTime.UtcNow });
        return new FileHealthConfig { Checks = checks };
    }

    /// <summary>
    /// Save a config DTO to disk and update the live IOptions.
    /// </summary>
    public async Task SaveConfigAsync(CoveConfigDto dto)
    {
        await UpdateConfigAsync(_ => dto);
    }

    /// <summary>
    /// Atomically read, update, apply, and persist the effective configuration.
    /// </summary>
    public async Task<CoveConfigDto> UpdateConfigAsync(Func<CoveConfigDto, CoveConfigDto> update)
    {
        ArgumentNullException.ThrowIfNull(update);

        await _lock.WaitAsync();
        try
        {
            var updated = update(GetConfig())
                ?? throw new InvalidOperationException("The configuration update returned null.");
            ApplyToLive(updated);

            await PersistCurrentConfigAsync();
            return GetConfig();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Atomically update only the live UI configuration without replaying a stale snapshot of other sections.
    /// </summary>
    public async Task<UiConfigDto> UpdateUiConfigAsync(Func<UiConfigDto, UiConfigDto> update)
    {
        ArgumentNullException.ThrowIfNull(update);

        await _lock.WaitAsync();
        try
        {
            var updated = update(GetUiConfig())
                ?? throw new InvalidOperationException("The UI configuration update returned null.");
            ApplyUiToLive(updated);

            await PersistCurrentConfigAsync();
            return GetUiConfig();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>
    /// Append navigation pages that are not listed yet, keeping the order and visibility of existing items.
    /// </summary>
    public async Task AddMenuItemsAsync(IEnumerable<string> pages)
    {
        ArgumentNullException.ThrowIfNull(pages);

        await _lock.WaitAsync();
        try
        {
            var current = NormalizeMenuItems(_config.Interface.MenuItems);
            var additions = pages
                .Where(page => !string.IsNullOrWhiteSpace(page))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Where(page => !current.Contains(page, StringComparer.OrdinalIgnoreCase))
                .ToList();
            if (additions.Count == 0)
                return;

            _config.Interface.MenuItems = [.. current, .. additions];
            await PersistCurrentConfigAsync();
        }
        finally
        {
            _lock.Release();
        }
    }

    public async Task SaveCurrentConfigAsync()
    {
        await _lock.WaitAsync();
        try
        {
            await PersistCurrentConfigAsync();
        }
        finally
        {
            _lock.Release();
        }
    }

    private async Task PersistCurrentConfigAsync()
    {
        // The live ffmpeg paths can come from detection or startup configuration. The file keeps its own.
        _savedFfmpegPaths = SavedFfmpegPaths.TryRead(_configPath) ?? _savedFfmpegPaths;
        var config = GetConfig() with { FfmpegPath = _savedFfmpegPaths.Ffmpeg, FfprobePath = _savedFfmpegPaths.Ffprobe };
        var json = JsonSerializer.Serialize(config, _jsonOpts);
        await File.WriteAllTextAsync(_configPath, json);
        _logger.LogInformation("Configuration saved to {Path}", _configPath);
    }

    /// <summary>
    /// Load saved config from disk (called at startup).
    /// Returns null if no saved config exists.
    /// </summary>
    public async Task<CoveConfigDto?> LoadSavedConfigAsync()
    {
        if (!File.Exists(_configPath))
            return null;

        try
        {
            var json = await File.ReadAllTextAsync(_configPath);
            return JsonSerializer.Deserialize<CoveConfigDto>(json, _jsonOpts);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to load saved config from {Path}", _configPath);
            return null;
        }
    }

    /// <summary>
    /// Read and parse a config file (such as a config backup) without applying it.
    /// Throws <see cref="InvalidDataException"/> when the file is not a Cove config.
    /// </summary>
    public async Task<CoveConfigDto> ReadConfigFileAsync(string path, CancellationToken ct = default)
    {
        var json = await File.ReadAllTextAsync(path, ct);
        try
        {
            return JsonSerializer.Deserialize<CoveConfigDto>(json, _jsonOpts)
                ?? throw new InvalidDataException($"Config file is empty: {path}");
        }
        catch (JsonException ex)
        {
            throw new InvalidDataException($"Config file is not valid Cove config JSON: {path}", ex);
        }
    }

    /// <summary>
    /// Whether applying the settings would change who may use Cove without signing in, or which requests
    /// it trusts. While authentication is off, every accepted request runs as the owner.
    /// </summary>
    public bool ChangesWhoIsTrusted(SecurityConfigDto next)
    {
        var current = _config.Auth;
        return next.Enabled != current.Enabled
            || next.EnforceDefaultDeny != current.EnforceDefaultDeny
            || !SameAddresses(next.KnownProxies, current.KnownProxies)
            || !SameAddresses(next.TrustedHosts, current.TrustedHosts);
    }

    private static bool SameAddresses(IEnumerable<string>? next, IEnumerable<string>? current)
        => NormalizeAddresses(next).ToHashSet(StringComparer.OrdinalIgnoreCase).SetEquals(NormalizeAddresses(current));

    private static List<string> NormalizeAddresses(IEnumerable<string>? addresses)
        => (addresses ?? [])
            .Where(address => !string.IsNullOrWhiteSpace(address))
            .Select(address => address.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>
    /// Apply a config to the live CoveConfiguration without writing cove-config.json, for when the
    /// file on disk already holds it (a restored backup). Without this the running process keeps
    /// serving the old config, and the next save writes it back over the restored file.
    /// </summary>
    public async Task<CoveConfigDto> ApplyWithoutSavingAsync(CoveConfigDto dto)
    {
        ArgumentNullException.ThrowIfNull(dto);

        await _lock.WaitAsync();
        try
        {
            ApplyToLive(dto);
            return GetConfig();
        }
        finally
        {
            _lock.Release();
        }
    }

    /// <summary>Apply DTO values to the live CoveConfiguration singleton. Internal for testing the
    /// legacy-config migration without touching disk.</summary>
    internal void ApplyToLive(CoveConfigDto dto)
    {
        var cfg = _config;
        cfg.CovePaths = dto.CovePaths.Select(p => new CovePath
        {
            Path = p.Path,
            ExcludeVideo = p.ExcludeVideo,
            ExcludeImage = p.ExcludeImage,
            ExcludeAudio = p.ExcludeAudio,
            ExcludeText = p.ExcludeText,
            MayBeOffline = p.MayBeOffline,
        }).ToList();

        if (!string.IsNullOrEmpty(dto.GeneratedPath))
            cfg.GeneratedPath = CoveDefaultPaths.ResolveDataPath(dto.GeneratedPath);
        if (!string.IsNullOrEmpty(dto.CachePath))
            cfg.CachePath = CoveDefaultPaths.ResolveDataPath(dto.CachePath);
        if (dto.Host != null)
            cfg.Host = dto.Host;
        cfg.Port = dto.Port;
        cfg.Postgres.SharedBuffersMb = Math.Clamp(dto.DatabaseCacheMb, PostgresConfig.MinSharedBuffersMb, PostgresConfig.MaxSharedBuffersMb);
        if (dto.VisualSearchMemoryMb is { } memoryMb)
            cfg.VisualSearchMemoryMb = memoryMb;
        cfg.RequestTimeoutSeconds = dto.RequestTimeoutSeconds ?? cfg.RequestTimeoutSeconds;
        cfg.MaxParallelTasks = dto.MaxParallelTasks;
        cfg.MaxConcurrentDownloads = dto.MaxConcurrentDownloads > 0 ? dto.MaxConcurrentDownloads : cfg.MaxConcurrentDownloads;
        cfg.MaxDownloadHeight = Math.Max(0, dto.MaxDownloadHeight);
        cfg.DownloaderPathOverrides = dto.DownloaderPathOverrides
            .Where(overridePath => !string.IsNullOrWhiteSpace(overridePath.DownloaderId) && !string.IsNullOrWhiteSpace(overridePath.Path))
            .Select(overridePath => new DownloaderPathOverride
            {
                DownloaderId = overridePath.DownloaderId.Trim(),
                Site = string.IsNullOrWhiteSpace(overridePath.Site) ? null : overridePath.Site.Trim(),
                Path = overridePath.Path.Trim(),
            })
            .ToList();
        cfg.DownloaderSiteCredentials = BuildDownloaderSiteCredentials(dto.DownloaderSiteCredentials ?? [], cfg.DownloaderSiteCredentials);
        cfg.CalculateMd5 = dto.CalculateMd5;
        // FfmpegPath and FfprobePath are not applied: they choose which program Cove runs, so they are
        // settled at startup (see SavedFfmpegPaths) and no API caller can change them.
        cfg.MaxStreamingTranscodeSize = dto.MaxStreamingTranscodeSize;
        // Unified hardware acceleration. Use the new field when present; otherwise migrate the legacy
        // EnableFfmpegHwAccel + TranscodeHardwareAcceleration pair from an older saved config.
        cfg.HardwareAcceleration = NormalizeHardwareAcceleration(dto.HardwareAcceleration ?? MigrateLegacyHardwareAcceleration(dto));
        cfg.HardwareEncodeSessionLimit = Math.Max(0, dto.HardwareEncodeSessionLimit);
#pragma warning disable CS0618 // legacy fields read only for one-time migration
        cfg.FfmpegInputArgs = FirstNonBlank(dto.FfmpegInputArgs, dto.LiveTranscodeInputArgs, dto.TranscodeInputArgs);
        cfg.FfmpegOutputArgs = FirstNonBlank(dto.FfmpegOutputArgs, dto.LiveTranscodeOutputArgs, dto.TranscodeOutputArgs);
#pragma warning restore CS0618
        if (!string.IsNullOrWhiteSpace(dto.PreviewPreset))
            cfg.PreviewPreset = dto.PreviewPreset;
        if (!string.IsNullOrWhiteSpace(dto.PreviewAudio))
            cfg.PreviewAudio = dto.PreviewAudio;

        if (dto.VideoExtensions.Count > 0)
            cfg.VideoExtensions = dto.VideoExtensions;
        if (dto.ImageExtensions.Count > 0)
            cfg.ImageExtensions = dto.ImageExtensions;
        if (dto.GalleryExtensions.Count > 0)
            cfg.GalleryExtensions = dto.GalleryExtensions;
        if (dto.AudioExtensions.Count > 0)
            cfg.AudioExtensions = dto.AudioExtensions;
        if (dto.TextExtensions.Count > 0)
            cfg.TextExtensions = dto.TextExtensions;

        cfg.ExcludePatterns = dto.ExcludePatterns;
        cfg.ExcludeImagePatterns = dto.ExcludeImagePatterns;
        cfg.ExcludeGalleryPatterns = dto.ExcludeGalleryPatterns;
        cfg.CreateGalleriesFromFolders = dto.CreateGalleriesFromFolders;
        cfg.UpdateVideoDetailsAfterUpgrade = dto.UpdateVideoDetailsAfterUpgrade ?? cfg.UpdateVideoDetailsAfterUpgrade;
        cfg.WriteImageThumbnails = dto.WriteImageThumbnails;
        cfg.CreateImageClipsFromVideos = dto.CreateImageClipsFromVideos;
        cfg.GalleryCoverRegex = string.IsNullOrWhiteSpace(dto.GalleryCoverRegex) ? cfg.GalleryCoverRegex : dto.GalleryCoverRegex.Trim();
        cfg.DeleteGeneratedDefault = dto.DeleteGeneratedDefault;
        if (!string.IsNullOrWhiteSpace(dto.LogLevel))
            cfg.LogLevel = dto.LogLevel.Trim();

        cfg.Interface.Language = dto.Interface.Language;
        cfg.Interface.MenuItems = NormalizeMenuItems(dto.Interface.MenuItems);
        cfg.Interface.HandyConnectionEnabled = dto.Interface.HandyConnectionEnabled;
        cfg.Interface.HandyKey = string.IsNullOrWhiteSpace(dto.Interface.HandyKey) ? null : dto.Interface.HandyKey.Trim();
        cfg.Interface.DefaultDurationForImages = dto.Interface.DefaultDurationForImages;
        cfg.Interface.DisableDropdownCreatePerformer = dto.Interface.DisableDropdownCreatePerformer;
        cfg.Interface.DisableDropdownCreateStudio = dto.Interface.DisableDropdownCreateStudio;
        cfg.Interface.DisableDropdownCreateTag = dto.Interface.DisableDropdownCreateTag;

        ApplyUiToLive(dto.Ui);

        cfg.Auth.Enabled = dto.Security.Enabled;
        cfg.Auth.Username = string.IsNullOrWhiteSpace(dto.Security.Username) ? null : dto.Security.Username.Trim();
        cfg.Auth.AllowAnonymousShareLinks = dto.Security.AllowAnonymousShareLinks;
        cfg.Auth.EnforceDefaultDeny = dto.Security.EnforceDefaultDeny;
        cfg.Auth.KnownProxies = NormalizeAddresses(dto.Security.KnownProxies);
        cfg.Auth.TrustedHosts = NormalizeAddresses(dto.Security.TrustedHosts);
        if (!string.IsNullOrWhiteSpace(dto.Security.NewPassword))
            cfg.Auth.HashedPassword = BCrypt.Net.BCrypt.HashPassword(dto.Security.NewPassword);

        cfg.Scraping.ScraperDirectories = dto.Scraping.ScraperDirectories
            .Where(path => !string.IsNullOrWhiteSpace(path))
            .Select(path => path.Trim())
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        cfg.Scraping.MetadataServers = dto.Scraping.MetadataServers
            .Where(box => !string.IsNullOrWhiteSpace(box.Endpoint))
            .Select(box => new MetadataServerInstance
            {
                Endpoint = box.Endpoint.Trim(),
                ApiKey = box.ApiKey?.Trim() ?? string.Empty,
                Name = box.Name?.Trim() ?? string.Empty,
                MaxRequestsPerMinute = box.MaxRequestsPerMinute > 0 ? box.MaxRequestsPerMinute : 240,
                UserAgent = box.UserAgent?.Trim() ?? string.Empty,
            })
            .DistinctBy(box => box.Endpoint, StringComparer.OrdinalIgnoreCase)
            .ToList();
        cfg.Scraping.ScraperPreferences = dto.Scraping.ScraperPreferences
            .Where(preference => !string.IsNullOrWhiteSpace(preference.Site) && !string.IsNullOrWhiteSpace(preference.ScraperId))
            .Select(preference => new ScraperPreference
            {
                EntityType = preference.EntityType?.Trim().ToLowerInvariant() ?? string.Empty,
                Site = preference.Site.Trim().ToLowerInvariant(),
                ScraperId = preference.ScraperId.Trim(),
            })
            .DistinctBy(preference => $"{preference.EntityType}\u001f{preference.Site}", StringComparer.OrdinalIgnoreCase)
            .ToList();
        cfg.Scraping.IdentifyDefaults = new IdentifyDefaultsConfig
        {
            CreateTags = dto.Scraping.IdentifyDefaults.CreateTags,
            CreatePerformers = dto.Scraping.IdentifyDefaults.CreatePerformers,
            CreateStudios = dto.Scraping.IdentifyDefaults.CreateStudios,
            MarkOrganized = dto.Scraping.IdentifyDefaults.MarkOrganized,
            AutoApplyMinConfidence = Math.Clamp(dto.Scraping.IdentifyDefaults.AutoApplyMinConfidence, 0, 100),
            MultipleServers = IdentifyMultipleServerModes.Normalize(dto.Scraping.IdentifyDefaults.MultipleServers),
            AutoApplyMinFingerprintMatches = dto.Scraping.IdentifyDefaults.AutoApplyMinFingerprintMatches,
            AutoApplyMaxDurationDifferenceSeconds = dto.Scraping.IdentifyDefaults.AutoApplyMaxDurationDifferenceSeconds,
            AutoApplyMaxPhashDistance = dto.Scraping.IdentifyDefaults.AutoApplyMaxPhashDistance,
        };
        cfg.Scraping.ScrapeApplyDefaults = new ScrapeApplyDefaultsConfig
        {
            CreateMissingTags = dto.Scraping.ScrapeApplyDefaults.CreateMissingTags,
            CreateMissingPerformers = dto.Scraping.ScrapeApplyDefaults.CreateMissingPerformers,
            CreateMissingStudio = dto.Scraping.ScrapeApplyDefaults.CreateMissingStudio,
            MarkOrganized = dto.Scraping.ScrapeApplyDefaults.MarkOrganized,
            HydratePerformers = dto.Scraping.ScrapeApplyDefaults.HydratePerformers,
        };
        cfg.Scraping.MetadataBatchDefaults = new MetadataBatchDefaultsConfig
        {
            RefreshAlreadyTagged = dto.Scraping.MetadataBatchDefaults.RefreshAlreadyTagged,
            CreateParentStudios = dto.Scraping.MetadataBatchDefaults.CreateParentStudios,
            ExcludeFields = dto.Scraping.MetadataBatchDefaults.ExcludeFields
                .Where(field => !string.IsNullOrWhiteSpace(field))
                .Select(field => field.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList(),
        };

        if (dto.FileHealth is { } fileHealth)
            cfg.FileHealth = NormalizeFileHealthConfig(fileHealth, cfg.FileHealth, replacesWholeSection: true);

        if (dto.Updates is { } updates)
            cfg.Updates = NormalizeUpdatesConfig(updates);

        cfg.PluginConfigurations = dto.PluginConfigurations ?? [];
        cfg.DisabledPlugins = dto.DisabledPlugins
            .Where(id => !string.IsNullOrWhiteSpace(id))
            .Select(id => id.Trim())
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
    }

    private UiConfigDto GetUiConfig()
    {
        var ui = _config.Ui;
        return new UiConfigDto
        {
            Title = ui.Title,
            FaviconPath = ui.FaviconPath,
            LogoPath = ui.LogoPath,
            TroubleshootingModeEnabled = ui.TroubleshootingModeEnabled,
            SfwMode = ui.SfwMode,
            AbbreviateCounters = ui.AbbreviateCounters,
            RatingSystemOptions = new RatingSystemOptionsDto
            {
                Type = ui.RatingSystemOptions.Type,
                StarPrecision = ui.RatingSystemOptions.StarPrecision,
            },
            ShowStudioAsText = ui.ShowStudioAsText,
            CustomCss = ui.CustomCss,
            CustomJs = ui.CustomJs,
            EnableCSSCustomization = ui.EnableCSSCustomization,
            EnableJSCustomization = ui.EnableJSCustomization,
            CustomLocalesPath = ui.CustomLocalesPath,
            AutostartVideo = ui.AutostartVideo,
            AutostartVideoOnPlaySelected = ui.AutostartVideoOnPlaySelected,
            AutoplayOnListClick = ui.AutoplayOnListClick,
            MaxLoopDuration = ui.MaxLoopDuration,
            AlwaysResumeOnPlayback = ui.AlwaysResumeOnPlayback,
            PlayerVideoStartPercent = ui.PlayerVideoStartPercent,
            PlayerVideoStartMinDuration = ui.PlayerVideoStartMinDuration,
            ContinuePlaylistDefault = ui.ContinuePlaylistDefault,
            ShowAbLoopControls = ui.ShowAbLoopControls,
            ShowScrubberSprites = ui.ShowScrubberSprites,
            SortSearchesByRelevance = ui.SortSearchesByRelevance,
            SoundOnPreview = ui.SoundOnPreview,
            PreviewSegmentDuration = ui.PreviewSegmentDuration,
            PreviewSegments = ui.PreviewSegments,
            PreviewExcludeStart = ui.PreviewExcludeStart,
            PreviewExcludeEnd = ui.PreviewExcludeEnd,
            WallShowTitle = ui.WallShowTitle,
            WallPlayback = ui.WallPlayback,
            WallPreviewType = ui.WallPreviewType,
            ImageObjectFit = NormalizeObjectFit(ui.ImageObjectFit),
            VideoObjectFit = NormalizeObjectFit(ui.VideoObjectFit),
            FeedVideoSource = ui.FeedVideoSource,
            FeedVideoSound = ui.FeedVideoSound,
            FeedVideoStartPercent = ui.FeedVideoStartPercent,
            FeedVideoStartMinDuration = ui.FeedVideoStartMinDuration,
            DeleteFileDefault = ui.DeleteFileDefault,
            SlideshowDelay = ui.SlideshowDelay,
            NoBrowser = ui.NoBrowser,
            NotificationsEnabled = ui.NotificationsEnabled,
            KeybindingOverrides = new Dictionary<string, string>(ui.KeybindingOverrides, StringComparer.OrdinalIgnoreCase),
        };
    }

    private void ApplyUiToLive(UiConfigDto dto)
    {
        var ui = _config.Ui;
        ui.Title = string.IsNullOrWhiteSpace(dto.Title) ? null : dto.Title.Trim();
        ui.FaviconPath = string.IsNullOrWhiteSpace(dto.FaviconPath) ? null : dto.FaviconPath.Trim();
        ui.LogoPath = string.IsNullOrWhiteSpace(dto.LogoPath) ? null : dto.LogoPath.Trim();
        ui.TroubleshootingModeEnabled = dto.TroubleshootingModeEnabled;
        ui.SfwMode = dto.SfwMode;
        ui.AbbreviateCounters = dto.AbbreviateCounters;
        ui.RatingSystemOptions = new RatingSystemOptions
        {
            Type = dto.RatingSystemOptions.Type,
            StarPrecision = dto.RatingSystemOptions.StarPrecision,
        };
        ui.ShowStudioAsText = dto.ShowStudioAsText;
        ui.CustomCss = dto.CustomCss;
        ui.CustomJs = dto.CustomJs;
        ui.EnableCSSCustomization = dto.EnableCSSCustomization;
        ui.EnableJSCustomization = dto.EnableJSCustomization;
        ui.CustomLocalesPath = string.IsNullOrWhiteSpace(dto.CustomLocalesPath) ? null : dto.CustomLocalesPath.Trim();
        ui.AutostartVideo = dto.AutostartVideo;
        ui.AutostartVideoOnPlaySelected = dto.AutostartVideoOnPlaySelected;
        ui.AutoplayOnListClick = dto.AutoplayOnListClick;
        ui.MaxLoopDuration = dto.MaxLoopDuration;
        ui.AlwaysResumeOnPlayback = dto.AlwaysResumeOnPlayback;
        ui.PlayerVideoStartPercent = Math.Clamp(dto.PlayerVideoStartPercent, 0, 95);
        ui.PlayerVideoStartMinDuration = Math.Max(0, dto.PlayerVideoStartMinDuration);
        ui.ContinuePlaylistDefault = dto.ContinuePlaylistDefault;
        ui.ShowAbLoopControls = dto.ShowAbLoopControls;
        ui.ShowScrubberSprites = dto.ShowScrubberSprites;
        ui.SortSearchesByRelevance = dto.SortSearchesByRelevance;
        ui.SoundOnPreview = dto.SoundOnPreview;
        ui.PreviewSegmentDuration = dto.PreviewSegmentDuration;
        ui.PreviewSegments = dto.PreviewSegments;
        ui.PreviewExcludeStart = string.IsNullOrWhiteSpace(dto.PreviewExcludeStart) ? "0" : dto.PreviewExcludeStart.Trim();
        ui.PreviewExcludeEnd = string.IsNullOrWhiteSpace(dto.PreviewExcludeEnd) ? "0" : dto.PreviewExcludeEnd.Trim();
        ui.WallShowTitle = dto.WallShowTitle;
        ui.WallPlayback = dto.WallPlayback;
        ui.WallPreviewType = string.IsNullOrWhiteSpace(dto.WallPreviewType) ? "video" : dto.WallPreviewType.Trim();
        ui.ImageObjectFit = NormalizeObjectFit(dto.ImageObjectFit);
        ui.VideoObjectFit = NormalizeObjectFit(dto.VideoObjectFit);
        ui.FeedVideoSource = string.Equals(dto.FeedVideoSource, "video", StringComparison.OrdinalIgnoreCase) ? "video" : "preview";
        ui.FeedVideoSound = dto.FeedVideoSound;
        ui.FeedVideoStartPercent = Math.Clamp(dto.FeedVideoStartPercent, 0, 95);
        ui.FeedVideoStartMinDuration = Math.Max(0, dto.FeedVideoStartMinDuration);
        ui.DeleteFileDefault = dto.DeleteFileDefault;
        ui.SlideshowDelay = dto.SlideshowDelay;
        ui.NoBrowser = dto.NoBrowser;
        ui.NotificationsEnabled = dto.NotificationsEnabled;
        ui.KeybindingOverrides = dto.KeybindingOverrides
            .Where(pair => !string.IsNullOrWhiteSpace(pair.Key) && !string.IsNullOrWhiteSpace(pair.Value))
            .ToDictionary(pair => pair.Key.Trim(), pair => pair.Value.Trim(), StringComparer.OrdinalIgnoreCase);
    }

    private static List<string> NormalizeMenuItems(IEnumerable<string>? items)
    {
        var normalizedItems = items?
            .Where(item => !string.IsNullOrWhiteSpace(item))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList() ?? [];

        if (normalizedItems.Count == 0)
            return [.. InterfaceConfig.DefaultMenuItems];

        if (MatchesMenuItems(normalizedItems, InterfaceConfig.LegacyDefaultMenuItems)
            || MatchesMenuItems(normalizedItems, InterfaceConfig.SegmentsDefaultMenuItems)
            || MatchesMenuItems(normalizedItems, InterfaceConfig.FacesDefaultMenuItems))
            return [.. InterfaceConfig.DefaultMenuItems];

        return normalizedItems;
    }

    private static string NormalizeObjectFit(string? value)
        => string.Equals(value, "contain", StringComparison.OrdinalIgnoreCase) ? "contain" : "cover";

    private static bool MatchesMenuItems(IReadOnlyList<string> items, IReadOnlyList<string> expected)
    {
        if (items.Count != expected.Count)
            return false;

        for (var i = 0; i < expected.Count; i++)
        {
            if (!string.Equals(items[i], expected[i], StringComparison.OrdinalIgnoreCase))
                return false;
        }

        return true;
    }
}
