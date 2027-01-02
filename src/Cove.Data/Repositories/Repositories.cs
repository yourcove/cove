using Microsoft.EntityFrameworkCore;
using NpgsqlTypes;
using System.Linq.Expressions;
using Regex = System.Text.RegularExpressions.Regex;
using RegexOptions = System.Text.RegularExpressions.RegexOptions;
using PermissionKeys = Cove.Core.Auth.Permissions;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Core.Common;
using Cove.Data.Services;

namespace Cove.Data.Repositories;

public class PerformerRepository : IPerformerRepository
{
    private readonly CoveContext _db;
    public PerformerRepository(CoveContext db) => _db = db;

    private IQueryable<Performer> ApplyPerformerSearch(IQueryable<Performer> query, string? search)
    {
        var textQuery = FullTextSearchHelpers.Apply(_db, query, search);

        var withAliases = FullTextSearchHelpers.ApplyNameMatches(textQuery, query, search, p => p.Aliases.Select(alias => alias.Alias));

        return FullTextSearchHelpers.ApplyRelationalMatches(withAliases, query, search,
            tagSelectors: [p => p.PerformerTags.Where(pt => pt.Tag != null).Select(pt => pt.Tag!)]);
    }

    private static readonly Regex SelectedValuesPattern = new(@"^\^\(\?:(?<values>[A-Za-z]+(?:\|[A-Za-z]+)*)\)\$\z");

    // Matching Gender as text hides the enum column from the planner's statistics: PostgreSQL then
    // estimates one matching performer, and a related performer filter planned on that estimate can
    // re-scan its other conditions for every link. Whole-value selections, including the filter UI's
    // `^(?:A|B)$` multi-select, compare the column directly; any other pattern still matches as text.
    private static IQueryable<Performer> ApplyGenderCriterion(IQueryable<Performer> query, StringCriterion? criterion)
    {
        if (criterion == null)
            return query;

        var genders = SelectedGenders(criterion);
        if (genders == null)
            return FilterHelpers.ApplyString(query, criterion, p => p.Gender != null ? p.Gender.ToString() : null);

        return criterion.Modifier is CriterionModifier.Equals or CriterionModifier.MatchesRegex
            ? query.Where(p => p.Gender != null && genders.Contains(p.Gender.Value))
            : query.Where(p => p.Gender == null || !genders.Contains(p.Gender.Value));
    }

    private static Cove.Core.Enums.GenderEnum[]? SelectedGenders(StringCriterion criterion)
    {
        string[] names;
        StringComparison comparison;
        switch (criterion.Modifier)
        {
            case CriterionModifier.Equals or CriterionModifier.NotEquals:
                names = [criterion.Value];
                comparison = StringComparison.Ordinal;
                break;
            case CriterionModifier.MatchesRegex or CriterionModifier.NotMatchesRegex:
                var match = SelectedValuesPattern.Match(criterion.Value ?? "");
                if (!match.Success)
                    return null;
                names = match.Groups["values"].Value.Split('|');
                comparison = StringComparison.OrdinalIgnoreCase;
                break;
            default:
                return null;
        }

        // No enum name matched: leave it to the text path, which also matches stored values outside the enum.
        var genders = Enum.GetValues<Cove.Core.Enums.GenderEnum>()
            .Where(gender => names.Any(name => string.Equals(name, gender.ToString(), comparison)))
            .ToArray();
        return genders.Length > 0 ? genders : null;
    }

    private static IQueryable<Performer> ApplyCareerLengthCriterion(IQueryable<Performer> query, IntCriterion? criterion)
    {
        if (criterion == null)
            return query;

        var upperBound = criterion.Value2 ?? criterion.Value;
        var today = DateOnly.FromDateTime(DateTime.UtcNow.Date);
        var lengthQuery = query.Select(performer => new
        {
            Performer = performer,
            HasCareer = performer.CareerStart != null,
            CareerLength = performer.CareerStart == null
                ? 0
                : ((performer.CareerEnd ?? today).Year - performer.CareerStart.Value.Year)
                    - (((performer.CareerEnd ?? today).Month < performer.CareerStart.Value.Month)
                        || (((performer.CareerEnd ?? today).Month == performer.CareerStart.Value.Month)
                            && ((performer.CareerEnd ?? today).Day < performer.CareerStart.Value.Day))
                        ? 1
                        : 0),
        });

        var filtered = criterion.Modifier switch
        {
            CriterionModifier.Equals => lengthQuery.Where(item => item.HasCareer && item.CareerLength == criterion.Value),
            CriterionModifier.NotEquals => lengthQuery.Where(item => !item.HasCareer || item.CareerLength != criterion.Value),
            CriterionModifier.GreaterThan => lengthQuery.Where(item => item.HasCareer && item.CareerLength > criterion.Value),
            CriterionModifier.LessThan => lengthQuery.Where(item => item.HasCareer && item.CareerLength < criterion.Value),
            CriterionModifier.Between => lengthQuery.Where(item => item.HasCareer && item.CareerLength >= criterion.Value && item.CareerLength <= upperBound),
            CriterionModifier.NotBetween => lengthQuery.Where(item => !item.HasCareer || item.CareerLength < criterion.Value || item.CareerLength > upperBound),
            CriterionModifier.IsNull => lengthQuery.Where(item => !item.HasCareer),
            CriterionModifier.NotNull => lengthQuery.Where(item => item.HasCareer),
            _ => lengthQuery,
        };

        return filtered.Select(item => item.Performer);
    }

    private static IQueryable<Performer> ApplyCareerLengthSort(IQueryable<Performer> query, bool desc)
    {
        var today = DateOnly.FromDateTime(DateTime.UtcNow.Date);
        var sortQuery = query.Select(performer => new
        {
            Performer = performer,
            HasCareer = performer.CareerStart != null,
            CareerLength = performer.CareerStart == null
                ? 0
                : ((performer.CareerEnd ?? today).Year - performer.CareerStart.Value.Year)
                    - (((performer.CareerEnd ?? today).Month < performer.CareerStart.Value.Month)
                        || (((performer.CareerEnd ?? today).Month == performer.CareerStart.Value.Month)
                            && ((performer.CareerEnd ?? today).Day < performer.CareerStart.Value.Day))
                        ? 1
                        : 0),
        });

        return desc
            ? sortQuery.OrderBy(item => item.HasCareer ? 0 : 1).ThenByDescending(item => item.CareerLength).ThenByDescending(item => item.Performer.Id).Select(item => item.Performer)
            : sortQuery.OrderBy(item => item.HasCareer ? 0 : 1).ThenBy(item => item.CareerLength).ThenBy(item => item.Performer.Id).Select(item => item.Performer);
    }

    private static IQueryable<Performer> ApplyHeightSort(IQueryable<Performer> query, bool desc)
    {
        var sortQuery = query.Select(performer => new
        {
            Performer = performer,
            HasHeight = performer.HeightCm != null && performer.HeightCm > 0,
            Height = performer.HeightCm ?? 0,
        });

        return desc
            ? sortQuery.OrderBy(item => item.HasHeight ? 0 : 1).ThenByDescending(item => item.Height).ThenByDescending(item => item.Performer.Id).Select(item => item.Performer)
            : sortQuery.OrderBy(item => item.HasHeight ? 0 : 1).ThenBy(item => item.Height).ThenBy(item => item.Performer.Id).Select(item => item.Performer);
    }

    private IQueryable<Performer> ApplyLastPlayedAtSort(IQueryable<Performer> query, bool desc)
    {
        var userId = EngagementQueryHelpers.CurrentUserId(_db);
        if (userId is not int selectedUserId)
            return desc ? query.OrderByDescending(performer => performer.Id) : query.OrderBy(performer => performer.Id);

        var ordered = CompoundSortOrdering.Append(
            query,
            ordered: null,
            performer => _db.UserEntityAffinities
                .Where(affinity => affinity.UserId == selectedUserId
                    && affinity.HostType == AffinityHostType.Video
                    && performer.VideoPerformers.Any(videoPerformer => videoPerformer.VideoId == affinity.HostId))
                .Max(affinity => affinity.LastConsumedAt) ?? (desc ? DateTime.MinValue : DateTime.MaxValue),
            desc);

        return desc ? ordered.ThenByDescending(performer => performer.Id) : ordered.ThenBy(performer => performer.Id);
    }

    private IQueryable<Performer> ApplyPlayCountSort(IQueryable<Performer> query, bool desc)
        => ApplyVideoAffinityIntSumSort(query, nameof(UserEntityAffinity.ViewCount), desc);

    private IQueryable<Performer> ApplyVideoAffinityIntSumCriterion(IQueryable<Performer> query, IntCriterion? criterion, string propertyName)
    {
        if (criterion == null)
            return query;

        var userId = EngagementQueryHelpers.CurrentUserId(_db);
        if (userId is not int selectedUserId)
            return FilterHelpers.ApplyInt(query, criterion, _ => 0);

        return FilterHelpers.ApplyInt(query, criterion, performer => _db.UserEntityAffinities
            .Where(affinity => affinity.UserId == selectedUserId
                && affinity.HostType == AffinityHostType.Video
                && performer.VideoPerformers.Any(videoPerformer => videoPerformer.VideoId == affinity.HostId))
            .Sum(affinity => EF.Property<int>(affinity, propertyName)));
    }

    private IQueryable<Performer> ApplyVideoAffinityIntSumSort(IQueryable<Performer> query, string propertyName, bool desc)
    {
        var userId = EngagementQueryHelpers.CurrentUserId(_db);
        if (userId is not int selectedUserId)
            return desc ? query.OrderByDescending(performer => performer.Id) : query.OrderBy(performer => performer.Id);

        var ordered = CompoundSortOrdering.Append(
            query,
            ordered: null,
            performer => _db.UserEntityAffinities
                .Where(affinity => affinity.UserId == selectedUserId
                    && affinity.HostType == AffinityHostType.Video
                    && performer.VideoPerformers.Any(videoPerformer => videoPerformer.VideoId == affinity.HostId))
                .Sum(affinity => EF.Property<int>(affinity, propertyName)),
            desc);

        return desc ? ordered.ThenByDescending(performer => performer.Id) : ordered.ThenBy(performer => performer.Id);
    }

    private static IQueryable<Performer> ApplyMeasurementsSort(IQueryable<Performer> query, bool desc)
    {
        var measuredQuery = query.Select(performer => new
        {
            Performer = performer,
            HasMeasurements = performer.Measurements != null && performer.Measurements != string.Empty,
            NormalizedMeasurements = performer.Measurements == null ? string.Empty : performer.Measurements.Trim().ToUpper(),
            FirstHyphen = performer.Measurements == null ? -1 : performer.Measurements.IndexOf("-"),
        });

        var segmentedQuery = measuredQuery.Select(item => new
        {
            item.Performer,
            item.HasMeasurements,
            BustSegment = item.FirstHyphen > 0
                ? item.NormalizedMeasurements.Substring(0, item.FirstHyphen)
                : item.NormalizedMeasurements,
            RemainingSegments = item.FirstHyphen >= 0
                ? item.NormalizedMeasurements.Substring(item.FirstHyphen + 1)
                : string.Empty,
        });

        var sortQuery = segmentedQuery.Select(item => new
        {
            item.Performer,
            item.HasMeasurements,
            item.BustSegment,
            RemainingHyphen = item.RemainingSegments.IndexOf("-"),
            item.RemainingSegments,
        });

        var normalizedQuery = sortQuery.Select(item => new
        {
            item.Performer,
            item.HasMeasurements,
            item.BustSegment,
            WaistSegment = item.RemainingHyphen > 0
                ? item.RemainingSegments.Substring(0, item.RemainingHyphen)
                : item.RemainingSegments,
            HipsSegment = item.RemainingHyphen >= 0
                ? item.RemainingSegments.Substring(item.RemainingHyphen + 1)
                : string.Empty,
        });

        return desc
            ? normalizedQuery
                .OrderBy(item => item.HasMeasurements ? 0 : 1)
                .ThenByDescending(item => item.BustSegment.Length)
                .ThenByDescending(item => item.BustSegment)
                .ThenByDescending(item => item.WaistSegment.Length)
                .ThenByDescending(item => item.WaistSegment)
                .ThenByDescending(item => item.HipsSegment.Length)
                .ThenByDescending(item => item.HipsSegment)
                .ThenByDescending(item => item.Performer.Id)
                .Select(item => item.Performer)
            : normalizedQuery
                .OrderBy(item => item.HasMeasurements ? 0 : 1)
                .ThenBy(item => item.BustSegment.Length)
                .ThenBy(item => item.BustSegment)
                .ThenBy(item => item.WaistSegment.Length)
                .ThenBy(item => item.WaistSegment)
                .ThenBy(item => item.HipsSegment.Length)
                .ThenBy(item => item.HipsSegment)
                .ThenBy(item => item.Performer.Id)
                .Select(item => item.Performer);
    }

    public async Task<Performer?> GetByIdAsync(int id, CancellationToken ct = default)
        => await _db.Performers.FindAsync([id], ct);

    public async Task<Performer?> GetByIdWithRelationsAsync(int id, CancellationToken ct = default)
        => await _db.Performers
            .Include(p => p.Urls)
            .Include(p => p.Aliases)
            .Include(p => p.PerformerTags).ThenInclude(pt => pt.Tag).ThenInclude(tag => tag!.TagGroup)
            .Include(p => p.RemoteIds)
            .AsSplitQuery()
            .FirstOrDefaultAsync(p => p.Id == id, ct);

    public async Task<IReadOnlyList<Performer>> FindByNamesOrRemoteIdsAsync(
        IReadOnlyList<string> names,
        string? remoteEndpoint,
        IReadOnlyList<string> remoteIds,
        CancellationToken ct = default)
    {
        var query = _db.Performers
            .AsNoTracking()
            .Include(p => p.Aliases)
            .Include(p => p.RemoteIds);

        if (!string.IsNullOrWhiteSpace(remoteEndpoint) && remoteIds.Count > 0)
        {
            return await query
                .Where(p =>
                    (p.RemoteIds.Any(r => r.Endpoint == remoteEndpoint && remoteIds.Contains(r.RemoteId)))
                    || names.Contains(p.Name)
                    || p.Aliases.Any(a => names.Contains(a.Alias)))
                .ToListAsync(ct);
        }

        return await query
            .Where(p => names.Contains(p.Name) || p.Aliases.Any(a => names.Contains(a.Alias)))
            .ToListAsync(ct);
    }

    public async Task<Performer?> FindByRemoteIdAsync(string remoteEndpoint, string remoteId, CancellationToken ct = default)
        => await _db.Performers
            .Include(p => p.Aliases)
            .Include(p => p.RemoteIds)
            .FirstOrDefaultAsync(
                p => p.RemoteIds.Any(r => r.Endpoint == remoteEndpoint && r.RemoteId == remoteId),
                ct);

    public async Task<IReadOnlyList<Performer>> GetAllAsync(CancellationToken ct = default)
        => await _db.Performers.AsNoTracking().ToListAsync(ct);

    public async Task<Performer> AddAsync(Performer entity, CancellationToken ct = default)
    {
        _db.Performers.Add(entity);
        await _db.SaveChangesAsync(ct);
        return entity;
    }

    public async Task UpdateAsync(Performer entity, CancellationToken ct = default)
    {
        if (_db.Entry(entity).State == EntityState.Detached)
        {
            var original = await _db.Performers.AsNoTracking()
                .SingleOrDefaultAsync(performer => performer.Id == entity.Id, ct);
            _db.Performers.Update(entity);
            if (original != null)
                _db.Entry(entity).OriginalValues.SetValues(original);
        }
        await _db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        var entity = await _db.Performers.FindAsync([id], ct);
        if (entity != null)
        {
            _db.Performers.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }
    }

    public async Task<int> CountAsync(CancellationToken ct = default)
        => await _db.Performers.CountAsync(ct);

    internal async Task<IQueryable<Performer>> BuildFilteredQueryAsync(
        PerformerFilter? filter,
        FindFilter? findFilter,
        bool includeRelatedFilters = true,
        bool allowReadScopeOptimization = true,
        CancellationToken ct = default,
        FilterExpression<PerformerFilter>? expression = null)
    {
        using var relativeDates = RelativeDateEvaluation.Begin();
        ExpandedHierarchyCriterion? expandedTags = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(filter?.TagsCriterion))
        {
            expandedTags = await HierarchicalCriterionExpander.ExpandTagsAsync(_db, filter!.TagsCriterion!, ct);
            filter.TagsCriterion = expandedTags.Criterion;
        }

        ExpandedHierarchyCriterion? expandedStudios = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(filter?.StudiosCriterion))
        {
            expandedStudios = await HierarchicalCriterionExpander.ExpandStudiosAsync(_db, filter!.StudiosCriterion!, ct);
            filter.StudiosCriterion = expandedStudios.Criterion;
        }

        var currentPrincipal = _db.CurrentPrincipalForReadOptimization;
        // The root-plan optimization may ignore query filters on the whole query tree, including the
        // related media below, so keep their authorization filters for counts, likes and related filters.
        var usesRelatedMedia = filter?.VideoFilterCriterion != null
            || filter?.AudioFilterCriterion != null
            || filter?.LikedAtCriterion != null
            || filter?.GroupsCriterion != null
            || FilterExpressionQuery.Contains(expression, leaf => leaf.VideoFilterCriterion != null
                || leaf.AudioFilterCriterion != null
                || leaf.LikedAtCriterion != null
                || leaf.GroupsCriterion != null
                || leaf.AudioCountCriterion != null
                || leaf.TextCountCriterion != null)
            || filter?.AudioCountCriterion != null
            || filter?.TextCountCriterion != null
            || string.Equals(findFilter?.Sort, "audio_count", StringComparison.OrdinalIgnoreCase)
            || string.Equals(findFilter?.Sort, "text_count", StringComparison.OrdinalIgnoreCase)
            || findFilter?.Sorts?.Any(clause => clause is not null
                && (clause.Key.Equals("audio_count", StringComparison.OrdinalIgnoreCase)
                    || clause.Key.Equals("text_count", StringComparison.OrdinalIgnoreCase))) == true;
        var readScopePlan = !allowReadScopeOptimization || usesRelatedMedia
            ? null
            : await ReadScopeListOptimization.TryBuildPlanAsync<Performer>(
                _db,
                EntityKinds.Performer,
                currentPrincipal?.Has(PermissionKeys.PerformersRead) == true,
                currentPrincipal?.ReadGrantedEntityKinds.Contains(EntityKinds.Performer) == true,
                ct);

        var query = (readScopePlan ?? new ReadScopeRootPlan<Performer>(false, null)).Apply(_db.Performers.AsQueryable());
        // Expression leaves build their own queries, so OR, NOT and just-one branches start here rather than
        // repeating the filter and search conditions below.
        var expressionRoot = query;
        var currentUserId = EngagementQueryHelpers.CurrentUserId(_db);

        if (filter != null)
        {
            if (!string.IsNullOrEmpty(filter.Name))
                query = query.Where(p => EF.Functions.ILike(p.Name, $"%{filter.Name}%"));
            if (filter.Favorite.HasValue)
                query = EngagementQueryHelpers.ApplyFavoriteCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Performer, new BoolCriterion { Value = filter.Favorite.Value });
            if (filter.Rating.HasValue)
                query = EngagementQueryHelpers.ApplyRatingMinimum(_db, query, currentUserId, RatingHostType.Performer, filter.Rating.Value);
            if (filter.TagIds?.Count > 0)
                query = query.Where(p => p.PerformerTags.Any(pt => filter.TagIds.Contains(pt.TagId)));
            if (filter.StudioId.HasValue)
                query = query.Where(p => p.VideoPerformers.Any(sp => sp.Video!.StudioId == filter.StudioId.Value));

            // Advanced criteria
            query = FilterHelpers.ApplyString(query, filter.NameCriterion, p => p.Name);
            query = EngagementQueryHelpers.ApplyRatingCriterion(_db, query, currentUserId, RatingHostType.Performer, filter.RatingCriterion);
            query = EngagementQueryHelpers.ApplyLastRatedCriterion(_db, query, RatingHostType.Performer, filter.LastRatedAtCriterion);
            query = FilterHelpers.ApplyInt(query, filter.HeightCriterion, p => p.HeightCm ?? 0);
            query = FilterHelpers.ApplyInt(query, filter.WeightCriterion, p => p.Weight ?? 0);

            if (filter.VideoCountCriterion != null)
            {
                query = filter.VideoCountCriterion.Modifier switch
                {
                    CriterionModifier.IsNull => query.Where(p => !p.VideoPerformers.Any()),
                    CriterionModifier.NotNull => query.Where(p => p.VideoPerformers.Any()),
                    _ => FilterHelpers.ApplyInt(query, filter.VideoCountCriterion, p => p.VideoPerformers.Count),
                };
            }

            query = FilterHelpers.ApplyInt(query, filter.AudioCountCriterion, p => p.AudioPerformers.Count);
            query = FilterHelpers.ApplyInt(query, filter.TextCountCriterion, p => p.TextPerformers.Count);

            if (filter.StudioCountCriterion != null)
            {
                query = filter.StudioCountCriterion.Modifier switch
                {
                    CriterionModifier.IsNull => query.Where(p => !p.VideoPerformers.Any(sp => sp.Video != null && sp.Video.StudioId.HasValue)),
                    CriterionModifier.NotNull => query.Where(p => p.VideoPerformers.Any(sp => sp.Video != null && sp.Video.StudioId.HasValue)),
                    _ => FilterHelpers.ApplyInt(query, filter.StudioCountCriterion, p => p.VideoPerformers
                        .Where(sp => sp.Video != null && sp.Video.StudioId.HasValue)
                        .Select(sp => sp.Video!.StudioId!.Value)
                        .Distinct()
                        .Count()),
                };
            }

            query = FilterHelpers.ApplyInt(query, filter.ImageCountCriterion, p => p.ImagePerformers.Count);
            query = FilterHelpers.ApplyInt(query, filter.GalleryCountCriterion, p => p.GalleryPerformers.Count);
            query = PerformerFaceCountQuery.ApplyCriterion(_db, query, filter.FaceCountCriterion);
            query = FilterHelpers.ApplyInt(query, filter.RemoteIdCountCriterion, p => p.RemoteIds.Count);
            query = FilterHelpers.ApplyBool(query, filter.HasImageCriterion, p =>
                (p.ImageBlobId != null && p.ImageBlobId != string.Empty)
                || (p.ImageOverrideBlobId != null && p.ImageOverrideBlobId != string.Empty));

            // Age criterion — computed at death for deceased performers, otherwise today.
            if (filter.AgeCriterion != null && filter.AgeCriterion.Value > 0)
            {
                var today = DateOnly.FromDateTime(DateTime.UtcNow.Date);
                var val = filter.AgeCriterion.Value;
                var val2 = filter.AgeCriterion.Value2 ?? val;
                var ageBoundsQuery = query.Select(performer => new
                {
                    Performer = performer,
                    Birthdate = performer.Birthdate,
                    BirthdateLatest = performer.Birthdate.HasValue
                        ? performer.BirthdatePrecision == Core.Enums.DatePrecision.Year
                            ? performer.Birthdate.Value.AddYears(1).AddDays(-1)
                            : performer.BirthdatePrecision == Core.Enums.DatePrecision.Month
                                ? performer.Birthdate.Value.AddMonths(1).AddDays(-1)
                                : performer.Birthdate.Value
                        : (DateOnly?)null,
                    AgeDateEarliest = performer.DeathDate.HasValue && performer.DeathDate.Value <= today
                        ? performer.DeathDate.Value
                        : today,
                    AgeDateLatest = performer.DeathDate.HasValue && performer.DeathDate.Value <= today
                        ? performer.DeathDatePrecision == Core.Enums.DatePrecision.Year
                            ? performer.DeathDate.Value.AddYears(1).AddDays(-1) <= today
                                ? performer.DeathDate.Value.AddYears(1).AddDays(-1)
                                : today
                            : performer.DeathDatePrecision == Core.Enums.DatePrecision.Month
                                ? performer.DeathDate.Value.AddMonths(1).AddDays(-1) <= today
                                    ? performer.DeathDate.Value.AddMonths(1).AddDays(-1)
                                    : today
                                : performer.DeathDate.Value
                        : today,
                }).Select(item => new
                {
                    item.Performer,
                    item.Birthdate,
                    HasAge = item.Birthdate.HasValue && item.Birthdate.Value <= item.AgeDateLatest,
                    MinimumAge = item.BirthdateLatest.HasValue
                        ? item.AgeDateEarliest.Year - item.BirthdateLatest.Value.Year
                            - ((item.AgeDateEarliest.Month < item.BirthdateLatest.Value.Month
                                || (item.AgeDateEarliest.Month == item.BirthdateLatest.Value.Month && item.AgeDateEarliest.Day < item.BirthdateLatest.Value.Day)) ? 1 : 0) < 0
                            ? 0
                            : item.AgeDateEarliest.Year - item.BirthdateLatest.Value.Year
                                - ((item.AgeDateEarliest.Month < item.BirthdateLatest.Value.Month
                                    || (item.AgeDateEarliest.Month == item.BirthdateLatest.Value.Month && item.AgeDateEarliest.Day < item.BirthdateLatest.Value.Day)) ? 1 : 0)
                        : 0,
                    MaximumAge = item.Birthdate.HasValue
                        ? item.AgeDateLatest.Year - item.Birthdate.Value.Year
                            - ((item.AgeDateLatest.Month < item.Birthdate.Value.Month
                                || (item.AgeDateLatest.Month == item.Birthdate.Value.Month && item.AgeDateLatest.Day < item.Birthdate.Value.Day)) ? 1 : 0)
                        : 0,
                });

                var filteredAges = filter.AgeCriterion.Modifier switch
                {
                    CriterionModifier.Equals => ageBoundsQuery.Where(item => item.HasAge && item.MinimumAge <= val && item.MaximumAge >= val),
                    CriterionModifier.NotEquals => ageBoundsQuery.Where(item => !item.Birthdate.HasValue || (item.HasAge && (item.MaximumAge < val || item.MinimumAge > val))),
                    CriterionModifier.GreaterThan => ageBoundsQuery.Where(item => item.HasAge && item.MaximumAge > val),
                    CriterionModifier.LessThan => ageBoundsQuery.Where(item => item.HasAge && item.MinimumAge < val),
                    CriterionModifier.Between => ageBoundsQuery.Where(item => item.HasAge && item.MaximumAge >= val && item.MinimumAge <= val2),
                    CriterionModifier.NotBetween => ageBoundsQuery.Where(item => item.HasAge && (item.MaximumAge < val || item.MinimumAge > val2)),
                    _ => ageBoundsQuery,
                };
                query = filteredAges.Select(item => item.Performer);
            }

            // String criteria
            query = ApplyGenderCriterion(query, filter.GenderCriterion);
            query = FilterHelpers.ApplyString(query, filter.EthnicityCriterion, p => p.Ethnicity);
            StringCriterion? countryCriterion = filter.CountryCriterion;
            if (filter.CountryCriterion is { Values: not null } listCriterion
                && listCriterion.Modifier is CriterionModifier.Includes or CriterionModifier.Excludes)
            {
                var countries = listCriterion.Values.Select(CountryCatalog.Normalize)
                    .Where(value => !string.IsNullOrEmpty(value))
                    .Select(value => value!.ToLowerInvariant()).Distinct().ToArray();
                if (countries.Length > 0)
                    query = listCriterion.Modifier == CriterionModifier.Includes
                        ? query.Where(p => p.Country != null && countries.Contains(p.Country.ToLower()))
                        : query.Where(p => p.Country == null || !countries.Contains(p.Country.ToLower()));
                countryCriterion = null;
            }
            if (countryCriterion is not null)
            {
                var originalValue = countryCriterion.Value;
                var normalizedValue = CountryCatalog.Normalize(originalValue) ?? "";
                if (!normalizedValue.Equals(originalValue, StringComparison.OrdinalIgnoreCase))
                {
                    switch (countryCriterion.Modifier)
                    {
                        case CriterionModifier.Includes:
                            query = query.Where(p => p.Country != null
                                && (p.Country.ToLower().Contains(originalValue.ToLower())
                                    || p.Country == normalizedValue));
                            countryCriterion = null;
                            break;
                        case CriterionModifier.Excludes:
                            query = query.Where(p => p.Country == null
                                || (!p.Country.ToLower().Contains(originalValue.ToLower())
                                    && p.Country != normalizedValue));
                            countryCriterion = null;
                            break;
                        case CriterionModifier.MatchesRegex:
                        case CriterionModifier.NotMatchesRegex:
                            countryCriterion = new StringCriterion
                            {
                                Modifier = countryCriterion.Modifier,
                                Value = $"(?:{originalValue})|(?:^{Regex.Escape(normalizedValue)}$)",
                            };
                            break;
                        default:
                            countryCriterion = new StringCriterion
                            {
                                Modifier = countryCriterion.Modifier,
                                Value = normalizedValue,
                            };
                            break;
                    }
                }
            }
            query = FilterHelpers.ApplyString(query, countryCriterion, p => p.Country);
            query = FilterHelpers.ApplyStringCollection(query, filter.UrlCriterion, p => p.Urls.Select(u => u.Url));

            if (filter.FavoriteCriterion != null)
                query = EngagementQueryHelpers.ApplyFavoriteCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Performer, filter.FavoriteCriterion);
            query = EngagementQueryHelpers.ApplySaveForLaterCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Performer, filter.SaveForLaterCriterion);

            // What the last Research run found for the performer.
            if (!string.IsNullOrWhiteSpace(filter.ResearchOutcomeCriterion?.Value))
            {
                var outcome = filter.ResearchOutcomeCriterion.Value;
                query = filter.ResearchOutcomeCriterion.Modifier == CriterionModifier.NotEquals
                    ? query.Where(performer => !_db.EntityMatchResults.Any(result => result.PerformerId == performer.Id && result.Outcome == outcome))
                    : query.Where(performer => _db.EntityMatchResults.Any(result => result.PerformerId == performer.Id && result.Outcome == outcome));
            }

            // Multi-ID criteria
            query = FilterHelpers.ApplyMultiId(query, filter.TagsCriterion, p => p.PerformerTags.Select(pt => pt.TagId), expandedTags?.ValueGroups, expandedTags?.RequiredIdGroups);
            if (filter.StudiosCriterion is { Modifier: CriterionModifier.IncludesAll, Value.Count: > 0 } studiosCriterion)
            {
                if (expandedStudios?.ValueGroups is { Count: > 0 } studioGroups)
                {
                    foreach (var studioGroup in studioGroups.Where(group => group.Length > 0))
                    {
                        var requiredGroup = studioGroup;
                        query = query.Where(p => p.VideoPerformers.Any(sp => sp.Video != null && sp.Video.StudioId.HasValue && requiredGroup.Contains(sp.Video.StudioId.Value)));
                    }
                }
                else
                {
                    foreach (var studioId in studiosCriterion.Value.Distinct())
                    {
                        var requiredStudioId = studioId;
                        query = query.Where(p => p.VideoPerformers.Any(sp => sp.Video != null && sp.Video.StudioId == requiredStudioId));
                    }
                }

                if (studiosCriterion.Excludes?.Count > 0)
                {
                    var excludedStudioIds = studiosCriterion.Excludes.Distinct().ToArray();
                    query = query.Where(p => !p.VideoPerformers.Any(sp => sp.Video != null && sp.Video.StudioId.HasValue && excludedStudioIds.Contains(sp.Video.StudioId.Value)));
                }
            }
            else
            {
                query = FilterHelpers.ApplyMultiId(
                    query,
                    filter.StudiosCriterion,
                    p => p.VideoPerformers
                        .Where(sp => sp.Video != null && sp.Video.StudioId.HasValue)
                        .Select(sp => sp.Video!.StudioId!.Value),
                    expandedStudios?.ValueGroups,
                    expandedStudios?.RequiredIdGroups);
            }

            if (filter.StudiosCriterion is { Modifier: CriterionModifier.IncludesAll, Value.Count: > 0 }
                && (expandedStudios?.RequiredIdGroups is { Count: > 0 }
                    || filter.StudiosCriterion.RequiredIds is { Count: > 0 }))
            {
                foreach (var studioGroup in expandedStudios?.RequiredIdGroups
                    ?? (filter.StudiosCriterion.RequiredIds ?? []).Where(id => id > 0).Distinct().Select(id => new[] { id }).ToArray())
                {
                    var requiredStudioIds = studioGroup;
                    query = query.Where(p => p.VideoPerformers.Any(sp => sp.Video != null && sp.Video.StudioId.HasValue && requiredStudioIds.Contains(sp.Video.StudioId.Value)));
                }
            }

            // Date criteria
            query = FilterHelpers.ApplyDate(query, filter.BirthdateCriterion, p => p.Birthdate);
            query = FilterHelpers.ApplyDate(query, filter.DeathDateCriterion, p => p.DeathDate);
            query = FilterHelpers.ApplyDate(query, filter.CareerStartCriterion, p => p.CareerStart);
            query = FilterHelpers.ApplyDate(query, filter.CareerEndCriterion, p => p.CareerEnd);

            // Timestamp criteria
            query = FilterHelpers.ApplyTimestamp(query, filter.CreatedAtCriterion, p => p.CreatedAt);
            query = FilterHelpers.ApplyTimestamp(query, filter.UpdatedAtCriterion, p => p.UpdatedAt);

            // String criteria for new fields
            query = FilterHelpers.ApplyString(query, filter.DisambiguationCriterion, p => p.Disambiguation);
            query = FilterHelpers.ApplyString(query, filter.DetailsCriterion, p => p.Details);
            query = FilterHelpers.ApplyString(query, filter.EyeColorCriterion, p => p.EyeColor);
            query = FilterHelpers.ApplyString(query, filter.HairColorCriterion, p => p.HairColor);
            query = FilterHelpers.ApplyString(query, filter.MeasurementsCriterion, p => p.Measurements);
            query = FilterHelpers.ApplyString(query, filter.FakeTitsCriterion, p => p.FakeTits);
            if (filter.CircumcisedCriterion != null)
            {
                var val = filter.CircumcisedCriterion.Value;
                if (Enum.TryParse<Core.Enums.CircumcisedEnum>(val, true, out var circumVal))
                {
                    query = filter.CircumcisedCriterion.Modifier switch
                    {
                        CriterionModifier.Equals => query.Where(p => p.Circumcised == circumVal),
                        CriterionModifier.NotEquals => query.Where(p => p.Circumcised != circumVal),
                        CriterionModifier.IsNull => query.Where(p => p.Circumcised == null),
                        CriterionModifier.NotNull => query.Where(p => p.Circumcised != null),
                        _ => query.Where(p => p.Circumcised == circumVal),
                    };
                }
                else
                {
                    query = filter.CircumcisedCriterion.Modifier switch
                    {
                        CriterionModifier.IsNull => query.Where(p => p.Circumcised == null),
                        CriterionModifier.NotNull => query.Where(p => p.Circumcised != null),
                        _ => query,
                    };
                }
            }
            query = FilterHelpers.ApplyString(query, filter.TattooCriterion, p => p.Tattoos);
            query = FilterHelpers.ApplyString(query, filter.PiercingsCriterion, p => p.Piercings);
            query = ApplyCareerLengthCriterion(query, filter.CareerLengthCriterion);

            // Aliases criterion
            query = FilterHelpers.ApplyStringCollection(query, filter.AliasesCriterion, p => p.Aliases.Select(a => a.Alias));

            // PenisLength as int (rounded)
            query = FilterHelpers.ApplyInt(query, filter.PenisLengthCriterion, p => (int)(p.PenisLength ?? 0));

            // Count criteria
            query = FilterHelpers.ApplyInt(query, filter.TagCountCriterion, p => p.TagCount);
            query = ApplyVideoAffinityIntSumCriterion(query, filter.PlayCountCriterion, nameof(UserEntityAffinity.ViewCount));
            query = ApplyVideoAffinityIntSumCriterion(query, filter.LikeCounterCriterion, nameof(UserEntityAffinity.LikeCount));
            query = EngagementQueryHelpers.ApplyLikedAtCriterion(_db, query, filter.LikedAtCriterion, likes =>
                from like in likes
                where like.HostType == InteractionHostType.Video
                join link in _db.Set<VideoPerformer>() on like.HostId equals link.VideoId
                select link.PerformerId);

            // Groups criterion: a performer is in a group when one of their videos is.
            query = await GroupMembershipQuery.ApplyAsync(_db, query, filter.GroupsCriterion, GroupMembershipQuery.Performers, ct);

            query = FilterHelpers.ApplyRemoteId(query, filter.RemoteIdCriterion, filter.RemoteIdValueCriterion, performer => performer.RemoteIds, remoteId => remoteId.Endpoint, remoteId => remoteId.RemoteId);

            query = query.ApplyCustomFieldCriteria(_db, CustomFieldEntityTypes.Performer, filter.CustomFieldCriterion, filter.CustomFieldCriteria);
        }

        if (!string.IsNullOrWhiteSpace(filter?.SearchText))
            query = ApplyPerformerSearch(query, filter.SearchText);
        query = ApplyPerformerSearch(query, findFilter?.Q);

        if (includeRelatedFilters)
        {
            query = await RelatedFilterQuery.ApplyToPerformersAsync(_db, query, filter?.VideoFilterCriterion, ct);
            query = await RelatedFilterQuery.ApplyAudioFilterToPerformersAsync(_db, query, filter?.AudioFilterCriterion, ct);
        }

        query = await FilterExpressionQuery.ApplyAsync(
            expressionRoot,
            query,
            expression,
            async (input, leaf) =>
            {
                var leafQuery = await BuildFilteredQueryAsync(
                    leaf,
                    findFilter: null,
                    includeRelatedFilters: includeRelatedFilters,
                    allowReadScopeOptimization: false,
                    ct: ct,
                    expression: null);
                return input.Where(performer => leafQuery.Any(match => match.Id == performer.Id));
            },
            async (input, scope, leaves) =>
            {
                if (string.Equals(scope.FilterKey, nameof(PerformerFilter.VideoFilterCriterion), StringComparison.OrdinalIgnoreCase))
                    return await RelatedFilterQuery.ApplyDistinctVideosToPerformersAsync(
                        _db, input, leaves.Select(leaf => leaf.VideoFilterCriterion!).ToArray(), ct);
                if (!string.Equals(scope.FilterKey, nameof(PerformerFilter.AudioFilterCriterion), StringComparison.OrdinalIgnoreCase))
                    throw new NotSupportedException($"Distinct assignment is not supported for related scope '{scope.FilterKey}' by this repository.");
                return await RelatedFilterQuery.ApplyDistinctAudiosToPerformersAsync(
                    _db,
                    input,
                    leaves.Select(leaf => leaf.AudioFilterCriterion!).ToArray(),
                    ct);
            });

        return query;
    }

    public async Task<(IReadOnlyList<Performer> Items, int TotalCount)> FindAsync(PerformerFilter? filter, FindFilter? findFilter, CancellationToken ct = default, FilterExpression<PerformerFilter>? expression = null)
    {
        using var relativeDates = RelativeDateEvaluation.Begin();
        var query = await BuildFilteredQueryAsync(filter, findFilter, ct: ct, expression: expression);

        var totalCount = await query.AsNoTracking().CountAsync(ct);

        var multiSortRegistry = CreatePerformerMultiSortRegistry(EngagementQueryHelpers.CurrentUserId(_db));
        var sortClauses = multiSortRegistry.Normalize(findFilter?.Sorts);
        var primarySort = sortClauses.FirstOrDefault();
        var hasExplicitSort = sortClauses.Count > 0 || !string.IsNullOrWhiteSpace(findFilter?.Sort);
        var sort = primarySort?.Key ?? findFilter?.Sort ?? "name";
        var desc = primarySort?.Direction == Core.Enums.SortDirection.Desc
            || (primarySort is null && findFilter?.Direction == Core.Enums.SortDirection.Desc);
        query = sortClauses.Count > 1
            ? ApplyPerformerMultiSort(query, sortClauses, multiSortRegistry)
            : FilterHelpers.TryParseCustomFieldSort(sort, out _, out _)
            ? query.ApplyCustomFieldSort(_db, CustomFieldEntityTypes.Performer, sort, desc)
            : sort switch
            {
            "name" => desc ? query.OrderByDescending(p => NaturalSort.Key(p.Name)).ThenByDescending(p => p.Id) : query.OrderBy(p => NaturalSort.Key(p.Name)).ThenBy(p => p.Id),
            "rating" => EngagementQueryHelpers.ApplyRatingSort(_db, query, EngagementQueryHelpers.CurrentUserId(_db), RatingHostType.Performer, desc),
            "last_rated_at" => EngagementQueryHelpers.ApplyLastRatedSort(_db, query, RatingHostType.Performer, desc),
            "favorited_at" => EngagementQueryHelpers.ApplyLastFavoritedSort(_db, query, AffinityHostType.Performer, desc),
            "created_at" => desc ? query.OrderByDescending(p => p.CreatedAt).ThenByDescending(p => p.Id) : query.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id),
            "birthdate" => desc ? query.OrderByDescending(p => p.Birthdate).ThenByDescending(p => p.Id) : query.OrderBy(p => p.Birthdate).ThenBy(p => p.Id),
            "video_count" => desc ? query.OrderByDescending(p => p.VideoPerformers.Count).ThenByDescending(p => p.Id) : query.OrderBy(p => p.VideoPerformers.Count).ThenBy(p => p.Id),
            "audio_count" => desc
                ? query.OrderByDescending(p => p.AudioPerformers.Count).ThenByDescending(p => p.Id)
                : query.OrderBy(p => p.AudioPerformers.Count).ThenBy(p => p.Id),
            "text_count" => desc
                ? query.OrderByDescending(p => p.TextPerformers.Count).ThenByDescending(p => p.Id)
                : query.OrderBy(p => p.TextPerformers.Count).ThenBy(p => p.Id),
            "image_count" => desc ? query.OrderByDescending(p => p.ImagePerformers.Count).ThenByDescending(p => p.Id) : query.OrderBy(p => p.ImagePerformers.Count).ThenBy(p => p.Id),
            "gallery_count" => desc ? query.OrderByDescending(p => p.GalleryPerformers.Count).ThenByDescending(p => p.Id) : query.OrderBy(p => p.GalleryPerformers.Count).ThenBy(p => p.Id),
            "face_count" => ApplyPerformerMultiSort(query, [new SortClause("face_count", desc ? Core.Enums.SortDirection.Desc : Core.Enums.SortDirection.Asc)], multiSortRegistry),
            "latest_video_date" => desc ? query.OrderByDescending(p => p.VideoPerformers.Max(sp => sp.Video!.Date)).ThenByDescending(p => p.Id) : query.OrderBy(p => p.VideoPerformers.Max(sp => sp.Video!.Date)).ThenBy(p => p.Id),
            "total_file_size" => desc ? query.OrderByDescending(p => p.VideoPerformers.Sum(sp => (long?)sp.Video!.MaxFileSize) ?? 0L).ThenByDescending(p => p.Id) : query.OrderBy(p => p.VideoPerformers.Sum(sp => (long?)sp.Video!.MaxFileSize) ?? 0L).ThenBy(p => p.Id),
            "career_length" => ApplyCareerLengthSort(query, desc),
            "height" => ApplyHeightSort(query, desc),
            "weight" => desc ? query.OrderByDescending(p => p.Weight).ThenByDescending(p => p.Id) : query.OrderBy(p => p.Weight).ThenBy(p => p.Id),
            "measurements" => ApplyMeasurementsSort(query, desc),
            "tag_count" => desc ? query.OrderByDescending(p => p.TagCount).ThenByDescending(p => p.Id) : query.OrderBy(p => p.TagCount).ThenBy(p => p.Id),
            "like_counter" => ApplyVideoAffinityIntSumSort(query, nameof(UserEntityAffinity.LikeCount), desc),
            "play_count" => ApplyPlayCountSort(query, desc),
            "last_like_at" => ApplyLastLikeAtSort(query, desc),
            "last_played_at" => ApplyLastPlayedAtSort(query, desc),
            "random" => SeededRandomOrdering.OrderBy(query, findFilter?.Seed, p => p.Id, desc),
            _ => desc ? query.OrderByDescending(p => p.UpdatedAt).ThenByDescending(p => p.Id) : query.OrderBy(p => p.UpdatedAt).ThenBy(p => p.Id),
            };
        if (!hasExplicitSort || FullTextSearchHelpers.IsRelevanceSort(sort))
            query = NameMatchOrdering.Apply(query, findFilter?.Q,
                performer => performer.Name,
                performer => EngagementQueryHelpers.FavoriteHostIds(_db, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Performer).Contains(performer.Id),
                performer => performer.Aliases.Select(alias => alias.Alias));

        var page = findFilter?.Page ?? 1;
        var perPage = findFilter?.PerPage ?? 25;

        if (perPage <= 0)
        {
            return (Array.Empty<Performer>(), totalCount);
        }

        var pagedIds = await query
            .Skip((page - 1) * perPage)
            .Take(perPage)
            .Select(p => p.Id)
            .ToListAsync(ct);

        if (pagedIds.Count == 0)
        {
            return (Array.Empty<Performer>(), totalCount);
        }

        var items = await _db.Performers
            .Include(p => p.Urls)
            .Include(p => p.Aliases)
            .Include(p => p.PerformerTags).ThenInclude(pt => pt.Tag).ThenInclude(tag => tag!.TagGroup)
            .Include(p => p.RemoteIds)
            .AsSplitQuery()
            .Where(p => pagedIds.Contains(p.Id))
            .AsNoTracking()
            .ToListAsync(ct);

        var orderMap = pagedIds.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);
        var sortedItems = items.OrderBy(p => orderMap.GetValueOrDefault(p.Id, int.MaxValue)).ToList();

        return (sortedItems, totalCount);
    }

    private CompoundSortRegistry<Performer> CreatePerformerMultiSortRegistry(int? userId)
        => new(new Dictionary<string, Action<CompoundSortQuery<Performer>, bool>>(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = (compound, desc) => compound.Append(performer => performer.Name, desc),
            ["rating"] = (compound, desc) => compound.AppendRating(desc),
            ["last_rated_at"] = (compound, desc) => compound.AppendLastRated(desc),
            ["favorited_at"] = (compound, desc) => compound.AppendLastFavorited(desc),
            ["created_at"] = (compound, desc) => compound.Append(performer => performer.CreatedAt, desc),
            ["updated_at"] = (compound, desc) => compound.Append(performer => performer.UpdatedAt, desc),
            ["birthdate"] = (compound, desc) => compound.Append(performer => performer.Birthdate, desc),
            ["video_count"] = (compound, desc) => compound.Append(performer => performer.VideoPerformers.Count, desc),
            ["audio_count"] = (compound, desc) => compound.Append(performer => performer.AudioPerformers.Count, desc),
            ["text_count"] = (compound, desc) => compound.Append(performer => performer.TextPerformers.Count, desc),
            ["image_count"] = (compound, desc) => compound.Append(performer => performer.ImagePerformers.Count, desc),
            ["gallery_count"] = (compound, desc) => compound.Append(performer => performer.GalleryPerformers.Count, desc),
            ["face_count"] = (compound, desc) => compound.AppendHostCount(desc),
            ["latest_video_date"] = (compound, desc) => compound.Append(performer => performer.VideoPerformers.Max(link => link.Video!.Date), desc),
            ["total_file_size"] = (compound, desc) => compound.Append(performer => performer.VideoPerformers.Sum(link => (long?)link.Video!.MaxFileSize) ?? 0L, desc),
            ["height"] = (compound, desc) => compound.Append(performer => performer.HeightCm, desc),
            ["weight"] = (compound, desc) => compound.Append(performer => performer.Weight, desc),
            ["tag_count"] = (compound, desc) => compound.Append(performer => performer.TagCount, desc),
            ["like_counter"] = (compound, desc) =>
            {
                if (userId is int selectedUserId)
                    compound.Append(performer => _db.UserEntityAffinities
                        .Where(affinity => affinity.UserId == selectedUserId && affinity.HostType == AffinityHostType.Video
                            && performer.VideoPerformers.Any(link => link.VideoId == affinity.HostId))
                        .Sum(affinity => affinity.LikeCount), desc);
            },
            ["play_count"] = (compound, desc) =>
            {
                if (userId is int selectedUserId)
                    compound.Append(performer => _db.UserEntityAffinities
                        .Where(affinity => affinity.UserId == selectedUserId && affinity.HostType == AffinityHostType.Video
                            && performer.VideoPerformers.Any(link => link.VideoId == affinity.HostId))
                        .Sum(affinity => affinity.ViewCount), desc);
            },
            ["last_like_at"] = (compound, desc) =>
            {
                if (userId is int selectedUserId)
                    compound.Append(performer => _db.Interactions
                        .Where(interaction => interaction.UserId == selectedUserId
                            && interaction.HostType == InteractionHostType.Video
                            && interaction.Kind == InteractionKind.LikeCount
                            && performer.VideoPerformers.Any(link => link.VideoId == interaction.HostId))
                        .Max(interaction => (DateTime?)interaction.At) ?? (desc ? DateTime.MinValue : DateTime.MaxValue), desc);
            },
            ["last_played_at"] = (compound, desc) =>
            {
                if (userId is int selectedUserId)
                    compound.Append(performer => _db.UserEntityAffinities
                        .Where(affinity => affinity.UserId == selectedUserId && affinity.HostType == AffinityHostType.Video
                            && performer.VideoPerformers.Any(link => link.VideoId == affinity.HostId))
                        .Max(affinity => affinity.LastConsumedAt) ?? (desc ? DateTime.MinValue : DateTime.MaxValue), desc);
            },
        });

    private IQueryable<Performer> ApplyPerformerMultiSort(
        IQueryable<Performer> query,
        IReadOnlyList<SortClause> clauses,
        CompoundSortRegistry<Performer> registry)
    {
        var userId = EngagementQueryHelpers.CurrentUserId(_db);
        var compound = CompoundSortQuery<Performer>.Create(
            _db, query, userId, AffinityHostType.Performer, RatingHostType.Performer,
            includeAffinity: clauses.Any(clause => clause.Key.Equals("favorited_at", StringComparison.OrdinalIgnoreCase)),
            includeRating: clauses.Any(EngagementQueryHelpers.RequiresRating),
            // The read scope can lift the face query filter from the whole query, so check the permission here.
            hostCounts: _db.CanCountFaces && clauses.Any(clause => clause.Key.Equals("face_count", StringComparison.OrdinalIgnoreCase))
                ? PerformerFaceCountQuery.Counts(_db)
                : null);
        registry.Apply(compound, clauses);

        return compound.Finish(performer => performer.Id, clauses[0].Direction == Core.Enums.SortDirection.Desc);
    }

    private IQueryable<Performer> ApplyLastLikeAtSort(IQueryable<Performer> query, bool desc)
    {
        var userId = EngagementQueryHelpers.CurrentUserId(_db);
        if (userId is not int selectedUserId)
            return desc ? query.OrderByDescending(performer => performer.Id) : query.OrderBy(performer => performer.Id);

        return desc
            ? query.OrderByDescending(performer => _db.Interactions
                .Where(interaction => interaction.UserId == selectedUserId
                    && interaction.HostType == InteractionHostType.Video
                    && interaction.Kind == InteractionKind.LikeCount
                    && performer.VideoPerformers.Any(link => link.VideoId == interaction.HostId))
                .Max(interaction => (DateTime?)interaction.At) ?? DateTime.MinValue).ThenByDescending(performer => performer.Id)
            : query.OrderBy(performer => _db.Interactions
                .Where(interaction => interaction.UserId == selectedUserId
                    && interaction.HostType == InteractionHostType.Video
                    && interaction.Kind == InteractionKind.LikeCount
                    && performer.VideoPerformers.Any(link => link.VideoId == interaction.HostId))
                .Max(interaction => (DateTime?)interaction.At) ?? DateTime.MaxValue).ThenBy(performer => performer.Id);
    }

}

public class TagRepository : ITagRepository
{
    private readonly record struct TagEntityPair(int TagId, int EntityId);

    private readonly CoveContext _db;
    public TagRepository(CoveContext db) => _db = db;

    private IQueryable<Tag> ApplyTagSearch(IQueryable<Tag> query, string? search)
    {
        var textQuery = FullTextSearchHelpers.Apply(_db, query, search);

        return FullTextSearchHelpers.ApplyNameMatches(textQuery, query, search, t => t.Aliases.Select(alias => alias.Alias));
    }

    public async Task<Tag?> GetByIdAsync(int id, CancellationToken ct = default)
        => await _db.Tags.FindAsync([id], ct);

    public async Task<Tag?> GetByIdWithRelationsAsync(int id, CancellationToken ct = default)
        => await _db.Tags
            .Include(t => t.Aliases)
            .Include(t => t.TagGroup)
            .Include(t => t.RemoteIds)
            .Include(t => t.ParentRelations).ThenInclude(tp => tp.Parent).ThenInclude(parent => parent!.TagGroup)
            .Include(t => t.ChildRelations).ThenInclude(tp => tp.Child).ThenInclude(child => child!.TagGroup)
            .AsSplitQuery()
            .FirstOrDefaultAsync(t => t.Id == id, ct);

    public async Task<Tag?> GetByNameAsync(string name, CancellationToken ct = default)
        => (await RelationNameResolver.ResolveTagsAsync(_db, [name], ct))
            .GetValueOrDefault(TagNameRules.NormalizeAlias(name) ?? string.Empty);

    public async Task<IReadOnlyList<Tag>> GetAllAsync(CancellationToken ct = default)
        => await _db.Tags.AsNoTracking().OrderBy(t => NaturalSort.Key(t.Name)).ToListAsync(ct);

    public async Task<Tag> AddAsync(Tag entity, CancellationToken ct = default)
    {
        _db.Tags.Add(entity);
        await _db.SaveChangesAsync(ct);
        return entity;
    }

    public async Task UpdateAsync(Tag entity, CancellationToken ct = default)
    {
        // Controller edit paths load a tracked tag first. Calling Update on that instance marks every
        // property modified, including an unchanged historical name, which would make the 1.2 write
        // guard reject an unrelated metadata repair. Preserve EF's property-level change detection;
        // retain the detached-entity behavior for repository callers that actually need attachment.
        if (_db.Entry(entity).State == EntityState.Detached)
            _db.Tags.Update(entity);
        await _db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        var entity = await _db.Tags.FindAsync([id], ct);
        if (entity != null)
        {
            _db.Tags.Remove(entity);
            await _db.SaveChangesAsync(ct);
        }
    }

    public async Task<int> CountAsync(CancellationToken ct = default)
        => await _db.Tags.CountAsync(ct);

    private async Task<IQueryable<Tag>> BuildQueryAsync(TagFilter? filter, string? search, CancellationToken ct)
    {
        ExpandedHierarchyCriterion? expandedParents = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(filter?.ParentsCriterion))
        {
            expandedParents = await HierarchicalCriterionExpander.ExpandTagsAsync(_db, filter!.ParentsCriterion!, ct);
        }
        var parentsCriterion = expandedParents?.Criterion ?? filter?.ParentsCriterion;

        ExpandedHierarchyCriterion? expandedChildren = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(filter?.ChildrenCriterion))
        {
            expandedChildren = await HierarchicalCriterionExpander.ExpandTagsAsync(_db, filter!.ChildrenCriterion!, ct);
        }
        var childrenCriterion = expandedChildren?.Criterion ?? filter?.ChildrenCriterion;

        var query = _db.Tags.AsQueryable();
        if (filter?.ExtensionMatchIds is { } ids)
            query = query.Where(tag => ids.Contains(tag.Id));

        if (filter != null)
        {
            if (!string.IsNullOrEmpty(filter.Name))
                query = query.Where(t => EF.Functions.ILike(t.Name, $"%{filter.Name}%"));
            if (filter.Favorite.HasValue)
                query = EngagementQueryHelpers.ApplyFavoriteCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Tag, new BoolCriterion { Value = filter.Favorite.Value });

            // Rating (overall) — minimum + advanced criterion, joined from the per-user Rating table.
            var currentUserId = EngagementQueryHelpers.CurrentUserId(_db);
            if (filter.Rating.HasValue)
                query = EngagementQueryHelpers.ApplyRatingMinimum(_db, query, currentUserId, RatingHostType.Tag, filter.Rating.Value);
            query = EngagementQueryHelpers.ApplyRatingCriterion(_db, query, currentUserId, RatingHostType.Tag, filter.RatingCriterion);
            query = EngagementQueryHelpers.ApplyLastRatedCriterion(_db, query, RatingHostType.Tag, filter.LastRatedAtCriterion);

            // Advanced criteria
            if (filter.FavoriteCriterion != null)
                query = EngagementQueryHelpers.ApplyFavoriteCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Tag, filter.FavoriteCriterion);
            query = EngagementQueryHelpers.ApplySaveForLaterCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Tag, filter.SaveForLaterCriterion);

            // What the last Research run found for the tag.
            if (!string.IsNullOrWhiteSpace(filter.ResearchOutcomeCriterion?.Value))
            {
                var outcome = filter.ResearchOutcomeCriterion.Value;
                query = filter.ResearchOutcomeCriterion.Modifier == CriterionModifier.NotEquals
                    ? query.Where(tag => !_db.EntityMatchResults.Any(result => result.TagId == tag.Id && result.Outcome == outcome))
                    : query.Where(tag => _db.EntityMatchResults.Any(result => result.TagId == tag.Id && result.Outcome == outcome));
            }

            // Multi-ID criteria
            query = FilterHelpers.ApplyMultiId(query, parentsCriterion, t => t.ParentRelations.Select(tp => tp.ParentId), expandedParents?.ValueGroups, expandedParents?.RequiredIdGroups);
            query = FilterHelpers.ApplyMultiId(query, childrenCriterion, t => t.ChildRelations.Select(tp => tp.ChildId), expandedChildren?.ValueGroups, expandedChildren?.RequiredIdGroups);
            query = FilterHelpers.ApplyStudioCriterion(query, filter.TagGroupsCriterion, t => t.TagGroupId);

            // Timestamp criteria
            query = FilterHelpers.ApplyTimestamp(query, filter.CreatedAtCriterion, t => t.CreatedAt);
            query = FilterHelpers.ApplyTimestamp(query, filter.UpdatedAtCriterion, t => t.UpdatedAt);

            // String criteria
            query = FilterHelpers.ApplyString(query, filter.NameCriterion, t => t.Name);
            query = FilterHelpers.ApplyString(query, filter.SortNameCriterion, t => t.SortName);
            query = FilterHelpers.ApplyString(query, filter.DescriptionCriterion, t => t.Description);

            query = FilterHelpers.ApplyRemoteId(query, filter.RemoteIdCriterion, filter.RemoteIdValueCriterion, tag => tag.RemoteIds, remoteId => remoteId.Endpoint, remoteId => remoteId.RemoteId);

            query = FilterHelpers.ApplyInt(query, filter.RemoteIdCountCriterion, t => t.RemoteIds.Count);
            query = FilterHelpers.ApplyBool(query, filter.HasImageCriterion, t =>
                (t.ImageBlobId != null && t.ImageBlobId != string.Empty)
                || (t.ImageOverrideBlobId != null && t.ImageOverrideBlobId != string.Empty));

            // Aliases criterion
            query = FilterHelpers.ApplyStringCollection(query, filter.AliasesCriterion, t => t.Aliases.Select(a => a.Alias));

            query = query.ApplyCustomFieldCriteria(_db, CustomFieldEntityTypes.Tag, filter.CustomFieldCriterion, filter.CustomFieldCriteria);
        }

        query = ApplyTagSearch(query, search);

        if (filter != null)
        {
            query = await ApplyTagCountCriteriaAsync(query, filter, ct);
        }
        return query;
    }

    public async Task<(IReadOnlyList<Tag> Items, int TotalCount)> FindAsync(TagFilter? filter, FindFilter? findFilter, CancellationToken ct = default)
    {
        using var relativeDates = RelativeDateEvaluation.Begin();
        var query = await BuildQueryAsync(filter, findFilter?.Q, ct);
        query = await FilterExpressionQuery.ApplyAsync(query, filter?.Expression, async (source, leaf) =>
        {
            var matches = await BuildQueryAsync(leaf, leaf.SearchText, ct);
            return source.Where(item => matches.Any(match => match.Id == item.Id));
        });

        var perPage = findFilter?.PerPage ?? 25;
        if (perPage <= 0)
        {
            var count = await query.CountAsync(ct);
            return (Array.Empty<Tag>(), count);
        }

        var totalCount = await query.AsNoTracking().CountAsync(ct);

        var multiSortRegistry = CreateTagMultiSortRegistry();
        var sortClauses = multiSortRegistry.Normalize(findFilter?.Sorts);
        var primarySort = sortClauses.FirstOrDefault();
        var hasExplicitSort = sortClauses.Count > 0 || !string.IsNullOrWhiteSpace(findFilter?.Sort);
        var sort = primarySort?.Key ?? findFilter?.Sort ?? "name";
        var desc = primarySort?.Direction == Core.Enums.SortDirection.Desc
            || (primarySort is null && findFilter?.Direction == Core.Enums.SortDirection.Desc);
        query = sortClauses.Count > 1
            ? ApplyTagMultiSort(query, sortClauses, multiSortRegistry)
            : FilterHelpers.TryParseCustomFieldSort(sort, out _, out _)
            ? query.ApplyCustomFieldSort(_db, CustomFieldEntityTypes.Tag, sort, desc)
            : sort switch
            {
            "name" => ApplyStableTagSort(query, t => NaturalSort.Key(t.Name), desc),
            "rating" => EngagementQueryHelpers.ApplyRatingSort(_db, query, EngagementQueryHelpers.CurrentUserId(_db), RatingHostType.Tag, desc),
            "last_rated_at" => EngagementQueryHelpers.ApplyLastRatedSort(_db, query, RatingHostType.Tag, desc),
            "favorited_at" => EngagementQueryHelpers.ApplyLastFavoritedSort(_db, query, AffinityHostType.Tag, desc),
            "tag_group" => ApplyTagGroupSort(query, desc),
            "video_count" => ApplyStableTagSort(query, t => t.VideoCount, desc),
            "gallery_count" => ApplyStableTagSort(query, t => t.GalleryCount, desc),
            "group_count" => ApplyStableTagSort(query, t => t.GroupCount, desc),
            "image_count" => ApplyStableTagSort(query, t => t.ImageCount, desc),
            "performer_count" => ApplyStableTagSort(query, t => t.PerformerCount, desc),
            "studio_count" => ApplyStableTagSort(query, t => t.StudioCount, desc),
            "latest_video_date" => ApplyStableTagSort(query, t => t.VideoTags.Max(st => st.Video!.Date), desc),
            "total_file_size" => ApplyStableTagSort(query, t => t.VideoTags.Sum(st => (long?)st.Video!.MaxFileSize) ?? 0L, desc),
            "created_at" => ApplyStableTagSort(query, t => t.CreatedAt, desc),
            "updated_at" => ApplyStableTagSort(query, t => t.UpdatedAt, desc),
            "random" => SeededRandomOrdering.OrderBy(query, findFilter?.Seed, t => t.Id, desc),
            _ => ApplyStableTagSort(query, t => t.UpdatedAt, desc),
            };
        if (!hasExplicitSort || FullTextSearchHelpers.IsRelevanceSort(sort))
            query = NameMatchOrdering.Apply(query, findFilter?.Q,
                tag => tag.Name,
                tag => EngagementQueryHelpers.FavoriteHostIds(_db, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Tag).Contains(tag.Id),
                tag => tag.Aliases.Select(alias => alias.Alias));

        var page = findFilter?.Page ?? 1;
        var pagedIds = await query
            .Skip((page - 1) * perPage)
            .Take(perPage)
            .Select(t => t.Id)
            .ToListAsync(ct);

        if (pagedIds.Count == 0)
        {
            return (Array.Empty<Tag>(), totalCount);
        }

        var items = await _db.Tags
            .Include(t => t.Aliases)
            .Include(t => t.TagGroup)
            .AsSplitQuery()
            .Where(t => pagedIds.Contains(t.Id))
            .AsNoTracking()
            .ToListAsync(ct);

        var orderMap = pagedIds.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);
        var sortedItems = items.OrderBy(t => orderMap.GetValueOrDefault(t.Id, int.MaxValue)).ToList();

        return (sortedItems, totalCount);
    }

    private static IQueryable<Tag> ApplyTagGroupSort(IQueryable<Tag> query, bool desc)
    {
        var sortQuery = query.Select(tag => new
        {
            Tag = tag,
            HasGroup = tag.TagGroupId.HasValue,
            GroupSortOrder = tag.TagGroup != null ? tag.TagGroup.SortOrder : int.MaxValue,
            GroupName = tag.TagGroup != null ? tag.TagGroup.Name : null,
            tag.Name,
        });

        return desc
            ? sortQuery.OrderBy(item => item.HasGroup ? 0 : 1).ThenByDescending(item => item.GroupSortOrder).ThenByDescending(item => NaturalSort.Key(item.GroupName)).ThenByDescending(item => NaturalSort.Key(item.Name)).ThenByDescending(item => item.Tag.Id).Select(item => item.Tag)
            : sortQuery.OrderBy(item => item.HasGroup ? 0 : 1).ThenBy(item => item.GroupSortOrder).ThenBy(item => NaturalSort.Key(item.GroupName)).ThenBy(item => NaturalSort.Key(item.Name)).ThenBy(item => item.Tag.Id).Select(item => item.Tag);
    }

    private static IOrderedQueryable<Tag> ApplyStableTagSort<TKey>(
        IQueryable<Tag> query,
        Expression<Func<Tag, TKey>> keySelector,
        bool desc)
        => desc
            ? query.OrderByDescending(keySelector).ThenByDescending(tag => tag.Id)
            : query.OrderBy(keySelector).ThenBy(tag => tag.Id);

    private static CompoundSortRegistry<Tag> CreateTagMultiSortRegistry()
        => new(new Dictionary<string, Action<CompoundSortQuery<Tag>, bool>>(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = (compound, desc) => compound.Append(tag => tag.Name, desc),
            ["rating"] = (compound, desc) => compound.AppendRating(desc),
            ["last_rated_at"] = (compound, desc) => compound.AppendLastRated(desc),
            ["favorited_at"] = (compound, desc) => compound.AppendLastFavorited(desc),
            ["video_count"] = (compound, desc) => compound.Append(tag => tag.VideoCount, desc),
            ["gallery_count"] = (compound, desc) => compound.Append(tag => tag.GalleryCount, desc),
            ["group_count"] = (compound, desc) => compound.Append(tag => tag.GroupCount, desc),
            ["image_count"] = (compound, desc) => compound.Append(tag => tag.ImageCount, desc),
            ["performer_count"] = (compound, desc) => compound.Append(tag => tag.PerformerCount, desc),
            ["studio_count"] = (compound, desc) => compound.Append(tag => tag.StudioCount, desc),
            ["latest_video_date"] = (compound, desc) => compound.Append(tag => tag.VideoTags.Max(link => link.Video!.Date), desc),
            ["total_file_size"] = (compound, desc) => compound.Append(tag => tag.VideoTags.Sum(link => (long?)link.Video!.MaxFileSize) ?? 0L, desc),
            ["created_at"] = (compound, desc) => compound.Append(tag => tag.CreatedAt, desc),
            ["updated_at"] = (compound, desc) => compound.Append(tag => tag.UpdatedAt, desc),
        });

    private IQueryable<Tag> ApplyTagMultiSort(IQueryable<Tag> query, IReadOnlyList<SortClause> clauses, CompoundSortRegistry<Tag> registry)
    {
        var userId = EngagementQueryHelpers.CurrentUserId(_db);
        var compound = CompoundSortQuery<Tag>.Create(
            _db, query, userId, AffinityHostType.Tag, RatingHostType.Tag,
            includeAffinity: clauses.Any(clause => clause.Key.Equals("favorited_at", StringComparison.OrdinalIgnoreCase)),
            includeRating: clauses.Any(EngagementQueryHelpers.RequiresRating));
        registry.Apply(compound, clauses);

        return compound.Finish(tag => tag.Id, clauses[0].Direction == Core.Enums.SortDirection.Desc);
    }

    private async Task<IQueryable<Tag>> ApplyTagCountCriteriaAsync(IQueryable<Tag> query, TagFilter filter, CancellationToken ct)
    {
        query = filter.VideoCountIncludesChildren
            ? query
            : FilterHelpers.ApplyInt(query, filter.VideoCountCriterion, t => t.VideoCount);
        query = filter.PerformerCountIncludesChildren
            ? query
            : FilterHelpers.ApplyInt(query, filter.PerformerCountCriterion, t => t.PerformerCount);
        query = filter.ImageCountIncludesChildren
            ? query
            : FilterHelpers.ApplyInt(query, filter.ImageCountCriterion, t => t.ImageCount);
        query = filter.GalleryCountIncludesChildren
            ? query
            : FilterHelpers.ApplyInt(query, filter.GalleryCountCriterion, t => t.GalleryCount);
        query = filter.StudioCountIncludesChildren
            ? query
            : FilterHelpers.ApplyInt(query, filter.StudioCountCriterion, t => t.StudioCount);
        query = filter.GroupCountIncludesChildren
            ? query
            : FilterHelpers.ApplyInt(query, filter.GroupCountCriterion, t => t.GroupCount);
        query = FilterHelpers.ApplyInt(query, filter.ParentCountCriterion, t => t.ParentRelations.Count);
        query = FilterHelpers.ApplyInt(query, filter.ChildCountCriterion, t => t.ChildRelations.Count);

        if (!NeedsChildTagCountAggregation(filter))
        {
            return query;
        }

        var candidateTagIds = await query.Select(t => t.Id).ToListAsync(ct);
        if (candidateTagIds.Count == 0)
        {
            return query.Where(_ => false);
        }

        var tagAndDescendantIdsByTagId = await GetTagAndDescendantIdsByTagIdAsync(candidateTagIds, ct);
        var relevantTagIds = tagAndDescendantIdsByTagId.Values.SelectMany(tagIds => tagIds).Distinct().ToArray();
        var rootTagIdsByDescendantTagId = BuildRootTagIdsByDescendantTagId(tagAndDescendantIdsByTagId);

        Dictionary<int, int>? videoCountsByTagId = null;
        Dictionary<int, int>? performerCountsByTagId = null;
        Dictionary<int, int>? imageCountsByTagId = null;
        Dictionary<int, int>? galleryCountsByTagId = null;
        Dictionary<int, int>? studioCountsByTagId = null;
        Dictionary<int, int>? groupCountsByTagId = null;

        if (filter.VideoCountIncludesChildren && filter.VideoCountCriterion != null)
        {
            videoCountsByTagId = CountDistinctEntitiesByRootTagId(
                await _db.Set<VideoTag>()
                    .AsNoTracking()
                    .Where(videoTag => relevantTagIds.Contains(videoTag.TagId))
                    .Select(videoTag => new TagEntityPair(videoTag.TagId, videoTag.VideoId))
                    .ToListAsync(ct),
                rootTagIdsByDescendantTagId);
        }

        if (filter.PerformerCountIncludesChildren && filter.PerformerCountCriterion != null)
        {
            performerCountsByTagId = CountDistinctEntitiesByRootTagId(
                await _db.Set<PerformerTag>()
                    .AsNoTracking()
                    .Where(performerTag => relevantTagIds.Contains(performerTag.TagId))
                    .Select(performerTag => new TagEntityPair(performerTag.TagId, performerTag.PerformerId))
                    .ToListAsync(ct),
                rootTagIdsByDescendantTagId);
        }

        if (filter.ImageCountIncludesChildren && filter.ImageCountCriterion != null)
        {
            imageCountsByTagId = CountDistinctEntitiesByRootTagId(
                await _db.Set<ImageTag>()
                    .AsNoTracking()
                    .Where(imageTag => relevantTagIds.Contains(imageTag.TagId))
                    .Select(imageTag => new TagEntityPair(imageTag.TagId, imageTag.ImageId))
                    .ToListAsync(ct),
                rootTagIdsByDescendantTagId);
        }

        if (filter.GalleryCountIncludesChildren && filter.GalleryCountCriterion != null)
        {
            galleryCountsByTagId = CountDistinctEntitiesByRootTagId(
                await _db.Set<GalleryTag>()
                    .AsNoTracking()
                    .Where(galleryTag => relevantTagIds.Contains(galleryTag.TagId))
                    .Select(galleryTag => new TagEntityPair(galleryTag.TagId, galleryTag.GalleryId))
                    .ToListAsync(ct),
                rootTagIdsByDescendantTagId);
        }

        if (filter.StudioCountIncludesChildren && filter.StudioCountCriterion != null)
        {
            studioCountsByTagId = CountDistinctEntitiesByRootTagId(
                await _db.Set<StudioTag>()
                    .AsNoTracking()
                    .Where(studioTag => relevantTagIds.Contains(studioTag.TagId))
                    .Select(studioTag => new TagEntityPair(studioTag.TagId, studioTag.StudioId))
                    .ToListAsync(ct),
                rootTagIdsByDescendantTagId);
        }

        if (filter.GroupCountIncludesChildren && filter.GroupCountCriterion != null)
        {
            groupCountsByTagId = CountDistinctEntitiesByRootTagId(
                await _db.Set<GroupTag>()
                    .AsNoTracking()
                    .Where(groupTag => relevantTagIds.Contains(groupTag.TagId))
                    .Select(groupTag => new TagEntityPair(groupTag.TagId, groupTag.GroupId))
                    .ToListAsync(ct),
                rootTagIdsByDescendantTagId);
        }

        var matchingTagIds = candidateTagIds.Where(tagId =>
        {
            return MatchesTagCountCriterion(filter.VideoCountCriterion, filter.VideoCountIncludesChildren, tagId, videoCountsByTagId)
                && MatchesTagCountCriterion(filter.PerformerCountCriterion, filter.PerformerCountIncludesChildren, tagId, performerCountsByTagId)
                && MatchesTagCountCriterion(filter.ImageCountCriterion, filter.ImageCountIncludesChildren, tagId, imageCountsByTagId)
                && MatchesTagCountCriterion(filter.GalleryCountCriterion, filter.GalleryCountIncludesChildren, tagId, galleryCountsByTagId)
                && MatchesTagCountCriterion(filter.StudioCountCriterion, filter.StudioCountIncludesChildren, tagId, studioCountsByTagId)
                && MatchesTagCountCriterion(filter.GroupCountCriterion, filter.GroupCountIncludesChildren, tagId, groupCountsByTagId);
        }).ToArray();

        if (matchingTagIds.Length == 0)
        {
            return query.Where(_ => false);
        }

        return matchingTagIds.Length == candidateTagIds.Count ? query : query.Where(tag => matchingTagIds.Contains(tag.Id));
    }

    private async Task<Dictionary<int, int[]>> GetTagAndDescendantIdsByTagIdAsync(IReadOnlyCollection<int> rootTagIds, CancellationToken ct)
    {
        var relations = await _db.Set<TagParent>()
            .AsNoTracking()
            .Select(relation => new { relation.ParentId, relation.ChildId })
            .ToListAsync(ct);

        var childIdsByParentId = relations
            .GroupBy(relation => relation.ParentId)
            .ToDictionary(group => group.Key, group => group.Select(relation => relation.ChildId).ToArray());

        var tagAndDescendantIdsByTagId = new Dictionary<int, int[]>(rootTagIds.Count);
        foreach (var rootTagId in rootTagIds)
        {
            var visited = new HashSet<int> { rootTagId };
            var queue = new Queue<int>();
            queue.Enqueue(rootTagId);

            while (queue.Count > 0)
            {
                var currentTagId = queue.Dequeue();
                if (!childIdsByParentId.TryGetValue(currentTagId, out var childIds))
                {
                    continue;
                }

                foreach (var childId in childIds)
                {
                    if (visited.Add(childId))
                    {
                        queue.Enqueue(childId);
                    }
                }
            }

            tagAndDescendantIdsByTagId[rootTagId] = [.. visited];
        }

        return tagAndDescendantIdsByTagId;
    }

    private static bool NeedsChildTagCountAggregation(TagFilter filter)
        => (filter.VideoCountIncludesChildren && filter.VideoCountCriterion != null)
        || (filter.PerformerCountIncludesChildren && filter.PerformerCountCriterion != null)
        || (filter.ImageCountIncludesChildren && filter.ImageCountCriterion != null)
        || (filter.GalleryCountIncludesChildren && filter.GalleryCountCriterion != null)
        || (filter.StudioCountIncludesChildren && filter.StudioCountCriterion != null)
        || (filter.GroupCountIncludesChildren && filter.GroupCountCriterion != null);

    private static Dictionary<int, int[]> BuildRootTagIdsByDescendantTagId(IReadOnlyDictionary<int, int[]> tagAndDescendantIdsByTagId)
    {
        var rootTagIdsByDescendantTagId = new Dictionary<int, List<int>>();
        foreach (var (rootTagId, descendantTagIds) in tagAndDescendantIdsByTagId)
        {
            foreach (var descendantTagId in descendantTagIds)
            {
                if (!rootTagIdsByDescendantTagId.TryGetValue(descendantTagId, out var rootTagIds))
                {
                    rootTagIds = [];
                    rootTagIdsByDescendantTagId[descendantTagId] = rootTagIds;
                }

                rootTagIds.Add(rootTagId);
            }
        }

        return rootTagIdsByDescendantTagId.ToDictionary(entry => entry.Key, entry => entry.Value.ToArray());
    }

    private static Dictionary<int, int> CountDistinctEntitiesByRootTagId(IEnumerable<TagEntityPair> pairs, IReadOnlyDictionary<int, int[]> rootTagIdsByDescendantTagId)
    {
        var entityIdsByRootTagId = new Dictionary<int, HashSet<int>>();
        foreach (var pair in pairs)
        {
            if (!rootTagIdsByDescendantTagId.TryGetValue(pair.TagId, out var rootTagIds))
            {
                continue;
            }

            foreach (var rootTagId in rootTagIds)
            {
                if (!entityIdsByRootTagId.TryGetValue(rootTagId, out var entityIds))
                {
                    entityIds = [];
                    entityIdsByRootTagId[rootTagId] = entityIds;
                }

                entityIds.Add(pair.EntityId);
            }
        }

        return entityIdsByRootTagId.ToDictionary(entry => entry.Key, entry => entry.Value.Count);
    }

    private static bool MatchesTagCountCriterion(IntCriterion? criterion, bool includeChildren, int rootTagId, Dictionary<int, int>? countsByTagId)
    {
        if (criterion == null || !includeChildren)
        {
            return true;
        }

        var value = 0;
        if (countsByTagId != null && countsByTagId.TryGetValue(rootTagId, out var count))
        {
            value = count;
        }

        return MatchesIntCriterion(criterion, value);
    }

    private static bool MatchesIntCriterion(IntCriterion criterion, int value)
    {
        var upperBound = criterion.Value2 ?? criterion.Value;
        return criterion.Modifier switch
        {
            CriterionModifier.Equals => value == criterion.Value,
            CriterionModifier.NotEquals => value != criterion.Value,
            CriterionModifier.GreaterThan => value > criterion.Value,
            CriterionModifier.LessThan => value < criterion.Value,
            CriterionModifier.Between => value >= criterion.Value && value <= upperBound,
            CriterionModifier.NotBetween => value < criterion.Value || value > upperBound,
            CriterionModifier.IsNull => value == 0,
            CriterionModifier.NotNull => value > 0,
            _ => true,
        };
    }

    public async Task<IReadOnlyList<Tag>> FindByNamesAsync(IReadOnlyList<string> names, CancellationToken ct = default)
    {
        var lookup = await RelationNameResolver.ResolveTagsAsync(_db, names, ct);
        return lookup.Values.DistinctBy(tag => tag.Id).ToList();
    }

    public async Task<Dictionary<string, Tag>> FindOrCreateByNamesAsync(IReadOnlyList<string> names, CancellationToken ct = default)
    {
        const string legacyTagNameUniqueConstraint = "IX_tags_Name";
        const string sharedTagNamespaceUniqueConstraint = "UQ_tag_name_claims_namespace";
        const int maxAttempts = 3;

        var normalizedNames = names
            .Where(static n => !string.IsNullOrWhiteSpace(n))
            .Select(static n => n.Trim())
            .Distinct(TagNameRules.NamespaceComparer)
            .ToArray();

        if (normalizedNames.Length == 0)
            return new Dictionary<string, Tag>(TagNameRules.NamespaceComparer);

        for (var attempt = 0; attempt < maxAttempts; attempt++)
        {
            var byName = await RelationNameResolver.ResolveTagsAsync(_db, normalizedNames, ct);
            var created = new List<Tag>();
            foreach (var name in normalizedNames)
            {
                if (byName.ContainsKey(name)) continue;
                var tag = new Tag { Name = name, SortName = name };
                _db.Tags.Add(tag);
                byName[name] = tag;
                created.Add(tag);
            }

            if (created.Count == 0) return byName;

            try
            {
                await _db.SaveChangesAsync(ct);
                return byName;
            }
            catch (TagNameConflictException) when (attempt < maxAttempts - 1)
            {
                foreach (var tag in created)
                    _db.Entry(tag).State = EntityState.Detached;
            }
            catch (Microsoft.EntityFrameworkCore.DbUpdateException ex)
                when (attempt < maxAttempts - 1)
            {
                var inner = ex.InnerException;
                var sqlState = inner?.GetType().GetProperty("SqlState")?.GetValue(inner) as string;
                var constraint = inner?.GetType().GetProperty("ConstraintName")?.GetValue(inner) as string;
                if (sqlState is not "23505" and not "23P01"
                    || constraint is not legacyTagNameUniqueConstraint and not sharedTagNamespaceUniqueConstraint)
                    throw;
                foreach (var tag in created)
                    _db.Entry(tag).State = Microsoft.EntityFrameworkCore.EntityState.Detached;
            }
        }

        throw new InvalidOperationException("Could not resolve tags after duplicate-name retry.");
    }
}

public class StudioRepository : IStudioRepository
{
    private readonly CoveContext _db;
    public StudioRepository(CoveContext db) => _db = db;

    private IQueryable<Studio> ApplyStudioSearch(IQueryable<Studio> query, string? search)
    {
        var textQuery = FullTextSearchHelpers.Apply(_db, query, search);

        var withAliases = FullTextSearchHelpers.ApplyNameMatches(textQuery, query, search, s => s.Aliases.Select(alias => alias.Alias));

        return FullTextSearchHelpers.ApplyRelationalMatches(withAliases, query, search,
            tagSelectors: [s => s.StudioTags.Where(st => st.Tag != null).Select(st => st.Tag!)]);
    }

    private IQueryable<Studio> ApplyStudioRatingSort(IQueryable<Studio> query, bool desc)
        => EngagementQueryHelpers.ApplyRatingSort(_db, query, EngagementQueryHelpers.CurrentUserId(_db), RatingHostType.Studio, desc);

    public async Task<Studio?> GetByIdAsync(int id, CancellationToken ct = default) => await _db.Studios.FindAsync([id], ct);

    public async Task<Studio?> GetByIdWithRelationsAsync(int id, CancellationToken ct = default)
        => await _db.Studios
            .Include(s => s.Parent)
            .Include(s => s.Urls).Include(s => s.Aliases)
            .Include(s => s.StudioTags).ThenInclude(st => st.Tag).ThenInclude(tag => tag!.TagGroup)
            .Include(s => s.RemoteIds)
            .AsSplitQuery()
            .FirstOrDefaultAsync(s => s.Id == id, ct);

    public async Task<IReadOnlyList<Studio>> GetAllAsync(CancellationToken ct = default)
        => await _db.Studios.AsNoTracking().OrderBy(s => NaturalSort.Key(s.Name)).ToListAsync(ct);

    public async Task<Studio> AddAsync(Studio entity, CancellationToken ct = default)
    {
        _db.Studios.Add(entity);
        await _db.SaveChangesAsync(ct);
        return entity;
    }

    public async Task UpdateAsync(Studio entity, CancellationToken ct = default)
    {
        if (_db.Entry(entity).State == EntityState.Detached)
        {
            var original = await _db.Studios.AsNoTracking()
                .SingleOrDefaultAsync(studio => studio.Id == entity.Id, ct);
            _db.Studios.Update(entity);
            if (original != null)
                _db.Entry(entity).OriginalValues.SetValues(original);
        }
        await _db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        var entity = await _db.Studios.FindAsync([id], ct);
        if (entity != null) { _db.Studios.Remove(entity); await _db.SaveChangesAsync(ct); }
    }

    public async Task<int> CountAsync(CancellationToken ct = default) => await _db.Studios.CountAsync(ct);

    private async Task<IQueryable<Studio>> BuildQueryAsync(StudioFilter? filter, string? search, CancellationToken ct)
    {
        ExpandedHierarchyCriterion? expandedTags = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(filter?.TagsCriterion))
        {
            expandedTags = await HierarchicalCriterionExpander.ExpandTagsAsync(_db, filter!.TagsCriterion!, ct);
            filter.TagsCriterion = expandedTags.Criterion;
        }

        var query = _db.Studios.AsQueryable();
        if (filter != null)
        {
            if (!string.IsNullOrEmpty(filter.Name)) query = query.Where(s => EF.Functions.ILike(s.Name, $"%{filter.Name}%"));
            if (filter.Favorite.HasValue) query = EngagementQueryHelpers.ApplyFavoriteCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Studio, new BoolCriterion { Value = filter.Favorite.Value });
            if (filter.ParentId.HasValue) query = query.Where(s => s.ParentId == filter.ParentId.Value);
            if (filter.TagIds?.Count > 0) query = query.Where(s => s.StudioTags.Any(st => filter.TagIds.Contains(st.TagId)));

            // Advanced criteria
            query = EngagementQueryHelpers.ApplyRatingCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), RatingHostType.Studio, filter.RatingCriterion);
            query = EngagementQueryHelpers.ApplyLastRatedCriterion(_db, query, RatingHostType.Studio, filter.LastRatedAtCriterion);
            query = FilterHelpers.ApplyInt(query, filter.VideoCountCriterion, s => s.VideoCount);
            query = FilterHelpers.ApplyInt(query, filter.GalleryCountCriterion, s => s.GalleryCount);
            query = FilterHelpers.ApplyInt(query, filter.ImageCountCriterion, s => s.ImageCount);

            if (filter.FavoriteCriterion != null)
                query = EngagementQueryHelpers.ApplyFavoriteCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Studio, filter.FavoriteCriterion);
            query = EngagementQueryHelpers.ApplySaveForLaterCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Studio, filter.SaveForLaterCriterion);

            // What the last Research run found for the studio.
            if (!string.IsNullOrWhiteSpace(filter.ResearchOutcomeCriterion?.Value))
            {
                var outcome = filter.ResearchOutcomeCriterion.Value;
                query = filter.ResearchOutcomeCriterion.Modifier == CriterionModifier.NotEquals
                    ? query.Where(studio => !_db.EntityMatchResults.Any(result => result.StudioId == studio.Id && result.Outcome == outcome))
                    : query.Where(studio => _db.EntityMatchResults.Any(result => result.StudioId == studio.Id && result.Outcome == outcome));
            }

            // Multi-ID criteria
            query = FilterHelpers.ApplyMultiId(query, filter.TagsCriterion, s => s.StudioTags.Select(st => st.TagId), expandedTags?.ValueGroups, expandedTags?.RequiredIdGroups);

            // String criteria
            query = FilterHelpers.ApplyStringCollection(query, filter.UrlCriterion, s => s.Urls.Select(u => u.Url));

            query = FilterHelpers.ApplyRemoteId(query, filter.RemoteIdCriterion, filter.RemoteIdValueCriterion, studio => studio.RemoteIds, remoteId => remoteId.Endpoint, remoteId => remoteId.RemoteId);

            query = FilterHelpers.ApplyInt(query, filter.RemoteIdCountCriterion, s => s.RemoteIds.Count);
            query = FilterHelpers.ApplyBool(query, filter.HasImageCriterion, s =>
                (s.ImageBlobId != null && s.ImageBlobId != string.Empty)
                || (s.ImageOverrideBlobId != null && s.ImageOverrideBlobId != string.Empty));

            // Timestamp criteria
            query = FilterHelpers.ApplyTimestamp(query, filter.CreatedAtCriterion, s => s.CreatedAt);
            query = FilterHelpers.ApplyTimestamp(query, filter.UpdatedAtCriterion, s => s.UpdatedAt);

            // String criteria
            query = FilterHelpers.ApplyString(query, filter.NameCriterion, s => s.Name);
            query = FilterHelpers.ApplyString(query, filter.DetailsCriterion, s => s.Details);

            // Aliases criterion
            query = FilterHelpers.ApplyStringCollection(query, filter.AliasesCriterion, s => s.Aliases.Select(a => a.Alias));

            // Parents (multi-ID on the single parent studio FK)
            query = FilterHelpers.ApplyStudioCriterion(query, filter.ParentsCriterion, s => s.ParentId);

            // Count criteria
            query = FilterHelpers.ApplyInt(query, filter.ParentCountCriterion, s => s.ParentId.HasValue ? 1 : 0);
            query = FilterHelpers.ApplyInt(query, filter.ChildCountCriterion, s => s.ChildStudioCount);
            query = FilterHelpers.ApplyInt(query, filter.TagCountCriterion, s => s.TagCount);
            query = FilterHelpers.ApplyInt(query, filter.GroupCountCriterion, s => s.GroupCount);

            // Bool criteria
            if (filter.OrganizedCriterion != null)
                query = query.Where(s => s.Organized == filter.OrganizedCriterion.Value);

            query = query.ApplyCustomFieldCriteria(_db, CustomFieldEntityTypes.Studio, filter.CustomFieldCriterion, filter.CustomFieldCriteria);
        }
        query = ApplyStudioSearch(query, search);
        return query;
    }

    public async Task<(IReadOnlyList<Studio> Items, int TotalCount)> FindAsync(StudioFilter? filter, FindFilter? findFilter, CancellationToken ct = default)
    {
        using var relativeDates = RelativeDateEvaluation.Begin();
        var query = await BuildQueryAsync(filter, findFilter?.Q, ct);
        query = await FilterExpressionQuery.ApplyAsync(query, filter?.Expression, async (source, leaf) =>
        {
            var matches = await BuildQueryAsync(leaf, leaf.SearchText, ct);
            return source.Where(item => matches.Any(match => match.Id == item.Id));
        });

        var perPage = findFilter?.PerPage ?? 25;
        if (perPage <= 0)
        {
            var count = await query.CountAsync(ct);
            return (Array.Empty<Studio>(), count);
        }

        var totalCount = await query.AsNoTracking().CountAsync(ct);
        var multiSortRegistry = CreateStudioMultiSortRegistry();
        var sortClauses = multiSortRegistry.Normalize(findFilter?.Sorts);
        var primarySort = sortClauses.FirstOrDefault();
        var hasExplicitSort = sortClauses.Count > 0 || !string.IsNullOrWhiteSpace(findFilter?.Sort);
        var sort = primarySort?.Key ?? findFilter?.Sort ?? "name";
        var desc = primarySort?.Direction == Core.Enums.SortDirection.Desc
            || (primarySort is null && findFilter?.Direction == Core.Enums.SortDirection.Desc);
        query = sortClauses.Count > 1
            ? ApplyStudioMultiSort(query, sortClauses, multiSortRegistry)
            : FilterHelpers.TryParseCustomFieldSort(sort, out _, out _)
            ? query.ApplyCustomFieldSort(_db, CustomFieldEntityTypes.Studio, sort, desc)
            : sort switch
            {
            "name" => desc ? query.OrderByDescending(s => NaturalSort.Key(s.Name)).ThenByDescending(s => s.Id) : query.OrderBy(s => NaturalSort.Key(s.Name)).ThenBy(s => s.Id),
            "video_count" => desc ? query.OrderByDescending(s => s.VideoCount).ThenByDescending(s => s.Id) : query.OrderBy(s => s.VideoCount).ThenBy(s => s.Id),
            "gallery_count" => desc ? query.OrderByDescending(s => s.GalleryCount).ThenByDescending(s => s.Id) : query.OrderBy(s => s.GalleryCount).ThenBy(s => s.Id),
            "image_count" => desc ? query.OrderByDescending(s => s.ImageCount).ThenByDescending(s => s.Id) : query.OrderBy(s => s.ImageCount).ThenBy(s => s.Id),
            "latest_video_date" => desc ? query.OrderByDescending(s => s.Videos.Max(video => video.Date)).ThenByDescending(s => s.Id) : query.OrderBy(s => s.Videos.Max(video => video.Date)).ThenBy(s => s.Id),
            "total_file_size" => desc ? query.OrderByDescending(s => s.Videos.Sum(video => (long?)video.MaxFileSize) ?? 0L).ThenByDescending(s => s.Id) : query.OrderBy(s => s.Videos.Sum(video => (long?)video.MaxFileSize) ?? 0L).ThenBy(s => s.Id),
            "rating" => ApplyStudioRatingSort(query, desc),
            "last_rated_at" => EngagementQueryHelpers.ApplyLastRatedSort(_db, query, RatingHostType.Studio, desc),
            "favorited_at" => EngagementQueryHelpers.ApplyLastFavoritedSort(_db, query, AffinityHostType.Studio, desc),
            "parent_count" => desc ? query.OrderByDescending(s => s.ParentId.HasValue ? 1 : 0).ThenByDescending(s => s.Id) : query.OrderBy(s => s.ParentId.HasValue ? 1 : 0).ThenBy(s => s.Id),
            "child_count" => desc ? query.OrderByDescending(s => s.ChildStudioCount).ThenByDescending(s => s.Id) : query.OrderBy(s => s.ChildStudioCount).ThenBy(s => s.Id),
            "tag_count" => desc ? query.OrderByDescending(s => s.TagCount).ThenByDescending(s => s.Id) : query.OrderBy(s => s.TagCount).ThenBy(s => s.Id),
            "created_at" => desc ? query.OrderByDescending(s => s.CreatedAt).ThenByDescending(s => s.Id) : query.OrderBy(s => s.CreatedAt).ThenBy(s => s.Id),
            "updated_at" => desc ? query.OrderByDescending(s => s.UpdatedAt).ThenByDescending(s => s.Id) : query.OrderBy(s => s.UpdatedAt).ThenBy(s => s.Id),
            "random" => SeededRandomOrdering.OrderBy(query, findFilter?.Seed, s => s.Id, desc),
            _ => desc ? query.OrderByDescending(s => s.UpdatedAt).ThenByDescending(s => s.Id) : query.OrderBy(s => s.UpdatedAt).ThenBy(s => s.Id),
            };
        if (!hasExplicitSort || FullTextSearchHelpers.IsRelevanceSort(sort))
            query = NameMatchOrdering.Apply(query, findFilter?.Q,
                studio => studio.Name,
                studio => EngagementQueryHelpers.FavoriteHostIds(_db, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Studio).Contains(studio.Id),
                studio => studio.Aliases.Select(alias => alias.Alias));
        var page = findFilter?.Page ?? 1;
        var pagedIds = await query
            .Skip((page - 1) * perPage)
            .Take(perPage)
            .Select(s => s.Id)
            .ToListAsync(ct);

        if (pagedIds.Count == 0)
        {
            return (Array.Empty<Studio>(), totalCount);
        }

        var items = await _db.Studios
            .Include(s => s.Parent)
            .Include(s => s.Urls)
            .Include(s => s.Aliases)
            .Include(s => s.StudioTags).ThenInclude(st => st.Tag).ThenInclude(tag => tag!.TagGroup)
            .Include(s => s.RemoteIds)
            .AsSplitQuery()
            .Where(s => pagedIds.Contains(s.Id))
            .AsNoTracking()
            .ToListAsync(ct);

        var orderMap = pagedIds.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);
        var sortedItems = items.OrderBy(s => orderMap.GetValueOrDefault(s.Id, int.MaxValue)).ToList();
        return (sortedItems, totalCount);
    }

    private static CompoundSortRegistry<Studio> CreateStudioMultiSortRegistry()
        => new(new Dictionary<string, Action<CompoundSortQuery<Studio>, bool>>(StringComparer.OrdinalIgnoreCase)
        {
            ["name"] = (compound, desc) => compound.Append(studio => studio.Name, desc),
            ["rating"] = (compound, desc) => compound.AppendRating(desc),
            ["last_rated_at"] = (compound, desc) => compound.AppendLastRated(desc),
            ["favorited_at"] = (compound, desc) => compound.AppendLastFavorited(desc),
            ["video_count"] = (compound, desc) => compound.Append(studio => studio.VideoCount, desc),
            ["gallery_count"] = (compound, desc) => compound.Append(studio => studio.GalleryCount, desc),
            ["image_count"] = (compound, desc) => compound.Append(studio => studio.ImageCount, desc),
            ["latest_video_date"] = (compound, desc) => compound.Append(studio => studio.Videos.Max(video => video.Date), desc),
            ["total_file_size"] = (compound, desc) => compound.Append(studio => studio.Videos.Sum(video => (long?)video.MaxFileSize) ?? 0L, desc),
            ["parent_count"] = (compound, desc) => compound.Append(studio => studio.ParentId.HasValue ? 1 : 0, desc),
            ["child_count"] = (compound, desc) => compound.Append(studio => studio.ChildStudioCount, desc),
            ["tag_count"] = (compound, desc) => compound.Append(studio => studio.TagCount, desc),
            ["created_at"] = (compound, desc) => compound.Append(studio => studio.CreatedAt, desc),
            ["updated_at"] = (compound, desc) => compound.Append(studio => studio.UpdatedAt, desc),
        });

    private IQueryable<Studio> ApplyStudioMultiSort(IQueryable<Studio> query, IReadOnlyList<SortClause> clauses, CompoundSortRegistry<Studio> registry)
    {
        var userId = EngagementQueryHelpers.CurrentUserId(_db);
        var compound = CompoundSortQuery<Studio>.Create(
            _db, query, userId, AffinityHostType.Studio, RatingHostType.Studio,
            includeAffinity: clauses.Any(clause => clause.Key.Equals("favorited_at", StringComparison.OrdinalIgnoreCase)),
            includeRating: clauses.Any(EngagementQueryHelpers.RequiresRating));
        registry.Apply(compound, clauses);

        return compound.Finish(studio => studio.Id, clauses[0].Direction == Core.Enums.SortDirection.Desc);
    }
}

public class GalleryRepository : IGalleryRepository
{
    private readonly CoveContext _db;
    public GalleryRepository(CoveContext db) => _db = db;

    public async Task<Gallery?> GetByIdAsync(int id, CancellationToken ct = default) => await _db.Galleries.FindAsync([id], ct);

    public async Task<Gallery?> GetByIdWithRelationsAsync(int id, CancellationToken ct = default)
        => await _db.Galleries
            .Include(g => g.Studio).Include(g => g.Urls)
            .Include(g => g.GalleryTags).ThenInclude(gt => gt.Tag).ThenInclude(tag => tag!.TagGroup)
            .Include(g => g.GalleryPerformers).ThenInclude(gp => gp.Performer)
            .Include(g => g.Chapters)
            .Include(g => g.Files).ThenInclude(f => f.ParentFolder)
            .Include(g => g.Files).ThenInclude(f => f.Fingerprints)
            .Include(g => g.Folder)
            .Include(g => g.VideoGalleries)
            .AsSplitQuery()
            .FirstOrDefaultAsync(g => g.Id == id, ct);

    public async Task<IReadOnlyList<Gallery>> GetAllAsync(CancellationToken ct = default)
        => await _db.Galleries.AsNoTracking().ToListAsync(ct);

    public async Task<Gallery> AddAsync(Gallery entity, CancellationToken ct = default)
    {
        _db.Galleries.Add(entity);
        await _db.SaveChangesAsync(ct);
        return entity;
    }

    public async Task UpdateAsync(Gallery entity, CancellationToken ct = default)
    {
        if (_db.Entry(entity).State == EntityState.Detached)
            _db.Galleries.Update(entity);
        await _db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        var entity = await _db.Galleries.FindAsync([id], ct);
        if (entity != null) { _db.Galleries.Remove(entity); await _db.SaveChangesAsync(ct); }
    }

    public async Task<int> CountAsync(CancellationToken ct = default) => await _db.Galleries.CountAsync(ct);

    internal async Task<IQueryable<Gallery>> BuildFilteredQueryAsync(GalleryFilter? filter, FindFilter? findFilter, CancellationToken ct, FilterExpression<GalleryFilter>? expression = null)
    {
        using var relativeDates = RelativeDateEvaluation.Begin();
        var root = _db.Galleries.AsQueryable();
        var galleryBase = await ApplyGalleryFiltersAsync(root, filter, ct);
        var query = ApplyGallerySearch(galleryBase, findFilter?.Q);
        query = await ApplyRelatedFiltersAsync(query, filter, ct);

        return await FilterExpressionQuery.ApplyAsync(root, query, expression,
            async (source, leaf) => await ApplyRelatedFiltersAsync(await ApplyGalleryFiltersAsync(source, leaf, ct), leaf, ct),
            (source, _, leaves) => RelatedFilterQuery.ApplyDistinctGalleryPerformersAsync(
                _db, source, leaves.Select(leaf => leaf.PerformerFilterCriterion!).ToArray(), ct));
    }

    private async Task<IQueryable<Gallery>> ApplyRelatedFiltersAsync(IQueryable<Gallery> query, GalleryFilter? filter, CancellationToken ct)
    {
        query = await RelatedFilterQuery.ApplyToGalleriesAsync(_db, query, filter?.PerformerFilterCriterion, ct);
        query = await RelatedFilterQuery.ApplyImagesToGalleriesAsync(_db, query, filter?.ImageFilterCriterion, ct);
        return await RelatedFilterQuery.ApplyVideosToGalleriesAsync(_db, query, filter?.VideoFilterCriterion, ct);
    }

    private IQueryable<Gallery> ApplyGallerySearch(IQueryable<Gallery> galleryBase, string? search)
    {
        var galleryText = FullTextSearchHelpers.Apply(_db, galleryBase, search);
        var query = FullTextSearchHelpers.ApplyRelationalMatches(galleryText, galleryBase, search,
            tagSelectors: [g => g.GalleryTags.Where(gt => gt.Tag != null).Select(gt => gt.Tag!)],
            performerSelectors: [g => g.GalleryPerformers.Where(gp => gp.Performer != null).Select(gp => gp.Performer!)]);
        // Path search: match the gallery's own folder path as well as its (zip) file paths, since
        // folder-based galleries have no GalleryFile rows. Paths are stored forward-slash normalized.
        return FullTextSearchHelpers.ApplyNameMatches(query, galleryBase, search?.Replace('\\', '/'),
            g => g.Files.Select(f => f.Path), g => g.Folder!.Path);
    }

    /// <summary>Applies every condition of <paramref name="filter"/> except related filters.</summary>
    private async Task<IQueryable<Gallery>> ApplyGalleryFiltersAsync(IQueryable<Gallery> query, GalleryFilter? filter, CancellationToken ct)
    {
        if (!string.IsNullOrWhiteSpace(filter?.SearchText))
        {
            // Search unions several branches. Keep earlier AND conditions outside those branches.
            var matches = ApplyGallerySearch(_db.Galleries.AsQueryable(), filter.SearchText);
            query = query.Where(gallery => matches.Any(match => match.Id == gallery.Id));
        }

        ExpandedHierarchyCriterion? expandedTags = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(filter?.TagsCriterion))
        {
            expandedTags = await HierarchicalCriterionExpander.ExpandTagsAsync(_db, filter!.TagsCriterion!, ct);
            filter.TagsCriterion = expandedTags.Criterion;
        }
        ExpandedHierarchyCriterion? expandedStudios = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(filter?.StudiosCriterion))
        {
            expandedStudios = await HierarchicalCriterionExpander.ExpandStudiosAsync(_db, filter!.StudiosCriterion!, ct);
            filter.StudiosCriterion = expandedStudios.Criterion;
        }
        ExpandedHierarchyCriterion? expandedPerformerTags = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(filter?.PerformerTagsCriterion))
        {
            expandedPerformerTags = await HierarchicalCriterionExpander.ExpandTagsAsync(_db, filter!.PerformerTagsCriterion!, ct);
            filter.PerformerTagsCriterion = expandedPerformerTags.Criterion;
        }

        var currentUserId = EngagementQueryHelpers.CurrentUserId(_db) ?? -1;
        if (filter != null)
        {
            if (filter.Ids?.Count > 0) query = query.Where(g => filter.Ids.Contains(g.Id));
            if (!string.IsNullOrEmpty(filter.Title)) query = query.Where(g => g.Title != null && EF.Functions.ILike(g.Title, $"%{filter.Title}%"));
            if (filter.Organized.HasValue) query = query.Where(g => g.Organized == filter.Organized.Value);
            if (filter.StudioId.HasValue) query = query.Where(g => g.StudioId == filter.StudioId.Value);
            if (filter.ImageId.HasValue) query = query.Where(g => g.ImageGalleries.Any(ig => ig.ImageId == filter.ImageId.Value));
            if (filter.TagIds?.Count > 0) query = query.Where(g => g.TagIds.Any(id => filter.TagIds.Contains(id)));
            if (filter.PerformerIds?.Count > 0) query = query.Where(g => g.PerformerIds.Any(id => filter.PerformerIds.Contains(id)));

            // Advanced criteria
            query = EngagementQueryHelpers.ApplyRatingCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), RatingHostType.Gallery, filter.RatingCriterion);
            query = EngagementQueryHelpers.ApplyLastRatedCriterion(_db, query, RatingHostType.Gallery, filter.LastRatedAtCriterion);
            query = EngagementQueryHelpers.ApplyFavoriteCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Gallery, filter.FavoriteCriterion);
            query = EngagementQueryHelpers.ApplySaveForLaterCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Gallery, filter.SaveForLaterCriterion);
            query = FilterHelpers.ApplyInt(query, filter.ImageCountCriterion, g => g.ImageCount);
            query = FilterHelpers.ApplyInt(query, filter.LikeCounterCriterion, gallery =>
                (gallery.ImageGalleries.Select(link => _db.UserEntityAffinities
                    .Where(affinity => affinity.UserId == currentUserId
                        && affinity.HostType == AffinityHostType.Image
                        && affinity.HostId == link.ImageId)
                    .Sum(affinity => (int?)affinity.LikeCount) ?? 0).Sum())
                + (gallery.VideoGalleries.Select(link => _db.UserEntityAffinities
                    .Where(affinity => affinity.UserId == currentUserId
                        && affinity.HostType == AffinityHostType.Video
                        && affinity.HostId == link.VideoId)
                    .Sum(affinity => (int?)affinity.LikeCount) ?? 0).Sum()));
            query = EngagementQueryHelpers.ApplyLikedAtCriterion(_db, query, filter.LikedAtCriterion, likes =>
                (from like in likes
                 where like.HostType == InteractionHostType.Image
                 join link in _db.Set<ImageGallery>() on like.HostId equals link.ImageId
                 select link.GalleryId)
                .Concat(from like in likes
                        where like.HostType == InteractionHostType.Video
                        join link in _db.Set<VideoGallery>() on like.HostId equals link.VideoId
                        select link.GalleryId));
            query = FilterHelpers.ApplyNullableTimestamp(query, filter.LastLikedAtCriterion, gallery =>
                gallery.ImageGalleries.Select(link => _db.Interactions
                    .Where(interaction => interaction.UserId == currentUserId
                        && interaction.HostType == InteractionHostType.Image
                        && interaction.HostId == link.ImageId
                        && interaction.Kind == InteractionKind.LikeCount)
                    .Max(interaction => (DateTime?)interaction.At))
                    .Concat(gallery.VideoGalleries.Select(link => _db.Interactions
                        .Where(interaction => interaction.UserId == currentUserId
                            && interaction.HostType == InteractionHostType.Video
                            && interaction.HostId == link.VideoId
                            && interaction.Kind == InteractionKind.LikeCount)
                        .Max(interaction => (DateTime?)interaction.At)))
                    .Max());

            if (filter.OrganizedCriterion != null)
                query = query.Where(g => g.Organized == filter.OrganizedCriterion.Value);

            if (filter.PerformerFavoriteCriterion != null)
                query = filter.PerformerFavoriteCriterion.Value
                    ? query.Where(g => g.GalleryPerformers.Any(gp => EngagementQueryHelpers.FavoriteHostIds(_db, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Performer).Contains(gp.PerformerId)))
                    : query.Where(g => !g.GalleryPerformers.Any(gp => EngagementQueryHelpers.FavoriteHostIds(_db, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Performer).Contains(gp.PerformerId)));

            // Multi-ID criteria
            query = FilterHelpers.ApplyMultiId(query, filter.TagsCriterion, g => g.TagIds, expandedTags?.ValueGroups, expandedTags?.RequiredIdGroups);
            query = FilterHelpers.ApplyMultiId(query, filter.PerformersCriterion, g => g.PerformerIds);

            query = FilterHelpers.ApplyStudioCriterion(query, filter.StudiosCriterion, g => g.StudioId, expandedStudios?.ValueGroups, expandedStudios?.RequiredIdGroups);

            query = ApplyGalleryPathCriterion(query, filter.PathCriterion);
            query = ApplyGalleryFingerprintCriterion(query, filter.FingerprintCriterion);
            query = ApplyGalleryFingerprintCriterion(query, filter.ChecksumCriterion, "md5");
            query = ApplyGalleryPerformerAgeCriterion(query, filter.PerformerAgeCriterion);
            query = ApplyTypicalResolutionCriterion(query, filter.TypicalResolutionCriterion);

            // URL criterion
            query = FilterHelpers.ApplyStringCollection(query, filter.UrlCriterion, g => g.Urls.Select(u => u.Url));

            // Date criterion
            query = FilterHelpers.ApplyDate(query, filter.DateCriterion, g => g.Date);

            // Timestamp criteria
            query = FilterHelpers.ApplyTimestamp(query, filter.CreatedAtCriterion, g => g.CreatedAt);
            query = FilterHelpers.ApplyTimestamp(query, filter.UpdatedAtCriterion, g => g.UpdatedAt);

            // String criteria
            query = FilterHelpers.ApplyString(query, filter.TitleCriterion, g => g.Title);
            query = FilterHelpers.ApplyString(query, filter.CodeCriterion, g => g.Code);
            query = FilterHelpers.ApplyString(query, filter.DetailsCriterion, g => g.Details);
            query = FilterHelpers.ApplyString(query, filter.PhotographerCriterion, g => g.Photographer);

            // Count criteria
            query = FilterHelpers.ApplyInt(query, filter.FileCountCriterion, g => g.Files.Count);
            query = FilterHelpers.ApplyInt(query, filter.TagCountCriterion, g => g.TagCount);
            query = FilterHelpers.ApplyInt(query, filter.PerformerCountCriterion, g => g.PerformerCount);

            // Videos criterion
            query = FilterHelpers.ApplyMultiId(query, filter.VideosCriterion, g => g.VideoGalleries.Select(sg => sg.VideoId));

            // Performer tags criterion
            if (filter.PerformerTagsCriterion != null)
            {
                var ptCriterion = filter.PerformerTagsCriterion;
                var ptIds = ptCriterion.Value.Where(id => id > 0).Distinct().ToArray();
                var ptExcludes = ptCriterion.Excludes?.Where(id => id > 0).Distinct().ToArray() ?? [];

                if (ptCriterion.Modifier == CriterionModifier.IsNull)
                    query = query.Where(g => !g.GalleryPerformers.Any(gp => gp.Performer!.PerformerTags.Any()));
                else if (ptCriterion.Modifier == CriterionModifier.NotNull)
                    query = query.Where(g => g.GalleryPerformers.Any(gp => gp.Performer!.PerformerTags.Any()));
                else
                {
                    if (ptIds.Length > 0)
                    {
                        query = ptCriterion.Modifier switch
                        {
                            CriterionModifier.Excludes => query.Where(g => !g.GalleryPerformers.Any(gp => gp.Performer!.PerformerTags.Any(pt => ptIds.Contains(pt.TagId)))),
                            CriterionModifier.IncludesAll => ApplyGalleryPerformerTagsIncludesAll(query, expandedPerformerTags?.ValueGroups ?? ptIds.Select(id => new[] { id }).ToArray()),
                            _ => query.Where(g => g.GalleryPerformers.Any(gp => gp.Performer!.PerformerTags.Any(pt => ptIds.Contains(pt.TagId)))),
                        };
                    }

                    // Excludes arrive as a separate list alongside an Includes modifier (see the filter UI's
                    // MultiIdEditor); apply them independently so an exclude-only filter still works.
                    if (ptExcludes.Length > 0)
                        query = query.Where(g => !g.GalleryPerformers.Any(gp => gp.Performer!.PerformerTags.Any(pt => ptExcludes.Contains(pt.TagId))));
                }
            }

            query = query.ApplyCustomFieldCriteria(_db, CustomFieldEntityTypes.Gallery, filter.CustomFieldCriterion, filter.CustomFieldCriteria);
        }
        return query;
    }

    public Task<GalleryAggregate> AggregateAsync(GalleryFilter? filter, FindFilter? findFilter, CancellationToken ct = default)
        => AggregateAsync(filter, findFilter, ct, null);

    public async Task<GalleryAggregate> AggregateAsync(GalleryFilter? filter, FindFilter? findFilter, CancellationToken ct, FilterExpression<GalleryFilter>? expression)
    {
        using var relativeDates = RelativeDateEvaluation.Begin();
        var query = await BuildFilteredQueryAsync(filter, findFilter, ct, expression);
        return await query
            .GroupBy(_ => 1)
            .Select(group => new GalleryAggregate(
                group.Count(),
                group.SelectMany(gallery => gallery.Files).Sum(file => file.Size)))
            .SingleOrDefaultAsync(ct)
            ?? new GalleryAggregate(0, 0);
    }

    // Each selected tag group (the tag plus its sub-tags when expanded) must match some performer on the gallery.
    private static IQueryable<Gallery> ApplyGalleryPerformerTagsIncludesAll(IQueryable<Gallery> query, IReadOnlyList<int[]> groups)
    {
        foreach (var group in groups.Select(group => group.Where(id => id > 0).ToArray()).Where(group => group.Length > 0))
            query = query.Where(g => g.GalleryPerformers.Any(gp => gp.Performer!.PerformerTags.Any(pt => group.Contains(pt.TagId))));
        return query;
    }

    public Task<(IReadOnlyList<Gallery> Items, int TotalCount)> FindAsync(GalleryFilter? filter, FindFilter? findFilter, CancellationToken ct = default)
        => FindAsync(filter, findFilter, ct, null);

    public async Task<(IReadOnlyList<Gallery> Items, int TotalCount)> FindAsync(GalleryFilter? filter, FindFilter? findFilter, CancellationToken ct, FilterExpression<GalleryFilter>? expression)
    {
        using var relativeDates = RelativeDateEvaluation.Begin();
        var query = await BuildFilteredQueryAsync(filter, findFilter, ct, expression);
        var currentUserId = EngagementQueryHelpers.CurrentUserId(_db) ?? -1;
        var totalCount = await query.CountAsync(ct);
        var multiSortRegistry = CreateGalleryMultiSortRegistry(currentUserId);
        var sortClauses = multiSortRegistry.Normalize(findFilter?.Sorts);
        var primarySort = sortClauses.FirstOrDefault();
        var hasExplicitSort = sortClauses.Count > 0 || !string.IsNullOrWhiteSpace(findFilter?.Sort);
        var sort = primarySort?.Key ?? findFilter?.Sort ?? "updated_at";
        var desc = primarySort?.Direction == Core.Enums.SortDirection.Desc
            || (primarySort is null && findFilter?.Direction == Core.Enums.SortDirection.Desc);
        query = sortClauses.Count > 1
            ? ApplyGalleryMultiSort(query, sortClauses, multiSortRegistry)
            : FilterHelpers.TryParseCustomFieldSort(sort, out _, out _)
            ? query.ApplyCustomFieldSort(_db, CustomFieldEntityTypes.Gallery, sort, desc)
            : sort switch
            {
            "updated_at" => desc ? query.OrderByDescending(g => g.UpdatedAt).ThenByDescending(g => g.Id) : query.OrderBy(g => g.UpdatedAt).ThenBy(g => g.Id),
            "date" => ApplyGalleryDateSort(query, desc),
            "studio" => ApplyGalleryStudioSort(query, desc),
            "file_mod_time" => ApplyGalleryFileModTimeSort(query, desc),
            "file_count" => desc ? query.OrderByDescending(g => g.Files.Count).ThenByDescending(g => g.Id) : query.OrderBy(g => g.Files.Count).ThenBy(g => g.Id),
            "path" => ApplyGalleryPathSort(query, desc),
            "title" => desc ? query.OrderByDescending(g => NaturalSort.Key(g.Title)).ThenByDescending(g => g.Id) : query.OrderBy(g => NaturalSort.Key(g.Title)).ThenBy(g => g.Id),
            "code" => desc ? query.OrderByDescending(g => NaturalSort.Key(g.Code)).ThenByDescending(g => g.Id) : query.OrderBy(g => NaturalSort.Key(g.Code)).ThenBy(g => g.Id),
            "photographer" => desc ? query.OrderByDescending(g => NaturalSort.Key(g.Photographer)).ThenByDescending(g => g.Id) : query.OrderBy(g => NaturalSort.Key(g.Photographer)).ThenBy(g => g.Id),
            "organized" => desc ? query.OrderByDescending(g => g.Organized).ThenByDescending(g => g.Id) : query.OrderBy(g => g.Organized).ThenBy(g => g.Id),
            "image_count" => desc ? query.OrderByDescending(g => g.ImageCount).ThenByDescending(g => g.Id) : query.OrderBy(g => g.ImageCount).ThenBy(g => g.Id),
            "video_count" => desc ? query.OrderByDescending(g => g.VideoCount).ThenByDescending(g => g.Id) : query.OrderBy(g => g.VideoCount).ThenBy(g => g.Id),
            "rating" => ApplyGalleryRatingSort(query, desc),
            "last_rated_at" => EngagementQueryHelpers.ApplyLastRatedSort(_db, query, RatingHostType.Gallery, desc),
            "favorited_at" => EngagementQueryHelpers.ApplyLastFavoritedSort(_db, query, AffinityHostType.Gallery, desc),
            "like_counter" => desc
                ? query.OrderByDescending(gallery =>
                    gallery.ImageGalleries.Select(link => _db.UserEntityAffinities.Where(affinity => affinity.UserId == currentUserId && affinity.HostType == AffinityHostType.Image && affinity.HostId == link.ImageId).Sum(affinity => (int?)affinity.LikeCount) ?? 0).Sum()
                    + gallery.VideoGalleries.Select(link => _db.UserEntityAffinities.Where(affinity => affinity.UserId == currentUserId && affinity.HostType == AffinityHostType.Video && affinity.HostId == link.VideoId).Sum(affinity => (int?)affinity.LikeCount) ?? 0).Sum()).ThenByDescending(gallery => gallery.Id)
                : query.OrderBy(gallery =>
                    gallery.ImageGalleries.Select(link => _db.UserEntityAffinities.Where(affinity => affinity.UserId == currentUserId && affinity.HostType == AffinityHostType.Image && affinity.HostId == link.ImageId).Sum(affinity => (int?)affinity.LikeCount) ?? 0).Sum()
                    + gallery.VideoGalleries.Select(link => _db.UserEntityAffinities.Where(affinity => affinity.UserId == currentUserId && affinity.HostType == AffinityHostType.Video && affinity.HostId == link.VideoId).Sum(affinity => (int?)affinity.LikeCount) ?? 0).Sum()).ThenBy(gallery => gallery.Id),
            "last_like_at" => desc
                ? query.OrderByDescending(gallery => gallery.ImageGalleries.Select(link => _db.Interactions.Where(interaction => interaction.UserId == currentUserId && interaction.HostType == InteractionHostType.Image && interaction.HostId == link.ImageId && interaction.Kind == InteractionKind.LikeCount).Max(interaction => (DateTime?)interaction.At)).Concat(gallery.VideoGalleries.Select(link => _db.Interactions.Where(interaction => interaction.UserId == currentUserId && interaction.HostType == InteractionHostType.Video && interaction.HostId == link.VideoId && interaction.Kind == InteractionKind.LikeCount).Max(interaction => (DateTime?)interaction.At))).Max() ?? DateTime.MinValue).ThenByDescending(gallery => gallery.Id)
                : query.OrderBy(gallery => gallery.ImageGalleries.Select(link => _db.Interactions.Where(interaction => interaction.UserId == currentUserId && interaction.HostType == InteractionHostType.Image && interaction.HostId == link.ImageId && interaction.Kind == InteractionKind.LikeCount).Max(interaction => (DateTime?)interaction.At)).Concat(gallery.VideoGalleries.Select(link => _db.Interactions.Where(interaction => interaction.UserId == currentUserId && interaction.HostType == InteractionHostType.Video && interaction.HostId == link.VideoId && interaction.Kind == InteractionKind.LikeCount).Max(interaction => (DateTime?)interaction.At))).Max() ?? DateTime.MaxValue).ThenBy(gallery => gallery.Id),
            "performer_count" => desc ? query.OrderByDescending(g => g.PerformerCount).ThenByDescending(g => g.Id) : query.OrderBy(g => g.PerformerCount).ThenBy(g => g.Id),
            "tag_count" => desc ? query.OrderByDescending(g => g.TagCount).ThenByDescending(g => g.Id) : query.OrderBy(g => g.TagCount).ThenBy(g => g.Id),
            "typical_resolution" => ApplyGalleryTypicalResolutionSort(query, desc),
            "zip_file_count" => desc
                ? query.OrderByDescending(g => g.Files.Count(file => file.Basename.EndsWith(".zip"))).ThenByDescending(g => g.Id)
                : query.OrderBy(g => g.Files.Count(file => file.Basename.EndsWith(".zip"))).ThenBy(g => g.Id),
            "created_at" => desc ? query.OrderByDescending(g => g.CreatedAt).ThenByDescending(g => g.Id) : query.OrderBy(g => g.CreatedAt).ThenBy(g => g.Id),
            "random" => SeededRandomOrdering.OrderBy(query, findFilter?.Seed, g => g.Id, desc),
            _ => desc ? query.OrderByDescending(g => g.UpdatedAt).ThenByDescending(g => g.Id) : query.OrderBy(g => g.UpdatedAt).ThenBy(g => g.Id),
            };
        if (!hasExplicitSort || FullTextSearchHelpers.IsRelevanceSort(sort))
            query = FullTextSearchHelpers.OrderByExactThenRelevance(_db, query, findFilter?.Q, gallery => gallery.Title);
        var page = findFilter?.Page ?? 1;
        var perPage = findFilter?.PerPage ?? 25;

        if (perPage <= 0)
        {
            return (Array.Empty<Gallery>(), totalCount);
        }

        var pagedIds = await query
            .Skip((page - 1) * perPage)
            .Take(perPage)
            .Select(g => g.Id)
            .ToListAsync(ct);

        if (pagedIds.Count == 0)
        {
            return (Array.Empty<Gallery>(), totalCount);
        }

        var items = await _db.Galleries
            .Include(g => g.Studio)
            .Include(g => g.GalleryTags).ThenInclude(gt => gt.Tag).ThenInclude(tag => tag!.TagGroup)
            .Include(g => g.GalleryPerformers).ThenInclude(gp => gp.Performer)
            .AsSplitQuery()
            .Where(g => pagedIds.Contains(g.Id))
            .AsNoTracking()
            .ToListAsync(ct);

        var orderMap = pagedIds.Select((id, index) => (id, index)).ToDictionary(x => x.id, x => x.index);
        var sortedItems = items.OrderBy(g => orderMap.GetValueOrDefault(g.Id, int.MaxValue)).ToList();
        return (sortedItems, totalCount);
    }

    private static IQueryable<Gallery> ApplyGalleryFileModTimeSort(IQueryable<Gallery> query, bool desc)
    {
        var sortQuery = query.Select(gallery => new
        {
            Gallery = gallery,
            FileModTime = gallery.Files.Select(file => (DateTime?)file.ModTime).Max()
                ?? (gallery.Folder != null ? (DateTime?)gallery.Folder.ModTime : null),
        });

        return desc
            ? sortQuery.OrderBy(item => item.FileModTime == null ? 1 : 0).ThenByDescending(item => item.FileModTime).ThenByDescending(item => item.Gallery.Id).Select(item => item.Gallery)
            : sortQuery.OrderBy(item => item.FileModTime == null ? 1 : 0).ThenBy(item => item.FileModTime).ThenBy(item => item.Gallery.Id).Select(item => item.Gallery);
    }

    // Undated galleries count as the oldest. The key is the one IX_galleries_Date_undated_first covers, so
    // the first page reads the index instead of sorting every gallery.
    internal static IQueryable<Gallery> ApplyGalleryDateSort(IQueryable<Gallery> query, bool desc)
    {
        var ordered = query.OrderByDate(gallery => gallery.Date, desc);
        return desc ? ordered.ThenByDescending(gallery => gallery.Id) : ordered.ThenBy(gallery => gallery.Id);
    }

    internal CompoundSortRegistry<Gallery> CreateGalleryMultiSortRegistry(int currentUserId)
        => new(new Dictionary<string, Action<CompoundSortQuery<Gallery>, bool>>(StringComparer.OrdinalIgnoreCase)
        {
            ["updated_at"] = (compound, desc) => compound.Append(gallery => gallery.UpdatedAt, desc),
            ["rating"] = (compound, desc) => compound.AppendRating(desc),
            ["last_rated_at"] = (compound, desc) => compound.AppendLastRated(desc),
            ["favorited_at"] = (compound, desc) => compound.AppendLastFavorited(desc),
            ["created_at"] = (compound, desc) => compound.Append(gallery => gallery.CreatedAt, desc),
            ["date"] = (compound, desc) => compound.Append(UndatedOldestOrdering.Key<Gallery>(gallery => gallery.Date), desc),
            ["studio"] = (compound, desc) =>
            {
                compound.Append(gallery => gallery.Studio == null ? 1 : 0, false);
                compound.Append(gallery => gallery.Studio != null ? gallery.Studio.Name : null, desc);
            },
            ["file_mod_time"] = (compound, desc) => compound.Append(gallery => gallery.Files.Select(file => (DateTime?)file.ModTime).Max() ?? (gallery.Folder != null ? (DateTime?)gallery.Folder.ModTime : null), desc),
            ["file_count"] = (compound, desc) => compound.Append(gallery => gallery.Files.Count, desc),
            ["path"] = (compound, desc) => compound.Append(gallery => gallery.Folder != null ? gallery.Folder.Path : gallery.Files.Select(file => file.Path).OrderBy(path => NaturalSort.Key(path)).FirstOrDefault(), desc),
            ["title"] = (compound, desc) => compound.Append(gallery => gallery.Title, desc),
            ["code"] = (compound, desc) => compound.Append(gallery => gallery.Code, desc),
            ["photographer"] = (compound, desc) => compound.Append(gallery => gallery.Photographer, desc),
            ["organized"] = (compound, desc) => compound.Append(gallery => gallery.Organized, desc),
            ["image_count"] = (compound, desc) => compound.Append(gallery => gallery.ImageCount, desc),
            ["video_count"] = (compound, desc) => compound.Append(gallery => gallery.VideoCount, desc),
            ["performer_count"] = (compound, desc) => compound.Append(gallery => gallery.PerformerCount, desc),
            ["tag_count"] = (compound, desc) => compound.Append(gallery => gallery.TagCount, desc),
            ["like_counter"] = (compound, desc) => compound.Append(gallery =>
                gallery.ImageGalleries.Select(link => _db.UserEntityAffinities
                    .Where(affinity => affinity.UserId == currentUserId && affinity.HostType == AffinityHostType.Image && affinity.HostId == link.ImageId)
                    .Sum(affinity => (int?)affinity.LikeCount) ?? 0).Sum()
                + gallery.VideoGalleries.Select(link => _db.UserEntityAffinities
                    .Where(affinity => affinity.UserId == currentUserId && affinity.HostType == AffinityHostType.Video && affinity.HostId == link.VideoId)
                    .Sum(affinity => (int?)affinity.LikeCount) ?? 0).Sum(), desc),
            ["last_like_at"] = (compound, desc) => compound.Append(gallery =>
                gallery.ImageGalleries.Select(link => _db.Interactions
                    .Where(interaction => interaction.UserId == currentUserId
                        && interaction.HostType == InteractionHostType.Image
                        && interaction.HostId == link.ImageId
                        && interaction.Kind == InteractionKind.LikeCount)
                    .Max(interaction => (DateTime?)interaction.At))
                    .Concat(gallery.VideoGalleries.Select(link => _db.Interactions
                        .Where(interaction => interaction.UserId == currentUserId
                            && interaction.HostType == InteractionHostType.Video
                            && interaction.HostId == link.VideoId
                            && interaction.Kind == InteractionKind.LikeCount)
                        .Max(interaction => (DateTime?)interaction.At)))
                    .Max() ?? (desc ? DateTime.MinValue : DateTime.MaxValue), desc),
        });

    private IQueryable<Gallery> ApplyGalleryMultiSort(
        IQueryable<Gallery> query,
        IReadOnlyList<SortClause> clauses,
        CompoundSortRegistry<Gallery> registry)
    {
        var userId = EngagementQueryHelpers.CurrentUserId(_db);
        var compound = CompoundSortQuery<Gallery>.Create(
            _db, query, userId, AffinityHostType.Gallery, RatingHostType.Gallery,
            includeAffinity: clauses.Any(clause => clause.Key.Equals("favorited_at", StringComparison.OrdinalIgnoreCase)),
            includeRating: clauses.Any(EngagementQueryHelpers.RequiresRating));
        registry.Apply(compound, clauses);

        return compound.Finish(gallery => gallery.Id, clauses[0].Direction == Core.Enums.SortDirection.Desc);
    }

    private static IQueryable<Gallery> ApplyGalleryStudioSort(IQueryable<Gallery> query, bool desc)
    {
        var sortQuery = query.Select(gallery => new
        {
            Gallery = gallery,
            StudioName = gallery.Studio != null ? gallery.Studio.Name : null,
        });

        return desc
            ? sortQuery.OrderBy(item => item.StudioName == null ? 1 : 0).ThenByDescending(item => NaturalSort.Key(item.StudioName)).ThenByDescending(item => item.Gallery.Id).Select(item => item.Gallery)
            : sortQuery.OrderBy(item => item.StudioName == null ? 1 : 0).ThenBy(item => NaturalSort.Key(item.StudioName)).ThenBy(item => item.Gallery.Id).Select(item => item.Gallery);
    }

    private static IQueryable<Gallery> ApplyGalleryPathSort(IQueryable<Gallery> query, bool desc)
    {
        // Both folders.Path and files.Path are stored in forward-slash form (normalized
        // by CoveContext.SaveChanges). files.Path is btree-indexed.
        if (desc)
        {
            var descendingQuery = query.Select(gallery => new
            {
                Gallery = gallery,
                Path = gallery.Folder != null
                    ? gallery.Folder.Path
                    : gallery.Files.Select(file => file.Path).OrderByDescending(path => NaturalSort.Key(path)).FirstOrDefault(),
            });

            return descendingQuery
                .OrderBy(item => item.Path == null ? 1 : 0)
                .ThenByDescending(item => NaturalSort.Key(item.Path))
                .ThenByDescending(item => item.Gallery.Id)
                .Select(item => item.Gallery);
        }

        var ascendingQuery = query.Select(gallery => new
        {
            Gallery = gallery,
            Path = gallery.Folder != null
                ? gallery.Folder.Path
                : gallery.Files.Select(file => file.Path).OrderBy(path => NaturalSort.Key(path)).FirstOrDefault(),
        });

        return ascendingQuery
            .OrderBy(item => item.Path == null ? 1 : 0)
            .ThenBy(item => NaturalSort.Key(item.Path))
            .ThenBy(item => item.Gallery.Id)
            .Select(item => item.Gallery);
    }

    private IQueryable<Gallery> ApplyGalleryRatingSort(IQueryable<Gallery> query, bool desc)
        => EngagementQueryHelpers.ApplyRatingSort(_db, query, EngagementQueryHelpers.CurrentUserId(_db), RatingHostType.Gallery, desc);

    private static IQueryable<Gallery> ApplyGalleryTypicalResolutionSort(IQueryable<Gallery> query, bool desc)
    {
        var sortQuery = query.Select(gallery => new
        {
            Gallery = gallery,
            TypicalResolution = gallery.ImageGalleries
                .SelectMany(imageGallery => imageGallery.Image!.Files.Select(file =>
                    Math.Max(file.Width, file.Height) >= 9840 ? 9999 :
                    Math.Max(file.Width, file.Height) >= 7424 ? 4320 :
                    Math.Max(file.Width, file.Height) >= 6656 ? 4032 :
                    Math.Max(file.Width, file.Height) >= 5632 ? 3384 :
                    Math.Max(file.Width, file.Height) >= 4480 ? 2880 :
                    Math.Max(file.Width, file.Height) >= 3200 ? 2160 :
                    Math.Max(file.Width, file.Height) >= 2240 ? 1440 :
                    Math.Max(file.Width, file.Height) >= 1600 ? 1080 :
                    Math.Max(file.Width, file.Height) >= 1120 ? 720 :
                    Math.Max(file.Width, file.Height) >= 907 ? 540 :
                    Math.Max(file.Width, file.Height) >= 747 ? 480 :
                    Math.Max(file.Width, file.Height) >= 533 ? 360 :
                    Math.Max(file.Width, file.Height) >= 341 ? 240 :
                    Math.Max(file.Width, file.Height) >= 144 ? 144 : 0))
                .Where(bucket => bucket > 0)
                .GroupBy(bucket => bucket)
                .OrderByDescending(group => group.Count())
                .ThenByDescending(group => group.Key)
                .Select(group => (int?)group.Key)
                .FirstOrDefault(),
        });

        return desc
            ? sortQuery.OrderBy(item => item.TypicalResolution == null ? 1 : 0).ThenByDescending(item => item.TypicalResolution).ThenByDescending(item => item.Gallery.Id).Select(item => item.Gallery)
            : sortQuery.OrderBy(item => item.TypicalResolution == null ? 1 : 0).ThenBy(item => item.TypicalResolution).ThenBy(item => item.Gallery.Id).Select(item => item.Gallery);
    }

    private static IQueryable<Gallery> ApplyGalleryPathCriterion(IQueryable<Gallery> query, StringCriterion? criterion)
    {
        if (criterion == null) return query;

        var value = criterion.Value.Replace("\\", "/");
        var normalizedValue = value.ToLowerInvariant();
        var folder = NormalizeFolderPath(value);
        var folderPrefix = folder.EndsWith('/') ? folder : folder + "/";

        return criterion.Modifier switch
        {
            CriterionModifier.Equals => query.Where(gallery =>
                (gallery.Folder != null && gallery.Folder.Path == value)
                || gallery.Files.Any(file => file.Path == value)),
            CriterionModifier.NotEquals => query.Where(gallery =>
                (gallery.Folder == null || gallery.Folder.Path != value)
                && !gallery.Files.Any(file => file.Path == value)),
            CriterionModifier.Includes => query.Where(gallery =>
                (gallery.Folder != null && gallery.Folder.Path.ToLower().Contains(normalizedValue))
                || gallery.Files.Any(file => file.Path.ToLower().Contains(normalizedValue))),
            CriterionModifier.Excludes => query.Where(gallery =>
                (gallery.Folder == null || !gallery.Folder.Path.ToLower().Contains(normalizedValue))
                && !gallery.Files.Any(file => file.Path.ToLower().Contains(normalizedValue))),
            CriterionModifier.MatchesRegex => query.Where(gallery =>
                (gallery.Folder != null && Regex.IsMatch(gallery.Folder.Path, value, RegexOptions.IgnoreCase))
                || gallery.Files.Any(file => Regex.IsMatch(file.Path, value, RegexOptions.IgnoreCase))),
            CriterionModifier.NotMatchesRegex => query.Where(gallery =>
                (gallery.Folder == null || !Regex.IsMatch(gallery.Folder.Path, value, RegexOptions.IgnoreCase))
                && !gallery.Files.Any(file => Regex.IsMatch(file.Path, value, RegexOptions.IgnoreCase))),
            CriterionModifier.UnderPath when FilesystemPaths.PathComparison == StringComparison.OrdinalIgnoreCase => query.Where(gallery =>
                (gallery.Folder != null && (gallery.Folder.Path.ToLower() == folder.ToLower() || gallery.Folder.Path.ToLower().StartsWith(folderPrefix.ToLower())))
                || gallery.Files.Any(file => file.Path.ToLower() == folder.ToLower() || file.Path.ToLower().StartsWith(folderPrefix.ToLower()))),
            CriterionModifier.NotUnderPath when FilesystemPaths.PathComparison == StringComparison.OrdinalIgnoreCase => query.Where(gallery =>
                (gallery.Folder == null || (gallery.Folder.Path.ToLower() != folder.ToLower() && !gallery.Folder.Path.ToLower().StartsWith(folderPrefix.ToLower())))
                && !gallery.Files.Any(file => file.Path.ToLower() == folder.ToLower() || file.Path.ToLower().StartsWith(folderPrefix.ToLower()))),
            CriterionModifier.UnderPath => query.Where(gallery =>
                (gallery.Folder != null && (gallery.Folder.Path == folder || gallery.Folder.Path.StartsWith(folderPrefix)))
                || gallery.Files.Any(file => file.Path == folder || file.Path.StartsWith(folderPrefix))),
            CriterionModifier.NotUnderPath => query.Where(gallery =>
                (gallery.Folder == null || (gallery.Folder.Path != folder && !gallery.Folder.Path.StartsWith(folderPrefix)))
                && !gallery.Files.Any(file => file.Path == folder || file.Path.StartsWith(folderPrefix))),
            CriterionModifier.IsNull => query.Where(gallery =>
                (gallery.Folder == null || gallery.Folder.Path == "")
                && !gallery.Files.Any(file => file.Path != "")),
            CriterionModifier.NotNull => query.Where(gallery =>
                (gallery.Folder != null && gallery.Folder.Path != "")
                || gallery.Files.Any(file => file.Path != "")),
            _ => query,
        };
    }

    private static IQueryable<Gallery> ApplyGalleryFingerprintCriterion(IQueryable<Gallery> query, StringCriterion? criterion, string fingerprintType)
    {
        if (criterion == null) return query;

        var value = criterion.Value;
        var pattern = $"%{value}%";

        return criterion.Modifier switch
        {
            CriterionModifier.Equals => query.Where(gallery => gallery.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && fingerprint.Value == value))),
            CriterionModifier.NotEquals => query.Where(gallery => !gallery.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && fingerprint.Value == value))),
            CriterionModifier.Includes => query.Where(gallery => gallery.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && EF.Functions.ILike(fingerprint.Value, pattern)))),
            CriterionModifier.Excludes => query.Where(gallery => !gallery.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && EF.Functions.ILike(fingerprint.Value, pattern)))),
            CriterionModifier.MatchesRegex => query.Where(gallery => gallery.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && Regex.IsMatch(fingerprint.Value, value, RegexOptions.IgnoreCase)))),
            CriterionModifier.NotMatchesRegex => query.Where(gallery => !gallery.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && Regex.IsMatch(fingerprint.Value, value, RegexOptions.IgnoreCase)))),
            CriterionModifier.IsNull => query.Where(gallery => !gallery.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && fingerprint.Value != ""))),
            CriterionModifier.NotNull => query.Where(gallery => gallery.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && fingerprint.Value != ""))),
            _ => query,
        };
    }

    private static IQueryable<Gallery> ApplyGalleryFingerprintCriterion(IQueryable<Gallery> query, FingerprintCriterion? criterion)
    {
        if (criterion == null || string.IsNullOrWhiteSpace(criterion.Type)) return query;

        return ApplyGalleryFingerprintCriterion(
            query,
            new StringCriterion
            {
                Value = criterion.Value,
                Modifier = criterion.Modifier,
            },
            criterion.Type);
    }

    private static IQueryable<Gallery> ApplyGalleryPerformerAgeCriterion(IQueryable<Gallery> query, IntCriterion? criterion)
    {
        if (criterion == null) return query;

        var value = criterion.Value;
        var value2 = criterion.Value2 ?? value;

        return criterion.Modifier switch
        {
            CriterionModifier.Equals => query.Where(g => g.Date != null && g.GalleryPerformers.Any(gp =>
                gp.Performer!.Birthdate != null &&
                (g.Date.Value.Year - gp.Performer.Birthdate.Value.Year
                    - ((g.Date.Value.Month < gp.Performer.Birthdate.Value.Month
                        || (g.Date.Value.Month == gp.Performer.Birthdate.Value.Month && g.Date.Value.Day < gp.Performer.Birthdate.Value.Day)) ? 1 : 0)) == value)),
            CriterionModifier.NotEquals => query.Where(g => g.Date != null && g.GalleryPerformers.Any(gp =>
                gp.Performer!.Birthdate != null &&
                (g.Date.Value.Year - gp.Performer.Birthdate.Value.Year
                    - ((g.Date.Value.Month < gp.Performer.Birthdate.Value.Month
                        || (g.Date.Value.Month == gp.Performer.Birthdate.Value.Month && g.Date.Value.Day < gp.Performer.Birthdate.Value.Day)) ? 1 : 0)) != value)),
            CriterionModifier.GreaterThan => query.Where(g => g.Date != null && g.GalleryPerformers.Any(gp =>
                gp.Performer!.Birthdate != null &&
                (g.Date.Value.Year - gp.Performer.Birthdate.Value.Year
                    - ((g.Date.Value.Month < gp.Performer.Birthdate.Value.Month
                        || (g.Date.Value.Month == gp.Performer.Birthdate.Value.Month && g.Date.Value.Day < gp.Performer.Birthdate.Value.Day)) ? 1 : 0)) > value)),
            CriterionModifier.LessThan => query.Where(g => g.Date != null && g.GalleryPerformers.Any(gp =>
                gp.Performer!.Birthdate != null &&
                (g.Date.Value.Year - gp.Performer.Birthdate.Value.Year
                    - ((g.Date.Value.Month < gp.Performer.Birthdate.Value.Month
                        || (g.Date.Value.Month == gp.Performer.Birthdate.Value.Month && g.Date.Value.Day < gp.Performer.Birthdate.Value.Day)) ? 1 : 0)) < value)),
            CriterionModifier.Between => query.Where(g => g.Date != null && g.GalleryPerformers.Any(gp =>
                gp.Performer!.Birthdate != null &&
                (g.Date.Value.Year - gp.Performer.Birthdate.Value.Year
                    - ((g.Date.Value.Month < gp.Performer.Birthdate.Value.Month
                        || (g.Date.Value.Month == gp.Performer.Birthdate.Value.Month && g.Date.Value.Day < gp.Performer.Birthdate.Value.Day)) ? 1 : 0)) >= value &&
                (g.Date.Value.Year - gp.Performer.Birthdate.Value.Year
                    - ((g.Date.Value.Month < gp.Performer.Birthdate.Value.Month
                        || (g.Date.Value.Month == gp.Performer.Birthdate.Value.Month && g.Date.Value.Day < gp.Performer.Birthdate.Value.Day)) ? 1 : 0)) <= value2)),
            CriterionModifier.NotBetween => query.Where(g => g.Date != null && g.GalleryPerformers.Any(gp =>
                gp.Performer!.Birthdate != null &&
                ((g.Date.Value.Year - gp.Performer.Birthdate.Value.Year
                    - ((g.Date.Value.Month < gp.Performer.Birthdate.Value.Month
                        || (g.Date.Value.Month == gp.Performer.Birthdate.Value.Month && g.Date.Value.Day < gp.Performer.Birthdate.Value.Day)) ? 1 : 0)) < value ||
                 (g.Date.Value.Year - gp.Performer.Birthdate.Value.Year
                    - ((g.Date.Value.Month < gp.Performer.Birthdate.Value.Month
                        || (g.Date.Value.Month == gp.Performer.Birthdate.Value.Month && g.Date.Value.Day < gp.Performer.Birthdate.Value.Day)) ? 1 : 0)) > value2))),
            _ => query,
        };
    }

    private static IQueryable<Gallery> ApplyTypicalResolutionCriterion(IQueryable<Gallery> query, IntCriterion? criterion)
    {
        if (criterion == null) return query;

        return FilterHelpers.ApplyResolution(query, criterion, gallery => gallery.ImageGalleries
            .SelectMany(imageGallery => imageGallery.Image!.Files.Select(file =>
                Math.Max(file.Width, file.Height) >= 9840 ? 9999 :
                Math.Max(file.Width, file.Height) >= 7424 ? 4320 :
                Math.Max(file.Width, file.Height) >= 6656 ? 4032 :
                Math.Max(file.Width, file.Height) >= 5632 ? 3384 :
                Math.Max(file.Width, file.Height) >= 4480 ? 2880 :
                Math.Max(file.Width, file.Height) >= 3200 ? 2160 :
                Math.Max(file.Width, file.Height) >= 2240 ? 1440 :
                Math.Max(file.Width, file.Height) >= 1600 ? 1080 :
                Math.Max(file.Width, file.Height) >= 1120 ? 720 :
                Math.Max(file.Width, file.Height) >= 907 ? 540 :
                Math.Max(file.Width, file.Height) >= 747 ? 480 :
                Math.Max(file.Width, file.Height) >= 533 ? 360 :
                Math.Max(file.Width, file.Height) >= 341 ? 240 :
                Math.Max(file.Width, file.Height) >= 144 ? 144 : 0))
            .Where(bucket => bucket > 0)
            .GroupBy(bucket => bucket)
            .OrderByDescending(group => group.Count())
            .ThenByDescending(group => group.Key)
            .Select(group => group.Key)
            .FirstOrDefault());
    }

    private static string NormalizeFolderPath(string value)
    {
        var normalized = value.Replace("\\", "/").Trim();
        while (normalized.Length > 1 && normalized.EndsWith('/') && !(normalized.Length == 3 && normalized[1] == ':'))
            normalized = normalized[..^1];
        return normalized;
    }
}

public class ImageRepository : IImageRepository
{
    private readonly CoveContext _db;
    public ImageRepository(CoveContext db) => _db = db;

    /// <summary>
    /// A search, or a date, title or path sort of a filtered list, with at most this many matches finds the matches
    /// first and sorts only those. PostgreSQL otherwise tends to walk the sort's index and skip the images that do not match,
    /// because it assumes the matches are spread evenly; when they all sit at the far end it reads most of the
    /// library. Broader filters keep that walk: it usually meets a match soon, and finding all of their matches first
    /// can mean reading every image. A search whose path matches are resolved to ids finds its matches through indexes,
    /// so its limit is <see cref="PathSubqueryThreshold"/> when that is higher. A small folder does this in
    /// every sort, and a large folder on its own skips it; see <see cref="FolderImageLimit"/>. Tests lower the limits to reach both paths.
    /// </summary>
    internal int FilterFirstLimit { get; init; } = 20_000;

    /// <summary>
    /// From this offset on, a page past the middle of the list is read from the end of the sort's index, so it
    /// skips the images after it instead of the many more before it. That needs the total, so a request that did
    /// not ask for one may still count.
    /// </summary>
    internal int DeepPageOffset { get; init; } = 10_000;

    /// <summary>A folder filter over at most this many image files is resolved to image ids. Tests lower it to reach the other forms.</summary>
    internal int FolderImageLimit { get; init; } = 20_000;

    private static readonly System.Linq.Expressions.Expression<Func<Image, string?>> DisplayTitleSelector = image =>
        image.Title != null && image.Title != ""
            ? image.Title
            : image.Files
                .OrderBy(file => NaturalSort.Key(file.Basename))
                .Select(file => file.Basename)
                .FirstOrDefault();

    public async Task<Image?> GetByIdAsync(int id, CancellationToken ct = default) => await _db.Images.FindAsync([id], ct);

    public async Task<Image?> GetByIdWithRelationsAsync(int id, CancellationToken ct = default)
        => await _db.Images
            .Include(i => i.Studio).Include(i => i.Urls)
            .Include(i => i.ImageTags).ThenInclude(it => it.Tag).ThenInclude(tag => tag!.TagGroup)
            .Include(i => i.ImagePerformers).ThenInclude(ip => ip.Performer)
            .Include(i => i.ImageGalleries).ThenInclude(ig => ig.Gallery)
            .Include(i => i.Files).ThenInclude(f => f.ParentFolder)
            .AsSplitQuery()
            .FirstOrDefaultAsync(i => i.Id == id, ct);

    public async Task<IReadOnlyList<ImagePerformer>> GetImagePerformersAsync(IReadOnlyList<int> imageIds, CancellationToken ct = default)
        => await _db.Set<ImagePerformer>()
            .AsNoTracking()
            .Include(static ip => ip.Performer)
                .ThenInclude(static p => p!.RemoteIds)
            .Where(ip => imageIds.Contains(ip.ImageId) && ip.Performer != null)
            .ToListAsync(ct);

    public async Task<IReadOnlyList<int>> GetTagIdsAsync(int imageId, CancellationToken ct = default)
        => await _db.Set<ImageTag>()
            .AsNoTracking()
            .Where(it => it.ImageId == imageId)
            .Select(it => it.TagId)
            .ToListAsync(ct);

    public void AddTagLink(int imageId, int tagId)
        => _db.Set<ImageTag>().Add(new ImageTag { ImageId = imageId, TagId = tagId });

    public async Task<IReadOnlyList<Image>> GetAllAsync(CancellationToken ct = default)
        => await _db.Images.AsNoTracking().ToListAsync(ct);

    public async Task<Image> AddAsync(Image entity, CancellationToken ct = default)
    {
        _db.Images.Add(entity);
        await _db.SaveChangesAsync(ct);
        return entity;
    }

    public async Task UpdateAsync(Image entity, CancellationToken ct = default)
    {
        if (_db.Entry(entity).State == EntityState.Detached)
            _db.Images.Update(entity);
        await _db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        var entity = await _db.Images.FindAsync([id], ct);
        if (entity != null) { _db.Images.Remove(entity); await _db.SaveChangesAsync(ct); }
    }

    public async Task<int> CountAsync(CancellationToken ct = default) => await _db.Images.CountAsync(ct);

    /// <summary>
    /// Path matches of an image search are resolved to image ids up to this many; above it the search tests the
    /// paths kept on each image's row instead, still matching all of them. Tests lower the limit to reach both paths.
    /// </summary>
    internal int PathSubqueryThreshold { get; init; } = 100_000;

    /// <summary>
    /// Keeps the images that match on their text, a tag, a performer or the path of a file. The related matches are
    /// resolved to ids first, so the condition reads only the image row. Collecting the ids of every match in a
    /// subquery made PostgreSQL look up the matching images one at a time, hundreds of thousands for a common word.
    /// </summary>
    internal async Task<(IQueryable<Image> Query, bool FindsMatchesByIndex)> ApplyImageSearchAsync(IQueryable<Image> query, string? search, CancellationToken ct)
    {
        var parsed = SearchQuery.Parse(search);
        var textQuery = FullTextSearchHelpers.BuildTextQuery(parsed);
        if (parsed is null || textQuery is null)
            return (query, false);

        // Tags and performers are read through their query filters, so a name the caller may not see matches nothing.
        var tagIds = await _db.Tags.Where(FullTextSearchHelpers.TagMatches(parsed)).Select(tag => tag.Id).ToArrayAsync(ct);
        var performerIds = await _db.Performers.Where(FullTextSearchHelpers.PerformerMatches(parsed)).Select(performer => performer.Id).ToArrayAsync(ct);

        // Without a real order the read stops at the limit, instead of finding every path a common word matches. The
        // constant only tells EF Core that the missing order is intended.
        var pathImageIds = await FilesWithPathMatching(parsed).OrderBy(_ => 1).Select(file => file.ImageId!.Value)
            .Take(PathSubqueryThreshold + 1).ToArrayAsync(ct);

        var pathsResolved = pathImageIds.Length <= PathSubqueryThreshold;
        return (query.Where(FullTextSearchHelpers.Or<Image>(
            image => EF.Property<NpgsqlTsVector>(image, "SearchVector").Matches(EF.Functions.ToTsQuery("simple", textQuery))
                || image.TagIds.Any(id => tagIds.Contains(id))
                || image.PerformerIds.Any(id => performerIds.Contains(id)),
            pathsResolved ? image => pathImageIds.Contains(image.Id) : PathOfOneFileMatches(parsed))), pathsResolved);
    }

    internal async Task<IQueryable<Image>> ApplyImageRelevanceOrderingAsync(IQueryable<Image> query, string? search, CancellationToken ct)
    {
        if (SearchQuery.Parse(search) is not { } parsed)
            return query;

        // Resolved to ids first, like the search itself: as subqueries PostgreSQL ran them again for every match.
        var exactNames = parsed.ExactTexts;
        var tags = await _db.Tags
            .Where(FullTextSearchHelpers.TagMatches(parsed))
            .Select(tag => new { tag.Id, Exact = exactNames.Contains(tag.Name.ToLower()) || tag.Aliases.Any(alias => exactNames.Contains(alias.Alias.ToLower())) })
            .ToArrayAsync(ct);
        var performers = await _db.Performers
            .Where(FullTextSearchHelpers.PerformerMatches(parsed))
            .Select(performer => new { performer.Id, Exact = exactNames.Contains(performer.Name.ToLower()) || performer.Aliases.Any(alias => exactNames.Contains(alias.Alias.ToLower())) })
            .ToArrayAsync(ct);
        int[] tagIds = [.. tags.Select(tag => tag.Id)], exactTagIds = [.. tags.Where(tag => tag.Exact).Select(tag => tag.Id)];
        int[] performerIds = [.. performers.Select(performer => performer.Id)], exactPerformerIds = [.. performers.Where(performer => performer.Exact).Select(performer => performer.Id)];

        return FullTextSearchHelpers.OrderByExactThenRelevance(
            _db,
            query,
            search,
            image => image.Title,
            phraseSelectors: [image => image.Title, image => image.Details, image => image.Code, image => image.Photographer],
            candidatePriorities:
            [
                image => image.TagIds.Any(id => exactTagIds.Contains(id)) || image.PerformerIds.Any(id => exactPerformerIds.Contains(id)),
                image => image.TagIds.Any(id => tagIds.Contains(id)) || image.PerformerIds.Any(id => performerIds.Contains(id)),
                PathOfOneFileMatches(parsed),
            ]);
    }

    /// <summary>
    /// Whether the path of one of an image's files holds every word and phrase, tested on the image row. FileSearchText
    /// joins the paths of every file, so with several words an image with several files has its files checked as well.
    /// </summary>
    private Expression<Func<Image, bool>> PathOfOneFileMatches(SearchQuery search)
    {
        if (!search.HasWords)
            return _ => false;

        // Words hold only letters and digits, so they need no escaping.
        var words = search.Terms.Concat(search.Phrases.SelectMany(phrase => phrase.Words.Split(' '))).ToArray();
        var patterns = words.Distinct().Select(word => $"%{word}%").ToArray();
        Expression<Func<Image, bool>> matches = image => image.FileSearchText != null
            && patterns.All(pattern => EF.Functions.Like(image.FileSearchText.ToLower(), pattern));
        foreach (var phrase in search.Phrases)
            matches = FullTextSearchHelpers.And(matches,
                FullTextSearchHelpers.On<Image>(image => image.FileSearchText!, FullTextSearchHelpers.PhraseMatches(phrase)));
        if (words.Length == 1)
            return matches;

        var matchingFiles = FilesWithPathMatching(search);
        return FullTextSearchHelpers.And(matches,
            image => image.FileCount <= 1 || matchingFiles.Any(file => file.ImageId == image.Id));
    }

    private IQueryable<ImageFile> FilesWithPathMatching(SearchQuery search)
        => _db.ImageFiles.Where(file => file.ImageId != null)
            .Where(FullTextSearchHelpers.On<ImageFile>(file => file.Path, FullTextSearchHelpers.PathMatches(search.Terms, search.Phrases)));

    internal async Task<(IQueryable<Image> Query, bool FindsMatchesByIndex, bool? MatchesMany)> BuildFilteredQueryAsync(ImageFilter? filter, FindFilter? findFilter, CancellationToken ct, bool forTotals = false, FilterExpression<ImageFilter>? expression = null, bool allowReadScopeOptimization = true)
    {
        using var relativeDates = RelativeDateEvaluation.Begin();
        var findsMatchesByIndex = false;
        var currentPrincipal = _db.CurrentPrincipalForReadOptimization;
        var hasExpression = expression is { Children.Count: > 0 };
        // The plan lifts the access rules from the whole query, but related performers and galleries still need theirs.
        var readScopePlan = !allowReadScopeOptimization || HasRelatedFilter(filter) || FilterExpressionQuery.Contains(expression, HasRelatedFilter)
            ? null
            : await ReadScopeListOptimization.TryBuildPlanAsync<Image>(
                _db,
                EntityKinds.Image,
                currentPrincipal?.Has(PermissionKeys.ImagesRead) == true,
                currentPrincipal?.ReadGrantedEntityKinds.Contains(EntityKinds.Image) == true,
                ct);

        // Build filter query once (lightweight, no includes)
        var filterQuery = (readScopePlan ?? new ReadScopeRootPlan<Image>(false, null)).Apply(_db.Images.AsQueryable());
        // Any of, None of and Just one branches start here, so each names only its own conditions.
        var expressionRoot = filterQuery;
        filterQuery = await ApplyFilterWithHierarchiesAsync(filterQuery, filter, ct);
        if (!string.IsNullOrWhiteSpace(filter?.SearchText))
            (filterQuery, _) = await ApplyImageSearchAsync(filterQuery, filter.SearchText, ct);
        var onlyFolder = !IsFiltered(filterQuery) && string.IsNullOrWhiteSpace(findFilter?.Q) && !HasRelatedFilter(filter) && !hasExpression;
        (filterQuery, var isLargeFolder) = await ApplyFolderCriterionAsync(filterQuery, filter?.PathCriterion, readsImageRows: !forTotals || !onlyFolder, ct);
        // Only what the folder tells about the matches of the whole query: other conditions or access rules can leave few.
        bool? matchesMany = filter?.PathCriterion?.Modifier != CriterionModifier.UnderPath ? null
            : isLargeFolder == false ? false
            : isLargeFolder == true && onlyFolder && !ReadsOnlySomeImages(currentPrincipal) ? true
            : null;
        (filterQuery, findsMatchesByIndex) = await ApplyImageSearchAsync(filterQuery, findFilter?.Q, ct);

        filterQuery = await ApplyRelatedFiltersAsync(filterQuery, filter, ct);
        filterQuery = await FilterExpressionQuery.ApplyAsync(expressionRoot, filterQuery, expression,
            async (source, leaf) =>
            {
                var matches = await ApplyFilterWithHierarchiesAsync(source, leaf, ct);
                // Testing the paths of a large folder on the image row lets several folders share one read of the images.
                (matches, _) = await ApplyFolderCriterionAsync(matches, leaf.PathCriterion, readsImageRows: true, ct);
                if (!string.IsNullOrWhiteSpace(leaf.SearchText))
                    (matches, _) = await ApplyImageSearchAsync(matches, leaf.SearchText, ct);
                return await ApplyRelatedFiltersAsync(matches, leaf, ct);
            },
            (source, _, leaves) => RelatedFilterQuery.ApplyDistinctImagePerformersAsync(
                _db, source, leaves.Select(leaf => leaf.PerformerFilterCriterion!).ToArray(), ct));

        return (filterQuery, findsMatchesByIndex, matchesMany);
    }

    private static bool HasRelatedFilter(ImageFilter? filter)
        => filter?.PerformerFilterCriterion != null || filter?.GalleryFilterCriterion != null;

    private async Task<IQueryable<Image>> ApplyRelatedFiltersAsync(IQueryable<Image> query, ImageFilter? filter, CancellationToken ct)
    {
        query = await RelatedFilterQuery.ApplyToImagesAsync(_db, query, filter?.PerformerFilterCriterion, ct);
        return await RelatedFilterQuery.ApplyGalleriesToImagesAsync(_db, query, filter?.GalleryFilterCriterion, ct);
    }

    /// <summary>
    /// Applies the conditions of <paramref name="filter"/> with the sub-tags and sub-studios it asks for. The folder
    /// condition and the related performers and galleries are left to the caller.
    /// </summary>
    private async Task<IQueryable<Image>> ApplyFilterWithHierarchiesAsync(IQueryable<Image> query, ImageFilter? filter, CancellationToken ct)
    {
        ExpandedHierarchyCriterion? expandedTags = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(filter?.TagsCriterion))
        {
            expandedTags = await HierarchicalCriterionExpander.ExpandTagsAsync(_db, filter!.TagsCriterion!, ct);
            filter.TagsCriterion = expandedTags.Criterion;
        }
        ExpandedHierarchyCriterion? expandedStudios = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(filter?.StudiosCriterion))
        {
            expandedStudios = await HierarchicalCriterionExpander.ExpandStudiosAsync(_db, filter!.StudiosCriterion!, ct);
            filter.StudiosCriterion = expandedStudios.Criterion;
        }
        ExpandedHierarchyCriterion? expandedPerformerTags = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(filter?.PerformerTagsCriterion))
        {
            expandedPerformerTags = await HierarchicalCriterionExpander.ExpandTagsAsync(_db, filter!.PerformerTagsCriterion!, ct);
            filter.PerformerTagsCriterion = expandedPerformerTags.Criterion;
        }

        return ApplyImageFilters(query, filter, expandedTags?.ValueGroups, expandedTags?.RequiredIdGroups, expandedStudios?.ValueGroups, expandedStudios?.RequiredIdGroups, expandedPerformerTags?.ValueGroups);
    }

    public Task<(IReadOnlyList<Image> Items, int TotalCount)> FindAsync(ImageFilter? filter, FindFilter? findFilter, CancellationToken ct = default)
        => FindAsync(filter, findFilter, ct, null);

    public async Task<(IReadOnlyList<Image> Items, int TotalCount)> FindAsync(ImageFilter? filter, FindFilter? findFilter, CancellationToken ct, FilterExpression<ImageFilter>? expression)
    {
        using var relativeDates = RelativeDateEvaluation.Begin();
        var (filterQuery, findsMatchesByIndex, matchesMany) = await BuildFilteredQueryAsync(filter, findFilter, ct, expression: expression);

        var perPage = findFilter?.PerPage ?? 25;

        if (perPage <= 0)
        {
            var count = await filterQuery.CountAsync(ct);
            return (Array.Empty<Image>(), count);
        }

        // Sort and paginate on the lightweight query, then fetch only the IDs
        var multiSortRegistry = CreateImageMultiSortRegistry();
        var sortClauses = multiSortRegistry.Normalize(findFilter?.Sorts);
        var primarySort = sortClauses.FirstOrDefault();
        var hasExplicitSort = sortClauses.Count > 0 || !string.IsNullOrWhiteSpace(findFilter?.Sort);
        var sort = primarySort?.Key ?? findFilter?.Sort ?? "updated_at";
        var desc = primarySort?.Direction == Core.Enums.SortDirection.Desc
            || (primarySort is null && findFilter?.Direction == Core.Enums.SortDirection.Desc);

        var isFiltered = IsFiltered(filterQuery);
        int? matchCount = null;
        // A search needs this in every sort: PostgreSQL cannot tell a rare word from a common one, and walks the
        // sort's index through the whole library looking for the few images that match.
        // A combined filter needs it as well: its few matches, such as those of several small folders, are just as hard to foresee.
        // So does a condition on related galleries, which is costly to test on one image after another.
        // A folder that was resolved to its few images is cheap to sort in any order, and a large one needs no check.
        if (isFiltered && matchesMany != true && (matchesMany == false || sort is "date" or "title" or "path" || expression is { Children.Count: > 0 } || filter?.GalleryFilterCriterion != null || !string.IsNullOrWhiteSpace(findFilter?.Q)))
        {
            var limit = findsMatchesByIndex ? Math.Max(FilterFirstLimit, PathSubqueryThreshold) : FilterFirstLimit;
            // Any matches will do: ordering them by a column makes PostgreSQL read every match of a broad filter.
            // The constant only tells EF Core that the missing order is intended.
            var matchingIds = await filterQuery.AsNoTracking().OrderBy(_ => 1).Select(image => image.Id).Take(limit + 1).ToListAsync(ct);
            if (matchingIds.Count <= limit)
            {
                matchCount = matchingIds.Count;
                // The matches are already authorized. Where the read scope replaced the per-row filter, it stays replaced.
                var images = IgnoresQueryFilters(filterQuery.Expression) ? _db.Images.IgnoreQueryFilters() : _db.Images;
                // Skipping no rows changes nothing in the result, but it keeps the matches in a subquery that PostgreSQL
                // reads before it sorts. Without it, PostgreSQL can still walk the sort's index to put them in order.
                filterQuery = images.Where(image => matchingIds.Contains(image.Id)).OrderBy(_ => 1).Skip(0);
            }
        }

        // Counting reads every match, so callers holding the total skip it.
        var totalCount = findFilter?.SkipCount == true
            ? FindFilter.UncountedTotal
            : matchCount ?? await filterQuery.AsNoTracking().CountAsync(ct);

        var unsortedQuery = filterQuery;
        filterQuery = sortClauses.Count > 1
            ? ApplyImageMultiSort(filterQuery, sortClauses, multiSortRegistry)
            : ApplySorting(filterQuery, sort, desc, findFilter?.Seed);
        if (!hasExplicitSort || FullTextSearchHelpers.IsRelevanceSort(sort))
            filterQuery = await ApplyImageRelevanceOrderingAsync(filterQuery, findFilter?.Q, ct);

        var skip = ((findFilter?.Page ?? 1) - 1) * perPage;
        // Only these orders are sure to be unique, as they end with the id, and cheap to read backwards.
        var readsBackwards = hasExplicitSort && sortClauses.Count <= 1
            && (sort is "date" or "title" or "updated_at" or "created_at")
            && skip >= DeepPageOffset;
        var matches = totalCount != FindFilter.UncountedTotal ? totalCount : matchCount;
        if (readsBackwards && matches is null && (isFiltered || !await IsWellBeforeTheMiddleOfAllImagesAsync(skip, ct)))
            matches = await unsortedQuery.AsNoTracking().CountAsync(ct);
        List<int> pagedIds;
        if (readsBackwards && matches is int total && skip > total / 2)
        {
            var take = Math.Clamp(total - skip, 0, perPage);
            if (take == 0) return (Array.Empty<Image>(), totalCount);
            pagedIds = await filterQuery.Reverse().Skip(total - skip - take).Take(take).Select(i => i.Id).ToListAsync(ct);
            pagedIds.Reverse();
        }
        else
        {
            pagedIds = await filterQuery.Skip(skip).Take(perPage).Select(i => i.Id).ToListAsync(ct);
        }

        if (pagedIds.Count == 0)
            return (Array.Empty<Image>(), totalCount);

        // Load full entities only for the paged IDs
        var items = await _db.Images
            .Include(i => i.Studio)
            .Include(i => i.Urls)
            .Include(i => i.ImageTags).ThenInclude(it => it.Tag).ThenInclude(tag => tag!.TagGroup)
            .Include(i => i.ImagePerformers).ThenInclude(ip => ip.Performer)
            .Include(i => i.ImageGalleries).ThenInclude(ig => ig.Gallery)
            .Include(i => i.Files)
            .AsSplitQuery()
            .Where(i => pagedIds.Contains(i.Id))
            .AsNoTracking()
            .ToListAsync(ct);

        // Restore the sort order from the paged IDs
        var orderMap = pagedIds.Select((id, idx) => (id, idx)).ToDictionary(x => x.id, x => x.idx);
        var sorted = items.OrderBy(i => orderMap.GetValueOrDefault(i.Id, int.MaxValue)).ToList();

        return (sorted, totalCount);
    }

    // The read scope may wrap an unfiltered list in IgnoreQueryFilters; any filter adds a Where around that.
    private static bool IsFiltered(IQueryable<Image> query)
        => query.Expression is MethodCallExpression { Method.Name: not nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters) };

    private static bool IgnoresQueryFilters(Expression expression)
    {
        while (expression is MethodCallExpression { Arguments: [var source, ..] } call)
        {
            if (call.Method.Name == nameof(EntityFrameworkQueryableExtensions.IgnoreQueryFilters)) return true;
            expression = source;
        }
        return false;
    }

    // PostgreSQL's stored row estimate saves a count for pages it clearly places in the first half. It only
    // decides which end to read from, so an outdated estimate cannot change the page.
    private async Task<bool> IsWellBeforeTheMiddleOfAllImagesAsync(int skip, CancellationToken ct)
    {
        var estimates = await _db.Database
            .SqlQuery<double>($"SELECT reltuples::double precision AS \"Value\" FROM pg_class WHERE oid = to_regclass('images')")
            .ToListAsync(ct);
        return estimates.Count == 1 && skip < estimates[0] * 0.4;
    }

    public Task<IReadOnlyList<int>> FindIdsAsync(ImageFilter? filter, FindFilter? findFilter, CancellationToken ct = default)
        => FindIdsAsync(filter, findFilter, ct, null);

    public async Task<IReadOnlyList<int>> FindIdsAsync(ImageFilter? filter, FindFilter? findFilter, CancellationToken ct, FilterExpression<ImageFilter>? expression)
    {
        using var relativeDates = RelativeDateEvaluation.Begin();
        // Same filtering and ordering as FindAsync, but the ids never leave the lightweight query: no count,
        // no offset and no entity load, so selecting every match costs one projection instead of N pages.
        var (filterQuery, _, _) = await BuildFilteredQueryAsync(filter, findFilter, ct, expression: expression);

        var multiSortRegistry = CreateImageMultiSortRegistry();
        var sortClauses = multiSortRegistry.Normalize(findFilter?.Sorts);
        var primarySort = sortClauses.FirstOrDefault();
        var hasExplicitSort = sortClauses.Count > 0 || !string.IsNullOrWhiteSpace(findFilter?.Sort);
        var sort = primarySort?.Key ?? findFilter?.Sort ?? "updated_at";
        var desc = primarySort?.Direction == Core.Enums.SortDirection.Desc
            || (primarySort is null && findFilter?.Direction == Core.Enums.SortDirection.Desc);
        filterQuery = sortClauses.Count > 1
            ? ApplyImageMultiSort(filterQuery, sortClauses, multiSortRegistry)
            : ApplySorting(filterQuery, sort, desc, findFilter?.Seed);
        if (!hasExplicitSort || FullTextSearchHelpers.IsRelevanceSort(sort))
            filterQuery = await ApplyImageRelevanceOrderingAsync(filterQuery, findFilter?.Q, ct);

        return await filterQuery
            .AsNoTracking()
            .Select(image => image.Id)
            .ToListAsync(ct);
    }

    public Task<ImageAggregate> AggregateAsync(ImageFilter? filter, FindFilter? findFilter, CancellationToken ct = default)
        => AggregateAsync(filter, findFilter, ct, null);

    public async Task<ImageAggregate> AggregateAsync(ImageFilter? filter, FindFilter? findFilter, CancellationToken ct, FilterExpression<ImageFilter>? expression)
    {
        using var relativeDates = RelativeDateEvaluation.Begin();
        var (query, _, _) = await BuildFilteredQueryAsync(filter, findFilter, ct, forTotals: true, expression);

        return await query.AsNoTracking()
            .GroupBy(_ => 1)
            .Select(group => new ImageAggregate(
                group.Count(),
                group.Sum(image => image.MaxFileSize)))
            .SingleOrDefaultAsync(ct)
            ?? new ImageAggregate(0, 0);
    }

    private IQueryable<Image> ApplyImageFilters(IQueryable<Image> query, ImageFilter? filter, IReadOnlyList<int[]>? hierarchicalTagGroups = null, IReadOnlyList<int[]>? requiredTagGroups = null, IReadOnlyList<int[]>? hierarchicalStudioGroups = null, IReadOnlyList<int[]>? requiredStudioGroups = null, IReadOnlyList<int[]>? performerTagGroups = null)
    {
        if (filter == null) return query;

        // Simple filters
        if (filter.Ids?.Count > 0)
            query = query.Where(i => filter.Ids.Contains(i.Id));
        if (!string.IsNullOrEmpty(filter.Title))
            query = FilterHelpers.ApplyString(query, new StringCriterion { Value = filter.Title, Modifier = CriterionModifier.Includes }, DisplayTitleSelector);
        if (filter.Organized.HasValue) query = query.Where(i => i.Organized == filter.Organized.Value);
        if (filter.StudioId.HasValue) query = query.Where(i => i.StudioId == filter.StudioId.Value);
        if (filter.GalleryId.HasValue) query = query.Where(i => i.ImageGalleries.Any(ig => ig.GalleryId == filter.GalleryId.Value));
        if (filter.TagIds?.Count > 0) query = query.Where(i => i.TagIds.Any(id => filter.TagIds.Contains(id)));
        if (filter.PerformerIds?.Count > 0) query = query.Where(i => i.PerformerIds.Any(id => filter.PerformerIds.Contains(id)));

        // Advanced criteria
        if (filter.RatingCriterion != null)
            query = EngagementQueryHelpers.ApplyRatingCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), RatingHostType.Image, filter.RatingCriterion);
        query = EngagementQueryHelpers.ApplyLastRatedCriterion(_db, query, RatingHostType.Image, filter.LastRatedAtCriterion);
        if (filter.LikeCounterCriterion != null)
            query = EngagementQueryHelpers.ApplyAffinityIntCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Image, nameof(UserEntityAffinity.LikeCount), filter.LikeCounterCriterion);
        query = EngagementQueryHelpers.ApplyLikedAtCriterion(_db, query, InteractionHostType.Image, filter.LikedAtCriterion);
        query = EngagementQueryHelpers.ApplyFavoriteCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Image, filter.FavoriteCriterion);
        query = EngagementQueryHelpers.ApplySaveForLaterCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Image, filter.SaveForLaterCriterion);
        if (filter.OrganizedCriterion != null)
            query = query.Where(i => i.Organized == filter.OrganizedCriterion.Value);
        if (filter.ResolutionCriterion != null)
            query = FilterHelpers.ApplyResolution(query, filter.ResolutionCriterion, i => i.MaxResolution);

        // Multi-ID criteria
        if (filter.TagsCriterion != null)
            query = FilterHelpers.ApplyMultiId(query, filter.TagsCriterion, i => i.TagIds, hierarchicalTagGroups, requiredTagGroups);
        if (filter.PerformersCriterion != null)
            query = FilterHelpers.ApplyMultiId(query, filter.PerformersCriterion, i => i.PerformerIds);

        query = FilterHelpers.ApplyStudioCriterion(query, filter.StudiosCriterion, i => i.StudioId, hierarchicalStudioGroups, requiredStudioGroups);

        if (filter.GalleriesCriterion != null)
            query = FilterHelpers.ApplyMultiId(query, filter.GalleriesCriterion, i => i.ImageGalleries.Select(ig => ig.GalleryId));

        // A folder condition needs its files first; ApplyFolderCriterionAsync applies it after these.
        if (!IsFolderCriterion(filter.PathCriterion))
            query = ApplyPathCriterion(query, filter.PathCriterion);

        query = ApplyFingerprintCriterion(query, filter.FingerprintCriterion);
        query = ApplyFingerprintCriterion(query, filter.ChecksumCriterion, "md5");

        if (filter.PerformerFavoriteCriterion != null)
            query = filter.PerformerFavoriteCriterion.Value
                ? query.Where(i => i.ImagePerformers.Any(ip => EngagementQueryHelpers.FavoriteHostIds(_db, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Performer).Contains(ip.PerformerId)))
                : query.Where(i => !i.ImagePerformers.Any(ip => EngagementQueryHelpers.FavoriteHostIds(_db, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Performer).Contains(ip.PerformerId)));

        query = FilterHelpers.ApplyTimestamp(query, filter.CreatedAtCriterion, i => i.CreatedAt);
        query = FilterHelpers.ApplyTimestamp(query, filter.UpdatedAtCriterion, i => i.UpdatedAt);

        // String criteria
        query = FilterHelpers.ApplyString(query, filter.TitleCriterion, DisplayTitleSelector);
        query = FilterHelpers.ApplyString(query, filter.CodeCriterion, i => i.Code);
        query = FilterHelpers.ApplyString(query, filter.DetailsCriterion, i => i.Details);
        query = FilterHelpers.ApplyString(query, filter.PhotographerCriterion, i => i.Photographer);

        // URL criterion
        query = FilterHelpers.ApplyStringCollection(query, filter.UrlCriterion, i => i.Urls.Select(u => u.Url));

        // Date criterion
        query = FilterHelpers.ApplyDate(query, filter.DateCriterion, i => i.Date);

        // Count criteria
        query = FilterHelpers.ApplyInt(query, filter.FileCountCriterion, i => i.FileCount);
        query = FilterHelpers.ApplyLong(query, filter.FileSizeCriterion, i => i.MaxFileSize);
        query = FilterHelpers.ApplyInt(query, filter.TagCountCriterion, i => i.TagCount);
        query = FilterHelpers.ApplyInt(query, filter.PerformerCountCriterion, i => i.ImagePerformers.Count);
        query = ImageFaceCountQuery.ApplyCriterion(_db, query, filter.FaceCountCriterion);

        query = PerformerOccurrenceTagQuery.Apply(_db, query, AffinityHostType.Image, filter.PerformerTagsCriterion, GetIncludedPerformerIds(filter), performerTagGroups);

        query = AiAnalysisQuery.Apply(_db, query, AiRunTargetType.Image, filter.AiAnalysisCriterion);

        query = ApplyPerformerAgeCriterion(query, filter.PerformerAgeCriterion);

        if (filter.OrientationCriterion != null)
            query = ApplyOrientationCriterion(query, filter.OrientationCriterion);

        query = query.ApplyCustomFieldCriteria(_db, CustomFieldEntityTypes.Image, filter.CustomFieldCriterion, filter.CustomFieldCriteria);

        return query;
    }

    private static int[] GetIncludedPerformerIds(ImageFilter filter)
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

    private IQueryable<Image> ApplySorting(IQueryable<Image> query, string sort, bool desc, int? seed = null)
    {
        if (sort == "random")
            return SeededRandomOrdering.OrderBy(query, seed, image => image.Id, desc);

        return ApplySortingSwitch(query, sort, desc);
    }

    // Undated images count as the oldest. The key is the one IX_images_Date_undated_first covers, so the
    // first page reads the index instead of sorting every image.
    internal static IQueryable<Image> ApplyImageDateSort(IQueryable<Image> query, bool desc)
    {
        var ordered = query.OrderByDate(image => image.Date, desc);
        return desc ? ordered.ThenByDescending(image => image.Id) : ordered.ThenBy(image => image.Id);
    }

    internal static CompoundSortRegistry<Image> CreateImageMultiSortRegistry()
        => new(new Dictionary<string, Action<CompoundSortQuery<Image>, bool>>(StringComparer.OrdinalIgnoreCase)
        {
            ["updated_at"] = (compound, desc) => compound.Append(image => image.UpdatedAt, desc),
            ["rating"] = (compound, desc) => compound.AppendRating(desc),
            ["last_rated_at"] = (compound, desc) => compound.AppendLastRated(desc),
            ["favorited_at"] = (compound, desc) => compound.AppendLastFavorited(desc),
            ["like_counter"] = (compound, desc) => compound.AppendAffinityInt(nameof(UserEntityAffinity.LikeCount), desc),
            ["created_at"] = (compound, desc) => compound.Append(image => image.CreatedAt, desc),
            ["date"] = (compound, desc) => compound.Append(UndatedOldestOrdering.Key<Image>(image => image.Date), desc),
            ["file_mod_time"] = (compound, desc) => compound.Append(image => image.MaxFileModTime, desc),
            ["file_size"] = (compound, desc) => compound.Append(image => image.MaxFileSize, desc),
            ["resolution"] = (compound, desc) => compound.Append(image => image.MaxResolution, desc),
            ["path"] = (compound, desc) => compound.Append(image => desc ? image.MaxPath : image.MinPath, desc),
            ["title"] = (compound, desc) =>
            {
                // The same keys as ApplyDisplayTitleSort; Append adds the natural collation.
                if (desc) compound.Append(image => ImageDisplayTitle.Key(image.Title, image.MinPath) ?? "", desc);
                else compound.Append(image => ImageDisplayTitle.Key(image.Title, image.MinPath), desc);
            },
            ["performer_count"] = (compound, desc) => compound.Append(image => image.ImagePerformers.Count, desc),
            ["face_count"] = (compound, desc) => compound.AppendHostCount(desc),
            ["tag_count"] = (compound, desc) => compound.Append(image => image.TagCount, desc),
        });

    private IQueryable<Image> ApplyImageMultiSort(IQueryable<Image> query, IReadOnlyList<SortClause> clauses, CompoundSortRegistry<Image> registry)
    {
        var userId = EngagementQueryHelpers.CurrentUserId(_db);
        var compound = CompoundSortQuery<Image>.Create(
            _db, query, userId, AffinityHostType.Image, RatingHostType.Image,
            includeAffinity: clauses.Any(clause => clause.Key.Equals("favorited_at", StringComparison.OrdinalIgnoreCase) || clause.Key.Equals("like_counter", StringComparison.OrdinalIgnoreCase)),
            includeRating: clauses.Any(EngagementQueryHelpers.RequiresRating),
            // The read scope can lift the face query filter from the whole query, so check the permission here.
            hostCounts: _db.CanCountFaces && clauses.Any(clause => clause.Key.Equals("face_count", StringComparison.OrdinalIgnoreCase))
                ? ImageFaceCountQuery.Counts(_db)
                : null);
        registry.Apply(compound, clauses);

        return compound.Finish(image => image.Id, clauses[0].Direction == Core.Enums.SortDirection.Desc);
    }

    private IQueryable<Image> ApplySortingSwitch(IQueryable<Image> query, string sort, bool desc)
    {
        if (FilterHelpers.TryParseCustomFieldSort(sort, out _, out _))
            return query.ApplyCustomFieldSort(_db, CustomFieldEntityTypes.Image, sort, desc);

        return sort switch
        {
            "title" => ApplyDisplayTitleSort(query, desc),
            "date" => ApplyImageDateSort(query, desc),
            "rating" => EngagementQueryHelpers.ApplyRatingSort(_db, query, EngagementQueryHelpers.CurrentUserId(_db), RatingHostType.Image, desc),
            "last_rated_at" => EngagementQueryHelpers.ApplyLastRatedSort(_db, query, RatingHostType.Image, desc),
            "favorited_at" => EngagementQueryHelpers.ApplyLastFavoritedSort(_db, query, AffinityHostType.Image, desc),
            "like_counter" => EngagementQueryHelpers.ApplyAffinityIntSort(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Image, nameof(UserEntityAffinity.LikeCount), desc),
            "random" => query.OrderBy(i => i.Id),
            "file_mod_time" => ApplyFileModTimeSort(query, desc),
            "file_size" => desc ? query.OrderByDescending(i => i.MaxFileSize).ThenByDescending(i => i.Id) : query.OrderBy(i => i.MaxFileSize).ThenBy(i => i.Id),
            "resolution" => desc ? query.OrderByDescending(i => i.MaxResolution).ThenByDescending(i => i.Id) : query.OrderBy(i => i.MaxResolution).ThenBy(i => i.Id),
            "path" => ApplyPathSort(query, desc),
            "tag_count" => desc ? query.OrderByDescending(i => i.TagCount).ThenByDescending(i => i.Id) : query.OrderBy(i => i.TagCount).ThenBy(i => i.Id),
            "face_count" => ApplyImageMultiSort(query, [new SortClause("face_count", desc ? Core.Enums.SortDirection.Desc : Core.Enums.SortDirection.Asc)], CreateImageMultiSortRegistry()),
            "performer_count" => desc ? query.OrderByDescending(i => i.ImagePerformers.Count).ThenByDescending(i => i.Id) : query.OrderBy(i => i.ImagePerformers.Count).ThenBy(i => i.Id),
            "created_at" => desc ? query.OrderByDescending(i => i.CreatedAt).ThenByDescending(i => i.Id) : query.OrderBy(i => i.CreatedAt).ThenBy(i => i.Id),
            _ => desc ? query.OrderByDescending(i => i.UpdatedAt).ThenByDescending(i => i.Id) : query.OrderBy(i => i.UpdatedAt).ThenBy(i => i.Id),
        };
    }

    // Images with neither a title nor a file sort last both ways: a null key is last ascending, an empty one
    // last descending. Each direction's key has its own index (IX_images_display_title and
    // IX_images_display_title_desc), so the first page reads an index instead of sorting every image.
    internal static IQueryable<Image> ApplyDisplayTitleSort(IQueryable<Image> query, bool desc)
        => desc
            ? query.OrderByDescending(image => NaturalSort.Key(ImageDisplayTitle.Key(image.Title, image.MinPath) ?? "")).ThenByDescending(image => image.Id)
            : query.OrderBy(image => NaturalSort.Key(ImageDisplayTitle.Key(image.Title, image.MinPath))).ThenBy(image => image.Id);

    private static IQueryable<Image> ApplyFileModTimeSort(IQueryable<Image> query, bool desc)
    {
        return desc
            ? query.OrderBy(image => image.MaxFileModTime == null ? 1 : 0).ThenByDescending(image => image.MaxFileModTime).ThenByDescending(image => image.Id)
            : query.OrderBy(image => image.MaxFileModTime == null ? 1 : 0).ThenBy(image => image.MaxFileModTime).ThenBy(image => image.Id);
    }

    private static IQueryable<Image> ApplyPathSort(IQueryable<Image> query, bool desc)
    {
        return desc
            ? query.OrderBy(image => image.MaxPath == null ? 1 : 0).ThenByDescending(image => NaturalSort.Key(image.MaxPath)).ThenByDescending(image => image.Id)
            : query.OrderBy(image => NaturalSort.Key(image.MinPath)).ThenBy(image => image.Id);
    }

    private static IQueryable<Image> ApplyFingerprintCriterion(IQueryable<Image> query, StringCriterion? criterion, string fingerprintType)
    {
        if (criterion == null) return query;

        var value = criterion.Value;
        var pattern = $"%{value}%";

        return criterion.Modifier switch
        {
            CriterionModifier.Equals => query.Where(image => image.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && fingerprint.Value == value))),
            CriterionModifier.NotEquals => query.Where(image => !image.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && fingerprint.Value == value))),
            CriterionModifier.Includes => query.Where(image => image.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && EF.Functions.ILike(fingerprint.Value, pattern)))),
            CriterionModifier.Excludes => query.Where(image => !image.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && EF.Functions.ILike(fingerprint.Value, pattern)))),
            CriterionModifier.MatchesRegex => query.Where(image => image.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && Regex.IsMatch(fingerprint.Value, value, RegexOptions.IgnoreCase)))),
            CriterionModifier.NotMatchesRegex => query.Where(image => !image.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && Regex.IsMatch(fingerprint.Value, value, RegexOptions.IgnoreCase)))),
            CriterionModifier.IsNull => query.Where(image => !image.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && fingerprint.Value != ""))),
            CriterionModifier.NotNull => query.Where(image => image.Files.Any(file =>
                file.Fingerprints.Any(fingerprint => fingerprint.Type == fingerprintType && fingerprint.Value != ""))),
            _ => query,
        };
    }

    private static IQueryable<Image> ApplyFingerprintCriterion(IQueryable<Image> query, FingerprintCriterion? criterion)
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

    private static IQueryable<Image> ApplyPerformerAgeCriterion(IQueryable<Image> query, IntCriterion? criterion)
    {
        if (criterion == null) return query;

        var value = criterion.Value;
        var value2 = criterion.Value2 ?? value;

        return criterion.Modifier switch
        {
            CriterionModifier.Equals => query.Where(i => i.Date != null && i.ImagePerformers.Any(ip =>
                ip.Performer!.Birthdate != null &&
                (i.Date.Value.Year - ip.Performer.Birthdate.Value.Year
                    - ((i.Date.Value.Month < ip.Performer.Birthdate.Value.Month
                        || (i.Date.Value.Month == ip.Performer.Birthdate.Value.Month && i.Date.Value.Day < ip.Performer.Birthdate.Value.Day)) ? 1 : 0)) == value)),
            CriterionModifier.NotEquals => query.Where(i => i.Date != null && i.ImagePerformers.Any(ip =>
                ip.Performer!.Birthdate != null &&
                (i.Date.Value.Year - ip.Performer.Birthdate.Value.Year
                    - ((i.Date.Value.Month < ip.Performer.Birthdate.Value.Month
                        || (i.Date.Value.Month == ip.Performer.Birthdate.Value.Month && i.Date.Value.Day < ip.Performer.Birthdate.Value.Day)) ? 1 : 0)) != value)),
            CriterionModifier.GreaterThan => query.Where(i => i.Date != null && i.ImagePerformers.Any(ip =>
                ip.Performer!.Birthdate != null &&
                (i.Date.Value.Year - ip.Performer.Birthdate.Value.Year
                    - ((i.Date.Value.Month < ip.Performer.Birthdate.Value.Month
                        || (i.Date.Value.Month == ip.Performer.Birthdate.Value.Month && i.Date.Value.Day < ip.Performer.Birthdate.Value.Day)) ? 1 : 0)) > value)),
            CriterionModifier.LessThan => query.Where(i => i.Date != null && i.ImagePerformers.Any(ip =>
                ip.Performer!.Birthdate != null &&
                (i.Date.Value.Year - ip.Performer.Birthdate.Value.Year
                    - ((i.Date.Value.Month < ip.Performer.Birthdate.Value.Month
                        || (i.Date.Value.Month == ip.Performer.Birthdate.Value.Month && i.Date.Value.Day < ip.Performer.Birthdate.Value.Day)) ? 1 : 0)) < value)),
            CriterionModifier.Between => query.Where(i => i.Date != null && i.ImagePerformers.Any(ip =>
                ip.Performer!.Birthdate != null &&
                (i.Date.Value.Year - ip.Performer.Birthdate.Value.Year
                    - ((i.Date.Value.Month < ip.Performer.Birthdate.Value.Month
                        || (i.Date.Value.Month == ip.Performer.Birthdate.Value.Month && i.Date.Value.Day < ip.Performer.Birthdate.Value.Day)) ? 1 : 0)) >= value &&
                (i.Date.Value.Year - ip.Performer.Birthdate.Value.Year
                    - ((i.Date.Value.Month < ip.Performer.Birthdate.Value.Month
                        || (i.Date.Value.Month == ip.Performer.Birthdate.Value.Month && i.Date.Value.Day < ip.Performer.Birthdate.Value.Day)) ? 1 : 0)) <= value2)),
            _ => query,
        };
    }

    private static IQueryable<Image> ApplyOrientationCriterion(IQueryable<Image> query, StringCriterion criterion)
    {
        var orientation = criterion.Value.ToLowerInvariant();

        IQueryable<Image> matchingQuery = orientation switch
        {
            "landscape" => query.Where(i => i.HasLandscapeFiles || i.Files.Any(file => file.Width > file.Height)),
            "portrait" => query.Where(i => i.HasPortraitFiles || i.Files.Any(file => file.Height > file.Width)),
            "square" => query.Where(i => i.HasSquareFiles || i.Files.Any(file => file.Width > 0 && file.Width == file.Height)),
            _ => query,
        };

        if (ReferenceEquals(matchingQuery, query))
            return query;

        return criterion.Modifier switch
        {
            CriterionModifier.NotEquals => query.Where(i => !matchingQuery.Select(item => item.Id).Contains(i.Id)),
            CriterionModifier.IsNull => query.Where(i => !i.HasDimensionData && !i.Files.Any(file => file.Width > 0 && file.Height > 0)),
            CriterionModifier.NotNull => query.Where(i => i.HasDimensionData || i.Files.Any(file => file.Width > 0 && file.Height > 0)),
            _ => matchingQuery,
        };
    }

    /// <summary>
    /// Keeps the images with a file in the folder of <paramref name="criterion"/> or below it, or leaves them out.
    /// The images of a small folder are resolved to ids. For a larger one, joining the files by folder id is fastest
    /// when nothing else is needed from the image rows, because the totals then come from an index. A page, a search
    /// or another condition reads those rows anyway, and testing the paths kept on them costs less than the join.
    /// IsLargeFolder is null when there is no folder condition, or its number of images is not clear.
    /// </summary>
    private async Task<(IQueryable<Image> Query, bool? IsLargeFolder)> ApplyFolderCriterionAsync(IQueryable<Image> query, StringCriterion? criterion, bool readsImageRows, CancellationToken ct)
    {
        if (!IsFolderCriterion(criterion))
            return (query, null);
        var under = criterion!.Modifier == CriterionModifier.UnderPath;
        var folderFiles = await FolderFiles.FindAsync(_db, [FilterHelpers.NormalizeFolderPathValue(criterion.Value)], ct);
        var inFolder = folderFiles.Among(_db.ImageFiles.Where(file => file.ImageId != null)).Select(file => file.ImageId!.Value);
        // Only counted against the limit, so any of them will do; the constant only tells EF Core that this is intended.
        var ids = await inFolder.OrderBy(_ => 1).Take(FolderImageLimit + 1).ToArrayAsync(ct);
        if (ids.Length <= FolderImageLimit)
            return (under ? query.Where(image => ids.Contains(image.Id)) : query.Where(image => !ids.Contains(image.Id)), false);
        // An image can have several files in the folder, so half the limit in different images counts as
        // large. That can skip the check for a folder of slightly fewer images than FilterFirstLimit, which only costs time.
        bool? isLarge = ids.Distinct().Count() > FolderImageLimit / 2 ? true : null;
        if (readsImageRows)
            return (ApplyPathCriterion(query, criterion), isLarge);
        // Leaving out must stay NOT EXISTS: PostgreSQL cannot turn NOT IN into an anti-join.
        return (under ? query.Where(image => inFolder.Contains(image.Id)) : query.Where(image => !inFolder.Any(id => id == image.Id)), isLarge);
    }

    private bool ReadsOnlySomeImages(Cove.Core.Auth.CovePrincipal? principal)
        => _db.CurrentShareLinkIdForReadOptimization is not null || principal?.ReadRestrictedEntityKinds.Contains(EntityKinds.Image) == true;

    private static bool IsFolderCriterion(StringCriterion? criterion)
        => criterion is { Modifier: CriterionModifier.UnderPath or CriterionModifier.NotUnderPath };

    private static IQueryable<Image> ApplyPathCriterion(IQueryable<Image> query, StringCriterion? criterion)
    {
        if (criterion == null) return query;

        var value = criterion.Value.Replace("\\", "/");
        var pattern = $"%{value}%";
        var exactPattern = $"%\n{value}\n%";
        var folder = FilterHelpers.NormalizeFolderPathValue(value);
        if (FilesystemPaths.PathComparison == StringComparison.OrdinalIgnoreCase)
            folder = folder.ToLowerInvariant();
        var folderExactNeedle = $"\n{folder}\n";
        var folderDescendantNeedle = $"\n{folder}{(folder.EndsWith('/') ? "" : "/")}";

        return criterion.Modifier switch
        {
            CriterionModifier.Equals => query.Where(i => i.FileSearchText != null && EF.Functions.Like(i.FileSearchText, exactPattern)),
            CriterionModifier.NotEquals => query.Where(i => i.FileSearchText == null || !EF.Functions.Like(i.FileSearchText, exactPattern)),
            CriterionModifier.Includes => query.Where(i => i.FileSearchText != null && EF.Functions.ILike(i.FileSearchText, pattern)),
            CriterionModifier.Excludes => query.Where(i => i.FileSearchText == null || !EF.Functions.ILike(i.FileSearchText, pattern)),
            CriterionModifier.MatchesRegex => query.Where(i => i.FileSearchText != null && Regex.IsMatch(i.FileSearchText.Trim('\n'), value, RegexOptions.IgnoreCase | RegexOptions.Multiline)),
            CriterionModifier.NotMatchesRegex => query.Where(i => i.FileSearchText == null || !Regex.IsMatch(i.FileSearchText.Trim('\n'), value, RegexOptions.IgnoreCase | RegexOptions.Multiline)),
            CriterionModifier.UnderPath when FilesystemPaths.PathComparison == StringComparison.OrdinalIgnoreCase => query.Where(i => i.FileSearchText != null
                && (i.FileSearchText.ToLower().Contains(folderExactNeedle) || i.FileSearchText.ToLower().Contains(folderDescendantNeedle))),
            CriterionModifier.NotUnderPath when FilesystemPaths.PathComparison == StringComparison.OrdinalIgnoreCase => query.Where(i => i.FileSearchText == null
                || (!i.FileSearchText.ToLower().Contains(folderExactNeedle) && !i.FileSearchText.ToLower().Contains(folderDescendantNeedle))),
            CriterionModifier.UnderPath => query.Where(i => i.FileSearchText != null
                && (i.FileSearchText.Contains(folderExactNeedle) || i.FileSearchText.Contains(folderDescendantNeedle))),
            CriterionModifier.NotUnderPath => query.Where(i => i.FileSearchText == null
                || (!i.FileSearchText.Contains(folderExactNeedle) && !i.FileSearchText.Contains(folderDescendantNeedle))),
            CriterionModifier.IsNull => query.Where(i => i.FileCount == 0 || i.FileSearchText == null || i.FileSearchText == ""),
            CriterionModifier.NotNull => query.Where(i => i.FileCount > 0 && i.FileSearchText != null && i.FileSearchText != ""),
            _ => query,
        };
    }
}

public class GroupRepository : IGroupRepository
{
    private readonly CoveContext _db;
    public GroupRepository(CoveContext db) => _db = db;

    public async Task<Group?> GetByIdAsync(int id, CancellationToken ct = default) => await _db.Groups.FindAsync([id], ct);

    public async Task<Group?> GetByIdWithRelationsAsync(int id, CancellationToken ct = default)
        => await _db.Groups
            .Include(g => g.Studio).Include(g => g.Urls)
            .Include(g => g.GroupTags).ThenInclude(gt => gt.Tag).ThenInclude(tag => tag!.TagGroup)
            .Include(g => g.GroupItems)
            .Include(g => g.SubGroupRelations)
            .Include(g => g.ContainingGroupRelations)
            .AsSplitQuery()
            .FirstOrDefaultAsync(g => g.Id == id, ct);

    public async Task<IReadOnlyList<Group>> GetAllAsync(CancellationToken ct = default)
        => await _db.Groups.AsNoTracking().OrderBy(g => NaturalSort.Key(g.Name)).ToListAsync(ct);

    public async Task<Group> AddAsync(Group entity, CancellationToken ct = default)
    {
        _db.Groups.Add(entity);
        await _db.SaveChangesAsync(ct);
        return entity;
    }

    public async Task UpdateAsync(Group entity, CancellationToken ct = default)
    {
        if (_db.Entry(entity).State == EntityState.Detached)
            _db.Groups.Update(entity);
        await _db.SaveChangesAsync(ct);
    }

    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        var entity = await _db.Groups.FindAsync([id], ct);
        if (entity != null) { _db.Groups.Remove(entity); await _db.SaveChangesAsync(ct); }
    }

    public async Task<int> CountAsync(CancellationToken ct = default) => await _db.Groups.CountAsync(ct);

    private async Task<IQueryable<Group>> BuildQueryAsync(GroupFilter? filter, string? search, CancellationToken ct)
    {
        ExpandedHierarchyCriterion? expandedTags = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(filter?.TagsCriterion))
        {
            expandedTags = await HierarchicalCriterionExpander.ExpandTagsAsync(_db, filter!.TagsCriterion!, ct);
            filter.TagsCriterion = expandedTags.Criterion;
        }
        ExpandedHierarchyCriterion? expandedStudios = null;
        if (HierarchicalCriterionExpander.RequiresExpansion(filter?.StudiosCriterion))
        {
            expandedStudios = await HierarchicalCriterionExpander.ExpandStudiosAsync(_db, filter!.StudiosCriterion!, ct);
            filter.StudiosCriterion = expandedStudios.Criterion;
        }

        var query = _db.Groups.AsQueryable();
        if (filter != null)
        {
            if (!string.IsNullOrEmpty(filter.Name)) query = query.Where(g => EF.Functions.ILike(g.Name, $"%{filter.Name}%"));
            if (filter.StudioId.HasValue) query = query.Where(g => g.StudioId == filter.StudioId.Value);
            if (filter.TagIds?.Count > 0)
                query = query.Where(g => g.GroupTags.Any(gt => filter.TagIds.Contains(gt.TagId)));

            // Advanced criteria
            query = EngagementQueryHelpers.ApplyRatingCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), RatingHostType.Group, filter.RatingCriterion);
            query = EngagementQueryHelpers.ApplyLastRatedCriterion(_db, query, RatingHostType.Group, filter.LastRatedAtCriterion);
            query = EngagementQueryHelpers.ApplyFavoriteCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Group, filter.FavoriteCriterion);
            query = EngagementQueryHelpers.ApplySaveForLaterCriterion(_db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Group, filter.SaveForLaterCriterion);
            query = FilterHelpers.ApplyInt(query, filter.DurationCriterion, g => g.Duration ?? 0);

            if (filter.KindCriterion != null)
            {
                var kind = ParseGroupKind(filter.KindCriterion.Value);
                if (kind.HasValue)
                {
                    query = filter.KindCriterion.Modifier switch
                    {
                        CriterionModifier.NotEquals or CriterionModifier.Excludes => query.Where(g => g.Kind != kind.Value),
                        _ => query.Where(g => g.Kind == kind.Value),
                    };
                }
            }

            // Multi-ID criteria
            query = FilterHelpers.ApplyMultiId(query, filter.TagsCriterion, g => g.GroupTags.Select(gt => gt.TagId), expandedTags?.ValueGroups, expandedTags?.RequiredIdGroups);

            query = FilterHelpers.ApplyStudioCriterion(query, filter.StudiosCriterion, g => g.StudioId, expandedStudios?.ValueGroups, expandedStudios?.RequiredIdGroups);

            // URL criterion
            query = FilterHelpers.ApplyStringCollection(query, filter.UrlCriterion, g => g.Urls.Select(u => u.Url));

            // Date criterion
            query = FilterHelpers.ApplyDate(query, filter.DateCriterion, g => g.Date);

            // Timestamp criteria
            query = FilterHelpers.ApplyTimestamp(query, filter.CreatedAtCriterion, g => g.CreatedAt);
            query = FilterHelpers.ApplyTimestamp(query, filter.UpdatedAtCriterion, g => g.UpdatedAt);

            // String criteria
            query = FilterHelpers.ApplyString(query, filter.NameCriterion, g => g.Name);
            query = FilterHelpers.ApplyString(query, filter.AliasesCriterion, g => g.Aliases);
            query = FilterHelpers.ApplyString(query, filter.DirectorCriterion, g => g.Director);
            query = FilterHelpers.ApplyString(query, filter.SynopsisCriterion, g => g.Synopsis);
            query = FilterHelpers.ApplyString(query, filter.QuerySourceKeyCriterion, g => g.QuerySourceKey);
            query = ApplyAllowedHostTypesCriterion(query, filter.AllowedHostTypesCriterion);
            query = FilterHelpers.ApplyBool(query, filter.HasQueryCriterion, g => g.QueryJson != null && g.QueryJson != string.Empty);
            if (filter.IsBuiltInCriterion != null)
            {
                string[] builtInKeys = ["save-for-later", "watch-history", "continue-watching"];
                query = filter.IsBuiltInCriterion.Value
                    ? query.Where(g => builtInKeys.Contains(g.QuerySourceKey))
                    : query.Where(g => !builtInKeys.Contains(g.QuerySourceKey));
            }
            query = FilterHelpers.ApplyBool(query, filter.ShowInVideoListsCriterion, g => g.ShowInVideoLists);
            // Only the group's own front image counts, not the item picture its card falls back to.
            query = FilterHelpers.ApplyBool(query, filter.HasImageCriterion, g => g.FrontImageBlobId != null && g.FrontImageBlobId != string.Empty);
            query = FilterHelpers.ApplyNullableTimestamp(query, filter.LastResolvedAtCriterion, g => g.LastResolvedAt);
            query = FilterHelpers.ApplyInt(query, filter.SortOrderCriterion, g => g.SortOrder);
            if (filter.CachedItemCountCriterion != null)
            {
                // A group whose items depend on the user has no shared count, so no value matches it.
                query = _db.SharesGroupItemCounts ? query.Where(g => g.CachedItemCount != null) : query.Where(_ => false);
                query = FilterHelpers.ApplyInt(query, filter.CachedItemCountCriterion, g => g.CachedItemCount ?? 0);
            }

            // Count criteria
            query = FilterHelpers.ApplyInt(query, filter.ItemCountCriterion, g => g.GroupItems.Count);
            query = FilterHelpers.ApplyInt(query, filter.VideoCountCriterion, g => g.GroupItems.Where(item => item.VideoId != null).Select(item => item.VideoId).Distinct().Count());
            query = FilterHelpers.ApplyInt(query, filter.ImageCountCriterion, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Image));
            query = FilterHelpers.ApplyInt(query, filter.AudioCountCriterion, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Audio));
            query = FilterHelpers.ApplyInt(query, filter.TextCountCriterion, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Text));
            query = FilterHelpers.ApplyInt(query, filter.GalleryCountCriterion, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Gallery));
            query = FilterHelpers.ApplyInt(query, filter.PerformerItemCountCriterion, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Performer));
            query = FilterHelpers.ApplyInt(query, filter.StudioItemCountCriterion, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Studio));
            query = FilterHelpers.ApplyInt(query, filter.TagItemCountCriterion, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Tag));
            query = FilterHelpers.ApplyInt(query, filter.FaceCountCriterion, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Face));
            query = FilterHelpers.ApplyInt(query, filter.SegmentCountCriterion, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Segment));
            query = FilterHelpers.ApplyInt(query, filter.SubGroupCountCriterion, g => g.SubGroupRelations.Count);
            query = FilterHelpers.ApplyInt(query, filter.ContainingGroupCountCriterion, g => g.ContainingGroupRelations.Count);
            query = FilterHelpers.ApplyInt(query, filter.TagCountCriterion, g => g.GroupTags.Count);

            // Performers criterion (direct performer items or performers in videos belonging to this group)
            query = FilterHelpers.ApplyMultiId(
                query,
                filter.PerformersCriterion,
                g => g.GroupItems
                    .Where(item => item.Video != null)
                    .SelectMany(item => item.Video!.VideoPerformers.Select(videoPerformer => videoPerformer.PerformerId))
                    .Concat(g.GroupItems
                        .Where(item => item.HostType == "performer" || item.Kind == GroupItemKind.Performer)
                        .Select(item => item.HostId)));

            query = query.ApplyCustomFieldCriteria(_db, CustomFieldEntityTypes.Group, filter.CustomFieldCriterion, filter.CustomFieldCriteria);
        }
        var groupBase = query;
        var groupText = FullTextSearchHelpers.Apply(_db, groupBase, search);
        query = FullTextSearchHelpers.ApplyRelationalMatches(groupText, groupBase, search,
            tagSelectors: [g => g.GroupTags.Where(gt => gt.Tag != null).Select(gt => gt.Tag!)]);
        return query;
    }

    public async Task<(IReadOnlyList<Group> Items, int TotalCount)> FindAsync(GroupFilter? filter, FindFilter? findFilter, CancellationToken ct = default)
    {
        using var relativeDates = RelativeDateEvaluation.Begin();
        var query = await BuildQueryAsync(filter, findFilter?.Q, ct);
        query = await FilterExpressionQuery.ApplyAsync(query, filter?.Expression, async (source, leaf) =>
        {
            var matches = await BuildQueryAsync(leaf, leaf.SearchText, ct);
            return source.Where(item => matches.Any(match => match.Id == item.Id));
        });

        var totalCount = await query.CountAsync(ct);
        var multiSortRegistry = CreateGroupMultiSortRegistry(_db.SharesGroupItemCounts);
        var sortClauses = multiSortRegistry.Normalize(findFilter?.Sorts);
        var primarySort = sortClauses.FirstOrDefault();
        var hasExplicitSort = sortClauses.Count > 0 || !string.IsNullOrWhiteSpace(findFilter?.Sort);
        var sort = primarySort?.Key ?? findFilter?.Sort ?? "name";
        var desc = primarySort?.Direction == Core.Enums.SortDirection.Desc
            || (primarySort is null && findFilter?.Direction == Core.Enums.SortDirection.Desc);
        query = sortClauses.Count > 1
            ? ApplyGroupMultiSort(query, sortClauses, multiSortRegistry)
            : FilterHelpers.TryParseCustomFieldSort(sort, out _, out _)
            ? query.ApplyCustomFieldSort(_db, CustomFieldEntityTypes.Group, sort, desc)
            : sort switch
            {
            "name" => desc ? query.OrderByDescending(g => NaturalSort.Key(g.Name)).ThenByDescending(g => g.Id) : query.OrderBy(g => NaturalSort.Key(g.Name)).ThenBy(g => g.Id),
            "sort_order" or "sortOrder" => desc
                ? query.OrderByDescending(g => g.SortOrder).ThenByDescending(g => NaturalSort.Key(g.Name)).ThenByDescending(g => g.Id)
                : query.OrderBy(g => g.SortOrder).ThenBy(g => NaturalSort.Key(g.Name)).ThenBy(g => g.Id),
            "date" => ApplyGroupDateSort(query, desc),
            "rating" => EngagementQueryHelpers.ApplyRatingSort(_db, query, EngagementQueryHelpers.CurrentUserId(_db), RatingHostType.Group, desc),
            "last_rated_at" => EngagementQueryHelpers.ApplyLastRatedSort(_db, query, RatingHostType.Group, desc),
            "favorited_at" => EngagementQueryHelpers.ApplyLastFavoritedSort(_db, query, AffinityHostType.Group, desc),
            "created_at" => desc ? query.OrderByDescending(g => g.CreatedAt).ThenByDescending(g => g.Id) : query.OrderBy(g => g.CreatedAt).ThenBy(g => g.Id),
            "updated_at" or "updatedAt" => desc ? query.OrderByDescending(g => g.UpdatedAt).ThenByDescending(g => g.Id) : query.OrderBy(g => g.UpdatedAt).ThenBy(g => g.Id),
            "item_count" => ApplyGroupIntSort(query, g => g.GroupItems.Count, desc),
            "video_count" => ApplyGroupIntSort(query, g => g.GroupItems.Where(item => item.VideoId != null).Select(item => item.VideoId).Distinct().Count(), desc),
            "image_count" => ApplyGroupIntSort(query, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Image), desc),
            "audio_count" => ApplyGroupIntSort(query, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Audio), desc),
            "text_count" => ApplyGroupIntSort(query, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Text), desc),
            "gallery_count" => ApplyGroupIntSort(query, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Gallery), desc),
            "performer_count" or "performer_item_count" => ApplyGroupIntSort(query, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Performer), desc),
            "studio_count" or "studio_item_count" => ApplyGroupIntSort(query, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Studio), desc),
            "tag_item_count" => ApplyGroupIntSort(query, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Tag), desc),
            "tag_count" => ApplyGroupIntSort(query, g => g.GroupTags.Count, desc),
            "face_count" => ApplyGroupIntSort(query, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Face), desc),
            "segment_count" => ApplyGroupIntSort(query, g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Segment), desc),
            "subgroup_count" => ApplyGroupIntSort(query, g => g.SubGroupRelations.Count, desc),
            "containing_group_count" => ApplyGroupIntSort(query, g => g.ContainingGroupRelations.Count, desc),
            "cached_item_count" => ApplyGroupIntSort(query, SharedItemCountKey(_db.SharesGroupItemCounts), desc),
            "last_resolved_at" => desc ? query.OrderByDescending(g => g.LastResolvedAt ?? DateTime.MinValue).ThenByDescending(g => g.Id) : query.OrderBy(g => g.LastResolvedAt ?? DateTime.MaxValue).ThenBy(g => g.Id),
            "query_source_key" => desc ? query.OrderByDescending(g => NaturalSort.Key(g.QuerySourceKey ?? string.Empty)).ThenByDescending(g => g.Id) : query.OrderBy(g => NaturalSort.Key(g.QuerySourceKey ?? string.Empty)).ThenBy(g => g.Id),
            "show_in_video_lists" => desc ? query.OrderByDescending(g => g.ShowInVideoLists).ThenByDescending(g => g.Id) : query.OrderBy(g => g.ShowInVideoLists).ThenBy(g => g.Id),
            "aliases" => desc ? query.OrderByDescending(g => NaturalSort.Key(g.Aliases ?? g.Name)).ThenByDescending(g => g.Id) : query.OrderBy(g => NaturalSort.Key(g.Aliases ?? g.Name)).ThenBy(g => g.Id),
            "random" => SeededRandomOrdering.OrderBy(query, findFilter?.Seed, g => g.Id, desc),
            _ => desc ? query.OrderByDescending(g => g.UpdatedAt).ThenByDescending(g => g.Id) : query.OrderBy(g => g.UpdatedAt).ThenBy(g => g.Id),
            };
        if (!hasExplicitSort || FullTextSearchHelpers.IsRelevanceSort(sort))
            query = NameMatchOrdering.Apply(query, findFilter?.Q,
                group => group.Name,
                aliasTextSelector: group => group.Aliases);
        var page = findFilter?.Page ?? 1;
        var perPage = findFilter?.PerPage ?? 25;
        if (perPage <= 0)
        {
            return (Array.Empty<Group>(), totalCount);
        }

        var pagedIds = await query
            .Skip((page - 1) * perPage)
            .Take(perPage)
            .Select(g => g.Id)
            .ToListAsync(ct);

        if (pagedIds.Count == 0)
        {
            return (Array.Empty<Group>(), totalCount);
        }

        var items = await _db.Groups
            .Include(g => g.Studio)
            .Include(g => g.Urls)
            .Include(g => g.GroupTags).ThenInclude(gt => gt.Tag).ThenInclude(tag => tag!.TagGroup)
            .Include(g => g.GroupItems)
            .Include(g => g.SubGroupRelations)
            .Include(g => g.ContainingGroupRelations)
            .AsSplitQuery()
            .Where(g => pagedIds.Contains(g.Id))
            .AsNoTracking()
            .ToListAsync(ct);

        var orderMap = pagedIds.Select((id, index) => (id, index)).ToDictionary(item => item.id, item => item.index);
        items = items.OrderBy(group => orderMap.GetValueOrDefault(group.Id, int.MaxValue)).ToList();
        return (items, totalCount);
    }

    private static GroupKind? ParseGroupKind(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)) return null;
        return value.Trim().ToLowerInvariant() switch
        {
            "static" => GroupKind.Static,
            "dynamic" => GroupKind.Dynamic,
            _ => Enum.TryParse<GroupKind>(value, ignoreCase: true, out var parsed) ? parsed : null,
        };
    }

    // Undated groups count as the oldest. The key is the one IX_groups_Date_undated_first covers, so the
    // first page reads the index instead of sorting every group.
    internal static IQueryable<Group> ApplyGroupDateSort(IQueryable<Group> query, bool desc)
    {
        var ordered = query.OrderByDate(g => g.Date, desc);
        return desc ? ordered.ThenByDescending(g => g.Id) : ordered.ThenBy(g => g.Id);
    }

    // Every single-sort key but random; each clause orders by the same value its single sort uses.
    internal static CompoundSortRegistry<Group> CreateGroupMultiSortRegistry(bool sharesItemCounts = true)
        => new(new Dictionary<string, Action<CompoundSortQuery<Group>, bool>>(StringComparer.OrdinalIgnoreCase)
        {
            ["sort_order"] = (compound, desc) => compound.Append(g => g.SortOrder, desc),
            ["name"] = (compound, desc) => compound.Append(g => g.Name, desc),
            ["date"] = (compound, desc) => compound.Append(UndatedOldestOrdering.Key<Group>(g => g.Date), desc),
            ["rating"] = (compound, desc) => compound.AppendRating(desc),
            ["last_rated_at"] = (compound, desc) => compound.AppendLastRated(desc),
            ["favorited_at"] = (compound, desc) => compound.AppendLastFavorited(desc),
            ["created_at"] = (compound, desc) => compound.Append(g => g.CreatedAt, desc),
            ["updated_at"] = (compound, desc) => compound.Append(g => g.UpdatedAt, desc),
            ["item_count"] = (compound, desc) => compound.Append(g => g.GroupItems.Count, desc),
            ["video_count"] = (compound, desc) => compound.Append(g => g.GroupItems.Where(item => item.VideoId != null).Select(item => item.VideoId).Distinct().Count(), desc),
            ["image_count"] = (compound, desc) => compound.Append(g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Image), desc),
            ["audio_count"] = (compound, desc) => compound.Append(g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Audio), desc),
            ["text_count"] = (compound, desc) => compound.Append(g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Text), desc),
            ["gallery_count"] = (compound, desc) => compound.Append(g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Gallery), desc),
            ["performer_count"] = (compound, desc) => compound.Append(g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Performer), desc),
            ["studio_count"] = (compound, desc) => compound.Append(g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Studio), desc),
            ["tag_item_count"] = (compound, desc) => compound.Append(g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Tag), desc),
            ["tag_count"] = (compound, desc) => compound.Append(g => g.GroupTags.Count, desc),
            ["face_count"] = (compound, desc) => compound.Append(g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Face), desc),
            ["segment_count"] = (compound, desc) => compound.Append(g => g.GroupItems.Count(item => item.Kind == GroupItemKind.Segment), desc),
            ["subgroup_count"] = (compound, desc) => compound.Append(g => g.SubGroupRelations.Count, desc),
            ["containing_group_count"] = (compound, desc) => compound.Append(g => g.ContainingGroupRelations.Count, desc),
            ["cached_item_count"] = (compound, desc) => compound.Append(SharedItemCountKey(sharesItemCounts), desc),
            ["last_resolved_at"] = (compound, desc) => compound.Append(g => g.LastResolvedAt ?? (desc ? DateTime.MinValue : DateTime.MaxValue), desc),
            ["query_source_key"] = (compound, desc) => compound.Append(g => g.QuerySourceKey ?? string.Empty, desc),
            ["show_in_video_lists"] = (compound, desc) => compound.Append(g => g.ShowInVideoLists, desc),
            ["aliases"] = (compound, desc) => compound.Append(g => g.Aliases ?? g.Name, desc),
        });

    private IQueryable<Group> ApplyGroupMultiSort(IQueryable<Group> query, IReadOnlyList<SortClause> clauses, CompoundSortRegistry<Group> registry)
    {
        var compound = CompoundSortQuery<Group>.Create(
            _db, query, EngagementQueryHelpers.CurrentUserId(_db), AffinityHostType.Group, RatingHostType.Group,
            includeAffinity: clauses.Any(clause => clause.Key.Equals("favorited_at", StringComparison.OrdinalIgnoreCase)),
            includeRating: clauses.Any(EngagementQueryHelpers.RequiresRating));
        registry.Apply(compound, clauses);

        return compound.Finish(g => g.Id, clauses[0].Direction == Core.Enums.SortDirection.Desc);
    }

    // Groups without a shared count sort as 0. So do all groups for a user the stored counts may not be shown to.
    private static System.Linq.Expressions.Expression<Func<Group, int>> SharedItemCountKey(bool sharesItemCounts)
        => sharesItemCounts ? g => g.CachedItemCount ?? 0 : g => 0;

    private static IQueryable<Group> ApplyGroupIntSort(IQueryable<Group> query, System.Linq.Expressions.Expression<Func<Group, int>> selector, bool desc)
        => desc
            ? query.OrderByDescending(selector).ThenByDescending(group => group.Id)
            : query.OrderBy(selector).ThenBy(group => group.Id);

    private static IQueryable<Group> ApplyAllowedHostTypesCriterion(IQueryable<Group> query, StringCriterion? criterion)
    {
        if (criterion?.Modifier is not (CriterionModifier.MatchesRegex or CriterionModifier.NotMatchesRegex))
            return FilterHelpers.ApplyStringCollection(query, criterion, group => group.AllowedHostTypes);

        var matchingHostTypes = new Group().AllowedHostTypes
            .Where(hostType => Regex.IsMatch(hostType, criterion.Value, RegexOptions.IgnoreCase))
            .ToArray();
        if (matchingHostTypes.Length == 0)
            return criterion.Modifier == CriterionModifier.MatchesRegex ? query.Where(_ => false) : query;

        var groupParam = Expression.Parameter(typeof(Group), "group");
        var allowedHostTypes = Expression.Property(groupParam, nameof(Group.AllowedHostTypes));
        var containsMethod = typeof(Enumerable).GetMethods()
            .Single(method => method.Name == nameof(Enumerable.Contains) && method.GetParameters().Length == 2)
            .MakeGenericMethod(typeof(string));
        Expression? anyMatch = null;
        foreach (var hostType in matchingHostTypes)
        {
            var contains = Expression.Call(containsMethod, allowedHostTypes, Expression.Constant(hostType));
            anyMatch = anyMatch == null ? contains : Expression.OrElse(anyMatch, contains);
        }

        var predicate = criterion.Modifier == CriterionModifier.MatchesRegex ? anyMatch! : Expression.Not(anyMatch!);
        return query.Where(Expression.Lambda<Func<Group, bool>>(predicate, groupParam));
    }
}

public class SavedFilterRepository : ISavedFilterRepository
{
    private readonly CoveContext _db;
    public SavedFilterRepository(CoveContext db) => _db = db;

    public async Task<SavedFilter?> GetByIdAsync(int id, CancellationToken ct = default) => await _db.SavedFilters.FindAsync([id], ct);
    public async Task<IReadOnlyList<SavedFilter>> GetAllAsync(CancellationToken ct = default) => await _db.SavedFilters.AsNoTracking().ToListAsync(ct);
    public async Task<IReadOnlyList<SavedFilter>> GetByModeAsync(string mode, CancellationToken ct = default)
        => await _db.SavedFilters.Where(f => f.Mode == mode).AsNoTracking().ToListAsync(ct);

    public async Task<IReadOnlyList<SavedFilter>> GetAllForUserAsync(int? userId, CancellationToken ct = default)
        => await _db.SavedFilters.Where(f => f.UserId == userId).AsNoTracking().ToListAsync(ct);
    public async Task<IReadOnlyList<SavedFilter>> GetByModeForUserAsync(string mode, int? userId, CancellationToken ct = default)
        => await _db.SavedFilters.Where(f => f.Mode == mode && f.UserId == userId).AsNoTracking().ToListAsync(ct);

    public async Task<SavedFilter> AddAsync(SavedFilter entity, CancellationToken ct = default)
    {
        _db.SavedFilters.Add(entity);
        await _db.SaveChangesAsync(ct);
        return entity;
    }

    public async Task UpdateAsync(SavedFilter entity, CancellationToken ct = default) { _db.SavedFilters.Update(entity); await _db.SaveChangesAsync(ct); }
    public async Task DeleteAsync(int id, CancellationToken ct = default)
    {
        var entity = await _db.SavedFilters.FindAsync([id], ct);
        if (entity != null) { _db.SavedFilters.Remove(entity); await _db.SaveChangesAsync(ct); }
    }
    public async Task<int> CountAsync(CancellationToken ct = default) => await _db.SavedFilters.CountAsync(ct);
}
