import { useMemo } from "react";
import { useQuery } from "@tanstack/react-query";
import { faces, images } from "../api/client";
import type { Detection, Face } from "../api/types";
import { useOptionalAuth } from "../auth/optionalAuth";
import { canReadEntity } from "../auth/visibility";
import { isLinkedFaceDetection, type FaceOverlayInfo } from "../utils/faceDetections";

const NO_BOXES: Detection[] = [];
// A merged face can point at a face that was merged later. The limit only guards against a loop in the data.
const MAX_MERGE_STEPS = 10;

async function loadFaceAfterMerges(faceId: number): Promise<Face | null> {
  try {
    let face = await faces.get(faceId);
    for (let step = 0; face.mergedIntoFaceId != null && step < MAX_MERGE_STEPS; step += 1) {
      face = await faces.get(face.mergedIntoFaceId);
    }
    return face;
  } catch {
    // The box still shows, with the face's number instead of a name.
    return null;
  }
}

/**
 * The face boxes of an image and the faces that name them. Reading the boxes needs the permission to read segments.
 * Without the permission to read faces, the boxes have no names.
 *
 * Faces are linked, merged and separated on many pages, so the data always loads again when a view opens. What was
 * loaded before shows until then. Without `withNames` only the boxes load, enough to know whether there are any.
 */
export function useImageFaceBoxes(
  imageId: number | undefined,
  { enabled = true, withNames = true }: { enabled?: boolean; withNames?: boolean } = {},
) {
  const auth = useOptionalAuth();
  const canReadBoxes = auth != null && canReadEntity("segment", auth.hasPermission);
  const loadNames = withNames && auth != null && canReadEntity("face", auth.hasPermission);
  const active = enabled && imageId != null && canReadBoxes;

  const { data: detections, isSuccess } = useQuery({
    queryKey: ["image", imageId, "detections"],
    queryFn: () => images.detections.list(imageId!),
    enabled: active,
    staleTime: 0,
  });
  const boxes = useMemo(() => {
    const linked = active ? detections?.filter(isLinkedFaceDetection) : undefined;
    return linked?.length ? linked : NO_BOXES;
  }, [active, detections]);

  const { data: imageFaces } = useQuery({
    queryKey: ["image", imageId, "faces"],
    queryFn: () => faces.imageFaces(imageId!),
    enabled: boxes.length > 0 && loadNames,
    staleTime: 0,
  });

  // After a merge, the image lists the face that is left, but the boxes keep the number of the merged face.
  const unlistedFaceIds = useMemo(() => {
    if (!imageFaces) return [];
    const listed = new Set(imageFaces.map((face) => face.id));
    return [...new Set(boxes.map((box) => box.refId!))].filter((id) => !listed.has(id)).sort((a, b) => a - b);
  }, [boxes, imageFaces]);
  const { data: unlistedFaces } = useQuery({
    queryKey: ["image", imageId, "faces", "unlisted", unlistedFaceIds],
    queryFn: () => Promise.all(unlistedFaceIds.map(async (id) => ({ id, face: await loadFaceAfterMerges(id) }))),
    enabled: loadNames && unlistedFaceIds.length > 0,
    staleTime: 0,
  });

  const facesById = useMemo(() => {
    const byId = new Map<number, FaceOverlayInfo>();
    const add = (id: number, face: Pick<Face, "label" | "performerId" | "performerName">) =>
      byId.set(id, { ...face, id, displayName: face.performerName?.trim() || face.label?.trim() });
    if (loadNames) {
      for (const face of imageFaces ?? []) add(face.id, face);
      for (const { id, face } of unlistedFaces ?? []) if (face) add(id, face);
    }
    return byId;
  }, [loadNames, imageFaces, unlistedFaces]);

  return { boxes, facesById, canReadBoxes, loaded: active && isSuccess };
}
