import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { ExtensionTabContribution } from "../api/types";
import { GalleryDetailPage } from "../pages/GalleryDetailPage";

const extensionState = vi.hoisted(() => ({ loaded: true, tabs: [] as ExtensionTabContribution[] }));

const { mockGalleries, mockImages, mockVideos, mockEntityImages, mockSetRating, mockGoBack } = vi.hoisted(() => ({
  mockGalleries: {
    get: vi.fn(),
    getLikeCount: vi.fn(),
    update: vi.fn(),
    delete: vi.fn(),
    addImages: vi.fn(),
    removeImages: vi.fn(),
    coverUrl: vi.fn((id: number) => `/gallery-cover-${id}.jpg`),
    chapters: vi.fn(),
    createChapter: vi.fn(),
    updateChapter: vi.fn(),
    deleteChapter: vi.fn(),
  },
  mockImages: {
    aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 0 }),
    find: vi.fn(),
    imageUrl: vi.fn((id: number) => `/image-${id}.jpg`),
    thumbnailUrl: vi.fn((id: number) => `/thumb-${id}.jpg`),
  },
  mockVideos: {
    aggregate: vi.fn().mockResolvedValue({ count: 0, fileSize: 0, duration: 0 }),
    find: vi.fn(),
  },
  mockEntityImages: {
    performerImageUrl: vi.fn((id: number) => `/performer-${id}.jpg`),
    tagImageUrl: vi.fn((id: number) => `/tag-${id}.jpg`),
  },
  mockSetRating: vi.fn(),
  mockGoBack: vi.fn(),
}));

const mockConfig = vi.hoisted(() => ({
  interface: undefined as { menuItems?: string[] } | undefined,
  ui: {},
}));

vi.mock("../hooks/useDocumentTitle", () => ({
  useDocumentTitle: () => {},
}));

vi.mock("../hooks/useResolvedKeybindingOverrides", () => ({
  useResolvedKeybindingOverrides: () => ({}),
}));

vi.mock("../api/client", () => ({
  galleries: mockGalleries,
  images: mockImages,
  videos: mockVideos,
  entityImages: mockEntityImages,
  savedFilters: {
    list: vi.fn().mockResolvedValue([]),
    create: vi.fn(),
    delete: vi.fn(),
  },
}));

vi.mock("../hooks/useEntityEngagement", () => ({
  useEntityEngagement: () => ({
    rating: 4,
    setRating: mockSetRating,
  }),
}));

vi.mock("../hooks/useBackNavigation", () => ({
  useBackNavigation: () => ({
    backLabel: "Back to galleries",
    goBack: mockGoBack,
  }),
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

vi.mock("../router/RouteRegistry", () => ({
  ExtensionSlot: () => null,
  useHasExtensionSlot: () => false,
}));

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({
    user: { kind: "user" },
    hasPermission: () => true,
  }),
}));

vi.mock("../state/AppConfigContext", () => ({
  useSfwMode: () => false,
  useAppConfig: () => ({ config: mockConfig }),
  useOptionalAppConfig: () => ({ config: { ui: {} } }),
}));

vi.mock("../components/ConfirmDialog", () => ({
  ConfirmDialog: () => null,
}));

vi.mock("../pages/GalleryEditModal", () => ({
  GalleryEditModal: ({ open }: { open: boolean }) => (open ? <div>Edit Gallery Modal</div> : null),
}));

vi.mock("../components/GalleryDownloadDialog", () => ({
  GalleryDownloadDialog: () => null,
}));

vi.mock("../components/Rating", () => ({
  InteractiveRating: ({ value }: { value: number }) => <div>Rating {value}</div>,
}));

vi.mock("../components/EntityCards", () => ({
  VideoCard: ({ video, onClick }: { video: { title: string }; onClick: () => void }) => (
    <button onClick={onClick}>{video.title}</button>
  ),
  ImageTile: ({ image, onClick }: { image: { title: string }; onClick: () => void }) => (
    <button onClick={onClick}>{image.title}</button>
  ),
  PerformerTile: ({ performer, onClick }: { performer: { name: string }; onClick: () => void }) => (
    <button onClick={onClick}>{performer.name}</button>
  ),
  PerformerBadgeRow: ({ performers }: { performers: Array<{ name: string }> }) => (
    <div>{performers.map((performer) => performer.name).join(", ")}</div>
  ),
}));

vi.mock("../components/QuickViewDialog", () => ({
  QuickViewDialog: () => null,
}));

vi.mock("../components/BulkSelectionActions", () => ({
  BulkSelectionActions: () => <div>Bulk Actions</div>,
}));

vi.mock("../hooks/useMultiSelect", () => ({
  useMultiSelect: () => ({
    selectedIds: new Set<number>(),
    toggle: vi.fn(),
    selectAll: vi.fn(),
    selectNone: vi.fn(),
  }),
}));

vi.mock("../components/cardNavigation", () => ({
  createRouteLinkProps: (_route: unknown, onClick: () => void) => ({ href: "#", onClick }),
}));

vi.mock("../components/Lightbox", () => ({
  Lightbox: ({ open }: { open: boolean }) => (open ? <div>Lightbox</div> : null),
}));

vi.mock("../components/EntityReferenceSelector", () => ({
  EntityReferenceMultiSelector: ({ onChange }: { onChange: (ids: number[]) => void }) => (
    <button onClick={() => onChange([92])}>Choose image</button>
  ),
}));

function buildGallery(overrides: Record<string, unknown> = {}) {
  return {
    id: 21,
    title: "Summer Set",
    date: "2026-05-01T00:00:00Z",
    studioId: 9,
    studioName: "Sunset Studio",
    photographer: "Riley Smith",
    code: "SUM-21",
    imageCount: 2,
    rating: 4,
    organized: true,
    details: "A bright summer gallery.",
    performers: [{ id: 5, name: "Alex", imagePath: undefined }],
    tags: [{ id: 8, name: "Beach", provenance: undefined }],
    urls: ["https://example.com/gallery/21"],
    customFields: {},
    createdAt: "2026-05-01T12:00:00Z",
    updatedAt: "2026-05-01T13:00:00Z",
    coverImageId: 91,
    folderPath: "C:/galleries/summer-set",
    files: [
      {
        id: 1,
        path: "C:/galleries/summer-set/gallery.zip",
        size: 2048,
        modTime: "2026-05-01T14:00:00Z",
        fingerprints: [{ type: "sha256", value: "abc123" }],
      },
    ],
    ...overrides,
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
      <GalleryDetailPage id={21} onNavigate={vi.fn()} />
    </QueryClientProvider>,
  );
}

describe("GalleryDetailPage", () => {
  beforeEach(() => {
    extensionState.loaded = true;
    extensionState.tabs = [];
    window.history.replaceState(null, "", "/gallery/21");
    mockGalleries.getLikeCount.mockResolvedValue(0);
    mockConfig.interface = undefined;
  });

  afterEach(() => {
    vi.clearAllMocks();
    mockGalleries.get.mockReset();
    localStorage.clear();
  });

  it("refreshes image storage totals after adding an image", async () => {
    mockGalleries.get.mockResolvedValue(buildGallery());
    mockImages.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockImages.aggregate
      .mockResolvedValueOnce({ count: 0, fileSize: 0 })
      .mockResolvedValueOnce({ count: 1, fileSize: 1048576 });
    mockGalleries.addImages.mockResolvedValue(undefined);
    renderPage();
    await screen.findByText("0 B");
    fireEvent.click(screen.getAllByRole("button", { name: "Add Images" })[0]);
    fireEvent.click(screen.getByRole("button", { name: "Choose image" }));
    fireEvent.click(screen.getByRole("button", { name: "Add 1" }));
    expect(await screen.findByText("1 MB")).toBeInTheDocument();
    expect(mockImages.aggregate).toHaveBeenCalledTimes(2);
  });

  it("applies the saved gallery image page size", async () => {
    localStorage.setItem(
      "cove-default-filter-gallery-images",
      JSON.stringify({
        findFilter: { sort: "path", direction: "asc", perPage: 20 },
      }),
    );
    mockGalleries.get.mockResolvedValue(buildGallery());
    mockImages.find.mockResolvedValue({ items: [{ id: 91, title: "Cover Frame" }], totalCount: 78 });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });

    renderPage();

    await waitFor(() => expect(screen.getByTitle("Items per page")).toHaveValue("20"));
    expect(mockImages.find).toHaveBeenCalledTimes(1);
    expect(mockImages.find).toHaveBeenCalledWith(expect.objectContaining({ perPage: 20 }), { galleryId: 21 });
  });

  it("applies the saved gallery video page size", async () => {
    localStorage.setItem(
      "cove-default-filter-videos",
      JSON.stringify({
        findFilter: { sort: "date", direction: "desc", perPage: 20 },
      }),
    );
    localStorage.setItem(
      "cove-default-filter-gallery-videos",
      JSON.stringify({
        findFilter: { sort: "date", direction: "desc", perPage: 40 },
      }),
    );
    mockGalleries.get.mockResolvedValue(buildGallery({ videoCount: 1 }));
    mockImages.find.mockResolvedValue({ items: [{ id: 91, title: "Cover Frame" }], totalCount: 1 });
    mockVideos.find.mockResolvedValue({ items: [{ id: 4, title: "Video One" }], totalCount: 1 });

    renderPage();
    fireEvent.click(await screen.findByRole("tab", { name: /videos/i }));

    await waitFor(() => expect(screen.getByTitle("Items per page")).toHaveValue("40"));
  });

  it("renders the shared layout with images, videos, and file info tabs", async () => {
    mockGalleries.get.mockResolvedValue(buildGallery());
    mockImages.find.mockResolvedValue({
      items: [{ id: 91, title: "Cover Frame" }],
      totalCount: 1,
    });
    mockVideos.find.mockResolvedValue({ items: [{ id: 4, title: "Video One" }], totalCount: 1 });

    renderPage();

    expect((await screen.findAllByRole("heading", { name: "Summer Set" })).length).toBeGreaterThan(0);
    expect(screen.getByText("Alex")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Sunset Studio" })).toBeInTheDocument();
    expect(await screen.findByText("Cover Frame")).toBeInTheDocument();

    const tabs = screen.getByRole("tablist", { name: /detail tabs/i });
    expect(tabs).not.toHaveClass("mx-auto");

    fireEvent.click(within(tabs).getByRole("tab", { name: /videos/i }));
    expect(await screen.findByText("Video One")).toBeInTheDocument();

    fireEvent.click(within(tabs).getByRole("tab", { name: /file info/i }));
    expect(await screen.findByText("C:/galleries/summer-set")).toBeInTheDocument();
  });

  it("truncates the heading name itself when the name has recorded sources", async () => {
    mockGalleries.get.mockResolvedValue(
      buildGallery({
        fieldProvenance: [
          { fieldKey: "title", sourceKey: "user", value: "Summer Set", createdAt: "2026-05-01T12:00:00Z" },
        ],
      }),
    );
    mockImages.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });

    renderPage();

    const heading = await screen.findByRole("heading", { level: 1 });
    expect(heading).toHaveAttribute("title", "Summer Set");
    // The sources wrapper is an inline-flex box, which the heading's own ellipsis cannot shorten.
    expect(within(heading).getByText("Summer Set")).toHaveClass("min-w-0", "truncate");
  });

  it("opens a directly visited gallery on the first configured tab", async () => {
    // Arriving from image or gallery browsing carries an explicit tab in the URL, so this default only
    // governs a gallery opened on its own, where the configured menu order decides.
    mockConfig.interface = { menuItems: ["videos", "images", "fileinfo"] };
    mockGalleries.get.mockResolvedValue(buildGallery({ videoCount: 1 }));
    mockImages.find.mockResolvedValue({ items: [{ id: 91, title: "Cover Frame" }], totalCount: 1 });
    mockVideos.find.mockResolvedValue({ items: [{ id: 4, title: "Video One" }], totalCount: 1 });

    renderPage();

    const tabs = within(await screen.findByRole("tablist", { name: /detail tabs/i })).getAllByRole("tab");
    expect(tabs.map((tab) => tab.getAttribute("aria-label"))).toEqual(["Videos", "Images", "File Info"]);
    expect(tabs[0]).toHaveAttribute("aria-selected", "true");
    expect(await screen.findByText("Video One")).toBeInTheDocument();
  });

  it("honors the images tab that gallery browsing puts in the URL", async () => {
    // The router resolves a gallery reached from image or gallery browsing to "?tab=images", which has
    // to win over a configured order that ranks videos first.
    window.history.replaceState(null, "", "/gallery/21?tab=images");
    mockConfig.interface = { menuItems: ["videos", "images", "fileinfo"] };
    mockGalleries.get.mockResolvedValue(buildGallery({ videoCount: 1 }));
    mockImages.find.mockResolvedValue({ items: [{ id: 91, title: "Cover Frame" }], totalCount: 1 });
    mockVideos.find.mockResolvedValue({ items: [{ id: 4, title: "Video One" }], totalCount: 1 });

    renderPage();

    const tabs = within(await screen.findByRole("tablist", { name: /detail tabs/i })).getAllByRole("tab");
    expect(tabs[1]).toHaveAttribute("aria-selected", "true");
    expect(await screen.findByText("Cover Frame")).toBeInTheDocument();
  });

  it("honors an explicit videos tab in the URL", async () => {
    window.history.replaceState(null, "", "/gallery/21?tab=videos");
    mockGalleries.get.mockResolvedValue(buildGallery({ videoCount: 1 }));
    mockImages.find.mockResolvedValue({ items: [{ id: 91, title: "Cover Frame" }], totalCount: 1 });
    mockVideos.find.mockResolvedValue({ items: [{ id: 4, title: "Video One" }], totalCount: 1 });

    renderPage();

    expect(await screen.findByRole("tab", { name: "Videos" })).toHaveAttribute("aria-selected", "true");
    expect(await screen.findByText("Video One")).toBeInTheDocument();
  });

  it("shows the aggregate likes from gallery images and videos", async () => {
    mockGalleries.get.mockResolvedValue(buildGallery());
    mockGalleries.getLikeCount.mockResolvedValue(7);
    mockImages.find.mockResolvedValue({ items: [{ id: 91, title: "Cover Frame" }], totalCount: 1 });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });

    renderPage();

    expect((await screen.findAllByText("Likes")).length).toBeGreaterThan(1);
    expect(await screen.findByText("7")).toBeInTheDocument();
    expect(mockGalleries.getLikeCount).toHaveBeenCalledWith(21);
  });

  it("supports keyboard shortcuts for images, videos, file info, and edit", async () => {
    mockGalleries.get.mockResolvedValue(buildGallery());
    mockImages.find.mockResolvedValue({
      items: [{ id: 91, title: "Cover Frame" }],
      totalCount: 1,
    });
    mockVideos.find.mockResolvedValue({ items: [{ id: 4, title: "Video One" }], totalCount: 1 });

    renderPage();

    expect((await screen.findAllByRole("heading", { name: "Summer Set" })).length).toBeGreaterThan(0);

    fireEvent.keyDown(window, { key: "s" });
    expect(await screen.findByText("Video One")).toBeInTheDocument();

    fireEvent.keyDown(window, { key: "i" });
    expect(await screen.findByText("C:/galleries/summer-set")).toBeInTheDocument();

    fireEvent.keyDown(window, { key: "a" });
    expect(await screen.findByText("Cover Frame")).toBeInTheDocument();

    fireEvent.keyDown(window, { key: "e" });
    expect(await screen.findByText("Edit Gallery Modal")).toBeInTheDocument();
  });

  it("keeps a tab chosen by keyboard in the URL after the configured default tab changes", async () => {
    mockGalleries.get.mockResolvedValue(buildGallery({ videoCount: 1 }));
    mockImages.find.mockResolvedValue({ items: [{ id: 91, title: "Cover Frame" }], totalCount: 1 });
    mockVideos.find.mockResolvedValue({ items: [{ id: 4, title: "Video One" }], totalCount: 1 });
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const page = () => (
      <QueryClientProvider client={queryClient}>
        <GalleryDetailPage id={21} onNavigate={vi.fn()} />
      </QueryClientProvider>
    );
    const { rerender } = render(page());
    expect((await screen.findAllByRole("heading", { name: "Summer Set" })).length).toBeGreaterThan(0);

    // The app config arrives after mount and ranks videos first, which moves the default tab.
    mockConfig.interface = { menuItems: ["videos", "images", "fileinfo"] };
    rerender(page());
    fireEvent.keyDown(window, { key: "a" });

    expect(await screen.findByText("Cover Frame")).toBeInTheDocument();
    expect(new URLSearchParams(window.location.search).get("tab")).toBe("images");
  });

  it("shows a retryable load error when the gallery request fails", async () => {
    mockGalleries.get
      .mockRejectedValueOnce(new Error("API Error 502: upstream API Error 404"))
      .mockResolvedValueOnce(buildGallery({ title: "Recovered gallery" }));
    mockImages.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });

    renderPage();

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("Could not load gallery");
    expect(screen.queryByText("Gallery not found")).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect((await screen.findAllByRole("heading", { name: "Recovered gallery" })).length).toBeGreaterThan(0);
  });

  it("keeps the not-found state for a genuine missing gallery", async () => {
    mockGalleries.get.mockRejectedValue(new Error("API Error 404: Not Found"));

    renderPage();

    expect(await screen.findByText("Gallery not found")).toBeInTheDocument();
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });

  it("keeps an extension tab from the URL while extensions are still loading", async () => {
    window.history.replaceState(null, "", "/gallery/21?tab=ext%3Acuts");
    mockGalleries.get.mockResolvedValue(buildGallery({ videoCount: 1 }));
    mockImages.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });
    extensionState.loaded = false;
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const page = () => (
      <QueryClientProvider client={queryClient}>
        <GalleryDetailPage id={21} onNavigate={vi.fn()} />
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
        pageType: "gallery",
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
