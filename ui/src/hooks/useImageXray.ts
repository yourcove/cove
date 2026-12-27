import { useCallback, useSyncExternalStore } from "react";

const IMAGE_XRAY_KEY = "cove.image.faceOverlay";

const listeners = new Set<() => void>();
// Holds the choice when the browser refuses to store it.
let unstored: boolean | undefined;

function subscribe(listener: () => void) {
  listeners.add(listener);
  window.addEventListener("storage", listener);
  return () => {
    listeners.delete(listener);
    window.removeEventListener("storage", listener);
  };
}

function readImageXray(): boolean {
  if (unstored !== undefined) return unstored;
  try {
    return window.localStorage.getItem(IMAGE_XRAY_KEY) === "true";
  } catch {
    return false;
  }
}

/**
 * Whether images show their face boxes, remembered in this browser. The image page and the fullscreen viewer over it
 * are mounted together, so they share one value and a change in either shows in both.
 */
export function useImageXray(): [enabled: boolean, toggle: () => void] {
  const enabled = useSyncExternalStore(subscribe, readImageXray, () => false);
  const toggle = useCallback(() => {
    const next = !readImageXray();
    try {
      window.localStorage.setItem(IMAGE_XRAY_KEY, String(next));
      unstored = undefined;
    } catch {
      unstored = next;
    }
    for (const listener of listeners) listener();
  }, []);
  return [enabled, toggle];
}
