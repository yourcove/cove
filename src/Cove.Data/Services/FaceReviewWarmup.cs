using System.Threading.Channels;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Services;

// Navigation is advisory. Retain only the latest two pages and never block the review request.
public sealed class FaceReviewWarmup
{
    internal const int PageLimit = 64;
    private readonly Channel<(int[] Current, int[] Next)> _pages =
        Channel.CreateBounded<(int[], int[])>(new BoundedChannelOptions(1)
        {
            FullMode = BoundedChannelFullMode.DropOldest,
            SingleReader = true,
        });

    // Only the materializer reads or updates this slot. A newer visible page always takes priority.
    private int[] _next = [];

    internal void Enqueue(IEnumerable<int> current, IEnumerable<int> next) =>
        _pages.Writer.TryWrite((current.Take(PageLimit).ToArray(), next.Take(PageLimit).ToArray()));

    internal bool TryRead(out int[] ids)
    {
        if (_pages.Reader.TryRead(out var request))
            (ids, _next) = request;
        else
            (ids, _next) = (_next, []);
        return ids.Length > 0;
    }

    internal async Task WaitAsync(TimeSpan timeout, CancellationToken ct)
    {
        if (_next.Length > 0) return;
        using var delay = CancellationTokenSource.CreateLinkedTokenSource(ct);
        delay.CancelAfter(timeout);
        try { await _pages.Reader.WaitToReadAsync(delay.Token); }
        catch (OperationCanceledException) when (!ct.IsCancellationRequested) { }
    }

    private int _after;
    private bool _highConfidence = true;
    private DateTime _nextSweep;

    private sealed record Candidate(int Id, bool Missing);

    // Scan bounded windows by primary key, first for likely matches, then all other faces.
    // The threshold only schedules work and never influences matching or linking.
    internal async Task<int[]> NextMissingAsync(CoveContext db, CancellationToken ct)
    {
        if (DateTime.UtcNow < _nextSweep) return [];
        const int window = 256;
        const int batchSize = 24;
        var rows = await db.Database.SqlQuery<Candidate>($"""
            SELECT f."Id", EXISTS (
                SELECT 1 FROM (
                    SELECT "Id", "KindFamily", "SourceKey" FROM embeddings
                    WHERE "HostType" = 4 AND "Modality" = 3 AND "HostId" = f."Id"
                    ORDER BY "CreatedAt" DESC, "Id" DESC LIMIT 4
                ) s
                WHERE btrim(s."KindFamily") <> '' AND btrim(s."SourceKey") <> ''
                  AND NOT EXISTS (SELECT 1 FROM face_neighbor_cache c WHERE c.source_id = s."Id")
            ) AS "Missing"
            FROM faces f
            WHERE f."Id" > {_after} AND f."PerformerId" IS NULL AND NOT f."Ignored" AND f."MergedIntoFaceId" IS NULL
              AND (coalesce(f."TopSuggestionConfidence", 0) >= 60) = {_highConfidence}
            ORDER BY f."Id" LIMIT {window}
            """).ToListAsync(ct);
        var ids = rows.Where(r => r.Missing).Take(batchSize).Select(r => r.Id).ToArray();
        if (ids.Length == batchSize)
            _after = ids[^1];
        else if (rows.Count == window)
            _after = rows[^1].Id;
        else
        {
            _after = 0;
            _highConfidence = !_highConfidence;
            if (_highConfidence) _nextSweep = DateTime.UtcNow.AddMinutes(30);
        }
        return ids;
    }
}
