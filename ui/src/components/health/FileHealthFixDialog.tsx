import { dialogConfirmProps } from "../../keyboard/dialog";
import { useState } from "react";
import { AlertTriangle, Loader2 } from "lucide-react";
import type { FileHealthFixInfo } from "../../api/types";
import { DuplicateDialog } from "../duplicates/DuplicateDialog";
import { RELINK_FIX } from "./healthModel";

export interface FixTarget {
  fix: FileHealthFixInfo;
  /** Number of issues the fix will be applied to. */
  count: number;
  /** When set, the fix applies to every issue matching the current filter rather than a selection. */
  matchingFilter: boolean;
}

/**
 * Confirms a fix before it runs. Destructive fixes need an explicit acknowledgement, and fixes that
 * take input (relinking to a path) collect it here.
 */
export function FileHealthFixDialog({
  target,
  isPending,
  error,
  onConfirm,
  onClose,
}: {
  target: FixTarget | null;
  isPending: boolean;
  error?: string | null;
  onConfirm: (input?: string) => void;
  onClose: () => void;
}) {
  const [acknowledged, setAcknowledged] = useState(false);
  const [newPath, setNewPath] = useState("");
  // Each new target starts from a blank form, without an effect that would re-render after the first paint.
  const [previousTarget, setPreviousTarget] = useState(target);
  if (target !== previousTarget) {
    setPreviousTarget(target);
    setAcknowledged(false);
    setNewPath("");
  }
  if (!target) return null;
  const { fix, count, matchingFilter } = target;
  const relink = fix.id === RELINK_FIX;
  const canConfirm = !isPending && (!fix.destructive || acknowledged) && (!relink || newPath.trim().length > 0);
  const scope = matchingFilter
    ? `all ${count.toLocaleString()} matching issues`
    : `${count.toLocaleString()} ${count === 1 ? "issue" : "issues"}`;

  return (
    <DuplicateDialog
      open
      onClose={onClose}
      dismissible={!isPending}
      size="sm"
      title={fix.displayName}
      subtitle={`Apply to ${scope}.`}
      footer={
        <>
          <button
            type="button"
            onClick={onClose}
            disabled={isPending}
            className="rounded-md px-3 py-2 text-sm text-secondary hover:text-foreground"
          >
            Cancel
          </button>
          <button
            type="button"
            data-autofocus
            disabled={!canConfirm}
            {...dialogConfirmProps}
            onClick={() => onConfirm(relink ? JSON.stringify({ newPath: newPath.trim() }) : undefined)}
            className={`inline-flex items-center gap-2 rounded-md px-4 py-2 text-sm font-medium text-white disabled:opacity-60 ${
              fix.destructive ? "bg-red-600 hover:bg-red-500" : "bg-accent hover:bg-accent-hover"
            }`}
          >
            {isPending ? <Loader2 className="h-4 w-4 animate-spin" /> : null}
            {fix.displayName}
          </button>
        </>
      }
    >
      <p className="text-sm text-secondary">{fix.description}</p>
      {relink ? (
        <label className="mt-3 block text-xs text-secondary">
          New path
          <input
            type="text"
            value={newPath}
            onChange={(event) => setNewPath(event.target.value)}
            placeholder="/mnt/media/moved/file.mp4"
            className="mt-1 w-full rounded-md border border-border bg-background px-2 py-1.5 font-mono text-xs text-foreground"
          />
        </label>
      ) : null}
      {fix.destructive ? (
        <label className="mt-3 flex items-start gap-2 text-sm text-foreground">
          <input
            type="checkbox"
            checked={acknowledged}
            onChange={(event) => setAcknowledged(event.target.checked)}
            className="mt-0.5 h-4 w-4 accent-accent"
          />
          <span className="inline-flex items-start gap-1">
            <AlertTriangle className="mt-0.5 h-4 w-4 shrink-0 text-red-300" />I understand the library records and their
            metadata will be deleted. Files on disk are not touched.
          </span>
        </label>
      ) : null}
      {error ? <p className="mt-3 text-sm text-red-300">{error}</p> : null}
    </DuplicateDialog>
  );
}
