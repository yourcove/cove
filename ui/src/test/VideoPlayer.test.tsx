import userEvent from "@testing-library/user-event";
import React from "react";
import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeAll, beforeEach, describe, expect, it, vi } from "vitest";
import { VideoPlayer, type VideoPlayerPlaybackControls } from "../components/VideoPlayer";
import {
  getServerAvailability,
  reportServerResponse,
  resetServerAvailabilityForTests,
} from "../state/serverAvailability";

const { mockPlaybackTracker, mockUiConfig } = vi.hoisted(() => ({
  mockPlaybackTracker: {
    getSessionId: vi.fn(() => "session-1"),
    setTarget: vi.fn(() => Promise.resolve()),
    recordInterval: vi.fn(),
    flush: vi.fn(() => Promise.resolve()),
    dispose: vi.fn(() => Promise.resolve()),
  },
  mockUiConfig: {} as { alwaysResumeOnPlayback?: boolean },
}));

vi.mock("../utils/interactionTracking", async () => {
  const actual = await vi.importActual<typeof import("../utils/interactionTracking")>("../utils/interactionTracking");
  return {
    ...actual,
    createPlaybackTracker: () => mockPlaybackTracker,
  };
});

vi.mock("../state/AppConfigContext", () => ({
  useAppConfig: () => ({ config: { ui: mockUiConfig } }),
}));

const playMock = vi.fn(() => Promise.resolve());
const pauseMock = vi.fn();
const loadMock = vi.fn();
// The player looks up its transcode ladder on mount. Unless a test supplies a ladder, keep that
// lookup in flight: a lookup that settles after a synchronous test ends updates the player
// outside act.
const defaultFetch: typeof fetch = (input) =>
  String(input).includes("/resolutions")
    ? new Promise<Response>(() => {})
    : Promise.resolve(new Response(null, { status: 200 }));
const fetchMock = vi.fn<typeof fetch>(defaultFetch);
const localStorageMock = {
  getItem: vi.fn(() => null),
  setItem: vi.fn(),
  removeItem: vi.fn(),
};

class ResizeObserverMock {
  observe() {}
  unobserve() {}
  disconnect() {}
}

beforeAll(() => {
  vi.stubGlobal("ResizeObserver", ResizeObserverMock);
  vi.stubGlobal("localStorage", localStorageMock);
  vi.stubGlobal("MediaError", {
    MEDIA_ERR_ABORTED: 1,
    MEDIA_ERR_NETWORK: 2,
    MEDIA_ERR_DECODE: 3,
    MEDIA_ERR_SRC_NOT_SUPPORTED: 4,
  });
  vi.stubGlobal("fetch", fetchMock);

  Object.defineProperty(HTMLMediaElement.prototype, "play", {
    configurable: true,
    writable: true,
    value: playMock,
  });
  Object.defineProperty(HTMLMediaElement.prototype, "pause", {
    configurable: true,
    writable: true,
    value: pauseMock,
  });
  Object.defineProperty(HTMLMediaElement.prototype, "load", {
    configurable: true,
    writable: true,
    value: loadMock,
  });
});

// A switch to the transcode is seamless: the quality indicator naming the transcode is the only
// visible change, never a notice about why.
const expectNoSwitchNotice = () => expect(screen.queryByText(/transcod|compatib/i)).not.toBeInTheDocument();

describe("VideoPlayer source lifecycle", () => {
  beforeEach(() => {
    mockUiConfig.alwaysResumeOnPlayback = undefined;
    resetServerAvailabilityForTests();
    playMock.mockReset();
    playMock.mockResolvedValue(undefined);
    pauseMock.mockClear();
    loadMock.mockClear();
    // Resetting restores defaultFetch, the implementation the mock was created with.
    fetchMock.mockReset();
    mockPlaybackTracker.setTarget.mockClear();
    mockPlaybackTracker.recordInterval.mockClear();
    mockPlaybackTracker.flush.mockClear();
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  it("releases and restores its media source while suspended", () => {
    const renderPlayer = (suspended: boolean) => (
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        resumeTime={10}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        suspended={suspended}
      />
    );
    const { container, rerender } = render(renderPlayer(false));
    const video = container.querySelector("video") as HTMLVideoElement;
    const source = container.querySelector("source") as HTMLSourceElement;
    video.currentTime = 37;
    Object.defineProperty(video, "paused", { configurable: true, value: false });
    pauseMock.mockClear();
    loadMock.mockClear();

    rerender(renderPlayer(true));

    expect(source).not.toHaveAttribute("src");
    expect(pauseMock).toHaveBeenCalled();
    expect(loadMock).toHaveBeenCalled();

    loadMock.mockClear();
    rerender(
      <VideoPlayer
        streamUrl="/api/stream/video/1?revision=2"
        format="mp4"
        duration={120}
        resumeTime={10}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        suspended
      />,
    );
    expect(source).not.toHaveAttribute("src");
    expect(loadMock).not.toHaveBeenCalled();

    playMock.mockClear();
    rerender(
      <VideoPlayer
        streamUrl="/api/stream/video/1?revision=2"
        format="mp4"
        duration={120}
        resumeTime={10}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    expect(source).toHaveAttribute("src", "/api/stream/video/1?revision=2");
    fireEvent.loadedMetadata(video);
    expect(video.currentTime).toBe(37);
    expect(playMock).toHaveBeenCalled();
  });

  it("follows a changing X-ray default until the viewer chooses for themselves", () => {
    window.localStorage.removeItem("cove.player.faceOverlay");
    const player = (faceOverlayDefault: boolean) => (
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        // A face segment with a detected box, so the player offers X-ray.
        segments={[
          {
            id: 7,
            hostType: "video",
            hostId: 1,
            startSec: 10,
            endSec: 20,
            kind: "face",
            refId: 31,
            sourceKey: "ext:ai.faces",
            payload: { bestBbox: [0.1, 0.1, 0.3, 0.3], bestTimeSec: "12" },
          } as never,
        ]}
        faceOverlayDefault={faceOverlayDefault}
      />
    );
    const xray = () =>
      screen.getAllByRole("button", { name: "X-ray" }).find((button) => button.hasAttribute("aria-pressed"))!;
    try {
      const { rerender } = render(player(false));
      expect(xray()).toHaveAttribute("aria-pressed", "false");

      // The same player moves on to a segment whose default is on, such as a face segment after a tag segment.
      rerender(player(true));
      expect(xray()).toHaveAttribute("aria-pressed", "true");

      // Once the viewer turns it off, that choice wins over any default.
      fireEvent.click(xray());
      expect(localStorageMock.setItem).toHaveBeenCalledWith("cove.player.faceOverlay", "false");
      rerender(player(true));
      expect(xray()).toHaveAttribute("aria-pressed", "false");
    } finally {
      window.localStorage.removeItem("cove.player.faceOverlay");
    }
  });

  it("keeps media loaded while player keyboard shortcuts are disabled", () => {
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        keyboardShortcutsEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    const source = container.querySelector("source") as HTMLSourceElement;
    fireEvent.loadedMetadata(video);
    video.currentTime = 7;

    fireEvent.keyDown(window, { key: "5" });

    expect(source).toHaveAttribute("src", "/api/stream/video/1");
    expect(video.currentTime).toBe(7);

    const seek = screen.getByRole("slider", { name: "Seek" });
    seek.focus();
    fireEvent.keyDown(seek, { key: "Escape" });
    expect(seek).toHaveFocus();
  });

  it("seeks to an explicit timestamp without playing when automatic resume is disabled", () => {
    mockUiConfig.alwaysResumeOnPlayback = false;
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        resumeTime={20}
        seekTo={42.5}
        autostart
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    video.currentTime = 0;
    playMock.mockClear();

    fireEvent.loadedMetadata(video);

    expect(video.currentTime).toBe(42.5);
    expect(playMock).not.toHaveBeenCalled();
  });

  it("seeks to and plays an explicit timestamp when automatic resume is enabled", () => {
    mockUiConfig.alwaysResumeOnPlayback = true;
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        resumeTime={20}
        seekTo={42.5}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    video.currentTime = 0;
    playMock.mockClear();

    fireEvent.loadedMetadata(video);

    expect(video.currentTime).toBe(42.5);
    expect(playMock).toHaveBeenCalledOnce();
  });

  it("uses saved resume time only when automatic resume is enabled", () => {
    mockUiConfig.alwaysResumeOnPlayback = true;
    const { container, rerender } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        resumeTime={20}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    video.currentTime = 0;
    fireEvent.loadedMetadata(video);
    expect(video.currentTime).toBe(20);

    mockUiConfig.alwaysResumeOnPlayback = false;
    rerender(
      <VideoPlayer
        streamUrl="/api/stream/video/2"
        format="mp4"
        duration={120}
        resumeTime={30}
        videoId={2}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    video.currentTime = 0;
    fireEvent.loadedMetadata(video);
    expect(video.currentTime).toBe(0);
  });

  it("applies a saved resume time that arrives after the player opened", () => {
    mockUiConfig.alwaysResumeOnPlayback = true;
    const renderPlayer = (resumeTime: number | undefined) => (
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        resumeTime={resumeTime}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />
    );
    const { container, rerender } = render(renderPlayer(undefined));
    const video = container.querySelector("video") as HTMLVideoElement;
    fireEvent.loadedMetadata(video);
    video.currentTime = 2;

    rerender(renderPlayer(40));

    expect(video.currentTime).toBe(40);
  });

  it("does not jump back to a resume time saved during playback when none was saved at open", () => {
    mockUiConfig.alwaysResumeOnPlayback = true;
    const renderPlayer = (resumeTime: number | undefined) => (
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        resumeTime={resumeTime}
        resumeTimeLoaded
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />
    );
    const { container, rerender } = render(renderPlayer(undefined));
    const video = container.querySelector("video") as HTMLVideoElement;
    fireEvent.loadedMetadata(video);
    // Playback continued while the tab was hidden; the position flushed on hide comes back on refocus.
    video.currentTime = 53;

    rerender(renderPlayer(7));

    expect(video.currentTime).toBe(53);
  });

  it("does not jump back to a resume time saved during playback once the saved one loaded empty", () => {
    mockUiConfig.alwaysResumeOnPlayback = true;
    const renderPlayer = (resumeTime: number | undefined, resumeTimeLoaded: boolean) => (
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        resumeTime={resumeTime}
        resumeTimeLoaded={resumeTimeLoaded}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />
    );
    const { container, rerender } = render(renderPlayer(undefined, false));
    const video = container.querySelector("video") as HTMLVideoElement;
    fireEvent.loadedMetadata(video);
    rerender(renderPlayer(undefined, true));
    video.currentTime = 53;

    rerender(renderPlayer(7, true));

    expect(video.currentTime).toBe(53);
  });

  it("applies a saved resume time that loads after the player opened", () => {
    mockUiConfig.alwaysResumeOnPlayback = true;
    const renderPlayer = (resumeTime: number | undefined, resumeTimeLoaded: boolean) => (
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        resumeTime={resumeTime}
        resumeTimeLoaded={resumeTimeLoaded}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />
    );
    const { container, rerender } = render(renderPlayer(undefined, false));
    const video = container.querySelector("video") as HTMLVideoElement;
    fireEvent.loadedMetadata(video);
    video.currentTime = 2;

    rerender(renderPlayer(40, true));

    expect(video.currentTime).toBe(40);
  });

  it("applies a new timestamp intent to an already-loaded player", () => {
    mockUiConfig.alwaysResumeOnPlayback = true;
    const { container, rerender } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    Object.defineProperty(video, "readyState", { configurable: true, value: HTMLMediaElement.HAVE_METADATA });
    playMock.mockClear();

    rerender(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        seekTo={42.5}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );

    expect(video.currentTime).toBe(42.5);
    expect(playMock).toHaveBeenCalledOnce();

    mockUiConfig.alwaysResumeOnPlayback = false;
    playMock.mockClear();
    pauseMock.mockClear();
    rerender(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        seekTo={64}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );

    expect(video.currentTime).toBe(64);
    expect(playMock).not.toHaveBeenCalled();
    expect(pauseMock).toHaveBeenCalledOnce();
  });

  it("does not reapply timestamp autoplay after the user pauses and the source reloads", () => {
    mockUiConfig.alwaysResumeOnPlayback = true;
    const { container, rerender } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1?token=first"
        format="mp4"
        duration={120}
        seekTo={42.5}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    fireEvent.loadedMetadata(video);
    fireEvent.pause(video);
    video.currentTime = 60;
    playMock.mockClear();

    rerender(
      <VideoPlayer
        streamUrl="/api/stream/video/1?token=second"
        format="mp4"
        duration={120}
        seekTo={42.5}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    video.currentTime = 0;
    fireEvent.loadedMetadata(video);

    expect(video.currentTime).toBe(60);
    expect(playMock).not.toHaveBeenCalled();
  });

  it("cancels a pending timestamp intent when the timestamp is removed before metadata loads", () => {
    mockUiConfig.alwaysResumeOnPlayback = true;
    const { container, rerender } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        resumeTime={20}
        seekTo={42.5}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;

    rerender(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        resumeTime={20}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    video.currentTime = 0;
    playMock.mockClear();
    fireEvent.loadedMetadata(video);

    expect(video.currentTime).toBe(20);
    expect(playMock).not.toHaveBeenCalled();
  });

  it("keeps a timestamp pending when preexisting metadata belongs to an unrecorded source", () => {
    const readyStateDescriptor = Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype, "readyState");
    Object.defineProperty(HTMLMediaElement.prototype, "readyState", {
      configurable: true,
      get: () => HTMLMediaElement.HAVE_METADATA,
    });
    mockUiConfig.alwaysResumeOnPlayback = false;
    try {
      const { container } = render(
        <VideoPlayer
          streamUrl="/api/stream/video/1"
          format="mp4"
          duration={120}
          seekTo={42.5}
          videoId={1}
          detections={[]}
          trackingEnabled={false}
        />,
      );
      const video = container.querySelector("video") as HTMLVideoElement;
      video.currentTime = 0;
      pauseMock.mockClear();

      fireEvent.loadedMetadata(video);

      expect(video.currentTime).toBe(42.5);
      expect(pauseMock).toHaveBeenCalledOnce();
    } finally {
      if (readyStateDescriptor) {
        Object.defineProperty(HTMLMediaElement.prototype, "readyState", readyStateDescriptor);
      }
    }
  });

  it("clears pending autostart when a paused timestamp arrives before metadata", () => {
    mockUiConfig.alwaysResumeOnPlayback = false;
    const { container, rerender } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1?token=first"
        format="mp4"
        duration={120}
        autostart
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;

    rerender(
      <VideoPlayer
        streamUrl="/api/stream/video/1?token=first"
        format="mp4"
        duration={120}
        autostart
        seekTo={42.5}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    video.currentTime = 0;
    playMock.mockClear();
    fireEvent.loadedMetadata(video);
    expect(video.currentTime).toBe(42.5);
    expect(playMock).not.toHaveBeenCalled();

    rerender(
      <VideoPlayer
        streamUrl="/api/stream/video/1?token=second"
        format="mp4"
        duration={120}
        autostart
        seekTo={42.5}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    video.currentTime = 0;
    fireEvent.loadedMetadata(video);

    expect(playMock).not.toHaveBeenCalled();
  });

  it("lets a paused timestamp supersede an in-flight same-source recovery", () => {
    vi.useFakeTimers();
    mockUiConfig.alwaysResumeOnPlayback = false;
    const { container, rerender } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    Object.defineProperty(video, "paused", { configurable: true, value: false });
    Object.defineProperty(video, "error", { configurable: true, value: { code: 2 } });
    video.currentTime = 20;
    fireEvent.error(video);
    act(() => vi.advanceTimersByTime(500));
    playMock.mockClear();

    rerender(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        seekTo={42.5}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    video.currentTime = 0;
    fireEvent.loadedMetadata(video);

    expect(video.currentTime).toBe(42.5);
    expect(playMock).not.toHaveBeenCalled();

    rerender(
      <VideoPlayer
        streamUrl="/api/stream/video/1?token=refreshed"
        format="mp4"
        duration={120}
        seekTo={42.5}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    video.currentTime = 0;
    fireEvent.loadedMetadata(video);
    expect(playMock).not.toHaveBeenCalled();
  });

  it("applies a paused timestamp immediately to a metadata-ready stalled player", () => {
    mockUiConfig.alwaysResumeOnPlayback = false;
    const { container, rerender } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    Object.defineProperty(video, "readyState", { configurable: true, value: HTMLMediaElement.HAVE_METADATA });
    Object.defineProperty(video, "paused", { configurable: true, value: false });
    fireEvent.loadedMetadata(video);
    fireEvent.waiting(video);
    pauseMock.mockClear();

    rerender(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        seekTo={42.5}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );

    expect(video.currentTime).toBe(42.5);
    expect(pauseMock).toHaveBeenCalledOnce();
  });

  it("keeps a stalled transcoded timestamp pending for the new source metadata", async () => {
    mockUiConfig.alwaysResumeOnPlayback = false;
    fetchMock.mockImplementation((input) =>
      String(input).includes("/resolutions")
        ? Promise.resolve(
            new Response(JSON.stringify(["720p"]), { status: 200, headers: { "Content-Type": "application/json" } }),
          )
        : Promise.resolve(new Response(null, { status: 200 })),
    );
    const { container, rerender } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    fireEvent.loadedMetadata(video);

    const qualityButton = await screen.findByTitle("Video quality");
    fireEvent.click(qualityButton);
    fireEvent.click(screen.getByRole("button", { name: "720p" }));
    fireEvent.loadedMetadata(video);
    fireEvent.waiting(video);
    playMock.mockClear();
    pauseMock.mockClear();

    rerender(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        seekTo={42.5}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    video.currentTime = 0;
    fireEvent.loadedMetadata(video);

    expect(container).toHaveTextContent("0:42 / 2:00");
    expect(playMock).not.toHaveBeenCalled();
    expect(pauseMock).toHaveBeenCalled();
  });

  it("keeps sidecar caption cues in sync with a transcode restarted at a seek offset", async () => {
    fetchMock.mockImplementation((input) =>
      String(input).includes("/resolutions")
        ? Promise.resolve(
            new Response(JSON.stringify(["720p"]), { status: 200, headers: { "Content-Type": "application/json" } }),
          )
        : Promise.resolve(new Response(null, { status: 200 })),
    );
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        captions={[{ id: 7, languageCode: "en", captionType: "vtt", filename: "video.en.vtt" }]}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    const trackElement = container.querySelector("track") as HTMLTrackElement;
    // jsdom does not parse WebVTT, so stand in the cue list the browser would build from the file.
    const cues = [
      { startTime: 20, endTime: 24 },
      { startTime: 50, endTime: 53 },
    ];
    const textTrack = { mode: "hidden", cues } as unknown as TextTrack;
    const textTracks: TextTrack[] = [];
    Object.defineProperty(video, "textTracks", { configurable: true, value: textTracks });
    Object.defineProperty(trackElement, "track", { configurable: true, value: textTrack });
    fireEvent.loadedMetadata(video);

    // Start a transcode from 0:15, so its media time 0 is 0:15 of the file.
    video.currentTime = 15;
    fireEvent.click(await screen.findByTitle("Video quality"));
    fireEvent.click(screen.getByRole("button", { name: "720p" }));
    await waitFor(() => expect(container.querySelector("source")?.getAttribute("src")).toContain("start=15"));

    // The track loads only after the offset was applied; its cues are still shifted on load.
    textTracks.push(textTrack);
    fireEvent.load(trackElement);
    expect(cues).toEqual([
      { startTime: 5, endTime: 9 },
      { startTime: 35, endTime: 38 },
    ]);

    // Seeking restarts the transcode at the target; cues move to the new offset, not compounded.
    fireEvent.loadedMetadata(video);
    video.currentTime = 0;
    fireEvent.keyDown(window, { key: "ArrowRight" });
    await waitFor(() => expect(container.querySelector("source")?.getAttribute("src")).toContain("start=20"));
    expect(cues).toEqual([
      { startTime: 0, endTime: 4 },
      { startTime: 30, endTime: 33 },
    ]);

    // Direct playback is in file time again, so the cues get their original times back.
    fireEvent.click(screen.getByTitle("Video quality"));
    fireEvent.click(screen.getByRole("button", { name: "Direct" }));
    await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/1"));
    expect(cues).toEqual([
      { startTime: 20, endTime: 24 },
      { startTime: 50, endTime: 53 },
    ]);
  });

  it("reloads network-failed media after the server recovers", () => {
    vi.useFakeTimers();
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    Object.defineProperty(video, "paused", { configurable: true, value: false });
    Object.defineProperty(video, "error", { configurable: true, value: { code: 2 } });
    video.currentTime = 42;
    loadMock.mockClear();
    playMock.mockClear();

    act(() => reportServerResponse(new Response(null, { status: 502 })));
    fireEvent.error(video);
    loadMock.mockClear();

    act(() => reportServerResponse(new Response(null, { status: 200 })));

    expect(loadMock).toHaveBeenCalledOnce();
    video.currentTime = 0;
    fireEvent.loadedMetadata(video);
    expect(video.currentTime).toBe(42);
    expect(playMock).toHaveBeenCalledOnce();
    vi.useRealTimers();
  });

  it("keeps the buffering indicator visible when a seek completes during an outage", () => {
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    Object.defineProperty(video, "paused", { configurable: true, value: false });
    Object.defineProperty(video, "error", { configurable: true, value: { code: 1 } });
    video.currentTime = 42;

    act(() => reportServerResponse(new Response(null, { status: 502 })));
    fireEvent.error(video);
    expect(container.querySelector(".animate-spin")).toBeInTheDocument();

    video.currentTime = 60;
    fireEvent.seeking(video);
    fireEvent.seeked(video);

    expect(container.querySelector(".animate-spin")).toBeInTheDocument();
  });

  it("discovers a full outage from a native network error without other API traffic", async () => {
    fetchMock.mockImplementation((input) =>
      input === "/api/system/status"
        ? Promise.reject(new TypeError("Failed to fetch"))
        : new Promise<Response>(() => {}),
    );
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    Object.defineProperty(video, "paused", { configurable: true, value: false });
    Object.defineProperty(video, "error", { configurable: true, value: { code: 2 } });
    video.currentTime = 42;
    loadMock.mockClear();

    fireEvent.error(video);

    await waitFor(() =>
      expect(fetchMock).toHaveBeenCalledWith(
        "/api/system/status",
        expect.objectContaining({ cache: "no-store", signal: expect.any(AbortSignal) }),
      ),
    );
    await waitFor(() => expect(getServerAvailability()).toBe("unavailable"));

    act(() => reportServerResponse(new Response(null, { status: 200 })));

    expect(loadMock).toHaveBeenCalledOnce();
  });

  it("synchronizes playback UI when recovery play is rejected", async () => {
    vi.useFakeTimers();
    const onPause = vi.fn();
    const onPlaybackStateChange = vi.fn();
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        onPause={onPause}
        onPlaybackStateChange={onPlaybackStateChange}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    Object.defineProperty(video, "paused", { configurable: true, value: false });
    Object.defineProperty(video, "error", { configurable: true, value: { code: 2 } });
    video.currentTime = 42;

    fireEvent.play(video);
    expect(container.querySelector(".lucide-pause")).toBeInTheDocument();
    playMock.mockRejectedValueOnce(new Error("Recovery playback was blocked"));

    fireEvent.error(video);
    act(() => vi.advanceTimersByTime(500));
    fireEvent.loadedMetadata(video);
    await act(async () => {
      await Promise.resolve();
    });

    expect(container.querySelector(".lucide-play")).toBeInTheDocument();
    expect(onPlaybackStateChange.mock.calls).toEqual([[true], [false]]);
    expect(onPause).not.toHaveBeenCalled();
  });

  it("retains play intent and the latest seek across failed reload attempts", () => {
    vi.useFakeTimers();
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    Object.defineProperty(video, "error", { configurable: true, value: { code: 2 } });
    Object.defineProperty(video, "paused", { configurable: true, value: false });
    video.currentTime = 42;
    loadMock.mockClear();
    playMock.mockClear();

    fireEvent.play(video);
    fireEvent.error(video);
    act(() => vi.advanceTimersByTime(500));
    expect(loadMock).toHaveBeenCalledOnce();

    video.currentTime = 0;
    fireEvent.loadedMetadata(video);
    expect(video.currentTime).toBe(42);

    Object.defineProperty(video, "paused", { configurable: true, value: true });
    video.currentTime = 0;
    act(() => reportServerResponse(new Response(null, { status: 502 })));
    fireEvent.error(video);
    video.currentTime = 120;
    fireEvent.seeking(video);
    loadMock.mockClear();
    playMock.mockClear();

    act(() => reportServerResponse(new Response(null, { status: 200 })));
    expect(loadMock).toHaveBeenCalledOnce();
    fireEvent.loadedMetadata(video);

    expect(video.currentTime).toBe(120);
    expect(playMock).toHaveBeenCalledOnce();
  });

  it("reloads playback when waiting does not resolve before the stall watchdog", () => {
    vi.useFakeTimers();
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    Object.defineProperty(video, "paused", { configurable: true, value: false });
    video.currentTime = 24;
    loadMock.mockClear();

    fireEvent.waiting(video);
    act(() => vi.advanceTimersByTime(7_999));
    expect(loadMock).not.toHaveBeenCalled();
    act(() => vi.advanceTimersByTime(1));
    expect(loadMock).toHaveBeenCalledOnce();
    expect(fetchMock).toHaveBeenCalledWith(
      "/api/system/status",
      expect.objectContaining({ cache: "no-store", signal: expect.any(AbortSignal) }),
    );
  });

  it("shows no spinner and starts no recovery for a stalled download after pausing", () => {
    vi.useFakeTimers();
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    Object.defineProperty(video, "readyState", { configurable: true, value: HTMLMediaElement.HAVE_ENOUGH_DATA });
    fireEvent.play(video);
    fireEvent.pause(video);
    loadMock.mockClear();

    fireEvent.stalled(video);
    expect(container.querySelector(".animate-spin")).toBeNull();
    expect(container.querySelector('[data-testid="video-player-paused-affordance"]')).not.toBeNull();
    act(() => vi.advanceTimersByTime(8_000));
    expect(loadMock).not.toHaveBeenCalled();

    Object.defineProperty(video, "paused", { configurable: true, value: false });
    fireEvent.stalled(video);
    expect(container.querySelector(".animate-spin")).not.toBeNull();
    act(() => vi.advanceTimersByTime(8_000));
    expect(loadMock).toHaveBeenCalledOnce();
  });

  it("cancels the stall watchdog when playback becomes ready again", () => {
    vi.useFakeTimers();
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    Object.defineProperty(video, "paused", { configurable: true, value: false });
    Object.defineProperty(video, "readyState", { configurable: true, value: HTMLMediaElement.HAVE_FUTURE_DATA });
    loadMock.mockClear();

    fireEvent.waiting(video);
    fireEvent.canPlay(video);
    act(() => vi.advanceTimersByTime(8_000));

    expect(loadMock).not.toHaveBeenCalled();
  });

  it("treats buffered progress as recovery and reloads only after playback stalls again", () => {
    vi.useFakeTimers();
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    Object.defineProperty(video, "paused", { configurable: true, value: false });
    video.currentTime = 24;
    loadMock.mockClear();

    act(() => reportServerResponse(new Response(null, { status: 502 })));
    fireEvent.waiting(video);
    expect(container.querySelector(".animate-spin")).toBeInTheDocument();

    for (let currentTime = 25; currentTime <= 33; currentTime += 1) {
      video.currentTime = currentTime;
      fireEvent.timeUpdate(video);
      expect(container.querySelector(".animate-spin")).not.toBeInTheDocument();
      act(() => vi.advanceTimersByTime(1_000));
    }
    expect(loadMock).not.toHaveBeenCalled();

    act(() => vi.advanceTimersByTime(8_000));
    expect(loadMock).not.toHaveBeenCalled();

    fireEvent.waiting(video);
    act(() => vi.advanceTimersByTime(8_000));
    act(() => reportServerResponse(new Response(null, { status: 200 })));
    expect(loadMock).toHaveBeenCalledOnce();

    video.currentTime = 0;
    fireEvent.loadedMetadata(video);
    expect(video.currentTime).toBe(33);
  });

  it("does not repeat a recovered segment when playback advances without readiness events", () => {
    vi.useFakeTimers();
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    Object.defineProperty(video, "paused", { configurable: true, value: false });
    Object.defineProperty(video, "error", { configurable: true, value: { code: 2 } });
    video.currentTime = 42;
    loadMock.mockClear();

    act(() => reportServerResponse(new Response(null, { status: 502 })));
    fireEvent.error(video);
    act(() => reportServerResponse(new Response(null, { status: 200 })));
    expect(loadMock).toHaveBeenCalledOnce();

    video.currentTime = 0;
    fireEvent.loadedMetadata(video);
    expect(video.currentTime).toBe(42);

    video.currentTime = 43;
    fireEvent.timeUpdate(video);
    expect(container.querySelector(".animate-spin")).not.toBeInTheDocument();

    act(() => vi.advanceTimersByTime(9_000));
    expect(loadMock).toHaveBeenCalledOnce();
    expect(video.currentTime).toBe(43);
  });

  it("offers an explicit playback retry after isolated media failures exhaust automatic retries", () => {
    vi.useFakeTimers();
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    Object.defineProperty(video, "paused", { configurable: true, value: false });
    Object.defineProperty(video, "error", { configurable: true, value: { code: 2 } });
    video.currentTime = 36;
    loadMock.mockClear();

    for (const delay of [500, 1_000, 1_500]) {
      fireEvent.error(video);
      act(() => vi.advanceTimersByTime(delay));
    }
    fireEvent.error(video);

    expect(screen.getByRole("alert")).toHaveTextContent("Playback could not reconnect.");
    loadMock.mockClear();
    fireEvent.click(screen.getByRole("button", { name: "Retry playback" }));
    expect(loadMock).toHaveBeenCalledOnce();
  });

  it("allows mobile browsers to play video inline", () => {
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );

    expect(container.querySelector("video")).toHaveAttribute("playsinline");
  });

  it("uses native video fullscreen when container fullscreen is unavailable", () => {
    const enterFullscreen = vi.fn();
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement & {
      webkitEnterFullscreen?: () => void;
    };
    video.webkitEnterFullscreen = enterFullscreen;

    const fullscreenButton = container.querySelector('button[aria-label="Enter fullscreen"]');
    expect(fullscreenButton).toBeInstanceOf(HTMLButtonElement);
    fireEvent.click(fullscreenButton as HTMLButtonElement);

    expect(enterFullscreen).toHaveBeenCalledOnce();
  });

  it("keeps controls compact below the md breakpoint and exposes secondary playback options", () => {
    const { container, getByRole, getByText, queryByText } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );

    expect(container.querySelector('button[title="Back 10s"]')).toHaveClass("hidden", "md:inline-flex");
    expect(container.querySelector('button[title="Forward 10s"]')).toHaveClass("hidden", "md:inline-flex");
    expect(getByText("0:00 / 2:00")).toBeInTheDocument();

    const optionsButton = getByRole("button", { name: "Playback options" });
    expect(optionsButton.parentElement).toHaveClass("md:hidden");
    vi.spyOn(optionsButton, "getBoundingClientRect").mockReturnValue({
      x: 340,
      y: 700,
      top: 700,
      right: 364,
      bottom: 724,
      left: 340,
      width: 24,
      height: 24,
      toJSON: () => ({}),
    });
    const originalInnerHeight = window.innerHeight;
    Object.defineProperty(window, "innerHeight", { configurable: true, value: 740 });
    // jsdom does no layout: give the options menu a real size so the placement has something to fit.
    const offsetWidthSpy = vi.spyOn(HTMLElement.prototype, "offsetWidth", "get").mockImplementation(function (
      this: HTMLElement,
    ) {
      return this.getAttribute("role") === "dialog" ? 224 : 0;
    });
    const offsetHeightSpy = vi.spyOn(HTMLElement.prototype, "offsetHeight", "get").mockImplementation(function (
      this: HTMLElement,
    ) {
      return this.getAttribute("role") === "dialog" ? 300 : 0;
    });

    fireEvent.click(optionsButton);

    expect(getByRole("button", { name: "Direct" })).toBeInTheDocument();
    expect(getByText("Playback speed")).toBeInTheDocument();
    expect(getByText("Loop video")).toBeInTheDocument();
    expect(getByText("Picture-in-Picture")).toBeInTheDocument();
    const optionsMenu = getByRole("dialog", { name: "Playback options menu" });
    // No room below the button, so the menu opens above it, right-aligned with the button.
    expect(optionsMenu).toHaveStyle({
      top: "392px",
      left: "140px",
      maxHeight: "684px",
    });

    fireEvent.scroll(optionsMenu);
    expect(getByText("Playback speed")).toBeInTheDocument();

    fireEvent.scroll(window);
    expect(queryByText("Playback speed")).not.toBeInTheDocument();

    fireEvent.click(optionsButton);
    fireEvent.pointerDown(document.body);

    expect(queryByText("Playback speed")).not.toBeInTheDocument();
    Object.defineProperty(window, "innerHeight", { configurable: true, value: originalInnerHeight });
    offsetWidthSpy.mockRestore();
    offsetHeightSpy.mockRestore();
  });

  it("lets registered seeks preserve pause state when requested", async () => {
    let seek: ((time: number, forcePlay?: boolean) => void) | undefined;
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        onSeekRegister={(registered) => {
          seek = registered;
        }}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    await waitFor(() => expect(seek).toBeTypeOf("function"));

    act(() => seek?.(25, false));

    expect(video.currentTime).toBe(25);
    expect(playMock).not.toHaveBeenCalled();

    act(() => seek?.(30));
    expect(playMock).toHaveBeenCalledOnce();
  });

  it("plays a seek at once when the source load has already been issued", () => {
    let seek: ((time: number, forcePlay?: boolean) => void) | undefined;
    render(
      <VideoPlayer
        streamUrl="/api/stream/video/82"
        format="mp4"
        duration={120}
        videoId={82}
        detections={[]}
        trackingEnabled={false}
        onSeekRegister={(registered) => (seek = registered)}
      />,
    );

    act(() => seek?.(20));

    expect(playMock).toHaveBeenCalledOnce();
  });

  it("registers playback controls for keyboard-driven extension editors", async () => {
    let controls: VideoPlayerPlaybackControls | undefined;
    const unregister = vi.fn();
    const { container, unmount } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        onPlaybackControlRegister={(registered) => {
          controls = registered;
          return unregister;
        }}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    await waitFor(() => expect(controls).toBeDefined());

    video.currentTime = 20;
    act(() => controls?.seekBy(5));
    expect(video.currentTime).toBe(25);
    expect(playMock).not.toHaveBeenCalled();
    act(() => video.dispatchEvent(new Event("timeupdate")));
    expect(unregister).not.toHaveBeenCalled();

    await act(async () => {
      await controls?.play();
    });
    expect(playMock).toHaveBeenCalledOnce();
    act(() => controls?.pause());
    expect(pauseMock).toHaveBeenCalledOnce();

    Object.defineProperty(video, "paused", { configurable: true, value: true });
    act(() => controls?.toggle());
    expect(playMock).toHaveBeenCalledTimes(2);

    playMock.mockRejectedValueOnce(new Error("Playback was blocked"));
    act(() => controls?.toggle());
    await act(async () => {
      await Promise.resolve();
    });

    unmount();
    expect(unregister).toHaveBeenCalledOnce();
  });

  it("restores the rendered source after StrictMode replays mount effects", async () => {
    const { container } = render(
      <React.StrictMode>
        <VideoPlayer
          streamUrl="/api/stream/video/1"
          format="mp4"
          duration={120}
          videoId={1}
          detections={[]}
          trackingEnabled={false}
        />
      </React.StrictMode>,
    );

    const source = container.querySelector("source");
    expect(source).toBeInstanceOf(HTMLSourceElement);

    await waitFor(() => {
      expect(source).toHaveAttribute("src", "/api/stream/video/1");
      expect(source).not.toHaveAttribute("type");
    });
  });

  it("preserves pending autoplay when equivalent clip props are recreated before metadata loads", async () => {
    const renderPlayer = () => (
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        autostart
        clip={{ start: 5, end: 25, loop: false }}
      />
    );
    const { container, rerender } = render(renderPlayer());
    const video = container.querySelector("video") as HTMLVideoElement;

    rerender(renderPlayer());
    expect(loadMock).toHaveBeenCalledOnce();
    act(() => video.dispatchEvent(new Event("loadedmetadata")));

    await waitFor(() => expect(playMock).toHaveBeenCalledOnce());
  });

  it("cancels pending autoplay when it is disabled before metadata loads", () => {
    const renderPlayer = (autostart: boolean) => (
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        autostart={autostart}
        clip={{ start: 5, end: 25, loop: false }}
      />
    );
    const { container, rerender } = render(renderPlayer(true));
    const video = container.querySelector("video") as HTMLVideoElement;

    rerender(renderPlayer(false));
    act(() => video.dispatchEvent(new Event("loadedmetadata")));

    expect(playMock).not.toHaveBeenCalled();
  });

  it("starts pending autoplay once when it is enabled before metadata loads", async () => {
    const renderPlayer = (autostart: boolean) => (
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        autostart={autostart}
        clip={{ start: 5, end: 25, loop: false }}
      />
    );
    const { container, rerender } = render(renderPlayer(false));
    const video = container.querySelector("video") as HTMLVideoElement;
    Object.defineProperty(video, "readyState", { configurable: true, value: 1 });

    rerender(renderPlayer(true));
    act(() => video.dispatchEvent(new Event("loadedmetadata")));

    await waitFor(() => expect(playMock).toHaveBeenCalledOnce());
  });

  it("replaces pending autoplay metadata handling when the clip start changes", async () => {
    const renderPlayer = (clipStart: number) => (
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        autostart
        clip={{ start: clipStart, end: 25, loop: false }}
      />
    );
    const { container, rerender } = render(renderPlayer(5));
    const video = container.querySelector("video") as HTMLVideoElement;

    rerender(renderPlayer(20));
    act(() => video.dispatchEvent(new Event("loadedmetadata")));

    await waitFor(() => expect(playMock).toHaveBeenCalledOnce());
    expect(video.currentTime).toBe(20);
  });

  it("uses a resume time selected inside a clip before metadata loads", () => {
    const renderPlayer = (resumeTime: number) => (
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        resumeTime={resumeTime}
        clip={{ start: 5, end: 25, loop: false }}
      />
    );
    const { container, rerender } = render(renderPlayer(5));
    const video = container.querySelector("video") as HTMLVideoElement;

    rerender(renderPlayer(20));
    act(() => video.dispatchEvent(new Event("loadedmetadata")));

    expect(video.currentTime).toBe(20);
  });

  it("keeps an imperative clip seek through metadata loading when automatic resume is disabled", () => {
    mockUiConfig.alwaysResumeOnPlayback = false;
    let seek: ((time: number, forcePlay?: boolean) => void) | undefined;
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        resumeTime={5}
        onSeekRegister={(registeredSeek) => {
          seek = registeredSeek;
        }}
        clip={{ start: 5, end: 25, loop: false }}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;

    act(() => seek?.(20, false));
    act(() => video.dispatchEvent(new Event("loadedmetadata")));

    expect(video.currentTime).toBe(20);
    expect(playMock).not.toHaveBeenCalled();
  });

  it("does not restore a pending imperative seek after navigating away and back before metadata loads", () => {
    mockUiConfig.alwaysResumeOnPlayback = false;
    let seek: ((time: number, forcePlay?: boolean) => void) | undefined;
    const renderPlayer = (videoId: number) => (
      <VideoPlayer
        streamUrl={`/api/stream/video/${videoId}`}
        format="mp4"
        duration={120}
        videoId={videoId}
        detections={[]}
        trackingEnabled={false}
        onSeekRegister={(registeredSeek) => {
          seek = registeredSeek;
        }}
        clip={{ start: 5, end: 25, loop: false }}
      />
    );
    const { container, rerender } = render(renderPlayer(1));
    const video = container.querySelector("video") as HTMLVideoElement;

    act(() => seek?.(20, false));
    rerender(renderPlayer(2));
    rerender(renderPlayer(1));
    act(() => video.dispatchEvent(new Event("loadedmetadata")));

    expect(video.currentTime).toBe(5);
  });

  it("consumes pending metadata work when metadata is ready before its event is delivered", async () => {
    const renderPlayer = (clipStart: number) => (
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        autostart
        clip={{ start: clipStart, end: 25, loop: false }}
      />
    );
    const { container, rerender } = render(renderPlayer(5));
    const video = container.querySelector("video") as HTMLVideoElement;
    Object.defineProperty(video, "readyState", { configurable: true, value: 1 });

    rerender(renderPlayer(20));
    act(() => video.dispatchEvent(new Event("loadedmetadata")));

    await waitFor(() => expect(playMock).toHaveBeenCalledOnce());
    expect(video.currentTime).toBe(20);
  });

  it("keeps the decoded frame when a non-looping clip reaches its end", async () => {
    const onEnded = vi.fn();
    const onTimeUpdate = vi.fn();
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        onEnded={onEnded}
        onTimeUpdate={onTimeUpdate}
        clip={{ start: 5, end: 25, loop: false }}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    act(() => video.dispatchEvent(new Event("loadedmetadata")));
    let currentTime = 5;
    const currentTimeSet = vi.fn((nextTime: number) => {
      currentTime = nextTime;
    });
    Object.defineProperty(video, "currentTime", {
      configurable: true,
      get: () => currentTime,
      set: currentTimeSet,
    });

    act(() => video.dispatchEvent(new Event("play")));
    currentTime = 24.98;
    act(() => video.dispatchEvent(new Event("timeupdate")));

    expect(pauseMock).toHaveBeenCalledOnce();
    expect(currentTimeSet).not.toHaveBeenCalled();
    expect(onEnded).toHaveBeenCalledOnce();
    expect(onTimeUpdate).toHaveBeenLastCalledWith(25);
    expect(screen.getByText("0:20 / 0:20")).toBeInTheDocument();
    expect(mockPlaybackTracker.recordInterval).toHaveBeenCalledWith(
      expect.objectContaining({ endSec: 25, currentPositionSec: 25, state: "ended" }),
    );

    act(() => video.dispatchEvent(new Event("timeupdate")));
    expect(onEnded).toHaveBeenCalledOnce();

    await act(async () => fireEvent.click(video));
    expect(currentTimeSet).toHaveBeenCalledOnce();
    expect(currentTimeSet).toHaveBeenCalledWith(5);
    expect(playMock).toHaveBeenCalledOnce();
  });

  it.each(["mov", "mpeg", "mp4", "mpegts"])(
    "does not declare a MIME type on the direct source for format %s",
    (format) => {
      const { container } = render(
        <VideoPlayer
          streamUrl="/api/stream/video/8912"
          format={format}
          duration={120}
          videoId={8912}
          detections={[]}
          trackingEnabled={false}
        />,
      );

      const source = container.querySelector("source");
      expect(source).toBeInstanceOf(HTMLSourceElement);
      expect(source).not.toHaveAttribute("type");
    },
  );

  it("does not carry the previous video's end position into a different video", async () => {
    const { container, rerender } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    video.currentTime = 119.75;

    rerender(
      <VideoPlayer
        streamUrl="/api/stream/video/2"
        format="mp4"
        duration={90}
        videoId={2}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    act(() => {
      video.currentTime = 0;
      video.dispatchEvent(new Event("loadedmetadata"));
    });

    await waitFor(() => expect(video.currentTime).toBe(0));
  });

  it("clears stale playing state when loading a different video", async () => {
    const { container, rerender } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;

    act(() => video.dispatchEvent(new Event("play")));
    expect(container.querySelector(".lucide-pause")).toBeInTheDocument();
    playMock.mockClear();

    rerender(
      <VideoPlayer
        streamUrl="/api/stream/video/2"
        format="mp4"
        duration={90}
        videoId={2}
        detections={[]}
        trackingEnabled={false}
        autostart
      />,
    );

    await waitFor(() => expect(container.querySelector(".lucide-play")).toBeInTheDocument());
    act(() => video.dispatchEvent(new Event("loadedmetadata")));
    await waitFor(() => expect(playMock).toHaveBeenCalledTimes(1));
  });

  it("preserves position when the same video's source reloads", async () => {
    const { container, rerender } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1?token=first"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    video.currentTime = 47;

    rerender(
      <VideoPlayer
        streamUrl="/api/stream/video/1?token=second"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    act(() => {
      video.currentTime = 0;
      video.dispatchEvent(new Event("loadedmetadata"));
    });

    await waitFor(() => expect(video.currentTime).toBe(47));
  });

  it("does not re-seek when playback is within clip-start precision tolerance", () => {
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={600}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        clip={{ start: 260.28, end: 424.454, loop: false }}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    act(() => video.dispatchEvent(new Event("loadedmetadata")));
    let currentTime = 260.279999;
    const currentTimeSet = vi.fn((nextTime: number) => {
      currentTime = nextTime;
    });
    Object.defineProperty(video, "currentTime", {
      configurable: true,
      get: () => currentTime,
      set: currentTimeSet,
    });

    act(() => video.dispatchEvent(new Event("timeupdate")));

    expect(currentTimeSet).not.toHaveBeenCalled();

    currentTime = 260.229;
    act(() => video.dispatchEvent(new Event("timeupdate")));

    expect(currentTimeSet).toHaveBeenCalledOnce();
    expect(currentTimeSet).toHaveBeenCalledWith(260.28);
  });

  it("does not flush playback when equivalent tracking props are recreated", async () => {
    Object.defineProperty(document, "hidden", { configurable: true, value: false });
    const renderPlayer = () => (
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        playbackTracking={{
          hostType: "video",
          hostId: 1,
          surface: "resolvedSpan",
          scopeKey: "video:1:span:test",
          clipStartSec: 5,
          clipEndSec: 25,
          context: { intervalIndex: 0 },
        }}
        clip={{ start: 5, end: 25, loop: false }}
      />
    );
    const { container, rerender } = render(renderPlayer());
    const video = container.querySelector("video") as HTMLVideoElement;

    act(() => {
      video.currentTime = 5;
      video.dispatchEvent(new Event("play"));
      video.currentTime = 6;
      video.dispatchEvent(new Event("timeupdate"));
    });

    rerender(renderPlayer());
    await act(async () => Promise.resolve());

    expect(mockPlaybackTracker.recordInterval).not.toHaveBeenCalled();
    expect(mockPlaybackTracker.flush).not.toHaveBeenCalled();
  });

  it("flushes playback when tracking context meaningfully changes", async () => {
    Object.defineProperty(document, "hidden", { configurable: true, value: false });
    const renderPlayer = (intervalIndex: number) => (
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        playbackTracking={{
          hostType: "video",
          hostId: 1,
          surface: "resolvedSpan",
          scopeKey: "video:1:span:test",
          clipStartSec: intervalIndex === 0 ? 5 : 20,
          clipEndSec: intervalIndex === 0 ? 10 : 25,
          context: { intervalIndex },
        }}
        clip={{ start: intervalIndex === 0 ? 5 : 20, end: intervalIndex === 0 ? 10 : 25, loop: false }}
      />
    );
    const { container, rerender } = render(renderPlayer(0));
    const video = container.querySelector("video") as HTMLVideoElement;
    let paused = false;
    Object.defineProperty(video, "paused", { configurable: true, get: () => paused });

    act(() => {
      video.currentTime = 5;
      video.dispatchEvent(new Event("play"));
      video.currentTime = 6;
      video.dispatchEvent(new Event("timeupdate"));
    });

    rerender(renderPlayer(1));
    await act(async () => Promise.resolve());

    expect(mockPlaybackTracker.recordInterval).toHaveBeenCalledTimes(1);
    expect(mockPlaybackTracker.flush).toHaveBeenCalledTimes(1);
    expect(mockPlaybackTracker.recordInterval).toHaveBeenNthCalledWith(
      1,
      expect.objectContaining({
        startSec: 5,
        endSec: 6,
      }),
    );

    act(() => {
      video.currentTime = 21;
      video.dispatchEvent(new Event("timeupdate"));
      paused = true;
      video.dispatchEvent(new Event("pause"));
    });

    expect(mockPlaybackTracker.recordInterval).toHaveBeenCalledTimes(2);
    expect(mockPlaybackTracker.recordInterval).toHaveBeenNthCalledWith(
      2,
      expect.objectContaining({
        startSec: 20,
        endSec: 21,
      }),
    );
  });

  describe("initial compatibility fallback", () => {
    const mockResolutions = (resolutions: string[]) => {
      fetchMock.mockImplementation((input) =>
        String(input).includes("/resolutions")
          ? Promise.resolve(
              new Response(JSON.stringify(resolutions), {
                status: 200,
                headers: { "Content-Type": "application/json" },
              }),
            )
          : Promise.resolve(new Response(null, { status: 200 })),
      );
    };

    const player = (videoId: number, format: string, audioCodec = "aac") => (
      <VideoPlayer
        streamUrl={`/api/stream/video/${videoId}`}
        format={format}
        audioCodec={audioCodec}
        duration={120}
        videoId={videoId}
        detections={[]}
        trackingEnabled={false}
      />
    );

    it.each(["wmv", " ASF ", "AvI"])("selects the highest transcode for %s sources", async (format) => {
      mockResolutions(["360p", "720p", "1080p"]);
      const { container } = render(player(41, format));

      await waitFor(() =>
        expect(container.querySelector("source")).toHaveAttribute(
          "src",
          "/api/stream/video/41/transcode?resolution=1080p",
        ),
      );
      expectNoSwitchNotice();
      expect(screen.getByTitle("Video quality")).toHaveTextContent("1080p");
    });

    it("keeps an HEVC MP4 source on Direct when the browser gives no answer about HEVC", async () => {
      mockResolutions(["360p", "720p"]);
      const { container } = render(
        <VideoPlayer
          streamUrl="/api/stream/video/44"
          format="mp4"
          videoCodec="hevc"
          duration={120}
          videoId={44}
          detections={[]}
          trackingEnabled={false}
        />,
      );

      await waitFor(() =>
        expect(fetchMock.mock.calls.some(([input]) => String(input).includes("/resolutions"))).toBe(true),
      );
      expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/44");
      expectNoSwitchNotice();
    });

    it("keeps a compatible MP4 source on Direct", async () => {
      mockResolutions(["360p", "720p"]);
      const { container } = render(player(42, "mp4"));

      await waitFor(() =>
        expect(fetchMock.mock.calls.some(([input]) => String(input).includes("/resolutions"))).toBe(true),
      );
      expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/42");
      expectNoSwitchNotice();
    });

    const rejectSource = (container: HTMLElement, networkState: number) => {
      const video = container.querySelector("video") as HTMLVideoElement;
      const source = container.querySelector("source") as HTMLSourceElement;
      Object.defineProperty(video, "networkState", { configurable: true, value: networkState });
      act(() => {
        source.dispatchEvent(new Event("error"));
      });
    };
    // In-place recovery reloads after a real 500 ms+ backoff; leave headroom for a loaded CI runner.
    const RECOVERY_WAIT = { timeout: 5_000 };

    it("falls back to a transcode when the browser rejects the container outright", async () => {
      mockResolutions(["360p", "720p"]);
      const { container } = render(player(60, "flv"));
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/60"));
      loadMock.mockClear();

      rejectSource(container, HTMLMediaElement.NETWORK_NO_SOURCE);
      await waitFor(() => expect(loadMock).toHaveBeenCalled(), RECOVERY_WAIT);
      expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/60");

      rejectSource(container, HTMLMediaElement.NETWORK_NO_SOURCE);

      await waitFor(() =>
        expect(container.querySelector("source")).toHaveAttribute(
          "src",
          "/api/stream/video/60/transcode?resolution=720p",
        ),
      );
    });

    it("retries Direct in place when a reachable source fails once", async () => {
      mockResolutions(["360p", "720p"]);
      const { container } = render(player(64, "mp4"));
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/64"));
      const video = container.querySelector("video") as HTMLVideoElement;
      Object.defineProperty(video, "readyState", { configurable: true, value: HTMLMediaElement.HAVE_ENOUGH_DATA });

      for (let blip = 0; blip < 2; blip++) {
        loadMock.mockClear();
        rejectSource(container, HTMLMediaElement.NETWORK_NO_SOURCE);
        await waitFor(() => expect(loadMock).toHaveBeenCalled(), RECOVERY_WAIT);
        // The retried load succeeds, so a later blip gets its own retry instead of a transcode.
        fireEvent.loadedMetadata(video);
        fireEvent.canPlay(video);
      }

      expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/64");
      expectNoSwitchNotice();
    });

    it.each([
      ["an error status", () => Promise.resolve(new Response("busy", { status: 503 }))],
      ["a dropped connection", () => Promise.reject(new TypeError("Failed to fetch"))],
    ])("recovers Direct in place when the source request failed with %s", async (_, failStream) => {
      mockResolutions(["360p", "720p"]);
      const resolveResolutions = fetchMock.getMockImplementation()!;
      fetchMock.mockImplementation((input, init) =>
        String(input) === "/api/stream/video/63" ? failStream() : resolveResolutions(input, init),
      );
      const { container } = render(player(63, "mp4"));
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/63"));
      loadMock.mockClear();

      rejectSource(container, HTMLMediaElement.NETWORK_NO_SOURCE);

      await waitFor(() =>
        expect(fetchMock).toHaveBeenCalledWith(
          "/api/stream/video/63",
          expect.objectContaining({ headers: { Range: "bytes=0-0" } }),
        ),
      );
      await waitFor(() => expect(loadMock).toHaveBeenCalled(), RECOVERY_WAIT);
      expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/63");
      expectNoSwitchNotice();
    });

    it("stays on Direct when reachable rejections are separated by an unreachable one", async () => {
      mockResolutions(["360p", "720p"]);
      const resolveResolutions = fetchMock.getMockImplementation()!;
      const probeResults = [200, 503, 200];
      fetchMock.mockImplementation((input, init) =>
        String(input) === "/api/stream/video/65"
          ? Promise.resolve(new Response(null, { status: probeResults.shift() ?? 200 }))
          : resolveResolutions(input, init),
      );
      const { container } = render(player(65, "mp4"));
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/65"));

      while (probeResults.length > 0) {
        loadMock.mockClear();
        rejectSource(container, HTMLMediaElement.NETWORK_NO_SOURCE);
        await waitFor(() => expect(loadMock).toHaveBeenCalled(), RECOVERY_WAIT);
      }

      expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/65");
      expectNoSwitchNotice();
    });

    it("ignores a probe that settles after the source changed", async () => {
      mockResolutions(["360p", "720p"]);
      const resolveResolutions = fetchMock.getMockImplementation()!;
      let settleProbe: (response: Response) => void = () => {};
      fetchMock.mockImplementation((input, init) =>
        String(input) === "/api/stream/video/66"
          ? new Promise<Response>((resolve) => {
              settleProbe = resolve;
            })
          : resolveResolutions(input, init),
      );
      const { container, rerender } = render(player(66, "mp4"));
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/66"));
      rejectSource(container, HTMLMediaElement.NETWORK_NO_SOURCE);
      await waitFor(() =>
        expect(fetchMock.mock.calls.some(([input]) => String(input) === "/api/stream/video/66")).toBe(true),
      );

      rerender(player(67, "mp4"));
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/67"));
      loadMock.mockClear();
      await act(async () => {
        settleProbe(new Response(null, { status: 200 }));
        await new Promise((resolve) => setTimeout(resolve, 1_000));
      });

      expect(loadMock).not.toHaveBeenCalled();
      expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/67");
    });

    it("stays on Direct when a source error leaves a resource selected", async () => {
      mockResolutions(["360p", "720p"]);
      const { container } = render(player(61, "flv"));
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/61"));

      rejectSource(container, HTMLMediaElement.NETWORK_LOADING);

      expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/61");
    });

    it("stays on Direct when the source src was cleared for teardown", async () => {
      mockResolutions(["360p", "720p"]);
      const { container } = render(player(62, "flv"));
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/62"));

      container.querySelector("source")?.removeAttribute("src");
      rejectSource(container, HTMLMediaElement.NETWORK_NO_SOURCE);

      expect(container.querySelector("source")).not.toHaveAttribute("src");
    });

    it("selects a transcode without a notice for incompatible MP4 audio", async () => {
      mockResolutions(["360p", "720p"]);
      const { container } = render(player(43, "mp4", " AC3 "));

      await waitFor(() =>
        expect(container.querySelector("source")).toHaveAttribute(
          "src",
          "/api/stream/video/43/transcode?resolution=720p",
        ),
      );
      expectNoSwitchNotice();
      expect(screen.getByTitle("Video quality")).toHaveTextContent("720p");
    });

    it("lets the user override automatic video-format fallback with Direct", async () => {
      mockResolutions(["360p", "720p"]);
      const { container } = render(player(44, "wmv"));
      const qualityButton = await screen.findByTitle("Video quality");
      await waitFor(() => expect(qualityButton).toHaveTextContent("720p"));

      fireEvent.click(qualityButton);
      fireEvent.click(screen.getByRole("button", { name: "Direct" }));

      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/44"));
      expectNoSwitchNotice();
      await act(async () => Promise.resolve());
      expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/44");

      const video = container.querySelector("video") as HTMLVideoElement;
      Object.defineProperty(video, "error", {
        configurable: true,
        value: { code: MediaError.MEDIA_ERR_SRC_NOT_SUPPORTED },
      });
      fireEvent.error(video);
      await act(async () => Promise.resolve());
      expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/44");
    });

    it("does not attach Direct while compatibility lookup is pending", async () => {
      let resolveResolutions: ((response: Response) => void) | undefined;
      fetchMock.mockImplementation((input) =>
        String(input).includes("/resolutions")
          ? new Promise<Response>((resolve) => {
              resolveResolutions = resolve;
            })
          : Promise.resolve(new Response(null, { status: 200 })),
      );
      const { container } = render(player(48, "wmv"));
      expect(container.querySelector("source")).not.toHaveAttribute("src");

      await act(async () => {
        resolveResolutions?.(
          new Response(JSON.stringify(["360p"]), { status: 200, headers: { "Content-Type": "application/json" } }),
        );
      });

      await waitFor(() =>
        expect(container.querySelector("source")).toHaveAttribute(
          "src",
          "/api/stream/video/48/transcode?resolution=360p",
        ),
      );
    });

    it("keeps Direct when selected from compact controls during compatibility lookup", async () => {
      const originalMatchMedia = window.matchMedia;
      const mediaQuery = {
        matches: true,
        media: "(max-width: 767px)",
        onchange: null,
        addListener: vi.fn(),
        removeListener: vi.fn(),
        dispatchEvent: vi.fn(),
      };
      Object.defineProperty(window, "matchMedia", {
        configurable: true,
        value: vi.fn(() => mediaQuery),
      });

      let resolveResolutions: ((response: Response) => void) | undefined;
      fetchMock.mockImplementation((input) =>
        String(input).includes("/resolutions")
          ? new Promise<Response>((resolve) => {
              resolveResolutions = resolve;
            })
          : Promise.resolve(new Response(null, { status: 200 })),
      );
      const rendered = render(player(52, "wmv"));
      try {
        fireEvent.click(screen.getByRole("button", { name: "Playback options" }));
        fireEvent.click(screen.getByRole("button", { name: "Direct" }));

        await act(async () => {
          resolveResolutions?.(
            new Response(JSON.stringify(["360p"]), { status: 200, headers: { "Content-Type": "application/json" } }),
          );
        });

        await waitFor(() =>
          expect(rendered.container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/52"),
        );
        expectNoSwitchNotice();
      } finally {
        rendered.unmount();
        Object.defineProperty(window, "matchMedia", {
          configurable: true,
          value: originalMatchMedia,
        });
      }
    });

    it("unloads the previous MP4 while denied-format compatibility lookup is pending", async () => {
      mockResolutions(["360p"]);
      const { container, rerender } = render(player(49, "mp4"));
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/49"));
      pauseMock.mockClear();
      loadMock.mockClear();

      let resolveResolutions: ((response: Response) => void) | undefined;
      fetchMock.mockImplementation((input) =>
        String(input).includes("/resolutions")
          ? new Promise<Response>((resolve) => {
              resolveResolutions = resolve;
            })
          : Promise.resolve(new Response(null, { status: 200 })),
      );
      rerender(player(50, "avi"));

      expect(container.querySelector("source")).not.toHaveAttribute("src");
      expect(pauseMock).toHaveBeenCalledOnce();
      expect(loadMock).toHaveBeenCalledOnce();
      await act(async () => {
        resolveResolutions?.(
          new Response(JSON.stringify(["360p"]), { status: 200, headers: { "Content-Type": "application/json" } }),
        );
      });
      await waitFor(() =>
        expect(container.querySelector("source")).toHaveAttribute(
          "src",
          "/api/stream/video/50/transcode?resolution=360p",
        ),
      );
    });

    it("uses Direct without a notice when compatibility lookup fails", async () => {
      fetchMock.mockImplementation((input) =>
        String(input).includes("/resolutions")
          ? Promise.reject(new Error("lookup failed"))
          : Promise.resolve(new Response(null, { status: 200 })),
      );
      const { container } = render(player(51, "wmv"));

      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/51"));
      expectNoSwitchNotice();
    });

    it("transcodes incompatible audio when the compatibility lookup fails", async () => {
      fetchMock.mockImplementation((input) =>
        String(input).includes("/resolutions")
          ? Promise.reject(new Error("lookup failed"))
          : Promise.resolve(new Response(null, { status: 200 })),
      );
      const { container } = render(player(52, "mp4", "ac3"));

      await waitFor(() =>
        expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/52/transcode"),
      );
      expectNoSwitchNotice();
      expect(screen.getByTitle("Video quality")).toHaveTextContent("Source");
    });

    it("re-arms the compatibility fallback when a different file of the same video is selected", async () => {
      mockResolutions(["360p", "720p"]);
      const playerWithFile = (fileId: number, format: string) => (
        <VideoPlayer
          streamUrl={`/api/stream/video/53?fileId=${fileId}`}
          format={format}
          fileId={fileId}
          duration={120}
          videoId={53}
          detections={[]}
          trackingEnabled={false}
        />
      );
      const { container, rerender } = render(playerWithFile(1, "wmv"));
      await waitFor(() =>
        expect(container.querySelector("source")?.getAttribute("src")).toContain("/transcode?resolution=720p"),
      );

      // The second file is directly playable, so it must not inherit the first file's transcode.
      rerender(playerWithFile(2, "mp4"));

      await waitFor(() =>
        expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/53?fileId=2"),
      );
      expectNoSwitchNotice();
    });

    it("uses source-resolution transcoding when no ladder resolutions are available", async () => {
      mockResolutions([]);
      const { container } = render(player(45, "asf"));

      await waitFor(() =>
        expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/45/transcode"),
      );
      expect(screen.getByTitle("Video quality")).toHaveTextContent("Source");
    });

    it("resets automatic selection when the video changes", async () => {
      mockResolutions(["360p", "720p"]);
      const { container, rerender } = render(player(46, "avi"));
      await waitFor(() => expect(screen.getByTitle("Video quality")).toHaveTextContent("720p"));

      rerender(player(47, "mp4"));

      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/47"));
      expectNoSwitchNotice();
      expect(screen.getByTitle("Video quality")).toHaveTextContent("Direct");
    });
  });

  describe("browser decoding capability", () => {
    const decodingInfo = vi.fn<(config: MediaDecodingConfiguration) => Promise<{ supported: boolean }>>();

    beforeEach(() => {
      decodingInfo.mockReset();
      vi.stubGlobal("navigator", Object.assign(Object.create(navigator), { mediaCapabilities: { decodingInfo } }));
      fetchMock.mockImplementation((input) =>
        String(input).includes("/resolutions")
          ? Promise.resolve(
              new Response(JSON.stringify(["360p", "720p"]), {
                status: 200,
                headers: { "Content-Type": "application/json" },
              }),
            )
          : Promise.resolve(new Response(null, { status: 200 })),
      );
    });

    afterEach(() => {
      vi.unstubAllGlobals();
      // unstubAllGlobals also removes the suite-wide stubs; restore them.
      vi.stubGlobal("ResizeObserver", ResizeObserverMock);
      vi.stubGlobal("localStorage", localStorageMock);
      vi.stubGlobal("MediaError", {
        MEDIA_ERR_ABORTED: 1,
        MEDIA_ERR_NETWORK: 2,
        MEDIA_ERR_DECODE: 3,
        MEDIA_ERR_SRC_NOT_SUPPORTED: 4,
      });
      vi.stubGlobal("fetch", fetchMock);
    });

    const player = (videoId: number, format: string, videoCodec: string) => (
      <VideoPlayer
        streamUrl={`/api/stream/video/${videoId}`}
        format={format}
        videoCodec={videoCodec}
        audioCodec="aac"
        duration={120}
        videoId={videoId}
        detections={[]}
        trackingEnabled={false}
      />
    );

    it("starts a codec the browser cannot decode on the transcode, without a notice", async () => {
      decodingInfo.mockResolvedValue({ supported: false });
      const { container } = render(player(70, "mov", "prores"));

      // Nothing is attached while the browser is asked, so Direct never starts and stops.
      expect(container.querySelector("source")).not.toHaveAttribute("src");
      await waitFor(() =>
        expect(container.querySelector("source")).toHaveAttribute(
          "src",
          "/api/stream/video/70/transcode?resolution=720p",
        ),
      );
      expect(decodingInfo).toHaveBeenCalledWith(
        expect.objectContaining({
          type: "file",
          video: expect.objectContaining({ contentType: 'video/quicktime; codecs="apcn"' }),
        }),
      );
      expectNoSwitchNotice();
      expect(screen.getByTitle("Video quality")).toHaveTextContent("720p");
    });

    it("keeps a codec the browser can decode on Direct", async () => {
      decodingInfo.mockResolvedValue({ supported: true });
      const { container } = render(player(71, "mov", "hevc"));

      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/71"));
      expect(decodingInfo).toHaveBeenCalledWith(
        expect.objectContaining({
          video: expect.objectContaining({ contentType: 'video/mp4; codecs="hvc1.1.6.L93.B0"' }),
        }),
      );
    });

    it("keeps Direct when the browser rejects the capability query", async () => {
      decodingInfo.mockRejectedValue(new TypeError("unsupported configuration"));
      const { container } = render(player(72, "mp4", "h264"));

      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/72"));
    });

    it("plays a seek requested while the browser is still asked once the source has loaded", async () => {
      let answer: (verdict: { supported: boolean }) => void = () => {};
      decodingInfo.mockReturnValue(new Promise((resolve) => (answer = resolve)));
      // A browser reports a play() as started even when there is no source yet to play.
      playMock.mockImplementation(function (this: HTMLMediaElement) {
        this.dispatchEvent(new Event("play"));
        return Promise.resolve();
      });
      const onPlay = vi.fn();
      let seek: ((time: number, forcePlay?: boolean) => void) | undefined;
      const { container } = render(
        <VideoPlayer
          streamUrl="/api/stream/video/74"
          format="mp4"
          videoCodec="h264"
          audioCodec="aac"
          duration={120}
          videoId={74}
          detections={[]}
          trackingEnabled={false}
          onPlay={onPlay}
          onSeekRegister={(registeredSeek) => {
            seek = registeredSeek;
          }}
          clip={{ start: 5, end: 25, loop: false }}
        />,
      );
      const video = container.querySelector("video") as HTMLVideoElement;

      act(() => seek?.(20));

      expect(container.querySelector("source")).not.toHaveAttribute("src");
      expect(playMock).not.toHaveBeenCalled();
      expect(onPlay).not.toHaveBeenCalled();

      await act(async () => answer({ supported: true }));
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/74"));
      act(() => video.dispatchEvent(new Event("loadedmetadata")));

      expect(video.currentTime).toBe(20);
      expect(playMock).toHaveBeenCalledOnce();
      expect(onPlay).toHaveBeenCalledOnce();
    });

    // A browser reports a play() as started even when there is no source yet to play.
    const playReportsStarted = () =>
      playMock.mockImplementation(function (this: HTMLMediaElement) {
        this.dispatchEvent(new Event("play"));
        return Promise.resolve();
      });
    const pendingAnswer = () => {
      let answer: (verdict: { supported: boolean }) => void = () => {};
      decodingInfo.mockReturnValue(new Promise((resolve) => (answer = resolve)));
      return (verdict: { supported: boolean }) => act(async () => answer(verdict));
    };

    it("plays the next compilation item that waits on the browser once its source has loaded", async () => {
      playReportsStarted();
      const answer = pendingAnswer();
      const items = [
        { videoId: 80, videoCodec: undefined, start: 5, end: 10 },
        { videoId: 81, videoCodec: "h264", start: 40, end: 50 },
      ];
      // A stand-in for the compilation player's wiring: a started play ends its autostart, an ended item
      // starts the next one, and the next item is sought to its start while autostart is on.
      function Compilation() {
        const [index, setIndex] = React.useState(0);
        const [autostart, setAutostart] = React.useState(true);
        const [autostartToken, setAutostartToken] = React.useState(0);
        const seekRef = React.useRef<((time: number) => void) | null>(null);
        const item = items[index];
        React.useEffect(() => {
          if (autostart) seekRef.current?.(item.start);
        }, [autostart, autostartToken, item]);
        return (
          <VideoPlayer
            streamUrl={`/api/stream/video/${item.videoId}`}
            format="mp4"
            videoCodec={item.videoCodec}
            duration={120}
            videoId={item.videoId}
            detections={[]}
            trackingEnabled={false}
            autostart={autostart}
            autostartToken={autostartToken}
            onPlay={() => setAutostart(false)}
            onSeekRegister={(fn) => {
              seekRef.current = fn;
              if (autostart) fn(item.start);
            }}
            onEnded={() => {
              setAutostart(true);
              setAutostartToken((token) => token + 1);
              setIndex((current) => current + 1);
            }}
            clip={{ start: item.start, end: item.end, loop: false }}
          />
        );
      }
      const { container } = render(<Compilation />);
      const video = container.querySelector("video") as HTMLVideoElement;
      act(() => video.dispatchEvent(new Event("loadedmetadata")));
      video.currentTime = 10;
      act(() => video.dispatchEvent(new Event("timeupdate")));
      playMock.mockClear();

      await answer({ supported: true });
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/81"));
      expect(playMock).not.toHaveBeenCalled();
      act(() => video.dispatchEvent(new Event("loadedmetadata")));

      expect(video.currentTime).toBe(40);
      expect(playMock).toHaveBeenCalled();
    });

    const lookupPlayer = (videoId: number, props: Partial<React.ComponentProps<typeof VideoPlayer>> = {}) => (
      <VideoPlayer
        streamUrl={`/api/stream/video/${videoId}`}
        format="mp4"
        videoCodec="h264"
        audioCodec="aac"
        duration={120}
        videoId={videoId}
        detections={[]}
        trackingEnabled={false}
        {...props}
      />
    );

    it("keeps a waiting play through a later seek that does not ask to play", async () => {
      const answer = pendingAnswer();
      let seek: ((time: number, forcePlay?: boolean) => void) | undefined;
      const { container } = render(lookupPlayer(76, { onSeekRegister: (registered) => (seek = registered) }));
      const video = container.querySelector("video") as HTMLVideoElement;

      act(() => seek?.(20));
      act(() => seek?.(30, false));
      await answer({ supported: true });
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/76"));
      act(() => video.dispatchEvent(new Event("loadedmetadata")));

      expect(video.currentTime).toBe(30);
      expect(playMock).toHaveBeenCalledOnce();
    });

    it("drops a waiting play when the video changes before its source loads", async () => {
      const answer = pendingAnswer();
      let seek: ((time: number, forcePlay?: boolean) => void) | undefined;
      const onSeekRegister = (registered: (time: number, forcePlay?: boolean) => void) => (seek = registered);
      const { container, rerender } = render(lookupPlayer(77, { onSeekRegister }));
      const video = container.querySelector("video") as HTMLVideoElement;

      act(() => seek?.(20));
      rerender(lookupPlayer(78, { onSeekRegister }));
      await answer({ supported: true });
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/78"));
      act(() => video.dispatchEvent(new Event("loadedmetadata")));

      expect(playMock).not.toHaveBeenCalled();
    });

    it("drops a waiting play when playback is paused before the source loads", async () => {
      const answer = pendingAnswer();
      let seek: ((time: number, forcePlay?: boolean) => void) | undefined;
      let controls: VideoPlayerPlaybackControls | undefined;
      const { container } = render(
        lookupPlayer(79, {
          onSeekRegister: (registered) => (seek = registered),
          onPlaybackControlRegister: (registered) => {
            controls = registered;
            return () => {};
          },
        }),
      );
      const video = container.querySelector("video") as HTMLVideoElement;
      await waitFor(() => expect(controls).toBeDefined());

      act(() => seek?.(20));
      act(() => controls?.pause());
      await answer({ supported: true });
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/79"));
      act(() => video.dispatchEvent(new Event("loadedmetadata")));

      expect(video.currentTime).toBe(20);
      expect(playMock).not.toHaveBeenCalled();
    });

    it("does not end a clip from the previous source's position while it switches to a transcode", async () => {
      let answer: (verdict: { supported: boolean }) => void = () => {};
      decodingInfo.mockReturnValue(new Promise((resolve) => (answer = resolve)));
      const onEnded = vi.fn();
      let seek: ((time: number, forcePlay?: boolean) => void) | undefined;
      const { container } = render(
        <VideoPlayer
          streamUrl="/api/stream/video/75"
          format="mp4"
          videoCodec="hevc"
          audioCodec="aac"
          duration={120}
          videoId={75}
          detections={[]}
          trackingEnabled={false}
          onEnded={onEnded}
          onSeekRegister={(registeredSeek) => {
            seek = registeredSeek;
          }}
          clip={{ start: 20, end: 30, loop: false }}
        />,
      );
      const video = container.querySelector("video") as HTMLVideoElement;
      act(() => seek?.(20));

      await act(async () => answer({ supported: false }));
      await waitFor(() =>
        expect(container.querySelector("source")).toHaveAttribute(
          "src",
          "/api/stream/video/75/transcode?resolution=720p&start=20",
        ),
      );
      // The element still reports the position the seek gave it, not one in the transcode.
      act(() => video.dispatchEvent(new Event("timeupdate")));
      expect(onEnded).not.toHaveBeenCalled();

      act(() => video.dispatchEvent(new Event("loadedmetadata")));
      expect(video.currentTime).toBe(0);
      expect(playMock).toHaveBeenCalledOnce();
      act(() => video.dispatchEvent(new Event("timeupdate")));
      expect(onEnded).not.toHaveBeenCalled();

      video.currentTime = 10;
      act(() => video.dispatchEvent(new Event("timeupdate")));
      expect(onEnded).toHaveBeenCalledOnce();
    });

    it("lets the viewer pick Direct after a capability transcode", async () => {
      decodingInfo.mockResolvedValue({ supported: false });
      const { container } = render(player(73, "mp4", "hevc"));
      await waitFor(() => expect(container.querySelector("source")?.getAttribute("src")).toContain("/transcode"));

      fireEvent.click(screen.getByTitle("Video quality"));
      fireEvent.click(screen.getByRole("button", { name: "Direct" }));

      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/73"));
    });
  });

  describe("frozen-video watchdog", () => {
    afterEach(() => {
      vi.useRealTimers();
    });

    // Plays the Direct source as a browser that dropped an undecodable video track would: the clock
    // advances, readyState is high, and there is no picture.
    const playWithoutPicture = (video: HTMLVideoElement, { paused = false } = {}) => {
      let time = 0;
      Object.defineProperty(video, "paused", { configurable: true, get: () => paused });
      Object.defineProperty(video, "readyState", { configurable: true, get: () => 4 });
      Object.defineProperty(video, "videoWidth", { configurable: true, get: () => 0 });
      Object.defineProperty(video, "currentTime", {
        configurable: true,
        get: () => time,
        set: (value: number) => {
          time = value;
        },
      });
      video.getBoundingClientRect = () => new DOMRect(0, 0, 640, 360);
      return {
        advance(seconds: number) {
          if (!paused) time += seconds;
        },
      };
    };

    const player = (videoId: number, videoCodec = "mpeg4") => (
      <VideoPlayer
        streamUrl={`/api/stream/video/${videoId}`}
        format="mov"
        videoCodec={videoCodec}
        audioCodec="aac"
        duration={120}
        videoId={videoId}
        detections={[]}
        trackingEnabled={false}
      />
    );

    const tick = (clock: { advance(seconds: number): void }, samples: number) => {
      for (let i = 0; i < samples; i++) {
        clock.advance(0.5);
        act(() => {
          vi.advanceTimersByTime(500);
        });
      }
    };

    it("switches to the transcode once when time advances with no decoded picture", async () => {
      vi.useFakeTimers({ toFake: ["setInterval", "clearInterval"] });
      // mpeg4 is probed; jsdom gives no answer, so playback stays on Direct behind the watchdog.
      const { container } = render(player(80));
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/80"));
      const video = container.querySelector("video") as HTMLVideoElement;
      const clock = playWithoutPicture(video);

      tick(clock, 8);

      await waitFor(() =>
        expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/80/transcode?start=2.5"),
      );
      expectNoSwitchNotice();
      expect(screen.getByTitle("Video quality")).toHaveTextContent("Source");
    });

    it("does not switch a paused video", async () => {
      vi.useFakeTimers({ toFake: ["setInterval", "clearInterval"] });
      const { container } = render(player(81));
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/81"));
      const clock = playWithoutPicture(container.querySelector("video") as HTMLVideoElement, { paused: true });

      tick(clock, 12);

      expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/81");
    });

    it("does not watch a file without a known video stream", async () => {
      vi.useFakeTimers({ toFake: ["setInterval", "clearInterval"] });
      const { container } = render(player(82, ""));
      await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/82"));
      const clock = playWithoutPicture(container.querySelector("video") as HTMLVideoElement);

      tick(clock, 12);

      expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/82");
    });
  });

  describe("native HLS browsers", () => {
    const HLS_TYPE = "application/vnd.apple.mpegurl";
    let canPlayTypeDescriptor: PropertyDescriptor | undefined;

    beforeEach(() => {
      canPlayTypeDescriptor = Object.getOwnPropertyDescriptor(HTMLMediaElement.prototype, "canPlayType");
      Object.defineProperty(HTMLMediaElement.prototype, "canPlayType", {
        configurable: true,
        writable: true,
        value: (type: string) => (type === HLS_TYPE ? "maybe" : ""),
      });
      fetchMock.mockImplementation((input) =>
        String(input).includes("/resolutions")
          ? Promise.resolve(
              new Response(JSON.stringify(["360p", "720p"]), {
                status: 200,
                headers: { "Content-Type": "application/json" },
              }),
            )
          : Promise.resolve(new Response(null, { status: 200 })),
      );
    });

    afterEach(() => {
      if (canPlayTypeDescriptor) {
        Object.defineProperty(HTMLMediaElement.prototype, "canPlayType", canPlayTypeDescriptor);
      } else {
        delete (HTMLMediaElement.prototype as unknown as Record<string, unknown>).canPlayType;
      }
    });

    const player = (videoId: number, format: string) => (
      <VideoPlayer
        streamUrl={`/api/stream/video/${videoId}`}
        format={format}
        duration={120}
        videoId={videoId}
        detections={[]}
        trackingEnabled={false}
      />
    );

    it("defaults an HEVC source to the HLS transcode without a notice", async () => {
      const { container } = render(
        <VideoPlayer
          streamUrl="/api/stream/video/65"
          format="mp4"
          videoCodec="hevc"
          duration={120}
          videoId={65}
          detections={[]}
          trackingEnabled={false}
        />,
      );

      await waitFor(() =>
        expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/65/hls/720p.m3u8"),
      );
      expectNoSwitchNotice();
      expect(screen.getByTitle("Video quality")).toHaveTextContent("720p");
    });

    describe("HEVC files with stream details", () => {
      const decodingInfo = vi.fn();

      beforeEach(() => {
        decodingInfo.mockReset().mockResolvedValue({ supported: true, smooth: false, powerEfficient: true });
        Object.defineProperty(navigator, "mediaCapabilities", { configurable: true, value: { decodingInfo } });
      });

      afterEach(() => {
        vi.useRealTimers();
        delete (navigator as unknown as Record<string, unknown>).mediaCapabilities;
      });

      const hevcPlayer = (
        videoId: number,
        { tag = "hvc1", format = "mp4", probed = true }: { tag?: string; format?: string; probed?: boolean } = {},
      ) => (
        <VideoPlayer
          streamUrl={`/api/stream/video/${videoId}`}
          format={format}
          videoCodec="hevc"
          audioCodec="aac"
          sourceDetails={{
            width: 1920,
            height: 1080,
            frameRate: 60,
            bitRate: 60_000_000,
            probe: probed
              ? { probeVersion: 2, videoCodecTag: tag, videoProfile: "Main", videoLevel: 120 }
              : { probeVersion: 0 },
          }}
          duration={120}
          videoId={videoId}
          detections={[]}
          trackingEnabled={false}
        />
      );

      it("plays an hvc1 file directly when the device reports it can decode it", async () => {
        const { container } = render(hevcPlayer(66));

        await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/66"));
        expect(decodingInfo).toHaveBeenCalledWith({
          type: "file",
          video: {
            contentType: 'video/mp4; codecs="hvc1.1.6.L120.B0"',
            width: 1920,
            height: 1080,
            bitrate: 60_000_000,
            framerate: 60,
          },
        });
      });

      it("transcodes an hvc1 file the device cannot decode", async () => {
        decodingInfo.mockResolvedValue({ supported: false, smooth: false, powerEfficient: false });
        const { container } = render(hevcPlayer(67));

        await waitFor(() =>
          expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/67/hls/720p.m3u8"),
        );
      });

      it.each([
        ["an hev1 file", { tag: "hev1" }],
        ["a Matroska file", { format: "mkv" }],
        ["a file no scan has re-read", { probed: false }],
      ])("transcodes %s without asking the decoder", async (_name, options) => {
        const { container } = render(hevcPlayer(68, options));

        await waitFor(() =>
          expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/68/hls/720p.m3u8"),
        );
        expect(decodingInfo).not.toHaveBeenCalled();
      });

      it("does not ask again when an unchanged file is fetched again", async () => {
        const { container, rerender } = render(hevcPlayer(69));
        await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/69"));

        rerender(hevcPlayer(69));

        expect(decodingInfo).toHaveBeenCalledOnce();
      });

      it("moves a directly played file to the transcode when no picture is decoded", async () => {
        vi.useFakeTimers({ toFake: ["setInterval", "clearInterval"] });
        const { container } = render(hevcPlayer(70));
        await waitFor(() => expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/70"));
        const video = container.querySelector("video") as HTMLVideoElement;
        let time = 0;
        Object.defineProperty(video, "paused", { configurable: true, get: () => false });
        Object.defineProperty(video, "readyState", { configurable: true, get: () => 4 });
        Object.defineProperty(video, "videoWidth", { configurable: true, get: () => 0 });
        Object.defineProperty(video, "currentTime", {
          configurable: true,
          get: () => time,
          set: (value: number) => {
            time = value;
          },
        });
        video.getBoundingClientRect = () => new DOMRect(0, 0, 640, 360);
        // The source shows up before React runs the effect that starts the watchdog's timer.
        while (vi.getTimerCount() === 0) await act(() => new Promise<void>((resolve) => setTimeout(resolve, 0)));

        for (let i = 0; i < 8; i++) {
          time += 0.5;
          act(() => {
            vi.advanceTimersByTime(500);
          });
        }

        await waitFor(() =>
          expect(container.querySelector("source")).toHaveAttribute(
            "src",
            expect.stringContaining("/api/stream/video/70/hls/720p.m3u8"),
          ),
        );
      });
    });

    it("delivers a compatibility transcode as an HLS playlist", async () => {
      const { container } = render(player(61, "wmv"));

      await waitFor(() =>
        expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/61/hls/720p.m3u8"),
      );
      expect(container.querySelector("source")).toHaveAttribute("type", HLS_TYPE);
    });

    it("seeks an HLS transcode by requesting a playlist that starts at the target", async () => {
      const { container } = render(player(62, "mp4"));
      const video = container.querySelector("video") as HTMLVideoElement;
      fireEvent.loadedMetadata(video);

      const qualityButton = await screen.findByTitle("Video quality");
      fireEvent.click(qualityButton);
      fireEvent.click(screen.getByRole("button", { name: "360p" }));
      await waitFor(() =>
        expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/62/hls/360p.m3u8"),
      );
      fireEvent.loadedMetadata(video);

      fireEvent.keyDown(window, { key: "ArrowRight" });
      fireEvent.keyDown(window, { key: "ArrowRight" });

      // The playlist encodes from the seek target, so media time 0 is 0:10 of the original.
      await waitFor(() =>
        expect(container.querySelector("source")).toHaveAttribute("src", "/api/stream/video/62/hls/360p.m3u8?start=10"),
      );
      expect(container.querySelector("source")).toHaveAttribute("type", HLS_TYPE);
      expect(container).toHaveTextContent("0:10 / 2:00");
    });

    it("keeps the piped transcode on Chromium even though its HLS probe answers maybe", async () => {
      const userAgentDescriptor = Object.getOwnPropertyDescriptor(Navigator.prototype, "userAgent");
      Object.defineProperty(navigator, "userAgent", {
        configurable: true,
        value: "Mozilla/5.0 (X11; Linux x86_64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/152.0.0.0 Safari/537.36",
      });
      try {
        const { container } = render(player(64, "wmv"));

        await waitFor(() =>
          expect(container.querySelector("source")).toHaveAttribute(
            "src",
            "/api/stream/video/64/transcode?resolution=720p",
          ),
        );
      } finally {
        delete (navigator as unknown as Record<string, unknown>).userAgent;
        if (userAgentDescriptor) Object.defineProperty(Navigator.prototype, "userAgent", userAgentDescriptor);
      }
    });

    it("keeps the piped transcode when the browser has no native HLS", async () => {
      Object.defineProperty(HTMLMediaElement.prototype, "canPlayType", {
        configurable: true,
        writable: true,
        value: () => "",
      });
      const { container } = render(player(63, "wmv"));

      await waitFor(() =>
        expect(container.querySelector("source")).toHaveAttribute(
          "src",
          "/api/stream/video/63/transcode?resolution=720p",
        ),
      );
      expect(container.querySelector("source")).toHaveAttribute("type", "video/mp4");
    });
  });
});

describe("VideoPlayer seek-bar preview", () => {
  beforeEach(() => {
    // Resetting restores defaultFetch, the implementation the mock was created with.
    fetchMock.mockReset();
  });

  // Twelve 10-second tiles laid out four per row on a 640x270 sheet.
  const sprites = {
    entries: Array.from({ length: 12 }, (_, i) => ({
      start: i * 10,
      end: (i + 1) * 10,
      x: (i % 4) * 160,
      y: Math.floor(i / 4) * 90,
      w: 160,
      h: 90,
    })),
    imageUrl: "/api/stream/video/1/sprite",
    sheetWidth: 640,
    sheetHeight: 270,
    capturedMidTile: false,
  };

  // The player itself measures at the jsdom default top of 0, so `barTop` is the room above the bar.
  function renderWithSeekBar(props: Partial<React.ComponentProps<typeof VideoPlayer>> = {}, barTop = 500) {
    const result = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
        seekPreviewSprites={sprites}
        {...props}
      />,
    );
    const seekBar = result.container.querySelector(".group\\/seek") as HTMLDivElement;
    vi.spyOn(seekBar, "getBoundingClientRect").mockReturnValue({
      left: 0,
      top: barTop,
      right: 400,
      bottom: barTop + 16,
      width: 400,
      height: 16,
      x: 0,
      y: barTop,
      toJSON: () => ({}),
    });
    return { ...result, seekBar };
  }

  it("shows the sprite tile and time under the pointer and hides it on leave", () => {
    const { seekBar } = renderWithSeekBar();

    fireEvent.pointerMove(seekBar, { pointerType: "mouse", clientX: 300 });

    const preview = screen.getByTestId("seek-preview");
    expect(preview).toHaveTextContent("1:30");
    const tile = preview.firstElementChild as HTMLElement;
    // 90s is tile 9: column 1, row 2.
    expect(tile.style.backgroundPosition).toBe("-160px -180px");
    expect(tile.style.backgroundImage).toContain("/api/stream/video/1/sprite");

    fireEvent.pointerLeave(seekBar);
    expect(screen.queryByTestId("seek-preview")).not.toBeInTheDocument();
  });

  it("maps clip timelines to the media's own sprite times", () => {
    const { seekBar } = renderWithSeekBar({ clip: { start: 60, end: 120 } });

    fireEvent.pointerMove(seekBar, { pointerType: "mouse", clientX: 200 });

    const preview = screen.getByTestId("seek-preview");
    expect(preview).toHaveTextContent("0:30");
    expect((preview.firstElementChild as HTMLElement).style.backgroundPosition).toBe("-160px -180px");
  });

  it("shrinks the preview to fit a short player", () => {
    // 100px above the bar leaves 70px for the tile once the label and margin are taken out.
    const { seekBar } = renderWithSeekBar({}, 100);

    fireEvent.pointerMove(seekBar, { pointerType: "mouse", clientX: 300 });

    const tile = screen.getByTestId("seek-preview").firstElementChild as HTMLElement;
    expect(tile.style.width).toBe("124px");
    expect(tile.style.height).toBe("70px");
  });

  it("keeps portrait tiles within the preview box height", () => {
    const portrait = {
      ...sprites,
      entries: sprites.entries.map((entry, i) => ({
        ...entry,
        x: (i % 4) * 90,
        y: Math.floor(i / 4) * 160,
        w: 90,
        h: 160,
      })),
      sheetWidth: 360,
      sheetHeight: 480,
    };
    const { seekBar } = renderWithSeekBar({ seekPreviewSprites: portrait });

    fireEvent.pointerMove(seekBar, { pointerType: "mouse", clientX: 300 });

    const tile = screen.getByTestId("seek-preview").firstElementChild as HTMLElement;
    expect(tile.style.width).toBe("50px");
    expect(tile.style.height).toBe("89px");
  });

  it.each([
    ["the video has no sprites", { seekPreviewSprites: null }, 500],
    ["the player is too short for a tile", {}, 40],
  ])("shows only the time when %s", (_, props, barTop) => {
    const { seekBar } = renderWithSeekBar(props, barTop);

    fireEvent.pointerMove(seekBar, { pointerType: "mouse", clientX: 300 });

    const preview = screen.getByTestId("seek-preview");
    expect(preview).toHaveTextContent("1:30");
    expect(preview.childElementCount).toBe(1);

    fireEvent.pointerLeave(seekBar);
    expect(screen.queryByTestId("seek-preview")).not.toBeInTheDocument();
  });

  it("does not show a time while the duration is unknown", () => {
    const { seekBar } = renderWithSeekBar({ seekPreviewSprites: null, duration: 0 });

    fireEvent.pointerMove(seekBar, { pointerType: "mouse", clientX: 300 });

    expect(screen.queryByTestId("seek-preview")).not.toBeInTheDocument();
  });

  it.each([
    ["with sprites", sprites],
    ["without sprites", null],
  ])("does not show a preview for touch %s", (_, seekPreviewSprites) => {
    const { seekBar } = renderWithSeekBar({ seekPreviewSprites });

    fireEvent.pointerMove(seekBar, { pointerType: "touch", clientX: 300 });

    expect(screen.queryByTestId("seek-preview")).not.toBeInTheDocument();
  });
});

describe("VideoPlayer idle controls", () => {
  // jsdom does no layout, so each test says what sits under the pointer.
  let underPointer: Element | null = null;

  beforeEach(() => {
    fetchMock.mockReset();
    underPointer = null;
    Object.defineProperty(document, "elementFromPoint", {
      configurable: true,
      value: vi.fn(() => underPointer),
    });
    vi.useFakeTimers();
  });

  afterEach(() => {
    vi.useRealTimers();
    Reflect.deleteProperty(document, "elementFromPoint");
  });

  function renderPlaying() {
    const result = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={120}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = result.container.querySelector("video")!;
    const seekBar = result.container.querySelector(".group\\/seek")!;
    const controls = seekBar.closest(".transition-opacity")!;
    const speedButton = screen.getByRole("button", { name: "1x" });
    Object.defineProperty(video, "paused", { configurable: true, value: false });
    fireEvent.play(video);
    // A browser sends both events for every mouse move over the player.
    const movePointer = (target: Element, pointerType = "mouse") => {
      underPointer = target;
      fireEvent.pointerMove(target, { pointerType, clientX: 300, clientY: 500 });
      fireEvent.mouseMove(target);
    };
    return { ...result, video, seekBar, controls, speedButton, movePointer };
  }

  it("opens playback options, navigates them and restores focus", () => {
    const { speedButton } = renderPlaying();
    speedButton.focus();
    fireEvent.click(speedButton);
    const menu = screen.getByRole("menu", { name: "Playback speed" });
    const options = menu.querySelectorAll("button");
    expect(options[0]).toHaveFocus();
    fireEvent.keyDown(options[0], { key: "ArrowDown" });
    expect(options[1]).toHaveFocus();
    fireEvent.keyDown(options[1], { key: "Escape" });
    expect(speedButton).toHaveFocus();
    fireEvent.keyDown(speedButton, { key: "Escape" });
    expect(document.body).toHaveFocus();
  });
  it("keeps playing controls visible while the pointer rests on the timeline or the buttons", () => {
    const { video, seekBar, controls, speedButton, movePointer } = renderPlaying();

    movePointer(seekBar);
    act(() => vi.advanceTimersByTime(7000));
    expect(controls).toHaveClass("opacity-100");
    expect(document.elementFromPoint).toHaveBeenLastCalledWith(300, 500);

    movePointer(speedButton);
    act(() => vi.advanceTimersByTime(7000));
    expect(controls).toHaveClass("opacity-100");

    movePointer(video);
    act(() => vi.advanceTimersByTime(3000));
    expect(controls).toHaveClass("opacity-0");
  });

  it("does not hold the controls over the shaded area above them", () => {
    const { controls, movePointer } = renderPlaying();

    movePointer(controls);
    act(() => vi.advanceTimersByTime(3000));
    expect(controls).toHaveClass("opacity-0");
  });

  it("hides the controls after a menu pick leaves a still pointer over the picture", () => {
    const { video, controls, speedButton, movePointer } = renderPlaying();

    fireEvent.click(speedButton);
    const faster = screen.getByRole("button", { name: "1.5x" });
    movePointer(faster);
    fireEvent.click(faster);
    expect(faster).not.toBeInTheDocument();

    // The menu closed under the pointer, which sends no leave and no move.
    underPointer = video;
    act(() => vi.advanceTimersByTime(3000));
    expect(controls).toHaveClass("opacity-0");
  });

  it("hides the controls once the layout moves them away from a still pointer", () => {
    const { video, seekBar, controls, movePointer } = renderPlaying();

    movePointer(seekBar);
    act(() => vi.advanceTimersByTime(3000));
    expect(controls).toHaveClass("opacity-100");

    underPointer = video;
    act(() => vi.advanceTimersByTime(3000));
    expect(controls).toHaveClass("opacity-0");
  });

  it.each(["touch", "pen"])("does not hold the controls for a %s that lands on them", (pointerType) => {
    const { seekBar, controls, movePointer } = renderPlaying();

    movePointer(seekBar, pointerType);
    act(() => vi.advanceTimersByTime(3000));
    expect(controls).toHaveClass("opacity-0");
  });

  it("holds the controls beside the ends of the timeline", () => {
    const { seekBar, controls, movePointer } = renderPlaying();

    movePointer(seekBar.parentElement!);
    act(() => vi.advanceTimersByTime(7000));
    expect(controls).toHaveClass("opacity-100");
  });

  it("keeps the controls of a paused video visible wherever the pointer is", () => {
    const { video, controls, movePointer } = renderPlaying();
    Object.defineProperty(video, "paused", { configurable: true, value: true });

    movePointer(video);
    act(() => vi.advanceTimersByTime(7000));
    expect(controls).toHaveClass("opacity-100");
  });

  it("forgets the pointer once it leaves the player", () => {
    const { seekBar, controls, movePointer } = renderPlaying();

    movePointer(seekBar);
    fireEvent.mouseLeave(seekBar.closest(".group")!);
    // A keyboard shortcut shows the controls again without a pointer over them.
    fireEvent.keyDown(window, { key: "ArrowRight" });
    expect(controls).toHaveClass("opacity-100");
    act(() => vi.advanceTimersByTime(3000));
    expect(controls).toHaveClass("opacity-0");
  });

  it("forgets the pointer position when fullscreen moves the player under it", () => {
    const { seekBar, controls, movePointer } = renderPlaying();

    movePointer(seekBar);
    act(() => document.dispatchEvent(new Event("fullscreenchange")));
    act(() => vi.advanceTimersByTime(3000));
    expect(controls).toHaveClass("opacity-0");
  });

  it("stops checking for a resting pointer once the player unmounts", () => {
    const { seekBar, movePointer, unmount } = renderPlaying();

    movePointer(seekBar);
    act(() => vi.advanceTimersByTime(3000));
    unmount();
    const elementFromPoint = vi.mocked(document.elementFromPoint);
    elementFromPoint.mockClear();
    act(() => vi.advanceTimersByTime(30000));
    expect(elementFromPoint).not.toHaveBeenCalled();
  });
});

describe("VideoPlayer touch and long-skip seeking", () => {
  beforeEach(() => {
    resetServerAvailabilityForTests();
    fetchMock.mockReset();
    vi.useFakeTimers({ toFake: ["Date", "setTimeout", "clearTimeout"] });
    vi.setSystemTime(10_000);
  });

  afterEach(() => {
    vi.useRealTimers();
  });

  function renderPlayer() {
    const { container } = render(
      <VideoPlayer
        streamUrl="/api/stream/video/1"
        format="mp4"
        duration={600}
        videoId={1}
        detections={[]}
        trackingEnabled={false}
      />,
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    // jsdom lays nothing out: give the video a 300 px wide box so its thirds are 100 px each.
    video.getBoundingClientRect = () => ({ left: 0, top: 0, width: 300, height: 200 }) as DOMRect;
    // jsdom's media element never changes state; let play/pause flip `paused` as a browser would.
    let paused = true;
    Object.defineProperty(video, "paused", { configurable: true, get: () => paused });
    const play = vi.fn(() => {
      paused = false;
      return Promise.resolve();
    });
    const pause = vi.fn(() => {
      paused = true;
    });
    video.play = play;
    video.pause = pause;
    fireEvent.loadedMetadata(video);
    video.currentTime = 100;
    fireEvent.timeUpdate(video);
    return { container, video, play, pause, isPaused: () => paused };
  }

  function tap(video: HTMLVideoElement, clientX: number, pointerType = "touch") {
    fireEvent.pointerDown(video, { pointerType, clientX });
    fireEvent.click(video, { clientX });
  }

  it("toggles playback on a single touch tap straight away, in every third", () => {
    const { video, isPaused } = renderPlayer();

    tap(video, 280);
    expect(isPaused()).toBe(false);
    act(() => vi.advanceTimersByTime(1000));
    tap(video, 20);
    expect(isPaused()).toBe(true);
    act(() => vi.advanceTimersByTime(1000));
    tap(video, 150);
    expect(isPaused()).toBe(false);
    expect(video.currentTime).toBe(100);
  });

  it("seeks forward on a double tap on the right third and keeps the playback state", () => {
    const { container, video, isPaused } = renderPlayer();

    tap(video, 280);
    act(() => vi.advanceTimersByTime(150));
    tap(video, 270);

    expect(video.currentTime).toBe(110);
    expect(isPaused()).toBe(true);
    expect(container.querySelector('[data-testid="double-tap-seek-indicator"]')).toHaveTextContent("+10s");
  });

  it("seeks backward on the left third and accumulates repeated taps in the indicator", () => {
    const { container, video } = renderPlayer();

    tap(video, 20);
    act(() => vi.advanceTimersByTime(150));
    tap(video, 30);
    act(() => vi.advanceTimersByTime(150));
    tap(video, 25);

    expect(video.currentTime).toBe(80);
    const indicator = () => container.querySelector('[data-testid="double-tap-seek-indicator"]');
    expect(indicator()).toHaveTextContent("−20s");
    act(() => vi.advanceTimersByTime(1000));
    expect(indicator()).toBeNull();
  });

  it("does not seek on a double tap in the middle third", () => {
    const { container, video } = renderPlayer();

    tap(video, 150);
    act(() => vi.advanceTimersByTime(150));
    tap(video, 150);

    expect(video.currentTime).toBe(100);
    expect(container.querySelector('[data-testid="double-tap-seek-indicator"]')).toBeNull();
  });

  it("does not enter fullscreen from a double tap that seeked, but still does from the middle", () => {
    const requestFullscreen = vi.fn(() => Promise.resolve());
    const { container, video } = renderPlayer();
    (container.firstElementChild as HTMLElement).requestFullscreen = requestFullscreen;

    tap(video, 280);
    act(() => vi.advanceTimersByTime(150));
    tap(video, 280);
    fireEvent.doubleClick(video);
    expect(requestFullscreen).not.toHaveBeenCalled();

    act(() => vi.advanceTimersByTime(1000));
    tap(video, 150);
    act(() => vi.advanceTimersByTime(150));
    tap(video, 150);
    fireEvent.doubleClick(video);
    expect(requestFullscreen).toHaveBeenCalledOnce();
  });

  it("leaves mouse double clicks alone", () => {
    const { video, play, pause } = renderPlayer();

    tap(video, 280, "mouse");
    act(() => vi.advanceTimersByTime(150));
    tap(video, 280, "mouse");

    expect(video.currentTime).toBe(100);
    expect(play).toHaveBeenCalledOnce();
    expect(pause).toHaveBeenCalledOnce();
  });

  it("continues into the timeline and playback controls after clicking the picture", async () => {
    vi.useRealTimers();
    const { video } = renderPlayer();
    const user = userEvent.setup();
    tap(video, 150, "mouse");
    expect(video).toHaveFocus();
    await user.tab();
    expect(screen.getByRole("slider", { name: "Seek" })).toHaveFocus();
    await user.tab();
    expect(screen.getByRole("button", { name: /^Play$|^Pause$/ })).toHaveFocus();
  });

  it("releases Tab focus on Escape so Space plays and pauses from the timeline and nearby controls", async () => {
    vi.useRealTimers();
    const { video, isPaused } = renderPlayer();
    const user = userEvent.setup();
    render(<input type="range" aria-label="Rating" />);
    tap(video, 150, "mouse");
    await user.tab();
    expect(screen.getByRole("slider", { name: "Seek" })).toHaveFocus();
    expect(isPaused()).toBe(false);
    await user.keyboard("{Escape} ");
    expect(document.body).toHaveFocus();
    expect(isPaused()).toBe(true);

    screen.getByRole("slider", { name: "Rating" }).focus();
    await user.keyboard("{Escape} ");
    expect(document.body).toHaveFocus();
    expect(isPaused()).toBe(false);

    const mute = screen.getByRole("button", { name: /^Mute$|^Unmute$/ });
    mute.focus();
    const wasMuted = video.muted;
    await user.keyboard(" ");
    expect(video.muted).toBe(!wasMuted);
    expect(isPaused()).toBe(false);
    await user.keyboard("{Escape} ");
    expect(video.muted).toBe(!wasMuted);
    expect(isPaused()).toBe(true);
  });

  it("leaves focus alone for modified or handled Escape and while a dialog owns the keyboard", () => {
    renderPlayer();
    const volume = screen.getByRole("slider", { name: "Volume" });
    volume.focus();
    fireEvent.keyDown(volume, { key: "Escape", shiftKey: true });
    expect(volume).toHaveFocus();
    volume.addEventListener("keydown", (event) => event.preventDefault(), { once: true });
    fireEvent.keyDown(volume, { key: "Escape" });
    expect(volume).toHaveFocus();
    render(
      <div role="dialog">
        <button>Close dialog</button>
      </div>,
    );
    const close = screen.getByRole("button", { name: "Close dialog" });
    close.focus();
    fireEvent.keyDown(close, { key: "Escape" });
    expect(close).toHaveFocus();
  });

  it("offers keyboard sliders for the timeline and volume", () => {
    const { video } = renderPlayer();
    const seek = screen.getByRole("slider", { name: "Seek" });
    fireEvent.change(seek, { target: { value: "42" } });
    expect(video.currentTime).toBe(42);
    fireEvent.change(screen.getByRole("slider", { name: "Volume" }), { target: { value: "25" } });
    expect(video.volume).toBe(0.25);
    expect(video.muted).toBe(false);
  });

  it("skips a minute forward and back with Shift+Up and Shift+Down", () => {
    const { video } = renderPlayer();

    fireEvent.keyDown(window, { key: "ArrowUp", shiftKey: true });
    expect(video.currentTime).toBe(160);
    fireEvent.timeUpdate(video);

    fireEvent.keyDown(window, { key: "ArrowDown", shiftKey: true });
    expect(video.currentTime).toBe(100);
    fireEvent.timeUpdate(video);

    // Without Shift the arrows still change the volume and do not seek.
    fireEvent.keyDown(window, { key: "ArrowDown" });
    expect(video.currentTime).toBe(100);
  });
});
