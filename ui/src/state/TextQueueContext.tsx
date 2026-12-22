import { createContext, useContext, type ReactNode } from "react";
import { useMediaQueueState, type MediaQueue } from "./useMediaQueueState";

const TextQueueContext = createContext<MediaQueue | null>(null);

export function TextQueueProvider({ children }: { children: ReactNode }) {
  const queue = useMediaQueueState("cove-text-queue");
  return <TextQueueContext.Provider value={queue}>{children}</TextQueueContext.Provider>;
}

export function useTextQueue() {
  const ctx = useContext(TextQueueContext);
  if (!ctx) throw new Error("useTextQueue must be used within TextQueueProvider");
  return ctx;
}

export function useOptionalTextQueue() {
  return useContext(TextQueueContext);
}
