import { describe, expect, it } from "vitest";
import {
  DOUBLE_TAP_WINDOW_MS,
  IDLE_DOUBLE_TAP,
  doubleTapZone,
  formatDoubleTapSeek,
  registerDoubleTap,
  type DoubleTapOutcome,
  type DoubleTapTracker,
  type DoubleTapZone,
} from "../utils/doubleTapSeek";

function taps(sequence: Array<[DoubleTapZone, number]>) {
  let tracker: DoubleTapTracker = IDLE_DOUBLE_TAP;
  const outcomes: DoubleTapOutcome[] = [];
  for (const [zone, at] of sequence) {
    const result = registerDoubleTap(tracker, zone, at);
    tracker = result.tracker;
    outcomes.push(result.outcome);
  }
  return outcomes;
}

describe("doubleTapZone", () => {
  it("splits the video into thirds", () => {
    expect(doubleTapZone(0, 300)).toBe("backward");
    expect(doubleTapZone(99, 300)).toBe("backward");
    expect(doubleTapZone(100, 300)).toBe("middle");
    expect(doubleTapZone(200, 300)).toBe("middle");
    expect(doubleTapZone(201, 300)).toBe("forward");
    expect(doubleTapZone(300, 300)).toBe("forward");
  });

  it("treats an unmeasured element as the middle, which never seeks", () => {
    expect(doubleTapZone(10, 0)).toBe("middle");
  });
});

describe("registerDoubleTap", () => {
  it("reports a lone tap as an ordinary tap at once", () => {
    expect(taps([["forward", 1000]])).toEqual([{ kind: "tap" }]);
  });

  it("seeks forward on a double tap on the right and asks to undo the first tap", () => {
    expect(
      taps([
        ["forward", 1000],
        ["forward", 1200],
      ]),
    ).toEqual([{ kind: "tap" }, { kind: "seek", seconds: 10, total: 10, zone: "forward", revertFirstTap: true }]);
  });

  it("seeks backward on a double tap on the left", () => {
    expect(
      taps([
        ["backward", 1000],
        ["backward", 1200],
      ])[1],
    ).toEqual({
      kind: "seek",
      seconds: -10,
      total: -10,
      zone: "backward",
      revertFirstTap: true,
    });
  });

  it("never seeks from the middle third", () => {
    expect(
      taps([
        ["middle", 1000],
        ["middle", 1100],
        ["middle", 1200],
      ]),
    ).toEqual([{ kind: "tap" }, { kind: "tap" }, { kind: "tap" }]);
  });

  it("keeps two slow taps as two ordinary taps", () => {
    expect(
      taps([
        ["forward", 1000],
        ["forward", 1000 + DOUBLE_TAP_WINDOW_MS + 1],
      ]),
    ).toEqual([{ kind: "tap" }, { kind: "tap" }]);
  });

  it("does not pair taps on different sides", () => {
    expect(
      taps([
        ["backward", 1000],
        ["forward", 1100],
      ]),
    ).toEqual([{ kind: "tap" }, { kind: "tap" }]);
  });

  it("accumulates further quick taps without undoing anything again", () => {
    const outcomes = taps([
      ["forward", 1000],
      ["forward", 1200],
      ["forward", 1400],
      ["forward", 1600],
    ]);
    expect(outcomes.slice(1)).toEqual([
      { kind: "seek", seconds: 10, total: 10, zone: "forward", revertFirstTap: true },
      { kind: "seek", seconds: 10, total: 20, zone: "forward", revertFirstTap: false },
      { kind: "seek", seconds: 10, total: 30, zone: "forward", revertFirstTap: false },
    ]);
  });

  it("starts a fresh sum when a run switches sides", () => {
    const outcomes = taps([
      ["forward", 1000],
      ["forward", 1200],
      ["backward", 1400],
    ]);
    expect(outcomes[2]).toEqual({ kind: "seek", seconds: -10, total: -10, zone: "backward", revertFirstTap: false });
  });

  it("ends a run on a pause or a middle tap, so the next tap is ordinary again", () => {
    expect(
      taps([
        ["forward", 1000],
        ["forward", 1200],
        ["forward", 2000],
      ])[2],
    ).toEqual({ kind: "tap" });
    expect(
      taps([
        ["forward", 1000],
        ["forward", 1200],
        ["middle", 1300],
        ["forward", 1400],
      ]).slice(2),
    ).toEqual([{ kind: "tap" }, { kind: "tap" }]);
  });

  it("uses per-direction intervals when given", () => {
    let tracker = registerDoubleTap(IDLE_DOUBLE_TAP, "backward", 0, { backwardSeconds: 5 }).tracker;
    expect(registerDoubleTap(tracker, "backward", 100, { backwardSeconds: 5 }).outcome).toMatchObject({
      seconds: -5,
    });
    tracker = registerDoubleTap(IDLE_DOUBLE_TAP, "forward", 0, { forwardSeconds: 30 }).tracker;
    expect(registerDoubleTap(tracker, "forward", 100, { forwardSeconds: 30 }).outcome).toMatchObject({
      seconds: 30,
    });
  });
});

describe("formatDoubleTapSeek", () => {
  it("signs the accumulated seek", () => {
    expect(formatDoubleTapSeek(-10)).toBe("−10s");
    expect(formatDoubleTapSeek(30)).toBe("+30s");
  });
});
