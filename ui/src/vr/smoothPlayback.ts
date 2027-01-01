/**
 * Puts a {@link SmoothPlayer} in the place of the page's video element while a headset shows it.
 *
 * The page keeps talking to its element: its controls, watch history, loops and extensions all read the
 * position there and listen to its events. So while the player runs, the element is paused and answers for
 * the player instead.
 */
import { CannotPlaySmoothly, SmoothPlayer, type SmoothEvent } from "./smoothPlayer";

const EVENTS: readonly SmoothEvent[] = [
  "play",
  "playing",
  "pause",
  "seeking",
  "seeked",
  "timeupdate",
  "waiting",
  "ratechange",
  "ended",
];
const RETURN_MS = 3000;

type StandInPlayer = Pick<
  SmoothPlayer,
  | "currentTime"
  | "paused"
  | "seeking"
  | "ended"
  | "rate"
  | "framesShown"
  | "play"
  | "pause"
  | "seek"
  | "setRate"
  | "setVolume"
> & { onEvent: (type: SmoothEvent) => void };

/** Makes `video` answer for `player`. Returns how to give the element back to itself. Exported for tests. */
export function standInFor(video: HTMLVideoElement, player: StandInPlayer): (resume: boolean) => void {
  // What the paused element itself reports now would only confuse whoever listens.
  const own = (event: Event) => {
    if (event.isTrusted) event.stopImmediatePropagation();
  };
  for (const type of EVENTS) video.addEventListener(type, own, true);
  const volume = () => player.setVolume(video.muted ? 0 : video.volume);
  volume();
  video.addEventListener("volumechange", volume);
  HTMLMediaElement.prototype.pause.call(video);

  const answers: PropertyDescriptorMap = {
    currentTime: { get: () => player.currentTime, set: (seconds: number) => player.seek(seconds) },
    paused: { get: () => player.paused },
    seeking: { get: () => player.seeking },
    ended: { get: () => player.ended },
    playbackRate: { get: () => player.rate, set: (rate: number) => player.setRate(rate) },
    play: { value: async () => player.play() },
    pause: { value: () => player.pause() },
    // Cove takes a clock that runs without new pictures for a video the browser cannot decode.
    getVideoPlaybackQuality: {
      value: () => ({ totalVideoFrames: player.framesShown, droppedVideoFrames: 0, corruptedVideoFrames: 0 }),
    },
  };
  for (const [name, descriptor] of Object.entries(answers))
    Object.defineProperty(video, name, { ...descriptor, configurable: true });
  player.onEvent = (type) => {
    video.dispatchEvent(new Event(type));
  };

  return (resume) => {
    const { currentTime, paused, rate } = player;
    player.onEvent = () => {};
    video.removeEventListener("volumechange", volume);
    for (const name of Object.keys(answers)) delete (video as unknown as Record<string, unknown>)[name];
    const listenAgain = () => {
      clearTimeout(timer);
      video.removeEventListener("seeked", listenAgain, true);
      for (const type of EVENTS) video.removeEventListener(type, own, true);
    };
    const timer = setTimeout(listenAgain, RETURN_MS);
    if (!resume) {
      listenAgain();
      return;
    }
    // The page knows about all this already; only what comes after is news to it.
    video.addEventListener("seeked", listenAgain, true);
    video.playbackRate = rate;
    video.currentTime = currentTime;
    if (!paused) void video.play().catch(() => {});
  };
}

/** Turns smooth playback on and off for whatever the page's player has loaded. */
export class SmoothPlayback {
  player: SmoothPlayer | null = null;
  private video: HTMLVideoElement | null = null;
  private url = "";
  private giveBack: ((resume: boolean) => void) | null = null;
  private opening = 0;
  /** Why the current file plays without it. */
  private problem: { url: string; reason: string } | null = null;
  private readonly onEmptied = () => this.stop(false);

  constructor(
    private readonly gl: WebGL2RenderingContext,
    private readonly element: () => HTMLVideoElement,
    /** The address of the file the element plays as it is, or null for a stream made for it. */
    private readonly source: () => string | null,
    private readonly wanted: () => boolean,
  ) {}

  /** For the panel: on, or why not. */
  get label(): string {
    if (!this.wanted()) return "off";
    if (this.player) return "on";
    const url = this.source();
    if (!url) return "not for streams";
    if (this.problem?.url === url) return this.problem.reason;
    return "starting";
  }

  /** Asked for again after it failed. */
  retry() {
    this.problem = null;
  }

  /** Called every headset frame, before drawing. */
  poll() {
    const video = this.element();
    const url = this.wanted() ? this.source() : null;
    if (this.player || this.opening) {
      if (video !== this.video || url !== this.url) this.stop(video === this.video && url == null);
      return;
    }
    if (!url || this.problem?.url === url) return;
    // Until the page has loaded the file and gone to where it should start, there is no place to take over from.
    if (video.readyState < HTMLMediaElement.HAVE_CURRENT_DATA || video.seeking) return;
    void this.start(video, url);
  }

  private static attempts = 0;

  private async start(video: HTMLVideoElement, url: string) {
    const attempt = ++SmoothPlayback.attempts;
    this.opening = attempt;
    this.video = video;
    this.url = url;
    try {
      const player = await SmoothPlayer.open(this.gl, url);
      if (this.opening !== attempt) {
        player.dispose();
        return;
      }
      this.opening = 0;
      const { currentTime, paused, playbackRate } = video;
      player.onError = (error) => {
        this.stop(true);
        this.fail(url, error);
      };
      player.setRate(playbackRate);
      player.seek(currentTime);
      if (!paused) player.play();
      this.player = player;
      this.giveBack = standInFor(video, player);
      video.addEventListener("emptied", this.onEmptied);
    } catch (error) {
      if (this.opening !== attempt) return;
      this.opening = 0;
      this.fail(url, error);
    }
  }

  private fail(url: string, error: unknown) {
    this.problem = { url, reason: error instanceof CannotPlaySmoothly ? `no (${error.message})` : "failed" };
    console.error("Smooth playback is not possible:", error);
  }

  /** Back to the element, carrying on from the same position with `resume`. */
  stop(resume: boolean) {
    this.opening = 0;
    this.video?.removeEventListener("emptied", this.onEmptied);
    const { player, giveBack } = this;
    this.player = null;
    this.giveBack = null;
    giveBack?.(resume);
    player?.dispose();
  }
}
