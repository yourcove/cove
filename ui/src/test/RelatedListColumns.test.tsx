import { act, renderHook } from "@testing-library/react";
import { expect, it } from "vitest";
import { useRelatedColumnPicker } from "../components/relatedListColumns";

it("restores gallery field order and widths from a saved filter and resets on an uncustomized filter", () => {
  const { result } = renderHook(() => useRelatedColumnPicker("galleries"));
  const defaults = result.current.context?.fields;
  act(() => result.current.apply({ relatedColumns: ["Performers", "Studio"], relatedWidths: [180, 160, 120] }));
  expect(result.current.context?.fields).toEqual(["Title", "Performers", "Studio"]);
  expect(result.current.options).toEqual({
    relatedColumns: ["Title", "Performers", "Studio"],
    relatedWidths: [180, 160, 120],
  });
  act(() => result.current.apply({}));
  expect(result.current.context?.fields).toEqual(defaults);
  expect(result.current.options).toEqual({});
});
it("keeps image titles and ignores unknown or duplicate columns and invalid sizes", () => {
  const { result } = renderHook(() => useRelatedColumnPicker("images"));
  act(() =>
    result.current.apply({
      relatedColumns: ["File", "Image", "Unknown", "File", "Galleries"],
      relatedWidths: [0, 1, -1],
    }),
  );
  expect(result.current.options).toEqual({ relatedColumns: ["Image", "File", "Galleries"] });
});

it("keeps the span and raw segment layouts separate when switching modes", () => {
  const view = renderHook((mode: string) => useRelatedColumnPicker(mode), { initialProps: "spans" });
  act(() => view.result.current.apply({ relatedColumns: ["Updated", "Video"] }));
  expect(view.result.current.context?.fields).toEqual(["Span", "Updated", "Video"]);
  view.rerender("rawsegments");
  expect(view.result.current.context?.fields).toContain("Performer");
  act(() => view.result.current.apply({ relatedColumns: ["Source", "Performer"] }));
  expect(view.result.current.context?.fields).toEqual(["Segment", "Source", "Performer"]);
  act(() => view.result.current.apply({ relatedColumns: ["Segment"] }));
  expect(view.result.current.context?.fields).toEqual(["Segment"]);
  view.rerender("spans");
  act(() => view.result.current.apply({ displayMode: "list" }, true));
  expect(view.result.current.context?.fields).toEqual(["Span", "Updated", "Video"]);
});
