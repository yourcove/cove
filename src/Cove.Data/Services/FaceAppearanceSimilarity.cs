using Cove.Core.Entities;
using Cove.Core.Enums;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Services;

/// <summary>Finds the appearances of a face that show the same people as the ones a reviewer selected.</summary>
internal static class FaceAppearanceSimilarity
{
    /// <param name="Match">The similarity to the closest selected appearance.</param>
    /// <param name="Similarity">The similarity to the performer the face is linked to.</param>
    internal sealed record SimilarAppearance(int AppearanceId, float Match, float Similarity);

    /// <param name="SelectionCompared">The selected appearances that could be compared.</param>
    internal sealed record Result(IReadOnlyList<SimilarAppearance> Matches, int SelectionCompared);

    /// <summary>
    /// Compares every other appearance with each selected one and takes the closest: the selection can show several
    /// people, and their average would look like none of them. Closest first.
    /// </summary>
    public static async Task<Result> FindAsync(CoveContext db, int faceId, IReadOnlyCollection<int> selectedAppearances,
        IReadOnlyList<FaceAssignmentReview.Reference> references, CancellationToken ct)
    {
        var tracks = (await db.Database.CreateExecutionStrategy().ExecuteAsync(() => FaceAssignmentReview.LoadTracksAsync(db, faceId, ct)))
            .Values.SelectMany(t => t).ToDictionary(t => t.Embedding);
        var chosen = selectedAppearances.ToHashSet();
        var selected = (await LoadVectorsAsync(db, tracks.Values.Where(t => chosen.Contains(t.Appearance)).Select(t => t.Embedding).ToArray(), ct))
            .Where(v => v.Value.Length == tracks[v.Key].Model.Dimensions)
            .ToLookup(v => tracks[v.Key].Model, v => v.Value);
        // Without a reference nothing says how well an appearance matches the performer, so it cannot be judged.
        var byModel = references.Where(r => selected.Contains(r.Model)).ToDictionary(r => r.Model);
        var compared = byModel.Keys.Sum(model => selected[model].Count());
        if (compared == 0)
            return new Result([], 0);

        var close = new List<(FaceAssignmentReview.Track Track, float[] Values, float Match)>();
        var vectors = db.Embeddings.AsNoTracking().Where(e => e.HostType == EmbeddingHostType.Face && e.HostId == faceId)
            .Select(e => new { e.Id, e.Vector }).AsAsyncEnumerable();
        await foreach (var row in vectors.WithCancellation(ct))
        {
            if (!tracks.TryGetValue(row.Id, out var track) || chosen.Contains(track.Appearance) || !byModel.ContainsKey(track.Model))
                continue;
            var values = row.Vector.ToArray();
            if (values.Length != track.Model.Dimensions || !FaceAssignmentReview.Normalize(values))
                continue;
            var match = selected[track.Model].Max(s => FaceAssignmentReview.Dot(s, values));
            if (match >= FaceAssignmentLimits.Similar)
                close.Add((track, values, match));
        }

        // What each file added to the reference: often the appearance itself, else a sample to read.
        var own = close.ToDictionary(c => c.Track.Embedding, c => c.Values);
        int? OwnSample(FaceAssignmentReview.Track t) => byModel[t.Model].EmbeddingByFile is { } files
            ? files.TryGetValue((t.Type, t.Host), out var id) ? id : null
            : t.Embedding;
        var missing = close.Select(c => OwnSample(c.Track)).OfType<int>().Where(id => !own.ContainsKey(id)).Distinct().ToArray();
        foreach (var (id, values) in await LoadVectorsAsync(db, missing, ct))
            own.Add(id, values);

        var scratch = references.Select(r => r.Model.Dimensions).Distinct().ToDictionary(d => d, d => new float[d]);
        return new Result(close
            .Select(c => new SimilarAppearance(c.Track.Appearance, c.Match, byModel[c.Track.Model].Score(c.Values,
                OwnSample(c.Track) is int id ? own.GetValueOrDefault(id) : null, scratch[c.Track.Model.Dimensions])))
            .Where(m => m.Match - m.Similarity >= FaceAssignmentLimits.SimilarMargin)
            .OrderByDescending(m => m.Match).ThenBy(m => m.AppearanceId).ToArray(), compared);
    }

    private static async Task<Dictionary<int, float[]>> LoadVectorsAsync(CoveContext db, int[] ids, CancellationToken ct)
    {
        var result = new Dictionary<int, float[]>();
        foreach (var chunk in ids.Chunk(512))
            foreach (var row in await db.Embeddings.AsNoTracking().Where(e => chunk.Contains(e.Id)).Select(e => new { e.Id, e.Vector }).ToListAsync(ct))
            {
                var values = row.Vector.ToArray();
                if (FaceAssignmentReview.Normalize(values))
                    result.Add(row.Id, values);
            }
        return result;
    }
}
