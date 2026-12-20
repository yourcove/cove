import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";

const mocks = vi.hoisted(() => ({
  registrySearch: vi.fn(),
}));

vi.mock("../api/client", async (importOriginal) => {
  const actual = await importOriginal<typeof import("../api/client")>();
  return {
    ...actual,
    extensions: {
      ...actual.extensions,
      list: vi.fn().mockResolvedValue([]),
      registrySearch: mocks.registrySearch,
      registryGetCategories: vi.fn().mockResolvedValue([]),
      registryCheckUpdates: vi.fn().mockResolvedValue([]),
    },
  };
});

vi.mock("../extensions/ExtensionLoader", () => ({
  useExtensions: () => ({
    manifest: { tutorialTopics: [] },
    refreshManifest: vi.fn().mockResolvedValue({ tutorialTopics: [] }),
  }),
}));

import { FindAndInstallExtensions } from "../pages/SettingsPage";

function renderPanel() {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <FindAndInstallExtensions />
    </QueryClientProvider>,
  );
  return queryClient;
}

const lastSearch = () => mocks.registrySearch.mock.calls.at(-1)?.[0];

describe("Discover extensions sort", () => {
  beforeEach(() => {
    // Enough results for a second page so the pager is shown.
    mocks.registrySearch.mockReset().mockResolvedValue({
      items: [{ id: "com.example.one", name: "Example One", version: "1.0.0", categories: ["metadata"] }],
      totalCount: 45,
      page: 1,
      pageSize: 20,
    });
  });

  it("defaults to the registry's own order and does not send a sort parameter", async () => {
    renderPanel();

    const sort = screen.getByRole("combobox", { name: "Sort extensions" });
    expect(sort).toHaveValue("");
    expect(sort).toHaveDisplayValue("Default order");
    await waitFor(() => expect(mocks.registrySearch).toHaveBeenCalled());
    expect(lastSearch()).toMatchObject({ page: 1 });
    expect(lastSearch().sort).toBeUndefined();
  });

  it.each([
    ["Recently updated", "updated"],
    ["Name (A–Z)", "name"],
  ])("sends sort=%s as %s", async (label, sortValue) => {
    const user = userEvent.setup();
    renderPanel();
    await waitFor(() => expect(mocks.registrySearch).toHaveBeenCalled());

    await user.selectOptions(screen.getByRole("combobox", { name: "Sort extensions" }), label);

    await waitFor(() => expect(lastSearch()).toMatchObject({ sort: sortValue, page: 1 }));
  });

  it("combines the sort with search and type filters and resets to the first page", async () => {
    const user = userEvent.setup();
    renderPanel();
    await waitFor(() => expect(mocks.registrySearch).toHaveBeenCalled());

    await user.selectOptions(screen.getByTitle("Filter by extension type"), "scraper");
    await user.type(screen.getByPlaceholderText("Search the extension registry..."), "tag");
    // The pager stays on screen, disabled, while the typed search loads; wait for its answer before paging.
    await waitFor(() => expect(screen.getByRole("button", { name: "Next page" })).toBeEnabled());
    await user.click(screen.getByRole("button", { name: "Next page" }));
    await waitFor(() => expect(lastSearch()).toMatchObject({ page: 2 }));

    await user.selectOptions(screen.getByRole("combobox", { name: "Sort extensions" }), "Recently updated");

    await waitFor(() =>
      expect(lastSearch()).toEqual(expect.objectContaining({ q: "tag", type: "scraper", sort: "updated", page: 1 })),
    );
  });
});

describe("Discover extensions search while typing", () => {
  const searchBox = () => screen.getByPlaceholderText("Search the extension registry...");
  const resultFor = (name: string, totalCount = name ? 1 : 0) => ({
    items: name ? [{ id: `com.example.${name.toLowerCase()}`, name, version: "1.0.0", categories: [] }] : [],
    totalCount,
    page: 1,
    pageSize: 20,
  });

  it("keeps the current results on screen, with their actions and paging disabled, while a typed search loads", async () => {
    mocks.registrySearch
      .mockReset()
      .mockImplementation(({ q }: { q?: string }) =>
        q ? new Promise(() => {}) : Promise.resolve(resultFor("Alpha", 45)),
      );
    const user = userEvent.setup();
    renderPanel();
    const card = await screen.findByText("Alpha");
    expect(screen.getByRole("button", { name: /Install/ })).toBeEnabled();
    expect(screen.getByRole("button", { name: "Next page" })).toBeEnabled();

    await user.type(searchBox(), "al");
    await waitFor(() => expect(lastSearch()).toMatchObject({ q: "al" }));

    expect(screen.getByText("Alpha")).toBe(card);
    expect(screen.getByRole("button", { name: /Install/ })).toBeDisabled();
    expect(screen.getByRole("button", { name: "Next page" })).toBeDisabled();
  });

  it("does not report no matches for text whose search has not answered", async () => {
    mocks.registrySearch
      .mockReset()
      .mockImplementation(({ q }: { q?: string }) =>
        q === "zz" ? Promise.resolve(resultFor("")) : q ? new Promise(() => {}) : Promise.resolve(resultFor("Alpha")),
      );
    const user = userEvent.setup();
    renderPanel();
    await screen.findByText("Alpha");

    await user.type(searchBox(), "zz");
    expect(await screen.findByText("No extensions found matching your search.")).toBeInTheDocument();

    await user.type(searchBox(), "z");
    await waitFor(() => expect(lastSearch()).toMatchObject({ q: "zzz" }));

    expect(screen.queryByText("No extensions found matching your search.")).not.toBeInTheDocument();
  });

  it("reports a failed search as a failure rather than as no matches", async () => {
    mocks.registrySearch
      .mockReset()
      .mockImplementation(({ q }: { q?: string }) =>
        q ? Promise.reject(new Error("API Error 502: Bad Gateway")) : Promise.resolve(resultFor("Alpha")),
      );
    const user = userEvent.setup();
    renderPanel();
    await screen.findByText("Alpha");

    await user.type(searchBox(), "a");

    expect(await screen.findByText("Could not search the extension registry")).toBeInTheDocument();
    expect(screen.queryByText("No extensions found matching your search.")).not.toBeInTheDocument();
  });

  it("keeps the results on screen when a refresh of them fails", async () => {
    mocks.registrySearch.mockReset().mockResolvedValueOnce(resultFor("Alpha"));
    const queryClient = renderPanel();
    await screen.findByText("Alpha");

    mocks.registrySearch.mockRejectedValue(new Error("API Error 502: Bad Gateway"));
    await queryClient.refetchQueries({ queryKey: ["registry-search"] });

    await waitFor(() => expect(mocks.registrySearch).toHaveBeenCalledTimes(2));
    expect(screen.getByText("Alpha")).toBeInTheDocument();
    expect(screen.queryByText("Could not search the extension registry")).not.toBeInTheDocument();
  });
});
