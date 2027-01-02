import { render, screen } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { describe, expect, it, vi } from "vitest";
import type { FaceReviewCandidate } from "../api/types";
import { FaceMatchesView } from "../components/FaceMatchesView";
import { ListSelectionCheckbox } from "../components/ListSelectionCheckbox";
import { resultListProps } from "../keyboard/resultNavigation";

describe("List selection", () => {
  it("uses the same range gesture from the keyboard and keeps the label click out of the row", async () => {
    const user = userEvent.setup();
    const open = vi.fn();
    const toggle = vi.fn();
    render(
      <div {...resultListProps}>
        <div data-result-item onClick={open}>
          <ListSelectionCheckbox label="Select sample" checked={false} onToggle={toggle} />
          <button data-result-open>Open sample</button>
        </div>
      </div>,
    );
    const box = screen.getByRole("checkbox");
    screen.getByRole("button").focus();
    await user.keyboard("{Shift>}[Space]{/Shift}");
    expect(box).toHaveFocus();
    expect(toggle).toHaveBeenCalledExactlyOnceWith({ range: true });
    await user.click(box.closest("label")!);
    expect(toggle).toHaveBeenCalledTimes(2);
    expect(toggle).toHaveBeenLastCalledWith({ range: false });
    expect(open).not.toHaveBeenCalled();
  });

  it("keeps review locks, linked faces and evidence actions separate from selection", async () => {
    const user = userEvent.setup();
    const toggle = vi.fn();
    const evidence = vi.fn();
    const props = {
      faces: [
        { id: 1, label: "Candidate" },
        { id: 2, performerId: 3, performerName: "Linked" },
      ] as FaceReviewCandidate[],
      displayMode: "list" as const,
      zoomLevel: 1,
      onNavigate: vi.fn(),
      canReadPerformers: true,
      infinitePageSize: false,
      loadMore: vi.fn(),
      onToggle: toggle,
      onEvidence: evidence,
      selectedIds: new Set([1]),
      reviewTarget: { performerId: 4, performerName: "Reviewer" },
    };
    const view = render(<FaceMatchesView {...props} reviewDisabled />);
    const box = screen.getByRole("checkbox");
    expect(box).toBeChecked();
    expect(box).toBeDisabled();
    await user.click(screen.getByText("Candidate"));
    await user.keyboard("[Space]");
    expect(toggle).not.toHaveBeenCalled();
    view.rerender(<FaceMatchesView {...props} />);
    await user.click(screen.getByRole("button", { name: "Check evidence for Candidate" }));
    expect(evidence).toHaveBeenCalledOnce();
    expect(toggle).not.toHaveBeenCalled();
    screen.getByRole("button", { name: /^Candidate/ }).focus();
    await user.keyboard("{Shift>}[Space]{/Shift}");
    expect(box).toHaveFocus();
    expect(toggle).toHaveBeenCalledExactlyOnceWith(1, { range: true });
    view.rerender(<FaceMatchesView {...props} reviewTarget={undefined} />);
    expect(screen.queryByRole("checkbox")).toBeNull();
  });
});
