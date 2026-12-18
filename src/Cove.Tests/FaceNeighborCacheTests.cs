using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Services;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;
using Pgvector;

namespace Cove.Tests;

[RequiresPostgres]
public sealed class FaceNeighborCacheTests
{
    private static Embedding Sample(int face, float y) => new()
    {
        HostType = EmbeddingHostType.Face, HostId = face, KindFamily = "face.v1",
        Kind = "face.embed.v1", SourceKey = "model", Modality = EmbeddingModality.Face,
        Dim = 2, Vector = new Vector(new[] { 1f, y }),
    };

    private static Task<IReadOnlyList<EmbeddingSearchResult>> Search(CoveContext db, Embedding source, CancellationToken ct)
        => new EmbeddingService(db, []).KnnAsync(source.Vector, 40, new EmbeddingSearchOptions
        {
            HostType = source.HostType, ExcludeHostId = source.HostId, KindFamily = source.KindFamily,
            Modality = source.Modality, IsSemantic = source.IsSemantic, SourceKey = source.SourceKey,
        }, ct);

    [Fact]
    public void NavigationReplacesOutstandingLookahead()
    {
        var queue = new FaceReviewWarmup();
        queue.Enqueue([1], [2]);
        Assert.True(queue.TryRead(out var visible));
        Assert.Equal([1], visible);
        queue.Enqueue([3], [4]);
        queue.Enqueue([5], []);
        Assert.True(queue.TryRead(out visible));
        Assert.Equal([5], visible);
        Assert.False(queue.TryRead(out _));
    }

    [Fact]
    public async Task IdleWarmupPrioritizesConfidenceAndSkipsCachedIgnoredAndMissingSources()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = database.CreateContext();
        db.Faces.AddRange(new Face { Id = 1 }, new Face { Id = 2, TopSuggestionConfidence = 80 },
            new Face { Id = 3, Ignored = true }, new Face { Id = 4 });
        db.Embeddings.AddRange(Sample(1, 0), Sample(2, 1), Sample(3, 2));
        await db.SaveChangesAsync(ct);
        var warmup = new FaceReviewWarmup();
        Assert.Equal(new[] { 2 }, await warmup.NextMissingAsync(db, ct));
        await FaceNeighborBatch.FillAsync(db, [2], ct);
        Assert.Equal(new[] { 1 }, await warmup.NextMissingAsync(db, ct));
        Assert.Empty(await new FaceReviewWarmup().NextMissingAsync(db, ct));
    }

    [Fact]
    public async Task IdleCursorContinuesPastFullBatchesAndWindowsWithoutSkippingSources()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = database.CreateContext();
        db.Faces.AddRange(Enumerable.Range(1, 281).Select(id => new Face { Id = id, TopSuggestionConfidence = 80 }));
        db.Embeddings.AddRange(Enumerable.Range(1, 25).Select(id => Sample(id, 1)));
        db.Embeddings.Add(Sample(281, 1));
        await db.SaveChangesAsync(ct);
        var warmup = new FaceReviewWarmup();
        Assert.Equal(Enumerable.Range(1, 24), await warmup.NextMissingAsync(db, ct));
        Assert.Equal(new[] { 25 }, await warmup.NextMissingAsync(db, ct));
        Assert.Equal(new[] { 281 }, await warmup.NextMissingAsync(db, ct));
        Assert.Empty(await warmup.NextMissingAsync(db, ct));
    }

    [Fact]
    public async Task ColdBatchMatchesSingleSearchIncludingTiesFiltersAndSameFaceExclusions()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = database.CreateContext();
        db.Faces.AddRange(Enumerable.Range(1, 60).Select(id => new Face { Id = id, Ignored = id == 3 }));
        var sources = new[] { Sample(1, 0), Sample(2, 1) };
        db.Embeddings.AddRange(sources);
        db.Embeddings.Add(Sample(3, 5));
        db.Embeddings.AddRange(Enumerable.Range(4, 57).Select(id => Sample(id, id % 6)));
        var foreign = Sample(5, 0);
        foreign.SourceKey = "another model";
        db.Embeddings.Add(foreign);
        await db.SaveChangesAsync(ct);
        var expected = new List<int[]>();
        foreach (var source in sources)
            expected.Add((await Search(db, source, ct)).Select(r => r.Embedding.Id).ToArray());
        await db.Database.ExecuteSqlRawAsync("TRUNCATE face_neighbor_cache", ct);

        Assert.Equal(2, await FaceNeighborBatch.FillAsync(db, [1, 2, 3], ct));
        Assert.Equal(0, await FaceNeighborBatch.FillAsync(db, [1, 2, 3], ct));
        for (var i = 0; i < sources.Length; i++)
            Assert.Equal(expected[i], (await Search(db, sources[i], ct)).Select(r => r.Embedding.Id).ToArray());
    }

    [Fact]
    public void ReusesOnlyCompleteHistoryWithUnchangedSourceAndWinners()
    {
        var search = new FaceNeighborSearch
        {
            SourceId = 1, Neighbors = [2, 3], Revision = 8, CachedRevision = 8,
        };
        Assert.Same(search.Neighbors, search.Candidates());
        search.Revision = 10;
        Assert.Null(search.Candidates()); // journal rolled over
        search.Changes = [4, 5];
        Assert.Equal(new[] { 2, 3, 4, 5 }, search.Candidates());
        search.Changes = [2, 5];
        Assert.Null(search.Candidates());
        // A concurrent cold search could publish after the source update evicted the old row.
        search.Changes = [1, 5];
        Assert.Null(search.Candidates());
    }

    [Fact]
    public async Task ReusesOnlyUnlinkedSourcesAndKeepsLinkedNeighbors()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = database.CreateContext();
        // The API test reset truncates every table, including the revision singleton.
        await db.Database.ExecuteSqlRawAsync("TRUNCATE face_neighbor_revision", ct);
        var face = new Face { Id = 1 };
        db.Faces.AddRange(face, new Face { Id = 2 });
        db.Performers.Add(new Performer { Id = 1, Name = "Performer" });
        var source = Sample(1, 0);
        var neighbor = Sample(2, 1);
        db.Embeddings.AddRange(source, neighbor);
        await db.SaveChangesAsync(ct);

        Task<int> Count() => db.Database.SqlQueryRaw<int>("SELECT count(*)::int AS \"Value\" FROM face_neighbor_cache").SingleAsync(ct);
        var cold = Assert.Single(await Search(db, source, ct));
        Assert.Equal(1, await Count());
        var warm = Assert.Single(await Search(db, source, ct));
        Assert.Equal(cold.Distance, warm.Distance);
        face.PerformerId = 1;
        await db.SaveChangesAsync(ct);
        Assert.Equal(0, await Count());
        Assert.Single(await Search(db, source, ct));
        Assert.Equal(0, await Count());
        Assert.Equal(source.Id, Assert.Single(await Search(db, neighbor, ct)).Embedding.Id);
        Assert.Equal(1, await Count());
        await db.Faces.Where(f => f.Id == 2).ExecuteUpdateAsync(set => set.SetProperty(f => f.Ignored, true), ct);
        Assert.Equal(0, await Count());
    }

    [Fact]
    public async Task RefreshesExactTopFortyAfterInsertReplacementMoveAndDeletion()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = database.CreateContext();
        db.Faces.AddRange(Enumerable.Range(1, 43).Select(id => new Face { Id = id }));
        var rows = Enumerable.Range(1, 42).Select(id => Sample(id, id - 1)).ToArray();
        db.Embeddings.AddRange(rows);
        await db.SaveChangesAsync(ct);

        async Task<int[]> Hosts() => (await Search(db, rows[0], ct)).Select(r => r.Embedding.HostId).ToArray();
        var original = Enumerable.Range(2, 40).ToArray();
        Assert.Equal(original, await Hosts());
        var added = Sample(43, 0.1f);
        db.Embeddings.Add(added);
        await db.SaveChangesAsync(ct);
        Assert.Equal(new[] { 43 }.Concat(original.Take(39)), await Hosts());
        added.Vector = new Vector(new[] { 1f, 50f });
        await db.SaveChangesAsync(ct);
        Assert.Equal(original, await Hosts());
        rows[1].HostId = 1;
        await db.SaveChangesAsync(ct);
        Assert.Equal(Enumerable.Range(3, 40), await Hosts());
        await db.Database.ExecuteSqlInterpolatedAsync(
            $"UPDATE embeddings SET \"Id\" = 500, \"SourceKey\" = 'other' WHERE \"Id\" = {rows[2].Id}", ct);
        Assert.Equal(Enumerable.Range(4, 40), await Hosts());
        db.Remove(rows[3]);
        await db.SaveChangesAsync(ct);
        Assert.Equal(Enumerable.Range(5, 39), await Hosts());
    }
}
