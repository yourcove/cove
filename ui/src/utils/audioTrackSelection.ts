import type { VideoFileAudioTrack } from "../api/types";
import { distinctTrackLabels, languageName } from "./trackLabels";
import { describeTrackPurpose } from "./videoStreamDetails";

// The server hides the other audio tracks of these containers while it streams the file as it is. In any
// other container a track can only be chosen in a transcode.
const DIRECT_SELECTION_FORMATS = new Set(["mp4", "m4v", "mov"]);

/** Whether the direct stream of this container can carry a chosen audio track. */
export function supportsDirectAudioTrack(format: string | undefined): boolean {
  return DIRECT_SELECTION_FORMATS.has(format?.trim().toLowerCase() ?? "");
}

/**
 * The position of the track that plays until the viewer picks one. A transcode plays the file's default
 * track, and so does a browser that plays an MP4 directly. In other containers browsers play the first.
 */
export function initialAudioTrack(tracks: readonly VideoFileAudioTrack[], honorsDefault: boolean): number {
  return honorsDefault
    ? Math.max(
        0,
        tracks.findIndex((track) => track.isDefault),
      )
    : 0;
}

/** Adds the chosen audio track to a stream URL that may already carry a query. */
export function withAudioTrack(url: string, audioTrack: number | undefined): string {
  if (audioTrack == null) return url;
  return `${url}${url.includes("?") ? "&" : "?"}audioTrack=${audioTrack}`;
}

/** A name for each track from its language, title and purpose. */
export function audioTrackLabels(tracks: readonly VideoFileAudioTrack[]): string[] {
  return distinctTrackLabels(
    tracks.map((track) =>
      [languageName(track.language), track.title?.trim(), ...describeTrackPurpose(track)].filter(Boolean).join(" · "),
    ),
  );
}
