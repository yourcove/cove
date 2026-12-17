import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { useState } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { CompilationPlayer, type CompilationPlayerItem } from "../components/CompilationPlayer";

const { mockVideos, mockImages, mockPermissions } = vi.hoisted(() => ({
  mockVideos: {
    get: vi.fn(),
    update: vi.fn(),
    streamUrl: vi.fn((id: number) => `/video-${id}.mp4`),
    screenshotUrl: vi.fn((id: number) => `/video-${id}.jpg`),
  },
  mockImages: {
    get: vi.fn(),
    update: vi.fn(),
    imageUrl: vi.fn((id: number) => `/image-${id}.jpg`),
    thumbnailUrl: vi.fn((id: number) => `/image-${id}-thumb.jpg`),
  },
  mockPermissions: { write: true },
}));

vi.mock("../state/AppConfigContext", () => ({
  useAppConfig: () => ({ config: { ui: { autostartVideo: false } }, configLoading: false }),
}));

vi.mock("../api/client", () => ({
  audios: { get: vi.fn(), streamUrl: vi.fn((id: number) => `/audio-${id}.mp3`) },
  images: mockImages,
  videos: mockVideos,
  texts: { content: vi.fn(), fileUrl: vi.fn((id: number) => `/text-${id}`) },
}));

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ user: { kind: "user" }, hasPermission: () => mockPermissions.write }),
}));

vi.mock("../hooks/useEntityEngagement", () => ({
  useEntityEngagement: () => ({ rating: undefined, favorite: false, setRating: vi.fn(), setFavorite: vi.fn() }),
}));

vi.mock("../components/Rating", () => ({ InteractiveRating: () => <div data-testid="playing-rating" /> }));

vi.mock("../components/AspectRatingsPanel", () => ({
  AspectRatingsPanel: ({ hostType, hostId }: { hostType: string; hostId: number }) => (
    <div data-testid="aspect-ratings" data-host={`${hostType}:${hostId}`} />
  ),
}));

vi.mock("../components/VideoPlayer", () => ({
  VideoPlayer: (props: { videoId: number }) => (
    <div data-testid="compilation-video-player" data-video-id={props.videoId} />
  ),
}));

function videoItem(groupItemId: number, videoId: number, extra: Partial<CompilationPlayerItem> = {}) {
  return {
    groupItemId,
    hostType: "video",
    hostId: videoId,
    videoId,
    audioId: null,
    title: `Clip ${groupItemId}`,
    src: `/video-${videoId}.mp4`,
    startSec: 0,
    endSec: null,
    durationSec: 95,
    hasVideoTrack: true,
    ...extra,
  } as CompilationPlayerItem;
}

const onRemove = vi.fn();

/** Holds the list as the group page does: an item leaves it once its removal has been saved. */
function Harness({ initial, removable = true }: { initial: CompilationPlayerItem[]; removable?: boolean }) {
  const [items, setItems] = useState(initial);
  return (
    <CompilationPlayer
      groupId={9}
      groupName="To watch"
      items={items}
      onRemoveItem={
        removable
          ? async (item) => {
              onRemove(item.groupItemId);
              setItems((current) => current.filter((entry) => entry.groupItemId !== item.groupItemId));
            }
          : undefined
      }
      onNavigate={vi.fn()}
    />
  );
}

function renderHarness(initial: CompilationPlayerItem[], removable = true) {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  render(
    <QueryClientProvider client={queryClient}>
      <Harness initial={initial} removable={removable} />
    </QueryClientProvider>,
  );
}

async function playingVideoId() {
  return (await screen.findByTestId("compilation-video-player")).getAttribute("data-video-id");
}

describe("CompilationPlayer review actions", () => {
  afterEach(() => {
    vi.clearAllMocks();
    mockPermissions.write = true;
  });

  function mockVideo(organized = false) {
    mockVideos.get.mockImplementation(async (id: number) => ({
      id,
      organized,
      files: [{ format: "mp4", duration: 120, captions: [] }],
      performers: [],
      tags: [],
    }));
  }

  it("removes the playing item from the group and moves on to the one after it", async () => {
    mockVideo();
    renderHarness([videoItem(1, 21), videoItem(2, 22), videoItem(3, 23)]);
    expect(await playingVideoId()).toBe("21");

    fireEvent.click(screen.getByRole("button", { name: "Remove from group" }));

    await waitFor(async () => expect(await playingVideoId()).toBe("22"));
    expect(onRemove).toHaveBeenCalledWith(1);
    expect(screen.queryByText("1. Clip 1")).not.toBeInTheDocument();
    expect(screen.getByText("1. Clip 2")).toBeInTheDocument();
  });

  it("offers no removal when the group cannot be edited or the item belongs to a sub-group", async () => {
    mockVideo();
    renderHarness([videoItem(1, 21)], false);
    expect(await playingVideoId()).toBe("21");
    expect(screen.queryByRole("button", { name: "Remove from group" })).not.toBeInTheDocument();
  });

  it("does not offer to remove an item that plays from a sub-group", async () => {
    mockVideo();
    renderHarness([videoItem(1, 21, { sourceGroupId: 4, sourceGroupName: "Inner", sourceTopGroupId: 4 })]);
    expect(await playingVideoId()).toBe("21");
    expect(screen.queryByRole("button", { name: "Remove from group" })).not.toBeInTheDocument();
  });

  it("marks the playing video organized and shows its rating breakdown", async () => {
    mockVideo();
    mockVideos.update.mockResolvedValue({ id: 21, organized: true });
    renderHarness([videoItem(1, 21)]);
    expect(await playingVideoId()).toBe("21");
    expect(screen.getByTestId("aspect-ratings")).toHaveAttribute("data-host", "video:21");

    const organized = screen.getByRole("button", { name: "Organized" });
    expect(organized).toHaveAttribute("aria-pressed", "false");
    await waitFor(() => expect(organized).toBeEnabled());
    fireEvent.click(organized);

    await waitFor(() => expect(mockVideos.update).toHaveBeenCalledWith(21, { organized: true }));
  });

  it("reviews an image item as the image", async () => {
    mockImages.get.mockResolvedValue({ id: 31, organized: true });
    mockImages.update.mockResolvedValue({ id: 31, organized: false });
    renderHarness([
      {
        groupItemId: 1,
        hostType: "image",
        hostId: 31,
        imageId: 31,
        audioId: null,
        title: "Still",
        src: "/image-31.jpg",
        startSec: 0,
        endSec: null,
        hasVideoTrack: false,
      } as CompilationPlayerItem,
    ]);

    expect(await screen.findByTestId("aspect-ratings")).toHaveAttribute("data-host", "image:31");
    const organized = screen.getByRole("button", { name: "Organized" });
    await waitFor(() => expect(organized).toHaveAttribute("aria-pressed", "true"));
    fireEvent.click(organized);
    await waitFor(() => expect(mockImages.update).toHaveBeenCalledWith(31, { organized: false }));
  });

  it("leaves organized read-only without write permission", async () => {
    mockPermissions.write = false;
    mockVideo(true);
    renderHarness([videoItem(1, 21)], false);
    expect(await playingVideoId()).toBe("21");
    const organized = await screen.findByRole("button", { name: "Organized" });
    expect(organized).toBeDisabled();
  });
});
