using Cove.Core.Auth;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Auth;

/// <summary>
/// Decides who may set another user's password or create a password link for them. Either one lets the
/// caller sign in as that user, so the caller must already hold every permission the user has.
/// Content rules are not compared: a user may see items that the caller's own rules hide.
/// </summary>
public sealed class PasswordResetGuard(CoveContext db, IPermissionRegistry registry)
{
    /// <summary>
    /// The permissions of the user that <paramref name="actor"/> does not hold. Empty when the reset is
    /// allowed, and also when the user does not exist. A disabled user counts like an active one.
    /// </summary>
    public async Task<IReadOnlyList<string>> MissingPermissionsAsync(
        int userId,
        CovePrincipal? actor,
        CancellationToken ct = default)
        => (await PermissionsOfAsync(userId, ct))
            .Where(permission => actor?.Has(permission) != true)
            .Order(StringComparer.Ordinal)
            .ToList();

    /// <summary>
    /// Whether the creator of a password link still holds every permission of the user it is for. The
    /// user may have been given more since. A creator who was deleted, disabled or locked without an end
    /// time holds none. A link made with an API token counts with all permissions of the token's user,
    /// because the link does not record the token.
    /// </summary>
    public async Task<bool> CreatorMayStillResetAsync(int userId, int? creatorId, CancellationToken ct = default)
    {
        var account = await db.Users.AsNoTracking().FirstOrDefaultAsync(user => user.Id == creatorId, ct);
        var creator = account is not { IsActive: true } || UserService.IsLockedIndefinitely(account)
            ? null
            : new CovePrincipal
            {
                UserId = account.Id,
                Username = account.Username,
                Kind = PrincipalKind.User,
                Roles = new HashSet<string>(),
                Permissions = await PermissionsOfAsync(account.Id, ct),
            };
        return (await MissingPermissionsAsync(userId, creator, ct)).Count == 0;
    }

    private async Task<HashSet<string>> PermissionsOfAsync(int userId, CancellationToken ct)
        => registry.Expand(await db.UserRoleAssignments.AsNoTracking()
            .Where(assignment => assignment.UserId == userId)
            .SelectMany(assignment => assignment.Role!.Permissions.Select(permission => permission.PermissionKey))
            .Distinct()
            .ToListAsync(ct));
}
