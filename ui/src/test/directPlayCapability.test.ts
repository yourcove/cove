import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
  decideInitialPlayback,
  needsCodecProbe,
  probeContentType,
  probeVideoCodecDecoding,
  probeVideoStreamDecoding,
  videoCodecProbe,
  type CodecProbeEnvironment,
} from "../utils/directPlayCapability";

describe("videoCodecProbe", () => {
  it.each([
    ["h264", 'video/mp4; codecs="avc1.42E01E"'],
    [" H264 ", 'video/mp4; codecs="avc1.42E01E"'],
    ["hevc", 'video/mp4; codecs="hvc1.1.6.L93.B0"'],
    ["av1", 'video/mp4; codecs="av01.0.04M.08"'],
    ["vp8", 'video/webm; codecs="vp8"'],
    ["vp9", 'video/webm; codecs="vp09.00.10.08"'],
    ["mpeg4", 'video/mp4; codecs="mp4v.20.9"'],
    ["mpeg2video", 'video/mp4; codecs="mp4v.61"'],
    ["mjpeg", 'video/mp4; codecs="mp4v.6C"'],
    ["prores", 'video/quicktime; codecs="apcn"'],
    ["theora", 'video/ogg; codecs="theora"'],
  ])("maps %s to %s", (codec, contentType) => {
    const probe = videoCodecProbe(codec);
    expect(probe).toBeDefined();
    expect(probeContentType(probe!)).toBe(contentType);
  });

  it.each(["wmv3", "vc1", "msmpeg4v3", "flv1", "dnxhd", "", undefined])("has no probe for %s", (codec) => {
    expect(videoCodecProbe(codec)).toBeUndefined();
  });
});

describe("decideInitialPlayback", () => {
  const base = { format: "mp4", videoCodec: "h264", audioCodec: "aac", nativeHls: false } as const;

  it("plays a supported codec Direct, watched for a frozen picture", () => {
    expect(decideInitialPlayback({ ...base, videoCodecVerdict: "supported" })).toEqual({
      start: "direct",
      watchdog: true,
    });
  });

  it("transcodes a codec the browser cannot decode, which would otherwise fail silently", () => {
    expect(decideInitialPlayback({ ...base, videoCodec: "prores", videoCodecVerdict: "unsupported" })).toEqual({
      start: "transcode",
      reason: "video codec",
      failsSilently: true,
    });
  });

  it("keeps Direct with the watchdog when the answer is unknown", () => {
    expect(decideInitialPlayback({ ...base, videoCodec: "dnxhd", videoCodecVerdict: "unknown" })).toEqual({
      start: "direct",
      watchdog: true,
    });
  });

  it("does not watch a file without a known video stream", () => {
    expect(decideInitialPlayback({ ...base, videoCodec: undefined, videoCodecVerdict: "unknown" })).toEqual({
      start: "direct",
      watchdog: false,
    });
  });

  it("keeps the format rule ahead of any codec answer", () => {
    expect(decideInitialPlayback({ ...base, format: " AVI ", videoCodecVerdict: "supported" })).toEqual({
      start: "transcode",
      reason: "video format",
      failsSilently: false,
    });
  });

  it("transcodes incompatible audio even when the video decodes", () => {
    expect(decideInitialPlayback({ ...base, audioCodec: "eac3", videoCodecVerdict: "supported" })).toEqual({
      start: "transcode",
      reason: "audio codec",
      failsSilently: true,
    });
  });

  it("plays HEVC directly on WebKit only on a definite yes, and keeps it watched", () => {
    const hevc = { ...base, videoCodec: "hevc", nativeHls: true } as const;
    expect(decideInitialPlayback({ ...hevc, videoCodecVerdict: "supported" })).toEqual({
      start: "direct",
      watchdog: true,
    });
    for (const videoCodecVerdict of ["unsupported", "unknown"] as const) {
      expect(decideInitialPlayback({ ...hevc, videoCodecVerdict })).toEqual({
        start: "transcode",
        reason: "video codec",
        failsSilently: true,
      });
    }
  });

  it("keeps HEVC on Direct elsewhere when the browser gives no answer", () => {
    expect(decideInitialPlayback({ ...base, videoCodec: "hevc", videoCodecVerdict: "unknown" })).toEqual({
      start: "direct",
      watchdog: true,
    });
  });
});

describe("needsCodecProbe", () => {
  it("probes a mapped codec with no static transcode reason", () => {
    expect(needsCodecProbe("mov", "prores", "aac")).toBe(true);
    expect(needsCodecProbe("mp4", "hevc", "aac")).toBe(true);
  });

  it("skips the probe when the file already goes to the transcode or has no mapped codec", () => {
    expect(needsCodecProbe("avi", "h264", "aac")).toBe(false);
    expect(needsCodecProbe("mp4", "hevc", "eac3")).toBe(false);
    expect(needsCodecProbe("mkv", "vc1", "aac")).toBe(false);
  });
});

describe("probeVideoCodecDecoding", () => {
  const capabilities = (result: Promise<{ supported: boolean }>) => {
    const decodingInfo = vi.fn(() => result);
    return { decodingInfo, environment: { mediaCapabilities: { decodingInfo } } as unknown as CodecProbeEnvironment };
  };

  it("asks Media Capabilities about a file with the mapped content type", async () => {
    const { decodingInfo, environment } = capabilities(Promise.resolve({ supported: true }));
    await expect(probeVideoCodecDecoding("hevc", environment)).resolves.toBe("supported");
    expect(decodingInfo).toHaveBeenCalledWith({
      type: "file",
      video: {
        contentType: 'video/mp4; codecs="hvc1.1.6.L93.B0"',
        width: 1920,
        height: 1080,
        bitrate: 5_000_000,
        framerate: 30,
      },
    });
  });

  it("reports a codec Media Capabilities cannot decode as unsupported", async () => {
    const { environment } = capabilities(Promise.resolve({ supported: false }));
    await expect(probeVideoCodecDecoding("prores", environment)).resolves.toBe("unsupported");
  });

  it("falls back to canPlayType when Media Capabilities rejects the query", async () => {
    const { environment } = capabilities(Promise.reject(new TypeError("bad config")));
    environment.canPlayType = (type) => (type === "video/mp4" ? "maybe" : "");
    await expect(probeVideoCodecDecoding("mpeg4", environment)).resolves.toBe("unsupported");
  });

  it("reads canPlayType: probably is supported, maybe is unknown, empty is unsupported", async () => {
    const answer = (codecAnswer: string): CodecProbeEnvironment => ({
      canPlayType: (type) => (type.includes("codecs") ? codecAnswer : "maybe"),
    });
    await expect(probeVideoCodecDecoding("h264", answer("probably"))).resolves.toBe("supported");
    await expect(probeVideoCodecDecoding("h264", answer("maybe"))).resolves.toBe("unknown");
    await expect(probeVideoCodecDecoding("h264", answer(""))).resolves.toBe("unsupported");
  });

  it("gives no answer when canPlayType does not claim even the bare container", async () => {
    await expect(probeVideoCodecDecoding("h264", { canPlayType: () => "" })).resolves.toBe("unknown");
  });

  it("gives no answer for an unmapped codec or with no browser APIs", async () => {
    const { decodingInfo, environment } = capabilities(Promise.resolve({ supported: false }));
    await expect(probeVideoCodecDecoding("vc1", environment)).resolves.toBe("unknown");
    expect(decodingInfo).not.toHaveBeenCalled();
    await expect(probeVideoCodecDecoding("h264", {})).resolves.toBe("unknown");
  });
});

describe("probeVideoStreamDecoding", () => {
  const decodingInfo = vi.fn();

  beforeEach(() => {
    decodingInfo.mockReset().mockResolvedValue({ supported: true, smooth: true, powerEfficient: true });
    Object.defineProperty(navigator, "mediaCapabilities", { configurable: true, value: { decodingInfo } });
  });

  afterEach(() => {
    delete (navigator as unknown as Record<string, unknown>).mediaCapabilities;
  });

  const source = (videoCodecTag: string, format = "mp4") => ({
    format,
    width: 3840,
    height: 2160,
    probe: { probeVersion: 2, videoCodecTag, videoProfile: "Main 10", videoLevel: 153 },
  });
  const askedAbout = (contentType: string) =>
    expect(decodingInfo).toHaveBeenCalledWith(
      expect.objectContaining({ video: expect.objectContaining({ contentType }) }),
    );

  it("asks WebKit about the profile and level of an hvc1 file", async () => {
    await expect(probeVideoStreamDecoding("hevc", source("hvc1"), true)).resolves.toBe("supported");
    askedAbout('video/mp4; codecs="hvc1.2.4.L153.B0"');
  });

  it("rejects files WebKit would play broken without asking, although it claims HEVC support", async () => {
    await expect(probeVideoStreamDecoding("hevc", source("hev1"), true)).resolves.toBe("unsupported");
    await expect(probeVideoStreamDecoding("hevc", source("hvc1", "mkv"), true)).resolves.toBe("unsupported");
    await expect(probeVideoStreamDecoding("hevc", { format: "mp4" }, true)).resolves.toBe("unsupported");
    expect(decodingInfo).not.toHaveBeenCalled();
  });

  it("asks other browsers, and WebKit for other codecs, about the codec alone", async () => {
    await expect(probeVideoStreamDecoding("hevc", source("hev1"), false)).resolves.toBe("supported");
    askedAbout('video/mp4; codecs="hvc1.1.6.L93.B0"');
    await expect(probeVideoStreamDecoding("h264", source("avc1"), true)).resolves.toBe("supported");
    askedAbout('video/mp4; codecs="avc1.42E01E"');
  });
});
