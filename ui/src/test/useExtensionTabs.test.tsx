import { render, renderHook, screen, waitFor } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { useExtensionTabs } from "../components/useExtensionTabs";

const { fetchCount, extensionTabs, loading } = vi.hoisted(() => ({
  fetchCount: vi.fn(),
  loading: { loaded: true, settled: true },
  extensionTabs: {
    current: [{ key: "missing-videos", label: "Missing Videos", countEndpoint: "/counts/{entityId}" }] as Record<
      string,
      unknown
    >[],
  },
}));
vi.mock("../extensions/ExtensionLoader", () => ({
  useExtensions: () => ({
    getTabsForPage: () => extensionTabs.current,
    getExtensionRevision: () => 0,
    resolveComponent: () => null,
    loaded: loading.loaded,
  }),
  useExtensionRuntimeSettled: () => loading.settled,
}));
vi.mock("../state/serverAvailability", () => ({ serverAwareFetch: fetchCount }));

describe("extension counts", () => {
  it("removes a previous count when the next record has no measurement", async () => {
    fetchCount.mockResolvedValueOnce({ ok: true, json: async () => ({ count: 7 }) });
    const { result, rerender } = renderHook(({ id }) => useExtensionTabs("performer", [], id), {
      initialProps: { id: 1 },
    });
    await waitFor(() => expect(result.current.allTabs[0].count).toBe(7));
    fetchCount.mockResolvedValueOnce({ ok: true, json: async () => ({ count: null }) });
    rerender({ id: 2 });
    await waitFor(() => expect(result.current.allTabs[0].count).toBeUndefined());
    expect(result.current.extensionCounts).toEqual([]);
  });

  it("preserves a measured zero in the tab and summary", async () => {
    fetchCount.mockResolvedValueOnce({ ok: true, json: async () => ({ count: 0 }) });
    const { result } = renderHook(() => useExtensionTabs("performer", [], 1));
    await waitFor(() => expect(result.current.allTabs[0].count).toBe(0));
    expect(result.current.extensionCounts[0].count).toBe(0);
  });
});

describe("an extension tab that is opened before extensions load", () => {
  function TabContent({ tab }: { tab: string }) {
    return <>{useExtensionTabs("performer", []).renderExtensionTab(tab, 1)}</>;
  }

  afterEach(() => {
    loading.loaded = true;
    loading.settled = true;
  });

  it("shows a spinner, then a message when loading takes too long, and nothing when no extension has the tab", () => {
    loading.loaded = false;
    loading.settled = false;
    const { container, rerender } = render(<TabContent tab="ext:cuts" />);
    expect(screen.getByRole("status", { name: "Loading tab" })).toBeInTheDocument();

    loading.settled = true;
    rerender(<TabContent tab="ext:cuts" />);
    expect(screen.getByRole("status")).toHaveTextContent("This tab is not available yet");

    loading.loaded = true;
    rerender(<TabContent tab="ext:cuts" />);
    expect(container).toBeEmptyDOMElement();
  });
});

describe("extension tab icons", () => {
  it("gives each tab and its count the icon it declares, Puzzle for an unknown name, and none when undeclared", async () => {
    const original = extensionTabs.current;
    extensionTabs.current = [
      { key: "cuts", label: "Cuts", icon: "scissors", countEndpoint: "/counts/{entityId}" },
      { key: "plain", label: "Plain" },
      { key: "typo", label: "Typo", icon: "not-an-icon" },
    ];
    fetchCount.mockResolvedValueOnce({ ok: true, json: async () => ({ count: 3 }) });
    try {
      const { result } = renderHook(() => useExtensionTabs("performer", [], 1));
      await waitFor(() => expect(result.current.extensionCounts).toHaveLength(1));
      const [cuts, plain, typo] = result.current.allTabs;
      expect(plain.icon).toBeUndefined();
      const { container } = render(
        <>
          <span data-testid="cuts">{cuts.icon}</span>
          <span data-testid="typo">{typo.icon}</span>
          <span data-testid="count">{result.current.extensionCounts[0].icon}</span>
        </>,
      );
      // An unknown name still marks the tab as an extension one, as it does in the top navigation.
      expect(container.querySelector("[data-testid=typo] .lucide-puzzle")).not.toBeNull();
      await waitFor(() => expect(container.querySelector("[data-testid=cuts] .lucide-scissors")).not.toBeNull());
      await waitFor(() => expect(container.querySelector("[data-testid=count] .lucide-scissors")).not.toBeNull());
    } finally {
      extensionTabs.current = original;
    }
  });
});
