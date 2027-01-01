using Microsoft.EntityFrameworkCore.Diagnostics;
using System.Data.Common;
using Cove.Core.Interfaces;
using Cove.Core.Entities;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;

namespace Cove.Tests;

public sealed class FullTextSearchQueryShapeTests
{
    [Theory]
    [InlineData(100_000)]
    [InlineData(0)]
    [RequiresPostgres]
    public async Task ImageSearch_TestsTheImageRowInsteadOfCollectingMatchingIds(int pathThreshold)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        db.Images.Add(new Image
        {
            Files = { new ImageFile { Basename = "blue.jpg", ParentFolder = new Folder { Path = "/library" }, Format = "jpg" } },
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new ImageRepository(db) { PathSubqueryThreshold = pathThreshold };
        var query = (await repository.ApplyImageSearchAsync(db.Images, "blue", TestContext.Current.CancellationToken)).Query;
        var sql = query.Select(image => image.Id).ToQueryString();

        Assert.Single(await query.ToArrayAsync(TestContext.Current.CancellationToken));
        Assert.Equal(1, sql.Split("FROM images").Length - 1);
        Assert.DoesNotContain("UNION", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("FROM image_tags", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("FROM image_performers", sql, StringComparison.Ordinal);
        // Neither the resolved path matches nor, when there are too many to send, the paths on the row read the files.
        Assert.DoesNotContain("FROM files", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(100_000)]
    [InlineData(0)]
    [RequiresPostgres]
    public async Task ImageSearch_NeedsEveryWordInThePathOfOneFile(int pathThreshold)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        var folder = new Folder { Path = "/library" };
        // Written as one word each, so only the path match can find them and not the text search.
        ImageFile File(string name) => new() { Basename = name, ParentFolder = folder, Format = "jpg" };
        db.Images.AddRange(
            new Image { Title = "one file", Files = { File("xblueysky1.jpg") } },
            new Image { Title = "both in one of two", Files = { File("xblueysky2.jpg"), File("other.jpg") } },
            new Image { Title = "split over two", Files = { File("xblue3.jpg"), File("ysky3.jpg") } });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new ImageRepository(db) { PathSubqueryThreshold = pathThreshold };
        var query = (await repository.ApplyImageSearchAsync(db.Images, "BLUE sky", TestContext.Current.CancellationToken)).Query;

        Assert.Equal(["both in one of two", "one file"], await query.OrderBy(image => image.Title).Select(image => image.Title!).ToArrayAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void SharedRelationshipAndPathSearch_UnionsCandidateIdsInsteadOfDistinctEntityRows()
    {
        using var db = CreatePostgresContext();
        var audioBase = db.Audios.Where(audio => audio.Id > 100);
        var text = FullTextSearchHelpers.Apply(db, audioBase, "needle");
        var relational = FullTextSearchHelpers.ApplyRelationalMatches(text, audioBase, "needle",
            tagSelectors: [audio => audio.AudioTags.Where(link => link.Tag != null).Select(link => link.Tag!)],
            performerSelectors: [audio => audio.AudioPerformers.Where(link => link.Performer != null).Select(link => link.Performer!)]);
        var query = FullTextSearchHelpers.ApplyFilePathMatch(relational, audioBase, "needle", audio => audio.Files);

        var sql = query.Select(audio => audio.Id).ToQueryString();

        Assert.Contains("FROM audio_tags AS", sql, StringComparison.Ordinal);
        Assert.Contains("FROM audio_performers AS", sql, StringComparison.Ordinal);
        Assert.Contains("FROM files AS", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("SELECT DISTINCT", sql, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"Details\",", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void ExplicitRelevanceSort_OrdersExactTitleBeforeFullTextRank()
    {
        using var db = CreatePostgresContext();
        var query = FullTextSearchHelpers.OrderByExactThenRelevance(
            db,
            db.Images,
            "needle",
            image => image.Title,
            phraseSelectors: [image => image.Title, image => image.Details]);

        var sql = query.Select(image => image.Id).ToQueryString();
        Assert.True(FullTextSearchHelpers.ShouldOrderByRelevance(db, "needle", "relevance"));
        Assert.Contains("ORDER BY i.\"Title\" IS NOT NULL AND lower(i.\"Title\") = 'needle' DESC", sql, StringComparison.Ordinal);
        var phraseIndex = sql.IndexOf("lower(i.\"Details\")", StringComparison.Ordinal);
        var rankIndex = sql.IndexOf("ts_rank", StringComparison.OrdinalIgnoreCase);
        Assert.True(phraseIndex >= 0, "Expected an exact phrase predicate in generated SQL.");
        Assert.True(rankIndex > phraseIndex, "Expected exact phrase ordering before full-text rank.");
        Assert.Contains("ts_rank", sql, StringComparison.OrdinalIgnoreCase);
    }

    // A search with no sort chosen is ordered by relevance. Reading the links or files again to order the matches ran
    // once for every match, and sorting without the subquery let PostgreSQL walk the sort's index past most images.
    [Theory]
    [InlineData(null)]
    [InlineData("path")]
    [InlineData("updated_at")]
    [RequiresPostgres]
    public async Task SearchedImagePage_SortsOnlyTheMatchesFoundFirst(string? sort)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        var commands = new CommandTexts();
        await using var db = database.CreateContext(options => options.AddInterceptors(commands));
        db.Images.Add(new Image { Title = "Needle", ImageTags = { new ImageTag { Tag = new Tag { Name = "Needle" } } } });
        await db.SaveChangesAsync(ct);
        commands.Texts.Clear();

        var (items, total) = await new ImageRepository(db).FindAsync(null, new FindFilter { Q = "needle", Page = 1, PerPage = 5, Sort = sort }, ct);

        Assert.Single(items);
        Assert.Equal(1, total);
        var page = commands.Texts.First(sql => sql.Contains("= ANY", StringComparison.Ordinal) && sql.Contains("LIMIT", StringComparison.Ordinal)
            && sql.Contains("OFFSET", StringComparison.Ordinal));
        var subqueryEnd = page.IndexOf(") AS ", StringComparison.Ordinal);
        Assert.InRange(page.IndexOf("OFFSET", StringComparison.Ordinal), 0, subqueryEnd);
        Assert.True(page.LastIndexOf("ORDER BY", StringComparison.Ordinal) > subqueryEnd, page);
        Assert.DoesNotContain("FROM image_tags", page, StringComparison.Ordinal);
        Assert.DoesNotContain("FROM image_performers", page, StringComparison.Ordinal);
        Assert.DoesNotContain("FROM files", page, StringComparison.Ordinal);
    }

    private sealed class CommandTexts : DbCommandInterceptor
    {
        public List<string> Texts { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Texts.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

    [Theory]
    [InlineData(100_000)]
    [InlineData(0)]
    [RequiresPostgres]
    public async Task ImageSearch_MatchesTextRelationshipsAndPaths(int pathThreshold)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();

        var folder = new Folder { Path = "/library" };
        db.Images.AddRange(
            new Image { Title = "Needle title" },
            new Image { Title = "Tag relation", ImageTags = { new ImageTag { Tag = new Tag { Name = "Needle" } } } },
            new Image { Title = "Tag alias relation", ImageTags = { new ImageTag { Tag = new Tag { Name = "Other", Aliases = { new TagAlias { Alias = "sharp needle" } } } } } },
            new Image { Title = "Tag containing the word", ImageTags = { new ImageTag { Tag = new Tag { Name = "Needlework" } } } },
            new Image { Title = "Performer relation", ImagePerformers = { new ImagePerformer { Performer = new Performer { Name = "Needle Artist" } } } },
            new Image
            {
                Title = "Path relation",
                Files = { new ImageFile { Basename = "needle.jpg", Path = "/library/needle.jpg", ParentFolder = folder, Format = "jpg" } },
            },
            new Image { Title = "Unrelated" });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var imageBase = db.Images.AsNoTracking().Where(image => image.Title != "Unrelated");
        var repository = new ImageRepository(db) { PathSubqueryThreshold = pathThreshold };
        var query = (await repository.ApplyImageSearchAsync(imageBase, "needle", TestContext.Current.CancellationToken)).Query;

        var titles = await query.OrderBy(image => image.Title).Select(image => image.Title!).ToArrayAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["Needle title", "Path relation", "Performer relation", "Tag alias relation", "Tag relation"], titles);

        var restricted = (await repository.ApplyImageSearchAsync(
            db.Images.Where(image => image.Title == "Unrelated"), "needle", TestContext.Current.CancellationToken)).Query;
        Assert.Empty(await restricted.ToArrayAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    [RequiresPostgres]
    public async Task ImageRelevanceOrdering_PrioritizesExactThenPartialRelationshipsBeforePathMatches()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();

        var folder = new Folder { Path = "/library" };
        db.Images.AddRange(
            new Image { Title = "First", ImagePerformers = { new ImagePerformer { Performer = new Performer { Name = "Needle" } } } },
            new Image { Title = "Second", ImagePerformers = { new ImagePerformer { Performer = new Performer { Name = "Needle Artist" } } } },
            new Image
            {
                Title = "Third",
                Files = { new ImageFile { Basename = "needle.jpg", Path = "/library/needle.jpg", ParentFolder = folder, Format = "jpg" } },
            });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new ImageRepository(db);
        var candidates = (await repository.ApplyImageSearchAsync(db.Images.AsNoTracking(), "needle", TestContext.Current.CancellationToken)).Query;
        var ordered = await repository.ApplyImageRelevanceOrderingAsync(candidates, "needle", TestContext.Current.CancellationToken);

        var titles = await ordered.Select(image => image.Title!).ToArrayAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["First", "Second", "Third"], titles);
    }

    [Fact]
    [RequiresPostgres]
    public async Task VideoRelevanceOrdering_PrioritizesExactThenPartialRelationshipsBeforePathMatches()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();

        var folder = new Folder { Path = "/library" };
        db.Videos.AddRange(
            new Video { Title = "First", VideoPerformers = { new VideoPerformer { Performer = new Performer { Name = "Needle" } } } },
            new Video { Title = "Second", VideoPerformers = { new VideoPerformer { Performer = new Performer { Name = "Needle Artist" } } } },
            new Video
            {
                Title = "Third",
                Files = { new VideoFile { Basename = "needle.mp4", Path = "/library/needle.mp4", ParentFolder = folder, Format = "mp4" } },
            });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new VideoRepository(db);
        var candidates = await repository.ApplyVideoSearchAsync(db.Videos.AsNoTracking(), "needle", TestContext.Current.CancellationToken);
        var ordered = await repository.ApplyVideoRelevanceOrderingAsync(candidates, "needle", TestContext.Current.CancellationToken);

        var titles = await ordered.Select(video => video.Title!).ToArrayAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["First", "Second", "Third"], titles);
    }

    [Fact]
    [RequiresPostgres]
    public async Task VideoRelevanceOrdering_PrioritizesContiguousEntityPhraseBeforeScatteredTerms()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();

        db.Videos.AddRange(
            new Video
            {
                Title = "Exact phrase",
                Details = "The query has my soft pink phrase together.",
                UpdatedAt = new DateTime(2020, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            },
            new Video
            {
                Title = "Scattered terms",
                Details = "My example has soft words separated from pink ones.",
                UpdatedAt = new DateTime(2021, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new VideoRepository(db);
        var candidates = await repository.ApplyVideoSearchAsync(db.Videos.AsNoTracking(), "my soft pink", TestContext.Current.CancellationToken);
        var ordered = await repository.ApplyVideoRelevanceOrderingAsync(candidates, "my soft pink", TestContext.Current.CancellationToken);

        var titles = await ordered.Select(video => video.Title!).ToArrayAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["Exact phrase", "Scattered terms"], titles);
    }

    private static CoveContext CreatePostgresContext()
    {
        var options = new DbContextOptionsBuilder<CoveContext>()
            .UseNpgsql(
                "Host=localhost;Database=query_shape;Username=query_shape;Password=query_shape",
                npgsql => npgsql.UseVector())
            .Options;

        return new CoveContext(options);
    }
}
