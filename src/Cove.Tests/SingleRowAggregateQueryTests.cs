using Cove.Data;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Cove.Tests;

/// <summary>
/// Totals that group every row under one constant key yield at most one row. Reading that row with
/// First makes Entity Framework log that the query takes a first row without ordering or filtering it,
/// so these tests turn that warning into an exception.
/// </summary>
[RequiresPostgres]
public sealed class SingleRowAggregateQueryTests
{
    [Fact]
    public async Task GalleryAggregateDoesNotTakeAnUnorderedFirstRow()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = CreateContext(database);

        var aggregate = await new GalleryRepository(db).AggregateAsync(null, null, TestContext.Current.CancellationToken);

        Assert.Equal(0, aggregate.Count);
    }

    private static CoveContext CreateContext(CovePostgresDatabase database)
        => new(database.CreateOptions(builder => builder
            .ConfigureWarnings(warnings => warnings.Throw(CoreEventId.FirstWithoutOrderByAndFilterWarning))));
}
