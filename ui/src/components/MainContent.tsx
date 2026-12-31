import type { Route } from "../router/location";
import { useLayoutEffect, useRef, type ReactNode } from "react";

export function MainContent({ route, children }: { route: Route; children: ReactNode }) {
  const main = useRef<HTMLElement>(null);

  // Start sequential navigation in the new page. Shift+Tab still reaches the navbar.
  // Leave focus alone when a page or a dialog already chose a control.
  useLayoutEffect(() => {
    function focusPage() {
      const active = document.activeElement;
      if (active === document.body || active?.closest(".cove-navbar")) main.current?.focus({ preventScroll: true });
    }
    focusPage();
    window.addEventListener("cove-page-reset", focusPage);
    return () => window.removeEventListener("cove-page-reset", focusPage);
  }, [route]);

  return (
    <main
      ref={main}
      id="main-content"
      tabIndex={-1}
      className="outline-none w-full px-(--main-gutter-x) py-(--main-gutter-y) [--main-gutter-x:--spacing(3)] [--main-gutter-y:--spacing(3)] sm:[--main-gutter-x:--spacing(4)] sm:[--main-gutter-y:--spacing(5)] md:[--main-gutter-x:--spacing(6)]"
    >
      {children}
    </main>
  );
}
