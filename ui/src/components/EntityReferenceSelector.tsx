import { useEffect, useMemo, useState, type ReactNode } from "react";
import { useMutation, useQueries, useQuery, useQueryClient } from "@tanstack/react-query";
import { MoreVertical, Plus, X } from "lucide-react";
import { audios, faces, galleries, groups, images, performers, texts, videos, studios, tags } from "../api/client";
import type {
  Audio,
  CustomFieldType,
  Face,
  Gallery,
  Group,
  Image,
  Performer,
  Video,
  Studio,
  Tag,
  TagProvenance,
  TextDocument,
} from "../api/types";
import { CHIP_HOVER_WRAPPER, TagChipHover } from "./TagProvenanceHover";
import { PerformerMediaHover, type TagMediaReference } from "./EntityMedia";
import { ChipActionMenu } from "./shared";
import { useChipNavigation } from "../hooks/useChipNavigation";
import { TagGroupMarker, getTagChipColorStyle } from "./TagChipAppearance";
import { rankSearchOptions } from "../utils/searchRanking";
import { toTagOption } from "../utils/tags";
import { toPerformerOption } from "../utils/performers";
import { AutocompleteDropdown } from "./AutocompleteDropdown";
import { useAutocomplete, type AutocompleteItem } from "../hooks/useAutocomplete";
import { getApiValidationFailureDetail } from "../utils/requestFailure";
import { normalizeQueryError } from "../utils/queryLoadState";
import { ListLoadError } from "./ListLoadError";

export type EntityReferenceType =
  | Extract<CustomFieldType, "tag" | "performer" | "studio" | "video" | "gallery" | "image" | "group">
  | "face"
  // Not custom field types, so they stay out of REFERENCE_TYPES; pickers ask for them by name.
  | "audio"
  | "text";

export interface EntityReferenceOption {
  id: number;
  label: string;
  secondaryLabel?: string;
  favorite?: boolean;
  /** Tags only: the colors and group a chip wears, matching the tag's badge on the Details tab. */
  tagColor?: string | null;
  tagGroupColor?: string | null;
  tagGroupName?: string | null;
  /** Tags only: what the tag means and its image, shown when hovering its chip or result as on the Details tab. */
  tagDescription?: string | null;
  tagImagePath?: string | null;
  tagHasImage?: boolean;
  /** Tags only: other names the tag is known by. The server rejects a new tag named as one of them. */
  aliases?: string[];
  /** Performers only: the portrait shown when hovering their chip or result, as on their card. */
  performerImagePath?: string | null;
  /** Groups only: a dynamic group gets its items from its query, so nothing can be added to it by hand. */
  dynamicGroup?: boolean;
}

/** Whether the option is named `text`, by its label or one of its aliases. */
function isNamed(option: EntityReferenceOption, text: string) {
  const name = text.trim().toLowerCase();
  return option.label.toLowerCase() === name || (option.aliases ?? []).some((alias) => alias.toLowerCase() === name);
}

/** Why a typed name offers neither a result nor Create: the entity it names is already selected. */
function AlreadySelectedNotice({ option, typed }: { option: EntityReferenceOption; typed: string }) {
  return (
    <div className="px-3 py-2 text-sm text-muted">
      {option.label.toLowerCase() === typed.toLowerCase()
        ? `“${option.label}” is already added.`
        : `“${typed}” is an alias of “${option.label}”, which is already added.`}
    </div>
  );
}

/** Why the server refused to create the typed name, shown where Create was so it is not offered again. */
function CreateFailureNotice({ error }: { error: unknown }) {
  return (
    <div role="alert" className="border-t border-border px-3 py-2 text-sm text-red-400">
      {getApiValidationFailureDetail(error)}
    </div>
  );
}

/** A tag's chip tint and group dot, or nothing for other entities and uncolored tags. */
function tagChipAppearance(option: EntityReferenceOption | undefined) {
  return {
    style: getTagChipColorStyle(option?.tagColor ?? option?.tagGroupColor),
    marker: <TagGroupMarker color={option?.tagGroupColor} name={option?.tagGroupName} />,
  };
}

/** The tag a chip's or result's hover describes, as the Details tab's badge does, or nothing for other entities. */
function tagHoverTag(
  entityType: EntityReferenceType,
  option: EntityReferenceOption | undefined,
): TagMediaReference | undefined {
  if (entityType !== "tag" || !option) return undefined;
  return {
    id: option.id,
    name: option.label,
    description: option.tagDescription ?? undefined,
    tagGroupName: option.tagGroupName,
    tagGroupColor: option.tagGroupColor,
    imagePath: option.tagImagePath ?? undefined,
    hasImage: option.tagHasImage,
  };
}

// A result's hover area reaches into the row's padding (px-3 py-2), so hovering anywhere on the row shows it.
const RESULT_HOVER_WRAPPER = "-mx-3 -my-2 flex min-w-0 flex-1 px-3 py-2";

/** A chip's or result's hover: a tag's details or a performer's portrait, or nothing for other entities. */
function ReferenceHover({
  entityType,
  option,
  provenance,
  wrapperClassName = CHIP_HOVER_WRAPPER,
  children,
}: {
  entityType: EntityReferenceType;
  option: EntityReferenceOption | undefined;
  provenance?: TagProvenance[];
  wrapperClassName?: string;
  children: ReactNode;
}) {
  // Sources are a tag concept, so a chip given provenance keeps the sources popup whatever its entity.
  if (entityType === "performer" && option && !provenance?.length) {
    return (
      <PerformerMediaHover
        performer={{ id: option.id, name: option.label, imagePath: option.performerImagePath }}
        wrapperClassName={wrapperClassName}
      >
        {children}
      </PerformerMediaHover>
    );
  }
  return (
    <TagChipHover tag={tagHoverTag(entityType, option)} provenance={provenance} wrapperClassName={wrapperClassName}>
      {children}
    </TagChipHover>
  );
}

type ReferenceAutocompleteValue = { kind: "entity"; option: EntityReferenceOption } | { kind: "create"; query: string };

// Enter without a highlighted option picks the result named exactly as typed, by name or alias. Create is never
// offered alongside such a result, so this cannot stand in for a Create the person meant.
const matchesTypedName = (value: ReferenceAutocompleteValue, inputValue: string) =>
  value.kind === "entity" && isNamed(value.option, inputValue);

function buildReferenceAutocompleteItems(
  options: EntityReferenceOption[],
  createQuery: string | false | undefined,
  createPending: boolean,
  optionsDisabled = false,
): AutocompleteItem<ReferenceAutocompleteValue>[] {
  const items: AutocompleteItem<ReferenceAutocompleteValue>[] = options.map((option) => ({
    key: `entity:${option.id}`,
    value: { kind: "entity", option },
    disabled: optionsDisabled,
  }));
  if (createQuery) {
    items.push({
      key: "create",
      value: { kind: "create", query: createQuery },
      disabled: createPending,
    });
  }
  return items;
}

const REFERENCE_TYPES = new Set<string>(["tag", "performer", "studio", "video", "gallery", "image", "group", "face"]);

const CREATABLE_TYPES = new Set<EntityReferenceType>(["tag", "performer", "group", "studio", "gallery"]);

const NAME_MATCH_ENTITY_TYPES = new Set<EntityReferenceType>(["tag", "performer", "studio", "group"]);

const ENTITY_LABELS: Record<EntityReferenceType, { singular: string; plural: string; sort: string }> = {
  tag: { singular: "tag", plural: "tags", sort: "name" },
  performer: { singular: "performer", plural: "performers", sort: "name" },
  face: { singular: "face", plural: "faces", sort: "label" },
  studio: { singular: "studio", plural: "studios", sort: "name" },
  video: { singular: "video", plural: "videos", sort: "title" },
  gallery: { singular: "gallery", plural: "galleries", sort: "title" },
  image: { singular: "image", plural: "images", sort: "title" },
  group: { singular: "group", plural: "groups", sort: "name" },
  audio: { singular: "audio", plural: "audios", sort: "title" },
  text: { singular: "text", plural: "texts", sort: "title" },
};

/** The entity types a custom field can point at: every picker type except audio and text. */
export type CustomFieldReferenceType = Exclude<EntityReferenceType, "audio" | "text">;

export function isEntityReferenceType(type: string | undefined): type is CustomFieldReferenceType {
  return Boolean(type && REFERENCE_TYPES.has(type));
}

export function getEntityReferenceLabel(type: EntityReferenceType) {
  return ENTITY_LABELS[type];
}

export function parseEntityReferenceIds(value: unknown): number[] {
  const values = Array.isArray(value) ? value : value == null || value === "" ? [] : [value];
  const ids: number[] = [];

  for (const entry of values) {
    const id = parseEntityReferenceId(entry);
    if (id != null && !ids.includes(id)) {
      ids.push(id);
    }
  }

  return ids;
}

export function parseEntityReferenceId(value: unknown): number | undefined {
  if (typeof value === "number" && Number.isInteger(value)) {
    return value;
  }

  if (typeof value === "string" && value.trim() !== "") {
    const parsed = Number(value);
    return Number.isInteger(parsed) ? parsed : undefined;
  }

  if (value && typeof value === "object") {
    const candidate = value as { id?: unknown; value?: unknown };
    return parseEntityReferenceId(candidate.id ?? candidate.value);
  }

  return undefined;
}

export function EntityReferenceSelector({
  entityType,
  value,
  onChange,
  placeholder,
  disabled = false,
  inputClassName,
  inputId,
  inputAriaLabel,
  excludeIds,
  creatable = true,
  resultsMaxHeight,
  selectedDisplay = "chip",
  selectedLabel,
  allowCreate = true,
  dropdownPortalContainer,
  autoFocus = false,
  onSearchFailedChange,
}: {
  entityType: EntityReferenceType;
  value?: number;
  onChange: (value: number | undefined, option?: EntityReferenceOption) => void;
  placeholder?: string;
  disabled?: boolean;
  inputClassName?: string;
  /** Associates the selector input with an external label. */
  inputId?: string;
  /** Accessible name for the search input when no external label is associated. */
  inputAriaLabel?: string;
  excludeIds?: Iterable<number>;
  creatable?: boolean;
  resultsMaxHeight?: number;
  selectedDisplay?: "chip" | "input";
  selectedLabel?: string;
  /** Hides create-new when false. The server remains authoritative when creation is enabled. */
  allowCreate?: boolean;
  /** Keeps the portalled results inside an interaction surface such as an extension dialog. */
  dropdownPortalContainer?: HTMLElement | null;
  /** Focuses the search input when it appears, for a selector opened by a button. */
  autoFocus?: boolean;
  /**
   * Reports whether the search for the typed text failed, for a page that offers its own way to create the entity.
   * It is false again once the search is retried, changed or cleared, or the selector goes away. Pass a stable function.
   */
  onSearchFailedChange?: (failed: boolean) => void;
}) {
  const [searchText, setSearchText] = useState("");
  const trimmedSearch = searchText.trim();
  const labels = getEntityReferenceLabel(entityType);
  const queryClient = useQueryClient();

  const {
    data: searchResults,
    isPending,
    isPlaceholderData,
    isError,
    isFetching,
    error: searchError,
    errorUpdateCount,
    refetch,
  } = useQuery({
    queryKey: ["entity-reference-selector", entityType, trimmedSearch],
    queryFn: () => searchEntityReferences(entityType, trimmedSearch),
    enabled: !disabled && trimmedSearch.length >= 1,
    staleTime: 60_000,
    placeholderData: (previousData) => previousData,
  });

  const searchFailed = isError && !isFetching;
  const typedSearchFailed = trimmedSearch !== "" && searchFailed;
  useEffect(() => {
    if (!typedSearchFailed || !onSearchFailedChange) return;
    onSearchFailedChange(true);
    return () => onSearchFailedChange(false);
  }, [onSearchFailedChange, typedSearchFailed]);
  // The current text has no answer yet, also when the request is paused offline, so nothing is reported as missing.
  const searchUnanswered = isPending || isPlaceholderData || isError;
  // Create stays in place while typing goes on, but not after this very search failed: the name may exist.
  const createBlocked = isPending || isError || (isPlaceholderData && errorUpdateCount > 0);

  // Always searched on the server: a list of every entity already in the cache (the filter chips' first 5,000
  // by name, say) may hold only part of the library.
  const searchOptions = useMemo(
    () => rankSearchOptions(searchResults ?? [], trimmedSearch).slice(0, 25),
    [searchResults, trimmedSearch],
  );
  const selectedSearchOption = searchOptions.find((option) => option.id === value);
  const { data: selectedOption, isLoading: selectedLoading } = useQuery({
    queryKey: ["entity-reference-selector", entityType, "selected", value],
    queryFn: () => getEntityReference(entityType, value as number),
    enabled: typeof value === "number" && !selectedSearchOption,
    staleTime: 60_000,
  });

  const selected = selectedSearchOption ?? selectedOption;
  const selectedAppearance = tagChipAppearance(selected);
  const selectedInputLabel =
    selected?.label ?? selectedLabel?.trim() ?? (selectedLoading ? `Loading ${labels.singular}...` : "");
  const showSelectedInInput =
    selectedDisplay === "input" && typeof value === "number" && searchText === "" && selectedInputLabel !== "";
  const excluded = useMemo(() => new Set(excludeIds ?? []), [excludeIds]);
  const visibleResults = useMemo(
    () => searchOptions.filter((option) => option.id !== value && !excluded.has(option.id)),
    [excluded, searchOptions, value],
  );
  const selectedMatch = searchOptions.find((option) => option.id === value && isNamed(option, trimmedSearch));

  const canCreate = allowCreate && CREATABLE_TYPES.has(entityType);
  const exactMatchExists = useMemo(
    () => searchOptions.some((o) => isNamed(o, trimmedSearch)),
    [searchOptions, trimmedSearch],
  );

  const createMutation = useMutation({
    // The server's reason (a name taken by another tag's alias, say) shows under the input instead.
    meta: { suppressGlobalError: true },
    mutationFn: async (entityName: string) => {
      switch (entityType) {
        case "tag":
          return tags.create({ name: entityName });
        case "performer":
          return performers.create({ name: entityName });
        case "group":
          return groups.create({ name: entityName });
        case "studio":
          return studios.create({ name: entityName });
        case "gallery":
          return galleries.create({ title: entityName });
        default:
          throw new Error(`Cannot create entity of type ${entityType}`);
      }
    },
    onSuccess: (result, entityName) => {
      onChange(result.id, { id: result.id, label: entityName });
      setSearchText("");
      queryClient.invalidateQueries({ queryKey: [labels.plural] });
      // Searches made before the create would offer it as new again.
      queryClient.invalidateQueries({ queryKey: ["entity-reference-selector", entityType] });
    },
  });

  // Tied to the name it was for, so the reason goes away once the search changes or is cleared.
  const createFailed = createMutation.isError && createMutation.variables === trimmedSearch;
  const showCreateOption =
    trimmedSearch && !createBlocked && creatable && canCreate && !exactMatchExists && !createFailed;
  const autocompleteItems = useMemo(
    () =>
      buildReferenceAutocompleteItems(
        visibleResults,
        showCreateOption ? trimmedSearch : false,
        createMutation.isPending,
        isPlaceholderData,
      ),
    [createMutation.isPending, isPlaceholderData, showCreateOption, trimmedSearch, visibleResults],
  );
  const { activeKey, getOptionProps, inputProps, inputRef, isOpen, listboxProps, listboxRef } = useAutocomplete({
    items: autocompleteItems,
    inputValue: searchText,
    onInputValueChange: setSearchText,
    disabled,
    busy: isPlaceholderData,
    preserveActiveKeyOnInputChange: true,
    matchesInput: matchesTypedName,
    onSelect: (item) => {
      if (item.kind === "create") {
        createMutation.mutate(item.query);
        return false;
      }
      onChange(item.option.id, item.option);
      setSearchText("");
    },
  });

  const nothingToShow = visibleResults.length === 0 && !showCreateOption && !selectedMatch && !createFailed;
  // A failed search without results shows only its error, which is outside the list.
  const showDropdown = Boolean(trimmedSearch) && isOpen && !(searchFailed && nothingToShow);

  return (
    <div className="relative flex min-w-0 flex-col gap-2">
      {typeof value === "number" && selectedDisplay === "chip" ? (
        <div className="flex flex-wrap gap-1">
          <ReferenceHover entityType={entityType} option={selected}>
            <span
              style={selectedAppearance.style}
              className="inline-flex max-w-full items-center gap-1 rounded border border-border bg-card px-2 py-0.5 text-[10px] text-foreground"
            >
              {selectedAppearance.marker}
              <span className="min-w-0 truncate">
                {selected?.label ??
                  (selectedLoading ? `Loading ${labels.singular}...` : `Unavailable ${labels.singular}`)}
              </span>
              {selected?.secondaryLabel ? <span className="text-muted">{selected.secondaryLabel}</span> : null}
              <button
                type="button"
                onClick={() => onChange(undefined)}
                className="hover:text-red-400"
                aria-label={`Clear selected ${labels.singular}`}
                disabled={disabled}
              >
                <X className="h-2.5 w-2.5" />
              </button>
            </span>
          </ReferenceHover>
        </div>
      ) : null}

      <div className="relative">
        <input
          ref={inputRef}
          {...inputProps}
          aria-expanded={showDropdown}
          aria-controls={showDropdown ? inputProps["aria-controls"] : undefined}
          id={inputId}
          type="text"
          autoFocus={autoFocus}
          value={showSelectedInInput ? selectedInputLabel : searchText}
          onFocus={(event) => {
            inputProps.onFocus(event);
            if (showSelectedInInput) {
              event.currentTarget.select();
            }
          }}
          placeholder={placeholder ?? `Search ${labels.plural}...`}
          aria-label={inputAriaLabel}
          disabled={disabled}
          className={
            inputClassName ??
            "w-full rounded border border-border bg-input px-3 py-2 text-sm text-foreground placeholder:text-muted disabled:opacity-50 focus:border-accent focus:outline-none"
          }
        />
        {selectedDisplay === "input" && typeof value === "number" ? (
          <button
            type="button"
            onClick={() => {
              setSearchText("");
              onChange(undefined);
              inputRef.current?.focus();
            }}
            className="absolute right-2 top-1/2 -translate-y-1/2 rounded p-1 text-muted hover:text-foreground disabled:opacity-50"
            aria-label={`Clear selected ${labels.singular}`}
            disabled={disabled}
          >
            <X className="h-3 w-3" />
          </button>
        ) : null}
      </div>

      {typedSearchFailed ? (
        <ListLoadError
          error={normalizeQueryError(searchError) ?? new Error("Search failed")}
          onRetry={() => {
            // The button goes away with the error, so the focus returns to the search.
            inputRef.current?.focus();
            void refetch();
          }}
          title={`Could not search ${labels.plural}`}
          className=""
        />
      ) : null}

      {showDropdown ? (
        <AutocompleteDropdown
          anchorRef={inputRef}
          containerRef={listboxRef}
          portalContainer={dropdownPortalContainer}
          maxHeight={resultsMaxHeight}
          className="rounded border border-border bg-surface"
          {...listboxProps}
        >
          {nothingToShow ? (
            <div className="px-3 py-2 text-sm text-muted">
              {searchUnanswered ? "Loading..." : `No ${labels.plural} found`}
            </div>
          ) : null}
          {selectedMatch ? <AlreadySelectedNotice option={selectedMatch} typed={trimmedSearch} /> : null}
          {visibleResults.map((option, index) => (
            <button
              key={option.id}
              {...getOptionProps<HTMLButtonElement>(autocompleteItems[index])}
              type="button"
              className={`flex w-full min-w-0 items-center justify-between gap-2 px-3 py-2 text-left text-sm ${activeKey === autocompleteItems[index].key ? "bg-accent text-white" : "text-foreground hover:bg-card"}`}
            >
              <ReferenceHover entityType={entityType} option={option} wrapperClassName={RESULT_HOVER_WRAPPER}>
                <span className="inline-flex min-w-0 items-center gap-2">
                  <span className="truncate">{option.label}</span>
                </span>
              </ReferenceHover>
              {option.secondaryLabel ? (
                <span className="shrink-0 text-xs text-muted">{option.secondaryLabel}</span>
              ) : null}
            </button>
          ))}
          {showCreateOption ? (
            <button
              {...getOptionProps<HTMLButtonElement>(autocompleteItems[autocompleteItems.length - 1])}
              type="button"
              disabled={createMutation.isPending}
              className={`flex w-full items-center gap-2 border-t border-border px-3 py-2 text-left text-sm disabled:opacity-50 ${activeKey === autocompleteItems[autocompleteItems.length - 1].key ? "bg-accent text-white" : "text-accent hover:bg-card"}`}
            >
              {createMutation.isPending ? (
                <span className="text-muted">Creating...</span>
              ) : (
                <>
                  <Plus className="h-3 w-3" />
                  <span>Create &ldquo;{trimmedSearch}&rdquo;</span>
                </>
              )}
            </button>
          ) : null}
          {createFailed ? <CreateFailureNotice error={createMutation.error} /> : null}
        </AutocompleteDropdown>
      ) : null}
    </div>
  );
}

export function EntityReferenceMultiSelector({
  entityType,
  values,
  onChange,
  placeholder,
  emptyMessage,
  disabled = false,
  inputClassName,
  inputAriaLabel,
  resultsClassName,
  resultsMaxHeight,
  containerClassName,
  excludeIds,
  lockedIds,
  valueTitles,
  creatable = true,
  selectedProvenanceById,
  reportableIds,
  onReportIncorrect,
  onAdjustThreshold,
  seedOptions,
  allowCreate = true,
  excludeDynamicGroups = false,
}: {
  entityType: EntityReferenceType;
  values: number[];
  onChange: (values: number[]) => void;
  placeholder?: string;
  emptyMessage?: string;
  disabled?: boolean;
  inputClassName?: string;
  /** Accessible name for the search input when no external label is associated. */
  inputAriaLabel?: string;
  resultsClassName?: string;
  resultsMaxHeight?: number;
  containerClassName?: string;
  // Known id→label options for already-selected values (e.g. from the parent entity's payload),
  // so selected chips render instantly without a per-id fetch each. See useEntityReferenceOptions.
  seedOptions?: EntityReferenceOption[];
  excludeIds?: Iterable<number>;
  lockedIds?: Iterable<number>;
  /** A note per selected value, shown on hover and to screen readers (how the owner matched it, say). */
  valueTitles?: Record<number, string>;
  creatable?: boolean;
  selectedProvenanceById?: Record<number, TagProvenance[] | undefined>;
  // Locked chips whose id is in reportableIds get the same "⋯" correction menu as the Details tab.
  reportableIds?: Iterable<number>;
  onReportIncorrect?: (id: number) => void;
  onAdjustThreshold?: (id: number) => void;
  /** Hides create-new when false. The server remains authoritative when creation is enabled. */
  allowCreate?: boolean;
  /**
   * Groups only: leaves dynamic groups out of the results, for pickers that add fixed items to the chosen groups.
   * A dynamic group's page shows what its query finds, so an item added to it would never appear there.
   */
  excludeDynamicGroups?: boolean;
}) {
  const [searchText, setSearchText] = useState("");
  const trimmedSearch = searchText.trim();
  const labels = getEntityReferenceLabel(entityType);
  const queryClient = useQueryClient();

  const cachedOptions = useMemo(
    () => getCachedEntityReferenceOptions(queryClient, entityType),
    [entityType, queryClient],
  );

  const {
    data: searchResults,
    isLoading,
    isPlaceholderData,
  } = useQuery({
    queryKey: ["entity-reference-selector", entityType, trimmedSearch],
    queryFn: () => searchEntityReferences(entityType, trimmedSearch),
    enabled: !disabled && trimmedSearch.length >= 1,
    staleTime: 60_000,
    placeholderData: (previousData) => previousData,
  });

  // Always searched on the server: a list of every entity already in the cache (the filter chips' first 5,000
  // by name, say) may hold only part of the library.
  const searchOptions = useMemo(
    () =>
      rankSearchOptions(
        excludeDynamicGroups ? (searchResults ?? []).filter((option) => !option.dynamicGroup) : (searchResults ?? []),
        trimmedSearch,
      ).slice(0, 25),
    [excludeDynamicGroups, searchResults, trimmedSearch],
  );
  // Resolve chip labels from options we already have in memory before falling back to per-id fetches:
  // the warm "all" list, the current search results and caller-provided seeds (parent entity payload).
  // Without this, each selected chip fires its own authz-gated GET-by-id, which both shows "Loading…"
  // for seconds and saturates the browser connection pool so the search request queues behind it.
  // The seeds go last so they win: the parent's payload is fresher than a cached list (a tag's group color
  // can have changed since), and it is what the entity's Details view draws from.
  const chipSeedOptions = useMemo(
    () => [...(cachedOptions ?? []), ...searchOptions, ...(seedOptions ?? [])],
    [seedOptions, cachedOptions, searchOptions],
  );
  const selectedOptions = useEntityReferenceOptions(entityType, values, chipSeedOptions);
  const excluded = useMemo(() => new Set(excludeIds ?? []), [excludeIds]);
  const locked = useMemo(() => new Set(lockedIds ?? []), [lockedIds]);
  const reportable = useMemo(() => new Set(reportableIds ?? []), [reportableIds]);
  const visibleResults = useMemo(
    () => searchOptions.filter((option) => !values.includes(option.id) && !excluded.has(option.id)),
    [excluded, searchOptions, values],
  );
  const selectedMatch = searchOptions.find((option) => values.includes(option.id) && isNamed(option, trimmedSearch));

  const canCreate = allowCreate && CREATABLE_TYPES.has(entityType);
  const exactMatchExists = useMemo(
    () => searchOptions.some((o) => isNamed(o, trimmedSearch)),
    [searchOptions, trimmedSearch],
  );

  const createMutation = useMutation({
    // The server's reason (a name taken by another tag's alias, say) shows under the input instead.
    meta: { suppressGlobalError: true },
    mutationFn: async (name: string) => {
      switch (entityType) {
        case "tag":
          return tags.create({ name });
        case "performer":
          return performers.create({ name });
        case "group":
          return groups.create({ name });
        case "studio":
          return studios.create({ name });
        case "gallery":
          return galleries.create({ title: name });
        default:
          throw new Error(`Cannot create entity of type ${entityType}`);
      }
    },
    onSuccess: (result) => {
      onChange([...values, result.id]);
      setSearchText("");
      queryClient.invalidateQueries({ queryKey: [labels.plural] });
      // Searches made before the create would offer it as new again.
      queryClient.invalidateQueries({ queryKey: ["entity-reference-selector", entityType] });
    },
  });

  // Tied to the name it was for, so the reason goes away once the search changes or is cleared.
  const createFailed = createMutation.isError && createMutation.variables === trimmedSearch;
  const showCreateOption = trimmedSearch && !isLoading && creatable && canCreate && !exactMatchExists && !createFailed;
  const autocompleteItems = useMemo(
    () =>
      buildReferenceAutocompleteItems(
        visibleResults,
        showCreateOption ? trimmedSearch : false,
        createMutation.isPending,
        isPlaceholderData,
      ),
    [createMutation.isPending, isPlaceholderData, showCreateOption, trimmedSearch, visibleResults],
  );
  const { activeKey, getOptionProps, inputProps, inputRef, isOpen, listboxProps, listboxRef } = useAutocomplete({
    items: autocompleteItems,
    inputValue: searchText,
    onInputValueChange: setSearchText,
    disabled,
    busy: isPlaceholderData,
    preserveActiveKeyOnInputChange: true,
    matchesInput: matchesTypedName,
    onSelect: (item) => {
      if (item.kind === "create") {
        createMutation.mutate(item.query);
        return false;
      }
      onChange([...values, item.option.id]);
      setSearchText("");
    },
  });

  const chips = useChipNavigation({ inputRef, values, locked, disabled, onChange });
  const menuId = chips.menuId;
  const canAct = (id: number) =>
    !disabled && (!locked.has(id) || (reportable.has(id) && !!(onReportIncorrect || onAdjustThreshold)));
  const showHint = !!values.length && !disabled;

  return (
    <div className={`relative group/reference ${containerClassName ?? "flex flex-col gap-2"}`}>
      {values.length > 0 ? (
        <div
          ref={chips.chipsRef}
          role="group"
          aria-label={"Selected " + labels.plural}
          className="peer/chips flex flex-wrap gap-1"
        >
          {values.map((id, index) => {
            const option = selectedOptions.get(id);
            const lockedValue = locked.has(id);
            const name = option?.label ?? labels.singular;
            const appearance = tagChipAppearance(option);
            const chip = (
              <span
                {...chips.chipProps(id, index, canAct(id))}
                aria-label={[name, option?.secondaryLabel, valueTitles?.[id], lockedValue ? "Locked" : null]
                  .filter(Boolean)
                  .join(", ")}
                style={appearance.style}
                className="inline-flex items-center gap-1 rounded border border-border bg-card px-2 py-0.5 text-[10px] text-foreground focus-visible:outline-2 focus-visible:outline-offset-2 focus-visible:outline-accent"
                title={[lockedValue ? "Derived tag" : null, valueTitles?.[id]].filter(Boolean).join(" · ") || undefined}
              >
                {appearance.marker}
                <span>{option?.label ?? `Loading ${labels.singular}...`}</span>
                {valueTitles?.[id] ? <span className="sr-only"> ({valueTitles[id]})</span> : null}
                {option?.secondaryLabel ? <span className="text-muted">{option.secondaryLabel}</span> : null}
                {!lockedValue ? (
                  <button
                    type="button"
                    tabIndex={-1}
                    onClick={() => chips.remove(id)}
                    className="hover:text-red-400"
                    aria-label={`Remove ${option?.label ?? labels.singular}`}
                    disabled={disabled}
                  >
                    <X className="h-2.5 w-2.5" />
                  </button>
                ) : canAct(id) ? (
                  <button
                    type="button"
                    aria-label={"More actions for " + name}
                    title="More actions"
                    tabIndex={-1}
                    aria-haspopup="menu"
                    aria-expanded={menuId === id}
                    className="-my-0.5 -mr-1 inline-flex items-center rounded px-0.5 text-muted transition hover:text-foreground"
                    onClick={(event) => {
                      event.preventDefault();
                      event.stopPropagation();
                      chips.openMenu(id, event.currentTarget);
                    }}
                  >
                    <MoreVertical className="h-3 w-3" />
                  </button>
                ) : null}
              </span>
            );
            return (
              <ReferenceHover
                key={id}
                entityType={entityType}
                option={option}
                provenance={selectedProvenanceById?.[id]}
              >
                {chip}
              </ReferenceHover>
            );
          })}
        </div>
      ) : null}

      {menuId !== null && values.includes(menuId) && canAct(menuId) && (
        <ChipActionMenu
          anchorRef={chips.anchorRef}
          name={selectedOptions.get(menuId)?.label ?? labels.singular}
          onClose={chips.closeMenu}
          onRemove={!locked.has(menuId) ? () => chips.remove(menuId) : undefined}
          onAdjustThreshold={locked.has(menuId) && onAdjustThreshold ? () => onAdjustThreshold(menuId) : undefined}
          onReportIncorrect={locked.has(menuId) && onReportIncorrect ? () => onReportIncorrect(menuId) : undefined}
        />
      )}

      <input
        ref={inputRef}
        {...inputProps}
        type="text"
        value={searchText}
        placeholder={placeholder ?? `Search ${labels.plural}...`}
        aria-describedby={showHint && !searchText ? chips.hintId + "-search" : undefined}
        onKeyDown={(event) => {
          chips.onInputKeyDown(event);
          if (!event.defaultPrevented) inputProps.onKeyDown(event);
        }}
        aria-label={inputAriaLabel}
        disabled={disabled}
        className={
          inputClassName ??
          "w-full rounded border border-border bg-input px-3 py-2 text-sm text-foreground placeholder:text-muted disabled:opacity-50 focus:border-accent focus:outline-none"
        }
      />

      {showHint && (
        <>
          <span id={chips.hintId} className="hidden text-[11px] leading-tight text-muted peer-focus-within/chips:block">
            Arrow keys to browse{canAct(chips.tabStop) && " · Enter for actions"}
            {locked.has(chips.tabStop) ? " · Locked" : " · Delete to remove"} · Tab to search
          </span>
          {!searchText && (
            <span
              id={chips.hintId + "-search"}
              className="hidden text-[11px] leading-tight text-muted group-has-[input:focus-visible]/reference:block"
            >
              ← or Backspace to review selected {labels.plural}
            </span>
          )}
        </>
      )}
      {trimmedSearch && isOpen ? (
        <AutocompleteDropdown
          anchorRef={inputRef}
          containerRef={listboxRef}
          maxHeight={resultsMaxHeight}
          className={resultsClassName ?? "rounded border border-border bg-surface"}
          {...listboxProps}
        >
          {isLoading ? <div className="px-3 py-2 text-sm text-muted">Loading...</div> : null}
          {!isLoading && selectedMatch ? <AlreadySelectedNotice option={selectedMatch} typed={trimmedSearch} /> : null}
          {!isLoading && visibleResults.length === 0 && !showCreateOption && !selectedMatch && !createFailed ? (
            <div className="px-3 py-2 text-sm text-muted">{emptyMessage ?? `No ${labels.plural} found`}</div>
          ) : null}
          {visibleResults.map((option, index) => (
            <button
              key={option.id}
              {...getOptionProps<HTMLButtonElement>(autocompleteItems[index])}
              type="button"
              className={`flex w-full items-center justify-between gap-2 px-3 py-2 text-left text-sm ${activeKey === autocompleteItems[index].key ? "bg-accent text-white" : "text-foreground hover:bg-card"}`}
            >
              <ReferenceHover entityType={entityType} option={option} wrapperClassName={RESULT_HOVER_WRAPPER}>
                <span className="inline-flex items-center gap-2">
                  <Plus className="h-3 w-3" />
                  <span>{option.label}</span>
                </span>
              </ReferenceHover>
              {option.secondaryLabel ? <span className="text-xs text-muted">{option.secondaryLabel}</span> : null}
            </button>
          ))}
          {showCreateOption ? (
            <button
              {...getOptionProps<HTMLButtonElement>(autocompleteItems[autocompleteItems.length - 1])}
              type="button"
              disabled={createMutation.isPending}
              className={`flex w-full items-center gap-2 border-t border-border px-3 py-2 text-left text-sm disabled:opacity-50 ${activeKey === autocompleteItems[autocompleteItems.length - 1].key ? "bg-accent text-white" : "text-accent hover:bg-card"}`}
            >
              {createMutation.isPending ? (
                <span className="text-muted">Creating...</span>
              ) : (
                <>
                  <Plus className="h-3 w-3" />
                  <span>Create &ldquo;{trimmedSearch}&rdquo;</span>
                </>
              )}
            </button>
          ) : null}
          {createFailed ? <CreateFailureNotice error={createMutation.error} /> : null}
        </AutocompleteDropdown>
      ) : null}
    </div>
  );
}

export function EntityReferenceValue({ entityType, value }: { entityType: EntityReferenceType; value: unknown }) {
  const ids = useMemo(() => parseEntityReferenceIds(value), [value]);
  const options = useEntityReferenceOptions(entityType, ids);
  const labels = getEntityReferenceLabel(entityType);

  if (ids.length === 0) {
    return null;
  }

  const text = ids
    .map((id) => options.get(id)?.label ?? `Loading ${labels.singular}...`)
    .filter(Boolean)
    .join(", ");

  return <>{text || `Unavailable ${labels.singular}`}</>;
}

/** The entities with these ids, as options: the seeds, then one cached lookup per missing id. */
export function useEntityReferenceOptions(
  entityType: EntityReferenceType,
  ids: number[],
  seedOptions: EntityReferenceOption[] = [],
) {
  const missingIds = useMemo(
    () => ids.filter((id) => !seedOptions.some((option) => option.id === id)),
    [ids, seedOptions],
  );
  const selectedQueries = useQueries({
    queries: missingIds.map((id) => ({
      queryKey: ["entity-reference-selector", entityType, "selected", id],
      queryFn: () => getEntityReference(entityType, id),
      staleTime: 60_000,
    })),
  });

  return useMemo(() => {
    const optionMap = new Map<number, EntityReferenceOption>();
    for (const option of seedOptions) {
      optionMap.set(option.id, option);
    }

    for (const query of selectedQueries) {
      if (query.data) {
        optionMap.set(query.data.id, query.data);
      }
    }

    return optionMap;
  }, [seedOptions, selectedQueries]);
}

/**
 * The options the selectors already hold for an entity type: their search results and the entities they
 * looked up by id, so a chip drawn outside a selector can be named without asking the server again.
 */
export function cachedEntityReferenceOptions(
  queryClient: ReturnType<typeof useQueryClient>,
  entityType: EntityReferenceType,
): EntityReferenceOption[] {
  const isOption = (value: unknown): value is EntityReferenceOption =>
    typeof value === "object" && value != null && "id" in value && "label" in value;
  return [
    ...(getCachedEntityReferenceOptions(queryClient, entityType) ?? []),
    ...queryClient
      .getQueriesData<unknown>({ queryKey: ["entity-reference-selector", entityType] })
      .flatMap(([, data]) => (Array.isArray(data) ? data.filter(isOption) : isOption(data) ? [data] : [])),
  ];
}

function getCachedEntityReferenceOptions(
  queryClient: ReturnType<typeof useQueryClient>,
  entityType: EntityReferenceType,
): EntityReferenceOption[] | undefined {
  const queryKey = [getEntityReferenceLabel(entityType).plural, "all"];
  const cached = queryClient.getQueryData<unknown>(queryKey);
  if (!Array.isArray(cached)) {
    return undefined;
  }

  switch (entityType) {
    case "tag":
      return cached.map((item) => toTagOption(item as Tag));
    case "performer":
      return cached.map((item) => toPerformerOption(item as Performer));
    case "face":
      return cached.map((item) => toFaceOption(item as Face));
    case "studio":
      return cached.map((item) => toStudioOption(item as Studio));
    case "video":
      return cached.map((item) => toVideoOption(item as Video));
    case "gallery":
      return cached.map((item) => toGalleryOption(item as Gallery));
    case "image":
      return cached.map((item) => toImageOption(item as Image));
    case "group":
      return cached.map((item) => toGroupOption(item as Group));
    case "audio":
      return cached.map((item) => toAudioOption(item as Audio));
    case "text":
      return cached.map((item) => toTextOption(item as TextDocument));
  }
}

async function searchEntityReferences(
  entityType: EntityReferenceType,
  searchText: string,
): Promise<EntityReferenceOption[]> {
  const query = searchText || undefined;
  const labels = getEntityReferenceLabel(entityType);
  // Tags, performers, studios and groups page by favorite-then-match-quality while searching so
  // the best match is on the first page. Without a search term "relevance" falls back to
  // updated-at order on the server, so the unsearched list keeps its alphabetical sort.
  const sort = query && NAME_MATCH_ENTITY_TYPES.has(entityType) ? "relevance" : labels.sort;
  const filter = { q: query, perPage: 100, sort, direction: "asc" as const };

  switch (entityType) {
    // includeCounts=false skips the per-tag usage-count aggregates server-side; the dropdown only
    // shows names, and the counts are what made tag autocomplete take seconds on large libraries.
    case "tag":
      return (await tags.find(filter, { includeCounts: false })).items.map(toTagOption);
    case "performer":
      return (await performers.find(filter)).items.map(toPerformerOption);
    case "face":
      return (await faces.list(filter)).items.map(toFaceOption);
    case "studio":
      return (await studios.find(filter)).items.map(toStudioOption);
    case "video":
      return (await videos.find(filter)).items.map(toVideoOption);
    case "gallery":
      return (await galleries.find(filter)).items.map(toGalleryOption);
    case "image":
      return (await images.find(filter)).items.map(toImageOption);
    case "group":
      return (await groups.find(filter)).items.map(toGroupOption);
    case "audio":
      return (await audios.find(filter)).items.map(toAudioOption);
    case "text":
      return (await texts.find(filter)).items.map(toTextOption);
  }
}

async function getEntityReference(entityType: EntityReferenceType, id: number): Promise<EntityReferenceOption> {
  switch (entityType) {
    case "tag":
      return toTagOption(await tags.get(id));
    case "performer":
      return toPerformerOption(await performers.get(id));
    case "face":
      return toFaceOption(await faces.get(id));
    case "studio":
      return toStudioOption(await studios.get(id));
    case "video":
      return toVideoOption(await videos.get(id));
    case "gallery":
      return toGalleryOption(await galleries.get(id));
    case "image":
      return toImageOption(await images.get(id));
    case "group":
      return toGroupOption(await groups.get(id));
    case "audio":
      return toAudioOption(await audios.get(id));
    case "text":
      return toTextOption(await texts.get(id));
  }
}

function toFaceOption(face: Face): EntityReferenceOption {
  const label = face.label?.trim() || face.performerName?.trim() || "Unidentified face";
  // Search also finds a face by its suggested performer, so name that performer or the match looks unrelated.
  const suggestedName = face.performerId ? undefined : face.topSuggestion?.performerName;
  return {
    id: face.id,
    label,
    secondaryLabel:
      face.performerName && face.performerName !== label
        ? face.performerName
        : suggestedName && suggestedName !== label
          ? `Suggested: ${suggestedName}`
          : face.primarySourceKey || undefined,
  };
}

function toStudioOption(studio: Studio): EntityReferenceOption {
  return { id: studio.id, label: studio.name, favorite: studio.favorite };
}

function toVideoOption(video: Video): EntityReferenceOption {
  const fileName = video.files?.[0]?.basename;
  return { id: video.id, label: video.title?.trim() || video.code?.trim() || fileName || "Untitled video" };
}

function toGalleryOption(gallery: Gallery): EntityReferenceOption {
  const fileName = gallery.files?.[0]?.path?.split(/[\\/]/).pop();
  return { id: gallery.id, label: gallery.title?.trim() || gallery.code?.trim() || fileName || "Untitled gallery" };
}

function toImageOption(image: Image): EntityReferenceOption {
  const fileName = image.files?.[0]?.basename;
  return { id: image.id, label: image.title?.trim() || image.code?.trim() || fileName || "Untitled image" };
}

function toAudioOption(audio: Audio): EntityReferenceOption {
  return { id: audio.id, label: audio.title?.trim() || audio.files?.[0]?.basename || "Untitled audio" };
}

function toTextOption(text: TextDocument): EntityReferenceOption {
  return { id: text.id, label: text.title?.trim() || text.files?.[0]?.basename || "Untitled text" };
}

function toGroupOption(group: Group): EntityReferenceOption {
  return { id: group.id, label: group.name, dynamicGroup: group.kind === "dynamic" };
}
