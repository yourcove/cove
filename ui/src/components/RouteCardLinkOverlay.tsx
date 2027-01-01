import { CARD_CONTROL_VISIBILITY } from "./cardControls";
import { createRouteLinkProps } from "./cardNavigation";
import { imagePreviewShortcut } from "../keyboard/resultNavigation";
import type { Route } from "../router/location";
import { createContext, useContext, type MouseEventHandler, type ReactNode } from "react";
import { toggleOptionsFromEvent, type MultiSelectToggleOptions } from "../hooks/useMultiSelect";

/**
 * The overlay takes the pointer for the whole card, so the browser never shows the tooltips of the text
 * below it. Copy the tooltip of the element under the pointer to the link.
 */
function syncTooltipFromCard(link: HTMLAnchorElement, x: number, y: number) {
  const card = link.parentElement;
  const covered = document.elementsFromPoint?.(x, y).find((element) => element !== link);
  const labelled = covered?.closest("[title]");
  const tooltip = labelled && labelled !== card && card?.contains(labelled) ? labelled.getAttribute("title") : null;
  if (!tooltip) {
    link.removeAttribute("title");
  } else if (link.getAttribute("title") !== tooltip) {
    link.setAttribute("title", tooltip);
  }
}

export function RouteCardLinkOverlay({
  route,
  onClick,
  onPreview,
  label,
  disabled,
  selectionSafeZone,
  onMouseMove,
  onMouseLeave,
}: {
  route: Route;
  onClick: () => void;
  onPreview?: () => void;
  label: string;
  disabled?: boolean;
  selectionSafeZone?: boolean;
  onMouseMove?: MouseEventHandler<HTMLAnchorElement>;
  onMouseLeave?: MouseEventHandler<HTMLAnchorElement>;
}) {
  if (disabled) {
    return null;
  }

  const linkProps = createRouteLinkProps<HTMLAnchorElement>(route, onClick);

  return (
    <a
      {...linkProps}
      {...imagePreviewShortcut(onPreview)}
      data-result-open
      aria-label={label}
      onMouseMove={(event) => {
        syncTooltipFromCard(event.currentTarget, event.clientX, event.clientY);
        onMouseMove?.(event);
      }}
      onMouseLeave={(event) => {
        event.currentTarget.removeAttribute("title");
        onMouseLeave?.(event);
      }}
      className="absolute inset-0 z-[1]"
      style={
        selectionSafeZone ? { clipPath: "polygon(42px 0, 100% 0, 100% 100%, 0 100%, 0 42px, 42px 42px)" } : undefined
      }
    />
  );
}

/**
 * One more button for a card's top-left control row, supplied by the list the card is shown in (a
 * reorder handle, say). It is rendered inside the card, beside the selection toggle, so it moves,
 * scales and is themed with the card's own buttons.
 */
export const CardCornerActionContext = createContext<ReactNode>(null);

export function CardSelectionToggle({
  selected = false,
  selecting = false,
  onToggle,
  label = "item",
}: {
  selected?: boolean;
  selecting?: boolean;
  onToggle?: (options?: MultiSelectToggleOptions) => void;
  /** What the toggle selects, named in its accessible name. */
  label?: string;
}) {
  const cornerAction = useContext(CardCornerActionContext);
  if (!onToggle) {
    return null;
  }

  return (
    <>
      <button
        type="button"
        aria-label={selected ? `Deselect ${label}` : `Select ${label}`}
        data-result-select
        aria-pressed={selected}
        onClick={(event) => {
          event.preventDefault();
          event.stopPropagation();
          onToggle(toggleOptionsFromEvent(event));
        }}
        onPointerDown={(event) => event.stopPropagation()}
        className={`absolute left-0.5 top-0.5 z-10 flex h-8 w-8 items-center justify-center rounded-md ${selected || selecting ? "transition-opacity" : CARD_CONTROL_VISIBILITY}`}
      >
        <span
          className={`flex h-4 w-4 items-center justify-center rounded border shadow-sm ${selected ? "border-accent bg-accent text-white" : "border-border bg-background/95 text-transparent"}`}
        >
          <svg
            viewBox="0 0 16 16"
            className="h-3 w-3"
            fill="none"
            stroke="currentColor"
            strokeWidth="2.2"
            strokeLinecap="round"
            strokeLinejoin="round"
            aria-hidden="true"
          >
            <path d="M3.5 8.25 6.5 11.25 12.5 4.75" />
          </svg>
        </span>
      </button>
      {selecting ? null : cornerAction}
    </>
  );
}
