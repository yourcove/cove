import { afterEach, describe, expect, it, vi } from "vitest";
import { DepthTrack, depthTrackUrl, openDepthTrack } from "../vr/depthTrack";
import { DepthEase } from "../vr/immersiveVideo";

const FPS = 30;

/** A track of `count` frames, whose pictures are their numbers. */
function track(count = 3000) {
  const starts: number[] = [];
  let open = 0;
  const sink = {
    async *samples(from = 0) {
      starts.push(from);
      for (let n = Math.max(0, Math.floor(from * FPS + 0.01)); n < count; n++) {
        open++;
        yield { timestamp: n / FPS, toVideoFrame: () => ({ n, close() {} }), close: () => open-- };
      }
    },
  };
  return { sink, starts, close: vi.fn(), open: () => open };
}

async function ready(source: ReturnType<typeof track>) {
  const shown: number[] = [];
  const depth = new DepthTrack(
    () => ["/track"],
    (picture) => shown.push((picture as unknown as { n: number }).n),
    async () => source as never,
  );
  depth.look();
  await settle();
  return { depth, shown };
}

const settle = () => new Promise((resolve) => setTimeout(resolve, 0));

describe("a flat video's depth", () => {
  afterEach(() => {
    vi.unstubAllGlobals();
    vi.restoreAllMocks();
  });

  it("shows every picture with its own depth", async () => {
    const source = track();
    const { depth, shown } = await ready(source);
    depth.follow(0, 0);
    await settle();
    for (let n = 0; n < 90; n++) {
      // The video's own times are rounded differently.
      expect(depth.follow(n / FPS - 0.0005, n / FPS)).toBe(true);
      expect(shown.at(-1)).toBe(n);
      await settle();
    }
    expect(source.starts).toEqual([0]);
    depth.dispose();
    await settle();
    expect(source.open()).toBe(0);
    expect(source.close).toHaveBeenCalledOnce();
  });

  it("has no depth for a picture until that of the place sought is there", async () => {
    const source = track();
    const { depth, shown } = await ready(source);
    depth.follow(1, 1);
    await settle();
    expect(depth.follow(1, 1)).toBe(true);
    // The picture stays unknown while the video seeks; its depth is fetched meanwhile.
    expect(depth.follow(null, 60)).toBe(false);
    await settle();
    expect(depth.follow(null, 60)).toBe(false);
    expect(depth.follow(60, 60)).toBe(true);
    expect(shown.at(-1)).toBe(60 * FPS);
    expect(depth.follow(10, 10)).toBe(false);
    await settle();
    expect(depth.follow(10, 10)).toBe(true);
    expect(shown.at(-1)).toBe(10 * FPS);
    expect(source.starts).toEqual([1, 60, 10]);
    depth.dispose();
  });

  it("keeps up at double speed and stops at the end without reading again", async () => {
    const source = track(60);
    const { depth, shown } = await ready(source);
    depth.follow(0, 0);
    await settle();
    for (let n = 0; n < 60; n += 2) {
      expect(depth.follow(n / FPS, n / FPS)).toBe(true);
      await settle();
    }
    expect(depth.follow(59 / FPS, 2)).toBe(true);
    expect(shown.at(-1)).toBe(59);
    expect(depth.follow(9, 9)).toBe(false);
    expect(source.starts).toEqual([0]);
    depth.dispose();
  });

  it("says when there is no track, and when it cannot be read, and looks again when asked", async () => {
    vi.spyOn(console, "error").mockImplementation(() => {});
    const answers = [404, 404, 500, 404, 404];
    const fetched = vi.fn(async (_url: string, _init: RequestInit) => new Response(null, { status: answers.shift() }));
    vi.stubGlobal("fetch", fetched);
    expect(await openDepthTrack(["/a", "/b"])).toBeNull();
    expect(fetched.mock.calls.map(([url]) => url)).toEqual(["/a", "/b"]);

    const depth = new DepthTrack(
      () => ["/a", "/b"],
      () => {},
    );
    depth.look();
    expect(depth.status).toBe("loading");
    await settle();
    expect(depth.status).toBe("failed");
    depth.retry();
    depth.look();
    await settle();
    expect(depth.status).toBeNull();
  });

  it("asks the extension that declared a track for the file being played", () => {
    const feature = { key: "video.depthTrack", extensionId: "x", options: { url: "/api/ext/x/{entityId}/track" } };
    expect(depthTrackUrl(feature, 5)).toBe("/api/ext/x/5/track");
    expect(depthTrackUrl(feature, 5, 8)).toBe("/api/ext/x/5/track?fileId=8");
    expect(depthTrackUrl({ ...feature, key: "other" }, 5)).toBeNull();
  });

  it("brings depth in gently and drops it at once when it is another picture's", () => {
    const ease = new DepthEase();
    expect(ease.advance(0.015, null, 0)).toEqual({ shift: 0, relief: 0 });
    const early = ease.advance(0.015, true, 30);
    expect(early.shift).toBeGreaterThan(0);
    expect(early.shift).toBeLessThan(0.002);
    for (let now = 60; now < 4000; now += 30) ease.advance(0.015, true, now);
    expect(ease.advance(0.015, true, 4000)).toEqual({ shift: 0.015, relief: 1 });
    // The screen stays where it is through a seek.
    expect(ease.advance(0.015, false, 4010)).toEqual({ shift: 0.015, relief: 0 });
  });
});
