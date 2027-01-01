using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using Serilog.Events;
using Cove.Api.Http;
using Cove.Api.Middleware;
using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Plugins;
using IAuthorizationService = Cove.Core.Auth.IAuthorizationService;

namespace Cove.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[RequiresPermission(Permissions.SystemRead)]
public class SystemController(
    ConfigService configService,
    IFfmpegCapabilities ffmpegCapabilities,
    ScraperService scraperService, MetadataServerService metadataServerService,
    CoveConfiguration coveConfiguration,
    CoveContext db,
    ICurrentPrincipalAccessor principalAccessor,
    IAuditService auditService,
    IHostApplicationLifetime applicationLifetime,
    RuntimeLogLevelManager runtimeLogLevelManager,
    ILogger<SystemController> logger,
    DatabaseMigrationCoordinator? migrations = null) : ControllerBase
{
    private const string RedactedPath = "[redacted]";

    private static readonly JsonSerializerOptions UiConfigJsonOptions = new(JsonSerializerDefaults.Web)
    {
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase, allowIntegerValues: false) },
    };

    private static readonly Dictionary<string, string> UiAssetContentTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        [".ico"] = "image/x-icon",
        [".png"] = "image/png",
        [".jpg"] = "image/jpeg",
        [".jpeg"] = "image/jpeg",
        [".webp"] = "image/webp",
        [".svg"] = "image/svg+xml",
    };

    private const long MaxBackgroundUploadBytes = 20 * 1024 * 1024;

    // An SVG is drawn on every page, so a huge one costs on every load; real patterns are far smaller.
    private const long MaxBackgroundSvgBytes = 2 * 1024 * 1024;

    private static readonly HashSet<string> BackgroundImageExtensions = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".webp", ".svg",
    };

    [HttpGet("status")]
    [Microsoft.AspNetCore.Authorization.AllowAnonymous]
    public async Task<ActionResult<SystemStatusDto>> GetStatus()
    {
        string[]? pending;
        var migrationStatusUnknown = false;
        string? migrationStatusError = null;
        try
        {
            if (!await db.Database.CanConnectAsync(HttpContext.RequestAborted))
            {
                Response.Headers.RetryAfter = DatabaseUnavailableMiddleware.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
                return StatusCode(StatusCodes.Status503ServiceUnavailable, DatabaseUnavailableMiddleware.CreateResponse());
            }

            pending = (await db.Database.GetPendingMigrationsAsync(HttpContext.RequestAborted)).ToArray();
        }
        // A command timeout here means the server answered too slowly to report its migrations: answer as the
        // status check always has for an unreachable database, rather than as a failed migration check.
        catch (Exception ex) when (DatabaseUnavailableExceptionClassifier.IsTransientDatabaseConnectionFailure(ex)
            || DatabaseUnavailableExceptionClassifier.IsCommandTimeout(ex))
        {
            Response.Headers.RetryAfter = DatabaseUnavailableMiddleware.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            return StatusCode(StatusCodes.Status503ServiceUnavailable, DatabaseUnavailableMiddleware.CreateResponse());
        }
        catch (Exception ex)
        {
            logger.LogError(ex, "Failed to determine pending database migrations");
            pending = null;
            migrationStatusUnknown = true;
            migrationStatusError = ex.Message;
        }

        var canSeeSensitivePaths = principalAccessor.Current?.Has(Permissions.SystemSettingsWrite) == true;
        var migrationRequired = pending is { Length: > 0 };

        return Ok(new SystemStatusDto(
            Version: Cove.Core.Common.CoveVersion.Display,
            AppDir: canSeeSensitivePaths ? AppContext.BaseDirectory : null,
            ConfigFile: canSeeSensitivePaths ? configService.ConfigPath : null,
            DatabasePath: "PostgreSQL",
            MigrationRequired: migrationRequired,
            PendingMigrations: migrationRequired ? pending : null,
            AuthEnabled: coveConfiguration.Auth?.Enabled ?? false,
            MigrationStatusUnknown: migrationStatusUnknown,
            MigrationStatusError: canSeeSensitivePaths
                ? migrationStatusError
                : migrationStatusUnknown ? "Migration status check failed. See server logs." : null
        )
        {
            MigrationInProgress = migrations?.Phase,
            SfwMode = coveConfiguration.Ui.SfwMode,
            RequestTimeoutSeconds = coveConfiguration.RequestTimeoutSeconds,
        });
    }

    [HttpPost("shutdown")]
    [RequiresPermission(Permissions.SystemShutdown)]
    public async Task<IActionResult> Shutdown(CancellationToken ct)
    {
        await auditService.LogAsync(
            AuditActions.SystemShutdown,
            AuditOutcomes.Success,
            principalAccessor.Current,
            targetKind: "system",
            targetId: "application",
            detail: null,
            ct: ct);

        _ = Task.Run(async () =>
        {
            await Task.Delay(250);
            applicationLifetime.StopApplication();
        }, CancellationToken.None);

        return Ok(new { message = "Shutdown requested." });
    }

    /// <summary>Tables with at least this many estimated rows report the estimate instead of an exact count.</summary>
    internal const long StatsEstimateMinRows = 1_000_000;

    /// <summary>The estimate threshold <see cref="GetStats"/> uses; tests lower it to reach the estimate with a few rows.</summary>
    internal long StatsEstimateThreshold { get; init; } = StatsEstimateMinRows;

    /// <summary>The table's row count, and whether it is PostgreSQL's estimate rather than an exact count.</summary>
    internal static async Task<(int Count, bool Estimated)> CountLargeTableAsync<TEntity>(
        CoveContext db, IQueryable<TEntity> exactQuery, bool allowEstimate, long estimateMinRows, CancellationToken ct)
        where TEntity : class
    {
        if (allowEstimate)
        {
            var estimate = await EstimateRowCountAsync<TEntity>(db, ct);
            if (estimate >= estimateMinRows)
                return ((int)Math.Min(estimate, int.MaxValue), true);
        }

        return (await exactQuery.CountAsync(ct), false);
    }

    /// <summary>
    /// Whether the entity's table may report PostgreSQL's row estimate to the current caller. The estimate
    /// counts every row, so it may stand in only for an exact count that is unfiltered too: the caller's read
    /// filters are bypassed, or the entity has no query filter at all. An entity that gains a filter stops
    /// using the estimate for filtered callers without a change here.
    /// </summary>
    internal static bool MayEstimateRowCount<TEntity>(CoveContext db)
        where TEntity : class
    {
        if (!IsPostgres(db))
            return false;
        if (db.AuthorizationBypassedForReadOptimization)
            return true;

        var entityType = db.Model.FindEntityType(typeof(TEntity));
        return entityType is not null
            && entityType.GetDeclaredQueryFilters().Count == 0
            && entityType.GetRootType().GetDeclaredQueryFilters().Count == 0;
    }

    private static bool IsPostgres(CoveContext db)
        => db.Database.ProviderName?.Contains("Npgsql", StringComparison.Ordinal) == true;

    /// <summary>
    /// PostgreSQL's row estimate for the entity's table, or -1 when the table had no pages at its last VACUUM
    /// or ANALYZE, has never been analysed, or is not a plain table. Like the planner, it scales the row density of the last VACUUM or
    /// ANALYZE (<c>reltuples / relpages</c>) by the table's current size, so it follows rows added since
    /// then. Autovacuum re-analyses a large table only after about 10 % of it has changed.
    /// </summary>
    internal static async Task<long> EstimateRowCountAsync<TEntity>(CoveContext db, CancellationToken ct)
        where TEntity : class
    {
        var entityType = db.Model.FindEntityType(typeof(TEntity));
        var table = entityType?.GetTableName();
        if (table is null)
            return -1;

        // Resolve the name as PostgreSQL does, through the search path when no schema is configured.
        var qualifiedName = entityType!.GetSchema() is { } schema
            ? $"{QuoteIdentifier(schema)}.{QuoteIdentifier(table)}"
            : QuoteIdentifier(table);
        var estimates = await db.Database.SqlQuery<long>($"""
            SELECT CASE
                       WHEN relation.reltuples < 0 OR relation.relpages <= 0 THEN -1
                       ELSE (relation.reltuples / relation.relpages
                             * (pg_catalog.pg_relation_size(relation.oid) / pg_catalog.current_setting('block_size')::bigint))::bigint
                   END AS "Value"
            FROM pg_catalog.pg_class relation
            WHERE relation.oid = pg_catalog.to_regclass({qualifiedName})
              AND relation.relkind = 'r'
            """).ToListAsync(ct);
        return estimates.Count == 1 ? estimates[0] : -1;
    }

    private static string QuoteIdentifier(string identifier) => $"\"{identifier.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";

    private string FileTypeOf<TFile>() where TFile : BaseFileEntity
        => (string)db.Model.FindEntityType(typeof(TFile))!.GetDiscriminatorValue()!;

    /// <summary>How long the file totals' query may run: it scans every file, which takes tens of seconds on a library with millions of files and a cold disk.</summary>
    internal static readonly TimeSpan FileTotalsCommandTimeout = TimeSpan.FromMinutes(5);

    private static readonly StatsFileTotalsDto NoFileTotals = new(0, 0, 0, 0, 0, 0, 0);

    /// <summary>The library's file size and duration totals, which the Stats page loads apart from its counts.</summary>
    [HttpGet("stats/files")]
    [RequiresPermission(Permissions.SystemRead)]
    [RequiresUnscopedEntityAccess("read")]
    public async Task<ActionResult<StatsFileTotalsDto>> GetStatsFileTotals(CancellationToken ct)
        => Ok(await ReadFileTotalsAsync(ct));

    private async Task<StatsFileTotalsDto> ReadFileTotalsAsync(CancellationToken ct)
    {
        var commandTimeout = db.Database.GetCommandTimeout();
        db.Database.SetCommandTimeout(FileTotalsCommandTimeout);
        try
        {
            // One pass over the files table for every size and duration total: a separate sum per file type
            // scans the whole table each time, which dominated the page on libraries with a million images.
            var fileTotals = (await db.Set<BaseFileEntity>()
                    .GroupBy(file => EF.Property<string>(file, "FileType"))
                    .Select(group => new
                    {
                        FileType = group.Key,
                        Size = group.Sum(file => (long?)file.Size) ?? 0L,
                        VideoDuration = group.Sum(file => (double?)((VideoFile)file).Duration) ?? 0d,
                        AudioDuration = group.Sum(file => (double?)((AudioFile)file).Duration) ?? 0d,
                    })
                    .ToListAsync(ct))
                .ToDictionary(row => row.FileType);

            var videoFiles = fileTotals.GetValueOrDefault(FileTypeOf<VideoFile>());
            var audioFiles = fileTotals.GetValueOrDefault(FileTypeOf<AudioFile>());
            var videoFileSize = videoFiles?.Size ?? 0L;
            var imageFileSize = fileTotals.GetValueOrDefault(FileTypeOf<ImageFile>())?.Size ?? 0L;
            var audioFileSize = audioFiles?.Size ?? 0L;
            var textFileSize = fileTotals.GetValueOrDefault(FileTypeOf<TextFile>())?.Size ?? 0L;
            return new StatsFileTotalsDto(
                videoFileSize,
                imageFileSize,
                audioFileSize,
                textFileSize,
                videoFileSize + imageFileSize + audioFileSize + textFileSize,
                videoFiles?.VideoDuration ?? 0d,
                audioFiles?.AudioDuration ?? 0d);
        }
        finally
        {
            db.Database.SetCommandTimeout(commandTimeout);
        }
    }

    /// <summary>
    /// The library's counts, file totals and engagement totals. With <paramref name="includeFileTotals"/>
    /// false the file size and duration totals are zero and their scan of every file is skipped; the
    /// Stats page reads them from <see cref="GetStatsFileTotals"/> instead.
    /// </summary>
    [HttpGet("stats")]
    [RequiresPermission(Permissions.SystemRead)]
    [RequiresUnscopedEntityAccess("read")]
    public async Task<ActionResult<StatsDto>> GetStats([FromQuery] bool includeFileTotals = true, CancellationToken ct = default)
    {
        // AI analysis fills these tables with tens of millions of rows, where an exact count takes seconds.
        // When the exact count would be an unfiltered count(*) anyway, large tables report PostgreSQL's row
        // estimate instead (see MayEstimateRowCount). Filtered counts stay exact: the estimate ignores
        // authorization.
        var estimatedCounts = new List<string>();
        void NoteEstimate(bool estimated, string dtoProperty)
        {
            if (estimated)
                estimatedCounts.Add(JsonNamingPolicy.CamelCase.ConvertName(dtoProperty));
        }

        async Task<int> CountLargeAsync<TEntity>(IQueryable<TEntity> exactQuery, string dtoProperty) where TEntity : class
        {
            var (count, estimated) = await CountLargeTableAsync(
                db, exactQuery, MayEstimateRowCount<TEntity>(db), StatsEstimateThreshold, ct);
            NoteEstimate(estimated, dtoProperty);
            return count;
        }

        // A library can hold millions of videos and images. Their read filter calls cove_authz_can_read per
        // row, which keeps PostgreSQL to one worker. Users and tokens reach this endpoint only when their reads
        // are not scoped, so for them the filter gives every row the same answer: count the whole table, or
        // report none. A share link keeps the filtered count.
        async Task<int> CountEntitiesAsync<TEntity>(DbSet<TEntity> set, string dtoProperty) where TEntity : class
        {
            switch (db.ReadFilterAnswerForEveryRow<TEntity>())
            {
                case false:
                    return 0;
                case true:
                    // Video names its read filter, so only that one is lifted; the other entities have no filter
                    // besides their read filter.
                    var wholeTable = typeof(TEntity) == typeof(Video)
                        ? set.IgnoreQueryFilters([CoveContext.VideoReadFilter])
                        : set.IgnoreQueryFilters();
                    var (count, estimated) = await CountLargeTableAsync(
                        db, wholeTable, IsPostgres(db), StatsEstimateThreshold, ct);
                    NoteEstimate(estimated, dtoProperty);
                    return count;
                default:
                    return await set.CountAsync(ct);
            }
        }

        var videoCt = await CountEntitiesAsync(db.Videos, nameof(StatsDto.VideoCount));
        var imageCt = await CountEntitiesAsync(db.Images, nameof(StatsDto.ImageCount));
        var galleryCt = await CountEntitiesAsync(db.Galleries, nameof(StatsDto.GalleryCount));
        var performerCt = await CountEntitiesAsync(db.Performers, nameof(StatsDto.PerformerCount));
        var studioCt = await CountEntitiesAsync(db.Studios, nameof(StatsDto.StudioCount));
        var tagCt = await CountEntitiesAsync(db.Tags, nameof(StatsDto.TagCount));
        var groupCt = await CountEntitiesAsync(db.Groups, nameof(StatsDto.GroupCount));
        var audioCt = await CountEntitiesAsync(db.Audios, nameof(StatsDto.AudioCount));
        var textCt = await CountEntitiesAsync(db.TextDocuments, nameof(StatsDto.TextCount));

        var segmentCt = await CountLargeAsync(db.Segments, nameof(StatsDto.SegmentCount));
        var faceCt = await CountEntitiesAsync(db.Faces, nameof(StatsDto.FaceCount));
        var faceAppearanceCt = await CountLargeAsync(db.FaceAppearances, nameof(StatsDto.FaceAppearanceCount));
        var embeddingCt = await CountLargeAsync(db.Embeddings, nameof(StatsDto.EmbeddingCount));
        var detectionCt = await CountLargeAsync(db.Detections, nameof(StatsDto.DetectionCount));
        var tagApplicationCt = await CountLargeAsync(db.TagApplications, nameof(StatsDto.TagApplicationCount));
        var aiRunCt = await db.AiRuns.CountAsync(ct);

        // The Stats page reads the file totals from GetStatsFileTotals, so a library with millions of files
        // shows its counts without waiting for them. Other callers still get them here.
        var files = includeFileTotals ? await ReadFileTotalsAsync(ct) : NoFileTotals;
        var (videoFileSize, imageFileSize, audioFileSize, textFileSize, totalFileSize, videoDuration, audioDuration) = files;

        // One pass over every user's affinities for the playback totals of each media type and the like and
        // favorite totals of every type; the table grows with each user's views and likes.
        var affinityTotals = await db.UserEntityAffinities
            .GroupBy(affinity => affinity.HostType)
            .Select(group => new
            {
                HostType = group.Key,
                ViewCount = group.Sum(affinity => (long?)affinity.ViewCount) ?? 0L,
                CompleteCount = group.Sum(affinity => (long?)affinity.CompleteCount) ?? 0L,
                ConsumedSeconds = group.Sum(affinity => (double?)affinity.TotalConsumedSec) ?? 0d,
                Likes = group.Sum(affinity => (long?)affinity.LikeCount) ?? 0L,
                DerivedLikes = group.Sum(affinity => (long?)affinity.DerivedLikeCount) ?? 0L,
                Favorites = group.Sum(affinity => affinity.IsFavorite ? 1L : 0L),
            })
            .ToListAsync(ct);
        var engagementByHost = affinityTotals.ToDictionary(
            row => row.HostType,
            row => (row.ViewCount, row.CompleteCount, row.ConsumedSeconds));

        (long ViewCount, long CompleteCount, double ConsumedSeconds) GetEngagementStats(AffinityHostType hostType)
        {
            return engagementByHost.TryGetValue(hostType, out var stats)
                ? stats
                : (0L, 0L, 0d);
        }

        var videoEngagement = GetEngagementStats(AffinityHostType.Video);
        var audioEngagement = GetEngagementStats(AffinityHostType.Audio);
        var textEngagement = GetEngagementStats(AffinityHostType.Text);
        var imageEngagement = GetEngagementStats(AffinityHostType.Image);
        var segmentEngagement = GetEngagementStats(AffinityHostType.Segment);

        var totalLikes = affinityTotals.Sum(row => row.Likes);
        var totalDerivedLikes = affinityTotals.Sum(row => row.DerivedLikes);
        var totalFavorites = affinityTotals.Sum(row => row.Favorites);

        return Ok(new StatsDto(
            videoCt,
            imageCt,
            galleryCt,
            performerCt,
            studioCt,
            tagCt,
            groupCt,
            audioCt,
            textCt,
            segmentCt,
            faceCt,
            faceAppearanceCt,
            embeddingCt,
            detectionCt,
            tagApplicationCt,
            aiRunCt,
            videoFileSize,
            imageFileSize,
            audioFileSize,
            textFileSize,
            totalFileSize,
            videoDuration,
            audioDuration,
            videoEngagement.ConsumedSeconds + audioEngagement.ConsumedSeconds + segmentEngagement.ConsumedSeconds,
            videoEngagement.ViewCount,
            audioEngagement.ViewCount,
            textEngagement.ViewCount,
            imageEngagement.ViewCount,
            segmentEngagement.ViewCount,
            videoEngagement.CompleteCount,
            audioEngagement.CompleteCount,
            textEngagement.CompleteCount,
            imageEngagement.CompleteCount,
            segmentEngagement.CompleteCount,
            videoEngagement.ConsumedSeconds,
            audioEngagement.ConsumedSeconds,
            textEngagement.ConsumedSeconds,
            imageEngagement.ConsumedSeconds,
            segmentEngagement.ConsumedSeconds,
            totalLikes,
            totalDerivedLikes,
            totalFavorites)
        {
            EstimatedCounts = estimatedCounts,
        });
    }

    [HttpGet("config")]
    [RequiresPermission(Permissions.SystemRead)]
    public ActionResult<CoveConfigDto> GetConfig()
    {
        var config = configService.GetConfig();
        if (principalAccessor.Current?.Has(Permissions.SystemSettingsWrite) != true)
        {
            var canReadLibraryPaths = principalAccessor.Current?.Has(Permissions.LibraryScan) == true
                || principalAccessor.Current?.Has(Permissions.FilesRead) == true;
            config = RedactSensitiveConfig(config, canReadLibraryPaths);
        }
        return Ok(WithoutStoredPasswords(config));
    }

    // Downloader site passwords are write-only: no principal gets them back, including settings writers.
    internal static CoveConfigDto WithoutStoredPasswords(CoveConfigDto config) => config with
    {
        DownloaderSiteCredentials = config.DownloaderSiteCredentials
            .Select(credential => credential with { Password = null })
            .ToList(),
    };

    private static CoveConfigDto RedactSensitiveConfig(CoveConfigDto config, bool canReadLibraryPaths)
    {
        return config with
        {
            CovePaths = config.CovePaths
                .Select(path => path with { Path = canReadLibraryPaths ? path.Path : RedactedPath })
                .ToList(),
            GeneratedPath = null,
            CachePath = null,
            DownloaderPathOverrides = config.DownloaderPathOverrides
                .Select(path => path with { Path = string.Empty })
                .ToList(),
            DownloaderSiteCredentials = [],
            FfmpegPath = null,
            FfprobePath = null,
            FfmpegInputArgs = null,
            FfmpegOutputArgs = null,
            ExcludePatterns = [],
            ExcludeImagePatterns = [],
            ExcludeGalleryPatterns = [],
            Interface = config.Interface with { HandyKey = null },
            Ui = config.Ui with { CustomLocalesPath = null },
            Security = config.Security with
            {
                Username = null,
                KnownProxies = [],
                TrustedHosts = [],
                NewPassword = null,
            },
            Scraping = config.Scraping with
            {
                ScraperDirectories = [],
                MetadataServers = config.Scraping.MetadataServers
                    .Select(server => server with { ApiKey = string.Empty, UserAgent = string.Empty })
                    .ToList(),
            },
            PluginConfigurations = [],
        };
    }

    [HttpPut("config")]
    [RequiresPermission(Permissions.SystemSettingsWrite)]
    public async Task<ActionResult<CoveConfigDto>> SaveConfig([FromBody] CoveConfigDto config, CancellationToken ct = default)
    {
        await this.DenyTrustChangeUnlessOwnerAsync(configService, config.Security, principalAccessor, auditService, ct);

        // Update settings (including automatic updates) belong to system.update and are saved through
        // PUT /api/updates/settings, and File Health settings through PUT /api/file-health/settings. Ignoring them
        // here also stops a stale settings page from reverting them.
        // The ffmpeg and ffprobe paths choose which program Cove runs, so the config service ignores them too.
        if (IsChangedPath(config.FfmpegPath, coveConfiguration.FfmpegPath)
            || IsChangedPath(config.FfprobePath, coveConfiguration.FfprobePath))
        {
            logger.LogWarning(
                "Ignored a change to the FFmpeg or FFprobe path in a settings save; edit cove-config.json or set COVE__FfmpegPath and COVE__FfprobePath, then restart Cove");
        }

        await configService.SaveConfigAsync(config with { Updates = null, FileHealth = null });
        return Ok(WithoutStoredPasswords(configService.GetConfig()));
    }

    private static bool IsChangedPath(string? submitted, string? current)
        => !string.IsNullOrWhiteSpace(submitted) && !string.Equals(submitted, current, StringComparison.Ordinal);

    /// <summary>Returns the host ffmpeg's verified hardware-acceleration capabilities so the settings UI
    /// can offer only accelerators that actually work. Probed once per ffmpeg binary and cached; pass
    /// ?refresh=true to re-probe (e.g. after replacing the ffmpeg binary).</summary>
    [HttpGet("ffmpeg-capabilities")]
    [RequiresPermission(Permissions.SystemRead)]
    public ActionResult<FfmpegCapabilities> GetFfmpegCapabilities([FromQuery] bool refresh = false)
    {
        return Ok(ffmpegCapabilities.Get(refresh));
    }

    [HttpPatch("log-level")]
    [RequiresPermission(Permissions.SystemSettingsWrite)]
    public async Task<ActionResult<object>> SetLogLevel([FromBody] SetLogLevelRequest request, CancellationToken ct)
    {
        if (!TryParseLogLevel(request.Level, out var level, out var normalizedLevel))
            return BadRequest("Invalid log level. Expected Trace, Debug, Info, Warning, Error, or Critical.");

        RuntimeLogLevelState state;
        if (level == LogEventLevel.Verbose)
        {
            state = runtimeLogLevelManager.StartTemporaryTrace();
            logger.LogInformation(
                "Temporary Trace logging enabled until {TraceExpiresAt}; it will return to {LogLevel}",
                state.TraceExpiresAt,
                NormalizeLogLevel(state.PersistedLevel));
            logger.LogTrace(
                "Trace logging session is active; detailed workflow decisions will be recorded until {TraceExpiresAt}",
                state.TraceExpiresAt);
        }
        else
        {
            state = runtimeLogLevelManager.SetPersistentLevel(level);
            coveConfiguration.LogLevel = normalizedLevel;
            await configService.SaveCurrentConfigAsync();
            logger.LogInformation("Runtime log level changed to {LogLevel}", normalizedLevel);
        }

        return Ok(ToLogLevelStatus(state));
    }

    [HttpGet("log-level")]
    [RequiresPermission(Permissions.SystemRead)]
    public ActionResult<object> GetLogLevel() => Ok(ToLogLevelStatus(runtimeLogLevelManager.GetState()));

    private static object ToLogLevelStatus(RuntimeLogLevelState state) => new
    {
        level = NormalizeLogLevel(state.EffectiveLevel),
        configuredLevel = NormalizeLogLevel(state.PersistedLevel),
        traceExpiresAt = state.TraceExpiresAt,
    };

    private static string NormalizeLogLevel(LogEventLevel level) => level switch
    {
        LogEventLevel.Verbose => "Trace",
        LogEventLevel.Debug => "Debug",
        LogEventLevel.Information => "Info",
        LogEventLevel.Warning => "Warning",
        LogEventLevel.Error => "Error",
        LogEventLevel.Fatal => "Critical",
        _ => "Info",
    };

    private static bool TryParseLogLevel(string? value, out LogEventLevel level, out string normalizedLevel)
    {
        switch (value?.Trim().ToLowerInvariant())
        {
            case "trace":
            case "verbose":
                level = LogEventLevel.Verbose;
                normalizedLevel = "Trace";
                return true;
            case "debug":
                level = LogEventLevel.Debug;
                normalizedLevel = "Debug";
                return true;
            case "info":
            case "information":
                level = LogEventLevel.Information;
                normalizedLevel = "Info";
                return true;
            case "warning":
            case "warn":
                level = LogEventLevel.Warning;
                normalizedLevel = "Warning";
                return true;
            case "error":
                level = LogEventLevel.Error;
                normalizedLevel = "Error";
                return true;
            case "critical":
            case "fatal":
                level = LogEventLevel.Fatal;
                normalizedLevel = "Critical";
                return true;
            default:
                level = LogEventLevel.Information;
                normalizedLevel = "Info";
                return false;
        }
    }

    [HttpPost("ui/favicon")]
    [RequiresPermission(Permissions.SystemSettingsWrite)]
    public async Task<ActionResult<object>> UploadFavicon([FromForm] IFormFile file, CancellationToken ct)
    {
        if (file.Length == 0)
            return BadRequest(new { error = "Favicon file is empty." });

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!UiAssetContentTypes.ContainsKey(extension))
            return BadRequest(new { error = "Favicon must be an ico, png, jpg, webp, or svg file." });

        var assetDir = CoveDefaultPaths.GetDataSubdirectory("ui-assets");
        Directory.CreateDirectory(assetDir);

        var fileName = $"favicon-{DateTime.UtcNow:yyyyMMddHHmmssfff}{extension}";
        var filePath = Path.Combine(assetDir, fileName);
        await using (var output = System.IO.File.Create(filePath))
            await file.CopyToAsync(output, ct);

        return Ok(new { path = $"/api/system/ui-assets/{fileName}", fileName });
    }

    [HttpPost("ui/logo")]
    [RequiresPermission(Permissions.SystemSettingsWrite)]
    public async Task<ActionResult<object>> UploadLogo([FromForm] IFormFile file, CancellationToken ct)
    {
        if (file.Length == 0)
            return BadRequest(new { error = "Logo file is empty." });

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!UiAssetContentTypes.ContainsKey(extension))
            return BadRequest(new { error = "Logo must be an ico, png, jpg, webp, or svg file." });

        var assetDir = CoveDefaultPaths.GetDataSubdirectory("ui-assets");
        Directory.CreateDirectory(assetDir);

        var fileName = $"logo-{DateTime.UtcNow:yyyyMMddHHmmssfff}{extension}";
        var filePath = Path.Combine(assetDir, fileName);
        await using (var output = System.IO.File.Create(filePath))
            await file.CopyToAsync(output, ct);

        return Ok(new { path = $"/api/system/ui-assets/{fileName}", fileName });
    }

    /// <summary>
    /// An image for the Pattern style's custom background: a photo, or an SVG too large to keep
    /// inline in the user's preferences (small SVGs never come here). Theme preferences belong to
    /// each user, so any signed-in user may upload. SVGs can carry script, so <see cref="GetUiAsset"/>
    /// serves every asset sandboxed; as a CSS background or mask an SVG never runs script anyway.
    /// </summary>
    [HttpPost("ui/background")]
    [AllowWithoutPermission]
    [RequestSizeLimit(MaxBackgroundUploadBytes + 64 * 1024)]
    [RequestFormLimits(MultipartBodyLengthLimit = MaxBackgroundUploadBytes + 64 * 1024)]
    public async Task<ActionResult<object>> UploadBackground([FromForm] IFormFile file, CancellationToken ct)
    {
        if (file.Length == 0)
            return BadRequest(new { error = "Background image is empty." });
        if (file.Length > MaxBackgroundUploadBytes)
            return BadRequest(new { error = $"Background image must be {MaxBackgroundUploadBytes / (1024 * 1024)} MB or smaller." });

        var extension = Path.GetExtension(file.FileName).ToLowerInvariant();
        if (!BackgroundImageExtensions.Contains(extension))
            return BadRequest(new { error = "Background image must be a png, jpg, webp, or svg file." });
        if (extension == ".svg" && file.Length > MaxBackgroundSvgBytes)
            return BadRequest(new { error = $"SVG backgrounds must be {MaxBackgroundSvgBytes / (1024 * 1024)} MB or smaller." });

        var assetDir = CoveDefaultPaths.GetDataSubdirectory("ui-assets");
        Directory.CreateDirectory(assetDir);

        // Users upload independently, so a timestamp alone could collide; the suffix keeps names unique.
        var fileName = $"background-{DateTime.UtcNow:yyyyMMddHHmmssfff}-{Guid.NewGuid():N}"[..44] + extension;
        var filePath = Path.Combine(assetDir, fileName);
        await using (var output = System.IO.File.Create(filePath))
            await file.CopyToAsync(output, ct);

        return Ok(new { path = $"/api/system/ui-assets/{fileName}", fileName });
    }

    [HttpGet("ui-assets/{fileName}")]
    [Microsoft.AspNetCore.Authorization.AllowAnonymous]
    public IActionResult GetUiAsset(string fileName)
    {
        var safeName = Path.GetFileName(fileName);
        if (!string.Equals(safeName, fileName, StringComparison.Ordinal))
            return BadRequest();

        var extension = Path.GetExtension(safeName).ToLowerInvariant();
        if (!UiAssetContentTypes.TryGetValue(extension, out var contentType))
            return NotFound();

        var filePath = Path.Combine(CoveDefaultPaths.GetDataSubdirectory("ui-assets"), safeName);
        if (!System.IO.File.Exists(filePath))
            return NotFound();

        var stream = FileReadRace.TryOpenRead(
            filePath,
            FileShare.ReadWrite,
            bufferSize: 16 * 1024,
            options: FileOptions.Asynchronous | FileOptions.SequentialScan,
            pathWasObserved: true);
        if (stream == null) return NotFound();

        DateTimeOffset lastModified;
        try
        {
            lastModified = System.IO.File.GetLastWriteTimeUtc(stream.SafeFileHandle);
        }
        catch
        {
            stream.Dispose();
            throw;
        }

        MediaCache.Stable(Response);
        // Uploaded SVGs are user content and must not run script when opened directly.
        UntrustedContentHeaders.Apply(Response);
        var result = File(stream, contentType);
        result.LastModified = lastModified;
        return result;
    }

    [HttpGet("scrapers")]
    [RequiresPermission(Permissions.SystemRead)]
    public ActionResult<IReadOnlyList<ScraperSummaryDto>> GetScrapers()
    {
        return Ok(scraperService.GetScrapers());
    }

    [HttpPost("scrapers/reload")]
    [RequiresPermission(Permissions.SystemSettingsWrite)]
    public ActionResult<IReadOnlyList<ScraperSummaryDto>> ReloadScrapers()
    {
        return Ok(scraperService.ReloadScrapers());
    }

    // Recomputes denormalized state (video/image/gallery tag and performer ids, video
    // durations/resolutions, gallery image counts, and studio/performer/tag rollups) from source data.
    // Use to repair libraries where these values are stale or were never populated — e.g. data
    // bulk-imported before the import recompute step existed — which otherwise breaks filters and sorts.
    [HttpPost("maintenance/recompute-derived-counts")]
    [RequiresPermission(Permissions.SystemSettingsWrite)]
    [RequiresUnscopedEntityAccess("read")]
    [RequiresUnscopedEntityAccess("write")]
    public async Task<ActionResult<RecomputeDerivedCountsResult>> RecomputeDerivedCounts(CancellationToken ct)
    {
        var recomputed = await db.RecomputeAllDerivedCountsAsync(cancellationToken: ct);
        logger.LogInformation("Recomputed derived counts for {Count} entities", recomputed);
        return Ok(new RecomputeDerivedCountsResult(recomputed));
    }

    [HttpPost("scrapers/scrape-url")]
    [RequiresPermission(Permissions.SystemRead)]
    public async Task<ActionResult<Dictionary<string, object>?>> ScrapeUrl([FromBody] ScrapeUrlRequest req, CancellationToken ct)
    {
        var result = await scraperService.ScrapeUrlAsync(req.ScraperId, req.EntityType, req.Url, ct);
        if (result == null) return NotFound(new { error = "Scrape returned no results" });
        return Ok(result);
    }

    [HttpPost("scrapers/scrape-name")]
    [RequiresPermission(Permissions.SystemRead)]
    public async Task<ActionResult<List<Dictionary<string, object>>?>> ScrapeName([FromBody] ScrapeNameRequest req, CancellationToken ct)
    {
        var result = await scraperService.ScrapeNameAsync(req.ScraperId, req.EntityType, req.Name, ct);
        if (result == null) return NotFound(new { error = "Scrape returned no results" });
        return Ok(result);
    }

    [HttpPost("scrapers/scrape-fragment")]
    [RequiresPermission(Permissions.SystemRead)]
    public async Task<ActionResult<Dictionary<string, object>?>> ScrapeFragment([FromBody] ScrapeFragmentRequest req, CancellationToken ct)
    {
        var result = await scraperService.ScrapeFragmentAsync(req.ScraperId, req.EntityType, req.Fragment, ct);
        if (result == null) return NotFound(new { error = "Scrape returned no results" });
        return Ok(result);
    }

    [HttpPost("scrapers/match-url")]
    [RequiresPermission(Permissions.SystemRead)]
    public ActionResult<IReadOnlyList<ScraperSummaryDto>> MatchScrapersForUrl([FromBody] ScraperMatchUrlRequest req)
    {
        return Ok(scraperService.FindScrapersForUrl(req.Url, req.EntityType));
    }

    [HttpPost("scrapers/scrape-url-auto")]
    [RequiresPermission(Permissions.SystemRead)]
    public async Task<ActionResult<object?>> ScrapeUrlAuto([FromBody] ScraperMatchUrlRequest req, CancellationToken ct)
    {
        var hit = await scraperService.ScrapeUrlAutoDetailedAsync(req.Url, req.EntityType ?? "video", ct);
        if (hit.Result is { Count: > 0 } && hit.ScraperId is not null)
            return Ok(new { scraperId = hit.ScraperId, result = hit.Result });

        if (hit.Attempts.Count == 0)
            return NotFound(new { error = "No scraper matched this URL" });

        var anyFailure = hit.Attempts.Any(attempt => !string.IsNullOrWhiteSpace(attempt.Error));
        return NotFound(new
        {
            error = anyFailure ? "Matching scrapers failed or returned no results" : "Matching scrapers returned no results",
            attempts = hit.Attempts,
        });
    }

    [HttpGet("downloaders")]
    [RequiresPermission(Permissions.SystemRead)]
    public ActionResult<IReadOnlyList<DownloaderDescriptorDto>> GetDownloaders([FromServices] DownloaderService downloaderService)
    {
        return Ok(downloaderService.GetDownloaders());
    }

    [HttpPost("downloaders/match")]
    [RequiresPermission(Permissions.SystemRead)]
    public async Task<ActionResult<IReadOnlyList<DownloaderMatchDto>>> MatchDownloader([FromServices] DownloaderService downloaderService, [FromBody] DownloaderMatchRequestDto dto, CancellationToken ct)
    {
        try
        {
            return Ok(await downloaderService.MatchUrlAsync(dto.Url, ct));
        }
        catch (InvalidOperationException ex)
        {
            return BadRequest(ex.Message);
        }
    }

    [HttpPost("downloaders/preflight")]
    [RequiresPermission(Permissions.SystemRead)]
    public async Task<ActionResult<DownloaderPreflightResponseDto>> PreflightDownload([FromServices] DownloaderService downloaderService, [FromServices] ICurrentPrincipalAccessor principalAccessor, [FromServices] IAuthorizationService authorizationService, [FromBody] DownloaderPreflightRequestDto dto, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.Url))
            return BadRequest(new { error = "A URL is required." });

        if (!Enum.TryParse<DownloaderEntity>(dto.Entity, true, out var entity))
            return BadRequest(new { error = $"Unsupported downloader entity type: {dto.Entity}" });

        if (dto.EntityId.HasValue)
        {
            var authz = await AuthorizeDownloaderTargetAsync(entity, dto.EntityId, writeAccess: false, principalAccessor.Current, authorizationService, ct);
            if (authz is { Allowed: false } denied)
                return ForbiddenResult(denied);
        }

        var duplicateReason = await downloaderService.GetDuplicateDownloadReasonAsync(entity, dto.EntityId, dto.Url, ct);
        return Ok(new DownloaderPreflightResponseDto(!string.IsNullOrWhiteSpace(duplicateReason), duplicateReason));
    }

    [HttpPost("downloaders/download")]
    [RequiresPermission(Permissions.JobsRun)]
    public async Task<ActionResult<object>> StartDownloaderJob([FromServices] DownloaderService downloaderService, [FromServices] IJobService jobService, [FromServices] ICurrentPrincipalAccessor principalAccessor, [FromServices] IAuthorizationService authorizationService, [FromBody] DownloaderStartRequestDto dto, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(dto.DownloaderId) || string.IsNullOrWhiteSpace(dto.Url))
            return BadRequest(new { error = "DownloaderId and Url are required" });

        if (!Enum.TryParse<DownloaderEntity>(dto.Entity, true, out var entity))
            return BadRequest(new { error = $"Unsupported downloader entity type: {dto.Entity}" });

        if (dto.EntityId.HasValue)
        {
            var authz = await AuthorizeDownloaderTargetAsync(entity, dto.EntityId, writeAccess: true, principalAccessor.Current, authorizationService, ct);
            if (authz is { Allowed: false } denied)
                return ForbiddenResult(denied);
        }

        if (!dto.AllowDuplicateDownload)
        {
            var duplicateReason = await downloaderService.GetDuplicateDownloadReasonAsync(entity, dto.EntityId, dto.Url, ct);
            if (!string.IsNullOrWhiteSpace(duplicateReason))
                return Conflict(new { error = duplicateReason });
        }

        var permissions = BuildDownloaderPermissions(dto.Url);
        var jobId = jobService.EnqueueFor(
            JobOwner.FromPrincipal(principalAccessor.Current),
            "download",
            $"Downloading {dto.Url}",
            async (progress, ct) =>
            {
                var (result, importedEntityId) = await downloaderService.DownloadAndIngestAsync(
                    new DownloaderRequest(dto.DownloaderId, dto.Url, entity, permissions, dto.QualityId, dto.SourceUrl),
                    dto.EntityId,
                    progress,
                    ct,
                    autoApplyMetadata: dto.AutoApplyMetadata,
                    metadataApplyOptions: downloaderService.ResolveMetadataApplyOptions(
                        dto.CreateMissingTags,
                        dto.CreateMissingPerformers,
                        dto.CreateMissingStudio,
                        dto.MarkOrganized),
                    allowDuplicateDownload: dto.AllowDuplicateDownload);

                var completionMessage = result == null
                    ? "Downloader returned no result"
                    : importedEntityId.HasValue && entity is DownloaderEntity.Video or DownloaderEntity.Image or DownloaderEntity.Gallery or DownloaderEntity.Audio or DownloaderEntity.Text
                        ? $"Imported into {entity.ToString().ToLowerInvariant()} {importedEntityId.Value}"
                        : $"Downloaded to {result.LocalPath}";

                progress.Report(1d, completionMessage);
            },
            exclusive: false);

        return Accepted(new { jobId });
    }

    [HttpPost("downloaders/download-batch")]
    [RequiresPermission(Permissions.JobsRun)]
    public async Task<ActionResult<object>> StartDownloaderBatchJob([FromServices] DownloaderService downloaderService, [FromServices] IJobService jobService, [FromServices] ICurrentPrincipalAccessor principalAccessor, [FromServices] IAuthorizationService authorizationService, [FromBody] DownloaderBatchStartRequestDto dto, CancellationToken ct)
    {
        if (dto.Items.Count == 0)
            return BadRequest(new { error = "At least one batch download item is required." });

        foreach (var item in dto.Items)
        {
            if (string.IsNullOrWhiteSpace(item.Url))
                return BadRequest(new { error = "Every batch download item requires a URL." });

            if (!Enum.TryParse<DownloaderEntity>(item.Entity, true, out var entity))
                return BadRequest(new { error = $"Unsupported downloader entity type: {item.Entity}" });

            if (item.EntityId.HasValue)
            {
                var authz = await AuthorizeDownloaderTargetAsync(entity, item.EntityId, writeAccess: true, principalAccessor.Current, authorizationService, ct);
                if (authz is { Allowed: false } denied)
                    return ForbiddenResult(denied);
            }
        }

        IReadOnlyList<DownloaderBatchItemDto> itemsToQueue = dto.Items;
        IReadOnlyList<DownloaderBatchStartIssueDto> issues = Array.Empty<DownloaderBatchStartIssueDto>();

        if (dto.PreflightBeforeQueue)
        {
            var preflight = await downloaderService.PreflightBatchAsync(dto.Items, dto.FollowUp, ct);
            itemsToQueue = preflight.ItemsToQueue;
            issues = preflight.Issues;
        }

        if (itemsToQueue.Count == 0)
            return Accepted(new { jobId = (string?)null, queuedCount = 0, issues });

        var jobId = jobService.EnqueueFor(
            JobOwner.FromPrincipal(principalAccessor.Current),
            "download-batch",
            $"Downloading {itemsToQueue.Count} item{(itemsToQueue.Count == 1 ? string.Empty : "s")}",
            async (progress, ct) =>
            {
                var summary = await downloaderService.DownloadAndIngestBatchAsync(itemsToQueue, dto.FollowUp, progress, ct);
                progress.Report(1d, BuildBatchDownloadCompletionMessage(summary));
            },
            exclusive: false);

        return Accepted(new { jobId, queuedCount = itemsToQueue.Count, issues });
    }

    [HttpPost("metadata-servers/validate")]
    [RequiresPermission(Permissions.SystemSettingsWrite)]
    public async Task<ActionResult<MetadataServerValidationResultDto>> ValidateMetadataServer([FromBody] MetadataServerDto metadataServer, CancellationToken ct)
    {
        return Ok(await metadataServerService.ValidateAsync(metadataServer, ct));
    }

    [HttpPost("config/ui")]
    [RequiresPermission(Permissions.SystemSettingsWrite)]
    public async Task<ActionResult<object>> ConfigureUI([FromBody] Dictionary<string, object?> input)
    {
        try
        {
            await configService.UpdateUiConfigAsync(currentUi =>
            {
                if (!TryUpdateUiConfig(currentUi, input, mergeObjectValues: true, out var updatedUi, out var error))
                    throw new UiConfigValidationException(error!);
                return updatedUi;
            });
        }
        catch (UiConfigValidationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }

        return Ok(new { success = true });
    }

    [HttpPut("config/ui/{key}")]
    [RequiresPermission(Permissions.SystemSettingsWrite)]
    public async Task<ActionResult<object>> ConfigureUISetting(string key, [FromBody] object? value)
    {
        try
        {
            await configService.UpdateUiConfigAsync(currentUi =>
            {
                var update = new Dictionary<string, object?> { [key] = value };
                if (!TryUpdateUiConfig(currentUi, update, mergeObjectValues: false, out var updatedUi, out var error))
                    throw new UiConfigValidationException(error!);
                return updatedUi;
            });
        }
        catch (UiConfigValidationException exception)
        {
            return BadRequest(new { message = exception.Message });
        }

        return Ok(new { key, value, success = true });
    }

    private static bool TryUpdateUiConfig(
        UiConfigDto current,
        IReadOnlyDictionary<string, object?> updates,
        bool mergeObjectValues,
        out UiConfigDto updated,
        out string? error)
    {
        var root = JsonSerializer.SerializeToNode(current, UiConfigJsonOptions)?.AsObject()
            ?? throw new InvalidOperationException("The UI configuration could not be serialized.");

        var duplicateUpdate = updates
            .GroupBy(update => update.Key, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicateUpdate is not null)
        {
            updated = current;
            error = $"Duplicate UI setting '{duplicateUpdate.Key}'.";
            return false;
        }

        foreach (var (key, value) in updates)
        {
            var segments = key.Split('.', StringSplitOptions.TrimEntries);
            if (segments.Length == 0 || segments.Any(string.IsNullOrEmpty))
            {
                updated = current;
                error = "A UI setting key is required.";
                return false;
            }

            var target = root;
            var path = new List<string>();
            for (var index = 0; index < segments.Length; index++)
            {
                if (IsOpenDictionaryPath(path))
                {
                    var dictionaryKey = string.Join('.', segments.Skip(index));
                    var existingKey = target
                        .Select(property => property.Key)
                        .FirstOrDefault(name => string.Equals(
                            name,
                            dictionaryKey,
                            StringComparison.OrdinalIgnoreCase));
                    target[existingKey ?? dictionaryKey] = ToJsonNode(value);
                    break;
                }

                var propertyName = target
                    .Select(property => property.Key)
                    .FirstOrDefault(name => string.Equals(name, segments[index], StringComparison.OrdinalIgnoreCase));
                if (propertyName is null)
                {
                    updated = current;
                    error = $"Unknown UI setting '{string.Join('.', segments.Take(index + 1))}'.";
                    return false;
                }

                if (index == segments.Length - 1)
                {
                    var incoming = ToJsonNode(value);
                    if (mergeObjectValues
                        && target[propertyName] is JsonObject existingObject
                        && incoming is JsonObject incomingObject)
                    {
                        if (!TryMergeJsonObject(
                                existingObject,
                                incomingObject,
                                [.. path, propertyName],
                                out error))
                        {
                            updated = current;
                            return false;
                        }
                    }
                    else
                    {
                        target[propertyName] = incoming;
                    }

                    continue;
                }

                path.Add(propertyName);
                if (target[propertyName] is not JsonObject child)
                {
                    updated = current;
                    error = $"UI setting '{string.Join('.', segments.Take(index + 1))}' is not an object.";
                    return false;
                }

                target = child;
            }
        }

        try
        {
            updated = root.Deserialize<UiConfigDto>(UiConfigJsonOptions)
                ?? throw new JsonException("The UI configuration was empty.");
            if (!TryValidateUiConfig(updated, out error))
            {
                updated = current;
                return false;
            }

            error = null;
            return true;
        }
        catch (JsonException exception)
        {
            updated = current;
            error = $"Invalid UI setting value: {exception.Message}";
            return false;
        }
    }

    private static bool TryMergeJsonObject(
        JsonObject target,
        JsonObject incoming,
        IReadOnlyList<string> path,
        out string? error)
    {
        var duplicate = incoming
            .GroupBy(property => property.Key, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault(group => group.Count() > 1);
        if (duplicate is not null)
        {
            error = $"Duplicate UI setting '{string.Join('.', path.Append(duplicate.Key))}'.";
            return false;
        }

        foreach (var (incomingName, incomingValue) in incoming)
        {
            var propertyName = target
                .Select(property => property.Key)
                .FirstOrDefault(name => string.Equals(name, incomingName, StringComparison.OrdinalIgnoreCase));
            if (propertyName is null && !IsOpenDictionaryPath(path))
            {
                error = $"Unknown UI setting '{string.Join('.', path.Append(incomingName))}'.";
                return false;
            }

            propertyName ??= incomingName;
            if (target[propertyName] is JsonObject targetObject && incomingValue is JsonObject incomingObject)
            {
                if (!TryMergeJsonObject(targetObject, incomingObject, [.. path, propertyName], out error))
                    return false;
            }
            else
            {
                target[propertyName] = incomingValue?.DeepClone();
            }
        }

        error = null;
        return true;
    }

    private static bool TryValidateUiConfig(UiConfigDto config, out string? error)
    {
        if (config.RatingSystemOptions is null)
        {
            error = "UI setting 'ratingSystemOptions' cannot be null.";
            return false;
        }

        if (!Enum.IsDefined(config.RatingSystemOptions.Type)
            || !Enum.IsDefined(config.RatingSystemOptions.StarPrecision))
        {
            error = "UI rating-system options contain an unsupported enum value.";
            return false;
        }

        if (config.KeybindingOverrides is null)
        {
            error = "UI setting 'keybindingOverrides' cannot be null.";
            return false;
        }

        var normalizedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var (key, value) in config.KeybindingOverrides)
        {
            if (string.IsNullOrWhiteSpace(key) || string.IsNullOrWhiteSpace(value))
                continue;
            if (!normalizedKeys.Add(key.Trim()))
            {
                error = $"Duplicate UI keybinding override '{key.Trim()}'.";
                return false;
            }
        }

        error = null;
        return true;
    }

    private static bool IsOpenDictionaryPath(IReadOnlyList<string> path)
        => path.Count == 1
            && string.Equals(path[0], "keybindingOverrides", StringComparison.OrdinalIgnoreCase);

    private static JsonNode? ToJsonNode(object? value)
    {
        return value switch
        {
            null => null,
            JsonElement element => JsonNode.Parse(element.GetRawText()),
            JsonNode node => node.DeepClone(),
            _ => JsonSerializer.SerializeToNode(value, value.GetType(), UiConfigJsonOptions),
        };
    }

    private sealed class UiConfigValidationException(string message) : Exception(message);

    private static DownloaderPermissions BuildDownloaderPermissions(string url)
        => DownloaderService.BuildDownloaderPermissions(url);

    private static async Task<AuthorizationResult?> AuthorizeDownloaderTargetAsync(
        DownloaderEntity entity,
        int? entityId,
        bool writeAccess,
        CovePrincipal? principal,
        IAuthorizationService authorizationService,
        CancellationToken ct)
    {
        if (!entityId.HasValue)
            return null;

        var requirement = entity switch
        {
            DownloaderEntity.Video => (EntityKinds.Video, writeAccess ? Permissions.VideosWrite : Permissions.VideosRead),
            DownloaderEntity.Image => (EntityKinds.Image, writeAccess ? Permissions.ImagesWrite : Permissions.ImagesRead),
            DownloaderEntity.Gallery => (EntityKinds.Gallery, writeAccess ? Permissions.GalleriesWrite : Permissions.GalleriesRead),
            DownloaderEntity.Audio => (EntityKinds.Audio, writeAccess ? Permissions.AudiosWrite : Permissions.AudiosRead),
            DownloaderEntity.Text => (EntityKinds.Text, writeAccess ? Permissions.TextsWrite : Permissions.TextsRead),
            _ => ((string EntityKind, string Permission)?)null,
        };

        if (requirement is null)
            return null;

        return await authorizationService.AuthorizeAsync(
            principal,
            requirement.Value.Permission,
            new EntityRef(requirement.Value.EntityKind, entityId.Value.ToString()),
            ct);
    }

    private static ObjectResult ForbiddenResult(AuthorizationResult result) => new(new
    {
        code = "FORBIDDEN",
        message = result.Reason ?? "Forbidden.",
        missing = result.MissingPermission,
    })
    { StatusCode = StatusCodes.Status403Forbidden };

    private static string BuildBatchDownloadCompletionMessage(DownloaderBatchExecutionSummary summary)
    {
        var parts = new List<string>
        {
            $"Downloaded {summary.SucceededCount} of {summary.TotalCount} item{(summary.TotalCount == 1 ? string.Empty : "s")}."
        };

        if (summary.SkippedCount > 0)
            parts.Add($"Skipped {summary.SkippedCount}.");

        if (summary.FailedCount > 0)
            parts.Add($"Failed {summary.FailedCount}.");

        if (!string.IsNullOrWhiteSpace(summary.FollowUpJobId))
            parts.Add($"Queued follow-up generate job {summary.FollowUpJobId}.");

        if (summary.Issues.Count > 0)
        {
            parts.Add(string.Join(' ', summary.Issues.Take(2)));
            if (summary.Issues.Count > 2)
                parts.Add($"+{summary.Issues.Count - 2} more issue(s).");
        }

        return string.Join(' ', parts);
    }
}

public record SetLogLevelRequest(string? Level);
