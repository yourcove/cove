import { describe, expect, it } from "vitest";
import type { CustomFieldDefinition } from "../api/types";
import { fieldEditsRequest, invalidEditMessages, withCustomFieldEdit } from "../components/TaggerFieldEdits";

describe("custom field edits", () => {
  const scores = {
    key: "scores",
    label: "Scores",
    type: "number",
    options: [],
    isMultiValue: true,
  } as unknown as CustomFieldDefinition;
  const typed = (raw: unknown) => withCustomFieldEdit(undefined, scores, { raw });

  it("sends the values of a list, and null for an emptied one", () => {
    expect(fieldEditsRequest(typed("12\n3"))?.customFields).toEqual({ scores: [12, 3] });
    expect(fieldEditsRequest(typed(" \n"))?.customFields).toEqual({ scores: null });
    expect(invalidEditMessages(typed("12\n3"))).toEqual([]);
    expect(invalidEditMessages(typed(" \n"))).toEqual([]);
  });

  it("blocks a list with a line that does not convert, so no line is lost and nothing is cleared", () => {
    for (const raw of ["12\n3x", "1x\n3x", "1x", "1,5"])
      expect(invalidEditMessages(typed(raw))).toEqual(["Scores: a value cannot be read."]);
  });
});
