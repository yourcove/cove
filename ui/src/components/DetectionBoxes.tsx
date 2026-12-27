import type { Detection } from "../api/types";
import type { PictureRect } from "../utils/pictureRect";
import { detectionColor, formatDetectionBadge, type FaceOverlayInfo } from "../utils/faceDetections";

export type DetectionOverlay = Detection & { overlayKey?: string };

interface DetectionBoxesProps {
  detections: DetectionOverlay[];
  facesById?: ReadonlyMap<number, FaceOverlayInfo>;
  /** Where the visible picture is inside the positioned parent, without the empty space around it. */
  picture: PictureRect;
  /** How the viewer zooms and moves the picture. Lines and labels keep their size on screen. */
  view?: { zoom: number; pan: { x: number; y: number }; animated: boolean };
}

/** Boxes with a label over the detections in a picture or video frame. They never take a pointer event. */
export function DetectionBoxes({ detections, facesById, picture, view }: DetectionBoxesProps) {
  if (detections.length === 0 || picture.width <= 0 || picture.height <= 0) return null;

  const zoom = view?.zoom ?? 1;
  // The same easing as the viewer's image, so the boxes stay on the picture while it moves.
  const easing = view?.animated ? "transition-transform duration-200 ease-out" : "";

  return (
    <div
      data-detection-boxes=""
      className={`pointer-events-none absolute z-[2] ${easing}`}
      style={{
        left: picture.left,
        top: picture.top,
        width: picture.width,
        height: picture.height,
        transform: view ? `scale(${zoom}) translate(${view.pan.x / zoom}px, ${view.pan.y / zoom}px)` : undefined,
      }}
    >
      {detections.map((detection) => {
        const frameWidth = Math.max(detection.frameWidth, 1);
        const frameHeight = Math.max(detection.frameHeight, 1);
        const color = detectionColor(detection.class);

        return (
          <div
            key={detection.overlayKey ?? detection.id}
            data-detection-box=""
            className="absolute rounded-md border"
            style={{
              left: (detection.x / frameWidth) * picture.width,
              top: (detection.y / frameHeight) * picture.height,
              width: (detection.w / frameWidth) * picture.width,
              height: (detection.h / frameHeight) * picture.height,
              borderColor: color,
              boxShadow: `0 0 0 ${1 / zoom}px ${color}55 inset`,
              background: `${color}14`,
              ...(zoom === 1 ? undefined : { borderWidth: 1 / zoom, borderRadius: 6 / zoom }),
            }}
          >
            <span
              className={`absolute left-0 top-0 -translate-y-full rounded-sm px-1.5 py-0.5 text-[10px] font-medium uppercase tracking-wide text-white ${easing}`}
              style={{
                backgroundColor: color,
                ...(view ? { scale: String(1 / zoom), transformOrigin: "left bottom" } : undefined),
              }}
            >
              {formatDetectionBadge(detection, facesById)}
            </span>
          </div>
        );
      })}
    </div>
  );
}
