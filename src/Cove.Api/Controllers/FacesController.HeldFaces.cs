using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Controllers;

public partial class FacesController
{
    public sealed record HeldFaceReviewRow(HeldFace Evidence, string? Cover, string? MainCover);

    private IHeldFaceReview? HeldFaceProvider() => ReviewEvidenceProvider() is null
        ? null : serviceExchange?.GetAll<IHeldFaceReview>().FirstOrDefault();

    private IQueryable<Face> LinkedReviewFaces(int performerId) => db.Faces.AsNoTracking()
        .Where(f => f.PerformerId == performerId && !f.Ignored && f.MergedIntoFaceId == null
            && db.Performers.Any(p => p.Id == performerId));

    [HttpGet("review/performer/{performerId:int}/held")]
    [RequiresPermission(Permissions.FacesWrite, Permissions.PerformersRead)]
    [ResponseCache(NoStore = true)]
    public async Task<ActionResult<IReadOnlyList<HeldFaceReviewRow>>> HeldFaces(int performerId, CancellationToken ct)
    {
        if (HeldFaceProvider() is not { } provider)
            return Forbid();
        if (!await db.Performers.AnyAsync(p => p.Id == performerId, ct))
            return NotFound();
        var rows = await provider.InspectAsync(performerId, ct);
        var ids = rows.SelectMany(r => new[] { r.FaceId, r.MainFaceId ?? 0 }).Distinct().ToArray();
        var faces = await LinkedReviewFaces(performerId).Where(f => ids.Contains(f.Id)).ToDictionaryAsync(f => f.Id, ct);
        var fallback = await LoadFaceCoverFallbackUrlsAsync(faces.Values.ToArray(), ct);
        string? Cover(int id) => faces[id].CoverBlobId == null ? fallback.GetValueOrDefault(id)
            : EntityImageUrls.Face(ControllerContext.HttpContext, id, faces[id].UpdatedAt);
        return Ok(rows.Where(r => faces.ContainsKey(r.FaceId) && (r.MainFaceId == null || faces.ContainsKey(r.MainFaceId.Value)))
            .Select(r => new HeldFaceReviewRow(r, Cover(r.FaceId), r.MainFaceId is int main ? Cover(main) : null)).ToList());
    }

    [HttpPost("{id:int}/review/performer/{performerId:int}/merge-held/{mainFaceId:int}")]
    [RequiresPermission(Permissions.FacesWrite, Permissions.PerformersRead)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesWrite)]
    public async Task<IActionResult> MergeHeldFace(int id, int performerId, int mainFaceId, CancellationToken ct)
    {
        if (HeldFaceProvider() is not { } provider)
            return Forbid();
        if (await LinkedReviewFaces(performerId).CountAsync(f => f.Id == id || f.Id == mainFaceId, ct) != 2)
            return NotFound();
        if (!await provider.MergeAsync(performerId, id, mainFaceId, ct))
            return Conflict("The selected faces no longer meet the merge checks. Refresh the review.");
        return NoContent();
    }
}
