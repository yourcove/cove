import type { CriterionModifier, MultiIdCriterion } from "../api/types";

export type FacePerformerCriterion = { ids: number[]; excludes: number[]; modifier: CriterionModifier };

const FACE_PERFORMER_MODIFIERS = new Set<unknown>([
  "INCLUDES",
  "INCLUDES_ALL",
  "EXCLUDES",
  "EXCLUDES_ALL",
  "IS_NULL",
  "NOT_NULL",
]);

function readIdList(value: unknown) {
  return Array.isArray(value)
    ? value.filter((item): item is number => typeof item === "number" && Number.isFinite(item) && item > 0)
    : [];
}

// A performer criterion as the filter dialog writes it: included ids, excluded ids, and a match mode.
// A criterion that only excludes performers, or matches on whether there is a performer at all, is still active.
export function readFacePerformerCriterion(value: unknown): FacePerformerCriterion | undefined {
  if (!value || typeof value !== "object") {
    return undefined;
  }

  const criterion = value as Partial<MultiIdCriterion>;
  const modifier = FACE_PERFORMER_MODIFIERS.has(criterion.modifier) ? criterion.modifier! : "INCLUDES";
  if (modifier === "IS_NULL" || modifier === "NOT_NULL") {
    return { ids: [], excludes: [], modifier };
  }

  const ids = readIdList(criterion.value);
  const excludes = readIdList(criterion.excludes);
  return ids.length > 0 || excludes.length > 0 ? { ids, excludes, modifier } : undefined;
}

// Mirrors how the server applies a performer criterion to a face's single performer id.
export function matchesFacePerformerCriterion(id: number | null | undefined, criterion: FacePerformerCriterion) {
  const hasId = id != null;
  if (criterion.modifier === "IS_NULL") return !hasId;
  if (criterion.modifier === "NOT_NULL") return hasId;
  if (hasId && criterion.excludes.includes(id)) return false;
  if (criterion.ids.length === 0) return true;

  const contains = hasId && criterion.ids.includes(id);
  switch (criterion.modifier) {
    case "EXCLUDES":
      return !contains;
    case "INCLUDES_ALL":
      return criterion.ids.length === 1 && contains;
    case "EXCLUDES_ALL":
      return criterion.ids.length !== 1 || !contains;
    default:
      return contains;
  }
}

export function facePerformerQuery(criterion: FacePerformerCriterion | undefined) {
  return {
    ids: criterion && criterion.ids.length > 0 ? criterion.ids.join(",") : undefined,
    excludes: criterion && criterion.excludes.length > 0 ? criterion.excludes.join(",") : undefined,
    modifier: criterion?.modifier,
  };
}
