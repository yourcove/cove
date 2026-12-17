import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, within, render, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { CompilationPlayer } from "../components/CompilationPlayer";

const { mockVideos, videoPlayerMock, mockSetFavorite } = vi.hoisted(() => ({
  mockSetFavorite: vi.fn(),
  mockVideos: {
    get: vi.fn(),
    streamUrl: vi.fn((id: number) => `/video-${id}.mp4`),
    screenshotUrl: vi.fn((id: number) => `/video-${id}.jpg`),
  },
  videoPlayerMock: vi.fn(),
}));

vi.mock("../state/AppConfigContext", () => ({
  useAppConfig: () => ({ config: { ui: { autostartVideo: false } }, configLoading: false }),
}));

vi.mock("../api/client", () => ({
  audios: { get: vi.fn(), streamUrl: vi.fn((id: number) => `/audio-${id}.mp3`) },
  images: {
    get: vi.fn(async (id: number) => ({ id, organized: false })),
    imageUrl: vi.fn((id: number) => `/image-${id}.jpg`),
    thumbnailUrl: vi.fn((id: number) => `/image-${id}-thumb.jpg`),
  },
  videos: mockVideos,
  texts: { content: vi.fn(), fileUrl: vi.fn((id: number) => `/text-${id}`) },
}));

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ user: { kind: "user" }, hasPermission: () => true }),
}));

vi.mock("../components/AspectRatingsPanel", () => ({ AspectRatingsPanel: () => null }));

vi.mock("../hooks/useEntityEngagement", () => ({
  useEntityEngagement: () => ({ rating: undefined, favorite: false, setRating: vi.fn(), setFavorite: mockSetFavorite }),
}));

vi.mock("../components/Rating", () => ({ InteractiveRating: () => <div data-testid="playing-rating" /> }));

vi.mock("../components/Lightbox", () => ({
  Lightbox: ({ images, onClose }: { images: { id: number }[]; onClose: () => void }) => (
    <div data-testid="image-viewer" data-image-id={images[0]?.id}>
      <button type="button" onClick={onClose}>
        Close viewer
      </button>
    </div>
  ),
}));

vi.mock("../components/VideoPlayer", () => ({
  VideoPlayer: (props: { videoId: number; onPrev?: () => void; onNext?: () => void }) => {
    videoPlayerMock(props);
    return (
      <div data-testid="compilation-video-player" data-video-id={props.videoId}>
        <button type="button">Seek bar</button>
      </div>
    );
  },
}));

const onNavigate = vi.fn();

function renderItems(items: Record<string, unknown>[]) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <CompilationPlayer
        groupId={9}
        groupName="Summer Compilation"
        items={
          items.map((item, index) => ({
            groupItemId: index + 1,
            audioId: null,
            src: "",
            startSec: 0,
            endSec: null,
            hasVideoTrack: false,
            ...item,
          })) as never
        }
        onNavigate={onNavigate}
      />
    </QueryClientProvider>,
  );
}

function renderPlayer(videoIds: number[] = [21, 22, 23]) {
  mockVideos.get.mockImplementation(async (id: number) => ({
    id,
    files: [{ format: "mp4", duration: 120, captions: [] }],
    studioId: 5,
    studioName: "North Studio",
    performers: [{ id: 8, name: "Avery Lane" }],
    tags: [{ id: 3, name: "Outdoor" }],
  }));
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <CompilationPlayer
        groupId={9}
        groupName="Summer Compilation"
        items={videoIds.map((videoId, index) => ({
          groupItemId: index + 1,
          hostType: "video",
          hostId: videoId,
          videoId,
          audioId: null,
          title: `Clip ${index + 1}`,
          src: `/video-${videoId}.mp4`,
          startSec: 0,
          endSec: null,
          durationSec: 95,
          hasVideoTrack: false,
        }))}
        onNavigate={onNavigate}
      />
    </QueryClientProvider>,
  );
}

async function playingVideoId() {
  return (await screen.findByTestId("compilation-video-player")).getAttribute("data-video-id");
}

function mediaArea() {
  const area = screen.getByTestId("compilation-stage");
  // jsdom lays nothing out; give the area a size so the controls strip sits at its bottom.
  area.getBoundingClientRect = () =>
    ({ top: 0, bottom: 600, left: 0, right: 1000, width: 1000, height: 600 }) as DOMRect;
  return area;
}

function swipe(target: Element, from: { x: number; y: number }, to: { x: number; y: number }) {
  fireEvent.touchStart(target, { touches: [{ clientX: from.x, clientY: from.y }] });
  fireEvent.touchEnd(target, { touches: [], changedTouches: [{ clientX: to.x, clientY: to.y }] });
}

describe("CompilationPlayer navigation", () => {
  afterEach(() => {
    vi.clearAllMocks();
  });

  it("changes item from the toolbar, which has nothing to go back to on the first item", async () => {
    renderPlayer();
    expect(await playingVideoId()).toBe("21");
    expect(screen.getByRole("button", { name: "Previous item" })).toBeDisabled();

    fireEvent.click(screen.getByRole("button", { name: "Next item" }));
    await waitFor(async () => expect(await playingVideoId()).toBe("22"));

    fireEvent.click(screen.getByRole("button", { name: "Previous item" }));
    await waitFor(async () => expect(await playingVideoId()).toBe("21"));
  });

  it("opens the playing row with that item's details, rating and links, and only that row", async () => {
    renderPlayer();
    expect(await playingVideoId()).toBe("21");

    expect(await screen.findByRole("link", { name: "North Studio" })).toHaveAttribute("href", "/studio/5");
    fireEvent.click(screen.getByRole("link", { name: "Avery Lane" }));
    expect(onNavigate).toHaveBeenLastCalledWith({ page: "performer", id: 8 });
    expect(screen.getAllByRole("link", { name: "Outdoor" })).toHaveLength(1);
    expect(screen.getAllByTestId("playing-rating")).toHaveLength(1);
    expect(screen.getAllByRole("button", { name: "Open item" })).toHaveLength(1);

    fireEvent.click(screen.getByRole("button", { name: "Favorite" }));
    expect(mockSetFavorite).toHaveBeenCalledWith(true);

    fireEvent.click(screen.getByRole("button", { name: "Open item" }));
    expect(onNavigate).toHaveBeenLastCalledWith({ page: "video", id: 21, seekTo: 0 });
  });

  it("keeps type switches and display times on an Options tab, showing only what the list holds", async () => {
    renderPlayer();
    expect(await playingVideoId()).toBe("21");

    fireEvent.click(screen.getAllByRole("tab", { name: /Options/ })[0]);
    const videosSwitch = screen.getByRole("button", { name: /Videos/ });
    expect(videosSwitch).toHaveAttribute("aria-pressed", "true");
    // The list holds no images or texts, so neither their switches nor their display times are offered.
    expect(screen.queryByRole("button", { name: /Images/ })).not.toBeInTheDocument();
    expect(screen.queryByText("Seconds on screen")).not.toBeInTheDocument();

    fireEvent.click(videosSwitch);
    expect(videosSwitch).toHaveAttribute("aria-pressed", "false");
    expect(screen.queryByTestId("compilation-video-player")).not.toBeInTheDocument();
  });

  it("gives the video player its own previous and next controls", async () => {
    renderPlayer();
    expect(await playingVideoId()).toBe("21");
    const first = videoPlayerMock.mock.lastCall?.[0];
    expect(first.onPrev).toBeUndefined();
    expect(first.onNext).toBeTypeOf("function");

    fireEvent.click(screen.getByRole("button", { name: "Next item" }));
    await waitFor(async () => expect(await playingVideoId()).toBe("22"));
    expect(videoPlayerMock.mock.lastCall?.[0].onPrev).toBeTypeOf("function");
  });

  it("wraps backwards from the first item to the last while looping", async () => {
    renderPlayer();
    expect(await playingVideoId()).toBe("21");

    fireEvent.click(screen.getByRole("button", { name: "Loop compilation" }));
    fireEvent.click(screen.getByRole("button", { name: "Previous item" }));
    await waitFor(async () => expect(await playingVideoId()).toBe("23"));
  });

  it("changes item on a horizontal swipe across the media", async () => {
    renderPlayer();
    expect(await playingVideoId()).toBe("21");
    const area = mediaArea();

    swipe(area, { x: 600, y: 200 }, { x: 300, y: 215 });
    await waitFor(async () => expect(await playingVideoId()).toBe("22"));

    swipe(mediaArea(), { x: 300, y: 200 }, { x: 600, y: 190 });
    await waitFor(async () => expect(await playingVideoId()).toBe("21"));
  });

  it("leaves scrolls, short drags and the player's own controls alone", async () => {
    renderPlayer();
    expect(await playingVideoId()).toBe("21");
    const area = mediaArea();

    // Mostly vertical: a scroll.
    swipe(area, { x: 600, y: 100 }, { x: 500, y: 400 });
    // Too short to mean anything.
    swipe(area, { x: 600, y: 200 }, { x: 570, y: 200 });
    // Along the bottom strip, where a video's seek bar is dragged.
    swipe(area, { x: 600, y: 580 }, { x: 200, y: 580 });
    // Starting on a control.
    swipe(screen.getByRole("button", { name: "Seek bar" }), { x: 600, y: 200 }, { x: 200, y: 200 });

    expect(await playingVideoId()).toBe("21");
  });

  it("shows how long each timed item runs in the playlist", async () => {
    renderPlayer([21]);
    expect(await playingVideoId()).toBe("21");
    expect(screen.getByText("1:35")).toBeInTheDocument();
  });

  it("gives an image its own previous and next, and opens the viewer for zoom and full screen", async () => {
    renderItems([
      { hostType: "image", hostId: 51, imageId: 51, title: "Photo", src: "/image-51.jpg" },
      { hostType: "video", hostId: 22, videoId: 22, title: "Clip", src: "/video-22.mp4", durationSec: 30 },
    ]);

    const stage = await screen.findByTestId("compilation-stage");
    expect(within(stage).getByRole("button", { name: "Previous item" })).toBeDisabled();
    expect(screen.queryByTestId("image-viewer")).not.toBeInTheDocument();

    fireEvent.click(within(stage).getByRole("button", { name: "Zoom" }));
    expect(screen.getByTestId("image-viewer")).toHaveAttribute("data-image-id", "51");
    fireEvent.click(screen.getByRole("button", { name: "Close viewer" }));
    expect(screen.queryByTestId("image-viewer")).not.toBeInTheDocument();

    fireEvent.click(within(stage).getByRole("button", { name: "Next item" }));
    expect(await playingVideoId()).toBe("22");
  });

  it("puts the whole stage in full screen, so it lasts from one kind of item to the next", async () => {
    renderItems([
      { hostType: "image", hostId: 51, imageId: 51, title: "Photo", src: "/image-51.jpg" },
      { hostType: "image", hostId: 52, imageId: 52, title: "Photo two", src: "/image-52.jpg" },
    ]);

    const stage = await screen.findByTestId("compilation-stage");
    const requestFullscreen = vi.fn(async () => {});
    stage.requestFullscreen = requestFullscreen;
    fireEvent.click(within(stage).getByRole("button", { name: "Enter fullscreen" }));
    expect(requestFullscreen).toHaveBeenCalledTimes(1);

    Object.defineProperty(document, "fullscreenElement", { configurable: true, get: () => stage });
    try {
      fireEvent(document, new Event("fullscreenchange"));
      expect(within(stage).getByRole("button", { name: "Exit fullscreen" })).toBeInTheDocument();

      fireEvent.click(within(stage).getByRole("button", { name: "Next item" }));
      expect(await within(stage).findByText("2 / 2")).toBeInTheDocument();
      expect(screen.getByTestId("compilation-stage")).toBe(stage);
      expect(within(stage).getByRole("button", { name: "Exit fullscreen" })).toBeInTheDocument();
    } finally {
      Reflect.deleteProperty(document, "fullscreenElement");
    }
  });

  it("heads each sub-group's items with the sub-group's name", async () => {
    renderItems([
      { hostType: "video", hostId: 21, videoId: 21, title: "Own clip", src: "/video-21.mp4" },
      {
        hostType: "video",
        hostId: 22,
        videoId: 22,
        title: "Nested one",
        src: "/v.mp4",
        sourceGroupId: 4,
        sourceGroupName: "Part Two",
      },
      {
        hostType: "video",
        hostId: 23,
        videoId: 23,
        title: "Nested two",
        src: "/v.mp4",
        sourceGroupId: 4,
        sourceGroupName: "Part Two",
      },
    ]);

    expect(await playingVideoId()).toBe("21");
    expect(screen.getAllByRole("heading", { name: "Part Two" })).toHaveLength(1);
  });
});
