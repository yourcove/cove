using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;

namespace Cove.Tests;

[RequiresPostgres]
public sealed class LibraryFilterExpressionTests
{
    [Fact]
    public async Task ExcludingNamedMatchesWorksBeforePagingAndCounting()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = database.CreateContext();
        db.Videos.Add(new Video { Id = 1, Title = "Host" });
        foreach (var name in new[] { "red", "green", "blue" })
            db.AddRange(new Group { Name = name }, new Studio { Name = name }, new Face { Label = name },
                new Segment { Title = name, HostType = SegmentHostType.Video, HostId = 1 });
        await db.SaveChangesAsync(ct);

        static FilterExpression<T> Except<T>(T filter) where T : class => new()
        {
            Operator = FilterExpressionOperator.Not,
            Children = [new() { Filter = filter }],
        };
        var page = new FindFilter { Page = 1, PerPage = 1 };
        var groups = await new GroupRepository(db).FindAsync(new GroupFilter
        {
            Expression = Except(new GroupFilter { SearchText = "green" }),
        }, page, ct);
        var studios = await new StudioRepository(db).FindAsync(new StudioFilter
        {
            Expression = Except(new StudioFilter { SearchText = "green" }),
        }, page, ct);
        var faces = await new FaceRepository(db).FindAsync(new FaceFilter
        {
            Expression = Except(new FaceFilter { LabelCriterion = new StringCriterion { Value = "green", Modifier = CriterionModifier.Equals } }),
        }, page, ct);
        var segments = await new SegmentRepository(db).FindAsync(new SegmentFilter
        {
            Expression = Except(new SegmentFilter { SearchText = "green" }),
        }, page, ct);
        Assert.Equal(2, groups.TotalCount);
        Assert.Equal(2, studios.TotalCount);
        Assert.Equal(2, faces.TotalCount);
        Assert.Equal(2, segments.TotalCount);
        Assert.Single(segments.Items);
    }
}
