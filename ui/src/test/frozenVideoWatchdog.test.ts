import { describe, expect, it } from "vitest";
import { createFrozenVideoDetector, type FrozenVideoSample } from "../utils/frozenVideoWatchdog";

const playing: FrozenVideoSample = {
  currentTime: 0,
  paused: false,
  seeking: false,
  ended: false,
  readyState: 4,
  visible: true,
  videoWidth: 0,
  decodedFrames: 0,
};

/** Feeds samples 0.5 s of media time apart and returns how many of them reported a frozen picture. */
function run(overrides: (index: number) => Partial<FrozenVideoSample>, count = 20, start = 0) {
  const detector = createFrozenVideoDetector({ graceSec: 2 });
  let fired = 0;
  for (let i = 0; i < count; i++) {
    if (detector.sample({ ...playing, currentTime: start + i * 0.5, ...overrides(i) })) fired++;
  }
  return fired;
}

describe("createFrozenVideoDetector", () => {
  it("fires exactly once when time advances with zero decoded frames", () => {
    expect(run(() => ({}))).toBe(1);
  });

  it("fires after the grace period of media time, not before", () => {
    const detector = createFrozenVideoDetector({ graceSec: 2 });
    const results = [0, 0.5, 1, 1.5, 2, 2.5].map((t) => detector.sample({ ...playing, currentTime: t }));
    expect(results).toEqual([false, false, false, false, true, false]);
  });

  it("fires when there is no frame counter and the video has no width", () => {
    expect(run(() => ({ decodedFrames: null }))).toBe(1);
  });

  it("fires when the video has a size but decodes no frames", () => {
    expect(run(() => ({ videoWidth: 1920 }))).toBe(1);
  });

  it("never fires once a picture is decoded", () => {
    expect(run((i) => (i >= 2 ? { videoWidth: 1920, decodedFrames: 12 } : {}))).toBe(0);
    expect(run(() => ({ videoWidth: 1920, decodedFrames: null }))).toBe(0);
  });

  it("does not fire for a paused video", () => {
    expect(run(() => ({ paused: true }))).toBe(0);
  });

  it("does not count seeking, buffering or ended playback", () => {
    expect(run(() => ({ seeking: true }))).toBe(0);
    expect(run(() => ({ readyState: 1 }))).toBe(0);
    expect(run(() => ({ ended: true }))).toBe(0);
  });

  it("does not fire while the page is hidden or the player is off screen", () => {
    expect(run(() => ({ visible: false }))).toBe(0);
  });

  it("starts the grace period again after the player was hidden", () => {
    // Visible for 1.5 s, hidden, then visible again: the earlier progress does not count.
    const detector = createFrozenVideoDetector({ graceSec: 2 });
    const samples: Partial<FrozenVideoSample>[] = [
      { currentTime: 0 },
      { currentTime: 0.5 },
      { currentTime: 1 },
      { currentTime: 1.5 },
      { currentTime: 2, visible: false },
      { currentTime: 2.5 },
      { currentTime: 3 },
      { currentTime: 3.5 },
      { currentTime: 4 },
    ];
    const results = samples.map((s) => detector.sample({ ...playing, ...s }));
    expect(results.indexOf(true)).toBe(-1);
    expect(detector.sample({ ...playing, currentTime: 4.5 })).toBe(true);
  });

  it("does not count a seek jump as playback progress", () => {
    const detector = createFrozenVideoDetector({ graceSec: 2 });
    expect(detector.sample({ ...playing, currentTime: 0 })).toBe(false);
    expect(detector.sample({ ...playing, currentTime: 60 })).toBe(false);
    expect(detector.sample({ ...playing, currentTime: 60.5 })).toBe(false);
  });
});
