/**
 * The control panel of immersive playback, as a picture: the title and time, a timeline with the video's
 * segments and a preview of wherever the pointer is, and two rows of buttons. It knows its own layout, so it
 * can also say what a point on it is. Drawing it in the room is the renderer's job.
 */
import type { StereoFocus } from "./stereoFocus";

export const PANEL_WIDTH = 1280;
export const PANEL_HEIGHT = 542;
const VISIBLE_MS = 2500;
const EDGE = 32;
// The upper part stays see-through until the pointer asks for a preview there.
const BODY_TOP = 224;
const BAR_TOP = 306;
const BAR_HEIGHT = 16;
// The bar is thin; this much around it counts as pointing at it.
const BAR_REACH = 20;
const BUTTON_TOP = 352;
const BUTTON_HEIGHT = 62;
const BUTTON_GAP = 10;
const ROW_HEIGHT = BUTTON_HEIGHT + BUTTON_GAP;
const HINT_HEIGHT = 46;
const STAR_SIZE = 40;
/** A segment shorter than this was not meant: ending it at once takes the start back. */
const SHORTEST_SEGMENT_S = 0.5;
const PREVIEW_HEIGHT = 170;

/** A stretch of the video marked on the timeline. */
export interface TimelineMark {
  start: number;
  end: number;
  label?: string;
  colour?: string;
}

/** A sheet of small stills and the stretch of the video each stands for. */
export interface TimelinePreviews {
  imageUrl: string;
  entries: ReadonlyArray<{ start: number; end: number; x: number; y: number; w: number; h: number }>;
}

/** What the timeline shows besides the time; read again on every redraw, since both load after the player. */
export interface TimelineDetails {
  marks?: readonly TimelineMark[];
  previews?: TimelinePreviews | null;
}

/** What the viewer can do to the video besides playing it. Each has a button only where it is given. */
export interface ViewerControls {
  favorite?: { on: boolean; toggle: () => void };
  /** In stars out of five, whatever scale the page uses; `step` is the smallest part of a star. */
  rating?: { stars: number; step: number; set: (stars: number | null) => void };
  speed?: { rate: number; next: () => void };
  /** A stretch played over and over: its start is set first, then its end, then it is cleared. */
  loop?: { state: "off" | "started" | "on"; next: () => void };
  /** Saves a stretch of the video, in seconds, as a segment. */
  addSegment?: (start: number, end: number) => Promise<unknown>;
}

// ---- Settings ---------------------------------------------------------------------------------------------

/** On top of what "auto" gives: nothing for 8K, more the fewer pixels a video has, see `upscaleSharpening`. */
export const SHARPNESS_LEVELS = [
  { label: "auto", amount: 0 },
  { label: "high", amount: 0.7 },
  { label: "extra high", amount: 1.8 },
  // Not even what "auto" adds for a video of few pixels.
  { label: "off", amount: null },
] as const;

/**
 * How far depth moves things apart, from the furthest to the nearest, for each eye in widths of the picture.
 * At its natural size the nearest thing is then some 3.5, 2 and 1.3 metres away.
 */
export const DEPTH_LEVELS = [
  { label: "off", shift: 0 },
  { label: "low", shift: 0.0085 },
  { label: "medium", shift: 0.015 },
  { label: "high", shift: 0.023 },
] as const;

const ZOOM_MIN = 0.6;
const ZOOM_MAX = 2.0;
const ZOOM_STEP = 0.1;

/** How the viewer likes their picture; kept in this browser. */
export class PlaybackSettings {
  /** How much closer the scene appears. 1 is the natural size. */
  zoom = clampZoom(readNumber("zoom", 1) || 1);
  /** Line the pictures up with the viewer's eyes, see {@link StereoFocus}. */
  focus = readNumber("focus", 1) === 1;
  /** Index into {@link SHARPNESS_LEVELS}. */
  sharpness = Math.max(
    0,
    SHARPNESS_LEVELS.findIndex((_, index) => index === readNumber("sharpness", 0)),
  );

  /** Index into {@link DEPTH_LEVELS}, for flat videos with a depth track. */
  depth = DEPTH_LEVELS[readNumber("depth", 2)] ? readNumber("depth", 2) : 2;

  /** Decode the video ahead of time, see `SmoothPlayback`. */
  smooth = readNumber("smooth", 1) === 1;

  toggleSmooth() {
    this.smooth = !this.smooth;
    write("smooth", this.smooth ? 1 : 0);
  }

  stepZoom(direction: 1 | -1) {
    this.zoom = clampZoom(Math.round((this.zoom + direction * ZOOM_STEP) * 100) / 100);
    write("zoom", this.zoom);
  }

  resetZoom() {
    this.zoom = 1;
    write("zoom", 1);
  }

  setFocus(on: boolean) {
    this.focus = on;
    write("focus", on ? 1 : 0);
  }

  nextDepth() {
    this.depth = (this.depth + 1) % DEPTH_LEVELS.length;
    write("depth", this.depth);
  }

  nextSharpness() {
    this.sharpness = (this.sharpness + 1) % SHARPNESS_LEVELS.length;
    write("sharpness", this.sharpness);
  }
}

function readNumber(name: string, fallback: number): number {
  try {
    const stored = localStorage.getItem(`cove.vr.${name}`);
    const value = stored == null ? NaN : Number(stored);
    return Number.isFinite(value) ? value : fallback;
  } catch {
    // Storage may be unavailable; the default is fine.
    return fallback;
  }
}

function write(name: string, value: number) {
  try {
    localStorage.setItem(`cove.vr.${name}`, String(value));
  } catch {
    // The choice still applies to this session.
  }
}

function clampZoom(value: number) {
  return Math.min(ZOOM_MAX, Math.max(ZOOM_MIN, value));
}

// ---- Panel ------------------------------------------------------------------------------------------------

/** Only what the controllers have no button of their own for. */
export type PanelButton =
  | "focus"
  | "depth"
  | "sharpness"
  | "zoomReset"
  | "smooth"
  | "favorite"
  | "rating"
  | "speed"
  | "loop"
  | "segment"
  | "subtitles";

export type PanelTarget =
  | { kind: "timeline"; fraction: number }
  /** `across` is how far along the button, 0 to 1. */
  | { kind: "button"; button: PanelButton; across: number }
  | { kind: "body" };

export interface PanelSource {
  title?: string;
  paused: () => boolean;
  currentTime: () => number;
  duration: () => number;
  details?: () => TimelineDetails;
  /** Whether the video was filmed with two lenses, which focus needs. */
  filmedStereo: boolean;
  backHint: () => string;
  /** Whether the video is decoded ahead of time, or why not; see `SmoothPlayback`. */
  smooth?: () => string;
  /** Whether a flat video's depth can be used; null without any. See `DepthTrack`. */
  depth?: () => "loading" | "failed" | "ready" | null;
  /** Read again on every redraw. */
  controls?: () => ViewerControls;
  /** The subtitles shown, "off", or null when there are none. */
  subtitles?: () => string | null;
}

interface RowButton {
  button: PanelButton;
  label: string;
  width: number;
  on?: boolean;
}

interface PlacedButton extends RowButton {
  x: number;
  y: number;
  on: boolean;
}

export class PlaybackPanel {
  readonly canvas = document.createElement("canvas");
  private readonly context: CanvasRenderingContext2D;
  private visibleUntil = 0;
  private opened = false;
  private dismissed = false;
  private drawnAt = -Infinity;
  private drawnKey = "";
  private seeking: number | null = null;
  private seekTarget: number | null = null;
  private pointer: PanelTarget | null = null;
  private segmentStart: number | null = null;
  /** How saving the last segment went, until the next one. */
  private segmentNote: string | null = null;
  private sheet: { url: string; image: HTMLImageElement } | null = null;

  constructor(
    private readonly source: PanelSource,
    private readonly settings: PlaybackSettings,
    private readonly focus: StereoFocus,
  ) {
    this.canvas.width = PANEL_WIDTH;
    this.canvas.height = PANEL_HEIGHT;
    this.context = this.canvas.getContext("2d")!;
  }

  /** Shows the panel for a moment. */
  touch() {
    this.dismissed = false;
    this.visibleUntil = performance.now() + VISIBLE_MS;
  }

  /** A/X keeps the panel up until it is pressed again. */
  toggleOpen() {
    const open = this.open;
    this.opened = !open;
    // A paused video holds the panel up by itself; closing it then hides it until something else is touched.
    this.dismissed = open;
    if (open) this.visibleUntil = 0;
  }

  /** Whether it is up to be used, rather than for a moment to show what a control did. */
  get open(): boolean {
    return this.opened || (this.source.paused() && !this.dismissed);
  }

  /** It also shows for a moment after any control. */
  get visible(): boolean {
    return this.open || performance.now() < this.visibleUntil;
  }

  /** The signed seek step while the stick is held, and the position reached; both null once released. */
  setSeeking(step: number | null, target: number | null) {
    this.seeking = step;
    this.seekTarget = target;
  }

  setPointer(target: PanelTarget | null) {
    this.pointer = target;
  }

  /** Starts a segment here, or ends the one started and saves it. */
  markSegment() {
    const add = this.source.controls?.().addSegment;
    if (!add) return;
    const now = this.source.currentTime();
    const start = this.segmentStart;
    this.segmentNote = null;
    this.segmentStart = start == null ? now : null;
    if (start == null || Math.abs(now - start) < SHORTEST_SEGMENT_S) return;
    this.segmentNote = "Saving…";
    add(Math.min(start, now), Math.max(start, now)).then(
      () => (this.segmentNote = "Segment saved"),
      (error: unknown) => {
        console.error("The segment could not be saved:", error);
        this.segmentNote = "Not saved";
      },
    );
  }

  /** Rates by a spot on the stars; the rating it already has is taken away. */
  rateAt(across: number) {
    const rating = this.source.controls?.().rating;
    if (!rating) return;
    const stars = starsAt(across, rating.step);
    rating.set(Math.abs(stars - rating.stars) < rating.step / 2 ? null : stars);
  }

  /** What is at a point of the panel, given from 0 to 1 from its upper left corner. */
  targetAt(u: number, v: number): PanelTarget | null {
    const x = u * PANEL_WIDTH;
    const y = v * PANEL_HEIGHT;
    if (x < 0 || x > PANEL_WIDTH || y < BODY_TOP) return null;
    const buttons = this.buttons();
    if (y > bottomOf(buttons)) return null;
    if (Math.abs(y - (BAR_TOP + BAR_HEIGHT / 2)) <= BAR_HEIGHT / 2 + BAR_REACH) {
      return { kind: "timeline", fraction: this.fractionAt(u) };
    }
    const hit = buttons.find((b) => x >= b.x && x <= b.x + b.width && y >= b.y && y <= b.y + BUTTON_HEIGHT);
    if (hit) return { kind: "button", button: hit.button, across: (x - hit.x) / hit.width };
    return { kind: "body" };
  }

  /** How far along the timeline a point is, held to its ends. */
  fractionAt(u: number): number {
    return Math.min(1, Math.max(0, (u * PANEL_WIDTH - EDGE) / (PANEL_WIDTH - 2 * EDGE)));
  }

  private duration(): number {
    const duration = this.source.duration();
    return Number.isFinite(duration) ? duration : 0;
  }

  private buttons(): PlacedButton[] {
    // What is done to the video comes first, how its picture looks below that.
    const rows = [this.videoButtons(), this.pictureButtons()].filter((row) => row.length > 0);
    return rows.flatMap((row, index) => {
      let x = EDGE;
      return row.map(({ on = false, ...button }) => {
        const placed = { ...button, on, x, y: BUTTON_TOP + index * ROW_HEIGHT };
        x += button.width + BUTTON_GAP;
        return placed;
      });
    });
  }

  private videoButtons(): RowButton[] {
    const { favorite, rating, speed, loop, addSegment } = this.source.controls?.() ?? {};
    const all: RowButton[] = [];
    if (favorite) all.push({ button: "favorite", label: favorite.on ? "♥" : "♡", width: 76, on: favorite.on });
    if (rating) all.push({ button: "rating", label: String(rating.stars), width: 5 * STAR_SIZE + 24 });
    if (speed) all.push({ button: "speed", label: `Speed: ${speed.rate}×`, width: 186, on: speed.rate !== 1 });
    if (loop) {
      const label = { off: "Loop: off", started: "Set loop end", on: "Loop: on" }[loop.state];
      all.push({ button: "loop", label, width: 184, on: loop.state !== "off" });
    }
    if (addSegment) {
      const label = this.segmentStart != null ? "End segment" : (this.segmentNote ?? "Start segment");
      all.push({ button: "segment", label, width: 200, on: this.segmentStart != null });
    }
    const subtitles = this.source.subtitles?.();
    if (subtitles)
      all.push({ button: "subtitles", label: `Subtitles: ${subtitles}`, width: 260, on: subtitles !== "off" });
    return all;
  }

  private pictureButtons(): RowButton[] {
    const { settings } = this;
    const all: RowButton[] = [];
    if (this.source.filmedStereo) {
      const label = `Focus: ${settings.focus ? this.focus.label : "off"}`;
      all.push({ button: "focus", label, width: 210, on: settings.focus });
    }
    const depth = this.source.depth?.();
    if (depth) {
      const { label, shift } = DEPTH_LEVELS[settings.depth];
      all.push({ button: "depth", label: `3D: ${depth === "ready" ? label : depth}`, width: 180, on: shift > 0 });
    }
    const { label, amount } = SHARPNESS_LEVELS[settings.sharpness];
    all.push({ button: "sharpness", label: `Sharpness: ${label}`, width: 270, on: !!amount });
    if (settings.zoom !== 1) {
      all.push({ button: "zoomReset", label: `Zoom ${settings.zoom.toFixed(1)}× · reset`, width: 260, on: true });
    }
    const smooth = this.source.smooth?.();
    if (smooth) all.push({ button: "smooth", label: `Smooth: ${smooth}`, width: 270, on: smooth === "on" });
    return all;
  }

  /** Redraws when something changed; returns true when the texture needs re-uploading. */
  update(): boolean {
    const now = performance.now();
    // The pointer is followed closely; progress moves slowly.
    if (now - this.drawnAt < (this.pointer ? 50 : 200)) return false;
    const { source, pointer } = this;
    const marks = source.details?.().marks;
    const pointed =
      pointer?.kind === "timeline"
        ? Math.round(pointer.fraction * PANEL_WIDTH)
        : pointer?.kind === "button"
          ? `${pointer.button}${pointer.button === "rating" ? Math.round(pointer.across * 50) : ""}`
          : "";
    const key = [
      Math.floor(this.seekTarget ?? source.currentTime()),
      source.duration(),
      source.paused(),
      ...this.buttons().map(({ label, on }) => label + on),
      source.backHint(),
      this.seeking,
      pointed,
      marks?.length ?? 0,
      this.sheet?.image.complete ?? false,
    ].join("|");
    if (key === this.drawnKey) return false;
    this.drawnAt = now;
    this.drawnKey = key;
    this.draw();
    return true;
  }

  private draw() {
    const c = this.context;
    const { source } = this;
    const duration = this.duration();
    const details = source.details?.() ?? {};
    c.clearRect(0, 0, PANEL_WIDTH, PANEL_HEIGHT);
    const buttons = this.buttons();
    const bottom = bottomOf(buttons);
    roundedRect(c, 0, BODY_TOP, PANEL_WIDTH, bottom - BODY_TOP, 24);
    c.fillStyle = "rgba(12, 14, 20, 0.86)";
    c.fill();

    // While seeking, the panel follows the position being seeked to, ahead of the picture.
    const currentTime = this.seekTarget ?? source.currentTime();
    c.textBaseline = "middle";
    c.font = "600 30px system-ui, sans-serif";
    c.fillStyle = "#e8ebf2";
    c.textAlign = "left";
    if (source.title) c.fillText(ellipsize(c, source.title, PANEL_WIDTH - 420), EDGE, BODY_TOP + 38);
    c.textAlign = "right";
    const speed =
      this.seeking == null ? "" : `${this.seeking < 0 ? "◀◀" : "▶▶"} ${formatStep(Math.abs(this.seeking))}   `;
    c.fillText(`${speed}${formatTime(currentTime)} / ${formatTime(duration)}`, PANEL_WIDTH - EDGE, BODY_TOP + 38);

    // The segment being marked grows with the video.
    const start = this.segmentStart;
    const marking = {
      start: Math.min(start ?? 0, currentTime),
      end: Math.max(start ?? 0, currentTime),
      colour: "#fff",
    };
    this.drawTimeline(c, currentTime, duration, [...(details.marks ?? []), ...(start == null ? [] : [marking])]);
    for (const button of buttons) {
      const pointed = this.pointer?.kind === "button" && this.pointer.button === button.button;
      roundedRect(c, button.x, button.y, button.width, BUTTON_HEIGHT, 14);
      const middle = button.y + BUTTON_HEIGHT / 2;
      const stars = button.button === "rating";
      c.fillStyle =
        pointed && !stars ? "#8ab4ff" : button.on ? "rgba(138, 180, 255, 0.3)" : "rgba(255, 255, 255, 0.12)";
      c.fill();
      if (stars) {
        this.drawStars(c, button.x + 12, middle);
        continue;
      }
      c.fillStyle = pointed ? "#0c0e14" : "#e8ebf2";
      c.font = `600 ${button.button === "favorite" ? 36 : 24}px system-ui, sans-serif`;
      c.textAlign = "center";
      c.fillText(ellipsize(c, button.label, button.width - 20), button.x + button.width / 2, middle);
    }

    c.font = "500 20px system-ui, sans-serif";
    c.fillStyle = "#8d95a6";
    c.textAlign = "left";
    c.fillText(
      `Trigger: play, pause   ·   A: close   ·   Stick: ◀ ▶ seek, ▲ ▼ zoom   ·   Hold trigger: recentre   ·   ${source.backHint()}: back`,
      EDGE,
      bottom - 27,
    );
    if (this.pointer?.kind === "timeline" && duration > 0)
      this.drawPreview(c, this.pointer.fraction, duration, details);
  }

  private drawStars(c: CanvasRenderingContext2D, x: number, y: number) {
    const rating = this.source.controls?.().rating;
    if (!rating) return;
    const { pointer } = this;
    const pointed = pointer?.kind === "button" && pointer.button === "rating";
    const stars = pointed ? starsAt(pointer.across, rating.step) : rating.stars;
    for (let index = 0; index < 5; index++) {
      const left = x + index * STAR_SIZE;
      starPath(c, left + STAR_SIZE / 2, y, STAR_SIZE * 0.44);
      c.fillStyle = "rgba(255, 255, 255, 0.25)";
      c.fill();
      const part = Math.min(1, stars - index);
      if (part <= 0) continue;
      c.save();
      c.clip();
      c.fillStyle = pointed ? "#8ab4ff" : "#ffcf70";
      c.fillRect(left, y - STAR_SIZE / 2, STAR_SIZE * part, STAR_SIZE);
      c.restore();
    }
  }

  private drawTimeline(c: CanvasRenderingContext2D, time: number, duration: number, marks: readonly TimelineMark[]) {
    const width = PANEL_WIDTH - 2 * EDGE;
    roundedRect(c, EDGE, BAR_TOP, width, BAR_HEIGHT, BAR_HEIGHT / 2);
    c.fillStyle = "rgba(255, 255, 255, 0.22)";
    c.fill();
    if (duration <= 0) return;
    const at = (seconds: number) => EDGE + Math.min(1, Math.max(0, seconds / duration)) * width;
    const played = at(time);
    if (played > EDGE) {
      roundedRect(c, EDGE, BAR_TOP, Math.max(BAR_HEIGHT, played - EDGE), BAR_HEIGHT, BAR_HEIGHT / 2);
      c.fillStyle = "#8ab4ff";
      c.fill();
    }
    for (const mark of marks) {
      const x = at(mark.start);
      c.fillStyle = mark.colour ?? "#ffcf70";
      c.fillRect(x, BAR_TOP - 9, Math.max(3, at(mark.end) - x), 6);
    }
    c.beginPath();
    c.arc(played, BAR_TOP + BAR_HEIGHT / 2, 13, 0, Math.PI * 2);
    c.fillStyle = "#ffffff";
    c.fill();
    if (this.pointer?.kind === "timeline") {
      c.fillRect(EDGE + this.pointer.fraction * width - 1.5, BAR_TOP - 12, 3, BAR_HEIGHT + 24);
    }
  }

  private drawPreview(c: CanvasRenderingContext2D, fraction: number, duration: number, details: TimelineDetails) {
    const time = fraction * duration;
    const centre = EDGE + fraction * (PANEL_WIDTH - 2 * EDGE);
    const label = [formatTime(time), markAt(details.marks ?? [], time)?.label].filter(Boolean).join("  ·  ");
    const still = details.previews ? this.still(details.previews, time) : null;
    c.font = "600 24px system-ui, sans-serif";
    const stillWidth = still ? (still.w / still.h) * PREVIEW_HEIGHT : 0;
    const width = Math.min(560, Math.max(stillWidth, c.measureText(label).width + 28));
    const height = (still ? PREVIEW_HEIGHT : 0) + 40;
    const x = Math.min(PANEL_WIDTH - width, Math.max(0, centre - width / 2));
    const y = BODY_TOP - 8 - height;
    c.fillStyle = "rgba(12, 14, 20, 0.92)";
    c.fillRect(x, y, width, height);
    if (still) {
      c.drawImage(
        still.image,
        still.x,
        still.y,
        still.w,
        still.h,
        x + (width - stillWidth) / 2,
        y,
        stillWidth,
        PREVIEW_HEIGHT,
      );
    }
    c.fillStyle = "#e8ebf2";
    c.textAlign = "center";
    c.fillText(ellipsize(c, label, width - 16), x + width / 2, y + height - 20);
  }

  /** The part of the sheet that stands for a moment: one eye's half where the stills hold both side by side. */
  private still({ imageUrl, entries }: TimelinePreviews, time: number) {
    if (this.sheet?.url !== imageUrl) {
      const image = new Image();
      image.src = imageUrl;
      this.sheet = { url: imageUrl, image };
    }
    const { image } = this.sheet;
    if (!image.complete || image.naturalWidth === 0) return null;
    let found = entries[0];
    for (const entry of entries) {
      if (entry.start > time) break;
      found = entry;
    }
    if (!found) return null;
    const bothEyes = this.source.filmedStereo && found.w >= found.h * 1.9;
    return { image, x: found.x, y: found.y, w: bothEyes ? found.w / 2 : found.w, h: found.h };
  }
}

/** The panel ends below its last row. */
function bottomOf(buttons: readonly PlacedButton[]): number {
  return Math.max(...buttons.map(({ y }) => y)) + BUTTON_HEIGHT + 10 + HINT_HEIGHT;
}

/** The rating at a spot on the stars' button, which has a little room at either end. Exported for tests. */
export function starsAt(across: number, step: number): number {
  const width = 5 * STAR_SIZE;
  const stars = (across * (width + 24) - 12) / STAR_SIZE;
  return Math.min(5, Math.max(step, Math.ceil(stars / step) * step));
}

function starPath(c: CanvasRenderingContext2D, x: number, y: number, radius: number) {
  c.beginPath();
  for (let point = 0; point < 10; point++) {
    const angle = (point * Math.PI) / 5 - Math.PI / 2;
    const reach = point % 2 === 0 ? radius : radius * 0.45;
    c.lineTo(x + Math.cos(angle) * reach, y + Math.sin(angle) * reach);
  }
  c.closePath();
}

/** The shortest mark at a moment, since long ones often hold several short ones. Exported for tests. */
export function markAt(marks: readonly TimelineMark[], time: number): TimelineMark | null {
  let best: TimelineMark | null = null;
  for (const mark of marks) {
    if (time < mark.start || time > mark.end) continue;
    if (!best || mark.end - mark.start < best.end - best.start) best = mark;
  }
  return best;
}

function roundedRect(c: CanvasRenderingContext2D, x: number, y: number, w: number, h: number, r: number) {
  c.beginPath();
  c.moveTo(x + r, y);
  c.arcTo(x + w, y, x + w, y + h, r);
  c.arcTo(x + w, y + h, x, y + h, r);
  c.arcTo(x, y + h, x, y, r);
  c.arcTo(x, y, x + w, y, r);
  c.closePath();
}

function ellipsize(c: CanvasRenderingContext2D, text: string, maxWidth: number) {
  if (c.measureText(text).width <= maxWidth) return text;
  let end = text.length;
  while (end > 1 && c.measureText(`${text.slice(0, end)}…`).width > maxWidth) end--;
  return `${text.slice(0, end)}…`;
}

/** "10 s", "30 s", "2 min". */
function formatStep(seconds: number): string {
  return seconds >= 60 && seconds % 60 === 0 ? `${seconds / 60} min` : `${seconds} s`;
}

/** m:ss or h:mm:ss. Exported for tests. */
export function formatTime(seconds: number): string {
  if (!Number.isFinite(seconds) || seconds < 0) return "0:00";
  const total = Math.floor(seconds);
  const hours = Math.floor(total / 3600);
  const minutes = Math.floor((total % 3600) / 60);
  const secs = String(total % 60).padStart(2, "0");
  return hours > 0 ? `${hours}:${String(minutes).padStart(2, "0")}:${secs}` : `${minutes}:${secs}`;
}
