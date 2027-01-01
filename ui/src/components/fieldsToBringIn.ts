import { useSyncExternalStore } from "react";

// Which fields the Tagger and Research take from a source unless the person decides otherwise for one
// match or one run. One list for both, kept per browser.

export const FIELDS_TO_BRING_IN = [
  { key: "title", label: "Title" },
  { key: "code", label: "Code" },
  { key: "details", label: "Details" },
  { key: "director", label: "Director" },
  { key: "date", label: "Date" },
  { key: "productionDate", label: "Production Date" },
  { key: "studio", label: "Studio" },
  { key: "performers", label: "Performers" },
  { key: "tags", label: "Tags" },
  { key: "urls", label: "URLs" },
  { key: "image", label: "Cover" },
] as const;

export type FieldToBringIn = (typeof FIELDS_TO_BRING_IN)[number]["key"];
export type FieldsToBringIn = Readonly<Record<FieldToBringIn, boolean>>;

export const FIELDS_TO_BRING_IN_STORAGE_KEY = "cove.fields-to-bring-in";
// Where the two tools kept their own choices before they shared this list.
const LEGACY_TAGGER_KEY = "cove-tagger-config";
const LEGACY_RESEARCH_KEY = "cove.identify.preferences";

const read = (key: string) => {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
};

const parse = (json: string | null): Record<string, unknown> => {
  try {
    const value: unknown = JSON.parse(json ?? "null");
    return value && typeof value === "object" ? (value as Record<string, unknown>) : {};
  } catch {
    return {};
  }
};

const build = (included: (key: FieldToBringIn) => boolean) =>
  Object.fromEntries(FIELDS_TO_BRING_IN.map(({ key }) => [key, included(key)])) as FieldsToBringIn;

/** A field that either tool was told to leave alone starts unticked, so neither begins to write it unasked. */
function fromSeparateSettings(taggerJson: string | null, researchJson: string | null) {
  const tagger = parse(taggerJson);
  const research = parse(researchJson);
  const strategies = (research.fieldStrategies ?? {}) as Record<string, unknown>;
  const taggerOff: Partial<Record<FieldToBringIn, unknown>> = {
    studio: tagger.setStudio,
    performers: tagger.setPerformers,
    tags: tagger.setTags,
    image: tagger.setCoverImage,
  };
  return build(
    (key) =>
      taggerOff[key] !== false &&
      strategies[key] !== "ignore" &&
      !(key === "image" && research.setCoverImage === false),
  );
}

const listeners = new Set<() => void>();
let cached: { from: string; fields: FieldsToBringIn } | undefined;

/** Returns the same object until the stored choice changes. */
export function loadFieldsToBringIn(): FieldsToBringIn {
  const saved = read(FIELDS_TO_BRING_IN_STORAGE_KEY);
  const legacy = saved == null ? [read(LEGACY_TAGGER_KEY), read(LEGACY_RESEARCH_KEY)] : [null, null];
  const from = JSON.stringify([saved, ...legacy]);
  if (cached?.from === from) return cached.fields;
  if (saved != null) {
    const stored = parse(saved);
    cached = { from, fields: build((key) => stored[key] !== false) };
    return cached.fields;
  }
  const fields = fromSeparateSettings(legacy[0], legacy[1]);
  cached = { from, fields };
  // Stored at once: the next Research run rewrites the settings that this was read from.
  if (legacy.some((json) => json != null)) store(fields);
  return fields;
}

function store(fields: FieldsToBringIn) {
  try {
    localStorage.setItem(FIELDS_TO_BRING_IN_STORAGE_KEY, JSON.stringify(fields));
  } catch {
    // Without storage the choice still holds until the page is reloaded.
  }
  const saved = read(FIELDS_TO_BRING_IN_STORAGE_KEY);
  const legacy = saved == null ? [read(LEGACY_TAGGER_KEY), read(LEGACY_RESEARCH_KEY)] : [null, null];
  cached = { from: JSON.stringify([saved, ...legacy]), fields };
}

export function saveFieldsToBringIn(fields: FieldsToBringIn) {
  store(fields);
  for (const listener of listeners) listener();
}

function subscribe(listener: () => void) {
  listeners.add(listener);
  window.addEventListener("storage", listener);
  return () => {
    listeners.delete(listener);
    window.removeEventListener("storage", listener);
  };
}

export const useFieldsToBringIn = () => useSyncExternalStore(subscribe, loadFieldsToBringIn);

export const sameFieldsToBringIn = (left: FieldsToBringIn, right: FieldsToBringIn) =>
  FIELDS_TO_BRING_IN.every(({ key }) => left[key] === right[key]);
