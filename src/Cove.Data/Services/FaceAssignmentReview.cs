using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Services;

/// <summary>Owned by the suggestion worker. Keep only a few examples and weak observations between passes.</summary>
internal sealed class FaceAssignmentReview
{
    private sealed record Model(string Source, string Kind, string? Family, int Dimensions);
    private sealed record Track(int Performer, int Face, int Appearance, FaceAppearanceHostType Type, int Host,
        int Embedding, DateTime Updated, Model Model);
    private sealed record Sample(Track Track, float[] Values);
    private sealed record Outlier(Sample Sample, int Comparison, float Similarity, float Mean);
    private sealed record Profile(int Performer, Model Model, float[] Center, Sample[] Examples, List<Outlier> Outliers);
    private readonly Dictionary<int, Track[]> inputs = [];
    private readonly Dictionary<int, Profile[]> profiles = [];

    private bool initialized;

    internal static IQueryable<FaceAppearance> ExistingAppearances(CoveContext db) =>
        db.FaceAppearances.Where(a => a.HostType == FaceAppearanceHostType.Video && db.Videos.Any(v => v.Id == a.HostId)
            || a.HostType == FaceAppearanceHostType.Image && db.Images.Any(i => i.Id == a.HostId));

    public async Task RefreshAsync(CoveContext db, CancellationToken ct)
    {
        // Require an exact, unambiguous track. A single video or even one analysis run can have
        // appearances of several people, and merge operations can change the owning face.
        var query =
            from a in ExistingAppearances(db)
            join f in db.Faces on a.FaceId equals f.Id
            join e in db.Embeddings on new { HostId = a.FaceId, a.SourceKey, a.SourceRunId, a.GroupKey }
                equals new { e.HostId, e.SourceKey, e.SourceRunId, GroupKey = e.Meta!.RootElement.GetProperty("trackKey").GetString() }
            where f.PerformerId != null && !f.Ignored && f.MergedIntoFaceId == null
                && a.SourceRunId != null && a.SourceRunId != "" && a.GroupKey != null && a.GroupKey != ""
                && e.HostType == EmbeddingHostType.Face && e.Modality == EmbeddingModality.Face && !e.IsSemantic
                && e.Meta != null && a.Payload != null
                && e.Meta.RootElement.GetProperty("assetId").GetString() != null
                && e.Meta.RootElement.GetProperty("assetId").GetString() == a.Payload.RootElement.GetProperty("assetId").GetString()
            select new Track(f.PerformerId!.Value, f.Id, a.Id, a.HostType, a.HostId, e.Id, e.UpdatedAt,
                new Model(e.SourceKey, e.Kind, e.KindFamily, e.Dim));

        var tracks = (await query.ToListAsync(ct))
            .GroupBy(t => t.Embedding).Where(g => g.Count() == 1).Select(g => g.First())
            .GroupBy(t => t.Appearance).Where(g => g.Count() == 1).Select(g => g.First())
            .GroupBy(t => t.Performer).ToDictionary(g => g.Key, g => g.OrderBy(t => t.Appearance).ToArray());
        var changed = tracks.Where(p => !inputs.TryGetValue(p.Key, out var old) || !p.Value.SequenceEqual(old)).ToArray();
        if (changed.Length == 0 && tracks.Count == inputs.Count && initialized)
            return;

        foreach (var removed in inputs.Keys.Except(tracks.Keys).ToArray())
            profiles.Remove(removed);
        foreach (var batch in changed.Chunk(32))
        {
            var samples = new List<Sample>();
            var byId = batch.SelectMany(p => p.Value).ToDictionary(t => t.Embedding);
            foreach (var ids in byId.Keys.Chunk(512))
            {
                var rows = await db.Embeddings.Where(e => ids.Contains(e.Id))
                    .Select(e => new { e.Id, e.Vector }).ToListAsync(ct);
                foreach (var row in rows)
                {
                    var track = byId[row.Id];
                    var values = row.Vector.ToArray();
                    if (values.Length == track.Model.Dimensions && Normalize(values))
                        samples.Add(new Sample(track, values));
                }
            }

            var byPerformer = samples.ToLookup(s => s.Track.Performer);
            foreach (var (id, _) in batch)
                profiles[id] = byPerformer[id].GroupBy(s => s.Track.Model)
                    .Where(g => g.Count() >= 3).Select(g => BuildProfile(id, g.Key, g.ToArray(), ct)).ToArray();
        }

        // A newly linked rival can explain a previously unresolved outlier on an unchanged face.
        var findings = Compare(profiles.Values.SelectMany(p => p), ct);
        var saved = await db.Set<FaceAssignmentFinding>().ToListAsync(ct);
        foreach (var row in saved)
        {
            if (!findings.TryGetValue(row.AppearanceId, out var current) || current.PerformerId != row.PerformerId
                || current.EmbeddingId != row.EmbeddingId || current.EmbeddingUpdatedAt != row.EmbeddingUpdatedAt
                || current.HostId != row.HostId || current.HostType != row.HostType
                || current.FaceId != row.FaceId || current.OtherPerformerId != row.OtherPerformerId)
            {
                db.Remove(row);
                continue;
            }

            row.ComparisonId = current.ComparisonId;
            row.OtherAppearanceId = current.OtherAppearanceId;
            row.Margin = current.Margin;
            row.SupportingFiles = current.SupportingFiles;
            findings.Remove(row.AppearanceId);
        }

        db.AddRange(findings.Values);
        await db.SaveChangesAsync(ct);
        inputs.Clear();
        foreach (var pair in tracks)
            inputs.Add(pair.Key, pair.Value);
        initialized = true;
    }

    private static Profile BuildProfile(int id, Model model, Sample[] samples, CancellationToken ct)
    {
        var sum = new float[model.Dimensions];
        foreach (var sample in samples)
            for (var i = 0; i < sum.Length; i++)
                sum[i] += sample.Values[i];

        // Leave each observation out of its own comparison, especially in small clusters.
        var others = new float[sum.Length];
        var ranked = new List<(Sample Sample, float Score, float Mean)>();
        foreach (var sample in samples)
        {
            ct.ThrowIfCancellationRequested();
            for (var i = 0; i < sum.Length; i++)
                others[i] = sum[i] - sample.Values[i];
            var mean = Dot(others, sample.Values) / (samples.Length - 1);
            if (Normalize(others))
                ranked.Add((sample, Dot(others, sample.Values), mean));
        }

        var typical = ranked.Where(s => s.Score >= .45f).OrderByDescending(s => s.Score).ToArray();
        var examples = typical.Select(s => s.Sample).DistinctBy(s => (s.Track.Type, s.Track.Host)).Take(8).ToArray();
        var outliers = new List<Outlier>();
        if (typical.Length > samples.Length / 2)
        {
            foreach (var (sample, score, mean) in ranked)
            {
                if (score >= .55f || typical[0].Score - score < .1f)
                    continue;
                // A rare view can still have excellent independent evidence for the current link.
                if (samples.Any(s => (s.Track.Type != sample.Track.Type || s.Track.Host != sample.Track.Host)
                    && Dot(sample.Values, s.Values) >= .65f))
                    continue;
                outliers.Add(new(sample, typical[0].Sample.Track.Appearance, score, mean));
            }
        }
        Normalize(sum);
        return new Profile(id, model, sum, examples, outliers);
    }

    private static Dictionary<int, FaceAssignmentFinding> Compare(IEnumerable<Profile> profiles, CancellationToken ct)
    {
        var results = new Dictionary<int, FaceAssignmentFinding>();
        foreach (var group in profiles.GroupBy(p => p.Model))
        {
            var alternatives = group.Where(p => p.Examples.Length >= 3).ToArray();
            foreach (var outlier in group.SelectMany(p => p.Outliers))
            {
                var track = outlier.Sample.Track;
                FaceAssignmentFinding? winner = null;
                var runnerUp = float.NegativeInfinity;
                foreach (var rival in alternatives)
                {
                    ct.ThrowIfCancellationRequested();
                    if (rival.Performer == track.Performer)
                        continue;

                    // Compare like with like. The centroid must win, and several actual
                    // observations from independent files must beat the mean own-pair score.
                    var margin = Dot(rival.Center, outlier.Sample.Values) - outlier.Similarity;
                    if (margin < .015f)
                        continue;
                    var count = 0;
                    var best = 0f;
                    var appearance = 0;
                    foreach (var example in rival.Examples)
                    {
                        if (example.Track.Type == track.Type && example.Track.Host == track.Host)
                            continue;
                        var similarity = Dot(example.Values, outlier.Sample.Values);
                        if (similarity < .4f || similarity - outlier.Mean < .02f)
                            continue;
                        count++;
                        if (similarity > best)
                        {
                            best = similarity;
                            appearance = example.Track.Appearance;
                        }
                    }

                    if (count < 3)
                        continue;
                    if (winner != null && margin <= winner.Margin)
                    {
                        runnerUp = Math.Max(runnerUp, margin);
                        continue;
                    }
                    runnerUp = winner?.Margin ?? runnerUp;
                    winner = new FaceAssignmentFinding
                    {
                        EmbeddingId = track.Embedding, EmbeddingUpdatedAt = track.Updated,
                        HostType = track.Type, HostId = track.Host,
                        FaceId = track.Face, AppearanceId = track.Appearance, PerformerId = track.Performer,
                        ComparisonId = outlier.Comparison, OtherPerformerId = rival.Performer,
                        OtherAppearanceId = appearance, SupportingFiles = count, Margin = margin,
                    };
                }
                if (winner != null && winner.Margin - runnerUp >= .03f)
                    results[track.Appearance] = winner;
            }
        }
        return results;
    }

    private static float Dot(float[] a, float[] b)
    {
        var sum = 0f;
        for (var i = 0; i < a.Length; i++)
            sum += a[i] * b[i];
        return sum;
    }

    private static bool Normalize(float[] values)
    {
        var length = MathF.Sqrt(Dot(values, values));
        if (!float.IsFinite(length) || length <= 0)
            return false;
        for (var i = 0; i < values.Length; i++)
            values[i] /= length;
        return true;
    }
}
