import { useQuery } from "@tanstack/react-query";
import { faces } from "../api/client";

/**
 * What the installed face providers support. Occurrence editing (separating a face's appearances,
 * marking it not present) is fulfilled by whichever extension registers an IFaceOccurrenceEditor, so
 * the UI asks the host rather than assuming any particular extension is present.
 *
 * Cached for the session: installing an extension requires a restart, so this cannot change under us.
 */
export function useFaceCapabilities(enabled = true) {
  const { data, isLoading, isFetchedAfterMount } = useQuery({
    queryKey: ["faces", "capabilities"],
    queryFn: () => faces.capabilities(),
    enabled,
    staleTime: Infinity,
    retry: false,
  });

  return {
    isLoading,
    /**
     * Whether the check has answered or failed, so the values below can be acted on. Unlike `isLoading`, this does
     * not change back while a failed check runs again in the background.
     */
    isSettled: data !== undefined || isFetchedAfterMount,
    canEditOccurrences: data?.canEditOccurrences ?? false,
    canSuggest: data?.canSuggest ?? false,
    canReviewHeldFaces: data?.canReviewHeldFaces ?? false,
    canGroupSuggestions: data?.canGroupSuggestions ?? false,
  };
}
