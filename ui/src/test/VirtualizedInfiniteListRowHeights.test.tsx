import { act, render } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { VirtualizedInfiniteList } from "../components/VirtualizedInfiniteList";

// jsdom has no layout, so the heights the grid measures are supplied here: a row is as tall as its
// tallest card (`data-h`) plus the grid's bottom padding.
const GAP = 12;
const VIEWPORT_HEIGHT = 800;
const CONTAINER_WIDTH = 375;

function rowHeight(row: Element) {
  const cards = [...row.querySelectorAll<HTMLElement>("[data-h]")];
  return Math.max(...cards.map((card) => Number(card.dataset.h))) + GAP;
}

// Reports each observed element's size once, asynchronously, like the browser does on observe().
class ResizeObserverMock {
  constructor(private readonly callback: ResizeObserverCallback) {}
  observe(target: Element) {
    queueMicrotask(() => {
      if (!target.isConnected) return;
      const blockSize = target.hasAttribute("data-index") ? rowHeight(target) : 0;
      this.callback(
        [{ target, borderBoxSize: [{ blockSize, inlineSize: CONTAINER_WIDTH }] } as unknown as ResizeObserverEntry],
        this as unknown as ResizeObserver,
      );
    });
  }
  unobserve() {}
  disconnect() {}
}

interface Item {
  id: number;
  height: number;
}

// Cards of several heights, as on a real list: one- and two-line titles, with or without badges.
const HEIGHTS = [270, 292, 318, 356];
const items: Item[] = Array.from({ length: 400 }, (_, id) => ({ id, height: HEIGHTS[(id * 7919 + 13) % 4] }));

function mountedRows(container: HTMLElement) {
  return [...container.querySelectorAll<HTMLElement>("[data-index]")]
    .map((element) => ({
      index: Number(element.dataset.index),
      top: Number(/translateY\((-?[\d.]+)px\)/.exec(element.style.transform)?.[1]),
      height: rowHeight(element),
    }))
    .sort((a, b) => a.index - b.index);
}

async function scrollWindowTo(offset: number) {
  await act(async () => {
    Object.defineProperty(window, "scrollY", { configurable: true, value: offset });
    window.dispatchEvent(new Event("scroll"));
    // Let the mocked ResizeObserver deliver the new rows' sizes, then let scrolling settle.
    await Promise.resolve();
    await vi.advanceTimersByTimeAsync(200);
  });
}

describe("VirtualizedInfiniteList grid with rows of different heights", () => {
  beforeEach(() => {
    vi.useFakeTimers();
    vi.stubGlobal("ResizeObserver", ResizeObserverMock);
    Object.defineProperty(window, "innerHeight", { configurable: true, value: VIEWPORT_HEIGHT });
    Object.defineProperty(window, "scrollY", { configurable: true, value: 0 });
    vi.spyOn(window, "scrollTo").mockImplementation(() => {});
    vi.spyOn(HTMLElement.prototype, "clientWidth", "get").mockReturnValue(CONTAINER_WIDTH);
    vi.spyOn(HTMLElement.prototype, "offsetHeight", "get").mockImplementation(function (this: HTMLElement) {
      return this.hasAttribute("data-index") ? rowHeight(this) : 0;
    });
    vi.spyOn(HTMLElement.prototype, "getBoundingClientRect").mockImplementation(function (this: HTMLElement) {
      const height = this.hasAttribute("data-index") ? rowHeight(this) : 0;
      return { top: 0, left: 0, right: CONTAINER_WIDTH, bottom: height, width: CONTAINER_WIDTH, height } as DOMRect;
    });
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
    Object.defineProperty(window, "scrollY", { configurable: true, value: 0 });
  });

  it("keeps requesting small synchronous pages while the viewport is underfilled", () => {
    const loadMore = vi.fn();
    const list = (count: number) => (
      <VirtualizedInfiniteList
        items={items.slice(0, count)}
        getItemKey={(item) => item.id}
        estimateSize={300}
        hasNextPage
        isFetchingNextPage={false}
        loadMore={loadMore}
        renderItem={() => <div data-h={300} />}
      />
    );
    const { rerender } = render(list(1));
    expect(loadMore).toHaveBeenCalledTimes(1);
    rerender(list(2));
    expect(loadMore).toHaveBeenCalledTimes(2);
    rerender(list(2));
    expect(loadMore).toHaveBeenCalledTimes(2);
  });

  it("scrolls deep into the list without re-render loops, keeping every row at its own height", async () => {
    const { container } = render(
      <VirtualizedInfiniteList
        layout="grid"
        items={items}
        getItemKey={(item) => item.id}
        minColumnWidth={200}
        gap={GAP}
        estimateSize={320}
        hasNextPage={false}
        isFetchingNextPage={false}
        loadMore={() => {}}
        renderItem={({ item }) => <div data-h={item.height}>{item.id}</div>}
      />,
    );
    await scrollWindowTo(0);

    // One column at this width, so every row is one card and neighbouring rows differ in height.
    let lastTopIndex = -1;
    for (let offset = 300; offset <= 30_000; offset += 300) {
      // The broken version threw "Maximum update depth exceeded" from here once far enough down.
      await scrollWindowTo(offset);

      const rows = mountedRows(container);
      expect(rows.length).toBeGreaterThan(0);
      // Scrolling down never brings back earlier rows: the list does not jump.
      expect(rows[0].index).toBeGreaterThanOrEqual(lastTopIndex);
      lastTopIndex = rows[0].index;
      // Each row starts where the one before it ends, so no row overlaps or leaves a hole.
      for (let i = 1; i < rows.length; i++) {
        expect(rows[i].top - rows[i - 1].top).toBe(rows[i - 1].height);
      }
      // The rows on screen are the ones covering the scroll offset.
      expect(rows[0].top).toBeLessThanOrEqual(offset);
      expect(rows[rows.length - 1].top + rows[rows.length - 1].height).toBeGreaterThanOrEqual(offset + VIEWPORT_HEIGHT);
    }
    expect(lastTopIndex).toBeGreaterThan(70);
  });
});
