using System.Net;
using System.Net.Http.Json;
using Cove.Core.Interfaces;
using Cove.Data.Auth;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace Cove.Tests.Integration;

/// <summary>The test client connects over loopback, which Cove trusts as a reverse proxy on the same host.</summary>
[RequiresPostgres]
public sealed class AuthRateLimitSmokeTests
{
    private const int PermitLimit = 10;

    [Fact]
    public async Task Login_limit_is_separate_for_each_client_behind_a_proxy()
    {
        using var factory = await StartAsync();
        using var client = factory.CreateClient();

        await ExhaustLoginLimitAsync(client, "203.0.113.1");

        Assert.Equal(HttpStatusCode.Unauthorized, await LoginAsync(client, "203.0.113.2"));
    }

    [Fact]
    public async Task Client_supplied_forwarded_addresses_do_not_reset_the_login_limit()
    {
        using var factory = await StartAsync();
        using var client = factory.CreateClient();

        // A proxy appends the address it sees to whatever the client sent.
        for (var attempt = 0; attempt < PermitLimit; attempt++)
            Assert.Equal(HttpStatusCode.Unauthorized, await RedeemBlankCodeAsync(client, $"198.51.100.{attempt}, 203.0.113.1"));

        Assert.Equal(HttpStatusCode.TooManyRequests, await RedeemBlankCodeAsync(client, "198.51.100.200, 203.0.113.1"));
    }

    [Fact]
    public async Task Refresh_is_limited_separately_from_login()
    {
        using var factory = await StartAsync();
        using var client = factory.CreateClient();

        await ExhaustLoginLimitAsync(client, "203.0.113.1");

        // An empty refresh token is refused before the token service is asked.
        for (var attempt = 0; attempt < PermitLimit; attempt++)
            Assert.Equal(HttpStatusCode.Unauthorized, await PostAsync(client, "refresh", new { refreshToken = " " }, "203.0.113.1"));
        Assert.Equal(HttpStatusCode.TooManyRequests, await PostAsync(client, "refresh", new { refreshToken = " " }, "203.0.113.1"));
    }

    [Fact]
    public async Task Change_password_is_rate_limited()
    {
        using var factory = await StartAsync();
        using var client = factory.CreateAuthenticatedClient();
        await ExhaustLoginLimitAsync(client, "203.0.113.1");

        Assert.Equal(HttpStatusCode.TooManyRequests, await ChangePasswordAsync(client, "wrong password", "203.0.113.1"));
    }

    [Fact]
    public async Task Wrong_current_passwords_lock_the_account()
    {
        using var factory = await StartAsync();
        await SetPasswordHashAsync(factory, PasswordHasher.HashPassword("right password"));
        using var client = factory.CreateAuthenticatedClient();

        for (var attempt = 0; attempt < UserService.MaxFailedLogins; attempt++)
            Assert.Equal(HttpStatusCode.BadRequest, await ChangePasswordAsync(client, "wrong password", "203.0.113.1"));

        var user = await factory.WithDbContextAsync(db =>
            db.Users.AsNoTracking().SingleAsync(user => user.Id == CoveWebApplicationFactory.TestUserId));
        Assert.Equal(UserService.MaxFailedLogins, user.FailedLoginCount);
        Assert.True(user.IsLocked);
        Assert.NotNull(user.LockedUntil);
    }

    [Fact]
    public async Task A_locked_account_cannot_change_its_password_and_right_and_wrong_current_passwords_get_the_same_answer()
    {
        using var factory = await StartAsync();
        var hash = PasswordHasher.HashPassword("right password");
        await SetPasswordHashAsync(factory, hash);
        await factory.WithDbContextAsync(async db =>
        {
            await db.Users.Where(user => user.Id == CoveWebApplicationFactory.TestUserId).ExecuteUpdateAsync(setters => setters
                .SetProperty(user => user.IsLocked, true)
                .SetProperty(user => user.FailedLoginCount, UserService.MaxFailedLogins)
                .SetProperty(user => user.LockedUntil, DateTime.UtcNow.AddMinutes(10)));
        });
        using var client = factory.CreateAuthenticatedClient();

        foreach (var currentPassword in new[] { "right password", "wrong password" })
        {
            using var response = await client.PostAsJsonAsync(
                "/api/auth/change-password",
                new { currentPassword, newPassword = "replacement password" },
                TestContext.Current.CancellationToken);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains("ACCOUNT_LOCKED", await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        }

        var user = await factory.WithDbContextAsync(db =>
            db.Users.AsNoTracking().SingleAsync(user => user.Id == CoveWebApplicationFactory.TestUserId));
        Assert.Equal(hash, user.PasswordHash);
        Assert.True(user.IsLocked);
        Assert.Equal(UserService.MaxFailedLogins, user.FailedLoginCount);
    }

    [Fact]
    public async Task Changing_the_password_clears_earlier_wrong_current_passwords()
    {
        using var factory = await StartAsync();
        await SetPasswordHashAsync(factory, PasswordHasher.HashPassword("right password"));
        using var client = factory.CreateAuthenticatedClient();

        Assert.Equal(HttpStatusCode.BadRequest, await ChangePasswordAsync(client, "wrong password", "203.0.113.1"));
        Assert.Equal(HttpStatusCode.OK, await ChangePasswordAsync(client, "right password", "203.0.113.1"));

        var user = await factory.WithDbContextAsync(db =>
            db.Users.AsNoTracking().SingleAsync(user => user.Id == CoveWebApplicationFactory.TestUserId));
        Assert.Equal(0, user.FailedLoginCount);
    }

    [Fact]
    public async Task Change_password_does_not_count_failures_for_an_account_without_a_password()
    {
        using var factory = await StartAsync();
        await SetPasswordHashAsync(factory, "");
        using var client = factory.CreateAuthenticatedClient();

        Assert.Equal(HttpStatusCode.BadRequest, await ChangePasswordAsync(client, "wrong password", "203.0.113.1"));

        var user = await factory.WithDbContextAsync(db =>
            db.Users.AsNoTracking().SingleAsync(user => user.Id == CoveWebApplicationFactory.TestUserId));
        Assert.Equal(0, user.FailedLoginCount);
    }

    private static async Task ExhaustLoginLimitAsync(HttpClient client, string forwardedFor)
    {
        for (var attempt = 0; attempt < PermitLimit; attempt++)
            Assert.Equal(HttpStatusCode.Unauthorized, await RedeemBlankCodeAsync(client, forwardedFor));
        Assert.Equal(HttpStatusCode.TooManyRequests, await LoginAsync(client, forwardedFor));
    }

    // Shares the login limit, but is refused without hashing a password or using the database, so a
    // slow test machine still sends all the requests within the limit's window.
    private static Task<HttpStatusCode> RedeemBlankCodeAsync(HttpClient client, string forwardedFor)
        => PostAsync(client, "external/redeem", new { code = " " }, forwardedFor);

    private static Task<HttpStatusCode> LoginAsync(HttpClient client, string forwardedFor)
        => PostAsync(client, "login", new { username = "nobody", password = "wrong password" }, forwardedFor);

    private static Task<HttpStatusCode> ChangePasswordAsync(HttpClient client, string currentPassword, string forwardedFor)
        => PostAsync(client, "change-password", new { currentPassword, newPassword = "replacement password" }, forwardedFor);

    private static async Task<HttpStatusCode> PostAsync(HttpClient client, string action, object body, string forwardedFor)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, $"/api/auth/{action}") { Content = JsonContent.Create(body) };
        request.Headers.Add("X-Forwarded-For", forwardedFor);
        using var response = await client.SendAsync(request, TestContext.Current.CancellationToken);
        return response.StatusCode;
    }

    private static Task SetPasswordHashAsync(CoveWebApplicationFactory factory, string passwordHash)
        => factory.WithDbContextAsync(async db =>
        {
            await db.Users.Where(user => user.Id == CoveWebApplicationFactory.TestUserId).ExecuteUpdateAsync(setters => setters
                .SetProperty(user => user.PasswordHash, passwordHash)
                .SetProperty(user => user.PasswordAlgo, PasswordHasher.Algorithm));
        });

    private static async Task<CoveWebApplicationFactory> StartAsync()
    {
        var factory = new CoveWebApplicationFactory();
        await factory.ResetDatabaseAsync();
        factory.Services.GetRequiredService<CoveConfiguration>().Auth.Enabled = true;
        return factory;
    }
}
