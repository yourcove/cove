/**
 * The depth track of a flat video: a small grey video, made ahead of time by an extension, that says how
 * near each part of the picture is. White is nearest. It has the video's own timestamps, so the depth of a
 * picture is found by the picture's time.
 *
 * It is decoded by the processor. The graphics card's decoder is busy with the video itself, and a second
 * video in it would make headset frames late, see `SmoothPlayer`.
 */
import type { VideoSample, VideoSampleSink } from "mediabunny";
import type { ExtensionFeatureDef } from "../api/types";

/** Decoded and waiting; a third of a second or so. */
const READ_AHEAD = 20;
/** The video is somewhere else now rather than a little further on. */
const JUMP_S = 2;
/** Two files round the same moment differently. */
const SAME_MOMENT_S = 0.002;
/** With nothing decoded beyond it, a depth picture is trusted for this long. */
const LASTS_S = 0.1;

export class DepthTrack {
  private state: "idle" | "loading" | "none" | "ready" | "failed" = "idle";
  private sink: Pick<VideoSampleSink, "samples"> | null = null;
  private closeInput: () => void = () => {};
  private waiting: VideoSample[] = [];
  /** The time of the depth in the texture. */
  private shown: number | null = null;
  private startedAt = 0;
  private reading = 0;
  private readDone = false;
  private wake: (() => void) | null = null;
  private disposed = false;

  constructor(
    /** Addresses that may have the track, asked in turn; one that has none answers 404. */
    private readonly sources: () => readonly string[],
    /** Puts a depth picture where the renderer finds it. */
    private readonly show: (picture: VideoFrame) => void,
    private readonly open: typeof openDepthTrack = openDepthTrack,
  ) {}

  /** For the panel: null when there is no track, a word while it cannot be used, "ready" when it can. */
  get status(): "loading" | "failed" | "ready" | null {
    return this.state === "idle" || this.state === "none" ? null : this.state;
  }

  /** Finds out whether there is a track, once. */
  look() {
    if (this.state === "idle") void this.start();
  }

  /** Looks for the track again after it failed. */
  retry() {
    if (this.state === "failed") this.state = "idle";
  }

  /**
   * Called every headset frame with the time of the picture shown, or null while none is certain. `heading`
   * is where the video is or is going, so that depth is on its way there. Returns whether the depth shown
   * belongs to the picture.
   */
  follow(picture: number | null, heading: number): boolean {
    if (this.state !== "ready") return false;
    const time = picture ?? heading;
    const last = this.waiting.at(-1)?.timestamp ?? this.shown ?? this.startedAt;
    const first = this.shown ?? this.startedAt;
    if (this.reading === 0 || time < first - SAME_MOMENT_S || (!this.readDone && time > last + JUMP_S)) this.seek(time);
    if (picture == null) return false;

    let due: VideoSample | null = null;
    while (this.waiting.length > 0 && this.waiting[0]!.timestamp <= picture + SAME_MOMENT_S) {
      due?.close();
      due = this.waiting.shift()!;
    }
    if (due) {
      this.shown = due.timestamp;
      const frame = due.toVideoFrame();
      this.show(frame);
      frame.close();
      due.close();
      this.wakeReader();
    }
    if (this.shown == null || this.shown > picture + SAME_MOMENT_S) return false;
    // Whatever waits comes later than this picture, so what is shown is its depth.
    return this.waiting.length > 0 || picture - this.shown < LASTS_S;
  }

  private async start() {
    this.state = "loading";
    try {
      const track = await this.open(this.sources());
      if (this.disposed) {
        track?.close();
        return;
      }
      this.state = track ? "ready" : "none";
      this.sink = track?.sink ?? null;
      this.closeInput = track?.close ?? (() => {});
    } catch (error) {
      this.fail(error);
    }
  }

  private fail(error: unknown) {
    if (this.disposed) return;
    console.error("The video's depth cannot be shown:", error);
    this.release();
    this.state = "failed";
  }

  private seek(time: number) {
    this.drop();
    this.startedAt = time;
    this.shown = null;
    this.readDone = false;
    void this.read(++this.reading, time).catch((error: unknown) => this.fail(error));
  }

  private async read(reading: number, from: number) {
    const current = () => reading === this.reading && !this.disposed;
    for await (const sample of this.sink!.samples(from)) {
      if (!current()) {
        sample.close();
        return;
      }
      this.waiting.push(sample);
      while (current() && this.waiting.length >= READ_AHEAD)
        await new Promise<void>((resolve) => (this.wake = resolve));
      if (!current()) return;
    }
    if (current()) this.readDone = true;
  }

  private wakeReader() {
    this.wake?.();
    this.wake = null;
  }

  private drop() {
    for (const sample of this.waiting) sample.close();
    this.waiting = [];
    this.wakeReader();
  }

  private release() {
    this.reading++;
    this.drop();
    this.closeInput();
    this.closeInput = () => {};
    this.sink = null;
    this.reading = 0;
    this.shown = null;
  }

  dispose() {
    this.disposed = true;
    this.release();
  }
}

/** The first of `sources` that has a track, or null when none has. */
export async function openDepthTrack(
  sources: readonly string[],
): Promise<{ sink: Pick<VideoSampleSink, "samples">; close: () => void } | null> {
  for (const url of sources) {
    const answer = await fetch(url, { method: "HEAD" });
    if (answer.status === 404) continue;
    if (!answer.ok) throw new Error(`${url} answered ${answer.status}`);
    const { ALL_FORMATS, Input, UrlSource, VideoSampleSink } = await import("mediabunny");
    const input = new Input({ formats: ALL_FORMATS, source: new UrlSource(url) });
    try {
      const track = await input.getPrimaryVideoTrack();
      const config = await track?.getDecoderConfig();
      if (!track || !config) throw new Error(`${url} is not a video`);
      const software = { ...config, hardwareAcceleration: "prefer-software" } as const;
      const inSoftware = (await VideoDecoder.isConfigSupported(software)).supported === true;
      const hardwareAcceleration = inSoftware ? "prefer-software" : "no-preference";
      return { sink: new VideoSampleSink(track, { hardwareAcceleration }), close: () => input.dispose() };
    } catch (error) {
      input.dispose();
      throw error;
    }
  }
  return null;
}

/**
 * Where an extension keeps depth tracks: its `video.depthTrack` feature has a `url` with `{entityId}` in place
 * of the video. The file is added when it is not the video's primary one.
 */
export function depthTrackUrl(feature: ExtensionFeatureDef, videoId: number, fileId?: number): string | null {
  const url = feature.key === "video.depthTrack" ? feature.options?.url : undefined;
  if (!url) return null;
  const forVideo = url.replace("{entityId}", String(videoId));
  return fileId == null ? forVideo : `${forVideo}${forVideo.includes("?") ? "&" : "?"}fileId=${fileId}`;
}
