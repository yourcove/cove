import { afterEach, describe, expect, it, vi } from "vitest";
import {
  claimWallSession,
  dropWallSession,
  hasPendingWallSession,
  lastVrList,
  nextFilterChoice,
  listKey,
  offerWallSession,
  pageLabel,
  registerVrList,
  registerVrListChoice,
  vrListChoices,
  vrOnlyFilter,
  wallSort,
  withWallFilters,
  type VrListSource,
  type WallFilterChoice,
} from "../vr/vrListRegistry";
import {
  cardDetails,
  CARD_SIZES,
  gridFor,
  connectExistingControllers,
  placementFor,
  resolutionLabel,
  wallPageFor,
  withGrantedLayersOnly,
} from "../vr/VrWall";

const source: VrListSource = {
  label: "Videos",
  key: "videos",
  page: 2,
  perPage: 24,
  fetchPage: async () => ({ items: [], totalCount: 0, page: 1, perPage: 24 }),
};

describe("VR list registry", () => {
  it("remembers the list last shown and where it lives", () => {
    window.history.replaceState(null, "", "/videos?page=2");
    registerVrList(source);
    expect(lastVrList()).toEqual({ source, url: "/videos?page=2" });
  });

  it("hands a session only to the page it was left for, once", () => {
    const session = {};
    offerWallSession(session, "/tags/5");
    expect(hasPendingWallSession()).toBe(true);
    expect(claimWallSession("/videos")).toBeNull();
    expect(claimWallSession("/tags/5")).toBe(session);
    expect(claimWallSession("/tags/5")).toBeNull();
    expect(hasPendingWallSession()).toBe(false);
  });

  it("drops an unclaimed session and says whether it was still waiting", () => {
    const session = {};
    offerWallSession(session, "/videos");
    expect(dropWallSession({})).toBe(false);
    expect(dropWallSession(session)).toBe(true);
    expect(dropWallSession(session)).toBe(false);
  });

  it("keys a list by its path and filters, not its page", () => {
    window.history.replaceState(null, "", "/tags/5?page=3");
    const a = listKey({ page: 3, perPage: 24, sort: "date" }, { tagsCriterion: [5] });
    const b = listKey({ page: 4, perPage: 40, sort: "date" }, { tagsCriterion: [5] });
    const c = listKey({ page: 3, perPage: 24, sort: "rating" }, { tagsCriterion: [5] });
    expect(a).toBe(b);
    expect(a).not.toBe(c);
  });

  it("labels the wall after the page", () => {
    document.title = "Brunette | Cove";
    expect(pageLabel()).toBe("Brunette");
    document.title = "";
    expect(pageLabel("Videos")).toBe("Videos");
  });
});

describe("VR wall cards", () => {
  it("summarises a video like the list cards do", () => {
    const details = cardDetails({
      rating: 90,
      studioName: "SLR",
      date: "2024-05-01",
      primaryFileId: 7,
      files: [{ id: 7, basename: "a.mp4", duration: 754, width: 5400, height: 2700 } as never],
    });
    expect(details).toBe("★ 4.5  ·  SLR  ·  2024-05-01  ·  12:34  ·  5K");
  });

  it("starts on the wall page holding the browser page's first item", () => {
    expect(wallPageFor({ page: 1, perPage: 24 }, 18)).toBe(1);
    expect(wallPageFor({ page: 2, perPage: 24 }, 18)).toBe(2); // items 24.. sit on wall page 2 (18..35)
    expect(wallPageFor({ page: 3, perPage: 40 }, 18)).toBe(5); // items 80.. sit on wall page 5 (72..89)
    expect(wallPageFor({ page: 3, perPage: 40 }, 8)).toBe(11); // large cards: 8 a page
  });

  it("restricts to VR videos on top of whatever the list filters by", () => {
    expect(vrOnlyFilter({ tagsCriterion: { value: [1] } })).toEqual({
      tagsCriterion: { value: [1] },
      isVrCriterion: { value: true },
    });
  });

  it("offers what extensions add between VR only and everything", () => {
    const labels = () => vrListChoices().map(({ label }) => label);
    expect(labels()).toEqual(["VR only", "all videos"]);
    const criterion = { extensionId: "x", filterId: "f", modifier: "equals", value: true };
    const remove = registerVrListChoice({ id: "x.f", label: "Mine", criterion });
    expect(labels()).toEqual(["VR only", "Mine", "all videos"]);
    const own = { ...criterion, filterId: "g" };
    expect(vrListChoices()[1]!.narrow!({ a: 1, extensionCriteria: [own] })).toEqual({
      a: 1,
      extensionCriteria: [own, criterion],
    });
    remove();
    expect(labels()).toEqual(["VR only", "all videos"]);
  });

  it("steps a filter through its options and back to any, leaving the others", () => {
    let chosen: WallFilterChoice = { vrStereoModeCriterion: "topBottom" };
    const seen = [];
    for (let press = 0; press < 5; press++) {
      chosen = nextFilterChoice(chosen, "vrFieldOfViewCriterion");
      seen.push(chosen.vrFieldOfViewCriterion);
    }
    expect(seen).toEqual(["180", "190", "200", "360", undefined]);
    expect(chosen).toEqual({ vrStereoModeCriterion: "topBottom" });
  });

  it("adds the chosen filters to the list's own, and VR videos only when a layout is chosen", () => {
    expect(withWallFilters(null, {})).toBeNull();
    expect(withWallFilters(vrOnlyFilter, {})).toBe(vrOnlyFilter);
    const list = { tagsCriterion: { value: [1] }, isVrCriterion: { value: false } };
    expect(withWallFilters(null, { ratingCriterion: "4", playDurationCriterion: "no" })!(list)).toEqual({
      ...list,
      ratingCriterion: { value: 79, modifier: "GREATER_THAN" },
      playDurationCriterion: { value: 0, modifier: "EQUALS" },
    });
    expect(withWallFilters(null, { vrProjectionCriterion: "fisheye", vrFieldOfViewCriterion: "190" })!(list)).toEqual({
      ...list,
      isVrCriterion: { value: true },
      vrProjectionCriterion: { value: "fisheye", modifier: "EQUALS" },
      vrFieldOfViewCriterion: { value: 190, modifier: "EQUALS" },
    });
  });

  it("replaces the browser's whole sort, and seeds only the random one", () => {
    expect(wallSort(null, 7)).toBeNull();
    const browser = { sort: "title", sorts: [{ key: "title", direction: "asc" as const }], seed: 3, q: "beach" };
    expect({ ...browser, ...wallSort(0, 7) }).toEqual({ sort: "created_at", direction: "desc", q: "beach" });
    expect(wallSort(5, 7)).toMatchObject({ sort: "random", seed: 7 });
  });

  it("names resolutions by the larger side", () => {
    expect(resolutionLabel(7680, 3840)).toBe("8K");
    expect(resolutionLabel(1920, 1080)).toBe("1080p");
    expect(resolutionLabel(640, 480)).toBe("480p");
  });
});

describe("VR wall controllers", () => {
  it("reports the controllers a taken-over session already has, so three.js connects them", () => {
    const left = { handedness: "left" };
    const right = { handedness: "right" };
    const session = Object.assign(new EventTarget(), { inputSources: [left, right] });
    const reported: { added: unknown[]; removed: unknown[] }[] = [];
    session.addEventListener("inputsourceschange", (event) => reported.push(event as never));

    connectExistingControllers(session as never);

    expect(reported).toHaveLength(1);
    expect(reported[0]!.added).toEqual([left, right]);
    expect(reported[0]!.removed).toEqual([]);
  });

  it("stays quiet when the session has no controllers yet", () => {
    const session = Object.assign(new EventTarget(), { inputSources: [] });
    let reported = 0;
    session.addEventListener("inputsourceschange", () => reported++);

    connectExistingControllers(session as never);

    expect(reported).toBe(0);
  });
});

describe("VR wall layers", () => {
  afterEach(() => vi.unstubAllGlobals());

  // three.js decides with `"createProjectionLayer" in XRWebGLBinding.prototype` part-way through setSession.
  async function methodSeenBySetSession(enabledFeatures?: string[]) {
    class Binding {
      createProjectionLayer() {}
    }
    vi.stubGlobal("XRWebGLBinding", Binding);
    let seen: boolean | null = null;
    await withGrantedLayersOnly({ enabledFeatures }, async () => {
      await Promise.resolve();
      seen = "createProjectionLayer" in Binding.prototype;
    });
    expect("createProjectionLayer" in Binding.prototype).toBe(true);
    return seen;
  }

  it("hides projection layers from three.js when the session was not granted them", async () => {
    expect(await methodSeenBySetSession(["local"])).toBe(false);
    expect(await methodSeenBySetSession(undefined)).toBe(false);
  });

  it("leaves projection layers alone when the session was granted them", async () => {
    expect(await methodSeenBySetSession(["local", "layers"])).toBe(true);
  });
});

describe("VR wall grids", () => {
  const [, small, medium, large, largest] = CARD_SIZES.map((size) => size.width);

  it("wraps further around the viewer for bigger cards and longer pages, not smaller cards", () => {
    expect(gridFor(24, small, 2.6)).toEqual({ columns: 8, rows: 3, count: 24 });
    expect(gridFor(24, medium, 2.6)).toEqual({ columns: 8, rows: 3, count: 24 });
    expect(gridFor(24, large, 2.6)).toEqual({ columns: 8, rows: 3, count: 24 });
    expect(gridFor(60, small, 2.6)).toEqual({ columns: 15, rows: 4, count: 60 });
  });

  it("holds fewer cards rather than closing the circle", () => {
    const { columns, rows, count } = gridFor(60, largest, 2.6);
    expect(count).toBe(columns * rows);
    expect(count).toBeLessThan(60);
    expect((columns * (largest + 0.05)) / 2.6).toBeLessThan((240 * Math.PI) / 180);
  });
});

describe("VR wall placement", () => {
  /** A head at (1, 2, 3) looking up by `pitch` and turned left by `yaw`. */
  const head = (yaw: number, pitch: number) => {
    const [cy, sy, cp, sp] = [Math.cos(yaw), Math.sin(yaw), Math.cos(pitch), Math.sin(pitch)];
    return [cy, 0, -sy, 0, sy * sp, cp, cy * sp, 0, sy * cp, -sp, cy * cp, 0, 1, 2, 3, 1];
  };

  it("hangs upright in front of a seated viewer, whatever they glance at", () => {
    const placement = placementFor(head(0.7, -0.3), true);
    expect(placement.position).toEqual([1, 2, 3]);
    expect(placement.yaw).toBeCloseTo(0.7);
    expect(placement.pitch).toBe(0);
  });

  it("tilts for a viewer who lies back, but only when they ask for it", () => {
    expect(placementFor(head(-1, 0.9), true).pitch).toBeCloseTo(0.9);
    expect(placementFor(head(-1, 0.9), true).yaw).toBeCloseTo(-1);
    expect(placementFor(head(-1, 0.9), false).pitch).toBe(0);
  });
});
