using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Cove.Api.Services;
using Cove.Api.Services.Matching;
using Cove.Core.Auth;
using Cove.Core.Common;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Events;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Services;
using System.Net.Http;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Cove.Api.Controllers;

[ApiController]
[Route("api/metadata")]
public class MetadataController(
    IScanService scanService,
    IJobService jobService,
    GenerateJobService generateJobService,
    ICleanService cleanService,
    IServiceScopeFactory scopeFactory,
    IHttpClientFactory httpClientFactory,
    CoveConfiguration config,
    IEventBus eventBus,
    ILogger<MetadataController> logger) : ControllerBase
{
    private static readonly JsonSerializerOptions MetadataExportJsonOptions = new(CoveJson.Default)
    {
        WriteIndented = true,
        ReferenceHandler = ReferenceHandler.IgnoreCycles,
    };

    [HttpPost("scan")]
    [RequiresPermission(Permissions.LibraryScan)]
    [RequiresUnscopedEntityAccess("write")]
    public ActionResult<object> StartScan([FromBody] ScanOptionsDto? opts)
    {
        var enableAllGenerators = opts?.ScanGenerators == true;
        var jobId = scanService.StartScan(new ScanOperationOptions
        {
            Paths = opts?.Paths,
            GenerateCovers = enableAllGenerators || opts?.ScanGenerateCovers == true,
            GeneratePreviews = enableAllGenerators || opts?.ScanGeneratePreviews == true,
            GenerateSprites = enableAllGenerators || opts?.ScanGenerateSprites == true,
            GenerateVrStereo = enableAllGenerators || opts?.ScanGenerateVrStereo == true,
            GeneratePhashes = enableAllGenerators || opts?.ScanGeneratePhashes == true,
            GenerateMd5 = enableAllGenerators || opts?.ScanGenerateMd5 == true,
            GenerateImageThumbnails = enableAllGenerators || opts?.ScanGenerateThumbnails == true,
            GenerateImagePhashes = enableAllGenerators || opts?.ScanGenerateImagePhashes == true,
            GenerateAudioPhashes = enableAllGenerators || opts?.ScanGenerateAudioPhashes == true,
            GenerateTextPhashes = enableAllGenerators || opts?.ScanGenerateTextPhashes == true,
            Rescan = opts?.Rescan == true,
        });
        return Ok(new { jobId });
    }

    /// <summary>
    /// Lists folders the user may target for a selective scan/generate. With no <paramref name="path"/>
    /// it returns the configured library roots; otherwise it returns the immediate subfolders of the
    /// given path. The path MUST be at or below a configured library root — anything else is rejected,
    /// so the folder picker can never drill outside the library.
    /// </summary>
    [HttpGet("library-folders")]
    [RequiresPermission(Permissions.LibraryScan, Permissions.FilesRead, Mode = PermissionMode.Any)]
    public ActionResult<List<LibraryFolderDto>> GetLibraryFolders([FromQuery] string? path, [FromQuery] bool probeChildren = true)
    {
        var roots = config.CovePaths
            .Select(covePath => covePath.Path)
            .Where(rootPath => !string.IsNullOrWhiteSpace(rootPath))
            .Select(rootPath => CanonicalizePath(rootPath!))
            .Where(rootPath => rootPath.Length > 0)
            .Distinct(PathComparer)
            .ToList();

        if (string.IsNullOrWhiteSpace(path))
        {
            return Ok(roots
                .OrderBy(root => root, PathComparer)
                .Select(root => new LibraryFolderDto(root, root, !probeChildren || SafeHasSubdirectories(root)))
                .ToList());
        }

        var requested = CanonicalizePath(path);
        var isLogicallyContained = roots.Any(root => IsAtOrUnderPath(requested, root));
        var physicalRoots = roots
            .Select(ResolvePhysicalPath)
            .Where(root => root.Length > 0)
            .ToList();
        var physicalRequested = ResolvePhysicalPath(requested);
        if (requested.Length == 0 || !isLogicallyContained || physicalRequested.Length == 0 || !physicalRoots.Any(root => IsAtOrUnderPath(physicalRequested, root)))
            return StatusCode(StatusCodes.Status403Forbidden, new { code = "OUTSIDE_LIBRARY", message = "Path is not within a configured library folder." });

        if (!Directory.Exists(requested))
            return Ok(new List<LibraryFolderDto>());

        try
        {
            return Ok(Directory.GetDirectories(requested)
                .Select(CanonicalizePath)
                .Select(dir => new { Logical = dir, Physical = ResolveChildPhysicalPath(dir, physicalRequested) })
                .Where(dir => dir.Logical.Length > 0 && dir.Physical.Length > 0
                    && physicalRoots.Any(root => IsAtOrUnderPath(dir.Physical, root)))
                .Select(dir => dir.Logical)
                .OrderBy(dir => dir, PathComparer)
                .Select(dir => new LibraryFolderDto(dir[(dir.LastIndexOf('/') + 1)..], dir, !probeChildren || SafeHasSubdirectories(dir)))
                .ToList());
        }
        catch (Exception ex) when (ex is UnauthorizedAccessException or IOException)
        {
            logger.LogWarning(ex, "Failed to list subfolders of {Path}", requested);
            return Ok(new List<LibraryFolderDto>());
        }
    }

    [HttpGet("filesystem-policy")]
    [RequiresPermission(Permissions.LibraryScan, Permissions.FilesRead, Permissions.GroupsRead, Mode = PermissionMode.Any)]
    public ActionResult<object> GetFilesystemPolicy()
        => Ok(new { caseSensitive = FilesystemPaths.PathComparison == StringComparison.Ordinal });

    private static string CanonicalizePath(string path)
    {
        try { return Path.TrimEndingDirectorySeparator(Path.GetFullPath(path.Trim())).Replace('\\', '/'); }
        catch { return string.Empty; }
    }

    private static string ResolvePhysicalPath(string path)
    {
        try
        {
            var pending = Path.GetFullPath(path);
            for (var linkCount = 0; linkCount <= 63; linkCount++)
            {
                var pathRoot = Path.GetPathRoot(pending);
                if (string.IsNullOrEmpty(pathRoot)) return string.Empty;
                var segments = Path.GetRelativePath(pathRoot, pending)
                    .Split([Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar], StringSplitOptions.RemoveEmptyEntries);
                var current = pathRoot;
                var followedLink = false;
                for (var index = 0; index < segments.Length; index++)
                {
                    if (segments[index] == ".") continue;
                    current = Path.Combine(current, segments[index]);
                    var directory = new DirectoryInfo(current);
                    if (directory.LinkTarget == null) continue;

                    var target = directory.ResolveLinkTarget(returnFinalTarget: false)?.FullName;
                    if (string.IsNullOrEmpty(target)) return string.Empty;
                    pending = Path.GetFullPath(segments[(index + 1)..].Aggregate(target, (currentPath, segment) => Path.Combine(currentPath, segment)));
                    followedLink = true;
                    break;
                }

                if (!followedLink) return CanonicalizePath(current);
            }
            return string.Empty;
        }
        catch { return string.Empty; }
    }

    private static string ResolveChildPhysicalPath(string logicalChild, string physicalParent)
    {
        try
        {
            var child = new DirectoryInfo(logicalChild);
            return child.LinkTarget != null
                ? ResolvePhysicalPath(logicalChild)
                : CanonicalizePath(Path.Combine(physicalParent, child.Name));
        }
        catch { return string.Empty; }
    }

    private static StringComparer PathComparer => FilesystemPaths.PathComparer;

    private static StringComparison PathComparison => FilesystemPaths.PathComparison;

    // Segment-aware containment check so "/library" does not match "/library-other".
    private static bool IsAtOrUnderPath(string candidate, string root)
        => candidate.Length > 0 && root.Length > 0
            && (candidate.Equals(root, PathComparison)
            || candidate.StartsWith(root.EndsWith('/') ? root : root + "/", PathComparison));

    private static bool SafeHasSubdirectories(string dir)
    {
        try { return Directory.Exists(dir) && Directory.EnumerateDirectories(dir).Any(); }
        catch { return false; }
    }

    [HttpPost("generate")]
    [RequiresPermission(Permissions.JobsRun)]
    [RequiresUnscopedEntityAccess("write")]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosWrite, ActionArgumentName = "opts", PropertyName = "VideoIds")]
    [RequiresEntityAccess(EntityKinds.Image, Permissions.ImagesWrite, ActionArgumentName = "opts", PropertyName = "ImageIds")]
    [RequiresEntityAccess(EntityKinds.Audio, Permissions.AudiosWrite, ActionArgumentName = "opts", PropertyName = "AudioIds")]
    [RequiresEntityAccess(EntityKinds.Text, Permissions.TextsWrite, ActionArgumentName = "opts", PropertyName = "TextIds")]
    public ActionResult<object> StartGenerate([FromBody] GenerateOptionsDto? opts)
    {
        var options = opts ?? new GenerateOptionsDto();
        if (GenerateJobService.RequiresPathsForExplicitNonVideoWork(options))
        {
            return BadRequest(new
            {
                error = "Non-video generate options require paths when videoIds are supplied. Provide paths for image, gallery, audio, or text work, or run those options without videoIds."
            });
        }

        return Ok(new { jobId = generateJobService.Start(options) });
    }

    /// <summary>
    /// How many of each generated item the scope of these options holds and roughly how many Generate would
    /// still make, so the options can show what a run costs before it starts. Only the paths and ids are read.
    /// </summary>
    [HttpPost("generate/estimate")]
    [RequiresPermission(Permissions.JobsRun)]
    [RequiresUnscopedEntityAccess("write")]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosWrite, ActionArgumentName = "opts", PropertyName = "VideoIds")]
    [RequiresEntityAccess(EntityKinds.Image, Permissions.ImagesWrite, ActionArgumentName = "opts", PropertyName = "ImageIds")]
    [RequiresEntityAccess(EntityKinds.Audio, Permissions.AudiosWrite, ActionArgumentName = "opts", PropertyName = "AudioIds")]
    [RequiresEntityAccess(EntityKinds.Text, Permissions.TextsWrite, ActionArgumentName = "opts", PropertyName = "TextIds")]
    public async Task<ActionResult<GenerateEstimateDto>> EstimateGenerate(
        [FromBody] GenerateOptionsDto? opts, [FromServices] GenerateEstimateService estimates, CancellationToken ct)
        => Ok(await estimates.EstimateAsync(opts ?? new GenerateOptionsDto(), ct));

    [HttpPost("clean")]
    [RequiresPermission(Permissions.LibraryClean)]
    [RequiresUnscopedEntityAccess("delete")]
    public ActionResult<object> StartClean([FromBody] CleanOptionsDto? opts)
    {
        // Delegate to the zip-aware CleanService. The previous inline implementation flat-listed
        // BaseFileEntity rows and removed any whose Path did not exist on disk — but zip-gallery
        // images have a synthetic Path (".../foo.zip#virtual/img.jpg") that never exists as a
        // standalone file, so it deleted every zip-internal image (the "757479 missing files
        // removed" reports) while leaving orphaned parent entities that scan then skipped.
        // CleanService resolves each file's containing archive via ZipFileId, so zip contents are
        // only removed when the archive itself is gone.
        var jobId = cleanService.StartClean(opts?.DryRun == true, opts?.Paths);
        return Ok(new { jobId });
    }

    [HttpPost("export")]
    [RequiresPermission(Permissions.SystemBackup)]
    [RequiresUnscopedEntityAccess("read")]
    public ActionResult<object> StartExport([FromBody] ExportOptionsDto? opts)
    {
        var jobId = jobService.Enqueue("export", "Exporting metadata", async (progress, ct) =>
        {
            using var scope = scopeFactory.CreateScope();
            var dbCtx = scope.ServiceProvider.GetRequiredService<CoveContext>();

            var exportPath = Path.Combine(config.GeneratedPath ?? Path.GetTempPath(), "export");
            Directory.CreateDirectory(exportPath);
            var timestamp = DateTime.UtcNow.ToString("yyyyMMdd_HHmmss");
            var exportFile = Path.Combine(exportPath, $"cove-export-{timestamp}.json");

            // Only completed exports become visible as JSON files.
            var temporaryFile = $"{exportFile}.{Guid.NewGuid():N}.tmp";
            try
            {
                await using (var stream = new FileStream(temporaryFile, FileMode.CreateNew, FileAccess.Write,
                    FileShare.None, 65536, FileOptions.Asynchronous | FileOptions.SequentialScan))
                {
                    using var writer = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
                    writer.WriteStartObject();

                    if (opts?.IncludeVideos != false)
                    {
                        progress.Report(0.1, "Exporting videos...");
                        await WriteExportSectionAsync(writer, "videos", dbCtx.Videos
                            .Include(s => s.VideoTags).ThenInclude(st => st.Tag)
                            .Include(s => s.VideoPerformers).ThenInclude(sp => sp.Performer)
                            .Include(s => s.Studio)
                            .Include(s => s.Files).ThenInclude(f => f.Fingerprints), ct);
                    }

                    if (opts?.IncludePerformers != false)
                    {
                        progress.Report(0.3, "Exporting performers...");
                        await WriteExportSectionAsync(writer, "performers", dbCtx.Performers, ct);
                    }

                    if (opts?.IncludeStudios != false)
                    {
                        progress.Report(0.5, "Exporting studios...");
                        await WriteExportSectionAsync(writer, "studios", dbCtx.Studios, ct);
                    }

                    if (opts?.IncludeTags != false)
                    {
                        progress.Report(0.6, "Exporting tags...");
                        await WriteExportSectionAsync(writer, "tags", dbCtx.Tags, ct);
                    }

                    if (opts?.IncludeGalleries != false)
                    {
                        progress.Report(0.7, "Exporting galleries...");
                        await WriteExportSectionAsync(writer, "galleries", dbCtx.Galleries, ct);
                    }

                    if (opts?.IncludeGroups != false)
                    {
                        progress.Report(0.8, "Exporting groups...");
                        await WriteExportSectionAsync(writer, "groups", dbCtx.Groups, ct);
                    }

                    progress.Report(0.9, "Finalizing export file...");
                    writer.WriteEndObject();
                    await writer.FlushAsync(ct);
                }

                ct.ThrowIfCancellationRequested();
                System.IO.File.Move(temporaryFile, exportFile, overwrite: true);
            }
            finally
            {
                System.IO.File.Delete(temporaryFile);
            }

            logger.LogInformation("Export completed: {Path}", exportFile);
        }, exclusive: false);

        return Ok(new { jobId });
    }

    private static async Task WriteExportSectionAsync<TEntity>(
        Utf8JsonWriter writer, string name, IQueryable<TEntity> query, CancellationToken ct)
        where TEntity : BaseEntity
    {
        const int batchSize = 256;
        writer.WriteStartArray(name);
        int? lastId = null;
        while (true)
        {
            // Split queries can buffer their results. Bound every included graph with
            // keyset paging; streaming an unbounded EF query alone is insufficient.
            var page = query.AsNoTracking().AsSplitQuery();
            if (lastId is int cursor)
                page = page.Where(entity => entity.Id > cursor);
            var entities = await page.OrderBy(entity => entity.Id).Take(batchSize).ToListAsync(ct);
            foreach (var entity in entities)
            {
                ct.ThrowIfCancellationRequested();
                JsonSerializer.Serialize(writer, entity, MetadataExportJsonOptions);
                await writer.FlushAsync(ct);
            }

            if (entities.Count < batchSize)
                break;
            lastId = entities[^1].Id;
        }
        writer.WriteEndArray();
        await writer.FlushAsync(ct);
    }

    [HttpPost("import")]
    [RequiresPermission(Permissions.SystemRestore)]
    [RequiresUnscopedEntityAccess("read")]
    [RequiresUnscopedEntityAccess("write")]
    public ActionResult<object> StartImport([FromBody] ImportOptionsDto? opts)
    {
        var filePath = opts?.FilePath;
        if (string.IsNullOrEmpty(filePath) || !System.IO.File.Exists(filePath))
            return BadRequest(new { error = "Import file path is required and must exist" });

        var overwrite = opts?.DuplicateHandling ?? false;

        var jobId = jobService.Enqueue("import", "Importing metadata", async (progress, ct) =>
        {
            progress.Report(0.05, "Reading import file...");
            await using var input = System.IO.File.OpenRead(filePath);
            await MetadataImportRunner.RunAsync(scopeFactory, input, async (dbCtx, staged, ct) =>
            {

                // Import tags first (no dependencies)
                await foreach (var importTags in staged.ReadBatchesAsync<Tag>("tags", ct))
                {
                    progress.Report(0.1, "Importing tags...");
                    var normalizedNames = importTags
                        .Select(tag => TagNameRules.NormalizeCanonicalName(tag.Name))
                        .ToArray();
                    var tagLookup = await ResolveImportTagsAsync(dbCtx, staged, normalizedNames, ct);
                    foreach (var tag in importTags)
                    {
                        ct.ThrowIfCancellationRequested();
                        var normalizedName = TagNameRules.NormalizeCanonicalName(tag.Name);
                        tagLookup.TryGetValue(normalizedName, out var existing);
                        if (existing != null)
                        {
                            if (overwrite) existing.Description = tag.Description;
                        }
                        else
                        {
                            var created = new Tag { Name = normalizedName, Description = tag.Description };
                            dbCtx.Tags.Add(created);
                            tagLookup[normalizedName] = created;
                        }
                    }
                    await dbCtx.SaveChangesAsync(ct);
                    await staged.AddTagsAsync(dbCtx.ChangeTracker.Entries<Tag>().Select(entry => entry.Entity), ct);
                    dbCtx.ChangeTracker.Clear();
                }

                // Import studios (may reference parent studios)
                await foreach (var importStudios in staged.ReadBatchesAsync<Studio>("studios", ct))
                {
                    progress.Report(0.3, "Importing studios...");
                    await ImportStudiosAsync(dbCtx, importStudios, overwrite, ct, staged);
                    dbCtx.ChangeTracker.Clear();
                }

                // Import performers
                await foreach (var importPerformers in staged.ReadBatchesAsync<Performer>("performers", ct))
                {
                    progress.Report(0.5, "Importing performers...");
                    await ImportPerformersAsync(dbCtx, importPerformers, overwrite, ct, staged);
                    dbCtx.ChangeTracker.Clear();
                }

                // Import groups
                await foreach (var importGroups in staged.ReadBatchesAsync<Group>("groups", ct))
                {
                    progress.Report(0.7, "Importing groups...");
                    var groupIds = await staged.FindTargetIdsAsync("groups", importGroups.Select(group => group.Name), ct);
                    foreach (var group in importGroups)
                    {
                        ct.ThrowIfCancellationRequested();
                        var existingIds = groupIds.GetValueOrDefault(group.Name) ?? [];
                        var existing = existingIds.Count == 0 ? null : await dbCtx.Groups.FindAsync([existingIds[0]], ct);
                        if (existing != null)
                        {
                            if (overwrite) { existing.Director = group.Director; existing.Synopsis = group.Synopsis; }
                        }
                        else
                        {
                            dbCtx.Groups.Add(new Group { Name = group.Name, Director = group.Director, Synopsis = group.Synopsis, Duration = group.Duration });
                        }
                    }
                    await dbCtx.SaveChangesAsync(ct);
                    dbCtx.ChangeTracker.Clear();
                }

            }, ct);

            progress.Report(1.0, "Import completed");
            logger.LogInformation("Metadata import completed from: {Path}", filePath);
        }, exclusive: false);

        return Ok(new { jobId });
    }

    private static async Task<Dictionary<string, Tag>> ResolveImportTagsAsync(
        CoveContext db, MetadataImportStage staged, IReadOnlyCollection<string> names, CancellationToken ct)
    {
        var requested = names.Select(TagNameRules.NormalizeAlias).OfType<string>()
            .Distinct(TagNameRules.NamespaceComparer).ToArray();
        var keys = requested.Select(TagNameRules.NamespaceKey).ToArray();
        var canonical = await staged.FindTargetIdsAsync("tags", keys, ct);
        var aliases = await staged.FindTargetIdsAsync("tag-aliases", keys.Where(key => !canonical.ContainsKey(key)), ct);
        var matches = new Dictionary<string, int>(TagNameRules.NamespaceComparer);
        foreach (var name in requested)
        {
            var key = TagNameRules.NamespaceKey(name);
            var ids = canonical.GetValueOrDefault(key) ?? aliases.GetValueOrDefault(key) ?? [];
            if (ids.Count > 0)
                matches[name] = ids[0];
        }
        var matchedIds = matches.Values.Distinct().ToArray();
        var tags = await db.Tags.Where(tag => matchedIds.Contains(tag.Id)).ToDictionaryAsync(tag => tag.Id, ct);
        return matches.ToDictionary(pair => pair.Key, pair => tags[pair.Value], TagNameRules.NamespaceComparer);
    }

    private static async Task<List<TEntity>> ReadImportIdentityCandidatesAsync<TEntity>(
        DbSet<TEntity> entities, IReadOnlySet<string> requestedKeys,
        Func<TEntity, string> identitySelector, CancellationToken ct, MetadataImportStage? staged) where TEntity : BaseEntity
    {
        if (staged != null)
        {
            var ids = new List<int>();
            var section = typeof(TEntity) == typeof(Studio) ? "studios" : "performers";
            var targetIds = await staged.FindTargetIdsAsync(section, requestedKeys, ct);
            foreach (var key in requestedKeys)
            {
                var found = targetIds.GetValueOrDefault(key) ?? [];
                if (found.Count > 1)
                    throw new EntityNameConflictException(typeof(TEntity) == typeof(Studio)
                        ? NameConflictEntityTypes.Studio : NameConflictEntityTypes.Performer);
                ids.AddRange(found);
            }
            return await entities.Where(entity => ids.Contains(entity.Id)).ToListAsync(ct);
        }
        var matches = new List<TEntity>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        int? afterId = null;
        while (true)
        {
            var page = await entities.AsNoTracking().Where(entity => afterId == null || entity.Id > afterId)
                .OrderBy(entity => entity.Id).Take(MetadataImportStage.BatchSize).ToListAsync(ct);
            if (page.Count == 0)
                break;
            afterId = page[^1].Id;
            foreach (var entity in page)
            {
                var key = identitySelector(entity);
                if (!requestedKeys.Contains(key))
                    continue;
                if (!seen.Add(key))
                    throw new EntityNameConflictException(typeof(TEntity) == typeof(Studio)
                        ? NameConflictEntityTypes.Studio : NameConflictEntityTypes.Performer);
                // Reuse any already tracked instance for callers outside the job.
                matches.Add(entities.Local.FirstOrDefault(local => local.Id == entity.Id) ?? entities.Attach(entity).Entity);
            }
        }
        return matches;
    }

    internal static Dictionary<string, TEntity> BuildUniqueImportIdentityLookup<TEntity>(
        IEnumerable<TEntity> candidates,
        Func<TEntity, string> identitySelector,
        IReadOnlySet<string> requestedKeys,
        string entityType)
        where TEntity : class
    {
        var result = new Dictionary<string, TEntity>(StringComparer.Ordinal);
        foreach (var candidate in candidates)
        {
            var key = identitySelector(candidate);
            if (!requestedKeys.Contains(key))
                continue;
            if (!result.TryAdd(key, candidate))
                throw new EntityNameConflictException(entityType);
        }

        return result;
    }

    internal static async Task ImportStudiosAsync(
        CoveContext db,
        IReadOnlyCollection<Studio> imported,
        bool overwrite,
        CancellationToken ct,
        MetadataImportStage? staged = null)
    {
        var groups = imported
            .GroupBy(studio => EntityNameRules.StudioIdentityKey(studio.Name), StringComparer.Ordinal)
            .ToArray();
        var requestedKeys = groups.Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var existingByIdentity = BuildUniqueImportIdentityLookup(
            await ReadImportIdentityCandidatesAsync(db.Studios, requestedKeys,
                studio => EntityNameRules.StudioIdentityKey(studio.Name), ct, staged),
            studio => EntityNameRules.StudioIdentityKey(studio.Name),
            requestedKeys,
            NameConflictEntityTypes.Studio);

        foreach (var group in groups)
        {
            ct.ThrowIfCancellationRequested();
            var source = group.Last();
            if (existingByIdentity.TryGetValue(group.Key, out var existing))
            {
                if (overwrite)
                    ApplyImportedStudioMetadata(existing, source);
                continue;
            }

            var created = new Studio
            {
                Name = EntityNameRules.NormalizeCanonicalName(group.First().Name),
            };
            ApplyImportedStudioMetadata(created, source);
            db.Studios.Add(created);
            existingByIdentity[group.Key] = created;
        }
        await db.SaveChangesAsync(ct);
    }

    internal static async Task ImportPerformersAsync(
        CoveContext db,
        IReadOnlyCollection<Performer> imported,
        bool overwrite,
        CancellationToken ct,
        MetadataImportStage? staged = null)
    {
        var groups = imported
            .GroupBy(
                performer => EntityNameRules.PerformerIdentityKey(performer.Name, performer.Disambiguation),
                StringComparer.Ordinal)
            .ToArray();
        var requestedKeys = groups.Select(group => group.Key).ToHashSet(StringComparer.Ordinal);
        var existingByIdentity = BuildUniqueImportIdentityLookup(
            await ReadImportIdentityCandidatesAsync(db.Performers, requestedKeys,
                performer => EntityNameRules.PerformerIdentityKey(performer.Name, performer.Disambiguation), ct, staged),
            performer => EntityNameRules.PerformerIdentityKey(performer.Name, performer.Disambiguation),
            requestedKeys,
            NameConflictEntityTypes.Performer);

        foreach (var group in groups)
        {
            ct.ThrowIfCancellationRequested();
            var source = group.Last();
            if (existingByIdentity.TryGetValue(group.Key, out var existing))
            {
                if (overwrite)
                    ApplyImportedPerformerMetadata(existing, source);
                continue;
            }

            var first = group.First();
            var created = new Performer
            {
                Name = EntityNameRules.NormalizeCanonicalName(first.Name),
                Disambiguation = EntityNameRules.NormalizeDisambiguation(first.Disambiguation),
            };
            ApplyImportedPerformerMetadata(created, source);
            db.Performers.Add(created);
            existingByIdentity[group.Key] = created;
        }
        await db.SaveChangesAsync(ct);
    }

    internal static void ApplyImportedStudioMetadata(Studio target, Studio source)
    {
        target.Details = source.Details;
        target.Organized = source.Organized;
    }

    internal static void ApplyImportedPerformerMetadata(Performer target, Performer source)
    {
        target.Gender = source.Gender;
        target.Birthdate = source.Birthdate;
        target.BirthdatePrecision = source.BirthdatePrecision;
        target.DeathDate = source.DeathDate;
        target.DeathDatePrecision = source.DeathDatePrecision;
        target.Ethnicity = source.Ethnicity;
        target.Country = source.Country;
        target.EyeColor = source.EyeColor;
        target.HairColor = source.HairColor;
        target.HeightCm = source.HeightCm;
        target.Weight = source.Weight;
        target.Measurements = source.Measurements;
        target.FakeTits = source.FakeTits;
        target.PenisLength = source.PenisLength;
        target.Circumcised = source.Circumcised;
        target.CareerStart = source.CareerStart;
        target.CareerStartPrecision = source.CareerStartPrecision;
        target.CareerEnd = source.CareerEnd;
        target.CareerEndPrecision = source.CareerEndPrecision;
        target.Tattoos = source.Tattoos;
        target.Piercings = source.Piercings;
        target.Details = source.Details;
    }

    [HttpPost("clean-generated")]
    [RequiresPermission(Permissions.SystemSettingsWrite)]
    [RequiresUnscopedEntityAccess("read")]
    [RequiresUnscopedEntityAccess("delete")]
    public ActionResult<object> CleanGenerated()
    {
        var jobId = jobService.Enqueue("clean-generated", "Cleaning generated files", async (progress, ct) =>
        {
            var generatedPath = config.GeneratedPath;
            if (string.IsNullOrEmpty(generatedPath) || !Directory.Exists(generatedPath))
            {
                logger.LogWarning("Generated path not configured or does not exist");
                return;
            }

            using var scope = scopeFactory.CreateScope();
            var dbCtx = scope.ServiceProvider.GetRequiredService<CoveContext>();

            // Only delete generated artifacts whose owning entity no longer exists. A blind directory
            // wipe permanently destroys in-use video covers/previews/sprites/VTT — those are NOT
            // regenerated on demand (unlike image thumbnails), so wiping them left users with missing
            // video thumbnails for videos that still exist. Load the live entity ids and keep any file
            // that still belongs to one.
            var liveVideoIds = new HashSet<int>(await dbCtx.Videos.Select(v => v.Id).ToListAsync(ct));
            var liveImageIds = new HashSet<int>(await dbCtx.Images.Select(i => i.Id).ToListAsync(ct));

            var dirs = new[] { "screenshots", "thumbnails", "previews", "sprites", "transcodes", "vtt", RetiredSegmentPreviewDir };
            var totalCleared = 0L;
            var deleted = 0;
            var kept = 0;

            for (var i = 0; i < dirs.Length; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress.Report((double)(i + 1) / dirs.Length, $"Cleaning {dirs[i]}...");

                var dir = Path.Combine(generatedPath, dirs[i]);
                if (!Directory.Exists(dir)) continue;

                foreach (var file in Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories))
                {
                    ct.ThrowIfCancellationRequested();

                    // Generated filenames are prefixed with the owning entity's integer id, delimited by
                    // '.', '_' or '-' (e.g. "<videoId>.jpg", "<videoId>_sprite.jpg", "<imageId>_m320_3").
                    // Files with no leading integer id (e.g. blob-keyed thumbnails under entity-blobs/)
                    // are kept — deleting them is harmless (they regenerate on demand) but they can't be
                    // matched to a live entity here, so err toward keeping. Only delete when the parsed id
                    // is absent from every live entity set.
                    // Retired asset kinds are deleted whether or not their entity still exists.
                    var id = ParseLeadingEntityId(Path.GetFileName(file));
                    var retired = dirs[i] == RetiredSegmentPreviewDir
                        || (dirs[i] == "screenshots" && ThumbnailService.IsWholeSecondFrameFileName(Path.GetFileName(file)));
                    if (retired || (id is int entityId && !liveVideoIds.Contains(entityId) && !liveImageIds.Contains(entityId)))
                    {
                        try
                        {
                            var fi = new FileInfo(file);
                            var len = fi.Length;
                            fi.Delete();
                            totalCleared += len;
                            deleted++;
                        }
                        catch (Exception ex)
                        {
                            logger.LogWarning(ex, "Failed to delete orphaned generated file {File}", file);
                        }
                    }
                    else
                    {
                        kept++;
                    }
                }

                if (dirs[i] == RetiredSegmentPreviewDir)
                {
                    try
                    {
                        // Only the emptied bucket folders remain; a file that failed to delete above keeps it.
                        if (!Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories).Any())
                            Directory.Delete(dir, recursive: true);
                    }
                    catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                    {
                        logger.LogWarning(ex, "Failed to remove retired generated directory {Directory}", dir);
                    }
                }
            }

            logger.LogInformation("Cleaned generated files. Deleted {Deleted} orphaned or retired files ({Size} bytes); kept {Kept} in-use files", deleted, totalCleared, kept);
        }, exclusive: false);

        return Ok(new { jobId });
    }

    // Animated segment previews are no longer generated or served, so Clean removes every one of them,
    // not only those whose video is gone. Frames keyed to the whole second are retired the same way
    // (ThumbnailService.IsWholeSecondFrameFileName): each could hold any moment of its second.
    private const string RetiredSegmentPreviewDir = "segment-previews";

    // Parses the leading integer entity id from a generated filename, requiring the digits to be
    // followed by a '.', '_' or '-' delimiter (or end of name) so partial/hex-prefixed names like
    // "12ab.jpg" or a hex blob id are not misread as an entity id.
    private static int? ParseLeadingEntityId(string fileName)
    {
        var end = 0;
        while (end < fileName.Length && char.IsAsciiDigit(fileName[end]))
            end++;
        if (end == 0)
            return null;
        if (end < fileName.Length && fileName[end] is not ('.' or '_' or '-'))
            return null;
        return int.TryParse(fileName.AsSpan(0, end), out var id) ? id : null;
    }

    // Research: for each video, gather candidates from the selected metadata servers, score every one
    // (MatchScorer), and apply the best when its confidence reaches the threshold. What was found and
    // what was not applied is stored per video, so nothing the run saw is lost. The route, job type and
    // permission keep the feature's earlier name, "identify": saved permissions, extensions and API
    // clients refer to them.
    [HttpPost("identify")]
    [RequiresPermission(Permissions.LibraryIdentify)]
    [RequiresUnscopedEntityAccess("write", ActionArgumentName = "opts", PropertyName = "VideoIds")]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosWrite, ActionArgumentName = "opts", PropertyName = "VideoIds")]
    public ActionResult<object> StartIdentify([FromBody] IdentifyOptionsDto? opts)
    {
        // One id for every video of this run, so the run's stored results can be listed together.
        var runId = Guid.NewGuid().ToString("N");
        var jobId = jobService.Enqueue("identify", "Researching videos", async (progress, ct) =>
        {
            using var scope = scopeFactory.CreateScope();
            var dbCtx = scope.ServiceProvider.GetRequiredService<CoveContext>();
            var metadataServerSvc = scope.ServiceProvider.GetService<MetadataServerService>();
            var scraperSvc = scope.ServiceProvider.GetService<ScraperService>();
            var scrapeAttemptSvc = scope.ServiceProvider.GetService<ScrapeAttemptService>();
            var evidence = new MatchEvidenceService(dbCtx);

            var videoIds = opts?.VideoIds?.Count > 0
                ? await dbCtx.Videos
                    .Where(video => opts.VideoIds.Contains(video.Id))
                    .Select(video => video.Id)
                    .ToListAsync(ct)
                : await dbCtx.Videos
                    .Select(video => video.Id)
                    .ToListAsync(ct);

            var identifyDefaults = config.Scraping.IdentifyDefaults;
            var threshold = Math.Clamp(opts?.MinConfidence ?? identifyDefaults.AutoApplyMinConfidence, 0, 100) / 100d;
            var dryRun = opts?.DryRun ?? false;
            var multipleServers = IdentifyMultipleServerModes.Normalize(identifyDefaults.MultipleServers);

            // Metadata servers in precedence order: as selected for this run, otherwise as configured.
            var endpoints = ResolveIdentifyMetadataServerEndpoints(opts?.Sources, config.Scraping.MetadataServers)
                ?? config.Scraping.MetadataServers
                    .Select(server => server.Endpoint)
                    .Where(endpoint => !string.IsNullOrWhiteSpace(endpoint))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            var sourceOrder = endpoints
                .Select((endpoint, index) => new { endpoint, index })
                .ToDictionary(item => item.endpoint, item => item.index, StringComparer.OrdinalIgnoreCase);
            int PrecedenceOf(MetadataServerVideoMatchDto match)
                => sourceOrder.TryGetValue(match.Endpoint, out var index) ? index : int.MaxValue;

            // Which URL-capable video scrapers are enabled as sources (null = all eligible; empty = the
            // caller selected only metadata servers, so the scraper stage is skipped).
            var enabledScraperIds = ResolveIdentifyScraperIds(opts?.Sources, scraperSvc);

            var importConfig = new MetadataServerVideoImportRequestDto
            {
                SetCoverImage = opts?.SetCoverImage ?? true,
                SetTags = opts?.SetTags ?? true,
                SetPerformers = opts?.SetPerformers ?? true,
                SetStudio = opts?.SetStudio ?? true,
                OnlyExistingTags = !(opts?.CreateTags ?? identifyDefaults.CreateTags),
                OnlyExistingPerformers = !(opts?.CreatePerformers ?? identifyDefaults.CreatePerformers),
                OnlyExistingStudio = !(opts?.CreateStudios ?? identifyDefaults.CreateStudios),
                MarkOrganized = opts?.MarkOrganized ?? false,
                FieldStrategies = opts?.FieldStrategies,
                PerformerGenders = opts?.PerformerGenders,
                SkipSingleNamePerformers = opts?.SkipSingleNamePerformers ?? true,
            };

            var total = videoIds.Count;
            var counts = new ResearchCounts { Total = total, Threshold = threshold, DryRun = dryRun };
            // Distinct error messages per source, so a run whose queries failed does not read like one
            // that simply found no matches.
            var sourceErrors = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var sourceNames = config.Scraping.MetadataServers
                .GroupBy(server => server.Endpoint, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().Name, StringComparer.OrdinalIgnoreCase);
            void NoteSourceError(string source, string message)
            {
                if (!sourceErrors.TryGetValue(source, out var messages))
                    sourceErrors[source] = messages = [];
                if (!messages.Contains(message, StringComparer.Ordinal))
                    messages.Add(message);
            }

            Task<Video> LoadVideoAsync(int videoId) => dbCtx.Videos
                .Include(entity => entity.Files).ThenInclude(file => file.Fingerprints)
                .Include(entity => entity.VideoTags)
                .Include(entity => entity.VideoPerformers)
                .Include(entity => entity.RemoteIds)
                .Include(entity => entity.Urls)
                .AsSplitQuery()
                .SingleAsync(entity => entity.Id == videoId, ct);

            progress.DeclareUnitCount(total);
            for (var i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress.Report((double)(i + 1) / total, $"Researching video {i + 1}/{total}");
                using var unit = progress.StartUnit(videoIds[i].ToString(System.Globalization.CultureInfo.InvariantCulture));
                var videoFailures = new List<string>();
                void RecordFailure(string source, string message)
                {
                    videoFailures.Add($"{source}: {message}");
                    NoteSourceError(source, message);
                }

                dbCtx.ChangeTracker.Clear();
                metadataServerSvc?.ResetTrackedIdentityState();
                var video = await LoadVideoAsync(videoIds[i]);
                var hasFingerprints = video.Files.Any(file => file.Fingerprints.Count > 0);
                IReadOnlyList<ScoredMatch> scored = [];
                var outcome = VideoMatchOutcomes.NoCandidates;
                string? appliedSource = null;
                string? appliedRemoteId = null;
                string? mergeSource = null;

                if (metadataServerSvc != null && endpoints.Count > 0)
                {
                    // One failing source does not keep the remaining ones from being asked.
                    var gathered = await metadataServerSvc.GatherResearchCandidatesAsync(video, endpoints, null, ct);
                    var candidates = gathered.Candidates;
                    foreach (var error in gathered.SourceErrors)
                        RecordFailure(error.Source, error.Message);

                    try
                    {
                        scored = await evidence.ScoreAsync(video, candidates, ct);
                        foreach (var candidate in scored)
                        {
                            logger.LogTrace(
                                "Research video {VideoId}: candidate {CandidateId} '{CandidateTitle}' from {ServerName} scored {Confidence:P1} ({Signals})",
                                video.Id,
                                candidate.Match.Id,
                                candidate.Match.Title,
                                candidate.Match.MetadataServerName,
                                candidate.Confidence,
                                string.Join(", ", candidate.Signals.Select(signal => $"{signal.Key} {signal.Weight:+0.##;-0.##;0}")));
                        }

                        var best = ResearchPlanner.Group(scored, PrecedenceOf, threshold).FirstOrDefault(group => !group.Primary.Rejected);
                        if (scored.Any(candidate => candidate.LinkQuestioned))
                        {
                            // The video is linked to one scene and the evidence says another. A run
                            // neither refreshes the video from a link it doubts nor swaps the link
                            // on its own: what the old record put on the video would stay behind.
                            outcome = VideoMatchOutcomes.LinkQuestioned;
                        }
                        else if (best != null && best.Primary.Confidence >= threshold)
                        {
                            // The same scene can clear the bar on several servers. Each such record is
                            // used; precedence decides which one the fields come from.
                            var primary = best.Primary.Match;
                            var others = best.Others
                                .Where(other => other.Confidence >= threshold)
                                .Select(other => new MatchServerRecordDto
                                {
                                    Endpoint = other.Match.Endpoint,
                                    ServerName = other.Match.MetadataServerName,
                                    RemoteId = other.Match.Id,
                                    Confidence = other.Confidence,
                                })
                                .ToList();
                            appliedSource = primary.Endpoint;
                            appliedRemoteId = primary.Id;

                            if (dryRun)
                            {
                                outcome = VideoMatchOutcomes.WouldApply;
                            }
                            else
                            {
                                mergeSource = primary.MetadataServerName;
                                var imported = await metadataServerSvc.MergeVideoWithWarningsAsync(video, primary.Endpoint, primary.Id, importConfig, ct);
                                if (!imported.Imported)
                                {
                                    RecordFailure(primary.MetadataServerName, "The scene could not be fetched again to apply it.");
                                    outcome = VideoMatchOutcomes.Failed;
                                }
                                else
                                {
                                    // Saved before the next server's record is merged in: a studio the
                                    // first record created has no id until then, and the merge would
                                    // take the video for one without a studio.
                                    await dbCtx.SaveChangesAsync(ct);
                                    var warnings = imported.Warnings.ToList();
                                    var added = await ResearchPlanner.ApplySecondariesAsync(
                                        dbCtx, metadataServerSvc, video, primary, others, importConfig, multipleServers, logger, ct);
                                    warnings.AddRange(added.Warnings);
                                    // The first server's record is applied and saved; only the
                                    // addition from the failing one is lost.
                                    if (added.Failure is { } failure)
                                        NoteSourceError(failure.Source, failure.Message);

                                    if (warnings.Count > 0)
                                    {
                                        counts.Warnings++;
                                        logger.LogWarning("Research partially updated video {VideoId}: {Warnings}", video.Id, string.Join(" ", warnings));
                                    }
                                    eventBus.Publish(new EntityEvent(EventType.VideoUpdated, "Video", video.Id));
                                    outcome = VideoMatchOutcomes.Applied;
                                }
                            }
                        }
                        else if (best != null)
                        {
                            // Candidates exist but none is sure enough: left for a person, with the
                            // candidates stored, and not handed to the scrapers.
                            outcome = VideoMatchOutcomes.BelowThreshold;
                        }
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        logger.LogWarning(ex, "Research failed for video {VideoId}", video.Id);
                        RecordFailure(mergeSource ?? "Metadata servers", ex.Message);
                        outcome = VideoMatchOutcomes.Failed;
                        dbCtx.ChangeTracker.Clear();
                        metadataServerSvc.ResetTrackedIdentityState();
                        video = await LoadVideoAsync(video.Id);
                    }
                }

                // Scrapers work from a URL already on the video. A scrape always saves an attempt, so a
                // dry run leaves them out.
                if (outcome == VideoMatchOutcomes.NoCandidates && !dryRun && scraperSvc != null && scrapeAttemptSvc != null
                    && (enabledScraperIds == null || enabledScraperIds.Count > 0))
                {
                    try
                    {
                        var scraperId = await TryScraperResearchVideoAsync(video, enabledScraperIds, opts, identifyDefaults, scraperSvc, scrapeAttemptSvc, ct);
                        if (scraperId != null)
                        {
                            outcome = VideoMatchOutcomes.Applied;
                            appliedSource = $"scraper:{scraperId}";
                        }
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested)
                    {
                        logger.LogWarning(ex, "Scraper research failed for video {VideoId}", video.Id);
                        RecordFailure("Scrapers", ex.Message);
                        dbCtx.ChangeTracker.Clear();
                        metadataServerSvc?.ResetTrackedIdentityState();
                    }
                }

                // A video only counts as having no candidates when every query it needed actually ran.
                if (outcome == VideoMatchOutcomes.NoCandidates && videoFailures.Count > 0)
                    outcome = VideoMatchOutcomes.Failed;

                dbCtx.ChangeTracker.Clear();
                await evidence.SaveResultAsync(
                    video.Id, runId, outcome, threshold, scored, appliedSource, appliedRemoteId,
                    videoFailures.Count > 0 ? string.Join("; ", videoFailures) : null, ct);

                switch (outcome)
                {
                    case VideoMatchOutcomes.Applied:
                        counts.Applied++;
                        unit.Complete(JobUnitOutcome.Succeeded);
                        break;
                    case VideoMatchOutcomes.WouldApply:
                        counts.WouldApply++;
                        unit.Complete(JobUnitOutcome.Succeeded);
                        break;
                    case VideoMatchOutcomes.BelowThreshold:
                        counts.BelowThreshold++;
                        unit.Complete(JobUnitOutcome.Skipped);
                        break;
                    case VideoMatchOutcomes.LinkQuestioned:
                        counts.LinkQuestioned++;
                        unit.Complete(JobUnitOutcome.Skipped);
                        break;
                    case VideoMatchOutcomes.Failed:
                        counts.Failed++;
                        unit.Complete(JobUnitOutcome.Failed, $"Video {video.Id}: {string.Join("; ", videoFailures)}");
                        break;
                    default:
                        counts.NoCandidates++;
                        unit.Complete(JobUnitOutcome.Skipped);
                        break;
                }
            }

            var summary = BuildResearchSummary(counts, sourceErrors);
            progress.SetSummary(summary);
            if (counts.Failed > 0 || sourceErrors.Count > 0)
                logger.LogWarning("Research run {RunId} completed: {Summary}", runId, summary);
            else
                logger.LogInformation("Research run {RunId} completed: {Summary}", runId, summary);
        }, exclusive: false);

        return Ok(new { jobId, runId });
    }

    internal sealed class ResearchCounts
    {
        public int Total { get; init; }
        /// <summary>0 to 1.</summary>
        public double Threshold { get; init; }
        public bool DryRun { get; init; }
        public int Applied { get; set; }
        public int WouldApply { get; set; }
        public int BelowThreshold { get; set; }
        public int LinkQuestioned { get; set; }
        public int NoCandidates { get; set; }
        public int Failed { get; set; }
        public int Warnings { get; set; }
    }

    // The finished Research job's summary. Every video lands in exactly one count. Failed videos are
    // those a source error left without candidates; source errors are listed even when another source
    // still answered for the video.
    internal static string BuildResearchSummary(ResearchCounts counts, IReadOnlyDictionary<string, List<string>> sourceErrors)
    {
        const int maxMessagesPerSource = 3;
        const int maxMessageLength = 300;

        var summary = new StringBuilder($"Researched {counts.Total} {(counts.Total == 1 ? "video" : "videos")}: ");
        summary.Append(counts.DryRun ? $"{counts.WouldApply} would be applied" : $"{counts.Applied} applied");
        summary.Append($", {counts.BelowThreshold} below {Math.Round(counts.Threshold * 100):0}% confidence");
        if (counts.LinkQuestioned > 0)
            summary.Append($", {counts.LinkQuestioned} linked to a scene the evidence does not support (left as they are; filter videos by Research result to review them)");
        summary.Append($", {counts.NoCandidates} with no candidates");
        if (counts.Failed > 0)
            summary.Append($", {counts.Failed} failed");
        summary.Append('.');
        if (counts.DryRun)
            summary.Append(" Dry run: no video was changed.");
        if (counts.Warnings > 0)
            summary.Append($" {counts.Warnings} saved with skipped conflicting tag names or aliases; see server logs for details.");

        if (sourceErrors.Count > 0)
        {
            summary.Append(" Source errors: ");
            summary.AppendJoin("; ", sourceErrors.Select(pair =>
            {
                var messages = pair.Value
                    .Take(maxMessagesPerSource)
                    .Select(message => message.Length > maxMessageLength ? message[..maxMessageLength] + "…" : message);
                var more = pair.Value.Count > maxMessagesPerSource ? $" (+{pair.Value.Count - maxMessagesPerSource} more)" : string.Empty;
                return $"{pair.Key}: {string.Join(" | ", messages)}{more}";
            }));
        }

        return summary.ToString();
    }

    private static List<string>? ResolveIdentifyMetadataServerEndpoints(List<string>? sources, IReadOnlyList<MetadataServerInstance> metadataServers)
    {
        if (sources == null || sources.Count == 0)
            return null;

        var endpoints = new List<string>();
        foreach (var source in sources.Select(source => source.Trim()).Where(source => source.Length > 0))
        {
            var server = metadataServers.FirstOrDefault(candidate =>
                string.Equals(candidate.Endpoint, source, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(candidate.Name, source, StringComparison.OrdinalIgnoreCase));

            if (server == null)
                continue;

            if (!endpoints.Contains(server.Endpoint, StringComparer.OrdinalIgnoreCase))
                endpoints.Add(server.Endpoint);
        }

        return endpoints;
    }

    // Resolves which URL-capable video scrapers are enabled as identify sources. Returns null when no
    // explicit sources were given (all scrapers eligible), or the set of scraper ids named in the
    // sources list (empty when the caller selected only metadata servers, so the scraper stage skips).
    private static HashSet<string>? ResolveIdentifyScraperIds(List<string>? sources, ScraperService? scraperSvc)
    {
        if (scraperSvc == null)
            return [];

        var videoScrapers = scraperSvc.GetScrapers()
            .Where(scraper => string.Equals(scraper.EntityType, EntityKinds.Video, StringComparison.OrdinalIgnoreCase)
                && scraper.SupportedScrapes.Any(kind => string.Equals(kind, "URL", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (sources == null || sources.Count == 0)
            return null;

        var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources.Select(source => source.Trim()).Where(source => source.Length > 0))
        {
            var match = videoScrapers.FirstOrDefault(scraper =>
                string.Equals(scraper.Id, source, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(scraper.Name, source, StringComparison.OrdinalIgnoreCase));
            if (match != null)
                enabled.Add(match.Id);
        }

        return enabled;
    }

    // Applies what a scraper returns for a URL already on the video, and returns the scraper's id, or
    // null when nothing was applied. A scrape carries no duration and no fingerprint, so the URL is the
    // only thing tying it to the file; the checks here are what keeps that from being a guess.
    private async Task<string?> TryScraperResearchVideoAsync(
        Video video,
        HashSet<string>? enabledScraperIds,
        IdentifyOptionsDto? opts,
        IdentifyDefaultsConfig identifyDefaults,
        ScraperService scraperSvc,
        ScrapeAttemptService scrapeAttemptSvc,
        CancellationToken ct)
    {
        // A URL on a video that is linked to a metadata server may have come from that server's record,
        // so it does not say where this file came from.
        if (video.RemoteIds.Count > 0)
            return null;

        var urls = video.Urls
            .OrderBy(item => item.Id)
            .Select(item => item.Url)
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .ToList();

        foreach (var url in urls)
        {
            foreach (var candidate in scraperSvc.FindScrapersForUrl(url, EntityKinds.Video))
            {
                if (enabledScraperIds != null && !enabledScraperIds.Contains(candidate.Id))
                    continue;
                // A scraper that takes any URL was not written for this site.
                if (scraperSvc.IsCatchAllForUrl(url, candidate))
                    continue;

                var attempt = await scrapeAttemptSvc.CreateAttemptAsync(
                    new CreateScrapeAttemptDto(candidate.Id, EntityKinds.Video, video.Id, "url", url, null, null),
                    ct);

                if (attempt.Status != ScrapeAttemptStatuses.Success)
                    continue;
                // A result holding nothing but the URL it was given describes nothing.
                if (!ScrapeDescribesVideo(attempt.ResultJson))
                {
                    logger.LogTrace("Research video {VideoId}: scraper {ScraperId} returned no descriptive field for {Url}", video.Id, candidate.Id, url);
                    continue;
                }

                var applied = await scrapeAttemptSvc.ApplyAttemptAsync(attempt.Id, BuildScraperIdentifyApplyDto(video, opts, identifyDefaults), ct);
                if (applied == null)
                    continue;

                logger.LogTrace("Research video {VideoId}: applied scraper {ScraperId} from URL {Url}", video.Id, candidate.Id, url);
                return candidate.Id;
            }
        }

        return null;
    }

    private static readonly HashSet<string> DescriptiveScrapeFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "Title", "Name", "Details", "Date", "Director", "Studio", "StudioName",
        "Performers", "Performer", "PerformerNames", "Tags", "Tag", "TagNames", "Image", "ImageUrl",
    };

    internal static bool ScrapeDescribesVideo(string? resultJson)
    {
        if (string.IsNullOrWhiteSpace(resultJson))
            return false;

        using var document = JsonDocument.Parse(resultJson);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return false;

        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!DescriptiveScrapeFields.Contains(property.Name))
                continue;

            var hasValue = property.Value.ValueKind switch
            {
                JsonValueKind.String => !string.IsNullOrWhiteSpace(property.Value.GetString()),
                JsonValueKind.Array => property.Value.GetArrayLength() > 0,
                JsonValueKind.Object => property.Value.EnumerateObject().Any(),
                _ => false,
            };
            if (hasValue)
                return true;
        }

        return false;
    }

    // Translates the research options into a scraper apply plan: per-field overwrite/merge/ignore plus
    // the create-missing / mark-organized toggles, mirroring the metadata-server import config. As
    // there, "merge" fills a single-value field the video leaves empty.
    private static ApplyVideoScrapeAttemptDto BuildScraperIdentifyApplyDto(Video video, IdentifyOptionsDto? opts, IdentifyDefaultsConfig identifyDefaults)
    {
        var strategies = opts?.FieldStrategies;
        string Strategy(string key) => strategies != null && strategies.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim().ToLowerInvariant()
            : "merge";

        static string ModeFor(string strategy) => strategy switch
        {
            "ignore" => "skip",
            "overwrite" => "replace",
            _ => "merge",
        };

        var emptyFields = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["title"] = string.IsNullOrWhiteSpace(video.Title),
            ["code"] = string.IsNullOrWhiteSpace(video.Code),
            ["details"] = string.IsNullOrWhiteSpace(video.Details),
            ["director"] = string.IsNullOrWhiteSpace(video.Director),
            ["date"] = video.Date == null,
        };
        var replaceFields = new List<string>();
        foreach (var (field, empty) in emptyFields)
        {
            var strategy = Strategy(field);
            if (strategy == "overwrite" || (strategy == "merge" && empty))
                replaceFields.Add(field);
        }
        if (opts?.SetCoverImage ?? true)
            replaceFields.Add("image");

        var collectionModes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Never "replace": that would drop the URL the scrape started from.
            ["urls"] = Strategy("urls") == "ignore" ? "skip" : "merge",
            ["tags"] = (opts?.SetTags ?? true) ? ModeFor(Strategy("tags")) : "skip",
            ["performers"] = (opts?.SetPerformers ?? true) ? ModeFor(Strategy("performers")) : "skip",
            ["studio"] = (opts?.SetStudio ?? true) ? ModeFor(Strategy("studio")) : "skip",
        };

        return new ApplyVideoScrapeAttemptDto(
            ReplaceFields: replaceFields,
            CollectionModes: collectionModes,
            CreateMissingTags: opts?.CreateTags ?? identifyDefaults.CreateTags,
            CreateMissingPerformers: opts?.CreatePerformers ?? identifyDefaults.CreatePerformers,
            CreateMissingStudio: opts?.CreateStudios ?? identifyDefaults.CreateStudios,
            MarkOrganized: opts?.MarkOrganized ?? false);
    }

    [HttpPost("sync-fingerprints")]
    [RequiresPermission(Permissions.LibraryScan)]
    [RequiresUnscopedEntityAccess("write")]
    public ActionResult<object> SyncFingerprints([FromBody] SyncFingerprintsOptionsDto? opts)
    {
        var sourceUrl = opts?.SourceUrl ?? "http://localhost:3000/graphql";
        var apiKey = opts?.ApiKey;

        var jobId = jobService.Enqueue("sync-fingerprints", "Syncing fingerprints from source instance", async (progress, ct) =>
        {
            using var scope = scopeFactory.CreateScope();
            var dbCtx = scope.ServiceProvider.GetRequiredService<CoveContext>();
            // Use the pooled factory rather than `new HttpClient()` to avoid socket exhaustion.
            using var httpClient = httpClientFactory.CreateClient();
            httpClient.Timeout = TimeSpan.FromSeconds(30);
            if (!string.IsNullOrEmpty(apiKey))
                httpClient.DefaultRequestHeaders.Add("ApiKey", apiKey);

            // Step 1: Fetch all fingerprints from the source instance, paging through results
            progress.Report(0, "Fetching fingerprints from source instance...");
            var oshashToPhash = new Dictionary<string, string>();
            var page = 1;
            var perPage = 100;
            var totalVideos = 0;
            var fetched = 0;

            do
            {
                ct.ThrowIfCancellationRequested();

                var graphqlQuery = new
                {
                    query = @"query FindVideos($filter: FindFilterType!) {
                        findVideos(filter: $filter) {
                            count
                            videos {
                                files {
                                    fingerprints {
                                        type
                                        value
                                    }
                                }
                            }
                        }
                    }",
                    variables = new
                    {
                        filter = new { page, per_page = perPage, sort = "id", direction = "ASC" }
                    }
                };

                var jsonPayload = JsonSerializer.Serialize(graphqlQuery);
                var response = await httpClient.PostAsync(
                    sourceUrl,
                    new StringContent(jsonPayload, Encoding.UTF8, "application/json"),
                    ct);

                response.EnsureSuccessStatusCode();
                var responseJson = await response.Content.ReadAsStringAsync(ct);

                using var doc = JsonDocument.Parse(responseJson);
                var data = doc.RootElement.GetProperty("data").GetProperty("findVideos");
                totalVideos = data.GetProperty("count").GetInt32();

                foreach (var video in data.GetProperty("videos").EnumerateArray())
                {
                    foreach (var file in video.GetProperty("files").EnumerateArray())
                    {
                        string? oshash = null;
                        string? phash = null;

                        foreach (var fp in file.GetProperty("fingerprints").EnumerateArray())
                        {
                            var type = fp.GetProperty("type").GetString();
                            var value = fp.GetProperty("value").GetString();
                            if (type == "oshash") oshash = value;
                            else if (type == "phash") phash = value;
                        }

                        if (oshash != null && phash != null)
                            oshashToPhash.TryAdd(oshash, phash);
                    }
                }

                fetched += perPage;
                page++;
                progress.Report(Math.Min(0.5, (double)fetched / Math.Max(totalVideos, 1)),
                    $"Fetched {Math.Min(fetched, totalVideos)}/{totalVideos} videos from source...");
            }
            while (fetched < totalVideos);

            logger.LogInformation("Fetched {Count} oshashâ†’phash mappings from source instance", oshashToPhash.Count);

            // Step 2: Load all files with fingerprints from our DB
            progress.Report(0.5, "Loading local video fingerprints...");
            var localFiles = await dbCtx.Set<BaseFileEntity>()
                .Include(f => f.Fingerprints)
                .ToListAsync(ct);

            var updated = 0;
            var created = 0;
            var total = localFiles.Count;

            for (var i = 0; i < localFiles.Count; i++)
            {
                ct.ThrowIfCancellationRequested();
                var file = localFiles[i];
                var localOshash = file.Fingerprints.FirstOrDefault(f => f.Type == "oshash")?.Value;
                if (localOshash == null) continue;

                // Normalize oshash to padded format for lookup (Go uses %016x, local may be unpadded)
                var normalizedLocal = localOshash.PadLeft(16, '0');
                if (!oshashToPhash.TryGetValue(normalizedLocal, out var sourcePhash))
                {
                    // Also try with the raw value for backward compatibility
                    if (!oshashToPhash.TryGetValue(localOshash, out sourcePhash))
                        continue;
                }

                // Also fix the local oshash to padded format if it's not already
                if (localOshash.Length < 16)
                {
                    var oshashFp = file.Fingerprints.First(f => f.Type == "oshash");
                    oshashFp.Value = normalizedLocal;
                }

                var existingPhash = file.Fingerprints.FirstOrDefault(f => f.Type == "phash");
                if (existingPhash != null)
                {
                    if (existingPhash.Value != sourcePhash)
                    {
                        existingPhash.Value = sourcePhash;
                        updated++;
                    }
                }
                else
                {
                    file.Fingerprints.Add(new FileFingerprint { FileId = file.Id, Type = "phash", Value = sourcePhash });
                    created++;
                }

                if ((i + 1) % 100 == 0)
                    progress.Report(0.5 + 0.5 * ((double)(i + 1) / total),
                        $"Processing files ({i + 1}/{total})...");
            }

            await dbCtx.SaveChangesAsync(ct);
            logger.LogInformation("Fingerprint sync completed. {Updated} updated, {Created} created from {Total} source mappings",
                updated, created, oshashToPhash.Count);
        }, exclusive: false);

        return Ok(new { jobId });
    }
}
