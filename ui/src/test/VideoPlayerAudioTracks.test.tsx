import React from "react";
import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { VideoFileAudioTrack } from "../api/types";
import { VideoPlayer } from "../components/VideoPlayer";

vi.mock("../utils/interactionTracking", async () => ({
  ...(await vi.importActual<typeof import("../utils/interactionTracking")>("../utils/interactionTracking")),
  createPlaybackTracker: () => ({
    getSessionId: () => "session-1",
    setTarget: () => Promise.resolve(),
    recordInterval: () => {},
    flush: () => Promise.resolve(),
    dispose: () => Promise.resolve(),
  }),
}));

vi.mock("../state/AppConfigContext", () => ({ useAppConfig: () => ({ config: { ui: {} } }) }));

const track = (language: string, values: Partial<VideoFileAudioTrack> = {}): VideoFileAudioTrack => ({
  codec: "aac",
  language,
  isDefault: false,
  ...values,
});
const LANGUAGES = [track("fre", { isDefault: true }), track("eng"), track("ger", { codec: "ac3" })];

const playMock = vi.fn(() => Promise.resolve());
const fetchMock = vi.fn<typeof fetch>();
let directStatus = 200;

function player(props: Partial<React.ComponentProps<typeof VideoPlayer>> = {}) {
  return (
    <VideoPlayer
      streamUrl="/api/stream/video/1"
      format="mp4"
      duration={120}
      videoId={1}
      audioTracks={LANGUAGES}
      trackingEnabled={false}
      {...props}
    />
  );
}

async function renderPlayer(props: Partial<React.ComponentProps<typeof VideoPlayer>> = {}) {
  const view = render(player(props));
  const video = view.container.querySelector("video") as HTMLVideoElement;
  const source = view.container.querySelector("source") as HTMLSourceElement;
  // The quality menu appears once the transcode ladder is known.
  await screen.findByTitle("Video quality");
  fireEvent.loadedMetadata(video);
  return { ...view, video, source, src: () => source.getAttribute("src") };
}

function pick(name: string) {
  fireEvent.click(screen.getByRole("button", { name: "Audio track" }));
  fireEvent.click(screen.getByRole("button", { name }));
}

describe("VideoPlayer audio tracks", () => {
  beforeEach(() => {
    directStatus = 200;
    playMock.mockClear();
    vi.stubGlobal(
      "ResizeObserver",
      class {
        observe() {}
        unobserve() {}
        disconnect() {}
      },
    );
    vi.stubGlobal("localStorage", { getItem: () => null, setItem: () => {}, removeItem: () => {} });
    vi.stubGlobal("MediaError", {
      MEDIA_ERR_ABORTED: 1,
      MEDIA_ERR_NETWORK: 2,
      MEDIA_ERR_DECODE: 3,
      MEDIA_ERR_SRC_NOT_SUPPORTED: 4,
    });
    fetchMock.mockImplementation((input) =>
      Promise.resolve(
        String(input).includes("/resolutions")
          ? new Response(JSON.stringify(["480p", "720p"]), { headers: { "Content-Type": "application/json" } })
          : new Response(null, { status: directStatus }),
      ),
    );
    vi.stubGlobal("fetch", fetchMock);
    Object.defineProperty(HTMLMediaElement.prototype, "play", { configurable: true, value: playMock });
    Object.defineProperty(HTMLMediaElement.prototype, "pause", { configurable: true, value: vi.fn() });
    Object.defineProperty(HTMLMediaElement.prototype, "load", { configurable: true, value: vi.fn() });
  });

  afterEach(() => {
    vi.restoreAllMocks();
    vi.unstubAllGlobals();
  });

  it("offers no choice and leaves the stream alone for a file with one track", async () => {
    const { src } = await renderPlayer({ audioTracks: [track("eng")] });

    expect(screen.queryByRole("button", { name: "Audio track" })).not.toBeInTheDocument();
    expect(src()).toBe("/api/stream/video/1");
  });

  it("leaves the stream alone until a track is chosen, and names the default track", async () => {
    const { src } = await renderPlayer({ audioTracks: [track("fre"), track("eng", { isDefault: true })] });

    expect(src()).toBe("/api/stream/video/1");
    expect(screen.getByTitle("Audio track: English")).toBeInTheDocument();
  });

  it("switches the direct stream and keeps the position, play state and speed", async () => {
    const { video, src } = await renderPlayer();
    fireEvent.click(screen.getByRole("button", { name: "1x" }));
    fireEvent.click(screen.getByRole("button", { name: "1.5x" }));
    video.currentTime = 37;
    Object.defineProperty(video, "paused", { configurable: true, value: false });
    playMock.mockClear();

    pick("English");
    expect(src()).toBe("/api/stream/video/1?audioTrack=1");
    video.currentTime = 0;
    video.playbackRate = 1;
    fireEvent.loadedMetadata(video);

    expect(video.currentTime).toBe(37);
    expect(video.playbackRate).toBe(1.5);
    expect(playMock).toHaveBeenCalled();
    expect(screen.getByTitle("Video quality")).toHaveTextContent("Direct");
  });

  it("holds the current picture until the new stream shows one at the same position", async () => {
    const drawImage = vi.fn();
    vi.spyOn(HTMLCanvasElement.prototype, "getContext").mockReturnValue({ drawImage } as never);
    const { video } = await renderPlayer();
    const held = screen.getByTestId("held-frame");
    const set = (values: Record<string, unknown>) => {
      for (const [name, value] of Object.entries(values)) {
        Object.defineProperty(video, name, { configurable: true, value });
      }
    };
    const paint = () => act(() => new Promise((resolve) => setTimeout(resolve, 60)));
    set({ readyState: 4, videoWidth: 640, videoHeight: 360, seeking: false });
    expect(held).not.toBeVisible();

    pick("English");
    expect(drawImage).toHaveBeenCalledWith(video, 0, 0, expect.any(Number), expect.any(Number));
    expect(held).toBeVisible();

    set({ seeking: true });
    fireEvent.loadedMetadata(video);
    fireEvent.loadedData(video);
    await paint();
    expect(held).toBeVisible();

    set({ seeking: false });
    fireEvent(video, new Event("seeked"));
    await paint();
    expect(held).not.toBeVisible();
  });

  it("holds the picture while the player unloads the old stream, and releases it when the new one fails", async () => {
    vi.spyOn(HTMLCanvasElement.prototype, "getContext").mockReturnValue({ drawImage: vi.fn() } as never);
    const { video, source, src } = await renderPlayer();
    Object.defineProperty(video, "readyState", { configurable: true, value: 4 });
    Object.defineProperty(video, "videoWidth", { configurable: true, value: 640 });
    Object.defineProperty(video, "videoHeight", { configurable: true, value: 360 });
    // Browsers report an error on the <source> whose src the player removed.
    const load = vi.spyOn(HTMLMediaElement.prototype, "load").mockImplementation(() => {
      if (!source.hasAttribute("src")) source.dispatchEvent(new Event("error"));
    });

    pick("German");
    await waitFor(() => expect(src()).toContain("/transcode"));
    expect(load).toHaveBeenCalled();
    expect(screen.getByTestId("held-frame")).toBeVisible();

    fireEvent.error(source);
    expect(screen.getByTestId("held-frame")).not.toBeVisible();
  });

  it("does not hold a picture over another video", async () => {
    vi.spyOn(HTMLCanvasElement.prototype, "getContext").mockReturnValue({ drawImage: vi.fn() } as never);
    const { video, rerender, src } = await renderPlayer();
    Object.defineProperty(video, "readyState", { configurable: true, value: 4 });
    Object.defineProperty(video, "videoWidth", { configurable: true, value: 640 });
    Object.defineProperty(video, "videoHeight", { configurable: true, value: 360 });
    pick("English");
    expect(screen.getByTestId("held-frame")).toBeVisible();

    rerender(player({ videoId: 2, streamUrl: "/api/stream/video/2" }));

    expect(screen.getByTestId("held-frame")).not.toBeVisible();
    await waitFor(() => expect(src()).toBe("/api/stream/video/2"));
  });

  it("stays paused when the track changes while paused", async () => {
    const { video } = await renderPlayer();
    video.currentTime = 12;
    playMock.mockClear();

    pick("English");
    fireEvent.loadedMetadata(video);

    expect(video.currentTime).toBe(12);
    expect(playMock).not.toHaveBeenCalled();
  });

  it("transcodes a track the browser cannot decode, from the current position", async () => {
    const { video, src } = await renderPlayer();
    video.currentTime = 37;

    pick("German");

    await waitFor(() => expect(src()).toMatch(/\/transcode\?resolution=720p&start=37&audioTrack=2$/));
  });

  it("keeps the chosen track and quality when either one changes", async () => {
    const { video, src } = await renderPlayer();
    pick("English");
    fireEvent.loadedMetadata(video);
    video.currentTime = 20;
    fireEvent.click(screen.getByTitle("Video quality"));
    fireEvent.click(screen.getByRole("button", { name: "480p" }));
    expect(src()).toMatch(/\/transcode\?resolution=480p&start=20&audioTrack=1$/);
    fireEvent.loadedMetadata(video);
    video.currentTime = 5;

    pick("French");

    expect(src()).toMatch(/\/transcode\?resolution=480p&start=25&audioTrack=0$/);
  });

  it("transcodes another track of a container that cannot carry it directly, and returns to the first on Direct", async () => {
    const { video, src } = await renderPlayer({ format: "mkv" });
    expect(src()).toBe("/api/stream/video/1");
    video.currentTime = 9;

    pick("English");
    expect(src()).toMatch(/\/transcode\?resolution=720p&start=9&audioTrack=1$/);
    fireEvent.loadedMetadata(video);

    fireEvent.click(screen.getByTitle("Video quality"));
    fireEvent.click(screen.getByRole("button", { name: "Direct" }));
    expect(src()).toBe("/api/stream/video/1");
    expect(screen.getByTitle("Audio track: French")).toBeInTheDocument();
  });

  it("does not carry the choice to another video or file", async () => {
    const { rerender, src } = await renderPlayer();
    pick("English");

    rerender(player({ videoId: 2, streamUrl: "/api/stream/video/2" }));
    await waitFor(() => expect(src()).toBe("/api/stream/video/2"));
    rerender(player());
    await waitFor(() => expect(src()).toBe("/api/stream/video/1"));
    rerender(player({ videoId: 2, streamUrl: "/api/stream/video/2" }));

    pick("English");
    rerender(player({ videoId: 2, fileId: 9, streamUrl: "/api/stream/video/2?fileId=9" }));
    await waitFor(() => expect(src()).toBe("/api/stream/video/2?fileId=9"));
  });

  it("starts a needed transcode on the file's default track", async () => {
    const { src } = await renderPlayer({
      format: "mkv",
      audioTracks: [track("fre", { codec: "ac3" }), track("eng", { codec: "ac3", isDefault: true })],
    });

    await waitFor(() => expect(src()).toMatch(/\/transcode\?resolution=720p&audioTrack=1$/));
    expect(screen.getByTitle("Audio track: English")).toBeInTheDocument();
  });

  it("returns to Direct with a track that plays there, but not from a quality the viewer chose", async () => {
    const { video, src } = await renderPlayer();
    pick("German");
    await waitFor(() => expect(src()).toContain("/transcode"));
    fireEvent.loadedMetadata(video);
    pick("English");
    await waitFor(() => expect(src()).toBe("/api/stream/video/1?audioTrack=1"));
    fireEvent.loadedMetadata(video);

    fireEvent.click(screen.getByTitle("Video quality"));
    fireEvent.click(screen.getByRole("button", { name: "480p" }));
    pick("German");
    await waitFor(() => expect(src()).toMatch(/resolution=480p.*audioTrack=2$/));
    pick("English");
    await waitFor(() => expect(src()).toMatch(/resolution=480p.*audioTrack=1$/));
  });

  it("does not reload a playing file when a scan adds its tracks", async () => {
    const { rerender, src } = await renderPlayer({ audioCodec: "aac", audioTracks: null });
    // Clears the calls of the first load.
    const load = vi.spyOn(HTMLMediaElement.prototype, "load").mockClear();
    const otherDefault = [track("fre"), track("eng"), track("ger", { codec: "ac3", isDefault: true })];
    await act(async () => rerender(player({ audioCodec: "aac", audioTracks: otherDefault })));
    expect(src()).toBe("/api/stream/video/1");
    expect(load).not.toHaveBeenCalled();

    fireEvent.click(screen.getByTitle("Video quality"));
    fireEvent.click(screen.getByRole("button", { name: "480p" }));
    expect(src()).not.toContain("audioTrack");
    pick("English");
    expect(src()).toMatch(/audioTrack=1$/);
  });

  it("offers the tracks in the options menu of a small screen", async () => {
    vi.stubGlobal("matchMedia", (query: string) => ({
      matches: query.includes("max-width"),
      media: query,
      addEventListener: () => {},
      removeEventListener: () => {},
    }));
    const { src, container } = await renderPlayer();
    fireEvent.click(container.querySelector(".lucide-ellipsis-vertical")!.closest("button")!);
    fireEvent.click(screen.getByRole("button", { name: "English" }));

    expect(src()).toBe("/api/stream/video/1?audioTrack=1");
  });

  it("transcodes a chosen track that the server cannot put in the direct stream", async () => {
    directStatus = 422;
    const { video, source, src } = await renderPlayer();
    Object.defineProperty(video, "networkState", {
      configurable: true,
      value: HTMLMediaElement.NETWORK_NO_SOURCE,
    });

    video.currentTime = 8;
    pick("English");
    await act(async () => {
      fireEvent.error(source);
    });

    await waitFor(() => expect(src()).toMatch(/\/transcode\?resolution=720p&start=8&audioTrack=1$/));

    // The unchanged file still plays its default track.
    pick("French");
    expect(src()).toBe("/api/stream/video/1");
  });
});
