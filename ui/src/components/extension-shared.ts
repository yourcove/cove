/**
 * Shared Component Barrel for Extensions
 *
 * This module is exposed to extensions via @cove/runtime/components.
 * Extensions import shared components from here instead of reimplementing them.
 * All components use the host's CSS variables and theme context.
 *
 * @module @cove/runtime/components
 */

// ─── Utilities ────────────────────────────────────────────────────────────
export { navigateToUrl } from "../router/location";
export {
  TagBadge,
  formatDuration,
  formatFileSize,
  formatDate,
  getResolutionLabel,
  CustomFieldsDisplay,
  CustomFieldsEditor,
} from "./shared";

// ─── Rating ───────────────────────────────────────────────────────────────
export {
  InteractiveRating,
  RatingBadge,
  RatingBanner,
  RatingField,
  getRatingBannerColor,
  convertToRatingFormat,
  convertFromRatingFormat,
  formatDisplayRating,
  getRatingMax,
  getRatingStep,
  getRatingInputLabel,
  normalizeRatingOptions,
  defaultRatingSystemOptions,
} from "./Rating";

// ─── Dialogs / Modals ────────────────────────────────────────────────────
export { ConfirmDialog } from "./ConfirmDialog";
export { NarrativeText, useMarkdownRenderingEnabled } from "./NarrativeText";
export type { NarrativeTextProps } from "./NarrativeText";
export { EditModal, Field, TextInput, TextArea, NumberInput, SelectInput, SaveButton } from "./EditModal";
export { ImageInput } from "./ImageInput";
export { openTutorialStoryboard } from "./tutorialStoryboardEvents";
export { registerManualContext, useManualContext } from "./ManualContext";
export type { TutorialOpenRequest } from "./ManualContext";

// ─── Entity Cards & Popovers ─────────────────────────────────────────────
export {
  PopoverButton,
  VideoCardPopovers,
  PerformerTile,
  VideoCard,
  VideoTile,
  ImageTile,
  AudioTile,
  TagTile,
} from "./EntityCards";
export { EntityReferenceSelector, EntityReferenceMultiSelector, EntityReferenceValue } from "./EntityReferenceSelector";
export type { EntityReferenceOption, EntityReferenceType } from "./EntityReferenceSelector";

// ─── Players / Viewers ────────────────────────────────────────────────────
export { VideoPlayer } from "./VideoPlayer";
export type { VideoPlayerPlaybackControls, VideoPlayerSeek } from "./VideoPlayer";
export { VIDEO_ENGINE_TARGET } from "./VideoEngine";
export type {
  VideoEngineCapabilities,
  VideoEngineComponent,
  VideoEngineElement,
  VideoEngineProps,
  VideoStreamKind,
} from "./VideoEngine";
export { AudioPlayer } from "./AudioPlayer";
export { APP_FLOATING_UI_SLOT } from "./AppFloatingUI";
export { MEDIA_PLAYER_ACTIONS_SLOT, MEDIA_PLAYER_OVERLAY_SLOT } from "./MediaPlayerExtension";
export type {
  MediaPlayerContentRect,
  MediaPlayerExtensionContext,
  MediaPlayerInteractionModeOptions,
  MediaPlayerSurface,
} from "./MediaPlayerExtension";
export { Lightbox } from "./Lightbox";
export type { LightboxImage } from "./Lightbox";

// ─── Detail Page Building Blocks ──────────────────────────────────────────
export { MediaDetailLayout } from "./MediaDetailLayout/MediaDetailLayout";
export type { MediaDetailLayoutProps, MediaDetailTab, MediaDetailSectionProps } from "./MediaDetailLayout/types";
export { DetailListPagination, DetailListToolbar } from "./DetailListToolbar";
export type { DetailListPaginationProps } from "./DetailListToolbar";
export { ListPage } from "./ListPage";
export type { DisplayMode, ListPageProps } from "./ListPage";
// Cove's canonical multi-mode results renderer (grid / list / wall / feed / vertical) for a given entity type —
// lets extensions render entity lists exactly like the native pages instead of reimplementing each layout.
export { RelatedEntityListView, getRelatedEntityDisplayModes } from "./RelatedEntityListView";

// ─── List & Card Building Blocks ─────────────────────────────────────────
// The pieces Cove's own list pages are made of, so an extension page can look and behave like a
// native one: the tile frame every card shares, the segment card, the responsive card grid that
// follows ListPage's card-size slider, the overlay/toggle a card needs to be a link and selectable,
// and the segment list's criteria, sort options and display helpers.
export { EntityTileFrame, SegmentTile, CoverImage } from "./EntityCards";
export { EntityCardGrid } from "./EntityCardGrid";
export { VirtualizedEntityGrid } from "./VirtualizedEntityLayouts";
export { CardSelectionToggle, RouteCardLinkOverlay } from "./RouteCardLinkOverlay";
export { SegmentPreviewMedia } from "./SegmentPreviewMedia";
export { useListPageCardSizeContext, useListPageCardMinWidthPx } from "./ListPageCardSizeContext";
export {
  clampEntityCardSizeLevel,
  getEntityCardMaxLevel,
  getEntityCardMinWidthPx,
  useEntityCardSize,
} from "../hooks/useEntityCardSize";
export { RAW_SEGMENT_SORT_OPTIONS } from "./segmentSortOptions";
export { SEGMENT_CRITERIA, createSegmentCriteria } from "../pages/segments/segmentCriteriaDefinitions";
export {
  Pill,
  formatSegmentCardEyebrow,
  formatSegmentDuration,
  formatSegmentRange,
  formatSegmentTime,
} from "../pages/segments/segmentDisplayUtils";
export { useSegmentListDensity } from "../pages/segments/segmentListDensity";
export type { SegmentListDensity } from "../pages/segments/segmentListDensity";
export { RawSegmentListHeader, RawSegmentListRow } from "../pages/segments/RawSegmentResults";
export type { RawSegmentItem } from "../pages/segments/types";
// The segment list request as the Segments page sends it: read the object filter the segment criteria
// produce, then build the `POST /api/segments/find` body (or the SegmentFilter an extension hands to
// ISegmentRepository.FindAsync) from it.
export { createDefaultRawSegmentFilter, readRawSegmentListFilter } from "../pages/segments/rawSegmentFilter";
export { buildSegmentFilteredQuery } from "../pages/segments/useRawSegmentsQuery";
// Criterion modifiers travel as camelCase enum names; an extension posting a filter it built from the
// dialog passes the body through this first, as every Cove list client does.
export { normalizeCriterionPayload } from "../api/client";
export {
  readMultiIdCriterionDepth,
  readMultiIdCriterionIds,
  readVideoSelectionCriterion,
} from "../pages/segments/segmentCriteriaDefinitions";
export type { SegmentFilterCriteria, SegmentFilteredQueryRequest, SegmentAggregate } from "../api/types";
export { FilterDialog } from "./FilterDialog";
export { FilterButton } from "./FilterButton";
export { AUDIO_CRITERIA, PERFORMER_CRITERIA, TAG_CRITERIA, VIDEO_CRITERIA } from "./filterCriteriaCatalogs";
export type { CriterionDefinition, FilterDialogCustomSection } from "./filterCriteriaTypes";
export { BulkEditDialog, VIDEO_BULK_FIELDS, PERFORMER_BULK_FIELDS } from "./BulkEditDialog";
// The complete set of bulk actions for a video multi-selection (download / edit / identify / merge / play /
// extension-contributed / delete), dialogs included. Extension list pages render this so their selection bar is
// the SAME one the native videos page shows, and stays in step as actions are added.
export { VideoSelectionActions } from "./VideoSelectionActions";
export type { VideoSelectionActionsProps } from "./VideoSelectionActions";
export { ImageSelectionActions } from "./ImageSelectionActions";
export type { ImageSelectionActionsProps } from "./ImageSelectionActions";

// Just the extension-contributed actions, without the native delete/download around them. A
// page whose entities have their own ownership or lineage rules renders this instead of the
// full bar, so a contributed action like Run AI is the SAME one the native pages show without
// also importing native mutations that would bypass those rules.
export { ExtensionSelectionActions } from "./ExtensionSelectionActions";
export type { ExtensionSelectionActionsProps } from "./ExtensionSelectionActions";
export { ExtensionEntityActions } from "./ExtensionEntityActions";
export type { ExtensionEntityActionsProps } from "./ExtensionEntityActions";
export { getDefaultFilter } from "./SavedFilterMenu";
export { Pager } from "./Pager";
// Scroll-triggered "load more" sentinel. ListPage deliberately renders no sentinel of its own in the display
// modes where the CONTENT is expected to own infinite loading (grid/wall/feed/vertical), so an extension that
// renders its own results layout needs this for infinite page size to work at all.
export { InfiniteScrollSentinel } from "./InfiniteScrollSentinel";
export { usePaginatedInfiniteQuery } from "../hooks/usePaginatedInfiniteQuery";
export { VIDEO_SORT_OPTIONS } from "./videoSortOptions";
export { AUDIO_SORT_OPTIONS } from "./audioSortOptions";
export { TAG_SORT_OPTIONS } from "./tagSortOptions";
export { GroupItemFeed } from "./GroupItemFeed";
export type { GroupItemFeedProps } from "./GroupItemFeed";

// ─── Hooks ────────────────────────────────────────────────────────────────
export { useMultiSelect, toggleOptionsFromEvent, withOrderedToggle } from "../hooks/useMultiSelect";
export type {
  MultiSelectToggleOptions,
  MultiSelectToggleHandler,
  BoundMultiSelectToggleHandler,
} from "../hooks/useMultiSelect";
export { useKeySequence } from "../hooks/useKeySequence";
export {
  useExtensionKeyboardBindings,
  useRegisterExtensionKeyboardActions,
  useRegisterKeyboardActionHandler,
} from "../hooks/useRegisterKeyboardActionHandler";
export type { ExtensionKeyboardActionRegistration } from "../hooks/useRegisterKeyboardActionHandler";
export type { KeyboardActionInvocation } from "../keyboard/KeyboardShortcutProvider";
export { useListUrlState } from "../hooks/useListUrlState";
// Extension pages sit in a DocumentTitleScope named after their label, so a title set here reads
// "<title> | <page label> | <app>".
export { useDocumentTitle } from "../hooks/useDocumentTitle";

// ─── App Config (extensions run in the same React tree) ───────────────────
export { useAppConfig } from "../state/AppConfigContext";

// ─── Video queue ──────────────────────────────────────────────────────────
// The queue behind the video page's queue panel, previous/next controls and [ and ] keys. Extensions get
// a facade with only the members Cove keeps stable, not the provider's own context value.
export { useExtensionVideoQueue as useVideoQueue } from "../state/extensionVideoQueue";
export type {
  VideoQueueHandle,
  VideoQueueItem,
  VideoQueueOptions,
  VideoQueueSummary,
} from "../state/extensionVideoQueue";

// ─── Types ────────────────────────────────────────────────────────────────
export type { FindFilter } from "../api/types";
// The entity.media boundary native cards and heroes render through, so extension surfaces that show an entity's
// primary media also get contributed replacements such as animated tag previews, with the host's fallback.
export { ENTITY_MEDIA_TARGET, EntityMedia } from "./EntityMedia";
export { getActiveMedia, useActiveMedia } from "./ActiveMedia";
export type { ActiveMediaContext } from "./ActiveMedia";
export type { EntityMediaFit, EntityMediaRenderProps, EntityMediaSurface } from "./EntityMedia";

export { SortableList } from "./SortableList";
export type { DragHandleProps } from "./SortableList";

export { EntityDetailTabs } from "./EntityDetailTabs";
export type { EntityDetailTab } from "./EntityDetailTabs";

// ─── Custom field filtering ───────────────────────────────────────────────
// The "Custom Fields" filter-dialog section the native list pages generate for an entity type. Pass the result as
// `customSections` to a FilterDialog an extension renders itself; DetailListToolbar builds it internally from
// `customFieldEntityType`.
export { useCustomFieldFilterSection } from "./CustomFieldFilterSection";
export type { CustomFieldEntityType } from "../api/types";
