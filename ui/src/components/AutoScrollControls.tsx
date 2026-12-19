import { useCallback, useEffect, useState, type RefObject } from "react";
import { Pause, Play } from "lucide-react";
import { toolbarIconButtonClass } from "./listToolbarStyles";
export function AutoScrollControls({
  autoScrollContainerRef,
}: {
  autoScrollContainerRef?: RefObject<HTMLElement | null>;
}) {
  const [autoScrollEnabled, setAutoScrollEnabled] = useState(false);
  const [autoScrollSpeed, setAutoScrollSpeed] = useState(120);
  const [autoScrollControlsAwake, setAutoScrollControlsAwake] = useState(true);
  const wakeAutoScrollControls = useCallback(() => setAutoScrollControlsAwake(true), []);
  useEffect(() => {
    if (!autoScrollControlsAwake) {
      return;
    }

    const timeoutId = window.setTimeout(() => setAutoScrollControlsAwake(false), autoScrollEnabled ? 2600 : 3600);
    return () => window.clearTimeout(timeoutId);
  }, [autoScrollControlsAwake, autoScrollEnabled, autoScrollSpeed]);

  useEffect(() => {
    if (!autoScrollEnabled) {
      return;
    }

    const container = autoScrollContainerRef?.current;
    const previousSnapType = container?.style.scrollSnapType;
    let previousTime = performance.now();
    let pendingDistance = 0;
    let frameId = 0;

    if (container) {
      // oxlint-disable-next-line react/immutability -- the effect owns this DOM style and restores it on cleanup
      container.style.scrollSnapType = "none";
    }

    const step = (currentTime: number) => {
      const deltaSeconds = Math.min(0.05, Math.max(0, (currentTime - previousTime) / 1000));
      previousTime = currentTime;
      pendingDistance += autoScrollSpeed * deltaSeconds;
      const distance = Math.floor(pendingDistance);

      if (distance < 1) {
        frameId = window.requestAnimationFrame(step);
        return;
      }

      pendingDistance -= distance;

      if (container) {
        const maxScrollTop = Math.max(0, container.scrollHeight - container.clientHeight);
        if (container.scrollTop < maxScrollTop - 1) {
          container.scrollTop = Math.min(maxScrollTop, container.scrollTop + distance);
        }
      } else {
        const scrollingElement = document.scrollingElement ?? document.documentElement;
        const maxScrollTop = Math.max(0, scrollingElement.scrollHeight - window.innerHeight);
        if (window.scrollY < maxScrollTop - 1) {
          window.scrollTo({ top: Math.min(maxScrollTop, window.scrollY + distance), behavior: "auto" });
        }
      }

      frameId = window.requestAnimationFrame(step);
    };

    frameId = window.requestAnimationFrame(step);

    return () => {
      window.cancelAnimationFrame(frameId);
      if (container) {
        container.style.scrollSnapType = previousSnapType ?? "";
      }
    };
  }, [autoScrollContainerRef, autoScrollEnabled, autoScrollSpeed]);
  return (
    <div className="pointer-events-none fixed right-3 top-1/2 z-[90] -translate-y-1/2 sm:right-5 sm:top-[24%]">
      <div
        className="pointer-events-auto relative flex min-h-36 w-12 items-center justify-end"
        onPointerEnter={wakeAutoScrollControls}
        onPointerMove={wakeAutoScrollControls}
        onFocusCapture={wakeAutoScrollControls}
      >
        {!autoScrollControlsAwake && (
          <div className="absolute right-0 h-12 w-1.5 rounded-l-full bg-accent/70 shadow-lg" aria-hidden="true" />
        )}
        <div
          className={`flex flex-col items-center gap-2 rounded-xl border border-border bg-card/95 px-2 py-2 shadow-2xl backdrop-blur transition-all duration-300 ${autoScrollControlsAwake ? "translate-x-0 opacity-100" : "pointer-events-none translate-x-2 opacity-0"}`}
        >
          <button
            type="button"
            onClick={() => {
              wakeAutoScrollControls();
              setAutoScrollEnabled((current) => !current);
            }}
            className={`${toolbarIconButtonClass} ${autoScrollEnabled ? "bg-background/60 text-accent shadow-sm" : ""}`}
            aria-label={autoScrollEnabled ? "Pause auto-scroll" : "Start auto-scroll"}
            title={autoScrollEnabled ? "Pause auto-scroll" : "Start auto-scroll"}
          >
            {autoScrollEnabled ? <Pause className="h-4 w-4" /> : <Play className="h-4 w-4" />}
          </button>
          <input
            type="range"
            min={10}
            max={360}
            step={10}
            value={autoScrollSpeed}
            onChange={(event) => {
              wakeAutoScrollControls();
              setAutoScrollSpeed(Number(event.target.value));
            }}
            className="h-24 w-1 accent-accent [writing-mode:vertical-lr]"
            aria-label="Floating auto-scroll speed"
            title={`Auto-scroll speed: ${autoScrollSpeed}px/s`}
          />
          <span className="text-[10px] text-muted tabular-nums [writing-mode:vertical-lr]">{autoScrollSpeed}px/s</span>
        </div>
      </div>
    </div>
  );
}
