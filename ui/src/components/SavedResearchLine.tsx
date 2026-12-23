import type { VideoMatchResult } from "../api/types";
import { savedReviewReason, type SavedMatch } from "./savedResearch";

const OUTCOMES: Record<string, string> = {
  Applied: "Applied",
  WouldApply: "Would apply",
  BelowThreshold: "Waiting for review",
  LinkQuestioned: "Link in question",
  NoCandidates: "No candidates",
  Failed: "Failed",
};

/** When a row's stored result was found, at which threshold, and what the person can do with it. */
export function SavedResearchLine({
  result,
  matches,
  selected,
  saved,
}: {
  result: VideoMatchResult;
  matches: SavedMatch[];
  selected?: SavedMatch;
  saved: boolean;
}) {
  const reason = saved ? undefined : savedReviewReason(result, matches);
  const noneLeft = matches.length > 0 && matches.every((match) => match.rejected);
  const found = new Date(result.evaluatedAt);
  return (
    <div className="w-full space-y-1 text-xs">
      <p className="flex flex-wrap items-center gap-x-2 gap-y-1 text-muted">
        <span className="rounded border border-border bg-surface px-1.5 py-0.5 font-medium text-secondary">
          {saved ? "Applied" : (OUTCOMES[result.outcome] ?? result.outcome)}
        </span>
        {!saved && selected?.saved?.linked ? (
          <span
            className="rounded border border-border bg-surface px-1.5 py-0.5 font-medium text-secondary"
            title="The video is already linked to this record. Apply all leaves it out."
          >
            Already linked
          </span>
        ) : null}
        <span>
          Found <time dateTime={result.evaluatedAt}>{found.toLocaleString()}</time> by a run that applied at{" "}
          {Math.round(result.threshold * 100)}%
        </span>
      </p>
      {!saved && noneLeft ? (
        <p className="text-secondary">
          No saved candidates remain: you ruled out every match that was saved. Research may have found others that were
          not saved. Search again to look for them.
        </p>
      ) : reason ? (
        <p className="text-secondary">{reason}</p>
      ) : null}
      {selected?.saved?.changes && !saved ? (
        <p role="status" className="text-amber-300">
          The record has changed on the server since Research found it: {selected.saved.changes}. Changes to other
          fields are not known. Apply all leaves this row to you.
        </p>
      ) : null}
    </div>
  );
}
