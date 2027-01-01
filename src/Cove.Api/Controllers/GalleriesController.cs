using Cove.Api.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using Cove.Api.Services;
using Cove.Api.Helpers;
using Cove.Core.Auth;
using Cove.Core.Common;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Helpers;
using Cove.Core.Enums;
using Cove.Core.Events;
using Cove.Core.Interfaces;
using Cove.Data.Repositories;

namespace Cove.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[RequiresPermission(Permissions.GalleriesRead)]
public class GalleriesController(IGalleryRepository galleryRepo, Data.CoveContext db, IUserEngagementService engagementService, IScanService scanService, ITagProvenanceService? tagProvenanceService = null, CustomFieldService? customFields = null, IFieldProvenanceService? fieldProvenanceService = null, IEventBus? eventBus = null, ICurrentPrincipalAccessor? principalAccessor = null, BulkDeletionJobService? bulkDeletionJobService = null, BulkEntityDeletionService? bulkEntityDeletionService = null) : ControllerBase
{
    private readonly CustomFieldService _customFields = customFields ?? new CustomFieldService(db);
    private sealed record GalleryRelationshipCounts(IReadOnlyDictionary<int, int> ImageCounts, IReadOnlyDictionary<int, int> VideoCounts);

    [HttpGet]
    [OutputCache(PolicyName = "ShortCache")]
    public async Task<ActionResult<PaginatedResponse<GalleryDto>>> Find(
        [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int perPage = 25,
        [FromQuery] string? sort = null, [FromQuery] string? direction = null,
        [FromQuery] int? seed = null,
        [FromQuery] string? sorts = null,
        [FromQuery] string? title = null, [FromQuery] int? rating = null,
        [FromQuery] bool? organized = null, [FromQuery] int? studioId = null, [FromQuery] int? imageId = null,
        [FromQuery] string? tagIds = null, [FromQuery] string? performerIds = null,
        CancellationToken ct = default)
    {
        var filter = new GalleryFilter
        {
            Title = title, Rating = rating, Organized = organized, StudioId = studioId,
            ImageId = imageId,
            TagIds = QueryParsing.ParseIntList(tagIds)?.ToList(), PerformerIds = QueryParsing.ParseIntList(performerIds)?.ToList()
        };
        var sortClauses = SortClause.Parse(sorts);
        var primarySort = sortClauses.FirstOrDefault();
        var findFilter = new FindFilter
        {
            Q = q, Page = page, PerPage = perPage, Sort = primarySort?.Key ?? sort,
            Direction = primarySort?.Direction ?? (direction == "desc" ? SortDirection.Desc : SortDirection.Asc),
            Sorts = sortClauses.Count > 0 ? sortClauses : null,
            Seed = seed,
        };

        var (items, totalCount) = await galleryRepo.FindAsync(filter, findFilter, ct);
        var dtos = await MapListToDtos(items, ct);
        return Ok(new PaginatedResponse<GalleryDto>(dtos, totalCount, page, perPage));
    }

    [HttpPost("find")]
    public async Task<ActionResult<PaginatedResponse<GalleryDto>>> FindPost([FromBody] FilteredQueryRequest<GalleryFilter> req, CancellationToken ct)
    {
        if (!FilterExpressionQuery.TryValidate(req.FilterExpression, out var expressionError))
            return BadRequest(new { message = expressionError });
        var findFilter = req.FindFilter ?? new FindFilter();
        var filter = req.ObjectFilter ?? new GalleryFilter();
        var (items, totalCount) = await galleryRepo.FindAsync(filter, findFilter, ct, req.FilterExpression);
        var dtos = await MapListToDtos(items, ct);
        return Ok(new PaginatedResponse<GalleryDto>(dtos, totalCount, findFilter.Page, findFilter.PerPage));
    }

    [HttpPost("aggregate")]
    public async Task<ActionResult<GalleryAggregate>> Aggregate([FromBody] FilteredQueryRequest<GalleryFilter> req, CancellationToken ct)
    {
        if (!FilterExpressionQuery.TryValidate(req.FilterExpression, out var expressionError))
            return BadRequest(new { message = expressionError });
        var filter = req.ObjectFilter ?? new GalleryFilter();
        if (req.Ids is { Count: > 0 }) filter.Ids = req.Ids;
        return Ok(await galleryRepo.AggregateAsync(filter, req.FindFilter, ct, req.FilterExpression));
    }

    [HttpGet("{id:int}")]
    [AllowShareLinkAccess]
    [OutputCache(PolicyName = "ShortCache")]
    public async Task<ActionResult<GalleryDto>> GetById(int id, CancellationToken ct)
    {
        var gallery = await galleryRepo.GetByIdWithRelationsAsync(id, ct);
        if (gallery == null) return NotFound();

        return Ok(await MapToDtoWithProvenanceAsync(gallery, ct));
    }

    [HttpGet("{id:int}/like-count")]
    [RequiresEntityAccess(EntityKinds.Gallery, Permissions.GalleriesRead)]
    public async Task<ActionResult<int>> GetLikeCount(int id, CancellationToken ct)
    {
        var likeCount = await engagementService.GetGalleryLikeCountAsync(id, ct);
        return likeCount.HasValue ? Ok(likeCount.Value) : NotFound();
    }

    [HttpGet("{id:int}/cover")]
    [AllowShareLinkAccess]
    [OutputCache(PolicyName = "ShortCache")]
    public async Task<IActionResult> GetCover(int id, [FromQuery] int? max, [FromQuery] string? v, CancellationToken ct)
    {
        var gallery = await db.Galleries.AsNoTracking().FirstOrDefaultAsync(g => g.Id == id, ct);
        if (gallery == null) return NotFound();

        if (gallery.ImageBlobId != null)
            return Redirect(QueryCredentials.Preserve(Request, WithQuery(MediaCacheRevisions.EntityImages, $"/api/galleries/{id}/image", max, v)));

        if (gallery.CoverImageId.HasValue
            && await db.Images.AsNoTracking().AnyAsync(image => image.Id == gallery.CoverImageId.Value, ct))
            return Redirect(QueryCredentials.Preserve(Request, WithQuery(MediaCacheRevisions.LibraryImages, $"/api/stream/image/{gallery.CoverImageId.Value}/thumbnail", max, v)));

        var firstImageId = await db.Set<ImageGallery>()
            .Where(ig => ig.GalleryId == id)
            .OrderBy(ig => ig.ImageId)
            .Select(ig => (int?)ig.ImageId)
            .FirstOrDefaultAsync(ct);

        if (firstImageId.HasValue)
            return Redirect(QueryCredentials.Preserve(Request, WithQuery(MediaCacheRevisions.LibraryImages, $"/api/stream/image/{firstImageId.Value}/thumbnail", max, v)));

        var firstVideoId = await db.Set<VideoGallery>()
            .Where(sg => sg.GalleryId == id)
            .OrderBy(sg => sg.VideoId)
            .Select(sg => (int?)sg.VideoId)
            .FirstOrDefaultAsync(ct);

        return firstVideoId.HasValue
            ? Redirect(QueryCredentials.Preserve(Request, WithQuery(MediaCacheRevisions.VideoScreenshots, $"/api/stream/video/{firstVideoId.Value}/screenshot", null, v)))
            : NotFound();
    }

    [HttpPost]
    [RequiresPermission(Permissions.GalleriesWrite)]
    [RequiresEntityAccess(EntityKinds.Studio, Permissions.StudiosRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "StudioId", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    [RequiresEntityAccess(EntityKinds.Tag, Permissions.TagsRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "TagIds", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    [RequiresEntityAccess(EntityKinds.Performer, Permissions.PerformersRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "PerformerIds", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "VideoIds", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    public async Task<ActionResult<GalleryDto>> Create([FromBody] GalleryCreateDto dto, CancellationToken ct)
    {
        var date = PartialDate.Parse(dto.Date);
        var gallery = new Gallery
        {
            Title = dto.Title, Code = dto.Code, Date = date.Value, DatePrecision = date.Precision,
            Details = dto.Details, Photographer = dto.Photographer,
            Organized = dto.Organized, StudioId = dto.StudioId
        };
        if (dto.Urls?.Count > 0) gallery.Urls = dto.Urls.Select(u => new GalleryUrl { Url = u }).ToList();
        if (dto.TagIds?.Count > 0) gallery.GalleryTags = dto.TagIds.Select(id => new GalleryTag { TagId = id }).ToList();
        if (dto.PerformerIds?.Count > 0) gallery.GalleryPerformers = dto.PerformerIds.Select(id => new GalleryPerformer { PerformerId = id }).ToList();
        if (dto.VideoIds?.Count > 0) gallery.VideoGalleries = dto.VideoIds.Select(id => new VideoGallery { VideoId = id }).ToList();

        gallery = await galleryRepo.AddAsync(gallery, ct);
        if (dto.CustomFields != null)
            await _customFields.SaveValuesAsync(CustomFieldEntityTypes.Gallery, gallery.Id, dto.CustomFields, ct);
        if (dto.Rating.HasValue)
            await engagementService.SetRatingAsync(AffinityHostType.Gallery, gallery.Id, dto.Rating, cancellationToken: ct);
        if (dto.TagIds?.Count > 0 && tagProvenanceService != null)
        {
            await tagProvenanceService.SyncTagSetAsync(AffinityHostType.Gallery, gallery.Id, [], dto.TagIds, cancellationToken: ct);
            await db.SaveChangesAsync(ct);
        }
        var result = await galleryRepo.GetByIdWithRelationsAsync(gallery.Id, ct);
        return CreatedAtAction(nameof(GetById), new { id = gallery.Id }, await MapToDtoWithProvenanceAsync(result!, ct));
    }

    [HttpPut("{id:int}")]
    [RequiresPermission(Permissions.GalleriesWrite)]
    [RequiresEntityAccess(EntityKinds.Gallery, Permissions.GalleriesWrite)]
    [RequiresEntityAccess(EntityKinds.Studio, Permissions.StudiosRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "StudioId", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    [RequiresEntityAccess(EntityKinds.Tag, Permissions.TagsRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "TagIds", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    [RequiresEntityAccess(EntityKinds.Performer, Permissions.PerformersRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "PerformerIds", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "VideoIds", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    public async Task<ActionResult<GalleryDto>> Update(int id, [FromBody] GalleryUpdateDto dto, CancellationToken ct)
    {
        var gallery = await galleryRepo.GetByIdWithRelationsAsync(id, ct);
        if (gallery == null) return NotFound();
        var previousTagIds = dto.TagIds != null ? gallery.GalleryTags.Select(galleryTag => galleryTag.TagId).ToArray() : [];
        var clearFields = dto.ClearFields?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];

        if (dto.Title != null) gallery.Title = string.IsNullOrWhiteSpace(dto.Title) ? null : dto.Title;
        if (dto.Code != null) gallery.Code = string.IsNullOrWhiteSpace(dto.Code) ? null : dto.Code;
        if (dto.Date != null) { var date = PartialDate.Parse(dto.Date); gallery.Date = date.Value; gallery.DatePrecision = date.Precision; }
        if (dto.Details != null) gallery.Details = string.IsNullOrWhiteSpace(dto.Details) ? null : dto.Details;
        if (dto.Photographer != null) gallery.Photographer = string.IsNullOrWhiteSpace(dto.Photographer) ? null : dto.Photographer;
        if (dto.Organized.HasValue) gallery.Organized = dto.Organized.Value;
        if (dto.StudioId.HasValue) gallery.StudioId = dto.StudioId;
        if (clearFields.Contains("date")) gallery.Date = null;
        if (clearFields.Contains("studioId")) gallery.StudioId = null;

        if (dto.Urls != null)
        {
            if (MetadataCollectionUpdater.ReplaceIfChanged(gallery.Urls, dto.Urls, item => item.Url, url => new GalleryUrl { Url = url, GalleryId = id }, StringComparer.Ordinal))
                MetadataCollectionUpdater.Touch(gallery);
        }
        if (dto.TagIds != null)
        {
            if (MetadataCollectionUpdater.ReplaceIfChanged(gallery.GalleryTags, dto.TagIds, item => item.TagId, tagId => new GalleryTag { TagId = tagId, GalleryId = id }))
                MetadataCollectionUpdater.Touch(gallery);
        }
        if (dto.PerformerIds != null)
        {
            if (MetadataCollectionUpdater.ReplaceIfChanged(gallery.GalleryPerformers, dto.PerformerIds, item => item.PerformerId, performerId => new GalleryPerformer { PerformerId = performerId, GalleryId = id }))
                MetadataCollectionUpdater.Touch(gallery);
        }
        if (dto.VideoIds != null)
        {
            if (MetadataCollectionUpdater.ReplaceIfChanged(gallery.VideoGalleries, dto.VideoIds, item => item.VideoId, videoId => new VideoGallery { VideoId = videoId, GalleryId = id }))
                MetadataCollectionUpdater.Touch(gallery);
        }
        if (dto.TagIds != null && tagProvenanceService != null)
        {
            await tagProvenanceService.SyncTagSetAsync(
                AffinityHostType.Gallery,
                id,
                previousTagIds,
                gallery.GalleryTags.Select(galleryTag => galleryTag.TagId).ToArray(),
                cancellationToken: ct);
        }

        await galleryRepo.UpdateAsync(gallery, ct);
        if (dto.CustomFields != null && await _customFields.SaveValuesAsync(CustomFieldEntityTypes.Gallery, id, dto.CustomFields, ct))
        {
            MetadataCollectionUpdater.Touch(gallery);
            await galleryRepo.UpdateAsync(gallery, ct);
        }
        if (dto.Rating.HasValue)
            await engagementService.SetRatingAsync(AffinityHostType.Gallery, id, dto.Rating, cancellationToken: ct);
        var updated = await galleryRepo.GetByIdWithRelationsAsync(id, ct);
        return Ok(await MapToDtoWithProvenanceAsync(updated!, ct));
    }

    [HttpDelete("{id:int}")]
    [RequiresPermission(Permissions.GalleriesDelete)]
    [RequiresEntityAccess(EntityKinds.Gallery, Permissions.GalleriesDelete)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        if (bulkEntityDeletionService is not null)
        {
            var deleted = await bulkEntityDeletionService.DeleteAsync(
                BulkDeletionEntityKind.Gallery,
                id,
                new BulkDeletionExecutionContext(),
                deleteFiles: false,
                deleteGenerated: true,
                ct,
                publishEvent: false);
            return deleted ? NoContent() : NotFound();
        }

        var g = await galleryRepo.GetByIdAsync(id, ct);
        if (g == null) return NotFound();
        if (tagProvenanceService != null)
            await tagProvenanceService.RemoveForHostAsync(AffinityHostType.Gallery, id, ct);
        await _customFields.DeleteValuesForEntityAsync(CustomFieldEntityTypes.Gallery, id, ct);
        await galleryRepo.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpPost("{id:int}/rescan")]
    [RequiresPermission(Permissions.LibraryScan)]
    [RequiresEntityAccess(EntityKinds.Gallery, Permissions.LibraryScan)]
    public async Task<IActionResult> Rescan(int id, CancellationToken ct)
    {
        var gallery = await db.Galleries.AsNoTracking()
            .Include(item => item.Folder)
            .Include(item => item.Files)
            .FirstOrDefaultAsync(item => item.Id == id, ct);
        if (gallery == null) return NotFound();

        var scanPath = gallery.Folder?.Path;
        if (string.IsNullOrWhiteSpace(scanPath))
            scanPath = gallery.Files?.Select(file => file.Path).FirstOrDefault(path => !string.IsNullOrWhiteSpace(path));
        if (string.IsNullOrWhiteSpace(scanPath)) return BadRequest("Gallery has no folder or files");

        var jobId = scanService.StartScan(new ScanOperationOptions
        {
            Paths = [scanPath],
            Rescan = true,
        });
        return Ok(new { jobId });
    }

    private async Task<GalleryDto> MapToDtoWithProvenanceAsync(Gallery gallery, CancellationToken cancellationToken = default)
    {
        var tagIds = gallery.GalleryTags
            .Where(galleryTag => galleryTag.Tag != null)
            .Select(galleryTag => galleryTag.Tag!.Id)
            .Distinct()
            .ToArray();
        var provenanceLookup = tagProvenanceService == null
            ? null
            : await tagProvenanceService.GetLookupAsync(AffinityHostType.Gallery, gallery.Id, tagIds, cancellationToken);

        var customFieldValues = await _customFields.GetValuesAsync(CustomFieldEntityTypes.Gallery, gallery.Id, cancellationToken);
        var relationshipCounts = await GetRelationshipCountsAsync([gallery.Id], cancellationToken);
        var performerCounts = await PerformerSummaryCountsLoader.LoadAsync(db, gallery.GalleryPerformers.Select(link => link.PerformerId), cancellationToken, principalAccessor);
        var fieldProvenance = fieldProvenanceService == null
            ? null
            : (await fieldProvenanceService.GetForHostAsync(AffinityHostType.Gallery, gallery.Id, cancellationToken)).ToList();
        var visibleCoverImageId = gallery.CoverImageId.HasValue
            && await db.Images.AsNoTracking().AnyAsync(image => image.Id == gallery.CoverImageId.Value, cancellationToken)
                ? gallery.CoverImageId
                : null;
        var favorites = await EngagementQueryHelpers.GetCatalogFavoritesAsync(db, cancellationToken);
        return MapToDto(
            gallery,
            favorites,
            customFieldValues,
            GetRelationshipCount(relationshipCounts.ImageCounts, gallery.Id),
            GetRelationshipCount(relationshipCounts.VideoCounts, gallery.Id),
            provenanceLookup,
            fieldProvenance,
            performerCounts,
            visibleCoverImageId: visibleCoverImageId);
    }

    private GalleryDto MapToDto(Gallery g, CatalogFavorites favorites, Dictionary<string, object>? customFieldValues = null, int? imageCount = null, int? videoCount = null, IReadOnlyDictionary<int, List<TagProvenanceDto>>? provenanceLookup = null, List<FieldProvenanceDto>? fieldProvenance = null, IReadOnlyDictionary<int, PerformerSummaryCounts>? performerCounts = null, string? displayName = null, int? visibleCoverImageId = null) => new(
        g.Id, g.Title, g.Code, PartialDate.Format(g.Date, g.DatePrecision), g.Details, g.Photographer,
        g.Organized, g.StudioId, g.Studio?.Name,
        g.Urls.Select(u => u.Url).ToList(),
        g.GalleryTags.Where(gt => gt.Tag != null).Select(gt => TagDtoMapping.MapTagDto(gt.Tag!, favorites, GetTagProvenance(provenanceLookup, gt.Tag!.Id))).OrderForDisplay().ToList(),
        g.GalleryPerformers.Where(gp => gp.Performer != null).Select(gp => gp.Performer!).OrderForDisplay().Select(performer => new PerformerSummaryDto(performer.Id, performer.Name, performer.Disambiguation, performer.Gender?.ToString(), PartialDate.Format(performer.Birthdate, performer.BirthdatePrecision), favorites.IsPerformer(performer.Id), EntityImageUrls.PerformerOrNull(ControllerContext.HttpContext, performer), performerCounts?.GetValueOrDefault(performer.Id)?.VideoCount ?? 0, performerCounts?.GetValueOrDefault(performer.Id)?.ImageCount ?? 0, performerCounts?.GetValueOrDefault(performer.Id)?.GalleryCount ?? 0, performerCounts?.GetValueOrDefault(performer.Id)?.AudioCount ?? 0, performerCounts?.GetValueOrDefault(performer.Id)?.TextCount ?? 0, performer.Country, PartialDate.Format(performer.DeathDate, performer.DeathDatePrecision))).ToList(),
        imageCount ?? g.ImageCount,
        videoCount ?? g.VideoCount,
        g.VideoGalleries?.Select(sg => sg.VideoId).ToList() ?? [],
        g.Folder?.Path,
        g.Files?.Select(f => new GalleryFileInfoDto(f.Id, f.Path, f.Size, f.ModTime.ToString("o"),
            f.Fingerprints?.Select(fp => new FingerprintDto(fp.Type, fp.Value)).ToList() ?? [])).ToList() ?? [],
        customFieldValues,
        g.CreatedAt.ToString("o"), g.UpdatedAt.ToString("o"),
        ResolveCoverPath(g, imageCount, videoCount, visibleCoverImageId),
        visibleCoverImageId,
        g.BackImageBlobId != null ? EntityImageUrls.GalleryBackCover(ControllerContext.HttpContext, g.Id, g.UpdatedAt) : null,
        fieldProvenance,
        displayName ?? ResolveGalleryDisplayName(g)
    );

    /// <summary>
    /// Filename/folder-name fallback used when a gallery has no Title (scan no longer stores the
    /// filename). Prefers a loaded zip-gallery file basename, else the folder name. Returns null when
    /// the gallery has neither files nor a folder loaded (e.g. list view, where the caller supplies a
    /// precomputed value instead). Only the leaf name is returned, never a full path.
    /// </summary>
    private static string? ResolveGalleryDisplayName(Gallery g)
    {
        var fileBasename = g.Files?
            .Select(f => string.IsNullOrWhiteSpace(f.Basename) ? LeafName(f.Path) : f.Basename)
            .FirstOrDefault(name => !string.IsNullOrWhiteSpace(name));
        if (!string.IsNullOrWhiteSpace(fileBasename))
            return fileBasename;

        var folderPath = g.Folder?.Path;
        return string.IsNullOrWhiteSpace(folderPath) ? null : LeafName(folderPath);
    }

    private static string? LeafName(string? path)
    {
        if (string.IsNullOrWhiteSpace(path)) return null;
        var normalized = path.Replace('\\', '/').TrimEnd('/');
        var idx = normalized.LastIndexOf('/');
        return idx >= 0 ? normalized[(idx + 1)..] : normalized;
    }

    /// <summary>Resolve cover image URL through the unified gallery cover endpoint.</summary>
    private string? ResolveCoverPath(Gallery g, int? imageCount = null, int? videoCount = null, int? visibleCoverImageId = null)
    {
        var resolvedImageCount = imageCount ?? g.ImageCount;
        var resolvedVideoCount = videoCount ?? g.VideoCount;
        if (g.ImageBlobId != null || visibleCoverImageId != null || resolvedImageCount > 0 || resolvedVideoCount > 0) return EntityImageUrls.GalleryCover(ControllerContext.HttpContext, g.Id, g.UpdatedAt);
        return null;
    }

    // A redirect target carries the cache revision of its own route family, so bumping that family also
    // refreshes what the cover points at.
    private static string WithQuery(int revision, string path, int? max, string? version)
    {
        var query = new List<string>();
        if (max.HasValue && max.Value > 0) query.Add($"max={max.Value}");
        if (!string.IsNullOrWhiteSpace(version)) query.Add($"v={Uri.EscapeDataString(version)}");
        if (revision > 0) query.Add($"{MediaCacheRevisions.QueryKey}={revision.ToString(System.Globalization.CultureInfo.InvariantCulture)}");
        return query.Count == 0 ? path : $"{path}?{string.Join("&", query)}";
    }

    private async Task<List<GalleryDto>> MapListToDtos(IReadOnlyList<Gallery> items, CancellationToken ct)
    {
        if (items.Count == 0) return [];
        var ids = items.Select(item => item.Id).ToArray();
        var customFieldValues = await _customFields.GetValuesAsync(CustomFieldEntityTypes.Gallery, ids, ct);
        var relationshipCounts = await GetRelationshipCountsAsync(ids, ct);
        var displayNames = await GetDisplayNameFallbacksAsync(ids, ct);
        var requestedCoverIds = items.Where(item => item.CoverImageId.HasValue).Select(item => item.CoverImageId!.Value).Distinct().ToArray();
        var visibleCoverIds = requestedCoverIds.Length == 0
            ? []
            : (await db.Images.AsNoTracking().Where(image => requestedCoverIds.Contains(image.Id)).Select(image => image.Id).ToListAsync(ct)).ToHashSet();
        var favorites = await EngagementQueryHelpers.GetCatalogFavoritesAsync(db, ct);
        return items.Select(g => MapToDto(
            g,
            favorites,
            GetCustomFields(customFieldValues, g.Id),
            GetRelationshipCount(relationshipCounts.ImageCounts, g.Id),
            GetRelationshipCount(relationshipCounts.VideoCounts, g.Id),
            displayName: displayNames.GetValueOrDefault(g.Id),
            visibleCoverImageId: g.CoverImageId.HasValue && visibleCoverIds.Contains(g.CoverImageId.Value) ? g.CoverImageId : null)).ToList();
    }

    private async Task<GalleryRelationshipCounts> GetRelationshipCountsAsync(IReadOnlyCollection<int> galleryIds, CancellationToken ct)
    {
        if (galleryIds.Count == 0)
            return new GalleryRelationshipCounts(new Dictionary<int, int>(), new Dictionary<int, int>());

        var imageCounts = await db.Set<ImageGallery>()
            .AsNoTracking()
            .Where(imageGallery => galleryIds.Contains(imageGallery.GalleryId))
            .GroupBy(imageGallery => imageGallery.GalleryId)
            .Select(group => new { GalleryId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(item => item.GalleryId, item => item.Count, ct);

        var videoCounts = await db.Set<VideoGallery>()
            .AsNoTracking()
            .Where(videoGallery => galleryIds.Contains(videoGallery.GalleryId))
            .GroupBy(videoGallery => videoGallery.GalleryId)
            .Select(group => new { GalleryId = group.Key, Count = group.Count() })
            .ToDictionaryAsync(item => item.GalleryId, item => item.Count, ct);

        return new GalleryRelationshipCounts(imageCounts, videoCounts);
    }

    private static int GetRelationshipCount(IReadOnlyDictionary<int, int> counts, int galleryId)
        => counts.TryGetValue(galleryId, out var count) ? count : 0;

    /// <summary>
    /// Lightweight per-gallery display fallback for the list view, which does not load the Files or
    /// Folder navigations. Loads only one file basename/path and the folder path per gallery (not the
    /// whole file graph), preferring a zip-gallery file basename, else the folder name.
    /// </summary>
    private async Task<Dictionary<int, string>> GetDisplayNameFallbacksAsync(IReadOnlyCollection<int> galleryIds, CancellationToken ct)
    {
        var result = new Dictionary<int, string>();
        if (galleryIds.Count == 0)
            return result;

        // First file (by id) per gallery — just basename/path, not the file graph. Fetch the minimal
        // ordered rows and pick the first per gallery client-side (EF can't translate a grouped First
        // projection here), so each gallery contributes only its earliest file.
        var fileRows = await db.Set<GalleryFile>()
            .AsNoTracking()
            .Where(f => f.GalleryId != null && galleryIds.Contains(f.GalleryId.Value))
            .OrderBy(f => f.Id)
            .Select(f => new { GalleryId = f.GalleryId!.Value, f.Basename, f.Path })
            .ToListAsync(ct);

        foreach (var row in fileRows)
        {
            if (result.ContainsKey(row.GalleryId))
                continue;
            var name = string.IsNullOrWhiteSpace(row.Basename) ? LeafName(row.Path) : row.Basename;
            if (!string.IsNullOrWhiteSpace(name))
                result[row.GalleryId] = name!;
        }

        // Folder-based galleries with no files: fall back to the folder name.
        var missingIds = galleryIds.Where(id => !result.ContainsKey(id)).ToArray();
        if (missingIds.Length > 0)
        {
            var folderRows = await db.Galleries
                .AsNoTracking()
                .Where(g => missingIds.Contains(g.Id) && g.Folder != null)
                .Select(g => new { g.Id, FolderPath = g.Folder!.Path })
                .ToListAsync(ct);

            foreach (var row in folderRows)
            {
                var name = LeafName(row.FolderPath);
                if (!string.IsNullOrWhiteSpace(name))
                    result[row.Id] = name!;
            }
        }

        return result;
    }

    private static Dictionary<string, object>? GetCustomFields(IReadOnlyDictionary<int, Dictionary<string, object>> lookup, int id)
        => lookup.TryGetValue(id, out var values) && values.Count > 0 ? values : null;

    private static List<TagProvenanceDto> GetTagProvenance(IReadOnlyDictionary<int, List<TagProvenanceDto>>? provenanceLookup, int tagId)
        => provenanceLookup != null && provenanceLookup.TryGetValue(tagId, out var provenance) ? provenance : [];


    // ===== Image Management =====

    [HttpPost("{id:int}/images")]
    [RequiresPermission(Permissions.GalleriesWrite)]
    [RequiresEntityAccess(EntityKinds.Gallery, Permissions.GalleriesWrite)]
    [RequiresEntityAccess(EntityKinds.Image, Permissions.ImagesRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "ImageIds", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    public async Task<IActionResult> AddImages(int id, [FromBody] GalleryAddImagesDto dto, CancellationToken ct)
    {
        var gallery = await db.Galleries.Include(g => g.ImageGalleries).FirstOrDefaultAsync(g => g.Id == id, ct);
        if (gallery == null) return NotFound();

        var existing = gallery.ImageGalleries.Select(ig => ig.ImageId).ToHashSet();
        var addedIds = dto.ImageIds.Where(existing.Add).Distinct().ToList();
        foreach (var imageId in addedIds)
            gallery.ImageGalleries.Add(new ImageGallery { ImageId = imageId, GalleryId = id });

        await db.SaveChangesAsync(ct);
        if (addedIds.Count > 0)
            PublishGalleryUpdate(id);
        return Ok(new { added = addedIds.Count });
    }

    [HttpDelete("{id:int}/images")]
    [RequiresPermission(Permissions.GalleriesWrite)]
    [RequiresEntityAccess(EntityKinds.Gallery, Permissions.GalleriesWrite)]
    [RequiresEntityAccess(EntityKinds.Image, Permissions.ImagesRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "ImageIds", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    public async Task<IActionResult> RemoveImages(int id, [FromBody] GalleryRemoveImagesDto dto, CancellationToken ct)
    {
        var toRemove = await db.Set<ImageGallery>()
            .Where(ig => ig.GalleryId == id && dto.ImageIds.Contains(ig.ImageId))
            .ToListAsync(ct);

        db.Set<ImageGallery>().RemoveRange(toRemove);
        await db.SaveChangesAsync(ct);
        if (toRemove.Count > 0)
            PublishGalleryUpdate(id);
        return Ok(new { removed = toRemove.Count });
    }

    // ===== Chapters =====

    [HttpGet("{id:int}/chapters")]
    [AllowShareLinkAccess]
    [OutputCache(PolicyName = "ShortCache")]
    public async Task<ActionResult<List<GalleryChapterDto>>> GetChapters(int id, CancellationToken ct)
    {
        if (!await db.Galleries.AnyAsync(gallery => gallery.Id == id, ct))
            return NotFound();

        var chapters = await db.GalleryChapters
            .Where(c => c.GalleryId == id)
            .OrderBy(c => c.ImageIndex)
            .Select(c => new GalleryChapterDto(c.Id, c.Title, c.ImageIndex, c.GalleryId, c.CreatedAt.ToString("o"), c.UpdatedAt.ToString("o")))
            .ToListAsync(ct);

        return Ok(chapters);
    }

    [HttpPost("{id:int}/chapters")]
    [RequiresPermission(Permissions.GalleriesWrite)]
    [RequiresEntityAccess(EntityKinds.Gallery, Permissions.GalleriesWrite)]
    public async Task<ActionResult<GalleryChapterDto>> CreateChapter(int id, [FromBody] GalleryChapterCreateDto dto, CancellationToken ct)
    {
        var gallery = await db.Galleries.FindAsync([id], ct);
        if (gallery == null) return NotFound();

        var chapter = new GalleryChapter { Title = dto.Title, ImageIndex = dto.ImageIndex, GalleryId = id };
        db.GalleryChapters.Add(chapter);
        await db.SaveChangesAsync(ct);
        PublishGalleryUpdate(id);
        return CreatedAtAction(nameof(GetChapters), new { id }, new GalleryChapterDto(chapter.Id, chapter.Title, chapter.ImageIndex, chapter.GalleryId, chapter.CreatedAt.ToString("o"), chapter.UpdatedAt.ToString("o")));
    }

    [HttpPut("{galleryId:int}/chapters/{chapterId:int}")]
    [RequiresPermission(Permissions.GalleriesWrite)]
    [RequiresEntityAccess(EntityKinds.Gallery, Permissions.GalleriesWrite, RouteValueName = "galleryId")]
    public async Task<ActionResult<GalleryChapterDto>> UpdateChapter(int galleryId, int chapterId, [FromBody] GalleryChapterUpdateDto dto, CancellationToken ct)
    {
        var chapter = await db.GalleryChapters.FirstOrDefaultAsync(c => c.Id == chapterId && c.GalleryId == galleryId, ct);
        if (chapter == null) return NotFound();

        if (dto.Title != null) chapter.Title = dto.Title;
        if (dto.ImageIndex.HasValue) chapter.ImageIndex = dto.ImageIndex.Value;
        await db.SaveChangesAsync(ct);
        PublishGalleryUpdate(galleryId);
        return Ok(new GalleryChapterDto(chapter.Id, chapter.Title, chapter.ImageIndex, chapter.GalleryId, chapter.CreatedAt.ToString("o"), chapter.UpdatedAt.ToString("o")));
    }

    [HttpDelete("{galleryId:int}/chapters/{chapterId:int}")]
    [RequiresPermission(Permissions.GalleriesWrite)]
    [RequiresEntityAccess(EntityKinds.Gallery, Permissions.GalleriesWrite, RouteValueName = "galleryId")]
    public async Task<IActionResult> DeleteChapter(int galleryId, int chapterId, CancellationToken ct)
    {
        var chapter = await db.GalleryChapters.FirstOrDefaultAsync(c => c.Id == chapterId && c.GalleryId == galleryId, ct);
        if (chapter == null) return NotFound();
        db.GalleryChapters.Remove(chapter);
        await db.SaveChangesAsync(ct);
        PublishGalleryUpdate(galleryId);
        return NoContent();
    }

    private void PublishGalleryUpdate(int id)
        => eventBus?.Publish(new EntityEvent(EventType.GalleryUpdated, "Gallery", id));

    // ===== Bulk Operations =====

    [HttpPost("bulk")]
    [RequiresPermission(Permissions.GalleriesWrite)]
    [RequiresEntityAccess(EntityKinds.Gallery, Permissions.GalleriesWrite, ActionArgumentName = "dto", PropertyName = "Ids")]
    [RequiresEntityAccess(EntityKinds.Studio, Permissions.StudiosRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "StudioId", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    [RequiresEntityAccess(EntityKinds.Tag, Permissions.TagsRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "TagIds", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    [RequiresEntityAccess(EntityKinds.Performer, Permissions.PerformersRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "PerformerIds", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    public async Task<IActionResult> BulkUpdate([FromBody] BulkGalleryUpdateDto dto, CancellationToken ct)
    {
        // Save for Later belongs to the current user. Refuse it before anything else in the request is written.
        var bookmarkUserId = 0;
        if (dto.SaveForLater.HasValue && !BulkBookmarks.TryGetUserId(principalAccessor?.Current, AffinityHostType.Gallery, out bookmarkUserId))
            return Forbid();

        var galleries = await db.Galleries
            .Include(g => g.GalleryTags)
            .Include(g => g.GalleryPerformers)
            .AsSplitQuery()
            .Where(g => dto.Ids.Contains(g.Id))
            .ToListAsync(ct);
        var clearFields = dto.ClearFields?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];

        foreach (var gallery in galleries)
        {
            var relationshipsChanged = false;

            if (clearFields.Contains("studioId")) gallery.StudioId = null;
            if (clearFields.Contains("date")) gallery.Date = null;
            if (clearFields.Contains("code")) gallery.Code = null;
            if (clearFields.Contains("details")) gallery.Details = null;
            if (clearFields.Contains("photographer")) gallery.Photographer = null;
            if (dto.Organized.HasValue) gallery.Organized = dto.Organized.Value;
            if (dto.StudioId.HasValue) gallery.StudioId = dto.StudioId;
            if (dto.Date != null) { var date = PartialDate.Parse(dto.Date); gallery.Date = date.Value; gallery.DatePrecision = date.Precision; }
            if (dto.Code != null) gallery.Code = string.IsNullOrWhiteSpace(dto.Code) ? null : dto.Code;
            if (dto.Details != null) gallery.Details = string.IsNullOrWhiteSpace(dto.Details) ? null : dto.Details;
            if (dto.Photographer != null) gallery.Photographer = string.IsNullOrWhiteSpace(dto.Photographer) ? null : dto.Photographer;

            if (dto.TagIds != null)
                relationshipsChanged |= MetadataCollectionUpdater.ApplyBulkUpdate(gallery.GalleryTags, dto.TagIds, dto.TagMode, item => item.TagId, tagId => new GalleryTag { TagId = tagId, GalleryId = gallery.Id });

            if (dto.PerformerIds != null)
                relationshipsChanged |= MetadataCollectionUpdater.ApplyBulkUpdate(gallery.GalleryPerformers, dto.PerformerIds, dto.PerformerMode, item => item.PerformerId, performerId => new GalleryPerformer { PerformerId = performerId, GalleryId = gallery.Id });

            if (relationshipsChanged)
                MetadataCollectionUpdater.Touch(gallery);
        }

        await db.SaveChangesAsync(ct);
        if (dto.Rating.HasValue)
        {
            foreach (var gallery in galleries)
                await engagementService.SetRatingAsync(AffinityHostType.Gallery, gallery.Id, dto.Rating, cancellationToken: ct);
        }
        if (dto.Favorite.HasValue)
        {
            foreach (var gallery in galleries)
                await engagementService.SetFavoriteAsync(AffinityHostType.Gallery, gallery.Id, dto.Favorite.Value, ct);
        }
        if (dto.SaveForLater is bool saveForLater)
            await BulkBookmarks.SetAsync(db, bookmarkUserId, AffinityHostType.Gallery, galleries.Select(item => item.Id), saveForLater, ct);
        return Ok(new BulkUpdateResult(galleries.Select(gallery => gallery.Id).ToList()));
    }

    [HttpDelete("bulk")]
    [RequiresPermission(Permissions.GalleriesDelete)]
    [RequiresEntityAccess(EntityKinds.Gallery, Permissions.GalleriesDelete, ActionArgumentName = "dto", PropertyName = "Ids")]
    public IActionResult BulkDelete([FromBody] BatchDeleteDto dto, CancellationToken ct)
    {
        var ids = dto.Ids.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0)
            return BadRequest("Select at least one gallery to delete.");

        return Accepted(bulkDeletionJobService!.Start(
            principalAccessor?.Current,
            BulkDeletionEntityKind.Gallery,
            ids));
    }
}
