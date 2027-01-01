import { useEffect, useMemo, useState, type ReactNode } from "react";
import { useQuery, useQueryClient } from "@tanstack/react-query";
import { ArrowRight, Loader2, RefreshCw } from "lucide-react";
import { jobs } from "../api/client";
import type { ResearchBin } from "../api/types";
import { ResearchIcon } from "./ResearchIcon";
import {
  RESEARCH_OUTCOMES,
  RESEARCH_RANGES,
  WAITING_OUTCOMES,
  nextReviewRange,
  readResearchFilter,
  researchCount,
  withResearchFilter,
  type ResearchFilter,
} from "./researchBins";

interface StoredResult {
  runId: string;
}

interface ResearchPanelProps<TItem extends { id: number }, TResult extends StoredResult> {
  /** What an item is, in the singular and plural: "video", "videos". */
  noun: [string, string];
  /** The type its Research job has in the job list. */
  jobType: string;
  items: TItem[];
  totalCount: number;
  page: number;
  pageSize: number;
  onPageChange: (page: number) => void;
  /** Identifies the list the items came from; a new value is a new list. */
  listKey: string;
  /** The items belong to `listKey`, not to the list before it. */
  ready: boolean;
  objectFilter: Record<string, unknown>;
  onObjectFilterChange: (objectFilter: Record<string, unknown>) => void;
  /** Query key and request for the bin counts; absent where the list cannot be counted. */
  bins?: { key: readonly unknown[]; load: () => Promise<ResearchBin[]> };
  results: { key: string; load: (ids: number[]) => Promise<TResult[]>; itemId: (result: TResult) => number };
  canStart: boolean;
  /** The dialog a run is started from. */
  renderDialog: (props: { onClose: () => void; onStarted: (run: { jobId: string }) => void }) => ReactNode;
  children: (items: TItem[], results: TResult[]) => ReactNode;
}

const buttonClass =
  "inline-flex items-center gap-1.5 rounded px-3 py-1.5 text-xs font-medium focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-accent disabled:opacity-50";
const primaryClass = `${buttonClass} bg-accent text-white hover:bg-accent-hover`;
const secondaryClass = `${buttonClass} border border-border bg-input text-secondary hover:text-foreground`;

/**
 * The Research view of a list: start a run, see the latest stored result of every item by kind, and
 * review a page of them. It asks no metadata server on its own.
 */
export function ResearchPanel<TItem extends { id: number }, TResult extends StoredResult>({
  noun: [singular, plural],
  jobType,
  items,
  totalCount,
  page,
  pageSize,
  onPageChange,
  listKey,
  ready,
  objectFilter,
  onObjectFilterChange,
  bins,
  results,
  canStart,
  renderDialog,
  children,
}: ResearchPanelProps<TItem, TResult>) {
  const [dialogOpen, setDialogOpen] = useState(false);
  const [startedJobId, setStartedJobId] = useState<string>();
  const named = (value: number) => `${value.toLocaleString()} ${value === 1 ? singular : plural}`;

  const { data: activeJobs } = useQuery({
    queryKey: ["jobs"],
    queryFn: jobs.list,
    refetchInterval: (query) => (query.state.data?.some((job) => job.type === jobType) ? 3000 : false),
  });
  const { data: jobHistory } = useQuery({
    queryKey: ["jobs-history"],
    queryFn: jobs.history,
    enabled: startedJobId != null,
  });
  const running = activeJobs?.find(
    (job) => job.type === jobType && (job.status === "running" || job.status === "pending"),
  );
  const finished = startedJobId ? jobHistory?.find((job) => job.id === startedJobId) : undefined;

  const { data: binCounts, isError: binsFailed } = useQuery({
    queryKey: ["videos", "research-bins", ...(bins?.key ?? [])],
    queryFn: () => bins!.load(),
    enabled: bins != null,
    placeholderData: (previous) => previous,
  });
  // A match ruled out in another view only marks the list as out of date, and the page stays open between
  // the views. From a list that is too long, "Next page" would pass over videos.
  const queryClient = useQueryClient();
  useEffect(() => {
    void queryClient.refetchQueries(
      { queryKey: ["videos"], type: "active", predicate: (query) => query.state.isInvalidated },
      { cancelRefetch: false },
    );
  }, [queryClient]);
  const active = readResearchFilter(objectFilter);
  const waiting = researchCount(binCounts, { waiting: true });
  const surest = nextReviewRange(binCounts);
  const next = active.waiting && active.range ? nextReviewRange(binCounts, active.range, active.outcome) : undefined;
  const setFilter = (filter: Partial<ResearchFilter>) =>
    // A criterion no button stands for, set by hand, is not in the counts either, so it goes.
    onObjectFilterChange(withResearchFilter(objectFilter, { ...active, ...filter }));
  const binButton = (bin: { label: string; title: string }, count: number, pressed: boolean, onClick: () => void) => (
    <button
      key={bin.label}
      type="button"
      aria-pressed={pressed}
      title={bin.title}
      onClick={onClick}
      className={`rounded border px-2.5 py-1 text-xs focus-visible:outline-hidden focus-visible:ring-2 focus-visible:ring-accent ${
        pressed
          ? "border-accent bg-accent/15 text-foreground"
          : "border-border bg-input text-secondary hover:text-foreground"
      }`}
    >
      {bin.label} <span className="font-semibold tabular-nums">{binCounts ? count.toLocaleString() : "…"}</span>
    </button>
  );

  // The rows a person is reviewing are a snapshot: an apply that takes a row out of the filter, or a run
  // that stores new results, changes the list behind them but never the rows. They ask for the new ones.
  const [shown, setShown] = useState<{ key: string; version: number; items: TItem[]; results: TResult[] }>();
  const rows = shown?.key === listKey ? shown : undefined;
  // The shown rows are asked about too: a run can store a result that takes them out of the filter.
  const ids = useMemo(
    () => [...new Set([...items, ...(rows?.items ?? [])].map((item) => item.id))],
    [items, rows?.items],
  );
  const stored = useQuery({
    queryKey: ["videos", results.key, ids],
    queryFn: () => results.load(ids),
    enabled: ready && ids.length > 0,
  });
  const latest = ids.length === 0 ? (ready ? NOTHING : undefined) : (stored.data as TResult[] | undefined);
  // Not from the cache while it is being asked again: a match applied or ruled out elsewhere would still wait.
  if (ready && latest && !stored.isFetching && !stored.isError && shown?.key !== listKey)
    setShown({ key: listKey, version: (shown?.version ?? 0) + 1, items, results: latest as TResult[] });
  const show = (nextItems: TItem[]) => {
    if (!latest) return;
    const wanted = new Set(nextItems.map((item) => item.id));
    const nextResults = (latest as TResult[]).filter((result) => wanted.has(results.itemId(result)));
    setShown({ key: listKey, version: (shown?.version ?? 0) + 1, items: nextItems, results: nextResults });
  };
  const shownIds = new Set(rows?.items.map((item) => item.id));
  const shownRuns = new Map(rows?.results.map((result) => [results.itemId(result), result.runId]));
  const newResults =
    rows != null &&
    (latest ?? NOTHING).some(
      (result) =>
        shownIds.has(results.itemId(result as TResult)) &&
        shownRuns.get(results.itemId(result as TResult)) !== (result as TResult).runId,
    );
  const unseen = rows ? items.filter((item) => !shownIds.has(item.id)).length : 0;
  const liveItems = new Map(items.map((item) => [item.id, item]));

  const nextStep = stored.isError
    ? { label: "Try again", run: () => void stored.refetch() }
    : !rows
      ? undefined
      : unseen > 0
        ? { label: `Show the next ${named(unseen)}`, run: () => show(items) }
        : pageSize > 0 && totalCount > page * pageSize
          ? { label: "Next page", run: () => onPageChange(page + 1) }
          : totalCount > 0 && items.length === 0 && page > 1
            ? { label: `Show the ${named(totalCount)} left`, run: () => onPageChange(1) }
            : next
              ? {
                  label: `Review ${next.label} (${researchCount(binCounts, { ...active, range: next }).toLocaleString()})`,
                  run: () => setFilter({ range: next }),
                }
              : undefined;

  return (
    <div>
      <section aria-label="Research" className="space-y-3 border-b border-border bg-surface px-4 py-3">
        <div className="flex flex-wrap items-center gap-2">
          <h2 className="mr-auto flex items-center gap-2 text-sm font-semibold text-foreground">
            <ResearchIcon className="h-5 w-5 text-accent" />
            Research
          </h2>
          {waiting > 0 && surest && !active.waiting && (
            <button
              type="button"
              onClick={() => setFilter({ waiting: true, range: surest, outcome: undefined })}
              className={primaryClass}
            >
              Review waiting matches ({waiting.toLocaleString()})
            </button>
          )}
          {canStart && (
            <button
              type="button"
              onClick={() => setDialogOpen(true)}
              className={waiting > 0 ? secondaryClass : primaryClass}
            >
              Start Research…
            </button>
          )}
        </div>

        {running ? (
          <div role="status" className="text-xs text-secondary">
            <p className="flex items-center gap-2">
              <Loader2 className="h-3.5 w-3.5 animate-spin text-accent" />
              {running.status === "pending"
                ? "This run waits for another job to finish."
                : running.unitsTotal
                  ? `This run: ${(running.unitsCompleted ?? 0).toLocaleString()} of ${named(running.unitsTotal)} researched.`
                  : "This run has started."}
            </p>
          </div>
        ) : finished ? (
          <p role="status" className="text-xs text-secondary">
            This run {finished.status === "completed" ? "finished" : finished.status}
            {finished.summary || finished.error ? `: ${finished.summary ?? finished.error}` : "."}
          </p>
        ) : null}

        {bins ? (
          <div>
            <p id="research-bins-label" className="mb-1.5 text-xs text-muted">
              Latest result of each {singular} in this list, from all runs
            </p>
            <div role="group" aria-labelledby="research-bins-label" className="flex flex-wrap gap-x-6 gap-y-2">
              <BinGroup label={active.waiting ? "Confidence, waiting only" : "Confidence"}>
                {RESEARCH_RANGES.map((range) =>
                  binButton(range, researchCount(binCounts, { ...active, range }), active.range === range, () =>
                    setFilter({ range: active.range === range ? undefined : range }),
                  ),
                )}
              </BinGroup>
              <BinGroup label="Result">
                {RESEARCH_OUTCOMES.map((outcome) =>
                  binButton(
                    outcome,
                    researchCount(binCounts, { range: active.range, outcome }),
                    active.outcome === outcome,
                    () =>
                      setFilter({
                        outcome: active.outcome === outcome ? undefined : outcome,
                        // Nothing can wait for review and have this result.
                        ...(WAITING_OUTCOMES.includes(outcome.outcome) ? {} : { waiting: false }),
                      }),
                  ),
                )}
              </BinGroup>
            </div>
            {binsFailed && <p className="mt-1.5 text-xs text-red-400">The results could not be counted.</p>}
          </div>
        ) : (
          <p className="text-xs text-muted">Results cannot be counted for a visual search.</p>
        )}
      </section>

      {newResults && (
        <div role="status" className="flex items-center gap-3 border-b border-border bg-accent/10 px-4 py-2 text-xs">
          <span className="text-secondary">
            Newer results have been stored for {plural} on this page. The rows below still show the earlier ones.
          </span>
          <button type="button" onClick={() => show(rows?.items ?? items)} className={secondaryClass}>
            <RefreshCw className="h-3.5 w-3.5" /> Show newer results
          </button>
        </div>
      )}

      {stored.isError && rows ? (
        <p role="status" className="border-b border-border px-4 py-2 text-xs text-secondary">
          The latest results could not be loaded. The rows below may be out of date.
        </p>
      ) : null}

      {stored.isError && !rows ? (
        <p role="alert" className="px-4 py-8 text-center text-sm text-red-400">
          The stored results could not be loaded.
        </p>
      ) : !rows ? (
        <p className="flex items-center justify-center gap-2 px-4 py-8 text-sm text-muted">
          <Loader2 className="h-4 w-4 animate-spin" /> Loading stored results…
        </p>
      ) : rows.items.length === 0 ? (
        <p className="px-4 py-12 text-center text-sm text-secondary">
          {totalCount > 0
            ? `No ${plural} are left on this page.`
            : active.outcome?.outcome === "LinkQuestioned"
              ? `No links are in question. This is only for ${plural} that already have a link: a run lists one here when the evidence points to another record.`
              : active.waiting || active.range || active.outcome
                ? `No ${plural} in this list have this result.`
                : `No ${plural} match the filters.`}
        </p>
      ) : (
        <div key={rows.version}>
          {children(
            rows.items.map((item) => liveItems.get(item.id) ?? item),
            rows.results,
          )}
        </div>
      )}

      {nextStep && (
        <div className="flex justify-end border-t border-border px-4 py-3">
          <button type="button" onClick={nextStep.run} disabled={stored.isFetching} className={secondaryClass}>
            {nextStep.label} <ArrowRight className="h-3.5 w-3.5" />
          </button>
        </div>
      )}

      {dialogOpen &&
        renderDialog({ onClose: () => setDialogOpen(false), onStarted: (run) => setStartedJobId(run.jobId) })}
    </div>
  );
}

const NOTHING: never[] = [];

function BinGroup({ label, children }: { label: string; children: ReactNode }) {
  return (
    <div role="group" aria-label={label}>
      <p className="mb-1 text-xs font-medium text-secondary">{label}</p>
      <div className="flex flex-wrap gap-1.5">{children}</div>
    </div>
  );
}
