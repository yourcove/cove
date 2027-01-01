import { Fragment, useCallback, useEffect, useMemo, useRef, useState } from "react";
import type { ReactNode } from "react";
import { useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import {
  Bookmark,
  Check,
  ExternalLink,
  FileText,
  Heart,
  Image as ImageIcon,
  Info,
  ListMusic,
  Maximize,
  Minimize,
  ZoomIn,
  Merge,
  Music,
  Repeat,
  Settings2,
  SkipBack,
  SkipForward,
  Trash2,
  Video,
} from "lucide-react";
import { audios, images, videos, texts } from "../api/client";
import type { GroupPlaybackManifestItem } from "../api/types";
import type { Route } from "../router/location";
import type { PlaybackTrackingTarget } from "../utils/interactionTracking";
import { AudioPlayer } from "./AudioPlayer";
import { MediaDetailLayout } from "./MediaDetailLayout/MediaDetailLayout";
import { TextViewer } from "./TextViewer";
import { VideoPlayer } from "./VideoPlayer";
import { createRouteLinkProps } from "./cardNavigation";
import { useAppConfig } from "../state/AppConfigContext";
import { useAuth } from "../auth/AuthContext";
import { canWriteEntity } from "../auth/visibility";
import { AspectRatingsPanel } from "./AspectRatingsPanel";
import { useEntityEngagement } from "../hooks/useEntityEngagement";
import { InteractiveRating } from "./Rating";
import type { BackNavigationAlternative } from "../hooks/useBackNavigation";
import { LoadedImage } from "./LoadedImage";
import { Lightbox, type LightboxImage } from "./Lightbox";
import { useRegisterKeyboardActions, type KeyboardActionRegistration } from "../keyboard/KeyboardShortcutProvider";

/** A playable item; `detailRoute` replaces the segment link for items that are not stored segments, such as spans. */
export type CompilationPlayerItem = GroupPlaybackManifestItem & { detailRoute?: Route };

interface Props {
  /** The group being played. Without one the player plays an ad hoc list, untracked against any group. */
  groupId?: number;
  groupName: string;
  items: CompilationPlayerItem[];
  /** Identifies the list for per-list player state; defaults to the group. */
  sourceKey?: string;
  /** Where the Current tab's return button leads; defaults to the group. */
  returnTarget?: { route: Route; label: string };
  /** The full list length when `items` is only the part loaded so far. */
  totalCount?: number;
  /** More items follow the loaded ones; reaching the end then waits for them instead of stopping or looping. */
  hasMore?: boolean;
  /** Asked for more items when playback nears the end of the loaded ones. */
  onNearEnd?: () => void;
  /** Tracking for plays of an ad hoc list, which has no group to attribute them to. */
  getPlaybackTracking?: (item: CompilationPlayerItem) => PlaybackTrackingTarget;
  /** Shown above the playback controls, e.g. when more items failed to load. */
  notice?: ReactNode;
  /**
   * Takes the item out of the group being played. Given only when the viewer may edit the group;
   * the list passed as `items` is expected to drop the item once this resolves.
   */
  onRemoveItem?: (item: CompilationPlayerItem) => Promise<unknown>;
  onNavigate: (r: any) => void;
  embedded?: boolean;
  backLabel?: string;
  onGoBack?: () => void;
  backAlternative?: BackNavigationAlternative;
}

type CompilationTab = "playlist" | "options";
type MediaKind = "video" | "audio" | "image" | "text" | "unknown";
type TypeFilterKey = "videos" | "segments" | "images" | "texts" | "audios";

const DEFAULT_IMAGE_DISPLAY_DURATION_SEC = 6;
const DEFAULT_TEXT_DISPLAY_DURATION_SEC = 12;
const NEAR_END_ITEM_COUNT = 5;
// A horizontal swipe on the media changes item: far enough, quick enough, and clearly not a scroll.
const SWIPE_MIN_DISTANCE_PX = 70;
const SWIPE_MAX_DURATION_MS = 700;
const SWIPE_AXIS_RATIO = 2;
/** The strip at the bottom of the media where a video's seek bar lives; drags that start there are seeks. */
const SWIPE_CONTROLS_STRIP_PX = 88;
const THUMBNAIL_MAX_PX = 320;
/** Tags shown in the playing row before the rest are counted. */
const PLAYING_TAG_LIMIT = 12;
const TYPE_FILTERS: { key: TypeFilterKey; label: string }[] = [
  { key: "videos", label: "Videos" },
  { key: "segments", label: "Segments" },
  { key: "images", label: "Images" },
  { key: "texts", label: "Texts" },
  { key: "audios", label: "Audios" },
];

export function CompilationPlayer({
  groupId,
  groupName,
  items,
  sourceKey,
  returnTarget,
  totalCount,
  hasMore = false,
  onNearEnd,
  getPlaybackTracking,
  notice,
  onRemoveItem,
  onNavigate,
  embedded = false,
  backLabel,
  onGoBack,
  backAlternative,
}: Props) {
  const { config, configLoading } = useAppConfig();
  const automaticPlayback = config?.ui.autostartVideo ?? false;
  const playbackIntentSetRef = useRef(false);
  const playbackActiveRef = useRef(automaticPlayback);
  // Moving to the next item with autoplay hides its poster so the transition does not flash it. The
  // choice belongs to the list it was made in, so opening another group or list shows posters again.
  const scopeKey = sourceKey ?? `group:${groupId}`;
  const returnRoute =
    returnTarget ?? (groupId != null ? { route: { page: "group", id: groupId }, label: "Back to group" } : undefined);
  const [transitionPosterState, setTransitionPosterState] = useState({ scopeKey, suppressed: false });
  const transitionPosterSuppressed = transitionPosterState.scopeKey === scopeKey && transitionPosterState.suppressed;
  const seekRef = useRef<((time: number) => void) | null>(null);
  // Set when playback reached the end of the loaded items while more were still to come.
  const pendingAdvanceRef = useRef(false);
  const [currentItemIndex, setCurrentItemIndex] = useState(0);
  const [loopCompilation, setLoopCompilation] = useState(false);
  const [autostart, setAutostart] = useState(automaticPlayback);
  const [autostartToken, setAutostartToken] = useState(0);
  const [activeTab, setActiveTab] = useState<CompilationTab>("playlist");
  const [enabledTypes, setEnabledTypes] = useState<Record<TypeFilterKey, boolean>>({
    videos: true,
    segments: true,
    images: true,
    texts: true,
    audios: true,
  });
  const [imageDisplayDurationSec, setImageDisplayDurationSec] = useState(DEFAULT_IMAGE_DISPLAY_DURATION_SEC);
  const [textDisplayDurationSec, setTextDisplayDurationSec] = useState(DEFAULT_TEXT_DISPLAY_DURATION_SEC);

  useEffect(() => {
    if (configLoading || playbackIntentSetRef.current) return;
    setAutostart(automaticPlayback);
    playbackActiveRef.current = automaticPlayback;
  }, [automaticPlayback, configLoading]);

  const visibleItems = useMemo(
    () => items.filter((manifestItem) => enabledTypes[getTypeFilterKey(manifestItem)]),
    [enabledTypes, items],
  );

  // Keep the index inside the filtered list when type filters or items shrink it.
  const clampedItemIndex = visibleItems.length === 0 ? 0 : Math.min(currentItemIndex, visibleItems.length - 1);
  if (clampedItemIndex !== currentItemIndex) {
    setCurrentItemIndex(clampedItemIndex);
  }

  const item = visibleItems[currentItemIndex];
  const nextItem = visibleItems[currentItemIndex + 1] ?? (loopCompilation ? visibleItems[0] : undefined);
  const currentVideoId = getVideoId(item);
  const currentAudioId = getAudioId(item);
  const currentImageId = getImageId(item);
  const currentTextId = getTextId(item);
  const nextVideoId = getVideoId(nextItem);
  const nextAudioId = getAudioId(nextItem);
  const nextImageId = getImageId(nextItem);
  const nextTextId = getTextId(nextItem);

  const { data: currentVideo, isLoading: currentVideoLoading } = useQuery({
    queryKey: ["video", currentVideoId],
    queryFn: () => videos.get(currentVideoId!),
    enabled: currentVideoId != null,
  });
  const { data: currentAudio, isLoading: currentAudioLoading } = useQuery({
    queryKey: ["audio", currentAudioId],
    queryFn: () => audios.get(currentAudioId!),
    enabled: currentAudioId != null,
  });
  const {
    data: currentTextContent,
    isLoading: currentTextLoading,
    isError: currentTextError,
  } = useQuery({
    queryKey: ["text", currentTextId, "content"],
    queryFn: () => texts.content(currentTextId!),
    enabled: currentTextId != null,
  });
  useQuery({
    queryKey: ["video", nextVideoId],
    queryFn: () => videos.get(nextVideoId!),
    enabled: nextVideoId != null,
    staleTime: 60_000,
  });
  useQuery({
    queryKey: ["audio", nextAudioId],
    queryFn: () => audios.get(nextAudioId!),
    enabled: nextAudioId != null,
    staleTime: 60_000,
  });
  useQuery({
    queryKey: ["text", nextTextId, "content"],
    queryFn: () => texts.content(nextTextId!),
    enabled: nextTextId != null,
    staleTime: 60_000,
  });

  const currentFile = currentVideo?.files.find((file) => file.id === currentVideo.primaryFileId);
  const currentAudioFile = currentAudio?.files
    .slice()
    .sort((left, right) => right.duration - left.duration || left.id - right.id)[0];
  const mediaKind = getMediaKind(item);
  const itemIsVideo = mediaKind === "video";
  const itemIsAudio = mediaKind === "audio";
  const itemIsImage = mediaKind === "image";
  const itemIsText = mediaKind === "text";
  const itemLoading = itemIsAudio
    ? currentAudioLoading
    : itemIsVideo
      ? currentVideoLoading
      : itemIsText
        ? currentTextLoading
        : false;
  const currentPlayable = itemIsAudio
    ? currentAudioId != null
    : itemIsVideo
      ? !!currentFile
      : itemIsImage
        ? currentImageId != null
        : itemIsText
          ? currentTextId != null
          : false;
  const videoSourceStart = currentVideo?.parentVideoId != null ? (currentVideo.clipStartSec ?? 0) : 0;
  const videoSourceEnd =
    currentVideo?.parentVideoId != null
      ? (currentVideo.clipEndSec ?? currentFile?.duration ?? 0)
      : (currentFile?.duration ?? 0);
  const videoItemStart = videoSourceStart + (item?.startSec ?? 0);
  const videoItemEnd = item?.endSec != null ? Math.min(videoSourceEnd, videoSourceStart + item.endSec) : videoSourceEnd;
  const playbackStart = itemIsVideo ? videoItemStart : (item?.startSec ?? 0);
  const displayDurationSec = item ? getDisplayDurationSec(item, imageDisplayDurationSec, textDisplayDurationSec) : 0;
  const clipEnd = item
    ? itemIsImage || itemIsText
      ? displayDurationSec
      : itemIsVideo
        ? videoItemEnd
        : (item.endSec ?? currentAudioFile?.duration ?? item.startSec + (item.durationSec ?? 0))
    : 0;
  const clipDuration = item
    ? itemIsImage || itemIsText
      ? displayDurationSec
      : Math.max(0, clipEnd - (itemIsVideo ? videoItemStart : item.startSec))
    : 0;

  useEffect(() => {
    seekRef.current = null;
  }, [item?.groupItemId]);

  useEffect(() => {
    if (!autostart || !item || itemLoading || !currentPlayable) {
      return;
    }

    seekRef.current?.(playbackStart);
  }, [autostart, autostartToken, currentPlayable, item, itemLoading, playbackStart]);

  const moveToItem = useCallback(
    (nextIndex: number, shouldAutoPlay = false) => {
      // Choosing an item replaces any wait for the next page.
      pendingAdvanceRef.current = false;
      if (visibleItems.length === 0) {
        return;
      }

      const boundedIndex = Math.min(visibleItems.length - 1, Math.max(0, nextIndex));
      if (boundedIndex === currentItemIndex) return;
      setTransitionPosterState({ scopeKey, suppressed: shouldAutoPlay });
      if (!shouldAutoPlay) playbackIntentSetRef.current = true;
      if (shouldAutoPlay) {
        playbackActiveRef.current = true;
        setAutostart(true);
        setAutostartToken((value) => value + 1);
      } else {
        playbackActiveRef.current = false;
        setAutostart(false);
      }
      setCurrentItemIndex(boundedIndex);
    },
    [currentItemIndex, scopeKey, visibleItems.length],
  );

  // A partly loaded list asks for more while a few items are still ahead, so playback never runs dry.
  useEffect(() => {
    if (onNearEnd && visibleItems.length > 0 && currentItemIndex >= visibleItems.length - NEAR_END_ITEM_COUNT) {
      onNearEnd();
    }
  }, [currentItemIndex, onNearEnd, visibleItems.length]);

  const advanceToNextItem = useCallback(() => {
    if (currentItemIndex + 1 < visibleItems.length) {
      moveToItem(currentItemIndex + 1, true);
      return;
    }

    // The end of the loaded items is not the end of the list: wait for the next page, then carry on.
    if (hasMore) {
      pendingAdvanceRef.current = true;
      onNearEnd?.();
      return;
    }

    if (loopCompilation && visibleItems.length > 0) {
      moveToItem(0, true);
    }
  }, [currentItemIndex, hasMore, loopCompilation, moveToItem, onNearEnd, visibleItems.length]);

  const canGoPrevious = !!item && (currentItemIndex > 0 || (loopCompilation && visibleItems.length > 1));
  const canGoNext = !!item && (currentItemIndex < visibleItems.length - 1 || loopCompilation || hasMore);
  const goPrevious = useCallback(() => {
    if (!canGoPrevious) return;
    // Looping wraps backwards too, from the first item to the last.
    moveToItem(currentItemIndex > 0 ? currentItemIndex - 1 : visibleItems.length - 1, true);
  }, [canGoPrevious, currentItemIndex, moveToItem, visibleItems.length]);
  const goNext = useCallback(() => {
    if (!canGoNext) return;
    if (currentItemIndex + 1 < visibleItems.length) moveToItem(currentItemIndex + 1, true);
    else advanceToNextItem();
  }, [advanceToNextItem, canGoNext, currentItemIndex, moveToItem, visibleItems.length]);

  // An item that plays from a sub-group belongs to that group, not the one being played.
  const canRemoveCurrentItem = !!onRemoveItem && !!item && item.sourceGroupId == null;
  const removeItemMutation = useMutation({
    mutationFn: (target: CompilationPlayerItem) => onRemoveItem!(target),
    onSuccess: () => {
      // The item after the removed one takes its place; it carries on playing if this one was.
      pendingAdvanceRef.current = false;
      if (!playbackActiveRef.current) return;
      setTransitionPosterState({ scopeKey, suppressed: true });
      setAutostart(true);
      setAutostartToken((value) => value + 1);
    },
  });
  const removeCurrentItem = () => {
    if (!canRemoveCurrentItem || removeItemMutation.isPending) return;
    removeItemMutation.mutate(item);
  };

  // Rebuilt every render: useRegisterKeyboardActions forwards each key press to the latest actions and only
  // re-registers when the ids or enabled states change.
  const keyboardActions: KeyboardActionRegistration[] = [
    { id: "detail.previous", action: goPrevious, surface: "detail", enabled: canGoPrevious },
    { id: "detail.next", action: goNext, surface: "detail", enabled: canGoNext },
    { id: "compilation.loop", action: () => setLoopCompilation((value) => !value), surface: "detail" },
    { id: "compilation.removeItem", action: removeCurrentItem, surface: "detail", enabled: canRemoveCurrentItem },
  ];
  useRegisterKeyboardActions(keyboardActions);

  const swipeStartRef = useRef<{ x: number; y: number; time: number } | null>(null);
  const handleTouchStart = (event: React.TouchEvent<HTMLDivElement>) => {
    swipeStartRef.current = null;
    if (event.touches.length !== 1) return;
    const touch = event.touches[0];
    const target = event.target as Element | null;
    // Controls keep their own gestures: buttons, sliders, and the seek bar along the bottom of a video.
    if (target?.closest('button, a, input, select, textarea, [role="slider"], .touch-none')) return;
    const bounds = event.currentTarget.getBoundingClientRect();
    if (touch.clientY > bounds.bottom - SWIPE_CONTROLS_STRIP_PX) return;
    swipeStartRef.current = { x: touch.clientX, y: touch.clientY, time: event.timeStamp };
  };
  const handleTouchEnd = (event: React.TouchEvent<HTMLDivElement>) => {
    const start = swipeStartRef.current;
    swipeStartRef.current = null;
    const touch = event.changedTouches[0];
    if (!start || !touch || event.touches.length > 0) return;
    const deltaX = touch.clientX - start.x;
    const deltaY = touch.clientY - start.y;
    if (
      event.timeStamp - start.time > SWIPE_MAX_DURATION_MS ||
      Math.abs(deltaX) < SWIPE_MIN_DISTANCE_PX ||
      Math.abs(deltaX) < Math.abs(deltaY) * SWIPE_AXIS_RATIO
    ) {
      return;
    }
    // Swiping left pulls the next item in, as in any gallery.
    if (deltaX < 0) goNext();
    else goPrevious();
  };

  // The full image viewer (zoom, pan, full screen) over the player, opened from an image item.
  const [viewerOpen, setViewerOpen] = useState(false);
  // Full screen belongs to the stage, not to one item's player, so it carries over from a video to
  // an image or a text and back until it is turned off.
  const stageRef = useRef<HTMLDivElement | null>(null);
  const [stageFullscreen, setStageFullscreen] = useState(false);
  useEffect(() => {
    const sync = () => setStageFullscreen(stageRef.current != null && document.fullscreenElement === stageRef.current);
    document.addEventListener("fullscreenchange", sync);
    return () => document.removeEventListener("fullscreenchange", sync);
  }, []);
  const toggleStageFullscreen = useCallback(() => {
    if (document.fullscreenElement) {
      void document.exitFullscreen();
      return;
    }
    void stageRef.current?.requestFullscreen?.();
  }, []);
  const activePlaylistRowRef = useRef<HTMLDivElement | null>(null);
  useEffect(() => {
    if (activeTab === "playlist") activePlaylistRowRef.current?.scrollIntoView?.({ block: "nearest" });
  }, [activeTab, currentItemIndex]);

  useEffect(() => {
    if (!pendingAdvanceRef.current || currentItemIndex + 1 >= visibleItems.length) return;
    pendingAdvanceRef.current = false;
    moveToItem(currentItemIndex + 1, true);
  }, [currentItemIndex, moveToItem, visibleItems.length]);

  useEffect(() => {
    if (!autostart || !item || itemLoading || viewerOpen || (!itemIsImage && !itemIsText) || displayDurationSec <= 0) {
      return;
    }

    const timeoutId = window.setTimeout(() => advanceToNextItem(), displayDurationSec * 1000);
    return () => window.clearTimeout(timeoutId);
  }, [advanceToNextItem, autostart, displayDurationSec, item, itemIsImage, itemIsText, itemLoading, viewerOpen]);

  const toggleType = useCallback((key: TypeFilterKey) => {
    setEnabledTypes((current) => ({ ...current, [key]: !current[key] }));
  }, []);

  const openCurrentItem = useCallback(() => {
    if (!item) {
      return;
    }

    if (item.detailRoute) {
      onNavigate(item.detailRoute);
      return;
    }
    if (item.segmentId != null) {
      onNavigate({ page: "segment", id: item.segmentId });
      return;
    }
    if (currentAudioId != null) {
      onNavigate({ page: "audio", id: currentAudioId });
      return;
    }
    if (currentImageId != null) {
      onNavigate({ page: "image", id: currentImageId });
      return;
    }
    if (currentTextId != null) {
      onNavigate({ page: "text", id: currentTextId });
      return;
    }
    if (currentVideoId != null) {
      onNavigate({ page: "video", id: currentVideoId, seekTo: videoItemStart });
    }
  }, [currentAudioId, currentImageId, currentVideoId, currentTextId, item, onNavigate, videoItemStart]);

  const tabs = useMemo(
    () => [
      { key: "playlist", label: "Playlist", icon: <ListMusic className="h-4 w-4" />, count: visibleItems.length },
      {
        key: "options",
        label: "Options",
        icon: <Settings2 className="h-4 w-4" />,
        // How many items the type switches are hiding; nothing when all are shown.
        count: items.length - visibleItems.length || undefined,
      },
    ],
    [items.length, visibleItems.length],
  );

  const currentTitle = item ? getItemTitle(item) : "No playable item";
  // A list whose total is unknown says how many it has so far; one with a known total shows that total
  // wherever every loaded item is shown.
  const listTotalLabel = totalCount != null ? String(totalCount) : hasMore ? `${items.length}+` : String(items.length);
  const playingTotalLabel = !hasMore
    ? String(visibleItems.length)
    : totalCount != null && visibleItems.length === items.length
      ? String(totalCount)
      : `${visibleItems.length}+`;
  // A segment also opens on its source video, at the segment's start, beside opening the segment itself.
  const currentSegmentVideoRoute = item ? (getSegmentItemLinks(item)?.video ?? null) : null;
  // Plays of an ad hoc list belong to no group, so the video player tracks them as plain video plays.
  const currentPlaybackTracking: PlaybackTrackingTarget | undefined =
    item && groupId == null
      ? getPlaybackTracking?.(item)
      : item && groupId != null
        ? {
            hostType: "group",
            hostId: groupId,
            surface: "compilation",
            scopeKey: `group:${groupId}`,
            parentHostType: "group",
            parentHostId: groupId,
            itemHostType: item.hostType,
            itemHostId: item.hostId,
            groupItemId: item.groupItemId,
            segmentId: item.segmentId ?? undefined,
            clipStartSec: itemIsVideo ? videoItemStart : item.startSec,
            clipEndSec: itemIsVideo ? videoItemEnd : (item.endSec ?? null),
            context: {
              videoId: item.videoId ?? undefined,
              audioId: item.audioId ?? undefined,
              imageId: item.imageId ?? undefined,
              textId: item.textId ?? undefined,
              segmentId: item.segmentId ?? undefined,
              itemIndex: currentItemIndex,
            },
          }
        : undefined;
  // Images and texts have no player of their own, so previous and next sit under them, where a
  // video's are. An image also gets the viewer, which is where zoom and full screen live.
  const stageControls = (forImage: boolean) => (
    <div className="flex shrink-0 items-center justify-between gap-2 border-t border-border bg-card/80 px-2 py-1">
      <div className="flex items-center gap-1">
        <ToolbarButton
          label="Previous item"
          onClick={goPrevious}
          disabled={!canGoPrevious}
          icon={<SkipBack className="h-4 w-4" />}
        />
        <ToolbarButton
          label="Next item"
          onClick={goNext}
          disabled={!canGoNext}
          icon={<SkipForward className="h-4 w-4" />}
        />
        <span className="pl-1 text-xs text-muted">
          {currentItemIndex + 1} / {visibleItems.length}
        </span>
      </div>
      <div className="flex items-center gap-1">
        {forImage ? (
          <ToolbarButton label="Zoom" onClick={() => setViewerOpen(true)} icon={<ZoomIn className="h-4 w-4" />} />
        ) : null}
        <ToolbarButton
          label={stageFullscreen ? "Exit fullscreen" : "Enter fullscreen"}
          onClick={toggleStageFullscreen}
          icon={stageFullscreen ? <Minimize className="h-4 w-4" /> : <Maximize className="h-4 w-4" />}
        />
      </div>
    </div>
  );

  const viewerImages: LightboxImage[] =
    viewerOpen && item
      ? [
          {
            id: currentImageId ?? item.hostId,
            src: item.src || images.imageUrl(currentImageId ?? item.hostId),
            title: currentTitle,
          },
        ]
      : [];

  const playerMedia = (
    <div
      ref={stageRef}
      data-testid="compilation-stage"
      className="relative flex min-h-0 min-w-0 max-w-full flex-1 flex-col overflow-hidden bg-black"
      onTouchStart={handleTouchStart}
      onTouchEnd={handleTouchEnd}
      onTouchCancel={() => {
        swipeStartRef.current = null;
      }}
    >
      {renderPreloads(nextVideoId, nextAudioId, nextImageId)}
      {viewerOpen && viewerImages.length > 0 ? (
        <Lightbox
          images={viewerImages}
          initialIndex={0}
          open
          onClose={() => setViewerOpen(false)}
          wrap={false}
          totalCount={1}
        />
      ) : null}
      {!item ? (
        <div className="flex flex-1 items-center justify-center px-6 text-center text-sm text-secondary">
          No compilation items match the active filters.
        </div>
      ) : itemLoading ? (
        <div className="flex flex-1 items-center justify-center text-sm text-secondary">Loading item playback...</div>
      ) : itemIsVideo && currentFile && currentVideoId != null ? (
        <div className="flex min-h-0 min-w-0 max-w-full flex-1 overflow-hidden bg-black">
          <VideoPlayer
            streamUrl={videos.streamUrl(currentVideoId)}
            posterUrl={
              transitionPosterSuppressed ? undefined : (item.posterPath ?? videos.screenshotUrl(currentVideoId))
            }
            format={currentFile.format}
            videoCodec={currentFile.videoCodec}
            audioCodec={currentFile.audioCodec}
            audioTracks={currentFile.probe?.audioTracks}
            subtitleTracks={currentFile.probe?.subtitleTracks}
            sourceDetails={currentFile}
            duration={currentFile.duration}
            resumeTime={videoItemStart}
            videoId={currentVideoId}
            extensionSurface="compilation"
            fullscreenTargetRef={stageRef}
            interactionResetKey={`${scopeKey}:item:${item.groupItemId}`}
            detections={[]}
            captions={currentFile.captions}
            onPlay={() => {
              playbackIntentSetRef.current = true;
              playbackActiveRef.current = true;
              setAutostart(false);
            }}
            onPlaybackStateChange={(playing) => {
              if (playing || !autostart) playbackActiveRef.current = playing;
            }}
            onSeekRegister={(fn) => {
              seekRef.current = fn;
              if (autostart && item && !itemLoading && currentPlayable) {
                fn(videoItemStart);
              }
            }}
            autostart={autostart}
            autostartToken={autostartToken}
            playbackTracking={currentPlaybackTracking}
            onEnded={advanceToNextItem}
            onPrev={canGoPrevious ? goPrevious : undefined}
            onNext={canGoNext ? goNext : undefined}
            clip={{ start: videoItemStart, end: videoItemEnd, loop: false }}
          />
        </div>
      ) : itemIsAudio && currentAudioId != null ? (
        <div className="flex min-h-0 min-w-0 max-w-full flex-1 overflow-hidden bg-black p-4 sm:p-6">
          <AudioPlayer
            streamUrl={audios.streamUrl(currentAudioId)}
            format={currentAudioFile?.format ?? item.format ?? "audio"}
            duration={currentAudioFile?.duration ?? item.durationSec ?? 0}
            title={item.title || currentAudio?.title || currentAudioFile?.basename || `Audio ${currentAudioId}`}
            subtitle={
              [
                currentAudio?.performers
                  ?.map((performer) => performer.name)
                  .filter(Boolean)
                  .join(", "),
                currentAudio?.studioName,
              ]
                .filter(Boolean)
                .join(" • ") || undefined
            }
            hasVideoTrack={currentAudioFile?.hasVideoTrack ?? item.hasVideoTrack}
            resumeTime={item.startSec}
            onPlay={() => {
              playbackIntentSetRef.current = true;
              playbackActiveRef.current = true;
              setAutostart(false);
            }}
            onPlaybackStateChange={(playing) => {
              if (playing || !autostart) playbackActiveRef.current = playing;
            }}
            onSeekRegister={(fn) => {
              seekRef.current = fn;
              if (autostart && item && !itemLoading && currentPlayable) {
                fn(item.startSec);
              }
            }}
            autostart={autostart}
            autostartToken={autostartToken}
            playbackTracking={currentPlaybackTracking}
            onEnded={advanceToNextItem}
            clip={{ start: item.startSec, end: item.endSec ?? null, loop: false }}
          />
        </div>
      ) : itemIsImage && currentImageId != null ? (
        <div className="flex min-h-0 flex-1 flex-col bg-black">
          <button
            type="button"
            onClick={() => setViewerOpen(true)}
            title="Open in the image viewer"
            aria-label="Open in the image viewer"
            className="flex min-h-0 flex-1 cursor-zoom-in items-center justify-center p-4"
          >
            <LoadedImage
              src={item.src || images.imageUrl(currentImageId)}
              alt={currentTitle}
              className="max-h-full max-w-full object-contain"
            />
          </button>
          {stageControls(true)}
        </div>
      ) : itemIsText && currentTextId != null ? (
        <div className="flex min-h-0 flex-1 flex-col bg-background">
          <div className="flex min-h-0 flex-1 p-3 sm:p-4">
            {currentTextError || currentTextContent?.format?.trim().toLowerCase() === "pdf" ? (
              <iframe
                title={currentTitle}
                src={item.src || texts.fileUrl(currentTextId)}
                className="h-full min-h-[28rem] w-full rounded-lg border border-border bg-surface"
              />
            ) : (
              <TextViewer
                content={currentTextContent?.content}
                renderMode={currentTextContent?.renderMode}
                className="min-h-0 flex-1 rounded-lg"
              />
            )}
          </div>
          {stageControls(false)}
        </div>
      ) : (
        <div className="flex flex-1 items-center justify-center text-sm text-secondary">
          No playable media is available for this group item.
        </div>
      )}
    </div>
  );

  // Counted from the items shown; a list still loading more has no total yet.
  const totalLengthSec = hasMore
    ? 0
    : visibleItems.reduce((sum, manifestItem) => sum + (getItemLengthSec(manifestItem) ?? 0), 0);

  // Previous and next are here for every kind of item; a video also has them in its own control bar.
  const listHeader = (
    <div className="flex items-center justify-between gap-2">
      <div className="min-w-0 truncate text-xs text-muted">
        {totalLengthSec > 0 ? `${formatRuntime(totalLengthSec)} in total` : null}
      </div>
      <div className="flex shrink-0 items-center gap-1">
        <ToolbarButton
          label="Previous item"
          onClick={goPrevious}
          disabled={!canGoPrevious}
          icon={<SkipBack className="h-4 w-4" />}
        />
        <ToolbarButton
          label="Next item"
          onClick={goNext}
          disabled={!canGoNext}
          icon={<SkipForward className="h-4 w-4" />}
        />
        <ToolbarButton
          label="Loop compilation"
          onClick={() => setLoopCompilation((value) => !value)}
          pressed={loopCompilation}
          icon={<Repeat className="h-4 w-4" />}
        />
      </div>
    </div>
  );

  // The playing row opens to show what is playing: who and what it is, and where to open it.
  const playingSource = itemIsVideo ? currentVideo : itemIsAudio ? currentAudio : undefined;
  const playingTags = playingSource?.tags ?? [];
  const playingPerformers = playingSource?.performers ?? [];
  const reviewTarget: { kind: ReviewKind; id: number } | undefined =
    itemIsVideo && currentVideoId != null
      ? { kind: "video", id: currentVideoId }
      : itemIsAudio && currentAudioId != null
        ? { kind: "audio", id: currentAudioId }
        : itemIsImage && currentImageId != null
          ? { kind: "image", id: currentImageId }
          : undefined;
  const playingDetails = (
    <div className="space-y-2 border-t border-accent/30 px-2 pb-2 pt-2 text-sm text-secondary">
      {reviewTarget ? <PlayingItemReview key={`${reviewTarget.kind}:${reviewTarget.id}`} {...reviewTarget} /> : null}
      {playingSource?.studioName || playingPerformers.length > 0 ? (
        <div className="flex flex-wrap items-center gap-x-2 gap-y-1">
          {playingSource?.studioName ? (
            playingSource.studioId != null ? (
              <DetailLink
                route={{ page: "studio", id: playingSource.studioId }}
                onNavigate={onNavigate}
                className="font-medium text-foreground"
              >
                {playingSource.studioName}
              </DetailLink>
            ) : (
              <span className="font-medium text-foreground">{playingSource.studioName}</span>
            )
          ) : null}
          {playingPerformers.map((performer) => (
            <DetailLink key={performer.id} route={{ page: "performer", id: performer.id }} onNavigate={onNavigate}>
              {performer.name}
            </DetailLink>
          ))}
        </div>
      ) : null}
      {playingTags.length > 0 ? (
        <div className="flex flex-wrap gap-1">
          {playingTags.slice(0, PLAYING_TAG_LIMIT).map((tag) => (
            <DetailLink
              key={tag.id}
              route={{ page: "tag", id: tag.id }}
              onNavigate={onNavigate}
              className="rounded-full border border-border bg-background/60 px-2 py-0.5 text-xs"
            >
              {tag.name}
            </DetailLink>
          ))}
          {playingTags.length > PLAYING_TAG_LIMIT ? (
            <span className="px-1 py-0.5 text-xs text-muted">+{playingTags.length - PLAYING_TAG_LIMIT} more</span>
          ) : null}
        </div>
      ) : null}
      <div className="flex flex-wrap gap-2 pt-1">
        <RowAction onClick={openCurrentItem} icon={<ExternalLink className="h-3.5 w-3.5" />}>
          Open item
        </RowAction>
        {currentSegmentVideoRoute ? (
          <RowAction onClick={() => onNavigate(currentSegmentVideoRoute)} icon={<Video className="h-3.5 w-3.5" />}>
            Open video
          </RowAction>
        ) : null}
        {returnRoute ? <RowAction onClick={() => onNavigate(returnRoute.route)}>{returnRoute.label}</RowAction> : null}
        {canRemoveCurrentItem ? (
          <RowAction
            onClick={removeCurrentItem}
            disabled={removeItemMutation.isPending}
            icon={<Trash2 className="h-3.5 w-3.5" />}
          >
            Remove from group
          </RowAction>
        ) : null}
      </div>
    </div>
  );

  const typeCounts = TYPE_FILTERS.map((filter) => ({ ...filter, count: countItems(items, filter.key) })).filter(
    (filter) => filter.count > 0,
  );
  const hasImages = typeCounts.some((filter) => filter.key === "images");
  const hasTexts = typeCounts.some((filter) => filter.key === "texts");

  const sidebarContent = (
    <div className="space-y-3">
      {notice}
      {activeTab === "playlist" ? (
        <>
          {listHeader}
          <div className="space-y-1.5">
            {visibleItems.map((manifestItem, index) => {
              const active = index === currentItemIndex;
              const segmentLinks = getSegmentItemLinks(manifestItem);
              const subtitle = getItemSubtitle(manifestItem);
              const length = getItemLengthSec(manifestItem);
              // A heading wherever the list moves into a sub-group, or back out to the group itself.
              const sourceGroupId = manifestItem.sourceGroupId ?? null;
              const startsSection =
                sourceGroupId !== (visibleItems[index - 1]?.sourceGroupId ?? null) &&
                (index > 0 || sourceGroupId != null);
              return (
                <Fragment key={manifestItem.groupItemId}>
                  {startsSection ? (
                    <h3 className="truncate px-1 pt-2 text-xs font-semibold uppercase tracking-wide text-muted">
                      {sourceGroupId != null ? manifestItem.sourceGroupName || "Sub-group" : groupName || "Group"}
                    </h3>
                  ) : null}
                  <div
                    ref={active ? activePlaylistRowRef : undefined}
                    className={`w-full min-w-0 rounded-lg border transition-colors ${active ? "border-accent bg-accent/10" : "border-border bg-card/60 hover:border-accent"}`}
                  >
                    <div
                      className={`flex min-w-0 items-center ${active ? "text-accent" : "text-secondary hover:text-foreground"}`}
                    >
                      <button
                        type="button"
                        onClick={() => moveToItem(index, playbackActiveRef.current)}
                        aria-current={active ? "true" : undefined}
                        className="flex min-w-0 flex-1 items-center gap-3 py-1.5 pl-1.5 pr-1 text-left"
                      >
                        {/* The picture and its type badge are decoration; screen readers hear the type after the title. */}
                        <span
                          aria-hidden="true"
                          title={getItemTypeLabel(manifestItem)}
                          className="relative aspect-video h-10 shrink-0 overflow-hidden rounded bg-black/40"
                        >
                          <ItemThumbnail item={manifestItem} />
                          <span className="absolute bottom-0.5 left-0.5 flex h-4 w-4 items-center justify-center rounded bg-black/70 text-white [&>svg]:h-3 [&>svg]:w-3">
                            {getItemIcon(manifestItem)}
                          </span>
                        </span>
                        <span className="min-w-0 flex-1">
                          <span className="block truncate text-sm font-medium" title={getItemTitle(manifestItem)}>
                            {index + 1}. {getItemTitle(manifestItem)}
                          </span>
                          <span className="sr-only">{getItemTypeLabel(manifestItem)}</span>
                          {subtitle ? (
                            <span className="mt-0.5 block truncate text-xs text-muted" title={subtitle}>
                              {subtitle}
                            </span>
                          ) : null}
                        </span>
                      </button>
                      {/* Outside the button, so the row's accessible name stays its title. */}
                      {length != null ? (
                        <span className="shrink-0 px-1.5 text-xs tabular-nums text-muted">{formatClock(length)}</span>
                      ) : null}
                      {segmentLinks ? (
                        <span className="flex shrink-0 items-center pr-1">
                          <a
                            {...createRouteLinkProps<HTMLAnchorElement>(segmentLinks.segment, () =>
                              onNavigate(segmentLinks.segment),
                            )}
                            aria-label={`Open segment ${getItemTitle(manifestItem)}`}
                            title="Open segment"
                            className="flex h-7 w-7 items-center justify-center rounded-md text-muted transition-colors hover:bg-background/70 hover:text-accent"
                          >
                            <Bookmark className="h-4 w-4" aria-hidden="true" />
                          </a>
                          {segmentLinks.video ? (
                            <a
                              {...createRouteLinkProps<HTMLAnchorElement>(segmentLinks.video, () =>
                                onNavigate(segmentLinks.video),
                              )}
                              aria-label={`Open video ${manifestItem.videoTitle || `#${segmentLinks.video.id}`} at ${formatTime(manifestItem.startSec)}`}
                              title="Open video at segment start"
                              className="flex h-7 w-7 items-center justify-center rounded-md text-muted transition-colors hover:bg-background/70 hover:text-accent"
                            >
                              <Video className="h-4 w-4" aria-hidden="true" />
                            </a>
                          ) : null}
                        </span>
                      ) : null}
                    </div>
                    {active ? playingDetails : null}
                  </div>
                </Fragment>
              );
            })}
          </div>
        </>
      ) : null}
      {activeTab === "options" ? (
        <div className="space-y-4">
          <section>
            <div className="mb-2 text-xs font-semibold uppercase tracking-wide text-muted">Play</div>
            <div className="flex flex-wrap gap-2">
              {typeCounts.map((filter) => (
                <button
                  key={filter.key}
                  type="button"
                  aria-pressed={enabledTypes[filter.key]}
                  onClick={() => toggleType(filter.key)}
                  className={`inline-flex items-center gap-2 rounded-full border px-3 py-1 text-sm transition-colors ${enabledTypes[filter.key] ? "border-accent bg-accent/10 text-accent" : "border-border text-muted hover:border-accent hover:text-foreground"}`}
                >
                  {filter.label}
                  <span className="text-xs tabular-nums opacity-70">{filter.count}</span>
                </button>
              ))}
            </div>
          </section>
          {hasImages || hasTexts ? (
            <section>
              <div className="mb-2 text-xs font-semibold uppercase tracking-wide text-muted">Seconds on screen</div>
              <div className="flex flex-wrap gap-2">
                {hasImages ? (
                  <NumberSetting
                    label="Images"
                    value={imageDisplayDurationSec}
                    onChange={setImageDisplayDurationSec}
                    min={0}
                    max={300}
                  />
                ) : null}
                {hasTexts ? (
                  <NumberSetting
                    label="Texts"
                    value={textDisplayDurationSec}
                    onChange={setTextDisplayDurationSec}
                    min={0}
                    max={600}
                  />
                ) : null}
              </div>
            </section>
          ) : null}
        </div>
      ) : null}
    </div>
  );

  const media = playerMedia;

  if (!embedded) {
    return (
      <MediaDetailLayout
        title={groupName}
        subtitle={
          <div className="flex flex-wrap items-center gap-3 text-sm text-secondary">
            <span>
              {visibleItems.length}/{listTotalLabel} item{listTotalLabel === "1" ? "" : "s"}
            </span>
            {item ? (
              <span>
                Now playing {currentItemIndex + 1}/{playingTotalLabel}
              </span>
            ) : null}
            {clipDuration > 0 ? <span>{formatTime(clipDuration)}</span> : null}
          </div>
        }
        backLabel={backLabel}
        onGoBack={onGoBack}
        backAlternative={backAlternative}
        media={media}
        mediaAspectRatio="auto"
        mediaFullBleed
        mediaSticky={false}
        tabs={tabs}
        activeTab={activeTab}
        onTabChange={(key) => setActiveTab(key as CompilationTab)}
      >
        <MediaDetailLayout.Content>{sidebarContent}</MediaDetailLayout.Content>
      </MediaDetailLayout>
    );
  }

  return (
    <article className="flex h-full flex-col bg-card/80">
      <div className="flex flex-wrap items-start justify-between gap-3 border-b border-border px-5 py-4">
        <div>
          <div className="text-xs font-semibold uppercase tracking-wide text-muted">Compilation Playback</div>
          <h2 className="mt-2 text-xl font-semibold text-foreground">{groupName}</h2>
        </div>
        <div className="flex flex-wrap gap-2 text-xs text-secondary">
          <span className="rounded-full border border-border bg-surface px-2 py-1">
            {visibleItems.length}/{listTotalLabel} item{listTotalLabel === "1" ? "" : "s"}
          </span>
          {item ? (
            <span className="rounded-full border border-border bg-surface px-2 py-1">
              Now playing {currentItemIndex + 1}/{playingTotalLabel}
            </span>
          ) : null}
        </div>
      </div>

      {media}

      <div className="space-y-4 p-5">{sidebarContent}</div>
    </article>
  );
}

function ToolbarButton({
  label,
  icon,
  onClick,
  disabled,
  pressed,
}: {
  label: string;
  icon: ReactNode;
  onClick: () => void;
  disabled?: boolean;
  /** Set for toggles, so assistive technology hears whether it is on. */
  pressed?: boolean;
}) {
  return (
    <button
      type="button"
      onClick={onClick}
      disabled={disabled}
      title={label}
      aria-label={label}
      aria-pressed={pressed}
      className={`inline-flex h-9 w-9 items-center justify-center rounded-lg border transition-colors disabled:cursor-not-allowed disabled:opacity-40 ${pressed ? "border-accent bg-accent/10 text-accent" : "border-transparent text-secondary hover:bg-card hover:text-foreground"}`}
    >
      <span className="flex shrink-0" aria-hidden="true">
        {icon}
      </span>
    </button>
  );
}

/** The item's picture where it has one; its type icon otherwise. */
function ItemThumbnail({ item }: { item: GroupPlaybackManifestItem }) {
  const src = getItemThumbnailUrl(item);
  const icon = (
    <span className="flex h-full w-full items-center justify-center text-white/50">{getItemIcon(item)}</span>
  );
  if (!src) return icon;
  return <LoadedImage src={src} alt="" loading="lazy" fallback={icon} className="h-full w-full object-cover" />;
}

type ReviewKind = "video" | "audio" | "image";

function getReviewEntity(kind: ReviewKind, id: number): Promise<{ organized: boolean }> {
  if (kind === "video") return videos.get(id);
  if (kind === "audio") return audios.get(id);
  return images.get(id);
}

function setReviewEntityOrganized(kind: ReviewKind, id: number, organized: boolean): Promise<unknown> {
  if (kind === "video") return videos.update(id, { organized });
  if (kind === "audio") return audios.update(id, { organized });
  return images.update(id, { organized });
}

/**
 * Stars, favourite, organized and the rating breakdown for the playing item, saved as they are on the
 * item's own page. A segment is reviewed as the video it is cut from.
 */
function PlayingItemReview({ kind, id }: { kind: ReviewKind; id: number }) {
  const { user, hasPermission } = useAuth();
  const queryClient = useQueryClient();
  const canEngage = user?.kind === "user" || user?.kind === "system";
  const canWrite = canWriteEntity(kind, hasPermission);
  const { rating, favorite, setRating, setFavorite } = useEntityEngagement(kind, id);
  const { data: entity } = useQuery({ queryKey: [kind, id], queryFn: () => getReviewEntity(kind, id) });
  const organized = entity?.organized ?? false;
  const organizedMutation = useMutation({
    mutationFn: (next: boolean) => setReviewEntityOrganized(kind, id, next),
    onSuccess: (_result, next) => {
      queryClient.setQueryData<{ organized: boolean }>([kind, id], (previous) =>
        previous ? { ...previous, organized: next } : previous,
      );
      queryClient.invalidateQueries({ queryKey: [kind, id] });
      queryClient.invalidateQueries({ queryKey: [`${kind}s`] });
    },
  });
  const canToggleOrganized = canWrite && entity != null;
  const toggleOrganized = () => {
    if (!canToggleOrganized || organizedMutation.isPending) return;
    organizedMutation.mutate(!organized);
  };
  useRegisterKeyboardActions([
    { id: "compilation.organized", action: toggleOrganized, surface: "detail", enabled: canToggleOrganized },
  ]);

  return (
    <div className="space-y-2">
      <div className="flex items-center gap-3">
        <InteractiveRating value={rating} onChange={setRating} readOnly={!canEngage} compact />
        <button
          type="button"
          onClick={() => setFavorite(!favorite)}
          disabled={!canEngage}
          aria-pressed={favorite}
          aria-label="Favorite"
          title="Favorite"
          className={`flex h-7 w-7 items-center justify-center rounded-md transition-colors disabled:cursor-not-allowed disabled:opacity-40 ${favorite ? "text-accent" : "text-muted hover:text-foreground"}`}
        >
          <Heart className="h-4 w-4" fill={favorite ? "currentColor" : "none"} aria-hidden="true" />
        </button>
        {canWrite || organized ? (
          <button
            type="button"
            onClick={toggleOrganized}
            disabled={!canToggleOrganized || organizedMutation.isPending}
            aria-pressed={organized}
            aria-label="Organized"
            title={organized ? "Organized" : "Mark organized"}
            className={`flex h-7 w-7 items-center justify-center rounded-md transition-colors disabled:cursor-not-allowed disabled:opacity-60 ${organized ? "bg-green-600 text-white" : "text-muted hover:text-foreground"}`}
          >
            <Check className="h-4 w-4" aria-hidden="true" />
          </button>
        ) : null}
      </div>
      <AspectRatingsPanel hostType={kind} hostId={id} canRate={canEngage} />
    </div>
  );
}

function DetailLink({
  route,
  onNavigate,
  className = "",
  children,
}: {
  route: Route;
  onNavigate: (r: any) => void;
  className?: string;
  children: ReactNode;
}) {
  return (
    <a
      {...createRouteLinkProps<HTMLAnchorElement>(route, () => onNavigate(route))}
      className={`transition-colors hover:text-accent ${className}`}
    >
      {children}
    </a>
  );
}

function RowAction({
  onClick,
  icon,
  disabled,
  children,
}: {
  onClick: () => void;
  icon?: ReactNode;
  disabled?: boolean;
  children: ReactNode;
}) {
  return (
    <button
      type="button"
      onClick={onClick}
      disabled={disabled}
      className="inline-flex items-center gap-1.5 rounded-md border border-border bg-background/60 px-2 py-1 text-xs text-foreground transition-colors hover:border-accent disabled:cursor-not-allowed disabled:opacity-60"
    >
      {icon ? <span aria-hidden="true">{icon}</span> : null}
      {children}
    </button>
  );
}

function NumberSetting({
  label,
  value,
  onChange,
  min,
  max,
}: {
  label: string;
  value: number;
  onChange: (value: number) => void;
  min: number;
  max: number;
}) {
  return (
    <label className="inline-flex items-center gap-2 rounded-lg border border-border bg-card/60 py-1 pl-3 pr-1 text-sm text-secondary">
      {label}
      <input
        type="number"
        min={min}
        max={max}
        step={1}
        value={value}
        onChange={(event) => onChange(clampNumber(Number(event.target.value), min, max))}
        className="themed-number-input h-7 w-14 rounded-md border border-border bg-background px-2 text-center text-foreground outline-none focus:border-accent"
      />
    </label>
  );
}

function renderPreloads(nextVideoId?: number, nextAudioId?: number, nextImageId?: number) {
  if (nextVideoId == null && nextAudioId == null && nextImageId == null) {
    return null;
  }

  return (
    <div className="hidden" aria-hidden="true">
      {nextVideoId != null ? <video preload="auto" src={videos.streamUrl(nextVideoId)} /> : null}
      {nextAudioId != null ? <audio preload="auto" src={audios.streamUrl(nextAudioId)} /> : null}
      {nextImageId != null ? <LoadedImage src={images.imageUrl(nextImageId)} alt="" /> : null}
    </div>
  );
}

function formatTime(value: number) {
  const totalHundredths = Math.max(0, Math.round(value * 100));
  const hours = Math.floor(totalHundredths / 360000);
  const minutes = Math.floor((totalHundredths % 360000) / 6000);
  const seconds = Math.floor((totalHundredths % 6000) / 100);
  const hundredths = totalHundredths % 100;

  if (hundredths === 0) {
    if (hours > 0) {
      return `${hours}:${String(minutes).padStart(2, "0")}:${String(seconds).padStart(2, "0")}`;
    }

    return `${minutes}:${String(seconds).padStart(2, "0")}`;
  }

  const fractional = hundredths % 10 === 0 ? String(Math.floor(hundredths / 10)) : String(hundredths).padStart(2, "0");

  if (hours > 0) {
    return `${hours}:${String(minutes).padStart(2, "0")}:${String(seconds).padStart(2, "0")}.${fractional}`;
  }

  return `${minutes}:${String(seconds).padStart(2, "0")}.${fractional}`;
}

function getMediaKind(item?: GroupPlaybackManifestItem): MediaKind {
  if (!item) return "unknown";
  if (getImageId(item) != null) return "image";
  if (getTextId(item) != null) return "text";
  if (getAudioId(item) != null) return "audio";
  if (getVideoId(item) != null) return "video";
  return "unknown";
}

function getTypeFilterKey(item: GroupPlaybackManifestItem): TypeFilterKey {
  if (isSegmentItem(item)) return "segments";
  switch (getMediaKind(item)) {
    case "audio":
      return "audios";
    case "image":
      return "images";
    case "text":
      return "texts";
    case "video":
      return "videos";
    default:
      return "videos";
  }
}

function countItems(items: GroupPlaybackManifestItem[], key: TypeFilterKey) {
  return items.filter((item) => getTypeFilterKey(item) === key).length;
}

function getDisplayDurationSec(item: GroupPlaybackManifestItem, imageDurationSec: number, textDurationSec: number) {
  if (getImageId(item) != null) {
    return item.displayDurationSec ?? imageDurationSec;
  }

  if (getTextId(item) != null) {
    return item.displayDurationSec ?? textDurationSec;
  }

  return item.durationSec ?? 0;
}

function getItemThumbnailUrl(item: GroupPlaybackManifestItem) {
  if (item.posterPath) return item.posterPath;
  switch (getMediaKind(item)) {
    case "video":
      return videos.screenshotUrl(getVideoId(item)!);
    case "image":
      return images.thumbnailUrl(getImageId(item)!, THUMBNAIL_MAX_PX);
    default:
      return null;
  }
}

/** A total length in words, to the minute: "1h 12m", "48m", or "under a minute". */
function formatRuntime(totalSec: number) {
  const minutes = Math.round(totalSec / 60);
  if (minutes < 1) return "Under a minute";
  const hours = Math.floor(minutes / 60);
  return hours > 0 ? `${hours}h ${minutes % 60}m` : `${minutes}m`;
}

/** How long a timed item plays for; images and texts have no length of their own. */
function getItemLengthSec(item: GroupPlaybackManifestItem) {
  const mediaKind = getMediaKind(item);
  if (mediaKind !== "video" && mediaKind !== "audio") return null;
  return item.durationSec != null && item.durationSec > 0 ? item.durationSec : null;
}

/** Whole seconds as m:ss or h:mm:ss, for list rows where hundredths would be noise. */
function formatClock(value: number) {
  return formatTime(Math.round(value));
}

function isSegmentItem(item?: GroupPlaybackManifestItem) {
  return item?.hostType === "segment" || item?.segmentId != null;
}

function getVideoId(item?: GroupPlaybackManifestItem) {
  if (!item) {
    return undefined;
  }

  return item.videoId ?? (item.hostType === "video" ? item.hostId : undefined);
}

function getAudioId(item?: GroupPlaybackManifestItem) {
  if (!item) {
    return undefined;
  }

  return item.audioId ?? (item.hostType === "audio" ? item.hostId : undefined);
}

function getImageId(item?: GroupPlaybackManifestItem) {
  if (!item) {
    return undefined;
  }

  return item.imageId ?? (item.hostType === "image" ? item.hostId : undefined);
}

function getTextId(item?: GroupPlaybackManifestItem) {
  if (!item) {
    return undefined;
  }

  return item.textId ?? (item.hostType === "text" ? item.hostId : undefined);
}

function getItemTitle(item: GroupPlaybackManifestItem) {
  return item.title || item.videoTitle || `Untitled ${getItemTypeLabel(item).toLowerCase()}`;
}

/**
 * Segment items name their source video and range, so rows that share a tag name stay distinguishable.
 * Other items have no second line; the row icon already marks their type.
 */
function getItemSubtitle(item: GroupPlaybackManifestItem) {
  if (!isSegmentItem(item)) return null;
  // Only timed media has a range; an image-hosted segment would show a meaningless 0:00.
  const mediaKind = getMediaKind(item);
  const range =
    mediaKind !== "video" && mediaKind !== "audio"
      ? null
      : item.endSec != null
        ? `${formatTime(item.startSec)} - ${formatTime(item.endSec)}`
        : formatTime(item.startSec);
  return [item.videoTitle, range].filter(Boolean).join(" · ");
}

/** Links for a segment item: the segment itself and, for video-hosted segments, the video at its start. */
export function getSegmentItemLinks(item: CompilationPlayerItem): { segment: Route; video: Route | null } | null {
  // The segment page shows video-hosted segments only, so audio- and image-hosted ones get no links.
  const videoId = getVideoId(item);
  if (videoId == null) return null;
  const segmentRoute: Route | null =
    item.detailRoute ?? (item.segmentId != null ? { page: "segment", id: item.segmentId } : null);
  if (!segmentRoute) return null;
  return {
    segment: segmentRoute,
    video:
      videoId != null
        ? item.startSec > 0
          ? { page: "video" as const, id: videoId, seekTo: item.startSec }
          : { page: "video" as const, id: videoId }
        : null,
  };
}

function getItemTypeLabel(item: GroupPlaybackManifestItem) {
  if (isSegmentItem(item)) return "Segment";
  switch (getMediaKind(item)) {
    case "audio":
      return "Audio";
    case "image":
      return "Image";
    case "text":
      return "Text";
    case "video":
      return "Video";
    default:
      return "Item";
  }
}

function getItemIcon(item: GroupPlaybackManifestItem) {
  if (isSegmentItem(item)) return <Merge className="h-4 w-4" />;
  switch (getMediaKind(item)) {
    case "audio":
      return <Music className="h-4 w-4" />;
    case "image":
      return <ImageIcon className="h-4 w-4" />;
    case "text":
      return <FileText className="h-4 w-4" />;
    case "video":
      return <Video className="h-4 w-4" />;
    default:
      return <Info className="h-4 w-4" />;
  }
}

function clampNumber(value: number, min: number, max: number) {
  if (!Number.isFinite(value)) {
    return min;
  }

  return Math.min(max, Math.max(min, Math.round(value)));
}
