import { describe, expect, it } from "vitest";
import { readFaceConfidenceCriterion, readFaceCountCriterion } from "../utils/faceNumberCriterion";

describe("Faces page number criteria", () => {
  it("drops the null modes that an older link may still carry", () => {
    for (const read of [readFaceConfidenceCriterion, readFaceCountCriterion]) {
      expect(read({ modifier: "IS_NULL", value: 0 })).toBeUndefined();
      expect(read({ modifier: "NOT_NULL", value: 5 })).toBeUndefined();
      expect(read({ modifier: "IS_NULL" })).toBeUndefined();
    }
  });

  it("reads a value without a usable modifier as equals", () => {
    expect(readFaceCountCriterion({ value: 3 })).toEqual({ modifier: "EQUALS", value: 3 });
    expect(readFaceCountCriterion({ modifier: "INCLUDES", value: 3 })).toEqual({ modifier: "EQUALS", value: 3 });
    expect(readFaceCountCriterion({ modifier: "GREATER_THAN" })).toBeUndefined();
  });

  it("keeps confidences between 0 and 100 and counts whole and not negative", () => {
    expect(readFaceConfidenceCriterion({ modifier: "BETWEEN", value: -5, value2: 120 })).toEqual({
      modifier: "BETWEEN",
      value: 0,
      value2: 100,
    });
    expect(readFaceConfidenceCriterion({ modifier: "GREATER_THAN", value: 0.5 })).toEqual({
      modifier: "GREATER_THAN",
      value: 0.5,
    });
    expect(readFaceCountCriterion({ modifier: "NOT_BETWEEN", value: 2.7, value2: -1 })).toEqual({
      modifier: "NOT_BETWEEN",
      value: 2,
      value2: 0,
    });
    expect(readFaceCountCriterion({ modifier: "LESS_THAN", value: 4, value2: 9 })).toEqual({
      modifier: "LESS_THAN",
      value: 4,
    });
  });
});
