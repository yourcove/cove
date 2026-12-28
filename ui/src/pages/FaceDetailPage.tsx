import { useConfirmation } from "../components/useConfirmation";
import { useEffect, useId, useMemo, useRef, useState, type ReactNode } from "react";
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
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
import { FaceMatchesView } from "../components/FaceMatchesView";
import { FaceReviewPanel } from "../components/FaceReviewPanel";
import { faces, performers } from "../api/client";
import type {
  Face,
  FaceAppearance,
  FaceAppearanceGroup,
  FaceDeleteImpact,
  FaceSimilar,
  FaceSuggestion,
  FindFilter,
  PaginatedResponse,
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
import { useFaceCapabilities } from "../hooks/useFaceCapabilities";
import { FaceCompareDialog, readReferenceLinkInfo } from "../components/FaceCompareDialog";
import { buildFaceCarouselSampleImageUrls, buildFaceHeroImageUrls } from "../components/faceComparisonImages";
import { FaceAppearanceBreakdown, useFaceImageSources } from "../components/FaceAppearanceBreakdown";
import { type FaceMoveOutcome, MoveOutcomeList } from "../components/faceAppearanceMoves";
import { FaceSuspiciousAppearances, NOTHING_SELECTED } from "../components/FaceSuspiciousAppearances";
import { faceDisplayName, faceShownName } from "../utils/faceDisplay";
import { DetailSkeleton } from "../components/DetailSkeleton";
import { EditModal } from "../components/EditModal";
import { EntityHeroLayout, HERO_PRIMARY_ACTION_BUTTON_CLASS } from "../components/EntityHeroLayout";
import { FloatingActionMenu } from "../components/FloatingActionMenu";
import { EntityDetailTabs } from "../components/EntityDetailTabs";
import { FaceAppearanceTile, SuggestedNameMarker } from "../components/EntityCards";
import { FieldProvenanceHover, formatDate } from "../components/shared";
import { createRouteLinkProps } from "../components/cardNavigation";
import { useDetailListQuery } from "../hooks/useDetailListQuery";
import {
  DetailListStateCacheProvider,
  useDetailListUrlState,
  useDetailBooleanUrlState,
  useDetailStringUrlState,
  useDetailTabUrlState,
} from "../hooks/useDetailListUrlState";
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
import { markPerformerListsStale } from "../components/performerListInvalidation";

interface Props {
  id: number;
  onNavigate: (r: any) => void;
}

/** What the Appears In tab keeps in the URL besides its list state. */
const FACE_TAB_URL_KEYS = ["show", "less"];
const FACE_TABS = ["overview", "appearances", "similar", "review", "history"] as const;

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

type FaceAppearanceGroupListItem = Omit<FaceAppearanceGroup, "id"> & { id: string; groupId: number };

const APPEARANCE_SORT_OPTIONS = [
  { value: "date", label: "Date" },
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

const SIMILAR_DEFAULT_FILTER: FindFilter = { page: 1, perPage: 18, sort: "distance", direction: "asc" };
const APPEARANCE_DEFAULT_FILTER: FindFilter = { page: 1, perPage: 24, sort: "date", direction: "desc" };
const GRID_OR_LIST = ["grid", "list"] as const;
type GridOrList = (typeof GRID_OR_LIST)[number];

function querySimilarFaces(faceId: number, nextFilter: FindFilter) {
  return faces.similar(faceId, {
    q: nextFilter.q?.trim() || undefined,
    sort: nextFilter.sort,
    direction: nextFilter.direction,
    seed: nextFilter.seed,
    otherPerformer: true,
    page: nextFilter.page ?? 1,
    perPage: nextFilter.perPage ?? 18,
    k: 250,
  });
}

async function queryFaceAppearanceGroups(
  faceId: number,
  nextFilter: FindFilter,
): Promise<PaginatedResponse<FaceAppearanceGroupListItem>> {
  const page = await faces.appearanceGroups(faceId, {
    q: nextFilter.q?.trim() || undefined,
    sort: nextFilter.sort,
    direction: nextFilter.direction,
    seed: nextFilter.seed,
    page: nextFilter.page ?? 1,
    perPage: nextFilter.perPage ?? 24,
  });
  return {
    ...page,
    // A video, a gallery and an image can share a number, so the list tells them apart by kind as well.
    items: page.items.map((group) => ({ ...group, id: `${group.kind}:${group.id}`, groupId: group.id })),
  };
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
  const [zoomLevel, setZoomLevel] = useState(0);
  const query = useDetailListQuery<FaceSimilar>({
    queryKey: ["face", faceId, "similar"],
    filter: urlState.filter,
    queryFn: (nextFilter) => querySimilarFaces(faceId, nextFilter),
  });

  return { ...urlState, zoomLevel, setZoomLevel, query };
}

function SimilarFacesPanel({ id, onNavigate, canReadPerformers }: Props & { canReadPerformers: boolean }) {
  const { filter, setFilter, displayMode, setDisplayMode, zoomLevel, setZoomLevel, query } = useFaceSimilarList(id);
  return (
    <section className="space-y-4">
      <div className="flex items-center justify-between gap-3">
        <div>
          <h2 className="text-sm font-semibold uppercase tracking-wide text-muted">Similar Performers</h2>
          <p className="mt-1 text-sm text-secondary">
            One face per other performer. Distance compares combined samples from each face. Lower is closer.
          </p>
        </div>
        <div className="text-xs text-muted">
          {query.loadError ? "Unavailable" : formatCount(query.data.totalCount, "match", "matches")}
        </div>
      </div>
      <ListQueryState
        header={
          <DetailListToolbar
            filter={filter}
            onFilterChange={setFilter}
            totalCount={query.data.totalCount}
            sortOptions={SIMILAR_SORT_OPTIONS}
            zoomLevel={zoomLevel}
            onZoomChange={setZoomLevel}
            cardSizeEntityType="faces"
            showSearch
            allowInfinitePageSize
            displayMode={displayMode}
            onDisplayModeChange={(mode) => {
              if (mode === "grid" || mode === "list") setDisplayMode(mode);
            }}
            availableDisplayModes={["grid", "list"]}
          />
        }
        isLoading={query.isLoading}
        loadError={query.loadError}
        isEmpty={query.data.totalCount === 0}
        onRetry={() => void query.retry()}
        loading={<div className="text-sm text-secondary">Loading similar performers...</div>}
        empty={
          <div className="rounded-xl border border-dashed border-border px-4 py-8 text-center text-sm text-secondary">
            {filter.q?.trim()
              ? "No similar performers match your search."
              : "No similar performers were found for this face."}
          </div>
        }
      >
        <>
          <FaceMatchesView
            faces={query.data.items}
            displayMode={displayMode}
            onNavigate={onNavigate}
            canReadPerformers={canReadPerformers}
            zoomLevel={zoomLevel}
            infinitePageSize={query.infinitePageSize}
            hasNextPage={query.infiniteQuery.hasNextPage}
            isFetchingNextPage={query.infiniteQuery.isFetchingNextPage}
            loadMore={query.loadMore}
          />
          <DetailListPagination
            filter={filter}
            onFilterChange={setFilter}
            totalCount={query.data.totalCount}
            allowInfinitePageSize
          />
        </>
      </ListQueryState>
    </section>
  );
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
  const query = useDetailListQuery<FaceAppearanceGroupListItem>({
    queryKey: ["face", faceId, "appearance-groups"],
    filter,
    queryFn: (nextFilter) => queryFaceAppearanceGroups(faceId, nextFilter),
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
  const { activeTab: urlTab, setActiveTab } = useDetailTabUrlState<string>("overview", FACE_TAB_URL_KEYS);
  const [appearanceView, setAppearanceView] = useDetailStringUrlState("show");
  const [includeLessSuspicious, setIncludeLessSuspicious] = useDetailBooleanUrlState("less");
  const canReview = canWriteFace && canReadPerformers && !!face?.performerId;
  const activeTab: FaceTab = isFaceTab(urlTab) && (urlTab !== "review" || canReview) ? urlTab : "overview";

  // The tab badges and the hero count read each list at its defaults, the query a list starts from, so they
  // share its cached answer. They ask for it only while their list is not on screen: the open list fetches
  // that answer itself at the defaults, and at other settings a second similar-faces search would only feed
  // a badge. The appearance count is asked for only when the face does not report one.
  const { data: similarCountPage, hasData: hasSimilarCount } = useDetailListQuery<FaceSimilar>({
    queryKey: ["face", id, "similar"],
    filter: SIMILAR_DEFAULT_FILTER,
    queryFn: (nextFilter) => querySimilarFaces(id, nextFilter),
    enabled: activeTab !== "similar",
  });
  // It counts videos and images, where the open list counts galleries, so it is asked for on that tab too.
  const { data: appearancesCountPage } = useQuery({
    queryKey: ["face", id, "appearances", "count"],
    queryFn: () => faces.appearances(id, { page: 1, perPage: 1 }),
    enabled: face != null && !face.appearanceCount,
  });
  const appearanceCount = face?.appearanceCount || (appearancesCountPage?.totalCount ?? 0);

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
    markPerformerListsStale(queryClient);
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

  // Correcting a cluster that swallowed someone else's appearances. Both actions re-home occurrences
  // onto other faces, so refresh every face query (this one's counts, appearances and similar list).
  const { canEditOccurrences, canGroupSuggestions, isLoading: loadingCapabilities } = useFaceCapabilities(canWriteFace);
  // The comparison needs a linked performer, and a provider that this user may use.
  const canReviewSuspicious = canReview && canGroupSuggestions && face?.mergedIntoFaceId == null;
  const showsSuspicious = canReviewSuspicious && appearanceView === "suspicious";
  const [suspiciousSelection, setSuspiciousSelection] = useState(NOTHING_SELECTED);
  // What was wrong for one performer can be right for another, so a new link starts without a selection.
  const [selectionPerformerId, setSelectionPerformerId] = useState(face?.performerId);
  if (face && face.performerId !== selectionPerformerId) {
    setSelectionPerformerId(face.performerId);
    setSuspiciousSelection(NOTHING_SELECTED);
  }
  const canCorrectAppearances = canWriteFace && canEditOccurrences;
  const askConfirmation = useConfirmation(canCorrectAppearances, id);
  const [splitAppearance, setSplitAppearance] = useState<FaceAppearanceHost | null>(null);
  const refreshAfterAppearanceEdit = (hostType: FaceAppearance["hostType"]) => {
    queryClient.invalidateQueries({ queryKey: ["face"] });
    queryClient.invalidateQueries({ queryKey: ["faces"] });
    markPerformerListsStale(queryClient);
    queryClient.invalidateQueries({ queryKey: [hostType] });
  };
  const markNotPresentMutation = useMutation({
    mutationFn: (host: FaceAppearanceHost) =>
      faces.markNotPresent(id, { hostType: host.hostType, hostId: host.hostId }),
    onSuccess: (_result, host) => refreshAfterAppearanceEdit(host.hostType),
  });
  const confirmMarkNotPresent = async (host: FaceAppearanceHost) => {
    const hostNoun = host.hostType === "image" ? "image" : "video";
    const hostTitle = host.title || `${hostNoun} #${host.hostId}`;
    if (
      await askConfirmation({
        title: "Correct face match",
        confirmLabel: "Mark not present",
        message: `Mark "${face ? faceDisplayName(face) : `Face #${id}`}" as NOT present in "${hostTitle}"?\n\nIts occurrences there (and in other ${hostNoun}s that match them) will be split off into the correct face.`,
      })
    ) {
      markNotPresentMutation.mutate(host);
    }
  };

  const deleteMutation = useMutation({
    mutationFn: () => faces.delete(id),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ["faces"] });
      markPerformerListsStale(queryClient);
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
  const [reviewBusy, setReviewBusy] = useState(false);
  const [undoMergeBusy, setUndoMergeBusy] = useState(false);
  const pageBusy =
    appearancesBusy ||
    Object.keys(suspiciousSelection.chosen).length > 0 ||
    reviewBusy ||
    undoMergeBusy ||
    comparingSuggestion != null ||
    isEditModalOpen ||
    isMergeModalOpen ||
    isCreatePerformerModalOpen ||
    isDeleteDialogOpen ||
    splitAppearance != null ||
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
      { key: "appearances", label: "Appears In", count: appearanceCount },
      {
        key: "similar",
        label: "Similar Performers",
        icon: <Sparkles className="h-4 w-4" />,
        // No count until there is an answer at the defaults: a list opened at other settings does not ask.
        count: hasSimilarCount ? similarCountPage.totalCount : undefined,
      },
      ...(canReview ? [{ key: "review", label: "Review Faces" }] : []),
      { key: "history", label: "History" },
    ],
    [canReview, appearanceCount, hasSimilarCount, similarCountPage.totalCount],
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
            <div className="mt-4 flex flex-wrap items-center gap-3">
              <div className="text-base font-medium">
                <FieldProvenanceHover fieldProvenance={face.fieldProvenance} fieldKey="performer_id">
                  {canReadPerformers ? (
                    <a
                      {...createRouteLinkProps<HTMLAnchorElement>({ page: "performer", id: face.performerId }, () =>
                        onNavigate({ page: "performer", id: face.performerId }),
                      )}
                      className="text-accent hover:underline"
                    >
                      {face.performerName || `Performer #${face.performerId}`}
                    </a>
                  ) : (
                    <span className="text-foreground">{face.performerName || `Performer #${face.performerId}`}</span>
                  )}
                </FieldProvenanceHover>
              </div>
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

  const allAppearancesContent = (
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
                Every video, gallery and image this face appears in, with the face as it looks there and the performers
                of each.
              </p>
            </div>
            <div className="text-xs text-muted">
              {appearancesLoadError
                ? "Unavailable"
                : `${faceAppearancesPage.totalCount} ${faceAppearancesPage.totalCount === 1 ? "entry" : "entries"}`}
            </div>
          </div>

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
                  groups={faceAppearancesPage.items.map((group) => ({ ...group, id: group.groupId }))}
                  searchTerm={appearanceFilter.q?.trim() || undefined}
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
                  groups={faceAppearancesPage.items}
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
  const appearancesContent = (
    <div className="space-y-4">
      {canReviewSuspicious ? (
        <div
          className="inline-flex rounded-lg border border-border p-0.5"
          role="group"
          aria-label="Appearances to show"
        >
          {([null, "suspicious"] as const).map((view) => (
            <button
              key={view ?? "all"}
              type="button"
              aria-pressed={showsSuspicious === (view === "suspicious")}
              className="rounded-md px-3 py-1 text-sm text-secondary hover:text-foreground aria-pressed:bg-accent/15 aria-pressed:text-accent"
              onClick={() => setAppearanceView(view)}
            >
              {view ? "Suspicious" : "All"}
            </button>
          ))}
        </div>
      ) : null}
      {moveResult?.faceId === id ? (
        <MoveOutcomeList outcomes={moveResult.outcomes} onNavigate={onNavigate} onDismiss={() => setMoveResult(null)} />
      ) : null}
      {showsSuspicious ? (
        <FaceSuspiciousAppearances
          key={`${face.id}:${face.performerId}`}
          face={face}
          faceTitle={title}
          includeLess={includeLessSuspicious}
          onIncludeLessChange={setIncludeLessSuspicious}
          selection={suspiciousSelection}
          onSelectionChange={setSuspiciousSelection}
          canMove={canCorrectAppearances}
          onMoved={(outcomes) => setMoveResult({ faceId: id, outcomes })}
          onBusyChange={setAppearancesBusy}
          onChanged={(hostTypes) => {
            invalidateFace();
            hostTypes.forEach(refreshAfterAppearanceEdit);
          }}
        />
      ) : canReview && loadingCapabilities && appearanceView === "suspicious" ? (
        // Not known yet whether this view is available, so do not load every appearance for nothing.
        <p className="text-sm text-secondary" role="status">
          Loading appearances...
        </p>
      ) : (
        allAppearancesContent
      )}
    </div>
  );

  const activeTabContent =
    activeTab === "similar" ? (
      <SimilarFacesPanel id={id} onNavigate={onNavigate} canReadPerformers={canReadPerformers} />
    ) : activeTab === "review" && canReview && face.performerId ? (
      <FaceReviewPanel
        key={face.performerId}
        performerId={face.performerId}
        performerName={face.performerName || "Performer #" + face.performerId}
        onNavigate={onNavigate}
        onBusyChange={setReviewBusy}
      />
    ) : activeTab === "appearances" ? (
      appearancesContent
    ) : activeTab === "history" ? (
      <FaceMergedFaces faceId={id} canWrite={canWriteFace} onNavigate={onNavigate} onBusyChange={setUndoMergeBusy} />
    ) : (
      overviewContent
    );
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
        titleText={title}
        counts={[
          {
            key: "appearances",
            label: "Appearances",
            value: appearanceCount,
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
              placeholder="Search by face label or performer"
              className="w-full rounded-lg border border-border bg-input py-2 pl-9 pr-3 text-sm text-foreground outline-none focus:border-accent"
            />
          </div>
          {mergeSearchTerm.length < 2 ? (
            <p className="text-sm text-secondary">
              Type at least two characters to search merge targets by face label or performer name.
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
        <div className="truncate text-sm font-medium text-foreground" title={title}>
          {title}
        </div>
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
  groups,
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
  groups: FaceAppearanceGroupListItem[];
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
      items={groups}
      getItemKey={(group) => group.id}
      minCardWidth={`${getEntityCardMinWidthPx("faces", zoomLevel)}px`}
      virtualMinColumnWidth={getEntityCardMinWidthPx("faces", zoomLevel)}
      estimateRowHeight={280}
      gap={16}
      gapClassName="gap-4"
      infinitePageSize={infinitePageSize}
      hasNextPage={hasNextPage}
      isFetchingNextPage={isFetchingNextPage}
      loadMore={loadMore}
      renderItem={(group) => (
        <FaceAppearanceTile
          group={{ ...group, id: group.groupId }}
          onClick={() => onNavigate({ page: group.kind, id: group.groupId })}
          onNavigate={onNavigate}
        >
          {/* A correction is about one video or image. Those in a gallery are picked out in the list view. */}
          {group.kind !== "gallery" && (onSplit || onMarkNotPresent) ? (
            <AppearanceCorrectionActions
              appearance={group.items[0].appearance}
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

function describeFaceDeleteImpact(deleteImpact: FaceDeleteImpact) {
  const coverImageSummary = deleteImpact.hasCoverImage ? "1 cover image" : "no cover image";
  return `Deletes ${formatCount(deleteImpact.detectionCount, "detection")}, ${formatCount(deleteImpact.embeddingCount, "embedding")}, ${formatCount(deleteImpact.segmentCount, "timeline segment")}, and ${coverImageSummary}.`;
}

function formatCount(count: number, singular: string, plural = `${singular}s`) {
  return `${count} ${count === 1 ? singular : plural}`;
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
      <span className="sr-only">Linked to</span>{" "}
      <span className="min-w-0 truncate" title={name}>
        {name}
      </span>
    </>
  );
  return (
    <FieldProvenanceHover fieldProvenance={face.fieldProvenance} fieldKey="performer_id">
      {canReadPerformers ? (
        <a
          {...createRouteLinkProps<HTMLAnchorElement>({ page: "performer", id: performerId }, () =>
            onNavigate({ page: "performer", id: performerId }),
          )}
          className={`${PERFORMER_CHIP_CLASS} border-accent/30 bg-accent/10 text-accent transition-colors hover:bg-accent/20`}
        >
          {content}
        </a>
      ) : (
        <span className={`${PERFORMER_CHIP_CLASS} border-border bg-card/60 text-foreground`}>{content}</span>
      )}
    </FieldProvenanceHover>
  );
}
