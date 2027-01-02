using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Repositories;

public static class AudioFilterQuery
{
    public static async Task<IQueryable<Audio>> BuildAsync(
        CoveContext db,
        AudioFilter? filter,
        FindFilter? findFilter,
        bool includeRelatedFilters = true,
        CancellationToken ct = default,
        FilterExpression<AudioFilter>? expression = null)
    {
        using var relativeDates = RelativeDateEvaluation.Begin();
        ExpandedHierarchyCriterion? expandedTags = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(filter?.TagsCriterion))
        {
            expandedTags = await HierarchicalCriterionExpander.ExpandTagsAsync(db, filter!.TagsCriterion!, ct);
            filter.TagsCriterion = expandedTags.Criterion;
        }

        ExpandedHierarchyCriterion? expandedStudios = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(filter?.StudiosCriterion))
        {
            expandedStudios = await HierarchicalCriterionExpander.ExpandStudiosAsync(db, filter!.StudiosCriterion!, ct);
            filter.StudiosCriterion = expandedStudios.Criterion;
        }

        ExpandedHierarchyCriterion? expandedPerformerTags = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(filter?.PerformerTagsCriterion))
        {
            expandedPerformerTags = await HierarchicalCriterionExpander.ExpandTagsAsync(db, filter!.PerformerTagsCriterion!, ct);
            filter.PerformerTagsCriterion = expandedPerformerTags.Criterion;
        }

        var audioBase = db.Audios.AsNoTracking().AsQueryable();
        var query = ApplySearch(db, audioBase, findFilter?.Q);
        if (!string.IsNullOrWhiteSpace(filter?.SearchText))
            query = ApplySearch(db, query, filter.SearchText);
        query = ApplyFilter(db, query, filter, expandedTags?.ValueGroups, expandedTags?.RequiredIdGroups, expandedStudios?.ValueGroups, expandedStudios?.RequiredIdGroups, expandedPerformerTags?.ValueGroups);
        query = await GroupMembershipQuery.ApplyAsync(db, query, filter?.GroupsCriterion, GroupMembershipQuery.Audios, ct);
        query = includeRelatedFilters
            ? await RelatedFilterQuery.ApplyToAudiosAsync(db, query, filter?.PerformerFilterCriterion, ct)
            : query;
        if (!FilterExpressionQuery.TryValidate(expression, out var expressionError))
            throw new ArgumentException(expressionError, nameof(expression));
        return expression is { Children.Count: > 0 }
            ? await ApplyExpressionAsync(db, audioBase, query, expression, includeRelatedFilters, ct)
            : query;
    }

    private static IQueryable<Audio> ApplySearch(CoveContext db, IQueryable<Audio> audioBase, string? search)
    {
        var audioText = FullTextSearchHelpers.Apply(db, audioBase, search);
        var query = FullTextSearchHelpers.ApplyRelationalMatches(audioText, audioBase, search,
            tagSelectors: [audio => audio.AudioTags.Where(link => link.Tag != null).Select(link => link.Tag!)],
            performerSelectors: [audio => audio.AudioPerformers.Where(link => link.Performer != null).Select(link => link.Performer!)]);
        return FullTextSearchHelpers.ApplyFilePathMatch(query, audioBase, search, audio => audio.Files);
    }

    // OR, NOT and just-one branches start from root rather than from their group's input, so each one
    // names only its own conditions instead of repeating everything applied before the group.
    private static async Task<IQueryable<Audio>> ApplyExpressionAsync(
        CoveContext db,
        IQueryable<Audio> root,
        IQueryable<Audio> input,
        FilterExpression<AudioFilter> group,
        bool includeRelatedFilters,
        CancellationToken ct)
    {
        async Task<IQueryable<Audio>> ApplyNodeAsync(IQueryable<Audio> source, FilterExpressionNode<AudioFilter> node)
            => node.Filter != null
                ? await ApplyLeafAsync(source, node.Filter)
                : await ApplyExpressionAsync(db, root, source, node.Group!, includeRelatedFilters, ct);

        async Task<IQueryable<Audio>> ApplyLeafAsync(IQueryable<Audio> source, AudioFilter leaf)
        {
            var matches = await BuildAsync(db, leaf, null, includeRelatedFilters, ct);
            return source.Where(audio => matches.Any(match => match.Id == audio.Id));
        }

        if (group.Operator == FilterExpressionOperator.And)
        {
            var distinctPerformerScope = group.RelatedScope?.MatchMode == RelatedScopeMatchMode.Distinct
                && string.Equals(group.RelatedScope.FilterKey, nameof(AudioFilter.PerformerFilterCriterion), StringComparison.OrdinalIgnoreCase);
            var current = distinctPerformerScope
                ? await RelatedFilterQuery.ApplyDistinctAudioPerformersAsync(
                    db, input, group.Children.Select(child => child.Filter!.PerformerFilterCriterion!).ToArray(), ct)
                : input;
            foreach (var child in group.Children)
            {
                current = await ApplyNodeAsync(current, child);
            }
            return current;
        }
        if (group.Operator == FilterExpressionOperator.Not)
            return FilterExpressionQuery.MatchingNone(input, await ApplyNodeAsync(root, group.Children[0]));
        var branches = new List<IQueryable<Audio>>(group.Children.Count);
        foreach (var child in group.Children)
            branches.Add(await ApplyNodeAsync(root, child));
        return group.Operator == FilterExpressionOperator.JustOne
            ? FilterExpressionQuery.MatchingExactlyOne(input, branches)
            : FilterExpressionQuery.MatchingAny(root, input, branches);
    }

    private static IQueryable<Audio> ApplyFilter(CoveContext db, IQueryable<Audio> query, AudioFilter? filter, IReadOnlyList<int[]>? tagGroups, IReadOnlyList<int[]>? requiredTagGroups, IReadOnlyList<int[]>? studioGroups, IReadOnlyList<int[]>? requiredStudioGroups, IReadOnlyList<int[]>? performerTagGroups)
    {
        if (filter == null) return query;
        var userId = EngagementQueryHelpers.CurrentUserId(db);
        query = EngagementQueryHelpers.ApplyRatingCriterion(db, query, userId, RatingHostType.Audio, filter.RatingCriterion);
        query = EngagementQueryHelpers.ApplyLastRatedCriterion(db, query, RatingHostType.Audio, filter.LastRatedAtCriterion);
        query = EngagementQueryHelpers.ApplyFavoriteCriterion(db, query, userId, AffinityHostType.Audio, filter.FavoriteCriterion);
        query = EngagementQueryHelpers.ApplySaveForLaterCriterion(db, query, userId, AffinityHostType.Audio, filter.SaveForLaterCriterion);
        query = EngagementQueryHelpers.ApplyAffinityIntCriterion(db, query, userId, AffinityHostType.Audio, nameof(UserEntityAffinity.ViewCount), filter.PlayCountCriterion);
        query = EngagementQueryHelpers.ApplyAffinityIntCriterion(db, query, userId, AffinityHostType.Audio, nameof(UserEntityAffinity.LikeCount), filter.LikeCounterCriterion);
        query = EngagementQueryHelpers.ApplyLikedAtCriterion(db, query, InteractionHostType.Audio, filter.LikedAtCriterion);
        query = EngagementQueryHelpers.ApplyAffinityDoubleAsIntCriterion(db, query, userId, AffinityHostType.Audio, nameof(UserEntityAffinity.TotalConsumedSec), filter.PlayDurationCriterion);
        query = EngagementQueryHelpers.ApplyAffinityTimestampCriterion(db, query, userId, AffinityHostType.Audio, nameof(UserEntityAffinity.LastConsumedAt), filter.LastPlayedAtCriterion);
        query = FilterHelpers.ApplyString(query, filter.TitleCriterion, audio => audio.Title);
        query = FilterHelpers.ApplyString(query, filter.CodeCriterion, audio => audio.Code);
        query = FilterHelpers.ApplyString(query, filter.DetailsCriterion, audio => audio.Details);
        query = FilterHelpers.ApplyFilePath(query, filter.PathCriterion, audio => audio.Files);
        query = FilterHelpers.ApplyStringCollection(query, filter.FormatCriterion, audio => audio.Files.Select(file => file.Format));
        query = FilterHelpers.ApplyStringCollection(query, filter.AudioCodecCriterion, audio => audio.Files.Select(file => file.AudioCodec));
        query = FilterHelpers.ApplyStringCollection(query, filter.UrlCriterion, audio => audio.Urls.Select(url => url.Url));
        query = FilterHelpers.ApplyBool(query, filter.OrganizedCriterion, audio => audio.Organized);
        query = FilterHelpers.ApplyBool(query, filter.HasVideoFilesCriterion, audio => audio.HasVideoFiles);
        query = FilterHelpers.ApplyBool(query, filter.HasCoverCriterion, audio => audio.ImageBlobId != null && audio.ImageBlobId != string.Empty);
        query = FilterHelpers.ApplyDate(query, filter.DateCriterion, audio => audio.Date);
        query = FilterHelpers.ApplyInt(query, filter.DurationCriterion, audio => (int)audio.MaxDuration);
        query = FilterHelpers.ApplyLong(query, filter.BitRateCriterion, audio => audio.MaxBitRate);
        query = FilterHelpers.ApplyLong(query, filter.FileSizeCriterion, audio => audio.MaxFileSize);
        query = FilterHelpers.ApplyNullableTimestamp(query, filter.FileModTimeCriterion, audio => audio.MaxFileModTime);
        query = FilterHelpers.ApplyInt(query, filter.FileCountCriterion, audio => audio.FileCount);
        query = FilterHelpers.ApplyInt(query, filter.TrackCountCriterion, audio => audio.Tracks.Count);
        query = FilterHelpers.ApplyStringCollection(query, filter.TrackTitleCriterion, audio => audio.Tracks.Select(track => track.Title));
        query = FilterHelpers.ApplyInt(query, filter.SampleRateCriterion, audio => audio.Files.Max(file => file.SampleRate) ?? 0);
        query = FilterHelpers.ApplyInt(query, filter.ChannelsCriterion, audio => audio.Files.Max(file => file.Channels) ?? 0);
        query = ApplyEffectiveTagCountCriterion(db, query, filter.TagCountCriterion);
        query = FilterHelpers.ApplyInt(query, filter.PerformerCountCriterion, audio => audio.AudioPerformers.Count);
        query = ApplyAudioTagCriterion(db, query, filter.TagsCriterion, tagGroups, requiredTagGroups);
        query = FilterHelpers.ApplyMultiId(query, filter.PerformersCriterion, audio => audio.AudioPerformers.Select(link => link.PerformerId));
        query = PerformerOccurrenceTagQuery.Apply(db, query, AffinityHostType.Audio, filter.PerformerTagsCriterion, GetIncludedPerformerIds(filter), performerTagGroups);
        query = FilterHelpers.ApplyStudioCriterion(query, filter.StudiosCriterion, audio => audio.StudioId, studioGroups, requiredStudioGroups);
        query = FilterHelpers.ApplyTimestamp(query, filter.CreatedAtCriterion, audio => audio.CreatedAt);
        query = FilterHelpers.ApplyTimestamp(query, filter.UpdatedAtCriterion, audio => audio.UpdatedAt);
        return query.ApplyCustomFieldCriteria(db, CustomFieldEntityTypes.Audio, filter.CustomFieldCriterion, filter.CustomFieldCriteria);
    }

    private static IQueryable<Audio> ApplyEffectiveTagCountCriterion(CoveContext db, IQueryable<Audio> query, IntCriterion? criterion)
    {
        if (criterion == null) return query;
        var tags = EffectiveHostTagQuery.ForHostType(db, AffinityHostType.Audio);
        return FilterHelpers.ApplyInt(query, criterion, audio => tags.Where(tag => tag.HostId == audio.Id).Select(tag => tag.TagId).Distinct().Count());
    }

    private static IQueryable<Audio> ApplyAudioTagCriterion(CoveContext db, IQueryable<Audio> query, MultiIdCriterion? criterion, IReadOnlyList<int[]>? valueGroups, IReadOnlyList<int[]>? requiredGroups)
    {
        if (criterion == null) return query;
        var tags = EffectiveHostTagQuery.ForHostType(db, AffinityHostType.Audio);
        if (criterion.Modifier == CriterionModifier.IsNull) query = query.Where(audio => !tags.Any(tag => tag.HostId == audio.Id));
        else if (criterion.Modifier == CriterionModifier.NotNull) query = query.Where(audio => tags.Any(tag => tag.HostId == audio.Id));
        else
        {
            var ids = criterion.Value.Where(id => id > 0).Distinct().ToArray();
            if (ids.Length > 0)
                query = criterion.Modifier switch
                {
                    CriterionModifier.Excludes => query.Where(audio => !tags.Any(tag => tag.HostId == audio.Id && ids.Contains(tag.TagId))),
                    CriterionModifier.ExcludesAll when valueGroups is { Count: > 0 } => ApplyTagGroups(query, tags, valueGroups, true),
                    CriterionModifier.IncludesAll when valueGroups is { Count: > 0 } => ApplyTagGroups(query, tags, valueGroups, false),
                    CriterionModifier.ExcludesAll => ApplyTagGroups(query, tags, ids.Select(id => new[] { id }).ToArray(), true),
                    CriterionModifier.IncludesAll => ApplyTagGroups(query, tags, ids.Select(id => new[] { id }).ToArray(), false),
                    _ => query.Where(audio => tags.Any(tag => tag.HostId == audio.Id && ids.Contains(tag.TagId))),
                };
        }
        var excluded = criterion.Excludes?.Where(id => id > 0).Distinct().ToArray() ?? [];
        if (excluded.Length > 0) query = query.Where(audio => !tags.Any(tag => tag.HostId == audio.Id && excluded.Contains(tag.TagId)));
        var required = criterion.RequiredIds?.Where(id => id > 0).Distinct().Select(id => new[] { id }).ToArray() ?? [];
        if (required.Length > 0) query = ApplyTagGroups(query, tags, required, false);
        if (requiredGroups is { Count: > 0 }) query = ApplyTagGroups(query, tags, requiredGroups, false);
        return query;
    }

    private static IQueryable<Audio> ApplyTagGroups(IQueryable<Audio> query, IQueryable<EffectiveHostTagRow> tags, IReadOnlyList<int[]> groups, bool excludeAll)
    {
        var matching = query;
        foreach (var group in groups)
        {
            var ids = group.Distinct().ToArray();
            matching = matching.Where(audio => tags.Any(tag => tag.HostId == audio.Id && ids.Contains(tag.TagId)));
        }
        return excludeAll ? query.Where(audio => !matching.Any(match => match.Id == audio.Id)) : matching;
    }

    private static int[] GetIncludedPerformerIds(AudioFilter filter)
    {
        var ids = new HashSet<int>();
        if (filter.PerformersCriterion?.Value is { Count: > 0 } && filter.PerformersCriterion.Modifier is CriterionModifier.Includes or CriterionModifier.IncludesAll) ids.UnionWith(filter.PerformersCriterion.Value.Where(id => id > 0));
        if (filter.PerformersCriterion?.RequiredIds is { Count: > 0 }) ids.UnionWith(filter.PerformersCriterion.RequiredIds.Where(id => id > 0));
        return ids.ToArray();
    }
}
