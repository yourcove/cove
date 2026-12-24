import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { standInFor } from "../vr/smoothPlayback";
import { nextKeyIsBetter, type SmoothEvent } from "../vr/smoothPlayer";
import { TimeStretch } from "../vr/timeStretch";

describe("smooth VR playback", () => {
  let native: { pause: ReturnType<typeof vi.fn>; play: ReturnType<typeof vi.fn> };
  beforeEach(() => {
    vi.useFakeTimers();
    native = {
      pause: vi.spyOn(HTMLMediaElement.prototype, "pause").mockImplementation(() => {}),
      play: vi.spyOn(HTMLMediaElement.prototype, "play").mockResolvedValue(undefined),
    } as never;
  });
  afterEach(() => {
    vi.useRealTimers();
    vi.restoreAllMocks();
  });

  const player = () => ({
    currentTime: 12,
    paused: false,
    seeking: false,
    ended: false,
    rate: 1.5,
    framesShown: 7,
    play: vi.fn(),
    pause: vi.fn(),
    seek: vi.fn(),
    setRate: vi.fn(),
    setVolume: vi.fn(),
    onEvent: (_type: SmoothEvent) => {},
  });

  it("makes the page's element answer for the player and pass on what is asked of it", async () => {
    const video = document.createElement("video");
    const smooth = player();
    const heard = vi.fn();
    video.addEventListener("seeked", heard);
    standInFor(video, smooth);

    expect(native.pause).toHaveBeenCalledOnce();
    expect([video.currentTime, video.paused, video.playbackRate]).toEqual([12, false, 1.5]);
    // A clock that runs without new pictures would make the page switch to a converted stream.
    expect(video.getVideoPlaybackQuality().totalVideoFrames).toBe(7);
    video.currentTime = 40;
    video.playbackRate = 2;
    video.pause();
    await video.play();
    expect(smooth.seek).toHaveBeenCalledWith(40);
    expect(smooth.setRate).toHaveBeenCalledWith(2);
    expect(smooth.pause).toHaveBeenCalledOnce();
    expect(smooth.play).toHaveBeenCalledOnce();
    expect(native.play).not.toHaveBeenCalled();
    smooth.onEvent("seeked");
    expect(heard).toHaveBeenCalledOnce();
    video.muted = true;
    video.dispatchEvent(new Event("volumechange"));
    expect(smooth.setVolume).toHaveBeenLastCalledWith(0);
  });

  it("gives the element back where the player was", () => {
    const video = document.createElement("video");
    const giveBack = standInFor(video, player());
    giveBack(true);
    expect(Object.hasOwn(video, "currentTime")).toBe(false);
    expect(video.currentTime).toBe(12);
    expect(video.playbackRate).toBe(1.5);
    expect(native.play).toHaveBeenCalledOnce();
  });

  it("goes to the nearer of two far key frames, but never against the direction asked for", () => {
    expect(nextKeyIsBetter(0, 12, 10, 40)).toBe(false);
    expect(nextKeyIsBetter(0, 35, 10, 40)).toBe(true);
    expect(nextKeyIsBetter(11, 21, 10, 40)).toBe(true); // a step forward would land behind the start
    expect(nextKeyIsBetter(45, 38, 10, 40)).toBe(true);
    expect(nextKeyIsBetter(39, 29, 10, 40)).toBe(false);
  });

  it("changes the speed of sound and keeps its pitch", () => {
    const sampleRate = 48000;
    const seconds = 2;
    const tone = Float32Array.from({ length: seconds * sampleRate }, (_, i) =>
      Math.sin((2 * Math.PI * 440 * i) / sampleRate),
    );
    for (const rate of [0.5, 1.5, 2]) {
      const stretch = new TimeStretch(rate, 1, sampleRate);
      const parts: Float32Array[] = [];
      for (let at = 0; at < tone.length; at += 4800) parts.push(stretch.push([tone.subarray(at, at + 4800)])[0]!);
      const out = parts.flatMap((part) => [...part]);
      expect(out.length / sampleRate).toBeGreaterThan(seconds / rate - 0.15);
      expect(out.length / sampleRate).toBeLessThanOrEqual(seconds / rate + 0.01);
      let crossings = 0;
      for (let i = 1; i < out.length; i++) if (out[i - 1]! < 0 && out[i]! >= 0) crossings++;
      expect(crossings / (out.length / sampleRate)).toBeCloseTo(440, -1);
      expect(Math.max(...out.slice(2000, 20000))).toBeGreaterThan(0.95);
    }
  });
});
