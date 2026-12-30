import { fireEvent, render, screen } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { expect, it, vi } from "vitest";
import { VIDEO_CRITERIA } from "../components/filterCriteriaCatalogs";
import { RelatedFilterWorkspace } from "../components/RelatedFilterWorkspace";

it("can exclude a segment tag without including another tag", () => {
  const client = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity } } });
  client.setQueryData(["multi-id-selector", "tags", "", undefined], [{ id: 1, name: "Outdoor" }]);
  const onChange = vi.fn();
  render(
    <QueryClientProvider client={client}>
      <RelatedFilterWorkspace
        criterion={VIDEO_CRITERIA.find((criterion) => criterion.id === "relatedSegments")!}
        onChange={onChange}
        selection={{ facet: "criterion", nestedCriterionId: "tags" }}
        onSelectionChange={vi.fn()}
      />
    </QueryClientProvider>,
  );
  fireEvent.click(screen.getByRole("button", { name: "Exclude Outdoor" }));
  expect(onChange.mock.lastCall?.[0]?.objectFilter.tagsCriterion).toMatchObject({ value: [], excludes: [1] });
});
