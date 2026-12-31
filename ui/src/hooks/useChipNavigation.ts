import { useId, useRef, useState, type KeyboardEvent, type MouseEvent, type RefObject } from "react";

// Wrapped chips have unequal widths. Pick the adjacent row first, then the closest
// horizontal center in that row, including when a short final row has no overlap.
function adjacentRow(items: NodeListOf<HTMLElement>, current: HTMLElement, down: boolean) {
  const origin = current.getBoundingClientRect();
  let nearest: HTMLElement | undefined;
  let rowGap = Infinity;
  let distance = Infinity;
  for (const item of items) {
    if (item === current) continue;
    const rect = item.getBoundingClientRect();
    const gap = down ? rect.top - origin.bottom : origin.top - rect.bottom;
    if (gap < 0 || gap > rowGap) continue;
    const dx = Math.abs(rect.left + rect.right - origin.left - origin.right);
    if (gap < rowGap || dx < distance) {
      nearest = item;
      rowGap = gap;
      distance = dx;
    }
  }
  return nearest;
}

// A single roving Tab stop for the selection, followed by the search input.
export function useChipNavigation({
  inputRef,
  values,
  disabled,
  locked,
  onChange,
}: {
  inputRef: RefObject<HTMLInputElement | null>;
  values: number[];
  disabled: boolean;
  locked: Set<number>;
  onChange: (values: number[]) => void;
}) {
  const hintId = useId();
  const [activeId, setActiveId] = useState<number | null>(null);
  const tabStop = activeId !== null && values.includes(activeId) ? activeId : values[0];
  const chipsRef = useRef<HTMLDivElement>(null);
  const anchorRef = useRef<HTMLElement>(null);
  const restoreId = useRef<number | null>(null);
  const [menuId, setMenuId] = useState<number | null>(null);

  function items() {
    return chipsRef.current!.querySelectorAll<HTMLElement>("[data-reference-chip]");
  }
  function focus(index: number) {
    const chip = items()[index];
    (chip ?? inputRef.current)?.focus();
  }

  function remove(id: number, backwards = false) {
    if (disabled || locked.has(id)) return;
    const index = values.indexOf(id);
    if (index < 0) return;
    // Move before unmounting so the browser never drops focus on the document.
    const previous = (backwards && index > 0) || index === values.length - 1;
    focus(index + (previous ? -1 : 1));
    onChange(values.filter((value) => value !== id));
  }

  function onInputKeyDown(event: KeyboardEvent<HTMLInputElement>) {
    if (
      disabled ||
      !values.length ||
      event.currentTarget.value ||
      event.nativeEvent.isComposing ||
      event.ctrlKey ||
      event.metaKey ||
      event.altKey ||
      event.shiftKey ||
      event.repeat
    )
      return;
    if (event.key !== "ArrowLeft" && event.key !== "Backspace") return;
    event.preventDefault();
    event.stopPropagation();
    focus(values.length - 1);
  }

  function openMenu(id: number, element: HTMLElement) {
    anchorRef.current = element;
    setMenuId(id);
  }

  function chipProps(id: number, index: number, hasActions: boolean) {
    return {
      "data-reference-chip": true,
      // Loading an image or description can insert a hover wrapper and replace
      // the focused DOM node. Transfer focus only to that same selection.
      ref: (node: HTMLElement | null) => {
        if (!node) return;
        if (menuId === id && !anchorRef.current?.isConnected) anchorRef.current = node;
        if (restoreId.current === id) {
          restoreId.current = null;
          if (document.activeElement === document.body) node.focus({ preventScroll: true });
        }
        return () => {
          if (node.contains(document.activeElement)) restoreId.current = id;
        };
      },
      role: "group",
      tabIndex: disabled || id !== tabStop ? -1 : 0,
      onFocus: () => setActiveId(id),
      "aria-describedby": disabled ? undefined : hintId,
      "aria-haspopup": hasActions ? ("menu" as const) : undefined,
      "aria-expanded": hasActions ? menuId === id : undefined,
      onContextMenu: (event: MouseEvent<HTMLElement>) => {
        if (!hasActions || disabled) return;
        event.preventDefault();
        event.currentTarget.focus();
        openMenu(id, event.currentTarget);
      },
      onKeyDown: (event: KeyboardEvent<HTMLElement>) => {
        if (
          disabled ||
          event.defaultPrevented ||
          event.nativeEvent.isComposing ||
          event.altKey ||
          event.ctrlKey ||
          event.metaKey
        )
          return;
        if (event.shiftKey && event.key !== "F10") return;
        switch (event.key) {
          case "ArrowLeft":
            focus(Math.max(0, index - 1));
            break;
          case "ArrowRight":
            focus(Math.min(values.length - 1, index + 1));
            break;
          case "ArrowUp":
          case "ArrowDown":
            adjacentRow(items(), event.currentTarget, event.key === "ArrowDown")?.focus();
            break;
          case "Home":
            focus(0);
            break;
          case "End":
            focus(values.length - 1);
            break;
          case "Escape":
            inputRef.current?.focus();
            break;
          case "Backspace":
          case "Delete":
            if (!event.repeat) remove(id, event.key === "Backspace");
            break;
          case "F10":
          case "ContextMenu":
          case "Enter":
          case " ":
            if (event.key === "F10" && !event.shiftKey) return;
            if (event.target !== event.currentTarget && (event.key === "Enter" || event.key === " ")) return;
            if (hasActions && !event.repeat) openMenu(id, event.currentTarget);
            break;
          default:
            return;
        }
        event.preventDefault();
        event.stopPropagation();
      },
    };
  }
  return {
    hintId,
    chipsRef,
    anchorRef,
    menuId,
    closeMenu: () => {
      anchorRef.current?.focus({ preventScroll: true });
      setMenuId(null);
    },
    tabStop,
    openMenu,
    remove,
    chipProps,
    onInputKeyDown,
  };
}
