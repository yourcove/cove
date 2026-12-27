import type { VideoFileAudioTrack, VideoFileProbe, VideoFileSubtitleTrack } from "../api/types";

/** A codec level as people write it: 4.1 for H.264 41, 5.1 for HEVC 153, 4.0 for AV1 seq_level_idx 8. */
export function formatCodecLevel(codec: string | undefined, level: number | null | undefined): string | null {
  if (level == null || level < 0) return null;
  const normalized = codec?.trim().toLowerCase();
  if (normalized === "hevc" || normalized === "h265") return level > 0 ? (level / 30).toFixed(1) : null;
  // seq_level_idx 31 means no level limit.
  if (normalized === "av1") return level < 31 ? `${2 + (level >> 2)}.${level & 3}` : null;
  if (normalized === "h264" || normalized === "avc") return level > 0 ? (level / 10).toFixed(1) : null;
  // Other codecs number their levels in ways ffprobe passes through unconverted.
  return null;
}

/** The video codec with its tag, profile, level and bit depth, such as "hevc (hvc1) · Main 10 · Level 5.1 · 10-bit". */
export function describeVideoCodec(videoCodec: string, probe: VideoFileProbe | null | undefined): string {
  const parts = [probe?.videoCodecTag ? `${videoCodec} (${probe.videoCodecTag.trim()})` : videoCodec];
  if (probe?.videoProfile) parts.push(probe.videoProfile);
  const level = formatCodecLevel(videoCodec, probe?.videoLevel);
  if (level) parts.push(`Level ${level}`);
  if (probe?.bitDepth) parts.push(`${probe.bitDepth}-bit`);
  return parts.join(" · ");
}

const HDR_TRANSFERS: Record<string, string> = { smpte2084: "HDR (PQ)", "arib-std-b67": "HDR (HLG)" };
const PRIMARIES: Record<string, string> = {
  bt709: "BT.709",
  bt2020: "BT.2020",
  smpte170m: "BT.601",
  bt470bg: "BT.601",
};

/** The colour description, such as "HDR (PQ) · BT.2020", or null when the scanner recorded none. */
export function describeColor(probe: VideoFileProbe | null | undefined): string | null {
  if (!probe) return null;
  const parts: string[] = [];
  const transfer = probe.colorTransfer?.trim().toLowerCase();
  if (transfer) parts.push(HDR_TRANSFERS[transfer] ?? "SDR");
  const primaries = probe.colorPrimaries?.trim().toLowerCase();
  if (primaries) parts.push(PRIMARIES[primaries] ?? probe.colorPrimaries!);
  return parts.length > 0 ? parts.join(" · ") : null;
}

/** Whether the video is interlaced, which ffprobe reports through the field order. */
export function isInterlaced(probe: VideoFileProbe | null | undefined): boolean {
  const order = probe?.fieldOrder?.trim().toLowerCase();
  return order != null && order !== "" && order !== "progressive";
}

/** What the file marks a track as. "Commentary" is left out when the track's title already says it. */
export function describeTrackPurpose(track: VideoFileAudioTrack | VideoFileSubtitleTrack): string[] {
  const parts: string[] = [];
  if (track.isCommentary && !/commentary/i.test(track.title ?? "")) parts.push("commentary");
  if (track.isDub) parts.push("dub");
  if (track.isOriginal) parts.push("original language");
  if (track.isHearingImpaired) parts.push("for the hearing impaired");
  if (track.isVisualImpaired) parts.push("audio description");
  return parts;
}

/** An audio track, such as "aac LC · stereo · 48 kHz · 128 kbps · eng · Commentary · default". */
export function describeAudioTrack(track: VideoFileAudioTrack): string {
  const parts = [track.profile ? `${track.codec} ${track.profile}` : track.codec];
  if (track.channelLayout) parts.push(track.channelLayout);
  else if (track.channels) parts.push(`${track.channels} ch`);
  if (track.sampleRate) parts.push(`${Number((track.sampleRate / 1000).toFixed(1))} kHz`);
  if (track.bitRate) parts.push(`${Math.round(track.bitRate / 1000)} kbps`);
  if (track.language) parts.push(track.language);
  if (track.title) parts.push(track.title);
  parts.push(...describeTrackPurpose(track));
  if (track.isDefault) parts.push("default");
  return parts.join(" · ");
}

/** An embedded subtitle track, such as "subrip · eng · forced". */
export function describeSubtitleTrack(track: VideoFileSubtitleTrack): string {
  const parts = [track.codec];
  if (track.language) parts.push(track.language);
  if (track.title) parts.push(track.title);
  parts.push(...describeTrackPurpose(track));
  if (track.isDefault) parts.push("default");
  if (track.isForced) parts.push("forced");
  return parts.join(" · ");
}
