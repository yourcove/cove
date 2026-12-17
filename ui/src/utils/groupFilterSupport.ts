import type { Group } from "../api/types";

/** The item type a list's Groups filter matches; the performers list matches through its performers' videos. */
export type GroupFilterHost = "video" | "audio" | "text";

const BUILT_IN_SOURCES = new Set(["save-for-later", "watch-history", "continue-watching"]);

/**
 * Whether a list whose Groups filter matches `host` items can filter by `group`, mirroring the server's
 * GroupMembershipQuery: a static group always can; a built-in dynamic group (Save for Later, Watch History,
 * Continue Watching) can where it lists that item type; a saved-filter group only on video lists, because the
 * server cannot evaluate one for audio or texts and rejects it there.
 */
export function canFilterByGroup(
  group: Pick<Group, "kind" | "querySourceKey" | "allowedHostTypes">,
  host: GroupFilterHost,
): boolean {
  if (group.kind !== "dynamic") return true;
  const source = group.querySourceKey?.toLowerCase();
  const listsHost = !group.allowedHostTypes?.length || group.allowedHostTypes.includes(host);
  if (source === "filter") return host === "video" && listsHost;
  return source != null && BUILT_IN_SOURCES.has(source) && listsHost;
}
