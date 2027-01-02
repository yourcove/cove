using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.AspNetCore.ResponseCompression;
using Microsoft.AspNetCore.SignalR;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.FileProviders;
using Microsoft.IdentityModel.Tokens;
using Serilog;
using Serilog.Events;
using Cove.Api.Hubs;
using Cove.Api.Services;
using Cove.Api.Services.Health;
using Cove.Api.Services.Health.Checks;
using Cove.Api.Services.Health.Fixes;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities.Auth;
using Cove.Core.Entities.Galleries;
using Cove.Core.Events;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Services;
using Cove.Plugins;

// `--version` (the update smoke test) and `--cove-relaunch` (the update restarter) exit here, before
// any host, logging, or data-root setup.
if (Cove.Api.Updates.UpdateCommandLine.Run(args) is int earlyExitCode)
{
    Environment.ExitCode = earlyExitCode;
    return;
}

// A Cove started by the update relauncher on Windows copies its start-up output to the file the
// relauncher shows if this start fails.
Cove.Api.Updates.UpdateConsoleCapture.StartFromEnvironment();

// Ensure enough threads for async I/O under concurrent load
ThreadPool.SetMinThreads(Environment.ProcessorCount * 4, Environment.ProcessorCount * 4);

static async Task EnsurePostgresMigrationInfrastructureAsync(CoveContext db)
{
    var conn = db.Database.GetDbConnection();
    var shouldClose = conn.State != System.Data.ConnectionState.Open;
    if (shouldClose)
        await conn.OpenAsync();

    try
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            CREATE SCHEMA IF NOT EXISTS public;
            CREATE TABLE IF NOT EXISTS public."__EFMigrationsHistory" (
                "MigrationId" character varying(150) NOT NULL,
                "ProductVersion" character varying(32) NOT NULL,
                CONSTRAINT "PK___EFMigrationsHistory" PRIMARY KEY ("MigrationId")
            );
            """;
        await cmd.ExecuteNonQueryAsync();
    }
    finally
    {
        if (shouldClose)
            await conn.CloseAsync();
    }
}

static bool IsWeakJwtSecret(string? secret)
    => string.IsNullOrWhiteSpace(secret)
        || secret == "CHANGE_ME_TO_A_RANDOM_SECRET_AT_LEAST_32_CHARS"
        || Encoding.UTF8.GetByteCount(secret) < 32;

static int? ReadSavedDatabaseCacheMb(string configPath)
{
    try
    {
        if (!File.Exists(configPath))
            return null;
        using var document = JsonDocument.Parse(File.ReadAllText(configPath));
        return document.RootElement.TryGetProperty("databaseCacheMb", out var value) && value.TryGetInt32(out var mb)
            ? Math.Clamp(mb, PostgresConfig.MinSharedBuffersMb, PostgresConfig.MaxSharedBuffersMb)
            : null;
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException)
    {
        // The settings file is loaded and reported in full after startup; the default applies until then.
        return null;
    }
}

static void ApplySavedFfmpegPaths(CoveConfiguration config, string configPath)
{
    try
    {
        SavedFfmpegPaths.TryRead(configPath)?.ApplyAtStartup(config);
    }
    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
    {
        // The settings file is loaded and reported in full after startup; ffmpeg is detected instead.
    }
}

static string GenerateJwtSecret()
    => Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));

static LogEventLevel ParseSerilogLogLevel(string? level)
    => level?.Trim().ToLowerInvariant() switch
    {
        "trace" or "verbose" => LogEventLevel.Verbose,
        "debug" => LogEventLevel.Debug,
        "warning" or "warn" => LogEventLevel.Warning,
        "error" => LogEventLevel.Error,
        "critical" or "fatal" => LogEventLevel.Fatal,
        _ => LogEventLevel.Information,
    };

static string GetApplicationLogFilePath()
{
    var logDir = Path.Combine(CoveDefaultPaths.GetDataRoot(), "logs");
    Directory.CreateDirectory(logDir);
    return Path.Combine(logDir, "cove-.log");
}

// Verify the config/data directory is writeable BEFORE the logging pipeline is
// built. The very first thing startup does is create a log file inside this
// directory, so if it is read-only (a common Docker bind-mount uid mismatch)
// the process would otherwise die during logger construction with no log output
// at all. Emit a clear, actionable error to stderr and exit cleanly instead.
static void EnsureDataRootWriteable()
{
    var dataRoot = CoveDefaultPaths.GetDataRoot();
    try
    {
        Directory.CreateDirectory(dataRoot);
        var probePath = Path.Combine(dataRoot, ".cove-write-probe-" + Guid.NewGuid().ToString("N"));
        File.WriteAllText(probePath, string.Empty);
        File.Delete(probePath);
    }
    catch (Exception ex)
    {
        Console.Error.WriteLine(
            $"FATAL: Cove cannot write to its config/data directory '{dataRoot}' (set via COVE_HOME).");
        var (uid, gid) = ReadProcessIds();
        var ids = uid is null ? "1000:1000" : $"{uid}:{gid}";
        Console.Error.WriteLine(
            $"In Docker this usually means the mounted volume is owned by a different user than the one Cove runs as ('{Environment.UserName}', uid:gid {ids}).");
        Console.Error.WriteLine(
            $"Fix the host directory permissions, e.g. 'chown -R {ids} ./cove-data', or run the container with a matching --user.");
        Console.Error.WriteLine($"Underlying error: {ex.GetType().Name}: {ex.Message}");
        Environment.Exit(1);
    }
}

// The effective uid and gid on Linux, read from /proc so the startup error names the ids the process
// really runs as rather than the ones the images are expected to use; null elsewhere.
static (string? Uid, string? Gid) ReadProcessIds()
{
    try
    {
        if (!OperatingSystem.IsLinux())
            return (null, null);
        string? uid = null, gid = null;
        foreach (var line in File.ReadLines("/proc/self/status"))
        {
            // "Uid:\t<real>\t<effective>\t<saved>\t<fs>"
            var fields = line.Split('\t', StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length >= 3 && fields[0] == "Uid:") uid = fields[2];
            else if (fields.Length >= 3 && fields[0] == "Gid:") gid = fields[2];
        }
        return uid is null || gid is null ? (null, null) : (uid, gid);
    }
    catch (IOException)
    {
        return (null, null);
    }
}

static async Task<bool> HasPostgresApplicationTablesAsync(CoveContext db)
{
    var conn = db.Database.GetDbConnection();
    var shouldClose = conn.State != System.Data.ConnectionState.Open;
    if (shouldClose)
        await conn.OpenAsync();

    try
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT 1
            FROM information_schema.tables
            WHERE table_schema = 'public'
              AND table_type = 'BASE TABLE'
              AND table_name <> '__EFMigrationsHistory'
            LIMIT 1
            """;
        return await cmd.ExecuteScalarAsync() != null;
    }
    finally
    {
        if (shouldClose)
            await conn.CloseAsync();
    }
}

static async Task<bool> HasPostgresColumnAsync(CoveContext db, string tableName, string columnName)
{
    var conn = db.Database.GetDbConnection();
    var shouldClose = conn.State != System.Data.ConnectionState.Open;
    if (shouldClose)
        await conn.OpenAsync();

    try
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT 1
            FROM information_schema.columns
            WHERE table_schema = 'public'
              AND table_name = @tableName
              AND column_name = @columnName
            LIMIT 1
            """;

        var tableParameter = cmd.CreateParameter();
        tableParameter.ParameterName = "tableName";
        tableParameter.Value = tableName;
        cmd.Parameters.Add(tableParameter);

        var columnParameter = cmd.CreateParameter();
        columnParameter.ParameterName = "columnName";
        columnParameter.Value = columnName;
        cmd.Parameters.Add(columnParameter);

        return await cmd.ExecuteScalarAsync() != null;
    }
    finally
    {
        if (shouldClose)
            await conn.CloseAsync();
    }
}

static async Task<bool> HasPostgresTableAsync(CoveContext db, string tableName)
{
    var conn = db.Database.GetDbConnection();
    var shouldClose = conn.State != System.Data.ConnectionState.Open;
    if (shouldClose)
        await conn.OpenAsync();

    try
    {
        await using var cmd = conn.CreateCommand();
        cmd.CommandText = """
            SELECT 1
            FROM information_schema.tables
            WHERE table_schema = 'public'
              AND table_type = 'BASE TABLE'
              AND table_name = @tableName
            LIMIT 1
            """;

        var tableParameter = cmd.CreateParameter();
        tableParameter.ParameterName = "tableName";
        tableParameter.Value = tableName;
        cmd.Parameters.Add(tableParameter);

        return await cmd.ExecuteScalarAsync() != null;
    }
    finally
    {
        if (shouldClose)
            await conn.CloseAsync();
    }
}

try
{
    var builder = WebApplication.CreateBuilder(args);
    var isIntegrationTest = builder.Environment.IsEnvironment("IntegrationTest");
    var isIntegrationStartupTest = builder.Environment.IsEnvironment("IntegrationStartup");
    var isTestHarness = isIntegrationTest || isIntegrationStartupTest;
    var integrationStartupReady = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

    var runtimeLogLevelManager = new RuntimeLogLevelManager(
        ParseSerilogLogLevel(builder.Configuration.GetValue<string>("Cove:LogLevel")),
        traceExpired: restoredLevel => Log
            .ForContext<RuntimeLogLevelManager>()
            .Information(
                "Temporary Trace logging expired; restored {LogLevel}",
                restoredLevel));
    builder.Services.AddSingleton(runtimeLogLevelManager);

    if (isTestHarness)
    {
        Log.Logger = new LoggerConfiguration()
            .MinimumLevel.Warning()
            .CreateLogger();
    }
    else
    {
        EnsureDataRootWriteable();

        Log.Logger = new LoggerConfiguration()
            .WriteTo.Console(CoveTextLogFormatter.Instance)
            .WriteTo.File(CoveTextLogFormatter.Instance, GetApplicationLogFilePath(), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30, shared: true)
            .CreateBootstrapLogger();
        // After the bootstrap logger, so a rejected telemetry setting is reported.
        var telemetry = CoveTelemetry.Configure(builder.Configuration, builder.Services);

        // Serilog
        builder.Host.UseSerilog((context, services, configuration) => configuration
            .ReadFrom.Configuration(context.Configuration)
            .ReadFrom.Services(services)
            .Enrich.FromLogContext()
            .MinimumLevel.ControlledBy(services.GetRequiredService<RuntimeLogLevelManager>().LevelSwitch)
            .MinimumLevel.Override("Microsoft", Serilog.Events.LogEventLevel.Warning)
            .MinimumLevel.Override("System", Serilog.Events.LogEventLevel.Warning)
            .WriteTo.Console(CoveTextLogFormatter.Instance)
            .WriteTo.File(CoveTextLogFormatter.Instance, GetApplicationLogFilePath(), rollingInterval: RollingInterval.Day, retainedFileCountLimit: 30, shared: true)
            .WriteTo.Sink(new SignalRLogSink())
            .WriteToCoveTelemetry(telemetry, context.Configuration));
    }

    // Bind configuration
    var coveConfig = builder.Configuration.GetSection("Cove");
    builder.Services.Configure<CoveConfiguration>(coveConfig);
    builder.Services.Configure<AuthConfig>(coveConfig.GetSection("Auth"));
    builder.Services.Configure<PostgresConfig>(coveConfig.GetSection("Postgres"));

    // Register a singleton CoveConfiguration instance so all consumers share the same mutable object
    var coveCfgInstance = coveConfig.Get<CoveConfiguration>() ?? new CoveConfiguration();
    if (IsWeakJwtSecret(coveCfgInstance.Auth.JwtSecret))
        coveCfgInstance.Auth.JwtSecret = GenerateJwtSecret();
    coveCfgInstance.GeneratedPath = CoveDefaultPaths.ResolveDataPath(coveCfgInstance.GeneratedPath);
    coveCfgInstance.CachePath = CoveDefaultPaths.ResolveDataPath(coveCfgInstance.CachePath);
    coveCfgInstance.ExtensionPaths = coveCfgInstance.ExtensionPaths
        .Select(CoveDefaultPaths.ResolveDataPath)
        .Distinct(StringComparer.OrdinalIgnoreCase)
        .ToList();
    if (!isTestHarness)
        ApplySavedFfmpegPaths(coveCfgInstance, Path.Combine(CoveDefaultPaths.GetDataRoot(), "cove-config.json"));
    builder.Services.AddSingleton(coveCfgInstance);
    builder.Services.AddSingleton<IFileManagerLauncher, FileManagerLauncher>();

    // Database - EF Core + PostgreSQL
    var pgSection = coveConfig.GetSection("Postgres");
    var connectionString = pgSection.GetValue<string>("ConnectionString");
    if (string.IsNullOrEmpty(connectionString))
    {
        // Build from individual settings (managed or external). Maximum Pool Size must stay comfortably
        // below the server's max_connections, which also has to cover Cove's unpooled connections and
        // PostgreSQL's reserved superuser slots: managed Postgres sets 150 (PostgresManagerService).
        // The all-in-one image does not use this string; it sets its own in docker/Dockerfile (#864).
        var pgPort = pgSection.GetValue<int?>("Port") ?? 5433;
        var pgDb = pgSection.GetValue<string>("Database") ?? "cove";
        connectionString = $"Host=127.0.0.1;Port={pgPort};Database={pgDb};Username=postgres;Trust Server Certificate=true;Minimum Pool Size=2;Maximum Pool Size=100;Timeout=15;Command Timeout=30";
    }
    coveCfgInstance.DatabaseConnectionString = connectionString;
    builder.Services.AddCoveData(connectionString, runBackgroundMaterializers: !isIntegrationStartupTest);
    builder.Services.AddScoped<Cove.Api.Services.SegmentSpanIndexSearch>();

    // Event bus (singleton for cross-service communication)
    builder.Services.AddSingleton<IEventBus, EventBus>();

    // Job service (background task processing)
    builder.Services.AddHttpContextAccessor();
    // Use existing public contract types so extensions compiled with the published SDK
    // can request the same page projection as the built-in video list.
    builder.Services.AddScoped<Func<IReadOnlyList<Cove.Core.Entities.Video>, CancellationToken, Task<List<VideoDto>>>>(sp =>
    {
        var presenter = new Cove.Api.Controllers.VideosController.VideoListPresenter(
            sp.GetRequiredService<CoveContext>(), sp.GetRequiredService<CustomFieldService>(),
            sp.GetRequiredService<IHttpContextAccessor>().HttpContext,
            sp.GetRequiredService<ICurrentPrincipalAccessor>().Current?.Has(Cove.Core.Auth.Permissions.FilesRead) == true,
            sp.GetRequiredService<CoveConfiguration>(), sp.GetService<HealthCheckRegistry>());
        return presenter.MapAsync;
    });
    builder.Services.AddSingleton<JobRequestCapture>();
    builder.Services.AddSingleton<JobHistoryStore>();
    builder.Services.AddSingleton<IJobHistoryStore>(sp => sp.GetRequiredService<JobHistoryStore>());
    builder.Services.AddHostedService(sp => sp.GetRequiredService<JobHistoryStore>());
    builder.Services.AddSingleton<IJobOutageGuard, DatabaseOutageGuard>();
    builder.Services.AddSingleton<JobService>();
    builder.Services.AddSingleton<IJobService>(sp => sp.GetRequiredService<JobService>());
    builder.Services.AddHostedService(sp => sp.GetRequiredService<JobService>());

    // Gallery services (zip reading, gallery parsing, etc.)
    builder.Services.AddGalleryServices();

    // Application services
    builder.Services.AddSingleton<ThumbnailService>();
    builder.Services.AddSingleton<VideoGeneratedAssetCoordinator>();
    builder.Services.AddSingleton<IThumbnailService>(sp => sp.GetRequiredService<ThumbnailService>());
    builder.Services.AddSingleton<IVideoAssetGenerator>(sp => sp.GetRequiredService<ThumbnailService>());
    builder.Services.AddSingleton<IFingerprintService, FingerprintService>();
    builder.Services.AddSingleton<FileFingerprintWriter>();
    builder.Services.AddSingleton<NonVideoGenerationService>();
    builder.Services.AddSingleton<GenerateJobService>();
    // Forwarded rather than registered as the implementation, so in-repo callers keep resolving the
    // concrete type while extensions, which can bind only Cove.Core, resolve the interface and get this
    // same host instance.
    builder.Services.AddSingleton<IGenerateService>(sp => sp.GetRequiredService<GenerateJobService>());
    builder.Services.AddSingleton<IdentifyJobService>();
    builder.Services.AddSingleton<EntityResearchJobService>();
    // Forwarded rather than registered as the implementation, so the controller keeps resolving the
    // concrete type while extensions, which can bind only Cove.Core, resolve the interface and get
    // this same host instance.
    builder.Services.AddSingleton<IIdentifyService>(sp => sp.GetRequiredService<IdentifyJobService>());
    builder.Services.AddScoped<GenerateEstimateService>();
    builder.Services.AddSingleton<IMediaProbeService, FfprobeMediaProbeService>();
    builder.Services.AddSingleton<IVideoSourceHealthProbe, VideoSourceHealthProbe>();
    builder.Services.AddSingleton<FfmpegConcurrencyLimiter>();
    builder.Services.AddSingleton(TimeProvider.System);
    builder.Services.AddSingleton<IScanFileValidator, ScanFileValidator>();
    builder.Services.AddSingleton<IFaceSuggester, EmptyFaceSuggester>();
    builder.Services.AddScoped<IScanService, ScanService>();
    builder.Services.AddScoped<IStreamService, StreamService>();
    builder.Services.AddScoped<FaceCoverService>();
    builder.Services.AddScoped<ICleanService, CleanService>();
    builder.Services.AddSingleton<Cove.Api.Services.MaintenanceState>();
    builder.Services.AddSingleton<Cove.Api.Services.DatabaseMigrationCoordinator>();
    builder.Services.AddScoped<IBackupService, BackupService>();
    builder.Services.AddSingleton<IBlobReferenceCounter, BlobReferenceCounter>();
    builder.Services.AddSingleton<IBlobService, BlobService>();
    builder.Services.AddSingleton<ConfigService>();
    builder.Services.AddSingleton<IFfmpegCapabilities, FfmpegCapabilitiesService>();
    builder.Services.AddSingleton<AuthBypassPrincipalProvider>();
    builder.Services.AddSingleton<ExtensionLoginTicketStore>();
    builder.Services.AddScoped<IExtensionLoginSessionService, ExtensionLoginSessionService>();
    builder.Services.AddSingleton<ExtensionIdentityLinkTicketStore>();
    builder.Services.AddScoped<ExtensionIdentityLinkService>();
    builder.Services.AddScoped<IExtensionIdentityLinkService>(provider =>
        provider.GetRequiredService<ExtensionIdentityLinkService>());
    builder.Services.AddSingleton<ScraperService>();
    builder.Services.AddSingleton<IVideoCoverService, VideoCoverService>();
    builder.Services.AddScoped<VideoCoverComparisonService>();
    builder.Services.AddScoped<IVideoMetadataApplyService, VideoMetadataApplyService>();
    builder.Services.AddScoped<IGroupMetadataApplyService, GroupMetadataApplyService>();
    builder.Services.AddScoped<PerformerScrapeService>();
    builder.Services.AddScoped<ScrapeAttemptService>();
    builder.Services.AddSingleton<DownloaderService>();
    builder.Services.AddSingleton<IDownloaderService>(provider => provider.GetRequiredService<DownloaderService>());
    builder.Services.AddSingleton<IDownloaderSiteLoginProvider, DownloaderSiteLoginProvider>();
    builder.Services.AddScoped<IVideoFileMaintenanceService, VideoFileMaintenanceService>();
    builder.Services.AddScoped<VideoTimelineDependencyService>();
    builder.Services.AddSingleton<ITranscodeService, TranscodeService>();
    builder.Services.AddSingleton<SubtitleTrackService>();
    builder.Services.AddScoped<StashMigrationService>();
    builder.Services.AddScoped<ITagProvenanceService, TagProvenanceService>();
    builder.Services.AddScoped<ImageDeletionService>();
    builder.Services.AddScoped<EntityHostDependencyService>();
    builder.Services.AddSingleton(PhysicalFileAccessCoordinator.Shared);
    builder.Services.AddSingleton<HardwareEncodeSessionGate>();
    builder.Services.AddSingleton<VideoConversionJobService>();
    builder.Services.AddSingleton<PhysicalFileDeletionRecoverySignal>();
    builder.Services.AddScoped<PhysicalFileDeletionService>();
    builder.Services.AddScoped<BulkEntityDeletionService>();
    builder.Services.AddScoped<BulkDeletionJobService>();
    builder.Services.AddScoped<DuplicateSearchJobService>();
    builder.Services.AddScoped<DuplicateSearchExecutionService>();
    builder.Services.AddScoped<DuplicateResolutionService>();
    builder.Services.AddScoped<VideoMergeService>();
    builder.Services.AddSingleton(provider => new HealthCheckRegistry(provider.GetServices<IHealthCheck>(), provider.GetServices<IHealthFix>()));
    builder.Services.AddSingleton<IHealthCheck, MissingFilesHealthCheck>();
    builder.Services.AddSingleton<IHealthCheck, UnreadableMediaHealthCheck>();
    builder.Services.AddSingleton<IHealthCheck, MissingAssetsHealthCheck>();
    builder.Services.AddSingleton<IHealthFix, IgnoreFix>();
    builder.Services.AddSingleton<IHealthFix, RelinkFileFix>();
    builder.Services.AddSingleton<IHealthFix, RemoveRecordFix>();
    builder.Services.AddSingleton<IHealthFix, ConfirmFolderRemovedFix>();
    builder.Services.AddSingleton<IHealthFix, ReprobeFix>();
    builder.Services.AddSingleton<IHealthFix, RegenerateAssetsFix>();
    builder.Services.AddSingleton<IHealthFix, RescanLibraryFix>();
    builder.Services.AddScoped<FileHealthRunService>();
    builder.Services.AddScoped<FileHealthExecutionService>();
    builder.Services.AddScoped<FileHealthFixService>();
    builder.Services.AddScoped<FileHealthDiagnostics>();
    builder.Services.AddScoped<FileHealthIssueRecorder>();
    builder.Services.AddSingleton<VideoAlignmentExtractor>();
    builder.Services.AddSingleton<VideoTimelineConfirmation>();
    builder.Services.AddSingleton<FaceReviewPreviewCache>();
    builder.Services.AddScoped<IFieldProvenanceService, FieldProvenanceService>();
    builder.Services.AddScoped<IFieldProvenanceBatchRecorder, FieldProvenanceService>();
    builder.Services.AddScoped<TagApplicationService>();
    builder.Services.AddSingleton<CustomFieldJsonIndexReconciler>();
    builder.Services.AddSingleton<CustomFieldJsonIndexJobService>();
    // Asset-level HNSW indexes over embeddings, built once a library has rows for them (the V1_0
    // migration only creates them when embeddings already exist at migration time).
    builder.Services.AddSingleton<EmbeddingAnnIndexReconciler>();
    if (!isIntegrationStartupTest)
        builder.Services.AddHostedService<EmbeddingAnnIndexMaintenanceService>();
    builder.Services.AddScoped<CustomFieldService>();
    builder.Services.AddSingleton<TextExtractionService>();
    builder.Services.AddScoped<AiDataPurgeService>();
    builder.Services.AddScoped<DynamicGroupResolver>();
    builder.Services.AddScoped<IDynamicGroupSource, FilterDynamicGroupSource>();
    builder.Services.AddScoped<IDynamicGroupSource, SaveForLaterDynamicGroupSource>();
    builder.Services.AddScoped<IDynamicGroupSource, WatchHistoryDynamicGroupSource>();
    builder.Services.AddScoped<IDynamicGroupSource, ContinueWatchingDynamicGroupSource>();
    builder.Services.AddHttpClient("scraper", client =>
    {
        client.DefaultRequestHeaders.UserAgent.ParseAdd("Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/124.0.0.0 Safari/537.36");
        client.DefaultRequestHeaders.Accept.ParseAdd("text/html,application/xhtml+xml,application/xml;q=0.9,*/*;q=0.8");
        client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en-US,en;q=0.9");
        client.Timeout = TimeSpan.FromSeconds(45);
    })
    .ConfigurePrimaryHttpMessageHandler(() => new HttpClientHandler
    {
        AllowAutoRedirect = true,
        MaxAutomaticRedirections = 10,
        UseCookies = true,
        CookieContainer = new System.Net.CookieContainer(),
        AutomaticDecompression = System.Net.DecompressionMethods.All,
    });
    builder.Services.AddHttpClient<MetadataServerService>();
    // Runtime extensions can bind only Cove.Core types, so surface the Cove.Api metadata-server client
    // through its Cove.Core interface (as IReferencePerformerImporter below does).
    builder.Services.AddTransient<IMetadataServerService>(sp => sp.GetRequiredService<MetadataServerService>());
    // Lets extensions (AI.Faces) enrich a newly-created performer from a configured metadata server
    // when a reference/SAIE match is accepted. Singleton so it is shared into extension containers; it
    // opens its own scope per call.
    builder.Services.AddSingleton<IReferencePerformerImporter, ReferencePerformerImporter>();

    // Extension system
    var extensionsDataDir = CoveDefaultPaths.GetDataSubdirectory("extensions");
    Directory.CreateDirectory(extensionsDataDir);
    var coveVersion = Cove.Core.Common.CoveVersion.Display;
    var extensionContext = new ExtensionContext
    {
        Configuration = builder.Configuration,
        DataDirectory = extensionsDataDir,
        CoveVersion = coveVersion
    };
    var extensionManager = new ExtensionManager(extensionContext);
    // Discover .NET plugin DLLs from extensions directory
    extensionManager.DiscoverExtensions(extensionsDataDir);
    // Register built-in extensions
    extensionManager.Register(new Cove.Api.Extensions.ThemeCollectionExtension());
    extensionManager.Register(new Cove.Api.Extensions.DirectFileDownloaderExtension());
    CoveContext.SetDataExtensions(extensionManager.Extensions.OfType<IDataExtension>());
    // Keep the EF model's data-extension set in sync when extensions are installed/uninstalled at
    // runtime, so a newly installed data extension's entity types resolve without an app restart.
    extensionManager.DataExtensionsChanged = () =>
        CoveContext.SetDataExtensions(extensionManager.Extensions.OfType<IDataExtension>());
    builder.Services.AddSingleton(extensionManager);
    builder.Services.AddSingleton<IExtensionContributionRuntime>(extensionManager);
    builder.Services.AddSingleton<IExtensionEntityFilterRuntime, ExtensionEntityFilterRuntime>();
    builder.Services.AddScoped<ExtensionEntityFilterService>();
    // The cross-extension capability/service exchange: extensions publish shared-contract services
    // here and consume siblings' contributions, since each extension lives in its own container.
    builder.Services.AddSingleton<IExtensionServiceExchange, ExtensionServiceExchange>();
    builder.Services.AddSingleton<IExtensionStoreFactory>(sp => new Cove.Data.Repositories.EfExtensionStoreFactory(sp));
    builder.Services.AddSingleton<IExtensionRegistry>(sp =>
    {
        var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
        var http = httpFactory.CreateClient("ExtensionRegistry");
        http.DefaultRequestHeaders.UserAgent.ParseAdd("Cove/1.0");
        return new GitHubExtensionRegistry(
            http,
            coveVersion: extensionContext.CoveVersion,
            registryBaseUrl: coveConfig.GetValue<string>("ExtensionRegistryBaseUrl"));
    });
    builder.Services.AddHttpClient("ExtensionRegistry");

    // Cove's own updates: checks for every install kind, in-place install for native builds.
    builder.Services.AddHttpClient("CoveUpdates");
    builder.Services.AddSingleton<Cove.Api.Updates.UpdateService>();
    if (!isTestHarness)
        builder.Services.AddHostedService<Cove.Api.Updates.UpdateBackgroundService>();
    builder.Services.AddHostedService<ExtensionEventBridge>();
    extensionManager.ConfigureServices(builder.Services);

    // Managed PostgreSQL — auto-downloads and runs a local PG instance
    var pgManaged = pgSection.GetValue<bool?>("Managed") ?? true;
    if (pgManaged)
    {
        // Saved settings are applied once the app has started, after the managed database is already
        // running, so its cache size is read from the settings file beforehand.
        if (ReadSavedDatabaseCacheMb(Path.Combine(CoveDefaultPaths.GetDataRoot(), "cove-config.json")) is { } databaseCacheMb)
            builder.Services.PostConfigure<PostgresConfig>(postgres => postgres.SharedBuffersMb = databaseCacheMb);
        builder.Services.AddHostedService<PostgresManagerService>();
    }

    // Recovery touches the database during startup, so it must run after the managed PostgreSQL
    // service has made that database reachable.
    builder.Services.AddHostedService<DuplicateSearchRecoveryService>();
    builder.Services.AddHostedService<FileHealthRecoveryService>();
    builder.Services.AddHostedService<PhysicalFileDeletionRecoveryService>();

    // Auth bootstrap (must run AFTER PostgresManagerService so the DB is reachable).
    builder.Services.AddSingleton<Cove.Data.Auth.BootstrapAuthService>();
    builder.Services.AddHostedService(sp => sp.GetRequiredService<Cove.Data.Auth.BootstrapAuthService>());

    // FFmpeg — auto-downloads if not found in PATH or configured path
    builder.Services.AddHostedService<FfmpegManagerService>();

    // SignalR
    builder.Services.AddSignalR()
        .AddJsonProtocol(options =>
        {
            options.PayloadSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        });

    // Auth
    var authConfig = coveConfig.GetSection("Auth");
    var jwtSecret = coveCfgInstance.Auth.JwtSecret;
    var authEnabled = authConfig.GetValue<bool>("Enabled");

    builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
        .AddJwtBearer(options =>
        {
            options.TokenValidationParameters = new TokenValidationParameters
            {
                ValidateIssuer = true,
                ValidateAudience = true,
                ValidateLifetime = true,
                RequireExpirationTime = true,
                ValidateIssuerSigningKey = true,
                ValidIssuer = "Cove",
                ValidAudience = "Cove",
                IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwtSecret))
            };
            // Allow SignalR to authenticate via query string
            options.Events = new JwtBearerEvents
            {
                OnMessageReceived = context =>
                {
                    var accessToken = context.Request.Query["access_token"];
                    var path = context.HttpContext.Request.Path;
                    if (!string.IsNullOrEmpty(accessToken) && path.StartsWithSegments("/hubs"))
                        context.Token = accessToken;
                    return Task.CompletedTask;
                }
            };
        });
    builder.Services.AddAuthorization();

    // MVC + OpenAPI
    builder.Services.AddControllers(options =>
    {
        options.Filters.Add<Cove.Api.Middleware.EntityEventFilter>();
        options.Filters.Add<Cove.Api.Middleware.FaceLinkSuggestionRefreshFilter>();
        options.Filters.Add<Cove.Api.Middleware.AuthExceptionFilter>();
        options.Filters.Add<Cove.Api.Middleware.RelativeDateFilter>();
        options.Filters.Add<Cove.Api.Middleware.PermissionAuthorizationFilter>();
        options.Filters.Add<Cove.Api.Middleware.ConditionalPermissionActionFilter>();
        options.Filters.Add<Cove.Api.Middleware.EntityAccessActionFilter>();
        // [controller] keeps the class name's casing (/api/ApiTokens); lowercase it so every route and the
        // OpenAPI document read the same way. Route matching ignores case, so existing callers are unaffected.
        options.Conventions.Add(new Microsoft.AspNetCore.Mvc.ApplicationModels.RouteTokenTransformerConvention(new Cove.Api.Http.LowercaseRouteTokenTransformer()));
    })
        .AddJsonOptions(options =>
        {
            options.JsonSerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            Cove.Api.Http.CompactTagJson.Apply(options.JsonSerializerOptions);
        });
    // Minimal APIs + extension endpoints + generated schema document
    builder.Services.ConfigureHttpJsonOptions(options =>
    {
        options.SerializerOptions.Converters.Add(new System.Text.Json.Serialization.JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
        Cove.Api.Http.CompactTagJson.Apply(options.SerializerOptions);
    });
    builder.Services.AddOpenApi(options =>
    {
        options.AddOperationTransformer<Cove.Api.Http.OpenApiExtensionSections.OperationTransformer>();
        options.AddDocumentTransformer<Cove.Api.Http.CoveOpenApiDocumentTransformer>();
    });
    builder.Services.AddSingleton<Cove.Api.Http.OpenApiDocumentCache>();

    // Response compression — reduces 22KB video lists to ~2KB
    builder.Services.AddResponseCompression(options =>
    {
        options.EnableForHttps = true;
        options.Providers.Add<BrotliCompressionProvider>();
        options.Providers.Add<GzipCompressionProvider>();
    });
    builder.Services.Configure<BrotliCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);
    builder.Services.Configure<GzipCompressionProviderOptions>(options => options.Level = CompressionLevel.Fastest);

    // Output caching for read-heavy API endpoints
    builder.Services.AddOutputCache(options =>
    {
        options.AddBasePolicy(b => b.NoCache());
        options.AddPolicy("ShortCache", b =>
        {
            b.AddPolicy<Cove.Api.Middleware.AuthAwareOutputCachePolicy>()
                .Expire(TimeSpan.FromSeconds(1))
                .SetVaryByHeader("Authorization", "Cookie", "X-Share-Token", "X-Share-Password")
                .SetLocking(false);

            if (isIntegrationStartupTest)
                b.Tag("api-test-state");
        }, true);
    });

    // In-memory cache for POST query results
    builder.Services.AddMemoryCache();

    // Rate limiting — tight bucket on auth endpoints to slow brute-force; lenient global default.
    builder.Services.AddRateLimiter(options =>
    {
        options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

        // Tight: 10 requests / 15s sliding window per client address. The username is deliberately not
        // part of the key: one address could then try any number of usernames. Guesses at one account
        // from many addresses are stopped by the account lockout instead.
        System.Threading.RateLimiting.RateLimitPartition<string> LimitAuthByClientAddress(HttpContext httpContext)
        {
            var authConfig = httpContext.RequestServices.GetRequiredService<CoveConfiguration>().Auth;
            var key = Cove.Api.Middleware.AuthDisabledRequestGuard.GetRateLimitAddress(httpContext, authConfig)?.ToString() ?? "unknown";
            return System.Threading.RateLimiting.RateLimitPartition.GetSlidingWindowLimiter(key, _ =>
                new System.Threading.RateLimiting.SlidingWindowRateLimiterOptions
                {
                    PermitLimit = isIntegrationStartupTest ? int.MaxValue : 10,
                    Window = TimeSpan.FromSeconds(15),
                    SegmentsPerWindow = 3,
                    QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst,
                    QueueLimit = 0,
                });
        }

        options.AddPolicy("auth-strict", LimitAuthByClientAddress);
        // Each policy counts separately, so sign-in attempts cannot use up the session refreshes of
        // other users who share the address.
        options.AddPolicy("auth-refresh", LimitAuthByClientAddress);

        options.AddPolicy("interactions", httpContext =>
        {
            var ip = httpContext.Connection.RemoteIpAddress?.ToString() ?? "unknown";
            var authHeader = httpContext.Request.Headers.Authorization.ToString();
            var key = !string.IsNullOrWhiteSpace(authHeader) ? authHeader : ip;

            return System.Threading.RateLimiting.RateLimitPartition.GetFixedWindowLimiter(key, _ =>
                new System.Threading.RateLimiting.FixedWindowRateLimiterOptions
                {
                    PermitLimit = 240,
                    Window = TimeSpan.FromMinutes(1),
                    QueueProcessingOrder = System.Threading.RateLimiting.QueueProcessingOrder.OldestFirst,
                    QueueLimit = 0,
                    AutoReplenishment = true,
                });
        });
    });

    // CORS - allow frontend dev server
    builder.Services.AddCors(options =>
    {
        options.AddDefaultPolicy(policy =>
        {
            policy.WithOrigins("http://localhost:5173", "http://localhost:3000")
                .AllowAnyHeader()
                .AllowAnyMethod()
                .AllowCredentials();
        });
    });

    // Snapshot the fully-assembled host services so the extension overlay can share the host's
    // singletons and re-create its scoped services. Must happen after every core/built-in
    // registration and before the root container is built (which makes it immutable).
    extensionManager.CaptureHostServices(builder.Services);

    // Optional HTTPS listener with a certificate from a local CA (see LocalHttpsCertificates). Off unless
    // Cove:HttpsPort is set, because it matters only to clients that need a secure context over the LAN,
    // such as a standalone VR headset using WebXR.
    var httpsPort = coveConfig.GetValue<int?>("HttpsPort");
    LocalHttpsCertificates? httpsCertificates = null;
    if (httpsPort is > 0 && !isTestHarness)
    {
        httpsCertificates = LocalHttpsCertificates.LoadOrCreate(
            Path.Combine(CoveDefaultPaths.GetDataRoot(), "certs"),
            coveConfig.GetSection("HttpsHostNames").Get<string[]>() ?? [],
            DateTimeOffset.UtcNow);
        builder.WebHost.ConfigureKestrel(kestrel =>
            kestrel.ConfigureHttpsDefaults(https => https.ServerCertificate = httpsCertificates.Server));
    }
    builder.Services.AddSingleton(new LocalHttpsStatus(httpsCertificates, httpsPort is > 0 ? httpsPort : null));

    var app = builder.Build();

    IFileProvider? frontendFiles = null;
    if (!isTestHarness)
    {
        frontendFiles = Cove.Api.FrontendAssets.ResolveProvider();
        Cove.Api.FrontendAssets.UseBuildEndpoint(app, frontendFiles);
    }

    // Middleware pipeline
    // UseSerilogRequestLogging removed — adds 3-5ms per request overhead
    app.UseMiddleware<Cove.Api.Middleware.OperationLogContextMiddleware>();
    app.UseMiddleware<Cove.Api.Middleware.CompoundSortValidationMiddleware>();
    app.UseMiddleware<Cove.Api.Middleware.DatabaseUnavailableMiddleware>();

    app.UseResponseCompression();
    app.UseCors();
    app.UseOutputCache();
    app.UseRateLimiter();
    app.UseMiddleware<Cove.Api.Middleware.OutsideIpFailsafeMiddleware>();

    // Extension middleware (runs before auth, after CORS). A single persistent dispatcher invokes the
    // live chain of enabled IMiddlewareExtension instances, so middleware from a runtime-installed
    // extension takes effect immediately without a host restart.
    app.Use((context, next) => extensionManager.InvokeMiddlewareChainAsync(context, _ => next()));

    if (authEnabled)
    {
        app.UseAuthentication();
        app.UseAuthorization();
    }

    // Always run our principal-resolver middleware so [RequiresPermission] can read it.
    // (When auth is disabled the filter short-circuits and treats requests as anonymous-allowed.)
    app.UseMiddleware<Cove.Api.Middleware.CurrentPrincipalMiddleware>();

    // API documentation is served in every environment, but only to signed-in callers while auth is
    // enabled. Swagger UI answers its own requests, so it lives in the branch behind the gate; the
    // document endpoint (mapped below) runs at the end of the pipeline, also after the gate.
    app.UseWhen(
        Cove.Api.Middleware.ApiDocumentationAccessMiddleware.AppliesTo,
        branch =>
        {
            branch.UseMiddleware<Cove.Api.Middleware.ApiDocumentationAccessMiddleware>();
            branch.UseSwaggerUI(options =>
            {
                options.RoutePrefix = Cove.Api.Middleware.ApiDocumentationAccessMiddleware.SwaggerUiRoutePrefix;
                options.SwaggerEndpoint(Cove.Api.Middleware.ApiDocumentationAccessMiddleware.DocumentPath, "Cove");
                options.DocumentTitle = "Cove API";
            });
        });

    // Keep the request that starts each job, so the job can be retried by sending it again.
    app.Use(async (context, next) =>
    {
        await JobRequestCapture.CaptureAsync(context);
        await next();
    });

    // Authorize extension endpoints with the host request scope before exposing extension-owned
    // registrations to endpoint execution. This prevents an extension from replacing Cove's
    // principal, authorization, or audit services for its own authorization decision.
    Cove.Api.Middleware.ExtensionEndpointPipeline.Configure(
        app,
        extensionManager.CreateExtensionScope);

    app.MapGet("/health", async (CoveContext db, CancellationToken ct) =>
    {
        try
        {
            var canConnect = await db.Database.CanConnectAsync(ct);
            return canConnect
                ? Results.Ok(new { status = "ok" })
                : Results.Problem("Database connectivity check failed.", statusCode: StatusCodes.Status503ServiceUnavailable);
        }
        catch (Exception ex)
        {
            return Results.Problem(ex.Message, statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }).AllowAnonymous().WithTags("Health");

    if (isIntegrationStartupTest)
    {
        app.MapGet("/health/startup", () => integrationStartupReady.Task.IsCompletedSuccessfully
            ? Results.Ok(new { status = "ready" })
            : Results.StatusCode(StatusCodes.Status503ServiceUnavailable)).AllowAnonymous();

        app.MapPost("/health/test-reset", async (
            HttpContext httpContext,
            JobService jobs,
            CustomFieldJsonIndexReconciler jsonIndexes,
            Cove.Data.Auth.AuditService audit,
            Cove.Data.Services.SegmentSpanCacheRegistry segmentCache,
            Microsoft.Extensions.Caching.Memory.IMemoryCache memoryCache,
            Microsoft.AspNetCore.OutputCaching.IOutputCacheStore outputCache,
            Cove.Data.Auth.BootstrapAuthService auth,
            Cove.Api.Updates.UpdateService updates,
            IServiceScopeFactory scopeFactory,
            CancellationToken cancellationToken) =>
        {
            var expectedToken = builder.Configuration["Cove:IntegrationTestResetToken"];
            if (string.IsNullOrWhiteSpace(expectedToken)
                || !httpContext.Request.Headers.TryGetValue("X-Cove-Test-Reset-Token", out var suppliedToken)
                || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.UTF8.GetBytes(expectedToken),
                    System.Text.Encoding.UTF8.GetBytes(suppliedToken.ToString())))
            {
                return Results.NotFound();
            }

            var request = await httpContext.Request.ReadFromJsonAsync<IntegrationTestResetRequest>(
                cancellationToken: cancellationToken);
            if (request is null)
                return Results.BadRequest();

            await jobs.CancelAllAndWaitAsync(cancellationToken);
            await audit.FlushAsync(cancellationToken);
            updates.ResetForTests();

            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                var resetDb = scope.ServiceProvider.GetRequiredService<CoveContext>();
                await resetDb.Database.ExecuteSqlRawAsync("""
                    DO $reset$
                    DECLARE
                        table_list text;
                    BEGIN
                        SELECT string_agg(format('%I.%I', schemaname, tablename), ', ')
                        INTO table_list
                        FROM pg_tables
                        WHERE schemaname = 'public'
                          AND tablename <> '__EFMigrationsHistory';

                        IF table_list IS NOT NULL THEN
                            EXECUTE 'TRUNCATE TABLE ' || table_list || ' RESTART IDENTITY CASCADE';
                        END IF;
                    END
                    $reset$;
                    """, cancellationToken);
            }

            // Expression indexes are schema objects and survive TRUNCATE. Reconcile synchronously so
            // one API test's custom-field settings cannot leak physical indexes into the next test.
            await jsonIndexes.ReconcileAsync(cancellationToken: cancellationToken);

            segmentCache.InvalidateAll();
            if (memoryCache is Microsoft.Extensions.Caching.Memory.MemoryCache concreteMemoryCache)
                concreteMemoryCache.Compact(1);
            await outputCache.EvictByTagAsync("api-test-state", cancellationToken);
            await auth.RefreshPermissionCatalogAsync(cancellationToken);

            await using (var scope = scopeFactory.CreateAsyncScope())
            {
                await scope.ServiceProvider
                    .GetRequiredService<DynamicGroupResolver>()
                    .EnsureBuiltInGroupsAsync(cancellationToken);
            }

            await using var personaScope = scopeFactory.CreateAsyncScope();
            var personaDb = personaScope.ServiceProvider.GetRequiredService<CoveContext>();
            var roleNames = request.Personas.Select(persona => persona.Role).Distinct().ToArray();
            var roles = await personaDb.Roles
                .Where(role => roleNames.Contains(role.Name))
                .ToDictionaryAsync(role => role.Name, StringComparer.Ordinal, cancellationToken);
            if (roles.Count != roleNames.Length)
                return Results.Problem("One or more integration-test roles are unavailable.");

            var now = DateTime.UtcNow;
            var users = request.Personas.Select(persona => new User
            {
                Username = persona.Username,
                DisplayName = persona.DisplayName,
                PasswordHash = request.PasswordHash,
                PasswordAlgo = Cove.Data.Auth.PasswordHasher.Algorithm,
                IsActive = true,
                IsLocked = false,
                IsSystem = persona.IsSystem,
                CreatedAt = now,
                UpdatedAt = now,
            }).ToArray();
            personaDb.Users.AddRange(users);
            await personaDb.SaveChangesAsync(cancellationToken);
            personaDb.UserRoleAssignments.AddRange(users.Zip(request.Personas, (user, persona) => new UserRoleAssignment
            {
                UserId = user.Id,
                RoleId = roles[persona.Role].Id,
                GrantedAt = now,
            }));
            await personaDb.SaveChangesAsync(cancellationToken);
            // As after a real start, the instance has an owner even when no persona is one.
            await Cove.Data.Auth.OwnerAccounts.EnsureAsync(personaDb, audit, null, cancellationToken);
            Cove.Data.Auth.OwnerAccounts.Invalidate();

            var tokens = personaScope.ServiceProvider.GetRequiredService<ITokenService>();
            var sessions = new List<LoginResponse>(users.Length);
            foreach (var user in users)
            {
                var pair = await tokens.IssueForUserAsync(
                    user.Id,
                    httpContext.Connection.RemoteIpAddress?.ToString(),
                    httpContext.Request.Headers.UserAgent.ToString(),
                    cancellationToken);
                sessions.Add(new LoginResponse(pair.AccessToken, pair.User.Username));
            }
            return Results.Ok(sessions);
        }).AllowAnonymous();

        app.MapPost("/health/test-shutdown", (
            HttpContext httpContext,
            IHostApplicationLifetime lifetime) =>
        {
            var expectedToken = builder.Configuration["Cove:IntegrationTestResetToken"];
            if (string.IsNullOrWhiteSpace(expectedToken)
                || !httpContext.Request.Headers.TryGetValue("X-Cove-Test-Reset-Token", out var suppliedToken)
                || !System.Security.Cryptography.CryptographicOperations.FixedTimeEquals(
                    System.Text.Encoding.UTF8.GetBytes(expectedToken),
                    System.Text.Encoding.UTF8.GetBytes(suppliedToken.ToString())))
            {
                return Results.NotFound();
            }

            httpContext.Response.OnCompleted(() =>
            {
                lifetime.StopApplication();
                return Task.CompletedTask;
            });
            return Results.Accepted();
        }).AllowAnonymous();
    }

    app.MapControllers();
    app.MapGet(Cove.Api.Middleware.ApiDocumentationAccessMiddleware.DocumentPath, async (HttpContext context, Cove.Api.Http.OpenApiDocumentCache documents) =>
        {
            var document = await documents.GetAsync(context.RequestAborted);
            context.Response.Headers.ETag = document.ETag;
            context.Response.Headers.CacheControl = "private, no-cache";
            var etag = new Microsoft.Net.Http.Headers.EntityTagHeaderValue(document.ETag);
            if (context.Request.GetTypedHeaders().IfNoneMatch.Any(tag =>
                    tag.Equals(Microsoft.Net.Http.Headers.EntityTagHeaderValue.Any) || tag.Compare(etag, useStrongComparison: false)))
                return Results.StatusCode(StatusCodes.Status304NotModified);
            return Results.Bytes(document.Json, "application/json;charset=utf-8");
        })
        .ExcludeFromDescription()
        .WithMetadata(new Cove.Api.Middleware.ApiDocumentationAccessMiddleware.EndpointMarker());
    app.MapHub<JobHub>("/hubs/jobs");
    app.MapHub<LogHub>("/hubs/logs");
    extensionManager.SetRouteBuilder(app);
    // Build the extension overlay before mapping dynamic endpoints so extension handler parameters
    // are correctly recognized as DI services at endpoint-build time.
    extensionManager.PrepareRuntimeServices(app.Services);
    extensionManager.SetupDynamicEndpoints();

    if (!isTestHarness)
    {
        Cove.Api.FrontendAssets.UseSpa(app, frontendFiles!);
    }

    var port = coveConfig.GetValue<int?>("Port") ?? 5073;
    if (!isTestHarness)
        app.Urls.Add($"http://0.0.0.0:{port}");
    if (httpsCertificates != null)
    {
        app.Urls.Add($"https://0.0.0.0:{httpsPort}");
        Log.Information("HTTPS enabled on port {Port} for {HostNames}", httpsPort, string.Join(", ", httpsCertificates.HostNames));
    }

    // Initialize SignalR log sink with hub context
    SignalRLogSink.SetHubContext(app.Services.GetRequiredService<IHubContext<LogHub>>());


    if (isIntegrationTest)
    {
        app.Run();
        return;
    }

    // Kestrel starts accepting requests here, but on first boot the database is still empty until the
    // baseline migration below runs. Flag the schema as initializing so DatabaseUnavailableMiddleware
    // returns a clean 503 to any request arriving in that window instead of a 500 ("relation ... does
    // not exist"). Released as soon as the schema is confirmed ready (below).
    var schemaInitToken = app.Services.GetRequiredService<Cove.Api.Services.MaintenanceState>().BeginInitialization();
    await app.StartAsync();

    if (!isIntegrationTest)
    {
        if (!isTestHarness)
        {
            // Load saved user config (cove-config.json) and apply on top of appsettings.json
            var configSvc = app.Services.GetRequiredService<ConfigService>();
            var savedConfig = await configSvc.LoadSavedConfigAsync();
            if (savedConfig != null)
            {
                await configSvc.SaveConfigAsync(savedConfig); // applies to live IOptions
                Log.Information("Loaded user configuration from {Path}", configSvc.ConfigPath);
            }
        }

        // Prepare database + pre-warm EF Core and connection pool
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            var schemaCurrent = true;

            var isPostgresProvider = string.Equals(
                db.Database.ProviderName,
                "Npgsql.EntityFrameworkCore.PostgreSQL",
                StringComparison.Ordinal);

            if (isPostgresProvider)
            {
                await EnsurePostgresMigrationInfrastructureAsync(db);

                if (!await HasPostgresApplicationTablesAsync(db))
                {
                    Log.Information("Empty database detected - applying V1.0 baseline migration");
                    await db.Database.MigrateAsync();
                    Log.Information("Database created via V1.0 baseline migration");
                }
                else
                {
                    var pendingMigrations = (await db.Database.GetPendingMigrationsAsync()).ToArray();
                    if (pendingMigrations.Length > 0)
                    {
                        schemaCurrent = false;
                        Log.Warning(
                            "Database has {Count} pending migration(s): {Migrations}.",
                            pendingMigrations.Length,
                            string.Join(", ", pendingMigrations));
                    }
                    else
                    {
                        if (!await HasPostgresTableAsync(db, "videos"))
                        {
                            schemaCurrent = false;
                            Log.Warning(
                                "Database is missing required table public.videos. Startup will skip model-dependent warmup until migrations are applied.");
                        }
                        else if (!await HasPostgresColumnAsync(db, "groups", "ShowInVideoLists"))
                        {
                            schemaCurrent = false;
                            Log.Warning(
                                "Database is missing required column public.groups.\"ShowInVideoLists\". Startup will skip model-dependent warmup until migrations are applied.");
                        }
                        else
                        {
                            Log.Information("Database is up to date");
                        }
                    }
                }
            }
            else
            {
                await db.Database.EnsureCreatedAsync();
            }

            if (schemaCurrent)
            {
                // Dashboards reference the built-in dynamic groups by id, so the groups must exist
                // before any request can bootstrap one. Admit DB-backed requests only afterwards.
                await scope.ServiceProvider
                    .GetRequiredService<DynamicGroupResolver>()
                    .EnsureBuiltInGroupsAsync(CancellationToken.None);
            }

            // Schema is now present (freshly migrated or already current); allow DB-backed requests through.
            schemaInitToken.Dispose();

            if (schemaCurrent)
            {
                // Pre-warm: compile EF Core query cache, prime connection pool, JIT hot paths
                _ = await db.Videos.CountAsync();
                _ = await db.Videos.AsNoTracking()
                    .OrderBy(s => s.Id)
                    .Include(s => s.Files).ThenInclude(f => f.Fingerprints)
                    .Include(s => s.VideoTags).ThenInclude(st => st.Tag)
                    .Include(s => s.VideoPerformers).ThenInclude(sp => sp.Performer)
                    .Take(1).AsSplitQuery().ToListAsync();
                Log.Information("EF Core and connection pool pre-warmed");

                if (isPostgresProvider)
                    scope.ServiceProvider.GetRequiredService<CustomFieldJsonIndexJobService>().RequestReconcile();
            }
            else
            {
                Log.Warning("Skipping built-in group sync because database migrations are pending manual approval");
                Log.Warning("Skipping EF Core pre-warm because database migrations are pending manual approval");
            }
        }

        // Initialize extensions after database is ready
        await extensionManager.InitializeAllAsync(app.Services);

        // Collect extension-contributed permissions and content policies (auth integration).
        {
            var permissionRegistry = app.Services.GetRequiredService<Cove.Core.Auth.IPermissionRegistry>();
            foreach (var ext in extensionManager.Extensions)
            {
                if (ext is Cove.Sdk.IPermissionContributor pc)
                {
                    try
                    {
                        var contributed = pc.ContributePermissions().ToList();
                        var rejected = permissionRegistry.RegisterExtensionPermissions(ext.Id, contributed);
                        foreach (var rejection in rejected)
                        {
                            Log.Warning(
                                "Extension {Id} permission {PermissionKey} rejected: {Reason}",
                                ext.Id,
                                rejection.PermissionKey,
                                rejection.Reason);
                        }
                        Log.Information(
                            "Extension {Id} contributed {AcceptedCount} permission(s); {RejectedCount} rejected",
                            ext.Id,
                            contributed.Count - rejected.Count,
                            rejected.Count);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Extension {Id} failed to contribute permissions", ext.Id);
                    }
                }
                if (ext is Cove.Sdk.IContentPolicyContributor cp)
                {
                    try
                    {
                        var policies = cp.ContributePolicies();
                        Log.Information("Extension {Id} contributed {Count} content policy/policies", ext.Id, policies.Count);
                        // Policies are recorded for audit/inspection. Full enforcement at the EF
                        // query-filter layer is part of Schema C Stage 2; v1 stores them so the
                        // surface is documented and the auth services can consult them.
                        Cove.Core.Auth.ContentPolicyRegistry.Register(ext.Id, policies);
                    }
                    catch (Exception ex)
                    {
                        Log.Warning(ex, "Extension {Id} failed to contribute content policies", ext.Id);
                    }
                }
            }

            await app.Services.GetRequiredService<Cove.Data.Auth.BootstrapAuthService>()
                .RefreshPermissionCatalogAsync(CancellationToken.None);
        }

    }

    Log.Information(
        "Cove starting on port {Port} — dataRoot={DataRoot}, managedPostgres={ManagedPostgres}, authEnabled={AuthEnabled}, logLevel={LogLevel}",
        port,
        CoveDefaultPaths.GetDataRoot(),
        coveCfgInstance.Postgres.Managed,
        coveCfgInstance.Auth.Enabled,
        runtimeLogLevelManager.LevelSwitch.MinimumLevel);
    // ApplicationStopping callbacks run before any hosted service is stopped but inside the host's
    // shutdown timeout, so an extension that hangs here would leave the services (managed PostgreSQL
    // among them) an already-cancelled token. Bound it.
    app.Lifetime.ApplicationStopping.Register(() =>
    {
        using var extensionShutdown = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        try
        {
            extensionManager.ShutdownAllAsync(extensionShutdown.Token).WaitAsync(extensionShutdown.Token).GetAwaiter().GetResult();
        }
        catch (OperationCanceledException) when (extensionShutdown.IsCancellationRequested)
        {
            Log.Warning("Extensions did not shut down within 10 seconds; continuing the shutdown");
        }
    });
    try
    {
        await app.Services.GetRequiredService<Cove.Api.Updates.UpdateService>().OnStartupCompletedAsync(CancellationToken.None);
    }
    catch (Exception ex)
    {
        Log.Warning(ex, "Update bookkeeping after startup failed");
    }
    // Extensions have registered their routes by now, so the cached document includes them. Integration
    // tests change routes and settings after startup and warm the cache themselves when they need it.
    if (!isIntegrationTest)
        app.Services.GetRequiredService<Cove.Api.Http.OpenApiDocumentCache>().WarmUp();
    Cove.Api.Updates.UpdateConsoleCapture.Stop();
    integrationStartupReady.TrySetResult();
    await app.WaitForShutdownAsync();
    CoveTelemetry.Shutdown(app.Services);
    // An update under systemd exits with a dedicated code so Restart=on-failure starts the new binary.
    if (Cove.Api.Updates.UpdateRestart.RequestedExitCode is int updateExitCode)
        Environment.ExitCode = updateExitCode;
}
catch (Exception ex)
{
    Log.Fatal(ex, "Application terminated unexpectedly");
    // Log.Logger may still be the silent bootstrap default if the crash happened
    // before the logging pipeline was built, so also write to stderr to guarantee
    // some diagnostic output for very-early startup failures.
    Console.Error.WriteLine($"FATAL: Application terminated unexpectedly: {ex}");

    if (string.Equals(Environment.GetEnvironmentVariable("ASPNETCORE_ENVIRONMENT"), "IntegrationTest", StringComparison.Ordinal))
        throw;
}
finally
{
    CoveTelemetry.BoundLogFlush();
    await Log.CloseAndFlushAsync();
}

public partial class Program
{
}

internal sealed record IntegrationTestResetRequest(
    string PasswordHash,
    IReadOnlyList<IntegrationTestPersona> Personas);

internal sealed record IntegrationTestPersona(
    string Username,
    string DisplayName,
    string Role,
    bool IsSystem);
