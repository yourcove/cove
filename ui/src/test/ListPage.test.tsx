import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { ListPage } from "../components/ListPage";
import { formatFilterChipValue, formatRemoteIdFilterChipValue } from "../components/ActiveObjectFilterChips";
import { PERFORMER_CRITERIA, TAG_CRITERIA, VIDEO_CRITERIA } from "../components/filterCriteriaCatalogs";
import type { CriterionDefinition } from "../components/filterCriteriaTypes";
import { getEntityCardMinWidthPx } from "../hooks/useEntityCardSize";
import { customFieldDefinitionsQueryKey } from "../hooks/useCustomFieldDefinitions";
import { RouteRegistryProvider } from "../router/RouteRegistry";

const appConfigMock = vi.hoisted(() => ({ optional: undefined as any }));

vi.mock("../state/AppConfigContext", () => ({
  useSfwMode: () => false,
  useAppConfig: () => ({ config: { ui: { keybindingOverrides: {} } } }),
  useOptionalAppConfig: () => appConfigMock.optional,
}));

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ user: null }),
}));

const storage = new Map<string, string>();

beforeEach(() => {
  appConfigMock.optional = undefined;
  storage.clear();
  window.history.replaceState(null, "", "/");
  Object.defineProperty(window, "localStorage", {
    configurable: true,
    value: {
      getItem: (key: string) => storage.get(key) ?? null,
      setItem: (key: string, value: string) => {
        storage.set(key, value);
      },
      removeItem: (key: string) => {
        storage.delete(key);
      },
    },
  });
});

describe("ListPage active filter chips", () => {
  it("adds saved conditions to the current editor and keeps edits independent of their sources", async () => {
    const client = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity, retry: false } } });
    const user = userEvent.setup();
    const title = { titleCriterion: { value: "sample", modifier: "INCLUDES" } };
    const resolution = { resolutionCriterion: { value: 1080, modifier: "LESS_THAN" } };
    const base = { organizedCriterion: { value: true } };
    const filters = [title, resolution].map((value, index) => ({
      id: index + 1,
      mode: "videos",
      name: ["Title rule", "Size rule"][index],
      objectFilter: JSON.stringify(value),
    }));
    client.setQueryData(["saved-filters", "videos"], filters);
    const change = vi.fn();
    const page = (objectFilter: Record<string, unknown>) => (
      <QueryClientProvider client={client}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filterMode="videos"
            filter={{ page: 2, q: "current" }}
            totalCount={50}
            isLoading={false}
            onFilterChange={vi.fn()}
            onObjectFilterChange={change}
            objectFilter={objectFilter}
            criteriaDefinitions={VIDEO_CRITERIA}
            supportsFilterExpressions
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>
    );
    const { rerender } = render(page(base));
    const click = async (name: string | RegExp) => user.click(await screen.findByRole("button", { name }));
    await click("Saved filters");
    await click('Add "Title rule" to combination');
    await click('Add "Size rule" to combination');
    await click("Apply");
    expect(change).toHaveBeenLastCalledWith({ ...base, ...title, ...resolution });
    rerender(page(change.mock.lastCall![0]));
    await click(/^Filters, 3 active/);
    const dialog = within(screen.getByRole("dialog", { name: "Filters" }));
    expect(dialog.getByRole("tab", { name: /Resolution/ })).toBeInTheDocument();
    await user.click(dialog.getByRole("tab", { name: /^Title/ }));
    const input = dialog.getByDisplayValue("sample");
    await user.clear(input);
    await user.type(input, "edited");
    await click("Apply");
    expect(change).toHaveBeenLastCalledWith({
      ...base,
      ...resolution,
      titleCriterion: { value: "edited", modifier: "INCLUDES" },
    });
    expect(client.getQueryData(["saved-filters", "videos"])).toEqual(filters);
  });
  it("stages named filters, previews the latest definitions and removes one group without changing the others", async () => {
    const client = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity, retry: false } } });
    const filters = [
      {
        id: 1,
        mode: "videos",
        name: "Cast",
        objectFilter: '{"rating":3}',
        findFilter: '{"sort":"date"}',
        uiOptions: '{"displayMode":"list"}',
      },
      { id: 2, mode: "videos", name: "Format", objectFilter: '{"rating":5}' },
    ];
    const key = ["saved-filters", "videos"];
    client.setQueryData(key, filters);
    const user = userEvent.setup();
    const onFilterChange = vi.fn(),
      onObjectFilterChange = vi.fn(),
      onDisplayModeChange = vi.fn(),
      previewCount = vi.fn().mockResolvedValue(17);
    const filter = { page: 2, perPage: 40, q: "current", sort: "title" };
    const base = { organizedCriterion: { value: true } };
    const page = (objectFilter: Record<string, unknown>) => (
      <QueryClientProvider client={client}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filterMode="videos"
            filter={filter}
            totalCount={120}
            isLoading={false}
            onFilterChange={onFilterChange}
            onObjectFilterChange={onObjectFilterChange}
            onDisplayModeChange={onDisplayModeChange}
            objectFilter={objectFilter}
            criteriaDefinitions={VIDEO_CRITERIA}
            supportsFilterExpressions
            previewCount={previewCount}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>
    );
    const { rerender } = render(page(base));
    const click = async (name: string) => user.click(await screen.findByRole("button", { name }));
    await click("Saved filters");
    await click('Add "Cast" to combination');
    await click("Cancel");
    expect(onObjectFilterChange).not.toHaveBeenCalled();
    await click('Add "Cast" to combination');
    await click('Add "Format" to combination');
    await user.selectOptions(screen.getByRole("combobox", { name: "Combine included filters" }), "any");
    act(() => {
      client.setQueryData(key, [{ ...filters[0], name: "Updated", objectFilter: '{"rating":4}' }, filters[1]]);
    });
    expect(await screen.findByText("17 matches", {}, { timeout: 2500 })).toBeInTheDocument();
    expect(onObjectFilterChange).not.toHaveBeenCalled();
    await click("Apply");
    const combined = onObjectFilterChange.mock.lastCall![0];
    expect(combined).toEqual(previewCount.mock.lastCall![0]);
    expect(combined).toMatchObject({
      ...base,
      _filterExpression: {
        operator: "AND",
        children: [
          {
            group: {
              operator: "OR",
              children: [
                { group: { children: [{ filter: { rating: 4 } }] } },
                { group: { children: [{ filter: { rating: 5 } }] } },
              ],
            },
          },
        ],
      },
    });
    expect(onFilterChange).toHaveBeenLastCalledWith({ ...filter, page: 1 });
    expect(onDisplayModeChange).not.toHaveBeenCalled();
    rerender(page(combined));
    await click("Remove filter: Updated");
    const remaining = onObjectFilterChange.mock.lastCall![0];
    expect(remaining._filterExpression.children[0].group.children).toEqual([
      combined._filterExpression.children[0].group.children[1],
    ]);
    rerender(page(remaining));
    await click("Remove filter: Format");
    expect(onObjectFilterChange).toHaveBeenLastCalledWith(base);

    rerender(page(combined));
    await click("Saved filters");
    await click("Edit combination");
    await user.selectOptions(screen.getByRole("combobox", { name: "Combine included filters" }), "any");
    await click('Exclude "Format"');
    await click("Apply");
    const edited = onObjectFilterChange.mock.lastCall![0];
    expect(edited._filterExpression.children).toMatchObject([
      { group: { operator: "OR", children: [{ group: { _savedFilter: { id: 1 } } }] } },
      { group: { operator: "NOT", children: [{ group: { _savedFilter: { id: 2 } } }] } },
    ]);
    rerender(page(edited));
    await click("Saved filters");
    await click("Edit combination");
    expect(screen.getByRole("combobox", { name: "Combine included filters" })).toHaveValue("any");
    await click('Include "Format"');
    await click("Apply");
    expect(onObjectFilterChange.mock.lastCall![0]._filterExpression.children[0].group.children).toHaveLength(2);
  });
  it.each(["pending", "error", "legacy loading"] as const)(
    "ignores repeated pagination input during %s and resumes when results arrive",
    (state) => {
      const queryClient = new QueryClient();
      const onFilterChange = vi.fn();
      const renderPage = (ready: boolean) => (
        <QueryClientProvider client={queryClient}>
          <RouteRegistryProvider>
            <ListPage
              title="Videos"
              filter={{ page: 12, perPage: 40 }}
              onFilterChange={onFilterChange}
              totalCount={ready ? 800 : 0}
              isLoading={!ready && state === "legacy loading"}
              loadState={
                ready
                  ? { status: "success", data: {} }
                  : state === "legacy loading"
                    ? undefined
                    : state === "error"
                      ? { status: "error", error: new Error("Request failed") }
                      : { status: "pending" }
              }
            >
              <div>content</div>
            </ListPage>
          </RouteRegistryProvider>
        </QueryClientProvider>
      );
      const { rerender } = render(renderPage(true));
      fireEvent.keyDown(window, { key: "ArrowRight" });
      expect(onFilterChange).toHaveBeenLastCalledWith({ page: 13, perPage: 40 });
      onFilterChange.mockClear();

      rerender(renderPage(false));
      for (let i = 0; i < 5; i++) {
        fireEvent.keyDown(window, { key: "ArrowRight", repeat: true });
      }
      fireEvent.keyDown(window, { key: "ArrowLeft" });
      expect(onFilterChange).not.toHaveBeenCalled();

      rerender(renderPage(true));
      fireEvent.keyDown(window, { key: "ArrowRight", repeat: true });
      expect(onFilterChange).toHaveBeenLastCalledWith({ page: 13, perPage: 40 });
      fireEvent.keyDown(window, { key: "ArrowLeft" });
      expect(onFilterChange).toHaveBeenLastCalledWith({ page: 11, perPage: 40 });
    },
  );

  it("shows a flag and display name for a recognized country filter", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(
      ["performer-country-options"],
      [{ value: "CZ", code: "CZ", name: "Czechia", performerCount: 1, isCustom: false }],
    );

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Performers"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={PERFORMER_CRITERIA}
            objectFilter={{ countryCriterion: { value: "CZ", modifier: "EQUALS" } }}
            onObjectFilterChange={vi.fn()}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    const chip = screen.getByRole("button", { name: "Edit filter: Country" });
    expect(chip).toHaveTextContent("Country:=🇨🇿Czechia");
    expect(chip).not.toHaveTextContent("CZ");
    expect(chip).not.toHaveAttribute("title");
    expect(await screen.findByTitle("Czechia (CZ)")).toBeInTheDocument();
  });

  it.each([
    [{ value: "Atlantis", modifier: "EQUALS" }, "=Atlantis", "Atlantis"],
    [{ modifier: "IS_NULL" }, "Is Null", "Is Null"],
  ])("keeps country filter fallback %s readable and titled", (countryCriterion, text, title) => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(["performer-country-options"], []);

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Performers"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={PERFORMER_CRITERIA}
            objectFilter={{ countryCriterion }}
            onObjectFilterChange={vi.fn()}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    const chip = screen.getByRole("button", { name: "Edit filter: Country" });
    expect(chip).toHaveTextContent(`Country:${text}`);
    expect(chip).not.toHaveAttribute("title");
    expect(screen.getByTitle(title)).toBeInTheDocument();
  });

  it("keeps the top-level wall size control mapped to wall columns", () => {
    const queryClient = new QueryClient();
    const onWallColumnCountChange = vi.fn();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            displayMode="wall"
            wallColumnCount={5}
            onWallColumnCountChange={onWallColumnCountChange}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    const slider = screen.getByRole("slider", { name: "Wall card size" });
    expect(slider).toHaveValue("5");
    expect(screen.getByText("5 cols")).toBeInTheDocument();

    fireEvent.change(slider, { target: { value: "8" } });

    expect(onWallColumnCountChange).toHaveBeenCalledWith(2);
  });

  it("does not present a pending collection as empty", () => {
    const queryClient = new QueryClient();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            loadState={{ status: "pending" }}
          >
            <div>empty collection content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(screen.getByRole("status", { name: "Loading Videos" })).toBeInTheDocument();
    expect(screen.getByText("Loading…")).toBeInTheDocument();
    expect(screen.queryByText("0 items")).not.toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Videos" })).toBeInTheDocument();
    expect(screen.getByRole("textbox", { name: "Search list" })).toBeInTheDocument();
    expect(screen.queryByText("empty collection content")).not.toBeInTheDocument();
  });

  it("formats the visible range with the same digit grouping as the total", () => {
    const queryClient = new QueryClient();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1000, perPage: 28 }}
            onFilterChange={vi.fn()}
            totalCount={30606}
            loadState={{ status: "success", data: {} }}
          >
            <div>collection content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(
      screen.getByText(`${(27973).toLocaleString()}-${(28000).toLocaleString()} of ${(30606).toLocaleString()}`),
    ).toBeInTheDocument();
  });

  it("withholds a loaded count while related summary metadata is still loading", () => {
    const queryClient = new QueryClient();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={81}
            loadState={{ status: "success", data: {} }}
            summaryLoading
            metadataByline={<span>Calculating…</span>}
          >
            <div>collection content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(screen.getByText("Loading…")).toBeInTheDocument();
    expect(screen.queryByText("Calculating…")).not.toBeInTheDocument();
    expect(screen.queryByText("1-40 of 81")).not.toBeInTheDocument();
    expect(screen.getByText("collection content")).toBeInTheDocument();
  });

  it("withholds loaded summary metadata while the count is still loading and reveals both together", () => {
    const queryClient = new QueryClient();
    const renderListPage = (loadState: { status: "success"; data: unknown } | { status: "pending" }) => (
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={loadState.status === "success" ? 81 : 0}
            loadState={loadState}
            metadataByline={<span>12h · 3 GB</span>}
          >
            <div>collection content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>
    );

    const { rerender } = render(renderListPage({ status: "pending" }));

    expect(screen.getByText("Loading…")).toBeInTheDocument();
    expect(screen.queryByText("12h · 3 GB")).not.toBeInTheDocument();

    rerender(renderListPage({ status: "success", data: {} }));

    expect(screen.queryByText("Loading…")).not.toBeInTheDocument();
    expect(screen.getByText("1-40 of 81")).toBeInTheDocument();
    expect(screen.getByText("12h · 3 GB")).toBeInTheDocument();
  });

  // The Videos list takes its total from the aggregate request, which can settle after the page. A total
  // that has not arrived yet must not clamp a deep page back to the first one.
  it("keeps the requested page while a separately loaded total is pending", () => {
    const queryClient = new QueryClient();
    const onFilterChange = vi.fn();
    const renderListPage = (totalCount: number, totalCountPending: boolean) => (
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 5, perPage: 40 }}
            onFilterChange={onFilterChange}
            totalCount={totalCount}
            summaryLoading={totalCountPending}
            totalCountPending={totalCountPending}
            loadState={{ status: "success", data: {} }}
          >
            <div>collection content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>
    );

    const { rerender } = render(renderListPage(0, true));
    expect(onFilterChange).not.toHaveBeenCalled();
    fireEvent.keyDown(window, { key: "ArrowRight" });
    expect(onFilterChange).not.toHaveBeenCalled();

    rerender(renderListPage(400, false));
    expect(onFilterChange).not.toHaveBeenCalled();
    expect(screen.getByText("161-200 of 400")).toBeInTheDocument();
    fireEvent.keyDown(window, { key: "ArrowRight" });
    expect(onFilterChange).toHaveBeenLastCalledWith({ page: 6, perPage: 40 });
    onFilterChange.mockClear();

    rerender(renderListPage(80, false));
    expect(onFilterChange).toHaveBeenCalledWith({ page: 2, perPage: 40 });
  });

  it("keeps the focused search control mounted while collection results become pending", () => {
    const queryClient = new QueryClient();
    const renderListPage = (loadState: { status: "success"; data: unknown } | { status: "pending" }) => (
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={81}
            loadState={loadState}
          >
            <div>collection content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>
    );

    const { rerender } = render(renderListPage({ status: "success", data: {} }));
    const search = screen.getByRole("textbox", { name: "Search list" });
    search.focus();

    rerender(renderListPage({ status: "pending" }));

    expect(screen.getByRole("textbox", { name: "Search list" })).toBe(search);
    expect(search).toHaveFocus();
    expect(screen.queryByRole("status", { name: "Loading Videos" })).not.toBeInTheDocument();
    expect(screen.getAllByRole("button", { name: "Next page" })).toHaveLength(2);
    expect(screen.getByText("collection content")).toBeInTheDocument();
  });

  it("keeps the top pager mounted with the last known page count while results are pending", () => {
    const queryClient = new QueryClient();
    const renderListPage = (
      loadState: { status: "success"; data: unknown } | { status: "pending" },
      totalCount: number,
    ) => (
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 2, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={totalCount}
            loadState={loadState}
          >
            <div>collection content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>
    );

    const { rerender } = render(renderListPage({ status: "success", data: {} }, 81));
    const [topNextPage] = screen.getAllByRole("button", { name: "Next page" });
    expect(screen.getAllByRole("button", { name: "Page 3" })).toHaveLength(2);

    rerender(renderListPage({ status: "pending" }, 0));

    expect(screen.getAllByRole("button", { name: "Next page" })[0]).toBe(topNextPage);
    expect(screen.getAllByRole("button", { name: "Page 3" })).toHaveLength(2);
    expect(screen.getAllByRole("button", { name: "Page 2" })[0]).toHaveAttribute("aria-current", "page");

    rerender(renderListPage({ status: "success", data: {} }, 41));

    expect(screen.getAllByRole("button", { name: "Next page" })[0]).toBe(topNextPage);
    expect(screen.queryByRole("button", { name: "Page 3" })).not.toBeInTheDocument();
  });

  it("keeps the total count and byline while a page change is pending and moves only the item range", () => {
    const queryClient = new QueryClient();
    const renderListPage = (
      loadState: { status: "success"; data: unknown } | { status: "pending" },
      page: number,
      totalCount: number,
    ) => (
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={totalCount}
            loadState={loadState}
            metadataByline={<span>12h · 3 GB</span>}
          >
            <div>collection content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>
    );

    const { rerender } = render(renderListPage({ status: "success", data: {} }, 1, 81));
    const byline = screen.getByText("12h · 3 GB");
    expect(screen.getByText("1-40 of 81")).toBeInTheDocument();

    rerender(renderListPage({ status: "pending" }, 2, 0));

    expect(screen.getByText("41-80 of 81")).toBeInTheDocument();
    expect(screen.queryByText("Loading…")).not.toBeInTheDocument();
    expect(screen.getByText("12h · 3 GB")).toBe(byline);

    rerender(renderListPage({ status: "success", data: {} }, 2, 81));

    expect(screen.getByText("41-80 of 81")).toBeInTheDocument();
  });

  it("shows the loading label and hides the pager while a changed filter loads its own count", () => {
    const queryClient = new QueryClient();
    const renderListPage = (
      loadState: { status: "success"; data: unknown } | { status: "pending" },
      q: string | undefined,
      totalCount: number,
    ) => (
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40, q }}
            onFilterChange={vi.fn()}
            totalCount={totalCount}
            loadState={loadState}
          >
            <div>collection content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>
    );

    const { rerender } = render(renderListPage({ status: "success", data: {} }, undefined, 81));
    expect(screen.getByText("1-40 of 81")).toBeInTheDocument();

    rerender(renderListPage({ status: "pending" }, "summer", 0));

    expect(screen.getByText("Loading…")).toBeInTheDocument();
    expect(screen.getByRole("status", { name: "Loading Videos" })).toBeInTheDocument();
    expect(screen.queryByText("collection content")).not.toBeInTheDocument();
    expect(screen.queryByText("1-40 of 81")).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Next page" })).not.toBeInTheDocument();

    rerender(renderListPage({ status: "success", data: {} }, "summer", 12));

    expect(screen.getByText("1-12 of 12")).toBeInTheDocument();
  });

  it("keeps the previous items on screen until the next page has loaded", () => {
    const queryClient = new QueryClient();
    const renderListPage = (
      loadState: { status: "success"; data: unknown } | { status: "pending" },
      page: number,
      totalCount: number,
      content: string,
    ) => (
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={totalCount}
            loadState={loadState}
          >
            <div>{content}</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>
    );

    const { rerender, container } = render(renderListPage({ status: "success", data: {} }, 1, 81, "page 1 items"));
    const firstPageItems = screen.getByText("page 1 items");

    rerender(renderListPage({ status: "pending" }, 2, 0, "empty placeholder"));

    expect(screen.getByText("page 1 items")).toBe(firstPageItems);
    expect(screen.queryByText("empty placeholder")).not.toBeInTheDocument();
    expect(screen.queryByRole("status", { name: "Loading Videos" })).not.toBeInTheDocument();
    expect(screen.getByRole("status", { name: "Loading Videos page 2" })).toHaveClass("sr-only");
    expect(container.querySelector(".list-page-content")).toHaveAttribute("aria-busy", "true");

    rerender(renderListPage({ status: "success", data: {} }, 2, 81, "page 2 items"));

    expect(screen.getByText("page 2 items")).toBeInTheDocument();
    expect(screen.queryByText("page 1 items")).not.toBeInTheDocument();
    expect(screen.queryByRole("status")).not.toBeInTheDocument();
    expect(container.querySelector(".list-page-content")).not.toHaveAttribute("aria-busy");
  });

  it("treats a rebuilt filter with the same content as the same list", () => {
    const queryClient = new QueryClient();
    const renderListPage = (
      loadState: { status: "success"; data: unknown } | { status: "pending" },
      page: number,
      totalCount: number,
    ) => (
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page, perPage: 40, q: "summer", sort: "title" }}
            onFilterChange={vi.fn()}
            totalCount={totalCount}
            loadState={loadState}
          >
            <div>collection content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>
    );

    const { rerender } = render(renderListPage({ status: "success", data: {} }, 1, 81));

    rerender(renderListPage({ status: "pending" }, 2, 0));

    expect(screen.getByText("41-80 of 81")).toBeInTheDocument();
    expect(screen.queryByText("Loading…")).not.toBeInTheDocument();
  });

  it("falls back to the loading state when the requested page is beyond the last known count", () => {
    const queryClient = new QueryClient();
    const renderListPage = (
      loadState: { status: "success"; data: unknown } | { status: "pending" },
      page: number,
      totalCount: number,
    ) => (
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={totalCount}
            loadState={loadState}
          >
            <div>collection content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>
    );

    const { rerender } = render(renderListPage({ status: "success", data: {} }, 1, 81));

    rerender(renderListPage({ status: "pending" }, 10, 0));

    expect(screen.getByText("Loading…")).toBeInTheDocument();
    expect(screen.getByRole("status", { name: "Loading Videos" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Next page" })).not.toBeInTheDocument();
  });

  it("lays the toolbar out as title, controls and operations sections", () => {
    const queryClient = new QueryClient();
    const { container } = render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={81}
            loadState={{ status: "success", data: {} }}
            sortOptions={[{ value: "title", label: "Title" }]}
            onNew={vi.fn()}
          >
            <div>collection content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    const toolbar = container.querySelector(".list-page-toolbar");
    const [title, controls, operations] = Array.from(toolbar?.children ?? []);

    expect(toolbar).toHaveClass("lg:flex-nowrap");
    expect(title).toHaveClass("list-page-title-group", "basis-full", "lg:flex-1", "lg:basis-0", "lg:min-w-[12rem]");
    expect(title).toContainElement(screen.getByText("1-40 of 81"));
    expect(controls).toHaveClass(
      "list-page-controls",
      "flex-wrap",
      "min-w-0",
      "flex-1",
      "max-sm:contents",
      "lg:flex-initial",
    );
    expect(controls).toContainElement(screen.getByRole("textbox", { name: "Search list" }));
    expect(operations).toHaveClass("list-page-operations", "justify-end", "lg:flex-1", "lg:basis-0", "lg:min-w-fit");
    expect(operations).toContainElement(screen.getByRole("button", { name: "+ New" }));
    expect(screen.getByRole("textbox", { name: "Search list" })).toHaveClass("min-h-11", "sm:min-h-9");
    expect(screen.getByRole("button", { name: "+ New" })).toHaveClass("min-h-11", "sm:min-h-9");
    expect(toolbar?.children).toHaveLength(3);
  });

  it("does not show a pager before the first result count arrives", () => {
    const queryClient = new QueryClient();
    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            loadState={{ status: "pending" }}
          >
            <div>collection content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(screen.getByRole("status", { name: "Loading Videos" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Next page" })).not.toBeInTheDocument();
  });

  it("returns to the last valid page when refreshed results remove the current page", async () => {
    const queryClient = new QueryClient();
    const onFilterChange = vi.fn();
    const renderListPage = (totalCount: number) => (
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 2, perPage: 40 }}
            onFilterChange={onFilterChange}
            totalCount={totalCount}
            isLoading={false}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>
    );

    const { rerender } = render(renderListPage(41));

    expect(onFilterChange).not.toHaveBeenCalled();

    rerender(renderListPage(40));

    await waitFor(() => expect(onFilterChange).toHaveBeenCalledWith({ page: 1, perPage: 40 }));
  });

  it.each([
    [
      "configured service names",
      { value: "HTTPS://SERVICE.EXAMPLE/GRAPHQL", modifier: "EQUALS" },
      [{ endpoint: "https://service.example/graphql", name: "Named Service" }],
      "Named Service = remote-123",
    ],
    ["any-service labels", undefined, [], "Any metadata service = remote-123"],
    [
      "unconfigured endpoint fallbacks",
      { value: "https://retired.example/graphql", modifier: "EQUALS" },
      [],
      "https://retired.example/graphql (unconfigured) = remote-123",
    ],
  ] as const)("formats Remote ID with %s", (_caseName, endpointCriterion, metadataServers, expected) => {
    expect(
      formatRemoteIdFilterChipValue(
        { value: "remote-123", modifier: "EQUALS" },
        endpointCriterion,
        metadataServers.map((server) => ({ ...server, apiKey: "", maxRequestsPerMinute: 0 })),
      ),
    ).toBe(expected);
  });

  it("groups Remote ID value and metadata service into one removable chip", async () => {
    const user = userEvent.setup();
    const onObjectFilterChange = vi.fn();
    appConfigMock.optional = {
      config: {
        ui: { ratingSystemOptions: { type: "stars", starPrecision: "full" } },
        scraping: {
          metadataServers: [
            { endpoint: "https://service.example/graphql", name: "Named Service", apiKey: "", maxRequestsPerMinute: 0 },
          ],
        },
      },
    };

    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{
              remoteIdValueCriterion: { value: "remote-123", modifier: "EQUALS" },
              remoteIdCriterion: { value: "https://service.example/graphql", modifier: "EQUALS" },
            }}
            onObjectFilterChange={onObjectFilterChange}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    const chip = screen.getByRole("button", { name: "Edit filter: Remote ID" });
    expect(chip).toHaveTextContent("Remote ID:Named Service = remote-123");
    expect(screen.getAllByRole("button", { name: "Edit filter: Remote ID" })).toHaveLength(1);
    expect(screen.getByRole("button", { name: "Filters, 1 active" })).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Remove filter: Remote ID" }));
    expect(onObjectFilterChange).toHaveBeenCalledWith({});
  });

  it("opens and removes one parameter inside a related-performer filter group", async () => {
    const user = userEvent.setup();
    const onObjectFilterChange = vi.fn();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
    queryClient.setQueryData(["saved-filters", "performers"], []);
    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{
              performerFilterCriterion: {
                findFilter: { q: "example" },
                objectFilter: {
                  favoriteCriterion: { value: true },
                  ratingCriterion: { value: 100, modifier: "EQUALS" },
                },
              },
            }}
            onObjectFilterChange={onObjectFilterChange}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    const group = screen.getByRole("group", { name: "Related Performers filters" });
    expect(group.querySelectorAll(".lucide-users")).toHaveLength(3);
    await user.click(screen.getByRole("button", { name: "Edit performer filter: Favorite" }));
    expect(screen.getByRole("dialog", { name: "Filters / Related Performers" })).toBeInTheDocument();
    expect(screen.getByRole("tabpanel", { name: "Favorite" })).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Cancel" }));
    await user.click(screen.getByRole("button", { name: "Filters, 1 active" }));
    const rootDialog = screen.getByRole("dialog", { name: "Filters" });
    expect(rootDialog).toBeInTheDocument();
    expect(within(rootDialog).getByRole("group", { name: "Related Performers filters" })).toBeInTheDocument();
    expect(screen.queryByRole("dialog", { name: "Filters / Related Performers" })).not.toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Cancel" }));
    await user.click(screen.getByRole("button", { name: "Remove performer filter: Favorite" }));
    expect(onObjectFilterChange).toHaveBeenCalledWith({
      performerFilterCriterion: {
        findFilter: { q: "example" },
        objectFilter: { ratingCriterion: { value: 100, modifier: "EQUALS" } },
      },
    });
  });

  it("shows flat AND conditions as individual chips and opens a condition directly", async () => {
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{
              _filterExpression: {
                operator: "AND",
                children: [
                  {
                    filter: {
                      performerFilterCriterion: {
                        objectFilter: {
                          genderCriterion: {
                            value: "^(?:Male)$",
                            modifier: "MATCHES_REGEX",
                            _selectedValues: ["Male"],
                          },
                        },
                        ageAtHostDateCriterion: { modifier: "BETWEEN", value: 20, value2: 30 },
                      },
                    },
                  },
                  {
                    filter: {
                      performerFilterCriterion: {
                        objectFilter: {
                          genderCriterion: {
                            value: "^(?:Female)$",
                            modifier: "MATCHES_REGEX",
                            _selectedValues: ["Female"],
                          },
                        },
                        ageAtHostDateCriterion: { modifier: "BETWEEN", value: 30, value2: 40 },
                      },
                    },
                  },
                  { filter: { performerCountCriterion: { modifier: "EQUALS", value: 2 } } },
                ],
              },
            }}
            onObjectFilterChange={vi.fn()}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(document.querySelector('[data-filter-operator="AND"]')).not.toBeInTheDocument();
    expect(screen.getByText("Male")).toBeInTheDocument();
    expect(screen.getByText("Between 20 and 30")).toBeInTheDocument();
    expect(screen.getByText("Female")).toBeInTheDocument();
    expect(screen.getByText("Between 30 and 40")).toBeInTheDocument();
    const performerChips = screen.getAllByRole("button", { name: "Edit filter: Related Performers" });
    expect(performerChips).toHaveLength(2);
    const ageChip = screen.getByRole("button", { name: "Edit performer filter: Age (then) Between 20 and 30" });
    expect(ageChip).toHaveClass("border");
    const performerCountChip = screen.getByRole("button", {
      name: "Edit filter: Performer Count. Performer Count = 2",
    });
    expect(performerCountChip).toHaveTextContent("Performer Count:= 2");
    expect(performerCountChip.textContent?.match(/Performer Count/g)).toHaveLength(1);
    fireEvent.click(ageChip);
    expect(screen.getByRole("dialog", { name: "Edit Related Performers condition" })).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Age (then)" })).toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole("button", { name: "Between", pressed: true })).toHaveFocus());
  });

  it("shows a localized country in a related performer expression", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(
      ["performer-country-options"],
      [{ value: "CZ", code: "CZ", name: "Czechia", performerCount: 1, isCustom: false }],
    );

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{
              _filterExpression: {
                operator: "OR",
                children: [
                  {
                    filter: {
                      performerFilterCriterion: {
                        objectFilter: { countryCriterion: { value: "CZ", modifier: "EQUALS" } },
                      },
                    },
                  },
                  { filter: { titleCriterion: { value: "example", modifier: "INCLUDES" } } },
                ],
              },
            }}
            onObjectFilterChange={vi.fn()}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    const countryChip = screen.getByRole("button", { name: "Edit performer filter: Country = CZ" });
    expect(countryChip).toHaveTextContent("Country =🇨🇿Czechia");
    expect(countryChip).not.toHaveTextContent("CZ");
    expect(await within(countryChip).findByTitle("Czechia (CZ)")).toBeInTheDocument();
  });

  it("opens a compact flat-expression chip in its normal stacked criterion panel", async () => {
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{
              _filterExpression: {
                operator: "AND",
                children: [
                  { filter: { dateCriterion: { modifier: "LESS_THAN", value: "2000-01-01" } } },
                  { filter: { dateCriterion: { modifier: "GREATER_THAN", value: "2020-01-01" } } },
                ],
              },
            }}
            onObjectFilterChange={vi.fn()}
            supportsFilterExpressions
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    const dateChips = screen.getAllByRole("button", { name: /Edit filter: Date\./ });
    fireEvent.click(dateChips[1]);
    expect(screen.getByRole("dialog", { name: "Filters" })).toBeInTheDocument();
    expect(screen.getByRole("complementary", { name: "Filter criteria" })).toBeInTheDocument();
    expect(screen.queryByRole("combobox", { name: "Filter condition" })).not.toBeInTheDocument();
    const second = screen.getByRole("group", { name: "Date condition 2" });
    await waitFor(() => expect(within(second).getByRole("button", { pressed: true })).toHaveFocus());
  });

  it("resolves entity names and exposes nested expression operators", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
    queryClient.setQueryData(["tags", "all"], [{ id: 42, name: "Example Tag" }]);
    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{
              organizedCriterion: { value: true },
              _filterExpression: {
                operator: "OR",
                children: [
                  {
                    filter: {
                      tagsCriterion: {
                        modifier: "INCLUDES",
                        value: [42],
                        excludes: [43],
                        _names: { "42": "Example Tag", "43": "Excluded Tag" },
                      },
                    },
                  },
                  {
                    filter: {
                      performersCriterion: {
                        modifier: "INCLUDES",
                        value: [1],
                        excludes: [2],
                        _names: { "1": "Included Performer", "2": "Excluded Performer" },
                      },
                    },
                  },
                  {
                    filter: {
                      performerFilterCriterion: {
                        objectFilter: {
                          tagsCriterion: {
                            modifier: "INCLUDES",
                            value: [3],
                            excludes: [4],
                            _names: { "3": "Included Performer Tag", "4": "Excluded Performer Tag" },
                          },
                        },
                      },
                    },
                  },
                  {
                    group: {
                      operator: "AND",
                      children: [
                        { filter: { urlCriterion: { modifier: "INCLUDES", value: "foo" } } },
                        { filter: { urlCriterion: { modifier: "EXCLUDES", value: "bar" } } },
                      ],
                    },
                  },
                  {
                    group: {
                      operator: "NOT",
                      children: [{ filter: { directorCriterion: { modifier: "INCLUDES", value: "blocked" } } }],
                    },
                  },
                ],
              },
            }}
            onObjectFilterChange={vi.fn()}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(await screen.findByText("Example Tag")).toBeInTheDocument();
    expect(document.querySelector('[data-filter-operator="OR"]')).toBeInTheDocument();
    expect(document.querySelector('[data-filter-operator="AND"]')).toBeInTheDocument();
    expect(document.querySelector('[data-filter-operator="NONE"]')).toBeInTheDocument();
    const anyGroup = screen.getByRole("button", { name: "Edit Any group in Combine Filters" });
    const organized = screen.getByRole("button", { name: "Edit filter: Organized" });
    expect(anyGroup.compareDocumentPosition(organized) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(anyGroup).toHaveClass("text-violet-300");
    expect(anyGroup).toHaveTextContent("Any of 5");
    expect(anyGroup.closest("[data-filter-outline-group]")).toHaveAttribute("data-filter-outline-group", "OR");
    const anyCondition = screen.getByRole("button", { name: /Edit filter: Tags Example Tag/ });
    expect(anyCondition.querySelector('[data-filter-value-kind="included"]')).toHaveClass("text-green-300");
    expect(anyCondition.querySelector('[data-filter-value-kind="excluded"]')).toHaveClass("text-red-300");
    const performersCondition = screen.getByRole("button", { name: /Edit filter: Performers Included Performer/ });
    expect(performersCondition.querySelector('[data-filter-value-kind="included"]')).toHaveClass("text-green-300");
    expect(performersCondition.querySelector('[data-filter-value-kind="excluded"]')).toHaveClass("text-red-300");
    const relatedTagsCondition = screen.getByRole("button", {
      name: /Edit performer filter: Tags Included Performer Tag/,
    });
    expect(relatedTagsCondition.querySelector('[data-filter-value-kind="included"]')).toHaveClass("text-green-300");
    expect(relatedTagsCondition.querySelector('[data-filter-value-kind="excluded"]')).toHaveClass("text-red-300");
    const allGroup = screen.getByRole("button", { name: "Edit All group in Combine Filters" });
    expect(allGroup).toHaveClass("text-accent");
    expect(allGroup).toHaveTextContent("All of 2");
    const appliedFilters = screen.getByRole("region", { name: "Applied filters" });
    const clearAll = within(appliedFilters).getByRole("button", { name: "Clear all" });
    expect(appliedFilters).toHaveClass("relative");
    expect(clearAll).toHaveClass("absolute", "right-1", "top-1");
    expect(screen.getByRole("button", { name: "Edit filter: URL Includes foo" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Edit filter: URL Excludes bar" })).toBeInTheDocument();
    const noneGroup = screen.getByRole("button", { name: "Edit None group in Combine Filters" });
    expect(noneGroup).toHaveClass("text-rose-300");
    expect(screen.getByRole("button", { name: "Edit filter: Director Includes blocked" })).toBeInTheDocument();
    expect(allGroup.compareDocumentPosition(anyCondition) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(anyCondition.compareDocumentPosition(noneGroup) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
  });

  it("removes a leaf through a flattened canonical None presentation", () => {
    const onObjectFilterChange = vi.fn();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{
              _filterExpression: {
                operator: "NOT",
                children: [
                  {
                    group: {
                      operator: "OR",
                      children: [
                        { filter: { titleCriterion: { modifier: "INCLUDES", value: "one" } } },
                        { filter: { titleCriterion: { modifier: "INCLUDES", value: "two" } } },
                      ],
                    },
                  },
                ],
              },
            }}
            onObjectFilterChange={onObjectFilterChange}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    fireEvent.click(screen.getByRole("button", { name: "Remove filter: Title Includes one" }));

    expect(onObjectFilterChange).toHaveBeenCalledWith({
      _filterExpression: {
        operator: "NOT",
        children: [
          {
            group: {
              operator: "OR",
              children: [{ filter: { titleCriterion: { modifier: "INCLUDES", value: "two" } } }],
            },
          },
        ],
      },
    });
  });

  it("opens nested expression leaves in their standard filter editors", async () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
    queryClient.setQueryData(["tags", "all"], [{ id: 42, name: "Example Tag" }]);
    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{
              _filterExpression: {
                operator: "AND",
                children: [
                  {
                    group: {
                      operator: "OR",
                      children: [
                        { filter: { dateCriterion: { modifier: "GREATER_THAN", value: "2020-01-01" } } },
                        { filter: { dateCriterion: { modifier: "LESS_THAN", value: "2000-01-01" } } },
                      ],
                    },
                  },
                  { filter: { performerTagsCriterion: { modifier: "INCLUDES_ALL", value: [42] } } },
                ],
              },
            }}
            onObjectFilterChange={vi.fn()}
            supportsFilterExpressions
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    fireEvent.click(screen.getByRole("button", { name: "Edit filter: Date < 2000-01-01" }));
    expect(screen.getByRole("complementary", { name: "Filter criteria" })).toBeInTheDocument();
    expect(screen.getByRole("group", { name: "Date condition 1" })).toBeInTheDocument();
    const second = screen.getByRole("group", { name: "Date condition 2" });
    await waitFor(() => expect(within(second).getByRole("button", { name: "<" })).toHaveFocus());

    fireEvent.click(screen.getByRole("button", { name: "Close filters" }));
    fireEvent.click(screen.getByRole("button", { name: "Edit filter: Performer Occurrence Tags Example Tag" }));
    expect(screen.getByRole("complementary", { name: "Filter criteria" })).toBeInTheDocument();
    expect(screen.getByRole("tabpanel", { name: "Performer Occurrence Tags" })).toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Close filters" }));
    fireEvent.click(screen.getByRole("button", { name: "Edit Any group in Combine Filters" }));
    expect(screen.getByRole("heading", { name: "Combine Filters" })).toBeInTheDocument();
  });

  it("normalizes the legacy performer-favorite chip before editing or removing it", async () => {
    const user = userEvent.setup();
    const onObjectFilterChange = vi.fn();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: Infinity } } });
    queryClient.setQueryData(["saved-filters", "performers"], []);
    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{ performerFavoriteCriterion: { value: true } }}
            onObjectFilterChange={onObjectFilterChange}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(screen.queryByText("performerFavoriteCriterion")).not.toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Edit performer filter: Favorite" }));
    expect(screen.getByRole("tabpanel", { name: "Favorite" })).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Cancel" }));
    await user.click(screen.getByRole("button", { name: "Remove performer filter: Favorite" }));
    expect(onObjectFilterChange).toHaveBeenCalledWith({});
  });

  it.each([
    [
      "hash algorithms",
      {
        id: "hash",
        label: "Hash",
        type: "hash",
        filterKey: "fingerprintCriterion",
        options: [{ value: "phash", label: "pHash" }],
      },
      { type: "phash", value: "abc123", modifier: "EQUALS" },
      "pHash = abc123",
    ],
    [
      "resolution labels",
      { id: "resolution", label: "Resolution", type: "resolution", filterKey: "resolutionCriterion" },
      { value: 2160, modifier: "GREATER_THAN" },
      "> 4K",
    ],
    [
      "single enum labels",
      {
        id: "orientation",
        label: "Orientation",
        type: "enum",
        filterKey: "orientationCriterion",
        options: [{ value: "landscape", label: "Landscape" }],
      },
      { value: "landscape", modifier: "EQUALS" },
      "= Landscape",
    ],
    [
      "multi-enum labels",
      {
        id: "gender",
        label: "Gender",
        type: "enum",
        filterKey: "genderCriterion",
        multiSelectOptions: true,
        options: [
          { value: "TransgenderMale", label: "Transgender Male" },
          { value: "NonBinary", label: "Non-Binary" },
        ],
      },
      { value: "^(?:TransgenderMale|NonBinary)$", modifier: "MATCHES_REGEX" },
      "Transgender Male or Non-Binary",
    ],
    [
      "career length units",
      { id: "careerLength", label: "Career Length", type: "careerLength", filterKey: "careerLengthCriterion" },
      { value: 2, modifier: "GREATER_THAN" },
      "> 2 years",
    ],
  ] as const)("uses picker-facing text for %s", (_caseName, definition, criterion, expected) => {
    expect(formatFilterChipValue(definition as CriterionDefinition, criterion)).toBe(expected);
  });

  it("uses natural exclusion grammar for multi-enum labels", () => {
    expect(
      formatFilterChipValue(
        {
          id: "gender",
          label: "Gender",
          type: "enum",
          filterKey: "genderCriterion",
          multiSelectOptions: true,
          options: [
            { value: "Male", label: "Male" },
            { value: "Female", label: "Female" },
          ],
        },
        { value: "^(?:Male|Female)$", modifier: "NOT_MATCHES_REGEX", _selectedValues: ["Male", "Female"] },
      ),
    ).toBe("None of Male or Female");
  });

  it("preserves removed multi-enum values in the summary", () => {
    expect(
      formatFilterChipValue(
        {
          id: "gender",
          label: "Gender",
          type: "enum",
          filterKey: "genderCriterion",
          multiSelectOptions: true,
          options: [{ value: "Male", label: "Male" }],
        },
        { value: "^(?:Male|RetiredValue)$", modifier: "MATCHES_REGEX", _selectedValues: ["Male", "RetiredValue"] },
      ),
    ).toBe("Male or RetiredValue");
  });

  it("opens and removes a legacy endpoint-only Remote ID filter", async () => {
    const user = userEvent.setup();
    const onObjectFilterChange = vi.fn();
    appConfigMock.optional = {
      config: {
        ui: { ratingSystemOptions: { type: "stars", starPrecision: "full" } },
        scraping: { metadataServers: [] },
      },
    };

    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{ remoteIdCriterion: { value: "https://retired.example/graphql", modifier: "NOT_NULL" } }}
            onObjectFilterChange={onObjectFilterChange}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    await user.click(screen.getByRole("button", { name: "Edit filter: Remote ID" }));
    expect(screen.getByRole("tabpanel", { name: "Remote ID" })).toBeInTheDocument();
    expect(screen.getByRole("combobox", { name: "Metadata Service" })).toHaveValue("https://retired.example/graphql");

    await user.click(screen.getByRole("button", { name: "Cancel" }));
    await user.click(screen.getByRole("button", { name: "Remove filter: Remote ID" }));
    expect(onObjectFilterChange).toHaveBeenCalledWith({});
  });

  it.each([
    ["single included value", { value: [1], modifier: "INCLUDES_ALL" }, "Tag One"],
    ["included alternatives", { value: [1, 2], modifier: "INCLUDES" }, "Tag One or Tag Two"],
    ["single excluded value", { value: [], excludes: [3], modifier: "INCLUDES_ALL" }, "not Tag Three"],
    [
      "three excluded values",
      { value: [], excludes: [1, 2, 3], modifier: "INCLUDES_ALL" },
      "none of Tag One, Tag Two, or Tag Three",
    ],
    ["legacy excluded values", { value: [1, 2], modifier: "EXCLUDES" }, "neither Tag One nor Tag Two"],
    ["legacy exclude-all values", { value: [1, 2], modifier: "EXCLUDES_ALL" }, "not all of Tag One and Tag Two"],
  ])("formats natural multi-value grammar for a %s", (_caseName, criterion, expected) => {
    expect(
      formatFilterChipValue(
        { id: "tags", label: "Tags", type: "multiId", entityType: "tags", filterKey: "tagsCriterion" },
        criterion,
        new Map([
          [1, "Tag One"],
          [2, "Tag Two"],
          [3, "Tag Three"],
        ]),
      ),
    ).toBe(expected);
  });

  it("shows a load error instead of interpreting it as an empty collection", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient();
    const onRetry = vi.fn();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            loadState={{ status: "error", error: new Error("Request failed: 502 Bad Gateway"), retry: onRetry }}
          >
            <div>empty collection content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(screen.getByText("Could not load Videos")).toBeInTheDocument();
    expect(screen.getByText("Cove can’t reach the server right now.")).toBeInTheDocument();
    expect(screen.queryByText("Request failed: 502 Bad Gateway")).not.toBeInTheDocument();
    expect(screen.queryByText("empty collection content")).not.toBeInTheDocument();
    expect(screen.getByText("Unavailable")).toBeInTheDocument();
    expect(screen.queryByText("0 items")).not.toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Videos" })).toBeInTheDocument();
    expect(screen.getByRole("textbox", { name: "Search list" })).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Try again" }));
    expect(onRetry).toHaveBeenCalledOnce();
  });

  it("formats criterion chips with human labels and modifiers", () => {
    const queryClient = new QueryClient({
      defaultOptions: {
        queries: {
          retry: false,
        },
      },
    });
    queryClient.setQueryData(
      ["tags", "all"],
      [
        { id: 1, name: "Tag One" },
        { id: 2, name: "Tag Two" },
        { id: 3, name: "Tag Three" },
        { id: 8, name: "Excluded One" },
        { id: 9, name: "Excluded Two" },
      ],
    );
    queryClient.setQueryData(
      ["performers", "all"],
      [
        { id: 4, name: "Performer One" },
        { id: 5, name: "Performer Two" },
        { id: 6, name: "Performer Three" },
      ],
    );
    queryClient.setQueryData(["studios", "all"], [{ id: 7, name: "Studio One" }]);

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{
              ratingCriterion: { value: 80, modifier: "GREATER_THAN" },
              tagsCriterion: { value: [1, 2, 3], excludes: [8, 9], modifier: "INCLUDES_ALL", depth: -1 },
              performersCriterion: { value: [4, 5, 6], modifier: "INCLUDES" },
              studiosCriterion: { value: [7], modifier: "EXCLUDES" },
              durationCriterion: { value: 600, modifier: "LESS_THAN" },
            }}
            onObjectFilterChange={vi.fn()}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    const ratingChip = screen.getByRole("button", { name: "Edit filter: Rating" });
    expect(ratingChip).toHaveTextContent("Rating:>");
    expect(ratingChip).toHaveAttribute("title", "Rating: > 4 stars");
    expect(ratingChip.querySelectorAll("[data-rating-stars]")).toHaveLength(1);

    const tagsChip = screen.getByRole("button", { name: "Edit filter: Tags" });
    expect(tagsChip).toHaveTextContent("Tags:");
    expect(tagsChip).toHaveTextContent(
      "Tag One, Tag Two, and Tag Three but neither Excluded One nor Excluded Two with sub-tags",
    );
    expect(tagsChip).toHaveAttribute(
      "title",
      "Tags: Tag One, Tag Two, and Tag Three but neither Excluded One nor Excluded Two with sub-tags",
    );
    expect(tagsChip.querySelectorAll('[data-filter-value-kind="included"]')).toHaveLength(3);
    expect(tagsChip.querySelectorAll('[data-filter-value-kind="excluded"]')).toHaveLength(2);
    expect(tagsChip.querySelector('[data-filter-value-kind="included"]')).toHaveClass("text-green-300");
    expect(tagsChip.querySelector('[data-filter-value-kind="excluded"]')).toHaveClass("text-red-300");
    expect(tagsChip.querySelector('[data-filter-value-kind="included"]')).not.toHaveClass(
      "border",
      "rounded",
      "bg-green-900/40",
    );
    expect(tagsChip.querySelector('[data-filter-value-kind="excluded"]')).not.toHaveClass(
      "border",
      "rounded",
      "bg-red-900/40",
    );
    expect(tagsChip.textContent).toContain("Tag Two,\u00a0and Tag Three");
    expect(tagsChip.textContent).toContain("Excluded One\u00a0nor Excluded Two");
    expect(tagsChip.querySelector("[data-filter-excluded-prefix]")?.textContent).toBe("neither ");
    expect(screen.getByRole("button", { name: "Edit filter: Performers" })).toHaveTextContent(
      "Performer One, Performer Two, or Performer Three",
    );
    const studiosChip = screen.getByRole("button", { name: "Edit filter: Studios" });
    expect(studiosChip).toHaveTextContent("Studios:not Studio One");
    expect(studiosChip.querySelector('[data-filter-value-kind="excluded"]')).toHaveClass("text-red-300");
    expect(screen.getByRole("button", { name: "Edit filter: Duration" })).toHaveTextContent("< 10 min");
  });

  it("labels hierarchical studio chips with sub-studios rather than sub-tags", () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(["tags", "all"], []);
    queryClient.setQueryData(["performers", "all"], []);
    queryClient.setQueryData(["studios", "all"], [{ id: 7, name: "Studio One" }]);

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{ studiosCriterion: { value: [7], modifier: "INCLUDES_ALL", depth: -1 } }}
            onObjectFilterChange={vi.fn()}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    const studiosChip = screen.getByRole("button", { name: "Edit filter: Studios" });
    expect(studiosChip).toHaveTextContent("Studio One with sub-studios");
    expect(studiosChip).toHaveAttribute("title", "Studios: Studio One with sub-studios");
    expect(studiosChip).not.toHaveTextContent("sub-tags");
  });

  it.each([
    ["EXCLUDES", "not Studio One with sub-studios"],
    ["EXCLUDES_ALL", "not all of Studio One with sub-studios"],
    ["EQUALS", "= Studio One · with sub-studios"],
  ])("labels %s studio chip summaries with sub-studios", (modifier, expected) => {
    const definition = VIDEO_CRITERIA.find((criterion) => criterion.id === "studios");
    expect(formatFilterChipValue(definition, { value: [7], modifier, depth: -1, _names: { 7: "Studio One" } })).toBe(
      expected,
    );
  });

  it("renders empty and non-empty entity relations as None and Any", () => {
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(["tags", "all"], []);
    queryClient.setQueryData(["performers", "all"], []);
    queryClient.setQueryData(["studios", "all"], []);

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{
              tagsCriterion: { modifier: "IS_NULL" },
              performersCriterion: { modifier: "NOT_NULL" },
              studiosCriterion: { modifier: "IS_NULL" },
            }}
            onObjectFilterChange={vi.fn()}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(screen.getByRole("button", { name: "Edit filter: Tags" })).toHaveTextContent("Tags:None");
    expect(screen.getByRole("button", { name: "Edit filter: Performers" })).toHaveTextContent("Performers:Any");
    expect(screen.getByRole("button", { name: "Edit filter: Studios" })).toHaveTextContent("Studios:None");
  });

  it("opens the filter dialog at the clicked applied criterion without removing it", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const onFilterChange = vi.fn();
    const onObjectFilterChange = vi.fn();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 3, perPage: 40 }}
            onFilterChange={onFilterChange}
            totalCount={120}
            isLoading={false}
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{ titleCriterion: { value: "example", modifier: "EQUALS" } }}
            onObjectFilterChange={onObjectFilterChange}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    await user.click(screen.getByRole("button", { name: "Edit filter: Title" }));

    expect(screen.getByRole("dialog", { name: "Filters" })).toBeInTheDocument();
    expect(screen.getByRole("tabpanel", { name: "Title" })).toBeInTheDocument();
    expect(screen.getByRole("textbox", { name: "Value" })).toHaveValue("example");
    expect(onObjectFilterChange).not.toHaveBeenCalled();
    expect(onFilterChange).not.toHaveBeenCalled();
  });

  it("uses horizontal arrows for match modes without paging behind the filter dialog", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(["multi-id-selector", "tags", ""], []);
    const onFilterChange = vi.fn();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 2, perPage: 40 }}
            onFilterChange={onFilterChange}
            totalCount={120}
            isLoading={false}
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{}}
            onObjectFilterChange={vi.fn()}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    await user.click(screen.getByRole("button", { name: "Filters" }));
    await user.click(screen.getByRole("tab", { name: "Tags" }));
    const includesAll = screen.getByRole("button", { name: "Includes All" });
    includesAll.focus();
    onFilterChange.mockClear();

    await user.keyboard("{ArrowRight}");

    expect(screen.getByRole("button", { name: "Includes", pressed: true })).toHaveFocus();
    expect(onFilterChange).not.toHaveBeenCalled();

    await user.keyboard("{ArrowLeft}");

    expect(screen.getByRole("button", { name: "Includes All", pressed: true })).toHaveFocus();
    expect(onFilterChange).not.toHaveBeenCalled();
  });

  it("opens an auxiliary filter chip at its owning criterion", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Tags"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={TAG_CRITERIA}
            objectFilter={{ videoCountIncludesChildren: true }}
            onObjectFilterChange={vi.fn()}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    const chip = screen.getByRole("button", { name: "Edit filter: Count videos from child tags" });
    expect(chip).toHaveTextContent("Yes");
    await user.click(chip);

    expect(screen.getByText("Count videos from child tags")).toBeInTheDocument();
  });

  it("formats tag duration chips with tag names and time values", () => {
    const queryClient = new QueryClient({
      defaultOptions: {
        queries: {
          retry: false,
        },
      },
    });
    queryClient.setQueryData(["tags", "all"], [{ id: 1, name: "Tag One" }]);

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{
              tagDurationCriterion: { clauses: [{ tagId: 1, value: 90, modifier: "GREATER_THAN", unit: "seconds" }] },
            }}
            onObjectFilterChange={vi.fn()}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(screen.getByRole("button", { name: "Edit filter: Tag Duration" })).toHaveTextContent("Tag Duration:");
    expect(screen.getByRole("button", { name: "Edit filter: Tag Duration" })).toHaveTextContent("Tag One");
    expect(screen.getByRole("button", { name: "Edit filter: Tag Duration" })).toHaveTextContent("> 1 min 30 sec");
  });

  it("sorts sort options alphabetically in the toolbar", () => {
    const queryClient = new QueryClient({
      defaultOptions: {
        queries: {
          retry: false,
        },
      },
    });

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            sortOptions={[
              { value: "updated_at", label: "Updated At" },
              { value: "title", label: "Title" },
              { value: "bitrate", label: "Bitrate" },
            ]}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    const [sortSelect] = screen.getAllByRole("combobox");
    expect(Array.from((sortSelect as HTMLSelectElement).options).map((option) => option.text)).toEqual([
      "Bitrate",
      "Title",
      "Updated At",
    ]);
  });

  it("restores saved per-page and zoom preferences for a page key", async () => {
    localStorage.setItem("cove-list-prefs-videos", JSON.stringify({ perPage: 120, zoomLevel: 2 }));
    const queryClient = new QueryClient({
      defaultOptions: {
        queries: {
          retry: false,
        },
      },
    });
    const onFilterChange = vi.fn();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            pageKey="videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={onFilterChange}
            totalCount={0}
            isLoading={false}
            displayMode="grid"
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    await waitFor(() => {
      expect(onFilterChange).toHaveBeenCalledWith(expect.objectContaining({ page: 1, perPage: 120 }));
    });

    expect(screen.getByRole("slider")).toHaveValue("2");
  });

  it("applies saved-filter display and zoom options from the page default", async () => {
    localStorage.setItem(
      "cove-default-filter-videos",
      JSON.stringify({
        findFilter: { page: 1, perPage: 40 },
        uiOptions: { displayMode: "list", zoomLevel: 5.25 },
      }),
    );
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const onDisplayModeChange = vi.fn();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            pageKey="videos"
            filterMode="videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            displayMode="grid"
            onDisplayModeChange={onDisplayModeChange}
            availableDisplayModes={["grid", "list"]}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    await waitFor(() => expect(screen.getByRole("slider")).toHaveValue("5.25"));
    expect(onDisplayModeChange).toHaveBeenCalledWith("list");
    expect(localStorage.getItem("cove.cardSize")).toBe("5.25");
  });

  it("applies each saved default zoom when a reused page changes filter modes", async () => {
    localStorage.setItem(
      "cove-default-filter-segments",
      JSON.stringify({
        findFilter: { page: 1, perPage: 40 },
        uiOptions: { zoomLevel: 2.75 },
      }),
    );
    localStorage.setItem(
      "cove-default-filter-rawsegments",
      JSON.stringify({
        findFilter: { page: 1, perPage: 40 },
        uiOptions: { zoomLevel: 8 },
      }),
    );
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const commonProps = {
      title: "Segments",
      pageKey: "segments",
      filter: { page: 1, perPage: 40 },
      onFilterChange: vi.fn(),
      totalCount: 0,
      isLoading: false,
      displayMode: "grid" as const,
    };

    const { rerender } = render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage {...commonProps} filterMode="segments">
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    await waitFor(() => expect(screen.getByRole("slider")).toHaveValue("2.75"));

    rerender(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage {...commonProps} filterMode="rawsegments">
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    await waitFor(() => expect(screen.getByRole("slider")).toHaveValue("8"));
    expect(localStorage.getItem("cove.cardSize")).toBe("8");
  });

  it("supports an extension saved-filter scope independently from entity filtering and card sizing", async () => {
    localStorage.setItem(
      "cove-default-filter-ext:com.example.tools:missing-videos",
      JSON.stringify({
        findFilter: { page: 1, perPage: 40 },
        uiOptions: { zoomLevel: 2.5 },
      }),
    );

    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <RouteRegistryProvider>
          <ListPage
            title="Missing Videos"
            pageKey="complete-the-cove-missing-videos"
            savedFilterScope="ext:com.example.tools:missing-videos"
            cardSizeEntityType="video"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            displayMode="grid"
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(screen.getByTitle("Saved filters")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /^Filters/ })).not.toBeInTheDocument();
    await waitFor(() => expect(screen.getByRole("slider")).toHaveValue("2.5"));
    expect(localStorage.getItem("cove.cardSize")).toBe("2.5");
  });

  it("ignores invalid saved-filter UI options", async () => {
    localStorage.setItem("cove.cardSize", "2");
    localStorage.setItem(
      "cove-default-filter-videos",
      JSON.stringify({
        findFilter: { page: 1, perPage: 40 },
        uiOptions: { displayMode: "vertical", zoomLevel: "large" },
      }),
    );
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const onDisplayModeChange = vi.fn();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            pageKey="videos"
            filterMode="videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            displayMode="grid"
            onDisplayModeChange={onDisplayModeChange}
            availableDisplayModes={["grid", "list"]}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    await waitFor(() => expect(screen.getByRole("slider")).toHaveValue("2"));
    expect(onDisplayModeChange).not.toHaveBeenCalled();
    expect(localStorage.getItem("cove.cardSize")).toBe("2");
  });

  it("clamps a saved-filter zoom level to the entity card-size range", async () => {
    localStorage.setItem(
      "cove-default-filter-videos",
      JSON.stringify({
        findFilter: { page: 1, perPage: 40 },
        uiOptions: { zoomLevel: 99 },
      }),
    );
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            pageKey="videos"
            filterMode="videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            displayMode="grid"
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    await waitFor(() => expect(screen.getByRole("slider")).toHaveValue("8"));
    expect(localStorage.getItem("cove.cardSize")).toBe("8");
  });

  it("keeps an explicit URL display mode while applying the default zoom", async () => {
    window.history.replaceState(null, "", "/videos?view=grid");
    localStorage.setItem(
      "cove-default-filter-videos",
      JSON.stringify({
        findFilter: { page: 1, perPage: 40 },
        uiOptions: { displayMode: "list", zoomLevel: 5.25 },
      }),
    );
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const onDisplayModeChange = vi.fn();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            pageKey="videos"
            filterMode="videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            displayMode="grid"
            onDisplayModeChange={onDisplayModeChange}
            availableDisplayModes={["grid", "list"]}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    await waitFor(() => expect(screen.getByRole("slider")).toHaveValue("5.25"));
    expect(onDisplayModeChange).not.toHaveBeenCalled();
  });

  it("allows the global images card-size slider to grow larger than the default max", () => {
    const queryClient = new QueryClient({
      defaultOptions: {
        queries: {
          retry: false,
        },
      },
    });

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Images"
            pageKey="images"
            filterMode="images"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            displayMode="grid"
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(screen.getByRole("slider")).toHaveAttribute("max", "8");
  });

  it("keeps gallery card sizes on the same width scale as image cards", () => {
    const queryClient = new QueryClient({
      defaultOptions: {
        queries: {
          retry: false,
        },
      },
    });

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Galleries"
            pageKey="galleries"
            filterMode="galleries"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            displayMode="grid"
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(screen.getByRole("slider")).toHaveAttribute("max", "8");
    expect(getEntityCardMinWidthPx("images", 0)).toBe(225);
    expect(getEntityCardMinWidthPx("galleries", 0)).toBe(225);
    expect(getEntityCardMinWidthPx("images", 8)).toBe(625);
    expect(getEntityCardMinWidthPx("galleries", 8)).toBe(625);
    expect(getEntityCardMinWidthPx("images", 1)).toBe(getEntityCardMinWidthPx("galleries", 1));
  });

  it("uses the same 225-625 global width scale for other entities", () => {
    expect(getEntityCardMinWidthPx("videos", 0)).toBe(225);
    expect(getEntityCardMinWidthPx("performers", 8)).toBe(625);
    expect(getEntityCardMinWidthPx("audios", 8)).toBe(625);
  });

  it("preserves the random seed when toggling list sort direction", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({
      defaultOptions: {
        queries: {
          retry: false,
        },
      },
    });
    const onFilterChange = vi.fn();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40, sort: "random", direction: "desc", seed: 12345 }}
            onFilterChange={onFilterChange}
            totalCount={0}
            isLoading={false}
            sortOptions={[{ value: "random", label: "Random" }]}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    const directionButton = screen.getByRole("button", { name: "Sort descending" });
    const shuffleButton = screen.getByRole("button", { name: "Shuffle" });
    expect(directionButton.compareDocumentPosition(shuffleButton) & Node.DOCUMENT_POSITION_FOLLOWING).not.toBe(0);

    await user.click(directionButton);

    expect(onFilterChange).toHaveBeenCalledWith(
      expect.objectContaining({ sort: "random", direction: "asc", seed: 12345 }),
    );
  });

  it("leaves a page past the end to the Research view, which still shows the rows under review", () => {
    const onFilterChange = vi.fn();
    const renderPage = (displayMode: "grid" | "research") => (
      <QueryClientProvider client={new QueryClient()}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            pageKey="videos"
            filter={{ page: 3, perPage: 40 }}
            onFilterChange={onFilterChange}
            totalCount={80}
            isLoading={false}
            displayMode={displayMode}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>
    );
    const { rerender } = render(renderPage("research"));
    expect(onFilterChange).not.toHaveBeenCalled();
    rerender(renderPage("grid"));
    expect(onFilterChange).toHaveBeenCalledWith(expect.objectContaining({ page: 2 }));
  });

  it("uses relevance for a new search and restores the previous sort when cleared", async () => {
    vi.useFakeTimers();
    const queryClient = new QueryClient();
    const onFilterChange = vi.fn();
    const renderPage = (filter: {
      page: number;
      perPage: number;
      sort: string;
      direction: "asc" | "desc";
      q?: string;
    }) => (
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            pageKey="videos"
            filter={filter}
            onFilterChange={onFilterChange}
            totalCount={0}
            isLoading={false}
            sortOptions={[{ value: "date", label: "Date" }]}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>
    );

    const { rerender } = render(renderPage({ page: 3, perPage: 40, sort: "date", direction: "desc" }));
    fireEvent.change(screen.getByRole("textbox", { name: "Search list" }), { target: { value: "needle" } });
    await vi.advanceTimersByTimeAsync(350);

    const searchedFilter = onFilterChange.mock.lastCall?.[0];
    expect(searchedFilter).toEqual(
      expect.objectContaining({ q: "needle", page: 1, sort: "relevance", direction: "desc" }),
    );

    rerender(renderPage(searchedFilter));
    expect(screen.getByRole("combobox", { name: "Primary sort" })).toHaveValue("relevance");
    expect(screen.queryByRole("button", { name: /Sort (ascending|descending)/ })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Clear search" }));

    expect(onFilterChange.mock.lastCall?.[0]).toEqual(
      expect.objectContaining({ q: undefined, page: 1, sort: "date", direction: "desc" }),
    );
    vi.useRealTimers();
  });

  it("keeps the current sort and offers no Relevance option for a new search when relevance is disabled", async () => {
    vi.useFakeTimers();
    const queryClient = new QueryClient();
    const onFilterChange = vi.fn();
    const renderPage = (filter: {
      page: number;
      perPage: number;
      sort: string;
      direction: "asc" | "desc";
      q?: string;
    }) => (
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            pageKey="videos"
            filter={filter}
            onFilterChange={onFilterChange}
            totalCount={0}
            isLoading={false}
            searchMode="visual"
            searchModes={[
              { value: "text", label: "Text" },
              { value: "visual", label: "Visual" },
            ]}
            disableRelevanceSort
            sortOptions={[
              { value: "visual_match", label: "Visual Match" },
              { value: "date", label: "Date" },
            ]}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>
    );

    const { rerender } = render(renderPage({ page: 3, perPage: 40, sort: "visual_match", direction: "desc" }));
    fireEvent.change(screen.getByRole("textbox", { name: "Search list" }), { target: { value: "needle" } });
    await vi.advanceTimersByTimeAsync(350);

    const searchedFilter = onFilterChange.mock.lastCall?.[0];
    expect(searchedFilter).toEqual(
      expect.objectContaining({ q: "needle", page: 1, sort: "visual_match", direction: "desc" }),
    );

    rerender(renderPage(searchedFilter));
    const primarySort = screen.getByRole("combobox", { name: "Primary sort" });
    expect(primarySort).toHaveValue("visual_match");
    expect(within(primarySort).queryByRole("option", { name: "Relevance" })).not.toBeInTheDocument();
    vi.useRealTimers();
  });

  it("keeps the list's sort for a new search when the library turns relevance sorting off", async () => {
    vi.useFakeTimers();
    appConfigMock.optional = { config: { ui: { sortSearchesByRelevance: false } } };
    const onFilterChange = vi.fn();
    render(
      <QueryClientProvider client={new QueryClient()}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            pageKey="videos"
            filter={{ page: 3, perPage: 40, sort: "date", direction: "desc" }}
            onFilterChange={onFilterChange}
            totalCount={0}
            isLoading={false}
            sortOptions={[{ value: "date", label: "Date" }]}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    fireEvent.change(screen.getByRole("textbox", { name: "Search list" }), { target: { value: "needle" } });
    await vi.advanceTimersByTimeAsync(350);

    expect(onFilterChange.mock.lastCall?.[0]).toEqual(
      expect.objectContaining({ q: "needle", page: 1, sort: "date", direction: "desc" }),
    );
    vi.useRealTimers();
  });

  it("restores a valid fallback when clearing a deep-linked relevance search", () => {
    const queryClient = new QueryClient();
    const onFilterChange = vi.fn();
    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            pageKey="videos"
            filter={{ page: 1, perPage: 40, q: "needle", sort: "relevance", direction: "desc" }}
            onFilterChange={onFilterChange}
            totalCount={0}
            isLoading={false}
            sortOptions={[{ value: "date", label: "Date" }]}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    fireEvent.click(screen.getByRole("button", { name: "Clear search" }));

    expect(onFilterChange).toHaveBeenCalledWith(
      expect.objectContaining({ q: undefined, sort: "date", direction: "desc" }),
    );
  });

  it("keeps one sort compact and progressively reveals ordered additional sorts", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({
      defaultOptions: {
        queries: {
          retry: false,
        },
      },
    });
    const onFilterChange = vi.fn();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40, sort: "studio", direction: "asc" }}
            onFilterChange={onFilterChange}
            totalCount={0}
            isLoading={false}
            sortOptions={[
              { value: "date", label: "Date" },
              { value: "studio", label: "Studio" },
              { value: "title", label: "Title" },
            ]}
            multiSortKeys={["date", "studio", "title"]}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(screen.queryByRole("dialog", { name: "Sort order" })).not.toBeInTheDocument();
    const primaryDirectionButton = screen.getByRole("button", { name: "Sort ascending" });
    const addSortButton = screen.getByRole("button", { name: "Add another sort" });
    expect(primaryDirectionButton.compareDocumentPosition(addSortButton) & Node.DOCUMENT_POSITION_FOLLOWING).not.toBe(
      0,
    );

    await user.click(addSortButton);
    expect(screen.getByRole("dialog", { name: "Sort order" })).toBeInTheDocument();
    expect(screen.queryByText("Earlier fields take priority.")).not.toBeInTheDocument();
    expect(screen.getByText("1.")).toBeInTheDocument();
    const directionButton = screen.getByRole("button", { name: "Studio ascending" });
    const moveEarlierButton = screen.getByRole("button", { name: "Move Studio earlier" });
    expect(directionButton).not.toHaveTextContent(/Asc|Desc/);
    expect(moveEarlierButton.compareDocumentPosition(directionButton) & Node.DOCUMENT_POSITION_FOLLOWING).not.toBe(0);

    await user.click(screen.getByRole("button", { name: "Add sort" }));

    expect(onFilterChange).toHaveBeenCalledWith(
      expect.objectContaining({
        page: 1,
        sort: "studio",
        direction: "asc",
        sorts: [
          { key: "studio", direction: "asc" },
          { key: "date", direction: "desc" },
        ],
      }),
    );
  });

  it("lets compact sort editors change a clause's priority directly", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({
      defaultOptions: {
        queries: {
          retry: false,
        },
      },
    });
    const onFilterChange = vi.fn();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{
              page: 1,
              perPage: 40,
              sort: "studio",
              direction: "asc",
              sorts: [
                { key: "studio", direction: "asc" },
                { key: "date", direction: "desc" },
                { key: "title", direction: "asc" },
              ],
            }}
            onFilterChange={onFilterChange}
            totalCount={0}
            isLoading={false}
            sortOptions={[
              { value: "date", label: "Date" },
              { value: "studio", label: "Studio" },
              { value: "title", label: "Title" },
            ]}
            multiSortKeys={["date", "studio", "title"]}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(screen.queryByRole("combobox", { name: "Primary sort" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Sort ascending" })).not.toBeInTheDocument();
    const summaryButton = screen.getByRole("button", {
      name: "Edit sort order: 1. Studio ascending; 2. Date descending; 3. Title ascending",
    });
    expect(summaryButton).toHaveTextContent("1. Studio");
    expect(summaryButton).toHaveTextContent("2. Date");
    expect(summaryButton).toHaveTextContent("+1");
    expect(summaryButton).not.toHaveTextContent("Title");

    await user.click(summaryButton);
    await user.selectOptions(screen.getByRole("combobox", { name: "Priority for Date" }), "0");

    expect(onFilterChange).toHaveBeenCalledWith(
      expect.objectContaining({
        sort: "date",
        direction: "desc",
        sorts: [
          { key: "date", direction: "desc" },
          { key: "studio", direction: "asc" },
          { key: "title", direction: "asc" },
        ],
      }),
    );
  });

  it("shows the scalar sort when compound sorting is unavailable", () => {
    const queryClient = new QueryClient({
      defaultOptions: {
        queries: {
          retry: false,
        },
      },
    });

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{
              page: 1,
              perPage: 40,
              sort: "visual_match",
              direction: "desc",
              sorts: [
                { key: "studio", direction: "asc" },
                { key: "date", direction: "desc" },
              ],
            }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            sortOptions={[
              { value: "visual_match", label: "Visual Match" },
              { value: "date", label: "Date" },
              { value: "studio", label: "Studio" },
            ]}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(screen.getByRole("combobox", { name: "Primary sort" })).toHaveValue("visual_match");
    expect(screen.queryByRole("button", { name: /Edit sort order:/ })).not.toBeInTheDocument();
  });

  it("shows a shuffle button for random sort and replaces the seed", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({
      defaultOptions: {
        queries: {
          retry: false,
        },
      },
    });
    const onFilterChange = vi.fn();
    vi.spyOn(Math, "random").mockReturnValue(0.5);

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 3, perPage: 40, sort: "random", direction: "desc", seed: 12345 }}
            onFilterChange={onFilterChange}
            totalCount={0}
            isLoading={false}
            sortOptions={[{ value: "random", label: "Random" }]}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    await user.click(screen.getByTitle("Shuffle"));

    expect(onFilterChange).toHaveBeenCalledWith(expect.objectContaining({ sort: "random", page: 1, seed: 1073741823 }));
  });

  it("uses the wide filter dialog layout for custom reference field filters", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({
      defaultOptions: {
        queries: {
          retry: false,
        },
      },
    });
    queryClient.setQueryData(customFieldDefinitionsQueryKey("video"), [
      {
        id: 1,
        key: "testlabel",
        label: "testlabel",
        type: "tag",
        entityTypes: ["video"],
        options: [],
        filterable: true,
        sortable: false,
        isMultiValue: false,
        displayOrder: 0,
        createdAt: "2026-05-09T00:00:00Z",
        updatedAt: "2026-05-09T00:00:00Z",
      },
    ]);

    const { container } = render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            filterMode="videos"
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{}}
            onObjectFilterChange={vi.fn()}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    await user.click(screen.getByRole("button", { name: "Filters" }));
    const dialogShell = Array.from(container.querySelectorAll("div")).find((element) =>
      element.className.includes("md:w-[min(94vw,72rem)]"),
    );
    expect(dialogShell).toBeTruthy();

    await user.click(screen.getAllByText("Custom Fields").at(-1)!);
    await user.click(screen.getByRole("button", { name: /add custom field filter/i }));

    expect(screen.getByPlaceholderText("Search tags...").closest("label")?.className).toContain("min-w-0");
    expect(container.querySelector('[aria-label="Remove custom field filter"]')?.parentElement?.className).toContain(
      "xl:grid-cols",
    );
  });

  it("expands configured JSON paths into typed filter and sort targets", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({
      defaultOptions: {
        queries: {
          retry: false,
        },
      },
    });
    queryClient.setQueryData(customFieldDefinitionsQueryKey("video"), [
      {
        id: 2,
        key: "structured_metadata",
        label: "Structured Metadata",
        type: "json",
        entityTypes: ["video"],
        options: [],
        filterable: false,
        sortable: false,
        isMultiValue: false,
        jsonPaths: [
          {
            path: "/profile/score",
            label: "Score",
            type: "number",
            filterable: true,
            sortable: true,
          },
          {
            path: "/profile/filter-only",
            label: "Filter only",
            type: "text",
            filterable: true,
            sortable: false,
          },
          {
            path: "/profile/sort-only",
            label: "Sort only",
            type: "boolean",
            filterable: false,
            sortable: true,
          },
          {
            path: "/profile/disabled",
            label: "Disabled",
            type: "text",
            filterable: false,
            sortable: false,
          },
        ],
        displayOrder: 0,
      },
      {
        id: 3,
        key: "unindexed_metadata",
        label: "Unindexed Metadata",
        type: "json",
        entityTypes: ["video", "audio"],
        options: [],
        filterable: false,
        sortable: false,
        isMultiValue: false,
        jsonPaths: [],
        displayOrder: 10,
      },
    ]);
    const onObjectFilterChange = vi.fn();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            filterMode="videos"
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{}}
            onObjectFilterChange={onObjectFilterChange}
            sortOptions={[]}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    expect(screen.getByRole("option", { name: "Custom: Structured Metadata › Score" })).toHaveValue(
      "custom-json:number:structured_metadata:%2Fprofile%2Fscore",
    );
    expect(screen.getByRole("option", { name: "Custom: Structured Metadata › Sort only" })).toHaveValue(
      "custom-json:boolean:structured_metadata:%2Fprofile%2Fsort-only",
    );
    expect(screen.queryByRole("option", { name: "Custom: Structured Metadata › Filter only" })).not.toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "Custom: Structured Metadata › Disabled" })).not.toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Filters" }));
    await user.click(screen.getByText("Custom Fields"));
    await user.click(screen.getByRole("button", { name: /add custom field filter/i }));
    expect(screen.getByRole("option", { name: "Structured Metadata" })).toBeInTheDocument();
    expect(screen.getByRole("option", { name: "Unindexed Metadata" })).toBeInTheDocument();
    expect(screen.getByRole("option", { name: "Score" })).toBeInTheDocument();
    expect(screen.getByRole("option", { name: "Presence" })).toBeInTheDocument();
    expect(screen.getByRole("option", { name: "Filter only" })).toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "Sort only" })).not.toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "Disabled" })).not.toBeInTheDocument();
    expect(screen.getByRole("combobox", { name: "Field" })).toHaveValue("structured_metadata");
    expect(screen.getByRole("combobox", { name: "Target" })).toHaveValue("structured_metadata");
    expect(screen.getByRole("combobox", { name: "Match" })).toHaveValue("NOT_NULL");
    await user.selectOptions(
      screen.getByRole("combobox", { name: "Target" }),
      "structured_metadata:%2Fprofile%2Fscore",
    );
    await user.type(screen.getByRole("spinbutton", { name: "Value" }), "15");
    await user.click(screen.getByRole("button", { name: /add custom field filter/i }));
    await user.selectOptions(
      screen.getAllByRole("combobox", { name: "Target" })[1],
      "structured_metadata:%2Fprofile%2Ffilter-only",
    );
    await user.type(screen.getByRole("textbox", { name: "Value" }), "ready");
    await user.click(screen.getByRole("button", { name: "Apply" }));

    expect(onObjectFilterChange).toHaveBeenCalledWith(
      expect.objectContaining({
        customFieldCriteria: [
          expect.objectContaining({
            key: "structured_metadata",
            jsonPath: "/profile/score",
            type: "number",
            value: "15",
          }),
          expect.objectContaining({
            key: "structured_metadata",
            jsonPath: "/profile/filter-only",
            type: "text",
            value: "ready",
          }),
        ],
      }),
    );
  });

  it("filters for JSON custom field presence without configured paths", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(customFieldDefinitionsQueryKey("video"), [
      {
        id: 2,
        key: "structured_metadata",
        label: "Structured Metadata",
        type: "json",
        entityTypes: ["video"],
        options: [],
        filterable: false,
        sortable: false,
        isMultiValue: false,
        jsonPaths: [],
        displayOrder: 0,
      },
    ]);
    const onObjectFilterChange = vi.fn();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            filterMode="videos"
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{}}
            onObjectFilterChange={onObjectFilterChange}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    await user.click(screen.getByRole("button", { name: "Filters" }));
    await user.click(screen.getByText("Custom Fields"));
    await user.click(screen.getByRole("button", { name: /add custom field filter/i }));
    expect(screen.getByRole("combobox", { name: "Field" })).toHaveValue("structured_metadata");
    expect(screen.getByRole("combobox", { name: "Match" })).toHaveValue("NOT_NULL");
    expect(screen.getByRole("option", { name: "Not Null" })).toBeInTheDocument();
    expect(screen.getByRole("option", { name: "Is Null" })).toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "Equals" })).not.toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Apply" }));

    expect(onObjectFilterChange).toHaveBeenCalledWith(
      expect.objectContaining({
        customFieldCriteria: [
          expect.objectContaining({
            key: "structured_metadata",
            type: "json",
            modifier: "NOT_NULL",
            jsonPath: undefined,
          }),
        ],
      }),
    );
  });

  it("filters for long-text custom field presence without exposing content comparisons", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(customFieldDefinitionsQueryKey("video"), [
      {
        id: 3,
        key: "notes",
        label: "Notes",
        type: "longText",
        entityTypes: ["video"],
        options: [],
        filterable: false,
        sortable: false,
        isMultiValue: false,
        jsonPaths: [],
        displayOrder: 0,
      },
    ]);
    const onObjectFilterChange = vi.fn();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            isLoading={false}
            filterMode="videos"
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{}}
            onObjectFilterChange={onObjectFilterChange}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    await user.click(screen.getByRole("button", { name: "Filters" }));
    await user.click(screen.getByText("Custom Fields"));
    await user.click(screen.getByRole("button", { name: /add custom field filter/i }));
    expect(screen.getByRole("combobox", { name: "Field" })).toHaveValue("notes");
    expect(screen.getByRole("combobox", { name: "Match" })).toHaveValue("NOT_NULL");
    expect(screen.getByRole("option", { name: "Not Null" })).toBeInTheDocument();
    expect(screen.getByRole("option", { name: "Is Null" })).toBeInTheDocument();
    expect(screen.queryByRole("option", { name: "Equals" })).not.toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Apply" }));

    expect(onObjectFilterChange).toHaveBeenCalledWith(
      expect.objectContaining({
        customFieldCriteria: [
          expect.objectContaining({
            key: "notes",
            type: "longText",
            modifier: "NOT_NULL",
          }),
        ],
      }),
    );
  });

  it.each([
    {
      state: "revoked paths",
      definitions: [
        {
          id: 2,
          key: "structured_metadata",
          label: "Structured Metadata",
          type: "json" as const,
          entityTypes: ["video" as const],
          options: [],
          filterable: false,
          sortable: false,
          isMultiValue: false,
          jsonPaths: [
            { path: "/profile/score", label: "Score", type: "number" as const, filterable: false, sortable: false },
          ],
          displayOrder: 0,
        },
      ],
      fieldDisabled: false,
      addDisabled: false,
    },
    {
      state: "deleted fields",
      definitions: [],
      fieldDisabled: true,
      addDisabled: true,
    },
  ])(
    "keeps JSON filter and sort targets visible as unavailable for $state",
    async ({ definitions, fieldDisabled, addDisabled }) => {
      const user = userEvent.setup();
      const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
      queryClient.setQueryData(customFieldDefinitionsQueryKey("video"), definitions);
      const staleSort = "custom-json:number:structured_metadata:%2Fprofile%2Fscore";

      render(
        <QueryClientProvider client={queryClient}>
          <RouteRegistryProvider>
            <ListPage
              title="Videos"
              filter={{ page: 1, perPage: 40, sort: staleSort, direction: "asc" }}
              onFilterChange={vi.fn()}
              totalCount={0}
              isLoading={false}
              filterMode="videos"
              criteriaDefinitions={VIDEO_CRITERIA}
              objectFilter={{
                customFieldCriteria: [
                  {
                    key: "structured_metadata",
                    jsonPath: "/profile/score",
                    type: "number",
                    modifier: "GREATER_THAN",
                    value: "10",
                  },
                ],
              }}
              onObjectFilterChange={vi.fn()}
              sortOptions={[{ value: "updated_at", label: "Updated" }]}
            >
              <div>content</div>
            </ListPage>
          </RouteRegistryProvider>
        </QueryClientProvider>,
      );

      expect(screen.getByRole("combobox", { name: "Primary sort" })).toHaveValue(staleSort);
      expect(
        screen.getByRole("option", { name: "Unavailable custom sort: structured_metadata › /profile/score" }),
      ).toBeInTheDocument();

      await user.click(screen.getByRole("button", { name: /Filters/ }));
      await user.click(screen.getAllByText("Custom Fields").at(-1)!);

      expect(screen.getByRole("combobox", { name: "Field" })).toHaveValue("structured_metadata");
      expect(
        screen.getByRole("option", { name: fieldDisabled ? "structured_metadata" : "Structured Metadata" }),
      ).toHaveProperty("disabled", fieldDisabled);
      expect(screen.getByRole("combobox", { name: "Target" })).toHaveValue("structured_metadata:%2Fprofile%2Fscore");
      expect(screen.getByRole("option", { name: "/profile/score (Unavailable)" })).toBeDisabled();
      expect(screen.getByRole("button", { name: /add custom field filter/i })).toHaveProperty("disabled", addDisabled);
    },
  );

  it("applies the visible default when a boolean JSON filter is added", async () => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(customFieldDefinitionsQueryKey("video"), [
      {
        id: 3,
        key: "structured_metadata",
        label: "Structured Metadata",
        type: "json",
        entityTypes: ["video"],
        options: [],
        filterable: false,
        sortable: false,
        isMultiValue: false,
        jsonPaths: [{ path: "/reviewed", label: "Reviewed", type: "boolean", filterable: true, sortable: false }],
      },
    ]);
    const onObjectFilterChange = vi.fn();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            filterMode="videos"
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{}}
            onObjectFilterChange={onObjectFilterChange}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    await user.click(screen.getByRole("button", { name: "Filters" }));
    await user.click(screen.getByText("Custom Fields"));
    await user.click(screen.getByRole("button", { name: /add custom field filter/i }));
    await user.selectOptions(screen.getByRole("combobox", { name: "Target" }), "structured_metadata:%2Freviewed");
    expect(screen.getByRole("combobox", { name: "Value" })).toHaveValue("true");
    await user.click(screen.getByRole("button", { name: "Apply" }));

    expect(onObjectFilterChange).toHaveBeenCalledWith(
      expect.objectContaining({
        customFieldCriteria: [
          expect.objectContaining({
            key: "structured_metadata",
            jsonPath: "/reviewed",
            type: "boolean",
            value: "true",
          }),
        ],
      }),
    );
  });

  it.each([
    ["empty", ""],
    ["whitespace-only", "   "],
  ])("submits an exact %s JSON text filter", async (_description, value) => {
    const user = userEvent.setup();
    const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    queryClient.setQueryData(customFieldDefinitionsQueryKey("video"), [
      {
        id: 4,
        key: "structured_metadata",
        label: "Structured Metadata",
        type: "json",
        entityTypes: ["video"],
        options: [],
        filterable: false,
        sortable: false,
        isMultiValue: false,
        jsonPaths: [{ path: "/label", label: "Label", type: "text", filterable: true, sortable: false }],
      },
    ]);
    const onObjectFilterChange = vi.fn();

    render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={0}
            filterMode="videos"
            criteriaDefinitions={VIDEO_CRITERIA}
            objectFilter={{}}
            onObjectFilterChange={onObjectFilterChange}
          >
            <div>content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );

    await user.click(screen.getByRole("button", { name: "Filters" }));
    await user.click(screen.getByText("Custom Fields"));
    await user.click(screen.getByRole("button", { name: /add custom field filter/i }));
    await user.selectOptions(screen.getByRole("combobox", { name: "Target" }), "structured_metadata:%2Flabel");
    if (value) await user.type(screen.getByRole("textbox", { name: "Value" }), value);
    await user.click(screen.getByRole("button", { name: "Apply" }));

    expect(onObjectFilterChange).toHaveBeenCalledWith(
      expect.objectContaining({
        customFieldCriteria: [
          expect.objectContaining({
            key: "structured_metadata",
            jsonPath: "/label",
            type: "text",
            value,
          }),
        ],
      }),
    );
  });
});

describe("ListPage sticky toolbar", () => {
  const expandedToolbarHeight = 144;
  const dockedSelectionBarHeight = 86;
  // The selection bar's laid-out size and position; a held anchor reports its held height, like a browser would.
  let inlineSelectionBarHeight = 126;
  let selectionAnchorBottom = 300;
  let nav: HTMLElement;
  let restoreLayout: () => void;

  beforeEach(() => {
    nav = document.createElement("nav");
    nav.className = "cove-navbar";
    nav.getBoundingClientRect = () => ({ height: 48 }) as DOMRect;
    document.body.appendChild(nav);
    // jsdom lays nothing out: place every element (the sentinel included) below the navbar until a test scrolls, and
    // give the toolbar wrapper an expanded height to hold while condensed.
    inlineSelectionBarHeight = 126;
    selectionAnchorBottom = 300;
    const rectSpy = vi.spyOn(HTMLElement.prototype, "getBoundingClientRect").mockImplementation(function (
      this: HTMLElement,
    ) {
      if (this.classList.contains("list-page-selection-anchor")) {
        const height = this.style.height ? parseFloat(this.style.height) : inlineSelectionBarHeight;
        return { top: selectionAnchorBottom - height, bottom: selectionAnchorBottom, height } as DOMRect;
      }
      if (this.classList.contains("list-page-selection-dock")) {
        return { top: 700, bottom: 700 + dockedSelectionBarHeight, height: dockedSelectionBarHeight } as DOMRect;
      }
      return { top: 60, bottom: 60, height: 0 } as DOMRect;
    });
    const scrollBy = window.scrollBy;
    window.scrollBy = vi.fn() as typeof window.scrollBy;
    const offsetHeight = Object.getOwnPropertyDescriptor(HTMLElement.prototype, "offsetHeight")!;
    Object.defineProperty(HTMLElement.prototype, "offsetHeight", {
      configurable: true,
      get(this: HTMLElement) {
        return this.classList.contains("list-page-sticky") ? expandedToolbarHeight : 0;
      },
    });
    restoreLayout = () => {
      rectSpy.mockRestore();
      window.scrollBy = scrollBy;
      Object.defineProperty(HTMLElement.prototype, "offsetHeight", offsetHeight);
      document.documentElement.style.scrollPaddingTop = "";
      document.documentElement.style.scrollPaddingBottom = "";
      nav.remove();
    };
  });

  afterEach(() => restoreLayout());

  const renderListPage = (onFilterChange = vi.fn()) => {
    const queryClient = new QueryClient();
    const { container } = render(
      <QueryClientProvider client={queryClient}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={onFilterChange}
            totalCount={120}
            loadState={{ status: "success", data: {} }}
            onNew={vi.fn()}
            selectedIds={new Set([1, 2])}
            onSelectNone={vi.fn()}
            selectionActions={<button type="button">Bulk edit</button>}
          >
            <div>collection content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>,
    );
    const sticky = container.querySelector<HTMLElement>(".list-page-sticky")!;
    return { sticky, sentinel: sticky.previousElementSibling as HTMLElement };
  };

  // Scroll handling is throttled to animation frames; flush one so the assertion sees its result.
  const scrollTo = async (sentinel: HTMLElement, top: number) => {
    sentinel.getBoundingClientRect = () => ({ top }) as DOMRect;
    await act(async () => {
      fireEvent.scroll(window);
      await new Promise((resolve) => window.requestAnimationFrame(resolve));
    });
  };

  it("keeps the toolbar and selection bar pinned under the navbar and condenses them once scrolled past", async () => {
    const onFilterChange = vi.fn();
    const { sticky, sentinel } = renderListPage(onFilterChange);

    expect(sticky).toHaveStyle({ top: "48px" });
    expect(sticky).toContainElement(screen.getByText("2 selected"));
    expect(sticky).toContainElement(screen.getByRole("button", { name: "Bulk edit" }));
    expect(sticky).not.toHaveClass("list-page-sticky-condensed");
    expect(within(sticky).queryByRole("button", { name: "Back to top" })).not.toBeInTheDocument();

    // jsdom has no stylesheet; stand in for the lg:sticky layout.
    sticky.style.position = "sticky";
    await scrollTo(sentinel, -600);

    expect(sticky).toHaveClass("list-page-sticky-condensed");
    expect(within(sticky).getByRole("button", { name: "Back to top" })).toBeInTheDocument();
    // The wrapper keeps reserving the expanded height so the content below does not move.
    expect(sticky.style.height).toBe(`${expandedToolbarHeight}px`);
    expect(screen.queryByRole("button", { name: "+ New" })).not.toBeInTheDocument();
    expect(
      screen.getByRole("button", { name: "+ New", hidden: true }).closest(".list-page-operations"),
    ).toHaveAttribute("hidden");
    expect(sticky).toContainElement(screen.getByText("2 selected"));
    expect(within(sticky).getByText(/Page/)).toHaveTextContent("Page 1 / 3");

    fireEvent.click(within(sticky).getByRole("button", { name: "Next page" }));
    expect(onFilterChange).toHaveBeenLastCalledWith({ page: 2, perPage: 40 });

    await scrollTo(sentinel, 60);

    expect(sticky).not.toHaveClass("list-page-sticky-condensed");
    expect(sticky.style.height).toBe("");
    expect(screen.getByRole("button", { name: "+ New" }).closest(".list-page-operations")).not.toHaveAttribute(
      "hidden",
    );
  });

  it("is lifted above the navbar while it contains a dialog", () => {
    const { sticky } = renderListPage();

    // jsdom applies no stylesheet, so check the class. `has-[...]` would wrap the selector in `:is()`, which leaves the
    // toolbar lifted in Firefox after a dialog is removed together with the selection bar.
    expect(sticky).toHaveClass("lg:[&:has(.fixed.inset-0,[role=dialog])]:z-[150]");
  });

  it("does not condense a toolbar that is not sticky", async () => {
    const { sticky, sentinel } = renderListPage();
    await scrollTo(sentinel, -600);

    expect(sticky).not.toHaveClass("list-page-sticky-condensed");
    expect(screen.getByRole("button", { name: "+ New" })).toBeInTheDocument();
  });

  it("waits for keyboard focus to leave a control that condensing hides", async () => {
    const { sticky, sentinel } = renderListPage();
    sticky.style.position = "sticky";
    const newButton = screen.getByRole("button", { name: "+ New" });
    // jsdom does not track keyboard modality; report the focus as keyboard focus.
    const matches = newButton.matches.bind(newButton);
    Object.defineProperty(newButton, "matches", {
      value: (selector: string) => selector === ":focus-visible" || matches(selector),
    });
    newButton.focus();

    await scrollTo(sentinel, -600);
    expect(sticky).not.toHaveClass("list-page-sticky-condensed");
    expect(newButton).toHaveFocus();

    await act(async () => {
      newButton.blur();
      fireEvent.focusOut(newButton);
      await new Promise((resolve) => window.requestAnimationFrame(resolve));
    });
    expect(sticky).toHaveClass("list-page-sticky-condensed");
  });

  it("condenses while focus is on a control that stays visible", async () => {
    const { sticky, sentinel } = renderListPage();
    sticky.style.position = "sticky";
    const search = screen.getByRole("textbox", { name: "Search list" });
    search.focus();

    await scrollTo(sentinel, -600);
    expect(sticky).toHaveClass("list-page-sticky-condensed");
    expect(search).toHaveFocus();
  });

  it("moves focus from the condensed pager to the search before expanding, and reserves scroll padding while pinned", async () => {
    const { sticky, sentinel } = renderListPage();
    sticky.style.position = "sticky";

    await scrollTo(sentinel, -600);
    expect(document.documentElement.style.scrollPaddingTop).toBe("48px");
    within(sticky).getByRole("button", { name: "Back to top" }).focus();

    await scrollTo(sentinel, 60);
    expect(sticky).not.toHaveClass("list-page-sticky-condensed");
    expect(screen.getByRole("textbox", { name: "Search list" })).toHaveFocus();
    expect(document.documentElement.style.scrollPaddingTop).toBe("");
  });

  it("stays in normal flow inside its own scroll container", async () => {
    const queryClient = new QueryClient();
    const { container } = render(
      <div style={{ overflowY: "auto" }}>
        <QueryClientProvider client={queryClient}>
          <RouteRegistryProvider>
            <ListPage title="Videos" filter={{ page: 1, perPage: 40 }} onFilterChange={vi.fn()} totalCount={120}>
              <div>collection content</div>
            </ListPage>
          </RouteRegistryProvider>
        </QueryClientProvider>
      </div>,
    );
    const sticky = container.querySelector<HTMLElement>(".list-page-sticky")!;
    expect(sticky).not.toHaveClass("lg:sticky");
    expect(sticky.style.top).toBe("");

    sticky.style.position = "sticky";
    await scrollTo(sticky.previousElementSibling as HTMLElement, -600);
    expect(sticky).not.toHaveClass("list-page-sticky-condensed");
  });

  describe("below the pinned breakpoint", () => {
    const scrollAnchorTo = async (bottom: number) => {
      selectionAnchorBottom = bottom;
      await act(async () => {
        fireEvent.scroll(window);
        await new Promise((resolve) => window.requestAnimationFrame(resolve));
      });
    };

    const renderSelection = (selectedIds: Set<number>, onSelectNone = vi.fn()) => (
      <QueryClientProvider client={new QueryClient()}>
        <RouteRegistryProvider>
          <ListPage
            title="Videos"
            filter={{ page: 1, perPage: 40 }}
            onFilterChange={vi.fn()}
            totalCount={120}
            loadState={{ status: "success", data: {} }}
            selectedIds={selectedIds}
            onSelectNone={onSelectNone}
          >
            <div>collection content</div>
          </ListPage>
        </RouteRegistryProvider>
      </QueryClientProvider>
    );

    const spacerHeight = `${dockedSelectionBarHeight + 24}px`;
    const findSpacer = (container: HTMLElement) =>
      Array.from(container.querySelectorAll<HTMLElement>(".list-page > div[aria-hidden='true']")).find(
        (element) => element.style.height === spacerHeight,
      );

    it("docks the selection bar at the bottom once it scrolls under the navbar, holding its place in the page", async () => {
      const { sticky } = renderListPage();
      const container = sticky.closest<HTMLElement>(".list-page")!.parentElement!;
      const anchor = sticky.querySelector<HTMLElement>(".list-page-selection-anchor")!;
      const bar = screen.getByRole("group", { name: "Selection actions" });
      const bulkEdit = screen.getByRole("button", { name: "Bulk edit" });
      expect(bar).not.toHaveClass("list-page-selection-dock");
      expect(screen.queryByRole("button", { name: "Clear selection" })).not.toBeInTheDocument();

      await scrollAnchorTo(40);

      // The same element moved into the dock, so the actions keep their state.
      expect(screen.getByRole("group", { name: "Selection actions" })).toBe(bar);
      expect(bar).toHaveClass("list-page-selection-dock", "fixed");
      expect(bar).toHaveClass("[&:has(.fixed.inset-0,[role=dialog])]:z-[150]");
      expect(bar).toContainElement(bulkEdit);
      expect(screen.getByRole("button", { name: "Clear selection" })).toBeInTheDocument();
      expect(screen.queryByRole("button", { name: "Deselect all" })).not.toBeInTheDocument();
      expect(anchor.style.height).toBe(`${inlineSelectionBarHeight}px`);
      // A trailing spacer, not padding on the list (which would stop scroll anchoring when the selection clears).
      expect(findSpacer(container)).toBeDefined();
      expect(sticky.closest<HTMLElement>(".list-page")!.style.paddingBottom).toBe("");
      expect(document.documentElement.style.scrollPaddingBottom).toBe(spacerHeight);

      await scrollAnchorTo(200);

      expect(bar).not.toHaveClass("list-page-selection-dock");
      expect(screen.getByRole("button", { name: "Bulk edit" })).toBe(bulkEdit);
      expect(anchor.style.height).toBe("");
      expect(findSpacer(container)).toBeUndefined();
      expect(document.documentElement.style.scrollPaddingBottom).toBe("");
      expect(window.scrollBy).not.toHaveBeenCalled();
    });

    it("scrolls by the difference when the bar changed size while docked", async () => {
      renderListPage();
      await scrollAnchorTo(40);
      inlineSelectionBarHeight = 158;

      await scrollAnchorTo(200);

      expect(window.scrollBy).toHaveBeenCalledWith({ top: 32, behavior: "instant" });
    });

    it("starts a new selection inline and measures it afresh after one was cleared while docked", async () => {
      inlineSelectionBarHeight = 158;
      const { container, rerender } = render(renderSelection(new Set([1, 2])));
      await scrollAnchorTo(40);
      expect(screen.getByRole("group", { name: "Selection actions" })).toHaveClass("list-page-selection-dock");

      rerender(renderSelection(new Set()));
      expect(screen.queryByRole("group", { name: "Selection actions" })).not.toBeInTheDocument();
      expect(findSpacer(container)).toBeUndefined();
      expect(document.documentElement.style.scrollPaddingBottom).toBe("");

      // A smaller bar this time, starting below the navbar.
      inlineSelectionBarHeight = 126;
      selectionAnchorBottom = 300;
      rerender(renderSelection(new Set([3])));
      expect(screen.getByRole("group", { name: "Selection actions" })).not.toHaveClass("list-page-selection-dock");

      await scrollAnchorTo(40);
      expect(container.querySelector<HTMLElement>(".list-page-selection-anchor")!.style.height).toBe("126px");
      expect(window.scrollBy).not.toHaveBeenCalled();
    });

    it("clears the selection from the dock", async () => {
      const onSelectNone = vi.fn();
      render(renderSelection(new Set([1]), onSelectNone));
      await scrollAnchorTo(40);

      fireEvent.click(screen.getByRole("button", { name: "Clear selection" }));
      expect(onSelectNone).toHaveBeenCalledTimes(1);
    });

    it("keeps the selection bar in a pinned toolbar instead of docking it", async () => {
      const { sticky } = renderListPage();
      sticky.style.position = "sticky";
      await scrollAnchorTo(40);

      expect(screen.getByRole("group", { name: "Selection actions" })).not.toHaveClass("list-page-selection-dock");
    });

    it("does not dock inside its own scroll container", async () => {
      render(<div style={{ overflowY: "auto" }}>{renderSelection(new Set([1]))}</div>);
      await scrollAnchorTo(40);

      expect(screen.getByRole("group", { name: "Selection actions" })).not.toHaveClass("list-page-selection-dock");
    });
  });
});
