import { useMemo, useState } from "react";
import { FolderPlus } from "lucide-react";
import { useAuth } from "../auth/AuthContext";
import { canWriteEntity } from "../auth/visibility";
import { AddToGroupDialog, type AddToGroupEntry } from "./AddToGroupDialog";

/** The media a group can hold whole, as the host type its items are stored under. */
export type GroupableHostType = "video" | "image" | "audio" | "text";

/** Builds the dialog's entries for whole items of one type, in the order given. */
export function groupEntriesFor(
  hostType: GroupableHostType,
  ids: readonly number[],
  labelFor?: (id: number) => string | null | undefined,
): AddToGroupEntry[] {
  return ids.map((id) => ({
    key: `${hostType}:${id}`,
    hostType,
    hostId: id,
    label: labelFor?.(id) ?? undefined,
  }));
}

interface Props {
  hostType: GroupableHostType;
  /** The ids to add, in the order they should land in the group. */
  ids: readonly number[];
  /** A name for an id, when the caller has the item loaded. */
  labelFor?: (id: number) => string | null | undefined;
  /** Called once the items are in the group, e.g. to clear a selection. */
  onAdded?: (groupId: number) => void;
  className: string;
  iconClassName?: string;
}

/**
 * The "Add to group" button for a selection of whole videos, images, audios or texts, with its dialog.
 * It renders nothing for a user who cannot edit groups.
 */
export function AddToGroupAction({ hostType, ids, labelFor, onAdded, className, iconClassName = "w-3 h-3" }: Props) {
  const { hasPermission } = useAuth();
  const [open, setOpen] = useState(false);
  // The entries are captured while the dialog is open, so they survive the selection being cleared.
  const entries = useMemo(
    () => (open ? groupEntriesFor(hostType, ids, labelFor) : []),
    [open, hostType, ids, labelFor],
  );

  if (!canWriteEntity("group", hasPermission) || ids.length === 0) return null;

  return (
    <>
      <button type="button" onClick={() => setOpen(true)} className={className}>
        <FolderPlus className={iconClassName} />
        Add to group
      </button>
      {open ? <AddToGroupDialog open onClose={() => setOpen(false)} items={entries} onAdded={onAdded} /> : null}
    </>
  );
}
