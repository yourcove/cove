import type { Detection, Face } from "../api/types";

// `displayName` names a face in its X-ray box when the caller knows a better name than its linked performer, such as
// a suggested match.
export type FaceOverlayInfo = Pick<Face, "id" | "label" | "performerName" | "performerId"> & { displayName?: string };

export function detectionColor(className: string) {
  const normalized = className.trim().toLowerCase();
  if (normalized === "face") return "#22c55e";
  if (normalized === "person" || normalized === "body") return "#38bdf8";
  if (normalized === "hand") return "#f59e0b";
  if (normalized === "text") return "#a855f7";

  let hash = 0;
  for (let index = 0; index < normalized.length; index += 1) {
    hash = (hash << 5) - hash + normalized.charCodeAt(index);
    hash |= 0;
  }

  const hue = Math.abs(hash) % 360;
  return `hsl(${hue} 80% 55%)`;
}

export function isFaceDetection(detection: Detection) {
  return (detection.refKind ?? detection.class ?? "").toLowerCase() === "face";
}

export function isLinkedFaceDetection(detection: Detection) {
  return isFaceDetection(detection) && detection.refKind?.toLowerCase() === "face" && detection.refId != null;
}

export function formatDetectionBadge(detection: Detection, faceLabelsById?: ReadonlyMap<number, FaceOverlayInfo>) {
  const confidence = Math.round(detection.score * 100);
  const face = detection.refId != null && isFaceDetection(detection) ? faceLabelsById?.get(detection.refId) : undefined;
  const faceName = face?.displayName?.trim() || face?.performerName?.trim();
  if (faceName) {
    return `${detection.class} ${confidence}% · ${faceName}`;
  }

  const refText = detection.refKind && detection.refId != null ? ` · ${detection.refKind} #${detection.refId}` : "";
  return `${detection.class} ${confidence}%${refText}`;
}
