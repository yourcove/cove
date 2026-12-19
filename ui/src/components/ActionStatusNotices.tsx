import { CircleAlert, CircleCheck, X } from "lucide-react";
import { useEffect, useSyncExternalStore } from "react";
import {
  dismissActionStatus,
  getActionStatuses,
  subscribeToActionStatuses,
  watchActionStatusSession,
} from "../state/actionStatus";

export function ActionStatusNotices() {
  const statuses = useSyncExternalStore(subscribeToActionStatuses, getActionStatuses);
  useEffect(watchActionStatusSession, []);

  return (
    <div className="fixed top-4 right-4 left-4 z-[20000] max-h-[50dvh] space-y-2 overflow-auto sm:left-auto sm:max-w-md">
      {statuses.map(({ id, message, persistent }) => {
        const Icon = persistent ? CircleAlert : CircleCheck;
        return (
          <div
            key={id}
            className="flex items-start gap-3 rounded-lg border border-border bg-card px-4 py-3 text-primary shadow-xl"
          >
            <Icon
              className={`mt-0.5 h-5 w-5 shrink-0 ${persistent ? "text-amber-400" : "text-green-400"}`}
              aria-hidden="true"
            />
            <p role="status" className="min-w-0 flex-1 whitespace-pre-line break-words text-sm">
              {message}
            </p>
            <button
              type="button"
              onClick={() => dismissActionStatus(id)}
              className="rounded p-1 text-secondary hover:bg-white/10 hover:text-primary"
              aria-label="Dismiss action status"
            >
              <X className="h-4 w-4" aria-hidden="true" />
            </button>
          </div>
        );
      })}
    </div>
  );
}
