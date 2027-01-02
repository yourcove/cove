export const listFrameClass = "w-full overflow-hidden rounded-xl border border-border bg-card";
export const listInsetClass = "px-2 sm:px-4";
export const listTitleClass = "truncate text-sm font-medium text-foreground";

export function listRowStateClass(selected = false) {
  return `cursor-pointer transition-colors ${selected ? "bg-accent/10" : "hover:bg-surface/40"}`;
}

export function listRowPadding(level: number) {
  return level >= 3 ? "py-2" : "py-1.5";
}

export const listHeaderClass = "bg-surface/70 text-[11px] font-medium uppercase tracking-wide text-muted";
export const listGridHeaderClass = `hidden items-center gap-3 border-b border-border py-1 lg:flex ${listInsetClass} ${listHeaderClass}`;
export const listGridRowClass = `relative flex items-center gap-3 ${listInsetClass}`;

const MIN_THUMBNAIL_HEIGHT_PX = 40;
const MAX_THUMBNAIL_HEIGHT_PX = 120;

export function getListThumbnailHeightPx(zoomLevel: number | undefined) {
  const level = typeof zoomLevel === "number" && Number.isFinite(zoomLevel) ? zoomLevel : 1;
  return Math.min(MAX_THUMBNAIL_HEIGHT_PX, Math.max(MIN_THUMBNAIL_HEIGHT_PX, Math.round(48 + level * 24)));
}
export const selectableListHeaderClass = `flex items-center gap-3 border-b border-border py-1 ${listInsetClass} ${listHeaderClass}`;
