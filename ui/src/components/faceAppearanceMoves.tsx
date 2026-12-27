import { type ReactNode, useEffect, useRef, useState } from "react";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { Check, Fingerprint, Search, Star, UserCheck, UserX, X } from "lucide-react";
import { faces, performers } from "../api/client";
import type { FaceAppearance } from "../api/types";
import type { Route } from "../router/location";
import { getSearchResultState, normalizeQueryError } from "../utils/queryLoadState";
import { createRouteLinkProps } from "./cardNavigation";
import { ConfirmDialog } from "./ConfirmDialog";
import { ListLoadError } from "./ListLoadError";
import { LoadedImage } from "./LoadedImage";

export type AppearanceHost = Pick<FaceAppearance, "hostType" | "hostId" | "title">;

/** What happened to the selected appearances of one video or image. */
export interface FaceMoveOutcome {
  host: AppearanceHost;
  targetFaceId?: number;
  createdNewFace?: boolean;
  linkedPerformerName?: string;
  /** Nothing was left to move: marking an earlier video not present had already taken these along. */
  alreadyMoved?: boolean;
  error?: string;
}

export interface MoveRequest {
  host: AppearanceHost;
  groupKeys: string[];
  /** What the group keys stand for, so the server can refuse a move when that has changed. */
  appearanceIds?: number[];
  /** Every appearance of the face there is selected, so the face is not in that video or image at all. */
  wholeHost: boolean;
}

export const ACTION_BUTTON_CLASS =
  "inline-flex items-center gap-1.5 rounded-lg border border-border px-2.5 py-1.5 text-xs text-foreground transition-colors hover:border-accent disabled:cursor-not-allowed disabled:opacity-50";

// Search results are disabled only while they answer text already typed past; dimming them then would make the
// list blink on every keystroke.
const RESULT_BUTTON_CLASS =
  "inline-flex items-center gap-1.5 rounded-lg border border-border px-2.5 py-1.5 text-xs text-foreground transition-colors hover:border-accent disabled:cursor-wait";

export const hostKeyOf = (host: Pick<FaceAppearance, "hostType" | "hostId">) => `${host.hostType}:${host.hostId}`;

/** The server's own explanation from a failed request, without the transport wrapping. */
export function apiErrorMessage(error: unknown) {
  const message = error instanceof Error ? error.message : String(error);
  const match = /^API Error \d+: ?([\s\S]*)$/.exec(message);
  if (!match) return message || "The request failed.";
  try {
    const parsed = JSON.parse(match[1]);
    return parsed?.error || parsed?.detail || parsed?.title || match[1];
  } catch {
    return match[1] || message;
  }
}

/**
 * Moves the selected appearances off the face and optionally links the faces they land on to a performer. The
 * server does all of it in one request: only faces created by the move are linked, after being combined into
 * one, and appearances that joined a face which already existed leave that face alone.
 */
export async function moveFaceAppearances(
  faceId: number,
  requests: MoveRequest[],
  performer?: { id: number; name: string },
  combineWithFaceId?: number,
): Promise<FaceMoveOutcome[]> {
  try {
    const result = await faces.moveAppearances(faceId, {
      moves: requests.map((request) => ({
        hostType: request.host.hostType,
        hostId: request.host.hostId,
        // Left out for a whole video or image: everything the face has there moves.
        groupKeys: request.wholeHost ? undefined : request.groupKeys,
        appearanceIds: request.appearanceIds,
      })),
      performerId: performer?.id,
      combineWithFaceId,
    });
    // Answered in the order asked, one outcome for each video or image.
    return requests.map((request, index): FaceMoveOutcome => {
      const outcome = result.outcomes[index];
      if (!outcome) return { host: request.host, error: "The server did not say what happened here." };
      return {
        host: request.host,
        targetFaceId: outcome.targetFaceId ?? undefined,
        createdNewFace: outcome.createdNewFace,
        linkedPerformerName: outcome.linkedPerformerName ?? undefined,
        alreadyMoved: outcome.alreadyMoved || undefined,
        error: outcome.error ?? undefined,
      };
    });
  } catch (error) {
    // The server finishes a move it has begun whether or not anyone waits for the answer.
    const timedOut = error instanceof DOMException && error.name === "TimeoutError";
    const message = timedOut
      ? "This is taking long and may still be finishing. Reload the page in a moment to see what was moved."
      : apiErrorMessage(error);
    return requests.map((request) => ({ host: request.host, error: message }));
  }
}

/**
 * Files in one request of a long move. A provider can take a second or more for each file, so a hundred of them
 * in one request can outlast its timeout.
 */
const MOVE_GROUP_SIZE = 10;

/**
 * Moves appearances on many files as several requests, one after another, and reports how many files are done.
 * New faces of one person are still combined into one: each part names the face an earlier part created. Stops
 * when a whole part fails, because the next ones would most likely fail as well.
 */
export async function moveFaceAppearancesInGroups(
  faceId: number,
  requests: MoveRequest[],
  performer: { id: number; name: string } | undefined,
  onProgress: (done: number) => void,
): Promise<FaceMoveOutcome[]> {
  const outcomes: FaceMoveOutcome[] = [];
  const created = new Set<number>();
  let combineWithFaceId: number | undefined;
  for (let start = 0; start < requests.length; start += MOVE_GROUP_SIZE) {
    const group = requests.slice(start, start + MOVE_GROUP_SIZE);
    onProgress(start);
    const result = await moveFaceAppearances(faceId, group, performer, combineWithFaceId);
    for (const outcome of result) {
      if (outcome.createdNewFace && outcome.targetFaceId != null) created.add(outcome.targetFaceId);
      if (performer && outcome.linkedPerformerName) combineWithFaceId = outcome.targetFaceId;
    }
    outcomes.push(...result);
    if (result.every((outcome) => outcome.error && outcome.targetFaceId == null)) {
      outcomes.push(
        ...requests.slice(start + MOVE_GROUP_SIZE).map((request) => ({
          host: request.host,
          error: "Not started, because the files before it could not be moved.",
        })),
      );
      break;
    }
  }
  // To the server, a face that an earlier part created is one that already existed.
  return outcomes.map((outcome) =>
    outcome.targetFaceId != null && created.has(outcome.targetFaceId) ? { ...outcome, createdNewFace: true } : outcome,
  );
}

/** One appearance of the face: its picture, which selects it, and where it is. */
export function AppearanceCard({
  detectionId,
  described,
  isSelected,
  onToggle,
  isCover,
  onChooseCover,
  choosingCover,
  note,
  children,
}: {
  detectionId?: number | null;
  described: string;
  isSelected: boolean;
  /** Left out when the appearance cannot be moved. */
  onToggle?: () => void;
  isCover: boolean;
  /** Left out when the user may not change the face. */
  onChooseCover?: (detectionId: number) => void;
  choosingCover: boolean;
  note?: ReactNode;
  /** The link to where the appearance is. */
  children: ReactNode;
}) {
  const image =
    detectionId != null ? (
      // Tight crop: the point is telling one face from the others in the same shot.
      <LoadedImage
        src={faces.detectionCropUrl(detectionId, 320, 1.15)}
        alt={`Face in ${described}`}
        className="h-full w-full object-cover"
        loading="lazy"
      />
    ) : (
      <div className="flex h-full w-full items-center justify-center text-muted">
        <Fingerprint className="h-8 w-8" />
      </div>
    );
  return (
    <li
      className={`overflow-hidden rounded-xl border ${
        isSelected ? "border-accent bg-accent/10" : "border-border bg-surface/60"
      }`}
    >
      {onToggle ? (
        <button
          type="button"
          onClick={onToggle}
          aria-pressed={isSelected}
          aria-label={`Select the appearance in ${described}`}
          className="group relative block aspect-square w-full bg-surface/70"
        >
          {image}
          <span
            className={`absolute right-1.5 top-1.5 inline-flex h-6 w-6 items-center justify-center rounded-full border ${
              isSelected
                ? "border-accent bg-accent text-white"
                : "border-white/30 bg-black/50 text-transparent group-hover:text-white/60 group-focus-visible:text-white/60"
            }`}
          >
            <Check className="h-3.5 w-3.5" />
          </span>
        </button>
      ) : (
        <div className="aspect-square w-full bg-surface/70">{image}</div>
      )}
      <div className="flex items-center justify-between gap-1 px-2 py-1.5 text-xs">
        {children}
        {isCover ? (
          <span className="font-semibold uppercase tracking-wide text-accent">Cover</span>
        ) : onChooseCover && detectionId != null ? (
          <button
            type="button"
            className="text-secondary hover:text-accent disabled:opacity-50"
            disabled={choosingCover}
            onClick={() => onChooseCover(detectionId)}
            aria-label={`Use as cover: ${described}`}
            title="Use as cover"
          >
            <Star className="h-3.5 w-3.5" />
          </button>
        ) : null}
      </div>
      {note ? <div className="px-2 pb-1.5 text-xs text-muted">{note}</div> : null}
    </li>
  );
}

/** How many results of a move are listed before the rest are asked for. */
const COLLAPSED_OUTCOME_LIMIT = 10;

export function PerformerChoice({ onChoose }: { onChoose: (performer: { id: number; name: string }) => void }) {
  const [search, setSearch] = useState("");
  const term = search.trim();
  const query = useQuery({
    queryKey: ["performers", "face-appearance-move", term],
    queryFn: () => performers.find({ q: term, page: 1, perPage: 6 }),
    enabled: term.length >= 2,
    // Keep the last results on screen while the next keystroke searches, instead of flashing to a loading
    // line on every key; they are disabled meanwhile because they answer the previous text.
    placeholderData: keepPreviousData,
  });
  const matches = query.data?.items ?? [];
  const searchState = getSearchResultState(query, matches.length);

  return (
    <div className="mt-3 space-y-2">
      <div className="relative">
        <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-muted" />
        <input
          type="text"
          value={search}
          onChange={(event) => setSearch(event.target.value)}
          placeholder="Who is this? Search performers"
          aria-label="Search performers"
          autoFocus
          className="w-full rounded-lg border border-border bg-input py-2 pl-9 pr-3 text-sm text-foreground outline-none focus:border-accent"
        />
      </div>
      {term.length < 2 ? null : searchState === "error" ? (
        <ListLoadError
          error={normalizeQueryError(query.error) ?? new Error("Search failed")}
          onRetry={() => void query.refetch()}
          title="Could not search performers"
          className="mt-1"
        />
      ) : searchState === "searching" ? (
        <p className="text-sm text-secondary">Searching performers...</p>
      ) : searchState === "empty" ? (
        <p className="text-sm text-secondary">No performers matched that search.</p>
      ) : (
        <div className="flex flex-wrap gap-2" aria-busy={query.isPlaceholderData || undefined}>
          {matches.map((performer) => (
            <button
              key={performer.id}
              type="button"
              disabled={query.isPlaceholderData}
              className={RESULT_BUTTON_CLASS}
              onClick={() => onChoose({ id: performer.id, name: performer.name })}
            >
              {performer.name}
            </button>
          ))}
        </div>
      )}
    </div>
  );
}

export function MoveOutcomeList({
  outcomes,
  onNavigate,
  onDismiss,
}: {
  outcomes: FaceMoveOutcome[];
  onNavigate: (r: any) => void;
  onDismiss: () => void;
}) {
  const sectionRef = useRef<HTMLElement>(null);
  const [showAll, setShowAll] = useState(false);
  // A whole gallery can be moved at once. What went wrong is then listed first, so it is not folded away.
  const isLong = outcomes.length > COLLAPSED_OUTCOME_LIMIT;
  const failed = outcomes.filter((outcome) => outcome.error);
  const visibleOutcomes = !isLong
    ? outcomes
    : [...failed, ...outcomes.filter((outcome) => !outcome.error)].slice(
        0,
        showAll ? undefined : COLLAPSED_OUTCOME_LIMIT,
      );
  // The move is confirmed from the bottom of a long list; bring its result into view.
  useEffect(() => {
    sectionRef.current?.scrollIntoView?.({ block: "nearest" });
  }, [outcomes]);
  return (
    <section
      ref={sectionRef}
      className="rounded-xl border border-border bg-card/70 p-3"
      aria-label="Moved appearances"
      role="status"
    >
      <div className="flex items-start justify-between gap-3">
        <h3 className="text-sm font-semibold text-foreground">Moved appearances</h3>
        <button type="button" className={ACTION_BUTTON_CLASS} onClick={onDismiss}>
          Dismiss
        </button>
      </div>
      <ul className="mt-2 space-y-1 text-sm text-secondary">
        {visibleOutcomes.map((outcome) => {
          const route = { page: "face", id: outcome.targetFaceId };
          return (
            <li key={hostKeyOf(outcome.host)}>
              <span className="text-foreground">
                {outcome.host.title || `${outcome.host.hostType} #${outcome.host.hostId}`}
              </span>
              {": "}
              {outcome.targetFaceId != null ? (
                <>
                  {outcome.createdNewFace ? "moved to a " : "joined the "}
                  <a
                    {...createRouteLinkProps<HTMLAnchorElement>(route as Route, () => onNavigate(route))}
                    className="text-accent hover:underline"
                  >
                    {outcome.createdNewFace ? "new face" : "existing face"}
                  </a>
                  {outcome.linkedPerformerName
                    ? `, linked to ${outcome.linkedPerformerName}`
                    : outcome.createdNewFace
                      ? ""
                      : ", which was left as it is"}
                  {outcome.error ? `. ${outcome.error}` : "."}
                </>
              ) : outcome.alreadyMoved ? (
                "already moved along with the appearances of another video."
              ) : (
                <span className="text-red-200">{outcome.error ?? "nothing was moved."}</span>
              )}
            </li>
          );
        })}
      </ul>
      {isLong ? (
        <div className="mt-2 flex flex-wrap items-center gap-3 text-xs text-muted">
          {failed.length > 0 ? (
            <span className="text-red-200">
              {failed.length} of {outcomes.length} had a problem.
            </span>
          ) : null}
          <button
            type="button"
            className={ACTION_BUTTON_CLASS}
            aria-expanded={showAll}
            onClick={() => setShowAll((value) => !value)}
          >
            {showAll ? "Show fewer" : `Show all ${outcomes.length}`}
          </button>
        </div>
      ) : null}
    </section>
  );
}

/**
 * What can be done with the selected appearances: say who they are, or only that they are someone else. Asks for
 * one confirmation, and stays while the move runs.
 */
export function SelectedAppearancesBar({
  summary,
  faceTitle,
  describeMove,
  onMove,
  isMoving,
  status,
  moveBlocked,
  clearBlocked,
  onClear,
  children,
}: {
  /** What is selected, as in "3 appearances in 2 places". */
  summary: string;
  faceTitle: string;
  /** What the confirmation says will happen, with or without a performer. */
  describeMove: (performerName?: string) => string;
  /** Left out when appearances cannot be moved. Resolves when the move is over. */
  onMove?: (performer?: { id: number; name: string }) => Promise<unknown>;
  isMoving: boolean;
  status?: ReactNode;
  moveBlocked?: boolean;
  clearBlocked?: boolean;
  onClear: () => void;
  /** More actions, before the ones that move. */
  children?: ReactNode;
}) {
  const [pendingMove, setPendingMove] = useState<{ performer?: { id: number; name: string } } | null>(null);
  const [choosingPerformer, setChoosingPerformer] = useState(false);
  const [error, setError] = useState<string | null>(null);
  const move = async () => {
    setError(null);
    try {
      await onMove?.(pendingMove?.performer);
      setPendingMove(null);
      setChoosingPerformer(false);
    } catch (reason) {
      setError(apiErrorMessage(reason));
    }
  };

  return (
    <>
      <div
        className="sticky bottom-3 z-10 rounded-xl border border-accent/60 bg-card p-3 shadow-lg"
        role="region"
        aria-label="Selected appearances"
      >
        <div className="flex flex-wrap items-center gap-2">
          <p className="mr-auto text-sm text-foreground" aria-live="polite">
            {summary} selected
          </p>
          {children}
          {onMove ? (
            <>
              <button
                type="button"
                className={ACTION_BUTTON_CLASS}
                aria-expanded={choosingPerformer}
                disabled={isMoving || moveBlocked}
                onClick={() => setChoosingPerformer((open) => !open)}
              >
                <UserCheck className="h-3.5 w-3.5" />
                This is...
              </button>
              <button
                type="button"
                className={ACTION_BUTTON_CLASS}
                disabled={isMoving || moveBlocked}
                onClick={() => setPendingMove({})}
              >
                <UserX className="h-3.5 w-3.5" />
                Not this person
              </button>
            </>
          ) : null}
          <button type="button" className={ACTION_BUTTON_CLASS} disabled={isMoving || clearBlocked} onClick={onClear}>
            <X className="h-3.5 w-3.5" />
            Clear
          </button>
        </div>
        {status}
        {choosingPerformer && !moveBlocked && !isMoving ? (
          <PerformerChoice onChoose={(performer) => setPendingMove({ performer })} />
        ) : null}
      </div>
      <ConfirmDialog
        open={pendingMove != null}
        title={
          pendingMove?.performer
            ? `Move ${summary} to ${pendingMove.performer.name}?`
            : `Move ${summary} off ${faceTitle}?`
        }
        message={describeMove(pendingMove?.performer?.name)}
        confirmLabel="Move"
        destructive={false}
        isPending={isMoving}
        errorMessage={error}
        onCancel={() => setPendingMove(null)}
        onConfirm={() => void move()}
      />
    </>
  );
}
