import type { KeyboardEvent } from "react";

export const dialogConfirmProps = {
  "aria-keyshortcuts": "Control+Enter Meta+Enter",
};

export function handleDialogConfirm(event: KeyboardEvent<HTMLElement>) {
  if (
    event.key !== "Enter" ||
    (!event.ctrlKey && !event.metaKey) ||
    event.altKey ||
    event.shiftKey ||
    event.defaultPrevented ||
    event.nativeEvent.isComposing ||
    !(event.target instanceof Element)
  )
    return;
  const panel = event.currentTarget;
  const dialog = 'dialog,[role="dialog"],[role="alertdialog"]';
  if (event.target.closest(dialog) !== panel) return;
  // Suppress native activation of the focused control (often Cancel), even when there is no default.
  event.preventDefault();
  event.stopPropagation();
  if (event.repeat || event.target.closest('[role="menu"],[role="listbox"],[aria-expanded="true"]')) return;
  const actions = Array.from(
    panel.querySelectorAll<HTMLButtonElement>(`button[aria-keyshortcuts="${dialogConfirmProps["aria-keyshortcuts"]}"]`),
  ).filter((button) => button.closest(dialog) === panel && !button.closest("[hidden],[inert]"));
  if (actions.length === 1 && !actions[0].matches(":disabled,[aria-disabled=true]")) actions[0].click();
}
