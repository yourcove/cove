import { fireEvent, render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import { MediaStudioSubtitle } from "../components/EntityCards";

describe("MediaStudioSubtitle", () => {
  it("links the studio, leaving modified clicks to the browser", () => {
    const onNavigate = vi.fn();
    render(<MediaStudioSubtitle studioId={9} studioName="Example Studio" onNavigate={onNavigate} />);

    const link = screen.getByRole("link", { name: "Example Studio" });
    expect(link).toHaveAttribute("href", "/studio/9");
    expect(fireEvent.click(link, { ctrlKey: true })).toBe(true);
    expect(onNavigate).not.toHaveBeenCalled();

    fireEvent.click(link);
    expect(onNavigate).toHaveBeenCalledWith({ page: "studio", id: 9 });
  });

  it("names the studio without a link for a user who cannot read studios", () => {
    render(<MediaStudioSubtitle studioId={9} studioName="Example Studio" canReadStudio={false} />);

    expect(screen.getByText("Example Studio")).toBeInTheDocument();
    expect(screen.queryByRole("link")).not.toBeInTheDocument();
  });
});
