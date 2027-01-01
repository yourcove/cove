import type { ReactNode } from "react";
import { List, X } from "lucide-react";
import type { MediaQueueItem } from "../state/useMediaQueueState";
import { LoadedImage } from "./LoadedImage";

const PANEL_LABELS = {
  video: { heading: "Play Selected Queue", fallbackTitle: "Video", current: "Now playing" },
  audio: { heading: "Play Selected Queue", fallbackTitle: "Audio", current: "Now playing" },
  text: { heading: "Reading Queue", fallbackTitle: "Text", current: "Now reading" },
};

/** The detail page button that shows the position in the queue and opens the queue panel. */
export function MediaQueueToggle({
  open,
  position,
  length,
  onToggle,
}: {
  open: boolean;
  position: number;
  length: number;
  onToggle: () => void;
}) {
  return (
    <button
      type="button"
      onClick={onToggle}
      className={[
        "inline-flex items-center gap-1 rounded px-1.5 py-1 text-xs transition",
        open ? "bg-accent/15 text-accent" : "text-secondary hover:bg-card hover:text-foreground",
      ].join(" ")}
      title="Show selected queue"
      aria-pressed={open}
    >
      <List className="h-4 w-4" />
      <span>
        {position}/{length}
      </span>
    </button>
  );
}

/** The list of queued items, with the auto-advance switch for media that plays. */
export function MediaQueuePanel({
  itemLabel,
  placeholderIcon,
  items,
  currentId,
  autoplay,
  onNavigate,
  onClose,
  onClear,
  onToggleAutoplay,
}: {
  /** What the queue holds, in lowercase singular: "video", "audio" or "text". */
  itemLabel: keyof typeof PANEL_LABELS;
  /** Shown for an item without an image. */
  placeholderIcon: ReactNode;
  items: MediaQueueItem[];
  currentId: number;
  autoplay?: boolean;
  onNavigate: (id: number, index: number) => void;
  onClose: () => void;
  onClear: () => void;
  /** Omitted for media that does not play, which hides the switch. */
  onToggleAutoplay?: () => void;
}) {
  const labels = PANEL_LABELS[itemLabel];
  return (
    <div className="max-h-72 flex-shrink-0 overflow-hidden border-t border-border bg-[#161616] text-white shadow-[0_-8px_24px_rgba(0,0,0,0.28)]">
      <div className="flex items-center justify-between border-b border-white/10 px-3 py-2">
        <div>
          <div className="text-sm font-semibold">{labels.heading}</div>
          <div className="text-xs text-white/50">
            {items.length} {itemLabel}
            {items.length === 1 ? "" : "s"}
          </div>
        </div>
        <div className="flex items-center gap-1">
          {onToggleAutoplay ? (
            <button
              type="button"
              onClick={onToggleAutoplay}
              className={[
                "rounded px-2 py-1 text-xs",
                autoplay ? "bg-accent/20 text-accent" : "text-white/60 hover:bg-white/10 hover:text-white",
              ].join(" ")}
            >
              Auto
            </button>
          ) : null}
          <button
            type="button"
            onClick={onClear}
            className="rounded px-2 py-1 text-xs text-white/60 hover:bg-white/10 hover:text-white"
          >
            Clear
          </button>
          <button
            type="button"
            onClick={onClose}
            className="rounded p-1 text-white/60 hover:bg-white/10 hover:text-white"
            aria-label="Close queue panel"
          >
            <X className="h-4 w-4" />
          </button>
        </div>
      </div>
      <div className="max-h-56 overflow-y-auto p-2">
        <div className="grid gap-1 sm:grid-cols-2 xl:grid-cols-3">
          {items.map((item, index) => {
            const active = item.id === currentId;
            return (
              <button
                key={`${item.id}-${index}`}
                type="button"
                onClick={() => onNavigate(item.id, index)}
                className={[
                  "flex min-w-0 items-center gap-2 rounded border p-1.5 text-left transition",
                  active
                    ? "border-accent bg-accent/15"
                    : "border-white/10 bg-white/[0.03] hover:border-accent/50 hover:bg-white/[0.06]",
                ].join(" ")}
              >
                {item.imagePath ? (
                  <LoadedImage
                    src={item.imagePath}
                    alt=""
                    className="h-10 w-16 shrink-0 rounded object-cover bg-black"
                    loading="lazy"
                  />
                ) : (
                  <div className="flex h-10 w-16 shrink-0 items-center justify-center rounded bg-black/40 text-white/35">
                    {placeholderIcon}
                  </div>
                )}
                <div className="min-w-0 flex-1">
                  <div
                    className="truncate text-xs font-medium text-white"
                    title={item.title || `${labels.fallbackTitle} ${item.id}`}
                  >
                    {item.title || `${labels.fallbackTitle} ${item.id}`}
                  </div>
                  <div className="mt-0.5 truncate text-[10px] text-white/45">
                    {index + 1}
                    {active ? ` · ${labels.current}` : item.subtitle ? ` · ${item.subtitle}` : ""}
                  </div>
                </div>
              </button>
            );
          })}
        </div>
      </div>
    </div>
  );
}
