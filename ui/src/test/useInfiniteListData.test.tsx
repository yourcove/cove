import { hashKey, QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, renderHook, waitFor } from "@testing-library/react";
import type { ReactNode } from "react";
import { describe, expect, it, vi } from "vitest";
import { UNCOUNTED_TOTAL } from "../api/types";
import { useInfiniteListData } from "../hooks/useInfiniteListData";

function createWrapper(queryClient: QueryClient) {
  return function Wrapper({ children }: { children: ReactNode }) {
    return <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>;
  };
}

describe("useInfiniteListData", () => {
  it("uses a positive chunk size when the saved default page size is Infinite", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const queryPage = vi.fn().mockImplementation(async (filter) => ({
      items: [{ id: 1 }],
      totalCount: 1,
      page: filter.page,
      perPage: filter.perPage,
    }));

    const { result } = renderHook(
      () =>
        useInfiniteListData({
          queryKey: ["studios"],
          filter: { page: 1, perPage: 0 },
          chunkSize: 0,
          queryPage,
        }),
      { wrapper: createWrapper(queryClient) },
    );

    await waitFor(() => expect(result.current.items).toEqual([{ id: 1 }]));
    expect(queryPage).toHaveBeenCalledWith(expect.objectContaining({ page: 1, perPage: 40 }), expect.anything());
  });

  it("takes the total of uncounted pages from a separate request and counts again when that fails", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const page = (totalCount: number) => ({ items: [{ id: 1 }], totalCount, page: 1, perPage: 1 });
    const queryPage = vi.fn().mockResolvedValueOnce(page(UNCOUNTED_TOTAL)).mockResolvedValue(page(3));

    const { result, rerender } = renderHook(
      ({ separateTotal }: { separateTotal?: { count: number | undefined } }) =>
        useInfiniteListData({ queryKey: ["images"], filter: { page: 1, perPage: 1 }, queryPage, separateTotal }),
      {
        wrapper: createWrapper(queryClient),
        initialProps: { separateTotal: { count: undefined } } as { separateTotal?: { count: number | undefined } },
      },
    );
    await waitFor(() => expect(result.current.items).toEqual([{ id: 1 }]));
    expect(result.current.totalCount).toBe(0);

    rerender({ separateTotal: { count: 7 } });
    expect(result.current.totalCount).toBe(7);
    expect(queryPage).toHaveBeenCalledTimes(1);

    rerender({ separateTotal: undefined });
    await waitFor(() => expect(result.current.totalCount).toBe(3));
    expect(queryPage).toHaveBeenCalledTimes(2);
  });

  it("reports an infinite total as unknown until a chunk or the separate request counts it", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const queryPage = vi
      .fn()
      .mockResolvedValueOnce({ items: [{ id: 1 }], totalCount: UNCOUNTED_TOTAL, page: 1, perPage: 1 })
      .mockResolvedValue({ items: [{ id: 2 }], totalCount: 3, page: 2, perPage: 1 });
    const { result, rerender } = renderHook(
      ({ separateTotal }: { separateTotal?: { count: number | undefined } }) =>
        useInfiniteListData({
          queryKey: ["images"],
          filter: { page: 1, perPage: 0 },
          chunkSize: 1,
          queryPage,
          separateTotal,
        }),
      {
        wrapper: createWrapper(queryClient),
        initialProps: { separateTotal: { count: undefined } } as { separateTotal?: { count: number | undefined } },
      },
    );
    await waitFor(() => expect(result.current.items).toEqual([{ id: 1 }]));
    expect(result.current.totalCountUnknown).toBe(true);

    rerender({ separateTotal: { count: 7 } });
    expect(result.current.totalCountUnknown).toBe(false);

    // The separate request failed: the total stays unknown until the next chunk brings a count.
    rerender({ separateTotal: undefined });
    expect(result.current.totalCountUnknown).toBe(true);
    act(() => result.current.loadMore());
    await waitFor(() => expect(result.current.totalCount).toBe(3));
    expect(result.current.totalCountUnknown).toBe(false);
  });

  it("moves the settled list key to a new page only once that page's data arrives", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    let releaseSecondPage: () => void = () => {};
    const queryPage = vi.fn().mockImplementation((filter) => {
      const response = { items: [{ id: filter.page }], totalCount: 2, page: filter.page, perPage: filter.perPage };
      if (filter.page === 1) return Promise.resolve(response);
      return new Promise((resolve) => {
        releaseSecondPage = () => resolve(response);
      });
    });

    const { result, rerender } = renderHook(
      ({ page }: { page: number }) =>
        useInfiniteListData({ queryKey: ["videos"], filter: { page, perPage: 1 }, queryPage }),
      { wrapper: createWrapper(queryClient), initialProps: { page: 1 } },
    );
    await waitFor(() => expect(result.current.items).toEqual([{ id: 1 }]));
    const firstPageKey = result.current.settledListKey;

    // While page 2 loads, page 1 stays on screen as a placeholder and still owns the key.
    rerender({ page: 2 });
    await waitFor(() => expect(queryPage).toHaveBeenCalledTimes(2));
    expect(result.current.items).toEqual([{ id: 1 }]);
    expect(result.current.settledListKey).toBe(firstPageKey);

    releaseSecondPage();
    await waitFor(() => expect(result.current.items).toEqual([{ id: 2 }]));
    expect(result.current.settledListKey).toBe(hashKey(["videos", { page: 2, perPage: 1 }]));
  });

  it("moves the settled list key to a new infinite list only once its first chunk arrives", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    let releaseSecondList: () => void = () => {};
    const queryPage = vi.fn().mockImplementation((filter) => {
      const response = { items: [{ id: filter.q === "first" ? 1 : 2 }], totalCount: 1, page: 1, perPage: 1 };
      if (filter.q === "first") return Promise.resolve(response);
      return new Promise((resolve) => {
        releaseSecondList = () => resolve(response);
      });
    });

    const { result, rerender } = renderHook(
      ({ q }: { q: string }) =>
        useInfiniteListData({ queryKey: ["videos"], filter: { q, page: 1, perPage: 0 }, queryPage }),
      { wrapper: createWrapper(queryClient), initialProps: { q: "first" } },
    );
    await waitFor(() => expect(result.current.items).toEqual([{ id: 1 }]));
    const firstListKey = result.current.settledListKey;

    rerender({ q: "second" });
    await waitFor(() => expect(queryPage).toHaveBeenCalledTimes(2));
    expect(result.current.items).toEqual([{ id: 1 }]);
    expect(result.current.settledListKey).toBe(firstListKey);

    releaseSecondList();
    await waitFor(() => expect(result.current.items).toEqual([{ id: 2 }]));
    expect(result.current.settledListKey).toBe(hashKey(["videos", { q: "second", page: 1, perPage: 0 }]));
  });
});
