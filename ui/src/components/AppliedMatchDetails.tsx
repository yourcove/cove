import { ExternalLink, Loader2 } from "lucide-react";
import type { VideoMatchResult } from "../api/types";
import { formatDateTime } from "../utils/dateFormat";
import { EvidenceList, effectiveConfidence } from "./EntityResearchShared";
import { MatchRecord } from "./MatchRecord";
import { metadataServerEntityUrl } from "./MetadataServerLinks";
import type { SavedMatch } from "./savedResearch";

const identity = (match: SavedMatch) => [match.studioName, match.date].filter(Boolean).join(" · ");
const percent = (match: SavedMatch) => `${Math.floor((effectiveConfidence(match) ?? 0) * 100)}% sure`;

/**
 * Why a match that is on the video already was found, to check it afterwards: its evidence, its record and
 * the matches it was chosen over. Nothing here changes the video.
 */
export function AppliedMatchDetails({
  result,
  match,
  matches,
  loading,
  loadFailed,
  onLoad,
}: {
  result: VideoMatchResult;
  /** Absent when a scraper's record was applied. */
  match?: SavedMatch;
  matches: SavedMatch[];
  loading: boolean;
  loadFailed: boolean;
  onLoad: () => void;
}) {
  const others = matches
    .filter((other) => other !== match)
    .sort((a, b) => (effectiveConfidence(b) ?? 0) - (effectiveConfidence(a) ?? 0));
  const heading = "text-xs font-medium text-foreground";
  return (
    <section
      aria-label="Applied match"
      className="grid w-full gap-x-6 gap-y-4 rounded-lg border border-border bg-card px-3 py-3 text-xs text-secondary lg:grid-cols-2"
    >
      <div className="min-w-0 space-y-3">
        {match ? (
          <div>
            <h3 className={heading}>Why it matched</h3>
            <EvidenceList signals={match.signals ?? []} />
          </div>
        ) : null}
        {others.length > 0 ? (
          <div>
            <h3 className={heading}>{match ? "Other matches found" : "Matches found"}</h3>
            <ul className="mt-1 space-y-0.5">
              {others.map((other) => {
                const url = metadataServerEntityUrl(other.endpoint, "scenes", other.id);
                return (
                  <li key={`${other.endpoint}-${other.id}`} className="flex min-w-0 items-baseline gap-1.5">
                    <span className="w-16 shrink-0 tabular-nums text-muted">{percent(other)}</span>
                    {url ? (
                      <a
                        href={url}
                        target="_blank"
                        rel="noopener noreferrer"
                        className="min-w-0 truncate hover:text-accent hover:underline"
                      >
                        {other.title || "Untitled"}
                        <ExternalLink aria-hidden="true" className="ml-1 inline h-3 w-3 text-muted" />{" "}
                        <span className="sr-only">(opens in new tab)</span>
                      </a>
                    ) : (
                      <span className="min-w-0 truncate">{other.title || "Untitled"}</span>
                    )}
                    <span className="min-w-0 truncate text-muted">
                      {[identity(other), other.rejected && "marked not a match"].filter(Boolean).join(" · ")}
                    </span>
                  </li>
                );
              })}
            </ul>
          </div>
        ) : null}
        <p className="text-muted">
          Found <time dateTime={result.evaluatedAt}>{formatDateTime(result.evaluatedAt)}</time> by a run that applied at{" "}
          {Math.round(result.threshold * 100)}%
        </p>
      </div>
      {match ? (
        <div className="min-w-0">
          <h3 className={heading}>The record{match.serverName ? ` on ${match.serverName}` : ""}</h3>
          <p className="mt-1">
            {match.title || "Untitled"}
            {identity(match) ? <span className="text-muted"> · {identity(match)}</span> : null}
          </p>
          {match.saved?.loaded ? (
            <div className="-mx-3">
              <MatchRecord match={match} />
            </div>
          ) : loadFailed && !loading ? (
            <p role="alert" className="mt-1 text-red-400">
              The rest of the record could not be loaded.{" "}
              <button type="button" onClick={onLoad} className="text-accent hover:underline">
                Try again
              </button>
            </p>
          ) : (
            <p className="mt-1 flex items-center gap-1.5 text-muted">
              <Loader2 className="h-3.5 w-3.5 animate-spin" /> Loading the rest of the record…
            </p>
          )}
        </div>
      ) : null}
    </section>
  );
}
