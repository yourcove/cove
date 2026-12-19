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
        int? OtherPerformerId, string? OtherName, int? OtherDetectionId, int SupportingFiles,
        string? Concern, int SampleCount, int FileCount, IReadOnlyList<AssignmentExample> Samples, string? AssignmentVersion);

    public sealed record AssignmentExample(int AppearanceId, int? DetectionId, float Similarity,
        string HostType, int HostId, double? Seconds, bool Flagged);

    // The card shows only the extremes. Whole-face confirmation must also cover the
    // tracks the reviewer did not see, including arrivals without searchable vectors.
    private async Task<Dictionary<int, string>> AssignmentVersions(int[] ids, CancellationToken ct)
    {
        if (ids.Length == 0)
            return [];
        var appearances = (await db.FaceAppearances.AsNoTracking().Where(a => ids.Contains(a.FaceId))
            .OrderBy(a => a.Id).Select(a => new { a.FaceId, a.Id, a.HostType, a.HostId, a.UpdatedAt })
            .ToListAsync(ct)).ToLookup(a => a.FaceId);
        var embeddings = (await db.Embeddings.AsNoTracking().Where(e => e.HostType == EmbeddingHostType.Face && ids.Contains(e.HostId))
            .OrderBy(e => e.Id).Select(e => new { e.HostId, e.Id, e.UpdatedAt }).ToListAsync(ct)).ToLookup(e => e.HostId);
        return ids.ToDictionary(id => id, id => Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(
            System.Text.Json.JsonSerializer.SerializeToUtf8Bytes(new { Tracks = appearances[id], Samples = embeddings[id] }))));
    }

    // Re-check the links on reads and decisions. A move, unlink or merge may have happened
    // since the worker last ran. Keep the same access boundary as the other evidence groups.
    private IQueryable<FaceAssignmentFinding> CurrentFindings(int reviewerId, int? performerId)
    {
        var appearances = FaceAssignmentReview.ExistingAppearances(db);
        var active = db.Faces.Where(f => !f.Ignored && f.MergedIntoFaceId == null);
        return db.Set<FaceAssignmentFinding>().Where(x =>
            (performerId == null || x.PerformerId == performerId) && !x.KeptBy.Any(u => u.Id == reviewerId)
            && db.Performers.Any(p => p.Id == x.PerformerId) && (x.OtherPerformerId == null || db.Performers.Any(p => p.Id == x.OtherPerformerId))
            && active.Any(f => f.Id == x.FaceId && f.PerformerId == x.PerformerId)
            && appearances.Any(a => a.Id == x.AppearanceId && a.FaceId == x.FaceId && a.HostId == x.HostId
                && a.HostType == x.HostType && a.GroupKey != null && a.GroupKey != ""
                && db.Embeddings.Any(e => e.Id == x.EmbeddingId && e.UpdatedAt == x.EmbeddingUpdatedAt
                    && e.HostType == EmbeddingHostType.Face && e.HostId == x.FaceId && e.SourceKey == a.SourceKey
                    && e.SourceRunId == a.SourceRunId && e.Meta != null && a.Payload != null
                    && e.Meta.RootElement.GetProperty("trackKey").GetString() == a.GroupKey
                    && e.Meta.RootElement.GetProperty("assetId").GetString() == a.Payload.RootElement.GetProperty("assetId").GetString()))
            && appearances.Any(a => a.Id == x.ComparisonId && active.Any(f => f.Id == a.FaceId && f.PerformerId == x.PerformerId))
            && (x.OtherAppearanceId == null || appearances.Any(a => a.Id == x.OtherAppearanceId
                && active.Any(f => f.Id == a.FaceId && f.PerformerId == x.OtherPerformerId)))
            && x.Samples.All(s => appearances.Any(a => a.Id == s.AppearanceId && a.FaceId == x.FaceId
                && a.GroupKey != null && a.GroupKey != "" && a.Payload != null
                && db.Embeddings.Any(e => e.Id == s.EmbeddingId && e.UpdatedAt == s.EmbeddingUpdatedAt
                    && e.HostType == EmbeddingHostType.Face && e.HostId == x.FaceId && e.SourceKey == a.SourceKey
                    && e.SourceRunId == a.SourceRunId && e.Meta != null
                    && e.Meta.RootElement.GetProperty("trackKey").GetString() == a.GroupKey
                    && e.Meta.RootElement.GetProperty("assetId").GetString() == a.Payload.RootElement.GetProperty("assetId").GetString()))));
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
        if (HttpContext?.RequestServices.GetService<FaceAssignmentReviewRunner>() is { } assignmentReview)
            await assignmentReview.EnsureCurrentAsync(db);
        var query = CurrentFindings(reviewer, performerId);
        var count = await query.CountAsync(ct);
        if (perPage == 0 || (long)(page - 1) * perPage >= count)
            return Ok(new PaginatedResponse<AssignmentEvidence>([], count, page, perPage));

        var rows = await (from x in query
                          join p in db.Performers on x.PerformerId equals p.Id
                          orderby x.Concern == "mixed" descending, x.Concern == "weakLink" descending, x.Margin descending, x.Id
                          select new { x, p.Name,
                              OtherName = db.Performers.Where(o => o.Id == x.OtherPerformerId).Select(o => o.Name).FirstOrDefault() })
            .AsNoTracking().Skip((page - 1) * perPage).Take(perPage).ToListAsync(ct);
        var versions = await AssignmentVersions(rows.Where(r => r.x.Concern != null)
            .Select(r => r.x.FaceId).Distinct().ToArray(), ct);
        var findingIds = rows.Select(r => r.x.Id).ToArray();
        var samples = (await db.Set<AssignmentSample>().AsNoTracking().Where(s => findingIds.Contains(s.FindingId))
            .OrderByDescending(s => s.Similarity).ThenByDescending(s => s.AppearanceId).ToListAsync(ct)).ToLookup(s => s.FindingId);
        var ids = rows.SelectMany(r => new[] { r.x.AppearanceId, r.x.ComparisonId, r.x.OtherAppearanceId ?? 0 }
            .Concat(samples[r.x.Id].Select(s => s.AppearanceId))).Distinct().ToArray();
        var crops = await FaceAssignmentReview.ExistingAppearances(db).Where(a => ids.Contains(a.Id))
            .Select(a => new
            {
                a.Id, a.HostType, a.HostId, a.RepresentativeFrameSec,
                Detection = db.VisibleDetections().Where(d => d.RefKind == "face" && d.RefId == a.FaceId
                    && d.HostId == a.HostId && (int)d.HostType == (int)a.HostType
                    && d.SourceRunId == a.SourceRunId && d.SourceKey == a.SourceKey
                    && (d.GroupKey == a.GroupKey || d.GroupKey!.StartsWith(a.GroupKey + ":span-")))
                    .OrderBy(d => Math.Abs((d.ObservedAtSec ?? 0) - (a.RepresentativeFrameSec ?? 0)))
                    .ThenByDescending(d => d.Score).ThenBy(d => d.Id).Select(d => (int?)d.Id).FirstOrDefault(),
            }).ToDictionaryAsync(a => a.Id, ct);

        List<AssignmentEvidence> items = [];
        foreach (var row in rows)
        {
            var x = row.x;
            if (!crops.TryGetValue(x.AppearanceId, out var a) || !crops.ContainsKey(x.ComparisonId)
                || samples[x.Id].Any(s => !crops.ContainsKey(s.AppearanceId)))
                continue;
            items.Add(new AssignmentEvidence(x.Id, x.FaceId, x.PerformerId, row.Name,
                a.HostType == FaceAppearanceHostType.Video ? "video" : "image", a.HostId, a.RepresentativeFrameSec,
                a.Detection, crops[x.ComparisonId].Detection, x.OtherPerformerId, row.OtherName,
                crops.GetValueOrDefault(x.OtherAppearanceId ?? 0)?.Detection, x.SupportingFiles,
                x.Concern, x.SampleCount, x.FileCount, samples[x.Id].Select(s =>
                {
                    var crop = crops[s.AppearanceId];
                    return new AssignmentExample(s.AppearanceId, crop.Detection, s.Similarity,
                        crop.HostType == FaceAppearanceHostType.Video ? "video" : "image", crop.HostId,
                        crop.RepresentativeFrameSec, s.AppearanceId == x.AppearanceId);
                }).ToList(), versions.GetValueOrDefault(x.FaceId)));
        }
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
        int id, int findingId, [FromQuery] bool unlink, CancellationToken ct, [FromQuery] int[]? appearanceIds = null)
    {
        if (ReviewEvidenceProvider() is null || principalAccessor?.Current?.UserId is not int reviewer)
            return Forbid();
        var row = await CurrentFindings(reviewer, null).Include(x => x.Samples)
            .SingleOrDefaultAsync(x => x.Id == findingId && x.FaceId == id, ct);
        if (row is null)
            return NotFound();
        var selected = appearanceIds?.Distinct().ToArray() ?? [];
        if (row.Concern == null && selected.Length == 0)
            selected = [row.AppearanceId];
        if (selected.Length == 0 || selected.Any(key => key != row.AppearanceId && !row.Samples.Any(s => s.AppearanceId == key))
            || (!unlink && (row.OtherPerformerId == null || selected.Length != 1 || selected[0] != row.AppearanceId)))
            return BadRequest(new { error = "Choose appearances from this review. A suggested performer applies only to the flagged track." });

        var tracks = await FaceAssignmentReview.ExistingAppearances(db).Where(a => a.FaceId == id && selected.Contains(a.Id))
            .Select(a => new { a.GroupKey, a.HostId, a.HostType }).ToListAsync(ct);
        if (tracks.Count != selected.Length)
            return NotFound();
        List<FaceMoveAppearancesHostDto> moves = [];
        foreach (var group in tracks.GroupBy(t => (t.HostType, t.HostId)))
        {
            // The editor accepts a group key within a host, without a run ID.
            var keys = await db.FaceAppearances.Where(a => a.FaceId == id && a.HostId == group.Key.HostId && a.HostType == group.Key.HostType)
                .Select(a => a.GroupKey).ToListAsync(ct);
            if (group.Any(t => string.IsNullOrWhiteSpace(t.GroupKey)
                || keys.Count(k => string.Equals(k, t.GroupKey, StringComparison.OrdinalIgnoreCase)) != 1))
                return Conflict(new { error = "This appearance cannot be separated safely. Review the source again." });
            moves.Add(new(group.Key.HostType == FaceAppearanceHostType.Video ? "video" : "image", group.Key.HostId,
                group.Select(t => t.GroupKey!).ToArray()));
        }
        return await MoveAppearances(id, new(moves, unlink ? null : row.OtherPerformerId), ct);
    }
}
