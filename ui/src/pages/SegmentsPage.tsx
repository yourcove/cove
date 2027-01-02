import { listSelectionScope } from "../components/listSelectionScope";
import { toolbarActionClass, toolbarInsetClass, toolbarSegmentClass } from "../components/listToolbarStyles";
import { useCallback, useEffect, useMemo, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { FolderOpen, Loader2, Play, Trash2 } from "lucide-react";
import { videos, segmentLibrary, segmentSpans } from "../api/client";
import { useAuth } from "../auth/AuthContext";
import { canDeleteEntity, canReadEntity, canWriteEntity } from "../auth/visibility";
import { AddToGroupDialog, type AddToGroupEntry } from "../components/AddToGroupDialog";
import { ConfirmDialog } from "../components/ConfirmDialog";
import { MediaAggregateMetadata } from "../components/MediaAggregateMetadata";
import { ListPage } from "../components/ListPage";
import { getDefaultFilter } from "../components/SavedFilterMenu";
import { useMultiSelect } from "../hooks/useMultiSelect";
import { usePaginatedInfiniteQuery } from "../hooks/usePaginatedInfiniteQuery";
import { createDerivedSpanCustomFilterSection } from "./segments/derivedQueryCriterion";
import { RawSegmentIcon, SegmentIcon } from "../components/segmentViewIcons";
import {
  readRawSegmentIdsFromUrl,
  readSegmentsPageContentView,
  createSegmentCriteria,
} from "./segments/segmentCriteriaDefinitions";
import {
  buildSpanTitle,
  formatDerivedQueryName,
  formatKindLabel,
  formatSourceLabel,
  hasDerivedQueryNames,
} from "./segments/segmentDisplayUtils";
import { useDerivedOperandNameMaps } from "./segments/useDerivedOperandNameMaps";
import { useSegmentDisplayProfiles, useSegmentsQueryInputs } from "./segments/useSegmentsQueryInputs";
import {
  DEFAULT_SEGMENT_FILTER,
  readSegmentsListDefaults,
  segmentFilterMode,
  useSegmentsListUrlState,
} from "./segments/segmentsListState";
import { SegmentsPageList } from "./segments/SegmentsPageList";
import { SegmentsViewSettings } from "./segments/SegmentsViewSettings";
import {
  buildSpanSearchRequest,
  toDerivedSpanItem,
  useDerivedSpansQuery,
  useDerivedSpansCountQuery,
} from "./segments/useDerivedSpansQuery";
import { buildSegmentFilteredQuery, useRawSegmentsQuery } from "./segments/useRawSegmentsQuery";
import type { DerivedSpanItem, RawSegmentItem, SegmentsPageContentView } from "./segments/types";
import { LOCATION_CHANGE_EVENT, buildCurrentUrl, navigateToUrl } from "../router/location";
import { getLoadError } from "../utils/queryLoadState";
import { RAW_SEGMENT_SORT_OPTIONS } from "../components/segmentSortOptions";

interface Props {
  onNavigate: (r: any) => void;
}

const DERIVED_SPAN_SORT_OPTIONS = [
  { value: "random", label: "Random" },
  { value: "updated_at", label: "Video Updated" },
  { value: "created_at", label: "Video Created" },
  { value: "title", label: "Video Title" },
  { value: "span_start", label: "Segment Start" },
  { value: "span_end", label: "Segment End" },
  { value: "span_duration", label: "Segment Duration" },
  { value: "segment_confidence", label: "Segment Confidence" },
  { value: "segment_kind", label: "Segment Kind" },
  { value: "segment_source_key", label: "Segment Source" },
  { value: "segment_source_run_id", label: "Segment Source Run" },
  { value: "segment_tag_name", label: "Segment Tag" },
  { value: "segment_performer", label: "Segment Performer" },
  { value: "segment_ref", label: "Segment Reference" },
  { value: "segment_created_at", label: "Segment Created" },
  { value: "segment_updated_at", label: "Segment Updated" },
  { value: "host_title", label: "Host Title" },
  { value: "host_type", label: "Host Type" },
  { value: "host_id", label: "Host ID" },
  { value: "segment_count", label: "Segment Count" },
];

async function fetchAllSegmentPages<TItem>(
  queryPage: (page: number, perPage: number) => Promise<{ items: TItem[]; totalCount: number }>,
  chunkSize = 1000,
) {
  const items: TItem[] = [];
  let page = 1;
  let totalCount: number | undefined;

  while (totalCount == null || items.length < totalCount) {
    const response = await queryPage(page, chunkSize);
    totalCount = response.totalCount;
    items.push(...response.items);
    if (response.items.length === 0) break;
    page += 1;
  }

  return items;
}

export function SegmentsPage({ onNavigate }: Props) {
  const queryClient = useQueryClient();
  const initialContentView = useMemo(() => readSegmentsPageContentView(), []);
  const defaultState = useMemo(() => readSegmentsListDefaults(initialContentView), [initialContentView]);
  const { filter, setFilter, objectFilter, setObjectFilter, displayMode, setDisplayMode, replaceState } =
    useSegmentsListUrlState("segments", defaultState);
  const { hasPermission } = useAuth();
  const canReadVideos = canReadEntity("video", hasPermission);
  const canReadFaces = canReadEntity("face", hasPermission);
  const canWriteGroups = canWriteEntity("group", hasPermission);
  const canDeleteSegments = canDeleteEntity("segment", hasPermission);
  const [showAddToGroup, setShowAddToGroup] = useState(false);
  const [confirmRawDelete, setConfirmRawDelete] = useState(false);
  const [activeProfileId, setActiveProfileId] = useState<number | undefined>(defaultState.profileId);
  const [contentView, setContentView] = useState<SegmentsPageContentView>(initialContentView);
  const [rawSegmentIds, setRawSegmentIds] = useState<number[]>(() => readRawSegmentIdsFromUrl());
  // What the raw view was restricted from, for its chip. Only known when the restriction came from a span row
  // on this page: a URL carrying rawIds alone falls back to counting them.
  const [rawRestrictionSource, setRawRestrictionSource] = useState<{ ids: string; label: string } | null>(null);
  const [selectAllMatchingPending, setSelectAllMatchingPending] = useState(false);
  const [selectedMatchingItems, setSelectedMatchingItems] = useState<{
    view: SegmentsPageContentView;
    spans: DerivedSpanItem[];
    raw: RawSegmentItem[];
  } | null>(null);

  const isRawView = contentView === "raw";
  const {
    videoTitle,
    videoSelection,
    videoTagIds,
    videoTagDepth,
    derivedSpanQueryFilter,
    combinedRawSegmentFilter,
    q,
    sort,
    direction,
    seed,
    selectedVideoQueries,
    performerFaceQueries,
    performerFaceQueriesLoading,
    selectedVideosLoading,
    appliedQuery,
    derivedQueryDescriptor,
    derivedQueryEnabled,
  } = useSegmentsQueryInputs({ filter, objectFilter, isRawView, activeProfileId });
  const derivedOperandNameMaps = useDerivedOperandNameMaps(derivedSpanQueryFilter.operands);
  const infinitePageSize = filter.perPage === 0;
  const defaultPerPage = defaultState.filter.perPage ?? 24;
  const perPage = infinitePageSize ? defaultPerPage : (filter.perPage ?? defaultPerPage);
  const pageNumber = filter.page ?? 1;
  const sortOptions = isRawView ? RAW_SEGMENT_SORT_OPTIONS : DERIVED_SPAN_SORT_OPTIONS;

  const sourceOptionsQuery = useQuery({
    queryKey: ["segments-page", "filter", "source-keys"],
    queryFn: () => segmentLibrary.distinctSourceKeys(),
    staleTime: 60_000,
  });
  const kindOptionsQuery = useQuery({
    queryKey: ["segments-page", "filter", "kinds"],
    queryFn: () => segmentLibrary.distinctKinds(),
    staleTime: 60_000,
  });
  const segmentCriteria = useMemo(
    () =>
      createSegmentCriteria({
        sourceOptions: [
          { value: "derived", label: "Derived" },
          ...(sourceOptionsQuery.data ?? []).map((option) => ({
            value: option.value,
            label: formatSourceLabel(option.value),
          })),
        ],
        kindOptions: [
          { value: "union", label: "Union" },
          { value: "intersection", label: "Intersection" },
          { value: "difference", label: "Difference" },
          ...(kindOptionsQuery.data ?? []).map((option) => ({
            value: option.value,
            label: formatKindLabel(option.value),
          })),
        ],
      }),
    [kindOptionsQuery.data, sourceOptionsQuery.data],
  );

  useEffect(() => {
    const syncContentView = () => {
      setContentView(readSegmentsPageContentView());
      setRawSegmentIds(readRawSegmentIdsFromUrl());
    };

    window.addEventListener("popstate", syncContentView);
    window.addEventListener(LOCATION_CHANGE_EVENT, syncContentView);

    return () => {
      window.removeEventListener("popstate", syncContentView);
      window.removeEventListener(LOCATION_CHANGE_EVENT, syncContentView);
    };
  }, []);

  const updateContentView = useCallback((nextView: SegmentsPageContentView, nextRawSegmentIds?: number[]) => {
    const params = new URLSearchParams(window.location.search);
    if (nextView === "raw") {
      params.set("segmentsView", "raw");
    } else {
      params.delete("segmentsView");
    }

    const normalizedRawIds = Array.from(
      new Set((nextRawSegmentIds ?? []).filter((value) => Number.isInteger(value) && value > 0)),
    );
    if (normalizedRawIds.length > 0) {
      params.set("rawIds", normalizedRawIds.join(","));
    } else {
      params.delete("rawIds");
    }

    navigateToUrl(buildCurrentUrl(window.location.pathname, params), { replace: true });
  }, []);

  const clearRawSegmentRestriction = useCallback(() => {
    setRawRestrictionSource(null);
    updateContentView("raw");
  }, [updateContentView]);

  const switchContentView = useCallback(
    (nextView: SegmentsPageContentView, nextRawSegmentIds?: number[], sourceLabel?: string) => {
      if (nextView === contentView && nextRawSegmentIds == null) {
        // Choosing the raw view again while it is restricted to a span's segments lifts the restriction.
        if (nextView === "raw" && rawSegmentIds.length > 0) clearRawSegmentRestriction();
        return;
      }

      setRawRestrictionSource(
        nextRawSegmentIds && sourceLabel
          ? { ids: Array.from(new Set(nextRawSegmentIds)).join(","), label: sourceLabel }
          : null,
      );
      const saved = getDefaultFilter(segmentFilterMode(nextView));
      const savedDisplayMode = saved?.uiOptions?.displayMode;
      replaceState({
        filter: { ...(saved?.findFilter ?? DEFAULT_SEGMENT_FILTER), page: 1 },
        objectFilter: saved?.objectFilter ?? {},
        displayMode: savedDisplayMode === "list" ? "list" : "grid",
      });
      setActiveProfileId(typeof saved?.uiOptions?.profileId === "number" ? saved.uiOptions.profileId : undefined);
      updateContentView(nextView, nextRawSegmentIds);
    },
    [clearRawSegmentRestriction, contentView, rawSegmentIds.length, replaceState, updateContentView],
  );

  const rawRestrictionChips = useMemo(() => {
    if (!isRawView || rawSegmentIds.length === 0) return undefined;
    const source = rawRestrictionSource?.ids === rawSegmentIds.join(",") ? rawRestrictionSource.label : undefined;
    return [
      {
        key: "rawIds",
        label: source ? "From span" : "Raw segments",
        value: source ?? `${rawSegmentIds.length} selected raw segment${rawSegmentIds.length === 1 ? "" : "s"}`,
        onRemove: clearRawSegmentRestriction,
      },
    ];
  }, [clearRawSegmentRestriction, isRawView, rawRestrictionSource, rawSegmentIds]);

  const { profilesQuery, availableProfiles } = useSegmentDisplayProfiles(!isRawView);

  // Fall back to the default (or first) profile when the active one is unset or no longer available.
  if (
    availableProfiles.length > 0 &&
    !(activeProfileId != null && availableProfiles.some((profile) => profile.id === activeProfileId))
  ) {
    setActiveProfileId(availableProfiles.find((profile) => profile.isDefault)?.id ?? availableProfiles[0].id);
  }

  const rawQueryEnabled = isRawView;

  const queryDerivedSpansPage = useCallback(
    async (page: number, pageSize: number) => {
      if (activeProfileId == null) {
        return { items: [], totalCount: 0, page, perPage: pageSize };
      }

      const request = buildSpanSearchRequest({
        activeProfileId,
        pageNumber: page,
        perPage: pageSize,
        q,
        videoTitle,
        videoTagIds,
        videoTagDepth,
        sort,
        direction,
        seed,
        includeVideoIds: videoSelection.includeIds,
        excludeVideoIds: videoSelection.excludeIds,
        appliedQuery,
        rawFilter: combinedRawSegmentFilter,
      });
      const response = await segmentSpans.search(request);

      return {
        // Carried on the page so the notice belongs to the data shown, whichever query it came from.
        pendingVideoCount: response.pendingVideoCount ?? 0,
        items: response.items.map((item) => toDerivedSpanItem(item, request.derivedQuery, derivedQueryDescriptor)),
        // The search endpoint reports totalCount=-1 when it served the page via early termination. Map it
        // to a value that lets the infinite loader's getNextPageParam continue iff there's more (the exact
        // total for display comes from the separate cached count query).
        totalCount:
          response.totalCount >= 0
            ? response.totalCount
            : response.hasMore
              ? page * pageSize + 1
              : (page - 1) * pageSize + response.items.length,
        page: response.page,
        perPage: response.perPage,
      };
    },
    [
      activeProfileId,
      appliedQuery,
      combinedRawSegmentFilter,
      derivedQueryDescriptor,
      direction,
      q,
      seed,
      videoSelection.excludeIds,
      videoSelection.includeIds,
      videoTagDepth,
      videoTagIds,
      videoTitle,
      sort,
    ],
  );

  const queryRawSegmentsPage = useCallback(
    async (page: number, pageSize: number) => {
      const response = await segmentLibrary.findFiltered(
        buildSegmentFilteredQuery({
          pageNumber: page,
          perPage: pageSize,
          q,
          videoTitle,
          videoTagIds,
          videoTagDepth,
          sort,
          direction,
          seed,
          includeVideoIds: videoSelection.includeIds,
          excludeVideoIds: videoSelection.excludeIds,
          rawSegmentIds,
          rawFilter: combinedRawSegmentFilter,
        }),
      );

      return {
        items: response.items.map((item) => ({
          ...item,
          key: `segment:${item.id}`,
          videoId: item.hostId,
          videoTitle: item.hostTitle?.trim() || `Video #${item.hostId}`,
        })),
        totalCount: response.totalCount,
        page: response.page,
        perPage: response.perPage,
      };
    },
    [
      combinedRawSegmentFilter,
      direction,
      q,
      rawSegmentIds,
      seed,
      videoSelection.excludeIds,
      videoSelection.includeIds,
      videoTagDepth,
      videoTagIds,
      videoTitle,
      sort,
    ],
  );

  const segmentsWindowQuery = useDerivedSpansQuery({
    activeProfileId,
    pageNumber,
    perPage,
    q,
    videoTitle,
    videoTagIds,
    videoTagDepth,
    sort,
    direction,
    seed,
    includeVideoIds: videoSelection.includeIds,
    excludeVideoIds: videoSelection.excludeIds,
    appliedQuery,
    derivedQueryDescriptor: appliedQuery != null ? derivedQueryDescriptor : undefined,
    rawFilter: combinedRawSegmentFilter,
    enabled: derivedQueryEnabled && !infinitePageSize,
  });

  // The exact span total resolves every span the filters reach, which on a large library takes far
  // longer than the page itself, so it is only fetched when asked for. Changing the filters forgets the
  // request; a total the page already knows (it resolved the whole scope) needs no request at all.
  const spanCountKey = JSON.stringify([
    activeProfileId,
    q,
    videoTitle,
    videoTagIds,
    videoTagDepth,
    videoSelection.includeIds,
    videoSelection.excludeIds,
    appliedQuery ?? null,
    combinedRawSegmentFilter,
  ]);
  const [spanCountRequestedFor, setSpanCountRequestedFor] = useState<string | null>(null);
  const spanCountRequested = spanCountRequestedFor === spanCountKey;
  const spansCountQuery = useDerivedSpansCountQuery({
    activeProfileId,
    pageNumber,
    perPage,
    q,
    videoTitle,
    videoTagIds,
    videoTagDepth,
    sort,
    direction,
    seed,
    includeVideoIds: videoSelection.includeIds,
    excludeVideoIds: videoSelection.excludeIds,
    appliedQuery,
    derivedQueryDescriptor: appliedQuery != null ? derivedQueryDescriptor : undefined,
    rawFilter: combinedRawSegmentFilter,
    enabled: derivedQueryEnabled && spanCountRequested,
  });

  const rawSegmentsQuery = useRawSegmentsQuery({
    pageNumber,
    perPage,
    q,
    videoTitle,
    videoTagIds,
    videoTagDepth,
    sort,
    direction,
    seed,
    includeVideoIds: videoSelection.includeIds,
    excludeVideoIds: videoSelection.excludeIds,
    rawSegmentIds,
    rawFilter: combinedRawSegmentFilter,
    enabled: rawQueryEnabled && !infinitePageSize,
  });

  const rawAggregateQuery = useRawSegmentsQuery({
    pageNumber: 1,
    perPage: 1,
    q,
    videoTitle,
    videoTagIds,
    videoTagDepth,
    sort: "updated_at",
    direction: "desc",
    seed: undefined,
    includeVideoIds: videoSelection.includeIds,
    excludeVideoIds: videoSelection.excludeIds,
    rawSegmentIds,
    rawFilter: combinedRawSegmentFilter,
    enabled: rawQueryEnabled,
    includeAggregate: true,
  });

  const derivedInfiniteQuery = usePaginatedInfiniteQuery<DerivedSpanItem>({
    queryKey: [
      "segments-page",
      "search",
      "infinite",
      activeProfileId,
      q,
      videoTitle,
      videoTagIds.join(","),
      videoTagDepth,
      sort,
      direction,
      seed,
      videoSelection.includeIds.join(","),
      videoSelection.excludeIds.join(","),
      appliedQuery ?? null,
      combinedRawSegmentFilter,
    ],
    queryFn: queryDerivedSpansPage,
    enabled: derivedQueryEnabled && infinitePageSize,
    chunkSize: defaultPerPage,
  });

  const rawInfiniteQuery = usePaginatedInfiniteQuery<RawSegmentItem>({
    queryKey: [
      "segments-page",
      "raw",
      "infinite",
      q,
      videoTitle,
      videoTagIds.join(","),
      videoTagDepth,
      sort,
      direction,
      seed,
      videoSelection.includeIds.join(","),
      videoSelection.excludeIds.join(","),
      rawSegmentIds.join(","),
      combinedRawSegmentFilter,
    ],
    queryFn: queryRawSegmentsPage,
    enabled: rawQueryEnabled && infinitePageSize,
    chunkSize: defaultPerPage,
  });

  const {
    fetchNextPage: fetchNextRawPage,
    hasNextPage: rawHasNextPage,
    isFetchingNextPage: rawIsFetchingNextPage,
  } = rawInfiniteQuery;
  const {
    fetchNextPage: fetchNextDerivedPage,
    hasNextPage: derivedHasNextPage,
    isFetchingNextPage: derivedIsFetchingNextPage,
  } = derivedInfiniteQuery;
  const loadMoreSegments = useCallback(() => {
    if (isRawView) {
      if (rawHasNextPage && !rawIsFetchingNextPage) {
        void fetchNextRawPage();
      }
      return;
    }

    if (derivedHasNextPage && !derivedIsFetchingNextPage) {
      void fetchNextDerivedPage();
    }
  }, [
    derivedHasNextPage,
    derivedIsFetchingNextPage,
    fetchNextDerivedPage,
    fetchNextRawPage,
    isRawView,
    rawHasNextPage,
    rawIsFetchingNextPage,
  ]);

  const spanItems = infinitePageSize ? derivedInfiniteQuery.items : (segmentsWindowQuery.data?.items ?? []);
  const rawItems = infinitePageSize ? rawInfiniteQuery.items : (rawSegmentsQuery.data?.items ?? []);
  const items = isRawView ? rawItems : spanItems;
  // Spans: prefer the exact cached count; until it arrives, fall back to the page response's own total
  // (exact when the whole scope was resolved, -1 on the fast path) and finally to a provisional total
  // that keeps the pager's "next" enabled while there's more. The exact value replaces it on arrival.
  const spansPageTotal = infinitePageSize
    ? derivedInfiniteQuery.totalCount
    : (segmentsWindowQuery.data?.totalCount ?? 0);
  const spansHasMore = !infinitePageSize && (segmentsWindowQuery.data?.hasMore ?? false);
  // Stored spans are built in the background after an upgrade, a profile change or a bulk import.
  const spansPendingVideoCount = isRawView
    ? 0
    : infinitePageSize
      ? ((derivedInfiniteQuery.data?.pages.at(-1) as { pendingVideoCount?: number } | undefined)?.pendingVideoCount ??
        0)
      : (segmentsWindowQuery.data?.pendingVideoCount ?? 0);
  const spansTotalCount =
    spansCountQuery.data?.totalCount ??
    (spansPageTotal >= 0 ? spansPageTotal : pageNumber * perPage + (spansHasMore ? perPage : 0));
  const spansTotalUnknown = !isRawView && spansCountQuery.data == null && spansPageTotal < 0;
  const totalCount = isRawView
    ? infinitePageSize
      ? rawInfiniteQuery.totalCount
      : (rawSegmentsQuery.data?.totalCount ?? 0)
    : spansTotalCount;
  const selectionItems: Array<{ id: string | number }> = items;

  const isLoading =
    (!isRawView && profilesQuery.isLoading) ||
    (!isRawView && videoSelection.includeIds.length > 0 ? selectedVideosLoading : false) ||
    (!isRawView && performerFaceQueriesLoading) ||
    (isRawView
      ? infinitePageSize
        ? rawInfiniteQuery.isLoading
        : rawSegmentsQuery.isLoading
      : infinitePageSize
        ? derivedInfiniteQuery.isLoading
        : segmentsWindowQuery.isLoading);
  const prerequisiteError = !isRawView
    ? ([profilesQuery, ...selectedVideoQueries, ...performerFaceQueries]
        .map((query) => getLoadError(query.data, query.error))
        .find((error) => error != null) ?? null)
    : null;
  const activeListError = isRawView
    ? infinitePageSize
      ? getLoadError(rawInfiniteQuery.data, rawInfiniteQuery.error)
      : getLoadError(rawSegmentsQuery.data, rawSegmentsQuery.error)
    : infinitePageSize
      ? getLoadError(derivedInfiniteQuery.data, derivedInfiniteQuery.error)
      : getLoadError(segmentsWindowQuery.data, segmentsWindowQuery.error);
  const firstQueryError = prerequisiteError ?? activeListError ?? undefined;

  const retryFailedQueries = useCallback(() => {
    if (profilesQuery.isError) void profilesQuery.refetch();
    selectedVideoQueries.forEach((query) => {
      if (query.isError) void query.refetch();
    });
    performerFaceQueries.forEach((query) => {
      if (query.isError) void query.refetch();
    });
    if (isRawView) {
      void (infinitePageSize ? rawInfiniteQuery.refetch() : rawSegmentsQuery.refetch());
    } else {
      void (infinitePageSize ? derivedInfiniteQuery.refetch() : segmentsWindowQuery.refetch());
    }
  }, [
    derivedInfiniteQuery,
    infinitePageSize,
    isRawView,
    performerFaceQueries,
    profilesQuery,
    rawInfiniteQuery,
    rawSegmentsQuery,
    segmentsWindowQuery,
    selectedVideoQueries,
  ]);

  useEffect(() => {
    if (infinitePageSize) {
      return;
    }

    if (totalCount === 0) {
      return;
    }

    const totalPages = Math.max(1, Math.ceil(totalCount / perPage));
    if (pageNumber <= totalPages) {
      return;
    }

    setFilter({
      ...filter,
      page: totalPages,
    });
  }, [filter, infinitePageSize, pageNumber, perPage, setFilter, totalCount]);

  const selectionResetKey = useMemo(
    () =>
      JSON.stringify({
        contentView,
        filter: { ...filter, page: undefined },
        objectFilter,
        activeProfileId,
        appliedQuery,
        rawSegmentIds,
      }),
    [activeProfileId, appliedQuery, contentView, filter, objectFilter, rawSegmentIds],
  );
  const { selectedIds, toggle, selectAll, selectIds, selectNone, invertSelection } = useMultiSelect(selectionItems, {
    preserveOnItemsChange: infinitePageSize,
    resetKey: selectionResetKey,
  });
  const selecting = selectedIds.size > 0;
  const spanSelectionItems = selectedMatchingItems?.view === "spans" ? selectedMatchingItems.spans : spanItems;
  const rawSelectionItems = selectedMatchingItems?.view === "raw" ? selectedMatchingItems.raw : rawItems;
  const selectedEntries = useMemo<AddToGroupEntry[]>(
    () =>
      spanSelectionItems
        .filter((item) => selectedIds.has(item.id))
        .map((item) => ({
          key: item.key,
          videoId: item.videoId,
          spanKey: item.span.spanKey,
          // A group keeps this title as a snapshot, so it stays the distinguishing stored title rather than a
          // current display name such as "Unnamed face".
          title: buildSpanTitle(item.span, item.videoTitle),
          profileId: item.profileId,
          derivedQuery: item.derivedQuery,
        })),
    [selectedIds, spanSelectionItems],
  );
  const selectedRawSegments = useMemo(
    () => rawSelectionItems.filter((item) => selectedIds.has(item.id)),
    [rawSelectionItems, selectedIds],
  );
  const selectedDuration = useMemo(
    () =>
      isRawView
        ? selectedRawSegments.reduce(
            (total, item) => total + Math.max(0, (item.endSec ?? item.startSec) - item.startSec),
            0,
          )
        : spanSelectionItems
            .filter((item) => selectedIds.has(item.id))
            .reduce((total, item) => total + Math.max(0, item.span.endSec - item.span.startSec), 0),
    [isRawView, selectedIds, selectedRawSegments, spanSelectionItems],
  );
  const handleSelectNone = useCallback(() => {
    setSelectedMatchingItems(null);
    selectNone();
  }, [selectNone]);
  const handleSelectAllMatching = useCallback(async () => {
    setSelectAllMatchingPending(true);
    try {
      if (isRawView) {
        const allRawItems = await fetchAllSegmentPages(queryRawSegmentsPage);
        setSelectedMatchingItems({ view: "raw", spans: [], raw: allRawItems });
        selectIds(allRawItems.map((item) => item.id));
      } else {
        const allSpanItems = await fetchAllSegmentPages(queryDerivedSpansPage);
        setSelectedMatchingItems({ view: "spans", spans: allSpanItems, raw: [] });
        selectIds(allSpanItems.map((item) => item.id));
      }
    } finally {
      setSelectAllMatchingPending(false);
    }
  }, [isRawView, queryDerivedSpansPage, queryRawSegmentsPage, selectIds]);

  const rawDeleteMutation = useMutation({
    mutationFn: async (segmentsToDelete: RawSegmentItem[]) => {
      for (const segment of segmentsToDelete) {
        await videos.segments.delete(segment.hostId, segment.id);
      }
    },
    onSuccess: async (_result, segmentsToDelete) => {
      await queryClient.invalidateQueries({ queryKey: ["segments-page"] });
      for (const segment of segmentsToDelete) {
        await queryClient.invalidateQueries({ queryKey: ["segment", segment.id] });
        await queryClient.invalidateQueries({ queryKey: ["video", segment.hostId, "segments"] });
        await queryClient.invalidateQueries({ queryKey: ["video", segment.hostId, "resolved-spans"] });
        await queryClient.invalidateQueries({ queryKey: ["video", segment.hostId] });
      }
      setConfirmRawDelete(false);
      handleSelectNone();
    },
  });

  const customFilterSections = useMemo(
    () =>
      isRawView
        ? []
        : [
            // Operands added in the dialog have no names loaded yet; those keep the operand count until applied.
            createDerivedSpanCustomFilterSection(videoSelection.includeIds, (filter) =>
              hasDerivedQueryNames(filter.operands, derivedOperandNameMaps)
                ? formatDerivedQueryName(filter, derivedOperandNameMaps)
                : undefined,
            ),
          ],
    [derivedOperandNameMaps, isRawView, videoSelection.includeIds],
  );

  // useMultiSelect clears the selected ids itself when selectionResetKey changes; the all-matching
  // snapshot belongs to the same selection, so it is dropped alongside them.
  const [prevSelectionResetKey, setPrevSelectionResetKey] = useState(selectionResetKey);
  if (selectionResetKey !== prevSelectionResetKey) {
    setPrevSelectionResetKey(selectionResetKey);
    setSelectedMatchingItems(null);
  }

  useEffect(() => {
    const currentSort = filter.sort ?? "updated_at";
    if (!sortOptions.some((option) => option.value === currentSort)) {
      setFilter({ ...filter, sort: "updated_at", page: 1 });
    }
  }, [filter, setFilter, sortOptions]);

  // Plays the current results in their listed order. The playback link carries this list's own URL
  // parameters, and the playback page reads them the way this page does, so it plays what is listed here,
  // and the link can be bookmarked or shared like the list.
  const canPlay = !isLoading && totalCount !== 0 && (isRawView || (derivedQueryEnabled && activeProfileId != null));
  const handlePlay = () => {
    onNavigate({
      page: "segments-play",
      listFilter: { q: filter.q, sort: filter.sort, direction: filter.direction, sorts: filter.sorts, seed },
      listObjectFilter: Object.keys(objectFilter).length > 0 ? objectFilter : undefined,
      segmentsView: isRawView ? "raw" : undefined,
      profileId: isRawView ? undefined : activeProfileId,
      rawSegmentIds: isRawView && rawSegmentIds.length > 0 ? rawSegmentIds : undefined,
    });
  };

  return (
    <>
      <AddToGroupDialog
        open={showAddToGroup}
        onClose={() => setShowAddToGroup(false)}
        items={selectedEntries}
        onAdded={handleSelectNone}
      />
      <ListPage
        title="Segments"
        pageKey="segments"
        filterMode={segmentFilterMode(contentView)}
        filter={filter}
        onFilterChange={setFilter}
        totalCount={totalCount}
        isLoading={isLoading}
        showsPreviousResults={
          infinitePageSize && (isRawView ? rawInfiniteQuery : derivedInfiniteQuery).isPlaceholderData
        }
        error={firstQueryError}
        onRetry={retryFailedQueries}
        sortOptions={sortOptions}
        displayMode={displayMode}
        onDisplayModeChange={setDisplayMode}
        availableDisplayModes={["grid", "list"]}
        allowInfinitePageSize
        showPagingControls={!infinitePageSize}
        selectAllPending={infinitePageSize ? selectAllMatchingPending : false}
        {...listSelectionScope(infinitePageSize ? selectAll : undefined)}
        infiniteScroll={
          infinitePageSize
            ? {
                hasNextPage: isRawView ? rawInfiniteQuery.hasNextPage : derivedInfiniteQuery.hasNextPage,
                isFetchingNextPage: isRawView
                  ? rawInfiniteQuery.isFetchingNextPage
                  : derivedInfiniteQuery.isFetchingNextPage,
                onLoadMore: loadMoreSegments,
                loadedCount: isRawView ? rawInfiniteQuery.loadedThroughCount : derivedInfiniteQuery.loadedThroughCount,
                totalCount,
              }
            : undefined
        }
        criteriaDefinitions={segmentCriteria}
        objectFilter={objectFilter}
        onObjectFilterChange={setObjectFilter}
        savedFilterUIOptions={{ profileId: activeProfileId }}
        onApplySavedFilterUIOptions={(options) => {
          setActiveProfileId(typeof options.profileId === "number" ? options.profileId : undefined);
        }}
        customFilterSections={customFilterSections}
        extraFilterChips={rawRestrictionChips}
        totalCountIsLowerBound={spansTotalUnknown}
        metadataByline={
          spansPendingVideoCount > 0 ? (
            <span className="text-xs text-muted" role="status">
              Indexing segments: {spansPendingVideoCount.toLocaleString()}{" "}
              {spansPendingVideoCount === 1 ? "video" : "videos"} remaining
            </span>
          ) : spansTotalUnknown ? (
            spanCountRequested && spansCountQuery.isError ? (
              <button
                type="button"
                onClick={() => void spansCountQuery.refetch()}
                className="text-xs text-muted underline-offset-2 hover:text-foreground hover:underline"
              >
                Couldn't count — retry
              </button>
            ) : spanCountRequested ? (
              <span className="text-xs text-muted">Counting…</span>
            ) : (
              <button
                type="button"
                onClick={() => setSpanCountRequestedFor(spanCountKey)}
                className="text-xs text-muted underline-offset-2 hover:text-foreground hover:underline"
              >
                Count all
              </button>
            )
          ) : (
            <MediaAggregateMetadata
              duration={isRawView ? rawAggregateQuery.data?.duration : spansCountQuery.data?.duration}
              loading={false}
            />
          )
        }
        summaryLoading={isRawView ? rawAggregateQuery.isLoading : false}
        renderOperations={() => (
          <div className="flex flex-wrap items-center gap-2">
            <div className={`${toolbarSegmentClass} text-xs`}>
              <button
                type="button"
                data-subview="Segments"
                data-mnemonic="s"
                aria-pressed={!isRawView}
                onClick={() => switchContentView("spans")}
                className={`${toolbarInsetClass} inline-flex items-center gap-1 rounded-md px-2 transition-colors ${!isRawView ? "bg-accent text-white" : "text-muted hover:text-foreground"}`}
              >
                <SegmentIcon className="size-4" aria-hidden />
                Segments
              </button>
              <button
                type="button"
                data-subview="Raw segments"
                data-mnemonic="r"
                aria-pressed={isRawView}
                onClick={() => switchContentView("raw")}
                className={`${toolbarInsetClass} inline-flex items-center gap-1 rounded-md px-2 transition-colors ${isRawView ? "bg-accent text-white" : "text-muted hover:text-foreground"}`}
              >
                <RawSegmentIcon className="size-4" aria-hidden />
                Raw segments
              </button>
            </div>
            <button
              type="button"
              onClick={handlePlay}
              disabled={!canPlay}
              title="Play these results in order"
              aria-label="Play"
              className={`${toolbarActionClass} disabled:cursor-not-allowed disabled:opacity-50`}
            >
              <Play className="h-4 w-4" aria-hidden="true" />
            </button>
            <SegmentsViewSettings
              profiles={availableProfiles}
              activeProfileId={activeProfileId}
              onProfileChange={setActiveProfileId}
              isRawView={isRawView}
            />
          </div>
        )}
        selectedIds={selectedIds}
        onSelectAll={infinitePageSize ? handleSelectAllMatching : selectAll}
        onSelectNone={handleSelectNone}
        onInvertSelection={invertSelection}
        selectionActions={
          <>
            {isRawView && canDeleteSegments && selectedRawSegments.length > 0 ? (
              <button
                type="button"
                onClick={() => setConfirmRawDelete(true)}
                disabled={rawDeleteMutation.isPending}
                className="flex items-center gap-1 rounded px-2 py-0.5 text-xs text-red-400 hover:bg-red-900/20 hover:text-red-300 disabled:opacity-60"
              >
                {rawDeleteMutation.isPending ? (
                  <Loader2 className="h-3 w-3 animate-spin" />
                ) : (
                  <Trash2 className="h-3 w-3" />
                )}
                Delete
              </button>
            ) : null}
            {!isRawView && canWriteGroups && selectedEntries.length > 0 ? (
              <button
                type="button"
                onClick={() => setShowAddToGroup(true)}
                className="flex items-center gap-1 rounded px-2 py-0.5 text-xs text-accent hover:bg-accent/10 hover:text-accent-hover"
              >
                <FolderOpen className="h-3 w-3" />
                Add to group
              </button>
            ) : null}
          </>
        }
        selectionMetadata={<MediaAggregateMetadata duration={selectedDuration} loading={false} />}
      >
        {firstQueryError ? (
          <div className="mb-4 rounded-lg border border-danger/40 bg-danger/10 px-3 py-2 text-sm text-danger">
            {isRawView
              ? `Raw segments failed to load: ${firstQueryError.message}`
              : `Derived query failed: ${firstQueryError.message}`}
          </div>
        ) : null}
        <SegmentsPageList
          displayMode={displayMode}
          isRawView={isRawView}
          rawItems={rawItems}
          spanItems={spanItems}
          rawSegmentIds={rawSegmentIds}
          appliedQuery={appliedQuery}
          isLoading={isLoading}
          canReadVideos={canReadVideos}
          canReadFaces={canReadFaces}
          canReadPerformers={canReadEntity("performer", hasPermission)}
          canReadTags={canReadEntity("tag", hasPermission)}
          onNavigate={onNavigate}
          onViewRawSegments={(segmentIds, sourceLabel) => switchContentView("raw", segmentIds, sourceLabel)}
          selectedIds={selectedIds}
          onToggle={toggle}
          onSelectIds={selectIds}
          selecting={selecting}
          infinitePageSize={infinitePageSize}
          hasNextPage={isRawView ? rawInfiniteQuery.hasNextPage : derivedInfiniteQuery.hasNextPage}
          isFetchingNextPage={isRawView ? rawInfiniteQuery.isFetchingNextPage : derivedInfiniteQuery.isFetchingNextPage}
          loadMore={loadMoreSegments}
        />
      </ListPage>
      <ConfirmDialog
        open={confirmRawDelete}
        title="Delete Raw Segments"
        message={`Delete ${selectedRawSegments.length} selected raw segment${selectedRawSegments.length === 1 ? "" : "s"}? This cannot be undone.`}
        confirmLabel={rawDeleteMutation.isPending ? "Deleting..." : "Delete"}
        onConfirm={() => rawDeleteMutation.mutate(selectedRawSegments)}
        onCancel={() => setConfirmRawDelete(false)}
        isPending={rawDeleteMutation.isPending}
      />
    </>
  );
}
