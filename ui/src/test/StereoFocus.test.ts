import { describe, expect, it } from "vitest";
import { CAMERA_HALF_SPACING, CameraCalibration, gazeAxes, solveNearness, StereoFocus } from "../vr/stereoFocus";
import { matchCentre, PATCH_HALF_WIDTH, PATCH_HEIGHT, PATCH_WIDTH, WIDE_RISE } from "../vr/stereoMatch";

const PIXEL = (2 * PATCH_HALF_WIDTH) / PATCH_WIDTH;

/** Smooth random texture, moved by the given pixels. */
function picture(right: number, up: number) {
  const out = new Uint8Array(PATCH_WIDTH * PATCH_HEIGHT);
  const noise = (x: number, y: number) => {
    const n = Math.sin(x * 127.1 + y * 311.7) * 43758.5453;
    return n - Math.floor(n);
  };
  for (let y = 0; y < PATCH_HEIGHT; y++)
    for (let x = 0; x < PATCH_WIDTH; x++) {
      const [u, v] = [(x - right) / 4, (y - up) / 4];
      const [i, j] = [Math.floor(u), Math.floor(v)];
      const [a, b] = [u - i, v - j];
      const top = noise(i, j + 1) * (1 - a) + noise(i + 1, j + 1) * a;
      const bottom = noise(i, j) * (1 - a) + noise(i + 1, j) * a;
      out[y * PATCH_WIDTH + x] = 255 * (bottom * (1 - b) + top * b);
    }
  return out;
}

describe("stereo focus", () => {
  it("finds how far apart and how uneven the two pictures are", () => {
    const match = matchCentre(picture(10, 1.5), picture(-10, -1.5), WIDE_RISE)!;
    expect(match.across / PIXEL).toBeCloseTo(20, 0);
    expect(match.rise / PIXEL).toBeCloseTo(3, 0);
  });

  it("does not guess at a blank wall or a repeating pattern", () => {
    const blank = new Uint8Array(PATCH_WIDTH * PATCH_HEIGHT).fill(120);
    expect(matchCentre(blank, blank, WIDE_RISE)).toBeNull();
    const stripes = blank.map((_, i) => 120 + 80 * Math.sin((i % PATCH_WIDTH) * 0.5));
    expect(matchCentre(stripes, stripes, WIDE_RISE)).toBeNull();
  });

  it("gets the distance back, wherever the viewer looks", () => {
    // Something 40 cm along a gaze that is down and to the side, as each lens saw it.
    const gaze = [0.5, -0.4, -Math.sqrt(1 - 0.25 - 0.16)] as const;
    const { right, up } = gazeAxes(gaze);
    expect(up[0]).toBe(0); // so the lenses, side by side along x, put it at the same height
    const match = { across: (2 * CAMERA_HALF_SPACING * right[0]) / 0.4, rise: 0 };
    expect(1 / solveNearness(match, gaze)!).toBeCloseTo(0.4);
  });

  it("works out how the lenses are turned, in spite of false matches", () => {
    const calibration = new CameraCalibration();
    const turn = [0.002, 0.01, -0.003];
    for (let i = 0; i < 80; i++) {
      const gaze = calibration.nextGaze(i)!;
      const { up } = gazeAxes(gaze);
      const moved = [
        turn[1] * gaze[2] - turn[2] * gaze[1],
        turn[2] * gaze[0] - turn[0] * gaze[2],
        turn[0] * gaze[1] - turn[1] * gaze[0],
      ];
      const rise = 2 * (moved[0] * up[0] + moved[1] * up[1] + moved[2] * up[2]);
      calibration.add({ across: 0.05, rise: i % 4 === 3 ? 0.04 * Math.sin(i * 7) : rise }, gaze);
    }
    turn.forEach((expected, axis) => expect(calibration.turn[axis]).toBeCloseTo(expected, 3));
  });

  it("starts afresh when another camera takes over", () => {
    const calibration = new CameraCalibration();
    const film = (sideTurn: number, count: number) => {
      for (let i = 0; i < count; i++) {
        const gaze = calibration.nextGaze(i + sideTurn)!;
        const { up } = gazeAxes(gaze);
        calibration.add({ across: 0.05, rise: 2 * sideTurn * (gaze[2] * up[0] - gaze[0] * up[2]) }, gaze);
      }
    };
    film(0.012, 200);
    expect(calibration.turn[1]).toBeCloseTo(0.012, 3);
    film(-0.012, 40);
    expect(calibration.turn[1]).toBeCloseTo(-0.012, 3);
  });

  it("measures a still picture all over once, and goes on when it changes", () => {
    const calibration = new CameraCalibration();
    let measured = 0;
    while (calibration.nextGaze(5) && measured < 1000) measured++;
    expect(measured).toBe(20);
    expect(calibration.nextGaze(5)).toBeNull();
    expect(calibration.nextGaze(6)).not.toBeNull();
  });

  it("follows a change smoothly, ignores one odd reading, and holds when unsure", () => {
    const focus = new StereoFocus();
    let now = 0;
    const run = (ms: number) => {
      for (const end = now + ms; now < end; now += 11) focus.advance(now);
      return focus.current.nearness;
    };
    focus.measured(2);
    expect(run(2000)).toBe(0);
    focus.measured(2);
    expect(run(100)).toBeLessThan(1.5);
    expect(run(2000)).toBeCloseTo(2);
    expect(focus.label).toBe("50 cm");
    focus.measured(5);
    focus.measured(null);
    expect(run(2000)).toBeCloseTo(2);
  });
});
