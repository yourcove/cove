import { AlertTriangle, ExternalLink, Loader2 } from "lucide-react";
import type { FileHealthFixInfo, FileHealthIssue } from "../../api/types";
import { navigateToUrl } from "../../router/location";
import {
  ENTITY_KIND_LABELS,
  automaticFixes,
  describeCode,
  describeResolution,
  entityRoute,
  formatWhen,
} from "./healthModel";

export function FileHealthIssueRow({
  issue,
  fixes,
  selected,
  onToggle,
  onFix,
  onRestore,
  canApply,
  canRestore,
  onDiagnose,
}: {
  issue: FileHealthIssue;
  fixes: Map<string, FileHealthFixInfo>;
  selected: boolean;
  onToggle: (shiftKey: boolean) => void;
  onFix: (fixId: string, issue: FileHealthIssue) => void;
  onRestore: (issue: FileHealthIssue) => void;
  canApply: (fixId: string) => boolean;
  canRestore: boolean;
  /** Opens the diagnostic report; left out when the issue cannot be diagnosed or the user may not read files. */
  onDiagnose?: (issue: FileHealthIssue) => void;
}) {
  const route = entityRoute(issue.entityKind, issue.entityId);
  const automatic = automaticFixes(issue);
  const diagnose = onDiagnose ? (
    <button
      type="button"
      onClick={() => onDiagnose(issue)}
      title="See why Cove cannot read this file and copy a report to send to the developers"
      className="rounded-md border border-border px-2 py-1 text-xs text-secondary hover:bg-black/20 hover:text-foreground"
    >
      Diagnose
    </button>
  ) : null;
  const busy = issue.lastFix?.status === "queued" || issue.lastFix?.status === "processing";
  const failed = issue.lastFix?.status === "failed";
  const title =
    issue.entityTitle ||
    issue.path?.split("/").pop() ||
    `${ENTITY_KIND_LABELS[issue.entityKind] ?? issue.entityKind} ${issue.entityId}`;

  return (
    <li
      data-testid="health-issue"
      className={`flex gap-3 rounded-lg border px-3 py-2 ${selected ? "border-accent/60 bg-accent/5" : "border-border bg-card"}`}
    >
      <label className="flex items-start pt-1">
        <input
          type="checkbox"
          aria-label={`Select ${title}`}
          checked={selected}
          onClick={(event) => onToggle(event.shiftKey)}
          onChange={() => undefined}
          className="h-4 w-4 accent-accent"
        />
      </label>
      <div className="min-w-0 flex-1">
        <div className="flex flex-wrap items-center gap-2">
          <span className="rounded bg-black/20 px-1.5 py-0.5 text-[10px] font-semibold uppercase tracking-wide text-secondary">
            {ENTITY_KIND_LABELS[issue.entityKind] ?? issue.entityKind}
          </span>
          {route ? (
            <a
              href={route.url}
              onClick={(event) => {
                event.preventDefault();
                navigateToUrl(route.url, { state: route.state });
              }}
              className="inline-flex min-w-0 items-center gap-1 truncate text-sm font-medium text-foreground hover:text-accent"
            >
              <span className="truncate" title={title}>
                {title}
              </span>
              <ExternalLink className="h-3 w-3 shrink-0 opacity-60" />
            </a>
          ) : (
            <span className="truncate text-sm font-medium text-foreground" title={title}>
              {title}
            </span>
          )}
          <span className="rounded-full border border-border px-2 py-0.5 text-[11px] text-secondary">
            {describeCode(issue.code)}
          </span>
          {issue.status === "ignored" ? (
            <span className="rounded-full bg-black/20 px-2 py-0.5 text-[11px] text-muted">Ignored</span>
          ) : null}
          {issue.status === "resolved" ? (
            <span className="rounded-full bg-green-500/15 px-2 py-0.5 text-[11px] text-green-300">
              {describeResolution(issue.resolvedReason)}
            </span>
          ) : null}
          {issue.stale ? (
            <span
              className="rounded-full bg-amber-500/15 px-2 py-0.5 text-[11px] text-amber-200"
              title="The check was turned back on after this was last seen. Run the check or use Check again to confirm it still applies."
            >
              Stale
            </span>
          ) : null}
        </div>
        {issue.path ? (
          <p className="mt-0.5 truncate font-mono text-[11px] text-muted" title={issue.path}>
            {issue.path}
          </p>
        ) : null}
        {issue.detail ? <p className="mt-0.5 text-xs text-secondary">{issue.detail}</p> : null}
        <p className="mt-0.5 text-[11px] text-muted">
          First seen {formatWhen(issue.firstSeenAt)} · last seen {formatWhen(issue.lastSeenAt)}
        </p>
        {busy ? (
          <p className="mt-1 inline-flex items-center gap-1 text-xs text-secondary">
            <Loader2 className="h-3 w-3 animate-spin" />{" "}
            {issue.lastFix?.status === "queued" ? "Fix queued" : "Fix running"}
          </p>
        ) : failed ? (
          <p
            className="mt-1 inline-flex items-center gap-1 text-xs text-red-300"
            title={issue.lastFix?.error ?? undefined}
          >
            <AlertTriangle className="h-3 w-3" /> Last fix failed
            {issue.lastFix?.error ? `: ${issue.lastFix.error}` : ""}
          </p>
        ) : null}
      </div>
      {issue.status === "ignored" ? (
        <div className="flex shrink-0 items-start gap-1">
          {diagnose}
          <button
            type="button"
            disabled={!canRestore}
            onClick={() => onRestore(issue)}
            title="Return the issue to the open list so it can be fixed"
            className="rounded-md border border-border px-2 py-1 text-xs text-secondary hover:bg-black/20 hover:text-foreground disabled:opacity-50"
          >
            Restore
          </button>
        </div>
      ) : issue.status !== "resolved" ? (
        <div className="flex shrink-0 flex-wrap items-start justify-end gap-1">
          {diagnose}
          {automatic.length === 0 ? (
            <span
              className="rounded-full border border-dashed border-border px-2 py-0.5 text-[11px] text-muted"
              title="Cove cannot repair this automatically. Remove the record or keep it and ignore the issue."
            >
              No automatic fix
            </span>
          ) : null}
          {issue.applicableFixes.map((fixId) => {
            const fix = fixes.get(fixId);
            const label = fix?.displayName ?? fixId;
            return (
              <button
                key={fixId}
                type="button"
                disabled={busy || !canApply(fixId)}
                onClick={() => onFix(fixId, issue)}
                title={fix?.description}
                className={`rounded-md border px-2 py-1 text-xs disabled:opacity-50 ${
                  fix?.destructive
                    ? "border-red-500/40 text-red-300 hover:bg-red-500/10"
                    : "border-border text-secondary hover:bg-black/20 hover:text-foreground"
                }`}
              >
                {label}
              </button>
            );
          })}
        </div>
      ) : null}
    </li>
  );
}
