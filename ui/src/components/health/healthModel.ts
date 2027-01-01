import type {
  FileHealthCheckCoverage,
  FileHealthCheckSummary,
  FileHealthIssue,
  FileHealthIssueStatus,
  FileHealthSettings,
} from "../../api/types";
import { formatDateTime } from "../../utils/dateFormat";

export const IGNORE_FIX = "ignore";
export const RELINK_FIX = "relink-manually";
export const REMOVE_RECORD_FIX = "remove-record";
export const CONFIRM_FOLDER_REMOVED_FIX = "confirm-folder-removed";
export const UNREADABLE_MEDIA_CHECK = "unreadable-media";

export const STATUS_FILTERS: { value: FileHealthIssueStatus; label: string }[] = [
  { value: "open", label: "Open" },
  { value: "ignored", label: "Ignored" },
  { value: "resolved", label: "Resolved" },
];

export const PAGE_SIZES = [25, 50, 100, 200] as const;

const CODE_LABELS: Record<string, string> = {
  "missing-file": "Missing file",
  orphan: "All files missing",
  "dangling-file": "File without owner",
  "unlinked-archive-entry": "Leftover archive entry",
  "leftover-archive-entries": "Leftover archive entries",
  "probe-invalid": "Rejected by ffprobe",
  "probe-failed": "Probe failed",
  "container-truncated": "Truncated container",
  "missing-assets": "Missing assets",
  "asset-generation-failed": "Generation failed",
  "library-path-offline": "Library folder offline",
};

/** A check without settings is on; settings that are still loading count as on too. */
export function isCheckEnabled(settings: FileHealthSettings | null | undefined, checkId: string): boolean {
  return settings?.checks.find((check) => check.checkId === checkId)?.enabled ?? true;
}

export function describeCode(code: string): string {
  return CODE_LABELS[code] ?? code.replace(/-/g, " ");
}

export const ENTITY_KIND_LABELS: Record<string, string> = {
  video: "Video",
  image: "Image",
  audio: "Audio",
  text: "Text",
  gallery: "Gallery",
  file: "File row",
  "library-path": "Library folder",
  unimported: "Not imported",
};

export function entityRoute(kind: string, id: number): { url: string; state: { page: string; id: number } } | null {
  if (!["video", "image", "audio", "text", "gallery"].includes(kind)) return null;
  return { url: `/${kind}/${id}`, state: { page: kind, id } };
}

/** Fixes that do something beyond acknowledging the issue. */
export function automaticFixes(issue: FileHealthIssue): string[] {
  return issue.applicableFixes.filter((fix) => fix !== IGNORE_FIX);
}

/** Fixes every selected issue supports, in the order the first issue lists them. */
export function fixIntersection(issues: FileHealthIssue[]): string[] {
  if (issues.length === 0) return [];
  const [first, ...rest] = issues;
  return first.applicableFixes.filter((fix) => rest.every((issue) => issue.applicableFixes.includes(fix)));
}

export function describeResolution(reason: string | null | undefined): string {
  if (!reason) return "Resolved";
  if (reason.startsWith("fixed:")) return `Fixed (${reason.slice(6).replace(/-/g, " ")})`;
  switch (reason) {
    case "auto:not-found":
      return "No longer detected";
    case "auto:validated":
      return "Validated by a scan";
    case "auto:relinked":
      return "Relinked by a scan";
    case "auto:record-removed":
      return "Record removed";
    case "auto:generated":
      return "Assets generated";
    case "user":
      return "Resolved manually";
    default:
      return reason;
  }
}

/** ISO-style UTC timestamps, as elsewhere in Cove. */
export function formatWhen(value: string | null | undefined): string {
  return value ? formatDateTime(value) : "";
}

/**
 * How far an empty list can be trusted: whether the checks in view have finished a run over the whole library.
 * Issues that scans record outside a run do not count, so a check with open issues can still be unchecked.
 */
export interface CheckCoverage {
  checked: FileHealthCheckSummary[];
  unchecked: FileHealthCheckSummary[];
  /** The oldest of the checked checks' last runs: everything in view was looked at no earlier than this. */
  checkedSince: string | null;
}

export function checkCoverage(checks: FileHealthCheckSummary[]): CheckCoverage {
  const checked = checks.filter((check) => check.lastCheckedAt);
  const unchecked = checks.filter((check) => !check.lastCheckedAt);
  const checkedSince = checked.reduce<string | null>(
    (oldest, check) =>
      oldest === null || Date.parse(check.lastCheckedAt!) < Date.parse(oldest) ? check.lastCheckedAt! : oldest,
    null,
  );
  return { checked, unchecked, checkedSince };
}

/** When the probed count was taken, as " as of <time>", or "" when unknown. The count is taken after a full probe, not live. */
export function describeCountedAt(coverage: FileHealthCheckCoverage): string {
  return coverage.countedAt ? ` as of ${formatWhen(coverage.countedAt)}` : "";
}

/**
 * How far Unreadable media's full probe has got: a full probe skips the files counted here unless they change, so this
 * says how much work the next one has left. Null when nothing is known yet or every file is done.
 */
export function describeProbeProgress(coverage: FileHealthCheckCoverage | null | undefined): string | null {
  if (!coverage || coverage.total === 0 || coverage.checked === 0 || coverage.checked >= coverage.total) return null;
  return `${coverage.checked.toLocaleString()} of ${coverage.total.toLocaleString()} media files were probed${describeCountedAt(coverage)}; the next full probe skips those that read fine unless they change.`;
}

/** A rough length of time: "under a minute", "about 40 minutes", "about 5 hours", "about 3 days". */
export function formatRoughDuration(seconds: number): string {
  if (seconds < 60) return "under a minute";
  const minutes = Math.round(seconds / 60);
  if (minutes < 90) return `about ${minutes} minute${minutes === 1 ? "" : "s"}`;
  const hours = Math.round(seconds / 3600);
  if (hours < 36) return `about ${hours} hours`;
  return `about ${Math.round(seconds / 86_400)} days`;
}

/**
 * How long a full probe of these media kinds would take at the pace the last full probes measured. It probes the files not
 * probed since they last changed, or every file when unchanged ones are probed again, and still reads the size and
 * modified time of each file it skips, which on a large library takes long too. Null when there is nothing to go on.
 */
export function describeProbeEstimate(
  coverage: FileHealthCheckCoverage | null | undefined,
  kinds: string[],
  reprobeUnchanged: boolean,
): string | null {
  const counts = coverage?.kinds?.filter((count) => kinds.includes(count.kind));
  if (!counts?.length) return null;
  const work = counts.map((count) => ({
    ...count,
    left: Math.max(0, reprobeUnchanged ? count.total : count.total - count.checked),
    unchanged: reprobeUnchanged ? 0 : Math.max(0, count.checked),
  }));
  const left = work.reduce((sum, count) => sum + count.left, 0);
  const unchanged = work.reduce((sum, count) => sum + count.unchanged, 0);
  const probeKnown = work.every((count) => count.left === 0 || count.probePace);
  const skipKnown = work.every((count) => count.unchanged === 0 || count.skipPace);
  const probeSeconds = work.reduce((sum, count) => sum + count.left * (count.probePace?.secondsPerFile ?? 0), 0);
  const skipSeconds = work.reduce((sum, count) => sum + count.unchanged * (count.skipPace?.secondsPerFile ?? 0), 0);
  const files = (n: number, what: string) => `${n.toLocaleString()} ${what}${n === 1 ? "" : "s"}`;
  const pace = "at the pace measured by earlier full probes";
  if (left === 0 && unchanged === 0) return null;
  if (left === 0) {
    const time = skipKnown ? ` (${formatRoughDuration(skipSeconds)} ${pace})` : "";
    return `No unprobed files. A full probe still checks the size and modified time of the ${files(unchanged, "unchanged file")}${time} and probes again the files that did not read.`;
  }
  if (!probeKnown)
    return `${files(left, "file")} to probe. An estimate appears here once a full probe has measured how fast the files read.`;
  if (unchanged === 0) return `${files(left, "file")} to probe: ${formatRoughDuration(probeSeconds)} ${pace}.`;
  if (!skipKnown)
    return `${files(left, "file")} to probe: ${formatRoughDuration(probeSeconds)} ${pace}, plus the time to check the size and modified time of the ${files(unchanged, "unchanged file")}.`;
  return `${files(left, "file")} to probe and ${files(unchanged, "unchanged file")} to check: ${formatRoughDuration(probeSeconds + skipSeconds)} ${pace}.`;
}
