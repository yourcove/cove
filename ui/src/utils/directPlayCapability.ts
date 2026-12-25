// Decides whether the player starts a file on Direct (the original bytes) or on a server transcode.
//
// A browser that cannot demux a container rejects the source and the player falls back on error. A
// browser that demuxes the container but cannot decode the video track raises no error at all: it
// drops the track and plays the audio over a frozen poster or a black frame. So before choosing Direct
// the player asks the browser whether it can decode the file's video codec, and the frozen-video
// watchdog (frozenVideoWatchdog.ts) catches what that answer misses.

import { assessHevcDirectPlay, type HevcSourceDetails } from "./hevcDirectPlay";

/** The browser's answer about decoding a codec. `unknown` keeps Direct, guarded by the watchdog. */
export type CodecDecodeVerdict = "supported" | "unsupported" | "unknown";

export type TranscodeReason = "video format" | "video codec" | "audio codec";

export type InitialPlaybackDecision =
  | { start: "direct"; watchdog: boolean }
  | {
      start: "transcode";
      reason: TranscodeReason;
      /**
       * True when Direct would fail without raising a media error (silent audio, or audio over a frozen
       * picture), so nothing would recover it. Such a file is transcoded at the source resolution even
       * when the transcode ladder could not be looked up.
       */
      failsSilently: boolean;
    };

// Audio codecs that browsers generally cannot decode in a direct <video> playback. Files with these
// codecs play with video but NO audio in Direct mode, and because playback does not error the
// onError->transcode fallback never fires.
const INCOMPATIBLE_AUDIO_CODECS = new Set(["ac3", "eac3", "ec-3", "dts", "dts-hd", "truehd", "mlp"]);
const TRANSCODE_PREFERRED_VIDEO_FORMATS = new Set(["wmv", "asf", "avi"]);

// Safari/WebKit decodes HEVC tagged `hvc1` but not `hev1`, and answers "supported" for HEVC either way.
// So on native-HLS (WebKit) browsers a question about the codec alone is not enough: the stream details
// the scanner recorded decide, and HEVC starts on Direct only when they earn a definite yes.
const HEVC_VIDEO_CODECS = new Set(["hevc", "h265"]);

/** A container and RFC 6381 codecs string that ask a browser about one video codec. */
export interface CodecProbe {
  /** The MIME type without parameters, e.g. `video/mp4`. */
  container: string;
  /** The codecs parameter, e.g. `avc1.42E01E`. */
  codecs: string;
}

// Probes ask about the codec, not the file's container: the container is judged by the format rules
// and by the browser rejecting the source, which does raise an error. Each codec is asked about in the
// container browsers associate with it, at a common baseline profile, so a "no" means the browser
// cannot decode the codec at all rather than that it dislikes one profile. Codecs missing from this map
// (wmv3, vc1, msmpeg4, flv1, dnxhd, ...) get no probe and stay on Direct behind the watchdog.
const VIDEO_CODEC_PROBES: Record<string, CodecProbe> = {
  h264: { container: "video/mp4", codecs: "avc1.42E01E" },
  avc: { container: "video/mp4", codecs: "avc1.42E01E" },
  hevc: { container: "video/mp4", codecs: "hvc1.1.6.L93.B0" },
  h265: { container: "video/mp4", codecs: "hvc1.1.6.L93.B0" },
  av1: { container: "video/mp4", codecs: "av01.0.04M.08" },
  vp8: { container: "video/webm", codecs: "vp8" },
  vp9: { container: "video/webm", codecs: "vp09.00.10.08" },
  // MPEG-4 Part 2 Simple Profile, signalled by its MP4 object type (0x20).
  mpeg4: { container: "video/mp4", codecs: "mp4v.20.9" },
  // MPEG-2 Main Profile (0x61) and MPEG-1 (0x6B) visual object types.
  mpeg2video: { container: "video/mp4", codecs: "mp4v.61" },
  mpeg1video: { container: "video/mp4", codecs: "mp4v.6B" },
  // JPEG visual object type; Motion JPEG appears in QuickTime and AVI files.
  mjpeg: { container: "video/mp4", codecs: "mp4v.6C" },
  // ProRes 422 sample entry. Only QuickTime carries ProRes, and only WebKit on Apple hardware decodes it.
  prores: { container: "video/quicktime", codecs: "apcn" },
  theora: { container: "video/ogg", codecs: "theora" },
};

function normalize(value: string | undefined) {
  const normalized = value?.trim().toLowerCase();
  return normalized ? normalized : undefined;
}

/** The probe for a probed (ffprobe `codec_name`) video codec, or undefined when it is not mapped. */
export function videoCodecProbe(videoCodec: string | undefined): CodecProbe | undefined {
  const normalized = normalize(videoCodec);
  return normalized ? VIDEO_CODEC_PROBES[normalized] : undefined;
}

/** The content type a probe asks about, e.g. `video/mp4; codecs="avc1.42E01E"`. */
export function probeContentType(probe: CodecProbe) {
  return `${probe.container}; codecs="${probe.codecs}"`;
}

export function prefersTranscodedVideoFormat(format: string | undefined) {
  const normalized = normalize(format);
  return normalized ? TRANSCODE_PREFERRED_VIDEO_FORMATS.has(normalized) : false;
}

/** Whether the file is HEVC on a WebKit browser, where only its own stream details can allow Direct. */
export function needsHevcStreamCheck(videoCodec: string | undefined, nativeHls: boolean) {
  const normalized = normalize(videoCodec);
  return nativeHls && normalized ? HEVC_VIDEO_CODECS.has(normalized) : false;
}

export function isBrowserCompatibleAudio(audioCodec: string | undefined) {
  const normalized = normalize(audioCodec);
  // Unknown codec: assume compatible and let the error fallback handle real failures.
  return normalized ? !INCOMPATIBLE_AUDIO_CODECS.has(normalized) : true;
}

/** Whether the file's own metadata forces the transcode, before the browser is asked anything. */
export function staticTranscodeReason(
  format: string | undefined,
  audioCodec: string | undefined,
): TranscodeReason | null {
  if (prefersTranscodedVideoFormat(format)) return "video format";
  if (!isBrowserCompatibleAudio(audioCodec)) return "audio codec";
  return null;
}

/** Whether choosing a start source waits for the browser's answer about the video codec. */
export function needsCodecProbe(
  format: string | undefined,
  videoCodec: string | undefined,
  audioCodec: string | undefined,
) {
  return staticTranscodeReason(format, audioCodec) === null && videoCodecProbe(videoCodec) != null;
}

/**
 * Picks the source a file starts on. `videoCodecVerdict` is the browser's answer for the video codec;
 * leave it `unknown` when there was none. Only a definite `unsupported` moves a file off Direct, so
 * H.264, VP9 and AV1 files that play today are never pushed onto a transcode by a vague answer. HEVC on
 * WebKit is the exception: only a definite `supported` starts it on Direct.
 */
export function decideInitialPlayback({
  format,
  videoCodec,
  audioCodec,
  nativeHls,
  videoCodecVerdict,
}: {
  format?: string;
  videoCodec?: string;
  audioCodec?: string;
  nativeHls: boolean;
  videoCodecVerdict: CodecDecodeVerdict;
}): InitialPlaybackDecision {
  const staticReason = staticTranscodeReason(format, audioCodec);
  if (staticReason) {
    return { start: "transcode", reason: staticReason, failsSilently: staticReason === "audio codec" };
  }
  const needsDefiniteYes = needsHevcStreamCheck(videoCodec, nativeHls);
  if (videoCodecVerdict === "unsupported" || (needsDefiniteYes && videoCodecVerdict !== "supported")) {
    return { start: "transcode", reason: "video codec", failsSilently: true };
  }
  // Without a known video stream there is no picture to watch for (an audio file, or old metadata).
  return { start: "direct", watchdog: normalize(videoCodec) != null };
}

export interface CodecProbeEnvironment {
  mediaCapabilities?: Pick<MediaCapabilities, "decodingInfo">;
  canPlayType?: (type: string) => CanPlayTypeResult | string;
}

function defaultProbeEnvironment(): CodecProbeEnvironment {
  const environment: CodecProbeEnvironment = {};
  if (typeof navigator !== "undefined" && typeof navigator.mediaCapabilities?.decodingInfo === "function") {
    environment.mediaCapabilities = navigator.mediaCapabilities;
  }
  if (typeof document !== "undefined") {
    try {
      const probe = document.createElement("video");
      if (typeof probe.canPlayType === "function") environment.canPlayType = (type) => probe.canPlayType(type);
    } catch {
      // No media element support: the answer stays unknown.
    }
  }
  return environment;
}

// A representative configuration: the answer is about the codec, and the file's real dimensions and
// bitrate are not known to the player. Software decoders handle any size these codecs allow.
const PROBE_VIDEO_CONFIGURATION = { width: 1920, height: 1080, bitrate: 5_000_000, framerate: 30 };

function canPlayTypeVerdict(probe: CodecProbe, canPlayType: CodecProbeEnvironment["canPlayType"]): CodecDecodeVerdict {
  if (!canPlayType) return "unknown";
  try {
    // A browser that does not even claim the bare container (or a test DOM that answers "" to
    // everything) says nothing about the codec.
    if (canPlayType(probe.container) === "") return "unknown";
    const answer = canPlayType(probeContentType(probe));
    if (answer === "") return "unsupported";
    // "maybe" with a codecs parameter means the browser does not know the codec string.
    return answer === "probably" ? "supported" : "unknown";
  } catch {
    return "unknown";
  }
}

/**
 * Asks the browser whether it can decode a video codec, preferring Media Capabilities and falling back
 * to `canPlayType`. Resolves `unknown` when the codec has no mapping or the browser gives no clear answer.
 */
export async function probeVideoCodecDecoding(
  videoCodec: string | undefined,
  environment: CodecProbeEnvironment = defaultProbeEnvironment(),
): Promise<CodecDecodeVerdict> {
  const probe = videoCodecProbe(videoCodec);
  if (!probe) return "unknown";
  if (environment.mediaCapabilities) {
    try {
      const info = await environment.mediaCapabilities.decodingInfo({
        type: "file",
        video: { contentType: probeContentType(probe), ...PROBE_VIDEO_CONFIGURATION },
      });
      return info.supported ? "supported" : "unsupported";
    } catch {
      // Rejected configuration (an older engine, say): fall through to canPlayType.
    }
  }
  return canPlayTypeVerdict(probe, environment.canPlayType);
}

/**
 * Asks the browser whether it can decode this file's video stream. HEVC on WebKit is judged by the file's
 * codec tag, profile, level and container (see hevcDirectPlay.ts); every other case by the codec alone.
 */
export async function probeVideoStreamDecoding(
  videoCodec: string | undefined,
  source: HevcSourceDetails,
  nativeHls: boolean,
): Promise<CodecDecodeVerdict> {
  if (!needsHevcStreamCheck(videoCodec, nativeHls)) return probeVideoCodecDecoding(videoCodec);
  return (await assessHevcDirectPlay(source)).playable ? "supported" : "unsupported";
}
