import { describe, expect, it } from "vitest";
import { FollowingPlacement } from "../vr/immersiveVideo";
import { textAt, wrap } from "../vr/subtitles";

const cue = (startTime: number, endTime: number, text: string) =>
  ({ startTime, endTime, getCueAsHTML: () => ({ textContent: text }) }) as unknown as TextTrackCue;

/** A view turned `degrees` to the left at the room's origin. */
const facing = (degrees: number) => {
  const [c, s] = [Math.cos((degrees * Math.PI) / 180), Math.sin((degrees * Math.PI) / 180)];
  return { transform: { inverse: { matrix: new Float32Array([c, 0, s, 0, 0, 1, 0, 0, -s, 0, c, 0, 0, 0, 0, 1]) } } };
};

describe("VR subtitles", () => {
  it("finds what is said at a moment", () => {
    const cues = [cue(1, 3, "Hello"), cue(2, 4, " there "), cue(5, 6, "")];
    expect(textAt(cues, 0.5)).toBe("");
    expect(textAt(cues, 2.5)).toBe("Hello\nthere");
    expect(textAt(cues, 3)).toBe("there");
    expect(textAt(null, 1)).toBe("");
  });

  it("breaks long lines between words and keeps the breaks it has", () => {
    expect(wrap("one two three\nfour", 8, (line) => line.length)).toEqual(["one two", "three", "four"]);
  });

  it("stay put for a glance aside and come along when the viewer turns away", () => {
    const place = new FollowingPlacement();
    const start = [...place.follow(facing(0) as never, 0).center];
    expect([...place.follow(facing(10) as never, 100).center]).toEqual(start);
    for (let now = 200; now < 4000; now += 13) place.follow(facing(90) as never, now);
    const [x, , z] = place.follow(facing(90) as never, 4000).center;
    expect(Math.abs(x!)).toBeGreaterThan(1.4);
    expect(Math.abs(z!)).toBeLessThan(0.1);
  });
});
