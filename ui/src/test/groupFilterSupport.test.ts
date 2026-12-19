import { describe, expect, it } from "vitest";
import { canFilterByGroup } from "../utils/groupFilterSupport";

const ALL_HOSTS = [
  "video",
  "audio",
  "text",
  "image",
  "performer",
  "studio",
  "tag",
  "gallery",
  "group",
  "face",
  "segment",
];

describe("canFilterByGroup", () => {
  it("offers static groups everywhere", () => {
    for (const host of ["video", "audio", "text"] as const)
      expect(canFilterByGroup({ kind: "static", allowedHostTypes: ["video"] }, host)).toBe(true);
  });

  it("offers per-user built-in groups where they list the item type", () => {
    const saveForLater = { kind: "dynamic" as const, querySourceKey: "save-for-later", allowedHostTypes: ALL_HOSTS };
    const continueWatching = {
      kind: "dynamic" as const,
      querySourceKey: "continue-watching",
      allowedHostTypes: ["video", "audio", "segment"],
    };

    expect(canFilterByGroup(saveForLater, "text")).toBe(true);
    expect(canFilterByGroup(continueWatching, "video")).toBe(true);
    expect(canFilterByGroup(continueWatching, "audio")).toBe(true);
    expect(canFilterByGroup(continueWatching, "text")).toBe(false);
  });

  it("offers saved-filter groups only on video lists that they list videos for", () => {
    const videoFilter = { kind: "dynamic" as const, querySourceKey: "filter", allowedHostTypes: ["video", "audio"] };
    const imageFilter = { kind: "dynamic" as const, querySourceKey: "filter", allowedHostTypes: ["image"] };

    expect(canFilterByGroup(videoFilter, "video")).toBe(true);
    expect(canFilterByGroup(videoFilter, "audio")).toBe(false);
    expect(canFilterByGroup(imageFilter, "video")).toBe(false);
  });

  it("does not offer dynamic groups from an unknown source", () => {
    expect(canFilterByGroup({ kind: "dynamic", querySourceKey: "extension-source" }, "video")).toBe(false);
    expect(canFilterByGroup({ kind: "dynamic", querySourceKey: null }, "video")).toBe(false);
  });
});
