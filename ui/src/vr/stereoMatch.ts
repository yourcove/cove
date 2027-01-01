/**
 * Finds the same thing in the left and right eye's picture. Kept apart from the rest so that it can run in
 * a worker (`stereoMatch.worker.ts`): it takes several milliseconds, which a headset frame cannot spare.
 */

/** The measured picture of each eye, in pixels. Rows run bottom to top, as WebGL reads them. */
export const PATCH_WIDTH = 128;
export const PATCH_HEIGHT = 64;
/** Half the width of that picture at unit distance: 20° each side. */
export const PATCH_HALF_WIDTH = Math.tan((20 * Math.PI) / 180);
const PIXEL = (2 * PATCH_HALF_WIDTH) / PATCH_WIDTH;

// Small windows place a thing exactly, large ones tell it from its surroundings; the scores are averaged.
const WINDOW_HALVES = [8, 12, 18];
// How far apart the two copies may be, in pixels.
const MIN_SHIFT = -6;
const MAX_SHIFT = 80;
/** How uneven the copies may be: before the lenses' turn is known, and once it is taken out. */
export const WIDE_RISE = 8;
export const NARROW_RISE = 2;
/**
 * Something closer than about 15 cm is further apart than is searched. When nothing is found, a picture this many
 * times wider is tried, in which the copies are as many times closer together.
 */
export const WIDER = 2;
export const WIDER_RISE = 4;
// Only detail this fine is compared. Soft shading looks alike in too many places.
const DETAIL_HALF = 6;
// Below these a match is not trusted: plain walls and repeating patterns.
const MIN_CONTRAST = 1;
const MIN_SCORE = 0.4;
const MIN_MARGIN = 0.1;
const RIVAL_DISTANCE = 6;

export interface StereoMatch {
  /** How much further right, and how much higher, the left eye's copy is, at unit distance. */
  across: number;
  rise: number;
}

/** Finds what is at the centre of the view in both eyes' brightness pictures, or null when unsure. */
export function matchCentre(leftPicture: Uint8Array, rightPicture: Uint8Array, maxRise: number): StereoMatch | null {
  const left = detail(leftPicture);
  const right = detail(rightPicture);
  const centreX = PATCH_WIDTH / 2;
  const centreY = PATCH_HEIGHT / 2;
  const columns = MAX_SHIFT - MIN_SHIFT + 1;
  const rows = 2 * maxRise + 1;
  const scores = new Float32Array(columns * rows);
  let bestAt = 0;
  for (let row = 0; row < rows; row++) {
    for (let column = 0; column < columns; column++) {
      const shift = column + MIN_SHIFT;
      const rise = row - maxRise;
      // Split between the eyes, so that it is the thing straight ahead of the viewer that is compared.
      const leftX = centreX + (shift >> 1);
      const leftY = centreY + (rise >> 1);
      const at = row * columns + column;
      for (const half of WINDOW_HALVES) {
        scores[at] += correlation(left, leftX, leftY, right, leftX - shift, leftY - rise, half) / WINDOW_HALVES.length;
      }
      if (scores[at] > scores[bestAt]) bestAt = at;
    }
  }
  const best = scores[bestAt];
  if (best < MIN_SCORE) return null;
  const bestRow = Math.floor(bestAt / columns);
  const bestColumn = bestAt % columns;
  if (bestColumn === 0 || bestColumn === columns - 1 || bestRow === 0 || bestRow === rows - 1) return null;
  for (let at = 0; at < scores.length; at++) {
    if (Math.abs((at % columns) - bestColumn) > RIVAL_DISTANCE && scores[at] > best - MIN_MARGIN) return null;
  }
  const across = bestColumn + MIN_SHIFT + peak(scores[bestAt - 1], best, scores[bestAt + 1]);
  const rise = bestRow - maxRise + peak(scores[bestAt - columns], best, scores[bestAt + columns]);
  return { across: across * PIXEL, rise: rise * PIXEL };
}

/** The picture less its own blur, by way of a summed-area table. */
function detail(picture: Uint8Array): Float32Array {
  const stride = PATCH_WIDTH + 1;
  const sums = new Float64Array(stride * (PATCH_HEIGHT + 1));
  for (let y = 0; y < PATCH_HEIGHT; y++) {
    let line = 0;
    for (let x = 0; x < PATCH_WIDTH; x++) {
      line += picture[y * PATCH_WIDTH + x];
      sums[(y + 1) * stride + x + 1] = sums[y * stride + x + 1] + line;
    }
  }
  const out = new Float32Array(picture.length);
  for (let y = 0; y < PATCH_HEIGHT; y++) {
    const top = Math.max(0, y - DETAIL_HALF) * stride;
    const bottom = Math.min(PATCH_HEIGHT, y + DETAIL_HALF + 1) * stride;
    for (let x = 0; x < PATCH_WIDTH; x++) {
      const from = Math.max(0, x - DETAIL_HALF);
      const to = Math.min(PATCH_WIDTH, x + DETAIL_HALF + 1);
      const around = sums[bottom + to] - sums[top + to] - sums[bottom + from] + sums[top + from];
      out[y * PATCH_WIDTH + x] = picture[y * PATCH_WIDTH + x] - around / ((to - from) * ((bottom - top) / stride));
    }
  }
  return out;
}

/** How alike two windows are, -1 to 1, whatever their contrast; -1 where there is nothing to compare. */
function correlation(
  a: Float32Array,
  ax: number,
  ay: number,
  b: Float32Array,
  bx: number,
  by: number,
  half: number,
): number {
  let sumA = 0;
  let sumB = 0;
  let sumAA = 0;
  let sumBB = 0;
  let sumAB = 0;
  for (let y = -half; y < half; y++) {
    let atA = (ay + y) * PATCH_WIDTH + ax - half;
    let atB = (by + y) * PATCH_WIDTH + bx - half;
    for (let x = 0; x < 2 * half; x++) {
      const valueA = a[atA++];
      const valueB = b[atB++];
      sumA += valueA;
      sumB += valueB;
      sumAA += valueA * valueA;
      sumBB += valueB * valueB;
      sumAB += valueA * valueB;
    }
  }
  const count = 4 * half * half;
  const varianceA = sumAA / count - (sumA / count) ** 2;
  const varianceB = sumBB / count - (sumB / count) ** 2;
  if (varianceA < MIN_CONTRAST ** 2 || varianceB < MIN_CONTRAST ** 2) return -1;
  return (sumAB / count - (sumA * sumB) / count ** 2) / Math.sqrt(varianceA * varianceB);
}

/** Where between pixels a peak lies, from its height and its neighbours'. */
function peak(before: number, top: number, after: number): number {
  const bend = before - 2 * top + after;
  return bend < 0 ? Math.max(-0.5, Math.min(0.5, (before - after) / (2 * bend))) : 0;
}
