import { useCallback, useEffect, type RefObject } from "react";
import { useConfirmation } from "../components/useConfirmation";
import { registerNavigationBlocker } from "../router/location";

/** Protect draft edits during in-app, history, and document navigation. */
export function useUnsavedChangesGuard(dirty: boolean, message: string, allowNavigation?: RefObject<boolean>) {
  const askConfirmation = useConfirmation();
  const confirmDiscard = useCallback(
    () =>
      !dirty ||
      allowNavigation?.current ||
      askConfirmation({
        title: "Discard unsaved changes?",
        message,
        confirmLabel: "Discard changes",
      }),
    [allowNavigation, askConfirmation, dirty, message],
  );

  useEffect(() => {
    if (!dirty) return;
    const handleBeforeUnload = (event: BeforeUnloadEvent) => {
      if (allowNavigation?.current) return;
      event.preventDefault();
      event.returnValue = "";
    };
    const unregisterBlocker = registerNavigationBlocker(confirmDiscard);
    window.addEventListener("beforeunload", handleBeforeUnload);
    return () => {
      unregisterBlocker();
      window.removeEventListener("beforeunload", handleBeforeUnload);
    };
  }, [allowNavigation, confirmDiscard, dirty]);

  return confirmDiscard;
}
