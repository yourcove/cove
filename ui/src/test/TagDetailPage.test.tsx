import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { videos, performers, savedFilters, segmentLibrary } from "../api/client";
import type { ExtensionTabContribution } from "../api/types";
import { TagDetailPage } from "../pages/TagDetailPage";

const extensionState = vi.hoisted(() => ({ loaded: true, tabs: [] as ExtensionTabContribution[] }));

const mocks = vi.hoisted(() => ({
  detailListOptions: [] as Array<Record<string, any>>,
  tagGet: vi.fn(),
}));

vi.mock("../api/client", () => ({
  tags: {
    get: mocks.tagGet,
  },
  entityImages: {
    tagImageUrl: vi.fn(() => "/tag-cover.jpg"),
  },
  savedFilters: {
    list: vi.fn().mockResolvedValue([]),
    create: vi.fn(),
    delete: vi.fn(),
  },
  videos: { aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 0, duration: 0 }) },
  performers: { findFiltered: vi.fn().mockResolvedValue({ items: [], totalCount: 0 }) },
  images: { aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 0 }) },
  galleries: { aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 0 }) },
  audios: { aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 0, duration: 0 }) },
  texts: { aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 0 }) },
  segmentLibrary: {
    distinctKinds: vi.fn().mockResolvedValue([]),
    distinctSourceKeys: vi.fn().mockResolvedValue([]),
    list: vi.fn().mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 }),
  },
  studios: {},
  groups: {},
}));

function buildTag() {
  return {
    id: 1206,
    name: "Jerk Off Instruction",
    aliases: [],
    parents: [],
    children: [],
    videoCount: 1,
    performerCount: 0,
    imageCount: 0,
    galleryCount: 0,
    audioCount: 0,
    textCount: 0,
    segmentCount: 0,
    studioCount: 0,
    groupCount: 0,
    customFields: {},
  };
}

vi.mock("../hooks/useDetailListQuery", () => ({
  useDetailListQuery: (options: Record<string, any>) => {
    mocks.detailListOptions.push(options);
    return {
      data: { items: [], totalCount: 0, page: 1, perPage: 24 },
      isLoading: false,
      infinitePageSize: false,
      infiniteQuery: { hasNextPage: false, isFetchingNextPage: false },
      infiniteFilterKey: "test",
      fetchAllIds: vi.fn().mockResolvedValue([]),
      loadMore: vi.fn(),
    };
  },
}));

vi.mock("../state/AppConfigContext", () => ({
  useSfwMode: () => false,
  useAppConfig: () => ({ config: {} }),
  useOptionalAppConfig: () => null,
}));

vi.mock("../hooks/useResolvedKeybindingOverrides", () => ({
  useResolvedKeybindingOverrides: () => ({}),
}));

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ user: { kind: "user" }, hasPermission: () => true }),
}));

vi.mock("../hooks/useEntityEngagement", () => ({
  useEntityEngagement: () => ({ favorite: false, setFavorite: vi.fn(), rating: 0, setRating: vi.fn() }),
}));

vi.mock("../hooks/useBackNavigation", () => ({
  useBackNavigation: () => ({ backLabel: "Back to Tags", goBack: vi.fn() }),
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
vi.mock("../pages/TagEditModal", () => ({ TagEditModal: () => null }));
vi.mock("../components/ConfirmDialog", () => ({ ConfirmDialog: () => null }));
vi.mock("../components/DetailMergeDialog", () => ({ DetailMergeDialog: () => null }));
vi.mock("../components/MetadataTaggerDialog", () => ({ TagMetadataTaggerDialog: () => null }));
vi.mock("../components/CoverImageDialog", () => ({ CoverImageDialog: () => null }));

describe("TagDetailPage", () => {
  beforeEach(() => {
    extensionState.loaded = true;
    extensionState.tabs = [];
    mocks.detailListOptions.length = 0;
    mocks.tagGet.mockReset().mockResolvedValue(buildTag());
    localStorage.clear();
    window.history.replaceState(null, "", "/tag/1206?perPage=100&sort=rating");
  });

  it("shows a retryable load error and recovers", async () => {
    mocks.tagGet
      .mockRejectedValueOnce(new Error("API Error 502: upstream API Error 404"))
      .mockResolvedValueOnce(buildTag());
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });

    render(
      <QueryClientProvider client={queryClient}>
        <TagDetailPage id={1206} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("Could not load tag");
    expect(screen.queryByText("Tag not found")).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("heading", { name: "Jerk Off Instruction" })).toBeInTheDocument();
  });

  it("keeps the not-found state for a genuine missing tag", async () => {
    mocks.tagGet.mockRejectedValue(new Error("API Error 404: Not Found"));
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });

    render(
      <QueryClientProvider client={queryClient}>
        <TagDetailPage id={1206} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    expect(await screen.findByText("Tag not found")).toBeInTheDocument();
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });

  it("shows the tag's group without opening the editor", async () => {
    mocks.tagGet.mockResolvedValue({
      ...buildTag(),
      tagGroupId: 7,
      tagGroupName: "Season",
      tagGroupColor: "#6ee7b7",
    });
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <TagDetailPage id={1206} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    const groupName = await screen.findByText("Season");
    expect(groupName.parentElement).toHaveTextContent("Tag groupSeason");
  });

  it("omits the tag group caption for an ungrouped tag", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <TagDetailPage id={1206} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    expect(await screen.findByRole("heading", { name: "Jerk Off Instruction" })).toBeInTheDocument();
    expect(screen.queryByText("Tag group")).not.toBeInTheDocument();
  });

  it("retains hero content spacing when hierarchy links precede the tabs", async () => {
    mocks.tagGet.mockResolvedValue({
      ...buildTag(),
      parents: [{ id: 88, name: "Parent tag" }],
    });
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={queryClient}>
        <TagDetailPage id={1206} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    expect(await screen.findByText("Parents")).toBeInTheDocument();
    const tablist = screen.getByRole("tablist", { name: "Detail tabs" });
    const tabs = tablist.parentElement?.parentElement;
    expect(tabs?.parentElement).toHaveClass("py-6");
    expect(tabs?.parentElement?.firstElementChild).not.toBe(tabs);
  });

  it("persists include sub-tag content in the URL", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { unmount } = render(
      <QueryClientProvider client={queryClient}>
        <TagDetailPage id={1206} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    await waitFor(() =>
      expect(videos.aggregate).toHaveBeenCalledWith(
        expect.objectContaining({
          objectFilter: expect.objectContaining({
            tagsCriterion: { value: [], modifier: "INCLUDES", requiredIds: [1206] },
          }),
        }),
      ),
    );
    await user.click(await screen.findByRole("checkbox", { name: "Include sub-tag content" }));
    await waitFor(() =>
      expect(videos.aggregate).toHaveBeenCalledWith(
        expect.objectContaining({
          objectFilter: expect.objectContaining({
            tagsCriterion: { value: [], modifier: "INCLUDES", requiredIds: [1206], requiredIdsDepth: -1 },
          }),
        }),
      ),
    );

    await waitFor(() => {
      const params = new URLSearchParams(window.location.search);
      expect(params.get("includeSubTags")).toBe("true");
      expect(params.get("perPage")).toBe("100");
      expect(params.get("sort")).toBe("rating");
    });

    unmount();
    render(
      <QueryClientProvider client={queryClient}>
        <TagDetailPage id={1206} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    expect(await screen.findByRole("checkbox", { name: "Include sub-tag content" })).toBeChecked();
  });

  it("offers saved filters for every supported relation tab", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });

    render(
      <QueryClientProvider client={queryClient}>
        <TagDetailPage id={1206} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );

    const tabs = [
      ["Videos", "videos"],
      ["Performers", "performers"],
      ["Images", "images"],
      ["Galleries", "galleries"],
      ["Audios", "audios"],
      ["Texts", "texts"],
      ["Segments", "rawsegments"],
      ["Studios", "studios"],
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

  it("restores object criteria while retaining the current tag constraint", async () => {
    localStorage.setItem(
      "cove-default-filter-performers",
      JSON.stringify({
        findFilter: { page: 3, perPage: 40, sort: "name", direction: "asc" },
        objectFilter: {
          favorite: true,
          tagsCriterion: { value: [999, 1000], modifier: "INCLUDES" },
        },
        uiOptions: { displayMode: "list" },
      }),
    );
    const user = userEvent.setup();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });

    render(
      <QueryClientProvider client={queryClient}>
        <TagDetailPage id={1206} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );
    await user.click(await screen.findByRole("tab", { name: /^Performers/ }));

    await waitFor(() =>
      expect(
        mocks.detailListOptions.some(
          (options) => options.queryKey?.[0] === "tag-performers" && options.queryKey?.[2]?.favorite === true,
        ),
      ).toBe(true),
    );
    const options = [...mocks.detailListOptions]
      .reverse()
      .find((item) => item.queryKey?.[0] === "tag-performers" && item.queryKey?.[2]?.favorite === true);
    await options?.queryFn(options.filter);

    expect(performers.findFiltered).toHaveBeenCalledWith({
      findFilter: expect.objectContaining({ page: 1, perPage: 40, sort: "name", direction: "asc" }),
      objectFilter: expect.objectContaining({
        favorite: true,
        tagsCriterion: { value: [999, 1000], modifier: "INCLUDES", requiredIds: [1206] },
      }),
    });
    expect(screen.getByTitle("List")).toHaveClass("text-accent");
  });

  it("applies raw-segment object criteria while retaining the current tag constraint", async () => {
    localStorage.setItem(
      "cove-default-filter-rawsegments",
      JSON.stringify({
        findFilter: { page: 1, perPage: 40, sort: "confidence", direction: "desc" },
        objectFilter: {
          rawKindCriterion: { value: "face", modifier: "EQUALS" },
          rawConfidenceCriterion: { value: 0.8, modifier: "GREATER_THAN" },
          rawPerformersCriterion: { value: [44], modifier: "INCLUDES" },
        },
      }),
    );
    const user = userEvent.setup();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });

    render(
      <QueryClientProvider client={queryClient}>
        <TagDetailPage id={1206} onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );
    await user.click(await screen.findByRole("tab", { name: /^Segments/ }));

    await waitFor(() =>
      expect(
        mocks.detailListOptions.some(
          (options) =>
            options.queryKey?.[0] === "tag-segments" && options.queryKey?.[2]?.rawKindCriterion?.value === "face",
        ),
      ).toBe(true),
    );
    const options = [...mocks.detailListOptions]
      .reverse()
      .find((item) => item.queryKey?.[0] === "tag-segments" && item.queryKey?.[2]?.rawKindCriterion?.value === "face");
    await options?.queryFn(options.filter);

    expect(segmentLibrary.list).toHaveBeenCalledWith(
      expect.objectContaining({
        tagId: 1206,
        kind: "face",
        performerIds: "44",
        confidence: 0.8,
        confidenceModifier: "GREATER_THAN",
      }),
    );
  });

  it("keeps an extension tab from the URL while extensions are still loading", async () => {
    window.history.replaceState(null, "", "/tag/1206?tab=ext%3Acuts");
    extensionState.loaded = false;
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const page = () => (
      <QueryClientProvider client={queryClient}>
        <TagDetailPage id={1206} onNavigate={vi.fn()} />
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
        pageType: "tag",
        extensionId: "test",
        componentName: "Cuts",
      } as ExtensionTabContribution,
    ];
    rerender(page());

    expect(await screen.findByRole("tab", { name: "Cuts" })).toHaveAttribute("aria-selected", "true");
    expect(screen.getByText("Extension tab content")).toBeInTheDocument();
    expect(window.location.search).toBe("?tab=ext%3Acuts");
  });
});
