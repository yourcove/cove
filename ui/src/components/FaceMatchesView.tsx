import { createNestedRouteLinkProps } from "./cardNavigation";
import { resultListProps } from "../keyboard/resultNavigation";
import { ListSelectionCheckbox } from "./ListSelectionCheckbox";
import {
  listFrameClass,
  getListThumbnailHeightPx,
  listGridHeaderClass,
  listGridRowClass,
  listRowPadding,
  listRowStateClass,
  listTitleClass,
} from "./listRowStyles";
import { Fingerprint, UserX } from "lucide-react";
import type { FaceReviewCandidate } from "../api/types";
import { getEntityCardMinWidthPx } from "../hooks/useEntityCardSize";
import { toggleOptionsFromEvent, type MultiSelectToggleOptions } from "../hooks/useMultiSelect";
import { faceDisplayName } from "../utils/faceDisplay";
import { FaceTile } from "./EntityCards";
import { LoadedImage } from "./LoadedImage";
import { VirtualizedEntityGrid } from "./VirtualizedEntityLayouts";

function matchRoute(faceId: number, reviewing: boolean) {
  return reviewing ? { page: "face", id: faceId } : { page: "face", id: faceId, detailTab: "similar" };
}

function MatchEvidence({ face }: { face: FaceReviewCandidate }) {
  const suggestion = face.topSuggestion;
  const value = suggestion?.confidence ?? 0;
  const percent = Math.round(value <= 1 ? value * 100 : value);
  return (
    <>
      {suggestion && (
        <span className="block font-medium text-foreground">
          Suggested for {suggestion.performerName} · {percent}% confidence
        </span>
      )}
      {face.support && (
        <span
          className="block"
          title="Cosine similarity to accepted faces compared with the closest other linked performer. Higher scores indicate a closer visual match."
        >
          {face.support.sharesMedia && "Shared media · "}
          {face.support.supportingAssets} supporting {face.support.supportingAssets === 1 ? "file" : "files"} ·{" "}
          {face.support.similarity.toFixed(2)} vs {face.support.competingSimilarity.toFixed(2)}
        </span>
      )}
      {face.matchSamples != null && face.sourceSamples != null && (
        <span className="block">
          Samples · source {face.sourceSamples} · match {face.matchSamples}
        </span>
      )}
      {face.distance != null && <span className="block">Distance {face.distance.toFixed(3)}</span>}
    </>
  );
}

/** An unlinked similar face that can be selected and linked, including one already marked as someone else. */
export function isReviewCandidate(face: FaceReviewCandidate) {
  return face.performerId == null && face.mergedIntoFaceId == null && !face.ignored;
}

export interface FaceReviewTarget {
  performerId: number;
  performerName: string;
}

export function FaceMatchesView({
  faces: faceItems,
  displayMode,
  onNavigate,
  canReadPerformers,
  reviewTarget,
  onEvidence,
  selectedIds = new Set<number>(),
  onToggle,
  reviewDisabled,
  zoomLevel,
  infinitePageSize,
  hasNextPage,
  isFetchingNextPage,
  loadMore,
}: {
  faces: FaceReviewCandidate[];
  displayMode: "grid" | "list";
  onNavigate: (r: any) => void;
  canReadPerformers: boolean;
  /** Only the review queue exposes selection and performer decisions. */
  reviewTarget?: FaceReviewTarget;
  onEvidence?: (face: FaceReviewCandidate) => void;
  selectedIds?: ReadonlySet<number>;
  onToggle?: (faceId: number, options?: MultiSelectToggleOptions) => void;
  reviewDisabled?: boolean;
  zoomLevel: number;
  infinitePageSize: boolean;
  hasNextPage?: boolean;
  isFetchingNextPage?: boolean;
  loadMore: () => void;
}) {
  const isSelectable = (face: FaceReviewCandidate) => reviewTarget != null && isReviewCandidate(face);
  // As in the other grids, once anything is selected a click on a face selects it instead of opening it.
  const selecting = reviewTarget != null && faceItems.some((face) => isSelectable(face) && selectedIds.has(face.id));
  const evidenceButton = (face: FaceReviewCandidate) =>
    onEvidence && (
      <button
        type="button"
        className="shrink-0 rounded-md px-2 py-1 text-xs font-medium text-accent hover:bg-accent/10"
        aria-label={"Check evidence for " + faceDisplayName(face)}
        onClick={(event) => {
          event.stopPropagation();
          onEvidence(face);
        }}
      >
        Check evidence
      </button>
    );
  const markedBadge = (face: FaceReviewCandidate, className: string) =>
    reviewTarget && isReviewCandidate(face) && face.rejectedForSourcePerformer ? (
      <span
        title={`You marked this face as not ${reviewTarget.performerName}. Select it and link it to link it after all.`}
        className={`inline-flex items-center gap-1 rounded-full border border-border px-2 py-0.5 text-[11px] text-secondary ${className}`}
      >
        <UserX className="h-3 w-3 shrink-0" />
        <span className="truncate">Not {reviewTarget.performerName}</span>
      </span>
    ) : null;

  if (displayMode === "list") {
    const showReview = Boolean(reviewTarget || onEvidence);
    const matchColumns = showReview
      ? "lg:grid lg:grid-cols-[minmax(0,2fr)_minmax(0,1fr)_minmax(0,1fr)_minmax(0,1fr)]"
      : "lg:grid lg:grid-cols-[minmax(0,2fr)_minmax(0,1fr)_minmax(0,1fr)]";
    return (
      <div {...resultListProps} className={listFrameClass}>
        <div className={listGridHeaderClass}>
          {/* The review toolbar owns bulk selection and excludes individual-only decisions. */}
          {reviewTarget && <span aria-hidden="true" className="w-8 shrink-0 pointer-coarse:w-11" />}
          <div className={matchColumns + " flex-1 gap-3"}>
            <span>Face</span>
            <span>Appearances</span>
            <span>Performer</span>
            {showReview && <span>Review</span>}
          </div>
        </div>
        <div className="divide-y divide-border">
          {faceItems.map((face) => {
            const title = faceDisplayName(face);
            const selectable = isSelectable(face);
            const selected = selectable && selectedIds.has(face.id);
            return (
              <div
                key={face.id}
                data-result-item
                className={`${listGridRowClass} ${listRowPadding(zoomLevel)} ${listRowStateClass(selected)} text-sm`}
              >
                {reviewTarget ? (
                  selectable ? (
                    <ListSelectionCheckbox
                      checked={selected}
                      disabled={reviewDisabled}
                      label={`Select face ${title}`}
                      onToggle={(options) => onToggle?.(face.id, options)}
                    />
                  ) : (
                    <span className="w-8 shrink-0 pointer-coarse:w-11" aria-hidden="true" />
                  )
                ) : null}
                <div className={matchColumns + " flex min-w-0 flex-1 flex-wrap items-center gap-x-3 gap-y-1"}>
                  <button
                    data-result-open
                    type="button"
                    onClick={(event) =>
                      selecting
                        ? selectable && !reviewDisabled && onToggle?.(face.id, toggleOptionsFromEvent(event))
                        : onNavigate(matchRoute(face.id, !!reviewTarget))
                    }
                    className="flex min-w-0 flex-1 basis-60 items-center gap-3 text-left"
                  >
                    <div
                      style={{
                        width: getListThumbnailHeightPx(zoomLevel),
                        height: getListThumbnailHeightPx(zoomLevel),
                      }}
                      className="shrink-0 overflow-hidden rounded-md border border-border/70 bg-surface"
                    >
                      {face.coverImageUrl ? (
                        <LoadedImage
                          src={face.coverImageUrl}
                          alt=""
                          className="h-full w-full object-cover"
                          loading="lazy"
                        />
                      ) : (
                        <div className="flex h-full w-full items-center justify-center text-muted">
                          <Fingerprint className="h-4 w-4" />
                        </div>
                      )}
                    </div>
                    <div className="min-w-0 flex-1">
                      <div className={listTitleClass} title={title}>
                        {title}
                      </div>
                      <div className="mt-0.5 wrap-anywhere text-xs text-muted">
                        <MatchEvidence face={face} />
                      </div>
                    </div>
                  </button>
                  <span className="text-xs lg:text-sm text-secondary">
                    {face.appearanceCount} {face.appearanceCount === 1 ? "appearance" : "appearances"}
                  </span>
                  <div className="min-w-0 truncate text-xs lg:text-sm">
                    {face.performerId ? (
                      canReadPerformers ? (
                        <a
                          className="text-accent hover:underline"
                          {...createNestedRouteLinkProps<HTMLAnchorElement>(
                            { page: "performer", id: face.performerId },
                            () => onNavigate({ page: "performer", id: face.performerId }),
                          )}
                        >
                          {face.performerName || "Performer #" + face.performerId}
                        </a>
                      ) : (
                        face.performerName
                      )
                    ) : (
                      <span className="hidden lg:inline">—</span>
                    )}
                  </div>
                  {showReview && (
                    <div className="flex flex-wrap gap-1">
                      {evidenceButton(face)}
                      {markedBadge(face, "max-w-40 shrink-0")}
                    </div>
                  )}
                </div>
              </div>
            );
          })}
          {infinitePageSize && hasNextPage && (
            <button
              type="button"
              className="w-full p-3 text-sm text-accent hover:bg-card-hover"
              disabled={isFetchingNextPage}
              onClick={loadMore}
            >
              {isFetchingNextPage ? "Loading faces..." : "Load more faces"}
            </button>
          )}
        </div>
      </div>
    );
  }

  return (
    <VirtualizedEntityGrid
      items={faceItems}
      getItemKey={(candidate) => candidate.id}
      minCardWidth={`${getEntityCardMinWidthPx("faces", zoomLevel)}px`}
      virtualMinColumnWidth={getEntityCardMinWidthPx("faces", zoomLevel)}
      estimateRowHeight={360}
      gap={16}
      gapClassName="gap-4"
      infinitePageSize={infinitePageSize}
      hasNextPage={hasNextPage}
      isFetchingNextPage={isFetchingNextPage}
      loadMore={loadMore}
      renderItem={(candidate) => {
        const selectable = isSelectable(candidate);
        return (
          <SimilarFaceTile
            face={candidate}
            reviewing={!!reviewTarget}
            onNavigate={onNavigate}
            canReadPerformers={canReadPerformers}
            selected={selectable ? selectedIds.has(candidate.id) : undefined}
            selecting={selecting}
            onSelect={selectable ? (options) => onToggle?.(candidate.id, options) : undefined}
          >
            {evidenceButton(candidate)}
            {markedBadge(candidate, "mt-2 max-w-full")}
          </SimilarFaceTile>
        );
      }}
    />
  );
}

function SimilarFaceTile({
  reviewing,
  face,
  onNavigate,
  canReadPerformers,
  selected,
  selecting,
  onSelect,
  children,
}: {
  reviewing: boolean;
  face: FaceReviewCandidate;
  onNavigate: (r: any) => void;
  canReadPerformers: boolean;
  selected?: boolean;
  selecting?: boolean;
  onSelect?: (options?: MultiSelectToggleOptions) => void;
  children?: React.ReactNode;
}) {
  return (
    <FaceTile
      face={face}
      detailTab={reviewing ? undefined : "similar"}
      selected={selected}
      selecting={selecting}
      onSelect={onSelect}
      selectionLabel={faceDisplayName(face)}
      // While selecting, a card selects instead of opening, and a face that cannot be selected does nothing, as in
      // the other grids, so a stray click does not leave the page and drop the selection.
      onClick={(options) => (selecting ? onSelect?.(options) : onNavigate(matchRoute(face.id, reviewing)))}
    >
      <div className="space-y-1 text-xs text-secondary">
        <MatchEvidence face={face} />
        {face.performerId ? (
          <button
            type="button"
            onClick={() => !selecting && canReadPerformers && onNavigate({ page: "performer", id: face.performerId })}
            className={`mt-2 text-left text-xs ${canReadPerformers ? "text-accent hover:underline" : "text-secondary"}`}
          >
            {face.performerName || `Performer #${face.performerId}`}
          </button>
        ) : null}
        {children}
      </div>
    </FaceTile>
  );
}
