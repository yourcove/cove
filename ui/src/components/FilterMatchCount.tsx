import { useEffect, useEffectEvent, useState } from "react";

export function FilterMatchCount({
  count,
  draft,
}: {
  count: (draft: Record<string, unknown>, signal: AbortSignal) => Promise<number | null>;
  draft: Record<string, unknown>;
}) {
  const [label, setLabel] = useState("Counting…");
  const load = useEffectEvent(async (signal: AbortSignal) => {
    try {
      const total = await count(draft, signal);
      if (!signal.aborted)
        setLabel(total === null ? "" : total.toLocaleString() + (total === 1 ? " match" : " matches"));
    } catch {
      if (!signal.aborted) setLabel("Count unavailable");
    }
  });
  useEffect(() => {
    const controller = new AbortController();
    const timer = window.setTimeout(() => void load(controller.signal), 500);
    return () => {
      window.clearTimeout(timer);
      controller.abort();
    };
  }, []);
  return (
    <span role="status" className="text-xs tabular-nums text-secondary">
      {label}
    </span>
  );
}
