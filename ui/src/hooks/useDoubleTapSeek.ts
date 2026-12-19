import { useCallback, useEffect, useRef, useState } from "react";
import type React from "react";
import {
  DOUBLE_TAP_WINDOW_MS,
  doubleTapZone,
  IDLE_DOUBLE_TAP,
  registerDoubleTap,
  type DoubleTapOptions,
  type DoubleTapTracker,
} from "../utils/doubleTapSeek";

/** How long the "+10s" indicator stays after the last tap of a run. */
const INDICATOR_HOLD_MS = 700;

export type DoubleTapSeekIndicatorState = { zone: "backward" | "forward"; total: number; tap: number };

/**
 * Double-tap to seek for a video surface. Only touch and pen taps take part; a mouse click keeps
 * its single-click and double-click meanings. Wire `onPointerDown`, `onClick` and `onDoubleClick`
 * onto the tapped element, and render `indicator`.
 */
export function useDoubleTapSeek({
  onTap,
  seekBy,
  options,
}: {
  /** What a tap does today (play/pause). Called again to undo the first tap of a double tap. */
  onTap: () => void;
  seekBy: (seconds: number) => void;
  options?: DoubleTapOptions;
}) {
  const trackerRef = useRef<DoubleTapTracker>(IDLE_DOUBLE_TAP);
  const pointerTypeRef = useRef<string | null>(null);
  const hideTimerRef = useRef<ReturnType<typeof setTimeout> | undefined>(undefined);
  const [indicator, setIndicator] = useState<DoubleTapSeekIndicatorState | null>(null);
  const latest = useRef({ onTap, seekBy, options });
  useEffect(() => {
    latest.current = { onTap, seekBy, options };
  });

  useEffect(() => () => clearTimeout(hideTimerRef.current), []);

  const onPointerDown = useCallback((event: React.PointerEvent<HTMLElement>) => {
    pointerTypeRef.current = event.pointerType || null;
  }, []);

  const onClick = useCallback((event: React.MouseEvent<HTMLElement>) => {
    const { onTap: tap, seekBy: seek, options: tapOptions } = latest.current;
    const pointerType = pointerTypeRef.current;
    pointerTypeRef.current = null;
    if (pointerType !== "touch" && pointerType !== "pen") {
      trackerRef.current = IDLE_DOUBLE_TAP;
      tap();
      return;
    }
    const rect = event.currentTarget.getBoundingClientRect();
    const zone = doubleTapZone(event.clientX - rect.left, rect.width);
    const { tracker, outcome } = registerDoubleTap(trackerRef.current, zone, Date.now(), tapOptions);
    trackerRef.current = tracker;
    if (outcome.kind === "tap") {
      tap();
      return;
    }
    if (outcome.revertFirstTap) tap();
    seek(outcome.seconds);
    setIndicator((previous) => ({ zone: outcome.zone, total: outcome.total, tap: (previous?.tap ?? 0) + 1 }));
    clearTimeout(hideTimerRef.current);
    hideTimerRef.current = setTimeout(() => setIndicator(null), INDICATOR_HOLD_MS);
  }, []);

  /** Wraps the element's double-click action so a double tap that seeked does not also run it. */
  const onDoubleClick = useCallback((action: () => void) => {
    const { lastTapAt, streak } = trackerRef.current;
    const windowMs = latest.current.options?.windowMs ?? DOUBLE_TAP_WINDOW_MS;
    if (streak && lastTapAt !== null && Date.now() - lastTapAt <= windowMs) return;
    action();
  }, []);

  return { onPointerDown, onClick, onDoubleClick, indicator };
}
