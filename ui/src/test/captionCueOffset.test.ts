import { describe, expect, it } from "vitest";
import { shiftTextTrackCues, type CueOriginalTimes } from "../utils/captionCueOffset";

function fakeTrack(times: [number, number][]) {
  const cues = times.map(([startTime, endTime]) => ({ startTime, endTime }));
  return { track: { cues } as unknown as TextTrack, cues };
}

describe("shiftTextTrackCues", () => {
  it("shifts cues from file time to media time of a transcode started at the offset", () => {
    const originals: CueOriginalTimes = new WeakMap();
    const { track, cues } = fakeTrack([
      [12, 15],
      [40, 42.5],
    ]);

    shiftTextTrackCues(track, 10, originals);

    expect(cues).toEqual([
      { startTime: 2, endTime: 5 },
      { startTime: 30, endTime: 32.5 },
    ]);
  });

  it("applies a later offset to the original times instead of compounding", () => {
    const originals: CueOriginalTimes = new WeakMap();
    const { track, cues } = fakeTrack([[40, 42]]);

    shiftTextTrackCues(track, 10, originals);
    shiftTextTrackCues(track, 30, originals);
    expect(cues).toEqual([{ startTime: 10, endTime: 12 }]);

    // Direct playback (offset 0) restores the file's own times.
    shiftTextTrackCues(track, 0, originals);
    expect(cues).toEqual([{ startTime: 40, endTime: 42 }]);
  });

  it("shifts every cue even though the live cue list reorders as cue times change", () => {
    // A browser's TextTrackCueList stays sorted by start time, so shifting one cue can move it.
    const list: { startTime: number; endTime: number }[] = [];
    const sort = () => list.sort((a, b) => a.startTime - b.startTime);
    const cue = (startTime: number, endTime: number) => {
      let start = startTime;
      const c = {
        get startTime() {
          return start;
        },
        set startTime(value: number) {
          start = value;
          sort();
        },
        endTime,
      };
      list.push(c);
      return c;
    };
    const first = cue(25, 28);
    const second = cue(50, 53);
    const track = { cues: list } as unknown as TextTrack;
    const originals: CueOriginalTimes = new WeakMap();
    shiftTextTrackCues(track, 30, originals);
    expect([first.startTime, second.startTime]).toEqual([-5, 20]);

    // Back to offset 0, the first cue moves to 25, past the second's not-yet-shifted 20.
    shiftTextTrackCues(track, 0, originals);

    expect([first.startTime, first.endTime, second.startTime, second.endTime]).toEqual([25, 28, 50, 53]);
  });

  it("leaves a track whose cues have not loaded yet alone", () => {
    expect(() => shiftTextTrackCues({ cues: null } as unknown as TextTrack, 10, new WeakMap())).not.toThrow();
  });
});
