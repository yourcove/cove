import type { Audio } from "../api/types";
import { useOptionalAudioQueue } from "../state/AudioQueueContext";
import { getAudioDisplayTitle } from "../utils/audioTextDisplay";
import { useMediaQueueNavigation, type MediaQueueNavigationOptions } from "./useMediaQueueNavigation";

/** How an audio appears in the play queue: its title or file name, studio or date, and cover. */
export function audioQueueItem(
  audio: Pick<Audio, "id" | "title" | "files"> & Partial<Pick<Audio, "studioName" | "date" | "imagePath">>,
) {
  return {
    id: audio.id,
    title: getAudioDisplayTitle(audio),
    subtitle: audio.studioName || audio.date || undefined,
    imagePath: audio.imagePath,
  };
}

/** Opens an audio with a queue that follows the exact list query the user opened it from. */
export function useAudioQueueNavigation(options: MediaQueueNavigationOptions<Audio>) {
  const { openItem, navigateFromList } = useMediaQueueNavigation({
    ...options,
    page: "audio",
    queue: useOptionalAudioQueue(),
    toQueueItem: audioQueueItem,
  });
  return { openAudio: openItem, navigateFromList };
}
