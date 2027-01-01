import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { images } from "../api/client";
import { UNCOUNTED_TOTAL, type FindFilter } from "../api/types";
import { ImagesPage } from "../pages/ImagesPage";

// Every total the page offered for paging, in render order.
const totals = vi.hoisted(() => [] as (number | "pending")[]);

vi.mock("../api/client", () => ({
  images: { find: vi.fn(), findFiltered: vi.fn(), aggregate: vi.fn(), imageUrl: () => "", thumbnailUrl: () => "" },
  entityEngagement: { batch: vi.fn().mockResolvedValue([]) },
}));
vi.mock("../components/ListPage", () => ({
  ListPage: (props: Record<string, any>) => (
    <div data-testid="list-page" data-total={props.totalCount} data-pending={String(props.totalCountPending)}>
      <output>{totals.push(props.totalCountPending ? "pending" : props.totalCount)}</output>
      <button type="button" onClick={() => props.onFilterChange({ ...props.filter, page: 2 })}>
        Next page
      </button>
    </div>
  ),
}));
vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ hasPermission: () => true, user: { kind: "user" } }),
}));
vi.mock("../state/AppConfigContext", () => ({
  useAppConfig: () => ({ config: undefined }),
  useOptionalAppConfig: () => undefined,
}));
vi.mock("../state/bookmarkStates", () => ({ usePrefetchBookmarkStates: () => undefined }));
vi.mock("../hooks/useVisualSimilarityApi", () => ({ useVisualSimilarityApi: () => null }));
vi.mock("../hooks/useEntityEngagementBatch", () => ({
  useEntityEngagementBatch: () => ({ engagementById: new Map() }),
}));

function renderPage() {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
  render(
    <QueryClientProvider client={queryClient}>
      <ImagesPage onNavigate={vi.fn()} />
    </QueryClientProvider>,
  );
}

describe("ImagesPage totals", () => {
  beforeEach(() => {
    totals.length = 0;
    window.history.replaceState(null, "", "/images");
    vi.mocked(images.find)
      .mockReset()
      .mockImplementation(async (filter?: FindFilter) => ({
        items: [],
        totalCount: filter?.skipCount ? UNCOUNTED_TOTAL : 90,
        page: filter?.page ?? 1,
        perPage: 40,
      }));
    vi.mocked(images.aggregate).mockReset();
  });

  it("takes the total from one aggregate request and pages without counting", async () => {
    vi.mocked(images.aggregate).mockResolvedValue({ count: 100, fileSize: 5 });
    renderPage();

    const list = screen.getByTestId("list-page");
    expect(list.dataset.pending).toBe("true");
    await waitFor(() => expect(list.dataset.total).toBe("100"));
    expect(list.dataset.pending).toBe("false");

    await userEvent.click(screen.getByRole("button", { name: "Next page" }));
    await waitFor(() => expect(images.find).toHaveBeenLastCalledWith(expect.objectContaining({ page: 2 })));
    expect(vi.mocked(images.find).mock.calls.every(([filter]) => filter?.skipCount === true)).toBe(true);
    expect(images.aggregate).toHaveBeenCalledTimes(1);
  });

  it("counts with the page when the aggregate fails", async () => {
    vi.mocked(images.aggregate).mockRejectedValue(new Error("unavailable"));
    renderPage();

    await waitFor(() => expect(screen.getByTestId("list-page").dataset.total).toBe("90"));
    expect(screen.getByTestId("list-page").dataset.pending).toBe("false");
    expect(vi.mocked(images.find).mock.lastCall?.[0]?.skipCount).toBeUndefined();
    // ListPage moves to the last page of a settled total. The uncounted page stays on screen while the counted
    // one loads, and a settled 0 in between would send a deep page back to page 1.
    expect(totals.slice(totals.indexOf("pending"))).not.toContain(0);
  });
});
