import { useEffect, useId, useMemo, useRef, useState, type ReactNode } from "react";
import { keepPreviousData, useIsMutating, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import {
  Eye,
  Film,
  Fingerprint,
  Images,
  Link2,
  Link2Off,
  Merge,
  MoreVertical,
  Pencil,
  Save,
  Scissors,
  Search,
  Sparkles,
  Trash2,
  UserPlus,
  UserX,
} from "lucide-react";
import { faces, performers } from "../api/client";
import type {
  BoolCriterion,
  Face,
  FaceAppearance,
  FaceBatchLinkRequest,
  FaceBatchLinkResult,
  FaceDeleteImpact,
  FaceSimilar,
  FaceSuggestion,
  FindFilter,
  PaginatedResponse,
  StringCriterion,
} from "../api/types";
import { useAuth } from "../auth/AuthContext";
import { canDeleteEntity, canReadEntity, canWriteEntity } from "../auth/visibility";
import { useBackNavigation } from "../hooks/useBackNavigation";
import { useAutocomplete } from "../hooks/useAutocomplete";
import { useEntityEngagement } from "../hooks/useEntityEngagement";
import { AutocompleteDropdown } from "../components/AutocompleteDropdown";
import { ConfirmDialog } from "../components/ConfirmDialog";
import { FaceMergedFaces } from "../components/FaceMergedFaces";
import { DetailListPagination, DetailListToolbar } from "../components/DetailListToolbar";
import { ListLoadError } from "../components/ListLoadError";
import { ListQueryState } from "../components/ListQueryState";
import { FaceSuggestionsPanel } from "../components/FaceSuggestionsPanel";
import { hasConflictingMatch } from "../utils/faceSuggestions";
import { FaceSplitDialog } from "../components/FaceSplitDialog";
import { FACE_PATH_CRITERION, FACE_PATH_MODIFIERS } from "../components/faceFilterCriteria";
import type { CriterionDefinition } from "../components/filterCriteriaTypes";
import { useFaceCapabilities } from "../hooks/useFaceCapabilities";
import { FaceCompareDialog, readReferenceLinkInfo } from "../components/FaceCompareDialog";
import { buildFaceCarouselSampleImageUrls, buildFaceHeroImageUrls } from "../components/faceComparisonImages";
import {
  FaceAppearanceBreakdown,
  type FaceMoveOutcome,
  MoveOutcomeList,
  useFaceImageSources,
} from "../components/FaceAppearanceBreakdown";
import { faceDisplayName, faceShownName } from "../utils/faceDisplay";
import { DetailSkeleton } from "../components/DetailSkeleton";
import { EditModal } from "../components/EditModal";
import { EntityHeroLayout, HERO_PRIMARY_ACTION_BUTTON_CLASS } from "../components/EntityHeroLayout";
import { FloatingActionMenu } from "../components/FloatingActionMenu";
import { EntityDetailTabs } from "../components/EntityDetailTabs";
import { FaceAppearanceTile, FaceTile, SuggestedNameMarker } from "../components/EntityCards";
import { FieldProvenanceHover, formatDate } from "../components/shared";
import { useDetailListQuery } from "../hooks/useDetailListQuery";
import {
  DetailListStateCacheProvider,
  useDetailListUrlState,
  useDetailTabUrlState,
} from "../hooks/useDetailListUrlState";
import { toggleOptionsFromEvent, useMultiSelect, type MultiSelectToggleOptions } from "../hooks/useMultiSelect";
import { VirtualizedEntityGrid } from "../components/VirtualizedEntityLayouts";
import { getEntityCardMinWidthPx } from "../hooks/useEntityCardSize";
import { useDocumentTitle } from "../hooks/useDocumentTitle";
import type { DetailListDisplayMode } from "../components/DetailListToolbar";
import {
  getLoadError,
  getSearchResultState,
  isApiForbiddenError,
  isApiNotFoundError,
  normalizeQueryError,
} from "../utils/queryLoadState";
import { LoadedImage } from "../components/LoadedImage";
import { buildCurrentUrl, buildRoutePath, emitLocationChange, navigateToUrl } from "../router/location";

interface Props {
  id: number;
  onNavigate: (r: any) => void;
}

const FACE_TABS = ["overview", "appearances", "similar"] as const;

// A face can be merged into another while its page is open: linking it to a performer lets a face extension merge it
// into the performer's other faces in the background. The page then moves on to the face that kept its appearances,
// and marks the history entry it opens with this key so that page can say why it opened.
const OPENED_IN_PLACE_OF_MERGED_FACE = "openedInPlaceOfMergedFace";

/**
 * Opens the face another face was merged into in place of the merged face, replacing its history entry so Back
 * does not return to an empty face. The tab and list settings carry over, except the page number, which belongs to
 * the other face's list. `explain` makes the opened page say why it opened. Nothing happens once the user has
 * left the merged face's page: a merge can finish after that, and must not replace the page they are on.
 */
function openFaceInPlaceOfMergedFace(mergedFaceId: number, targetFaceId: number, explain: boolean) {
  // The same page is also served with a trailing slash.
  if (window.location.pathname.replace(/\/+$/, "") !== buildRoutePath({ page: "face", id: mergedFaceId })) return;
  const params = new URLSearchParams(window.location.search);
  params.delete("page");
  const url = buildCurrentUrl(buildRoutePath({ page: "face", id: targetFaceId }), params);
  const route = { page: "face", id: targetFaceId };
  if (
    navigateToUrl(url, { replace: true, state: explain ? { ...route, [OPENED_IN_PLACE_OF_MERGED_FACE]: true } : route })
  ) {
    window.scrollTo(0, 0);
  }
}

/** Whether the current history entry was opened for this face in place of a face merged into it. */
function wasOpenedInPlaceOfMergedFace(faceId: number): boolean {
  const state: unknown = window.history.state;
  if (state == null || typeof state !== "object") return false;
  const entry = state as Record<string, unknown>;
  return entry[OPENED_IN_PLACE_OF_MERGED_FACE] === true && entry.page === "face" && entry.id === faceId;
}

/**
 * Drops this face's mark once read, so a reload or a later Back to the entry does not repeat the explanation, and
 * tells the app so the route it keeps for the entry loses the mark too.
 */
function forgetOpenedInPlaceOfMergedFace(faceId: number) {
  if (!wasOpenedInPlaceOfMergedFace(faceId)) return;
  const { [OPENED_IN_PLACE_OF_MERGED_FACE]: _mark, ...rest } = window.history.state as Record<string, unknown>;
  window.history.replaceState(rest, "", window.location.href);
  emitLocationChange({ replace: true });
}

type FaceTab = (typeof FACE_TABS)[number];

function isFaceTab(value: string): value is FaceTab {
  return (FACE_TABS as readonly string[]).includes(value);
}

/** An unlinked similar face that can be selected and linked, including one already marked as someone else. */
function isSimilarReviewCandidate(face: FaceSimilar) {
  return face.performerId == null && face.mergedIntoFaceId == null && !face.ignored;
}

/** A candidate the grid selection can reach: one not marked "Not <performer>". */
function isUnmarkedCandidate(face: FaceSimilar) {
  return isSimilarReviewCandidate(face) && !face.rejectedForSourcePerformer;
}

/** A similar face opens on its own Similar Faces tab, so walking a chain of look-alikes stays one click per face. */
function similarFaceRoute(faceId: number) {
  return { page: "face", id: faceId, detailTab: "similar" satisfies FaceTab };
}

type FaceAppearanceListItem = FaceAppearance & { id: string | number };

const APPEARANCE_SORT_OPTIONS = [
  { value: "random", label: "Random" },
  { value: "last_seen", label: "Last Seen" },
  { value: "first_seen", label: "First Seen" },
  { value: "sample_count", label: "Frame Samples" },
  { value: "confidence", label: "Confidence" },
  { value: "host_type", label: "Host Type" },
  { value: "title", label: "Title" },
];
const SIMILAR_SORT_OPTIONS = [
  { value: "random", label: "Random" },
  { value: "distance", label: "Closest Match" },
  { value: "appearance_count", label: "Most Appearances" },
  { value: "video_count", label: "Most Videos" },
  { value: "image_count", label: "Most Images" },
  { value: "updated_at", label: "Recently Updated" },
  { value: "label", label: "Name" },
];

const SIMILAR_FACE_CRITERIA: CriterionDefinition[] = [
  { id: "linked", label: "Linked", type: "bool", filterKey: "linkedCriterion" },
  // Faces this user marked "Not <performer>" for the viewed face's performer; only a linked face has one.
  { id: "marked_not_performer", label: "Marked Not Performer", type: "bool", filterKey: "markedNotPerformerCriterion" },
  FACE_PATH_CRITERION,
];

/** The similar-faces endpoint takes flat params; keep only the criteria it understands. */
function readSimilarFaceFilters(objectFilter: Record<string, unknown>) {
  const linked = objectFilter.linkedCriterion as Partial<BoolCriterion> | undefined;
  const markedNotPerformer = objectFilter.markedNotPerformerCriterion as Partial<BoolCriterion> | undefined;
  const path = objectFilter.pathCriterion as Partial<StringCriterion> | undefined;
  const pathValue = typeof path?.value === "string" ? path.value.trim() : "";
  return {
    linked: typeof linked?.value === "boolean" ? linked.value : undefined,
    markedNotPerformer: typeof markedNotPerformer?.value === "boolean" ? markedNotPerformer.value : undefined,
    path: pathValue || undefined,
    pathModifier:
      pathValue && path?.modifier && FACE_PATH_MODIFIERS.includes(path.modifier) ? path.modifier : undefined,
  };
}

const SIMILAR_DEFAULT_FILTER: FindFilter = { page: 1, perPage: 18, sort: "distance", direction: "asc" };
const APPEARANCE_DEFAULT_FILTER: FindFilter = { page: 1, perPage: 24, sort: "last_seen", direction: "desc" };
const GRID_OR_LIST = ["grid", "list"] as const;
/** Every face's similar-faces batch shares this key, so any review can tell that one is saving. */
const SIMILAR_BATCH_MUTATION_KEY = ["faces", "batch-link"];
type GridOrList = (typeof GRID_OR_LIST)[number];
const NO_SIMILAR_FACE_FILTERS = readSimilarFaceFilters({});

function querySimilarFaces(
  faceId: number,
  similarFaceFilters: ReturnType<typeof readSimilarFaceFilters>,
  nextFilter: FindFilter,
) {
  return faces.similar(faceId, {
    q: nextFilter.q?.trim() || undefined,
    sort: nextFilter.sort,
    direction: nextFilter.direction,
    seed: nextFilter.seed,
    ...similarFaceFilters,
    page: nextFilter.page ?? 1,
    perPage: nextFilter.perPage ?? 18,
    k: 250,
  });
}

async function queryFaceAppearances(
  faceId: number,
  nextFilter: FindFilter,
): Promise<PaginatedResponse<FaceAppearanceListItem>> {
  const page = await faces.appearances(faceId, {
    q: nextFilter.q?.trim() || undefined,
    sort: nextFilter.sort,
    direction: nextFilter.direction,
    seed: nextFilter.seed,
    page: nextFilter.page ?? 1,
    perPage: nextFilter.perPage ?? 24,
  });
  return { ...page, items: page.items.map((appearance) => ({ ...appearance, id: appearance.appearanceId })) };
}

/**
 * A face list's settings live in the URL (page, page size, sort, search, filters and view), as on the other
 * detail pages, so Back and a shared link reopen the same view and another face starts from the defaults.
 * The URL keys are shared by the tabs, so each list mounts only while its tab is shown and the page's
 * DetailListStateCacheProvider brings its settings back when the tab is picked again. Zoom stays local, as
 * the other detail tabs keep it.
 */
function useFaceSimilarList(faceId: number) {
  const urlState = useDetailListUrlState<GridOrList>({
    stateKey: "similar",
    resetKey: "face-similar",
    builtInFilter: SIMILAR_DEFAULT_FILTER,
    defaultDisplayMode: "grid",
    allowedDisplayModes: GRID_OR_LIST,
    allowInfinitePageSize: true,
  });
  const similarFaceFilters = useMemo(() => readSimilarFaceFilters(urlState.objectFilter), [urlState.objectFilter]);
  const [zoomLevel, setZoomLevel] = useState(0);
  const query = useDetailListQuery<FaceSimilar>({
    queryKey: ["face", faceId, "similar", similarFaceFilters],
    filter: urlState.filter,
    queryFn: (nextFilter) => querySimilarFaces(faceId, similarFaceFilters, nextFilter),
  });
  const selection = useSimilarFaceSelection(
    query.data.items,
    query.infinitePageSize,
    JSON.stringify([faceId, query.infiniteFilterKey ?? null, similarFaceFilters]),
    query.infinitePageSize ? 1 : (urlState.filter.page ?? 1),
  );
  return { ...urlState, similarFaceFilters, zoomLevel, setZoomLevel, query, selection };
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
function useSimilarFaceSelection(items: FaceSimilar[], infinitePageSize: boolean, resetKey: string, page: number) {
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

  const candidates = new Map(items.filter(isSimilarReviewCandidate).map((face) => [face.id, face]));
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

type FaceSimilarList = ReturnType<typeof useFaceSimilarList>;

function FaceSimilarListScope({
  faceId,
  onBusyChange,
  children,
}: {
  faceId: number;
  /** Told whether faces are ticked for a batch not yet sent. */
  onBusyChange: (busy: boolean) => void;
  children: (list: FaceSimilarList) => ReactNode;
}) {
  const list = useFaceSimilarList(faceId);
  const busy = list.selection.selectedIds.size > 0;
  useEffect(() => {
    onBusyChange(busy);
  }, [busy, onBusyChange]);
  useEffect(() => () => onBusyChange(false), [onBusyChange]);
  return <>{children(list)}</>;
}

function useFaceAppearancesList(faceId: number) {
  const urlState = useDetailListUrlState<GridOrList>({
    stateKey: "appearances",
    resetKey: "face-appearances",
    builtInFilter: APPEARANCE_DEFAULT_FILTER,
    defaultDisplayMode: "list",
    allowedDisplayModes: GRID_OR_LIST,
    allowInfinitePageSize: true,
  });
  const [zoomLevel, setZoomLevel] = useState(0);
  // Endless scrolling exists only for the grid. The list view groups appearances by video and image and has
  // no endless form, so a link or a switch from the grid that asks for it shows the list by pages instead.
  const filter = useMemo(
    () =>
      urlState.displayMode === "list" && urlState.filter.perPage === 0
        ? { ...urlState.filter, perPage: APPEARANCE_DEFAULT_FILTER.perPage, page: 1 }
        : urlState.filter,
    [urlState.displayMode, urlState.filter],
  );
  const query = useDetailListQuery<FaceAppearanceListItem>({
    queryKey: ["face", faceId, "appearances"],
    filter,
    queryFn: (nextFilter) => queryFaceAppearances(faceId, nextFilter),
  });
  return { ...urlState, filter, zoomLevel, setZoomLevel, query };
}

type FaceAppearancesList = ReturnType<typeof useFaceAppearancesList>;

function FaceAppearancesListScope({
  faceId,
  children,
}: {
  faceId: number;
  children: (list: FaceAppearancesList) => ReactNode;
}) {
  const list = useFaceAppearancesList(faceId);
  return <>{children(list)}</>;
}

type FaceAppearanceHost = Pick<FaceAppearance, "hostType" | "hostId" | "title">;

function readSuggestionPerformerId(value: number | FaceSuggestion) {
  return typeof value === "number" ? value : value.performerId;
}

/**
 * The face page as App mounts it: a fresh page and list cache for every face, as the other detail pages
 * get, so one face's list settings never become another's starting point.
 */
export function FaceDetailRoute({ id, onNavigate }: Props) {
  return (
    <DetailListStateCacheProvider key={`face-${id}`}>
      <FaceDetailPage id={id} onNavigate={onNavigate} />
    </DetailListStateCacheProvider>
  );
}

function FaceDetailPage({ id, onNavigate }: Props) {
  const queryClient = useQueryClient();
  const { hasPermission, user } = useAuth();
  const canWriteFace = canWriteEntity("face", hasPermission);
  const canDeleteFace = canDeleteEntity("face", hasPermission);
  const canReadPerformers = canReadEntity("performer", hasPermission);
  const canEngageFace = canReadEntity("face", hasPermission) && (user?.kind === "user" || user?.kind === "system");
  const { backLabel, goBack, backAlternative, goToOrigin } = useBackNavigation({ page: "faces" }, onNavigate);
  const [showActionsMenu, setShowActionsMenu] = useState(false);
  const actionsMenuRef = useRef<HTMLDivElement | null>(null);

  const {
    data: face,
    isLoading,
    error: faceError,
    refetch: retryFace,
  } = useQuery({
    queryKey: ["face", id],
    queryFn: () => faces.get(id),
  });
  const faceLoadError = getLoadError(face, faceError);

  // A merged face has nothing left of its own; the face it was merged into holds its appearances. That face is
  // loaded so the page can open it instead (see below) or, when it cannot be opened, say so.
  const mergedIntoFaceId = face?.mergedIntoFaceId ?? null;
  const {
    data: mergeTarget,
    error: mergeTargetError,
    refetch: retryMergeTarget,
  } = useQuery({
    queryKey: ["face", mergedIntoFaceId],
    queryFn: () => faces.get(mergedIntoFaceId!),
    enabled: mergedIntoFaceId != null,
  });
  // A page opened in place of a merged face says why, until dismissed.
  const [openedForMergedFace, setOpenedForMergedFace] = useState(() => wasOpenedInPlaceOfMergedFace(id));
  const mergedFaceNoticeRef = useRef<HTMLDivElement | null>(null);
  useEffect(() => forgetOpenedInPlaceOfMergedFace(id), [id]);
  // Where focus goes when the note is dismissed: the selected tab, just below it.
  const tabsRef = useRef<HTMLDivElement | null>(null);

  // The tab lives in the URL ("?tab=similar"), so a link, a reload or Back opens the same tab.
  const { activeTab: urlTab, setActiveTab } = useDetailTabUrlState<string>("overview");
  const activeTab: FaceTab = isFaceTab(urlTab) ? urlTab : "overview";

  // The tab badges and the hero count read each list at its defaults, the query a list starts from, so they
  // share its cached answer. They ask for it only while their list is not on screen: the open list fetches
  // that answer itself at the defaults, and at other settings a second similar-faces search would only feed
  // a badge. The appearance count is asked for only when the face does not report one.
  const { data: similarCountPage, hasData: hasSimilarCount } = useDetailListQuery<FaceSimilar>({
    queryKey: ["face", id, "similar", NO_SIMILAR_FACE_FILTERS],
    filter: SIMILAR_DEFAULT_FILTER,
    queryFn: (nextFilter) => querySimilarFaces(id, NO_SIMILAR_FACE_FILTERS, nextFilter),
    enabled: activeTab !== "similar",
  });
  const { data: appearancesCountPage } = useDetailListQuery<FaceAppearanceListItem>({
    queryKey: ["face", id, "appearances"],
    filter: APPEARANCE_DEFAULT_FILTER,
    queryFn: (nextFilter) => queryFaceAppearances(id, nextFilter),
    enabled: activeTab !== "appearances" && face != null && !face.appearanceCount,
  });

  const { data: deleteImpact, isLoading: deleteImpactLoading } = useQuery({
    queryKey: ["face", id, "delete-impact"],
    queryFn: () => faces.deleteImpact(id),
    enabled: canDeleteFace,
  });

  const {
    data: faceSuggestionsData,
    isLoading: suggestionsLoading,
    error: suggestionsError,
    refetch: retrySuggestions,
  } = useQuery({
    queryKey: ["face", id, "suggestions"],
    queryFn: () => faces.suggestions(id),
    enabled: canWriteFace && face != null && face.performerId == null,
  });
  const suggestionsLoadError = getLoadError(faceSuggestionsData, suggestionsError);
  const faceSuggestions = faceSuggestionsData ?? [];
  const {
    data: faceDetectionsData,
    error: faceDetectionsError,
    refetch: retryFaceDetections,
  } = useQuery({
    queryKey: ["face", id, "detections"],
    queryFn: () => faces.detections(id),
    enabled: face != null,
  });
  const faceDetectionsLoadError = getLoadError(faceDetectionsData, faceDetectionsError);
  const faceDetections = useMemo(() => faceDetectionsData ?? [], [faceDetectionsData]);

  const [label, setLabel] = useState("");
  const [performerSearch, setPerformerSearch] = useState("");
  const [mergeSearch, setMergeSearch] = useState("");
  const [isEditModalOpen, setIsEditModalOpen] = useState(false);
  const [isMergeModalOpen, setIsMergeModalOpen] = useState(false);
  const [isCreatePerformerModalOpen, setIsCreatePerformerModalOpen] = useState(false);
  const [isDeleteDialogOpen, setIsDeleteDialogOpen] = useState(false);
  const [comparingSuggestion, setComparingSuggestion] = useState<FaceSuggestion | null>(null);
  const [newPerformerName, setNewPerformerName] = useState("");
  const [setNewPerformerImage, setSetNewPerformerImage] = useState(true);
  const labelInputRef = useRef<HTMLInputElement | null>(null);
  const mergeInputRef = useRef<HTMLInputElement | null>(null);

  const {
    favorite: faceFavorite,
    setFavorite: setFaceFavorite,
    favoritePending: faceFavoritePending,
  } = useEntityEngagement("face", id, {
    enabled: canEngageFace,
  });

  // Starts undefined so a face that is already cached on mount still fills the label.
  const [prevFace, setPrevFace] = useState<typeof face>(undefined);
  if (prevFace !== face) {
    setPrevFace(face);
    if (face) setLabel(face.label ?? "");
  }

  useEffect(() => {
    if (!isEditModalOpen) {
      return;
    }

    window.setTimeout(() => labelInputRef.current?.focus(), 0);
  }, [isEditModalOpen]);

  useEffect(() => {
    if (!isMergeModalOpen) {
      return;
    }

    window.setTimeout(() => mergeInputRef.current?.focus(), 0);
  }, [isMergeModalOpen]);

  const [prevCreatePerformerSource, setPrevCreatePerformerSource] = useState({
    open: isCreatePerformerModalOpen,
    faceLabel: face?.label,
  });
  if (
    prevCreatePerformerSource.open !== isCreatePerformerModalOpen ||
    prevCreatePerformerSource.faceLabel !== face?.label
  ) {
    setPrevCreatePerformerSource({ open: isCreatePerformerModalOpen, faceLabel: face?.label });
    if (isCreatePerformerModalOpen) {
      setNewPerformerName((current) => current.trim() || face?.label?.trim() || "");
    }
  }

  useEffect(() => {
    if (!showActionsMenu) {
      return;
    }

    const handlePointerDown = (event: PointerEvent) => {
      if (!actionsMenuRef.current?.contains(event.target as Node)) {
        setShowActionsMenu(false);
      }
    };

    document.addEventListener("pointerdown", handlePointerDown);
    return () => document.removeEventListener("pointerdown", handlePointerDown);
  }, [showActionsMenu]);

  const performerSearchTerm = performerSearch.trim();
  const mergeSearchTerm = mergeSearch.trim();
  const normalizedNewPerformerName = newPerformerName.trim();

  const performerMatchesQuery = useQuery({
    queryKey: ["face", id, "performer-search", performerSearchTerm],
    queryFn: () => performers.find({ q: performerSearchTerm, page: 1, perPage: 6 }),
    enabled: canWriteFace && performerSearchTerm.length >= 2,
    // Keep the last results on screen while the next keystroke searches, instead of flashing to a loading
    // line on every key; they are disabled meanwhile because they answer the previous text.
    placeholderData: keepPreviousData,
  });

  const mergeMatchesQuery = useQuery({
    queryKey: ["face", id, "merge-search", mergeSearchTerm],
    queryFn: () => faces.list({ q: mergeSearchTerm, merged: false, page: 1, perPage: 6 }),
    enabled: canWriteFace && mergeSearchTerm.length >= 2,
    placeholderData: keepPreviousData,
  });

  const invalidateFace = (updated?: Face) => {
    queryClient.invalidateQueries({ queryKey: ["face", id] });
    queryClient.invalidateQueries({ queryKey: ["face", id, "appearances"] });
    queryClient.invalidateQueries({ queryKey: ["face", id, "suggestions"] });
    queryClient.invalidateQueries({ queryKey: ["face", id, "similar"] });
    queryClient.invalidateQueries({ queryKey: ["faces"] });
    if (updated?.performerId != null) {
      queryClient.invalidateQueries({ queryKey: ["performer", updated.performerId] });
    }
    if (face?.performerId != null) {
      queryClient.invalidateQueries({ queryKey: ["performer", face.performerId] });
    }
  };

  const updateMutation = useMutation({
    mutationFn: (data: { label?: string }) =>
      faces.update(id, {
        label: data.label,
        performerId: face?.performerId,
        primarySourceKey: face?.primarySourceKey,
        ignored: face?.ignored ?? false,
      }),
    onSuccess: (updated) => {
      setIsEditModalOpen(false);
      invalidateFace(updated);
    },
  });

  const linkMutation = useMutation({
    mutationFn: (performerId?: number) => faces.link(id, { performerId }),
    onSuccess: (updated) => {
      setPerformerSearch("");
      invalidateFace(updated);
    },
  });

  const mergeMutation = useMutation({
    mutationFn: (targetFaceId: number) => faces.mergeInto(id, { targetFaceId }),
    onSuccess: (updated) => {
      setIsMergeModalOpen(false);
      invalidateFace(updated);
      // The merged face is now empty, so its history entry gives way to the face it was merged into.
      if (updated.mergedIntoFaceId != null) {
        void queryClient.invalidateQueries({ queryKey: ["face", updated.mergedIntoFaceId] });
        openFaceInPlaceOfMergedFace(id, updated.mergedIntoFaceId, false);
      }
    },
  });

  // The unlinked similar faces of a linked face can be selected and linked to its performer in one batch, or
  // marked as "not this performer" so they stop being offered for them. Faces left unselected are not touched.
  const [similarReviewOutcome, setSimilarReviewOutcome] = useState<FaceBatchLinkResult | null>(null);
  // Batches are read from the mutation cache rather than this page's observer, so a batch sent before the page
  // was left still holds the review when the reviewer comes back. Every face's review waits for any batch: two
  // batches at once could race, one linking a face the other is marking as someone else.
  const batchesInFlight = useIsMutating({ mutationKey: SIMILAR_BATCH_MUTATION_KEY });
  const ownBatchesInFlight = useIsMutating({
    mutationKey: SIMILAR_BATCH_MUTATION_KEY,
    predicate: (mutation) => (mutation.state.variables as { sourceFaceId?: number } | undefined)?.sourceFaceId === id,
  });
  const similarBatchInFlight = ownBatchesInFlight > 0;
  const otherFaceBatchInFlight = batchesInFlight > ownBatchesInFlight;
  const batchLinkSimilarMutation = useMutation({
    mutationKey: SIMILAR_BATCH_MUTATION_KEY,
    mutationFn: ({ sourceFaceId: _sourceFaceId, ...request }: FaceBatchLinkRequest & { sourceFaceId: number }) =>
      faces.batchLink(request),
    meta: { suppressGlobalError: true },
    onSuccess: async (result, { performerId }) => {
      // The server refuses to link a face the reviewer marked as someone else unless the request overrides that
      // mark, so no list, however old, can send a marked face to be linked.
      setSimilarReviewOutcome(result);
      for (const faceId of [...result.linked, ...result.rejected]) {
        void queryClient.invalidateQueries({ queryKey: ["face", faceId] });
      }
      void queryClient.invalidateQueries({ queryKey: ["faces"] });
      void queryClient.invalidateQueries({ queryKey: ["performer", performerId] });
      // Every face's similar list can show the faces this batch changed, so all are marked out of date: the one
      // on screen is fetched again now and waited for, and any other when it is next shown.
      await queryClient.invalidateQueries({
        predicate: (query) => query.queryKey[0] === "face" && query.queryKey[2] === "similar",
      });
    },
    // A failed batch may still have saved part of its work, so the lists are refreshed then too, and a later
    // "link it after all" sees the mark it would have to override.
    onError: async (_error, { performerId, faceIds, rejectFaceIds = [], overrideRejectFaceIds = [] }) => {
      for (const faceId of [...faceIds, ...rejectFaceIds, ...overrideRejectFaceIds]) {
        void queryClient.invalidateQueries({ queryKey: ["face", faceId] });
      }
      void queryClient.invalidateQueries({ queryKey: ["faces"] });
      void queryClient.invalidateQueries({ queryKey: ["performer", performerId] });
      await queryClient.invalidateQueries({
        predicate: (query) => query.queryKey[0] === "face" && query.queryKey[2] === "similar",
      });
    },
  });
  const similarReviewError = batchLinkSimilarMutation.error;

  // Correcting a cluster that swallowed someone else's appearances. Both actions re-home occurrences
  // onto other faces, so refresh every face query (this one's counts, appearances and similar list).
  const { canEditOccurrences } = useFaceCapabilities(canWriteFace);
  const canCorrectAppearances = canWriteFace && canEditOccurrences;
  const [splitAppearance, setSplitAppearance] = useState<FaceAppearanceHost | null>(null);
  const refreshAfterAppearanceEdit = (hostType: FaceAppearance["hostType"]) => {
    queryClient.invalidateQueries({ queryKey: ["face"] });
    queryClient.invalidateQueries({ queryKey: ["faces"] });
    queryClient.invalidateQueries({ queryKey: [hostType] });
  };
  const markNotPresentMutation = useMutation({
    mutationFn: (host: FaceAppearanceHost) =>
      faces.markNotPresent(id, { hostType: host.hostType, hostId: host.hostId }),
    onSuccess: (_result, host) => refreshAfterAppearanceEdit(host.hostType),
  });
  const confirmMarkNotPresent = (host: FaceAppearanceHost) => {
    const hostNoun = host.hostType === "image" ? "image" : "video";
    const hostTitle = host.title || `${hostNoun} #${host.hostId}`;
    if (
      window.confirm(
        `Mark "${face ? faceDisplayName(face) : `Face #${id}`}" as NOT present in "${hostTitle}"?\n\nIts occurrences there (and in other ${hostNoun}s that match them) will be split off into the correct face.`,
      )
    ) {
      markNotPresentMutation.mutate(host);
    }
  };

  const deleteMutation = useMutation({
    mutationFn: () => faces.delete(id),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ["faces"] });
      goToOrigin();
    },
  });

  const suggestionDecisionMutation = useMutation({
    mutationFn: (data: {
      performerId: number;
      decision: "accept" | "reject" | "merge";
      setPerformerImage?: boolean;
      secondaryPerformerIds?: number[];
      referenceEndpoint?: string;
      referenceExternalId?: string;
      referenceUpdateMetadata?: boolean;
    }) => faces.recordSuggestionDecision(id, data),
    onSuccess: () => {
      invalidateFace();
    },
  });

  const createPerformerMutation = useMutation({
    meta: { suppressGlobalError: true },
    mutationFn: () =>
      faces.createPerformer(id, { name: normalizedNewPerformerName, setPerformerImage: setNewPerformerImage }),
    onSuccess: (updated) => {
      setIsCreatePerformerModalOpen(false);
      setNewPerformerName("");
      setSetNewPerformerImage(true);
      invalidateFace(updated);
      queryClient.invalidateQueries({ queryKey: ["performers"] });
      if (updated.performerId != null) {
        queryClient.invalidateQueries({ queryKey: ["performer", updated.performerId] });
      }
    },
  });

  const normalizedLabel = label.trim() || undefined;
  const hasMetadataChanges = useMemo(() => {
    if (!face) {
      return false;
    }

    return (face.label ?? "") !== (normalizedLabel ?? "");
  }, [face, normalizedLabel]);

  const mergeCandidates = (mergeMatchesQuery.data?.items ?? []).filter((candidate) => candidate.id !== id);
  const performerMatches = performerMatchesQuery.data?.items ?? [];
  const performerSearchState = getSearchResultState(performerMatchesQuery, performerMatches.length);
  const performerInputId = useId();
  const performerOptions =
    performerSearchTerm.length >= 2 && performerSearchState === "results"
      ? performerMatches.map((performer) => ({
          key: String(performer.id),
          value: performer,
          disabled: performerMatchesQuery.isPlaceholderData,
        }))
      : [];
  const {
    activeKey: activePerformerKey,
    getOptionProps: getPerformerOptionProps,
    inputProps: performerInputProps,
    inputRef: performerInputRef,
    isOpen: performerResultsOpen,
    listboxProps: performerListboxProps,
    listboxRef: performerListboxRef,
  } = useAutocomplete({
    items: performerOptions,
    inputValue: performerSearch,
    onInputValueChange: setPerformerSearch,
    onSelect: (performer) => linkMutation.mutate(performer.id),
    disabled: linkMutation.isPending || activeTab !== "overview",
    busy: performerMatchesQuery.isPlaceholderData,
    preserveActiveKeyOnInputChange: true,
  });
  const showPerformerResults =
    performerResultsOpen && performerSearchTerm.length > 0 && performerSearchState !== "error";
  const mergeSearchState = getSearchResultState(mergeMatchesQuery, mergeCandidates.length);
  // A failed search cannot say whether the performer already exists, so creating one now could duplicate it.
  const createPerformerBlocked = performerSearchTerm.length >= 2 && performerSearchState === "error";
  const createPerformerBlockedTitle = createPerformerBlocked
    ? "The performer search failed, so it is not known whether this performer exists. Try the search again first."
    : undefined;
  // Shares its request with the Appears In tab. A cover whose detection is known replaces that detection in the
  // carousel, instead of the best one.
  const { imageSources: faceImageSources } = useFaceImageSources(id, face != null);
  // Kept here and not in the tab's list: a move can leave the list empty or replaced, and its result must stay.
  const [moveResult, setMoveResult] = useState<{ faceId: number; outcomes: FaceMoveOutcome[] } | null>(null);

  // A face extension can merge this face into its performer's other faces in the background, right after it is
  // linked; the job drawer refreshes the face when that job ends. The page then opens the face it was merged into,
  // unless the user is in the middle of something here: a dialog, ticked faces or appearances, a batch of similar
  // faces or a move of appearances, or the outcome of one.
  // Then, and for the rest of this page's life, the page offers to open that face instead of leaving on its own.
  const [appearancesBusy, setAppearancesBusy] = useState(false);
  const [similarSelectionBusy, setSimilarSelectionBusy] = useState(false);
  const [undoMergeBusy, setUndoMergeBusy] = useState(false);
  const pageBusy =
    appearancesBusy ||
    similarSelectionBusy ||
    undoMergeBusy ||
    comparingSuggestion != null ||
    isEditModalOpen ||
    isMergeModalOpen ||
    isCreatePerformerModalOpen ||
    isDeleteDialogOpen ||
    splitAppearance != null ||
    similarBatchInFlight ||
    similarReviewOutcome != null ||
    similarReviewError != null ||
    moveResult != null;
  const stayAfterMerge = useRef(false);
  const mergeTargetLoaded = mergeTarget != null;
  useEffect(() => {
    if (mergedIntoFaceId == null || !mergeTargetLoaded) return;
    if (pageBusy) stayAfterMerge.current = true;
    if (!stayAfterMerge.current) openFaceInPlaceOfMergedFace(id, mergedIntoFaceId, true);
  }, [id, mergedIntoFaceId, mergeTargetLoaded, pageBusy]);

  // On a page opened in place of a merged face, a tab badge counted before the merge is out of date, and a badge
  // whose list is on screen does not ask again. Drop such an answer rather than show it.
  useEffect(() => {
    if (!openedForMergedFace) return;
    void queryClient.resetQueries({ queryKey: ["face", id, "similar"], predicate: (query) => query.isDisabled() });
    mergedFaceNoticeRef.current?.focus({ preventScroll: true });
  }, [id, openedForMergedFace, queryClient]);
  const coverDetectionId = faceImageSources?.cover.sourceOnFace ? faceImageSources.cover.detectionId : null;
  const carouselSampleImageUrls = useMemo(
    () => buildFaceCarouselSampleImageUrls(face, faceDetections, faces.detectionCropUrl, coverDetectionId),
    [coverDetectionId, face, faceDetections],
  );
  const heroImageUrls = useMemo(
    () => buildFaceHeroImageUrls(face, carouselSampleImageUrls),
    [carouselSampleImageUrls, face],
  );
  const [heroImageIndex, setHeroImageIndex] = useState(0);
  const shownName = face ? faceShownName(face) : undefined;
  const title = shownName?.name ?? `Face #${id}`;
  // An unlinked face's title can be its top suggested performer, which must not read as a link. The name
  // truncates and the marker sits outside it, so a long name cannot clip the marker.
  const titleWithProvenance = face ? (
    <span className="inline-flex max-w-full min-w-0 items-center gap-2">
      <FieldProvenanceHover fieldProvenance={face.fieldProvenance} fieldKey={["label", "performer_id"]}>
        <span className="min-w-0 truncate">{title}</span>
      </FieldProvenanceHover>
      {shownName?.suggested ? (
        <>
          {" "}
          <span className="sr-only">(suggested)</span>
          <SuggestedNameMarker />
        </>
      ) : null}
    </span>
  ) : (
    title
  );
  const tabs = useMemo(
    () => [
      { key: "overview", label: "Overview" },
      { key: "appearances", label: "Appears In", count: face?.appearanceCount || appearancesCountPage.totalCount },
      {
        key: "similar",
        label: "Similar Faces",
        icon: <Sparkles className="h-4 w-4" />,
        // No count until there is an answer at the defaults: a list opened at other settings does not ask.
        count: hasSimilarCount ? similarCountPage.totalCount : undefined,
      },
    ],
    [face?.appearanceCount, appearancesCountPage.totalCount, hasSimilarCount, similarCountPage.totalCount],
  );

  useDocumentTitle(face ? title : null);

  const [prevHeroImageCount, setPrevHeroImageCount] = useState(heroImageUrls.length);
  if (prevHeroImageCount !== heroImageUrls.length) {
    setPrevHeroImageCount(heroImageUrls.length);
    setHeroImageIndex((current) => Math.min(current, Math.max(0, heroImageUrls.length - 1)));
  }

  if (isLoading) {
    return (
      <div className="px-1 py-2">
        <DetailSkeleton />
      </div>
    );
  }

  if (isApiNotFoundError(faceLoadError)) {
    return <div className="py-16 text-center text-secondary">Face not found</div>;
  }

  if (faceLoadError) {
    return (
      <ListLoadError
        error={faceLoadError}
        onRetry={() => {
          void retryFace();
        }}
        title="Could not load face"
        className="mx-0 mt-0"
      />
    );
  }

  if (!face) {
    return <div className="py-16 text-center text-secondary">Face not found</div>;
  }

  const deleteImpactSummary = deleteImpactLoading
    ? "Loading delete impact..."
    : deleteImpact
      ? describeFaceDeleteImpact(deleteImpact)
      : "Delete this face cluster and remove the AI artifacts it owns.";

  const overviewContent = (
    <div className="space-y-6">
      {faceDetectionsLoadError ? (
        <ListLoadError
          error={faceDetectionsLoadError}
          onRetry={() => {
            void retryFaceDetections();
          }}
        />
      ) : null}
      <section className="space-y-6">
        <section className="rounded-2xl border border-border bg-card/70 p-5">
          <div className="flex items-start justify-between gap-3">
            <div>
              <h2 className="text-sm font-semibold uppercase tracking-wide text-muted">Linked Performer</h2>
              <p className="mt-1 text-sm text-secondary">
                Keep the cluster linked to a performer and review the best candidate matches here.
              </p>
            </div>
            {face.performerId ? <StatusPill icon={<Link2 className="h-3 w-3" />} label="Linked" tone="accent" /> : null}
          </div>

          {face.performerId ? (
            <div className="mt-4 space-y-3">
              <button
                type="button"
                onClick={() => canReadPerformers && onNavigate({ page: "performer", id: face.performerId })}
                className={`text-left text-base font-medium ${canReadPerformers ? "text-accent hover:underline" : "text-foreground"}`}
              >
                <FieldProvenanceHover fieldProvenance={face.fieldProvenance} fieldKey="performer_id">
                  {face.performerName || `Performer #${face.performerId}`}
                </FieldProvenanceHover>
              </button>
              {canWriteFace ? (
                <button
                  type="button"
                  onClick={() => linkMutation.mutate(undefined)}
                  disabled={linkMutation.isPending}
                  className="rounded-lg border border-border px-3 py-2 text-sm text-foreground transition-colors hover:border-accent disabled:cursor-not-allowed disabled:opacity-50"
                >
                  {linkMutation.isPending ? "Saving..." : "Unlink performer"}
                </button>
              ) : null}
            </div>
          ) : (
            <div className="mt-4 flex flex-wrap items-center gap-3">
              <p className="text-sm text-secondary">No performer is linked to this face cluster yet.</p>
              {canWriteFace ? (
                <button
                  type="button"
                  onClick={() => setIsCreatePerformerModalOpen(true)}
                  disabled={createPerformerBlocked}
                  title={createPerformerBlockedTitle}
                  className="inline-flex items-center gap-2 rounded-lg border border-border px-3 py-2 text-sm text-foreground transition-colors hover:border-accent disabled:cursor-not-allowed disabled:opacity-50"
                >
                  <UserPlus className="h-4 w-4" />
                  Create Performer
                </button>
              ) : null}
            </div>
          )}

          {canWriteFace ? (
            <div className="mt-5 space-y-3 border-t border-border pt-4">
              <label
                htmlFor={performerInputId}
                className="block text-xs font-semibold uppercase tracking-wide text-muted"
              >
                Link to performer
              </label>
              <div className="relative">
                <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-muted" />
                <input
                  {...performerInputProps}
                  ref={performerInputRef}
                  id={performerInputId}
                  type="text"
                  value={performerSearch}
                  disabled={linkMutation.isPending}
                  aria-expanded={showPerformerResults}
                  aria-controls={showPerformerResults ? performerListboxProps.id : undefined}
                  placeholder="Search performers"
                  className="w-full rounded-lg border border-border bg-input py-2 pl-9 pr-3 text-sm text-foreground outline-none focus:border-accent"
                />
              </div>
              {createPerformerBlocked ? (
                <ListLoadError
                  error={normalizeQueryError(performerMatchesQuery.error) ?? new Error("Search failed")}
                  onRetry={() => {
                    performerInputRef.current?.focus();
                    void performerMatchesQuery.refetch();
                  }}
                  title="Could not search performers"
                  className="mt-1"
                />
              ) : null}
              {showPerformerResults ? (
                <AutocompleteDropdown
                  anchorRef={performerInputRef}
                  containerRef={performerListboxRef}
                  className="rounded border border-border bg-surface"
                  {...performerListboxProps}
                >
                  {performerSearchTerm.length < 2 ? (
                    <div className="px-3 py-2 text-sm text-muted">
                      Type at least two characters to search performers.
                    </div>
                  ) : performerSearchState === "searching" ? (
                    <div className="px-3 py-2 text-sm text-muted">Searching performers...</div>
                  ) : performerSearchState === "empty" ? (
                    <div className="px-3 py-2 text-sm text-muted">No performers matched that search.</div>
                  ) : null}
                  {performerOptions.map((option) => (
                    <button
                      key={option.key}
                      {...getPerformerOptionProps<HTMLButtonElement>(option)}
                      type="button"
                      disabled={option.disabled}
                      className={`flex w-full min-w-0 items-center justify-between gap-2 px-3 py-2 text-left text-sm ${activePerformerKey === option.key ? "bg-accent text-white" : "text-foreground enabled:hover:bg-card"} disabled:cursor-wait!`}
                    >
                      <span className="truncate">{option.value.name}</span>
                      <span className="shrink-0 text-xs">{option.value.videoCount ?? 0} videos</span>
                    </button>
                  ))}
                </AutocompleteDropdown>
              ) : null}
            </div>
          ) : null}
        </section>

        <FaceMergedFaces faceId={id} canWrite={canWriteFace} onNavigate={onNavigate} onBusyChange={setUndoMergeBusy} />

        {!face.performerId && canWriteFace ? (
          <section className="space-y-4">
            <div className="flex items-start justify-between gap-3">
              <div>
                <h2 className="text-sm font-semibold uppercase tracking-wide text-muted">Suggested Matches</h2>
                <p className="mt-1 text-sm text-secondary">
                  Review suggested performer links before accepting or rejecting them.
                </p>
              </div>
              <StatusPill
                icon={<Link2 className="h-3 w-3" />}
                label={suggestionsLoadError ? "Unavailable" : `${faceSuggestions.length} candidates`}
                tone="muted"
              />
            </div>
            <div>
              {suggestionsLoadError ? (
                <ListLoadError
                  error={suggestionsLoadError}
                  onRetry={() => {
                    void retrySuggestions();
                  }}
                  className="mb-4"
                />
              ) : (
                <FaceSuggestionsPanel
                  face={face}
                  suggestions={faceSuggestions}
                  isLoading={suggestionsLoading}
                  disabled={suggestionDecisionMutation.isPending}
                  canReadPerformers={canReadPerformers}
                  onAccept={(value) => {
                    // Only divert to the compare dialog for a genuine cross-pack conflict; otherwise
                    // accept directly.
                    if (hasConflictingMatch(value, faceSuggestions)) {
                      setComparingSuggestion(value);
                      return;
                    }

                    suggestionDecisionMutation.mutate({
                      performerId: readSuggestionPerformerId(value),
                      decision: "accept",
                    });
                  }}
                  onReject={(value) =>
                    suggestionDecisionMutation.mutate({
                      performerId: readSuggestionPerformerId(value),
                      decision: "reject",
                    })
                  }
                  onCompare={(value) => setComparingSuggestion(value)}
                  onNavigate={onNavigate}
                />
              )}
            </div>
          </section>
        ) : null}
      </section>
    </div>
  );

  const appearancesContent = (
    <FaceAppearancesListScope faceId={id}>
      {({
        filter: appearanceFilter,
        setFilter: setAppearanceFilter,
        displayMode: appearanceDisplayMode,
        setDisplayMode: setAppearanceDisplayMode,
        zoomLevel: appearanceZoomLevel,
        setZoomLevel: setAppearanceZoomLevel,
        query: {
          data: faceAppearancesPage,
          isLoading: appearancesLoading,
          loadError: appearancesLoadError,
          retry: retryAppearances,
          infinitePageSize: appearancesInfinitePageSize,
          infiniteQuery: appearancesInfiniteQuery,
          loadMore: loadMoreAppearances,
        },
      }) => (
        <section className="space-y-4">
          <div className="flex items-center justify-between gap-3">
            <div>
              <h2 className="text-sm font-semibold uppercase tracking-wide text-muted">Appears In</h2>
              <p className="mt-1 text-sm text-secondary">
                Every video and image this face appears in, with the face as it looks in each appearance there.
              </p>
            </div>
            <div className="text-xs text-muted">
              {appearancesLoadError
                ? "Unavailable"
                : `${faceAppearancesPage.totalCount} appearance${faceAppearancesPage.totalCount === 1 ? "" : "s"}`}
            </div>
          </div>

          {moveResult?.faceId === id ? (
            <MoveOutcomeList
              outcomes={moveResult.outcomes}
              onNavigate={onNavigate}
              onDismiss={() => setMoveResult(null)}
            />
          ) : null}

          <ListQueryState
            header={
              <DetailListToolbar
                filter={appearanceFilter}
                onFilterChange={setAppearanceFilter}
                totalCount={faceAppearancesPage.totalCount}
                sortOptions={APPEARANCE_SORT_OPTIONS}
                zoomLevel={appearanceZoomLevel}
                onZoomChange={setAppearanceZoomLevel}
                cardSizeEntityType="faces"
                showSearch
                allowInfinitePageSize={appearanceDisplayMode === "grid"}
                displayMode={appearanceDisplayMode}
                onDisplayModeChange={(mode: DetailListDisplayMode) => {
                  if (mode === "grid" || mode === "list") setAppearanceDisplayMode(mode);
                }}
                availableDisplayModes={["grid", "list"]}
              />
            }
            isLoading={appearancesLoading}
            loadError={appearancesLoadError}
            isEmpty={faceAppearancesPage.totalCount === 0}
            onRetry={() => {
              void retryAppearances();
            }}
            loading={<div className="text-sm text-secondary">Loading appearances...</div>}
            empty={
              <div className="rounded-xl border border-dashed border-border px-4 py-8 text-center text-sm text-secondary">
                No appearances currently point to this face cluster.
              </div>
            }
          >
            <>
              {appearanceDisplayMode === "list" ? (
                <FaceAppearanceBreakdown
                  // A selection belongs to one face; another face must never inherit it.
                  key={face.id}
                  face={face}
                  faceTitle={title}
                  appearances={faceAppearancesPage.items}
                  detections={faceDetections}
                  canWrite={canWriteFace}
                  canEditOccurrences={canEditOccurrences}
                  onNavigate={onNavigate}
                  onMoved={(outcomes) => setMoveResult({ faceId: id, outcomes })}
                  onBusyChange={setAppearancesBusy}
                  onChanged={(hostTypes) => {
                    invalidateFace();
                    hostTypes.forEach(refreshAfterAppearanceEdit);
                  }}
                />
              ) : (
                <FaceAppearancesGrid
                  appearances={faceAppearancesPage.items}
                  onNavigate={onNavigate}
                  onSplit={canCorrectAppearances ? setSplitAppearance : undefined}
                  onMarkNotPresent={canCorrectAppearances ? confirmMarkNotPresent : undefined}
                  markingNotPresent={markNotPresentMutation.isPending ? markNotPresentMutation.variables : undefined}
                  zoomLevel={appearanceZoomLevel}
                  infinitePageSize={appearancesInfinitePageSize}
                  hasNextPage={appearancesInfiniteQuery.hasNextPage}
                  isFetchingNextPage={appearancesInfiniteQuery.isFetchingNextPage}
                  loadMore={loadMoreAppearances}
                />
              )}
              <DetailListPagination
                filter={appearanceFilter}
                onFilterChange={setAppearanceFilter}
                totalCount={faceAppearancesPage.totalCount}
                allowInfinitePageSize={appearanceDisplayMode === "grid"}
              />
            </>
          </ListQueryState>
        </section>
      )}
    </FaceAppearancesListScope>
  );

  const similarFacesContent = (
    <FaceSimilarListScope faceId={id} onBusyChange={setSimilarSelectionBusy}>
      {({
        filter: similarFilter,
        setFilter: setSimilarFilter,
        objectFilter: similarObjectFilter,
        setObjectFilter: setSimilarObjectFilter,
        displayMode: similarDisplayMode,
        setDisplayMode: setSimilarDisplayMode,
        similarFaceFilters,
        zoomLevel: similarZoomLevel,
        setZoomLevel: setSimilarZoomLevel,
        query: {
          data: similarFacesPage,
          isLoading: similarLoading,
          showsPreviousResults: similarShowsPreviousResults,
          isRefetchError: similarIsRefetchError,
          loadError: similarLoadError,
          retry: retrySimilar,
          infinitePageSize: similarInfinitePageSize,
          infiniteQuery: similarInfiniteQuery,
          loadMore: loadMoreSimilar,
        },
        selection: {
          selectedIds: selectedSimilarIds,
          toggle: toggleSimilar,
          selectAll: selectAllSimilar,
          selectNone: selectNoSimilar,
          invertSelection: invertSimilarSelection,
          keepForRetry: keepSimilarForRetry,
        },
      }) => {
        const similarReviewTarget: SimilarFaceLinkTarget | undefined =
          canWriteFace && face.performerId
            ? { performerId: face.performerId, performerName: face.performerName || `Performer #${face.performerId}` }
            : undefined;
        const similarReviewCandidates = similarFacesPage.items.filter(isSimilarReviewCandidate);
        // Only loaded faces that are still unlinked are sent, so a face linked elsewhere since it was selected, or
        // one no longer loaded, is left out.
        const selectedCandidates = similarReviewCandidates.filter((candidate) => selectedSimilarIds.has(candidate.id));
        const selectedUnmarkedIds = selectedCandidates
          .filter((candidate) => !candidate.rejectedForSourcePerformer)
          .map((candidate) => candidate.id);
        // A selected face marked "not this performer" was picked on its own as an override of that mark (see
        // useSimilarFaceSelection); the server links no marked face without one.
        const selectedOverrideIds = selectedCandidates
          .filter((candidate) => candidate.rejectedForSourcePerformer)
          .map((candidate) => candidate.id);
        // While a batch is out, or while the list still shows an earlier query (another filter or page), the faces
        // on screen are not the ones being reviewed, so nothing can be selected or sent.
        const similarReviewLocked = similarBatchInFlight || otherFaceBatchInFlight || similarShowsPreviousResults;
        const changeSelection = (change: () => void) => {
          if (similarReviewLocked) return;
          setSimilarReviewOutcome(null);
          change();
        };
        const sendSimilarBatch = (request: Omit<FaceBatchLinkRequest, "performerId">) => {
          if (!similarReviewTarget) return;
          batchLinkSimilarMutation.mutate(
            { sourceFaceId: id, performerId: similarReviewTarget.performerId, ...request },
            {
              // Faces that failed stay selected, so the next batch can try them again.
              onSuccess: (result) =>
                result.failed.length > 0
                  ? keepSimilarForRetry(
                      result.failed.map((item) => item.faceId),
                      request.overrideRejectFaceIds ?? [],
                    )
                  : selectNoSimilar(),
            },
          );
        };
        const showsFacesLeftToReview =
          similarFaceFilters.linked === false && similarFaceFilters.markedNotPerformer === false;
        const similarReviewBar = similarReviewTarget ? (
          <SimilarReviewBar
            target={similarReviewTarget}
            candidateCount={similarReviewCandidates.filter((candidate) => !candidate.rejectedForSourcePerformer).length}
            endless={similarInfinitePageSize}
            markedCount={similarReviewCandidates.filter((candidate) => candidate.rejectedForSourcePerformer).length}
            selectedCount={selectedCandidates.length}
            selectedMarkedCount={selectedOverrideIds.length}
            pending={similarBatchInFlight}
            waitingForOtherBatch={otherFaceBatchInFlight}
            locked={similarReviewLocked}
            error={similarReviewError}
            refreshFailed={similarIsRefetchError}
            onRetryRefresh={() => {
              void retrySimilar();
            }}
            result={similarReviewOutcome}
            onSelectAll={() => changeSelection(selectAllSimilar)}
            onInvertSelection={() => changeSelection(invertSimilarSelection)}
            onSelectNone={() => changeSelection(selectNoSimilar)}
            onLink={() =>
              sendSimilarBatch({ faceIds: selectedUnmarkedIds, overrideRejectFaceIds: selectedOverrideIds })
            }
            // A face already marked needs no new mark, so only the others are sent.
            onMarkNotPerformer={() => sendSimilarBatch({ faceIds: [], rejectFaceIds: selectedUnmarkedIds })}
            listEmpty={similarFacesPage.totalCount === 0}
            onShowUnlinkedOnly={
              showsFacesLeftToReview
                ? undefined
                : () => {
                    setSimilarObjectFilter({
                      ...similarObjectFilter,
                      linkedCriterion: { value: false },
                      markedNotPerformerCriterion: { value: false },
                    });
                    setSimilarFilter({ ...similarFilter, page: 1 });
                  }
            }
          />
        ) : null;

        return (
          <section className="space-y-4">
            <div className="flex items-center justify-between gap-3">
              <div>
                <h2 className="text-sm font-semibold uppercase tracking-wide text-muted">Similar Faces</h2>
                <p className="mt-1 text-sm text-secondary">Nearest neighbors from the face embedding index.</p>
              </div>
              <div className="text-xs text-muted">
                {similarLoadError
                  ? "Unavailable"
                  : `${similarFacesPage.totalCount} match${similarFacesPage.totalCount === 1 ? "" : "es"}`}
              </div>
            </div>

            <ListQueryState
              header={
                <DetailListToolbar
                  filter={similarFilter}
                  onFilterChange={setSimilarFilter}
                  totalCount={similarFacesPage.totalCount}
                  sortOptions={SIMILAR_SORT_OPTIONS}
                  criteriaDefinitions={SIMILAR_FACE_CRITERIA}
                  objectFilter={similarObjectFilter}
                  onObjectFilterChange={setSimilarObjectFilter}
                  zoomLevel={similarZoomLevel}
                  onZoomChange={setSimilarZoomLevel}
                  cardSizeEntityType="faces"
                  showSearch
                  allowInfinitePageSize
                  displayMode={similarDisplayMode}
                  onDisplayModeChange={(mode: DetailListDisplayMode) => {
                    if (mode === "grid" || mode === "list") setSimilarDisplayMode(mode);
                  }}
                  availableDisplayModes={["grid", "list"]}
                />
              }
              isLoading={similarLoading}
              loadError={similarLoadError}
              isEmpty={similarFacesPage.totalCount === 0}
              onRetry={() => {
                void retrySimilar();
              }}
              loading={<div className="text-sm text-secondary">Loading similar faces...</div>}
              empty={
                <div className="space-y-4">
                  {/* The last batch often empties the list, and its outcome must still be seen. */}
                  {similarReviewOutcome || similarReviewError || similarIsRefetchError ? similarReviewBar : null}
                  <div className="rounded-xl border border-dashed border-border px-4 py-8 text-center text-sm text-secondary">
                    {similarReviewTarget &&
                    showsFacesLeftToReview &&
                    !similarFaceFilters.path &&
                    !similarFilter.q?.trim()
                      ? `No faces are left to review for ${similarReviewTarget.performerName}.`
                      : similarFaceFilters.linked !== undefined ||
                          similarFaceFilters.markedNotPerformer !== undefined ||
                          similarFaceFilters.path
                        ? "No similar faces match the current filters."
                        : "No similar faces are available for this cluster yet."}
                  </div>
                </div>
              }
            >
              <>
                {similarReviewBar}
                <SimilarFacesView
                  faces={similarFacesPage.items}
                  displayMode={similarDisplayMode}
                  onNavigate={onNavigate}
                  canReadPerformers={canReadPerformers}
                  reviewTarget={similarReviewTarget}
                  selectedIds={selectedSimilarIds}
                  onToggle={(faceId, options) => changeSelection(() => toggleSimilar(faceId, options))}
                  reviewDisabled={similarReviewLocked}
                  zoomLevel={similarZoomLevel}
                  infinitePageSize={similarInfinitePageSize}
                  hasNextPage={similarInfiniteQuery.hasNextPage}
                  isFetchingNextPage={similarInfiniteQuery.isFetchingNextPage}
                  loadMore={loadMoreSimilar}
                />
                <DetailListPagination
                  filter={similarFilter}
                  onFilterChange={setSimilarFilter}
                  totalCount={similarFacesPage.totalCount}
                  allowInfinitePageSize
                />
              </>
            </ListQueryState>
          </section>
        );
      }}
    </FaceSimilarListScope>
  );

  const activeTabContent =
    activeTab === "overview" ? overviewContent : activeTab === "appearances" ? appearancesContent : similarFacesContent;

  const faceActions = (
    <>
      {canWriteFace ? (
        <button
          type="button"
          onClick={() => setIsEditModalOpen(true)}
          className={HERO_PRIMARY_ACTION_BUTTON_CLASS}
          title="Edit face"
        >
          <Pencil className="h-3.5 w-3.5" /> Edit
        </button>
      ) : null}
      {canWriteFace || canDeleteFace ? (
        <div className="relative" ref={actionsMenuRef}>
          <button
            type="button"
            onClick={() => setShowActionsMenu((current) => !current)}
            className="inline-flex h-10 w-10 items-center justify-center rounded-lg border border-border bg-card text-secondary transition hover:border-accent hover:text-foreground"
            title="More actions"
          >
            <MoreVertical className="h-4 w-4" />
          </button>
          <FloatingActionMenu
            open={showActionsMenu}
            anchorRef={actionsMenuRef}
            onClose={() => setShowActionsMenu(false)}
            className="min-w-[180px] py-1"
          >
            {canWriteFace ? (
              <button
                type="button"
                onClick={() => {
                  setIsMergeModalOpen(true);
                  setShowActionsMenu(false);
                }}
                className="flex w-full items-center gap-2 px-3 py-1.5 text-left text-sm text-foreground transition-colors hover:bg-surface"
              >
                <Merge className="h-3.5 w-3.5" />
                Merge
              </button>
            ) : null}
            {canWriteFace && !face.performerId ? (
              <button
                type="button"
                onClick={() => {
                  setIsCreatePerformerModalOpen(true);
                  setShowActionsMenu(false);
                }}
                disabled={createPerformerBlocked}
                title={createPerformerBlockedTitle}
                className="flex w-full items-center gap-2 px-3 py-1.5 text-left text-sm text-foreground transition-colors hover:bg-surface disabled:cursor-not-allowed disabled:opacity-50"
              >
                <UserPlus className="h-3.5 w-3.5" />
                Create performer
              </button>
            ) : null}
            {canDeleteFace ? (
              <button
                type="button"
                onClick={() => {
                  setIsDeleteDialogOpen(true);
                  setShowActionsMenu(false);
                }}
                disabled={deleteMutation.isPending}
                className="flex w-full items-center gap-2 px-3 py-1.5 text-left text-sm text-red-200 transition-colors hover:bg-red-500/10 disabled:cursor-not-allowed disabled:opacity-50"
              >
                <Trash2 className="h-3.5 w-3.5" />
                {deleteMutation.isPending ? "Deleting..." : "Delete face"}
              </button>
            ) : null}
          </FloatingActionMenu>
        </div>
      ) : null}
    </>
  );

  return (
    <>
      <EntityHeroLayout
        entityType="face"
        entityId={face.id}
        backLabel={backLabel}
        onGoBack={goBack}
        backAlternative={backAlternative}
        imageUrl={face.coverImageUrl}
        imageCarouselUrls={heroImageUrls}
        imageCarouselIndex={heroImageIndex}
        onImageCarouselIndexChange={setHeroImageIndex}
        imageAlt={title}
        imageFallback={<Fingerprint className="h-14 w-14" />}
        title={titleWithProvenance}
        counts={[
          {
            key: "appearances",
            label: "Appearances",
            value: face.appearanceCount || appearancesCountPage.totalCount,
            icon: <Eye className="h-4 w-4" />,
          },
          { key: "videos", label: "Videos", value: face.videoCount, icon: <Film className="h-4 w-4" /> },
          { key: "images", label: "Images", value: face.imageCount, icon: <Images className="h-4 w-4" /> },
        ]}
        metaRow={
          <>
            {/* Whether the face is linked comes first, on its own row, above the dates. */}
            <div className="min-w-0 basis-full">
              <FacePerformerChip face={face} canReadPerformers={canReadPerformers} onNavigate={onNavigate} />
            </div>
            <span>Created {formatDate(face.createdAt)}</span>
            <span>Updated {formatDate(face.updatedAt)}</span>
          </>
        }
        favorite={canEngageFace ? faceFavorite : undefined}
        favoritePending={faceFavoritePending}
        onFavoriteToggle={canEngageFace ? () => setFaceFavorite(!faceFavorite) : undefined}
        actions={faceActions}
      >
        {face.mergedIntoFaceId != null ? (
          <div role="status" className="mb-4 rounded-lg border border-border bg-card px-4 py-3 text-sm text-secondary">
            This face was merged into another face, which now holds its appearances.{" "}
            {mergeTarget ? (
              <button
                type="button"
                className="font-medium text-accent hover:underline"
                onClick={() => openFaceInPlaceOfMergedFace(id, face.mergedIntoFaceId!, false)}
              >
                Open that face
              </button>
            ) : isApiForbiddenError(mergeTargetError) || isApiNotFoundError(mergeTargetError) ? (
              "You cannot open that face."
            ) : mergeTargetError ? (
              <>
                That face could not be loaded.{" "}
                <button
                  type="button"
                  className="font-medium text-accent hover:underline"
                  onClick={() => void retryMergeTarget()}
                >
                  Try again
                </button>
              </>
            ) : null}
          </div>
        ) : openedForMergedFace ? (
          <div
            ref={mergedFaceNoticeRef}
            tabIndex={-1}
            role="status"
            aria-labelledby="merged-face-notice"
            className="mb-4 flex items-center justify-between gap-3 rounded-lg border border-border bg-card px-4 py-3 text-sm text-secondary"
          >
            <span id="merged-face-notice">
              The face you opened was merged into this face, so this face opened instead.
            </span>
            <button
              type="button"
              aria-label="Dismiss merge notice"
              className="shrink-0 rounded-md px-2 py-1 text-xs text-muted hover:bg-surface hover:text-foreground"
              onClick={() => {
                setOpenedForMergedFace(false);
                tabsRef.current?.querySelector<HTMLElement>('[role="tab"][aria-selected="true"]')?.focus();
              }}
            >
              Dismiss
            </button>
          </div>
        ) : null}
        <div ref={tabsRef}>
          <EntityDetailTabs tabs={tabs} activeTab={activeTab} onTabChange={setActiveTab} className="mb-4" />
        </div>
        {activeTabContent}
      </EntityHeroLayout>

      <EditModal open={isEditModalOpen} onClose={() => setIsEditModalOpen(false)} title={`Edit ${title}`}>
        <div className="space-y-4 py-5">
          <label className="block text-xs font-semibold uppercase tracking-wide text-muted">
            Title
            <input
              ref={labelInputRef}
              type="text"
              value={label}
              onChange={(event) => setLabel(event.target.value)}
              placeholder="Optional face title"
              className="mt-2 w-full rounded-lg border border-border bg-input px-3 py-2 text-sm font-normal text-foreground outline-none focus:border-accent"
            />
          </label>
          {face.performerId ? (
            <p className="text-xs text-secondary">
              While linked, this face is shown as {face.performerName || `Performer #${face.performerId}`}. The title is
              only displayed for unlinked faces, so it may still hold an earlier automatic match.
            </p>
          ) : null}
          <div className="flex justify-end">
            <button
              type="button"
              onClick={() => updateMutation.mutate({ label: normalizedLabel })}
              disabled={!hasMetadataChanges || updateMutation.isPending}
              className="inline-flex items-center gap-2 rounded-lg bg-accent px-3 py-2 text-sm font-medium text-white transition-colors hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-50"
            >
              <Save className="h-4 w-4" />
              {updateMutation.isPending ? "Saving..." : "Save title"}
            </button>
          </div>
        </div>
      </EditModal>

      <EditModal open={isMergeModalOpen} onClose={() => setIsMergeModalOpen(false)} title={`Merge ${title}`}>
        <div className="space-y-4 py-5">
          <label className="block text-xs font-semibold uppercase tracking-wide text-muted">
            Merge into another face
          </label>
          <div className="relative">
            <Search className="pointer-events-none absolute left-3 top-1/2 h-4 w-4 -translate-y-1/2 text-muted" />
            <input
              ref={mergeInputRef}
              type="text"
              value={mergeSearch}
              onChange={(event) => setMergeSearch(event.target.value)}
              placeholder="Search by face label or linked performer"
              className="w-full rounded-lg border border-border bg-input py-2 pl-9 pr-3 text-sm text-foreground outline-none focus:border-accent"
            />
          </div>
          {mergeSearchTerm.length < 2 ? (
            <p className="text-sm text-secondary">
              Type at least two characters to search merge targets by face label or linked performer name.
            </p>
          ) : mergeSearchState === "error" ? (
            <ListLoadError
              error={normalizeQueryError(mergeMatchesQuery.error) ?? new Error("Search failed")}
              onRetry={() => void mergeMatchesQuery.refetch()}
              title="Could not search faces"
              className="mt-1"
            />
          ) : mergeSearchState === "searching" ? (
            <p className="text-sm text-secondary">Searching faces...</p>
          ) : mergeSearchState === "empty" ? (
            <p className="text-sm text-secondary">No merge targets matched that search.</p>
          ) : (
            <div className="space-y-2" aria-busy={mergeMatchesQuery.isPlaceholderData || undefined}>
              {mergeCandidates.map((candidate) => (
                <FaceCandidateRow
                  key={candidate.id}
                  face={candidate}
                  onSelect={() => mergeMutation.mutate(candidate.id)}
                  disabled={mergeMutation.isPending}
                  stale={mergeMatchesQuery.isPlaceholderData}
                />
              ))}
            </div>
          )}
        </div>
      </EditModal>

      <EditModal
        open={isCreatePerformerModalOpen}
        onClose={() => setIsCreatePerformerModalOpen(false)}
        title={`Create performer from ${title}`}
      >
        <div className="space-y-4 py-5">
          <label className="block text-xs font-semibold uppercase tracking-wide text-muted">
            Performer name
            <input
              type="text"
              value={newPerformerName}
              onChange={(event) => setNewPerformerName(event.target.value)}
              placeholder="Name"
              className="mt-2 w-full rounded-lg border border-border bg-input px-3 py-2 text-sm font-normal text-foreground outline-none focus:border-accent"
              autoFocus
            />
          </label>
          <label className="flex items-center gap-2 text-sm text-secondary">
            <input
              type="checkbox"
              checked={setNewPerformerImage}
              onChange={(event) => setSetNewPerformerImage(event.target.checked)}
              className="rounded border-border bg-surface accent-accent"
            />
            Use this face as the performer image
          </label>
          {createPerformerMutation.error ? (
            <p className="rounded-lg border border-red-500/40 bg-red-500/10 px-3 py-2 text-sm text-red-200">
              {String(createPerformerMutation.error.message ?? createPerformerMutation.error)}
            </p>
          ) : null}
          <div className="flex justify-end">
            <button
              type="button"
              onClick={() => createPerformerMutation.mutate()}
              disabled={!normalizedNewPerformerName || createPerformerMutation.isPending}
              className="inline-flex items-center gap-2 rounded-lg bg-accent px-3 py-2 text-sm font-medium text-white transition-colors hover:bg-accent-hover disabled:cursor-not-allowed disabled:opacity-50"
            >
              <UserPlus className="h-4 w-4" />
              {createPerformerMutation.isPending ? "Creating..." : "Create performer"}
            </button>
          </div>
        </div>
      </EditModal>

      <ConfirmDialog
        open={isDeleteDialogOpen}
        title={`Delete ${title}?`}
        message={`${deleteImpactSummary} This cannot be undone.`}
        confirmLabel="Delete face"
        onCancel={() => setIsDeleteDialogOpen(false)}
        onConfirm={() => {
          setIsDeleteDialogOpen(false);
          deleteMutation.mutate();
        }}
      />

      <FaceSplitDialog
        open={splitAppearance != null}
        faceId={splitAppearance ? id : null}
        faceTitle={title}
        hostType={splitAppearance?.hostType ?? "video"}
        hostId={splitAppearance?.hostId ?? 0}
        onClose={() => setSplitAppearance(null)}
        onSplit={() => refreshAfterAppearanceEdit(splitAppearance?.hostType ?? "video")}
        onMarkNotPresent={splitAppearance ? () => confirmMarkNotPresent(splitAppearance) : undefined}
      />

      <FaceCompareDialog
        open={comparingSuggestion != null}
        face={face ?? null}
        suggestion={comparingSuggestion}
        faceImageUrls={carouselSampleImageUrls}
        disabled={suggestionDecisionMutation.isPending}
        canReadPerformers={canReadPerformers}
        siblingSuggestions={faceSuggestions}
        onClose={() => setComparingSuggestion(null)}
        onConfirm={(value, options) => {
          if ("performerId" in value) {
            suggestionDecisionMutation.mutate({
              performerId: value.performerId,
              decision: "accept",
              setPerformerImage: options?.setPerformerImage,
              ...readReferenceLinkInfo(value),
            });
          }
          setComparingSuggestion(null);
        }}
        onReject={(value) => {
          if ("performerId" in value) {
            suggestionDecisionMutation.mutate({ performerId: value.performerId, decision: "reject" });
          }
          setComparingSuggestion(null);
        }}
        onMerge={(primaryPerformerId, secondaryPerformerIds) => {
          suggestionDecisionMutation.mutate({
            performerId: primaryPerformerId,
            decision: "merge",
            secondaryPerformerIds,
          });
          setComparingSuggestion(null);
        }}
        onNavigate={onNavigate}
      />
    </>
  );
}

function StatusPill({ icon, label, tone }: { icon: React.ReactNode; label: string; tone: "muted" | "accent" }) {
  const toneClassName =
    tone === "accent" ? "border-accent/30 bg-accent/10 text-accent" : "border-border bg-surface/70 text-secondary";

  return (
    <span className={`inline-flex items-center gap-1 rounded-full border px-2.5 py-1 ${toneClassName}`}>
      {icon}
      {label}
    </span>
  );
}

const CANDIDATE_ROW_CLASS =
  "rounded-xl border border-border bg-surface/60 px-3 py-3 text-left transition-colors hover:border-accent";

/**
 * A search result row dims only while a merge is saving. Results kept on screen while the next keystroke's
 * search loads (`stale`) cannot be picked either, but stay at full strength: dimming them would make the list blink
 * on every key.
 */
function candidateRowState(disabled: boolean, stale: boolean) {
  if (disabled) return "cursor-not-allowed opacity-50";
  return stale ? "cursor-wait" : "";
}

function FaceCandidateRow({
  face,
  onSelect,
  disabled,
  stale,
}: {
  face: Face;
  onSelect: () => void;
  disabled: boolean;
  stale: boolean;
}) {
  const title = faceDisplayName(face);

  return (
    <button
      type="button"
      onClick={onSelect}
      disabled={disabled || stale}
      className={`flex w-full items-center gap-3 ${CANDIDATE_ROW_CLASS} ${candidateRowState(disabled, stale)}`}
    >
      <div className="h-14 w-14 overflow-hidden rounded-xl bg-surface/90">
        {face.coverImageUrl ? (
          <LoadedImage src={face.coverImageUrl} alt={title} className="h-full w-full object-cover" loading="lazy" />
        ) : (
          <div className="flex h-full w-full items-center justify-center text-muted">
            <Fingerprint className="h-5 w-5" />
          </div>
        )}
      </div>
      <div className="min-w-0 flex-1">
        <div className="truncate text-sm font-medium text-foreground">{title}</div>
        <div className="mt-1 flex flex-wrap items-center gap-x-1.5 gap-y-0.5 text-xs text-secondary">
          {face.performerId && face.performerName ? (
            <span className="inline-flex items-center gap-1 text-accent">
              <Link2 className="h-3 w-3" />
              {face.performerName}
            </span>
          ) : (
            <span className="inline-flex items-center gap-1 text-muted">
              <Link2Off className="h-3 w-3" />
              Unlinked
            </span>
          )}
          <span aria-hidden>·</span>
          <span>
            {face.appearanceCount} appearance{face.appearanceCount === 1 ? "" : "s"}
          </span>
          <span aria-hidden>·</span>
          <span>
            {face.detectionCount} detection{face.detectionCount === 1 ? "" : "s"}
          </span>
        </div>
      </div>
      <span className="shrink-0 text-xs text-accent">Merge</span>
    </button>
  );
}

function FaceAppearancesGrid({
  appearances,
  onNavigate,
  onSplit,
  onMarkNotPresent,
  markingNotPresent,
  zoomLevel,
  infinitePageSize,
  hasNextPage,
  isFetchingNextPage,
  loadMore,
}: {
  appearances: FaceAppearanceListItem[];
  onNavigate: (r: any) => void;
  onSplit?: (host: FaceAppearanceHost) => void;
  onMarkNotPresent?: (host: FaceAppearanceHost) => void;
  markingNotPresent?: FaceAppearanceHost;
  zoomLevel: number;
  infinitePageSize: boolean;
  hasNextPage?: boolean;
  isFetchingNextPage?: boolean;
  loadMore: () => void;
}) {
  return (
    <VirtualizedEntityGrid
      items={appearances}
      getItemKey={(appearance) => appearance.appearanceId}
      minCardWidth={`${getEntityCardMinWidthPx("faces", zoomLevel)}px`}
      virtualMinColumnWidth={getEntityCardMinWidthPx("faces", zoomLevel)}
      estimateRowHeight={280}
      gap={16}
      gapClassName="gap-4"
      infinitePageSize={infinitePageSize}
      hasNextPage={hasNextPage}
      isFetchingNextPage={isFetchingNextPage}
      loadMore={loadMore}
      renderItem={(appearance) => (
        <FaceAppearanceTile
          appearance={appearance}
          onClick={() => onNavigate({ page: appearance.hostType, id: appearance.hostId })}
        >
          {onSplit || onMarkNotPresent ? (
            <AppearanceCorrectionActions
              appearance={appearance}
              onSplit={onSplit}
              onMarkNotPresent={onMarkNotPresent}
              markingNotPresent={markingNotPresent}
              className="justify-center"
            />
          ) : null}
        </FaceAppearanceTile>
      )}
    />
  );
}

/**
 * Fixes for a cluster that picked up someone else in one video or image, offered where the wrong
 * appearance is noticed rather than only from that host's own page.
 */
function AppearanceCorrectionActions({
  appearance,
  onSplit,
  onMarkNotPresent,
  markingNotPresent,
  className = "",
}: {
  appearance: FaceAppearance;
  onSplit?: (host: FaceAppearanceHost) => void;
  onMarkNotPresent?: (host: FaceAppearanceHost) => void;
  markingNotPresent?: FaceAppearanceHost;
  className?: string;
}) {
  if (!onSplit && !onMarkNotPresent) return null;

  const hostNoun = appearance.hostType === "image" ? "image" : "video";
  const isMarking =
    markingNotPresent?.hostType === appearance.hostType && markingNotPresent.hostId === appearance.hostId;
  const buttonClassName =
    "inline-flex items-center gap-1 rounded-md border border-border px-2 py-1 text-xs text-secondary transition-colors disabled:cursor-not-allowed disabled:opacity-50";

  return (
    <div className={`flex shrink-0 flex-wrap items-center gap-1.5 ${className}`}>
      {onSplit ? (
        <button
          type="button"
          onClick={(event) => {
            event.preventDefault();
            event.stopPropagation();
            onSplit(appearance);
          }}
          title={`Separate a different person out of this face in this ${hostNoun}`}
          className={`${buttonClassName} hover:border-accent hover:text-accent`}
        >
          <Scissors className="h-3.5 w-3.5" />
          Separate
        </button>
      ) : null}
      {onMarkNotPresent ? (
        <button
          type="button"
          onClick={(event) => {
            event.preventDefault();
            event.stopPropagation();
            onMarkNotPresent(appearance);
          }}
          disabled={markingNotPresent != null}
          title={`This face is not actually in this ${hostNoun}`}
          className={`${buttonClassName} hover:border-red-400/60 hover:text-red-300`}
        >
          <UserX className="h-3.5 w-3.5" />
          {isMarking ? "Removing..." : "Not present"}
        </button>
      ) : null}
    </div>
  );
}

interface SimilarFaceLinkTarget {
  performerId: number;
  performerName: string;
}

function SimilarFacesView({
  faces: faceItems,
  displayMode,
  onNavigate,
  canReadPerformers,
  reviewTarget,
  selectedIds,
  onToggle,
  reviewDisabled,
  zoomLevel,
  infinitePageSize,
  hasNextPage,
  isFetchingNextPage,
  loadMore,
}: {
  faces: FaceSimilar[];
  displayMode: "grid" | "list";
  onNavigate: (r: any) => void;
  canReadPerformers: boolean;
  /** The performer linked to the face being viewed; its unlinked similar faces can be selected and linked to it. */
  reviewTarget?: SimilarFaceLinkTarget;
  selectedIds: ReadonlySet<number>;
  onToggle: (faceId: number, options?: MultiSelectToggleOptions) => void;
  reviewDisabled: boolean;
  zoomLevel: number;
  infinitePageSize: boolean;
  hasNextPage?: boolean;
  isFetchingNextPage?: boolean;
  loadMore: () => void;
}) {
  const isSelectable = (face: FaceSimilar) => reviewTarget != null && isSimilarReviewCandidate(face);
  // As in the other grids, once anything is selected a click on a face selects it instead of opening it.
  const selecting = reviewTarget != null && faceItems.some((face) => isSelectable(face) && selectedIds.has(face.id));
  const markedBadge = (face: FaceSimilar, className: string) =>
    reviewTarget && isSimilarReviewCandidate(face) && face.rejectedForSourcePerformer ? (
      <span
        title={`You marked this face as not ${reviewTarget.performerName}. Select it and link it to link it after all.`}
        className={`inline-flex items-center gap-1 rounded-full border border-border px-2 py-0.5 text-[11px] text-secondary ${className}`}
      >
        <UserX className="h-3 w-3 shrink-0" />
        <span className="truncate">Not {reviewTarget.performerName}</span>
      </span>
    ) : null;

  if (displayMode === "list") {
    return (
      <div className="overflow-hidden rounded-lg border border-border bg-card/60">
        <div className="divide-y divide-border/70">
          {faceItems.map((face) => {
            const title = faceDisplayName(face);
            const selectable = isSelectable(face);
            const selected = selectable && selectedIds.has(face.id);
            return (
              <div
                key={face.id}
                className={`flex items-center gap-3 px-3 py-2 text-sm transition-colors hover:bg-card-hover ${selected ? "bg-accent/10" : ""}`}
              >
                {reviewTarget ? (
                  selectable ? (
                    <input
                      type="checkbox"
                      checked={selected}
                      disabled={reviewDisabled}
                      onChange={() => {}}
                      onClick={(event) => {
                        event.stopPropagation();
                        onToggle(face.id, toggleOptionsFromEvent(event));
                      }}
                      aria-label={`Select ${title}`}
                      className="h-4 w-4 shrink-0 accent-[var(--color-accent)]"
                    />
                  ) : (
                    <span className="h-4 w-4 shrink-0" aria-hidden="true" />
                  )
                ) : null}
                <button
                  type="button"
                  onClick={(event) =>
                    selecting
                      ? selectable && onToggle(face.id, toggleOptionsFromEvent(event))
                      : onNavigate(similarFaceRoute(face.id))
                  }
                  className="flex min-w-0 flex-1 items-center gap-3 text-left"
                >
                  <div className="h-12 w-12 shrink-0 overflow-hidden rounded bg-surface">
                    {face.coverImageUrl ? (
                      <LoadedImage
                        src={face.coverImageUrl}
                        alt=""
                        className="h-full w-full object-cover"
                        loading="lazy"
                      />
                    ) : (
                      <div className="flex h-full w-full items-center justify-center text-muted">
                        <Fingerprint className="h-4 w-4" />
                      </div>
                    )}
                  </div>
                  <div className="min-w-0 flex-1">
                    <div className="truncate font-medium text-accent">{title}</div>
                    <div className="mt-0.5 truncate text-xs text-muted">
                      Distance {face.distance.toFixed(3)} · {face.appearanceCount} appearances
                    </div>
                  </div>
                  {face.performerId ? (
                    <span className={`shrink-0 text-xs ${canReadPerformers ? "text-accent" : "text-muted"}`}>
                      {face.performerName || `Performer #${face.performerId}`}
                    </span>
                  ) : null}
                </button>
                {markedBadge(face, "max-w-40 shrink-0")}
              </div>
            );
          })}
        </div>
      </div>
    );
  }

  return (
    <VirtualizedEntityGrid
      items={faceItems}
      getItemKey={(candidate) => candidate.id}
      minCardWidth={`${getEntityCardMinWidthPx("faces", zoomLevel)}px`}
      virtualMinColumnWidth={getEntityCardMinWidthPx("faces", zoomLevel)}
      estimateRowHeight={360}
      gap={16}
      gapClassName="gap-4"
      infinitePageSize={infinitePageSize}
      hasNextPage={hasNextPage}
      isFetchingNextPage={isFetchingNextPage}
      loadMore={loadMore}
      renderItem={(candidate) => {
        const selectable = isSelectable(candidate);
        return (
          <SimilarFaceTile
            face={candidate}
            onNavigate={onNavigate}
            canReadPerformers={canReadPerformers}
            selected={selectable ? selectedIds.has(candidate.id) : undefined}
            selecting={selecting}
            onSelect={selectable ? (options) => onToggle(candidate.id, options) : undefined}
          >
            {markedBadge(candidate, "mt-2 max-w-full")}
          </SimilarFaceTile>
        );
      }}
    />
  );
}

function describeFaceDeleteImpact(deleteImpact: FaceDeleteImpact) {
  const coverImageSummary = deleteImpact.hasCoverImage ? "1 cover image" : "no cover image";
  return `Deletes ${formatCount(deleteImpact.detectionCount, "detection")}, ${formatCount(deleteImpact.embeddingCount, "embedding")}, ${formatCount(deleteImpact.segmentCount, "timeline segment")}, and ${coverImageSummary}.`;
}

function formatCount(count: number, singular: string, plural = `${singular}s`) {
  return `${count} ${count === 1 ? singular : plural}`;
}

/**
 * One fixed place to act on the selected similar faces: how many are selected, the usual select all, invert and
 * deselect actions, and the two things to do with them, so the reviewer never chases a button that moves from
 * tile to tile. With nothing selected it says how to start and offers to select every face on the page.
 */
function SimilarReviewBar({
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
  onShowUnlinkedOnly,
  listEmpty,
}: {
  target: SimilarFaceLinkTarget;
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
  /** Another face's similar-faces batch is saving, and every review waits for it. */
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
  /** Narrows the list to unlinked faces not marked "Not <performer>", so faces already reviewed drop out. */
  onShowUnlinkedOnly?: () => void;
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
      aria-label={`Link similar faces to ${name}`}
      className={`sticky top-14 z-30 flex flex-wrap items-center gap-3 rounded-xl border bg-card/95 px-4 py-2.5 shadow-lg backdrop-blur ${
        selectedCount > 0 ? "border-accent/50" : "border-border"
      }`}
    >
      <div className="min-w-0 flex-1 text-sm">
        <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
          {listEmpty ? null : selectedCount > 0 ? (
            <>
              <span className="font-medium text-foreground">{selectedCount} selected</span>
              {selectedCount - selectedMarkedCount < candidateCount ? (
                <button type="button" onClick={onSelectAll} disabled={locked} className={textButtonClass}>
                  Select all
                </button>
              ) : null}
              <button
                type="button"
                onClick={onInvertSelection}
                disabled={locked}
                className="text-xs text-secondary hover:text-foreground disabled:cursor-not-allowed disabled:opacity-50"
              >
                Invert
              </button>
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
              <button type="button" onClick={onSelectAll} disabled={locked} className={textButtonClass}>
                {endless ? `Select all ${candidateCount} loaded` : `Select all ${candidateCount} unlinked`}
              </button>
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
          {result ? <SimilarReviewOutcome result={result} performerName={name} /> : null}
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
      {onShowUnlinkedOnly && selectedCount === 0 ? (
        <button type="button" onClick={onShowUnlinkedOnly} disabled={locked} className={outlineButtonClass}>
          Show faces left to review
        </button>
      ) : null}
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

const PERFORMER_CHIP_CLASS =
  "inline-flex max-w-full items-center gap-1.5 rounded-full border px-2.5 py-1 text-sm font-medium";

/**
 * The face's performer in the header: a link to the performer when linked, the way the face cards show it, and a
 * neutral "Unlinked" otherwise, so the state stands apart from the dates without an alarm color.
 */
function FacePerformerChip({
  face,
  canReadPerformers,
  onNavigate,
}: {
  face: Face;
  canReadPerformers: boolean;
  onNavigate: (route: any) => void;
}) {
  if (!face.performerId) {
    return (
      <FieldProvenanceHover fieldProvenance={face.fieldProvenance} fieldKey="performer_id">
        <span className={`${PERFORMER_CHIP_CLASS} border-border bg-card/60 text-secondary`}>
          <Link2Off className="h-3.5 w-3.5 shrink-0" />
          Unlinked
        </span>
      </FieldProvenanceHover>
    );
  }
  const performerId = face.performerId;
  const name = face.performerName || `Performer #${performerId}`;
  const content = (
    <>
      <Link2 className="h-3.5 w-3.5 shrink-0" />
      <span className="sr-only">Linked to</span> <span className="min-w-0 truncate">{name}</span>
    </>
  );
  return (
    <FieldProvenanceHover fieldProvenance={face.fieldProvenance} fieldKey="performer_id">
      {canReadPerformers ? (
        <button
          type="button"
          onClick={() => onNavigate({ page: "performer", id: performerId })}
          className={`${PERFORMER_CHIP_CLASS} border-accent/30 bg-accent/10 text-accent transition-colors hover:bg-accent/20`}
        >
          {content}
        </button>
      ) : (
        <span className={`${PERFORMER_CHIP_CLASS} border-border bg-card/60 text-foreground`}>{content}</span>
      )}
    </FieldProvenanceHover>
  );
}

function SimilarReviewOutcome({ result, performerName }: { result: FaceBatchLinkResult; performerName: string }) {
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

function SimilarFaceTile({
  face,
  onNavigate,
  canReadPerformers,
  selected,
  selecting,
  onSelect,
  children,
}: {
  face: FaceSimilar;
  onNavigate: (r: any) => void;
  canReadPerformers: boolean;
  selected?: boolean;
  selecting?: boolean;
  onSelect?: (options?: MultiSelectToggleOptions) => void;
  children?: React.ReactNode;
}) {
  return (
    <FaceTile
      face={face}
      detailTab="similar"
      selected={selected}
      selecting={selecting}
      onSelect={onSelect}
      selectionLabel={faceDisplayName(face)}
      // While selecting, a card selects instead of opening, and a face that cannot be selected does nothing, as in
      // the other grids, so a stray click does not leave the page and drop the selection.
      onClick={(options) => (selecting ? onSelect?.(options) : onNavigate(similarFaceRoute(face.id)))}
    >
      <div className="space-y-1 text-xs text-secondary">
        <div className="text-[11px] font-semibold uppercase tracking-wide text-muted">Closest match</div>
        <div className="mt-1 text-sm font-medium text-foreground">Distance {face.distance.toFixed(3)}</div>
        {face.performerId ? (
          <button
            type="button"
            onClick={() => !selecting && canReadPerformers && onNavigate({ page: "performer", id: face.performerId })}
            className={`mt-2 text-left text-xs ${canReadPerformers ? "text-accent hover:underline" : "text-secondary"}`}
          >
            {face.performerName || `Performer #${face.performerId}`}
          </button>
        ) : null}
        {children}
      </div>
    </FaceTile>
  );
}
