/**
 * Lines a stereo video up with the viewer's eyes, so that near things are not seen double.
 *
 * Two things pull the eyes' pictures apart. The lenses that filmed the video stayed level, so when the
 * viewer leans or turns their head, their eyes no longer sit where the lenses did; how much that matters
 * depends on how far away the thing being watched is. And the lenses are rarely quite parallel, which
 * leaves one picture higher than the other away from the middle, for the whole video.
 *
 * Both are measured from the video itself, by finding the same thing in both eyes' pictures. At the centre
 * of the view the sideways difference gives the distance. All over the picture, any height difference
 * shows how the lenses are turned ({@link CameraCalibration}).
 *
 * All vectors are along the video's axes: x right, y up, -z ahead.
 */

import { NARROW_RISE, PATCH_HALF_WIDTH, PATCH_HEIGHT, PATCH_WIDTH, WIDE_RISE, type StereoMatch } from "./stereoMatch";
import type { MatchReply, MatchRequest } from "./stereoMatch.worker";

type Vec3 = readonly [number, number, number];

/** Half the usual spacing of a VR180 camera's lenses, in metres. */
export const CAMERA_HALF_SPACING = 0.0325;

/**
 * The right and up of a small picture taken along `gaze`. Right follows the line between the lenses, so a
 * thing's two copies are level in it at any distance, unless the lenses are turned.
 */
export function gazeAxes(gaze: Vec3): { right: Vec3; up: Vec3 } {
  const [x, y, z] = gaze;
  const across = Math.sqrt(Math.max(1e-6, 1 - x * x));
  return { right: [across, (-x * y) / across, (-x * z) / across], up: [0, -z / across, y / across] };
}

export interface Alignment {
  /** 1 / metres to what is being watched; 0 is far away. */
  nearness: number;
  /** Turn the left eye's picture lookup by this (axis times radians), and the right eye's by the opposite. */
  turn: Vec3;
}

export const NO_ALIGNMENT: Alignment = { nearness: 0, turn: [0, 0, 0] };

const MAX_NEARNESS = 6;

/** 1 / metres to what was matched along `gaze`, or null looking so far sideways that the lenses line up. */
export function solveNearness(match: StereoMatch, gaze: Vec3, halfSpacing = CAMERA_HALF_SPACING): number | null {
  const across = gazeAxes(gaze).right[0];
  if (across < 0.35) return null;
  return Math.min(MAX_NEARNESS, Math.max(0, match.across / 2 / (halfSpacing * across)));
}

// Where in the picture the lenses' turn is measured, in an order that covers all of it early on.
const CALIBRATION_GAZES: readonly Vec3[] = [
  [-40, -30],
  [40, -30],
  [0, 0],
  [-40, 20],
  [40, 20],
  [0, -30],
  [-20, -15],
  [20, -15],
  [-20, 20],
  [20, 20],
  [-40, 0],
  [40, 0],
  [-20, -40],
  [20, -40],
  [0, 20],
  [0, -15],
  [-30, 40],
  [30, 40],
  [-30, -50],
  [30, -50],
].map(([side, height]) => {
  const [a, b] = [(side * Math.PI) / 180, (height * Math.PI) / 180];
  return [Math.sin(a) * Math.cos(b), Math.sin(b), -Math.cos(a) * Math.cos(b)] as const;
});

const MAX_SAMPLES = 240;
const MIN_SAMPLES = 12;
// How well a true match measures a height difference, and how far lenses are likely to be turned.
const SAMPLE_NOISE = (0.12 * Math.PI) / 180;
const LIKELY_TURN = (1.5 * Math.PI) / 180;
// Another camera took over when the latest samples no longer fit, yet agree on a different turn. Close-ups
// give false matches that fit nothing, and those must not throw away what is known.
const RECENT_SAMPLES = 24;
const FITTING_BEFORE = 0.5;
const FITTING_AFTER = 0.75;
const MISFIT = 3 * SAMPLE_NOISE;

/** Works out how the two lenses are turned relative to each other from height differences across the video. */
export class CameraCalibration {
  /** See {@link Alignment.turn}. Zero until there is enough to go by. */
  turn: Vec3 = [0, 0, 0];
  private samples: TurnSample[] = [];
  private next = 0;
  private roundStartedAt: number | null = null;

  get sampleCount(): number {
    return this.samples.length;
  }

  /** Where to measure next, or null once a still picture has been measured all over. */
  nextGaze(videoTime: number): Vec3 | null {
    if (this.next === 0) {
      if (this.roundStartedAt === videoTime) return null;
      this.roundStartedAt = videoTime;
    }
    const gaze = CALIBRATION_GAZES[this.next];
    this.next = (this.next + 1) % CALIBRATION_GAZES.length;
    return gaze;
  }

  add(match: StereoMatch, gaze: Vec3) {
    const [x, y, z] = gaze;
    const across = Math.sqrt(1 - x * x);
    this.samples.push({ factors: [across, (-x * y) / across, (-x * z) / across], rise: match.rise });
    if (this.samples.length > MAX_SAMPLES) this.samples.shift();
    if (this.samples.length < MIN_SAMPLES) return;
    if (this.samples.length >= 2 * RECENT_SAMPLES) {
      const recent = this.samples.slice(-RECENT_SAMPLES);
      const enough = RECENT_SAMPLES * FITTING_AFTER;
      if (
        countFitting(recent, this.turn) < RECENT_SAMPLES * FITTING_BEFORE &&
        countFitting(recent, solveTurn(recent)) >= enough
      ) {
        this.samples = recent;
      }
    }
    this.turn = solveTurn(this.samples);
  }
}

interface TurnSample {
  /** How much a small turn about each axis raises something seen along the sample's gaze. */
  factors: Vec3;
  rise: number;
}

function countFitting(samples: readonly TurnSample[], turn: Vec3): number {
  return samples.filter(({ factors, rise }) => Math.abs(rise - 2 * dot(factors, turn)) < MISFIT).length;
}

/** Least squares, over and over with less say for what disagrees, so false matches drop out. */
function solveTurn(samples: readonly TurnSample[]): Vec3 {
  let turn: number[] = [0, 0, 0];
  for (let pass = 0; pass < 12; pass++) {
    const prior = (SAMPLE_NOISE / LIKELY_TURN) ** 2;
    const m = [prior, 0, 0, 0, prior, 0, 0, 0, prior];
    const v = [0, 0, 0];
    for (const { factors, rise } of samples) {
      const error = rise - (factors[0] * turn[0] + factors[1] * turn[1] + factors[2] * turn[2]);
      // The first passes listen to nearly everything, so that a large turn is not taken for noise.
      const width = SAMPLE_NOISE * Math.max(1, 8 / (pass + 1));
      const weight = 1 / (1 + (error / width) ** 2) ** 2;
      for (let row = 0; row < 3; row++) {
        v[row] += weight * factors[row] * rise;
        for (let column = 0; column < 3; column++) m[row * 3 + column] += weight * factors[row] * factors[column];
      }
    }
    turn = solve3(m, v);
  }
  // Each eye's picture takes half.
  return [turn[0] / 2, turn[1] / 2, turn[2] / 2];
}

function dot(a: Vec3, b: Vec3): number {
  return a[0] * b[0] + a[1] * b[1] + a[2] * b[2];
}

/** Solves m x = v for a symmetric positive 3 by 3 matrix. */
function solve3(m: number[], v: number[]): number[] {
  const [a, b, c, , d, e, , , f] = m;
  const [p, q, r] = [d * f - e * e, c * e - b * f, b * e - c * d];
  const det = a * p + b * q + c * r;
  return [
    (p * v[0] + q * v[1] + r * v[2]) / det,
    (q * v[0] + (a * f - c * c) * v[1] + (b * c - a * e) * v[2]) / det,
    (r * v[0] + (b * c - a * e) * v[1] + (a * d - b * b) * v[2]) / det,
  ];
}

// How often the scene is measured, and how quickly the picture follows.
const MEASURE_EVERY_MS = 60;
// Once the lenses are known they only need watching, in case another camera takes over.
const CALIBRATED_AFTER = 80;
const CALIBRATED_EVERY = 4;
const FOLLOW_MS = 200;
const FOLLOW_TURN_MS = 1000;
// A reading this different from the last (1 / metres) needs a second one that agrees: a single one is as
// likely a false match, and a real cut only waits one more measurement.
const JUMP = 0.7;

/** Follows the measurements smoothly, and holds the last good one while there is nothing to go by. */
export class StereoFocus {
  current: Alignment = NO_ALIGNMENT;
  readonly calibration = new CameraCalibration();
  private target = 0;
  private doubted: number | null = null;
  private turns = 0;
  private lastFrame: number | null = null;

  /** Where to measure the lenses next, or null when it is the turn of what is being watched. */
  nextCalibrationGaze(videoTime: number): Vec3 | null {
    const every = this.calibration.sampleCount < CALIBRATED_AFTER ? 2 : CALIBRATED_EVERY;
    return this.turns++ % every === 0 ? this.calibration.nextGaze(videoTime) : null;
  }

  measured(reading: number | null) {
    if (reading == null) return;
    const close = (other: number) => Math.abs(other - reading) < JUMP;
    if (close(this.target) || (this.doubted != null && close(this.doubted))) {
      this.target = reading;
      this.doubted = null;
    } else {
      this.doubted = reading;
    }
  }

  /** Moves towards the latest measurement; call once a frame. */
  advance(now: number) {
    const passed = this.lastFrame == null ? 0 : Math.max(0, now - this.lastFrame);
    this.lastFrame = now;
    const ease = (from: number, to: number, ms: number) => from + (to - from) * (1 - Math.exp(-passed / ms));
    const { nearness, turn } = this.current;
    const lenses = this.calibration.turn;
    this.current = {
      nearness: ease(nearness, this.target, FOLLOW_MS),
      turn: [
        ease(turn[0], lenses[0], FOLLOW_TURN_MS),
        ease(turn[1], lenses[1], FOLLOW_TURN_MS),
        ease(turn[2], lenses[2], FOLLOW_TURN_MS),
      ],
    };
  }

  /** For the in-headset strip, rounded so that it does not flicker. */
  get label(): string {
    const { nearness } = this.current;
    if (nearness < 0.4) return "far";
    return nearness > 1 ? `${Math.round(20 / nearness) * 5} cm` : `${(1 / nearness).toFixed(1)} m`;
  }
}

/**
 * Draws a small picture along a direction for each eye and reads it back without holding up the frame:
 * the pixels are collected a frame or more later, once the graphics card says they are ready, and compared in
 * a worker.
 */
export function createCentreSampler(gl: WebGL2RenderingContext) {
  // Drawn at four times the size and averaged down, so that fine detail does not turn into noise.
  const width = PATCH_WIDTH * 4;
  const height = PATCH_HEIGHT * 4;
  const texture = gl.createTexture();
  gl.bindTexture(gl.TEXTURE_2D, texture);
  gl.texStorage2D(gl.TEXTURE_2D, 3, gl.RGBA8, width, height * 2);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR_MIPMAP_NEAREST);
  const framebuffer = (level: number) => {
    const target = gl.createFramebuffer();
    gl.bindFramebuffer(gl.FRAMEBUFFER, target);
    gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, texture, level);
    return target;
  };
  const large = framebuffer(0);
  const small = framebuffer(2);
  gl.bindFramebuffer(gl.FRAMEBUFFER, null);
  let pixels = new Uint8Array(PATCH_WIDTH * PATCH_HEIGHT * 2 * 4);
  const packBuffer = gl.createBuffer();
  gl.bindBuffer(gl.PIXEL_PACK_BUFFER, packBuffer);
  // Chrome logs a performance warning about reusing this, yet it measured twice as fast as fresh storage
  // each time or a COPY usage, which are quiet.
  gl.bufferData(gl.PIXEL_PACK_BUFFER, pixels.length, gl.STREAM_READ);
  gl.bindBuffer(gl.PIXEL_PACK_BUFFER, null);
  type Measurement = { gaze: Vec3; calibrating: boolean };
  let drawn: (Measurement & { fence: WebGLSync }) | null = null;
  let matching: Measurement | null = null;
  let finished: (Measurement & { match: StereoMatch | null }) | null = null;
  let lastAt = -Infinity;
  const worker = new Worker(new URL("./stereoMatch.worker.ts", import.meta.url), { type: "module" });
  worker.onmessage = ({ data }: MessageEvent<MatchReply>) => {
    pixels = data.pixels;
    if (matching) finished = { ...matching, match: data.match };
    matching = null;
  };

  return {
    /** Moves the measurement along; returns it once finished, with the gaze it was taken along. */
    collect(): (Measurement & { match: StereoMatch | null }) | null {
      if (drawn) {
        const state = gl.clientWaitSync(drawn.fence, 0, 0);
        if (state === gl.ALREADY_SIGNALED || state === gl.CONDITION_SATISFIED) {
          gl.deleteSync(drawn.fence);
          gl.bindBuffer(gl.PIXEL_PACK_BUFFER, packBuffer);
          gl.getBufferSubData(gl.PIXEL_PACK_BUFFER, 0, pixels);
          gl.bindBuffer(gl.PIXEL_PACK_BUFFER, null);
          matching = { gaze: drawn.gaze, calibrating: drawn.calibrating };
          drawn = null;
          const request: MatchRequest = { pixels, maxRise: matching.calibrating ? WIDE_RISE : NARROW_RISE };
          worker.postMessage(request, [pixels.buffer]);
        }
      }
      const result = finished;
      finished = null;
      return result;
    },
    due(now: number): boolean {
      return !drawn && !matching && !finished && now - lastAt >= MEASURE_EVERY_MS;
    },
    /**
     * Starts a measurement along `gaze`. `draw` draws one eye's picture through the given inverse
     * view-projection. Leaves this sampler's texture and framebuffer bound.
     */
    start(now: number, gaze: Vec3, calibrating: boolean, draw: (eye: 0 | 1, inverse: Float32Array) => void) {
      lastAt = now;
      const { right, up } = gazeAxes(gaze);
      const [w, h] = [PATCH_HALF_WIDTH, (PATCH_HALF_WIDTH * PATCH_HEIGHT) / PATCH_WIDTH];
      const inverse = new Float32Array([
        right[0] * w,
        right[1] * w,
        right[2] * w,
        0,
        up[0] * h,
        up[1] * h,
        up[2] * h,
        0,
        0,
        0,
        0,
        0,
        gaze[0],
        gaze[1],
        gaze[2],
        1,
      ]);
      gl.bindFramebuffer(gl.FRAMEBUFFER, large);
      for (const eye of [0, 1] as const) {
        gl.viewport(0, eye * height, width, height);
        draw(eye, inverse);
      }
      gl.bindTexture(gl.TEXTURE_2D, texture);
      gl.generateMipmap(gl.TEXTURE_2D);
      gl.bindFramebuffer(gl.FRAMEBUFFER, small);
      gl.bindBuffer(gl.PIXEL_PACK_BUFFER, packBuffer);
      gl.readPixels(0, 0, PATCH_WIDTH, PATCH_HEIGHT * 2, gl.RGBA, gl.UNSIGNED_BYTE, 0);
      gl.bindBuffer(gl.PIXEL_PACK_BUFFER, null);
      const fence = gl.fenceSync(gl.SYNC_GPU_COMMANDS_COMPLETE, 0);
      gl.flush();
      if (fence) drawn = { fence, gaze, calibrating };
    },
    dispose() {
      worker.terminate();
      if (drawn) gl.deleteSync(drawn.fence);
      gl.deleteFramebuffer(large);
      gl.deleteFramebuffer(small);
      gl.deleteTexture(texture);
      gl.deleteBuffer(packBuffer);
    },
  };
}
