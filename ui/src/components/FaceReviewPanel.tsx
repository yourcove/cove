import { ReviewIssueSection } from "./ReviewIssueSection";
import { HeldFaces } from "./HeldFaces";
import { AssignmentReview } from "./AssignmentReview";
import { useEffect, useRef, useState } from "react";
import { useQuery, useIsMutating, useMutation, useQueryClient } from "@tanstack/react-query";
import { Link2, UserX } from "lucide-react";
import { FaceSuggestionsPanel } from "./FaceSuggestionsPanel";
import { faceDisplayName } from "../utils/faceDisplay";
import { LoadedImage } from "./LoadedImage";
import { faces } from "../api/client";
import type {
  FaceBatchLinkRequest,
  FaceBatchLinkResult,
  FaceReviewCandidate,
  FindFilter,
  StringCriterion,
} from "../api/types";
import { useFaceCapabilities } from "../hooks/useFaceCapabilities";
import { useDetailListUrlState } from "../hooks/useDetailListUrlState";
import { useDetailListQuery } from "../hooks/useDetailListQuery";
import { useMultiSelect, type MultiSelectToggleOptions } from "../hooks/useMultiSelect";
import { DetailListToolbar, DetailListPagination } from "./DetailListToolbar";
import { ListQueryState } from "./ListQueryState";
import { FACE_PATH_CRITERION, FACE_PATH_MODIFIERS } from "./faceFilterCriteria";
import { FaceMatchesView, isReviewCandidate, type FaceReviewTarget } from "./FaceMatchesView";

const categories = {
  suggested: {
    label: "Suggested",
    sort: "confidence",
    description:
      "These faces have this performer as their saved top suggestion. Matches are checked again before linking.",
  },
  supported: {
    label: "Strong matches",
    sort: "support",
    description:
      "Each face resembles an accepted match across at least three other files, with a clear lead over other linked performers. Check the faces before linking. You can deselect exceptions.",
  },
  shared: {
    label: "Shared media",
    sort: "support",
    description:
      "These strong matches share a video or image with another linked or suggested face for this performer. They could be different people. Check each face individually.",
  },
  limited: {
    label: "Limited evidence",
    sort: "support",
    description:
      "These faces resemble accepted faces more than other linked performers, but the similarity is lower or fewer files support the match. Check each face individually, especially when people share a video or image.",
  },
  conflicts: {
    label: "Possible Conflicts",
    sort: "distance",
    description:
      "These faces closely resemble a linked face, but the saved suggestion points elsewhere. Check the evidence and select faces individually.",
  },
  rejected: {
    label: "Rejected",
    sort: "updated_at",
    description: "Faces you marked as someone else. Select one individually to reverse that choice and link it.",
  },
} as const;
type FaceReviewCategory = keyof typeof categories;
const evidenceGroups: FaceReviewCategory[] = ["supported", "shared", "limited"];
const suggestionGroups: FaceReviewCategory[] = ["suggested", ...evidenceGroups];
const categoryKeys = Object.keys(categories) as FaceReviewCategory[];
const defaultFilter: FindFilter = { page: 1, perPage: 18, sort: "confidence", direction: "desc" };
const batchKey = ["faces", "batch-link"];
const sortOptions = [
  { value: "support", label: "Visual support" },
  { value: "confidence", label: "Suggestion confidence" },
  { value: "distance", label: "Closest match" },
  { value: "appearance_count", label: "Most appearances" },
  { value: "updated_at", label: "Recently updated" },
  { value: "label", label: "Name" },
];

export function FaceReviewPanel({
  performerId,
  performerName,
  onNavigate,
  onBusyChange,
}: FaceReviewTarget & {
  onNavigate: (r: any) => void;
  onBusyChange?: (busy: boolean) => void;
}) {
  const client = useQueryClient();
  const [evidenceFace, setEvidenceFace] = useState<FaceReviewCandidate | null>(null);
  const list = useDetailListUrlState<"grid" | "list">({
    stateKey: "review",
    resetKey: "performer-review-" + performerId,
    builtInFilter: defaultFilter,
    defaultDisplayMode: "grid",
    allowedDisplayModes: ["grid", "list"],
    allowInfinitePageSize: true,
    defaultSearchMode: "suggested",
    allowedSearchModes: [...categoryKeys, "issues", "assignments", "held"],
  });
  // Old links to individual checks open the combined review.
  const issues = ["issues", "assignments", "held", "conflicts"].includes(list.searchMode);
  const category = (issues ? "conflicts" : list.searchMode) as FaceReviewCategory;
  const mode = categories[category];
  const { canGroupSuggestions, canReviewHeldFaces } = useFaceCapabilities();
  const grouped = evidenceGroups.includes(category);
  const individualOnly = category === "conflicts" || (grouped && category !== "supported");
  const { filter, setFilter } = list;
  const pathFilter = list.objectFilter.pathCriterion as Partial<StringCriterion> | undefined;
  const path = typeof pathFilter?.value === "string" ? pathFilter.value.trim() || undefined : undefined;
  const pathModifier =
    path && pathFilter?.modifier && FACE_PATH_MODIFIERS.includes(pathFilter.modifier) ? pathFilter.modifier : undefined;
  const [zoomLevel, setZoomLevel] = useState(0);
  const query = useDetailListQuery<FaceReviewCandidate>({
    queryKey: ["faces", "review", performerId, category, path, pathModifier],
    filter,
    queryFn: ({ page, perPage, sort, direction, q }) =>
      faces.review(performerId, {
        category,
        page,
        perPage,
        sort,
        direction,
        q: q?.trim() || undefined,
        path,
        pathModifier,
      }),
  });
  const { items, totalCount } = query.data;
  const selection = useReviewSelection(
    items,
    query.infinitePageSize,
    JSON.stringify([performerId, category, filter.perPage, query.infiniteFilterKey, path, pathModifier]),
    query.infinitePageSize ? 1 : (filter.page ?? 1),
  );
  const [linkBatch, setLinkBatch] = useState(0);
  const [outcome, setOutcome] = useState<FaceBatchLinkResult | null>(null);
  const saving = useIsMutating({ mutationKey: batchKey }) > 0;
  const batch = useMutation({
    mutationKey: batchKey,
    mutationFn: (request: FaceBatchLinkRequest) => faces.batchLink(request),
    meta: { suppressGlobalError: true },
    onSuccess: (result) => {
      setOutcome(result);
      if (result.linked.length) setLinkBatch((value) => value + 1);
    },
    onSettled: async (_result, _error, request) => {
      // Even a failed batch may have saved part of the selection. Refresh every affected review
      // before enabling another batch, including reviews reached from a different face.
      for (const id of [...request.faceIds, ...(request.rejectFaceIds ?? []), ...(request.overrideRejectFaceIds ?? [])])
        void client.invalidateQueries({ queryKey: ["face", id] });
      void client.invalidateQueries({ queryKey: ["performer", performerId] });
      await client.invalidateQueries({
        predicate: (q) => q.queryKey[0] === "faces" || (q.queryKey[0] === "face" && q.queryKey[2] === "similar"),
      });
    },
  });
  const locked = saving || query.showsPreviousResults || query.isRefetchError;
  const busy = !!evidenceFace || selection.selectedIds.size > 0 || batch.isPending || !!outcome || !!batch.error;
  useEffect(() => {
    onBusyChange?.(busy);
  }, [busy, onBusyChange]);
  useEffect(() => () => onBusyChange?.(false), [onBusyChange]);
  const change = (action: () => void) => {
    if (!locked) {
      setOutcome(null);
      batch.reset();
      action();
    }
  };
  const candidates = items.filter(isReviewCandidate);
  const selected = candidates.filter((f) => selection.selectedIds.has(f.id));
  const normal = selected.filter((f) => !f.rejectedForSourcePerformer).map((f) => f.id);
  const overrides = selected.filter((f) => f.rejectedForSourcePerformer).map((f) => f.id);
  const send = (reject: boolean) => {
    if (locked || !selected.length) return;
    const request: FaceBatchLinkRequest = reject
      ? { performerId, faceIds: [], rejectFaceIds: normal }
      : { performerId, faceIds: normal, overrideRejectFaceIds: overrides, reviewCategory: category };
    batch.mutate(request, {
      onSuccess: (result) =>
        result.failed.length
          ? selection.keepForRetry(
              result.failed.map((f) => f.faceId),
              request.overrideRejectFaceIds ?? [],
            )
          : selection.selectNone(),
    });
  };
  const switchCategory = (next: FaceReviewCategory | "issues") => {
    if (saving || list.searchMode === next) return;
    setOutcome(null);
    batch.reset();
    selection.selectNone();
    const sort = next === "issues" ? "distance" : categories[next].sort;
    list.replaceState({
      filter: { ...filter, page: 1, sort, sorts: undefined, direction: sort === "distance" ? "asc" : "desc" },
      objectFilter: list.objectFilter,
      displayMode: list.displayMode,
      searchMode: next,
    });
  };
  const bar = (
    <ReviewBar
      target={{ performerId, performerName }}
      candidateCount={candidates.filter((f) => !f.rejectedForSourcePerformer).length}
      endless={query.infinitePageSize}
      markedCount={candidates.filter((f) => f.rejectedForSourcePerformer).length}
      selectedCount={selected.length}
      selectedMarkedCount={overrides.length}
      pending={batch.isPending}
      waitingForOtherBatch={saving && !batch.isPending}
      locked={locked}
      error={batch.error}
      refreshFailed={query.isRefetchError}
      onRetryRefresh={() => void query.retry()}
      result={outcome}
      onSelectAll={() => change(selection.selectAll)}
      onInvertSelection={() => change(selection.invertSelection)}
      onSelectNone={() => change(selection.selectNone)}
      onLink={() => send(false)}
      onMarkNotPerformer={() => send(true)}
      listEmpty={totalCount === 0}
      individualOnly={individualOnly}
    />
  );
  const candidatesView = (
    <>
      {category !== "rejected" && !issues && (canGroupSuggestions || grouped) && (
        <div role="group" aria-label="Group suggestions" className="flex flex-wrap gap-2">
          {suggestionGroups.map((key) => (
            <button
              type="button"
              key={key}
              aria-pressed={key === category}
              disabled={saving}
              onClick={() => switchCategory(key)}
              className={
                "rounded-full border px-3 py-1 text-xs transition-colors disabled:opacity-60 " +
                (key === category
                  ? "border-accent bg-accent/10 text-accent"
                  : "border-border text-secondary hover:border-accent")
              }
            >
              {key === "suggested" ? "All suggestions" : categories[key].label}
            </button>
          ))}
        </div>
      )}
      <p className="text-sm text-secondary">{mode.description}</p>

      <ListQueryState
        header={
          <DetailListToolbar
            filter={filter}
            onFilterChange={setFilter}
            totalCount={totalCount}
            sortOptions={sortOptions.filter(
              (o) =>
                (o.value !== "support" || grouped) &&
                (o.value !== "distance" || mode.sort === "distance") &&
                (o.value !== "confidence" || category === "suggested" || category === "conflicts"),
            )}
            criteriaDefinitions={[FACE_PATH_CRITERION]}
            objectFilter={list.objectFilter}
            onObjectFilterChange={list.setObjectFilter}
            zoomLevel={zoomLevel}
            onZoomChange={setZoomLevel}
            cardSizeEntityType="faces"
            showSearch
            allowInfinitePageSize
            displayMode={list.displayMode}
            onDisplayModeChange={(m) => {
              if (m === "grid" || m === "list") list.setDisplayMode(m);
            }}
            availableDisplayModes={["grid", "list"]}
          />
        }
        isLoading={query.isLoading || query.showsPreviousResults}
        loadError={query.loadError}
        isEmpty={totalCount === 0}
        onRetry={() => void query.retry()}
        loading={<p className="text-sm text-secondary">Loading faces for review...</p>}
        empty={
          <div className="space-y-4">
            {outcome || batch.error || query.isRefetchError ? bar : null}
            <div className="rounded-xl border border-dashed border-border px-4 py-8 text-center text-sm text-secondary">
              {path || filter.q?.trim()
                ? "No faces match the current filters."
                : category === "suggested"
                  ? "No suggested faces are left to review for " + performerName + "."
                  : grouped
                    ? "No suggestions meet these checks. All suggestions are still available for individual review."
                    : "No faces in this category."}
            </div>
          </div>
        }
      >
        <>
          {bar}
          <FaceMatchesView
            faces={items}
            onEvidence={setEvidenceFace}
            displayMode={list.displayMode}
            onNavigate={onNavigate}
            canReadPerformers
            reviewTarget={{ performerId, performerName }}
            selectedIds={selection.selectedIds}
            onToggle={(id, opts) => change(() => selection.toggle(id, individualOnly ? undefined : opts))}
            reviewDisabled={locked}
            zoomLevel={zoomLevel}
            infinitePageSize={query.infinitePageSize}
            hasNextPage={query.infiniteQuery.hasNextPage}
            isFetchingNextPage={query.infiniteQuery.isFetchingNextPage}
            loadMore={query.loadMore}
          />
          <DetailListPagination
            filter={filter}
            onFilterChange={setFilter}
            totalCount={totalCount}
            allowInfinitePageSize
          />
        </>
      </ListQueryState>
    </>
  );
  const checkingConflicts = query.isLoading || query.showsPreviousResults;
  const showConflicts =
    checkingConflicts || totalCount > 0 || query.loadError || query.isRefetchError || path || filter.q?.trim();
  return (
    <section className="space-y-4">
      <div className="flex flex-wrap items-center justify-between gap-3">
        <h2 className="text-sm font-semibold text-foreground">Review faces for {performerName}</h2>
        <div className="flex flex-wrap items-center gap-3">
          <div role="group" aria-label="Review candidates" className="flex flex-wrap gap-1 rounded-xl bg-surface p-1">
            {(["suggested", "issues"] as const).map((key) => {
              const active = key === "issues" ? issues : suggestionGroups.includes(category);
              return (
                <button
                  type="button"
                  key={key}
                  aria-pressed={active}
                  disabled={saving}
                  onClick={() => switchCategory(key)}
                  className={
                    "rounded-lg px-3 py-1.5 text-sm transition-colors disabled:opacity-60 " +
                    (active ? "bg-accent/15 font-medium text-accent" : "text-secondary hover:bg-card-hover")
                  }
                >
                  {key === "issues" ? "Potential Issues" : "Suggested"}
                </button>
              );
            })}
          </div>
          <button
            type="button"
            className="text-sm text-secondary hover:text-accent aria-pressed:text-accent disabled:opacity-60"
            aria-pressed={category === "rejected"}
            disabled={saving}
            onClick={() => switchCategory("rejected")}
          >
            View rejected
          </button>
        </div>
      </div>
      {linkBatch > 0 && (
        <ConsolidationNotice
          key={linkBatch}
          performerId={performerId}
          batch={linkBatch}
          deferRefresh={!!evidenceFace || selection.selectedIds.size > 0 || saving}
        />
      )}
      {issues ? (
        <div className="space-y-4">
          {canGroupSuggestions && (
            <AssignmentReview
              initiallyOpen={list.searchMode === "assignments"}
              key={performerId}
              performerId={performerId}
            />
          )}
          {canReviewHeldFaces && (
            <HeldFaces
              initiallyOpen={list.searchMode === "held"}
              key={"held-" + performerId}
              performerId={performerId}
            />
          )}
          {showConflicts ? (
            <ReviewIssueSection
              title={mode.label}
              failed={!!query.loadError || query.isRefetchError}
              initiallyOpen={list.searchMode === "conflicts" || !!path || !!filter.q?.trim() || (filter.page ?? 1) > 1}
              count={query.hasData && !checkingConflicts ? totalCount : undefined}
            >
              {candidatesView}
            </ReviewIssueSection>
          ) : outcome || batch.error ? (
            bar
          ) : null}
          <p className="hidden rounded-xl border border-dashed border-border p-8 text-center text-sm text-secondary only:block">
            No potential issues found.
          </p>
        </div>
      ) : (
        candidatesView
      )}
      {evidenceFace && (
        <ReviewEvidence face={evidenceFace} onNavigate={onNavigate} onClose={() => setEvidenceFace(null)} />
      )}
    </section>
  );
}

/** Fetch fresh evidence only for the face being inspected. List rankings use the saved suggestion. */
function ReviewEvidence({
  face,
  onNavigate,
  onClose,
}: {
  face: FaceReviewCandidate;
  onNavigate: (r: any) => void;
  onClose: () => void;
}) {
  const ref = useRef<HTMLDialogElement>(null);
  useEffect(() => {
    const dialog = ref.current!;
    dialog.showModal();
    return () => dialog.close();
  }, []);
  const current = useQuery({
    queryKey: ["face", face.id, "suggestions"],
    queryFn: () => faces.suggestions(face.id),
    staleTime: 0,
  });
  return (
    <dialog
      ref={ref}
      onCancel={onClose}
      aria-label="Current face evidence"
      className="m-auto max-h-[85dvh] w-[min(44rem,94vw)] rounded-xl border border-border bg-card p-0 text-foreground shadow-xl backdrop:bg-black/60"
    >
      <div className="sticky top-0 z-10 flex items-center gap-3 bg-card p-4">
        {face.coverImageUrl && (
          <LoadedImage src={face.coverImageUrl} alt="" className="h-20 w-20 shrink-0 rounded-lg object-cover" />
        )}
        <div className="min-w-0 flex-1">
          <h3 className="truncate font-medium">{faceDisplayName(face)}</h3>
          <p className="text-sm text-secondary">
            {face.topSuggestion
              ? "Saved suggestion: " + face.topSuggestion.performerName
              : "Review current suggestions"}
          </p>
        </div>
        <button
          type="button"
          onClick={onClose}
          className="rounded-lg border border-border px-3 py-2 text-sm hover:bg-card-hover"
        >
          Close
        </button>
      </div>
      <div className="px-4 pb-4">
        {current.isError ? (
          <div role="alert">
            Could not load current matches.{" "}
            <button className="text-accent" onClick={() => void current.refetch()}>
              Try again
            </button>
          </div>
        ) : (
          <FaceSuggestionsPanel
            suggestions={current.data ?? []}
            isLoading={current.isFetching}
            disabled={false}
            canReadPerformers
            onNavigate={onNavigate}
          />
        )}
      </div>
    </dialog>
  );
}

/** A candidate the grid selection can reach: one not marked "Not <performer>". */
function isUnmarkedCandidate(face: FaceReviewCandidate) {
  return isReviewCandidate(face) && !face.rejectedForSourcePerformer;
}

/**
 * Faces to link are picked the way items are picked in the other grids: nothing starts selected, so a page where
 * only a few faces match takes a few clicks, while "Select all" covers a page that is all one person. Only unlinked
 * faces can be selected, and the selection is cleared when the page, the filters or the face change.
 *
 * A face the reviewer marked "Not <performer>" is kept out of the grid selection: select all, invert and a Shift
 * range never reach it, and it never becomes a range anchor. Picking it with its own toggle records an override,
 * the reviewer's choice to link it after all. A face marked after it was picked (from another tab, say) drops out,
 * so a pick made before the mark never overrides it. Faces a batch could not link stay selected for another try,
 * even when the refreshed list no longer shows the faces that were linked, until the reviewer changes the selection.
 */
function useReviewSelection(items: FaceReviewCandidate[], infinitePageSize: boolean, resetKey: string, page: number) {
  const {
    selectedIds: pickedIds,
    toggle,
    selectIds,
    selectNone,
  } = useMultiSelect(items, {
    isSelectable: isUnmarkedCandidate,
    preserveOnItemsChange: infinitePageSize,
    resetKey,
  });
  // Overrides go when the grid selection resets (another page, filter or face); faces kept for another try outlast
  // a change of the page's faces, since a batch often changes them, but not a move to another page.
  const retryKey = `${resetKey}|${page}`;
  const pageKey = `${resetKey}|${infinitePageSize ? "" : items.map((face) => face.id).join(",")}`;
  const [overrides, setOverrides] = useState({ key: pageKey, ids: new Set<number>() as ReadonlySet<number> });
  const [retry, setRetry] = useState({
    key: retryKey,
    ids: new Map<number, boolean>() as ReadonlyMap<number, boolean>,
  });
  if (overrides.key !== pageKey) setOverrides({ key: pageKey, ids: new Set() });
  if (retry.key !== retryKey) setRetry({ key: retryKey, ids: new Map() });
  const overrideIds = overrides.key === pageKey ? overrides.ids : new Set<number>();
  const retryIds = retry.key === retryKey ? retry.ids : new Map<number, boolean>();

  const candidates = new Map(items.filter(isReviewCandidate).map((face) => [face.id, face]));
  const unmarkedIds = [...candidates.values()]
    .filter((face) => !face.rejectedForSourcePerformer)
    .map((face) => face.id);
  const isMarked = (faceId: number) => Boolean(candidates.get(faceId)?.rejectedForSourcePerformer);
  const selectedIds: ReadonlySet<number> = new Set([
    // Picks stay by id while a list refreshes; one marked since then is no longer selected.
    ...[...pickedIds].filter((faceId) => !isMarked(faceId)),
    ...[...overrideIds].filter((faceId) => isMarked(faceId)),
    ...[...retryIds]
      .filter(([faceId, override]) => candidates.has(faceId) && (override || !isMarked(faceId)))
      .map(([faceId]) => faceId),
  ]);
  const selectedOverrides = () => [...selectedIds].filter(isMarked);
  const setOverrideIds = (ids: Iterable<number>) => setOverrides({ key: pageKey, ids: new Set(ids) });
  // A change made while faces are kept for another try starts from what is shown as selected.
  const settleRetry = () => {
    if (retryIds.size === 0) return;
    selectIds([...selectedIds].filter((faceId) => !isMarked(faceId)));
    setOverrideIds(selectedOverrides());
    setRetry({ key: retryKey, ids: new Map() });
  };

  return {
    selectedIds,
    toggle: (faceId: number, options?: MultiSelectToggleOptions) => {
      const face = candidates.get(faceId);
      if (!face) return;
      if (face.rejectedForSourcePerformer) {
        const next = new Set(selectedOverrides());
        if (next.has(faceId)) next.delete(faceId);
        else next.add(faceId);
        settleRetry();
        setOverrideIds(next);
        return;
      }
      settleRetry();
      toggle(faceId, options);
    },
    selectAll: () => {
      const keptOverrides = selectedOverrides();
      selectIds(unmarkedIds);
      setOverrideIds(keptOverrides);
      setRetry({ key: retryKey, ids: new Map() });
    },
    // Inverts the unmarked faces. A marked face picked on its own is dropped rather than kept, since Invert is
    // often used to select the faces that are someone else first.
    invertSelection: () => {
      selectIds(unmarkedIds.filter((faceId) => !selectedIds.has(faceId)));
      setOverrideIds([]);
      setRetry({ key: retryKey, ids: new Map() });
    },
    selectNone: () => {
      selectNone();
      setOverrideIds([]);
      setRetry({ key: retryKey, ids: new Map() });
    },
    /** After a batch: only the faces it could not link stay selected, as overrides if they were sent as such. */
    keepForRetry: (faceIds: number[], overrideFaceIds: number[]) => {
      selectNone();
      setOverrideIds([]);
      setRetry({ key: retryKey, ids: new Map(faceIds.map((faceId) => [faceId, overrideFaceIds.includes(faceId)])) });
    },
  };
}

function formatCount(count: number, singular: string, plural = `${singular}s`) {
  return `${count} ${count === 1 ? singular : plural}`;
}

/**
 * One fixed place to act on the selected faces: how many are selected, the usual select all, invert and
 * deselect actions, and the two things to do with them, so the reviewer never chases a button that moves from
 * tile to tile. With nothing selected it says how to start and offers to select every face on the page.
 */
function ReviewBar({
  target,
  candidateCount,
  endless,
  markedCount,
  selectedCount,
  selectedMarkedCount,
  pending,
  waitingForOtherBatch,
  locked,
  error,
  refreshFailed,
  onRetryRefresh,
  result,
  onSelectAll,
  onInvertSelection,
  onSelectNone,
  onLink,
  onMarkNotPerformer,
  individualOnly,
  listEmpty,
}: {
  target: FaceReviewTarget;
  /** Unlinked faces not marked "Not <performer>", which "Select all" selects. */
  candidateCount: number;
  /** Endless scrolling: "Select all" covers the faces loaded so far. */
  endless: boolean;
  /** Unlinked faces marked "Not <performer>", which only their own toggle selects. */
  markedCount: number;
  selectedCount: number;
  /** Selected faces already marked "Not <performer>"; linking them overrides the mark. */
  selectedMarkedCount: number;
  pending: boolean;
  /** Another review batch is saving, and every review waits for it. */
  waitingForOtherBatch: boolean;
  /** A batch is out, or the list shows an earlier query: the controls wait. */
  locked: boolean;
  error: unknown;
  /** The list's last refresh failed, so it may show faces as they were before a batch or an edit elsewhere. */
  refreshFailed: boolean;
  onRetryRefresh: () => void;
  result: FaceBatchLinkResult | null;
  onSelectAll: () => void;
  onInvertSelection: () => void;
  onSelectNone: () => void;
  onLink: () => void;
  onMarkNotPerformer: () => void;
  individualOnly: boolean;
  /** The list has no faces, and its empty state already says so. */
  listEmpty: boolean;
}) {
  const name = target.performerName;
  const newlySelectedCount = selectedCount - selectedMarkedCount;
  const textButtonClass = "text-xs text-accent hover:underline disabled:cursor-not-allowed disabled:opacity-50";
  const outlineButtonClass =
    "rounded-lg border border-border px-3 py-1.5 text-xs text-secondary transition-colors hover:border-accent disabled:cursor-not-allowed disabled:opacity-50";

  return (
    <div
      role="region"
      aria-label={`Link faces to ${name}`}
      className={`sticky top-14 z-30 flex flex-wrap items-center gap-3 rounded-xl border bg-card/95 px-4 py-2.5 shadow-lg backdrop-blur ${
        selectedCount > 0 ? "border-accent/50" : "border-border"
      }`}
    >
      <div className="min-w-0 flex-1 text-sm">
        <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
          {listEmpty ? null : selectedCount > 0 ? (
            <>
              <span className="font-medium text-foreground">{selectedCount} selected</span>
              {!individualOnly && selectedCount - selectedMarkedCount < candidateCount ? (
                <button type="button" onClick={onSelectAll} disabled={locked} className={textButtonClass}>
                  Select all
                </button>
              ) : null}
              {!individualOnly && (
                <button
                  type="button"
                  onClick={onInvertSelection}
                  disabled={locked}
                  className="text-xs text-secondary hover:text-foreground disabled:cursor-not-allowed disabled:opacity-50"
                >
                  Invert
                </button>
              )}
              <button
                type="button"
                onClick={onSelectNone}
                disabled={locked}
                className="text-xs text-secondary hover:text-foreground disabled:cursor-not-allowed disabled:opacity-50"
              >
                Deselect all
              </button>
            </>
          ) : candidateCount > 0 ? (
            <>
              <span className="text-secondary">Select the faces that are {name} to link them.</span>
              {!individualOnly && (
                <button type="button" onClick={onSelectAll} disabled={locked} className={textButtonClass}>
                  {endless ? `Select all ${candidateCount} loaded` : `Select all ${candidateCount} unlinked`}
                </button>
              )}
            </>
          ) : (
            <span className="text-secondary">
              {markedCount > 0
                ? `Every unlinked face here is marked as not ${name}. Select one to link it after all.`
                : `No faces here can be linked to ${name}.`}
            </span>
          )}
        </div>
        {/* Mounted before it has anything to say, so assistive technology announces the outcome. */}
        <div role="status" className="text-xs text-secondary">
          {result ? <ReviewOutcome result={result} performerName={name} /> : null}
          {waitingForOtherBatch ? (
            <p className="mt-1">Another face's batch is saving. This review waits until it is done.</p>
          ) : null}
        </div>
        {refreshFailed ? (
          <div role="alert" className="mt-1 flex flex-wrap items-center gap-2 text-xs text-red-400">
            The list could not be refreshed, so it may show faces as they were before the last changes.
            <button
              type="button"
              onClick={onRetryRefresh}
              className="rounded-lg border border-border px-2 py-0.5 text-xs text-foreground transition-colors hover:border-accent"
            >
              Try again
            </button>
          </div>
        ) : null}
        {error ? (
          <div role="alert" className="mt-1 text-xs text-red-400">
            {error instanceof Error ? error.message : "Could not save the review."}
          </div>
        ) : null}
      </div>
      {selectedCount > 0 ? (
        <>
          <button
            type="button"
            onClick={onMarkNotPerformer}
            disabled={locked || newlySelectedCount === 0}
            title={
              newlySelectedCount === 0
                ? `The selected faces are already marked as not ${name}.`
                : `Remember the selected faces as someone else, so they stop being offered for ${name}.`
            }
            className={`inline-flex items-center gap-1.5 ${outlineButtonClass}`}
          >
            <UserX className="h-3.5 w-3.5" />
            {newlySelectedCount > 0 ? `Mark ${newlySelectedCount} as not ${name}` : `Mark as not ${name}`}
          </button>
          <button
            type="button"
            onClick={onLink}
            disabled={locked}
            className="inline-flex items-center gap-1.5 rounded-lg bg-emerald-600 px-3 py-1.5 text-sm font-medium text-white transition-colors hover:bg-emerald-500 disabled:cursor-not-allowed disabled:opacity-50"
          >
            <Link2 className="h-4 w-4" />
            {pending
              ? "Saving..."
              : `Link ${formatCount(selectedCount, "face")} to ${name}${
                  selectedMarkedCount > 0 ? `, including ${selectedMarkedCount} marked as not ${name}` : ""
                }`}
          </button>
        </>
      ) : null}
    </div>
  );
}

function ConsolidationNotice({
  performerId,
  batch,
  deferRefresh,
}: {
  performerId: number;
  batch: number;
  deferRefresh: boolean;
}) {
  const client = useQueryClient();
  const [discoveryDeadline] = useState(() => Date.now() + 10_000);
  const observed = useRef(false);
  const status = useQuery({
    queryKey: ["face-consolidation", performerId, batch],
    queryFn: async () => {
      const current = await faces.consolidation(performerId);
      // The event arrives asynchronously. Until this panel sees an active check, the provider
      // may still be reporting the outcome of an earlier batch for the same performer.
      if (current.state === "waiting" || current.state === "running") observed.current = true;
      return observed.current ? current : null;
    },
    gcTime: 0,
    retry: false,
    meta: { suppressGlobalError: true },
    refetchInterval: (query) => {
      if (query.state.status === "error") return false;
      if (!query.state.data) return Date.now() < discoveryDeadline ? 2000 : false;
      const state = query.state.data?.state;
      return state === "waiting" || state === "running" ? 5000 : false;
    },
  });
  const result = status.data;
  const merged = result?.state === "completed" && result.merged;
  useEffect(() => {
    if (!merged) return;
    void client.invalidateQueries({ queryKey: ["performer", performerId] });
    void client.invalidateQueries({ queryKey: ["face"] });
  }, [client, merged, performerId]);
  const refreshed = useRef(false);
  useEffect(() => {
    if (result?.state === "waiting" || result?.state === "running") refreshed.current = false;
    // Merging changes the active face and its neighbours. Keep the next selection stable until
    // the reviewer has finished with it, even when they cannot see the background job.
    if (!merged || deferRefresh || refreshed.current) return;
    refreshed.current = true;
    void client.invalidateQueries({ queryKey: ["faces"] });
  }, [client, merged, deferRefresh, result?.state]);

  if (status.isError || !result || result.state === "idle") return null;
  let message: string;
  switch (result.state) {
    case "waiting":
      message = result.quietSeconds
        ? `Automatic merge check queued. It can start ${result.quietSeconds} seconds after the last link to this performer.`
        : "Automatic merge check queued.";
      break;
    case "running":
      message = "Checking linked faces for safe merges. You can continue reviewing.";
      break;
    case "failed":
      message = "The automatic merge check did not finish. Your links were saved.";
      break;
    case "completed":
      message = result.merged
        ? "The latest automatic check merged matching faces."
        : "The latest automatic check merged no faces.";
      message += result.keptForReview
        ? " Some faces looked too different from the main face and stayed separate for review."
        : " Faces can stay separate if evidence is limited or you previously split them.";
      break;
    default:
      return null;
  }
  return (
    <p role="status" className="text-sm text-secondary">
      {message}
    </p>
  );
}

function ReviewOutcome({ result, performerName }: { result: FaceBatchLinkResult; performerName: string }) {
  const parts = [
    result.linked.length > 0 ? `Linked ${formatCount(result.linked.length, "face")} to ${performerName}.` : null,
    result.rejected.length > 0
      ? `Remembered ${formatCount(result.rejected.length, "face")} as not ${performerName}.`
      : null,
    result.skipped.length > 0
      ? `Left ${formatCount(result.skipped.length, "face")} unchanged: ${[...new Set(result.skipped.map((item) => item.reason))].join(" ")}`
      : null,
    result.failed.length > 0 ? `${formatCount(result.failed.length, "face")} could not be linked.` : null,
  ].filter(Boolean);
  return <p className="mt-1">{parts.join(" ")}</p>;
}
