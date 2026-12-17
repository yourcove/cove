using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Enums;
using Cove.Data.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Controllers;

public partial class FacesController
{
    public sealed record AssignmentEvidence(int Id, int FaceId, int PerformerId, string PerformerName,
        string HostType, int HostId, double? Seconds, int? DetectionId, int? OwnDetectionId,
        int OtherPerformerId, string OtherName, int? OtherDetectionId, int SupportingFiles);

    // Re-check the links on reads and decisions. A move, unlink or merge may have happened
    // since the worker last ran. Keep the same access boundary as the other evidence groups.
    private IQueryable<FaceAssignmentFinding> CurrentFindings(int reviewerId, int? performerId)
    {
        var appearances = FaceAssignmentReview.ExistingAppearances(db);
        var active = db.Faces.Where(f => !f.Ignored && f.MergedIntoFaceId == null);
        return db.Set<FaceAssignmentFinding>().Where(x =>
            (performerId == null || x.PerformerId == performerId) && !x.KeptBy.Any(u => u.Id == reviewerId)
            && db.Performers.Any(p => p.Id == x.PerformerId) && db.Performers.Any(p => p.Id == x.OtherPerformerId)
            && active.Any(f => f.Id == x.FaceId && f.PerformerId == x.PerformerId)
            && appearances.Any(a => a.Id == x.AppearanceId && a.FaceId == x.FaceId && a.HostId == x.HostId
                && a.HostType == x.HostType && a.GroupKey != null && a.GroupKey != ""
                && db.Embeddings.Any(e => e.Id == x.EmbeddingId && e.UpdatedAt == x.EmbeddingUpdatedAt
                    && e.HostType == EmbeddingHostType.Face && e.HostId == x.FaceId && e.SourceKey == a.SourceKey
                    && e.SourceRunId == a.SourceRunId && e.Meta != null && a.Payload != null
                    && e.Meta.RootElement.GetProperty("trackKey").GetString() == a.GroupKey
                    && e.Meta.RootElement.GetProperty("assetId").GetString() == a.Payload.RootElement.GetProperty("assetId").GetString()))
            && appearances.Any(a => a.Id == x.ComparisonId && active.Any(f => f.Id == a.FaceId && f.PerformerId == x.PerformerId))
            && appearances.Any(a => a.Id == x.OtherAppearanceId && active.Any(f => f.Id == a.FaceId && f.PerformerId == x.OtherPerformerId)));
    }

    [HttpGet("review/assignments")]
    [RequiresPermission(Permissions.FacesWrite, Permissions.PerformersRead)]
    [ResponseCache(NoStore = true)]
    public async Task<ActionResult<PaginatedResponse<AssignmentEvidence>>> GetAssignments(
        [FromQuery] int? performerId, [FromQuery] int page = 1, [FromQuery] int perPage = 10, CancellationToken ct = default)
    {
        if (ReviewEvidenceProvider() is null || principalAccessor?.Current?.UserId is not int reviewer)
            return Forbid();
        page = Math.Max(1, page);
        perPage = Math.Clamp(perPage, 0, 25);
        var query = CurrentFindings(reviewer, performerId);
        var count = await query.CountAsync(ct);
        if (perPage == 0 || (long)(page - 1) * perPage >= count)
            return Ok(new PaginatedResponse<AssignmentEvidence>([], count, page, perPage));

        var rows = await (from x in query
                          join a in db.FaceAppearances on x.AppearanceId equals a.Id
                          join p in db.Performers on x.PerformerId equals p.Id
                          join other in db.Performers on x.OtherPerformerId equals other.Id
                          orderby x.Margin descending, x.Id
                          select new { x.Id, x.PerformerId, p.Name, x.FaceId, x.AppearanceId, x.ComparisonId,
                              x.OtherAppearanceId, x.OtherPerformerId, OtherName = other.Name, x.SupportingFiles,
                              a.HostType, a.HostId, a.RepresentativeFrameSec })
            .Skip((page - 1) * perPage).Take(perPage).ToListAsync(ct);
        var ids = rows.SelectMany(x => new[] { x.AppearanceId, x.ComparisonId, x.OtherAppearanceId }).Distinct().ToArray();
        var crops = await db.FaceAppearances.Where(a => ids.Contains(a.Id))
            .Select(a => new
            {
                a.Id,
                Detection = db.VisibleDetections().Where(d => d.RefKind == "face" && d.RefId == a.FaceId
                    && d.HostId == a.HostId && (int)d.HostType == (int)a.HostType
                    && d.SourceRunId == a.SourceRunId && d.SourceKey == a.SourceKey
                    && (d.GroupKey == a.GroupKey || d.GroupKey!.StartsWith(a.GroupKey + ":span-")))
                    .OrderByDescending(d => d.Score).ThenBy(d => d.Id).Select(d => (int?)d.Id).FirstOrDefault(),
            }).ToDictionaryAsync(a => a.Id, a => a.Detection, ct);

        var items = rows.Select(x => new AssignmentEvidence(x.Id, x.FaceId, x.PerformerId, x.Name,
            x.HostType == FaceAppearanceHostType.Video ? "video" : "image", x.HostId, x.RepresentativeFrameSec,
            crops.GetValueOrDefault(x.AppearanceId), crops.GetValueOrDefault(x.ComparisonId),
            x.OtherPerformerId, x.OtherName, crops.GetValueOrDefault(x.OtherAppearanceId), x.SupportingFiles)).ToList();
        return Ok(new PaginatedResponse<AssignmentEvidence>(items, count, page, perPage));
    }

    [HttpPost("review/performer/{performerId:int}/assignments/{findingId:int}/keep")]
    [RequiresPermission(Permissions.FacesWrite, Permissions.PerformersRead)]
    public async Task<IActionResult> KeepAssignment(int performerId, int findingId, CancellationToken ct)
    {
        if (ReviewEvidenceProvider() is null || principalAccessor?.Current?.UserId is not int reviewer)
            return Forbid();
        var row = await CurrentFindings(reviewer, performerId).SingleOrDefaultAsync(x => x.Id == findingId, ct);
        if (row is null)
            return NotFound();
        row.KeptBy.Add(await db.Users.SingleAsync(u => u.Id == reviewer, ct));
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("{id:int}/assignments/{findingId:int}/move")]
    [RequiresPermission(Permissions.FacesWrite, Permissions.PerformersRead)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesWrite)]
    public async Task<ActionResult<FaceMoveAppearancesResultDto>> MoveAssignment(
        int id, int findingId, [FromQuery] bool unlink, CancellationToken ct)
    {
        if (ReviewEvidenceProvider() is null || principalAccessor?.Current?.UserId is not int reviewer)
            return Forbid();
        var row = await (from x in CurrentFindings(reviewer, null)
                         join a in db.FaceAppearances on x.AppearanceId equals a.Id
                         where x.Id == findingId && x.FaceId == id
                         select new { a.GroupKey, a.HostId, a.HostType, x.OtherPerformerId }).SingleOrDefaultAsync(ct);
        if (row is null)
            return NotFound();
        // The editor accepts a group key within a host, without a run ID. Never let a
        // repeated key select another run's track as well, even if it has no embedding.
        var keys = await db.FaceAppearances.Where(a => a.FaceId == id && a.HostId == row.HostId && a.HostType == row.HostType)
            .Select(a => a.GroupKey).ToListAsync(ct);
        if (string.IsNullOrWhiteSpace(row.GroupKey) || keys.Count(k => string.Equals(k, row.GroupKey, StringComparison.OrdinalIgnoreCase)) != 1)
            return Conflict(new { error = "This appearance cannot be separated safely. Review the source again." });
        var type = row.HostType == FaceAppearanceHostType.Video ? "video" : "image";
        return await MoveAppearances(id, new([new(type, row.HostId, [row.GroupKey!])], unlink ? null : row.OtherPerformerId), ct);
    }
}
