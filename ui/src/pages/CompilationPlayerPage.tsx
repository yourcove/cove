import { useQuery, useQueryClient } from "@tanstack/react-query";
import { useCallback, useMemo } from "react";
import { groups } from "../api/client";
import type { GroupPlaybackManifest, GroupPlaybackManifestItem } from "../api/types";
import { useAuth } from "../auth/AuthContext";
import { canWriteEntity } from "../auth/visibility";
import { CompilationPlayer } from "../components/CompilationPlayer";
import { DetailSkeleton } from "../components/DetailSkeleton";
import { useBackNavigation } from "../hooks/useBackNavigation";
import { useDocumentTitle } from "../hooks/useDocumentTitle";

interface Props {
  id: number;
  itemOrder?: string[];
  onNavigate: (r: any) => void;
}

export function CompilationPlayerPage({ id, itemOrder, onNavigate }: Props) {
  const { backLabel, goBack, backAlternative } = useBackNavigation({ page: "group", id }, onNavigate);
  const { data: group, isLoading: groupLoading } = useQuery({
    queryKey: ["group", id],
    queryFn: () => groups.get(id),
  });
  const { data: manifest, isLoading: manifestLoading } = useQuery({
    queryKey: ["group", id, "playback-manifest"],
    queryFn: () => groups.items.playbackManifest(id),
  });
  const items = useMemo(() => orderManifestItems(manifest?.items ?? [], itemOrder), [itemOrder, manifest?.items]);

  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();
  // A dynamic group lists whatever its query finds; there is no item of its own to take out.
  const canRemoveItems = canWriteEntity("group", hasPermission) && group != null && group.kind !== "dynamic";
  const removeItem = useCallback(
    async (item: GroupPlaybackManifestItem) => {
      await groups.items.delete(id, item.groupItemId);
      // Dropped from the list straight away so the next item plays without waiting for a reload.
      queryClient.setQueryData<GroupPlaybackManifest>(["group", id, "playback-manifest"], (current) =>
        current
          ? { ...current, items: current.items.filter((entry) => entry.groupItemId !== item.groupItemId) }
          : current,
      );
      queryClient.invalidateQueries({ queryKey: ["group", id] });
      queryClient.invalidateQueries({ queryKey: ["group-items", id] });
      queryClient.invalidateQueries({ queryKey: ["groups"] });
    },
    [id, queryClient],
  );

  useDocumentTitle(group?.name);

  if (groupLoading || manifestLoading) {
    return (
      <div className="px-1 py-2">
        <DetailSkeleton />
      </div>
    );
  }

  if (!group || !manifest || items.length === 0) {
    return (
      <div className="py-16 text-center text-secondary">Compilation playback is unavailable for this group yet.</div>
    );
  }

  return (
    <CompilationPlayer
      groupId={id}
      groupName={group.name}
      items={items}
      onRemoveItem={canRemoveItems ? removeItem : undefined}
      onNavigate={onNavigate}
      backLabel={backLabel}
      onGoBack={goBack}
      backAlternative={backAlternative}
    />
  );
}

/**
 * Plays the group in the order its page shows it, leaving out what the page has filtered away. The
 * order lists the group's own items and its sub-groups; a sub-group stands for everything inside it,
 * which plays together at the sub-group's place in the order the manifest gives it.
 */
export function orderManifestItems<
  T extends { groupItemId: number; hostType: string; hostId: number; sourceTopGroupId?: number | null },
>(items: T[], itemOrder?: string[]) {
  if (itemOrder == null) return items;

  const orderByKey = new Map(itemOrder.map((itemKey, index) => [itemKey, index]));
  return items
    .map((item, index) => ({
      item,
      index,
      order:
        item.sourceTopGroupId != null
          ? orderByKey.get(`subgroup:${item.sourceTopGroupId}`)
          : (orderByKey.get(`item:${item.groupItemId}`) ??
            orderByKey.get(`${item.hostType.toLowerCase()}:${item.hostId}`)),
    }))
    .filter(({ order }) => order != null)
    .sort((left, right) => {
      return left.order! - right.order! || left.index - right.index;
    })
    .map(({ item }) => item);
}
