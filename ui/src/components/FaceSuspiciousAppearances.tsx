import { type Dispatch, type SetStateAction, useEffect, useMemo, useState } from "react";
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { ThumbsUp, WandSparkles } from "lucide-react";
import { faces } from "../api/client";
import type { Face, FaceAppearance, SimilarAppearances, SuspiciousAppearance } from "../api/types";
import { buildRouteUrl } from "../router/location";
import { normalizeQueryError } from "../utils/queryLoadState";
import {
  ACTION_BUTTON_CLASS,
  apiErrorMessage,
  AppearanceCard,
  type FaceMoveOutcome,
  hostKeyOf,
  type MoveRequest,
  moveFaceAppearancesInGroups,
  SelectedAppearancesBar,
  useAppearanceNavigation,
} from "./faceAppearanceMoves";
import { ConfirmDialog } from "./ConfirmDialog";
import { ListLoadError } from "./ListLoadError";
import { LoadedImage } from "./LoadedImage";
import { formatDuration } from "./shared";

const PAGE_SIZE = 60;
const GRID_CLASS = "grid grid-cols-[repeat(auto-fill,minmax(7.5rem,1fr))] gap-2";

const appearances = (count: number) => `${count.toLocaleString()} appearance${count === 1 ? "" : "s"}`;

/** The source of an appearance, at the time it was seen there. */
export function appearanceSourceUrl(item: SuspiciousAppearance) {
  return buildRouteUrl(
    item.hostType === "video"
      ? { page: "video", id: item.hostId, seekTo: item.seconds ?? undefined }
      : { page: "image", id: item.hostId },
  );
}

/** What the reviewer picked. The page keeps it, so a look at all appearances in between does not lose it. */
export interface SuspiciousSelection {
  /** Kept whole, so appearances selected on another page are still counted and moved. */
  chosen: Record<number, SuspiciousAppearance>;
  /** Found by Select similar, also those that were cleared again. */
  similar: SuspiciousAppearance[];
  /** Cleared one by one. Another search for similar ones does not select these again. */
  declined: ReadonlySet<number>;
}
export const NOTHING_SELECTED: SuspiciousSelection = { chosen: {}, similar: [], declined: new Set() };

/**
 * The appearances of one face that may show someone else, weakest match with the performer first. Here a reviewer
 * selects what does not belong, across pages and with help from the comparison, and moves exactly that.
 */
export function FaceSuspiciousAppearances({
  face,
  faceTitle,
  includeLess,
  onIncludeLessChange,
  selection,
  onSelectionChange: setSelection,
  canMove,
  onChanged,
  onMoved,
  onBusyChange,
}: {
  face: Face;
  faceTitle: string;
  /** Also list the appearances that are only somewhat unlike the performer. */
  includeLess: boolean;
  onIncludeLessChange: (value: boolean) => void;
  selection: SuspiciousSelection;
  onSelectionChange: Dispatch<SetStateAction<SuspiciousSelection>>;
  canMove: boolean;
  /** Called after appearances moved, so the page can reload. */
  onChanged: (hostTypes: FaceAppearance["hostType"][]) => void;
  onMoved: (outcomes: FaceMoveOutcome[]) => void;
  /** Told whether the user has unfinished work here. */
  onBusyChange?: (busy: boolean) => void;
}) {
  const queryClient = useQueryClient();
  const performerName = face.performerName || "the linked performer";
  const [page, setPage] = useState(1);
  const { chosen, similar, declined } = selection;
  const [notice, setNotice] = useState<string | null>(null);
  const [confirmingAll, setConfirmingAll] = useState(false);
  const [progress, setProgress] = useState<{ done: number; total: number } | null>(null);

  const query = useQuery({
    queryKey: ["face", face.id, "suspicious-appearances", includeLess, page],
    queryFn: () => faces.suspiciousAppearances(face.id, { includeLess, page, perPage: PAGE_SIZE }),
    placeholderData: keepPreviousData,
    meta: { suppressGlobalError: true },
  });
  const data = query.data;
  const pageCount = Math.max(1, Math.ceil((data?.totalCount ?? 0) / PAGE_SIZE));
  // A move or a decision can empty the last page.
  if (data && !query.isPlaceholderData && page > pageCount) setPage(pageCount);

  const items = useMemo(() => data?.items ?? [], [data]);
  const similarIds = useMemo(() => new Set(similar.map((item) => item.appearanceId)), [similar]);
  // The ones on this page stay in their place; the others have nowhere else to be seen.
  const addedElsewhere = useMemo(() => {
    const onPage = new Set(items.map((item) => item.appearanceId));
    return similar.filter((item) => !onPage.has(item.appearanceId));
  }, [items, similar]);
  // Also reaches a selected appearance that has left the list, for example after another analysis of its file.
  const selectedElsewhere = useMemo(() => {
    const onPage = new Set(items.map((item) => item.appearanceId));
    return Object.values(chosen).filter((item) => !onPage.has(item.appearanceId) && !similarIds.has(item.appearanceId));
  }, [items, chosen, similarIds]);

  const selected = Object.values(chosen);
  const places = new Set(selected.map(hostKeyOf)).size;
  const inseparable = selected.filter((item) => !item.groupKey).length;
  const summary = `${appearances(selected.length)} in ${places.toLocaleString()} ${places === 1 ? "place" : "places"}`;
  const total = (data?.comparedCount ?? 0) + (data?.notComparedCount ?? 0);
  const everything = total > 0 && selected.length >= total;

  const forget = (gone: ReadonlySet<number>) =>
    setSelection((current) => ({
      ...current,
      chosen: Object.fromEntries(Object.entries(current.chosen).filter(([id]) => !gone.has(Number(id)))),
      similar: current.similar.filter((item) => !gone.has(item.appearanceId)),
    }));
  const toggle = (item: SuspiciousAppearance) => {
    setNotice(null);
    setSelection((current) => {
      const { [item.appearanceId]: known, ...others } = current.chosen;
      const cleared = new Set(current.declined);
      if (known) cleared.add(item.appearanceId);
      else cleared.delete(item.appearanceId);
      return {
        ...current,
        chosen: known ? others : { ...current.chosen, [item.appearanceId]: item },
        declined: cleared,
      };
    });
  };

  const moveMutation = useMutation({
    meta: { suppressGlobalError: true },
    mutationFn: async (performer?: { id: number; name: string }) => {
      const requests = new Map<string, MoveRequest>();
      for (const item of selected) {
        const key = hostKeyOf(item);
        const request = requests.get(key) ?? {
          host: { hostType: item.hostType, hostId: item.hostId, title: item.title ?? "" },
          groupKeys: [],
          appearanceIds: [],
          // Always named: without names the provider would also move similar appearances that nobody selected.
          wholeHost: false,
        };
        if (item.groupKey) request.groupKeys.push(item.groupKey);
        request.appearanceIds?.push(item.appearanceId);
        requests.set(key, request);
      }
      try {
        return await moveFaceAppearancesInGroups(face.id, [...requests.values()], performer, (done) =>
          setProgress({ done, total: requests.size }),
        );
      } finally {
        setProgress(null);
      }
    },
    onSuccess: (outcomes) => {
      const failed = new Set(outcomes.filter((o) => o.error && o.targetFaceId == null).map((o) => hostKeyOf(o.host)));
      // What was cleared stays in view: it is still on this face.
      forget(new Set(selected.filter((item) => !failed.has(hostKeyOf(item))).map((item) => item.appearanceId)));
      onMoved(outcomes);
      if (outcomes.some((outcome) => outcome.linkedPerformerName)) {
        void queryClient.invalidateQueries({ queryKey: ["performers"] });
        void queryClient.invalidateQueries({ queryKey: ["performer"] });
      }
      onChanged([...new Set(outcomes.map((outcome) => outcome.host.hostType))]);
    },
  });

  const keepMutation = useMutation({
    meta: { suppressGlobalError: true },
    mutationFn: (ids: number[]) => faces.keepSuspiciousAppearances(face.id, { appearanceIds: ids }),
    onSuccess: ({ keptCount }, ids) => {
      forget(new Set(ids));
      // A search for similar ones must not bring back what the reviewer just called correct.
      setSelection((current) => ({ ...current, declined: new Set([...current.declined, ...ids]) }));
      setNotice(
        keptCount === 0
          ? "Nothing to mark: these appearances do not count as suspicious."
          : `Marked ${appearances(keptCount)} as correct. Cove no longer shows ${keptCount === 1 ? "it" : "them"} to you as suspicious.` +
              (keptCount < ids.length ? ` ${appearances(ids.length - keptCount)} did not need it.` : ""),
      );
      void queryClient.invalidateQueries({ queryKey: ["face", face.id, "suspicious-appearances"] });
      void queryClient.invalidateQueries({ queryKey: ["faces"] });
    },
  });

  const keepAllMutation = useMutation({
    meta: { suppressGlobalError: true },
    mutationFn: (expectedCount: number) => faces.keepSuspiciousAppearances(face.id, { all: true, expectedCount }),
    // The number can have changed since the page loaded, so the dialog must show the new one.
    onError: () => void queryClient.invalidateQueries({ queryKey: ["face", face.id, "suspicious-appearances"] }),
    onSuccess: ({ keptCount }) => {
      setConfirmingAll(false);
      setNotice(
        `Marked ${appearances(keptCount)} as correct. This face counts as suspicious again only when Cove finds a new doubtful appearance.`,
      );
      void queryClient.invalidateQueries({ queryKey: ["face", face.id, "suspicious-appearances"] });
      void queryClient.invalidateQueries({ queryKey: ["faces"] });
    },
  });

  const similarMutation = useMutation({
    meta: { suppressGlobalError: true },
    mutationFn: (ids: number[]) => faces.similarAppearances(face.id, ids),
    onSuccess: (found) => {
      const added = found.items.filter((item) => !declined.has(item.appearanceId));
      setSelection((current) => {
        const known = new Set(current.similar.map((item) => item.appearanceId));
        return {
          ...current,
          chosen: { ...Object.fromEntries(added.map((item) => [item.appearanceId, item])), ...current.chosen },
          similar: [...current.similar, ...added.filter((item) => !known.has(item.appearanceId))],
        };
      });
      setNotice(describeSimilar(found, added.length));
    },
  });

  const working =
    moveMutation.isPending || keepMutation.isPending || keepAllMutation.isPending || similarMutation.isPending;
  const busy = selected.length > 0 || working || confirmingAll;
  useEffect(() => {
    onBusyChange?.(busy);
  }, [busy, onBusyChange]);
  useEffect(() => () => onBusyChange?.(false), [onBusyChange]);

  const actionError = keepMutation.error ?? similarMutation.error;
  const act = (action: (ids: number[]) => void) => () => {
    setNotice(null);
    keepMutation.reset();
    similarMutation.reset();
    action(selected.map((item) => item.appearanceId));
  };

  const card = (item: SuspiciousAppearance) => (
    <SuspiciousCard
      key={item.appearanceId}
      item={item}
      isSelected={chosen[item.appearanceId] != null}
      isAdded={similarIds.has(item.appearanceId)}
      canMove={canMove}
      onToggle={working ? undefined : () => toggle(item)}
    />
  );

  const clear = () => {
    setNotice(null);
    setSelection(NOTHING_SELECTED);
  };
  const navigation = useAppearanceNavigation(!!data, selected.length > 0 && !working ? clear : undefined);
  if (query.isLoading) {
    return (
      <p data-subview-loading className="text-sm text-secondary" role="status">
        Comparing appearances...
      </p>
    );
  }
  if (!data) {
    return (
      <ListLoadError
        error={normalizeQueryError(query.error) ?? new Error("Loading failed")}
        onRetry={() => void query.refetch()}
        title="Could not load the suspicious appearances"
        className="mx-0 mt-0"
      />
    );
  }

  const allOnPageSelected = items.length > 0 && items.every((item) => chosen[item.appearanceId]);
  return (
    <div {...navigation} className="space-y-4">
      <div className="flex items-start gap-3 rounded-xl border border-border bg-card/60 p-3">
        {data.referenceDetectionId && (data.hasReference || data.suspiciousCount > 0) ? (
          <LoadedImage
            src={faces.detectionCropUrl(data.referenceDetectionId, 320, 1.15)}
            alt={`Reference for ${performerName}`}
            className="h-20 w-20 shrink-0 rounded-lg object-cover"
          />
        ) : null}
        <div className="min-w-0 space-y-1 text-sm text-secondary">
          <p className="font-semibold text-foreground">
            {data.suspiciousCount.toLocaleString()} suspicious of {data.comparedCount.toLocaleString()} compared
          </p>
          {data.suspiciousCount > 0 ? (
            <p>
              {data.concern === "weakLink"
                ? `No appearance looks like ${performerName}, so the whole face can be linked to the wrong performer. If they all show one other person, link the face to that performer instead of moving them.`
                : `These look least like ${performerName}. Select the ones that show someone else, then say who they are.`}
            </p>
          ) : null}
          {data.notComparedCount > 0 ? (
            <p>
              {appearances(data.notComparedCount)} could not be compared, because{" "}
              {data.notComparedCount === 1 ? "it has" : "they have"} no usable face sample. Check{" "}
              {data.notComparedCount === 1 ? "it" : "them"} under <strong>All</strong>.
            </p>
          ) : null}
        </div>
      </div>

      {query.isRefetchError ? (
        <ListLoadError
          error={normalizeQueryError(query.error) ?? new Error("Loading failed")}
          onRetry={() => void query.refetch()}
          title="Could not refresh the suspicious appearances"
          className="mx-0 mt-0"
        />
      ) : null}

      <div className="flex flex-wrap items-center gap-3 text-sm text-secondary">
        {items.length > 0 ? (
          <button
            type="button"
            className={ACTION_BUTTON_CLASS}
            disabled={working || query.isPlaceholderData}
            onClick={() => {
              setNotice(null);
              setSelection((current) => {
                const others = Object.fromEntries(
                  Object.entries(current.chosen).filter(
                    ([id]) => !items.some((item) => item.appearanceId === Number(id)),
                  ),
                );
                return {
                  ...current,
                  chosen: allOnPageSelected
                    ? others
                    : { ...others, ...Object.fromEntries(items.map((item) => [item.appearanceId, item])) },
                };
              });
            }}
          >
            {allOnPageSelected ? "Select none on this page" : "Select all on this page"}
          </button>
        ) : null}
        {data.suspiciousCount > 0 ? (
          <button
            type="button"
            className={ACTION_BUTTON_CLASS}
            disabled={busy}
            title={
              selected.length > 0 ? "Clear the selection first" : `All suspicious appearances do show ${performerName}`
            }
            onClick={() => {
              setNotice(null);
              keepAllMutation.reset();
              setConfirmingAll(true);
            }}
          >
            <ThumbsUp className="h-3.5 w-3.5" />
            Mark all as correct
          </button>
        ) : null}
        {includeLess || data.lessSuspiciousCount > 0 ? (
          <label className="inline-flex items-center gap-2">
            <input
              type="checkbox"
              checked={includeLess}
              onChange={(event) => {
                setPage(1);
                onIncludeLessChange(event.target.checked);
              }}
            />
            Also show less suspicious ({data.lessSuspiciousCount.toLocaleString()})
          </label>
        ) : null}
        {pageCount > 1 ? (
          <div className="ml-auto flex items-center gap-2">
            <button
              type="button"
              className={ACTION_BUTTON_CLASS}
              disabled={page === 1}
              onClick={() => setPage(page - 1)}
            >
              Previous
            </button>
            <span>
              Page {page} of {pageCount}
            </span>
            <button
              type="button"
              className={ACTION_BUTTON_CLASS}
              disabled={page >= pageCount}
              onClick={() => setPage(page + 1)}
            >
              Next
            </button>
          </div>
        ) : null}
      </div>

      {selectedElsewhere.length > 0 ? (
        <details className="rounded-xl border border-border p-3">
          <summary className="cursor-pointer text-sm text-secondary">
            {appearances(selectedElsewhere.length)} selected outside this page
          </summary>
          <ul className={`mt-3 ${GRID_CLASS}`}>{selectedElsewhere.map(card)}</ul>
        </details>
      ) : null}

      {addedElsewhere.length > 0 ? (
        <section aria-label="Added as similar" className="space-y-2">
          <h3 className="text-sm font-semibold text-foreground">
            Added as similar ({addedElsewhere.length.toLocaleString()})
          </h3>
          <ul className={GRID_CLASS}>{addedElsewhere.map(card)}</ul>
        </section>
      ) : null}

      {items.length > 0 ? (
        <section aria-label="Suspicious appearances" className="space-y-2" aria-busy={query.isPlaceholderData}>
          {addedElsewhere.length > 0 ? <h3 className="text-sm font-semibold text-foreground">Suspicious</h3> : null}
          <ul className={GRID_CLASS}>{items.map(card)}</ul>
        </section>
      ) : (
        <div className="rounded-xl border border-dashed border-border px-4 py-8 text-center text-sm text-secondary">
          {data.comparedCount === 0 ? (
            <p>None of the appearances of this face could be compared, so Cove cannot tell which ones are doubtful.</p>
          ) : !data.hasReference ? (
            <p>
              Cove has no trusted reference for {performerName}, so it cannot tell which appearances are doubtful. It
              needs pictures that agree with each other in at least three videos or images of one linked face.
            </p>
          ) : (
            <p>
              Nothing suspicious to review. This does not mean that every appearance is correct: a person who looks like{" "}
              {performerName} can still be among them.
            </p>
          )}
        </div>
      )}

      {selected.length > 0 ? (
        <SelectedAppearancesBar
          summary={summary}
          faceTitle={faceTitle}
          describeMove={(name) =>
            // The confirmation stays open over the page until the move is done.
            progress
              ? `Moving... ${progress.done.toLocaleString()} of ${progress.total.toLocaleString()} videos and images done. Keep this page open.`
              : (name
                  ? `They are taken off ${faceTitle}. Those that become new faces are combined into one face linked to ${name}. Those that match a face which already exists join it, and it is left as it is. `
                  : `They are taken off ${faceTitle} and put on the face they match, or on a new face. `) +
                (everything
                  ? `These are all appearances of this face, so ${faceTitle} is also marked as not present in the last of these videos or images.`
                  : "Only the selected appearances move.") +
                (places > 20 ? ` This takes a while for ${places.toLocaleString()} videos and images.` : "")
          }
          onMove={canMove ? moveMutation.mutateAsync : undefined}
          isMoving={moveMutation.isPending}
          moveBlocked={inseparable > 0 || keepMutation.isPending || similarMutation.isPending}
          clearBlocked={working}
          onClear={clear}
          status={
            actionError ? (
              <p className="mt-2 text-sm text-red-400" role="alert">
                {apiErrorMessage(actionError)}
              </p>
            ) : inseparable > 0 && canMove ? (
              <p className="mt-2 text-sm text-secondary">
                {appearances(inseparable)} cannot be told from another one in the same video or image. Clear{" "}
                {inseparable === 1 ? "it" : "them"} to move the others.
              </p>
            ) : notice ? (
              <p className="mt-2 text-sm text-secondary" role="status">
                {notice}
              </p>
            ) : null
          }
        >
          <button
            type="button"
            className={ACTION_BUTTON_CLASS}
            disabled={working}
            onClick={act(similarMutation.mutate)}
            title="Also select the other appearances of this face that look like the selected ones"
          >
            <WandSparkles className="h-3.5 w-3.5" />
            {similarMutation.isPending ? "Comparing..." : "Select similar"}
          </button>
          <button
            type="button"
            className={ACTION_BUTTON_CLASS}
            disabled={working}
            onClick={act(keepMutation.mutate)}
            title={`These do show ${performerName}`}
          >
            <ThumbsUp className="h-3.5 w-3.5" />
            Correct
          </button>
        </SelectedAppearancesBar>
      ) : notice ? (
        <p className="text-sm text-secondary" role="status">
          {notice}
        </p>
      ) : null}

      <ConfirmDialog
        open={confirmingAll}
        title={`Mark ${appearances(data.suspiciousCount)} as correct?`}
        message={`This says that ${data.suspiciousCount === 1 ? "it shows" : "they all show"} ${performerName}${
          pageCount > 1 ? ", also on the other pages" : ""
        }. Cove no longer shows ${data.suspiciousCount === 1 ? "it" : "them"} to you as suspicious.`}
        confirmLabel="Mark as correct"
        destructive={false}
        isPending={keepAllMutation.isPending}
        errorMessage={keepAllMutation.error ? apiErrorMessage(keepAllMutation.error) : null}
        onCancel={() => setConfirmingAll(false)}
        onConfirm={() => keepAllMutation.mutate(data.suspiciousCount)}
      />
    </div>
  );
}

function describeSimilar({ items, totalCount, selectionCompared }: SimilarAppearances, added: number) {
  if (selectionCompared === 0)
    return "None of the selected appearances has a usable face sample, so there is nothing to compare the others with.";
  const cleared = items.length - added;
  const rest =
    cleared > 0 ? ` ${appearances(cleared)} that you cleared before ${cleared === 1 ? "stays" : "stay"} cleared.` : "";
  if (added === 0) return `No other appearance on this face looks like the selected ones.${rest}`;
  return items.length < totalCount
    ? `Added ${added.toLocaleString()} of ${totalCount.toLocaleString()} similar appearances, the closest first. Move these, then select similar ones again for the rest.${rest}`
    : `Added ${appearances(added)}. Clear any that ${added === 1 ? "shows" : "show"} someone else.${rest}`;
}

function SuspiciousCard({
  item,
  isSelected,
  isAdded,
  canMove,
  onToggle,
}: {
  item: SuspiciousAppearance;
  isSelected: boolean;
  isAdded: boolean;
  canMove: boolean;
  onToggle?: () => void;
}) {
  const title = item.title || `${item.hostType === "image" ? "Image" : "Video"} #${item.hostId}`;
  const when = item.hostType === "video" && item.seconds != null ? formatDuration(item.seconds) : null;
  return (
    <AppearanceCard
      detectionId={item.detectionId}
      described={when ? `${title} at ${when}` : title}
      isSelected={isSelected}
      onToggle={onToggle}
      isCover={false}
      choosingCover={false}
      note={
        <>
          <span className="block">
            Similarity {item.similarity.toFixed(2)}
            {isAdded ? <span className="block font-semibold text-accent">Added as similar</span> : null}
          </span>
          {item.otherName ? (
            <span className="mt-1 flex items-center gap-1.5">
              {item.otherDetectionId ? (
                <LoadedImage
                  src={faces.detectionCropUrl(item.otherDetectionId, 320, 1.15)}
                  alt={`Reference for ${item.otherName}`}
                  className="h-10 w-10 shrink-0 rounded-md object-cover"
                  loading="lazy"
                />
              ) : null}
              <span className="min-w-0 break-words">Possibly {item.otherName}</span>
            </span>
          ) : null}
          {canMove && !item.groupKey ? <span className="block">Cannot be moved on its own</span> : null}
        </>
      }
    >
      <a
        href={appearanceSourceUrl(item)}
        target="_blank"
        rel="noopener noreferrer"
        className="min-w-0 truncate text-accent hover:underline"
        title={title}
        aria-label={`Open ${when ? `${title} at ${when}` : title} in a new tab`}
      >
        {when ? `${when} · ${title}` : title}
      </a>
    </AppearanceCard>
  );
}
