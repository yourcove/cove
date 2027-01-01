import { ConfirmationProvider } from "../components/ConfirmationProvider";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { Suspense, useEffect, useState } from "react";
import { beforeEach, describe, expect, it, onTestFinished, vi } from "vitest";
import { AppRoutes } from "../App";
import { getCarouselPageDestinations, getWidgetRevealScrollDelta, HomePage } from "../pages/HomePage";
import { prefetchDashboardPage } from "../pages/dashboardPageQuery";
import { navigateToUrl } from "../router/location";
import type { Route } from "../router/location";
import { RouteRegistryProvider } from "../router/RouteRegistry";
import { AudioQueueProvider, useAudioQueue } from "../state/AudioQueueContext";
import { TextQueueProvider, useTextQueue } from "../state/TextQueueContext";
import { VideoQueueProvider, useVideoQueue } from "../state/VideoQueueContext";

const { state, mocks } = vi.hoisted(() => ({
  state: {
    legacyContent: "[]",
    userId: "7",
    dashboardDefinitions: [] as Array<{
      id: string;
      label: string;
      extensionId: string;
      componentName: string;
      editorComponentName?: string;
      description?: string;
      allowMultiple: boolean;
      order: number;
      supportedPresentations?: Array<"flow" | "canvas">;
      defaultPresentation?: "flow" | "canvas";
    }>,
    extensionComponents: {} as Record<string, (props: any) => React.ReactNode>,
    extensionsLoaded: true,
    pagesAwaitingExtensions: [] as string[],
    savedFilters: [] as Array<{
      id: number;
      name: string;
      mode: string;
      findFilter: string;
      objectFilter: string;
      uiOptions: string;
    }>,
    dashboards: [] as Array<{
      id: number;
      name: string;
      isDefault: boolean;
      version: number;
      createdAt: string;
      updatedAt: string;
    }>,
    active: null as null | {
      id: number;
      name: string;
      isDefault: boolean;
      version: number;
      createdAt: string;
      updatedAt: string;
      widgets: Array<{
        instanceId: string;
        owner: string;
        widgetKey: string;
        label: string;
        configuration: unknown;
        presentation?: "flow" | "canvas";
      }>;
    },
  },
  mocks: {
    bootstrap: vi.fn(),
    list: vi.fn(),
    get: vi.fn(),
    view: vi.fn(),
    viewSavedFilters: [] as unknown[],
    create: vi.fn(),
    update: vi.fn(),
    duplicate: vi.fn(),
    delete: vi.fn(),
    videosFind: vi.fn(async (_request?: any): Promise<any> => ({ items: [], totalCount: 0 })),
    videoGet: vi.fn(async (id: number): Promise<any> => ({
      id,
      title: `Video #${id}`,
      files: [],
      tags: [],
      performers: [],
    })),
    imageGet: vi.fn(async (id: number): Promise<any> => ({ id, title: `Image #${id}` })),
    imagesFind: vi.fn(async (_request?: any): Promise<any> => ({ items: [], totalCount: 0 })),
    imagesFindFiltered: vi.fn(async (_request?: any): Promise<any> => ({ items: [], totalCount: 0 })),
    textGet: vi.fn(async (id: number): Promise<any> => ({ id, title: `Text #${id}` })),
    videosFindFiltered: vi.fn(async (_request?: any): Promise<any> => ({ items: [], totalCount: 0 })),
    audiosFind: vi.fn(async (_request?: any): Promise<any> => ({ items: [], totalCount: 0 })),
    textsFind: vi.fn(async (_request?: any): Promise<any> => ({ items: [], totalCount: 0 })),
    performersFind: vi.fn(async (_request?: any): Promise<any> => ({ items: [], totalCount: 0 })),
    segmentSpansSearch: vi.fn(async (_request?: any): Promise<any> => ({
      items: [],
      totalCount: 0,
      page: 1,
      perPage: 25,
    })),
    segmentSpansCount: vi.fn(async (_request?: any): Promise<any> => ({ totalCount: 0, duration: 0 })),
    groupsFind: vi.fn(async (): Promise<any> => ({ items: [], totalCount: 0 })),
    groupItemsPage: vi.fn(async (_groupId?: number, _filter?: { page?: number }): Promise<any> => ({
      items: [],
      totalCount: 0,
      page: 1,
      perPage: 12,
    })),
    groupGet: vi.fn(),
    groupsFindFiltered: vi.fn(),
    savedFilterGet: vi.fn(),
    savedFiltersList: vi.fn(),
  },
}));

vi.mock("../api/client", () => ({
  videos: {
    find: mocks.videosFind,
    findFiltered: mocks.videosFindFiltered,
    get: mocks.videoGet,
    getMany: (ids: number[]) => Promise.all(ids.map((id) => mocks.videoGet(id))),
    screenshotUrl: (id: number) => `/api/stream/video/${id}/screenshot`,
    streamUrl: (id: number) => `/api/stream/video/${id}`,
  },
  performers: { find: mocks.performersFind, findFiltered: vi.fn() },
  studios: { find: vi.fn(async () => ({ items: [], totalCount: 0 })), findFiltered: vi.fn() },
  tags: { find: vi.fn(async () => ({ items: [], totalCount: 0 })), findFiltered: vi.fn() },
  galleries: { find: vi.fn(async () => ({ items: [], totalCount: 0 })), findFiltered: vi.fn() },
  images: {
    get: mocks.imageGet,
    getMany: (ids: number[]) => Promise.all(ids.map((id) => mocks.imageGet(id))),
    find: mocks.imagesFind,
    findFiltered: mocks.imagesFindFiltered,
    thumbnailUrl: (id: number) => `/api/images/${id}/thumbnail`,
    imageUrl: (id: number) => `/api/images/${id}/image`,
  },
  audios: { find: mocks.audiosFind, findFiltered: vi.fn() },
  texts: { get: mocks.textGet, find: mocks.textsFind, findFiltered: vi.fn() },
  entityImages: { segmentCoverUrl: (id: number) => `/api/segments/${id}/cover` },
  groups: {
    find: mocks.groupsFind,
    findFiltered: mocks.groupsFindFiltered,
    get: mocks.groupGet,
    items: { list: vi.fn(async () => []), page: mocks.groupItemsPage },
  },
  savedFilters: { get: mocks.savedFilterGet, list: mocks.savedFiltersList },
  segmentSpans: { search: mocks.segmentSpansSearch, count: mocks.segmentSpansCount },
  dashboards: {
    bootstrap: mocks.bootstrap,
    list: mocks.list,
    get: mocks.get,
    view: mocks.view,
    create: mocks.create,
    update: mocks.update,
    duplicate: mocks.duplicate,
    setDefault: vi.fn(),
    delete: mocks.delete,
  },
}));

vi.mock("../hooks/useEntityEngagementBatch", () => ({
  useEntityEngagementBatch: () => ({ engagementById: new Map() }),
}));

// The dashboard renders the shared entity tiles; these stand-ins expose each tile's identity as a link.
vi.mock("../components/EntityCards", () => {
  const href = (route: any) =>
    route.page === "video-span" ? `/video/${route.id}/span/${route.spanKey}` : `/${route.page}/${route.id}`;
  const link = (label: string, route: any, onClick: () => void, actions?: React.ReactNode) => (
    <span data-result-item>
      <a
        data-result-open
        href={href(route)}
        onClick={(event) => {
          event.preventDefault();
          onClick();
        }}
      >
        {label}
      </a>
      {actions}
    </span>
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
    ImageTile: ({ image, onClick, onPreview }: any) =>
      link(
        image.title || "Image #" + image.id,
        { page: "image", id: image.id },
        onClick,
        onPreview ? (
          <button type="button" onClick={() => onPreview()}>
            Preview {image.title}
          </button>
        ) : null,
      ),
    FaceTile: ({ face, onClick }: any) => link(`Face #${face.id}`, { page: "face", id: face.id }, onClick),
    SegmentTile: ({ segment, route, label, eyebrow, onClick }: any) => (
      <div data-image-version={segment.updatedAt}>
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

// The lightbox stand-in lists what it was opened with.
vi.mock("../components/Lightbox", () => ({
  Lightbox: ({ images, initialIndex, onClose }: any) => (
    <div role="dialog" aria-label="Lightbox">
      <p>Showing {images[initialIndex]?.title}</p>
      <p>{images.length} queued</p>
      <button type="button" onClick={onClose}>
        Close lightbox
      </button>
    </div>
  ),
}));

vi.mock("../components/Rating", () => ({
  RatingBanner: () => null,
}));

vi.mock("../utils/userUiPreferences", () => ({
  readAuthenticatedUserHomePageContent: () => state.legacyContent,
}));

vi.mock("../extensions/ExtensionLoader", () => ({
  useExtensions: () => ({
    manifest: { dashboardWidgets: state.dashboardDefinitions, pages: [] },
    loaded: state.extensionsLoaded,
    extensionsSettling: !state.extensionsLoaded,
    isPageAwaitingExtensions: (page: string) => state.pagesAwaitingExtensions.includes(page),
    resolveComponent: (_extensionId: string, componentName: string) => state.extensionComponents[componentName],
    getExtensionRevision: () => 0,
    getPageOverride: () => undefined,
  }),
}));

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ permissions: [], user: { id: state.userId, kind: "user" }, hasPermission: () => true }),
}));

function summary(id: number, name: string, isDefault = false) {
  return { id, name, isDefault, version: 1, createdAt: "", updatedAt: "" };
}

function dashboard(
  id: number,
  name: string,
  isDefault = false,
  widgets: NonNullable<typeof state.active>["widgets"] = [],
) {
  return { ...summary(id, name, isDefault), widgets };
}

function renderHome(
  onNavigate = vi.fn(),
  dashboardId?: number,
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } }),
) {
  return {
    onNavigate,
    ...render(
      <QueryClientProvider client={client}>
        <ConfirmationProvider>
          <HomePage onNavigate={onNavigate} dashboardId={dashboardId} />
        </ConfirmationProvider>
      </QueryClientProvider>,
    ),
  };
}

function QueueProbe() {
  const queue = useVideoQueue();
  return (
    <div>
      <output aria-label="Queue position">
        {queue.queueLength > 0 ? `${queue.currentPosition}/${queue.queueLength}` : "none"}
      </output>
      <button type="button" onClick={() => void queue.goNext()}>
        Queue next
      </button>
    </div>
  );
}

function renderHomeWithQueue(onNavigate = vi.fn()) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return {
    onNavigate,
    ...render(
      <QueryClientProvider client={client}>
        <VideoQueueProvider>
          <HomePage onNavigate={onNavigate} />
          <QueueProbe />
        </VideoQueueProvider>
      </QueryClientProvider>,
    ),
  };
}

function videoPage(firstId: number, count: number) {
  return Array.from({ length: count }, (_, index) => ({
    id: firstId + index,
    title: `Queued video ${firstId + index}`,
    files: [],
    tags: [],
    performers: [],
  }));
}

function findCurrentDashboard(name: string) {
  return screen.findByRole("link", { name, current: "page" });
}

describe("HomePage dashboards", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    localStorage.clear();
    sessionStorage.clear();
    state.legacyContent = "[]";
    state.userId = "7";
    state.dashboardDefinitions = [];
    state.extensionComponents = {};
    state.extensionsLoaded = true;
    state.pagesAwaitingExtensions = [];
    state.savedFilters = [];
    state.dashboards = [summary(1, "Home", true)];
    state.active = dashboard(1, "Home", true);
    mocks.bootstrap.mockImplementation(async (widgets) => {
      if (state.dashboards.length === 0) {
        state.dashboards = [summary(1, "Home", true)];
        state.active = dashboard(1, "Home", true, widgets ?? []);
      }
      return state.active;
    });
    mocks.list.mockImplementation(async () => state.dashboards);
    // The view endpoint answers what list + get answered, so tests can keep steering those.
    mocks.viewSavedFilters = [];
    mocks.view.mockImplementation(async (id?: number) => {
      const list = (await mocks.list()) as Array<{ id: number; isDefault: boolean }>;
      const fallback = list.find((item) => item.isDefault) ?? list[0];
      const requested = id == null ? fallback : list.find((item) => item.id === id);
      const shown = requested ?? fallback;
      return {
        dashboards: list,
        dashboard: shown ? await mocks.get(shown.id) : null,
        requestedFound: requested != null,
        savedFilters: mocks.viewSavedFilters,
      };
    });
    mocks.get.mockImplementation(async (id: number) => {
      if (state.active?.id === id) return state.active;
      throw new Error("Dashboard not found");
    });
    mocks.create.mockImplementation(async (name: string) => dashboard(2, name));
    mocks.update.mockImplementation(async (_id: number, request: { name: string }) => ({
      ...state.active!,
      name: request.name,
    }));
    mocks.savedFilterGet.mockImplementation(async () => ({
      id: 5,
      name: `Filter ${state.userId}`,
      mode: "videos",
      findFilter: "{}",
      objectFilter: "{}",
      uiOptions: "{}",
    }));
    mocks.savedFiltersList.mockImplementation(async () => state.savedFilters);
    mocks.videosFind.mockImplementation(async () => ({ items: [], totalCount: 0 }));
    mocks.imagesFind.mockImplementation(async () => ({ items: [], totalCount: 0 }));
    mocks.imagesFindFiltered.mockImplementation(async () => ({ items: [], totalCount: 0 }));
    mocks.videosFindFiltered.mockImplementation(async () => ({ items: [], totalCount: 0 }));
    mocks.performersFind.mockImplementation(async () => ({ items: [], totalCount: 0 }));
    mocks.segmentSpansSearch.mockImplementation(async () => ({ items: [], totalCount: 0, page: 1, perPage: 25 }));
    mocks.segmentSpansCount.mockImplementation(async () => ({ totalCount: 0, duration: 0 }));
    mocks.groupsFind.mockImplementation(async () => ({ items: [], totalCount: 0 }));
    mocks.groupItemsPage.mockImplementation(async () => ({ items: [], totalCount: 0, page: 1, perPage: 12 }));
    mocks.groupsFindFiltered.mockImplementation(async () => ({
      items: [{ id: 3, name: "Continue Watching", kind: "dynamic", querySourceKey: "continue-watching" }],
      totalCount: 1,
    }));
    mocks.groupGet.mockImplementation(async (id: number) =>
      id === 3
        ? { id, name: "Continue Watching", kind: "dynamic", querySourceKey: "continue-watching" }
        : { id, name: "Weekend queue", kind: "dynamic" },
    );
    mocks.delete.mockImplementation(async (id: number) => {
      state.dashboards = state.dashboards
        .filter((item) => item.id !== id)
        .map((item) => ({ ...item, isDefault: true }));
      const fallback = state.dashboards[0];
      state.active = fallback ? dashboard(fallback.id, fallback.name, true) : null;
    });

    class ResizeObserverMock {
      observe() {}
      unobserve() {}
      disconnect() {}
    }
    vi.stubGlobal("ResizeObserver", ResizeObserverMock);
    vi.stubGlobal("scrollBy", vi.fn());
  });

  it("bootstraps the first dashboard from the legacy home-page layout", async () => {
    state.dashboards = [];
    state.legacyContent = JSON.stringify([
      { type: "continueWatching" },
      { type: "custom", mode: "videos", sortBy: "created_at", direction: "desc", header: "Recently Added Videos" },
    ]);

    renderHome();

    await waitFor(() => expect(mocks.bootstrap).toHaveBeenCalledOnce());
    expect(mocks.bootstrap).toHaveBeenCalledWith([
      expect.objectContaining({
        owner: "cove.core",
        widgetKey: "collection",
        label: "Continue Watching",
        configuration: { source: "group", groupId: 3 },
      }),
      expect.objectContaining({
        owner: "cove.core",
        widgetKey: "collection",
        label: "Recently Added Videos",
        configuration: {
          source: "premade",
          mode: "videos",
          sortBy: "created_at",
          direction: "desc",
          header: "Recently Added Videos",
        },
      }),
    ]);
  });

  it("skips the bootstrap payload and its group lookup once the account has a dashboard", async () => {
    state.legacyContent = JSON.stringify([{ type: "continueWatching" }]);

    renderHome();

    await waitFor(() => expect(mocks.get).toHaveBeenCalledWith(1));
    expect(mocks.bootstrap).not.toHaveBeenCalled();
    expect(mocks.groupsFindFiltered).not.toHaveBeenCalled();
  });

  it("gives legacy saved-filter widgets an identifying fallback label", async () => {
    state.dashboards = [];
    state.legacyContent = JSON.stringify([{ type: "continueWatching" }, { type: "saved", savedFilterId: 42 }]);

    renderHome();

    await waitFor(() => expect(mocks.bootstrap).toHaveBeenCalledOnce());
    expect(mocks.bootstrap).toHaveBeenCalledWith([
      expect.objectContaining({ configuration: { source: "group", groupId: 3 } }),
      expect.objectContaining({
        owner: "cove.core",
        widgetKey: "collection",
        label: "Saved filter #42",
        configuration: { source: "saved", savedFilterId: 42 },
      }),
    ]);
  });

  it("switches non-default dashboards through their stable URL", async () => {
    state.dashboards = [summary(1, "Home", true), summary(2, "Research")];
    const { onNavigate } = renderHome();

    const research = await screen.findByRole("link", { name: "Research" });
    expect(await findCurrentDashboard("Home")).toHaveAttribute("href", "/");
    expect(research).toHaveAttribute("href", "/dashboard/2");
    expect(research).not.toHaveAttribute("aria-current");
    expect(screen.queryByRole("heading", { name: "Cove" })).not.toBeInTheDocument();
    expect(screen.getByRole("heading", { level: 1, name: "Home" })).toBeInTheDocument();

    fireEvent.click(await findCurrentDashboard("Home"));
    expect(onNavigate).not.toHaveBeenCalled();

    fireEvent.click(research);
    expect(onNavigate).toHaveBeenCalledWith({ page: "dashboard", id: 2 });
  });

  it("fades the switcher edges that have dashboards scrolled out of view", async () => {
    state.dashboards = [summary(1, "Home", true), summary(2, "Research"), summary(3, "Archive")];
    renderHome();

    const nav = await screen.findByRole("navigation", { name: "Dashboards" });
    expect(nav).not.toHaveAttribute("data-fade-start");
    expect(nav).not.toHaveAttribute("data-fade-end");

    Object.defineProperty(nav, "clientWidth", { configurable: true, value: 200 });
    Object.defineProperty(nav, "scrollWidth", { configurable: true, value: 300 });
    fireEvent.scroll(nav);
    expect(nav).not.toHaveAttribute("data-fade-start");
    expect(nav).toHaveAttribute("data-fade-end");

    nav.scrollLeft = 50;
    fireEvent.scroll(nav);
    expect(nav).toHaveAttribute("data-fade-start");
    expect(nav).toHaveAttribute("data-fade-end");

    nav.scrollLeft = 100;
    fireEvent.scroll(nav);
    expect(nav).toHaveAttribute("data-fade-start");
    expect(nav).not.toHaveAttribute("data-fade-end");
  });

  it("scrolls the current dashboard clear of the switcher's edge", async () => {
    onTestFinished(() => {
      vi.restoreAllMocks();
    });
    // Each name is 100px wide and starts every 100px; the nav shows 200px of them.
    const layout = (element: HTMLElement) => {
      const index = ["Home", "Research", "Archive", "Later"].indexOf(element.textContent ?? "");
      return element.tagName === "A" && index >= 0 ? { offsetLeft: index * 100, offsetWidth: 100 } : null;
    };
    vi.spyOn(HTMLElement.prototype, "offsetLeft", "get").mockImplementation(function (this: HTMLElement) {
      return layout(this)?.offsetLeft ?? 0;
    });
    vi.spyOn(HTMLElement.prototype, "offsetWidth", "get").mockImplementation(function (this: HTMLElement) {
      return layout(this)?.offsetWidth ?? 0;
    });
    vi.spyOn(HTMLElement.prototype, "clientWidth", "get").mockReturnValue(200);
    const getComputedStyle = window.getComputedStyle.bind(window);
    vi.spyOn(window, "getComputedStyle").mockImplementation((element, pseudo) => {
      const style = getComputedStyle(element, pseudo);
      if (element.tagName === "NAV") Object.defineProperty(style, "scrollPaddingLeft", { value: "32px" });
      return style;
    });
    state.dashboards = [summary(1, "Home", true), summary(2, "Research"), summary(3, "Archive"), summary(4, "Later")];
    state.active = dashboard(3, "Archive");

    renderHome(vi.fn(), 3);

    await findCurrentDashboard("Archive");
    // Archive spans 200–300px; with 32px kept clear it needs to end at 332px of a 200px view.
    expect(screen.getByRole("navigation", { name: "Dashboards" }).scrollLeft).toBe(132);
  });

  it("falls back to the default dashboard when a requested dashboard is missing", async () => {
    const { onNavigate } = renderHome(vi.fn(), 404);

    await waitFor(() => expect(onNavigate).toHaveBeenCalledWith({ page: "home" }));
    expect(await findCurrentDashboard("Home")).toBeInTheDocument();
  });

  it("keeps an anonymous standard dashboard read-only", async () => {
    state.legacyContent = JSON.stringify([
      { type: "custom", mode: "videos", sortBy: "date", direction: "desc", header: "Recent Videos" },
    ]);
    mocks.list.mockRejectedValueOnce(new Error("API Error 401: unauthorized"));

    renderHome();

    expect(await findCurrentDashboard("Standard")).toHaveAttribute("href", "/");
    expect(screen.queryByRole("button", { name: /Customize/ })).not.toBeInTheDocument();
  });

  it("does not reuse one user's personal dashboard cache for another user", async () => {
    const client = new QueryClient({
      defaultOptions: { queries: { retry: false, staleTime: 30_000 }, mutations: { retry: false } },
    });
    const first = renderHome(vi.fn(), undefined, client);
    expect(await findCurrentDashboard("Home")).toBeInTheDocument();
    first.unmount();

    state.userId = "8";
    state.dashboards = [summary(2, "Second Home", true)];
    state.active = dashboard(2, "Second Home", true);
    renderHome(vi.fn(), undefined, client);

    expect(await findCurrentDashboard("Second Home")).toBeInTheDocument();
    expect(mocks.get).toHaveBeenLastCalledWith(2);
  });

  it("does not reuse personal widget queries when accounts share entity ids", async () => {
    const widgets = [
      {
        instanceId: "continue",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Continue Watching",
        configuration: { source: "group", groupId: 3 },
      },
      {
        instanceId: "saved",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Saved",
        configuration: { source: "saved", savedFilterId: 5 },
      },
    ];
    state.active = dashboard(1, "Home", true, widgets);
    const client = new QueryClient({
      defaultOptions: { queries: { retry: false, staleTime: 30_000 }, mutations: { retry: false } },
    });
    const first = renderHome(vi.fn(), undefined, client);
    await waitFor(() => expect(mocks.savedFilterGet).toHaveBeenCalledTimes(1));
    await waitFor(() => expect(mocks.groupGet).toHaveBeenCalledTimes(1));
    first.unmount();

    state.userId = "8";
    state.active = dashboard(1, "Home", true, widgets);
    renderHome(vi.fn(), undefined, client);

    await waitFor(() => expect(mocks.savedFilterGet).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(mocks.groupGet).toHaveBeenCalledTimes(2));
  });

  it("starts a saved-filter row from the filter the dashboard view carried, without fetching it again", async () => {
    mocks.viewSavedFilters = [
      { id: 5, name: "Embedded filter", mode: "videos", findFilter: "{}", objectFilter: "{}", uiOptions: "{}" },
    ];
    mocks.videosFind.mockResolvedValue({
      items: [{ id: 101, title: "Embedded video", files: [], tags: [], performers: [] }],
      totalCount: 1,
    });
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "saved",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Saved",
        configuration: { source: "saved", savedFilterId: 5 },
      },
    ]);

    // As in the app, whose queries stay fresh for 30 seconds.
    renderHome(
      vi.fn(),
      undefined,
      new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 } } }),
    );

    expect(await screen.findByText("Embedded video")).toBeInTheDocument();
    expect(mocks.view).toHaveBeenCalledTimes(1);
    expect(mocks.savedFilterGet).not.toHaveBeenCalled();
  });

  it("applies the combined conditions of a saved image filter", async () => {
    const filterExpression = { operator: "OR", children: [{ filter: { organized: true } }] };
    mocks.viewSavedFilters = [
      {
        id: 5,
        name: "Image filter",
        mode: "images",
        findFilter: "{}",
        objectFilter: JSON.stringify({ _filterExpression: filterExpression }),
        uiOptions: "{}",
      },
    ];
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "saved",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Saved",
        configuration: { source: "saved", savedFilterId: 5 },
      },
    ]);
    renderHome(vi.fn());

    await waitFor(() =>
      expect(mocks.imagesFindFiltered).toHaveBeenCalledWith(
        expect.objectContaining({ objectFilter: {}, filterExpression }),
      ),
    );
  });

  it("queues the audios of a saved-filter row", async () => {
    mocks.viewSavedFilters = [
      { id: 5, name: "Audio filter", mode: "audios", findFilter: "{}", objectFilter: "{}", uiOptions: "{}" },
    ];
    mocks.audiosFind.mockResolvedValue({
      items: [101, 102].map((id) => ({ id, title: `Audio ${id}`, files: [], tags: [], performers: [] })),
      totalCount: 2,
    });
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "saved",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Saved",
        configuration: { source: "saved", savedFilterId: 5 },
      },
    ]);
    const onNavigate = vi.fn();
    function Position() {
      const { currentPosition, queueLength } = useAudioQueue();
      return <output>{`Audio queue ${currentPosition}/${queueLength}`}</output>;
    }
    render(
      <QueryClientProvider
        client={new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 } } })}
      >
        <RouteRegistryProvider>
          <ConfirmationProvider>
            <AudioQueueProvider>
              <HomePage onNavigate={onNavigate} />
              <Position />
            </AudioQueueProvider>
          </ConfirmationProvider>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    fireEvent.click(await screen.findByText("Audio 102"));
    expect(screen.getByText("Audio queue 2/2")).toBeInTheDocument();
    expect(onNavigate).toHaveBeenCalledWith({ page: "audio", id: 102 });
  });

  it("queues the texts of a saved-filter row", async () => {
    mocks.viewSavedFilters = [
      { id: 5, name: "Text filter", mode: "texts", findFilter: "{}", objectFilter: "{}", uiOptions: "{}" },
    ];
    mocks.textsFind.mockResolvedValue({
      items: [101, 102].map((id) => ({ id, title: `Text ${id}`, files: [], tags: [], performers: [] })),
      totalCount: 2,
    });
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "saved",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Saved",
        configuration: { source: "saved", savedFilterId: 5 },
      },
    ]);
    const onNavigate = vi.fn();
    function Position() {
      const { currentPosition, queueLength } = useTextQueue();
      return <output>{`Text queue ${currentPosition}/${queueLength}`}</output>;
    }
    render(
      <QueryClientProvider
        client={new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 } } })}
      >
        <RouteRegistryProvider>
          <ConfirmationProvider>
            <TextQueueProvider>
              <HomePage onNavigate={onNavigate} />
              <Position />
            </TextQueueProvider>
          </ConfirmationProvider>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    fireEvent.click(await screen.findByText("Text 102"));
    expect(screen.getByText("Text queue 2/2")).toBeInTheDocument();
    expect(onNavigate).toHaveBeenCalledWith({ page: "text", id: 102 });
  });

  it("joins a dashboard prefetch that sign-in started instead of loading the dashboard again", async () => {
    let answer!: () => void;
    const answered = new Promise<void>((resolve) => (answer = resolve));
    const viewImplementation = mocks.view.getMockImplementation()!;
    mocks.view.mockImplementation(async (id?: number) => {
      await answered;
      return viewImplementation(id);
    });
    const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 } } });

    prefetchDashboardPage(client, "user:7");
    renderHome(vi.fn(), undefined, client);
    answer();

    expect(await screen.findByRole("heading", { level: 1, name: "Home" })).toBeInTheDocument();
    expect(mocks.view).toHaveBeenCalledTimes(1);
  });

  it("never creates a dashboard from a prefetch, and creates it once the page renders", async () => {
    state.dashboards = [];
    const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 } } });

    prefetchDashboardPage(client, "user:7");
    await waitFor(() => expect(client.getQueryState(["dashboard-page", "user:7", "default"])?.status).toBe("error"));
    expect(mocks.bootstrap).not.toHaveBeenCalled();
    expect(mocks.view).toHaveBeenCalledTimes(1);

    renderHome(vi.fn(), undefined, client);

    expect(await screen.findByRole("heading", { level: 1, name: "Home" })).toBeInTheDocument();
    expect(mocks.bootstrap).toHaveBeenCalledOnce();
  });

  it("creates the first dashboard when the page joins a prefetch still in flight", async () => {
    state.dashboards = [];
    let answer!: () => void;
    const answered = new Promise<void>((resolve) => (answer = resolve));
    const viewImplementation = mocks.view.getMockImplementation()!;
    mocks.view.mockImplementation(async (id?: number) => {
      await answered;
      return viewImplementation(id);
    });
    const client = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 } } });

    prefetchDashboardPage(client, "user:7");
    renderHome(vi.fn(), undefined, client);
    await waitFor(() =>
      expect(
        client
          .getQueryCache()
          .find({ queryKey: ["dashboard-page", "user:7", "default"] })
          ?.getObserversCount(),
      ).toBe(1),
    );
    answer();

    expect(await screen.findByRole("heading", { level: 1, name: "Home" })).toBeInTheDocument();
    expect(mocks.bootstrap).toHaveBeenCalledOnce();
    expect(screen.queryByText(/created when the page that shows it renders/)).not.toBeInTheDocument();
  });

  it("still fetches a saved filter the dashboard view left out", async () => {
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "saved",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Saved",
        configuration: { source: "saved", savedFilterId: 5 },
      },
    ]);

    renderHome();

    await waitFor(() => expect(mocks.savedFilterGet).toHaveBeenCalledWith(5));
  });

  it("shows and retries a failed built-in collection widget", async () => {
    mocks.videosFind.mockRejectedValueOnce(new Error("Collection request failed"));
    mocks.videosFind.mockResolvedValueOnce({
      items: [{ id: 101, title: "Recovered video", files: [], tags: [], performers: [] }],
      totalCount: 1,
    });
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "collection",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Recent videos",
        configuration: {
          source: "premade",
          mode: "videos",
          sortBy: "date",
          direction: "desc",
          header: "Recent videos",
        },
      },
    ]);

    renderHome();

    expect(await screen.findByRole("alert")).toHaveTextContent("Recent videos could not be loaded");
    fireEvent.click(screen.getByRole("button", { name: "Retry Recent videos" }));

    expect(await screen.findByText("Recovered video")).toBeInTheDocument();
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });

  it("queues a built-in video row's whole query when one of its videos is opened", async () => {
    mocks.videosFind.mockResolvedValueOnce({ items: videoPage(100, 25), totalCount: 30 });
    mocks.videosFind.mockResolvedValueOnce({ items: videoPage(125, 5), totalCount: 30 });
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "collection",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Recent videos",
        configuration: {
          source: "premade",
          mode: "videos",
          sortBy: "date",
          direction: "desc",
          header: "Recent videos",
        },
      },
    ]);

    const { onNavigate } = renderHomeWithQueue();
    fireEvent.click(await screen.findByRole("link", { name: /Queued video 124/ }));

    expect(onNavigate).toHaveBeenCalledWith({ page: "video", id: 124 });
    expect(screen.getByRole("status", { name: "Queue position" })).toHaveTextContent("25/30");
    fireEvent.click(screen.getByRole("button", { name: "Queue next" }));
    await waitFor(() =>
      expect(mocks.videosFind).toHaveBeenLastCalledWith(
        expect.objectContaining({ page: 2, perPage: 25, sort: "date", direction: "desc" }),
      ),
    );
    await waitFor(() => expect(screen.getByRole("status", { name: "Queue position" })).toHaveTextContent("26/30"));
  });

  it("queues a saved video filter's later pages with the same object filter", async () => {
    const objectFilter = { tags: { value: [7], modifier: "INCLUDES" } };
    const savedFilter = {
      id: 5,
      name: "Tagged videos",
      mode: "videos",
      findFilter: JSON.stringify({ sort: "title", direction: "asc" }),
      objectFilter: JSON.stringify(objectFilter),
      uiOptions: "{}",
    };
    mocks.viewSavedFilters = [savedFilter];
    mocks.savedFilterGet.mockImplementation(async () => savedFilter);
    mocks.videosFindFiltered.mockImplementation(async ({ findFilter }: { findFilter: { page?: number } }) =>
      findFilter.page === 2
        ? { items: videoPage(225, 1), totalCount: 26 }
        : { items: videoPage(200, 25), totalCount: 26 },
    );
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "saved",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Saved",
        configuration: { source: "saved", savedFilterId: 5 },
      },
    ]);

    renderHomeWithQueue();
    fireEvent.click(await screen.findByRole("link", { name: /Queued video 224/ }));

    expect(screen.getByRole("status", { name: "Queue position" })).toHaveTextContent("25/26");
    fireEvent.click(screen.getByRole("button", { name: "Queue next" }));
    await waitFor(() =>
      expect(mocks.videosFindFiltered).toHaveBeenLastCalledWith({
        findFilter: expect.objectContaining({ page: 2, perPage: 25, sort: "title", direction: "asc" }),
        objectFilter,
      }),
    );
    await waitFor(() => expect(screen.getByRole("status", { name: "Queue position" })).toHaveTextContent("26/26"));
  });

  it("pages a saved random video filter like its row, keeping the row's seed", async () => {
    const savedFilter = {
      id: 5,
      name: "Random videos",
      mode: "videos",
      // The row always shows the first 25, whatever page and size the saved filter last used.
      findFilter: JSON.stringify({ sort: "random", direction: "asc", page: 3, perPage: 40 }),
      objectFilter: "{}",
      uiOptions: "{}",
    };
    mocks.viewSavedFilters = [savedFilter];
    mocks.savedFilterGet.mockImplementation(async () => savedFilter);
    mocks.videosFind.mockImplementation(async (filter: { page?: number }) =>
      filter.page === 2 ? { items: videoPage(325, 1), totalCount: 26 } : { items: videoPage(300, 25), totalCount: 26 },
    );
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "saved",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Saved",
        configuration: { source: "saved", savedFilterId: 5 },
      },
    ]);

    renderHomeWithQueue();
    fireEvent.click(await screen.findByRole("link", { name: /Queued video 324/ }));

    expect(screen.getByRole("status", { name: "Queue position" })).toHaveTextContent("25/26");
    const rowSeed = (mocks.videosFind.mock.calls.at(-1) as unknown as [{ seed?: number }])[0].seed;
    expect(rowSeed).toEqual(expect.any(Number));
    fireEvent.click(screen.getByRole("button", { name: "Queue next" }));
    await waitFor(() =>
      expect(mocks.videosFind).toHaveBeenLastCalledWith(
        expect.objectContaining({ page: 2, perPage: 25, sort: "random", seed: rowSeed }),
      ),
    );
    expect(mocks.videosFindFiltered).not.toHaveBeenCalled();
  });

  it("leaves the play queue alone when a saved filter row is not videos", async () => {
    const savedFilter = {
      id: 5,
      name: "Performers",
      mode: "performers",
      findFilter: "{}",
      objectFilter: "{}",
      uiOptions: "{}",
    };
    mocks.viewSavedFilters = [savedFilter];
    mocks.savedFilterGet.mockImplementation(async () => savedFilter);
    mocks.performersFind.mockResolvedValue({ items: [{ id: 41, name: "Queued performer" }], totalCount: 1 });
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "saved",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Saved",
        configuration: { source: "saved", savedFilterId: 5 },
      },
    ]);

    const { onNavigate } = renderHomeWithQueue();
    fireEvent.click(await screen.findByRole("link", { name: /Queued performer/ }));

    expect(onNavigate).toHaveBeenCalledWith({ page: "performer", id: 41 });
    expect(screen.getByRole("status", { name: "Queue position" })).toHaveTextContent("none");
  });

  it("shows how many videos a row's query matches beside its title", async () => {
    mocks.videosFind.mockResolvedValue({ items: videoPage(100, 25), totalCount: 30961 });
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "collection",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Recent videos",
        configuration: {
          source: "premade",
          mode: "videos",
          sortBy: "date",
          direction: "desc",
          header: "Recent videos",
        },
      },
    ]);

    renderHome();

    const heading = await screen.findByRole("heading", { name: "Recent videos" });
    const label = `${(30961).toLocaleString()} matches`;
    expect(await within(heading.parentElement!).findByTitle(label)).toHaveTextContent(label);
  });

  it("shows a group row's total items rather than the page it shows", async () => {
    // Only the first page holds an item; repeating it on later pages would duplicate it in the row.
    mocks.groupItemsPage.mockImplementation(async (_groupId, filter) => ({
      items:
        (filter?.page ?? 1) === 1
          ? [
              {
                id: 1,
                groupId: 9,
                orderIndex: 0,
                kind: "video",
                videoId: 501,
                hostType: "video",
                hostId: 501,
                videoTitle: "Grouped video",
              },
            ]
          : [],
      totalCount: 40,
      page: filter?.page ?? 1,
      perPage: 25,
    }));
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "group",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Weekend queue",
        configuration: { source: "group", groupId: 9 },
      },
    ]);

    renderHome();

    const heading = await screen.findByRole("heading", { name: "Weekend queue" });
    expect(await within(heading.parentElement!).findByTitle("40 items")).toHaveTextContent("40 items");
  });

  it("leaves a segment row whose search stopped early uncounted rather than resolving every span", async () => {
    const savedFilter = {
      id: 5,
      name: "Tagged segments",
      mode: "segments",
      findFilter: "{}",
      objectFilter: "{}",
      uiOptions: JSON.stringify({ profileId: 2 }),
    };
    mocks.viewSavedFilters = [savedFilter];
    mocks.savedFilterGet.mockImplementation(async () => savedFilter);
    // Only the first page holds a span; repeating it on later pages would duplicate it in the row.
    mocks.segmentSpansSearch.mockImplementation(async (request) => {
      const page = request?.page ?? 1;
      return {
        items:
          page === 1
            ? [
                {
                  videoId: 601,
                  videoTitle: "Spanned video",
                  profileId: 2,
                  span: {
                    spanKey: "s1",
                    hostType: "video",
                    hostId: 601,
                    startSec: 10,
                    endSec: 20,
                    collapsedToInstant: false,
                    segmentIds: [9],
                  },
                },
              ]
            : [],
        totalCount: -1,
        hasMore: page === 1,
        page,
        perPage: 25,
      };
    });
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "saved",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Saved",
        configuration: { source: "saved", savedFilterId: 5 },
      },
    ]);

    renderHome();

    const heading = await screen.findByRole("heading", { name: "Tagged segments" });
    expect(await screen.findByText(/Spanned video/)).toBeInTheDocument();
    expect(within(heading.parentElement!).queryByText(/match/)).not.toBeInTheDocument();
    expect(mocks.segmentSpansCount).not.toHaveBeenCalled();
  });

  it("versions a segment card's image by its segment, not its video", async () => {
    const savedFilter = {
      id: 5,
      name: "Highlights",
      mode: "segments",
      findFilter: "{}",
      objectFilter: "{}",
      uiOptions: JSON.stringify({ profileId: 2 }),
    };
    mocks.viewSavedFilters = [savedFilter];
    mocks.savedFilterGet.mockImplementation(async () => savedFilter);
    mocks.segmentSpansSearch.mockResolvedValue({
      items: [
        {
          videoId: 601,
          videoTitle: "Spanned video",
          videoUpdatedAt: "2026-08-01T00:00:00Z",
          coverVersion: "2026-10-23T06:00:00Z",
          profileId: 2,
          span: {
            spanKey: "s1",
            hostType: "video",
            hostId: 601,
            startSec: 10,
            endSec: 20,
            collapsedToInstant: false,
            segmentIds: [9],
          },
        },
      ],
      totalCount: 1,
      page: 1,
      perPage: 25,
    });
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "saved",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Saved",
        configuration: { source: "saved", savedFilterId: 5 },
      },
    ]);

    const { container } = renderHome();

    await screen.findByText(/Spanned video/);
    expect(container.querySelector("[data-image-version]")).toHaveAttribute(
      "data-image-version",
      "2026-10-23T06:00:00Z",
    );
  });

  it("skips the span count when a segment search already counted its matches", async () => {
    const savedFilter = {
      id: 5,
      name: "Counted segments",
      mode: "segments",
      findFilter: "{}",
      objectFilter: "{}",
      uiOptions: JSON.stringify({ profileId: 2 }),
    };
    mocks.viewSavedFilters = [savedFilter];
    mocks.savedFilterGet.mockImplementation(async () => savedFilter);
    mocks.segmentSpansSearch.mockResolvedValue({
      items: [
        {
          videoId: 601,
          profileId: 2,
          span: {
            spanKey: "s1",
            hostType: "video",
            hostId: 601,
            startSec: 10,
            endSec: 20,
            collapsedToInstant: false,
            segmentIds: [9],
          },
        },
      ],
      totalCount: 1,
      page: 1,
      perPage: 25,
    });
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "saved",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Saved",
        configuration: { source: "saved", savedFilterId: 5 },
      },
    ]);

    renderHome();

    const heading = await screen.findByRole("heading", { name: "Counted segments" });
    expect(await within(heading.parentElement!).findByTitle("1 match")).toHaveTextContent("1 match");
    expect(mocks.segmentSpansCount).not.toHaveBeenCalled();
  });

  it("shows and retries a failed Continue Watching widget", async () => {
    mocks.groupGet.mockRejectedValueOnce(new Error("Continue Watching request failed"));
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "continue",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Continue Watching",
        configuration: { source: "group", groupId: 3 },
      },
    ]);

    renderHome();

    expect(await screen.findByRole("alert")).toHaveTextContent("Continue Watching could not be loaded");
    fireEvent.click(screen.getByRole("button", { name: "Retry Continue Watching" }));

    await waitFor(() => expect(screen.queryByRole("alert")).not.toBeInTheDocument());
    expect(mocks.groupGet).toHaveBeenCalledTimes(2);
    expect(mocks.groupGet).toHaveBeenLastCalledWith(3);
  });

  it("shows and retries a failed Continue Watching item request", async () => {
    mocks.groupItemsPage.mockRejectedValueOnce(new Error("Continue Watching items failed"));
    mocks.groupItemsPage.mockResolvedValueOnce({ items: [], totalCount: 0, page: 1, perPage: 12 });
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "continue",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Continue Watching",
        configuration: { source: "group", groupId: 3 },
      },
    ]);

    renderHome();

    expect(await screen.findByRole("alert")).toHaveTextContent("Continue Watching could not be loaded");
    fireEvent.click(screen.getByRole("button", { name: "Retry Continue Watching" }));

    await waitFor(() => expect(screen.queryByRole("alert")).not.toBeInTheDocument());
    expect(mocks.groupItemsPage).toHaveBeenCalledTimes(2);
  });

  it("identifies a successfully empty saved filter only while editing", async () => {
    let resolveItems!: (value: { items: never[]; totalCount: number }) => void;
    mocks.savedFilterGet.mockRejectedValueOnce(new Error("Saved filter request failed"));
    mocks.savedFilterGet.mockResolvedValue({
      id: 5,
      name: "Warnings",
      mode: "videos",
      findFilter: "{}",
      objectFilter: "{}",
      uiOptions: "{}",
    });
    mocks.videosFind.mockImplementationOnce(
      () =>
        new Promise((resolve) => {
          resolveItems = resolve;
        }),
    );
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "saved",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Saved filter",
        configuration: { source: "saved", savedFilterId: 5 },
      },
    ]);

    renderHome();

    expect(await screen.findByRole("alert")).toHaveTextContent("Saved filter #5 could not be loaded");
    fireEvent.click(screen.getByRole("button", { name: "Retry Saved filter #5" }));

    await waitFor(() => expect(mocks.savedFilterGet).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(mocks.videosFind).toHaveBeenCalledOnce());
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: /Customize/ }));
    expect(screen.getByRole("heading", { name: "Warnings" })).toBeInTheDocument();
    expect(screen.queryByText("No matching entities.")).not.toBeInTheDocument();

    await act(async () => resolveItems({ items: [], totalCount: 0 }));
    expect(await screen.findByText("No matching entities.")).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Warnings" })).toBeInTheDocument();
    expect(screen.getByText("Saved filter", { selector: "span" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Configure/ })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Remove/ })).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Cancel" }));
    await waitFor(() => expect(screen.queryByRole("heading", { name: "Warnings" })).not.toBeInTheDocument());
    expect(screen.queryByText("No matching entities.")).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: /Customize/ }));
    expect(await screen.findByText("No matching entities.")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: /Remove/ }));
    expect(screen.queryByRole("heading", { name: "Warnings" })).not.toBeInTheDocument();
    expect(screen.queryByText("No matching entities.")).not.toBeInTheDocument();
  });

  it("removes a deleted saved filter widget without exposing the API response", async () => {
    mocks.savedFilterGet.mockRejectedValueOnce(
      new Error(
        'API Error 404: {"type":"https://tools.ietf.org/html/rfc9110#section-15.5.5","title":"Not Found","status":404}',
      ),
    );
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "saved",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Review queue",
        configuration: { source: "saved", savedFilterId: 5 },
      },
    ]);
    mocks.update.mockImplementationOnce(
      async (_id: number, request: { name: string; widgets: NonNullable<typeof state.active>["widgets"] }) => {
        state.active = { ...state.active!, name: request.name, version: 2, widgets: request.widgets };
        return state.active;
      },
    );

    renderHome();

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("Review queue is unavailable");
    expect(alert).toHaveTextContent("The saved filter was deleted.");
    expect(alert).not.toHaveTextContent("API Error");
    expect(screen.queryByRole("button", { name: "Retry Review queue" })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Remove Review queue" }));

    await waitFor(() =>
      expect(mocks.update).toHaveBeenCalledWith(1, {
        name: "Home",
        expectedVersion: 1,
        widgets: [],
      }),
    );
    await waitFor(() => expect(screen.queryByRole("button", { name: "Remove Review queue" })).not.toBeInTheDocument());
  });

  it("preserves concurrent dashboard changes when removing a deleted saved filter widget", async () => {
    mocks.savedFilterGet.mockRejectedValue(new Error("API Error 404: Not Found"));
    const missingWidget = {
      instanceId: "saved",
      owner: "cove.core",
      widgetKey: "collection",
      label: "Review queue",
      configuration: { source: "saved", savedFilterId: 5 },
    };
    const concurrentWidget = {
      instanceId: "concurrent",
      owner: "cove.core",
      widgetKey: "collection",
      label: "Recently Added Videos",
      configuration: { source: "premade", mode: "videos", sortBy: "date", direction: "desc" },
    };
    state.active = dashboard(1, "Home", true, [missingWidget]);
    mocks.update
      .mockImplementationOnce(async () => {
        state.active = { ...dashboard(1, "Renamed elsewhere", true, [missingWidget, concurrentWidget]), version: 2 };
        throw new Error("API Error 409: DASHBOARD_VERSION_CONFLICT");
      })
      .mockImplementationOnce(
        async (_id: number, request: { name: string; widgets: NonNullable<typeof state.active>["widgets"] }) => {
          state.active = { ...state.active!, name: request.name, version: 3, widgets: request.widgets };
          return state.active;
        },
      );

    renderHome();
    fireEvent.click(await screen.findByRole("button", { name: "Remove Review queue" }));

    await waitFor(() => expect(mocks.update).toHaveBeenCalledTimes(2));
    expect(mocks.update).toHaveBeenLastCalledWith(1, {
      name: "Renamed elsewhere",
      expectedVersion: 2,
      widgets: [concurrentWidget],
    });
    await waitFor(() => expect(screen.queryByRole("button", { name: "Remove Review queue" })).not.toBeInTheDocument());
  });

  it("shows and retries a saved-filter item-query failure", async () => {
    mocks.videosFind.mockRejectedValueOnce(new Error("Saved collection request failed"));
    mocks.videosFind.mockResolvedValueOnce({
      items: [{ id: 102, title: "Recovered saved video", files: [], tags: [], performers: [] }],
      totalCount: 1,
    });
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "saved",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Saved filter",
        configuration: { source: "saved", savedFilterId: 5 },
      },
    ]);

    renderHome();

    expect(await screen.findByRole("alert")).toHaveTextContent("Filter 7 could not be loaded");
    fireEvent.click(screen.getByRole("button", { name: "Retry Filter 7" }));

    expect(await screen.findByText("Recovered saved video")).toBeInTheDocument();
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });

  it("disables dashboard draft controls while a save is pending", async () => {
    let resolveUpdate!: (value: NonNullable<typeof state.active>) => void;
    mocks.update.mockImplementationOnce(
      () =>
        new Promise((resolve) => {
          resolveUpdate = resolve;
        }),
    );
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "one",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Recent",
        configuration: { source: "premade", mode: "videos", sortBy: "date", direction: "desc", header: "Recent" },
      },
    ]);
    renderHome();

    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    fireEvent.click(screen.getByRole("button", { name: /Configure/ }));
    expect(screen.getByRole("button", { name: "Save" })).toBeEnabled();
    fireEvent.click(screen.getByRole("button", { name: "Done" }));

    await waitFor(() => expect(screen.queryByRole("button", { name: "Save" })).not.toBeInTheDocument());
    expect(screen.getByRole("textbox", { name: "Dashboard name" })).toBeDisabled();
    expect(screen.getByRole("button", { name: /Configure/ })).toBeDisabled();
    for (const button of screen.getAllByRole("button", { name: /Duplicate/ })) expect(button).toBeDisabled();
    expect(screen.getByRole("button", { name: /Remove/ })).toBeDisabled();
    expect(screen.getByRole("button", { name: /Add Widget/ })).toBeDisabled();

    await act(async () => resolveUpdate(state.active!));
  });

  it("selects the suggested duplicate name and only duplicates on submit", async () => {
    const user = userEvent.setup();
    state.active = dashboard(1, "Home", true, []);
    mocks.duplicate.mockResolvedValueOnce({ id: 2 });
    renderHome();

    await user.click(await screen.findByRole("button", { name: /Customize/ }));
    const duplicate = screen.getByRole("button", { name: "Duplicate" });
    await user.click(duplicate);

    const dialog = screen.getByRole("dialog", { name: "Duplicate dashboard" });
    const name = within(dialog).getByRole<HTMLInputElement>("textbox", { name: "Name for the duplicate" });
    await waitFor(() => {
      expect(name).toHaveFocus();
      expect(name.selectionStart).toBe(0);
      expect(name.selectionEnd).toBe("Home Copy".length);
    });
    await user.click(within(dialog).getByRole("button", { name: "Cancel" }));
    expect(dialog).not.toBeInTheDocument();
    expect(duplicate).toHaveFocus();

    await user.click(duplicate);
    await user.keyboard("{Escape}");
    expect(screen.queryByRole("dialog")).not.toBeInTheDocument();
    expect(mocks.duplicate).not.toHaveBeenCalled();

    await user.click(duplicate);
    const reopenedName = screen.getByRole("textbox", { name: "Name for the duplicate" });
    await waitFor(() => expect(reopenedName).toHaveFocus());
    await user.keyboard("  New dashboard  {Enter}");
    expect(mocks.duplicate).toHaveBeenCalledExactlyOnceWith(1, "New dashboard");
  });

  it("places the add widget action below the dashboard editing toolbar", async () => {
    renderHome();

    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));

    const addWidget = screen.getByRole("button", { name: /Add Widget/ });
    const toolbar = addWidget.parentElement?.firstElementChild;
    expect(addWidget.closest("header")).toBeNull();
    expect(toolbar?.tagName).toBe("HEADER");
    expect(toolbar).toHaveClass("sticky", "top-14");
    expect(addWidget.parentElement?.children[1]).toBe(addWidget);
  });

  it("gives mobile widget titles a separate row above wrapping actions", async () => {
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "one",
        owner: "cove.core",
        widgetKey: "collection",
        label: "A long dashboard widget label",
        configuration: {
          source: "premade",
          mode: "videos",
          sortBy: "date",
          direction: "desc",
          header: "A long dashboard widget label",
        },
      },
    ]);
    renderHome();
    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));

    const label = screen.getByText("A long dashboard widget label", { selector: "span" });
    const titleRow = label.parentElement!;
    const widgetHeader = titleRow.parentElement!;
    const actionRow = screen.getByRole("button", { name: /Configure/ }).parentElement!;
    expect(widgetHeader).toHaveClass("flex-col", "sm:flex-row");
    expect(titleRow).toHaveClass("min-w-0", "sm:flex-1");
    expect(actionRow).not.toBe(titleRow);
    expect(actionRow).toHaveClass("flex-wrap", "sm:justify-end");
  });

  it("traps catalog focus, closes on Escape, and restores the Add Widget trigger", async () => {
    renderHome();
    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    const trigger = screen.getByRole("button", { name: /Add Widget/ });
    trigger.focus();
    fireEvent.click(trigger);

    const dialog = screen.getByRole("dialog", { name: "Add Widget" });
    const close = within(dialog).getByRole("button", { name: "Close" });
    await waitFor(() => expect(within(dialog).getByRole("searchbox", { name: "Search widgets" })).toHaveFocus());
    const enabledButtons = within(dialog)
      .getAllByRole("button")
      .filter((button) => !button.hasAttribute("disabled"));
    const lastButton = enabledButtons.at(-1)!;
    lastButton.focus();
    fireEvent.keyDown(lastButton, { key: "Tab" });
    expect(close).toHaveFocus();
    fireEvent.keyDown(close, { key: "Tab", shiftKey: true });
    expect(lastButton).toHaveFocus();

    fireEvent.keyDown(dialog, { key: "Escape" });
    expect(screen.queryByRole("dialog", { name: "Add Widget" })).not.toBeInTheDocument();
    expect(trigger).toHaveFocus();
  });

  it("navigates and selects catalog widgets with the keyboard", async () => {
    const user = userEvent.setup();
    renderHome();
    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    fireEvent.click(screen.getByRole("button", { name: /Add Widget/ }));

    const dialog = screen.getByRole("dialog", { name: "Add Widget" });
    const search = within(dialog).getByRole("searchbox", { name: "Search widgets" });
    const firstWidget = within(dialog).getByRole("button", { name: /^Recently Released Videos/ });
    const secondWidget = within(dialog).getByRole("button", { name: /^Recently Added Videos/ });
    await waitFor(() => expect(search).toHaveFocus());

    await user.keyboard("{ArrowDown}");
    expect(firstWidget).toHaveFocus();
    await user.keyboard("{ArrowDown}");
    expect(secondWidget).toHaveFocus();
    await user.keyboard("{ArrowUp}");
    expect(firstWidget).toHaveFocus();
    await user.keyboard("{ArrowUp}");
    expect(search).toHaveFocus();

    await user.keyboard("{ArrowDown}{Enter}");
    expect(screen.queryByRole("dialog", { name: "Add Widget" })).not.toBeInTheDocument();
    expect(screen.getByText("Recently Released Videos", { selector: "span" })).toBeInTheDocument();
  });

  it("saves a group feed without changing the selected group", async () => {
    mocks.update.mockImplementationOnce(async (_id, request) => {
      state.active = { ...state.active!, ...request };
      return state.active;
    });
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "group",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Queue",
        configuration: { source: "group", groupId: 9 },
      },
    ]);
    renderHome();
    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    fireEvent.click(screen.getByRole("button", { name: /Configure/ }));
    const layout = screen.getByLabelText("Group layout");
    expect(layout).toHaveValue("row");
    fireEvent.change(layout, { target: { value: "feed" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    await waitFor(() => expect(mocks.update).toHaveBeenCalled());
    expect(mocks.update.mock.calls.at(-1)?.[1]).toMatchObject({
      widgets: [{ configuration: { source: "group", groupId: 9, layout: "feed" } }],
    });
    expect(await screen.findByText("Group feed")).toBeInTheDocument();
  });

  it("manages focus and Escape for the widget configuration dialog", async () => {
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "one",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Recent",
        configuration: { source: "premade", mode: "videos", sortBy: "date", direction: "desc", header: "Recent" },
      },
    ]);
    renderHome();
    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    const trigger = screen.getByRole("button", { name: /Configure/ });
    trigger.focus();
    fireEvent.click(trigger);

    const dialog = screen.getByRole("dialog", { name: "Configure Recent" });
    const close = within(dialog).getByRole("button", { name: "Close" });
    await waitFor(() => expect(close).toHaveFocus());
    const save = within(dialog).getByRole("button", { name: "Save" });
    save.focus();
    fireEvent.keyDown(save, { key: "Tab" });
    expect(close).toHaveFocus();

    fireEvent.keyDown(dialog, { key: "Escape" });
    expect(screen.queryByRole("dialog", { name: "Configure Recent" })).not.toBeInTheDocument();
    expect(trigger).toHaveFocus();
  });

  it("scrolls an appended widget only enough to reveal it", async () => {
    const scrollBy = vi.spyOn(window, "scrollBy").mockImplementation(() => undefined);
    const innerHeight = vi.spyOn(window, "innerHeight", "get").mockReturnValue(720);
    const getBoundingClientRect = vi.spyOn(Element.prototype, "getBoundingClientRect").mockImplementation(function (
      this: Element,
    ) {
      if (this.tagName === "HEADER") return { bottom: 124 } as DOMRect;
      if (this.tagName === "SECTION" && this.textContent?.includes("Recently Added Videos")) {
        return { top: 800, bottom: 1100, height: 300 } as DOMRect;
      }
      return { bottom: 0, top: 0, height: 0 } as DOMRect;
    });
    try {
      renderHome();

      fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
      fireEvent.click(screen.getByRole("button", { name: /Add Widget/ }));
      fireEvent.click(screen.getByRole("button", { name: /^Recently Added Videos/ }));

      await waitFor(() => expect(scrollBy).toHaveBeenCalledWith({ top: 396, behavior: "smooth" }));
      expect(screen.queryByRole("heading", { name: "Add Widget" })).not.toBeInTheDocument();
      const addedWidget = screen.getByText("Recently Added Videos", { selector: "span" }).closest("section")!;
      expect(addedWidget).toContainElement(screen.getByText("Recently Added Videos", { selector: "span" }));
      expect(addedWidget.parentElement?.parentElement).toHaveClass("pb-6");
      expect(addedWidget.parentElement?.parentElement).not.toHaveClass("pb-[calc(100dvh-4px)]");
      expect(getWidgetRevealScrollDelta({ top: 800, bottom: 1700, height: 900 }, 124, 720)).toBe(672);
      expect(getWidgetRevealScrollDelta({ top: 300, bottom: 600, height: 300 }, 124, 720)).toBe(0);
    } finally {
      scrollBy.mockRestore();
      innerHeight.mockRestore();
      getBoundingClientRect.mockRestore();
    }
  });

  it("preserves configuration when an extension widget is unavailable", async () => {
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "pulse-1",
        owner: "example.extension",
        widgetKey: "pulse",
        label: "Library Pulse",
        configuration: { metrics: ["videos", "groups"] },
      },
    ]);

    renderHome();

    expect(await screen.findByText("Library Pulse")).toBeInTheDocument();
    expect(screen.getByText(/Configuration has been preserved/)).toBeInTheDocument();
  });

  // The dashboard can render before extension modules finish importing; their widgets are pending,
  // not unavailable.
  it("holds a placeholder for an extension widget while extension modules are still loading", async () => {
    state.extensionsLoaded = false;
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "pulse-1",
        owner: "example.extension",
        widgetKey: "pulse",
        label: "Library Pulse",
        configuration: {},
      },
    ]);

    renderHome();

    await screen.findByRole("button", { name: /Customize/ });
    expect(screen.getByText("Loading widget").closest('[role="status"][aria-busy="true"]')).not.toBeNull();
    expect(screen.queryByText(/Configuration has been preserved/)).toBeNull();
  });

  it("shows the dashboard's shape instead of a spinner while its layout loads", async () => {
    mocks.list.mockImplementation(() => new Promise(() => {}));

    const { container } = renderHome();

    expect(container.querySelector("[data-dashboard-skeleton]")).not.toBeNull();
    expect(screen.getByRole("status")).toHaveTextContent("Loading dashboard");
    expect(container.querySelectorAll("[data-row-skeleton]").length).toBeGreaterThan(0);
    expect(container.querySelector(".animate-spin")).toBeNull();
  });

  it("holds a row skeleton while a saved filter loads instead of collapsing the widget", async () => {
    mocks.savedFilterGet.mockImplementation(() => new Promise(() => {}));
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "saved",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Saved filter",
        configuration: { source: "saved", savedFilterId: 5 },
      },
    ]);

    const { container } = renderHome();

    await screen.findByRole("button", { name: /Customize/ });
    expect(container.querySelector("[data-row-skeleton]")).not.toBeNull();
    expect(container.querySelectorAll("[data-card-skeleton]").length).toBeGreaterThan(0);
  });

  it("sizes skeleton cards like the cards that replace them", async () => {
    let resolveItems!: (value: unknown) => void;
    const performersFind = vi.mocked((await import("../api/client")).performers.find);
    performersFind.mockImplementationOnce(
      () =>
        new Promise<any>((resolve) => {
          resolveItems = resolve;
        }),
    );
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "performers",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Performers",
        configuration: { source: "premade", mode: "performers", sortBy: "name", direction: "asc", header: "People" },
      },
    ]);

    const { container } = renderHome();

    await screen.findByRole("heading", { name: "People" });
    const skeleton = container.querySelector("[data-card-skeleton]")!;
    expect(skeleton).not.toBeNull();
    const skeletonMedia = skeleton.firstElementChild!;
    const skeletonBody = skeletonMedia.nextElementSibling!;

    expect(skeletonMedia).toHaveClass("aspect-[2/3]");
    expect(skeletonBody).not.toBeNull();

    await act(async () => resolveItems({ items: [{ id: 8, name: "Avery", imagePath: "/p/8.jpg" }], totalCount: 1 }));
    const card = await screen.findByRole("link", { name: /Avery/ });
    // The shared tile fills a fixed-width cell that is sized exactly like the skeleton it replaced.
    const cell = card.closest("[data-result-item]")!.parentElement!;
    const sizing = (element: Element) => [...element.classList].filter((name) => name.startsWith("w-[")).sort();
    expect(sizing(skeleton)).toEqual(["w-[var(--dashboard-card-width)]"]);
    expect(sizing(cell)).toEqual(sizing(skeleton));
  });

  it("does not duplicate a single-instance extension widget", async () => {
    state.dashboardDefinitions = [
      {
        id: "singleton",
        label: "Singleton",
        extensionId: "example.extension",
        componentName: "Widget",
        allowMultiple: false,
        order: 1,
      },
    ];
    state.extensionComponents.Widget = () => <div>Singleton body</div>;
    state.active = dashboard(1, "Home", true, [
      { instanceId: "one", owner: "example.extension", widgetKey: "singleton", label: "Singleton", configuration: {} },
    ]);
    renderHome();

    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));

    expect(screen.getAllByRole("button", { name: /Duplicate/ })).toHaveLength(1);
  });

  it("rejects non-JSON configuration emitted by an extension editor", async () => {
    state.dashboardDefinitions = [
      {
        id: "configurable",
        label: "Configurable",
        extensionId: "example.extension",
        componentName: "Widget",
        editorComponentName: "Editor",
        allowMultiple: true,
        order: 1,
      },
    ];
    state.extensionComponents.Widget = () => <div>Configurable body</div>;
    state.extensionComponents.Editor = ({ onChange }: { onChange: (configuration: unknown) => void }) => (
      <button
        onClick={() => {
          const cyclic: Record<string, unknown> = {};
          cyclic.self = cyclic;
          onChange(cyclic);
        }}
      >
        Emit invalid configuration
      </button>
    );
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "one",
        owner: "example.extension",
        widgetKey: "configurable",
        label: "Configurable",
        configuration: {},
      },
    ]);
    renderHome();

    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    fireEvent.click(screen.getByRole("button", { name: /Configure/ }));
    fireEvent.click(screen.getByRole("button", { name: "Emit invalid configuration" }));

    expect(screen.getByRole("alert")).toHaveTextContent("valid JSON data");
    expect(screen.getByRole("button", { name: "Save" })).toBeDisabled();
  });

  it("offers audio, text, and segment saved filters in the built-in collection catalog", async () => {
    state.savedFilters = [
      { id: 1, name: "Saved audio", mode: "audios", findFilter: "{}", objectFilter: "{}", uiOptions: "{}" },
      { id: 2, name: "Saved text", mode: "texts", findFilter: "{}", objectFilter: "{}", uiOptions: "{}" },
      { id: 3, name: "Saved spans", mode: "segments", findFilter: "{}", objectFilter: "{}", uiOptions: "{}" },
      { id: 4, name: "Saved raw segments", mode: "rawsegments", findFilter: "{}", objectFilter: "{}", uiOptions: "{}" },
    ];
    renderHome();

    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    fireEvent.click(screen.getByRole("button", { name: /Add Widget/ }));

    expect(await screen.findByRole("button", { name: /Saved audio/ })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Saved text/ })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Saved spans/ })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: /Saved raw segments/ })).toBeInTheDocument();
  });

  it("offers saved Images filters in the built-in collection catalog", async () => {
    state.savedFilters = [
      { id: 6, name: "Images without a studio", mode: "images", findFilter: "{}", objectFilter: "{}", uiOptions: "{}" },
      { id: 7, name: "Saved IMAGES", mode: "IMAGES", findFilter: "{}", objectFilter: "{}", uiOptions: "{}" },
      { id: 8, name: "Unknown mode", mode: "scenes", findFilter: "{}", objectFilter: "{}", uiOptions: "{}" },
    ];
    renderHome();

    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    fireEvent.click(screen.getByRole("button", { name: /Add Widget/ }));

    expect(await screen.findByRole("button", { name: /Images without a studio/ })).toHaveTextContent(
      "Saved filter · images",
    );
    expect(screen.getByRole("button", { name: /Saved IMAGES/ })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /Unknown mode/ })).not.toBeInTheDocument();
  });

  it("renders a saved Images filter as image tiles that open the image or the lightbox", async () => {
    const objectFilter = { studiosCriterion: { value: [], modifier: "IS_NULL" } };
    const savedFilter = {
      id: 6,
      name: "Images without a studio",
      mode: "images",
      findFilter: JSON.stringify({ sort: "title", direction: "asc" }),
      objectFilter: JSON.stringify(objectFilter),
      uiOptions: JSON.stringify({ displayMode: "list" }),
    };
    mocks.viewSavedFilters = [savedFilter];
    mocks.savedFilterGet.mockImplementation(async () => savedFilter);
    mocks.imagesFindFiltered.mockResolvedValue({
      items: [
        { id: 51, title: "Loose image one", files: [] },
        { id: 52, title: "Loose image two", files: [] },
      ],
      totalCount: 2,
    });
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "saved-images",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Images without a studio",
        configuration: { source: "saved", savedFilterId: 6 },
      },
    ]);

    const { onNavigate } = renderHome();

    expect(await screen.findByRole("link", { name: "Loose image one" })).toHaveAttribute("href", "/image/51");
    expect(screen.getByRole("link", { name: "Loose image two" })).toBeInTheDocument();
    expect(mocks.imagesFindFiltered).toHaveBeenCalledWith({
      findFilter: expect.objectContaining({ page: 1, sort: "title", direction: "asc" }),
      objectFilter,
    });
    expect(mocks.imagesFind).not.toHaveBeenCalled();

    const user = userEvent.setup();
    await user.keyboard("gr{ArrowRight}");
    const second = screen.getByRole("link", { name: "Loose image two" });
    expect(second).toHaveFocus();
    await user.tab();
    expect(screen.getByRole("button", { name: "Preview Loose image two" })).toHaveFocus();
    expect(screen.getByRole("button", { name: "Preview Loose image one" }).tabIndex).toBe(-1);
    await user.keyboard("{Escape}");
    expect(second).toHaveFocus();
    fireEvent.click(screen.getByRole("link", { name: "Loose image one" }));
    expect(onNavigate).toHaveBeenCalledWith({ page: "image", id: 51 });

    fireEvent.click(screen.getByRole("button", { name: "Preview Loose image two" }));
    const lightbox = await screen.findByRole("dialog", { name: "Lightbox" });
    expect(lightbox).toHaveTextContent("Showing Loose image two");
    expect(lightbox).toHaveTextContent("2 queued");
    fireEvent.click(within(lightbox).getByRole("button", { name: "Close lightbox" }));
    await waitFor(() => expect(screen.queryByRole("dialog", { name: "Lightbox" })).not.toBeInTheDocument());

    fireEvent.click(screen.getByRole("link", { name: /View All/ }));
    expect(onNavigate).toHaveBeenLastCalledWith(
      expect.objectContaining({ page: "images", listObjectFilter: objectFilter, listView: "list" }),
    );
  });

  it("offers dynamic groups in the widget catalog and persists the selected group", async () => {
    mocks.groupsFind.mockImplementation(async (_filter?: unknown, extra?: { kind?: string }) =>
      extra?.kind === "dynamic"
        ? {
            items: [
              { id: 9, name: "Weekend queue", kind: "dynamic", querySourceKey: "filter" },
              { id: 3, name: "Continue Watching", kind: "dynamic", querySourceKey: "continue-watching" },
            ],
            totalCount: 2,
          }
        : { items: [], totalCount: 0 },
    );
    renderHome();

    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    fireEvent.click(screen.getByRole("button", { name: /Add Widget/ }));

    const section = await screen.findByRole("region", { name: "Dynamic Groups" });
    expect(mocks.groupsFind).toHaveBeenCalledWith(expect.objectContaining({ perPage: 1000 }), { kind: "dynamic" });
    expect(within(section).getByRole("button", { name: /^Continue Watching/ })).toBeInTheDocument();
    fireEvent.click(within(section).getByRole("button", { name: /^Weekend queue/ }));
    fireEvent.click(screen.getByRole("button", { name: "Done" }));

    await waitFor(() => expect(mocks.update).toHaveBeenCalled());
    expect(mocks.update.mock.calls.at(-1)?.[1]).toEqual(
      expect.objectContaining({
        widgets: [
          expect.objectContaining({
            owner: "cove.core",
            widgetKey: "collection",
            label: "Weekend queue",
            configuration: { source: "group", groupId: 9 },
          }),
        ],
      }),
    );
  });

  it("renders a dynamic group widget with its members and links View All to the group", async () => {
    mocks.groupItemsPage.mockImplementation(async () => ({
      items: [
        {
          id: -1,
          groupId: 9,
          orderIndex: 0,
          kind: "video",
          videoId: 41,
          hostType: "video",
          hostId: 41,
          title: "First clip",
        },
        {
          id: -2,
          groupId: 9,
          orderIndex: 1,
          kind: "image",
          imageId: 52,
          hostType: "image",
          hostId: 52,
          title: "A picture",
        },
        { id: -3, groupId: 9, orderIndex: 2, kind: "text", hostType: "text", hostId: 63, title: "A story" },
      ],
      totalCount: 3,
      page: 1,
      perPage: 25,
    }));
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "group",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Stale label",
        configuration: { source: "group", groupId: 9 },
      },
    ]);

    const { onNavigate } = renderHome();

    expect(await screen.findByRole("heading", { name: "Weekend queue" })).toBeInTheDocument();
    expect(mocks.groupItemsPage).toHaveBeenCalledWith(9, { page: 1, perPage: 25 });
    expect(await screen.findByRole("link", { name: /First clip/ })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /A picture/ })).toBeInTheDocument();
    expect(screen.queryByText("Resume")).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("link", { name: /A story/ }));
    expect(onNavigate).toHaveBeenLastCalledWith({ page: "text", id: 63 });
    fireEvent.click(screen.getByRole("link", { name: "View All" }));
    expect(onNavigate).toHaveBeenLastCalledWith({ page: "group", id: 9 });
  });

  it("shows an empty dynamic group widget only while editing", async () => {
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "group",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Weekend queue",
        configuration: { source: "group", groupId: 9 },
      },
    ]);

    renderHome();

    await waitFor(() => expect(mocks.groupItemsPage).toHaveBeenCalledWith(9, { page: 1, perPage: 25 }));
    await waitFor(() => expect(screen.queryByRole("heading", { name: "Weekend queue" })).not.toBeInTheDocument());
    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    expect(await screen.findByText("This group has no items.")).toBeInTheDocument();
  });

  it.each(["row", "feed"])("offers to remove a group %s widget whose group was deleted", async (layout) => {
    mocks.groupGet.mockRejectedValue(new Error("API Error 404: Not Found"));
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "group",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Weekend queue",
        configuration: { source: "group", groupId: 9, layout },
      },
    ]);
    mocks.update.mockImplementationOnce(
      async (_id: number, request: { name: string; widgets: NonNullable<typeof state.active>["widgets"] }) => {
        state.active = { ...state.active!, name: request.name, version: 2, widgets: request.widgets };
        return state.active;
      },
    );

    renderHome();

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("Weekend queue is unavailable");
    expect(alert).toHaveTextContent("The group was deleted or is not visible to you.");
    expect(alert).not.toHaveTextContent("API Error");

    fireEvent.click(screen.getByRole("button", { name: "Remove Weekend queue" }));

    await waitFor(() =>
      expect(mocks.update).toHaveBeenCalledWith(1, { name: "Home", expectedVersion: 1, widgets: [] }),
    );
  });

  it("persists a saved filter's name as its widget label", async () => {
    state.savedFilters = [
      { id: 5, name: "Review queue", mode: "videos", findFilter: "{}", objectFilter: "{}", uiOptions: "{}" },
    ];
    renderHome();

    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    fireEvent.click(screen.getByRole("button", { name: /Add Widget/ }));
    fireEvent.click(await screen.findByRole("button", { name: /^Review queue/ }));
    fireEvent.click(screen.getByRole("button", { name: "Done" }));

    await waitFor(() => expect(mocks.update).toHaveBeenCalled());
    expect(mocks.update.mock.calls.at(-1)?.[1]).toEqual(
      expect.objectContaining({
        widgets: [
          expect.objectContaining({
            label: "Review queue",
            configuration: { source: "saved", savedFilterId: 5 },
          }),
        ],
      }),
    );
  });

  it("caps a saved filter widget label at the dashboard API limit", async () => {
    const longName = `${"Long saved filter ".repeat(12)}Long saved filter`;
    const expectedLabel = `${longName.slice(0, 196).trimEnd()}… #5`;
    state.savedFilters = [
      { id: 5, name: longName, mode: "videos", findFilter: "{}", objectFilter: "{}", uiOptions: "{}" },
    ];
    renderHome();

    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    fireEvent.click(screen.getByRole("button", { name: /Add Widget/ }));
    fireEvent.click(await screen.findByRole("button", { name: new RegExp(`^${longName}`) }));
    fireEvent.click(screen.getByRole("button", { name: "Done" }));

    await waitFor(() => expect(mocks.update).toHaveBeenCalled());
    expect(mocks.update.mock.calls.at(-1)?.[1]).toEqual(
      expect.objectContaining({
        widgets: [expect.objectContaining({ label: expectedLabel })],
      }),
    );
    expect(expectedLabel).toHaveLength(200);
  });

  it("searches a large catalog while keeping widget sources clearly grouped", async () => {
    state.savedFilters = Array.from({ length: 105 }, (_, index) => ({
      id: index + 1,
      name: `Saved filter ${index}`,
      mode: "videos",
      findFilter: "{}",
      objectFilter: "{}",
      uiOptions: "{}",
    }));
    state.dashboardDefinitions = [
      {
        id: "curation-queue",
        label: "Curation Queue",
        description: "Review metadata warnings.",
        extensionId: "example.extension",
        componentName: "Widget",
        allowMultiple: true,
        order: 1,
      },
    ];
    renderHome();

    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    fireEvent.click(screen.getByRole("button", { name: /Add Widget/ }));
    const dialog = screen.getByRole("dialog", { name: "Add Widget" });
    await waitFor(() => {
      const groupHeadings = within(dialog).getAllByRole("heading", { level: 3 });
      expect(groupHeadings.map((heading) => heading.textContent)).toEqual(["Built-in", "Saved Filters", "Extensions"]);
    });

    const search = within(dialog).getByRole("searchbox", { name: "Search widgets" });
    fireEvent.change(search, { target: { value: "Saved filter 104" } });
    expect(within(dialog).getByRole("button", { name: /^Saved filter 104/ })).toBeInTheDocument();
    expect(within(dialog).queryByRole("heading", { name: "Built-in" })).not.toBeInTheDocument();
    expect(within(dialog).queryByRole("heading", { name: "Extensions" })).not.toBeInTheDocument();

    fireEvent.change(search, { target: { value: "nothing here" } });
    expect(within(dialog).getByText("No widgets match “nothing here”.")).toBeInTheDocument();
  });

  it("navigates dashboard links with one Tab stop and activates the focused dashboard", async () => {
    const user = userEvent.setup();
    state.dashboards.push(summary(2, "Second"));
    const { onNavigate } = renderHome();
    const first = await findCurrentDashboard("Home");
    const second = screen.getByRole("link", { name: "Second" });
    await user.tab();
    expect(first).toHaveFocus();
    await user.tab();
    expect(screen.getByRole("button", { name: "New Dashboard" })).toHaveFocus();
    await user.tab({ shift: true });
    await user.keyboard("{ArrowRight}");
    expect(second).toHaveFocus();
    expect(first.tabIndex).toBe(-1);
    expect(second.tabIndex).toBe(0);
    expect(onNavigate).not.toHaveBeenCalled();
    await user.keyboard("{Enter}");
    expect(onNavigate).toHaveBeenCalledWith({ page: "dashboard", id: 2 });
  });

  it("navigates dashboard cards across rows, leaves other cards out of Tab and resumes after Escape", async () => {
    const user = userEvent.setup();
    const widgets = ["First", "Second"].map((header, i) => ({
      instanceId: header,
      owner: "cove.core",
      widgetKey: "collection",
      label: header,
      configuration: { source: "premade", mode: "videos", sortBy: i ? "rating" : "date", direction: "desc", header },
    }));
    state.active = dashboard(1, "Home", true, widgets);
    mocks.videosFind
      .mockResolvedValueOnce({ items: videoPage(1, 3), totalCount: 3 })
      .mockResolvedValueOnce({ items: videoPage(4, 2), totalCount: 2 });
    const { onNavigate } = renderHome();
    await screen.findByText("Queued video 5");
    const card = (id: number) => screen.getByText("Queued video " + id);
    await user.keyboard("gr");
    expect(card(1)).toHaveFocus();
    await user.keyboard("{ArrowRight}");
    expect(card(2)).toHaveFocus();
    await user.keyboard("{PageDown}");
    expect(card(4)).toHaveFocus();
    await user.keyboard("{PageUp}");
    expect(card(2)).toHaveFocus();
    await user.keyboard("{End}");
    expect(card(3)).toHaveFocus();
    await user.keyboard("{Home}{ArrowDown}");
    expect(card(4)).toHaveFocus();
    await user.keyboard("{ArrowUp}{ArrowRight}{Escape}");
    expect(document.body).toHaveFocus();
    await user.keyboard("gr");
    expect(card(2)).toHaveFocus();
    await user.tab();
    expect(screen.getAllByRole("link", { name: "View All" })[1]).toHaveFocus();
    await user.tab({ shift: true });
    expect(card(2)).toHaveFocus();
    await user.keyboard("{ArrowLeft}{Enter}");
    expect(onNavigate).toHaveBeenCalledWith({ page: "video", id: 1 });
  });

  it("returns up to a partially populated widget and enters a carousel on its visible card after paging", async () => {
    const user = userEvent.setup();
    const widgets = ["First", "Second"].map((header, i) => ({
      instanceId: header,
      owner: "cove.core",
      widgetKey: "collection",
      label: header,
      layout: { rows: i ? 1 : 2 },
      configuration: { source: "premade", mode: "videos", sortBy: i ? "rating" : "date", direction: "desc", header },
    }));
    state.active = dashboard(1, "Home", true, widgets);
    mocks.videosFind
      .mockResolvedValueOnce({ items: videoPage(1, 1), totalCount: 1 })
      .mockResolvedValueOnce({ items: videoPage(2, 2), totalCount: 2 });
    const { container } = renderHome();
    await screen.findByText("Queued video 3");
    await user.keyboard("gr{ArrowDown}");
    const second = screen.getByText("Queued video 2");
    expect(second).toHaveFocus();
    await user.keyboard("{ArrowUp}");
    expect(screen.getByText("Queued video 1")).toHaveFocus();

    const track = container.querySelectorAll<HTMLElement>("[data-dashboard-rows]")[1];
    const third = screen.getByText("Queued video 3");
    const box = (left: number) =>
      ({ left, right: left + 250, width: 250, top: 0, bottom: 200, height: 200 }) as DOMRect;
    track.getBoundingClientRect = () => box(0);
    second.closest<HTMLElement>("[data-result-item]")!.getBoundingClientRect = () => box(-250);
    third.closest<HTMLElement>("[data-result-item]")!.getBoundingClientRect = () => box(0);
    fireEvent.scroll(track);
    expect(third.tabIndex).toBe(0);
    expect(second.tabIndex).toBe(-1);
  });

  it("navigates a multi-row dashboard grid in column order", async () => {
    const user = userEvent.setup();
    const widget = {
      instanceId: "row",
      owner: "cove.core",
      widgetKey: "collection",
      label: "First",
      configuration: { source: "premade", mode: "videos", sortBy: "date", direction: "desc", header: "First" },
      layout: { rows: 2 },
    };
    state.active = dashboard(1, "Home", true, [widget]);
    mocks.videosFind.mockResolvedValueOnce({ items: videoPage(1, 6), totalCount: 6 });
    const { container } = renderHome();
    const first = await screen.findByText("Queued video 1");
    const track = container.querySelector<HTMLElement>("[data-dashboard-rows]")!;
    Object.defineProperty(track, "clientWidth", { configurable: true, value: 620 });
    fireEvent.scroll(track);
    first.focus();
    await user.keyboard("{ArrowDown}");
    expect(screen.getByText("Queued video 2")).toHaveFocus();
    await user.keyboard("{ArrowRight}");
    expect(screen.getByText("Queued video 4")).toHaveFocus();
    await user.keyboard("{ArrowRight}");
    expect(screen.getByText("Queued video 6")).toHaveFocus();
    await user.keyboard("{ArrowLeft}{ArrowLeft}{ArrowUp}");
    expect(screen.getByText("Queued video 1")).toHaveFocus();
  });

  it("keeps the final partial carousel page selected after scrolling", async () => {
    mocks.videosFind.mockResolvedValueOnce({
      items: Array.from({ length: 25 }, (_, index) => ({
        id: index + 1,
        title: `Video ${index + 1}`,
        files: [],
        tags: [],
        performers: [],
      })),
      totalCount: 25,
    });
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "collection",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Recent videos",
        configuration: {
          source: "premade",
          mode: "videos",
          sortBy: "date",
          direction: "desc",
          header: "Recent videos",
        },
      },
    ]);
    const { container } = renderHome();
    await screen.findByText("Video 25");
    const scroller = container.querySelector<HTMLElement>(".recommendation-row .group\\/row > .flex")!;
    Object.defineProperties(scroller, {
      clientWidth: { configurable: true, value: 390 },
      scrollWidth: { configurable: true, value: 5700 },
      scrollLeft: { configurable: true, value: 0, writable: true },
    });
    const scrollTo = vi.fn((options: ScrollToOptions) => {
      scroller.scrollLeft = options.left === 5070 ? 5016 : Number(options.left);
      fireEvent.scroll(scroller);
    });
    Object.defineProperty(scroller, "scrollTo", { configurable: true, value: scrollTo });
    fireEvent.scroll(scroller);

    const next = await screen.findByRole("button", { name: "Next Recent videos page" });
    expect(next).toHaveClass("focus:opacity-100");
    fireEvent.click(screen.getByRole("button", { name: "Go to carousel page 14" }));
    expect(screen.getByRole("button", { name: "Go to carousel page 14" }).firstElementChild).toHaveClass(
      "bg-foreground",
    );
    fireEvent.click(screen.getByRole("button", { name: "Go to carousel page 15" }));

    expect(scrollTo).toHaveBeenLastCalledWith({ left: 5310, behavior: "smooth" });
    expect(screen.getByRole("button", { name: "Go to carousel page 15" }).firstElementChild).toHaveClass(
      "bg-foreground",
    );
    expect(screen.getByRole("button", { name: "Previous Recent videos page" })).toHaveClass("focus:opacity-100");
    expect(screen.queryByRole("button", { name: "Next Recent videos page" })).not.toBeInTheDocument();
    expect(getCarouselPageDestinations(5700, 390)).toHaveLength(15);
    expect(getCarouselPageDestinations(5700, 390).at(-1)).toBe(5310);
    expect(getCarouselPageDestinations(781, 390)).toEqual([0, 390]);
  });

  it("blocks canvas catalog items until the dashboard is empty", async () => {
    state.dashboardDefinitions = [
      {
        id: "group-feed",
        label: "Group Feed",
        description: "Browse one group as a mixed feed.",
        extensionId: "example.extension",
        componentName: "GroupFeedWidget",
        allowMultiple: false,
        order: 1,
        supportedPresentations: ["canvas"],
        defaultPresentation: "canvas",
      },
    ];
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "flow",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Recent",
        configuration: {},
        presentation: "flow",
      },
    ]);
    renderHome();

    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    fireEvent.click(screen.getByRole("button", { name: /Add Widget/ }));

    expect(screen.getByRole("button", { name: /Group Feed/ })).toBeDisabled();
    expect(screen.getByText(/Canvas widgets need an empty dashboard/)).toBeInTheDocument();
  });

  it("adds a dual-presentation Canvas-default widget as Flow on a populated dashboard", async () => {
    state.dashboardDefinitions = [
      {
        id: "adaptive",
        label: "Adaptive Widget",
        extensionId: "example.extension",
        componentName: "AdaptiveWidget",
        allowMultiple: true,
        order: 1,
        supportedPresentations: ["flow", "canvas"],
        defaultPresentation: "canvas",
      },
    ];
    state.extensionComponents.AdaptiveWidget = ({ presentation }: { presentation: string }) => (
      <div>Adaptive {presentation}</div>
    );
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "flow",
        owner: "cove.core",
        widgetKey: "collection",
        label: "Recent",
        configuration: {},
        presentation: "flow",
      },
    ]);
    renderHome();

    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    fireEvent.click(screen.getByRole("button", { name: /Add Widget/ }));
    fireEvent.click(screen.getByRole("button", { name: /Adaptive Widget/ }));

    expect(await screen.findByText("Adaptive flow")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    await waitFor(() => expect(mocks.update).toHaveBeenCalled());
    expect(mocks.update.mock.calls.at(-1)?.[1]).toEqual(
      expect.objectContaining({
        widgets: expect.arrayContaining([expect.objectContaining({ widgetKey: "adaptive", presentation: "flow" })]),
      }),
    );
  });

  it("adds a canvas-only contribution with its presentation and passes it to the widget", async () => {
    state.dashboardDefinitions = [
      {
        id: "group-feed",
        label: "Group Feed",
        extensionId: "example.extension",
        componentName: "GroupFeedWidget",
        allowMultiple: false,
        order: 1,
        supportedPresentations: ["canvas"],
        defaultPresentation: "canvas",
      },
    ];
    state.extensionComponents.GroupFeedWidget = ({ presentation }: { presentation: string }) => (
      <div>Rendered as {presentation}</div>
    );
    renderHome();

    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    fireEvent.click(screen.getByRole("button", { name: /Add Widget/ }));
    fireEvent.click(screen.getByRole("button", { name: /Group Feed/ }));

    expect(await screen.findByText("Rendered as canvas")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    await waitFor(() => expect(mocks.update).toHaveBeenCalled());
    expect(mocks.update.mock.calls.at(-1)?.[1]).toEqual(
      expect.objectContaining({
        widgets: [expect.objectContaining({ widgetKey: "group-feed", presentation: "canvas" })],
      }),
    );
  });

  it("lets users repair a saved presentation the contribution no longer supports", async () => {
    state.dashboardDefinitions = [
      {
        id: "adaptive",
        label: "Adaptive Widget",
        extensionId: "example.extension",
        componentName: "AdaptiveWidget",
        allowMultiple: true,
        order: 1,
        supportedPresentations: ["flow"],
        defaultPresentation: "flow",
      },
    ];
    state.extensionComponents.AdaptiveWidget = ({ presentation }: { presentation: string }) => (
      <div>Adaptive {presentation}</div>
    );
    state.active = dashboard(1, "Home", true, [
      {
        instanceId: "adaptive",
        owner: "example.extension",
        widgetKey: "adaptive",
        label: "Adaptive Widget",
        configuration: {},
        presentation: "canvas",
      },
    ]);
    renderHome();

    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    const presentation = screen.getByRole("combobox", { name: "Presentation for Adaptive Widget" });
    expect(presentation).toHaveValue("unsupported");
    fireEvent.change(presentation, { target: { value: "flow" } });
    expect(await screen.findByText("Adaptive flow")).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Done" }));
    await waitFor(() => expect(mocks.update).toHaveBeenCalled());
    expect(mocks.update.mock.calls.at(-1)?.[1]).toEqual(
      expect.objectContaining({
        widgets: [expect.objectContaining({ widgetKey: "adaptive", presentation: "flow" })],
      }),
    );
  });

  // An extension that overrides a built-in page must not have the built-in page flash in first.
  it("holds a page an extension is still loading instead of rendering the built-in page", async () => {
    state.pagesAwaitingExtensions = ["home"];
    const { container } = render(
      <QueryClientProvider client={new QueryClient()}>
        <RouteRegistryProvider>
          <AppRoutes route={{ page: "home" }} navigate={vi.fn()} />
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(container.querySelector(".animate-spin")).not.toBeNull();
    expect(screen.queryByRole("button", { name: /Customize/ })).toBeNull();
    expect(mocks.list).not.toHaveBeenCalled();
  });

  it("creates another personal dashboard and opens it for editing", async () => {
    const prompt = vi.spyOn(window, "prompt");
    const created = dashboard(2, "New Dashboard");
    mocks.create.mockImplementation(async () => {
      state.dashboards = [summary(1, "Home", true), summary(2, "New Dashboard")];
      return created;
    });
    mocks.update.mockImplementation(async (_id: number, request: { name: string }) => {
      created.name = request.name;
      state.dashboards = [summary(1, "Home", true), summary(2, request.name)];
      return { ...created };
    });
    mocks.get.mockImplementation(async (id: number) => (id === created.id ? created : dashboard(1, "Home", true)));
    const onNavigate = vi.fn();
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    function RoutedDashboardApp() {
      const [route, setRoute] = useState<Route>({ page: "home" });
      return (
        <>
          <button onClick={() => setRoute({ page: "home" })}>Test go home</button>
          <AppRoutes
            route={route}
            navigate={(nextRoute) => {
              onNavigate(nextRoute);
              setRoute(nextRoute);
            }}
          />
        </>
      );
    }
    render(
      <QueryClientProvider client={client}>
        <RouteRegistryProvider>
          <Suspense fallback={<div>Loading route</div>}>
            <RoutedDashboardApp />
          </Suspense>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    fireEvent.click(await screen.findByRole("button", { name: /New Dashboard/ }));

    await waitFor(() => expect(mocks.create).toHaveBeenCalledWith("New Dashboard"));
    expect(prompt).not.toHaveBeenCalled();
    await waitFor(() => expect(onNavigate).toHaveBeenCalledWith({ page: "dashboard", id: 2 }));
    expect(await screen.findByText("Editing Dashboard")).toBeInTheDocument();
    const nameInput = screen.getByRole<HTMLInputElement>("textbox", { name: "Dashboard name" });
    expect(nameInput).toHaveValue("New Dashboard");
    expect(nameInput).toHaveFocus();
    expect(nameInput.selectionStart).toBe(0);
    expect(nameInput.selectionEnd).toBe("New Dashboard".length);

    fireEvent.change(nameInput, { target: { value: "Discovery" } });
    fireEvent.keyDown(nameInput, { key: "Enter" });
    await waitFor(() => expect(mocks.update).toHaveBeenCalledWith(2, expect.objectContaining({ name: "Discovery" })));
    expect(screen.queryByText("Editing Dashboard")).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Test go home" }));
    expect(await findCurrentDashboard("Home")).toBeInTheDocument();
    expect(screen.queryByText("Editing Dashboard")).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("link", { name: "Discovery" }));
    expect(await findCurrentDashboard("Discovery")).toBeInTheDocument();
    expect(screen.queryByText("Editing Dashboard")).not.toBeInTheDocument();
  });

  it("gives a new dashboard an available default name", async () => {
    state.dashboards = [summary(1, "Home", true), summary(2, "New Dashboard"), summary(3, "new dashboard 2")];
    renderHome();

    fireEvent.click(await screen.findByRole("button", { name: /New Dashboard/ }));

    await waitFor(() => expect(mocks.create).toHaveBeenCalledWith("New Dashboard 3"));
  });

  it("refreshes to the fallback after deleting the default dashboard at the home URL", async () => {
    state.dashboards = [summary(1, "Home", true), summary(2, "Fallback")];
    renderHome();

    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    fireEvent.click(screen.getByRole("button", { name: /^Delete$/ }));

    const dialog = await screen.findByRole("dialog", { name: "Delete dashboard" });
    fireEvent.click(within(dialog).getByRole("button", { name: "Delete" }));

    expect(await findCurrentDashboard("Fallback")).toBeInTheDocument();
    expect(screen.queryByText("Editing Dashboard")).not.toBeInTheDocument();
  });

  it("keeps the draft on cancel and commits an approved in-app navigation once", async () => {
    renderHome();
    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    fireEvent.change(screen.getByRole("textbox", { name: "Dashboard name" }), { target: { value: "Changed" } });

    const onNavigated = vi.fn();
    act(() => {
      void navigateToUrl("/videos", { onNavigated });
    });
    const dialog = await screen.findByRole("dialog", { name: "Discard unsaved changes?" });
    const cancel = within(dialog).getByRole("button", { name: "Cancel" });
    await waitFor(() => expect(cancel).toHaveFocus());
    expect(navigateToUrl("/images", { onNavigated })).toBe(false);
    fireEvent.keyDown(cancel, { key: "Escape" });
    await waitFor(() => expect(dialog).not.toBeInTheDocument());
    expect(window.location.pathname).toBe("/");
    expect(screen.getByRole("textbox", { name: "Dashboard name" })).toHaveValue("Changed");
    expect(onNavigated).not.toHaveBeenCalled();

    act(() => {
      void navigateToUrl("/videos", { onNavigated });
    });
    const discard = await screen.findByRole("button", { name: "Discard changes" });
    fireEvent.click(discard);
    fireEvent.click(discard);
    await waitFor(() => expect(window.location.pathname).toBe("/videos"));
    expect(onNavigated).toHaveBeenCalledTimes(1);
  });

  it("keeps the editor mounted during tentative Back and Forward traversals", async () => {
    navigateToUrl("/videos", { replace: true });
    navigateToUrl("/");
    navigateToUrl("/images");
    window.history.back();
    await waitFor(() => expect(window.location.pathname).toBe("/"));

    const onRouteChange = vi.fn();
    function RoutedHome() {
      const [path, setPath] = useState(window.location.pathname);
      useEffect(() => {
        const handlePopState = () => {
          onRouteChange(window.location.pathname);
          setPath(window.location.pathname);
        };
        // A consumer registered before editing can receive the event at the window target.
        window.addEventListener("popstate", handlePopState, true);
        return () => window.removeEventListener("popstate", handlePopState, true);
      }, []);
      return path === "/" ? <HomePage onNavigate={vi.fn()} /> : <output>{path}</output>;
    }
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={client}>
        <ConfirmationProvider>
          <RoutedHome />
        </ConfirmationProvider>
      </QueryClientProvider>,
    );
    fireEvent.click(await screen.findByRole("button", { name: /Customize/ }));
    fireEvent.change(screen.getByRole("textbox", { name: "Dashboard name" }), { target: { value: "Changed" } });

    for (const step of [-1, 1]) {
      window.history.go(step);
      const dialog = await screen.findByRole("dialog", { name: "Discard unsaved changes?" });
      expect(window.location.pathname).toBe("/");
      fireEvent.click(within(dialog).getByRole("button", { name: "Cancel" }));
      await waitFor(() => expect(dialog).not.toBeInTheDocument());
      expect(screen.getByRole("textbox", { name: "Dashboard name" })).toHaveValue("Changed");
      expect(onRouteChange).not.toHaveBeenCalled();
    }

    window.history.forward();
    fireEvent.click(await screen.findByRole("button", { name: "Discard changes" }));
    expect(await screen.findByText("/images")).toBeInTheDocument();
    expect(onRouteChange).toHaveBeenCalledExactlyOnceWith("/images");
    expect(screen.queryByRole("textbox", { name: "Dashboard name" })).not.toBeInTheDocument();
  });
});
