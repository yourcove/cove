import { createContext, useContext, type ReactNode } from "react";
import { useMediaQueueState, type MediaQueue } from "./useMediaQueueState";

const VideoQueueContext = createContext<MediaQueue | null>(null);

export function VideoQueueProvider({ children }: { children: ReactNode }) {
  const queue = useMediaQueueState("cove-video-queue");
  return <VideoQueueContext.Provider value={queue}>{children}</VideoQueueContext.Provider>;
}

export function useVideoQueue() {
  const ctx = useContext(VideoQueueContext);
  if (!ctx) throw new Error("useVideoQueue must be used within VideoQueueProvider");
  return ctx;
}

export function useOptionalVideoQueue() {
  return useContext(VideoQueueContext);
}
