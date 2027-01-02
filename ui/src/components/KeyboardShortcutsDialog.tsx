import { useOverlayFocus } from "../hooks/useOverlayFocus";
import { Keyboard, X } from "lucide-react";
import { useRef } from "react";
import { createPortal } from "react-dom";
import { useKeyboardShortcuts } from "../keyboard/KeyboardShortcutProvider";

function KeyCap({ children }: { children: string }) {
  return (
    <kbd className="inline-flex items-center justify-center min-w-[24px] h-6 px-1.5 rounded bg-surface border border-border text-xs font-mono text-foreground">
      {children}
    </kbd>
  );
}

function formatKeys(keys: string) {
  return keys.split(" ").map((k, i) => (
    <span key={i} className="inline-flex items-center gap-0.5">
      {i > 0 && <span className="text-muted mx-0.5">then</span>}
      <KeyCap>{k}</KeyCap>
    </span>
  ));
}

export function KeyboardShortcutsDialog({ open, onClose }: { open: boolean; onClose: () => void }) {
  const { actions, effectiveBindings, activeActionIds } = useKeyboardShortcuts();

  const panelRef = useRef<HTMLDivElement>(null);
  useOverlayFocus(open, panelRef, onClose);

  if (!open) return null;

  const appearances = document.querySelector("[data-appearance-results]") != null;
  const imageHint = (
    <p className="mt-1">On images with a lightbox, Enter opens details and Shift+Enter opens the lightbox.</p>
  );
  const sections = Array.from(
    actions
      .reduce((groups, action) => {
        if (!activeActionIds.has(action.id)) return groups;
        const bindings = effectiveBindings[action.id] ?? [];
        if (bindings.length === 0) return groups;
        const entries = groups.get(action.group) ?? [];
        entries.push(...bindings.map((keys) => ({ keys, description: action.label })));
        groups.set(action.group, entries);
        return groups;
      }, new Map<string, Array<{ keys: string; description: string }>>())
      .entries(),
  ).map(([title, shortcuts]) => ({ title, shortcuts }));

  return createPortal(
    <div
      className="fixed inset-0 z-50 flex items-center justify-center bg-black/70 p-4"
      onClick={onClose}
      ref={panelRef}
      tabIndex={-1}
      role="dialog"
      aria-modal="true"
      aria-labelledby="keyboard-shortcuts-title"
    >
      <div
        className="shortcuts-dialog bg-surface border border-border rounded-xl shadow-2xl w-full max-w-3xl max-h-[80vh] overflow-y-auto"
        onClick={(e) => e.stopPropagation()}
      >
        {/* Header */}
        <div className="flex items-center justify-between px-6 py-4 border-b border-border sticky top-0 shortcuts-dialog-header bg-surface z-10">
          <div className="flex items-center gap-2">
            <Keyboard className="w-5 h-5 text-accent" />
            <h2 id="keyboard-shortcuts-title" className="text-lg font-semibold text-foreground">
              Keyboard Shortcuts
            </h2>
          </div>
          <button
            type="button"
            onClick={onClose}
            aria-label="Close keyboard shortcuts"
            className="p-1.5 rounded-lg hover:bg-card-hover text-muted hover:text-foreground"
          >
            <X className="w-4 h-4" />
          </button>
        </div>

        <p className="mx-6 mt-4 text-sm text-secondary">
          In confirmation and edit dialogs, press Ctrl+Enter or Cmd+Enter for the primary action and Escape to cancel.
          Choose explicitly when there are competing actions.
        </p>
        {activeActionIds.has("page.subviews") && !!effectiveBindings["page.subviews"]?.length && (
          <p className="mx-6 mt-4 text-sm text-secondary">
            In Switch view, press a displayed key or use ↑ and ↓ then Enter. Escape closes the menu without changing
            views.
          </p>
        )}
        {appearances && activeActionIds.has("list.focus.results") && (
          <p className="mx-6 mt-4 text-sm text-secondary">
            Use arrows, Home or End to move between appearances. Space toggles selection. Escape clears it.
          </p>
        )}
        {!appearances && activeActionIds.has("list.focus.results") && !activeActionIds.has("list.search") && (
          <section className="mx-6 mt-4 rounded-lg border border-border p-3 text-sm text-secondary">
            <h3 className="mb-1 font-semibold text-accent">Browsing dashboards</h3>
            Use Left and Right to choose a dashboard or carousel page, then Enter to open it. On a card, use the arrows
            to move across and between rows. Page Up and Page Down jump between widgets. Home and End reach the first
            and last cards in the current row. Tab reaches the card’s actions. Escape returns to the card, then leaves
            card navigation.
            {imageHint}
          </section>
        )}
        {activeActionIds.has("list.focus.results") && activeActionIds.has("list.search") && (
          <section className="mx-6 mt-4 rounded-lg border border-border p-3 text-sm text-secondary">
            <h3 className="mb-1 font-semibold text-accent">Browsing results</h3>
            From list search, press Down to reach results. On a card or row, use the arrow keys to move and Home or End
            to jump to the first or last rendered item. Enter activates the focused control. Space toggles selection and
            Shift+Space selects a range. Tab reaches other controls. Escape clears a grid selection. With nothing
            selected, Escape leaves result navigation and the arrow keys change pages again.
            {imageHint}
          </section>
        )}
        {activeActionIds.has("player.playPause") && (
          <p className="mx-6 mt-4 text-sm text-secondary">
            Press Escape to leave a focused control and use playback shortcuts. If a menu is open, Escape closes it
            first.
          </p>
        )}
        {/* Content */}
        <div className="grid grid-cols-1 md:grid-cols-2 gap-6 p-6">
          {sections.length === 0 ? (
            <p className="text-sm text-secondary">No configurable shortcuts are active on this screen.</p>
          ) : (
            sections.map((section) => (
              <div key={section.title}>
                <h3 className="text-sm font-semibold text-accent mb-3 uppercase tracking-wider">{section.title}</h3>
                <div className="space-y-2">
                  {section.shortcuts.map((s) => (
                    <div key={s.keys} className="flex items-center justify-between gap-4">
                      <span className="text-sm text-secondary">{s.description}</span>
                      <div className="flex items-center gap-1 shrink-0">{formatKeys(s.keys)}</div>
                    </div>
                  ))}
                </div>
              </div>
            ))
          )}
        </div>
      </div>
    </div>,
    document.body,
  );
}
