using Cove.Core.Entities;
using Cove.Core.Interfaces;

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
        => FaceCountCriterionQuery.Apply(db, query, criterion, Appearances(db).Select(appearance => appearance.HostId), Counts(db));
}
