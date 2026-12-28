using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Microsoft.EntityFrameworkCore;
using Pgvector.EntityFrameworkCore;

namespace Cove.Tests;

/// <summary>
/// The linked faces must be counted in one grouped subquery, never once per performer, and "no faces" and "any
/// face" need no counting at all.
/// </summary>
public class PerformerFaceCountQueryShapeTests
{
    [Theory]
    [InlineData(CriterionModifier.Equals, 0, null, true)]
    [InlineData(CriterionModifier.LessThan, 1, null, true)]
    [InlineData(CriterionModifier.Between, 0, 0, true)]
    [InlineData(CriterionModifier.Between, -2, 0, true)]
    [InlineData(CriterionModifier.NotEquals, 0, null, false)]
    [InlineData(CriterionModifier.GreaterThan, 0, null, false)]
    public void NoneAndAnyAreExistenceTests(CriterionModifier modifier, int value, int? value2, bool negated)
    {
        using var context = CreatePostgresContext();
        var sql = PerformerFaceCountQuery.ApplyCriterion(context, context.Performers.IgnoreQueryFilters(),
            new IntCriterion { Modifier = modifier, Value = value, Value2 = value2 }).Select(performer => performer.Id).ToQueryString();

        Assert.Equal(negated, sql.Contains("NOT EXISTS (", StringComparison.Ordinal));
        Assert.Contains("EXISTS (", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("GROUP BY", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void SortJoinsOneGroupedCount()
    {
        using var context = CreatePostgresContext();
        var compound = CompoundSortQuery<Cove.Core.Entities.Performer>.Create(
            context, context.Performers.IgnoreQueryFilters(), userId: null, affinityHostType: null, ratingHostType: null,
            includeAffinity: false, includeRating: false, hostCounts: PerformerFaceCountQuery.Counts(context));
        compound.AppendHostCount(descending: true);

        var sql = compound.Finish(performer => performer.Id, descending: true).Take(25).Select(performer => performer.Id).ToQueryString();

        Assert.Contains("LEFT JOIN (", sql, StringComparison.Ordinal);
        Assert.Contains("GROUP BY", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("FROM faces", sql[sql.LastIndexOf("ORDER BY", StringComparison.Ordinal)..], StringComparison.Ordinal);
    }

    private static CoveContext CreatePostgresContext()
        => new(new DbContextOptionsBuilder<CoveContext>()
            .UseNpgsql(
                "Host=localhost;Database=query_shape;Username=query_shape;Password=query_shape",
                npgsql => npgsql.UseVector())
            .Options);
}
