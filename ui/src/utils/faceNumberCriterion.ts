import type { CriterionModifier, IntCriterion } from "../api/types";

// Face counts are never missing and a confidence filter already implies a suggestion (see Has Suggestion), so
// the number filters of the Faces page offer no "is null" or "not null".
export const FACE_NUMBER_MODIFIERS: CriterionModifier[] = [
  "EQUALS",
  "NOT_EQUALS",
  "GREATER_THAN",
  "LESS_THAN",
  "BETWEEN",
  "NOT_BETWEEN",
];

// Reads a number criterion of the Faces page, or undefined when it filters nothing: without a value, or in a
// null mode that an older link may still carry. Any other unknown modifier reads as "equals".
function readFaceNumberCriterion(value: unknown, normalize: (value: number) => number): IntCriterion | undefined {
  if (!value || typeof value !== "object") {
    return undefined;
  }

  const candidate = value as Partial<IntCriterion>;
  if (typeof candidate.value !== "number" || !Number.isFinite(candidate.value)) {
    return undefined;
  }
  if (candidate.modifier === "IS_NULL" || candidate.modifier === "NOT_NULL") {
    return undefined;
  }

  const modifier =
    candidate.modifier && FACE_NUMBER_MODIFIERS.includes(candidate.modifier) ? candidate.modifier : "EQUALS";
  const criterion: IntCriterion = { modifier, value: normalize(candidate.value) };
  if (
    (modifier === "BETWEEN" || modifier === "NOT_BETWEEN") &&
    typeof candidate.value2 === "number" &&
    Number.isFinite(candidate.value2)
  ) {
    criterion.value2 = normalize(candidate.value2);
  }
  return criterion;
}

// A confidence is a percent from 0 to 100.
export function readFaceConfidenceCriterion(value: unknown) {
  return readFaceNumberCriterion(value, (number) => Math.max(0, Math.min(100, number)));
}

// A count is a whole number of at least 0.
export function readFaceCountCriterion(value: unknown) {
  return readFaceNumberCriterion(value, (number) => Math.max(0, Math.floor(number)));
}
