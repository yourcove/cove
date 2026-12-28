using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Cove.ApiTests.Infrastructure;
using Cove.ApiTests.Tests.Harness;

namespace Cove.ApiTests.Tests.Auth;

[Collection(SelfHostedApiTestCollection.Name)]
public sealed class FirstRunAuthenticationApiTests
{
    [Fact]
    [CoversEndpoint("POST", "/api/auth/bootstrap-owner")]
    public async Task GivenFreshServer_WhenOwnerIsBootstrapped_ThenTheFirstOwnerSessionIsIssuedOnce()
    {
        await using var server = await CoveApiServer.StartAsync(TestContext.Current.CancellationToken);
        using var browser = new HttpClient { BaseAddress = server.BaseAddress };

        var before = await GetBootstrapStatusAsync(browser, TestContext.Current.CancellationToken);
        before.GetProperty("ownerExists").GetBoolean().Should().BeFalse();
        before.GetProperty("hasSetupToken").GetBoolean().Should().BeFalse();

        var weak = await PostForJsonAsync(browser, "/api/auth/bootstrap-owner", new { username = "first-owner", password = "short" }, HttpStatusCode.BadRequest, TestContext.Current.CancellationToken);
        weak.GetProperty("code").GetString().Should().Be("INVALID_OWNER_CREDENTIALS");
        weak.GetProperty("message").GetString().Should().Be("Password must be 8-200 characters.");

        var username = $"first-owner-{Guid.NewGuid():N}";
        var login = await PostForJsonAsync(browser, "/api/auth/bootstrap-owner", new { username, password = ApiTestUsers.Password }, HttpStatusCode.OK, TestContext.Current.CancellationToken);
        AssertOwnerLogin(login, username);
        await AssertAuthenticatedOwnerAsync(server.BaseAddress, login.GetProperty("token").GetString()!, username, TestContext.Current.CancellationToken);

        var duplicate = await PostForJsonAsync(browser, "/api/auth/bootstrap-owner", new { username = $"other-{Guid.NewGuid():N}", password = ApiTestUsers.Password }, HttpStatusCode.Conflict, TestContext.Current.CancellationToken);
        duplicate.GetProperty("code").GetString().Should().Be("OWNER_EXISTS");

        var after = await GetBootstrapStatusAsync(browser, TestContext.Current.CancellationToken);
        after.GetProperty("ownerExists").GetBoolean().Should().BeTrue();
        after.GetProperty("hasSetupToken").GetBoolean().Should().BeFalse();
    }

    [Fact]
    [CoversEndpoint("POST", "/api/auth/setup-token-redeem")]
    public async Task GivenProvisionedSetupToken_WhenItIsRedeemed_ThenTokenFirstOwnerSetupIsOneTime()
    {
        await using var server = await CoveApiServer.StartAsync(TestContext.Current.CancellationToken);
        var setupToken = await server.DbUser.CreateSetupTokenAsync(TestContext.Current.CancellationToken);
        using var browser = new HttpClient { BaseAddress = server.BaseAddress };

        var before = await GetBootstrapStatusAsync(browser, TestContext.Current.CancellationToken);
        before.GetProperty("ownerExists").GetBoolean().Should().BeFalse();
        before.GetProperty("hasSetupToken").GetBoolean().Should().BeTrue();

        var blockedBootstrap = await PostForJsonAsync(browser, "/api/auth/bootstrap-owner", new { username = "blocked-owner", password = ApiTestUsers.Password }, HttpStatusCode.Forbidden, TestContext.Current.CancellationToken);
        blockedBootstrap.GetProperty("code").GetString().Should().Be("SETUP_TOKEN_REQUIRED");

        var weakPassword = await PostForJsonAsync(browser, "/api/auth/setup-token-redeem", new { token = setupToken, password = "short", username = "weak-password-owner" }, HttpStatusCode.BadRequest, TestContext.Current.CancellationToken);
        weakPassword.ToString().Should().Contain("Password must be 8-200 characters.");
        weakPassword.ToString().Should().NotContain("InvalidOperationException");
        (await GetBootstrapStatusAsync(browser, TestContext.Current.CancellationToken)).GetProperty("ownerExists").GetBoolean().Should().BeFalse();

        var invalid = await PostForJsonAsync(browser, "/api/auth/setup-token-redeem", new { token = $"invalid-{Guid.NewGuid():N}", password = ApiTestUsers.Password, username = "invalid-owner" }, HttpStatusCode.Gone, TestContext.Current.CancellationToken);
        invalid.GetProperty("code").GetString().Should().Be("TOKEN_EXPIRED");
        (await GetBootstrapStatusAsync(browser, TestContext.Current.CancellationToken)).GetProperty("ownerExists").GetBoolean().Should().BeFalse();

        var username = $"token-owner-{Guid.NewGuid():N}";
        var login = await PostForJsonAsync(browser, "/api/auth/setup-token-redeem", new { token = setupToken, password = ApiTestUsers.Password, username }, HttpStatusCode.OK, TestContext.Current.CancellationToken);
        AssertOwnerLogin(login, username);
        await AssertAuthenticatedOwnerAsync(server.BaseAddress, login.GetProperty("token").GetString()!, username, TestContext.Current.CancellationToken);

        var reused = await PostForJsonAsync(browser, "/api/auth/setup-token-redeem", new { token = setupToken, password = ApiTestUsers.Password, username }, HttpStatusCode.Gone, TestContext.Current.CancellationToken);
        reused.GetProperty("code").GetString().Should().Be("TOKEN_EXPIRED");

        // The only owner with a password cannot lose the Owner role.
        using var ownerSession = new HttpClient { BaseAddress = server.BaseAddress };
        ownerSession.DefaultRequestHeaders.Authorization = new("Bearer", login.GetProperty("token").GetString());
        var ownerId = login.GetProperty("user").GetProperty("id").GetInt32();
        var lastOwner = await PostForJsonAsync(ownerSession, $"/api/users/{ownerId}/roles", new { roles = Array.Empty<string>() }, HttpStatusCode.Conflict, TestContext.Current.CancellationToken);
        lastOwner.GetProperty("code").GetString().Should().Be("LAST_OWNER");

        // A later setup token resets the owner's password, which ends the sessions from before.
        var resetToken = await server.DbUser.CreateSetupTokenAsync(TestContext.Current.CancellationToken);
        await PostForJsonAsync(browser, "/api/auth/setup-token-redeem", new { token = resetToken, password = "Replaced password 456!" }, HttpStatusCode.OK, TestContext.Current.CancellationToken);
        using var oldSession = new HttpClient { BaseAddress = server.BaseAddress };
        oldSession.DefaultRequestHeaders.Authorization = new("Bearer", login.GetProperty("token").GetString());
        using var afterReset = await oldSession.GetAsync("/api/users", TestContext.Current.CancellationToken);
        afterReset.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var after = await GetBootstrapStatusAsync(browser, TestContext.Current.CancellationToken);
        after.GetProperty("ownerExists").GetBoolean().Should().BeTrue();
        after.GetProperty("hasSetupToken").GetBoolean().Should().BeFalse();
    }

    [Fact]
    [CoversEndpoint("POST", "/api/system/shutdown")]
    public async Task GivenBootstrappedOwner_WhenShutdownIsRequested_ThenAnonymousCallIsDeniedAndTheHostExits()
    {
        await using var server = await CoveApiServer.StartAsync(TestContext.Current.CancellationToken);
        using var browser = new HttpClient { BaseAddress = server.BaseAddress };
        var username = $"shutdown-owner-{Guid.NewGuid():N}";
        var login = await PostForJsonAsync(browser, "/api/auth/bootstrap-owner", new { username, password = ApiTestUsers.Password }, HttpStatusCode.OK, TestContext.Current.CancellationToken);

        (await PostForStatusAsync(server.BaseAddress, "/api/system/shutdown", TestContext.Current.CancellationToken))
            .Should().Be(HttpStatusCode.Unauthorized);
        (await GetBootstrapStatusAsync(browser, TestContext.Current.CancellationToken)).GetProperty("ownerExists").GetBoolean()
            .Should().BeTrue();

        var result = await PostAuthenticatedForJsonAsync(server.BaseAddress, login.GetProperty("token").GetString()!, "/api/system/shutdown", HttpStatusCode.OK, TestContext.Current.CancellationToken);
        result.GetProperty("message").GetString().Should().Be("Shutdown requested.");

        using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(10));
        await server.WaitForExitAsync(timeout.Token);
    }

    [Fact]
    [CoversEndpoint("POST", "/api/auth/bootstrap-owner")]
    public async Task GivenCoveUsedWithoutAuthentication_WhenTheOwnerSignInIsSetUp_ThenTheSameAccountKeepsItsData()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await CoveApiServer.StartAsync(
            new Dictionary<string, string> { ["COVE__Auth__Enabled"] = "false" }, ct);
        using var browser = new HttpClient { BaseAddress = server.BaseAddress };

        var status = await GetBootstrapStatusAsync(browser, ct);
        status.GetProperty("ownerExists").GetBoolean().Should().BeFalse();
        status.GetProperty("authEnabled").GetBoolean().Should().BeFalse();

        var me = await GetJsonAsync(browser, "/api/auth/me", ct);
        var ownerId = int.Parse(me.GetProperty("user").GetProperty("id").GetString()!);
        me.GetProperty("user").GetProperty("hasPassword").GetBoolean().Should().BeFalse();
        me.GetProperty("user").GetProperty("isSystem").GetBoolean().Should().BeTrue();

        using (var saved = await browser.PutAsJsonAsync("/api/auth/me/ui-preferences", new { renderMarkdown = true }, ApiJson.Options, ct))
            saved.IsSuccessStatusCode.Should().BeTrue();
        using (var dashboards = await browser.GetAsync("/api/dashboards", ct))
            dashboards.StatusCode.Should().Be(HttpStatusCode.OK);

        var username = $"claimed-owner-{Guid.NewGuid():N}";
        var login = await PostForJsonAsync(browser, "/api/auth/bootstrap-owner", new { username, password = ApiTestUsers.Password }, HttpStatusCode.OK, ct);
        AssertOwnerLogin(login, username);
        login.GetProperty("user").GetProperty("id").GetInt32().Should().Be(ownerId);

        var after = await GetJsonAsync(browser, "/api/auth/me", ct);
        after.GetProperty("user").GetProperty("id").GetString().Should().Be(ownerId.ToString());
        after.GetProperty("user").GetProperty("username").GetString().Should().Be(username);
        after.GetProperty("user").GetProperty("hasPassword").GetBoolean().Should().BeTrue();
        after.GetProperty("user").GetProperty("uiPreferences").GetProperty("renderMarkdown").GetBoolean().Should().BeTrue();

        (await server.DbUser.GetUsersAsync(ct)).Should().ContainSingle().Which.Id.Should().Be(ownerId);
        (await GetBootstrapStatusAsync(browser, ct)).GetProperty("ownerExists").GetBoolean().Should().BeTrue();
        var second = await PostForJsonAsync(browser, "/api/auth/bootstrap-owner", new { username = "second-owner", password = ApiTestUsers.Password }, HttpStatusCode.Conflict, ct);
        second.GetProperty("code").GetString().Should().Be("OWNER_EXISTS");
    }

    [Fact]
    [CoversEndpoint("POST", "/api/auth/login")]
    public async Task GivenOwnerWithoutPassword_WhenSomeoneTriesToSignInAsIt_ThenTheyAreRefusedAndTheAccountIsNotLocked()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await CoveApiServer.StartAsync(ct);
        using var browser = new HttpClient { BaseAddress = server.BaseAddress };
        // The owner is created during startup, shortly after the server starts answering.
        var unclaimed = await WaitForUnclaimedOwnerAsync(server, ct);
        unclaimed.IsSystem.Should().BeTrue();

        foreach (var password in new[] { "", "owner", ApiTestUsers.Password })
        {
            var refused = await PostForJsonAsync(browser, "/api/auth/login", new { username = unclaimed.Username, password }, HttpStatusCode.Unauthorized, ct);
            refused.GetProperty("code").GetString().Should().Be("INVALID_CREDENTIALS");
        }
        using (var anonymous = await browser.GetAsync("/api/auth/me", ct))
            anonymous.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        var stored = (await server.DbUser.GetUsersAsync(ct)).Should().ContainSingle().Subject;
        stored.FailedLoginCount.Should().Be(0);
        stored.HasPassword.Should().BeFalse();

        // Owner setup still works and takes over that account.
        var login = await PostForJsonAsync(browser, "/api/auth/bootstrap-owner", new { username = unclaimed.Username, password = ApiTestUsers.Password }, HttpStatusCode.OK, ct);
        login.GetProperty("user").GetProperty("id").GetInt32().Should().Be(unclaimed.Id);
    }

    [Fact]
    [CoversEndpoint("POST", "/api/auth/setup-token-redeem")]
    public async Task GivenOwnerWithoutPassword_WhenASetupTokenIsRedeemed_ThenThatAccountGetsTheSignIn()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await CoveApiServer.StartAsync(ct);
        using var outside = CreateOutsideClient(server.BaseAddress);
        var unclaimed = await WaitForUnclaimedOwnerAsync(server, ct);

        var setupToken = await server.DbUser.CreateSetupTokenAsync(ct);
        var username = $"token-owner-{Guid.NewGuid():N}";
        var login = await PostForJsonAsync(outside, "/api/auth/setup-token-redeem", new { token = setupToken, password = ApiTestUsers.Password, username }, HttpStatusCode.OK, ct);
        AssertOwnerLogin(login, username);
        login.GetProperty("user").GetProperty("id").GetInt32().Should().Be(unclaimed.Id);
    }

    [Fact]
    [CoversEndpoint("POST", "/api/auth/bootstrap-owner")]
    public async Task GivenCoveReachedOnlyFromOutside_WhenOwnerSetupIsSubmitted_ThenItNeedsNoToken()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await CoveApiServer.StartAsync(ct);
        using var outside = CreateOutsideClient(server.BaseAddress);
        var unclaimed = await WaitForUnclaimedOwnerAsync(server, ct);

        var username = $"remote-owner-{Guid.NewGuid():N}";
        var login = await PostForJsonAsync(outside, "/api/auth/bootstrap-owner", new { username, password = ApiTestUsers.Password }, HttpStatusCode.OK, ct);

        AssertOwnerLogin(login, username);
        login.GetProperty("user").GetProperty("id").GetInt32().Should().Be(unclaimed.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [CoversEndpoint("GET", "/api/auth/bootstrap-status")]
    public async Task GivenAuthenticationOff_WhenARequestArrivesFromOutside_ThenAuthenticationIsTurnedOnAndTheOwnerStaysUnclaimed(bool claimsToBeLocal)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var server = await CoveApiServer.StartAsync(
            new Dictionary<string, string> { ["COVE__Auth__Enabled"] = "false" }, ct);
        using var local = new HttpClient { BaseAddress = server.BaseAddress };
        using var outside = CreateOutsideClient(server.BaseAddress);
        if (claimsToBeLocal)
            outside.DefaultRequestHeaders.Add("X-Real-IP", "127.0.0.1");
        var ownerId = int.Parse((await GetJsonAsync(local, "/api/auth/me", ct)).GetProperty("user").GetProperty("id").GetString()!);

        using (var tripped = await outside.GetAsync("/api/auth/bootstrap-status", ct))
        {
            tripped.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            (await tripped.Content.ReadFromJsonAsync<JsonElement>(ApiJson.Options, ct)).GetProperty("code").GetString().Should().Be("AUTH_LOCKDOWN_TRIGGERED");
        }

        var status = await GetBootstrapStatusAsync(outside, ct);
        status.GetProperty("authEnabled").GetBoolean().Should().BeTrue();
        status.GetProperty("ownerExists").GetBoolean().Should().BeFalse();
        using (var lockedOut = await local.GetAsync("/api/auth/me", ct))
            lockedOut.StatusCode.Should().Be(HttpStatusCode.Unauthorized);

        // Whoever is using Cove recovers by setting the owner's sign-in, and is still the same account.
        var login = await PostForJsonAsync(local, "/api/auth/bootstrap-owner", new { username = "owner", password = ApiTestUsers.Password }, HttpStatusCode.OK, ct);
        login.GetProperty("user").GetProperty("id").GetInt32().Should().Be(ownerId);
    }

    private static HttpClient CreateOutsideClient(Uri baseAddress)
    {
        // The test server trusts forwarding headers from loopback, as it would from a reverse proxy
        // on the same machine, so this stands in for a caller on the public internet.
        var client = new HttpClient { BaseAddress = baseAddress };
        client.DefaultRequestHeaders.Add("X-Forwarded-For", "203.0.113.24");
        return client;
    }

    private static async Task<DatabaseClient.StoredUser> WaitForUnclaimedOwnerAsync(CoveApiServer server, CancellationToken cancellationToken)
    {
        for (var attempt = 0; ; attempt++)
        {
            var users = await server.DbUser.GetUsersAsync(cancellationToken);
            if (users.Count > 0)
            {
                var owner = users.Should().ContainSingle().Subject;
                owner.HasPassword.Should().BeFalse();
                return owner;
            }

            if (attempt >= 100)
                throw new TimeoutException("The API did not create the owner account after starting.");
            await Task.Delay(100, cancellationToken);
        }
    }

    private static async Task<JsonElement> GetJsonAsync(HttpClient browser, string route, CancellationToken cancellationToken)
    {
        using var response = await browser.GetAsync(route, cancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>(ApiJson.Options, cancellationToken);
    }

    private static async Task<JsonElement> GetBootstrapStatusAsync(
        HttpClient browser,
        CancellationToken cancellationToken = default)
    {
        using var response = await browser.GetAsync(
            $"/api/auth/bootstrap-status?nonce={Guid.NewGuid():N}",
            cancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        return await response.Content.ReadFromJsonAsync<JsonElement>(
            ApiJson.Options,
            cancellationToken);
    }

    private static async Task<JsonElement> PostForJsonAsync(
        HttpClient browser,
        string route,
        object body,
        HttpStatusCode expectedStatus,
        CancellationToken cancellationToken = default)
    {
        using var response = await browser.PostAsJsonAsync(
            route,
            body,
            ApiJson.Options,
            cancellationToken);
        response.StatusCode.Should().Be(expectedStatus);
        return await response.Content.ReadFromJsonAsync<JsonElement>(
            ApiJson.Options,
            cancellationToken);
    }

    private static async Task<HttpStatusCode> PostForStatusAsync(
        Uri baseAddress,
        string route,
        CancellationToken cancellationToken = default)
    {
        using var client = new HttpClient { BaseAddress = baseAddress };
        using var response = await client.PostAsync(route, content: null, cancellationToken);
        return response.StatusCode;
    }

    private static async Task<JsonElement> PostAuthenticatedForJsonAsync(
        Uri baseAddress,
        string accessToken,
        string route,
        HttpStatusCode expectedStatus,
        CancellationToken cancellationToken = default)
    {
        using var client = new HttpClient { BaseAddress = baseAddress };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.PostAsync(route, content: null, cancellationToken);
        response.StatusCode.Should().Be(expectedStatus);
        return await response.Content.ReadFromJsonAsync<JsonElement>(
            ApiJson.Options,
            cancellationToken);
    }

    private static void AssertOwnerLogin(JsonElement login, string username)
    {
        login.GetProperty("token").GetString().Should().NotBeNullOrWhiteSpace();
        login.GetProperty("refreshToken").GetString().Should().NotBeNullOrWhiteSpace();
        login.GetProperty("username").GetString().Should().Be(username);
        login.GetProperty("user").GetProperty("username").GetString().Should().Be(username);
        login.GetProperty("user").GetProperty("roles")
            .EnumerateArray()
            .Select(role => role.GetString())
            .Should().Equal("Owner");
    }

    private static async Task AssertAuthenticatedOwnerAsync(
        Uri baseAddress,
        string accessToken,
        string username,
        CancellationToken cancellationToken = default)
    {
        using var client = new HttpClient { BaseAddress = baseAddress };
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", accessToken);
        using var response = await client.GetAsync(
            $"/api/auth/me?nonce={Guid.NewGuid():N}",
            cancellationToken);
        response.StatusCode.Should().Be(HttpStatusCode.OK);
        var current = await response.Content.ReadFromJsonAsync<JsonElement>(
            ApiJson.Options,
            cancellationToken);
        current.GetProperty("user").GetProperty("username").GetString().Should().Be(username);
    }
}
