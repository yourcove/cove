import { createHash } from "node:crypto";
import { compactDuplicateGroup, explained, getCompletedDuplicateSearch, getDuplicateSearch, groupPage, invalid, isPrimaryFile, MAXIMUM_GROUPS_PER_REQUEST, record, searchNotChangeable } from "./duplicates";
import { CliError } from "./errors";
import type { CoveClient } from "./client";
import type { DuplicateGroup, Video } from "./types";

export const DUPLICATE_ACTIONS = ["merge", "remove"] as const;
export const DUPLICATE_FILE_HANDLING = ["attach", "remove"] as const;

/** Cove authorizes every affected video before it answers, which can outlast an ordinary request. */
const RESOLVE_TIMEOUT_MS = 10 * 60_000;

export interface ResolveChoices {
  action: typeof DUPLICATE_ACTIONS[number];
  fileHandling?: typeof DUPLICATE_FILE_HANDLING[number];
  deleteFiles?: boolean;
  deleteGenerated?: boolean;
}

export interface ResolveOptions extends ResolveChoices {
  group: number[];
  all?: boolean;
  yes?: boolean;
  plan?: string;
}

export interface PlannedGroup {
  group: DuplicateGroup;
  /** Video IDs, or file IDs in a files search, in ascending order. */
  keepIds: number[];
  /** The copies that leave: removed, or merged with their files attached. */
  goingIds: number[];
  /** Cove merges into the kept video with the lowest ID. */
  mergeIntoVideoId?: number;
  /** A files group that does not keep the video's primary file, so that a kept file has to become primary first. */
  primaryChanges: boolean;
  /** The last copies tied in every rule, so Cove picked the lowest of their IDs. */
  tied: boolean;
  /** Videos that this group keeps or lists, but that go because they are clips of a removed copy. */
  lostClipIds: number[];
}

export interface ResolveTotals {
  groupCount: number;
  /** With --all: groups left out because nothing would go, and because no copy is marked to keep. */
  skippedGroupCount: number;
  skippedWithoutKeeperCount: number;
  skippedKeptClipCount: number;
  tiedGroupCount: number;
  removedVideoCount: number;
  mergedVideoCount: number;
  /** Files that leave Cove, with their video or on their own. */
  removedFileCount: number;
  removedFileBytes: number;
  deletedFromDiskCount: number;
  movedFileCount: number;
}

export interface ResolvePlan {
  searchId: string;
  files: boolean;
  choices: { action: "merge" | "remove"; fileHandling: "attach" | "remove" | null; deleteFiles: boolean; deleteGenerated: boolean };
  groups: PlannedGroup[];
  totals: ResolveTotals;
  notes: string[];
  code: string;
}

/** Checks everything that does not need the search, so that a wrong combination makes no request. */
export function checkResolveOptions(options: ResolveOptions): void {
  if (options.all && options.group.length) throw invalid("Use --group or --all, not both.");
  if (!options.all && !options.group.length) throw invalid("Name the groups to resolve with --group <id>, or use --all for every group to review.");
  if (options.action === "merge" && !options.fileHandling) {
    throw invalid("--action merge needs --file-handling attach (move the copies' files to the kept video) or --file-handling remove (remove the copies with their files).");
  }
  if (options.action === "remove" && options.fileHandling) throw invalid("--file-handling applies only to --action merge.");
  if (options.fileHandling === "attach") {
    if (options.deleteFiles) throw invalid("--delete-files cannot be combined with --file-handling attach, which keeps every file.");
    if (options.deleteGenerated) throw invalid("--delete-generated cannot be combined with --file-handling attach, which removes no video.");
  }
  if (options.plan !== undefined && !options.yes) throw invalid("--plan applies only with --yes.");
  if (options.yes && options.deleteFiles && options.plan === undefined) {
    throw invalid("--delete-files with --yes needs --plan <code>. Run the command without --yes first; the preview prints the code.");
  }
}

function ascending(ids: readonly number[]): number[] {
  return [...new Set(ids)].sort((left, right) => left - right);
}

function goingFiles({ group, goingIds }: PlannedGroup): Video["files"] {
  return group.fileIds.length
    ? (group.videos[0]?.files ?? []).filter(file => goingIds.includes(file.id as number))
    : group.videos.filter(video => goingIds.includes(video.id)).flatMap(video => video.files);
}

function planGroup(group: DuplicateGroup, files: boolean, action: ResolveChoices["action"]): PlannedGroup {
  const keepIds = ascending(files ? group.keepFileIds : group.keepVideoIds);
  const stays = new Set([...keepIds, ...(files ? [] : group.keptElsewhereVideoIds ?? [])]);
  const video = group.videos[0];
  return {
    group,
    keepIds,
    goingIds: ascending(files ? group.fileIds : group.videos.map(item => item.id)).filter(id => !stays.has(id)),
    ...(action === "merge" && keepIds.length ? { mergeIntoVideoId: keepIds[0]! } : {}),
    primaryChanges: files && !!video && !video.files.some(file => isPrimaryFile(video, file) && keepIds.includes(file.id as number)),
    tied: group.decisionSource !== "manual" && group.decisionRule === "tiebreak",
    lostClipIds: [],
  };
}

function clipParent(video: Video): number | undefined {
  return typeof video.parentVideoId === "number" ? video.parentVideoId : undefined;
}

/** Cove fails such a group, because the kept video would go with its parent or cannot take it in. */
function keepsClipOfLeavingCopy({ group, keepIds, goingIds, mergeIntoVideoId }: PlannedGroup): boolean {
  return group.videos.some(video => (mergeIntoVideoId === undefined ? keepIds.includes(video.id) : video.id === mergeIntoVideoId) && goingIds.includes(clipParent(video) ?? 0));
}

/** Why a group cannot be resolved; Cove would leave it out without saying so. */
function obstacle(planned: PlannedGroup): string | undefined {
  const { group, keepIds, goingIds } = planned;
  if (group.status === "queued" || group.status === "processing") return "is already being resolved";
  if (group.status === "ignored") return "is marked as not duplicates";
  if (group.status !== "unresolved" && group.status !== "failed") return "is already resolved";
  if (!keepIds.length) return "has no copy marked to keep";
  if (!goingIds.length) return group.keptElsewhereVideoIds?.length ? "has nothing to remove, because every other copy is kept in another group" : "has nothing to remove, because every copy is kept";
  if (keepsClipOfLeavingCopy(planned)) return "keeps a video that is a clip of a copy that would go";
  return undefined;
}

async function readGroupsById(client: CoveClient, searchId: string, ids: number[]): Promise<DuplicateGroup[]> {
  const groups: DuplicateGroup[] = [];
  for (let index = 0; index < ids.length; index += MAXIMUM_GROUPS_PER_REQUEST) {
    const query = new URLSearchParams({ ids: ids.slice(index, index + MAXIMUM_GROUPS_PER_REQUEST).join(","), perPage: String(MAXIMUM_GROUPS_PER_REQUEST), page: "1" });
    groups.push(...(await groupPage(client, searchId, query)).items);
  }
  return groups;
}

async function readGroupsToReview(client: CoveClient, searchId: string): Promise<DuplicateGroup[]> {
  const groups = new Map<number, DuplicateGroup>();
  for (let page = 1; ; page += 1) {
    const query = new URLSearchParams({ status: "unresolved", perPage: String(MAXIMUM_GROUPS_PER_REQUEST), page: String(page) });
    const { items, totalCount } = await groupPage(client, searchId, query);
    for (const group of items) groups.set(group.id, group);
    if (!items.length || page * MAXIMUM_GROUPS_PER_REQUEST >= totalCount) return [...groups.values()];
  }
}

/** Covers what a person reviewed. The files of a leaving video count too, because they leave with it. */
function planCode(searchId: string, choices: ResolvePlan["choices"], groups: PlannedGroup[]): string {
  const reviewed = [...groups].sort((left, right) => left.group.id - right.group.id).map(planned => [
    planned.group.id, planned.keepIds, planned.goingIds, ascending(planned.group.keptElsewhereVideoIds ?? []), ascending(goingFiles(planned).map(file => file.id as number)), planned.primaryChanges, planned.lostClipIds,
  ]);
  const { action, fileHandling, deleteFiles, deleteGenerated } = choices;
  return createHash("sha256").update(JSON.stringify([searchId, action, fileHandling, deleteFiles, deleteGenerated, reviewed])).digest("hex").slice(0, 12);
}

function planTotals(groups: PlannedGroup[], choices: ResolvePlan["choices"], files: boolean, skipped: PlannedGroup[]): ResolveTotals {
  // A copy can be in several groups and leaves only once.
  const videos = new Set(files ? [] : groups.flatMap(planned => [...planned.goingIds, ...planned.lostClipIds]));
  const sizes = new Map(groups.flatMap(planned => goingFiles(planned).map(file => [file.id, file.size ?? 0] as const)));
  const attach = choices.fileHandling === "attach";
  return {
    groupCount: groups.length,
    skippedGroupCount: skipped.filter(planned => planned.group.status === "resolved" || (planned.keepIds.length && !(planned.goingIds.length && keepsClipOfLeavingCopy(planned)))).length,
    skippedWithoutKeeperCount: skipped.filter(planned => !planned.keepIds.length && planned.group.status !== "resolved").length,
    skippedKeptClipCount: skipped.filter(planned => planned.group.status !== "resolved" && planned.goingIds.length && keepsClipOfLeavingCopy(planned)).length,
    tiedGroupCount: groups.filter(planned => planned.tied).length,
    removedVideoCount: attach ? 0 : videos.size,
    mergedVideoCount: attach ? videos.size : 0,
    removedFileCount: attach ? 0 : sizes.size,
    removedFileBytes: attach ? 0 : [...sizes.values()].reduce((sum, size) => sum + size, 0),
    deletedFromDiskCount: choices.deleteFiles ? sizes.size : 0,
    movedFileCount: attach ? sizes.size : 0,
  };
}

function planNotes(groups: PlannedGroup[], choices: ResolvePlan["choices"], files: boolean): string[] {
  if (!groups.length) return [];
  const attach = choices.fileHandling === "attach";
  const notes: string[] = [];
  if (!files && choices.action === "remove") notes.push("Clips made from a removed video are removed with it. This list shows only the clips that are in one of these groups themselves.");
  const lost = ascending(groups.flatMap(planned => planned.lostClipIds.filter(id => planned.keepIds.includes(id))));
  if (lost.length) notes.push(`Kept in one group but removed by another, as a clip of a removed video: video ${lost.join(", ")}. To keep it, resolve these groups with --action merge, or keep its parent video.`);
  if (choices.action === "merge" && !attach) notes.push("Markers on a copy whose footage is not equivalent to the kept video's are deleted with the copy.");
  if (choices.action === "merge" && groups.some(planned => planned.keepIds.length > 1)) notes.push("Where a group keeps several videos, the copies merge into the one with the lowest ID.");
  const targets = new Map<number, Set<number>>();
  for (const { goingIds, mergeIntoVideoId } of groups) {
    if (mergeIntoVideoId !== undefined) for (const id of goingIds) targets.set(id, (targets.get(id) ?? new Set()).add(mergeIntoVideoId));
  }
  const shared = [...targets].filter(([, kept]) => kept.size > 1).map(([id]) => id);
  if (shared.length) notes.push(`In several of these groups with different kept videos: video ${shared.join(", ")}. Each merges only into the kept video of the group that Cove resolves first.`);
  if (!attach && !choices.deleteFiles) notes.push("The removed files stay on disk. The next scan adds them back unless you move or exclude them.");
  return notes;
}

/**
 * Reads the groups as they are now and works out what resolving them would do. Named groups that
 * cannot be resolved stop the command; with --all they are left out and counted.
 */
export async function planDuplicateResolution(client: CoveClient, searchId: string, options: ResolveOptions): Promise<ResolvePlan> {
  checkResolveOptions(options);
  const search = await getCompletedDuplicateSearch(client, searchId);
  const files = search.matchType === "files";
  if (files && options.action === "merge") throw invalid("The files of one video share their metadata, so there is nothing to merge. Use --action remove.");
  if (files && options.deleteGenerated) throw invalid("--delete-generated does not apply to a search with match type files, which removes no video.");
  const choices: ResolvePlan["choices"] = {
    action: options.action,
    fileHandling: options.fileHandling ?? null,
    deleteFiles: options.deleteFiles === true,
    deleteGenerated: options.deleteGenerated === true,
  };

  const ids = ascending(options.group);
  const read = (options.all ? await readGroupsToReview(client, searchId) : await readGroupsById(client, searchId, ids)).map(group => planGroup(group, files, options.action));
  if (!options.all) {
    const missing = ids.filter(id => !read.some(planned => planned.group.id === id));
    if (missing.length) throw new CliError("DUPLICATE_GROUP_NOT_FOUND", `Some groups are not in duplicate search ${searchId}: ${missing.join(", ")}. Nothing was changed.`, { details: { searchId, groupIds: missing } });
    const blocked = read.flatMap(planned => {
      const reason = obstacle(planned);
      return reason ? [{ groupId: planned.group.id, reason }] : [];
    });
    if (blocked.length) {
      throw new CliError("DUPLICATE_GROUP_NOT_RESOLVABLE", `${blocked.map(({ groupId, reason }) => `Group ${groupId} ${reason}`).join("; ")}. Nothing was changed.`, { details: { searchId, groups: blocked } });
    }
  }
  const groups = read.filter(planned => !obstacle(planned));
  if (!files && options.action === "remove") {
    // Removing a video removes its clips, also when another group keeps one. A merge gives them to the kept video.
    const removed = new Set(groups.flatMap(planned => planned.goingIds));
    for (const planned of groups) planned.lostClipIds = ascending(planned.group.videos.filter(video => !removed.has(video.id) && removed.has(clipParent(video) ?? 0)).map(video => video.id));
  }
  return {
    searchId, files, choices, groups,
    totals: planTotals(groups, choices, files, read.filter(planned => obstacle(planned))),
    notes: planNotes(groups, choices, files),
    code: planCode(searchId, choices, groups),
  };
}

export function checkPlanCode(plan: ResolvePlan, code: string | undefined): void {
  if (code === undefined || code.trim().toLowerCase() === plan.code) return;
  throw new CliError("DUPLICATE_PLAN_CHANGED", "The plan code does not match. The groups, their copies, the keepers or the options are not the ones you previewed. Nothing was changed. Run the command without --yes to see the current plan.", { details: { searchId: plan.searchId } });
}

/** The request may have reached Cove, but the answer does not say what became of it. */
function answerIsUncertain(error: CliError): boolean {
  const status = error.status ?? 0;
  return status >= 500 || (status < 400 && ["REQUEST_TIMEOUT", "NETWORK_ERROR", "INVALID_RESPONSE"].includes(error.code));
}

export interface QueuedResolution { queuedGroupCount: number; jobId: string | null }

/** Sends the exact groups of the plan, also for --all, so that no other group can join them. */
export async function queueDuplicateResolution(client: CoveClient, plan: ResolvePlan): Promise<QueuedResolution> {
  const { action, fileHandling, deleteFiles, deleteGenerated } = plan.choices;
  const permissions = ["videos.delete", ...(action === "merge" || plan.files ? ["videos.write"] : []), ...(deleteFiles ? ["videos.delete.file"] : [])];
  let result: Record<string, unknown> | undefined;
  try {
    result = record(await explained(client.request<unknown>(`videos/duplicate-searches/${plan.searchId}/resolve`, {
      method: "POST",
      body: JSON.stringify({ groupIds: plan.groups.map(planned => planned.group.id), action, ...(fileHandling ? { fileHandling } : {}), deleteFiles, deleteGenerated }),
    }, true, RESOLVE_TIMEOUT_MS), {
      forbidden: `Not permitted. This needs ${permissions.join(" and ")} for every video it affects. Nothing was changed.`,
      missing: searchNotChangeable(plan.searchId),
    }));
    if (typeof result?.queuedGroupCount !== "number") throw new CliError("INVALID_RESPONSE", "Cove returned an invalid resolve response.");
  } catch (error) {
    // Without an answer the groups may well be queued, and a retry must not look like the safe choice.
    if (!(error instanceof CliError) || !answerIsUncertain(error)) throw error;
    throw new CliError(error.code, `${error.message} The groups may be queued. Check them with \`cove-cli duplicates groups ${plan.searchId} --status all\` before you try again.`, { status: error.status, details: { searchId: plan.searchId, groupIds: plan.groups.map(planned => planned.group.id) } });
  }
  if (!result.queuedGroupCount) {
    throw new CliError("DUPLICATE_GROUPS_NOT_QUEUED", "Cove queued none of the groups, because they changed in the meantime. Run the command without --yes to see the current plan.", { details: { searchId: plan.searchId, groupIds: plan.groups.map(planned => planned.group.id) } });
  }
  let jobId = typeof result.jobId === "string" ? result.jobId : null;
  // Until another request's worker has its job, Cove answers with an internal claim that is no job ID.
  if (jobId?.startsWith("~")) {
    jobId = null;
    for (let attempt = 0; attempt < 5 && !jobId; attempt += 1) {
      if (attempt) await new Promise(resolve => setTimeout(resolve, 200));
      const search = await getDuplicateSearch(client, plan.searchId).catch(() => undefined);
      jobId = search?.resolutionJobId ?? null;
      // The other job can also be finished already, and then there is nothing left to cancel.
      if (!search?.counts.queued) break;
    }
  }
  return { queuedGroupCount: result.queuedGroupCount, jobId };
}

export interface GroupOutcome {
  id: number;
  position: number;
  /** "unresolved" means that the group is in review again, as after a cancelled job, or was never queued. */
  status: string;
  warning: string | null;
  error: string | null;
  /** Videos, or files in a files search; merged videos when their files were attached. A group that was not resolved can still have lost some. */
  removedCount: number;
  removedBytes: number;
}

/** How often one poll may fail in a row before the wait ends; the work goes on without the CLI. */
const MAXIMUM_POLL_FAILURES = 5;

function groupOutcome(planned: PlannedGroup, group: DuplicateGroup, files: boolean): GroupOutcome {
  // Cove also lists a group as resolved when fewer than two copies are left. Only a time says that it resolved it.
  const resolved = group.status === "resolved" && !!group.resolvedAt;
  const present = new Set(files ? group.fileIds : group.videos.map(video => video.id));
  const gone = planned.goingIds.filter(id => !present.has(id));
  return {
    id: group.id, position: group.position, status: resolved ? "resolved" : group.status === "resolved" ? group.error ? "failed" : "unresolved" : group.status,
    warning: resolved ? group.error ?? null : null, error: resolved ? null : group.error ?? null,
    removedCount: resolved ? group.removedVideoCount ?? 0 : gone.length,
    removedBytes: resolved ? group.removedBytes ?? 0 : goingFiles({ ...planned, goingIds: gone }).reduce((sum, file) => sum + (file.size ?? 0), 0),
  };
}

/**
 * Follows the groups rather than the job, because the job can already have been running and can go
 * on with groups that somebody else queued.
 */
export async function waitForDuplicateResolution(client: CoveClient, plan: ResolvePlan, queued: QueuedResolution, intervalMs: number): Promise<GroupOutcome[]> {
  const outcomes = new Map<number, GroupOutcome>();
  const order = plan.groups.map(planned => planned.group.id);
  const byId = new Map(plan.groups.map(planned => [planned.group.id, planned]));
  let waiting = order;
  let failures = 0;
  while (waiting.length) {
    // Cove works through the queue in order, so the first groups still waiting are enough to ask for.
    const asked = waiting.slice(0, MAXIMUM_GROUPS_PER_REQUEST);
    let groups: DuplicateGroup[];
    try {
      groups = await readGroupsById(client, plan.searchId, asked);
      failures = 0;
    } catch (error) {
      if (!(error instanceof CliError)) throw error;
      if (answerIsUncertain(error) && ++failures < MAXIMUM_POLL_FAILURES) {
        await new Promise(resolve => setTimeout(resolve, intervalMs));
        continue;
      }
      throw new CliError(error.code, `${error.message} Stopped waiting; Cove may still be resolving the groups.`, { status: error.status, details: { searchId: plan.searchId, jobId: queued.jobId, groupIds: order } });
    }
    for (const group of groups) {
      if (group.status === "queued" || group.status === "processing") continue;
      outcomes.set(group.id, groupOutcome(byId.get(group.id)!, group, plan.files));
    }
    if (groups.length < asked.length) {
      throw new CliError("INVALID_RESPONSE", "Cove no longer lists some of the queued groups. Stopped waiting; Cove may still be resolving them.", { details: { searchId: plan.searchId, jobId: queued.jobId, groupIds: order } });
    }
    waiting = waiting.filter(id => !outcomes.has(id));
    if (asked.some(id => !outcomes.has(id))) await new Promise(resolve => setTimeout(resolve, intervalMs));
  }
  return order.map(id => outcomes.get(id)!);
}

/** The plan as JSON. Like the groups command, it leaves out the image URLs, which can hold access tokens. */
export function compactResolvePlan(plan: ResolvePlan): Record<string, unknown> {
  return {
    searchId: plan.searchId,
    plan: plan.code,
    ...plan.choices,
    totals: plan.totals,
    notes: plan.notes,
    groups: plan.groups.map(planned => ({
      ...compactDuplicateGroup(planned.group),
      mergeIntoVideoId: planned.mergeIntoVideoId ?? null,
      goingVideoIds: plan.files ? [] : planned.goingIds,
      goingFileIds: ascending(goingFiles(planned).map(file => file.id as number)),
      tied: planned.tied,
      lostClipVideoIds: planned.lostClipIds,
      primaryFileChanges: planned.primaryChanges,
    })),
  };
}
