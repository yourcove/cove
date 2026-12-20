import { describe, expect, it } from "vitest";
import {
  facePerformerQuery,
  matchesFacePerformerCriterion,
  readFacePerformerCriterion,
} from "../utils/facePerformerCriterion";

describe("face performer criterion", () => {
  it("keeps a criterion that only excludes performers and sends its exclusions", () => {
    const criterion = readFacePerformerCriterion({ value: [], modifier: "INCLUDES_ALL", excludes: [7] });

    expect(criterion).toEqual({ ids: [], excludes: [7], modifier: "INCLUDES_ALL" });
    expect(facePerformerQuery(criterion)).toEqual({ ids: undefined, excludes: "7", modifier: "INCLUDES_ALL" });
  });

  it("keeps a criterion that matches on having a performer at all, without ids", () => {
    expect(readFacePerformerCriterion({ value: [], modifier: "IS_NULL" })).toEqual({
      ids: [],
      excludes: [],
      modifier: "IS_NULL",
    });
    expect(facePerformerQuery(readFacePerformerCriterion({ modifier: "NOT_NULL" }))).toEqual({
      ids: undefined,
      excludes: undefined,
      modifier: "NOT_NULL",
    });
  });

  it("drops an empty criterion and reads an unknown modifier as includes", () => {
    expect(readFacePerformerCriterion({ value: [], modifier: "INCLUDES" })).toBeUndefined();
    expect(readFacePerformerCriterion({ value: [3, "x", -1], modifier: "BOGUS" })).toEqual({
      ids: [3],
      excludes: [],
      modifier: "INCLUDES",
    });
    expect(facePerformerQuery(undefined)).toEqual({ ids: undefined, excludes: undefined, modifier: undefined });
  });

  it("matches a single performer id the way the server does", () => {
    const excludesSeven = { ids: [], excludes: [7], modifier: "INCLUDES_ALL" as const };
    expect(matchesFacePerformerCriterion(7, excludesSeven)).toBe(false);
    expect(matchesFacePerformerCriterion(8, excludesSeven)).toBe(true);
    expect(matchesFacePerformerCriterion(undefined, excludesSeven)).toBe(true);

    expect(matchesFacePerformerCriterion(7, { ids: [7, 8], excludes: [], modifier: "INCLUDES" })).toBe(true);
    expect(matchesFacePerformerCriterion(9, { ids: [7, 8], excludes: [], modifier: "INCLUDES" })).toBe(false);
    expect(matchesFacePerformerCriterion(7, { ids: [7], excludes: [], modifier: "EXCLUDES" })).toBe(false);
    expect(matchesFacePerformerCriterion(null, { ids: [7], excludes: [], modifier: "EXCLUDES" })).toBe(true);
    expect(matchesFacePerformerCriterion(7, { ids: [7], excludes: [], modifier: "INCLUDES_ALL" })).toBe(true);
    expect(matchesFacePerformerCriterion(7, { ids: [7, 8], excludes: [], modifier: "INCLUDES_ALL" })).toBe(false);
    expect(matchesFacePerformerCriterion(7, { ids: [7, 8], excludes: [8], modifier: "INCLUDES" })).toBe(true);
    expect(matchesFacePerformerCriterion(8, { ids: [7, 8], excludes: [8], modifier: "INCLUDES" })).toBe(false);
    expect(matchesFacePerformerCriterion(null, { ids: [], excludes: [], modifier: "IS_NULL" })).toBe(true);
    expect(matchesFacePerformerCriterion(7, { ids: [], excludes: [], modifier: "NOT_NULL" })).toBe(true);
  });
});
