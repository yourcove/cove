import { useEffect, useState } from "react";
import { useQuery } from "@tanstack/react-query";
import { Check, Copy, Download, ExternalLink, Loader2 } from "lucide-react";
import { fileHealth } from "../../api/client";
import type { FileHealthIssue } from "../../api/types";
import { DuplicateDialog } from "../duplicates/DuplicateDialog";

export const NEW_ISSUE_URL = "https://github.com/yourcove/cove/issues/new?template=bug_report.md";

/**
 * Shows what Cove can tell about a file it cannot read, built on the server with its own ffprobe, and lets the user
 * copy or download it for a bug report. File and folder names are left out unless the user includes them.
 */
export function FileHealthDiagnoseDialog({ issue, onClose }: { issue: FileHealthIssue; onClose: () => void }) {
  const [includeNames, setIncludeNames] = useState(false);
  const [copied, setCopied] = useState(false);
  const [copyError, setCopyError] = useState<string | null>(null);
  const query = useQuery({
    queryKey: ["file-health", "diagnostics", issue.id, includeNames],
    queryFn: () => fileHealth.diagnostics(issue.id, includeNames),
    staleTime: 60_000,
  });
  const data = query.data;

  // An effect, so that closing the dialog also stops the timer.
  useEffect(() => {
    if (!copied) return;
    const timer = window.setTimeout(() => setCopied(false), 2000);
    return () => window.clearTimeout(timer);
  }, [copied]);

  const copy = async () => {
    if (!data) return;
    setCopyError(null);
    try {
      // The clipboard is only available on HTTPS or localhost; a library opened over plain HTTP on a LAN has none.
      if (!navigator.clipboard) throw new Error("no clipboard");
      await navigator.clipboard.writeText(data.markdown);
      setCopied(true);
    } catch {
      setCopied(false);
      setCopyError("Could not reach the clipboard. Select the report below and copy it, or use Download.");
    }
  };

  const download = () => {
    if (!data) return;
    const blob = new Blob([JSON.stringify(data.report, null, 2)], { type: "application/json" });
    const url = URL.createObjectURL(blob);
    const link = document.createElement("a");
    link.href = url;
    link.download = `cove-file-diagnostics-${issue.id}.json`;
    link.click();
    URL.revokeObjectURL(url);
  };

  const report = data?.report;
  return (
    <DuplicateDialog
      open
      size="lg"
      onClose={onClose}
      title="Diagnose file"
      subtitle="Cove read this file with its own tools. Copy the report into a bug report so the cause can be found."
      footer={
        <>
          <a
            href={NEW_ISSUE_URL}
            target="_blank"
            rel="noreferrer"
            className="mr-auto inline-flex items-center gap-1 text-sm text-secondary hover:text-foreground"
          >
            Report on GitHub <ExternalLink className="h-3 w-3" />
          </a>
          <button
            type="button"
            onClick={download}
            disabled={!data}
            className="inline-flex items-center gap-1 rounded-md border border-border px-3 py-2 text-sm text-secondary hover:text-foreground disabled:opacity-50"
          >
            <Download className="h-4 w-4" /> Download
          </button>
          <button
            type="button"
            onClick={copy}
            disabled={!data}
            className="inline-flex items-center gap-1 rounded-md bg-accent px-3 py-2 text-sm font-medium text-white hover:bg-accent-hover disabled:opacity-60"
          >
            {copied ? <Check className="h-4 w-4" /> : <Copy className="h-4 w-4" />} {copied ? "Copied" : "Copy report"}
          </button>
        </>
      }
    >
      <div className="space-y-3">
        <label className="flex items-start gap-2 text-sm">
          <input
            type="checkbox"
            data-autofocus
            checked={includeNames}
            onChange={(event) => setIncludeNames(event.target.checked)}
            className="mt-0.5 h-4 w-4 accent-accent"
          />
          <span>
            Include file and folder names
            <span className="block text-xs text-muted">
              Off by default, so the report can be shared publicly. Titles, comments, locations and other descriptive
              tags are never included.
            </span>
          </span>
        </label>
        {copyError ? (
          <p role="alert" className="text-sm text-red-300">
            {copyError}
          </p>
        ) : null}
        {query.isPending ? (
          <p className="inline-flex items-center gap-2 text-sm text-secondary">
            <Loader2 className="h-4 w-4 animate-spin" /> Reading the file…
          </p>
        ) : query.isError ? (
          <p className="text-sm text-red-300">Cove could not build the report: {(query.error as Error).message}</p>
        ) : report ? (
          <>
            <dl className="grid grid-cols-[auto_1fr] gap-x-3 gap-y-1 text-sm">
              <dt className="text-muted">Verdict</dt>
              <dd data-testid="diagnose-verdict">
                {report.file.exists
                  ? report.verdict
                    ? `${report.verdict.status}${report.verdict.reason ? `: ${report.verdict.reason}` : ""}`
                    : "Not checked"
                  : "The file could not be found."}
              </dd>
              {report.verdict?.rejectedBy ? (
                <>
                  <dt className="text-muted">Rejected by</dt>
                  <dd>The {report.verdict.rejectedBy} check</dd>
                </>
              ) : null}
              {report.container ? (
                <>
                  <dt className="text-muted">Container</dt>
                  <dd>{report.container.summary}</dd>
                </>
              ) : null}
              {report.ffprobe ? (
                <>
                  <dt className="text-muted">FFprobe</dt>
                  <dd>
                    {report.ffprobe.status}
                    {report.ffprobe.formatName ? ` · ${report.ffprobe.formatName}` : ""}
                  </dd>
                </>
              ) : null}
            </dl>
            <pre
              aria-label="Report"
              className="max-h-72 overflow-auto whitespace-pre-wrap rounded-md border border-border bg-black/20 p-2 font-mono text-[11px] text-secondary"
            >
              {data.markdown}
            </pre>
          </>
        ) : null}
      </div>
    </DuplicateDialog>
  );
}
