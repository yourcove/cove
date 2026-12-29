import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
  markAt,
  PANEL_HEIGHT,
  PANEL_WIDTH,
  PlaybackPanel,
  PlaybackSettings,
  SHARPNESS_LEVELS,
  starsAt,
} from "../vr/playbackPanel";
import type { ImmersiveButton } from "../vr/immersiveAddons";
import { StereoFocus } from "../vr/stereoFocus";

describe("VR playback panel", () => {
  beforeEach(() => {
    vi.spyOn(HTMLCanvasElement.prototype, "getContext").mockReturnValue({} as never);
    const stored = new Map<string, string>();
    vi.stubGlobal("localStorage", {
      getItem: (key: string) => stored.get(key) ?? null,
      setItem: (key: string, value: string) => void stored.set(key, value),
    });
  });
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  const panel = (filmedStereo: boolean) =>
    new PlaybackPanel(
      { paused: () => false, currentTime: () => 0, duration: () => 100, filmedStereo, backHint: () => "B" },
      new PlaybackSettings(),
      new StereoFocus(),
    );
  /** Every button found by sweeping along the button row. */
  const buttonsOf = (target: PlaybackPanel) => {
    const found = new Set<string>();
    for (let x = 0; x < PANEL_WIDTH; x += 4) {
      const hit = target.targetAt(x / PANEL_WIDTH, 380 / PANEL_HEIGHT);
      if (hit?.kind === "button") found.add(hit.button);
    }
    return [...found];
  };

  it("knows its timeline, its buttons and the see-through part above them", () => {
    const target = panel(true);
    expect(target.targetAt(0.5, 0.1)).toBeNull();
    expect(target.targetAt(0.5, 314 / PANEL_HEIGHT)).toEqual({ kind: "timeline", fraction: 0.5 });
    expect(target.targetAt(0, 314 / PANEL_HEIGHT)).toEqual({ kind: "timeline", fraction: 0 });
    expect(buttonsOf(target)).toEqual(["focus", "sharpness"]);
  });

  it("offers focus only for videos filmed with two lenses, and undoing the zoom only when zoomed", () => {
    expect(buttonsOf(panel(false))).toEqual(["sharpness"]);
    new PlaybackSettings().stepZoom(1);
    expect(buttonsOf(panel(false))).toEqual(["sharpness", "zoomReset"]);
  });

  it("has room for extensions' buttons, below the others when they do not fit", () => {
    let addons: ImmersiveButton[] = [];
    const panel = new PlaybackPanel(
      {
        paused: () => false,
        currentTime: () => 0,
        duration: () => 100,
        filmedStereo: false,
        backHint: () => "B",
        smooth: () => "on",
        addons: () => addons,
      },
      new PlaybackSettings(),
      new StereoFocus(),
    );
    const at = (row: number) => {
      const found = new Set<string>();
      for (let x = 0; x <= PANEL_WIDTH; x += 5) {
        const target = panel.targetAt(x / PANEL_WIDTH, (352 + 30 + row * 72) / PANEL_HEIGHT);
        if (target?.kind === "button") found.add(target.button);
      }
      return [...found];
    };
    expect(at(0)).toEqual(["sharpness", "smooth"]);
    addons = [{ id: "0:a", label: "A", press: () => {} }];
    expect(at(0)).toEqual(["sharpness", "smooth", "addon:0:a"]);
    expect(at(1)).toEqual([]);
    addons = [1, 2, 3, 4].map((n) => ({ id: `0:${n}`, label: "B", width: 200, press: () => {} }));
    expect(at(0)).toEqual(["sharpness", "smooth"]);
    expect(at(1)).toEqual(["addon:0:1", "addon:0:2", "addon:0:3", "addon:0:4"]);
  });

  it("opens and closes with A, also over a paused video", () => {
    let paused = false;
    const target = new PlaybackPanel(
      { paused: () => paused, currentTime: () => 0, duration: () => 100, filmedStereo: true, backHint: () => "B" },
      new PlaybackSettings(),
      new StereoFocus(),
    );
    expect(target.visible).toBe(false);
    target.toggleOpen();
    expect(target.open).toBe(true);
    target.toggleOpen();
    expect(target.visible).toBe(false);
    paused = true;
    target.touch();
    expect(target.open).toBe(true);
    target.toggleOpen();
    expect(target.visible).toBe(false);
    target.toggleOpen();
    expect(target.open).toBe(true);
  });

  it("cycles the sharpness through off, which takes away even the automatic part", () => {
    const settings = new PlaybackSettings();
    const seen = SHARPNESS_LEVELS.map(() => {
      settings.nextSharpness();
      return SHARPNESS_LEVELS[settings.sharpness].label;
    });
    expect(seen).toEqual(["high", "extra high", "off", "auto"]);
    expect(SHARPNESS_LEVELS.find(({ label }) => label === "off")!.amount).toBeNull();
  });

  it("offers what can be done to the video in a row above, and only what is given", () => {
    const add = vi.fn().mockResolvedValue(undefined);
    const set = vi.fn();
    let time = 10;
    const target = new PlaybackPanel(
      {
        paused: () => false,
        currentTime: () => time,
        duration: () => 100,
        filmedStereo: false,
        backHint: () => "B",
        controls: () => ({
          rating: { stars: 3, step: 0.5, set },
          speed: { rate: 1, next: () => {} },
          addSegment: add,
        }),
        subtitles: () => null,
      },
      new PlaybackSettings(),
      new StereoFocus(),
    );
    expect(buttonsOf(target)).toEqual(["rating", "speed", "segment"]);

    target.markSegment();
    time = 4;
    target.markSegment(); // ended before its start, after seeking back
    expect(add).toHaveBeenCalledExactlyOnceWith(4, 10);
    target.markSegment();
    target.markSegment(); // ended at once: never mind
    expect(add).toHaveBeenCalledOnce();

    target.rateAt(0.99);
    expect(set).toHaveBeenLastCalledWith(5);
    target.rateAt(0.55);
    expect(set).toHaveBeenLastCalledWith(null); // it has three stars already
  });

  it("rates in the smallest step from one end of the stars to the other", () => {
    expect(starsAt(0, 0.5)).toBe(0.5);
    expect(starsAt(0.5, 0.5)).toBe(2.5);
    expect(starsAt(0.5, 1)).toBe(3);
    expect(starsAt(1, 0.5)).toBe(5);
  });

  it("names the shortest segment at a moment", () => {
    const marks = [
      { start: 0, end: 100, label: "long" },
      { start: 10, end: 20, label: "short" },
    ];
    expect(markAt(marks, 15)?.label).toBe("short");
    expect(markAt(marks, 50)?.label).toBe("long");
    expect(markAt(marks, 150)).toBeNull();
  });

  it("remembers the settings and keeps the zoom in range", () => {
    const settings = new PlaybackSettings();
    expect([settings.focus, settings.sharpness, settings.zoom]).toEqual([true, 0, 1]);
    settings.setFocus(false);
    settings.nextSharpness();
    for (let i = 0; i < 30; i++) settings.stepZoom(1);
    const again = new PlaybackSettings();
    expect([again.focus, again.sharpness, again.zoom]).toEqual([false, 1, 2]);
  });
});
