import type { QueryClient } from "@tanstack/react-query";
import { groups } from "../api/client";
import type { GroupItemKind, SegmentSpanDerivedQuery } from "../api/types";

/** Something to put in a group: a whole item (`hostType` + `hostId`), or a span of a video. */
export interface AddToGroupEntry {
  key: string;
  videoId?: number;
  hostType?: string;
  hostId?: number;
  kind?: GroupItemKind;
  spanKey?: string;
  startSec?: number;
  endSec?: number;
  title?: string;
  /** Shown while choosing only; unlike `title` it is not stored on the group item. */
  label?: string;
  profileId?: number;
  derivedQuery?: SegmentSpanDerivedQuery;
}

/** Past the end of any group: the server clamps an item's index to the group's length, which appends it. */
const APPEND_ORDER_INDEX = 1_000_000;

function getGroupItemKind(hostType: string): GroupItemKind {
  if (hostType === "image" || hostType === "audio" || hostType === "text" || hostType === "group") {
    return hostType;
  }

  return "video";
}

/**
 * Appends the entries to a static group, in the order given, reporting how many are in so far.
 *
 * Spans go in one request. Whole items are one request each, so a failure part-way leaves the earlier ones
 * in the group; the error then says how many made it.
 */
export async function addEntriesToGroup(
  groupId: number,
  entries: readonly AddToGroupEntry[],
  onProgress?: (added: number) => void,
): Promise<void> {
  const spanItems = entries.filter(
    (item) => item.videoId && (item.spanKey || item.startSec != null || item.endSec != null || item.derivedQuery),
  );
  const directItems = entries.filter((item) => !spanItems.includes(item));

  if (spanItems.length > 0) {
    await groups.items.fromSpans(groupId, {
      spans: spanItems.map((item) => ({
        spanKey: item.spanKey,
        videoId: item.videoId,
        startSec: item.startSec,
        endSec: item.endSec,
        title: item.title,
        profileId: item.profileId,
        derivedQuery: item.derivedQuery,
      })),
    });
  }

  let added = spanItems.length;
  onProgress?.(added);
  for (const item of directItems) {
    const hostType = item.hostType ?? (item.videoId ? "video" : undefined);
    const hostId = item.hostId ?? item.videoId;
    if (!hostType || !hostId) continue;
    try {
      await groups.items.create(groupId, {
        orderIndex: APPEND_ORDER_INDEX,
        kind: item.kind ?? getGroupItemKind(hostType),
        hostType,
        hostId,
        videoId: hostType === "video" ? hostId : undefined,
        title: item.title,
      });
    } catch (error) {
      if (added === 0) throw error;
      const reason = error instanceof Error ? error.message : String(error);
      throw new Error(`Added ${added} of ${entries.length} items, then stopped: ${reason}`, { cause: error });
    }
    added++;
    onProgress?.(added);
  }
}

/** Refetches everything that shows a group's items after they change. */
export function invalidateGroupQueries(queryClient: QueryClient, groupId: number) {
  queryClient.invalidateQueries({ queryKey: ["groups"] });
  queryClient.invalidateQueries({ queryKey: ["group", groupId] });
  queryClient.invalidateQueries({ queryKey: ["group-items", groupId] });
  queryClient.invalidateQueries({ queryKey: ["group-mixed-items", groupId] });
  queryClient.invalidateQueries({ queryKey: ["group-items-page-all"] });
}
