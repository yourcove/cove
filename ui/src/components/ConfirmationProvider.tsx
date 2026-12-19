import { useState, useRef, type ReactNode } from "react";
import { createPortal } from "react-dom";
import { ConfirmDialog } from "./ConfirmDialog";
import { ConfirmationContext, type ConfirmationOptions } from "./useConfirmation";

interface Request {
  options: ConfirmationOptions;
  signal: AbortSignal;
  resolve: (confirmed: boolean) => void;
}

export function ConfirmationProvider({ children }: { children: ReactNode }) {
  const [request, setRequest] = useState<Request | null>(null);
  const pending = useRef<Request | null>(null);
  const [ask] = useState(() => (options: ConfirmationOptions, signal: AbortSignal) => {
    if (pending.current || signal.aborted) return Promise.resolve(false);
    return new Promise<boolean>((resolve) => {
      const current: Request = { options, signal, resolve };
      pending.current = current;
      setRequest(current);
      signal.addEventListener("abort", () => finish(current, false), { once: true });
    });
  });

  function finish(current: Request, confirmed: boolean) {
    if (pending.current !== current) return;
    pending.current = null;
    setRequest(null);
    current.resolve(confirmed && !current.signal.aborted);
  }

  return (
    <ConfirmationContext.Provider value={ask}>
      {children}
      {request &&
        createPortal(
          <ConfirmDialog
            {...request.options}
            open
            overlayClassName="z-[21000]"
            onConfirm={() => finish(request, true)}
            onCancel={() => finish(request, false)}
          />,
          document.body,
        )}
    </ConfirmationContext.Provider>
  );
}
