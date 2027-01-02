import { dialogConfirmProps } from "../../keyboard/dialog";
import { useEffect, useRef, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { FolderOpen, Loader2, X } from "lucide-react";
import { metadata } from "../../api/client";
import type {
  FileHealthCheckCoverage,
  FileHealthCheckInfo,
  FileHealthRunRequest,
  FileHealthSettings,
} from "../../api/types";
import { DuplicateDialog } from "../duplicates/DuplicateDialog";
import { LibraryFolderTree } from "../LibraryFolderTree";
import { describeCountedAt, describeProbeEstimate, describeProbeProgress, isCheckEnabled } from "./healthModel";

const PROBE_MODES = [
  {
    value: "openIssuesOnly",
    label: "Re-check known issues only",
    hint: "Fast. Files the scan already flagged are probed again; scans validate new and changed files themselves.",
  },
  {
    value: "full",
    label: "Every media file",
    hint: "Runs ffprobe on every video, audio and image file you choose, as many at a time as the Max parallel tasks setting allows. On a large library the first probe can take days; Cove remembers the files that read fine, so later probes only probe new and changed files, and a probe that stops continues where it left off.",
  },
];

/** Media kinds a full probe can be limited to, as the probeKinds option names them. */
const PROBE_KINDS = [
  { value: "video", label: "Videos" },
  { value: "audio", label: "Audio" },
  { value: "image", label: "Images" },
];

/** The run options for Unreadable media: a full probe names its media kinds only when some are left out. */
function probeOptions(probeMode: string, reprobeUnchanged: boolean, probeKinds: string[]): Record<string, string> {
  if (probeMode !== "full") return { probeMode };
  const options: Record<string, string> = { probeMode };
  if (reprobeUnchanged) options.reprobeUnchanged = "true";
  if (probeKinds.length < PROBE_KINDS.length) options.probeKinds = probeKinds.join(",");
  return options;
}

export function FileHealthRunSetup({
  open,
  checks,
  settings,
  isPending,
  error,
  initialProbeMode = "openIssuesOnly",
  probeCoverage,
  onStart,
  onClose,
}: {
  open: boolean;
  checks: FileHealthCheckInfo[];
  settings?: FileHealthSettings | null;
  isPending: boolean;
  error?: string | null;
  /** Unreadable media probe mode to start from; the page asks for a full probe when that check has never covered the library. */
  initialProbeMode?: string;
  /** How many media files Unreadable media has probed since they last changed, so the dialog can say how much a full probe has left. */
  probeCoverage?: FileHealthCheckCoverage | null;
  onStart: (request: FileHealthRunRequest) => void;
  onClose: () => void;
}) {
  const runnable = checks.filter((check) => isCheckEnabled(settings, check.id));
  const [selected, setSelected] = useState<string[]>(() => runnable.map((check) => check.id));
  // The catalog and settings may still be loading when the dialog opens; select every check that is turned
  // on once they arrive, but never override a selection the person has already touched.
  const touched = useRef(false);
  const runnableKey = runnable.map((check) => check.id).join(",");
  useEffect(() => {
    if (runnableKey && !touched.current) setSelected(runnableKey.split(","));
  }, [runnableKey]);
  const [includePaths, setIncludePaths] = useState<string[]>([]);
  const [probeMode, setProbeMode] = useState(initialProbeMode);
  const [reprobeUnchanged, setReprobeUnchanged] = useState(false);
  const [probeKinds, setProbeKinds] = useState<string[]>(() => PROBE_KINDS.map((kind) => kind.value));
  const [folderDialog, setFolderDialog] = useState(false);
  const enabled = runnable.filter((check) => selected.includes(check.id));
  const fullProbe = probeMode === "full" && enabled.some((check) => check.id === "unreadable-media");
  // The counts and pace cover the whole library, so a probe limited to folders gets no estimate rather than a wrong one.
  const probeEstimate =
    includePaths.length > 0
      ? probeCoverage
        ? "No estimate for a probe limited to folders; the numbers above are for the whole library."
        : null
      : describeProbeEstimate(probeCoverage, probeKinds, reprobeUnchanged);
  const toggle = (id: string) => {
    touched.current = true;
    setSelected((current) => (current.includes(id) ? current.filter((item) => item !== id) : [...current, id]));
  };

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
            disabled={isPending || enabled.length === 0 || (fullProbe && probeKinds.length === 0)}
            {...dialogConfirmProps}
            onClick={() =>
              onStart({
                checkIds: enabled.map((check) => check.id),
                includePaths,
                options: probeOptions(probeMode, reprobeUnchanged, probeKinds),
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
            {checks.map((check) => {
              const turnedOff = !isCheckEnabled(settings, check.id);
              return (
                <li key={check.id}>
                  <label className={`flex items-start gap-2 text-sm ${turnedOff ? "opacity-60" : ""}`}>
                    <input
                      type="checkbox"
                      checked={!turnedOff && selected.includes(check.id)}
                      disabled={turnedOff}
                      onChange={() => toggle(check.id)}
                      className="mt-0.5 h-4 w-4 accent-accent"
                    />
                    <span>
                      <span className="font-medium text-foreground">{check.displayName}</span>
                      <span className="block text-xs text-secondary">
                        {turnedOff ? "Turned off in the File Health settings." : check.description}
                      </span>
                    </span>
                  </label>
                  {check.id === "unreadable-media" && !turnedOff && selected.includes(check.id) ? (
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
                      {probeMode === "full" ? (
                        <div className="ml-5 space-y-1">
                          {probeCoverage && probeCoverage.total > 0 ? (
                            <p className="text-xs text-muted">{describeFullProbe(probeCoverage)}</p>
                          ) : null}
                          <fieldset>
                            <legend className="text-xs text-foreground">Media types</legend>
                            <div className="mt-0.5 flex flex-wrap gap-x-4 gap-y-1">
                              {PROBE_KINDS.map((kind) => {
                                const count = probeCoverage?.kinds?.find((item) => item.kind === kind.value);
                                return (
                                  <label key={kind.value} className="flex items-center gap-1.5 text-xs">
                                    <input
                                      type="checkbox"
                                      checked={probeKinds.includes(kind.value)}
                                      onChange={(event) =>
                                        setProbeKinds((current) =>
                                          event.target.checked
                                            ? PROBE_KINDS.map((item) => item.value).filter(
                                                (value) => value === kind.value || current.includes(value),
                                              )
                                            : current.filter((value) => value !== kind.value),
                                        )
                                      }
                                      className="h-3.5 w-3.5 accent-accent"
                                    />
                                    <span className="text-foreground">{kind.label}</span>
                                    {count ? (
                                      <span className="text-muted">
                                        {count.checked.toLocaleString()} of {count.total.toLocaleString()} probed
                                      </span>
                                    ) : null}
                                  </label>
                                );
                              })}
                            </div>
                            {probeKinds.length === 0 ? (
                              <p role="alert" className="mt-0.5 text-xs text-red-300">
                                Choose at least one media type.
                              </p>
                            ) : probeKinds.length < PROBE_KINDS.length ? (
                              <p className="mt-0.5 text-xs text-muted">
                                Open issues of every type are still re-probed, but the check only counts as having
                                covered the library after a probe of every type.
                              </p>
                            ) : null}
                          </fieldset>
                          <label className="flex items-start gap-2 text-xs">
                            <input
                              type="checkbox"
                              checked={reprobeUnchanged}
                              onChange={(event) => setReprobeUnchanged(event.target.checked)}
                              className="mt-0.5 h-3.5 w-3.5 accent-accent"
                            />
                            <span>
                              <span className="text-foreground">Also re-probe files that have not changed</span>
                              <span className="block text-muted">
                                Probes every file again, as long as a first full probe takes.
                              </span>
                            </span>
                          </label>
                          {probeEstimate ? <p className="text-xs text-foreground">{probeEstimate}</p> : null}
                        </div>
                      ) : null}
                    </div>
                  ) : null}
                </li>
              );
            })}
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

/** What a full probe has left: files probed since they last changed are skipped. */
function describeFullProbe(coverage: FileHealthCheckCoverage): string {
  const { checked, total } = coverage;
  const asOf = describeCountedAt(coverage);
  if (checked === 0) return `None of the ${total.toLocaleString()} media files had been probed${asOf}.`;
  if (checked >= total)
    return `All ${total.toLocaleString()} media files had been probed${asOf}; only new and changed ones will be.`;
  return describeProbeProgress(coverage) ?? "";
}
