using System.Text.Json;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Services;

/// <summary>A batch receipt lives in the same commit as the links until the provider owns the check.</summary>
internal static class FaceLinkChecks
{
    internal const string Owner = "cove.pending-face-link-checks";
    private sealed record Batch(int PerformerId, int[] FaceIds);

    internal static ExtensionData Stage(CoveContext db, int performerId, int[] ids)
    {
        var row = new ExtensionData
        {
            ExtensionId = Owner,
            Key = Guid.NewGuid().ToString("N"),
            Value = JsonSerializer.Serialize(new Batch(performerId, ids)),
        };
        db.ExtensionData.Add(row);
        return row;
    }

    internal static async Task DeliverAsync(CoveContext db, IFaceConsolidationQueue queue,
        IReadOnlyList<ExtensionData> rows, CancellationToken ct)
    {
        foreach (var group in rows.Select(r => (r.Key, Batch: JsonSerializer.Deserialize<Batch>(r.Value)!))
            .GroupBy(item => item.Batch.PerformerId))
        {
            var ids = group.SelectMany(item => item.Batch.FaceIds).Distinct().ToArray();
            var active = await db.Faces.AsNoTracking().AnyAsync(f => ids.Contains(f.Id)
                && f.PerformerId == group.Key && !f.Ignored && f.MergedIntoFaceId == null, ct);
            if (active && !await queue.EnsureQueuedAsync(group.Key))
                continue;
            var keys = group.Select(item => item.Key).ToArray();
            await db.ExtensionData.Where(r => r.ExtensionId == Owner && keys.Contains(r.Key)).ExecuteDeleteAsync(ct);
        }
    }

    internal static async Task RecoverAsync(CoveContext db, IFaceConsolidationQueue queue, CancellationToken ct)
    {
        // Older interrupted reviews have no receipt. Require a stale matching suggestion and
        // a subsequent user link to the same performer. Never replay arbitrary historical links.
        var cutoff = DateTime.UtcNow.AddMinutes(-1);
        var candidates = await db.Faces.Where(f => f.PerformerId != null && !f.Ignored && f.MergedIntoFaceId == null
            && f.UpdatedAt < cutoff && f.TopSuggestionLocalPerformerId == f.PerformerId && f.TopSuggestionComputedAt != null)
            .Select(f => new { Face = f, Values = db.FieldProvenance.Where(p => p.HostType == AffinityHostType.Face && p.HostId == f.Id
                && p.FieldKey == "performer_id" && p.SourceKey == "user" && p.UpdatedAt > f.TopSuggestionComputedAt).Select(p => p.ValueJson).ToArray() }).ToListAsync(ct);
        var stale = candidates.Where(c => c.Values.Contains(c.Face.PerformerId!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture)))
            .Select(c => c.Face).Take(200).ToList();
        var pending = await db.ExtensionData.AsNoTracking().Where(r => r.ExtensionId == Owner && r.UpdatedAt < cutoff)
            .OrderBy(r => r.UpdatedAt).Take(200).ToListAsync(ct);
        if (stale.Count > 0)
        {
            foreach (var group in stale.GroupBy(f => f.PerformerId!.Value))
                pending.Add(Stage(db, group.Key, group.Select(f => f.Id).ToArray()));
            foreach (var face in stale)
                FaceTopSuggestionService.ClearProjection(face, DateTime.UtcNow);
            await db.SaveChangesAsync(ct);
        }
        await DeliverAsync(db, queue, pending, ct);
    }
}
