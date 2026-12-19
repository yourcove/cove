import { render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { EntityDetailTabs } from "../components/EntityDetailTabs";

describe("EntityDetailTabs", () => {
  it("left aligns the shared entity tab list within its container", () => {
    render(
      <EntityDetailTabs
        tabs={[
          { key: "images", label: "Images", count: 5 },
          { key: "videos", label: "Videos", count: 1 },
          { key: "fileinfo", label: "File Info" },
        ]}
        activeTab="images"
        onTabChange={vi.fn()}
      />,
    );

    expect(screen.getByRole("tablist", { name: /detail tabs/i })).not.toHaveClass("mx-auto");
    expect(screen.getByRole("tab", { name: "Images" })).toHaveClass("py-3");
  });

  it("reveals the selected tab horizontally and preserves manual scrolling between selection changes", () => {
    const tabs = [
      { key: "videos", label: "Videos" },
      { key: "similar", label: "Similar" },
    ];
    const onTabChange = vi.fn();
    const { rerender } = render(<EntityDetailTabs tabs={tabs} activeTab="videos" onTabChange={onTabChange} />);
    const tabList = screen.getByRole("tablist", { name: /detail tabs/i });
    const scroller = tabList.parentElement!;
    Object.defineProperty(scroller, "clientWidth", { value: 100 });
    vi.spyOn(scroller, "getBoundingClientRect").mockReturnValue(new DOMRect(10, 250, 100, 44));
    vi.spyOn(screen.getByRole("tab", { name: "Videos" }), "getBoundingClientRect").mockImplementation(
      () => new DOMRect(10 - scroller.scrollLeft, 250, 80, 44),
    );
    let similarWidth = 90;
    vi.spyOn(screen.getByRole("tab", { name: "Similar" }), "getBoundingClientRect").mockImplementation(
      () => new DOMRect(110 - scroller.scrollLeft, 250, similarWidth, 44),
    );

    rerender(<EntityDetailTabs tabs={tabs} activeTab="similar" onTabChange={onTabChange} />);
    expect(scroller.scrollLeft).toBe(90);

    scroller.scrollLeft = 110;
    rerender(<EntityDetailTabs tabs={[...tabs]} activeTab="similar" onTabChange={onTabChange} />);
    expect(scroller.scrollLeft).toBe(110);

    const countedTabs = [tabs[0], { ...tabs[1], count: 10 }];
    similarWidth = 100;
    scroller.scrollLeft = 90;
    rerender(<EntityDetailTabs tabs={countedTabs} activeTab="similar" onTabChange={onTabChange} />);
    expect(scroller.scrollLeft).toBe(100);

    rerender(<EntityDetailTabs tabs={tabs} activeTab="videos" onTabChange={onTabChange} />);
    expect(scroller.scrollLeft).toBe(0);
  });

  it("uses the main navigation icons for matching entity tabs", () => {
    render(
      <EntityDetailTabs
        tabs={[
          { key: "audios", label: "Audios", count: 2 },
          { key: "videos", label: "Videos", count: 5 },
          { key: "fileinfo", label: "File Info" },
        ]}
        activeTab="audios"
        onTabChange={vi.fn()}
      />,
    );

    expect(screen.getByRole("tab", { name: "Audios" }).querySelector(".lucide-headphones")).toBeInTheDocument();
    expect(screen.getByRole("tab", { name: "Videos" }).querySelector(".lucide-film")).toBeInTheDocument();
    expect(screen.getByRole("tab", { name: "File Info" }).querySelector("svg")).not.toBeInTheDocument();
  });
});
