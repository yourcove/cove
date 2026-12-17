import { ChevronDown, ChevronUp } from "lucide-react";
import type { IdentifySource } from "./identifyPreferences";

/**
 * The sources Research asks, in order of preference, each of which can be switched off. The Research
 * dialog and the Tagger both show this list and remember the same choices.
 */
export function SourceOrderList({
  sources,
  onChange,
  compact = false,
}: {
  sources: IdentifySource[];
  onChange: (next: IdentifySource[]) => void;
  compact?: boolean;
}) {
  const move = (index: number, target: number) => {
    if (target < 0 || target >= sources.length) return;
    const next = [...sources];
    [next[index], next[target]] = [next[target], next[index]];
    onChange(next);
  };

  return (
    <div className="space-y-1.5">
      {sources.map((source, index) => (
        <div
          key={source.id}
          className={`flex items-center gap-3 rounded-lg border px-3 transition-colors ${compact ? "py-1.5" : "py-2.5"} ${
            source.enabled ? "bg-card border-border" : "bg-card/50 border-border/50 opacity-60"
          }`}
        >
          <div className="flex flex-shrink-0 flex-col gap-0.5">
            <button
              type="button"
              onClick={() => move(index, index - 1)}
              disabled={index === 0}
              aria-label={`Move ${source.name} up`}
              className="text-muted hover:text-foreground disabled:opacity-30"
            >
              <ChevronUp className="h-3 w-3" />
            </button>
            <button
              type="button"
              onClick={() => move(index, index + 1)}
              disabled={index === sources.length - 1}
              aria-label={`Move ${source.name} down`}
              className="text-muted hover:text-foreground disabled:opacity-30"
            >
              <ChevronDown className="h-3 w-3" />
            </button>
          </div>
          <label className="flex min-w-0 flex-1 cursor-pointer items-center gap-2.5">
            <input
              type="checkbox"
              checked={source.enabled}
              onChange={() =>
                onChange(sources.map((item) => (item.id === source.id ? { ...item, enabled: !item.enabled } : item)))
              }
              className="h-4 w-4 rounded border-border bg-card text-accent focus:ring-0"
            />
            <div className="min-w-0">
              <div className="truncate text-sm font-medium text-foreground">{source.name}</div>
              {!compact && <div className="text-xs capitalize text-muted">{source.type.replace("-", " ")}</div>}
            </div>
          </label>
        </div>
      ))}
    </div>
  );
}
