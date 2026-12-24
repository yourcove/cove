using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;
using System.Text.Json;
using System.Text.RegularExpressions;
using Microsoft.EntityFrameworkCore.Query;
using PermissionKeys = Cove.Core.Auth.Permissions;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Core.Common;
using Cove.Data.Services;

namespace Cove.Data.Repositories;

public class VideoRepository : IVideoRepository, IVideoResearchBins
{
    private readonly CoveContext _db;
    private string? _searchText;
    private VideoTextSearch? _searchPlan;
    private readonly int _folderSubqueryThreshold = FolderSubqueryThreshold;

    // Matching folders are sent as ids up to this many. Above it the filter covers so much of the library that
    // PostgreSQL also plans a subquery on the folders well, and the list itself becomes slow to send and plan.
    internal const int FolderSubqueryThreshold = 100_000;

    public VideoRepository(CoveContext db) => _db = db;

    internal VideoRepository(CoveContext db, int folderSubqueryThreshold) : this(db)
        => _folderSubqueryThreshold = folderSubqueryThreshold;

    public async Task<Video?> GetByIdAsync(int id, CancellationToken ct = default)
        => await _db.Videos.FindAsync([id], ct);

    public async Task<Video?> GetByIdWithRelationsAsync(int id, CancellationToken ct = default)
        => await _db.Videos
            .Include(s => s.Studio)
            .Include(s => s.Urls)
            .Include(s => s.VideoTags).ThenInclude(st => st.Tag).ThenInclude(tag => tag!.TagGroup)
            .Include(s => s.VideoPerformers).ThenInclude(sp => sp.Performer)
            .Include(s => s.VideoGalleries).ThenInclude(sg => sg.Gallery)
            .Include(s => s.GroupItems).ThenInclude(item => item.Group)
            .Include(s => s.ChildVideos)
            .Include(s => s.Files).ThenInclude(f => f.Fingerprints)
            .Include(s => s.Files).ThenInclude(f => f.Captions)
            .Include(s => s.Files).ThenInclude(f => f.ParentFolder)
            .Include(s => s.ParentVideo).ThenInclude(parent => parent!.Files).ThenInclude(f => f.Fingerprints)
            .Include(s => s.ParentVideo).ThenInclude(parent => parent!.Files).ThenInclude(f => f.Captions)
            .Include(s => s.ParentVideo).ThenInclude(parent => parent!.Files).ThenInclude(f => f.ParentFolder)
            .Include(s => s.RemoteIds)
            .AsSplitQuery()
            .FirstOrDefaultAsync(s => s.Id == id, ct);

    public async Task<IReadOnlyList<Video>> GetAllAsync(CancellationToken ct = default)
        => await _db.Videos.AsNoTracking().ToListAsync(ct);

    public async Task<Video> AddAsync(Video entity, CancellationToken ct = default)
    {
        _db.Videos.Add(entity);
        await _db.SaveChangesAsync(ct);
        return entity;
    }

    public async Task UpdateAsync(Video entity, CancellationToken ct = default)
    {
        if (_db.Entry(entity).State == EntityState.Detached)
        {
            throw new InvalidOperationException(
                "VideoRepository.UpdateAsync requires an entity tracked by this repository's CoveContext.");
        }

        await _db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        var entity = await _db.Videos.FindAsync([id], ct);
        if (entity != null)
        {
            _db.Videos.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }
    }

    public async Task<int> CountAsync(CancellationToken ct = default)
        => await _db.Videos.CountAsync(ct);

    public async Task<IReadOnlyList<VideoPerformer>> GetVideoPerformersAsync(IReadOnlyList<int> videoIds, CancellationToken ct = default)
        => await _db.Set<VideoPerformer>()
            .AsNoTracking()
            .Include(static vp => vp.Performer)
                .ThenInclude(static p => p!.RemoteIds)
            .Where(vp => videoIds.Contains(vp.VideoId) && vp.Performer != null)
            .ToListAsync(ct);

    internal async Task<IQueryable<Video>> BuildFilteredQueryAsync(
        VideoFilter? filter,
        FindFilter? findFilter,
        bool includeRelatedFilters = true,
        bool allowReadScopeOptimization = true,
        CancellationToken ct = default,
        FilterExpression<VideoFilter>? expression = null)
    {
        using var relativeDates = RelativeDateEvaluation.Begin();
        var currentPrincipal = _db.CurrentPrincipalForReadOptimization;
        var hasRelatedFilter = filter?.PerformerFilterCriterion != null
            || FilterExpressionQuery.Contains(expression, leaf => leaf.PerformerFilterCriterion != null);
        var readScopePlan = !allowReadScopeOptimization || hasRelatedFilter
            ? null
            : await ReadScopeListOptimization.TryBuildPlanAsync<Video>(
                _db,
                EntityKinds.Video,
                currentPrincipal?.Has(PermissionKeys.VideosRead) == true,
                currentPrincipal?.ReadGrantedEntityKinds.Contains(EntityKinds.Video) == true,
                ct);

        // Build a lightweight filter-only query (no Includes) for COUNT and filter predicates
        var filterQuery = (readScopePlan ?? new ReadScopeRootPlan<Video>(false, null)).Apply(_db.Videos.AsQueryable());
        // OR, NOT and just-one branches start here rather than from their group's input, so each one
        // names only its own conditions instead of repeating everything applied before the group.
        var expressionRoot = filterQuery;

        // With excludedFolders, a "not under" condition only adds its folder there, and the caller excludes them together.
        async Task<IQueryable<Video>> ApplyLeafAsync(IQueryable<Video> query, VideoFilter leaf, bool applyPerformerCriterion = true, List<string>? excludedFolders = null)
        {
            ExpandedHierarchyCriterion? expandedTags = null;
            if (HierarchicalCriterionExpander.RequiresExpansion(leaf.TagsCriterion))
            {
                expandedTags = await HierarchicalCriterionExpander.ExpandTagsAsync(_db, leaf.TagsCriterion!, ct);
                leaf.TagsCriterion = expandedTags.Criterion;
            }
            ExpandedHierarchyCriterion? expandedStudios = null;
            if (HierarchicalCriterionExpander.RequiresExpansion(leaf.StudiosCriterion))
            {
                expandedStudios = await HierarchicalCriterionExpander.ExpandStudiosAsync(_db, leaf.StudiosCriterion!, ct);
                leaf.StudiosCriterion = expandedStudios.Criterion;
            }
            ExpandedHierarchyCriterion? expandedPerformerTags = null;
            if (HierarchicalCriterionExpander.RequiresExpansion(leaf.PerformerTagsCriterion))
            {
                expandedPerformerTags = await HierarchicalCriterionExpander.ExpandTagsAsync(_db, leaf.PerformerTagsCriterion!, ct);
                leaf.PerformerTagsCriterion = expandedPerformerTags.Criterion;
            }

            query = ApplyFilters(query, leaf, expandedTags?.ValueGroups, expandedTags?.RequiredIdGroups, expandedStudios?.ValueGroups, expandedStudios?.RequiredIdGroups, expandedPerformerTags?.ValueGroups);
            if (leaf.PathCriterion is { Modifier: CriterionModifier.UnderPath } underPath)
                query = await WhereUnderFoldersAsync(query, [NormalizeFolderPathValue(underPath.Value)], ct);
            if (leaf.PathCriterion is { Modifier: CriterionModifier.NotUnderPath } notUnderPath)
            {
                var folder = NormalizeFolderPathValue(notUnderPath.Value);
                if (excludedFolders != null)
                    excludedFolders.Add(folder);
                else
                    query = WhereNotUnderFolderText(query, folder);
            }
            query = await GroupMembershipQuery.ApplyAsync(_db, query, leaf.GroupsCriterion, GroupMembershipQuery.Videos, ct);
            query = await RelatedFilterQuery.ApplySegmentsToVideosAsync(_db, query, leaf.SegmentFilterCriterion, ct);
            return includeRelatedFilters && applyPerformerCriterion
                ? await RelatedFilterQuery.ApplyToVideosAsync(_db, query, leaf.PerformerFilterCriterion, ct)
                : query;
        }

        async Task<IQueryable<Video>> ApplyExpressionNodeAsync(IQueryable<Video> input, FilterExpressionNode<VideoFilter> node, bool anyOfBranch = false)
            => node.Filter != null ? await ApplyLeafAsync(input, node.Filter) : await ApplyExpressionAsync(input, node.Group!, anyOfBranch);

        async Task<IQueryable<Video>> ApplyExpressionAsync(IQueryable<Video> input, FilterExpression<VideoFilter> group, bool anyOfBranch = false)
        {
            if (group.Operator == FilterExpressionOperator.And)
            {
                var distinctPerformerScope = group.DistinctRelatedMatches
                    || (group.RelatedScope?.MatchMode == RelatedScopeMatchMode.Distinct
                        && string.Equals(group.RelatedScope.FilterKey, nameof(VideoFilter.PerformerFilterCriterion), StringComparison.OrdinalIgnoreCase));
                var distinctCriteria = includeRelatedFilters && distinctPerformerScope
                    ? group.Children
                        .Where(child => child.Filter?.PerformerFilterCriterion is { Mode: RelatedFilterMode.AtLeastOne, Exclude: false })
                        .Select(child => child.Filter!.PerformerFilterCriterion!)
                        .ToArray()
                    : [];
                if (distinctCriteria.Length > 8)
                    throw new ArgumentException("Distinct related-performer groups may not contain more than 8 matching conditions.", nameof(expression));
                // Excluding several folders reads the files once for all of them.
                var excludedFolders = new List<string>();
                var current = distinctCriteria.Length > 1
                    ? await RelatedFilterQuery.ApplyDistinctVideoPerformersAsync(_db, input, distinctCriteria, ct)
                    : input;
                foreach (var child in group.Children)
                {
                    var handledDistinctCriterion = distinctCriteria.Length > 1
                        && child.Filter?.PerformerFilterCriterion is { Mode: RelatedFilterMode.AtLeastOne, Exclude: false };
                    current = child.Filter != null
                        ? await ApplyLeafAsync(current, child.Filter, !handledDistinctCriterion, excludedFolders)
                        : await ApplyExpressionAsync(current, child.Group!, anyOfBranch);
                }
                // An "any of" branch that tests only the video row is read together with the other such branches, so
                // its folders must not bring in the files.
                if (anyOfBranch && FilterExpressionQuery.TestsOnlyTheRow(current, expressionRoot))
                    return excludedFolders.Aggregate(current, WhereNotUnderFolderText);
                return await WhereNotUnderFoldersAsync(current, excludedFolders, ct);
            }
            if (group.Operator == FilterExpressionOperator.Not)
                return FilterExpressionQuery.MatchingNone(input, await ApplyExpressionNodeAsync(expressionRoot, group.Children[0]));
            var branches = new List<IQueryable<Video>>(group.Children.Count);
            // "Any of" several folders reads the files once for all of them rather than once for each folder.
            var folders = group.Operator == FilterExpressionOperator.Or ? new List<string>() : null;
            foreach (var child in group.Children)
            {
                if (folders != null && child.Filter != null && OnlyUnderFolder(child.Filter) is { } folder)
                    folders.Add(folder);
                else
                    branches.Add(await ApplyExpressionNodeAsync(expressionRoot, child, anyOfBranch: group.Operator == FilterExpressionOperator.Or));
            }
            if (folders is { Count: > 0 })
            {
                if (branches.Count == 0)
                    return await WhereUnderFoldersAsync(input, folders, ct);
                branches.Add(await WhereUnderFoldersAsync(expressionRoot, folders, ct));
            }
            return group.Operator == FilterExpressionOperator.JustOne
                ? FilterExpressionQuery.MatchingExactlyOne(input, branches)
                : FilterExpressionQuery.MatchingAny(expressionRoot, input, branches);
        }

        if (filter != null)
        {
            var excludedFolders = new List<string>();
            filterQuery = await ApplyLeafAsync(filterQuery, filter, excludedFolders: excludedFolders);
            filterQuery = await WhereNotUnderFoldersAsync(filterQuery, excludedFolders, ct);
        }
        if (!FilterExpressionQuery.TryValidate(expression, out var expressionError))
            throw new ArgumentException(expressionError, nameof(expression));
        if (expression is { Children.Count: > 0 })
            filterQuery = await ApplyExpressionAsync(filterQuery, expression);

        filterQuery = await ApplyVideoSearchAsync(filterQuery, findFilter?.Q, ct);

        return filterQuery;
    }

    public async Task<(IReadOnlyList<Video> Items, int TotalCount)> FindAsync(VideoFilter? filter, FindFilter? findFilter, CancellationToken ct = default, FilterExpression<VideoFilter>? expression = null)
    {
        var filterQuery = await BuildFilteredQueryAsync(filter, findFilter, ct: ct, expression: expression);

        // COUNT runs on the lightweight query â€” no JOINs from Includes
        var perPage = findFilter?.PerPage ?? 25;

        // Short-circuit for count-only requests (perPage <= 0)
        if (perPage <= 0)
        {
            var count = await filterQuery.CountAsync(ct);
            return (Array.Empty<Video>(), count);
        }

        var countQuery = filterQuery;

        // Sort and paginate on the lightweight query, then fetch only the IDs
        var multiSortRegistry = CreateMultiSortRegistry();
        var sortClauses = multiSortRegistry.Normalize(findFilter?.Sorts);
        var hasExplicitSort = sortClauses.Count > 0 || !string.IsNullOrWhiteSpace(findFilter?.Sort);
        var primarySortClause = sortClauses.FirstOrDefault();
        var sort = primarySortClause?.Key ?? findFilter?.Sort ?? "updated_at";
        var desc = primarySortClause?.Direction == Core.Enums.SortDirection.Desc
            || (primarySortClause == null && findFilter?.Direction == Core.Enums.SortDirection.Desc);
        filterQuery = sortClauses.Count > 1
            ? ApplyMultiSorting(filterQuery, sortClauses, multiSortRegistry)
            : ApplySorting(filterQuery, sort, desc, findFilter?.Seed);
        if (!hasExplicitSort || FullTextSearchHelpers.IsRelevanceSort(sort))
            filterQuery = await ApplyVideoRelevanceOrderingAsync(filterQuery, findFilter?.Q, ct);

        var page = findFilter?.Page ?? 1;
        List<int> pagedIds;
        int totalCount;
        if (findFilter?.SkipCount == true)
        {
            // Counting reads every match, which on a broad search costs as much as the page itself, so
            // callers holding the total skip it.
            totalCount = FindFilter.UncountedTotal;
            pagedIds = await filterQuery.Skip((page - 1) * perPage).Take(perPage).Select(s => s.Id).ToListAsync(ct);
        }
        else if (FilterExpressionQuery.HasSetOperation(expression) && _db.Database.IsRelational())
        {
            // The total rides along with the page: the window sees every match before the page is cut, so
            // an expression with OR, NOT or just-one groups is evaluated once rather than once for a COUNT
            // and again for the page. Simpler filters count cheaply and let the page stop at its limit.
            var rows = await filterQuery
                .Select(s => new { s.Id, Total = WindowCount.Total() })
                .Skip((page - 1) * perPage)
                .Take(perPage)
                .ToListAsync(ct);
            pagedIds = rows.Select(row => row.Id).ToList();
            // A page past the end has no row to carry the total.
            totalCount = rows.Count > 0
                ? checked((int)rows[0].Total)
                : page > 1 ? await countQuery.AsNoTracking().CountAsync(ct) : 0;
        }
        else
        {
            totalCount = await countQuery.AsNoTracking().CountAsync(ct);
            pagedIds = await filterQuery.Skip((page - 1) * perPage).Take(perPage).Select(s => s.Id).ToListAsync(ct);
        }

        if (pagedIds.Count == 0)
            return (Array.Empty<Video>(), totalCount);

        // Load full entities only for the paged IDs.
        // Deliberately narrower than GetByIdWithRelationsAsync: the list DTO (VideosController.MapListToDto)
        // emits empty fingerprint/caption arrays and always sources tags from EffectiveTagDtoLoader, so
        // including Files.Fingerprints or the VideoTags -> Tag -> TagGroup chain here costs two extra
        // split-query round trips per page whose rows are then discarded.
        var items = await _db.Videos
            .Include(s => s.Studio)
            .Include(s => s.Urls)
            .Include(s => s.VideoPerformers).ThenInclude(sp => sp.Performer)
            .Include(s => s.VideoGalleries).ThenInclude(sg => sg.Gallery)
            .Include(s => s.GroupItems).ThenInclude(item => item.Group)
            .Include(s => s.Files)
            .Include(s => s.ParentVideo).ThenInclude(parent => parent!.Files)
            .Include(s => s.RemoteIds)
            .AsSplitQuery()
            .Where(s => pagedIds.Contains(s.Id))
            .AsNoTracking()
            .ToListAsync(ct);

        // Restore the sort order from the paged IDs
        var orderMap = pagedIds.Select((id, idx) => (id, idx)).ToDictionary(x => x.id, x => x.idx);
        var sorted = items.OrderBy(s => orderMap.GetValueOrDefault(s.Id, int.MaxValue)).ToList();

        return (sorted, totalCount);
    }

    public async Task<IReadOnlyList<int>> FindIdsAsync(
        VideoFilter? filter,
        FindFilter? findFilter,
        int limit,
        CancellationToken ct = default,
        FilterExpression<VideoFilter>? expression = null)
    {
        if (limit <= 0)
            return [];

        // Same filtering and ordering as FindAsync, but the ids never leave the lightweight query, so a
        // membership pass over a large slice of the library costs one projection instead of N entities.
        var filterQuery = await BuildFilteredQueryAsync(filter, findFilter, ct: ct, expression: expression);
        var multiSortRegistry = CreateMultiSortRegistry();
        var sortClauses = multiSortRegistry.Normalize(findFilter?.Sorts);
        var hasExplicitSort = sortClauses.Count > 0 || !string.IsNullOrWhiteSpace(findFilter?.Sort);
        var primarySortClause = sortClauses.FirstOrDefault();
        var sort = primarySortClause?.Key ?? findFilter?.Sort ?? "updated_at";
        var desc = primarySortClause?.Direction == Core.Enums.SortDirection.Desc
            || (primarySortClause == null && findFilter?.Direction == Core.Enums.SortDirection.Desc);
        filterQuery = sortClauses.Count > 1
            ? ApplyMultiSorting(filterQuery, sortClauses, multiSortRegistry)
            : ApplySorting(filterQuery, sort, desc, findFilter?.Seed);
        if (!hasExplicitSort || FullTextSearchHelpers.IsRelevanceSort(sort))
            filterQuery = await ApplyVideoRelevanceOrderingAsync(filterQuery, findFilter?.Q, ct);

        // int.MaxValue means every match; a LIMIT clause would only make Postgres plan for a bound it never reaches.
        if (limit < int.MaxValue)
            filterQuery = filterQuery.Take(limit);

        return await filterQuery
            .AsNoTracking()
            .Select(video => video.Id)
            .ToListAsync(ct);
    }

    public async Task<VideoAggregate> AggregateAsync(VideoFilter? filter, FindFilter? findFilter, CancellationToken ct = default, FilterExpression<VideoFilter>? expression = null)
    {
        var query = await BuildFilteredQueryAsync(filter, findFilter, ct: ct, expression: expression);

        return await query.AsNoTracking()
            .GroupBy(_ => 1)
            .Select(group => new VideoAggregate(group.Count(), group.Sum(video => video.MaxDuration), group.Sum(video => video.MaxFileSize)))
            .SingleOrDefaultAsync(ct)
            ?? new VideoAggregate(0, 0, 0);
    }

    async Task<IReadOnlyList<ResearchBinDto>> IVideoResearchBins.CountAsync(
        VideoFilter? filter, FindFilter? findFilter, FilterExpression<VideoFilter>? expression, CancellationToken ct)
    {
        if (filter != null)
        {
            filter.ResearchOutcomeCriterion = null;
            filter.ResearchConfidenceCriterion = null;
            filter.ResearchWaitingCriterion = null;
        }

        var query = await BuildFilteredQueryAsync(filter, findFilter, ct: ct, expression: expression);
        var counts = await query.AsNoTracking()
            .SelectMany(
                video => _db.VideoMatchResults.Where(result => result.VideoId == video.Id).DefaultIfEmpty(),
                (video, result) => new
                {
                    Outcome = result == null ? VideoMatchOutcomes.NoStoredResult : result.Outcome,
                    From = result == null || result.BestConfidence == null ? (int?)null
                        : result.BestConfidence >= 0.95 ? 95
                        : result.BestConfidence >= 0.80 ? 80
                        : result.BestConfidence >= 0.50 ? 50
                        : 0,
                })
            .GroupBy(item => new { item.Outcome, item.From })
            .Select(group => new { group.Key.Outcome, group.Key.From, Count = group.Count() })
            .ToListAsync(ct);
        return counts.Select(item => new ResearchBinDto { Outcome = item.Outcome, FromPercent = item.From, Count = item.Count }).ToList();
    }

    private IQueryable<Video> ApplyFilters(IQueryable<Video> query, VideoFilter? filter, IReadOnlyList<int[]>? hierarchicalTagGroups = null, IReadOnlyList<int[]>? requiredTagGroups = null, IReadOnlyList<int[]>? hierarchicalStudioGroups = null, IReadOnlyList<int[]>? requiredStudioGroups = null, IReadOnlyList<int[]>? performerTagGroups = null)
    {
        if (filter == null) return query;
        var currentUserId = EngagementQueryHelpers.CurrentUserId(_db);
            if (filter.Ids?.Count > 0)
                query = query.Where(s => filter.Ids.Contains(s.Id));
            if (!string.IsNullOrEmpty(filter.Title))
                query = query.Where(s => s.Title != null && EF.Functions.ILike(s.Title, $"%{filter.Title}%"));
            if (filter.Rating.HasValue)
                query = EngagementQueryHelpers.ApplyRatingMinimum(_db, query, currentUserId, RatingHostType.Video, filter.Rating.Value);
            if (filter.Organized.HasValue)
                query = query.Where(s => s.Organized == filter.Organized.Value);
            if (filter.IsVr.HasValue)
                query = query.Where(s => s.IsVr == filter.IsVr.Value);
            if (filter.StudioId.HasValue)
                query = query.Where(s => s.StudioId == filter.StudioId.Value);
            if (filter.GroupId.HasValue)
                query = query.Where(s => s.GroupItems.Any(item => item.GroupId == filter.GroupId.Value));
            if (filter.GalleryId.HasValue)
                query = query.Where(s => s.VideoGalleries.Any(sg => sg.GalleryId == filter.GalleryId.Value));
            if (filter.TagIds?.Count > 0)
                query = ApplyVideoTagAny(query, filter.TagIds);
            if (filter.PerformerIds?.Count > 0)
                query = query.Where(s => s.PerformerIds.Any(id => filter.PerformerIds.Contains(id)));

            // Advanced criteria
            query = EngagementQueryHelpers.ApplyRatingCriterion(_db, query, currentUserId, RatingHostType.Video, filter.RatingCriterion);
            query = EngagementQueryHelpers.ApplyFavoriteCriterion(_db, query, currentUserId, AffinityHostType.Video, filter.FavoriteCriterion);
            query = EngagementQueryHelpers.ApplyAffinityIntCriterion(_db, query, currentUserId, AffinityHostType.Video, nameof(UserEntityAffinity.LikeCount), filter.LikeCounterCriterion);
            query = EngagementQueryHelpers.ApplyFavoriteCriterion(_db, query, currentUserId, AffinityHostType.Video, filter.FavoriteCriterion);
            query = EngagementQueryHelpers.ApplyAffinityIntCriterion(_db, query, currentUserId, AffinityHostType.Video, nameof(UserEntityAffinity.ViewCount), filter.PlayCountCriterion);

            if (filter.PerformerCountCriterion != null)
                query = ApplyIntCriterion(query, filter.PerformerCountCriterion, s => s.VideoPerformers.Count);

            if (filter.DurationCriterion != null)
                query = ApplyIntCriterion(query, filter.DurationCriterion, s => (int)s.MaxDuration);

            if (filter.ResolutionCriterion != null)
                query = FilterHelpers.ApplyResolution(query, filter.ResolutionCriterion, s => s.MaxResolution);

            if (filter.FrameRateCriterion != null)
                query = ApplyIntCriterion(query, filter.FrameRateCriterion, s => (int)s.MaxFrameRate);

            if (filter.BitrateInterval != null)
                query = ApplyBitrateCriterion(query, filter.BitrateInterval);

            if (filter.FileCountCriterion != null)
                query = ApplyIntCriterion(query, filter.FileCountCriterion, s => s.FileCount);

            query = FilterHelpers.ApplyLong(query, filter.FileSizeCriterion, s => s.MaxFileSize);

            query = ApplyVideoTagCriterion(query, filter.TagsCriterion, hierarchicalTagGroups, requiredTagGroups);
            query = ApplyTagDurationCriterion(query, filter.TagDurationCriterion);
            query = AiAnalysisQuery.Apply(_db, query, AiRunTargetType.Video, filter.AiAnalysisCriterion);
            query = ApplyMultiIdCriterion(query, filter.PerformersCriterion, s => s.PerformerIds);

            query = FilterHelpers.ApplyStudioCriterion(query, filter.StudiosCriterion, s => s.StudioId, hierarchicalStudioGroups, requiredStudioGroups);

            // GroupsCriterion is applied by GroupMembershipQuery, which needs the database to resolve dynamic groups.

            if (filter.OrganizedCriterion != null)
                query = query.Where(s => s.Organized == filter.OrganizedCriterion.Value);

            if (filter.IsVrCriterion != null)
                query = query.Where(s => s.IsVr == filter.IsVrCriterion.Value);

            if (filter.HasSegmentsCriterion != null)
            {
                var hasSegments = filter.HasSegmentsCriterion.Value;
                query = hasSegments
                    ? query.Where(video => _db.Segments.Any(segment =>
                        segment.HostType == SegmentHostType.Video && segment.HostId == video.Id))
                    : query.Where(video => !_db.Segments.Any(segment =>
                        segment.HostType == SegmentHostType.Video && segment.HostId == video.Id));
            }

            query = ApplyFingerprintCriterion(query, filter.FingerprintCriterion);
            query = ApplyFingerprintCriterion(query, filter.HashCriterion, "oshash");
            query = ApplyFingerprintCriterion(query, filter.ChecksumCriterion, "md5");

            if (filter.DuplicatedPhashCriterion != null)
                query = ApplyDuplicatedPhashCriterion(query, filter.DuplicatedPhashCriterion);

            if (filter.DuplicatedTitleCriterion != null)
                query = ApplyDuplicatedTitleCriterion(query, filter.DuplicatedTitleCriterion);

            if (filter.DuplicatedRemoteIdCriterion != null)
                query = ApplyDuplicatedRemoteIdCriterion(query, filter.DuplicatedRemoteIdCriterion);

            query = ApplyPathCriterion(query, filter.PathCriterion);

            query = ApplyVideoCodecCriterion(query, filter.VideoCodecCriterion);

            query = ApplyAudioCodecCriterion(query, filter.AudioCodecCriterion);

            query = FilterHelpers.ApplyDate(query, filter.DateCriterion, video => video.Date);

            query = FilterHelpers.ApplyDate(query, filter.ProductionDateCriterion, video => video.ProductionDate);

            if (filter.PerformerFavoriteCriterion != null)
                query = filter.PerformerFavoriteCriterion.Value
                    ? query.Where(s => s.VideoPerformers.Any(sp => EngagementQueryHelpers.FavoriteHostIds(_db, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Performer).Contains(sp.PerformerId)))
                    : query.Where(s => !s.VideoPerformers.Any(sp => EngagementQueryHelpers.FavoriteHostIds(_db, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Performer).Contains(sp.PerformerId)));

            query = FilterHelpers.ApplyRemoteId(query, filter.RemoteIdCriterion, filter.RemoteIdValueCriterion, video => video.RemoteIds, remoteId => remoteId.Endpoint, remoteId => remoteId.RemoteId);

            query = ApplyIntCriterion(query, filter.RemoteIdCountCriterion, s => s.RemoteIds.Count);

            query = FilterHelpers.ApplyString(query, filter.TitleCriterion, s => s.Title);

            query = FilterHelpers.ApplyString(query, filter.CodeCriterion, s => s.Code);

            query = FilterHelpers.ApplyString(query, filter.DetailsCriterion, s => s.Details);

            query = FilterHelpers.ApplyString(query, filter.DirectorCriterion, s => s.Director);

            // Tag count criterion
            if (filter.TagCountCriterion != null)
                query = ApplyEffectiveTagCountCriterion(query, filter.TagCountCriterion);

            // Resume time criterion
            if (filter.ResumeTimeCriterion != null)
                query = EngagementQueryHelpers.ApplyAffinityDoubleAsIntCriterion(_db, query, currentUserId, AffinityHostType.Video, nameof(UserEntityAffinity.LastPositionSec), filter.ResumeTimeCriterion);

            // Play duration criterion
            if (filter.PlayDurationCriterion != null)
                query = EngagementQueryHelpers.ApplyAffinityDoubleAsIntCriterion(_db, query, currentUserId, AffinityHostType.Video, nameof(UserEntityAffinity.TotalConsumedSec), filter.PlayDurationCriterion);

            // Galleries criterion
            if (filter.GalleriesCriterion != null)
                query = ApplyMultiIdCriterion(query, filter.GalleriesCriterion, s => s.VideoGalleries.Select(sg => sg.GalleryId));

            // URL criterion
            query = FilterHelpers.ApplyStringCollection(query, filter.UrlCriterion, s => s.Urls.Select(u => u.Url));

            // Timestamp criteria
            query = FilterHelpers.ApplyTimestamp(query, filter.CreatedAtCriterion, s => s.CreatedAt);
            query = FilterHelpers.ApplyTimestamp(query, filter.UpdatedAtCriterion, s => s.UpdatedAt);
            query = EngagementQueryHelpers.ApplyAffinityTimestampCriterion(_db, query, currentUserId, AffinityHostType.Video, nameof(UserEntityAffinity.LastConsumedAt), filter.LastPlayedAtCriterion);

            query = PerformerOccurrenceTagQuery.Apply(_db, query, AffinityHostType.Video, filter.PerformerTagsCriterion, GetIncludedPerformerIds(filter), performerTagGroups);

            // Performer age criterion (age at time of video based on video date and performer birthdate)
            query = ApplyPerformerAgeCriterion(query, filter.PerformerAgeCriterion);

            // Captions criterion (filter by caption content)
            query = FilterHelpers.ApplyString(query, filter.CaptionsCriterion, s => s.Captions);

            query = query.ApplyCustomFieldCriteria(_db, CustomFieldEntityTypes.Video, filter.CustomFieldCriterion, filter.CustomFieldCriteria);

            // Orientation criterion: landscape, portrait, or square based on file dimensions
            if (filter.OrientationCriterion != null)
            {
                var orientation = filter.OrientationCriterion.Value.ToLower();
                query = orientation switch
                {
                    "landscape" => query.Where(s => s.HasLandscapeFiles || s.Files.Any(file => file.Width > file.Height)),
                    "portrait" => query.Where(s => s.HasPortraitFiles || s.Files.Any(file => file.Height > file.Width)),
                    "square" => query.Where(s => s.HasSquareFiles || s.Files.Any(file => file.Width > 0 && file.Width == file.Height)),
                    _ => query,
                };
            }

            // What the last Research run found for the video.
            if (!string.IsNullOrWhiteSpace(filter.ResearchOutcomeCriterion?.Value))
            {
                var outcome = filter.ResearchOutcomeCriterion.Value;
                var matching = outcome == VideoMatchOutcomes.NoStoredResult
                    ? _db.VideoMatchResults
                    : _db.VideoMatchResults.Where(result => result.Outcome == outcome);
                // Without a stored result is the one value that is true when no row matches.
                query = (filter.ResearchOutcomeCriterion.Modifier == CriterionModifier.NotEquals) == (outcome == VideoMatchOutcomes.NoStoredResult)
                    ? query.Where(video => matching.Any(result => result.VideoId == video.Id))
                    : query.Where(video => !matching.Any(result => result.VideoId == video.Id));
            }
            if (filter.ResearchWaitingCriterion != null)
            {
                var isWaiting = filter.ResearchWaitingCriterion.Value;
                query = query.Where(video => _db.VideoMatchResults.Any(result => result.VideoId == video.Id
                    && (result.Outcome == VideoMatchOutcomes.BelowThreshold || result.Outcome == VideoMatchOutcomes.WouldApply)) == isWaiting);
            }
            if (filter.ResearchConfidenceCriterion != null)
            {
                // Asked of the video through its one result, so a video without a result has no confidence.
                query = FilterHelpers.ApplyShownPercent(
                    query,
                    filter.ResearchConfidenceCriterion,
                    video => _db.VideoMatchResults.Where(result => result.VideoId == video.Id).Select(result => result.BestConfidence).FirstOrDefault());
            }

        return query;
    }

    private async Task<VideoTextSearch?> GetSearchPlanAsync(string? search, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(search)) return null;
        if (_searchPlan == null || _searchText != search)
        {
            _searchPlan = await VideoTextSearch.CreateAsync(_db, search, ct);
            _searchText = search;
        }
        return _searchPlan;
    }

    internal async Task<IQueryable<Video>> ApplyVideoSearchAsync(IQueryable<Video> query, string? search, CancellationToken ct = default)
        => (await GetSearchPlanAsync(search, ct))?.Apply(query) ?? query;

    internal async Task<IQueryable<Video>> ApplyVideoRelevanceOrderingAsync(IQueryable<Video> query, string? search, CancellationToken ct = default)
        => (await GetSearchPlanAsync(search, ct))?.Order(query) ?? query;

    internal IQueryable<Video> ApplySorting(IQueryable<Video> query, string sort, bool desc, int? seed = null)
    {
        if (sort == "random")
            return SeededRandomOrdering.OrderBy(query, seed, video => video.Id, desc);

        return ApplySortingSwitch(query, sort, desc);
    }

    private static readonly HashSet<string> AffinityMultiSortKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "play_count", "like_counter", "last_played_at", "play_duration", "resume_time",
    };

    internal static CompoundSortRegistry<Video> CreateMultiSortRegistry()
        => new(new Dictionary<string, Action<CompoundSortQuery<Video>, bool>>(StringComparer.OrdinalIgnoreCase)
        {
            // Without a missing-title flag, like the single title sort, so both put missing titles in the same place.
            ["title"] = (compound, desc) => compound.Append(video => video.Title, desc),
            ["rating"] = (compound, desc) => compound.AppendRating(desc),
            ["play_count"] = (compound, desc) => compound.AppendAffinityInt(nameof(UserEntityAffinity.ViewCount), desc),
            ["like_counter"] = (compound, desc) => compound.AppendAffinityInt(nameof(UserEntityAffinity.LikeCount), desc),
            ["last_like_at"] = (compound, desc) => compound.AppendInteractionTimestamp(desc),
            ["last_played_at"] = (compound, desc) => compound.AppendAffinityTimestamp(nameof(UserEntityAffinity.LastConsumedAt), desc),
            ["play_duration"] = (compound, desc) => compound.AppendAffinityDouble(nameof(UserEntityAffinity.TotalConsumedSec), desc),
            ["resume_time"] = (compound, desc) => compound.AppendAffinityDouble(nameof(UserEntityAffinity.LastPositionSec), desc),
            ["date"] = (compound, desc) => compound.Append(UndatedOldestOrdering.Key<Video>(video => video.Date), desc),
            ["production_date"] = (compound, desc) => compound.Append(UndatedOldestOrdering.Key<Video>(video => video.ProductionDate), desc),
            ["organized"] = (compound, desc) => compound.Append(video => video.Organized, desc),
            ["duration"] = (compound, desc) => compound.Append(video => video.MaxDuration, desc),
            ["file_size"] = (compound, desc) => compound.Append(video => video.MaxFileSize, desc),
            ["file_mod_time"] = (compound, desc) =>
            {
                compound.Append(video => video.MaxFileModTime == null ? 1 : 0, false);
                compound.Append(video => video.MaxFileModTime, desc);
            },
            ["file_count"] = (compound, desc) => compound.Append(video => video.FileCount, desc),
            ["path"] = (compound, desc) =>
            {
                compound.Append(video => desc ? video.MaxPath == null ? 1 : 0 : video.MinPath == null ? 1 : 0, false);
                compound.Append(video => desc ? video.MaxPath : video.MinPath, desc);
            },
            ["resolution"] = (compound, desc) => compound.Append(video => video.MaxResolution, desc),
            ["framerate"] = (compound, desc) => compound.Append(video => video.MaxFrameRate, desc),
            ["bitrate"] = (compound, desc) => compound.Append(video => video.MaxBitRate, desc),
            ["tag_count"] = (compound, desc) => compound.Append(video => video.VideoTags.Count, desc),
            ["performer_count"] = (compound, desc) => compound.Append(video => video.VideoPerformers.Count, desc),
            ["studio"] = (compound, desc) =>
            {
                compound.Append(video => video.Studio == null ? 1 : 0, false);
                compound.Append(video => video.Studio != null ? video.Studio.Name : null, desc);
            },
            ["code"] = AppendCode,
            ["studio_code"] = AppendCode,
            ["created_at"] = (compound, desc) => compound.Append(video => video.CreatedAt, desc),
            ["updated_at"] = (compound, desc) => compound.Append(video => video.UpdatedAt, desc),
        });

    private static void AppendCode(CompoundSortQuery<Video> compound, bool desc)
    {
        compound.Append(video => video.Code == null ? 1 : 0, false);
        compound.Append(video => video.Code, desc);
    }

    internal IQueryable<Video> ApplyMultiSorting(
        IQueryable<Video> query,
        IReadOnlyList<SortClause> clauses,
        CompoundSortRegistry<Video> registry)
    {
        var userId = EngagementQueryHelpers.CurrentUserId(_db);
        var compound = CompoundSortQuery<Video>.Create(
            _db,
            query,
            userId,
            AffinityHostType.Video,
            RatingHostType.Video,
            includeAffinity: clauses.Any(clause => AffinityMultiSortKeys.Contains(clause.Key)),
            includeRating: clauses.Any(clause => clause.Key.Equals("rating", StringComparison.OrdinalIgnoreCase)),
            interactionHostType: InteractionHostType.Video,
            interactionKind: InteractionKind.LikeCount,
            includeInteraction: clauses.Any(clause => clause.Key.Equals("last_like_at", StringComparison.OrdinalIgnoreCase)));

        registry.Apply(compound, clauses);

        return compound.Finish(video => video.Id, clauses[0].Direction == Core.Enums.SortDirection.Desc);
    }

    private static IOrderedQueryable<Video> AppendSort<TKey>(
        IQueryable<Video> query,
        IOrderedQueryable<Video>? ordered,
        Expression<Func<Video, TKey>> keySelector,
        bool descending)
    {
        if (ordered == null)
            return descending ? query.OrderByDescending(keySelector) : query.OrderBy(keySelector);

        return descending ? ordered.ThenByDescending(keySelector) : ordered.ThenBy(keySelector);
    }

    private IQueryable<Video> ApplySortingSwitch(IQueryable<Video> query, string sort, bool desc)
    {
        if (FilterHelpers.TryParseCustomFieldSort(sort, out _, out _))
            return query.ApplyCustomFieldSort(_db, CustomFieldEntityTypes.Video, sort, desc);

        return sort switch
        {
            // Title orders by the natural-collated column alone so IX_videos_Title_natural can serve the first
            // page; a missing-title flag in front of it would sort every match. Compound sorts order it the same way.
            "title" => desc ? query.OrderByDescending(s => NaturalSort.Key(s.Title)).ThenByDescending(s => s.Id) : query.OrderBy(s => NaturalSort.Key(s.Title)).ThenBy(s => s.Id),
            // Undated videos count as the oldest, as in compound sorts, so the undated-first date indexes serve
            // the first page in both directions.
            "date" => ApplyDateSort(query, s => s.Date, desc),
            "production_date" => ApplyDateSort(query, s => s.ProductionDate, desc),
            "rating" => EngagementQueryHelpers.ApplyRatingSort(_db, query, EngagementQueryHelpers.CurrentUserId(_db), RatingHostType.Video, desc),
            "play_count" => EngagementQueryHelpers.ApplyAffinityIntSort(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Video, nameof(UserEntityAffinity.ViewCount), desc),
            "like_counter" => EngagementQueryHelpers.ApplyAffinityIntSort(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Video, nameof(UserEntityAffinity.LikeCount), desc),
            "last_like_at" => EngagementQueryHelpers.ApplyInteractionTimestampSort(_db, query, EngagementQueryHelpers.CurrentUserId(_db), InteractionHostType.Video, InteractionKind.LikeCount, desc),
            "organized" => desc ? query.OrderByDescending(s => s.Organized).ThenByDescending(s => s.Id) : query.OrderBy(s => s.Organized).ThenBy(s => s.Id),
            "last_played_at" => EngagementQueryHelpers.ApplyAffinityTimestampSort(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Video, nameof(UserEntityAffinity.LastConsumedAt), desc),
            "play_duration" => EngagementQueryHelpers.ApplyAffinityDoubleSort(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Video, nameof(UserEntityAffinity.TotalConsumedSec), desc),
            "resume_time" => EngagementQueryHelpers.ApplyAffinityDoubleSort(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Video, nameof(UserEntityAffinity.LastPositionSec), desc),
            "random" => query.OrderBy(s => s.Id),
            "duration" => desc ? query.OrderByDescending(s => s.MaxDuration).ThenByDescending(s => s.Id) : query.OrderBy(s => s.MaxDuration).ThenBy(s => s.Id),
            "file_size" => desc ? query.OrderByDescending(s => s.MaxFileSize).ThenByDescending(s => s.Id) : query.OrderBy(s => s.MaxFileSize).ThenBy(s => s.Id),
            "file_mod_time" => ApplyFileModTimeSort(query, desc),
            "file_count" => desc ? query.OrderByDescending(s => s.FileCount).ThenByDescending(s => s.Id) : query.OrderBy(s => s.FileCount).ThenBy(s => s.Id),
            "path" => ApplyPathSort(query, desc),
            "resolution" => desc ? query.OrderByDescending(s => s.MaxResolution).ThenByDescending(s => s.Id) : query.OrderBy(s => s.MaxResolution).ThenBy(s => s.Id),
            "framerate" => desc ? query.OrderByDescending(s => s.MaxFrameRate).ThenByDescending(s => s.Id) : query.OrderBy(s => s.MaxFrameRate).ThenBy(s => s.Id),
            "bitrate" => ApplyBitrateSort(query, desc),
            "phash" => ApplyPhashSort(query, desc),
            "perceptual_similarity" => ApplyPhashSort(query, desc),
            "tag_count" => desc
                ? query.OrderByDescending(s => s.VideoTags.Count).ThenByDescending(s => s.Id)
                : query.OrderBy(s => s.VideoTags.Count).ThenBy(s => s.Id),
            "performer_count" => desc
                ? query.OrderByDescending(s => s.VideoPerformers.Count).ThenByDescending(s => s.Id)
                : query.OrderBy(s => s.VideoPerformers.Count).ThenBy(s => s.Id),
            "performer_age" => ApplyPerformerAgeSort(query, desc),
            "studio" => ApplyStudioSort(query, desc),
            "code" => ApplyStudioCodeSort(query, desc),
            "studio_code" => ApplyStudioCodeSort(query, desc),
            "created_at" => desc ? query.OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id) : query.OrderBy(s => s.CreatedAt).ThenBy(s => s.Id),
            _ => desc ? query.OrderByDescending(s => s.UpdatedAt).ThenByDescending(s => s.Id) : query.OrderBy(s => s.UpdatedAt).ThenBy(s => s.Id),
        };
    }

    private static IQueryable<Video> ApplyBitrateCriterion(IQueryable<Video> query, IntCriterion criterion)
    {
        var valStart = (long)criterion.Value * 1000L;
        var valEndExclusive = ((long)criterion.Value + 1L) * 1000L;
        var val2EndExclusive = ((long)(criterion.Value2 ?? criterion.Value) + 1L) * 1000L;

        return criterion.Modifier switch
        {
            CriterionModifier.Equals => query.Where(video => video.MaxBitRate >= valStart && video.MaxBitRate < valEndExclusive),
            CriterionModifier.NotEquals => query.Where(video => video.MaxBitRate < valStart || video.MaxBitRate >= valEndExclusive),
            CriterionModifier.GreaterThan => query.Where(video => video.MaxBitRate >= valEndExclusive),
            CriterionModifier.LessThan => query.Where(video => video.MaxBitRate < valStart),
            CriterionModifier.Between => query.Where(video => video.MaxBitRate >= valStart && video.MaxBitRate < val2EndExclusive),
            CriterionModifier.NotBetween => query.Where(video => video.MaxBitRate < valStart || video.MaxBitRate >= val2EndExclusive),
            _ => query,
        };
    }

    private static IQueryable<Video> ApplyBitrateSort(IQueryable<Video> query, bool desc)
        => desc
            ? query.OrderByDescending(video => video.MaxBitRate).ThenByDescending(video => video.Id)
            : query.OrderBy(video => video.MaxBitRate).ThenBy(video => video.Id);

    private static IQueryable<Video> ApplyFileModTimeSort(IQueryable<Video> query, bool desc)
    {
        return desc
            ? query.OrderBy(video => video.MaxFileModTime == null ? 1 : 0).ThenByDescending(video => video.MaxFileModTime).ThenByDescending(video => video.Id)
            : query.OrderBy(video => video.MaxFileModTime == null ? 1 : 0).ThenBy(video => video.MaxFileModTime).ThenBy(video => video.Id);
    }

    private static IQueryable<Video> ApplyPathSort(IQueryable<Video> query, bool desc)
    {
        return desc
            ? query.OrderBy(video => video.MaxPath == null ? 1 : 0).ThenByDescending(video => NaturalSort.Key(video.MaxPath)).ThenByDescending(video => video.Id)
            : query.OrderBy(video => NaturalSort.Key(video.MinPath)).ThenBy(video => video.Id);
    }

    private static IQueryable<Video> ApplyPhashSort(IQueryable<Video> query, bool desc)
    {
        if (desc)
        {
            var descendingQuery = query.Select(video => new
            {
                Video = video,
                Phash = video.Files
                    .SelectMany(file => file.Fingerprints
                        .Where(fingerprint => fingerprint.Type == "phash" && fingerprint.Value != "")
                        .Select(fingerprint => fingerprint.Value))
                    .OrderByDescending(value => value)
                    .FirstOrDefault(),
            });

            return descendingQuery
                .OrderBy(item => item.Phash == null ? 1 : 0)
                .ThenByDescending(item => item.Phash)
                .ThenByDescending(item => item.Video.Id)
                .Select(item => item.Video);
        }

        var ascendingQuery = query.Select(video => new
        {
            Video = video,
            Phash = video.Files
                .SelectMany(file => file.Fingerprints
                    .Where(fingerprint => fingerprint.Type == "phash" && fingerprint.Value != "")
                    .Select(fingerprint => fingerprint.Value))
                .OrderBy(value => value)
                .FirstOrDefault(),
        });

        return ascendingQuery
            .OrderBy(item => item.Phash == null ? 1 : 0)
            .ThenBy(item => item.Phash)
            .ThenBy(item => item.Video.Id)
            .Select(item => item.Video);
    }

    private static IQueryable<Video> ApplyStudioSort(IQueryable<Video> query, bool desc)
    {
        var sortQuery = query.Select(video => new
        {
            Video = video,
            StudioName = video.Studio != null ? video.Studio.Name : null,
        });

        return desc
            ? sortQuery.OrderBy(item => item.StudioName == null ? 1 : 0).ThenByDescending(item => NaturalSort.Key(item.StudioName)).ThenByDescending(item => item.Video.Id).Select(item => item.Video)
            : sortQuery.OrderBy(item => item.StudioName == null ? 1 : 0).ThenBy(item => NaturalSort.Key(item.StudioName)).ThenBy(item => item.Video.Id).Select(item => item.Video);
    }

    private static IQueryable<Video> ApplyStudioCodeSort(IQueryable<Video> query, bool desc)
    {
        var sortQuery = query.Select(video => new
        {
            Video = video,
            Code = video.Code,
        });

        return desc
            ? sortQuery.OrderBy(item => item.Code == null ? 1 : 0).ThenByDescending(item => NaturalSort.Key(item.Code)).ThenByDescending(item => item.Video.Id).Select(item => item.Video)
            : sortQuery.OrderBy(item => item.Code == null ? 1 : 0).ThenBy(item => NaturalSort.Key(item.Code)).ThenBy(item => item.Video.Id).Select(item => item.Video);
    }

    private static IQueryable<Video> ApplyDateSort(IQueryable<Video> query, Expression<Func<Video, DateOnly?>> date, bool desc)
    {
        var ordered = query.OrderByDate(date, desc);
        return desc ? ordered.ThenByDescending(s => s.Id) : ordered.ThenBy(s => s.Id);
    }

    private static IQueryable<Video> ApplyPerformerAgeSort(IQueryable<Video> query, bool desc)
    {
        // From oldest, each video's oldest performer decides; from youngest, its youngest. Videos without any
        // performer age sort last in both directions.
        var age = VideoPerformerAge.Extreme(oldest: desc);
        var missingAge = Expression.Lambda<Func<Video, int>>(
            Expression.Condition(Expression.Equal(age.Body, Expression.Constant(null, typeof(int?))), Expression.Constant(1), Expression.Constant(0)),
            age.Parameters);
        var ordered = query.OrderBy(missingAge);
        return desc
            ? ordered.ThenByDescending(age).ThenByDescending(s => s.Id)
            : ordered.ThenBy(age).ThenBy(s => s.Id);
    }

    private IQueryable<Video> ApplyPathCriterion(IQueryable<Video> query, StringCriterion? criterion)
    {
        if (criterion == null) return query;

        var value = NormalizePathValue(criterion.Value);
        var pattern = $"%{value}%";
        var exactPattern = $"%\n{value}\n%";

        return criterion.Modifier switch
        {
            CriterionModifier.Equals => query.Where(s => s.FileSearchText != null && EF.Functions.Like(s.FileSearchText, exactPattern)),
            CriterionModifier.NotEquals => query.Where(s => s.FileSearchText == null || !EF.Functions.Like(s.FileSearchText, exactPattern)),
            CriterionModifier.Includes => query.Where(s => s.FileSearchText != null && EF.Functions.ILike(s.FileSearchText, pattern)),
            CriterionModifier.Excludes => query.Where(s => s.FileSearchText == null || !EF.Functions.ILike(s.FileSearchText, pattern)),
            CriterionModifier.MatchesRegex => query.Where(s => s.FileSearchText != null && Regex.IsMatch(s.FileSearchText.Trim('\n'), value, RegexOptions.IgnoreCase | RegexOptions.Multiline)),
            CriterionModifier.NotMatchesRegex => query.Where(s => s.FileSearchText == null || !Regex.IsMatch(s.FileSearchText.Trim('\n'), value, RegexOptions.IgnoreCase | RegexOptions.Multiline)),
            // Under and not under a folder are applied by the caller, which finds the matching folders first.
            CriterionModifier.UnderPath or CriterionModifier.NotUnderPath => query,
            CriterionModifier.IsNull => query.Where(s => s.FileCount == 0 || s.FileSearchText == null || s.FileSearchText == ""),
            CriterionModifier.NotNull => query.Where(s => s.FileCount > 0 && s.FileSearchText != null && s.FileSearchText != ""),
            _ => query,
        };
    }

    /// <summary>
    /// Keeps the videos with no file in <paramref name="folder"/> or below it, by FileSearchText. This tests only the
    /// video row, so a branch of an "any of" group can share one read of the videos with its other branches. It reads
    /// the wide video rows and matches text on each, so elsewhere <see cref="WhereNotUnderFoldersAsync"/> is faster.
    /// </summary>
    private static IQueryable<Video> WhereNotUnderFolderText(IQueryable<Video> query, string folder)
    {
        var exactNeedle = $"\n{folder}\n";
        var descendantNeedle = $"\n{folder}{(folder.EndsWith('/') ? "" : "/")}";
        if (FilesystemPaths.PathComparison == StringComparison.OrdinalIgnoreCase)
        {
            exactNeedle = exactNeedle.ToLowerInvariant();
            descendantNeedle = descendantNeedle.ToLowerInvariant();
            return query.Where(video => video.FileSearchText == null
                || (!video.FileSearchText.ToLower().Contains(exactNeedle) && !video.FileSearchText.ToLower().Contains(descendantNeedle)));
        }
        return query.Where(video => video.FileSearchText == null
            || (!video.FileSearchText.Contains(exactNeedle) && !video.FileSearchText.Contains(descendantNeedle)));
    }

    /// <summary>
    /// Keeps the videos with a file in one of <paramref name="folders"/> or below it, and the clips cut from them,
    /// whose FileSearchText comes from their source video's files. Like FileSearchText, it ignores a clip's own files.
    /// </summary>
    private async Task<IQueryable<Video>> WhereUnderFoldersAsync(IQueryable<Video> query, IReadOnlyCollection<string> folders, CancellationToken ct)
    {
        var sources = await SourcesUnderFoldersAsync(folders, ct);
        return query.Where(video => sources.Contains(video.ParentVideoId ?? video.Id));
    }

    /// <summary>
    /// Leaves out the videos that <see cref="WhereUnderFoldersAsync"/> would keep for any of <paramref name="folders"/>.
    /// It must stay NOT EXISTS: PostgreSQL cannot turn NOT IN into an anti-join, and runs it once for every video when
    /// the excluded ids outgrow work_mem.
    /// </summary>
    private async Task<IQueryable<Video>> WhereNotUnderFoldersAsync(IQueryable<Video> query, IReadOnlyCollection<string> folders, CancellationToken ct)
    {
        if (folders.Count == 0)
            return query;
        var sources = await SourcesUnderFoldersAsync(folders, ct);
        return query.Where(video => !sources.Any(id => id == (video.ParentVideoId ?? video.Id)));
    }

    /// <summary>Ids of the videos with a file of their own in one of <paramref name="folders"/> or below it.</summary>
    /// <remarks>
    /// The folders are resolved to ids first. PostgreSQL has no statistics for a condition on a computed path, so it
    /// expected a few thousand files under a drive that held millions, and fetched their videos one at a time. It can
    /// estimate a list of folder ids, for one folder as well as for whole drives, because files.ParentFolderId has
    /// statistics. A file's Path is always its folder's Path and its name, so both find the same files.
    /// </remarks>
    private async Task<IQueryable<int>> SourcesUnderFoldersAsync(IReadOnlyCollection<string> folders, CancellationToken ct)
    {
        var matchingFolders = _db.Folders.Where(AnyOf(folders.Select(FolderIsOrIsUnder)));
        // Only counted against the cap, so the order is irrelevant; it keeps EF from warning about an unordered Take.
        var folderIds = await matchingFolders.Select(folder => folder.Id).OrderBy(id => id).Take(_folderSubqueryThreshold + 1).ToArrayAsync(ct);
        // The value can also be the full path of a file, which counts as being under itself.
        var fileIds = await FileIdsAtAsync(folders, ct);

        var files = _db.VideoFiles.Where(file => file.VideoId != null);
        if (folderIds.Length > _folderSubqueryThreshold)
        {
            var allFolderIds = matchingFolders.Select(folder => folder.Id);
            files = files.Where(file => allFolderIds.Contains(file.ParentFolderId) || fileIds.Contains(file.Id));
        }
        else if (fileIds.Length > 0)
            files = files.Where(file => folderIds.Contains(file.ParentFolderId) || fileIds.Contains(file.Id));
        else
            files = files.Where(file => folderIds.Contains(file.ParentFolderId));

        return files.Select(file => file.VideoId!.Value);
    }

    private static Expression<Func<T, bool>> AnyOf<T>(IEnumerable<Expression<Func<T, bool>>> conditions)
        => conditions.Aggregate((left, right) => Expression.Lambda<Func<T, bool>>(
            Expression.OrElse(left.Body, ReplacingExpressionVisitor.Replace(right.Parameters[0], left.Parameters[0], right.Body)),
            left.Parameters));

    private static Expression<Func<Folder, bool>> FolderIsOrIsUnder(string path)
    {
        // A drive root is stored with or without its slash.
        var exact = path.Length > 1 ? path.TrimEnd('/') : path;
        var prefix = path.EndsWith('/') ? path : $"{path}/";
        if (FilesystemPaths.PathComparison == StringComparison.OrdinalIgnoreCase)
        {
            exact = exact.ToLowerInvariant();
            prefix = prefix.ToLowerInvariant();
            return folder => folder.Path.Replace("\\", "/").ToLower() == exact
                || folder.Path.Replace("\\", "/").ToLower().StartsWith(prefix);
        }
        return folder => folder.Path.Replace("\\", "/") == exact
            || folder.Path.Replace("\\", "/").StartsWith(prefix);
    }

    /// <summary>
    /// Ids of the video files whose full path is one of <paramref name="paths"/>. The parent folders are found first, so
    /// the files are read through the index on folder and name; comparing the computed path would read every file.
    /// </summary>
    private async Task<int[]> FileIdsAtAsync(IReadOnlyCollection<string> paths, CancellationToken ct)
    {
        var ignoreCase = FilesystemPaths.PathComparison == StringComparison.OrdinalIgnoreCase;
        string Fold(string value) => ignoreCase ? value.ToLowerInvariant() : value;
        var parents = new List<string>();
        var names = new List<string>();
        foreach (var path in paths.Where(path => !path.EndsWith('/')))
        {
            var slash = path.LastIndexOf('/');
            var parent = slash < 0 ? "" : Fold(path[..slash]);
            parents.Add(parent);
            // A drive root is stored with or without its slash.
            parents.Add($"{parent}/");
            names.Add(Fold(path[(slash + 1)..]));
        }

        var parentIds = await (ignoreCase
                ? _db.Folders.Where(folder => parents.Contains(folder.Path.Replace("\\", "/").ToLower()))
                : _db.Folders.Where(folder => parents.Contains(folder.Path.Replace("\\", "/"))))
            .Select(folder => folder.Id).ToArrayAsync(ct);
        if (parentIds.Length == 0)
            return [];

        var files = _db.VideoFiles.Where(file => parentIds.Contains(file.ParentFolderId));
        files = ignoreCase
            ? files.Where(file => names.Contains(file.Basename.ToLower()))
            : files.Where(file => names.Contains(file.Basename));
        var candidates = await files.Select(file => new { file.Id, file.Path }).ToListAsync(ct);
        // With several paths, a name can also be found in the folder of another one.
        var wanted = paths.Select(Fold).ToHashSet(StringComparer.Ordinal);
        return [.. candidates.Where(file => wanted.Contains(Fold(file.Path.Replace('\\', '/')))).Select(file => file.Id)];
    }

    private static readonly string EmptyVideoFilterJson = JsonSerializer.Serialize(new VideoFilter());

    /// <summary>The folder of a condition that is "path under a folder" and nothing else; otherwise null.</summary>
    private static string? OnlyUnderFolder(VideoFilter leaf)
    {
        // Extension and custom-field criteria can hold JSON values that do not serialize; they are never empty anyway.
        if (leaf.PathCriterion is not { Modifier: CriterionModifier.UnderPath } path
            || leaf.ExtensionCriteria is { Count: > 0 }
            || leaf.CustomFieldCriteria is { Count: > 0 })
            return null;
        var rest = JsonSerializer.Deserialize<VideoFilter>(JsonSerializer.Serialize(leaf))!;
        rest.PathCriterion = null;
        return JsonSerializer.Serialize(rest) == EmptyVideoFilterJson ? NormalizeFolderPathValue(path.Value) : null;
    }

    private static IQueryable<Video> ApplyFingerprintCriterion(IQueryable<Video> query, StringCriterion? criterion, string fingerprintType)
    {
        if (criterion == null) return query;

        var value = criterion.Value;
        var pattern = $"%{value}%";

        return criterion.Modifier switch
        {
            CriterionModifier.Equals => query.Where(video => video.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && fingerprint.Value == value))),
            CriterionModifier.NotEquals => query.Where(video => !video.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && fingerprint.Value == value))),
            CriterionModifier.Includes => query.Where(video => video.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && EF.Functions.ILike(fingerprint.Value, pattern)))),
            CriterionModifier.Excludes => query.Where(video => !video.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && EF.Functions.ILike(fingerprint.Value, pattern)))),
            CriterionModifier.MatchesRegex => query.Where(video => video.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && Regex.IsMatch(fingerprint.Value, value, RegexOptions.IgnoreCase)))),
            CriterionModifier.NotMatchesRegex => query.Where(video => !video.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && Regex.IsMatch(fingerprint.Value, value, RegexOptions.IgnoreCase)))),
            CriterionModifier.IsNull => query.Where(video => !video.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && fingerprint.Value != ""))),
            CriterionModifier.NotNull => query.Where(video => video.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && fingerprint.Value != ""))),
            _ => query,
        };
    }

    private static IQueryable<Video> ApplyFingerprintCriterion(IQueryable<Video> query, FingerprintCriterion? criterion)
    {
        if (criterion == null || string.IsNullOrWhiteSpace(criterion.Type)) return query;

        return ApplyFingerprintCriterion(
            query,
            new StringCriterion
            {
                Value = criterion.Value,
                Modifier = criterion.Modifier,
            },
            criterion.Type);
    }

    private IQueryable<Video> ApplyDuplicatedPhashCriterion(IQueryable<Video> query, BoolCriterion criterion)
    {
        var duplicatedQuery = query.Where(video => video.Files
            .SelectMany(file => file.Fingerprints
                .Where(fingerprint => fingerprint.Type == "phash" && fingerprint.Value != "")
                .Select(fingerprint => fingerprint.Value))
            .Any(phash => _db.VideoFiles.Any(otherFile =>
                otherFile.VideoId.HasValue
                && otherFile.VideoId.Value != video.Id
                && otherFile.Fingerprints.Any(otherFingerprint => otherFingerprint.Type == "phash" && otherFingerprint.Value == phash))));

        return criterion.Value ? duplicatedQuery : query.Where(video => !duplicatedQuery.Select(item => item.Id).Contains(video.Id));
    }

    private IQueryable<Video> ApplyDuplicatedTitleCriterion(IQueryable<Video> query, BoolCriterion criterion)
    {
        var duplicatedQuery = query.Where(video => video.Title != null && video.Title != ""
            && _db.Videos.Any(other => other.Id != video.Id
                && other.Title != null
                && other.Title.ToLower() == video.Title.ToLower()));

        return criterion.Value ? duplicatedQuery : query.Where(video => !duplicatedQuery.Select(item => item.Id).Contains(video.Id));
    }

    private IQueryable<Video> ApplyDuplicatedRemoteIdCriterion(IQueryable<Video> query, BoolCriterion criterion)
    {
        var duplicatedQuery = query.Where(video => video.RemoteIds.Any(remoteId =>
            remoteId.RemoteId != ""
            && _db.Set<VideoRemoteId>().Any(other => other.Id != remoteId.Id
                && other.Endpoint == remoteId.Endpoint
                && other.RemoteId == remoteId.RemoteId)));

        return criterion.Value ? duplicatedQuery : query.Where(video => !duplicatedQuery.Select(item => item.Id).Contains(video.Id));
    }

    private static IQueryable<Video> ApplyVideoCodecCriterion(IQueryable<Video> query, StringCriterion? criterion)
    {
        if (criterion == null) return query;

        var value = criterion.Value;
        var pattern = $"%{value}%";

        return criterion.Modifier switch
        {
            CriterionModifier.Equals => query.Where(s => s.Files.Any(f => f.VideoCodec == value)),
            CriterionModifier.NotEquals => query.Where(s => !s.Files.Any(f => f.VideoCodec == value)),
            CriterionModifier.Includes => query.Where(s => s.Files.Any(f => EF.Functions.ILike(f.VideoCodec, pattern))),
            CriterionModifier.Excludes => query.Where(s => !s.Files.Any(f => EF.Functions.ILike(f.VideoCodec, pattern))),
            CriterionModifier.MatchesRegex => query.Where(s => s.Files.Any(f => Regex.IsMatch(f.VideoCodec ?? string.Empty, value, RegexOptions.IgnoreCase))),
            CriterionModifier.NotMatchesRegex => query.Where(s => !s.Files.Any(f => Regex.IsMatch(f.VideoCodec ?? string.Empty, value, RegexOptions.IgnoreCase))),
            CriterionModifier.IsNull => query.Where(s => !s.Files.Any(f => f.VideoCodec != null && f.VideoCodec != "")),
            CriterionModifier.NotNull => query.Where(s => s.Files.Any(f => f.VideoCodec != null && f.VideoCodec != "")),
            _ => query,
        };
    }

    private static IQueryable<Video> ApplyAudioCodecCriterion(IQueryable<Video> query, StringCriterion? criterion)
    {
        if (criterion == null) return query;

        var value = criterion.Value;
        var pattern = $"%{value}%";

        return criterion.Modifier switch
        {
            CriterionModifier.Equals => query.Where(s => s.Files.Any(f => f.AudioCodec == value)),
            CriterionModifier.NotEquals => query.Where(s => !s.Files.Any(f => f.AudioCodec == value)),
            CriterionModifier.Includes => query.Where(s => s.Files.Any(f => EF.Functions.ILike(f.AudioCodec, pattern))),
            CriterionModifier.Excludes => query.Where(s => !s.Files.Any(f => EF.Functions.ILike(f.AudioCodec, pattern))),
            CriterionModifier.MatchesRegex => query.Where(s => s.Files.Any(f => Regex.IsMatch(f.AudioCodec ?? string.Empty, value, RegexOptions.IgnoreCase))),
            CriterionModifier.NotMatchesRegex => query.Where(s => !s.Files.Any(f => Regex.IsMatch(f.AudioCodec ?? string.Empty, value, RegexOptions.IgnoreCase))),
            CriterionModifier.IsNull => query.Where(s => !s.Files.Any(f => f.AudioCodec != null && f.AudioCodec != "")),
            CriterionModifier.NotNull => query.Where(s => s.Files.Any(f => f.AudioCodec != null && f.AudioCodec != "")),
            _ => query,
        };
    }

    private static IQueryable<Video> ApplyPerformerAgeCriterion(IQueryable<Video> query, IntCriterion? criterion)
    {
        if (criterion?.Modifier is not (CriterionModifier.Equals or CriterionModifier.NotEquals or CriterionModifier.GreaterThan
            or CriterionModifier.LessThan or CriterionModifier.Between))
            return query;

        return VideoPerformerAge.WhereAnyPerformer(query, VideoPerformerAge.Comparison(criterion)!);
    }

    private static string NormalizePathValue(string value) => value.Replace("\\", "/");

    private static string NormalizeFolderPathValue(string value)
    {
        var normalized = NormalizePathValue(value).Trim();
        while (normalized.Length > 1 && normalized.EndsWith('/') && !(normalized.Length == 3 && normalized[1] == ':'))
            normalized = normalized[..^1];
        return normalized;
    }

    // Helper methods for criterion-based filtering
    private static IQueryable<Video> ApplyIntCriterion(IQueryable<Video> query, IntCriterion? criterion, System.Linq.Expressions.Expression<Func<Video, int>> selector)
    {
        if (criterion == null) return query;
        var val = criterion.Value;
        var val2 = criterion.Value2 ?? val;
        var param = selector.Parameters[0];
        var body = selector.Body;

        return criterion.Modifier switch
        {
            CriterionModifier.Equals => query.Where(System.Linq.Expressions.Expression.Lambda<Func<Video, bool>>(
                System.Linq.Expressions.Expression.Equal(body, System.Linq.Expressions.Expression.Constant(val)), param)),
            CriterionModifier.NotEquals => query.Where(System.Linq.Expressions.Expression.Lambda<Func<Video, bool>>(
                System.Linq.Expressions.Expression.NotEqual(body, System.Linq.Expressions.Expression.Constant(val)), param)),
            CriterionModifier.GreaterThan => query.Where(System.Linq.Expressions.Expression.Lambda<Func<Video, bool>>(
                System.Linq.Expressions.Expression.GreaterThan(body, System.Linq.Expressions.Expression.Constant(val)), param)),
            CriterionModifier.LessThan => query.Where(System.Linq.Expressions.Expression.Lambda<Func<Video, bool>>(
                System.Linq.Expressions.Expression.LessThan(body, System.Linq.Expressions.Expression.Constant(val)), param)),
            CriterionModifier.Between => query.Where(System.Linq.Expressions.Expression.Lambda<Func<Video, bool>>(
                System.Linq.Expressions.Expression.AndAlso(
                    System.Linq.Expressions.Expression.GreaterThanOrEqual(body, System.Linq.Expressions.Expression.Constant(val)),
                    System.Linq.Expressions.Expression.LessThanOrEqual(body, System.Linq.Expressions.Expression.Constant(val2))), param)),
            CriterionModifier.NotBetween => query.Where(System.Linq.Expressions.Expression.Lambda<Func<Video, bool>>(
                System.Linq.Expressions.Expression.OrElse(
                    System.Linq.Expressions.Expression.LessThan(body, System.Linq.Expressions.Expression.Constant(val)),
                    System.Linq.Expressions.Expression.GreaterThan(body, System.Linq.Expressions.Expression.Constant(val2))), param)),
            _ => query,
        };
    }

    private static IQueryable<Video> ApplyMultiIdCriterion(
        IQueryable<Video> query,
        MultiIdCriterion? criterion,
        System.Linq.Expressions.Expression<Func<Video, IEnumerable<int>>> idsSelector,
        IReadOnlyList<int[]>? valueGroups = null)
        => MultiIdCriterionQueryHelper.Apply(query, criterion, idsSelector, valueGroups);

    private IQueryable<Video> ApplyVideoTagCriterion(IQueryable<Video> query, MultiIdCriterion? criterion, IReadOnlyList<int[]>? valueGroups = null, IReadOnlyList<int[]>? requiredIdGroups = null)
    {
        if (criterion == null)
            return query;

        var effectiveTags = EffectiveHostTagQuery.ForHostType(_db, AffinityHostType.Video);

        if (criterion.Modifier == CriterionModifier.IsNull)
        {
            query = query.Where(video => !effectiveTags.Any(tag => tag.HostId == video.Id));
        }
        else if (criterion.Modifier == CriterionModifier.NotNull)
        {
            query = query.Where(video => effectiveTags.Any(tag => tag.HostId == video.Id));
        }
        else
        {
            var groups = valueGroups?.Where(group => group.Length > 0).ToArray()
                ?? criterion.Value.Where(tagId => tagId > 0).Select(tagId => new[] { tagId }).ToArray();
            if (groups.Length > 0)
            {
                var ids = groups.SelectMany(group => group).Distinct().ToArray();
                query = criterion.Modifier switch
                {
                    CriterionModifier.Excludes => ApplyVideoTagNone(query, ids),
                    CriterionModifier.ExcludesAll => ApplyVideoTagExcludesAll(query, groups),
                    CriterionModifier.IncludesAll => ApplyVideoTagIncludesAll(query, groups),
                    _ => ApplyVideoTagAny(query, ids),
                };
            }
        }

        // Excluded tags arrive in a separate list (the filter UI emits `excludes` alongside an Includes
        // modifier rather than flipping the modifier), so apply them independently of the include set —
        // including the exclude-only case where there are no included tags at all. Mirrors the
        // include/exclude split used by PerformerOccurrenceTagQuery and the shared MultiId helper.
        if (criterion.Excludes is { Count: > 0 })
            query = ApplyVideoTagNone(query, criterion.Excludes);

        if (criterion.RequiredIds is { Count: > 0 })
            query = ApplyVideoTagIncludesAll(query, criterion.RequiredIds.Select(tagId => new[] { tagId }).ToArray());

        if (requiredIdGroups is { Count: > 0 })
            query = ApplyVideoTagIncludesAll(query, requiredIdGroups);

        return query;
    }

    private IQueryable<Video> ApplyVideoTagIncludesAll(IQueryable<Video> query, IReadOnlyList<int[]> groups)
    {
        foreach (var group in groups)
        {
            query = ApplyVideoTagAny(query, group);
        }

        return query;
    }

    private IQueryable<Video> ApplyVideoTagExcludesAll(IQueryable<Video> query, IReadOnlyList<int[]> groups)
    {
        var matchingAll = query;
        foreach (var group in groups)
        {
            matchingAll = ApplyVideoTagAny(matchingAll, group);
        }

        return query.Where(video => !matchingAll.Select(match => match.Id).Contains(video.Id));
    }

    private IQueryable<Video> ApplyVideoTagAny(IQueryable<Video> query, IReadOnlyCollection<int> tagIds)
    {
        var ids = tagIds.Where(tagId => tagId > 0).Distinct().ToArray();
        if (ids.Length == 0)
            return query;

        // One EXISTS per tag source rather than one over their union, as in ApplyVideoTagNone: Postgres
        // materialized the union and rescanned it for every candidate video beneath a sorted page.
        var manualTags = EffectiveHostTagQuery.ManualForHostType(_db, AffinityHostType.Video);
        var derivedTags = EffectiveHostTagQuery.DerivedForHostType(_db, AffinityHostType.Video);
        return query.Where(video => manualTags.Any(tag => tag.HostId == video.Id && ids.Contains(tag.TagId))
            || derivedTags.Any(tag => tag.HostId == video.Id && ids.Contains(tag.TagId)));
    }

    private IQueryable<Video> ApplyVideoTagNone(IQueryable<Video> query, IReadOnlyCollection<int> tagIds)
    {
        var ids = tagIds.Where(tagId => tagId > 0).Distinct().ToArray();
        if (ids.Length == 0)
            return query;

        // One NOT EXISTS per tag source rather than one over their union: Postgres rescanned the union's
        // derived branch for every candidate video when it underestimated how many there were.
        var manualTags = EffectiveHostTagQuery.ManualForHostType(_db, AffinityHostType.Video);
        var derivedTags = EffectiveHostTagQuery.DerivedForHostType(_db, AffinityHostType.Video);
        return query.Where(video => !manualTags.Any(tag => tag.HostId == video.Id && ids.Contains(tag.TagId))
            && !derivedTags.Any(tag => tag.HostId == video.Id && ids.Contains(tag.TagId)));
    }

    private IQueryable<Video> ApplyEffectiveTagCountCriterion(IQueryable<Video> query, IntCriterion criterion)
    {
        var effectiveTags = EffectiveHostTagQuery.ForHostType(_db, AffinityHostType.Video);
        return ApplyIntCriterion(query, criterion, video => effectiveTags
            .Where(tag => tag.HostId == video.Id)
            .Select(tag => tag.TagId)
            .Distinct()
            .Count());
    }

    private static int[] GetIncludedPerformerIds(VideoFilter filter)
    {
        var ids = new HashSet<int>();
        if (filter.PerformerIds is { Count: > 0 })
        {
            foreach (var performerId in filter.PerformerIds.Where(id => id > 0))
                ids.Add(performerId);
        }

        if (filter.PerformersCriterion?.Value is { Count: > 0 }
            && filter.PerformersCriterion.Modifier is CriterionModifier.Includes or CriterionModifier.IncludesAll)
        {
            foreach (var performerId in filter.PerformersCriterion.Value.Where(id => id > 0))
                ids.Add(performerId);
        }

        if (filter.PerformersCriterion?.RequiredIds is { Count: > 0 })
        {
            foreach (var performerId in filter.PerformersCriterion.RequiredIds.Where(id => id > 0))
                ids.Add(performerId);
        }

        return ids.ToArray();
    }

    private IQueryable<Video> ApplyTagDurationCriterion(IQueryable<Video> query, TagDurationCriterion? criterion)
    {
        foreach (var clause in GetTagDurationClauses(criterion))
        {
            query = ApplyTagDurationClause(query, clause);
        }

        return query;
    }

    private static IReadOnlyList<TagDurationClause> GetTagDurationClauses(TagDurationCriterion? criterion)
    {
        if (criterion == null)
            return [];

        var clauses = criterion.Clauses.Where(IsTagDurationClauseValid).ToArray();
        if (clauses.Length > 0)
            return clauses;

        return IsTagDurationClauseValid(criterion) ? [criterion] : [];
    }

    private static bool IsTagDurationClauseValid(TagDurationClause clause)
        => clause.TagId > 0 && clause.Value.HasValue;

    private IQueryable<Video> ApplyTagDurationClause(IQueryable<Video> query, TagDurationClause criterion)
    {
        if (!IsTagDurationClauseValid(criterion))
            return query;

        var value = criterion.Value.GetValueOrDefault();
        var value2 = criterion.Value2 ?? value;

        var applications = _db.TagApplications.AsNoTracking()
            .Where(application => application.HostType == AffinityHostType.Video && application.TagId == criterion.TagId);

        var contextMode = criterion.ContextMode?.Trim().ToLowerInvariant();
        if (contextMode == "host")
            applications = applications.Where(application => application.ContextType == null && application.ContextId == null);
        else if (contextMode == "context")
            applications = applications.Where(application => application.ContextType != null && application.ContextId != null);

        var contextType = criterion.ContextType?.Trim().ToLowerInvariant();
        if (!string.IsNullOrWhiteSpace(contextType))
            applications = applications.Where(application => application.ContextType == contextType);

        var usePercent = string.Equals(criterion.Unit, "percent", StringComparison.OrdinalIgnoreCase);
        var durationQuery = usePercent
            ? applications
                .GroupBy(application => application.HostId)
                .Select(group => new
                {
                    HostId = group.Key,
                    Value = group.Max(application => application.TotalDurationSec != null && application.HostDurationSec != null && application.HostDurationSec > 0
                        ? application.TotalDurationSec * 100d / application.HostDurationSec
                        : null),
                })
            : applications
                .GroupBy(application => application.HostId)
                .Select(group => new
                {
                    HostId = group.Key,
                    Value = group.Max(application => application.TotalDurationSec),
                });

        return criterion.Modifier switch
        {
            CriterionModifier.Equals => query.Where(video => durationQuery.Any(row => row.HostId == video.Id && row.Value != null && row.Value == value)),
            CriterionModifier.NotEquals => query.Where(video => durationQuery.Any(row => row.HostId == video.Id && row.Value != null && row.Value != value)),
            CriterionModifier.GreaterThan => query.Where(video => durationQuery.Any(row => row.HostId == video.Id && row.Value != null && row.Value > value)),
            CriterionModifier.LessThan => query.Where(video => durationQuery.Any(row => row.HostId == video.Id && row.Value != null && row.Value < value)),
            CriterionModifier.Between => query.Where(video => durationQuery.Any(row => row.HostId == video.Id && row.Value != null && row.Value >= value && row.Value <= value2)),
            CriterionModifier.NotBetween => query.Where(video => durationQuery.Any(row => row.HostId == video.Id && row.Value != null && (row.Value < value || row.Value > value2))),
            _ => query,
        };
    }
}
