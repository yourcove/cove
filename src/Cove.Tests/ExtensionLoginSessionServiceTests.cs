using Cove.Api.Http;
using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.Entities.Auth;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Auth;
using Cove.Plugins;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Tests;

[RequiresPostgres]
public sealed class ExtensionLoginSessionServiceTests
{
    [Fact]
    public async Task Completed_external_login_is_browser_bound_and_one_time()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        await SeedUserAsync(db);
        var service = CreateService(db);
        var browser = NewContext();
        var binding = service.BeginBrowserSession(browser);
        var setCookie = browser.Response.Headers.SetCookie.ToString();
        Assert.Contains("httponly", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("secure", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("samesite=lax", setCookie, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("path=/", setCookie, StringComparison.OrdinalIgnoreCase);
        SetBindingCookie(browser, binding);

        var completion = await service.CompleteAsync(browser, binding, Identity("alice"), TestContext.Current.CancellationToken);

        Assert.Equal(ExtensionLoginCompletionFailure.None, completion.Failure);
        Assert.False(string.IsNullOrWhiteSpace(completion.Code));
        Assert.Empty(await db.RefreshTokens.AsNoTracking().ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.Null((await db.Users.AsNoTracking().SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).LastLoginAt);

        var otherBrowser = NewContext();
        var otherBinding = service.BeginBrowserSession(otherBrowser);
        SetBindingCookie(otherBrowser, otherBinding);
        Assert.Null(await service.RedeemAsync(otherBrowser, completion.Code!, TestContext.Current.CancellationToken));

        var redeemed = await service.RedeemAsync(browser, completion.Code!, TestContext.Current.CancellationToken);
        Assert.NotNull(redeemed);
        Assert.Equal("com.example.oidc", redeemed.ExtensionId);
        Assert.Equal("alice", redeemed.TokenPair.User.Username);
        Assert.Single(await db.RefreshTokens.AsNoTracking().ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
        Assert.NotNull((await db.Users.AsNoTracking().SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).LastLoginAt);
        Assert.Null(await service.RedeemAsync(browser, completion.Code!, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Completion_rejects_missing_browser_binding_and_unusable_users()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        await SeedUserAsync(db);
        db.Users.AddRange(
            User(2, "inactive", isActive: false),
            User(3, "locked", isLocked: true),
            User(4, "missing-password", hasPassword: false));
        db.ExternalIdentityLinks.AddRange(
            Link(2, "inactive"),
            Link(3, "locked"),
            Link(4, "missing-password"));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var service = CreateService(db);
        var browser = NewContext();
        var binding = service.BeginBrowserSession(browser);

        var wrongBrowser = await service.CompleteAsync(browser, binding, Identity("alice"), TestContext.Current.CancellationToken);
        Assert.Equal(ExtensionLoginCompletionFailure.BrowserMismatch, wrongBrowser.Failure);

        SetBindingCookie(browser, binding);
        var missingUser = await service.CompleteAsync(browser, binding, Identity("missing"), TestContext.Current.CancellationToken);
        Assert.Equal(ExtensionLoginCompletionFailure.IdentityUnlinked, missingUser.Failure);
        Assert.Null(missingUser.Code);

        var inactive = await service.CompleteAsync(browser, binding, Identity("inactive"), TestContext.Current.CancellationToken);
        var locked = await service.CompleteAsync(browser, binding, Identity("locked"), TestContext.Current.CancellationToken);
        var missingPassword = await service.CompleteAsync(browser, binding, Identity("missing-password"), TestContext.Current.CancellationToken);
        Assert.Equal(ExtensionLoginCompletionFailure.UserRejected, inactive.Failure);
        Assert.Equal(ExtensionLoginCompletionFailure.UserRejected, locked.Failure);
        Assert.Equal(ExtensionLoginCompletionFailure.UserRejected, missingPassword.Failure);
    }

    [Fact]
    public async Task External_login_works_during_a_failed_login_lockout()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        await SeedUserAsync(db);
        var user = await db.Users.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
        user.IsLocked = true;
        user.FailedLoginCount = UserService.MaxFailedLogins;
        user.LockedUntil = DateTime.UtcNow.AddMinutes(10);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var service = CreateService(db);
        var browser = NewContext();
        var binding = service.BeginBrowserSession(browser);
        SetBindingCookie(browser, binding);

        var completion = await service.CompleteAsync(browser, binding, Identity("alice"), TestContext.Current.CancellationToken);

        Assert.Equal(ExtensionLoginCompletionFailure.None, completion.Failure);
        Assert.NotNull(await service.RedeemAsync(browser, completion.Code!, TestContext.Current.CancellationToken));
        // The lockout goes on limiting guesses at the password.
        var after = await db.Users.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
        Assert.True(UserService.IsLockedOut(after, DateTime.UtcNow));
        Assert.Equal(UserService.MaxFailedLogins, after.FailedLoginCount);
        Assert.NotNull(after.LastLoginAt);
    }

    [Fact]
    public async Task Completed_external_login_expires_before_redemption()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        await SeedUserAsync(db);
        var time = new MutableTimeProvider(DateTimeOffset.UnixEpoch);
        var service = CreateService(db, time);
        var browser = NewContext();
        var binding = service.BeginBrowserSession(browser);
        SetBindingCookie(browser, binding);
        var completion = await service.CompleteAsync(browser, binding, Identity("alice"), TestContext.Current.CancellationToken);

        time.Advance(TimeSpan.FromSeconds(61));

        Assert.Null(await service.RedeemAsync(browser, completion.Code!, TestContext.Current.CancellationToken));
        Assert.Empty(await db.RefreshTokens.AsNoTracking().ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Redemption_rechecks_account_state_before_issuing_tokens()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        await SeedUserAsync(db);
        var service = CreateService(db);
        var browser = NewContext();
        var binding = service.BeginBrowserSession(browser);
        SetBindingCookie(browser, binding);
        var completion = await service.CompleteAsync(browser, binding, Identity("alice"), TestContext.Current.CancellationToken);
        var user = await db.Users.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
        user.IsActive = false;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Null(await service.RedeemAsync(browser, completion.Code!, TestContext.Current.CancellationToken));
        Assert.Empty(await db.RefreshTokens.AsNoTracking().ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Redemption_rechecks_password_before_issuing_tokens()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        await SeedUserAsync(db);
        var service = CreateService(db);
        var browser = NewContext();
        var binding = service.BeginBrowserSession(browser);
        SetBindingCookie(browser, binding);
        var completion = await service.CompleteAsync(browser, binding, Identity("alice"), TestContext.Current.CancellationToken);
        var user = await db.Users.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
        user.PasswordHash = string.Empty;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Null(await service.RedeemAsync(browser, completion.Code!, TestContext.Current.CancellationToken));
        Assert.Empty(await db.RefreshTokens.AsNoTracking().ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Redemption_rechecks_identity_link_before_issuing_tokens()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        await SeedUserAsync(db);
        var service = CreateService(db);
        var browser = NewContext();
        var binding = service.BeginBrowserSession(browser);
        SetBindingCookie(browser, binding);
        var completion = await service.CompleteAsync(browser, binding, Identity("alice"), TestContext.Current.CancellationToken);
        db.ExternalIdentityLinks.Remove(await db.ExternalIdentityLinks.SingleAsync(cancellationToken: TestContext.Current.CancellationToken));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Null(await service.RedeemAsync(browser, completion.Code!, TestContext.Current.CancellationToken));
        Assert.Empty(await db.RefreshTokens.AsNoTracking().ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task Token_issuance_and_external_resolution_reject_users_without_passwords()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        db.Users.Add(User(1, "missing-password", hasPassword: false));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var tokens = new TokenService(
            db,
            TestConfiguration(),
            new PermissionRegistry(),
            NullLogger<TokenService>.Instance);

        Assert.Null(await tokens.ResolveExistingUserAsync(1, null, null, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<UnauthorizedException>(
            () => tokens.IssueForUserAsync(1, null, null, TestContext.Current.CancellationToken));
    }

    private static ExtensionLoginSessionService CreateService(
        CoveContext db,
        TimeProvider? timeProvider = null)
    {
        var config = TestConfiguration();
        var audit = new NoopAudit();
        var identities = new ExternalIdentityService(
            db,
            audit,
            timeProvider ?? TimeProvider.System);
        return new ExtensionLoginSessionService(
            new UserService(db, audit, NullLogger<UserService>.Instance),
            new TokenService(db, config, new PermissionRegistry(), NullLogger<TokenService>.Instance),
            identities,
            audit,
            config,
            new ExtensionLoginTicketStore(timeProvider ?? TimeProvider.System),
            NullLogger<ExtensionLoginSessionService>.Instance);
    }

    private static CoveConfiguration TestConfiguration() => new()
    {
        Auth =
        {
            JwtSecret = "test-secret-that-is-long-enough-for-hmac",
            AccessTokenMinutes = 15,
            RefreshTokenDays = 30,
        },
    };

    private static async Task SeedUserAsync(CoveContext db)
    {
        db.Users.Add(User(1, "alice"));
        db.ExternalIdentityLinks.Add(Link(1, "alice"));
        await db.SaveChangesAsync();
    }

    private static ExtensionIdentityAssertion Identity(string subject) => new(
        "com.example.oidc",
        "https://issuer.example/application/o/cove/",
        subject,
        "oidc",
        "Example OIDC",
        subject);

    private static ExternalIdentityLink Link(int userId, string subject) => new()
    {
        UserId = userId,
        ExtensionId = "com.example.oidc",
        ProviderId = "https://issuer.example/application/o/cove/",
        Subject = subject,
        ProviderLabel = "Example OIDC",
        AccountLabel = subject,
        CreatedAt = DateTime.UtcNow,
        UpdatedAt = DateTime.UtcNow,
    };

    private static User User(
        int id,
        string username,
        bool isActive = true,
        bool isLocked = false,
        bool hasPassword = true) => new()
        {
            Id = id,
            Username = username,
            PasswordHash = hasPassword ? "hash" : string.Empty,
            PasswordAlgo = "test",
            IsActive = isActive,
            IsLocked = isLocked,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };

    private static DefaultHttpContext NewContext()
    {
        var context = new DefaultHttpContext();
        context.Request.Scheme = "https";
        context.Connection.RemoteIpAddress = System.Net.IPAddress.Loopback;
        context.Request.Headers.UserAgent = "extension-login-test";
        return context;
    }

    private static void SetBindingCookie(DefaultHttpContext context, string binding) =>
        context.Request.Headers.Cookie = $"{AuthCookieNames.BrowserBinding(context.Request)}={binding}";

    private sealed class NoopAudit : IAuditService
    {
        public Task LogAsync(
            string action,
            string outcome,
            CovePrincipal? actor = null,
            string? targetKind = null,
            string? targetId = null,
            object? detail = null,
            CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class MutableTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
        public void Advance(TimeSpan value) => now += value;
    }
}
