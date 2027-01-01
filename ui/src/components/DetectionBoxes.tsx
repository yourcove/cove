import type { Detection } from "../api/types";
import type { PictureRect } from "../utils/pictureRect";
import { detectionColor, formatDetectionBadge, type FaceOverlayInfo } from "../utils/faceDetections";

export type DetectionOverlay = Detection & { overlayKey?: string };

// A label is one line of small text. A box closer than this to the top of the picture has no room for it above.
const LABEL_HEIGHT_PX = 20;

interface DetectionBoxesProps {
  detections: DetectionOverlay[];
  facesById?: ReadonlyMap<number, FaceOverlayInfo>;
  /** Where the visible picture is inside the positioned parent, without the empty space around it. */
  picture: PictureRect;
  /**
   * Keeps each label on one line and inside the picture: in its box when there is no room above it, and to the left
   * from the box's right edge in the right half. A name that is still too long is cut short. Without it, a long label wraps and can leave the picture.
   */
  fitLabels?: boolean;
  /** How the viewer zooms and moves the picture. Lines and labels keep their size on screen. */
  view?: { zoom: number; pan: { x: number; y: number }; animated: boolean };
}

/** Boxes with a label over the detections in a picture or video frame. They never take a pointer event. */
export function DetectionBoxes({ detections, facesById, picture, fitLabels = false, view }: DetectionBoxesProps) {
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
        const left = (detection.x / frameWidth) * picture.width;
        const width = (detection.w / frameWidth) * picture.width;
        const top = (detection.y / frameHeight) * picture.height;
        const labelInBox = fitLabels && top * zoom < LABEL_HEIGHT_PX;
        const labelFromRight = fitLabels && (detection.x + detection.w / 2) / frameWidth > 0.5;

        return (
          <div
            key={detection.overlayKey ?? detection.id}
            data-detection-box=""
            className="absolute rounded-md border"
            style={{
              left,
              top,
              width,
              height: (detection.h / frameHeight) * picture.height,
              borderColor: color,
              boxShadow: `0 0 0 ${1 / zoom}px ${color}55 inset`,
              background: `${color}14`,
              ...(zoom === 1 ? undefined : { borderWidth: 1 / zoom, borderRadius: 6 / zoom }),
            }}
          >
            <span
              className={`absolute top-0 ${labelFromRight ? "right-0" : "left-0"} ${labelInBox ? "" : "-translate-y-full"} ${fitLabels ? "truncate" : ""} rounded-sm px-1.5 py-0.5 text-[10px] font-medium uppercase tracking-wide text-white ${easing}`}
              style={{
                backgroundColor: color,
                ...(fitLabels
                  ? { width: "max-content", maxWidth: (labelFromRight ? left + width : picture.width - left) * zoom }
                  : undefined),
                ...(view
                  ? {
                      scale: String(1 / zoom),
                      transformOrigin: `${labelFromRight ? "right" : "left"} ${labelInBox ? "top" : "bottom"}`,
                    }
                  : undefined),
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
