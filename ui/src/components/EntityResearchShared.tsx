import { useCallback, useMemo, useRef, useState } from "react";
import { ChevronDown, ChevronUp, Undo2, X } from "lucide-react";
import type { MatchServerRecord, MatchSignal, MetadataServer } from "../api/types";
import { useAppConfig } from "../state/AppConfigContext";
import {
  loadIdentifyPreferences,
  mergeSourceOrder,
  metadataServerSourceEndpoint,
  metadataServerSources,
  saveIdentifyPreferences,
  type IdentifySource,
} from "./identifyPreferences";
import { SourceOrderList } from "./SourceOrderList";
import { DismissibleMenu } from "./TaggerShared";

/**
 * What the Taggers share for Research, whatever they tag: the confidence of a candidate and the
 * evidence behind it, "not a match", the servers that are asked and their order, and Apply all.
 */

/** The source that asks every configured metadata server and folds the same record into one result. */
export const ALL_METADATA_SERVERS = "*";

/** What a candidate from Research carries, on a video, performer, studio or tag match alike. */
export interface ScoredMatch {
  endpoint: string;
  id: string;
  /** 0 to 1; absent on a result that did not come from Research (a scraper's, a refresh by id). */
  confidence?: number;
  signals?: MatchSignal[];
  rejected?: boolean;
  alsoOn?: MatchServerRecord[];
}

/**
 * The servers Research asks, in the order it prefers them: the ones switched on in the server list the
 * Taggers and the Research dialog share. The first server that holds a record is the one its fields come from.
 */
export function preferredServerEndpoints(metadataServers: MetadataServer[]): string[] {
  return metadataServerSources(metadataServers, loadIdentifyPreferences().sources)
    .filter((source) => source.enabled)
    .map(metadataServerSourceEndpoint);
}

/** A candidate the user marked as not a match counts as zero, whatever the evidence said. */
export function effectiveConfidence(result: Pick<ScoredMatch, "confidence" | "rejected">): number | undefined {
  return result.rejected ? 0 : result.confidence;
}

/**
 * Below this a match is left out of the list until asked for. Measured on 4,072 videos with a known
 * scene, searched by text alone: of the candidates under 1%, one in a thousand was the right scene; of
 * those from 1% up, most were. A match marked "not a match" is not hidden: a person put it there.
 */
export const UNLIKELY_MATCH_PERCENT = 1;

export function isUnlikelyMatch(result: Pick<ScoredMatch, "confidence" | "rejected">): boolean {
  return result.confidence != null && !result.rejected && result.confidence * 100 < UNLIKELY_MATCH_PERCENT;
}

/**
 * The colour a confidence is shown in: bright green where a match is all but certain, through darker
 * green, yellow and orange as it falls, and grey at 50% or lower, where a candidate is as likely
 * wrong as right. `applies` is the same tone filled in, for a row Apply all would take.
 */
const CONFIDENCE_TONES = [
  { from: 95, tone: "border-green-400/60 text-green-400", applies: "bg-green-400/10" },
  { from: 85, tone: "border-green-600/60 text-green-600", applies: "bg-green-600/10" },
  { from: 70, tone: "border-yellow-400/50 text-yellow-400", applies: "bg-yellow-400/10" },
  { from: 51, tone: "border-orange-400/50 text-orange-400", applies: "bg-orange-400/10" },
  { from: 0, tone: "border-border text-secondary", applies: "bg-surface" },
];

export function confidenceTone(percent: number, applies: boolean): string {
  const band = CONFIDENCE_TONES.find((candidate) => percent >= candidate.from) ?? CONFIDENCE_TONES[4];
  return applies ? `${band.tone} ${band.applies}` : band.tone;
}

/**
 * How sure Cove is that a candidate is the item, the evidence behind that, and the way to say it is
 * not the item at all.
 */
export function ConfidenceBadge({
  result,
  subject,
  minConfidence,
  onSetRejected,
  locked = false,
}: {
  result: Pick<ScoredMatch, "confidence" | "rejected" | "signals">;
  /** The row is being applied, so its candidates stay as they are until it is done. */
  locked?: boolean;
  /** What is being matched, in the singular: "video", "performer", "studio", "tag". */
  subject: string;
  /** 0 to 1: the confidence at which Apply all applies a row. Absent where nothing can be applied in bulk. */
  minConfidence?: number;
  /** Records, or takes back, that the candidate is not this item. Rejects when the server refuses. */
  onSetRejected?: (rejected: boolean) => Promise<void>;
}) {
  const [open, setOpen] = useState(false);
  const [busy, setBusy] = useState(false);
  const [error, setError] = useState<string>();
  const confidence = effectiveConfidence(result) ?? 0;
  const percent = Math.floor(confidence * 100);
  const reachesThreshold = minConfidence != null && confidence >= minConfidence;
  const signals = result.signals ?? [];

  const toggleRejected = async () => {
    if (!onSetRejected) return;
    setBusy(true);
    setError(undefined);
    try {
      await onSetRejected(!result.rejected);
    } catch (err) {
      setError(err instanceof Error ? err.message : "The change could not be saved.");
    } finally {
      setBusy(false);
    }
  };

  return (
    // The row selects on click; these controls act on the candidate without choosing it.
    <div className="mt-1 text-[11px]" onClick={(event) => event.stopPropagation()}>
      <div className="flex flex-wrap items-center gap-2">
        <button
          type="button"
          aria-expanded={open}
          onClick={() => setOpen((current) => !current)}
          title={open ? "Hide the evidence" : "Show the evidence behind this confidence"}
          className={`inline-flex items-center gap-1 rounded border px-1.5 py-0.5 font-medium focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-accent ${
            result.rejected ? "border-border text-muted" : confidenceTone(percent, reachesThreshold)
          }`}
        >
          {result.rejected ? "Marked not a match" : `${percent}% sure`}
          {open ? <ChevronUp className="h-3 w-3" /> : <ChevronDown className="h-3 w-3" />}
        </button>
        {onSetRejected ? (
          <button
            type="button"
            onClick={() => void toggleRejected()}
            disabled={busy || locked}
            title={
              result.rejected
                ? `Let this candidate be matched to the ${subject} again`
                : `This is a different ${subject}. Research will never apply it to this one.`
            }
            className={`inline-flex items-center gap-1 rounded border border-border bg-surface px-1.5 py-0.5 font-medium text-secondary focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-accent disabled:opacity-50 ${
              result.rejected
                ? "hover:border-accent/40 hover:text-foreground"
                : "hover:border-red-500/40 hover:text-red-400"
            }`}
          >
            {result.rejected ? <Undo2 className="h-3 w-3" /> : <X className="h-3 w-3" />}
            {result.rejected ? "Undo" : "Not a match"}
          </button>
        ) : null}
        {error ? (
          <span role="alert" className="text-red-400">
            {error}
          </span>
        ) : null}
      </div>
      {open ? (
        signals.length > 0 ? (
          <ul className="mt-1 space-y-0.5" aria-label="Evidence">
            {signals.map((signal, index) => (
              <li key={`${signal.key}-${index}`} className="flex items-baseline gap-1.5">
                <span
                  aria-hidden="true"
                  className={`w-2 shrink-0 text-center ${
                    signal.weight > 0 ? "text-green-400" : signal.weight < 0 ? "text-red-400" : "text-muted"
                  }`}
                >
                  {signal.weight > 0 ? "+" : signal.weight < 0 ? "−" : "·"}
                </span>
                <span className="text-secondary">
                  <span className="sr-only">
                    {signal.weight > 0 ? "Supports: " : signal.weight < 0 ? "Against: " : ""}
                  </span>
                  {signal.label}
                  {signal.detail ? <span className="text-muted"> — {signal.detail}</span> : null}
                </span>
              </li>
            ))}
          </ul>
        ) : (
          <p className="mt-1 text-muted">No evidence was recorded for this candidate.</p>
        )
      ) : null}
    </div>
  );
}

/** "Also on B, C" for a record other servers hold too; nothing when it is on one server. */
export function alsoOnLabel(result: Pick<ScoredMatch, "alsoOn">): string | null {
  return result.alsoOn && result.alsoOn.length > 0
    ? `Also on ${[...new Set(result.alsoOn.map((other) => other.serverName))].join(", ")}`
    : null;
}

/** One sentence naming the servers a search could not ask, so an incomplete result is not read as complete. */
export function sourceErrorsWarning(sourceErrors: { source: string; message: string }[]): string | undefined {
  if (sourceErrors.length === 0) return undefined;
  return `Could not ask ${sourceErrors.map((error) => `${error.source} (${error.message})`).join("; ")}.`;
}

/**
 * The servers to ask and their order. Remembered with the Research dialog's sources, so a run asks
 * the servers a Tagger showed, in the same order, whichever Tagger last changed them.
 */
export function useServerChoices(metadataServers: MetadataServer[]) {
  const [version, setVersion] = useState(0);
  const choices = useMemo<IdentifySource[]>(
    () => metadataServerSources(metadataServers, loadIdentifyPreferences().sources),
    // The version changes when the list is saved, which is when the remembered order changes.
    // eslint-disable-next-line react-hooks/exhaustive-deps
    [metadataServers, version],
  );
  const save = useCallback((next: IdentifySource[]) => {
    const saved = loadIdentifyPreferences();
    saveIdentifyPreferences({ ...saved, sources: mergeSourceOrder(saved.sources, next) });
    setVersion((current) => current + 1);
  }, []);
  const endpoints = useMemo(
    () => choices.filter((choice) => choice.enabled).map(metadataServerSourceEndpoint),
    [choices],
  );
  return { choices, save, endpoints };
}

/** The menu beside the "All metadata servers" source: which servers are asked, and in what order. */
export function ServerOrderMenu({
  choices,
  onChange,
  record,
}: {
  choices: IdentifySource[];
  onChange: (next: IdentifySource[]) => void;
  /** What one server holds, in the singular: "scene", "performer", "studio", "tag". */
  record: string;
}) {
  return (
    <DismissibleMenu className="relative">
      <summary
        role="button"
        title={`Choose which metadata servers are asked and which is preferred when several hold the same ${record}`}
        className="flex cursor-pointer list-none items-center gap-1 rounded border border-border bg-input px-2 py-1 text-xs text-foreground hover:border-accent/40 [&::-webkit-details-marker]:hidden"
      >
        {choices.filter((choice) => choice.enabled).length} of {choices.length} servers
        <ChevronDown className="h-3 w-3 text-muted" />
      </summary>
      <div className="styled-dropdown-panel absolute left-0 z-30 mt-1 w-72 rounded border border-border bg-card p-3 shadow-xl">
        <p className="mb-2 text-xs text-muted">
          Servers to ask, in order of preference. When several hold the same {record}, its fields come from the first.
          Research runs use the same list.
        </p>
        <SourceOrderList compact sources={choices} onChange={onChange} />
        {!choices.some((choice) => choice.enabled) && (
          <p className="mt-2 text-xs text-muted">Switch on at least one server to search.</p>
        )}
      </div>
    </DismissibleMenu>
  );
}

/** The line under a row's results that brings back the matches too unlikely to list. */
export function UnlikelyMatchesToggle({
  count,
  shown,
  onToggle,
}: {
  count: number;
  shown: boolean;
  onToggle: () => void;
}) {
  if (count === 0) return null;
  return (
    <button
      type="button"
      onClick={onToggle}
      className="self-start px-1 text-xs text-muted hover:text-foreground hover:underline"
    >
      {shown
        ? `Hide ${count === 1 ? "the unlikely match" : `the ${count} unlikely matches`}`
        : `${count} unlikely ${count === 1 ? "match" : "matches"} hidden (under ${UNLIKELY_MATCH_PERCENT}% sure). Show`}
    </button>
  );
}

/** Runs `fn` over the items a few at a time; a cancelled run starts no further item. */
export async function runWithConcurrency<T>(
  items: T[],
  fn: (item: T) => Promise<void>,
  limit: number,
  signal?: AbortSignal,
): Promise<void> {
  let index = 0;
  const workers = Array.from({ length: Math.min(limit, items.length) }, async () => {
    while (index < items.length) {
      if (signal?.aborted) return;
      const itemIndex = index++;
      await fn(items[itemIndex]);
    }
  });
  await Promise.all(workers);
}

/** Percent. Starts at the confidence a Research run applies at, so Apply all is no bolder than the job. */
export function useApplyMinConfidence() {
  const { config } = useAppConfig();
  return useState(() => config?.scraping?.identifyDefaults?.autoApplyMinConfidence ?? 95);
}

/** What a row needs to be applied by Apply all: its selected result is unsaved and sure enough. */
export function applyAllCandidate<TMatch extends ScoredMatch>(
  state: { results?: TMatch[]; selectedIndex?: number; saved?: boolean; loading?: boolean } | undefined,
  minConfidencePercent: number,
): TMatch | undefined {
  if (!state || state.saved || state.loading || !state.results || state.results.length === 0) return undefined;
  const selected = state.results[state.selectedIndex ?? 0] ?? state.results[0];
  // Only a scored match is applied in bulk here: the confidence is what says it is safe to.
  const confidence = effectiveConfidence(selected);
  return confidence != null && confidence >= minConfidencePercent / 100 ? selected : undefined;
}

/**
 * Whether "Only show these" hides a row: it was searched, is not saved, and nothing it found reaches
 * the confidence asked for (percent). A row not searched yet stays, so Search all still has rows to
 * search, and so does one whose results carry no confidence (a scraper's), which cannot be judged.
 * The best candidate decides, not the selected one, so choosing another candidate does not make the
 * row vanish under the cursor.
 */
export function hiddenBelowConfidence<TMatch extends ScoredMatch>(
  state: { results?: TMatch[]; saved?: boolean; loading?: boolean } | undefined,
  minConfidencePercent: number,
): boolean {
  if (!state || state.loading || state.saved || !state.results) return false;
  let best = -1;
  for (const result of state.results) {
    const confidence = effectiveConfidence(result);
    if (confidence == null) return false;
    best = Math.max(best, confidence);
  }
  return best < minConfidencePercent / 100;
}

const APPLY_ALL_CONCURRENCY = 3;

/**
 * Apply all for a Tagger: applies each target in turn, a few at a time, and says afterwards how many
 * were applied and how many failed. Each row keeps its own error; this only counts them.
 */
export function useApplyAll<TTarget>(applyOne: (target: TTarget) => Promise<void>) {
  const [busy, setBusy] = useState(false);
  const [notice, setNotice] = useState<string>();
  const abortRef = useRef<AbortController | null>(null);

  const apply = useCallback(
    async (targets: TTarget[]) => {
      const controller = new AbortController();
      abortRef.current = controller;
      setBusy(true);
      setNotice(undefined);
      let applied = 0;
      const reasons: string[] = [];
      await runWithConcurrency(
        targets,
        async (target) => {
          try {
            await applyOne(target);
            applied++;
          } catch (err) {
            reasons.push(err instanceof Error ? err.message : "The import failed.");
          }
        },
        APPLY_ALL_CONCURRENCY,
        controller.signal,
      );
      const notAttempted = targets.length - applied - reasons.length;
      if (reasons.length > 0 || notAttempted > 0) {
        const parts = [`Applied ${applied}`];
        if (reasons.length > 0) parts.push(`failed ${reasons.length}`);
        if (notAttempted > 0) parts.push(`not attempted ${notAttempted}`);
        const distinct = [...new Set(reasons)];
        setNotice(
          `${controller.signal.aborted ? "Cancelled. " : ""}${parts.join(", ")}.${distinct.length > 0 ? ` ${distinct.slice(0, 3).join(" ")}` : ""}`,
        );
      }
      abortRef.current = null;
      setBusy(false);
    },
    [applyOne],
  );
  const cancel = useCallback(() => abortRef.current?.abort(), []);
  const clearNotice = useCallback(() => setNotice(undefined), []);
  return { busy, notice, apply, cancel, clearNotice };
}

/** The notice an Apply all leaves when not every row was applied. */
export function ApplyAllNotice({ notice, onDismiss }: { notice?: string; onDismiss: () => void }) {
  if (!notice) return null;
  return (
    <div
      role="status"
      className="flex items-start gap-2 border-b border-border bg-surface px-4 py-2 text-xs text-amber-300"
    >
      <span className="flex-1">{notice}</span>
      <button type="button" onClick={onDismiss} aria-label="Dismiss" className="text-muted hover:text-foreground">
        <X className="h-3.5 w-3.5" />
      </button>
    </div>
  );
}
