import { dialogConfirmProps } from "../keyboard/dialog";
import { useMemo, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { groups } from "../api/client";
import { addEntriesToGroup, invalidateGroupQueries, type AddToGroupEntry } from "../utils/groupItems";
import type { GroupableHostType } from "./AddToGroupAction";
import { EditModal, Field } from "./EditModal";
import { EntityReferenceMultiSelector } from "./EntityReferenceSelector";

interface Props {
  open: boolean;
  onClose: () => void;
  group: { id: number; name: string; allowedHostTypes?: string[] };
  /** Whether other groups can be added as sub-groups: the user has to be able to read groups to pick one. */
  canAddGroups?: boolean;
}

type PickableType = GroupableHostType | "group";

const PICKABLE_TYPES: { type: PickableType; label: string }[] = [
  { type: "video", label: "Videos" },
  { type: "image", label: "Images" },
  { type: "audio", label: "Audios" },
  { type: "text", label: "Texts" },
  { type: "group", label: "Groups" },
];

const NOTHING_PICKED: Record<PickableType, number[]> = { video: [], image: [], audio: [], text: [], group: [] };

/**
 * Adds items to one group from the group's own page. Each kind the group accepts has the same search
 * field the edit forms use; what is picked is appended kind by kind, in the order it was picked. A
 * group picked here becomes a sub-group.
 */
export function GroupAddItemsDialog({ open, onClose, group, canAddGroups = false }: Props) {
  const queryClient = useQueryClient();
  const allowedTypes = useMemo(() => {
    const allowed = group.allowedHostTypes?.map((type) => type.toLowerCase()) ?? [];
    // A group with no stated restriction accepts every kind.
    return PICKABLE_TYPES.filter(
      (entry) => (allowed.length === 0 || allowed.includes(entry.type)) && (entry.type !== "group" || canAddGroups),
    );
  }, [canAddGroups, group.allowedHostTypes]);
  const offersGroups = allowedTypes.some((entry) => entry.type === "group");
  const [picked, setPicked] = useState(NOTHING_PICKED);
  const [addedCount, setAddedCount] = useState(0);

  // A group cannot hold itself or the same sub-group twice, so neither is offered.
  const { data: currentSubGroups } = useQuery({
    queryKey: ["group-subgroups", group.id],
    queryFn: () => groups.subGroups(group.id),
    enabled: open && offersGroups,
  });
  const unavailableGroupIds = useMemo(
    () => [group.id, ...(currentSubGroups ?? []).map((subGroup) => subGroup.id)],
    [currentSubGroups, group.id],
  );

  const entries: AddToGroupEntry[] = allowedTypes.flatMap((entry) =>
    entry.type === "group"
      ? []
      : picked[entry.type].map((hostId) => ({ key: `${entry.type}:${hostId}`, hostType: entry.type, hostId })),
  );
  const subGroupIds = offersGroups ? picked.group : [];
  const chosenCount = entries.length + subGroupIds.length;

  const addMutation = useMutation({
    meta: { suppressGlobalError: true },
    mutationFn: async () => {
      setAddedCount(0);
      try {
        await addEntriesToGroup(group.id, entries, setAddedCount);
        for (const [index, subGroupId] of subGroupIds.entries()) {
          await groups.addSubGroup(group.id, subGroupId);
          setAddedCount(entries.length + index + 1);
        }
      } finally {
        // A run that stopped part-way still changed the group.
        invalidateGroupQueries(queryClient, group.id);
        queryClient.invalidateQueries({ queryKey: ["group-subgroups", group.id] });
      }
    },
    onSuccess: () => {
      setPicked(NOTHING_PICKED);
      onClose();
    },
  });

  return (
    <EditModal title={`Add items to ${group.name}`} open={open} onClose={onClose}>
      <div className="space-y-4 py-4">
        {allowedTypes.length === 0 ? (
          <p className="text-sm text-secondary">
            This group only accepts kinds of items that are added from their own pages.
          </p>
        ) : (
          allowedTypes.map((entry) => (
            <Field key={entry.type} label={entry.label}>
              <EntityReferenceMultiSelector
                entityType={entry.type}
                values={picked[entry.type]}
                onChange={(ids) => setPicked((current) => ({ ...current, [entry.type]: ids }))}
                placeholder={`Search ${entry.label.toLowerCase()}...`}
                inputAriaLabel={`Search ${entry.label.toLowerCase()}`}
                excludeIds={entry.type === "group" ? unavailableGroupIds : undefined}
                allowCreate={false}
                creatable={false}
                disabled={addMutation.isPending}
              />
            </Field>
          ))
        )}

        {addMutation.error instanceof Error ? (
          <div className="rounded-lg border border-red-400/30 bg-red-500/10 px-3 py-2 text-sm text-red-200">
            {addMutation.error.message}
          </div>
        ) : null}

        <div className="flex items-center justify-between gap-3 border-t border-border pt-4">
          <span className="text-sm text-secondary">
            {chosenCount === 0 ? "Nothing chosen yet" : `${chosenCount} chosen, added at the end of the group`}
          </span>
          <div className="flex gap-2">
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
              disabled={chosenCount === 0 || addMutation.isPending}
              className="rounded-lg bg-accent px-3 py-2 text-sm font-medium text-white transition-colors hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-50"
            >
              {addMutation.isPending
                ? `Adding ${addedCount}/${chosenCount}...`
                : chosenCount > 0
                  ? `Add ${chosenCount}`
                  : "Add"}
            </button>
          </div>
        </div>
      </div>
    </EditModal>
  );
}
