import type { ListSortOption } from "./listSortOptions";
import { useResultEscape } from "../hooks/useResultEscape";
import { focusResults, resultItem, resultListProps } from "../keyboard/resultNavigation";
import {
  useCallback,
  useEffect,
  useMemo,
  useRef,
  useState,
  type CSSProperties,
  type ReactNode,
  type RefObject,
} from "react";
import {
  composeFilters,
  savedChips,
  editableComposition,
  withinExpressionLimits,
} from "../utils/savedFilterComposition";
import { ResearchIcon } from "./ResearchIcon";
import { ViewInVrButton } from "./ViewInVrButton";
import type { VrListSource } from "../vr/vrListRegistry";
import {
  LayoutGrid,
  List,
  Tags,
  Grid3X3,
  Share2,
  FolderTree,
  ZoomIn,
  ZoomOut,
  Rows3,
  MonitorPlay,
  ArrowUp,
  ChevronLeft,
  ChevronRight,
  X,
} from "lucide-react";
import type { ExtensionListSortContribution, FindFilter } from "../api/types";
import { ExtensionSlot } from "../router/RouteRegistry";
import { getDefaultFilter, SavedFilterMenu } from "./SavedFilterMenu";
import { InfiniteScrollSentinel } from "./InfiniteScrollSentinel";
import { FilterDialog, type FilterDialogPreselection } from "./FilterDialog";
import { FilterButton } from "./FilterButton";
import type { CriterionDefinition, FilterDialogCustomSection } from "./filterCriteriaTypes";
import { migrateLegacyPerformerFavoriteCriterion } from "./filterCriterionState";
import { useResolvedKeybindingOverrides } from "../hooks/useResolvedKeybindingOverrides";
import { useKeySequence } from "../hooks/useKeySequence";
import {
  CONDENSE_HIDDEN_ATTRIBUTE,
  CONDENSE_ONLY_ATTRIBUTE,
  useCondensingStickyToolbar,
} from "../hooks/useCondensingStickyToolbar";
import { useDockingSelectionBar } from "../hooks/useDockingSelectionBar";

const condenseHiddenProps = { [CONDENSE_HIDDEN_ATTRIBUTE]: "" };
const condenseOnlyProps = { [CONDENSE_ONLY_ATTRIBUTE]: "" };
import { resolveKeybinding } from "../keyboard/keybindings";
import { useCustomFieldDefinitions } from "../hooks/useCustomFieldDefinitions";
import {
  createCustomFieldQueryDefinitions,
  customFieldEntityTypeForFilterMode,
  useCustomFieldFilterSection,
} from "./CustomFieldFilterSection";
import {
  clampEntityCardSizeLevel,
  getEntityCardMaxLevel,
  getEntityCardMinWidthPx,
  parseEntityCardSizeLevel,
  useEntityCardSize,
} from "../hooks/useEntityCardSize";
import { useDocumentTitle } from "../hooks/useDocumentTitle";
import { withSeededRandomSort } from "../utils/seededRandomSort";
import { getSortClauses } from "../utils/sortClauses";
import {
  normalizeListEntityType,
  resolveSearchQueryFilter,
  withRelevanceSortOption,
  type PreviousSearchSort,
} from "../utils/relevanceSort";
import { trackInteraction } from "../utils/interactionTracking";
import { AutoScrollControls } from "./AutoScrollControls";
import {
  toolbarActionClass,
  toolbarControlClass,
  toolbarIconButtonClass,
  toolbarSegmentClass,
} from "./listToolbarStyles";
import { PageSizeSelect } from "./PageSizeSelect";
import { ListPageCardSizeContext } from "./ListPageCardSizeContext";
import { useExtensions } from "../extensions/ExtensionLoader";
import {
  ActiveObjectFilterChips,
  countActiveObjectFilters,
  type ExtraFilterChip,
  getFilterChipTargetKey,
  removeObjectFilterChipTarget,
} from "./ActiveObjectFilterChips";
import {
  createExtensionCriterionDefinition,
  collapseExtensionCriteria,
  expandExtensionCriteria,
  unavailableExtensionCriterionDefinitions,
} from "../extensions/extensionListFilters";
import { QueryState } from "./QueryState";
import { resolveQueryLoadState, type QueryLoadState } from "../utils/queryLoadState";
import { ListSearchControl, type ListSearchCommitSource } from "./ListSearchControl";
import { PaginationControls } from "./PaginationControls";
import { MultiSortControl } from "./MultiSortControl";
import { getWallColumnCountFromSizeLevel, getWallSizeLevelFromColumnCount, WallSizeControl } from "./WallSizeControl";
import { useOptionalAppConfig } from "../state/AppConfigContext";

export type DisplayMode = "grid" | "list" | "wall" | "research" | "tagger" | "graph" | "byGroup" | "feed" | "vertical";

export interface ListPageProps {
  title: string;
  pageKey?: string;
  filter: FindFilter;
  onFilterChange: (f: FindFilter) => void;
  totalCount: number;
  isLoading?: boolean;
  summaryLoading?: boolean;
  /**
   * The total comes from a separate request that has not settled (the Videos aggregate). `totalCount`
   * is not the result count yet, so paging neither clamps to it nor navigates by it until it arrives.
   */
  totalCountPending?: boolean;
  /** The total is only known to be at least `totalCount` (more pages exist past it); shown as "N+". */
  totalCountIsLowerBound?: boolean;
  error?: Error | null;
  onRetry?: () => void;
  loadState?: QueryLoadState<unknown>;
  children: ReactNode;
  sortOptions?: ListSortOption[];
  multiSortKeys?: readonly string[];
  displayMode?: DisplayMode;
  onDisplayModeChange?: (mode: DisplayMode) => void;
  availableDisplayModes?: DisplayMode[];
  allowInfinitePageSize?: boolean;
  infinitePageSizeOnly?: boolean;
  maxPageSize?: number;
  perPageQueryKey?: string;
  selectedIds?: Set<string | number>;
  onSelectAll?: () => void;
  onSelectAllMatching?: () => void;
  onSelectNone?: () => void;
  onInvertSelection?: () => void;
  selectionActions?: ReactNode;
  selectionMetadata?: ReactNode;
  selectAllLabel?: string;
  selectAllPending?: boolean;
  selectAllMatchingLabel?: string;
  selectAllMatchingPending?: boolean;
  metadataByline?: ReactNode;
  onNew?: () => void;
  renderOperations?: () => ReactNode;
  /** When set, a "View in VR" button shows this list in a headset. */
  vrListSource?: VrListSource;
  onNavigate?: (route: any) => void;
  filterMode?: string;
  savedFilterScope?: string;
  cardSizeEntityType?: string;
  manageDocumentTitle?: boolean;
  savedFilterUIOptions?: Record<string, unknown>;
  onApplySavedFilterUIOptions?: (options: Record<string, unknown>) => void;
  searchMode?: string;
  searchModes?: { value: string; label: string; title?: string }[];
  searchPlaceholder?: string;
  onSearchModeChange?: (mode: string) => void;
  /**
   * Keeps a new text query on the list's current sort and leaves Relevance out of the sort options.
   * For search modes that rank results themselves (a visual search orders by visual match), where
   * switching to the text relevance order would discard that ranking.
   */
  disableRelevanceSort?: boolean;
  // Advanced filtering
  criteriaDefinitions?: CriterionDefinition[];
  objectFilter?: Record<string, unknown>;
  onObjectFilterChange?: (filter: Record<string, unknown>) => void;
  wallColumnCount?: number;
  onWallColumnCountChange?: (count: number) => void;
  autoScrollContainerRef?: RefObject<HTMLElement | null>;
  infiniteScroll?: {
    hasNextPage?: boolean;
    isFetchingNextPage?: boolean;
    onLoadMore: () => void;
    loadedCount: number;
    totalCount: number;
  };
  showAutoScrollControls?: boolean;
  showPagingControls?: boolean;
  customFilterSections?: FilterDialogCustomSection[];
  showClearAllObjectFilters?: boolean;
  supportsFilterExpressions?: boolean;
  previewCount?: (draft: Record<string, unknown>, signal: AbortSignal) => Promise<number | null>;
  /** Restrictions the page applies outside the object filter, shown as removable chips beside its chips. */
  extraFilterChips?: ExtraFilterChip[];
}
const DEFAULT_ZOOM_LEVEL = 1;
function createExtensionSortOption(contribution: ExtensionListSortContribution): ListSortOption | null {
  const value =
    contribution.sortKey ||
    (contribution.customFieldKey
      ? `custom:${contribution.customFieldType || "text"}:${contribution.customFieldKey}`
      : undefined);
  return value
    ? { value, label: contribution.label, category: contribution.category, extensionName: contribution.extensionName }
    : null;
}

function createUnavailableCustomSortOption(key: string) {
  const parts = key.split(":");
  if (parts[0] === "custom-json" && parts.length === 4) {
    let path = parts[3];
    try {
      path = decodeURIComponent(path);
    } catch {
      // Keep the encoded token visible when it is malformed.
    }
    return { value: key, label: `Unavailable custom sort: ${parts[2]} › ${path}` };
  }
  return { value: key, label: `Unavailable custom sort: ${parts.at(-1) ?? key}` };
}

export function ListPage({
  title,
  pageKey,
  filter,
  onFilterChange,
  totalCount,
  isLoading = false,
  summaryLoading = false,
  totalCountPending = false,
  totalCountIsLowerBound = false,
  error,
  onRetry,
  loadState,
  children,
  sortOptions,
  multiSortKeys,
  displayMode,
  onDisplayModeChange,
  availableDisplayModes,
  allowInfinitePageSize = false,
  infinitePageSizeOnly = false,
  maxPageSize,
  perPageQueryKey,
  selectedIds,
  onSelectAll,
  onSelectAllMatching,
  onSelectNone,
  onInvertSelection,
  selectionActions,
  selectionMetadata,
  selectAllLabel = "Select all",
  selectAllPending = false,
  selectAllMatchingLabel = "Select all matching",
  selectAllMatchingPending = false,
  metadataByline,
  onNew,
  renderOperations,
  vrListSource,
  onNavigate,
  filterMode,
  savedFilterScope,
  cardSizeEntityType: requestedCardSizeEntityType,
  manageDocumentTitle = true,
  savedFilterUIOptions,
  onApplySavedFilterUIOptions,
  searchMode,
  searchModes,
  searchPlaceholder,
  onSearchModeChange,
  disableRelevanceSort = false,
  criteriaDefinitions,
  objectFilter,
  onObjectFilterChange,
  wallColumnCount,
  onWallColumnCountChange,
  autoScrollContainerRef,
  infiniteScroll,
  showAutoScrollControls = true,
  showPagingControls = true,
  customFilterSections,
  showClearAllObjectFilters = true,
  supportsFilterExpressions = false,
  previewCount,
  extraFilterChips,
}: ListPageProps) {
  const [filterDialogOpen, setFilterDialogOpen] = useState(false);
  const [filterDialogPreselect, setFilterDialogPreselect] = useState<FilterDialogPreselection | undefined>();
  const [filterDialogInitialView, setFilterDialogInitialView] = useState<"simple" | "advanced">("simple");
  const [filterDialogExpressionPath, setFilterDialogExpressionPath] = useState<number[] | undefined>();
  const [filterDialogOpenAtRoot, setFilterDialogOpenAtRoot] = useState(false);
  const cardSizeEntityType = requestedCardSizeEntityType ?? filterMode ?? pageKey;
  const resolvedSavedFilterScope = savedFilterScope ?? filterMode;
  const [zoomLevel, setZoomLevel] = useEntityCardSize(cardSizeEntityType, pageKey, DEFAULT_ZOOM_LEVEL);
  const cardSizeMaxLevel = getEntityCardMaxLevel(cardSizeEntityType);
  const cardMinWidthPx = getEntityCardMinWidthPx(cardSizeEntityType, zoomLevel);

  const defaultUIOptionsModeRef = useRef<string | undefined>(undefined);
  const restoredPrefsRef = useRef(false);
  const { getListFiltersForEntity, getListSortsForEntity } = useExtensions();
  const keybindingOverrides = useResolvedKeybindingOverrides();
  const customFieldEntityType = customFieldEntityTypeForFilterMode(filterMode);
  const listEntityType = normalizeListEntityType(filterMode ?? pageKey);
  const extensionCriteriaDefinitions = useMemo(
    () =>
      getListFiltersForEntity(listEntityType)
        .map(createExtensionCriterionDefinition)
        .filter((item): item is CriterionDefinition => item != null),
    [getListFiltersForEntity, listEntityType],
  );
  const extensionFilterContributions = useMemo(
    () => getListFiltersForEntity(listEntityType),
    [getListFiltersForEntity, listEntityType],
  );
  const unavailableExtensionCriteria = useMemo(
    () => unavailableExtensionCriterionDefinitions(objectFilter ?? {}, extensionFilterContributions),
    [extensionFilterContributions, objectFilter],
  );

  const applySavedFilterUIOptions = useCallback(
    (options: Record<string, unknown>, applyDisplayMode = true) => {
      const nextDisplayMode =
        typeof options.displayMode === "string" ? (options.displayMode as DisplayMode) : undefined;
      if (
        applyDisplayMode &&
        nextDisplayMode &&
        onDisplayModeChange &&
        (!availableDisplayModes || availableDisplayModes.includes(nextDisplayMode))
      ) {
        onDisplayModeChange(nextDisplayMode);
      }
      const nextZoomLevel = parseEntityCardSizeLevel(cardSizeEntityType, options.zoomLevel);
      if (nextZoomLevel != null) setZoomLevel(nextZoomLevel);
      onApplySavedFilterUIOptions?.(options);
    },
    [availableDisplayModes, cardSizeEntityType, onApplySavedFilterUIOptions, onDisplayModeChange, setZoomLevel],
  );

  useEffect(() => {
    if (!resolvedSavedFilterScope || defaultUIOptionsModeRef.current === resolvedSavedFilterScope) return;
    defaultUIOptionsModeRef.current = resolvedSavedFilterScope;
    const options = getDefaultFilter(resolvedSavedFilterScope)?.uiOptions;
    if (!options) return;
    const explicitDisplayMode = new URLSearchParams(window.location.search).get("view");
    const hasSupportedExplicitDisplayMode =
      explicitDisplayMode != null &&
      (!availableDisplayModes || availableDisplayModes.includes(explicitDisplayMode as DisplayMode));
    applySavedFilterUIOptions(options, !hasSupportedExplicitDisplayMode);
  }, [applySavedFilterUIOptions, availableDisplayModes, resolvedSavedFilterScope]);
  const mergedCriteriaDefinitions = useMemo(() => {
    const merged = [...(criteriaDefinitions ?? []), ...extensionCriteriaDefinitions, ...unavailableExtensionCriteria];
    return merged.length > 0 ? merged : undefined;
  }, [criteriaDefinitions, extensionCriteriaDefinitions, unavailableExtensionCriteria]);
  const multiIdExtensionFilterKeys = useMemo(
    () =>
      new Set(
        extensionCriteriaDefinitions
          .filter((definition) => definition.type === "multiId")
          .map((definition) => definition.filterKey),
      ),
    [extensionCriteriaDefinitions],
  );
  const composition = useMemo(
    () =>
      resolvedSavedFilterScope &&
      (!resolvedSavedFilterScope.startsWith("ext:") || supportsFilterExpressions) &&
      !objectFilter?.derivedSpanQuery &&
      onObjectFilterChange
        ? editableComposition(objectFilter ?? {}, mergedCriteriaDefinitions, supportsFilterExpressions)
        : undefined,
    [
      resolvedSavedFilterScope,
      supportsFilterExpressions,
      mergedCriteriaDefinitions,
      onObjectFilterChange,
      objectFilter,
    ],
  );
  const groups = composition?.groups ?? [];
  const activeExtras = [
    ...(extraFilterChips ?? []),
    ...savedChips(groups, (group) => {
      onObjectFilterChange?.(
        composeFilters(
          composition!.base,
          groups.filter((other) => other !== group),
        ),
      );
      onFilterChange({ ...filter, page: 1 });
    }),
  ];
  const editorBase = composition?.base ?? objectFilter;
  const fromEditor = (draft: Record<string, unknown>) =>
    composeFilters(collapseExtensionCriteria(draft, objectFilter, multiIdExtensionFilterKeys), groups);
  const editorObjectFilter = useMemo(
    () =>
      migrateLegacyPerformerFavoriteCriterion(
        expandExtensionCriteria(editorBase ?? {}),
        mergedCriteriaDefinitions ?? [],
      ),
    [mergedCriteriaDefinitions, editorBase],
  );
  const extensionSortOptions = useMemo(
    () =>
      getListSortsForEntity(listEntityType)
        .map(createExtensionSortOption)
        .filter((item): item is ListSortOption => item != null),
    [getListSortsForEntity, listEntityType],
  );
  const { data: customFieldDefinitions = [] } = useCustomFieldDefinitions(
    customFieldEntityType,
    Boolean(customFieldEntityType),
  );
  const generatedCustomFieldSection = useCustomFieldFilterSection(customFieldEntityType, objectFilter);
  const mergedCustomFilterSections = useMemo(
    () =>
      generatedCustomFieldSection
        ? [...(customFilterSections ?? []), generatedCustomFieldSection]
        : customFilterSections,
    [customFilterSections, generatedCustomFieldSection],
  );

  const perPage = filter.perPage ?? 25;
  const searchFormRef = useRef<HTMLFormElement>(null);
  const previousSearchSortRef = useRef<PreviousSearchSort | null>(null);
  const switchToRelevance = useOptionalAppConfig()?.config?.ui.sortSearchesByRelevance ?? true;
  const infinitePageSize = allowInfinitePageSize && (perPage === 0 || infinitePageSizeOnly);
  const page = filter.page ?? 1;
  const resolvedLoadState =
    loadState ??
    resolveQueryLoadState({
      data: isLoading || error ? undefined : true,
      isPending: isLoading,
      error,
      isEmpty: () => false,
      retry: onRetry,
    });
  // Callers report a zero result count while a page change loads. Remember the last settled count of
  // the current list so the item range, byline and top pager stay in place across the reload instead
  // of flickering on every page change; only the range for the requested page changes immediately.
  // A changed filter is a different list, so it shows the loading label until its own count arrives.
  const listIdentity = useMemo(
    () => JSON.stringify([{ ...filter, page: undefined }, objectFilter]),
    [filter, objectFilter],
  );
  const [settledCount, setSettledCount] = useState({ listIdentity, totalCount });
  if (
    resolvedLoadState.status !== "pending" &&
    (settledCount.listIdentity !== listIdentity || !Object.is(settledCount.totalCount, totalCount))
  ) {
    setSettledCount({ listIdentity, totalCount });
  }
  const settledTotalPages = Math.ceil(
    settledCount.totalCount / (infinitePageSize ? Math.max(settledCount.totalCount, 1) : perPage),
  );
  const reloading =
    resolvedLoadState.status === "pending" &&
    settledCount.listIdentity === listIdentity &&
    settledCount.totalCount > 0 &&
    page <= settledTotalPages;
  const shownTotalCount = reloading ? settledCount.totalCount : totalCount;
  // The count and the byline summarise the same list, so reveal them together behind one loading label
  // instead of letting whichever request settles first appear beside the other's indicator.
  const summaryPending = (resolvedLoadState.status === "pending" && !reloading) || summaryLoading;
  // Keep the last successfully committed results on screen while that reload is pending, so a page
  // change swaps the old items for the new ones instead of collapsing to a spinner in between, which
  // also removed the scrollbar and shifted the layout. The children are rendered as a fragment, so
  // the synthetic success state never hands its undefined data to a render callback.
  const settledChildrenRef = useRef<ReactNode>(children);
  useEffect(() => {
    if (resolvedLoadState.status === "success" || resolvedLoadState.status === "empty") {
      settledChildrenRef.current = children;
    }
  });
  const resultsState: QueryLoadState<unknown> = reloading ? { status: "success", data: undefined } : resolvedLoadState;
  // oxlint-disable-next-line react/refs -- intentionally shows the last committed results while a reload is pending
  const resultsChildren = reloading ? settledChildrenRef.current : children;
  const effectivePerPage = infinitePageSize ? Math.max(shownTotalCount, 1) : perPage;
  const totalPages = Math.max(1, Math.ceil(shownTotalCount / effectivePerPage));
  const pageStart = infinitePageSize ? 1 : (page - 1) * effectivePerPage + 1;
  // The Research view can stand on a page its reviews have emptied.
  const start = pageStart <= shownTotalCount ? pageStart : 0;
  const end = infinitePageSize ? shownTotalCount : start && Math.min(page * effectivePerPage, shownTotalCount);
  const sortedSortOptions = useMemo(() => {
    const customSortOptions = createCustomFieldQueryDefinitions(customFieldDefinitions, "sortable").map(
      (definition) => ({
        value: definition.jsonPath
          ? `custom-json:${definition.type}:${definition.key}:${encodeURIComponent(definition.jsonPath)}`
          : `custom:${definition.type}:${definition.key}`,
        label: `Custom: ${definition.label || definition.key}`,
      }),
    );
    const declared = [...(sortOptions ?? []), ...extensionSortOptions];
    const declaredKeys = new Set(declared.map((option) => option.value));
    const baseOptions = [...declared, ...customSortOptions.filter((option) => !declaredKeys.has(option.value))];
    const mergedOptions = disableRelevanceSort
      ? baseOptions
      : withRelevanceSortOption(baseOptions, { listEntityType, filter });
    const knownValues = new Set(mergedOptions.map((option) => option.value));
    const unavailableCustomSortOptions = getSortClauses(filter)
      .filter(
        (clause) =>
          (clause.key.startsWith("custom:") || clause.key.startsWith("custom-json:")) && !knownValues.has(clause.key),
      )
      .map((clause) => createUnavailableCustomSortOption(clause.key));
    mergedOptions.push(...unavailableCustomSortOptions);
    return mergedOptions.length > 0
      ? mergedOptions.sort((left, right) => left.label.localeCompare(right.label))
      : undefined;
  }, [customFieldDefinitions, disableRelevanceSort, extensionSortOptions, filter, listEntityType, sortOptions]);
  const slotContext = { pageKey, title, filter, onFilterChange, totalCount, isLoading };
  const selecting = selectedIds && selectedIds.size > 0;
  const showSelectionBar = Boolean(selectedIds && selecting);
  const showInfiniteAutoScrollControls = infinitePageSize && showAutoScrollControls;
  const contentOwnsInfiniteLoading =
    infinitePageSize &&
    (displayMode === "grid" || displayMode === "wall" || displayMode === "feed" || displayMode === "vertical");

  const {
    sentinelRef: stickyToolbarSentinelRef,
    toolbarRef: stickyToolbarRef,
    barRef: stickyToolbarBarRef,
    pinnable: toolbarPinnable,
    navHeight,
    condensed: toolbarCondensed,
    expandedHeight: expandedToolbarHeight,
  } = useCondensingStickyToolbar();
  const {
    anchorRef: selectionBarAnchorRef,
    barRef: selectionBarRef,
    docked: selectionBarDocked,
    anchorHeight: selectionBarAnchorHeight,
    dockHeight: selectionBarDockHeight,
  } = useDockingSelectionBar({
    active: showSelectionBar && toolbarPinnable,
    navHeight,
    toolbarRef: stickyToolbarRef,
  });
  const cardSizeContextValue = useMemo(() => ({ cardMinWidthPx, zoomLevel }), [cardMinWidthPx, zoomLevel]);
  const scrollToTop = useCallback(() => {
    const reduceMotion = window.matchMedia?.("(prefers-reduced-motion: reduce)").matches;
    window.scrollTo({ top: 0, behavior: reduceMotion ? "auto" : "smooth" });
  }, []);

  useEffect(() => {
    if (!pageKey || restoredPrefsRef.current) {
      return;
    }

    restoredPrefsRef.current = true;

    try {
      const raw = localStorage.getItem(`cove-list-prefs-${pageKey}`);
      if (!raw) {
        return;
      }

      const parsed = JSON.parse(raw) as { perPage?: number; wallColumnCount?: number };

      if (typeof parsed.wallColumnCount === "number" && onWallColumnCountChange) {
        onWallColumnCountChange(Math.min(12, Math.max(2, parsed.wallColumnCount)));
      }

      const hasPerPageOverride = new URLSearchParams(window.location.search).has(perPageQueryKey ?? "perPage");
      const persistedPerPageAllowed =
        typeof parsed.perPage === "number" &&
        (parsed.perPage > 0 || (allowInfinitePageSize && parsed.perPage === 0)) &&
        (maxPageSize == null || parsed.perPage <= maxPageSize);
      if (!hasPerPageOverride && persistedPerPageAllowed && parsed.perPage !== perPage) {
        onFilterChange({ ...filter, perPage: parsed.perPage, page: 1 });
      }
    } catch {
      // Ignore invalid persisted list preferences.
    }
  }, [
    allowInfinitePageSize,
    filter,
    maxPageSize,
    onFilterChange,
    onWallColumnCountChange,
    pageKey,
    perPage,
    perPageQueryKey,
  ]);

  useEffect(() => {
    if (!pageKey) {
      return;
    }

    localStorage.setItem(`cove-list-prefs-${pageKey}`, JSON.stringify({ perPage, wallColumnCount }));
  }, [pageKey, perPage, wallColumnCount]);

  const handleSearchChange = useCallback(
    (query: string | undefined, source: ListSearchCommitSource) => {
      if (pageKey && query && source !== "clear") {
        trackInteraction({
          hostType: "collection",
          kind: "searchQuery",
          meta: {
            pageKey,
            query,
            source: "listPageToolbar",
            activeFilterCount: Object.keys(objectFilter ?? {}).length,
          },
        });
      }

      const resolved = resolveSearchQueryFilter({
        filter,
        query,
        listEntityType,
        sortOptions,
        previousSearchSort: previousSearchSortRef.current,
        switchToRelevance: switchToRelevance && !disableRelevanceSort,
      });
      previousSearchSortRef.current = resolved.previousSearchSort;
      onFilterChange(resolved.filter);
    },
    [
      disableRelevanceSort,
      filter,
      listEntityType,
      objectFilter,
      onFilterChange,
      pageKey,
      sortOptions,
      switchToRelevance,
    ],
  );

  const goTo = useCallback(
    (p: number) => {
      // An unavailable result count is not a one-page collection.
      if (totalCountPending || resolvedLoadState.status === "pending" || resolvedLoadState.status === "error") return;
      onFilterChange({ ...filter, page: Math.max(1, Math.min(totalPages, p)) });
    },
    [filter, onFilterChange, resolvedLoadState.status, totalCountPending, totalPages],
  );

  const resultsRef = useRef<HTMLDivElement>(null);
  const previousResult = useRef<HTMLElement>(null);
  useResultEscape(
    showSelectionBar && (displayMode == null || displayMode === "grid") ? onSelectNone : undefined,
    resultsRef,
  );
  const jumpToResults = useCallback(() => {
    if (resultsRef.current?.ariaBusy !== "true") focusResults(resultsRef.current, previousResult.current);
  }, []);

  // List-page keyboard shortcuts
  const listBindings = useMemo(
    () => [
      { id: "list.focus.results", keys: "g r", surface: "list" as const, action: jumpToResults },
      ...(showSelectionBar
        ? [
            {
              id: "list.focus.selection",
              keys: "s b",
              surface: "list" as const,
              action: () =>
                selectionBarRef.current
                  ?.querySelector<HTMLElement>("button:not(:disabled, [hidden]), a[href]")
                  ?.focus(),
            },
          ]
        : []),
      // "/" focuses search
      {
        id: "list.search",
        keys: resolveKeybinding(keybindingOverrides, "list.search", "/"),
        surface: "list" as const,
        action: () => {
          document.querySelector<HTMLInputElement>("input[data-list-search='true']")?.focus();
        },
      },
      // View switching
      ...(onDisplayModeChange && availableDisplayModes
        ? [
            ...(availableDisplayModes.includes("grid")
              ? [
                  {
                    id: "list.view.grid",
                    keys: "v g",
                    surface: "list" as const,
                    action: () => onDisplayModeChange("grid"),
                  },
                ]
              : []),
            ...(availableDisplayModes.includes("list")
              ? [
                  {
                    id: "list.view.list",
                    keys: "v l",
                    surface: "list" as const,
                    action: () => onDisplayModeChange("list"),
                  },
                ]
              : []),
            ...(availableDisplayModes.includes("wall")
              ? [
                  {
                    id: "list.view.wall",
                    keys: "v w",
                    surface: "list" as const,
                    action: () => onDisplayModeChange("wall"),
                  },
                ]
              : []),
            ...(availableDisplayModes.includes("research")
              ? [
                  {
                    id: "list.view.research",
                    keys: "v r",
                    surface: "list" as const,
                    action: () => onDisplayModeChange("research"),
                  },
                ]
              : []),
            ...(availableDisplayModes.includes("tagger")
              ? [
                  {
                    id: "list.view.tagger",
                    keys: "v t",
                    surface: "list" as const,
                    action: () => onDisplayModeChange("tagger"),
                  },
                ]
              : []),
            ...(availableDisplayModes.includes("graph")
              ? [
                  {
                    id: "list.view.graph",
                    keys: "v h",
                    surface: "list" as const,
                    action: () => onDisplayModeChange("graph"),
                  },
                ]
              : []),
            ...(availableDisplayModes.includes("byGroup")
              ? [
                  {
                    id: "list.view.group",
                    keys: "v b",
                    surface: "list" as const,
                    action: () => onDisplayModeChange("byGroup"),
                  },
                ]
              : []),
            ...(availableDisplayModes.includes("feed")
              ? [
                  {
                    id: "list.view.feed",
                    keys: "v f",
                    surface: "list" as const,
                    action: () => onDisplayModeChange("feed"),
                  },
                ]
              : []),
            ...(availableDisplayModes.includes("vertical")
              ? [
                  {
                    id: "list.view.vertical",
                    keys: "v k",
                    surface: "list" as const,
                    action: () => onDisplayModeChange("vertical"),
                  },
                ]
              : []),
          ]
        : []),
      // Selection
      ...(onSelectAll ? [{ id: "list.select.all", keys: "s a", surface: "list" as const, action: onSelectAll }] : []),
      ...(onSelectNone
        ? [{ id: "list.select.none", keys: "s n", surface: "list" as const, action: onSelectNone }]
        : []),
      ...(onInvertSelection
        ? [{ id: "list.select.invert", keys: "s i", surface: "list" as const, action: onInvertSelection }]
        : []),
      // Pagination
      ...(showPagingControls
        ? [
            { id: "list.page.previous", keys: "ArrowLeft", surface: "list" as const, action: () => goTo(page - 1) },
            { id: "list.page.next", keys: "ArrowRight", surface: "list" as const, action: () => goTo(page + 1) },
            {
              id: "list.page.back10",
              keys: "Shift+ArrowLeft",
              surface: "list" as const,
              action: () => goTo(page - 10),
            },
            {
              id: "list.page.forward10",
              keys: "Shift+ArrowRight",
              surface: "list" as const,
              action: () => goTo(page + 10),
            },
            { id: "list.page.first", keys: "Ctrl+Home", surface: "list" as const, action: () => goTo(1) },
            { id: "list.page.last", keys: "Ctrl+End", surface: "list" as const, action: () => goTo(totalPages) },
          ]
        : []),
      // Filter dialog
      ...(mergedCriteriaDefinitions && onObjectFilterChange
        ? [
            {
              id: "list.filters",
              keys: "",
              surface: "list" as const,
              action: () => {
                setFilterDialogPreselect(undefined);
                setFilterDialogExpressionPath(undefined);
                setFilterDialogInitialView("simple");
                setFilterDialogOpenAtRoot(true);
                setFilterDialogOpen(true);
              },
            },
          ]
        : []),
      // Zoom
      {
        id: "list.zoom.in",
        keys: "+",
        surface: "list" as const,
        action: () => setZoomLevel((v) => clampEntityCardSizeLevel(cardSizeEntityType, v + 0.25)),
      },
      {
        id: "list.zoom.out",
        keys: "-",
        surface: "list" as const,
        action: () => setZoomLevel((v) => clampEntityCardSizeLevel(cardSizeEntityType, v - 0.25)),
      },
    ],
    [
      availableDisplayModes,
      cardSizeEntityType,
      goTo,
      jumpToResults,
      showSelectionBar,
      selectionBarRef,
      keybindingOverrides,
      mergedCriteriaDefinitions,
      onDisplayModeChange,
      onInvertSelection,
      onObjectFilterChange,
      onSelectAll,
      onSelectNone,
      page,
      setZoomLevel,
      showPagingControls,
      totalPages,
    ],
  );

  useKeySequence(listBindings);

  useDocumentTitle(title, manageDocumentTitle);

  // Pull a page past the end back to the last page, but not while a separately loaded total is
  // pending: until it lands the list reports none, which would reset a deep page to the first one.
  useEffect(() => {
    if (
      infinitePageSize ||
      totalCountPending ||
      // Reviewing the last page empties it; the Research view keeps its rows and offers the ones left.
      displayMode === "research" ||
      resolvedLoadState.status === "pending" ||
      resolvedLoadState.status === "error" ||
      page <= totalPages
    ) {
      return;
    }

    onFilterChange({ ...filter, page: totalPages });
  }, [
    displayMode,
    filter,
    infinitePageSize,
    onFilterChange,
    page,
    resolvedLoadState.status,
    totalCountPending,
    totalPages,
  ]);

  return (
    <div className="list-page space-y-0">
      <button type="button" className="keyboard-skip" onClick={jumpToResults}>
        Skip to results
      </button>
      <div ref={stickyToolbarSentinelRef} aria-hidden="true" />
      {/* From lg, the toolbar, filter chips and selection bar stay pinned under the navbar. Once scrolled past, the
          same elements condense in place: secondary controls hide (staying mounted) and a compact pager replaces the
          operations. The outer element keeps the expanded height while condensed so nothing below moves; it is
          transparent to the pointer outside the visible bar. Many dialogs and menus are rendered inside the bar
          without a portal, so while one is open the wrapper is lifted above the navbar and every other overlay.
          The lift spells out `[&:has(...)]` because the `has-[...]` variant adds an `:is()` inside `:has()`, and Firefox
          then keeps the lift after a dialog is removed together with the element around it. */}
      <div
        ref={stickyToolbarRef}
        className={`list-page-sticky ${toolbarPinnable ? "lg:sticky lg:z-40 lg:[&:has(.fixed.inset-0,[role=dialog])]:z-[150]" : ""} ${toolbarCondensed ? "list-page-sticky-condensed pointer-events-none" : ""}`}
        style={{
          top: toolbarPinnable ? navHeight : undefined,
          height: toolbarCondensed && expandedToolbarHeight > 0 ? expandedToolbarHeight : undefined,
        }}
      >
        <div
          ref={stickyToolbarBarRef}
          className={toolbarCondensed ? "pointer-events-auto bg-background pb-1 shadow-lg shadow-black/30" : undefined}
        >
          {/* Toolbar - matches standard FilteredListToolbar. From the lg breakpoint it is three sections:
          the title section keeps a reserved minimum width so a changing item range never moves the
          controls, the controls section wraps internally, and the operations stay right-aligned.
          Between sm and lg the title takes its own row above the controls; below sm the controls
          wrapper is display: contents so the phone layout is unchanged. */}
          <div className="list-page-toolbar mx-1 mt-1 flex flex-wrap items-center gap-2 rounded-xl border border-border bg-surface/90 px-3 py-3 shadow-sm shadow-black/20 sm:px-2.5 sm:py-2 lg:flex-nowrap">
            {/* Title + count + byline */}
            <div className="list-page-title-group flex min-w-0 basis-full flex-wrap items-center gap-x-2 gap-y-0.5 pr-2 lg:flex-1 lg:basis-0 lg:min-w-[12rem]">
              <h1 className="text-sm font-semibold text-foreground whitespace-nowrap">{title}</h1>
              <span className="text-xs text-muted hidden sm:inline">
                {summaryPending
                  ? "Loading…"
                  : resolvedLoadState.status === "error"
                    ? "Unavailable"
                    : shownTotalCount > 0
                      ? `${start.toLocaleString()}-${end.toLocaleString()} of ${shownTotalCount.toLocaleString()}${totalCountIsLowerBound ? "+" : ""}`
                      : "0 items"}
              </span>
              <span className="text-xs text-muted sm:hidden">
                {summaryPending
                  ? "…"
                  : resolvedLoadState.status === "error"
                    ? "—"
                    : shownTotalCount > 0
                      ? `${shownTotalCount.toLocaleString()}${totalCountIsLowerBound ? "+" : ""}`
                      : "0"}
              </span>
              {!summaryPending && !toolbarCondensed && metadataByline}
            </div>

            {/* Controls */}
            <div className="list-page-controls flex min-w-0 flex-1 basis-0 flex-wrap items-center gap-2 max-sm:contents lg:flex-initial">
              {/* Search */}
              <ListSearchControl
                ref={searchFormRef}
                query={filter.q}
                onFocusResults={jumpToResults}
                onQueryChange={handleSearchChange}
                placeholder={searchPlaceholder}
                searchMode={searchMode}
                searchModes={searchModes}
                onSearchModeChange={onSearchModeChange}
                className={`list-page-search ${searchModes && searchModes.length > 1 ? "sm:w-[22rem]" : "sm:w-[18rem]"}`}
              />

              {/* Sort */}
              {sortedSortOptions && (
                <MultiSortControl
                  filter={filter}
                  onFilterChange={onFilterChange}
                  options={sortedSortOptions}
                  multiSortKeys={multiSortKeys}
                />
              )}

              {/* Saved filters */}
              {resolvedSavedFilterScope && (
                <SavedFilterMenu
                  onBeginSave={() => searchFormRef.current?.requestSubmit()}
                  mode={resolvedSavedFilterScope}
                  currentFilter={filter}
                  currentObjectFilter={objectFilter}
                  composition={composition}
                  searchMode={searchMode}
                  previewCount={previewCount}
                  currentUIOptions={{ ...savedFilterUIOptions, displayMode, zoomLevel }}
                  onApplyFilter={(nextFilter) => onFilterChange(withSeededRandomSort(filter, nextFilter))}
                  onApplyObjectFilter={onObjectFilterChange}
                  onApplyUIOptions={applySavedFilterUIOptions}
                  criteria={mergedCriteriaDefinitions}
                />
              )}

              {/* Filter button */}
              {mergedCriteriaDefinitions && onObjectFilterChange && (
                <FilterButton
                  activeCount={
                    countActiveObjectFilters(mergedCriteriaDefinitions, editorObjectFilter) + activeExtras.length
                  }
                  onClick={() => {
                    setFilterDialogPreselect(undefined);
                    setFilterDialogExpressionPath(undefined);
                    setFilterDialogInitialView("simple");
                    setFilterDialogOpenAtRoot(true);
                    setFilterDialogOpen(true);
                  }}
                />
              )}

              {/* Display mode */}
              {onDisplayModeChange && availableDisplayModes && (
                <div className={toolbarSegmentClass}>
                  {availableDisplayModes.includes("grid") && (
                    <button
                      onClick={() => onDisplayModeChange("grid")}
                      className={`${toolbarIconButtonClass} ${displayMode === "grid" ? "bg-background/60 text-accent shadow-sm" : ""}`}
                      title="Grid"
                    >
                      <LayoutGrid className="size-4" />
                    </button>
                  )}
                  {availableDisplayModes.includes("list") && (
                    <button
                      onClick={() => onDisplayModeChange("list")}
                      className={`${toolbarIconButtonClass} ${displayMode === "list" ? "bg-background/60 text-accent shadow-sm" : ""}`}
                      title="List"
                    >
                      <List className="size-4" />
                    </button>
                  )}
                  {availableDisplayModes.includes("wall") && (
                    <button
                      onClick={() => onDisplayModeChange("wall")}
                      className={`${toolbarIconButtonClass} ${displayMode === "wall" ? "bg-background/60 text-accent shadow-sm" : ""}`}
                      title="Wall"
                    >
                      <Grid3X3 className="size-4" />
                    </button>
                  )}
                  {availableDisplayModes.includes("research") && (
                    <button
                      onClick={() => onDisplayModeChange("research")}
                      className={`${toolbarIconButtonClass} ${displayMode === "research" ? "bg-background/60 text-accent shadow-sm" : ""}`}
                      title="Research"
                    >
                      <ResearchIcon className="size-4" />
                    </button>
                  )}
                  {availableDisplayModes.includes("tagger") && (
                    <button
                      onClick={() => onDisplayModeChange("tagger")}
                      className={`${toolbarIconButtonClass} ${displayMode === "tagger" ? "bg-background/60 text-accent shadow-sm" : ""}`}
                      title="Tagger"
                    >
                      <Tags className="size-4" />
                    </button>
                  )}
                  {availableDisplayModes.includes("graph") && (
                    <button
                      onClick={() => onDisplayModeChange("graph")}
                      className={`${toolbarIconButtonClass} ${displayMode === "graph" ? "bg-background/60 text-accent shadow-sm" : ""}`}
                      title="Graph/Tree"
                    >
                      <Share2 className="size-4" />
                    </button>
                  )}
                  {availableDisplayModes.includes("byGroup") && (
                    <button
                      onClick={() => onDisplayModeChange("byGroup")}
                      className={`${toolbarIconButtonClass} ${displayMode === "byGroup" ? "bg-background/60 text-accent shadow-sm" : ""}`}
                      title="By Group"
                    >
                      <FolderTree className="size-4" />
                    </button>
                  )}
                  {availableDisplayModes.includes("feed") && (
                    <button
                      onClick={() => onDisplayModeChange("feed")}
                      className={`${toolbarIconButtonClass} ${displayMode === "feed" ? "bg-background/60 text-accent shadow-sm" : ""}`}
                      title="Feed"
                    >
                      <Rows3 className="size-4" />
                    </button>
                  )}
                  {availableDisplayModes.includes("vertical") && (
                    <button
                      onClick={() => onDisplayModeChange("vertical")}
                      className={`${toolbarIconButtonClass} ${displayMode === "vertical" ? "bg-background/60 text-accent shadow-sm" : ""}`}
                      title="Vertical Viewer"
                    >
                      <MonitorPlay className="size-4" />
                    </button>
                  )}
                </div>
              )}

              {/* Per page */}
              <div className={toolbarSegmentClass} hidden={toolbarCondensed} {...condenseHiddenProps}>
                <PageSizeSelect
                  perPage={perPage}
                  allowInfinite={allowInfinitePageSize}
                  infinitePageSize={infinitePageSize}
                  infinitePageSizeOnly={infinitePageSizeOnly}
                  maxPageSize={maxPageSize}
                  onChange={(nextPerPage) =>
                    onFilterChange({
                      ...filter,
                      perPage: maxPageSize == null ? nextPerPage : Math.min(nextPerPage, maxPageSize),
                      page: 1,
                    })
                  }
                />

                {/* Zoom slider (standard card size slider) */}
                {(displayMode === "grid" || displayMode === "list") && (
                  <div className="hidden items-center gap-1 pl-1 md:flex">
                    <ZoomOut className="size-4 text-muted" />
                    <input
                      type="range"
                      min={0}
                      max={cardSizeMaxLevel}
                      step={0.25}
                      value={zoomLevel}
                      onChange={(e) =>
                        setZoomLevel(clampEntityCardSizeLevel(cardSizeEntityType, Number(e.target.value)))
                      }
                      style={
                        { "--range-fill": `${(zoomLevel / Math.max(0.25, cardSizeMaxLevel)) * 100}%` } as CSSProperties
                      }
                      className="themed-range-input h-1 w-16 cursor-pointer sm:w-20"
                      title={`Card size: ${getEntityCardMinWidthPx(cardSizeEntityType, zoomLevel)}px`}
                    />
                    <ZoomIn className="size-4 text-muted" />
                  </div>
                )}

                {displayMode === "wall" && wallColumnCount != null && onWallColumnCountChange && (
                  <WallSizeControl
                    sizeLevel={getWallSizeLevelFromColumnCount(wallColumnCount)}
                    onChange={(sizeLevel) => onWallColumnCountChange(getWallColumnCountFromSizeLevel(sizeLevel))}
                  />
                )}
              </div>
            </div>

            {/* Operations */}
            <div
              className="list-page-operations self-start ml-auto flex flex-wrap items-center justify-end gap-2 sm:ml-0 lg:flex-1 lg:basis-0 lg:min-w-fit"
              hidden={toolbarCondensed}
              {...condenseHiddenProps}
            >
              {vrListSource && onNavigate ? <ViewInVrButton source={vrListSource} onNavigate={onNavigate} /> : null}
              {renderOperations?.()}
              <ExtensionSlot slot="list-page-toolbar-end" context={slotContext} />
              {pageKey && <ExtensionSlot slot={`${pageKey}-list-toolbar-end`} context={slotContext} />}
              {onNew && (
                <button
                  onClick={onNew}
                  className={`${toolbarControlClass} inline-flex items-center bg-accent px-3 text-sm font-medium text-white hover:bg-accent-hover sm:text-xs`}
                >
                  + New
                </button>
              )}
            </div>

            {toolbarCondensed && (
              <div
                className="list-page-condensed-nav self-start ml-auto flex items-center justify-end gap-1 sm:ml-0 lg:flex-1 lg:basis-0 lg:min-w-fit"
                {...condenseOnlyProps}
              >
                {showPagingControls && !infinitePageSize && resolvedLoadState.status !== "error" && totalPages > 1 && (
                  <>
                    <button
                      type="button"
                      onClick={() => goTo(page - 1)}
                      disabled={page <= 1}
                      className={`${toolbarActionClass} disabled:opacity-40`}
                      aria-label="Previous page"
                    >
                      <ChevronLeft className="size-4" />
                    </button>
                    <span className="px-1 text-xs whitespace-nowrap text-secondary tabular-nums">
                      Page <span className="font-semibold text-foreground">{page.toLocaleString()}</span> /{" "}
                      {totalPages.toLocaleString()}
                    </span>
                    <button
                      type="button"
                      onClick={() => goTo(page + 1)}
                      disabled={page >= totalPages}
                      className={`${toolbarActionClass} disabled:opacity-40`}
                      aria-label="Next page"
                    >
                      <ChevronRight className="size-4" />
                    </button>
                  </>
                )}
                <button
                  type="button"
                  onClick={scrollToTop}
                  className={toolbarActionClass}
                  aria-label="Back to top"
                  title="Back to top"
                >
                  <ArrowUp className="size-4" />
                </button>
              </div>
            )}
          </div>

          <div hidden={toolbarCondensed} {...condenseHiddenProps}>
            {/* Active filter tags (criterion badges) */}
            {objectFilter &&
              onObjectFilterChange &&
              mergedCriteriaDefinitions &&
              (Object.keys(editorObjectFilter).length > 0 || activeExtras.length > 0) && (
                <ActiveObjectFilterChips
                  criteriaDefinitions={mergedCriteriaDefinitions}
                  extraChips={activeExtras}
                  objectFilter={editorObjectFilter}
                  customFilterSections={mergedCustomFilterSections}
                  onEdit={(target) => {
                    const key = getFilterChipTargetKey(target);
                    setFilterDialogExpressionPath(target.kind === "expression" ? target.path : undefined);
                    const criterion = mergedCriteriaDefinitions.find(
                      (item) =>
                        item.id === key ||
                        item.filterKey === key ||
                        item.secondaryFilterKey === key ||
                        item.auxiliaryToggleKey === key,
                    );
                    const customSection =
                      target.kind === "root"
                        ? mergedCustomFilterSections?.find((section) => section.filterKey === key)
                        : undefined;
                    setFilterDialogPreselect(
                      target.kind === "expression"
                        ? target.criterionId
                          ? {
                              criterionId: target.criterionId,
                              relatedFacet: target.relatedFacet ?? (target.nestedCriterionId ? "criterion" : "mode"),
                              nestedCriterionId: target.nestedCriterionId,
                            }
                          : undefined
                        : target.kind === "related"
                          ? {
                              criterionId: criterion?.id ?? key,
                              relatedFacet: target.facet,
                              nestedCriterionId: target.nestedCriterionId,
                            }
                          : (customSection?.id ?? criterion?.id ?? key),
                    );
                    setFilterDialogInitialView(
                      key === "_filterExpression" && target.kind !== "expression" ? "advanced" : "simple",
                    );
                    setFilterDialogOpenAtRoot(false);
                    setFilterDialogOpen(true);
                  }}
                  onRemove={(target) => {
                    const key = getFilterChipTargetKey(target);
                    if (pageKey) {
                      trackInteraction({
                        hostType: "collection",
                        kind: "filterClear",
                        meta: { pageKey, source: "filterChip", criteriaKeys: [key] },
                      });
                    }
                    const next = removeObjectFilterChipTarget(editorObjectFilter, mergedCriteriaDefinitions, target);
                    onObjectFilterChange(fromEditor(next));
                    onFilterChange({ ...filter, page: 1 });
                  }}
                  onClearAll={
                    showClearAllObjectFilters
                      ? () => {
                          if (pageKey) {
                            trackInteraction({
                              hostType: "collection",
                              kind: "filterClear",
                              meta: { pageKey, source: "filterChip", clearedAll: true },
                            });
                          }
                          extraFilterChips?.forEach((chip) => chip.onRemove());
                          onObjectFilterChange({});
                          onFilterChange({ ...filter, page: 1 });
                        }
                      : undefined
                  }
                />
              )}

            {/* A full-width `<pageKey>-list-row` slot below the toolbar — separate from the toolbar-end slots, which
          sit in the right-aligned operations group and cannot host a row. Empty (no extension) renders nothing. */}
            {pageKey && <ExtensionSlot slot={`${pageKey}-list-row`} context={slotContext} />}
          </div>

          {/* Selection bar. Below lg, once it scrolls up under the navbar it docks at the bottom of the screen: the same
              element moves (so the actions and their dialogs keep their state) while the anchor holds its place. The
              dock sits below the navbar, but is lifted above every overlay while one of its dialogs is open. */}
          {showSelectionBar && (
            <div
              ref={selectionBarAnchorRef}
              // flow-root keeps the bar's top margin inside the anchor, so the held height includes it.
              className="list-page-selection-anchor flow-root"
              style={selectionBarDocked ? { height: selectionBarAnchorHeight } : undefined}
            >
              <div
                ref={selectionBarRef}
                role="group"
                aria-label="Selection actions"
                className={
                  selectionBarDocked
                    ? "list-page-selection-dock fixed inset-x-3 bottom-[calc(env(safe-area-inset-bottom)+0.75rem)] z-[45] flex flex-col gap-1.5 rounded-2xl border border-border bg-background px-3 py-2 shadow-2xl shadow-black/60 [&:has(.fixed.inset-0,[role=dialog])]:z-[150]"
                    : "grid grid-cols-1 items-center gap-2 bg-card/80 border border-border rounded-lg px-3 py-1.5 mx-1 mt-1 sm:grid-cols-[1fr_auto_1fr]"
                }
              >
                <div className="flex min-w-0 flex-wrap items-center gap-x-2 text-xs text-secondary">
                  {onSelectNone && (
                    <button
                      type="button"
                      onClick={onSelectNone}
                      hidden={!selectionBarDocked}
                      className={`${toolbarIconButtonClass} -ml-1.5`}
                      aria-label="Clear selection"
                      title="Clear selection"
                    >
                      <X className="h-4 w-4" />
                    </button>
                  )}
                  <span className={selectionBarDocked ? "text-sm font-semibold text-foreground" : undefined}>
                    {selectedIds!.size} selected
                  </span>
                  {selectionMetadata}
                </div>
                <div
                  className={
                    selectionBarDocked
                      ? "-mx-1 flex flex-nowrap items-center gap-3 overflow-x-auto px-1 py-1 [&>*]:shrink-0 [&>button]:min-h-10"
                      : "flex flex-wrap items-center justify-center gap-3"
                  }
                >
                  {onSelectAll && (
                    <button
                      onClick={onSelectAll}
                      disabled={selectAllPending}
                      className="text-xs text-accent hover:underline disabled:cursor-not-allowed disabled:opacity-60"
                    >
                      {selectAllPending ? "Selecting..." : selectAllLabel}
                    </button>
                  )}
                  {onSelectAllMatching && (
                    <button
                      onClick={onSelectAllMatching}
                      disabled={selectAllMatchingPending}
                      className="text-xs text-accent hover:underline disabled:cursor-not-allowed disabled:opacity-60"
                    >
                      {selectAllMatchingPending ? "Selecting..." : selectAllMatchingLabel}
                    </button>
                  )}
                  {onInvertSelection && (
                    <button onClick={onInvertSelection} className="text-xs text-secondary hover:text-foreground">
                      Invert
                    </button>
                  )}
                  {onSelectNone && (
                    <button
                      onClick={onSelectNone}
                      hidden={selectionBarDocked}
                      className="text-xs text-secondary hover:text-foreground"
                    >
                      Deselect all
                    </button>
                  )}
                  {selectionActions}
                </div>
                {!selectionBarDocked && <div className="hidden sm:block" aria-hidden="true" />}
              </div>
            </div>
          )}
        </div>
      </div>

      {showInfiniteAutoScrollControls && <AutoScrollControls autoScrollContainerRef={autoScrollContainerRef} />}

      {/* Top pager: rendered outside the load gate so it survives page changes */}
      {showPagingControls && resolvedLoadState.status !== "error" && totalPages > 1 && (
        <div className="mx-1 mt-1 flex flex-wrap items-center justify-center gap-1 py-1">
          <PaginationControls page={page} totalPages={totalPages} goTo={goTo} />
        </div>
      )}

      {/* Results */}
      <QueryState
        state={resultsState}
        loading={
          <div role="status" aria-label={`Loading ${title}`} className="flex h-64 items-center justify-center">
            <div className="h-8 w-8 animate-spin rounded-full border-b-2 border-accent" />
          </div>
        }
        errorTitle={`Could not load ${title}`}
        errorClassName="mx-1 mt-3"
      >
        <>
          <ListPageCardSizeContext.Provider value={cardSizeContextValue}>
            <div
              aria-busy={reloading || undefined}
              ref={resultsRef}
              tabIndex={-1}
              aria-label={title + " results"}
              role="region"
              {...resultListProps}
              onFocus={(event) => {
                const item = resultItem(event.target);
                if (item) previousResult.current = item;
              }}
              className="list-page-content pt-3"
              style={{ "--card-min-width": `${cardMinWidthPx}px` } as React.CSSProperties}
            >
              {reloading && <span role="status" aria-label={`Loading ${title} page ${page}`} className="sr-only" />}
              {resultsChildren}
              {infinitePageSize && infiniteScroll && !contentOwnsInfiniteLoading && (
                <InfiniteScrollSentinel
                  hasMore={Boolean(infiniteScroll.hasNextPage)}
                  isLoading={Boolean(infiniteScroll.isFetchingNextPage)}
                  onLoadMore={infiniteScroll.onLoadMore}
                  loadedCount={infiniteScroll.loadedCount}
                  totalCount={infiniteScroll.totalCount}
                />
              )}
            </div>
          </ListPageCardSizeContext.Provider>
          {showPagingControls && totalPages > 1 && (
            <div className="flex flex-wrap items-center justify-center gap-1 py-4">
              <PaginationControls page={page} totalPages={totalPages} goTo={goTo} />
            </div>
          )}
        </>
      </QueryState>

      {/* Filter Dialog */}
      {mergedCriteriaDefinitions && onObjectFilterChange && (
        <FilterDialog
          open={filterDialogOpen}
          onClose={() => {
            setFilterDialogOpen(false);
            setFilterDialogPreselect(undefined);
            setFilterDialogInitialView("simple");
            setFilterDialogExpressionPath(undefined);
            setFilterDialogOpenAtRoot(false);
          }}
          criteria={mergedCriteriaDefinitions}
          activeFilter={editorObjectFilter}
          customSections={mergedCustomFilterSections}
          supportsFilterExpressions={supportsFilterExpressions}
          previewContext={[filter.q, groups]}
          validateDraft={
            groups.length
              ? (draft) =>
                  draft.derivedSpanQuery
                    ? "Remove combined filters before generating new spans."
                    : withinExpressionLimits(fromEditor(draft))
                      ? undefined
                      : "Too many conditions or nested groups with the selected saved filters."
              : undefined
          }
          previewCount={previewCount ? (draft, signal) => previewCount(fromEditor(draft), signal) : undefined}
          subjectLabel={title.toLowerCase()}
          onApply={(f) => {
            if (pageKey) {
              trackInteraction({
                hostType: "collection",
                kind: Object.keys(f).length === 0 ? "filterClear" : "filterApply",
                meta: {
                  pageKey,
                  source: "filterDialog",
                  criteriaKeys: Object.keys(f),
                },
              });
            }
            onObjectFilterChange(fromEditor(f));
            onFilterChange({ ...filter, page: 1 });
          }}
          preselectCriterion={filterDialogPreselect}
          initialView={filterDialogInitialView}
          initialExpressionPath={filterDialogExpressionPath}
          openAtRoot={filterDialogOpenAtRoot}
        />
      )}

      {/* Keeps the last rows and the bottom pager clear of the docked selection bar. A trailing spacer rather than
          padding on the list, which would stop scroll anchoring from correcting the jump when the selection clears. */}
      {selectionBarDocked && <div aria-hidden="true" style={{ height: selectionBarDockHeight + 24 }} />}
    </div>
  );
}
