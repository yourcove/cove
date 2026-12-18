using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.EntityFrameworkCore;
using Pgvector;

namespace Cove.Data.Services;

// Only cache the face suggester's exact search shape. The source embedding identifies both the
// query vector and its filters. A different vector (e.g. a centroid) must never hit or fill it.
internal sealed class FaceNeighborSearch
{
    public int SourceId { get; set; }
    public long Revision { get; set; }
    public long? CachedRevision { get; set; }
    public int[]? Neighbors { get; set; }
    public int[] Changes { get; set; } = [];

    public static bool Supports(EmbeddingSearchOptions options, int k) =>
        k == 40 && options is
        {
            HostType: EmbeddingHostType.Face, Modality: EmbeddingModality.Face,
            ExcludeHostId: not null, HostId: null, Kind: null, SectionIndex: null, IsSemantic: not null,
        } && !string.IsNullOrWhiteSpace(options.KindFamily) && !string.IsNullOrWhiteSpace(options.SourceKey);

    // Bound the singleton explicitly. Without statistics PostgreSQL estimates thousands of
    // revision rows and can walk the embedding primary key in ID order instead of seeking the face.
    public static Task<FaceNeighborSearch?> LoadAsync(CoveContext db, EmbeddingSearchOptions options,
        Vector query, int dimensions, CancellationToken ct) =>
        db.Database.SqlQuery<FaceNeighborSearch>($"""
            SELECT e."Id" AS "SourceId", r.revision AS "Revision", c.revision AS "CachedRevision",
                   c.neighbors AS "Neighbors",
                   ARRAY(SELECT embedding_id FROM face_neighbor_changes WHERE revision > c.revision) AS "Changes"
            FROM embeddings e
            JOIN faces f ON f."Id" = e."HostId"
            CROSS JOIN (SELECT revision FROM face_neighbor_revision LIMIT 1) r
            LEFT JOIN face_neighbor_cache c ON c.source_id = e."Id" AND c.face_id = f."Id"
            WHERE e."HostType" = 4 AND e."Modality" = 3 AND e."HostId" = {options.ExcludeHostId}
              AND e."KindFamily" = {options.KindFamily} AND e."SourceKey" = {options.SourceKey}
              AND e."IsSemantic" = {options.IsSemantic} AND e."Dim" = {dimensions}
              AND e."Vector" = {query}
              AND f."PerformerId" IS NULL AND NOT f."Ignored" AND f."MergedIntoFaceId" IS NULL
            ORDER BY e."Id" LIMIT 1
            """).SingleOrDefaultAsync(ct);

    // Every unchanged row outside the old top K still loses to those K. If any winner changed
    // or the bounded journal rolled over, that proof no longer holds and we need the full search.
    public int[]? Candidates()
    {
        if (Neighbors is null || Revision - CachedRevision != Changes.Length
            || Changes.Contains(SourceId) || Neighbors.Intersect(Changes).Any())
            return null;

        return Changes.Length == 0 ? Neighbors : Neighbors.Concat(Changes).Distinct().ToArray();
    }

    public Task SaveAsync(CoveContext db, int faceId, int[] ids, CancellationToken ct)
    {
        // Lock only while publishing, so a concurrent link either evicts our entry or forces
        // a repeatable-read retry. No face locks are held during a full vector scan.
        return db.Database.ExecuteSqlInterpolatedAsync($"""
            INSERT INTO face_neighbor_cache (face_id, source_id, revision, neighbors)
            SELECT "Id", {SourceId}, {Revision}, {ids} FROM faces WHERE "Id" = {faceId} FOR SHARE
            ON CONFLICT (source_id) DO UPDATE SET revision = EXCLUDED.revision,
                face_id = EXCLUDED.face_id, neighbors = EXCLUDED.neighbors
            """, ct);
    }
}
