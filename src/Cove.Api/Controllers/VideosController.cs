using System.Data;
using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.OutputCaching;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Cove.Api.Services;
using Cove.Api.Services.Matching;
using Cove.Api.Helpers;
using Cove.Core.Auth;
using Cove.Core.Common;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Enums;
using Cove.Core.Events;
using Cove.Core.Helpers;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Data.Services;

namespace Cove.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
[RequiresPermission(Permissions.VideosRead)]
public partial class VideosController(IVideoRepository videoRepo, Data.CoveContext db, MetadataServerService metadataServerService, IThumbnailService thumbnailService, IScanService scanService, IMemoryCache memoryCache, IBlobService blobService, IStreamService streamService, IUserEngagementService engagementService, CustomFieldService customFields, IEventBus eventBus, ITagProvenanceService? tagProvenanceService = null, ICurrentPrincipalAccessor? principalAccessor = null, IFieldProvenanceService? fieldProvenanceService = null, BulkDeletionJobService? bulkDeletionJobService = null, DuplicateSearchJobService? duplicateSearchJobService = null, BulkEntityDeletionService? bulkEntityDeletionService = null, PhysicalFileDeletionRecoverySignal? physicalFileDeletionRecoverySignal = null, IAuthorizationService? authorizationService = null, DuplicateResolutionService? duplicateResolutionService = null, ExtensionEntityFilterService? extensionFilters = null, VideoMergeService? videoMergeService = null, VideoCoverComparisonService? coverComparisonService = null, LibraryWriteSignal? libraryWriteSignal = null, CoveConfiguration? coveConfiguration = null, Services.Health.HealthCheckRegistry? healthCheckRegistry = null) : ControllerBase
{
    // The candidate pass projects ids only, so this just bounds how much of the library one
    // extension-filtered query walks; it is not a page size.
    private const int ExtensionFilterCandidateLimit = 50_000;

    // A conflict that survives a fresh attempt is not a race the retry can settle; a few attempts cover a
    // batch in which several related entities are contended in turn.
    internal const int MetadataImportNameConflictAttempts = 3;

    // The stored results of one page of a list; the list's own pages are far smaller.
    private const int MatchResultsLimit = 1000;

    private ConflictObjectResult ReviewOutdated(string message) => Conflict(new { code = "RESEARCH_RESULT_REPLACED", message });

    private bool CanReadFiles => principalAccessor?.Current?.Has(Permissions.FilesRead) == true;
    private bool HasUserScopedEngagement => principalAccessor?.Current?.UserId != null;
    internal static string GetVisibleBasename(string path, string basename) => string.IsNullOrWhiteSpace(basename) ? System.IO.Path.GetFileName(path) : basename;

    [HttpGet]
    [OutputCache(PolicyName = "ShortCache")]
    public async Task<ActionResult<PaginatedResponse<VideoDto>>> Find(
        [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int perPage = 25,
        [FromQuery] string? sort = null, [FromQuery] string? direction = null,
        [FromQuery] int? seed = null,
        [FromQuery] string? title = null, [FromQuery] int? rating = null,
        [FromQuery] bool? organized = null, [FromQuery] int? studioId = null,
        [FromQuery] int? groupId = null, [FromQuery] int? galleryId = null, [FromQuery] string? tagIds = null, [FromQuery] string? performerIds = null,
        [FromQuery] string? ids = null,
        [FromQuery] string? sorts = null,
        [FromQuery] bool skipCount = false,
        CancellationToken ct = default)
    {
        var sortClauses = SortClause.Parse(sorts);
        var primarySort = sortClauses.FirstOrDefault();
        var filter = new VideoFilter
        {
            Ids = QueryParsing.ParseIntList(ids)?.ToList(),
            Title = title, Rating = rating, Organized = organized, StudioId = studioId, GroupId = groupId, GalleryId = galleryId,
            TagIds = QueryParsing.ParseIntList(tagIds)?.ToList(), PerformerIds = QueryParsing.ParseIntList(performerIds)?.ToList()
        };
        var findFilter = new FindFilter
        {
            Q = q, Page = page, PerPage = perPage, Sort = primarySort?.Key ?? sort,
            Direction = primarySort?.Direction ?? (direction == "desc" ? Core.Enums.SortDirection.Desc : Core.Enums.SortDirection.Asc),
            Sorts = sortClauses.Count > 0 ? sortClauses : null,
            Seed = seed,
            SkipCount = skipCount,
        };

        var (items, totalCount) = await videoRepo.FindAsync(filter, findFilter, ct);
        var dtos = await ListPresenter.MapAsync(items, ct);
        return Ok(new PaginatedResponse<VideoDto>(dtos, totalCount, page, perPage));
    }

    [HttpGet("with-compilations")]
    [OutputCache(PolicyName = "ShortCache")]
    public async Task<ActionResult<PaginatedResponse<VideoListEntryDto>>> FindWithCompilations(
        [FromQuery] string? q, [FromQuery] int page = 1, [FromQuery] int perPage = 25,
        [FromQuery] string? sort = null, [FromQuery] string? direction = null,
        [FromQuery] int? seed = null,
        [FromQuery] string? title = null, [FromQuery] int? rating = null,
        [FromQuery] bool? organized = null, [FromQuery] bool? isVr = null, [FromQuery] int? studioId = null,
        [FromQuery] int? groupId = null, [FromQuery] int? galleryId = null, [FromQuery] string? tagIds = null, [FromQuery] string? performerIds = null,
        CancellationToken ct = default)
    {
        var safePage = Math.Max(1, page);
        var safePerPage = Math.Clamp(perPage, 1, ListPaging.MaxPerPage);
        var tagIdList = QueryParsing.ParseIntList(tagIds)?.ToList() ?? [];
        var performerIdList = QueryParsing.ParseIntList(performerIds)?.ToList() ?? [];
        var userId = principalAccessor?.Current?.UserId;

        var videoQuery = db.Videos.AsNoTracking().AsQueryable();
        if (!string.IsNullOrWhiteSpace(title))
            videoQuery = videoQuery.Where(video => video.Title != null && EF.Functions.ILike(video.Title, $"%{title.Trim()}%"));
        if (organized.HasValue)
            videoQuery = videoQuery.Where(video => video.Organized == organized.Value);
        if (isVr.HasValue)
            videoQuery = videoQuery.Where(video => video.IsVr == isVr.Value);
        if (studioId.HasValue)
            videoQuery = videoQuery.Where(video => video.StudioId == studioId.Value);
        if (groupId.HasValue)
            videoQuery = videoQuery.Where(video => video.GroupItems.Any(item => item.GroupId == groupId.Value));
        if (galleryId.HasValue)
            videoQuery = videoQuery.Where(video => video.VideoGalleries.Any(videoGallery => videoGallery.GalleryId == galleryId.Value));
        if (tagIdList.Count > 0)
        {
            var effectiveVideoTags = EffectiveHostTagQuery.ForHostType(db, AffinityHostType.Video);
            videoQuery = videoQuery.Where(video => effectiveVideoTags.Any(tag => tag.HostId == video.Id && tagIdList.Contains(tag.TagId)));
        }
        if (performerIdList.Count > 0)
            videoQuery = videoQuery.Where(video => video.VideoPerformers.Any(videoPerformer => performerIdList.Contains(videoPerformer.PerformerId)));
        if (rating.HasValue)
        {
            videoQuery = userId.HasValue
                ? videoQuery.Where(video => db.Ratings.Any(item =>
                    item.UserId == userId.Value && item.HostType == RatingHostType.Video && item.HostId == video.Id && item.Aspect == "overall" && item.Value >= rating.Value))
                : videoQuery.Where(_ => false);
        }

        var compilationQuery = db.Groups.AsNoTracking()
            .Where(group => group.ShowInVideoLists && (group.Kind == GroupKind.Dynamic || group.GroupItems.Any(item => item.Kind == GroupItemKind.VideoRange || item.Kind == GroupItemKind.Video || item.Kind == GroupItemKind.Image || item.Kind == GroupItemKind.Audio || item.Kind == GroupItemKind.Text || item.Kind == GroupItemKind.Segment)));
        if (!string.IsNullOrWhiteSpace(title))
            compilationQuery = compilationQuery.Where(group => EF.Functions.ILike(group.Name, $"%{title.Trim()}%"));
        if (studioId.HasValue)
            compilationQuery = compilationQuery.Where(group => group.StudioId == studioId.Value);
        if (tagIdList.Count > 0)
            compilationQuery = compilationQuery.Where(group => group.GroupTags.Any(groupTag => tagIdList.Contains(groupTag.TagId)));
        if (performerIdList.Count > 0)
            compilationQuery = compilationQuery.Where(group => group.GroupItems.Any(item => item.Video != null && item.Video.VideoPerformers.Any(videoPerformer => performerIdList.Contains(videoPerformer.PerformerId))));
        if (rating.HasValue)
        {
            compilationQuery = userId.HasValue
                ? compilationQuery.Where(group => db.Ratings.Any(item =>
                    item.UserId == userId.Value && item.HostType == RatingHostType.Group && item.HostId == group.Id && item.Aspect == "overall" && item.Value >= rating.Value))
                : compilationQuery.Where(_ => false);
        }
        if (organized.HasValue || groupId.HasValue || galleryId.HasValue)
            compilationQuery = compilationQuery.Where(_ => false);

        videoQuery = FullTextSearchHelpers.Apply(db, videoQuery, q);
        compilationQuery = FullTextSearchHelpers.Apply(db, compilationQuery, q);

        var videoRows = videoQuery.Select(video => new VideoListEntryKey
        {
            CustomFieldEntityId = video.Id,
            CustomFieldTieKind = "video",
            CustomFieldTieId = video.Id,
            Kind = "video",
            Id = video.Id,
            Title = video.Title ?? video.FileSearchText ?? string.Empty,
            Date = video.Date,
            ProductionDate = video.ProductionDate,
            CreatedAt = video.CreatedAt,
            UpdatedAt = video.UpdatedAt,
            Duration = video.MaxDuration,
            BitRate = db.VideoFiles
                .Where(file => file.VideoId == (video.ParentVideoId ?? video.Id))
                .Max(file => (long?)file.BitRate) ?? 0L,
            Rating = userId.HasValue
                ? db.Ratings.Where(item => item.UserId == userId.Value && item.HostType == RatingHostType.Video && item.HostId == video.Id && item.Aspect == "overall").Select(item => item.Value).FirstOrDefault()
                : 0,
        });
        var compilationRows = compilationQuery.Select(group => new VideoListEntryKey
        {
            CustomFieldEntityId = null,
            CustomFieldTieKind = "compilation",
            CustomFieldTieId = group.Id,
            Kind = "compilation",
            Id = group.Id,
            Title = group.Name,
            Date = group.Date,
            ProductionDate = (DateOnly?)null,
            CreatedAt = group.CreatedAt,
            UpdatedAt = group.UpdatedAt,
            Duration = group.Duration ?? 0,
            BitRate = 0,
            Rating = userId.HasValue
                ? db.Ratings.Where(item => item.UserId == userId.Value && item.HostType == RatingHostType.Group && item.HostId == group.Id && item.Aspect == "overall").Select(item => item.Value).FirstOrDefault()
                : 0,
        });

        var combinedQuery = videoRows.Concat(compilationRows);
        var totalCount = await combinedQuery.CountAsync(ct);
        var desc = string.Equals(direction, "desc", StringComparison.OrdinalIgnoreCase);
        var orderedQuery = FilterHelpers.TryParseCustomFieldSort(sort, out _, out _)
            ? combinedQuery.ApplyProjectedCustomFieldSort(db, CustomFieldEntityTypes.Video, sort, desc)
            : ApplyVideoListEntrySorting(combinedQuery, sort, desc, seed);
        var rows = await orderedQuery.Skip((safePage - 1) * safePerPage).Take(safePerPage).ToListAsync(ct);

        var videoIds = rows.Where(row => row.Kind == "video").Select(row => row.Id).ToArray();
        var groupIds = rows.Where(row => row.Kind == "compilation").Select(row => row.Id).ToArray();

        var videoLookup = videoIds.Length == 0
            ? new Dictionary<int, Video>()
            : await db.Videos
                .Include(video => video.Studio)
                .Include(video => video.ParentVideo).ThenInclude(parent => parent!.Files)
                .Include(video => video.ChildVideos)
                .Include(video => video.Urls)
                .Include(video => video.VideoTags).ThenInclude(videoTag => videoTag.Tag).ThenInclude(tag => tag!.TagGroup)
                .Include(video => video.VideoPerformers).ThenInclude(videoPerformer => videoPerformer.Performer)
                .Include(video => video.VideoGalleries).ThenInclude(videoGallery => videoGallery.Gallery)
                .Include(video => video.Files)
                .Include(video => video.GroupItems).ThenInclude(item => item.Group)
                .AsSplitQuery()
                .AsNoTracking()
                .Where(video => videoIds.Contains(video.Id))
                .ToDictionaryAsync(video => video.Id, ct);

        var groupLookup = groupIds.Length == 0
            ? new Dictionary<int, Group>()
            : await db.Groups
                .Include(group => group.Studio)
                .Include(group => group.Urls)
                .Include(group => group.GroupTags).ThenInclude(groupTag => groupTag.Tag).ThenInclude(tag => tag!.TagGroup)
                .Include(group => group.GroupItems)
                .Include(group => group.SubGroupRelations)
                .Include(group => group.ContainingGroupRelations)
                .AsSplitQuery()
                .AsNoTracking()
                .Where(group => groupIds.Contains(group.Id))
                .ToDictionaryAsync(group => group.Id, ct);

        var customFieldValues = await customFields.GetValuesAsync(CustomFieldEntityTypes.Video, videoIds, ct);
        var tagIdsByVideo = await EffectiveTagDtoLoader.LoadIdsAsync(db, AffinityHostType.Video, videoIds, ct);
        var favorites = await EngagementQueryHelpers.GetCatalogFavoritesAsync(db, ct);
        var handEdited = await VideoHandEdits.LoadAsync(db, videoLookup.Values, ct);
        var entries = rows.Select(row =>
        {
            if (row.Kind == "video" && videoLookup.TryGetValue(row.Id, out var video))
            return new VideoListEntryDto("video", video.Id, ListPresenter.MapListToDto(video, favorites, GetCustomFields(customFieldValues, video.Id), tagIdsByVideo, handEdited));
            if (row.Kind == "compilation" && groupLookup.TryGetValue(row.Id, out var group))
                return new VideoListEntryDto("compilation", group.Id, Group: MapCompilationGroupToDto(group, favorites));
            return null;
        }).Where(entry => entry != null).Cast<VideoListEntryDto>().ToList();

        return Ok(new PaginatedResponse<VideoListEntryDto>(entries, totalCount, safePage, safePerPage));
    }

    /// <summary>POST-based filtered query supporting advanced criteria (JSON body).</summary>
    [HttpPost("find")]
    public async Task<IActionResult> FindPost([FromBody] VideoFilteredQueryRequest req, CancellationToken ct)
    {
        if (!FilterExpressionQuery.TryValidate(req.FilterExpression, out var expressionError))
            return BadRequest(new { message = expressionError });
        if (await ResolveExtensionLeavesAsync(req, ct) is { } failure)
            return failure;
        // Results carry the caller's own favorites and ratings and depend on what they may read, so the cache is per caller.
        var principal = principalAccessor?.Current;
        var cacheKey = $"videos_find_{principal?.Kind}:{principal?.UserId}:{principal?.TokenId}:{principal?.Username}_{JsonSerializer.Serialize(req)}";
        // Extension providers may answer differently for the same caller over time (for example by
        // the user's mode in that extension), and nothing evicts this cache when they do.
        var canCache = !RelativeDateFilterJson.ContainsRelativeRule(req)
            && (req.ObjectFilter?.ExtensionCriteria ?? []).Count == 0
            && !FilterExpressionQuery.Contains(req.FilterExpression, leaf => leaf.ExtensionCriteria is { Count: > 0 });
        if (canCache && memoryCache.TryGetValue(cacheKey, out PaginatedResponse<VideoDto>? cachedResult) && cachedResult != null)
        {
            return Ok(cachedResult);
        }
        // Taken before the query runs, so a write that commits while it runs cannot leave its result cached.
        var libraryWritten = libraryWriteSignal?.GetChangeToken();

        var findFilter = req.FindFilter ?? new FindFilter();
        var filter = req.ObjectFilter ?? new VideoFilter();
        IReadOnlyList<Video> items;
        int totalCount;
        if ((filter.ExtensionCriteria ?? []).Count == 0)
        {
            (items, totalCount) = await videoRepo.FindAsync(filter, findFilter, ct, req.FilterExpression);
        }
        else
        {
            try
            {
                var matchingIds = await ApplyExtensionCriteriaAsync(filter, findFilter, req.FilterExpression, ct);
                totalCount = matchingIds.Count;
                var page = Math.Max(1, findFilter.Page);
                var perPage = Math.Max(0, findFilter.PerPage);
                List<int> pagedIds = perPage == 0
                    ? []
                    : [.. matchingIds.Skip((page - 1) * perPage).Take(perPage)];
                if (pagedIds.Count == 0)
                {
                    items = [];
                }
                else
                {
                    // Load entities for this page only, then restore the order the filter produced.
                    var (pageItems, _) = await videoRepo.FindAsync(
                        new VideoFilter { Ids = pagedIds },
                        new FindFilter { Page = 1, PerPage = pagedIds.Count },
                        ct);
                    var order = pagedIds.Select((id, index) => (id, index)).ToDictionary(entry => entry.id, entry => entry.index);
                    items = [.. pageItems.OrderBy(video => order.GetValueOrDefault(video.Id, int.MaxValue))];
                }
            }
            catch (Exception ex) when (ExtensionFilterProblem(ex) is { } problem)
            {
                return problem;
            }
        }

        var dtos = await ListPresenter.MapAsync(items, ct);
        var result = new PaginatedResponse<VideoDto>(dtos, totalCount, findFilter.Page, findFilter.PerPage);

        if (canCache)
        {
            // The cache only absorbs a burst of identical reads; a write committed through the context ends it,
            // so a list refreshed after a save reflects the save. Raw SQL writes still wait out the second.
            var entryOptions = new MemoryCacheEntryOptions { AbsoluteExpirationRelativeToNow = TimeSpan.FromSeconds(1) };
            if (libraryWritten != null)
                entryOptions.AddExpirationToken(libraryWritten);
            memoryCache.Set(cacheKey, result, entryOptions);
        }
        return Ok(result);
    }

    [HttpPost("aggregate")]
    public async Task<ActionResult<VideoAggregate>> Aggregate([FromBody] VideoFilteredQueryRequest req, CancellationToken ct)
    {
        if (!FilterExpressionQuery.TryValidate(req.FilterExpression, out var expressionError))
            return BadRequest(new { message = expressionError });
        if (await ResolveExtensionLeavesAsync(req, ct) is { } failure)
            return failure;

        var filter = req.ObjectFilter;
        if ((filter?.ExtensionCriteria ?? []).Count == 0)
            return Ok(await videoRepo.AggregateAsync(filter, req.FindFilter, ct, req.FilterExpression));

        // Totals have to cover exactly the rows the list shows, so aggregate over the matching ids only.
        try
        {
            var matchingIds = await ApplyExtensionCriteriaAsync(filter!, req.FindFilter ?? new FindFilter(), req.FilterExpression, ct);
            return Ok(await videoRepo.AggregateAsync(new VideoFilter { Ids = [.. matchingIds] }, req.FindFilter, ct));
        }
        catch (Exception ex) when (ExtensionFilterProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    /// <summary>
    /// The ids of the videos a /find request matches, in its order, without loading them: the same object
    /// filter, expression, search and extension criteria as the list, for a client that derives its own view
    /// from the matching set, such as selecting every match. The whole library is one projection query, so
    /// there is no cap; only a request with extension criteria is bounded, by the candidate limit those
    /// providers are handed.
    /// </summary>
    [HttpPost("find-ids")]
    public async Task<ActionResult<VideoIdsDto>> FindIds([FromBody] VideoFilteredQueryRequest req, CancellationToken ct)
    {
        if (!FilterExpressionQuery.TryValidate(req.FilterExpression, out var expressionError))
            return BadRequest(new { message = expressionError });
        if (await ResolveExtensionLeavesAsync(req, ct) is { } failure)
            return failure;

        var filter = req.ObjectFilter ?? new VideoFilter();
        var findFilter = req.FindFilter ?? new FindFilter();
        IReadOnlyList<int> ids;
        if ((filter.ExtensionCriteria ?? []).Count == 0)
        {
            ids = await videoRepo.FindIdsAsync(filter, findFilter, int.MaxValue, ct, req.FilterExpression);
        }
        else
        {
            try
            {
                ids = await ApplyExtensionCriteriaAsync(filter, findFilter, req.FilterExpression, ct);
            }
            catch (Exception ex) when (ExtensionFilterProblem(ex) is { } problem)
            {
                return problem;
            }
        }
        return Ok(new VideoIdsDto(ids));
    }

    private async Task<ObjectResult?> ResolveExtensionLeavesAsync(VideoFilteredQueryRequest req, CancellationToken ct)
    {
        try
        {
            foreach (var (leaf, candidates) in FilterExpressionQuery.ExtensionBranches(req.FilterExpression, f => f.ExtensionCriteria is { Count: > 0 }))
            {
                leaf.ExtensionMatchIds = null;
                leaf.ExtensionMatchIds = [.. await ApplyExtensionCriteriaAsync(
                    req.ObjectFilter ?? new VideoFilter(), req.FindFilter ?? new FindFilter(), candidates, ct, leaf.ExtensionCriteria)];
            }
            return null;
        }
        catch (Exception ex) when (ExtensionFilterProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    private ObjectResult? ExtensionFilterProblem(Exception ex) => ex switch
    {
        ExtensionEntityFilterValidationException => UnprocessableEntity(new ProblemDetails { Title = "Invalid extension filter.", Detail = ex.Message }),
        ExtensionEntityFilterLimitException => UnprocessableEntity(new ProblemDetails { Title = "Extension filter limit exceeded.", Detail = ex.Message }),
        ExtensionEntityFilterProviderException => StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails { Title = "Extension filter provider unavailable.", Detail = ex.Message }),
        InvalidOperationException => StatusCode(StatusCodes.Status503ServiceUnavailable, new ProblemDetails { Title = "Extension filtering is unavailable.", Detail = ex.Message }),
        _ => null,
    };

    /// <summary>
    /// Runs the core query first, then hands the authorized candidate ids to the owning extensions. The
    /// candidate cap keeps one query from walking the whole library through an extension provider.
    /// </summary>
    private async Task<IReadOnlyList<int>> ApplyExtensionCriteriaAsync(
        VideoFilter filter,
        FindFilter findFilter,
        FilterExpression<VideoFilter>? filterExpression,
        CancellationToken ct,
        IReadOnlyList<ExtensionFilterCriterion>? criteria = null)
    {
        if (extensionFilters is null || principalAccessor?.Current is null)
            throw new InvalidOperationException("Extension filtering is unavailable.");

        var candidateFindFilter = new FindFilter
        {
            Q = findFilter.Q,
            Page = 1,
            PerPage = ExtensionFilterCandidateLimit + 1,
            Sort = findFilter.Sort,
            Direction = findFilter.Direction,
            Sorts = findFilter.Sorts,
            Seed = findFilter.Seed,
        };
        var candidateIds = await videoRepo.FindIdsAsync(
            filter, candidateFindFilter, ExtensionFilterCandidateLimit + 1, ct, filterExpression);
        if (candidateIds.Count > ExtensionFilterCandidateLimit)
            throw new ExtensionEntityFilterLimitException($"Extension filtering supports at most {ExtensionFilterCandidateLimit:N0} videos per query. Narrow the other filters first.");

        var authorizedQuery = await ReadScopeListOptimization.ApplyAsync<Video>(db, EntityKinds.Video, Permissions.VideosRead, ct);
        var authorizedIds = await authorizedQuery
            .AsNoTracking()
            .Where(video => candidateIds.Contains(video.Id))
            .Select(video => video.Id)
            .ToHashSetAsync(ct);

        return await extensionFilters.ApplyAsync(
            "videos",
            criteria ?? filter.ExtensionCriteria,
            [.. candidateIds.Where(authorizedIds.Contains)],
            principalAccessor.Current,
            ct);
    }

    [HttpGet("{id:int}")]
    [AllowShareLinkAccess]
    [OutputCache(PolicyName = "ShortCache")]
    public async Task<ActionResult<VideoDto>> GetById(int id, CancellationToken ct)
    {
        var video = await videoRepo.GetByIdWithRelationsAsync(id, ct);
        if (video == null) return NotFound();
        var engagement = (await engagementService.GetVideoSnapshotsAsync([id], ct)).GetValueOrDefault(id);
        return Ok((await ListPresenter.AttachHealthAsync([await MapToDtoWithProvenanceAsync(video, engagement, HasUserScopedEngagement, ct)], ct))[0]);
    }

    [HttpPost]
    [RequiresPermission(Permissions.VideosWrite)]
    [RequiresEntityAccess(EntityKinds.Gallery, Permissions.GalleriesRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "GalleryIds", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    [RequiresEntityAccess(EntityKinds.Group, Permissions.GroupsRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "Groups.GroupId", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    public async Task<ActionResult<VideoDto>> Create([FromBody] VideoCreateDto dto, CancellationToken ct)
    {
        var groupError = await DynamicGroupItemGuard.ValidateAsync(db, dto.Groups?.Select(group => group.GroupId), [], ct);
        if (groupError != null)
        {
            ModelState.AddModelError(nameof(dto.Groups), groupError);
            return ValidationProblem(ModelState);
        }

        Video? parentVideo = null;
        if (dto.ParentVideoId.HasValue)
        {
            var parentResolution = await ResolveSubVideoParentAsync(dto.ParentVideoId.Value, dto.ClipStartSec, dto.ClipEndSec, ct);
            if (parentResolution.Error is not null)
                return BadRequest(parentResolution.Error);

            parentVideo = parentResolution.ParentVideo;
            dto = dto with { ClipStartSec = parentResolution.ClipStartSec, ClipEndSec = parentResolution.ClipEndSec };
        }

        var parsedDate = PartialDate.Parse(dto.Date);
        var parsedProductionDate = PartialDate.Parse(dto.ProductionDate);
        var video = new Video
        {
            Title = dto.Title, Code = dto.Code, Details = dto.Details, Director = dto.Director,
            Date = parsedDate.Value ?? parentVideo?.Date,
            DatePrecision = parsedDate.Value.HasValue ? parsedDate.Precision : parentVideo?.DatePrecision ?? DatePrecision.Day,
            ProductionDate = parsedProductionDate.Value ?? parentVideo?.ProductionDate,
            ProductionDatePrecision = parsedProductionDate.Value.HasValue ? parsedProductionDate.Precision : parentVideo?.ProductionDatePrecision ?? DatePrecision.Day,
            Organized = dto.Organized, IsVr = dto.IsVr, StudioId = dto.StudioId ?? parentVideo?.StudioId,
            Captions = dto.Captions,
            ParentVideoId = parentVideo?.Id, ClipStartSec = dto.ClipStartSec, ClipEndSec = dto.ClipEndSec,
        };
        if (parentVideo is not null)
        {
            video.Captions ??= parentVideo.Captions;
            ApplySubVideoFileMetrics(video, parentVideo);
        }
        if (dto.Urls?.Count > 0)
            video.Urls = dto.Urls.Select(u => new VideoUrl { Url = u }).ToList();
        if (dto.TagIds?.Count > 0)
            video.VideoTags = dto.TagIds.Select(id => new VideoTag { TagId = id }).ToList();
        if (dto.PerformerIds?.Count > 0)
            video.VideoPerformers = dto.PerformerIds.Distinct().Select(id => new VideoPerformer { PerformerId = id }).ToList();
        if (dto.GalleryIds?.Count > 0)
            video.VideoGalleries = dto.GalleryIds.Select(id => new VideoGallery { GalleryId = id }).ToList();
        if (dto.Groups?.Count > 0)
            video.GroupItems = dto.Groups.Select(group => new GroupItem
            {
                GroupId = group.GroupId,
                OrderIndex = group.VideoIndex,
                Kind = GroupItemKind.Video,
            }).ToList();
        if (dto.RemoteIds?.Count > 0)
            video.RemoteIds = NormalizeRemoteIds(dto.RemoteIds).Select(remoteId => new VideoRemoteId { Endpoint = remoteId.Endpoint, RemoteId = remoteId.RemoteId }).ToList();

        video = await videoRepo.AddAsync(video, ct);
        if (dto.CustomFields != null)
            await customFields.SaveValuesAsync(CustomFieldEntityTypes.Video, video.Id, dto.CustomFields, ct);
        if (dto.TagIds?.Count > 0 && tagProvenanceService != null)
        {
            await tagProvenanceService.SyncTagSetAsync(AffinityHostType.Video, video.Id, [], dto.TagIds, cancellationToken: ct);
            await db.SaveChangesAsync(ct);
        }
        var copied = VideoHandEdits.Snapshot.Empty;
        if (dto.ParentVideoId is { } copiedId)
        {
            // What a sub-video takes over was not entered for it: the client copies the video it was made from,
            // and the date and studio left out of the request come from the root video.
            copied = VideoHandEdits.CopiedFrom(await db.Videos.AsNoTracking().SingleAsync(item => item.Id == copiedId, ct), video);
            var values = VideoHandEdits.Capture(video);
            if (dto.Date == null) copied = copied with { Date = values.Date };
            if (dto.ProductionDate == null) copied = copied with { ProductionDate = values.ProductionDate };
            if (dto.StudioId == null) copied = copied with { StudioId = values.StudioId };
        }
        await VideoHandEdits.RecordAsync(db, [(copied, video)], dto.GeneratedFields, ct);
        await db.SaveChangesAsync(ct);
        if (dto.Rating.HasValue)
            await engagementService.SetVideoRatingAsync(video.Id, dto.Rating, cancellationToken: ct);

        var result = await videoRepo.GetByIdWithRelationsAsync(video.Id, ct);
        var engagement = (await engagementService.GetVideoSnapshotsAsync([video.Id], ct)).GetValueOrDefault(video.Id);
        return CreatedAtAction(nameof(GetById), new { id = video.Id }, await MapToDtoWithProvenanceAsync(result!, engagement, HasUserScopedEngagement, ct));
    }

    [HttpPost("from-file")]
    [RequiresPermission(Permissions.VideosWrite)]
    public async Task<ActionResult<VideoDto>> CreateFromFile([FromBody] FileBackedCreateDto? dto, CancellationToken ct)
    {
        var filePath = dto?.FilePath?.Trim();
        if (string.IsNullOrWhiteSpace(filePath) || !System.IO.File.Exists(filePath))
            return BadRequest(new { error = "A valid file path is required." });

        var videoId = await scanService.ImportDownloadedVideoAsync(filePath, videoId: null, ct);
        var video = await videoRepo.GetByIdWithRelationsAsync(videoId, ct);
        if (video == null) return NotFound();

        var engagement = (await engagementService.GetVideoSnapshotsAsync([videoId], ct)).GetValueOrDefault(videoId);
        return CreatedAtAction(nameof(GetById), new { id = videoId }, await MapToDtoWithProvenanceAsync(video, engagement, HasUserScopedEngagement, ct));
    }

    [HttpPut("{id:int}")]
    [RequiresPermission(Permissions.VideosWrite)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosWrite)]
    [RequiresEntityAccess(EntityKinds.Gallery, Permissions.GalleriesRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "GalleryIds", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    [RequiresEntityAccess(EntityKinds.Group, Permissions.GroupsRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "Groups.GroupId", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    public async Task<ActionResult<VideoDto>> Update(int id, [FromBody] VideoUpdateDto dto, CancellationToken ct)
    {
        var video = await videoRepo.GetByIdWithRelationsAsync(id, ct);
        if (video == null) return NotFound();
        var groupError = await DynamicGroupItemGuard.ValidateAsync(db, dto.Groups?.Select(group => group.GroupId), [WholeVideoGroupIds(video)], ct);
        if (groupError != null)
        {
            ModelState.AddModelError(nameof(dto.Groups), groupError);
            return ValidationProblem(ModelState);
        }
        var previousTagIds = dto.TagIds != null ? video.VideoTags.Select(videoTag => videoTag.TagId).ToArray() : [];
        var clearFields = dto.ClearFields?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        var beforeEdit = VideoHandEdits.Capture(video);

        if (dto.Title != null) video.Title = string.IsNullOrWhiteSpace(dto.Title) ? null : dto.Title;
        if (dto.Code != null) video.Code = string.IsNullOrWhiteSpace(dto.Code) ? null : dto.Code;
        if (dto.Details != null) video.Details = string.IsNullOrWhiteSpace(dto.Details) ? null : dto.Details;
        if (dto.Director != null) video.Director = string.IsNullOrWhiteSpace(dto.Director) ? null : dto.Director;
        if (dto.Date != null) { var date = PartialDate.Parse(dto.Date); video.Date = date.Value; video.DatePrecision = date.Precision; }
        if (dto.ProductionDate != null) { var productionDate = PartialDate.Parse(dto.ProductionDate); video.ProductionDate = productionDate.Value; video.ProductionDatePrecision = productionDate.Precision; }
        if (dto.Organized.HasValue) video.Organized = dto.Organized.Value;
        if (dto.IsVr.HasValue) video.IsVr = dto.IsVr.Value;
        ApplyVrLayout(video, dto.Vr, clearFields.Contains("vr"));
        if (dto.StudioId.HasValue) video.StudioId = dto.StudioId;
        if (dto.Captions != null) video.Captions = string.IsNullOrWhiteSpace(dto.Captions) ? null : dto.Captions;
        if (clearFields.Contains("date")) video.Date = null;
        if (clearFields.Contains("productionDate")) video.ProductionDate = null;
        if (clearFields.Contains("studioId")) video.StudioId = null;
        if (video.ParentVideoId.HasValue && (dto.ClipStartSec.HasValue || dto.ClipEndSec.HasValue))
        {
            var parentResolution = await ResolveSubVideoParentAsync(video.ParentVideoId.Value, dto.ClipStartSec ?? video.ClipStartSec, dto.ClipEndSec ?? video.ClipEndSec, ct);
            if (parentResolution.Error is not null)
                return BadRequest(parentResolution.Error);

            video.ClipStartSec = parentResolution.ClipStartSec;
            video.ClipEndSec = parentResolution.ClipEndSec;
            ApplySubVideoFileMetrics(video, parentResolution.ParentVideo!);
        }
        else if (!video.ParentVideoId.HasValue && (dto.ClipStartSec.HasValue || dto.ClipEndSec.HasValue))
        {
            return BadRequest("Clip timing can only be changed on sub-videos.");
        }

        if (dto.Urls != null)
        {
            if (MetadataCollectionUpdater.ReplaceIfChanged(video.Urls, dto.Urls, item => item.Url, url => new VideoUrl { Url = url, VideoId = id }, StringComparer.Ordinal))
                MetadataCollectionUpdater.Touch(video);
        }
        if (dto.TagIds != null)
        {
            if (MetadataCollectionUpdater.ReplaceIfChanged(video.VideoTags, dto.TagIds, item => item.TagId, tagId => new VideoTag { TagId = tagId, VideoId = id }))
                MetadataCollectionUpdater.Touch(video);
        }
        if (dto.PerformerIds != null)
        {
            if (MetadataCollectionUpdater.ReplaceIfChanged(video.VideoPerformers, dto.PerformerIds.Distinct(), item => item.PerformerId, performerId => new VideoPerformer { PerformerId = performerId, VideoId = id }))
                MetadataCollectionUpdater.Touch(video);
        }
        if (dto.GalleryIds != null)
        {
            if (MetadataCollectionUpdater.ReplaceIfChanged(video.VideoGalleries, dto.GalleryIds, item => item.GalleryId, galleryId => new VideoGallery { GalleryId = galleryId, VideoId = id }))
                MetadataCollectionUpdater.Touch(video);
        }
        if (dto.Groups != null)
        {
            if (ReplaceWholeVideoGroupItems(video, dto.Groups))
                MetadataCollectionUpdater.Touch(video);
        }
        if (dto.RemoteIds != null)
        {
            var remoteIds = NormalizeRemoteIds(dto.RemoteIds).Select(item => (item.Endpoint, item.RemoteId));
            if (MetadataCollectionUpdater.ReplaceIfChanged(video.RemoteIds, remoteIds, item => (item.Endpoint, item.RemoteId), key => new VideoRemoteId { VideoId = id, Endpoint = key.Endpoint, RemoteId = key.RemoteId }))
                MetadataCollectionUpdater.Touch(video);
        }
        if (dto.TagIds != null && tagProvenanceService != null)
        {
            await tagProvenanceService.SyncTagSetAsync(
                AffinityHostType.Video,
                id,
                previousTagIds,
                video.VideoTags.Select(videoTag => videoTag.TagId).ToArray(),
                cancellationToken: ct);
        }

        await VideoHandEdits.RecordAsync(db, [(beforeEdit, video)], dto.GeneratedFields, ct);
        await videoRepo.UpdateAsync(video, ct);
        if (dto.CustomFields != null && await customFields.SaveValuesAsync(CustomFieldEntityTypes.Video, id, dto.CustomFields, ct))
        {
            MetadataCollectionUpdater.Touch(video);
            await videoRepo.UpdateAsync(video, ct);
        }
        if (dto.Rating.HasValue)
            await engagementService.SetVideoRatingAsync(id, dto.Rating, cancellationToken: ct);
        var updated = await videoRepo.GetByIdWithRelationsAsync(id, ct);
        var engagement = (await engagementService.GetVideoSnapshotsAsync([id], ct)).GetValueOrDefault(id);
        return Ok(await MapToDtoWithProvenanceAsync(updated!, engagement, HasUserScopedEngagement, ct));
    }

    [HttpDelete("{id:int}")]
    [RequiresPermission(Permissions.VideosDelete)]
    [RequiresPermissionWhenTrue(Permissions.VideosDeleteFile, ActionArgumentName = "deleteFile")]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosDelete, IncludeDescendants = true)]
    public async Task<IActionResult> Delete(int id, [FromQuery] bool deleteFile = false, [FromQuery] bool deleteGenerated = false, CancellationToken ct = default)
    {
        if (deleteFile && principalAccessor?.Current?.Has(Permissions.VideosDeleteFile) != true)
            return Forbid();

        if (bulkEntityDeletionService is not null)
        {
            var executionContext = new BulkDeletionExecutionContext();
            if (!await bulkEntityDeletionService.DeleteAsync(
                    BulkDeletionEntityKind.Video,
                    id,
                    executionContext,
                    deleteFile,
                    deleteGenerated,
                    ct,
                    publishEvent: false,
                    authorizationPrincipal: principalAccessor?.Current))
                return NotFound();
            if (deleteFile)
                physicalFileDeletionRecoverySignal?.Notify();
            return NoContent();
        }

        var video = await videoRepo.GetByIdWithRelationsAsync(id, ct);
        if (video == null) return NotFound();
        await DeleteVideoArtifactsAsync(video, new HashSet<int> { id }, new HashSet<string>(StringComparer.OrdinalIgnoreCase), deleteFile, deleteGenerated, ct);
        if (tagProvenanceService != null)
            await tagProvenanceService.RemoveForHostAsync(AffinityHostType.Video, id, ct);
        await customFields.DeleteValuesForEntityAsync(CustomFieldEntityTypes.Video, id, ct);
        await videoRepo.DeleteAsync(id, ct);
        return NoContent();
    }

    [HttpPost("destroy")]
    [RequiresPermission(Permissions.VideosDelete)]
    [RequiresPermissionWhenTrue(Permissions.VideosDeleteFile, ActionArgumentName = "dto", PropertyName = "DeleteFiles")]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosDelete, ActionArgumentName = "dto", PropertyName = "Ids", IncludeDescendants = true)]
    public IActionResult DestroyBatch([FromBody] BatchDeleteDto dto, CancellationToken ct)
    {
        if (dto.DeleteFiles && principalAccessor?.Current?.Has(Permissions.VideosDeleteFile) != true)
            return Forbid();

        var ids = dto.Ids.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0)
            return BadRequest("Select at least one video to delete.");

        var queued = bulkDeletionJobService!.Start(
            principalAccessor?.Current,
            BulkDeletionEntityKind.Video,
            ids,
            dto.DeleteFiles,
            dto.DeleteGenerated);
        return Accepted(queued);
    }

    private async Task DeleteVideoArtifactsAsync(Video video, IReadOnlySet<int> idsToDelete, HashSet<string> deletedPaths, bool deleteFiles, bool deleteGenerated, CancellationToken ct)
    {
        if (deleteFiles)
        {
            foreach (var file in video.Files)
            {
                var path = file.Path;
                if (string.IsNullOrWhiteSpace(path) || !deletedPaths.Add(path))
                    continue;

                var referencedByKeptVideo = await db.Set<VideoFile>()
                    .AnyAsync(videoFile => videoFile.Path == path && videoFile.VideoId.HasValue && !idsToDelete.Contains(videoFile.VideoId.Value), ct);
                if (!referencedByKeptVideo && System.IO.File.Exists(path))
                    System.IO.File.Delete(path);
            }
        }

        if (video.Files.Count > 0)
        {
            await VideoHierarchyQueries.ReleasePrimaryFilesBeforeDeletionAsync(db, [video], ct);
            db.VideoFiles.RemoveRange(video.Files);
        }

        if (deleteGenerated)
            await thumbnailService.DeleteVideoGeneratedFilesAsync(video.Id, ct);

        if (!string.IsNullOrWhiteSpace(video.ImageBlobId))
        {
            if (deleteGenerated)
                await thumbnailService.DeleteBlobGeneratedFilesAsync(video.ImageBlobId, ct);
            await blobService.DeleteBlobAsync(video.ImageBlobId, ct);
        }
    }

    [HttpGet("{id:int}/metadata-server/search")]
    public async Task<ActionResult<IReadOnlyList<MetadataServerVideoMatchDto>>> SearchMetadataServer(int id, [FromQuery] string? term, [FromQuery] string? endpoint, [FromQuery] string? strategy, CancellationToken ct)
    {
        var video = await videoRepo.GetByIdWithRelationsAsync(id, ct);
        if (video == null) return NotFound();

        if (!TryParseMetadataSearchStrategy(strategy, out var parsedStrategy))
            return BadRequest(new { message = $"Unknown metadata search strategy '{strategy}'." });

        // Every candidate comes back scored against this video, best first, including those a research
        // run would not apply: this is where a person decides what the run left alone.
        var matches = await metadataServerService.SearchVideosAsync(video, term, endpoint, parsedStrategy, ct);
        var scored = await new MatchEvidenceService(db).ScoreAsync(video, matches, ct);
        return Ok(scored.Select(candidate => candidate.Match).ToList());
    }

    /// <summary>
    /// What Research finds for the video right now, without applying or storing anything: the same
    /// candidates, grouping and confidence a run uses. With a term, a text search for those words.
    /// The endpoints, in order of preference, limit and order the servers; all configured ones otherwise.
    /// </summary>
    [HttpGet("{id:int}/research")]
    public async Task<ActionResult<VideoResearchPreviewDto>> ResearchPreview(int id, [FromQuery] string? term, [FromQuery] string[]? endpoint, CancellationToken ct)
    {
        var video = await videoRepo.GetByIdWithRelationsAsync(id, ct);
        if (video == null) return NotFound();

        var endpoints = (endpoint ?? [])
            .Select(value => value.Trim())
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var unknown = endpoints.FirstOrDefault(value => !metadataServerService.ConfiguredEndpoints.Contains(value, StringComparer.OrdinalIgnoreCase));
        if (unknown != null)
            return BadRequest(new { message = $"Configured metadata-server endpoint not found: {unknown}" });

        var order = endpoints.Count > 0 ? endpoints : metadataServerService.ConfiguredEndpoints.ToList();
        var gathered = await metadataServerService.GatherResearchCandidatesAsync(video, order, term, ct);
        var scored = await new MatchEvidenceService(db).ScoreAsync(video, gathered.Candidates, ct);
        var threshold = metadataServerService.DefaultResearchThreshold;
        var groups = ResearchPlanner.Group(
            scored,
            match => order.FindIndex(value => string.Equals(value, match.Endpoint, StringComparison.OrdinalIgnoreCase)) is var index and >= 0 ? index : int.MaxValue,
            threshold);
        return Ok(new VideoResearchPreviewDto
        {
            Threshold = threshold,
            Candidates = groups.Select(ResearchPlanner.ToDto).ToList(),
            SourceErrors = gathered.SourceErrors.ToList(),
        });
    }

    /// <summary>What the last research run found for the video; no content when it has not been researched.</summary>
    [HttpGet("{id:int}/match-result")]
    public async Task<ActionResult<VideoMatchResultDto>> GetMatchResult(int id, CancellationToken ct)
    {
        if (!await db.Videos.AsNoTracking().AnyAsync(video => video.Id == id, ct))
            return NotFound();

        var result = await new MatchEvidenceService(db).GetResultAsync(id, ct);
        return result == null ? NoContent() : Ok(result);
    }

    /// <summary>What the last research run found for each of these videos that has a stored result. Asks no server.</summary>
    [HttpPost("match-results")]
    public async Task<ActionResult<IReadOnlyList<VideoMatchResultDto>>> GetMatchResults([FromBody] VideoMatchResultsRequestDto dto, CancellationToken ct)
    {
        if (dto.VideoIds.Count > MatchResultsLimit)
            return BadRequest(new { message = $"Ask for at most {MatchResultsLimit} videos at a time." });
        return Ok(await new MatchEvidenceService(db).GetResultsAsync(dto.VideoIds, ct));
    }

    /// <summary>
    /// How many of the videos a /find request matches have each kind of stored research result. The request's
    /// own research criteria are ignored, so the counts stay put while one of them is chosen.
    /// </summary>
    [HttpPost("match-results/bins")]
    public async Task<ActionResult<IReadOnlyList<ResearchBinDto>>> GetMatchResultBins([FromBody] VideoFilteredQueryRequest req, [FromServices] IVideoResearchBins bins, CancellationToken ct)
    {
        if (!FilterExpressionQuery.TryValidate(req.FilterExpression, out var expressionError))
            return BadRequest(new { message = expressionError });
        var filter = req.ObjectFilter ?? new VideoFilter();
        filter.ResearchOutcomeCriterion = null;
        filter.ResearchConfidenceCriterion = null;
        filter.ResearchWaitingCriterion = null;
        if (await ResolveExtensionLeavesAsync(req, ct) is { } failure)
            return failure;

        if ((filter.ExtensionCriteria ?? []).Count == 0)
            return Ok(await bins.CountAsync(filter, req.FindFilter, req.FilterExpression, ct));

        try
        {
            var matchingIds = await ApplyExtensionCriteriaAsync(filter, req.FindFilter ?? new FindFilter(), req.FilterExpression, ct);
            // An empty list of ids would not narrow the filter at all.
            return Ok(matchingIds.Count == 0 ? [] : await bins.CountAsync(new VideoFilter { Ids = [.. matchingIds] }, null, null, ct));
        }
        catch (Exception ex) when (ExtensionFilterProblem(ex) is { } problem)
        {
            return problem;
        }
    }

    /// <summary>
    /// The videos a research run over a /find request would take, apart by whether they are already linked to
    /// one of the servers it would ask. Queues nothing.
    /// </summary>
    [HttpPost("research-scope")]
    public async Task<ActionResult<VideoResearchScopeDto>> GetResearchScope([FromBody] VideoResearchScopeRequestDto req, CancellationToken ct)
    {
        var filter = req.ObjectFilter ?? new VideoFilter();
        if (req.WithoutResult)
        {
            filter.ResearchOutcomeCriterion = new StringCriterion { Value = VideoMatchOutcomes.NoStoredResult };
            filter.ResearchConfidenceCriterion = null;
            filter.ResearchWaitingCriterion = null;
        }

        var found = await FindIds(new VideoFilteredQueryRequest { FindFilter = req.FindFilter, ObjectFilter = filter, FilterExpression = req.FilterExpression }, ct);
        if ((found.Result as OkObjectResult)?.Value is not VideoIdsDto matching)
            return found.Result!;

        // A link can spell its server's address differently from the configuration.
        var asked = req.Endpoints.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var spellings = (await db.Set<VideoRemoteId>().AsNoTracking().Select(link => link.Endpoint).Distinct().ToListAsync(ct))
            .Where(endpoint => asked.Contains(metadataServerService.ConfiguredEndpointFor(endpoint)))
            .ToList();
        var linked = spellings.Count == 0
            ? []
            : (await db.Set<VideoRemoteId>().AsNoTracking().Where(link => spellings.Contains(link.Endpoint)).Select(link => link.VideoId).Distinct().ToListAsync(ct)).ToHashSet();
        return Ok(new VideoResearchScopeDto
        {
            VideoIds = matching.Ids.Where(id => !linked.Contains(id)).ToList(),
            LinkedVideoIds = matching.Ids.Where(linked.Contains).ToList(),
        });
    }

    /// <summary>Marks a candidate as not a match for the video. Later research runs and searches honour it.</summary>
    [HttpPost("{id:int}/match-rejections")]
    [RequiresPermission(Permissions.VideosWrite)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosWrite)]
    public async Task<IActionResult> RejectMatch(int id, [FromBody] VideoMatchRejectionDto dto, CancellationToken ct)
    {
        var endpoint = dto.Endpoint.Trim();
        var remoteId = dto.RemoteId.Trim();
        if (endpoint.Length == 0 || remoteId.Length == 0)
            return BadRequest(new { message = "A rejection needs the candidate's endpoint and id." });
        if (!await db.Videos.AsNoTracking().AnyAsync(video => video.Id == id, ct))
            return NotFound();

        var exists = await db.VideoMatchRejections.AnyAsync(
            rejection => rejection.VideoId == id && rejection.Endpoint == endpoint && rejection.RemoteId == remoteId, ct);
        if (!exists)
        {
            db.VideoMatchRejections.Add(new VideoMatchRejection { VideoId = id, Endpoint = endpoint, RemoteId = remoteId });
            await db.SaveChangesAsync(ct);
            await new MatchEvidenceService(db).UpdateForRejectionsAsync(id, ct);
        }

        return NoContent();
    }

    /// <summary>Takes back a "not a match".</summary>
    [HttpDelete("{id:int}/match-rejections")]
    [RequiresPermission(Permissions.VideosWrite)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosWrite)]
    public async Task<IActionResult> RestoreRejectedMatch(int id, [FromQuery] string endpoint, [FromQuery] string remoteId, CancellationToken ct)
    {
        if (!await db.Videos.AsNoTracking().AnyAsync(video => video.Id == id, ct))
            return NotFound();

        var rejections = await db.VideoMatchRejections
            .Where(rejection => rejection.VideoId == id && rejection.Endpoint == endpoint && rejection.RemoteId == remoteId)
            .ToListAsync(ct);
        if (rejections.Count > 0)
        {
            db.VideoMatchRejections.RemoveRange(rejections);
            await db.SaveChangesAsync(ct);
            await new MatchEvidenceService(db).UpdateForRejectionsAsync(id, ct);
        }

        return NoContent();
    }

    // An absent strategy parses to null and leaves the service to infer one from whether a term was sent.
    internal static bool TryParseMetadataSearchStrategy(string? value, out VideoMetadataSearchStrategy? strategy)
    {
        strategy = value?.Trim().ToLowerInvariant() switch
        {
            null or "" => null,
            "remote-id-and-fingerprint-text" => VideoMetadataSearchStrategy.RemoteIdAndFingerprintThenText,
            "remote-id-fingerprint" => VideoMetadataSearchStrategy.RemoteIdFingerprint,
            "remote-id" => VideoMetadataSearchStrategy.RemoteId,
            "fingerprint" => VideoMetadataSearchStrategy.Fingerprint,
            "text" => VideoMetadataSearchStrategy.Text,
            _ => null,
        };
        return strategy != null || string.IsNullOrWhiteSpace(value);
    }

    // Fetch matches directly by this server's ids (e.g. a video's existing remote ids), so the tagger can
    // refresh/rescrape from a known remote entry without a name search.
    [HttpPost("metadata-server/find-by-ids")]
    public async Task<ActionResult<IReadOnlyList<MetadataServerVideoMatchDto>>> FindMetadataServerVideosByIds([FromBody] MetadataServerFindByIdsRequestDto dto, CancellationToken ct)
    {
        if (dto.Ids.Count == 0)
            return Ok(Array.Empty<MetadataServerVideoMatchDto>());

        var results = new List<MetadataServerVideoMatchDto>();
        foreach (var videoId in dto.Ids.Where(id => !string.IsNullOrWhiteSpace(id)).Distinct(StringComparer.OrdinalIgnoreCase))
        {
            var match = await metadataServerService.GetVideoMatchAsync(dto.Endpoint, videoId, ct);
            if (match != null)
                results.Add(match);
        }

        return Ok(results);
    }

    [HttpPost("{id:int}/metadata-server/import")]
    [RequiresPermission(Permissions.VideosWrite)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosWrite)]
    [RequiresEntityAccess(EntityKinds.Studio, Permissions.StudiosRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "Edits.StudioId", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    public async Task<ActionResult<VideoDto>> ImportFromMetadataServer(int id, [FromBody] MetadataServerVideoImportRequestDto dto, CancellationToken ct)
    {
        var video = await videoRepo.GetByIdWithRelationsAsync(id, ct);
        if (video == null) return NotFound();
        if (dto.Reviewed != null && await new MatchEvidenceService(db).FindReviewProblemAsync(id, dto, ct) is { } outdated)
            return ReviewOutdated(outdated);
        if (await VideoReviewEdits.ValidateAsync(db, dto.Edits, ct) is { } editError)
            return BadRequest(new { code = "INVALID_EDIT", message = editError });
        // Also keeps the same scene's records on other servers from filling a field the person cleared.
        dto = VideoHandEdits.Protect(dto, VideoReviewEdits.FieldsOf(dto.Edits));
        IReadOnlyList<string> importWarnings;

        // Imports run concurrently (the tagger's Apply all sends several at once), and two that need the same
        // missing studio, performer or tag both find it missing and both create it. The name constraints let
        // only one commit; the other surfaces here as a name conflict, from its commit or from a lookup that
        // saw the winner's row. Running the loser again from a clean slate finds the winner's entity and links
        // it, which is what it would have done had it started a moment later. Each attempt fetches the remote
        // again and repeats its downloads, which is the price of retrying only when a conflict occurs.
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                var imported = await metadataServerService.MergeVideoWithWarningsAsync(video, dto.Endpoint, dto.VideoId, dto, ct);
                if (!imported.Imported) return NotFound();
                // Fetching the record takes a while; a run or a rejection may have come in between.
                if (dto.Reviewed != null && await new MatchEvidenceService(db).FindReviewProblemAsync(id, dto, ct) is { } replaced)
                    return ReviewOutdated(replaced);
                await db.SaveChangesAsync(ct);
                importWarnings = imported.Warnings;

                // The same scene on other servers, as a research run would add it. The reviewed record
                // is already saved, so a failure here is reported and does not undo it.
                if (dto.SameSceneOn is { Count: > 0 })
                {
                    var warnings = importWarnings.ToList();
                    var primary = await metadataServerService.GetVideoMatchAsync(dto.Endpoint, dto.VideoId, ct);
                    if (primary == null)
                    {
                        warnings.Add("The other servers' records were not added: the applied record could not be read again.");
                    }
                    else
                    {
                        var added = await metadataServerService.ApplySameSceneRecordsAsync(db, video, primary, dto.SameSceneOn, dto, ct);
                        warnings.AddRange(added.Warnings);
                        if (added.Failure is { } failure)
                            warnings.Add($"{failure.Source}'s record was not added: {failure.Message}");
                    }
                    importWarnings = warnings;
                }

                // Links to another scene that the applied record takes the place of. The applied
                // record's own server already holds the new id.
                if (ResearchPlanner.RemoveReplacedLinks(video, dto) > 0)
                    await db.SaveChangesAsync(ct);

                // The stored Research result described the video before a person applied this record.
                var stored = await db.VideoMatchResults.FirstOrDefaultAsync(result => result.VideoId == id, ct);
                if (stored != null)
                {
                    stored.Outcome = VideoMatchOutcomes.Applied;
                    stored.RunOutcome = null;
                    stored.AppliedSource = dto.Endpoint;
                    stored.AppliedRemoteId = dto.VideoId;
                    await db.SaveChangesAsync(ct);
                }
                break;
            }
            catch (Exception exception) when (exception is EntityNameConflictException or TagNameConflictException
                && attempt < MetadataImportNameConflictAttempts)
            {
                db.ChangeTracker.Clear();
                metadataServerService.ResetTrackedIdentityState();
                video = await videoRepo.GetByIdWithRelationsAsync(id, ct);
                if (video == null) return NotFound();
            }
            catch (ReviewedRecordChangedException exception)
            {
                return Conflict(new { code = "RESEARCH_RECORD_CHANGED", message = exception.Message });
            }
            catch (EntityNameConflictException exception)
            {
                return Conflict(new { code = "RELATED_ENTITY_NAME_CONFLICT", message = exception.Message, exception.EntityType });
            }
            catch (TagNameConflictException exception)
            {
                return Conflict(new { code = "TAG_NAME_CONFLICT", message = exception.Message, exception.ConflictingName });
            }
        }
        PublishVideoEvent(EventType.VideoUpdated, id);
        var updated = await videoRepo.GetByIdWithRelationsAsync(id, ct);
        return Ok((await MapToDtoWithProvenanceAsync(updated!, cancellationToken: ct)) with { ImportWarnings = importWarnings });
    }

    /// <summary>
    /// Compares a candidate cover with the one the video already carries, by perceptual hash rather
    /// than by URL, so a review can tell "the same cover again" from a real choice. Reads only.
    /// </summary>
    // Write permission, although nothing is written: the comparison fetches a URL the caller supplies
    // and reports what came back, which is not something a read-only caller should be able to ask for.
    [HttpPost("{id:int}/cover-comparison")]
    [RequiresPermission(Permissions.VideosWrite)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosWrite)]
    public async Task<ActionResult<VideoCoverComparisonDto>> CompareCover(int id, [FromBody] VideoCoverComparisonRequestDto dto, CancellationToken ct)
    {
        if (coverComparisonService == null)
            return Ok(new VideoCoverComparisonDto());
        if (!await db.Videos.AsNoTracking().AnyAsync(video => video.Id == id, ct))
            return NotFound();

        return Ok(await coverComparisonService.CompareAsync(id, dto.ImageUrl, ct));
    }

    [HttpPost("{id:int}/metadata-server/submit-fingerprints")]
    [RequiresPermission(Permissions.VideosWrite)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosWrite)]
    public async Task<IActionResult> SubmitFingerprints(int id, [FromBody] MetadataServerEndpointDto dto, CancellationToken ct)
    {
        var video = await videoRepo.GetByIdWithRelationsAsync(id, ct);
        if (video == null) return NotFound();

        await metadataServerService.SubmitFingerprintsAsync(video, dto.Endpoint, ct);
        return Ok();
    }

    [HttpPost("{id:int}/metadata-server/submit-draft")]
    [RequiresPermission(Permissions.VideosWrite)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosWrite)]
    public async Task<IActionResult> SubmitVideoDraft(int id, [FromBody] MetadataServerEndpointDto dto, CancellationToken ct)
    {
        var video = await videoRepo.GetByIdWithRelationsAsync(id, ct);
        if (video == null) return NotFound();

        var draftId = await metadataServerService.SubmitVideoDraftAsync(video, dto.Endpoint, ct);
        return Ok(new { draftId });
    }

    [HttpPost("{id:int}/cover/from-frame")]
    [RequiresPermission(Permissions.VideosWrite)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosWrite)]
    public async Task<IActionResult> SetCoverFromFrame(int id, [FromBody] GenerateScreenshotDto? dto, CancellationToken ct)
    {
        var existingVideo = await db.Videos
            .AsNoTracking()
            .Where(video => video.Id == id)
            .Select(video => new { video.ImageBlobId })
            .SingleOrDefaultAsync(ct);
        if (existingVideo == null) return NotFound();

        await thumbnailService.GenerateVideoThumbnailAsync(id, dto?.AtSeconds, ct);
        var screenshot = await streamService.GetVideoScreenshot(id, dto?.AtSeconds, ct);
        if (screenshot == null) return NotFound();

        await using var screenshotStream = screenshot.Value.stream;
        var imageBlobId = await blobService.StoreBlobAsync(screenshotStream, screenshot.Value.contentType, ct);
        int updatedRows;
        try
        {
            updatedRows = await db.Videos
                .Where(video => video.Id == id && video.ImageBlobId == existingVideo.ImageBlobId)
                .ExecuteUpdateAsync(
                    setters => setters
                        .SetProperty(video => video.ImageBlobId, imageBlobId)
                        .SetProperty(video => video.UpdatedAt, DateTime.UtcNow),
                    ct);
        }
        catch (Exception updateException)
        {
            try
            {
                await blobService.DeleteBlobAsync(imageBlobId, CancellationToken.None);
            }
            catch (Exception cleanupException)
            {
                throw new AggregateException(
                    "The cover update failed and the generated cover could not be cleaned up.",
                    updateException,
                    cleanupException);
            }

            throw;
        }

        if (updatedRows != 1)
        {
            await blobService.DeleteBlobAsync(imageBlobId, CancellationToken.None);
            return Conflict(new
            {
                message = "The video cover changed while this cover was being generated. Please try again.",
            });
        }

        if (!string.IsNullOrWhiteSpace(existingVideo.ImageBlobId))
            await blobService.DeleteBlobIfUnreferencedAsync(existingVideo.ImageBlobId, CancellationToken.None);

        PublishVideoEvent(EventType.VideoUpdated, id);
        return Ok(new { success = true });
    }

    private VideoListPresenter ListPresenter => new(db, customFields, ControllerContext.HttpContext,
        CanReadFiles, coveConfiguration, healthCheckRegistry);

    // Both text listings and extension-ranked pages use this batch projection. Preserve the
    // caller's order and permissions, including parent files, effective tags and custom fields.
    internal sealed class VideoListPresenter(
        CoveContext db, CustomFieldService customFields, HttpContext? context, bool canReadFiles,
        CoveConfiguration? coveConfiguration, Services.Health.HealthCheckRegistry? healthCheckRegistry)
    {
        internal async Task<List<VideoDto>> MapAsync(IReadOnlyList<Video> items, CancellationToken ct)
        {
            if (items.Count == 0) return [];
            var ids = items.Select(video => video.Id).ToArray();
            var tagIdsByVideo = await EffectiveTagDtoLoader.LoadIdsAsync(db, AffinityHostType.Video, ids, ct);
            var favorites = await EngagementQueryHelpers.GetCatalogFavoritesAsync(db, ct);
            var values = await customFields.GetValuesAsync(CustomFieldEntityTypes.Video, ids, ct);
            var handEdited = await VideoHandEdits.LoadAsync(db, items, ct);
            var dtos = items.Select(video => MapListToDto(video, favorites, GetCustomFields(values, video.Id), tagIdsByVideo, handEdited)).ToList();
            return await AttachHealthAsync(dtos, ct);
        }

        /// <summary>Adds the open file health issue count to list and detail responses with one grouped query.</summary>
        internal async Task<List<VideoDto>> AttachHealthAsync(List<VideoDto> dtos, CancellationToken ct)
        {
            if (dtos.Count == 0) return dtos;
            var ids = dtos.Select(dto => dto.Id).Distinct().ToArray();
            // Checks that are turned off, or set not to show on videos, do not count here.
            var hidden = Services.Health.FileHealthSettings.HiddenOnVideosCheckIds(coveConfiguration, healthCheckRegistry?.CheckIds ?? []);
            var counts = await db.FileHealthIssues.AsNoTracking()
                .Where(issue => issue.EntityKind == "video" && issue.Status == FileHealthIssueStatus.Open && ids.Contains(issue.EntityId) && !hidden.Contains(issue.CheckId))
                .GroupBy(issue => issue.EntityId)
                .Select(group => new { group.Key, Count = group.Count() })
                .ToDictionaryAsync(group => group.Key, group => group.Count, ct);
            return counts.Count == 0 ? dtos : dtos.Select(dto => counts.TryGetValue(dto.Id, out var count) ? dto with { OpenHealthIssueCount = count } : dto).ToList();
        }

        internal VideoDto MapListToDto(Video s, CatalogFavorites favorites, Dictionary<string, object>? customFieldValues = null, IReadOnlyDictionary<int, List<int>>? tagIdsByVideoId = null, IReadOnlyDictionary<int, List<string>>? handEditedFields = null) => new(
            s.Id, s.Title, s.Code, s.Details, s.Director,
            PartialDate.Format(s.Date, s.DatePrecision),
            s.Organized, s.IsVr, s.StudioId, s.Studio?.Name,
            s.Captions,
            s.Urls.Select(u => u.Url).ToList(),
            [],
            s.VideoPerformers.Where(sp => sp.Performer != null).Select(sp => sp.Performer!).OrderForDisplay().Select(performer => MapPerformerSummary(performer, favorites, null, context)).ToList(),
            EffectiveFiles(s).Select(f => new VideoFileDto(
                f.Id,
                canReadFiles ? f.Path : string.Empty,
                GetVisibleBasename(f.Path, f.Basename),
                f.Format,
                f.Width,
                f.Height,
                f.Duration,
                f.VideoCodec,
                f.AudioCodec,
                f.FrameRate,
                f.BitRate,
                f.Size,
                [],
                [])
            {
                SourceUnreadableReason = f.IsSourceKnownUnreadable ? f.SourceUnreadableReason : null,
                Probe = MapProbe(f.ProbeMetadata, includeTracks: false),
            }).ToList(),
            MapWholeVideoGroups(s),
            s.VideoGalleries.Where(sg => sg.Gallery != null).Select(sg => new GallerySummaryDto(sg.Gallery!.Id, sg.Gallery.Title, PartialDate.Format(sg.Gallery.Date, sg.Gallery.DatePrecision))).ToList(),
            s.RemoteIds.Select(remoteId => new VideoRemoteIdDto(remoteId.Endpoint, remoteId.RemoteId)).ToList(),
            customFieldValues,
            s.CreatedAt.ToString("o"), s.UpdatedAt.ToString("o"),
            ParentVideoId: s.ParentVideoId,
            ParentVideoTitle: GetVideoDisplayTitle(s.ParentVideo),
            ClipStartSec: s.ClipStartSec,
            ClipEndSec: s.ClipEndSec,
            ChildVideoCount: s.ChildVideos.Count,
            ImagePath: s.ImageBlobId != null ? EntityImageUrls.Video(context, s.Id, s.UpdatedAt, 1280) : null
        )
        {
            PrimaryFileId = s.ParentVideo?.PrimaryFileId ?? s.PrimaryFileId,
            Vr = ResolveVr(s),
            ProductionDate = PartialDate.Format(s.ProductionDate, s.ProductionDatePrecision),
            TagIds = tagIdsByVideoId?.GetValueOrDefault(s.Id) ?? [],
            HandEditedFields = handEditedFields?.GetValueOrDefault(s.Id) ?? [],
        };
    }

    private async Task<VideoDto> MapToDtoWithProvenanceAsync(Video video, UserEngagementSnapshot? engagement = null, bool preferUserSnapshot = false, CancellationToken cancellationToken = default)
    {
        var effectiveTags = await EffectiveTagDtoLoader.LoadAsync(db, AffinityHostType.Video, [video.Id], cancellationToken);
        var contextTagApplications = await LoadContextTagApplicationsAsync(video.Id, cancellationToken);
        var fieldProvenance = fieldProvenanceService == null
            ? null
            : (await fieldProvenanceService.GetForHostAsync(AffinityHostType.Video, video.Id, cancellationToken)).ToList();
        var performerCounts = await PerformerSummaryCountsLoader.LoadAsync(
            db,
            video.VideoPerformers
                .Where(videoPerformer => videoPerformer.Performer != null)
                .Select(videoPerformer => videoPerformer.Performer!.Id)
                .Distinct()
                .ToArray(),
            cancellationToken,
            principalAccessor);

        var customFieldValues = await customFields.GetValuesAsync(CustomFieldEntityTypes.Video, video.Id, cancellationToken);
        var favorites = await EngagementQueryHelpers.GetCatalogFavoritesAsync(db, cancellationToken);
        var handEdited = await VideoHandEdits.LoadAsync(db, [video], cancellationToken);
        return MapToDto(video, favorites, customFieldValues, engagement, preferUserSnapshot, effectiveTags, contextTagApplications, fieldProvenance, performerCounts)
            with { HandEditedFields = handEdited.GetValueOrDefault(video.Id) ?? [] };
    }

    internal sealed class VideoListEntryKey : CustomFieldSortProjection
    {
        public string Kind { get; set; } = string.Empty;
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public DateOnly? Date { get; set; }
        // Compilations have no production date, so they sort with the undated videos.
        public DateOnly? ProductionDate { get; set; }
        public DateTime CreatedAt { get; set; }
        public DateTime UpdatedAt { get; set; }
        public double Duration { get; set; }
        public long BitRate { get; set; }
        public int Rating { get; set; }
    }

    internal static IOrderedQueryable<VideoListEntryKey> ApplyVideoListEntrySorting(IQueryable<VideoListEntryKey> query, string? sort, bool desc, int? seed)
    {
        var randomSeed = seed ?? 0;
        var ordered = sort switch
        {
            "title" or "name" => desc
                ? query.OrderByDescending(item => NaturalSort.Key(item.Title))
                : query.OrderBy(item => NaturalSort.Key(item.Title)),
            // Undated entries count as the oldest, as in the video repository.
            "date" => query.OrderByDate(item => item.Date, desc),
            "production_date" => query.OrderByDate(item => item.ProductionDate, desc),
            "rating" => desc
                ? query.OrderBy(item => item.Rating <= 0 ? 1 : 0).ThenByDescending(item => item.Rating)
                : query.OrderBy(item => item.Rating <= 0 ? 0 : 1).ThenBy(item => item.Rating),
            "created_at" => desc
                ? query.OrderByDescending(item => item.CreatedAt)
                : query.OrderBy(item => item.CreatedAt),
            "duration" => desc
                ? query.OrderByDescending(item => item.Duration)
                : query.OrderBy(item => item.Duration),
            "bitrate" => desc
                ? query.OrderByDescending(item => item.BitRate)
                : query.OrderBy(item => item.BitRate),
            "random" => desc
                ? query.OrderByDescending(item => ((long)item.Id * 1103515245L + randomSeed + (item.Kind == "compilation" ? 7919 : 0)) % 2147483647L)
                : query.OrderBy(item => ((long)item.Id * 1103515245L + randomSeed + (item.Kind == "compilation" ? 7919 : 0)) % 2147483647L),
            _ => desc
                ? query.OrderByDescending(item => item.UpdatedAt)
                : query.OrderBy(item => item.UpdatedAt),
        };
        // Numeric IDs can overlap between videos and compilation groups.
        return desc
            ? ordered.ThenByDescending(item => item.Kind).ThenByDescending(item => item.Id)
            : ordered.ThenBy(item => item.Kind).ThenBy(item => item.Id);
    }

    private GroupDto MapCompilationGroupToDto(Group group, CatalogFavorites favorites) => new(
        group.Id, group.Name, group.Aliases, PartialDate.Format(group.Date, group.DatePrecision),
        group.StudioId, group.Studio?.Name, group.Director, group.Synopsis,
        group.Urls.Select(url => url.Url).ToList(),
        group.GroupTags.Where(groupTag => groupTag.Tag != null).Select(groupTag => TagDtoMapping.MapTagDto(groupTag.Tag!, favorites)).OrderForDisplay().ToList(),
        group.GroupItems.Where(item => item.VideoId.HasValue).Select(item => item.VideoId!.Value).Distinct().Count(),
        group.GroupItems.Count,
        true,
        group.SubGroupRelations?.Count ?? 0,
        group.ContainingGroupRelations?.Count ?? 0,
        null,
        group.CreatedAt.ToString("o"), group.UpdatedAt.ToString("o"),
        group.FrontImageBlobId != null ? EntityImageUrls.GroupFront(ControllerContext.HttpContext, group.Id, group.UpdatedAt) : GetCompilationPosterPath(group),
        group.BackImageBlobId != null ? EntityImageUrls.GroupBack(ControllerContext.HttpContext, group.Id, group.UpdatedAt) : null,
        group.Kind,
        group.QuerySourceKey,
        group.QueryJson,
        group.LastResolvedAt?.ToString("o"),
        db.SharesGroupItemCounts ? group.CachedItemCount : null,
        group.ShowInVideoLists,
        group.AllowedHostTypes,
        group.SortOrder
    );

    private string? GetCompilationPosterPath(Group group)
    {
        var firstRange = group.GroupItems
            .Where(item => item.VideoId.HasValue)
            .OrderBy(item => item.OrderIndex)
            .ThenBy(item => item.Id)
            .FirstOrDefault();

        return firstRange?.VideoId is int videoId
            ? EntityImageUrls.VideoScreenshot(ControllerContext.HttpContext, videoId, group.UpdatedAt, firstRange.StartSec)
            : null;
    }

    private static VideoFileProbeDto? MapProbe(VideoFileProbeMetadata? metadata, bool includeTracks) => metadata == null ? null : new()
    {
        ProbeVersion = metadata.ProbeVersion,
        VideoCodecTag = metadata.VideoCodecTag,
        VideoProfile = metadata.VideoProfile,
        VideoLevel = metadata.VideoLevel,
        PixelFormat = metadata.PixelFormat,
        BitDepth = metadata.BitDepth,
        ColorTransfer = metadata.ColorTransfer,
        ColorPrimaries = metadata.ColorPrimaries,
        VideoBitRate = metadata.VideoBitRate,
        FieldOrder = metadata.FieldOrder,
        IndexAtStart = metadata.IndexAtStart,
        AudioTracks = includeTracks
            ? metadata.AudioTracks?.Select(track => new VideoFileAudioTrackDto
            {
                Codec = track.Codec,
                Profile = track.Profile,
                Channels = track.Channels,
                ChannelLayout = track.ChannelLayout,
                SampleRate = track.SampleRate,
                BitRate = track.BitRate,
                Language = track.Language,
                Title = track.Title,
                IsDefault = track.IsDefault,
                IsCommentary = track.IsCommentary,
                IsDub = track.IsDub,
                IsOriginal = track.IsOriginal,
                IsHearingImpaired = track.IsHearingImpaired,
                IsVisualImpaired = track.IsVisualImpaired,
            }).ToList()
            : null,
        SubtitleTracks = includeTracks && ScanVideoProcessor.HasReliableSubtitleTracks(metadata)
            ? metadata.SubtitleTracks?.Select(track => new VideoFileSubtitleTrackDto
            {
                Codec = track.Codec,
                Language = track.Language,
                Title = track.Title,
                IsDefault = track.IsDefault,
                IsForced = track.IsForced,
                IsCommentary = track.IsCommentary,
                IsDub = track.IsDub,
                IsOriginal = track.IsOriginal,
                IsHearingImpaired = track.IsHearingImpaired,
                IsVisualImpaired = track.IsVisualImpaired,
            }).ToList()
            : null,
    };

    private VideoDto MapToDto(Video s, CatalogFavorites favorites, Dictionary<string, object>? customFieldValues = null, UserEngagementSnapshot? engagement = null, bool preferUserSnapshot = false, IReadOnlyDictionary<int, List<TagDto>>? effectiveTagsByVideoId = null, List<TagApplicationDto>? contextTagApplications = null, List<FieldProvenanceDto>? fieldProvenance = null, IReadOnlyDictionary<int, PerformerSummaryCounts>? performerCounts = null) => new(
        s.Id, s.Title, s.Code, s.Details, s.Director,
        PartialDate.Format(s.Date, s.DatePrecision),
        s.Organized, s.IsVr, s.StudioId, s.Studio?.Name,
        s.Captions,
        s.Urls.Select(u => u.Url).ToList(),
        GetEffectiveTags(s, favorites, effectiveTagsByVideoId),
        s.VideoPerformers.Where(sp => sp.Performer != null).Select(sp => sp.Performer!).OrderForDisplay().Select(performer => MapPerformerSummary(performer, favorites, performerCounts, ControllerContext.HttpContext)).ToList(),
        EffectiveFiles(s).Select(f => new VideoFileDto(
            f.Id,
            CanReadFiles ? f.Path : string.Empty,
            GetVisibleBasename(f.Path, f.Basename),
            f.Format,
            f.Width,
            f.Height,
            f.Duration,
            f.VideoCodec,
            f.AudioCodec,
            f.FrameRate,
            f.BitRate,
            f.Size,
            f.Fingerprints.Select(fp => new FingerprintDto(fp.Type, fp.Value)).ToList(),
            f.Captions.Select(c => new CaptionDto(c.Id, c.LanguageCode, c.CaptionType, c.Filename)).ToList())
        {
            SourceUnreadableReason = f.IsSourceKnownUnreadable ? f.SourceUnreadableReason : null,
            Probe = MapProbe(f.ProbeMetadata, includeTracks: true),
        }).ToList(),
        MapWholeVideoGroups(s),
        s.VideoGalleries.Where(sg => sg.Gallery != null).Select(sg => new GallerySummaryDto(sg.Gallery!.Id, sg.Gallery.Title, PartialDate.Format(sg.Gallery.Date, sg.Gallery.DatePrecision))).ToList(),
        s.RemoteIds.Select(remoteId => new VideoRemoteIdDto(remoteId.Endpoint, remoteId.RemoteId)).ToList(),
        customFieldValues,
        s.CreatedAt.ToString("o"), s.UpdatedAt.ToString("o"),
        contextTagApplications,
        fieldProvenance,
        s.ParentVideoId,
        GetVideoDisplayTitle(s.ParentVideo),
        s.ClipStartSec,
        s.ClipEndSec,
        s.ChildVideos.Count,
        ImagePath: s.ImageBlobId != null ? EntityImageUrls.Video(ControllerContext.HttpContext, s.Id, s.UpdatedAt, 1280) : null
    )
    {
        PrimaryFileId = s.ParentVideo?.PrimaryFileId ?? s.PrimaryFileId,
        Vr = ResolveVr(s),
        ProductionDate = PartialDate.Format(s.ProductionDate, s.ProductionDatePrecision),
    };

    private static List<TagDto> GetEffectiveTags(Video video, CatalogFavorites favorites, IReadOnlyDictionary<int, List<TagDto>>? effectiveTagsByVideoId)
        => effectiveTagsByVideoId != null && effectiveTagsByVideoId.TryGetValue(video.Id, out var tags)
            ? tags
            : video.VideoTags.Where(videoTag => videoTag.Tag != null).Select(videoTag => MapTagDto(videoTag.Tag!, favorites)).OrderForDisplay().ToList();

    private static PerformerSummaryDto MapPerformerSummary(Performer performer, CatalogFavorites favorites, IReadOnlyDictionary<int, PerformerSummaryCounts>? performerCounts, HttpContext? context)
    {
        var counts = performerCounts != null && performerCounts.TryGetValue(performer.Id, out var summaryCounts)
            ? summaryCounts
            : null;
        return new PerformerSummaryDto(
            performer.Id,
            performer.Name,
            performer.Disambiguation,
            performer.Gender?.ToString(),
            PartialDate.Format(performer.Birthdate, performer.BirthdatePrecision),
            favorites.IsPerformer(performer.Id),
            EntityImageUrls.PerformerOrNull(context, performer),
            counts?.VideoCount ?? performer.VideoCount,
            counts?.ImageCount ?? performer.ImageCount,
            counts?.GalleryCount ?? performer.GalleryCount,
            counts?.AudioCount ?? 0,
            counts?.TextCount ?? 0,
            performer.Country,
            PartialDate.Format(performer.DeathDate, performer.DeathDatePrecision));
    }

    /// <summary>Stores a layout, or with <paramref name="clear"/> goes back to the detected one.</summary>
    private static void ApplyVrLayout(Video video, VrDescriptorDto? layout, bool clear)
    {
        if (layout is null && !clear)
            return;
        video.VrProjection = clear ? null : layout!.Projection;
        video.VrFieldOfView = clear ? null : layout!.FieldOfView;
        video.VrStereoMode = clear ? null : layout!.StereoMode;
    }

    private static VrDescriptorDto? ResolveVr(Video video)
    {
        if (!video.IsVr)
            return null;
        var file = EffectiveFiles(video).FirstOrDefault();
        return VrDescriptorDetector.Resolve(true, video.VrProjection, video.VrFieldOfView, video.VrStereoMode, file?.Path, file?.Width ?? 0, file?.Height ?? 0);
    }

    private static IEnumerable<VideoFile> EffectiveFiles(Video video)
    {
        var primaryFileId = video.ParentVideo?.PrimaryFileId ?? video.PrimaryFileId;
        return (video.Files.Count > 0 ? video.Files : video.ParentVideo?.Files ?? Enumerable.Empty<VideoFile>())
            .OrderByDescending(file => file.Id == primaryFileId)
            .ThenBy(file => file.Id);
    }

    private static List<VideoRemoteIdDto> NormalizeRemoteIds(IEnumerable<VideoRemoteIdDto> remoteIds)
        => remoteIds
            .Select(remoteId => new VideoRemoteIdDto(remoteId.Endpoint.Trim(), remoteId.RemoteId.Trim()))
            .Where(remoteId => !string.IsNullOrWhiteSpace(remoteId.Endpoint) && !string.IsNullOrWhiteSpace(remoteId.RemoteId))
            .GroupBy(remoteId => new { Endpoint = remoteId.Endpoint.ToUpperInvariant(), RemoteId = remoteId.RemoteId.ToUpperInvariant() })
            .Select(group => group.First())
            .ToList();

    private static string? GetVideoDisplayTitle(Video? video)
        => !string.IsNullOrWhiteSpace(video?.Title)
            ? video.Title
            : video?.Files.OrderBy(file => file.Id).FirstOrDefault()?.Basename;

    private async Task<SubVideoParentResolution> ResolveSubVideoParentAsync(int parentVideoId, double? requestedStartSec, double? requestedEndSec, CancellationToken ct)
    {
        var requestedVideo = await db.Videos.AsNoTracking()
            .Include(video => video.Files)
            .FirstOrDefaultAsync(video => video.Id == parentVideoId, ct);
        if (requestedVideo is null)
            return SubVideoParentResolution.Fail("Parent video was not found.");

        var parentVideo = requestedVideo;
        while (parentVideo.ParentVideoId.HasValue)
        {
            parentVideo = await db.Videos.AsNoTracking()
                .Include(video => video.Files)
                .FirstOrDefaultAsync(video => video.Id == parentVideo.ParentVideoId.Value, ct);

            if (parentVideo is null)
                return SubVideoParentResolution.Fail("Parent video was not found.");
        }

        var sourceDuration = parentVideo.Files.SingleOrDefault(file => file.Id == parentVideo.PrimaryFileId)?.Duration ?? 0;
        if (sourceDuration <= 0)
            return SubVideoParentResolution.Fail("Parent video has no playable duration.");

        var requestedRange = GetVideoEffectiveClipRange(requestedVideo, sourceDuration);
        var startSec = NormalizeRequestedClipBoundary(requestedStartSec, requestedRange.startSec, requestedRange.endSec, isEndBoundary: false);
        var endSec = NormalizeRequestedClipBoundary(requestedEndSec, requestedRange.startSec, requestedRange.endSec, isEndBoundary: true);

        if (startSec < requestedRange.startSec || startSec >= requestedRange.endSec)
            return SubVideoParentResolution.Fail("Clip start must be within the selected parent video range.");
        if (startSec >= sourceDuration)
            return SubVideoParentResolution.Fail("Clip start must be before the end of the parent video.");
        if (endSec > requestedRange.endSec)
            return SubVideoParentResolution.Fail("Clip end must be within the selected parent video range.");
        if (endSec <= startSec)
            return SubVideoParentResolution.Fail("Clip end must be greater than clip start.");

        return new SubVideoParentResolution(parentVideo, startSec, endSec, null);
    }

    private static (double startSec, double endSec) GetVideoEffectiveClipRange(Video video, double sourceDuration)
    {
        var startSec = Math.Max(0, video.ClipStartSec ?? 0);
        var endSec = Math.Min(sourceDuration, video.ClipEndSec ?? sourceDuration);
        return endSec > startSec ? (startSec, endSec) : (startSec, sourceDuration);
    }

    private static double NormalizeRequestedClipBoundary(double? requestedSec, double rangeStartSec, double rangeEndSec, bool isEndBoundary)
    {
        var defaultValue = isEndBoundary ? rangeEndSec : rangeStartSec;
        if (!requestedSec.HasValue)
            return defaultValue;

        var value = requestedSec.Value;
        if (value >= rangeStartSec && value <= rangeEndSec)
            return value;

        var relativeRange = Math.Max(0, rangeEndSec - rangeStartSec);
        if (value >= 0 && value <= relativeRange)
            return rangeStartSec + value;

        return value;
    }

    private static void ApplySubVideoFileMetrics(Video video, Video parentVideo)
    {
        var clipStart = video.ClipStartSec ?? 0;
        var clipEnd = video.ClipEndSec ?? parentVideo.MaxDuration;
        video.FileCount = parentVideo.FileCount > 0 ? parentVideo.FileCount : parentVideo.Files.Count;
        video.MaxDuration = Math.Max(0, clipEnd - clipStart);
        video.MaxResolution = parentVideo.MaxResolution;
        video.MaxHeight = parentVideo.MaxHeight;
        video.MaxFrameRate = parentVideo.MaxFrameRate;
        video.MaxBitRate = parentVideo.MaxBitRate;
        video.MaxFileSize = parentVideo.MaxFileSize;
        video.MaxFileModTime = parentVideo.MaxFileModTime;
        video.MinPath = parentVideo.MinPath;
        video.MaxPath = parentVideo.MaxPath;
        video.FileSearchText = parentVideo.FileSearchText;
        video.HasDimensionData = parentVideo.HasDimensionData;
        video.HasLandscapeFiles = parentVideo.HasLandscapeFiles;
        video.HasPortraitFiles = parentVideo.HasPortraitFiles;
        video.HasSquareFiles = parentVideo.HasSquareFiles;
    }

    private sealed record SubVideoParentResolution(Video? ParentVideo, double ClipStartSec, double ClipEndSec, string? Error)
    {
        public static SubVideoParentResolution Fail(string error) => new(null, 0, 0, error);
    }

    private static Dictionary<string, object>? GetCustomFields(IReadOnlyDictionary<int, Dictionary<string, object>> lookup, int id)
        => lookup.TryGetValue(id, out var values) && values.Count > 0 ? values : null;

    private async Task<List<TagApplicationDto>> LoadContextTagApplicationsAsync(int videoId, CancellationToken ct)
    {
        var applications = await db.TagApplications
            .AsNoTracking()
            .Include(application => application.Tag).ThenInclude(tag => tag!.Aliases)
            .Include(application => application.Tag).ThenInclude(tag => tag!.TagGroup)
            .AsSplitQuery()
            .Where(application => application.HostType == AffinityHostType.Video
                && application.HostId == videoId
                && application.ContextType != null
                && application.ContextId != null)
            .OrderBy(application => application.ContextType)
            .ThenBy(application => application.ContextId)
            .ThenBy(application => application.Tag!.TagGroupId.HasValue ? 0 : 1)
            .ThenBy(application => application.Tag!.TagGroup != null ? application.Tag.TagGroup.SortOrder : int.MaxValue)
            .ThenBy(application => NaturalSort.Key(application.Tag!.TagGroup != null ? application.Tag.TagGroup.Name : null))
            .ThenBy(application => NaturalSort.Key(application.Tag!.SortName ?? application.Tag.Name))
            .ThenBy(application => application.TagId)
            .ToListAsync(ct);

        var favorites = await EngagementQueryHelpers.GetCatalogFavoritesAsync(db, ct);
        return applications.Select(application => TagApplicationsController.Map(application, favorites)).ToList();
    }

    private static TagDto MapTagDto(Tag tag, CatalogFavorites favorites, List<TagProvenanceDto>? provenance = null)
        => new(
            tag.Id,
            tag.Name,
            tag.Description,
            favorites.IsTag(tag.Id),
            tag.Aliases.Select(alias => alias.Alias).ToList(),
            tag.ShowAsSegment,
            tag.SegmentColorOverride,
            tag.SegmentLaneOverride,
            provenance,
            tag.Color,
            tag.TagGroupId,
            tag.TagGroup?.Name,
            tag.TagGroup?.Color,
            tag.MinOccurrenceSec,
            tag.MinOccurrencePercent,
            HasImage: tag.ImageOverrideBlobId != null || tag.ImageBlobId != null)
        {
            TagGroupSortOrder = tag.TagGroup?.SortOrder,
            SortName = tag.SortName,
        };

    // ===== Activity Tracking =====

    [HttpPost("{id:int}/play")]
    [RequiresPermission(Permissions.VideosRead)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead)]
    public async Task<IActionResult> RecordPlay(int id, CancellationToken ct)
    {
        var snapshot = await engagementService.RecordVideoPlayAsync(id, ct);
        if (snapshot == null) return NotFound();
        return NoContent();
    }

    [HttpDelete("{id:int}/play")]
    [RequiresPermission(Permissions.VideosRead)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead)]
    public async Task<IActionResult> DeletePlay(int id, CancellationToken ct)
    {
        var snapshot = await engagementService.DeleteVideoPlayAsync(id, ct);
        if (snapshot == null) return NotFound();
        return NoContent();
    }

    [HttpPost("{id:int}/play/reset")]
    [RequiresPermission(Permissions.VideosRead)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead)]
    public async Task<IActionResult> ResetPlayCount(int id, CancellationToken ct)
    {
        var snapshot = await engagementService.ResetVideoPlayAsync(id, ct);
        if (snapshot == null) return NotFound();
        return NoContent();
    }

    [HttpPost("{id:int}/like")]
    [RequiresPermission(Permissions.VideosRead)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead)]
    public async Task<ActionResult<int>> IncrementLike(int id, CancellationToken ct)
    {
        var snapshot = await engagementService.IncrementVideoLikeAsync(id, ct);
        if (snapshot == null) return NotFound();
        return Ok(snapshot.LikeCount);
    }

    [HttpPost("{id:int}/like/historical")]
    [RequiresPermission(Permissions.VideosRead)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead)]
    public async Task<ActionResult<int>> AddHistoricalLike(int id, HistoricalLikeDto request, CancellationToken ct)
    {
        var at = request.At.Kind == DateTimeKind.Unspecified
            ? DateTime.SpecifyKind(request.At, DateTimeKind.Utc)
            : request.At.ToUniversalTime();
        if (at > DateTime.UtcNow)
            return BadRequest("Historical likes must be dated in the past.");

        var snapshot = await engagementService.AddHistoricalVideoLikeAsync(id, at, ct);
        if (snapshot == null) return NotFound();
        return Ok(snapshot.LikeCount);
    }

    [HttpDelete("{id:int}/like/history")]
    [RequiresPermission(Permissions.VideosRead)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead)]
    public async Task<IActionResult> DeleteLikeFromHistory(int id, [FromQuery] DateTime at, CancellationToken ct)
    {
        var snapshot = await engagementService.DeleteLikeAtAsync(AffinityHostType.Video, id, at, ct);
        if (snapshot == null) return NotFound();
        return NoContent();
    }

    [HttpDelete("{id:int}/like")]
    [RequiresPermission(Permissions.VideosRead)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead)]
    public async Task<IActionResult> DecrementLike(int id, CancellationToken ct)
    {
        var snapshot = await engagementService.DecrementVideoLikeAsync(id, ct);
        if (snapshot == null) return NotFound();
        return NoContent();
    }

    [HttpPost("{id:int}/like/reset")]
    [RequiresPermission(Permissions.VideosRead)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead)]
    public async Task<IActionResult> ResetLike(int id, CancellationToken ct)
    {
        var snapshot = await engagementService.ResetVideoLikeAsync(id, ct);
        if (snapshot == null) return NotFound();
        return NoContent();
    }

    [HttpGet("{id:int}/history")]
    [RequiresPermission(Permissions.VideosRead)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead)]
    public async Task<ActionResult<VideoHistoryDto>> GetHistory(int id, CancellationToken ct)
    {
        var history = await engagementService.GetVideoHistoryAsync(id, ct);
        return history is null ? NotFound() : Ok(history);
    }

    [HttpPost("{id:int}/activity/reset")]
    [RequiresPermission(Permissions.VideosRead)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead)]
    public async Task<IActionResult> ResetActivity(int id, CancellationToken ct)
    {
        var snapshot = await engagementService.ResetVideoActivityAsync(id, ct);
        if (snapshot == null) return NotFound();
        return NoContent();
    }

    [HttpPost("{id:int}/rating")]
    [RequiresPermission(Permissions.VideosRead)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead)]
    public async Task<ActionResult<int?>> SetRating(int id, [FromBody] VideoRatingDto dto, CancellationToken ct)
    {
        var snapshot = await engagementService.SetVideoRatingAsync(id, dto.Value, dto.Aspect, ct);
        return snapshot is null ? NotFound() : Ok(snapshot.Rating);
    }

    [HttpGet("{id:int}/ratings")]
    [RequiresPermission(Permissions.VideosRead)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead)]
    public async Task<ActionResult<EntityRatingsDto>> GetRatings(int id, CancellationToken ct)
    {
        var ratings = await engagementService.GetRatingsByAspectAsync(AffinityHostType.Video, id, ct);
        return ratings is null ? NotFound() : Ok(new EntityRatingsDto(id, ratings));
    }

    [HttpDelete("{id:int}/rating")]
    [RequiresPermission(Permissions.VideosRead)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead)]
    public async Task<IActionResult> ClearRating(int id, [FromQuery] string aspect = "overall", CancellationToken ct = default)
    {
        var snapshot = await engagementService.SetVideoRatingAsync(id, null, aspect, ct);
        return snapshot is null ? NotFound() : NoContent();
    }

    // ===== Video Wall/Discovery =====

    [HttpGet("wall")]
    public async Task<ActionResult<List<VideoDto>>> VideoWall([FromQuery] string? q, [FromQuery] int count = 24, CancellationToken ct = default)
    {
        var query = db.Videos
            .Include(s => s.Files).ThenInclude(f => f.Fingerprints)
            .Include(s => s.VideoTags).ThenInclude(st => st.Tag).ThenInclude(tag => tag!.TagGroup)
            .Include(s => s.VideoPerformers).ThenInclude(sp => sp.Performer)
            .Include(s => s.Studio)
            .AsNoTracking();

        query = FullTextSearchHelpers.Apply(db, query, q);

        var videos = await query.OrderBy(_ => EF.Functions.Random()).Take(count).ToListAsync(ct);
        var engagement = await engagementService.GetVideoSnapshotsAsync(videos.Select(video => video.Id), ct);
        var customFieldValues = await customFields.GetValuesAsync(CustomFieldEntityTypes.Video, videos.Select(video => video.Id), ct);
        var favorites = await EngagementQueryHelpers.GetCatalogFavoritesAsync(db, ct);
        return Ok(videos.Select(video => MapToDto(video, favorites, GetCustomFields(customFieldValues, video.Id), engagement.GetValueOrDefault(video.Id), HasUserScopedEngagement)).ToList());
    }

    // ===== Bulk Operations =====

    [HttpPost("bulk")]
    [RequiresPermission(Permissions.VideosWrite)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosWrite, ActionArgumentName = "dto", PropertyName = "Ids")]
    [RequiresEntityAccess(EntityKinds.Gallery, Permissions.GalleriesRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "GalleryIds", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    [RequiresEntityAccess(EntityKinds.Group, Permissions.GroupsRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "GroupIds.GroupId", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    public async Task<IActionResult> BulkUpdate([FromBody] BulkVideoUpdateDto dto, CancellationToken ct)
    {
        // Save for Later belongs to the current user. Refuse it before anything else in the request is written.
        var bookmarkUserId = 0;
        if (dto.SaveForLater.HasValue && !BulkBookmarks.TryGetUserId(principalAccessor?.Current, AffinityHostType.Video, out bookmarkUserId))
            return Forbid();

        var videos = await db.Videos
            .Include(s => s.VideoTags)
            .Include(s => s.VideoPerformers)
            .Include(s => s.VideoGalleries)
            .Include(s => s.GroupItems)
            .Where(s => dto.Ids.Contains(s.Id))
            .ToListAsync(ct);

        // Removing is allowed: it is how a stray fixed item already stored in a dynamic group gets cleaned up.
        if (dto.GroupIds != null && dto.GroupMode is BulkUpdateMode.Add or BulkUpdateMode.Set)
        {
            var groupError = await DynamicGroupItemGuard.ValidateAsync(
                db,
                dto.GroupIds.Select(group => group.GroupId),
                videos.Select(video => (IReadOnlyCollection<int>)WholeVideoGroupIds(video)),
                ct);
            if (groupError != null)
            {
                ModelState.AddModelError(nameof(dto.GroupIds), groupError);
                return ValidationProblem(ModelState);
            }
        }

        var clearFields = dto.ClearFields?.ToHashSet(StringComparer.OrdinalIgnoreCase) ?? [];
        var customFieldChangedIds = new HashSet<int>();

        // Validate and stage custom field values before any relationship work so a rejected key leaves nothing applied.
        var customFieldClears = clearFields
            .Where(field => field.StartsWith(CustomFieldClearPrefix, StringComparison.OrdinalIgnoreCase))
            .Select(field => field[CustomFieldClearPrefix.Length..])
            .ToList();
        if (dto.CustomFields != null || customFieldClears.Count > 0)
        {
            try
            {
                customFieldChangedIds.UnionWith(await customFields.ApplyBulkValuesAsync(
                    CustomFieldEntityTypes.Video,
                    videos.Select(video => video.Id).ToList(),
                    dto.CustomFields,
                    dto.CustomFieldMode,
                    customFieldClears,
                    ct));
            }
            catch (ArgumentException ex)
            {
                return BadRequest(new { error = ex.Message });
            }
        }

        var beforeEdits = videos.Select(video => (Before: VideoHandEdits.Capture(video), Video: video)).ToList();
        foreach (var video in videos)
        {
            var previousTagIds = dto.TagIds != null ? video.VideoTags.Select(videoTag => videoTag.TagId).ToArray() : [];
            var relationshipsChanged = customFieldChangedIds.Contains(video.Id);

            if (clearFields.Contains("studioId")) video.StudioId = null;
            if (clearFields.Contains("date")) video.Date = null;
            if (clearFields.Contains("code")) video.Code = null;
            if (clearFields.Contains("director")) video.Director = null;
            if (dto.Organized.HasValue) video.Organized = dto.Organized.Value;
            if (dto.IsVr.HasValue) video.IsVr = dto.IsVr.Value;
            ApplyVrLayout(video, dto.Vr, clearFields.Contains("vr"));
            if (dto.StudioId.HasValue) video.StudioId = dto.StudioId;
            if (dto.Date != null) { var date = PartialDate.Parse(dto.Date); video.Date = date.Value; video.DatePrecision = date.Precision; }
            if (dto.Code != null) video.Code = dto.Code;
            if (dto.Director != null) video.Director = dto.Director;

            if (dto.TagIds != null)
                relationshipsChanged |= MetadataCollectionUpdater.ApplyBulkUpdate(video.VideoTags, dto.TagIds, dto.TagMode, item => item.TagId, tagId => new VideoTag { TagId = tagId, VideoId = video.Id });

            if (dto.TagIds != null && tagProvenanceService != null)
            {
                await tagProvenanceService.SyncTagSetAsync(
                    AffinityHostType.Video,
                    video.Id,
                    previousTagIds,
                    video.VideoTags.Select(videoTag => videoTag.TagId).ToArray(),
                    cancellationToken: ct);
            }

            if (dto.PerformerIds != null)
                relationshipsChanged |= MetadataCollectionUpdater.ApplyBulkUpdate(video.VideoPerformers, dto.PerformerIds, dto.PerformerMode, item => item.PerformerId, performerId => new VideoPerformer { PerformerId = performerId, VideoId = video.Id });

            if (dto.GalleryIds != null)
                relationshipsChanged |= MetadataCollectionUpdater.ApplyBulkUpdate(video.VideoGalleries, dto.GalleryIds, dto.GalleryMode, item => item.GalleryId, galleryId => new VideoGallery { GalleryId = galleryId, VideoId = video.Id });

            if (dto.GroupIds != null && dto.GroupMode == BulkUpdateMode.Set)
            {
                relationshipsChanged |= ReplaceWholeVideoGroupItems(video, dto.GroupIds);
            }
            else if (dto.GroupIds != null && dto.GroupMode == BulkUpdateMode.Add)
            {
                var existing = video.GroupItems
                    .Where(item => item.Kind == GroupItemKind.Video)
                    .Select(item => item.GroupId)
                    .ToHashSet();
                foreach (var g in dto.GroupIds.Where(g => !existing.Contains(g.GroupId)))
                {
                    video.GroupItems.Add(new GroupItem
                    {
                        GroupId = g.GroupId,
                        OrderIndex = g.VideoIndex,
                        Kind = GroupItemKind.Video,
                        VideoId = video.Id,
                    });
                    relationshipsChanged = true;
                }
            }
            else if (dto.GroupIds != null && dto.GroupMode == BulkUpdateMode.Remove)
            {
                var removeIds = dto.GroupIds.Select(g => g.GroupId).ToHashSet();
                var removedItems = video.GroupItems.Where(item => item.Kind == GroupItemKind.Video && removeIds.Contains(item.GroupId)).ToList();
                RemoveWholeVideoGroupItems(video, removedItems);
                relationshipsChanged |= removedItems.Count > 0;
            }

            if (relationshipsChanged)
                MetadataCollectionUpdater.Touch(video);
        }

        await VideoHandEdits.RecordAsync(db, beforeEdits, null, ct);
        await db.SaveChangesAsync(ct);
        if (dto.Rating.HasValue)
        {
            foreach (var video in videos)
                await engagementService.SetVideoRatingAsync(video.Id, dto.Rating, cancellationToken: ct);
        }
        if (dto.Favorite.HasValue)
        {
            foreach (var video in videos)
                await engagementService.SetFavoriteAsync(AffinityHostType.Video, video.Id, dto.Favorite.Value, ct);
        }
        if (dto.SaveForLater is bool saveForLater)
            await BulkBookmarks.SetAsync(db, bookmarkUserId, AffinityHostType.Video, videos.Select(item => item.Id), saveForLater, ct);
        return Ok(new BulkUpdateResult(videos.Select(video => video.Id).ToList()));
    }

    private const string CustomFieldClearPrefix = "customFields.";

    private static List<GroupSummaryDto> MapWholeVideoGroups(Video video)
        => video.GroupItems
            .Where(item => item.Kind == GroupItemKind.Video && item.Group != null)
            .OrderBy(item => item.OrderIndex)
            .Select(item => new GroupSummaryDto(item.Group!.Id, item.Group.Name, item.OrderIndex))
            .ToList();

    private static HashSet<int> WholeVideoGroupIds(Video video)
        => video.GroupItems.Where(item => item.Kind == GroupItemKind.Video).Select(item => item.GroupId).ToHashSet();

    private bool ReplaceWholeVideoGroupItems(Video video, IEnumerable<VideoGroupInputDto> groups)
    {
        var requested = groups.Where(group => group is { GroupId: > 0 }).Select(group => (group.GroupId, group.VideoIndex)).ToList();
        var current = video.GroupItems.Where(item => item.Kind == GroupItemKind.Video).Select(item => (item.GroupId, item.OrderIndex));
        if (current.OrderBy(item => item.GroupId).ThenBy(item => item.OrderIndex).SequenceEqual(requested.OrderBy(item => item.GroupId).ThenBy(item => item.VideoIndex)))
            return false;
        RemoveWholeVideoGroupItems(video, video.GroupItems.Where(item => item.Kind == GroupItemKind.Video).ToList());
        foreach (var group in requested)
        {
            video.GroupItems.Add(new GroupItem
            {
                GroupId = group.GroupId,
                OrderIndex = group.VideoIndex,
                Kind = GroupItemKind.Video,
                VideoId = video.Id,
            });
        }
        return true;
    }

    private void RemoveWholeVideoGroupItems(Video video, IReadOnlyCollection<GroupItem> items)
    {
        foreach (var item in items)
        {
            video.GroupItems.Remove(item);
        }

        if (items.Count > 0)
        {
            db.GroupItems.RemoveRange(items);
        }
    }

    // ===== Merge =====

    /// <summary>
    /// Tells a merge review, before anything changes, which source videos have markers or timed group items
    /// that would not follow them onto the target if their files were removed.
    /// </summary>
    [HttpPost("merge/assess")]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead, ActionArgumentName = "dto", PropertyName = "TargetId")]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosRead, ActionArgumentName = "dto", PropertyName = "SourceIds")]
    public async Task<ActionResult<IReadOnlyList<VideoMergeAssessmentDto>>> AssessMerge([FromBody] VideoMergeAssessRequestDto dto, CancellationToken ct)
    {
        var merge = videoMergeService ?? throw new InvalidOperationException("The video merge service is not registered.");
        if (!await db.Videos.AsNoTracking().AnyAsync(video => video.Id == dto.TargetId, ct))
            return NotFound("Target video not found");
        return Ok(await merge.AssessAsync(dto.TargetId, dto.SourceIds ?? [], ct));
    }

    [HttpPost("merge")]
    [RequiresPermission(Permissions.VideosWrite, Permissions.VideosDelete)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosWrite, ActionArgumentName = "dto", PropertyName = "TargetId")]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosDelete, ActionArgumentName = "dto", PropertyName = "SourceIds")]
    public async Task<ActionResult<VideoDto>> MergeVideos([FromBody] VideoMergeDto dto, CancellationToken ct)
    {
        if (dto.Metadata != null && !dto.SourceIds.Any(id => id > 0 && id != dto.TargetId))
            return BadRequest("Metadata choices require at least one distinct source video.");
        var fileHandling = dto.FileHandling?.Mode?.Trim().ToLowerInvariant() switch
        {
            null or "" or VideoMergeFileHandlingDto.AttachMode => VideoMergeFileHandling.Attach,
            VideoMergeFileHandlingDto.RemoveMode => VideoMergeFileHandling.Remove,
            _ => (VideoMergeFileHandling?)null,
        };
        if (fileHandling is null)
            return BadRequest("File handling must be \"attach\" or \"remove\".");
        var deleteFiles = dto.FileHandling?.DeleteFiles == true;
        if (deleteFiles && fileHandling == VideoMergeFileHandling.Attach)
            return BadRequest("Files can only be deleted from disk when the merged copy's files are removed.");
        if (deleteFiles && principalAccessor?.Current?.Has(Permissions.VideosDeleteFile) != true)
            return Forbid();
        if (dto.Metadata != null && authorizationService != null && principalAccessor?.Current != null)
            foreach (var id in dto.SourceIds.Append(dto.TargetId))
                if (!(await authorizationService.AuthorizeAsync(principalAccessor.Current, Permissions.VideosRead,
                    EntityRef.Of(EntityKinds.Video, id), ct)).Allowed)
                    return Forbid();

        var merge = videoMergeService ?? throw new InvalidOperationException("The video merge service is not registered.");
        var result = await merge.MergeAsync(new VideoMergePlan(dto.TargetId, dto.SourceIds, fileHandling.Value, dto.Metadata), ct);
        switch (result.Outcome)
        {
            case VideoMergeOutcome.InvalidMetadata:
                // As an object, because the UI shows only a message it can tell from a raw response body.
                return BadRequest(new { message = result.Error });
            case VideoMergeOutcome.KeptVideoNotFound:
                return NotFound("Target video not found");
            case VideoMergeOutcome.InvalidHierarchy:
                return BadRequest("A merge target cannot descend from one of its sources");
        }

        if (fileHandling == VideoMergeFileHandling.Remove && result.MergedVideoIds.Count > 0)
        {
            // The copies kept their files and now go the way any deleted video goes.
            var deletion = bulkEntityDeletionService ?? throw new InvalidOperationException("The deletion service is not registered.");
            var executionContext = new BulkDeletionExecutionContext();
            var remaining = result.MergedVideoIds.ToList();
            try
            {
                foreach (var id in result.MergedVideoIds)
                {
                    db.ChangeTracker.Clear();
                    await deletion.DeleteAsync(
                        BulkDeletionEntityKind.Video,
                        id,
                        executionContext,
                        deleteFiles,
                        dto.FileHandling?.DeleteGenerated ?? true,
                        ct,
                        authorizationPrincipal: principalAccessor?.Current);
                    remaining.Remove(id);
                }
            }
            catch (Exception ex) when (remaining.Count > 0)
            {
                // The merge itself is committed; the copies below still exist with their metadata already folded in.
                HttpContext?.RequestServices.GetService<ILogger<VideosController>>()?.LogWarning(ex,
                    "Merged videos {VideoIds} into video {TargetId} but could not delete them afterwards",
                    string.Join(",", remaining), dto.TargetId);
                throw;
            }
            finally
            {
                if (deleteFiles)
                    physicalFileDeletionRecoverySignal?.Notify();
            }
            if (result.TimelineKeptVideoIds.Count > 0)
                HttpContext?.RequestServices.GetService<ILogger<VideosController>>()?.LogInformation(
                    "Markers of videos {VideoIds} were not carried over to video {TargetId}: their files are not equivalent",
                    string.Join(",", result.TimelineKeptVideoIds), dto.TargetId);
        }

        db.ChangeTracker.Clear();
        var merged = await videoRepo.GetByIdWithRelationsAsync(dto.TargetId, ct);
        var engagement = (await engagementService.GetVideoSnapshotsAsync([dto.TargetId], ct)).GetValueOrDefault(dto.TargetId);
        return Ok(await MapToDtoWithProvenanceAsync(merged!, engagement, HasUserScopedEngagement, ct));
    }

    // ===== Generate Screenshot =====

    [HttpPost("{id:int}/generate-screenshot")]
    [RequiresPermission(Permissions.VideosWrite)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosWrite)]
    public async Task<IActionResult> GenerateScreenshot(int id, [FromBody] GenerateScreenshotDto? dto, CancellationToken ct)
    {
        if (!await db.Videos.AsNoTracking().AnyAsync(video => video.Id == id, ct))
            return NotFound();

        await thumbnailService.GenerateVideoThumbnailAsync(id, dto?.AtSeconds, ct);
        await db.Videos
            .Where(video => video.Id == id)
            .ExecuteUpdateAsync(
                setters => setters.SetProperty(video => video.UpdatedAt, DateTime.UtcNow),
                ct);
        PublishVideoEvent(EventType.VideoUpdated, id);
        return Ok(new { success = true });
    }

    // ===== Rescan =====

    [HttpPost("{id:int}/rescan")]
    [RequiresPermission(Permissions.LibraryScan)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.LibraryScan)]
    public async Task<IActionResult> Rescan(int id, CancellationToken ct)
    {
        var video = await db.Videos
            .Include(video => video.Files)
            .ThenInclude(file => file.ParentFolder)
            .FirstOrDefaultAsync(video => video.Id == id, ct);
        if (video == null) return NotFound();

        var file = video.Files.SingleOrDefault(candidate => candidate.Id == video.PrimaryFileId);
        if (file == null) return BadRequest("Video has no files");
        var filePath = FilesystemPaths.ToNativePath(file.Path);

        var jobId = scanService.StartScan(new ScanOperationOptions
        {
            Paths = [filePath],
            Rescan = true,
        });
        return Ok(new { jobId });
    }

    // ===== Assign File =====

    [HttpPost("{id:int}/assign-file")]
    [RequiresPermission(Permissions.VideosWrite)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosWrite)]
    public async Task<IActionResult> AssignFile(int id, [FromBody] VideoAssignFileDto dto, CancellationToken ct)
    {
        IActionResult result = Ok();
        int? changedPreviousOwnerId = null;
        await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
        {
            db.ChangeTracker.Clear();
            result = Ok();
            changedPreviousOwnerId = null;
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct)
                : null;
            var video = await db.Videos.SingleOrDefaultAsync(item => item.Id == id, ct);
            if (video is null) { result = NotFound("Video not found"); return; }
            var file = await db.Set<VideoFile>().SingleOrDefaultAsync(item => item.Id == dto.FileId, ct);
            if (file is null) { result = NotFound("File not found"); return; }
            if (file.VideoId == id) return;
            var previousOwnerId = file.VideoId;
            if (previousOwnerId is int ownerId)
            {
                if (authorizationService is not null)
                {
                    var decision = await authorizationService.AuthorizeAsync(principalAccessor?.Current, Permissions.VideosWrite, EntityRef.Of(EntityKinds.Video, ownerId), ct);
                    if (!decision.Allowed) { result = Forbid(); return; }
                }
                if (await db.Videos.IgnoreQueryFilters().AnyAsync(v => v.Id == ownerId && v.PrimaryFileId == file.Id, ct))
                { result = Conflict("Set another file as primary before moving this file."); return; }
            }
            file.VideoId = id;
            if (!video.PrimaryFileId.HasValue) video.PrimaryFileId = file.Id;
            await db.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            changedPreviousOwnerId = previousOwnerId;
        });
        if (changedPreviousOwnerId is int previousId && previousId != id) PublishVideoEvent(EventType.VideoUpdated, previousId);
        if (changedPreviousOwnerId.HasValue) PublishVideoEvent(EventType.VideoUpdated, id);
        return result;
    }

    [HttpPost("{id:int}/split-file")]
    [RequiresPermission(Permissions.VideosWrite)]
    [RequiresEntityAccess(EntityKinds.Video, Permissions.VideosWrite)]
    [RequiresEntityAccess(EntityKinds.Gallery, Permissions.GalleriesRead, RouteValueName = null, ActionArgumentName = "dto", PropertyName = "Metadata.GalleryIds", DeniedBehavior = EntityAccessDeniedBehavior.Forbidden)]
    public async Task<IActionResult> SplitFile(int id, [FromBody] VideoSplitFileDto dto, CancellationToken ct)
    {
        var sourceFound = false;
        var fileFound = false;
        var primarySelected = false;
        int? splitVideoId = null;
        var executionStrategy = db.Database.CreateExecutionStrategy();
        await executionStrategy.ExecuteAsync(async () =>
        {
            sourceFound = false;
            fileFound = false;
            primarySelected = false;
            splitVideoId = null;
            db.ChangeTracker.Clear();
            await using var transaction = db.Database.IsRelational()
                ? await db.Database.BeginTransactionAsync(IsolationLevel.Serializable, ct)
                : null;
            var source = await db.Videos
                .Include(video => video.VideoTags)
                .Include(video => video.VideoPerformers)
                .SingleOrDefaultAsync(video => video.Id == id, ct);
            if (source is null) return;
            sourceFound = true;
            if (source.PrimaryFileId == dto.FileId) { primarySelected = true; return; }
            var file = await db.VideoFiles.SingleOrDefaultAsync(candidate => candidate.Id == dto.FileId && candidate.VideoId == id, ct);
            if (file is null) return;
            fileFound = true;
            var split = new Video
            {
                Title = dto.Title ?? source.Title,
                Code = source.Code,
                Details = dto.Details ?? source.Details,
                Director = dto.Director ?? source.Director,
                Date = source.Date,
                DatePrecision = source.DatePrecision,
                ProductionDate = source.ProductionDate,
                ProductionDatePrecision = source.ProductionDatePrecision,
                Organized = source.Organized,
                IsVr = source.IsVr,
                StudioId = source.StudioId,
                VideoTags = source.VideoTags.Select(link => new VideoTag { TagId = link.TagId }).ToList(),
                VideoPerformers = source.VideoPerformers.Select(link => new VideoPerformer { PerformerId = link.PerformerId }).ToList(),
            };
            if (dto.Metadata is { } metadata)
            {
                var parsedDate = PartialDate.Parse(metadata.Date);
                split.Title = metadata.Title;
                split.Code = metadata.Code;
                split.Details = metadata.Details;
                split.Director = metadata.Director;
                split.Date = parsedDate.Value;
                split.DatePrecision = parsedDate.Precision;
                // The split dialog has no production date, so a separately described scene does not inherit one unseen.
                split.ProductionDate = null;
                split.Organized = false;
                split.IsVr = metadata.IsVr;
                split.StudioId = metadata.StudioId;
                split.Urls = (metadata.Urls ?? []).Select(url => new VideoUrl { Url = url }).ToList();
                split.VideoTags = (metadata.TagIds ?? []).Distinct().Select(tagId => new VideoTag { TagId = tagId }).ToList();
                split.VideoPerformers = (metadata.PerformerIds ?? []).Distinct().Select(performerId => new VideoPerformer { PerformerId = performerId }).ToList();
                split.VideoGalleries = (metadata.GalleryIds ?? []).Distinct().Select(galleryId => new VideoGallery { GalleryId = galleryId }).ToList();
            }
            db.Videos.Add(split);
            await db.SaveChangesAsync(ct);
            await VideoHandEdits.RecordAsync(db, [(VideoHandEdits.CopiedFrom(source, split), split)], null, ct);
            if (dto.Metadata?.CustomFields is { } fields)
                await customFields.SaveValuesAsync(CustomFieldEntityTypes.Video, split.Id, fields, ct);
            if (dto.Metadata?.TagIds is { Count: > 0 } tagIds && tagProvenanceService != null)
                await tagProvenanceService.SyncTagSetAsync(AffinityHostType.Video, split.Id, [], tagIds.Distinct().ToList(), cancellationToken: ct);
            file.VideoId = split.Id;
            split.PrimaryFileId = file.Id;
            await db.SaveChangesAsync(ct);
            if (transaction is not null) await transaction.CommitAsync(ct);
            splitVideoId = split.Id;
        });
        if (!sourceFound) return NotFound("Video not found");
        if (primarySelected) return Conflict("Set another file as primary before splitting this file into a separate video.");
        if (!fileFound || !splitVideoId.HasValue) return NotFound("File not found");
        PublishVideoEvent(EventType.VideoUpdated, id);
        PublishVideoEvent(EventType.VideoCreated, splitVideoId.Value);
        return Ok(new { videoId = splitVideoId.Value });
    }

    private void PublishVideoEvent(EventType type, int id)
        => eventBus.Publish(new EntityEvent(type, "Video", id));

}

public record GenerateScreenshotDto(double? AtSeconds = null);

public sealed record VideoIdsDto(IReadOnlyList<int> Ids);
