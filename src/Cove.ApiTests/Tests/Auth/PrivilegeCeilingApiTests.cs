using System.Net;
using Cove.ApiTests.Infrastructure;
using Cove.Core.Auth;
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
