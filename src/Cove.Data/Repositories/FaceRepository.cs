using System.Linq.Expressions;
using Cove.Core.Entities;
using Cove.Core.Enums;
using Cove.Core.Interfaces;
using Cove.Data.Services;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Repositories;

public class FaceRepository : IFaceRepository
{
    // The faces list caps a page like the other entity lists.
    private const int MaxPerPage = ListPaging.MaxPerPage;

    private readonly CoveContext _db;
    public FaceRepository(CoveContext db) => _db = db;

    private async Task<IQueryable<Face>> BuildQueryAsync(FaceFilter filter, string? search, CancellationToken ct)
    {
        // The list always renders the linked performer, so the navigation is included regardless of
        // FaceFilter.IncludePerformer.
        var baseQuery = _db.Faces
            .AsNoTracking()
            .Include(face => face.Performer)
            .AsQueryable();

        var query = FullTextSearchHelpers.Apply(_db, baseQuery, search);

        // Postgres full-text matches only the face's own SearchVector, which holds neither the linked nor the
        // suggested performer's name. Union the faces that show a matching performer: linked, or suggested. The
        // suggestion also matches on its stored name, because a reference match may have no local performer.
        if (SearchQuery.Parse(search) is { } parsed)
        {
            var performerMatches = FullTextSearchHelpers.PerformerMatches(parsed);
            var matchingPerformerIds = _db.Performers.Where(performerMatches).Select(performer => (int?)performer.Id);
            var suggested = WithShownTopSuggestion(baseQuery);
            query = FullTextSearchHelpers.UnionMatchesById(
                baseQuery,
                query,
                baseQuery
                    .Where(face => face.Performer != null)
                    .Where(FullTextSearchHelpers.On((Face face) => face.Performer!, performerMatches)),
                suggested.Where(face => matchingPerformerIds.Contains(face.TopSuggestionLocalPerformerId)),
                suggested
                    .Where(face => face.TopSuggestionPerformerName != null)
                    .Where(FullTextSearchHelpers.On((Face face) => face.TopSuggestionPerformerName!, FullTextSearchHelpers.NameMatches(parsed))));
        }

        if (filter.PrimarySourceKeys != null && filter.PrimarySourceKeys.Count > 0)
            query = query.Where(face => face.PrimarySourceKey != null && filter.PrimarySourceKeys.Contains(face.PrimarySourceKey));
        if (filter.Ids != null && filter.Ids.Count > 0)
            query = query.Where(face => filter.Ids.Contains(face.Id));
        if (filter.HasPerformer.HasValue)
            query = filter.HasPerformer.Value
                ? query.Where(face => face.PerformerId != null)
                : query.Where(face => face.PerformerId == null);
        if (filter.Ignored.HasValue)
            query = query.Where(face => face.Ignored == filter.Ignored.Value);

        if (filter.PerformerId.HasValue)
            query = query.Where(face => face.PerformerId == filter.PerformerId.Value);

        // The single-FK multi-id helper: a face links to at most one performer.
        query = FilterHelpers.ApplyStudioCriterion(query, filter.PerformersCriterion, face => face.PerformerId);
        query = FilterHelpers.ApplyBool(query, filter.LinkedCriterion, face => face.PerformerId != null);
        query = FilterHelpers.ApplyBool(query, filter.IgnoredCriterion, face => face.Ignored);
        if (filter.SuspiciousCriterion is { } suspicious)
        {
            var faceIds = SuspiciousFindings(_db).Select(finding => finding.FaceId);
            query = suspicious.Value ? query.Where(face => faceIds.Contains(face.Id)) : query.Where(face => !faceIds.Contains(face.Id));
        }
        query = await RelatedFilterQuery.ApplyToFacesAsync(_db, query, filter.PerformerFilterCriterion, ct);

        // A merged face is absorbed into its surviving target, so it must never surface in the faces list
        // — regardless of IsMerged / MergedIntoFaceId. Otherwise a cluster appears twice (the merged
        // "loser" plus its target) and per-performer counts/numbering look wrong. The tombstone row is
        // retained only for AI re-scan redirect and un-merge; it is intentionally invisible to the list.
        query = query.Where(face => face.MergedIntoFaceId == null);

        query = FilterHelpers.ApplyString(query, filter.LabelCriterion, face => face.Label);
        query = FilterHelpers.ApplyString(query, filter.PrimarySourceKeyCriterion, face => face.PrimarySourceKey);
        query = await FaceQueryHelpers.ApplyAppearancePathCriterionAsync(_db, query, filter.PathCriterion, ct);
        query = FilterHelpers.ApplyInt(query, filter.DetectionCountCriterion, face => face.DetectionCount);
        query = FilterHelpers.ApplyInt(query, filter.AppearanceCountCriterion, face => face.AppearanceCount);
        query = FilterHelpers.ApplyInt(query, filter.FrameSampleCountCriterion, face => face.FrameSampleCount);
        query = FilterHelpers.ApplyInt(query, filter.VideoCountCriterion, face => face.VideoCount);
        query = FilterHelpers.ApplyInt(query, filter.ImageCountCriterion, face => face.ImageCount);
        query = query.ApplyCustomFieldCriteria(_db, CustomFieldEntityTypes.Face, null, filter.CustomFieldCriteria);
        query = FilterHelpers.ApplyBool(query, filter.HasCoverCriterion, face => face.CoverBlobId != null && face.CoverBlobId != "");
        query = FilterHelpers.ApplyBool(query, filter.HasSuggestionCriterion, NeedsPerformerCheck(_db)
            ? face => face.TopSuggestionPerformerId != null
                && (face.TopSuggestionLocalPerformerId == null || _db.Performers.Any(performer => performer.Id == face.TopSuggestionLocalPerformerId))
            : face => face.TopSuggestionPerformerId != null);

        var hasTopSuggestionFilter = filter.MinSuggestionConfidence.HasValue
            || filter.SuggestionConfidenceCriterion != null
            || filter.TopSuggestionPerformersCriterion != null;
        if (hasTopSuggestionFilter)
        {
            // Suggestion confidence and suggested-performer are filtered and sorted directly on the
            // materialized Face.TopSuggestion* columns, so this stays an indexed, paginated SQL query
            // no matter how many unlinked faces exist. (This branch previously loaded every matching
            // face and computed suggestions for all of them on the request thread — the O(N) cost.)

            var suggestionQuery = WithShownTopSuggestion(query);

            suggestionQuery = FilterHelpers.ApplyStudioCriterion(suggestionQuery, filter.TopSuggestionPerformersCriterion, face => face.TopSuggestionLocalPerformerId);

            if (filter.MinSuggestionConfidence.HasValue)
            {
                var min = NormalizeConfidenceThreshold((float)filter.MinSuggestionConfidence.Value);
                suggestionQuery = suggestionQuery.Where(face => face.TopSuggestionConfidence >= min);
            }

            suggestionQuery = ApplyStoredConfidenceCriterion(suggestionQuery, filter.SuggestionConfidenceCriterion);
            return suggestionQuery;
        }
        return query;
    }

    public async Task<(IReadOnlyList<Face> Items, int TotalCount)> FindAsync(FaceFilter? filter, FindFilter? findFilter, CancellationToken ct = default)
    {
        using var relativeDates = RelativeDateEvaluation.Begin();
        filter ??= new FaceFilter();
        var search = findFilter?.Q;
        var sort = findFilter?.Sort;
        var descending = findFilter?.Direction == SortDirection.Desc;

        var query = await BuildQueryAsync(filter, search, ct);
        query = await FilterExpressionQuery.ApplyAsync(query, filter.Expression, async (source, leaf) =>
        {
            var matches = await BuildQueryAsync(leaf, leaf.SearchText, ct);
            return source.Where(item => matches.Any(match => match.Id == item.Id));
        });

        // sort=suggestion_confidence orders by the stored TopSuggestionConfidence (see ApplyFaceSort), so
        // the page is paginated in SQL and the top suggestion is read straight off the materialized
        // columns — no per-request suggestion compute.
        var sortedQuery = !filter.MinSuggestionConfidence.HasValue && filter.SuggestionConfidenceCriterion == null
            && filter.TopSuggestionPerformersCriterion == null && FullTextSearchHelpers.ShouldOrderByRelevance(_db, search, sort)
            // A performer's name is not in the search vector, so faces matched by it all rank the same. Put the linked
            // ones first, or newer suggestions push them out of a short result such as the merge dialog's.
            ? FullTextSearchHelpers.OrderByRelevance(_db, query, search, face => face.PerformerId != null)
            : ApplyFaceSort(_db, query, sort, descending, findFilter?.Seed);

        return await PageAsync(sortedQuery, findFilter, ct);
    }

    private static IQueryable<FaceAssignmentFinding> SuspiciousFindings(CoveContext db)
        => SuspiciousFaceFindings.Suspicious(db, db.CurrentPrincipalForReadOptimization?.UserId ?? 0);

    /// <summary>Whether this sort key orders by the number of suspicious appearances, which not every user may see.</summary>
    internal static bool SortsBySuspiciousAppearances(string? sort)
        => sort?.Trim().StartsWith("suspicious_count", StringComparison.OrdinalIgnoreCase) == true;

    private static bool NeedsPerformerCheck(CoveContext db)
        => FaceTopSuggestionService.NeedsPerformerCheck(db.CurrentPrincipalForReadOptimization);

    /// <summary>The faces whose stored top suggestion is the one the current user sees on them.</summary>
    private IQueryable<Face> WithShownTopSuggestion(IQueryable<Face> query)
    {
        // Only unlinked faces carry a materialized suggestion.
        query = query.Where(face => face.PerformerId == null && face.TopSuggestionPerformerId != null);

        // The materialized columns hold the *global* top suggestion, so a face whose cached top this
        // user has already decided on (rejected/accepted) no longer shows that performer — see
        // FacesController.ResolveDecidedTopSuggestionsAsync. Matching those faces on the stored value
        // would contradict the suggestion the row actually renders, so keep them out.
        if (_db.CurrentPrincipalForReadOptimization?.UserId is int decisionUserId)
            query = query.Where(face => !_db.FaceSuggestionDecisions.Any(decision =>
                decision.FaceId == face.Id
                && decision.UserId == decisionUserId
                && decision.PerformerId == face.TopSuggestionPerformerId));

        // The list leaves out a suggested local performer the user cannot read, so no search or filter may reveal it.
        if (NeedsPerformerCheck(_db))
            query = query.Where(face => face.TopSuggestionLocalPerformerId == null
                || _db.Performers.Any(performer => performer.Id == face.TopSuggestionLocalPerformerId));

        return query;
    }

    private static async Task<(IReadOnlyList<Face> Items, int TotalCount)> PageAsync(IQueryable<Face> sortedQuery, FindFilter? findFilter, CancellationToken ct)
    {
        var perPage = findFilter?.PerPage ?? 25;

        // Short-circuit for count-only requests (perPage <= 0)
        if (perPage <= 0)
            return (Array.Empty<Face>(), await sortedQuery.CountAsync(ct));

        perPage = Math.Min(perPage, MaxPerPage);
        var page = Math.Max(findFilter?.Page ?? 1, 1);
        var totalCount = await sortedQuery.CountAsync(ct);
        var items = await sortedQuery
            .Skip((page - 1) * perPage)
            .Take(perPage)
            .ToListAsync(ct);

        return (items, totalCount);
    }

    private static IQueryable<Face> ApplyFaceSort(CoveContext db, IQueryable<Face> query, string? sort, bool descending, int? seed = null)
    {
        var rawSort = (sort ?? string.Empty).Trim();
        if (FilterHelpers.TryParseCustomFieldSort(rawSort, out _, out _))
            return query.ApplyCustomFieldSort(db, CustomFieldEntityTypes.Face, rawSort, descending);

        var normalized = rawSort.ToLowerInvariant();

        // Back-compat: older clients baked the direction into the sort key (e.g. "video_count_desc",
        // "label_asc"). Strip the trailing direction suffix and let it drive the descending flag so the
        // single-key sorts + the shared asc/desc toggle behave the same as every other list in the app.
        if (normalized.EndsWith("_asc", StringComparison.Ordinal))
        {
            normalized = normalized[..^"_asc".Length];
            descending = false;
        }
        else if (normalized.EndsWith("_desc", StringComparison.Ordinal))
        {
            normalized = normalized[..^"_desc".Length];
            descending = true;
        }

        return normalized switch
        {
            "label" => OrderFacesBy(query, face => NaturalSort.Key(face.Label ?? (face.Performer != null ? face.Performer.Name : string.Empty)), descending),
            "performer_name" => descending
                ? query.OrderByDescending(face => NaturalSort.Key(face.Performer != null ? face.Performer.Name : string.Empty)).ThenByDescending(face => NaturalSort.Key(face.Label)).ThenByDescending(face => face.Id)
                : query.OrderBy(face => NaturalSort.Key(face.Performer != null ? face.Performer.Name : string.Empty)).ThenBy(face => NaturalSort.Key(face.Label)).ThenBy(face => face.Id),
            "primary_source_key" => OrderFacesBy(query, face => face.PrimarySourceKey ?? string.Empty, descending),
            "ignored" => OrderFacesBy(query, face => face.Ignored, descending),
            "merged" => OrderFacesBy(query, face => face.MergedIntoFaceId != null, descending),
            "cover_present" => OrderFacesBy(query, face => face.CoverBlobId != null && face.CoverBlobId != string.Empty, descending),
            "detection_count" => OrderFacesBy(query, face => face.DetectionCount, descending),
            "appearance_count" => OrderFacesBy(query, face => face.AppearanceCount, descending),
            "frame_sample_count" => OrderFacesBy(query, face => face.FrameSampleCount, descending),
            "video_count" => OrderFacesBy(query, face => face.VideoCount, descending),
            "image_count" => OrderFacesBy(query, face => face.ImageCount, descending),
            // One join, because a count for each face would check every finding again.
            "suspicious_count" => OrderBySuspicious(query.LeftJoin(
                    SuspiciousFindings(db).GroupBy(finding => finding.FaceId).Select(group => new { FaceId = group.Key, Count = group.Count() }),
                    face => face.Id, group => group.FaceId,
                    (face, group) => new CountedFace { Face = face, Count = (int?)group!.Count ?? 0 }), descending),
            "random" => SeededRandomOrdering.OrderBy(query, seed, face => face.Id, descending),
            "created" or "created_at" => OrderFacesBy(query, face => face.CreatedAt, descending),
            "updated" or "updated_at" => OrderFacesBy(query, face => face.UpdatedAt, descending),
            // Composite "best ordering" sort used as the default surface; intentionally direction-agnostic.
            "appearance" => query.OrderBy(face => face.MergedIntoFaceId != null).ThenByDescending(face => face.AppearanceCount).ThenByDescending(face => face.FrameSampleCount).ThenBy(face => face.Label).ThenBy(face => face.Id),
            // Suggestion review ordering: unlinked faces with the strongest suggestions first; direction-agnostic.
            // Match the cards' half-up rounding. Keep namesakes separate and ignore refresh timestamps.
            // A suggestion the user cannot read sorts as if the face had none, so its place does not reveal it.
            "suggestion_confidence" when NeedsPerformerCheck(db) => query
                // One join, because a subquery would run again for each of the sort keys.
                .LeftJoin(db.Performers, face => face.TopSuggestionLocalPerformerId, performer => (int?)performer.Id,
                    (face, performer) => new { Face = face, Shown = face.TopSuggestionLocalPerformerId == null || performer != null })
                .OrderBy(row => row.Face.PerformerId != null)
                .ThenByDescending(row => Math.Floor(((row.Shown ? row.Face.TopSuggestionConfidence : null) ?? -1f) + 0.5))
                .ThenBy(row => NaturalSort.Key(row.Shown ? row.Face.TopSuggestionPerformerName : null))
                .ThenBy(row => row.Shown ? row.Face.TopSuggestionPerformerId : null)
                .ThenBy(row => row.Face.Id)
                .Select(row => row.Face),
            "suggestion_confidence" => query.OrderBy(face => face.PerformerId != null)
                .ThenByDescending(face => Math.Floor((face.TopSuggestionConfidence ?? -1f) + 0.5))
                .ThenBy(face => NaturalSort.Key(face.TopSuggestionPerformerName))
                .ThenBy(face => face.TopSuggestionPerformerId)
                .ThenBy(face => face.Id),
            _ => query.OrderBy(face => face.MergedIntoFaceId != null).ThenByDescending(face => face.AppearanceCount).ThenByDescending(face => face.FrameSampleCount).ThenBy(face => face.Label).ThenBy(face => face.Id),
        };
    }

    private sealed class CountedFace
    {
        public required Face Face { get; init; }
        public int Count { get; init; }
    }

    private static IQueryable<Face> OrderBySuspicious(IQueryable<CountedFace> query, bool descending)
        => (descending
            ? query.OrderByDescending(row => row.Count).ThenByDescending(row => row.Face.Id)
            : query.OrderBy(row => row.Count).ThenBy(row => row.Face.Id)).Select(row => row.Face);

    private static IQueryable<Face> OrderFacesBy<TKey>(IQueryable<Face> query, Expression<Func<Face, TKey>> keySelector, bool descending)
        => descending
            ? query.OrderByDescending(keySelector).ThenByDescending(face => face.Id)
            : query.OrderBy(keySelector).ThenBy(face => face.Id);

    // The older minSuggestionConfidence parameter is a percent, or a 0..1 fraction from older clients.
    private static float NormalizeConfidenceThreshold(float confidence)
        => confidence <= 1f ? confidence * 100f : confidence;

    // Translates the suggestion-confidence criterion onto the stored Face.TopSuggestionConfidence column
    // so filtering happens in SQL. The criterion is always a percent: unlike minSuggestionConfidence, a
    // value of at most 1 is not a fraction, so that "greater than 1" means one percent.
    //
    // Cards show the confidence rounded to a whole percent (half up), so every mode compares that shown
    // value: "equals 92" matches a stored 92.4, and "greater than 92" leaves it out. Each comparison
    // of the rounded value becomes a bound on the stored one: rounded >= n exactly when
    // stored >= ceil(n) - 0.5, and rounded <= n exactly when stored < floor(n) + 0.5.
    private static IQueryable<Face> ApplyStoredConfidenceCriterion(IQueryable<Face> query, DoubleCriterion? criterion)
    {
        if (criterion is null)
            return query;

        static float ShownAtLeast(double percent) => (float)(Math.Ceiling(percent) - 0.5);
        static float ShownAbove(double percent) => (float)(Math.Floor(percent) + 0.5);

        var value = criterion.Value;
        // Only the between modes have a second value; equality compares the first alone even if one is sent.
        var isRange = criterion.Modifier is CriterionModifier.Between or CriterionModifier.NotBetween && criterion.Value2.HasValue;
        var lo = isRange ? Math.Min(value, criterion.Value2!.Value) : value;
        var hi = isRange ? Math.Max(value, criterion.Value2!.Value) : value;
        var from = ShownAtLeast(lo);
        var until = ShownAbove(hi);

        switch (criterion.Modifier)
        {
            case CriterionModifier.IsNull:
                // A materialized suggestion is required upstream, so "is null" matches nothing.
                return query.Where(face => face.TopSuggestionPerformerId == null);
            case CriterionModifier.NotNull:
                return query;
            case CriterionModifier.Equals:
            case CriterionModifier.Between when criterion.Value2.HasValue:
                // An equality with a fractional value gives from > until and so matches nothing.
                return query.Where(face => face.TopSuggestionConfidence >= from && face.TopSuggestionConfidence < until);
            case CriterionModifier.NotEquals:
            case CriterionModifier.NotBetween when criterion.Value2.HasValue:
                return query.Where(face => face.TopSuggestionConfidence < from || face.TopSuggestionConfidence >= until);
            case CriterionModifier.Between or CriterionModifier.NotBetween:
                return query;
            case CriterionModifier.LessThan:
                // Shown below n means shown at most ceil(n) - 1.
                var below = ShownAtLeast(value);
                return query.Where(face => face.TopSuggestionConfidence < below);
            default:
                // Greater than, the default, is strict like less than: shown above n means shown at
                // least floor(n) + 1, so "greater than 90" leaves out faces shown as 90%.
                var above = ShownAbove(value);
                return query.Where(face => face.TopSuggestionConfidence >= above);
        }
    }

    public async Task<IReadOnlyList<Face>> FindFacesAsync(FaceFilter filter, bool tracking = false, CancellationToken ct = default)
    {
        IQueryable<Face> query = filter.IncludePerformer
            ? _db.Faces.Include(f => f.Performer!).ThenInclude(p => p.RemoteIds)
            : _db.Faces.AsQueryable();

        if (filter.PrimarySourceKeys != null && filter.PrimarySourceKeys.Count > 0)
            query = query.Where(f => f.PrimarySourceKey != null && filter.PrimarySourceKeys.Contains(f.PrimarySourceKey));
        if (filter.Ids != null && filter.Ids.Count > 0)
            query = query.Where(f => filter.Ids.Contains(f.Id));
        if (filter.HasPerformer.HasValue)
            query = filter.HasPerformer.Value
                ? query.Where(f => f.PerformerId != null)
                : query.Where(f => f.PerformerId == null);
        if (filter.PerformerId is int performerId)
            query = query.Where(f => f.PerformerId == performerId);
        if (filter.Ignored.HasValue)
            query = query.Where(f => f.Ignored == filter.Ignored.Value);
        if (filter.IsMerged.HasValue)
            query = filter.IsMerged.Value
                ? query.Where(f => f.MergedIntoFaceId != null)
                : query.Where(f => f.MergedIntoFaceId == null);

        if (!tracking)
            query = query.AsNoTracking();

        return await query.ToListAsync(ct);
    }

    public async Task<Face?> GetFaceAsync(int faceId, bool tracking = true, CancellationToken ct = default)
    {
        var query = _db.Faces.AsQueryable();
        if (!tracking)
            query = query.AsNoTracking();
        return await query.FirstOrDefaultAsync(f => f.Id == faceId, ct);
    }

    public async Task<bool> FaceExistsAsync(int faceId, CancellationToken ct = default)
        => await _db.Faces.AnyAsync(f => f.Id == faceId, ct);

    public void AddFace(Face face) => _db.Faces.Add(face);

    public async Task<IReadOnlyList<FaceAppearance>> FindAppearancesAsync(FaceAppearanceFilter filter, CancellationToken ct = default)
    {
        var query = _db.FaceAppearances.AsQueryable();

        if (filter.HostType.HasValue)
            query = query.Where(a => a.HostType == filter.HostType.Value);
        if (filter.HostId.HasValue)
            query = query.Where(a => a.HostId == filter.HostId.Value);
        if (filter.SourceKey != null)
            query = query.Where(a => a.SourceKey == filter.SourceKey);
        if (filter.FaceIds != null && filter.FaceIds.Count > 0)
            query = query.Where(a => filter.FaceIds.Contains(a.FaceId));

        return await query.AsNoTracking().ToListAsync(ct);
    }

    public void AddAppearance(FaceAppearance appearance) => _db.FaceAppearances.Add(appearance);

    public void RemoveAppearances(IEnumerable<FaceAppearance> appearances) => _db.FaceAppearances.RemoveRange(appearances);

    public async Task UpdateAppearanceFaceIdAsync(string sourceKey, IReadOnlyList<int> oldFaceIds, int newFaceId, CancellationToken ct = default)
    {
        // Tracked update (not ExecuteUpdate) so it works on any provider and commits with the
        // caller's SaveChangesAsync alongside the rest of a face merge.
        var appearances = await _db.FaceAppearances
            .Where(a => a.SourceKey == sourceKey && oldFaceIds.Contains(a.FaceId))
            .ToListAsync(ct);
        foreach (var appearance in appearances)
            appearance.FaceId = newFaceId;
    }

    public async Task<int> ReassignAppearancesByRunAsync(string sourceKey, int oldFaceId, IReadOnlyCollection<string> runIds, int newFaceId, CancellationToken ct = default)
    {
        if (runIds.Count == 0)
            return 0;

        var appearances = await _db.FaceAppearances
            .Where(a => a.SourceKey == sourceKey && a.FaceId == oldFaceId && a.SourceRunId != null && runIds.Contains(a.SourceRunId))
            .ToListAsync(ct);
        foreach (var appearance in appearances)
            appearance.FaceId = newFaceId;
        return appearances.Count;
    }

    public async Task<int> SaveChangesAsync(CancellationToken ct = default)
        => await _db.SaveChangesAsync(ct);
}
