import { fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { RouteCardLinkOverlay } from "../components/RouteCardLinkOverlay";

const originalElementsFromPoint = document.elementsFromPoint;

function stubElementsAtPointer(...elements: Element[]) {
  document.elementsFromPoint = () => elements;
}

afterEach(() => {
  document.elementsFromPoint = originalElementsFromPoint;
});

describe("RouteCardLinkOverlay tooltips", () => {
  it("shows the tooltip of the text it covers, only while the pointer is over that text", () => {
    const onMouseMove = vi.fn();
    const onMouseLeave = vi.fn();
    render(
      <div title="Outside">
        <div data-testid="card">
          <RouteCardLinkOverlay
            route={{ page: "gallery", id: 7 }}
            onClick={vi.fn()}
            label="Open gallery"
            onMouseMove={onMouseMove}
            onMouseLeave={onMouseLeave}
          />
          <p title="A long gallery name">
            <span>A long gallery name</span>
          </p>
          <img alt="Cover" />
        </div>
      </div>,
    );
    const link = screen.getByRole("link", { name: "Open gallery" });
    const card = screen.getByTestId("card");

    stubElementsAtPointer(link, screen.getByText("A long gallery name"), card);
    fireEvent.mouseMove(link);
    expect(link).toHaveAttribute("title", "A long gallery name");

    stubElementsAtPointer(link, screen.getByAltText("Cover"), card);
    fireEvent.mouseMove(link);
    expect(link).not.toHaveAttribute("title");
    expect(onMouseMove).toHaveBeenCalledTimes(2);

    stubElementsAtPointer(link, screen.getByText("A long gallery name"), card);
    fireEvent.mouseMove(link);
    fireEvent.mouseLeave(link);
    expect(onMouseLeave).toHaveBeenCalledTimes(1);
    expect(link).not.toHaveAttribute("title");
  });
});
