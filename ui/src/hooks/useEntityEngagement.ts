import { useCallback, useState } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { entityEngagement } from "../api/client";
import type { AffinityHostType, EntityEngagement, EntityRatings } from "../api/types";

interface RatingChange {
  id: number;
  aspect: string;
  value: number | null;
  scope: string;
}

interface Options {
  enabled?: boolean;
  fallbackFavorite?: boolean;
  fallbackRating?: number;
  /** Keeps account-specific engagement out of another principal's cache namespace. */
  queryScope?: string;
}

export function useEntityEngagement(hostType: AffinityHostType, hostId: number, options?: Options) {
  const queryClient = useQueryClient();
  const queryScope = options?.queryScope;
  const queryKey = engagementKey(hostType, hostId, queryScope);
  const batchQueryKey = ["engagement", hostType, "batch"] as const;

  const { data, isFetchedAfterMount } = useQuery({
    queryKey,
    queryFn: () => entityEngagement.get(hostType, hostId),
    enabled: options?.enabled ?? true,
  });

  // Each change carries the id it was made for. A viewer that moves to another entity while a save is in
  // flight keeps this hook, and the mutation then sees the new id; the response must still update the
  // entity it belongs to.
  const setFavoriteMutation = useMutation({
    mutationFn: ({ id, isFavorite }: { id: number; isFavorite: boolean }) =>
      entityEngagement.setFavorite(hostType, id, { isFavorite }),
    onSuccess: (updated, { id }) => {
      queryClient.setQueryData(engagementKey(hostType, id, queryScope), (prev?: EntityEngagement) =>
        mergePreservingResume(prev, updated),
      );
      if (!queryScope) {
        queryClient.setQueriesData({ queryKey: batchQueryKey }, (current) => syncBatchEngagement(current, updated));
      }
    },
  });

  const ratingKey = [...queryKey, "rating"];
  const ratingScope = JSON.stringify(ratingKey);
  // Each aspect can have a different outstanding value while tabbing across the breakdown.
  const [requests, setRequests] = useState<RatingChange[]>([]);
  const setRatingMutation = useMutation({
    // Arrow keys may advance several steps before the first write returns.
    // Keep writes in order and detach the pending state when the viewer changes items.
    mutationKey: ratingKey,
    scope: { id: ratingScope },
    mutationFn: ({ id, aspect, value }: RatingChange) => entityEngagement.setRating(hostType, id, { aspect, value }),
    onSettled: (_, __, request) => setRequests((current) => current.filter((change) => change !== request)),
    onSuccess: (updated, { id, value, aspect }) => {
      queryClient.setQueryData(engagementKey(hostType, id, queryScope), (prev?: EntityEngagement) =>
        mergePreservingResume(prev, updated),
      );
      if (!queryScope) {
        queryClient.setQueriesData({ queryKey: batchQueryKey }, (current) => syncBatchEngagement(current, updated));
      }
      queryClient.setQueryData(
        [...engagementKey(hostType, id, queryScope), "ratings"],
        (current: EntityRatings | undefined) => syncRatings(current, id, aspect, value),
      );
    },
  });

  const setFavorite = useCallback(
    (isFavorite: boolean) => {
      setFavoriteMutation.mutate({ id: hostId, isFavorite });
    },
    [hostId, setFavoriteMutation],
  );

  const setRating = useCallback(
    (value: number | undefined, aspect = "overall") => {
      const request = { id: hostId, value: value ?? null, aspect, scope: ratingScope };
      setRequests((current) => [
        ...current.filter((change) => change.scope !== ratingScope || change.aspect !== aspect),
        request,
      ]);
      setRatingMutation.mutate(request);
    },
    [hostId, ratingScope, setRatingMutation],
  );

  const pendingRatings = requests.filter((change) => change.scope === ratingScope);
  const overall = pendingRatings.find((change) => change.aspect === "overall");
  return {
    engagement: data,
    /** True once the engagement has been read on this mount (or that read failed), so an absent field is known to be absent; an older cached copy does not count. */
    engagementLoaded: isFetchedAfterMount,
    favorite: data?.isFavorite ?? options?.fallbackFavorite ?? false,
    rating: overall ? (overall.value ?? undefined) : (data?.rating ?? options?.fallbackRating),
    pendingRatings,
    setFavorite,
    setRating,
    favoritePending: setFavoriteMutation.isPending,
    ratingPending: pendingRatings.length > 0,
  };
}

function mergePreservingResume(prev: EntityEngagement | undefined, updated: EntityEngagement): EntityEngagement {
  // A rating/favorite change must not move the player's resume target. The server snapshot carries a
  // resumeTime (= last-persisted LastPositionSec) that lags your live playback position; writing it into the
  // engagement cache makes the detail page's player seek mid-watch. Keep the previously-known resumeTime —
  // the live player owns the playback position, not a rating action.
  return prev ? { ...updated, resumeTime: prev.resumeTime } : updated;
}

function syncBatchEngagement(current: unknown, updated: EntityEngagement) {
  if (!Array.isArray(current)) {
    return current;
  }

  const existingIndex = current.findIndex((entry) => isEntityEngagement(entry) && entry.hostId === updated.hostId);
  if (existingIndex < 0) {
    return current;
  }

  const next = [...current];
  next[existingIndex] = updated;
  return next;
}

function isEntityEngagement(value: unknown): value is EntityEngagement {
  return !!value && typeof value === "object" && typeof (value as EntityEngagement).hostId === "number";
}

function syncRatings(current: EntityRatings | undefined, hostId: number, aspect: string, value: number | null) {
  const nextRatings = { ...current?.ratings };
  if (value == null) {
    delete nextRatings[aspect];
  } else {
    nextRatings[aspect] = value;
  }

  return {
    hostId,
    ratings: nextRatings,
  };
}

function engagementKey(hostType: AffinityHostType, hostId: number, queryScope?: string) {
  return queryScope
    ? (["engagement", queryScope, hostType, hostId] as const)
    : (["engagement", hostType, hostId] as const);
}
