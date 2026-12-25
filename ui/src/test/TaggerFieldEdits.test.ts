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

  it("blocks a line break pasted into a field with a single value, but not in a long text", () => {
    const messages = (type: string, isMultiValue: boolean) =>
      invalidEditMessages(
        withCustomFieldEdit(undefined, { ...scores, label: "Note", type, isMultiValue } as CustomFieldDefinition, {
          raw: "one\ntwo",
        }),
      );
    expect(messages("text", false)).toEqual(["Note: use a single line."]);
    expect(messages("text", true)).toEqual([]);
    expect(messages("longText", false)).toEqual([]);
  });

  describe("dates and timestamps", () => {
    const messages = (type: string, raw: string) =>
      invalidEditMessages(
        withCustomFieldEdit(undefined, { ...scores, label: "When", type } as CustomFieldDefinition, { raw }),
      );

    it.each(["", "2024-02-29", "2024-05-01\n2024-05-02"])("accepts the date %j", (raw) =>
      expect(messages("date", raw)).toEqual([]),
    );
    it.each(["soon", "2024", "2024-05", "2024-13", "2023-02-29", "05/06/2024", "2024-05-01\nsoon"])(
      "blocks the date %j instead of letting the server guess a day",
      (raw) => expect(messages("date", raw)).toEqual(["When: use YYYY-MM-DD."]),
    );
    it.each(["", "2024-05-01T10:00", "2024-05-01T10:00:30Z", "2024-05-01T10:00:30.1234567Z", "2024-05-01T10:00+02:00"])(
      "accepts the timestamp %j",
      (raw) => expect(messages("timestamp", raw)).toEqual([]),
    );
    it.each(["soon", "10:00", "2024-05-01", "2023-02-29T10:00", "2024-05-01T25:00", "2024-05-01T10:00\nsoon"])(
      "blocks the timestamp %j",
      (raw) => expect(messages("timestamp", raw)).toEqual([expect.stringMatching(/^When: use YYYY-MM-DDTHH:mm/)]),
    );
  });
});
