import { useEffect, useEffectEvent, type RefObject } from "react";
import { createFrozenVideoDetector, type FrozenVideoSample } from "../utils/frozenVideoWatchdog";

const SAMPLE_INTERVAL_MS = 500;

function isOnScreen(video: HTMLVideoElement) {
  if (typeof document === "undefined" || document.visibilityState !== "visible") return false;
  // Picture-in-picture keeps decoding wherever the page's element sits.
  if (document.pictureInPictureElement === video) return true;
  const rect = video.getBoundingClientRect();
  return (
    rect.width > 0 &&
    rect.height > 0 &&
    rect.bottom > 0 &&
    rect.right > 0 &&
    rect.top < window.innerHeight &&
    rect.left < window.innerWidth
  );
}

/**
 * Watches the media element while `enabled` and calls `onFrozen` once if playback advances with no
 * decoded picture. `sourceKey` names the loaded source: a new source starts a fresh watch.
 */
export function useFrozenVideoWatchdog(
  videoRef: RefObject<HTMLVideoElement | null>,
  enabled: boolean,
  sourceKey: string,
  onFrozen: () => void,
) {
  const reportFrozen = useEffectEvent(onFrozen);

  useEffect(() => {
    const video = videoRef.current;
    if (!enabled || !video) return;

    const detector = createFrozenVideoDetector();
    // getVideoPlaybackQuality counts frames where it exists; requestVideoFrameCallback is the other
    // source of the same fact. With neither, the detector judges by videoWidth alone.
    let frameCallbackCount: number | null = null;
    let frameCallbackHandle: number | null = null;
    const hasPlaybackQuality = typeof video.getVideoPlaybackQuality === "function";
    if (!hasPlaybackQuality && typeof video.requestVideoFrameCallback === "function") {
      frameCallbackCount = 0;
      const onFrame = () => {
        frameCallbackCount = (frameCallbackCount ?? 0) + 1;
        frameCallbackHandle = video.requestVideoFrameCallback(onFrame);
      };
      frameCallbackHandle = video.requestVideoFrameCallback(onFrame);
    }

    const decodedFrames = () => {
      if (hasPlaybackQuality) {
        try {
          return video.getVideoPlaybackQuality().totalVideoFrames;
        } catch {
          return null;
        }
      }
      return frameCallbackCount;
    };

    const interval = setInterval(() => {
      const sample: FrozenVideoSample = {
        currentTime: video.currentTime,
        paused: video.paused,
        seeking: video.seeking,
        ended: video.ended,
        readyState: video.readyState,
        visible: isOnScreen(video),
        videoWidth: video.videoWidth,
        decodedFrames: decodedFrames(),
      };
      if (detector.sample(sample)) {
        clearInterval(interval);
        reportFrozen();
      }
    }, SAMPLE_INTERVAL_MS);

    return () => {
      clearInterval(interval);
      if (frameCallbackHandle != null && typeof video.cancelVideoFrameCallback === "function") {
        video.cancelVideoFrameCallback(frameCallbackHandle);
      }
    };
  }, [enabled, sourceKey, videoRef]);
}
