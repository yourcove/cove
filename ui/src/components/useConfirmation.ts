import { createContext, useCallback, useContext, useLayoutEffect, useRef } from "react";

export interface ConfirmationOptions {
  title: string;
  message: string;
  confirmLabel: string;
  destructive?: boolean;
}

export const ConfirmationContext = createContext<
  ((options: ConfirmationOptions, signal: AbortSignal) => Promise<boolean>) | null
>(null);

export function useConfirmation(enabled = true, scope?: string | number) {
  const ask = useContext(ConfirmationContext);
  const request = useRef<AbortController | null>(null);
  const owner = useRef<{ scope: typeof scope } | null>(null);
  useLayoutEffect(() => {
    owner.current = enabled ? { scope } : null;
    return () => {
      owner.current = null;
      request.current?.abort();
    };
  }, [enabled, scope]);

  return useCallback(
    async (options: ConfirmationOptions) => {
      if (!ask || !owner.current || owner.current.scope !== scope || request.current) return false;
      const controller = new AbortController();
      request.current = controller;
      try {
        return (await ask(options, controller.signal)) && !controller.signal.aborted;
      } finally {
        if (request.current === controller) request.current = null;
      }
    },
    [ask, scope],
  );
}
