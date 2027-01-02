import { useEffect, useRef, useState } from "react";
import { createPortal } from "react-dom";
import { focusResults } from "../keyboard/resultNavigation";
import { Check } from "lucide-react";
import { useKeySequence } from "../hooks/useKeySequence";
import { useOverlayFocus } from "../hooks/useOverlayFocus";

export interface Subview {
  label: string;
  mnemonic?: string;
  preferredKey?: string;
  results?: HTMLElement | null;
  active?: boolean;
  disabled?: boolean;
  select: () => void;
}

// Nested toolbars own their availability and actions. Only explicitly marked
// view switches participate, never arbitrary buttons or destructive commands.
function toolbarViews(root: Element): Subview[] {
  return Array.from(root.querySelectorAll<HTMLButtonElement>("button[data-subview]"))
    .filter((button) => !button.matches(":disabled,[aria-disabled=true]") && !button.closest("[role=dialog]"))
    .map((button) => ({
      label: button.dataset.subview!,
      mnemonic: button.dataset.mnemonic,
      preferredKey: button.dataset.layoutKey,
      results: button.closest<HTMLElement>("[data-subview-results]"),
      active: button.getAttribute("aria-pressed") === "true",
      select: () => {
        if (button.isConnected) {
          button.focus({ preventScroll: true });
          button.click();
        }
      },
    }));
}

function shortcuts(items: Subview[]) {
  // Reserve explicit shortcuts before assigning letters to tabs (including extensions).
  const available = new Set("abcdefghijklmnopqrstuvwxyz1234567890");
  const keys = items.map(({ mnemonic }) => (mnemonic && available.delete(mnemonic) ? mnemonic : undefined));
  return items.map(({ label, preferredKey }, index) => {
    if (keys[index]) return keys[index];
    const key = [...(preferredKey ?? ""), ...label.toLowerCase(), ...available].find((letter) => available.has(letter));
    if (key) available.delete(key);
    return key;
  });
}

export function SubviewMenu({
  items,
  includeToolbar = false,
  onSelect,
  loading = false,
}: {
  items: Subview[];
  includeToolbar?: boolean;
  onSelect?: () => void;
  loading?: boolean;
}) {
  const [extra, setExtra] = useState<Subview[] | null>(null);
  const panel = useRef<HTMLDivElement>(null);
  const close = () => setExtra(null);
  const enabled = items.filter((item) => !item.disabled);
  useKeySequence(
    [
      {
        id: "page.subviews",
        keys: "v v",
        surface: "list",
        action: () => {
          const buttons = includeToolbar ? toolbarViews(document.querySelector("main") ?? document.body) : [];
          if (enabled.length || buttons.length) setExtra(buttons);
        },
      },
    ],
    enabled.length > 0 || includeToolbar,
  );
  useOverlayFocus(extra !== null, panel, close, "menu");
  const focusPending = useRef<Subview | null>(null);
  useEffect(() => {
    const view = focusPending.current;
    if (!view) return;
    const scope = view.results;
    // Detail panels load independently of the tab strip. Only wait while the
    // selected panel is showing its loading message.
    const observer = new MutationObserver(tryFocus);
    function tryFocus() {
      if (loading || scope?.querySelector("[data-subview-loading]")) return;
      cancel();
      if (scope) focusResults(scope.querySelector("[data-result-list]"), null);
      else onSelect?.();
    }
    tryFocus();
    if (!focusPending.current) return;
    if (scope) observer.observe(scope, { childList: true, subtree: true });
    // Do not steal focus if the user moved on before the new results loaded.
    function cancel() {
      focusPending.current = null;
      cleanup();
    }
    function cleanup() {
      observer.disconnect();
      window.removeEventListener("focusin", cancel);
      window.removeEventListener("keydown", cancel);
      window.removeEventListener("pointerdown", cancel);
    }
    window.addEventListener("focusin", cancel);
    window.addEventListener("keydown", cancel);
    window.addEventListener("pointerdown", cancel);
    return cleanup;
  }, [extra, loading, onSelect]);
  if (!extra) return null;
  const views = [...enabled, ...extra];
  const keys = shortcuts(views);
  const current = views.findIndex((view) => view.active);
  function choose(view: Subview) {
    close();
    view.select();
    focusPending.current = onSelect || view.results ? view : null;
  }
  return createPortal(
    <div className="fixed inset-0 z-[200] flex items-start justify-center bg-black/55 px-4 pt-[12vh]" onClick={close}>
      <div
        className="w-full max-w-sm rounded-xl border border-border bg-surface p-2 text-foreground shadow-2xl"
        onClick={(event) => event.stopPropagation()}
      >
        <h2 className="px-3 py-2 text-sm font-semibold">Switch view</h2>
        <div
          ref={panel}
          role="menu"
          aria-label="Switch view"
          tabIndex={-1}
          className="max-h-[60vh] overflow-y-auto"
          onKeyDown={(event) => {
            if (
              event.defaultPrevented ||
              event.nativeEvent.isComposing ||
              event.altKey ||
              event.ctrlKey ||
              event.metaKey
            )
              return;
            const index = keys.indexOf(event.key.toLowerCase());
            if (index < 0) return;
            event.preventDefault();
            event.stopPropagation();
            if (!event.repeat) choose(views[index]);
          }}
        >
          {views.map((view, index) => (
            <button
              type="button"
              role="menuitem"
              key={index}
              aria-current={index === current ? "page" : undefined}
              aria-description={view.active && index !== current ? "Active" : undefined}
              aria-keyshortcuts={keys[index]}
              onFocus={(event) => event.currentTarget.scrollIntoView?.({ block: "nearest" })}
              onClick={() => choose(view)}
              className="flex w-full items-center gap-3 rounded-lg px-3 py-2 text-left text-sm hover:bg-card focus:bg-card focus:outline-2 focus:-outline-offset-2 focus:outline-accent"
            >
              <span className="flex-1">{view.label}</span>
              {view.active && <Check className="size-4 text-accent" aria-hidden />}
              {keys[index] && (
                <kbd aria-hidden className="rounded border border-border bg-background px-2 font-mono">
                  {keys[index]}
                </kbd>
              )}
            </button>
          ))}
        </div>
        <p className="px-3 py-2 text-xs text-secondary">↑ ↓ to move · Enter to open · Esc to cancel</p>
      </div>
    </div>,
    document.body,
  );
}
