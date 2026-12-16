using Cove.Core.Entities;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services;

/// <summary>
/// Keeps entity edit endpoints from storing fixed group items in a dynamic group. A dynamic group's page resolves
/// its contents from its query, so a fixed item written there is never shown and the edit would only look successful.
/// </summary>
internal static class DynamicGroupItemGuard
{
    /// <summary>
    /// Returns a validation message when the request would create a fixed item in a dynamic group for any target,
    /// otherwise null. <paramref name="heldGroupIdsByTarget"/> lists, for each entity being written, the groups it
    /// already holds a fixed item in: re-sending such a group is not a new write, so an entity carrying an older stray
    /// item can still be saved. Pass no targets for a create.
    /// </summary>
    public static async Task<string?> ValidateAsync(
        CoveContext db,
        IEnumerable<int>? requestedGroupIds,
        IEnumerable<IReadOnlyCollection<int>> heldGroupIdsByTarget,
        CancellationToken ct)
    {
        var requested = requestedGroupIds?.Where(id => id > 0).ToHashSet() ?? [];
        if (requested.Count == 0)
            return null;

        var dynamicGroups = await db.Groups.AsNoTracking()
            .Where(group => requested.Contains(group.Id) && group.Kind == GroupKind.Dynamic)
            .Select(group => new { group.Id, group.Name })
            .ToListAsync(ct);
        if (dynamicGroups.Count == 0)
            return null;

        var targets = heldGroupIdsByTarget.ToList();
        if (targets.Count == 0)
            targets.Add([]);

        var rejected = dynamicGroups
            .Where(group => targets.Any(held => !held.Contains(group.Id)))
            .Select(group => group.Name)
            .Order(StringComparer.OrdinalIgnoreCase)
            .ToList();
        if (rejected.Count == 0)
            return null;

        return rejected.Count == 1
            ? $"\"{rejected[0]}\" is a dynamic group: its items come from its query, so items cannot be added to it directly."
            : $"These are dynamic groups whose items come from their queries, so items cannot be added to them directly: {string.Join(", ", rejected.Select(name => $"\"{name}\""))}.";
    }
}
