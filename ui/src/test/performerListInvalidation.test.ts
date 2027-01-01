import { QueryClient, QueryObserver, type QueryKey } from "@tanstack/react-query";
import { describe, expect, it, vi } from "vitest";
import { markPerformerListsStale } from "../components/performerListInvalidation";

describe("markPerformerListsStale", () => {
  it("marks every performer list as out of date and leaves other queries alone", () => {
    const client = new QueryClient();
    const lists: QueryKey[] = [
      ["performers", { page: 1 }],
      ["studio-performers", 8, false, {}],
      ["tag-performers", 5, {}, false],
      ["front-page-saved", 2],
    ];
    for (const queryKey of lists) client.setQueryData(queryKey, { items: [] });
    client.setQueryData(["performer", 3], {});

    markPerformerListsStale(client);

    for (const queryKey of lists) expect(client.getQueryState(queryKey)?.isInvalidated).toBe(true);
    expect(client.getQueryState(["performer", 3])?.isInvalidated).toBe(false);
    client.clear();
  });

  it("loads a list on screen again, but not the performer names of the filter chips", async () => {
    const client = new QueryClient();
    const mount = (queryKey: QueryKey) => {
      const queryFn = vi.fn(async () => []);
      client.setQueryData(queryKey, []);
      new QueryObserver(client, { queryKey, queryFn, staleTime: 60000 }).subscribe(() => {});
      return queryFn;
    };
    const list = mount(["performers", { page: 1 }]);
    const chips = mount(["performers", "all"]);

    markPerformerListsStale(client);

    await vi.waitFor(() => expect(list).toHaveBeenCalledTimes(1));
    expect(chips).not.toHaveBeenCalled();
    client.clear();
  });
});
