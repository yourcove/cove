import {
  createContext,
  useCallback,
  useContext,
  useEffect,
  useLayoutEffect,
  useMemo,
  useState,
  useRef,
  type RefObject,
} from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { videos, scrapeAttempts, studios, system, tags } from "../api/client";
import type {
  ApplyVideoScrapeAttemptRequest,
  Video,
  MetadataServer,
  MetadataServerEntityCandidate,
  MetadataServerVideoMatch,
  MetadataServerVideoImportRequest,
  ResolveScrapeRelationsRequest,
  ResolveScrapeRelationsResult,
  ScrapeAttempt,
  ScraperSummary,
  ScrapeCollectionItemSelection,
  VideoCoverComparison,
  VideoMatchResult,
} from "../api/types";
import { useAppConfig, useOptionalAppConfig } from "../state/AppConfigContext";
import { getApiValidationFailureDetail } from "../utils/requestFailure";
import { createRelationLookupBatcher } from "../utils/relationLookupBatcher";
import { formatDuration, getResolutionLabel } from "./shared";
import {
  loadIdentifyPreferences,
  mergeSourceOrder,
  metadataServerSourceEndpoint,
  metadataServerSources,
  saveIdentifyPreferences,
  type IdentifySource,
} from "./identifyPreferences";
import { SourceOrderList } from "./SourceOrderList";
import { createNestedRouteLinkProps } from "./cardNavigation";
import {
  buildFragmentDraft,
  findDefaultKind,
  getVideoNameSearchInput,
  supportsScrapeKind,
  type CollectionMode,
  type InputKind,
} from "./videoScrapeUtils";
import {
  buildMatchInfo,
  buildRelationSelectionPayload,
  relationKey,
  type ScrapeRelationActionMap,
} from "./ScrapeRelationChoices";
import { invalidateVideoMetadataQueries } from "./videoMetadataQueryInvalidation";
import { MetadataDiff, scalarStatus, summarizeDiff, type DiffSelection } from "./MetadataDiff";
import { formatDate } from "../utils/dateFormat";
import { AppliedMatchDetails } from "./AppliedMatchDetails";
import { AppliedResearchLine } from "./AppliedResearchLine";
import { ChangeSummaryLine, isFoldedField, MetadataDiffSummary } from "./MetadataDiffSummary";
import { useCustomFieldDefinitions } from "../hooks/useCustomFieldDefinitions";
import {
  EditAnotherField,
  editableCustomFields,
  fieldEditsRequest,
  hasFieldEdit,
  invalidEditMessages,
  withCustomFieldEdit,
  withFieldEdit,
  type TaggerFieldEditing,
  type TaggerFieldEdits,
} from "./TaggerFieldEdits";
import { FieldsToBringInList } from "./FieldsToBringInList";
import { saveFieldsToBringIn, useFieldsToBringIn, type FieldsToBringIn } from "./fieldsToBringIn";
import { ReviewCoverPanel } from "./ReviewCoverPanel";
import { metadataServerEntityUrl, metadataServerLabel } from "./MetadataServerLinks";
import {
  applyTaggerSelectionChange,
  buildTaggerReview,
  isHandEdited,
  type TaggerRelationshipEdits,
  type TaggerRelationshipKey,
  type TaggerReviewInput,
} from "./VideoTaggerReview";
import {
  ALL_METADATA_SERVERS,
  ConfidenceBadge,
  UNLIKELY_MATCH_PERCENT,
  confidenceTone,
  effectiveConfidence,
  hiddenBelowConfidence,
  isUnlikelyMatch,
  preferredServerEndpoints,
} from "./EntityResearchShared";
import {
  DEFAULT_TAGGER_DENYLIST,
  RemoteRefreshButtons,
  TaggerSettingsPanel,
  TaggerToolbar,
  cleanTaggerQueryString,
  type TaggerQueryMode,
  DismissibleMenu,
  LookupAnnouncementRegion,
  LookupFailureLine,
  refetchAnsweredLookupOnFocus,
  useLookupAnsweredSinceSearch,
  lookupWaitingNote,
} from "./TaggerShared";
import {
  Search,
  Loader2,
  Check,
  X,
  EyeOff,
  AlertCircle,
  Fingerprint,
  Upload,
  CloudUpload,
  MoreHorizontal,
  ChevronDown,
  ExternalLink,
} from "lucide-react";
import { useMetadataServerDraftSubmit } from "../hooks/useMetadataServerDraftSubmit";
import { toggleOptionsFromEvent, withOrderedToggle, type MultiSelectToggleOptions } from "../hooks/useMultiSelect";
import {
  PERFORMER_GENDER_OPTIONS,
  buildAllowedGenderKeys,
  isGenderOptionChecked,
  isPerformerGenderAllowed,
  toggleGenderOption,
} from "../utils/performerGenders";
import { VideoPreviewThumbnail } from "./VideoPreviewThumbnail";
import type { EntityMediaFit } from "./EntityMedia";
import { LoadedImage } from "./LoadedImage";
import { MatchRecord } from "./MatchRecord";
import { SavedMatchActions } from "./SavedMatchActions";
import { SavedResearchNotes, SavedResearchStatus } from "./SavedResearchLine";
import {
  chooseSavedMatch,
  isLinkQuestioned,
  savedFingerprintNote,
  reviewedForImport,
  onlyLinkedLeft,
  replacesQuestionedLink,
  savedReviewReason,
  savedRowState,
  withSameScene,
  withServerRecord,
  type SavedCandidate,
  type SavedMatch,
  appliedMatch,
} from "./savedResearch";
import { flushSync } from "react-dom";

interface VideoTaggerProps {
  videos: Video[];
  onNavigate?: (videoId: number) => void;
  selectedIds?: Set<number>;
  selecting?: boolean;
  onSelect?: (videoId: number, options?: MultiSelectToggleOptions) => void;
  mode?: "bulk" | "detail";
  // Identifies the list the videos came from (page, sort, search and filters); a new value is a new
  // list, which starts again with unmatched videos shown.
  resetKey?: string;
  /**
   * The stored Research results to start the rows from, instead of searching. Read when the list is
   * mounted: results that come in later must not change a row someone is reviewing.
   */
  savedResults?: VideoMatchResult[];
}

interface TaggerConfig {
  selectedEndpoint: string;
  /** The fields that start ticked on every match; shared with Research, so not saved with the rest. */
  fields: FieldsToBringIn;
  onlyExistingTags: boolean;
  onlyExistingPerformers: boolean;
  onlyExistingStudio: boolean;
  markOrganized: boolean;
  queryMode: TaggerQueryMode;
  defaultScraperInputKind: InputKind | "auto";
  denylist: string[];
  performerGenders: string[];
  /** The keys of the video custom fields that every match has an input for. */
  customFields: string[];
  // Stamped on every save so a one-time upgrade of the stored settings runs once and never undoes a
  // choice the user made afterwards.
  configVersion: number;
}

type SavedTaggerConfig = Omit<TaggerConfig, "fields">;

const TAGGER_CONFIG_VERSION = 2;

// Drops the performers whose gender the settings exclude, from both the candidates and the plain name
// list the collection modes and summaries read, so nothing downstream can reintroduce them.
function filterMatchPerformersByGender<T extends MetadataServerVideoMatch>(match: T, allowed: Set<string> | null): T {
  if (allowed == null) return match;
  // A match with no candidates falls back to bare names, which state no gender; the "Unknown" rule
  // decides all of them together, exactly as it would for the candidates the fallback stands in for.
  if (match.performerCandidates.length === 0) {
    return isPerformerGenderAllowed(undefined, allowed) ? match : { ...match, performerNames: [] };
  }
  const kept = match.performerCandidates.filter((candidate) => isPerformerGenderAllowed(candidate.gender, allowed));
  if (kept.length === match.performerCandidates.length) return match;
  // A name is dropped only when a surviving candidate no longer claims it, so two performers sharing a
  // name cannot take each other's entry off the list. A name no candidate claims at all states no
  // gender, so the "Unknown" rule decides it, the same rule the candidate-less match above uses.
  const nameKey = (name: string) => name.trim().toLowerCase();
  const keptNames = new Set(kept.map((candidate) => nameKey(candidate.name)));
  const claimedNames = new Set(match.performerCandidates.map((candidate) => nameKey(candidate.name)));
  const keepUnclaimed = isPerformerGenderAllowed(undefined, allowed);
  return {
    ...match,
    performerCandidates: kept,
    performerNames: match.performerNames.filter((name) =>
      claimedNames.has(nameKey(name)) ? keptNames.has(nameKey(name)) : keepUnclaimed,
    ),
  };
}

// The gender list predates the "Unknown" option, and the setting did nothing at all back then, so no
// saved config records a choice about it. Add it once, on the upgrade, rather than reading its absence
// as a decision to hide every performer whose gender the metadata server does not state. The gate is a
// floor, not an equality: a later version bump must not run this migration a second time.
const PERFORMER_GENDERS_MIGRATION_VERSION = 2;

function upgradeSavedPerformerGenders(saved: Partial<TaggerConfig>) {
  const genders = saved.performerGenders;
  if (!genders) return [...PERFORMER_GENDER_OPTIONS];
  if ((saved.configVersion ?? 0) >= PERFORMER_GENDERS_MIGRATION_VERSION) return genders;
  // Every gender unchecked was as inert as every gender checked while the setting did nothing, and the
  // user saw every performer either way; adding "Unknown" to an empty list would invent a filter that
  // hides all of them but the gender-less ones.
  if (genders.length === 0) return [...PERFORMER_GENDER_OPTIONS];
  return isGenderOptionChecked(genders, "Unknown") ? genders : [...genders, "Unknown"];
}

/**
 * What result rows need to show and act on a match's confidence. A context, because the rows sit
 * several components below the list that owns the results.
 */
interface MatchConfidenceContextValue {
  /** 0 to 1: the confidence at which Apply all applies a row. */
  minConfidence: number;
  /** Records, or takes back, that a candidate is not this video. Rejects when the server refuses. */
  setRejected: (videoId: number, results: MetadataServerVideoMatch[], rejected: boolean) => Promise<void>;
}
const MatchConfidenceContext = createContext<MatchConfidenceContextValue | null>(null);

type SearchStateUpdate =
  | Partial<VideoSearchState>
  | ((state: VideoSearchState | undefined) => Partial<VideoSearchState>);

interface OpenedMatches {
  /** The match of a row that was already applied, which is folded into the row's first line. */
  applied?: boolean;
  others?: boolean;
  unlikely?: boolean;
  /** The search of a row that has stored matches to show instead. */
  search?: boolean;
}

interface VideoSearchState {
  loading: boolean;
  results?: UnifiedVideoMatch[];
  error?: string;
  warning?: string;
  /** Servers the search could not ask, so an incomplete result is not read as a complete one. */
  searchWarning?: string;
  selectedIndex?: number;
  /** When the row last started a search: a library lookup answered before then is asked again. */
  searchedAt?: number;
  saved?: boolean;
  /** The stored Research result the row shows; gone once the row has searched. */
  savedResult?: VideoMatchResult;
  /** The stored matches, by `matchKey`, whose records are being fetched. */
  loadingRecords?: string[];
  /** Why a stored match's record could not be fetched, by `matchKey`. It is not asked for again without a click. */
  failedRecords?: Record<string, string>;
  /** Which of the row's folded matches the person opened. */
  opened?: OpenedMatches;
  /** How many changes to what is ruled out are being saved. Apply all leaves the row alone until then. */
  rejecting?: number;
  /** The stored matches that None of these or Keep the link ruled out together. */
  ruledOut?: SavedMatch[];
  /** The person chose the row's match, so the Apply all threshold no longer chooses it. */
  picked?: boolean;
  excludedPerformers?: Set<string>;
  excludedTags?: Set<string>;
  forceIncludedPerformers?: Set<string>;
  forceIncludedTags?: Set<string>;
  // The key of the scraped studio the person chose to create with "+ Create".
  createdStudio?: string;
  // A library studio the person linked the scraped one to for this video alone, by the scraped name's key.
  linkedStudio?: LinkedStudio;
  // Library performers the person linked scraped ones to, by performer choice key. The apply uses each and
  // links it to the server, so the server's later matches find it.
  linkedPerformers?: Record<string, LinkedPerformer>;
  fieldStrategies?: Record<string, VideoFieldStrategy>;
  collectionModes?: Record<string, CollectionMode>;
  // Hand edits made in the review beside the scrape, as the edit form would make them.
  tagEdits?: TaggerRelationshipEdits;
  performerEdits?: TaggerRelationshipEdits;
  // Single values the person typed. They are about the video rather than one match, so choosing another
  // match or searching again keeps them; an apply saves them and ends them.
  fieldEdits?: TaggerFieldEdits;
}

/** What one Apply all did, in enough detail that every row it covered is accounted for. */
interface ApplyAllOutcome {
  saved: number;
  skipped: number;
  /** Rows a cancellation stopped before they were started, and which are still unsaved. */
  notAttempted: number;
  reasons: string[];
  failureCount: number;
  cancelled: boolean;
}

/** Which rows one Apply all covered and how far it got, before any of them were resolved. */
interface ApplyAllRun {
  targetIds: number[];
  /** Rows an import was actually sent for. */
  startedIds: number[];
  /** Rows whose result went away between the click and their turn, so nothing was sent for them. */
  skippedIds: number[];
  cancelled: boolean;
}

/**
 * Reads a finished run against current row state, so the notice describes the situation now rather
 * than when the batch ended. A row put right afterwards stops counting as a failure, and once
 * nothing is left outstanding there is nothing to show.
 */
function summariseApplyAllRun(
  run: ApplyAllRun | null,
  states: Record<number, VideoSearchState | undefined>,
): ApplyAllOutcome | null {
  if (!run) return null;
  const isSaved = (videoId: number) => states[videoId]?.saved === true;
  const saved = run.startedIds.filter(isSaved).length;
  // The row owns the reason; reading it back keeps one account of why an import failed.
  const reasons = run.startedIds
    .filter((videoId) => !isSaved(videoId))
    .map((videoId) => states[videoId]?.error)
    .filter((reason): reason is string => Boolean(reason));
  const skipped = run.skippedIds.filter((videoId) => !isSaved(videoId)).length;
  const notAttempted = run.targetIds.filter(
    (videoId) => !run.startedIds.includes(videoId) && !run.skippedIds.includes(videoId) && !isSaved(videoId),
  ).length;
  if (reasons.length === 0 && skipped === 0 && notAttempted === 0) return null;
  return { saved, skipped, notAttempted, reasons, failureCount: reasons.length, cancelled: run.cancelled };
}

/** How many distinct reasons the batch notice names before it summarises the rest. */
const APPLY_ALL_REASON_LIMIT = 3;

/**
 * One sentence for what an Apply all did. Every row the batch covered lands in exactly one count, so
 * the arithmetic always adds up to what the user asked for. Reasons are capped because a conflict
 * names the entity it collided with, so a large batch can fail for as many distinct reasons as rows.
 */
function describeApplyAllOutcome(outcome: ApplyAllOutcome): string {
  const parts = [`Applied ${outcome.saved}`];
  if (outcome.failureCount > 0) parts.push(`failed ${outcome.failureCount}`);
  if (outcome.skipped > 0) parts.push(`skipped ${outcome.skipped}`);
  if (outcome.notAttempted > 0) parts.push(`not attempted ${outcome.notAttempted}`);
  const counts = `${outcome.cancelled ? "Cancelled. " : ""}${parts.join(", ")}.`;

  const distinct = [...new Set(outcome.reasons)];
  if (distinct.length === 0) return counts;
  const named = distinct.slice(0, APPLY_ALL_REASON_LIMIT).map(endWithStop).join(" ");
  const remaining = distinct.length - APPLY_ALL_REASON_LIMIT;
  return remaining > 0
    ? `${counts} ${named} And ${remaining} other reason${remaining === 1 ? "" : "s"}.`
    : `${counts} ${named}`;
}

/** Server messages are not guaranteed to be punctuated, and these are joined into a sentence. */
function endWithStop(text: string): string {
  return /[.!?]$/.test(text.trim()) ? text.trim() : `${text.trim()}.`;
}

/**
 * A tagger precondition that stopped a request being sent. These already read as an explanation, so
 * they are shown as written; everything else is a transport or server failure, which the shared
 * formatter words better than its raw message does.
 */
class TaggerPreconditionError extends Error {}

/** Where a row's library lookup stands: the tags, performers, studio and Apply wait for "ready". */
type RelationLookupState = "ready" | "waiting" | "failed";
const relationLookupQueryKey = (names: ResolveScrapeRelationsRequest) => ["tagger-resolve-relations", names];

const LOOKUP_FAILED = "The library check failed, so nothing was applied. Retry it on this row.";
const LOOKUP_NOT_ANSWERED = "The library check has not answered yet.";

/**
 * An apply that stopped while it waited for its lookup (Apply all cancelled, a new search, the row gone),
 * so nothing was sent.
 */
class TaggerApplyCancelled extends Error {}

/**
 * A row's apply as Apply all drives it; the signal is the batch's, so Cancel reaches a waiting row.
 * `lookupSettled` waits, without asking again, until the row's lookup has answered or failed, so Apply
 * all can hold a row back without giving it one of its few concurrent slots; it resolves true when the
 * lookup failed while it waited. `apply` then sends the row; a lookup that failed while Apply all waited for it is not
 * asked again, only one that had already failed before (see `useLookupWaiters`).
 */
interface RowApply {
  lookupSettled: (signal: AbortSignal) => Promise<boolean>;
  apply: (signal: AbortSignal, retryFailedLookup: boolean) => Promise<unknown>;
}

/**
 * Lets an apply started while the row's lookup is out wait for it. The promise resolves once the lookup
 * has answered for these names and rejects when it fails, so Apply all neither sends a guess nor hangs on
 * a row; a lookup that had already failed is asked once more first. When the batch is cancelled, the
 * names change (a new search) or the row goes away, it rejects as cancelled: nothing was sent, and the
 * row is left as it is now rather than marked with a reason about a search it no longer shows.
 *
 * Layout effects, so the state is settled before anything awaiting it resumes, and the apply it resumes
 * into (kept in a ref the same way) is the one built from the answer.
 */
function useLookupWaiters(state: RelationLookupState, names: unknown, retry: () => void) {
  const stateRef = useRef(state);
  const retryRef = useRef(retry);
  const waiters = useRef(
    new Set<{ resolve: (failedWhileWaiting: boolean) => void; reject: (error: Error) => void; settledOnly: boolean }>(),
  );
  useLayoutEffect(() => {
    stateRef.current = state;
    retryRef.current = retry;
  });
  useLayoutEffect(() => {
    const pending = waiters.current;
    return () => {
      for (const waiter of pending) waiter.reject(new TaggerApplyCancelled());
      pending.clear();
    };
  }, [names]);
  useLayoutEffect(() => {
    if (state === "waiting") return;
    for (const waiter of waiters.current)
      if (state === "ready" || waiter.settledOnly) waiter.resolve(state === "failed");
      else waiter.reject(new TaggerPreconditionError(LOOKUP_FAILED));
    waiters.current.clear();
  }, [state]);
  // Resolves true when the lookup failed while this waited for it, false when it answered, or had already
  // answered or failed before.
  const wait = useCallback(
    (signal: AbortSignal | undefined, settledOnly: boolean, retryFailed: boolean) =>
      new Promise<boolean>((resolve, reject) => {
        if (signal?.aborted) return reject(new TaggerApplyCancelled());
        if (stateRef.current === "ready" || (settledOnly && stateRef.current === "failed")) return resolve(false);
        if (stateRef.current === "failed" && !retryFailed) return reject(new TaggerPreconditionError(LOOKUP_FAILED));
        const onAbort = () => waiter.reject(new TaggerApplyCancelled());
        const waiter = {
          settledOnly,
          resolve: (failedWhileWaiting: boolean) => {
            signal?.removeEventListener("abort", onAbort);
            waiters.current.delete(waiter);
            resolve(failedWhileWaiting);
          },
          reject: (error: Error) => {
            signal?.removeEventListener("abort", onAbort);
            waiters.current.delete(waiter);
            reject(error);
          },
        };
        signal?.addEventListener("abort", onAbort);
        waiters.current.add(waiter);
        if (stateRef.current === "failed") retryRef.current();
      }),
    [],
  );
  return {
    waitForLookup: useCallback((signal?: AbortSignal, retryFailed = true) => wait(signal, false, retryFailed), [wait]),
    /**
     * Resolves once the lookup has answered or failed, without asking a failed one again; true when it
     * failed while this waited.
     */
    lookupSettled: useCallback((signal?: AbortSignal) => wait(signal, true, false), [wait]),
  };
}

/**
 * Why an attempt failed, in the most specific wording available. Only this component's own
 * preconditions bypass the shared formatter: routing timeouts, dropped connections and API errors
 * through it is what keeps "API request timed out after 120000 ms" off the screen.
 */
function taggerFailureReason(err: unknown): string {
  if (err instanceof TaggerPreconditionError && err.message.trim()) return err.message;
  return getApiValidationFailureDetail(err);
}

type VideoFieldStrategy = "ignore" | "merge" | "overwrite";

type TaggerSource =
  | { kind: "metadata-server"; value: string; label: string; endpoint: string }
  | { kind: "scraper"; value: string; label: string; scraper: ScraperSummary };

interface UnifiedVideoMatch extends MetadataServerVideoMatch {
  /** Set for a match that comes from a stored Research result. */
  saved?: SavedCandidate;
  sourceKind: "metadata-server" | "scraper";
  scrapeAttemptId?: string;
  selectedCandidateIndex?: number;
  rawResult?: Record<string, unknown>;
}

const sourceValue = (kind: "metadata-server" | "scraper", id: string) => `${kind}:${id}`;

function normalizeEndpoint(endpoint?: string | null): string {
  return (endpoint ?? "").trim().replace(/\/+$/, "").toLowerCase();
}

function resolveSource(value: string, sources: TaggerSource[]): TaggerSource | undefined {
  return (
    sources.find((source) => source.value === value) ??
    sources.find((source) => source.kind === "metadata-server" && source.endpoint === value) ??
    sources[0]
  );
}

// YAML scrapers emit relationship fields (Tags, Performers, Studio) as `{ Name, URL }` objects, and
// Studio as a one-item list of them. Extension scrapers emit plain strings. Both shapes must resolve
// to names here, otherwise the tagger silently skips the relation.
function asRelationName(value: Record<string, unknown>): string | undefined {
  for (const key of ["Name", "name", "Title", "title"]) {
    const candidate = value[key];
    if (typeof candidate === "string" && candidate.trim()) return candidate.trim();
  }
  return undefined;
}

function asString(value: unknown): string | undefined {
  if (typeof value === "string") return value.trim() || undefined;
  if (typeof value === "number" || typeof value === "boolean") return String(value);
  if (Array.isArray(value)) return value.length > 0 ? asString(value[0]) : undefined;
  if (value && typeof value === "object") return asRelationName(value as Record<string, unknown>);
  return undefined;
}

function asStringList(value: unknown): string[] {
  if (Array.isArray(value)) {
    return value.flatMap(asStringList).filter(Boolean);
  }
  if (value && typeof value === "object") {
    const name = asRelationName(value as Record<string, unknown>);
    return name ? [name] : [];
  }
  const text = asString(value);
  if (!text) return [];
  return text
    .split(",")
    .map((item) => item.trim())
    .filter(Boolean);
}

function dedupeIgnoringCase(values: string[]) {
  return values.filter(
    (value, index, items) => items.findIndex((candidate) => candidate.toLowerCase() === value.toLowerCase()) === index,
  );
}

function pickString(result: Record<string, unknown>, ...keys: string[]) {
  const entries = Object.entries(result);
  for (const key of keys) {
    const entry = entries.find(([entryKey]) => entryKey.toLowerCase() === key.toLowerCase());
    if (!entry) continue;
    const value = asString(entry[1]);
    if (value) return value;
  }
  return undefined;
}

function pickStringList(result: Record<string, unknown>, ...keys: string[]) {
  const entries = Object.entries(result);
  for (const key of keys) {
    const entry = entries.find(([entryKey]) => entryKey.toLowerCase() === key.toLowerCase());
    if (!entry) continue;
    const values = asStringList(entry[1]);
    if (values.length > 0) return [...new Set(values)];
  }
  return [];
}

function parseAttemptResults(attempt: ScrapeAttempt): Record<string, unknown>[] {
  try {
    if (attempt.candidateResultsJson) {
      const candidates = JSON.parse(attempt.candidateResultsJson);
      if (Array.isArray(candidates))
        return candidates.filter(
          (item): item is Record<string, unknown> => item && typeof item === "object" && !Array.isArray(item),
        );
    }
    if (attempt.resultJson) {
      const result = JSON.parse(attempt.resultJson);
      if (result && typeof result === "object" && !Array.isArray(result)) return [result as Record<string, unknown>];
    }
  } catch {
    return [];
  }
  return [];
}

function toCandidates(names: string[]) {
  // existsLocally is a placeholder here; scraper results don't know local state at parse time. The
  // row enriches it from the backend resolve-relations matcher (see the resolvedRelations query).
  return names.map((name) => ({ remoteId: name, name, existsLocally: false }));
}

interface PerformerChoice {
  key: string;
  label: string;
  candidate: MetadataServerEntityCandidate;
}

function formatPerformerIdentity(name: string, disambiguation?: string | null) {
  const normalizedDisambiguation = disambiguation?.trim();
  return normalizedDisambiguation ? `${name} (${normalizedDisambiguation})` : name;
}

function performerChoiceKey(candidate: MetadataServerEntityCandidate) {
  return `remote-performer:${candidate.remoteId}`;
}

function getPerformerChoices(result: MetadataServerVideoMatch): PerformerChoice[] {
  const candidates: MetadataServerEntityCandidate[] =
    result.performerCandidates.length > 0
      ? result.performerCandidates
      : result.performerNames.map((name) => ({ remoteId: name, name, existsLocally: false }));
  return candidates.map((candidate) => ({
    key: performerChoiceKey(candidate),
    label: formatPerformerIdentity(candidate.name, candidate.disambiguation),
    candidate,
  }));
}

function getCurrentPerformerChoiceKeys(video: Video, choices: PerformerChoice[]) {
  const linkedIds = new Set(video.performers.map((performer) => performer.id));
  return choices
    .filter((choice) => {
      if (choice.candidate.localId != null) return linkedIds.has(choice.candidate.localId);
      const candidateIdentity = relationKey(
        formatPerformerIdentity(choice.candidate.name, choice.candidate.disambiguation),
      );
      return video.performers.some(
        (performer) =>
          relationKey(formatPerformerIdentity(performer.name, performer.disambiguation)) === candidateIdentity,
      );
    })
    .map((choice) => choice.key);
}

function toScraperVideoMatch(
  attempt: ScrapeAttempt,
  result: Record<string, unknown>,
  index: number,
  scraper: ScraperSummary,
): UnifiedVideoMatch {
  const title = pickString(result, "Title", "Name");
  const imageUrl = pickString(result, "Image", "ImageUrl", "ImageURL");
  const performerNames = dedupeIgnoringCase(pickStringList(result, "Performers", "Performer", "PerformerNames"));
  const tagNames = dedupeIgnoringCase(pickStringList(result, "Tags", "Tag", "TagNames"));
  const studioName = pickString(result, "Studio", "StudioName");
  return {
    sourceKind: "scraper",
    scrapeAttemptId: attempt.id,
    selectedCandidateIndex: index,
    rawResult: result,
    endpoint: scraper.id,
    serverName: scraper.name,
    id: `${attempt.id}:${index}`,
    title,
    code: pickString(result, "Code"),
    date: pickString(result, "Date", "ReleaseDate"),
    director: pickString(result, "Director"),
    details: pickString(result, "Details", "Description", "Synopsis"),
    studioName,
    imageUrl,
    duration: undefined,
    performerNames,
    tagNames,
    urls: pickStringList(result, "URLs", "Url", "URL"),
    fingerprintAlgorithms: [],
    matchCount: 0,
    fingerprints: [],
    studioCandidate: studioName ? { remoteId: studioName, name: studioName, existsLocally: false } : undefined,
    performerCandidates: toCandidates(performerNames),
    tagCandidates: toCandidates(tagNames),
  };
}

/** The match's own page at its source: the provider's scene page, or the first web page among the URLs a scraper returned. */
function remoteMatchUrl(result: UnifiedVideoMatch): string | null {
  if (result.sourceKind === "metadata-server") return metadataServerEntityUrl(result.endpoint, "scenes", result.id);
  for (const url of result.urls) {
    try {
      // The parsed form, not the raw string: a browser reads `http:/path` against this page's origin,
      // where the parser reads it as an absolute URL to another host.
      const parsed = new URL(url);
      if (parsed.protocol === "http:" || parsed.protocol === "https:") return parsed.href;
    } catch {
      // Not an absolute URL; try the next one.
    }
  }
  return null;
}

function getVideoTagNames(video: Video) {
  return video.tags.map((tag) => tag.name).filter(Boolean);
}

function normalizeDecisionValue(value?: string | null) {
  return value?.trim() ?? "";
}

function buildDefaultVideoFieldStrategies(
  video: Video,
  result: UnifiedVideoMatch,
  taggerConfig: TaggerConfig,
): Record<string, VideoFieldStrategy> {
  const fields = [
    { key: "title", current: video.title, scraped: result.title },
    { key: "code", current: video.code, scraped: result.code },
    { key: "details", current: video.details, scraped: result.details },
    { key: "director", current: video.director, scraped: result.director },
    { key: "date", current: video.date, scraped: result.date },
    { key: "productionDate", current: video.productionDate, scraped: result.productionDate },
  ] as const;
  const strategies: Record<string, VideoFieldStrategy> = {};
  for (const field of fields) {
    // Said outright even when this source has no value, or the same scene on another server would fill it.
    if (!taggerConfig.fields[field.key]) strategies[field.key] = "ignore";
    if (!field.scraped || !taggerConfig.fields[field.key]) continue;
    const current = normalizeDecisionValue(field.current);
    // A value the person typed by hand is kept unless they choose otherwise; anything else gives way.
    strategies[field.key] =
      current === normalizeDecisionValue(field.scraped) || (current && isHandEdited(video, field.key))
        ? "ignore"
        : "overwrite";
  }
  return strategies;
}

function getVideoFieldStrategies(
  video: Video,
  result: UnifiedVideoMatch,
  state: VideoSearchState | undefined,
  taggerConfig: TaggerConfig,
) {
  return { ...buildDefaultVideoFieldStrategies(video, result, taggerConfig), ...state?.fieldStrategies };
}

// Default cover decision: an auto-generated frame cover (no explicit imagePath) is treated as "not set",
// so it defaults to Replace; an explicitly set cover, or an unticked Cover in the settings, defaults to Keep.
// A match that replaces a questioned link is another scene, so the cover that is set is not this one's.
function defaultVideoImageStrategy(
  video: Video,
  result: UnifiedVideoMatch,
  taggerConfig: TaggerConfig,
): VideoFieldStrategy {
  if (!taggerConfig.fields.image) return "ignore";
  return video.imagePath && !replacesQuestionedLink(result) ? "ignore" : "overwrite";
}

// Whether the scraped cover should replace the video's current cover. The per-result "image" decision
// (when the user toggled it) wins; otherwise the explicit-cover default applies.
function getVideoImageReplace(
  video: Video,
  result: UnifiedVideoMatch,
  state: VideoSearchState | undefined,
  taggerConfig: TaggerConfig,
) {
  return (
    (getVideoFieldStrategies(video, result, state, taggerConfig).image ??
      defaultVideoImageStrategy(video, result, taggerConfig)) === "overwrite"
  );
}

/**
 * How the selected result's cover compares with the one the video already carries. Only the server
 * can answer it: it alone reads both images' pixels and their real sizes, where the browser sees two
 * unrelated URLs and a delivery-resized copy of its own cover.
 *
 * Asked only for a cover the person actually set; an auto-generated frame is replaceable anyway, and
 * will not resemble a studio's artwork.
 */
function useCoverComparison(video: Video, imageUrl?: string | null): VideoCoverComparison | undefined {
  const enabled = !!imageUrl && !!video.imagePath;
  const { data } = useQuery({
    queryKey: ["video-cover-comparison", video.id, imageUrl],
    queryFn: () => videos.compareCover(video.id, imageUrl ?? ""),
    enabled,
    // The comparison downloads the candidate cover, so it is kept for as long as the visit lasts.
    staleTime: 30 * 60 * 1000,
    retry: false,
  });
  return enabled ? data : undefined;
}

/** The suggestion an "upgrade" verdict is worth making, as the cover panel's sentence. */
function coverComparisonNote(comparison?: VideoCoverComparison) {
  if (comparison?.verdict !== "upgrade" || !comparison.current || !comparison.candidate) return undefined;
  const size = (image: { width: number; height: number }) => `${image.width}×${image.height}`;
  return `same cover, larger here (${size(comparison.candidate)} vs ${size(comparison.current)})`;
}

function buildDefaultVideoCollectionModes(
  video: Video,
  result: UnifiedVideoMatch,
  taggerConfig: TaggerConfig,
): Record<string, CollectionMode> {
  // What a questioned link put on the video is another scene's. Tags stay, as the person may have added some.
  const incoming = replacesQuestionedLink(result) ? "replace" : "merge";
  return {
    urls: taggerConfig.fields.urls && result.urls.length > 0 ? incoming : "skip",
    tags: taggerConfig.fields.tags && result.tagNames.length > 0 ? "merge" : "skip",
    performers: taggerConfig.fields.performers && result.performerNames.length > 0 ? incoming : "skip",
    // A studio the person set is kept unless they choose otherwise, as the single-value fields are.
    studio: taggerConfig.fields.studio && result.studioName && !isHandEdited(video, "studio") ? "replace" : "skip",
  };
}

/**
 * A metadata server's studio its search did not find, which the lookup now finds (one created since, by
 * another row say, or an alias added since). The import finds a studio by remote id, name or alias, as
 * the lookup does, so the studio will be set.
 */
function studioFoundSinceSearch(
  candidate: UnifiedVideoMatch["studioCandidate"],
  studioMatchInfo: Record<string, string> | undefined,
): UnifiedVideoMatch["studioCandidate"] {
  if (!candidate || candidate.existsLocally) return candidate;
  const matched = studioMatchInfo?.[relationKey(candidate.name)];
  return matched ? { ...candidate, existsLocally: true, localName: matched } : candidate;
}

interface LinkedStudio {
  key: string;
  id: number;
  name: string;
}

/** The studio linked for this video, when it is this result's; a later search naming another studio has none. */
function linkedStudioFor(result: Pick<UnifiedVideoMatch, "studioName">, linked: LinkedStudio | undefined) {
  return result.studioName && linked?.key === relationKey(result.studioName) ? linked : undefined;
}

/** A studio linked for this video is the one the video gets, as if the library had matched it. */
function withLinkedStudio(
  result: UnifiedVideoMatch,
  candidate: UnifiedVideoMatch["studioCandidate"],
  linked: LinkedStudio | undefined,
): UnifiedVideoMatch["studioCandidate"] {
  const studio = linkedStudioFor(result, linked);
  return candidate && studio
    ? { ...candidate, existsLocally: true, localId: studio.id, localName: studio.name }
    : candidate;
}

interface LinkedPerformer {
  id: number;
  /** The library performer as it reads, disambiguation included. */
  label: string;
}

/**
 * A metadata server's performers the person linked to library ones are the library's, as if the search had
 * matched them, so the apply sends each as an existing performer, which it uses instead of creating one.
 */
function withLinkedPerformers<T extends MetadataServerVideoMatch>(
  match: T,
  linked: Record<string, LinkedPerformer> | undefined,
): T {
  if (!linked) return match;
  return {
    ...match,
    performerCandidates: match.performerCandidates.map((candidate) => {
      const performer = candidate.existsLocally ? undefined : linked[performerChoiceKey(candidate)];
      return performer
        ? { ...candidate, existsLocally: true, localId: performer.id, localName: performer.label }
        : candidate;
    }),
  };
}

/** The person chose "+ Create" for this result's studio; a later search naming another studio has not. */
function isStudioChosenForCreate(result: Pick<UnifiedVideoMatch, "studioName">, createdStudio: string | undefined) {
  return Boolean(result.studioName) && createdStudio === relationKey(result.studioName ?? "");
}

/** A new studio is created when set: the tagger creates missing studios, or the person chose this one. */
function willCreateStudio(
  result: Pick<UnifiedVideoMatch, "studioName">,
  createdStudio: string | undefined,
  taggerConfig: TaggerConfig,
) {
  return !taggerConfig.onlyExistingStudio || isStudioChosenForCreate(result, createdStudio);
}

function getVideoCollectionModes(
  video: Video,
  result: UnifiedVideoMatch,
  state: VideoSearchState | undefined,
  taggerConfig: TaggerConfig,
) {
  // The settings only say where a match starts; what the person chose on it stands.
  const modes: Record<string, CollectionMode> = {
    ...buildDefaultVideoCollectionModes(video, result, taggerConfig),
    ...state?.collectionModes,
  };
  // A studio the library lacks that nobody chose to create would not be set, so the studio is not
  // touched at all: the review, both apply requests and the attempt's record all read this one mode.
  const studioAwaitsCreate =
    result.studioCandidate != null &&
    !result.studioCandidate.existsLocally &&
    !willCreateStudio(result, state?.createdStudio, taggerConfig);
  return studioAwaitsCreate ? { ...modes, studio: "skip" as const } : modes;
}

function collectionModeToFieldStrategy(mode: CollectionMode): VideoFieldStrategy {
  if (mode === "replace") return "overwrite";
  if (mode === "merge") return "merge";
  return "ignore";
}

function buildVideoFieldStrategies(
  video: Video,
  result: UnifiedVideoMatch,
  state: VideoSearchState | undefined,
  taggerConfig: TaggerConfig,
) {
  const scalarStrategies = getVideoFieldStrategies(video, result, state, taggerConfig);
  const collectionModes = getVideoCollectionModes(video, result, state, taggerConfig);
  return {
    ...scalarStrategies,
    urls: collectionModeToFieldStrategy(collectionModes.urls),
    tags: collectionModeToFieldStrategy(collectionModes.tags),
    performers: collectionModeToFieldStrategy(collectionModes.performers),
    studio: collectionModeToFieldStrategy(collectionModes.studio),
  };
}

function buildVideoRelationActionMap(
  names: string[],
  currentNames: string[],
  existingNames: string[],
  excludedNames: Set<string> | undefined,
  forceCreateNames: Set<string> | undefined,
  createMissing: boolean,
  /**
   * Tags only: the library name each scraped name resolved to. A name that lands on a current item is
   * that item, so an exclusion made while it still stood on its own is ignored, as the review ignores it.
   */
  matchInfo?: Record<string, string>,
): ScrapeRelationActionMap {
  const current = new Set(currentNames.map(relationKey));
  const existing = new Set(existingNames.map(relationKey));
  const excluded = new Set(Array.from(excludedNames ?? []).map(relationKey));
  const forced = new Set(Array.from(forceCreateNames ?? []).map(relationKey));
  const actions: ScrapeRelationActionMap = {};

  for (const name of names) {
    const key = relationKey(name);
    if (!key) continue;
    if (matchInfo && current.has(relationKey(Object.hasOwn(matchInfo, key) ? matchInfo[key] : name)))
      actions[key] = "include";
    else if (excluded.has(key)) actions[key] = "exclude";
    else if (forced.has(key)) actions[key] = "create";
    else if (current.has(key) || existing.has(key)) actions[key] = "include";
    else actions[key] = createMissing ? "create" : "exclude";
  }

  return actions;
}

function buildVideoRelationSelections(
  names: string[],
  currentNames: string[],
  existingNames: string[],
  excludedNames: Set<string> | undefined,
  forceCreateNames: Set<string> | undefined,
  createMissing: boolean,
  matchInfo: Record<string, string> | undefined,
): ScrapeCollectionItemSelection[] {
  return buildRelationSelectionPayload(
    names,
    buildVideoRelationActionMap(
      names,
      currentNames,
      existingNames,
      excludedNames,
      forceCreateNames,
      createMissing,
      matchInfo,
    ),
  );
}

/**
 * The library name each of a result's scraped tags lands on: the lookup's answers, plus a metadata server's
 * own matches, which its search names and the lookup is not asked about. The search's match wins, since
 * the import attaches that tag.
 */
function resultTagMatchInfo(result: UnifiedVideoMatch, lookup: Record<string, string> | undefined) {
  const info: Record<string, string> = Object.assign(Object.create(null), lookup);
  for (const candidate of result.tagCandidates)
    if (candidate.existsLocally && candidate.localName) info[relationKey(candidate.name)] = candidate.localName;
  return info;
}

/** The library studio a result's scraped studio lands on, from its search's match or the lookup. */
function resultStudioMatchName(result: UnifiedVideoMatch, lookup: Record<string, string> | undefined) {
  if (!result.studioName) return undefined;
  const candidate = result.studioCandidate;
  return (candidate?.existsLocally ? candidate.localName : undefined) ?? lookup?.[relationKey(result.studioName)];
}

function buildScraperVideoApplyRequest(
  result: UnifiedVideoMatch,
  video: Video,
  state: VideoSearchState | undefined,
  taggerConfig: TaggerConfig,
  tagMatchInfo: Record<string, string> | undefined,
): ApplyVideoScrapeAttemptRequest {
  const fieldStrategies = buildVideoFieldStrategies(video, result, state, taggerConfig);
  const collectionModes = getVideoCollectionModes(video, result, state, taggerConfig);
  const replaceFields = Object.entries(fieldStrategies)
    .filter(
      ([field, strategy]) =>
        strategy === "overwrite" && !["urls", "tags", "performers", "studio", "image"].includes(field),
    )
    .map(([field]) => field);
  const raw = result.rawResult ?? {};
  // Cover is driven by the per-result image decision (defaulting to the global toggle).
  if (getVideoImageReplace(video, result, state, taggerConfig) && pickString(raw, "Image", "ImageUrl", "ImageURL"))
    replaceFields.push("image");

  const performerChoices = getPerformerChoices(result);
  const performerActions = buildVideoRelationActionMap(
    performerChoices.map((choice) => choice.key),
    getCurrentPerformerChoiceKeys(video, performerChoices),
    performerChoices.filter((choice) => choice.candidate.existsLocally).map((choice) => choice.key),
    state?.excludedPerformers,
    state?.forceIncludedPerformers,
    !taggerConfig.onlyExistingPerformers,
  );
  return {
    replaceFields,
    collectionModes,
    createMissingTags: !taggerConfig.onlyExistingTags,
    createMissingPerformers: !taggerConfig.onlyExistingPerformers,
    // A studio the person chose to create is created even when missing ones are not by default.
    createMissingStudio: willCreateStudio(result, state?.createdStudio, taggerConfig),
    markOrganized: taggerConfig.markOrganized,
    // The tagger always fills in a created performer's details from the scrape; it used to read this off
    // an unrelated, invisible "create parent tags" flag that nothing else consulted.
    hydratePerformers: true,
    selectedCandidateIndex: result.selectedCandidateIndex,
    tagSelections:
      result.tagNames.length > 0
        ? buildVideoRelationSelections(
            result.tagNames,
            getVideoTagNames(video),
            result.tagCandidates.filter((tag) => tag.existsLocally).map((tag) => tag.name),
            state?.excludedTags,
            state?.forceIncludedTags,
            !taggerConfig.onlyExistingTags,
            tagMatchInfo ?? {},
          )
        : undefined,
    performerSelections:
      performerChoices.length > 0
        ? performerChoices.map((choice) => ({
            name: choice.candidate.name,
            action: performerActions[relationKey(choice.key)] ?? "exclude",
          }))
        : undefined,
    ...relationshipEditFields(state),
    // Only when the studio is set at all, so a studio this apply leaves alone is not checked for access.
    linkedStudioId:
      collectionModes.studio === "skip" || hasFieldEdit(state?.fieldEdits, "studio")
        ? undefined
        : linkedStudioFor(result, state?.linkedStudio)?.id,
  };
}

// The review's hand edits, in the shape both apply requests take; absent when there are none.
function relationshipEditFields(state: VideoSearchState | undefined) {
  const ids = (list: number[] | undefined) => (list && list.length > 0 ? list : undefined);
  return {
    addedTagIds: ids(state?.tagEdits?.added),
    removedTagIds: ids(state?.tagEdits?.removed),
    addedPerformerIds: ids(state?.performerEdits?.added),
    removedPerformerIds: ids(state?.performerEdits?.removed),
    edits: fieldEditsRequest(state?.fieldEdits),
  };
}

/** The rows without their results, for another source: what the person typed is about the video and stays. */
const keepFieldEdits = (states: Record<number, VideoSearchState>): Record<number, VideoSearchState> =>
  Object.fromEntries(
    Object.entries(states).flatMap(([id, { fieldEdits }]) =>
      fieldEdits ? [[id, { loading: false, fieldEdits }]] : [],
    ),
  );

const CONCURRENCY_LIMIT = 5;
// Fewer than a search: a Research job may be sharing the server's request limit.
const RECORD_CONCURRENCY = 3;
const RECORD_FAILURES_BEFORE_STOP = 3;
const RECORD_FRESH_MS = 5 * 60_000;

const matchKey = (match: { endpoint: string; id: string }) => `${match.endpoint}|${match.id}`;

/**
 * The stored matches a row shows without their servers' records: the chosen one, and the others once the
 * person has opened them.
 */
function matchesWithoutRecord(state: VideoSearchState | undefined): { match: UnifiedVideoMatch; chosen: boolean }[] {
  if (!state?.savedResult) return [];
  if (state.saved && state.savedResult.outcome === "Applied") {
    const match = state.opened?.applied && appliedMatch(state.savedResult, (state.results ?? []) as SavedMatch[]);
    return match && !match.saved?.loaded ? [{ match, chosen: false }] : [];
  }
  return (state.results ?? []).flatMap((match, index) => {
    if (!match.saved || match.saved.loaded) return [];
    const chosen = index === (state.selectedIndex ?? 0);
    const shown = isUnlikelyMatch(match) ? state.opened?.unlikely : chosen || state.opened?.others;
    return shown && !(chosen && state.saved) ? [{ match, chosen }] : [];
  });
}

/** Drops the review of the match a row showed before, which says nothing about another match. */
const NO_REVIEW_EDITS: Partial<VideoSearchState> = {
  fieldStrategies: undefined,
  collectionModes: undefined,
  excludedPerformers: undefined,
  excludedTags: undefined,
  forceIncludedPerformers: undefined,
  forceIncludedTags: undefined,
  createdStudio: undefined,
  linkedStudio: undefined,
  linkedPerformers: undefined,
  tagEdits: undefined,
  performerEdits: undefined,
};

/** Which stored match a row shows at this threshold; a match the person picked stays, unless they ruled it out. */
function chooseSavedAgain(state: VideoSearchState, minPercent: number): Partial<VideoSearchState> {
  const { savedResult } = state;
  if (!savedResult || !state.results) return {};
  const results = withSameScene(savedResult, state.results as SavedMatch[], minPercent);
  const current = state.selectedIndex ?? 0;
  if (state.picked && !results[current]?.rejected) return { results };
  const selectedIndex = chooseSavedMatch(savedResult, results, minPercent, current);
  return selectedIndex === current ? { results } : { results, selectedIndex, picked: false, ...NO_REVIEW_EDITS };
}

interface BatchLifecycle {
  onStart: () => void;
  /** Runs once every worker has drained, even if one threw, so the toolbar is always handed back. */
  onFinish: (cancelled: boolean) => void;
}

/**
 * Runs one batch at a time per `batch` ref, which holds the running batch's controller until its last
 * worker drains. Cancelling only aborts that controller: a batch started while the cancelled one still
 * drains would take the ref from it, leaving the first uncancellable and both working the same rows,
 * so a start is refused outright while the ref is held.
 *
 * With `prepare`, every item first waits for it outside the `limit` slots, and items take a slot in the
 * order they come out of it, so an item still waiting holds up only itself. Without it, items run in order.
 */
async function runWithConcurrency<T>(
  batch: RefObject<AbortController | null>,
  items: T[],
  fn: (item: T, signal: AbortSignal) => Promise<void>,
  limit: number,
  lifecycle: BatchLifecycle,
  prepare?: (item: T, signal: AbortSignal) => Promise<void>,
): Promise<void> {
  if (batch.current) return;
  const controller = new AbortController();
  const { signal } = controller;
  batch.current = controller;
  lifecycle.onStart();
  try {
    const ready: T[] = prepare ? [] : [...items];
    let preparing = prepare ? items.length : 0;
    const idle: (() => void)[] = [];
    const wakeAll = () => idle.splice(0).forEach((wake) => wake());
    signal.addEventListener("abort", wakeAll);
    if (prepare)
      for (const item of items)
        // Started from a resolved promise, so a prepare that throws at once is caught like one that rejects.
        void Promise.resolve()
          .then(() => prepare(item, signal))
          .catch(() => undefined)
          .then(() => {
            ready.push(item);
            preparing--;
            wakeAll();
          });
    const workers = Array.from({ length: Math.min(limit, items.length) }, async () => {
      while (!signal.aborted) {
        if (ready.length > 0) await fn(ready.shift() as T, signal);
        else if (preparing > 0) await new Promise<void>((wake) => idle.push(wake));
        else return;
      }
    });
    // Settled rather than all, so one worker throwing cannot hand the toolbar back while the others still run.
    const outcomes = await Promise.allSettled(workers);
    const failure = outcomes.find((outcome): outcome is PromiseRejectedResult => outcome.status === "rejected");
    if (failure) throw failure.reason;
  } finally {
    batch.current = null;
    lifecycle.onFinish(controller.signal.aborted);
  }
}

export function VideoTagger({
  videos: videoList,
  onNavigate,
  selectedIds,
  selecting = false,
  onSelect,
  mode = "bulk",
  resetKey = "",
  savedResults,
}: VideoTaggerProps) {
  const queryClient = useQueryClient();
  const { config } = useAppConfig();
  const metadataServers = useMemo(() => config?.scraping?.metadataServers ?? [], [config?.scraping?.metadataServers]);
  const videoPreviewObjectFit: EntityMediaFit = config?.ui?.videoObjectFit === "contain" ? "contain" : "cover";
  const { data: scraperList = [] } = useQuery({ queryKey: ["scrapers"], queryFn: system.listScrapers });
  const videoScrapers = scraperList.filter((scraper) => scraper.entityType.toLowerCase() === "video");
  const taggerSources: TaggerSource[] = [
    // Several servers are one source: the search a Research run makes, over the servers switched on in
    // the list beside the source. One server needs no list.
    ...(metadataServers.length > 1
      ? [
          {
            kind: "metadata-server" as const,
            value: sourceValue("metadata-server", ALL_METADATA_SERVERS),
            label: "Metadata servers",
            endpoint: "",
          },
        ]
      : metadataServers.map((server) => ({
          kind: "metadata-server" as const,
          value: sourceValue("metadata-server", server.endpoint),
          label: server.name || server.endpoint,
          endpoint: server.endpoint,
        }))),
    ...videoScrapers.map((scraper) => ({
      kind: "scraper" as const,
      value: sourceValue("scraper", scraper.id),
      label: `${scraper.name} (Scraper)`,
      scraper,
    })),
  ];

  const TAGGER_CONFIG_KEY = "cove-tagger-config";

  const DEFAULT_TAGGER_CONFIG: SavedTaggerConfig = {
    selectedEndpoint:
      metadataServers.length > 1
        ? sourceValue("metadata-server", ALL_METADATA_SERVERS)
        : metadataServers[0]
          ? sourceValue("metadata-server", metadataServers[0].endpoint)
          : "",
    onlyExistingTags: true,
    onlyExistingPerformers: true,
    onlyExistingStudio: true,
    markOrganized: false,
    queryMode: "auto",
    defaultScraperInputKind: "auto",
    denylist: [...DEFAULT_TAGGER_DENYLIST],
    performerGenders: [...PERFORMER_GENDER_OPTIONS],
    customFields: [],
    configVersion: TAGGER_CONFIG_VERSION,
  };

  const fields = useFieldsToBringIn();
  const [savedConfig, _setTaggerConfig] = useState<SavedTaggerConfig>(() => {
    try {
      const saved = localStorage.getItem(TAGGER_CONFIG_KEY);
      if (saved) {
        const parsed = JSON.parse(saved) as Partial<TaggerConfig>;
        return {
          ...DEFAULT_TAGGER_CONFIG,
          ...parsed,
          selectedEndpoint: parsed.selectedEndpoint ?? DEFAULT_TAGGER_CONFIG.selectedEndpoint,
          denylist: parsed.denylist ?? DEFAULT_TAGGER_CONFIG.denylist,
          customFields: parsed.customFields ?? [],
          // Upgraded in memory; the stamp reaches storage on the next settings change. A visit that
          // changes nothing replays the upgrade next time, which is harmless because it is idempotent —
          // a later migration has to stay idempotent too, or write the stamp back on load itself.
          performerGenders: upgradeSavedPerformerGenders(parsed),
          configVersion: TAGGER_CONFIG_VERSION,
        };
      }
    } catch {
      /* ignore */
    }
    return DEFAULT_TAGGER_CONFIG;
  });

  const customFields = editableCustomFields(useCustomFieldDefinitions("video").data);
  const taggerConfig = useMemo<TaggerConfig>(() => ({ ...savedConfig, fields }), [savedConfig, fields]);

  const setTaggerConfig = useCallback((updater: (prev: SavedTaggerConfig) => SavedTaggerConfig) => {
    _setTaggerConfig((prev) => {
      const next = updater(prev);
      try {
        localStorage.setItem(TAGGER_CONFIG_KEY, JSON.stringify(next));
      } catch {
        /* ignore */
      }
      return next;
    });
  }, []);
  const [showConfig, setShowConfig] = useState(false);
  // Deliberately outside the persisted config: hiding unmatched is a way to work through one pass of
  // results, not a preference, and a stored "hide" would greet the next visit with an empty list before
  // anything has been searched.
  const [showUnmatched, setShowUnmatched] = useState(true);
  // Narrows the list to the rows that reach the Apply all confidence. Like hiding unmatched, a way to
  // work through one pass, so it is not stored and a new page starts without it.
  const [onlyConfident, setOnlyConfident] = useState(false);
  // Reset during render rather than in an effect, so a new page never flashes as an empty list. The
  // key, not the video ids, marks a new list: an apply that refetches the list and drops a video the
  // filter now excludes must not undo the user's choice mid-pass.
  const [showUnmatchedResetKey, setShowUnmatchedResetKey] = useState(resetKey);
  if (showUnmatchedResetKey !== resetKey) {
    setShowUnmatchedResetKey(resetKey);
    setShowUnmatched(true);
    setOnlyConfident(false);
  }
  const [searchStates, setSearchStates] = useState<Record<number, VideoSearchState>>(() =>
    Object.fromEntries(
      (savedResults ?? []).map((result) => [
        result.videoId,
        savedRowState(result, config?.scraping?.identifyDefaults?.autoApplyMinConfidence ?? 95),
      ]),
    ),
  );
  // The rows share their library lookups, so a page of results asks the server once rather than once a row.
  const [resolveRelations] = useState(() =>
    createRelationLookupBatcher((request) => scrapeAttempts.resolveRelations(request)),
  );
  const [queryOverrides, setQueryOverrides] = useState<Record<number, string>>({});
  const [scraperInputKinds, setScraperInputKinds] = useState<Record<number, InputKind>>({});
  // Stored results come from metadata servers, and the Research view has no menu to choose another source.
  const selectedSource = resolveSource(
    savedResults ? ALL_METADATA_SERVERS : taggerConfig.selectedEndpoint,
    taggerSources,
  );
  // The servers to ask and their order. Remembered with the Research dialog's sources, so a run asks
  // the servers the Tagger showed, in the same order.
  const [serverChoicesVersion, setServerChoicesVersion] = useState(0);
  const serverChoices = useMemo<IdentifySource[]>(
    () => metadataServerSources(metadataServers, loadIdentifyPreferences().sources),
    // The version changes when the list is saved, which is when the remembered order changes.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [metadataServers, serverChoicesVersion],
  );

  // What the rows hold now, for a batch that started from an earlier render.
  const searchStatesRef = useRef(searchStates);
  useLayoutEffect(() => {
    searchStatesRef.current = searchStates;
  });

  const updateSearchState = useCallback((videoId: number, update: SearchStateUpdate) => {
    setSearchStates((prev) => ({
      ...prev,
      [videoId]: { ...prev[videoId], ...(typeof update === "function" ? update(prev[videoId]) : update) },
    }));
  }, []);

  // Derive search query from video (standard prepareQueryString logic)
  const getSearchQuery = useCallback(
    (video: Video): string => {
      if (queryOverrides[video.id] !== undefined) return queryOverrides[video.id];
      const file = video.files.find((candidate) => candidate.id === video.primaryFileId);
      const mode = taggerConfig.queryMode;

      // metadata mode, or auto mode when video has date+studio — build compound query
      if (mode === "metadata" || (mode === "auto" && video.date && video.studioName)) {
        let str = [
          video.date || "",
          video.studioName || "",
          (video.performers || []).map((p: any) => p.name).join(" "),
          video.title ? video.title.replace(/[^a-zA-Z0-9 ]+/g, "") : "",
        ]
          .filter((s) => s !== "")
          .join(" ");
        str = cleanTaggerQueryString(str, taggerConfig.denylist);
        return str;
      }

      // filename/dir/path modes: derive from file path
      if (mode === "filename" && file?.basename) {
        return cleanTaggerQueryString(file.basename.replace(/\.\w{2,4}$/, ""), taggerConfig.denylist);
      }
      if (mode === "dir" && file?.path) {
        const parts = file.path.replace(/\\/g, "/").split("/");
        return parts.length > 1 ? cleanTaggerQueryString(parts[parts.length - 2], taggerConfig.denylist) : "";
      }
      if (mode === "path" && file?.path) {
        return cleanTaggerQueryString(file.path, taggerConfig.denylist);
      }

      // auto mode: try title first, then filename — always apply denylist
      if (video.title) return cleanTaggerQueryString(video.title, taggerConfig.denylist);
      if (file?.basename) {
        return cleanTaggerQueryString(file.basename.replace(/\.\w{2,4}$/, ""), taggerConfig.denylist);
      }
      return "";
    },
    [queryOverrides, taggerConfig.queryMode, taggerConfig.denylist],
  );

  const getScraperInputKind = useCallback(
    (video: Video, source: TaggerSource | undefined): InputKind => {
      if (source?.kind !== "scraper") {
        return "name";
      }

      const override = scraperInputKinds[video.id];
      if (override) {
        return override;
      }
      const configured = taggerConfig.defaultScraperInputKind;
      const preferred: InputKind =
        configured !== "auto" ? configured : video.urls?.some((url) => url.trim()) ? "url" : "name";
      return findDefaultKind(source.scraper, preferred);
    },
    [scraperInputKinds, taggerConfig.defaultScraperInputKind],
  );

  const getSourceQuery = useCallback(
    (video: Video, source: TaggerSource | undefined): string => {
      if (source?.kind === "scraper") {
        const inputKind = getScraperInputKind(video, source);
        if (queryOverrides[video.id] !== undefined) {
          return queryOverrides[video.id];
        }

        if (inputKind === "url") {
          return video.urls?.find((url) => url.trim()) ?? "";
        }

        if (inputKind === "fragment") {
          return buildFragmentDraft(video);
        }

        return getVideoNameSearchInput(video) || getSearchQuery(video);
      }
      return getSearchQuery(video);
    },
    [getScraperInputKind, getSearchQuery, queryOverrides],
  );

  const handleScraperInputKindChange = useCallback(
    (video: Video, source: TaggerSource | undefined, inputKind: InputKind) => {
      setScraperInputKinds((prev) => ({ ...prev, [video.id]: inputKind }));
      setQueryOverrides((prev) => {
        const nextQuery =
          inputKind === "url"
            ? (video.urls?.find((url) => url.trim()) ?? "")
            : inputKind === "fragment"
              ? buildFragmentDraft(video)
              : getVideoNameSearchInput(video) || getSearchQuery(video);
        return { ...prev, [video.id]: nextQuery };
      });
      if (source?.kind === "scraper" && !supportsScrapeKind(source.scraper, inputKind)) {
        updateSearchState(video.id, { error: `The selected scraper does not support ${inputKind} input.` });
      }
    },
    [getSearchQuery, updateSearchState],
  );

  // One search for metadata servers, the one a Research run makes: without a term, the video's linked
  // record and fingerprints, then its title and file name; with a term, a text search for those words.
  const researchVideo = useCallback(
    async (video: Video, source: TaggerSource | undefined, term: string | undefined, signal?: AbortSignal) => {
      const endpoints =
        source?.kind === "metadata-server" && source.endpoint
          ? [source.endpoint]
          : serverChoices.filter((choice) => choice.enabled).map(metadataServerSourceEndpoint);
      if (endpoints.length === 0) throw new TaggerPreconditionError("Switch on at least one metadata server.");
      const preview = await videos.research(video.id, { term, endpoints }, signal);
      return {
        results: preview.candidates.map((match) => ({ ...match, sourceKind: "metadata-server" as const })),
        searchWarning:
          preview.sourceErrors.length > 0
            ? `Not every server could be asked. ${preview.sourceErrors
                .map((error) => `${error.source}: ${error.message}`)
                .join(" ")}`
            : undefined,
      };
    },
    [serverChoices],
  );

  const searchVideo = useCallback(
    async (video: Video, _fromBatch?: boolean, signal?: AbortSignal) => {
      const source = selectedSource;
      const query = getSourceQuery(video, source);
      updateSearchState(video.id, {
        loading: true,
        searchedAt: Date.now(),
        error: undefined,
        warning: undefined,
        searchWarning: undefined,
        savedResult: undefined,
        opened: undefined,
        results: undefined,
        saved: false,
        tagEdits: undefined,
        performerEdits: undefined,
        fieldStrategies: undefined,
        collectionModes: undefined,
      });
      try {
        let results: UnifiedVideoMatch[] = [];
        let searchWarning: string | undefined;
        if (source?.kind === "scraper") {
          const inputKind = getScraperInputKind(video, source);
          if (!supportsScrapeKind(source.scraper, inputKind))
            throw new Error(`This scraper does not support ${inputKind} input.`);
          if (inputKind === "url" && !query.trim()) throw new Error("Enter a URL to scrape.");
          if (inputKind === "name" && !query.trim()) throw new Error("Enter a title or name to scrape.");
          let fragment: Record<string, unknown> | undefined;
          if (inputKind === "fragment") {
            const parsed = JSON.parse(query);
            if (!parsed || typeof parsed !== "object" || Array.isArray(parsed)) {
              throw new Error("Fragment input must be a JSON object.");
            }
            fragment = parsed as Record<string, unknown>;
          }
          const attempt = await scrapeAttempts.create({
            scraperId: source.scraper.id,
            entityType: "video",
            entityId: video.id,
            inputKind,
            url: inputKind === "url" ? query : undefined,
            name: inputKind === "name" ? query : undefined,
            fragment,
          });
          if (attempt.status.toLowerCase() === "failure")
            throw new Error(attempt.error || "Scrape returned no results.");
          results = parseAttemptResults(attempt).map((result, index) =>
            toScraperVideoMatch(attempt, result, index, source.scraper),
          );
        } else {
          // One search, from the row or from Search all: the one a Research run makes, unless the
          // user typed words of their own into the row's query box, which are then searched for.
          const typed = queryOverrides[video.id]?.trim();
          ({ results, searchWarning } = await researchVideo(video, source, typed || undefined, signal));
        }

        updateSearchState(video.id, {
          loading: false,
          results,
          searchWarning,
          selectedIndex: results.length > 0 ? 0 : undefined,
        });
      } catch (err) {
        // A cancelled batch abandons the searches it had sent; the row goes back to idle rather than failing.
        // Only the abort itself is swallowed: a search that failed for its own reason still says why.
        if (signal?.aborted && (err as { name?: unknown } | null)?.name === "AbortError") {
          updateSearchState(video.id, { loading: false });
          return;
        }
        updateSearchState(video.id, {
          loading: false,
          error: taggerFailureReason(err),
        });
      }
    },
    [getScraperInputKind, getSourceQuery, queryOverrides, researchVideo, selectedSource, updateSearchState],
  );

  // Refresh/rescrape directly from an existing remote id (no name search needed).
  const refreshVideoFromRemote = useCallback(
    async (video: Video, endpoint: string, remoteId: string) => {
      updateSearchState(video.id, {
        loading: true,
        searchedAt: Date.now(),
        error: undefined,
        warning: undefined,
        savedResult: undefined,
        opened: undefined,
        results: undefined,
        saved: false,
        tagEdits: undefined,
        performerEdits: undefined,
        fieldStrategies: undefined,
        collectionModes: undefined,
      });
      try {
        const results = (await videos.findMetadataServerByIds({ endpoint, ids: [remoteId] })).map((match) => ({
          ...match,
          sourceKind: "metadata-server" as const,
        }));
        updateSearchState(video.id, {
          loading: false,
          results,
          selectedIndex: results.length > 0 ? 0 : undefined,
          error: results.length === 0 ? "No metadata-server entry found for this remote id." : undefined,
        });
      } catch (err) {
        updateSearchState(video.id, { loading: false, error: taggerFailureReason(err) });
      }
    },
    [updateSearchState],
  );

  // Videos the user has taken off this pass, so a bad or unwanted match stops occupying the list and
  // stays out of Search all and Apply all. Deliberately component state and nothing more: a dismissal
  // lasts for this visit to the tagger and the video is back on the next load.
  const [dismissedIds, setDismissedIds] = useState<ReadonlySet<number>>(() => new Set());
  const dismissVideo = useCallback((videoId: number) => {
    setDismissedIds((current) => new Set(current).add(videoId));
  }, []);
  const restoreDismissed = useCallback(() => setDismissedIds(new Set()), []);

  // Batch scrape all (concurrent). A video not searched yet is searched even while unmatched videos are
  // hidden, since the search is what finds its match; a dismissed one is off this pass. Detail mode
  // shows its video whatever was dismissed, so it searches it too.
  const [batchSearching, setBatchSearching] = useState(false);
  const searchBatchRef = useRef<AbortController | null>(null);
  const searchAll = useCallback(async () => {
    const toSearch = videoList.filter(
      (s) => !searchStates[s.id]?.saved && (mode === "detail" || !dismissedIds.has(s.id)),
    );
    await runWithConcurrency(
      searchBatchRef,
      toSearch,
      (video, signal) => searchVideo(video, true, signal),
      CONCURRENCY_LIMIT,
      {
        onStart: () => setBatchSearching(true),
        onFinish: () => setBatchSearching(false),
      },
    );
  }, [videoList, searchStates, searchVideo, mode, dismissedIds]);

  // Stops rows being started; the toolbar stays busy until the searches already sent come back.
  const cancelBatchSearch = useCallback(() => {
    searchBatchRef.current?.abort();
  }, []);

  // Bulk apply. Each row publishes its own apply here, so Apply all sends exactly the request the
  // row's own Apply button would, honouring every per-row exclusion and field choice already made.
  const applyHandlersRef = useRef(new Map<number, RowApply>());
  const registerApply = useCallback((videoId: number, apply: RowApply | null) => {
    if (apply) applyHandlersRef.current.set(videoId, apply);
    else applyHandlersRef.current.delete(videoId);
  }, []);
  // Requests that failed in a row; a record the server no longer has is an answer, not a failure.
  const recordFailuresRef = useRef(0);
  // Fills a stored match in with its record, asked for by id. A record that is gone is reported and no
  // other candidate takes its place.
  const loadSavedMatch = useCallback(
    async (videoId: number, match: UnifiedVideoMatch) => {
      const isMatch = (result: UnifiedVideoMatch) => result.endpoint === match.endpoint && result.id === match.id;
      const key = matchKey(match);
      const others = (state: VideoSearchState | undefined) =>
        state?.loadingRecords?.filter((loading) => loading !== key) ?? [];
      updateSearchState(videoId, (state) => {
        const { [key]: failed, ...failedRecords } = state?.failedRecords ?? {};
        return {
          loadingRecords: [...others(state), key],
          failedRecords,
          // Apply all reports the same failure on the row.
          error: failed && state?.error === failed ? undefined : state?.error,
        };
      });
      const queryKey = ["metadata-server-video", match.endpoint, match.id];
      try {
        const records = await queryClient.fetchQuery({
          queryKey,
          queryFn: () => videos.findMetadataServerByIds({ endpoint: match.endpoint, ids: [match.id] }),
          staleTime: RECORD_FRESH_MS,
        });
        recordFailuresRef.current = 0;
        const record = records.find((candidate) => candidate.id === match.id);
        if (!record) {
          queryClient.removeQueries({ queryKey });
          throw new TaggerPreconditionError("The server no longer has this record, so it cannot be applied.");
        }
        const loaded = withServerRecord(match as SavedMatch, record);
        // Apply all sends the row right after this, so the row has to be rendered with the record first.
        flushSync(() =>
          updateSearchState(videoId, (state) => ({
            loadingRecords: others(state),
            results: state?.results?.map((result) =>
              isMatch(result) && result.saved && !result.saved.loaded
                ? { ...loaded, alsoOn: result.alsoOn, rejected: result.rejected }
                : result,
            ),
          })),
        );
        return loaded;
      } catch (error) {
        if (!(error instanceof TaggerPreconditionError)) recordFailuresRef.current++;
        updateSearchState(videoId, (state) => ({
          loadingRecords: others(state),
          failedRecords: { ...state?.failedRecords, [key]: taggerFailureReason(error) },
        }));
        throw error;
      }
    },
    [updateSearchState, queryClient],
  );
  const [applyingAll, setApplyingAll] = useState(false);
  const applyBatchRef = useRef<AbortController | null>(null);
  // Percent. Starts at the confidence Research applies at, so Apply all is no bolder than the job.
  const [applyMinConfidence, setApplyMinConfidence] = useState(
    () => config?.scraping?.identifyDefaults?.autoApplyMinConfidence ?? 95,
  );
  // Scraper results carry no confidence; the confidence control only appears once a result has one.
  const anyScoredResult = Object.values(searchStates).some((videoState) =>
    videoState?.results?.some((result) => result.confidence != null),
  );
  // Detail mode was opened for this specific video, so always show it (the bulk "hide unmatched"
  // convenience filter would otherwise leave the dialog empty). Hiding unmatched keeps only videos
  // that are saved or have a match to show right now: one that has not been searched at all is unmatched
  // too, and so is one whose every candidate the row folds away as unlikely.
  const isHiddenUnmatched = (videoId: number) =>
    mode !== "detail" &&
    !showUnmatched &&
    !searchStates[videoId]?.saved &&
    !searchStates[videoId]?.results?.some((result) => !isUnlikelyMatch(result));
  // A stored match saved here is reviewed, so its row leaves the list. One saved with a warning stays to
  // show it, and one a run had already applied was never waiting for review.
  const hasLeftReview = (videoId: number) => {
    const state = searchStates[videoId];
    return Boolean(savedResults && state?.saved && !state.warning && state.savedResult?.outcome !== "Applied");
  };
  const reviewedCount = videoList.filter((video) => hasLeftReview(video.id)).length;
  // Apply all takes the shown videos with results they have not been saved from yet. A scored match must
  // also reach the confidence asked for; an unscored one is applied as before.
  const applyAllVerdict = (video: Video): "apply" | "under" | "linked" | "changed" | "undecided" | undefined => {
    if (dismissedIds.has(video.id) || isHiddenUnmatched(video.id)) return undefined;
    const videoState = searchStates[video.id];
    if (videoState?.saved || !videoState?.results || videoState.results.length === 0) return undefined;
    if (videoState.rejecting) return undefined;
    const selected = videoState.results[videoState.selectedIndex ?? 0] ?? videoState.results[0];
    const { savedResult } = videoState;
    if (savedResult && selected.rejected) return undefined;
    // Folded away as unlikely, so nobody has seen it.
    if (savedResults && isUnlikelyMatch(selected) && !videoState.opened?.unlikely) return "under";
    const confidence = effectiveConfidence(selected);
    if (confidence != null && confidence < applyMinConfidence / 100) return "under";
    if (!savedResult) return "apply";
    if (savedReviewReason(savedResult, videoState.results as SavedMatch[])) return "undecided";
    if (selected.saved?.linked) return "linked";
    return selected.saved?.changes ? "changed" : "apply";
  };
  const applyAllVerdicts = videoList.map((video) => ({ id: video.id, verdict: applyAllVerdict(video) }));
  const applyAllTargets = applyAllVerdicts.filter(({ verdict }) => verdict === "apply").map(({ id }) => id);
  const applyAllLeftOut = (
    [
      ["under", `under ${applyMinConfidence}% sure`],
      ["undecided", "to decide one by one"],
      ["linked", "already linked"],
      ["changed", "changed on the server"],
    ] as const
  )
    .map(([kind, text]) => ({ text, count: applyAllVerdicts.filter(({ verdict }) => verdict === kind).length }))
    .filter(({ count }) => count > 0)
    .map(({ text, count }) => `${count} ${text}`)
    .join(", ");

  const setMatchRejected = useCallback(
    async (videoId: number, matches: MetadataServerVideoMatch[], rejected: boolean) => {
      const changed = new Set<string>();
      updateSearchState(videoId, (state) => ({ rejecting: (state?.rejecting ?? 0) + 1 }));
      try {
        for (const match of matches) {
          if (rejected) await videos.rejectMatch(videoId, match.endpoint, match.id);
          else await videos.restoreRejectedMatch(videoId, match.endpoint, match.id);
          changed.add(matchKey(match));
        }
      } finally {
        updateSearchState(videoId, (state) => ({ rejecting: Math.max(0, (state?.rejecting ?? 0) - 1) }));
        // The ones the server took count, also when a later one failed.
        if (changed.size > 0) {
          updateSearchState(videoId, (state) => {
            const results = state?.results?.map((candidate) =>
              changed.has(matchKey(candidate)) ? { ...candidate, rejected } : candidate,
            );
            return state?.savedResult ? chooseSavedAgain({ ...state, results }, applyMinConfidence) : { results };
          });
          // The stored result may have moved to another bin.
          // Elsewhere it is only marked as out of date, so the Research view asks again and no row moves here.
          void queryClient.invalidateQueries({ queryKey: ["videos"], refetchType: savedResults ? "active" : "none" });
        }
      }
    },
    [updateSearchState, applyMinConfidence, savedResults, queryClient],
  );
  // A lower threshold can let in a more preferred server's record, so the rows show the one that applies.
  const changeApplyMinConfidence = (value: number) => {
    setApplyMinConfidence(value);
    if (!savedResults) return;
    setSearchStates((states) =>
      Object.fromEntries(
        Object.entries(states).map(([id, state]) => [
          id,
          state.savedResult && !state.saved ? { ...state, ...chooseSavedAgain(state, value) } : state,
        ]),
      ),
    );
  };
  const matchConfidence = useMemo(
    () => ({ minConfidence: applyMinConfidence / 100, setRejected: setMatchRejected }),
    [applyMinConfidence, setMatchRejected],
  );
  // Which rows the last Apply all covered, and how far it got. Only the run is recorded: what became
  // of each row is read back from that row's own state when the notice renders, so a row put right
  // afterwards drops out of the notice by itself and the two can never disagree about why it failed.
  const [applyAllRun, setApplyAllRun] = useState<ApplyAllRun | null>(null);
  // The dismiss button leaves with the summary, so focus moves to the list the summary described rather
  // than dropping to the page body, where a keyboard user would have to find their way back from the top.
  const videoListRef = useRef<HTMLDivElement>(null);
  const dismissApplyAllRun = useCallback(() => {
    setApplyAllRun(null);
    videoListRef.current?.focus();
  }, []);
  // The Apply button sits at the end of a tall row, so without this the next row would take its place with
  // its top off screen. Focus goes to the list when it left with the button.
  const leavingRowRef = useRef<number | null>(null);
  const findRow = (videoId: number) =>
    videoListRef.current?.querySelector<HTMLElement>(`:scope > [data-video-row="${videoId}"]`);
  const noteLeavingRow = (videoId: number) => {
    const row = findRow(videoId)?.getBoundingClientRect();
    leavingRowRef.current = row && row.top < 0 && row.bottom > 0 ? videoId : null;
  };
  useLayoutEffect(() => {
    if (reviewedCount === 0) return;
    if (document.activeElement === document.body) videoListRef.current?.focus({ preventScroll: true });
    const left = leavingRowRef.current;
    leavingRowRef.current = null;
    if (left == null) return;
    const next = videoList
      .slice(videoList.findIndex((video) => video.id === left) + 1)
      .map((video) => findRow(video.id))
      .find((row) => row != null);
    next?.scrollIntoView({ block: "start" });
    // Only a row leaving moves the list; the rows themselves are read as they are then.
    // eslint-disable-next-line react-hooks/exhaustive-deps
  }, [reviewedCount]);
  // Rows Apply all is applying and has not finished with. Their search, result choice and review are locked,
  // so what was on screen at the click is what gets applied; each unlocks once its apply has settled.
  const [applyAllLocked, setApplyAllLocked] = useState<ReadonlySet<number>>(() => new Set());
  const [applyAllTotal, setApplyAllTotal] = useState(0);
  const unlockApplyAllRow = useCallback((videoId: number) => {
    setApplyAllLocked((current) => {
      if (!current.has(videoId)) return current;
      const next = new Set(current);
      next.delete(videoId);
      return next;
    });
  }, []);
  const applyAll = useCallback(async () => {
    const targetIds = applyAllTargets;
    const startedIds: number[] = [];
    const skippedIds: number[] = [];
    // Rows whose wait for the lookup was dropped (a new search, the row gone): nothing is sent for them.
    const droppedIds = new Set<number>();
    // Rows whose lookup failed while Apply all waited for it: it was just asked, so it is not asked again.
    const failedWhileWaitingIds = new Set<number>();
    await runWithConcurrency(
      applyBatchRef,
      targetIds,
      async (videoId, signal) => {
        try {
          await applyRow(videoId, signal);
        } finally {
          unlockApplyAllRow(videoId);
        }
      },
      CONCURRENCY_LIMIT,
      {
        onStart: () => {
          setApplyingAll(true);
          setApplyAllRun(null);
          setApplyAllLocked(new Set(targetIds));
          setApplyAllTotal(targetIds.length);
        },
        onFinish: (cancelled) => {
          setApplyingAll(false);
          // Rows a cancellation never reached unlock with the run.
          setApplyAllLocked(new Set());
          // Cancelling stops rows being started but never interrupts an import already sent, so the rows
          // that were never reached are recorded rather than dropped out of the arithmetic.
          setApplyAllRun({ targetIds, startedIds, skippedIds, cancelled });
        },
      },
      // A row waits for its lookup outside the slots, so rows that are ready are not queued behind it.
      async (videoId, signal) => {
        try {
          if (await applyHandlersRef.current.get(videoId)?.lookupSettled(signal)) failedWhileWaitingIds.add(videoId);
        } catch (error) {
          if (error instanceof TaggerApplyCancelled && !signal.aborted) droppedIds.add(videoId);
        }
      },
    );

    async function applyRow(videoId: number, signal: AbortSignal) {
      // Its result went away while it waited for its lookup (a new search, the row gone): skipped, as
      // when its handler has gone by its turn.
      if (droppedIds.has(videoId)) {
        skippedIds.push(videoId);
        return;
      }
      // A row unmounted or saved since the click no longer has a handler; skip it rather than fail.
      if (!applyHandlersRef.current.has(videoId)) {
        skippedIds.push(videoId);
        return;
      }
      const chosen = (states: typeof searchStates) => {
        const state = states[videoId];
        return state?.results?.[state.selectedIndex ?? 0];
      };
      const match = chosen(searchStates);
      // Only the match that was on the row at the click is applied. One ruled out since then, by a request
      // that was already on its way, does not hand its place to the next candidate.
      const isStillChosen = () => {
        const now = chosen(searchStatesRef.current);
        return match != null && now != null && matchKey(now) === matchKey(match) && (!now.rejected || match.rejected);
      };
      if (!isStillChosen()) {
        skippedIds.push(videoId);
        return;
      }
      startedIds.push(videoId);
      if (match?.saved && !match.saved.loaded) {
        try {
          const loaded = await loadSavedMatch(videoId, match);
          if (loaded.saved?.changes)
            throw new TaggerPreconditionError("The record has changed since Research found it. Review it on this row.");
        } catch (error) {
          updateSearchState(videoId, { error: taggerFailureReason(error) });
          return;
        }
        if (signal.aborted) {
          startedIds.splice(startedIds.indexOf(videoId), 1);
          return;
        }
      }
      // The row records its own outcome, and one row's failure must not abandon the batch. A row still
      // waiting for its library lookup when the batch is cancelled sends nothing, so it was not attempted.
      // Loading the record gave the row a new lookup and with it a new handler.
      const current = applyHandlersRef.current.get(videoId);
      if (!current || !isStillChosen()) {
        startedIds.splice(startedIds.indexOf(videoId), 1);
        skippedIds.push(videoId);
        return;
      }
      await current.apply(signal, !failedWhileWaitingIds.has(videoId)).catch((error: unknown) => {
        const index = startedIds.indexOf(videoId);
        if (!(error instanceof TaggerApplyCancelled) || index < 0) return;
        // Nothing was sent: not attempted when Apply all was cancelled, skipped when the row's result
        // went away (a new search) while its lookup was being asked again.
        startedIds.splice(index, 1);
        if (!signal.aborted) skippedIds.push(videoId);
      });
    }
  }, [applyAllTargets, unlockApplyAllRow, searchStates, loadSavedMatch, updateSearchState]);

  // Stored rows fill themselves in from the top of the page, so nobody has to open each one. Only records
  // of matches on screen are asked for, by id: this never searches. Matches a person just opened go first,
  // even when loading the page was stopped. Each answer runs the effect again. Leaving the page stops it.
  const [autoLoadRecords, setAutoLoadRecords] = useState(true);
  const [, setRecordsSettled] = useState(0);
  const recordsInFlightRef = useRef(new Set<string>());
  const missingRecords = (savedResults ? videoList : [])
    .filter(
      (video) =>
        !dismissedIds.has(video.id) &&
        !applyAllLocked.has(video.id) &&
        !(onlyConfident && hiddenBelowConfidence(searchStates[video.id], applyMinConfidence)),
    )
    .flatMap((video) => matchesWithoutRecord(searchStates[video.id]).map((entry) => ({ ...entry, videoId: video.id })))
    .sort((a, b) => Number(a.chosen) - Number(b.chosen));
  const recordQueue = missingRecords.filter(
    ({ videoId, match }) => !searchStates[videoId]?.failedRecords?.[matchKey(match)],
  );
  const loadingRecords = autoLoadRecords && recordQueue.length > 0;
  useEffect(() => {
    const inFlight = recordsInFlightRef.current;
    for (const { videoId, match, chosen } of recordQueue) {
      if (inFlight.size >= RECORD_CONCURRENCY) return;
      const key = `${videoId}|${matchKey(match)}`;
      if ((chosen && !autoLoadRecords) || inFlight.has(key)) continue;
      inFlight.add(key);
      void loadSavedMatch(videoId, match)
        // The match shows why. A server that keeps failing is not asked for the rest of the page.
        .catch(() => {
          if (recordFailuresRef.current >= RECORD_FAILURES_BEFORE_STOP) setAutoLoadRecords(false);
        })
        .finally(() => {
          inFlight.delete(key);
          setRecordsSettled((count) => count + 1);
        });
    }
  });
  const loadAllRecords = () => {
    recordFailuresRef.current = 0;
    for (const videoId of new Set(missingRecords.map((entry) => entry.videoId)))
      updateSearchState(videoId, { failedRecords: undefined });
    setAutoLoadRecords(true);
  };
  const cancelApplyAll = useCallback(() => {
    applyBatchRef.current?.abort();
  }, []);
  const applyAllOutcome = summariseApplyAllRun(applyAllRun, searchStates);

  if (taggerSources.length === 0) {
    return (
      <div className="px-4 py-12 text-center">
        <AlertCircle className="w-12 h-12 mx-auto mb-3 text-muted opacity-50" />
        <p className="text-secondary text-lg">No Metadata Sources Configured</p>
        <p className="text-muted text-sm mt-1">Add a metadata server or install a video scraper to use the tagger.</p>
      </div>
    );
  }

  const unnarrowedList = videoList.filter((video) => !isHiddenUnmatched(video.id) && !hasLeftReview(video.id));
  const matchingList =
    mode === "detail" || !onlyConfident || !anyScoredResult
      ? unnarrowedList
      : unnarrowedList.filter((video) => !hiddenBelowConfidence(searchStates[video.id], applyMinConfidence));
  // Detail mode is about one video the user opened deliberately, so a stale dismissal must not empty it.
  const visibleVideos =
    mode === "detail" || dismissedIds.size === 0
      ? matchingList
      : matchingList.filter((video) => !dismissedIds.has(video.id));
  const visibleVideoIds = visibleVideos.map((video) => video.id);
  const dismissedVisibleCount = matchingList.length - visibleVideos.length;

  return (
    <MatchConfidenceContext.Provider value={matchConfidence}>
      <div className="space-y-0">
        <TaggerToolbar
          sources={taggerSources.map((source) => ({ value: source.value, label: source.label }))}
          selectedSource={selectedSource?.value ?? taggerConfig.selectedEndpoint}
          sourceExtras={
            selectedSource?.kind === "metadata-server" && !selectedSource.endpoint ? (
              <DismissibleMenu className="relative">
                <summary
                  role="button"
                  title="Choose which metadata servers are asked and which is preferred when several hold the same scene"
                  className="flex cursor-pointer list-none items-center gap-1 rounded border border-border bg-input px-2 py-1 text-xs text-foreground hover:border-accent/40 [&::-webkit-details-marker]:hidden"
                >
                  {serverChoices.filter((choice) => choice.enabled).length} of {serverChoices.length} servers
                  <ChevronDown className="h-3 w-3 text-muted" />
                </summary>
                <div className="styled-dropdown-panel absolute left-0 z-30 mt-1 w-72 rounded border border-border bg-card p-3 shadow-xl">
                  <p className="mb-2 text-xs text-muted">
                    Servers to ask, in order of preference. When several hold the same scene, its fields come from the
                    first. Research runs use the same list.
                  </p>
                  <SourceOrderList
                    compact
                    sources={serverChoices}
                    onChange={(next) => {
                      const saved = loadIdentifyPreferences();
                      saveIdentifyPreferences({ ...saved, sources: mergeSourceOrder(saved.sources, next) });
                      setServerChoicesVersion((version) => version + 1);
                      // Results from the previous servers and order describe a search that is no longer the one made.
                      setSearchStates(keepFieldEdits);
                      setApplyAllRun(null);
                    }}
                  />
                  {!serverChoices.some((choice) => choice.enabled) && (
                    <p className="mt-2 text-xs text-muted">Switch on at least one server to search.</p>
                  )}
                </div>
              </DismissibleMenu>
            ) : undefined
          }
          showSource={!savedResults}
          onSourceChange={(value) => {
            setTaggerConfig((c) => ({ ...c, selectedEndpoint: value }));
            setSearchStates(keepFieldEdits);
            setQueryOverrides({});
            setScraperInputKinds({});
            // The results the last batch acted on are gone, so its summary describes nothing that is
            // still on screen; keeping it would resurrect failures from the previous source.
            setApplyAllRun(null);
          }}
          showToggle={
            mode === "bulk" && !savedResults
              ? {
                  value: showUnmatched,
                  onChange: setShowUnmatched,
                  enabledLabel: "Hide Unmatched",
                  disabledLabel: "Show Unmatched",
                }
              : undefined
          }
          batchSearching={savedResults ? loadingRecords : batchSearching}
          onCancelBatch={savedResults ? () => setAutoLoadRecords(false) : cancelBatchSearch}
          onRunAll={savedResults ? loadAllRecords : () => void searchAll()}
          runAllLabel={savedResults ? "Load all details" : undefined}
          cancelLabel={savedResults ? `Stop loading details (${recordQueue.length} left)` : undefined}
          showRunAll={mode === "bulk" && (!savedResults || missingRecords.length > 0)}
          countLabel={`${visibleVideos.length} video${visibleVideos.length !== 1 ? "s" : ""}`}
          dismissed={mode === "bulk" ? { count: dismissedVisibleCount, onRestore: restoreDismissed } : undefined}
          applyAll={
            mode === "bulk"
              ? {
                  onApply: () => void applyAll(),
                  onCancel: cancelApplyAll,
                  busy: applyingAll,
                  progress: savedResults
                    ? { done: applyAllTotal - applyAllLocked.size, total: applyAllTotal }
                    : undefined,
                  count: applyAllTargets.length,
                  label: savedResults ? `Apply ${applyAllTargets.length} on this page` : undefined,
                  leftOut: savedResults && applyAllLeftOut ? `Left out: ${applyAllLeftOut}` : undefined,
                  minConfidence: anyScoredResult
                    ? {
                        value: applyMinConfidence,
                        onChange: changeApplyMinConfidence,
                        onlyThese: {
                          value: onlyConfident,
                          onChange: setOnlyConfident,
                          hidden: unnarrowedList.length - matchingList.length,
                        },
                      }
                    : undefined,
                }
              : undefined
          }
          settingsOpen={showConfig}
          onToggleSettings={() => setShowConfig((current) => !current)}
        />

        {showConfig && (
          <TaggerSettingsPanel
            denylist={taggerConfig.denylist}
            onDenylistChange={(items) => setTaggerConfig((c) => ({ ...c, denylist: items }))}
          >
            {/* Performer genders */}
            <div>
              <p className="text-xs text-muted mb-1.5">Performer genders</p>
              <div className="space-y-1">
                {PERFORMER_GENDER_OPTIONS.map((g) => (
                  <label key={g} className="flex items-center gap-2 text-xs text-foreground">
                    <input
                      type="checkbox"
                      checked={isGenderOptionChecked(taggerConfig.performerGenders, g)}
                      onChange={(e) =>
                        setTaggerConfig((c) => ({
                          ...c,
                          performerGenders: toggleGenderOption(c.performerGenders, g, e.target.checked),
                        }))
                      }
                      className="rounded border-border"
                    />
                    {g}
                  </label>
                ))}
              </div>
              <p className="text-[10px] text-muted mt-1">
                Performers with these genders will be shown when tagging videos. Only a metadata server states a
                performer's gender, so scraper results are unaffected.
              </p>
            </div>

            {/* Fields to bring in */}
            <div>
              <p className="text-xs text-muted mb-1">Fields to bring in:</p>
              <FieldsToBringInList value={fields} onChange={saveFieldsToBringIn} />
              <p className="text-[10px] text-muted mt-1">
                These start ticked on every match, and Research uses the same list. You can still tick or untick a field
                on one match. A cover you set or a value you entered yourself is kept unless you choose otherwise there.
              </p>
            </div>

            {customFields.length > 0 ? (
              <fieldset>
                <legend className="text-xs text-muted mb-1">Custom fields to edit:</legend>
                {customFields.map(({ key, label }) => (
                  <label key={key} className="flex items-center gap-2 text-xs text-foreground mt-1">
                    <input
                      type="checkbox"
                      checked={taggerConfig.customFields.includes(key)}
                      onChange={(event) => {
                        const { checked } = event.target;
                        setTaggerConfig((c) => ({
                          ...c,
                          customFields: checked
                            ? [...c.customFields, key]
                            : c.customFields.filter((entry) => entry !== key),
                        }));
                      }}
                      className="rounded border-border"
                    />
                    {label || key}
                  </label>
                ))}
                <p className="text-[10px] text-muted mt-1">
                  These have an input on every match. The others are under Edit another field.
                </p>
              </fieldset>
            ) : null}

            {/* Create missing entities */}
            <div>
              <p className="text-xs text-muted mb-1">Not in your library yet:</p>
              {(
                [
                  ["onlyExistingPerformers", "Create missing performers"],
                  ["onlyExistingStudio", "Create missing studios"],
                  ["onlyExistingTags", "Create missing tags"],
                ] as const
              ).map(([key, label]) => (
                <label key={key} className="flex items-center gap-2 text-xs text-foreground mt-1">
                  <input
                    type="checkbox"
                    checked={!taggerConfig[key]}
                    onChange={(e) => setTaggerConfig((c) => ({ ...c, [key]: !e.target.checked }))}
                    className="rounded border-border"
                  />
                  {label}
                </label>
              ))}
              <p className="text-[10px] text-muted mt-1">Without this, a new one is created only when you choose it.</p>
            </div>

            {/* Query mode */}
            <div>
              <div className="flex items-center gap-2">
                <span className="text-xs text-muted">Query Mode:</span>
                <select
                  value={taggerConfig.queryMode}
                  onChange={(e) =>
                    setTaggerConfig((c) => ({ ...c, queryMode: e.target.value as TaggerConfig["queryMode"] }))
                  }
                  className="bg-input border border-border rounded px-2 py-1 text-xs text-foreground focus:outline-none focus:border-accent"
                >
                  <option value="auto">Auto</option>
                  <option value="filename">Filename</option>
                  <option value="dir">Directory</option>
                  <option value="path">Full Path</option>
                  <option value="metadata">Metadata</option>
                </select>
              </div>
              <p className="text-[10px] text-muted mt-0.5">Uses metadata if present, or filename</p>
            </div>

            {/* Default scraper input (only relevant when the source is a scraper) */}
            {selectedSource?.kind === "scraper" && (
              <div>
                <div className="flex items-center gap-2">
                  <span className="text-xs text-muted">Scraper Input:</span>
                  <select
                    value={taggerConfig.defaultScraperInputKind}
                    onChange={(e) => {
                      setTaggerConfig((c) => ({
                        ...c,
                        defaultScraperInputKind: e.target.value as TaggerConfig["defaultScraperInputKind"],
                      }));
                      setScraperInputKinds({});
                      setQueryOverrides({});
                    }}
                    className="bg-input border border-border rounded px-2 py-1 text-xs text-foreground focus:outline-none focus:border-accent"
                  >
                    <option value="auto">Auto</option>
                    <option value="url">URL</option>
                    <option value="name">Title</option>
                    <option value="fragment">Fragment</option>
                  </select>
                </div>
                <p className="text-[10px] text-muted mt-0.5">
                  Default scrape input for scraper sources. Auto uses the URL when present, otherwise the title. Falls
                  back to a supported mode if the scraper lacks the chosen one, and can be overridden per video.
                </p>
              </div>
            )}

            {/* Mark organized */}
            <div>
              <label className="flex items-center gap-2 text-xs text-foreground">
                <input
                  type="checkbox"
                  checked={taggerConfig.markOrganized}
                  onChange={(e) => setTaggerConfig((c) => ({ ...c, markOrganized: e.target.checked }))}
                  className="rounded border-border"
                />
                Mark as Organized on save
              </label>
              <p className="text-[10px] text-muted mt-0.5 ml-5">
                Immediately mark the video as Organized after the Save button is clicked.
              </p>
            </div>
          </TaggerSettingsPanel>
        )}

        {/* Outcome of the last Apply all. A failure is an alert, because it is added to the page rather
          than updated in place and a polite region is not reliably announced for that. A run the user
          cancelled themselves is only a status: they know they cancelled it, and interrupting a screen
          reader assertively to say so would be noise. */}
        {applyAllOutcome && (
          <div
            role={applyAllOutcome.failureCount > 0 ? "alert" : "status"}
            className={`flex items-start gap-2 border-b border-border px-4 py-2 text-xs ${
              applyAllOutcome.failureCount > 0 ? "bg-red-500/5 text-red-400" : "bg-surface text-muted"
            }`}
          >
            <AlertCircle className="mt-0.5 h-3 w-3 shrink-0" aria-hidden="true" />
            <p className="min-w-0 flex-1">
              {describeApplyAllOutcome(applyAllOutcome)}
              {applyAllOutcome.failureCount > 0 &&
                " The videos that failed keep their changes and can be applied again."}
            </p>
            <button
              type="button"
              onClick={dismissApplyAllRun}
              aria-label="Dismiss apply summary"
              className="shrink-0 rounded p-0.5 opacity-70 hover:bg-foreground/10 hover:opacity-100"
            >
              <X className="h-3 w-3" />
            </button>
          </div>
        )}

        <LookupAnnouncementRegion queryKey="tagger-resolve-relations" itemsLabel="videos" />

        {reviewedCount > 0 && (
          <p role="status" className="flex items-center gap-1 border-b border-border px-4 py-2 text-xs text-green-400">
            <Check className="h-3.5 w-3.5" />
            Saved {reviewedCount} video{reviewedCount !== 1 ? "s" : ""} and removed{" "}
            {reviewedCount !== 1 ? "them" : "it"} from the rows below.
            {reviewedCount === videoList.length && " No rows are left here."}
          </p>
        )}

        {/* Video list */}
        <div
          ref={videoListRef}
          tabIndex={-1}
          role="region"
          aria-label="Videos"
          className="divide-y divide-border focus:outline-none focus-visible:ring-1 focus-visible:ring-accent/40"
        >
          {visibleVideos.map((video) => (
            <TaggerVideoRow
              key={video.id}
              video={video}
              state={searchStates[video.id]}
              query={getSourceQuery(video, selectedSource)}
              onQueryChange={(q) => setQueryOverrides((prev) => ({ ...prev, [video.id]: q }))}
              scraperInputKind={getScraperInputKind(video, selectedSource)}
              onScraperInputKindChange={(inputKind) => handleScraperInputKindChange(video, selectedSource, inputKind)}
              onSearch={() => searchVideo(video)}
              onLoadSaved={(match) => loadSavedMatch(video.id, match)}
              savedMode={savedResults != null}
              queryEdited={Boolean(queryOverrides[video.id]?.trim())}
              onRefreshFromRemote={(endpoint, remoteId) => refreshVideoFromRemote(video, endpoint, remoteId)}
              onUpdateState={(update) => {
                if (
                  savedResults &&
                  typeof update === "object" &&
                  update.saved &&
                  !update.warning &&
                  !applyAllLocked.has(video.id)
                )
                  noteLeavingRow(video.id);
                updateSearchState(video.id, update);
              }}
              source={selectedSource}
              metadataServers={metadataServers}
              taggerConfig={taggerConfig}
              videoPreviewObjectFit={videoPreviewObjectFit}
              onNavigate={onNavigate}
              selected={selectedIds?.has(video.id) ?? false}
              selecting={selecting}
              onSelect={onSelect ? withOrderedToggle(onSelect, visibleVideoIds) : undefined}
              detailMode={mode === "detail"}
              onRegisterApply={registerApply}
              applyLocked={applyAllLocked.has(video.id)}
              onDismiss={mode === "bulk" ? () => dismissVideo(video.id) : undefined}
              resolveRelations={resolveRelations}
            />
          ))}
        </div>
      </div>
    </MatchConfidenceContext.Provider>
  );
}

/* ── Video Tagger Row ── */

interface TaggerVideoRowProps {
  video: Video;
  state?: VideoSearchState;
  query: string;
  onQueryChange: (q: string) => void;
  scraperInputKind: InputKind;
  onScraperInputKindChange: (inputKind: InputKind) => void;
  onSearch: () => void;
  /** Fetches the record of a stored match, so it can be reviewed. */
  onLoadSaved?: (match: UnifiedVideoMatch) => Promise<unknown>;
  /** The list shows stored results: a row searches only where they leave nothing to review. */
  savedMode?: boolean;
  /** The query box holds words the user typed, so the search looks for them. */
  queryEdited: boolean;
  onRefreshFromRemote: (endpoint: string, remoteId: string) => void | Promise<void>;
  /** A function of the latest state is for updates made after an await, when the row may have moved on. */
  onUpdateState: (update: SearchStateUpdate) => void;
  source?: TaggerSource;
  metadataServers: MetadataServer[];
  taggerConfig: TaggerConfig;
  videoPreviewObjectFit: EntityMediaFit;
  onNavigate?: (videoId: number) => void;
  selected?: boolean;
  selecting?: boolean;
  onSelect?: (videoId: number, options?: MultiSelectToggleOptions) => void;
  detailMode?: boolean;
  /**
   * Publishes this row's apply action so the toolbar's Apply all can drive it. The row owns the
   * request it would send, so bulk apply reuses that instead of rebuilding it from the outside.
   * Called with null when the row has nothing to apply.
   */
  onRegisterApply?: (videoId: number, apply: RowApply | null) => void;
  /** Apply all is applying this row: its search, result choice and review cannot change until it is done. */
  applyLocked?: boolean;
  /** Takes this row off the list for the rest of the visit. Absent when dismissing does not apply. */
  onDismiss?: () => void;
  /** The library lookup, shared by the page's rows. */
  resolveRelations: (request: ResolveScrapeRelationsRequest) => Promise<ResolveScrapeRelationsResult>;
}

function TaggerVideoRow({
  video,
  state,
  query,
  onQueryChange,
  scraperInputKind,
  onScraperInputKindChange,
  onSearch,
  onLoadSaved,
  savedMode = false,
  queryEdited,
  onRefreshFromRemote,
  onUpdateState,
  source,
  metadataServers,
  taggerConfig,
  videoPreviewObjectFit,
  onNavigate,
  selected = false,
  selecting = false,
  onSelect,
  detailMode = false,
  onRegisterApply,
  applyLocked = false,
  onDismiss,
  resolveRelations,
}: TaggerVideoRowProps) {
  const file = video.files.find((candidate) => candidate.id === video.primaryFileId);
  const [refreshBusyEndpoint, setRefreshBusyEndpoint] = useState<string | null>(null);
  const savedResult = state?.savedResult;
  // Nothing is left to decide on these, so they take one line until the person asks for the match.
  const wasApplied = savedResult?.outcome === "Applied" && state?.saved === true;
  const applied = wasApplied ? appliedMatch(savedResult, (state?.results ?? []) as SavedMatch[]) : undefined;
  const chosenMatch = state?.results?.[state.selectedIndex ?? 0];
  const linkQuestioned = savedResult != null && isLinkQuestioned(savedResult, (state?.results ?? []) as SavedMatch[]);
  // Only a new search can tell which of a questioned video's links the match replaces.
  const linkNeedsSearch = linkQuestioned && !replacesQuestionedLink(chosenMatch);
  const showSearch =
    !savedMode ||
    !savedResult ||
    (!state?.saved &&
      (state?.opened?.search ||
        (linkQuestioned
          ? linkNeedsSearch && !onlyLinkedLeft((state?.results ?? []) as SavedMatch[])
          : savedResult.outcome === "Failed" ||
            !state?.results?.some((result) => !result.rejected && !isUnlikelyMatch(result)))));
  const matchContext = useContext(MatchConfidenceContext);
  const handleRefreshFromRemote = async (endpoint: string, remoteId: string) => {
    setRefreshBusyEndpoint(endpoint);
    try {
      await onRefreshFromRemote(endpoint, remoteId);
    } finally {
      setRefreshBusyEndpoint(null);
    }
  };
  const queryClient = useQueryClient();
  // Resolve which scraper-returned tag/performer names already exist locally, using the same backend
  // matcher the apply path uses (exact name + blank disambiguation for performers). Metadata-server results already carry
  // correct existsLocally from their own search, so only scraper candidates are enriched below — except
  // a metadata-server tag the search found no match for, which is asked again: an alias linked since
  // the search matches it now, the same way the apply path will resolve it.
  // Only the selected result is reviewed and applied, so only its names are asked about: a result that
  // needs nothing does not wait for another's, and choosing another result asks about that one.
  const lookupResult = state?.results?.[state?.selectedIndex ?? 0];
  const relationNamesToResolve = useMemo(() => {
    const tags = new Set<string>();
    const performers = new Set<string>();
    const studios = new Set<string>();
    for (const r of lookupResult ? [lookupResult] : []) {
      if (r.sourceKind !== "scraper") {
        r.tagCandidates.filter((c) => !c.existsLocally).forEach((c) => tags.add(c.name));
        // Its search said no; another row may have created the studio since.
        if (r.studioCandidate && !r.studioCandidate.existsLocally) studios.add(r.studioCandidate.name);
        continue;
      }
      r.tagNames.forEach((name) => tags.add(name));
      r.performerNames.forEach((name) => performers.add(name));
      if (r.studioName) studios.add(r.studioName);
    }
    return { tags: [...tags], performers: [...performers], studios: [...studios] };
  }, [lookupResult]);
  const lookupKey = useMemo(() => relationLookupQueryKey(relationNamesToResolve), [relationNamesToResolve]);
  const lookupNeeded =
    relationNamesToResolve.tags.length > 0 ||
    relationNamesToResolve.performers.length > 0 ||
    relationNamesToResolve.studios.length > 0;
  const {
    data: resolvedRelations,
    isError: lookupErrored,
    isFetching: lookupFetching,
    errorUpdatedAt: lookupFailedAt,
    dataUpdatedAt: lookupAnsweredAt,
    refetch: retryLookup,
  } = useQuery({
    queryKey: lookupKey,
    queryFn: () => resolveRelations(relationNamesToResolve),
    enabled: lookupNeeded,
    staleTime: 30_000,
    // Offline, a paused lookup would read as still checking with nothing to do about it; failing shows
    // the Retry, and the lookup asks again by itself once the browser is back online.
    networkMode: "always",
    refetchOnWindowFocus: refetchAnsweredLookupOnFocus,
  });
  const lookupOutdated = useLookupAnsweredSinceSearch(state?.searchedAt, {
    queryKey: lookupKey,
    needed: lookupNeeded,
    data: resolvedRelations,
    dataUpdatedAt: lookupAnsweredAt,
    refetch: retryLookup,
  });
  const lookupAnswered = resolvedRelations !== undefined && !lookupOutdated;
  // The tags, performers and studio wait for the lookup's first answer for these names (a new search
  // asks again); a refetch after a link or an apply keeps the answer it replaces, so it does not hold
  // anything up. Until then the review cannot say what is new or what an alias lands on, and Apply
  // would send a guess.
  const relationLookup: RelationLookupState =
    !lookupNeeded || lookupAnswered ? "ready" : lookupErrored && !lookupFetching ? "failed" : "waiting";
  // A failed lookup being asked again. The query reads as pending again while it is, so a failure since its
  // last answer and the row's search is what says it failed; the row keeps the failure, and its Retry, on
  // screen until the answer.
  const lookupRetrying =
    lookupNeeded &&
    !lookupAnswered &&
    lookupFailedAt > Math.max(lookupAnsweredAt, state?.searchedAt ?? 0) &&
    lookupFetching;
  const { waitForLookup, lookupSettled } = useLookupWaiters(
    relationLookup,
    relationNamesToResolve,
    () => void retryLookup(),
  );
  const existingTagKeys = useMemo(
    () => new Set((resolvedRelations?.tags ?? []).map((m) => relationKey(m.input))),
    [resolvedRelations],
  );
  const existingPerformerKeys = useMemo(
    () => new Set((resolvedRelations?.performers ?? []).map((m) => relationKey(m.input))),
    [resolvedRelations],
  );
  const tagMatchInfo = useMemo(() => buildMatchInfo(resolvedRelations?.tags), [resolvedRelations]);
  // Absent until the lookup has answered for studios, so a scraped studio is never called new on a guess.
  const studioMatchInfo = useMemo(
    () => (resolvedRelations?.studios ? buildMatchInfo(resolvedRelations.studios) : undefined),
    [resolvedRelations],
  );
  const allowedGenderKeys = useMemo(
    () => buildAllowedGenderKeys(taggerConfig.performerGenders),
    [taggerConfig.performerGenders],
  );
  const enrichedResults = useMemo(() => {
    const results = state?.results;
    if (!results) return results;
    return results.map((r) =>
      r.sourceKind !== "scraper"
        ? // Only a metadata server states a performer's gender, so only its matches can be filtered by
          // one. Dropping the excluded performers here keeps the preview, its counts and the apply
          // request agreed on one list, and re-runs when the setting changes without a new search.
          // Only its performers carry remote ids, so only they can be linked to library ones.
          {
            ...withLinkedPerformers(filterMatchPerformersByGender(r, allowedGenderKeys), state?.linkedPerformers),
            tagCandidates: r.tagCandidates.map((c) =>
              c.existsLocally || !existingTagKeys.has(relationKey(c.name)) ? c : { ...c, existsLocally: true },
            ),
            studioCandidate: withLinkedStudio(
              r,
              studioFoundSinceSearch(r.studioCandidate, studioMatchInfo),
              state?.linkedStudio,
            ),
          }
        : {
            ...r,
            tagCandidates: r.tagCandidates.map((c) => ({
              ...c,
              existsLocally: existingTagKeys.has(relationKey(c.name)),
            })),
            performerCandidates: r.performerCandidates.map((c) => ({
              ...c,
              existsLocally: existingPerformerKeys.has(relationKey(c.name)),
            })),
            // Until the lookup answers, whether the library has the studio is unknown, not "no".
            studioCandidate: withLinkedStudio(
              r,
              r.studioCandidate && studioMatchInfo
                ? {
                    ...r.studioCandidate,
                    existsLocally: Object.hasOwn(studioMatchInfo, relationKey(r.studioCandidate.name)),
                  }
                : undefined,
              state?.linkedStudio,
            ),
          },
    );
  }, [
    state?.results,
    existingTagKeys,
    existingPerformerKeys,
    studioMatchInfo,
    allowedGenderKeys,
    state?.linkedStudio,
    state?.linkedPerformers,
  ]);
  const selectedResult = enrichedResults?.[state?.selectedIndex ?? 0];
  const coverComparison = useCoverComparison(video, selectedResult?.imageUrl);
  const videoLinkProps = createNestedRouteLinkProps<HTMLAnchorElement>({ page: "video", id: video.id }, () =>
    onNavigate?.(video.id),
  );
  const isScraperSource = source?.kind === "scraper";
  const isFragmentInput = isScraperSource && scraperInputKind === "fragment";
  const videoUrls = (video.urls ?? []).filter((url) => url.trim());
  const selectedUrlOption = videoUrls.includes(query) ? query : "__custom";
  const searchPlaceholder = isScraperSource
    ? scraperInputKind === "url"
      ? "Video URL..."
      : scraperInputKind === "fragment"
        ? "Fragment JSON..."
        : "Title or name..."
    : "Search query...";
  const textSearchLabel = isScraperSource
    ? "Search"
    : queryEdited
      ? "Search for this text"
      : "Search: by the linked record and fingerprints, then by title and file name. Type in the box to search for your own words.";

  // Builds this row's apply from what its review shows and sends it.
  const sendApply = (): Promise<Video | ScrapeAttempt> => {
    if (!selectedResult) throw new TaggerPreconditionError("No result selected");
    if (relationLookup !== "ready") throw new TaggerPreconditionError(LOOKUP_NOT_ANSWERED);
    const invalidEdits = invalidEditMessages(state?.fieldEdits);
    if (invalidEdits.length > 0) throw new TaggerPreconditionError(invalidEdits.join(" "));
    const collectionModes = getVideoCollectionModes(video, selectedResult, state, taggerConfig);
    const tagActions = buildVideoRelationActionMap(
      selectedResult.tagNames,
      getVideoTagNames(video),
      selectedResult.tagCandidates.filter((tag) => tag.existsLocally).map((tag) => tag.name),
      state?.excludedTags,
      state?.forceIncludedTags,
      !taggerConfig.onlyExistingTags,
      resultTagMatchInfo(selectedResult, tagMatchInfo),
    );
    const performerChoices = getPerformerChoices(selectedResult);
    const performerActions = buildVideoRelationActionMap(
      performerChoices.map((choice) => choice.key),
      getCurrentPerformerChoiceKeys(video, performerChoices),
      performerChoices.filter((choice) => choice.candidate.existsLocally).map((choice) => choice.key),
      state?.excludedPerformers,
      state?.forceIncludedPerformers,
      !taggerConfig.onlyExistingPerformers,
    );
    const excludedTags =
      collectionModes.tags === "skip"
        ? selectedResult.tagNames
        : selectedResult.tagNames.filter((name) => tagActions[relationKey(name)] === "exclude");
    if (selectedResult?.sourceKind === "scraper") {
      if (!selectedResult.scrapeAttemptId) throw new TaggerPreconditionError("No scraper attempt selected");
      return scrapeAttempts.apply(
        selectedResult.scrapeAttemptId,
        buildScraperVideoApplyRequest(
          selectedResult,
          video,
          state,
          taggerConfig,
          resultTagMatchInfo(selectedResult, tagMatchInfo),
        ),
      );
    }

    // Remote IDs keep same-name performer identities independent. Send every non-default choice so
    // an exclusion for one disambiguation can never affect another performer with the same name.
    const performerOverrides = performerChoices.flatMap((choice) => {
      const action = performerActions[relationKey(choice.key)] ?? "exclude";
      if (action === "exclude")
        return [{ remoteId: choice.candidate.remoteId, name: choice.candidate.name, action: "skip" }];
      if (action === "create")
        return [{ remoteId: choice.candidate.remoteId, name: choice.candidate.name, action: "create" }];
      if (choice.candidate.localId != null)
        return [
          {
            remoteId: choice.candidate.remoteId,
            name: choice.candidate.name,
            action: "existing",
            localId: choice.candidate.localId,
          },
        ];
      return [];
    });
    const tagOverrides = selectedResult.tagCandidates.some((tag) => tagActions[relationKey(tag.name)] === "create")
      ? selectedResult.tagCandidates
          .filter((t) => tagActions[relationKey(t.name)] === "create")
          .map((t) => ({ remoteId: t.remoteId, name: t.name, action: "create" }))
      : undefined;
    const linkedStudio = linkedStudioFor(selectedResult, state?.linkedStudio);
    const studioOverride = !selectedResult.studioCandidate
      ? undefined
      : linkedStudio
        ? {
            remoteId: selectedResult.studioCandidate.remoteId,
            name: selectedResult.studioCandidate.name,
            action: "existing",
            localId: linkedStudio.id,
          }
        : isStudioChosenForCreate(selectedResult, state?.createdStudio)
          ? {
              remoteId: selectedResult.studioCandidate.remoteId,
              name: selectedResult.studioCandidate.name,
              action: "create",
            }
          : undefined;

    const importReq: MetadataServerVideoImportRequest = {
      endpoint: selectedResult.endpoint,
      videoId: selectedResult?.id ?? "",
      sameSceneOn: selectedResult.alsoOn,
      reviewed: reviewedForImport(selectedResult as SavedMatch, (state?.results ?? []) as SavedMatch[]),
      replacesLinks: selectedResult.replacesLinks,
      setCoverImage: getVideoImageReplace(video, selectedResult, state, taggerConfig),
      // When the user explicitly chose Replace, overwrite even an explicitly set cover.
      overwriteExplicitCover: getVideoImageReplace(video, selectedResult, state, taggerConfig),
      setTags: collectionModes.tags !== "skip",
      setPerformers: collectionModes.performers !== "skip",
      setStudio: collectionModes.studio !== "skip",
      onlyExistingTags: taggerConfig.onlyExistingTags,
      onlyExistingPerformers: taggerConfig.onlyExistingPerformers,
      onlyExistingStudio: taggerConfig.onlyExistingStudio,
      markOrganized: taggerConfig.markOrganized,
      // The preview already dropped the excluded genders; send the same selection the filter above
      // used, so a performer it hides can never be written by the parts of the import the overrides
      // do not cover. Omitted, and only omitted, when nothing is filtered.
      performerGenders: allowedGenderKeys ? taggerConfig.performerGenders : undefined,
      excludedTagNames: excludedTags.length > 0 ? excludedTags : undefined,
      performerOverrides: performerOverrides.length > 0 ? performerOverrides : undefined,
      tagOverrides,
      studioOverride,
      fieldStrategies: buildVideoFieldStrategies(video, selectedResult, state, taggerConfig),
      ...relationshipEditFields(state),
    };
    return videos.importFromMetadataServer(video.id, importReq);
  };
  // Apply all can start a row whose lookup has not answered; the apply then waits for the answer and is
  // built from the review as it stands after it, not from the render that started it.
  const sendApplyRef = useRef(sendApply);
  useLayoutEffect(() => {
    sendApplyRef.current = sendApply;
  });
  const importMut = useMutation<
    Video | ScrapeAttempt,
    Error,
    { signal: AbortSignal; retryFailedLookup: boolean } | void
  >({
    mutationFn: async (batch) => {
      await waitForLookup(batch?.signal, batch?.retryFailedLookup ?? true);
      return sendApplyRef.current();
    },
    // The row and the Apply all summary both report this failure with the server's own wording, so
    // the app-wide notice would be a third, vaguer account of the same thing.
    meta: { suppressGlobalError: true },
    // A retry starts from a clean slate, so a stale reason cannot sit beside a fresh attempt.
    onMutate: () => onUpdateState({ error: undefined }),
    // React Query routes anything thrown in here to onError, which would report an import that has
    // already landed as a failure and invite the user to write it a second time. The whole body is
    // guarded, not just the refresh: a 204 makes `result` undefined, and reading a warning off it
    // would throw before the row was ever marked saved.
    onSuccess: async (result) => {
      try {
        const importWarnings =
          result && typeof result === "object" && "importWarnings" in result ? result.importWarnings : undefined;
        onUpdateState({
          saved: true,
          fieldEdits: undefined,
          warning: importWarnings && importWarnings.length > 0 ? importWarnings.join(" ") : undefined,
        });
        // A tag or performer this apply created is in the library now, so other rows offering the same
        // name ask again instead of calling it new.
        void queryClient.invalidateQueries({ queryKey: ["tagger-resolve-relations"] });
        await invalidateVideoMetadataQueries(queryClient, video.id);
      } catch {
        // The import itself succeeded, so the row stays saved and a stale list is the lesser problem.
        onUpdateState({ saved: true, fieldEdits: undefined });
      }
    },
    // Apply all deliberately swallows a rejection so one row cannot abandon the batch, so the reason
    // has to be recorded here: without this the row keeps its pending changes and looks untouched.
    onError: (err) => {
      // Cancelled before anything was sent: the row is as it was, and Apply all counts it as not attempted.
      if (err instanceof TaggerApplyCancelled) return;
      onUpdateState({ error: taggerFailureReason(err) });
    },
  });

  // mutateAsync keeps its identity across renders, so the registration only changes when whether this row
  // has something to apply does.
  const applyImport = importMut.mutateAsync;
  const canApply = Boolean(selectedResult) && !state?.saved;
  useEffect(() => {
    if (!onRegisterApply) return;
    onRegisterApply(
      video.id,
      canApply
        ? { lookupSettled, apply: (signal, retryFailedLookup) => applyImport({ signal, retryFailedLookup }) }
        : null,
    );
    return () => onRegisterApply(video.id, null);
  }, [applyImport, lookupSettled, onRegisterApply, video.id, canApply]);

  // With every server as the source, a submission goes to the server the row's chosen match is on, or
  // to the most preferred server when the row has none. The menu names it, so it is never a guess.
  const submitsToNamedServer = source?.kind === "metadata-server" && !source.endpoint;
  const submitEndpoint =
    source?.kind !== "metadata-server"
      ? undefined
      : source.endpoint ||
        (selectedResult?.sourceKind === "metadata-server" ? selectedResult.endpoint : undefined) ||
        preferredServerEndpoints(metadataServers)[0];
  const submitTarget =
    submitsToNamedServer && submitEndpoint ? ` to ${metadataServerLabel(submitEndpoint, metadataServers)}` : "";
  const normalizedSubmitEndpoint = normalizeEndpoint(submitEndpoint);
  const hasRemoteIdForEndpoint =
    Boolean(normalizedSubmitEndpoint) &&
    video.remoteIds.some((remote) => normalizeEndpoint(remote.endpoint) === normalizedSubmitEndpoint);
  const hasSavedMetadataServerMatchForEndpoint =
    Boolean(normalizedSubmitEndpoint) &&
    Boolean(state?.saved) &&
    selectedResult?.sourceKind === "metadata-server" &&
    normalizeEndpoint(selectedResult.endpoint) === normalizedSubmitEndpoint;
  const canSubmitFingerprints =
    source?.kind === "metadata-server" && (hasRemoteIdForEndpoint || hasSavedMetadataServerMatchForEndpoint);
  const shouldHighlightFingerprintSubmit = canSubmitFingerprints;

  const submitDraftMut = useMetadataServerDraftSubmit((endpoint) =>
    videos.submitMetadataServerDraft(video.id, endpoint),
  );

  const submitFingerprintsMut = useMutation<void, Error>({
    meta: { suppressGlobalError: true },
    mutationFn: () => {
      if (!submitEndpoint) throw new Error("Select a metadata-server source first.");
      return videos.submitFingerprints(video.id, submitEndpoint);
    },
  });

  return (
    <div data-video-row={video.id} className={`scroll-mt-32 px-3 py-2.5 ${selected ? "bg-accent/5" : ""}`}>
      {/* Wraps: thumbnail + title, the query beside them when there is room, and every result full width. */}
      <div className="flex flex-wrap items-center gap-x-3 gap-y-2">
        {onSelect && (
          <button
            type="button"
            onClick={(event) => onSelect(video.id, toggleOptionsFromEvent(event))}
            className={`flex h-5 w-5 shrink-0 items-center justify-center rounded border text-[10px] ${selected ? "border-accent bg-accent text-white" : selecting ? "border-accent/60 text-accent" : "border-border text-transparent hover:border-accent hover:text-accent"}`}
            aria-label={selected ? "Deselect video" : "Select video"}
            title={selected ? "Deselect" : "Select"}
          >
            <Check className="h-3 w-3" />
          </button>
        )}
        {/* Video preview */}
        <a
          {...videoLinkProps}
          className="video-card-preview-trigger group/video flex min-w-0 flex-[1_1_14rem] items-center gap-2.5"
          title={`Open video ${video.title || file?.basename || "Untitled"}`}
        >
          <div className="w-24 shrink-0">
            <VideoPreviewThumbnail
              streamFallback={savedMode}
              video={video}
              fit={videoPreviewObjectFit}
              surface="list"
              coverWidth={640}
              className="rounded bg-card"
            >
              {file && file.duration > 0 && (
                <span className="video-specs-overlay absolute bottom-0.5 right-0.5 z-[5] rounded bg-black/70 px-0.5 text-[8px] text-white transition-opacity">
                  {formatDuration(file.duration)}
                </span>
              )}
            </VideoPreviewThumbnail>
          </div>
          <div className="flex min-w-0 flex-col">
            <span className="truncate text-xs font-medium leading-snug text-accent group-hover/video:underline">
              {video.title || file?.basename || "Untitled"}
            </span>
            <span className="truncate text-[11px] leading-snug text-muted">
              {[video.studioName, file && getResolutionLabel(file.width, file.height)].filter(Boolean).join(" · ")}
            </span>
          </div>
        </a>

        {wasApplied && (
          <AppliedResearchLine
            result={savedResult}
            match={applied}
            videoTitle={video.title}
            remoteUrl={(applied && remoteMatchUrl(applied)) ?? undefined}
            serverName={applied && (applied.serverName || metadataServerLabel(applied.endpoint, metadataServers ?? []))}
            open={state?.opened?.applied ?? false}
            onOpenChange={(open) => onUpdateState({ opened: { ...state?.opened, applied: open } })}
          />
        )}

        {savedResult && !state?.saved && (
          <SavedResearchStatus
            result={savedResult}
            matches={(state?.results ?? []) as SavedMatch[]}
            selected={selectedResult as SavedMatch | undefined}
          />
        )}

        {/* Search + Results: laid out by the row's own flex so the query can sit beside the title */}
        <div className="contents">
          {/* Locked while Apply all applies the row: a new search would replace what is being applied. */}
          <fieldset disabled={applyLocked} className="contents">
            {detailMode && (
              <div className="w-full">
                <RemoteRefreshButtons
                  remoteIds={video.remoteIds}
                  servers={metadataServers}
                  busyEndpoint={refreshBusyEndpoint}
                  onRefresh={handleRefreshFromRemote}
                />
              </div>
            )}
            {isScraperSource && (
              <div className="flex w-full flex-wrap items-center gap-1.5">
                <select
                  value={scraperInputKind}
                  onChange={(event) => onScraperInputKindChange(event.target.value as InputKind)}
                  className="bg-input border border-border rounded px-2 py-1 text-xs text-foreground focus:outline-none focus:border-accent"
                >
                  <option value="url" disabled={!supportsScrapeKind(source.scraper, "url")}>
                    URL
                  </option>
                  <option value="name" disabled={!supportsScrapeKind(source.scraper, "name")}>
                    Title
                  </option>
                  <option value="fragment" disabled={!supportsScrapeKind(source.scraper, "fragment")}>
                    Fragment
                  </option>
                </select>
                {scraperInputKind === "url" && videoUrls.length > 0 ? (
                  <select
                    value={selectedUrlOption}
                    onChange={(event) => {
                      if (event.target.value !== "__custom") {
                        onQueryChange(event.target.value);
                      }
                    }}
                    className="min-w-0 max-w-full flex-1 bg-input border border-border rounded px-2 py-1 text-xs text-foreground focus:outline-none focus:border-accent"
                  >
                    <option value="__custom">Custom URL</option>
                    {videoUrls.map((url) => (
                      <option key={url} value={url}>
                        {url}
                      </option>
                    ))}
                  </select>
                ) : null}
              </div>
            )}
            {/* Search input — inline and compact */}
            <div
              hidden={!showSearch}
              className={`${showSearch ? "flex" : "hidden"} min-w-0 flex-[1_1_100%] gap-1.5 md:flex-[1_1_22rem]`}
            >
              {isFragmentInput ? (
                <textarea
                  value={query}
                  onChange={(e) => onQueryChange(e.target.value)}
                  rows={detailMode ? 8 : 3}
                  placeholder={searchPlaceholder}
                  className="flex-1 min-w-0 bg-input border border-border rounded pl-2 pr-2 py-1 font-mono text-xs text-foreground focus:outline-none focus:border-accent placeholder:text-muted"
                />
              ) : (
                <input
                  type="text"
                  value={query}
                  onChange={(e) => onQueryChange(e.target.value)}
                  onKeyDown={(e) => e.key === "Enter" && onSearch()}
                  placeholder={searchPlaceholder}
                  className="flex-1 min-w-0 bg-input border border-border rounded pl-2 pr-2 py-1 text-xs text-foreground focus:outline-none focus:border-accent placeholder:text-muted"
                />
              )}
              <button
                type="button"
                onClick={onSearch}
                disabled={state?.loading}
                aria-label={isScraperSource || queryEdited ? textSearchLabel : "Search"}
                title={textSearchLabel}
                // Stretch to the one-line input's height; beside the multi-line fragment box, stay compact at the top.
                className={`flex shrink-0 items-center rounded bg-accent px-2 py-1 text-white hover:bg-accent-hover disabled:opacity-60 ${
                  isFragmentInput ? "h-fit" : ""
                }`}
              >
                {state?.loading ? <Loader2 className="h-3.5 w-3.5 animate-spin" /> : <Search className="h-3.5 w-3.5" />}
              </button>
              {(source?.kind === "metadata-server" || onDismiss) && (
                // The rare actions live behind one menu so the row shows its query and its search and nothing more.
                <DismissibleMenu className="relative shrink-0">
                  <summary
                    role="button"
                    aria-label="More actions"
                    title="More actions"
                    className={`flex h-full cursor-pointer list-none items-center rounded border px-1.5 text-muted hover:text-foreground [&::-webkit-details-marker]:hidden ${
                      shouldHighlightFingerprintSubmit
                        ? "border-accent/40 bg-accent/10 text-accent"
                        : "border-border bg-surface"
                    }`}
                  >
                    <MoreHorizontal className="h-3.5 w-3.5" />
                  </summary>
                  <div className="styled-dropdown-panel absolute right-0 z-30 mt-1 w-64 overflow-hidden rounded border border-border bg-card shadow-xl">
                    {onDismiss && (
                      // Sets the whole video aside for now. Rejecting one candidate is "Not a match", on the candidate.
                      <button
                        type="button"
                        onClick={(event) => {
                          event.currentTarget.closest("details")?.removeAttribute("open");
                          onDismiss();
                        }}
                        title="Take this video off the list for this visit. It is back the next time the Tagger is opened."
                        className="flex w-full items-center gap-2 px-3 py-2 text-left text-xs text-foreground hover:bg-surface"
                      >
                        <EyeOff className="h-3.5 w-3.5 text-muted" />
                        Hide this video for now
                      </button>
                    )}
                    {source?.kind === "metadata-server" && (
                      <>
                        <button
                          type="button"
                          onClick={(event) => {
                            event.currentTarget.closest("details")?.removeAttribute("open");
                            submitFingerprintsMut.mutate();
                          }}
                          disabled={submitFingerprintsMut.isPending || !canSubmitFingerprints}
                          title={
                            canSubmitFingerprints
                              ? "Submit your fingerprints for this video to the metadata server"
                              : "Link this video to a metadata-server entry before submitting fingerprints"
                          }
                          className={`flex w-full items-center gap-2 px-3 py-2 text-left text-xs hover:bg-surface disabled:opacity-60 ${
                            shouldHighlightFingerprintSubmit ? "text-accent" : "text-foreground"
                          }`}
                        >
                          {submitFingerprintsMut.isPending ? (
                            <Loader2 className="h-3.5 w-3.5 animate-spin" />
                          ) : (
                            <Upload className="h-3.5 w-3.5 text-muted" />
                          )}
                          Submit fingerprints{submitTarget}
                        </button>
                        <button
                          type="button"
                          onClick={(event) => {
                            event.currentTarget.closest("details")?.removeAttribute("open");
                            submitDraftMut.submitDraft(submitEndpoint);
                          }}
                          disabled={submitDraftMut.isPending}
                          title="Submit this video as a draft entry to the metadata server"
                          className="flex w-full items-center gap-2 px-3 py-2 text-left text-xs text-foreground hover:bg-surface disabled:opacity-60"
                        >
                          {submitDraftMut.isPending ? (
                            <Loader2 className="h-3.5 w-3.5 animate-spin" />
                          ) : (
                            <CloudUpload className="h-3.5 w-3.5 text-muted" />
                          )}
                          Submit as draft{submitTarget}
                        </button>
                      </>
                    )}
                  </div>
                </DismissibleMenu>
              )}
            </div>
          </fieldset>

          {submitFingerprintsMut.isError && (
            <p className="w-full text-xs text-red-400">
              <AlertCircle className="w-3 h-3 inline mr-1" />
              {submitFingerprintsMut.error.message}
            </p>
          )}
          {submitFingerprintsMut.isSuccess && (
            <p className="w-full text-xs text-green-400">
              <Check className="w-3 h-3 inline mr-1" />
              Fingerprints submitted to the metadata server.
            </p>
          )}
          {submitDraftMut.isError && (
            <p className="w-full text-xs text-red-400">
              <AlertCircle className="w-3 h-3 inline mr-1" />
              {submitDraftMut.error.message}
            </p>
          )}
          {submitDraftMut.isSuccess && (
            <p className="w-full text-xs text-green-400">
              <Check className="w-3 h-3 inline mr-1" />
              {submitDraftMut.data.draftUrl ? (
                <>
                  Video draft submitted.{" "}
                  <a
                    href={submitDraftMut.data.draftUrl}
                    target="_blank"
                    rel="noopener noreferrer"
                    className="inline-flex items-center gap-1 text-accent hover:underline"
                  >
                    Open draft
                    <ExternalLink className="h-3 w-3" />
                  </a>
                </>
              ) : (
                <>Video draft submitted{submitDraftMut.data.draftId ? ` (${submitDraftMut.data.draftId})` : ""}.</>
              )}
            </p>
          )}

          {/* Error */}
          {state?.error && (
            <p className="w-full text-xs text-red-400">
              <AlertCircle className="w-3 h-3 inline mr-1" />
              {state.error}
            </p>
          )}

          {savedResult && !state?.saved && (
            <SavedResearchNotes
              result={savedResult}
              matches={(state?.results ?? []) as SavedMatch[]}
              selected={selectedResult as SavedMatch | undefined}
            />
          )}
          {savedResult && !state?.saved && matchContext && (state?.results?.length ?? 0) > 0 && (
            <SavedMatchActions
              matches={state!.results as SavedMatch[]}
              linkQuestioned={linkQuestioned}
              ruledOut={state?.ruledOut}
              locked={applyLocked || importMut.isPending}
              onSetRejected={(matches, rejected) => matchContext.setRejected(video.id, matches, rejected)}
              onRuledOutChange={(ruledOut) => onUpdateState({ ruledOut })}
              onSearchAgain={
                showSearch ? undefined : () => onUpdateState({ opened: { ...state?.opened, search: true } })
              }
            />
          )}
          {savedMode && !savedResult && !state?.results && !state?.loading && (
            <p className="w-full text-xs text-muted">No stored result. Start Research to look for a match.</p>
          )}

          {wasApplied && state?.opened?.applied && (
            <AppliedMatchDetails
              result={savedResult}
              match={applied}
              matches={(state.results ?? []) as SavedMatch[]}
              loadFailed={applied != null && state.failedRecords?.[matchKey(applied)] != null}
              loading={applied != null && (state.loadingRecords?.includes(matchKey(applied)) ?? false)}
              onLoad={() => {
                if (applied) void onLoadSaved?.(applied).catch(() => undefined);
              }}
            />
          )}

          {/* No results */}
          {state?.results && state.results.length === 0 && savedResult?.outcome !== "Failed" && !wasApplied && (
            <p className="w-full text-xs text-muted">No matches found.</p>
          )}

          {/* Results */}
          {state?.results && state.results.length > 0 && !wasApplied && (
            <TaggerResults
              video={video}
              results={enrichedResults ?? state.results}
              tagMatchInfo={tagMatchInfo}
              studioMatchInfo={studioMatchInfo}
              selectedIndex={state.selectedIndex ?? 0}
              locked={applyLocked}
              onSelect={(i) =>
                onUpdateState(
                  i === (state.selectedIndex ?? 0)
                    ? { selectedIndex: i }
                    : {
                        selectedIndex: i,
                        picked: true,
                        fieldStrategies: undefined,
                        collectionModes: undefined,
                        excludedPerformers: undefined,
                        excludedTags: undefined,
                        forceIncludedPerformers: undefined,
                        forceIncludedTags: undefined,
                        createdStudio: undefined,
                        linkedStudio: undefined,
                        linkedPerformers: undefined,
                        tagEdits: undefined,
                        performerEdits: undefined,
                      },
                )
              }
              onSave={
                savedResult && (linkNeedsSearch || selectedResult?.rejected) ? undefined : () => importMut.mutate()
              }
              // A failure is on the match already.
              onLoadSaved={(match) => void onLoadSaved?.(match).catch(() => undefined)}
              loadingRecords={state.loadingRecords}
              failedRecords={state.failedRecords}
              opened={state.opened ?? {}}
              onOpenedChange={(opened) => onUpdateState({ opened })}
              saving={importMut.isPending}
              saved={state.saved}
              localDuration={file?.duration}
              excludedPerformers={state.excludedPerformers ?? new Set()}
              excludedTags={state.excludedTags ?? new Set()}
              forceIncludedPerformers={state.forceIncludedPerformers ?? new Set()}
              forceIncludedTags={state.forceIncludedTags ?? new Set()}
              createdStudio={state.createdStudio}
              linkedPerformers={state.linkedPerformers}
              fieldStrategies={
                selectedResult ? getVideoFieldStrategies(video, selectedResult, state, taggerConfig) : {}
              }
              collectionModes={
                selectedResult ? getVideoCollectionModes(video, selectedResult, state, taggerConfig) : {}
              }
              onFieldStrategyChange={(field, strategy) => {
                if (!selectedResult) return;
                onUpdateState({
                  // Only the field the person changed: the others keep following the settings and the video.
                  fieldStrategies: { ...state.fieldStrategies, [field]: strategy },
                });
              }}
              onCollectionModeChange={(field, mode) => {
                if (!selectedResult) return;
                onUpdateState({
                  // Only the field the person changed: the others keep following their defaults, including a
                  // studio skipped only while it waits for Create.
                  collectionModes: { ...state.collectionModes, [field]: mode },
                });
              }}
              onTogglePerformer={(names) => {
                // Several chips can change in one review action, so every toggle lands in one state update.
                const forceIncluded = new Set(state.forceIncludedPerformers ?? []);
                const excluded = new Set(state.excludedPerformers ?? []);
                for (const name of Array.isArray(names) ? names : [names]) {
                  const perf =
                    selectedResult == null
                      ? undefined
                      : getPerformerChoices(selectedResult).find((choice) => choice.key === name)?.candidate;
                  const willSkipByDefault = taggerConfig.onlyExistingPerformers && perf && !perf.existsLocally;
                  const target = willSkipByDefault ? forceIncluded : excluded;
                  if (target.has(name)) target.delete(name);
                  else target.add(name);
                }
                onUpdateState({ forceIncludedPerformers: forceIncluded, excludedPerformers: excluded });
              }}
              onToggleTag={(names) => {
                const forceIncluded = new Set(state.forceIncludedTags ?? []);
                const excluded = new Set(state.excludedTags ?? []);
                for (const name of Array.isArray(names) ? names : [names]) {
                  const tag = selectedResult?.tagCandidates.find((t) => t.name === name);
                  const willSkipByDefault = taggerConfig.onlyExistingTags && tag && !tag.existsLocally;
                  const target = willSkipByDefault ? forceIncluded : excluded;
                  if (target.has(name)) target.delete(name);
                  else target.add(name);
                }
                onUpdateState({ forceIncludedTags: forceIncluded, excludedTags: excluded });
              }}
              onLinkTag={async (scrapedName, tag) => {
                // Appended on the server: a whole-list write could drop an alias another row, or an edit of
                // the tag elsewhere, saved in the meantime. A name the tag already has is a no-op there.
                await tags.addAlias(tag.id, scrapedName);
                // Linking is a choice to use the tag, whatever was decided about the name as a new one.
                const forget = (names?: Set<string>) =>
                  new Set([...(names ?? [])].filter((name) => relationKey(name) !== relationKey(scrapedName)));
                onUpdateState((latest) => ({
                  excludedTags: forget(latest?.excludedTags),
                  forceIncludedTags: forget(latest?.forceIncludedTags),
                }));
                void queryClient.invalidateQueries({ queryKey: ["tags"] });
                void queryClient.invalidateQueries({ queryKey: ["tag", tag.id] });
                // Every row asks again, so the same name scraped for another video matches too.
                await queryClient.invalidateQueries({ queryKey: ["tagger-resolve-relations"] });
              }}
              onLinkPerformer={(choiceKey, performer) => {
                // Linking is a choice to use the performer, whatever was decided about the scraped one as new.
                const forget = (keys?: Set<string>) => new Set([...(keys ?? [])].filter((key) => key !== choiceKey));
                onUpdateState((latest) => ({
                  linkedPerformers: {
                    ...latest?.linkedPerformers,
                    [choiceKey]: {
                      id: performer.id,
                      label: performer.secondaryLabel
                        ? `${performer.label} ${performer.secondaryLabel}`
                        : performer.label,
                    },
                  },
                  excludedPerformers: forget(latest?.excludedPerformers),
                  forceIncludedPerformers: forget(latest?.forceIncludedPerformers),
                }));
              }}
              onCreateStudio={() => {
                if (!selectedResult) return;
                onUpdateState({
                  createdStudio: relationKey(selectedResult.studioName ?? ""),
                  collectionModes: {
                    ...state.collectionModes,
                    studio: "replace",
                  },
                });
              }}
              onLinkStudio={async (studio, rememberAlias) => {
                const scrapedName = selectedResult?.studioName;
                if (!scrapedName) return;
                if (rememberAlias) {
                  // Appended on the server, as a tag's alias is; the lookup then matches the studio for every row.
                  await studios.addAlias(studio.id, scrapedName);
                  void queryClient.invalidateQueries({ queryKey: ["studios"] });
                  void queryClient.invalidateQueries({ queryKey: ["studio", studio.id] });
                }
                onUpdateState((latest) => ({
                  linkedStudio: rememberAlias
                    ? latest?.linkedStudio
                    : { key: relationKey(scrapedName), id: studio.id, name: studio.label },
                  collectionModes: { ...latest?.collectionModes, studio: "replace" },
                }));
                if (rememberAlias) await queryClient.invalidateQueries({ queryKey: ["tagger-resolve-relations"] });
              }}
              tagEdits={state.tagEdits}
              performerEdits={state.performerEdits}
              onRelationshipEditsChange={(key, edits) =>
                onUpdateState(key === "tags" ? { tagEdits: edits } : { performerEdits: edits })
              }
              fieldEdits={state.fieldEdits}
              onFieldEdit={(key, value) =>
                onUpdateState((latest) => ({ fieldEdits: withFieldEdit(latest?.fieldEdits, key, value) }))
              }
              onCustomFieldEdit={(definition, change) =>
                onUpdateState((latest) => ({
                  fieldEdits: withCustomFieldEdit(latest?.fieldEdits, definition, change),
                }))
              }
              taggerConfig={taggerConfig}
              coverComparison={coverComparison}
              relationLookup={relationLookup}
              lookupRetrying={lookupRetrying}
              // One failed request fails every row that shared it, so Retry asks again for all of them.
              onRetryLookup={() =>
                void queryClient.refetchQueries({
                  queryKey: ["tagger-resolve-relations"],
                  type: "active",
                  predicate: (query) => query.state.status === "error",
                })
              }
            />
          )}

          {state?.searchWarning && (
            <div role="status" className="flex w-full items-start gap-1 text-xs text-amber-300">
              <AlertCircle className="mt-0.5 h-3.5 w-3.5 shrink-0" />
              <span>{state.searchWarning}</span>
            </div>
          )}
          {/* Saved indicator */}
          {state?.saved && savedResult?.outcome !== "Applied" && (
            <div className="flex w-full items-center gap-1 text-xs text-green-400">
              <Check className="w-3.5 h-3.5" />
              Saved successfully
            </div>
          )}
          {state?.warning && (
            <div className="flex w-full items-start gap-1 text-xs text-amber-300">
              <AlertCircle className="mt-0.5 h-3.5 w-3.5 shrink-0" />
              <span>Saved with warnings: {state.warning}</span>
            </div>
          )}
        </div>
      </div>
    </div>
  );
}

/* ── Tagger Results ── */

interface TaggerResultsProps {
  /** Apply all is applying the row: the selected result, its review and Apply cannot change. */
  locked?: boolean;
  video: Video;
  results: UnifiedVideoMatch[];
  tagMatchInfo?: Record<string, string>;
  studioMatchInfo?: Record<string, string>;
  selectedIndex: number;
  onSelect: (index: number) => void;
  onSave?: () => void;
  onLoadSaved?: (match: UnifiedVideoMatch) => void;
  loadingRecords?: string[];
  failedRecords?: Record<string, string>;
  /** The folded matches open with one click each; for a stored result that also fetches their records. */
  opened: OpenedMatches;
  onOpenedChange: (opened: OpenedMatches) => void;
  saving?: boolean;
  saved?: boolean;
  localDuration?: number;
  excludedPerformers: Set<string>;
  excludedTags: Set<string>;
  forceIncludedPerformers: Set<string>;
  forceIncludedTags: Set<string>;
  createdStudio?: string;
  linkedPerformers?: Record<string, LinkedPerformer>;
  fieldStrategies: Record<string, VideoFieldStrategy>;
  collectionModes: Record<string, CollectionMode>;
  onFieldStrategyChange: (field: string, strategy: VideoFieldStrategy) => void;
  onCollectionModeChange: (field: string, mode: CollectionMode) => void;
  onTogglePerformer: (names: string | string[]) => void;
  onToggleTag: (names: string | string[]) => void;
  onLinkTag?: TaggerReviewInput["onLinkTag"];
  onLinkPerformer?: TaggerReviewInput["onLinkPerformer"];
  onCreateStudio: () => void;
  onLinkStudio: NonNullable<TaggerReviewInput["onLinkStudio"]>;
  tagEdits?: TaggerRelationshipEdits;
  performerEdits?: TaggerRelationshipEdits;
  onRelationshipEditsChange: (key: TaggerRelationshipKey, edits: TaggerRelationshipEdits) => void;
  fieldEdits?: TaggerFieldEdits;
  onFieldEdit: TaggerFieldEditing["onEdit"];
  onCustomFieldEdit: TaggerFieldEditing["onEditCustomField"];
  taggerConfig: TaggerConfig;
  /** Whether the library lookup the tags, performers and studio depend on has answered. */
  relationLookup: RelationLookupState;
  lookupRetrying: boolean;
  onRetryLookup: () => void;
  /** Pixel verdict on the selected result's cover; absent until it has been asked for and answered. */
  coverComparison?: VideoCoverComparison;
}

function TaggerResults({
  video,
  results,
  tagMatchInfo,
  studioMatchInfo,
  selectedIndex,
  onSelect,
  onSave,
  onLoadSaved,
  loadingRecords,
  failedRecords,
  opened,
  onOpenedChange,
  saving,
  saved,
  localDuration,
  excludedPerformers,
  excludedTags,
  forceIncludedPerformers,
  forceIncludedTags,
  createdStudio,
  linkedPerformers,
  fieldStrategies,
  collectionModes,
  onFieldStrategyChange,
  onCollectionModeChange,
  onTogglePerformer,
  onToggleTag,
  onLinkTag,
  onLinkPerformer,
  onCreateStudio,
  onLinkStudio,
  tagEdits,
  performerEdits,
  onRelationshipEditsChange,
  fieldEdits,
  onFieldEdit,
  onCustomFieldEdit,
  taggerConfig,
  coverComparison,
  relationLookup,
  lookupRetrying,
  onRetryLookup,
  locked = false,
}: TaggerResultsProps) {
  const current = results[selectedIndex] ? selectedIndex : 0;
  const showUnlikely = opened.unlikely ?? false;
  // A match chosen from the full cards below becomes the review at the top of the row, which may be off
  // screen by then, so the page follows it.
  const reviewRef = useRef<HTMLDivElement>(null);
  const followChoice = useRef(false);
  useEffect(() => {
    if (!followChoice.current) return;
    followChoice.current = false;
    const review = reviewRef.current;
    if (review && review.getBoundingClientRect().top < 0) review.scrollIntoView({ block: "start" });
  }, [current]);
  const unlikelyCount = results.filter(isUnlikelyMatch).length;
  const shown = (result: UnifiedVideoMatch) => showUnlikely || !isUnlikelyMatch(result);
  const row = (result: UnifiedVideoMatch, i: number) => (
    <TaggerResultRow
      key={`${result.endpoint}-${result.id}`}
      video={video}
      result={result}
      tagMatchInfo={tagMatchInfo}
      studioMatchInfo={studioMatchInfo}
      isSelected={i === current}
      showSelector={results.length > 1}
      onClick={() => {
        if (locked) return;
        followChoice.current = i !== current;
        onSelect(i);
      }}
      onSave={i === current ? onSave : undefined}
      onLoadSaved={onLoadSaved && !(i === current && saved) ? () => onLoadSaved(result) : undefined}
      loadingSaved={loadingRecords?.includes(matchKey(result))}
      loadFailure={failedRecords?.[matchKey(result)]}
      saving={i === current ? saving : false}
      locked={locked}
      saved={saved}
      localDuration={localDuration}
      excludedPerformers={excludedPerformers}
      excludedTags={excludedTags}
      forceIncludedPerformers={forceIncludedPerformers}
      forceIncludedTags={forceIncludedTags}
      createdStudio={createdStudio}
      linkedPerformers={linkedPerformers}
      fieldStrategies={fieldStrategies}
      collectionModes={collectionModes}
      onFieldStrategyChange={i === current ? onFieldStrategyChange : undefined}
      onCollectionModeChange={i === current ? onCollectionModeChange : undefined}
      onTogglePerformer={i === current ? onTogglePerformer : undefined}
      onToggleTag={i === current ? onToggleTag : undefined}
      onLinkTag={i === current ? onLinkTag : undefined}
      onLinkPerformer={i === current ? onLinkPerformer : undefined}
      onCreateStudio={i === current ? onCreateStudio : undefined}
      onLinkStudio={i === current ? onLinkStudio : undefined}
      tagEdits={tagEdits}
      performerEdits={performerEdits}
      onRelationshipEditsChange={i === current ? onRelationshipEditsChange : undefined}
      fieldEdits={fieldEdits}
      onFieldEdit={onFieldEdit}
      onCustomFieldEdit={onCustomFieldEdit}
      taggerConfig={taggerConfig}
      coverComparison={i === current ? coverComparison : undefined}
      relationLookup={relationLookup}
      lookupRetrying={lookupRetrying}
      onRetryLookup={onRetryLookup}
    />
  );
  const others = results.map((result, i) => ({ result, i })).filter(({ result, i }) => i !== current && shown(result));
  const likelyOthers = others.filter(({ result }) => !isUnlikelyMatch(result));
  const unlikelyOthers = others.filter(({ result }) => isUnlikelyMatch(result));
  // The chosen match is the review; the alternatives stay one click away instead of stacking below it.
  return (
    <div className="flex w-full flex-col gap-1.5">
      {results[current] && shown(results[current]) ? (
        <div ref={reviewRef} className="scroll-mt-32">
          {row(results[current], current)}
        </div>
      ) : null}
      {likelyOthers.length > 0 && (
        <>
          <button
            type="button"
            aria-expanded={opened.others ?? false}
            onClick={() => onOpenedChange({ ...opened, others: !opened.others })}
            className="inline-flex items-center gap-1 self-start px-1 text-xs text-accent hover:underline"
          >
            {likelyOthers.length} other {likelyOthers.length === 1 ? "match" : "matches"}
            <ChevronDown className={`h-3.5 w-3.5 transition-transform ${opened.others ? "rotate-180" : ""}`} />
          </button>
          {opened.others ? likelyOthers.map(({ result, i }) => row(result, i)) : null}
        </>
      )}
      {unlikelyCount > 0 && (
        <button
          type="button"
          aria-expanded={showUnlikely}
          onClick={() => onOpenedChange({ ...opened, unlikely: !showUnlikely })}
          className="self-start px-1 text-xs text-muted hover:text-foreground hover:underline"
        >
          {showUnlikely
            ? `Hide ${unlikelyCount === 1 ? "the unlikely match" : `the ${unlikelyCount} unlikely matches`}`
            : `${unlikelyCount} unlikely ${unlikelyCount === 1 ? "match" : "matches"} hidden (under ${UNLIKELY_MATCH_PERCENT}% sure). Show`}
        </button>
      )}
      {unlikelyOthers.map(({ result, i }) => row(result, i))}
    </div>
  );
}

/**
 * How sure Cove is that a candidate is the video, the evidence behind that, and the way to say it is
 * not the video at all.
 */
function MatchConfidence({
  videoId,
  result,
  locked,
}: {
  videoId: number;
  result: MetadataServerVideoMatch;
  locked: boolean;
}) {
  const context = useContext(MatchConfidenceContext);
  return (
    <ConfidenceBadge
      result={result}
      subject="video"
      minConfidence={context?.minConfidence}
      locked={locked}
      onSetRejected={context ? (rejected) => context.setRejected(videoId, [result], rejected) : undefined}
    />
  );
}

function durationDifference(seconds: number) {
  const gap = Math.abs(seconds);
  if (gap < 1) return "exact";
  const rounded = Math.round(gap);
  const amount =
    rounded < 60
      ? `${rounded}s`
      : rounded < 600
        ? `${Math.floor(rounded / 60)} min ${rounded % 60}s`
        : `${Math.round(gap / 60)} min`;
  return `${amount} ${seconds > 0 ? "longer" : "shorter"} than your file`;
}

function TaggerResultRow({
  video,
  result,
  tagMatchInfo,
  studioMatchInfo,
  isSelected,
  showSelector,
  onClick,
  onSave,
  onLoadSaved,
  loadingSaved = false,
  loadFailure,
  saving,
  locked = false,
  saved,
  localDuration,
  excludedPerformers,
  excludedTags,
  forceIncludedPerformers,
  forceIncludedTags,
  createdStudio,
  linkedPerformers,
  fieldStrategies,
  collectionModes,
  onFieldStrategyChange,
  onCollectionModeChange,
  onTogglePerformer,
  onToggleTag,
  onLinkTag,
  onLinkPerformer,
  onCreateStudio,
  onLinkStudio,
  tagEdits,
  performerEdits,
  onRelationshipEditsChange,
  fieldEdits,
  onFieldEdit,
  onCustomFieldEdit,
  taggerConfig,
  coverComparison,
  relationLookup,
  lookupRetrying,
  onRetryLookup,
}: {
  video: Video;
  result: UnifiedVideoMatch;
  tagMatchInfo?: Record<string, string>;
  studioMatchInfo?: Record<string, string>;
  isSelected: boolean;
  showSelector: boolean;
  onClick: () => void;
  onSave?: () => void;
  onLoadSaved?: () => void;
  loadingSaved?: boolean;
  /** Why the stored match's record could not be fetched. */
  loadFailure?: string;
  saving?: boolean;
  locked?: boolean;
  saved?: boolean;
  localDuration?: number;
  excludedPerformers: Set<string>;
  excludedTags: Set<string>;
  forceIncludedPerformers: Set<string>;
  forceIncludedTags: Set<string>;
  createdStudio?: string;
  linkedPerformers?: Record<string, LinkedPerformer>;
  fieldStrategies: Record<string, VideoFieldStrategy>;
  collectionModes: Record<string, CollectionMode>;
  onFieldStrategyChange?: (field: string, strategy: VideoFieldStrategy) => void;
  onCollectionModeChange?: (field: string, mode: CollectionMode) => void;
  onTogglePerformer?: (names: string | string[]) => void;
  onToggleTag?: (names: string | string[]) => void;
  onLinkTag?: TaggerReviewInput["onLinkTag"];
  onLinkPerformer?: TaggerReviewInput["onLinkPerformer"];
  onCreateStudio?: () => void;
  onLinkStudio?: TaggerReviewInput["onLinkStudio"];
  tagEdits?: TaggerRelationshipEdits;
  performerEdits?: TaggerRelationshipEdits;
  onRelationshipEditsChange?: (key: TaggerRelationshipKey, edits: TaggerRelationshipEdits) => void;
  fieldEdits?: TaggerFieldEdits;
  onFieldEdit: TaggerFieldEditing["onEdit"];
  onCustomFieldEdit: TaggerFieldEditing["onEditCustomField"];
  taggerConfig: TaggerConfig;
  coverComparison?: VideoCoverComparison;
  relationLookup: RelationLookupState;
  lookupRetrying: boolean;
  onRetryLookup: () => void;
}) {
  const metadataServers = useOptionalAppConfig()?.config?.scraping?.metadataServers;
  // Accept-all is the common case, so the review opens as a list of facts; the full side-by-side
  // rows are one click away for per-item chips and hand edits.
  const [adjusting, setAdjusting] = useState(false);
  const [linkingStudio, setLinkingStudio] = useState(false);
  const [openEdits, setOpenEdits] = useState<ReadonlySet<string>>(() => new Set());
  const customFieldDefinitions = useCustomFieldDefinitions("video").data;
  const editing: TaggerFieldEditing = {
    edits: fieldEdits,
    customFields: editableCustomFields(customFieldDefinitions),
    pinnedCustomFields: taggerConfig.customFields,
    onEditCustomField: onCustomFieldEdit,
    open: openEdits,
    onOpenChange: (key, open) =>
      setOpenEdits((keys) => new Set(open ? [...keys, key] : [...keys].filter((entry) => entry !== key))),
    onEdit: onFieldEdit,
  };
  const invalidEdits = invalidEditMessages(fieldEdits);
  // When the failure line goes while its Retry has focus, focus moves on to Apply rather than dropping to
  // the page with the button that had it.
  const applyButtonRef = useRef<HTMLButtonElement>(null);
  const focusApply = useRef(false);
  useEffect(() => {
    if (!focusApply.current) return;
    focusApply.current = false;
    applyButtonRef.current?.focus();
  });
  const durationDiff = localDuration != null && result.duration != null ? result.duration - localDuration : undefined;
  const currentTagNames = getVideoTagNames(video);
  const performerChoices = getPerformerChoices(result);
  const performerChoiceKeys = performerChoices.map((choice) => choice.key);
  const currentPerformerChoiceKeys = getCurrentPerformerChoiceKeys(video, performerChoices);
  const existingTagNames = result.tagCandidates.filter((tag) => tag.existsLocally).map((tag) => tag.name);
  const existingPerformerChoiceKeys = performerChoices
    .filter((choice) => choice.candidate.existsLocally)
    .map((choice) => choice.key);
  const matchInfo = resultTagMatchInfo(result, tagMatchInfo);
  const tagActions = buildVideoRelationActionMap(
    result.tagNames,
    currentTagNames,
    existingTagNames,
    excludedTags,
    forceIncludedTags,
    !taggerConfig.onlyExistingTags,
    matchInfo,
  );
  const performerActions = buildVideoRelationActionMap(
    performerChoiceKeys,
    currentPerformerChoiceKeys,
    existingPerformerChoiceKeys,
    excludedPerformers,
    forceIncludedPerformers,
    !taggerConfig.onlyExistingPerformers,
  );
  const lookupNote = lookupWaitingNote(relationLookup);
  // A stored match knows its title, studio and date; the rest is filled in from its server.
  const savedOnly = result.saved != null && !result.saved.loaded;
  // An alternative with its record is shown in full, in a quieter card than the review.
  const showRecord = !isSelected && !savedOnly;
  // Which current tags only an extension applied (and so cannot be removed here) is detail data that
  // list entries leave out, so the row being reviewed reads its video's detail.
  const { data: detailVideo } = useQuery({
    queryKey: ["video", video.id],
    queryFn: () => videos.get(video.id),
    enabled: isSelected && !savedOnly,
  });
  const sourceName =
    result.serverName ||
    (result.endpoint ? metadataServerLabel(result.endpoint, metadataServers ?? []) : "the scraper");
  const remoteUrl = remoteMatchUrl(result);
  const reviewInput: TaggerReviewInput = {
    video: detailVideo ?? video,
    result,
    sourceName,
    metadataServers,
    fieldStrategies,
    imageReplace: (fieldStrategies.image ?? defaultVideoImageStrategy(video, result, taggerConfig)) === "overwrite",
    replacesScene: replacesQuestionedLink(result),
    coverComparison,
    collectionModes,
    // A metadata server's search already placed its performers; only its unmatched tags, and a studio it
    // did not find, are asked about. A scraper's tags, performers and studio all come from the lookup.
    relationsWaiting: lookupNote
      ? result.sourceKind === "scraper"
        ? { tags: lookupNote, performers: lookupNote, studio: lookupNote }
        : result.studioCandidate && !result.studioCandidate.existsLocally
          ? { tags: lookupNote, studio: lookupNote }
          : { tags: lookupNote }
      : undefined,
    studioIsNew: result.studioCandidate != null && !result.studioCandidate.existsLocally,
    createStudio: willCreateStudio(result, createdStudio, taggerConfig),
    studioMatchName: resultStudioMatchName(result, studioMatchInfo),
    onCreateStudio,
    onLinkStudio,
    linkingStudio,
    onLinkingStudioChange: setLinkingStudio,
    createMissingTags: !taggerConfig.onlyExistingTags,
    createMissingPerformers: !taggerConfig.onlyExistingPerformers,
    currentTagNames,
    existingTagNames,
    tagActions,
    tagMatchInfo: matchInfo,
    onLinkTag,
    onCollectionModeChange,
    performerChoices,
    currentPerformerChoiceKeys,
    performerActions,
    // A scraper's performers have no remote ids to link a library performer to.
    onLinkPerformer: result.sourceKind === "scraper" ? undefined : onLinkPerformer,
    linkedPerformerLabels:
      result.sourceKind === "scraper" || !linkedPerformers
        ? undefined
        : Object.fromEntries(Object.entries(linkedPerformers).map(([key, performer]) => [key, performer.label])),
    tagEdits,
    performerEdits,
    editing,
    incomingStudioId: result.studioCandidate?.localId,
  };
  const review = isSelected && detailVideo && !savedOnly ? buildTaggerReview(reviewInput) : null;
  const summary = review ? summarizeDiff(review.fields, review.source, review.target, review.selection) : null;
  const handleSelectionChange = (next: DiffSelection) => {
    if (!review) return;
    applyTaggerSelectionChange(reviewInput, review.selection, next, {
      onFieldStrategyChange,
      onCollectionModeChange,
      onToggleTag,
      onTogglePerformer,
      onRelationshipEditsChange,
    });
  };
  const matchedAlgorithms = [...new Set(result.fingerprintAlgorithms.map((algorithm) => algorithm.toUpperCase()))];
  // The run saw which fingerprints matched; the record alone, fetched by its id, does not say.
  const savedFingerprints = result.saved ? savedFingerprintNote(result) : undefined;
  const fingerprintsMatch = result.matchCount > 0 || savedFingerprints != null;
  const fingerprintNote = savedFingerprints
    ? savedFingerprints
    : result.fingerprints.length === 0
      ? null
      : result.matchCount > 0
        ? `${result.matchCount} fingerprint ${result.matchCount === 1 ? "match" : "matches"}${
            matchedAlgorithms.length ? ` (${matchedAlgorithms.join(", ")})` : ""
          }`
        : "No fingerprint matches";
  const identity = [result.studioName, result.date].filter(Boolean).join(" · ");
  const facts = [
    ...(isSelected
      ? []
      : [
          identity || null,
          result.code ? (
            <span key="code" className="font-mono text-muted">
              {result.code}
            </span>
          ) : null,
        ]),
    result.duration != null ? (
      <span key="duration">
        {formatDuration(result.duration)}
        {/* A fact, not a verdict: what the duration says about the match is part of the confidence. */}
        {durationDiff != null && <span className="text-muted"> {durationDifference(durationDiff)}</span>}
      </span>
    ) : null,
    fingerprintNote ? (
      <span
        key="fingerprints"
        title={
          result.fingerprints.length > 0
            ? `Remote fingerprints: ${[...new Set(result.fingerprints.map((fp) => fp.algorithm.toUpperCase()))].join(", ")}`
            : undefined
        }
        className={`inline-flex items-center gap-1 ${fingerprintsMatch ? "text-green-400" : "text-muted"}`}
      >
        <Fingerprint className="h-3 w-3" />
        {fingerprintNote}
      </span>
    ) : null,
    result.alsoOn && result.alsoOn.length > 0
      ? `Also on ${[...new Set(result.alsoOn.map((other) => other.serverName))].join(", ")}`
      : null,
    result.saved?.foundAt ? (
      <span key="found" title="Later runs did not ask this server, or got no answer from it.">
        Found earlier, on {formatDate(result.saved.foundAt)}
      </span>
    ) : null,
    !isSelected && !showRecord && performerChoices.length > 0
      ? performerChoices.map((choice) => choice.label).join(", ")
      : null,
  ].filter(Boolean);

  return (
    <div
      onClick={onClick}
      className={`rounded-lg border transition-colors ${
        isSelected
          ? "border-accent/70 bg-card"
          : locked
            ? "border-border bg-surface"
            : "cursor-pointer border-border bg-surface hover:border-accent/50"
      } ${showRecord ? "border-dashed" : ""}`}
    >
      {/* Header: what matched, in one line of facts */}
      <div className="flex flex-wrap items-center gap-2.5 px-3 py-2">
        {showSelector &&
          (isSelected ? (
            <div
              aria-hidden="true"
              className="flex h-4 w-4 shrink-0 items-center justify-center rounded-full border-2 border-accent"
            >
              <div className="h-2 w-2 rounded-full bg-accent" />
            </div>
          ) : (
            // The keyboard's way to choose this match. Its click bubbles to the row, which chooses it,
            // so the title's source link is not nested inside a button.
            <button
              type="button"
              aria-label={`Use ${result.title || "this match"}`}
              aria-disabled={locked || undefined}
              className="h-4 w-4 shrink-0 rounded-full border-2 border-border focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-accent aria-disabled:cursor-not-allowed aria-disabled:opacity-50"
            />
          ))}
        {!isSelected && result.imageUrl && (
          <LoadedImage
            src={result.imageUrl}
            alt=""
            className={`shrink-0 rounded object-cover ${showRecord ? "h-24 w-[10.5rem] self-start" : "h-9 w-16"}`}
            loading="lazy"
          />
        )}
        {isSelected && review ? (
          <CoverPanel
            review={review}
            onChange={handleSelectionChange}
            disabled={saving || locked}
            coverComparison={coverComparison}
          />
        ) : null}
        <div className="min-w-0 flex-1 self-start">
          <p
            className={`text-foreground ${
              isSelected
                ? "text-base font-semibold leading-snug"
                : `text-[13px] font-semibold ${remoteUrl ? "" : "truncate"}`
            }`}
          >
            {remoteUrl ? (
              // The row selects on click; following the link only opens the source page.
              <a
                href={remoteUrl}
                target="_blank"
                rel="noopener noreferrer"
                // A scraper is not a site; its link goes to the page it returned, so the title names that host.
                title={
                  result.sourceKind === "scraper" ? `Open on ${new URL(remoteUrl).hostname}` : `Open on ${sourceName}`
                }
                onClick={(event) => event.stopPropagation()}
                // An alternative's title truncates on its own, so the ellipsis never hides the new-tab icon.
                className={`${isSelected ? "" : "inline-flex max-w-full items-center"} hover:text-accent hover:underline focus-visible:outline-hidden focus-visible:underline`}
              >
                <span className={isSelected ? undefined : "min-w-0 truncate"}>{result.title || "Untitled"}</span>
                <ExternalLink aria-hidden="true" className="ml-1 inline h-3 w-3 shrink-0 align-baseline text-muted" />
                {/* The space sits outside the hidden text, where name computation keeps it. */}{" "}
                <span className="sr-only">(opens in new tab)</span>
              </a>
            ) : (
              result.title || "Untitled"
            )}
          </p>
          {isSelected && identity ? <p className="text-sm text-secondary">{identity}</p> : null}
          <div className="mt-0.5 flex flex-wrap items-center gap-x-2.5 gap-y-0.5 text-[11px] text-secondary">
            {facts.map((fact, index) => (
              <span key={index} className="min-w-0 truncate">
                {fact}
              </span>
            ))}
          </div>
          {result.confidence != null ? (
            <MatchConfidence videoId={video.id} result={result} locked={Boolean(locked || saving)} />
          ) : null}
        </div>
      </div>

      {showRecord && (
        <div className="border-t border-border">
          <MatchRecord match={result} />
          {!saved && !result.rejected && (
            <div className="flex justify-end border-t border-border px-3 py-2">
              {/* The click bubbles to the card, which chooses the match. */}
              <button
                type="button"
                disabled={locked}
                className="rounded border border-border bg-input px-3 py-1.5 text-xs font-medium text-foreground hover:border-accent/50 disabled:opacity-60"
              >
                Review this match instead
              </button>
            </div>
          )}
        </div>
      )}

      {savedOnly && onLoadSaved && (
        <div className="flex flex-wrap items-center justify-end gap-3 border-t border-border bg-surface/60 px-3 py-2">
          {loadFailure && !loadingSaved ? (
            <p role="alert" className="mr-auto text-xs text-red-400">
              {loadFailure}
            </p>
          ) : null}
          <button
            type="button"
            onClick={(event) => {
              event.stopPropagation();
              onLoadSaved();
            }}
            disabled={loadingSaved || locked}
            className="flex items-center gap-1.5 rounded bg-accent px-3 py-1.5 text-xs font-medium text-white hover:bg-accent-hover disabled:opacity-60"
          >
            {loadingSaved && <Loader2 className="h-3.5 w-3.5 animate-spin" />}
            {loadingSaved ? "Loading details…" : "Load details"}
          </button>
        </div>
      )}

      {/* Expanded review — only for the selected result */}
      {review && !saved && (
        <div className="border-t border-border" onClick={(event) => event.stopPropagation()}>
          {adjusting ? (
            <div className="px-3 py-3">
              <MetadataDiff
                fields={review.fields}
                source={review.source}
                target={review.target}
                value={review.selection}
                onChange={handleSelectionChange}
                disabled={saving || locked}
              />
            </div>
          ) : (
            <div className="py-1">
              <MetadataDiffSummary
                tickable
                // The cover has its own panel, so it is not a row here — except when it is unchanged,
                // where it belongs among the unchanged labels the footer is already counting it in.
                fields={review.fields.filter(
                  (field) => field.key !== "image" || scalarStatus(field, review.source, review.target) === "identical",
                )}

                source={review.source}
                target={review.target}
                value={review.selection}
                onChange={handleSelectionChange}
                disabled={saving || locked}
              />
            </div>
          )}
          {/* Summary reads left to right; the actions that act on it are grouped at the right edge. */}
          <div className="flex flex-wrap items-center gap-x-3 gap-y-2 border-t border-border bg-surface/60 px-3 py-2">
            {onSave && (relationLookup === "failed" || lookupRetrying) ? (
              <LookupFailureLine
                retrying={lookupRetrying}
                onRetry={onRetryLookup}
                onFocusedRemoval={() => {
                  focusApply.current = true;
                }}
              />
            ) : null}
            {summary ? <ChangeSummaryLine changes={summary.changes} /> : null}
            <div className="ml-auto flex items-center gap-3">
              <EditAnotherField
                video={video}
                shown={review.fields.filter(
                  (field) => !isFoldedField(field, review.source, review.target, review.selection),
                )}
                editing={editing}
                disabled={saving || locked}
              />
              <button
                type="button"
                aria-expanded={adjusting}
                onClick={() => setAdjusting((current) => !current)}
                className="text-xs text-accent hover:underline"
              >
                {adjusting ? "Done adjusting" : "Adjust…"}
              </button>
              {onSave && (
                <button
                  ref={applyButtonRef}
                  onClick={onSave}
                  disabled={saving || locked || relationLookup !== "ready" || invalidEdits.length > 0}
                  title={invalidEdits.length > 0 ? invalidEdits.join(" ") : undefined}
                  className="flex items-center gap-1.5 rounded px-4 py-1.5 text-xs font-medium bg-green-600 text-white hover:bg-green-500 disabled:opacity-60"
                >
                  {saving || relationLookup === "waiting" ? (
                    <Loader2 className="w-3.5 h-3.5 animate-spin" />
                  ) : (
                    <Check className="w-3.5 h-3.5" />
                  )}
                  {relationLookup === "waiting"
                    ? "Checking library…"
                    : summary?.changeCount
                      ? `Apply ${summary.changeCount} ${summary.changeCount === 1 ? "change" : "changes"}`
                      : "Apply"}
                </button>
              )}
            </div>
          </div>
        </div>
      )}
    </div>
  );
}

/** The video's cover decision, read from the review and shown through the shared cover panel. */
function CoverPanel({
  review,
  onChange,
  disabled,
  coverComparison,
}: {
  review: ReturnType<typeof buildTaggerReview>;
  onChange: (next: DiffSelection) => void;
  disabled?: boolean;
  coverComparison?: VideoCoverComparison;
}) {
  const field = review.fields.find((entry) => entry.key === "image");
  if (!field) return null;
  return (
    <ReviewCoverPanel
      status={scalarStatus(field, review.source, review.target)}
      note={coverComparisonNote(coverComparison)}
      chosen={review.selection.image === "source" ? "source" : "target"}
      currentUrl={review.target.values.image ? String(review.target.values.image) : null}
      candidates={[String(review.source.values.image ?? "")]}
      incomingLabel={review.source.sentenceLabel ?? review.source.label}
      onChoose={(side) => onChange({ ...review.selection, image: side })}
      disabled={disabled}
    />
  );
}

export { UNLIKELY_MATCH_PERCENT, confidenceTone };
