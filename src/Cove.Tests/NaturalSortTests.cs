using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;
using Pgvector.EntityFrameworkCore;

namespace Cove.Tests;

public class NaturalSortTests
{
    [Fact]
    public void KeyTranslatesToNaturalCollationOnPostgres()
    {
        using var context = CreatePostgresContext();

        var sql = context.Studios.IgnoreQueryFilters()
            .OrderBy(studio => NaturalSort.Key(studio.Name))
            .Select(studio => studio.Id)
            .ToQueryString();

        Assert.Contains($"ORDER BY s.\"Name\" COLLATE {NaturalSort.CollationName}", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void CompoundStringClauseUsesNaturalCollationOnPostgres()
    {
        using var context = CreatePostgresContext();
        var compound = CompoundSortQuery<Video>.Create(
            context,
            context.Videos.IgnoreQueryFilters(),
            userId: null,
            affinityHostType: null,
            ratingHostType: null,
            includeAffinity: false,
            includeRating: false);
        compound.Append(video => video.UpdatedAt, descending: true);
        compound.Append(video => video.Title, descending: false);

        var sql = compound.Finish(video => video.Id, descending: true).Select(video => video.Id).ToQueryString();

        Assert.Contains($"v.\"Title\" COLLATE {NaturalSort.CollationName}", sql, StringComparison.Ordinal);
        Assert.DoesNotContain($"\"UpdatedAt\" COLLATE", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void PostgresModelDeclaresTheNaturalCollation()
    {
        using var context = CreatePostgresContext();

        var script = context.Database.GenerateCreateScript();

        Assert.Contains($"CREATE COLLATION {NaturalSort.CollationName}", script, StringComparison.Ordinal);
        Assert.Contains(NaturalSort.IcuLocale, script, StringComparison.Ordinal);
        Assert.Contains($"CREATE INDEX \"IX_images_MinPath_natural\" ON images (\"MinPath\" COLLATE {NaturalSort.CollationName})", script, StringComparison.Ordinal);
    }

    [Fact]
    [RequiresPostgres]
    public async Task KeyOrdersDigitRunsByValueOnPostgres()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var context = database.CreateContext();
        context.Studios.AddRange(
            new Studio { Name = "b" },
            new Studio { Name = "Studio 10" },
            new Studio { Name = "a" },
            new Studio { Name = "Studio 2" });
        await context.SaveChangesAsync(ct);

        var names = await context.Studios.IgnoreQueryFilters()
            .OrderBy(studio => NaturalSort.Key(studio.Name))
            .Select(studio => studio.Name)
            .ToListAsync(ct);

        Assert.Equal(["a", "b", "Studio 2", "Studio 10"], names);
    }

    // An untitled image sorts under the file name in its first path; one inside an archive keeps the folders
    // within the archive. Images with no name at all come last both ways, alike in single and compound sorts.
    [Theory]
    [InlineData(Cove.Core.Enums.SortDirection.Asc, new[] { "photo 2", "pack", "photo 10", "titled", "nameless" })]
    [InlineData(Cove.Core.Enums.SortDirection.Desc, new[] { "titled", "photo 10", "pack", "photo 2", "nameless" })]
    [RequiresPostgres]
    public async Task ImageTitleSort_OrdersByTitleOrFirstFileNameAndPutsNamelessLast(Cove.Core.Enums.SortDirection direction, string[] expected)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var context = database.CreateContext();
        context.Images.AddRange(
            new Image { Code = "nameless" },
            new Image { Code = "photo 10", Title = "", Files = [ImageFile("/library/a", "photo 10.jpg")] },
            new Image { Code = "titled", Title = "Sunset", Files = [ImageFile("/library/b", "aaa.jpg")] },
            new Image { Code = "photo 2", Files = [ImageFile("/library/z", "photo 2.jpg"), ImageFile("/library/zz", "zebra.jpg")] },
            new Image { Code = "pack", Files = [ImageFile("/library/c/set.zip#virtual", "Photo 5/zzz.jpg")] });
        await context.SaveChangesAsync(ct);
        var repository = new ImageRepository(context);

        var single = await repository.FindAsync(null, new FindFilter { Sort = "title", Direction = direction }, ct);
        var compound = await repository.FindAsync(null, new FindFilter { Sorts = [new SortClause("title", direction), new SortClause("updated_at", direction)] }, ct);

        Assert.Equal(expected, single.Items.Select(image => image.Code));
        Assert.Equal(expected, compound.Items.Select(image => image.Code));
    }

    // PostgreSQL uses an expression index only for the identical expression, so this fails when the sort key
    // and the migration that built the index drift apart.
    [Theory]
    [InlineData(false, "Index Scan using \"IX_images_display_title\"")]
    [InlineData(true, "Index Scan Backward using \"IX_images_display_title_desc\"")]
    [RequiresPostgres]
    public async Task ImageTitleSort_ReadsItsIndexInsteadOfSorting(bool descending, string expectedScan)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var context = database.CreateContext();
        await using var transaction = await context.Database.BeginTransactionAsync(ct);
        // On an empty table a sequential scan and sort is cheapest, so rule it out to see which index can serve the order.
        await context.Database.ExecuteSqlRawAsync("SET LOCAL enable_seqscan = off; SET LOCAL enable_sort = off", ct);
        var sql = ImageRepository.ApplyDisplayTitleSort(context.Images.IgnoreQueryFilters().AsSingleQuery(), descending).Select(image => image.Id).ToQueryString();

        await using var explain = context.Database.GetDbConnection().CreateCommand();
        explain.Transaction = transaction.GetDbTransaction();
        explain.CommandText = "EXPLAIN " + sql;
        var plan = new List<string>();
        await using (var reader = await explain.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
                plan.Add(reader.GetString(0));
        }

        Assert.Contains(plan, line => line.Contains(expectedScan, StringComparison.Ordinal));
        Assert.DoesNotContain(plan, line => line.Contains("Sort", StringComparison.Ordinal));
    }

    private static ImageFile ImageFile(string folder, string basename)
        => new()
        {
            Basename = basename,
            Path = BaseFileEntity.ComputePath(folder, basename),
            ParentFolder = new Folder { Path = folder },
            Format = "jpg",
        };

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
