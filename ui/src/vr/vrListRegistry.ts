import type {
  CriterionModifier,
  ExtensionFilterCriterion,
  FindFilter,
  PaginatedResponse,
  Video,
  VideoFilterCriteria,
} from "../api/types";
import type { VrProjection } from "./immersiveVideo";
import { VR_PROJECTIONS, VR_STEREO_MODES } from "./vrLayouts";

/**
 * A video list the headset can show: the same items, page and page size the browser's list shows.
 * Pages that render a video list hand one to their toolbar's "View in VR" button.
 */
export interface VrListSource {
  /** Shown above the wall, e.g. "Videos" or the tag's name. */
  label: string;
  /**
   * Identifies the list: which page it is on and its filters and sort, page number aside. When it
   * changes the wall reloads from the start; see {@link listKey}.
   */
  key: string;
  /** The list's current page and page size, so the wall starts near where the browser is. */
  page: number;
  perPage: number;
  /** Fetches a page exactly as the browser's list would, or narrowed or in another order when asked. */
  fetchPage: (
    page: number,
    perPage: number,
    narrow: NarrowFilter | null,
    sort: WallSort | null,
  ) => Promise<PaginatedResponse<Video>>;
  /** Moves the browser's list to the page the headset moved to. */
  setPage?: (page: number) => void;
}

/** Restricts a video object filter further. */
export type NarrowFilter = <T extends Record<string, unknown>>(objectFilter: T) => T;

/** One of the things the wall's "Showing" button goes through. */
export interface VrListChoice {
  id: string;
  /** Shown after "Showing:", so keep it to a word or two. */
  label: string;
  narrow: NarrowFilter | null;
}

interface RegisteredList {
  source: VrListSource;
  /** Path and query of the page that showed the list, so the headset can bring the browser back. */
  url: string;
}

// The list most recently shown to the user. It survives the page unmounting, so a video opened from
// it (in the browser or the headset) knows where "back" leads.
let lastList: RegisteredList | null = null;
// A live immersive session waiting for the list page to mount and show the wall in it.
let pendingWallSession: { session: object; url: string } | null = null;

/** Called by a list page while it is on screen; the newest registration wins. */
export function registerVrList(source: VrListSource): void {
  lastList = { source, url: `${window.location.pathname}${window.location.search}` };
}

/** The list the user last had on screen, if any. */
export function lastVrList(): RegisteredList | null {
  return lastList;
}

/**
 * Keeps a session alive for the list page at `url`, which claims it on mount with
 * {@link claimWallSession} and shows the wall in it. Unclaimed sessions are ended by the caller's timeout.
 */
export function offerWallSession(session: object, url: string): void {
  pendingWallSession = { session, url };
}

/** Takes the session waiting for this page, if the page is the one it was left for. */
export function claimWallSession(url: string): object | null {
  if (!pendingWallSession || pendingWallSession.url !== url) return null;
  const { session } = pendingWallSession;
  pendingWallSession = null;
  return session;
}

/** Whether a session is waiting for some list page. */
export function hasPendingWallSession(): boolean {
  return pendingWallSession != null;
}

/** Forgets a session nobody claimed. True when it was still waiting. */
export function dropWallSession(session: object): boolean {
  if (pendingWallSession?.session !== session) return false;
  pendingWallSession = null;
  return true;
}

/** A {@link VrListSource.key}: the current path plus whatever defines the list, with paging left out. */
export function listKey(
  filter: { page?: number; perPage?: number; [key: string]: unknown },
  ...extra: unknown[]
): string {
  const { page: _page, perPage: _perPage, ...rest } = filter as Record<string, unknown>;
  return JSON.stringify([window.location.pathname, rest, ...extra]);
}

/** The page's own title, as a label for the wall: Cove sets document.title to "<page> | <app>". */
export function pageLabel(fallback = "Videos"): string {
  const title = document.title.split(" | ")[0]?.trim();
  return title || fallback;
}

/** A video object filter restricted to VR videos, as the wall's "VR only" asks for. */
export function vrOnlyFilter<T extends Record<string, unknown>>(
  objectFilter: T,
): T & { isVrCriterion: { value: boolean } } {
  return { ...objectFilter, isVrCriterion: { value: true } };
}

/** Replaces the browser's whole sort, so `sorts` is there to clear a sort by several things. */
export type WallSort = Pick<FindFilter, "sort" | "direction" | "sorts" | "seed">;

/** What the wall's Sort button goes through after the browser's own order. */
export const WALL_SORTS: readonly { label: string; sort: string; direction: "asc" | "desc" }[] = [
  { label: "newest", sort: "created_at", direction: "desc" },
  { label: "release date", sort: "date", direction: "desc" },
  { label: "rating", sort: "rating", direction: "desc" },
  { label: "last played", sort: "last_played_at", direction: "desc" },
  { label: "longest", sort: "duration", direction: "desc" },
  { label: "random", sort: "random", direction: "asc" },
];

/** The sort at this place in {@link WALL_SORTS}, or null for the browser's. `seed` keeps random pages in step. */
export function wallSort(index: number | null, seed: number): WallSort | null {
  const chosen = index == null ? undefined : WALL_SORTS[index];
  if (!chosen) return null;
  const { sort, direction } = chosen;
  return { sort, direction, sorts: undefined, seed: sort === "random" ? seed : undefined };
}

interface WallFilterOption {
  id: string;
  label: string;
  criterion: { value: string | number | boolean; value2?: number; modifier?: CriterionModifier };
}

interface WallFilter {
  key: keyof VideoFilterCriteria;
  label: string;
  /** Width of its button in metres. */
  width: number;
  /** Only VR videos have a layout, so a list that leaves them out in the browser shows them once one is chosen. */
  layout?: boolean;
  options: readonly WallFilterOption[];
}

const MINUTES = 60;
const SHORT_LABELS: Partial<Record<VrProjection, string>> = { equirectangular: "Equirect.", flat: "3D film" };
const is = (value: string | number, label: string): WallFilterOption => ({
  id: String(value),
  label,
  criterion: { value, modifier: "EQUALS" },
});

/** The filters on the wall's toolbar, each with what its button goes through after "any". */
export const WALL_FILTERS: readonly WallFilter[] = [
  {
    key: "vrProjectionCriterion",
    label: "Projection",
    width: 0.62,
    layout: true,
    options: VR_PROJECTIONS.map(({ value, label }) => is(value, SHORT_LABELS[value] ?? label)),
  },
  {
    key: "vrFieldOfViewCriterion",
    label: "Angle",
    width: 0.38,
    layout: true,
    options: [180, 190, 200, 360].map((degrees) => is(degrees, `${degrees}°`)),
  },
  {
    key: "vrStereoModeCriterion",
    label: "Stereo",
    width: 0.6,
    layout: true,
    options: VR_STEREO_MODES.map(({ value, label }) => is(value, label)),
  },
  {
    key: "ratingCriterion",
    label: "Rating",
    width: 0.38,
    // Ratings are stored out of 100.
    options: [3, 4, 5].map((stars) => ({
      id: `${stars}`,
      label: stars === 5 ? "5★" : `${stars}★+`,
      criterion: { value: stars * 20 - 1, modifier: "GREATER_THAN" },
    })),
  },
  {
    key: "favoriteCriterion",
    label: "Favorites",
    width: 0.44,
    options: [{ id: "only", label: "only", criterion: { value: true } }],
  },
  {
    // By time watched: a play is counted only once a video has been watched to its end.
    key: "playDurationCriterion",
    label: "Watched",
    width: 0.42,
    options: [
      { id: "no", label: "no", criterion: { value: 0, modifier: "EQUALS" } },
      { id: "yes", label: "yes", criterion: { value: 0, modifier: "GREATER_THAN" } },
    ],
  },
  {
    key: "durationCriterion",
    label: "Length",
    width: 0.54,
    options: [
      { id: "short", label: "< 20 min", criterion: { value: 20 * MINUTES, modifier: "LESS_THAN" } },
      {
        id: "medium",
        label: "20–45 min",
        criterion: { value: 20 * MINUTES, value2: 45 * MINUTES, modifier: "BETWEEN" },
      },
      { id: "long", label: "> 45 min", criterion: { value: 45 * MINUTES, modifier: "GREATER_THAN" } },
    ],
  },
];

/** The id of the chosen option of each filter that is not "any". */
export type WallFilterChoice = Partial<Record<keyof VideoFilterCriteria, string>>;

/** The next setting of one filter: each option in turn, then any again. */
export function nextFilterChoice(chosen: WallFilterChoice, key: keyof VideoFilterCriteria): WallFilterChoice {
  const { options } = WALL_FILTERS.find((filter) => filter.key === key)!;
  const next = options[options.findIndex(({ id }) => id === chosen[key]) + 1];
  const { [key]: _previous, ...others } = chosen;
  return next ? { ...others, [key]: next.id } : others;
}

/** Narrows further to what the toolbar's filters are set to; these win over the browser's for the same thing. */
export function withWallFilters(narrow: NarrowFilter | null, chosen: WallFilterChoice): NarrowFilter | null {
  const active = WALL_FILTERS.filter(({ key }) => chosen[key] != null);
  if (active.length === 0) return narrow;
  const criteria = Object.fromEntries(
    active.map(({ key, options }) => [key, options.find(({ id }) => id === chosen[key])!.criterion]),
  );
  return (objectFilter) => {
    const filter = { ...(narrow ? narrow(objectFilter) : objectFilter), ...criteria };
    return active.some(({ layout }) => layout) ? vrOnlyFilter(filter) : filter;
  };
}

/**
 * Adds a choice to the "Showing" button of the video list in the headset: the videos that match a filter the
 * extension also offers in the browser. Returns what takes the choice away again.
 */
export function registerVrListChoice(choice: {
  /** Unique among all choices; start it with the extension's id. */
  id: string;
  label: string;
  criterion: ExtensionFilterCriterion;
}): () => void {
  const added: VrListChoice = {
    id: choice.id,
    label: choice.label,
    narrow: (objectFilter) => {
      const others = (objectFilter as { extensionCriteria?: ExtensionFilterCriterion[] }).extensionCriteria ?? [];
      return { ...objectFilter, extensionCriteria: [...others, choice.criterion] };
    },
  };
  addedChoices.add(added);
  return () => void addedChoices.delete(added);
}

const addedChoices = new Set<VrListChoice>();

/** VR videos first, then what extensions added, then everything. */
export function vrListChoices(): VrListChoice[] {
  return [
    { id: "vr", label: "VR only", narrow: vrOnlyFilter },
    ...addedChoices,
    { id: "all", label: "all videos", narrow: null },
  ];
}
