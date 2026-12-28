using Cove.Core.Auth;
using Cove.Core.Interfaces;
using Microsoft.EntityFrameworkCore;
using PermissionKeys = Cove.Core.Auth.Permissions;

namespace Cove.Data.Repositories;

/// <summary>Filters items by their number of faces, whichever way that number is counted.</summary>
internal static class FaceCountCriterionQuery
{
    /// <param name="hostIds">The id of the item for each face that counts. Ids can repeat.</param>
    /// <param name="counts">The number of faces for each item that has any.</param>
    public static IQueryable<TEntity> Apply<TEntity>(
        CoveContext db,
        IQueryable<TEntity> query,
        IntCriterion? criterion,
        IQueryable<int> hostIds,
        IQueryable<HostCount> counts) where TEntity : class
    {
        if (criterion?.Modifier is not (CriterionModifier.Equals or CriterionModifier.NotEquals
            or CriterionModifier.GreaterThan or CriterionModifier.LessThan
            or CriterionModifier.Between or CriterionModifier.NotBetween))
        {
            return query;
        }

        // Without this permission every item would seem to have no faces.
        if (!db.CanCountFaces)
        {
            throw new ForbiddenException(
                "Filtering by face count requires permission to view faces.",
                PermissionKeys.FacesRead);
        }

        var value = criterion.Value;
        var value2 = criterion.Value2 ?? value;

        // "No faces" and "any face" need no counting. NOT IN over every item with a face is also only fast while
        // PostgreSQL expects those ids to fit in memory; beyond that it reads the whole list again for each item.
        if (criterion is { Modifier: CriterionModifier.Equals, Value: 0 } or { Modifier: CriterionModifier.LessThan, Value: 1 }
            || (criterion.Modifier == CriterionModifier.Between && value <= 0 && value2 == 0))
            return query.Where(item => !hostIds.Any(id => id == EF.Property<int>(item, "Id")));
        if (criterion is { Modifier: CriterionModifier.NotEquals or CriterionModifier.GreaterThan, Value: 0 })
            return query.Where(item => hostIds.Any(id => id == EF.Property<int>(item, "Id")));

        // When zero matches, the items without faces belong in the result, so exclude the counts that do not match.
        IntCriterion? excluded = criterion.Modifier switch
        {
            CriterionModifier.NotEquals => new() { Modifier = CriterionModifier.Equals, Value = value },
            CriterionModifier.GreaterThan when value < 0 => new() { Modifier = CriterionModifier.LessThan, Value = value + 1 },
            CriterionModifier.LessThan when value > 0 => new() { Modifier = CriterionModifier.GreaterThan, Value = value - 1 },
            CriterionModifier.Between when value <= 0 && value2 >= 0 => new() { Modifier = CriterionModifier.GreaterThan, Value = value2 },
            CriterionModifier.NotBetween when value > 0 || value2 < 0 => new() { Modifier = CriterionModifier.Between, Value = value, Value2 = value2 },
            _ => null,
        };

        var matchingIds = FilterHelpers.ApplyInt(counts, excluded ?? criterion, count => count.Count).Select(count => count.HostId);
        return excluded != null
            ? query.Where(item => !matchingIds.Contains(EF.Property<int>(item, "Id")))
            : query.Where(item => matchingIds.Contains(EF.Property<int>(item, "Id")));
    }
}
