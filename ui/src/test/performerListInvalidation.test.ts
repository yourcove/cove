import { QueryClient, QueryObserver } from "@tanstack/react-query";
import { describe, expect, it, vi } from "vitest";
import { markPerformerListsStale } from "../components/performerListInvalidation";

describe("markPerformerListsStale", () => {
  it("marks every performer list as out of date without loading a mounted query again", () => {
    const client = new QueryClient();
    const lists = [
      ["performers", { page: 1 }],
      ["studio-performers", 8, false, {}],
      ["tag-performers", 5, {}, false],
    ];
    for (const queryKey of lists) client.setQueryData(queryKey, { items: [] });
    client.setQueryData(["performer", 3], {});
    const queryFn = vi.fn(async () => []);
    client.setQueryData(["performers", "all"], []);
    const unsubscribe = new QueryObserver(client, {
      queryKey: ["performers", "all"],
      queryFn,
      staleTime: 60000,
    }).subscribe(() => {});

    markPerformerListsStale(client);

    for (const queryKey of lists) expect(client.getQueryState(queryKey)?.isInvalidated).toBe(true);
    expect(client.getQueryState(["performer", 3])?.isInvalidated).toBe(false);
    expect(queryFn).not.toHaveBeenCalled();
    unsubscribe();
    client.clear();
  });
});
