using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Repositories;

public static class EngagementQueryHelpers
{
    public static int? CurrentUserId(CoveContext db) => db.CurrentPrincipalForReadOptimization?.UserId;

    public static bool RequiresRating(SortClause clause) =>
        clause.Key.Equals("rating", StringComparison.OrdinalIgnoreCase) ||
        clause.Key.Equals("last_rated_at", StringComparison.OrdinalIgnoreCase);

    /// <summary>The ids among <paramref name="hostIds"/> that the current user has favorited.</summary>
    public static async Task<HashSet<int>> GetFavoriteHostIdsAsync(CoveContext db, AffinityHostType hostType, IEnumerable<int> hostIds, CancellationToken cancellationToken = default)
    {
        if (CurrentUserId(db) is not int userId)
            return [];

        var ids = hostIds.Distinct().ToArray();
        if (ids.Length == 0)
            return [];

        var favoriteIds = await db.UserEntityAffinities
            .AsNoTracking()
            .Where(affinity => affinity.UserId == userId
                && affinity.HostType == hostType
                && affinity.IsFavorite
                && ids.Contains(affinity.HostId))
            .Select(affinity => affinity.HostId)
            .ToListAsync(cancellationToken);
        return favoriteIds.ToHashSet();
    }

    /// <summary>Every performer, tag, and studio the current user has favorited, for mapping catalog DTOs.</summary>
    public static async Task<CatalogFavorites> GetCatalogFavoritesAsync(CoveContext db, CancellationToken cancellationToken = default)
    {
        if (CurrentUserId(db) is not int userId)
            return CatalogFavorites.None;

        var favorites = await db.UserEntityAffinities
            .AsNoTracking()
            .Where(affinity => affinity.UserId == userId
                && affinity.IsFavorite
                && (affinity.HostType == AffinityHostType.Performer
                    || affinity.HostType == AffinityHostType.Tag
                    || affinity.HostType == AffinityHostType.Studio))
            .Select(affinity => new { affinity.HostType, affinity.HostId })
            .ToListAsync(cancellationToken);
        HashSet<int> IdsOf(AffinityHostType hostType)
            => favorites.Where(favorite => favorite.HostType == hostType).Select(favorite => favorite.HostId).ToHashSet();
        return new CatalogFavorites(IdsOf(AffinityHostType.Performer), IdsOf(AffinityHostType.Tag), IdsOf(AffinityHostType.Studio));
    }

    public static async Task<bool> IsFavoriteAsync(CoveContext db, AffinityHostType hostType, int hostId, CancellationToken cancellationToken = default)
        => (await GetFavoriteHostIdsAsync(db, hostType, [hostId], cancellationToken)).Contains(hostId);

    /// <summary>Ids of the entities the given user has favorited, as a subquery usable inside other filters.</summary>
    public static IQueryable<int> FavoriteHostIds(CoveContext db, int? userId, AffinityHostType hostType)
        => userId is int selectedUserId
            ? db.UserEntityAffinities
                .Where(affinity => affinity.UserId == selectedUserId && affinity.HostType == hostType && affinity.IsFavorite)
                .Select(affinity => affinity.HostId)
            : db.UserEntityAffinities.Where(_ => false).Select(affinity => affinity.HostId);

    public static IQueryable<T> ApplyRatingMinimum<T>(CoveContext db, IQueryable<T> query, int? userId, RatingHostType hostType, int minRating)
        where T : class
    {
        if (userId is not int selectedUserId)
            return query.Where(_ => false);

        return query.Where(entity => db.Ratings.Any(rating =>
            rating.UserId == selectedUserId &&
            rating.HostType == hostType &&
            rating.HostId == EF.Property<int>(entity, "Id") &&
            rating.Aspect == "overall" &&
            rating.Value >= minRating));
    }

    public static IQueryable<T> ApplyRatingCriterion<T>(CoveContext db, IQueryable<T> query, int? userId, RatingHostType hostType, IntCriterion? criterion)
        where T : class
    {
        if (criterion == null)
            return query;

        // "Is rated" / "is not rated" for the current user. A rating is stored per-user in the ratings
        // table, and the value projection below returns 0 for an unrated entity — so null-ness cannot be
        // expressed as an int comparison (and ApplyInt has no IsNull/NotNull case, which is why these
        // modifiers previously matched everything). Resolve them here against the existence of a rating row.
        if (criterion.Modifier is CriterionModifier.IsNull or CriterionModifier.NotNull)
        {
            // No signed-in user → nobody has a rating: "not rated" (IsNull) matches all, "rated" matches none.
            if (userId is not int uid)
                return criterion.Modifier == CriterionModifier.IsNull ? query : query.Where(_ => false);

            return criterion.Modifier == CriterionModifier.NotNull
                ? query.Where(entity => db.Ratings.Any(rating =>
                    rating.UserId == uid &&
                    rating.HostType == hostType &&
                    rating.HostId == EF.Property<int>(entity, "Id") &&
                    rating.Aspect == "overall"))
                : query.Where(entity => !db.Ratings.Any(rating =>
                    rating.UserId == uid &&
                    rating.HostType == hostType &&
                    rating.HostId == EF.Property<int>(entity, "Id") &&
                    rating.Aspect == "overall"));
        }

        if (userId is not int selectedUserId)
            return FilterHelpers.ApplyInt(query, criterion, _ => 0);

        return FilterHelpers.ApplyInt(query, criterion, entity =>
            db.Ratings
                .Where(rating =>
                    rating.UserId == selectedUserId &&
                    rating.HostType == hostType &&
                    rating.HostId == EF.Property<int>(entity, "Id") &&
                    rating.Aspect == "overall")
                .Select(rating => rating.Value)
                .FirstOrDefault());
    }

    public static IQueryable<T> ApplyAffinityIntCriterion<T>(CoveContext db, IQueryable<T> query, int? userId, AffinityHostType hostType, string propertyName, IntCriterion? criterion)
        where T : class
    {
        if (criterion == null)
            return query;

        if (userId is not int selectedUserId)
            return FilterHelpers.ApplyInt(query, criterion, _ => 0);

        return FilterHelpers.ApplyInt(query, criterion, entity =>
            db.UserEntityAffinities
                .Where(affinity =>
                    affinity.UserId == selectedUserId &&
                    affinity.HostType == hostType &&
                    affinity.HostId == EF.Property<int>(entity, "Id"))
                .Select(affinity => EF.Property<int>(affinity, propertyName))
                .FirstOrDefault());
    }

    public static IQueryable<T> ApplyFavoriteCriterion<T>(CoveContext db, IQueryable<T> query, int? userId, AffinityHostType hostType, BoolCriterion? criterion)
        where T : class
    {
        if (criterion == null)
            return query;

        if (userId is not int selectedUserId)
            return criterion.Value ? query.Where(_ => false) : query;

        return criterion.Value
            ? query.Where(entity => db.UserEntityAffinities.Any(affinity =>
                affinity.UserId == selectedUserId &&
                affinity.HostType == hostType &&
                affinity.HostId == EF.Property<int>(entity, "Id") &&
                affinity.IsFavorite))
            : query.Where(entity => !db.UserEntityAffinities.Any(affinity =>
                affinity.UserId == selectedUserId &&
                affinity.HostType == hostType &&
                affinity.HostId == EF.Property<int>(entity, "Id") &&
                affinity.IsFavorite));
    }

    /// <summary>
    /// Keeps the items the current user has saved for later, or the ones they have not. Without a user account
    /// nothing is saved.
    /// </summary>
    public static IQueryable<T> ApplySaveForLaterCriterion<T>(CoveContext db, IQueryable<T> query, int? userId, AffinityHostType hostType, BoolCriterion? criterion)
        where T : class
    {
        if (criterion == null)
            return query;

        if (userId is not int selectedUserId)
            return criterion.Value ? query.Where(_ => false) : query;

        var saved = DynamicGroupSourceQueries.SaveForLater(db, selectedUserId).Where(bookmark => bookmark.HostType == hostType);
        return criterion.Value
            ? query.Where(entity => saved.Any(bookmark => bookmark.HostId == EF.Property<int>(entity, "Id")))
            : query.Where(entity => !saved.Any(bookmark => bookmark.HostId == EF.Property<int>(entity, "Id")));
    }

    public static IQueryable<T> ApplyAffinityDoubleAsIntCriterion<T>(CoveContext db, IQueryable<T> query, int? userId, AffinityHostType hostType, string propertyName, IntCriterion? criterion)
        where T : class
    {
        if (criterion == null)
            return query;

        if (userId is not int selectedUserId)
            return FilterHelpers.ApplyInt(query, criterion, _ => 0);

        return FilterHelpers.ApplyInt(query, criterion, entity =>
            db.UserEntityAffinities
                .Where(affinity =>
                    affinity.UserId == selectedUserId &&
                    affinity.HostType == hostType &&
                    affinity.HostId == EF.Property<int>(entity, "Id"))
                .Select(affinity => (int)EF.Property<double>(affinity, propertyName))
                .FirstOrDefault());
    }

    public static IQueryable<T> ApplyLikedAtCriterion<T>(CoveContext db, IQueryable<T> query, InteractionHostType hostType, TimestampCriterion? criterion)
        where T : BaseEntity
        => ApplyLikedAtCriterion(db, query, criterion, likes =>
            likes.Where(item => item.HostType == hostType).Select(item => item.HostId));

    public static IQueryable<T> ApplyLikedAtCriterion<T>(CoveContext db, IQueryable<T> query,
        TimestampCriterion? criterion, Func<IQueryable<Interaction>, IQueryable<int>> attributedIds)
        where T : BaseEntity
    {
        if (criterion == null)
            return query;

        var userId = CurrentUserId(db);
        var likes = db.Interactions.Where(item => item.UserId == userId && item.Kind == InteractionKind.LikeCount);
        if (criterion.Modifier is not (CriterionModifier.IsNull or CriterionModifier.NotNull))
        {
            criterion = RelativeDateEvaluation.Resolve(criterion);
            if (!FilterHelpers.TryParseTimestamp(criterion.Value, out var first))
                return query;
            var second = FilterHelpers.TryParseTimestamp(criterion.Value2, out var parsed) ? parsed : first;
            var (lower, upper) = first <= second ? (first, second) : (second, first);
            likes = criterion.Modifier switch
            {
                CriterionModifier.Equals or CriterionModifier.NotEquals => likes.Where(item => item.At == first),
                CriterionModifier.GreaterThan => likes.Where(item => item.At > first),
                CriterionModifier.LessThan => likes.Where(item => item.At < first),
                CriterionModifier.Between or CriterionModifier.NotBetween => likes.Where(item => item.At >= lower && item.At <= upper),
                _ => null,
            };
            if (likes == null)
                return query;
        }

        // Test membership after attribution so multiple likes cannot duplicate an entity.
        var ids = attributedIds(likes);
        return criterion.Modifier is CriterionModifier.NotEquals or CriterionModifier.NotBetween or CriterionModifier.IsNull
            ? query.Where(entity => !ids.Contains(entity.Id))
            : query.Where(entity => ids.Contains(entity.Id));
    }

    public static IQueryable<T> ApplyLastRatedCriterion<T>(CoveContext db, IQueryable<T> query, RatingHostType hostType, TimestampCriterion? criterion)
        where T : BaseEntity
    {
        if (criterion == null) return query;
        var userId = CurrentUserId(db);
        return FilterHelpers.ApplyNullableTimestamp(query, criterion, entity =>
            db.Ratings.Where(r => r.UserId == userId && r.HostType == hostType && r.HostId == entity.Id && r.Aspect == "overall")
                .Select(r => (DateTime?)r.UpdatedAt).FirstOrDefault());
    }

    public static IQueryable<T> ApplyLastFavoritedSort<T>(CoveContext db, IQueryable<T> query, AffinityHostType hostType, bool descending)
        where T : BaseEntity
    {
        var sort = CompoundSortQuery<T>.Create(db, query, CurrentUserId(db), hostType, null, includeAffinity: true, includeRating: false);
        sort.AppendLastFavorited(descending);
        return sort.Finish(entity => entity.Id, descending);
    }

    public static IQueryable<T> ApplyLastRatedSort<T>(CoveContext db, IQueryable<T> query, RatingHostType hostType, bool descending)
        where T : BaseEntity
    {
        var sort = CompoundSortQuery<T>.Create(db, query, CurrentUserId(db), null, hostType, includeAffinity: false, includeRating: true);
        sort.AppendLastRated(descending);
        return sort.Finish(entity => entity.Id, descending);
    }

    public static IQueryable<T> ApplyAffinityTimestampCriterion<T>(CoveContext db, IQueryable<T> query, int? userId, AffinityHostType hostType, string propertyName, TimestampCriterion? criterion)
        where T : class
    {
        if (criterion == null)
            return query;

        if (userId is not int selectedUserId)
            return FilterHelpers.ApplyNullableTimestamp(query, criterion, _ => null);

        return FilterHelpers.ApplyNullableTimestamp(query, criterion, entity =>
            db.UserEntityAffinities
                .Where(affinity =>
                    affinity.UserId == selectedUserId &&
                    affinity.HostType == hostType &&
                    affinity.HostId == EF.Property<int>(entity, "Id"))
                .Select(affinity => EF.Property<DateTime?>(affinity, propertyName))
                .FirstOrDefault());
    }

    // Sorts an unrated item below a rating of 0, so the order does not depend on where the database
    // puts NULLs: PostgreSQL puts them last when ascending and first when descending.
    internal const int UnratedSortValue = -1;

    public static IQueryable<T> ApplyRatingSort<T>(CoveContext db, IQueryable<T> query, int? userId, RatingHostType hostType, bool desc)
        where T : class
    {
        if (userId is not int selectedUserId)
            return desc
                ? query.OrderByDescending(entity => EF.Property<int>(entity, "Id"))
                : query.OrderBy(entity => EF.Property<int>(entity, "Id"));

        var sortQuery = query.Select(entity => new
        {
            Entity = entity,
            Rating = db.Ratings
                .Where(rating =>
                    rating.UserId == selectedUserId &&
                    rating.HostType == hostType &&
                    rating.HostId == EF.Property<int>(entity, "Id") &&
                    rating.Aspect == "overall")
                .Select(rating => (int?)rating.Value)
                .FirstOrDefault(),
        });

        return desc
            ? sortQuery.OrderBy(item => item.Rating == null || item.Rating <= 0 ? 1 : 0).ThenByDescending(item => item.Rating ?? UnratedSortValue).ThenByDescending(item => EF.Property<int>(item.Entity, "Id")).Select(item => item.Entity)
            : sortQuery.OrderBy(item => item.Rating == null || item.Rating <= 0 ? 0 : 1).ThenBy(item => item.Rating ?? UnratedSortValue).ThenBy(item => EF.Property<int>(item.Entity, "Id")).Select(item => item.Entity);
    }

    public static IQueryable<T> ApplyAffinityIntSort<T>(CoveContext db, IQueryable<T> query, int? userId, AffinityHostType hostType, string propertyName, bool desc)
        where T : class
    {
        if (userId is not int selectedUserId)
            return desc
                ? query.OrderByDescending(entity => EF.Property<int>(entity, "Id"))
                : query.OrderBy(entity => EF.Property<int>(entity, "Id"));

        return CompoundSortOrdering.Append(
            query,
            ordered: null,
            entity => db.UserEntityAffinities
                .Where(affinity =>
                    affinity.UserId == selectedUserId &&
                    affinity.HostType == hostType &&
                    affinity.HostId == EF.Property<int>(entity, "Id"))
                .Select(affinity => EF.Property<int>(affinity, propertyName))
                .FirstOrDefault(),
            desc)
            .ThenByDirection(entity => EF.Property<int>(entity, "Id"), desc);
    }

    public static IQueryable<T> ApplyAffinityDoubleSort<T>(CoveContext db, IQueryable<T> query, int? userId, AffinityHostType hostType, string propertyName, bool desc)
        where T : class
    {
        if (userId is not int selectedUserId)
            return desc
                ? query.OrderByDescending(entity => EF.Property<int>(entity, "Id"))
                : query.OrderBy(entity => EF.Property<int>(entity, "Id"));

        return CompoundSortOrdering.Append(
            query,
            ordered: null,
            entity => db.UserEntityAffinities
                .Where(affinity =>
                    affinity.UserId == selectedUserId &&
                    affinity.HostType == hostType &&
                    affinity.HostId == EF.Property<int>(entity, "Id"))
                .Select(affinity => EF.Property<double>(affinity, propertyName))
                .FirstOrDefault(),
            desc)
            .ThenByDirection(entity => EF.Property<int>(entity, "Id"), desc);
    }

    public static IQueryable<T> ApplyAffinityTimestampSort<T>(CoveContext db, IQueryable<T> query, int? userId, AffinityHostType hostType, string propertyName, bool desc)
        where T : class
    {
        if (userId is not int selectedUserId)
            return desc
                ? query.OrderByDescending(entity => EF.Property<int>(entity, "Id"))
                : query.OrderBy(entity => EF.Property<int>(entity, "Id"));

        return CompoundSortOrdering.Append(
            query,
            ordered: null,
            entity => db.UserEntityAffinities
                .Where(affinity =>
                    affinity.UserId == selectedUserId &&
                    affinity.HostType == hostType &&
                    affinity.HostId == EF.Property<int>(entity, "Id"))
                .Select(affinity => EF.Property<DateTime?>(affinity, propertyName))
                .FirstOrDefault() ?? (desc ? DateTime.MinValue : DateTime.MaxValue),
            desc)
            .ThenByDirection(entity => EF.Property<int>(entity, "Id"), desc);
    }

    public static IQueryable<T> ApplyInteractionTimestampSort<T>(CoveContext db, IQueryable<T> query, int? userId, InteractionHostType hostType, InteractionKind kind, bool desc)
        where T : class
    {
        if (userId is not int selectedUserId)
            return desc
                ? query.OrderByDescending(entity => EF.Property<int>(entity, "Id"))
                : query.OrderBy(entity => EF.Property<int>(entity, "Id"));

        return CompoundSortOrdering.Append(
            query,
            ordered: null,
            entity => db.Interactions
                .Where(interaction =>
                    interaction.UserId == selectedUserId &&
                    interaction.HostType == hostType &&
                    interaction.HostId == EF.Property<int>(entity, "Id") &&
                    interaction.Kind == kind)
                .Select(interaction => (DateTime?)interaction.At)
                .Max() ?? (desc ? DateTime.MinValue : DateTime.MaxValue),
            desc)
            .ThenByDirection(entity => EF.Property<int>(entity, "Id"), desc);
    }

    private static IOrderedQueryable<T> ThenByDirection<T, TKey>(
        this IOrderedQueryable<T> query,
        System.Linq.Expressions.Expression<Func<T, TKey>> keySelector,
        bool desc)
        => desc ? query.ThenByDescending(keySelector) : query.ThenBy(keySelector);
}

/// <summary>The current user's favorite performers, tags, and studios.</summary>
public sealed record CatalogFavorites(IReadOnlySet<int> PerformerIds, IReadOnlySet<int> TagIds, IReadOnlySet<int> StudioIds)
{
    public static CatalogFavorites None { get; } = new(new HashSet<int>(), new HashSet<int>(), new HashSet<int>());

    public bool IsPerformer(int performerId) => PerformerIds.Contains(performerId);

    public bool IsTag(int tagId) => TagIds.Contains(tagId);

    public bool IsStudio(int studioId) => StudioIds.Contains(studioId);
}
