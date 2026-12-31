import { useCallback, useLayoutEffect, useMemo, useRef, useState, type KeyboardEvent, type RefObject } from "react";
import { isPlainEscape } from "../keyboard/keybindings";
import { hasPageKeyboardOverlay } from "../utils/overlayState";
import { focusItem, focusResults, ownsResultKey, resultItem } from "../keyboard/resultNavigation";
import { useKeySequence } from "./useKeySequence";
import { useResultEscape } from "./useResultEscape";

export function useDashboardNavigation(enabled: boolean) {
  const grid = useRef<HTMLDivElement>(null);
  const previous = useRef<HTMLElement>(null);
  useResultEscape(undefined, enabled ? grid : undefined);
  const jump = useCallback(() => {
    const item = previous.current;
    const track = item?.closest<HTMLElement>("[data-result-list]");
    const current = track && grid.current?.contains(track) ? track : grid.current;
    focusResults(current, item?.querySelector<HTMLElement>(openSelector)?.tabIndex === 0 ? item : entryCard(current));
  }, []);
  const bindings = useMemo(
    () => [{ id: "list.focus.results", keys: "g r", surface: "list" as const, action: jump }],
    [jump],
  );
  useKeySequence(bindings, enabled);
  return {
    ref: grid,
    tabIndex: -1,
    onKeyDown: enabled ? switchWidget : undefined,
    onFocus: (event: React.FocusEvent<HTMLDivElement>) => {
      const item = resultItem(event.target);
      if (item && grid.current?.contains(item)) previous.current = item;
    },
  };
}

const trackSelector = "[data-dashboard-rows]";
const openSelector = "[data-result-open]";

function entryCard(list: HTMLElement | null) {
  return resultItem(list?.querySelector("[data-result-open]:not([tabindex='-1'])") ?? null);
}

// Follow widget order even when two carousels sit side by side or a feed
// has its own vertical scrolling. Leave native page scrolling at the ends.
function switchWidget(event: KeyboardEvent<HTMLDivElement>) {
  if (event.key !== "PageUp" && event.key !== "PageDown") return;
  if (
    event.defaultPrevented ||
    event.altKey ||
    event.metaKey ||
    event.ctrlKey ||
    event.shiftKey ||
    event.nativeEvent.isComposing
  )
    return;
  const target = event.target;
  if (!(target instanceof HTMLElement) || !target.matches(openSelector)) return;
  const current = target.closest<HTMLElement>("[data-result-list]");
  if (!current || !event.currentTarget.contains(current)) return;
  const lists = Array.from(event.currentTarget.querySelectorAll<HTMLElement>("[data-result-list]"));
  if (event.key === "PageUp") lists.reverse();
  for (const list of lists.slice(lists.indexOf(current) + 1)) {
    const item = entryCard(list);
    if (!item) continue;
    event.preventDefault();
    focusItem(item);
    break;
  }
}

// Each carousel contributes just its active card and that card's native actions
// to the Tab order. The other cards remain clickable and can receive arrow focus.
export function useDashboardTrack(trackRef: RefObject<HTMLDivElement | null>, rows: number, pageStart: number) {
  const pendingIndex = useRef<number | null>(null);
  useLayoutEffect(() => {
    const index = pendingIndex.current;
    if (index === null) return;
    pendingIndex.current = null;
    const cell = trackRef.current?.children[index - pageStart];
    const item = resultItem(cell?.querySelector(openSelector) ?? null);
    if (item) focusItem(item);
  }, [pageStart, trackRef]);

  useLayoutEffect(() => {
    const track = trackRef.current;
    if (!track) return;
    let active = resultItem(document.activeElement);
    const suppressed = new Map<HTMLElement, string | null>();
    function restore(control: HTMLElement, value: string | null) {
      if (value === null) control.removeAttribute("tabindex");
      else control.setAttribute("tabindex", value);
      suppressed.delete(control);
    }
    const sync = () => {
      if (!active || !track.contains(active)) active = resultItem(track.querySelector(openSelector));
      for (const [control, value] of suppressed) {
        if (!track.contains(control) || active?.contains(control)) restore(control, value);
      }
      for (const control of track.querySelectorAll<HTMLElement>("a[href],button,input,textarea,select,[tabindex]")) {
        if (control.tabIndex < 0 || active?.contains(control) || !resultItem(control)) continue;
        suppressed.set(control, control.getAttribute("tabindex"));
        control.tabIndex = -1;
      }
    };
    function changeCard(event: FocusEvent) {
      const item = resultItem(event.target);
      if (!item || item === active) return;
      active = item;
      sync();
    }
    // A pager click or swipe can leave the Tab stop on an offscreen card.
    const syncVisibleCard = () => {
      if (track.contains(document.activeElement)) return;
      const bounds = track.getBoundingClientRect();
      const visible = (item: HTMLElement) => {
        const rect = item.getBoundingClientRect();
        const center = (rect.left + rect.right) / 2;
        return center >= bounds.left && center <= bounds.right;
      };
      if (active && visible(active)) return;
      const next = rowItems(track, 0).find(visible);
      if (next) {
        active = next;
        sync();
      }
    };
    sync();
    // Cards and their controls can arrive independently as the row loads.
    const observer = new MutationObserver(sync);
    observer.observe(track, { childList: true, subtree: true });
    track.addEventListener("focusin", changeCard);
    if (rows === 1) track.addEventListener("scroll", syncVisibleCard);
    return () => {
      observer.disconnect();
      track.removeEventListener("focusin", changeCard);
      track.removeEventListener("scroll", syncVisibleCard);
      for (const [control, value] of suppressed) restore(control, value);
    };
  }, [trackRef, rows]);
  return pendingIndex;
}

// Paged grids fill columns first. Carousels are the same layout with a single row.
function rowItems(track: HTMLElement, row: number) {
  const rows = Number(track.dataset.dashboardRows);
  return Array.from(track.children).flatMap((cell, index) => {
    if (index % rows !== row) return [];
    const item = resultItem(cell.querySelector(openSelector));
    return item ? [item] : [];
  });
}

function adjacentTrack(track: HTMLElement, item: HTMLElement, down: boolean) {
  const grid = track.closest("[data-dashboard-presentation]");
  if (!grid) return;
  const tracks = Array.from(grid.querySelectorAll<HTMLElement>(trackSelector));
  if (!down) tracks.reverse();
  const origin = item.getBoundingClientRect();
  let best: HTMLElement | undefined;
  let gap = Infinity;
  let distance = Infinity;
  for (const other of tracks.slice(tracks.indexOf(track) + 1)) {
    const bounds = other.getBoundingClientRect();
    const dy = down ? bounds.top - origin.bottom : origin.top - bounds.bottom;
    if (dy < -1 || dy > gap) continue;
    const rows = Number(other.dataset.dashboardRows);
    let items: HTMLElement[] = [];
    for (let i = 0; i < rows && !items.length; i++) items = rowItems(other, down ? i : rows - 1 - i);
    for (const candidate of items) {
      const rect = candidate.getBoundingClientRect();
      if (bounds.width && (rect.right <= bounds.left || rect.left >= bounds.right)) continue;
      const dx = Math.abs(rect.left + rect.right - origin.left - origin.right);
      if (dy < gap || dx < distance) {
        best = candidate;
        gap = dy;
        distance = dx;
      }
    }
  }
  return best;
}

export function navigateDashboardCards(
  event: KeyboardEvent<HTMLDivElement>,
  onBoundary?: (index: number, direction: number) => void,
) {
  const track = event.currentTarget;
  const current = resultItem(event.target);
  if (!current || current.closest(trackSelector) !== track) return;
  if (
    isPlainEscape(event.nativeEvent) &&
    event.target instanceof HTMLElement &&
    !event.target.matches(openSelector) &&
    !hasPageKeyboardOverlay(event.target)
  ) {
    event.preventDefault();
    event.stopPropagation();
    focusItem(current);
    return;
  }
  if (event.defaultPrevented || !ownsResultKey(event.nativeEvent) || event.key === " ") return;
  const cells = Array.from(track.children);
  const index = cells.findIndex((cell) => cell.contains(current));
  if (index < 0) return;
  event.preventDefault();
  event.stopPropagation();
  const rows = Number(track.dataset.dashboardRows);
  const row = index % rows;
  if (event.key === "ArrowUp" || event.key === "ArrowDown") {
    const down = event.key === "ArrowDown";
    const next = index + (down ? 1 : -1);
    const withinColumn = down ? row < rows - 1 : row > 0;
    const item = withinColumn ? resultItem(cells[next]?.querySelector(openSelector) ?? null) : null;
    focusItem(item ?? adjacentTrack(track, current, down));
    return;
  }
  const items = rowItems(track, row);
  const position = items.indexOf(current);
  if (event.key === "Home") focusItem(items[0]);
  else if (event.key === "End") focusItem(items.at(-1));
  else {
    const direction = event.key === "ArrowLeft" ? -1 : 1;
    const item = items[position + direction];
    if (item) focusItem(item);
    else onBoundary?.(index, direction);
  }
}

export function useDashboardTabStop(current: number) {
  const [focused, setFocused] = useState<number | null>(null);
  return (value: number) => ({
    "data-dashboard-nav": true,
    tabIndex: (focused ?? current) === value ? 0 : -1,
    onFocus: () => setFocused(value),
    onBlur: () => setFocused(null),
  });
}

// Keep native links and buttons so Enter, modifier clicks and context menus work.
export function navigateDashboardLinks(event: KeyboardEvent<HTMLElement>) {
  if (
    event.defaultPrevented ||
    event.altKey ||
    event.metaKey ||
    event.ctrlKey ||
    event.shiftKey ||
    event.nativeEvent.isComposing
  )
    return;
  if (!["ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key)) return;
  const controls = Array.from(event.currentTarget.querySelectorAll<HTMLElement>("a[href],button"));
  const index = controls.indexOf(event.target as HTMLElement);
  if (index === -1) return;
  event.preventDefault();
  const next =
    event.key === "Home"
      ? 0
      : event.key === "End"
        ? controls.length - 1
        : (index + (event.key === "ArrowLeft" ? -1 : 1) + controls.length) % controls.length;
  controls[next].focus();
}
