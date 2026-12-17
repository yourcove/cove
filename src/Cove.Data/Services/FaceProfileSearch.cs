using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Services;

internal static class FaceProfileSearch
{
    internal sealed record Match(int Id, float Distance, int SourceSamples, int MatchSamples);

    internal static async Task<List<Match>> SearchAsync(CoveContext db, int sourceId, string? family,
        IQueryable<Face> candidates, int limit, CancellationToken ct)
    {
        // Resolve both face and performer access before reading internal vectors.
        var performers = await candidates.Where(f => !f.Ignored && f.PerformerId != null
                && db.Performers.Any(p => p.Id == f.PerformerId))
            .Select(f => new { f.Id, f.PerformerId }).ToDictionaryAsync(f => f.Id, f => f.PerformerId!.Value, ct);
        if (performers.Count == 0)
            return [];
        using var access = db.SuppressEmbeddingReadAuthorizationFilter();
        var model = await db.Embeddings.AsNoTracking().Where(e => e.HostType == EmbeddingHostType.Face
                && e.HostId == sourceId && e.Modality == EmbeddingModality.Face && (family == null || e.KindFamily == family))
            .OrderByDescending(e => e.CreatedAt).ThenByDescending(e => e.Id)
            .Select(e => new { e.KindFamily, e.Kind, e.SourceKey, e.Dim, e.IsSemantic }).FirstOrDefaultAsync(ct);
        if (model == null)
            return [];

        var ids = performers.Keys.Append(sourceId).ToArray();
        // Keep equal weight per observation. Trim outliers around each preliminary mean
        // when there is a majority cluster. Fall back to the full mean for dispersed faces.
        var matches = await db.Database.SqlQuery<Match>($"""
            WITH samples AS (
                SELECT "HostId" AS id, l2_normalize("Vector") AS v
                FROM embeddings
                WHERE "HostType" = {(int)EmbeddingHostType.Face} AND "Modality" = {(int)EmbeddingModality.Face}
                  AND "HostId" = ANY({ids}) AND "KindFamily" IS NOT DISTINCT FROM {model.KindFamily} AND "Kind" = {model.Kind}
                  AND "SourceKey" = {model.SourceKey} AND "Dim" = {model.Dim} AND "IsSemantic" = {model.IsSemantic}
                  AND vector_norm("Vector") > 0
            ), centers AS (
                SELECT id, avg(v) AS center FROM samples GROUP BY id
            ), trimmed AS (
                SELECT id, v, (v <=> center) <= 0.45 AS keep FROM samples JOIN centers USING (id)
            ), profiles AS (
                SELECT id, CASE WHEN count(*) FILTER (WHERE keep) * 2 > count(*)
                    THEN avg(v) FILTER (WHERE keep) ELSE avg(v) END AS profile,
                    (CASE WHEN count(*) FILTER (WHERE keep) * 2 > count(*)
                    THEN count(*) FILTER (WHERE keep) ELSE count(*) END)::int AS n
                FROM trimmed GROUP BY id
            )
            SELECT m.id AS "Id", (s.profile <=> m.profile)::real AS "Distance",
                s.n AS "SourceSamples", m.n AS "MatchSamples"
            FROM profiles s CROSS JOIN profiles m
            WHERE s.id = {sourceId} AND m.id <> s.id AND vector_norm(s.profile) > 0 AND vector_norm(m.profile) > 0
            """).ToListAsync(ct);
        return matches.OrderBy(m => m.Distance).ThenByDescending(m => m.MatchSamples).ThenBy(m => m.Id)
            .DistinctBy(m => performers[m.Id]).Take(limit).ToList();
    }
}
