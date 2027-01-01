import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { galleries, images } from "../api/client";
import { GalleriesPage } from "../pages/GalleriesPage";
import { ImagesPage } from "../pages/ImagesPage";

vi.mock("../api/client", () => ({
  images: { find: vi.fn(), findFiltered: vi.fn(), findIds: vi.fn(), aggregate: vi.fn() },
  galleries: { find: vi.fn(), findFiltered: vi.fn(), aggregate: vi.fn() },
  entityEngagement: { batch: vi.fn().mockResolvedValue([]) },
}));
vi.mock("../components/ListPage", () => ({
  ListPage: (props: Record<string, any>) => (
    <div>
      {props.supportsFilterExpressions ? <p>Can combine filters</p> : null}
      <button type="button" onClick={() => props.onSelectAll()}>
        Select all
      </button>
      <button type="button" onClick={() => props.previewCount(props.objectFilter, new AbortController().signal)}>
        Preview count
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
vi.mock("../state/bookmarkStates", () => ({
  usePrefetchBookmarkStates: () => undefined,
  invalidateAfterBulkSaveForLater: vi.fn(),
  useCanBookmarkHostType: () => () => false,
}));
vi.mock("../components/BulkSelectionActions", () => ({ BulkSelectionActions: () => null }));
vi.mock("../components/ImageSelectionActions", () => ({ ImageSelectionActions: () => null }));
vi.mock("../hooks/useVisualSimilarityApi", () => ({ useVisualSimilarityApi: () => null }));
vi.mock("../hooks/useEntityEngagementBatch", () => ({
  useEntityEngagementBatch: () => ({ engagementById: new Map() }),
}));

const titleCriterion = { value: "example", modifier: "INCLUDES" };
const filterExpression = {
  operator: "OR",
  children: ["/a", "/b"].map((value) => ({ filter: { pathCriterion: { value, modifier: "UNDER_PATH" } } })),
};
// The combined conditions travel next to the object filter; left inside it, the server ignores them.
const conditions = { objectFilter: { titleCriterion }, filterExpression };

function renderPage(page: ReactNode, path: string) {
  const filters = encodeURIComponent(JSON.stringify({ titleCriterion, _filterExpression: filterExpression }));
  window.history.replaceState(null, "", `${path}?perPage=0&filters=${filters}`);
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      {page}
    </QueryClientProvider>,
  );
}

describe("combined filters on images and galleries", () => {
  beforeEach(() => {
    for (const api of [images, galleries]) {
      vi.mocked(api.findFiltered).mockReset().mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 40 });
      vi.mocked(api.aggregate).mockReset().mockResolvedValue({ count: 0, fileSize: 0 });
    }
    vi.mocked(images.findIds).mockReset().mockResolvedValue({ ids: [] });
  });

  it.each([
    ["images", <ImagesPage key="images" onNavigate={vi.fn()} />, images],
    ["galleries", <GalleriesPage key="galleries" onNavigate={vi.fn()} />, galleries],
  ])("sends them for the %s list, its totals and the count preview", async (path, page, api) => {
    renderPage(page, `/${path}`);

    expect(screen.getByText("Can combine filters")).toBeInTheDocument();
    await waitFor(() => expect(api.findFiltered).toHaveBeenCalledWith(expect.objectContaining(conditions)));
    expect(api.aggregate).toHaveBeenCalledWith(expect.objectContaining(conditions));

    await userEvent.click(screen.getByRole("button", { name: "Preview count" }));
    expect(api.findFiltered).toHaveBeenLastCalledWith(
      { ...conditions, findFilter: expect.objectContaining({ perPage: 0 }) },
      expect.any(AbortSignal),
    );
  });

  it("sends them to select every matching image", async () => {
    renderPage(<ImagesPage onNavigate={vi.fn()} />, "/images");

    await userEvent.click(screen.getByRole("button", { name: "Select all" }));
    await waitFor(() => expect(images.findIds).toHaveBeenCalledWith(expect.objectContaining(conditions)));
  });
});
