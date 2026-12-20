import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { GlobalSearch } from "../components/GlobalSearch";
import { reportServerResponse, resetServerAvailabilityForTests } from "../state/serverAvailability";

const { searchMock } = vi.hoisted(() => ({ searchMock: vi.fn() }));

vi.mock("../api/client", () => ({
  globalSearch: { find: searchMock },
  videos: { screenshotUrl: () => "/video" },
  entityImages: { performerImageUrl: () => "/portrait" },
}));

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({
    permissions: ["*"],
    hasPermission: () => true,
  }),
}));

vi.mock("../utils/interactionTracking", () => ({ trackInteraction: vi.fn() }));

function renderSearch(navigate = vi.fn(), launch = true) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={queryClient}>
      <GlobalSearch navigate={navigate} />
    </QueryClientProvider>,
  );
  const opener = screen.getByRole("button", { name: "Search" });
  if (launch) opener.focus();
  if (launch) fireEvent.click(opener);
  return { navigate, queryClient, opener };
}

afterEach(() => {
  // Unmount first, so the reset does not update a still-mounted component outside act.
  cleanup();
  window.history.replaceState(null, "", "/");
  resetServerAvailabilityForTests();
});

describe("GlobalSearch", () => {
  beforeEach(() => {
    vi.useFakeTimers();
    HTMLDialogElement.prototype.showModal = function () {
      this.open = true;
    };
    HTMLDialogElement.prototype.close = function () {
      this.open = false;
    };
    searchMock.mockResolvedValue({
      groups: [{ type: "video", items: [{ id: 42, title: "Matching video", subtitle: "Example studio" }] }],
      failedTypes: [],
    });
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.clearAllMocks();
  });

  it.each(["", "A + B & 雪"])(
    "opens a browser search for %s and removes only the search parameter on dismissal",
    async (term) => {
      window.history.replaceState({ page: "home" }, "", "/?keep=yes&search=" + encodeURIComponent(term) + "#anchor");
      const { opener } = renderSearch(vi.fn(), false);
      const input = screen.getByRole("searchbox");
      expect(input).toHaveValue(term);
      expect(input).toHaveFocus();
      fireEvent.keyDown(input, { key: "Escape" });
      expect(location.search).toBe("?keep=yes");
      expect(location.hash).toBe("#anchor");
      expect(history.state.page).toBe("home");
      fireEvent.click(opener);
      expect(screen.getByRole("searchbox")).toHaveValue("");
    },
  );
  it("searches on arrival and opens the result with Enter", async () => {
    history.replaceState(null, "", "/?search=Matching+video");
    const { navigate } = renderSearch(vi.fn(), false);
    await act(async () => vi.advanceTimersByTimeAsync(100));
    await act(async () => vi.advanceTimersByTimeAsync(1));
    expect(searchMock).toHaveBeenCalledWith("Matching video", 8, expect.any(AbortSignal));
    fireEvent.keyDown(screen.getByRole("searchbox"), { key: "Enter" });
    expect(navigate).toHaveBeenCalledWith({ page: "video", id: 42 });
    expect(location.search).toBe("");
  });

  it("leaves list search parameters alone", () => {
    history.replaceState(null, "", "/videos?search=local");
    renderSearch(vi.fn(), false);
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(location.search).toBe("?search=local");
  });

  it("handles history traversal and leaves ordinary searches out of the URL", () => {
    renderSearch(vi.fn(), false);
    history.replaceState(null, "", "/?search=two+words");
    fireEvent.popState(window);
    expect(screen.getByRole("searchbox")).toHaveValue("two words");
    history.replaceState(null, "", "/");
    fireEvent.popState(window);
    expect(screen.queryByRole("dialog")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Search" }));
    fireEvent.change(screen.getByRole("searchbox"), { target: { value: "local" } });
    expect(location.search).toBe("");
  });
  it("debounces rapid typing into one consolidated request", async () => {
    renderSearch();
    const input = screen.getByRole("searchbox", { name: "Search all..." });

    fireEvent.change(input, { target: { value: "quick" } });
    fireEvent.change(input, { target: { value: "quick search" } });

    expect(searchMock).not.toHaveBeenCalled();
    await act(async () => vi.advanceTimersByTime(99));
    expect(searchMock).not.toHaveBeenCalled();
    await act(async () => {
      vi.advanceTimersByTime(1);
      await Promise.resolve();
    });
    await act(async () => {
      vi.advanceTimersByTime(0);
      await Promise.resolve();
    });

    expect(searchMock).toHaveBeenCalledTimes(1);
    expect(searchMock).toHaveBeenCalledWith("quick search", 8, expect.any(AbortSignal));
    expect(screen.getAllByText("Matching video")).toHaveLength(1);
  });

  it("navigates search results with the arrow keys and opens the active result", async () => {
    searchMock.mockResolvedValue({
      groups: [
        {
          type: "video",
          items: [
            { id: 42, title: "First match", subtitle: "Example studio" },
            { id: 84, title: "Second match", subtitle: "Another studio" },
          ],
        },
      ],
      failedTypes: [],
    });
    const { navigate } = renderSearch();
    const input = screen.getByRole("searchbox", { name: "Search all..." });
    act(() => input.focus());

    fireEvent.change(input, { target: { value: "test" } });
    await act(async () => {
      vi.advanceTimersByTime(100);
      await Promise.resolve();
    });
    await act(async () => {
      vi.advanceTimersByTime(0);
      await Promise.resolve();
    });

    fireEvent.keyDown(input, { key: "ArrowDown" });
    const first = screen.getByRole("button", { name: /First match/ });
    expect(first).toHaveFocus();
    fireEvent.keyDown(first, { key: "ArrowRight" });
    const second = screen.getByRole("button", { name: /Second match/ });
    expect(second).toHaveFocus();
    fireEvent.keyDown(second, { key: "ArrowLeft" });
    expect(first).toHaveFocus();
    fireEvent.click(first);
    expect(navigate).toHaveBeenCalledWith({ page: "video", id: 42 });
  });

  it.each([false, true])("opens the exact performer unless scoped to videos (scoped %s)", async (scoped) => {
    searchMock.mockResolvedValue({
      groups: [
        { type: "video", items: [{ id: 1, title: "Example Name" }] },
        { type: "performer", items: [{ id: 2, title: "Example Name" }] },
      ],
      failedTypes: [],
    });
    const { navigate } = renderSearch();
    const input = screen.getByRole("searchbox");
    fireEvent.change(input, { target: { value: "example name" } });
    await act(async () => vi.advanceTimersByTimeAsync(105));
    await act(async () => vi.advanceTimersByTimeAsync(1));
    expect(screen.getByText("Best match")).toBeVisible();
    expect(screen.getAllByText("Example Name")).toHaveLength(2);
    fireEvent.keyDown(input, { key: "ArrowDown" });
    expect(document.activeElement?.querySelector("img")).toHaveAttribute("src", "/portrait");
    fireEvent.keyDown(document.activeElement!, { key: "ArrowUp" });
    if (scoped) {
      fireEvent.click(screen.getByRole("tab", { name: "Videos" }));
      await act(async () => vi.advanceTimersByTimeAsync(5));
    }
    expect(screen.getAllByText("Example Name")).toHaveLength(scoped ? 1 : 2);
    fireEvent.keyDown(input, { key: "Enter" });
    expect(navigate).toHaveBeenCalledWith(scoped ? { page: "video", id: 1 } : { page: "performer", id: 2 });
  });

  it("uses a single category stop and cycles without losing the query", () => {
    renderSearch();
    const input = screen.getByRole("searchbox");
    fireEvent.change(input, { target: { value: "abc" } });
    const tabs = screen.getAllByRole("tab");
    expect(tabs.filter((t) => t.tabIndex === 0)).toEqual([tabs[0]]);
    tabs[0].focus();
    for (const [key, index] of [
      ["ArrowLeft", tabs.length - 1],
      ["Home", 0],
      ["ArrowRight", 1],
      ["End", tabs.length - 1],
    ] as const) {
      fireEvent.keyDown(document.activeElement!, { key });
      expect(tabs[index]).toHaveFocus();
      expect(tabs[index]).toHaveAttribute("aria-selected", "true");
      expect(tabs.filter((t) => t.tabIndex === 0)).toEqual([tabs[index]]);
    }
    input.focus();
    fireEvent.keyDown(input, { key: "ArrowRight", altKey: true });
    expect(tabs[0]).toHaveAttribute("aria-selected", "true");
    expect(input).toHaveValue("abc");
    expect(input).toHaveFocus();
  });
  it("blurs search and its launcher on Escape", () => {
    const { opener } = renderSearch();
    const input = screen.getByRole("searchbox");
    expect(input).toHaveFocus();
    fireEvent.keyDown(input, { key: "Tab" });
    expect(screen.getByRole("dialog")).toBeVisible();
    fireEvent.keyDown(input, { key: "Escape" });
    expect(screen.queryByRole("dialog")).toBeNull();
    expect(opener).not.toHaveFocus();
    expect(input).not.toHaveFocus();
  });

  it("does not search terms shorter than two trimmed characters", async () => {
    renderSearch();

    fireEvent.change(screen.getByRole("searchbox", { name: "Search all..." }), { target: { value: "a " } });
    await act(async () => vi.advanceTimersByTime(500));

    expect(searchMock).not.toHaveBeenCalled();
  });

  it("cancels an in-flight request when a newer term is committed", async () => {
    searchMock.mockImplementationOnce(() => new Promise(() => {}));
    renderSearch();
    const input = screen.getByRole("searchbox", { name: "Search all..." });

    fireEvent.change(input, { target: { value: "first term" } });
    await act(async () => {
      vi.advanceTimersByTime(100);
      await Promise.resolve();
    });
    const firstSignal = searchMock.mock.calls[0][2] as AbortSignal;
    expect(firstSignal.aborted).toBe(false);

    fireEvent.change(input, { target: { value: "newer term" } });
    await act(async () => {
      vi.advanceTimersByTime(100);
      await Promise.resolve();
    });

    expect(firstSignal.aborted).toBe(true);
    expect(searchMock).toHaveBeenCalledTimes(2);
    expect(searchMock.mock.calls[1][0]).toBe("newer term");
  });

  it("reports a search failure instead of claiming there are no results", async () => {
    searchMock.mockRejectedValue(new Error("Search API unavailable"));
    renderSearch();

    fireEvent.change(screen.getByRole("searchbox", { name: "Search all..." }), { target: { value: "test" } });
    await act(async () => {
      vi.advanceTimersByTime(100);
      await Promise.resolve();
    });
    await act(async () => {
      vi.advanceTimersByTime(0);
      await Promise.resolve();
    });

    expect(screen.getAllByRole("alert")).not.toHaveLength(0);
    expect(screen.getAllByText("Search could not be completed.")).not.toHaveLength(0);
    expect(screen.queryByText(/No results found/)).not.toBeInTheDocument();

    const callsBeforeRetry = searchMock.mock.calls.length;
    fireEvent.click(screen.getAllByRole("button", { name: "Try again" })[0]);
    await act(async () => {
      vi.advanceTimersByTime(0);
      await Promise.resolve();
    });
    expect(searchMock).toHaveBeenCalledTimes(callsBeforeRetry + 1);
  });

  it("explains a confirmed outage when every search scope fails", async () => {
    reportServerResponse(new Response(null, { status: 502 }));
    searchMock.mockRejectedValue(new Error("Search API unavailable"));
    renderSearch();

    fireEvent.change(screen.getByRole("searchbox", { name: "Search all..." }), { target: { value: "test" } });
    await act(async () => {
      vi.advanceTimersByTime(100);
      await Promise.resolve();
    });
    await act(async () => {
      vi.advanceTimersByTime(0);
      await Promise.resolve();
    });

    expect(screen.getAllByText("Cove can’t reach the server right now.")).not.toHaveLength(0);
    expect(screen.queryByText("Cove could not load any searchable library.")).not.toBeInTheDocument();
  });

  it("offers a retry when only the selected category fails", async () => {
    searchMock.mockResolvedValue({
      groups: [{ type: "performer", items: [{ id: 2, title: "Example" }] }],
      failedTypes: ["video"],
    });
    renderSearch();
    fireEvent.click(screen.getByRole("tab", { name: "Videos" }));
    fireEvent.change(screen.getByRole("searchbox"), { target: { value: "Example" } });
    await act(async () => vi.advanceTimersByTimeAsync(100));
    await act(async () => vi.advanceTimersByTimeAsync(1));
    expect(screen.getByRole("alert")).toHaveTextContent("Search failed for Videos.");
    expect(screen.getByRole("button", { name: "Try again" })).toBeVisible();
    expect(screen.queryByText(/No results/)).toBeNull();
  });

  it("distinguishes partial failures from an empty successful search", async () => {
    searchMock.mockResolvedValue({ groups: [], failedTypes: ["video"] });
    renderSearch();

    fireEvent.change(screen.getByRole("searchbox", { name: "Search all..." }), { target: { value: "test" } });
    await act(async () => {
      vi.advanceTimersByTime(100);
      await Promise.resolve();
    });
    await act(async () => {
      vi.advanceTimersByTime(0);
      await Promise.resolve();
    });

    expect(screen.getAllByText("Search failed for Videos.")).not.toHaveLength(0);
    expect(screen.getAllByText(/No results found in the searches that completed/)).not.toHaveLength(0);
    expect(screen.queryByText("Search could not be completed.")).not.toBeInTheDocument();
  });
});
