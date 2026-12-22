import type { TextDocument } from "../api/types";
import { useOptionalTextQueue } from "../state/TextQueueContext";
import { getTextDisplayTitle } from "../utils/audioTextDisplay";
import { useMediaQueueNavigation, type MediaQueueNavigationOptions } from "./useMediaQueueNavigation";

/** How a text appears in the reading queue: its title or file name, studio or date, and cover. */
export function textQueueItem(
  text: Pick<TextDocument, "id" | "title" | "files"> & Partial<Pick<TextDocument, "studioName" | "date" | "imagePath">>,
) {
  return {
    id: text.id,
    title: getTextDisplayTitle(text),
    subtitle: text.studioName || text.date || undefined,
    imagePath: text.imagePath,
  };
}

/** Opens a text with a queue that follows the exact list query the user opened it from. */
export function useTextQueueNavigation(options: MediaQueueNavigationOptions<TextDocument>) {
  const { openItem, navigateFromList } = useMediaQueueNavigation({
    ...options,
    page: "text",
    queue: useOptionalTextQueue(),
    toQueueItem: textQueueItem,
  });
  return { openText: openItem, navigateFromList };
}
