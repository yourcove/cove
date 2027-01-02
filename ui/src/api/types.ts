import type { VrDescriptor } from "../vr/immersiveVideo";

export type { VrDescriptor };

// ===== Entity Types =====

export interface Video {
  id: number;
  /** Open file health issues recorded for the video. */
  openHealthIssueCount?: number;
  title?: string;
  code?: string;
  details?: string;
  captions?: string;
  director?: string;
  date?: string;
  /** When the video was shot, as a partial date; `date` is when it was released. */
  productionDate?: string;
  organized: boolean;
  isVr?: boolean;
  /** VR layout for immersive playback; null when the video is not VR. */
  vr?: VrDescriptor | null;
  studioId?: number;
  studioName?: string;
  urls: string[];
  tags: Tag[];
  /**
   * On list entries, the item's tag ids; `tags` is then empty and names come from the tag lookup
   * (see useEntityTags). Absent on detail responses, which carry full `tags`.
   */
  tagIds?: number[];
  performers: PerformerSummary[];
  files: VideoFile[];
  primaryFileId?: number | null;
  groups: GroupSummary[];
  galleries: GallerySummary[];
  remoteIds: VideoRemoteId[];
  customFields?: Record<string, unknown>;
  createdAt: string;
  updatedAt: string;
  contextTagApplications?: TagApplication[];
  fieldProvenance?: FieldProvenance[];
  /** The single-value fields that hold what a person entered; a source replaces them only when chosen. */
  handEditedFields?: string[];
  importWarnings?: string[];
  parentVideoId?: number | null;
  parentVideoTitle?: string | null;
  clipStartSec?: number | null;
  clipEndSec?: number | null;
  imagePath?: string | null;
}

export type GlobalSearchEntityType =
  | "video"
  | "performer"
  | "studio"
  | "tag"
  | "gallery"
  | "image"
  | "group"
  | "audio"
  | "text";

export interface GlobalSearchItem {
  id: number;
  title: string;
  subtitle?: string | null;
}

export interface GlobalSearchGroup {
  type: GlobalSearchEntityType;
  items: GlobalSearchItem[];
}

export interface GlobalSearchResponse {
  groups: GlobalSearchGroup[];
  failedTypes: GlobalSearchEntityType[];
}

export interface VideoListEntry {
  kind: "video" | "compilation";
  id: number;
  video?: Video;
  group?: Group;
}

export interface VideoRemoteId {
  endpoint: string;
  remoteId: string;
}

export interface VideoCreate {
  title?: string;
  code?: string;
  details?: string;
  captions?: string;
  director?: string;
  date?: string;
  productionDate?: string;
  rating?: number;
  organized?: boolean;
  isVr?: boolean;
  studioId?: number;
  urls?: string[];
  tagIds?: number[];
  performerIds?: number[];
  galleryIds?: number[];
  groups?: VideoGroupInput[];
  remoteIds?: VideoRemoteId[];
  customFields?: Record<string, unknown>;
  parentVideoId?: number | null;
  clipStartSec?: number | null;
  clipEndSec?: number | null;
  /** Fields here that the person did not enter, such as a parsed title; they do not count as hand-edited. */
  generatedFields?: string[];
}

export interface FileBackedCreate {
  filePath: string;
}

export interface VideoUpdate extends Partial<VideoCreate> {
  /** Explicit VR layout. Omit to leave it alone; list "vr" in clearFields to go back to detection. */
  vr?: VrDescriptor | null;
  clearFields?: string[];
}

export interface Performer {
  id: number;
  /** Set on the reply to an import: what it could not do in full. */
  importWarnings?: string[];
  name: string;
  imagePath?: string;
  disambiguation?: string;
  gender?: string;
  birthdate?: string;
  deathDate?: string;
  country?: string;
  ethnicity?: string;
  eyeColor?: string;
  hairColor?: string;
  heightCm?: number;
  weight?: number;
  measurements?: string;
  fakeTits?: string;
  penisLength?: number;
  circumcised?: string;
  careerStart?: string;
  careerEnd?: string;
  tattoos?: string;
  piercings?: string;
  favorite: boolean;
  details?: string;
  urls: string[];
  aliases: string[];
  tags: Tag[];
  remoteIds: PerformerRemoteId[];
  videoCount: number;
  imageCount: number;
  galleryCount: number;
  groupCount: number;
  audioCount: number;
  textCount: number;
  faceCount?: number;
  likeCount?: number;
  customFields?: Record<string, unknown>;
  createdAt: string;
  updatedAt: string;
  fieldProvenance?: FieldProvenance[];
}

export interface PerformerCountryOption {
  value: string;
  code?: string | null;
  name: string;
  performerCount: number;
  isCustom: boolean;
}

export interface PerformerRemoteId {
  endpoint: string;
  remoteId: string;
}

export interface PerformerSummary {
  id: number;
  name: string;
  disambiguation?: string;
  gender?: string;
  birthdate?: string;
  deathDate?: string;
  country?: string;
  favorite: boolean;
  imagePath?: string;
  videoCount?: number;
  imageCount?: number;
  galleryCount?: number;
  audioCount?: number;
  textCount?: number;
}

/** One of a performer's videos with at least one other visible performer, with its whole visible cast. */
export interface PerformerPairingVideo {
  id: number;
  title?: string | null;
  /** A partial date: "yyyy", "yyyy-MM" or "yyyy-MM-dd". */
  date?: string | null;
  studioId?: number | null;
  studioName?: string | null;
  /** Seconds; 0 when the video has no files. */
  duration: number;
  /** The primary file's frame; 0 when the video has no files. */
  width: number;
  height: number;
  updatedAt: string;
  /** The visible cast, the performer included, in ascending id order. */
  performerIds: number[];
}

/** GET /performers/{id}/pairings: the rows the Appears With tab derives its counts from. */
export interface PerformerPairings {
  performerId: number;
  /** Every video the performer is in, with or without co-stars. */
  videoCount: number;
  /** Dated videos without a co-star, per year. */
  soloVideoYears: Record<string, number>;
  /** Newest first, undated last. */
  videos: PerformerPairingVideo[];
  coStars: PerformerPairingCoStar[];
}

/** A co-star as the Appears With tab needs it. */
export interface PerformerPairingCoStar {
  id: number;
  name: string;
  disambiguation?: string | null;
  gender?: string | null;
  favorite: boolean;
  imagePath?: string | null;
  /** Every video they are in; only given for co-stars with two or more videos together. */
  videoCount?: number | null;
}

export interface PerformerCreate {
  name: string;
  disambiguation?: string;
  gender?: string;
  birthdate?: string;
  deathDate?: string;
  ethnicity?: string;
  country?: string;
  eyeColor?: string;
  hairColor?: string;
  heightCm?: number;
  weight?: number;
  measurements?: string;
  fakeTits?: string;
  penisLength?: number;
  circumcised?: string;
  careerStart?: string;
  careerEnd?: string;
  tattoos?: string;
  piercings?: string;
  favorite?: boolean;
  rating?: number;
  details?: string;
  urls?: string[];
  aliases?: string[];
  tagIds?: number[];
  remoteIds?: PerformerRemoteId[];
  customFields?: Record<string, unknown>;
}

export interface PerformerUpdate extends Partial<PerformerCreate> {
  clearFields?: string[];
}

export interface PerformerScrapeRequest {
  inputKind?: "url" | "name";
  scraperId?: string;
  url?: string;
  name?: string;
  createMissingTags?: boolean;
}

export interface ScrapedPerformer {
  sourceScraperId?: string;
  name?: string;
  disambiguation?: string;
  gender?: string;
  birthdate?: string;
  country?: string;
  ethnicity?: string;
  eyeColor?: string;
  hairColor?: string;
  heightCm?: number;
  weight?: number;
  measurements?: string;
  tattoos?: string;
  piercings?: string;
  details?: string;
  imageUrl?: string;
  urls: string[];
  aliases: string[];
  tagNames: string[];
}

export interface PerformerScrapePreview {
  scraped: ScrapedPerformer;
  inputKind: "url" | "name";
  sourceValue?: string;
}

/** A tag as the tag lookup lists it: what cards and chips render for a list entry's tag ids. */
export interface TagLookupEntry {
  id: number;
  name: string;
  description?: string | null;
  color?: string | null;
  tagGroupId?: number | null;
  tagGroupName?: string | null;
  tagGroupColor?: string | null;
  tagGroupSortOrder?: number | null;
  sortName?: string | null;
  favorite: boolean;
  hasImage: boolean;
}

export interface Tag {
  id: number;
  name: string;
  description?: string;
  imagePath?: string;
  hasImage?: boolean;
  favorite: boolean;
  organized: boolean;
  showAsSegment?: boolean | null;
  segmentColorOverride?: string | null;
  segmentLaneOverride?: number | null;
  color?: string | null;
  tagGroupId?: number | null;
  tagGroupName?: string | null;
  tagGroupColor?: string | null;
  tagGroupSortOrder?: number | null;
  sortName?: string | null;
  minOccurrenceSec?: number | null;
  minOccurrencePercent?: number | null;
  isDerived?: boolean;
  canRemove?: boolean;
  canReportIncorrect?: boolean;
  effectiveDurationSec?: number | null;
  effectiveDurationPercent?: number | null;
  aliases: string[];
  videoCount?: number;
  segmentCount?: number;
  imageCount?: number;
  galleryCount?: number;
  groupCount?: number;
  performerCount?: number;
  studioCount?: number;
  audioCount?: number;
  textCount?: number;
  provenance?: TagProvenance[];
}

export interface TagRemoteId {
  endpoint: string;
  remoteId: string;
}

export interface TagProvenance {
  sourceKey: string;
  sourceRunId?: string;
  modelKey?: string;
  confidence?: number;
  appliedAt: string;
  contextType?: string;
  contextId?: number;
  totalDurationSec?: number;
  hostDurationSec?: number;
}

export interface FieldProvenance {
  fieldKey: string;
  sourceKey: string;
  sourceRunId?: string;
  modelKey?: string;
  value?: unknown;
  confidence?: number;
  createdAt: string;
}

export interface TagGroup {
  id: number;
  name: string;
  description?: string | null;
  color?: string | null;
  sortOrder: number;
  tagCount: number;
  createdAt: string;
  updatedAt: string;
}

export interface TagGroupCreate {
  name: string;
  description?: string | null;
  color?: string | null;
  sortOrder?: number | null;
}

export interface TagGroupUpdate extends Partial<TagGroupCreate> {}

export interface TagApplication {
  id: number;
  hostType: string;
  hostId: number;
  contextType?: string | null;
  contextId?: number | null;
  tag: Tag;
  sourceKey: string;
  sourceRunId?: string | null;
  modelKey?: string | null;
  confidence?: number | null;
  totalDurationSec?: number | null;
  hostDurationSec?: number | null;
  appliedAt: string;
}

export interface TagApplicationCreate {
  hostType: string;
  hostId: number;
  tagId: number;
  sourceKey?: string;
  contextType?: string | null;
  contextId?: number | null;
  sourceRunId?: string | null;
  modelKey?: string | null;
  confidence?: number | null;
  totalDurationSec?: number | null;
  hostDurationSec?: number | null;
}

export interface TagDetail extends Tag {
  parents: Tag[];
  children: Tag[];
  videoCount: number;
  performerCount: number;
  imageCount: number;
  galleryCount: number;
  studioCount: number;
  groupCount: number;
  audioCount: number;
  textCount: number;
  segmentCount: number;
  remoteIds: TagRemoteId[];
  customFields?: Record<string, unknown>;
  createdAt: string;
  updatedAt: string;
  fieldProvenance?: FieldProvenance[];
  importWarnings?: string[];
}

export interface TagGraphNode {
  id: number;
  name: string;
  favorite: boolean;
  description?: string;
  imagePath?: string;
  tagGroupId?: number;
  tagGroupName?: string;
  tagGroupColor?: string;
  parentIds: number[];
  childIds: number[];
  totalUsageCount: number;
  videoCount: number;
  segmentCount: number;
  imageCount: number;
  galleryCount: number;
  groupCount: number;
  performerCount: number;
  studioCount: number;
}

export interface TagGraphLink {
  sourceId: number;
  targetId: number;
}

export interface TagGraphResponse {
  items: TagGraphNode[];
  links: TagGraphLink[];
  totalCount: number;
}

export interface TagCreate {
  name: string;
  sortName?: string;
  description?: string;
  favorite?: boolean;
  organized?: boolean;
  color?: string | null;
  tagGroupId?: number | null;
  minOccurrenceSec?: number | null;
  minOccurrencePercent?: number | null;
  showAsSegment?: boolean | null;
  segmentColorOverride?: string | null;
  segmentLaneOverride?: number | null;
  aliases?: string[];
  parentIds?: number[];
  childIds?: number[];
  remoteIds?: TagRemoteId[];
  customFields?: Record<string, unknown>;
}

export interface TagUpdate extends Partial<TagCreate> {
  clearFields?: string[];
}

export interface Studio {
  id: number;
  /** Set on the reply to an import: what it could not do in full. */
  importWarnings?: string[];
  name: string;
  imagePath?: string;
  parentId?: number;
  parentName?: string;
  favorite: boolean;
  details?: string;
  organized: boolean;
  urls: string[];
  aliases: string[];
  tags: Tag[];
  remoteIds: StudioRemoteId[];
  videoCount: number;
  imageCount: number;
  galleryCount: number;
  groupCount: number;
  performerCount: number;
  childStudioCount: number;
  audioCount: number;
  textCount: number;
  customFields?: Record<string, unknown>;
  createdAt: string;
  updatedAt: string;
  fieldProvenance?: FieldProvenance[];
}

export interface StudioRemoteId {
  endpoint: string;
  remoteId: string;
}

export interface StudioCreate {
  name: string;
  parentId?: number;
  rating?: number;
  favorite?: boolean;
  details?: string;
  organized?: boolean;
  urls?: string[];
  aliases?: string[];
  tagIds?: number[];
  remoteIds?: StudioRemoteId[];
  customFields?: Record<string, unknown>;
}

export interface StudioUpdate extends Partial<StudioCreate> {
  clearFields?: string[];
}

export interface Gallery {
  id: number;
  title?: string;
  code?: string;
  date?: string;
  details?: string;
  photographer?: string;
  organized: boolean;
  coverPath?: string;
  coverImageId?: number;
  studioId?: number;
  studioName?: string;
  urls: string[];
  tags: Tag[];
  performers: PerformerSummary[];
  imageCount: number;
  videoCount: number;
  videoIds: number[];
  folderPath?: string;
  files: GalleryFileInfo[];
  customFields?: Record<string, unknown>;
  createdAt: string;
  updatedAt: string;
  fieldProvenance?: FieldProvenance[];
  // Filename/folder-name fallback for display when title is null (scan no longer stores the filename
  // as the title). Prefers a zip-gallery file basename, else the folder name.
  displayName?: string;
}

export interface GalleryFileInfo {
  id: number;
  path: string;
  size: number;
  modTime: string;
  fingerprints: { type: string; value: string }[];
}

export interface GalleryChapter {
  id: number;
  title: string;
  imageIndex: number;
  galleryId: number;
  createdAt: string;
  updatedAt: string;
}

export interface GalleryChapterCreate {
  title: string;
  imageIndex: number;
}

export interface GalleryChapterUpdate {
  title?: string;
  imageIndex?: number;
}

export interface GalleryCreate {
  title?: string;
  code?: string;
  date?: string;
  details?: string;
  photographer?: string;
  rating?: number;
  organized?: boolean;
  studioId?: number;
  urls?: string[];
  tagIds?: number[];
  performerIds?: number[];
  videoIds?: number[];
  customFields?: Record<string, unknown>;
}

export interface GalleryUpdate extends Partial<GalleryCreate> {
  clearFields?: string[];
}

export interface ImageFile {
  id: number;
  path: string;
  basename: string;
  format: string;
  width: number;
  height: number;
  size: number;
}

export interface Image {
  id: number;
  title?: string;
  code?: string;
  details?: string;
  photographer?: string;
  organized: boolean;
  studioId?: number;
  studioName?: string;
  date?: string;
  urls: string[];
  tags: Tag[];
  /**
   * On list entries, the item's tag ids; `tags` is then empty and names come from the tag lookup
   * (see useEntityTags). Absent on detail responses, which carry full `tags`.
   */
  tagIds?: number[];
  performers: PerformerSummary[];
  galleryCount: number;
  galleryIds: number[];
  galleries: GallerySummary[];
  groups?: GroupSummary[];
  files: ImageFile[];
  customFields?: Record<string, unknown>;
  createdAt: string;
  updatedAt: string;
  contextTagApplications?: TagApplication[];
  fieldProvenance?: FieldProvenance[];
}

export interface VisualSimilarVideo {
  video: Video;
  distance: number;
  sectionIndex: number;
  startSec?: number;
  endSec?: number;
}

export interface AudioSimilarVideo {
  video: Video;
  distance: number;
  sectionIndex: number;
  startSec?: number;
  endSec?: number;
}

export interface VisualSimilarImage {
  image: Image;
  distance: number;
}
export interface ImageCreate {
  title?: string;
  code?: string;
  details?: string;
  photographer?: string;
  rating?: number;
  organized?: boolean;
  studioId?: number;
  date?: string;
  urls?: string[];
  tagIds?: number[];
  performerIds?: number[];
  galleryIds?: number[];
  customFields?: Record<string, unknown>;
  groupIds?: VideoGroupInput[];
}

export interface ImageUpdate {
  title?: string;
  code?: string;
  details?: string;
  photographer?: string;
  rating?: number;
  organized?: boolean;
  studioId?: number;
  date?: string;
  urls?: string[];
  tagIds?: number[];
  performerIds?: number[];
  galleryIds?: number[];
  customFields?: Record<string, unknown>;
  groupIds?: VideoGroupInput[];
  clearFields?: string[];
}

export interface AudioFile {
  id: number;
  path: string;
  basename: string;
  format: string;
  duration: number;
  audioCodec: string;
  bitRate: number;
  sampleRate?: number | null;
  channels?: number | null;
  size: number;
  hasVideoTrack: boolean;
}

export interface AudioTrackInfo {
  id: number;
  orderIndex: number;
  title?: string;
  startSec: number;
  endSec?: number | null;
}

export interface Audio {
  id: number;
  title?: string;
  code?: string;
  details?: string;
  organized: boolean;
  studioId?: number;
  studioName?: string;
  date?: string;
  imagePath?: string | null;
  urls: string[];
  tags: Tag[];
  /**
   * On list entries, the item's tag ids; `tags` is then empty and names come from the tag lookup
   * (see useEntityTags). Absent on detail responses, which carry full `tags`.
   */
  tagIds?: number[];
  performers: PerformerSummary[];
  tracks: AudioTrackInfo[];
  files: AudioFile[];
  groups: GroupSummary[];
  customFields?: Record<string, unknown>;
  createdAt: string;
  updatedAt: string;
  fileCount: number;
  maxDuration: number;
  hasVideoFiles: boolean;
  contextTagApplications?: TagApplication[];
  fieldProvenance?: FieldProvenance[];
}

export interface AudioCreate {
  title?: string;
  code?: string;
  details?: string;
  organized?: boolean;
  studioId?: number;
  date?: string;
  urls?: string[];
  tagIds?: number[];
  performerIds?: number[];
  customFields?: Record<string, unknown>;
  groupIds?: VideoGroupInput[];
}

export interface AudioUpdate {
  title?: string;
  code?: string;
  details?: string;
  organized?: boolean;
  studioId?: number;
  date?: string;
  urls?: string[];
  tagIds?: number[];
  performerIds?: number[];
  customFields?: Record<string, unknown>;
  groupIds?: VideoGroupInput[];
  clearFields?: string[];
}

export interface TextFile {
  id: number;
  path: string;
  basename: string;
  format: string;
  pageCount?: number | null;
  wordCount?: number | null;
  excerptText?: string | null;
  size: number;
}

export interface TextDocument {
  id: number;
  title?: string;
  code?: string;
  details?: string;
  organized: boolean;
  studioId?: number;
  studioName?: string;
  date?: string;
  imagePath?: string | null;
  urls: string[];
  tags: Tag[];
  /**
   * On list entries, the item's tag ids; `tags` is then empty and names come from the tag lookup
   * (see useEntityTags). Absent on detail responses, which carry full `tags`.
   */
  tagIds?: number[];
  performers: PerformerSummary[];
  files: TextFile[];
  groups: GroupSummary[];
  customFields?: Record<string, unknown>;
  createdAt: string;
  updatedAt: string;
  fileCount: number;
  maxWordCount?: number | null;
  maxPageCount?: number | null;
  contextTagApplications?: TagApplication[];
  fieldProvenance?: FieldProvenance[];
}

export interface TextCreate {
  title?: string;
  code?: string;
  details?: string;
  organized?: boolean;
  studioId?: number;
  date?: string;
  urls?: string[];
  tagIds?: number[];
  performerIds?: number[];
  customFields?: Record<string, unknown>;
  groupIds?: VideoGroupInput[];
}

export interface TextUpdate {
  title?: string;
  code?: string;
  details?: string;
  organized?: boolean;
  studioId?: number;
  date?: string;
  urls?: string[];
  tagIds?: number[];
  performerIds?: number[];
  customFields?: Record<string, unknown>;
  groupIds?: VideoGroupInput[];
  clearFields?: string[];
}

export interface TextContent {
  format: string;
  renderMode: "text" | "markdown" | "html";
  content: string;
}

export interface DeleteEntityOptions {
  deleteFile?: boolean;
  deleteGenerated?: boolean;
}

export interface BulkDeletionJobStart {
  jobId: string;
  itemCount: number;
}

export type DuplicateSearchStatus = "pending" | "running" | "completed" | "failed" | "cancelled" | "interrupted";
export type DuplicateMatchType = "fingerprint" | "phash" | "title" | "remoteId" | "files";
export type DuplicateGroupStatus = "unresolved" | "queued" | "processing" | "resolved" | "ignored" | "failed";
export type DuplicateGroupFilter = "unresolved" | "queued" | "resolved" | "ignored" | "failed" | "all";
export type DuplicateGroupSort = "position" | "reclaimable" | "largest" | "members" | "recent";
export type DuplicateResolutionAction = "remove" | "merge";
/** What a merging resolution does with the copies' files; the names match a video merge's file handling. */
export type DuplicateFileHandling = "attach" | "remove";

export type DuplicateKeeperRuleType =
  | "resolution"
  | "bitrate"
  | "framerate"
  | "duration"
  | "size-largest"
  | "size-smallest"
  | "codec"
  | "metadata"
  | "engagement"
  | "organized"
  | "date-oldest"
  | "date-newest"
  | "path";

export interface DuplicateKeeperRule {
  type: DuplicateKeeperRuleType;
  values?: string[];
}

export interface DuplicateSearchRequest {
  matchType: DuplicateMatchType;
  distance?: number;
  durationDiff?: number | null;
  includePaths?: string[];
  excludePaths?: string[];
  minimumDuration?: number;
  keeperRules?: DuplicateKeeperRule[];
}

export interface DuplicateSearchStart {
  searchId: string;
  jobId: string;
  candidateCount: number;
}

export interface DuplicateGroupCounts {
  unresolved: number;
  queued: number;
  resolved: number;
  ignored: number;
  failed: number;
}

export interface DuplicateSearchInfo {
  id: string;
  jobId?: string | null;
  matchType: DuplicateMatchType;
  distance: number;
  durationDiff: number;
  includePaths: string[];
  excludePaths: string[];
  minimumDuration: number;
  keeperRules: DuplicateKeeperRule[];
  status: DuplicateSearchStatus;
  error?: string | null;
  candidateCount: number;
  groupCount: number;
  videoCount: number;
  counts: DuplicateGroupCounts;
  reclaimableBytes: number;
  removableVideoCount: number;
  removedBytes: number;
  removedVideoCount: number;
  /** The part of `removedVideoCount` that was merged into a kept video with its files attached. */
  attachedVideoCount?: number;
  resolutionJobId?: string | null;
  createdAt: string;
  startedAt?: string | null;
  completedAt?: string | null;
  expiresAt: string;
}

export interface DuplicateSearchListItem {
  id: string;
  matchType: DuplicateMatchType;
  distance: number;
  status: DuplicateSearchStatus;
  groupCount: number;
  videoCount: number;
  unresolvedCount: number;
  scoped: boolean;
  createdAt: string;
  completedAt?: string | null;
}

export interface DuplicateSearchGroup {
  id: number;
  position: number;
  status: DuplicateGroupStatus;
  videos: Video[];
  keepVideoIds: number[];
  /** Non-keepers that another group of the same search keeps; resolving this group never removes them. */
  keptElsewhereVideoIds?: number[];
  decisionSource?: "auto" | "manual" | null;
  decisionRule?: DuplicateKeeperRuleType | "tiebreak" | null;
  resolutionAction?: DuplicateResolutionAction | null;
  /** Set once the group was queued with the merge action. */
  fileHandling?: DuplicateFileHandling | null;
  deleteFiles: boolean;
  error?: string | null;
  resolvedAt?: string | null;
  removedVideoCount: number;
  removedBytes: number;
  reclaimableBytes: number;
  /** A group from a "files" search lists its video's files under review here; `videos` holds that one video. */
  fileIds: number[];
  keepFileIds: number[];
}

export interface DuplicateSearchGroupPage {
  items: DuplicateSearchGroup[];
  totalCount: number;
  page: number;
  perPage: number;
}

export interface DuplicateGroupQuery {
  page: number;
  perPage: number;
  status?: DuplicateGroupFilter;
  sort?: DuplicateGroupSort;
  q?: string;
  ids?: number[];
}

export interface DuplicateResolveRequest {
  groupIds: number[] | null;
  action: DuplicateResolutionAction;
  deleteFiles: boolean;
  deleteGenerated: boolean;
  /** Merge action only. Omitted means "remove"; "attach" cannot be combined with `deleteFiles`. */
  fileHandling?: DuplicateFileHandling;
  /** Review choices; honoured only when a single group is resolved with the merge action. */
  metadata?: VideoMergeMetadata;
}

export interface DuplicateResolveResult {
  queuedGroupCount: number;
  jobId?: string | null;
}

export interface DuplicateAutoSelectResult {
  updatedGroupCount: number;
  changedGroupCount: number;
}

export type GroupKind = "static" | "dynamic";

export interface Group {
  id: number;
  name: string;
  aliases?: string;
  date?: string;
  studioId?: number;
  studioName?: string;
  director?: string;
  description?: string;
  frontImagePath?: string;
  backImagePath?: string;
  urls: string[];
  tags: Tag[];
  videoCount: number;
  imageCount?: number;
  audioCount?: number;
  textCount?: number;
  galleryCount?: number;
  performerCount?: number;
  studioCount?: number;
  tagItemCount?: number;
  faceCount?: number;
  segmentCount?: number;
  itemCount?: number;
  isCompilation?: boolean;
  subGroupCount: number;
  containingGroupCount: number;
  /** Where the group sits among the contents of the group it was listed under; set on sub-group listings. */
  orderIndexInParent?: number | null;
  customFields?: Record<string, unknown>;
  createdAt: string;
  updatedAt: string;
  kind?: GroupKind;
  querySourceKey?: string | null;
  queryJson?: string | null;
  lastResolvedAt?: string | null;
  cachedItemCount?: number | null;
  showInVideoLists?: boolean;
  allowedHostTypes?: string[];
  sortOrder?: number;
  fieldProvenance?: FieldProvenance[];
}

export interface GroupReorder {
  ids: number[];
  startIndex?: number;
}

export interface GroupSummary {
  id: number;
  name: string;
  videoIndex: number;
}

export type GroupItemKind =
  | "video"
  | "videoRange"
  | "image"
  | "audio"
  | "text"
  | "group"
  | "performer"
  | "studio"
  | "tag"
  | "gallery"
  | "face"
  | "segment";

export interface GroupItem {
  id: number;
  groupId: number;
  orderIndex: number;
  kind: GroupItemKind;
  videoId?: number | null;
  videoTitle?: string;
  hostType?: string;
  hostId?: number;
  imageId?: number | null;
  imageTitle?: string | null;
  childGroupId?: number | null;
  childGroupName?: string | null;
  startSec?: number;
  endSec?: number;
  title?: string;
  notes?: string;
  sourceSpanKey?: string;
  sourceProfileId?: number;
  sourceQueryJson?: string;
  snapshotAt?: string;
  createdAt: string;
  updatedAt: string;
}

export interface GroupItemCreate {
  orderIndex: number;
  kind: GroupItemKind;
  videoId?: number;
  startSec?: number;
  endSec?: number;
  title?: string;
  notes?: string;
  sourceSpanKey?: string;
  sourceProfileId?: number;
  sourceQueryJson?: string;
  hostType?: string;
  hostId?: number;
}

export interface GroupItemUpdate {
  orderIndex: number;
  kind: GroupItemKind;
  startSec?: number;
  endSec?: number;
  title?: string;
  notes?: string;
}

export interface GroupItemsReorder {
  ids: number[];
  startIndex?: number;
}

export interface GroupItemsRemoveHosts {
  kind: GroupItemKind;
  hostIds: number[];
}

export interface GroupItemSpanInput {
  spanKey?: string;
  videoId?: number;
  startSec?: number;
  endSec?: number;
  title?: string;
  profileId?: number;
  derivedQuery?: SegmentSpanDerivedQuery;
}

export interface GroupItemsFromSpans {
  spans: GroupItemSpanInput[];
}

export interface GroupPlaybackManifestItem {
  groupItemId: number;
  hostType: string;
  hostId: number;
  videoId?: number | null;
  audioId?: number | null;
  imageId?: number | null;
  textId?: number | null;
  segmentId?: number | null;
  videoTitle?: string;
  src: string;
  startSec: number;
  endSec?: number | null;
  durationSec?: number;
  displayDurationSec?: number | null;
  posterPath?: string;
  title?: string;
  format?: string | null;
  hasVideoTrack: boolean;
  /** The sub-group this item is played from; absent for the group's own items. */
  sourceGroupId?: number | null;
  sourceGroupName?: string | null;
  /** The direct sub-group of the played group this item is reached through, however deep it is nested. */
  sourceTopGroupId?: number | null;
}

export interface GroupPlaybackManifest {
  items: GroupPlaybackManifestItem[];
}

export interface GallerySummary {
  id: number;
  title?: string;
  date?: string;
}

export interface GroupCreate {
  name: string;
  aliases?: string;
  date?: string;
  rating?: number;
  studioId?: number;
  director?: string;
  description?: string;
  urls?: string[];
  tagIds?: number[];
  customFields?: Record<string, unknown>;
  kind?: GroupKind;
  querySourceKey?: string;
  queryJson?: string | null;
  showInVideoLists?: boolean;
  allowedHostTypes?: string[];
  sortOrder?: number;
}

export interface GroupUpdate extends Partial<GroupCreate> {
  clearFields?: string[];
}

export interface BookmarkDto {
  hostType: AffinityHostType;
  hostId: number;
  createdAt: string;
}

export interface BookmarkToggle {
  hostType: AffinityHostType;
  hostId: number;
  saved: boolean;
}

export interface BookmarkState {
  hostType: AffinityHostType;
  hostId: number;
  saved: boolean;
  createdAt?: string | null;
}

export interface BookmarkBatchRequest {
  hostType: AffinityHostType;
  hostIds: number[];
}

export interface DynamicGroupSource {
  key: string;
  displayName: string;
}

export interface GroupQueryUpdate {
  querySourceKey: string;
  queryJson?: string | null;
  cacheTtlSec?: number | null;
}

export interface VideoFile {
  id: number;
  path: string;
  basename: string;
  format: string;
  width: number;
  height: number;
  duration: number;
  videoCodec: string;
  audioCodec: string;
  frameRate: number;
  bitRate: number;
  size: number;
  fingerprints: Fingerprint[];
  captions?: Caption[];
  /**
   * Why generation cannot read this source — almost always an incomplete download whose container
   * still advertises the full duration. Undefined when the file is fine.
   */
  sourceUnreadableReason?: string | null;
  /** Stream details read by the scanner. List responses leave out the track lists. */
  probe?: VideoFileProbe | null;
}

/**
 * Stream details of a video file. Each value is null when ffprobe did not report it or the file has not been
 * probed by a scanner that reads it.
 */
export interface VideoFileProbe {
  probeVersion: number;
  /** Four-character codec tag, such as `hvc1`, `hev1` or `avc1`. */
  videoCodecTag?: string | null;
  videoProfile?: string | null;
  /** As ffprobe reports it: 41 for H.264 4.1, 30 × the level for HEVC (153 is 5.1), AV1's seq_level_idx. */
  videoLevel?: number | null;
  pixelFormat?: string | null;
  bitDepth?: number | null;
  colorTransfer?: string | null;
  colorPrimaries?: string | null;
  videoBitRate?: number | null;
  fieldOrder?: string | null;
  /** For MP4 and QuickTime files, whether the index precedes the media data. */
  indexAtStart?: boolean | null;
  audioTracks?: VideoFileAudioTrack[] | null;
  subtitleTracks?: VideoFileSubtitleTrack[] | null;
}

export interface VideoFileAudioTrack {
  codec: string;
  profile?: string | null;
  channels?: number | null;
  channelLayout?: string | null;
  sampleRate?: number | null;
  bitRate?: number | null;
  language?: string | null;
  title?: string | null;
  isDefault: boolean;
  isCommentary?: boolean;
  isDub?: boolean;
  isOriginal?: boolean;
  isHearingImpaired?: boolean;
  isVisualImpaired?: boolean;
}

export interface VideoFileSubtitleTrack {
  codec: string;
  language?: string | null;
  title?: string | null;
  isDefault: boolean;
  isForced: boolean;
  isCommentary?: boolean;
  isDub?: boolean;
  isOriginal?: boolean;
  isHearingImpaired?: boolean;
  isVisualImpaired?: boolean;
}

export interface Caption {
  id: number;
  languageCode: string;
  captionType: string;
  filename: string;
}

export interface Fingerprint {
  type: string;
  value: string;
}

export interface TagSegmentWall {
  id: number;
  title?: string;
  startSec: number;
  endSec?: number;
  kind: string;
  sourceKey: string;
  confidence?: number;
  videoId: number;
  videoTitle: string;
}

export type SegmentHostType = "video" | "image" | "audio";
export type DetectionHostType = "video" | "image";
export type AffinityHostType =
  | "video"
  | "audio"
  | "text"
  | "image"
  | "performer"
  | "face"
  | "tag"
  | "studio"
  | "gallery"
  | "group"
  | "segment";
export type InteractionHostType = AffinityHostType | "segment" | "search" | "collection";

export interface Segment {
  id: number;
  hostType: SegmentHostType;
  hostId: number;
  startSec: number;
  endSec?: number;
  tagId?: number;
  tagName?: string;
  kind?: string;
  refId?: number;
  refLabel?: string;
  performerId?: number;
  performerName?: string;
  payload?: unknown;
  sourceKey: string;
  sourceRunId?: string;
  confidence?: number;
  title?: string;
  colorHint?: string;
  createdAt: string;
  updatedAt: string;
  fieldProvenance?: FieldProvenance[];
}

export interface SegmentRecord extends Segment {
  hostTitle?: string;
}

export interface SegmentCreate {
  startSec: number;
  endSec?: number;
  tagId?: number;
  kind?: string;
  refId?: number;
  payload?: unknown;
  sourceKey?: string;
  sourceRunId?: string;
  confidence?: number;
  title?: string;
  colorHint?: string;
}

export interface SegmentUpdate extends SegmentCreate {
  sourceKey: string;
}

export interface ResolvedSpan {
  spanKey: string;
  hostType: SegmentHostType;
  hostId: number;
  startSec: number;
  endSec: number;
  sourceKey?: string;
  kind?: string;
  tagId?: number;
  tagName?: string;
  colorHint?: string;
  lane?: number;
  collapsedToInstant: boolean;
  segmentIds: number[];
}

export interface ResolvedSpanInterval {
  startSec: number;
  endSec: number;
}

export interface ResolvedSpanDetail {
  span: ResolvedSpan;
  videoId: number;
  videoTitle?: string;
  intervals: ResolvedSpanInterval[];
  profileId: number;
  profileVersion: number;
}

export interface VideoResolvedSpans {
  spans: ResolvedSpan[];
  profileId: number;
  profileVersion: number;
}

export interface ResolvedSpanList {
  spans: ResolvedSpan[];
}

export interface SegmentDerivedQueryOperandDescriptor {
  sourceKey?: string;
  kind?: string;
  tagIds?: number[];
  performerIds?: number[];
  faceIds?: number[];
  minConfidence?: number;
}

export interface SegmentDerivedQueryDescriptor {
  operator: SegmentSpanOperator;
  operands: SegmentDerivedQueryOperandDescriptor[];
  mergeGapSec?: number;
  minDurationSec?: number;
}

export type SegmentSpanOperator = "union" | "intersection" | "difference";

export interface SegmentSpanOperand {
  sourceKey?: string;
  kind?: string;
  tagIds?: number[];
  refIds?: number[];
  minConfidence?: number;
}

export interface SegmentSpanQueryRequest {
  profile?: number;
  operator: SegmentSpanOperator;
  operands: SegmentSpanOperand[];
  mergeGapSec?: number;
  minDurationSec?: number;
}

export interface SegmentDisplayProfile {
  id: number;
  name: string;
  description?: string;
  userId?: number;
  isSystem: boolean;
  isDefault: boolean;
  version: number;
  createdAt: string;
  updatedAt: string;
}

export interface SegmentDisplayProfileCreate {
  name: string;
  description?: string;
  isDefault: boolean;
}

export interface SegmentDisplayProfileUpdate {
  name: string;
  description?: string;
}

export interface SegmentSpanDerivedQuery {
  operator: SegmentSpanOperator;
  operands: SegmentSpanOperand[];
  mergeGapSec?: number;
  minDurationSec?: number;
}

export interface SegmentSpanSearchRequest {
  combination?: { matchAny: boolean; included: SegmentSpanSearchRequest[]; excluded: SegmentSpanSearchRequest[] };
  profile?: number;
  derivedQuery?: SegmentSpanDerivedQuery;
  page?: number;
  perPage?: number;
  sort?: string;
  direction?: "asc" | "desc";
  seed?: number;
  q?: string;
  videoTitle?: string;
  videoTagIds?: number[];
  videoTagDepth?: -1;
  videoIds?: number[];
  excludeVideoIds?: number[];
  tagIds?: number[];
  tagDepth?: -1;
  kind?: string;
  sourceKey?: string;
  refIds?: number[];
  performerIds?: number[];
  confidence?: number;
  confidence2?: number;
  confidenceModifier?: CriterionModifier;
  durationSec?: number;
  durationSec2?: number;
  durationModifier?: CriterionModifier;
  title?: string;
  titleModifier?: CriterionModifier;
  hostType?: string;
  sourceCategory?: "user" | "extensions";
  sourceRunId?: string;
  sourceRunIdModifier?: CriterionModifier;
  colorHint?: string;
  colorHintModifier?: CriterionModifier;
  hasImage?: boolean;
  hasPayload?: boolean;
  startSec?: number;
  startSec2?: number;
  startSecModifier?: CriterionModifier;
  endSec?: number;
  endSec2?: number;
  endSecModifier?: CriterionModifier;
  createdAt?: string;
  createdAt2?: string;
  createdAtModifier?: CriterionModifier;
  updatedAt?: string;
  updatedAt2?: string;
  updatedAtModifier?: CriterionModifier;
}

export interface SegmentSpanReference {
  faceId?: number;
  faceLabel?: string;
  faceSourceKey?: string;
  performerId?: number;
  performerName?: string;
}

export interface SegmentSpanSearchResultItem {
  span: ResolvedSpan;
  videoId: number;
  videoTitle?: string;
  videoUpdatedAt?: string;
  /** The segment whose image the span shows: its earliest-starting segment. */
  coverSegmentId?: number;
  /** Version of the span cover: the cover segment's updatedAt. */
  coverVersion?: string;
  profileId: number;
  /** The face or performer a non-tag span refers to, read from its first segment. */
  reference?: SegmentSpanReference;
  /** The highest confidence among the span's segments, when any has one. */
  confidence?: number;
}

export interface SegmentSpanSearchResponse {
  items: SegmentSpanSearchResultItem[];
  /** Exact when known cheaply; -1 when the page was served via early termination (use hasMore for nav
   *  and fetch the exact total from the spans/count endpoint). */
  totalCount: number;
  page: number;
  perPage: number;
  hasMore?: boolean;
  /** Videos whose stored spans were still being brought up to date when the page was read; the page and
   *  its total can be incomplete until this reaches zero. */
  pendingVideoCount?: number;
}

export interface SegmentSpanCountResponse {
  totalCount: number;
  duration: number;
  pendingVideoCount?: number;
}

export interface SegmentDistinctValue {
  value: string;
  count: number;
}

export interface SegmentDisplayRule {
  id: number;
  sourceKey?: string;
  kind?: string;
  tagId?: number;
  tagName?: string;
  tagCategory?: string;
  hostType?: SegmentHostType;
  visible: boolean;
  minConfidence?: number;
  minDurationSec?: number;
  mergeGapSec?: number;
  collapseToInstant: boolean;
  colorOverride?: string;
  lane?: number;
  priority?: number;
  userId?: number;
  createdAt: string;
  updatedAt: string;
}

export interface SegmentDisplayRuleCreate {
  sourceKey?: string;
  kind?: string;
  tagId?: number;
  tagCategory?: string;
  hostType?: SegmentHostType;
  visible: boolean;
  minConfidence?: number;
  minDurationSec?: number;
  mergeGapSec?: number;
  collapseToInstant: boolean;
  colorOverride?: string;
  lane?: number;
  priority?: number;
}

export interface SegmentDisplayRuleUpdate extends SegmentDisplayRuleCreate {}

/** One rule in a profile's complete list; a rule without an id is added. */
export interface SegmentDisplayRuleReplaceItem extends SegmentDisplayRuleCreate {
  id?: number;
}

/** A profile's complete rule list, saved together. Rules of the profile left out are deleted. */
export interface SegmentDisplayRulesReplace {
  /** The profile version the list was edited from; the save is refused with 409 if the rules changed since. */
  expectedVersion: number;
  rules: SegmentDisplayRuleReplaceItem[];
}

export interface SegmentDisplayRulesSaved {
  profile: SegmentDisplayProfile;
  rules: SegmentDisplayRule[];
  /** False when the saved list matched what was already stored. */
  changed: boolean;
}

export interface SegmentDisplayProfilePreviewRequest {
  videoId: number;
  rules: SegmentDisplayRuleCreate[];
}

export interface Detection {
  id: number;
  hostType: DetectionHostType;
  hostId: number;
  observedAtSec?: number;
  frameWidth: number;
  frameHeight: number;
  class: string;
  score: number;
  x: number;
  y: number;
  w: number;
  h: number;
  extra?: unknown;
  refKind?: string;
  refId?: number;
  groupKey?: string;
  sourceKey: string;
  sourceRunId?: string;
  createdAt: string;
  updatedAt: string;
}

export interface DetectionCreate {
  observedAtSec?: number;
  frameWidth: number;
  frameHeight: number;
  class: string;
  score: number;
  x: number;
  y: number;
  w: number;
  h: number;
  extra?: unknown;
  refKind?: string;
  refId?: number;
  groupKey?: string;
  sourceKey?: string;
  sourceRunId?: string;
}

export interface DetectionUpdate extends DetectionCreate {
  sourceKey: string;
}

export interface FaceTopSuggestion {
  performerId: number;
  performerName: string;
  coverImageUrl?: string;
  confidence: number;
  localPerformerId?: number;
  externalUrl?: string;
  localPerformerHasImage?: boolean;
  localPerformerIsLocalOnly?: boolean;
}

export interface Face {
  id: number;
  label?: string;
  performerId?: number;
  performerName?: string;
  coverImageUrl?: string;
  ignored: boolean;
  mergedIntoFaceId?: number;
  detectionCount: number;
  videoCount: number;
  imageCount: number;
  primarySourceKey?: string;
  createdAt: string;
  updatedAt: string;
  appearanceCount: number;
  frameSampleCount: number;
  topSuggestion?: FaceTopSuggestion;
  fieldProvenance?: FieldProvenance[];
  /** 1-based position among the linked performer's faces, with the total. 0 when unlinked/not computed. */
  performerFaceIndex?: number;
  performerFaceCount?: number;
}

export interface FaceAppearance {
  appearanceId: number;
  hostType: "video" | "image";
  hostId: number;
  title: string;
  thumbnailUrl: string;
  frameSampleCount: number;
  retainedSpatialSampleCount: number;
  segmentCount: number;
  firstSeenAtSec?: number;
  lastSeenAtSec?: number;
  topConfidence?: number;
}

/** What a face appears in: a video, a gallery with the face's images in it, or an image in no gallery. */
export interface FaceAppearanceGroup {
  kind: "video" | "gallery" | "image";
  id: number;
  title: string;
  thumbnailUrl: string;
  date?: string | null;
  /** The face's videos or images in this entry: 1 except for a gallery. */
  hostCount: number;
  frameSampleCount: number;
  firstSeenAtSec?: number | null;
  lastSeenAtSec?: number | null;
  topConfidence?: number | null;
  performers: { id: number; name: string; imagePath?: string | null }[];
  /** A gallery's first images, or the one video or image itself. */
  items: FaceAppearanceGroupItem[];
}

export interface FaceAppearanceGroupItem {
  appearance: FaceAppearance;
  /** The separate appearances of the face in an image. Empty for a video. */
  crops: { groupKey?: string | null; detectionId?: number | null }[];
  /** How many more galleries the image is in, besides the one it is listed under. */
  otherGalleryCount: number;
}

export interface FaceAppearancesResponse {
  items: FaceAppearance[];
  totalVideos: number;
  totalImages: number;
}

export interface FaceHostFace {
  primarySourceKey?: string;
  suggestedPerformerName?: string;
  id: number;
  label?: string;
  performerId?: number;
  performerName?: string;
  coverImageUrl?: string;
  appearanceCount: number;
  frameSampleCount: number;
  videoCount: number;
  imageCount: number;
  firstSeenAtSec?: number;
  lastSeenAtSec?: number;
  topConfidence?: number;
  /** Separate tracked appearances of this face on this host. More than one means it can be split. */
  hostTrackCount: number;
}

export interface FaceCreate {
  label?: string;
  performerId?: number;
  ignored?: boolean;
  primarySourceKey?: string;
}

export interface FaceUpdate {
  label?: string;
  performerId?: number;
  ignored: boolean;
  primarySourceKey?: string;
}

export interface FaceLink {
  assignmentFindingId?: number;
  assignmentVersion?: string;
  performerId?: number;
  setPerformerImage?: boolean;
}

export interface FaceBatchLinkTopSuggestionRequest {
  faceIds: number[];
  // Create + link performers for reference (SAIE) matches with no local performer, scraping a
  // configured metadata server where available. When false those faces are skipped.
  createFromReference?: boolean;
  // Link faces whose top matches conflict (the same face matched 2+ performers). When false such faces
  // are skipped. When true, mergeConflicting decides whether to merge the competing matches into the top
  // one or just link the top match directly.
  linkConflicting?: boolean;
  mergeConflicting?: boolean;
}

export interface FaceBatchDeleteRequest {
  faceIds: number[];
}

export interface FaceBatchSkipped {
  faceId: number;
  reason: string;
}

export interface FaceBatchFailed {
  faceId: number;
  error: string;
}

/** Why a face as a whole is in doubt: some appearances match the performer, or none of them does. */
export type FaceAssignmentConcern = "mixed" | "weakLink";

/** An appearance that may not show the performer its face is linked to. */
export interface SuspiciousAppearance {
  appearanceId: number;
  hostType: "video" | "image";
  hostId: number;
  title?: string | null;
  seconds?: number | null;
  detectionId?: number | null;
  /** Names the appearance in a move. Missing when it cannot be told from another one on the same file. */
  groupKey?: string | null;
  similarity: number;
  otherPerformerId?: number | null;
  otherName?: string | null;
  otherDetectionId?: number | null;
  supportingFiles: number;
  /** How closely it matches a selected appearance, in the answer to a search for similar ones. */
  match?: number | null;
}

/** A face in the list of suspicious assignments. */
export interface SuspiciousFace {
  /** The finding that a change of the whole face's performer refers to. */
  id: number;
  faceId: number;
  performerId: number;
  performerName: string;
  concern?: FaceAssignmentConcern | null;
  suspiciousCount: number;
  comparedCount: number;
  referenceDetectionId?: number | null;
  /** The weakest appearances, at most three. */
  preview: SuspiciousAppearance[];
  assignmentVersion?: string | null;
}

export interface SuspiciousAppearancePage extends PaginatedResponse<SuspiciousAppearance> {
  suspiciousCount: number;
  lessSuspiciousCount: number;
  comparedCount: number;
  /** Appearances without a usable face vector, about which the review says nothing. */
  notComparedCount: number;
  /** Whether enough consistent samples of the performer exist to judge the face as a whole. */
  hasReference: boolean;
  concern?: FaceAssignmentConcern | null;
  referenceDetectionId?: number | null;
}

export interface SimilarAppearances {
  /** The closest first, up to a limit. */
  items: SuspiciousAppearance[];
  totalCount: number;
  /** How many of the selected appearances have a face vector to compare with. */
  selectionCompared: number;
}

export type FaceReviewCategory =
  | "ready"
  | "review"
  | "suggested"
  | "supported"
  | "shared"
  | "limited"
  | "visual"
  | "conflicts"
  | "rejected";

export interface FaceReviewCandidate extends Face {
  sourceSamples?: number | null;
  matchSamples?: number | null;
  support?: { similarity: number; competingSimilarity: number; supportingAssets: number; sharesMedia: boolean };
  distance?: number;
  rejectedForSourcePerformer?: boolean;
}

export interface FaceBatchLinkRequest {
  reviewCategory?: FaceReviewCategory;
  performerId: number;
  faceIds: number[];
  // Faces the reviewer marked as not being this performer; each is remembered as a reject decision.
  rejectFaceIds?: number[];
  // Faces marked "not this performer" that the reviewer chose to link after all. Without this, the server leaves
  // such a face in faceIds alone.
  overrideRejectFaceIds?: number[];
}

export interface HeldFaceReviewRow {
  evidence: {
    faceId: number;
    mainFaceId?: number | null;
    reason: "ready" | "weak" | "direction" | "insufficient" | "missing" | "separated";
    supportingFiles: number;
  };
  cover?: string | null;
  mainCover?: string | null;
}

export interface FaceBatchLinkResult {
  linked: number[];
  rejected: number[];
  skipped: FaceBatchSkipped[];
  failed: FaceBatchFailed[];
}

export interface FaceBatchOperationResult {
  succeeded: number[];
  skipped: FaceBatchSkipped[];
  failed: FaceBatchFailed[];
}

export interface FaceCreatePerformer {
  name: string;
  setPerformerImage?: boolean;
}

export interface FaceMerge {
  targetFaceId: number;
}

export interface FaceIgnore {
  ignored: boolean;
}

/** Where one of a face's images was taken from. */
export interface FaceImageSource {
  detectionId: number;
  hostType: "video" | "image";
  hostId: number;
  hostTitle: string;
  observedAtSec?: number | null;
  /** The face segment containing that moment, when there is one. */
  segmentId?: number | null;
}

export interface FaceImageSources {
  cover: {
    hasStoredCover: boolean;
    /** Null when the cover was uploaded or its source was never recorded. */
    detectionId?: number | null;
    /** False when the recorded source detection no longer belongs to this face. */
    sourceOnFace: boolean;
  };
  sources: FaceImageSource[];
}

export interface FaceDeleteImpact {
  detectionCount: number;
  embeddingCount: number;
  segmentCount: number;
  hasCoverImage: boolean;
  releasedMergedFaceCount: number;
}

/** A face that was merged into another face, and whether that merge can be undone. */
export interface FaceMergedFace {
  id: number;
  label?: string | null;
  mergedAt?: string | null;
  /** In a few words what made the merge: a user, or what a face extension says about its own merge. */
  cause?: string | null;
  canUndo: boolean;
}

export interface FaceMoveAppearancesRequest {
  /** Without groupKeys, everything the face has on that video or image moves. */
  moves: {
    hostType: "video" | "image";
    hostId: number;
    groupKeys?: string[];
    /** What the groupKeys stood for when they were chosen; the move is refused if they now name something else. */
    appearanceIds?: number[];
  }[];
  /** Who the appearances are: the faces the move creates are linked to this performer and combined. */
  performerId?: number;
  /** A face that an earlier part of the same move created; the faces this part creates are combined into it. */
  combineWithFaceId?: number;
}

export interface FaceMoveAppearancesResult {
  /** One per move, in the order asked. */
  outcomes: {
    hostType: "video" | "image";
    hostId: number;
    targetFaceId?: number | null;
    createdNewFace: boolean;
    alreadyMoved: boolean;
    linkedPerformerName?: string | null;
    error?: string | null;
  }[];
}

export interface FaceNotPresentResult {
  faceFound: boolean;
  hostHadFace: boolean;
  movedHostCount: number;
  targetFaceId?: number;
  createdNewFace: boolean;
  mergedIntoTarget: boolean;
  sourceFaceEmptied: boolean;
}

/**
 * What the installed face providers can do. Occurrence editing needs an extension registering an
 * IFaceOccurrenceEditor; with none installed the related actions are hidden rather than failing.
 */
export interface FaceCapabilities {
  canGroupSuggestions?: boolean;
  canReviewHeldFaces?: boolean;
  canEditOccurrences: boolean;
  canSuggest: boolean;
}

/**
 * One tracked appearance of a face within a single video or image — the unit the split action moves.
 * Supplied by whichever extension owns the face-track evidence.
 */
export interface FaceHostTrack {
  groupKey: string;
  firstSeenSeconds?: number;
  lastSeenSeconds?: number;
  sampleCount: number;
  detectionCount: number;
  representativeFrameSeconds?: number;
  topConfidence?: number;
  /** Best detection of this track; render through faces.detectionCropUrl for a thumbnail. */
  representativeDetectionId?: number;
  representativeBoundingBox?: number[];
  representativeDetectionSeconds?: number;
  /** Which person the provider thinks this is, among those sharing the face here. 0 = most-represented. */
  suggestedGroup: number;
}

export interface FaceSplitResult {
  faceFound: boolean;
  hostHadFace: boolean;
  groupKeysMatched: boolean;
  wouldEmptyFace: boolean;
  movedAppearanceCount: number;
  movedDetectionCount: number;
  movedSegmentCount: number;
  movedEmbeddingCount: number;
  targetFaceId: number;
  createdNewFace: boolean;
  mergedIntoExistingFace: boolean;
}

export interface AiFaceCoverRepairRequest {
  force?: boolean;
  faceIds?: number[];
}

export interface AiFaceCoverRepairResult {
  scannedCount: number;
  repairedCount: number;
  skippedCount: number;
  failedCount: number;
  errors: string[];
}

export interface FaceSimilar {
  sourceSamples?: number | null;
  matchSamples?: number | null;
  id: number;
  label?: string;
  performerId?: number;
  performerName?: string;
  coverImageUrl?: string;
  ignored: boolean;
  mergedIntoFaceId?: number;
  detectionCount: number;
  videoCount: number;
  imageCount: number;
  primarySourceKey?: string;
  createdAt: string;
  updatedAt: string;
  appearanceCount: number;
  frameSampleCount: number;
  distance: number;
  /** The current user rejected this face for the performer of the face the similar faces were searched from. */
  rejectedForSourcePerformer?: boolean;
}

export interface FaceSuggestionEvidence {
  faceId: number;
  thumbnailUrl?: string;
  similarity: number;
}

export interface FaceSuggestion {
  performerId: number;
  performerName: string;
  coverImageUrl?: string;
  confidence: number;
  why: string;
  evidence: FaceSuggestionEvidence[];
  localPerformerId?: number;
  externalUrl?: string;
  localPerformerHasImage?: boolean;
  localPerformerIsLocalOnly?: boolean;
  // Shared by all competing matches for the same face when 2+ reference sources disagree.
  conflictGroupId?: string;
  // True when linking this reference match will refresh the performer from its metadata server
  // ("Update existing performers from metadata servers" is on). The compare dialog hides the
  // "use face image for this local performer" option in that case.
  referenceWillRefreshFromMetadata?: boolean;
  // The originating metadata server's GraphQL endpoint and its id for this performer. Sent back on
  // accept so the host records the remote id on the linked performer (and scrapes it when enabled).
  referenceEndpoint?: string;
  referenceExternalId?: string;
}

export type AiDataKind = "embedding" | "detection" | "segment" | "tagApplication" | "face" | "shotSet";

export interface AiDataSelector {
  sourceKey?: string;
  sourceRunId?: string;
  model?: string;
  modality?: string;
  hostType?: string;
  hostId?: number;
  kinds?: AiDataKind[];
}

export interface AiDataSummaryItem {
  kind: string;
  detail?: string;
  sourceKey: string;
  sourceRunId?: string;
  model?: string;
  hostType: string;
  count: number;
}

export interface AiDataSummary {
  items: AiDataSummaryItem[];
  totals: Record<string, number>;
  totalCount: number;
}

export interface AiDataPurgeResult {
  removedCounts: Record<string, number>;
}

export interface AiDataPurgeRequest extends AiDataSelector {
  dryRun?: boolean;
}

export interface EntityEngagement {
  hostId: number;
  isFavorite: boolean;
  rating?: number;
  resumeTime: number;
  playDuration: number;
  playCount: number;
  lastPlayedAt?: string;
  likeCount: number;
  derivedLikeCount: number;
  pageVisitCount: number;
  completeCount: number;
  lastLikedAt?: string;
}

export interface EntityRatings {
  hostId: number;
  ratings: Record<string, number>;
}

export interface EntityFavorite {
  isFavorite: boolean;
}

export interface EngagementInteractionWrite {
  hostType: InteractionHostType;
  hostId?: number;
  kind: string;
  positionSec?: number;
  durationSec?: number;
  sessionId?: string;
  meta?: Record<string, unknown>;
}

export interface EngagementInteraction {
  id: number;
  hostType: InteractionHostType;
  hostId?: number;
  kind: string;
  at: string;
  positionSec?: number;
  durationSec?: number;
  sessionId?: string;
  meta?: Record<string, unknown>;
}

export interface VideoInteractionEvent {
  kind: string;
  at: string;
  meta?: unknown;
}

export interface PlaybackIntervalInput {
  startSec: number;
  endSec: number;
}

export interface PlaybackIntervalsRequest {
  hostType: string;
  hostId: number;
  sessionId: string;
  mediaDurationSec: number;
  currentPositionSec: number;
  state: string;
  intervals: PlaybackIntervalInput[];
  surface?: string;
  scopeKey?: string;
  parentHostType?: string;
  parentHostId?: number;
  itemHostType?: string;
  itemHostId?: number;
  groupItemId?: number;
  segmentId?: number;
  clipStartSec?: number;
  clipEndSec?: number | null;
  autoplay?: boolean;
  muted?: boolean;
  fullscreen?: boolean;
  playbackRate?: number;
  route?: string;
  referrer?: string;
  recommendationSource?: string;
  context?: Record<string, unknown>;
}

export interface PlaybackInterval {
  startSec: number;
  endSec: number;
  recordedAt: string;
}

export interface VideoPlaybackSession {
  sessionId: string;
  startedAt: string;
  lastSeenAt: string;
  endedAt?: string | null;
  state: string;
  mediaDurationSec: number;
  totalWatchedSec: number;
  lastPositionSec?: number | null;
  isCompleted: boolean;
  intervals: PlaybackInterval[];
}

export interface VideoHistory {
  playHistory: string[];
  likeHistory: string[];
  events?: VideoInteractionEvent[];
  allTimeWatchedIntervals?: PlaybackInterval[];
  totalDistinctWatchedSec?: number;
  sessions?: VideoPlaybackSession[];
}

export interface EntityEngagementBatchRequest {
  hostType: AffinityHostType;
  hostIds: number[];
}

export interface PaginatedResponse<T> {
  items: T[];
  totalCount: number;
  page: number;
  perPage: number;
  aggregateDuration?: number;
}

export interface Stats {
  videoCount: number;
  imageCount: number;
  galleryCount: number;
  performerCount: number;
  studioCount: number;
  tagCount: number;
  groupCount: number;
  audioCount: number;
  textCount: number;
  segmentCount: number;
  faceCount: number;
  faceAppearanceCount: number;
  embeddingCount: number;
  detectionCount: number;
  tagApplicationCount: number;
  aiRunCount: number;
  totalPlayDuration: number;
  videoPlayCount: number;
  audioPlayCount: number;
  textReadCount: number;
  imageViewCount: number;
  segmentViewCount: number;
  videoCompleteCount: number;
  audioCompleteCount: number;
  textCompleteCount: number;
  imageCompleteCount: number;
  segmentCompleteCount: number;
  videoConsumedSeconds: number;
  audioConsumedSeconds: number;
  textConsumedSeconds: number;
  imageConsumedSeconds: number;
  segmentConsumedSeconds: number;
  totalLikes: number;
  totalDerivedLikes: number;
  totalFavorites: number;
  /** The names of the counts above that are PostgreSQL row estimates rather than exact counts. */
  estimatedCounts?: StatsEstimableCount[];
}

/** The library's file size and duration totals, which the Stats page loads apart from its counts. */
export interface StatsFileTotals {
  videoFileSize: number;
  imageFileSize: number;
  audioFileSize: number;
  textFileSize: number;
  totalFileSize: number;
  videoDuration: number;
  audioDuration: number;
}

/** The Stats counts the API may report as a PostgreSQL row estimate. */
export type StatsEstimableCount =
  | "videoCount"
  | "imageCount"
  | "galleryCount"
  | "performerCount"
  | "studioCount"
  | "tagCount"
  | "groupCount"
  | "audioCount"
  | "textCount"
  | "segmentCount"
  | "faceCount"
  | "embeddingCount"
  | "detectionCount"
  | "tagApplicationCount"
  | "faceAppearanceCount";

export interface SystemStatus {
  /** How long the browser waits for a normal request, in seconds; 0 means no limit. */
  requestTimeoutSeconds?: number;
  version: string;
  appDir: string | null;
  configFile: string | null;
  databasePath: string;
  migrationRequired: boolean;
  pendingMigrations: string[] | null;
  authEnabled?: boolean;
  migrationStatusUnknown?: boolean;
  migrationStatusError?: string | null;
  /** The step of a database migration now running, or absent when none is. */
  migrationInProgress?: "prepare" | "backup" | "migrate" | null;
  /** Whether the interface hides adult-oriented fields and features. */
  sfwMode?: boolean;
}

export type UpdateChannel = "auto" | "stable" | "prerelease" | "nightly";
export type AutoUpdateMode = "off" | "safe" | "all";

export interface UpdatesConfig {
  checkEnabled: boolean;
  channel: UpdateChannel;
  checkIntervalHours: number;
  showBanner: boolean;
  autoUpdate: AutoUpdateMode;
  autoUpdateWindow: string;
}

export interface UpdateLatest {
  version: string;
  publishedAt?: string | null;
  notesMarkdown?: string | null;
  notesUrl?: string | null;
  assetName?: string | null;
  assetSize?: number | null;
  /** null when the release does not list its migrations. */
  requiresMigration?: boolean | null;
  /** Set when this version was tried before; automatic updates skip it, a manual install is still allowed. */
  previousOutcome?: "failed" | "rolledBack" | "reverted" | null;
}

export type UpdateApplyState = "idle" | "downloading" | "staged" | "applying" | "failed" | "rolledBack";

export interface UpdateStatus {
  currentVersion: string;
  channel: UpdateChannel;
  effectiveChannel: Exclude<UpdateChannel, "auto">;
  installKind: "docker" | "native" | "source";
  launchMode: "direct" | "instance-manager" | "systemd";
  rid?: string | null;
  canApply: boolean;
  cannotApplyReason?: string | null;
  updateAvailable: boolean;
  latest?: UpdateLatest | null;
  lastCheckedAt?: string | null;
  lastError?: string | null;
  applyState: UpdateApplyState;
  applyMessage?: string | null;
  applyJobId?: string | null;
  failedVersion?: string | null;
  logTail?: string | null;
  previousVersionAvailable: boolean;
  previousVersion?: string | null;
  revertUnavailableReason?: string | null;
  otherInstancesSharingBinary: string[];
  /** True when Cove cannot restart itself after installing. */
  manualRestart?: boolean;
  showBanner: boolean;
  releasesUrl?: string | null;
  settings: UpdatesConfig;
}

export interface UpdateActionResult {
  jobId?: string | null;
  message: string;
}

export interface DatabaseMigrationResult {
  message: string;
  appliedMigrations: string[];
  pendingMigrations: string[];
  preMigrationBackupPath: string | null;
  migrationRequired: boolean;
}

export type RatingSystemType = "stars" | "decimal";
export type RatingStarPrecision = "full" | "half" | "quarter" | "tenth";

export interface RatingSystemOptions {
  type: RatingSystemType;
  starPrecision: RatingStarPrecision;
}

export type AuthUserKind = "user" | "shareLink" | "apiToken" | "system" | "anonymous";

export interface UserThemePreferences {
  activeThemeId?: string | null;
  activeComponentStyles?: string[] | null;
  activeLayoutStyle?: string | null;
  customThemeColors?: Record<string, string> | null;
  styleOptions?: Record<string, Record<string, string>> | null;
}

export interface UserUiPreferences {
  theme?: UserThemePreferences | null;
  ratingSystemOptions?: RatingSystemOptions | null;
  tracking?: UserTrackingPreferences | null;
  videos?: UserVideosPreferences | null;
  keybindingOverrides?: Record<string, string> | null;
  keyboardShortcuts?: UserKeyboardShortcutPreferences | null;
  playback?: UserPlaybackPreferences | null;
  /** JSON blob of the user's customized home page rows (opaque to the server). */
  homePageContent?: string | null;
  /** Per-list-mode default saved filter, keyed by mode (e.g. "videos") -> opaque filter JSON. */
  defaultFilters?: Record<string, string> | null;
  /** Whether narrative metadata is rendered as safe Markdown instead of literal text. */
  renderMarkdown?: boolean | null;
  /** Where a detail page's Back button leads. Unset means "origin". */
  backNavigationTarget?: BackNavigationTarget | null;
}

/**
 * "origin": the page a run of same-type pages (video to video, performer to performer) started from.
 * "previous": the page just before, one step back.
 */
export type BackNavigationTarget = "origin" | "previous";

export interface UserKeyboardShortcutPreferences {
  activePresetId?: string | null;
  personalPresets?: KeyboardShortcutPresetDocument[] | null;
  showChordHints?: boolean | null;
}

export interface KeyboardShortcutPresetDocument {
  schemaVersion: 1;
  id: string;
  name: string;
  description?: string;
  author?: string;
  version?: string;
  basePresetId?: string;
  unmappedActions: "action-defaults" | "unbound";
  bindings: Record<string, string[]>;
  requirements?: { extensions?: Array<{ id: string; minimumVersion?: string }> };
  provenance?: {
    source: "cove" | "extension" | "import" | "personal" | "instance";
    providerId?: string;
    originalPresetId?: string;
  };
}

export interface UserTrackingPreferences {
  enabled?: boolean | null;
  minViewSeconds?: number | null;
  viewCompletionRatio?: number | null;
  minImageDetailViewSeconds?: number | null;
  minDerivedLikeSessionSeconds?: number | null;
  sessionIdleTimeoutSec?: number | null;
  dwellPositiveSec?: number | null;
}

export interface UserVideosPreferences {
  includeCompilationGroups?: boolean | null;
}

export interface UserPlaybackPreferences {
  skipSeconds?: number | null;
}

export interface MeResponse {
  user: {
    id: string;
    username: string;
    roles?: string[];
    kind?: AuthUserKind;
    isSystem?: boolean;
    hasPassword?: boolean;
    uiPreferences?: UserUiPreferences | null;
  };
  permissions: string[];
  readGrantedEntityKinds?: string[];
}

export interface InterfaceConfig {
  language?: string;
  menuItems: string[];
  handyConnectionEnabled: boolean;
  handyKey?: string;
  defaultDurationForImages?: number;
  disableDropdownCreatePerformer: boolean;
  disableDropdownCreateStudio: boolean;
  disableDropdownCreateTag: boolean;
}

export type CustomFieldEntityType =
  | "video"
  | "audio"
  | "text"
  | "performer"
  | "tag"
  | "studio"
  | "gallery"
  | "image"
  | "group"
  | "face";
export type CustomFieldType =
  | "text"
  | "longText"
  | "number"
  | "boolean"
  | "date"
  | "timestamp"
  | "duration"
  | "percent"
  | "url"
  | "enum"
  | "json"
  | "tag"
  | "performer"
  | "studio"
  | "video"
  | "gallery"
  | "image"
  | "group";
export type CustomFieldJsonPathType = Extract<CustomFieldType, "text" | "number" | "boolean">;

export interface CustomFieldJsonPathDefinition {
  path: string;
  label: string;
  type: CustomFieldJsonPathType;
  filterable: boolean;
  sortable: boolean;
}

export interface CustomFieldDefinition {
  id?: number;
  key: string;
  label: string;
  type: CustomFieldType;
  entityTypes: CustomFieldEntityType[];
  options: string[];
  filterable: boolean;
  sortable: boolean;
  isMultiValue?: boolean;
  jsonPaths?: CustomFieldJsonPathDefinition[];
  displayOrder?: number;
  createdAt?: string;
  updatedAt?: string;
}

export interface CustomFieldDefinitionCreate {
  key?: string;
  label: string;
  type: CustomFieldType;
  entityTypes: CustomFieldEntityType[];
  options: string[];
  filterable: boolean;
  sortable: boolean;
  isMultiValue?: boolean;
  jsonPaths?: CustomFieldJsonPathDefinition[];
  displayOrder?: number | null;
}

export interface CustomFieldDefinitionUpdate {
  key?: string;
  label?: string;
  type?: CustomFieldType;
  entityTypes?: CustomFieldEntityType[];
  options?: string[];
  filterable?: boolean;
  sortable?: boolean;
  isMultiValue?: boolean;
  jsonPaths?: CustomFieldJsonPathDefinition[];
  displayOrder?: number | null;
}

export interface UiConfig {
  title?: string;
  faviconPath?: string;
  logoPath?: string;
  troubleshootingModeEnabled: boolean;
  /** Hides adult-oriented fields and features in the interface. */
  sfwMode?: boolean;
  abbreviateCounters: boolean;
  ratingSystemOptions: RatingSystemOptions;
  showStudioAsText: boolean;
  customCss?: string;
  customJs?: string;
  enableCSSCustomization: boolean;
  enableJSCustomization: boolean;
  customLocalesPath?: string;
  autostartVideo: boolean;
  autostartVideoOnPlaySelected: boolean;
  autoplayOnListClick: boolean;
  maxLoopDuration: number;
  alwaysResumeOnPlayback: boolean;
  playerVideoStartPercent: number;
  playerVideoStartMinDuration: number;
  continuePlaylistDefault: boolean;
  showAbLoopControls: boolean;
  /** Shows the row of sprite thumbnails under the video detail player. */
  showScrubberSprites: boolean;
  /** Typing a search switches a list to relevance order. */
  sortSearchesByRelevance: boolean;
  soundOnPreview: boolean;
  previewSegmentDuration: number;
  previewSegments: number;
  previewExcludeStart: string;
  previewExcludeEnd: string;
  wallShowTitle: boolean;
  wallPlayback: number;
  wallPreviewType: string;
  imageObjectFit: string;
  videoObjectFit: string;
  feedVideoSource: string;
  feedVideoSound: boolean;
  feedVideoStartPercent: number;
  feedVideoStartMinDuration: number;
  deleteFileDefault: boolean;
  slideshowDelay: number;
  noBrowser: boolean;
  notificationsEnabled: boolean;
  keybindingOverrides: Record<string, string>;
}

export interface SecurityConfig {
  enabled: boolean;
  username?: string;
  allowAnonymousShareLinks: boolean;
  knownProxies: string[];
  trustedHosts: string[];
  newPassword?: string;
}

export interface MetadataServer {
  endpoint: string;
  apiKey: string;
  name: string;
  maxRequestsPerMinute: number;
  /** The User-Agent sent to this server; empty sends Cove's own. */
  userAgent?: string;
}

export interface IdentifyDefaultsConfig {
  createTags: boolean;
  createPerformers: boolean;
  createStudios: boolean;
  markOrganized: boolean;
  /** Percent. A candidate at or above it is applied without a person looking. */
  autoApplyMinConfidence: number;
  /** What happens when several servers hold the same scene. */
  multipleServers: "first" | "fill-gaps" | "merge";
}

export interface MetadataBatchDefaultsConfig {
  refreshAlreadyTagged: boolean;
  createParentStudios: boolean;
  excludeFields: string[];
}

export interface ScrapeApplyDefaultsConfig {
  createMissingTags: boolean;
  createMissingPerformers: boolean;
  createMissingStudio: boolean;
  markOrganized: boolean;
  hydratePerformers: boolean;
}

export interface ScraperPreference {
  entityType?: string;
  site: string;
  scraperId: string;
}

export interface ScrapingConfig {
  scraperDirectories: string[];
  metadataServers: MetadataServer[];
  scraperPreferences: ScraperPreference[];
  identifyDefaults: IdentifyDefaultsConfig;
  scrapeApplyDefaults?: ScrapeApplyDefaultsConfig;
  metadataBatchDefaults: MetadataBatchDefaultsConfig;
}

export interface CoveConfig {
  covePaths: CovePathConfig[];
  downloaderPathOverrides: DownloaderPathOverrideConfig[];
  downloaderSiteCredentials: DownloaderSiteCredentialConfig[];
  generatedPath?: string;
  cachePath?: string;
  host: string;
  port: number;
  /** Memory the managed database keeps for caching, in MB; applied on restart. */
  databaseCacheMb?: number;
  visualSearchMemoryMb?: number;
  visualSearchMemoryLimitMb?: number;
  /** How long the browser waits for a normal request, in seconds; 0 means no limit. */
  requestTimeoutSeconds?: number;
  maxParallelTasks: number;
  maxConcurrentDownloads: number;
  maxDownloadHeight: number;
  calculateMd5: boolean;
  videoExtensions: string[];
  imageExtensions: string[];
  galleryExtensions: string[];
  audioExtensions: string[];
  textExtensions: string[];
  excludePatterns: string[];
  excludeImagePatterns: string[];
  excludeGalleryPatterns: string[];
  createGalleriesFromFolders: boolean;
  updateVideoDetailsAfterUpgrade: boolean;
  writeImageThumbnails: boolean;
  createImageClipsFromVideos: boolean;
  galleryCoverRegex: string;
  deleteGeneratedDefault: boolean;
  maxStreamingTranscodeSize: number;
  // Unified hardware acceleration: "off" | "auto" | "nvenc" | "qsv" | "vaapi" | "amf" | "videotoolbox".
  hardwareAcceleration: string;
  hardwareEncodeSessionLimit: number;
  ffmpegInputArgs?: string;
  ffmpegOutputArgs?: string;
  previewPreset: string;
  previewAudio: string;
  logLevel: string;
  /** Read-only: the server ignores changes to the ffmpeg and ffprobe paths. */
  ffmpegPath?: string;
  ffprobePath?: string;
  interface: InterfaceConfig;
  ui: UiConfig;
  security: SecurityConfig;
  scraping: ScrapingConfig;
  customFieldDefinitions: CustomFieldDefinition[];
  /** File Health settings; changed only through the File Health settings endpoint. */
  fileHealth?: FileHealthConfig | null;
}

/** Verified ffmpeg hardware capabilities reported by the server (GET /system/ffmpeg-capabilities). */
export interface FfmpegCapabilities {
  ffmpegFound: boolean;
  ffmpegPath?: string | null;
  /** Accelerators whose H.264 encoder is built in AND passed a real test-encode: nvenc/qsv/vaapi/amf/videotoolbox. */
  accelerators: string[];
  /** Informational `ffmpeg -hwaccels` decode methods. */
  decoders: string[];
  probedAtUtc: string;
}

export interface CovePathConfig {
  path: string;
  excludeVideo: boolean;
  excludeImage: boolean;
  excludeAudio: boolean;
  excludeText: boolean;
  /** On a drive that is often disconnected; File Health does not report it while it cannot be reached. */
  mayBeOffline?: boolean;
}

export interface DownloaderPathOverrideConfig {
  downloaderId: string;
  site?: string;
  path: string;
}

export interface DownloaderSiteCredentialConfig {
  id: string;
  site: string;
  username: string;
  /** Write-only: the API never returns stored passwords. Leave unset to keep the saved password. */
  password?: string;
  hasPassword: boolean;
}

export interface JobInfo {
  id: string;
  type: string;
  description: string;
  status: "pending" | "running" | "completed" | "failed" | "cancelled";
  progress: number;
  subTask?: string;
  startedAt: string;
  completedAt?: string;
  error?: string;
  unitsTotal?: number;
  unitsCompleted?: number;
  unitsSucceeded?: number;
  unitsFailed?: number;
  unitsSkipped?: number;
  summary?: string;
  /** Server-computed estimate of seconds remaining (null when unknown/stalled). */
  etaSeconds?: number | null;
  /** UTC timestamp the ETA was computed at, so the client can count it down smoothly. */
  updatedAt?: string | null;
  /** Internal application route for durable job output. */
  resultUrl?: string | null;
  /** Finished jobs only: whether the job can be started again with the request that started it. */
  canRetry?: boolean;
}

/** The API request that started a finished job. */
export interface JobRetryRequest {
  method: string;
  path: string;
  body?: string | null;
}

export interface SortClause {
  key: string;
  direction: "asc" | "desc";
}

export interface FindFilter {
  q?: string;
  page?: number;
  perPage?: number;
  sort?: string;
  direction?: "asc" | "desc";
  sorts?: SortClause[];
  seed?: number;
  /** Return the page without counting every match; the list then reports `UNCOUNTED_TOTAL`. */
  skipCount?: boolean;
}

/** The `totalCount` a list reports when `skipCount` left it uncounted. */
export const UNCOUNTED_TOTAL = -1;

export interface RelatedFilterCriterion<TObjectFilter = Record<string, unknown>> {
  findFilter?: Pick<FindFilter, "q">;
  objectFilter?: TObjectFilter;
  mode?: "atLeastOne" | "every" | "none";
  conditionOperator?: "and" | "or";
  /** Legacy negative mode retained when loading older saved filters. */
  exclude?: boolean;
  ageAtHostDateCriterion?: IntCriterion;
  performerIdsCriterion?: MultiIdCriterion;
  performerOccurrenceTagsCriterion?: MultiIdCriterion;
  /** Client-only label retained with a saved-filter snapshot for a readable chip summary. */
  _savedFilterName?: string;
  /** Client-only marker for an explicit existence check with no nested conditions. */
  _matchAll?: boolean;
}

export type FilterExpressionNode<TFilter = Record<string, unknown>> =
  | { filter: TFilter; group?: never }
  | { group: FilterExpression<TFilter>; filter?: never };

export interface FilterExpression<TFilter = Record<string, unknown>> {
  operator: "AND" | "OR" | "JUST_ONE" | "NOT";
  relatedScope?: {
    filterKey: string;
    matchMode: "reuse" | "distinct";
  };
  /** Legacy marker accepted when opening older URLs and saved filters. */
  distinctRelatedMatches?: boolean;
  children: FilterExpressionNode<TFilter>[];
}

export interface SavedFilter {
  id: number;
  mode: string;
  name: string;
  findFilter?: string;
  objectFilter?: string;
  uiOptions?: string;
}

export interface SavedFilterUIOptions {
  displayMode?: string;
  zoomLevel?: number;
  [key: string]: unknown;
}

export interface SavedFilterCreate {
  mode: string;
  name: string;
  findFilter?: string;
  objectFilter?: string;
  uiOptions?: string;
}

export interface SavedFilterUpdate {
  mode?: string;
  name?: string;
  findFilter?: string;
  objectFilter?: string;
  uiOptions?: string;
}

export interface ScraperSummary {
  id: string;
  name: string;
  entityType: string;
  supportedScrapes: string[];
  urls: string[];
  sourcePath: string;
  preferenceSites?: string[] | null;
}

export interface ScrapeAttempt {
  id: string;
  scraperId: string;
  entityType: string;
  entityId?: number | null;
  inputKind: string;
  inputJson?: string | null;
  resultJson?: string | null;
  candidateResultsJson?: string | null;
  entitySnapshotJson?: string | null;
  status: string;
  error?: string | null;
  createdAt: string;
  appliedAt?: string | null;
}

export interface CreateScrapeAttemptRequest {
  scraperId: string;
  entityType: string;
  entityId?: number;
  inputKind: string;
  url?: string;
  name?: string;
  fragment?: Record<string, unknown>;
}

export type ScrapeCollectionItemAction = "include" | "create" | "exclude";

export interface ScrapeCollectionItemSelection {
  name: string;
  action: ScrapeCollectionItemAction;
}

/** Single values a person typed in a match's review, saved with it. An empty text clears the field. */
export interface VideoReviewEdits {
  title?: string;
  code?: string;
  details?: string;
  director?: string;
  date?: string;
  productionDate?: string;
  studioId?: number;
  /** Clears "date", "productionDate" or "studioId". */
  clearFields?: string[];
  /** Custom field values by key; null clears one, and a field that is not listed keeps its value. */
  customFields?: Record<string, unknown>;
}

export interface ApplyVideoScrapeAttemptRequest {
  replaceFields?: string[];
  collectionModes?: Record<string, string>;
  createMissingTags?: boolean;
  createMissingPerformers?: boolean;
  createMissingStudio?: boolean;
  markOrganized?: boolean;
  hydratePerformers?: boolean;
  selectedCandidateIndex?: number;
  tagSelections?: ScrapeCollectionItemSelection[];
  performerSelections?: ScrapeCollectionItemSelection[];
  addedTagIds?: number[];
  removedTagIds?: number[];
  addedPerformerIds?: number[];
  removedPerformerIds?: number[];
  /** A library studio linked to the scraped one for this video alone, set in its place. */
  linkedStudioId?: number;
  edits?: VideoReviewEdits;
}

export type ApplyScrapeAttemptRequest = ApplyVideoScrapeAttemptRequest;

export interface ResolveScrapeRelationsRequest {
  performers: string[];
  tags: string[];
  studios?: string[];
}

// One entry per requested name that matched an existing entity. matchedName is the existing
// entity's primary name — it differs from input when the match was via an alias.
export interface ScrapeRelationMatch {
  input: string;
  matchedName: string;
}

export interface ResolveScrapeRelationsResult {
  performers: ScrapeRelationMatch[];
  tags: ScrapeRelationMatch[];
  // Absent from a server that predates studio lookups.
  studios?: ScrapeRelationMatch[];
}

export interface DownloaderDescriptor {
  id: string;
  name: string;
  supportedEntity: string;
  supportedUrlPatterns: string[];
  capabilities: string[];
}

export interface DownloaderQualityOption {
  id: string;
  label: string;
  description?: string;
  width?: number;
  height?: number;
}

export interface DownloaderMatch {
  downloaderId: string;
  downloaderName: string;
  supportedEntity: string;
  normalizedUrl: string;
  label?: string;
  qualityOptions: DownloaderQualityOption[];
  sourceUrl?: string | null;
}

export interface DownloaderMatchRequest {
  url: string;
}

export interface DownloaderPreflightRequest {
  url: string;
  entity: string;
  entityId?: number;
}

export interface DownloaderPreflightResponse {
  isDuplicate: boolean;
  duplicateReason?: string;
}

export interface DownloaderStartRequest {
  downloaderId: string;
  url: string;
  entity: string;
  entityId?: number;
  qualityId?: string;
  autoApplyMetadata?: boolean;
  allowDuplicateDownload?: boolean;
  sourceUrl?: string;
  createMissingTags?: boolean;
  createMissingPerformers?: boolean;
  createMissingStudio?: boolean;
  markOrganized?: boolean;
  hydratePerformers?: boolean;
}

export interface DownloaderBatchGenerateOptions {
  thumbnails?: boolean;
  previews?: boolean;
  sprites?: boolean;
  phashes?: boolean;
  md5?: boolean;
  imageThumbnails?: boolean;
  imagePhashes?: boolean;
  overwrite?: boolean;
  videoIds?: number[];
  paths?: string[];
}

export interface DownloaderBatchItem {
  downloaderId?: string;
  url: string;
  entity: string;
  entityId?: number;
  qualityId?: string;
  sourceUrl?: string;
  label?: string;
  title?: string;
  createEntityIfMissing?: boolean;
  autoApplyMetadata?: boolean;
  createMissingTags?: boolean;
  createMissingPerformers?: boolean;
  createMissingStudio?: boolean;
  markOrganized?: boolean;
  hydratePerformers?: boolean;
  galleryIds?: number[];
  groupIds?: VideoGroupInput[];
}

export interface DownloaderBatchFollowUp {
  scrapeVideos?: boolean;
  allowDuplicateDownloads?: boolean;
  generate?: DownloaderBatchGenerateOptions;
}

export interface DownloaderBatchStartRequest {
  items: DownloaderBatchItem[];
  followUp?: DownloaderBatchFollowUp;
  preflightBeforeQueue?: boolean;
}

export interface DownloaderBatchIssue {
  kind: "skipped" | "failed";
  label: string;
  reason: string;
}

export interface DownloaderBatchStartResponse {
  jobId: string;
  queuedCount: number;
  issues?: DownloaderBatchIssue[];
}

export interface MetadataServerValidationResult {
  valid: boolean;
  status: string;
  username?: string;
}

export interface MetadataServerPerformerMatch {
  endpoint: string;
  serverName: string;
  /** The configured name of the server, as the server sends it. */
  metadataServerName?: string;
  id: string;
  name: string;
  disambiguation?: string;
  gender?: string;
  birthDate?: string;
  country?: string;
  imageUrl?: string;
  /** Every image the source has for the performer, in its order; candidates to pick from, one is stored. */
  imageUrls?: string[];
  deleted: boolean;
  mergedIntoId?: string;
  aliases: string[];
  urls: string[];
  /** 0 to 1; present when the record came from Research. */
  confidence?: number;
  signals?: MatchSignal[];
  /** A person marked this record as not this performer. */
  rejected?: boolean;
  /** The same performer's records on other servers. */
  alsoOn?: MatchServerRecord[];
}

export interface MetadataServerPerformerImportRequest {
  endpoint: string;
  performerId: string;
  fieldStrategies?: Record<string, "ignore" | "merge" | "overwrite">;
  /** The source image to store; must be one of the performer's images at the source. Defaults to the first. */
  imageUrl?: string;
  /** The same performer's records on other servers, added the way a Research run adds them. */
  alsoOn?: MatchServerRecord[];
}

export interface MetadataServerFindByIdsRequest {
  endpoint: string;
  ids: string[];
}

export interface MetadataServerPerformerBatchTagRequest {
  /** One server. A Research run names its servers in `sources` instead. */
  endpoint?: string;
  /** Servers by endpoint or name, in order of preference; every configured server when empty. */
  sources?: string[];
  /** Percent a candidate has to reach to be applied; the configured default when absent. */
  minConfidence?: number;
  ids?: number[];
  filter?: PerformerFilterCriteria;
  selectAll?: boolean;
  refreshAlreadyTagged?: boolean;
  excludeFields?: string[];
}

export interface MetadataServerStudioMatch {
  endpoint: string;
  serverName: string;
  /** The configured name of the server, as the server sends it. */
  metadataServerName?: string;
  id: string;
  name: string;
  imageUrl?: string;
  aliases: string[];
  urls: string[];
  parentName?: string;
  /** 0 to 1; present when the record came from Research. */
  confidence?: number;
  signals?: MatchSignal[];
  /** A person marked this record as not this studio. */
  rejected?: boolean;
  /** The same studio's records on other servers. */
  alsoOn?: MatchServerRecord[];
}

export interface MetadataServerStudioImportRequest {
  endpoint: string;
  studioId: string;
  fieldStrategies?: Record<string, string>;
  /** The same studio's records on other servers, added the way a Research run adds them. */
  alsoOn?: MatchServerRecord[];
}

export interface MetadataServerStudioBatchTagRequest {
  /** One server. A Research run names its servers in `sources` instead. */
  endpoint?: string;
  /** Servers by endpoint or name, in order of preference; every configured server when empty. */
  sources?: string[];
  /** Percent a candidate has to reach to be applied; the configured default when absent. */
  minConfidence?: number;
  ids?: number[];
  filter?: StudioFilterCriteria;
  selectAll?: boolean;
  refreshAlreadyTagged?: boolean;
  excludeFields?: string[];
  createParentStudios?: boolean;
}

export interface MetadataServerTagMatch {
  endpoint: string;
  metadataServerName: string;
  id: string;
  name: string;
  description?: string;
  aliases: string[];
  /** 0 to 1; present when the record came from Research. */
  confidence?: number;
  signals?: MatchSignal[];
  /** A person marked this record as not this tag. */
  rejected?: boolean;
  /** The same tag's records on other servers. */
  alsoOn?: MatchServerRecord[];
}

export interface MetadataServerTagImportRequest {
  endpoint: string;
  tagId: string;
  /** The same tag's records on other servers, added the way a Research run adds them. */
  alsoOn?: MatchServerRecord[];
}

export interface MetadataServerTagBatchTagRequest {
  /** One server. A Research run names its servers in `sources` instead. */
  endpoint?: string;
  /** Servers by endpoint or name, in order of preference; every configured server when empty. */
  sources?: string[];
  /** Percent a candidate has to reach to be applied; the configured default when absent. */
  minConfidence?: number;
  ids?: number[];
  filter?: TagFilterCriteria;
  selectAll?: boolean;
  refreshAlreadyTagged?: boolean;
  excludeFields?: string[];
}

export interface MetadataServerEntityCandidate {
  remoteId: string;
  name: string;
  existsLocally: boolean;
  localId?: number;
  disambiguation?: string;
  // Performer candidates only: the remote gender as the metadata server spells it (e.g. TRANSGENDER_FEMALE).
  gender?: string;
  // The library entity's own name when existsLocally; differs from name for a remote-id or alias match.
  localName?: string | null;
}

export interface MetadataServerVideoEntityOverride {
  remoteId: string;
  name: string;
  action: string;
  localId?: number;
}

export interface MetadataServerVideoMatch {
  endpoint: string;
  serverName: string;
  id: string;
  title?: string;
  code?: string;
  date?: string;
  productionDate?: string;
  director?: string;
  details?: string;
  studioName?: string;
  imageUrl?: string;
  duration?: number;
  performerNames: string[];
  tagNames: string[];
  urls: string[];
  fingerprintAlgorithms: string[];
  matchCount: number;
  fingerprints: MetadataServerFingerprint[];
  studioCandidate?: MetadataServerEntityCandidate;
  performerCandidates: MetadataServerEntityCandidate[];
  tagCandidates: MetadataServerEntityCandidate[];
  /** 0 to 1: how sure Cove is that this is the video. Absent when the candidate was not scored. */
  confidence?: number;
  /** The evidence behind the confidence, strongest first. */
  signals?: MatchSignal[];
  /** The user has said this is not the video. */
  rejected?: boolean;
  /** The same scene's records on other servers. */
  alsoOn?: MatchServerRecord[];
  /** Records the video is linked to that the evidence says are another scene; applying this one takes their place. */
  replacesLinks?: MatchServerRecord[];
}

/** One server's record of a scene. */
export interface MatchServerRecord {
  endpoint: string;
  serverName: string;
  remoteId: string;
  confidence?: number;
}

/** What Research finds for one video right now; nothing is applied or stored. */
export interface VideoResearchPreview {
  /** 0 to 1: the confidence at which a run applies a candidate. */
  threshold: number;
  /** Each scene once, best first. */
  candidates: MetadataServerVideoMatch[];
  /** Servers that could not be asked. */
  sourceErrors: { source: string; message: string }[];
}

/** What Research finds right now for one performer, studio or tag; nothing is applied or stored. */
export interface EntityResearchPreview<TMatch> {
  /** 0 to 1: the confidence at which a run applies a candidate. */
  threshold: number;
  /** Each record once, best first. */
  candidates: TMatch[];
  /** Servers that could not be asked. */
  sourceErrors: { source: string; message: string }[];
}

export interface EntityMatchResultCandidate {
  endpoint: string;
  sourceName: string;
  id: string;
  name: string;
  disambiguation?: string;
  confidence: number;
  signals: MatchSignal[];
}

/** What the last Research run found for one performer, studio or tag. */
export interface EntityMatchResult {
  entityType: "performer" | "studio" | "tag";
  entityId: number;
  runId: string;
  evaluatedAt: string;
  outcome: string;
  bestConfidence?: number;
  threshold: number;
  appliedSource?: string;
  appliedRemoteId?: string;
  error?: string;
  candidates: EntityMatchResultCandidate[];
}

export interface EntityResearchQueued {
  jobId: string;
  runId: string;
  itemCount: number;
}

export interface MatchSignal {
  key: string;
  label: string;
  detail?: string;
  /** Positive supports the match, negative counts against it. */
  weight: number;
}

export interface MetadataServerFingerprint {
  algorithm: string;
  hash: string;
  duration?: number;
  submissions?: number;
}

export type VideoMatchOutcome =
  | "Applied"
  | "WouldApply"
  | "BelowThreshold"
  | "LinkQuestioned"
  | "NoCandidates"
  | "Failed";

export interface VideoMatchResultCandidate {
  endpoint: string;
  sourceName: string;
  id: string;
  title?: string;
  studioName?: string;
  date?: string;
  confidence: number;
  signals: MatchSignal[];
  /** When it was last checked, if the result's own run did not check it again. */
  foundAt?: string;
  /** Marked as not a match since the run. */
  rejected?: boolean;
  /** The video is linked to this record now. */
  linked?: boolean;
  /** The questioned links it takes the place of; absent when that is not known or would remove another link. */
  replacesLinks?: MatchServerRecord[];
}

/** How many of a list's videos have a stored Research result of one kind. */
export interface ResearchBin {
  outcome: string;
  /** How sure the best match is: the lowest whole percent of the range. Absent without a confidence. */
  fromPercent?: number;
  count: number;
}

export interface VideoResearchScopeRequest extends VideoFilteredQueryRequest {
  endpoints: string[];
  withoutResult: boolean;
}

export interface VideoResearchScope {
  /** Linked to none of the servers asked. */
  videoIds: number[];
  linkedVideoIds: number[];
}

/** The stored result an import was reviewed from; the server refuses the import when it is out of date. */
export interface ReviewedResearch {
  runId: string;
  records: { endpoint: string; remoteId: string; title?: string; studioName?: string; date?: string }[];
}

/** What the last Research run found for one video. */
export interface VideoMatchResult {
  videoId: number;
  runId: string;
  evaluatedAt: string;
  outcome: string;
  runOutcome?: string;
  bestConfidence?: number;
  threshold: number;
  appliedSource?: string;
  appliedRemoteId?: string;
  /** What went wrong in the latest run, also when an earlier outcome stands because of it. */
  error?: string;
  candidates: VideoMatchResultCandidate[];
  /**
   * The best match's records in the run's order of preference: the first that reaches a threshold is the
   * one to apply there. Absent when the run left no such choice.
   */
  records?: MatchServerRecord[];
}

/**
 * How a candidate cover compares with the one the video already carries, judged by perceptual hash
 * rather than by URL. `same`: the same picture, nothing to gain. `upgrade`: the same picture, but
 * larger. `differs`: a genuine choice. `unavailable`: one of the two could not be read.
 */
export type VideoCoverComparisonVerdict = "same" | "upgrade" | "differs" | "unavailable";

export interface VideoCoverImage {
  width: number;
  height: number;
  byteSize: number;
}

export interface VideoCoverComparison {
  verdict: VideoCoverComparisonVerdict;
  distance?: number | null;
  current?: VideoCoverImage | null;
  candidate?: VideoCoverImage | null;
}

export interface MetadataServerVideoImportRequest {
  endpoint: string;
  videoId: string;
  /** The same scene's records on other servers, linked and used as the "several servers" setting says. */
  sameSceneOn?: MatchServerRecord[];
  /** Links to another scene that this record takes the place of; removed once it is applied. */
  replacesLinks?: MatchServerRecord[];
  setCoverImage?: boolean;
  // When true, replace even an explicitly set cover; otherwise only an auto-generated frame is replaced.
  overwriteExplicitCover?: boolean;
  setTags?: boolean;
  setPerformers?: boolean;
  setStudio?: boolean;
  onlyExistingTags?: boolean;
  onlyExistingPerformers?: boolean;
  onlyExistingStudio?: boolean;
  markOrganized?: boolean;
  // Remote genders to keep, as the metadata server spells them. Omitted means no gender filter.
  performerGenders?: string[];
  excludedTagNames?: string[];
  excludedPerformerNames?: string[];
  studioOverride?: MetadataServerVideoEntityOverride;
  performerOverrides?: MetadataServerVideoEntityOverride[];
  tagOverrides?: MetadataServerVideoEntityOverride[];
  fieldStrategies?: Record<string, "ignore" | "merge" | "overwrite">;
  // Hand edits made in the review, as the edit form would make them: library ids added through search
  // and current ids taken off. Applied after the import, whatever the collection modes.
  addedTagIds?: number[];
  removedTagIds?: number[];
  addedPerformerIds?: number[];
  removedPerformerIds?: number[];
  /** Set for a stored Research result: the import is refused when the result or its record has changed. */
  reviewed?: ReviewedResearch;
  edits?: VideoReviewEdits;
}

// ===== Filter Criteria =====

export type CriterionModifier =
  | "EQUALS"
  | "NOT_EQUALS"
  | "GREATER_THAN"
  | "LESS_THAN"
  | "INCLUDES"
  | "EXCLUDES"
  | "INCLUDES_ALL"
  | "EXCLUDES_ALL"
  | "IS_NULL"
  | "NOT_NULL"
  | "BETWEEN"
  | "NOT_BETWEEN"
  | "MATCHES_REGEX"
  | "NOT_MATCHES_REGEX"
  | "UNDER_PATH"
  | "NOT_UNDER_PATH";

export interface IntCriterion {
  value: number;
  value2?: number;
  modifier: CriterionModifier;
}

export interface CountryCriterion extends StringCriterion {
  values?: string[] | null;
}

export interface StringCriterion {
  value: string;
  modifier: CriterionModifier;
}

export interface CustomFieldCriterion extends StringCriterion {
  key: string;
  type?: CustomFieldType;
  jsonPath?: string;
  value2?: string;
  displayValue?: string;
  displayValue2?: string;
}

export interface BoolCriterion {
  value: boolean;
}

export interface MultiIdCriterion {
  value: number[];
  modifier: CriterionModifier;
  excludes?: number[];
  requiredIds?: number[];
  requiredIdsDepth?: number;
  depth?: number;
}

export interface DateCriterion {
  value: string;
  value2?: string;
  modifier: CriterionModifier;
}

export interface TimestampCriterion {
  value: string;
  value2?: string;
  modifier: CriterionModifier;
}

export interface TagDurationClause {
  tagId?: number;
  value?: number;
  value2?: number;
  modifier: CriterionModifier;
  unit?: "seconds" | "percent";
  contextMode?: "any" | "host" | "context";
  contextType?: string;
}

export interface TagDurationCriterion extends TagDurationClause {
  clauses?: TagDurationClause[];
  _names?: Record<string, string>;
}

/** State of an item's latest AI run for a source. "inProgress" covers pending and running runs. */
export type AiAnalysisState = "neverRun" | "completed" | "failed" | "cancelled" | "inProgress";

export interface AiAnalysisCriterion {
  /** AI run source such as "ext:ai.core"; omitted means every source together. */
  sourceKey?: string;
  /** States of the latest run, OR-ed. */
  states?: AiAnalysisState[];
  /** Models matched against every completed run of the source. */
  modelKeys?: string[];
  modelModifier?: "INCLUDES" | "EXCLUDES";
  /** When the item was last analysed to completion; IS_NULL matches items never analysed to completion. */
  analysedAtCriterion?: TimestampCriterion;
  /** Client-only: the source was preselected because it was the only one, so summaries leave it out. */
  _singleSource?: boolean;
}

export interface AiRunSourceFacet {
  sourceKey: string;
  runCount: number;
}

export interface AiRunModelFacet {
  key: string;
  name?: string | null;
}

export interface AiRunFacets {
  sources: AiRunSourceFacet[];
  models?: AiRunModelFacet[] | null;
}

export type FingerprintAlgorithm = "md5" | "oshash" | "phash";

export interface FingerprintCriterion {
  type: FingerprintAlgorithm;
  value: string;
  modifier: CriterionModifier;
}

export interface VideoFilterCriteria {
  ids?: number[];
  title?: string;
  code?: string;
  path?: string;
  organized?: boolean;
  isVr?: boolean;
  includeCompilationGroups?: boolean;
  studioId?: number;
  groupId?: number;
  tagIds?: number[];
  performerIds?: number[];
  ratingCriterion?: IntCriterion;
  lastRatedAtCriterion?: TimestampCriterion;
  likeCounterCriterion?: IntCriterion;
  likedAtCriterion?: TimestampCriterion;
  favoriteCriterion?: BoolCriterion;
  saveForLaterCriterion?: BoolCriterion;
  durationCriterion?: IntCriterion;
  resolutionCriterion?: IntCriterion;
  playCountCriterion?: IntCriterion;
  performerCountCriterion?: IntCriterion;
  tagsCriterion?: MultiIdCriterion;
  tagDurationCriterion?: TagDurationCriterion;
  aiAnalysisCriterion?: AiAnalysisCriterion;
  performersCriterion?: MultiIdCriterion;
  studiosCriterion?: MultiIdCriterion;
  groupsCriterion?: MultiIdCriterion;
  organizedCriterion?: BoolCriterion;
  isVrCriterion?: BoolCriterion;
  vrProjectionCriterion?: StringCriterion;
  vrStereoModeCriterion?: StringCriterion;
  vrFieldOfViewCriterion?: IntCriterion;
  vrLayoutSetCriterion?: BoolCriterion;
  hasSegmentsCriterion?: BoolCriterion;
  pathCriterion?: StringCriterion;
  fingerprintCriterion?: FingerprintCriterion;
  hashCriterion?: StringCriterion;
  checksumCriterion?: StringCriterion;
  duplicatedPhashCriterion?: BoolCriterion;
  duplicatedTitleCriterion?: BoolCriterion;
  duplicatedRemoteIdCriterion?: BoolCriterion;
  researchOutcomeCriterion?: StringCriterion;
  /** Whole percent, as shown beside the best candidate. */
  researchConfidenceCriterion?: IntCriterion;
  /** Whether the last Research run left a match for a person to decide on. */
  researchWaitingCriterion?: BoolCriterion;
  urlCriterion?: StringCriterion;
  dateCriterion?: DateCriterion;
  productionDateCriterion?: DateCriterion;
  createdAtCriterion?: TimestampCriterion;
  updatedAtCriterion?: TimestampCriterion;
  performerFavoriteCriterion?: BoolCriterion;
  videoCodecCriterion?: StringCriterion;
  audioCodecCriterion?: StringCriterion;
  frameRateCriterion?: IntCriterion;
  bitrateInterval?: IntCriterion;
  fileCountCriterion?: IntCriterion;
  fileSizeCriterion?: IntCriterion;
  remoteIdCriterion?: StringCriterion;
  remoteIdValueCriterion?: StringCriterion;
  remoteIdCountCriterion?: IntCriterion;
  isMissingCriterion?: BoolCriterion;
  duplicatedCriterion?: StringCriterion;
  titleCriterion?: StringCriterion;
  codeCriterion?: StringCriterion;
  detailsCriterion?: StringCriterion;
  directorCriterion?: StringCriterion;
  tagCountCriterion?: IntCriterion;
  resumeTimeCriterion?: IntCriterion;
  playDurationCriterion?: IntCriterion;
  lastPlayedAtCriterion?: TimestampCriterion;
  galleriesCriterion?: MultiIdCriterion;
  performerTagsCriterion?: MultiIdCriterion;
  performerAgeCriterion?: IntCriterion;
  performerFilterCriterion?: RelatedFilterCriterion<PerformerFilterCriteria>;
  /** Matches by the video's segments; the segment filter applies as on the Segments page, except its host fields. */
  segmentFilterCriterion?: RelatedFilterCriterion<
    Pick<
      SegmentFilterCriteria,
      | "sourceKeyCriterion"
      | "kindCriterion"
      | "tagsCriterion"
      | "performersCriterion"
      | "confidenceCriterion"
      | "durationCriterion"
    >
  >;
  captionsCriterion?: StringCriterion;
  orientationCriterion?: StringCriterion;
  customFieldCriterion?: CustomFieldCriterion;
  customFieldCriteria?: CustomFieldCriterion[];
  extensionCriteria?: ExtensionFilterCriterion[];
}

export interface VideoAggregate {
  count: number;
  duration: number;
  fileSize: number;
}

export interface PerformerFilterCriteria {
  name?: string;
  /** The outcome of the last Research run: one of VideoMatchOutcome. */
  researchOutcomeCriterion?: StringCriterion;
  favorite?: boolean;
  rating?: number;
  tagIds?: number[];
  nameCriterion?: StringCriterion;
  ratingCriterion?: IntCriterion;
  lastRatedAtCriterion?: TimestampCriterion;
  ageCriterion?: IntCriterion;
  genderCriterion?: StringCriterion;
  ethnicityCriterion?: StringCriterion;
  countryCriterion?: CountryCriterion;
  favoriteCriterion?: BoolCriterion;
  saveForLaterCriterion?: BoolCriterion;
  tagsCriterion?: MultiIdCriterion;
  studiosCriterion?: MultiIdCriterion;
  videoCountCriterion?: IntCriterion;
  audioCountCriterion?: IntCriterion;
  textCountCriterion?: IntCriterion;
  studioCountCriterion?: IntCriterion;
  imageCountCriterion?: IntCriterion;
  galleryCountCriterion?: IntCriterion;
  faceCountCriterion?: IntCriterion;
  birthdateCriterion?: DateCriterion;
  createdAtCriterion?: TimestampCriterion;
  updatedAtCriterion?: TimestampCriterion;
  pathCriterion?: StringCriterion;
  urlCriterion?: StringCriterion;
  weightCriterion?: IntCriterion;
  heightCriterion?: IntCriterion;
  isMissingCriterion?: BoolCriterion;
  /** Whether the performer has a stored image or an image override. */
  hasImageCriterion?: BoolCriterion;
  remoteIdCriterion?: StringCriterion;
  remoteIdValueCriterion?: StringCriterion;
  remoteIdCountCriterion?: IntCriterion;
  disambiguationCriterion?: StringCriterion;
  detailsCriterion?: StringCriterion;
  eyeColorCriterion?: StringCriterion;
  hairColorCriterion?: StringCriterion;
  measurementsCriterion?: StringCriterion;
  fakeTitsCriterion?: StringCriterion;
  penisLengthCriterion?: IntCriterion;
  circumcisedCriterion?: StringCriterion;
  careerStartCriterion?: DateCriterion;
  careerEndCriterion?: DateCriterion;
  careerLengthCriterion?: IntCriterion;
  tattooCriterion?: StringCriterion;
  piercingsCriterion?: StringCriterion;
  aliasesCriterion?: StringCriterion;
  deathDateCriterion?: DateCriterion;
  playCountCriterion?: IntCriterion;
  likeCounterCriterion?: IntCriterion;
  likedAtCriterion?: TimestampCriterion;
  groupsCriterion?: MultiIdCriterion;
  tagCountCriterion?: IntCriterion;
  videoFilterCriterion?: RelatedFilterCriterion<VideoFilterCriteria>;
  audioFilterCriterion?: RelatedFilterCriterion<AudioFilterCriteria>;
  customFieldCriterion?: CustomFieldCriterion;
  customFieldCriteria?: CustomFieldCriterion[];
}

export interface TagFilterCriteria {
  name?: string;
  /** The outcome of the last Research run: one of VideoMatchOutcome. */
  researchOutcomeCriterion?: StringCriterion;
  favorite?: boolean;
  rating?: number;
  favoriteCriterion?: BoolCriterion;
  saveForLaterCriterion?: BoolCriterion;
  /** Whether the tag has a stored image or an image override. */
  hasImageCriterion?: BoolCriterion;
  ratingCriterion?: IntCriterion;
  lastRatedAtCriterion?: TimestampCriterion;
  videoCountCriterion?: IntCriterion;
  videoCountIncludesChildren?: boolean;
  performerCountCriterion?: IntCriterion;
  performerCountIncludesChildren?: boolean;
  parentsCriterion?: MultiIdCriterion;
  childrenCriterion?: MultiIdCriterion;
  tagGroupsCriterion?: MultiIdCriterion;
  isMissingCriterion?: BoolCriterion;
  createdAtCriterion?: TimestampCriterion;
  updatedAtCriterion?: TimestampCriterion;
  nameCriterion?: StringCriterion;
  sortNameCriterion?: StringCriterion;
  remoteIdCriterion?: StringCriterion;
  remoteIdValueCriterion?: StringCriterion;
  remoteIdCountCriterion?: IntCriterion;
  aliasesCriterion?: StringCriterion;
  descriptionCriterion?: StringCriterion;
  imageCountCriterion?: IntCriterion;
  imageCountIncludesChildren?: boolean;
  galleryCountCriterion?: IntCriterion;
  galleryCountIncludesChildren?: boolean;
  studioCountCriterion?: IntCriterion;
  studioCountIncludesChildren?: boolean;
  groupCountCriterion?: IntCriterion;
  groupCountIncludesChildren?: boolean;
  parentCountCriterion?: IntCriterion;
  childCountCriterion?: IntCriterion;
  customFieldCriterion?: CustomFieldCriterion;
  customFieldCriteria?: CustomFieldCriterion[];
  extensionCriteria?: ExtensionFilterCriterion[];
}

export interface ExtensionFilterCriterion {
  extensionId: string;
  filterId: string;
  modifier: string;
  value: unknown;
}

export interface StudioFilterCriteria {
  name?: string;
  /** The outcome of the last Research run: one of VideoMatchOutcome. */
  researchOutcomeCriterion?: StringCriterion;
  favorite?: boolean;
  parentId?: number;
  tagIds?: number[];
  ratingCriterion?: IntCriterion;
  lastRatedAtCriterion?: TimestampCriterion;
  favoriteCriterion?: BoolCriterion;
  saveForLaterCriterion?: BoolCriterion;
  /** Whether the studio has a stored image or an image override. */
  hasImageCriterion?: BoolCriterion;
  tagsCriterion?: MultiIdCriterion;
  videoCountCriterion?: IntCriterion;
  urlCriterion?: StringCriterion;
  remoteIdCriterion?: StringCriterion;
  remoteIdValueCriterion?: StringCriterion;
  remoteIdCountCriterion?: IntCriterion;
  isMissingCriterion?: BoolCriterion;
  createdAtCriterion?: TimestampCriterion;
  updatedAtCriterion?: TimestampCriterion;
  nameCriterion?: StringCriterion;
  detailsCriterion?: StringCriterion;
  aliasesCriterion?: StringCriterion;
  parentsCriterion?: MultiIdCriterion;
  parentCountCriterion?: IntCriterion;
  childCountCriterion?: IntCriterion;
  tagCountCriterion?: IntCriterion;
  groupCountCriterion?: IntCriterion;
  organizedCriterion?: BoolCriterion;
  galleryCountCriterion?: IntCriterion;
  imageCountCriterion?: IntCriterion;
  customFieldCriterion?: CustomFieldCriterion;
  customFieldCriteria?: CustomFieldCriterion[];
}

export interface GalleryFilterCriteria {
  ids?: number[];
  title?: string;
  organized?: boolean;
  studioId?: number;
  tagIds?: number[];
  performerIds?: number[];
  ratingCriterion?: IntCriterion;
  lastRatedAtCriterion?: TimestampCriterion;
  organizedCriterion?: BoolCriterion;
  tagsCriterion?: MultiIdCriterion;
  performersCriterion?: MultiIdCriterion;
  studiosCriterion?: MultiIdCriterion;
  imageCountCriterion?: IntCriterion;
  likeCounterCriterion?: IntCriterion;
  likedAtCriterion?: TimestampCriterion;
  favoriteCriterion?: BoolCriterion;
  saveForLaterCriterion?: BoolCriterion;
  lastLikedAtCriterion?: TimestampCriterion;
  titleCriterion?: StringCriterion;
  dateCriterion?: DateCriterion;
  pathCriterion?: StringCriterion;
  fingerprintCriterion?: FingerprintCriterion;
  checksumCriterion?: StringCriterion;
  urlCriterion?: StringCriterion;
  createdAtCriterion?: TimestampCriterion;
  updatedAtCriterion?: TimestampCriterion;
  performerFavoriteCriterion?: BoolCriterion;
  isMissingCriterion?: BoolCriterion;
  codeCriterion?: StringCriterion;
  detailsCriterion?: StringCriterion;
  photographerCriterion?: StringCriterion;
  fileCountCriterion?: IntCriterion;
  tagCountCriterion?: IntCriterion;
  performerCountCriterion?: IntCriterion;
  performerAgeCriterion?: IntCriterion;
  typicalResolutionCriterion?: IntCriterion;
  videosCriterion?: MultiIdCriterion;
  performerTagsCriterion?: MultiIdCriterion;
  performerFilterCriterion?: RelatedFilterCriterion<PerformerFilterCriteria>;
  imageFilterCriterion?: RelatedFilterCriterion<ImageFilterCriteria>;
  videoFilterCriterion?: RelatedFilterCriterion<VideoFilterCriteria>;
  customFieldCriterion?: CustomFieldCriterion;
  customFieldCriteria?: CustomFieldCriterion[];
}

export interface ImageFilterCriteria {
  title?: string;
  organized?: boolean;
  studioId?: number;
  galleryId?: number;
  tagIds?: number[];
  performerIds?: number[];
  ratingCriterion?: IntCriterion;
  lastRatedAtCriterion?: TimestampCriterion;
  organizedCriterion?: BoolCriterion;
  tagsCriterion?: MultiIdCriterion;
  performersCriterion?: MultiIdCriterion;
  studiosCriterion?: MultiIdCriterion;
  galleriesCriterion?: MultiIdCriterion;
  titleCriterion?: StringCriterion;
  likeCounterCriterion?: IntCriterion;
  likedAtCriterion?: TimestampCriterion;
  favoriteCriterion?: BoolCriterion;
  saveForLaterCriterion?: BoolCriterion;
  resolutionCriterion?: IntCriterion;
  pathCriterion?: StringCriterion;
  fingerprintCriterion?: FingerprintCriterion;
  checksumCriterion?: StringCriterion;
  createdAtCriterion?: TimestampCriterion;
  updatedAtCriterion?: TimestampCriterion;
  performerFavoriteCriterion?: BoolCriterion;
  isMissingCriterion?: BoolCriterion;
  codeCriterion?: StringCriterion;
  detailsCriterion?: StringCriterion;
  photographerCriterion?: StringCriterion;
  urlCriterion?: StringCriterion;
  dateCriterion?: DateCriterion;
  fileCountCriterion?: IntCriterion;
  fileSizeCriterion?: IntCriterion;
  aiAnalysisCriterion?: AiAnalysisCriterion;
  tagCountCriterion?: IntCriterion;
  performerCountCriterion?: IntCriterion;
  faceCountCriterion?: IntCriterion;
  performerAgeCriterion?: IntCriterion;
  orientationCriterion?: StringCriterion;
  performerTagsCriterion?: MultiIdCriterion;
  performerFilterCriterion?: RelatedFilterCriterion<PerformerFilterCriteria>;
  /** Matches by the galleries that contain the image; the gallery filter applies as on the Galleries page. */
  galleryFilterCriterion?: RelatedFilterCriterion<GalleryFilterCriteria>;
  customFieldCriterion?: CustomFieldCriterion;
  customFieldCriteria?: CustomFieldCriterion[];
}

export interface AudioFilterCriteria {
  ratingCriterion?: IntCriterion;
  lastRatedAtCriterion?: TimestampCriterion;
  favoriteCriterion?: BoolCriterion;
  saveForLaterCriterion?: BoolCriterion;
  titleCriterion?: StringCriterion;
  codeCriterion?: StringCriterion;
  detailsCriterion?: StringCriterion;
  pathCriterion?: StringCriterion;
  formatCriterion?: StringCriterion;
  audioCodecCriterion?: StringCriterion;
  urlCriterion?: StringCriterion;
  organizedCriterion?: BoolCriterion;
  hasVideoFilesCriterion?: BoolCriterion;
  hasCoverCriterion?: BoolCriterion;
  dateCriterion?: DateCriterion;
  durationCriterion?: IntCriterion;
  bitRateCriterion?: IntCriterion;
  fileSizeCriterion?: IntCriterion;
  fileModTimeCriterion?: TimestampCriterion;
  fileCountCriterion?: IntCriterion;
  trackCountCriterion?: IntCriterion;
  trackTitleCriterion?: StringCriterion;
  sampleRateCriterion?: IntCriterion;
  channelsCriterion?: IntCriterion;
  playCountCriterion?: IntCriterion;
  likeCounterCriterion?: IntCriterion;
  likedAtCriterion?: TimestampCriterion;
  playDurationCriterion?: IntCriterion;
  lastPlayedAtCriterion?: TimestampCriterion;
  tagCountCriterion?: IntCriterion;
  performerCountCriterion?: IntCriterion;
  performerTagsCriterion?: MultiIdCriterion;
  performerFilterCriterion?: RelatedFilterCriterion<PerformerFilterCriteria>;
  tagsCriterion?: MultiIdCriterion;
  performersCriterion?: MultiIdCriterion;
  studiosCriterion?: MultiIdCriterion;
  groupsCriterion?: MultiIdCriterion;
  createdAtCriterion?: TimestampCriterion;
  updatedAtCriterion?: TimestampCriterion;
  customFieldCriterion?: CustomFieldCriterion;
  customFieldCriteria?: CustomFieldCriterion[];
}

export interface TextFilterCriteria {
  ratingCriterion?: IntCriterion;
  lastRatedAtCriterion?: TimestampCriterion;
  favoriteCriterion?: BoolCriterion;
  saveForLaterCriterion?: BoolCriterion;
  titleCriterion?: StringCriterion;
  codeCriterion?: StringCriterion;
  detailsCriterion?: StringCriterion;
  contentCriterion?: StringCriterion;
  pathCriterion?: StringCriterion;
  formatCriterion?: StringCriterion;
  urlCriterion?: StringCriterion;
  organizedCriterion?: BoolCriterion;
  hasCoverCriterion?: BoolCriterion;
  dateCriterion?: DateCriterion;
  wordCountCriterion?: IntCriterion;
  pageCountCriterion?: IntCriterion;
  fileSizeCriterion?: IntCriterion;
  fileModTimeCriterion?: TimestampCriterion;
  fileCountCriterion?: IntCriterion;
  playCountCriterion?: IntCriterion;
  likeCounterCriterion?: IntCriterion;
  likedAtCriterion?: TimestampCriterion;
  playDurationCriterion?: IntCriterion;
  lastReadAtCriterion?: TimestampCriterion;
  tagCountCriterion?: IntCriterion;
  performerCountCriterion?: IntCriterion;
  performerTagsCriterion?: MultiIdCriterion;
  performerFilterCriterion?: RelatedFilterCriterion<PerformerFilterCriteria>;
  tagsCriterion?: MultiIdCriterion;
  performersCriterion?: MultiIdCriterion;
  studiosCriterion?: MultiIdCriterion;
  groupsCriterion?: MultiIdCriterion;
  createdAtCriterion?: TimestampCriterion;
  updatedAtCriterion?: TimestampCriterion;
  customFieldCriterion?: CustomFieldCriterion;
  customFieldCriteria?: CustomFieldCriterion[];
}

export interface GroupFilterCriteria {
  name?: string;
  studioId?: number;
  nameCriterion?: StringCriterion;
  ratingCriterion?: IntCriterion;
  lastRatedAtCriterion?: TimestampCriterion;
  favoriteCriterion?: BoolCriterion;
  saveForLaterCriterion?: BoolCriterion;
  /** Whether the group has its own front image. A picture borrowed from one of its items does not count. */
  hasImageCriterion?: BoolCriterion;
  durationCriterion?: IntCriterion;
  studiosCriterion?: MultiIdCriterion;
  tagsCriterion?: MultiIdCriterion;
  dateCriterion?: DateCriterion;
  urlCriterion?: StringCriterion;
  createdAtCriterion?: TimestampCriterion;
  updatedAtCriterion?: TimestampCriterion;
  kindCriterion?: StringCriterion;
  aliasesCriterion?: StringCriterion;
  querySourceKeyCriterion?: StringCriterion;
  allowedHostTypesCriterion?: StringCriterion;
  hasQueryCriterion?: BoolCriterion;
  isBuiltInCriterion?: BoolCriterion;
  showInVideoListsCriterion?: BoolCriterion;
  lastResolvedAtCriterion?: TimestampCriterion;
  sortOrderCriterion?: IntCriterion;
  cachedItemCountCriterion?: IntCriterion;
  isMissingCriterion?: BoolCriterion;
  directorCriterion?: StringCriterion;
  synopsisCriterion?: StringCriterion;
  performersCriterion?: MultiIdCriterion;
  itemCountCriterion?: IntCriterion;
  videoCountCriterion?: IntCriterion;
  imageCountCriterion?: IntCriterion;
  audioCountCriterion?: IntCriterion;
  textCountCriterion?: IntCriterion;
  galleryCountCriterion?: IntCriterion;
  performerItemCountCriterion?: IntCriterion;
  studioItemCountCriterion?: IntCriterion;
  tagItemCountCriterion?: IntCriterion;
  faceCountCriterion?: IntCriterion;
  segmentCountCriterion?: IntCriterion;
  subGroupCountCriterion?: IntCriterion;
  containingGroupCountCriterion?: IntCriterion;
  tagCountCriterion?: IntCriterion;
  customFieldCriterion?: CustomFieldCriterion;
  customFieldCriteria?: CustomFieldCriterion[];
}

export interface FilteredQueryRequest<T = Record<string, unknown>> {
  findFilter?: FindFilter;
  objectFilter?: T;
  filterExpression?: FilterExpression<T>;
  ids?: number[];
}

export interface VideoFilteredQueryRequest extends FilteredQueryRequest<VideoFilterCriteria> {
  filterExpression?: FilterExpression<VideoFilterCriteria>;
}

export interface PerformerFilteredQueryRequest extends FilteredQueryRequest<PerformerFilterCriteria> {
  filterExpression?: FilterExpression<PerformerFilterCriteria>;
}

export type AudioFilteredQueryRequest = FilteredQueryRequest<AudioFilterCriteria>;

/**
 * The segment library's filter, as `POST /api/segments/find` takes it: every criterion of the Segments
 * page plus the flat scoping fields of the GET list. Mirrors `Cove.Core.Interfaces.SegmentFilter`;
 * extensions send the same object to `ISegmentRepository.FindAsync`.
 */
export interface SegmentFilterCriteria {
  hostType?: SegmentHostType;
  hostId?: number;
  /** Exact source key; `sourceKeyCriterion` is the searchable form. */
  sourceKey?: string;
  refIds?: number[];
  ids?: number[];
  excludeIds?: number[];
  videoIds?: number[];
  excludeVideoIds?: number[];
  tagIds?: number[];
  tagDepth?: number;
  videoTagIds?: number[];
  videoTagDepth?: number;
  performerIds?: number[];
  sourceCategory?: "user" | "extensions";
  tagged?: boolean;
  minConfidence?: number;
  minDurationSec?: number;
  titleCriterion?: StringCriterion;
  kindCriterion?: StringCriterion;
  sourceKeyCriterion?: StringCriterion;
  sourceRunIdCriterion?: StringCriterion;
  colorHintCriterion?: StringCriterion;
  videoTitleCriterion?: StringCriterion;
  hasImageCriterion?: BoolCriterion;
  hasPayloadCriterion?: BoolCriterion;
  startSecCriterion?: IntCriterion;
  endSecCriterion?: IntCriterion;
  durationCriterion?: IntCriterion;
  /** Against the stored 0..1 confidence. */
  confidenceCriterion?: IntCriterion;
  createdAtCriterion?: TimestampCriterion;
  updatedAtCriterion?: TimestampCriterion;
  tagsCriterion?: MultiIdCriterion;
  videosCriterion?: MultiIdCriterion;
  videoTagsCriterion?: MultiIdCriterion;
  performersCriterion?: MultiIdCriterion;
  facesCriterion?: MultiIdCriterion;
}

export type SegmentFilteredQueryRequest = FilteredQueryRequest<SegmentFilterCriteria>;

export interface SegmentAggregate {
  count: number;
  duration: number;
}

export interface ImageAggregate {
  count: number;
  fileSize: number;
}
export interface AudioAggregate {
  count: number;
  duration: number;
  fileSize: number;
}
export interface TextAggregate {
  count: number;
  fileSize: number;
}
export interface GalleryAggregate {
  count: number;
  fileSize: number;
}

// ===== Bulk Edit Types =====

export type BulkUpdateMode = "SET" | "ADD" | "REMOVE";

export interface VideoGroupInput {
  groupId: number;
  videoIndex: number;
}

export interface BulkVideoUpdate {
  ids: number[];
  clearFields?: string[];
  rating?: number;
  favorite?: boolean;
  organized?: boolean;
  vr?: VrDescriptor | null;
  studioId?: number | null;
  date?: string;
  code?: string;
  director?: string;
  tagIds?: number[];
  tagMode?: BulkUpdateMode;
  performerIds?: number[];
  performerMode?: BulkUpdateMode;
  customFields?: Record<string, unknown>;
  customFieldMode?: BulkUpdateMode;
  galleryIds?: number[];
  galleryMode?: BulkUpdateMode;
  groupIds?: VideoGroupInput[];
  groupMode?: BulkUpdateMode;
  /** Saves every selected item for later for the current user (true) or removes them (false). */
  saveForLater?: boolean;
}

export interface BulkPerformerUpdate {
  ids: number[];
  clearFields?: string[];
  rating?: number;
  favorite?: boolean;
  gender?: string;
  country?: string;
  details?: string;
  tagIds?: number[];
  tagMode?: BulkUpdateMode;
  customFields?: Record<string, unknown>;
  customFieldMode?: BulkUpdateMode;
  /** Saves every selected item for later for the current user (true) or removes them (false). */
  saveForLater?: boolean;
}

export interface BulkTagUpdate {
  ids: number[];
  clearFields?: string[];
  description?: string;
  color?: string;
  tagGroupId?: number | null;
  minOccurrenceSec?: number;
  minOccurrencePercent?: number;
  organized?: boolean;
  favorite?: boolean;
  rating?: number;
  parentIds?: number[];
  parentMode?: BulkUpdateMode;
  childIds?: number[];
  childMode?: BulkUpdateMode;
  /** Saves every selected item for later for the current user (true) or removes them (false). */
  saveForLater?: boolean;
}

export interface BulkStudioUpdate {
  ids: number[];
  clearFields?: string[];
  rating?: number;
  favorite?: boolean;
  details?: string;
  organized?: boolean;
  tagIds?: number[];
  tagMode?: BulkUpdateMode;
  /** Saves every selected item for later for the current user (true) or removes them (false). */
  saveForLater?: boolean;
}

export interface BulkGalleryUpdate {
  ids: number[];
  clearFields?: string[];
  rating?: number;
  favorite?: boolean;
  organized?: boolean;
  studioId?: number | null;
  date?: string;
  code?: string;
  details?: string;
  photographer?: string;
  tagIds?: number[];
  tagMode?: BulkUpdateMode;
  performerIds?: number[];
  performerMode?: BulkUpdateMode;
  /** Saves every selected item for later for the current user (true) or removes them (false). */
  saveForLater?: boolean;
}

export interface BulkImageUpdate {
  ids: number[];
  clearFields?: string[];
  rating?: number;
  favorite?: boolean;
  organized?: boolean;
  studioId?: number | null;
  date?: string;
  code?: string;
  details?: string;
  photographer?: string;
  tagIds?: number[];
  tagMode?: BulkUpdateMode;
  performerIds?: number[];
  performerMode?: BulkUpdateMode;
  galleryIds?: number[];
  galleryMode?: BulkUpdateMode;
  /** Saves every selected item for later for the current user (true) or removes them (false). */
  saveForLater?: boolean;
}

export interface BulkAudioUpdate {
  ids: number[];
  clearFields?: string[];
  organized?: boolean;
  studioId?: number | null;
  date?: string;
  code?: string;
  details?: string;
  tagIds?: number[];
  tagMode?: BulkUpdateMode;
  performerIds?: number[];
  performerMode?: BulkUpdateMode;
  /** Saves every selected item for later for the current user (true) or removes them (false). */
  saveForLater?: boolean;
}

export interface BulkTextUpdate {
  ids: number[];
  clearFields?: string[];
  organized?: boolean;
  studioId?: number | null;
  date?: string;
  code?: string;
  details?: string;
  tagIds?: number[];
  tagMode?: BulkUpdateMode;
  performerIds?: number[];
  performerMode?: BulkUpdateMode;
  /** Saves every selected item for later for the current user (true) or removes them (false). */
  saveForLater?: boolean;
}

export interface BulkGroupUpdate {
  ids: number[];
  clearFields?: string[];
  rating?: number;
  studioId?: number | null;
  date?: string;
  director?: string;
  description?: string;
  tagIds?: number[];
  tagMode?: BulkUpdateMode;
  showInVideoLists?: boolean;
  /** Saves every selected item for later for the current user (true) or removes them (false). */
  saveForLater?: boolean;
}

// ===== Plugin Types =====
export interface Plugin {
  id: string;
  name: string;
  description: string;
  version: string;
  enabled: boolean;
  tasks: PluginTask[];
  settings?: PluginSettingSchema[];
  url?: string;
}

export interface PluginSettingSchema {
  name: string;
  type: "STRING" | "NUMBER" | "BOOLEAN";
  displayName?: string;
  description?: string;
}

export interface PluginTask {
  name: string;
  description: string;
}

export interface RunPluginTaskRequest {
  pluginId: string;
  taskName: string;
  args?: Record<string, string>;
}

export interface PluginSettings {
  enabledMap: Record<string, boolean>;
}

// ===== Extension System Types =====
export interface ExtensionManifest {
  extensionBundles: ExtensionUiBundle[];
  pages: ExtensionPageDef[];
  slots: ExtensionSlotContribution[];
  tabs: ExtensionTabContribution[];
  features: ExtensionFeatureDef[];
  themes: ExtensionThemeDef[];
  componentStyles: ExtensionComponentStyleDef[];
  layoutStyles: ExtensionLayoutStyleDef[];
  settingsTabs: ExtensionSettingsTab[];
  settingsPanels: ExtensionSettingsPanel[];
  componentOverrides: ExtensionComponentOverride[];
  pageOverrides: ExtensionPageOverride[];
  dialogOverrides: ExtensionDialogOverride[];
  actions: ExtensionAction[];
  keyboardActions?: ExtensionKeyboardAction[];
  keyboardShortcutPresets?: ExtensionKeyboardShortcutPreset[];
  tutorialTopics?: ExtensionTutorialTopic[];
  featureGuides?: ExtensionFeatureGuide[];
  listFilters?: ExtensionListFilterContribution[];
  listSorts?: ExtensionListSortContribution[];
  dashboardWidgets?: ExtensionDashboardWidgetContribution[];
  frontendRuntimeVersion?: string;
  jsBundleUrl?: string;
  cssBundleUrl?: string;
}

export interface ExtensionKeyboardActionScope {
  surface: "global" | "page" | "list" | "detail" | "player" | "viewer" | "overlay" | "local";
  page?: string;
  entityType?: string;
  tab?: string;
}

export interface ExtensionKeyboardAction {
  id: string;
  label: string;
  extensionId: string;
  defaultBindings: string[];
  scopes: ExtensionKeyboardActionScope[];
  description?: string;
  group?: string;
  handlerName?: string;
  apiEndpoint?: string;
  order: number;
  repeatable?: boolean;
  allowInEditable?: boolean;
  requiredPermission?: string;
}

export interface ExtensionKeyboardShortcutPreset extends KeyboardShortcutPresetDocument {
  extensionId: string;
  order: number;
}

export interface ExtensionDashboardWidgetContribution {
  id: string;
  label: string;
  extensionId: string;
  componentName: string;
  editorComponentName?: string;
  description?: string;
  icon?: string;
  defaultConfiguration?: unknown;
  allowMultiple: boolean;
  order: number;
  requiredPermission?: string;
  requiredPermissions?: string[];
  requiredPermissionMode?: "all" | "any";
  supportedPresentations?: DashboardWidgetPresentation[];
  defaultPresentation?: DashboardWidgetPresentation;
}

export type DashboardWidgetPresentation = "flow" | "canvas";

/** The denominator of the share of a dashboard row a flow widget takes on wide screens. */
export type DashboardWidgetWidth = 1 | 2 | 3 | 4 | 5;

/**
 * Host-owned sizing for a flow widget. Narrow screens ignore `width` and stack widgets full width.
 * `rows` and `cardSize` only apply to card-grid widgets (the core collection widget).
 */
export interface DashboardWidgetLayout {
  width?: DashboardWidgetWidth;
  rows?: number;
  cardSize?: number;
  /** Caps how many pages a card-grid widget shows; unset shows every item it loads. */
  pages?: number;
}

export interface DashboardWidget {
  instanceId: string;
  owner: string;
  widgetKey: string;
  label: string;
  configuration: unknown;
  presentation?: DashboardWidgetPresentation;
  layout?: DashboardWidgetLayout;
}

export interface DashboardSummary {
  id: number;
  name: string;
  isDefault: boolean;
  version: number;
  createdAt: string;
  updatedAt: string;
}

export interface Dashboard extends DashboardSummary {
  widgets: DashboardWidget[];
}

/** One response with everything the home page needs to show a dashboard. */
export interface DashboardView {
  dashboards: DashboardSummary[];
  /** The requested dashboard, else the default one; null until the first one is bootstrapped. */
  dashboard: Dashboard | null;
  /** False when a requested dashboard is not the caller's, so the default is shown instead. */
  requestedFound: boolean;
  /** The saved filters behind the dashboard's saved-filter rows that the caller can read. */
  savedFilters: SavedFilter[];
}

export interface ExtensionUiBundle {
  dependencies?: string[];
  extensionId: string;
  version: string;
  jsBundleUrl?: string;
  cssBundleUrl?: string;
}

export interface ExtensionListFilterOption {
  value: string;
  label: string;
}

export type ListCategory = "library" | "activity";

export interface ExtensionListFilterContribution {
  /** Defaults to Library. Use activity for personal data. */
  category?: ListCategory;
  readonly extensionName?: string;
  id: string;
  entityType: string;
  label: string;
  criterionType: string;
  extensionId: string;
  filterKey?: string;
  customFieldKey?: string;
  customFieldType?: string;
  entityReferenceType?: string;
  modifiers?: CriterionModifier[];
  options?: ExtensionListFilterOption[];
  filterId?: string;
  order: number;
}

export interface ExtensionListSortContribution {
  /** Defaults to Library. Use activity for personal data. */
  category?: ListCategory;
  readonly extensionName?: string;
  id: string;
  entityType: string;
  label: string;
  extensionId: string;
  sortKey?: string;
  customFieldKey?: string;
  customFieldType?: string;
  order: number;
}

export interface ExtensionTutorialTopic {
  id: string;
  title: string;
  description?: string;
  pages?: string[];
  contexts?: string[];
  extensionId?: string;
  order: number;
  slides?: ExtensionTutorialSlide[];
  parentTopicId?: string;
  /** When "setup", this topic is the extension's setup guide and is surfaced after install. */
  kind?: string;
}

/** A User Guide topic an extension ships as a shared feature-guide JSON file. */
export interface ExtensionFeatureGuide {
  extensionId: string;
  /** Package-relative path of the guide file; relative image sources resolve against its directory. */
  path: string;
  /** The guide in the shared feature-guide format. Cove checks only its outline, so render it through a normalizer. */
  guide: unknown;
}

export interface ExtensionTutorialSlide {
  id: string;
  title: string;
  caption?: string;
  bodyMarkdown?: string;
  points?: string[];
  imageSrc?: string;
  imageAlt?: string;
  mockKind?: string;
  links?: ExtensionTutorialLink[];
}

export interface ExtensionTutorialLink {
  label: string;
  url: string;
}

export interface ExtensionPageDef {
  route: string;
  label: string;
  icon?: string;
  detailRoute?: string;
  showInNav: boolean;
  navOrder: number;
  requiredPermission?: string;
  requiredPermissions?: string[];
  requiredPermissionMode?: "all" | "any";
  componentName?: string;
  extensionId?: string;
}

export interface ExtensionSlotContribution {
  id: string;
  slot: string;
  extensionId: string;
  contentType: "component" | "html";
  componentName?: string;
  html?: string;
  order: number;
}

export interface ExtensionTabContribution {
  key: string;
  label: string;
  pageType: string;
  extensionId: string;
  componentName: string;
  order: number;
  countEndpoint?: string;
  icon?: string;
  manualContexts?: string[];
  requiredPermission?: string;
  requiredPermissions?: string[];
  requiredPermissionMode?: "all" | "any";
}

export interface ExtensionFeatureDef {
  key: string;
  extensionId: string;
  options?: Record<string, string>;
}

export interface ExtensionThemeDef {
  extensionId?: string;
  id: string;
  name: string;
  description?: string;
  cssVariables?: Record<string, string>;
  cssUrl?: string;
  componentStyle?: string;
  layoutStyle?: string;
  backgroundAnimation?: string;
  colorScheme?: string;
  /** Recommended component-style options (style id → option key → value), applied when the theme is picked. */
  styleOptions?: Record<string, Record<string, string>>;
}

export interface ExtensionComponentStyleDef {
  extensionId?: string;
  id: string;
  name: string;
  description?: string;
}

export interface ExtensionLayoutStyleDef {
  extensionId?: string;
  id: string;
  name: string;
  description?: string;
}

export interface ExtensionSettingsTab {
  key: string;
  label: string;
  extensionId: string;
  order: number;
  icon?: string;
  parentTabKey?: string;
  description?: string;
  searchKeywords?: string[];
  aliases?: string[];
  layout?: "panels" | "page";
}

export interface ExtensionSettingsPanel {
  id: string;
  label: string;
  extensionId: string;
  componentName: string;
  order: number;
  targetTab?: string;
  targetSection?: string;
}

export interface ExtensionComponentOverride {
  targetComponent: string;
  extensionId: string;
  componentName: string;
  priority: number;
}

export interface ExtensionPageOverride {
  targetPage: string;
  extensionId: string;
  componentName: string;
  priority: number;
}

export interface ExtensionDialogOverride {
  dialogId: string;
  extensionId: string;
  componentName: string;
  priority: number;
}

export interface ExtensionAction {
  id: string;
  label: string;
  extensionId: string;
  /** "toolbar", "context-menu", "bulk" */
  actionType: string;
  entityTypes: string[];
  icon?: string;
  apiEndpoint?: string;
  handlerName?: string;
  order: number;
  pages?: string[];
  suppressSuccessAlert?: boolean;
  requiredPermission?: string;
}

export interface ExtensionInfo {
  id: string;
  name: string;
  version: string;
  description?: string;
  author?: string;
  url?: string;
  iconUrl?: string;
  enabled: boolean;
  hasUI: boolean;
  hasApi: boolean;
  hasState: boolean;
  hasJobs: boolean;
  hasEvents: boolean;
  hasData: boolean;
  hasMiddleware: boolean;
  hasActions: boolean;
  categories: string[];
  minCoveVersion?: string;
  dependencies: Record<string, string>;
  externalDependencies: ExtensionExternalDependency[];
  settings: ExtensionSettingManifest[];
  kind: string;
  source: string;
  installedAt?: string;
  jobs: { id: string; name: string; description?: string }[];
  restartRequiredReason?: string | null;
  failureReason?: string | null;
}

export interface ExtensionExternalDependency {
  id: string;
  name: string;
  kind: string;
  required: boolean;
  description?: string;
  versionRequirement?: string;
  executables: string[];
  environmentVariables: string[];
  configurationKeys: string[];
  installHint?: string;
  nativeHint?: string;
  dockerHint?: string;
  url?: string;
  extensionIds: string[];
}

export interface ExtensionSettingManifest {
  name: string;
  type: string;
  displayName?: string;
  description?: string;
  extensionIds: string[];
}

// ===== Registry Types =====
export interface RegistrySearchResult {
  items: RegistryExtensionSummary[];
  totalCount: number;
  page: number;
  pageSize: number;
}

export interface RegistryExtensionSummary {
  id: string;
  name: string;
  version: string;
  description?: string;
  author?: string;
  iconUrl?: string;
  kind?: string;
  categories: string[];
  updatedAt?: string;
  minCoveVersion?: string;
}

export interface RegistryExtensionDetail extends RegistryExtensionSummary {
  url?: string;
  readme?: string;
  changelog?: string;
  screenshots: string[];
  dependencies: Record<string, string>;
  externalDependencies: ExtensionExternalDependency[];
  settings: ExtensionSettingManifest[];
  versions: RegistryVersionInfo[];
}

export interface RegistryVersionInfo {
  version: string;
  releasedAt?: string;
  changelog?: string;
  minCoveVersion?: string;
  checksum?: string;
}

export interface RegistryUpdateInfo {
  extensionId: string;
  currentVersion: string;
  latestVersion: string;
  changelog?: string;
}

export interface RegistryInstallResult {
  message?: string;
  path?: string;
  requiresDependencies?: boolean;
  extension?: { id: string; name: string; version: string };
  missingDependencies?: DependencyInfo[];
  installedDependencies?: string[];
}

export interface DependencyInfo {
  id: string;
  versionConstraint: string;
  name?: string;
  resolvedVersion?: string;
  available: boolean;
  installed: boolean;
}

export interface DependencyProblem {
  extensionId: string;
  dependencyId?: string;
  message: string;
}

export interface ExtensionDependencyImpact {
  id: string;
  name: string;
  version: string;
  enabled: boolean;
  kind: string;
  source: string;
}

export interface RegistryUninstallResult {
  message?: string;
  requiresDependents?: boolean;
  extension?: ExtensionDependencyImpact;
  dependents?: ExtensionDependencyImpact[];
  uninstalledExtensions?: string[];
}

export interface VideoMergeMetadata {
  fields?: Record<string, "source" | "target">;
  customFields?: Record<string, "source" | "target">;
  tagIds?: number[];
  performerIds?: number[];
  galleryIds?: number[];
  urls?: string[];
  remoteIds?: VideoRemoteId[];
  /** What a person typed in the review, in place of either side. */
  edits?: VideoReviewEdits;
}

/**
 * What happens to the merged copies' files. "attach" moves them onto the kept video; "remove" leaves
 * them with the copies, which are deleted like any other video with the same delete options.
 */
export interface VideoMergeFileHandling {
  mode: "attach" | "remove";
  deleteFiles: boolean;
  deleteGenerated: boolean;
}

/** What removing a source video's files would do to its markers and timed group items. */
export interface VideoMergeAssessment {
  videoId: number;
  filesEquivalent: boolean;
  timelineItemCount: number;
}

/** The optional HTTPS listener. WebXR needs a secure context, which plain HTTP on a LAN address is not. */
export interface HttpsStatus {
  enabled: boolean;
  port?: number | null;
  hostNames: string[];
  certificateAuthorityUrl?: string | null;
}

// ===== File health =====
export type FileHealthRunStatus = "pending" | "running" | "completed" | "failed" | "cancelled" | "interrupted";
export type FileHealthIssueStatus = "open" | "ignored" | "resolved";
export type FileHealthFixStatus = "queued" | "processing" | "succeeded" | "failed";

export interface FileHealthCheckInfo {
  id: string;
  displayName: string;
  description: string;
  entityKinds: string[];
  supportedFixes: string[];
}

export interface FileHealthFixInfo {
  id: string;
  displayName: string;
  description: string;
  destructive: boolean;
  runsInBackground: boolean;
  requiredPermission: string;
  requiresInput: boolean;
}

export interface FileHealthCatalog {
  checks: FileHealthCheckInfo[];
  fixes: FileHealthFixInfo[];
}

export interface FileHealthRunRequest {
  checkIds?: string[];
  includePaths?: string[];
  options?: Record<string, string>;
}

export interface FileHealthRunStarted {
  runId: string;
  jobId: string;
}

export interface FileHealthRunCheckInfo {
  checkId: string;
  status: FileHealthRunStatus;
  error?: string | null;
  scanned: number;
  newCount: number;
  stillPresentCount: number;
  resolvedCount: number;
  startedAt?: string | null;
  completedAt?: string | null;
}

export interface FileHealthRunInfo {
  id: string;
  jobId?: string | null;
  status: FileHealthRunStatus;
  error?: string | null;
  checkIds: string[];
  includePaths: string[];
  options: Record<string, string>;
  createdAt: string;
  startedAt?: string | null;
  completedAt?: string | null;
  checks: FileHealthRunCheckInfo[];
}

export interface FileHealthLastFix {
  fixId: string;
  status: FileHealthFixStatus;
  error?: string | null;
  at?: string | null;
  jobId?: string | null;
}

export interface FileHealthIssue {
  id: number;
  checkId: string;
  entityKind: string;
  entityId: number;
  fileId?: number | null;
  entityTitle?: string | null;
  code: string;
  path?: string | null;
  detail?: string | null;
  data?: string | null;
  applicableFixes: string[];
  status: FileHealthIssueStatus;
  resolvedReason?: string | null;
  firstSeenAt: string;
  lastSeenAt: string;
  resolvedAt?: string | null;
  ignoredAt?: string | null;
  lastFix?: FileHealthLastFix | null;
  /** The check was turned back on after this issue was last seen; it may no longer apply until the check runs again. */
  stale?: boolean;
}

export interface FileHealthStatusCounts {
  open: number;
  ignored: number;
  resolved: number;
  fixFailed: number;
}

export interface FileHealthIssuePage {
  items: FileHealthIssue[];
  totalCount: number;
  page: number;
  perPage: number;
  counts: FileHealthStatusCounts;
}

export interface FileHealthCheckCoverage {
  checked: number;
  total: number;
  /** When a run last counted these; files added or changed since are not in them. */
  countedAt?: string | null;
  /** The same numbers split by kind of file ("video", "audio", "image"). */
  kinds?: FileHealthCoverageCount[] | null;
}

export interface FileHealthCoverageCount {
  kind: string;
  checked: number;
  total: number;
  /** What each probed file of this kind adds to a full probe; null until one has measured it. */
  probePace?: FileHealthPace | null;
  /** What each file skipped as unchanged adds: skipping still reads its size and modified time. */
  skipPace?: FileHealthPace | null;
}

export interface FileHealthPace {
  secondsPerFile: number;
  /** How many files the pace was measured over. */
  files: number;
}

export interface FileHealthCheckSummary {
  checkId: string;
  open: number;
  ignored: number;
  fixFailed: number;
  openByCode: Record<string, number>;
  enabled?: boolean;
  showOnVideos?: boolean;
  /** When the check last finished a run over the whole library since it was last turned on; absent when it has not. */
  lastCheckedAt?: string | null;
  /** How many of the files the check covers it has checked since they last changed, for a check that keeps track. */
  coverage?: FileHealthCheckCoverage | null;
}

export interface FileHealthSummary {
  open: number;
  ignored: number;
  fixFailed: number;
  checks: FileHealthCheckSummary[];
  lastRun?: FileHealthRunInfo | null;
  activeRun?: FileHealthRunInfo | null;
}

export interface FileHealthIssueFilter {
  checkId?: string;
  status?: FileHealthIssueStatus;
  code?: string;
  entityKind?: string;
  entityId?: number;
  query?: string;
  fixable?: boolean;
  fixId?: string;
  fixFailed?: boolean;
  /** Also list issues of checks turned off in the settings. */
  includeDisabledChecks?: boolean;
}

export interface FileHealthIssueQuery extends FileHealthIssueFilter {
  page?: number;
  perPage?: number;
  sort?: "lastSeen" | "firstSeen" | "path" | "code";
}

export interface FileHealthFixRequest {
  issueIds?: number[];
  all?: boolean;
  filter?: FileHealthIssueFilter;
  input?: string;
}

export interface FileHealthSkippedIssue {
  issueId: number;
  reason: string;
}

export interface FileHealthFixResult {
  queued: number;
  applied: number;
  skipped: FileHealthSkippedIssue[];
  jobId?: string | null;
}

export interface FileHealthCheckSettings {
  checkId: string;
  enabled: boolean;
  showOnVideos: boolean;
  enabledAt?: string | null;
}

export interface FileHealthSettings {
  checks: FileHealthCheckSettings[];
}

export interface FileHealthSettingsUpdate {
  checks?: { checkId: string; enabled?: boolean; showOnVideos?: boolean }[];
}

/** The File Health section of the server configuration (read-only here; saved through the File Health settings). */
export interface FileHealthConfig {
  checks: Record<string, { enabled: boolean; showOnVideos: boolean; enabledAt?: string | null }>;
}

export interface FileHealthContainerBox {
  index: number;
  type: string;
  offset: number;
  declaredSize: number;
  headerSize: number;
  end: number;
  missingBytes: number;
  note?: string | null;
}

export interface FileHealthDiagnosticsReport {
  generatedAt: string;
  coveVersion: string;
  operatingSystem: string;
  ffprobeVersion?: string | null;
  includesNames: boolean;
  issue: { checkId: string; code: string; entityKind: string; imported: boolean; detail?: string | null };
  file: {
    name: string;
    path?: string | null;
    extension: string;
    mediaKind: string;
    exists: boolean;
    sizeBytes?: number | null;
    modifiedAt?: string | null;
  };
  verdict?: {
    status: string;
    reason?: string | null;
    rejectedBy?: string | null;
    containerCheck?: string | null;
  } | null;
  container?: {
    format: string;
    fileSize: number;
    majorBrand?: string | null;
    boxes: FileHealthContainerBox[];
    totalBoxes: number;
    hasMovie: boolean;
    hasMediaData: boolean;
    isFragmented: boolean;
    trailingBytes: number;
    summary: string;
  } | null;
  ffprobe?: {
    status: string;
    exitCode?: number | null;
    formatName?: string | null;
    formatLongName?: string | null;
    durationSeconds?: number | null;
    bitRate?: number | null;
    streamCount?: number | null;
    streams: unknown[];
    formatTags: Record<string, string>;
    errors: string[];
  } | null;
}

export interface FileHealthDiagnostics {
  report: FileHealthDiagnosticsReport;
  markdown: string;
}
