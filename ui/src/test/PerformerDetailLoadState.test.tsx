import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { videos, images, galleries, audios, texts, faces } from "../api/client";
import type { ExtensionTabContribution } from "../api/types";
import { PerformerDetailPage } from "../pages/PerformerDetailPage";

const extensionState = vi.hoisted(() => ({ loaded: true, tabs: [] as ExtensionTabContribution[] }));

const { mockConfig, mockSfwMode, mockPerformers, mockPageState } = vi.hoisted(() => ({
  mockConfig: { current: { ui: {} } as Record<string, unknown> },
  mockSfwMode: { current: false },
  mockPerformers: {
    get: vi.fn(),
  },
  mockPageState: {
    activeTab: undefined as string | undefined,
    setActiveTab: vi.fn(),
    canWriteFaces: true,
    setFavorite: vi.fn(),
  },
}));

vi.mock("../api/client", async (importOriginal) => {
  const actual = await importOriginal<typeof import("../api/client")>();
  return {
    ...actual,
    performers: { ...actual.performers, ...mockPerformers },
    faces: {
      ...actual.faces,
      similar: vi.fn().mockResolvedValue({ items: [], totalCount: 0 }),
      performerFaces: vi.fn().mockResolvedValue([]),
    },
    videos: { ...actual.videos, aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 1024, duration: 60 }) },
    images: { ...actual.images, aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 1024 }) },
    galleries: { ...actual.galleries, aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 1024 }) },
    audios: { ...actual.audios, aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 1024, duration: 60 }) },
    texts: { ...actual.texts, aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 1024 }) },
    savedFilters: {
      list: vi.fn().mockResolvedValue([]),
      create: vi.fn(),
      delete: vi.fn(),
    },
  };
});

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({
    user: { kind: "user" },
    hasPermission: (key: string) => key !== "faces.write" || mockPageState.canWriteFaces,
  }),
}));

vi.mock("../state/AppConfigContext", () => ({
  useSfwMode: () => mockSfwMode.current,
  useAppConfig: () => ({ config: mockConfig.current }),
  useOptionalAppConfig: () => ({ config: { ui: {} } }),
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

vi.mock("../hooks/useDetailListUrlState", () => ({
  useDetailTabUrlState: (defaultTab: string) => ({
    activeTab: mockPageState.activeTab ?? defaultTab,
    setActiveTab: mockPageState.setActiveTab,
  }),
  useDetailListUrlState: () => ({
    filter: { page: 1, perPage: 18 },
    objectFilter: {},
    displayMode: "grid",
    searchMode: "suggested",
  }),
  useRelatedDetailListUrlState: () => ({
    filter: {},
    setFilter: vi.fn(),
    objectFilter: {},
    setObjectFilter: vi.fn(),
    displayMode: "grid",
    setDisplayMode: vi.fn(),
    availableDisplayModes: ["grid"],
  }),
  useDetailBooleanUrlState: () => [false, vi.fn()],
  useDetailStringUrlState: () => [null, vi.fn()],
  useRememberDetailTabUrlParams: vi.fn(),
}));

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

vi.mock("../hooks/useResolvedKeybindingOverrides", () => ({
  useResolvedKeybindingOverrides: () => ({}),
}));

vi.mock("../hooks/useEntityEngagement", () => ({
  useEntityEngagement: () => ({
    favorite: false,
    rating: undefined,
    setFavorite: mockPageState.setFavorite,
    setRating: vi.fn(),
  }),
}));

vi.mock("../hooks/useBackNavigation", () => ({
  useBackNavigation: () => ({ backLabel: "Back", goBack: vi.fn() }),
}));

vi.mock("../hooks/useDocumentTitle", () => ({
  useDocumentTitle: () => undefined,
}));

vi.mock("../router/RouteRegistry", () => ({
  ExtensionSlot: () => null,
  useHasExtensionSlot: () => false,
}));

function buildPerformer() {
  return {
    id: 17,
    name: "Recovered performer",
    aliases: [],
    urls: [],
    remoteIds: [],
    tags: [],
    customFields: {},
    fieldProvenance: [],
    videoCount: 0,
    galleryCount: 0,
    imageCount: 0,
    audioCount: 0,
    textCount: 0,
    groupCount: 0,
    faceCount: 0,
    updatedAt: "2026-08-03T00:00:00Z",
  };
}

function renderPage() {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });

  render(
    <QueryClientProvider client={queryClient}>
      <PerformerDetailPage id={17} onNavigate={vi.fn()} />
    </QueryClientProvider>,
  );
}

describe("PerformerDetailPage load state", () => {
  afterEach(() => {
    extensionState.loaded = true;
    extensionState.tabs = [];
    vi.clearAllMocks();
    mockPerformers.get.mockReset();
    mockConfig.current = { ui: {} };
    mockSfwMode.current = false;
    mockPageState.activeTab = undefined;
    mockPageState.canWriteFaces = true;
  });

  it("searches only other performers before limiting similar faces", async () => {
    mockPageState.activeTab = "similar";
    mockPerformers.get.mockResolvedValue({ ...buildPerformer(), faceCount: 1 });
    vi.mocked(faces.performerFaces).mockResolvedValueOnce([
      {
        id: 33,
        performerId: 17,
        ignored: false,
        detectionCount: 1,
        videoCount: 1,
        imageCount: 0,
        appearanceCount: 1,
        frameSampleCount: 1,
        createdAt: "",
        updatedAt: "",
      },
    ]);
    renderPage();
    await screen.findByText("No similar performers were found for the linked faces yet.");
    expect(faces.similar).toHaveBeenCalledWith(33, expect.objectContaining({ otherPerformer: true }));
  });

  it.each([
    [false, true],
    [true, false],
  ])("with SFW mode %s, shows the adult-oriented fields: %s", async (sfwMode, shown) => {
    mockSfwMode.current = sfwMode;
    mockPerformers.get.mockResolvedValue({
      ...buildPerformer(),
      ethnicity: "sample ethnicity",
      measurements: "sample measurements",
      fakeTits: "sample augmentation",
      penisLength: 7,
      circumcised: "Cut",
      tattoos: "sample tattoo",
      piercings: "sample piercing",
    });

    renderPage();

    expect(await screen.findByText("sample ethnicity")).toBeInTheDocument();
    for (const value of [
      "sample measurements",
      "sample augmentation",
      "7 cm",
      "Cut",
      "sample tattoo",
      "sample piercing",
    ]) {
      expect(screen.queryAllByText(value).length > 0).toBe(shown);
    }
  });

  it("places Career before Tattoos and Piercings in reading order", async () => {
    mockPerformers.get.mockResolvedValue({
      ...buildPerformer(),
      careerStart: 2011,
      tattoos: "A long description of tattoos across the shoulders and upper back",
      piercings: "Ears",
    });

    renderPage();

    const career = await screen.findByText("Career");
    const tattoos = screen.getByText("Tattoos");
    const piercings = screen.getByText("Piercings");
    expect(career.compareDocumentPosition(tattoos) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(tattoos.compareDocumentPosition(piercings) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it.each([
    ["videos", videos, "1m 0s · 1 KB"],
    ["images", images, "1 KB"],
    ["galleries", galleries, "1 KB"],
    ["audios", audios, "1m 0s · 1 KB"],
    ["texts", texts, "1 KB"],
  ] as const)("scopes %s toolbar totals to the current performer", async (tab, api, expected) => {
    mockPageState.activeTab = tab;
    mockPerformers.get.mockResolvedValue(buildPerformer());
    renderPage();
    const metadata = await screen.findByText(expected);
    expect(metadata.parentElement).toHaveTextContent("0 items");
    expect(api.aggregate).toHaveBeenCalledWith({
      findFilter: { q: undefined, page: 1, perPage: 0 },
      objectFilter: { performersCriterion: { value: [], modifier: "INCLUDES", requiredIds: [17] } },
    });
  });

  it("shows a retryable load error and recovers", async () => {
    mockPerformers.get
      .mockRejectedValueOnce(new Error("API Error 502: upstream API Error 404"))
      .mockResolvedValueOnce(buildPerformer());

    renderPage();

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("Could not load performer");
    expect(screen.queryByText("Performer not found")).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("heading", { name: "Recovered performer" })).toBeInTheDocument();
  });

  it("keeps the not-found state for a genuine missing performer", async () => {
    mockPerformers.get.mockRejectedValue(new Error("API Error 404: Not Found"));

    renderPage();

    expect(await screen.findByText("Performer not found")).toBeInTheDocument();
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });

  it("shows a deceased performer's age beside the death date instead of the birth date", async () => {
    mockPerformers.get.mockResolvedValue({
      ...buildPerformer(),
      birthdate: "1994-08-23",
      deathDate: "2017-12-05",
    });

    renderPage();

    expect(await screen.findByText("1994-08-23")).toBeInTheDocument();
    expect(screen.getByText("2017-12-05 (age 23)")).toBeInTheDocument();
  });

  it("offers review even before the first face is linked", async () => {
    mockPageState.activeTab = "faces";
    mockPerformers.get.mockResolvedValue(buildPerformer());
    renderPage();
    await screen.findByText("No faces are linked to this performer yet.");
    fireEvent.click(screen.getByRole("button", { name: "Review faces" }));
    expect(mockPageState.setActiveTab).toHaveBeenCalledWith("review");
  });

  it("hides review from read-only viewers", async () => {
    mockPageState.activeTab = "faces";
    mockPageState.canWriteFaces = false;
    mockPerformers.get.mockResolvedValue(buildPerformer());
    renderPage();
    await screen.findByText("No faces are linked to this performer yet.");
    expect(screen.queryByRole("button", { name: "Review faces" })).toBeNull();
  });

  it("keeps review available when linked faces fail to load", async () => {
    mockPageState.activeTab = "faces";
    mockPerformers.get.mockResolvedValue(buildPerformer());
    vi.mocked(faces.performerFaces).mockRejectedValueOnce(new Error("Could not load linked faces"));
    renderPage();
    await screen.findByText("Could not load items");
    fireEvent.click(screen.getByRole("button", { name: "Review faces" }));
    expect(mockPageState.setActiveTab).toHaveBeenCalledWith("review");
  });

  it("keeps a review deep link under Faces and returns to linked faces", async () => {
    mockPageState.activeTab = "review";
    mockPerformers.get.mockResolvedValue(buildPerformer());
    renderPage();
    expect(await screen.findByRole("heading", { name: "Review faces for Recovered performer" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Needs a look" })).toHaveAttribute("aria-pressed", "true");
    expect(screen.getByRole("tab", { name: "Faces" })).toHaveAttribute("aria-selected", "true");
    expect(mockPageState.setActiveTab).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Back to linked faces" }));
    expect(mockPageState.setActiveTab).toHaveBeenCalledWith("faces");
  });

  it("orders shared tabs by the configured main menu order", async () => {
    mockConfig.current = {
      ui: {},
      interface: {
        menuItems: ["videos", "images", "audios", "texts", "galleries", "groups", "faces"],
      },
    };
    mockPerformers.get.mockResolvedValue(buildPerformer());

    renderPage();

    await screen.findByRole("heading", { name: "Recovered performer" });
    const tablist = screen.getByRole("tablist", { name: "Detail tabs" });
    expect(tablist.parentElement?.parentElement).toHaveClass("w-full");
    expect(tablist.parentElement?.parentElement).not.toHaveClass("max-w-7xl");
    expect(screen.getAllByRole("tab").map((tab) => tab.getAttribute("aria-label"))).toEqual([
      "Videos",
      "Images",
      "Audios",
      "Texts",
      "Galleries",
      "Groups",
      "Faces",
      "Appears With",
      "Similar",
    ]);
    expect(screen.getByRole("tab", { name: "Videos" })).toHaveAttribute("aria-selected", "true");
  });

  it("selects the first tab in the configured main menu order by default", async () => {
    mockConfig.current = {
      ui: {},
      interface: {
        menuItems: ["images", "galleries", "videos", "audios", "texts", "groups", "faces"],
      },
    };
    mockPerformers.get.mockResolvedValue(buildPerformer());

    renderPage();

    expect(await screen.findByRole("tab", { name: "Images" })).toHaveAttribute("aria-selected", "true");
  });

  it("keeps an extension tab from the URL while extensions are still loading", async () => {
    mockPageState.activeTab = "ext:cuts";
    mockPerformers.get.mockResolvedValue(buildPerformer());
    extensionState.loaded = false;
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const page = () => (
      <QueryClientProvider client={queryClient}>
        <PerformerDetailPage id={17} onNavigate={vi.fn()} />
      </QueryClientProvider>
    );

    const { rerender } = render(page());
    await screen.findByRole("tablist", { name: "Detail tabs" });
    expect(screen.queryByRole("tab", { name: "Cuts" })).not.toBeInTheDocument();
    expect(mockPageState.setActiveTab).not.toHaveBeenCalled();

    extensionState.loaded = true;
    extensionState.tabs = [
      {
        key: "cuts",
        label: "Cuts",
        pageType: "performer",
        extensionId: "test",
        componentName: "Cuts",
      } as ExtensionTabContribution,
    ];
    rerender(page());

    expect(await screen.findByRole("tab", { name: "Cuts" })).toHaveAttribute("aria-selected", "true");
    expect(screen.getByText("Extension tab content")).toBeInTheDocument();
    expect(mockPageState.setActiveTab).not.toHaveBeenCalled();
  });
});
