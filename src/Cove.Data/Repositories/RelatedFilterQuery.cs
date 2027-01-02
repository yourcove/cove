using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.EntityFrameworkCore;
using System.Linq.Expressions;

namespace Cove.Data.Repositories;

/// <summary>Composes permission-aware related-entity subqueries into list queries.</summary>
public static class RelatedFilterQuery
{
    private static RelatedFilterMode Mode<TFilter>(RelatedFilterCriterion<TFilter> criterion) where TFilter : class
        => criterion.Exclude && criterion.Mode == RelatedFilterMode.AtLeastOne ? RelatedFilterMode.None : criterion.Mode;

    private static bool UsesLegacyNone<TFilter>(RelatedFilterCriterion<TFilter> criterion) where TFilter : class
        => criterion.Exclude && criterion.Mode == RelatedFilterMode.AtLeastOne;

    public static async Task<IQueryable<Video>> ApplyToVideosAsync(
        CoveContext db,
        IQueryable<Video> query,
        RelatedFilterCriterion<PerformerFilter>? criterion,
        CancellationToken ct = default)
    {
        if (criterion == null) return query;
        var visiblePerformerIds = await VisiblePerformerIdsAsync(db, ct);
        var matchingLinks = await BuildMatchingVideoPerformerLinksAsync(db, criterion, visiblePerformerIds, ct);
        return ApplyVideoPerformerLinkMatch(query, visiblePerformerIds, matchingLinks, Mode(criterion), UsesLegacyNone(criterion));
    }

    /// <summary>
    /// Matches videos by the segments they host, reading the segment filter as the segment library does.
    /// A filter without conditions matches every segment, so "at least one" means the video has segments.
    /// Fields that choose the host, the video title and text search are refused.
    /// </summary>
    public static async Task<IQueryable<Video>> ApplySegmentsToVideosAsync(
        CoveContext db,
        IQueryable<Video> query,
        RelatedFilterCriterion<SegmentFilter>? criterion,
        CancellationToken ct = default)
    {
        if (criterion == null) return query;
        var videoSegments = db.Segments.Where(segment => segment.HostType == SegmentHostType.Video);
        if (!string.IsNullOrWhiteSpace(criterion.FindFilter?.Q))
            throw new FilterCriterionException("Related segments can't be matched by text search.");
        var filter = criterion.ObjectFilter ?? new SegmentFilter();
        if (SegmentFilterQuery.UnsupportedRelatedFields(filter, SegmentHostType.Video) is { Count: > 0 } unsupported)
            throw new FilterCriterionException($"Related segments can't be matched by {string.Join(", ", unsupported)}: the video they belong to already decides those.");

        // A different segment on the same video must never rescue an excluded tag.
        var tags = filter.TagsCriterion;
        var excludedIds = await SegmentFilterQuery.ExpandTagIdsAsync(db, tags?.Excludes, tags?.Depth, ct);
        if (tags != null && excludedIds.Count > 0)
        {
            query = query.Where(video => !videoSegments.Any(segment => segment.HostId == video.Id
                && segment.TagId.HasValue && excludedIds.Contains(segment.TagId.Value)));
            tags = new MultiIdCriterion
            {
                Value = tags.Value, Modifier = tags.Modifier, Depth = tags.Depth,
                RequiredIds = tags.RequiredIds, RequiredIdsDepth = tags.RequiredIdsDepth,
            };
        }

        var conditions = await SegmentFilterQuery.BuildSegmentConditionsAsync(db, filter, tags, ct);
        // An exclusion alone also accepts videos without segments.
        if (excludedIds.Count > 0 && conditions.Count == 0) return query;
        var matching = BuildMatchingSegments(videoSegments, criterion, conditions);

        return Mode(criterion) switch
        {
            RelatedFilterMode.Every => query.Where(video => videoSegments.Any(segment => segment.HostId == video.Id)
                && !videoSegments.Any(segment => segment.HostId == video.Id && !matching.Any(match => match.Id == segment.Id))),
            RelatedFilterMode.None when !UsesLegacyNone(criterion) => query.Where(video => videoSegments.Any(segment => segment.HostId == video.Id)
                && !matching.Any(match => match.HostId == video.Id)),
            RelatedFilterMode.None => query.Where(video => !matching.Any(match => match.HostId == video.Id)),
            _ => query.Where(video => matching.Any(match => match.HostId == video.Id)),
        };
    }

    private static IQueryable<Segment> BuildMatchingSegments(
        IQueryable<Segment> segments,
        RelatedFilterCriterion<SegmentFilter> criterion,
        IReadOnlyList<Func<IQueryable<Segment>, IQueryable<Segment>>> conditions)
    {
        if (conditions.Count == 0) return segments;
        if (criterion.ConditionOperator == RelatedFilterConditionOperator.Or)
        {
            IQueryable<Segment>? union = null;
            foreach (var condition in conditions)
                union = Union(union, condition(segments));
            return union!;
        }

        var matching = segments;
        foreach (var condition in conditions)
            matching = condition(matching);
        return matching;
    }

    public static async Task<IQueryable<Video>> ApplyDistinctVideoPerformersAsync(
        CoveContext db,
        IQueryable<Video> query,
        IReadOnlyList<RelatedFilterCriterion<PerformerFilter>> criteria,
        CancellationToken ct = default)
    {
        if (criteria.Count < 2) return query;
        var visiblePerformerIds = await VisiblePerformerIdsAsync(db, ct);
        var matchingLinks = new List<IQueryable<VideoPerformer>>(criteria.Count);
        foreach (var criterion in criteria)
            matchingLinks.Add(await BuildMatchingVideoPerformerLinksAsync(db, criterion, visiblePerformerIds, ct));

        var video = Expression.Parameter(typeof(Video), "video");
        var predicate = BuildDistinctVideoPerformerPredicate(video, matchingLinks, 0, []);
        return query.Where(Expression.Lambda<Func<Video, bool>>(predicate, video));
    }

    public static async Task<IQueryable<Audio>> ApplyDistinctAudioPerformersAsync(
        CoveContext db,
        IQueryable<Audio> query,
        IReadOnlyList<RelatedFilterCriterion<PerformerFilter>> criteria,
        CancellationToken ct = default)
    {
        if (criteria.Count < 2) return query;
        var visiblePerformerIds = await VisiblePerformerIdsAsync(db, ct);
        var matchingLinks = new List<IQueryable<AudioPerformer>>(criteria.Count);
        foreach (var criterion in criteria)
            matchingLinks.Add(await BuildMatchingAudioPerformerLinksAsync(db, criterion, visiblePerformerIds, ct));

        var audio = Expression.Parameter(typeof(Audio), "audio");
        var predicate = BuildDistinctAudioPerformerPredicate(audio, matchingLinks, 0, []);
        return query.Where(Expression.Lambda<Func<Audio, bool>>(predicate, audio));
    }

    private static Expression BuildDistinctAudioPerformerPredicate(
        ParameterExpression audio,
        IReadOnlyList<IQueryable<AudioPerformer>> matchingLinks,
        int index,
        IReadOnlyList<ParameterExpression> previousLinks)
    {
        var link = Expression.Parameter(typeof(AudioPerformer), $"link{index}");
        var match = Expression.Parameter(typeof(AudioPerformer), $"match{index}");
        Expression condition = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Any),
            [typeof(AudioPerformer)],
            matchingLinks[index].Expression,
            Expression.Quote(Expression.Lambda<Func<AudioPerformer, bool>>(
                Expression.AndAlso(
                    Expression.Equal(Expression.Property(match, nameof(AudioPerformer.AudioId)), Expression.Property(audio, nameof(Audio.Id))),
                    Expression.Equal(Expression.Property(match, nameof(AudioPerformer.PerformerId)), Expression.Property(link, nameof(AudioPerformer.PerformerId)))),
                match)));

        foreach (var previous in previousLinks)
            condition = Expression.AndAlso(condition,
                Expression.NotEqual(Expression.Property(link, nameof(AudioPerformer.PerformerId)), Expression.Property(previous, nameof(AudioPerformer.PerformerId))));

        if (index + 1 < matchingLinks.Count)
            condition = Expression.AndAlso(condition, BuildDistinctAudioPerformerPredicate(audio, matchingLinks, index + 1, [.. previousLinks, link]));

        return Expression.Call(typeof(Enumerable), nameof(Enumerable.Any), [typeof(AudioPerformer)],
            Expression.Property(audio, nameof(Audio.AudioPerformers)),
            Expression.Lambda<Func<AudioPerformer, bool>>(condition, link));
    }

    /// <summary>Requires a different visible performer of the image for each of <paramref name="criteria"/>.</summary>
    public static async Task<IQueryable<Image>> ApplyDistinctImagePerformersAsync(
        CoveContext db,
        IQueryable<Image> query,
        IReadOnlyList<RelatedFilterCriterion<PerformerFilter>> criteria,
        CancellationToken ct = default)
    {
        if (criteria.Count < 2) return query;
        var matches = new List<Expression<Func<ImagePerformer, bool>>>(criteria.Count);
        foreach (var criterion in criteria)
        {
            var performerIds = await MatchingPerformerIdsAsync(db, criterion, ct);
            matches.Add(link => performerIds.Contains(link.PerformerId));
        }
        var image = Expression.Parameter(typeof(Image), "image");
        var predicate = BuildDistinctLinkPredicate(Expression.Property(image, nameof(Image.ImagePerformers)), nameof(ImagePerformer.PerformerId), matches, 0, []);
        return query.Where(Expression.Lambda<Func<Image, bool>>(predicate, image));
    }

    /// <summary>Requires a different visible performer of the gallery for each of <paramref name="criteria"/>.</summary>
    public static async Task<IQueryable<Gallery>> ApplyDistinctGalleryPerformersAsync(
        CoveContext db,
        IQueryable<Gallery> query,
        IReadOnlyList<RelatedFilterCriterion<PerformerFilter>> criteria,
        CancellationToken ct = default)
    {
        if (criteria.Count < 2) return query;
        var matches = new List<Expression<Func<GalleryPerformer, bool>>>(criteria.Count);
        foreach (var criterion in criteria)
        {
            var performerIds = await MatchingPerformerIdsAsync(db, criterion, ct);
            matches.Add(link => performerIds.Contains(link.PerformerId));
        }
        var gallery = Expression.Parameter(typeof(Gallery), "gallery");
        var predicate = BuildDistinctLinkPredicate(Expression.Property(gallery, nameof(Gallery.GalleryPerformers)), nameof(GalleryPerformer.PerformerId), matches, 0, []);
        return query.Where(Expression.Lambda<Func<Gallery, bool>>(predicate, gallery));
    }

    public static async Task<IQueryable<Performer>> ApplyDistinctAudiosToPerformersAsync(
        CoveContext db,
        IQueryable<Performer> query,
        IReadOnlyList<RelatedFilterCriterion<AudioFilter>> criteria,
        CancellationToken ct = default)
    {
        if (criteria.Count < 2) return query;
        var matches = new List<Expression<Func<AudioPerformer, bool>>>(criteria.Count);
        foreach (var criterion in criteria)
        {
            if (HasAudioAppearanceCondition(criterion))
            {
                var appearances = await BuildMatchingPerformerAudioAppearancesAsync(db, criterion, ct);
                matches.Add(link => appearances.Any(match => match.AudioId == link.AudioId && match.PerformerId == link.PerformerId));
            }
            else
            {
                var matchingIds = await MatchingAudioIdsAsync(db, criterion, ct);
                matches.Add(link => matchingIds.Contains(link.AudioId));
            }
        }
        return RequireDistinctMedia(query, matches, nameof(Performer.AudioPerformers), nameof(AudioPerformer.AudioId));
    }

    public static async Task<IQueryable<Performer>> ApplyDistinctVideosToPerformersAsync(
        CoveContext db,
        IQueryable<Performer> query,
        IReadOnlyList<RelatedFilterCriterion<VideoFilter>> criteria,
        CancellationToken ct = default)
    {
        if (criteria.Count < 2) return query;
        var matches = new List<Expression<Func<VideoPerformer, bool>>>(criteria.Count);
        IQueryable<VideoPerformer>? visible = null;
        foreach (var criterion in criteria)
        {
            if (!HasVideoAppearanceCondition(criterion))
            {
                var matchingIds = await MatchingVideoIdsAsync(db, criterion, false, ct);
                matches.Add(link => matchingIds.Contains(link.VideoId));
                continue;
            }
            visible ??= VisibleVideoAppearances(db, await VisibleVideoIdsAsync(db, ct));
            var appearances = await BuildMatchingPerformerVideoAppearancesAsync(db, criterion, visible, ct);
            matches.Add(link => appearances.Any(match => match.VideoId == link.VideoId && match.PerformerId == link.PerformerId));
        }
        return RequireDistinctMedia(query, matches, nameof(Performer.VideoPerformers), nameof(VideoPerformer.VideoId));
    }

    private static IQueryable<Performer> RequireDistinctMedia<TLink>(
        IQueryable<Performer> query,
        IReadOnlyList<Expression<Func<TLink, bool>>> matches,
        string navigation,
        string mediaId)
    {
        var performer = Expression.Parameter(typeof(Performer), "performer");
        var predicate = BuildDistinctLinkPredicate(Expression.Property(performer, navigation), mediaId, matches, 0, []);
        return query.Where(Expression.Lambda<Func<Performer, bool>>(predicate, performer));
    }

    private static Expression BuildDistinctLinkPredicate<TLink>(
        Expression links,
        string linkedId,
        IReadOnlyList<Expression<Func<TLink, bool>>> matches,
        int index,
        IReadOnlyList<ParameterExpression> previousLinks)
    {
        var link = Expression.Parameter(typeof(TLink), $"link{index}");
        var condition = new ParameterReplacer(matches[index].Parameters[0], link).Visit(matches[index].Body)!;
        foreach (var previous in previousLinks)
            condition = Expression.AndAlso(condition,
                Expression.NotEqual(Expression.Property(link, linkedId), Expression.Property(previous, linkedId)));
        if (index + 1 < matches.Count)
            condition = Expression.AndAlso(condition, BuildDistinctLinkPredicate(links, linkedId, matches, index + 1, [.. previousLinks, link]));
        return Expression.Call(typeof(Enumerable), nameof(Enumerable.Any), [typeof(TLink)],
            links,
            Expression.Lambda<Func<TLink, bool>>(condition, link));
    }

    private static Expression BuildDistinctVideoPerformerPredicate(
        ParameterExpression video,
        IReadOnlyList<IQueryable<VideoPerformer>> matchingLinks,
        int index,
        IReadOnlyList<ParameterExpression> previousLinks)
    {
        var link = Expression.Parameter(typeof(VideoPerformer), $"link{index}");
        var match = Expression.Parameter(typeof(VideoPerformer), $"match{index}");
        Expression condition = Expression.Call(
            typeof(Queryable),
            nameof(Queryable.Any),
            [typeof(VideoPerformer)],
            matchingLinks[index].Expression,
            Expression.Quote(Expression.Lambda<Func<VideoPerformer, bool>>(
                Expression.AndAlso(
                    Expression.Equal(Expression.Property(match, nameof(VideoPerformer.VideoId)), Expression.Property(video, nameof(Video.Id))),
                    Expression.Equal(Expression.Property(match, nameof(VideoPerformer.PerformerId)), Expression.Property(link, nameof(VideoPerformer.PerformerId)))),
                match)));

        foreach (var previous in previousLinks)
            condition = Expression.AndAlso(condition,
                Expression.NotEqual(Expression.Property(link, nameof(VideoPerformer.PerformerId)), Expression.Property(previous, nameof(VideoPerformer.PerformerId))));

        if (index + 1 < matchingLinks.Count)
            condition = Expression.AndAlso(condition, BuildDistinctVideoPerformerPredicate(video, matchingLinks, index + 1, [.. previousLinks, link]));

        return Expression.Call(
            typeof(Enumerable),
            nameof(Enumerable.Any),
            [typeof(VideoPerformer)],
            Expression.Property(video, nameof(Video.VideoPerformers)),
            Expression.Lambda<Func<VideoPerformer, bool>>(condition, link));
    }

    private static async Task<IQueryable<VideoPerformer>> BuildMatchingVideoPerformerLinksAsync(
        CoveContext db,
        RelatedFilterCriterion<PerformerFilter> criterion,
        IQueryable<int> visiblePerformerIds,
        CancellationToken ct)
    {
        var visibleLinks = db.Set<VideoPerformer>().Where(link => visiblePerformerIds.Contains(link.PerformerId));
        var hasPerformerCondition = HasEntityCondition(criterion);
        var performerIds = hasPerformerCondition ? await MatchingPerformerIdsAsync(db, criterion, ct) : null;
        var occurrenceCriterion = criterion.PerformerOccurrenceTagsCriterion;
        ExpandedHierarchyCriterion? expandedOccurrenceTags = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(occurrenceCriterion))
        {
            expandedOccurrenceTags = await HierarchicalCriterionExpander.ExpandTagsAsync(db, occurrenceCriterion!, ct);
            occurrenceCriterion = expandedOccurrenceTags.Criterion;
        }

        IQueryable<VideoPerformer> matchingLinks;
        if (criterion.ConditionOperator == RelatedFilterConditionOperator.Or)
        {
            IQueryable<VideoPerformer>? union = null;
            if (hasPerformerCondition)
                union = visibleLinks.Where(link => performerIds!.Contains(link.PerformerId));
            if (HasMultiIdCondition(criterion.PerformerIdsCriterion))
                union = Union(union, ApplyVideoPerformerIdCriterion(visibleLinks, criterion.PerformerIdsCriterion!));
            if (criterion.AgeAtHostDateCriterion != null)
                union = Union(union, ApplyVideoPerformerAgeCriterion(visibleLinks, criterion.AgeAtHostDateCriterion));
            if (HasMultiIdCondition(occurrenceCriterion))
                union = Union(union, ApplyVideoPerformerOccurrenceTagCriterion(
                    db,
                    visibleLinks,
                    occurrenceCriterion!,
                    expandedOccurrenceTags?.ValueGroups,
                    expandedOccurrenceTags?.RequiredIdGroups));
            matchingLinks = union ?? visibleLinks;
        }
        else
        {
            matchingLinks = visibleLinks;
            if (hasPerformerCondition)
                matchingLinks = matchingLinks.Where(link => performerIds!.Contains(link.PerformerId));
            if (HasMultiIdCondition(criterion.PerformerIdsCriterion))
                matchingLinks = ApplyVideoPerformerIdCriterion(matchingLinks, criterion.PerformerIdsCriterion!);
            if (criterion.AgeAtHostDateCriterion != null)
                matchingLinks = ApplyVideoPerformerAgeCriterion(matchingLinks, criterion.AgeAtHostDateCriterion);
            if (HasMultiIdCondition(occurrenceCriterion))
                matchingLinks = ApplyVideoPerformerOccurrenceTagCriterion(
                    db,
                    matchingLinks,
                    occurrenceCriterion!,
                    expandedOccurrenceTags?.ValueGroups,
                    expandedOccurrenceTags?.RequiredIdGroups);
        }

        return matchingLinks;
    }

    private static IQueryable<T> Union<T>(IQueryable<T>? current, IQueryable<T> branch)
        => current == null ? branch : current.Union(branch);

    // Excludes a link that meets every condition, testing the link itself. Matching the conditions as a second
    // copy of the links and excluding its members let PostgreSQL build that copy from each matching tag
    // application's performer links before correlating it by host, which took seconds on a large library.
    private static IQueryable<TLink> WhereNotAll<TLink>(IQueryable<TLink> links, IEnumerable<Expression<Func<TLink, bool>>> conditions)
    {
        var link = Expression.Parameter(typeof(TLink), "link");
        Expression? all = null;
        foreach (var condition in conditions)
        {
            var body = new ParameterReplacer(condition.Parameters[0], link).Visit(condition.Body)!;
            all = all == null ? body : Expression.AndAlso(all, body);
        }

        // Every link meets an empty set of conditions, so none survives.
        return all == null
            ? links.Where(_ => false)
            : links.Where(Expression.Lambda<Func<TLink, bool>>(Expression.Not(all), link));
    }

    private sealed class ParameterReplacer(ParameterExpression from, ParameterExpression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node == from ? to : base.VisitParameter(node);
    }

    private static bool HasMultiIdCondition(MultiIdCriterion? criterion)
        => criterion != null && (criterion.Modifier is CriterionModifier.IsNull or CriterionModifier.NotNull
            || criterion.Value.Any(id => id > 0)
            || criterion.Excludes?.Any(id => id > 0) == true
            || criterion.RequiredIds?.Any(id => id > 0) == true);

    private static IQueryable<Video> ApplyVideoPerformerLinkMatch(
        IQueryable<Video> query,
        IQueryable<int> visiblePerformerIds,
        IQueryable<VideoPerformer> matchingLinks,
        RelatedFilterMode mode,
        bool legacyNone)
        => mode switch
        {
            RelatedFilterMode.Every => query.Where(video => video.VideoPerformers.Any(link => visiblePerformerIds.Contains(link.PerformerId))
                && !video.VideoPerformers.Any(link => visiblePerformerIds.Contains(link.PerformerId)
                    && !matchingLinks.Any(match => match.VideoId == link.VideoId && match.PerformerId == link.PerformerId))),
            RelatedFilterMode.None when !legacyNone => query.Where(video => video.VideoPerformers.Any(link => visiblePerformerIds.Contains(link.PerformerId))
                && !video.VideoPerformers.Any(link => matchingLinks.Any(match => match.VideoId == link.VideoId && match.PerformerId == link.PerformerId))),
            RelatedFilterMode.None => query.Where(video => !video.VideoPerformers.Any(link => matchingLinks.Any(match => match.VideoId == link.VideoId && match.PerformerId == link.PerformerId))),
            _ => query.Where(video => video.VideoPerformers.Any(link => matchingLinks.Any(match => match.VideoId == link.VideoId && match.PerformerId == link.PerformerId))),
        };

    private static IQueryable<VideoPerformer> ApplyVideoPerformerAgeCriterion(IQueryable<VideoPerformer> links, IntCriterion criterion)
    {
        var comparison = VideoPerformerAge.Comparison(criterion);
        return comparison == null ? links.Where(_ => false) : VideoPerformerAge.WhereLinks(links, comparison);
    }

    private static IQueryable<VideoPerformer> ApplyVideoPerformerIdCriterion(
        IQueryable<VideoPerformer> links,
        MultiIdCriterion criterion)
    {
        var ids = criterion.Value.Where(id => id > 0).Distinct().ToArray();
        if (criterion.Modifier == CriterionModifier.IsNull)
            links = links.Where(_ => false);
        else if (criterion.Modifier != CriterionModifier.NotNull && ids.Length > 0)
        {
            if (criterion.Modifier == CriterionModifier.Includes)
                links = links.Where(link => ids.Contains(link.PerformerId));
            else if (criterion.Modifier == CriterionModifier.IncludesAll)
            {
                foreach (var id in ids)
                    links = links.Where(link => link.PerformerId == id);
            }
            else if (criterion.Modifier == CriterionModifier.Excludes)
                links = links.Where(link => !ids.Contains(link.PerformerId));
            else if (criterion.Modifier == CriterionModifier.ExcludesAll)
                links = WhereNotAll(links, ids.Select(id => (Expression<Func<VideoPerformer, bool>>)(link => link.PerformerId == id)));
        }

        var excludedIds = criterion.Excludes?.Where(id => id > 0).Distinct().ToArray() ?? [];
        if (excludedIds.Length > 0)
            links = links.Where(link => !excludedIds.Contains(link.PerformerId));

        foreach (var requiredId in criterion.RequiredIds?.Where(id => id > 0).Distinct() ?? [])
            links = links.Where(link => link.PerformerId == requiredId);

        return links;
    }

    private static IQueryable<VideoPerformer> ApplyVideoPerformerOccurrenceTagCriterion(
        CoveContext db,
        IQueryable<VideoPerformer> links,
        MultiIdCriterion criterion,
        IReadOnlyList<int[]>? valueGroups,
        IReadOnlyList<int[]>? requiredIdGroups)
    {
        var applications = db.TagApplications.AsNoTracking()
            .Where(application => application.HostType == AffinityHostType.Video
                && application.ContextType == "performer"
                && application.ContextId != null);
        var groups = valueGroups?.Where(group => group.Length > 0).ToArray()
            ?? criterion.Value.Where(tagId => tagId > 0).Select(tagId => new[] { tagId }).ToArray();
        var tagIds = groups.SelectMany(group => group).Distinct().ToArray();

        if (criterion.Modifier == CriterionModifier.IsNull)
            links = links.Where(link => !applications.Any(application =>
                application.HostId == link.VideoId && application.ContextId == link.PerformerId));
        else if (criterion.Modifier == CriterionModifier.NotNull)
            links = links.Where(link => applications.Any(application =>
                application.HostId == link.VideoId && application.ContextId == link.PerformerId));
        else if (tagIds.Length > 0)
        {
            if (criterion.Modifier == CriterionModifier.Includes)
                links = links.Where(link => applications.Any(application =>
                    application.HostId == link.VideoId
                    && application.ContextId == link.PerformerId
                    && tagIds.Contains(application.TagId)));
            else if (criterion.Modifier == CriterionModifier.IncludesAll)
            {
                foreach (var group in groups)
                    links = links.Where(link => applications.Any(application =>
                        application.HostId == link.VideoId
                        && application.ContextId == link.PerformerId
                        && group.Contains(application.TagId)));
            }
            else if (criterion.Modifier == CriterionModifier.Excludes)
                links = links.Where(link => !applications.Any(application =>
                    application.HostId == link.VideoId
                    && application.ContextId == link.PerformerId
                    && tagIds.Contains(application.TagId)));
            else if (criterion.Modifier == CriterionModifier.ExcludesAll)
                links = WhereNotAll(links, groups.Select(group => (Expression<Func<VideoPerformer, bool>>)(link => applications.Any(application =>
                    application.HostId == link.VideoId
                    && application.ContextId == link.PerformerId
                    && group.Contains(application.TagId)))));
        }

        var excludedTagIds = criterion.Excludes?.Where(tagId => tagId > 0).Distinct().ToArray() ?? [];
        if (excludedTagIds.Length > 0)
            links = links.Where(link => !applications.Any(application =>
                application.HostId == link.VideoId
                && application.ContextId == link.PerformerId
                && excludedTagIds.Contains(application.TagId)));

        var requiredGroups = requiredIdGroups is { Count: > 0 }
            ? requiredIdGroups
            : criterion.RequiredIds?.Where(tagId => tagId > 0).Distinct().Select(tagId => new[] { tagId }).ToArray() ?? [];
        foreach (var group in requiredGroups)
            links = links.Where(link => applications.Any(application =>
                application.HostId == link.VideoId
                && application.ContextId == link.PerformerId
                && group.Contains(application.TagId)));

        return links;
    }

    public static async Task<IQueryable<Image>> ApplyToImagesAsync(
        CoveContext db,
        IQueryable<Image> query,
        RelatedFilterCriterion<PerformerFilter>? criterion,
        CancellationToken ct = default)
    {
        if (criterion == null) return query;
        var performerIds = await MatchingPerformerIdsAsync(db, criterion, ct);
        var visiblePerformerIds = await VisiblePerformerIdsAsync(db, ct);
        return Mode(criterion) switch
        {
            RelatedFilterMode.Every => query.Where(image => image.ImagePerformers.Any(link => visiblePerformerIds.Contains(link.PerformerId))
                && !image.ImagePerformers.Any(link => visiblePerformerIds.Contains(link.PerformerId) && !performerIds.Contains(link.PerformerId))),
            RelatedFilterMode.None when !UsesLegacyNone(criterion) => query.Where(image => image.ImagePerformers.Any(link => visiblePerformerIds.Contains(link.PerformerId))
                && !image.ImagePerformers.Any(link => performerIds.Contains(link.PerformerId))),
            RelatedFilterMode.None => query.Where(image => !image.ImagePerformers.Any(link => performerIds.Contains(link.PerformerId))),
            _ => query.Where(image => image.ImagePerformers.Any(link => performerIds.Contains(link.PerformerId))),
        };
    }

    /// <summary>
    /// Matches images by the galleries that contain them, reading the gallery filter as the gallery list does.
    /// A filter without conditions matches every gallery, so "at least one" means the image is in a gallery.
    /// Only galleries the reader may see count.
    /// </summary>
    public static async Task<IQueryable<Image>> ApplyGalleriesToImagesAsync(
        CoveContext db,
        IQueryable<Image> query,
        RelatedFilterCriterion<GalleryFilter>? criterion,
        CancellationToken ct = default)
    {
        if (criterion == null) return query;
        var galleryIds = await MatchingGalleryIdsAsync(db, criterion, ct);
        var visibleGalleryIds = db.Galleries.Select(gallery => gallery.Id);
        return Mode(criterion) switch
        {
            RelatedFilterMode.Every => query.Where(image => image.ImageGalleries.Any(link => visibleGalleryIds.Contains(link.GalleryId))
                && !image.ImageGalleries.Any(link => visibleGalleryIds.Contains(link.GalleryId) && !galleryIds.Contains(link.GalleryId))),
            RelatedFilterMode.None when !UsesLegacyNone(criterion) => query.Where(image => image.ImageGalleries.Any(link => visibleGalleryIds.Contains(link.GalleryId))
                && !image.ImageGalleries.Any(link => galleryIds.Contains(link.GalleryId))),
            RelatedFilterMode.None => query.Where(image => !image.ImageGalleries.Any(link => galleryIds.Contains(link.GalleryId))),
            _ => query.Where(image => image.ImageGalleries.Any(link => galleryIds.Contains(link.GalleryId))),
        };
    }

    public static async Task<IQueryable<Gallery>> ApplyImagesToGalleriesAsync(
        CoveContext db,
        IQueryable<Gallery> query,
        RelatedFilterCriterion<ImageFilter>? criterion,
        CancellationToken ct = default)
    {
        if (criterion == null) return query;
        var repository = new ImageRepository(db);
        async Task<IQueryable<int>> IdsAsync(ImageFilter? filter, FindFilter? findFilter)
            => (await repository.BuildFilteredQueryAsync(filter, findFilter, ct, allowReadScopeOptimization: false)).Query.Select(image => image.Id);

        var matchingIds = await MatchingIdsAsync(criterion, IdsAsync);
        var visibleImageIds = db.Images.Select(image => image.Id);
        return Mode(criterion) switch
        {
            RelatedFilterMode.Every => query.Where(gallery => gallery.ImageGalleries.Any(link => visibleImageIds.Contains(link.ImageId))
                && !gallery.ImageGalleries.Any(link => visibleImageIds.Contains(link.ImageId) && !matchingIds.Contains(link.ImageId))),
            RelatedFilterMode.None when !UsesLegacyNone(criterion) => query.Where(gallery => gallery.ImageGalleries.Any(link => visibleImageIds.Contains(link.ImageId))
                && !gallery.ImageGalleries.Any(link => matchingIds.Contains(link.ImageId))),
            RelatedFilterMode.None => query.Where(gallery => !gallery.ImageGalleries.Any(link => matchingIds.Contains(link.ImageId))),
            _ => query.Where(gallery => gallery.ImageGalleries.Any(link => matchingIds.Contains(link.ImageId))),
        };
    }

    public static async Task<IQueryable<Gallery>> ApplyVideosToGalleriesAsync(
        CoveContext db,
        IQueryable<Gallery> query,
        RelatedFilterCriterion<VideoFilter>? criterion,
        CancellationToken ct = default)
    {
        if (criterion == null) return query;
        var matchingIds = await MatchingVideoIdsAsync(db, criterion, false, ct);
        var visibleVideoIds = await VisibleVideoIdsAsync(db, ct);
        return Mode(criterion) switch
        {
            RelatedFilterMode.Every => query.Where(gallery => gallery.VideoGalleries.Any(link => visibleVideoIds.Contains(link.VideoId))
                && !gallery.VideoGalleries.Any(link => visibleVideoIds.Contains(link.VideoId) && !matchingIds.Contains(link.VideoId))),
            RelatedFilterMode.None when !UsesLegacyNone(criterion) => query.Where(gallery => gallery.VideoGalleries.Any(link => visibleVideoIds.Contains(link.VideoId))
                && !gallery.VideoGalleries.Any(link => matchingIds.Contains(link.VideoId))),
            RelatedFilterMode.None => query.Where(gallery => !gallery.VideoGalleries.Any(link => matchingIds.Contains(link.VideoId))),
            _ => query.Where(gallery => gallery.VideoGalleries.Any(link => matchingIds.Contains(link.VideoId))),
        };
    }

    private static async Task<IQueryable<int>> MatchingGalleryIdsAsync(
        CoveContext db,
        RelatedFilterCriterion<GalleryFilter> criterion,
        CancellationToken ct)
    {
        var repository = new GalleryRepository(db);
        async Task<IQueryable<int>> IdsAsync(GalleryFilter? filter, FindFilter? findFilter)
            => (await repository.BuildFilteredQueryAsync(filter, findFilter, ct)).Select(gallery => gallery.Id);

        return await MatchingIdsAsync(criterion, IdsAsync);
    }

    private static async Task<IQueryable<int>> MatchingIdsAsync<TFilter>(
        RelatedFilterCriterion<TFilter> criterion,
        Func<TFilter?, FindFilter?, Task<IQueryable<int>>> idsAsync) where TFilter : class, new()
    {
        if (criterion.ConditionOperator != RelatedFilterConditionOperator.Or || !HasEntityCondition(criterion))
            return await idsAsync(criterion.ObjectFilter, criterion.FindFilter);

        IQueryable<int>? union = null;
        if (!string.IsNullOrWhiteSpace(criterion.FindFilter?.Q))
            union = await idsAsync(null, criterion.FindFilter);
        if (criterion.ObjectFilter is { } filter)
        {
            foreach (var property in typeof(TFilter).GetProperties())
            {
                var value = property.GetValue(filter);
                if (!HasFilterValue(value)) continue;
                if (value is List<CustomFieldCriterion> customFields)
                {
                    foreach (var customField in customFields)
                    {
                        var single = new TFilter();
                        property.SetValue(single, new List<CustomFieldCriterion> { customField });
                        union = Union(union, await idsAsync(single, null));
                    }
                    continue;
                }
                var branch = new TFilter();
                property.SetValue(branch, value);
                union = Union(union, await idsAsync(branch, null));
            }
        }
        return union!;
    }

    public static async Task<IQueryable<Gallery>> ApplyToGalleriesAsync(
        CoveContext db,
        IQueryable<Gallery> query,
        RelatedFilterCriterion<PerformerFilter>? criterion,
        CancellationToken ct = default)
    {
        if (criterion == null) return query;
        var performerIds = await MatchingPerformerIdsAsync(db, criterion, ct);
        var visiblePerformerIds = await VisiblePerformerIdsAsync(db, ct);
        return Mode(criterion) switch
        {
            RelatedFilterMode.Every => query.Where(gallery => gallery.GalleryPerformers.Any(link => visiblePerformerIds.Contains(link.PerformerId))
                && !gallery.GalleryPerformers.Any(link => visiblePerformerIds.Contains(link.PerformerId) && !performerIds.Contains(link.PerformerId))),
            RelatedFilterMode.None when !UsesLegacyNone(criterion) => query.Where(gallery => gallery.GalleryPerformers.Any(link => visiblePerformerIds.Contains(link.PerformerId))
                && !gallery.GalleryPerformers.Any(link => performerIds.Contains(link.PerformerId))),
            RelatedFilterMode.None => query.Where(gallery => !gallery.GalleryPerformers.Any(link => performerIds.Contains(link.PerformerId))),
            _ => query.Where(gallery => gallery.GalleryPerformers.Any(link => performerIds.Contains(link.PerformerId))),
        };
    }

    /// <summary>
    /// Matches the performer a face stands for: its linked performer, or for an unlinked face the local
    /// performer of its materialized top suggestion. A face has at most one such performer, so "every"
    /// matches the same faces as "at least one".
    /// </summary>
    public static async Task<IQueryable<Face>> ApplyToFacesAsync(
        CoveContext db,
        IQueryable<Face> query,
        RelatedFilterCriterion<PerformerFilter>? criterion,
        CancellationToken ct = default)
    {
        if (criterion == null) return query;
        var performerIds = await MatchingPerformerIdsAsync(db, criterion, ct);
        var visiblePerformerIds = await VisiblePerformerIdsAsync(db, ct);

        // The stored top suggestion is the global one. Once this user has decided on it the row renders a
        // different suggestion (see FacesController.ResolveDecidedTopSuggestionsAsync), so the stored
        // performer is no longer the one the row shows and the face counts as having none; the
        // suggestion filters drop such a face the same way. No user has the id 0.
        var userId = db.CurrentPrincipalForReadOptimization?.UserId ?? 0;

        return Mode(criterion) switch
        {
            RelatedFilterMode.None when !UsesLegacyNone(criterion) => query.Where(face =>
                visiblePerformerIds.Any(id => id == (face.PerformerId ?? face.TopSuggestionLocalPerformerId))
                && !performerIds.Any(id => id == (face.PerformerId ?? face.TopSuggestionLocalPerformerId))
                && (face.PerformerId != null || !db.FaceSuggestionDecisions.Any(decision =>
                    decision.FaceId == face.Id && decision.UserId == userId && decision.PerformerId == face.TopSuggestionPerformerId))),
            RelatedFilterMode.None => query.Where(face =>
                !performerIds.Any(id => id == (face.PerformerId ?? face.TopSuggestionLocalPerformerId))
                || (face.PerformerId == null && db.FaceSuggestionDecisions.Any(decision =>
                    decision.FaceId == face.Id && decision.UserId == userId && decision.PerformerId == face.TopSuggestionPerformerId))),
            _ => query.Where(face =>
                performerIds.Any(id => id == (face.PerformerId ?? face.TopSuggestionLocalPerformerId))
                && (face.PerformerId != null || !db.FaceSuggestionDecisions.Any(decision =>
                    decision.FaceId == face.Id && decision.UserId == userId && decision.PerformerId == face.TopSuggestionPerformerId))),
        };
    }

    public static async Task<IQueryable<Audio>> ApplyToAudiosAsync(
        CoveContext db,
        IQueryable<Audio> query,
        RelatedFilterCriterion<PerformerFilter>? criterion,
        CancellationToken ct = default)
    {
        if (criterion == null) return query;
        var visiblePerformerIds = await VisiblePerformerIdsAsync(db, ct);
        var matchingLinks = await BuildMatchingAudioPerformerLinksAsync(db, criterion, visiblePerformerIds, ct);
        return ApplyAudioPerformerLinkMatch(query, visiblePerformerIds, matchingLinks, Mode(criterion), UsesLegacyNone(criterion));
    }

    private static async Task<IQueryable<AudioPerformer>> BuildMatchingAudioPerformerLinksAsync(
        CoveContext db,
        RelatedFilterCriterion<PerformerFilter> criterion,
        IQueryable<int> visiblePerformerIds,
        CancellationToken ct)
    {
        var visibleLinks = db.Set<AudioPerformer>().Where(link => visiblePerformerIds.Contains(link.PerformerId));
        var hasPerformerCondition = HasEntityCondition(criterion);
        var performerIds = hasPerformerCondition ? await MatchingPerformerIdsAsync(db, criterion, ct) : null;
        var occurrenceCriterion = criterion.PerformerOccurrenceTagsCriterion;
        ExpandedHierarchyCriterion? expandedOccurrenceTags = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(occurrenceCriterion))
        {
            expandedOccurrenceTags = await HierarchicalCriterionExpander.ExpandTagsAsync(db, occurrenceCriterion!, ct);
            occurrenceCriterion = expandedOccurrenceTags.Criterion;
        }

        IQueryable<AudioPerformer> matchingLinks;
        if (criterion.ConditionOperator == RelatedFilterConditionOperator.Or)
        {
            IQueryable<AudioPerformer>? union = null;
            if (hasPerformerCondition)
                union = visibleLinks.Where(link => performerIds!.Contains(link.PerformerId));
            if (HasMultiIdCondition(criterion.PerformerIdsCriterion))
                union = Union(union, ApplyAudioPerformerIdCriterion(visibleLinks, criterion.PerformerIdsCriterion!));
            if (HasMultiIdCondition(occurrenceCriterion))
                union = Union(union, ApplyAudioPerformerOccurrenceTagCriterion(
                    db,
                    visibleLinks,
                    occurrenceCriterion!,
                    expandedOccurrenceTags?.ValueGroups,
                    expandedOccurrenceTags?.RequiredIdGroups));
            matchingLinks = union ?? visibleLinks;
        }
        else
        {
            matchingLinks = visibleLinks;
            if (hasPerformerCondition)
                matchingLinks = matchingLinks.Where(link => performerIds!.Contains(link.PerformerId));
            if (HasMultiIdCondition(criterion.PerformerIdsCriterion))
                matchingLinks = ApplyAudioPerformerIdCriterion(matchingLinks, criterion.PerformerIdsCriterion!);
            if (HasMultiIdCondition(occurrenceCriterion))
                matchingLinks = ApplyAudioPerformerOccurrenceTagCriterion(
                    db,
                    matchingLinks,
                    occurrenceCriterion!,
                    expandedOccurrenceTags?.ValueGroups,
                    expandedOccurrenceTags?.RequiredIdGroups);
        }

        return matchingLinks;
    }

    private static IQueryable<Audio> ApplyAudioPerformerLinkMatch(
        IQueryable<Audio> query,
        IQueryable<int> visiblePerformerIds,
        IQueryable<AudioPerformer> matchingLinks,
        RelatedFilterMode mode,
        bool legacyNone)
        => mode switch
        {
            RelatedFilterMode.Every => query.Where(audio => audio.AudioPerformers.Any(link => visiblePerformerIds.Contains(link.PerformerId))
                && !audio.AudioPerformers.Any(link => visiblePerformerIds.Contains(link.PerformerId)
                    && !matchingLinks.Any(match => match.AudioId == link.AudioId && match.PerformerId == link.PerformerId))),
            RelatedFilterMode.None when !legacyNone => query.Where(audio => audio.AudioPerformers.Any(link => visiblePerformerIds.Contains(link.PerformerId))
                && !audio.AudioPerformers.Any(link => matchingLinks.Any(match => match.AudioId == link.AudioId && match.PerformerId == link.PerformerId))),
            RelatedFilterMode.None => query.Where(audio => !audio.AudioPerformers.Any(link => matchingLinks.Any(match => match.AudioId == link.AudioId && match.PerformerId == link.PerformerId))),
            _ => query.Where(audio => audio.AudioPerformers.Any(link => matchingLinks.Any(match => match.AudioId == link.AudioId && match.PerformerId == link.PerformerId))),
        };

    private static IQueryable<AudioPerformer> ApplyAudioPerformerIdCriterion(
        IQueryable<AudioPerformer> links,
        MultiIdCriterion criterion)
    {
        var ids = criterion.Value.Where(id => id > 0).Distinct().ToArray();
        if (criterion.Modifier == CriterionModifier.IsNull)
            links = links.Where(_ => false);
        else if (criterion.Modifier != CriterionModifier.NotNull && ids.Length > 0)
        {
            if (criterion.Modifier == CriterionModifier.Includes)
                links = links.Where(link => ids.Contains(link.PerformerId));
            else if (criterion.Modifier == CriterionModifier.IncludesAll)
            {
                foreach (var id in ids)
                    links = links.Where(link => link.PerformerId == id);
            }
            else if (criterion.Modifier == CriterionModifier.Excludes)
                links = links.Where(link => !ids.Contains(link.PerformerId));
            else if (criterion.Modifier == CriterionModifier.ExcludesAll)
                links = WhereNotAll(links, ids.Select(id => (Expression<Func<AudioPerformer, bool>>)(link => link.PerformerId == id)));
        }

        var excludedIds = criterion.Excludes?.Where(id => id > 0).Distinct().ToArray() ?? [];
        if (excludedIds.Length > 0)
            links = links.Where(link => !excludedIds.Contains(link.PerformerId));

        foreach (var requiredId in criterion.RequiredIds?.Where(id => id > 0).Distinct() ?? [])
            links = links.Where(link => link.PerformerId == requiredId);

        return links;
    }

    private static IQueryable<AudioPerformer> ApplyAudioPerformerOccurrenceTagCriterion(
        CoveContext db,
        IQueryable<AudioPerformer> links,
        MultiIdCriterion criterion,
        IReadOnlyList<int[]>? valueGroups,
        IReadOnlyList<int[]>? requiredIdGroups)
    {
        var applications = db.TagApplications.AsNoTracking()
            .Where(application => application.HostType == AffinityHostType.Audio
                && application.ContextType == "performer"
                && application.ContextId != null);
        var groups = valueGroups?.Where(group => group.Length > 0).ToArray()
            ?? criterion.Value.Where(tagId => tagId > 0).Select(tagId => new[] { tagId }).ToArray();
        var tagIds = groups.SelectMany(group => group).Distinct().ToArray();

        if (criterion.Modifier == CriterionModifier.IsNull)
            links = links.Where(link => !applications.Any(application =>
                application.HostId == link.AudioId && application.ContextId == link.PerformerId));
        else if (criterion.Modifier == CriterionModifier.NotNull)
            links = links.Where(link => applications.Any(application =>
                application.HostId == link.AudioId && application.ContextId == link.PerformerId));
        else if (tagIds.Length > 0)
        {
            if (criterion.Modifier == CriterionModifier.Includes)
                links = links.Where(link => applications.Any(application =>
                    application.HostId == link.AudioId
                    && application.ContextId == link.PerformerId
                    && tagIds.Contains(application.TagId)));
            else if (criterion.Modifier == CriterionModifier.IncludesAll)
            {
                foreach (var group in groups)
                    links = links.Where(link => applications.Any(application =>
                        application.HostId == link.AudioId
                        && application.ContextId == link.PerformerId
                        && group.Contains(application.TagId)));
            }
            else if (criterion.Modifier == CriterionModifier.Excludes)
                links = links.Where(link => !applications.Any(application =>
                    application.HostId == link.AudioId
                    && application.ContextId == link.PerformerId
                    && tagIds.Contains(application.TagId)));
            else if (criterion.Modifier == CriterionModifier.ExcludesAll)
                links = WhereNotAll(links, groups.Select(group => (Expression<Func<AudioPerformer, bool>>)(link => applications.Any(application =>
                    application.HostId == link.AudioId
                    && application.ContextId == link.PerformerId
                    && group.Contains(application.TagId)))));
        }

        var excludedTagIds = criterion.Excludes?.Where(tagId => tagId > 0).Distinct().ToArray() ?? [];
        if (excludedTagIds.Length > 0)
            links = links.Where(link => !applications.Any(application =>
                application.HostId == link.AudioId
                && application.ContextId == link.PerformerId
                && excludedTagIds.Contains(application.TagId)));

        var requiredGroups = requiredIdGroups is { Count: > 0 }
            ? requiredIdGroups
            : criterion.RequiredIds?.Where(tagId => tagId > 0).Distinct().Select(tagId => new[] { tagId }).ToArray() ?? [];
        foreach (var group in requiredGroups)
            links = links.Where(link => applications.Any(application =>
                application.HostId == link.AudioId
                && application.ContextId == link.PerformerId
                && group.Contains(application.TagId)));

        return links;
    }

    public static async Task<IQueryable<TextDocument>> ApplyToTextsAsync(
        CoveContext db,
        IQueryable<TextDocument> query,
        RelatedFilterCriterion<PerformerFilter>? criterion,
        CancellationToken ct = default)
    {
        if (criterion == null) return query;
        var performerIds = await MatchingPerformerIdsAsync(db, criterion, ct);
        var visiblePerformerIds = await VisiblePerformerIdsAsync(db, ct);
        return Mode(criterion) switch
        {
            RelatedFilterMode.Every => query.Where(text => text.TextPerformers.Any(link => visiblePerformerIds.Contains(link.PerformerId))
                && !text.TextPerformers.Any(link => visiblePerformerIds.Contains(link.PerformerId) && !performerIds.Contains(link.PerformerId))),
            RelatedFilterMode.None when !UsesLegacyNone(criterion) => query.Where(text => text.TextPerformers.Any(link => visiblePerformerIds.Contains(link.PerformerId))
                && !text.TextPerformers.Any(link => performerIds.Contains(link.PerformerId))),
            RelatedFilterMode.None => query.Where(text => !text.TextPerformers.Any(link => performerIds.Contains(link.PerformerId))),
            _ => query.Where(text => text.TextPerformers.Any(link => performerIds.Contains(link.PerformerId))),
        };
    }

    public static async Task<IQueryable<Performer>> ApplyToPerformersAsync(
        CoveContext db,
        IQueryable<Performer> query,
        RelatedFilterCriterion<VideoFilter>? criterion,
        CancellationToken ct = default)
    {
        if (criterion == null) return query;
        if (HasVideoAppearanceCondition(criterion))
        {
            var appearances = VisibleVideoAppearances(db, await VisibleVideoIdsAsync(db, ct));
            var matchingAppearances = await BuildMatchingPerformerVideoAppearancesAsync(db, criterion, appearances, ct);
            return ApplyAppearanceMatch(
                query,
                appearances.Select(link => link.PerformerId).Distinct(),
                matchingAppearances.Select(link => link.PerformerId).Distinct(),
                appearances
                    .Where(link => !matchingAppearances.Any(match => match.VideoId == link.VideoId && match.PerformerId == link.PerformerId))
                    .Select(link => link.PerformerId)
                    .Distinct(),
                Mode(criterion),
                UsesLegacyNone(criterion));
        }

        // Project the authorized relationship sets before applying them to the performer query. The raw link
        // projection has no independent visibility semantics; video authorization is enforced by the video-ID
        // subquery and performer authorization remains on the caller's performer query.
        var canUseUnfilteredVideoTree = db.CanReadVideoTagTreeWithoutAuthorizationFilters
            && UsesOnlyVideoTagFilter(criterion);
        var matchingVideoIds = await MatchingVideoIdsAsync(db, criterion, canUseUnfilteredVideoTree, ct);
        var links = db.Database.IsRelational()
            ? db.Set<UnfilteredVideoPerformerLink>()
            : db.Set<VideoPerformer>().Select(link => new UnfilteredVideoPerformerLink
            {
                VideoId = link.VideoId,
                PerformerId = link.PerformerId,
            });
        var matchingPerformerIds = links
            .Where(link => matchingVideoIds.Contains(link.VideoId))
            .Select(link => link.PerformerId)
            .Distinct();
        var mode = Mode(criterion);
        if (mode == RelatedFilterMode.AtLeastOne)
        {
            if (!canUseUnfilteredVideoTree)
            {
                var authorizedVideoIds = await matchingVideoIds.Distinct().ToArrayAsync(ct);
                matchingPerformerIds = links
                    .Where(link => authorizedVideoIds.Contains(link.VideoId))
                    .Select(link => link.PerformerId)
                    .Distinct();
            }
            return query.Where(performer => matchingPerformerIds.Contains(performer.Id));
        }
        if (mode == RelatedFilterMode.None && UsesLegacyNone(criterion))
            return query.Where(performer => !matchingPerformerIds.Contains(performer.Id));

        var visibleVideoIds = await VisibleVideoIdsAsync(db, ct);
        var visibleLinks = links
            .Where(link => visibleVideoIds.Contains(link.VideoId));
        var performersWithVisibleVideos = visibleLinks
            .Select(link => link.PerformerId)
            .Distinct();
        var performersWithNonMatchingVisibleVideos = visibleLinks
            .Where(link => !matchingVideoIds.Contains(link.VideoId))
            .Select(link => link.PerformerId)
            .Distinct();

        return mode switch
        {
            RelatedFilterMode.Every => query.Where(performer => performersWithVisibleVideos.Contains(performer.Id)
                && !performersWithNonMatchingVisibleVideos.Contains(performer.Id)),
            RelatedFilterMode.None when !UsesLegacyNone(criterion) => query.Where(performer => performersWithVisibleVideos.Contains(performer.Id)
                && !matchingPerformerIds.Contains(performer.Id)),
            _ => query,
        };
    }

    public static async Task<IQueryable<Performer>> ApplyAudioFilterToPerformersAsync(
        CoveContext db,
        IQueryable<Performer> query,
        RelatedFilterCriterion<AudioFilter>? criterion,
        CancellationToken ct = default)
    {
        if (criterion == null) return query;
        if (HasAudioAppearanceCondition(criterion))
        {
            var appearances = await VisibleAudioAppearancesAsync(db, ct);
            var matchingAppearances = await BuildMatchingPerformerAudioAppearancesAsync(db, criterion, appearances, ct);
            return ApplyAppearanceMatch(
                query,
                appearances.Select(link => link.PerformerId).Distinct(),
                matchingAppearances.Select(link => link.PerformerId).Distinct(),
                appearances
                    .Where(link => !matchingAppearances.Any(match => match.AudioId == link.AudioId && match.PerformerId == link.PerformerId))
                    .Select(link => link.PerformerId)
                    .Distinct(),
                Mode(criterion),
                UsesLegacyNone(criterion));
        }

        var matchingAudioIds = await MatchingAudioIdsAsync(db, criterion, ct);
        var links = db.Set<AudioPerformer>().AsNoTracking();
        var matchingPerformerIds = links
            .Where(link => matchingAudioIds.Contains(link.AudioId))
            .Select(link => link.PerformerId)
            .Distinct();
        var mode = Mode(criterion);
        if (mode == RelatedFilterMode.AtLeastOne)
            return query.Where(performer => matchingPerformerIds.Contains(performer.Id));
        if (mode == RelatedFilterMode.None && UsesLegacyNone(criterion))
            return query.Where(performer => !matchingPerformerIds.Contains(performer.Id));

        var visibleAudios = await AudioFilterQuery.BuildAsync(db, null, null, includeRelatedFilters: false, ct);
        var visibleAudioIds = visibleAudios.Select(audio => audio.Id);
        var visibleLinks = links.Where(link => visibleAudioIds.Contains(link.AudioId));
        var performersWithVisibleAudios = visibleLinks.Select(link => link.PerformerId).Distinct();
        var performersWithNonMatchingVisibleAudios = visibleLinks
            .Where(link => !matchingAudioIds.Contains(link.AudioId))
            .Select(link => link.PerformerId)
            .Distinct();

        return mode switch
        {
            RelatedFilterMode.Every => query.Where(performer => performersWithVisibleAudios.Contains(performer.Id)
                && !performersWithNonMatchingVisibleAudios.Contains(performer.Id)),
            RelatedFilterMode.None => query.Where(performer => performersWithVisibleAudios.Contains(performer.Id)
                && !matchingPerformerIds.Contains(performer.Id)),
            _ => query,
        };
    }

    // An appearance is one performer's link to one related video or audio. Conditions on it, such as the tags on
    // that performer's occurrence, must hold for the performer being listed rather than for anyone on the host, so
    // the performer side matches appearances instead of host ids whenever a criterion carries such a condition.
    private static bool HasVideoAppearanceCondition(RelatedFilterCriterion<VideoFilter> criterion)
        => criterion.AgeAtHostDateCriterion != null || HasMultiIdCondition(criterion.PerformerOccurrenceTagsCriterion);

    private static bool HasAudioAppearanceCondition(RelatedFilterCriterion<AudioFilter> criterion)
        => HasMultiIdCondition(criterion.PerformerOccurrenceTagsCriterion);

    private static async Task<IQueryable<int>> VisibleVideoIdsAsync(CoveContext db, CancellationToken ct)
    {
        var visibleVideos = await new VideoRepository(db).BuildFilteredQueryAsync(
            null,
            null,
            includeRelatedFilters: false,
            allowReadScopeOptimization: false,
            ct: ct);
        return visibleVideos.Select(video => video.Id);
    }

    private static IQueryable<VideoPerformer> VisibleVideoAppearances(CoveContext db, IQueryable<int> visibleVideoIds)
        => db.Set<VideoPerformer>().AsNoTracking().Where(link => visibleVideoIds.Contains(link.VideoId));

    private static async Task<IQueryable<AudioPerformer>> VisibleAudioAppearancesAsync(CoveContext db, CancellationToken ct)
    {
        var visibleAudios = await AudioFilterQuery.BuildAsync(db, null, null, includeRelatedFilters: false, ct);
        var visibleAudioIds = visibleAudios.Select(audio => audio.Id);
        return db.Set<AudioPerformer>().AsNoTracking().Where(link => visibleAudioIds.Contains(link.AudioId));
    }

    private static async Task<IQueryable<VideoPerformer>> BuildMatchingPerformerVideoAppearancesAsync(
        CoveContext db,
        RelatedFilterCriterion<VideoFilter> criterion,
        IQueryable<VideoPerformer> appearances,
        CancellationToken ct)
    {
        var matchingVideoIds = HasEntityCondition(criterion) ? await MatchingVideoIdsAsync(db, criterion, false, ct) : null;
        var occurrenceCriterion = criterion.PerformerOccurrenceTagsCriterion;
        var hasOccurrenceCondition = HasMultiIdCondition(occurrenceCriterion);
        ExpandedHierarchyCriterion? expandedOccurrenceTags = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(occurrenceCriterion))
        {
            expandedOccurrenceTags = await HierarchicalCriterionExpander.ExpandTagsAsync(db, occurrenceCriterion!, ct);
            occurrenceCriterion = expandedOccurrenceTags.Criterion;
        }

        if (criterion.ConditionOperator == RelatedFilterConditionOperator.Or)
        {
            IQueryable<VideoPerformer>? union = null;
            if (matchingVideoIds != null)
                union = appearances.Where(link => matchingVideoIds.Contains(link.VideoId));
            if (criterion.AgeAtHostDateCriterion != null)
                union = Union(union, ApplyVideoPerformerAgeCriterion(appearances, criterion.AgeAtHostDateCriterion));
            if (hasOccurrenceCondition)
                union = Union(union, ApplyVideoPerformerOccurrenceTagCriterion(
                    db,
                    appearances,
                    occurrenceCriterion!,
                    expandedOccurrenceTags?.ValueGroups,
                    expandedOccurrenceTags?.RequiredIdGroups));
            return union ?? appearances;
        }

        var matching = appearances;
        if (criterion.AgeAtHostDateCriterion != null)
            matching = ApplyVideoPerformerAgeCriterion(matching, criterion.AgeAtHostDateCriterion);
        if (hasOccurrenceCondition)
            matching = ApplyVideoPerformerOccurrenceTagCriterion(
                db,
                matching,
                occurrenceCriterion!,
                expandedOccurrenceTags?.ValueGroups,
                expandedOccurrenceTags?.RequiredIdGroups);
        return matchingVideoIds == null
            ? matching
            : IntersectAppearances(matching, appearances.Where(link => matchingVideoIds.Contains(link.VideoId)));
    }

    // Intersects the appearances meeting the appearance conditions with the appearances on matching hosts rather
    // than testing both on one link. PostgreSQL estimates the occurrence-tag conditions at a row or two; planned
    // together it then rescanned every matching video per appearance, taking 16 seconds for a video tag filter on a
    // 32,000-video library, and resolving the video ids into an array first was no better. Each side of a set
    // operation is planned on its own, where both are fast.
    private static IQueryable<TLink> IntersectAppearances<TLink>(IQueryable<TLink> meetingAppearanceConditions, IQueryable<TLink> onMatchingHosts)
        => meetingAppearanceConditions.Intersect(onMatchingHosts);

    private static async Task<IQueryable<AudioPerformer>> BuildMatchingPerformerAudioAppearancesAsync(
        CoveContext db,
        RelatedFilterCriterion<AudioFilter> criterion,
        CancellationToken ct)
        => await BuildMatchingPerformerAudioAppearancesAsync(db, criterion, await VisibleAudioAppearancesAsync(db, ct), ct);

    private static async Task<IQueryable<AudioPerformer>> BuildMatchingPerformerAudioAppearancesAsync(
        CoveContext db,
        RelatedFilterCriterion<AudioFilter> criterion,
        IQueryable<AudioPerformer> appearances,
        CancellationToken ct)
    {
        var matchingAudioIds = HasEntityCondition(criterion) ? await MatchingAudioIdsAsync(db, criterion, ct) : null;
        var occurrenceCriterion = criterion.PerformerOccurrenceTagsCriterion;
        var hasOccurrenceCondition = HasMultiIdCondition(occurrenceCriterion);
        ExpandedHierarchyCriterion? expandedOccurrenceTags = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(occurrenceCriterion))
        {
            expandedOccurrenceTags = await HierarchicalCriterionExpander.ExpandTagsAsync(db, occurrenceCriterion!, ct);
            occurrenceCriterion = expandedOccurrenceTags.Criterion;
        }

        var occurrenceMatches = hasOccurrenceCondition
            ? ApplyAudioPerformerOccurrenceTagCriterion(
                db,
                appearances,
                occurrenceCriterion!,
                expandedOccurrenceTags?.ValueGroups,
                expandedOccurrenceTags?.RequiredIdGroups)
            : appearances;
        if (matchingAudioIds == null)
            return occurrenceMatches;

        var audioMatches = appearances.Where(link => matchingAudioIds.Contains(link.AudioId));
        return criterion.ConditionOperator == RelatedFilterConditionOperator.Or
            ? audioMatches.Union(occurrenceMatches)
            : IntersectAppearances(occurrenceMatches, audioMatches);
    }

    /// <summary>
    /// Keeps performers by their appearances. Every and None require at least one visible appearance, as the
    /// host-id modes do; the legacy None does not.
    /// </summary>
    private static IQueryable<Performer> ApplyAppearanceMatch(
        IQueryable<Performer> query,
        IQueryable<int> performersWithAppearances,
        IQueryable<int> performersWithMatchingAppearances,
        IQueryable<int> performersWithNonMatchingAppearances,
        RelatedFilterMode mode,
        bool legacyNone)
        => mode switch
        {
            RelatedFilterMode.Every => query.Where(performer => performersWithAppearances.Contains(performer.Id)
                && !performersWithNonMatchingAppearances.Contains(performer.Id)),
            RelatedFilterMode.None when !legacyNone => query.Where(performer => performersWithAppearances.Contains(performer.Id)
                && !performersWithMatchingAppearances.Contains(performer.Id)),
            RelatedFilterMode.None => query.Where(performer => !performersWithMatchingAppearances.Contains(performer.Id)),
            _ => query.Where(performer => performersWithMatchingAppearances.Contains(performer.Id)),
        };

    private static async Task<IQueryable<int>> MatchingAudioIdsAsync(
        CoveContext db,
        RelatedFilterCriterion<AudioFilter> criterion,
        CancellationToken ct)
    {
        if (criterion.ConditionOperator == RelatedFilterConditionOperator.Or)
        {
            IQueryable<Audio>? union = null;
            if (!string.IsNullOrWhiteSpace(criterion.FindFilter?.Q))
                union = await AudioFilterQuery.BuildAsync(db, null, criterion.FindFilter, includeRelatedFilters: false, ct);
            if (criterion.ObjectFilter != null)
            {
                foreach (var property in typeof(AudioFilter).GetProperties())
                {
                    var value = property.GetValue(criterion.ObjectFilter);
                    if (!HasFilterValue(value)) continue;
                    if (property.Name == nameof(AudioFilter.CustomFieldCriteria))
                    {
                        foreach (var customFieldCriterion in criterion.ObjectFilter.CustomFieldCriteria)
                        {
                            var branch = await AudioFilterQuery.BuildAsync(db,
                                new AudioFilter { CustomFieldCriteria = [customFieldCriterion] }, null, false, ct);
                            union = union == null ? branch : union.Union(branch);
                        }
                        continue;
                    }
                    var branchFilter = new AudioFilter();
                    property.SetValue(branchFilter, value);
                    var branchQuery = await AudioFilterQuery.BuildAsync(db, branchFilter, null, false, ct);
                    union = union == null ? branchQuery : union.Union(branchQuery);
                }
            }
            if (union != null) return union.Select(audio => audio.Id);
        }

        var audios = await AudioFilterQuery.BuildAsync(db, criterion.ObjectFilter, criterion.FindFilter, includeRelatedFilters: false, ct);
        return audios.Select(audio => audio.Id);
    }

    private static async Task<IQueryable<int>> MatchingPerformerIdsAsync(
        CoveContext db,
        RelatedFilterCriterion<PerformerFilter> criterion,
        CancellationToken ct)
    {
        if (criterion.ConditionOperator == RelatedFilterConditionOperator.Or)
        {
            IQueryable<Performer>? union = null;
            var repository = new PerformerRepository(db);
            if (!string.IsNullOrWhiteSpace(criterion.FindFilter?.Q))
                union = await repository.BuildFilteredQueryAsync(null, criterion.FindFilter, false, false, ct);
            if (criterion.ObjectFilter != null)
            {
                foreach (var property in typeof(PerformerFilter).GetProperties())
                {
                    var value = property.GetValue(criterion.ObjectFilter);
                    if (!HasFilterValue(value)) continue;
                    if (property.Name == nameof(PerformerFilter.CustomFieldCriteria))
                    {
                        foreach (var customFieldCriterion in criterion.ObjectFilter.CustomFieldCriteria)
                        {
                            var customFieldBranch = await repository.BuildFilteredQueryAsync(
                                new PerformerFilter { CustomFieldCriteria = [customFieldCriterion] }, null, false, false, ct);
                            union = union == null ? customFieldBranch : union.Union(customFieldBranch);
                        }
                        continue;
                    }
                    if (property.Name == nameof(PerformerFilter.RemoteIdCriterion)
                        && HasFilterValue(criterion.ObjectFilter.RemoteIdValueCriterion)) continue;
                    var branchFilter = new PerformerFilter();
                    property.SetValue(branchFilter, value);
                    if (property.Name == nameof(PerformerFilter.RemoteIdValueCriterion))
                        branchFilter.RemoteIdCriterion = criterion.ObjectFilter.RemoteIdCriterion;
                    var branch = await repository.BuildFilteredQueryAsync(branchFilter, null, false, false, ct);
                    union = union == null ? branch : union.Union(branch);
                }
            }
            if (union != null) return union.Select(performer => performer.Id);
        }
        var performers = await new PerformerRepository(db).BuildFilteredQueryAsync(
            criterion.ObjectFilter,
            criterion.FindFilter,
            includeRelatedFilters: false,
            allowReadScopeOptimization: false,
            ct: ct);
        return performers.Select(performer => performer.Id);
    }

    private static bool HasEntityCondition<TFilter>(RelatedFilterCriterion<TFilter> criterion) where TFilter : class
        => !string.IsNullOrWhiteSpace(criterion.FindFilter?.Q)
            || criterion.ObjectFilter != null && typeof(TFilter).GetProperties().Any(property => HasFilterValue(property.GetValue(criterion.ObjectFilter)));

    private static bool HasFilterValue(object? value)
        => value switch
        {
            null => false,
            string text => !string.IsNullOrWhiteSpace(text),
            System.Collections.IEnumerable sequence => sequence.Cast<object>().Any(),
            _ => true,
        };

    private static async Task<IQueryable<int>> VisiblePerformerIdsAsync(CoveContext db, CancellationToken ct)
    {
        var performers = await new PerformerRepository(db).BuildFilteredQueryAsync(
            null,
            null,
            includeRelatedFilters: false,
            allowReadScopeOptimization: false,
            ct: ct);
        return performers.Select(performer => performer.Id);
    }

    private static async Task<IQueryable<int>> MatchingVideoIdsAsync(
        CoveContext db,
        RelatedFilterCriterion<VideoFilter> criterion,
        bool ignoreAuthorizationFilters,
        CancellationToken ct)
    {
        var repository = new VideoRepository(db);
        if (criterion.ConditionOperator == RelatedFilterConditionOperator.Or)
        {
            IQueryable<Video>? union = null;
            if (!string.IsNullOrWhiteSpace(criterion.FindFilter?.Q))
                union = await repository.BuildFilteredQueryAsync(null, criterion.FindFilter, false, false, ct);
            if (criterion.ObjectFilter != null)
            {
                foreach (var property in typeof(VideoFilter).GetProperties())
                {
                    var value = property.GetValue(criterion.ObjectFilter);
                    if (!HasFilterValue(value)) continue;
                    if (property.Name == nameof(VideoFilter.CustomFieldCriteria))
                    {
                        foreach (var customFieldCriterion in criterion.ObjectFilter.CustomFieldCriteria)
                        {
                            var customFieldBranch = await repository.BuildFilteredQueryAsync(
                                new VideoFilter { CustomFieldCriteria = [customFieldCriterion] }, null, false, false, ct);
                            union = union == null ? customFieldBranch : union.Union(customFieldBranch);
                        }
                        continue;
                    }
                    if (property.Name == nameof(VideoFilter.RemoteIdCriterion)
                        && HasFilterValue(criterion.ObjectFilter.RemoteIdValueCriterion)) continue;
                    var branchFilter = new VideoFilter();
                    property.SetValue(branchFilter, value);
                    if (property.Name == nameof(VideoFilter.RemoteIdValueCriterion))
                        branchFilter.RemoteIdCriterion = criterion.ObjectFilter.RemoteIdCriterion;
                    var branch = await repository.BuildFilteredQueryAsync(branchFilter, null, false, false, ct);
                    union = union == null ? branch : union.Union(branch);
                }
            }
            if (union != null)
                return (ignoreAuthorizationFilters ? union.IgnoreQueryFilters() : union).Select(video => video.Id);
        }
        var videos = await repository.BuildFilteredQueryAsync(criterion.ObjectFilter, criterion.FindFilter, false, false, ct);
        return (ignoreAuthorizationFilters ? videos.IgnoreQueryFilters() : videos).Select(video => video.Id);
    }

    private static bool UsesOnlyVideoTagFilter(RelatedFilterCriterion<VideoFilter> criterion)
    {
        if (criterion.FindFilter != null || criterion.ObjectFilter?.TagsCriterion == null)
            return false;

        return typeof(VideoFilter).GetProperties()
            .Where(property => property.Name != nameof(VideoFilter.TagsCriterion))
            .All(property => !HasFilterValue(property.GetValue(criterion.ObjectFilter)));
    }
}
