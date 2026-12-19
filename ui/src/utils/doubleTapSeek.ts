// Double-tap to seek on touch screens: the left third of the video seeks back, the right third
// forward, and the middle third is left to the ordinary tap. Kept free of React so the zone and
// accumulation rules can be tested on their own.

/** Longest gap between two taps that still counts as a double tap. */
export const DOUBLE_TAP_WINDOW_MS = 300;
/** Seconds one tap of a double tap seeks, in each direction. Matches the player's ±10 s buttons. */
export const DOUBLE_TAP_SEEK_SECONDS = 10;

export type DoubleTapZone = "backward" | "middle" | "forward";
type SeekZone = Exclude<DoubleTapZone, "middle">;

export function doubleTapZone(offsetX: number, width: number): DoubleTapZone {
  if (!(width > 0)) return "middle";
  const fraction = offsetX / width;
  if (fraction < 1 / 3) return "backward";
  if (fraction > 2 / 3) return "forward";
  return "middle";
}

export type DoubleTapTracker = {
  lastTapAt: number | null;
  lastZone: DoubleTapZone | null;
  /** The seek a run of taps has built up so far, once a double tap has started one. */
  streak: { zone: SeekZone; seconds: number } | null;
};

export const IDLE_DOUBLE_TAP: DoubleTapTracker = { lastTapAt: null, lastZone: null, streak: null };

export type DoubleTapOutcome =
  /** An ordinary tap: the player does what a tap always does. */
  | { kind: "tap" }
  /**
   * Seek by `seconds`; `total` is the run's sum so far, for the on-video indicator. The first tap of
   * a double tap already ran as an ordinary tap, so `revertFirstTap` asks the player to undo it.
   */
  | { kind: "seek"; seconds: number; total: number; zone: SeekZone; revertFirstTap: boolean };

export type DoubleTapOptions = {
  windowMs?: number;
  backwardSeconds?: number;
  forwardSeconds?: number;
};

/**
 * Feeds one tap into the tracker. The first tap is never held back: it is reported as an ordinary
 * tap straight away, so single taps feel as quick as before. A second tap on the same side within
 * the window turns the pair into a seek, and each further quick tap on a side adds to it.
 */
export function registerDoubleTap(
  tracker: DoubleTapTracker,
  zone: DoubleTapZone,
  at: number,
  {
    windowMs = DOUBLE_TAP_WINDOW_MS,
    backwardSeconds = DOUBLE_TAP_SEEK_SECONDS,
    forwardSeconds = DOUBLE_TAP_SEEK_SECONDS,
  }: DoubleTapOptions = {},
): { tracker: DoubleTapTracker; outcome: DoubleTapOutcome } {
  const quick = tracker.lastTapAt !== null && at - tracker.lastTapAt >= 0 && at - tracker.lastTapAt <= windowMs;
  const single = { tracker: { lastTapAt: at, lastZone: zone, streak: null }, outcome: { kind: "tap" as const } };
  if (zone === "middle" || !quick) return single;
  // A run continues on either side; the opposite side starts its own sum.
  if (!tracker.streak && tracker.lastZone !== zone) return single;

  const seconds = zone === "backward" ? -backwardSeconds : forwardSeconds;
  const total = tracker.streak?.zone === zone ? tracker.streak.seconds + seconds : seconds;
  return {
    tracker: { lastTapAt: at, lastZone: zone, streak: { zone, seconds: total } },
    outcome: { kind: "seek", seconds, total, zone, revertFirstTap: tracker.streak === null },
  };
}

/** "−10s" / "+20s", with a true minus sign. */
export function formatDoubleTapSeek(totalSeconds: number) {
  return `${totalSeconds < 0 ? "−" : "+"}${Math.abs(totalSeconds)}s`;
}
