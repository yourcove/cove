import React from "react";
import { act, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { VideoFileSubtitleTrack } from "../api/types";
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

const track = (language: string, values: Partial<VideoFileSubtitleTrack> = {}): VideoFileSubtitleTrack => ({
  codec: "mov_text",
  language,
  isDefault: false,
  isForced: false,
  ...values,
});
const CAPTIONS = [{ id: 7, languageCode: "en", captionType: "srt", filename: "a.en.srt" }];

function player(props: Partial<React.ComponentProps<typeof VideoPlayer>> = {}) {
  return (
    <VideoPlayer
      streamUrl="/api/stream/video/1"
      format="mp4"
      duration={120}
      videoId={1}
      subtitleTracks={[track("ger"), track("fre")]}
      trackingEnabled={false}
      {...props}
    />
  );
}

const menuButton = () => screen.getByRole("button", { name: "Subtitles" });
const sources = (container: HTMLElement) =>
  Array.from(container.querySelectorAll("track"), (element) => element.getAttribute("src"));

// jsdom has no text tracks and loads nothing.
function markLoaded(element: HTMLTrackElement) {
  Object.defineProperty(element, "track", { configurable: true, value: { mode: "showing", cues: null } });
  Object.defineProperty(element, "readyState", { configurable: true, value: 2 });
  fireEvent.load(element);
}

function pick(name: string) {
  fireEvent.click(menuButton());
  fireEvent.click(screen.getByRole("button", { name }));
}

describe("VideoPlayer subtitles", () => {
  beforeEach(() => {
    vi.stubGlobal(
      "ResizeObserver",
      class {
        observe() {}
        unobserve() {}
        disconnect() {}
      },
    );
    vi.stubGlobal("localStorage", { getItem: () => null, setItem: () => {}, removeItem: () => {} });
    // The transcode ladder stays in flight, so nothing settles after a test.
    vi.stubGlobal("fetch", () => new Promise<Response>(() => {}));
    for (const method of ["play", "pause", "load"]) {
      Object.defineProperty(HTMLMediaElement.prototype, method, { configurable: true, value: vi.fn(async () => {}) });
    }
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
  });

  it("offers no menu when the video has no subtitles that can be shown", () => {
    render(player({ subtitleTracks: [track("eng", { codec: "hdmv_pgs_subtitle" })] }));
    expect(screen.queryByRole("button", { name: "Subtitles" })).not.toBeInTheDocument();
  });

  it("reads a track inside the video only once it is chosen", () => {
    const { container } = render(player({ captions: CAPTIONS, fileId: 5 }));
    expect(sources(container)).toEqual(["/api/stream/video/1/caption/7?format=vtt"]);

    pick("French");
    expect(sources(container)).toEqual([
      "/api/stream/video/1/caption/7?format=vtt",
      "/api/stream/video/1/subtitles/1?fileId=5",
    ]);
    expect(menuButton()).toHaveAttribute("title", "Subtitles: French");

    pick("Off");
    expect(sources(container)).toHaveLength(1);
    expect(menuButton()).toHaveAttribute("title", "Subtitles: Off");
  });

  it("shows one subtitle file at a time", () => {
    const { container } = render(
      player({
        subtitleTracks: null,
        captions: [...CAPTIONS, { id: 8, languageCode: "es", captionType: "vtt", filename: "a.es.vtt" }],
      }),
    );
    const video = container.querySelector("video") as HTMLVideoElement;
    const textTracks = Array.from(container.querySelectorAll("track"), (element) => {
      const textTrack = { mode: "disabled", cues: null };
      Object.defineProperty(element, "track", { configurable: true, value: textTrack });
      return textTrack;
    });
    Object.defineProperty(video, "textTracks", { configurable: true, value: textTracks });

    pick("Spanish");
    expect(textTracks.map((textTrack) => textTrack.mode)).toEqual(["hidden", "showing"]);
    pick("English");
    expect(textTracks.map((textTrack) => textTrack.mode)).toEqual(["showing", "hidden"]);
    pick("Off");
    expect(textTracks.map((textTrack) => textTrack.mode)).toEqual(["hidden", "hidden"]);
  });

  it("keeps the language for the next video, whatever its code or place, and stays off once turned off", () => {
    const { container, rerender } = render(player());
    pick("French");

    const next = { videoId: 2, subtitleTracks: [track("fra", { isForced: true }), track("spa"), track("fr")] };
    rerender(player(next));
    expect(sources(container)).toEqual(["/api/stream/video/2/subtitles/2"]);

    rerender(player({ videoId: 3, subtitleTracks: [track("spa")] }));
    expect(sources(container)).toEqual([]);
    rerender(player(next));
    expect(sources(container)).toEqual(["/api/stream/video/2/subtitles/2"]);

    pick("Off");
    rerender(player());
    expect(sources(container)).toEqual([]);
  });

  it("keeps to forced subtitles on the next video", () => {
    const { container, rerender } = render(player({ subtitleTracks: [track("eng", { isForced: true })] }));
    pick("English · forced");
    rerender(player({ videoId: 2, subtitleTracks: [track("eng"), track("eng", { isForced: true })] }));
    expect(sources(container)).toEqual(["/api/stream/video/2/subtitles/1"]);
    rerender(player({ videoId: 3, subtitleTracks: [track("eng")] }));
    expect(sources(container)).toEqual([]);
  });

  it("waits for the track of the next video, also when it has the same position", () => {
    vi.useFakeTimers();
    const { container, rerender } = render(player());
    pick("French");
    const element = container.querySelector("track")!;
    markLoaded(element);

    rerender(player({ videoId: 2 }));
    expect(container.querySelector("track")).not.toBe(element);
    act(() => vi.advanceTimersByTime(500));
    expect(screen.getByRole("status")).toHaveTextContent("Loading subtitles…");
  });

  it("does not leave the loading message behind when another track is chosen meanwhile", () => {
    vi.useFakeTimers();
    const { container } = render(player({ captions: CAPTIONS }));
    pick("English");
    act(() => vi.advanceTimersByTime(500));
    expect(screen.getByRole("status")).toBeInTheDocument();
    pick("Off");
    markLoaded(container.querySelector("track")!);
    pick("English");
    act(() => vi.advanceTimersByTime(500));
    expect(screen.queryByRole("status")).not.toBeInTheDocument();
  });

  it("reports a subtitle file that failed before it was chosen", () => {
    vi.useFakeTimers();
    const { container } = render(player({ captions: CAPTIONS }));
    Object.defineProperty(container.querySelector("track")!, "readyState", { configurable: true, value: 3 });
    pick("English");
    act(() => vi.advanceTimersByTime(1));
    expect(screen.getByRole("status")).toHaveTextContent("The subtitles could not be loaded");
  });

  it("says when a track takes long to read, and turns subtitles off when it cannot be read", () => {
    vi.useFakeTimers();
    const { container } = render(player());
    pick("German");
    expect(screen.queryByRole("status")).not.toBeInTheDocument();
    act(() => vi.advanceTimersByTime(500));
    expect(screen.getByRole("status")).toHaveTextContent("Loading subtitles…");
    markLoaded(container.querySelector("track")!);
    expect(screen.queryByRole("status")).not.toBeInTheDocument();

    pick("French");
    fireEvent.error(container.querySelector("track")!);
    expect(screen.getByRole("status")).toHaveTextContent("The subtitles could not be loaded");
    expect(menuButton()).toHaveAttribute("title", "Subtitles: Off");
    act(() => vi.advanceTimersByTime(7000));
    expect(screen.queryByRole("status")).not.toBeInTheDocument();
  });
});
