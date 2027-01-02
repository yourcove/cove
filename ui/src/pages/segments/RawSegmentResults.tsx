import { ListFieldsHeader, ListFieldCells, useListColumns } from "../../components/RelatedListFields";
import { tagFromLookup, useTagLookup, type TagLookup } from "../../hooks/useEntityTags";
import { renderListTags, InlineRouteLink } from "../../components/listCells";
import { TagBadge } from "../../components/shared";
import { listFrameClass, listGridRowClass, listTitleClass, listRowStateClass } from "../../components/listRowStyles";
import { createNestedRouteLinkProps } from "../../components/cardNavigation";
import { useMemo } from "react";
import { Fingerprint, FolderOpen } from "lucide-react";
import { VirtualizedEntityGrid } from "../../components/VirtualizedEntityLayouts";
import { SegmentTile, SuggestedNameMarker } from "../../components/EntityCards";
import type { DisplayMode } from "../../components/ListPage";
import { VisibleSelectionCheckbox, ListSelectionCheckbox } from "../../components/ListSelectionCheckbox";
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
  canReadPerformers?: boolean;
  canReadTags?: boolean;
  onNavigate: (route: any) => void;
  selectedIds: Set<string | number>;
  onSelectIds?: (ids: (string | number)[]) => void;
  onToggle: MultiSelectToggleHandler<string | number>;
  selecting: boolean;
  infinitePageSize: boolean;
  hasNextPage?: boolean;
  isFetchingNextPage?: boolean;
  loadMore: () => void;
}

export function RawSegmentResults({
  displayMode,
  items,
  canReadVideos,
  canReadFaces,
  canReadPerformers,
  canReadTags,
  onNavigate,
  selectedIds,
  onSelectIds,
  onToggle,
  selecting,
  infinitePageSize,
  hasNextPage,
  isFetchingNextPage,
  loadMore,
}: Props) {
  const listDensity = useSegmentListDensity();
  const layout = useListColumns("rawsegments");
  const { lookup } = useTagLookup(
    Boolean(canReadTags) && displayMode === "list" && items.some((item) => item.tagId != null),
  );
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
    <div role="table" style={layout.style} className={listFrameClass + " @container text-sm"}>
      <ListFieldsHeader
        type="rawsegments"
        resize={layout.resize}
        selection={
          <VisibleSelectionCheckbox
            ids={items.map((item) => item.id)}
            selectedIds={selectedIds}
            onSelectIds={onSelectIds}
            onToggle={onToggle}
          />
        }
      />
      <div className="divide-y divide-border">
        {items.map((item) => (
          <SegmentRow
            key={item.key}
            item={item}
            canReadVideos={canReadVideos}
            canReadFaces={canReadFaces}
            canReadPerformers={canReadPerformers}
            tagLookup={canReadTags ? lookup : undefined}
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
  const layout = useListColumns("rawsegments");
  return (
    <div className="@container" style={layout.style}>
      <div className="hidden @min-[1100px]:block">
        <ListFieldsHeader type="rawsegments" selection={<span className="block w-8 pointer-coarse:w-11" />} />
      </div>
    </div>
  );
}
// Extensions render individual rows outside the list frame, so give them the default grid.
export function RawSegmentListRow(props: React.ComponentProps<typeof SegmentRow>) {
  const layout = useListColumns("rawsegments");
  return (
    <div className="@container" style={layout.style}>
      <SegmentRow {...props} />
    </div>
  );
}
function SegmentRow({
  item,
  canReadVideos,
  canReadFaces,
  canReadPerformers,
  faceNames,
  tagLookup,
  onNavigate,
  selected,
  onToggle,
  selecting,
  density,
}: {
  item: RawSegmentItem;
  canReadVideos: boolean;
  canReadFaces: boolean;
  canReadPerformers?: boolean;
  tagLookup?: TagLookup;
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
  const tag = item.tagId != null ? tagLookup?.get(item.tagId) : undefined;

  return (
    <div
      role="row"
      aria-selected={selected}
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
      <div role="cell">
        <ListSelectionCheckbox
          label={`Select segment ${formatShownTitle(title, faceName?.suggested)}`}
          checked={selected}
          onToggle={onToggle}
        />
      </div>
      <ListFieldCells
        type="rawsegments"
        title={
          <div className="flex min-w-0 items-center gap-3">
            {density.showPreview ? (
              <div
                className="hidden shrink-0 overflow-hidden rounded-md border border-border/70 bg-surface/80 sm:block"
                style={{
                  aspectRatio: density.previewWidth / density.previewHeight,
                  width: density.previewWidth,
                  maxWidth: "44%",
                }}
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
                {item.kind ? <Pill>{item.kind}</Pill> : null}
                {item.refLabel && !item.performerName ? <Pill>{item.refLabel}</Pill> : null}
                {item.confidence != null ? <Pill>{Math.round(item.confidence * 100)}%</Pill> : null}
              </div>
            </div>
          </div>
        }
        fields={{
          Tags: tag ? (
            <span className="relative z-10 min-w-0">{renderListTags([tagFromLookup(tag)], onNavigate)}</span>
          ) : item.tagName ? (
            <TagBadge name={item.tagName} color={item.colorHint} />
          ) : null,
          Performer: item.performerName && (
            <div className="min-w-0 truncate text-secondary">
              {canReadPerformers && item.performerId && item.performerName ? (
                <InlineRouteLink
                  className="relative z-10"
                  label={item.performerName}
                  route={{ page: "performer", id: item.performerId }}
                  onNavigate={onNavigate}
                />
              ) : (
                item.performerName
              )}
            </div>
          ),
          Range: formatSegmentRange(item.startSec, item.endSec),
          Video: (
            <div className="min-w-0 text-secondary">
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
          ),
          Source: formatSourceLabel(item.sourceKey),
          Updated: formatDate(item.updatedAt),
        }}
      />
    </div>
  );
}
