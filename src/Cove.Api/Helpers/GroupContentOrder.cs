using Cove.Core.Entities;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Helpers;

/// <summary>
/// One place in a static group's contents: a direct item or a sub-group. Both kinds are numbered from
/// one shared sequence, so a sub-group can sit anywhere among the items.
/// </summary>
public sealed class GroupContentSlot
{
    public GroupContentSlot(GroupItem item) => Item = item;

    public GroupContentSlot(GroupRelation subGroup) => SubGroup = subGroup;

    public GroupItem? Item { get; }

    public GroupRelation? SubGroup { get; }

    public int OrderIndex
    {
        get => Item?.OrderIndex ?? SubGroup!.OrderIndex;
        set
        {
            if (Item is not null)
                Item.OrderIndex = value;
            else
                SubGroup!.OrderIndex = value;
        }
    }
}

public static class GroupContentOrder
{
    /// <summary>
    /// Everything directly in the group, in order, as tracked entities. Rows the caller may not see are
    /// included: they hold a place in the sequence all the same.
    /// </summary>
    public static async Task<List<GroupContentSlot>> LoadAsync(CoveContext db, int groupId, CancellationToken ct)
    {
        var items = await db.GroupItems.IgnoreQueryFilters()
            .Where(item => item.GroupId == groupId)
            .ToListAsync(ct);
        var subGroups = await db.Set<GroupRelation>().IgnoreQueryFilters()
            .Where(relation => relation.ContainingGroupId == groupId)
            .ToListAsync(ct);

        return items.Select(item => new GroupContentSlot(item))
            .Concat(subGroups.Select(subGroup => new GroupContentSlot(subGroup)))
            // Where two share a number, the item comes first.
            .OrderBy(slot => slot.OrderIndex)
            .ThenBy(slot => slot.Item is null)
            .ThenBy(slot => slot.Item?.Id ?? slot.SubGroup!.SubGroupId)
            .ToList();
    }

    /// <summary>The number that puts a new item or sub-group after everything already in the group.</summary>
    public static async Task<int> NextIndexAsync(CoveContext db, int groupId, CancellationToken ct)
    {
        var lastItem = await db.GroupItems.IgnoreQueryFilters()
            .Where(item => item.GroupId == groupId)
            .MaxAsync(item => (int?)item.OrderIndex, ct);
        var lastSubGroup = await db.Set<GroupRelation>().IgnoreQueryFilters()
            .Where(relation => relation.ContainingGroupId == groupId)
            .MaxAsync(relation => (int?)relation.OrderIndex, ct);
        return Math.Max(lastItem ?? -1, lastSubGroup ?? -1) + 1;
    }

    /// <summary>Numbers the contents 0, 1, 2… in the order given.</summary>
    public static void Renumber(IReadOnlyList<GroupContentSlot> contents)
    {
        for (var index = 0; index < contents.Count; index++)
            contents[index].OrderIndex = index;
    }

    /// <summary>
    /// Numbers the contents leaving <paramref name="desiredIndex"/> free, and returns that number
    /// clamped to the group. Whatever is put there is not part of <paramref name="others"/>.
    /// </summary>
    public static int MakeRoom(IReadOnlyList<GroupContentSlot> others, int desiredIndex)
    {
        var insertIndex = Math.Clamp(desiredIndex, 0, others.Count);
        for (var index = 0; index < others.Count; index++)
            others[index].OrderIndex = index < insertIndex ? index : index + 1;
        return insertIndex;
    }

    /// <summary>
    /// Puts the listed contents in the order given, using the places those same contents hold now.
    /// Whatever is not listed keeps its place.
    /// </summary>
    public static void Rearrange(IReadOnlyList<GroupContentSlot> contents, IReadOnlyList<GroupContentSlot> listedInNewOrder)
    {
        Renumber(contents);
        var listed = listedInNewOrder.ToHashSet();
        var places = contents.Where(listed.Contains).Select(slot => slot.OrderIndex).ToList();
        for (var index = 0; index < listedInNewOrder.Count; index++)
            listedInNewOrder[index].OrderIndex = places[index];
    }
}
