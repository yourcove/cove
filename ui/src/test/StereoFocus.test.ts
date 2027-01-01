import { describe, expect, it } from "vitest";
import {
  CAMERA_HALF_SPACING,
  CameraCalibration,
  gazeAxes,
  placeWatched,
  shownNearness,
  solveNearness,
  StereoFocus,
} from "../vr/stereoFocus";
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

  it("takes out the lenses' turn only as far as the background stays believable", () => {
    // The turn moves everything 0.02 away or nearer. Half of what is seen is close, half is the background.
    const holdFor = (background: number, push = -0.01) => {
      const calibration = new CameraCalibration();
      for (let i = 0; i < 80; i++) {
        const gaze = calibration.nextGaze(i)!;
        const { right, up } = gazeAxes(gaze);
        const moved = [push * gaze[2], 0, -push * gaze[0]];
        const along = (axis: readonly number[]) => 2 * (moved[0] * axis[0] + moved[2] * axis[2]);
        const filmed = (i % 2 ? 0.1 : background) * right[0];
        calibration.add({ across: filmed + along(right), rise: along(up) }, gaze);
      }
      return calibration.hold;
    };
    expect(holdFor(0.01)).toBe(0); // believable, so the whole turn is taken out
    expect(holdFor(-0.012)).toBeCloseTo(0.006, 3);
    expect(holdFor(-0.05)).toBeCloseTo(0.01, 3); // never nearer than it was filmed
    // A turn that brings things nearer: needed in full, in part, and not at all.
    expect(holdFor(0.005, 0.01)).toBe(0);
    expect(holdFor(0.02, 0.01)).toBeCloseTo(-0.0056, 3);
    expect(holdFor(0.05, 0.01)).toBeCloseTo(-0.01, 3);
  });

  it("shows what is watched nearer by what was held back", () => {
    const ahead = [0, 0, -1] as const;
    const alignment = { nearness: 1, turn: [0, 0, 0] as const, hold: CAMERA_HALF_SPACING };
    expect(shownNearness(alignment, ahead, CAMERA_HALF_SPACING)).toBeCloseTo(2);
    expect(shownNearness({ ...alignment, hold: -1 }, ahead, CAMERA_HALF_SPACING)).toBe(0);
    expect(shownNearness({ ...alignment, hold: 0 }, ahead, CAMERA_HALF_SPACING)).toBe(1);
  });

  it("looks wider once when nothing is found, and says when it knows no distance yet", () => {
    const focus = new StereoFocus();
    expect(focus.label).toBe("…");
    focus.measured(null);
    expect(focus.wider).toBe(true);
    focus.measured(null, true);
    expect(focus.wider).toBe(false);
    // Something 8 cm away, whose readings differ more than those of something further would.
    focus.measured(null);
    focus.measured(12, true);
    focus.measured(13, true);
    for (let now = 0; now < 2000; now += 11) focus.advance(now);
    expect(focus.label).toBe("10 cm");
  });

  it("can move only close-ups away, and leave the rest where it was filmed", () => {
    const ahead = [0, 0, -1] as const;
    const away = 0.01; // the lenses' turn moves each eye's picture out by this
    const full = { turn: [0, -away, 0] as const, hold: 0.004 };
    const place = (nearness: number, viewerHalf: number, onlyCloseUps: boolean) =>
      placeWatched({ ...full, nearness }, ahead, CAMERA_HALF_SPACING, viewerHalf, onlyCloseUps);
    for (const viewerHalf of [0.03, 0.035]) {
      // How much nearer than as filmed it appears to a level head, in radians for each eye.
      const { lens, eyes, hold } = place(1, viewerHalf, true);
      expect(eyes * viewerHalf - lens + hold - away).toBeCloseTo(0);
      // A close-up is placed just as "full" places it, and "full" is the same at every distance.
      expect(place(4, viewerHalf, true)).toEqual(place(4, viewerHalf, false));
    }
    expect(place(1, 0.03, false).hold).toBe(0.004);
    // Pulling a background back from past infinity is kept at any distance.
    const pulled = { nearness: 1, turn: [0, 0.01, 0] as const, hold: -0.004 };
    expect(placeWatched(pulled, ahead, CAMERA_HALF_SPACING, 0.03, true).hold).toBe(-0.004);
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
