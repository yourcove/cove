using Cove.Core.Entities;
using Cove.Core.Interfaces;

namespace Cove.Data.Repositories;

/// <summary>Filters and sorts performers by the number of faces linked to them.</summary>
/// <remarks>
/// The count is the one the performer page shows on its Faces tab. A face that was merged into another keeps its
/// performer but does not count, and neither does a face that is only suggested to be the performer.
/// </remarks>
internal static class PerformerFaceCountQuery
{
    public static IQueryable<HostCount> Counts(CoveContext db)
        => LinkedFaces(db)
            .GroupBy(face => face.PerformerId!.Value)
            .Select(group => new HostCount { HostId = group.Key, Count = group.Count() });

    private static IQueryable<Face> LinkedFaces(CoveContext db)
        => db.Faces.Where(face => face.PerformerId != null && face.MergedIntoFaceId == null);

    public static IQueryable<Performer> ApplyCriterion(CoveContext db, IQueryable<Performer> query, IntCriterion? criterion)
        => FaceCountCriterionQuery.Apply(db, query, criterion, LinkedFaces(db).Select(face => face.PerformerId!.Value), Counts(db));
}
