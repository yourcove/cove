import type { QueryClient, QueryKey } from "@tanstack/react-query";

// The rows of saved filters on the home page can list performers too.
const PERFORMER_LIST_PREFIXES: QueryKey[] = [
  ["performers"],
  ["studio-performers"],
  ["tag-performers"],
  ["front-page-saved"],
];

/**
 * Marks the performer lists as out of date after a change to linked faces, because the lists can be filtered and
 * sorted by the face count. A list on screen loads again at once: a change can finish after the user has moved on to
 * one. The names for the filter chips, up to 5,000 performers, do not depend on faces and are left alone.
 */
export function markPerformerListsStale(queryClient: QueryClient) {
  for (const queryKey of PERFORMER_LIST_PREFIXES)
    void queryClient.invalidateQueries({
      queryKey,
      predicate: (query) => !(query.queryKey[0] === "performers" && query.queryKey[1] === "all"),
    });
}
