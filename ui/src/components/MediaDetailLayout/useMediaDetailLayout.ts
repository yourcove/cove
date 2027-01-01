import type { MediaDetailKeyboardShortcut } from "./types";
import { useKeySequence } from "../../hooks/useKeySequence";

interface UseMediaDetailLayoutOptions {
  keyboardShortcuts?: MediaDetailKeyboardShortcut[];
  onEditShortcut?: () => void;
}

export function useMediaDetailLayout({ keyboardShortcuts = [], onEditShortcut }: UseMediaDetailLayoutOptions) {
  useKeySequence(
    keyboardShortcuts.map((shortcut) => ({
      id: shortcut.id,
      keys: shortcut.key,
      surface: "detail" as const,
      action: () => {
        if (shortcut.id === "detail.edit") onEditShortcut?.();
        shortcut.handler();
      },
    })),
  );
}
