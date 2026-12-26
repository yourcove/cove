using Cove.Core.Auth;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Auth;

/// <summary>
/// Decides who may hand out, change or delete a role: only someone who holds every permission in it.
/// Otherwise the permission to edit roles would be enough to become an Owner.
/// </summary>
public sealed class RoleGrantGuard(CoveContext db, IPermissionRegistry registry)
{
    /// <summary>The permissions in the named roles that <paramref name="actor"/> does not hold. Unknown names are ignored.</summary>
    public async Task<IReadOnlyList<string>> MissingForRolesAsync(
        IEnumerable<string> roleNames,
        CovePrincipal? actor,
        CancellationToken ct = default)
    {
        // Invites trim role names before they look them up; other requests use them as they are.
        var names = roleNames.Where(name => name is not null).SelectMany(name => new[] { name, name.Trim() }).ToList();
        return Missing(
            await db.RolePermissions.AsNoTracking()
                .Where(permission => names.Contains(permission.Role!.Name))
                .Select(permission => permission.PermissionKey)
                .ToListAsync(ct),
            actor);
    }

    /// <summary>
    /// The permissions that <paramref name="actor"/> lacks to change a role to <paramref name="permissions"/>.
    /// Those the role has now count too, so nobody can weaken a role that is stronger than their own.
    /// </summary>
    public async Task<IReadOnlyList<string>> MissingForRoleChangeAsync(
        int roleId,
        IEnumerable<string> permissions,
        CovePrincipal? actor,
        CancellationToken ct = default)
    {
        var current = await db.RolePermissions.AsNoTracking()
            .Where(permission => permission.RoleId == roleId)
            .Select(permission => permission.PermissionKey)
            .ToListAsync(ct);
        return Missing(current.Concat(permissions), actor);
    }

    /// <summary>The given permissions, with those they imply, that <paramref name="actor"/> does not hold.</summary>
    public IReadOnlyList<string> Missing(IEnumerable<string> permissions, CovePrincipal? actor)
        => registry.Expand(permissions)
            .Where(permission => actor?.Has(permission) != true)
            .Order(StringComparer.Ordinal)
            .ToList();
}
