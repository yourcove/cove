import { afterEach, describe, expect, it, vi } from "vitest";
import {
  assessHevcDirectPlay,
  describeHevcDirectPlay,
  hevcCodecString,
  type HevcSourceDetails,
} from "../utils/hevcDirectPlay";
import type { VideoFileProbe } from "../api/types";

const probe = (overrides: Partial<VideoFileProbe>): VideoFileProbe => ({
  probeVersion: 2,
  videoCodecTag: "hvc1",
  videoProfile: "Main",
  videoLevel: 120,
  ...overrides,
});

const canPlayHevcDirectly = async (source: HevcSourceDetails) => (await assessHevcDirectPlay(source)).playable;

describe("hevcCodecString", () => {
  it.each([
    [probe({}), "hvc1.1.6.L120.B0"],
    [probe({ videoProfile: "Main 10", videoLevel: 153 }), "hvc1.2.4.L153.B0"],
    [probe({ videoLevel: 183 }), "hvc1.1.6.L183.B0"],
    [probe({ videoCodecTag: "hev1" }), null],
    [probe({ videoCodecTag: null }), null],
    [probe({ videoLevel: null }), null],
    [probe({ videoProfile: "SCC" }), null],
    [probe({ videoProfile: "Rext" }), null],
    [probe({ videoProfile: "Main Still Picture" }), "hvc1.3.8.L120.B0"],
    [null, null],
  ])("builds the codec string WebKit judges for %o", (input, expected) => {
    expect(hevcCodecString(input)).toBe(expected);
  });
});

describe("assessHevcDirectPlay verdicts", () => {
  afterEach(() => {
    delete (navigator as unknown as Record<string, unknown>).mediaCapabilities;
    vi.restoreAllMocks();
  });

  it("asks the decoder about the file's codec string, size, rate and stream bit rate", async () => {
    const decodingInfo = vi.fn().mockResolvedValue({ supported: false });
    Object.defineProperty(navigator, "mediaCapabilities", { configurable: true, value: { decodingInfo } });

    const playable = await canPlayHevcDirectly({
      format: "mp4",
      width: 7680,
      height: 3840,
      frameRate: 60,
      bitRate: 60_400_000,
      probe: probe({ videoLevel: 183, videoBitRate: 60_000_000 }),
    });

    expect(playable).toBe(false);
    expect(decodingInfo).toHaveBeenCalledWith({
      type: "file",
      video: {
        contentType: 'video/mp4; codecs="hvc1.1.6.L183.B0"',
        width: 7680,
        height: 3840,
        bitrate: 60_000_000,
        framerate: 60,
      },
    });
  });

  it("plays a stream the decoder supports even when it is not reported as smooth", async () => {
    // What an iPhone 16 Pro answered for a 1080p level 4.0 file it plays well.
    const decodingInfo = vi.fn().mockResolvedValue({ supported: true, smooth: false, powerEfficient: true });
    Object.defineProperty(navigator, "mediaCapabilities", { configurable: true, value: { decodingInfo } });

    await expect(
      canPlayHevcDirectly({
        format: "mp4",
        width: 1920,
        height: 1080,
        frameRate: 29.97,
        probe: probe({ videoLevel: 120 }),
      }),
    ).resolves.toBe(true);
  });

  it("gives up on a decoder query that never answers", async () => {
    vi.useFakeTimers();
    try {
      Object.defineProperty(navigator, "mediaCapabilities", {
        configurable: true,
        value: { decodingInfo: () => new Promise(() => {}) },
      });

      const playable = canPlayHevcDirectly({ format: "mp4", width: 1920, height: 1080, probe: probe({}) });
      await vi.advanceTimersByTimeAsync(2000);

      await expect(playable).resolves.toBe(false);
    } finally {
      vi.useRealTimers();
    }
  });

  it("falls back to canPlayType when the decoder query is unavailable", async () => {
    const canPlayType = vi.spyOn(HTMLMediaElement.prototype, "canPlayType").mockReturnValue("probably");

    await expect(canPlayHevcDirectly({ format: "mov", width: 1920, height: 1080, probe: probe({}) })).resolves.toBe(
      true,
    );
    expect(canPlayType).toHaveBeenCalledWith('video/mp4; codecs="hvc1.1.6.L120.B0"');
  });

  it("does not take a vague canPlayType answer as a yes", async () => {
    vi.spyOn(HTMLMediaElement.prototype, "canPlayType").mockReturnValue("maybe");

    await expect(canPlayHevcDirectly({ format: "mp4", width: 1920, height: 1080, probe: probe({}) })).resolves.toBe(
      false,
    );
  });

  it("falls back to canPlayType when the decoder query throws", async () => {
    Object.defineProperty(navigator, "mediaCapabilities", {
      configurable: true,
      value: { decodingInfo: vi.fn().mockRejectedValue(new TypeError("unsupported configuration")) },
    });
    vi.spyOn(HTMLMediaElement.prototype, "canPlayType").mockReturnValue("");

    await expect(canPlayHevcDirectly({ format: "mp4", width: 1920, height: 1080, probe: probe({}) })).resolves.toBe(
      false,
    );
  });

  it("does not play HEVC directly from containers WebKit cannot open", async () => {
    const decodingInfo = vi.fn().mockResolvedValue({ supported: true });
    Object.defineProperty(navigator, "mediaCapabilities", { configurable: true, value: { decodingInfo } });

    await expect(
      canPlayHevcDirectly({ format: "matroska", width: 1920, height: 1080, probe: probe({}) }),
    ).resolves.toBe(false);
    expect(decodingInfo).not.toHaveBeenCalled();
  });

  it("keeps the transcode for a file the scanner has not described", async () => {
    const decodingInfo = vi.fn().mockResolvedValue({ supported: true });
    Object.defineProperty(navigator, "mediaCapabilities", { configurable: true, value: { decodingInfo } });

    await expect(canPlayHevcDirectly({ format: "mp4", width: 1920, height: 1080, probe: null })).resolves.toBe(false);
    await expect(
      canPlayHevcDirectly({ format: "mp4", width: 1920, height: 1080, probe: { probeVersion: 0 } }),
    ).resolves.toBe(false);
  });
});

describe("assessHevcDirectPlay", () => {
  afterEach(() => {
    delete (navigator as unknown as Record<string, unknown>).mediaCapabilities;
    vi.restoreAllMocks();
  });

  it("reports the decoder's full answer", async () => {
    Object.defineProperty(navigator, "mediaCapabilities", {
      configurable: true,
      value: { decodingInfo: vi.fn().mockResolvedValue({ supported: true, smooth: false, powerEfficient: true }) },
    });

    const assessment = await assessHevcDirectPlay({
      format: "mp4",
      width: 5568,
      height: 3132,
      frameRate: 59.94,
      probe: probe({ videoLevel: 180 }),
    });

    expect(assessment).toEqual({
      playable: true,
      reason: "decoder",
      codec: "hvc1.1.6.L180.B0",
      supported: true,
      smooth: false,
      powerEfficient: true,
    });
    expect(describeHevcDirectPlay(assessment)).toBe(
      "Direct: the decoder reports supported, not smooth, power efficient for hvc1.1.6.L180.B0",
    );
  });

  it.each([
    [{ format: "mkv", probe: probe({}) }, "Transcoded: Safari cannot open mkv files"],
    [
      { format: "mp4", probe: probe({ videoCodecTag: "hev1" }) },
      "Transcoded: tagged hev1; only hvc1-tagged files play directly",
    ],
    [
      { format: "mp4", probe: { probeVersion: 0 } },
      "Transcoded: the codec tag has not been recorded yet (scan the library)",
    ],
    [
      { format: "mp4", probe: probe({ videoCodecTag: null }) },
      "Transcoded: the file has no codec tag; only hvc1-tagged files play directly",
    ],
    [
      { format: "mp4", probe: probe({ videoProfile: "Rext" }) },
      "Transcoded: the level is unknown, or Cove does not check this HEVC profile",
    ],
  ])("explains why %o is transcoded", async (source, expected) => {
    const assessment = await assessHevcDirectPlay({ width: 1920, height: 1080, ...source });

    expect(assessment.playable).toBe(false);
    expect(describeHevcDirectPlay(assessment, source.format)).toBe(expected);
  });
});
