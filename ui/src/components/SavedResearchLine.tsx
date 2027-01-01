import type { VideoMatchResult } from "../api/types";
import { formatDateTime } from "../utils/dateFormat";
import { isUnlikelyMatch } from "./EntityResearchShared";
import { isLinkQuestioned, matchesLeft, onlyLinkedLeft, savedReviewReason, type SavedMatch } from "./savedResearch";

const OUTCOMES: Record<string, string> = {
  WouldApply: "Would apply",
  BelowThreshold: "Waiting for review",
  LinkQuestioned: "Link in question",
  NoCandidates: "No candidates",
  Failed: "Failed",
};

function statusLabel(result: VideoMatchResult, matches: SavedMatch[], selected?: SavedMatch) {
  const left = matchesLeft(matches);
  if (matches.length > 0 && left.length === 0) return "All suggestions rejected";
  if (onlyLinkedLeft(matches)) return "Nothing left to review";
  if (left.length < matches.length && left.every(isUnlikelyMatch)) return "Only unlikely matches left";
  if (result.outcome !== "Failed" && isLinkQuestioned(result, matches)) return OUTCOMES.LinkQuestioned;
  if (result.outcome === "BelowThreshold" && selected && !selected.rejected) {
    const confidence = selected.confidence ?? 0;
    if (confidence < result.threshold)
      return `${Math.floor(confidence * 100)}% · needed ${Math.round(result.threshold * 100)}%`;
  }
  return OUTCOMES[result.outcome] ?? result.outcome;
}

/** What a row's stored result is, when it was found and at which threshold, beside the video's title. */
export function SavedResearchStatus({
  result,
  matches,
  selected,
}: {
  result: VideoMatchResult;
  matches: SavedMatch[];
  selected?: SavedMatch;
}) {
  const chip = "rounded border border-border bg-surface px-1.5 py-0.5 font-medium text-secondary";
  return (
    <p className="ml-auto flex min-w-0 flex-wrap items-center justify-end gap-x-2 gap-y-1 text-xs text-muted">
      <span>
        Found <time dateTime={result.evaluatedAt}>{formatDateTime(result.evaluatedAt)}</time> by a run that applied at{" "}
        {Math.round(result.threshold * 100)}%
      </span>
      {selected?.saved?.linked ? (
        <span
          className={chip}
          title="The video is already linked to this record, so it is not applied together with the others."
        >
          Already linked
        </span>
      ) : null}
      <span className={chip}>{statusLabel(result, matches, selected)}</span>
    </p>
  );
}

/** What the person has to know before deciding on a row's stored result; nothing when it speaks for itself. */
export function SavedResearchNotes({
  result,
  matches,
  selected,
}: {
  result: VideoMatchResult;
  matches: SavedMatch[];
  selected?: SavedMatch;
}) {
  const reason = savedReviewReason(result, matches, selected);
  const noneLeft = matches.length > 0 && matches.every((match) => match.rejected);
  // A failed video says so itself; here an earlier result stands although the latest run had trouble.
  const trouble = result.outcome === "Failed" ? undefined : result.error;
  if (!noneLeft && !reason && !trouble && !selected?.saved?.changes) return null;
  return (
    <div className="w-full space-y-1 text-xs">
      {noneLeft ? (
        <p className="text-secondary">
          No saved candidates remain: you ruled out every match that was saved. Research may have found others that were
          not saved. Search again to look for them.
        </p>
      ) : reason ? (
        <p className="text-secondary">{reason}</p>
      ) : null}
      {trouble ? <p className="text-secondary">The latest run had a problem. {trouble}</p> : null}
      {selected?.saved?.changes ? (
        <p role="status" className="text-amber-300">
          The record has changed on the server since Research found it: {selected.saved.changes}. Changes to other
          fields are not known. Only you can apply this one.
        </p>
      ) : null}
    </div>
  );
}
