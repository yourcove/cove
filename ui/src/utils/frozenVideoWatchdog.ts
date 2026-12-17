// Detects Direct playback whose clock runs while no picture is decoded: the browser accepted the
// container, dropped a video track it cannot decode, and plays the audio over a frozen frame. No media
// error fires in that state, so the player watches for it and moves to a transcode.

/** One look at the media element. `decodedFrames` is null when the browser exposes no frame counter. */
export interface FrozenVideoSample {
  currentTime: number;
  paused: boolean;
  seeking: boolean;
  ended: boolean;
  /** HTMLMediaElement.readyState. */
  readyState: number;
  /** Whether the browser is expected to decode frames now: page visible and the player on screen. */
  visible: boolean;
  videoWidth: number;
  decodedFrames: number | null;
}

export interface FrozenVideoDetector {
  /** Feeds a sample. Returns true exactly once: on the sample that proves the picture frozen. */
  sample(sample: FrozenVideoSample): boolean;
}

const HAVE_CURRENT_DATA = 2;

export interface FrozenVideoDetectorOptions {
  /** Media seconds that must play without a decoded frame before the picture counts as frozen. */
  graceSec?: number;
  /** A larger jump between samples is a seek or a resync, not playback progress. */
  maxStepSec?: number;
}

export function createFrozenVideoDetector({
  graceSec = 2,
  maxStepSec = 1.5,
}: FrozenVideoDetectorOptions = {}): FrozenVideoDetector {
  let lastTime: number | null = null;
  let progress = 0;
  let settled = false;

  return {
    sample(sample) {
      if (settled) return false;

      // A browser can stop decoding a hidden or off-screen video on purpose, so time spent there says
      // nothing about the decoder, and the frames it skipped arrive late after it returns.
      if (!sample.visible) {
        lastTime = null;
        progress = 0;
        return false;
      }

      // Paused, seeking, ended and buffering playback does not advance, and resuming from them can jump.
      if (sample.paused || sample.seeking || sample.ended || sample.readyState < HAVE_CURRENT_DATA) {
        lastTime = null;
        return false;
      }

      if (sample.videoWidth > 0 && (sample.decodedFrames == null || sample.decodedFrames > 0)) {
        // A picture is being decoded: the video plays, and this detector has nothing more to say.
        settled = true;
        return false;
      }

      if (lastTime != null) {
        const step = sample.currentTime - lastTime;
        if (step > 0 && step <= maxStepSec) progress += step;
      }
      lastTime = sample.currentTime;

      if (progress >= graceSec) {
        settled = true;
        return true;
      }
      return false;
    },
  };
}
