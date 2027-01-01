import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import {
  FIELDS_TO_BRING_IN,
  FIELDS_TO_BRING_IN_STORAGE_KEY,
  loadFieldsToBringIn,
  saveFieldsToBringIn,
  type FieldsToBringIn,
} from "../components/fieldsToBringIn";
import { loadIdentifyPreferences, saveIdentifyPreferences } from "../components/identifyPreferences";

const unticked = (fields: FieldsToBringIn) =>
  FIELDS_TO_BRING_IN.filter(({ key }) => !fields[key]).map(({ key }) => key as string);

describe("fields to bring in", () => {
  beforeEach(() => localStorage.clear());
  afterEach(() => vi.restoreAllMocks());

  it("starts with every field ticked", () => {
    expect(unticked(loadFieldsToBringIn())).toEqual([]);
  });

  it("starts from the Tagger's and Research's own settings, unticked where either left a field alone", () => {
    localStorage.setItem("cove-tagger-config", JSON.stringify({ setTags: false, setStudio: true }));
    localStorage.setItem(
      "cove.identify.preferences",
      JSON.stringify({ setCoverImage: false, fieldStrategies: { studio: "ignore", title: "overwrite" } }),
    );
    expect(unticked(loadFieldsToBringIn())).toEqual(["studio", "tags", "image"]);

    // Research rewrites its settings on the next run, without the choices that moved here.
    localStorage.setItem("cove.identify.preferences", JSON.stringify({ fieldStrategies: {} }));
    expect(unticked(loadFieldsToBringIn())).toEqual(["studio", "tags", "image"]);
  });

  it("reads Research's old settings before another tool saves over them", () => {
    localStorage.setItem("cove.identify.preferences", JSON.stringify({ setCoverImage: false }));
    // The performer and studio Taggers save the server order without opening the video Tagger or Research.
    saveIdentifyPreferences(loadIdentifyPreferences());
    expect(unticked(loadFieldsToBringIn())).toEqual(["image"]);
  });

  it("returns the same list until it changes, and ignores unreadable storage", () => {
    saveFieldsToBringIn({ ...loadFieldsToBringIn(), director: false });
    expect(loadFieldsToBringIn()).toBe(loadFieldsToBringIn());
    expect(unticked(loadFieldsToBringIn())).toEqual(["director"]);

    localStorage.setItem(FIELDS_TO_BRING_IN_STORAGE_KEY, "{not json");
    expect(unticked(loadFieldsToBringIn())).toEqual([]);
  });

  it("keeps a choice for the visit when it cannot be stored", () => {
    const fields = loadFieldsToBringIn();
    vi.spyOn(Storage.prototype, "setItem").mockImplementation(() => {
      throw new Error("full");
    });
    saveFieldsToBringIn({ ...fields, code: false });
    expect(unticked(loadFieldsToBringIn())).toEqual(["code"]);
  });
});
