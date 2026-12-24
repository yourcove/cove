import { ChevronDown, ExternalLink } from "lucide-react";
import type { VideoMatchResult } from "../api/types";
import { effectiveConfidence } from "./EntityResearchShared";
import type { SavedMatch } from "./savedResearch";

/**
 * What became of a video whose stored match was applied, beside its title. The record says little that the
 * video does not say itself by then, so the match with its evidence opens on request.
 */
export function AppliedResearchLine({
  result,
  match,
  videoTitle,
  remoteUrl,
  serverName,
  open,
  onOpenChange,
}: {
  result: VideoMatchResult;
  /** The applied record's stored match; absent when a scraper's was applied. */
  match?: SavedMatch;
  videoTitle?: string;
  remoteUrl?: string;
  serverName?: string;
  open: boolean;
  onOpenChange: (open: boolean) => void;
}) {
  const confidence = match && effectiveConfidence(match);
  const otherTitle = match?.title && match.title.trim() !== videoTitle?.trim() ? match.title : undefined;
  return (
    <div className="ml-auto flex min-w-0 flex-wrap items-center justify-end gap-x-3 gap-y-1 text-xs text-muted">
      {open ? (
        <span>
          Found <time dateTime={result.evaluatedAt}>{new Date(result.evaluatedAt).toLocaleString()}</time>
        </span>
      ) : otherTitle ? (
        <span className="max-w-64 truncate" title={`The record's title: ${otherTitle}`}>
          {otherTitle}
        </span>
      ) : null}
      <span>
        <span className="font-medium text-secondary">Applied</span>
        {confidence != null
          ? ` · ${Math.floor(confidence * 100)}% sure`
          : result.appliedSource?.startsWith("scraper:")
            ? " from a scraper"
            : ""}
      </span>
      {match && remoteUrl ? (
        <a
          href={remoteUrl}
          target="_blank"
          rel="noopener noreferrer"
          className="inline-flex items-center gap-1 hover:text-accent hover:underline"
        >
          {serverName}
          <ExternalLink aria-hidden="true" className="h-3 w-3" /> <span className="sr-only">(opens in new tab)</span>
        </a>
      ) : null}
      {result.candidates.length > 0 && (
        <button
          type="button"
          aria-expanded={open}
          onClick={() => onOpenChange(!open)}
          className="inline-flex items-center gap-1 rounded text-accent hover:underline focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-accent"
        >
          {open ? "Hide match" : "Show match"}
          <ChevronDown className={`h-3.5 w-3.5 transition-transform ${open ? "rotate-180" : ""}`} />
        </button>
      )}
    </div>
  );
}
