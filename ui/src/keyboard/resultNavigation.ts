import type { KeyboardEvent as ReactKeyboardEvent } from "react";

const ITEM = "[data-result-item]";
const OPEN = "[data-result-open]";
const SELECT = "[data-result-select]";

// Keep native Enter and modified link activation, except for an explicit lightbox shortcut.
export function imagePreviewShortcut(onPreview?: () => void) {
  if (!onPreview) return;
  return {
    "aria-keyshortcuts": "Shift+Enter",
    onKeyDown(event: ReactKeyboardEvent<HTMLElement>) {
      if (
        event.key !== "Enter" ||
        !event.shiftKey ||
        event.altKey ||
        event.ctrlKey ||
        event.metaKey ||
        event.defaultPrevented ||
        event.nativeEvent.isComposing
      )
        return;
      event.preventDefault();
      event.stopPropagation();
      if (!event.repeat) onPreview();
    },
  };
}

// Selection mode replaces overlay links with selection buttons. Keep the item, not the
// transient link, as the return point when jumping between results and the toolbar.
function primary(item: HTMLElement) {
  if (item.closest("details:not([open])")) return;
  return item.querySelector<HTMLElement>(OPEN) ?? item.querySelector<HTMLElement>(SELECT);
}

export function focusItem(item: HTMLElement | undefined) {
  if (!item) return;
  const control = primary(item);
  if (!control) return;
  control.focus({ preventScroll: true });
  item.scrollIntoView?.({ block: "nearest", inline: "nearest" });
}

export function focusResults(list: HTMLElement | null, previous: HTMLElement | null) {
  if (!list) return;
  if (previous && list.contains(previous) && primary(previous)) return focusItem(previous);
  const first = Array.from(list.querySelectorAll<HTMLElement>(ITEM)).find(primary);
  if (first) focusItem(first);
  else list.focus();
}

export function resultItem(target: EventTarget | null) {
  return target instanceof HTMLElement ? target.closest<HTMLElement>(ITEM) : null;
}

function resultKey(event: KeyboardEvent) {
  if (event.altKey || event.metaKey || event.ctrlKey || event.isComposing) return false;
  return (
    event.key === " " ||
    (!event.shiftKey && ["ArrowUp", "ArrowDown", "ArrowLeft", "ArrowRight", "Home", "End"].includes(event.key))
  );
}

// The global shortcut provider runs in capture, before the focused collection gets the key.
export function ownsResultKey(event: KeyboardEvent) {
  const target = event.target;
  return (
    resultKey(event) &&
    target instanceof HTMLElement &&
    target.matches(OPEN + ", " + SELECT) &&
    !!resultItem(target)?.closest("[data-result-list]")
  );
}

// Use the rendered positions, including responsive columns and masonry walls. Only move to
// cards in the same row/column, preferring the nearest center.
function neighbor(items: HTMLElement[], current: HTMLElement, key: string) {
  if (key === "Home") return items[0];
  if (key === "End") return items.at(-1);
  const horizontal = key === "ArrowLeft" || key === "ArrowRight";
  const forward = key === "ArrowRight" || key === "ArrowDown";
  const rect = current.getBoundingClientRect();
  let best: HTMLElement | undefined;
  let distance = Infinity;
  for (const item of items) {
    if (item === current) continue;
    const other = item.getBoundingClientRect();
    const dx = (other.left + other.right - rect.left - rect.right) / 2;
    const dy = (other.top + other.bottom - rect.top - rect.bottom) / 2;
    if ((horizontal ? dx : dy) * (forward ? 1 : -1) <= 0) continue;
    if (
      horizontal
        ? other.bottom <= rect.top || other.top >= rect.bottom
        : other.right <= rect.left || other.left >= rect.right
    )
      continue;
    const score = Math.hypot(dx, dy);
    if (score < distance) {
      best = item;
      distance = score;
    }
  }
  return best;
}

function navigateResults(event: ReactKeyboardEvent<HTMLElement>) {
  if (event.defaultPrevented || !ownsResultKey(event.nativeEvent)) return;
  const current = resultItem(event.target);
  if (!current || current.closest("[data-result-list]") !== event.currentTarget) return;
  if (event.key === " ") {
    const toggle = current.querySelector<HTMLElement>(SELECT);
    if (!toggle) return;
    event.preventDefault();
    event.stopPropagation();
    if (event.repeat) return;
    toggle.focus({ preventScroll: true });
    // Use the same ordered-range handling as a Shift-click, including table checkboxes.
    toggle.dispatchEvent(new MouseEvent("click", { bubbles: true, cancelable: true, shiftKey: event.shiftKey }));
    return;
  }
  event.preventDefault();
  event.stopPropagation();
  const items = Array.from(event.currentTarget.querySelectorAll<HTMLElement>(ITEM)).filter(
    (item) => item.closest("[data-result-list]") === event.currentTarget && primary(item),
  );
  focusItem(neighbor(items, current, event.key));
}

export const resultListProps = { "data-result-list": true, onKeyDown: navigateResults };
