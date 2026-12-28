import type { QueryClient, QueryKey } from "@tanstack/react-query";

const PERFORMER_LIST_PREFIXES: QueryKey[] = [["performers"], ["studio-performers"], ["tag-performers"]];

/**
 * Marks the performer lists as out of date after a change to linked faces, because the lists can be filtered and
 * sorted by the face count. They load again when they are next shown: no list is on screen where faces change, and the
 * filter chips there hold up to 5,000 performers under the same key.
 */
export function markPerformerListsStale(queryClient: QueryClient) {
  for (const queryKey of PERFORMER_LIST_PREFIXES) void queryClient.invalidateQueries({ queryKey, refetchType: "none" });
}
