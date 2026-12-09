import { useEffect } from "react";

let holders = 0;
let restore = "";

/**
 * Stops the page behind a modal from scrolling while `active`. Locks are counted, so the page's
 * own overflow comes back only when the last open modal releases it, whatever order they close in.
 */
export function useBodyScrollLock(active = true) {
  useEffect(() => {
    if (!active) return;
    if (holders++ === 0) {
      restore = document.body.style.overflow;
      document.body.style.overflow = "hidden";
    }
    return () => {
      if (--holders === 0) document.body.style.overflow = restore;
    };
  }, [active]);
}
