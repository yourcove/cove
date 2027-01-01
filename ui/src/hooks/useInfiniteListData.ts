import { useCallback, useMemo } from "react";
import { keepPreviousData, useQuery } from "@tanstack/react-query";
import { UNCOUNTED_TOTAL, type FindFilter, type PaginatedResponse } from "../api/types";
import { fetchAllMatchingIds } from "../utils/selectAllMatching";
import { getLoadError } from "../utils/queryLoadState";
import { usePaginatedInfiniteQuery, type PageQueryContext } from "./usePaginatedInfiniteQuery";
import { useSettledListKey } from "./useSettledListKey";

interface UseInfiniteListDataOptions<TItem extends { id: string | number }> {
  queryKey: readonly unknown[];
  filter: FindFilter;
  queryPage: (filter: FindFilter, context?: PageQueryContext) => Promise<PaginatedResponse<TItem>>;
  enabled?: boolean;
  chunkSize?: number;
  /**
   * Set while the total comes from a separate request and `queryPage` returns uncounted pages; `count` is
   * undefined until that request answers. Leave it out when the pages carry their own total. A paged list
   * whose separate request fails then fetches its page again with a count, and an infinite list counts from
   * its next chunk instead of restarting from the top. `fetchAllIds` needs a `queryPage` that counts.
   */
  separateTotal?: { count: number | undefined };
}

/** A page fetched without a count reports no total rather than `UNCOUNTED_TOTAL`. */
function pagedTotalCount(page: PaginatedResponse<unknown> | undefined) {
  return Math.max(0, page?.totalCount ?? 0);
}

export function useInfiniteListData<TItem extends { id: string | number }>({
  queryKey,
  filter,
  queryPage,
  enabled = true,
  chunkSize,
  separateTotal,
}: UseInfiniteListDataOptions<TItem>) {
  const infinitePageSize = filter.perPage === 0;
  const infiniteChunkSize = chunkSize && chunkSize > 0 ? chunkSize : 40;
  const infiniteFilterKey = useMemo(
    () => ({ ...filter, page: 1, perPage: infiniteChunkSize }),
    [filter, infiniteChunkSize],
  );

  const pageQuery = useQuery({
    queryKey: [...queryKey, "page", filter, ...(separateTotal ? ["uncounted"] : [])],
    queryFn: (context) => queryPage(filter, context),
    enabled: enabled && !infinitePageSize,
    placeholderData: keepPreviousData,
  });

  const infiniteQuery = usePaginatedInfiniteQuery<TItem>({
    queryKey: [...queryKey, "infinite", infiniteFilterKey],
    enabled: enabled && infinitePageSize,
    chunkSize: infiniteChunkSize,
    knownTotalCount: separateTotal?.count,
    queryFn: (page, perPage, context) => queryPage({ ...filter, page, perPage }, context),
  });

  const { fetchNextPage, hasNextPage, isFetchingNextPage, isPlaceholderData } = infiniteQuery;
  const loadMore = useCallback(() => {
    if (!isPlaceholderData && hasNextPage && !isFetchingNextPage) {
      void fetchNextPage();
    }
  }, [fetchNextPage, hasNextPage, isFetchingNextPage, isPlaceholderData]);

  const fetchAllIds = useCallback(() => fetchAllMatchingIds(filter, queryPage), [filter, queryPage]);

  const items = infinitePageSize ? infiniteQuery.items : (pageQuery.data?.items ?? []);
  const totalCount = infinitePageSize
    ? infiniteQuery.totalCount
    : (separateTotal?.count ?? pagedTotalCount(pageQuery.data));
  // No answer has counted the current list yet. A page kept on screen while its counted replacement loads is
  // still uncounted, so its total must not be read as an empty list.
  const totalCountUnknown = infinitePageSize
    ? separateTotal?.count === undefined &&
      (infiniteQuery.data?.pages ?? []).every((page) => page.totalCount === UNCOUNTED_TOTAL)
    : separateTotal
      ? separateTotal.count === undefined
      : pageQuery.data?.totalCount === UNCOUNTED_TOTAL;
  const isLoading = infinitePageSize ? infiniteQuery.isPending : pageQuery.isLoading;
  const loadError = infinitePageSize
    ? getLoadError(infiniteQuery.data, infiniteQuery.error)
    : getLoadError(pageQuery.data, pageQuery.error);
  const refetch = infinitePageSize ? infiniteQuery.refetch : pageQuery.refetch;
  const settledListKey = useSettledListKey(
    [...queryKey, filter],
    infinitePageSize ? infiniteQuery.isPlaceholderData : pageQuery.isPlaceholderData,
  );

  const infiniteScroll = infinitePageSize
    ? {
        hasNextPage: !infiniteQuery.isPlaceholderData && infiniteQuery.hasNextPage,
        isFetchingNextPage: infiniteQuery.isFetchingNextPage,
        onLoadMore: loadMore,
        loadedCount: infiniteQuery.loadedThroughCount,
        totalCount,
      }
    : undefined;

  return {
    infinitePageSize,
    items,
    totalCount,
    totalCountUnknown,
    isLoading,
    loadError,
    refetch,
    infiniteQuery,
    isPlaceholderData: infinitePageSize && infiniteQuery.isPlaceholderData,
    /** The items answer an earlier query (another filter, page or key) while the current one loads. */
    showsPreviousResults: infinitePageSize ? infiniteQuery.isPlaceholderData : pageQuery.isPlaceholderData,
    /** Whether an answer for the current settings exists yet, as opposed to the empty list shown before one. */
    hasData: infinitePageSize ? infiniteQuery.data != null : pageQuery.data != null,
    /**
     * The last request failed while earlier items are still shown, which `loadError` does not report. It
     * changes only with the error, so reading it adds no renders.
     */
    isRefetchError: infinitePageSize ? infiniteQuery.isRefetchError : pageQuery.isRefetchError,
    infiniteFilterKey,
    settledListKey,
    loadMore,
    infiniteScroll,
    fetchAllIds,
  };
}
