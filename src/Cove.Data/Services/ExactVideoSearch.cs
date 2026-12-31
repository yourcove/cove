using System.Data;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.Extensions.Logging;
using Npgsql;
using Pgvector;

namespace Cove.Data.Services;

/// <summary>
/// One RAM snapshot per Cove database. Readers with restricted access always use the
/// authorized EF query instead. A null return always means "run the exhaustive SQL query".
/// </summary>
public sealed class ExactVideoSearch(NpgsqlDataSource source, ILogger<ExactVideoSearch> logger, int budgetMiB,
    CoveConfiguration? configuration = null) : IDisposable
{
    private int Budget => configuration?.VisualSearchMemoryMb ?? budgetMiB;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private IVideoVectorStore? _store;
    private Dictionary<int, long> _versions = [];
    private long _tableId;
    private DateTime _retryAfter;
    internal int Count => _store?.Count ?? 0;
    internal int DiskBlocks => _store?.DiskBlocks ?? 0;
    internal string? OverflowPath => (_store as VideoVectorMatrix)?.OverflowPath;

    private void ReleaseStore()
    {
        _store?.Dispose();
        _store = null;
        _versions.Clear();
    }

    public void Dispose()
    {
        ReleaseStore();
        _gate.Dispose();
    }

    // A revision belongs to the same transaction as the vector change. Comparing per-host
    // revisions avoids missing a transaction that began earlier but committed later. Do not
    // clear rows on read: other Cove instances may have older snapshots.
    private const string InstallSql = """
        SET LOCAL lock_timeout = '3s';
        CREATE TABLE IF NOT EXISTS public.cove_video_embedding_revisions (
            host_id integer PRIMARY KEY, revision bigint NOT NULL
        );
        CREATE OR REPLACE FUNCTION public.cove_mark_video_embedding_change()
        RETURNS trigger LANGUAGE plpgsql SET search_path = pg_catalog AS $body$
        DECLARE
            old_id integer;
            new_id integer;
        BEGIN
            IF TG_OP = 'TRUNCATE' THEN
                new_id := 0;
            ELSE
                IF TG_OP IN ('DELETE','UPDATE') AND OLD."HostType" = 1 AND OLD."KindFamily" = 'semantic.v1' THEN
                    old_id := OLD."HostId";
                END IF;
                IF TG_OP IN ('INSERT','UPDATE') AND NEW."HostType" = 1 AND NEW."KindFamily" = 'semantic.v1' THEN
                    new_id := NEW."HostId";
                END IF;
            END IF;
            IF old_id IS NOT NULL OR new_id IS NOT NULL THEN
                INSERT INTO public.cove_video_embedding_revisions AS r (host_id, revision)
                SELECT DISTINCT v, txid_current() FROM (VALUES (old_id), (new_id)) AS t(v)
                WHERE v IS NOT NULL ORDER BY v
                ON CONFLICT (host_id) DO UPDATE SET revision = excluded.revision
                WHERE r.revision <> excluded.revision;
            END IF;
            RETURN NULL;
        END
        $body$;
        CREATE OR REPLACE TRIGGER cove_video_embedding_change
        AFTER INSERT OR UPDATE OR DELETE ON public.embeddings
        FOR EACH ROW EXECUTE FUNCTION public.cove_mark_video_embedding_change();
        CREATE OR REPLACE TRIGGER cove_video_embedding_truncate
        AFTER TRUNCATE ON public.embeddings
        FOR EACH STATEMENT EXECUTE FUNCTION public.cove_mark_video_embedding_change();
        """;

    public async Task RefreshAsync(CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var budget = Budget;
            if (budget <= 0)
            {
                ReleaseStore();
                return;
            }
            if (DateTime.UtcNow < _retryAfter) return;
            await using var conn = await source.OpenConnectionAsync(ct);
            if (_store == null)
            {
                await using var setup = await conn.BeginTransactionAsync(ct);
                await using var install = new NpgsqlCommand(InstallSql, conn, setup);
                await install.ExecuteNonQueryAsync(ct);
                await setup.CommitAsync(ct);
            }
            await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            await SynchronizeAsync(conn, tx, budget, ct);
            await tx.CommitAsync(ct);
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Invalidate(ex);
        }
        finally { _gate.Release(); }
    }

    private void Invalidate(Exception ex)
    {
        ReleaseStore();
        _retryAfter = DateTime.UtcNow.AddSeconds(ex is InvalidOperationException or InvalidDataException ? 300 : 10);
        logger.LogWarning(ex, "Video vector snapshot unavailable. Using exhaustive PostgreSQL search until it recovers");
    }

    private async Task SynchronizeAsync(NpgsqlConnection conn, NpgsqlTransaction tx, int budget, CancellationToken ct)
    {
        // Include the physical table identity and check both triggers, e.g. after a restore.
        const string sql = """
            SELECT pg_relation_filenode('public.embeddings'::regclass)::bigint
            FROM pg_catalog.pg_trigger
            WHERE tgrelid = 'public.embeddings'::regclass
              AND tgname IN ('cove_video_embedding_change', 'cove_video_embedding_truncate')
              AND tgenabled IN ('O','A')
            HAVING count(*) = 2;
            SELECT host_id, revision FROM public.cove_video_embedding_revisions;
            """;
        var versions = new Dictionary<int, long>(_versions.Count);
        long tableId;
        await using (var check = new NpgsqlCommand(sql, conn, tx))
        await using (var reader = await check.ExecuteReaderAsync(ct))
        {
            if (!await reader.ReadAsync(ct)) throw new InvalidDataException("Change tracking is unavailable.");
            tableId = reader.GetInt64(0);
            if (!await reader.NextResultAsync(ct)) throw new InvalidDataException("No video revisions.");
            while (await reader.ReadAsync(ct))
                versions.Add(reader.GetInt32(0), reader.GetInt64(1));
        }

        var rebuild = _store == null || tableId != _tableId ||
            versions.GetValueOrDefault(0) != _versions.GetValueOrDefault(0) ||
            _versions.Keys.Any(id => !versions.ContainsKey(id));
        var changed = rebuild ? null : versions.Where(pair => pair.Value != _versions.GetValueOrDefault(pair.Key))
            .Select(pair => pair.Key).ToArray();
        var previousDiskBlocks = DiskBlocks;
        if (!rebuild) _store!.SetBudget(budget, ct);
        if (changed is { Length: 0 })
        {
            if (previousDiskBlocks != DiskBlocks)
                logger.LogInformation("Updated visual search memory budget to {Budget} MiB, {DiskBlocks} blocks on disk", budget, DiskBlocks);
            return;
        }

        // Publish a complete snapshot only. Cancellation while replacing a host must never
        // leave a half-populated matrix available to the next reader.
        if (rebuild) ReleaseStore();
        var store = rebuild ? new VideoVectorMatrix(budget) : _store!;
        _store = null;
        try
        {
            if (changed != null)
                foreach (var host in changed) store.Forget(host);
            await store.LoadAsync(conn, tx, changed, ct);
        }
        catch
        {
            store.Dispose();
            throw;
        }
        _versions = versions;
        _tableId = tableId;
        _store = store;
        if (rebuild)
            logger.LogInformation("Exact video search ready with {Count} vectors (RAM budget {Budget} MiB, {DiskBlocks} blocks on disk)", store.Count, budget, DiskBlocks);
        else if (previousDiskBlocks == 0 && DiskBlocks > 0)
            logger.LogInformation("Visual search reached its RAM limit. Searching additional vectors from temporary disk storage");
        else
            logger.LogDebug("Refreshed {Count} changed videos in RAM", changed!.Length);
    }

    internal async Task<IReadOnlyList<EmbeddingSearchResult>?> TrySearchAsync(
        Vector query, int k, int[]? allowed, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var budget = Budget;
            if (budget <= 0)
            {
                ReleaseStore();
                return null;
            }
            if (_store == null) return null;
            await using var conn = await source.OpenConnectionAsync(ct);
            await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
            await SynchronizeAsync(conn, tx, budget, ct);
            var ids = _store!.Nearest(query, k, allowed, ct);
            if (ids.Length == 0) return [];
            // Use the very same database snapshot and the original pgvector distance. The
            // primary-key lookup cannot use an approximate distance index.
            const string sql = """
                SELECT "HostId", "SectionIndex", "Vector" <=> $1 AS distance
                FROM public.embeddings WHERE "Id" = ANY($2)
                ORDER BY distance, "HostId", "SectionIndex" LIMIT $3
                """;
            await using var cmd = new NpgsqlCommand(sql, conn, tx) { CommandTimeout = 0 };
            cmd.Parameters.Add(new NpgsqlParameter<Vector> { TypedValue = query });
            cmd.Parameters.Add(new NpgsqlParameter<int[]> { TypedValue = ids });
            cmd.Parameters.Add(new NpgsqlParameter<int> { TypedValue = k });
            var result = new List<EmbeddingSearchResult>(Math.Min(ids.Length, k));
            await using (var reader = await cmd.ExecuteReaderAsync(ct))
            {
                while (await reader.ReadAsync(ct))
                    result.Add(new EmbeddingSearchResult(new Embedding
                    {
                        HostType = EmbeddingHostType.Video, HostId = reader.GetInt32(0), SectionIndex = reader.GetInt32(1)
                    }, (float)reader.GetDouble(2)));
            }
            if (result.Count != Math.Min(ids.Length, k)) throw new InvalidDataException("Snapshot changed during ranking.");
            await tx.CommitAsync(ct);
            return result;
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            Invalidate(ex);
            return null;
        }
        finally { _gate.Release(); }
    }
}
