import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { HomePage } from "../pages/HomePage";

const MAX_RANDOM_SORT_SEED = 2147483647;

const { mockHomePageContent, mocks } = vi.hoisted(() => {
  const emptyPage: { items: Record<string, unknown>[]; totalCount: number; page?: number; perPage?: number } = {
    items: [],
    totalCount: 0,
  };
  return {
    mockHomePageContent: {
      value: JSON.stringify([
        { type: "custom", mode: "videos", sortBy: "random", direction: "asc", header: "Random Videos" },
      ]),
    },
    mocks: {
      videosFind: vi.fn(async () => emptyPage),
      videoGet: vi.fn(async (id: number): Promise<any> => ({
        id,
        title: `Video #${id}`,
        files: [],
        tags: [],
        performers: [],
      })),
      imageGet: vi.fn(async (id: number): Promise<any> => ({ id, title: `Image #${id}` })),
      textGet: vi.fn(async (id: number): Promise<any> => ({ id, title: `Text #${id}` })),
      videosFindFiltered: vi.fn(async () => emptyPage),
      performersFind: vi.fn(async () => emptyPage),
      performersFindFiltered: vi.fn(async () => emptyPage),
      studiosFind: vi.fn(async () => emptyPage),
      studiosFindFiltered: vi.fn(async () => emptyPage),
      tagsFind: vi.fn(async () => emptyPage),
      tagsFindFiltered: vi.fn(async () => emptyPage),
      tagGet: vi.fn(async (id: number): Promise<any> => ({ id, name: `Tag #${id}` })),
      galleriesFind: vi.fn(async () => emptyPage),
      galleriesFindFiltered: vi.fn(async () => emptyPage),
      groupsFind: vi.fn(async () => emptyPage),
      groupsGet: vi.fn(async (id: number) => ({ id, name: "Group", kind: "dynamic" })),
      groupsFindFiltered: vi.fn(async () => emptyPage),
      audiosFind: vi.fn(async () => emptyPage),
      audiosFindFiltered: vi.fn(async () => emptyPage),
      textsFind: vi.fn(async () => emptyPage),
      textsFindFiltered: vi.fn(async () => emptyPage),
      segmentSpansSearch: vi.fn(async () => ({ ...emptyPage, hasMore: false, page: 1, perPage: 25 })),
      segmentLibraryList: vi.fn(async () => ({ ...emptyPage, duration: 0, page: 1, perPage: 25 })),
      groupItemsList: vi.fn(async () => []),
      groupItemsPage: vi.fn(async () => ({ ...emptyPage, page: 1, perPage: 12 })),
      savedFiltersGet: vi.fn(),
      // The account has no dashboard until one is bootstrapped, which is what makes the home page
      // send its locally stored layout.
      dashboardCreated: false,
      dashboardWidgets: [] as Array<{
        instanceId: string;
        owner: string;
        widgetKey: string;
        label: string;
        configuration: unknown;
      }>,
    },
  };
});

vi.mock("../api/client", () => ({
  videos: {
    find: mocks.videosFind,
    findFiltered: mocks.videosFindFiltered,
    get: mocks.videoGet,
    getMany: (ids: number[]) => Promise.all(ids.map((id) => mocks.videoGet(id))),
    screenshotUrl: (id: number) => `/api/stream/video/${id}/screenshot`,
    streamUrl: (id: number) => `/api/stream/video/${id}`,
  },
  entityImages: { segmentCoverUrl: (id: number) => `/api/segments/${id}/cover` },
  performers: { find: mocks.performersFind, findFiltered: mocks.performersFindFiltered },
  studios: { find: mocks.studiosFind, findFiltered: mocks.studiosFindFiltered },
  tags: { find: mocks.tagsFind, findFiltered: mocks.tagsFindFiltered, get: mocks.tagGet },
  galleries: { find: mocks.galleriesFind, findFiltered: mocks.galleriesFindFiltered },
  groups: {
    find: mocks.groupsFind,
    findFiltered: mocks.groupsFindFiltered,
    get: mocks.groupsGet,
    items: { list: mocks.groupItemsList, page: mocks.groupItemsPage },
  },
  audios: {
    find: mocks.audiosFind,
    findFiltered: mocks.audiosFindFiltered,
    streamUrl: (id: number) => `/api/audios/${id}/stream`,
  },
  texts: { find: mocks.textsFind, findFiltered: mocks.textsFindFiltered, get: mocks.textGet },
  images: { get: mocks.imageGet, getMany: (ids: number[]) => Promise.all(ids.map((id) => mocks.imageGet(id))) },
  faces: { list: vi.fn(async () => ({ items: [], totalCount: 0 })) },
  segmentSpans: { search: mocks.segmentSpansSearch },
  segmentLibrary: { list: mocks.segmentLibraryList },
  savedFilters: { get: mocks.savedFiltersGet, list: vi.fn(async () => []) },
  dashboards: {
    bootstrap: vi.fn(async (widgets) => {
      mocks.dashboardWidgets = widgets;
      mocks.dashboardCreated = true;
      return { id: 1, name: "Home", isDefault: true, version: 1, createdAt: "", updatedAt: "", widgets };
    }),
    list: vi.fn(async () =>
      mocks.dashboardCreated
        ? [{ id: 1, name: "Home", isDefault: true, version: 1, createdAt: "", updatedAt: "" }]
        : [],
    ),
    get: vi.fn(async () => ({
      id: 1,
      name: "Home",
      isDefault: true,
      version: 1,
      createdAt: "",
      updatedAt: "",
      widgets: mocks.dashboardWidgets,
    })),
    view: vi.fn(async () =>
      mocks.dashboardCreated
        ? {
            dashboards: [{ id: 1, name: "Home", isDefault: true, version: 1, createdAt: "", updatedAt: "" }],
            dashboard: {
              id: 1,
              name: "Home",
              isDefault: true,
              version: 1,
              createdAt: "",
              updatedAt: "",
              widgets: mocks.dashboardWidgets,
            },
            requestedFound: true,
            savedFilters: [],
          }
        : { dashboards: [], dashboard: null, requestedFound: false, savedFilters: [] },
    ),
  },
}));

// The dashboard renders the shared entity tiles; these stand-ins expose each tile's identity as a link.
vi.mock("../components/EntityCards", () => {
  const href = (route: any) =>
    route.page === "video-span" ? `/video/${route.id}/span/${route.spanKey}` : `/${route.page}/${route.id}`;
  const link = (label: string, route: any, onClick: () => void) => (
    <a
      href={href(route)}
      onClick={(event) => {
        event.preventDefault();
        onClick();
      }}
    >
      {label}
    </a>
  );
  return {
    VideoCard: ({ video, onClick }: any) =>
      link(video.title || `Video #${video.id}`, { page: "video", id: video.id }, onClick),
    PerformerTile: ({ performer, onClick }: any) =>
      link(performer.name, { page: "performer", id: performer.id }, onClick),
    StudioTile: ({ studio, onClick }: any) => link(studio.name, { page: "studio", id: studio.id }, onClick),
    TagTile: ({ tag, onClick }: any) => link(tag.name, { page: "tag", id: tag.id }, onClick),
    GalleryTile: ({ gallery, onClick }: any) =>
      link(gallery.title || `Gallery #${gallery.id}`, { page: "gallery", id: gallery.id }, onClick),
    GroupTile: ({ group, onClick }: any) => link(group.name, { page: "group", id: group.id }, onClick),
    AudioTile: ({ audio, onClick }: any) =>
      link(audio.title || `Audio #${audio.id}`, { page: "audio", id: audio.id }, onClick),
    TextTile: ({ text, onClick }: any) =>
      link(text.title || `Text #${text.id}`, { page: "text", id: text.id }, onClick),
    ImageTile: ({ image, onClick }: any) =>
      link(image.title || `Image #${image.id}`, { page: "image", id: image.id }, onClick),
    FaceTile: ({ face, onClick }: any) => link(`Face #${face.id}`, { page: "face", id: face.id }, onClick),
    SegmentTile: ({ segment, route, label, eyebrow, onClick }: any) => (
      <div>
        {link(
          label ?? segment.title ?? `Segment #${segment.id}`,
          route ?? { page: "segment", id: segment.id },
          onClick,
        )}
        {eyebrow ? <p>{eyebrow}</p> : null}
      </div>
    ),
  };
});

vi.mock("../hooks/useEntityEngagementBatch", () => ({
  useEntityEngagementBatch: () => ({ engagementById: new Map() }),
}));

vi.mock("../components/Rating", () => ({
  RatingBanner: () => null,
}));

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ user: { id: "7", kind: "user" }, hasPermission: () => true }),
}));

vi.mock("../utils/userUiPreferences", () => ({
  readAuthenticatedUserHomePageContent: () => mockHomePageContent.value,
  updateAuthenticatedUserUiPreferences: vi.fn(),
}));

function renderHomePage(onNavigate = vi.fn()) {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false } },
  });

  return render(
    <QueryClientProvider client={queryClient}>
      <HomePage onNavigate={onNavigate} />
    </QueryClientProvider>,
  );
}

function randomValueForSeed(seed: number) {
  return (seed + 0.5) / MAX_RANDOM_SORT_SEED;
}

describe("HomePage random rows", () => {
  beforeEach(() => {
    vi.restoreAllMocks();
    vi.clearAllMocks();
    localStorage.clear();
    mocks.dashboardCreated = false;
    mocks.dashboardWidgets = [];
    mockHomePageContent.value = JSON.stringify([
      { type: "custom", mode: "videos", sortBy: "random", direction: "asc", header: "Random Videos" },
    ]);
    class ResizeObserverMock {
      observe() {}
      unobserve() {}
      disconnect() {}
    }
    vi.stubGlobal("ResizeObserver", ResizeObserverMock);
  });

  it("adds a fresh seed to custom random front-page rows", async () => {
    const expectedSeed = 101;
    vi.spyOn(Math, "random").mockReturnValue(randomValueForSeed(expectedSeed));

    renderHomePage();

    await waitFor(() => {
      expect(mocks.videosFind).toHaveBeenCalledWith(
        expect.objectContaining({
          perPage: 25,
          sort: "random",
          direction: "asc",
          seed: expectedSeed,
        }),
      );
    });
  });

  it("opens a premade row with its configured sort", async () => {
    const onNavigate = vi.fn();
    mockHomePageContent.value = JSON.stringify([
      { type: "custom", mode: "videos", sortBy: "created_at", direction: "desc", header: "Recently Added Videos" },
    ]);
    mocks.videosFind.mockResolvedValueOnce({ items: [{ id: 101, title: "Recent result" }], totalCount: 1 });

    renderHomePage(onNavigate);

    fireEvent.click(await screen.findByRole("link", { name: "View All" }));

    expect(onNavigate).toHaveBeenCalledWith({
      page: "videos",
      listFilter: { q: "", page: 1, sort: "created_at", direction: "desc" },
      listObjectFilter: {},
    });
  });

  it("requests only the Continue Watching items shown on the home page", async () => {
    const onNavigate = vi.fn();
    mockHomePageContent.value = JSON.stringify([{ type: "continueWatching" }]);
    // The stored legacy row is converted to a reference to the built-in group before bootstrap.
    const continueWatching = { id: 3, name: "Continue Watching", kind: "dynamic", querySourceKey: "continue-watching" };
    mocks.groupsFindFiltered.mockResolvedValueOnce({ items: [continueWatching], totalCount: 1, page: 1, perPage: 1 });
    mocks.groupsGet.mockResolvedValueOnce(continueWatching);
    mocks.groupItemsPage.mockResolvedValueOnce({
      items: [{ id: 1, groupId: 3, hostType: "video", hostId: 10, videoId: 10, title: "Resume item" }],
      totalCount: 30,
      page: 1,
      perPage: 25,
    });

    renderHomePage(onNavigate);

    await waitFor(() => {
      expect(mocks.groupItemsPage).toHaveBeenCalledWith(3, { page: 1, perPage: 25 });
    });
    expect(mocks.groupItemsList).not.toHaveBeenCalled();
    expect(await screen.findByText("Resume item")).toBeInTheDocument();
    expect(mocks.videoGet).toHaveBeenCalledWith(10);

    fireEvent.click(screen.getByRole("link", { name: "View All" }));
    expect(onNavigate).toHaveBeenCalledWith({ page: "group", id: 3 });
  });

  it("generates a new custom row seed for each front-page mount", async () => {
    const firstSeed = 201;
    const secondSeed = 202;
    vi.spyOn(Math, "random")
      .mockReturnValueOnce(randomValueForSeed(firstSeed))
      .mockReturnValueOnce(randomValueForSeed(secondSeed));

    const first = renderHomePage();
    await waitFor(() => expect(mocks.videosFind).toHaveBeenCalled());
    first.unmount();

    renderHomePage();
    await waitFor(() => expect(mocks.videosFind).toHaveBeenCalledTimes(2));

    expect(mocks.videosFind).toHaveBeenNthCalledWith(1, expect.objectContaining({ seed: firstSeed }));
    expect(mocks.videosFind).toHaveBeenNthCalledWith(2, expect.objectContaining({ seed: secondSeed }));
  });

  it("adds a fresh seed to saved random front-page rows", async () => {
    const expectedSeed = 301;
    vi.spyOn(Math, "random").mockReturnValue(randomValueForSeed(expectedSeed));
    mockHomePageContent.value = JSON.stringify([{ type: "saved", savedFilterId: 7 }]);
    mocks.savedFiltersGet.mockResolvedValue({
      id: 7,
      mode: "videos",
      name: "Saved Random Videos",
      findFilter: JSON.stringify({ sort: "random", direction: "desc" }),
    });

    renderHomePage();

    await waitFor(() => {
      expect(mocks.videosFind).toHaveBeenCalledWith(
        expect.objectContaining({
          page: 1,
          perPage: 25,
          sort: "random",
          direction: "desc",
          seed: expectedSeed,
        }),
      );
    });
  });

  it("preserves the saved random row seed when opening View All", async () => {
    const onNavigate = vi.fn();
    const expectedSeed = 302;
    vi.spyOn(Math, "random").mockReturnValue(randomValueForSeed(expectedSeed));
    mockHomePageContent.value = JSON.stringify([{ type: "saved", savedFilterId: 7 }]);
    mocks.savedFiltersGet.mockResolvedValue({
      id: 7,
      mode: "videos",
      name: "Saved Random Videos",
      findFilter: JSON.stringify({ sort: "random", direction: "desc" }),
    });
    mocks.videosFind.mockResolvedValueOnce({ items: [{ id: 101, title: "Random result" }], totalCount: 1 });

    renderHomePage(onNavigate);

    const viewAll = await screen.findByRole("link", { name: "View All" });
    // The address carries the row's sort and seed, so a new tab opens the same list.
    const href = new URL(viewAll.getAttribute("href")!, window.location.origin);
    expect(href.pathname).toBe("/videos");
    expect(href.searchParams.get("sort")).toBe("random");
    expect(href.searchParams.get("seed")).toBe(String(expectedSeed));
    fireEvent.click(viewAll);

    expect(onNavigate).toHaveBeenCalledWith({
      page: "videos",
      listFilter: { q: "", page: 1, sort: "random", direction: "desc", seed: expectedSeed },
      listObjectFilter: {},
    });
  });

  it("keeps object filters when saved random tag rows are loaded", async () => {
    const expectedSeed = 401;
    vi.spyOn(Math, "random").mockReturnValue(randomValueForSeed(expectedSeed));
    mockHomePageContent.value = JSON.stringify([{ type: "saved", savedFilterId: 9 }]);
    mocks.savedFiltersGet.mockResolvedValue({
      id: 9,
      mode: "tags",
      name: "Saved Random Tags",
      findFilter: JSON.stringify({ sort: "random", direction: "asc" }),
      objectFilter: JSON.stringify({ aliasesCriterion: { modifier: "includes", value: "sample" } }),
    });

    renderHomePage();

    await waitFor(() => {
      expect(mocks.tagsFindFiltered).toHaveBeenCalledWith({
        findFilter: expect.objectContaining({
          page: 1,
          perPage: 25,
          sort: "random",
          direction: "asc",
          seed: expectedSeed,
        }),
        objectFilter: { aliasesCriterion: { modifier: "includes", value: "sample" } },
      });
    });
    expect(mocks.tagsFind).not.toHaveBeenCalled();
  });

  it("opens a saved-filter row with the saved filter state", async () => {
    const onNavigate = vi.fn();
    mockHomePageContent.value = JSON.stringify([{ type: "saved", savedFilterId: 7 }]);
    mocks.savedFiltersGet.mockResolvedValue({
      id: 7,
      mode: "videos",
      name: "Saved Videos",
      findFilter: JSON.stringify({ q: "favorite", page: 4, perPage: 60, sort: "rating", direction: "desc" }),
      objectFilter: JSON.stringify({ ratingCriterion: { modifier: "greater_than", value: 80 } }),
      uiOptions: JSON.stringify({ displayMode: "list" }),
    });
    mocks.videosFindFiltered.mockResolvedValueOnce({ items: [{ id: 101, title: "Filtered result" }], totalCount: 1 });

    renderHomePage(onNavigate);

    fireEvent.click(await screen.findByRole("link", { name: "View All" }));

    expect(onNavigate).toHaveBeenCalledWith({
      page: "videos",
      listFilter: { q: "favorite", page: 1, perPage: 60, sort: "rating", direction: "desc" },
      listObjectFilter: { ratingCriterion: { modifier: "greater_than", value: 80 } },
      listView: "list",
    });
  });

  it("preserves empty saved-filter state so destination defaults are cleared", async () => {
    const onNavigate = vi.fn();
    mockHomePageContent.value = JSON.stringify([{ type: "saved", savedFilterId: 8 }]);
    mocks.savedFiltersGet.mockResolvedValue({
      id: 8,
      mode: "videos",
      name: "Unfiltered Videos",
      findFilter: JSON.stringify({ perPage: 40 }),
    });
    mocks.videosFind.mockResolvedValueOnce({ items: [{ id: 102, title: "Unfiltered result" }], totalCount: 1 });

    renderHomePage(onNavigate);

    fireEvent.click(await screen.findByRole("link", { name: "View All" }));

    expect(onNavigate).toHaveBeenCalledWith({
      page: "videos",
      listFilter: { q: "", page: 1, perPage: 40, sort: "date", direction: "desc" },
      listObjectFilter: {},
    });
  });

  it.each([
    {
      mode: "audios",
      name: "Saved Audio",
      find: mocks.audiosFindFiltered,
      item: { id: 201, title: "Audio result", files: [], tracks: [], performers: [], tags: [], groups: [] },
    },
    {
      mode: "texts",
      name: "Saved Text",
      find: mocks.textsFindFiltered,
      item: { id: 202, title: "Text result", files: [], performers: [], tags: [], groups: [] },
    },
  ])("renders filtered $mode rows and restores their saved list state", async ({ mode, name, find, item }) => {
    const onNavigate = vi.fn();
    mockHomePageContent.value = JSON.stringify([{ type: "saved", savedFilterId: 10 }]);
    mocks.savedFiltersGet.mockResolvedValue({
      id: 10,
      mode,
      name,
      findFilter: JSON.stringify({ q: "saved", sort: "date", direction: "asc" }),
      objectFilter: JSON.stringify({ organizedCriterion: { modifier: "EQUALS", value: true } }),
      uiOptions: JSON.stringify({ displayMode: "list" }),
    });
    find.mockResolvedValueOnce({ items: [item], totalCount: 1 });

    renderHomePage(onNavigate);

    expect(await screen.findByText(name)).toBeInTheDocument();
    expect(await screen.findByRole("link", { name: `${mode === "audios" ? "Audio" : "Text"} result` })).toHaveAttribute(
      "href",
      mode === "audios" ? "/audio/201" : "/text/202",
    );
    expect(find).toHaveBeenCalledWith({
      findFilter: expect.objectContaining({ q: "saved", page: 1, perPage: 25, sort: "date", direction: "asc" }),
      objectFilter: { organizedCriterion: { modifier: "EQUALS", value: true } },
    });
    fireEvent.click(screen.getByRole("link", { name: "View All" }));
    expect(onNavigate).toHaveBeenCalledWith({
      page: mode,
      listFilter: { q: "saved", page: 1, sort: "date", direction: "asc" },
      listObjectFilter: { organizedCriterion: { modifier: "EQUALS", value: true } },
      listView: "list",
    });
  });

  it("loads a derived-segment row with its saved display profile", async () => {
    const onNavigate = vi.fn();
    mockHomePageContent.value = JSON.stringify([{ type: "saved", savedFilterId: 11 }]);
    mocks.savedFiltersGet.mockResolvedValue({
      id: 11,
      mode: "segments",
      name: "Saved Spans",
      findFilter: JSON.stringify({ q: "span", sort: "updated_at", direction: "desc" }),
      objectFilter: JSON.stringify({
        rawKindCriterion: { modifier: "EQUALS", value: "chapter" },
        videoTagsCriterion: { modifier: "INCLUDES", value: [4], depth: -1 },
        derivedSpanQuery: { operator: "intersection", operands: [{ tagIds: [9], performerIds: [], faceIds: [] }] },
      }),
      uiOptions: JSON.stringify({ displayMode: "list", profileId: 7 }),
    });
    mocks.segmentSpansSearch.mockResolvedValueOnce({
      items: [
        {
          videoId: 21,
          videoTitle: "Video result",
          profileId: 7,
          span: { spanKey: "span-1", startSec: 2, endSec: 8, segmentIds: [31], tagName: "Span result" },
        },
      ],
      totalCount: 1,
      hasMore: false,
      page: 1,
      perPage: 25,
    });

    renderHomePage(onNavigate);

    expect(await screen.findByText("Saved Spans")).toBeInTheDocument();
    expect(await screen.findByRole("link", { name: /Tag #9/ })).toHaveAttribute(
      "href",
      expect.stringContaining("/video/21/span/span-1"),
    );
    expect(mocks.segmentSpansSearch).toHaveBeenCalledWith(
      expect.objectContaining({
        profile: 7,
        q: "span",
        kind: "chapter",
        page: 1,
        perPage: 25,
        videoTagIds: [4],
        videoTagDepth: -1,
        derivedQuery: expect.objectContaining({
          operator: "intersection",
          operands: [expect.objectContaining({ tagIds: [9] })],
        }),
      }),
    );
    fireEvent.click(screen.getByRole("link", { name: "View All" }));
    expect(onNavigate).toHaveBeenCalledWith(
      expect.objectContaining({ page: "segments", profileId: 7, listView: "list" }),
    );
  });

  it("names a saved derived query's cards after the query instead of its operator", async () => {
    mockHomePageContent.value = JSON.stringify([{ type: "saved", savedFilterId: 12 }]);
    mocks.tagGet.mockImplementation(async (id: number) => ({ id, name: id === 9 ? "Dancing" : "Singing" }));
    mocks.savedFiltersGet.mockResolvedValue({
      id: 12,
      mode: "segments",
      name: "Saved Query",
      findFilter: JSON.stringify({ sort: "updated_at", direction: "desc" }),
      objectFilter: JSON.stringify({
        derivedSpanQuery: {
          operator: "intersection",
          operands: [
            { kind: "tag", tagIds: [9], performerIds: [], faceIds: [] },
            { kind: "tag", tagIds: [10], performerIds: [], faceIds: [] },
          ],
        },
      }),
      uiOptions: JSON.stringify({ profileId: 7 }),
    });
    mocks.segmentSpansSearch.mockResolvedValueOnce({
      items: [
        {
          videoId: 21,
          videoTitle: "Video result",
          span: { spanKey: "span-1", startSec: 2, endSec: 8, segmentIds: [31, 32], kind: "intersection" },
        },
      ],
      totalCount: 1,
      hasMore: false,
      page: 1,
      perPage: 25,
    });

    renderHomePage(vi.fn());

    expect(await screen.findByRole("link", { name: /Dancing with Singing/ })).toBeInTheDocument();
    expect(screen.queryByText("intersection")).not.toBeInTheDocument();
  });

  it("loads raw segments and opens View All in raw mode", async () => {
    const onNavigate = vi.fn();
    mockHomePageContent.value = JSON.stringify([{ type: "saved", savedFilterId: 12 }]);
    mocks.savedFiltersGet.mockResolvedValue({
      id: 12,
      mode: "rawsegments",
      name: "Saved Raw Segments",
      findFilter: JSON.stringify({ sort: "random", direction: "asc" }),
      objectFilter: JSON.stringify({ rawTagsCriterion: { modifier: "INCLUDES", value: [5], depth: -1 } }),
      uiOptions: JSON.stringify({ displayMode: "grid" }),
    });
    mocks.segmentLibraryList.mockResolvedValueOnce({
      items: [{ id: 32, hostId: 22, hostTitle: "Video result", title: "Raw result", startSec: 3, endSec: 6 }],
      totalCount: 1,
      duration: 3,
      page: 1,
      perPage: 25,
    });

    renderHomePage(onNavigate);

    expect(await screen.findByText("Saved Raw Segments")).toBeInTheDocument();
    expect(await screen.findByRole("link", { name: /Raw result/ })).toHaveAttribute("href", "/segment/32");
    expect(mocks.segmentLibraryList).toHaveBeenCalledWith(
      expect.objectContaining({
        tagIds: "5",
        tagDepth: -1,
        page: 1,
        perPage: 25,
        sort: "random",
        direction: "asc",
        seed: expect.any(Number),
      }),
    );
    fireEvent.click(screen.getByRole("link", { name: "View All" }));
    expect(onNavigate).toHaveBeenCalledWith(expect.objectContaining({ page: "segments", segmentsView: "raw" }));
  });
});
