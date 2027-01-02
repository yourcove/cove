import { listSelectionScope } from "../components/listSelectionScope";
import {
  listFrameClass,
  listGridHeaderClass,
  listGridRowClass,
  listTitleClass,
  listRowStateClass,
  listRowPadding,
} from "../components/listRowStyles";
import { useFaceCapabilities } from "../hooks/useFaceCapabilities";
import { useSuspiciousFaceCount } from "../hooks/useSuspiciousFaceCount";
import type { Route } from "../router/location";
import { useCallback, useEffect, useMemo, useRef, useState } from "react";
import { useMutation, useMutationState, useQuery, useQueryClient } from "@tanstack/react-query";
import type { InfiniteData } from "@tanstack/react-query";
import type {
  BoolCriterion,
  CriterionModifier,
  CustomFieldCriterion,
  FindFilter,
  FaceTopSuggestion,
  PaginatedResponse,
  RelatedFilterCriterion,
  StringCriterion,
} from "../api/types";
import { faces } from "../api/client";
import type { Face, FaceBatchOperationResult } from "../api/types";
import { faceDisplayName, faceStoredName } from "../utils/faceDisplay";
import { describeBatchLinkOutcome } from "../utils/faceBatchLink";
import {
  FACE_NUMBER_MODIFIERS,
  readFaceConfidenceCriterion,
  readFaceCountCriterion,
} from "../utils/faceNumberCriterion";
import {
  facePerformerQuery,
  matchesFacePerformerCriterion,
  readFacePerformerCriterion,
  type FacePerformerCriterion,
} from "../utils/facePerformerCriterion";
import { Fingerprint, Link2, Trash2, X } from "lucide-react";
import { ListPage, type DisplayMode } from "../components/ListPage";
import type { CriterionDefinition } from "../components/filterCriteriaTypes";
import { ListSelectionCheckbox } from "../components/ListSelectionCheckbox";
import { RouteCardLinkOverlay } from "../components/RouteCardLinkOverlay";
import { createNestedRouteLinkProps } from "../components/cardNavigation";
import { FaceCompareDialog, preloadImages, readReferenceLinkInfo } from "../components/FaceCompareDialog";
import { buildFaceCarouselSampleImageUrls } from "../components/faceComparisonImages";
import { ConfirmDialog } from "../components/ConfirmDialog";
import { FaceTile } from "../components/EntityCards";
import { useListPageCardSizeContext } from "../components/ListPageCardSizeContext";
import { formatDate } from "../components/shared";
import { getDefaultFilter, resolveSavedDisplayMode } from "../components/SavedFilterMenu";
import { useListUrlState } from "../hooks/useListUrlState";
import { useInfiniteListData } from "../hooks/useInfiniteListData";
import {
  toggleOptionsFromEvent,
  useMultiSelect,
  type BoundMultiSelectToggleHandler,
  type MultiSelectToggleHandler,
} from "../hooks/useMultiSelect";
import { useAuth } from "../auth/AuthContext";
import { canDeleteEntity, canReadEntity, canWriteEntity } from "../auth/visibility";
import { VirtualizedEntityGrid } from "../components/VirtualizedEntityLayouts";
import { FACE_SORT_OPTIONS, SUSPICIOUS_FACE_SORT } from "../components/faceSortOptions";
import {
  FACE_PATH_CRITERION,
  FACE_PATH_MODIFIERS,
  FACE_PERFORMER_FILTER_CRITERION,
} from "../components/faceFilterCriteria";
import { sanitizeFilterCriteria } from "../components/filterCriterionState";
import { LoadedImage } from "../components/LoadedImage";
import { markPerformerListsStale } from "../components/performerListInvalidation";

interface Props {
  onNavigate: (r: any) => void;
}

type FaceSort = string;

const FACE_DECISION_MUTATION_KEY = ["face-suggestion-decision"];
const defaultFaceSort: FaceSort = "suggestion_confidence";
const defaultFaceDirection = "desc";
const FACE_CRITERIA: CriterionDefinition[] = [
  { id: "linked", label: "Linked", type: "bool", filterKey: "linkedCriterion" },
  { id: "label", label: "Label", type: "string", filterKey: "labelCriterion" },
  FACE_PATH_CRITERION,
  // The key of the provider that produced the cluster (for example an AI Faces identity key), not a file path.
  { id: "source", label: "Source Key", type: "string", filterKey: "primarySourceKeyCriterion" },
  { id: "hasCover", label: "Has Cover", type: "bool", filterKey: "hasCoverCriterion" },
  { id: "hasSuggestion", label: "Has Suggestion", type: "bool", filterKey: "hasSuggestionCriterion" },
  { id: "suspicious", label: "Has Suspicious Appearances", type: "bool", filterKey: "suspiciousCriterion" },
  { id: "ignored", label: "Ignored", type: "bool", filterKey: "ignoredCriterion" },
  {
    id: "performers",
    label: "Linked Performers",
    type: "multiId",
    entityType: "performers",
    filterKey: "performersCriterion",
    // A face links to at most one performer, so "includes all" of several can never match.
    modifiers: ["INCLUDES", "EXCLUDES", "IS_NULL", "NOT_NULL"],
  },
  {
    id: "topSuggestionPerformers",
    label: "Top Suggestion Performers",
    type: "multiId",
    entityType: "performers",
    filterKey: "topSuggestionPerformersCriterion",
    // A face has one top suggestion. Whether it has one at all is the Has Suggestion filter.
    modifiers: ["INCLUDES", "EXCLUDES"],
  },
  FACE_PERFORMER_FILTER_CRITERION,
  {
    id: "detectionCount",
    label: "Detection Count",
    type: "number",
    filterKey: "detectionCountCriterion",
    modifiers: FACE_NUMBER_MODIFIERS,
  },
  {
    id: "appearanceCount",
    label: "Appearance Count",
    type: "number",
    filterKey: "appearanceCountCriterion",
    modifiers: FACE_NUMBER_MODIFIERS,
  },
  {
    id: "frameSampleCount",
    label: "Frame Sample Count",
    type: "number",
    filterKey: "frameSampleCountCriterion",
    modifiers: FACE_NUMBER_MODIFIERS,
  },
  {
    id: "videoCount",
    label: "Video Count",
    type: "number",
    filterKey: "videoCountCriterion",
    modifiers: FACE_NUMBER_MODIFIERS,
  },
  {
    id: "imageCount",
    label: "Image Count",
    type: "number",
    filterKey: "imageCountCriterion",
    modifiers: FACE_NUMBER_MODIFIERS,
  },
  {
    id: "suggestionConfidence",
    label: "Suggestion Confidence",
    type: "number",
    filterKey: "suggestionConfidenceCriterion",
    modifiers: FACE_NUMBER_MODIFIERS,
  },
];

function readFaceSort(value: unknown): FaceSort {
  return typeof value === "string" && FACE_SORT_OPTIONS.some((option) => option.value === value)
    ? value
    : defaultFaceSort;
}

function readMinSuggestionConfidence(value: unknown) {
  return typeof value === "number" && Number.isFinite(value) ? Math.max(0, Math.min(100, value)) : undefined;
}

function readStringCriterion(value: unknown): StringCriterion | undefined {
  if (!value || typeof value !== "object") {
    return undefined;
  }

  const candidate = value as Partial<StringCriterion>;
  const modifier = isCriterionModifier(candidate.modifier) ? candidate.modifier : "INCLUDES";
  const rawValue = typeof candidate.value === "string" ? candidate.value.trim() : "";
  if (modifier === "IS_NULL" || modifier === "NOT_NULL" || rawValue.length > 0) {
    return { modifier, value: rawValue };
  }

  return undefined;
}

function readPathCriterion(value: unknown): StringCriterion | undefined {
  const criterion = readStringCriterion(value);
  if (!criterion?.value) return undefined;
  return FACE_PATH_MODIFIERS.includes(criterion.modifier) ? criterion : { ...criterion, modifier: "UNDER_PATH" };
}

function readPerformerFilterCriterion(filter: Record<string, unknown>) {
  return sanitizeFilterCriteria(filter, [FACE_PERFORMER_FILTER_CRITERION]).performerFilterCriterion as
    | RelatedFilterCriterion
    | undefined;
}

function readBoolCriterion(value: unknown): BoolCriterion | undefined {
  if (!value || typeof value !== "object") {
    return undefined;
  }

  const candidate = value as Partial<BoolCriterion>;
  return typeof candidate.value === "boolean" ? { value: candidate.value } : undefined;
}

function isCriterionModifier(value: unknown): value is CriterionModifier {
  return (
    value === "EQUALS" ||
    value === "NOT_EQUALS" ||
    value === "GREATER_THAN" ||
    value === "LESS_THAN" ||
    value === "INCLUDES" ||
    value === "EXCLUDES" ||
    value === "INCLUDES_ALL" ||
    value === "EXCLUDES_ALL" ||
    value === "IS_NULL" ||
    value === "NOT_NULL" ||
    value === "BETWEEN" ||
    value === "NOT_BETWEEN" ||
    value === "MATCHES_REGEX" ||
    value === "NOT_MATCHES_REGEX" ||
    value === "UNDER_PATH" ||
    value === "NOT_UNDER_PATH"
  );
}

function readCustomFieldCriteria(value: unknown): CustomFieldCriterion[] {
  return Array.isArray(value)
    ? value.filter((item): item is CustomFieldCriterion => Boolean(item && typeof item === "object"))
    : [];
}

function sanitizeFaceFilters(filter: Record<string, unknown>) {
  const next: Record<string, unknown> = {};
  if (filter._filterExpression) next._filterExpression = filter._filterExpression;
  const linkedCriterion = readBoolCriterion(filter.linkedCriterion);
  const minSuggestionConfidence = readMinSuggestionConfidence(filter.minSuggestionConfidence);
  const suggestionConfidenceCriterion = readFaceConfidenceCriterion(filter.suggestionConfidenceCriterion);
  const labelCriterion = readStringCriterion(filter.labelCriterion);
  const primarySourceKeyCriterion = readStringCriterion(filter.primarySourceKeyCriterion);
  const pathCriterion = readPathCriterion(filter.pathCriterion);
  const hasCoverCriterion = readBoolCriterion(filter.hasCoverCriterion);
  const hasSuggestionCriterion = readBoolCriterion(filter.hasSuggestionCriterion);
  const suspiciousCriterion = readBoolCriterion(filter.suspiciousCriterion);
  const ignoredCriterion = readBoolCriterion(filter.ignoredCriterion);
  const detectionCountCriterion = readFaceCountCriterion(filter.detectionCountCriterion);
  const appearanceCountCriterion = readFaceCountCriterion(filter.appearanceCountCriterion);
  const frameSampleCountCriterion = readFaceCountCriterion(filter.frameSampleCountCriterion);
  const videoCountCriterion = readFaceCountCriterion(filter.videoCountCriterion);
  const imageCountCriterion = readFaceCountCriterion(filter.imageCountCriterion);
  const performerFilterCriterion = readPerformerFilterCriterion(filter);
  const customFieldCriteria = readCustomFieldCriteria(filter.customFieldCriteria);

  if (linkedCriterion) next.linkedCriterion = linkedCriterion;

  if (minSuggestionConfidence != null) {
    next.minSuggestionConfidence = minSuggestionConfidence;
  }

  if (suggestionConfidenceCriterion) {
    next.suggestionConfidenceCriterion = suggestionConfidenceCriterion;
  }

  if (labelCriterion) next.labelCriterion = labelCriterion;
  if (primarySourceKeyCriterion) next.primarySourceKeyCriterion = primarySourceKeyCriterion;
  if (pathCriterion) next.pathCriterion = pathCriterion;
  if (hasCoverCriterion) next.hasCoverCriterion = hasCoverCriterion;
  if (hasSuggestionCriterion) next.hasSuggestionCriterion = hasSuggestionCriterion;
  if (suspiciousCriterion) next.suspiciousCriterion = suspiciousCriterion;
  if (ignoredCriterion) next.ignoredCriterion = ignoredCriterion;
  if (detectionCountCriterion) next.detectionCountCriterion = detectionCountCriterion;
  if (appearanceCountCriterion) next.appearanceCountCriterion = appearanceCountCriterion;
  if (frameSampleCountCriterion) next.frameSampleCountCriterion = frameSampleCountCriterion;
  if (videoCountCriterion) next.videoCountCriterion = videoCountCriterion;
  if (imageCountCriterion) next.imageCountCriterion = imageCountCriterion;
  if (performerFilterCriterion) next.performerFilterCriterion = performerFilterCriterion;
  if (customFieldCriteria.length > 0) next.customFieldCriteria = customFieldCriteria;

  const performersCriterion = readFacePerformerCriterion(filter.performersCriterion);
  if (performersCriterion) {
    next.performersCriterion = { ...(filter.performersCriterion as object), modifier: performersCriterion.modifier };
  }

  const topSuggestionPerformersCriterion = readFacePerformerCriterion(filter.topSuggestionPerformersCriterion);
  if (topSuggestionPerformersCriterion) {
    next.topSuggestionPerformersCriterion = {
      ...(filter.topSuggestionPerformersCriterion as object),
      modifier: topSuggestionPerformersCriterion.modifier,
    };
  }

  return next;
}

type FaceQueryPatchOptions = {
  linked?: boolean;
  performers?: FacePerformerCriterion;
  topSuggestionPerformers?: FacePerformerCriterion;
};

function faceMatchesPatchedQuery(face: Face, query: FaceQueryPatchOptions) {
  if (query.linked === true && !face.performerId) return false;
  if (query.linked === false && face.performerId) return false;

  if (query.performers && !matchesFacePerformerCriterion(face.performerId, query.performers)) return false;

  // The server filters top suggestions only among unlinked faces that have one, by the suggestion's local performer.
  if (query.topSuggestionPerformers) {
    if (face.performerId || !face.topSuggestion) return false;
    if (!matchesFacePerformerCriterion(face.topSuggestion.localPerformerId, query.topSuggestionPerformers))
      return false;
  }

  return true;
}

function patchFacePage(page: PaginatedResponse<Face>, updatedFace: Face, keepFace: boolean): PaginatedResponse<Face> {
  const existing = page.items.some((item) => item.id === updatedFace.id);
  if (!existing) return page;

  return {
    ...page,
    items: keepFace
      ? page.items.map((item) => (item.id === updatedFace.id ? updatedFace : item))
      : page.items.filter((item) => item.id !== updatedFace.id),
    totalCount: keepFace ? page.totalCount : Math.max(0, page.totalCount - 1),
  };
}

function patchFaceListCache(data: unknown, updatedFace: Face, keepFace: boolean) {
  if (!data || typeof data !== "object") return data;

  if ("pages" in data && Array.isArray((data as InfiniteData<PaginatedResponse<Face>>).pages)) {
    const infiniteData = data as InfiniteData<PaginatedResponse<Face>>;
    return {
      ...infiniteData,
      pages: infiniteData.pages.map((page) => patchFacePage(page, updatedFace, keepFace)),
    };
  }

  if ("items" in data && Array.isArray((data as PaginatedResponse<Face>).items)) {
    return patchFacePage(data as PaginatedResponse<Face>, updatedFace, keepFace);
  }

  return data;
}

export function FacesPage({ onNavigate }: Props) {
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();
  const canReadPerformers = canReadEntity("performer", hasPermission);
  const canWriteFaces = canWriteEntity("face", hasPermission);
  const { canGroupSuggestions } = useFaceCapabilities(canWriteFaces && canReadPerformers);
  const canReviewSuspicious = canWriteFaces && canReadPerformers && canGroupSuggestions;
  const suspiciousFaceCount = useSuspiciousFaceCount(canReviewSuspicious);
  const canDeleteFaces = canDeleteEntity("face", hasPermission);
  const defaultState = useMemo(() => {
    const savedFilter = getDefaultFilter("faces");
    return {
      filter:
        savedFilter?.findFilter ??
        ({ page: 1, perPage: 40, sort: defaultFaceSort, direction: defaultFaceDirection } as FindFilter),
      objectFilter: savedFilter?.objectFilter ?? { linkedCriterion: { value: false } },
      displayMode: resolveSavedDisplayMode(savedFilter?.uiOptions, ["grid", "list"] as const, "grid") as DisplayMode,
    };
  }, []);
  const { filter, setFilter, objectFilter, setObjectFilter, displayMode, setDisplayMode } = useListUrlState({
    resetKey: "faces",
    defaultFilter: defaultState.filter,
    defaultObjectFilter: defaultState.objectFilter,
    defaultDisplayMode: defaultState.displayMode,
    allowedDisplayModes: ["grid", "list"] as const,
    allowInfinitePageSize: true,
  });
  const linkedCriterion = readBoolCriterion(objectFilter.linkedCriterion);
  const minSuggestionConfidence = readMinSuggestionConfidence(objectFilter.minSuggestionConfidence);
  const suggestionConfidenceCriterion = readFaceConfidenceCriterion(objectFilter.suggestionConfidenceCriterion);
  const labelCriterion = readStringCriterion(objectFilter.labelCriterion);
  const primarySourceKeyCriterion = readStringCriterion(objectFilter.primarySourceKeyCriterion);
  const pathCriterion = readPathCriterion(objectFilter.pathCriterion);
  const hasCoverCriterion = readBoolCriterion(objectFilter.hasCoverCriterion);
  const hasSuggestionCriterion = readBoolCriterion(objectFilter.hasSuggestionCriterion);
  const suspiciousCriterion = readBoolCriterion(objectFilter.suspiciousCriterion);
  const ignoredCriterion = readBoolCriterion(objectFilter.ignoredCriterion);
  const detectionCountCriterion = readFaceCountCriterion(objectFilter.detectionCountCriterion);
  const appearanceCountCriterion = readFaceCountCriterion(objectFilter.appearanceCountCriterion);
  const frameSampleCountCriterion = readFaceCountCriterion(objectFilter.frameSampleCountCriterion);
  const videoCountCriterion = readFaceCountCriterion(objectFilter.videoCountCriterion);
  const imageCountCriterion = readFaceCountCriterion(objectFilter.imageCountCriterion);
  // The chips show the filters the list applies, so a criterion an older link carries but the page drops shows no chip.
  const appliedObjectFilter = useMemo(() => sanitizeFaceFilters(objectFilter), [objectFilter]);
  const performerFilterCriterion = useMemo(() => readPerformerFilterCriterion(objectFilter), [objectFilter]);
  const linkedPerformersCriterion = useMemo(
    () => readFacePerformerCriterion(objectFilter.performersCriterion),
    [objectFilter.performersCriterion],
  );
  const topSuggestionPerformersCriterion = useMemo(
    () => readFacePerformerCriterion(objectFilter.topSuggestionPerformersCriterion),
    [objectFilter.topSuggestionPerformersCriterion],
  );
  const linkedPerformersQuery = facePerformerQuery(linkedPerformersCriterion);
  const topSuggestionPerformersQuery = facePerformerQuery(topSuggestionPerformersCriterion);
  const customFieldCriteria = useMemo(
    () => readCustomFieldCriteria(objectFilter.customFieldCriteria),
    [objectFilter.customFieldCriteria],
  );
  const sort = readFaceSort(filter.sort);
  // Only offered to users who can review them, but always shown when set, so that it can be taken off again.
  const filtersSuspicious = suspiciousCriterion != null;
  const criteriaDefinitions = useMemo(
    () =>
      canReviewSuspicious || filtersSuspicious
        ? FACE_CRITERIA
        : FACE_CRITERIA.filter((criterion) => criterion.id !== "suspicious"),
    [canReviewSuspicious, filtersSuspicious],
  );
  const sortOptions = useMemo(
    () =>
      canReviewSuspicious || sort === SUSPICIOUS_FACE_SORT
        ? FACE_SORT_OPTIONS
        : FACE_SORT_OPTIONS.filter((option) => option.value !== SUSPICIOUS_FACE_SORT),
    [canReviewSuspicious, sort],
  );
  const [comparison, setComparison] = useState<{ face: Face; suggestion: FaceTopSuggestion } | null>(null);
  const [batchCompareFaceIds, setBatchCompareFaceIds] = useState<number[]>([]);
  const [batchCompareIndex, setBatchCompareIndex] = useState(0);
  const [confirmBatchDelete, setConfirmBatchDelete] = useState(false);
  const [confirmBatchLink, setConfirmBatchLink] = useState(false);
  const [createFromReference, setCreateFromReference] = useState(true);
  const [linkConflicting, setLinkConflicting] = useState(false);
  const [mergeConflicting, setMergeConflicting] = useState(false);
  const [selectAllMatchingPending, setSelectAllMatchingPending] = useState(false);
  const query = useMemo(
    () => ({
      q: filter.q?.trim() || undefined,
      linked: linkedCriterion?.value,
      label: labelCriterion?.value,
      labelModifier: labelCriterion?.modifier,
      primarySourceKey: primarySourceKeyCriterion?.value,
      primarySourceKeyModifier: primarySourceKeyCriterion?.modifier,
      path: pathCriterion?.value,
      pathModifier: pathCriterion?.modifier,
      hasCover: hasCoverCriterion?.value,
      hasSuggestion: hasSuggestionCriterion?.value,
      suspicious: suspiciousCriterion?.value,
      ignored: ignoredCriterion?.value,
      detectionCount: detectionCountCriterion?.value,
      detectionCount2: detectionCountCriterion?.value2,
      detectionCountModifier: detectionCountCriterion?.modifier,
      appearanceCount: appearanceCountCriterion?.value,
      appearanceCount2: appearanceCountCriterion?.value2,
      appearanceCountModifier: appearanceCountCriterion?.modifier,
      frameSampleCount: frameSampleCountCriterion?.value,
      frameSampleCount2: frameSampleCountCriterion?.value2,
      frameSampleCountModifier: frameSampleCountCriterion?.modifier,
      videoCount: videoCountCriterion?.value,
      videoCount2: videoCountCriterion?.value2,
      videoCountModifier: videoCountCriterion?.modifier,
      imageCount: imageCountCriterion?.value,
      imageCount2: imageCountCriterion?.value2,
      imageCountModifier: imageCountCriterion?.modifier,
      minSuggestionConfidence,
      suggestionConfidence: suggestionConfidenceCriterion?.value,
      suggestionConfidence2: suggestionConfidenceCriterion?.value2,
      suggestionConfidenceModifier: suggestionConfidenceCriterion?.modifier,
      performerIds: linkedPerformersQuery.ids,
      performerExcludes: linkedPerformersQuery.excludes,
      performersModifier: linkedPerformersQuery.modifier,
      topSuggestionPerformerIds: topSuggestionPerformersQuery.ids,
      topSuggestionPerformerExcludes: topSuggestionPerformersQuery.excludes,
      topSuggestionPerformersModifier: topSuggestionPerformersQuery.modifier,
      performerFilter: performerFilterCriterion,
      sort,
      direction: filter.direction,
      customFieldCriteria,
      page: filter.page ?? 1,
      seed: filter.seed,
      perPage: filter.perPage ?? 40,
    }),
    [
      appearanceCountCriterion?.modifier,
      appearanceCountCriterion?.value,
      appearanceCountCriterion?.value2,
      customFieldCriteria,
      detectionCountCriterion?.modifier,
      detectionCountCriterion?.value,
      detectionCountCriterion?.value2,
      filter.direction,
      filter.page,
      filter.perPage,
      filter.q,
      filter.seed,
      frameSampleCountCriterion?.modifier,
      frameSampleCountCriterion?.value,
      frameSampleCountCriterion?.value2,
      hasCoverCriterion?.value,
      hasSuggestionCriterion?.value,
      ignoredCriterion?.value,
      suspiciousCriterion?.value,
      imageCountCriterion?.modifier,
      imageCountCriterion?.value,
      imageCountCriterion?.value2,
      labelCriterion?.modifier,
      labelCriterion?.value,
      linkedCriterion?.value,
      linkedPerformersQuery.excludes,
      linkedPerformersQuery.ids,
      linkedPerformersQuery.modifier,
      minSuggestionConfidence,
      pathCriterion?.modifier,
      pathCriterion?.value,
      performerFilterCriterion,
      primarySourceKeyCriterion?.modifier,
      primarySourceKeyCriterion?.value,
      videoCountCriterion?.modifier,
      videoCountCriterion?.value,
      videoCountCriterion?.value2,
      sort,
      suggestionConfidenceCriterion?.modifier,
      suggestionConfidenceCriterion?.value,
      suggestionConfidenceCriterion?.value2,
      topSuggestionPerformersQuery.excludes,
      topSuggestionPerformersQuery.ids,
      topSuggestionPerformersQuery.modifier,
    ],
  );
  const listData = useInfiniteListData<Face>({
    queryKey: ["faces", query, appliedObjectFilter._filterExpression],
    filter,
    chunkSize: defaultState.filter.perPage ?? 40,
    queryPage: (nextFilter) =>
      appliedObjectFilter._filterExpression
        ? faces.findFiltered({ findFilter: nextFilter, objectFilter: appliedObjectFilter })
        : faces.list({
            ...query,
            seed: nextFilter.seed,
            page: nextFilter.page ?? 1,
            perPage: nextFilter.perPage ?? defaultState.filter.perPage ?? 40,
          }),
  });

  // A comparison that finished in the background changes the filtered list along with the number on the button.
  const refetchList = listData.refetch;
  const listedCount = useRef(suspiciousFaceCount);
  useEffect(() => {
    const before = listedCount.current;
    listedCount.current = suspiciousFaceCount;
    if (filtersSuspicious && before != null && before !== suspiciousFaceCount) void refetchList();
  }, [filtersSuspicious, refetchList, suspiciousFaceCount]);

  const items = listData.items;
  const totalCount = listData.totalCount;
  const isLoading = listData.isLoading;
  const selectionResetKey = useMemo(
    () => JSON.stringify({ filter: listData.infiniteFilterKey, objectFilter }),
    [listData.infiniteFilterKey, objectFilter],
  );
  const { selectedIds, toggle, selectAll, selectIds, selectNone, invertSelection } = useMultiSelect(items, {
    preserveOnItemsChange: listData.infinitePageSize,
    resetKey: selectionResetKey,
  });
  const selecting = selectedIds.size > 0;
  const selectedFaceIds = useMemo(() => Array.from(selectedIds).map((value) => Number(value)), [selectedIds]);
  const batchComparableFaces = useMemo(
    () => items.filter((face) => selectedIds.has(face.id) && !face.performerId && face.topSuggestion),
    [items, selectedIds],
  );
  const batchComparisonFace =
    batchCompareFaceIds.length > 0
      ? items.find((face) => face.id === batchCompareFaceIds[batchCompareIndex])
      : undefined;
  const activeComparison = useMemo(
    () =>
      batchComparisonFace?.topSuggestion
        ? { face: batchComparisonFace, suggestion: batchComparisonFace.topSuggestion }
        : comparison,
    [batchComparisonFace, comparison],
  );
  const comparisonFaceId = activeComparison?.face.id ?? null;
  const { data: comparisonFaceDetections = [] } = useQuery({
    queryKey: ["face", comparisonFaceId, "detections"],
    queryFn: () => faces.detections(comparisonFaceId!),
    enabled: comparisonFaceId != null,
  });
  // While one face is compared, fetch the next one in the batch and start its images loading, so moving on
  // shows it at once.
  const nextBatchFace =
    batchCompareFaceIds.length > batchCompareIndex + 1
      ? items.find((face) => face.id === batchCompareFaceIds[batchCompareIndex + 1])
      : undefined;
  useEffect(() => {
    if (!nextBatchFace) return;
    let cancelled = false;
    const nextId = nextBatchFace.id;
    void queryClient
      .fetchQuery({ queryKey: ["face", nextId, "detections"], queryFn: () => faces.detections(nextId) })
      .then((detections) => {
        if (!cancelled)
          preloadImages([
            nextBatchFace.coverImageUrl,
            ...buildFaceCarouselSampleImageUrls(nextBatchFace, detections, faces.detectionCropUrl),
          ]);
      })
      .catch(() => undefined);
    void queryClient
      .fetchQuery({ queryKey: ["face", nextId, "suggestions"], queryFn: () => faces.suggestions(nextId) })
      .then((suggestions) => {
        const top = suggestions.find((item) => item.performerId === nextBatchFace.topSuggestion?.performerId);
        if (!cancelled && top) preloadImages([top.coverImageUrl, ...top.evidence.map((item) => item.thumbnailUrl)]);
      })
      .catch(() => undefined);
    return () => {
      cancelled = true;
    };
  }, [nextBatchFace, queryClient]);
  const comparisonFaceImageUrls = useMemo(
    () => buildFaceCarouselSampleImageUrls(activeComparison?.face, comparisonFaceDetections, faces.detectionCropUrl),
    [activeComparison?.face, comparisonFaceDetections],
  );
  // Pull the full ranked suggestions for the compared face so the dialog can show the same evidence and
  // conflict/merge chooser as the face detail page (the cached topSuggestion projection lacks why,
  // evidence, and conflict grouping).
  const { data: comparisonSuggestions = [] } = useQuery({
    queryKey: ["face", comparisonFaceId, "suggestions"],
    queryFn: () => faces.suggestions(comparisonFaceId!),
    enabled: comparisonFaceId != null,
  });
  const comparisonSuggestion = useMemo(() => {
    if (!activeComparison) return null;
    return (
      comparisonSuggestions.find((item) => item.performerId === activeComparison.suggestion.performerId) ??
      activeComparison.suggestion
    );
  }, [activeComparison, comparisonSuggestions]);
  const handleSelectAllMatching = async () => {
    setSelectAllMatchingPending(true);
    try {
      selectIds(await listData.fetchAllIds());
    } finally {
      setSelectAllMatchingPending(false);
    }
  };

  const invalidateFace = useCallback(
    (faceId: number) => {
      queryClient.invalidateQueries({ queryKey: ["faces"] });
      markPerformerListsStale(queryClient);
      queryClient.invalidateQueries({ queryKey: ["face", faceId] });
      queryClient.invalidateQueries({ queryKey: ["face", faceId, "suggestions"] });
    },
    [queryClient],
  );

  // Decisions go to the server one at a time, in the order made, so reviewing never waits on the previous
  // face's save (which re-scores other faces' suggestions); only the face whose own decision is saving is busy.
  const suggestionDecisionMutation = useMutation({
    mutationKey: FACE_DECISION_MUTATION_KEY,
    scope: { id: "face-suggestion-decisions" },
    mutationFn: (data: {
      faceId: number;
      performerId: number;
      decision: "accept" | "reject" | "merge";
      setPerformerImage?: boolean;
      secondaryPerformerIds?: number[];
      referenceEndpoint?: string;
      referenceExternalId?: string;
      referenceUpdateMetadata?: boolean;
    }) =>
      faces.recordSuggestionDecision(data.faceId, {
        performerId: data.performerId,
        decision: data.decision,
        setPerformerImage: data.setPerformerImage,
        secondaryPerformerIds: data.secondaryPerformerIds,
        referenceEndpoint: data.referenceEndpoint,
        referenceExternalId: data.referenceExternalId,
        referenceUpdateMetadata: data.referenceUpdateMetadata,
      }),
    onSuccess: (updatedFace, variables) => {
      queryClient.setQueryData(["face", variables.faceId], updatedFace);
      // Show the decision at once: the list reload can take a while when several faces are decided in a row.
      // Rejecting another candidate in the Compare dialog leaves the face's top suggestion as it is.
      const listedFace = items.find((face) => face.id === variables.faceId);
      const patchedFace =
        variables.decision === "accept"
          ? updatedFace
          : variables.decision === "reject" && listedFace?.topSuggestion?.performerId === variables.performerId
            ? { ...listedFace, topSuggestion: undefined }
            : undefined;
      if (patchedFace) {
        const keepFace = faceMatchesPatchedQuery(patchedFace, {
          linked: query.linked,
          performers: linkedPerformersCriterion,
          topSuggestionPerformers: topSuggestionPerformersCriterion,
        });
        queryClient.setQueriesData({ queryKey: ["faces", query] }, (data) =>
          patchFaceListCache(data, patchedFace, keepFace),
        );
      }
      invalidateFace(variables.faceId);
    },
  });

  const [batchLinkOutcome, setBatchLinkOutcome] = useState<FaceBatchOperationResult | null>(null);
  const batchLinkTopSuggestionMutation = useMutation({
    mutationFn: (options: { createFromReference: boolean; linkConflicting: boolean; mergeConflicting: boolean }) =>
      faces.batchLinkTopSuggestion({ faceIds: selectedFaceIds, ...options }),
    onSuccess: (result) => {
      // Say so when some selected faces were not linked; a clean run needs no note.
      setBatchLinkOutcome(result.skipped.length > 0 || result.failed.length > 0 ? result : null);
      selectNone();
      queryClient.invalidateQueries({ queryKey: ["faces"] });
      markPerformerListsStale(queryClient);
    },
  });

  const batchDeleteMutation = useMutation({
    mutationFn: () => faces.batchDelete({ faceIds: selectedFaceIds }),
    onSuccess: () => {
      setConfirmBatchDelete(false);
      selectNone();
    },
  });

  const handleFilterChange = useCallback(
    (next: FindFilter) => {
      setFilter({ ...next, sort: readFaceSort(next.sort) });
    },
    [setFilter],
  );

  const handleObjectFilterChange = useCallback(
    (next: Record<string, unknown>) => {
      setObjectFilter(sanitizeFaceFilters(next));
    },
    [setObjectFilter],
  );

  // People who keep appearing and match no one: unlinked faces in more than one video with no suggestion,
  // the most videos first.
  const showRecurringUnidentified = useCallback(() => {
    setObjectFilter({
      linkedCriterion: { value: false },
      ignoredCriterion: { value: false },
      hasSuggestionCriterion: { value: false },
      videoCountCriterion: { modifier: "GREATER_THAN", value: 1 },
    });
    setFilter({ ...filter, page: 1, sort: "video_count", direction: "desc" });
  }, [filter, setFilter, setObjectFilter]);

  const showSuspicious = useCallback(() => {
    setObjectFilter({ suspiciousCriterion: { value: true } });
    setFilter({ ...filter, q: undefined, page: 1, sort: SUSPICIOUS_FACE_SORT, direction: "desc" });
  }, [filter, setFilter, setObjectFilter]);

  // Someone who asked for these faces wants to see what is wrong with them.
  const opensSuspicious = suspiciousCriterion?.value === true;

  const deleteComparedFaceMutation = useMutation({
    mutationFn: (faceId: number) => faces.delete(faceId),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ["faces"] });
      markPerformerListsStale(queryClient);
    },
  });

  const pendingDecisionFaceIds = useMutationState({
    filters: { mutationKey: FACE_DECISION_MUTATION_KEY, status: "pending" },
    select: (mutation) => (mutation.state.variables as { faceId: number } | undefined)?.faceId,
  });
  const pendingDecisionFaces = useMemo(
    () => new Set(pendingDecisionFaceIds.filter((id): id is number => id != null)),
    [pendingDecisionFaceIds],
  );
  const compareBusy =
    (activeComparison != null && pendingDecisionFaces.has(activeComparison.face.id)) ||
    deleteComparedFaceMutation.isPending;

  const finishBatchCompare = useCallback(() => {
    setBatchCompareFaceIds([]);
    setBatchCompareIndex(0);
    selectNone();
  }, [selectNone]);

  const advanceBatchCompare = useCallback(() => {
    if (batchCompareIndex + 1 >= batchCompareFaceIds.length) {
      finishBatchCompare();
      return;
    }

    setBatchCompareIndex((current) => current + 1);
  }, [batchCompareFaceIds.length, batchCompareIndex, finishBatchCompare]);

  const handleConfirmSuggestion = useCallback(
    (face: Face, suggestion: FaceTopSuggestion, options?: { setPerformerImage?: boolean }) => {
      suggestionDecisionMutation.mutate({
        faceId: face.id,
        performerId: suggestion.performerId,
        decision: "accept",
        setPerformerImage: options?.setPerformerImage,
        ...readReferenceLinkInfo(suggestion),
      });
      setComparison(null);
    },
    [suggestionDecisionMutation],
  );

  const handleRejectSuggestion = useCallback(
    (face: Face, suggestion: FaceTopSuggestion) =>
      suggestionDecisionMutation.mutate({
        faceId: face.id,
        performerId: suggestion.performerId,
        decision: "reject",
      }),
    [suggestionDecisionMutation],
  );

  const handleStartBatchCompare = useCallback(() => {
    setBatchCompareFaceIds(batchComparableFaces.map((face) => face.id));
    setBatchCompareIndex(0);
    setComparison(null);
  }, [batchComparableFaces]);

  return (
    <>
      <ListPage
        renderOperations={() => (
          <>
            <button
              type="button"
              className="rounded-lg border border-border px-3 py-1.5 text-sm text-secondary hover:bg-card-hover hover:text-accent"
              title="Unlinked faces in more than one video that match no performer: people who keep appearing and have not been identified"
              data-subview="Recurring, not identified"
              data-mnemonic="r"
              aria-pressed={
                linkedCriterion?.value === false &&
                ignoredCriterion?.value === false &&
                hasSuggestionCriterion?.value === false &&
                videoCountCriterion?.modifier === "GREATER_THAN" &&
                videoCountCriterion.value === 1
              }
              onClick={showRecurringUnidentified}
            >
              Recurring, not identified
            </button>
            {suspiciousFaceCount ? (
              <button
                type="button"
                className="rounded-lg border border-border px-3 py-1.5 text-sm text-accent hover:bg-card-hover"
                title="Linked faces with appearances that may show someone else"
                data-subview="Suspicious faces"
                data-mnemonic="s"
                aria-pressed={opensSuspicious}
                onClick={showSuspicious}
              >
                Suspicious faces ({suspiciousFaceCount.toLocaleString()})
              </button>
            ) : null}
          </>
        )}
        title="Faces"
        pageKey="faces"
        filterMode="faces"
        filter={filter}
        onFilterChange={handleFilterChange}
        totalCount={totalCount}
        isLoading={isLoading}
        showsPreviousResults={listData.showsPreviousResults}
        error={listData.loadError}
        onRetry={() => {
          void listData.refetch();
        }}
        sortOptions={sortOptions}
        displayMode={displayMode}
        onDisplayModeChange={setDisplayMode}
        showClearAllObjectFilters={false}
        availableDisplayModes={["grid", "list"]}
        allowInfinitePageSize
        showPagingControls={!listData.infinitePageSize}
        selectAllPending={listData.infinitePageSize ? selectAllMatchingPending : false}
        {...listSelectionScope(listData.infinitePageSize ? selectAll : undefined)}
        infiniteScroll={listData.infiniteScroll}
        criteriaDefinitions={criteriaDefinitions}
        objectFilter={appliedObjectFilter}
        onObjectFilterChange={handleObjectFilterChange}
        selectedIds={selectedIds}
        onSelectAll={listData.infinitePageSize ? handleSelectAllMatching : selectAll}
        onSelectNone={selectNone}
        onInvertSelection={invertSelection}
        selectionActions={
          <div className="flex flex-wrap items-center gap-2">
            {canWriteFaces ? (
              <button
                type="button"
                onClick={handleStartBatchCompare}
                disabled={
                  batchComparableFaces.length === 0 ||
                  batchLinkTopSuggestionMutation.isPending ||
                  batchDeleteMutation.isPending ||
                  deleteComparedFaceMutation.isPending
                }
                className="flex items-center gap-1 rounded px-2 py-0.5 text-xs text-accent hover:bg-accent/10 hover:text-accent-hover disabled:cursor-not-allowed disabled:opacity-50"
                title="Compare selected unlinked faces that have top suggestions"
              >
                <Fingerprint className="h-3.5 w-3.5" />
                Compare
              </button>
            ) : null}
            {canWriteFaces ? (
              <button
                type="button"
                onClick={() => setConfirmBatchLink(true)}
                disabled={
                  selectedFaceIds.length === 0 ||
                  batchLinkTopSuggestionMutation.isPending ||
                  batchDeleteMutation.isPending
                }
                className="flex items-center gap-1 rounded px-2 py-0.5 text-xs text-accent hover:bg-accent/10 hover:text-accent-hover disabled:cursor-not-allowed disabled:opacity-50"
              >
                <Link2 className="h-3.5 w-3.5" />
                {batchLinkTopSuggestionMutation.isPending ? "Linking..." : "Link suggested"}
              </button>
            ) : null}
            {canDeleteFaces ? (
              <button
                type="button"
                onClick={() => setConfirmBatchDelete(true)}
                disabled={
                  selectedFaceIds.length === 0 ||
                  batchLinkTopSuggestionMutation.isPending ||
                  batchDeleteMutation.isPending
                }
                className="flex items-center gap-1 rounded px-2 py-0.5 text-xs text-red-400 hover:bg-red-900/20 hover:text-red-300 disabled:cursor-not-allowed disabled:opacity-50"
              >
                <Trash2 className="h-3.5 w-3.5" />
                {batchDeleteMutation.isPending ? "Queueing..." : "Delete"}
              </button>
            ) : null}
          </div>
        }
        metadataByline={
          <span className="hidden text-xs text-muted lg:inline">
            Review face clusters with suggestions, links, and sample counts.
          </span>
        }
      >
        {batchLinkOutcome ? (
          <div
            role="status"
            className="mb-4 flex items-start justify-between gap-3 rounded-lg border border-border bg-card px-4 py-3 text-sm text-secondary"
          >
            <span>{describeBatchLinkOutcome(batchLinkOutcome)}</span>
            <button
              type="button"
              aria-label="Dismiss link result"
              className="shrink-0 rounded-md px-2 py-1 text-xs text-muted hover:bg-surface hover:text-foreground"
              onClick={() => setBatchLinkOutcome(null)}
            >
              Dismiss
            </button>
          </div>
        ) : null}
        {displayMode === "grid" ? (
          <VirtualizedEntityGrid
            items={items}
            getItemKey={(face) => face.id}
            minCardWidth="var(--card-min-width, 200px)"
            estimateRowHeight={340}
            gap={16}
            gapClassName="gap-4"
            infinitePageSize={listData.infinitePageSize}
            hasNextPage={listData.infiniteQuery.hasNextPage}
            isFetchingNextPage={listData.infiniteQuery.isFetchingNextPage}
            loadMore={listData.loadMore}
            renderItem={(face) => (
              <FaceTile
                face={face}
                onClick={(toggleOptions) =>
                  selecting ? toggle(face.id, toggleOptions) : onNavigate(faceRoute(face.id, opensSuspicious))
                }
                appearanceView={opensSuspicious ? "suspicious" : undefined}
                selected={selectedIds.has(face.id)}
                onSelect={(toggleOptions) => toggle(face.id, toggleOptions)}
                selecting={selecting}
                hideName
              >
                {face.performerId ? (
                  <LinkedPerformerSummary face={face} onNavigate={onNavigate} canReadPerformers={canReadPerformers} />
                ) : (
                  <TopSuggestionFooter
                    face={face}
                    suggestion={face.topSuggestion}
                    onNavigate={onNavigate}
                    canReadPerformers={canReadPerformers}
                    canWriteFaces={canWriteFaces}
                    onOpenCompare={(suggestion) => setComparison({ face, suggestion })}
                    onLinkSuggestion={(suggestion) => handleConfirmSuggestion(face, suggestion)}
                    onRejectSuggestion={(suggestion) => handleRejectSuggestion(face, suggestion)}
                    actionDisabled={pendingDecisionFaces.has(face.id)}
                  />
                )}
              </FaceTile>
            )}
          />
        ) : (
          <FaceListTable
            faces={items}
            opensSuspicious={opensSuspicious}
            onNavigate={onNavigate}
            canReadPerformers={canReadPerformers}
            canWriteFaces={canWriteFaces}
            onOpenCompare={(face, suggestion) => setComparison({ face, suggestion })}
            onLinkSuggestion={(face, suggestion) => handleConfirmSuggestion(face, suggestion)}
            onRejectSuggestion={handleRejectSuggestion}
            busyFaceIds={pendingDecisionFaces}
            selectedIds={selectedIds}
            onToggle={toggle}
            selecting={selecting}
          />
        )}
        {items.length === 0 && !isLoading ? (
          <div className="rounded-xl border border-dashed border-border bg-card/40 px-4 py-12 text-center text-sm text-secondary">
            <Fingerprint className="mx-auto mb-3 h-8 w-8 text-muted" />
            No faces matched the current filters.
          </div>
        ) : null}
      </ListPage>

      <ConfirmDialog
        open={confirmBatchDelete}
        title="Delete selected faces?"
        message={`Delete ${selectedFaceIds.length} selected face${selectedFaceIds.length === 1 ? "" : "s"} and their AI artifacts. This cannot be undone.`}
        confirmLabel={batchDeleteMutation.isPending ? "Queueing..." : "Queue deletion"}
        onCancel={() => setConfirmBatchDelete(false)}
        onConfirm={() => batchDeleteMutation.mutate()}
        isPending={batchDeleteMutation.isPending}
        errorMessage={batchDeleteMutation.error instanceof Error ? batchDeleteMutation.error.message : null}
      />

      {confirmBatchLink ? (
        <div className="fixed inset-0 z-50 flex items-center justify-center">
          <div className="fixed inset-0 bg-black/60" onClick={() => setConfirmBatchLink(false)} />
          <div className="relative mx-4 w-full max-w-sm rounded-lg border border-border bg-surface p-6 shadow-xl">
            <h3 className="mb-2 text-lg font-semibold">Link suggested performers?</h3>
            <p className="mb-4 text-sm text-secondary">
              {`Link the top suggestion for ${selectedFaceIds.length} selected face${selectedFaceIds.length === 1 ? "" : "s"} that meet the confidence threshold.`}
            </p>
            <label className="mb-4 flex cursor-pointer items-start gap-2 text-sm text-secondary">
              <input
                type="checkbox"
                checked={createFromReference}
                onChange={(e) => setCreateFromReference(e.target.checked)}
                className="mt-0.5 rounded border-border bg-surface accent-accent"
              />
              <span>
                Create new performers from metadata servers for reference matches.
                <span className="mt-0.5 block text-xs text-muted">
                  When unchecked, faces whose only match is a reference pack identity without a local performer are
                  skipped.
                </span>
              </span>
            </label>
            <label className="mb-4 flex cursor-pointer items-start gap-2 text-sm text-secondary">
              <input
                type="checkbox"
                checked={linkConflicting}
                onChange={(e) => setLinkConflicting(e.target.checked)}
                className="mt-0.5 rounded border-border bg-surface accent-accent"
              />
              <span>
                Also link faces with conflicting matches.
                <span className="mt-0.5 block text-xs text-muted">
                  When unchecked, faces that matched more than one performer are skipped so you can review them.
                </span>
              </span>
            </label>
            {linkConflicting ? (
              <div className="mb-4 ml-6 space-y-2 border-l border-border pl-3 text-sm text-secondary">
                <label className="flex cursor-pointer items-start gap-2">
                  <input
                    type="radio"
                    name="conflict-resolution"
                    checked={!mergeConflicting}
                    onChange={() => setMergeConflicting(false)}
                    className="mt-0.5 accent-accent"
                  />
                  <span>Link the top match directly.</span>
                </label>
                <label className="flex cursor-pointer items-start gap-2">
                  <input
                    type="radio"
                    name="conflict-resolution"
                    checked={mergeConflicting}
                    onChange={() => setMergeConflicting(true)}
                    className="mt-0.5 accent-accent"
                  />
                  <span>
                    Merge the matches into the top one.
                    <span className="mt-0.5 block text-xs text-muted">
                      The highest-confidence match becomes the primary; the others are folded in as aliases and links.
                    </span>
                  </span>
                </label>
              </div>
            ) : null}
            <div className="flex justify-end gap-3">
              <button
                type="button"
                onClick={() => setConfirmBatchLink(false)}
                className="px-4 py-2 text-sm text-secondary transition-colors hover:text-white"
              >
                Cancel
              </button>
              <button
                type="button"
                onClick={() => {
                  setConfirmBatchLink(false);
                  batchLinkTopSuggestionMutation.mutate({ createFromReference, linkConflicting, mergeConflicting });
                }}
                className="rounded-md bg-accent px-4 py-2 text-sm text-white transition-colors hover:bg-accent-hover"
              >
                Link suggested
              </button>
            </div>
          </div>
        </div>
      ) : null}

      <FaceCompareDialog
        open={activeComparison != null}
        face={activeComparison?.face ?? null}
        suggestion={comparisonSuggestion}
        siblingSuggestions={comparisonSuggestions}
        faceImageUrls={comparisonFaceImageUrls}
        disabled={compareBusy}
        canReadPerformers={canReadPerformers}
        batchLabel={
          batchCompareFaceIds.length > 0 ? `${batchCompareIndex + 1} of ${batchCompareFaceIds.length}` : undefined
        }
        onSkip={batchCompareFaceIds.length > 0 ? advanceBatchCompare : undefined}
        onDelete={
          canDeleteFaces && activeComparison
            ? () => {
                const faceId = activeComparison.face.id;
                deleteComparedFaceMutation.mutate(faceId, {
                  onSuccess: () => {
                    if (batchCompareFaceIds.length > 0) advanceBatchCompare();
                    else setComparison(null);
                  },
                });
              }
            : undefined
        }
        onClose={() => {
          setComparison(null);
          setBatchCompareFaceIds([]);
          setBatchCompareIndex(0);
        }}
        onConfirm={(suggestion, options) => {
          if (activeComparison) {
            suggestionDecisionMutation.mutate({
              faceId: activeComparison.face.id,
              performerId: suggestion.performerId,
              decision: "accept",
              setPerformerImage: options?.setPerformerImage,
              ...readReferenceLinkInfo(suggestion),
            });
            if (batchCompareFaceIds.length > 0) {
              advanceBatchCompare();
            } else {
              setComparison(null);
            }
          }
        }}
        onReject={(suggestion) => {
          if (activeComparison) {
            suggestionDecisionMutation.mutate({
              faceId: activeComparison.face.id,
              performerId: suggestion.performerId,
              decision: "reject",
            });
            if (batchCompareFaceIds.length > 0) {
              advanceBatchCompare();
            } else {
              setComparison(null);
            }
          }
        }}
        onMerge={(primaryPerformerId, secondaryPerformerIds) => {
          if (activeComparison) {
            suggestionDecisionMutation.mutate({
              faceId: activeComparison.face.id,
              performerId: primaryPerformerId,
              decision: "merge",
              secondaryPerformerIds,
            });
            if (batchCompareFaceIds.length > 0) {
              advanceBatchCompare();
            } else {
              setComparison(null);
            }
          }
        }}
        onNavigate={onNavigate}
      />
    </>
  );
}

function faceRoute(id: number, suspicious: boolean): Route {
  return suspicious
    ? { page: "face", id, detailTab: "appearances", appearanceView: "suspicious" }
    : { page: "face", id };
}

const faceColumns = "lg:grid-cols-[minmax(0,1.1fr)_100px_120px_minmax(264px,1fr)_100px]";

function FaceListTable({
  faces,
  opensSuspicious,
  onNavigate,
  canReadPerformers,
  canWriteFaces,
  onOpenCompare,
  onLinkSuggestion,
  onRejectSuggestion,
  busyFaceIds,
  selectedIds,
  onToggle,
  selecting,
}: {
  faces: Face[];
  opensSuspicious: boolean;
  onNavigate: (r: any) => void;
  canReadPerformers: boolean;
  canWriteFaces: boolean;
  onOpenCompare: (face: Face, suggestion: FaceTopSuggestion) => void;
  onLinkSuggestion: (face: Face, suggestion: FaceTopSuggestion) => void;
  onRejectSuggestion: (face: Face, suggestion: FaceTopSuggestion) => void;
  busyFaceIds: Set<number>;
  selectedIds: Set<number>;
  onToggle: MultiSelectToggleHandler;
  selecting: boolean;
}) {
  const density = useFaceListDensity();

  return (
    <div className={listFrameClass}>
      <div className={listGridHeaderClass}>
        <span aria-hidden="true" className="w-8 shrink-0 pointer-coarse:w-11" />
        <div className={`grid flex-1 min-w-0 items-center gap-3 ${faceColumns}`}>
          <span>Face</span>
          <span>Detections</span>
          <span>Videos / Images</span>
          <span>Top suggestion</span>
          <span>Updated</span>
        </div>
      </div>
      <div className="divide-y divide-border">
        {faces.map((face) => (
          <FaceListRow
            key={face.id}
            face={face}
            route={faceRoute(face.id, opensSuspicious)}
            onNavigate={onNavigate}
            canReadPerformers={canReadPerformers}
            canWriteFaces={canWriteFaces}
            onOpenCompare={(suggestion) => onOpenCompare(face, suggestion)}
            onLinkSuggestion={(suggestion) => onLinkSuggestion(face, suggestion)}
            onRejectSuggestion={(suggestion) => onRejectSuggestion(face, suggestion)}
            actionDisabled={busyFaceIds.has(face.id)}
            selected={selectedIds.has(face.id)}
            onToggle={(toggleOptions) => onToggle(face.id, toggleOptions)}
            selecting={selecting}
            density={density}
          />
        ))}
      </div>
    </div>
  );
}

interface FaceListDensity {
  rowPaddingClassName: string;
  previewSize: number;
  showPreview: boolean;
  showMeta: boolean;
}

function useFaceListDensity(): FaceListDensity {
  const cardSize = useListPageCardSizeContext();
  const level = Math.max(0, Math.min(8, cardSize?.zoomLevel ?? 1));

  if (level <= 0.25) {
    return { rowPaddingClassName: listRowPadding(level), previewSize: 0, showPreview: false, showMeta: false };
  }

  if (level <= 0.75) {
    return { rowPaddingClassName: listRowPadding(level), previewSize: 0, showPreview: false, showMeta: true };
  }

  return {
    rowPaddingClassName: listRowPadding(level),
    previewSize: Math.round(Math.min(104, 48 + level * 8)),
    showPreview: true,
    showMeta: true,
  };
}

function FaceListRow({
  face,
  route,
  onNavigate,
  canReadPerformers,
  canWriteFaces,
  onOpenCompare,
  onLinkSuggestion,
  onRejectSuggestion,
  actionDisabled,
  selected,
  onToggle,
  selecting,
  density,
}: {
  face: Face;
  route: Route;
  onNavigate: (r: any) => void;
  canReadPerformers: boolean;
  canWriteFaces: boolean;
  onOpenCompare: (suggestion: FaceTopSuggestion) => void;
  onLinkSuggestion: (suggestion: FaceTopSuggestion) => void;
  onRejectSuggestion: (suggestion: FaceTopSuggestion) => void;
  actionDisabled?: boolean;
  selected: boolean;
  onToggle: BoundMultiSelectToggleHandler;
  selecting: boolean;
  density: FaceListDensity;
}) {
  const title = faceDisplayName(face);

  return (
    <div
      data-result-item
      onClick={selecting ? (event) => onToggle(toggleOptionsFromEvent(event)) : undefined}
      className={`group ${listGridRowClass} ${density.rowPaddingClassName} ${listRowStateClass(selected)}`}
    >
      <RouteCardLinkOverlay
        route={route}
        onClick={() => onNavigate(route)}
        label={`Open face ${title}`}
        disabled={selecting}
      />
      <ListSelectionCheckbox label={`Select face ${title}`} checked={selected} onToggle={onToggle} />
      <div className={`grid min-w-0 flex-1 grid-cols-1 items-center gap-x-3 gap-y-2 ${faceColumns}`}>
        <div className="flex min-w-0 items-center gap-3">
          {density.showPreview ? (
            <div
              className="hidden shrink-0 overflow-hidden rounded-full bg-surface sm:block"
              style={{ height: density.previewSize, width: density.previewSize }}
            >
              {face.coverImageUrl ? (
                <LoadedImage
                  src={face.coverImageUrl}
                  alt={title}
                  className="h-full w-full bg-surface/85 object-contain p-1"
                  loading="lazy"
                />
              ) : (
                <div className="flex h-full w-full items-center justify-center text-muted">
                  <Fingerprint className="h-6 w-6" />
                </div>
              )}
            </div>
          ) : null}
          <div className="min-w-0">
            <div className={listTitleClass} title={title}>
              {title}
            </div>
            {density.showMeta && face.performerId ? (
              <div className="mt-1 flex flex-wrap items-center gap-1.5 text-[11px] text-secondary">
                <Badge
                  icon={<Link2 className="h-3 w-3" />}
                  label={face.performerName || `Performer #${face.performerId}`}
                />
              </div>
            ) : null}
          </div>
        </div>
        <div className="hidden text-xs text-secondary lg:block">{face.detectionCount}</div>
        <div className="hidden text-xs text-secondary lg:block">
          {face.videoCount} / {face.imageCount}
        </div>
        <div className={face.performerId || !face.topSuggestion ? "hidden lg:block" : "min-w-0"}>
          {face.performerId ? (
            <LinkedPerformerSummary face={face} onNavigate={onNavigate} canReadPerformers={canReadPerformers} compact />
          ) : (
            <TopSuggestionFooter
              face={face}
              suggestion={face.topSuggestion}
              onNavigate={onNavigate}
              canReadPerformers={canReadPerformers}
              canWriteFaces={canWriteFaces}
              onOpenCompare={onOpenCompare}
              onLinkSuggestion={onLinkSuggestion}
              onRejectSuggestion={onRejectSuggestion}
              actionDisabled={actionDisabled}
              compact
            />
          )}
        </div>
        <div className="hidden text-xs text-secondary lg:block">{formatDate(face.updatedAt)}</div>
        <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-[11px] text-secondary lg:hidden">
          <span>{face.detectionCount} detections</span>
          <span>{face.videoCount} videos</span>
          <span>{face.imageCount} images</span>
        </div>
      </div>
    </div>
  );
}

export function TopSuggestionFooter({
  face,
  suggestion,
  onNavigate,
  canReadPerformers,
  canWriteFaces,
  onOpenCompare,
  onLinkSuggestion,
  onRejectSuggestion,
  actionDisabled,
  compact = false,
}: {
  face: Face;
  suggestion?: FaceTopSuggestion;
  onNavigate: (r: any) => void;
  canReadPerformers: boolean;
  canWriteFaces: boolean;
  onOpenCompare: (suggestion: FaceTopSuggestion) => void;
  onLinkSuggestion: (suggestion: FaceTopSuggestion) => void;
  onRejectSuggestion: (suggestion: FaceTopSuggestion) => void;
  actionDisabled?: boolean;
  compact?: boolean;
}) {
  if (!suggestion) {
    // The list row already shows the name in its own column; the card has nowhere else for it.
    const name = compact ? undefined : faceStoredName(face);
    return (
      <div className="space-y-1">
        {name ? (
          <div className="truncate text-sm font-medium text-foreground" title={name}>
            {name}
          </div>
        ) : null}
        <div className="text-xs text-secondary">No top suggestion yet.</div>
      </div>
    );
  }

  const localPerformerId =
    suggestion.localPerformerId ?? (suggestion.performerId > 0 ? suggestion.performerId : undefined);
  const performerLinkProps =
    localPerformerId != null && canReadPerformers
      ? createNestedRouteLinkProps<HTMLAnchorElement>({ page: "performer", id: localPerformerId }, () =>
          onNavigate({ page: "performer", id: localPerformerId }),
        )
      : null;

  return (
    <div className={`relative z-20 flex items-center gap-3 ${compact ? "min-w-0" : ""}`}>
      <div className={`${compact ? "h-10 w-10" : "h-12 w-12"} shrink-0 overflow-hidden rounded-xl bg-surface/80`}>
        {suggestion.coverImageUrl ? (
          <LoadedImage
            src={suggestion.coverImageUrl}
            alt={suggestion.performerName}
            className="h-full w-full object-cover object-top"
            loading="lazy"
          />
        ) : (
          <div className="flex h-full w-full items-center justify-center text-muted">
            <Fingerprint className="h-5 w-5" />
          </div>
        )}
      </div>
      <div className="min-w-0 flex-1 space-y-1">
        {compact ? (
          <div className="text-[11px] font-medium text-muted lg:hidden">Top match</div>
        ) : (
          <div className="text-[11px] font-semibold uppercase tracking-wide text-muted">Top suggestion</div>
        )}
        {performerLinkProps ? (
          <a
            {...performerLinkProps}
            className="block truncate text-sm font-medium text-accent hover:underline"
            title={suggestion.performerName}
          >
            {suggestion.performerName}
          </a>
        ) : suggestion.externalUrl ? (
          <a
            href={suggestion.externalUrl}
            onClick={(event) => event.stopPropagation()}
            target="_blank"
            rel="noopener noreferrer"
            className="block truncate text-sm font-medium text-accent hover:underline"
            title={suggestion.performerName}
          >
            {suggestion.performerName}
          </a>
        ) : (
          <div className="truncate text-sm font-medium text-foreground" title={suggestion.performerName}>
            {suggestion.performerName}
          </div>
        )}
        <div
          className={
            canWriteFaces && !compact ? "truncate pr-24 text-xs text-secondary" : "truncate text-xs text-secondary"
          }
        >
          {formatPercent(suggestion.confidence)}% confidence
        </div>
      </div>
      {canWriteFaces ? (
        <div className={`z-20 flex shrink-0 items-center gap-1.5 ${compact ? "" : "absolute bottom-0 right-0"}`}>
          <button
            type="button"
            onClick={(event) => {
              event.preventDefault();
              event.stopPropagation();
              onLinkSuggestion(suggestion);
            }}
            disabled={actionDisabled}
            title={`Link to top suggestion: ${suggestion.performerName}`}
            aria-label="Link top suggestion"
            className="inline-flex items-center gap-1 rounded-lg border border-accent bg-accent/10 px-1.5 py-1 text-xs font-medium text-accent transition-colors hover:bg-accent/15 disabled:cursor-not-allowed disabled:opacity-60"
          >
            <Link2 className="h-3.5 w-3.5" />
            <span className="sr-only">Link</span>
          </button>
          <button
            type="button"
            onClick={(event) => {
              event.preventDefault();
              event.stopPropagation();
              onOpenCompare(suggestion);
            }}
            disabled={actionDisabled}
            title="Compare"
            aria-label="Compare top suggestion"
            className="inline-flex items-center gap-1 rounded-lg border border-border px-1.5 py-1 text-xs font-medium text-foreground transition-colors hover:border-accent hover:text-accent disabled:cursor-not-allowed disabled:opacity-60"
          >
            <Fingerprint className="h-3.5 w-3.5" />
            <span className="sr-only">Compare</span>
          </button>
          <button
            type="button"
            onClick={(event) => {
              event.preventDefault();
              event.stopPropagation();
              onRejectSuggestion(suggestion);
            }}
            disabled={actionDisabled}
            title={`Reject: not ${suggestion.performerName}`}
            aria-label="Reject top suggestion"
            className="inline-flex items-center gap-1 rounded-lg border border-border px-1.5 py-1 text-xs font-medium text-foreground transition-colors hover:border-red-400 hover:text-red-400 disabled:cursor-not-allowed disabled:opacity-60"
          >
            <X className="h-3.5 w-3.5" />
            <span className="sr-only">Reject</span>
          </button>
        </div>
      ) : null}
    </div>
  );
}

function LinkedPerformerSummary({
  face,
  onNavigate,
  canReadPerformers,
  compact = false,
}: {
  face: Face;
  onNavigate: (r: any) => void;
  canReadPerformers: boolean;
  compact?: boolean;
}) {
  const performerId = face.performerId;
  if (performerId == null) {
    return null;
  }

  const performerLinkProps = canReadPerformers
    ? createNestedRouteLinkProps<HTMLAnchorElement>({ page: "performer", id: performerId }, () =>
        onNavigate({ page: "performer", id: performerId }),
      )
    : null;

  return (
    <div className={`relative z-10 ${compact ? "text-xs" : "space-y-1"}`}>
      <div className="flex items-center gap-1 text-[11px] font-semibold uppercase tracking-wide text-muted">
        <Link2 className="h-3 w-3 shrink-0 text-emerald-500" aria-hidden="true" />
        Linked performer
      </div>
      {performerLinkProps ? (
        <a
          {...performerLinkProps}
          className="truncate text-sm font-medium text-accent hover:underline"
          title={face.performerName || `Performer #${performerId}`}
        >
          {face.performerName || `Performer #${performerId}`}
        </a>
      ) : (
        <div
          className="truncate text-sm font-medium text-foreground"
          title={face.performerName || `Performer #${performerId}`}
        >
          {face.performerName || `Performer #${performerId}`}
        </div>
      )}
    </div>
  );
}

function Badge({ icon, label }: { icon: React.ReactNode; label: string }) {
  return (
    <span className="inline-flex items-center gap-1 rounded-full border border-white/15 bg-black/35 px-2 py-0.5 text-[10px] font-medium text-white">
      {icon}
      {label}
    </span>
  );
}

function formatPercent(value: number) {
  const scaled = value <= 1 ? value * 100 : value;
  return Math.max(0, Math.min(100, Math.round(scaled)));
}
