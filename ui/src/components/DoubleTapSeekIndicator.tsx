import { ChevronsLeft, ChevronsRight } from "lucide-react";
import type { DoubleTapSeekIndicatorState } from "../hooks/useDoubleTapSeek";
import { formatDoubleTapSeek } from "../utils/doubleTapSeek";

/** The brief "−10s" / "+10s" badge over the side of the video a double tap seeked from. */
export function DoubleTapSeekIndicator({ indicator }: { indicator: DoubleTapSeekIndicatorState | null }) {
  if (!indicator) return null;
  const backward = indicator.zone === "backward";
  const Icon = backward ? ChevronsLeft : ChevronsRight;
  return (
    <div
      className={`pointer-events-none absolute inset-y-0 z-10 flex w-1/3 items-center justify-center ${backward ? "left-0" : "right-0"}`}
      data-testid="double-tap-seek-indicator"
      aria-live="polite"
    >
      <div className="flex items-center gap-1 rounded-full bg-black/55 px-3 py-1.5 text-sm font-medium text-white tabular-nums">
        {backward && <Icon className="h-4 w-4" aria-hidden="true" />}
        <span>{formatDoubleTapSeek(indicator.total)}</span>
        {!backward && <Icon className="h-4 w-4" aria-hidden="true" />}
      </div>
    </div>
  );
}
