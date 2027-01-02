import { ListFieldsHeader, ListFieldCells, useListColumns } from "../../components/RelatedListFields";
import { listFrameClass, listGridRowClass, listTitleClass, listRowStateClass } from "../../components/listRowStyles";
import { createNestedRouteLinkProps } from "../../components/cardNavigation";
import { useMemo } from "react";
import { ExternalLink, Fingerprint, FolderOpen } from "lucide-react";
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
  buildSpanDisplayTitle,
  buildSpanTileSegment,
  type DerivedOperandNameMaps,
  formatDate,
  formatShownTitle,
  formatSegmentCardEyebrow,
  formatSegmentDuration,
  formatSegmentRange,
  Pill,
  SegmentVideoPreview,
  spanFaceRoute,
  spanUnnamedFaceId,
} from "./segmentDisplayUtils";
import { useSegmentListDensity, type SegmentListDensity } from "./segmentListDensity";
import type { DerivedSpanItem } from "./types";
import { useDerivedOperandNameMaps } from "./useDerivedOperandNameMaps";
import { useListedFaceNames, type ListedFaceName } from "./useListedFaceNames";

interface Props {
  displayMode: DisplayMode;
  items: DerivedSpanItem[];
  canReadVideos: boolean;
  canReadFaces: boolean;
  onNavigate: (route: any) => void;
  onViewRawSegments: (segmentIds: number[], sourceLabel?: string) => void;
  selectedIds: Set<string | number>;
  onSelectIds?: (ids: (string | number)[]) => void;
  onToggle: MultiSelectToggleHandler<string | number>;
  selecting: boolean;
  infinitePageSize: boolean;
  hasNextPage?: boolean;
  isFetchingNextPage?: boolean;
  loadMore: () => void;
}

export function DerivedSpanResults({
  displayMode,
  items,
  canReadVideos,
  canReadFaces,
  onNavigate,
  onViewRawSegments,
  selectedIds,
  onSelectIds,
  onToggle,
  selecting,
  infinitePageSize,
  hasNextPage,
  isFetchingNextPage,
  loadMore,
}: Props) {
  const operands = useMemo(() => items.flatMap((item) => item.derivedQueryDescriptor?.operands ?? []), [items]);
  const nameMaps = useDerivedOperandNameMaps(operands);
  const unnamedFaceIds = useMemo(
    () => items.flatMap((item) => (item.kind === "derivedQuery" ? [] : (spanUnnamedFaceId(item.reference) ?? []))),
    [items],
  );
  const faceNames = useListedFaceNames(unnamedFaceIds, canReadFaces);
  const listDensity = useSegmentListDensity();
  const layout = useListColumns("spans");

  if (displayMode === "grid") {
    return (
      <VirtualizedEntityGrid
        items={items}
        getItemKey={(item) => item.key}
        minCardWidth="var(--card-min-width, 220px)"
        estimateRowHeight={320}
        infinitePageSize={infinitePageSize}
        hasNextPage={hasNextPage}
        isFetchingNextPage={isFetchingNextPage}
        loadMore={loadMore}
        renderItem={(item) => {
          const { title, titleIsSuggestion } = buildSpanDisplayTitle(item, nameMaps, faceNames);
          const route = {
            page: "video-span",
            id: item.videoId,
            spanKey: item.span.spanKey,
            profileId: item.profileId,
            derivedQueryDescriptor: item.derivedQueryDescriptor,
          };
          const videoRoute = { page: "video", id: item.videoId, seekTo: item.span.startSec } as const;
          const faceRoute = canReadFaces ? spanFaceRoute(item) : undefined;

          return (
            <SegmentTile
              segment={{ ...buildSpanTileSegment(item, title), titleIsSuggestion }}
              route={route}
              label={`Open segment ${formatShownTitle(title, titleIsSuggestion)}`}
              eyebrow={formatSegmentCardEyebrow(item.span.startSec, item.span.endSec)}
              onClick={(toggleOptions) => (selecting ? onToggle(item.id, toggleOptions) : onNavigate(route))}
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
        type="spans"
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
          <DerivedSpanListRow
            key={item.key}
            item={item}
            canReadVideos={canReadVideos}
            canReadFaces={canReadFaces}
            onNavigate={onNavigate}
            onViewRawSegments={onViewRawSegments}
            selected={selectedIds.has(item.id)}
            onToggle={(toggleOptions) => onToggle(item.id, toggleOptions)}
            selecting={selecting}
            nameMaps={nameMaps}
            faceNames={faceNames}
            density={listDensity}
          />
        ))}
      </div>
    </div>
  );
}

function DerivedSpanListRow({
  item,
  canReadVideos,
  canReadFaces,
  onNavigate,
  onViewRawSegments,
  selected,
  onToggle,
  selecting,
  nameMaps,
  faceNames,
  density,
}: {
  item: DerivedSpanItem;
  canReadVideos: boolean;
  canReadFaces: boolean;
  onNavigate: (route: any) => void;
  onViewRawSegments: (segmentIds: number[], sourceLabel?: string) => void;
  selected: boolean;
  onToggle: BoundMultiSelectToggleHandler<string | number>;
  selecting: boolean;
  nameMaps?: DerivedOperandNameMaps;
  faceNames: ReadonlyMap<number, ListedFaceName>;
  density: SegmentListDensity;
}) {
  const { title, derivedName, titleIsSuggestion } = buildSpanDisplayTitle(item, nameMaps, faceNames);
  const primaryRawSegmentId = item.span.segmentIds[0];
  const coverSegmentId = item.coverSegmentId ?? primaryRawSegmentId;
  const faceRoute = canReadFaces ? spanFaceRoute(item) : undefined;

  return (
    <div
      role="row"
      aria-selected={selected}
      data-result-item
      onClick={selecting ? (event) => onToggle(toggleOptionsFromEvent(event)) : undefined}
      className={`video-card group ${listGridRowClass} ${density.rowPaddingClassName} ${listRowStateClass(selected)}`}
    >
      <RouteCardLinkOverlay
        route={{
          page: "video-span",
          id: item.videoId,
          spanKey: item.span.spanKey,
          profileId: item.profileId,
          derivedQueryDescriptor: item.derivedQueryDescriptor,
        }}
        onClick={() =>
          onNavigate({
            page: "video-span",
            id: item.videoId,
            spanKey: item.span.spanKey,
            profileId: item.profileId,
            derivedQueryDescriptor: item.derivedQueryDescriptor,
          })
        }
        label={`Open span ${formatShownTitle(title, titleIsSuggestion)}`}
        disabled={selecting}
      />
      <div role="cell">
        <ListSelectionCheckbox
          label={`Select span ${formatShownTitle(title, titleIsSuggestion)}`}
          checked={selected}
          onToggle={onToggle}
        />
      </div>
      <ListFieldCells
        type="spans"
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
                  hostId={item.videoId}
                  segmentId={coverSegmentId}
                  updatedAt={item.coverVersion ?? item.videoUpdatedAt}
                  startSec={item.span.startSec}
                  endSec={item.span.endSec}
                  title={formatShownTitle(title, titleIsSuggestion)}
                  imgClassName="h-full w-full object-cover"
                />
              </div>
            ) : null}
            <div className="min-w-0">
              <div className="flex min-w-0 items-center gap-1.5">
                <div className={listTitleClass} title={title}>
                  {title}
                </div>
                {titleIsSuggestion ? <SuggestedNameMarker /> : null}
              </div>
              <div className="mt-1 flex flex-wrap items-center gap-1.5 text-[11px] text-secondary">
                {item.span.kind && !derivedName ? <Pill>{item.span.kind}</Pill> : null}
                {item.reference?.faceSourceKey ? <Pill>{item.reference.faceSourceKey}</Pill> : null}
                <Pill>{formatSegmentDuration(item.span.startSec, item.span.endSec)}</Pill>
                {item.confidence != null ? <Pill>{Math.round(item.confidence * 100)}% confidence</Pill> : null}
                <span>
                  {item.span.segmentIds.length} raw segment{item.span.segmentIds.length === 1 ? "" : "s"}
                </span>
              </div>
            </div>
          </div>
        }
        fields={{
          Range: formatSegmentRange(item.span.startSec, item.span.endSec),
          Video: (
            <div className="min-w-0 text-secondary">
              <div className="truncate text-foreground" title={item.videoTitle}>
                {item.videoTitle}
              </div>
              <div className="mt-1 flex flex-wrap items-center gap-2">
                <button
                  type="button"
                  onClick={(event) => {
                    event.preventDefault();
                    event.stopPropagation();
                    onViewRawSegments(
                      item.span.segmentIds,
                      `${formatShownTitle(title, titleIsSuggestion)} ${formatSegmentRange(item.span.startSec, item.span.endSec)}`,
                    );
                  }}
                  className="relative z-10 inline-flex items-center gap-1 text-accent hover:underline"
                >
                  View raw segments ({item.span.segmentIds.length})
                </button>
                {primaryRawSegmentId != null ? (
                  <a
                    {...createNestedRouteLinkProps<HTMLAnchorElement>(
                      { page: "segment", id: primaryRawSegmentId },
                      () => onNavigate({ page: "segment", id: primaryRawSegmentId }),
                    )}
                    className="relative z-10 inline-flex items-center gap-1 text-accent hover:underline"
                  >
                    <ExternalLink className="h-3.5 w-3.5" />
                    Open raw
                  </a>
                ) : null}
                {canReadVideos ? (
                  <a
                    {...createNestedRouteLinkProps<HTMLAnchorElement>(
                      { page: "video", id: item.videoId, seekTo: item.span.startSec },
                      () => onNavigate({ page: "video", id: item.videoId, seekTo: item.span.startSec }),
                    )}
                    className="relative z-10 mt-1 inline-flex items-center gap-1 text-accent hover:underline"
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
            </div>
          ),
          Source: item.span.sourceKey || "Derived",
          Updated: formatDate(item.videoUpdatedAt),
        }}
      />
    </div>
  );
}
