/**
 * The sound of {@link SmoothPlayer}: decoded ahead and handed to the sound card in short pieces, timed so
 * that each is heard when its picture shows. The picture's clock leads; this reports how far off it is.
 */
import type { EncodedPacketSink } from "mediabunny";
import { TimeStretch } from "./timeStretch";

const DECODE_AHEAD_S = 4;
const SCHEDULE_AHEAD_S = 0.4;
const PIECE_S = 0.1;
// Enough before starting that the first pieces are not late.
const READY_S = 0.25;
/** Sound of this much missing between two decoded pieces is a gap in the track, not rounding. */
const GAP_S = 0.02;

interface Pcm {
  time: number;
  channels: Float32Array<ArrayBuffer>[];
}

export class SmoothSound {
  private readonly context: AudioContext;
  private readonly gain: GainNode;
  private readonly decoder: AudioDecoder;
  /** Decoded and not heard yet, in order. */
  private pieces: Pcm[] = [];
  private readonly sources = new Set<AudioBufferSourceNode>();
  /** Set while sounding: what is scheduled next, and which moment of the video sounds at which context time. */
  private running: {
    media: number;
    context: number;
    anchorMedia: number;
    anchorContext: number;
    rate: number;
    stretch: TimeStretch | null;
  } | null = null;
  private reading = 0;
  private readDone = false;
  private wanted = 0;
  private wake: (() => void) | null = null;
  private disposed = false;

  constructor(
    private readonly sink: EncodedPacketSink,
    private readonly config: AudioDecoderConfig,
    private readonly fail: (error: Error) => void,
  ) {
    // At the track's own rate the pieces join up exactly; the browser converts the whole for the device.
    this.context = new AudioContext({ sampleRate: config.sampleRate, latencyHint: "playback" });
    this.gain = this.context.createGain();
    this.gain.connect(this.context.destination);
    this.decoder = new AudioDecoder({ output: (data) => this.receive(data), error: fail });
    this.decoder.configure(config);
  }

  setVolume(volume: number) {
    this.gain.gain.value = volume;
  }

  /** Forgets what is decoded and starts decoding from another moment. */
  seek(time: number) {
    this.stop();
    this.pieces = [];
    this.wanted = time;
    this.readDone = false;
    this.wakeReader();
    this.decoder.reset();
    this.decoder.configure(this.config);
    void this.read(++this.reading, time).catch((error: unknown) => {
      if (!this.disposed) this.fail(error instanceof Error ? error : new Error(String(error)));
    });
  }

  private async read(reading: number, from: number) {
    const current = () => reading === this.reading && !this.disposed;
    const first = (await this.sink.getPacket(from)) ?? (await this.sink.getFirstPacket());
    if (first) {
      for await (const packet of this.sink.packets(first)) {
        while (current() && packet.timestamp > this.wanted + DECODE_AHEAD_S) {
          await new Promise<void>((resolve) => (this.wake = resolve));
        }
        if (!current()) return;
        this.decoder.decode(packet.toEncodedAudioChunk());
      }
      if (current()) await this.decoder.flush().catch(() => {});
    }
    if (current()) this.readDone = true;
  }

  private wakeReader() {
    this.wake?.();
    this.wake = null;
  }

  private receive(data: AudioData) {
    const channels = Array.from({ length: data.numberOfChannels }, (_, planeIndex) => {
      const plane = new Float32Array(data.numberOfFrames);
      data.copyTo(plane, { planeIndex, format: "f32-planar" });
      return plane;
    });
    this.pieces.push({ time: data.timestamp / 1e6, channels });
    data.close();
  }

  private endOf(piece: Pcm): number {
    return piece.time + piece.channels[0]!.length / this.config.sampleRate;
  }

  /** Whether enough is decoded to start from `time`. */
  ready(time: number): boolean {
    const last = this.pieces.at(-1);
    return this.readDone || (last != null && this.endOf(last) >= time + READY_S);
  }

  /** The context time being heard at this moment, which trails the one being filled. */
  private heardNow(): number {
    const { contextTime = 0, performanceTime = 0 } = this.context.getOutputTimestamp();
    if (!performanceTime) return this.context.currentTime - (this.context.outputLatency || this.context.baseLatency);
    return contextTime + (performance.now() - performanceTime) / 1000;
  }

  /**
   * Called every headset frame with the picture's time. Schedules what comes next and returns how many
   * seconds the sound is ahead of the picture, or null while nothing sounds.
   */
  tick(time: number, rate: number): number | null {
    this.wanted = time;
    while (this.pieces[0] && this.endOf(this.pieces[0]) < time - 0.5) this.pieces.shift();
    this.wakeReader();
    const { context } = this;
    if (context.state !== "running") {
      this.stop();
      void context.resume();
      return null;
    }
    if (this.running && this.running.context < context.currentTime) this.stop(); // ran dry
    const heard = this.heardNow();
    if (!this.running) {
      const start = context.currentTime + 0.03;
      const media = time + (start - heard) * rate;
      this.running = {
        media,
        context: start,
        anchorMedia: media,
        anchorContext: start,
        rate,
        stretch: rate === 1 ? null : new TimeStretch(rate, this.config.numberOfChannels, this.config.sampleRate),
      };
    }
    const { running } = this;
    while (running.context < context.currentTime + SCHEDULE_AHEAD_S && this.schedule(running));
    if (this.sources.size === 0 || heard < running.anchorContext) return null;
    return running.anchorMedia + (heard - running.anchorContext) * running.rate - time;
  }

  /** Hands over one more piece; false when there is none yet. */
  private schedule(running: NonNullable<SmoothSound["running"]>): boolean {
    const { sampleRate } = this.config;
    const wanted = Math.round(PIECE_S * running.rate * sampleRate);
    const channels = this.take(running.media, wanted);
    if (!channels) return false;
    running.media += channels[0]!.length / sampleRate;
    const out = running.stretch ? running.stretch.push(channels) : channels;
    const length = out[0]!.length;
    if (length === 0) return true;
    const buffer = this.context.createBuffer(out.length, length, sampleRate);
    out.forEach((samples, index) => buffer.copyToChannel(samples, index));
    const source = this.context.createBufferSource();
    source.buffer = buffer;
    source.connect(this.gain);
    source.onended = () => this.sources.delete(source);
    source.start(running.context);
    this.sources.add(source);
    running.context += length / sampleRate;
    return true;
  }

  /** `count` samples from `time` on, silent where the track has none; null when they are not decoded yet. */
  private take(time: number, count: number): Float32Array<ArrayBuffer>[] | null {
    const { sampleRate, numberOfChannels } = this.config;
    const last = this.pieces.at(-1);
    if (!last || (!this.readDone && this.endOf(last) < time + count / sampleRate + GAP_S)) return null;
    if (this.readDone && this.endOf(last) <= time) return null;
    const out = Array.from({ length: numberOfChannels }, () => new Float32Array(count));
    let at = 0;
    for (const piece of this.pieces) {
      const length = piece.channels[0]!.length;
      let offset = Math.round((time - piece.time) * sampleRate) + at;
      if (offset >= length) continue;
      if (offset < 0) {
        // Rounding between pieces is closed up; only a real gap stays silent.
        if (at === 0 || -offset > GAP_S * sampleRate) at = Math.min(count, at - offset);
        offset = 0;
      }
      const copied = Math.min(length - offset, count - at);
      if (copied <= 0) break;
      out.forEach((samples, channel) =>
        samples.set((piece.channels[channel] ?? piece.channels[0]!).subarray(offset, offset + copied), at),
      );
      at += copied;
      if (at >= count) break;
    }
    return out;
  }

  /** Falls silent at once. What is decoded stays, so `tick` can carry on from any nearby moment. */
  stop() {
    this.running = null;
    for (const source of this.sources) {
      source.onended = null;
      source.stop();
      source.disconnect();
    }
    this.sources.clear();
  }

  dispose() {
    if (this.disposed) return;
    this.disposed = true;
    this.stop();
    this.wakeReader();
    if (this.decoder.state !== "closed") this.decoder.close();
    void this.context.close();
  }
}
