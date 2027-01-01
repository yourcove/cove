using Cove.Core.Auth;
using Cove.Data.Auth;
using Microsoft.AspNetCore.Mvc;

namespace Cove.Api.Controllers;

[ApiController]
[Route("api/[controller]")]
public class UsersController : ControllerBase
{
    private const string ResetRefused = "You can only reset a user's password if you have all of that user's permissions.";

    private readonly IUserService _users;
    private readonly ICurrentPrincipalAccessor _principalAccessor;
    private readonly IAuditService _audit;

    public UsersController(IUserService users, ICurrentPrincipalAccessor principalAccessor, IAuditService audit)
    {
        _users = users;
        _principalAccessor = principalAccessor;
        _audit = audit;
    }

    [HttpGet]
    [RequiresPermission(Permissions.UsersRead)]
    public async Task<IActionResult> List(CancellationToken ct) =>
        Ok(await _users.ListAsync(ct));

    [HttpGet("{id:int}")]
    [RequiresPermission(Permissions.UsersRead)]
    public async Task<IActionResult> Get(int id, CancellationToken ct)
    {
        var u = await _users.GetAsync(id, ct);
        return u is null ? NotFound() : Ok(u);
    }

    [HttpPost]
    [RequiresPermission(Permissions.UsersWrite)]
    public async Task<IActionResult> Create(
        [FromBody] CreateUserRequest req,
        [FromServices] RoleGrantGuard roleGuard,
        CancellationToken ct)
    {
        await RequireRoleGrantAsync(req.Roles, roleGuard, ct);
        return Ok(await _users.CreateAsync(req, _principalAccessor.Current, ct));
    }

    [HttpPost("invite")]
    [RequiresPermission(Permissions.UsersInvite)]
    public async Task<IActionResult> CreateInvite(
        [FromBody] CreateInviteRequest req,
        [FromServices] RoleGrantGuard roleGuard,
        CancellationToken ct)
    {
        await RequireRoleGrantAsync(req.Roles, roleGuard, ct);
        var baseUrl = ResolveInviteBaseUrl(Request);
        return Ok(await _users.CreatePendingInviteAsync(req, baseUrl, _principalAccessor.Current, ct));
    }

    [HttpPut("{id:int}")]
    [RequiresPermission(Permissions.UsersWrite)]
    public async Task<IActionResult> Update(int id, [FromBody] UpdateUserRequest req, CancellationToken ct) =>
        Ok(await _users.UpdateAsync(id, req, _principalAccessor.Current, ct));

    [HttpDelete("{id:int}")]
    [RequiresPermission(Permissions.UsersDelete)]
    public async Task<IActionResult> Delete(int id, [FromServices] PasswordResetGuard resetGuard, CancellationToken ct)
    {
        await RequirePermissionsOfUserAsync(
            id, resetGuard, "You can only delete a user if you have all of that user's permissions.", ct);
        await _users.DeleteAsync(id, _principalAccessor.Current, ct);
        return NoContent();
    }

    public record SetRolesRequest(string[] Roles);

    [HttpPost("{id:int}/roles")]
    [RequiresPermission(Permissions.UsersWrite, Permissions.RolesWrite)]
    public async Task<IActionResult> SetRoles(
        int id,
        [FromBody] SetRolesRequest req,
        [FromServices] RoleGrantGuard roleGuard,
        [FromServices] PasswordResetGuard resetGuard,
        CancellationToken ct)
    {
        await RequireRoleGrantAsync(req.Roles, roleGuard, ct);
        // Otherwise someone could take the roles of an Owner away and then reset their password.
        await RequirePermissionsOfUserAsync(
            id, resetGuard, "You can only change the roles of a user if you have all of that user's permissions.", ct);
        await _users.SetRolesAsync(id, req.Roles, _principalAccessor.Current, ct);
        return Ok(await _users.GetAsync(id, ct));
    }

    public record AdminPasswordRequest(string NewPassword);

    [HttpPost("{id:int}/password")]
    [RequiresPermission(Permissions.UsersWrite)]
    public async Task<IActionResult> AdminChangePassword(
        int id,
        [FromBody] AdminPasswordRequest req,
        [FromServices] PasswordResetGuard resetGuard,
        [FromServices] ITokenService tokens,
        CancellationToken ct)
    {
        await RequirePermissionsOfUserAsync(id, resetGuard, ResetRefused, ct);
        await _users.ChangePasswordAsync(id, req.NewPassword, _principalAccessor.Current, ct);
        // The password has changed: the old sessions must end even if the caller has gone away.
        await tokens.RevokeAllForUserAsync(id, CancellationToken.None);
        return Ok(new { message = "Password updated." });
    }

    [HttpPost("{id:int}/invite")]
    [RequiresPermission(Permissions.UsersInvite)]
    public async Task<IActionResult> Invite(int id, [FromServices] PasswordResetGuard resetGuard, CancellationToken ct)
    {
        await RequirePermissionsOfUserAsync(id, resetGuard, ResetRefused, ct);
        var baseUrl = ResolveInviteBaseUrl(Request);
        return Ok(await _users.CreateInviteAsync(id, baseUrl, _principalAccessor.Current, ct));
    }

    /// <summary>
    /// Giving a new account roles needs the same permissions as changing the roles of an existing one.
    /// Without this check, whoever may add users could add an Owner and sign in as it.
    /// </summary>
    private async Task RequireRoleGrantAsync(IReadOnlyList<string>? roles, RoleGrantGuard roleGuard, CancellationToken ct)
    {
        if (roles is not { Count: > 0 })
            return;

        var principal = _principalAccessor.Current;
        if (principal?.Has(Permissions.RolesWrite) != true)
            await DenyIfMissingAsync("Assigning roles requires permission to edit roles.", [Permissions.RolesWrite], ct);
        await DenyIfMissingAsync(
            "You can only assign roles whose permissions you have.",
            await roleGuard.MissingForRolesAsync(roles, principal, ct), ct);
    }

    private async Task RequirePermissionsOfUserAsync(int userId, PasswordResetGuard resetGuard, string message, CancellationToken ct)
        => await DenyIfMissingAsync(message, await resetGuard.MissingPermissionsAsync(userId, _principalAccessor.Current, ct), ct);

    private Task DenyIfMissingAsync(string message, IReadOnlyList<string> missing, CancellationToken ct)
        => this.DenyIfMissingAsync(_audit, _principalAccessor.Current, message, missing, ct);

    internal static string ResolveInviteBaseUrl(HttpRequest request)
    {
        var origin = request.Headers.Origin.ToString();
        if (Uri.TryCreate(origin, UriKind.Absolute, out var originUri)
            && (originUri.Scheme == Uri.UriSchemeHttp || originUri.Scheme == Uri.UriSchemeHttps)
            && originUri.AbsolutePath == "/"
            && string.IsNullOrEmpty(originUri.Query)
            && string.IsNullOrEmpty(originUri.Fragment)
            && string.IsNullOrEmpty(originUri.UserInfo))
        {
            return originUri.GetLeftPart(UriPartial.Authority);
        }

        return $"{request.Scheme}://{request.Host}";
    }

    [HttpPost("{id:int}/unlock")]
    [RequiresPermission(Permissions.UsersWrite)]
    public async Task<IActionResult> Unlock(int id, CancellationToken ct)
    {
        await _users.UnlockAsync(id, _principalAccessor.Current, ct);
        return Ok(new { message = "Unlocked." });
    }

    [HttpGet("{id:int}/external-links")]
    [RequiresPermission(Permissions.UsersRead)]
    public async Task<IActionResult> ExternalLinks(
        int id,
        [FromServices] IExternalIdentityService identities,
        CancellationToken ct)
    {
        if (await _users.GetAsync(id, ct) is null)
            return NotFound();
        return Ok(await identities.ListForUserAsync(id, ct));
    }

    [HttpDelete("{id:int}/external-links/{linkId:int}")]
    [RequiresPermission(Permissions.UsersWrite)]
    public async Task<IActionResult> RemoveExternalLink(
        int id,
        int linkId,
        [FromServices] IExternalIdentityService identities,
        CancellationToken ct)
    {
        try
        {
            await identities.RemoveLinkAsync(id, linkId, _principalAccessor.Current, ct);
            return NoContent();
        }
        catch (KeyNotFoundException)
        {
            return NotFound();
        }
    }
}
