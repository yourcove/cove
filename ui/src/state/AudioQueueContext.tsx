import { createContext, useContext, type ReactNode } from "react";
import { useMediaQueueState, type MediaQueue } from "./useMediaQueueState";

const AudioQueueContext = createContext<MediaQueue | null>(null);

export function AudioQueueProvider({ children }: { children: ReactNode }) {
  const queue = useMediaQueueState("cove-audio-queue");
  return <AudioQueueContext.Provider value={queue}>{children}</AudioQueueContext.Provider>;
}

export function useAudioQueue() {
  const ctx = useContext(AudioQueueContext);
  if (!ctx) throw new Error("useAudioQueue must be used within AudioQueueProvider");
  return ctx;
}

export function useOptionalAudioQueue() {
  return useContext(AudioQueueContext);
}
