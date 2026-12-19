import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { Face } from "../api/types";
import { FaceCompareDialog } from "../components/FaceCompareDialog";

const face = { id: 7, appearanceCount: 3, videoCount: 2, imageCount: 0 } as Face;
const suggestion = { performerId: 4, performerName: "Someone", confidence: 62 };

function renderDialog(onDelete?: () => void) {
  render(
    <FaceCompareDialog
      open
      face={face}
      suggestion={suggestion}
      canReadPerformers
      onClose={() => undefined}
      onConfirm={() => undefined}
      onReject={() => undefined}
      onNavigate={() => undefined}
      onDelete={onDelete}
    />,
  );
}

describe("FaceCompareDialog delete", () => {
  afterEach(cleanup);

  it("deletes the face only after a second click", () => {
    const onDelete = vi.fn();
    renderDialog(onDelete);

    fireEvent.click(screen.getByRole("button", { name: "Delete face" }));
    expect(onDelete).not.toHaveBeenCalled();
    expect(screen.getByText(/Delete this face and its 3 appearances\? This cannot be undone\./)).toBeTruthy();

    fireEvent.click(screen.getByRole("button", { name: "Delete face" }));
    expect(onDelete).toHaveBeenCalledTimes(1);
  });

  it("keeps the face when the reviewer backs out", () => {
    const onDelete = vi.fn();
    renderDialog(onDelete);

    fireEvent.click(screen.getByRole("button", { name: "Delete face" }));
    fireEvent.click(screen.getByRole("button", { name: "Keep" }));

    expect(onDelete).not.toHaveBeenCalled();
    expect(screen.queryByText(/This cannot be undone/)).toBeNull();
  });

  it("offers no delete without a handler", () => {
    renderDialog();
    expect(screen.queryByRole("button", { name: "Delete face" })).toBeNull();
  });
});
