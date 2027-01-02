import { getListThumbnailHeightPx, listHeaderClass, listRowPadding, listRowStateClass } from "./listRowStyles";
import { ListSelectionCheckbox } from "./ListSelectionCheckbox";
import { resultListProps } from "../keyboard/resultNavigation";
import {
  useCallback,
  useEffect,
  useMemo,
  useRef,
  useState,
  type CSSProperties,
  type PointerEvent as ReactPointerEvent,
} from "react";
import { Layers } from "lucide-react";
import { resolveEntityTags, useTagLookup } from "../hooks/useEntityTags";
import type { EntityEngagement, Group, VideoListEntry } from "../api/types";
import { toggleOptionsFromEvent, type MultiSelectToggleHandler } from "../hooks/useMultiSelect";
import { useListPageCardSizeContext } from "./ListPageCardSizeContext";
import { createNestedRouteLinkProps } from "./cardNavigation";
import {
  clampVideoListColumnWidth,
  DEFAULT_VIDEO_LIST_COLUMN_IDS,
  getVideoListTitle,
  hasVideoListColumnWidths,
  VIDEO_LIST_THUMBNAIL_PADDING_PX,
  VIDEO_LIST_MIN_COLUMN_WIDTH_PX,
  VIDEO_LIST_MAX_COLUMN_WIDTH_PX,
  VIDEO_LIST_COLUMN_BY_ID,
  VIDEO_LIST_FLUID_COLUMN_MIN_WIDTH_PX,
  VIDEO_LIST_SELECTION_COLUMN_WIDTH_PX,
  type VideoListCellContext,
  type VideoListColumnDefinition,
  type VideoListColumnId,
  type VideoListColumnWidths,
} from "./videoListColumns";

export interface VideoListTableProps {
  entries: VideoListEntry[];
  columnIds: readonly VideoListColumnId[];
  /** User-resized widths; a column without an entry uses its built-in fixed width or stays fluid. */
  columnWidths?: VideoListColumnWidths;
  /** Enables the header drag handles. Called once per finished drag with the complete width map. */
  onColumnWidthsChange?: (next: VideoListColumnWidths) => void;
  engagementById: ReadonlyMap<number, EntityEngagement>;
  onNavigate: (route: any) => void;
  selectedIds?: Set<number>;
  onToggle?: MultiSelectToggleHandler;
  /** Selects or clears every visible video at once; used by the header checkbox. */
  onSelectVisible?: (ids: number[], selected: boolean) => void;
  selecting?: boolean;
}

export function resolveVideoListColumnDefinitions(columnIds: readonly VideoListColumnId[]) {
  const columns = columnIds
    .map((id) => VIDEO_LIST_COLUMN_BY_ID.get(id))
    .filter((column): column is VideoListColumnDefinition => column != null);
  if (columns.length > 0) return columns;
  return DEFAULT_VIDEO_LIST_COLUMN_IDS.map((id) => VIDEO_LIST_COLUMN_BY_ID.get(id)!);
}

export { getListThumbnailHeightPx as getVideoListThumbnailHeightPx };
/** Pixel width for a column, or `undefined` for a fluid column that shares the remaining table width. */
export function getVideoListColumnWidthPx(
  column: VideoListColumnDefinition,
  thumbnailHeightPx: number,
  columnWidths: VideoListColumnWidths = {},
) {
  const userWidth = columnWidths[column.id];
  if (userWidth != null) return userWidth;
  if (column.id === "thumbnail") return Math.round((thumbnailHeightPx * 16) / 9) + VIDEO_LIST_THUMBNAIL_PADDING_PX;
  return column.widthPx;
}

/**
 * The table uses `table-layout: fixed` so fluid columns split the leftover width evenly. This minimum keeps every
 * fluid column readable; below it the selected fields wrap within a single cell.
 */
export function getVideoListTableMinWidthPx(
  columns: readonly VideoListColumnDefinition[],
  thumbnailHeightPx: number,
  showSelection: boolean,
  columnWidths: VideoListColumnWidths = {},
) {
  const columnsWidth = columns.reduce(
    (total, column) =>
      total +
      (getVideoListColumnWidthPx(column, thumbnailHeightPx, columnWidths) ?? VIDEO_LIST_FLUID_COLUMN_MIN_WIDTH_PX),
    0,
  );
  return columnsWidth + (showSelection ? VIDEO_LIST_SELECTION_COLUMN_WIDTH_PX : 0);
}

function alignmentClass(align: VideoListColumnDefinition["align"]) {
  if (align === "right") return "text-right";
  if (align === "center") return "text-center";
  return "text-left";
}

interface ResizeDrag {
  columnId: VideoListColumnId;
  pointerId: number;
  startX: number;
  startWidth: number;
}

export function VideoListTable({
  entries,
  columnIds,
  columnWidths,
  onColumnWidthsChange,
  engagementById,
  onNavigate,
  selectedIds,
  onToggle,
  onSelectVisible,
  selecting,
}: VideoListTableProps) {
  const columns = useMemo(() => resolveVideoListColumnDefinitions(columnIds), [columnIds]);
  const zoomLevel = useListPageCardSizeContext()?.zoomLevel;
  const thumbnailHeightPx = getListThumbnailHeightPx(zoomLevel);
  const rowPadding = listRowPadding(zoomLevel ?? 1);
  const { lookup: tagLookup } = useTagLookup();
  const cellContext = useMemo<VideoListCellContext>(
    () => ({ onNavigate, thumbnailHeightPx, tagsOf: (video) => resolveEntityTags(video, tagLookup) }),
    [onNavigate, tagLookup, thumbnailHeightPx],
  );
  const videoIds = useMemo(() => entries.flatMap((entry) => (entry.video ? [entry.video.id] : [])), [entries]);
  const showSelection = Boolean(onToggle);
  const selectedVisibleCount = selectedIds ? videoIds.filter((id) => selectedIds.has(id)).length : 0;
  const allVisibleSelected = videoIds.length > 0 && selectedVisibleCount === videoIds.length;
  const someVisibleSelected = selectedVisibleCount > 0 && !allVisibleSelected;
  // Widths follow the pointer during a drag and are committed to the parent once on release.
  const [draftWidths, setDraftWidths] = useState<VideoListColumnWidths | null>(null);
  const dragRef = useRef<ResizeDrag | null>(null);
  const dragCleanupRef = useRef<(() => void) | null>(null);
  const effectiveWidths = draftWidths ?? columnWidths ?? {};

  // Unmounting mid-drag (switching display mode, navigating away) must not leave window listeners behind.
  useEffect(() => () => dragCleanupRef.current?.(), []);

  const [availableWidth, setAvailableWidth] = useState(0);
  const measureTable = useCallback((container: HTMLDivElement | null) => {
    if (!container || typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(([entry]) => setAvailableWidth(entry.contentRect.width));
    observer.observe(container);
    return () => observer.disconnect();
  }, []);

  if (entries.length === 0) return null;

  const resizable = Boolean(onColumnWidthsChange);
  const hasFluidColumn = columns.some(
    (column) => getVideoListColumnWidthPx(column, thumbnailHeightPx, effectiveWidths) == null,
  );
  const minWidth = getVideoListTableMinWidthPx(columns, thumbnailHeightPx, showSelection, effectiveWidths);
  // Keep the handle mounted until a drag has finished.
  const wrapped = availableWidth > 0 && availableWidth < minWidth && !draftWidths;
  // A filler keeps explicitly sized columns from expanding to fill the table.
  const showFiller = !wrapped && !hasFluidColumn;
  const thumbnail = wrapped ? columns.find((column) => column.id === "thumbnail") : undefined;
  const title = wrapped ? columns.find((column) => column.id === "title") : undefined;
  const metadata = wrapped ? columns.filter((column) => column !== thumbnail && column !== title) : [];
  const columnCount = (wrapped ? 1 : columns.length) + (showSelection ? 1 : 0) + (showFiller ? 1 : 0);
  const tableStyle: CSSProperties = {
    tableLayout: "fixed",
    minWidth: wrapped ? undefined : minWidth,
  };

  // A resize must leave enough room for the other columns and their handles.
  const maxWidthFor = (column: VideoListColumnDefinition) => {
    if (!availableWidth) return VIDEO_LIST_MAX_COLUMN_WIDTH_PX;
    const reserved =
      getVideoListColumnWidthPx(column, thumbnailHeightPx, effectiveWidths) ?? VIDEO_LIST_FLUID_COLUMN_MIN_WIDTH_PX;
    return clampVideoListColumnWidth(Math.floor(availableWidth) - minWidth + reserved);
  };

  // Pointer capture keeps the drag alive when the pointer leaves the window; the window listeners are the
  // fallback for environments without capture, and a button-less move or a focus loss ends the drag defensively.
  const startResize = (event: ReactPointerEvent<HTMLDivElement>, column: VideoListColumnDefinition) => {
    if (event.button !== 0 || dragRef.current) return;
    const header = event.currentTarget.parentElement;
    const startWidth = clampVideoListColumnWidth(
      getVideoListColumnWidthPx(column, thumbnailHeightPx, effectiveWidths) ??
        header?.getBoundingClientRect().width ??
        VIDEO_LIST_FLUID_COLUMN_MIN_WIDTH_PX,
    );
    const drag: ResizeDrag = { columnId: column.id, pointerId: event.pointerId, startX: event.clientX, startWidth };
    const baseWidths = columnWidths ?? {};
    const maxWidth = maxWidthFor(column);
    const widthAt = (clientX: number) =>
      Math.min(maxWidth, clampVideoListColumnWidth(startWidth + (clientX - drag.startX)));
    let moved = false;
    const finish = (clientX: number | null) => {
      window.removeEventListener("pointermove", onMove);
      window.removeEventListener("pointerup", onEnd);
      window.removeEventListener("pointercancel", onEnd);
      window.removeEventListener("blur", onBlur);
      dragRef.current = null;
      dragCleanupRef.current = null;
      setDraftWidths(null);
      // A click without movement (including the two clicks of a double-click reset) does not commit a width.
      if (clientX != null && moved) onColumnWidthsChange?.({ ...baseWidths, [drag.columnId]: widthAt(clientX) });
    };
    const onMove = (moveEvent: PointerEvent) => {
      if (moveEvent.pointerId !== drag.pointerId) return;
      if (moveEvent.buttons === 0) {
        finish(moved ? moveEvent.clientX : null);
        return;
      }
      moved = true;
      setDraftWidths({ ...baseWidths, [drag.columnId]: widthAt(moveEvent.clientX) });
    };
    const onEnd = (endEvent: PointerEvent) => {
      if (endEvent.pointerId !== drag.pointerId) return;
      finish(endEvent.clientX);
    };
    const onBlur = () => finish(null);
    dragRef.current = drag;
    dragCleanupRef.current = () => finish(null);
    try {
      event.currentTarget.setPointerCapture?.(event.pointerId);
    } catch {
      // Synthetic or already-released pointers cannot be captured; the window listeners still track the drag.
    }
    window.addEventListener("pointermove", onMove);
    window.addEventListener("pointerup", onEnd);
    window.addEventListener("pointercancel", onEnd);
    window.addEventListener("blur", onBlur);
    setDraftWidths({ ...baseWidths, [column.id]: startWidth });
    event.preventDefault();
    event.stopPropagation();
  };

  const resetResize = (column: VideoListColumnDefinition) => {
    if (!columnWidths || columnWidths[column.id] == null) return;
    const next = { ...columnWidths };
    delete next[column.id];
    onColumnWidthsChange?.(next);
  };

  return (
    <div className="w-full px-1">
      <div ref={measureTable} className="overflow-hidden rounded-xl border border-border bg-card">
        <table className="w-full border-collapse text-sm" style={tableStyle} aria-label="Videos">
          <thead className={listHeaderClass}>
            <tr className="border-b border-border">
              {showSelection && (
                <th scope="col" className="py-1" style={{ width: VIDEO_LIST_SELECTION_COLUMN_WIDTH_PX }}>
                  {onSelectVisible && (
                    <ListSelectionCheckbox
                      header
                      label="Select all visible"
                      checked={allVisibleSelected}
                      indeterminate={someVisibleSelected}
                      onToggle={() => onSelectVisible(videoIds, !allVisibleSelected)}
                    />
                  )}
                </th>
              )}
              {wrapped ? (
                <th scope="col" className="py-2 pr-3 text-left">
                  Video
                  {onColumnWidthsChange && columnWidths && hasVideoListColumnWidths(columnWidths) && (
                    <button
                      type="button"
                      className="float-right text-xs text-accent hover:underline"
                      onClick={() => onColumnWidthsChange({})}
                    >
                      Reset column widths
                    </button>
                  )}
                </th>
              ) : (
                columns.map((column, index) => (
                  <th
                    key={column.id}
                    scope="col"
                    className={`relative px-3 py-2 font-medium ${alignmentClass(column.align)}`}
                    style={{ width: getVideoListColumnWidthPx(column, thumbnailHeightPx, effectiveWidths) }}
                  >
                    {column.id === "thumbnail" ? <span className="sr-only">{column.label}</span> : column.label}
                    {resizable && (
                      <div
                        role="separator"
                        aria-orientation="vertical"
                        aria-label={"Resize " + column.label + " column"}
                        tabIndex={0}
                        aria-valuemin={VIDEO_LIST_MIN_COLUMN_WIDTH_PX}
                        aria-valuemax={maxWidthFor(column)}
                        aria-valuenow={
                          getVideoListColumnWidthPx(column, thumbnailHeightPx, effectiveWidths) ??
                          VIDEO_LIST_FLUID_COLUMN_MIN_WIDTH_PX
                        }
                        onKeyDown={(event) => {
                          if (event.ctrlKey || event.metaKey || event.altKey) return;
                          if (event.key === "Enter") {
                            event.preventDefault();
                            resetResize(column);
                            return;
                          }
                          if (event.key !== "ArrowLeft" && event.key !== "ArrowRight") return;
                          event.preventDefault();
                          const width =
                            getVideoListColumnWidthPx(column, thumbnailHeightPx, effectiveWidths) ??
                            event.currentTarget.parentElement!.getBoundingClientRect().width;
                          onColumnWidthsChange?.({
                            ...columnWidths,
                            [column.id]: Math.min(
                              maxWidthFor(column),
                              clampVideoListColumnWidth(width + (event.key === "ArrowLeft" ? -10 : 10)),
                            ),
                          });
                        }}
                        title={`Resize ${column.label} column: drag or use Left and Right to resize, double-click or press Enter to reset`}
                        data-resize-handle={column.id}
                        onPointerDown={(event) => startResize(event, column)}
                        onDoubleClick={() => resetResize(column)}
                        onClick={(event) => event.stopPropagation()}
                        className={`absolute inset-y-0 z-10 w-2 focus-visible:bg-accent cursor-col-resize touch-none select-none ${index === columns.length - 1 ? "right-0" : "-right-1 after:absolute after:inset-y-1.5 after:left-1/2 after:w-px after:bg-border/80 after:content-[''] hover:after:bg-accent"}`}
                      />
                    )}
                  </th>
                ))
              )}
              {showFiller && <th scope="col" aria-hidden="true" className="p-0" />}
            </tr>
          </thead>
          <tbody {...resultListProps}>
            {entries.map((entry) => {
              if (entry.kind === "compilation" && entry.group) {
                return (
                  <CompilationRow
                    key={`compilation-${entry.group.id}`}
                    group={entry.group}
                    columnCount={columnCount}
                    onNavigate={onNavigate}
                  />
                );
              }
              const video = entry.video;
              if (!video) return null;
              const selected = selectedIds?.has(video.id) ?? false;
              const engagement = engagementById.get(video.id);
              return (
                <tr
                  key={`video-${video.id}`}
                  data-result-item
                  data-video-id={video.id}
                  aria-selected={showSelection ? selected : undefined}
                  onClick={(event) =>
                    selecting
                      ? onToggle?.(video.id, toggleOptionsFromEvent(event, videoIds))
                      : onNavigate({ page: "video", id: video.id })
                  }
                  className={`border-b border-border last:border-b-0 ${listRowStateClass(selected)}`}
                >
                  {showSelection && (
                    <td className={`${rowPadding} align-middle`}>
                      <ListSelectionCheckbox
                        checked={selected}
                        label={`Select ${getVideoListTitle(video)}`}
                        onToggle={(options) => onToggle?.(video.id, { ...options, orderedIds: videoIds })}
                      />
                    </td>
                  )}
                  {wrapped ? (
                    <td className={`pr-3 ${rowPadding} ${showSelection ? "" : "pl-3"}`}>
                      <div className="flex flex-wrap items-center gap-x-3 gap-y-1">
                        {thumbnail && (
                          <div className="max-w-[32%] shrink-0 overflow-hidden rounded-md [&>div]:max-w-full">
                            {thumbnail.render(video, engagement, cellContext)}
                          </div>
                        )}
                        <div className="contents sm:flex sm:min-w-0 sm:flex-1 sm:flex-col sm:gap-1">
                          {title && (
                            <div className="min-w-0 flex-1">{title.render(video, engagement, cellContext)}</div>
                          )}
                          <div className="flex min-w-0 basis-full flex-wrap items-center gap-x-3 gap-y-1 text-xs text-secondary empty:hidden">
                            {metadata.map((column) => {
                              const value = column.render(video, engagement, cellContext);
                              if (value == null || value === "") return null;
                              return (
                                <div
                                  key={column.id}
                                  className="flex min-w-0 max-w-full items-center gap-1 wrap-anywhere"
                                >
                                  <span className="shrink-0 text-muted">{column.label}</span>
                                  <div className="min-w-0">{value}</div>
                                </div>
                              );
                            })}
                          </div>
                        </div>
                      </div>
                    </td>
                  ) : (
                    columns.map((column) => (
                      <td
                        key={column.id}
                        className={`overflow-hidden ${column.id === "thumbnail" ? "pr-3 first:pl-2" : "px-3"} ${rowPadding} align-middle ${alignmentClass(column.align)} ${column.cellClassName ?? ""}`}
                      >
                        {column.render(video, engagement, cellContext)}
                      </td>
                    ))
                  )}
                  {showFiller && <td aria-hidden="true" className="p-0" />}
                </tr>
              );
            })}
          </tbody>
        </table>
      </div>
    </div>
  );
}

function CompilationRow({
  group,
  columnCount,
  onNavigate,
}: {
  group: Group;
  columnCount: number;
  onNavigate: (route: any) => void;
}) {
  return (
    <tr
      data-result-item
      data-compilation-id={group.id}
      onClick={() => onNavigate({ page: "compilation", id: group.id })}
      className="cursor-pointer border-b border-border/60 bg-surface/40 transition-colors last:border-b-0 hover:bg-card"
    >
      <td colSpan={columnCount} className="px-3 py-2 align-middle">
        <div className="flex min-w-0 items-center gap-3">
          <div className="flex h-9 w-9 shrink-0 items-center justify-center rounded-md border border-border/70 bg-surface/80 text-muted">
            <Layers className="h-4 w-4" aria-hidden="true" />
          </div>
          <div className="flex min-w-0 flex-1 flex-wrap items-center gap-x-2 gap-y-1">
            <a
              data-result-open
              {...createNestedRouteLinkProps<HTMLAnchorElement>({ page: "compilation", id: group.id }, () =>
                onNavigate({ page: "compilation", id: group.id }),
              )}
              className="min-w-0 truncate text-left font-medium text-foreground transition-colors hover:text-accent"
              title={group.name}
            >
              {group.name}
            </a>
            <span className="rounded-full border border-accent/30 bg-accent/10 px-2 py-0.5 text-[10px] font-semibold uppercase text-accent">
              Compilation
            </span>
            <span
              className="truncate text-xs text-secondary"
              title={[group.studioName, group.date].filter(Boolean).join(" · ")}
            >
              {[group.studioName, group.date].filter(Boolean).join(" · ")}
            </span>
          </div>
          <span className="shrink-0 text-xs text-muted">{group.videoCount} videos</span>
        </div>
      </td>
    </tr>
  );
}
