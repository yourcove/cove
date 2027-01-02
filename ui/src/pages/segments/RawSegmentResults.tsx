import {
  listFrameClass,
  listGridHeaderClass,
  listGridRowClass,
  listTitleClass,
  listRowStateClass,
} from "../../components/listRowStyles";
import { createNestedRouteLinkProps } from "../../components/cardNavigation";
import { useMemo } from "react";
import { Fingerprint, FolderOpen } from "lucide-react";
import { VirtualizedEntityGrid } from "../../components/VirtualizedEntityLayouts";
import { SegmentTile, SuggestedNameMarker } from "../../components/EntityCards";
import type { DisplayMode } from "../../components/ListPage";
import { ListSelectionCheckbox } from "../../components/ListSelectionCheckbox";
import { RouteCardLinkOverlay } from "../../components/RouteCardLinkOverlay";
import {
  toggleOptionsFromEvent,
  type BoundMultiSelectToggleHandler,
  type MultiSelectToggleHandler,
} from "../../hooks/useMultiSelect";
import {
  buildRawSegmentTitle,
  formatShownTitle,
  formatDate,
  formatSegmentCardEyebrow,
  formatSourceLabel,
  formatSegmentRange,
  Pill,
  SegmentVideoPreview,
  rawSegmentFaceRoute,
  rawSegmentFaceName,
  rawSegmentPlaceholderFaceId,
} from "./segmentDisplayUtils";
import { useSegmentListDensity, type SegmentListDensity } from "./segmentListDensity";
import type { RawSegmentItem } from "./types";
import { useListedFaceNames, type ListedFaceName } from "./useListedFaceNames";

interface Props {
  displayMode: DisplayMode;
  items: RawSegmentItem[];
  canReadVideos: boolean;
  canReadFaces: boolean;
  onNavigate: (route: any) => void;
  selectedIds: Set<string | number>;
  onToggle: MultiSelectToggleHandler<string | number>;
  selecting: boolean;
  infinitePageSize: boolean;
  hasNextPage?: boolean;
  isFetchingNextPage?: boolean;
  loadMore: () => void;
}

const segmentColumns = "lg:grid-cols-[minmax(0,1.3fr)_140px_minmax(0,1fr)_120px_120px]";

export function RawSegmentResults({
  displayMode,
  items,
  canReadVideos,
  canReadFaces,
  onNavigate,
  selectedIds,
  onToggle,
  selecting,
  infinitePageSize,
  hasNextPage,
  isFetchingNextPage,
  loadMore,
}: Props) {
  const listDensity = useSegmentListDensity();
  const placeholderFaceIds = useMemo(() => items.flatMap((item) => rawSegmentPlaceholderFaceId(item) ?? []), [items]);
  const faceNames = useListedFaceNames(placeholderFaceIds, canReadFaces);

  if (displayMode === "grid") {
    return (
      <VirtualizedEntityGrid
        items={items}
        getItemKey={(item) => item.key}
        minCardWidth="var(--card-min-width, 220px)"
        estimateRowHeight={300}
        infinitePageSize={infinitePageSize}
        hasNextPage={hasNextPage}
        isFetchingNextPage={isFetchingNextPage}
        loadMore={loadMore}
        renderItem={(item) => {
          const videoRoute = { page: "video", id: item.hostId, seekTo: item.startSec } as const;
          const faceRoute = canReadFaces ? rawSegmentFaceRoute(item) : undefined;
          const faceName = rawSegmentFaceName(item, faceNames);
          const title = faceName?.name ?? buildRawSegmentTitle(item);
          return (
            <SegmentTile
              segment={{ ...item, title, titleIsSuggestion: !!faceName?.suggested }}
              label={`Open raw segment ${formatShownTitle(title, faceName?.suggested)}`}
              eyebrow={formatSegmentCardEyebrow(item.startSec, item.endSec)}
              onClick={(toggleOptions) =>
                selecting ? onToggle(item.id, toggleOptions) : onNavigate({ page: "segment", id: item.id })
              }
              selected={selectedIds.has(item.id)}
              onSelect={(toggleOptions) => onToggle(item.id, toggleOptions)}
              selecting={selecting}
              hostRoute={canReadVideos ? videoRoute : undefined}
              onOpenHost={() => onNavigate(videoRoute)}
              faceRoute={faceRoute}
              onOpenFace={() => faceRoute && onNavigate(faceRoute)}
            />
          );
        }}
      />
    );
  }

  return (
    <div className={listFrameClass}>
      <RawSegmentListHeader />
      <div className="divide-y divide-border">
        {items.map((item) => (
          <RawSegmentListRow
            key={item.key}
            item={item}
            canReadVideos={canReadVideos}
            canReadFaces={canReadFaces}
            faceNames={faceNames}
            onNavigate={onNavigate}
            selected={selectedIds.has(item.id)}
            onToggle={(toggleOptions) => onToggle(item.id, toggleOptions)}
            selecting={selecting}
            density={listDensity}
          />
        ))}
      </div>
    </div>
  );
}

/** The column headings of the raw segment list; extensions that list segments as rows share it. */
export function RawSegmentListHeader() {
  return (
    <div className={listGridHeaderClass}>
      <span aria-hidden="true" className="w-8 shrink-0 pointer-coarse:w-11" />
      <div className={`grid flex-1 min-w-0 items-center gap-3 ${segmentColumns}`}>
        <span>Segment</span>
        <span>Range</span>
        <span>Video</span>
        <span>Source</span>
        <span>Updated</span>
      </div>
    </div>
  );
}

export function RawSegmentListRow({
  item,
  canReadVideos,
  canReadFaces,
  faceNames,
  onNavigate,
  selected,
  onToggle,
  selecting,
  density,
}: {
  item: RawSegmentItem;
  canReadVideos: boolean;
  canReadFaces: boolean;
  faceNames?: ReadonlyMap<number, ListedFaceName>;
  onNavigate: (route: any) => void;
  selected: boolean;
  onToggle: BoundMultiSelectToggleHandler<string | number>;
  selecting: boolean;
  density: SegmentListDensity;
}) {
  const faceRoute = canReadFaces ? rawSegmentFaceRoute(item) : undefined;
  const faceName = faceNames ? rawSegmentFaceName(item, faceNames) : undefined;
  const title = faceName?.name ?? buildRawSegmentTitle(item);

  return (
    <div
      data-result-item
      onClick={selecting ? (event) => onToggle(toggleOptionsFromEvent(event)) : undefined}
      className={`video-card group ${listGridRowClass} ${density.rowPaddingClassName} ${listRowStateClass(selected)}`}
    >
      <RouteCardLinkOverlay
        route={{ page: "segment", id: item.id }}
        onClick={() => onNavigate({ page: "segment", id: item.id })}
        label={`Open raw segment ${formatShownTitle(title, faceName?.suggested)}`}
        disabled={selecting}
      />
      <ListSelectionCheckbox
        label={`Select segment ${formatShownTitle(title, faceName?.suggested)}`}
        checked={selected}
        onToggle={onToggle}
      />
      <div className={`grid min-w-0 flex-1 grid-cols-1 items-center gap-x-3 gap-y-2 ${segmentColumns}`}>
        <div className="flex min-w-0 items-center gap-3">
          {density.showPreview ? (
            <div
              className="hidden shrink-0 overflow-hidden rounded-lg bg-surface sm:block"
              style={{ height: density.previewHeight, width: density.previewWidth }}
            >
              <SegmentVideoPreview
                hostId={item.hostId}
                segmentId={item.id}
                updatedAt={item.updatedAt}
                startSec={item.startSec}
                endSec={item.endSec}
                title={formatShownTitle(title, faceName?.suggested)}
                imgClassName="h-full w-full object-cover"
              />
            </div>
          ) : null}
          <div className="min-w-0">
            <div className="flex min-w-0 items-center gap-1.5">
              <div className={listTitleClass} title={title}>
                {title}
              </div>
              {faceName?.suggested ? <SuggestedNameMarker /> : null}
            </div>
            <div className="mt-1 flex flex-wrap items-center gap-1.5 text-[11px] text-secondary">
              {item.tagName ? <Pill>{item.tagName}</Pill> : null}
              {item.kind ? <Pill>{item.kind}</Pill> : null}
              {item.performerName || item.refLabel ? <Pill>{item.performerName || item.refLabel}</Pill> : null}
              {item.confidence != null ? <Pill>{Math.round(item.confidence * 100)}%</Pill> : null}
            </div>
          </div>
        </div>
        <div className="hidden text-xs text-secondary lg:block">{formatSegmentRange(item.startSec, item.endSec)}</div>
        <div className="min-w-0 text-xs text-secondary lg:text-sm">
          <div className="truncate text-foreground" title={item.videoTitle}>
            {item.videoTitle}
          </div>
          {canReadVideos || faceRoute ? (
            <div className="mt-1 flex flex-wrap items-center gap-2">
              {canReadVideos ? (
                <a
                  {...createNestedRouteLinkProps<HTMLAnchorElement>(
                    { page: "video", id: item.hostId, seekTo: item.startSec },
                    () => onNavigate({ page: "video", id: item.hostId, seekTo: item.startSec }),
                  )}
                  className="relative z-10 inline-flex items-center gap-1 text-accent hover:underline"
                >
                  <FolderOpen className="h-3.5 w-3.5" />
                  Open video
                </a>
              ) : null}
              {faceRoute ? (
                <a
                  {...createNestedRouteLinkProps<HTMLAnchorElement>(faceRoute, () => onNavigate(faceRoute))}
                  className="relative z-10 inline-flex items-center gap-1 text-accent hover:underline"
                >
                  <Fingerprint className="h-3.5 w-3.5" />
                  Open face
                </a>
              ) : null}
            </div>
          ) : null}
        </div>
        <div className="hidden text-xs text-secondary lg:block">{formatSourceLabel(item.sourceKey)}</div>
        <div className="hidden text-xs text-secondary lg:block">{formatDate(item.updatedAt)}</div>
        <div className="flex flex-wrap items-center gap-x-3 gap-y-1 text-[11px] text-secondary lg:hidden">
          <span>{formatSegmentRange(item.startSec, item.endSec)}</span>
          <span>{formatSourceLabel(item.sourceKey)}</span>
          <span>{formatDate(item.updatedAt)}</span>
        </div>
      </div>
    </div>
  );
}
