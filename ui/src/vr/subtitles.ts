/**
 * Subtitles in the headset. The browser reads them from the element's tracks but would only draw them on the
 * page, and by the element's own clock; here they are looked up by the video's time and drawn as a picture.
 */
export const SUBTITLE_WIDTH = 1280;
export const SUBTITLE_HEIGHT = 240;
const FONT_SIZE = 46;
const LINE_HEIGHT = 58;
const MOST_LINES = 4;

export class Subtitles {
  readonly canvas = document.createElement("canvas");
  private readonly context: CanvasRenderingContext2D;
  private track: TextTrack | null = null;
  private drawn = "";

  constructor(
    private readonly element: () => HTMLVideoElement,
    private readonly time: () => number,
  ) {
    this.canvas.width = SUBTITLE_WIDTH;
    this.canvas.height = SUBTITLE_HEIGHT;
    this.context = this.canvas.getContext("2d")!;
    // Whoever has them on in the page wants them here too.
    this.track = this.tracks().find((track) => track.mode === "showing") ?? null;
  }

  private tracks(): TextTrack[] {
    return Array.from(this.element().textTracks ?? []).filter(
      ({ kind }) => kind === "captions" || kind === "subtitles",
    );
  }

  /** The track being shown, "off", or null when the video has none. */
  get label(): string | null {
    const tracks = this.tracks();
    if (tracks.length === 0) return null;
    const { track } = this;
    return track && tracks.includes(track) ? track.label || track.language || "on" : "off";
  }

  /** Goes through every track, then off. */
  next() {
    const tracks = this.tracks();
    this.track = tracks[(this.track ? tracks.indexOf(this.track) : -1) + 1] ?? null;
  }

  /** Whether there is something to read now. Call `redraw` for its picture. */
  get text(): string {
    const { track } = this;
    if (!track || !this.tracks().includes(track)) return "";
    // The browser only loads a track that is not disabled.
    if (track.mode === "disabled") track.mode = "hidden";
    return textAt(track.cues, this.time());
  }

  /** Draws `text`; returns whether the picture changed. */
  redraw(text: string): boolean {
    if (text === this.drawn) return false;
    this.drawn = text;
    const c = this.context;
    c.clearRect(0, 0, SUBTITLE_WIDTH, SUBTITLE_HEIGHT);
    c.font = `600 ${FONT_SIZE}px system-ui, sans-serif`;
    c.textAlign = "center";
    c.textBaseline = "middle";
    c.lineJoin = "round";
    c.lineWidth = 9;
    c.strokeStyle = "rgba(0, 0, 0, 0.9)";
    c.fillStyle = "#ffffff";
    const lines = wrap(text, SUBTITLE_WIDTH - 40, (line) => c.measureText(line).width).slice(0, MOST_LINES);
    lines.forEach((line, index) => {
      const y = SUBTITLE_HEIGHT - (lines.length - index - 0.5) * LINE_HEIGHT;
      c.strokeText(line, SUBTITLE_WIDTH / 2, y);
      c.fillText(line, SUBTITLE_WIDTH / 2, y);
    });
    return true;
  }
}

/** What the cues say at a moment, without their markup. Exported for tests. */
export function textAt(cues: ArrayLike<TextTrackCue> | null, time: number): string {
  return Array.from(cues ?? [])
    .filter((cue) => cue.startTime <= time && time < cue.endTime)
    .map((cue) => ((cue as VTTCue).getCueAsHTML().textContent ?? "").trim())
    .filter(Boolean)
    .join("\n");
}

/** Breaks text into lines no wider than `width`. Exported for tests. */
export function wrap(text: string, width: number, measure: (line: string) => number): string[] {
  return text.split("\n").flatMap((paragraph) => {
    const lines: string[] = [];
    let line = "";
    for (const word of paragraph.split(/\s+/).filter(Boolean)) {
      const longer = line ? `${line} ${word}` : word;
      if (line && measure(longer) > width) {
        lines.push(line);
        line = word;
      } else {
        line = longer;
      }
    }
    return line ? [...lines, line] : lines;
  });
}
