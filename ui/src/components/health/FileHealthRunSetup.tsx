import { useEffect, useRef, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { FolderOpen, Loader2, X } from "lucide-react";
import { metadata } from "../../api/client";
import type { FileHealthCheckInfo, FileHealthRunRequest } from "../../api/types";
import { DuplicateDialog } from "../duplicates/DuplicateDialog";
import { LibraryFolderTree } from "../LibraryFolderTree";

const PROBE_MODES = [
  {
    value: "openIssuesOnly",
    label: "Re-check known issues only",
    hint: "Fast. Files the scan already flagged are probed again; scans validate new and changed files themselves.",
  },
  {
    value: "full",
    label: "Every media file",
    hint: "Slow on large libraries: runs ffprobe on every video, audio and image file.",
  },
];
const ASSET_KINDS = [
  { value: "cover", label: "Cover" },
  { value: "preview", label: "Preview" },
  { value: "sprite", label: "Sprite sheet" },
];

export function FileHealthRunSetup({
  open,
  checks,
  isPending,
  error,
  onStart,
  onClose,
}: {
  open: boolean;
  checks: FileHealthCheckInfo[];
  isPending: boolean;
  error?: string | null;
  onStart: (request: FileHealthRunRequest) => void;
  onClose: () => void;
}) {
  const [selected, setSelected] = useState<string[]>(() => checks.map((check) => check.id));
  // The catalog may still be loading when the dialog opens; select every check once it arrives, but
  // never override a selection the person has already touched.
  const touched = useRef(false);
  useEffect(() => {
    if (checks.length > 0 && !touched.current) setSelected(checks.map((check) => check.id));
  }, [checks]);
  const [includePaths, setIncludePaths] = useState<string[]>([]);
  const [probeMode, setProbeMode] = useState("openIssuesOnly");
  const [assetKinds, setAssetKinds] = useState<string[]>(ASSET_KINDS.map((kind) => kind.value));
  const [folderDialog, setFolderDialog] = useState(false);
  const enabled = checks.filter((check) => selected.includes(check.id));
  const toggle = (id: string) =>
    setSelected((current) => (current.includes(id) ? current.filter((item) => item !== id) : [...current, id]));

  return (
    <DuplicateDialog
      open={open}
      onClose={onClose}
      dismissible={!isPending}
      title="Run file health checks"
      subtitle="Findings are kept until they are fixed, ignored, or a later run no longer detects them."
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
            disabled={isPending || enabled.length === 0}
            onClick={() =>
              onStart({
                checkIds: enabled.map((check) => check.id),
                includePaths,
                options: { probeMode, assetKinds: assetKinds.join(",") },
              })
            }
            className="inline-flex items-center gap-2 rounded-md bg-accent px-4 py-2 text-sm font-medium text-white hover:bg-accent-hover disabled:opacity-60"
          >
            {isPending ? <Loader2 className="h-4 w-4 animate-spin" /> : null}
            Start
          </button>
        </>
      }
    >
      <div className="space-y-4">
        <fieldset>
          <legend className="text-xs font-semibold uppercase tracking-wide text-muted">Checks</legend>
          <ul className="mt-2 space-y-2">
            {checks.map((check) => (
              <li key={check.id}>
                <label className="flex items-start gap-2 text-sm">
                  <input
                    type="checkbox"
                    checked={selected.includes(check.id)}
                    onChange={() => toggle(check.id)}
                    className="mt-0.5 h-4 w-4 accent-accent"
                  />
                  <span>
                    <span className="font-medium text-foreground">{check.displayName}</span>
                    <span className="block text-xs text-secondary">{check.description}</span>
                  </span>
                </label>
                {check.id === "unreadable-media" && selected.includes(check.id) ? (
                  <div className="ml-6 mt-2 space-y-1">
                    {PROBE_MODES.map((mode) => (
                      <label key={mode.value} className="flex items-start gap-2 text-xs">
                        <input
                          type="radio"
                          name="probeMode"
                          checked={probeMode === mode.value}
                          onChange={() => setProbeMode(mode.value)}
                          className="mt-0.5 accent-accent"
                        />
                        <span>
                          <span className="text-foreground">{mode.label}</span>
                          <span className="block text-muted">{mode.hint}</span>
                        </span>
                      </label>
                    ))}
                  </div>
                ) : null}
                {check.id === "missing-assets" && selected.includes(check.id) ? (
                  <div className="ml-6 mt-2 flex flex-wrap gap-3">
                    {ASSET_KINDS.map((kind) => (
                      <label key={kind.value} className="inline-flex items-center gap-1.5 text-xs text-foreground">
                        <input
                          type="checkbox"
                          checked={assetKinds.includes(kind.value)}
                          onChange={() =>
                            setAssetKinds((current) =>
                              current.includes(kind.value)
                                ? current.filter((item) => item !== kind.value)
                                : [...current, kind.value],
                            )
                          }
                          className="h-3.5 w-3.5 accent-accent"
                        />
                        {kind.label}
                      </label>
                    ))}
                  </div>
                ) : null}
              </li>
            ))}
          </ul>
        </fieldset>
        <div>
          <div className="flex items-center justify-between">
            <span className="text-xs font-semibold uppercase tracking-wide text-muted">Scope</span>
            <button
              type="button"
              onClick={() => setFolderDialog(true)}
              className="inline-flex items-center gap-1 text-xs text-accent hover:underline"
            >
              <FolderOpen className="h-3.5 w-3.5" /> Choose folders
            </button>
          </div>
          {includePaths.length === 0 ? (
            <p className="mt-1 text-xs text-secondary">The whole library.</p>
          ) : (
            <div className="mt-1 flex flex-wrap gap-1">
              {includePaths.map((path) => (
                <span
                  key={path}
                  className="inline-flex items-center gap-1 rounded-full bg-black/20 px-2 py-0.5 font-mono text-[11px] text-foreground"
                >
                  {path}
                  <button
                    type="button"
                    aria-label={`Remove ${path}`}
                    onClick={() => setIncludePaths(includePaths.filter((item) => item !== path))}
                    className="opacity-70 hover:opacity-100"
                  >
                    <X className="h-3 w-3" />
                  </button>
                </span>
              ))}
            </div>
          )}
        </div>
        {error ? <p className="text-sm text-red-300">{error}</p> : null}
      </div>
      <FolderScopeDialog
        open={folderDialog}
        selected={includePaths}
        onChange={setIncludePaths}
        onClose={() => setFolderDialog(false)}
      />
    </DuplicateDialog>
  );
}

function FolderScopeDialog({
  open,
  selected,
  onChange,
  onClose,
}: {
  open: boolean;
  selected: string[];
  onChange: (paths: string[]) => void;
  onClose: () => void;
}) {
  const rootsQuery = useQuery({
    queryKey: ["library-folders", "roots", false],
    queryFn: () => metadata.libraryFolders(undefined, false),
    enabled: open,
    retry: false,
  });
  return (
    <DuplicateDialog
      open={open}
      onClose={onClose}
      title="Limit the checks to folders"
      subtitle="Only files inside these folders are inspected, and only their issues can close automatically."
      footer={
        <button
          type="button"
          data-autofocus
          onClick={onClose}
          className="rounded-md bg-accent px-4 py-2 text-sm font-medium text-white hover:bg-accent-hover"
        >
          Done
        </button>
      }
    >
      {rootsQuery.isLoading ? (
        <p className="flex items-center gap-2 text-sm text-muted">
          <Loader2 className="h-4 w-4 animate-spin" /> Loading library folders…
        </p>
      ) : rootsQuery.isError ? (
        <p className="text-sm text-red-300">
          {rootsQuery.error instanceof Error ? rootsQuery.error.message : "Library folders could not be loaded."}
        </p>
      ) : (
        <LibraryFolderTree
          roots={rootsQuery.data ?? []}
          selected={selected}
          onToggle={(path, checked) =>
            onChange(checked ? [...new Set([...selected, path])] : selected.filter((item) => item !== path))
          }
          probeChildren={false}
          emptyHint="No library folders are configured."
        />
      )}
    </DuplicateDialog>
  );
}
