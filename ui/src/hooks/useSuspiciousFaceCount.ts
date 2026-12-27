import { useQuery } from "@tanstack/react-query";
import { faces } from "../api/client";

/**
 * How many faces have suspicious appearances left for the current user. Comes from the last saved comparison, and
 * the request also starts a new one when something changed, so the number catches up a moment later. Undefined until it is known.
 */
export function useSuspiciousFaceCount(enabled: boolean) {
  const { data } = useQuery({
    queryKey: ["faces", "assignments", "count"],
    queryFn: () => faces.assignments(undefined, 1, 0),
    enabled,
    refetchInterval: 60000,
  });
  return data?.totalCount;
}
