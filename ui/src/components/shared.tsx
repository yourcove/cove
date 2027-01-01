import { useOverlayFocus } from "../hooks/useOverlayFocus";
import { useEffect, useRef, useState, type CSSProperties, type ReactNode, type RefObject } from "react";
import { createPortal } from "react-dom";
import { AlertTriangle, MoreVertical, SlidersHorizontal } from "lucide-react";
import type { FieldProvenance, Tag, TagProvenance } from "../api/types";
import { getFieldProvenanceEntries } from "./FieldProvenanceHover";
import { TagProvenanceHover } from "./TagProvenanceHover";
import { TagMediaHover, type TagMediaReference } from "./EntityMedia";
import { TagGroupMarker, getTagChipColorStyle, normalizeTagColor } from "./TagChipAppearance";

export { RatingBadge } from "./Rating";
export { CustomFieldsDisplay, CustomFieldsEditor } from "./CustomFields";
export { FieldProvenanceHover } from "./FieldProvenanceHover";
export { TagProvenanceHover } from "./TagProvenanceHover";
import { getResolutionBucketLabel } from "../utils/resolutionBuckets";
import { usePopoverPosition } from "../hooks/usePopoverPosition";
import type { Route } from "../router/location";
import { createRouteLinkProps } from "./cardNavigation";

type TagBadgeData = Pick<Tag, "color" | "tagGroupColor"> &
  Partial<Pick<Tag, "id" | "name" | "description" | "imagePath" | "hasImage" | "tagGroupName">>;
export function TagBadge({
  name,
  tag,
  color,
  groupColor,
  groupName,
  onClick,
  route,
  provenance,
  reportable,
  onReportIncorrect,
  onAdjustThreshold,
}: {
  name: string;
  tag?: TagBadgeData;
  color?: string | null;
  groupColor?: string | null;
  groupName?: string | null;
  onClick?: () => void;
  /** Where a clickable chip leads: with onClick and a route the chip is a link that runs onClick on a plain click. */
  route?: Route;
  provenance?: TagProvenance[];
  reportable?: boolean;
  onReportIncorrect?: () => void;
  onAdjustThreshold?: () => void;
}) {
  const interactive = Boolean(onClick);
  const hasMenu = Boolean(reportable && (onReportIncorrect || onAdjustThreshold));
  const resolvedGroupColor = normalizeTagColor(groupColor ?? tag?.tagGroupColor);
  // An explicit group color that differs from the tag's own group color belongs to another group, so don't
  // borrow the tag's group name for it.
  const ownGroupColor =
    groupColor == null ||
    normalizeTagColor(groupColor)?.toLowerCase() === normalizeTagColor(tag?.tagGroupColor)?.toLowerCase();
  const resolvedGroupName = (groupName ?? (ownGroupColor ? tag?.tagGroupName : null))?.trim();
  const colorStyle = getTagChipColorStyle(color ?? tag?.color ?? groupColor ?? tag?.tagGroupColor);
  const mediaTag = tag?.id
    ? {
        id: tag.id,
        name: tag.name ?? name,
        description: tag.description,
        imagePath: tag.imagePath,
        hasImage: tag.hasImage,
        tagGroupName: resolvedGroupName,
        tagGroupColor: resolvedGroupColor,
      }
    : undefined;

  const badgeContent = (
    <>
      <TagGroupMarker color={resolvedGroupColor} name={resolvedGroupName} />
      <span>{name}</span>
    </>
  );
  const withMediaHover = (content: ReactNode) =>
    mediaTag && !provenance?.length ? <TagMediaHover tag={mediaTag}>{content}</TagMediaHover> : content;

  // Without a menu, the whole chip is a single button (or static span) as before.
  if (!hasMenu) {
    const badge = interactive ? (
      <ChipTrigger
        route={route}
        onClick={onClick}
        style={colorStyle}
        className="inline-flex min-h-9 items-center gap-1.5 rounded border border-border bg-card px-2.5 py-1 text-xs font-medium text-secondary transition hover:bg-card-hover hover:text-foreground sm:min-h-0 sm:px-2 sm:py-0.5"
      >
        {badgeContent}
      </ChipTrigger>
    ) : (
      <span
        style={colorStyle}
        className="inline-flex items-center gap-1.5 rounded border border-border bg-card px-2 py-0.5 text-xs font-medium text-secondary"
      >
        {badgeContent}
      </span>
    );

    const badgeWithProvenance = (
      <TagProvenanceHover provenance={provenance} mediaTag={mediaTag}>
        {badge}
      </TagProvenanceHover>
    );
    return withMediaHover(badgeWithProvenance);
  }

  // With a menu, the chip box hosts the trigger inline (right edge) rather than a button-nested-in-button.
  // The menu routes the two intents apart: tuning how often a tag appears is a global threshold change,
  // while "this detection is wrong" is the rare per-video correction that deletes the AI's finding.
  const badgeWithMenu = (
    <TagBadgeWithMenu
      name={name}
      colorStyle={colorStyle}
      interactive={interactive}
      onClick={onClick}
      route={route}
      provenance={provenance}
      mediaTag={mediaTag}
      onReportIncorrect={onReportIncorrect}
      onAdjustThreshold={onAdjustThreshold}
    >
      {badgeContent}
    </TagBadgeWithMenu>
  );
  return withMediaHover(badgeWithMenu);
}

function TagBadgeWithMenu({
  name,
  colorStyle,
  interactive,
  onClick,
  route,
  provenance,
  mediaTag,
  children,
  onReportIncorrect,
  onAdjustThreshold,
}: {
  name: string;
  colorStyle?: CSSProperties;
  interactive: boolean;
  onClick?: () => void;
  route?: Route;
  provenance?: TagProvenance[];
  mediaTag?: TagMediaReference;
  children: ReactNode;
  onReportIncorrect?: () => void;
  onAdjustThreshold?: () => void;
}) {
  const chip = (
    <span
      style={colorStyle}
      className="inline-flex min-h-9 items-center gap-1 rounded border border-border bg-card py-1 pl-2.5 pr-1 text-xs font-medium text-secondary sm:min-h-0 sm:py-0.5 sm:pl-2"
    >
      {interactive ? (
        <ChipTrigger
          route={route}
          onClick={onClick}
          className="inline-flex items-center gap-1.5 transition hover:text-foreground"
        >
          {children}
        </ChipTrigger>
      ) : (
        <span className="inline-flex items-center gap-1.5">{children}</span>
      )}
      <TagActionMenu
        name={name}
        onReportIncorrect={onReportIncorrect}
        onAdjustThreshold={onAdjustThreshold}
        triggerClassName="-my-0.5 inline-flex items-center rounded p-0.5 text-muted transition hover:text-foreground"
        iconClassName="h-3 w-3"
      />
    </span>
  );

  return (
    <TagProvenanceHover provenance={provenance} mediaTag={mediaTag}>
      {chip}
    </TagProvenanceHover>
  );
}

/** The clickable part of a tag or provenance chip: a link when it has a route, otherwise a button. */
function ChipTrigger({
  route,
  onClick,
  style,
  className,
  children,
}: {
  route?: Route;
  onClick?: () => void;
  style?: CSSProperties;
  className: string;
  children: ReactNode;
}) {
  if (route) {
    return (
      <a {...createRouteLinkProps<HTMLAnchorElement>(route, onClick)} style={style} className={className}>
        {children}
      </a>
    );
  }
  return (
    <button type="button" onClick={onClick} style={style} className={className}>
      {children}
    </button>
  );
}

// The "⋯" trigger + dropdown for a derived ("locked") tag chip, shared by the read-only Details chip
// and the Edit-tab tag selector. It deliberately routes the two intents apart: tuning how often a tag
// appears is a global threshold change, while "this detection is wrong" is the rare per-video
// correction that deletes the AI's finding. Renders nothing if neither action is available.
export function TagActionMenu({
  name,
  onReportIncorrect,
  onAdjustThreshold,
  triggerClassName,
  iconClassName,
}: {
  name: string;
  onReportIncorrect?: () => void;
  onAdjustThreshold?: () => void;
  triggerClassName?: string;
  iconClassName?: string;
}) {
  const [open, setOpen] = useState(false);
  const triggerRef = useRef<HTMLButtonElement>(null);
  if (!onReportIncorrect && !onAdjustThreshold) return null;

  return (
    <span className="inline-flex">
      <button
        ref={triggerRef}
        aria-haspopup="menu"
        aria-expanded={open}
        type="button"
        aria-label={`More actions for ${name}`}
        title="More actions"
        onClick={(e) => {
          e.stopPropagation();
          e.preventDefault();
          setOpen((value) => !value);
        }}
        className={triggerClassName ?? "rounded p-0.5 text-muted transition hover:text-foreground"}
      >
        <MoreVertical className={iconClassName ?? "h-3.5 w-3.5"} />
      </button>
      {open && (
        <ChipActionMenu
          anchorRef={triggerRef}
          name={name}
          onClose={() => setOpen(false)}
          onAdjustThreshold={onAdjustThreshold}
          onReportIncorrect={onReportIncorrect}
        />
      )}
    </span>
  );
}

export function ChipActionMenu({
  name,
  anchorRef,
  onClose,
  onRemove,
  onAdjustThreshold,
  onReportIncorrect,
}: {
  name: string;
  anchorRef: RefObject<HTMLElement | null>;
  onClose: () => void;
  onRemove?: () => void;
  onAdjustThreshold?: () => void;
  onReportIncorrect?: () => void;
}) {
  const menuRef = useRef<HTMLDivElement>(null);
  const { style: menuStyle } = usePopoverPosition(true, anchorRef, menuRef);
  useOverlayFocus(true, menuRef, onClose, "menu");
  // Dismiss on page scroll so an off-screen menu cannot swallow subsequent clicks.
  useEffect(() => {
    const closeOnPageScroll = (event: Event) => {
      if (event.target instanceof Node && menuRef.current?.contains(event.target)) return;
      onClose();
    };
    window.addEventListener("scroll", closeOnPageScroll, true);
    window.addEventListener("resize", onClose);
    return () => {
      window.removeEventListener("scroll", closeOnPageScroll, true);
      window.removeEventListener("resize", onClose);
    };
  }, [onClose]);
  return createPortal(
    <>
      <div
        className="fixed inset-0 z-[210]"
        onClick={onClose}
        onContextMenu={(e) => {
          e.preventDefault();
          onClose();
        }}
      />
      <div
        ref={menuRef}
        role="menu"
        aria-label={"Actions for " + name}
        onFocus={(event) => event.stopPropagation()}
        onKeyDown={(event) => {
          // Holding the key that opened the menu must not activate its first action.
          if (event.repeat && (event.key === "Enter" || event.key === " ")) event.preventDefault();
        }}
        className="fixed z-[211] w-64 overflow-y-auto rounded-md border border-border bg-surface p-1 shadow-xl"
        style={menuStyle}
      >
        {onRemove && (
          <button
            type="button"
            role="menuitem"
            className="w-full break-words rounded px-2 py-1.5 text-left text-xs text-red-300 hover:bg-card"
            onClick={() => {
              onClose();
              onRemove();
            }}
          >
            Remove {name}
          </button>
        )}
        {onAdjustThreshold ? (
          <button
            role="menuitem"
            type="button"
            onClick={() => {
              onClose();
              onAdjustThreshold();
            }}
            className="flex w-full items-start gap-2 rounded px-2 py-1.5 text-left text-xs text-foreground transition hover:bg-card"
          >
            <SlidersHorizontal className="mt-0.5 h-3.5 w-3.5 shrink-0 text-muted" />
            <span>
              <span className="block font-medium">Adjust when this tag appears</span>
              <span className="block text-muted">Changes the tag's threshold — affects all videos</span>
            </span>
          </button>
        ) : null}
        {onReportIncorrect ? (
          <button
            role="menuitem"
            type="button"
            onClick={() => {
              onClose();
              onReportIncorrect();
            }}
            className="flex w-full items-start gap-2 rounded px-2 py-1.5 text-left text-xs text-red-300 transition hover:bg-card"
          >
            <AlertTriangle className="mt-0.5 h-3.5 w-3.5 shrink-0" />
            <span>
              <span className="block font-medium">This detection is wrong</span>
              <span className="block text-red-300/70">Removes the AI's detection from this video</span>
            </span>
          </button>
        ) : null}
      </div>
    </>,
    document.body,
  );
}

function fieldProvenanceValueContainsTag(value: unknown, tagName: string) {
  if (typeof value === "string") {
    return value === tagName || value.includes(tagName);
  }

  if (Array.isArray(value)) {
    return value.some((item) => {
      if (typeof item === "string") {
        return item === tagName || item.includes(tagName);
      }
      if (item && typeof item === "object") {
        return ["name", "tagName", "value", "label"].some((key) => {
          const candidate = (item as Record<string, unknown>)[key];
          return typeof candidate === "string" && (candidate === tagName || candidate.includes(tagName));
        });
      }
      return false;
    });
  }

  if (value && typeof value === "object") {
    return ["name", "tagName", "value", "label"].some((key) => {
      const candidate = (value as Record<string, unknown>)[key];
      return typeof candidate === "string" && (candidate === tagName || candidate.includes(tagName));
    });
  }

  return false;
}

export function resolveTagProvenance(
  tag: Pick<Tag, "name" | "provenance">,
  fieldProvenance?: FieldProvenance[],
  fieldKey: string | string[] = "tags",
) {
  if (tag.provenance?.length) {
    return tag.provenance;
  }

  const fallback = getFieldProvenanceEntries(fieldProvenance, fieldKey)
    .filter((entry) => fieldProvenanceValueContainsTag(entry.value, tag.name))
    .map(
      (entry) =>
        ({
          sourceKey: entry.sourceKey,
          sourceRunId: entry.sourceRunId,
          modelKey: entry.modelKey,
          confidence: entry.confidence,
          appliedAt: entry.createdAt,
        }) satisfies TagProvenance,
    );

  return fallback.length > 0 ? fallback : tag.provenance;
}

export function buildTagProvenanceById(
  tags: Array<Pick<Tag, "id" | "name" | "provenance">>,
  fieldProvenance?: FieldProvenance[],
  fieldKey: string | string[] = "tags",
) {
  return Object.fromEntries(
    tags.map((tag) => [tag.id, resolveTagProvenance(tag, fieldProvenance, fieldKey)]),
  ) as Record<number, TagProvenance[] | undefined>;
}

export function ProvenanceBadge({
  name,
  provenance,
  onClick,
  route,
  sourceLabel = "Source",
  children,
}: {
  name: string;
  provenance?: TagProvenance[];
  onClick?: () => void;
  /** Where a clickable badge leads: with onClick and a route the badge is a link that runs onClick on a plain click. */
  route?: Route;
  sourceLabel?: string;
  children?: ReactNode;
}) {
  const interactive = Boolean(onClick);

  const badgeContent = (
    <>
      <span>{children ?? name}</span>
    </>
  );

  const badge = interactive ? (
    <ChipTrigger
      route={route}
      onClick={onClick}
      className="inline-flex min-h-9 items-center gap-1.5 rounded border border-border bg-card px-2.5 py-1 text-xs font-medium text-secondary transition hover:bg-card-hover hover:text-foreground sm:min-h-0 sm:px-2 sm:py-0.5"
    >
      {badgeContent}
    </ChipTrigger>
  ) : (
    <span className="inline-flex items-center gap-1.5 rounded border border-border bg-card px-2 py-0.5 text-xs font-medium text-secondary">
      {badgeContent}
    </span>
  );

  return (
    <TagProvenanceHover provenance={provenance} sourceLabel={sourceLabel}>
      {badge}
    </TagProvenanceHover>
  );
}

export function formatDuration(seconds: number): string {
  if (!seconds || seconds <= 0) return "0:00";
  const h = Math.floor(seconds / 3600);
  const m = Math.floor((seconds % 3600) / 60);
  const s = Math.floor(seconds % 60);
  if (h > 0) return `${h}:${m.toString().padStart(2, "0")}:${s.toString().padStart(2, "0")}`;
  return `${m}:${s.toString().padStart(2, "0")}`;
}

export function formatFileSize(bytes: number): string {
  if (bytes === 0) return "0 B";
  const k = 1024;
  const sizes = ["B", "KB", "MB", "GB", "TB", "PB", "EB"];
  // Clamp so fractions stay in bytes and totals past the largest unit keep a unit.
  const i = Math.min(sizes.length - 1, Math.max(0, Math.floor(Math.log(bytes) / Math.log(k))));
  return parseFloat((bytes / Math.pow(k, i)).toFixed(1)) + " " + sizes[i];
}

export { formatDate } from "../utils/dateFormat";

export function getResolutionLabel(width: number, height: number): string | null {
  return getResolutionBucketLabel(width, height);
}
