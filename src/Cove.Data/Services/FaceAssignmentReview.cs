using System.Collections.Concurrent;
using System.Data;
using System.Numerics;
using System.Runtime.InteropServices;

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
    private sealed record Profile(int Performer, Model Model, float[] Center, Sample[] Examples, List<Outlier> Outliers, List<FaceAssignmentFinding> Concerns);
    private readonly Dictionary<int, Track[]> inputs = [];
    private readonly Dictionary<int, Profile[]> profiles = [];

    private bool initialized;

    internal static IQueryable<FaceAppearance> ExistingAppearances(CoveContext db) =>
        db.FaceAppearances.Where(a => a.HostType == FaceAppearanceHostType.Video && db.Videos.Any(v => v.Id == a.HostId)
            || a.HostType == FaceAppearanceHostType.Image && db.Images.Any(i => i.Id == a.HostId));

    public async Task RefreshAsync(CoveContext db, CancellationToken ct)
    {
        var tracks = await db.Database.CreateExecutionStrategy().ExecuteAsync(() => LoadTracksAsync(db, ct));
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

            // Keep ties stable across database plans and worker restarts. A different
            // flagged track would lose the reviewer’s dismissal.
            var byPerformer = samples.OrderBy(s => s.Track.Appearance).ToLookup(s => s.Track.Performer);
            foreach (var (id, _) in batch)
                profiles[id] = byPerformer[id].GroupBy(s => s.Track.Model)
                    .Where(g => g.Count() >= 3).Select(g => BuildProfile(id, g.Key, g.ToArray(), ct)).ToArray();
        }

        // A newly linked rival can explain a previously unresolved outlier on an unchanged face.
        var findings = Compare(profiles.Values.SelectMany(p => p), ct);
        foreach (var concern in profiles.Values.SelectMany(p => p).SelectMany(p => p.Concerns))
        {
            // Keep a corroborated suggestion scoped to its exact track. Never offer
            // that performer as a replacement for the whole mixed face.
            if (findings.TryGetValue(concern.AppearanceId, out var alternative))
            {
                alternative.Concern = concern.Concern;
                alternative.SampleCount = concern.SampleCount;
                alternative.FileCount = concern.FileCount;
                alternative.Samples = concern.Samples;
                alternative.ComparisonId = concern.ComparisonId;
            }
            else
                findings.Add(concern.AppearanceId, concern);
        }
        var saved = await db.Set<FaceAssignmentFinding>().Include(x => x.Samples).ToListAsync(ct);
        foreach (var row in saved)
        {
            if (!findings.TryGetValue(row.AppearanceId, out var current) || current.PerformerId != row.PerformerId
                || current.EmbeddingId != row.EmbeddingId || current.EmbeddingUpdatedAt != row.EmbeddingUpdatedAt
                || current.HostId != row.HostId || current.HostType != row.HostType
                || current.FaceId != row.FaceId || current.OtherPerformerId != row.OtherPerformerId
                || current.Concern != row.Concern || !SameExamples(row, current))
            {
                db.Remove(row);
                continue;
            }

            row.ComparisonId = current.ComparisonId;
            row.OtherAppearanceId = current.OtherAppearanceId;
            row.SampleCount = current.SampleCount;
            row.FileCount = current.FileCount;
            foreach (var example in row.Samples)
                example.Similarity = current.Samples.Single(s => s.AppearanceId == example.AppearanceId).Similarity;
            row.Margin = current.Margin;
            row.SupportingFiles = current.SupportingFiles;
            findings.Remove(row.AppearanceId);
        }

        // Cached profiles must never share tracked entities with a later worker scope.
        foreach (var finding in findings.Values)
            db.Add(finding.Copy());
        await db.SaveChangesAsync(ct);
        inputs.Clear();
        foreach (var pair in tracks)
            inputs.Add(pair.Key, pair.Value);
        initialized = true;
    }

    private static async Task<Dictionary<int, Track[]>> LoadTracksAsync(CoveContext db, CancellationToken ct)
    {
        // Require an exact, unambiguous track. A single video or even one analysis run can have
        // appearances of several people, and merge operations can change the owning face.
        // Pair the two sides here, not in SQL: PostgreSQL has no statistics for the keys inside the JSON, expects
        // almost no rows, and then reads every appearance of a face again for each of its samples. That took
        // longer than a request may last once a face had thousands of appearances.
        // Both reads share one snapshot, so a move between them cannot hide a track and lose a saved dismissal.
        // Never commit it: Cove treats a commit as a library write and clears its caches.
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var linked = db.Faces.Where(f => f.PerformerId != null && !f.Ignored && f.MergedIntoFaceId == null);
        var appearances = await (
            from a in ExistingAppearances(db)
            join f in linked on a.FaceId equals f.Id
            where a.SourceRunId != null && a.SourceRunId != "" && a.GroupKey != null && a.GroupKey != "" && a.Payload != null
            select new
            {
                Performer = f.PerformerId!.Value, a.FaceId, a.Id, a.HostType, a.HostId, a.SourceKey, a.SourceRunId, a.GroupKey,
                Asset = a.Payload!.RootElement.GetProperty("assetId").GetString(),
            }).ToListAsync(ct);
        var embeddings = await (
            from e in db.Embeddings
            join f in linked on e.HostId equals f.Id
            where e.HostType == EmbeddingHostType.Face && e.Modality == EmbeddingModality.Face && !e.IsSemantic && e.Meta != null
            select new
            {
                e.HostId, e.Id, e.UpdatedAt, e.SourceKey, e.SourceRunId, e.Kind, e.KindFamily, e.Dim,
                Track = e.Meta!.RootElement.GetProperty("trackKey").GetString(),
                Asset = e.Meta.RootElement.GetProperty("assetId").GetString(),
            }).ToListAsync(ct);

        return appearances.Where(a => a.Asset != null)
            .Join(embeddings,
                a => (a.FaceId, a.SourceKey, a.SourceRunId, a.GroupKey, a.Asset),
                e => (FaceId: e.HostId, e.SourceKey, e.SourceRunId, GroupKey: e.Track, e.Asset),
                (a, e) => new Track(a.Performer, a.FaceId, a.Id, a.HostType, a.HostId, e.Id, e.UpdatedAt,
                    new Model(e.SourceKey, e.Kind, e.KindFamily, e.Dim)))
            .GroupBy(t => t.Embedding).Where(g => g.Count() == 1).Select(g => g.First())
            .GroupBy(t => t.Appearance).Where(g => g.Count() == 1).Select(g => g.First())
            .GroupBy(t => t.Performer).ToDictionary(g => g.Key, g => g.OrderBy(t => t.Appearance).ToArray());
    }

    private static bool SameExamples(FaceAssignmentFinding previous, FaceAssignmentFinding next) =>
        previous.Samples.Count == next.Samples.Count && previous.Samples.All(p =>
            next.Samples.Any(n => n.AppearanceId == p.AppearanceId && n.EmbeddingId == p.EmbeddingId
                && n.EmbeddingUpdatedAt == p.EmbeddingUpdatedAt));

    // Build a reference from the best represented linked face. Each file contributes
    // at most one vote, so adjacent tracks in a long video cannot establish consensus.
    private static List<FaceAssignmentFinding> FindDisagreements(Sample[] samples, CancellationToken ct)
    {
        static (FaceAppearanceHostType, int) FileOf(Sample s) => (s.Track.Type, s.Track.Host);
        var faces = samples.GroupBy(s => s.Track.Face).OrderByDescending(g => g.DistinctBy(FileOf).Count())
            .ThenByDescending(g => g.Count()).ThenBy(g => g.Key).ToArray();
        var main = faces[0];
        var files = main.GroupBy(FileOf).ToArray();
        if (files.Length < 3)
            return [];

        var center = new float[samples[0].Values.Length];
        foreach (var file in files)
        {
            var weight = 1f / file.Count();
            foreach (var sample in file)
                for (var i = 0; i < center.Length; i++)
                    center[i] += sample.Values[i] * weight;
        }
        if (!Normalize(center))
            return [];

        var typical = main.Select(s => (Sample: s, Score: Dot(s.Values, center)))
            .Where(x => x.Score >= .55f).OrderByDescending(x => x.Score)
            .Select(x => x.Sample).DistinctBy(FileOf).ToArray();
        if (typical.Length < 3 || typical.Length * 2 <= files.Length)
            return [];

        // Exclude the file under test from its reference, including other tracks on it.
        var sum = new float[center.Length];
        foreach (var s in typical)
            for (var i = 0; i < sum.Length; i++)
                sum[i] += s.Values[i];
        var byFile = typical.ToDictionary(FileOf);
        var reference = new float[center.Length];
        float Score(Sample s)
        {
            byFile.TryGetValue(FileOf(s), out var own);
            for (var i = 0; i < reference.Length; i++)
                reference[i] = sum[i] - (own?.Values[i] ?? 0);
            return Normalize(reference) ? Dot(reference, s.Values) : 0;
        }

        List<FaceAssignmentFinding> findings = [];
        foreach (var face in faces)
        {
            ct.ThrowIfCancellationRequested();
            var fileCount = face.DistinctBy(FileOf).Count();
            if (fileCount < 2)
                continue;
            var ranked = face.Select(s => (Sample: s, Score: Score(s))).OrderBy(x => x.Score).ToArray();
            var low = ranked[0];
            var high = ranked[^1];
            if (low.Score > .10f)
                continue;

            // A strong match and a clear mismatch can coexist in one face. A wholly
            // weak link needs mutually similar observations from different files.
            var mixed = high.Score >= .55f && ranked.Any(x => x.Score >= .55f && FileOf(x.Sample) != FileOf(low.Sample));
            if (!mixed && (face.Key == main.Key || high.Score > .25f || !ranked.Any(x =>
                    FileOf(x.Sample) != FileOf(low.Sample) && Dot(x.Sample.Values, low.Sample.Values) >= .4f)))
                continue;
            // Corroboration by other weak samples can itself be a second identity.
            // Suppress only when a strong reference sample corroborates this view.
            if (typical.Any(s => FileOf(s) != FileOf(low.Sample) && Dot(s.Values, low.Sample.Values) >= .65f))
                continue;

            var track = low.Sample.Track;
            var examples = ranked.Take(3).Concat(ranked.TakeLast(3)).DistinctBy(x => x.Sample.Track.Appearance);
            findings.Add(new FaceAssignmentFinding
            {
                PerformerId = track.Performer, FaceId = track.Face, AppearanceId = track.Appearance,
                EmbeddingId = track.Embedding, EmbeddingUpdatedAt = track.Updated,
                HostType = track.Type, HostId = track.Host,
                ComparisonId = typical.First(s => FileOf(s) != FileOf(low.Sample) && s.Track.Appearance != high.Sample.Track.Appearance).Track.Appearance,
                Concern = mixed ? "mixed" : "weakLink",
                SampleCount = ranked.Length, FileCount = fileCount, Margin = high.Score - low.Score,
                Samples = examples.Select(x => new AssignmentSample
                {
                    AppearanceId = x.Sample.Track.Appearance, EmbeddingId = x.Sample.Track.Embedding,
                    EmbeddingUpdatedAt = x.Sample.Track.Updated, Similarity = x.Score
                }).ToList()
            });
        }
        return findings;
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
            // Each doubtful sample can be compared with every sample of the performer, which is most of the work of
            // a review. Hand them out one by one to a few cores: a sample with a close match stops early and the
            // others do not, so fixed ranges can be uneven. The array keeps their order, so that ties stay stable.
            var doubtful = ranked.Where(r => r.Score < .55f && typical[0].Score - r.Score >= .1f).ToArray();
            var corroborated = new bool[doubtful.Length];
            var options = new ParallelOptions
            {
                CancellationToken = ct, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8),
            };
            Parallel.ForEach(Partitioner.Create(Enumerable.Range(0, doubtful.Length), EnumerablePartitionerOptions.NoBuffering), options,
                i => corroborated[i] = HasCloseMatchElsewhere(doubtful[i].Sample, samples));
            for (var i = 0; i < doubtful.Length; i++)
                if (!corroborated[i])
                    outliers.Add(new(doubtful[i].Sample, typical[0].Sample.Track.Appearance, doubtful[i].Score, doubtful[i].Mean));
        }
        Normalize(sum);
        return new Profile(id, model, sum, examples, outliers, FindDisagreements(samples, ct));
    }

    // A rare view can still have excellent independent evidence for the current link.
    private static bool HasCloseMatchElsewhere(Sample sample, Sample[] samples)
    {
        var (values, type, host) = (sample.Values, sample.Track.Type, sample.Track.Host);
        foreach (var other in samples)
            if (Dot(values, other.Values) >= .65f && (other.Track.Type != type || other.Track.Host != host))
                return true;
        return false;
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

    // One performer can need tens of millions of these per review, so a plain loop is too slow. Do not use the
    // System.Numerics.Tensors package: the host's version would replace the one an extension ships for itself.
    private static float Dot(float[] a, float[] b)
    {
        var left = MemoryMarshal.Cast<float, Vector<float>>(a);
        var right = MemoryMarshal.Cast<float, Vector<float>>(b.AsSpan(0, a.Length));
        var sums = Vector<float>.Zero;
        for (var i = 0; i < left.Length; i++)
            sums += left[i] * right[i];
        var sum = Vector.Sum(sums);
        for (var i = left.Length * Vector<float>.Count; i < a.Length; i++)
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
