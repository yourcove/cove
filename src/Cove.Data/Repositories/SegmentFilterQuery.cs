using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Repositories;

/// <summary>
/// The predicates of a <see cref="SegmentFilter"/> on bare segments, shared by the segment library and
/// by "related segments" matching on video lists, so both read every field the same way. Each
/// condition is a separate step so a caller can require all of them or any of them. A field that does
/// not narrow the segments adds no step.
/// </summary>
public static class SegmentFilterQuery
{
    /// <summary>Conditions on where a segment is hosted: the videos the segment library lists from.</summary>
    public static async Task<IReadOnlyList<Func<IQueryable<Segment>, IQueryable<Segment>>>> BuildHostConditionsAsync(
        CoveContext db, SegmentFilter filter, CancellationToken ct)
    {
        var conditions = new List<Func<IQueryable<Segment>, IQueryable<Segment>>>();
        if (filter.HostId.HasValue)
        {
            var hostId = filter.HostId.Value;
            conditions.Add(segments => segments.Where(segment => segment.HostId == hostId));
        }
        else if (filter.VideoIds is { Count: > 0 } videoIds)
        {
            conditions.Add(segments => segments.Where(segment => videoIds.Contains(segment.HostId)));
        }
        if (filter.ExcludeVideoIds is { Count: > 0 } excludeVideoIds)
            conditions.Add(segments => segments.Where(segment => !excludeVideoIds.Contains(segment.HostId)));
        if (filter.VideosCriterion?.Value is { Count: > 0 } criterionVideoIds)
            conditions.Add(segments => segments.Where(segment => criterionVideoIds.Contains(segment.HostId)));
        if (filter.VideosCriterion?.Excludes is { Count: > 0 } criterionExcludedVideoIds)
            conditions.Add(segments => segments.Where(segment => !criterionExcludedVideoIds.Contains(segment.HostId)));

        var videoTagIds = await ExpandTagIdsAsync(db, filter.VideoTagIds, filter.VideoTagDepth, ct);
        if (filter.VideoTagsCriterion is { } videoTagsCriterion)
            videoTagIds = [.. videoTagIds, .. await ExpandTagIdsAsync(db, videoTagsCriterion.Value, videoTagsCriterion.Depth, ct)];
        if (videoTagIds.Count > 0)
        {
            var effectiveVideoTags = EffectiveHostTagQuery.ForHostType(db, AffinityHostType.Video);
            conditions.Add(segments => segments.Where(segment => effectiveVideoTags.Any(tag => tag.HostId == segment.HostId && videoTagIds.Contains(tag.TagId))));
        }
        return conditions;
    }

    /// <summary>Conditions on the segment itself: its source, kind, tag, timing, performers and so on.</summary>
    public static async Task<IReadOnlyList<Func<IQueryable<Segment>, IQueryable<Segment>>>> BuildSegmentConditionsAsync(
        CoveContext db, SegmentFilter filter, CancellationToken ct)
    {
        var conditions = new List<Func<IQueryable<Segment>, IQueryable<Segment>>>();
        void Add(Func<IQueryable<Segment>, IQueryable<Segment>> condition) => conditions.Add(condition);

        if (filter.Ids is { Count: > 0 } ids)
            Add(segments => segments.Where(segment => ids.Contains(segment.Id)));
        if (filter.ExcludeIds is { Count: > 0 } excludeIds)
            Add(segments => segments.Where(segment => !excludeIds.Contains(segment.Id)));

        var tagIds = await ExpandTagIdsAsync(db, filter.TagIds, filter.TagDepth, ct);
        if (tagIds.Count > 0)
            Add(segments => segments.Where(segment => segment.TagId.HasValue && tagIds.Contains(segment.TagId.Value)));
        if (HasMultiIdCondition(filter.TagsCriterion))
        {
            // A segment carries one tag, so the tags criterion is the single-id case the studio helper covers.
            var tagsCriterion = filter.TagsCriterion!;
            var expandedTags = HierarchicalCriterionExpander.RequiresExpansion(tagsCriterion)
                ? await HierarchicalCriterionExpander.ExpandTagsAsync(db, tagsCriterion, ct)
                : null;
            Add(segments => FilterHelpers.ApplyStudioCriterion(segments, expandedTags?.Criterion ?? tagsCriterion, segment => segment.TagId, expandedTags?.ValueGroups, expandedTags?.RequiredIdGroups));
        }

        if (filter.SourceKey is { } sourceKey)
            Add(segments => segments.Where(segment => segment.SourceKey == sourceKey));
        if (filter.SourceKeyCriterion is { } sourceKeyCriterion)
            Add(segments => FilterHelpers.ApplyString(segments, sourceKeyCriterion, segment => segment.SourceKey));
        if (filter.KindCriterion is { } kindCriterion)
            Add(segments => FilterHelpers.ApplyString(segments, kindCriterion, segment => segment.Kind));
        switch (filter.SourceCategory?.Trim().ToLowerInvariant())
        {
            case "extensions":
                Add(segments => segments.Where(segment => segment.SourceKey.StartsWith("ext:")));
                break;
            case "user":
                Add(segments => segments.Where(segment => segment.SourceKey == "user"));
                break;
        }

        if (filter.RefIds is { Count: > 0 } refIds)
            Add(segments => segments.Where(segment => segment.RefId.HasValue
                && refIds.Contains(segment.RefId.Value)
                && segment.Kind != null
                && segment.Kind.ToLower() == "face"));
        if (filter.FacesCriterion?.Value is { Count: > 0 } faceIds)
        {
            var faceRefIds = faceIds.Select(id => (long)id).ToList();
            Add(segments => segments.Where(segment => segment.RefId.HasValue
                && faceRefIds.Contains(segment.RefId.Value)
                && segment.Kind != null
                && segment.Kind.ToLower() == "face"));
        }
        if (filter.FacesCriterion?.Excludes is { Count: > 0 } excludedFaceIds)
        {
            var excludedFaceRefIds = excludedFaceIds.Select(id => (long)id).ToList();
            Add(segments => segments.Where(segment => !(segment.RefId.HasValue
                && excludedFaceRefIds.Contains(segment.RefId.Value)
                && segment.Kind != null
                && segment.Kind.ToLower() == "face")));
        }

        if (filter.Tagged is { } tagged)
            Add(segments => tagged
                ? segments.Where(segment => segment.TagId != null)
                : segments.Where(segment => segment.TagId == null));

        if (filter.MinConfidence is { } minConfidence)
            Add(segments => segments.Where(segment => segment.Confidence.HasValue && segment.Confidence.Value >= minConfidence));
        if (filter.ConfidenceCriterion is { } confidenceCriterion)
            Add(segments => FilterHelpers.ApplyNullableDouble(segments, confidenceCriterion, segment => (double?)segment.Confidence));
        if (filter.MinDurationSec is { } minDurationSec)
            Add(segments => segments.Where(segment => ((segment.EndSec ?? segment.StartSec) - segment.StartSec) >= minDurationSec));
        if (filter.DurationCriterion is { } durationCriterion)
            Add(segments => FilterHelpers.ApplyDouble(segments, durationCriterion, segment => (segment.EndSec ?? segment.StartSec) - segment.StartSec));

        if (filter.TitleCriterion is { } titleCriterion)
            Add(segments => FilterHelpers.ApplyString(segments, titleCriterion, segment => segment.Title));
        if (filter.SourceRunIdCriterion is { } sourceRunIdCriterion)
            Add(segments => FilterHelpers.ApplyString(segments, sourceRunIdCriterion, segment => segment.SourceRunId));
        if (filter.ColorHintCriterion is { } colorHintCriterion)
            Add(segments => FilterHelpers.ApplyString(segments, colorHintCriterion, segment => segment.ColorHint));
        if (filter.HasImageCriterion is { } hasImageCriterion)
            Add(segments => FilterHelpers.ApplyBool(segments, hasImageCriterion, segment => segment.ImageBlobId != null && segment.ImageBlobId != string.Empty));
        if (filter.HasPayloadCriterion is { } hasPayloadCriterion)
            Add(segments => FilterHelpers.ApplyBool(segments, hasPayloadCriterion, segment => segment.Payload != null));
        if (filter.StartSecCriterion is { } startSecCriterion)
            Add(segments => FilterHelpers.ApplyDouble(segments, startSecCriterion, segment => segment.StartSec));
        if (filter.EndSecCriterion is { } endSecCriterion)
            Add(segments => FilterHelpers.ApplyDouble(segments, endSecCriterion, segment => segment.EndSec ?? segment.StartSec));
        if (filter.CreatedAtCriterion is { } createdAtCriterion)
            Add(segments => FilterHelpers.ApplyTimestamp(segments, createdAtCriterion, segment => segment.CreatedAt));
        if (filter.UpdatedAtCriterion is { } updatedAtCriterion)
            Add(segments => FilterHelpers.ApplyTimestamp(segments, updatedAtCriterion, segment => segment.UpdatedAt));

        // A segment belongs to a performer through its face (RefId is a face of theirs) or directly (a
        // "performer" segment whose RefId is the performer). Resolving those ref ids first keeps the
        // condition on the bare segments.
        var performerIds = (filter.PerformerIds ?? []).Concat(filter.PerformersCriterion?.Value ?? []).Where(id => id > 0).Distinct().ToList();
        if (performerIds.Count > 0)
        {
            var (faceRefIds, performerRefIds) = await LoadPerformerRefIdsAsync(db, performerIds, ct);
            Add(segments => segments.Where(segment => segment.RefId.HasValue
                && (faceRefIds.Contains(segment.RefId.Value)
                    || (performerRefIds.Contains(segment.RefId.Value) && segment.Kind != null && segment.Kind.ToLower() == "performer"))));
        }
        if (filter.PerformersCriterion?.Excludes is { Count: > 0 } excludedPerformerIds)
        {
            var (faceRefIds, performerRefIds) = await LoadPerformerRefIdsAsync(db, excludedPerformerIds, ct);
            Add(segments => segments.Where(segment => !(segment.RefId.HasValue
                && (faceRefIds.Contains(segment.RefId.Value)
                    || (performerRefIds.Contains(segment.RefId.Value) && segment.Kind != null && segment.Kind.ToLower() == "performer")))));
        }

        return conditions;
    }

    /// <summary>
    /// The names of the fields a "related segments" condition cannot use: the related host already
    /// decides where the segments come from, and the video title needs the segment library's joins.
    /// </summary>
    public static IReadOnlyList<string> UnsupportedRelatedFields(SegmentFilter filter, SegmentHostType hostType)
    {
        var fields = new List<string>();
        if (filter.HostType.HasValue && filter.HostType != hostType) fields.Add(nameof(SegmentFilter.HostType));
        if (filter.HostId.HasValue) fields.Add(nameof(SegmentFilter.HostId));
        if (filter.VideoIds is { Count: > 0 }) fields.Add(nameof(SegmentFilter.VideoIds));
        if (filter.ExcludeVideoIds is { Count: > 0 }) fields.Add(nameof(SegmentFilter.ExcludeVideoIds));
        if (filter.VideosCriterion != null) fields.Add(nameof(SegmentFilter.VideosCriterion));
        if (filter.VideoTagIds is { Count: > 0 }) fields.Add(nameof(SegmentFilter.VideoTagIds));
        if (filter.VideoTagsCriterion != null) fields.Add(nameof(SegmentFilter.VideoTagsCriterion));
        if (filter.VideoTitleCriterion != null) fields.Add(nameof(SegmentFilter.VideoTitleCriterion));
        return fields;
    }

    private static bool HasMultiIdCondition(MultiIdCriterion? criterion)
        => criterion != null && (criterion.Modifier is CriterionModifier.IsNull or CriterionModifier.NotNull
            || criterion.Value.Any(id => id > 0)
            || criterion.Excludes?.Any(id => id > 0) == true
            || criterion.RequiredIds?.Any(id => id > 0) == true);

    /// <summary>
    /// The segment ref ids that resolve to these performers: the readable faces assigned to a readable one
    /// of them, and the readable performers themselves.
    /// </summary>
    private static async Task<(List<long> FaceRefIds, List<long> PerformerRefIds)> LoadPerformerRefIdsAsync(
        CoveContext db, IReadOnlyCollection<int> performerIds, CancellationToken ct)
    {
        var performerRefIds = await db.Performers.AsNoTracking()
            .Where(performer => performerIds.Contains(performer.Id))
            .Select(performer => (long)performer.Id)
            .ToListAsync(ct);
        var faceRefIds = await db.Faces.AsNoTracking()
            .Where(face => face.PerformerId.HasValue
                && performerIds.Contains(face.PerformerId.Value)
                && db.Performers.Any(performer => performer.Id == face.PerformerId))
            .Select(face => (long)face.Id)
            .ToListAsync(ct);
        return (faceRefIds, performerRefIds);
    }

    /// <summary>Flat tag ids, with the descendants of each tag added when the depth asks for them.</summary>
    private static async Task<List<int>> ExpandTagIdsAsync(CoveContext db, IReadOnlyList<int>? tagIds, int? depth, CancellationToken ct)
    {
        var ids = (tagIds ?? []).Where(id => id > 0).Distinct().ToList();
        if (ids.Count == 0 || depth != -1)
            return ids;

        var expanded = await HierarchicalCriterionExpander.ExpandTagsAsync(db,
            new MultiIdCriterion { Value = ids, Modifier = CriterionModifier.Includes, Depth = -1 }, ct);
        return expanded.Criterion.Value.ToList();
    }
}
