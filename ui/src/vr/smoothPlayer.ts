/**
 * Plays a video file with its frames decoded a little ahead of time.
 *
 * Taking a frame from a video element waits until the graphics card's decoder is done with whatever it is
 * decoding, and the element keeps it busy nearly all the time: at 8K that makes every few headset frames
 * late. Here the next frame is only given to the decoder right after one was copied, so that it is idle
 * again by the next copy.
 *
 * It behaves like a media element: position, play, pause, seek, rate and the usual events.
 */
import type { EncodedPacket, EncodedPacketSink } from "mediabunny";
import { SmoothSound } from "./smoothSound";

const TEXTURES = 5;
// Given to the decoder and not back yet. Graphics cards hold two or three; the processor's decoder works on
// many at once and returns nothing for the first 17.
const MOST_IN_DECODER = 32;
const READ_AHEAD_S = 5;
// Without a new picture for this long, everything waits for more rather than running on without one.
const STALLED_S = 0.25;
// Reaching a moment means decoding everything since the key frame before it, at some 90 frames a second for
// 8K. Files with key frames further apart than this are only sought to the nearest one.
const EXACT_SEEK_S = 5;
// A picture this far before the moment sought is shown while the rest is decoded.
const PREVIEW_S = 0.4;
const TIME_UPDATE_MS = 250;
// The share of the difference between sound and picture taken away on every headset frame.
const DRIFT_SHARE = 0.02;
const OUT_OF_SYNC_S = 0.12;

/** Why a video plays through the browser's own player instead; short enough for a button. */
export class CannotPlaySmoothly extends Error {}

export type SmoothEvent =
  | "play"
  | "playing"
  | "pause"
  | "seeking"
  | "seeked"
  | "timeupdate"
  | "waiting"
  | "ratechange"
  | "ended";

interface Slot {
  texture: WebGLTexture;
  /** Seconds into the video, or null when there is no picture to come in it. */
  time: number | null;
}

export class SmoothPlayer {
  private packets: EncodedPacket[] = [];
  private decoded: VideoFrame[] = [];
  /** Timestamps of what the decoder has, in microseconds. */
  private readonly submitted = new Set<number>();
  private readonly slots: Slot[];
  private shown: Slot | null = null;
  private preview: VideoFrame | null = null;
  private reading = 0;
  private readDone = false;
  private flushing = false;
  private wake: (() => void) | null = null;
  private frameSeconds = 1 / 60;

  /** The position at `clockAt`; it only moves on from there while `running`. */
  private clock = 0;
  private clockAt = 0;
  private running = false;
  private wantsPause = true;
  private atEnd = false;
  private speed = 1;
  private seekTarget: number | null = null;
  /** Decoding towards this moment; earlier frames are not wanted. */
  private catchUpTo: number | null = null;
  private previewed = false;
  private stalled = false;
  private lastTimeUpdate = 0;
  private shownCount = 0;
  private disposed = false;

  onEvent: (type: SmoothEvent) => void = () => {};
  onError: (error: Error) => void = () => {};

  private constructor(
    private readonly gl: WebGL2RenderingContext,
    private readonly sink: EncodedPacketSink,
    private readonly config: VideoDecoderConfig,
    private readonly closeInput: () => void,
    readonly duration: number,
  ) {
    this.slots = Array.from({ length: TEXTURES }, () => ({ texture: createTexture(gl), time: null }));
    this.decoder = new VideoDecoder({ output: (frame) => this.receive(frame), error: (error) => this.fail(error) });
  }
  private readonly decoder: VideoDecoder;
  private sound: SmoothSound | null = null;

  /** Reads the file's layout. Rejects with {@link CannotPlaySmoothly} when something in it cannot be played. */
  static async open(gl: WebGL2RenderingContext, url: string): Promise<SmoothPlayer> {
    if (typeof VideoDecoder === "undefined" || typeof AudioDecoder === "undefined")
      throw new CannotPlaySmoothly("browser");
    const { ALL_FORMATS, EncodedPacketSink, Input, UrlSource } = await import("mediabunny");
    const input = new Input({ formats: ALL_FORMATS, source: new UrlSource(url) });
    let player: SmoothPlayer | null = null;
    try {
      const track = await input.getPrimaryVideoTrack();
      const config = await track?.getDecoderConfig();
      const wanted = config && (await supportedConfig(config));
      if (!track || !wanted) throw new CannotPlaySmoothly("video format");
      const audio = await input.getPrimaryAudioTrack();
      const audioConfig = await audio?.getDecoderConfig();
      if (audio && !(audioConfig && (await AudioDecoder.isConfigSupported(audioConfig)).supported))
        throw new CannotPlaySmoothly("sound format");
      const made = new SmoothPlayer(
        gl,
        new EncodedPacketSink(track),
        wanted,
        () => input.dispose(),
        await track.computeDuration(),
      );
      player = made;
      if (audio && audioConfig)
        made.sound = new SmoothSound(new EncodedPacketSink(audio), audioConfig, (error) => made.fail(error));
      return made;
    } catch (error) {
      if (player) player.dispose();
      else input.dispose();
      throw error;
    }
  }

  private fail(error: unknown) {
    if (!this.disposed) this.onError(error instanceof Error ? error : new Error(String(error)));
  }

  // ---- What a media element offers ----

  get currentTime(): number {
    if (this.seekTarget != null) return this.seekTarget;
    if (!this.running) return this.clock;
    return this.clock + ((performance.now() - this.clockAt) / 1000) * this.speed;
  }

  get paused(): boolean {
    return this.wantsPause;
  }

  get seeking(): boolean {
    return this.seekTarget != null;
  }

  get ended(): boolean {
    return this.atEnd;
  }

  get rate(): number {
    return this.speed;
  }

  /** The time of the picture shown, or null while it is only a stand-in for one being looked for. */
  get shownTime(): number | null {
    return this.shown?.time ?? null;
  }

  /** How many different pictures have been shown. */
  get framesShown(): number {
    return this.shownCount;
  }

  setVolume(volume: number) {
    this.sound?.setVolume(volume);
  }

  setRate(rate: number) {
    if (!(rate > 0) || rate === this.speed) return;
    this.hold(this.currentTime);
    this.speed = rate;
    this.carryOn();
    this.onEvent("ratechange");
  }

  play() {
    if (this.atEnd) this.seek(0);
    if (!this.wantsPause) return;
    this.wantsPause = false;
    this.onEvent("play");
    this.carryOn();
  }

  pause() {
    if (this.wantsPause) return;
    this.wantsPause = true;
    if (this.seekTarget == null) this.hold(this.currentTime);
    this.onEvent("timeupdate");
    this.onEvent("pause");
  }

  seek(seconds: number) {
    const before = this.currentTime;
    const target = Math.min(Math.max(0, seconds), Math.max(0, this.duration - 2 * this.frameSeconds));
    this.hold(target);
    this.seekTarget = target;
    this.atEnd = false;
    this.stalled = false;
    this.catchUpTo = null;
    this.previewed = false;
    this.packets = [];
    this.dropFrames();
    for (const slot of this.slots) slot.time = null;
    this.submitted.clear();
    this.readDone = false;
    this.flushing = false;
    this.wakeReader();
    this.decoder.reset();
    this.decoder.configure(this.config);
    this.onEvent("seeking");
    void this.read(++this.reading, before, target).catch((error: unknown) => this.fail(error));
  }

  private hold(time: number) {
    this.clock = time;
    this.running = false;
    this.sound?.stop();
  }

  /** Lets the clock run if nothing keeps it. */
  private carryOn() {
    if (this.running || this.wantsPause || this.stalled || this.seekTarget != null) return;
    this.clockAt = performance.now();
    this.running = true;
    this.onEvent("playing");
  }

  // ---- Reading and decoding ----

  private async read(reading: number, before: number, target: number) {
    const current = () => reading === this.reading && !this.disposed;
    let key = (await this.sink.getKeyPacket(target)) ?? (await this.sink.getFirstKeyPacket());
    if (!key) throw new CannotPlaySmoothly("video format");
    let landing = target;
    if (target - key.timestamp > EXACT_SEEK_S) {
      const next = await this.sink.getNextKeyPacket(key);
      if (next && nextKeyIsBetter(before, target, key.timestamp, next.timestamp)) key = next;
      landing = key.timestamp;
    }
    if (!current()) return;
    if (key.duration > 0) this.frameSeconds = key.duration;
    this.catchUpTo = Math.max(landing, key.timestamp);
    this.sound?.seek(this.catchUpTo);
    for await (const packet of this.sink.packets(key)) {
      if (!current()) return;
      this.packets.push(packet);
      if (this.catchUpTo != null) this.feedCatchUp();
      while (current() && this.packets.length * this.frameSeconds >= READ_AHEAD_S)
        await new Promise<void>((resolve) => (this.wake = resolve));
    }
    if (current()) this.readDone = true;
  }

  private wakeReader() {
    this.wake?.();
    this.wake = null;
  }

  private feed() {
    if (this.decoder.state !== "configured" || this.submitted.size >= MOST_IN_DECODER) return;
    const packet = this.packets.shift();
    if (this.packets.length * this.frameSeconds < READ_AHEAD_S / 2) this.wakeReader();
    if (packet) {
      const chunk = packet.toEncodedVideoChunk();
      this.submitted.add(chunk.timestamp);
      this.decoder.decode(chunk);
    } else if (this.readDone && !this.flushing) {
      this.flushing = true;
      const reading = this.reading;
      this.decoder.flush().then(
        () => {
          if (reading === this.reading) this.submitted.clear();
        },
        () => {}, // reset by a seek
      );
    }
  }

  /** Nothing is shown on the way to a moment, so the decoder may work without a break. */
  private feedCatchUp() {
    while (this.catchUpTo != null && this.packets.length > 0 && this.submitted.size < MOST_IN_DECODER) {
      if (this.decoder.decodeQueueSize > 2) return;
      this.feed();
    }
    if (this.readDone && this.packets.length === 0) this.feed();
  }

  private receive(frame: VideoFrame) {
    // Frames come back in the order they are shown; an earlier one still missing was left out by the decoder.
    for (const timestamp of this.submitted) if (timestamp <= frame.timestamp) this.submitted.delete(timestamp);
    if (this.disposed) {
      frame.close();
      return;
    }
    if (this.catchUpTo == null) {
      this.decoded.push(frame);
      return;
    }
    const time = frame.timestamp / 1e6;
    if (time > this.catchUpTo - this.frameSeconds / 2) {
      this.catchUpTo = null;
      this.decoded.push(frame);
      return;
    }
    if (!this.previewed && this.catchUpTo - time > PREVIEW_S) {
      this.previewed = true;
      this.preview = frame;
    } else {
      frame.close();
    }
    this.feedCatchUp();
  }

  private dropFrames() {
    for (const frame of this.decoded) frame.close();
    this.decoded = [];
    this.preview?.close();
    this.preview = null;
  }

  // ---- Every headset frame ----

  /** Moves everything on to now. Returns the picture to show, or null before there is any. */
  tick(): WebGLTexture | null {
    const filled = this.slots.filter((slot) => slot.time != null && slot !== this.shown).length;
    const allIn =
      this.readDone && this.packets.length + this.submitted.size + this.decoded.length === 0 && this.catchUpTo == null;
    const enough = filled >= TEXTURES - 1 || allIn;
    if (this.seekTarget != null) {
      if (enough && this.landed()) this.finishSeek();
    } else if (this.stalled && enough) {
      this.stalled = false;
      this.carryOn();
    }

    if (this.running) {
      const time = this.currentTime;
      const ahead = this.sound?.tick(time, this.speed) ?? null;
      if (ahead != null) {
        if (Math.abs(ahead) > OUT_OF_SYNC_S) this.sound!.stop();
        else this.clock += ahead * DRIFT_SHARE;
      }
      const shownTime = this.pick(time);
      if (allIn && filled === 0 && time >= shownTime + this.frameSeconds) this.finish();
      else if (!allIn && time - shownTime > STALLED_S) {
        this.hold(time);
        this.stalled = true;
        this.onEvent("waiting");
      } else if (performance.now() - this.lastTimeUpdate >= TIME_UPDATE_MS) {
        this.lastTimeUpdate = performance.now();
        this.onEvent("timeupdate");
      }
    } else if (this.seekTarget == null) {
      this.pick(this.clock);
    }
    return this.shown?.texture ?? null;
  }

  private landed(): boolean {
    return this.catchUpTo == null && (this.sound?.ready(this.firstTime() ?? this.clock) ?? true);
  }

  /** The time of the earliest picture waiting. */
  private firstTime(): number | null {
    const times = this.slots.flatMap(({ time }) => (time == null ? [] : [time]));
    return times.length > 0 ? Math.min(...times) : null;
  }

  private finishSeek() {
    const first = this.firstTime();
    // The picture sought began a moment earlier, unless the seek went to a key frame instead.
    if (first != null && Math.abs(first - this.seekTarget!) > 2 * this.frameSeconds) this.clock = first;
    this.seekTarget = null;
    this.pick(Math.max(this.clock, first ?? 0));
    this.onEvent("timeupdate");
    this.onEvent("seeked");
    this.carryOn();
  }

  private finish() {
    this.hold(Math.max(this.clock, this.duration));
    this.wantsPause = true;
    this.atEnd = true;
    this.onEvent("timeupdate");
    this.onEvent("pause");
    this.onEvent("ended");
  }

  /** Shows the latest picture due at `time` and frees the ones before it. Returns the time of the one shown. */
  private pick(time: number): number {
    let best = this.shown;
    for (const slot of this.slots) {
      if (slot.time != null && slot.time <= time && (best?.time == null || slot.time > best.time)) best = slot;
    }
    if (best && best !== this.shown) {
      this.shown = best;
      this.shownCount++;
    }
    const shownTime = best?.time ?? null;
    for (const slot of this.slots) {
      if (slot !== best && slot.time != null && shownTime != null && slot.time < shownTime) slot.time = null;
    }
    return shownTime ?? time;
  }

  /** Right after each headset frame: copies one decoded frame, and only then has the next one decoded. */
  afterHeadsetFrame() {
    if (this.disposed || this.decoder.state !== "configured") return;
    const free = this.slots.find((slot) => slot.time == null && slot !== this.shown);
    if (this.preview && free) {
      this.copy(this.preview, free);
      this.preview = null;
      this.shown = free;
      return;
    }
    if (this.catchUpTo != null) {
      this.feedCatchUp();
      return;
    }
    let used = 0;
    // Pictures already over by now, at more frames a second than the headset has, need no copy.
    const now = this.running ? this.currentTime : -1;
    while (this.decoded.length > 1 && this.decoded[1]!.timestamp / 1e6 <= now) {
      this.decoded.shift()!.close();
      used++;
    }
    const frame = free && this.decoded.shift();
    if (frame) {
      free.time = frame.timestamp / 1e6;
      this.copy(frame, free);
      used++;
    }
    if (used === 0 && this.decoded.length < 2 && this.decoder.decodeQueueSize === 0) used = 1;
    for (; used > 0; used--) this.feed();
  }

  private copy(frame: VideoFrame, slot: Slot) {
    const { gl } = this;
    gl.activeTexture(gl.TEXTURE0);
    gl.bindTexture(gl.TEXTURE_2D, slot.texture);
    // Upload state is per context, and a borrowed one may have its owner's.
    gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, false);
    gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, false);
    gl.pixelStorei(gl.UNPACK_COLORSPACE_CONVERSION_WEBGL, gl.BROWSER_DEFAULT_WEBGL);
    gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, frame);
    gl.flush();
    frame.close();
  }

  dispose() {
    if (this.disposed) return;
    this.disposed = true;
    this.running = false;
    this.wakeReader();
    if (this.decoder.state !== "closed") this.decoder.close();
    this.dropFrames();
    this.packets = [];
    this.sound?.dispose();
    this.closeInput();
    for (const { texture } of this.slots) this.gl.deleteTexture(texture);
  }
}

/** Graphics cards decode H.264 only up to 4096 wide; the processor does wider ones, as for the element. */
async function supportedConfig(config: VideoDecoderConfig): Promise<VideoDecoderConfig | null> {
  for (const hardwareAcceleration of ["prefer-hardware", "no-preference"] as const) {
    const candidate: VideoDecoderConfig = { ...config, hardwareAcceleration };
    if ((await VideoDecoder.isConfigSupported(candidate)).supported) return candidate;
  }
  return null;
}

/**
 * Which key frame a seek between two of them goes to: the nearer one, but never one that turns a step
 * forward into a step back or none at all. Exported for tests.
 */
export function nextKeyIsBetter(before: number, target: number, previous: number, next: number): boolean {
  if (target > before && previous <= before) return true;
  if (target < before && next >= before) return false;
  return next - target < target - previous;
}

function createTexture(gl: WebGL2RenderingContext): WebGLTexture {
  const texture = gl.createTexture();
  gl.bindTexture(gl.TEXTURE_2D, texture);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
  return texture;
}
