import { describe, expect, it } from "vitest";
import { describeBatchLinkOutcome } from "../utils/faceBatchLink";

describe("describeBatchLinkOutcome", () => {
  it("says which faces were left because their top match changed", () => {
    expect(
      describeBatchLinkOutcome({
        succeeded: [1, 2, 3],
        skipped: [
          { faceId: 4, reason: "The top match changed from First to Second." },
          { faceId: 5, reason: "Face has conflicting matches." },
          { faceId: 6, reason: "Face has conflicting matches." },
        ],
        failed: [{ faceId: 7, error: "Boom" }],
      }),
    ).toBe(
      "Linked 3 faces. 1 face was left unlinked because the top match changed after the list loaded; the list now shows the new match. 2 other faces were skipped. 1 face could not be linked.",
    );
  });

  it("mentions only what happened", () => {
    expect(
      describeBatchLinkOutcome({
        succeeded: [1],
        skipped: [
          { faceId: 4, reason: "The top match changed from First to Second." },
          { faceId: 5, reason: "The top match changed from First to Third." },
        ],
        failed: [],
      }),
    ).toBe(
      "Linked 1 face. 2 faces were left unlinked because the top match changed after the list loaded; the list now shows the new match.",
    );
  });
});
