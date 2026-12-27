using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Services;

/// <summary>
/// What a reviewer sees of the saved suspicious-assignment findings. The face's own view, the list for a performer
/// and the filter of the faces list all read them here, so they always agree.
/// </summary>
internal static class SuspiciousFaceFindings
{
    public static IQueryable<Face> ActiveFaces(CoveContext db) => db.Faces.Where(f => !f.Ignored && f.MergedIntoFaceId == null);

    // Re-check the links on reads and decisions. A move, unlink or merge may have happened
    // since the worker last ran. Keep the same access boundary as the other evidence groups.
    public static IQueryable<FaceAssignmentFinding> Current(CoveContext db, int reviewerId)
    {
        var active = ActiveFaces(db);
        return db.Set<FaceAssignmentFinding>().Where(x => x.Active && !x.KeptBy.Any(u => u.Id == reviewerId)
            && db.Performers.Any(p => p.Id == x.PerformerId)
            && active.Any(f => f.Id == x.FaceId && f.PerformerId == x.PerformerId)
            && FaceAssignmentReview.ExistingAppearances(db).Any(a => a.Id == x.AppearanceId && a.FaceId == x.FaceId && a.HostId == x.HostId
                && a.HostType == x.HostType && a.GroupKey != null && a.GroupKey != ""
                && db.Embeddings.Any(e => e.Id == x.EmbeddingId && e.UpdatedAt == x.EmbeddingUpdatedAt
                    && e.HostType == EmbeddingHostType.Face && e.HostId == x.FaceId && e.SourceKey == a.SourceKey
                    && e.SourceRunId == a.SourceRunId && e.Meta != null && a.Payload != null
                    && e.Meta.RootElement.GetProperty("trackKey").GetString() == a.GroupKey
                    && e.Meta.RootElement.GetProperty("assetId").GetString() == a.Payload.RootElement.GetProperty("assetId").GetString())));
    }

    // A single appearance is suspicious because it matches another performer better. An alternative that the user
    // cannot see, or that no longer holds, is no reason; the appearance can still be weak on its own.
    public static IQueryable<FaceAssignmentFinding> WithAlternative(CoveContext db, IQueryable<FaceAssignmentFinding> findings)
    {
        var active = ActiveFaces(db);
        return findings.Where(x => x.OtherPerformerId != null && db.Performers.Any(p => p.Id == x.OtherPerformerId)
            && FaceAssignmentReview.ExistingAppearances(db).Any(a => a.Id == x.OtherAppearanceId
                && active.Any(f => f.Id == a.FaceId && f.PerformerId == x.OtherPerformerId)));
    }

    public static IQueryable<FaceAssignmentFinding> Suspicious(CoveContext db, int reviewerId)
    {
        var alternatives = WithAlternative(db, db.Set<FaceAssignmentFinding>());
        return Current(db, reviewerId).Where(x => alternatives.Any(o => o.Id == x.Id)
            || db.Set<FaceAssignmentSummary>().Any(s => s.FaceId == x.FaceId && s.PerformerId == x.PerformerId
                && (s.Concern == FaceAssignmentConcerns.WeakLink
                    || s.Concern == FaceAssignmentConcerns.Mixed && x.Similarity <= FaceAssignmentLimits.Suspicious)));
    }
}
