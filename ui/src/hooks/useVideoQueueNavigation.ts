import type { Video } from "../api/types";
import { videos } from "../api/client";
import { useOptionalVideoQueue } from "../state/VideoQueueContext";
import { useMediaQueueNavigation, type MediaQueueNavigationOptions } from "./useMediaQueueNavigation";

/** How a video appears in the play queue: its title or first file name, studio or date, and cover. */
export function videoQueueItem(video: {
  id: number;
  title?: string | null;
  files?: ReadonlyArray<{ basename?: string | null }>;
  studioName?: string | null;
  date?: string | null;
  updatedAt?: string;
}) {
  return {
    id: video.id,
    title: video.title || video.files?.[0]?.basename || `Video ${video.id}`,
    subtitle: video.studioName || video.date || undefined,
    imagePath: videos.screenshotUrl(video.id, video.updatedAt),
  };
}

/** Opens a video with a queue that follows the exact list query the user opened it from. */
export function useVideoQueueNavigation(options: MediaQueueNavigationOptions<Video>) {
  const { openItem, navigateFromList } = useMediaQueueNavigation({
    ...options,
    page: "video",
    queue: useOptionalVideoQueue(),
    toQueueItem: videoQueueItem,
  });
  return { openVideo: openItem, navigateFromList };
}
