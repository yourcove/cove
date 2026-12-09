import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { MergeDialog } from "../components/MergeDialog";

afterEach(() => {
  document.body.style.overflow = "";
});

describe("MergeDialog", () => {
  it("keeps the page behind the destination picker from scrolling while it is open", () => {
    const props = {
      onClose: vi.fn(),
      entityType: "tag" as const,
      items: [
        { id: 1, name: "First" },
        { id: 2, name: "Second" },
      ],
      onMerge: vi.fn(),
      queryKey: "tags",
    };
    const client = new QueryClient();
    const { rerender } = render(
      <QueryClientProvider client={client}>
        <MergeDialog open {...props} />
      </QueryClientProvider>,
    );
    expect(document.body.style.overflow).toBe("hidden");
    rerender(
      <QueryClientProvider client={client}>
        <MergeDialog open={false} {...props} />
      </QueryClientProvider>,
    );
    expect(document.body.style.overflow).toBe("");
  });
});
