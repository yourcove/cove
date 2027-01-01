import { isPlainEscape } from "../keyboard/keybindings";
import { useEffect, useLayoutEffect, useRef, type RefObject } from "react";
import { resultItem } from "../keyboard/resultNavigation";
import { hasPageKeyboardOverlay } from "../utils/overlayState";

// Listen after focused controls and the shortcut provider. A pending chord, editor,
// drag handle, or open popup gets first refusal on Escape.
export function useResultEscape(clearSelection: (() => void) | undefined, results?: RefObject<HTMLElement | null>) {
  const returnItem = useRef<HTMLElement | null>(null);
  useLayoutEffect(() => {
    if (clearSelection || !returnItem.current) return;
    const item = returnItem.current;
    returnItem.current = null;
    // Leaving selection mode puts the normal Open link back on the card.
    if (item.contains(document.activeElement) || document.activeElement === document.body) {
      item.querySelector<HTMLElement>("[data-result-open]")?.focus({ preventScroll: true });
    }
  }, [clearSelection]);

  useEffect(() => {
    if (!clearSelection && !results) return;
    function handleEscape(event: KeyboardEvent) {
      if (!isPlainEscape(event)) return;
      const target = event.target;
      if (hasPageKeyboardOverlay(target) || document.fullscreenElement) return;
      if (
        target instanceof HTMLElement &&
        (target.isContentEditable ||
          target.matches("input:not([data-result-select]), textarea, select, [role=combobox]"))
      )
        return;

      if (clearSelection) {
        event.preventDefault();
        returnItem.current = resultItem(target);
        clearSelection();
      } else if (
        target instanceof HTMLElement &&
        results?.current?.contains(target) &&
        (target === results.current || target.matches("[data-result-open], [data-result-select]"))
      ) {
        event.preventDefault();
        target.blur();
      }
    }
    window.addEventListener("keydown", handleEscape);
    return () => window.removeEventListener("keydown", handleEscape);
  }, [clearSelection, results]);
}
