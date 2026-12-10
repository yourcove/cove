using Cove.Api.Controllers;
using Cove.Core.Entities;
using Cove.Data;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;

namespace Cove.Tests;

/// <summary>
/// The Stats page reports PostgreSQL's row estimate for tables large enough that an exact count is slow,
/// and an exact count otherwise.
/// </summary>
[RequiresPostgres]
public sealed class SystemStatsEstimateTests
{
    [Fact]
    public async Task LargeTableCountUsesTheAnalysedEstimateOnlyWhenAllowedAndLargeEnough()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = new CoveContext(database.CreateOptions());

        db.Tags.AddRange(Enumerable.Range(0, 5).Select(i => new Tag { Name = $"Analysed {i}" }));
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlRawAsync("ANALYZE tags", ct);
        var analysed = await db.Tags.CountAsync(ct);

        // Rows added after ANALYZE are in the exact count but not yet in the estimate.
        db.Tags.AddRange(Enumerable.Range(0, 3).Select(i => new Tag { Name = $"Unanalysed {i}" }));
        await db.SaveChangesAsync(ct);
        var exact = analysed + 3;

        Assert.Equal(analysed, await SystemController.EstimateRowCountAsync<Tag>(db, ct));
        Assert.Equal(analysed, await SystemController.CountLargeTableAsync(db, db.Tags, allowEstimate: true, estimateMinRows: 1, ct));
        Assert.Equal(exact, await SystemController.CountLargeTableAsync(db, db.Tags, allowEstimate: false, estimateMinRows: 1, ct));
        Assert.Equal(exact, await SystemController.CountLargeTableAsync(db, db.Tags, allowEstimate: true, estimateMinRows: 1_000_000, ct));
    }
}
