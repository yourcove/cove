/**
 * Plays sound faster or slower without changing its pitch: short overlapping stretches are taken closer
 * together or further apart, each shifted a little to where it best continues the one before (WSOLA).
 */
const HOP_S = 0.02;
const SEARCH_S = 0.01;
const COARSE = 4;

export class TimeStretch {
  private readonly hop: number;
  private readonly search: number;
  private readonly fade: Float32Array;
  private input: Float32Array<ArrayBuffer>[];
  /** Where the next stretch should come from, and where the last one would naturally carry on; in `input`. */
  private next = 0;
  private natural = 0;
  private started = false;

  constructor(
    private readonly rate: number,
    channels: number,
    sampleRate: number,
  ) {
    this.hop = Math.round(HOP_S * sampleRate);
    this.search = Math.round(SEARCH_S * sampleRate);
    this.fade = Float32Array.from(
      { length: this.hop },
      (_, i) => 0.5 - 0.5 * Math.cos((Math.PI * (i + 0.5)) / this.hop),
    );
    this.input = Array.from({ length: channels }, () => new Float32Array(0));
  }

  /** Takes more sound and returns what can be made of it so far, one array per channel. */
  push(more: readonly Float32Array[]): Float32Array<ArrayBuffer>[] {
    const { hop, search, fade } = this;
    const dropped = Math.max(0, Math.min(this.natural, Math.floor(this.next) - search));
    this.input = this.input.map((kept, channel) => {
      const joined = new Float32Array(kept.length - dropped + more[channel]!.length);
      joined.set(kept.subarray(dropped));
      joined.set(more[channel]!, kept.length - dropped);
      return joined;
    });
    this.next -= dropped;
    this.natural -= dropped;
    const length = this.input[0]!.length;
    const hops: number[][] = [];
    while (Math.max(Math.round(this.next) + search, this.natural) + 2 * hop <= length) {
      const nominal = Math.round(this.next);
      const from = this.started ? this.bestNear(nominal) : nominal;
      hops.push([this.started ? this.natural : from, from]);
      this.started = true;
      this.natural = from + hop;
      this.next += hop * this.rate;
    }
    return this.input.map((samples) => {
      const out = new Float32Array(hops.length * hop);
      hops.forEach(([previous, from], index) => {
        for (let i = 0; i < hop; i++) {
          out[index * hop + i] = samples[previous! + i]! * (1 - fade[i]!) + samples[from! + i]! * fade[i]!;
        }
      });
      return out;
    });
  }

  /** The start near `nominal` whose sound is most like the natural continuation. */
  private bestNear(nominal: number): number {
    const first = Math.max(0, nominal - this.search);
    const last = nominal + this.search;
    let best = nominal;
    let bestScore = -Infinity;
    const consider = (from: number, step: number) => {
      const score = this.likeness(from, step);
      if (score > bestScore) {
        bestScore = score;
        best = from;
      }
    };
    for (let from = first; from <= last; from += COARSE) consider(from, COARSE);
    const around = best;
    bestScore = -Infinity;
    for (let from = Math.max(first, around - COARSE); from <= Math.min(last, around + COARSE); from++)
      consider(from, 2);
    return best;
  }

  private likeness(from: number, step: number): number {
    const samples = this.input[0]!;
    let product = 0;
    let energy = 1e-9;
    for (let i = 0; i < this.hop; i += step) {
      const value = samples[from + i]!;
      product += value * samples[this.natural + i]!;
      energy += value * value;
    }
    return product / Math.sqrt(energy);
  }
}
