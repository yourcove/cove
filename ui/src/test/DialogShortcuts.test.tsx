import { cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import { ConfirmDialog } from "../components/ConfirmDialog";
import { EditModal, SaveButton } from "../components/EditModal";

afterEach(cleanup);

it("uses the enabled save action from a field and lets Escape cancel", () => {
  const save = vi.fn();
  const close = vi.fn();
  const modal = (loading: boolean) => (
    <EditModal open onClose={close} title="Edit">
      <textarea />
      <SaveButton loading={loading} onClick={save} />
    </EditModal>
  );
  const { rerender } = render(modal(false));
  const field = screen.getByRole("textbox");
  field.focus();
  const key = { key: "Enter", metaKey: true };
  fireEvent.keyDown(field, { ...key, repeat: true });
  fireEvent.keyDown(field, { ...key, isComposing: true });
  fireEvent.keyDown(field, { ...key, shiftKey: true });
  expect(save).not.toHaveBeenCalled();
  fireEvent.keyDown(field, key);
  expect(save).toHaveBeenCalledTimes(1);
  rerender(modal(true));
  fireEvent.keyDown(field, key);
  expect(save).toHaveBeenCalledTimes(1);
  fireEvent.keyDown(field, { key: "Escape" });
  expect(close).toHaveBeenCalledTimes(1);
});

it("requires an explicit choice between destructive actions", () => {
  const action = vi.fn();
  render(
    <ConfirmDialog
      open
      title="Remove"
      message="Choose"
      onConfirm={action}
      onCancel={action}
      additionalDestructiveAction={{ label: "Delete file", onClick: action }}
    />,
  );
  const button = screen.getByRole("button", { name: "Delete file" });
  expect(fireEvent.keyDown(button, { key: "Enter", ctrlKey: true })).toBe(false);
  expect(action).not.toHaveBeenCalled();
});

it("only confirms the visible panel when tabs stay mounted", () => {
  const visible = vi.fn();
  const hidden = vi.fn();
  render(
    <EditModal open title="Tabs" onClose={vi.fn()}>
      <div hidden>
        <SaveButton loading={false} onClick={hidden} />
      </div>
      <SaveButton loading={false} onClick={visible} />
    </EditModal>,
  );
  fireEvent.keyDown(screen.getByRole("dialog"), { key: "Enter", ctrlKey: true });
  expect(visible).toHaveBeenCalledOnce();
  expect(hidden).not.toHaveBeenCalled();
});
