using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Cove.ApiTests.Infrastructure;
using Cove.Core.Auth;
using Cove.Core.Entities.Auth;

namespace Cove.ApiTests.Tests.Users;

public sealed class UsersAdministrationApiTests(
    ITestOutputHelper output,
    CoveApiTestFixture fixture) : ApiTest(output, fixture)
{
    [Fact]
    [CoversEndpoint("POST", "/api/users")]
    [CoversEndpoint("GET", "/api/users/{id:int}")]
    [CoversEndpoint("PUT", "/api/users/{id:int}")]
    [CoversEndpoint("GET", "/api/users/{id:int}/external-links")]
    public async Task GivenOwner_WhenUserIsCreatedUpdatedAndRead_ThenPersistedAdministrationFieldsAndExternalLinksAreReturned()
    {
        var owner = AsUser();
        var username = $"user-{Guid.NewGuid():N}";
        var created = await owner.CreateUserAsync(new CreateUserRequest(
            username,
            "Original password 123!",
            DisplayName: "Initial display name",
            Email: "initial@example.test",
            MustChangePassword: true), TestContext.Current.CancellationToken);

        created.Username.Should().Be(username);
        created.DisplayName.Should().Be("Initial display name");
        created.Email.Should().Be("initial@example.test");
        created.IsActive.Should().BeTrue();
        created.HasPassword.Should().BeTrue();
        created.MustChangePassword.Should().BeTrue();
        created.Roles.Should().BeEmpty();
        (await owner.GetUserExternalLinksAsync(created.Id, TestContext.Current.CancellationToken)).Should().BeEmpty();

        var updated = await owner.UpdateUserAsync(created.Id, new UpdateUserRequest(
            DisplayName: "Updated display name",
            Email: "updated@example.test",
            IsActive: false,
            MustChangePassword: false), TestContext.Current.CancellationToken);
        var fresh = await owner.GetUserAsync(created.Id, TestContext.Current.CancellationToken);

        foreach (var user in new[] { updated, fresh })
        {
            user.Id.Should().Be(created.Id);
            user.Username.Should().Be(username);
            user.DisplayName.Should().Be("Updated display name");
            user.Email.Should().Be("updated@example.test");
            user.IsActive.Should().BeFalse();
            user.MustChangePassword.Should().BeFalse();
            user.HasPassword.Should().BeTrue();
        }
    }

    [Fact]
    [CoversEndpoint("POST", "/api/users/{id:int}/roles")]
    [CoversEndpoint("POST", "/api/users/{id:int}/password")]
    public async Task GivenOwner_WhenUserRolesAndPasswordAreAdministered_ThenBuiltinRolePersistsAndOnlyNewPasswordCanAuthenticate()
    {
        var owner = AsUser();
        var username = $"password-user-{Guid.NewGuid():N}";
        const string originalPassword = "Original password 123!";
        const string replacementPassword = "Replacement password 456!";
        var user = await owner.CreateUserAsync(new CreateUserRequest(username, originalPassword), TestContext.Current.CancellationToken);

        var withMemberRole = await owner.SetUserRolesAsync(user.Id, [BuiltinRoles.Member], TestContext.Current.CancellationToken);
        await owner.ChangeUserPasswordAsync(user.Id, replacementPassword, TestContext.Current.CancellationToken);

        withMemberRole.Roles.Should().Equal(BuiltinRoles.Member);
        (await owner.GetUserAsync(user.Id, TestContext.Current.CancellationToken)).Roles.Should().Equal(BuiltinRoles.Member);
        (await owner.TryLoginAsync(username, originalPassword, TestContext.Current.CancellationToken)).Should().BeFalse();
        (await owner.TryLoginAsync(username, replacementPassword, TestContext.Current.CancellationToken)).Should().BeTrue();
    }

    [Fact]
    [CoversEndpoint("POST", "/api/users/invite")]
    [CoversEndpoint("POST", "/api/users/{id:int}/invite")]
    public async Task GivenOwner_WhenPendingAndExistingUserInvitesAreCreated_ThenTokensHaveExactRedeemUrlsAndFutureExpiry()
    {
        var owner = AsUser();
        var pendingUsername = $"invited-{Guid.NewGuid():N}";
        var existing = await owner.CreateUserAsync(new CreateUserRequest(
            $"existing-{Guid.NewGuid():N}",
            "Existing password 123!"), TestContext.Current.CancellationToken);
        var before = DateTime.UtcNow;

        var pending = await owner.CreatePendingUserInviteAsync(new CreateInviteRequest(
            Username: pendingUsername,
            DisplayName: "Pending invitee",
            Email: "pending@example.test",
            Roles: [BuiltinRoles.Member]), TestContext.Current.CancellationToken);
        var existingInvite = await owner.CreateUserInviteAsync(existing.Id, TestContext.Current.CancellationToken);

        AssertInvite(pending, before, ApiUri);
        AssertInvite(existingInvite, before, ApiUri);
        pending.Token.Should().NotBe(existingInvite.Token);
    }

    [Fact]
    [CoversEndpoint("POST", "/api/users/{id:int}/unlock")]
    [CoversEndpoint("DELETE", "/api/users/{id:int}")]
    public async Task GivenLockedAndDisposableUsers_WhenOwnerUnlocksAndDeletesThem_ThenLoginRecoversAndMemberCannotDelete()
    {
        var owner = AsUser();
        const string lockPassword = "Lockable password 123!";
        var lockable = await owner.CreateUserAsync(new CreateUserRequest($"locked-{Guid.NewGuid():N}", lockPassword), TestContext.Current.CancellationToken);
        for (var attempt = 0; attempt < 8; attempt++)
            (await owner.TryLoginAsync(lockable.Username, "wrong password", TestContext.Current.CancellationToken)).Should().BeFalse();

        (await owner.GetUserAsync(lockable.Id, TestContext.Current.CancellationToken)).IsLocked.Should().BeTrue();
        await owner.UnlockUserAsync(lockable.Id, TestContext.Current.CancellationToken);
        (await owner.GetUserAsync(lockable.Id, TestContext.Current.CancellationToken)).IsLocked.Should().BeFalse();
        (await owner.TryLoginAsync(lockable.Username, lockPassword, TestContext.Current.CancellationToken)).Should().BeTrue();

        var disposable = await owner.CreateUserAsync(new CreateUserRequest(
            $"disposable-{Guid.NewGuid():N}",
            "Disposable password 123!"), TestContext.Current.CancellationToken);
        var memberDeletion = () => AsUser(ApiTestUsers.Eva).DeleteUserAsync(disposable.Id);
        await memberDeletion.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*returned 403 (Forbidden)*");
        (await owner.GetUserAsync(disposable.Id, TestContext.Current.CancellationToken)).Id.Should().Be(disposable.Id);

        await owner.DeleteUserAsync(disposable.Id, TestContext.Current.CancellationToken);
        var deletedRead = () => owner.GetUserAsync(disposable.Id);
        await deletedRead.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*returned 404 (NotFound)*");
    }

    [Fact]
    public async Task GivenUnknownRole_WhenUserIsCreated_ThenRequestIsRefusedAndTheUsernameStaysFree()
    {
        var owner = AsUser();
        var username = $"unknown-role-{Guid.NewGuid():N}";
        const string password = "Unknown role password 123!";
        var unknownRole = $"missing-{Guid.NewGuid():N}";

        // One valid name beside the unknown one: nothing may be saved for either.
        await AssertUnknownRoleAsync(
            owner, "/api/users", new CreateUserRequest(username, password, Roles: [BuiltinRoles.Member, unknownRole]), unknownRole);

        (await owner.TryLoginAsync(username, password, TestContext.Current.CancellationToken)).Should().BeFalse();
        var created = await owner.CreateUserAsync(
            new CreateUserRequest(username, password, Roles: [BuiltinRoles.Member]), TestContext.Current.CancellationToken);
        created.Roles.Should().Equal(BuiltinRoles.Member);
        (await owner.TryLoginAsync(username, password, TestContext.Current.CancellationToken)).Should().BeTrue();
    }

    [Fact]
    public async Task GivenUnknownRole_WhenRolesAreSetOrInvited_ThenRequestIsRefusedAndExistingRolesAreKept()
    {
        var owner = AsUser();
        var unknownRole = $"missing-{Guid.NewGuid():N}";
        var user = await owner.CreateUserAsync(new CreateUserRequest(
            $"keeps-role-{Guid.NewGuid():N}",
            "Keeps role password 123!",
            Roles: [BuiltinRoles.Member]), TestContext.Current.CancellationToken);

        await AssertUnknownRoleAsync(owner, $"/api/users/{user.Id}/roles", new { roles = new[] { unknownRole } }, unknownRole);
        await AssertUnknownRoleAsync(owner, "/api/users/invite", new CreateInviteRequest(Roles: [unknownRole]), unknownRole);

        (await owner.GetUserAsync(user.Id, TestContext.Current.CancellationToken)).Roles.Should().Equal(BuiltinRoles.Member);
    }

    [Theory]
    [InlineData(Permissions.UsersWrite, "/api/users")]
    [InlineData(Permissions.UsersInvite, "/api/users/invite")]
    public async Task GivenUserManagerWithoutRoleWrite_WhenAccountIsRequestedWithRole_ThenOnlyAccountsWithoutRolesAreAllowed(
        string permission,
        string endpoint)
    {
        var owner = AsUser();
        var (managerUsername, managerSession) = await CreateManagerSessionAsync(owner, permission);
        using var manager = managerSession;
        var username = $"granted-{Guid.NewGuid():N}";
        const string password = "Granted password 123!";
        object Request(params string[] roles) => endpoint == "/api/users"
            ? new CreateUserRequest(username, password, Roles: roles)
            : new CreateInviteRequest(username, Roles: roles);

        using (var client = manager.Client.CreateHttpClient())
        using (var refused = await client.PostAsJsonAsync(
            endpoint, Request(BuiltinRoles.Owner), ApiJson.Options, TestContext.Current.CancellationToken))
        {
            refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            var body = await refused.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
            body.GetProperty("missing").EnumerateArray().Select(item => item.GetString()).Should().Equal(Permissions.RolesWrite);
        }

        (await manager.Client.SendStatusAsync(HttpMethod.Post, endpoint, Request(), TestContext.Current.CancellationToken))
            .Should().Be(HttpStatusCode.OK);

        var denied = await WaitForAuditsByAsync(managerUsername, AuditActions.PermissionDeny);
        denied.Should().ContainSingle().Which.Detail.Should().Contain(Permissions.RolesWrite).And.Contain(endpoint);
        // Only the request without roles created anything.
        var createAction = endpoint == "/api/users" ? AuditActions.UserCreate : AuditActions.UserInviteCreate;
        (await WaitForAuditsByAsync(managerUsername, createAction)).Should().ContainSingle();
    }

    [Fact]
    public async Task GivenUserManagerWithRoleWrite_WhenAccountsAreRequestedWithRole_ThenTheyAreAllowed()
    {
        var owner = AsUser();
        var (_, managerSession) = await CreateManagerSessionAsync(
            owner, Permissions.UsersWrite, Permissions.UsersInvite, Permissions.RolesWrite);
        using var manager = managerSession;

        var created = await manager.Client.CreateUserAsync(new CreateUserRequest(
            $"granted-{Guid.NewGuid():N}",
            "Granted password 123!",
            Roles: [BuiltinRoles.Member]), TestContext.Current.CancellationToken);
        await manager.Client.CreatePendingUserInviteAsync(
            new CreateInviteRequest(Roles: [BuiltinRoles.Member]), TestContext.Current.CancellationToken);

        created.Roles.Should().Equal(BuiltinRoles.Member);
    }

    [Theory]
    [InlineData(Permissions.UsersWrite, "password")]
    [InlineData(Permissions.UsersInvite, "invite")]
    public async Task GivenUserManager_WhenPasswordIsReset_ThenOnlyUsersWithoutFurtherPermissionsAreAllowed(
        string permission,
        string action)
    {
        var owner = AsUser();
        var (managerUsername, managerSession) = await CreateManagerSessionAsync(owner, permission);
        using var manager = managerSession;
        const string password = "Protected password 123!";
        var protectedOwner = await CreateUserWithRolesAsync(owner, password, BuiltinRoles.Owner);
        var member = await CreateUserWithRolesAsync(owner, password, BuiltinRoles.Member);
        var withoutRoles = await CreateUserWithRolesAsync(owner, password);

        using (var client = manager.Client.CreateHttpClient())
        using (var refused = await client.PostAsJsonAsync(
            $"/api/users/{protectedOwner.Id}/{action}",
            new { newPassword = "Replaced password 456!" },
            ApiJson.Options,
            TestContext.Current.CancellationToken))
        {
            refused.StatusCode.Should().Be(HttpStatusCode.Forbidden);
            var body = await refused.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
            body.GetProperty("missing").EnumerateArray().Select(item => item.GetString()).Should().Equal(Permissions.All);
        }
        await owner.UpdateUserAsync(member.Id, new UpdateUserRequest(IsActive: false), TestContext.Current.CancellationToken);
        (await ResetAsync(manager.Client, member, action)).Should().Be(HttpStatusCode.Forbidden);
        (await ResetAsync(manager.Client, withoutRoles, action)).Should().Be(HttpStatusCode.OK);

        (await owner.TryLoginAsync(protectedOwner.Username, password, TestContext.Current.CancellationToken)).Should().BeTrue();
        var denied = await WaitForAuditsByAsync(managerUsername, AuditActions.PermissionDeny, 2);
        denied.Should().HaveCount(2).And.Contain(item => item.Detail!.Contains($"/api/users/{protectedOwner.Id}/{action}"));
    }

    [Theory]
    [InlineData("password")]
    [InlineData("invite")]
    public async Task GivenManagerWithAllAdminPermissions_WhenPasswordIsReset_ThenLesserRolesAreAllowedButOwnerIsNot(string action)
    {
        var owner = AsUser();
        const string password = "Admin reset password 123!";
        var (_, managerSession) = await CreateManagerSessionAsync(owner, Permissions.AdminDefaults().ToArray());
        using var session = managerSession;

        foreach (var role in new[] { BuiltinRoles.Member, BuiltinRoles.Viewer, BuiltinRoles.Guest })
            (await ResetAsync(session.Client, await CreateUserWithRolesAsync(owner, password, role), action))
                .Should().Be(HttpStatusCode.OK, "the manager holds every permission of {0}", role);

        var otherOwner = await CreateUserWithRolesAsync(owner, password, BuiltinRoles.Owner);
        (await ResetAsync(session.Client, otherOwner, action)).Should().Be(HttpStatusCode.Forbidden);
        (await ResetAsync(owner, otherOwner, action)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenPasswordLink_WhenUserThenGetsMorePermissionsThanItsCreator_ThenItCannotBeRedeemed()
    {
        var owner = AsUser();
        var (_, managerSession) = await CreateManagerSessionAsync(owner, Permissions.UsersInvite);
        using var manager = managerSession;
        const string password = "Promoted password 123!";
        const string replacement = "Replaced password 456!";
        var user = await CreateUserWithRolesAsync(owner, password);
        var managerLink = await manager.Client.CreateUserInviteAsync(user.Id, TestContext.Current.CancellationToken);
        var ownerLink = await owner.CreateUserInviteAsync(user.Id, TestContext.Current.CancellationToken);

        await owner.SetUserRolesAsync(user.Id, [BuiltinRoles.Owner], TestContext.Current.CancellationToken);

        (await owner.TryRedeemInviteStatusAsync(managerLink.Token, replacement, null, TestContext.Current.CancellationToken))
            .Should().Be(HttpStatusCode.Gone);
        (await owner.TryLoginAsync(user.Username, password, TestContext.Current.CancellationToken)).Should().BeTrue();
        (await owner.TryRedeemInviteStatusAsync(ownerLink.Token, replacement, null, TestContext.Current.CancellationToken))
            .Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenPasswordLink_WhenItsCreatorIsDisabledOrDeleted_ThenItCannotBeRedeemed(bool delete)
    {
        var owner = AsUser();
        const string password = "Link creator password 123!";
        var creator = await CreateUserWithRolesAsync(owner, password, BuiltinRoles.Owner);
        var member = await CreateUserWithRolesAsync(owner, password, BuiltinRoles.Member);
        using var session = await owner.CreateAuthSessionAsync(creator.Username, password, TestContext.Current.CancellationToken);
        var link = await session.Client.CreateUserInviteAsync(member.Id, TestContext.Current.CancellationToken);
        var info = $"/api/auth/invite-info?token={Uri.EscapeDataString(link.Token)}";
        (await owner.SendStatusAsync(HttpMethod.Get, info, cancellationToken: TestContext.Current.CancellationToken))
            .Should().Be(HttpStatusCode.OK);

        if (delete)
            await owner.DeleteUserAsync(creator.Id, TestContext.Current.CancellationToken);
        else
            await owner.UpdateUserAsync(creator.Id, new UpdateUserRequest(IsActive: false), TestContext.Current.CancellationToken);

        (await owner.SendStatusAsync(HttpMethod.Get, info, cancellationToken: TestContext.Current.CancellationToken))
            .Should().Be(HttpStatusCode.Gone);
        (await owner.TryRedeemInviteStatusAsync(link.Token, "Replaced password 456!", null, TestContext.Current.CancellationToken))
            .Should().Be(HttpStatusCode.Gone);
    }

    [Fact]
    public async Task GivenOwnerTokenLimitedToUsers_WhenOwnPasswordIsReset_ThenTheTokenCannotTakeOverItsOwner()
    {
        var owner = AsUser();
        const string password = "Token owner password 123!";
        var tokenOwner = await CreateUserWithRolesAsync(owner, password, BuiltinRoles.Owner);
        using var session = await owner.CreateAuthSessionAsync(tokenOwner.Username, password, TestContext.Current.CancellationToken);
        var token = await session.Client.CreateApiTokenAsync(
            "User administration", [Permissions.UsersWrite], DateTime.UtcNow.AddHours(1), TestContext.Current.CancellationToken);

        (await ResetAsync(AsUser(token), tokenOwner, "password")).Should().Be(HttpStatusCode.Forbidden);
        (await ResetAsync(session.Client, tokenOwner, "password")).Should().Be(HttpStatusCode.OK);
    }

    private static Task<UserDto> CreateUserWithRolesAsync(CoveClient owner, string password, params string[] roles)
        => owner.CreateUserAsync(
            new CreateUserRequest($"reset-{Guid.NewGuid():N}", password, Roles: roles), TestContext.Current.CancellationToken);

    private static Task<HttpStatusCode> ResetAsync(CoveClient client, UserDto user, string action)
        => client.SendStatusAsync(
            HttpMethod.Post,
            $"/api/users/{user.Id}/{action}",
            new { newPassword = "Replaced password 456!" },
            TestContext.Current.CancellationToken);

    private static async Task<(string Username, CoveAuthSession Session)> CreateManagerSessionAsync(
        CoveClient owner,
        params string[] permissions)
    {
        var suffix = Guid.NewGuid().ToString("N");
        const string password = "User manager password 123!";
        var role = await owner.CreateRoleAsync(
            new CreateRoleRequest($"User manager {suffix}", "Manages users.", permissions), TestContext.Current.CancellationToken);
        var user = await owner.CreateUserAsync(
            new CreateUserRequest($"user-manager-{suffix}", password, Roles: [role.Name]), TestContext.Current.CancellationToken);
        return (user.Username, await owner.CreateAuthSessionAsync(user.Username, password, TestContext.Current.CancellationToken));
    }

    private async Task<IReadOnlyList<AuditEventDto>> WaitForAuditsByAsync(string username, string action, int count = 1)
    {
        for (var attempt = 0; attempt < 40; attempt++)
        {
            var page = await AsUser().GetAuditEventsAsync(action, TestContext.Current.CancellationToken);
            var matches = page.Items.Where(item => item.ActorUsername == username).ToList();
            if (matches.Count >= count)
                return matches;
            await Task.Delay(TimeSpan.FromMilliseconds(50), TestContext.Current.CancellationToken);
        }

        throw new TimeoutException($"Fewer than {count} {action} audit events by {username} were persisted within two seconds.");
    }

    private static async Task AssertUnknownRoleAsync(CoveClient client, string endpoint, object request, string unknownRole)
    {
        using var http = client.CreateHttpClient();
        using var response = await http.PostAsJsonAsync(endpoint, request, ApiJson.Options, TestContext.Current.CancellationToken);

        response.StatusCode.Should().Be(HttpStatusCode.BadRequest);
        var body = await response.Content.ReadFromJsonAsync<JsonElement>(TestContext.Current.CancellationToken);
        body.GetProperty("code").GetString().Should().Be("UNKNOWN_ROLE");
        body.GetProperty("message").GetString().Should().Be($"Unknown role(s): {unknownRole}");
    }

    private static void AssertInvite(InviteTokenDto invite, DateTime before, Uri baseAddress)
    {
        invite.Token.Should().NotBeNullOrWhiteSpace();
        invite.ExpiresAt.Should().BeAfter(before);
        invite.Url.Should().Be($"{baseAddress.Scheme}://{baseAddress.Authority}/auth/redeem-invite?token={Uri.EscapeDataString(invite.Token)}");
    }
}
