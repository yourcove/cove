import { render, screen } from "@testing-library/react";
import { describe, expect, it } from "vitest";
import type { Detection } from "../api/types";
import { DetectionBoxes } from "../components/DetectionBoxes";
import { containedPictureRect } from "../utils/pictureRect";

function detection(overrides: Partial<Detection> = {}): Detection {
  return {
    id: 1,
    hostType: "image",
    hostId: 12,
    frameWidth: 1,
    frameHeight: 1,
    class: "face",
    score: 0.97,
    x: 0.25,
    y: 0.5,
    w: 0.1,
    h: 0.2,
    refKind: "face",
    refId: 33,
    sourceKey: "test",
    createdAt: "2026-05-01T12:00:00Z",
    updatedAt: "2026-05-01T12:00:00Z",
    ...overrides,
  };
}

const picture = { left: 100, top: 0, width: 400, height: 200 };
const boxOf = (label: string) => screen.getByText(label).parentElement!;

describe("containedPictureRect", () => {
  it("leaves the empty space above and below a wide picture out", () => {
    expect(containedPictureRect({ left: 0, top: 0, width: 800, height: 800 }, { width: 1600, height: 800 })).toEqual({
      left: 0,
      top: 200,
      width: 800,
      height: 400,
    });
  });

  it("leaves the empty space beside a tall picture out", () => {
    expect(containedPictureRect({ left: 10, top: 20, width: 800, height: 400 }, { width: 1000, height: 2000 })).toEqual(
      { left: 310, top: 20, width: 200, height: 400 },
    );
  });

  it("enlarges a picture that is smaller than its element", () => {
    expect(containedPictureRect({ left: 0, top: 0, width: 400, height: 400 }, { width: 20, height: 10 })).toEqual({
      left: 0,
      top: 100,
      width: 400,
      height: 200,
    });
  });

  it("has no answer before the picture has loaded or while the element is hidden", () => {
    expect(containedPictureRect({ left: 0, top: 0, width: 400, height: 400 }, { width: 0, height: 0 })).toBeNull();
    expect(containedPictureRect({ left: 0, top: 0, width: 0, height: 0 }, { width: 20, height: 10 })).toBeNull();
  });
});

describe("DetectionBoxes", () => {
  it("places a box from fractions and from pixels in the same way", () => {
    render(
      <DetectionBoxes
        picture={picture}
        detections={[
          detection({ id: 1, refId: 1 }),
          detection({ id: 2, refId: 2, frameWidth: 2000, frameHeight: 1000, x: 500, y: 500, w: 200, h: 200 }),
        ]}
      />,
    );

    const expected = { left: "100px", top: "100px", width: "40px", height: "40px" };
    expect(boxOf("face 97% · face #1")).toHaveStyle(expected);
    expect(boxOf("face 97% · face #2")).toHaveStyle(expected);
    expect(boxOf("face 97% · face #1").parentElement).toHaveStyle({ left: "100px", top: "0px", width: "400px" });
  });

  it("keeps lines and labels the same size on screen when the picture is zoomed", () => {
    render(
      <DetectionBoxes
        picture={picture}
        detections={[detection()]}
        view={{ zoom: 2, pan: { x: 30, y: -10 }, animated: false }}
      />,
    );

    const label = screen.getByText("face 97% · face #33");
    expect(label).toHaveStyle({ scale: "0.5" });
    expect(label.parentElement!.style.borderWidth).toBe("0.5px");
    expect(label.parentElement!.parentElement).toHaveStyle({ transform: "scale(2) translate(15px, -5px)" });
  });

  it("keeps the labels of an image inside the picture, and leaves those of a video as they were", () => {
    const detections = [
      detection({ id: 1, refId: 1, x: 0.1, y: 0.02 }),
      detection({ id: 2, refId: 2, x: 0.8, y: 0.5, w: 0.05 }),
    ];
    const { rerender } = render(<DetectionBoxes picture={picture} detections={detections} fitLabels />);
    const atTop = screen.getByText("face 97% · face #1");
    const atRight = screen.getByText("face 97% · face #2");
    expect(atTop).toHaveClass("left-0", "truncate");
    // As wide as the room to the far edge of the 400 px picture.
    expect(atTop.style.maxWidth).toBe("360px");
    expect(atTop).not.toHaveClass("-translate-y-full");
    expect(atRight).toHaveClass("right-0", "-translate-y-full");
    expect(atRight.style.maxWidth).toBe("340px");

    rerender(<DetectionBoxes picture={picture} detections={detections} />);
    for (const label of [atTop, atRight]) {
      expect(label).toHaveClass("left-0", "-translate-y-full");
      expect(label).not.toHaveClass("truncate");
      expect(label.style.maxWidth).toBe("");
    }
  });

  it("draws nothing without detections", () => {
    const { container } = render(<DetectionBoxes picture={picture} detections={[]} />);
    expect(container).toBeEmptyDOMElement();
  });
});
