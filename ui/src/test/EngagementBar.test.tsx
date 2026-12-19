import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import { EngagementBar } from "../components/EngagementBar";

const { canBookmark } = vi.hoisted(() => ({ canBookmark: vi.fn(() => true) }));

vi.mock("../state/bookmarkStates", () => ({ useCanBookmark: canBookmark }));
vi.mock("../components/BookmarkButton", () => ({
  BookmarkButton: ({ hostType, hostId }: { hostType: string; hostId: number }) => (
    <button type="button" aria-label="Save for Later" data-host={hostType} data-host-id={hostId} />
  ),
}));

describe("EngagementBar", () => {
  it("places Save for Later beside Favorite and ahead of visits and management actions", () => {
    render(
      <EngagementBar
        favorite={false}
        onFavoriteChange={vi.fn()}
        bookmarkHost={{ hostType: "video", hostId: 7 }}
        additionalMetrics={[
          { label: "Likes", value: 123, onClick: vi.fn() },
          { label: "Page Visits", value: 456 },
        ]}
        actions={<button type="button">Organize</button>}
      />,
    );

    const bookmark = screen.getByRole("button", { name: "Save for Later" });
    expect(bookmark).toHaveAttribute("data-host", "video");
    expect(bookmark).toHaveAttribute("data-host-id", "7");
    expect(bookmark.previousElementSibling).toBe(screen.getByRole("button", { name: "Favorite" }));
    expect(bookmark.nextElementSibling).toBe(screen.getByLabelText("Page Visits"));
    expect(bookmark.parentElement).not.toContainElement(screen.getByRole("button", { name: "Organize" }));
  });

  it("omits Save for Later for viewers without a bookmark account", () => {
    canBookmark.mockReturnValueOnce(false);
    render(<EngagementBar bookmarkHost={{ hostType: "image", hostId: 5 }} />);

    expect(screen.queryByRole("button", { name: "Save for Later" })).not.toBeInTheDocument();
  });

  it("renders the favorite action as an icon-only button with a hover title", async () => {
    const user = userEvent.setup();
    const onFavoriteChange = vi.fn();

    render(<EngagementBar favorite={false} onFavoriteChange={onFavoriteChange} />);

    const favoriteButton = screen.getByRole("button", { name: "Favorite" });
    expect(favoriteButton).toHaveAttribute("title", "Favorite");
    expect(favoriteButton).not.toHaveTextContent("Favorite");

    await user.click(favoriteButton);

    expect(onFavoriteChange).toHaveBeenCalledWith(true);
  });
});
