import { authStore } from "../auth/authStore";

export interface ActionStatus {
  id: number;
  message: string;
  persistent: boolean;
}

let nextId = 0;
let sessionVersion = 0;
let statuses: ActionStatus[] = [];
const listeners = new Set<() => void>();

export function getActionStatuses() {
  return statuses;
}

export function subscribeToActionStatuses(listener: () => void) {
  listeners.add(listener);
  return () => {
    listeners.delete(listener);
  };
}

export function reportActionStatus(message: string, persistent = false) {
  const status = { id: ++nextId, message, persistent };
  statuses = [...statuses, status];
  listeners.forEach((listener) => listener());
  if (!persistent) window.setTimeout(() => dismissActionStatus(status.id), 10_000);
}

export function dismissActionStatus(id: number) {
  if (!statuses.some((status) => status.id === id)) return;
  statuses = statuses.filter((status) => status.id !== id);
  listeners.forEach((listener) => listener());
}

export function captureActionStatusSession() {
  const version = sessionVersion;
  return () => version === sessionVersion;
}

export function watchActionStatusSession() {
  let userId = authStore.getUser()?.id;
  return authStore.subscribe(() => {
    const nextUserId = authStore.getUser()?.id;
    if (userId === nextUserId) return;
    userId = nextUserId;
    sessionVersion++;
    statuses = [];
    listeners.forEach((listener) => listener());
  });
}
