using Cove.Api.Controllers;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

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

        // Rows deleted after ANALYZE leave the table's pages in place, so they are gone from the exact
        // count but still in the estimate.
        await db.Tags.Where(tag => tag.Name.StartsWith("Analysed ") && tag.Name != "Analysed 0").ExecuteDeleteAsync(ct);
        var exact = await db.Tags.CountAsync(ct);
        Assert.NotEqual(analysed, exact);

        Assert.Equal(analysed, await SystemController.EstimateRowCountAsync<Tag>(db, ct));
        Assert.Equal((analysed, true), await SystemController.CountLargeTableAsync(db, db.Tags, allowEstimate: true, estimateMinRows: 1, ct));
        Assert.Equal((exact, false), await SystemController.CountLargeTableAsync(db, db.Tags, allowEstimate: false, estimateMinRows: 1, ct));
        Assert.Equal((exact, false), await SystemController.CountLargeTableAsync(db, db.Tags, allowEstimate: true, estimateMinRows: 1_000_000, ct));
    }

    [Fact]
    public async Task EstimateFollowsTableGrowthSinceTheLastAnalyse()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = new CoveContext(database.CreateOptions());

        db.Tags.AddRange(Enumerable.Range(0, 500).Select(i => new Tag { Name = $"Before analyse {i}" }));
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlRawAsync("ANALYZE tags", ct);
        var analysed = await db.Tags.CountAsync(ct);

        // AI analysis keeps inserting between autovacuum's analyses, which wait for about 10 % of a large
        // table to change. The estimate scales the analysed row density by the table's current size, as
        // PostgreSQL's planner does, so it follows that growth instead of lagging until the next analyse.
        db.Tags.AddRange(Enumerable.Range(0, 1500).Select(i => new Tag { Name = $"After analyse {i}" }));
        await db.SaveChangesAsync(ct);
        var exact = await db.Tags.CountAsync(ct);

        var estimate = await SystemController.EstimateRowCountAsync<Tag>(db, ct);

        Assert.True(estimate > analysed * 3, $"estimate {estimate} still near the analysed {analysed} rows; exact {exact}");
        Assert.InRange(estimate, exact * 0.9, exact * 1.1);
    }

    [Fact]
    public async Task StatsNameTheCountsThatAreEstimatesByTheirJsonNames()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = new CoveContext(database.CreateOptions());
        db.Detections.AddRange(Enumerable.Range(0, 20).Select(i => new Detection
        {
            HostType = DetectionHostType.Video,
            HostId = i,
            Class = "person",
            SourceKey = "test",
        }));
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlRawAsync("ANALYZE", ct);

        var estimated = await GetStatsAsync(db, estimateThreshold: 1, ct);
        var exact = await GetStatsAsync(db, estimateThreshold: SystemController.StatsEstimateMinRows, ct);

        // Only detections have rows; the other large tables are empty and keep their exact count.
        Assert.Equal(["detectionCount"], estimated.EstimatedCounts);
        Assert.Equal(20, estimated.DetectionCount);
        Assert.Empty(exact.EstimatedCounts);

        var json = System.Text.Json.JsonSerializer.SerializeToElement(estimated, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.Equal("detectionCount", Assert.Single(json.GetProperty("estimatedCounts").EnumerateArray()).GetString());
        Assert.Equal(20, json.GetProperty("detectionCount").GetInt32());
    }

    private static async Task<StatsDto> GetStatsAsync(CoveContext db, long estimateThreshold, CancellationToken ct)
    {
        var controller = new SystemController(
            configService: null!,
            ffmpegCapabilities: null!,
            scraperService: null!,
            metadataServerService: null!,
            new CoveConfiguration(),
            db,
            new CurrentPrincipalAccessor(),
            auditService: null!,
            applicationLifetime: null!,
            runtimeLogLevelManager: null!,
            NullLogger<SystemController>.Instance)
        {
            StatsEstimateThreshold = estimateThreshold,
        };

        var result = await controller.GetStats(ct);
        return Assert.IsType<StatsDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
    }
}
