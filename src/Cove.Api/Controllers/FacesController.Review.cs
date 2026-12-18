using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Enums;
using Cove.Core.Interfaces;
using Cove.Data.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Controllers;

public partial class FacesController
{
    [HttpGet("review/performer/{performerId:int}/consolidation")]
    [RequiresPermission(Permissions.FacesWrite, Permissions.PerformersRead)]
    [ResponseCache(NoStore = true)]
    public async Task<ActionResult<FaceConsolidationStatus>> GetConsolidationStatus(int performerId, CancellationToken cancellationToken)
    {
        if (!await db.Performers.AnyAsync(p => p.Id == performerId, cancellationToken))
            return NotFound();

        var providers = serviceExchange?.GetAll<IFaceConsolidationStatusProvider>() ?? [];
        return providers.Select(provider => provider.GetStatus(performerId)).FirstOrDefault(status => status is not null)
            ?? new FaceConsolidationStatus("idle");
    }

    private IFaceReviewEvidenceProvider? ReviewEvidenceProvider()
    {
        // Face embeddings can outlive a user's access to the underlying media. Partial visibility
        // also hides competing performers and shared hosts, so the comparisons would be misleading.
        var user = principalAccessor?.Current;
        if (user?.UserId is null || user.Kind == PrincipalKind.ShareLink || !user.Has(Permissions.EmbeddingsRead)
            || !user.Has(Permissions.VideosRead) || !user.Has(Permissions.ImagesRead) || !user.Has(Permissions.PerformersRead)
            || !user.Has(Permissions.FacesWrite) || user.ReadRestrictedEntityKinds.Contains(EntityKinds.Video)
            || user.ReadRestrictedEntityKinds.Contains(EntityKinds.Image) || user.ReadRestrictedEntityKinds.Contains(EntityKinds.Performer))
            return null;

        return serviceExchange?.GetAll<IFaceReviewEvidenceProvider>().FirstOrDefault();
    }

    private async Task<Dictionary<int, FaceReviewSupport>> GroupSuggestionsAsync(
        int performerId, IQueryable<Face> candidates, string category, CancellationToken ct)
    {
        if (principalAccessor?.Current?.UserId is not int reviewerId || ReviewEvidenceProvider() is not { } provider)
            return [];

        var ids = await candidates.Select(face => face.Id).ToArrayAsync(ct);
        if (ids.Length == 0)
            return [];

        var scores = await provider.CompareAsync(performerId, reviewerId, ids, category == "limited", ct);
        return ids.Where(id => scores.TryGetValue(id, out var support)
                && (category is "limited" or "strong" || support.SharesMedia == (category == "shared")))
            .ToDictionary(id => id, id => scores[id]);
    }

    [HttpGet("review/performer/{performerId:int}")]
    [RequiresPermission(Permissions.FacesWrite, Permissions.PerformersRead)]
    public async Task<ActionResult<PaginatedResponse<FaceReviewItemDto>>> GetPerformerReview(
        int performerId, [FromQuery] string category = "suggested", [FromQuery] string? q = null,
        [FromQuery] string? sort = null, [FromQuery] string? direction = null,
        [FromQuery] string? path = null, [FromQuery] string? pathModifier = null,
        [FromQuery] int page = 1, [FromQuery] int perPage = 18, CancellationToken cancellationToken = default)
    {
        // "ready" and "review" split every suggestion for the performer in two: faces the provider's evidence
        // supports strongly with no shared file ("ready"), and everything else ("review"). The older, finer
        // categories still answer for existing links.
        if (category is not ("ready" or "review" or "suggested" or "supported" or "shared" or "limited" or "visual" or "conflicts" or "rejected"))
            return BadRequest("Unknown face review category.");
        var pathCriterion = BuildPathCriterion(path, pathModifier);
        if (pathCriterion is not null && !CanReadFiles)
            return Forbid();
        if (!await db.Performers.AnyAsync(p => p.Id == performerId, cancellationToken))
            return NotFound();

        var userId = principalAccessor?.Current?.UserId;
        var decisions = db.FaceSuggestionDecisions.Where(d => d.UserId == userId);
        var rejected = decisions.Where(d => d.PerformerId == performerId && d.Decision == FaceSuggestionDecisionValues.Reject);
        var query = db.Faces.AsNoTracking().Where(f => !f.Ignored && f.MergedIntoFaceId == null && f.PerformerId == null);
        query = FaceQueryHelpers.ApplyAppearancePathCriterion(db, query, pathCriterion);
        if (!string.IsNullOrWhiteSpace(q))
        {
            var term = q.Trim().ToLowerInvariant();
            query = query.Where(f => f.Label != null && f.Label.ToLower().Contains(term));
        }

        // Review is scoped to a performer, even before their first face is linked. A rejection stays
        // reachable after the suggestion changes or the face drops out of the nearest neighbours.
        query = category == "rejected"
            ? query.Where(f => rejected.Any(d => d.FaceId == f.Id))
            : query.Where(f => !rejected.Any(d => d.FaceId == f.Id));
        Dictionary<int, float>? distances = null;
        Dictionary<int, FaceReviewSupport>? support = null;
        if (category is "ready" or "review" or "suggested" or "supported" or "shared" or "limited")
        {
            query = query.Where(f => f.TopSuggestionPerformerId != null
                && f.TopSuggestionLocalPerformerId == performerId
                && !decisions.Any(d => d.FaceId == f.Id && d.PerformerId == f.TopSuggestionPerformerId));
            if (category is "ready" or "review")
            {
                var strong = await GroupSuggestionsAsync(performerId, query, "strong", cancellationToken);
                var readyIds = strong.Where(pair => !pair.Value.SharesMedia).Select(pair => pair.Key).ToArray();
                if (category == "ready")
                {
                    support = strong.Where(pair => !pair.Value.SharesMedia).ToDictionary();
                    query = query.Where(f => readyIds.Contains(f.Id));
                    sort ??= "support";
                }
                else
                {
                    query = query.Where(f => !readyIds.Contains(f.Id));
                    // Show what evidence there is: strong matches held back for a shared file, and weaker ones.
                    support = strong.Where(pair => pair.Value.SharesMedia).ToDictionary();
                    foreach (var (id, weaker) in await GroupSuggestionsAsync(performerId, query, "limited", cancellationToken))
                        support.TryAdd(id, weaker);
                    sort ??= "confidence";
                }
            }
            else if (category != "suggested")
            {
                support = await GroupSuggestionsAsync(performerId, query, category, cancellationToken);
                var supportedIds = support.Keys.ToArray();
                query = query.Where(f => supportedIds.Contains(f.Id));
                sort ??= "support";
            }
        }
        else if (category is "visual" or "conflicts")
        {
            distances = await ReviewDistancesAsync(performerId, cancellationToken);
            // A nearest neighbor can still be a poor match. Require at least 0.55 cosine similarity
            // for a competing suggestion, before counting or paging in any sort order.
            const float maxConflictDistance = 0.45f;
            var ids = distances.Where(pair => category != "conflicts" || pair.Value <= maxConflictDistance)
                .Select(pair => pair.Key).ToArray();
            query = query.Where(f => ids.Contains(f.Id));
            query = category == "visual"
                ? query.Where(f => f.TopSuggestionPerformerId == null
                    || decisions.Any(d => d.FaceId == f.Id && d.PerformerId == f.TopSuggestionPerformerId))
                : query.Where(f => f.TopSuggestionPerformerId != null
                    && f.TopSuggestionLocalPerformerId != performerId
                    && (f.TopSuggestionLocalPerformerId == null || db.Performers.Any(p => p.Id == f.TopSuggestionLocalPerformerId))
                    && !decisions.Any(d => d.FaceId == f.Id && d.PerformerId == f.TopSuggestionPerformerId));
        }

        page = Math.Max(1, page);
        perPage = Math.Clamp(perPage, 1, ListPaging.MaxPerPage);
        var offset = (page - 1) * perPage;
        sort ??= distances != null ? "distance" : category == "suggested" ? "confidence" : "updated_at";
        var asc = ResolveSortDirection(direction, sort is "distance" or "label");
        int total;
        List<Face> items;
        if ((distances != null && sort == "distance") || (support != null && sort == "support" && category != "review"))
        {
            // Apply all visibility and review filters before paging the computed scores.
            var eligible = await query.Select(f => f.Id).ToListAsync(cancellationToken);
            total = eligible.Count;
            var ordered = OrderBy(eligible, id => support != null ? support[id].Similarity : distances![id], asc).ThenBy(id => id).Skip(offset).Take(perPage).ToArray();
            var byId = await query.Where(f => ordered.Contains(f.Id)).ToDictionaryAsync(f => f.Id, cancellationToken);
            items = ordered.Where(byId.ContainsKey).Select(id => byId[id]).ToList();
        }
        else
        {
            total = await query.CountAsync(cancellationToken);
            var sorted = sort switch
            {
                "confidence" => asc ? query.OrderBy(f => f.TopSuggestionConfidence) : query.OrderByDescending(f => f.TopSuggestionConfidence ?? -1),
                "label" => asc ? query.OrderBy(f => f.Label) : query.OrderByDescending(f => f.Label),
                "appearance_count" => asc ? query.OrderBy(f => f.AppearanceCount) : query.OrderByDescending(f => f.AppearanceCount),
                _ => asc ? query.OrderBy(f => f.UpdatedAt) : query.OrderByDescending(f => f.UpdatedAt),
            };
            items = await sorted.ThenBy(f => f.Id).Skip(offset).Take(perPage).ToListAsync(cancellationToken);
        }

        var counts = await LoadComputedCountsAsync(items.Select(f => f.Id).ToArray(), cancellationToken);
        var covers = await LoadFaceCoverFallbackUrlsAsync(items, cancellationToken);
        var rows = items.Select(f => new FaceReviewItemDto(
            MapToDto(f, counts.GetValueOrDefault(f.Id),
                category is "ready" or "review" or "suggested" or "supported" or "shared" or "limited" or "conflicts" ? MapStoredTopSuggestion(f) : null,
                coverFallbackUrl: covers.GetValueOrDefault(f.Id)), distances?[f.Id]) { Support = support?.GetValueOrDefault(f.Id) }).ToList();
        return Ok(new PaginatedResponse<FaceReviewItemDto>(rows, total, page, perPage));
    }

    private async Task<Dictionary<int, float>> ReviewDistancesAsync(int performerId, CancellationToken ct)
    {
        // Use the same bounded number of anchors as the performer discovery page. Keep face visibility
        // checks outside the embedding permission bypass and deduplicate by the closest observation.
        var sources = await db.Faces.AsNoTracking()
            .Where(f => f.PerformerId == performerId && f.MergedIntoFaceId == null && !f.Ignored)
            .OrderByDescending(f => f.AppearanceCount).ThenBy(f => f.Id).Select(f => f.Id).Take(6).ToListAsync(ct);
        var distances = new Dictionary<int, float>();
        foreach (var source in sources)
        {
            var results = await NearestFacesAsync(source, null, 250, ct);
            foreach (var match in results)
            {
                var id = match.Embedding.HostId;
                if (!distances.TryGetValue(id, out var previous) || match.Distance < previous)
                    distances[id] = match.Distance;
            }
        }
        return distances;
    }
}
