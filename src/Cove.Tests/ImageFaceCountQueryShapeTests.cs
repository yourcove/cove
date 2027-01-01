using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Microsoft.EntityFrameworkCore;
using Pgvector.EntityFrameworkCore;

namespace Cove.Tests;

/// <summary>
/// The face count must never be computed once per image, and "no faces" must not become a NOT IN over every image
/// with a face: PostgreSQL rescans that list for each image once it no longer fits in memory.
/// </summary>
public class ImageFaceCountQueryShapeTests
{
    [Theory]
    [InlineData(CriterionModifier.Equals, 0, null, true)]
    [InlineData(CriterionModifier.LessThan, 1, null, true)]
    [InlineData(CriterionModifier.Between, 0, 0, true)]
    [InlineData(CriterionModifier.NotEquals, 0, null, false)]
    [InlineData(CriterionModifier.GreaterThan, 0, null, false)]
    public void NoneAndAnyAreExistenceTests(CriterionModifier modifier, int value, int? value2, bool negated)
    {
        using var context = CreatePostgresContext();
        var sql = ImageFaceCountQuery.ApplyCriterion(context, context.Images.IgnoreQueryFilters(),
            new IntCriterion { Modifier = modifier, Value = value, Value2 = value2 }).Select(image => image.Id).ToQueryString();

        Assert.Equal(negated, sql.Contains("NOT EXISTS (", StringComparison.Ordinal));
        Assert.Contains("EXISTS (", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("GROUP BY", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void SortJoinsOneGroupedCount()
    {
        using var context = CreatePostgresContext();
        var compound = CompoundSortQuery<Cove.Core.Entities.Image>.Create(
            context, context.Images.IgnoreQueryFilters(), userId: null, affinityHostType: null, ratingHostType: null,
            includeAffinity: false, includeRating: false, hostCounts: ImageFaceCountQuery.Counts(context));
        compound.AppendHostCount(descending: true);

        var sql = compound.Finish(image => image.Id, descending: true).Take(25).Select(image => image.Id).ToQueryString();

        Assert.Contains("LEFT JOIN (", sql, StringComparison.Ordinal);
        Assert.Contains("GROUP BY", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("face_appearances", sql[sql.LastIndexOf("ORDER BY", StringComparison.Ordinal)..], StringComparison.Ordinal);
    }

    private static CoveContext CreatePostgresContext()
        => new(new DbContextOptionsBuilder<CoveContext>()
            .UseNpgsql(
                "Host=localhost;Database=query_shape;Username=query_shape;Password=query_shape",
                npgsql => npgsql.UseVector())
            .Options);
}
