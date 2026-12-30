import type {
  MatchServerRecord,
  MetadataServerVideoMatch,
  ReviewedResearch,
  VideoMatchResult,
  VideoMatchResultCandidate,
} from "../api/types";
import { effectiveConfidence, isUnlikelyMatch } from "./EntityResearchShared";

/**
 * A candidate read from a stored Research result. Only what a result keeps is known (title, studio, date
 * and the evidence) until its record has been fetched from the server by id.
 */
export interface SavedCandidate {
  runId: string;
  /** The server's full record has been fetched, so there is something to review and apply. */
  loaded: boolean;
  linked: boolean;
  /** When it was last checked, if a later run did not check it again. */
  foundAt?: string;
  /** What the person is reviewing, which is what the import checks the server's record against. */
  reviewed: ReviewedResearch["records"][number];
  /** How the server's record differs from the stored result, once it has been fetched. */
  changes?: string;
}

export type SavedMatch = MetadataServerVideoMatch & { sourceKind: "metadata-server"; saved?: SavedCandidate };

const recordKey = (endpoint: string, id: string) => `${endpoint.trim().replace(/\/+$/, "").toLowerCase()}|${id}`;

const reviewedRecord = (candidate: VideoMatchResultCandidate): SavedCandidate["reviewed"] => ({
  endpoint: candidate.endpoint,
  remoteId: candidate.id,
  title: candidate.title,
  studioName: candidate.studioName,
  date: candidate.date,
});

/** Every other match was ruled out or is unlikely, so what is on the video stands. */
export function onlyLinkedLeft(matches: SavedMatch[]) {
  const left = matchesLeft(matches);
  return (
    left.length < matches.length &&
    left.some((match) => match.saved?.linked) &&
    left.every((match) => match.saved?.linked || isUnlikelyMatch(match))
  );
}

/** The stored match takes the place of the links its run questioned, so it can be applied without a new search. */
export const replacesQuestionedLink = (match?: Pick<SavedMatch, "saved" | "replacesLinks" | "rejected">) =>
  Boolean(match?.saved && !match.rejected && match.replacesLinks?.length);

/**
 * A link of the video is in question. The outcome alone does not say so: a row loaded after the match was
 * ruled out keeps its outcome when the person takes that back.
 */
export const isLinkQuestioned = (result: VideoMatchResult, matches: SavedMatch[]) =>
  result.outcome === "LinkQuestioned" || matches.some(replacesQuestionedLink);

/**
 * Why Apply all leaves the video's stored result alone; undefined when the choice at any threshold is
 * clear. The person can still open the row and decide.
 */
export function savedReviewReason(
  result: VideoMatchResult,
  matches: SavedMatch[],
  selected?: SavedMatch,
): string | undefined {
  if (onlyLinkedLeft(matches)) return undefined;
  if (isLinkQuestioned(result, matches))
    return replacesQuestionedLink(selected)
      ? "Research doubts a link this video already has. Apply this match to replace the link, or keep the link. The old cover, performers, tags and URLs stay unless you adjust them."
      : "Research doubts a link this video already has. Search again to compare both scenes and replace the link.";
  const live = matches.filter((match) => !match.rejected);
  if (live.length === 0) return undefined;
  if (result.records?.length === 0)
    return "Runs found matches that were never compared with each other, or that differ from what is on the video. Compare them before you apply one.";
  // A result from before runs stored their choice is still clear when only one match is plausible.
  if (!result.records)
    return matches.filter((match) => !isUnlikelyMatch(match)).length === 1
      ? undefined
      : "This result does not say which match a run would use. Open a match to review it.";
  const rejected = new Set(matches.filter((m) => m.rejected).map((m) => recordKey(m.endpoint, m.id)));
  if (result.records.some((record) => rejected.has(recordKey(record.endpoint, record.remoteId))))
    return "You ruled out the match Research chose. Open another match to review it.";
  return undefined;
}

/**
 * The candidate that applies at a threshold, as a run would choose it: the first of the best match's
 * records that is sure enough. Below the threshold it is simply the surest one left. When a person ruled
 * out the match at `current`, an unlikely one does not take its place.
 */
export function chooseSavedMatch(
  result: VideoMatchResult,
  matches: SavedMatch[],
  minPercent: number,
  current?: number,
): number {
  const indexOf = (record: MatchServerRecord) =>
    matches.findIndex(
      (match) => !match.rejected && recordKey(match.endpoint, match.id) === recordKey(record.endpoint, record.remoteId),
    );
  if (result.outcome === "Applied" && result.appliedSource && result.appliedRemoteId) {
    const applied = matches.findIndex(
      (m) => recordKey(m.endpoint, m.id) === recordKey(result.appliedSource!, result.appliedRemoteId!),
    );
    if (applied >= 0) return applied;
  }
  const replacesRuledOut = current != null && matches[current]?.rejected;
  for (const record of result.records ?? []) {
    if ((record.confidence ?? 0) < minPercent / 100) continue;
    const index = indexOf(record);
    if (index >= 0 && !(replacesRuledOut && isUnlikelyMatch(matches[index]))) return index;
  }
  let best = 0;
  matches.forEach((match, index) => {
    if ((effectiveConfidence(match) ?? 0) > (effectiveConfidence(matches[best]) ?? 0)) best = index;
  });
  if (replacesRuledOut && (matches[best].rejected || isUnlikelyMatch(matches[best]))) return current;
  return best;
}

/** The stored match a run or a person applied; a scraper's record has none. */
export function appliedMatch(result: VideoMatchResult, matches: SavedMatch[]): SavedMatch | undefined {
  if (!result.appliedSource || !result.appliedRemoteId) return undefined;
  const key = recordKey(result.appliedSource, result.appliedRemoteId);
  return matches.find((match) => recordKey(match.endpoint, match.id) === key);
}

/**
 * The records of the scene the run chose. A run chooses none while it questions a link, but there the matches
 * that replace the link are the one scene it found. Those of another run were not compared with them.
 */
function recordsOfScene(result: VideoMatchResult, matches: SavedMatch[], chosen: SavedMatch): MatchServerRecord[] {
  if (!replacesQuestionedLink(chosen)) return result.records ?? [];
  return matches
    .filter((match) => replacesQuestionedLink(match) && match.saved?.foundAt === chosen.saved?.foundAt)
    .map(({ endpoint, serverName, id, confidence }) => ({ endpoint, serverName, remoteId: id, confidence }));
}

/** The chosen scene's records on other servers that the same threshold lets in. */
function sameSceneOn(result: VideoMatchResult, matches: SavedMatch[], chosen: SavedMatch, minPercent: number) {
  const key = recordKey(chosen.endpoint, chosen.id);
  const records = recordsOfScene(result, matches, chosen);
  if (!records.some((record) => recordKey(record.endpoint, record.remoteId) === key)) return undefined;
  // A match applied by hand below the threshold brings the records that are at least as sure as it is.
  const floor = Math.min(minPercent / 100, chosen.confidence ?? 0);
  const others = records.filter(
    (record) =>
      recordKey(record.endpoint, record.remoteId) !== key &&
      (record.confidence ?? 0) >= floor &&
      // Without its candidate there is no title to check the server's record against, so it stays out.
      matches.some(
        (match) =>
          !match.rejected && recordKey(match.endpoint, match.id) === recordKey(record.endpoint, record.remoteId),
      ),
  );
  return others.length > 0 ? others : undefined;
}

/** Marks every match with the other servers' records that would be linked with it at this threshold. */
export function withSameScene(result: VideoMatchResult, matches: SavedMatch[], minPercent: number): SavedMatch[] {
  return matches.map((match) => ({ ...match, alsoOn: sameSceneOn(result, matches, match, minPercent) }));
}

/** What a Tagger row shows for a stored result, before any server is asked. */
export function savedRowState(result: VideoMatchResult, minPercent: number) {
  const matches = withSameScene(
    result,
    result.candidates.map((candidate) => ({
      endpoint: candidate.endpoint,
      serverName: candidate.sourceName,
      id: candidate.id,
      title: candidate.title,
      studioName: candidate.studioName,
      date: candidate.date,
      confidence: candidate.confidence,
      signals: candidate.signals,
      rejected: candidate.rejected,
      replacesLinks: candidate.replacesLinks,
      performerNames: [],
      tagNames: [],
      urls: [],
      fingerprintAlgorithms: [],
      matchCount: 0,
      fingerprints: [],
      performerCandidates: [],
      tagCandidates: [],
      sourceKind: "metadata-server" as const,
      saved: {
        runId: result.runId,
        loaded: false,
        linked: candidate.linked ?? false,
        foundAt: candidate.foundAt,
        reviewed: reviewedRecord(candidate),
      },
    })),
    minPercent,
  );
  return {
    loading: false,
    savedResult: result,
    results: matches,
    selectedIndex: chooseSavedMatch(result, matches, minPercent),
    saved: result.outcome === "Applied",
    error: result.outcome === "Failed" ? (result.error ?? "Research could not finish this video.") : undefined,
  };
}

/** The matches that nobody ruled out. */
export const matchesLeft = <T extends { rejected?: boolean }>(matches: T[]) =>
  matches.filter((match) => !match.rejected);

const FINGERPRINT_SIGNALS = ["exact-hash", "phash"];

/**
 * What the stored evidence says about fingerprints. A record fetched by its id does not say which of its
 * fingerprints matched, so only the run knows.
 */
export function savedFingerprintNote(match: Pick<SavedMatch, "signals">): string | undefined {
  const signals = match.signals ?? [];
  if (!signals.some((signal) => FINGERPRINT_SIGNALS.includes(signal.key))) return undefined;
  return signals.some((signal) => signal.key === "fingerprint-duration" && signal.weight > 0)
    ? "Fingerprint matches a file about as long as yours"
    : "Fingerprint matches";
}

const quote = (value?: string) => (value?.trim() ? `"${value.trim()}"` : "empty");

/**
 * The stored match with its server's record filled in. The evidence is the run's; a record that no longer
 * has the stored title, studio or date says so. Nothing else is stored, so nothing else can be compared.
 */
export function withServerRecord(match: SavedMatch, record: MetadataServerVideoMatch): SavedMatch {
  const saved = match.saved!;
  const now = { title: record.title, studioName: record.studioName, date: record.date };
  const changes = (
    [
      ["title", saved.reviewed.title, now.title],
      ["studio", saved.reviewed.studioName, now.studioName],
      ["date", saved.reviewed.date, now.date],
    ] as const
  )
    .filter(([, before, after]) => (before ?? "").trim() !== (after ?? "").trim())
    .map(([field, before, after]) => `the ${field} was ${quote(before)} and is now ${quote(after)}`);
  return {
    ...record,
    sourceKind: "metadata-server",
    confidence: match.confidence,
    signals: match.signals,
    rejected: match.rejected,
    alsoOn: match.alsoOn,
    replacesLinks: match.replacesLinks,
    saved: {
      ...saved,
      loaded: true,
      // From here on the person sees the record as it is now, so that is what they review.
      reviewed: { ...saved.reviewed, ...now },
      changes: changes.length > 0 ? changes.join("; ") : undefined,
    },
  };
}

/** What the import checks before it saves: the run, and each record as it was reviewed. */
export function reviewedForImport(match: SavedMatch, matches: SavedMatch[]): ReviewedResearch | undefined {
  if (!match.saved) return undefined;
  const others = (match.alsoOn ?? []).flatMap(
    (record) =>
      matches.find((other) => recordKey(other.endpoint, other.id) === recordKey(record.endpoint, record.remoteId))
        ?.saved?.reviewed ?? [],
  );
  return { runId: match.saved.runId, records: [match.saved.reviewed, ...others] };
}
