import type { VideoFileProbe } from "../api/types";

/** What the player knows about a video file when deciding whether WebKit can play its HEVC stream directly. */
export interface HevcSourceDetails {
  format?: string;
  width?: number;
  height?: number;
  frameRate?: number;
  bitRate?: number;
  probe?: VideoFileProbe | null;
}

// Containers WebKit plays HEVC from. It does not demux Matroska or MPEG-TS files at all.
const HEVC_DIRECT_CONTAINERS = new Set(["mp4", "m4v", "mov", "quicktime"]);

// The scanner probe version that started recording codec tags.
const TAG_PROBE_VERSION = 2;

// A decoder query that never settles would leave the player without a source.
const DECODING_INFO_TIMEOUT_MS = 2000;

// RFC 6381 profile fields for the HEVC profiles ffprobe names: general_profile_idc and the
// general_profile_compatibility_flags written in reverse bit order, as browsers expect them. Range-extension
// profiles are left out: one profile number covers 4:2:2, 4:4:4 and 12-bit streams a device may not decode.
const HEVC_PROFILES: Record<string, { idc: number; compatibility: string }> = {
  main: { idc: 1, compatibility: "6" },
  "main 10": { idc: 2, compatibility: "4" },
  "main still picture": { idc: 3, compatibility: "8" },
};

/** Whether WebKit can open this container at all when it holds HEVC. An unknown format is given the benefit. */
export function isHevcDirectContainer(format: string | undefined): boolean {
  const normalized = format?.trim().toLowerCase();
  return !normalized || HEVC_DIRECT_CONTAINERS.has(normalized);
}

/**
 * The `codecs` parameter WebKit needs to judge an HEVC stream's profile and level, or null when the scanner did
 * not record what it takes. Only `hvc1` streams get one: WebKit does not play `hev1`-tagged HEVC from MP4, and a
 * file without a recorded tag cannot be shown to be `hvc1`.
 */
export function hevcCodecString(probe: VideoFileProbe | null | undefined): string | null {
  if (probe?.videoCodecTag !== "hvc1" || probe.videoLevel == null || probe.videoLevel <= 0) return null;
  const profile = HEVC_PROFILES[probe.videoProfile?.trim().toLowerCase() ?? ""];
  if (!profile) return null;
  // Main tier is assumed; ffprobe does not report the tier, and High-tier consumer files are rare.
  return `hvc1.${profile.idc}.${profile.compatibility}.L${probe.videoLevel}.B0`;
}

/** Why the check reached its answer, so the File Info tab can show what this device decided. */
export type HevcDirectPlayAssessment =
  | { playable: false; reason: "container" }
  | { playable: false; reason: "tag"; codecTag: string | null; probed: boolean }
  | { playable: false; reason: "profile-or-level" }
  | {
      playable: boolean;
      reason: "decoder";
      codec: string;
      supported: boolean;
      smooth: boolean;
      powerEfficient: boolean;
    }
  | { playable: false; reason: "decoder-timeout"; codec: string }
  | { playable: boolean; reason: "can-play-type"; codec: string; answer: string };

/**
 * Whether this WebKit browser should be able to play the file's HEVC video stream directly, and why. WebKit
 * accepts HEVC in general but fails on `hev1`-tagged files without raising an error, so only `hvc1` files in a
 * container WebKit opens are considered, and the device's own decoder report for the file's exact profile and level
 * decides. On an iPhone 16 Pro that report accepts even an 8K60 level 6.1 stream, so in practice the check
 * separates out `hev1` files, files the scanner has not described yet and unsupported containers, which keep the
 * transcode those files always got.
 */
export async function assessHevcDirectPlay(source: HevcSourceDetails): Promise<HevcDirectPlayAssessment> {
  if (!isHevcDirectContainer(source.format)) return { playable: false, reason: "container" };
  if (source.probe?.videoCodecTag !== "hvc1") {
    return {
      playable: false,
      reason: "tag",
      codecTag: source.probe?.videoCodecTag ?? null,
      probed: (source.probe?.probeVersion ?? 0) >= TAG_PROBE_VERSION,
    };
  }
  const codec = hevcCodecString(source.probe);
  if (!codec) return { playable: false, reason: "profile-or-level" };
  const contentType = `video/mp4; codecs="${codec}"`;

  const width = source.width ?? 0;
  const height = source.height ?? 0;
  const mediaCapabilities = typeof navigator === "undefined" ? undefined : navigator.mediaCapabilities;
  if (mediaCapabilities?.decodingInfo && width > 0 && height > 0) {
    let timer: ReturnType<typeof setTimeout> | undefined;
    try {
      const info = await Promise.race([
        mediaCapabilities.decodingInfo({
          type: "file",
          video: {
            contentType,
            width,
            height,
            bitrate: source.probe?.videoBitRate ?? (source.bitRate && source.bitRate > 0 ? source.bitRate : 1_000_000),
            framerate: source.frameRate && source.frameRate > 0 ? source.frameRate : 30,
          },
        }),
        new Promise<null>((resolve) => {
          timer = setTimeout(() => resolve(null), DECODING_INFO_TIMEOUT_MS);
        }),
      ]);
      if (info == null) return { playable: false, reason: "decoder-timeout", codec };
      // Only "supported" decides. iOS Safari reports HEVC as not smooth even for a 1080p level 4.0 stream it plays
      // well, so "smooth" cannot separate playable files from ones beyond the device.
      return {
        playable: info.supported,
        reason: "decoder",
        codec,
        supported: info.supported,
        smooth: info.smooth,
        powerEfficient: info.powerEfficient,
      };
    } catch {
      // Fall through to canPlayType, which judges the codec string alone.
    } finally {
      clearTimeout(timer);
    }
  }

  let answer = "";
  try {
    answer = typeof document === "undefined" ? "" : document.createElement("video").canPlayType(contentType);
  } catch {
    answer = "";
  }
  return { playable: answer === "probably", reason: "can-play-type", codec, answer };
}

/** A short explanation of an assessment, such as "Transcoded: tagged hev1; only hvc1-tagged files play directly". */
export function describeHevcDirectPlay(assessment: HevcDirectPlayAssessment, format?: string): string {
  switch (assessment.reason) {
    case "container":
      return `Transcoded: Safari cannot open ${format ?? "this"} files`;
    case "tag":
      return assessment.codecTag
        ? `Transcoded: tagged ${assessment.codecTag}; only hvc1-tagged files play directly`
        : assessment.probed
          ? "Transcoded: the file has no codec tag; only hvc1-tagged files play directly"
          : "Transcoded: the codec tag has not been recorded yet (scan the library)";
    case "profile-or-level":
      return "Transcoded: the level is unknown, or Cove does not check this HEVC profile";
    case "decoder-timeout":
      return `Transcoded: the decoder did not answer for ${assessment.codec}`;
    case "can-play-type":
      return `${assessment.playable ? "Direct" : "Transcoded"}: the browser answers "${assessment.answer || "no"}" for ${assessment.codec}`;
    case "decoder": {
      const answer = [
        assessment.supported ? "supported" : "not supported",
        assessment.smooth ? "smooth" : "not smooth",
        assessment.powerEfficient ? "power efficient" : "not power efficient",
      ].join(", ");
      return `${assessment.playable ? "Direct" : "Transcoded"}: the decoder reports ${answer} for ${assessment.codec}`;
    }
  }
}
