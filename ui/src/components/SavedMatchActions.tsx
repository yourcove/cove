import { useState } from "react";
import { Link2, Search, Undo2, X } from "lucide-react";
import { matchesLeft, onlyLinkedLeft, type SavedMatch } from "./savedResearch";

/** What a person can do with all of a row's stored matches at once: rule them out, or look further. */
export function SavedMatchActions({
  matches,
  linkQuestioned,
  ruledOut,
  locked,
  onSetRejected,
  onRuledOutChange,
  onSearchAgain,
}: {
  matches: SavedMatch[];
  /** The run doubts a link of the video, so ruling out the other matches settles that the link stays. */
  linkQuestioned: boolean;
  /** The matches that None of these or Keep the link ruled out, which their Undo takes back. */
  ruledOut?: SavedMatch[];
  locked: boolean;
  /** Rejects when the server refuses. */
  onSetRejected: (matches: SavedMatch[], rejected: boolean) => Promise<void>;
  onRuledOutChange: (matches: SavedMatch[] | undefined) => void;
  /** Absent while the row shows its search. */
  onSearchAgain?: () => void;
}) {
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();
  const left = matchesLeft(matches);
  // What the server took, so a request that failed part of the way can be finished or taken back.
  const undoable = matches.filter(
    (match) => match.rejected && ruledOut?.some((other) => other.endpoint === match.endpoint && other.id === match.id),
  );
  const canUndo = undoable.length > 0;
  // One match has its own button, and a link that is on the video is not settled by ruling it out.
  const canRuleOut = left.length > 1 && !left.some((match) => match.saved?.linked);
  const others = left.filter((match) => !match.saved?.linked);
  const canKeepLink = linkQuestioned && others.length > 0 && others.length < left.length && !onlyLinkedLeft(matches);
  const toRuleOut = canKeepLink ? others : left;
  if (!canUndo && !canRuleOut && !canKeepLink && !onSearchAgain && !error) return null;

  const setRejected = async (rejected: boolean) => {
    setBusy(true);
    setError(undefined);
    if (rejected) onRuledOutChange([...undoable, ...toRuleOut]);
    try {
      await onSetRejected(rejected ? toRuleOut : undoable, rejected);
      if (!rejected) onRuledOutChange(undefined);
    } catch (err) {
      setError(err instanceof Error ? err.message : "The change could not be saved.");
    } finally {
      setBusy(false);
    }
  };
  const button =
    "inline-flex items-center gap-1 rounded border border-border bg-surface px-2 py-1 text-xs font-medium text-secondary hover:border-accent/40 hover:text-foreground focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-accent disabled:opacity-50";
  return (
    <div className="flex w-full flex-wrap items-center gap-2">
      {canUndo ? (
        <button type="button" className={button} disabled={busy || locked} onClick={() => void setRejected(false)}>
          <Undo2 className="h-3 w-3" />
          Undo all
        </button>
      ) : null}
      {canRuleOut ? (
        <button
          type="button"
          className={button}
          disabled={busy || locked}
          onClick={() => void setRejected(true)}
          title={`Mark ${left.length === 2 ? "both" : `all ${left.length}`} matches that are left as not this video, the hidden unlikely ones included`}
        >
          <X className="h-3 w-3" />
          None of these ({left.length})
        </button>
      ) : null}
      {canKeepLink ? (
        <button
          type="button"
          className={button}
          disabled={busy || locked}
          onClick={() => void setRejected(true)}
          title={`The video keeps its link. ${
            others.length === 1
              ? "The other match is marked as not this video."
              : `${others.length === 2 ? "Both" : `All ${others.length}`} other matches are marked as not this video, the hidden unlikely ones included.`
          }`}
        >
          <Link2 className="h-3 w-3" />
          Keep the link
        </button>
      ) : null}
      {onSearchAgain ? (
        <button type="button" className={button} disabled={locked} onClick={onSearchAgain}>
          <Search className="h-3 w-3" />
          Search again
        </button>
      ) : null}
      {error ? (
        <span role="alert" className="text-xs text-red-400">
          {error}
        </span>
      ) : null}
    </div>
  );
}
