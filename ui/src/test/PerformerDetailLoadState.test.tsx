import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { videos, images, galleries, audios, texts } from "../api/client";
import { PerformerDetailPage } from "../pages/PerformerDetailPage";

const { mockConfig, mockSfwMode, mockPerformers, mockPageState } = vi.hoisted(() => ({
  mockConfig: { current: { ui: {} } as Record<string, unknown> },
  mockSfwMode: { current: false },
  mockPerformers: {
    get: vi.fn(),
  },
  mockPageState: {
    activeTab: undefined as string | undefined,
    setFavorite: vi.fn(),
  },
}));

vi.mock("../api/client", async (importOriginal) => {
  const actual = await importOriginal<typeof import("../api/client")>();
  return {
    ...actual,
    performers: { ...actual.performers, ...mockPerformers },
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
    hasPermission: () => true,
  }),
}));

vi.mock("../state/AppConfigContext", () => ({
  useSfwMode: () => mockSfwMode.current,
  useAppConfig: () => ({ config: mockConfig.current }),
  useOptionalAppConfig: () => ({ config: { ui: {} } }),
}));

vi.mock("../components/useExtensionTabs", () => ({
  useExtensionTabs: (_entityType: string, tabs: unknown[]) => ({
    allTabs: tabs,
    renderExtensionTab: () => null,
    extensionCounts: [],
  }),
}));

vi.mock("../hooks/useDetailListUrlState", () => ({
  useDetailTabUrlState: (defaultTab: string) => ({
    activeTab: mockPageState.activeTab ?? defaultTab,
    setActiveTab: vi.fn(),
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
    vi.clearAllMocks();
    mockPerformers.get.mockReset();
    mockConfig.current = { ui: {} };
    mockSfwMode.current = false;
    mockPageState.activeTab = undefined;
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
});
