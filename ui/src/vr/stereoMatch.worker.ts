import { matchCentre, PATCH_HEIGHT, PATCH_WIDTH, type StereoMatch } from "./stereoMatch";

/** Both eyes' pictures as WebGL reads them: RGBA, the left eye's first. */
export interface MatchRequest {
  pixels: Uint8Array<ArrayBuffer>;
  maxRise: number;
}

/** The answer, with the pixels handed back to be filled again. */
export interface MatchReply {
  match: StereoMatch | null;
  pixels: Uint8Array<ArrayBuffer>;
}

const COUNT = PATCH_WIDTH * PATCH_HEIGHT;

function brightness(pixels: Uint8Array, eye: 0 | 1): Uint8Array {
  const out = new Uint8Array(COUNT);
  for (let i = 0, at = eye * COUNT * 4; i < COUNT; i++, at += 4) {
    out[i] = (pixels[at] + 2 * pixels[at + 1] + pixels[at + 2]) >> 2;
  }
  return out;
}

self.onmessage = ({ data: { pixels, maxRise } }: MessageEvent<MatchRequest>) => {
  const reply: MatchReply = { match: matchCentre(brightness(pixels, 0), brightness(pixels, 1), maxRise), pixels };
  self.postMessage(reply, { transfer: [pixels.buffer] });
};
