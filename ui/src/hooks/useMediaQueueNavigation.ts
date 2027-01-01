import { useCallback } from "react";
import type { FindFilter, PaginatedResponse } from "../api/types";
import { useOptionalAppConfig } from "../state/AppConfigContext";
import type { MediaQueue, MediaQueueItem } from "../state/useMediaQueueState";

export interface MediaQueueNavigationOptions<TItem extends { id: number }> {
  items: TItem[];
  filter: FindFilter;
  /** The list total, or undefined while it is still loading. */
  totalCount: number | undefined;
  infinitePageSize: boolean;
  queryPage: (filter: FindFilter) => Promise<PaginatedResponse<TItem>>;
  onNavigate: (route: any) => void;
}

interface MediaQueueTarget<TItem extends { id: number }> {
  /** The detail page the queue opens its items on. */
  page: "video" | "audio" | "text";
  /** The media type's queue, or null where none is provided. */
  queue: MediaQueue | null;
  /** How an item appears in the queue panel. Must keep its identity between renders. */
  toQueueItem: (item: TItem) => MediaQueueItem;
}

/** Opens a media item with a queue that follows the exact list query the user opened it from. */
export function useMediaQueueNavigation<TItem extends { id: number }>({
  page,
  queue,
  toQueueItem,
  items,
  filter,
  totalCount,
  infinitePageSize,
  queryPage,
  onNavigate,
}: MediaQueueNavigationOptions<TItem> & MediaQueueTarget<TItem>) {
  const appConfig = useOptionalAppConfig();
  const setQueue = queue?.setQueue;
  const autoplay = appConfig?.config?.ui.continuePlaylistDefault ?? false;

  const openItem = useCallback(
    (itemId: number, seekTo?: number) => {
      const ids = items.map((item) => item.id);
      if (ids.length > 0 && setQueue) {
        const pageSize = filter.perPage ?? 40;
        let firstPage = filter.page ?? 1;
        let lastPage = firstPage;
        setQueue(
          ids,
          itemId,
          items.map(toQueueItem),
          !infinitePageSize
            ? {
                autoplay,
                startIndex: (firstPage - 1) * pageSize,
                // The items through this page are a lower bound for the queue: the total may still be loading,
                // or come from a separate count taken before items were added.
                totalCount: Math.max(totalCount ?? 0, (firstPage - 1) * pageSize + ids.length),
                loadPrevious:
                  firstPage > 1
                    ? async () => {
                        const previousPage = firstPage - 1;
                        const response = await queryPage({ ...filter, page: previousPage });
                        return {
                          items: response.items.map(toQueueItem),
                          hasMore: previousPage > 1,
                          totalCount: response.totalCount,
                          // A discarded page is requested again the next time the queue reaches this boundary.
                          commit: () => {
                            firstPage = previousPage;
                          },
                        };
                      }
                    : undefined,
                // Without a total yet, a full page may have more after it; an empty next page ends the queue.
                loadNext: (totalCount === undefined ? items.length >= pageSize : lastPage * pageSize < totalCount)
                  ? async () => {
                      const nextPage = lastPage + 1;
                      const response = await queryPage({ ...filter, page: nextPage });
                      return {
                        items: response.items.map(toQueueItem),
                        hasMore: nextPage * pageSize < response.totalCount,
                        totalCount: response.totalCount,
                        commit: () => {
                          lastPage = nextPage;
                        },
                      };
                    }
                  : undefined,
              }
            : { autoplay },
        );
      }
      onNavigate(seekTo == null ? { page, id: itemId } : { page, id: itemId, seekTo });
    },
    [autoplay, filter, infinitePageSize, items, onNavigate, page, queryPage, setQueue, toQueueItem, totalCount],
  );

  const navigateFromList = useCallback(
    (route: any) => {
      if (route?.page === page && typeof route.id === "number") {
        openItem(route.id, typeof route.seekTo === "number" ? route.seekTo : undefined);
        return;
      }
      onNavigate(route);
    },
    [onNavigate, openItem, page],
  );

  return { openItem, navigateFromList };
}
