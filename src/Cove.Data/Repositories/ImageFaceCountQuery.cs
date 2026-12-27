using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using PermissionKeys = Cove.Core.Auth.Permissions;

namespace Cove.Data.Repositories;

/// <summary>Filters and sorts images by the number of different faces found in them.</summary>
/// <remarks>
/// The count is the one the image page shows on its Faces tab: a face counts once however often it was detected, and
/// a face that was merged into another does not count. All images are counted in one grouped subquery, which is
/// several times faster on a large library than counting the faces of each image in turn. Images without faces are
/// not in that subquery.
/// </remarks>
internal static class ImageFaceCountQuery
{
    public static IQueryable<HostCount> Counts(CoveContext db)
        => Appearances(db)
            .GroupBy(appearance => appearance.HostId)
            .Select(group => new HostCount
            {
                HostId = group.Key,
                Count = group.Select(appearance => appearance.FaceId).Distinct().Count(),
            });

    private static IQueryable<FaceAppearance> Appearances(CoveContext db)
        => db.FaceAppearances.Where(appearance =>
            appearance.HostType == FaceAppearanceHostType.Image && appearance.Face!.MergedIntoFaceId == null);

    public static IQueryable<Image> ApplyCriterion(CoveContext db, IQueryable<Image> query, IntCriterion? criterion)
    {
        if (criterion?.Modifier is not (CriterionModifier.Equals or CriterionModifier.NotEquals
            or CriterionModifier.GreaterThan or CriterionModifier.LessThan
            or CriterionModifier.Between or CriterionModifier.NotBetween))
        {
            return query;
        }

        // Without this permission every image would seem to have no faces.
        if (!db.CanCountFaces)
        {
            throw new ForbiddenException(
                "Filtering by face count requires permission to view faces.",
                PermissionKeys.FacesRead);
        }

        var value = criterion.Value;
        var value2 = criterion.Value2 ?? value;

        // "No faces" and "any face" need no counting. NOT IN over every image with a face is also only fast while
        // PostgreSQL expects those ids to fit in memory; beyond that it reads the whole list again for each image.
        var appearances = Appearances(db);
        if (criterion is { Modifier: CriterionModifier.Equals, Value: 0 } or { Modifier: CriterionModifier.LessThan, Value: 1 }
            || (criterion.Modifier == CriterionModifier.Between && value <= 0 && value2 == 0))
            return query.Where(image => !appearances.Any(appearance => appearance.HostId == image.Id));
        if (criterion is { Modifier: CriterionModifier.NotEquals or CriterionModifier.GreaterThan, Value: 0 })
            return query.Where(image => appearances.Any(appearance => appearance.HostId == image.Id));

        // When zero matches, the images without faces belong in the result, so exclude the counts that do not match.
        IntCriterion? excluded = criterion.Modifier switch
        {
            CriterionModifier.NotEquals => new() { Modifier = CriterionModifier.Equals, Value = value },
            CriterionModifier.GreaterThan when value < 0 => new() { Modifier = CriterionModifier.LessThan, Value = value + 1 },
            CriterionModifier.LessThan when value > 0 => new() { Modifier = CriterionModifier.GreaterThan, Value = value - 1 },
            CriterionModifier.Between when value <= 0 && value2 >= 0 => new() { Modifier = CriterionModifier.GreaterThan, Value = value2 },
            CriterionModifier.NotBetween when value > 0 || value2 < 0 => new() { Modifier = CriterionModifier.Between, Value = value, Value2 = value2 },
            _ => null,
        };

        var hostIds = FilterHelpers.ApplyInt(Counts(db), excluded ?? criterion, count => count.Count).Select(count => count.HostId);
        return excluded != null
            ? query.Where(image => !hostIds.Contains(image.Id))
            : query.Where(image => hostIds.Contains(image.Id));
    }
}
