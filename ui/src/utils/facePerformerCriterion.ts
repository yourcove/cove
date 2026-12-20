import type { CriterionModifier, MultiIdCriterion } from "../api/types";

export type FacePerformerCriterion = { ids: number[]; excludes: number[]; modifier: CriterionModifier };

// A face has a single linked performer and a single top suggestion, so "all of" several ids reads as "any of"
// them. The filter editor used to default to INCLUDES_ALL, which saved filters and links may still hold.
const FACE_PERFORMER_MODIFIERS = new Map<unknown, CriterionModifier>([
  ["INCLUDES", "INCLUDES"],
  ["INCLUDES_ALL", "INCLUDES"],
  ["EXCLUDES", "EXCLUDES"],
  ["EXCLUDES_ALL", "EXCLUDES"],
  ["IS_NULL", "IS_NULL"],
  ["NOT_NULL", "NOT_NULL"],
]);

function readIdList(value: unknown) {
  return Array.isArray(value)
    ? [
        ...new Set(
          value.filter((item): item is number => typeof item === "number" && Number.isFinite(item) && item > 0),
        ),
      ]
    : [];
}

// A performer criterion as the filter dialog writes it: included ids, excluded ids, and a match mode.
// A criterion that only excludes performers, or matches on whether there is a performer at all, is still active.
export function readFacePerformerCriterion(value: unknown): FacePerformerCriterion | undefined {
  if (!value || typeof value !== "object") {
    return undefined;
  }

  const criterion = value as Partial<MultiIdCriterion>;
  const modifier = FACE_PERFORMER_MODIFIERS.get(criterion.modifier) ?? "INCLUDES";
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
  return criterion.modifier === "EXCLUDES" ? !contains : contains;
}

export function facePerformerQuery(criterion: FacePerformerCriterion | undefined) {
  return {
    ids: criterion && criterion.ids.length > 0 ? criterion.ids.join(",") : undefined,
    excludes: criterion && criterion.excludes.length > 0 ? criterion.excludes.join(",") : undefined,
    modifier: criterion?.modifier,
  };
}
