import { type Dispatch, type SetStateAction, useEffect, useMemo, useState } from "react";
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { ThumbsUp } from "lucide-react";
import { faces } from "../api/client";
import type { Face, FaceAppearance, SuspiciousAppearance } from "../api/types";
import { buildRouteUrl } from "../router/location";
import { normalizeQueryError } from "../utils/queryLoadState";
import {
  ACTION_BUTTON_CLASS,
  apiErrorMessage,
  AppearanceCard,
  type FaceMoveOutcome,
  hostKeyOf,
  type MoveRequest,
  moveFaceAppearances,
  SelectedAppearancesBar,
} from "./faceAppearanceMoves";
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
}
export const NOTHING_SELECTED: SuspiciousSelection = { chosen: {} };

/**
 * The appearances of one face that may show someone else, weakest match with the performer first. Here a reviewer
 * selects what does not belong, across pages, and moves exactly that.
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
  const { chosen } = selection;
  const [notice, setNotice] = useState<string | null>(null);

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
  // Also reaches a selected appearance that has left the list, for example after another analysis of its file.
  const selectedElsewhere = useMemo(() => {
    const onPage = new Set(items.map((item) => item.appearanceId));
    return Object.values(chosen).filter((item) => !onPage.has(item.appearanceId));
  }, [items, chosen]);

  const selected = Object.values(chosen);
  const places = new Set(selected.map(hostKeyOf)).size;
  const inseparable = selected.filter((item) => !item.groupKey).length;
  const summary = `${appearances(selected.length)} in ${places.toLocaleString()} ${places === 1 ? "place" : "places"}`;
  const total = (data?.comparedCount ?? 0) + (data?.notComparedCount ?? 0);
  const everything = total > 0 && selected.length >= total;

  const forget = (gone: ReadonlySet<number>) =>
    setSelection((current) => ({
      chosen: Object.fromEntries(Object.entries(current.chosen).filter(([id]) => !gone.has(Number(id)))),
    }));
  const toggle = (item: SuspiciousAppearance) => {
    setNotice(null);
    setSelection((current) => {
      const { [item.appearanceId]: known, ...others } = current.chosen;
      return { chosen: known ? others : { ...current.chosen, [item.appearanceId]: item } };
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
      return moveFaceAppearances(face.id, [...requests.values()], performer);
    },
    onSuccess: (outcomes) => {
      const failed = new Set(outcomes.filter((o) => o.error && o.targetFaceId == null).map((o) => hostKeyOf(o.host)));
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
      setNotice(
        keptCount === 0
          ? "Nothing to mark: these appearances do not count as suspicious."
          : `Marked ${appearances(keptCount)} as correct. Cove no longer shows ${keptCount === 1 ? "it" : "them"} to you as suspicious.` +
              (keptCount < ids.length ? ` ${appearances(ids.length - keptCount)} did not need it.` : ""),
      );
      void queryClient.invalidateQueries({ queryKey: ["face", face.id, "suspicious-appearances"] });
      void queryClient.invalidateQueries({ queryKey: ["faces", "assignments"] });
    },
  });

  const working = moveMutation.isPending || keepMutation.isPending;
  const busy = selected.length > 0 || working;
  useEffect(() => {
    onBusyChange?.(busy);
  }, [busy, onBusyChange]);
  useEffect(() => () => onBusyChange?.(false), [onBusyChange]);

  const actionError = keepMutation.error;
  const act = (action: (ids: number[]) => void) => () => {
    setNotice(null);
    keepMutation.reset();
    action(selected.map((item) => item.appearanceId));
  };

  const card = (item: SuspiciousAppearance) => (
    <SuspiciousCard
      key={item.appearanceId}
      item={item}
      isSelected={chosen[item.appearanceId] != null}
      canMove={canMove}
      onToggle={working ? undefined : () => toggle(item)}
    />
  );

  if (query.isLoading) {
    return (
      <p className="text-sm text-secondary" role="status">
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
    <div className="space-y-4">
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
                ? `No appearance looks like ${performerName}, so the whole face can be linked to the wrong performer.`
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

      {items.length > 0 ? (
        <section aria-label="Suspicious appearances" className="space-y-2" aria-busy={query.isPlaceholderData}>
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
            (name
              ? `They are taken off ${faceTitle}. Those that become new faces are combined into one face linked to ${name}. Those that match a face which already exists join it, and it is left as it is. `
              : `They are taken off ${faceTitle} and put on the face they match, or on a new face. `) +
            (everything
              ? `These are all appearances of this face, so ${faceTitle} is also marked as not present in the last of these videos or images.`
              : "Only the selected appearances move.") +
            (places > 20 ? ` This takes a while for ${places.toLocaleString()} videos and images.` : "")
          }
          onMove={canMove ? moveMutation.mutateAsync : undefined}
          isMoving={moveMutation.isPending}
          moveBlocked={inseparable > 0 || keepMutation.isPending}
          clearBlocked={working}
          onClear={() => {
            setNotice(null);
            setSelection(NOTHING_SELECTED);
          }}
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
    </div>
  );
}

function SuspiciousCard({
  item,
  isSelected,
  canMove,
  onToggle,
}: {
  item: SuspiciousAppearance;
  isSelected: boolean;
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
          <span className="block">Similarity {item.similarity.toFixed(2)}</span>
          {item.otherName ? <span className="block break-words">Possibly {item.otherName}</span> : null}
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
