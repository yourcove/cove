// Tracks how many keyboard-owning overlays (e.g. the filter dialog or image lightbox) are open.
//
// Global keyboard shortcuts (list pagination, app navigation) are registered as window-level
// keydown listeners and fire in registration order, so a modal that opens later cannot rely on
// stopPropagation to silence them. Instead those shortcut handlers consult this counter and bail
// while an overlay owns the keyboard — e.g. dialog arrow keys must not also page the list behind it.

let openOverlayCount = 0;

/** Mark an overlay as open. Returns a release function that is safe to call at most once. */
export function pushOverlay(): () => void {
  openOverlayCount += 1;
  let released = false;
  return () => {
    if (released) return;
    released = true;
    openOverlayCount = Math.max(0, openOverlayCount - 1);
  };
}

/** True while at least one keyboard-owning overlay (e.g. the lightbox) is open. */
export function isOverlayOpen(): boolean {
  return openOverlayCount > 0;
}

export function hasDocumentKeyboardOverlay(target: EventTarget | null) {
  return (
    isOverlayOpen() ||
    document.querySelector("[role='dialog'], [aria-modal='true']") != null ||
    (target instanceof Element && target.closest("[role='listbox'], [role='menu']") != null)
  );
}

// Some older overlays (such as the video queue) only mark their full-screen backdrop.
export function hasBlockingBackdrop() {
  return document.querySelector(".fixed.inset-0:not(.pointer-events-none)") != null;
}

export function hasPageKeyboardOverlay(target: EventTarget | null) {
  return hasDocumentKeyboardOverlay(target) || hasBlockingBackdrop();
}

/** Viewer bindings can run in their own dialog, but not a menu or dialog above it. */
export function isNestedKeyboardOverlay(target: EventTarget | null) {
  const overlay =
    target instanceof Element ? target.closest("[role=dialog], [role=menu], [role=listbox], [aria-modal=true]") : null;
  return !!overlay && !overlay.hasAttribute("data-keyboard-viewer");
}
