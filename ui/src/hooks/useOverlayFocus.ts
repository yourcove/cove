import { useEffectEvent, useLayoutEffect, type RefObject } from "react";

const controls = "a[href],button,input:not([type=hidden]),select,textarea,[tabindex],[contenteditable=true]";

function focusable(panel: HTMLElement) {
  return Array.from(panel.querySelectorAll<HTMLElement>(controls)).filter(
    (element) =>
      element.tabIndex >= 0 &&
      !element.matches(":disabled, [aria-disabled=true]") &&
      !element.closest("[hidden],[inert]") &&
      element.checkVisibility?.({ visibilityProperty: true }) !== false,
  );
}

/** Move into a newly mounted overlay and back to the trigger on close. A child popup
 * can consume Escape first. Re-rendering the parent must not reset the user's focus. */
export function useOverlayFocus(
  open: boolean,
  ref: RefObject<HTMLElement | null>,
  onClose: () => void,
  mode: "menu" | "dialog" | "viewer" = "dialog",
) {
  const close = useEffectEvent(onClose);
  useLayoutEffect(() => {
    const panel = ref.current;
    if (!open || !panel) return;
    const previous = document.activeElement;
    if (!panel.contains(previous)) {
      const items = mode === "viewer" ? [] : focusable(panel);
      (items.find((item) => item.getAttribute("aria-current") === "page") ?? items[0] ?? panel).focus({
        preventScroll: true,
      });
    }

    function handleKey(event: KeyboardEvent) {
      if (!panel || event.defaultPrevented || event.isComposing || event.altKey || event.metaKey || event.ctrlKey)
        return;
      const active = document.activeElement;
      if (active !== document.body && active?.closest('[role="dialog"],[role="menu"],[aria-modal=true]') !== panel)
        return;
      if (event.key === "Escape" || (mode === "menu" && event.key === "Tab")) {
        if (event.key === "Escape") event.preventDefault();
        close();
        return;
      }
      if (event.key === "Tab") {
        const items = focusable(panel);
        if (
          !items.length ||
          active === panel ||
          active === document.body ||
          active === (event.shiftKey ? items[0] : items.at(-1))
        ) {
          event.preventDefault();
          ((event.shiftKey ? items.at(-1) : items[0]) ?? panel).focus();
        }
        return;
      }
      if (
        mode !== "menu" ||
        !["ArrowDown", "ArrowUp", "Home", "End"].includes(event.key) ||
        active?.matches("input,textarea,select,[contenteditable=true]")
      )
        return;
      const items = focusable(panel);
      if (!items.length) return;
      const index = items.findIndex((item) => item === active);
      const next =
        event.key === "Home"
          ? 0
          : event.key === "End"
            ? items.length - 1
            : (index + (event.key === "ArrowDown" ? 1 : -1) + items.length) % items.length;
      event.preventDefault();
      items[next].focus();
    }
    window.addEventListener("keydown", handleKey);
    return () => {
      window.removeEventListener("keydown", handleKey);
      if (
        previous instanceof HTMLElement &&
        (document.activeElement === document.body || panel.contains(document.activeElement))
      ) {
        previous.focus({ preventScroll: true });
      }
    };
  }, [open, ref, mode]);
}
