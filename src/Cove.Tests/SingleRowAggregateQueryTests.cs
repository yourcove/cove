using Cove.Api.Controllers;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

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

    [Fact]
    public async Task SystemStatsDoNotTakeAnUnorderedFirstRow()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = CreateContext(database);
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
            NullLogger<SystemController>.Instance);

        var result = await controller.GetStats(ct: TestContext.Current.CancellationToken);

        Assert.IsType<StatsDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
    }

    private static CoveContext CreateContext(CovePostgresDatabase database)
        => new(database.CreateOptions(builder => builder
            .ConfigureWarnings(warnings => warnings.Throw(CoreEventId.FirstWithoutOrderByAndFilterWarning))));
}
