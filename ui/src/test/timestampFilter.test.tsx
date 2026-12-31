import { fireEvent, render, screen } from "@testing-library/react";
import { expect, it, vi } from "vitest";
import { CriterionEditor } from "../components/CriterionEditor";
import { formatFilterChipValue } from "../components/ActiveObjectFilterChips";
import { sanitizeFilterCriteria } from "../components/filterCriterionState";
import type { TimestampCriterion } from "../api/types";

const liked = { id: "likedAt", label: "Liked at", type: "timestamp", filterKey: "likedAtCriterion" } as const;
const apply = (value: TimestampCriterion) =>
  sanitizeFilterCriteria({ likedAtCriterion: value }, [liked]).likedAtCriterion;
const start = new Date(2026, 6, 1).toISOString();
const end = new Date(2027, 0, 1, 0, 0, 0, -1).toISOString().replace("999Z", "999999Z");

it("defaults Liked at to a local date with a time picker available", () => {
  render(<CriterionEditor criterion={liked} value={undefined} onChange={() => {}} />);
  expect((screen.getByLabelText("Value") as HTMLInputElement).value).toMatch(/^\d{4}-\d\d-\d\d$/);
  expect(screen.getByLabelText("Choose date and time")).toBeInTheDocument();
});
it("round trips inclusive local days through timestamps", () => {
  const range = { modifier: "BETWEEN", value: start, value2: end } as const;
  expect(apply({ modifier: "BETWEEN", value: "2026-07-01", value2: "2026-12-31" })).toEqual(range);
  expect(formatFilterChipValue(liked, range)).toBe("Between 2026-07-01 and 2026-12-31");
  render(<CriterionEditor criterion={liked} value={range} onChange={() => {}} />);
  expect(screen.getByLabelText("Maximum")).toHaveValue("2026-12-31");
});
it("matches a whole day for equality and preserves exact and relative times", () => {
  expect(apply({ modifier: "EQUALS", value: "2026-07-01" })).toEqual({
    modifier: "BETWEEN",
    value: start,
    value2: new Date(2026, 6, 2, 0, 0, 0, -1).toISOString().replace("999Z", "999999Z"),
  });
  const exact = { modifier: "BETWEEN", value: "2026-07-01T10:30:01.123456Z", value2: "-6h" } as const;
  expect(apply(exact)).toEqual(exact);
  expect(formatFilterChipValue(liked, exact)).toContain(".123456");
});

it("commits today even when it is already displayed as the default", () => {
  const onChange = vi.fn();
  const { container } = render(<CriterionEditor criterion={liked} value={undefined} onChange={onChange} />);
  const today = (screen.getByLabelText("Value") as HTMLInputElement).value;
  fireEvent.click(screen.getByLabelText("Choose date"));
  const picker = container.querySelector("input[type=date]")!;
  expect(picker).toHaveValue("");
  fireEvent.change(picker, { target: { value: today } });
  expect(onChange).toHaveBeenCalledWith({ value: today, modifier: "EQUALS", value2: undefined });
});

it("uses the correct exclusive boundaries for before and after", () => {
  expect(apply({ modifier: "LESS_THAN", value: "2026-07-01" })).toEqual({ modifier: "LESS_THAN", value: start });
  expect(apply({ modifier: "GREATER_THAN", value: "2026-12-31" })).toEqual({ modifier: "GREATER_THAN", value: end });
  expect(apply({ modifier: "NOT_BETWEEN", value: "2026-12-31", value2: "2026-07-01" })).toEqual({
    modifier: "NOT_BETWEEN",
    value: start,
    value2: end,
  });
});

it.each(["createdAt", "updatedAt", "lastPlayedAt", "fileModTime", "lastLikedAt"])(
  "uses shared day boundaries for %s",
  (id) => {
    const filterKey = id + "Criterion";
    const def = { ...liked, id, filterKey };
    const saved = sanitizeFilterCriteria(
      { [filterKey]: { modifier: "BETWEEN", value: "2026-07-01", value2: "2026-12-31" } },
      [def],
    )[filterKey];
    expect(saved).toEqual({ modifier: "BETWEEN", value: start, value2: end });
    expect(formatFilterChipValue(def, saved)).toBe("Between 2026-07-01 and 2026-12-31");
    render(<CriterionEditor criterion={def} value={saved} onChange={() => {}} />);
    expect(screen.getByLabelText("Maximum")).toHaveValue("2026-12-31");
  },
);

it("passes the selected local time with its offset and shows it in the chip", () => {
  const onChange = vi.fn();
  const { container } = render(<CriterionEditor criterion={liked} value={undefined} onChange={onChange} />);
  fireEvent.click(screen.getByLabelText("Choose date and time"));
  fireEvent.change(container.querySelector("input[type=datetime-local]")!, {
    target: { value: "2026-07-01T10:15:12" },
  });
  const selected = onChange.mock.calls[0][0];
  expect(new Date(selected.value)).toEqual(new Date(2026, 6, 1, 10, 15, 12));
  expect(selected.value).toMatch(/[+-]\d\d:\d\d$/);
  expect(formatFilterChipValue(liked, selected)).toContain("2026-07-01 10:15:12");
});

it("expands dates in nested performer filters", () => {
  const related = {
    id: "relatedPerformers",
    type: "related",
    entityType: "performers",
    filterKey: "performerFilterCriterion",
    label: "Related Performers",
  } as const;
  const saved = sanitizeFilterCriteria(
    {
      performerFilterCriterion: {
        objectFilter: { createdAtCriterion: { modifier: "LESS_THAN", value: "2026-07-01" } },
      },
    },
    [related],
  );
  expect(saved).toMatchObject({ performerFilterCriterion: { objectFilter: { createdAtCriterion: { value: start } } } });
});

it("keeps a saved negative day range distinct from exact inequality", () => {
  const lastPlayed = { ...liked, filterKey: "lastPlayedAtCriterion", id: "lastPlayedAt" };
  const value = {
    modifier: "NOT_BETWEEN",
    value: start,
    value2: new Date(2026, 6, 2, 0, 0, 0, -1).toISOString().replace("999Z", "999999Z"),
  };
  expect(formatFilterChipValue(lastPlayed, value)).toBe("Not Between 2026-07-01 and 2026-07-01");
});
