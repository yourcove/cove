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
    internal sealed record Model(string Source, string Kind, string? Family, int Dimensions);
    internal sealed record Track(int Performer, int Face, int Appearance, FaceAppearanceHostType Type, int Host,
        int Embedding, DateTime Updated, Model Model);
    private sealed record Sample(Track Track, float[] Values);
    private sealed record Outlier(Sample Sample, float Similarity, float Mean, float Performer = 0);
    private sealed record Profile(int Performer, Model Model, float[] Center, Sample[] Examples, List<Outlier> Outliers,
        List<FaceAssignmentFinding> Weak, List<FaceAssignmentSummary> Faces, Reference Reference);

    /// <summary>
    /// What an appearance is compared with to tell how well it matches the performer. An appearance never vouches for
    /// itself: its own file is taken out of a trusted reference, and its own values out of the sum of every sample.
    /// </summary>
    internal sealed record Reference(Model Model, float[] Sum, IReadOnlyDictionary<(FaceAppearanceHostType, int), int>? EmbeddingByFile)
    {
        /// <summary>The similarity to the performer. <paramref name="own"/> is what the appearance's own file added to the sum.</summary>
        public float Score(float[] values, float[]? own, float[] scratch)
        {
            for (var i = 0; i < scratch.Length; i++)
                scratch[i] = Sum[i] - (own?[i] ?? 0);
            return Normalize(scratch) ? Dot(scratch, values) : 0;
        }
    }

    /// <summary>The references of a performer from the last review, one for each face model.</summary>
    public IReadOnlyList<Reference> ReferencesFor(int performerId) =>
        profiles.TryGetValue(performerId, out var found) ? found.Select(p => p.Reference).ToArray() : [];

    private readonly Dictionary<int, Track[]> inputs = [];
    private readonly Dictionary<int, Profile[]> profiles = [];

    private bool saved;

    internal static IQueryable<FaceAppearance> ExistingAppearances(CoveContext db) =>
        db.FaceAppearances.Where(a => a.HostType == FaceAppearanceHostType.Video && db.Videos.Any(v => v.Id == a.HostId)
            || a.HostType == FaceAppearanceHostType.Image && db.Images.Any(i => i.Id == a.HostId));

    public async Task RefreshAsync(CoveContext db, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                await RefreshOnceAsync(db, ct);
                return;
            }
            catch (DbUpdateException) when (attempt < 3)
            {
                // A move or an analysis replaced a sample or an appearance after it was read. What was compared
                // stays, so another look costs only the performers that changed.
                db.ChangeTracker.Clear();
            }
        }
    }

    // A performer's profiles and the tracks they were built from always change together, so a pass that stops
    // half-way leaves nothing for the next one to undo.
    private async Task RefreshOnceAsync(CoveContext db, CancellationToken ct)
    {
        var tracks = await db.Database.CreateExecutionStrategy().ExecuteAsync(() => LoadTracksAsync(db, null, ct));
        var changed = tracks.Where(p => !inputs.TryGetValue(p.Key, out var old) || !p.Value.SequenceEqual(old)).ToArray();
        var gone = inputs.Keys.Except(tracks.Keys).ToArray();
        if (changed.Length == 0 && gone.Length == 0 && saved)
            return;

        saved = false;
        foreach (var removed in gone)
        {
            profiles.Remove(removed);
            inputs.Remove(removed);
        }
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

            // Keep ties stable across database plans and worker restarts.
            var byPerformer = samples.OrderBy(s => s.Track.Appearance).ToLookup(s => s.Track.Performer);
            foreach (var (id, performerTracks) in batch)
            {
                profiles[id] = byPerformer[id].GroupBy(s => s.Track.Model)
                    .Select(g => BuildProfile(id, g.Key, g.ToArray(), ct)).ToArray();
                inputs[id] = performerTracks;
            }
        }

        // A newly linked rival can explain a previously unresolved outlier on an unchanged face.
        var findings = Compare(profiles.Values.SelectMany(p => p), ct);
        foreach (var weak in profiles.Values.SelectMany(p => p).SelectMany(p => p.Weak))
            findings.TryAdd(weak.AppearanceId, weak);
        await SaveFindingsAsync(db, findings, ct);
        await SaveSummariesAsync(db, profiles.Values.SelectMany(p => p).SelectMany(p => p.Faces), ct);
        await db.SaveChangesAsync(ct);
        saved = true;
    }

    // Each row stands for one appearance, so a move, a new vector or another alternative touches only that row.
    // Cached profiles must never share tracked entities with a later worker scope, so rows are added as copies.
    private static async Task SaveFindingsAsync(CoveContext db, Dictionary<int, FaceAssignmentFinding> findings, CancellationToken ct)
    {
        // A decision outlives the doubt: the row stays, inactive, while the same sample is still on the same face.
        var decided = (await db.Set<FaceAssignmentFinding>().Where(x => x.KeptBy.Any()
                && db.Faces.Any(f => f.Id == x.FaceId && f.PerformerId == x.PerformerId)
                && db.FaceAppearances.Any(a => a.Id == x.AppearanceId && a.FaceId == x.FaceId)
                && db.Embeddings.Any(e => e.Id == x.EmbeddingId && e.UpdatedAt == x.EmbeddingUpdatedAt && e.HostId == x.FaceId))
            .Select(x => x.Id).ToListAsync(ct)).ToHashSet();
        var remaining = new Dictionary<int, FaceAssignmentFinding>(findings);
        foreach (var row in await db.Set<FaceAssignmentFinding>().ToListAsync(ct))
        {
            if (remaining.TryGetValue(row.AppearanceId, out var current) && current.PerformerId == row.PerformerId
                && current.FaceId == row.FaceId && current.HostId == row.HostId && current.HostType == row.HostType
                && current.EmbeddingId == row.EmbeddingId && current.EmbeddingUpdatedAt == row.EmbeddingUpdatedAt)
            {
                row.Active = true;
                row.Similarity = current.Similarity;
                row.OtherPerformerId = current.OtherPerformerId;
                row.OtherAppearanceId = current.OtherAppearanceId;
                row.SupportingFiles = current.SupportingFiles;
                row.Margin = current.Margin;
                remaining.Remove(row.AppearanceId);
            }
            else if (decided.Contains(row.Id) && !remaining.ContainsKey(row.AppearanceId))
                row.Active = false;
            else
                db.Remove(row);
        }
        foreach (var finding in remaining.Values)
            db.Add(finding.Copy());
    }

    private static async Task SaveSummariesAsync(CoveContext db, IEnumerable<FaceAssignmentSummary> faces, CancellationToken ct)
    {
        // A face can have samples of several models. No sample is in two of them, so the counts add up.
        var current = new Dictionary<int, FaceAssignmentSummary>();
        foreach (var face in faces)
        {
            if (!current.TryGetValue(face.FaceId, out var known))
            {
                current.Add(face.FaceId, face.Copy());
                continue;
            }
            known.ComparedCount += face.ComparedCount;
            if (face.HasReference && !known.HasReference || known.Concern == null && face.Concern != null)
                known.ReferenceAppearanceId = face.ReferenceAppearanceId;
            known.HasReference |= face.HasReference;
            if (known.Concern != FaceAssignmentConcerns.Mixed)
                known.Concern = face.Concern ?? known.Concern;
        }

        foreach (var row in await db.Set<FaceAssignmentSummary>().ToListAsync(ct))
        {
            if (current.Remove(row.FaceId, out var face))
                db.Entry(row).CurrentValues.SetValues(face);
            else
                db.Remove(row);
        }
        db.AddRange(current.Values);
    }

    /// <summary>The appearances that can be compared, by performer, or those of one face.</summary>
    internal static async Task<Dictionary<int, Track[]>> LoadTracksAsync(CoveContext db, int? faceId, CancellationToken ct)
    {
        // Require an exact, unambiguous track. A single video or even one analysis run can have
        // appearances of several people, and merge operations can change the owning face.
        // Pair the two sides here, not in SQL: PostgreSQL has no statistics for the keys inside the JSON, expects
        // almost no rows, and then reads every appearance of a face again for each of its samples. That took
        // longer than a request may last once a face had thousands of appearances.
        // Both reads share one snapshot, so a move between them cannot hide a track and lose a saved dismissal.
        // Never commit it: Cove treats a commit as a library write and clears its caches.
        await using var snapshot = await db.Database.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        var linked = db.Faces.Where(f => f.PerformerId != null && !f.Ignored && f.MergedIntoFaceId == null
            && (faceId == null || f.Id == faceId));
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

    // Build a reference from the best represented linked face. Each file contributes
    // at most one vote, so adjacent tracks in a long video cannot establish consensus.
    private static Sample[]? FindTypical(Sample[] samples)
    {
        var faces = samples.GroupBy(s => s.Track.Face).OrderByDescending(g => g.DistinctBy(FileOf).Count())
            .ThenByDescending(g => g.Count()).ThenBy(g => g.Key).ToArray();
        var main = faces[0];
        var files = main.GroupBy(FileOf).ToArray();
        if (files.Length < 3)
            return null;

        var center = new float[samples[0].Values.Length];
        foreach (var file in files)
        {
            var weight = 1f / file.Count();
            foreach (var sample in file)
                for (var i = 0; i < center.Length; i++)
                    center[i] += sample.Values[i] * weight;
        }
        if (!Normalize(center))
            return null;

        var typical = main.Select(s => (Sample: s, Score: Dot(s.Values, center)))
            .Where(x => x.Score >= .55f).OrderByDescending(x => x.Score)
            .Select(x => x.Sample).DistinctBy(FileOf).ToArray();
        return typical.Length < 3 || typical.Length * 2 <= files.Length ? null : typical;
    }

    private static (FaceAppearanceHostType, int) FileOf(Sample s) => (s.Track.Type, s.Track.Host);

    // Judge each face as a whole, then list its weak appearances one by one.
    private static void FindDisagreements(Sample[] samples, Sample[] typical, Func<Sample, float> score,
        List<FaceAssignmentFinding> weak, Dictionary<int, FaceAssignmentSummary> summaries, CancellationToken ct)
    {
        foreach (var face in samples.GroupBy(s => s.Track.Face))
        {
            ct.ThrowIfCancellationRequested();
            if (face.DistinctBy(FileOf).Count() < 2)
                continue;
            var ranked = face.Select(s => (Sample: s, Score: score(s))).OrderBy(x => x.Score).ToArray();
            if (ranked[0].Score > FaceAssignmentLimits.Suspicious)
                continue;

            // Corroboration by other weak samples can itself be a second identity.
            // Leave a sample out only when a strong reference sample corroborates this view.
            var candidates = ranked.TakeWhile(x => x.Score <= FaceAssignmentLimits.Stored).ToArray();
            var corroborated = HaveCloseMatchElsewhere(candidates.Select(x => x.Sample).ToArray(), typical, ct);
            var doubtful = candidates.Where((_, i) => !corroborated[i]).ToArray();
            if (doubtful.Length == 0 || doubtful[0].Score > FaceAssignmentLimits.Suspicious)
                continue;

            // A strong match and a clear mismatch can coexist in one face. A wholly
            // weak link needs mutually similar observations from different files.
            var low = doubtful[0];
            var high = ranked[^1];
            var mixed = ranked.Any(x => x.Score >= FaceAssignmentLimits.StrongMatch && FileOf(x.Sample) != FileOf(low.Sample));
            if (!mixed && (face.Key == typical[0].Track.Face || high.Score > FaceAssignmentLimits.Stored || !ranked.Any(x =>
                    FileOf(x.Sample) != FileOf(low.Sample) && Dot(x.Sample.Values, low.Sample.Values) >= FaceAssignmentLimits.SamePerson)))
                continue;

            var summary = summaries[face.Key];
            summary.Concern = mixed ? FaceAssignmentConcerns.Mixed : FaceAssignmentConcerns.WeakLink;
            summary.ReferenceAppearanceId = typical.First(s => FileOf(s) != FileOf(low.Sample)
                && s.Track.Appearance != high.Sample.Track.Appearance).Track.Appearance;
            weak.AddRange(doubtful.Select(x => FindingFor(x.Sample.Track, x.Score)));
        }
    }

    private static FaceAssignmentFinding FindingFor(Track track, float similarity) => new()
    {
        PerformerId = track.Performer, FaceId = track.Face, AppearanceId = track.Appearance,
        EmbeddingId = track.Embedding, EmbeddingUpdatedAt = track.Updated,
        HostType = track.Type, HostId = track.Host, Similarity = similarity,
    };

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
            var doubtful = ranked.Where(r => r.Score < .55f && typical[0].Score - r.Score >= .1f).ToArray();
            var corroborated = HaveCloseMatchElsewhere(doubtful.Select(d => d.Sample).ToArray(), samples, ct);
            for (var i = 0; i < doubtful.Length; i++)
                if (!corroborated[i])
                    outliers.Add(new(doubtful[i].Sample, doubtful[i].Score, doubtful[i].Mean));
        }

        var trusted = FindTypical(samples);
        Reference reference;
        Func<Sample, float> score;
        var scratch = new float[sum.Length];
        if (trusted != null)
        {
            // Exclude the file under test from its reference, including other tracks on it.
            var total = new float[sum.Length];
            foreach (var s in trusted)
                for (var i = 0; i < total.Length; i++)
                    total[i] += s.Values[i];
            var byFile = trusted.ToDictionary(FileOf);
            reference = new Reference(model, total, trusted.ToDictionary(FileOf, s => s.Track.Embedding));
            score = s => reference.Score(s.Values, byFile.GetValueOrDefault(FileOf(s))?.Values, scratch);
        }
        else
        {
            reference = new Reference(model, (float[])sum.Clone(), null);
            score = s => reference.Score(s.Values, s.Values, scratch);
        }

        var example = trusted?[0] ?? (typical.Length > 0 ? typical[0].Sample : null);
        var summaries = samples.GroupBy(s => s.Track.Face).ToDictionary(g => g.Key, g => new FaceAssignmentSummary
        {
            FaceId = g.Key, PerformerId = id, ComparedCount = g.Count(), HasReference = trusted != null,
            ReferenceAppearanceId = example?.Track.Appearance,
        });
        List<FaceAssignmentFinding> weak = [];
        if (trusted != null)
            FindDisagreements(samples, trusted, score, weak, summaries, ct);
        // One scale for every appearance of a face, whichever check found it.
        outliers = outliers.ConvertAll(o => o with { Performer = score(o.Sample) });
        Normalize(sum);
        return new Profile(id, model, sum, examples, outliers, weak, summaries.Values.ToList(), reference);
    }

    // Each doubtful sample can be compared with every sample of the performer, which is most of the work of
    // a review. Hand them out one by one to a few cores: a sample with a close match stops early and the
    // others do not, so fixed ranges can be uneven. The array keeps their order, so that ties stay stable.
    private static bool[] HaveCloseMatchElsewhere(Sample[] doubtful, Sample[] samples, CancellationToken ct)
    {
        var corroborated = new bool[doubtful.Length];
        var options = new ParallelOptions
        {
            CancellationToken = ct, MaxDegreeOfParallelism = Math.Clamp(Environment.ProcessorCount / 2, 1, 8),
        };
        Parallel.ForEach(Partitioner.Create(Enumerable.Range(0, doubtful.Length), EnumerablePartitionerOptions.NoBuffering), options,
            i => corroborated[i] = HasCloseMatchElsewhere(doubtful[i], samples));
        return corroborated;
    }

    // A rare view can still have excellent independent evidence for the current link.
    private static bool HasCloseMatchElsewhere(Sample sample, Sample[] samples)
    {
        var (values, type, host) = (sample.Values, sample.Track.Type, sample.Track.Host);
        foreach (var other in samples)
            if (Dot(values, other.Values) >= FaceAssignmentLimits.Corroborated && (other.Track.Type != type || other.Track.Host != host))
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
                    winner = FindingFor(track, outlier.Performer);
                    winner.OtherPerformerId = rival.Performer;
                    winner.OtherAppearanceId = appearance;
                    winner.SupportingFiles = count;
                    winner.Margin = margin;
                }
                if (winner != null && winner.Margin - runnerUp >= .03f)
                    results[track.Appearance] = winner;
            }
        }
        return results;
    }

    // One performer can need tens of millions of these per review, so a plain loop is too slow. Do not use the
    // System.Numerics.Tensors package: the host's version would replace the one an extension ships for itself.
    internal static float Dot(float[] a, float[] b)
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

    internal static bool Normalize(float[] values)
    {
        var length = MathF.Sqrt(Dot(values, values));
        if (!float.IsFinite(length) || length <= 0)
            return false;
        for (var i = 0; i < values.Length; i++)
            values[i] /= length;
        return true;
    }
}
