import { StrictMode } from "react";
import { act, fireEvent, render, screen, within } from "@testing-library/react";
import { expect, it, vi } from "vitest";
import { ConfirmationProvider } from "../components/ConfirmationProvider";
import { useConfirmation } from "../components/useConfirmation";

const options = { title: "Delete item", message: "Permanently delete the item?", confirmLabel: "Delete" };

function Owner({ beforeAsk, onAccepted }: { beforeAsk: Promise<void>; onAccepted: () => void }) {
  const confirm = useConfirmation();
  return (
    <button
      onClick={async () => {
        await beforeAsk;
        if (await confirm(options)) onAccepted();
      }}
    >
      Start
    </button>
  );
}

it("ignores an async request that reaches confirmation after its owner unmounts", async () => {
  let ready = () => {};
  const preparation = new Promise<void>((resolve) => {
    ready = resolve;
  });
  const onAccepted = vi.fn();
  const view = (show: boolean) => (
    <ConfirmationProvider>{show && <Owner beforeAsk={preparation} onAccepted={onAccepted} />}</ConfirmationProvider>
  );
  const { rerender } = render(view(true));
  fireEvent.click(screen.getByRole("button", { name: "Start" }));
  rerender(view(false));
  await act(async () => ready());
  expect(screen.queryByRole("dialog")).toBeNull();
  expect(onAccepted).not.toHaveBeenCalled();
});

it("can confirm after React remounts effects in Strict Mode", async () => {
  const onAccepted = vi.fn();
  render(
    <StrictMode>
      <ConfirmationProvider>
        <Owner beforeAsk={Promise.resolve()} onAccepted={onAccepted} />
      </ConfirmationProvider>
    </StrictMode>,
  );
  fireEvent.click(screen.getByRole("button", { name: "Start" }));
  const dialog = await screen.findByRole("dialog", { name: "Delete item" });
  await act(async () => {
    fireEvent.click(within(dialog).getByRole("button", { name: "Delete" }));
  });
  expect(onAccepted).toHaveBeenCalledTimes(1);
});
