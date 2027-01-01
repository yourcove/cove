import { CliError } from "./errors";
import { resolveResultWindow } from "./pagination";
import type { ResultWindowOptions } from "./pagination";
import { isServerAbsolutePath } from "./uploads";
import type { CoveClient } from "./client";
import type { DuplicateGroup, DuplicateKeeperRule, DuplicateSearch, DuplicateSearchListItem, Video } from "./types";

export const DUPLICATE_MATCH_TYPES = ["fingerprint", "phash", "title", "remoteId", "files"] as const;
export const DUPLICATE_GROUP_STATUSES = ["unresolved", "queued", "resolved", "ignored", "failed", "all"] as const;
export const DUPLICATE_GROUP_SORTS = ["position", "reclaimable", "largest", "members", "recent"] as const;

export type DuplicateMatchType = typeof DUPLICATE_MATCH_TYPES[number];
export type DuplicateGroupStatus = typeof DUPLICATE_GROUP_STATUSES[number];
export type DuplicateGroupSort = typeof DUPLICATE_GROUP_SORTS[number];

/** Mirrors DuplicateKeeperRules.KnownTypes in src/Cove.Api/Services/DuplicateKeeperRules.cs, with the web UI's labels. */
export const KEEPER_RULES: Record<string, { label: string; value?: string }> = {
  resolution: { label: "Highest resolution" },
  duration: { label: "Longest duration" },
  bitrate: { label: "Highest bitrate" },
  framerate: { label: "Highest frame rate" },
  codec: { label: "Preferred codec", value: "<codec,...>" },
  "size-largest": { label: "Largest file" },
  "size-smallest": { label: "Smallest file" },
  metadata: { label: "Most metadata" },
  engagement: { label: "Most watched" },
  organized: { label: "Organized first" },
  path: { label: "Preferred folder", value: "<path-text>" },
  "date-oldest": { label: "Added first" },
  "date-newest": { label: "Added most recently" },
};
export const KEEPER_RULE_COMPLETIONS = Object.entries(KEEPER_RULES).map(([type, rule]) => rule.value ? `${type}:` : type);
const KEEPER_RULE_FORMS = Object.entries(KEEPER_RULES).map(([type, rule]) => rule.value ? `${type}:${rule.value}` : type).join(", ");

// Cove silently drops whatever exceeds these limits, so the CLI rejects it instead.
const MAXIMUM_RULES = 16;
const MAXIMUM_RULE_VALUES = 32;
export const MAXIMUM_GROUPS_PER_REQUEST = 50;
/** Cove scores every group before it answers, which takes longer than an ordinary request on a large search. */
const AUTO_SELECT_TIMEOUT_MS = 10 * 60_000;

export function invalid(message: string): CliError {
  return new CliError("INVALID_ARGUMENT", message);
}

/**
 * Parses repeated `--keeper-rule` values in the order given. Codecs are comma-separated. A path
 * may contain a comma, so each one has its own option, and consecutive `path:` options become one
 * rule with ordered preferences.
 */
export function parseKeeperRules(values: readonly string[]): DuplicateKeeperRule[] {
  const rules: DuplicateKeeperRule[] = [];
  for (const value of values) {
    const separator = value.indexOf(":");
    const type = (separator < 0 ? value : value.slice(0, separator)).trim().toLowerCase();
    const argument = separator < 0 ? undefined : value.slice(separator + 1).trim();
    const definition = Object.hasOwn(KEEPER_RULES, type) ? KEEPER_RULES[type]! : undefined;
    if (!definition) throw invalid(`Unknown keeper rule “${value}”. Valid rules: ${KEEPER_RULE_FORMS}.`);
    if (!definition.value) {
      if (argument !== undefined) throw invalid(`The keeper rule “${type}” does not take a value.`);
      rules.push({ type });
      continue;
    }
    if (!argument) throw invalid(`The keeper rule “${type}” needs a value: ${type}:${definition.value}.`);
    if (type === "codec") {
      const codecs = argument.split(",").map(codec => codec.trim());
      if (codecs.some(codec => !codec)) throw invalid("The keeper rule “codec” has an empty entry. Separate codecs with single commas, such as codec:av1,hevc.");
      rules.push({ type, values: codecs });
      continue;
    }
    const previous = rules.at(-1);
    if (previous?.type === "path") previous.values!.push(argument);
    else rules.push({ type, values: [argument] });
  }
  if (rules.length > MAXIMUM_RULES) throw invalid(`Give at most ${MAXIMUM_RULES} keeper rules.`);
  for (const [index, rule] of rules.entries()) {
    if ((rule.values?.length ?? 0) > MAXIMUM_RULE_VALUES) throw invalid(`The keeper rule “${rule.type}” accepts at most ${MAXIMUM_RULE_VALUES} values.`);
    if (rules.findIndex(other => other.type === rule.type) !== index) {
      throw invalid(rule.type === "path"
        ? "Give all path: keeper rules one after another. They form one rule, and Cove tries them in that order."
        : `The keeper rule “${rule.type}” may only be used once.`);
    }
  }
  return rules;
}

export function numberInRange(option: string, maximum: number, integer = false): (value: string) => number {
  return value => {
    const parsed = Number(value);
    if (!(integer ? /^\d+$/ : /^\d+(\.\d+)?$/).test(value) || parsed > maximum) {
      throw invalid(`${option} must be a ${integer ? "whole number" : "number"} from 0 to ${maximum}.`);
    }
    return parsed;
  };
}

/** A search ID is a GUID; checking it here keeps a typo from reading as a missing search. */
export function duplicateSearchId(value: string): string {
  const id = value.trim().toLowerCase();
  if (!/^[0-9a-f]{8}(-[0-9a-f]{4}){3}-[0-9a-f]{12}$/.test(id)) {
    throw invalid(`“${value}” is not a duplicate search ID. Run \`cove-cli duplicates list\` to see the IDs.`);
  }
  return id;
}

export interface DuplicateSearchOptions {
  matchType: DuplicateMatchType;
  distance?: number;
  durationDiff?: number;
  include: string[];
  exclude: string[];
  minDuration?: number;
  keeperRule: string[];
}

function scopePaths(option: string, paths: string[]): string[] {
  for (const path of paths) {
    if (!isServerAbsolutePath(path)) throw invalid(`${option} “${path}” is not an absolute path. Give the path as the Cove server sees it.`);
    // Cove trims trailing slashes and then ignores an empty path, which would search the whole library.
    if (!path.trim().replace(/[\\/]+$/, "")) throw invalid(`${option} cannot be the root folder. Omit it to search the whole library.`);
  }
  return paths;
}

export function duplicateSearchBody(options: DuplicateSearchOptions): Record<string, unknown> {
  if (options.matchType !== "phash") {
    if (options.distance !== undefined) throw invalid("--distance applies only to --match-type phash.");
    if (options.durationDiff !== undefined) throw invalid("--duration-diff applies only to --match-type phash.");
  }
  const includePaths = scopePaths("--include", options.include);
  const excludePaths = scopePaths("--exclude", options.exclude);
  const keeperRules = parseKeeperRules(options.keeperRule);
  return {
    matchType: options.matchType,
    ...(options.distance === undefined ? {} : { distance: options.distance }),
    ...(options.durationDiff === undefined ? {} : { durationDiff: options.durationDiff }),
    ...(includePaths.length ? { includePaths } : {}),
    ...(excludePaths.length ? { excludePaths } : {}),
    ...(options.minDuration === undefined ? {} : { minimumDuration: options.minDuration }),
    ...(keeperRules.length ? { keeperRules } : {}),
  };
}

export function record(value: unknown): Record<string, unknown> | undefined {
  return value && typeof value === "object" && !Array.isArray(value) ? value as Record<string, unknown> : undefined;
}

/**
 * Replaces Cove's empty 403 and its generic 404 with what they mean for a duplicate search. An
 * answer that carries its own reason, or that a proxy sent, passes through.
 */
export async function explained<T>(request: Promise<T>, messages: { forbidden?: string; missing?: string }): Promise<T> {
  try {
    return await request;
  } catch (error) {
    if (!(error instanceof CliError)) throw error;
    if (error.code === "HTTP_403" && error.details === undefined && messages.forbidden) {
      throw new CliError("FORBIDDEN", messages.forbidden, { status: 403 });
    }
    if (error.code === "HTTP_404" && messages.missing) {
      throw new CliError("DUPLICATE_SEARCH_NOT_FOUND", messages.missing, { status: 404 });
    }
    throw error;
  }
}

function searchMissing(id: string): string {
  return `No duplicate search ${id} is available to you. The ID may be wrong, the search may have expired (Cove keeps a search for 7 days), or it belongs to another user.`;
}

export function searchNotChangeable(id: string, groupId?: number): string {
  return `${groupId === undefined ? `Duplicate search ${id}` : `Group ${groupId} of duplicate search ${id}`} was not found or cannot be changed by you. An ID may be wrong, the search may have expired, or it belongs to another user. Only the user who started a search can change it.`;
}

const PATHS_FORBIDDEN = "Not permitted (missing: files.read). Folder limits and path: keeper rules need permission to read file paths.";

function hasPathRule(rules: DuplicateKeeperRule[]): boolean {
  return rules.some(rule => rule.type === "path");
}

export async function startDuplicateSearch(client: CoveClient, body: Record<string, unknown>): Promise<{ searchId: string; jobId: string; candidateCount: number }> {
  const usesPaths = body.includePaths !== undefined || body.excludePaths !== undefined || hasPathRule((body.keeperRules ?? []) as DuplicateKeeperRule[]);
  const started = record(await explained(client.post<unknown>("videos/duplicate-searches", body), usesPaths ? { forbidden: PATHS_FORBIDDEN } : {}));
  if (typeof started?.searchId !== "string" || typeof started.jobId !== "string") throw new CliError("INVALID_RESPONSE", "Cove returned an invalid duplicate search response.");
  return started as { searchId: string; jobId: string; candidateCount: number };
}

function isDuplicateSearch(value: unknown): value is DuplicateSearch {
  const search = record(value);
  return typeof search?.id === "string" && typeof search.matchType === "string" && typeof search.status === "string" && Array.isArray(search.keeperRules) && !!record(search.counts);
}

export async function getDuplicateSearch(client: CoveClient, id: string): Promise<DuplicateSearch> {
  const search = await explained(client.get<unknown>(`videos/duplicate-searches/${id}`), { missing: searchMissing(id) });
  if (!isDuplicateSearch(search)) throw new CliError("INVALID_RESPONSE", "Cove returned an invalid duplicate search.");
  return search;
}

/** Until a search completes its groups are missing or partial, which would read as "no duplicates". */
export async function getCompletedDuplicateSearch(client: CoveClient, id: string): Promise<DuplicateSearch> {
  const search = await getDuplicateSearch(client, id);
  if (search.status === "completed") return search;
  const running = search.status === "pending" || search.status === "running";
  throw new CliError("DUPLICATE_SEARCH_NOT_COMPLETED", running
    ? `Duplicate search ${id} is still ${search.status}, so its groups are not ready. Run \`cove-cli duplicates show ${id}\` to check it.`
    : `Duplicate search ${id} did not complete (${search.status}), so its groups are not reliable. Start a new search.`, { details: { searchId: id, status: search.status } });
}

/**
 * Polls the search rather than its job, so waiting needs no permission to read jobs. The search
 * continues on the server when polling fails, so the error carries its ID.
 */
export async function waitForDuplicateSearch(client: CoveClient, id: string, intervalMs: number): Promise<DuplicateSearch> {
  for (;;) {
    let search: DuplicateSearch;
    try {
      search = await getDuplicateSearch(client, id);
    } catch (error) {
      if (!(error instanceof CliError)) throw error;
      throw new CliError(error.code, `${error.message} Stopped waiting for duplicate search ${id}; it may still be running.`, { status: error.status, details: { searchId: id } });
    }
    if (search.status !== "pending" && search.status !== "running") return search;
    await new Promise(resolve => setTimeout(resolve, intervalMs));
  }
}

export async function listDuplicateSearches(client: CoveClient, limit: number): Promise<DuplicateSearchListItem[]> {
  const searches = await client.get<unknown>(`videos/duplicate-searches?limit=${limit}`);
  if (!Array.isArray(searches) || !searches.every(item => typeof record(item)?.id === "string" && typeof record(item)?.matchType === "string")) {
    throw new CliError("INVALID_RESPONSE", "Cove returned an invalid duplicate search list.");
  }
  return searches as DuplicateSearchListItem[];
}

export async function deleteDuplicateSearch(client: CoveClient, id: string): Promise<void> {
  try {
    await explained(client.delete(`videos/duplicate-searches/${id}`), { missing: searchNotChangeable(id) });
  } catch (error) {
    if (!(error instanceof CliError) || error.status !== 409) throw error;
    const search = await getDuplicateSearch(client, id).catch(() => undefined);
    if (search?.jobId && (search.status === "pending" || search.status === "running")) {
      throw new CliError("DUPLICATE_SEARCH_RUNNING", `Duplicate search ${id} is still running. Cancel it first with \`cove-cli jobs cancel ${search.jobId} --yes\`.`, { status: 409, details: { searchId: id, jobId: search.jobId } });
    }
    throw error;
  }
}

function isDuplicateGroup(value: unknown): value is DuplicateGroup {
  const group = record(value);
  return typeof group?.id === "number" && typeof group.status === "string"
    && Array.isArray(group.videos) && group.videos.every(video => typeof record(video)?.id === "number" && Array.isArray(record(video)?.files))
    && Array.isArray(group.keepVideoIds) && Array.isArray(group.fileIds) && Array.isArray(group.keepFileIds);
}

export async function groupPage(client: CoveClient, searchId: string, query: URLSearchParams): Promise<{ items: DuplicateGroup[]; totalCount: number }> {
  const result = record(await explained(client.get<unknown>(`videos/duplicate-searches/${searchId}/groups?${query}`), { missing: searchMissing(searchId) }));
  if (!Array.isArray(result?.items) || !result.items.every(isDuplicateGroup) || typeof result.totalCount !== "number") {
    throw new CliError("INVALID_RESPONSE", "Cove returned an invalid duplicate group list.");
  }
  return { items: result.items, totalCount: result.totalCount };
}

export interface DuplicateGroupQuery extends ResultWindowOptions {
  status?: DuplicateGroupStatus;
  sortBy?: DuplicateGroupSort;
  query?: string;
  group: number[];
}

export async function listDuplicateGroups(client: CoveClient, searchId: string, options: DuplicateGroupQuery): Promise<{ search: DuplicateSearch; items: DuplicateGroup[]; totalCount: number }> {
  const ids = [...new Set(options.group)];
  // Cove ignores the status when group IDs are given, and reads only the first 50 IDs.
  if (ids.length && options.status !== undefined) throw invalid("--group cannot be combined with --status. Groups chosen by ID are returned in any status.");
  if (ids.length > MAXIMUM_GROUPS_PER_REQUEST) throw invalid(`Give at most ${MAXIMUM_GROUPS_PER_REQUEST} --group IDs.`);
  const volume = [options.page, options.perPage, options.limit, options.unlimited].some(value => value !== undefined);
  const window = resolveResultWindow(volume ? options : { limit: ids.length || 25 }, 25, MAXIMUM_GROUPS_PER_REQUEST);
  const query = new URLSearchParams();
  if (ids.length) query.set("ids", ids.join(","));
  else query.set("status", options.status ?? "unresolved");
  if (options.sortBy) query.set("sort", options.sortBy);
  if (options.query?.trim()) query.set("q", options.query.trim());
  const perPage = Math.min(window.perPage, MAXIMUM_GROUPS_PER_REQUEST);
  query.set("perPage", String(perPage));

  const search = await getCompletedDuplicateSearch(client, searchId);
  // Keyed by ID because a group can move between pages when choices change during the listing.
  const groups = new Map<number, DuplicateGroup>();
  let totalCount = 0;
  for (let page = window.firstPage; ; page += 1) {
    query.set("page", String(page));
    const result = await groupPage(client, searchId, query);
    totalCount = result.totalCount;
    for (const group of result.items) groups.set(group.id, group);
    if (window.mode === "page" || !result.items.length || page * perPage >= totalCount || groups.size >= (window.limit ?? Infinity)) break;
  }
  if (ids.length && !options.query?.trim() && totalCount < ids.length) {
    const missing = ids.filter(id => !groups.has(id));
    // A smaller --limit leaves groups out on purpose, so name IDs only when every match was read.
    const named = groups.size === totalCount ? `: ${missing.join(", ")}` : "";
    throw new CliError("DUPLICATE_GROUP_NOT_FOUND", `Some groups are not in duplicate search ${searchId}${named}.`, { details: { searchId, ...(named ? { groupIds: missing } : {}) } });
  }
  return { search, items: [...groups.values()].slice(0, window.limit), totalCount };
}

/** The part of a group that scripts need. The full API objects also carry image URLs, which can hold access tokens. */
export function compactDuplicateGroup(group: DuplicateGroup): Record<string, unknown> {
  return {
    id: group.id,
    position: group.position,
    status: group.status,
    error: group.error ?? null,
    decisionSource: group.decisionSource ?? null,
    decisionRule: group.decisionRule ?? null,
    reclaimableBytes: group.reclaimableBytes,
    keepVideoIds: group.keepVideoIds,
    keptElsewhereVideoIds: group.keptElsewhereVideoIds ?? [],
    fileIds: group.fileIds,
    keepFileIds: group.keepFileIds,
    videos: group.videos.map(video => ({
      id: video.id,
      title: video.title ?? null,
      files: video.files.map(file => ({
        id: file.id,
        path: file.path,
        basename: file.basename ?? null,
        width: file.width,
        height: file.height,
        duration: file.duration,
        bitRate: file.bitRate,
        frameRate: file.frameRate,
        videoCodec: file.videoCodec,
        size: file.size,
        primary: isPrimaryFile(video, file),
      })),
    })),
  };
}

export function isPrimaryFile(video: Video, file: Video["files"][number]): boolean {
  return typeof file.id === "number" && file.id === video.primaryFileId;
}

export interface AutoSelectOptions {
  keeperRule: string[];
  group: number[];
  overwriteManual?: boolean;
}

export interface AutoSelectResult {
  searchId: string;
  updatedGroupCount: number;
  changedGroupCount: number;
  /** How many groups --group named; Cove skips the ones it cannot update without saying which. */
  requestedGroupCount?: number;
  overwriteManual: boolean;
  keeperRules: DuplicateKeeperRule[];
}

/**
 * Without rules, Cove would apply its defaults and store them on the search, so the search's own
 * rules are sent instead, as the web UI does.
 */
export async function autoSelectDuplicateKeepers(client: CoveClient, searchId: string, options: AutoSelectOptions): Promise<AutoSelectResult> {
  let rules = parseKeeperRules(options.keeperRule);
  if (!rules.length) {
    const search = await getDuplicateSearch(client, searchId);
    rules = search.keeperRules.map(rule => ({ type: rule.type, ...(rule.values ? { values: rule.values } : {}) }));
    // Cove hides the values from a user who cannot read paths and would then drop the rule.
    if (rules.some(rule => rule.type === "path" && !rule.values?.length)) {
      throw new CliError("FORBIDDEN", "Not permitted (missing: files.read). This search has a path: keeper rule that you cannot read. Give the rules to apply with --keeper-rule.");
    }
  }
  const overwriteManual = options.overwriteManual === true;
  const groupIds = [...new Set(options.group)];
  const result = record(await explained(client.request<unknown>(`videos/duplicate-searches/${searchId}/auto-select`, {
    method: "POST",
    body: JSON.stringify({ rules, ...(groupIds.length ? { groupIds } : {}), overwriteManual }),
  }, true, AUTO_SELECT_TIMEOUT_MS), { ...(hasPathRule(rules) ? { forbidden: PATHS_FORBIDDEN } : {}), missing: searchNotChangeable(searchId) }));
  if (typeof result?.updatedGroupCount !== "number" || typeof result.changedGroupCount !== "number") throw new CliError("INVALID_RESPONSE", "Cove returned an invalid auto-select response.");
  return { searchId, updatedGroupCount: result.updatedGroupCount, changedGroupCount: result.changedGroupCount, ...(groupIds.length ? { requestedGroupCount: groupIds.length } : {}), overwriteManual, keeperRules: rules };
}

export interface KeepResult {
  searchId: string;
  groupId: number;
  decisionSource: "manual";
  keepVideoIds: number[];
  keepFileIds: number[];
}

/** Replaces a group's keepers, after checking that the IDs are of the group's kind and belong to it. */
export async function keepDuplicates(client: CoveClient, searchId: string, groupId: number, options: { video: number[]; file: number[] }): Promise<KeepResult> {
  if (options.video.length && options.file.length) throw invalid("Use --video or --file, not both. A group holds either videos or the files of one video.");
  if (!options.video.length && !options.file.length) throw invalid("Name at least one copy to keep with --video <id> or --file <id>.");
  const { search, items: [group] } = await listDuplicateGroups(client, searchId, { group: [groupId] });
  if (!group) throw new CliError("DUPLICATE_GROUP_NOT_FOUND", `Group ${groupId} is not in duplicate search ${searchId}.`);
  // The match type decides, because a file group whose files are all gone lists no file IDs.
  const holdsFiles = search.matchType === "files";
  const members = holdsFiles ? group.fileIds : group.videos.map(video => video.id);
  const given = [...new Set(holdsFiles ? options.file : options.video)];
  if (!given.length) {
    throw invalid(holdsFiles
      ? `Group ${groupId} holds the files of one video. Use --file with one or more of: ${members.join(", ")}.`
      : `Group ${groupId} holds separate videos. Use --video with one or more of: ${members.join(", ")}.`);
  }
  const strangers = given.filter(id => !members.includes(id));
  if (strangers.length) throw invalid(`Not in group ${groupId}: ${holdsFiles ? "file" : "video"} ${strangers.join(", ")}. The group holds: ${members.join(", ")}.`);
  if (group.status === "ignored") {
    throw new CliError("DUPLICATE_GROUP_IGNORED", `Group ${groupId} is marked as not duplicates. Run \`cove-cli duplicates unignore ${searchId} ${groupId}\` first.`);
  }
  const keepVideoIds = holdsFiles ? [] : given;
  const keepFileIds = holdsFiles ? given : [];
  await explained(client.patch(`videos/duplicate-searches/${searchId}/groups/${groupId}`, { keepVideoIds, ...(holdsFiles ? { keepFileIds } : {}) }), {
    forbidden: `Not permitted. A ${holdsFiles ? "file" : "video"} to keep in group ${groupId} is outside what your account can see.`,
    missing: searchNotChangeable(searchId, groupId),
  });
  return { searchId, groupId, decisionSource: "manual", keepVideoIds, keepFileIds };
}

export async function setDuplicateGroupIgnored(client: CoveClient, searchId: string, groupId: number, ignored: boolean): Promise<void> {
  const path = `videos/duplicate-searches/${searchId}/groups/${groupId}/ignore`;
  await explained(ignored ? client.post(path) : client.delete(path), { missing: searchNotChangeable(searchId, groupId) });
}
