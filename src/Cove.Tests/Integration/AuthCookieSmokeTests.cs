using System.Net;
using System.Net.Http.Json;
using Cove.Api.Http;
using Cove.Core.Interfaces;
using Cove.Tests.Postgres;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.Tests.Integration;

[RequiresPostgres]
public sealed class AuthCookieSmokeTests
{
    [Fact]
    public async Task Access_cookie_for_this_port_authenticates()
    {
        using var factory = await StartAsync();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add(
            "Cookie",
            $"{AuthCookieNames.Access(CoveWebApplicationFactory.RequestTo(client))}=integration-test-token");

        using var response = await client.GetAsync("/api/auth/me", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Access_cookie_for_another_port_does_not_authenticate()
    {
        using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var otherPort = client.BaseAddress!.Port == 1 ? 2 : 1;
        client.DefaultRequestHeaders.Add("Cookie", $"cove_access_token_{otherPort}=integration-test-token");

        using var response = await client.GetAsync("/api/auth/me", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.Unauthorized, response.StatusCode);
    }

    [Fact]
    public async Task Legacy_unscoped_access_cookie_still_authenticates_after_upgrade()
    {
        using var factory = await StartAsync();
        using var client = factory.CreateClient();
        client.DefaultRequestHeaders.Add("Cookie", $"{AuthCookieNames.LegacyAccess}=integration-test-token");

        using var response = await client.GetAsync("/api/auth/me", TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task Logout_deletes_this_ports_access_cookie_and_the_legacy_one()
    {
        using var factory = await StartAsync();
        using var client = factory.CreateClient();
        var scoped = AuthCookieNames.Access(CoveWebApplicationFactory.RequestTo(client));

        using var response = await client.PostAsJsonAsync(
            "/api/auth/logout",
            new { refreshToken = "integration-refresh-token" },
            TestContext.Current.CancellationToken);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var deleted = response.Headers.GetValues("Set-Cookie")
            .Where(header => header.Contains("expires=Thu, 01 Jan 1970", StringComparison.OrdinalIgnoreCase))
            .Select(header => header[..header.IndexOf('=', StringComparison.Ordinal)])
            .ToList();
        Assert.Equal([scoped, AuthCookieNames.LegacyAccess], deleted);
    }

    private static async Task<CoveWebApplicationFactory> StartAsync()
    {
        var factory = new CoveWebApplicationFactory();
        await factory.ResetDatabaseAsync();
        factory.Services.GetRequiredService<CoveConfiguration>().Auth.Enabled = true;
        return factory;
    }
}
