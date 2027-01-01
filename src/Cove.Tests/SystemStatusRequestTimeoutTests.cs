using Cove.Api.Controllers;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Interfaces;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Tests;

[RequiresPostgres]
public sealed class SystemStatusRequestTimeoutTests
{
    [Fact]
    public async Task GetStatus_ReportsTheRequestTimeoutWithoutAPrincipal()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        var controller = new SystemController(
            configService: null!,
            ffmpegCapabilities: null!,
            scraperService: null!,
            metadataServerService: null!,
            new CoveConfiguration { RequestTimeoutSeconds = 300 },
            db,
            new CurrentPrincipalAccessor(),
            auditService: null!,
            applicationLifetime: null!,
            runtimeLogLevelManager: null!,
            NullLogger<SystemController>.Instance)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var result = await controller.GetStatus();

        var status = Assert.IsType<SystemStatusDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Equal(300, status.RequestTimeoutSeconds);
    }
}
