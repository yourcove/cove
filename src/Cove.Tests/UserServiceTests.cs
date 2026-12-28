using Cove.Core.Auth;
using Cove.Core.Entities.Auth;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Auth;
using Cove.Tests.Postgres;
using System.Data.Common;
using System.IdentityModel.Tokens.Jwt;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Metadata;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Tests;

/// <summary>
/// Integration tests for UserService against a PostgreSQL CoveContext.
/// Focused on lockout, password verification, and audit emission behavior.
/// </summary>
public class UserServiceTests
{
    [Fact]
    public void UiPreferences_RoundTripsChordHintVisibility()
    {
        var preferences = new UserUiPreferencesDto(
            null, null, null, null, null,
            KeyboardShortcuts: new UserKeyboardShortcutPreferencesDto("cove:native", [], false));

        var json = Assert.IsType<string>(UserService.SerializeUiPreferences(preferences));
        var restored = JsonSerializer.Deserialize<UserUiPreferencesDto>(json, new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            PropertyNameCaseInsensitive = true,
        });

        Assert.False(restored?.KeyboardShortcuts?.ShowChordHints);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void UiPreferences_RoundTripsMarkdownRenderingPreference(bool enabled)
    {
        var preferences = new UserUiPreferencesDto(
            null, null, null, null, null,
            RenderMarkdown: enabled);

        var json = Assert.IsType<string>(UserService.SerializeUiPreferences(preferences));
        var restored = UserService.ParseUiPreferences(json);

        Assert.Equal(enabled, restored?.RenderMarkdown);
    }

    [Theory]
    [InlineData("origin")]
    [InlineData("previous")]
    public void UiPreferences_RoundTripsBackNavigationTarget(string target)
    {
        var preferences = new UserUiPreferencesDto(null, null, null, null, null) { BackNavigationTarget = target };

        var json = Assert.IsType<string>(UserService.SerializeUiPreferences(preferences));
        var restored = UserService.ParseUiPreferences(json);

        Assert.Equal(target, restored?.BackNavigationTarget);
    }

    [Fact]
    public void UiPreferences_NormalizesBackNavigationTargetCase()
    {
        var preferences = new UserUiPreferencesDto(null, null, null, null, null) { BackNavigationTarget = " Previous " };

        var restored = UserService.ParseUiPreferences(UserService.SerializeUiPreferences(preferences));

        Assert.Equal("previous", restored?.BackNavigationTarget);
    }

    [Fact]
    public void UiPreferences_DropsUnknownBackNavigationTarget()
    {
        var preferences = new UserUiPreferencesDto(null, null, null, null, null) { BackNavigationTarget = "sideways" };

        Assert.Null(UserService.SerializeUiPreferences(preferences));
    }

    [Fact]
    [RequiresPostgres]
    public async Task DeleteAsync_removes_user_owned_library_data_and_preserves_unowned_data()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        var user = new User
        {
            Username = "disposable",
            PasswordHash = "hash",
            PasswordAlgo = "test",
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        db.Users.Add(user);
        var performer = new Performer { Name = "Suggested performer" };
        var face = new Face();
        db.Performers.Add(performer);
        db.Faces.Add(face);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var profile = new SegmentDisplayProfile { Name = "Personal", UserId = user.Id, Version = 1 };
        var systemProfile = new SegmentDisplayProfile { Name = "System", IsSystem = true, Version = 1 };
        db.SegmentDisplayProfiles.AddRange(profile, systemProfile);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var playback = new PlaybackSession
        {
            UserId = user.Id,
            HostType = InteractionHostType.Video,
            HostId = 1,
            SessionId = Guid.NewGuid(),
        };
        db.PlaybackSessions.Add(playback);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        db.SavedFilters.AddRange(
            new SavedFilter { Mode = "videos", Name = "Mine", UserId = user.Id },
            new SavedFilter { Mode = "videos", Name = "Legacy", UserId = null });
        db.Ratings.Add(new Rating { UserId = user.Id, HostType = RatingHostType.Video, HostId = 1, Value = 80 });
        db.UserEntityAffinities.Add(new UserEntityAffinity { UserId = user.Id, HostType = AffinityHostType.Video, HostId = 1, IsFavorite = true });
        db.UserBookmarks.Add(new UserBookmark { UserId = user.Id, HostType = AffinityHostType.Video, HostId = 1 });
        db.Interactions.Add(new Interaction { UserId = user.Id, HostType = InteractionHostType.Video, HostId = 1, Kind = InteractionKind.OpenDetail });
        db.PlaybackIntervals.Add(new PlaybackInterval { UserId = user.Id, PlaybackSessionId = playback.Id, HostType = InteractionHostType.Video, HostId = 1, StartSec = 0, EndSec = 1 });
        db.UserSessions.Add(new UserSession { UserId = user.Id });
        db.FaceSuggestionDecisions.Add(new FaceSuggestionDecision { UserId = user.Id, FaceId = face.Id, PerformerId = performer.Id });
        db.SegmentDisplayRules.AddRange(
            new SegmentDisplayRule { ProfileId = profile.Id },
            new SegmentDisplayRule { ProfileId = systemProfile.Id, UserId = user.Id },
            new SegmentDisplayRule { ProfileId = systemProfile.Id });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await new UserService(db, new NoopAudit(), NullLogger<UserService>.Instance)
            .DeleteAsync(user.Id, null, TestContext.Current.CancellationToken);

        Assert.False(await db.Users.AnyAsync(row => row.Id == user.Id, TestContext.Current.CancellationToken));
        Assert.False(await db.SavedFilters.AnyAsync(row => row.UserId == user.Id, TestContext.Current.CancellationToken));
        Assert.False(await db.Ratings.AnyAsync(row => row.UserId == user.Id, TestContext.Current.CancellationToken));
        Assert.False(await db.UserEntityAffinities.AnyAsync(row => row.UserId == user.Id, TestContext.Current.CancellationToken));
        Assert.False(await db.UserBookmarks.AnyAsync(row => row.UserId == user.Id, TestContext.Current.CancellationToken));
        Assert.False(await db.Interactions.AnyAsync(row => row.UserId == user.Id, TestContext.Current.CancellationToken));
        Assert.False(await db.PlaybackSessions.AnyAsync(row => row.UserId == user.Id, TestContext.Current.CancellationToken));
        Assert.False(await db.PlaybackIntervals.AnyAsync(row => row.UserId == user.Id, TestContext.Current.CancellationToken));
        Assert.False(await db.UserSessions.AnyAsync(row => row.UserId == user.Id, TestContext.Current.CancellationToken));
        Assert.False(await db.FaceSuggestionDecisions.AnyAsync(row => row.UserId == user.Id, TestContext.Current.CancellationToken));
        Assert.False(await db.SegmentDisplayProfiles.AnyAsync(row => row.UserId == user.Id, TestContext.Current.CancellationToken));
        Assert.False(await db.SegmentDisplayRules.AnyAsync(row => row.UserId == user.Id, TestContext.Current.CancellationToken));
        Assert.False(await db.SegmentDisplayRules.AnyAsync(row => row.ProfileId == profile.Id, TestContext.Current.CancellationToken));
        Assert.Single(await db.SavedFilters.Where(row => row.UserId == null).ToListAsync(TestContext.Current.CancellationToken));
        Assert.Single(await db.SegmentDisplayProfiles.Where(row => row.IsSystem).ToListAsync(TestContext.Current.CancellationToken));
        Assert.Single(await db.SegmentDisplayRules.Where(row => row.ProfileId == systemProfile.Id).ToListAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void User_owned_entities_cascade_when_their_user_is_deleted()
    {
        // Reads only the model, so it needs no server.
        using var db = new CoveContext(new DbContextOptionsBuilder<CoveContext>()
            .UseNpgsql("Host=localhost;Database=model_only;Username=model_only;Password=model_only", npgsql => npgsql.UseVector())
            .Options);
        var ownedTypes = db.Model.GetEntityTypes()
            .Where(entityType => entityType.ClrType.Assembly == typeof(User).Assembly
                && entityType.FindProperty("UserId") is not null)
            .ToList();

        foreach (var entityType in ownedTypes)
        {
            var userForeignKey = entityType.GetForeignKeys().SingleOrDefault(foreignKey =>
                foreignKey.PrincipalEntityType.ClrType == typeof(User)
                && foreignKey.Properties.Select(property => property.Name).SequenceEqual(["UserId"]));
            Assert.True(userForeignKey is not null, $"{entityType.DisplayName()} does not have a UserId foreign key to User.");
            Assert.Equal(DeleteBehavior.Cascade, userForeignKey!.DeleteBehavior);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task RecordLoginFailure_locks_account_after_threshold()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        db.Users.Add(new User
        {
            Username = "bob",
            DisplayName = "Bob",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("correct-horse-battery-staple", workFactor: 4),
            PasswordAlgo = "bcrypt",
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var userId = (await db.Users.AsNoTracking().FirstAsync(u => u.Username == "bob", cancellationToken: TestContext.Current.CancellationToken)).Id;

        var svc = new UserService(db, new NoopAudit(), NullLogger<UserService>.Instance);

        for (var i = 0; i < UserService.MaxFailedLogins - 1; i++)
            await svc.RecordLoginFailureAsync(userId, TestContext.Current.CancellationToken);

        var midway = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(midway.IsLocked);
        Assert.Equal(UserService.MaxFailedLogins - 1, midway.FailedLoginCount);

        await svc.RecordLoginFailureAsync(userId, TestContext.Current.CancellationToken);

        var locked = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(locked.IsLocked);
        Assert.Equal(UserService.MaxFailedLogins, locked.FailedLoginCount);
        Assert.NotNull(locked.LockedUntil);
    }

    [Fact]
    [RequiresPostgres]
    public async Task RecordLoginFailure_after_lockout_expires_starts_a_new_window()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        var user = new User
        {
            Username = "bob",
            PasswordHash = "hash",
            PasswordAlgo = "test",
            IsActive = true,
            IsLocked = true,
            FailedLoginCount = UserService.MaxFailedLogins,
            LockedUntil = DateTime.UtcNow.AddMinutes(-1),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var svc = new UserService(db, new NoopAudit(), NullLogger<UserService>.Instance);

        await svc.RecordLoginFailureAsync(user.Id, TestContext.Current.CancellationToken);

        var after = await db.Users.AsNoTracking().FirstAsync(u => u.Id == user.Id, TestContext.Current.CancellationToken);
        Assert.False(after.IsLocked);
        Assert.Null(after.LockedUntil);
        Assert.Equal(1, after.FailedLoginCount);
    }

    [Fact]
    [RequiresPostgres]
    public async Task RecordLoginFailure_locks_again_after_a_full_new_window_of_failures()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        var expiredAt = DateTime.UtcNow.AddMinutes(-1);
        var user = new User
        {
            Username = "bob",
            PasswordHash = "hash",
            PasswordAlgo = "test",
            IsActive = true,
            IsLocked = true,
            FailedLoginCount = UserService.MaxFailedLogins,
            LockedUntil = expiredAt,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        db.Users.Add(user);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var svc = new UserService(db, new NoopAudit(), NullLogger<UserService>.Instance);

        for (var i = 0; i < UserService.MaxFailedLogins - 1; i++)
            await svc.RecordLoginFailureAsync(user.Id, TestContext.Current.CancellationToken);

        var midway = await db.Users.AsNoTracking().FirstAsync(u => u.Id == user.Id, TestContext.Current.CancellationToken);
        Assert.False(midway.IsLocked);
        Assert.Null(midway.LockedUntil);
        Assert.Equal(UserService.MaxFailedLogins - 1, midway.FailedLoginCount);

        await svc.RecordLoginFailureAsync(user.Id, TestContext.Current.CancellationToken);

        var relocked = await db.Users.AsNoTracking().FirstAsync(u => u.Id == user.Id, TestContext.Current.CancellationToken);
        Assert.True(relocked.IsLocked);
        Assert.Equal(UserService.MaxFailedLogins, relocked.FailedLoginCount);
        Assert.NotNull(relocked.LockedUntil);
        Assert.True(relocked.LockedUntil > DateTime.UtcNow);
        Assert.True(UserService.IsLockedOut(relocked, DateTime.UtcNow));
    }

    [Fact]
    [RequiresPostgres]
    public async Task RecordLoginFailure_counts_every_failure_when_they_arrive_together()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        int userId;
        await using (var seed = database.CreateContext())
        {
            var user = new User
            {
                Username = "bob",
                PasswordHash = "hash",
                PasswordAlgo = "test",
                IsActive = true,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            };
            seed.Users.Add(user);
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
            userId = user.Id;
        }

        // Each failure gets its own context, as concurrent login requests would.
        var contexts = Enumerable.Range(0, UserService.MaxFailedLogins).Select(_ => database.CreateContext()).ToList();
        try
        {
            await Task.WhenAll(contexts.Select(context =>
                new UserService(context, new NoopAudit(), NullLogger<UserService>.Instance)
                    .RecordLoginFailureAsync(userId, TestContext.Current.CancellationToken)));
        }
        finally
        {
            foreach (var context in contexts)
                await context.DisposeAsync();
        }

        await using var db = database.CreateContext();
        var after = await db.Users.AsNoTracking().FirstAsync(u => u.Id == userId, TestContext.Current.CancellationToken);
        Assert.Equal(UserService.MaxFailedLogins, after.FailedLoginCount);
        Assert.True(after.IsLocked);
        Assert.NotNull(after.LockedUntil);
    }

    [Fact]
    [RequiresPostgres]
    public async Task Failed_login_lockout_leaves_sessions_and_api_tokens_working_but_an_open_ended_lock_does_not()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        await SeedOwnerAsync(db);

        var ct = TestContext.Current.CancellationToken;
        var config = new CoveConfiguration { Auth = { JwtSecret = "test-secret-that-is-long-enough-for-hmac" } };
        var tokens = new TokenService(db, config, new PermissionRegistry(), NullLogger<TokenService>.Instance);
        var users = new UserService(db, new NoopAudit(), NullLogger<UserService>.Instance);
        var pair = await tokens.IssueForUserAsync(1, "127.0.0.1", "test", ct);
        var apiToken = await tokens.CreateApiTokenAsync(1, "script", null, null, null, ct);

        for (var attempt = 0; attempt < UserService.MaxFailedLogins; attempt++)
            await users.RecordLoginFailureAsync(1, ct);

        Assert.True((await users.GetAsync(1, ct))!.IsLocked);
        Assert.NotNull(await tokens.ResolveAsync($"Bearer {pair.AccessToken}", "127.0.0.1", "test", ct));
        Assert.NotNull(await tokens.ResolveAsync($"Bearer {apiToken.PlaintextToken}", "127.0.0.1", "test", ct));
        var refreshed = await tokens.RefreshAsync(pair.RefreshToken, "127.0.0.1", "test", ct);
        Assert.NotNull(await tokens.ResolveAsync($"Bearer {refreshed.AccessToken}", "127.0.0.1", "test", ct));

        await db.Users.Where(u => u.Id == 1).ExecuteUpdateAsync(s => s.SetProperty(u => u.LockedUntil, (DateTime?)null), ct);

        Assert.Null(await tokens.ResolveAsync($"Bearer {refreshed.AccessToken}", "127.0.0.1", "test", ct));
        Assert.Null(await tokens.ResolveAsync($"Bearer {apiToken.PlaintextToken}", "127.0.0.1", "test", ct));
        await Assert.ThrowsAsync<UnauthorizedException>(() => tokens.RefreshAsync(refreshed.RefreshToken, "127.0.0.1", "test", ct));
        await Assert.ThrowsAsync<UnauthorizedException>(() => tokens.IssueForUserAsync(1, "127.0.0.1", "test", ct));
    }

    [Fact]
    [RequiresPostgres]
    public async Task Lockout_ends_at_LockedUntil_but_a_lock_without_an_end_time_stays()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        User LockedUser(string username, DateTime? lockedUntil) => new()
        {
            Username = username,
            PasswordHash = "hash",
            PasswordAlgo = "test",
            IsActive = true,
            IsLocked = true,
            FailedLoginCount = UserService.MaxFailedLogins,
            LockedUntil = lockedUntil,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        var expired = LockedUser("expired", DateTime.UtcNow.AddMinutes(-1));
        var current = LockedUser("current", DateTime.UtcNow.AddMinutes(10));
        var indefinite = LockedUser("indefinite", null);
        db.Users.AddRange(expired, current, indefinite);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var svc = new UserService(db, new NoopAudit(), NullLogger<UserService>.Instance);
        var config = new CoveConfiguration { Auth = { JwtSecret = "test-secret-that-is-long-enough-for-hmac" } };
        var tokens = new TokenService(db, config, new PermissionRegistry(), NullLogger<TokenService>.Instance);
        var notLockedOut = await db.Users.AsNoTracking()
            .Where(UserService.IsNotLockedOut(DateTime.UtcNow))
            .Select(u => u.Username)
            .ToListAsync(TestContext.Current.CancellationToken);

        Assert.Equal(["expired"], notLockedOut);
        Assert.False((await svc.GetAsync(expired.Id, TestContext.Current.CancellationToken))!.IsLocked);
        Assert.True((await svc.GetAsync(current.Id, TestContext.Current.CancellationToken))!.IsLocked);
        Assert.True((await svc.GetAsync(indefinite.Id, TestContext.Current.CancellationToken))!.IsLocked);
        Assert.NotNull(await tokens.ResolveExistingUserAsync(expired.Id, null, null, TestContext.Current.CancellationToken));
        Assert.NotNull(await tokens.ResolveExistingUserAsync(current.Id, null, null, TestContext.Current.CancellationToken));
        Assert.Null(await tokens.ResolveExistingUserAsync(indefinite.Id, null, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    [RequiresPostgres]
    public async Task VerifyPassword_returns_false_for_wrong_password()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        db.Users.Add(new User
        {
            Username = "alice",
            DisplayName = "Alice",
            PasswordHash = BCrypt.Net.BCrypt.HashPassword("hunter2", workFactor: 4),
            PasswordAlgo = "bcrypt",
            IsActive = true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var userId = (await db.Users.AsNoTracking().FirstAsync(cancellationToken: TestContext.Current.CancellationToken)).Id;

        var svc = new UserService(db, new NoopAudit(), NullLogger<UserService>.Instance);
        Assert.True(await svc.VerifyPasswordAsync(userId, "hunter2", TestContext.Current.CancellationToken));
        Assert.False(await svc.VerifyPasswordAsync(userId, "wrong", TestContext.Current.CancellationToken));
        Assert.False(await svc.VerifyPasswordAsync(99999, "anything", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void Username_validation_rejects_empty_and_too_long()
    {
        Assert.Throws<InvalidOperationException>(() => UserService.Validation.Username(""));
        Assert.Throws<InvalidOperationException>(() => UserService.Validation.Username(new string('a', 200)));
        UserService.Validation.Username("good_name");
    }

    [Fact]
    public void Password_validation_rejects_short()
    {
        Assert.Throws<InvalidOperationException>(() => UserService.Validation.Password("short"));
        UserService.Validation.Password("longenough123");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [RequiresPostgres]
    public async Task Direct_user_creation_requires_a_password(string? password)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        var svc = new UserService(db, new NoopAudit(), NullLogger<UserService>.Instance);

        await Assert.ThrowsAsync<InvalidOperationException>(
            () => svc.CreateAsync(new CreateUserRequest("password-required", password!), null, TestContext.Current.CancellationToken));
        Assert.Empty(db.Users);
    }

    [Fact]
    [RequiresPostgres]
    public async Task BootstrapOwner_creates_single_owner_account()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        var svc = new UserService(db, new NoopAudit(), NullLogger<UserService>.Instance);

        Assert.False(await svc.OwnerExistsAsync(TestContext.Current.CancellationToken));

        var owner = await svc.BootstrapOwnerAsync("owner", "longenough123", null, TestContext.Current.CancellationToken);

        Assert.True(owner.IsSystem);
        Assert.True(owner.HasPassword);
        Assert.Contains(BuiltinRoles.Owner, owner.Roles);
        Assert.True(await svc.OwnerExistsAsync(TestContext.Current.CancellationToken));
        await Assert.ThrowsAnyAsync<InvalidOperationException>(() => svc.BootstrapOwnerAsync("other", "longenough123", null, TestContext.Current.CancellationToken));
    }

    [Fact]
    [RequiresPostgres]
    public async Task Existing_user_invite_can_reset_password_once()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        var svc = new UserService(db, new NoopAudit(), NullLogger<UserService>.Instance);
        var user = await svc.CreateAsync(new CreateUserRequest("invitee", "oldpassword123", DisplayName: "Invitee"), null, TestContext.Current.CancellationToken);

        Assert.True(user.HasPassword);

        var invite = await svc.CreateInviteAsync(user.Id, "http://cove.local", null, TestContext.Current.CancellationToken);
        Assert.Contains("/auth/redeem-invite?token=", invite.Url, StringComparison.Ordinal);

        var redeemed = await svc.RedeemInviteAsync(invite.Token, "newpassword123", null, null, TestContext.Current.CancellationToken);

        Assert.True(redeemed.HasPassword);
        Assert.False(redeemed.MustChangePassword);
        Assert.False(await svc.VerifyPasswordAsync(user.Id, "oldpassword123", TestContext.Current.CancellationToken));
        Assert.True(await svc.VerifyPasswordAsync(user.Id, "newpassword123", TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InviteTokenException>(() => svc.RedeemInviteAsync(invite.Token, "anotherpass123", null, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    [RequiresPostgres]
    public async Task Pending_invite_can_create_user_with_recipient_username()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        var svc = new UserService(db, new NoopAudit(), NullLogger<UserService>.Instance);

        var invite = await svc.CreatePendingInviteAsync(new CreateInviteRequest(DisplayName: "Invited User", Email: "invitee@example.test"), "http://cove.local", null, TestContext.Current.CancellationToken);
        var info = await svc.GetInviteInfoAsync(invite.Token, TestContext.Current.CancellationToken);

        Assert.NotNull(info);
        Assert.True(info.UsernameRequired);
        Assert.Null(info.Username);

        await Assert.ThrowsAsync<InviteTokenException>(() => svc.RedeemInviteAsync(invite.Token, "newpassword123", null, null, TestContext.Current.CancellationToken));

        var redeemed = await svc.RedeemInviteAsync(invite.Token, "newpassword123", "chosen-name", null, TestContext.Current.CancellationToken);

        Assert.Equal("chosen-name", redeemed.Username);
        Assert.Equal("Invited User", redeemed.DisplayName);
        Assert.Equal("invitee@example.test", redeemed.Email);
        Assert.True(redeemed.HasPassword);
        Assert.True(await svc.VerifyPasswordAsync(redeemed.Id, "newpassword123", TestContext.Current.CancellationToken));
    }

    [Fact]
    [RequiresPostgres]
    public async Task Setup_token_bootstraps_owner_once()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        var svc = new UserService(db, new NoopAudit(), NullLogger<UserService>.Instance);

        var setup = await svc.CreateSetupTokenAsync(null, TestContext.Current.CancellationToken);
        Assert.True(await svc.HasSetupTokenAsync(TestContext.Current.CancellationToken));

        var owner = await svc.RedeemSetupTokenAsync(setup.Token, "ownerpass123", "owner", null, TestContext.Current.CancellationToken);

        Assert.Equal("owner", owner.Username);
        Assert.Contains(BuiltinRoles.Owner, owner.Roles);
        Assert.False(await svc.HasSetupTokenAsync(TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<InviteTokenException>(() => svc.RedeemSetupTokenAsync(setup.Token, "ownerpass123", "owner", null, TestContext.Current.CancellationToken));
    }

    [Fact]
    [RequiresPostgres]
    public async Task Issued_jwt_has_expiry_live_session_and_refresh_uses_configured_ttl()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        await SeedOwnerAsync(db);

        var config = new CoveConfiguration { Auth = { JwtSecret = "test-secret-that-is-long-enough-for-hmac", AccessTokenMinutes = 15, RefreshTokenDays = 30 } };
        var tokens = new TokenService(db, config, new PermissionRegistry(), NullLogger<TokenService>.Instance);

        var pair = await tokens.IssueForUserAsync(1, "127.0.0.1", "test", TestContext.Current.CancellationToken);
        var jwt = new JwtSecurityTokenHandler().ReadJwtToken(pair.AccessToken);
        var principal = await tokens.ResolveAsync($"Bearer {pair.AccessToken}", "127.0.0.1", "test", TestContext.Current.CancellationToken);

        Assert.Contains(jwt.Claims, claim => string.Equals(claim.Type, JwtRegisteredClaimNames.Exp, StringComparison.Ordinal));
        Assert.NotNull(principal);
        Assert.InRange(pair.AccessExpires - DateTime.UtcNow, TimeSpan.FromMinutes(14), TimeSpan.FromMinutes(16));
        Assert.InRange(pair.RefreshExpires - DateTime.UtcNow, TimeSpan.FromDays(29), TimeSpan.FromDays(31));
    }

    [Fact]
    [RequiresPostgres]
    public async Task ResolveExistingUserAsync_builds_host_owned_principal_and_rejects_unusable_accounts()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        await SeedOwnerAsync(db);
        db.Users.AddRange(
            new User
            {
                Id = 2,
                Username = "inactive",
                PasswordHash = "hash",
                PasswordAlgo = "test",
                IsActive = false,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            },
            new User
            {
                Id = 3,
                Username = "locked",
                PasswordHash = "hash",
                PasswordAlgo = "test",
                IsActive = true,
                IsLocked = true,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow,
            });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        var config = new CoveConfiguration { Auth = { JwtSecret = "test-secret-that-is-long-enough-for-hmac" } };
        var tokens = new TokenService(db, config, new PermissionRegistry(), NullLogger<TokenService>.Instance);

        var principal = await tokens.ResolveExistingUserAsync(1, "127.0.0.1", "test-agent", TestContext.Current.CancellationToken);

        Assert.NotNull(principal);
        Assert.Equal(1, principal.UserId);
        Assert.Equal("owner", principal.Username);
        Assert.Equal(PrincipalKind.User, principal.Kind);
        Assert.Contains(BuiltinRoles.Owner, principal.Roles);
        Assert.Contains(Permissions.All, principal.Permissions);
        Assert.Equal("127.0.0.1", principal.Ip);
        Assert.Equal("test-agent", principal.UserAgent);
        Assert.Null(await tokens.ResolveExistingUserAsync(999, null, null, TestContext.Current.CancellationToken));
        Assert.Null(await tokens.ResolveExistingUserAsync(2, null, null, TestContext.Current.CancellationToken));
        Assert.Null(await tokens.ResolveExistingUserAsync(3, null, null, TestContext.Current.CancellationToken));
    }

    [Fact]
    [RequiresPostgres]
    public async Task ResolveAsync_rejects_jwt_after_session_is_revoked()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        await SeedOwnerAsync(db);

        var config = new CoveConfiguration { Auth = { JwtSecret = "test-secret-that-is-long-enough-for-hmac", AccessTokenMinutes = 15, RefreshTokenDays = 30 } };
        var tokens = new TokenService(db, config, new PermissionRegistry(), NullLogger<TokenService>.Instance);

        var pair = await tokens.IssueForUserAsync(1, "127.0.0.1", "test", TestContext.Current.CancellationToken);

        Assert.NotNull(await tokens.ResolveAsync($"Bearer {pair.AccessToken}", "127.0.0.1", "test", TestContext.Current.CancellationToken));

        var session = await db.RefreshTokens.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
        session.RevokedAt = DateTime.UtcNow;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.Null(await tokens.ResolveAsync($"Bearer {pair.AccessToken}", "127.0.0.1", "test", TestContext.Current.CancellationToken));
    }

    [Fact]
    [RequiresPostgres]
    public async Task Existing_sessions_and_api_tokens_reject_a_user_who_loses_their_password()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        await SeedOwnerAsync(db);

        var config = new CoveConfiguration { Auth = { JwtSecret = "test-secret-that-is-long-enough-for-hmac", AccessTokenMinutes = 15, RefreshTokenDays = 30 } };
        var tokens = new TokenService(db, config, new PermissionRegistry(), NullLogger<TokenService>.Instance);
        var pair = await tokens.IssueForUserAsync(1, "127.0.0.1", "test", TestContext.Current.CancellationToken);
        var apiToken = await tokens.CreateApiTokenAsync(1, "test token", null, null, null, TestContext.Current.CancellationToken);

        var user = await db.Users.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
        user.PasswordHash = string.Empty;
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<UnauthorizedException>(
            () => tokens.RefreshAsync(pair.RefreshToken, "127.0.0.1", "test", TestContext.Current.CancellationToken));
        Assert.Null(await tokens.ResolveAsync($"Bearer {pair.AccessToken}", "127.0.0.1", "test", TestContext.Current.CancellationToken));
        Assert.Null(await tokens.ResolveAsync($"Bearer {apiToken.PlaintextToken}", "127.0.0.1", "test", TestContext.Current.CancellationToken));
    }

    [Fact]
    [RequiresPostgres]
    public async Task Recent_refresh_token_reuse_does_not_revoke_the_rotated_session()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        await SeedOwnerAsync(db);

        var config = new CoveConfiguration { Auth = { JwtSecret = "test-secret-that-is-long-enough-for-hmac" } };
        var tokens = new TokenService(db, config, new PermissionRegistry(), NullLogger<TokenService>.Instance);
        var original = await tokens.IssueForUserAsync(1, "127.0.0.1", "test", TestContext.Current.CancellationToken);
        var rotated = await tokens.RefreshAsync(original.RefreshToken, "127.0.0.1", "test", TestContext.Current.CancellationToken);

        var exception = await Record.ExceptionAsync(
            () => tokens.RefreshAsync(original.RefreshToken, "127.0.0.1", "test", TestContext.Current.CancellationToken));

        Assert.IsType<RefreshTokenConflictException>(exception);
        Assert.NotNull(await tokens.ResolveAsync($"Bearer {rotated.AccessToken}", "127.0.0.1", "test", TestContext.Current.CancellationToken));
    }

    [Fact]
    [RequiresPostgres]
    public async Task Recent_refresh_token_reuse_preserves_an_active_later_descendant()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        await SeedOwnerAsync(db);

        var config = new CoveConfiguration { Auth = { JwtSecret = "test-secret-that-is-long-enough-for-hmac" } };
        var tokens = new TokenService(db, config, new PermissionRegistry(), NullLogger<TokenService>.Instance);
        var original = await tokens.IssueForUserAsync(1, "127.0.0.1", "test", TestContext.Current.CancellationToken);
        var firstRotation = await tokens.RefreshAsync(original.RefreshToken, "127.0.0.1", "test", TestContext.Current.CancellationToken);
        var secondRotation = await tokens.RefreshAsync(firstRotation.RefreshToken, "127.0.0.1", "test", TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<RefreshTokenConflictException>(
            () => tokens.RefreshAsync(original.RefreshToken, "127.0.0.1", "test", TestContext.Current.CancellationToken));

        Assert.NotNull(await tokens.ResolveAsync($"Bearer {secondRotation.AccessToken}", "127.0.0.1", "test", TestContext.Current.CancellationToken));
    }

    [Fact]
    [RequiresPostgres]
    public async Task Older_refresh_token_reuse_still_revokes_the_rotated_session()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        await SeedOwnerAsync(db);

        var config = new CoveConfiguration { Auth = { JwtSecret = "test-secret-that-is-long-enough-for-hmac" } };
        var tokens = new TokenService(db, config, new PermissionRegistry(), NullLogger<TokenService>.Instance);
        var original = await tokens.IssueForUserAsync(1, "127.0.0.1", "test", TestContext.Current.CancellationToken);
        var rotated = await tokens.RefreshAsync(original.RefreshToken, "127.0.0.1", "test", TestContext.Current.CancellationToken);
        var originalEntity = await db.RefreshTokens.SingleAsync(token => token.ParentId == null, cancellationToken: TestContext.Current.CancellationToken);
        originalEntity.RevokedAt = DateTime.UtcNow.Subtract(TimeSpan.FromMinutes(1));
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);

        await Assert.ThrowsAsync<UnauthorizedException>(
            () => tokens.RefreshAsync(original.RefreshToken, "127.0.0.1", "test", TestContext.Current.CancellationToken));

        Assert.Null(await tokens.ResolveAsync($"Bearer {rotated.AccessToken}", "127.0.0.1", "test", TestContext.Current.CancellationToken));
    }

    [Fact]
    [RequiresPostgres]
    public async Task ResolveAsync_rejects_jwt_after_auth_database_is_recreated()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext();
        await SeedOwnerAsync(db);

        var config = new CoveConfiguration { Auth = { JwtSecret = "test-secret-that-is-long-enough-for-hmac", AccessTokenMinutes = 15, RefreshTokenDays = 30 } };
        var tokens = new TokenService(db, config, new PermissionRegistry(), NullLogger<TokenService>.Instance);

        var pair = await tokens.IssueForUserAsync(1, "127.0.0.1", "test", TestContext.Current.CancellationToken);

        db.RefreshTokens.RemoveRange(db.RefreshTokens);
        db.UserRoleAssignments.RemoveRange(db.UserRoleAssignments);
        db.Users.RemoveRange(db.Users);
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        await SeedOwnerAsync(db);

        Assert.Null(await tokens.ResolveAsync($"Bearer {pair.AccessToken}", "127.0.0.1", "test", TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task ResolveAsync_returns_null_for_malformed_bearer_token()
    {
        // A malformed token is rejected before any query, so it needs no server.
        await using var db = new CoveContext(new DbContextOptionsBuilder<CoveContext>()
            .UseNpgsql("Host=localhost;Database=unused", npgsql => npgsql.UseVector())
            .Options);
        var config = new CoveConfiguration { Auth = { JwtSecret = "test-secret-that-is-long-enough-for-hmac", RefreshTokenDays = 30 } };
        var tokens = new TokenService(db, config, new PermissionRegistry(), NullLogger<TokenService>.Instance);

        var principal = await tokens.ResolveAsync("Bearer not-a-jwt", "127.0.0.1", "test", TestContext.Current.CancellationToken);

        Assert.Null(principal);
    }

    [Fact]
    [RequiresPostgres]
    public async Task ResolveAsync_waits_for_api_token_last_used_update()
    {
        var interceptor = new BlockingApiTokenUpdateInterceptor();
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext(options => options.AddInterceptors(interceptor));
        await SeedOwnerAsync(db);

        var config = new CoveConfiguration { Auth = { JwtSecret = "test-secret-that-is-long-enough-for-hmac" } };
        var tokens = new TokenService(db, config, new PermissionRegistry(), NullLogger<TokenService>.Instance);
        var issued = await tokens.CreateApiTokenAsync(1, "test token", null, null, null, TestContext.Current.CancellationToken);
        interceptor.BlockUpdates = true;

        var resolveTask = tokens.ResolveAsync($"Bearer {issued.PlaintextToken}", "127.0.0.1", "test", TestContext.Current.CancellationToken);
        await interceptor.UpdateStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        bool resolvedBeforeUpdateCompleted;
        try
        {
            resolvedBeforeUpdateCompleted = await Task.WhenAny(
                resolveTask,
                Task.Delay(TimeSpan.FromSeconds(1), TestContext.Current.CancellationToken)) == resolveTask;
        }
        finally
        {
            interceptor.AllowUpdate.TrySetResult();
        }

        var principal = await resolveTask;
        var lastUsedAt = await db.ApiTokens.AsNoTracking()
            .Where(token => token.Id == issued.Id)
            .Select(token => token.LastUsedAt)
            .SingleAsync(cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(resolvedBeforeUpdateCompleted);
        Assert.NotNull(principal);
        Assert.NotNull(lastUsedAt);
    }

    private sealed class BlockingApiTokenUpdateInterceptor : DbCommandInterceptor
    {
        public bool BlockUpdates { get; set; }
        public TaskCompletionSource UpdateStarted { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource AllowUpdate { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public override async ValueTask<InterceptionResult<int>> NonQueryExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (BlockUpdates
                && command.CommandText.Contains("UPDATE", StringComparison.OrdinalIgnoreCase)
                && command.CommandText.Contains("LastUsedAt", StringComparison.OrdinalIgnoreCase))
            {
                UpdateStarted.TrySetResult();
                await AllowUpdate.Task.WaitAsync(cancellationToken);
            }

            return result;
        }
    }

    private static async Task SeedOwnerAsync(CoveContext db)
    {
        var now = DateTime.UtcNow;
        if (!await db.Roles.AnyAsync(r => r.Id == 1))
        {
            db.Permissions.Add(new Permission
            {
                Key = Permissions.All,
                Category = "test",
                Description = "Test permission",
            });
            db.Roles.Add(new Role
            {
                Id = 1,
                Name = BuiltinRoles.Owner,
                Description = "Owner",
                IsBuiltin = true,
                IsSystem = true,
                Source = "core",
                CreatedAt = now,
                UpdatedAt = now,
            });
            db.RolePermissions.Add(new RolePermission { RoleId = 1, PermissionKey = Permissions.All });
        }

        db.Users.Add(new User
        {
            Id = 1,
            Username = "owner",
            PasswordHash = "hash",
            PasswordAlgo = "test",
            IsActive = true,
            CreatedAt = now,
            UpdatedAt = now,
        });
        db.UserRoleAssignments.Add(new UserRoleAssignment { UserId = 1, RoleId = 1, GrantedAt = now });
        await db.SaveChangesAsync();
    }

    [Fact]
    [RequiresPostgres]
    public async Task A_role_that_already_bypasses_every_check_keeps_doing_so_but_no_other_role_can_start()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = database.CreateContext();
        db.Permissions.Add(new Permission { Key = Permissions.All, Category = "System", Description = "All", Source = "core", RegisteredAt = DateTime.UtcNow });
        var older = new Role { Name = "Older", Source = "core", Permissions = [new RolePermission { PermissionKey = Permissions.All }] };
        var other = new Role { Name = "Other", Source = "core" };
        db.Roles.AddRange(older, other);
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        var roles = new RoleService(db, new PermissionRegistry(), new NoopAudit());

        var updated = await roles.UpdateAsync(older.Id, new UpdateRoleRequest("Described", [Permissions.All]), null, ct);

        Assert.Equal([Permissions.All], updated.Permissions);
        await Assert.ThrowsAsync<SuperuserRoleException>(
            () => roles.UpdateAsync(other.Id, new UpdateRoleRequest(null, [Permissions.All]), null, ct));
        await Assert.ThrowsAsync<SuperuserRoleException>(
            () => roles.CreateAsync(new CreateRoleRequest("New", null, [Permissions.All]), null, ct));
    }

    private sealed class NoopAudit : IAuditService
    {
        public Task LogAsync(string action, string outcome, CovePrincipal? actor = null,
            string? targetKind = null, string? targetId = null, object? detail = null,
            CancellationToken ct = default) => Task.CompletedTask;
    }
}
