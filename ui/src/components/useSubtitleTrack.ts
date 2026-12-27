import { useEffect, useState } from "react";
import type { SubtitleOption } from "../utils/subtitleOptions";

// A cached track loads faster than this, and a message that only flashes would distract.
const LOADING_MESSAGE_DELAY_MS = 400;
const FAILURE_MESSAGE_MS = 6000;

function trackElement(mediaElement: HTMLVideoElement, src: string): HTMLTrackElement | null {
  for (const element of mediaElement.querySelectorAll("track")) {
    if (element.getAttribute("src") === src) return element;
  }
  return null;
}

/** Compares tracks and not positions, because Safari also lists the tracks it finds in the file itself. */
function showOnly(tracks: TextTrackList, shown: TextTrack | undefined) {
  for (let i = 0; i < tracks.length; i++) {
    tracks[i].mode = tracks[i] === shown ? "showing" : "hidden";
  }
}

/**
 * Shows the selected subtitle track, and only that one, on the media element. Returns the message to show
 * while the server still reads the track from the video, or after it could not. `onFailed` runs then.
 */
export function useSubtitleTrack(
  mediaElement: HTMLVideoElement | null,
  selected: SubtitleOption | undefined,
  onFailed: () => void,
): string | null {
  const src = selected?.src;
  const [loadingSrc, setLoadingSrc] = useState<string | null>(null);
  const [failed, setFailed] = useState(false);

  useEffect(() => {
    if (!mediaElement) return;
    const element = src ? trackElement(mediaElement, src) : null;
    showOnly(mediaElement.textTracks, element?.track);
    if (!element || !src || element.readyState === HTMLTrackElement.LOADED) return;

    const timer = setTimeout(() => setLoadingSrc(src), LOADING_MESSAGE_DELAY_MS);
    const settle = () => {
      clearTimeout(timer);
      clearTimeout(failedEarlier);
      setLoadingSrc(null);
    };
    const fail = () => {
      settle();
      setFailed(true);
      onFailed();
    };
    // A file beside the video can have failed before it was chosen, and then sends no event any more.
    const failedEarlier = element.readyState === HTMLTrackElement.ERROR ? setTimeout(fail) : undefined;
    element.addEventListener("load", settle);
    element.addEventListener("error", fail);
    return () => {
      settle();
      element.removeEventListener("load", settle);
      element.removeEventListener("error", fail);
    };
  }, [mediaElement, onFailed, src]);

  useEffect(() => {
    if (!failed) return;
    const timer = setTimeout(() => setFailed(false), FAILURE_MESSAGE_MS);
    return () => clearTimeout(timer);
  }, [failed]);

  if (src && loadingSrc === src) return "Loading subtitles…";
  return failed && !selected ? "The subtitles could not be loaded" : null;
}
