import { createContext, useContext, useState, useCallback, useEffect, useRef, type ReactNode } from "react";

interface VideoQueueState {
  videoIds: number[];
  currentIndex: number;
  autoplay: boolean;
  items?: Record<number, VideoQueueItem>;
  startIndex?: number;
  totalCount?: number;
  hasRemotePrevious?: boolean;
  hasRemoteNext?: boolean;
  /** The opener's own label for the queue, so it can tell later that the queue is still the one it opened. */
  source?: string;
}

// Persist the queue per-tab so a refresh or back/forward navigation doesn't lose it. sessionStorage
// (not localStorage) matches the route-history store and keeps the queue scoped to the tab that
// started playing — it survives reloads and in-tab history navigation but doesn't bleed across tabs.
const QUEUE_STORAGE_KEY = "cove-video-queue";

function readStoredQueue(): VideoQueueState | null {
  try {
    const raw = sessionStorage.getItem(QUEUE_STORAGE_KEY);
    if (!raw) return null;
    const parsed = JSON.parse(raw);
    if (!parsed || !Array.isArray(parsed.videoIds) || typeof parsed.currentIndex !== "number") return null;
    // Page loaders are functions and intentionally cannot be persisted. A restored queue remains
    // usable for its already-loaded items without exposing boundary controls that cannot load.
    return {
      ...parsed,
      startIndex: 0,
      totalCount: parsed.videoIds.length,
      hasRemotePrevious: false,
      hasRemoteNext: false,
      source: typeof parsed.source === "string" ? parsed.source : undefined,
    } as VideoQueueState;
  } catch {
    return null;
  }
}

export interface VideoQueueItem {
  id: number;
  title?: string | null;
  subtitle?: string | null;
  imagePath?: string | null;
}

interface VideoQueuePageResult {
  items: VideoQueueItem[];
  hasMore: boolean;
  /** The list total the page reported. It replaces a total the queue did not know when it opened. */
  totalCount?: number;
  /**
   * Called once the queue takes the page, and not when the load is discarded because the queue or its
   * position changed meanwhile, so a loader can advance its paging only for pages the queue kept.
   */
  commit?: () => void;
}
interface VideoQueueOptions {
  startIndex?: number;
  totalCount?: number;
  autoplay?: boolean;
  source?: string;
  loadPrevious?: () => Promise<VideoQueuePageResult>;
  loadNext?: () => Promise<VideoQueuePageResult>;
}

interface VideoQueueContextValue {
  queue: VideoQueueState | null;
  setQueue: (ids: number[], currentId: number, items?: VideoQueueItem[], options?: VideoQueueOptions) => void;
  /** Changes the title, subtitle or image of videos already in the queue, leaving the queue itself as it is. */
  updateItems: (items: VideoQueueItem[]) => void;
  clearQueue: () => void;
  /**
   * Takes a deleted video out of the queue and one off its total. The queue stays on the video it was showing.
   * When that was the deleted one, it moves to the loaded video that followed it, or, when none did, to the one
   * before; goNext then loads the next page, if any, onto the deleted video's place. With no loaded video left
   * the queue ends, even if more pages could load.
   */
  removeVideo: (id: number) => void;
  currentId: number | null;
  prevId: number | null;
  nextId: number | null;
  hasPrev: boolean;
  hasNext: boolean;
  goToIndex: (index: number) => number | null;
  goPrevious: () => Promise<number | null>;
  goNext: () => Promise<number | null>;
  toggleAutoplay: () => void;
  autoplay: boolean;
  queueLength: number;
  currentPosition: number;
  queueItems: VideoQueueItem[];
}

const VideoQueueContext = createContext<VideoQueueContextValue | null>(null);

export function VideoQueueProvider({ children }: { children: ReactNode }) {
  const [queue, setQueueState] = useState<VideoQueueState | null>(() => readStoredQueue());
  const loadersRef = useRef<Pick<VideoQueueOptions, "loadPrevious" | "loadNext">>({});
  // The generation a boundary load was started for. A load whose queue has since been replaced or moved will be
  // discarded, so it does not hold back a load for the queue as it is now.
  const loadingGenerationRef = useRef<number | null>(null);
  const queueGenerationRef = useRef(0);

  useEffect(() => {
    try {
      if (queue) sessionStorage.setItem(QUEUE_STORAGE_KEY, JSON.stringify(queue));
      else sessionStorage.removeItem(QUEUE_STORAGE_KEY);
    } catch {
      // Ignore storage failures (private mode / quota).
    }
  }, [queue]);

  const setQueue = useCallback(
    (ids: number[], currentId: number, items?: VideoQueueItem[], options?: VideoQueueOptions) => {
      queueGenerationRef.current += 1;
      const idx = ids.indexOf(currentId);
      const itemMap = items?.reduce<Record<number, VideoQueueItem>>((map, item) => {
        map[item.id] = item;
        return map;
      }, {});
      loadersRef.current = { loadPrevious: options?.loadPrevious, loadNext: options?.loadNext };
      setQueueState({
        videoIds: ids,
        currentIndex: idx >= 0 ? idx : 0,
        autoplay: options?.autoplay ?? false,
        items: itemMap,
        startIndex: options?.startIndex ?? 0,
        totalCount: options?.totalCount ?? ids.length,
        hasRemotePrevious: Boolean(options?.loadPrevious),
        hasRemoteNext: Boolean(options?.loadNext),
        source: options?.source,
      });
    },
    [],
  );

  const updateItems = useCallback((items: VideoQueueItem[]) => {
    // Not a new queue: pages still loading stay valid, so the generation is left alone.
    setQueueState((current) => {
      if (!current) return current;
      const queuedIds = new Set(current.videoIds);
      const merged: Record<number, VideoQueueItem> = { ...current.items };
      let changed = false;
      for (const item of items) {
        if (!queuedIds.has(item.id)) continue;
        const existing: VideoQueueItem = merged[item.id] ?? { id: item.id };
        const next = { ...existing };
        for (const field of ["title", "subtitle", "imagePath"] as const) {
          // A field left out keeps what the queue shows; null clears it.
          if (item[field] !== undefined) next[field] = item[field];
        }
        if (
          next.title === existing.title &&
          next.subtitle === existing.subtitle &&
          next.imagePath === existing.imagePath
        )
          continue;
        merged[item.id] = next;
        changed = true;
      }
      return changed ? { ...current, items: merged } : current;
    });
  }, []);

  const clearQueue = useCallback(() => {
    queueGenerationRef.current += 1;
    loadersRef.current = {};
    setQueueState(null);
  }, []);

  const removeVideo = useCallback((id: number) => {
    // A page load started before the removal is discarded: it was started for a position that has since moved, and
    // when it was autoplay's, landing later would open a video after the deleting page had already moved on. The
    // caller loads the next page again itself, after this.
    queueGenerationRef.current += 1;
    setQueueState((current) => {
      if (!current) return current;
      const index = current.videoIds.indexOf(id);
      if (index < 0) return current;
      const videoIds = current.videoIds.filter((videoId) => videoId !== id);
      // Nothing left to show, even if pages around it could still load: the queue ends. Its loaders stay behind
      // unused, because without a queue there is no next or previous to load, and a new queue replaces them.
      if (videoIds.length === 0) return null;
      const items = { ...current.items };
      delete items[id];
      const currentIndex =
        index < current.currentIndex ? current.currentIndex - 1 : Math.min(current.currentIndex, videoIds.length - 1);
      return {
        ...current,
        videoIds,
        currentIndex,
        items,
        totalCount: Math.max(videoIds.length, (current.totalCount ?? current.videoIds.length) - 1),
      };
    });
  }, []);

  const currentId = queue ? (queue.videoIds[queue.currentIndex] ?? null) : null;
  const prevId = queue && queue.currentIndex > 0 ? queue.videoIds[queue.currentIndex - 1] : null;
  const nextId =
    queue && queue.currentIndex < queue.videoIds.length - 1 ? queue.videoIds[queue.currentIndex + 1] : null;
  const queueItems = queue ? queue.videoIds.map((id) => queue.items?.[id] ?? { id }) : [];

  const goToIndex = useCallback(
    (index: number) => {
      if (!queue || index < 0 || index >= queue.videoIds.length) return null;
      queueGenerationRef.current += 1;
      const id = queue.videoIds[index];
      // Applied to the latest state, so an update queued just before this one is not overwritten.
      setQueueState((current) => (current?.videoIds[index] === id ? { ...current, currentIndex: index } : current));
      return id;
    },
    [queue],
  );

  const loadBoundary = useCallback(async (direction: "previous" | "next") => {
    const generation = queueGenerationRef.current;
    if (loadingGenerationRef.current === generation) return null;
    const loader = direction === "previous" ? loadersRef.current.loadPrevious : loadersRef.current.loadNext;
    if (!loader) return null;
    loadingGenerationRef.current = generation;
    try {
      const result = await loader();
      if (queueGenerationRef.current !== generation) return null;
      result.commit?.();
      if (result.items.length === 0) {
        // A queue opened without a known total offers the next page whenever its last page was full;
        // an empty page means the list ended there.
        if (direction === "previous") loadersRef.current.loadPrevious = undefined;
        else loadersRef.current.loadNext = undefined;
        setQueueState((current) =>
          current
            ? {
                ...current,
                ...(direction === "previous" ? { hasRemotePrevious: false } : { hasRemoteNext: false }),
                ...(result.totalCount === undefined ? {} : { totalCount: result.totalCount }),
              }
            : current,
        );
        return null;
      }
      const reportedTotal = result.totalCount === undefined ? {} : { totalCount: result.totalCount };
      const ids = result.items.map((item) => item.id);
      const itemMap = Object.fromEntries(result.items.map((item) => [item.id, item]));
      const targetId = direction === "previous" ? (ids.at(-1) ?? null) : (ids[0] ?? null);
      // Changed here and not in the updater: React may run an updater later, after a new queue set its own loaders.
      if (!result.hasMore) {
        if (direction === "previous") loadersRef.current.loadPrevious = undefined;
        else loadersRef.current.loadNext = undefined;
      }
      setQueueState((current) => {
        if (!current) return current;
        if (direction === "previous") {
          return {
            ...current,
            videoIds: [...ids, ...current.videoIds],
            currentIndex: ids.length - 1,
            startIndex: Math.max(0, (current.startIndex ?? 0) - ids.length),
            items: { ...current.items, ...itemMap },
            hasRemotePrevious: result.hasMore,
            ...reportedTotal,
          };
        }
        return {
          ...current,
          videoIds: [...current.videoIds, ...ids],
          currentIndex: current.videoIds.length,
          items: { ...current.items, ...itemMap },
          hasRemoteNext: result.hasMore,
          ...reportedTotal,
        };
      });
      return targetId;
    } catch {
      return null;
    } finally {
      // A newer load may have started meanwhile; it releases the guard itself.
      if (loadingGenerationRef.current === generation) loadingGenerationRef.current = null;
    }
  }, []);

  const goPrevious = useCallback(async () => {
    if (prevId != null && queue) return goToIndex(queue.currentIndex - 1);
    return loadBoundary("previous");
  }, [goToIndex, loadBoundary, prevId, queue]);
  const goNext = useCallback(async () => {
    if (nextId != null && queue) return goToIndex(queue.currentIndex + 1);
    return loadBoundary("next");
  }, [goToIndex, loadBoundary, nextId, queue]);

  const toggleAutoplay = useCallback(() => {
    setQueueState((prev) => (prev ? { ...prev, autoplay: !prev.autoplay } : null));
  }, []);

  return (
    <VideoQueueContext.Provider
      value={{
        queue,
        setQueue,
        updateItems,
        clearQueue,
        removeVideo,
        currentId,
        prevId,
        nextId,
        hasPrev: prevId !== null || Boolean(queue?.hasRemotePrevious),
        hasNext: nextId !== null || Boolean(queue?.hasRemoteNext),
        goToIndex,
        goPrevious,
        goNext,
        toggleAutoplay,
        autoplay: queue?.autoplay ?? false,
        queueLength: queue?.totalCount ?? queue?.videoIds.length ?? 0,
        currentPosition: queue ? (queue.startIndex ?? 0) + queue.currentIndex + 1 : 0,
        queueItems,
      }}
    >
      {children}
    </VideoQueueContext.Provider>
  );
}

export function useVideoQueue() {
  const ctx = useContext(VideoQueueContext);
  if (!ctx) throw new Error("useVideoQueue must be used within VideoQueueProvider");
  return ctx;
}

export function useOptionalVideoQueue() {
  return useContext(VideoQueueContext);
}
