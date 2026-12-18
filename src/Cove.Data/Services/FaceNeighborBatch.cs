using System.Data;
using System.Diagnostics;
using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pgvector;

namespace Cove.Data.Services;

// Populate the same exact search cache used by EmbeddingService. The suggester still reads
// through the normal permission filters, checks the revision and scores current performer links.
internal static class FaceNeighborBatch
{
    private const int BatchSize = 64;
    private const int NeighborCount = 40;

    private sealed class Source
    {
        public int Id { get; set; }
        public int HostId { get; set; }
        public int Dim { get; set; }
        public string KindFamily { get; set; } = null!;
        public string SourceKey { get; set; } = null!;
        public bool IsSemantic { get; set; }
        public Vector Vector { get; set; } = null!;
        public long Revision { get; set; }
    }

    internal static async Task<int> FillAsync(CoveContext db, int[] ids, CancellationToken ct, ILogger? logger = null)
    {
        if (ids.Length == 0 || !db.Database.IsNpgsql() || db.Database.CurrentTransaction != null
            || !db.CanUseUnfilteredEmbeddingAnn(EmbeddingHostType.Face))
            return 0;

        var timer = Stopwatch.StartNew();
        var filled = 0;
        try
        {
            foreach (var faces in ids.Distinct().Chunk(BatchSize))
            {
                filled += await db.Database.CreateExecutionStrategy().ExecuteAsync(async () =>
                {
                    await using var tx = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
                    // Match the suggester's four newest samples. Incremental refreshes stay on
                    // the cheap existing path unless the journal no longer covers the search.
                    var sources = await db.Database.SqlQuery<Source>($"""
                        SELECT s."Id", s."HostId", s."Dim", s."KindFamily", s."SourceKey", s."IsSemantic",
                               s."Vector", r.revision AS "Revision"
                        FROM faces f
                        CROSS JOIN (SELECT revision FROM face_neighbor_revision LIMIT 1) r
                        CROSS JOIN LATERAL (
                            SELECT * FROM embeddings
                            WHERE "HostType" = 4 AND "Modality" = 3 AND "HostId" = f."Id"
                            ORDER BY "CreatedAt" DESC, "Id" DESC LIMIT 4
                        ) s
                        LEFT JOIN face_neighbor_cache c ON c.source_id = s."Id" AND c.face_id = f."Id"
                        WHERE f."Id" = ANY({faces}) AND f."PerformerId" IS NULL AND NOT f."Ignored"
                          AND f."MergedIntoFaceId" IS NULL AND btrim(s."KindFamily") <> '' AND btrim(s."SourceKey") <> ''
                          AND (c.source_id IS NULL OR c.revision < r.revision - 4096)
                        ORDER BY s."Id"
                        """).ToListAsync(ct);
                    var results = new Dictionary<int, int[]>();
                    foreach (var group in sources.GroupBy(s => (s.Dim, s.KindFamily, s.SourceKey, s.IsSemantic)))
                    {
                        foreach (var batch in group.Chunk(BatchSize))
                            await ScanAsync(db, batch, results, ct);
                    }
                    // Acquire the short publication locks in a consistent order, after all scans.
                    foreach (var source in sources.OrderBy(s => s.HostId).ThenBy(s => s.Id))
                    {
                        var cache = new FaceNeighborSearch { SourceId = source.Id, Revision = source.Revision };
                        await cache.SaveAsync(db, source.HostId, results[source.Id], ct);
                    }
                    await tx.CommitAsync(ct);
                    return sources.Count;
                });
            }
        }
        catch (Exception ex) when (logger != null && !ct.IsCancellationRequested)
        {
            // Cache preparation is optional. Every cache miss can still use the single exact search.
            logger.LogWarning(ex, "Unable to prepare face neighbours for {Count} faces", ids.Length);
        }
        logger?.LogDebug("Prepared {Filled} cold face searches for {Count} faces in {Elapsed}ms", filled, ids.Length, timer.ElapsedMilliseconds);
        return filled;
    }

    private static async Task ScanAsync(CoveContext db, Source[] sources, Dictionary<int, int[]> results, CancellationToken ct)
    {
        var model = sources[0];
        await using var command = new NpgsqlCommand
        {
            Connection = (NpgsqlConnection)db.Database.GetDbConnection(),
            Transaction = (NpgsqlTransaction)db.Database.CurrentTransaction!.GetDbTransaction(),
        };
        command.Parameters.AddWithValue(model.Dim);
        command.Parameters.AddWithValue(model.KindFamily);
        command.Parameters.AddWithValue(model.SourceKey);
        command.Parameters.AddWithValue(model.IsSemantic);
        foreach (var source in sources)
            command.Parameters.AddWithValue(source.Vector);

        // Fetch each out-of-line vector once. OFFSET 0 prevents the planner from inlining the
        // lossless float-array round trip into every distance column. pgvector performs exactly
        // the same cosine comparison as the single search, including its rounding at the cutoff.
        var distances = string.Join(", ", sources.Select((_, i) => $"v <=> ${i + 5}"));
        command.CommandText = $"""
            SELECT "Id", "HostId", {distances}
            FROM (
                SELECT "Id", "HostId", "Vector"::real[]::vector AS v
                FROM embeddings
                WHERE "HostType" = 4 AND "Modality" = 3 AND "Dim" = $1 AND "KindFamily" = $2
                    AND "SourceKey" = $3 AND "IsSemantic" = $4
                OFFSET 0
            ) candidates
            """;

        // Stream the rows and keep only the best 40 per query. The largest distance and
        // highest ID lose first. PostgreSQL orders undefined cosine distances last.
        var heaps = sources.Select(_ => new PriorityQueue<int, (double, long)>()).ToArray();
        await using (var reader = await command.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
            {
                var id = reader.GetInt32(0);
                var host = reader.GetInt32(1);
                for (var i = 0; i < sources.Length; i++)
                {
                    if (sources[i].HostId == host) continue;
                    var distance = reader.GetDouble(i + 2);
                    var priority = (double.IsNaN(distance) ? double.NegativeInfinity : -distance, -(long)id);
                    if (heaps[i].Count < NeighborCount)
                        heaps[i].Enqueue(id, priority);
                    else
                        heaps[i].EnqueueDequeue(id, priority);
                }
            }
        }

        for (var i = 0; i < sources.Length; i++)
        {
            var ids = new int[heaps[i].Count];
            for (var n = ids.Length - 1; n >= 0; n--)
                ids[n] = heaps[i].Dequeue();
            results.Add(sources[i].Id, ids);
        }
    }
}
