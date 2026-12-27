using Cove.Api.Middleware;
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
    private const int AssignmentPreviewSize = 3;
    private const int MaxSimilarAppearances = 500;
    private const int MaxSelectedAppearances = 5000;

    /// <summary>One face in the list of suspicious assignments, with its weakest appearances as a preview.</summary>
    /// <param name="Id">The finding that a change of the whole face's performer refers to.</param>
    public sealed record SuspiciousFace(int Id, int FaceId, int PerformerId, string PerformerName, string? Concern,
        int SuspiciousCount, int ComparedCount, int? ReferenceDetectionId,
        IReadOnlyList<SuspiciousAppearance> Preview, string? AssignmentVersion);

    /// <param name="GroupKey">Names the appearance in a move. Null when it cannot be told from another one on the same file.</param>
    /// <param name="Match">How closely it matches a selected appearance, in the answer to a search for similar ones.</param>
    public sealed record SuspiciousAppearance(int AppearanceId, string HostType, int HostId, string? Title, double? Seconds,
        int? DetectionId, string? GroupKey, float Similarity, int? OtherPerformerId, string? OtherName,
        int? OtherDetectionId, int SupportingFiles, float? Match = null);

    /// <param name="TotalCount">The appearances the pages run over: the suspicious ones, with the less suspicious when asked for.</param>
    /// <param name="NotComparedCount">Appearances without a usable face vector, about which the review says nothing.</param>
    public sealed record SuspiciousAppearancePage(IReadOnlyList<SuspiciousAppearance> Items, int TotalCount, int Page, int PerPage,
        int SuspiciousCount, int LessSuspiciousCount, int ComparedCount, int NotComparedCount, bool HasReference, string? Concern,
        int? ReferenceDetectionId);

    public sealed record SimilarAppearancesRequest(IReadOnlyList<int>? AppearanceIds);

    /// <param name="SelectionCompared">How many of the selected appearances have a face vector to compare with.</param>
    public sealed record SimilarAppearances(IReadOnlyList<SuspiciousAppearance> Items, int TotalCount, int SelectionCompared);

    /// <summary>Which suspicious appearances are correct: the named ones, or with <paramref name="All"/> every one the face has now.</summary>
    public sealed record KeepAppearancesRequest(IReadOnlyList<int>? AppearanceIds = null, bool All = false);

    public sealed record KeepAppearancesResult(int KeptCount);

    private FaceAssignmentReviewRunner? AssignmentRunner()
        => HttpContext?.RequestServices.GetService<FaceAssignmentReviewRunner>();

    // The list shows only a few appearances. Whole-face confirmation must also cover the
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

    private IQueryable<Face> ActiveFaces() => db.Faces.Where(f => !f.Ignored && f.MergedIntoFaceId == null);

    // Re-check the links on reads and decisions. A move, unlink or merge may have happened
    // since the worker last ran. Keep the same access boundary as the other evidence groups.
    private IQueryable<FaceAssignmentFinding> CurrentFindings(int reviewerId)
    {
        var active = ActiveFaces();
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
    private IQueryable<FaceAssignmentFinding> WithAlternative(IQueryable<FaceAssignmentFinding> findings)
    {
        var active = ActiveFaces();
        return findings.Where(x => x.OtherPerformerId != null && db.Performers.Any(p => p.Id == x.OtherPerformerId)
            && FaceAssignmentReview.ExistingAppearances(db).Any(a => a.Id == x.OtherAppearanceId
                && active.Any(f => f.Id == a.FaceId && f.PerformerId == x.OtherPerformerId)));
    }

    private IQueryable<FaceAssignmentFinding> SuspiciousFindings(int reviewerId, int? performerId = null, int? faceId = null)
    {
        var current = CurrentFindings(reviewerId)
            .Where(x => (performerId == null || x.PerformerId == performerId) && (faceId == null || x.FaceId == faceId));
        var alternatives = WithAlternative(db.Set<FaceAssignmentFinding>());
        return current.Where(x => alternatives.Any(o => o.Id == x.Id)
            || db.Set<FaceAssignmentSummary>().Any(s => s.FaceId == x.FaceId && s.PerformerId == x.PerformerId
                && (s.Concern == FaceAssignmentConcerns.WeakLink
                    || s.Concern == FaceAssignmentConcerns.Mixed && x.Similarity <= FaceAssignmentLimits.Suspicious)));
    }

    [HttpGet("review/assignments")]
    [RequiresPermission(Permissions.FacesWrite, Permissions.PerformersRead)]
    [ResponseCache(NoStore = true)]
    public async Task<ActionResult<PaginatedResponse<SuspiciousFace>>> GetAssignments(
        [FromQuery] int? performerId, [FromQuery] int page = 1, [FromQuery] int perPage = 10, CancellationToken ct = default)
    {
        if (ReviewEvidenceProvider() is null || principalAccessor?.Current?.UserId is not int reviewer)
            return Forbid();
        page = Math.Max(1, page);
        perPage = Math.Clamp(perPage, 0, 25);
        if (AssignmentRunner() is { } runner)
            await runner.EnsureCurrentAsync(db);
        var findings = SuspiciousFindings(reviewer, performerId);
        var count = await findings.Select(x => x.FaceId).Distinct().CountAsync(ct);
        if (perPage == 0 || (long)(page - 1) * perPage >= count)
            return Ok(new PaginatedResponse<SuspiciousFace>([], count, page, perPage));

        var faces = await (from g in findings.GroupBy(x => x.FaceId).Select(g => new { FaceId = g.Key, Count = g.Count() })
                           join s in db.Set<FaceAssignmentSummary>() on g.FaceId equals s.FaceId
                           join p in db.Performers on s.PerformerId equals p.Id
                           orderby s.Concern == FaceAssignmentConcerns.Mixed descending, g.Count descending, g.FaceId
                           select new { Summary = s, g.Count, p.Name })
            .AsNoTracking().Skip((page - 1) * perPage).Take(perPage).ToListAsync(ct);
        var ids = faces.Select(f => f.Summary.FaceId).ToArray();
        var weakest = await db.Set<FaceAssignmentSummary>().Where(s => ids.Contains(s.FaceId))
            .SelectMany(s => findings.Where(x => x.FaceId == s.FaceId).OrderBy(x => x.Similarity).ThenBy(x => x.AppearanceId).Take(AssignmentPreviewSize))
            .AsNoTracking().ToListAsync(ct);
        var previews = (await DescribeAsync(weakest, ct)).Zip(weakest).ToLookup(p => p.Second.FaceId, p => (Item: p.First, p.Second.Id));
        var versions = await AssignmentVersions(faces.Where(f => f.Summary.Concern != null).Select(f => f.Summary.FaceId).ToArray(), ct);
        var references = await ReferenceDetectionsAsync(faces.Select(f => f.Summary).ToArray(), ct);

        return Ok(new PaginatedResponse<SuspiciousFace>(faces.Where(f => previews[f.Summary.FaceId].Any()).Select(f =>
        {
            var preview = previews[f.Summary.FaceId].OrderBy(p => p.Item.Similarity).ThenBy(p => p.Item.AppearanceId).ToArray();
            return new SuspiciousFace(preview[0].Id, f.Summary.FaceId, f.Summary.PerformerId, f.Name, f.Summary.Concern, f.Count,
                f.Summary.ComparedCount, references.GetValueOrDefault(f.Summary.FaceId),
                preview.Select(p => p.Item).ToArray(), versions.GetValueOrDefault(f.Summary.FaceId));
        }).ToList(), count, page, perPage));
    }

    /// <summary>The appearances of one face that may show someone else, weakest match with the performer first.</summary>
    [HttpGet("{id:int}/suspicious-appearances")]
    [RequiresPermission(Permissions.FacesWrite, Permissions.PerformersRead)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesWrite)]
    [ResponseCache(NoStore = true)]
    public async Task<ActionResult<SuspiciousAppearancePage>> GetSuspiciousAppearances(
        int id, [FromQuery] bool includeLess = false, [FromQuery] int page = 1, [FromQuery] int perPage = 60, CancellationToken ct = default)
    {
        if (ReviewEvidenceProvider() is null || principalAccessor?.Current?.UserId is not int reviewer)
            return Forbid();
        page = Math.Max(1, page);
        perPage = Math.Clamp(perPage, 1, 200);
        var performerId = await ActiveFaces().Where(f => f.Id == id && f.PerformerId != null && db.Performers.Any(p => p.Id == f.PerformerId))
            .Select(f => f.PerformerId).FirstOrDefaultAsync(ct);
        if (performerId is null)
            return NotFound();
        if (AssignmentRunner() is { } runner)
            await runner.EnsureCurrentAsync(db);

        var summary = await db.Set<FaceAssignmentSummary>().AsNoTracking()
            .FirstOrDefaultAsync(s => s.FaceId == id && s.PerformerId == performerId, ct);
        var suspicious = SuspiciousFindings(reviewer, performerId, id);
        // An appearance that lost its alternative is not weak enough to list unless the face itself is in doubt.
        var stored = summary?.Concern == null ? suspicious
            : CurrentFindings(reviewer).Where(x => x.FaceId == id && (x.Similarity <= FaceAssignmentLimits.Stored || suspicious.Any(s => s.Id == x.Id)));
        var suspiciousCount = await suspicious.CountAsync(ct);
        var storedCount = summary?.Concern == null ? suspiciousCount : await stored.CountAsync(ct);
        var listed = includeLess ? stored : suspicious;
        var total = includeLess ? storedCount : suspiciousCount;
        List<FaceAssignmentFinding> rows = (long)(page - 1) * perPage >= total ? []
            : await listed.AsNoTracking().OrderBy(x => x.Similarity).ThenBy(x => x.AppearanceId)
                .Skip((page - 1) * perPage).Take(perPage).ToListAsync(ct);
        var appearances = await FaceAssignmentReview.ExistingAppearances(db).CountAsync(a => a.FaceId == id, ct);
        var reference = summary is null ? null : (await ReferenceDetectionsAsync([summary], ct)).GetValueOrDefault(id);
        return Ok(new SuspiciousAppearancePage(await DescribeAsync(rows, ct), total, page, perPage, suspiciousCount,
            storedCount - suspiciousCount, summary?.ComparedCount ?? 0, Math.Max(0, appearances - (summary?.ComparedCount ?? 0)),
            summary?.HasReference ?? false, summary?.Concern, reference));
    }

    /// <summary>
    /// Finds appearances of the same face that look like any of the selected ones, closest first. Changes nothing.
    /// </summary>
    [HttpPost("{id:int}/similar-appearances")]
    [LeavesFacesUnchanged]
    [RequiresPermission(Permissions.FacesWrite, Permissions.PerformersRead)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesWrite)]
    [ResponseCache(NoStore = true)]
    public async Task<ActionResult<SimilarAppearances>> FindSimilarAppearances(
        int id, [FromBody] SimilarAppearancesRequest request, CancellationToken ct)
    {
        if (ReviewEvidenceProvider() is null || principalAccessor?.Current?.UserId is not int reviewer || AssignmentRunner() is not { } runner)
            return Forbid();
        var selected = request?.AppearanceIds?.Distinct().ToArray() ?? [];
        if (selected.Length is 0 or > MaxSelectedAppearances)
            return BadRequest(new { error = $"Select between 1 and {MaxSelectedAppearances} appearances of this face." });
        var performerId = await ActiveFaces().Where(f => f.Id == id && f.PerformerId != null && db.Performers.Any(p => p.Id == f.PerformerId))
            .Select(f => f.PerformerId).FirstOrDefaultAsync(ct);
        if (performerId is null)
            return NotFound();

        await runner.EnsureCurrentAsync(db);
        var found = await FaceAppearanceSimilarity.FindAsync(db, id, selected, await runner.ReferencesForAsync(performerId.Value, ct), ct);
        var ids = found.Matches.Select(m => m.AppearanceId).ToArray();
        // Leave out what this user marked correct, and what a move could not tell from another appearance.
        var excluded = (await db.Set<FaceAssignmentFinding>().Where(x => x.FaceId == id && ids.Contains(x.AppearanceId)
            && x.KeptBy.Any(u => u.Id == reviewer)).Select(x => x.AppearanceId).ToListAsync(ct)).ToHashSet();
        excluded.UnionWith(await AmbiguousAppearances(ids).ToListAsync(ct));
        var matches = found.Matches.Where(m => !excluded.Contains(m.AppearanceId)).ToArray();
        var closest = matches.Take(MaxSimilarAppearances).ToArray();
        var items = await DescribeAsync(closest.Select(m => new FaceAssignmentFinding
        {
            FaceId = id, AppearanceId = m.AppearanceId, Similarity = m.Similarity,
        }).ToList(), ct);
        return Ok(new SimilarAppearances(items.Zip(closest, (item, match) => item with { Match = match.Match }).ToList(),
            matches.Length, found.SelectionCompared));
    }

    /// <summary>Records for the current user that suspicious appearances do show the linked performer.</summary>
    [HttpPost("{id:int}/suspicious-appearances/keep")]
    [LeavesFacesUnchanged]
    [RequiresPermission(Permissions.FacesWrite, Permissions.PerformersRead)]
    [RequiresEntityAccess(EntityKinds.Face, Permissions.FacesWrite)]
    public async Task<ActionResult<KeepAppearancesResult>> KeepSuspiciousAppearances(
        int id, [FromBody] KeepAppearancesRequest request, CancellationToken ct)
    {
        if (ReviewEvidenceProvider() is null || principalAccessor?.Current?.UserId is not int reviewer)
            return Forbid();
        var ids = request?.AppearanceIds?.Distinct().ToArray() ?? [];
        if (request is null || request.All == ids.Length > 0)
            return BadRequest(new { error = "Name the appearances that are correct, or ask for all of them." });
        for (var attempt = 1; ; attempt++)
        {
            var rows = await (request.All
                ? SuspiciousFindings(reviewer, faceId: id)
                : CurrentFindings(reviewer).Where(x => x.FaceId == id && ids.Contains(x.AppearanceId))).ToListAsync(ct);
            if (rows.Count == 0)
                return Ok(new KeepAppearancesResult(0));
            var user = await db.Users.SingleAsync(u => u.Id == reviewer, ct);
            foreach (var row in rows)
                row.KeptBy.Add(user);
            try
            {
                await db.SaveChangesAsync(ct);
                return Ok(new KeepAppearancesResult(rows.Count));
            }
            catch (DbUpdateException) when (attempt < 3)
            {
                // A review removed one of the rows, or this user kept it in another tab. Read them again.
                db.ChangeTracker.Clear();
            }
        }
    }

    // The occurrence editor takes a group key within a file, without a run ID and in any case. Two appearances
    // with the same one would move together, also when the user selected only one of them.
    private IQueryable<int> AmbiguousAppearances(int[] ids) =>
        db.FaceAppearances.Where(a => ids.Contains(a.Id) && db.FaceAppearances.Any(b => b.Id != a.Id && b.FaceId == a.FaceId
            && b.HostType == a.HostType && b.HostId == a.HostId && b.GroupKey!.ToLower() == a.GroupKey!.ToLower())).Select(a => a.Id);

    private sealed record AppearanceCrop(int Id, int FaceId, FaceAppearanceHostType HostType, int HostId, string? GroupKey, double? Seconds, int? Detection);

    private async Task<Dictionary<int, AppearanceCrop>> LoadCropsAsync(int[] ids, CancellationToken ct)
        => ids.Length == 0 ? [] : await FaceAssignmentReview.ExistingAppearances(db).AsNoTracking().Where(a => ids.Contains(a.Id))
            .Select(a => new AppearanceCrop(a.Id, a.FaceId, a.HostType, a.HostId, a.GroupKey, a.RepresentativeFrameSec,
                db.VisibleDetections().Where(d => d.RefKind == "face" && d.RefId == a.FaceId
                    && d.HostId == a.HostId && (int)d.HostType == (int)a.HostType
                    && d.SourceRunId == a.SourceRunId && d.SourceKey == a.SourceKey
                    && (d.GroupKey == a.GroupKey || d.GroupKey!.StartsWith(a.GroupKey + ":span-")))
                    .OrderBy(d => Math.Abs((d.ObservedAtSec ?? 0) - (a.RepresentativeFrameSec ?? 0)))
                    .ThenByDescending(d => d.Score).ThenBy(d => d.Id).Select(d => (int?)d.Id).FirstOrDefault()))
            .ToDictionaryAsync(a => a.Id, ct);

    // A typical picture of the performer, by face. It can have moved to someone else since the review.
    private async Task<Dictionary<int, int?>> ReferenceDetectionsAsync(IReadOnlyCollection<FaceAssignmentSummary> summaries, CancellationToken ct)
    {
        var crops = await LoadCropsAsync(summaries.Select(s => s.ReferenceAppearanceId ?? 0).Where(id => id > 0).Distinct().ToArray(), ct);
        var faceIds = crops.Values.Select(c => c.FaceId).Distinct().ToArray();
        var owners = await ActiveFaces().Where(f => faceIds.Contains(f.Id)).ToDictionaryAsync(f => f.Id, f => f.PerformerId, ct);
        return summaries.ToDictionary(s => s.FaceId, s => crops.TryGetValue(s.ReferenceAppearanceId ?? 0, out var crop)
            && owners.GetValueOrDefault(crop.FaceId) == s.PerformerId ? crop.Detection : null);
    }

    // One item for each row, in the same order, in a fixed number of queries.
    private async Task<List<SuspiciousAppearance>> DescribeAsync(List<FaceAssignmentFinding> rows, CancellationToken ct)
    {
        if (rows.Count == 0)
            return [];
        var ids = rows.Select(r => r.AppearanceId).ToArray();
        var crops = await LoadCropsAsync(rows.SelectMany(r => new[] { r.AppearanceId, r.OtherAppearanceId ?? 0 }).Where(id => id > 0).Distinct().ToArray(), ct);
        var ambiguous = (await AmbiguousAppearances(ids).ToListAsync(ct)).ToHashSet();
        var findingIds = rows.Where(r => r.OtherPerformerId != null).Select(r => r.Id).ToArray();
        var alternatives = findingIds.Length == 0 ? [] : await WithAlternative(db.Set<FaceAssignmentFinding>().Where(x => findingIds.Contains(x.Id)))
            .Join(db.Performers, x => x.OtherPerformerId, p => p.Id, (x, p) => new { x.Id, p.Name }).ToDictionaryAsync(x => x.Id, x => x.Name, ct);
        int[] Hosts(FaceAppearanceHostType type) => rows.Select(r => crops.GetValueOrDefault(r.AppearanceId))
            .Where(c => c?.HostType == type).Select(c => c!.HostId).Distinct().ToArray();
        var videos = await LoadVideoDisplayTitlesAsync(Hosts(FaceAppearanceHostType.Video), ct);
        var images = await LoadImageDisplayTitlesAsync(Hosts(FaceAppearanceHostType.Image), ct);

        return rows.ConvertAll(row =>
        {
            var crop = crops.GetValueOrDefault(row.AppearanceId)
                ?? new AppearanceCrop(row.AppearanceId, row.FaceId, row.HostType, row.HostId, null, null, null);
            var isVideo = crop.HostType == FaceAppearanceHostType.Video;
            var other = alternatives.GetValueOrDefault(row.Id);
            return new SuspiciousAppearance(row.AppearanceId, isVideo ? "video" : "image", crop.HostId,
                (isVideo ? videos : images).GetValueOrDefault(crop.HostId), crop.Seconds, crop.Detection,
                string.IsNullOrWhiteSpace(crop.GroupKey) || ambiguous.Contains(row.AppearanceId) ? null : crop.GroupKey, row.Similarity,
                other is null ? null : row.OtherPerformerId, other,
                other is null ? null : crops.GetValueOrDefault(row.OtherAppearanceId ?? 0)?.Detection, other is null ? 0 : row.SupportingFiles);
        });
    }
}
