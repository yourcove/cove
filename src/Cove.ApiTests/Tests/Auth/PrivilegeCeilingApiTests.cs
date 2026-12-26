using System.Net;
using System.Text.Json;
using Cove.ApiTests.Infrastructure;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities.Auth;

namespace Cove.ApiTests.Tests.Auth;

/// <summary>Nobody can give themselves or someone else more access than they have.</summary>
public sealed class PrivilegeCeilingApiTests(
    ITestOutputHelper output,
    CoveApiTestFixture fixture) : ApiTest(output, fixture)
{
    private const string Password = "Privilege ceiling password 123!";
    private static readonly string[] RoleManager = [Permissions.UsersWrite, Permissions.UsersInvite, Permissions.RolesWrite, Permissions.RolesDelete];

    [Fact]
    public async Task GivenRoleManager_WhenRolesAreAssigned_ThenOnlyRolesWithinTheirPermissionsAreAllowed()
    {
        var owner = AsUser();
        var (manager, session) = await SignInAsync(owner, RoleManager);
        using var _ = session;
        var lesser = await CreateRoleAsync(owner, Permissions.UsersRead);
        var target = await CreateUserAsync(owner);
        var spaced = await owner.CreateRoleAsync(
            new CreateRoleRequest($"{NewName()} ", null, [Permissions.VideosDelete]), TestContext.Current.CancellationToken);
        (await SetRolesAsync(session.Client, manager, spaced.Name)).Should().Be(HttpStatusCode.Forbidden);
        (await PostAsync(session.Client, "/api/users", new CreateUserRequest(NewName(), Password, Roles: [spaced.Name])))
            .Should().Be(HttpStatusCode.Forbidden);

        foreach (var role in new[] { BuiltinRoles.Owner, BuiltinRoles.Member })
        {
            (await SetRolesAsync(session.Client, manager, role)).Should().Be(HttpStatusCode.Forbidden);
            (await SetRolesAsync(session.Client, target, role)).Should().Be(HttpStatusCode.Forbidden);
            (await PostAsync(session.Client, "/api/users", new CreateUserRequest(NewName(), Password, Roles: [role])))
                .Should().Be(HttpStatusCode.Forbidden);
            (await PostAsync(session.Client, "/api/users/invite", new CreateInviteRequest(Roles: [role])))
                .Should().Be(HttpStatusCode.Forbidden);
            // Invites ignore spaces around role names.
            (await PostAsync(session.Client, "/api/users/invite", new CreateInviteRequest(Roles: [$" {role} "])))
                .Should().Be(HttpStatusCode.Forbidden);
        }

        (await SetRolesAsync(session.Client, target, lesser.Name)).Should().Be(HttpStatusCode.OK);
        (await PostAsync(session.Client, "/api/users", new CreateUserRequest(NewName(), Password, Roles: [lesser.Name])))
            .Should().Be(HttpStatusCode.OK);
        (await PostAsync(session.Client, "/api/users/invite", new CreateInviteRequest(Roles: [lesser.Name])))
            .Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenOwnerTokenLimitedToRoles_WhenRolesAreAssigned_ThenItsScopeIsTheLimit()
    {
        var owner = AsUser();
        var target = await CreateUserAsync(owner);
        var token = await owner.CreateApiTokenAsync("Roles", RoleManager, DateTime.UtcNow.AddHours(1), TestContext.Current.CancellationToken);

        (await SetRolesAsync(AsUser(token), target, BuiltinRoles.Owner)).Should().Be(HttpStatusCode.Forbidden);
        (await SetRolesAsync(owner, target, BuiltinRoles.Owner)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenRoleManager_WhenRolesOfAnOwnerAreTakenAway_ThenTheOwnerKeepsThem()
    {
        var owner = AsUser();
        var (_, session) = await SignInAsync(owner, RoleManager);
        using var _ = session;
        var otherOwner = await CreateUserAsync(owner, BuiltinRoles.Owner);

        (await SetRolesAsync(session.Client, otherOwner)).Should().Be(HttpStatusCode.Forbidden);

        (await owner.GetUserAsync(otherOwner.Id, TestContext.Current.CancellationToken)).Roles.Should().Equal(BuiltinRoles.Owner);
        (await SetRolesAsync(owner, otherOwner, BuiltinRoles.Member)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenRoleManager_WhenRolesAreEdited_ThenPermissionsTheyLackCannotBeAddedOrTakenAway()
    {
        var owner = AsUser();
        var (manager, session) = await SignInAsync(owner, RoleManager);
        using var _ = session;
        var ownRole = (await owner.SendAsync<IReadOnlyList<RoleDto>>(HttpMethod.Get, "/api/roles", null, TestContext.Current.CancellationToken))
            .Single(role => role.Name == manager.Roles.Single());
        var stronger = await CreateRoleAsync(owner, Permissions.UsersRead, Permissions.VideosDelete);
        var lesser = await CreateRoleAsync(owner, Permissions.UsersRead);

        Task<HttpStatusCode> Create(params string[] permissions) =>
            PostAsync(session.Client, "/api/roles", new CreateRoleRequest(NewName(), null, permissions));
        Task<HttpStatusCode> Update(RoleDto role, params string[] permissions) => session.Client.SendStatusAsync(
            HttpMethod.Put, $"/api/roles/{role.Id}", new UpdateRoleRequest(null, permissions), TestContext.Current.CancellationToken);
        Task<HttpStatusCode> Delete(RoleDto role) => session.Client.SendStatusAsync(
            HttpMethod.Delete, $"/api/roles/{role.Id}", cancellationToken: TestContext.Current.CancellationToken);

        (await Create(Permissions.VideosDelete)).Should().Be(HttpStatusCode.Forbidden);
        (await Create("videos.*")).Should().Be(HttpStatusCode.Forbidden);
        (await Create("*.delete")).Should().Be(HttpStatusCode.Forbidden);
        (await Update(ownRole, [.. RoleManager, Permissions.VideosDelete])).Should().Be(HttpStatusCode.Forbidden);
        (await Update(stronger, Permissions.UsersRead)).Should().Be(HttpStatusCode.Forbidden);
        (await Delete(stronger)).Should().Be(HttpStatusCode.Forbidden);

        (await Create(Permissions.UsersRead)).Should().Be(HttpStatusCode.OK);
        (await Update(lesser, Permissions.UsersRead, Permissions.UsersWrite)).Should().Be(HttpStatusCode.OK);
        (await Delete(lesser)).Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task GivenOwner_WhenAnotherRoleWouldBypassEveryCheck_ThenItIsRefused()
    {
        var owner = AsUser();
        var role = await CreateRoleAsync(owner, Permissions.UsersRead);

        (await PostAsync(owner, "/api/roles", new CreateRoleRequest(NewName(), null, [Permissions.All])))
            .Should().Be(HttpStatusCode.BadRequest);
        (await owner.SendStatusAsync(
            HttpMethod.Put,
            $"/api/roles/{role.Id}",
            new UpdateRoleRequest(null, [Permissions.All]),
            TestContext.Current.CancellationToken)).Should().Be(HttpStatusCode.BadRequest);
    }

    [Fact]
    public async Task GivenOwner_WhenABuiltinRoleWouldBeEmpty_ThenItIsRefusedBecauseTheNextStartWouldFillIt()
    {
        var owner = AsUser();
        var roles = await owner.SendAsync<List<RoleDto>>(HttpMethod.Get, "/api/roles", null, TestContext.Current.CancellationToken);
        foreach (var role in roles.Where(role => role.IsBuiltin))
            (await owner.SendStatusAsync(
                HttpMethod.Put, $"/api/roles/{role.Id}", new UpdateRoleRequest(null, []), TestContext.Current.CancellationToken))
                .Should().NotBe(HttpStatusCode.OK, role.Name);
    }

    [Fact]
    public async Task GivenRoleManager_WhenTheOwnerRoleIsDescribed_ThenItIsRefused()
    {
        var owner = AsUser();
        var (_, session) = await SignInAsync(owner, RoleManager);
        using var _ = session;
        var roles = await owner.SendAsync<List<RoleDto>>(HttpMethod.Get, "/api/roles", null, TestContext.Current.CancellationToken);

        (await session.Client.SendStatusAsync(
            HttpMethod.Put, $"/api/roles/{roles.Single(role => role.Name == BuiltinRoles.Owner).Id}",
            new UpdateRoleRequest("Changed", null), TestContext.Current.CancellationToken))
            .Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    public async Task GivenLimitedApiToken_WhenItCreatesATokenWithoutScope_ThenTheNewTokenHasTheSameLimit()
    {
        var owner = AsUser();
        string[] scope = [Permissions.ApiTokensWrite, Permissions.VideosRead];
        var limited = await owner.CreateApiTokenAsync("Limited", scope, DateTime.UtcNow.AddHours(1), TestContext.Current.CancellationToken);
        var unlimited = await owner.SendAsync<ApiTokenIssued>(
            HttpMethod.Post, "/api/apitokens", new { name = "Unlimited" }, TestContext.Current.CancellationToken);

        var fromLimited = await AsUser(limited).SendAsync<ApiTokenIssued>(
            HttpMethod.Post, "/api/apitokens", new { name = "From limited" }, TestContext.Current.CancellationToken);
        var fromUnlimited = await AsUser(unlimited).SendAsync<ApiTokenIssued>(
            HttpMethod.Post, "/api/apitokens", new { name = "From unlimited" }, TestContext.Current.CancellationToken);

        fromLimited.Scope.Should().BeEquivalentTo(scope);
        (await GetUsersAsync(AsUser(fromLimited))).Should().Be(HttpStatusCode.Forbidden);
        (await GetUsersAsync(AsUser(fromUnlimited))).Should().Be(HttpStatusCode.OK);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenSignedInUser_WhenTheirPasswordIsReset_ThenTheirSessionsEnd(bool byLink)
    {
        var owner = AsUser();
        const string replacement = "Replaced password 456!";
        var (user, session) = await SignInAsync(owner, Permissions.UsersRead);
        using var _ = session;
        (await GetUsersAsync(session.Client)).Should().Be(HttpStatusCode.OK);

        if (byLink)
        {
            var link = await owner.CreateUserInviteAsync(user.Id, TestContext.Current.CancellationToken);
            (await owner.TryRedeemInviteStatusAsync(link.Token, replacement, null, TestContext.Current.CancellationToken))
                .Should().Be(HttpStatusCode.OK);
        }
        else
        {
            await owner.ChangeUserPasswordAsync(user.Id, replacement, TestContext.Current.CancellationToken);
        }

        (await GetUsersAsync(session.Client)).Should().Be(HttpStatusCode.Unauthorized);
        using var renewed = await owner.CreateAuthSessionAsync(user.Username, replacement, TestContext.Current.CancellationToken);
        (await GetUsersAsync(renewed.Client)).Should().Be(HttpStatusCode.OK);
    }

    [Fact]
    public async Task GivenUserWhoMayDeleteUsers_WhenAnOwnerIsDeleted_ThenItIsRefused()
    {
        var owner = AsUser();
        var (_, session) = await SignInAsync(owner, Permissions.UsersDelete);
        using var _ = session;
        var otherOwner = await CreateUserAsync(owner, BuiltinRoles.Owner);
        var lesser = await CreateUserAsync(owner);

        (await DeleteUserAsync(session.Client, otherOwner)).Should().Be(HttpStatusCode.Forbidden);
        (await DeleteUserAsync(session.Client, lesser)).Should().Be(HttpStatusCode.NoContent);
        (await DeleteUserAsync(owner, otherOwner)).Should().Be(HttpStatusCode.NoContent);
    }

    [Fact]
    public async Task GivenUserWhoMayChangeSettings_WhenWhoIsTrustedWouldChange_ThenItIsRefused()
    {
        var owner = AsUser();
        var (_, session) = await SignInAsync(owner, Permissions.SystemSettingsWrite, Permissions.SystemRestore);
        using var _ = session;
        var original = await owner.GetSystemConfigAsync(TestContext.Current.CancellationToken);
        var security = original.Security;
        var backup = Path.Combine(Path.GetDirectoryName(AsTestFileSystem().GeneratedPath)!, $"{NewName()}.json");
        var savedPath = Path.Combine(Path.GetDirectoryName(backup)!, "cove-config.json");
        async Task<string?> ReadSavedConfigAsync()
            => File.Exists(savedPath) ? await File.ReadAllTextAsync(savedPath, TestContext.Current.CancellationToken) : null;
        var saved = await ReadSavedConfigAsync();
        try
        {
            foreach (var changed in new[]
            {
                security with { Enabled = !security.Enabled },
                security with { EnforceDefaultDeny = !security.EnforceDefaultDeny },
                security with { TrustedHosts = ["*"] },
                security with { KnownProxies = ["203.0.113.0/24"] },
            })
            {
                var config = original with { Security = changed };
                (await SaveConfigAsync(session.Client, config)).Should().Be(HttpStatusCode.Forbidden);

                await File.WriteAllTextAsync(
                    backup, JsonSerializer.Serialize(config, ApiJson.Options), TestContext.Current.CancellationToken);
                (await PostAsync(session.Client, "/api/database/config/restore", new { backupPath = backup }))
                    .Should().Be(HttpStatusCode.Forbidden);
            }
            (await owner.GetSystemConfigAsync(TestContext.Current.CancellationToken)).Security.Should().BeEquivalentTo(security);
            (await ReadSavedConfigAsync()).Should().Be(saved);

            // Other settings, in the same section too, still need only the permission for settings.
            var allowed = original with
            {
                DeleteGeneratedDefault = !original.DeleteGeneratedDefault,
                Security = security with
                {
                    AllowAnonymousShareLinks = !security.AllowAnonymousShareLinks,
                    TrustedHosts = [.. security.TrustedHosts ?? [], " "],
                },
            };
            (await SaveConfigAsync(session.Client, allowed)).Should().Be(HttpStatusCode.OK);
            (await SaveConfigAsync(owner, original with { Security = security with { TrustedHosts = ["cove.example.com"] } }))
                .Should().Be(HttpStatusCode.OK);
            // The last backup trusts other proxies: an owner can restore it.
            (await PostAsync(owner, "/api/database/config/restore", new { backupPath = backup })).Should().Be(HttpStatusCode.OK);
        }
        finally
        {
            File.Delete(backup);
            await owner.SaveSystemConfigAsync(original, CancellationToken.None);
        }
    }

    private static Task<HttpStatusCode> DeleteUserAsync(CoveClient client, UserDto user)
        => client.SendStatusAsync(HttpMethod.Delete, $"/api/users/{user.Id}", cancellationToken: TestContext.Current.CancellationToken);

    private static Task<HttpStatusCode> SaveConfigAsync(CoveClient client, CoveConfigDto config)
        => client.SendStatusAsync(HttpMethod.Put, "/api/system/config", config, TestContext.Current.CancellationToken);

    private static string NewName() => $"ceiling-{Guid.NewGuid():N}";

    private static Task<HttpStatusCode> GetUsersAsync(CoveClient client)
        => client.SendStatusAsync(HttpMethod.Get, "/api/users", cancellationToken: TestContext.Current.CancellationToken);

    private static Task<HttpStatusCode> PostAsync(CoveClient client, string uri, object request)
        => client.SendStatusAsync(HttpMethod.Post, uri, request, TestContext.Current.CancellationToken);

    private static Task<HttpStatusCode> SetRolesAsync(CoveClient client, UserDto user, params string[] roles)
        => PostAsync(client, $"/api/users/{user.Id}/roles", new { roles });

    private static Task<RoleDto> CreateRoleAsync(CoveClient owner, params string[] permissions)
        => owner.CreateRoleAsync(new CreateRoleRequest(NewName(), "Privilege ceiling test.", permissions), TestContext.Current.CancellationToken);

    private static Task<UserDto> CreateUserAsync(CoveClient owner, params string[] roles)
        => owner.CreateUserAsync(new CreateUserRequest(NewName(), Password, Roles: roles), TestContext.Current.CancellationToken);

    private static async Task<(UserDto User, CoveAuthSession Session)> SignInAsync(CoveClient owner, params string[] permissions)
    {
        var role = await CreateRoleAsync(owner, permissions);
        var user = await CreateUserAsync(owner, role.Name);
        return (user, await owner.CreateAuthSessionAsync(user.Username, Password, TestContext.Current.CancellationToken));
    }
}
