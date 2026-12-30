import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { galleries, images, savedFilters, videos } from "../api/client";
import type { ExtensionTabContribution } from "../api/types";
import { StudioDetailPage } from "../pages/StudioDetailPage";

const extensionState = vi.hoisted(() => ({ loaded: true, tabs: [] as ExtensionTabContribution[] }));

const mocks = vi.hoisted(() => ({
  studioGet: vi.fn(),
  setFavorite: vi.fn(),
}));

vi.mock("../api/client", () => ({
  studios: {
    get: mocks.studioGet,
  },
  entityImages: { studioImageUrl: vi.fn(() => "/studio-cover.jpg") },
  savedFilters: {
    list: vi.fn().mockResolvedValue([]),
    create: vi.fn(),
    delete: vi.fn(),
  },
  videos: { aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 0, duration: 0 }) },
  performers: {},
  images: { aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 0 }) },
  galleries: { aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 0 }) },
  audios: { aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 0, duration: 0 }) },
  texts: { aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 0 }) },
  groups: {},
}));

function buildStudio() {
  return {
    id: 25,
    name: "Example Studio",
    aliases: [],
    urls: [],
    tags: [],
    remoteIds: [],
    videoCount: 1,
    performerCount: 0,
    galleryCount: 0,
    imageCount: 0,
    audioCount: 0,
    textCount: 0,
    childStudioCount: 0,
    groupCount: 0,
    customFields: {},
  };
}

vi.mock("../hooks/useDetailListQuery", () => ({
  useDetailListQuery: () => ({
    data: { items: [], totalCount: 0, page: 1, perPage: 24 },
    isLoading: false,
    infinitePageSize: false,
    infiniteQuery: { hasNextPage: false, isFetchingNextPage: false },
    infiniteFilterKey: "test",
    fetchAllIds: vi.fn().mockResolvedValue([]),
    loadMore: vi.fn(),
  }),
}));

vi.mock("../state/AppConfigContext", () => ({
  useSfwMode: () => false,
  useAppConfig: () => ({ config: {} }),
  useOptionalAppConfig: () => null,
}));
vi.mock("../hooks/useResolvedKeybindingOverrides", () => ({ useResolvedKeybindingOverrides: () => ({}) }));
vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ user: { kind: "user" }, hasPermission: () => true }),
}));
vi.mock("../hooks/useEntityEngagement", () => ({
  useEntityEngagement: () => ({ favorite: false, setFavorite: mocks.setFavorite, rating: 0, setRating: vi.fn() }),
}));
vi.mock("../hooks/useBackNavigation", () => ({
  useBackNavigation: () => ({ backLabel: "Back to Studios", goBack: vi.fn() }),
}));
vi.mock("../extensions/ExtensionLoader", async (importOriginal) => {
  const actual = await importOriginal<typeof import("../extensions/ExtensionLoader")>();
  return {
    ...actual,
    useExtensions: () => ({
      ...actual.useExtensions(),
      loaded: extensionState.loaded,
      getTabsForPage: () => extensionState.tabs,
      resolveComponent: () => () => <p>Extension tab content</p>,
    }),
  };
});
vi.mock("../router/RouteRegistry", () => ({ ExtensionSlot: () => null, useHasExtensionSlot: () => false }));
vi.mock("../hooks/useDocumentTitle", () => ({ useDocumentTitle: () => {} }));
vi.mock("../components/BulkSelectionActions", () => ({ BulkSelectionActions: () => null }));
vi.mock("../components/Rating", () => ({
  InteractiveRating: () => null,
  useRatingOptions: () => ({ type: "stars", starPrecision: "full" }),
}));
vi.mock("../pages/StudioEditModal", () => ({ StudioEditModal: () => null }));
vi.mock("../components/ConfirmDialog", () => ({ ConfirmDialog: () => null }));
vi.mock("../components/DetailMergeDialog", () => ({ DetailMergeDialog: () => null }));
vi.mock("../components/MetadataTaggerDialog", () => ({ StudioMetadataTaggerDialog: () => null }));
vi.mock("../components/CoverImageDialog", () => ({ CoverImageDialog: () => null }));

describe("StudioDetailPage", () => {
  beforeEach(() => {
    extensionState.loaded = true;
    extensionState.tabs = [];
    mocks.studioGet.mockReset().mockResolvedValue(buildStudio());
    mocks.setFavorite.mockReset();
    localStorage.clear();
    window.history.replaceState(null, "", "/studio/25?perPage=100&sort=rating&filters=%7B%22favorite%22%3Atrue%7D");
  });

  it("shows a retryable load error and recovers", async () => {
    mocks.studioGet
      .mockRejectedValueOnce(new Error("API Error 502: upstream API Error 404"))
      .mockResolvedValueOnce(buildStudio());
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });

    render(
      <QueryClientProvider client={queryClient}>
        <StudioDetailPage id={25} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("Could not load studio");
    expect(screen.queryByText("Studio not found")).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("heading", { name: "Example Studio" })).toBeInTheDocument();
  });

  it("keeps the not-found state for a genuine missing studio", async () => {
    mocks.studioGet.mockRejectedValue(new Error("API Error 404: Not Found"));
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });

    render(
      <QueryClientProvider client={queryClient}>
        <StudioDetailPage id={25} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    expect(await screen.findByText("Studio not found")).toBeInTheDocument();
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });

  it("places the tabs first so the hero layout prevents doubled leading spacing", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <StudioDetailPage id={25} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    const tablist = await screen.findByRole("tablist", { name: "Detail tabs" });
    const tabs = tablist.parentElement?.parentElement;
    expect(tabs?.parentElement?.firstElementChild).toBe(tabs);
    expect(tabs).toHaveAttribute("data-entity-detail-tabs");
  });

  it("persists include sub-studio content in the URL", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { unmount } = render(
      <QueryClientProvider client={queryClient}>
        <StudioDetailPage id={25} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    await waitFor(() =>
      expect(videos.aggregate).toHaveBeenCalledWith(
        expect.objectContaining({
          objectFilter: expect.objectContaining({
            studiosCriterion: { value: [], modifier: "INCLUDES", requiredIds: [25] },
          }),
        }),
      ),
    );
    await user.click(await screen.findByRole("checkbox", { name: "Include sub-studio content" }));
    await waitFor(() =>
      expect(videos.aggregate).toHaveBeenCalledWith(
        expect.objectContaining({
          objectFilter: expect.objectContaining({
            studiosCriterion: { value: [], modifier: "INCLUDES", requiredIds: [25], requiredIdsDepth: -1 },
          }),
        }),
      ),
    );

    await waitFor(() => {
      const params = new URLSearchParams(window.location.search);
      expect(params.get("includeSubStudios")).toBe("true");
      expect(params.get("perPage")).toBe("100");
      expect(params.get("sort")).toBe("rating");
      expect(params.get("filters")).toBe('{"favorite":true}');
    });

    unmount();
    render(
      <QueryClientProvider client={queryClient}>
        <StudioDetailPage id={25} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    expect(await screen.findByRole("checkbox", { name: "Include sub-studio content" })).toBeChecked();
    expect(new URLSearchParams(window.location.search).get("includeSubStudios")).toBe("true");
  });

  it("offers another related performer condition on the videos tab", async () => {
    const user = userEvent.setup();
    const performerFilter = { performerFilterCriterion: { objectFilter: { favoriteCriterion: { value: false } } } };
    window.history.replaceState(null, "", `/studio/25?filters=${encodeURIComponent(JSON.stringify(performerFilter))}`);
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <StudioDetailPage id={25} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    await user.click(await screen.findByRole("button", { name: /^Filters/ }));
    await user.click(await screen.findByRole("tab", { name: /Related Performers/ }));

    expect(await screen.findByRole("button", { name: "Add another performer condition" })).toBeInTheDocument();
  });

  it("sends a filter expression separately from the studio-scoped object filter", async () => {
    const expression = {
      operator: "AND",
      children: [
        { filter: { performerFilterCriterion: { objectFilter: { favoriteCriterion: { value: false } } } } },
        { filter: { performerFilterCriterion: { objectFilter: { favoriteCriterion: { value: true } } } } },
      ],
    };
    window.history.replaceState(
      null,
      "",
      `/studio/25?filters=${encodeURIComponent(JSON.stringify({ _filterExpression: expression }))}`,
    );
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <StudioDetailPage id={25} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    await waitFor(() =>
      expect(videos.aggregate).toHaveBeenCalledWith(
        expect.objectContaining({
          objectFilter: { studiosCriterion: { value: [], modifier: "INCLUDES", requiredIds: [25] } },
          filterExpression: expression,
        }),
      ),
    );
  });

  it.each([
    ["Galleries", galleries],
    ["Images", images],
  ])("combines filters on the %s tab within the studio", async (tab, api) => {
    const expression = {
      operator: "OR",
      children: ["/a", "/b"].map((value) => ({ filter: { pathCriterion: { value, modifier: "UNDER_PATH" } } })),
    };
    window.history.replaceState(
      null,
      "",
      `/studio/25?tab=${tab.toLowerCase()}&filters=${encodeURIComponent(JSON.stringify({ _filterExpression: expression }))}`,
    );
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <StudioDetailPage id={25} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    await waitFor(() =>
      expect(api.aggregate).toHaveBeenCalledWith(
        expect.objectContaining({
          objectFilter: { studiosCriterion: { value: [], modifier: "INCLUDES", requiredIds: [25] } },
          filterExpression: expression,
        }),
      ),
    );
  });

  it.each(["galleries", "images"])("offers another path condition on the %s tab", async (tab) => {
    const user = userEvent.setup();
    const pathFilter = { pathCriterion: { value: "/a", modifier: "UNDER_PATH" } };
    window.history.replaceState(
      null,
      "",
      `/studio/25?tab=${tab}&filters=${encodeURIComponent(JSON.stringify(pathFilter))}`,
    );
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <StudioDetailPage id={25} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    await user.click(await screen.findByRole("button", { name: /^Filters/ }));
    await user.click(await screen.findByRole("tab", { name: /^Path/ }));

    expect(await screen.findByRole("button", { name: "Add another Path" })).toBeInTheDocument();
  });

  it("offers the matching saved-filter library on every relation tab", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <StudioDetailPage id={25} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    const tabs = [
      ["Videos", "videos"],
      ["Performers", "performers"],
      ["Galleries", "galleries"],
      ["Images", "images"],
      ["Audios", "audios"],
      ["Texts", "texts"],
      ["Sub-studios", "studios"],
      ["Groups", "groups"],
    ] as const;

    for (const [tabName, mode] of tabs) {
      await user.click(await screen.findByRole("tab", { name: new RegExp(`^${tabName}`) }));
      await user.click(await screen.findByTitle("Saved filters"));

      expect(savedFilters.list).toHaveBeenCalledWith(mode);
      await user.click(screen.getByRole("button", { name: "Manage" }));
      expect(screen.getByText("Set current as default")).toBeInTheDocument();
      expect(screen.getByText("Save current filter")).toBeInTheDocument();
      await user.click(screen.getByRole("button", { name: "Close saved filters" }));
    }
  });

  it("keeps an extension tab from the URL while extensions are still loading", async () => {
    window.history.replaceState(null, "", "/studio/25?tab=ext%3Acuts");
    extensionState.loaded = false;
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const page = () => (
      <QueryClientProvider client={queryClient}>
        <StudioDetailPage id={25} onNavigate={vi.fn()} />
      </QueryClientProvider>
    );

    const { rerender } = render(page());
    await screen.findByRole("tablist", { name: "Detail tabs" });
    expect(screen.queryByRole("tab", { name: "Cuts" })).not.toBeInTheDocument();
    expect(window.location.search).toBe("?tab=ext%3Acuts");

    extensionState.loaded = true;
    extensionState.tabs = [
      {
        key: "cuts",
        label: "Cuts",
        pageType: "studio",
        extensionId: "test",
        componentName: "Cuts",
      } as ExtensionTabContribution,
    ];
    rerender(page());

    expect(await screen.findByRole("tab", { name: "Cuts" })).toHaveAttribute("aria-selected", "true");
    expect(screen.getByText("Extension tab content")).toBeInTheDocument();
    expect(window.location.search).toBe("?tab=ext%3Acuts");
  });

  it("leaves an extension tab that no extension offers once extensions have loaded", async () => {
    window.history.replaceState(null, "", "/studio/25?tab=ext%3Acuts");
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });

    render(
      <QueryClientProvider client={queryClient}>
        <StudioDetailPage id={25} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    await screen.findByRole("tablist", { name: "Detail tabs" });
    await waitFor(() => expect(window.location.search).toBe(""));
  });
});
