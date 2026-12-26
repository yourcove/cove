using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.Entities.Auth;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Auth;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Tests;

/// <summary>
/// Cove has an owner account from first start. It has no password until someone sets one, and
/// setting one keeps the same account.
/// </summary>
[Collection(OwnerAccountCacheCollection.Name)]
public class OwnerAccountTests
{
    private const string Password = "longenough123";

    [Fact]
    [RequiresPostgres]
    public async Task Ensure_creates_one_unclaimed_system_owner_and_is_idempotent()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var audit = new RecordingAudit();

        var owner = await OwnerAccounts.EnsureAsync(db, audit, null, Ct);
        var again = await OwnerAccounts.EnsureAsync(db, audit, null, Ct);

        Assert.Equal(owner, again);
        Assert.Equal("owner", owner.Username);
        Assert.True(owner.IsSystem);
        Assert.False(owner.HasPassword);
        var row = await db.Users.AsNoTracking().Include(user => user.Roles).ThenInclude(role => role.Role).SingleAsync(Ct);
        Assert.True(row.IsActive);
        Assert.Equal(string.Empty, row.PasswordHash);
        Assert.Equal(BuiltinRoles.Owner, Assert.Single(row.Roles).Role!.Name);
        Assert.Equal(AuditActions.UserCreate, Assert.Single(audit.Actions));
    }

    [Fact]
    [RequiresPostgres]
    public async Task Ensure_from_concurrent_starts_leaves_one_owner()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        var contexts = Enumerable.Range(0, 6).Select(_ => database.CreateContext()).ToList();
        try
        {
            var owners = await Task.WhenAll(contexts.Select(context => OwnerAccounts.EnsureAsync(context, null, null, Ct)));

            Assert.Single(owners.Select(owner => owner.Id).Distinct());
            await using var db = database.CreateContext();
            Assert.Equal(1, await db.Users.CountAsync(Ct));
        }
        finally
        {
            foreach (var context in contexts)
                await context.DisposeAsync();
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task Ensure_picks_a_free_username_when_owner_is_taken()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        await AddUserAsync(db, "Owner", role: null);
        await AddUserAsync(db, "owner2", role: null);

        var owner = await OwnerAccounts.EnsureAsync(db, null, null, Ct);

        Assert.Equal("owner3", owner.Username);
    }

    [Fact]
    [RequiresPostgres]
    public async Task Ensure_keeps_an_existing_owner_and_creates_none_beside_it()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var admin = await AddUserAsync(db, "admin", role: BuiltinRoles.Owner);

        var owner = await OwnerAccounts.EnsureAsync(db, null, null, Ct);

        Assert.Equal(admin.Id, owner.Id);
        Assert.False(owner.IsSystem);
        Assert.Equal(1, await db.Users.CountAsync(Ct));
    }

    [Fact]
    [RequiresPostgres]
    public async Task Resolve_prefers_the_system_owner_whatever_its_state_and_skips_inactive_role_owners()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var inactive = await AddUserAsync(db, "inactive-owner", role: BuiltinRoles.Owner, isActive: false);
        Assert.Null(await OwnerAccounts.ResolveAsync(db, Ct));

        var first = await AddUserAsync(db, "role-owner", role: BuiltinRoles.Owner);
        await AddUserAsync(db, "later-role-owner", role: BuiltinRoles.Owner);
        Assert.Equal(first.Id, (await OwnerAccounts.ResolveAsync(db, Ct))!.Id);

        // Locked out and inactive: sign-in is blocked, but it is still the account whose data this is.
        var system = await AddUserAsync(db, "system-owner", role: BuiltinRoles.Owner, isSystem: true, isActive: false, isLocked: true);
        Assert.Equal(system.Id, (await OwnerAccounts.ResolveAsync(db, Ct))!.Id);
        Assert.NotEqual(inactive.Id, system.Id);
    }

    [Fact]
    [RequiresPostgres]
    public async Task OwnerExists_means_an_owner_with_a_password()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var users = CreateUsers(db);

        await OwnerAccounts.EnsureAsync(db, null, null, Ct);
        Assert.False(await users.OwnerExistsAsync(Ct));

        await AddUserAsync(db, "member", role: null);
        await AddUserAsync(db, "passwordless-role-owner", role: BuiltinRoles.Owner, passwordHash: "");
        Assert.False(await users.OwnerExistsAsync(Ct));

        // Locked and disabled still counts: locking an owner out must not reopen owner setup.
        await AddUserAsync(db, "locked-role-owner", role: BuiltinRoles.Owner, isActive: false, isLocked: true);
        Assert.True(await users.OwnerExistsAsync(Ct));
    }

    [Fact]
    [RequiresPostgres]
    public async Task Bootstrap_claims_the_unclaimed_owner_and_keeps_its_id_and_data()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var audit = new RecordingAudit();
        var users = CreateUsers(db, audit);
        var unclaimed = await OwnerAccounts.EnsureAsync(db, null, null, Ct);
        await users.UpdateUiPreferencesAsync(
            unclaimed.Id,
            new UserUiPreferencesDto(null, null, null, null, null, RenderMarkdown: true),
            null,
            Ct);
        // Failed sign-in attempts from before the claim must not leave the new owner locked out.
        await db.Users.Where(user => user.Id == unclaimed.Id).ExecuteUpdateAsync(setters => setters
            .SetProperty(user => user.IsLocked, true)
            .SetProperty(user => user.FailedLoginCount, UserService.MaxFailedLogins)
            .SetProperty(user => user.LockedUntil, DateTime.UtcNow.AddMinutes(10)), Ct);
        audit.Actions.Clear();

        var owner = await users.BootstrapOwnerAsync("  Captain ", Password, null, Ct);

        Assert.Equal(unclaimed.Id, owner.Id);
        Assert.Equal("Captain", owner.Username);
        Assert.True(owner.IsSystem);
        Assert.True(owner.HasPassword);
        Assert.True(owner.IsActive);
        Assert.False(owner.IsLocked);
        Assert.Equal([BuiltinRoles.Owner], owner.Roles);
        Assert.True(owner.UiPreferences?.RenderMarkdown);
        Assert.True(await users.VerifyPasswordAsync(owner.Id, Password, Ct));
        Assert.Equal(0, (await db.Users.AsNoTracking().SingleAsync(Ct)).FailedLoginCount);
        Assert.True(await users.OwnerExistsAsync(Ct));
        Assert.Contains(AuditActions.OwnerClaim, audit.Actions);
        Assert.DoesNotContain(AuditActions.UserCreate, audit.Actions);
    }

    [Fact]
    [RequiresPostgres]
    public async Task Bootstrap_is_refused_once_an_owner_has_a_password_even_a_locked_one()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var users = CreateUsers(db);
        var owner = await users.BootstrapOwnerAsync("owner", Password, null, Ct);
        await db.Users.Where(user => user.Id == owner.Id).ExecuteUpdateAsync(setters => setters
            .SetProperty(user => user.IsLocked, true)
            .SetProperty(user => user.IsActive, false), Ct);

        await Assert.ThrowsAsync<OwnerAlreadyClaimedException>(() => users.BootstrapOwnerAsync("intruder", Password, null, Ct));

        Assert.Equal("owner", (await db.Users.AsNoTracking().SingleAsync(Ct)).Username);
        Assert.False(await users.VerifyPasswordAsync(owner.Id, "intruder-password", Ct));
    }

    [Fact]
    [RequiresPostgres]
    public async Task Bootstrap_is_refused_beside_a_role_owner_with_a_password_and_leaves_the_unclaimed_owner_alone()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var users = CreateUsers(db);
        await AddUserAsync(db, "inactive-role-owner", role: BuiltinRoles.Owner, isActive: false);
        var unclaimed = await OwnerAccounts.EnsureAsync(db, null, null, Ct);
        Assert.True(unclaimed.IsSystem);

        await Assert.ThrowsAsync<OwnerAlreadyClaimedException>(() => users.BootstrapOwnerAsync("intruder", Password, null, Ct));

        Assert.Equal(string.Empty, (await db.Users.AsNoTracking().SingleAsync(user => user.Id == unclaimed.Id, Ct)).PasswordHash);
    }

    [Fact]
    [RequiresPostgres]
    public async Task Bootstrap_refuses_a_username_that_belongs_to_someone_else()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var users = CreateUsers(db);
        var unclaimed = await OwnerAccounts.EnsureAsync(db, null, null, Ct);
        await AddUserAsync(db, "Eva", role: null);

        await Assert.ThrowsAsync<UsernameInUseException>(() => users.BootstrapOwnerAsync("eva", Password, null, Ct));
        Assert.False(await users.OwnerExistsAsync(Ct));

        // Its own current name is not a clash.
        var owner = await users.BootstrapOwnerAsync("OWNER", Password, null, Ct);
        Assert.Equal(unclaimed.Id, owner.Id);
        Assert.Equal("OWNER", owner.Username);
    }

    [Fact]
    [RequiresPostgres]
    public async Task Bootstrap_does_not_take_over_a_passwordless_user_that_only_holds_the_owner_role()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var users = CreateUsers(db);
        var roleOwner = await AddUserAsync(db, "role-owner", role: BuiltinRoles.Owner, passwordHash: "");

        var owner = await users.BootstrapOwnerAsync("owner", Password, null, Ct);

        Assert.NotEqual(roleOwner.Id, owner.Id);
        Assert.True(owner.IsSystem);
        Assert.Equal(string.Empty, (await db.Users.AsNoTracking().SingleAsync(user => user.Id == roleOwner.Id, Ct)).PasswordHash);
    }

    [Fact]
    [RequiresPostgres]
    public async Task Concurrent_claims_give_exactly_one_owner_and_one_winner()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using (var seed = database.CreateContext())
            await OwnerAccounts.EnsureAsync(seed, null, null, Ct);
        var contexts = Enumerable.Range(0, 5).Select(_ => database.CreateContext()).ToList();
        try
        {
            var attempts = await Task.WhenAll(contexts.Select(async (context, index) =>
            {
                try
                {
                    return (await CreateUsers(context).BootstrapOwnerAsync($"claimant{index}", $"{Password}-{index}", null, Ct)).Username;
                }
                catch (OwnerAlreadyClaimedException)
                {
                    return null;
                }
            }));

            var winner = Assert.Single(attempts, attempt => attempt is not null);
            await using var db = database.CreateContext();
            var row = await db.Users.AsNoTracking().SingleAsync(Ct);
            Assert.Equal(winner, row.Username);
            Assert.True(await CreateUsers(db).VerifyPasswordAsync(row.Id, $"{Password}-{winner![^1]}", Ct));
        }
        finally
        {
            foreach (var context in contexts)
                await context.DisposeAsync();
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task Setup_token_claims_the_unclaimed_owner_with_or_without_a_username()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var users = CreateUsers(db);
        var unclaimed = await OwnerAccounts.EnsureAsync(db, null, null, Ct);

        var setup = await users.CreateSetupTokenAsync(null, Ct);
        var owner = await users.RedeemSetupTokenAsync(setup.Token, Password, null, null, Ct);

        Assert.Equal(unclaimed.Id, owner.Id);
        Assert.Equal("owner", owner.Username);
        Assert.True(await users.VerifyPasswordAsync(owner.Id, Password, Ct));
        await Assert.ThrowsAsync<InviteTokenException>(() => users.RedeemSetupTokenAsync(setup.Token, Password, null, null, Ct));

        // With a claimed owner the token is a password reset, and the username is left alone.
        var reset = await users.CreateSetupTokenAsync(null, Ct);
        var after = await users.RedeemSetupTokenAsync(reset.Token, "another-password", "renamed", null, Ct);
        Assert.Equal(owner.Id, after.Id);
        Assert.Equal("owner", after.Username);
        Assert.True(await users.VerifyPasswordAsync(owner.Id, "another-password", Ct));
        Assert.Equal(1, await db.Users.CountAsync(Ct));
    }

    [Fact]
    [RequiresPostgres]
    public async Task A_setup_token_redeemed_twice_at_once_is_used_once_and_leaves_one_owner()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        string token;
        await using (var seed = database.CreateContext())
        {
            await OwnerAccounts.EnsureAsync(seed, null, null, Ct);
            token = (await CreateUsers(seed).CreateSetupTokenAsync(null, Ct)).Token;
        }
        var contexts = Enumerable.Range(0, 4).Select(_ => database.CreateContext()).ToList();
        try
        {
            var attempts = await Task.WhenAll(contexts.Select(async (context, index) =>
            {
                try
                {
                    await CreateUsers(context).RedeemSetupTokenAsync(token, Password, $"redeemer{index}", null, Ct);
                    return true;
                }
                catch (InviteTokenException)
                {
                    return false;
                }
            }));

            Assert.Single(attempts, succeeded => succeeded);
            await using var db = database.CreateContext();
            Assert.Equal(1, await db.Users.CountAsync(Ct));
        }
        finally
        {
            foreach (var context in contexts)
                await context.DisposeAsync();
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task A_setup_token_stays_usable_when_its_redemption_fails()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var users = CreateUsers(db);
        await OwnerAccounts.EnsureAsync(db, null, null, Ct);
        await AddUserAsync(db, "eva", role: null);
        var setup = await users.CreateSetupTokenAsync(null, Ct);

        await Assert.ThrowsAsync<UsernameInUseException>(() => users.RedeemSetupTokenAsync(setup.Token, Password, "eva", null, Ct));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => users.RedeemSetupTokenAsync(setup.Token, "short", "captain", null, Ct));
        // Still outstanding, so owner setup without the token stays closed.
        Assert.True(await users.HasSetupTokenAsync(Ct));
        Assert.False(await users.OwnerExistsAsync(Ct));

        var owner = await users.RedeemSetupTokenAsync(setup.Token, Password, "captain", null, Ct);
        Assert.Equal("captain", owner.Username);
        Assert.False(await users.HasSetupTokenAsync(Ct));
        Assert.True(await users.OwnerExistsAsync(Ct));
    }

    [Fact]
    [RequiresPostgres]
    public async Task The_unclaimed_owner_can_be_edited_and_given_a_password_by_an_administrator()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var users = CreateUsers(db);
        var unclaimed = await OwnerAccounts.EnsureAsync(db, null, null, Ct);

        // The Users page sends the active flag with every edit.
        var edited = await users.UpdateAsync(unclaimed.Id, new UpdateUserRequest(DisplayName: "Me", IsActive: true), null, Ct);
        Assert.Equal("Me", edited.DisplayName);
        await Assert.ThrowsAsync<InvalidOperationException>(
            () => users.UpdateAsync(unclaimed.Id, new UpdateUserRequest(IsActive: false), null, Ct));

        await users.ChangePasswordAsync(unclaimed.Id, Password, null, Ct);
        Assert.True(await users.OwnerExistsAsync(Ct));
        await Assert.ThrowsAsync<OwnerAlreadyClaimedException>(() => users.BootstrapOwnerAsync("intruder", Password, null, Ct));
    }

    [Fact]
    [RequiresPostgres]
    public async Task Bypass_principal_keeps_the_last_owner_when_the_database_stops_answering()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        var services = new ServiceCollection();
        var reachable = true;
        services.AddDbContext<CoveContext>(builder =>
        {
            if (reachable)
                database.Configure(builder);
            else
                builder.UseNpgsql("Host=127.0.0.1;Port=1;Database=unreachable;Username=u;Password=p;Timeout=1", npgsql => npgsql.UseVector());
        });
        var time = new ManualTimeProvider();
        var provider = new AuthBypassPrincipalProvider(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AuthBypassPrincipalProvider>.Instance,
            audit: null,
            time);
        var first = await provider.GetAsync(null, null, Ct);
        Assert.NotNull(first.UserId);

        reachable = false;
        time.Advance(TimeSpan.FromSeconds(31));
        var during = await provider.GetAsync(null, null, Ct);

        Assert.Equal(first.UserId, during.UserId);
    }

    [Fact]
    [RequiresPostgres]
    public async Task The_unclaimed_owner_gets_no_session_and_no_token_resolves_to_it()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var users = CreateUsers(db);
        var unclaimed = await OwnerAccounts.EnsureAsync(db, null, null, Ct);
        var config = new CoveConfiguration { Auth = { JwtSecret = "test-secret-that-is-long-enough-for-hmac" } };
        var tokens = new TokenService(db, config, new PermissionRegistry(), NullLogger<TokenService>.Instance);

        await Assert.ThrowsAsync<UnauthorizedException>(() => tokens.IssueForUserAsync(unclaimed.Id, null, null, Ct));
        Assert.Null(await tokens.ResolveExistingUserAsync(unclaimed.Id, null, null, Ct));
        Assert.False(await users.VerifyPasswordAsync(unclaimed.Id, string.Empty, Ct));
        Assert.Empty(await db.RefreshTokens.AsNoTracking().ToListAsync(Ct));

        // The same account signs in normally once it has a password.
        var owner = await users.BootstrapOwnerAsync("owner", Password, null, Ct);
        var pair = await tokens.IssueForUserAsync(owner.Id, null, null, Ct);
        Assert.Equal(unclaimed.Id, (await tokens.ResolveAsync($"Bearer {pair.AccessToken}", null, null, Ct))!.UserId);
    }

    [Fact]
    [RequiresPostgres]
    public async Task Bypass_principal_is_the_owner_and_creates_it_when_missing()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        var (provider, _) = CreateBypassProvider(database);

        var principal = await provider.GetAsync("127.0.0.1", "test", Ct);

        await using var db = database.CreateContext();
        var row = await db.Users.AsNoTracking().SingleAsync(Ct);
        Assert.Equal(row.Id, principal.UserId);
        Assert.Equal("owner", principal.Username);
        Assert.Equal(PrincipalKind.System, principal.Kind);
        Assert.Contains(Permissions.All, principal.Permissions);
        Assert.True(row.IsSystem);
    }

    [Fact]
    [RequiresPostgres]
    public async Task Bypass_principal_stays_the_owner_while_it_is_locked_out_and_follows_a_claim()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        var (provider, _) = CreateBypassProvider(database);
        await using var db = database.CreateContext();
        var users = CreateUsers(db);
        var before = await provider.GetAsync(null, null, Ct);

        var owner = await users.BootstrapOwnerAsync("captain", Password, null, Ct);
        for (var attempt = 0; attempt < UserService.MaxFailedLogins; attempt++)
            await users.RecordLoginFailureAsync(owner.Id, Ct);

        var after = await provider.GetAsync(null, null, Ct);
        Assert.Equal(before.UserId, after.UserId);
        Assert.Equal(owner.Id, after.UserId);
        Assert.Equal("captain", after.Username);
    }

    [Fact]
    [RequiresPostgres]
    public async Task Bypass_principal_notices_an_owner_changed_outside_this_process_after_its_cache_lifetime()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        var (provider, time) = CreateBypassProvider(database);
        var first = await provider.GetAsync(null, null, Ct);

        // As after manual SQL or a change made by another process: the row is gone and nothing
        // told this one.
        await using (var db = database.CreateContext())
            await db.Users.ExecuteDeleteAsync(Ct);

        time.Advance(TimeSpan.FromSeconds(31));
        var second = await provider.GetAsync(null, null, Ct);

        Assert.NotEqual(first.UserId, second.UserId);
        await using var check = database.CreateContext();
        Assert.Equal(second.UserId, (await check.Users.AsNoTracking().SingleAsync(Ct)).Id);
    }

    [Fact]
    [RequiresPostgres]
    public async Task Bypass_principal_does_not_reuse_the_last_owner_once_accounts_were_changed()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        var services = new ServiceCollection();
        var reachable = true;
        services.AddDbContext<CoveContext>(builder =>
        {
            if (reachable)
                database.Configure(builder);
            else
                builder.UseNpgsql("Host=127.0.0.1;Port=1;Database=unreachable;Username=u;Password=p;Timeout=1", npgsql => npgsql.UseVector());
        });
        var time = new ManualTimeProvider();
        var provider = new AuthBypassPrincipalProvider(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AuthBypassPrincipalProvider>.Instance,
            audit: null,
            time);
        var first = await provider.GetAsync(null, null, Ct);
        Assert.NotNull(first.UserId);

        // As after a backup restore: the ID last seen may now belong to someone else.
        reachable = false;
        OwnerAccounts.Invalidate();
        var whileUnknown = await provider.GetAsync(null, null, Ct);
        Assert.Null(whileUnknown.UserId);

        reachable = true;
        time.Advance(TimeSpan.FromSeconds(6));
        await using (var db = database.CreateContext())
        {
            var newcomer = await AddUserAsync(db, "restored-owner", BuiltinRoles.Owner, isSystem: true);
            await db.Users.Where(user => user.Id == first.UserId).ExecuteDeleteAsync(Ct);
            OwnerAccounts.Invalidate();
            // Requests arriving together all get the owner as it is now, none the one from before.
            var principals = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => provider.GetAsync(null, null, Ct).AsTask()));
            Assert.All(principals, principal => Assert.Equal(newcomer.Id, principal.UserId));
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task An_invite_gives_the_unclaimed_owner_its_password_and_keeps_the_account()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var users = CreateUsers(db);
        var unclaimed = await OwnerAccounts.EnsureAsync(db, null, null, Ct);

        // What the Users page offers for an account without a password.
        // Authentication is still off then, so the request runs as the owner.
        var actor = new CovePrincipal
        {
            UserId = unclaimed.Id,
            Username = unclaimed.Username,
            Kind = PrincipalKind.System,
            Roles = new HashSet<string>(),
            Permissions = new HashSet<string> { Permissions.All },
        };
        var invite = await users.CreateInviteAsync(unclaimed.Id, "http://cove.test", actor, Ct);
        var owner = await users.RedeemInviteAsync(invite.Token, Password, null, null, Ct);

        Assert.Equal(unclaimed.Id, owner.Id);
        Assert.True(await users.OwnerExistsAsync(Ct));
        Assert.True(await users.VerifyPasswordAsync(unclaimed.Id, Password, Ct));
        await Assert.ThrowsAsync<OwnerAlreadyClaimedException>(() => users.BootstrapOwnerAsync("second", Password, null, Ct));
        Assert.Single(await db.Users.AsNoTracking().ToListAsync(Ct));
    }

    [Fact]
    [RequiresPostgres]
    public async Task An_api_token_made_before_the_owner_had_a_password_works_only_once_it_has_one()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var users = CreateUsers(db);
        var unclaimed = await OwnerAccounts.EnsureAsync(db, null, null, Ct);
        var config = new CoveConfiguration { Auth = { JwtSecret = "test-secret-that-is-long-enough-for-hmac" } };
        var tokens = new TokenService(db, config, new PermissionRegistry(), NullLogger<TokenService>.Instance);

        // With authentication off the owner can create a token for itself.
        var issued = await tokens.CreateApiTokenAsync(unclaimed.Id, "script", null, null, null, Ct);
        Assert.Null(await tokens.ResolveAsync($"Bearer {issued.PlaintextToken}", null, null, Ct));

        await users.BootstrapOwnerAsync("owner", Password, null, Ct);

        var principal = await tokens.ResolveAsync($"Bearer {issued.PlaintextToken}", null, null, Ct);
        Assert.Equal(unclaimed.Id, principal!.UserId);
        Assert.Equal(PrincipalKind.ApiToken, principal.Kind);
    }

    [Fact]
    public async Task Bypass_principal_has_no_user_only_while_the_database_cannot_be_reached()
    {
        var services = new ServiceCollection();
        services.AddDbContext<CoveContext>(builder => builder.UseNpgsql(
            "Host=127.0.0.1;Port=1;Database=unreachable;Username=u;Password=p;Timeout=1",
            npgsql => npgsql.UseVector()));
        var provider = new AuthBypassPrincipalProvider(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AuthBypassPrincipalProvider>.Instance);

        var principal = await provider.GetAsync(null, null, Ct);

        Assert.Null(principal.UserId);
        Assert.Equal(PrincipalKind.System, principal.Kind);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static UserService CreateUsers(CoveContext db, IAuditService? audit = null)
        => new(db, audit ?? new RecordingAudit(), NullLogger<UserService>.Instance);

    private static (AuthBypassPrincipalProvider Provider, ManualTimeProvider Time) CreateBypassProvider(CovePostgresDatabase database)
    {
        var services = new ServiceCollection();
        services.AddDbContext<CoveContext>(builder => database.Configure(builder));
        var time = new ManualTimeProvider();
        var provider = new AuthBypassPrincipalProvider(
            services.BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            NullLogger<AuthBypassPrincipalProvider>.Instance,
            audit: null,
            time);
        return (provider, time);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresPostgres]
    public async Task The_only_owner_with_a_password_cannot_go_away(bool byRole)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var builtin = await OwnerAccounts.EnsureAsync(db, null, null, Ct);
        var owner = await AddUserAsync(db, "role-owner", role: BuiltinRoles.Owner);
        var users = new UserService(db, new RecordingAudit(), NullLogger<UserService>.Instance);
        Task RemoveAsync() => byRole ? users.SetRolesAsync(owner.Id, [], null, Ct) : users.DeleteAsync(owner.Id, null, Ct);

        await Assert.ThrowsAsync<LastOwnerException>(RemoveAsync);
        Assert.True(await OwnerAccounts.ClaimedOwnerExistsAsync(db, Ct));

        await users.ChangePasswordAsync(builtin.Id, Password, null, Ct);
        await RemoveAsync();
        Assert.True(await OwnerAccounts.ClaimedOwnerExistsAsync(db, Ct));
    }

    private static async Task<User> AddUserAsync(
        CoveContext db,
        string username,
        string? role,
        bool isSystem = false,
        bool isActive = true,
        bool isLocked = false,
        string passwordHash = "hash")
    {
        var now = DateTime.UtcNow;
        var user = new User
        {
            Username = username,
            PasswordHash = passwordHash,
            PasswordAlgo = "test",
            IsSystem = isSystem,
            IsActive = isActive,
            IsLocked = isLocked,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(Ct);
        if (role is not null)
        {
            var roleRow = role == BuiltinRoles.Owner
                ? await OwnerAccounts.EnsureOwnerRoleAsync(db, Ct)
                : await db.Roles.SingleAsync(row => row.Name == role, Ct);
            db.UserRoleAssignments.Add(new UserRoleAssignment { UserId = user.Id, RoleId = roleRow.Id, GrantedAt = now });
            await db.SaveChangesAsync(Ct);
        }

        return user;
    }

    private sealed class ManualTimeProvider : TimeProvider
    {
        private DateTimeOffset _now = DateTimeOffset.UtcNow;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan by) => _now += by;
    }

    private sealed class RecordingAudit : IAuditService
    {
        public List<string> Actions { get; } = [];

        public Task LogAsync(string action, string outcome, CovePrincipal? actor = null,
            string? targetKind = null, string? targetId = null, object? detail = null,
            CancellationToken ct = default)
        {
            lock (Actions)
                Actions.Add(action);
            return Task.CompletedTask;
        }
    }
}

/// <summary>
/// The cached owner is invalidated through a process-wide counter, which every test that edits
/// users moves. These tests assert on what happens between invalidations, so they run on their own.
/// </summary>
[CollectionDefinition(Name, DisableParallelization = true)]
public sealed class OwnerAccountCacheCollection
{
    public const string Name = "Owner account cache";
}
