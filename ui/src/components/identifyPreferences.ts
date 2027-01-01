import { loadFieldsToBringIn } from "./fieldsToBringIn";
import { PERFORMER_GENDER_OPTIONS, normalizeGenderKey } from "../utils/performerGenders";

// The Research dialog's last-used sources and options, kept per browser so it reopens the way it was last
// run instead of with every source switched on (#703).

export const IDENTIFY_PREFERENCES_STORAGE_KEY = "cove.identify.preferences";

export interface IdentifySource {
  // Stable across restarts and reordering: a metadata server's endpoint or a scraper's id, never a list index.
  id: string;
  name: string;
  type: "metadata-server" | "scraper";
  enabled: boolean;
}

export type FieldStrategy = "ignore" | "merge" | "overwrite";

const FIELD_STRATEGIES: readonly FieldStrategy[] = ["ignore", "merge", "overwrite"];

export interface IdentifyPreferences {
  // In the user's order. Sources missing from this list were added after the last run.
  sources: { id: string; enabled: boolean }[];
  skipSingleNamePerformers: boolean;
  // Unset opens the dialog on the choice that applies nothing, so a run cannot write to the library unasked.
  applyByDefault?: boolean;
  // Percent. Unset until the user changes it, so the configured default applies until then.
  minConfidence?: number;
  // Unset until a run has been made, so the server's Research Defaults apply until then.
  markOrganized?: boolean;
  createTags?: boolean;
  createPerformers?: boolean;
  createStudios?: boolean;
  // What a run does to a value the video has. Which fields it touches at all is in `fieldsToBringIn`.
  fieldStrategies: Record<string, FieldStrategy>;
  performerGenders: string[];
}

export const DEFAULT_IDENTIFY_PREFERENCES: IdentifyPreferences = {
  sources: [],
  skipSingleNamePerformers: true,
  fieldStrategies: {},
  performerGenders: [...PERFORMER_GENDER_OPTIONS],
};

const bool = (value: unknown, fallback: boolean) => (typeof value === "boolean" ? value : fallback);
const optionalBool = (value: unknown) => (typeof value === "boolean" ? value : undefined);
const optionalPercent = (value: unknown) =>
  typeof value === "number" && Number.isFinite(value) && value >= 0 && value <= 100 ? value : undefined;

/**
 * Restores the last-used choices, keeping only well-formed values. A stored value can outlive the build
 * that wrote it, so anything unrecognised falls back to the default rather than reaching the request.
 */
export function loadIdentifyPreferences(): IdentifyPreferences {
  try {
    const stored = JSON.parse(localStorage.getItem(IDENTIFY_PREFERENCES_STORAGE_KEY) ?? "null") as Record<
      string,
      unknown
    > | null;
    if (!stored || typeof stored !== "object") return DEFAULT_IDENTIFY_PREFERENCES;

    const sources = Array.isArray(stored.sources)
      ? stored.sources.flatMap((source: unknown) => {
          const entry = source as { id?: unknown; enabled?: unknown } | null;
          return entry && typeof entry.id === "string" && typeof entry.enabled === "boolean"
            ? [{ id: entry.id, enabled: entry.enabled }]
            : [];
        })
      : [];

    const fieldStrategies: Record<string, FieldStrategy> = {};
    if (stored.fieldStrategies && typeof stored.fieldStrategies === "object") {
      for (const [key, value] of Object.entries(stored.fieldStrategies)) {
        if (FIELD_STRATEGIES.includes(value as FieldStrategy)) fieldStrategies[key] = value as FieldStrategy;
      }
    }

    const knownGenderKeys = new Set(PERFORMER_GENDER_OPTIONS.map(normalizeGenderKey));
    const performerGenders = Array.isArray(stored.performerGenders)
      ? stored.performerGenders.filter(
          (gender: unknown): gender is string =>
            typeof gender === "string" && knownGenderKeys.has(normalizeGenderKey(gender)),
        )
      : DEFAULT_IDENTIFY_PREFERENCES.performerGenders;

    return {
      sources,
      // Earlier versions saved false here before any run. Only a run saves createTags.
      markOrganized: stored.createTags === undefined ? undefined : optionalBool(stored.markOrganized),
      skipSingleNamePerformers: bool(
        stored.skipSingleNamePerformers,
        DEFAULT_IDENTIFY_PREFERENCES.skipSingleNamePerformers,
      ),
      applyByDefault: optionalBool(stored.applyByDefault),
      minConfidence: optionalPercent(stored.minConfidence),
      createTags: optionalBool(stored.createTags),
      createPerformers: optionalBool(stored.createPerformers),
      createStudios: optionalBool(stored.createStudios),
      fieldStrategies,
      performerGenders,
    };
  } catch {
    return DEFAULT_IDENTIFY_PREFERENCES;
  }
}

export function saveIdentifyPreferences(preferences: IdentifyPreferences) {
  // The shared list of fields is read once from the settings this replaces, so it is stored first.
  loadFieldsToBringIn();
  try {
    localStorage.setItem(IDENTIFY_PREFERENCES_STORAGE_KEY, JSON.stringify(preferences));
  } catch {
    // Remembering the choices is a convenience only.
  }
}

/**
 * Lays the saved order and on/off state over the sources available now. Saved sources that no longer
 * exist are dropped; sources the user has never seen are appended switched off, because the issue asks for
 * sources to be opt-in, and a run should not start using a newly added scraper unasked.
 */
export function applySavedSources(
  available: IdentifySource[],
  saved: IdentifyPreferences["sources"],
): IdentifySource[] {
  const byId = new Map(available.map((source) => [source.id, source]));
  const ordered: IdentifySource[] = [];
  for (const entry of saved) {
    const source = byId.get(entry.id);
    if (!source) continue;
    ordered.push({ ...source, enabled: entry.enabled });
    byId.delete(entry.id);
  }
  for (const source of byId.values()) ordered.push({ ...source, enabled: false });
  return ordered;
}

/**
 * The sources to remember: the shown ones in their current order and state, then any saved ones not shown
 * right now (a scraper that failed to load), which keep their state for next time.
 */
export function rememberedSources(
  shown: IdentifySource[],
  saved: IdentifyPreferences["sources"],
): IdentifyPreferences["sources"] {
  const shownIds = new Set(shown.map((source) => source.id));
  return [
    ...shown.map((source) => ({ id: source.id, enabled: source.enabled })),
    ...saved.filter((source) => !shownIds.has(source.id)),
  ];
}

const METADATA_SERVER_SOURCE_PREFIX = "metadata-server:";

/**
 * The metadata servers as the Tagger offers them: in the remembered order with their remembered on/off
 * state. A server never seen before is on, because the Tagger has always searched the configured servers.
 */
export function metadataServerSources(
  servers: { endpoint: string; name?: string | null }[],
  saved: IdentifyPreferences["sources"],
): IdentifySource[] {
  const known = new Set(saved.map((source) => source.id));
  const available = servers
    .filter((server) => server.endpoint)
    .map((server) => ({
      id: `${METADATA_SERVER_SOURCE_PREFIX}${server.endpoint}`,
      name: server.name || server.endpoint,
      type: "metadata-server" as const,
      enabled: true,
    }));
  return applySavedSources(available, saved).map((source) =>
    known.has(source.id) ? source : { ...source, enabled: true },
  );
}

export const metadataServerSourceEndpoint = (source: IdentifySource) =>
  source.id.slice(METADATA_SERVER_SOURCE_PREFIX.length);

/**
 * Remembers a new order and state for some of the sources without moving the others: each remembered
 * slot that held one of them takes the next of them in the new order.
 */
export function mergeSourceOrder(
  saved: IdentifyPreferences["sources"],
  changed: IdentifySource[],
): IdentifyPreferences["sources"] {
  const changedIds = new Set(changed.map((source) => source.id));
  const queue = changed.map((source) => ({ id: source.id, enabled: source.enabled }));
  const merged = saved.map((entry) => (changedIds.has(entry.id) ? queue.shift()! : entry));
  return [...merged, ...queue];
}
