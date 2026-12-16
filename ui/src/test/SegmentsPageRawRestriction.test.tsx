import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { ActiveObjectFilterChips } from "../components/ActiveObjectFilterChips";
import { SegmentsPage } from "../pages/SegmentsPage";

vi.mock("../api/client", () => ({
  faces: { list: vi.fn().mockResolvedValue({ items: [] }) },
  videos: { get: vi.fn(), segments: { delete: vi.fn() } },
  segmentDisplayProfiles: { list: vi.fn().mockResolvedValue([]) },
  segmentLibrary: {
    distinctKinds: vi.fn().mockResolvedValue([]),
    distinctSourceKeys: vi.fn().mockResolvedValue([]),
    list: vi.fn().mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 }),
    findFiltered: vi.fn().mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 }),
    aggregate: vi.fn().mockResolvedValue({ count: 0, duration: 0 }),
  },
  segmentSpans: {
    search: vi.fn().mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24, hasMore: false }),
  },
  tags: { find: vi.fn().mockResolvedValue({ items: [] }) },
  performers: { find: vi.fn().mockResolvedValue({ items: [] }) },
}));

vi.mock("../state/AppConfigContext", () => ({
  useOptionalAppConfig: () => ({ config: { interface: { language: "en-US" }, ui: {} } }),
}));

// The real ListPage is heavy; this stand-in renders the page's chips through the real chip row, so the test sees
// what the user sees in it.
vi.mock("../components/ListPage", async () => {
  const { ActiveObjectFilterChips: Chips } = await vi.importActual<
    typeof import("../components/ActiveObjectFilterChips")
  >("../components/ActiveObjectFilterChips");
  return {
    ListPage: (props: Record<string, any>) => (
      <div data-testid="list-page">
        {props.renderOperations?.()}
        <Chips
          criteriaDefinitions={props.criteriaDefinitions ?? []}
          objectFilter={props.objectFilter ?? {}}
          extraChips={props.extraFilterChips}
          onRemove={() => {}}
          onEdit={() => {}}
        />
        {props.children}
      </div>
    ),
  };
});

vi.mock("../auth/AuthContext", () => ({ useAuth: () => ({ hasPermission: () => true }) }));
vi.mock("../hooks/usePaginatedInfiniteQuery", () => ({
  usePaginatedInfiniteQuery: () => ({
    items: [],
    totalCount: 0,
    hasNextPage: false,
    isFetchingNextPage: false,
    fetchNextPage: vi.fn(),
    isLoading: false,
  }),
}));
vi.mock("../pages/segments/useDerivedSpansQuery", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../pages/segments/useDerivedSpansQuery")>()),
  useDerivedSpansQuery: () => ({ data: { items: [], totalCount: 1, hasMore: false }, isLoading: false }),
  useDerivedSpansCountQuery: () => ({ data: { totalCount: 1, duration: 0 }, isLoading: false }),
}));
vi.mock("../pages/segments/useRawSegmentsQuery", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../pages/segments/useRawSegmentsQuery")>()),
  useRawSegmentsQuery: () => ({ data: { items: [], totalCount: 2, duration: 0 }, isLoading: false }),
}));
// Stands in for a span row's "View raw segments" action.
vi.mock("../pages/segments/SegmentsPageList", () => ({
  SegmentsPageList: (props: Record<string, any>) =>
    props.isRawView ? null : (
      <button type="button" onClick={() => props.onViewRawSegments([4, 5], "Kissing 0:10 – 0:20")}>
        View raw segments (2)
      </button>
    ),
}));
vi.mock("../components/AddToGroupDialog", () => ({ AddToGroupDialog: () => null }));
vi.mock("../components/ConfirmDialog", () => ({ ConfirmDialog: () => null }));

function renderPage() {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <SegmentsPage onNavigate={vi.fn()} />
    </QueryClientProvider>,
  );
}

const rawIdsInUrl = () => new URLSearchParams(window.location.search).get("rawIds");

describe("SegmentsPage raw segment restriction", () => {
  beforeEach(() => {
    localStorage.clear();
  });

  it("shows a restriction loaded from the URL as a chip, and removing it shows all raw segments", async () => {
    window.history.replaceState({}, "", "/segments?segmentsView=raw&rawIds=4,5");
    renderPage();

    expect(screen.getByTitle("Raw segments: 2 selected raw segments")).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "Remove filter: Raw segments" }));

    expect(rawIdsInUrl()).toBeNull();
    expect(new URLSearchParams(window.location.search).get("segmentsView")).toBe("raw");
    expect(screen.queryByRole("button", { name: /Remove filter/ })).not.toBeInTheDocument();
  });

  it("names the span a restriction came from, and choosing Raw segments again lifts it", async () => {
    window.history.replaceState({}, "", "/segments");
    renderPage();

    await userEvent.click(screen.getByRole("button", { name: "View raw segments (2)" }));

    expect(rawIdsInUrl()).toBe("4,5");
    expect(screen.getByTitle("From span: Kissing 0:10 – 0:20")).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "Raw segments" }));

    expect(rawIdsInUrl()).toBeNull();
    expect(screen.queryByTitle(/From span/)).not.toBeInTheDocument();
  });
});

describe("ActiveObjectFilterChips extra chips", () => {
  it("renders extra chips without an object filter and removes them", async () => {
    const onRemove = vi.fn();
    render(
      <QueryClientProvider client={new QueryClient()}>
        <ActiveObjectFilterChips
          criteriaDefinitions={[]}
          objectFilter={{}}
          extraChips={[{ key: "rawIds", label: "From span", value: "Kissing 0:10 – 0:20", onRemove }]}
          onRemove={vi.fn()}
          onEdit={vi.fn()}
        />
      </QueryClientProvider>,
    );

    expect(screen.getByTitle("From span: Kissing 0:10 – 0:20")).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Remove filter: From span" }));
    expect(onRemove).toHaveBeenCalledOnce();
  });
});
