import { dialogConfirmProps } from "../keyboard/dialog";
import { useMemo, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { Check, FolderPlus, Layers } from "lucide-react";
import { groups } from "../api/client";
import { addEntriesToGroup, invalidateGroupQueries, type AddToGroupEntry } from "../utils/groupItems";
import { EditModal } from "./EditModal";

export type { AddToGroupEntry };

interface Props {
  open: boolean;
  onClose: () => void;
  items: AddToGroupEntry[];
  onAdded?: (groupId: number) => void;
}

export function AddToGroupDialog({ open, onClose, items, onAdded }: Props) {
  const queryClient = useQueryClient();
  const [groupSearch, setGroupSearch] = useState("");
  const [selectedGroupId, setSelectedGroupId] = useState<number | null>(null);
  const [newGroupName, setNewGroupName] = useState("");
  const [addedCount, setAddedCount] = useState(0);

  const normalizedItems = useMemo(() => items.filter((item) => (item.videoId ?? item.hostId ?? 0) > 0), [items]);
  const existingGroupQuery = useQuery({
    queryKey: ["groups", "picker", groupSearch],
    queryFn: () =>
      groups.find({
        page: 1,
        perPage: 20,
        sort: groupSearch.trim() ? "relevance" : "name",
        direction: "asc",
        q: groupSearch.trim() || undefined,
      }),
    enabled: open,
  });

  const addMutation = useMutation({
    meta: { suppressGlobalError: true },
    mutationFn: async () => {
      if (normalizedItems.length === 0) {
        throw new Error("No group-ready items were selected.");
      }
      setAddedCount(0);

      let groupId = selectedGroupId;
      if (!groupId) {
        const name = newGroupName.trim();
        if (!name) {
          throw new Error("Choose a group or enter a new group name.");
        }

        const created = await groups.create({ name });
        groupId = created.id;
      }

      try {
        await addEntriesToGroup(groupId, normalizedItems, setAddedCount);
      } catch (error) {
        // A run that stopped part-way still changed the group, so its lists must not stay stale.
        invalidateGroupQueries(queryClient, groupId);
        throw error;
      }

      return groupId;
    },
    onSuccess: (groupId) => {
      invalidateGroupQueries(queryClient, groupId);
      setSelectedGroupId(null);
      setNewGroupName("");
      setGroupSearch("");
      onClose();
      onAdded?.(groupId);
    },
  });

  const namedItems = useMemo(() => normalizedItems.filter((item) => item.label || item.title), [normalizedItems]);
  const canSubmit =
    normalizedItems.length > 0 && (selectedGroupId != null || newGroupName.trim().length > 0) && !addMutation.isPending;

  return (
    <EditModal title="Add to group" open={open} onClose={onClose}>
      <div className="space-y-5 py-4">
        <div className="rounded-xl border border-border bg-card/60 p-4">
          <div className="flex items-center gap-2 text-sm font-medium text-foreground">
            <Layers className="h-4 w-4 text-accent" />
            {normalizedItems.length} item{normalizedItems.length === 1 ? "" : "s"} ready to add
          </div>
          {namedItems.length > 0 ? (
            <div className="mt-3 flex flex-wrap gap-2 text-xs text-secondary">
              {namedItems.slice(0, 6).map((item) => (
                <span
                  key={item.key}
                  className="max-w-full truncate rounded-full border border-border bg-surface px-2 py-1"
                >
                  {item.label || item.title}
                </span>
              ))}
              {normalizedItems.length > Math.min(6, namedItems.length) ? (
                <span className="rounded-full border border-border bg-surface px-2 py-1">
                  +{normalizedItems.length - Math.min(6, namedItems.length)} more
                </span>
              ) : null}
            </div>
          ) : null}
          <p className="mt-3 text-xs text-muted">They are added at the end of the group, in this order.</p>
        </div>

        <div>
          <label className="block text-xs font-semibold uppercase tracking-wide text-muted">
            Choose existing group
          </label>
          <input
            type="text"
            value={groupSearch}
            onChange={(event) => setGroupSearch(event.target.value)}
            placeholder="Search groups..."
            className="mt-2 w-full rounded-lg border border-border bg-card px-3 py-2 text-sm text-foreground focus:border-accent focus:outline-none"
          />
          <div className="mt-3 max-h-56 space-y-2 overflow-y-auto">
            {(existingGroupQuery.data?.items ?? []).map((group) => {
              const selected = selectedGroupId === group.id;
              // A dynamic group's items come from its query, so nothing can be added to it by hand.
              const dynamic = group.kind === "dynamic";
              return (
                <button
                  key={group.id}
                  type="button"
                  disabled={dynamic}
                  title={dynamic ? "Dynamic groups get their items from a filter" : undefined}
                  onClick={() => {
                    setSelectedGroupId(group.id);
                    setNewGroupName("");
                  }}
                  className={`flex w-full items-center justify-between rounded-xl border px-3 py-2 text-left text-sm transition-colors ${selected ? "border-accent bg-accent/10 text-foreground" : "border-border bg-card/60 text-secondary hover:border-accent hover:text-foreground"} disabled:cursor-not-allowed disabled:opacity-50 disabled:hover:border-border disabled:hover:text-secondary`}
                >
                  <span className="min-w-0 truncate">{group.name}</span>
                  {selected ? <Check className="h-4 w-4 shrink-0 text-accent" /> : null}
                  {dynamic ? <span className="shrink-0 text-xs text-muted">Dynamic</span> : null}
                </button>
              );
            })}
          </div>
        </div>

        <div className="rounded-xl border border-dashed border-border bg-surface/40 p-4">
          <label className="block text-xs font-semibold uppercase tracking-wide text-muted">
            Or create a new group
          </label>
          <div className="mt-2 flex gap-2">
            <input
              type="text"
              value={newGroupName}
              onChange={(event) => {
                setNewGroupName(event.target.value);
                if (event.target.value.trim().length > 0) {
                  setSelectedGroupId(null);
                }
              }}
              placeholder="Group name"
              className="flex-1 rounded-lg border border-border bg-card px-3 py-2 text-sm text-foreground focus:border-accent focus:outline-none"
            />
            <div className="inline-flex items-center rounded-lg border border-border px-3 text-sm text-secondary">
              <FolderPlus className="h-4 w-4" />
            </div>
          </div>
        </div>

        {addMutation.error instanceof Error ? (
          <div className="rounded-lg border border-red-400/30 bg-red-500/10 px-3 py-2 text-sm text-red-200">
            {addMutation.error.message}
          </div>
        ) : null}

        <div className="flex justify-end gap-2 border-t border-border pt-4">
          <button
            type="button"
            onClick={onClose}
            className="rounded-lg border border-border px-3 py-2 text-sm text-foreground transition-colors hover:border-accent"
          >
            Cancel
          </button>
          <button
            type="button"
            {...dialogConfirmProps}
            onClick={() => addMutation.mutate()}
            disabled={!canSubmit}
            className="rounded-lg bg-accent px-3 py-2 text-sm font-medium text-white transition-colors hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-50"
          >
            {addMutation.isPending
              ? normalizedItems.length > 1
                ? `Adding ${addedCount}/${normalizedItems.length}...`
                : "Adding..."
              : "Add to group"}
          </button>
        </div>
      </div>
    </EditModal>
  );
}
