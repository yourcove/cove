using Cove.Core.Auth;
using Cove.Core.Entities.Auth;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;

namespace Cove.Data.Auth;

/// <summary>The account that owns this instance: who requests run as while authentication is off.</summary>
public sealed record OwnerAccountRef(int Id, string Username, bool IsSystem, bool HasPassword);

/// <summary>
/// Finds and creates the owner account. Cove has one from first start onwards. Until someone sets a
/// username and password for it the owner is <em>unclaimed</em>: a system user with the Owner role
/// and an empty password hash, which nobody can sign in as. Everything recorded while authentication
/// is off belongs to that row, and setting its password later keeps the row.
/// </summary>
public static class OwnerAccounts
{
    public const string DefaultUsername = "owner";

    // Arbitrary fixed key: serialises owner creation and claiming across requests and processes
    // that share one database.
    private const long AdvisoryLockKey = 0x436F76654F776E72;

    /// <summary>
    /// Bumped whenever the answer to "who is the owner" may have changed, so
    /// holders of a cached answer know to ask again.
    /// </summary>
    public static long Version => Interlocked.Read(ref _version);
    private static long _version;

    public static void Invalidate() => Interlocked.Increment(ref _version);

    /// <summary>
    /// The system user with the lowest id whatever its state, otherwise the active user with the
    /// Owner role and the lowest id. Lockout is deliberately not considered: failed sign-ins must not
    /// move the identity that per-user data is stored under.
    /// </summary>
    public static Task<OwnerAccountRef?> ResolveAsync(CoveContext db, CancellationToken ct = default)
        => db.Users.AsNoTracking()
            .Where(user => user.IsSystem
                || (user.IsActive && user.Roles.Any(assignment => assignment.Role!.Name == BuiltinRoles.Owner)))
            .OrderByDescending(user => user.IsSystem)
            .ThenBy(user => user.Id)
            .Select(user => new OwnerAccountRef(user.Id, user.Username, user.IsSystem, user.PasswordHash != ""))
            .FirstOrDefaultAsync(ct);

    /// <summary>
    /// Whether an owner who can be signed in as exists. A locked or disabled owner still counts, so
    /// that locking an owner out can never reopen anonymous owner setup.
    /// </summary>
    public static Task<bool> ClaimedOwnerExistsAsync(CoveContext db, CancellationToken ct = default)
        => ClaimedOwnerExistsAsync(db.Users, ct);

    private static Task<bool> ClaimedOwnerExistsAsync(IQueryable<User> users, CancellationToken ct)
        => users.AnyAsync(user => user.PasswordHash != ""
            && (user.IsSystem || user.Roles.Any(assignment => assignment.Role!.Name == BuiltinRoles.Owner)), ct);

    /// <summary>
    /// Refuses when the user is the only owner with a password. Without them, owner setup would be open
    /// to anyone again.
    /// </summary>
    public static async Task RequireAnotherClaimedOwnerAsync(CoveContext db, int userId, CancellationToken ct = default)
    {
        var others = db.Users.Where(user => user.Id != userId);
        if (await ClaimedOwnerExistsAsync(db.Users.Where(user => user.Id == userId), ct)
            && !await ClaimedOwnerExistsAsync(others, ct))
            throw new LastOwnerException();
    }

    /// <summary>Returns the owner, creating the unclaimed owner when the instance has none.</summary>
    public static async Task<OwnerAccountRef> EnsureAsync(
        CoveContext db,
        IAuditService? audit,
        ILogger? log,
        CancellationToken ct = default)
    {
        var existing = await ResolveAsync(db, ct);
        if (existing is not null)
            return existing;

        User? created = null;
        var owner = await db.Database.CreateExecutionStrategy().ExecuteAsync(async operationCt =>
        {
            created = null;
            await using var transaction = await db.Database.BeginTransactionAsync(operationCt);
            await LockAsync(db, operationCt);

            var current = await ResolveAsync(db, operationCt);
            if (current is not null)
                return current;

            var ownerRole = await EnsureOwnerRoleAsync(db, operationCt);
            var now = DateTime.UtcNow;
            var user = new User
            {
                Username = await FreeUsernameAsync(db, operationCt),
                DisplayName = "Owner",
                PasswordHash = string.Empty,
                PasswordAlgo = PasswordHasher.Algorithm,
                IsActive = true,
                IsLocked = false,
                IsSystem = true,
                CreatedAt = now,
                UpdatedAt = now,
            };
            var assignment = new UserRoleAssignment { User = user, RoleId = ownerRole.Id, GrantedAt = now };
            db.Users.Add(user);
            db.UserRoleAssignments.Add(assignment);
            try
            {
                await db.SaveChangesAsync(operationCt);
                await transaction.CommitAsync(operationCt);
            }
            catch
            {
                db.Entry(assignment).State = EntityState.Detached;
                db.Entry(user).State = EntityState.Detached;
                throw;
            }

            created = user;
            return new OwnerAccountRef(user.Id, user.Username, IsSystem: true, HasPassword: false);
        }, ct);

        if (created is not null)
        {
            // No Invalidate() here: an owner is only created when there was none, and whatever removed
            // the previous one has already invalidated the cached owner. Invalidating would also make
            // the caller that just looked this owner up throw its own result away.
            log?.LogInformation(
                "Created the owner account {Username} (id {UserId}). It has no password and cannot be signed in as until one is set.",
                owner.Username, owner.Id);
            if (audit is not null)
            {
                await audit.LogAsync(AuditActions.UserCreate, AuditOutcomes.Success, null,
                    "user", owner.Id.ToString(),
                    new { owner.Username, role = BuiltinRoles.Owner, bootstrap = true, unclaimed = true }, ct);
            }
        }

        return owner;
    }

    /// <summary>Takes the lock that serialises owner creation and claiming. Call inside a transaction.</summary>
    public static Task LockAsync(CoveContext db, CancellationToken ct)
        => db.Database.ExecuteSqlInterpolatedAsync($"SELECT pg_advisory_xact_lock({AdvisoryLockKey})", ct);

    private static async Task<string> FreeUsernameAsync(CoveContext db, CancellationToken ct)
    {
        var taken = await db.Users.AsNoTracking()
            .Where(user => user.Username.ToLower().StartsWith(DefaultUsername))
            .Select(user => user.Username.ToLower())
            .ToListAsync(ct);
        var names = taken.ToHashSet(StringComparer.Ordinal);
        if (!names.Contains(DefaultUsername))
            return DefaultUsername;
        for (var suffix = 2; ; suffix++)
        {
            var candidate = $"{DefaultUsername}{suffix}";
            if (!names.Contains(candidate))
                return candidate;
        }
    }

    public static async Task<Role> EnsureOwnerRoleAsync(CoveContext db, CancellationToken ct)
    {
        var wildcardPermission = await db.Permissions.FirstOrDefaultAsync(p => p.Key == Permissions.All, ct);
        if (wildcardPermission is null)
        {
            db.Permissions.Add(new Permission
            {
                Key = Permissions.All,
                Category = "System",
                Description = "All permissions.",
                Source = "core",
                Dangerous = true,
                Implies = "[]",
                IsOrphaned = false,
                RegisteredAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync(ct);
        }

        var role = await db.Roles.Include(r => r.Permissions).FirstOrDefaultAsync(r => r.Name == BuiltinRoles.Owner, ct);
        if (role is not null)
        {
            if (!role.Permissions.Any(p => p.PermissionKey == Permissions.All))
            {
                db.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionKey = Permissions.All });
                await db.SaveChangesAsync(ct);
            }
            return role;
        }

        role = new Role
        {
            Name = BuiltinRoles.Owner,
            Description = "Superuser; bypasses all checks.",
            IsBuiltin = true,
            IsSystem = true,
            Source = "core",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        db.Roles.Add(role);
        await db.SaveChangesAsync(ct);
        db.RolePermissions.Add(new RolePermission { RoleId = role.Id, PermissionKey = Permissions.All });
        await db.SaveChangesAsync(ct);
        return role;
    }
}

/// <summary>Owner setup was attempted although an owner with a password already exists.</summary>
public sealed class OwnerAlreadyClaimedException() : InvalidOperationException("Owner account already exists.");

/// <summary>The username chosen for the owner belongs to another user.</summary>
public sealed class UsernameInUseException() : InvalidOperationException("Username already in use.");

/// <summary>The only owner with a password was about to be deleted or to lose the Owner role.</summary>
public sealed class LastOwnerException() : InvalidOperationException(
    "This is the only owner with a password. Set a password for another owner first. Otherwise, anyone could set up a new owner.");

/// <summary>A role other than Owner was given the permission that bypasses every check.</summary>
public sealed class SuperuserRoleException() : InvalidOperationException("Only the Owner role can have the permission '*'.");

/// <summary>
/// A built-in role was about to lose all of its permissions. The next start fills an empty one with its
/// defaults, so whoever empties and holds it would gain permissions they do not have.
/// </summary>
public sealed class EmptyBuiltinRoleException() : InvalidOperationException(
    "A built-in role must keep at least one permission. Cove would give an empty one its default permissions at the next start.");

/// <summary>A request named roles that do not exist.</summary>
public sealed class UnknownRoleException(IEnumerable<string> roleNames)
    : InvalidOperationException($"Unknown role(s): {string.Join(", ", roleNames)}");
