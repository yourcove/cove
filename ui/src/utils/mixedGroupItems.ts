import type { Group, GroupItem, GroupItemKind } from "../api/types";
export type MixedGroupItem =
  | { source: "item"; id: string; item: GroupItem; orderIndex: number; kind: GroupItemKind }
  | { source: "subgroup"; id: string; group: Group; orderIndex: number; kind: "group" };

export function toMixedGroupItem(item: GroupItem): MixedGroupItem {
  return { source: "item", id: `item-${item.id}`, item, orderIndex: item.orderIndex, kind: item.kind };
}

function toMixedSubGroupItem(group: Group, orderIndex: number): MixedGroupItem {
  return { source: "subgroup", id: `subgroup-${group.id}`, group, orderIndex, kind: "group" };
}

/**
 * A static group's items and sub-groups in the one order they share. A sub-group listed without a
 * place of its own goes after the items.
 */
export function buildMixedGroupItems(groupItems: GroupItem[], subGroups: Group[], isDynamic: boolean) {
  const items: MixedGroupItem[] = groupItems.map(toMixedGroupItem);
  if (!isDynamic) {
    items.push(
      ...subGroups.map((subGroup, index) =>
        toMixedSubGroupItem(subGroup, subGroup.orderIndexInParent ?? groupItems.length + index),
      ),
    );
  }
  return items.sort(
    (left, right) =>
      left.orderIndex - right.orderIndex ||
      Number(left.source === "subgroup") - Number(right.source === "subgroup") ||
      (left.source === "item" && right.source === "item" ? left.item.id - right.item.id : 0),
  );
}

export function toFeedItem(groupId: number, entry: MixedGroupItem): GroupItem {
  if (entry.source === "item") return entry.item;
  const { group, orderIndex } = entry;
  return {
    id: -group.id,
    groupId,
    orderIndex,
    kind: "group",
    childGroupId: group.id,
    childGroupName: group.name,
    createdAt: group.createdAt,
    updatedAt: group.updatedAt,
  };
}
