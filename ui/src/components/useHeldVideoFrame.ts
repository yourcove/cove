import { useCallback, useEffect, useRef } from "react";

/**
 * Keeps the current picture on screen while the player loads another stream of the same file. A media
 * element that loads a source drops its picture and shows the poster until the new one has a frame, so
 * a change of quality or audio track would flash the cover. `holdFrame` copies the picture to the canvas,
 * which covers the element until it shows a picture at its new position. The canvas belongs to
 * `fileKey`: another video or file never sees it.
 */
export function useHeldVideoFrame(mediaElement: HTMLVideoElement | null, fileKey: string) {
  const canvasRef = useRef<HTMLCanvasElement>(null);
  // Counts holds and releases, so a release that is waiting for a paint cannot end a later hold.
  const generationRef = useRef(0);

  const holdFrame = useCallback(() => {
    const canvas = canvasRef.current;
    // An extension's engine renders an element that a canvas cannot copy.
    if (!canvas || !(mediaElement instanceof HTMLVideoElement)) return;
    // Without a picture, an earlier hold is still the best one to show.
    if (mediaElement.readyState < HTMLMediaElement.HAVE_CURRENT_DATA || !mediaElement.videoWidth) return;
    const { videoWidth, videoHeight, clientWidth, clientHeight } = mediaElement;
    // No more pixels than the player shows: a full 4K copy would cost time and memory for nothing.
    const scale = Math.min(
      1,
      Math.max(clientWidth / videoWidth, clientHeight / videoHeight) * (window.devicePixelRatio || 1),
    );
    canvas.width = Math.max(1, Math.round(videoWidth * scale));
    canvas.height = Math.max(1, Math.round(videoHeight * scale));
    const context = canvas.getContext("2d");
    if (!context) return;
    context.drawImage(mediaElement, 0, 0, canvas.width, canvas.height);
    generationRef.current += 1;
    canvas.hidden = false;
  }, [mediaElement]);

  useEffect(() => {
    if (!mediaElement) return;
    const release = () => {
      generationRef.current += 1;
      if (canvasRef.current) canvasRef.current.hidden = true;
    };
    const releaseOnError = (event: Event) => {
      // A <source> without a src is the player unloading the old stream, not a failure of the new one.
      if (event.target instanceof HTMLSourceElement && !event.target.hasAttribute("src")) return;
      release();
    };
    const releaseOncePainted = () => {
      // Data can arrive before the seek to the kept position ends, which would show the wrong moment.
      if (mediaElement.seeking || mediaElement.readyState < HTMLMediaElement.HAVE_CURRENT_DATA) return;
      const generation = generationRef.current;
      requestAnimationFrame(() =>
        requestAnimationFrame(() => {
          if (generationRef.current === generation) release();
        }),
      );
    };
    mediaElement.addEventListener("loadeddata", releaseOncePainted);
    mediaElement.addEventListener("seeked", releaseOncePainted);
    mediaElement.addEventListener("playing", releaseOncePainted);
    // Captured, because the error of a <source> that fails to load does not bubble.
    mediaElement.addEventListener("error", releaseOnError, true);
    return () => {
      mediaElement.removeEventListener("loadeddata", releaseOncePainted);
      mediaElement.removeEventListener("seeked", releaseOncePainted);
      mediaElement.removeEventListener("playing", releaseOncePainted);
      mediaElement.removeEventListener("error", releaseOnError, true);
      release();
    };
  }, [mediaElement, fileKey]);

  return { canvasRef, holdFrame };
}
