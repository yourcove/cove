import { normalizeShortcutEvent } from "../keyboard/keybindings";
import { useKeySequence } from "../hooks/useKeySequence";
import { useBodyScrollLock } from "../hooks/useBodyScrollLock";
import {
  composeFilters,
  type editableComposition,
  mergeSavedParameters,
  standaloneSearch,
  savedGroup,
  withinExpressionLimits,
  type SavedGroup,
} from "../utils/savedFilterComposition";
import { FilterMatchCount } from "./FilterMatchCount";
import { toolbarActionClass } from "./listToolbarStyles";
import {
  useEffect,
  useEffectEvent,
  useId,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type KeyboardEvent as ReactKeyboardEvent,
  type ReactNode,
} from "react";
import { createPortal } from "react-dom";
import { useQuery, useMutation, useQueryClient } from "@tanstack/react-query";
import { savedFilters } from "../api/client";
import type { FindFilter, SavedFilter, SavedFilterUIOptions } from "../api/types";
import {
  ArrowDownUp,
  Bookmark,
  Check,
  ChevronDown,
  ChevronRight,
  Loader2,
  Ellipsis,
  Settings2,
  X,
  Pencil,
  Plus,
  Ban,
  Save,
  Search,
  Star,
  Trash2,
} from "lucide-react";
import { getDefaultFilter, normalizeSavedFindFilter } from "../utils/defaultSavedFilter";
import {
  groupSavedFilters,
  readCollapsedSavedFilterGroups,
  SAVED_FILTER_GROUP_SEPARATOR,
  writeCollapsedSavedFilterGroups,
} from "../utils/savedFilterGroups";
import { highlightSavedFilterMatch } from "./savedFilterHighlight";
import { updateAuthenticatedUserUiPreferences } from "../utils/userUiPreferences";
import type { CriterionDefinition } from "./filterCriteriaTypes";
import { SavedFilterTransferDialog } from "./SavedFilterTransferDialog";
import { ConfirmDialog } from "./ConfirmDialog";

export { getDefaultFilter, resolveSavedDisplayMode } from "../utils/defaultSavedFilter";

// Random sort seeds are intentionally not persisted: a saved/default filter using random sort
// should re-shuffle on every load rather than reproduce the same order. Drop the seed on save.
function stripRandomSeed(findFilter: FindFilter): FindFilter {
  if (findFilter.sort === "random" && findFilter.seed != null) {
    const { seed: _seed, ...rest } = findFilter;
    return rest;
  }
  return findFilter;
}

/**
 * Applies a mode's default saved filter exactly once on mount. Lets embedded list views inside
 * detail pages (a performer's videos, a studio's galleries, …) honor the user's default the same
 * way the top-level list pages do. `apply` receives the default's findFilter, objectFilter, and
 * UI options (if any).
 */
export function useDefaultSavedFilterOnMount(
  mode: string,
  apply: (
    findFilter: FindFilter | undefined,
    objectFilter: Record<string, unknown> | undefined,
    uiOptions: SavedFilterUIOptions | undefined,
  ) => void,
) {
  const appliedRef = useRef(false);
  const applyDefault = useEffectEvent(() => {
    const def = getDefaultFilter(mode);
    if (def) apply(def.findFilter, def.objectFilter, def.uiOptions);
  });
  // Intentionally mount-only: the default is a starting point the user can then change.
  useEffect(() => {
    if (appliedRef.current) return;
    appliedRef.current = true;
    applyDefault();
  }, []);
}

/** Set the default filter for a mode (account-backed when signed in, plus a browser-local fallback). */
function setDefaultFilter(
  mode: string,
  findFilter: FindFilter,
  objectFilter?: Record<string, unknown>,
  uiOptions?: SavedFilterUIOptions,
) {
  const json = JSON.stringify({ findFilter: stripRandomSeed(findFilter), objectFilter, uiOptions });
  const key = mode.trim().toLowerCase();
  localStorage.setItem(`cove-default-filter-${mode}`, json);
  updateAuthenticatedUserUiPreferences((current) => ({
    ...current,
    defaultFilters: { ...current?.defaultFilters, [key]: json },
  }));
}

/** Clear the default filter for a mode (both account-backed and browser-local copies). */
function clearDefaultFilter(mode: string) {
  const key = mode.trim().toLowerCase();
  localStorage.removeItem(`cove-default-filter-${mode}`);
  updateAuthenticatedUserUiPreferences((current) => {
    if (!current?.defaultFilters || !(key in current.defaultFilters)) return current;
    const next = { ...current.defaultFilters };
    delete next[key];
    return { ...current, defaultFilters: Object.keys(next).length > 0 ? next : null };
  });
}

function prefersTouch() {
  return window.matchMedia?.("(pointer: coarse)").matches === true;
}

interface SavedFilterMenuProps {
  mode: string;
  /**
   * Storage key for the *default* (auto-applied) filter. Defaults to `mode`. Pass a distinct value to
   * give a view its own default that doesn't collide with another view sharing the same `mode` — e.g.
   * the images list inside a gallery shares the "images" named-filter library but wants its own default.
   */
  defaultFilterKey?: string;
  searchMode?: string;
  composition?: ReturnType<typeof editableComposition>;
  previewCount?: (draft: Record<string, unknown>, signal: AbortSignal) => Promise<number | null>;
  currentFilter: FindFilter;
  currentObjectFilter?: Record<string, unknown>;
  currentUIOptions?: SavedFilterUIOptions;
  /** Submit any pending list search before the user names the filter. */
  onBeginSave?: () => void;
  onApplyFilter: (filter: FindFilter) => void;
  onApplyObjectFilter?: (filter: Record<string, unknown>) => void;
  onApplyUIOptions?: (options: SavedFilterUIOptions) => void;
  /** The list's criterion definitions, which locate the entity IDs an exported filter replaces with names. */
  criteria?: CriterionDefinition[];
}

const NO_CRITERIA: CriterionDefinition[] = [];

function SavedFilterName({
  id,
  tabIndex,
  name,
  label,
  onClick,
}: {
  id: string;
  tabIndex: number;
  name: string;
  label?: ReactNode;
  onClick: () => void;
}) {
  const buttonRef = useRef<HTMLButtonElement>(null);
  const hideTimerRef = useRef<number | null>(null);
  const tooltipId = useId();
  const [tooltip, setTooltip] = useState<{ top: number; left: number; maxWidth: number } | null>(null);

  const showTooltipIfTruncated = () => {
    if (hideTimerRef.current !== null) window.clearTimeout(hideTimerRef.current);
    const button = buttonRef.current;
    if (!button || button.scrollWidth <= button.clientWidth) {
      setTooltip(null);
      return;
    }

    const rect = button.getBoundingClientRect();
    const viewportPadding = 8;
    const left = Math.min(Math.max(rect.left, viewportPadding), window.innerWidth - viewportPadding);
    setTooltip({
      top: rect.bottom + 6,
      left,
      maxWidth: Math.max(0, window.innerWidth - left - viewportPadding),
    });
  };

  const hideTooltip = () => {
    if (hideTimerRef.current !== null) window.clearTimeout(hideTimerRef.current);
    hideTimerRef.current = window.setTimeout(() => setTooltip(null), 100);
  };

  useEffect(
    () => () => {
      if (hideTimerRef.current !== null) window.clearTimeout(hideTimerRef.current);
    },
    [],
  );

  return (
    <>
      <button
        ref={buttonRef}
        id={id}
        tabIndex={tabIndex}
        data-filter-nav
        data-filter-name
        onClick={onClick}
        onPointerEnter={showTooltipIfTruncated}
        onPointerLeave={hideTooltip}
        onFocus={showTooltipIfTruncated}
        onBlur={hideTooltip}
        aria-describedby={tooltip ? tooltipId : undefined}
        className="saved-filter-name flex-1 py-2 text-left text-sm text-foreground hover:text-accent"
      >
        {label ?? name}
      </button>
      {tooltip &&
        createPortal(
          <div
            id={tooltipId}
            role="tooltip"
            onPointerEnter={() => {
              if (hideTimerRef.current !== null) window.clearTimeout(hideTimerRef.current);
            }}
            onPointerLeave={hideTooltip}
            className="fixed z-[100] rounded border border-border bg-card px-2 py-1 text-xs text-foreground shadow-lg"
            style={{ top: tooltip.top, left: tooltip.left, maxWidth: tooltip.maxWidth, overflowWrap: "anywhere" }}
          >
            {name}
          </div>,
          document.body,
        )}
    </>
  );
}

// The list has one Tab stop. Vertical arrows visit filters and collapsed groups.
// Left from a name reaches its group. Right reaches the row's available actions.
function navigateSavedFilters(event: ReactKeyboardEvent<HTMLDivElement>) {
  if (
    event.defaultPrevented ||
    event.nativeEvent.isComposing ||
    event.altKey ||
    event.metaKey ||
    event.ctrlKey ||
    event.shiftKey
  )
    return;
  const button = event.target;
  if (!(button instanceof HTMLButtonElement) || !button.hasAttribute("data-filter-nav")) return;
  const key = event.key;
  if (!["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Home", "End"].includes(key)) return;
  event.preventDefault();
  const group = button.closest('[role="group"]')?.querySelector<HTMLButtonElement>("[data-filter-group]:enabled");
  const row = button.closest("[data-saved-filter-id]");
  if (key === "ArrowLeft" || key === "ArrowRight") {
    const right = key === "ArrowRight";
    if (button === group) {
      if ((button.ariaExpanded === "true") !== right) button.click();
      else if (right) button.parentElement?.querySelector<HTMLButtonElement>("[data-filter-name]")?.focus();
      return;
    }
    const cells = Array.from(row?.querySelectorAll<HTMLButtonElement>("[data-filter-nav]:enabled") ?? []);
    const index = cells.indexOf(button);
    if (index >= 0) (cells[index + (right ? 1 : -1)] ?? (right ? null : group))?.focus();
    return;
  }

  const entries = Array.from(
    event.currentTarget.querySelectorAll<HTMLButtonElement>("[data-filter-name], [data-filter-group]:enabled"),
  );
  const current = row?.querySelector<HTMLButtonElement>("[data-filter-name]") ?? button;
  const down = key === "ArrowDown" || key === "Home";
  if (!down) entries.reverse();
  const start = key === "Home" || key === "End" ? 0 : entries.indexOf(current) + 1;
  entries
    .slice(start)
    .find((entry) => entry.ariaExpanded !== "true")
    ?.focus();
}

function revealActions(node: HTMLDivElement | null) {
  node?.scrollIntoView?.({ block: "nearest" });
}

const actionClass =
  "flex items-center gap-1.5 rounded-md px-2 py-2 hover:bg-card hover:text-foreground disabled:opacity-50";

export function SavedFilterMenu({
  mode,
  defaultFilterKey,
  composition,
  searchMode,
  previewCount,
  currentFilter,
  currentObjectFilter,
  currentUIOptions,
  onBeginSave,
  onApplyFilter,
  onApplyObjectFilter,
  onApplyUIOptions,
  criteria = NO_CRITERIA,
}: SavedFilterMenuProps) {
  const queryClient = useQueryClient();
  const [open, setOpen] = useState(false);
  const [transferOpen, setTransferOpen] = useState(false);
  useKeySequence(
    [
      {
        id: "list.savedFilters",
        keys: "Shift+f",
        surface: "list",
        action: () => setOpen(true),
      },
    ],
    !open && !transferOpen,
  );
  const [confirmation, setConfirmation] = useState<{ action: "delete" | "overwrite"; filter: SavedFilter } | null>(
    null,
  );
  const isDeleteConfirmation = confirmation?.action === "delete";
  const [saveName, setSaveName] = useState("");
  const [showSave, setShowSave] = useState(false);
  const [query, setQuery] = useState("");
  // The highlight follows a filter rather than a position, so deleting, renaming, or a refetch cannot move it.
  const [activeId, setActiveId] = useState<number | null>(null);
  const [renamingId, setRenamingId] = useState<number | null>(null);
  const [renameValue, setRenameValue] = useState("");
  const [collapsedGroups, setCollapsedGroups] = useState(() => readCollapsedSavedFilterGroups(mode));
  const [defaultError, setDefaultError] = useState(false);
  const [actions, setActions] = useState<number | "manage" | null>(null);
  const backdropRef = useRef<HTMLDivElement>(null);
  const closeRef = useRef<HTMLButtonElement>(null);
  useBodyScrollLock(open);
  const triggerRef = useRef<HTMLButtonElement>(null);
  const panelRef = useRef<HTMLDivElement>(null);
  const searchRef = useRef<HTMLInputElement>(null);
  const nameRef = useRef<HTMLInputElement>(null);
  const [listFocus, setListFocus] = useState<string | null>(null);
  const listRef = useRef<HTMLDivElement>(null);
  const focusRenameInputRef = useRef(false);
  const idPrefix = useId();
  const listId = `${idPrefix}-list`;
  const filterButtonId = (id: number) => `${idPrefix}-filter-${id}`;
  // Named saved filters are keyed by `mode` (server-side, enum-validated); the auto-applied default
  // is keyed separately so views sharing a `mode` can still keep independent defaults.
  const defaultKey = defaultFilterKey ?? mode;
  const hasDefault = !!getDefaultFilter(defaultKey);

  const { data: filters } = useQuery({
    queryKey: ["saved-filters", mode],
    queryFn: () => savedFilters.list(mode),
  });

  const [pendingGroups, setDraft] = useState<SavedGroup[] | null>(null);
  const sources = useMemo(() => new Map(filters?.map((filter) => [filter.id, savedGroup(filter)])), [filters]);
  const resolveGroup = (group: SavedGroup) => {
    const source = sources.get(group._savedFilter.id);
    return source ? { ...source, _savedFilter: { ...group._savedFilter, ...source._savedFilter } } : group;
  };
  const draft =
    pendingGroups?.map((group) =>
      composition?.groups.some((current) => current._savedFilter.id === group._savedFilter.id)
        ? group
        : resolveGroup(group),
    ) ?? null;
  const applied = composition?.groups ?? [];
  const selected = draft ?? applied;
  const matchAny = !!selected[0]?._savedFilter.any;
  const merged =
    draft && composition ? mergeSavedParameters(composition.base, draft, composition.repeatableKeys) : null;
  const combined = merged ? composeFilters(merged.base, merged.groups) : null;
  const tooLarge = combined && !withinExpressionLimits(combined);
  const toggleGroupSelection = (group: SavedGroup) => {
    setActions(null);
    const id = group._savedFilter.id;
    setDraft(
      selected.some((item) => item._savedFilter.id === id)
        ? selected.filter((item) => item._savedFilter.id !== id)
        : [...selected, matchAny ? { ...group, _savedFilter: { ...group._savedFilter, any: true } } : group],
    );
  };

  const closeMenu = () => {
    setOpen(false);
    triggerRef.current?.focus({ preventScroll: true });
  };

  const handleDialogKeyDown = (event: ReactKeyboardEvent<HTMLDivElement>) => {
    // The standalone shortcut listener runs on window after this dialog.
    if (normalizeShortcutEvent(event.nativeEvent) === "Ctrl+s" && !event.repeat) return;
    event.stopPropagation();
    if (event.nativeEvent.isComposing || confirmation) return;
    if (event.key === "Escape") {
      if (actions != null) {
        panelRef.current?.querySelector<HTMLButtonElement>("[data-actions-trigger][aria-expanded=true]")?.focus();
        setActions(null);
      } else if (showSave) {
        setShowSave(false);
        focusDialog();
      } else closeMenu();
    }
    if (event.key !== "Tab") return;
    const controls = event.currentTarget.querySelectorAll<HTMLElement>(
      "button:enabled:not([tabindex='-1']),input:enabled,select:enabled",
    );
    const first = controls[0];
    const last = controls[controls.length - 1];
    if (document.activeElement === event.currentTarget || document.activeElement === (event.shiftKey ? first : last)) {
      event.preventDefault();
      (event.shiftKey ? last : first).focus();
    }
  };

  const [prevOpen, setPrevOpen] = useState(open);
  if (prevOpen !== open) {
    setPrevOpen(open);
    if (!open) {
      setActions(null);
      setShowSave(false);
      setDraft(null);
      setDefaultError(false);
      setConfirmation(null);
      setQuery("");
      setActiveId(null);
      setRenamingId(null);
      setListFocus(null);
    } else {
      // Another menu for the same mode may have collapsed or expanded groups since this one was last open.
      setCollapsedGroups(readCollapsedSavedFilterGroups(mode));
    }
  }

  // Keep the footer above the on-screen keyboard as the visual viewport moves.
  useLayoutEffect(() => {
    if (!open) return;
    const viewport = window.visualViewport;
    const backdrop = backdropRef.current;
    if (!viewport || !backdrop) return;
    const resize = () => {
      backdrop.style.top = `${viewport.offsetTop}px`;
      backdrop.style.height = `${viewport.height}px`;
    };
    resize();
    viewport.addEventListener("resize", resize);
    viewport.addEventListener("scroll", resize);
    return () => {
      viewport.removeEventListener("resize", resize);
      viewport.removeEventListener("scroll", resize);
    };
  }, [open]);

  const createMut = useMutation({
    meta: { suppressGlobalError: true },
    mutationFn: () =>
      savedFilters.create({
        mode,
        name: saveName,
        findFilter: JSON.stringify(stripRandomSeed(currentFilter)),
        objectFilter:
          currentObjectFilter && Object.keys(currentObjectFilter).length > 0
            ? JSON.stringify(currentObjectFilter)
            : undefined,
        uiOptions:
          currentUIOptions && Object.keys(currentUIOptions).length > 0 ? JSON.stringify(currentUIOptions) : undefined,
      }),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ["saved-filters"] });
      setSaveName("");
      setShowSave(false);
      focusDialog();
    },
  });

  const updateMut = useMutation({
    meta: { suppressGlobalError: true },
    mutationFn: (id: number) =>
      savedFilters.update(id, {
        findFilter: JSON.stringify(stripRandomSeed(currentFilter)),
        objectFilter: JSON.stringify(currentObjectFilter ?? {}),
        uiOptions: JSON.stringify(currentUIOptions ?? {}),
      }),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ["saved-filters"] });
      closeMenu();
    },
  });

  const deleteMut = useMutation({
    mutationFn: (id: number) => savedFilters.delete(id),
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ["saved-filters"] });
    },
  });

  const renameMut = useMutation({
    meta: { suppressGlobalError: true },
    mutationFn: ({ id, name }: { id: number; name: string }) => savedFilters.update(id, { name }),
    onSuccess: (_saved, { id }) => {
      queryClient.invalidateQueries({ queryKey: ["saved-filters"] });
      finishRename(id);
    },
  });

  const searching = query.trim().length > 0;
  const sections = groupSavedFilters(filters ?? [], query);
  const isCollapsed = (group: string) => !searching && collapsedGroups.includes(group.toLocaleLowerCase());
  const visibleFilters = sections.flatMap((section) =>
    section.group != null && isCollapsed(section.group) ? [] : section.items.map((item) => item.filter),
  );
  const matchCount = sections.reduce((count, section) => count + section.items.length, 0);
  // While searching, the first match is highlighted so Enter applies it; arrow keys move from there. A highlighted
  // filter that is no longer listed falls back the same way.
  // A row being renamed is skipped, so Enter in the search cannot apply it and discard the unsaved name.
  const selectableFilters = visibleFilters.filter((filter) => filter.id !== renamingId);
  const activeIndex = activeId == null ? -1 : selectableFilters.findIndex((filter) => filter.id === activeId);
  const highlightedIndex = activeIndex >= 0 ? activeIndex : searching && selectableFilters.length > 0 ? 0 : -1;
  const highlightedId = highlightedIndex >= 0 ? selectableFilters[highlightedIndex].id : null;

  const entryId = highlightedId ?? selectableFilters[0]?.id;
  const tabStop = listFocus ?? (entryId != null ? filterButtonId(entryId) : idPrefix + "-group-0");
  const navButton = (id: string) => ({ id, "data-filter-nav": true, tabIndex: tabStop === id ? 0 : -1 });

  function focusDialog() {
    (prefersTouch() ? closeRef : searchRef).current?.focus({ preventScroll: true });
  }
  useEffect(() => {
    if (open && !showSave) focusDialog();
  }, [open, showSave]);

  useEffect(() => {
    if (highlightedId == null) return;
    listRef.current?.querySelector(`[data-saved-filter-id="${highlightedId}"]`)?.scrollIntoView?.({ block: "nearest" });
  }, [highlightedId]);

  const toggleGroup = (group: string) => {
    setActions(null);
    const key = group.toLocaleLowerCase();
    const next = collapsedGroups.includes(key)
      ? collapsedGroups.filter((collapsed) => collapsed !== key)
      : [...collapsedGroups, key];
    setCollapsedGroups(next);
    writeCollapsedSavedFilterGroups(mode, next);
  };

  const handleSearchKeyDown = (event: ReactKeyboardEvent<HTMLInputElement>) => {
    if (event.nativeEvent.isComposing || event.metaKey || event.ctrlKey || event.altKey || event.shiftKey) return;
    if (event.key === "ArrowDown" || event.key === "ArrowUp") {
      event.preventDefault();
      if (selectableFilters.length === 0) return;
      const next =
        event.key === "ArrowDown"
          ? Math.min(highlightedIndex + 1, selectableFilters.length - 1)
          : Math.max(highlightedIndex - 1, 0);
      setActiveId(selectableFilters[next].id);
    } else if (event.key === "Enter" && highlightedIndex >= 0 && !event.nativeEvent.isComposing) {
      event.preventDefault();
      const filter = selectableFilters[highlightedIndex];
      chooseFilter(filter);
    } else if (event.key === "Escape" && query && !event.nativeEvent.isComposing) {
      // Clear the search first; the next Escape reaches the dialog and closes the menu.
      event.stopPropagation();
      setQuery("");
      setActiveId(null);
    }
  };

  const normalizedRenameName = renameValue.trim();
  const hasDuplicateRename =
    !!normalizedRenameName &&
    !!filters?.some(
      (filter) =>
        filter.id !== renamingId && filter.name.trim().toLocaleLowerCase() === normalizedRenameName.toLocaleLowerCase(),
    );
  const startRename = (filter: SavedFilter) => {
    setActions(null);
    renameMut.reset();
    focusRenameInputRef.current = true;
    setRenamingId(filter.id);
    setRenameValue(filter.name);
  };
  // Ends a rename unless a newer one has started. Focus in the closing row (or already lost to the page body, as when
  // its save button was disabled mid-save) moves to the search box rather than dropping to the body on unmount.
  function finishRename(id: number) {
    const active = document.activeElement;
    if (
      !active ||
      active === document.body ||
      (active instanceof HTMLElement && active.closest(`[data-saved-filter-id="${id}"]`) != null)
    ) {
      searchRef.current?.focus({ preventScroll: true });
    }
    setRenamingId((current) => (current === id ? null : current));
  }
  const commitRename = (filter: SavedFilter) => {
    if (!normalizedRenameName || hasDuplicateRename || renameMut.isPending) return;
    if (normalizedRenameName === filter.name) {
      finishRename(filter.id);
      return;
    }
    renameMut.mutate({ id: filter.id, name: normalizedRenameName });
  };

  const applyFilter = (findFilterJson: string | undefined, objectFilterJson?: string, uiOptionsJson?: string) => {
    try {
      // Filters created through the API (such as CLI video ID worklists) may omit find options entirely; treat
      // them like an empty find filter so the mode's default sort applies and the object filter still loads.
      const parsed = normalizeSavedFindFilter(mode, JSON.parse(findFilterJson || "{}") as FindFilter);
      if (parsed) onApplyFilter(parsed);
    } catch {
      // ignore invalid JSON
    }

    if (onApplyObjectFilter) {
      try {
        onApplyObjectFilter(objectFilterJson ? (JSON.parse(objectFilterJson) as Record<string, unknown>) : {});
      } catch {
        onApplyObjectFilter({});
      }
    }

    if (onApplyUIOptions) {
      if (uiOptionsJson) {
        try {
          onApplyUIOptions(JSON.parse(uiOptionsJson) as SavedFilterUIOptions);
        } catch {
          // ignore invalid JSON
        }
      } else {
        // A filter saved without display options still lets pages reset their own custom options; display mode
        // and zoom level are left unchanged because nothing is supplied for them.
        onApplyUIOptions({});
      }
    }

    closeMenu();
  };
  const normalizedSaveName = saveName.trim().toLocaleLowerCase();
  const hasDuplicateName =
    !!normalizedSaveName && !!filters?.some((filter) => filter.name.trim().toLocaleLowerCase() === normalizedSaveName);

  const canCreate = Boolean(normalizedSaveName) && !hasDuplicateName && !createMut.isPending;
  const createFilter = () => {
    if (canCreate) createMut.mutate();
  };
  const beginSave = () => {
    onBeginSave?.();
    setActions(null);
    setShowSave(true);
    setOpen(true);
  };
  const canSaveCurrent = !draft && !applied.length;
  const handleSaveShortcut = () => {
    const rename = filters?.find((filter) => filter.id === renamingId);
    if (
      rename &&
      document.activeElement?.closest<HTMLElement>("[data-saved-filter-id]")?.dataset.savedFilterId ===
        String(rename.id)
    ) {
      commitRename(rename);
      return;
    }
    if (!canSaveCurrent) return;
    if (showSave) {
      if (document.activeElement === nameRef.current) createFilter();
      else nameRef.current?.focus();
    } else beginSave();
  };
  useKeySequence(
    [
      {
        id: "list.saveFilter",
        keys: "Ctrl+s",
        surface: open ? "overlay" : "list",
        global: true,
        action: handleSaveShortcut,
      },
    ],
    !transferOpen && !confirmation && (canSaveCurrent || renamingId != null),
  );

  const chooseFilter = (filter: SavedFilter) => {
    if (draft) {
      const group = sources.get(filter.id);
      if (group) toggleGroupSelection(group);
    } else applyFilter(filter.findFilter, filter.objectFilter, filter.uiOptions);
  };

  const renderFilterRow = (f: SavedFilter, label: string, grouped: boolean) => {
    const group = composition && !showSave ? sources.get(f.id) : null;
    const picked = selected.some((item) => item._savedFilter.id === f.id);
    const rowClassName = `flex flex-wrap items-center rounded-md hover:bg-card/80 ${grouped ? "pl-8 pr-2" : "px-3"} ${
      f.id === highlightedId ? "bg-accent/10" : ""
    }`;

    if (f.id === renamingId) {
      return (
        <div key={f.id} data-saved-filter-id={f.id} className={grouped ? "pl-8 pr-2 py-1.5" : "px-3 py-1.5"}>
          <div className="flex items-center gap-1">
            <input
              type="text"
              value={renameValue}
              onChange={(e) => {
                setRenameValue(e.target.value);
                if (renameMut.isError) renameMut.reset();
              }}
              onKeyDown={(e) => {
                if (e.key === "Enter" && !e.nativeEvent.isComposing) commitRename(f);
                else if (e.key === "Escape" && !e.nativeEvent.isComposing) {
                  e.stopPropagation();
                  finishRename(f.id);
                }
              }}
              aria-label={`New name for saved filter "${f.name}"`}
              className="min-w-0 flex-1 rounded border border-border bg-card/70 px-2 py-1 text-xs text-foreground focus:outline-none focus:border-accent"
              // Focused once when the rename starts, not on every mount: collapsing a group or clearing a search can
              // remount this row, and it must not pull focus back from wherever the user has moved it.
              ref={(input) => {
                if (input && focusRenameInputRef.current) {
                  focusRenameInputRef.current = false;
                  input.focus();
                }
              }}
            />
            <button
              type="button"
              onClick={() => commitRename(f)}
              disabled={!normalizedRenameName || hasDuplicateRename || renameMut.isPending}
              aria-label={`Save name for saved filter "${f.name}"`}
              className="shrink-0 rounded bg-accent px-2 py-1 text-white hover:bg-accent-hover disabled:opacity-60"
            >
              {renameMut.isPending ? <Loader2 className="h-3 w-3 animate-spin" /> : <Check className="h-3 w-3" />}
            </button>
          </div>
          {hasDuplicateRename ? (
            <p className="mt-1 w-0 min-w-full text-xs text-red-400">A saved filter with this name already exists.</p>
          ) : renameMut.isError ? (
            <p role="alert" className="mt-1 w-0 min-w-full text-xs text-red-400">
              Could not rename this saved filter.
            </p>
          ) : (
            <p className="mt-1 w-0 min-w-full text-xs text-muted">
              Name it “Group{SAVED_FILTER_GROUP_SEPARATOR}Name” to file it under a group.
            </p>
          )}
        </div>
      );
    }

    return (
      <div key={f.id} data-saved-filter-id={f.id} className={rowClassName}>
        <SavedFilterName
          id={filterButtonId(f.id)}
          tabIndex={tabStop === filterButtonId(f.id) ? 0 : -1}
          name={f.name}
          label={highlightSavedFilterMatch(label, query)}
          onClick={() => chooseFilter(f)}
        />
        {composition && !showSave && (
          <button
            type="button"
            className="shrink-0 rounded-md p-2.5 text-muted hover:bg-card hover:text-accent aria-pressed:text-accent disabled:opacity-40"
            {...navButton(filterButtonId(f.id) + "-combine")}
            disabled={!group}
            aria-pressed={picked}
            title={
              !group
                ? "Needs search text or matching criteria."
                : picked
                  ? "Remove from combination"
                  : "Add to current filters"
            }
            aria-label={`${picked ? "Remove" : "Add"} "${f.name}" ${picked ? "from" : "to"} combination`}
            onClick={() => group && toggleGroupSelection(group)}
          >
            {picked ? <Check className="size-4" /> : <Plus className="size-4" />}
          </button>
        )}
        {!draft && (
          <button
            type="button"
            data-actions-trigger
            {...navButton(filterButtonId(f.id) + "-actions")}
            aria-label={`Actions for saved filter "${f.name}"`}
            aria-expanded={actions === f.id}
            className="shrink-0 rounded-md p-2.5 text-muted hover:bg-card hover:text-foreground"
            onClick={() => {
              setDefaultError(false);
              setActions(actions === f.id ? null : f.id);
            }}
          >
            <Ellipsis className="size-4" />
          </button>
        )}
        {actions === f.id && (
          <div className="flex w-full flex-wrap gap-1 pb-2 text-xs text-secondary" ref={revealActions}>
            <button type="button" className={actionClass} onClick={() => startRename(f)}>
              <Pencil className="size-3.5" />
              Rename
            </button>
            <button
              type="button"
              className={actionClass}
              disabled={applied.length > 0 || updateMut.isPending || deleteMut.isPending}
              title={applied.length ? "Remove combined filters before updating" : undefined}
              onClick={() => setConfirmation({ action: "overwrite", filter: f })}
            >
              <Save className="size-3.5" />
              Update with current
            </button>
            <button
              type="button"
              className={actionClass}
              onClick={() => {
                try {
                  setDefaultFilter(
                    defaultKey,
                    JSON.parse(f.findFilter || "{}") ?? {},
                    f.objectFilter ? JSON.parse(f.objectFilter) : undefined,
                    f.uiOptions ? JSON.parse(f.uiOptions) : undefined,
                  );
                } catch {
                  setDefaultError(true);
                  return;
                }
                closeMenu();
              }}
            >
              <Star className="size-3.5" />
              Set as default
            </button>
            <button
              type="button"
              className={actionClass + " text-red-400"}
              disabled={updateMut.isPending || deleteMut.isPending}
              onClick={() => setConfirmation({ action: "delete", filter: f })}
            >
              <Trash2 className="size-3.5" />
              Delete
            </button>
            {defaultError && (
              <p role="alert" className="w-full text-red-400">
                Could not set this saved filter as default.
              </p>
            )}
          </div>
        )}
      </div>
    );
  };

  return (
    <div className="relative">
      <button
        ref={triggerRef}
        onClick={() => setOpen(!open)}
        aria-expanded={open}
        aria-haspopup="dialog"
        className={toolbarActionClass}
        title="Saved filters"
      >
        <Bookmark className="size-4" />
      </button>
      {open &&
        createPortal(
          <div
            ref={backdropRef}
            className="fixed inset-0 z-50 flex items-center justify-center bg-black/60 p-2 sm:p-4"
            onClick={(e) => {
              if (e.target === e.currentTarget) closeMenu();
            }}
          >
            <div
              ref={panelRef}
              role="dialog"
              tabIndex={-1}
              aria-modal="true"
              aria-labelledby={idPrefix}
              onKeyDown={handleDialogKeyDown}
              className="outline-none flex h-[min(80dvh,42rem)] max-h-full w-full max-w-[600px] flex-col overflow-y-auto rounded-xl border border-border bg-surface shadow-xl"
            >
              <div className="flex items-center justify-between px-4 pt-3">
                <h2 id={idPrefix} className="text-base font-semibold text-foreground">
                  Saved filters
                </h2>
                <button
                  type="button"
                  ref={closeRef}
                  aria-label="Close saved filters"
                  onClick={closeMenu}
                  className="rounded-md p-2 text-muted hover:bg-card hover:text-foreground"
                >
                  <X className="size-4" />
                </button>
              </div>
              <label className="mx-4 my-3 flex shrink-0 items-center gap-2 rounded-lg border border-border bg-card/70 px-3 py-2 focus-within:border-accent">
                <Search className="size-4 shrink-0 text-muted" aria-hidden="true" />
                <input
                  ref={searchRef}
                  type="text"
                  value={query}
                  onChange={(e) => {
                    setActions(null);
                    setQuery(e.target.value);
                    setActiveId(null);
                  }}
                  onKeyDown={handleSearchKeyDown}
                  placeholder="Search saved filters…"
                  aria-label="Search saved filters"
                  aria-controls={listId}
                  aria-describedby={listId + "-hint"}
                  aria-activedescendant={highlightedId != null ? filterButtonId(highlightedId) : undefined}
                  autoComplete="off"
                  spellCheck={false}
                  className="min-w-0 flex-1 bg-transparent text-sm text-foreground outline-none placeholder:text-muted"
                />
                {searching && (
                  <span className="shrink-0 text-xs text-muted tabular-nums" aria-hidden="true">
                    {matchCount}/{filters?.length ?? 0}
                  </span>
                )}
                {/* Always rendered so the first count after typing is announced too. */}
                <span className="sr-only" aria-live="polite">
                  {searching ? `${matchCount} of ${filters?.length ?? 0} saved filters match` : ""}
                </span>
              </label>

              {/* Existing filters */}
              <p id={listId + "-hint"} className="mx-4 mb-2 text-xs text-muted">
                Tab to the list. Use ↑ ↓ to browse, ← → for groups and actions, and Enter to choose.
              </p>
              <div
                ref={listRef}
                id={listId}
                className="min-h-16 flex-1 overflow-y-auto overscroll-contain px-3 pb-2"
                onKeyDown={navigateSavedFilters}
                onFocusCapture={(event) => {
                  const target = event.target;
                  if (!target.hasAttribute("data-filter-nav")) return;
                  setListFocus(target.id);
                  if (target.hasAttribute("data-filter-name"))
                    setActiveId(Number(target.closest<HTMLElement>("[data-saved-filter-id]")?.dataset.savedFilterId));
                }}
                onBlurCapture={() => setListFocus(null)}
              >
                {(!filters || filters.length === 0) && <p className="px-3 py-2 text-xs text-muted">No saved filters</p>}
                {searching && matchCount === 0 && !!filters?.length && (
                  <p className="px-3 py-2 text-xs text-muted">No saved filters match</p>
                )}
                {sections.map((section, index) => {
                  const collapsed = section.group != null && isCollapsed(section.group);
                  return (
                    <div
                      key={section.group ?? ""}
                      role={section.group != null ? "group" : undefined}
                      aria-label={section.group ?? undefined}
                      // Ungrouped filters follow the groups without a header; a rule keeps them from reading as the
                      // last group's members.
                      className={
                        section.group == null && sections.length > 1 ? "mt-1 border-t border-border/60" : undefined
                      }
                    >
                      {section.group != null && (
                        <button
                          type="button"
                          data-filter-group
                          {...navButton(idPrefix + "-group-" + index)}
                          onClick={() => toggleGroup(section.group!)}
                          disabled={searching}
                          aria-expanded={!collapsed}
                          aria-label={`${section.group}, ${section.items.length} ${section.items.length === 1 ? "filter" : "filters"}`}
                          className="flex w-full items-center gap-2 px-2 py-2 text-left text-sm font-semibold text-secondary hover:text-foreground disabled:hover:text-secondary"
                        >
                          {collapsed ? (
                            <ChevronRight className="h-3 w-3 shrink-0" aria-hidden="true" />
                          ) : (
                            <ChevronDown className="h-3 w-3 shrink-0" aria-hidden="true" />
                          )}
                          <span className="min-w-0 truncate">{highlightSavedFilterMatch(section.group, query)}</span>
                          <span className="ml-auto pl-2 text-xs font-normal text-muted tabular-nums">
                            {section.items.length}
                          </span>
                        </button>
                      )}
                      {!collapsed &&
                        section.items.map(({ filter: f, label }) => renderFilterRow(f, label, section.group != null))}
                    </div>
                  );
                })}
                {updateMut.isError && (
                  <p role="alert" className="px-3 py-1.5 text-xs text-red-400">
                    Could not update this saved filter.
                  </p>
                )}
              </div>

              {/* Save current */}
              <div className="shrink-0 border-t border-border p-3 text-sm text-secondary">
                {actions === "manage" && (
                  <div className="mb-2 flex flex-wrap gap-1 text-xs">
                    {/* The actions precede Manage in tab order. Move focus into them on expansion. */}
                    <button
                      autoFocus={!applied.length}
                      disabled={applied.length > 0}
                      onClick={() => {
                        setDefaultFilter(defaultKey, currentFilter, currentObjectFilter, currentUIOptions);
                        closeMenu();
                      }}
                      className={actionClass}
                      title="Apply the current filter state automatically when opening this page"
                    >
                      <Star className="w-3 h-3" />
                      Set current as default
                    </button>
                    {hasDefault && (
                      <button
                        onClick={() => {
                          clearDefaultFilter(defaultKey);
                          closeMenu();
                        }}
                        className={actionClass}
                      >
                        <Star className="w-3 h-3" />
                        Clear default filter
                      </button>
                    )}
                    <button
                      type="button"
                      onClick={() => {
                        setOpen(false);
                        setTransferOpen(true);
                      }}
                      className={actionClass}
                    >
                      <ArrowDownUp className="size-4" />
                      Import / Export
                    </button>
                  </div>
                )}
                {draft && combined ? (
                  <div className="space-y-3">
                    {draft.length > 0 && (
                      <p className="text-xs text-muted-foreground">
                        Select a name below to exclude its matches. Select it again to include them.
                      </p>
                    )}
                    <div className="flex max-h-28 flex-wrap items-center gap-1.5 overflow-y-auto text-xs">
                      <select
                        aria-label="Combine included filters"
                        className="rounded-md border border-border bg-card p-1.5 text-foreground"
                        value={matchAny ? "any" : "all"}
                        disabled={!draft.length}
                        onChange={(event) =>
                          setDraft(
                            draft.map((group) => ({
                              ...group,
                              _savedFilter: { ...group._savedFilter, any: event.target.value === "any" },
                            })),
                          )
                        }
                      >
                        <option value="all">Match all</option>
                        <option value="any">Match any</option>
                      </select>
                      {draft.map((group) => {
                        const { id, name, excluded } = group._savedFilter;
                        return (
                          <div
                            key={id}
                            className={`flex min-w-0 max-w-full items-center rounded-md ${excluded ? "bg-red-400/10 text-red-400" : "bg-accent/10 text-foreground"}`}
                          >
                            <button
                              type="button"
                              className="flex min-w-0 items-center gap-1 px-2 py-2 hover:underline"
                              title={excluded ? "Include this filter" : "Exclude matches for this filter"}
                              aria-label={`${excluded ? "Include" : "Exclude"} "${name}"`}
                              onClick={() =>
                                setDraft(
                                  draft.map((item) =>
                                    item === group
                                      ? { ...group, _savedFilter: { ...group._savedFilter, excluded: !excluded } }
                                      : item,
                                  ),
                                )
                              }
                            >
                              <Ban className={`size-3 shrink-0 ${excluded ? "" : "text-muted"}`} />
                              {excluded && "Exclude"}
                              <span className="truncate">{name}</span>
                            </button>
                            <button
                              type="button"
                              className="p-2 hover:text-red-400"
                              aria-label={`Remove selected filter "${name}"`}
                              onClick={() => {
                                toggleGroupSelection(group);
                                focusDialog();
                              }}
                            >
                              <X className="size-3" />
                            </button>
                          </div>
                        );
                      })}
                      {!draft.length && <span>No saved filters selected</span>}
                    </div>
                    <div className="flex items-center justify-end gap-2">
                      {tooLarge ? (
                        <span role="alert" className="text-xs text-red-400">
                          Too many conditions or nested groups
                        </span>
                      ) : (
                        previewCount && (
                          <FilterMatchCount
                            key={JSON.stringify([currentFilter.q, combined])}
                            count={previewCount}
                            draft={combined}
                          />
                        )
                      )}
                      <button
                        type="button"
                        className={actionClass}
                        onClick={() => {
                          setDraft(null);
                          focusDialog();
                        }}
                      >
                        Cancel
                      </button>
                      <button
                        type="button"
                        className="rounded-lg bg-accent px-4 py-2 font-medium text-white hover:bg-accent-hover disabled:opacity-50"
                        disabled={!!tooLarge || (!draft.length && !applied.length)}
                        onClick={() => {
                          const search = !currentFilter.q && merged && standaloneSearch(merged.groups, searchMode);
                          onApplyObjectFilter?.(search && merged ? merged.base : combined);
                          onApplyFilter({ ...currentFilter, ...(search ? { q: search } : {}), page: 1 });
                          closeMenu();
                        }}
                      >
                        Apply
                      </button>
                    </div>
                  </div>
                ) : showSave ? (
                  <div>
                    <div className="flex gap-1">
                      <input
                        type="text"
                        ref={nameRef}
                        value={saveName}
                        onChange={(e) => {
                          setSaveName(e.target.value);
                          createMut.reset();
                        }}
                        onKeyDown={(e) => {
                          if (e.key === "Enter" && !e.nativeEvent.isComposing && !e.repeat) createFilter();
                        }}
                        aria-label="Filter name"
                        placeholder="Filter name..."
                        className="min-w-0 flex-1 rounded border border-border bg-card/70 px-2 py-1 text-xs text-foreground focus:outline-none focus:border-accent placeholder:text-muted"
                        autoFocus
                      />
                      <button
                        type="button"
                        className={actionClass}
                        onClick={() => {
                          setShowSave(false);
                          focusDialog();
                        }}
                      >
                        Cancel
                      </button>
                      <button
                        onClick={createFilter}
                        disabled={!canCreate}
                        aria-label="Create saved filter"
                        className="px-2 py-1 rounded text-xs bg-accent text-white hover:bg-accent-hover disabled:opacity-60"
                      >
                        {createMut.isPending ? (
                          <Loader2 className="w-3 h-3 animate-spin" />
                        ) : (
                          <Save className="w-3 h-3" />
                        )}
                      </button>
                    </div>
                    {hasDuplicateName && (
                      <p className="mt-1 w-0 min-w-full text-xs text-red-400">
                        A saved filter with this name already exists.
                      </p>
                    )}
                    {createMut.isError && (
                      <p role="alert" className="mt-1 w-0 min-w-full text-xs text-red-400">
                        Could not save this filter. Its name may already be in use.
                      </p>
                    )}
                    {!hasDuplicateName && !createMut.isError && (
                      <p className="mt-1 w-0 min-w-full text-xs text-muted">
                        Name it “Group{SAVED_FILTER_GROUP_SEPARATOR}Name” to file it under a group.
                      </p>
                    )}
                  </div>
                ) : (
                  <div className="flex items-center justify-between gap-1">
                    <button
                      type="button"
                      data-actions-trigger
                      aria-expanded={actions === "manage"}
                      onClick={() => setActions(actions === "manage" ? null : "manage")}
                      className={actionClass}
                    >
                      <Settings2 className="size-4" />
                      Manage
                    </button>
                    {applied.length ? (
                      <button
                        type="button"
                        className={actionClass}
                        onClick={() => {
                          setActions(null);
                          setDraft(applied);
                          focusDialog();
                        }}
                      >
                        Edit combination
                      </button>
                    ) : (
                      <button
                        type="button"
                        onClick={beginSave}
                        className="flex items-center gap-2 rounded-lg bg-accent px-3 py-2 font-medium text-white hover:bg-accent-hover"
                      >
                        <Save className="size-4" />
                        Save current filter
                      </button>
                    )}
                  </div>
                )}
              </div>
            </div>
          </div>,
          document.body,
        )}

      {confirmation &&
        createPortal(
          <ConfirmDialog
            open
            overlayClassName="z-[21000]"
            title={isDeleteConfirmation ? "Delete saved filter?" : "Overwrite saved filter?"}
            message={
              isDeleteConfirmation
                ? `Delete “${confirmation.filter.name}” from your saved filters?`
                : `Replace “${confirmation.filter.name}” with your current filter settings?`
            }
            confirmLabel={isDeleteConfirmation ? "Delete" : "Overwrite"}
            destructive={isDeleteConfirmation}
            onCancel={() => setConfirmation(null)}
            onConfirm={() => {
              setConfirmation(null);
              setActions(null);
              focusDialog();
              if (isDeleteConfirmation) {
                deleteMut.mutate(confirmation.filter.id);
              } else {
                updateMut.reset();
                updateMut.mutate(confirmation.filter.id);
              }
            }}
          />,
          document.body,
        )}

      {transferOpen && (
        <SavedFilterTransferDialog
          onClose={() => {
            setTransferOpen(false);
            triggerRef.current?.focus({ preventScroll: true });
          }}
          mode={mode}
          filters={filters ?? []}
          criteria={criteria}
        />
      )}
    </div>
  );
}
