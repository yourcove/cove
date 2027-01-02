import { dialogConfirmProps } from "../../keyboard/dialog";
import { useState } from "react";
import { Loader2 } from "lucide-react";
import type { FileHealthCheckInfo, FileHealthSettings, FileHealthSettingsUpdate } from "../../api/types";
import { DuplicateDialog } from "../duplicates/DuplicateDialog";

type CheckDraft = { enabled: boolean; showOnVideos: boolean };

/** Turns checks on or off and chooses where their issues show. */
export function FileHealthSettingsDialog({
  checks,
  settings,
  canEdit,
  isPending,
  error,
  onSave,
  onClose,
}: {
  checks: FileHealthCheckInfo[];
  settings: FileHealthSettings;
  canEdit: boolean;
  isPending: boolean;
  error?: string | null;
  onSave: (update: FileHealthSettingsUpdate) => void;
  onClose: () => void;
}) {
  const [drafts, setDrafts] = useState<Record<string, CheckDraft>>(() =>
    Object.fromEntries(
      checks.map((check) => {
        const current = settings.checks.find((item) => item.checkId === check.id);
        return [check.id, { enabled: current?.enabled ?? true, showOnVideos: current?.showOnVideos ?? true }];
      }),
    ),
  );
  const update = (checkId: string, patch: Partial<CheckDraft>) =>
    setDrafts((current) => ({ ...current, [checkId]: { ...current[checkId], ...patch } }));

  return (
    <DuplicateDialog
      open
      onClose={onClose}
      dismissible={!isPending}
      title="File Health settings"
      subtitle="Applies to everyone using this library."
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
            disabled={!canEdit || isPending}
            {...dialogConfirmProps}
            title={canEdit ? undefined : "Needs the system.settings.write permission"}
            onClick={() =>
              onSave({
                checks: Object.entries(drafts).map(([checkId, draft]) => ({ checkId, ...draft })),
              })
            }
            className="inline-flex items-center gap-2 rounded-md bg-accent px-4 py-2 text-sm font-medium text-white hover:bg-accent-hover disabled:opacity-60"
          >
            {isPending ? <Loader2 className="h-4 w-4 animate-spin" /> : null}
            Save
          </button>
        </>
      }
    >
      <div className="space-y-5">
        <fieldset disabled={!canEdit || isPending}>
          <legend className="text-xs font-semibold uppercase tracking-wide text-muted">Checks</legend>
          <p className="mt-1 text-xs text-secondary">
            A check that is off does not run, and scans stop recording what it would find. Its existing issues are kept
            but hidden; they come back marked as stale if you turn it on again.
          </p>
          <ul className="mt-2 space-y-3">
            {checks.map((check) => {
              const draft = drafts[check.id] ?? { enabled: true, showOnVideos: true };
              return (
                <li key={check.id} className="rounded-md border border-border px-3 py-2">
                  <label className="flex items-start gap-2 text-sm">
                    <input
                      type="checkbox"
                      checked={draft.enabled}
                      onChange={(event) => update(check.id, { enabled: event.target.checked })}
                      className="mt-0.5 h-4 w-4 accent-accent"
                    />
                    <span>
                      <span className="font-medium text-foreground">{check.displayName}</span>
                      <span className="block text-xs text-secondary">{check.description}</span>
                    </span>
                  </label>
                  {check.entityKinds.includes("video") ? (
                    <label
                      className={`ml-6 mt-2 flex items-start gap-2 text-xs ${draft.enabled ? "text-foreground" : "text-muted"}`}
                    >
                      <input
                        type="checkbox"
                        checked={draft.enabled && draft.showOnVideos}
                        disabled={!draft.enabled}
                        onChange={(event) => update(check.id, { showOnVideos: event.target.checked })}
                        className="mt-0.5 h-3.5 w-3.5 accent-accent"
                      />
                      <span>
                        Show on videos
                        <span className="block text-muted">
                          Count its issues on video cards and video pages. Off keeps them on this page only.
                        </span>
                      </span>
                    </label>
                  ) : null}
                </li>
              );
            })}
          </ul>
        </fieldset>
        {error ? <p className="text-sm text-red-300">{error}</p> : null}
      </div>
    </DuplicateDialog>
  );
}
