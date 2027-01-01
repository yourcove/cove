import { useOverlayFocus } from "../hooks/useOverlayFocus";
import {
  useCallback,
  useEffect,
  useEffectEvent,
  useLayoutEffect,
  useMemo,
  useRef,
  useState,
  type CSSProperties,
  type RefObject,
} from "react";
import { createPortal } from "react-dom";
import { usePersistedFlag } from "../hooks/usePersistedFlag";
import { usePublishActiveMedia } from "./ActiveMedia";
import {
  AudioLines,
  Eye,
  EyeOff,
  EllipsisVertical,
  Maximize,
  Minimize,
  Pause,
  PictureInPicture2,
  Play,
  Repeat,
  Repeat1,
  SkipBack,
  SkipForward,
  Subtitles,
  Volume2,
  VolumeX,
} from "lucide-react";
import { videos } from "../api/client";
import { shiftTextTrackCues, type CueOriginalTimes } from "../utils/captionCueOffset";
import { HLS_MIME_TYPE, supportsNativeHls, transcodeSource } from "../utils/transcodeSource";
import type { ViewerControls } from "../vr/immersiveVideo";
import type { Detection, Segment, VideoFileAudioTrack, VideoFileSubtitleTrack, VrDescriptor } from "../api/types";
import { subtitleOptions, type CaptionFile, type SubtitleOption } from "../utils/subtitleOptions";
import {
  audioTrackLabels,
  initialAudioTrack,
  supportsDirectAudioTrack,
  withAudioTrack,
} from "../utils/audioTrackSelection";
import { isFaceDetection, isLinkedFaceDetection, type FaceOverlayInfo } from "../utils/faceDetections";
import { DetectionBoxes, type DetectionOverlay } from "./DetectionBoxes";
import { EnterVrButton } from "./EnterVrButton";
import { ExtensionErrorBoundary } from "./ExtensionErrorBoundary";
import { playsDirectFormat, type VideoEngineElement, type VideoEngineProps, type VideoStreamKind } from "./VideoEngine";
import { useVideoEngines, type ResolvedVideoEngine } from "./useVideoEngines";
import { FLAT_VR } from "../vr/immersiveVideo";
import { createPlaybackTracker, trackInteraction, type PlaybackTrackingTarget } from "../utils/interactionTracking";
import { useAppConfig } from "../state/AppConfigContext";
import { ExtensionSlot, useHasExtensionSlot, type SlotEntry } from "../router/RouteRegistry";
import {
  EMPTY_MEDIA_PLAYER_INTERACTION,
  MEDIA_PLAYER_ACTIONS_SLOT,
  MEDIA_PLAYER_OVERLAY_SLOT,
  type MediaPlayerExtensionContext,
  type MediaPlayerInteractionModeOptions,
  type MediaPlayerInteractionSnapshot,
  type MediaPlayerSurface,
} from "./MediaPlayerExtension";
import { useSubtitleTrack } from "./useSubtitleTrack";
import { useHeldVideoFrame } from "./useHeldVideoFrame";
import { useMediaRecoveryController } from "./useMediaRecoveryController";
import { useFrozenVideoWatchdog } from "./useFrozenVideoWatchdog";
import {
  decideInitialPlayback,
  isBrowserCompatibleAudio,
  needsCodecProbe,
  probeVideoStreamDecoding,
  staticTranscodeReason,
  type CodecDecodeVerdict,
} from "../utils/directPlayCapability";
import type { HevcSourceDetails } from "../utils/hevcDirectPlay";
import { serverAwareFetch } from "../state/serverAvailability";
import { useKeySequence } from "../hooks/useKeySequence";
import { isPlainEscape } from "../keyboard/keybindings";
import { hasPageKeyboardOverlay } from "../utils/overlayState";
import { useDoubleTapSeek } from "../hooks/useDoubleTapSeek";
import { DoubleTapSeekIndicator } from "./DoubleTapSeekIndicator";
import { findSpriteIndex, spriteTileStyle, type VideoSprites } from "../hooks/useVideoSprites";
import { usePopoverPosition } from "../hooks/usePopoverPosition";

export type { FaceOverlayInfo };

const VOLUME_KEY = "cove-video-player-volume";
const MUTED_KEY = "cove-video-player-muted";
const FACE_OVERLAY_KEY = "cove.player.faceOverlay";
const PLAYBACK_RATES = [0.25, 0.5, 0.75, 1, 1.25, 1.5, 2] as const;
const CLIP_BOUNDARY_TOLERANCE_SEC = 0.05;
/** Seek-bar preview tiles fit inside this box, and inside the room above the bar. */
const SEEK_PREVIEW_BOX = { width: 160, height: 90 };
const SEEK_PREVIEW_COMPACT_BOX = { width: 120, height: 68 };
/** Vertical space the preview needs besides its tile: margin above the bar, time label and border. */
const SEEK_PREVIEW_CHROME_PX = 30;
/** Width of the time label when there is no tile to show; fits hours, minutes and seconds. */
const SEEK_TIME_LABEL_WIDTH = 56;
// The long skip (Shift+Up/Down), for jumping through a long video faster than the 10 s skip.
const LONG_SKIP_SECONDS = 60;
const SOURCE_PROBE_TIMEOUT_MS = 5_000;
const MEDIA_EVENT_TYPES = [
  "loadedmetadata",
  "loadeddata",
  "error",
  "waiting",
  "stalled",
  "canplay",
  "playing",
  "play",
  "pause",
  "seeking",
  "seeked",
  "timeupdate",
  "progress",
  "ended",
] as const;

function useMediaQuery(query: string) {
  const [matches, setMatches] = useState(
    () => typeof window !== "undefined" && typeof window.matchMedia === "function" && window.matchMedia(query).matches,
  );

  useEffect(() => {
    if (typeof window === "undefined" || typeof window.matchMedia !== "function") return;
    const mediaQuery = window.matchMedia(query);
    const sync = () => setMatches(mediaQuery.matches);
    sync();
    if (typeof mediaQuery.addEventListener === "function") {
      mediaQuery.addEventListener("change", sync);
      return () => mediaQuery.removeEventListener("change", sync);
    }

    mediaQuery.addListener(sync);
    return () => mediaQuery.removeListener(sync);
  }, [query]);

  return matches;
}

// Sentinel quality meaning "transcode at the source resolution" — used as a fallback when no
// smaller transcode-ladder entries are available (e.g. a sub-360p source).
const SOURCE_TRANSCODE_QUALITY = "Source";
const NO_AUDIO_TRACKS: readonly VideoFileAudioTrack[] = [];

function roundPlaybackTime(value: number) {
  return Math.round(value * 1000) / 1000;
}

function getConfiguredPlaybackStartTime(duration: number, startPercent: number, minDuration: number) {
  if (!Number.isFinite(duration) || duration <= 0 || startPercent <= 0 || duration < minDuration) {
    return undefined;
  }

  return roundPlaybackTime((duration * Math.min(95, Math.max(0, startPercent))) / 100);
}

/**
 * Repositions the host video player.
 *
 * `forcePlay` defaults to `true` for backward compatibility. Pass `false` to preserve the
 * player's current playing or paused state, which is useful for selection and frame-review tools.
 */
export type VideoPlayerSeek = (time: number, forcePlay?: boolean) => void;

/**
 * Imperative controls for a consumer that renders Cove's reusable `VideoPlayer`.
 *
 * These controls delegate to the same bounded player operations used by media-player slot
 * contributions. `seekBy` is relative, clamps through the host seek path, and preserves the
 * current playing or paused state. `play` can reject when the browser blocks playback.
 */
export type VideoPlayerPlaybackControls = {
  play: () => Promise<void>;
  pause: () => void;
  toggle: () => void;
  seekBy: (seconds: number) => void;
};

export function VideoPlayer({
  streamUrl,
  posterUrl,
  format,
  videoCodec,
  audioCodec: fileAudioCodec,
  audioTracks = NO_AUDIO_TRACKS,
  subtitleTracks,
  sourceDetails,
  duration,
  resumeTime,
  resumeTimeLoaded = false,
  seekTo: navigationSeekTo,
  videoId,
  fileId,
  detections = [],
  segments = [],
  faces = [],
  faceOverlayDefault = false,
  captions,
  onPlay,
  onPause,
  onPlaybackStateChange,
  onSeekRegister,
  onPlaybackControlRegister,
  onTimeUpdate: onTimeUpdateProp,
  autostart,
  autostartToken,
  showAbLoop,
  trackingEnabled = true,
  playbackTracking,
  onEnded: onEndedProp,
  clip,
  videoStyle,
  onPrev,
  onNext,
  extensionSurface,
  fullscreenTargetRef,
  interactionResetKey,
  suspended = false,
  keyboardShortcutsEnabled = true,
  vr,
  vrTitle,
  vrControls,
  seekPreviewSprites,
}: {
  streamUrl: string;
  posterUrl?: string;
  format: string;
  videoCodec?: string;
  audioCodec?: string;
  /** The file's audio tracks in file order. With more than one, the controls offer a choice. */
  audioTracks?: readonly VideoFileAudioTrack[] | null;
  /** The subtitle tracks inside the file, in file order. */
  subtitleTracks?: readonly VideoFileSubtitleTrack[] | null;
  /** Size, rates and stream details of the file, which decide whether WebKit can play its HEVC stream directly. */
  sourceDetails?: Omit<HevcSourceDetails, "format">;
  duration: number;
  /** Explicit navigation timestamp. Takes precedence over saved resume state. */
  seekTo?: number;
  resumeTime?: number;
  /**
   * True once the caller has read the saved resume time, even when there is none. Without it, a resume time
   * that first appears later is taken to be the slow-loading saved one and applied; with it, an absent resume
   * time is final, so a position saved by this very playback (e.g. when the tab is hidden and the data is
   * refetched on return) cannot seek the player back.
   */
  resumeTimeLoaded?: boolean;
  videoId: number;
  fileId?: number;
  detections?: Detection[];
  segments?: Segment[];
  faces?: FaceOverlayInfo[];
  /** Whether X-ray starts on for a viewer who has never turned it on or off. */
  faceOverlayDefault?: boolean;
  /** The subtitle files beside the video. */
  captions?: CaptionFile[];
  onPlay?: () => void;
  onPause?: () => void;
  onPlaybackStateChange?: (playing: boolean) => void;
  /** Receives the current seek function whenever its host implementation changes. */
  onSeekRegister?: (fn: VideoPlayerSeek) => void;
  /**
   * Receives a bounded control generation for components that render the reusable player.
   * The callback runs again when an implementation changes. It may return a cleanup function,
   * which Cove runs before replacing that generation and when the player unmounts.
   */
  onPlaybackControlRegister?: (controls: VideoPlayerPlaybackControls) => void | (() => void);
  onTimeUpdate?: (time: number) => void;
  autostart?: boolean;
  autostartToken?: number;
  showAbLoop?: boolean;
  trackingEnabled?: boolean;
  playbackTracking?: PlaybackTrackingTarget;
  onEnded?: () => void;
  clip?: { start: number; end?: number | null; loop?: boolean };
  videoStyle?: CSSProperties;
  onPrev?: () => void;
  onNext?: () => void;
  extensionSurface?: MediaPlayerSurface;
  /**
   * The element that goes full screen instead of the player itself. A host that swaps this player for
   * other content (a playlist moving on to an image) passes its own stage, so full screen survives.
   */
  fullscreenTargetRef?: RefObject<HTMLElement | null>;
  interactionResetKey?: unknown;
  suspended?: boolean;
  /** Keeps media lifecycle active while declining global player shortcut ownership. */
  keyboardShortcutsEnabled?: boolean;
  /** VR layout of the video. When set, the controls offer immersive playback where WebXR allows it. */
  vr?: VrDescriptor | null;
  /** Shown on the in-headset timeline during immersive playback. */
  vrTitle?: string;
  /** What a headset's panel offers to do to the video; speed is the player's own. */
  vrControls?: Pick<ViewerControls, "favorite" | "rating">;
  /** Sprite sheet shown as a frame preview while hovering the seek bar. Times are on the media's own timeline. */
  seekPreviewSprites?: VideoSprites | null;
}) {
  const { config } = useAppConfig();
  const maxLoopDuration = config?.ui.maxLoopDuration ?? 0;
  const playerVideoStartPercent = config?.ui.playerVideoStartPercent ?? 0;
  const playerVideoStartMinDuration = config?.ui.playerVideoStartMinDuration ?? 0;
  const effectiveShowAbLoop = showAbLoop ?? config?.ui.showAbLoopControls ?? true;
  const compactControls = useMediaQuery("(max-width: 767px)");
  const hasMediaPlayerActions = useHasExtensionSlot(MEDIA_PLAYER_ACTIONS_SLOT);
  const automaticResumeEnabled = config?.ui.alwaysResumeOnPlayback !== false;
  const effectiveResumeTime = automaticResumeEnabled ? resumeTime : undefined;
  const effectiveStartTime = navigationSeekTo ?? effectiveResumeTime;
  const videoRef = useRef<HTMLVideoElement>(null);
  // The mounted media element (see attachMediaElement); videoRef always points at it.
  const [mediaElement, setMediaElement] = useState<HTMLVideoElement | null>(null);
  const containerRef = useRef<HTMLDivElement>(null);
  const volumeTrackRef = useRef<HTMLDivElement>(null);
  const mobileOptionsButtonRef = useRef<HTMLButtonElement>(null);
  const mobileOptionsMenuRef = useRef<HTMLDivElement>(null);
  const [playing, setPlaying] = useState(false);
  const [currentTime, setCurTime] = useState(0);
  const [buffered, setBuffered] = useState(0);
  const [vol, setVol] = useState(() => {
    const saved = localStorage.getItem(VOLUME_KEY);
    return saved ? Number(saved) : 1;
  });
  const [muted, setMuted] = useState(() => localStorage.getItem(MUTED_KEY) === "true");
  const [fullscreen, setFullscreen] = useState(false);
  const [showControls, setShowControls] = useState(true);
  const [showCursor, setShowCursor] = useState(true);
  const [isBuffering, setIsBuffering] = useState(false);
  const [showSpeed, setShowSpeed] = useState(false);
  const [seekHover, setSeekHover] = useState<{ fraction: number; maxTileHeight: number } | null>(null);
  const [rate, setRate] = useState(1);
  const [pip, setPip] = useState(false);
  const [loop, setLoop] = useState(() => !!clip?.loop);
  const [abLoop, setAbLoop] = useState<{ a: number | null; b: number | null }>({ a: null, b: null });
  const [showSubtitleMenu, setShowSubtitleMenu] = useState(false);
  // The language and the kind go on to the next video of a queue. Null means subtitles are off.
  const [subtitleChoice, setSubtitleChoice] = useState<
    (Pick<SubtitleOption, "language" | "forced"> & { key: string | null }) | null
  >(null);
  const [showQuality, setShowQuality] = useState(false);
  const [showAudioTracks, setShowAudioTracks] = useState(false);
  const [showMobileOptions, setShowMobileOptions] = useState(false);
  const { style: mobileOptionsStyle } = usePopoverPosition(
    showMobileOptions,
    mobileOptionsButtonRef,
    mobileOptionsMenuRef,
    {
      offset: 8,
    },
  );
  useEffect(() => {
    if (!showMobileOptions) return;

    const closeOnOutsidePointer = (event: PointerEvent) => {
      const target = event.target;
      if (!(target instanceof Node)) return;
      if (mobileOptionsButtonRef.current?.contains(target) || mobileOptionsMenuRef.current?.contains(target)) return;
      setShowMobileOptions(false);
    };

    const close = () => setShowMobileOptions(false);
    const closeOnPageScroll = (event: Event) => {
      const target = event.target;
      if (target instanceof Node && mobileOptionsMenuRef.current?.contains(target)) return;
      close();
    };
    document.addEventListener("pointerdown", closeOnOutsidePointer, true);
    window.addEventListener("resize", close);
    window.addEventListener("scroll", closeOnPageScroll, true);
    return () => {
      document.removeEventListener("pointerdown", closeOnOutsidePointer, true);
      window.removeEventListener("resize", close);
      window.removeEventListener("scroll", closeOnPageScroll, true);
    };
  }, [showMobileOptions]);
  const [prevCompactControls, setPrevCompactControls] = useState(compactControls);
  if (compactControls !== prevCompactControls) {
    setPrevCompactControls(compactControls);
    if (!compactControls) setShowMobileOptions(false);
  }
  const [selectedQuality, setSelectedQuality] = useState<string>("Direct");
  const selectedQualityRef = useRef("Direct");
  // Safari cannot play the piped fragmented MP4 transcode; it gets the same encode as an HLS playlist.
  const nativeHlsSupported = useMemo(() => supportsNativeHls(), []);
  // Video engines contributed by extensions replace the <video> element for the stream kinds they
  // declare. An engine that fails for this video and file is skipped until a different one is shown.
  const { engines: videoEngines, settled: videoEnginesSettled } = useVideoEngines();
  const [failedEngineKeys, setFailedEngineKeys] = useState<string[]>([]);
  const availableEngines = videoEngines.filter((engine) => !failedEngineKeys.includes(engine.key));
  // An engine that declares this container as directly playable makes the browser's limits irrelevant,
  // so the file is not moved to a transcode up front.
  const directFormatEngine = availableEngines.find((engine) => playsDirectFormat(engine.Component.videoEngine, format));
  const playbackFileKey = `${videoId}:${fileId ?? "primary"}`;
  const { canvasRef: heldFrameRef, holdFrame } = useHeldVideoFrame(mediaElement, playbackFileKey);
  const selectableAudioTracks = audioTracks && audioTracks.length > 1 ? audioTracks : NO_AUDIO_TRACKS;
  // The viewer's choice, and whether the server refused to put it in the direct stream. Reset per file.
  const [chosenAudioTrack, setChosenAudioTrack] = useState<number | null>(null);
  const [directAudioTrackRefused, setDirectAudioTrackRefused] = useState(false);
  // A scan can add the tracks while the file plays, which must not restart playback.
  const [audioTracksKnownAtStart, setAudioTracksKnownAtStart] = useState(selectableAudioTracks.length > 0);
  const directAudioTrackSupported = supportsDirectAudioTrack(format) && !directAudioTrackRefused;
  // The track the unchanged file plays in a browser.
  const directDefaultAudioTrack = initialAudioTrack(selectableAudioTracks, supportsDirectAudioTrack(format));
  // The track that plays, or undefined when the file offers no choice.
  const audioTrack =
    selectableAudioTracks.length === 0
      ? undefined
      : chosenAudioTrack != null && chosenAudioTrack < selectableAudioTracks.length
        ? chosenAudioTrack
        : selectedQuality === "Direct"
          ? directDefaultAudioTrack
          : initialAudioTrack(selectableAudioTracks, true);
  const audioCodec =
    audioTrack == null || (chosenAudioTrack == null && !audioTracksKnownAtStart)
      ? fileAudioCodec
      : selectableAudioTracks[audioTrack].codec;
  const audioTrackNames = useMemo(() => audioTrackLabels(selectableAudioTracks), [selectableAudioTracks]);
  const browserNeedsLookup =
    staticTranscodeReason(format, audioCodec) !== null || needsCodecProbe(format, videoCodec, audioCodec);
  const compatibilityRequired = browserNeedsLookup && !directFormatEngine;
  const compatibilityIdentity = `${videoId}:${fileId ?? "primary"}:${format?.trim().toLowerCase()}:${videoCodec?.trim().toLowerCase()}:${audioCodec?.trim().toLowerCase()}:${directFormatEngine?.key ?? ""}`;
  const [compatibilityLookup, setCompatibilityLookup] = useState(() => ({
    identity: compatibilityIdentity,
    pending: compatibilityRequired,
  }));
  // Until the extension runtime has loaded, an engine that plays this file may still arrive, so a file
  // the browser cannot play waits rather than committing to a transcode.
  const compatibilityLookupPending =
    (browserNeedsLookup && !videoEnginesSettled) ||
    (compatibilityLookup.identity === compatibilityIdentity ? compatibilityLookup.pending : compatibilityRequired);
  const [transcodeStartSec, setTranscodeStartSec] = useState(0);
  const [availableQualities, setAvailableQualities] = useState<string[]>([]);
  // Guards the one-shot automatic transcode fallback (on direct-play error). Reset per video.
  const autoTranscodeTriedRef = useRef(false);
  // Set while a chosen audio track is the only reason for a transcode, so another track can return to Direct.
  const audioTrackLeftDirectRef = useRef(false);
  // Guards the one-shot compatibility default selection so a user can still pick Direct later.
  const compatibilityFallbackAppliedRef = useRef(false);
  const [faceOverlayEnabled, setFaceOverlayEnabled] = usePersistedFlag(FACE_OVERLAY_KEY, faceOverlayDefault);
  const playbackTracker = useRef(createPlaybackTracker());
  const sourceRef = useRef<HTMLSourceElement>(null);
  const hideTimer = useRef<ReturnType<typeof setTimeout>>(null);
  // A mouse resting on the timeline or the button row keeps the controls up: hiding them there
  // would turn the viewer's next click into a pause instead of the seek or button they aimed at.
  const lastPointerRef = useRef<{ x: number; y: number } | null>(null);
  const controlsRef = useRef<HTMLDivElement>(null);
  const playTriggered = useRef(false);
  const sourceRestoreRef = useRef<{ time?: number; shouldPlay: boolean } | null>(null);
  const lastLoadedSourceRef = useRef<string | null>(null);
  const lastLoadedVideoIdRef = useRef<number | null>(null);
  const sourceGenerationRef = useRef(0);
  // Source generation whose Direct stream was reachable yet rejected, and was retried in place once.
  const directRetriedGenerationRef = useRef<number | null>(null);
  const metadataHandledGenerationRef = useRef<number | null>(null);
  const pendingAutostartRef = useRef(false);
  const navigationSeekKeyRef = useRef<string | null>(null);
  const navigationSeekIntentRef = useRef<{ key: string; play: boolean } | null>(null);
  const pendingImperativeSeekRef = useRef<{ time: number; mediaIdentity: string; play: boolean } | null>(null);
  // An explicit pause also withdraws a play that a seek left waiting for the source to load.
  const cancelDeferredPlay = useCallback(() => {
    const pending = pendingImperativeSeekRef.current;
    if (pending?.play) pendingImperativeSeekRef.current = { ...pending, play: false };
  }, []);
  const navigationAutostartSuppressedRef = useRef(false);
  // Resume-seek bookkeeping: which source we last applied the resume/initial seek for, and whether a real
  // resume target has been applied for it. Lets us ignore later resumeTime changes for the SAME source (the
  // engagement cache being rewritten when you rate/favorite mid-playback) so they can't yank playback.
  const resumeSourceKeyRef = useRef<string | null>(null);
  const resumeSettledRef = useRef(false);
  const intervalStart = useRef<number | null>(null);
  const lastSeenTime = useRef<number>(0);
  const lastKeepaliveSentAt = useRef<number>(0);
  // Wall-clock of the last timeupdate tick, used to tell contiguous playback from a seek.
  const lastTickAt = useRef<number>(0);
  const journalFlushed = useRef(false);
  const lastHideInteractionAt = useRef(0);
  const clipEndedHandled = useRef(false);
  const [videoBox, setVideoBox] = useState({ left: 0, top: 0, width: 0, height: 0 });
  const [intrinsicSize, setIntrinsicSize] = useState({ width: 0, height: 0 });
  const ownerTokensRef = useRef(new Map<string, symbol>());
  const interactionLeasesRef = useRef(
    new Map<
      symbol,
      {
        ownerToken: symbol;
        options: Required<MediaPlayerInteractionModeOptions>;
      }
    >(),
  );
  const interactionSnapshotRef = useRef<MediaPlayerInteractionSnapshot>(EMPTY_MEDIA_PLAYER_INTERACTION);
  const [interactionSnapshot, setInteractionSnapshot] =
    useState<MediaPlayerInteractionSnapshot>(EMPTY_MEDIA_PLAYER_INTERACTION);
  const [interactionGeneration, setInteractionGeneration] = useState(0);
  const trackingLeaseTransitionRef = useRef<(paused: boolean, resume: boolean) => void>(() => {});
  const pendingTrackingStartRef = useRef<number | null>(null);
  const playerWasFullscreenRef = useRef(false);
  const interactionIdentityRef = useRef({ videoId, interactionResetKey });
  const videoMetricsReadyRef = useRef(false);
  const playerActiveRef = useRef(true);
  const mediaIdentity = `${videoId}|${fileId ?? ""}|${streamUrl}|${clip?.start ?? ""}|${clip?.end ?? ""}`;
  // Callers usually build `clip` inline, so effects read these primitives rather than the object.
  const hasClip = clip != null;
  const clipStart = clip?.start ?? 0;
  const clipEndProp = clip?.end;
  const clipLoop = clip?.loop;
  const clipEnd = Math.max(clipStart, clipEndProp ?? duration);
  const timelineStart = clip ? clipStart : 0;
  const timelineDuration = clip ? Math.max(clipEnd - clipStart, 0.001) : Math.max(duration, 0.001);
  const visibleCurrentTime = clip ? Math.max(0, currentTime - clipStart) : currentTime;
  const visibleBuffered = clip ? Math.max(0, Math.min(buffered, clipEnd) - clipStart) : buffered;
  const defaultPlaybackStartTime = useMemo(
    () => getConfiguredPlaybackStartTime(duration, playerVideoStartPercent, playerVideoStartMinDuration),
    [duration, playerVideoStartMinDuration, playerVideoStartPercent],
  );
  const applyInteractionSnapshot = useCallback((resumeTracking: boolean) => {
    const leases = [...interactionLeasesRef.current.values()];
    const next: MediaPlayerInteractionSnapshot = {
      active: leases.length > 0,
      hideNativeControls: leases.some((lease) => lease.options.hideNativeControls),
      pauseTracking: leases.some((lease) => lease.options.pauseTracking),
      pausePlayback: leases.some((lease) => lease.options.pausePlayback),
    };
    const previous = interactionSnapshotRef.current;

    if (previous.pauseTracking !== next.pauseTracking) {
      trackingLeaseTransitionRef.current(next.pauseTracking, resumeTracking);
    }

    interactionSnapshotRef.current = next;
    setInteractionSnapshot((current) =>
      current.active === next.active &&
      current.hideNativeControls === next.hideNativeControls &&
      current.pauseTracking === next.pauseTracking &&
      current.pausePlayback === next.pausePlayback
        ? current
        : next,
    );
  }, []);

  const releaseOwner = useCallback(
    (ownerKey: string, ownerToken: symbol, resumeTracking: boolean) => {
      if (ownerTokensRef.current.get(ownerKey) !== ownerToken) return;
      ownerTokensRef.current.delete(ownerKey);
      for (const [leaseToken, lease] of interactionLeasesRef.current) {
        if (lease.ownerToken === ownerToken) interactionLeasesRef.current.delete(leaseToken);
      }
      applyInteractionSnapshot(resumeTracking && playerActiveRef.current);
    },
    [applyInteractionSnapshot],
  );

  const acquireOwnerInteractionMode = useCallback(
    (ownerKey: string, ownerToken: symbol, options: MediaPlayerInteractionModeOptions = {}) => {
      if (ownerTokensRef.current.get(ownerKey) !== ownerToken) return () => {};

      const leaseToken = Symbol(ownerKey);
      interactionLeasesRef.current.set(leaseToken, {
        ownerToken,
        options: {
          hideNativeControls: options.hideNativeControls === true,
          pauseTracking: options.pauseTracking === true,
          pausePlayback: options.pausePlayback === true,
        },
      });
      if (hideTimer.current) clearTimeout(hideTimer.current);
      setShowControls(true);
      setShowCursor(true);
      if (options.pausePlayback === true) {
        cancelDeferredPlay();
        videoRef.current?.pause();
      }
      applyInteractionSnapshot(true);

      let released = false;
      return () => {
        if (released) return;
        released = true;
        if (!interactionLeasesRef.current.delete(leaseToken)) return;
        applyInteractionSnapshot(true);
      };
    },
    [applyInteractionSnapshot, cancelDeferredPlay],
  );

  const resetInteractionModes = useCallback(
    (
      options: {
        notify?: boolean;
        resumeTracking?: boolean;
      } = {},
    ) => {
      const { notify = true, resumeTracking = false } = options;
      ownerTokensRef.current.clear();
      interactionLeasesRef.current.clear();
      const previous = interactionSnapshotRef.current;
      if (previous.pauseTracking) trackingLeaseTransitionRef.current(false, resumeTracking);
      interactionSnapshotRef.current = EMPTY_MEDIA_PLAYER_INTERACTION;
      if (notify) {
        setInteractionSnapshot(EMPTY_MEDIA_PLAYER_INTERACTION);
        setInteractionGeneration((generation) => generation + 1);
      }
    },
    [],
  );

  const basePlaybackTrackingTarget = useMemo<PlaybackTrackingTarget | null>(() => {
    if (!trackingEnabled) {
      return null;
    }

    const baseTarget = playbackTracking ?? {
      hostType: "video",
      hostId: videoId,
      scopeKey: `video:${videoId}`,
      surface: "detail",
    };
    return {
      ...baseTarget,
      clipStartSec: clip?.start ?? baseTarget.clipStartSec,
      clipEndSec: clip?.end ?? baseTarget.clipEndSec,
      autoplay: autostart ?? baseTarget.autoplay,
      muted,
      fullscreen,
      playbackRate: rate,
      route:
        typeof window === "undefined"
          ? baseTarget.route
          : (baseTarget.route ?? `${window.location.pathname}${window.location.search}${window.location.hash}`),
    };
  }, [autostart, clip?.end, clip?.start, fullscreen, muted, playbackTracking, rate, videoId, trackingEnabled]);
  const nextPlaybackTrackingTarget = interactionSnapshot.pauseTracking ? null : basePlaybackTrackingTarget;
  const playbackTrackingSignature = useMemo(
    () => JSON.stringify(nextPlaybackTrackingTarget),
    [nextPlaybackTrackingTarget],
  );
  // Callers commonly build playbackTracking inline. Preserve the normalized target identity while its
  // serialized meaning is unchanged so parent renders cannot tear down tracking effects and flush intervals.
  const [stablePlaybackTracking, setStablePlaybackTracking] = useState({
    signature: playbackTrackingSignature,
    target: nextPlaybackTrackingTarget,
  });
  if (stablePlaybackTracking.signature !== playbackTrackingSignature) {
    setStablePlaybackTracking({ signature: playbackTrackingSignature, target: nextPlaybackTrackingTarget });
  }
  const playbackTrackingTarget =
    stablePlaybackTracking.signature === playbackTrackingSignature
      ? stablePlaybackTracking.target
      : nextPlaybackTrackingTarget;

  useLayoutEffect(() => {
    const previousIdentity = interactionIdentityRef.current;
    resetInteractionModes({ resumeTracking: previousIdentity.videoId === videoId });
    interactionIdentityRef.current = { videoId, interactionResetKey };
  }, [interactionResetKey, resetInteractionModes, videoId]);

  // Per-video and per-file playback state is reset while rendering, so the first commit for a new
  // video or file already uses the direct stream and a cleared timeline. The refs that go with it are
  // reset by the effects below.
  const [prevPlaybackIdentity, setPrevPlaybackIdentity] = useState({ videoId, fileId });
  if (videoId !== prevPlaybackIdentity.videoId || fileId !== prevPlaybackIdentity.fileId) {
    setPrevPlaybackIdentity({ videoId, fileId });
    setFailedEngineKeys([]);
    if (videoId !== prevPlaybackIdentity.videoId) {
      setCurTime(0);
      setBuffered(0);
      setVideoBox({ left: 0, top: 0, width: 0, height: 0 });
      setIntrinsicSize({ width: 0, height: 0 });
    }
    setPlaying(false);
    setSelectedQuality("Direct");
    setChosenAudioTrack(null);
    setSubtitleChoice((choice) => choice && { ...choice, key: null });
    setDirectAudioTrackRefused(false);
    setAudioTracksKnownAtStart(selectableAudioTracks.length > 0);
    setTranscodeStartSec(0);
    setCompatibilityLookup({ identity: compatibilityIdentity, pending: compatibilityRequired });
  }

  useLayoutEffect(() => {
    videoMetricsReadyRef.current = false;
    pendingTrackingStartRef.current = null;
  }, [videoId]);

  useLayoutEffect(() => {
    playerActiveRef.current = true;
    return () => {
      playerActiveRef.current = false;
      resetInteractionModes({ notify: false });
    };
  }, [resetInteractionModes]);

  useEffect(() => {
    intervalStart.current = null;
    lastSeenTime.current = 0;
    lastKeepaliveSentAt.current = 0;
    lastHideInteractionAt.current = 0;
    playTriggered.current = false;
    pendingAutostartRef.current = false;
    autoTranscodeTriedRef.current = false;
    audioTrackLeftDirectRef.current = false;
    compatibilityFallbackAppliedRef.current = false;
    selectedQualityRef.current = "Direct";
    // Keyed on the file as well as the video: a different file has its own container and codecs,
    // so the playback strategy has to be derived again. Leaving the guards set from the previous
    // file would suppress both the proactive fallback and the error-driven fallback for it.
  }, [videoId, fileId]);

  // Keyed by the serialized target so a structurally identical target does not reset the tracker.
  const syncPlaybackTarget = useEffectEvent(() => {
    void playbackTracker.current.setTarget(playbackTrackingTarget);
  });
  useEffect(() => {
    syncPlaybackTarget();
  }, [playbackTrackingSignature]);

  const trackPlayerInteraction = useCallback(
    (kind: "pause" | "seek" | "fullscreen", meta: Record<string, unknown> = {}) => {
      if (!playbackTrackingTarget) {
        return;
      }

      trackInteraction({
        hostType: playbackTrackingTarget.hostType as never,
        hostId: playbackTrackingTarget.hostId,
        kind,
        meta: {
          surface: playbackTrackingTarget.surface,
          scopeKey: playbackTrackingTarget.scopeKey,
          groupItemId: playbackTrackingTarget.groupItemId,
          parentHostType: playbackTrackingTarget.parentHostType,
          parentHostId: playbackTrackingTarget.parentHostId,
          itemHostType: playbackTrackingTarget.itemHostType,
          itemHostId: playbackTrackingTarget.itemHostId,
          segmentId: playbackTrackingTarget.segmentId,
          clipStartSec: playbackTrackingTarget.clipStartSec,
          clipEndSec: playbackTrackingTarget.clipEndSec,
          playbackRate: rate,
          muted,
          fullscreen,
          ...meta,
        },
      });
    },
    [fullscreen, muted, playbackTrackingTarget, rate],
  );

  const [prevClipSource, setPrevClipSource] = useState({
    clipEnd: clip?.end,
    clipLoop: clip?.loop,
    clipStart: clip?.start,
    videoId,
    streamUrl,
  });
  if (
    clip?.end !== prevClipSource.clipEnd ||
    clip?.loop !== prevClipSource.clipLoop ||
    clip?.start !== prevClipSource.clipStart ||
    videoId !== prevClipSource.videoId ||
    streamUrl !== prevClipSource.streamUrl
  ) {
    setPrevClipSource({ clipEnd: clip?.end, clipLoop: clip?.loop, clipStart: clip?.start, videoId, streamUrl });
    if (clip) {
      setLoop(!!clip.loop);
    }
  }

  useEffect(() => {
    clipEndedHandled.current = false;
  }, [clip?.end, clip?.loop, clip?.start, videoId, streamUrl]);

  // Only the initial volume is pushed here; later changes are applied by the volume and mute handlers.
  const applyInitialVolume = useEffectEvent(() => {
    const v = videoRef.current;
    if (!v) return;
    v.volume = vol;
    v.muted = muted;
  });
  useEffect(() => {
    applyInitialVolume();
  }, [mediaElement]);

  const toAbsoluteTime = useCallback(
    (mediaTime: number) => (selectedQuality === "Direct" ? mediaTime : transcodeStartSec + mediaTime),
    [selectedQuality, transcodeStartSec],
  );

  const toMediaTime = useCallback(
    (absoluteTime: number) =>
      selectedQuality === "Direct" ? absoluteTime : Math.max(0, absoluteTime - transcodeStartSec),
    [selectedQuality, transcodeStartSec],
  );

  const subtitles = useMemo(
    () => subtitleOptions(videoId, fileId, captions, subtitleTracks),
    [captions, fileId, subtitleTracks, videoId],
  );
  const selectedSubtitle =
    subtitleChoice == null
      ? undefined
      : (subtitles.find((option) => option.key === subtitleChoice.key) ??
        subtitles.find(
          (option) => option.language === subtitleChoice.language && option.forced === subtitleChoice.forced,
        ));
  const turnSubtitlesOff = useCallback(() => setSubtitleChoice(null), []);
  const changeSubtitle = (option: SubtitleOption | undefined) => {
    setShowSubtitleMenu(false);
    setSubtitleChoice(option ?? null);
  };
  const subtitleMessage = useSubtitleTrack(mediaElement, selectedSubtitle, turnSubtitlesOff);

  // Subtitle cues are in file time; a transcode started at an offset needs them shifted.
  const captionOffsetSec = selectedQuality === "Direct" ? 0 : transcodeStartSec;
  const captionOffsetRef = useRef(captionOffsetSec);
  const captionCueOriginalsRef = useRef<CueOriginalTimes>(new WeakMap());
  useEffect(() => {
    captionOffsetRef.current = captionOffsetSec;
    const v = videoRef.current;
    if (!v) return;
    for (let i = 0; i < v.textTracks.length; i++) {
      shiftTextTrackCues(v.textTracks[i], captionOffsetSec, captionCueOriginalsRef.current);
    }
  }, [captionOffsetSec, mediaElement]);
  useEffect(() => {
    const v = videoRef.current;
    if (!v) return;
    // A track's cues arrive when it loads, which may be long after the offset last changed.
    // `load` does not bubble, so catch it from the <track> children in the capture phase.
    const onTrackLoad = (e: Event) => {
      if (!(e.target instanceof HTMLTrackElement)) return;
      shiftTextTrackCues(e.target.track, captionOffsetRef.current, captionCueOriginalsRef.current);
    };
    v.addEventListener("load", onTrackLoad, true);
    return () => v.removeEventListener("load", onTrackLoad, true);
  }, [mediaElement]);

  // The mounted media element: the browser's <video> or an engine's element. Effects bound to the
  // element depend on it, so they move over when an engine falls back to <video>. Leaving an element
  // that had started records its position, so the next one resumes there.
  // Ref detachment precedes layout effects. Discard the old element’s restore before
  // the source effect runs if the queue advanced or the file or clip changed.
  useLayoutEffect(() => {
    sourceRestoreRef.current = null;
  }, [mediaIdentity]);

  const toAbsoluteTimeRef = useRef(toAbsoluteTime);
  useLayoutEffect(() => {
    toAbsoluteTimeRef.current = toAbsoluteTime;
  }, [toAbsoluteTime]);
  // A pre-metadata seek can expose a position while the element is still waiting to autoplay.
  const shouldResumePlayback = useCallback(
    (element: HTMLVideoElement) =>
      !element.paused || (metadataHandledGenerationRef.current === null && pendingAutostartRef.current),
    [],
  );
  const attachMediaElement = useCallback(
    (attached: VideoEngineElement | null) => {
      // An engine's element implements the media surface the player uses (VideoEngineElement); features
      // beyond it, such as Picture-in-Picture, are only offered when the engine declares them.
      const element = attached as HTMLVideoElement | null;
      const previous = videoRef.current;
      if (element === previous) return;
      if (previous && !element && lastLoadedSourceRef.current !== null && !sourceRestoreRef.current) {
        // Once metadata is handled, zero is a real position, including a paused seek back to the start.
        const hasPosition =
          metadataHandledGenerationRef.current === sourceGenerationRef.current || previous.currentTime > 0.01;
        if (hasPosition || !previous.paused) {
          sourceRestoreRef.current = {
            time: hasPosition ? toAbsoluteTimeRef.current(previous.currentTime) : undefined,
            shouldPlay: shouldResumePlayback(previous),
          };
        }
      }
      videoRef.current = element;
      if (element) {
        lastLoadedSourceRef.current = null;
        metadataHandledGenerationRef.current = null;
      }
      setMediaElement(element);
    },
    [shouldResumePlayback],
  );

  const handleRecoveryPlayFailed = useCallback(() => {
    setPlaying(false);
    onPlaybackStateChange?.(false);
  }, [onPlaybackStateChange]);

  const seekToAbsoluteTime = useCallback(
    (targetTime: number, forcePlay = false) => {
      const video = videoRef.current;
      // A seek must not fold the skipped span into watched time: flush the open interval up to the real
      // last-watched position and close it. onSeeked re-opens a fresh interval at the destination. (We can't
      // call flushInterval here — it's declared below — so record directly.)
      if (playbackTrackingTarget && intervalStart.current !== null) {
        const s = intervalStart.current;
        const e = roundPlaybackTime(lastSeenTime.current);
        if (e > s)
          playbackTracker.current.recordInterval({
            startSec: s,
            endSec: e,
            mediaDurationSec: duration || video?.duration || 0,
            currentPositionSec: e,
            state: "active",
            mode: "default",
          });
        intervalStart.current = null;
      }
      const maxTarget = Number.isFinite(duration) && duration > 0 ? duration : targetTime;
      const target = Math.min(Math.max(0, targetTime), Math.max(0, maxTarget));
      const rounded = roundPlaybackTime(target);

      if (selectedQuality === "Direct") {
        const metadataPending =
          metadataHandledGenerationRef.current !== sourceGenerationRef.current ||
          (video?.readyState ?? 0) < HTMLMediaElement.HAVE_METADATA;
        // While a load is still to come (the element was emptied for a compatibility lookup or a
        // suspension), playing would report playback as started and then be aborted by that load, so the
        // request waits for the metadata with the seek. Once the load is issued, play() is safe to call.
        const loadPending = lastLoadedSourceRef.current === null;
        if (metadataPending) {
          const pending = pendingImperativeSeekRef.current;
          const playDeferred = (loadPending && forcePlay) || (pending?.mediaIdentity === mediaIdentity && pending.play);
          pendingImperativeSeekRef.current = { time: target, mediaIdentity, play: playDeferred };
        }
        if (video) {
          video.currentTime = target;
          if (forcePlay && !loadPending) video.play().catch(() => {});
        }
        setCurTime(rounded);
        onTimeUpdateProp?.(rounded);
        lastSeenTime.current = rounded;
        return;
      }

      const shouldPlay = forcePlay || Boolean(video && !video.paused);
      sourceRestoreRef.current = { time: target, shouldPlay };
      setCurTime(rounded);
      onTimeUpdateProp?.(rounded);
      lastSeenTime.current = rounded;
      setTranscodeStartSec(target);
    },
    [duration, mediaIdentity, onTimeUpdateProp, selectedQuality, playbackTrackingTarget],
  );

  useEffect(() => {
    if (onSeekRegister) {
      onSeekRegister((time: number, forcePlay = true) => {
        seekToAbsoluteTime(time, forcePlay);
      });
    }
  }, [onSeekRegister, seekToAbsoluteTime]);

  useEffect(() => {
    if (pendingImperativeSeekRef.current?.mediaIdentity !== mediaIdentity) {
      pendingImperativeSeekRef.current = null;
    }
  }, [mediaIdentity]);

  const updateVideoBox = useCallback(() => {
    const video = videoRef.current;
    const container = containerRef.current;
    if (!video || !container || !videoMetricsReadyRef.current) {
      return;
    }

    const intrinsicWidth = video.videoWidth;
    const intrinsicHeight = video.videoHeight;
    const containerWidth = container.clientWidth;
    const containerHeight = container.clientHeight;

    if (!intrinsicWidth || !intrinsicHeight || !containerWidth || !containerHeight) {
      return;
    }

    setIntrinsicSize((current) =>
      current.width === intrinsicWidth && current.height === intrinsicHeight
        ? current
        : { width: intrinsicWidth, height: intrinsicHeight },
    );

    const scale = Math.min(containerWidth / intrinsicWidth, containerHeight / intrinsicHeight);
    const normalize = (value: number) => {
      const rounded = Math.round(value * 1000) / 1000;
      return Math.abs(rounded) < 0.0005 ? 0 : rounded;
    };
    const width = normalize(intrinsicWidth * scale);
    const height = normalize(intrinsicHeight * scale);
    const left = normalize((containerWidth - width) / 2);
    const top = normalize((containerHeight - height) / 2);

    setVideoBox((current) => {
      if (
        Math.abs(current.left - left) < 0.5 &&
        Math.abs(current.top - top) < 0.5 &&
        Math.abs(current.width - width) < 0.5 &&
        Math.abs(current.height - height) < 0.5
      ) {
        return current;
      }

      return { left, top, width, height };
    });
  }, []);

  const handleVideoMetricsReady = useCallback(() => {
    videoMetricsReadyRef.current = true;
    updateVideoBox();
  }, [updateVideoBox]);

  useEffect(() => {
    const container = containerRef.current;
    const video = videoRef.current;
    if (!container || !video) {
      return;
    }

    updateVideoBox();
    const resizeObserver = new ResizeObserver(() => updateVideoBox());
    resizeObserver.observe(container);
    resizeObserver.observe(video);
    window.addEventListener("resize", updateVideoBox);
    return () => {
      resizeObserver.disconnect();
      window.removeEventListener("resize", updateVideoBox);
    };
  }, [mediaElement, videoId, selectedQuality, streamUrl, updateVideoBox]);

  const faceLabelsById = useMemo(() => {
    const labels = new Map<number, FaceOverlayInfo>();
    for (const face of faces) {
      labels.set(face.id, face);
    }

    return labels;
  }, [faces]);

  const activeDetections = useMemo<DetectionOverlay[]>(() => {
    const faceSegments = segments.filter(isFaceTimelineSegment);
    if (!detections.length && (!faceOverlayEnabled || !faceSegments.some(hasSegmentFaceKeyframes))) {
      return [];
    }

    const toleranceSec = 0.5;
    const byKey = new Map<string, DetectionOverlay>();
    const faceDetections: Detection[] = [];

    for (const detection of detections) {
      if (isLinkedFaceDetection(detection)) {
        faceDetections.push(detection);
        continue;
      }

      if (isFaceDetection(detection)) {
        continue;
      }

      const observedAt = detection.observedAtSec;
      if (observedAt != null && Math.abs(observedAt - currentTime) > toleranceSec) {
        continue;
      }

      const key =
        detection.groupKey ??
        `${detection.refKind ?? detection.class}:${detection.refId ?? detection.id}:${detection.class}`;
      const existing = byKey.get(key);
      if (!existing) {
        byKey.set(key, detection);
        continue;
      }

      const existingDelta = Math.abs((existing.observedAtSec ?? currentTime) - currentTime);
      const candidateDelta = Math.abs((detection.observedAtSec ?? currentTime) - currentTime);
      if (candidateDelta < existingDelta) {
        byKey.set(key, detection);
      }
    }

    if (faceOverlayEnabled && (faceDetections.length > 0 || faceSegments.some(hasSegmentFaceKeyframes))) {
      const faceGroups = groupFaceDetections(faceDetections);
      const consumedGroups = new Set<string>();

      for (const segment of faceSegments) {
        if (!isFaceTimelineSegment(segment) || !isTimeWithinSegment(currentTime, segment, toleranceSec)) {
          continue;
        }

        const trackKey = getSegmentTrackKey(segment);
        let segmentCandidates =
          trackKey && faceGroups.has(trackKey)
            ? (faceGroups.get(trackKey) ?? [])
            : faceDetections.filter(
                (detection) =>
                  detection.refId != null &&
                  segment.refId != null &&
                  detection.refId === segment.refId &&
                  isDetectionWithinSegment(detection, segment, toleranceSec),
              );

        if (segmentCandidates.length === 0) {
          segmentCandidates = getSegmentFaceKeyframes(segment);
        }

        if (segmentCandidates.length === 0) {
          continue;
        }

        const overlay = interpolateDetection(segmentCandidates, currentTime);
        const key = getFaceOverlayKey(overlay, trackKey);
        const candidate = { ...overlay, overlayKey: key };
        const existing = byKey.get(key);
        byKey.set(key, existing ? chooseCurrentFaceOverlay(existing, candidate, currentTime) : candidate);
        if (trackKey) {
          consumedGroups.add(trackKey);
        }
      }

      for (const [groupKey, group] of faceGroups) {
        if (consumedGroups.has(groupKey) || group.length === 0) {
          continue;
        }

        const timed = group.filter((detection) => detection.observedAtSec != null);
        if (timed.length === 0) {
          const fallback = group[0];
          const key = getFaceOverlayKey(fallback, groupKey);
          const candidate = { ...fallback, overlayKey: key };
          const existing = byKey.get(key);
          byKey.set(key, existing ? chooseCurrentFaceOverlay(existing, candidate, currentTime) : candidate);
          continue;
        }

        const start = Math.min(...timed.map((detection) => detection.observedAtSec!));
        const end = Math.max(...timed.map((detection) => detection.observedAtSec!));
        const singleInstantWindow = timed.length === 1 ? toleranceSec : 0;
        if (currentTime < start - toleranceSec || currentTime > end + Math.max(toleranceSec, singleInstantWindow)) {
          continue;
        }

        const overlay = interpolateDetection(group, currentTime);
        const key = getFaceOverlayKey(overlay, groupKey);
        const candidate = { ...overlay, overlayKey: key };
        const existing = byKey.get(key);
        byKey.set(key, existing ? chooseCurrentFaceOverlay(existing, candidate, currentTime) : candidate);
      }
    }

    return Array.from(byKey.values());
  }, [currentTime, detections, faceOverlayEnabled, segments]);

  const hasFaceDetections = useMemo(
    () => detections.some(isLinkedFaceDetection) || segments.some(hasSegmentFaceKeyframes),
    [detections, segments],
  );

  // The source sentinel transcodes at the original resolution (no `resolution` query param).
  const transcodeResolution = selectedQuality === SOURCE_TRANSCODE_QUALITY ? undefined : selectedQuality;
  const isDirectSource = selectedQuality === "Direct";
  const transcodeAudioTrack = chosenAudioTrack != null || audioTracksKnownAtStart ? audioTrack : undefined;
  const transcode = isDirectSource
    ? null
    : transcodeSource(videoId, transcodeResolution, transcodeStartSec, fileId, nativeHlsSupported, transcodeAudioTrack);
  const effectiveStreamUrl = transcode
    ? transcode.url
    : withAudioTrack(streamUrl, chosenAudioTrack != null && directAudioTrackSupported ? audioTrack : undefined);
  // The transcode source declares its own type (MP4 or an HLS playlist). The direct stream declares
  // no type, so the browser reads the container from the bytes. A declared type can only reject the
  // source before any request, which browsers do for the correct type of several containers we serve.
  const effectiveSourceType = transcode ? transcode.type : undefined;
  const effectiveSourceSignature = `${effectiveStreamUrl}|${effectiveSourceType ?? ""}`;
  const sourceKind: VideoStreamKind = !transcode
    ? "direct"
    : transcode.type === HLS_MIME_TYPE
      ? "hls"
      : "transcode-mp4";
  // The highest-priority engine that takes this kind of stream renders the media element; without one
  // the browser's <video> does. An engine limited to some containers only takes direct streams of those.
  const activeEngine: ResolvedVideoEngine | null =
    availableEngines.find((engine) => {
      const capabilities = engine.Component.videoEngine;
      if (!capabilities.streams.includes(sourceKind)) return false;
      return (
        sourceKind !== "direct" || capabilities.directFormats === undefined || playsDirectFormat(capabilities, format)
      );
    }) ?? null;
  const activeEngineFeatures = activeEngine?.Component.videoEngine.features;
  const pictureInPictureAvailable = !activeEngine || activeEngineFeatures?.pictureInPicture === true;
  const airplayAvailable = !activeEngine || activeEngineFeatures?.airplay === true;
  const vrAvailable = !activeEngine || activeEngineFeatures?.vr === true;
  const activeEngineKey = activeEngine?.key ?? null;

  // Gives up on the active engine for this video and file. The next engine for the stream, or the
  // browser's <video>, takes over and resumes from the same position (see attachMediaElement).
  const failActiveEngine = useCallback(() => {
    if (!activeEngineKey) return;
    const video = videoRef.current;
    if (sourceKind !== "direct") {
      // A render error may have detached the engine before the boundary reports it.
      const position = sourceRestoreRef.current?.time ?? (video ? toAbsoluteTime(video.currentTime) : undefined);
      if (position != null && Number.isFinite(position)) setTranscodeStartSec(position);
    }
    setFailedEngineKeys((keys) => [...keys, activeEngineKey]);
  }, [activeEngineKey, sourceKind, toAbsoluteTime]);

  const suspendedPlaybackRef = useRef<{ time: number; resume: boolean } | null>(null);
  useLayoutEffect(() => {
    const video = videoRef.current;
    if (!video) return;
    if (suspended) {
      suspendedPlaybackRef.current ??= { time: toAbsoluteTime(video.currentTime), resume: !video.paused };
      video.pause();
      sourceRef.current?.removeAttribute("src");
      video.removeAttribute("src");
      sourceGenerationRef.current += 1;
      metadataHandledGenerationRef.current = null;
      lastLoadedSourceRef.current = null;
      video.load();
      return;
    }
    const restore = suspendedPlaybackRef.current;
    if (!restore) return;
    suspendedPlaybackRef.current = null;
    sourceRestoreRef.current = { time: restore.time, shouldPlay: restore.resume };
  }, [suspended, toAbsoluteTime]);

  useLayoutEffect(() => {
    if (!compatibilityLookupPending || lastLoadedSourceRef.current === null) return;
    const video = videoRef.current;
    if (!video) return;

    // Removing the child <source src> does not clear an already-selected currentSrc. Abort the
    // previous resource explicitly while the new video's compatibility lookup is unresolved, so
    // its playback and events cannot continue under the new video identity.
    video.pause();
    sourceRef.current?.removeAttribute("src");
    video.removeAttribute("src");
    sourceGenerationRef.current += 1;
    metadataHandledGenerationRef.current = null;
    lastLoadedSourceRef.current = null;
    video.load();
  }, [compatibilityIdentity, compatibilityLookupPending]);

  const {
    phase: mediaRecoveryPhase,
    waiting: recordMediaWaiting,
    stalled: recordMediaStalled,
    networkError: recordMediaNetworkError,
    metadataLoaded: recordMediaMetadataLoaded,
    canPlay: recordMediaCanPlay,
    playing: recordMediaPlaying,
    mediaProgress: recordMediaProgress,
    ended: recordMediaEnded,
    userPlay: recordMediaUserPlay,
    userPause: recordMediaUserPause,
    userSeek: recordMediaUserSeek,
    retry: retryMediaRecovery,
  } = useMediaRecoveryController({
    mediaRef: videoRef,
    resetKey: `${videoId}|${effectiveSourceSignature}`,
    toAbsoluteTime,
    toMediaTime,
    setBuffering: setIsBuffering,
    onRecoveryPlayFailed: handleRecoveryPlayFailed,
  });

  useEffect(() => {
    const v = videoRef.current;
    const navigationSeekKey = navigationSeekTo == null ? null : `${videoId}|${navigationSeekTo}`;
    const hasNewNavigationSeek = navigationSeekKey != null && navigationSeekKey !== navigationSeekKeyRef.current;
    navigationSeekKeyRef.current = navigationSeekKey;
    if (navigationSeekKey == null) {
      navigationSeekIntentRef.current = null;
      navigationAutostartSuppressedRef.current = false;
    } else if (hasNewNavigationSeek) {
      navigationSeekIntentRef.current = { key: navigationSeekKey, play: automaticResumeEnabled };
      navigationAutostartSuppressedRef.current = !automaticResumeEnabled;
      if (!automaticResumeEnabled) {
        pendingAutostartRef.current = false;
      }
    }

    // A change in this key is a legitimate moment to (re)apply the resume/initial seek: a new video, a quality
    // switch, a new stream, or a clip change. Apply on a new source, or the FIRST time a resume target arrives
    // for the current source (engagement loads async). A later resumeTime change for the SAME source — e.g.
    // the engagement cache being rewritten when you rate/favorite mid-playback — must NOT re-seek. Once the
    // caller reports the resume time loaded, a missing one is final: a resume time arriving after that was saved
    // by this playback, and seeking to it would jump back to where the tab was hidden.
    const sourceKey = `${videoId}|${selectedQuality}|${streamUrl}|${clip?.start ?? ""}|${clip?.end ?? ""}|${clip?.loop ?? ""}|${navigationSeekTo ?? ""}`;
    const isNewSource = sourceKey !== resumeSourceKeyRef.current;
    const shouldSeek =
      hasNewNavigationSeek ||
      (navigationSeekTo == null && (isNewSource || (!resumeSettledRef.current && effectiveStartTime != null)));
    if (isNewSource) {
      resumeSourceKeyRef.current = sourceKey;
      resumeSettledRef.current = effectiveStartTime != null || resumeTimeLoaded;
    } else if (shouldSeek || resumeTimeLoaded) {
      resumeSettledRef.current = true;
    }

    if (shouldSeek && (hasNewNavigationSeek || sourceRestoreRef.current?.time == null)) {
      const nextTime = hasClip
        ? Math.min(Math.max(effectiveStartTime ?? clipStart, clipStart), clipEndProp ?? duration)
        : (effectiveStartTime ?? defaultPlaybackStartTime);
      if (v && nextTime != null) {
        if (selectedQuality === "Direct") {
          v.currentTime = nextTime;
        } else {
          // oxlint-disable-next-line react/set-state-in-effect -- the resume seek for a transcode is applied by restarting the stream at this offset, decided against the mounted media element
          setTranscodeStartSec(nextTime);
        }
        setCurTime(roundPlaybackTime(nextTime));
      }
    }

    const canDelegateNavigationSeekToRecovery =
      hasNewNavigationSeek && mediaRecoveryPhase !== "healthy" && selectedQuality === "Direct" && v != null;
    if (canDelegateNavigationSeekToRecovery) {
      recordMediaUserSeek(v);
      if (automaticResumeEnabled) {
        recordMediaUserPlay();
      } else {
        recordMediaUserPause();
      }
      if (navigationSeekIntentRef.current?.key === navigationSeekKey) {
        navigationSeekIntentRef.current = null;
      }
    }

    const canConsumeNavigationSeekImmediately =
      selectedQuality === "Direct" &&
      lastLoadedSourceRef.current === effectiveSourceSignature &&
      metadataHandledGenerationRef.current === sourceGenerationRef.current &&
      v != null &&
      v.readyState >= HTMLMediaElement.HAVE_METADATA;
    if (hasNewNavigationSeek && v && canConsumeNavigationSeekImmediately) {
      if (automaticResumeEnabled) {
        void v.play().catch(() => {});
      } else {
        v.pause();
      }
      if (navigationSeekIntentRef.current?.key === navigationSeekKey) {
        navigationSeekIntentRef.current = null;
      }
    }

    if (clipLoop && clipEndProp != null) {
      setAbLoop({ a: clipStart, b: clipEndProp });
    } else if (hasClip) {
      setAbLoop({ a: null, b: null });
    }
  }, [
    automaticResumeEnabled,
    clip?.end,
    clip?.loop,
    clip?.start,
    clipEndProp,
    clipLoop,
    clipStart,
    defaultPlaybackStartTime,
    duration,
    effectiveSourceSignature,
    effectiveStartTime,
    hasClip,
    mediaRecoveryPhase,
    navigationSeekTo,
    recordMediaUserPause,
    recordMediaUserPlay,
    recordMediaUserSeek,
    resumeTimeLoaded,
    selectedQuality,
    streamUrl,
    videoId,
  ]);

  useEffect(() => {
    if (!autostart || navigationAutostartSuppressedRef.current) {
      pendingAutostartRef.current = false;
      return;
    }

    pendingAutostartRef.current = true;
    const video = videoRef.current;
    if (
      !video ||
      lastLoadedSourceRef.current !== effectiveSourceSignature ||
      metadataHandledGenerationRef.current !== sourceGenerationRef.current
    ) {
      return;
    }

    video.play().catch(() => {});
  }, [autostart, autostartToken, effectiveSourceSignature]);

  useEffect(() => {
    const handler = () => setPip(document.pictureInPictureElement === videoRef.current);
    document.addEventListener("enterpictureinpicture", handler);
    document.addEventListener("leavepictureinpicture", handler);
    return () => {
      document.removeEventListener("enterpictureinpicture", handler);
      document.removeEventListener("leavepictureinpicture", handler);
    };
  }, []);

  useEffect(() => {
    const v = videoRef.current as (HTMLVideoElement & { webkitShowPlaybackTargetPicker?: () => void }) | null;
    if (!v) return;
    const onTargetChanged = () => {
      const savedTime = v.currentTime;
      setTimeout(() => {
        if (v.currentTime < savedTime - 1) v.currentTime = savedTime;
      }, 500);
    };
    v.addEventListener("webkitcurrentplaybacktargetchanged" as never, onTargetChanged as EventListener);
    return () => v.removeEventListener("webkitcurrentplaybacktargetchanged" as never, onTargetChanged as EventListener);
  }, [mediaElement]);

  useEffect(() => {
    if (abLoop.a == null || abLoop.b == null) return;
    const v = videoRef.current;
    if (!v) return;
    const handler = () => {
      if (toAbsoluteTime(v.currentTime) >= abLoop.b!) {
        seekToAbsoluteTime(abLoop.a!, false);
      }
    };
    v.addEventListener("timeupdate", handler);
    return () => v.removeEventListener("timeupdate", handler);
  }, [abLoop, mediaElement, seekToAbsoluteTime, toAbsoluteTime]);

  useEffect(() => {
    if (journalFlushed.current) {
      return;
    }

    journalFlushed.current = true;
    window.localStorage.removeItem("cove-video-activity-journal");
  }, []);

  const flushInterval = useCallback(
    (state: string, mode: "default" | "keepalive" = "default") => {
      const video = videoRef.current;
      if (!playbackTrackingTarget || !video || intervalStart.current === null) return;
      const startSec = intervalStart.current;
      const endSec = roundPlaybackTime(lastSeenTime.current);
      if (endSec <= startSec) return;
      playbackTracker.current.recordInterval({
        startSec,
        endSec,
        mediaDurationSec: duration || video.duration || 0,
        currentPositionSec: endSec,
        state,
        mode,
      });
    },
    [duration, playbackTrackingTarget],
  );

  const flushIntervalKeepalive = useCallback(
    (state: string) => {
      flushInterval(state, "keepalive");
    },
    [flushInterval],
  );

  const startTrackedInterval = useCallback((time: number) => {
    intervalStart.current = time;
    lastSeenTime.current = time;
    lastKeepaliveSentAt.current = Date.now();
    lastTickAt.current = Date.now();
  }, []);

  // oxlint-disable-next-line react/refs -- extension lease cleanups can call this during a child's commit, before this component's layout effects, so it is kept current during render
  trackingLeaseTransitionRef.current = (paused, resume) => {
    if (paused) {
      pendingTrackingStartRef.current = null;
      if (intervalStart.current !== null) flushInterval("editing");
      intervalStart.current = null;
      return;
    }

    const video = videoRef.current;
    pendingTrackingStartRef.current =
      resume && basePlaybackTrackingTarget && video && !video.paused
        ? roundPlaybackTime(toAbsoluteTime(video.currentTime))
        : null;
  };

  useLayoutEffect(() => {
    const pendingStart = pendingTrackingStartRef.current;
    if (interactionSnapshot.pauseTracking || pendingStart === null || !basePlaybackTrackingTarget) return;
    startTrackedInterval(pendingStart);
  }, [basePlaybackTrackingTarget, interactionSnapshot.pauseTracking, startTrackedInterval]);

  useEffect(() => {
    if (!clip) {
      return;
    }

    const video = videoRef.current;
    if (!video) {
      return;
    }

    const handleClipBoundary = () => {
      // Until the current source's metadata is handled, the element's position belongs to the previous
      // source (or to none), and reading it against this source's transcode offset misplaces the clip.
      if (metadataHandledGenerationRef.current !== sourceGenerationRef.current) return;
      const absoluteTime = toAbsoluteTime(video.currentTime);
      if (absoluteTime < clipStart - CLIP_BOUNDARY_TOLERANCE_SEC) {
        seekToAbsoluteTime(clipStart, false);
        setCurTime(roundPlaybackTime(clipStart));
        return;
      }

      if (absoluteTime < clipEnd - CLIP_BOUNDARY_TOLERANCE_SEC) {
        clipEndedHandled.current = false;
        return;
      }

      if (loop) {
        if (intervalStart.current !== null) {
          flushInterval("active");
        }
        seekToAbsoluteTime(clipStart, false);
        setCurTime(roundPlaybackTime(clipStart));
        lastSeenTime.current = roundPlaybackTime(clipStart);
        if (intervalStart.current !== null) {
          startTrackedInterval(clipStart);
        }
        return;
      }

      if (clipEndedHandled.current) {
        return;
      }

      clipEndedHandled.current = true;
      video.pause();
      const clipEndPosition = roundPlaybackTime(clipEnd);
      lastSeenTime.current = clipEndPosition;
      setCurTime(clipEndPosition);
      onTimeUpdateProp?.(clipEndPosition);
      flushInterval("ended");
      intervalStart.current = null;
      setPlaying(false);
      onEndedProp?.();
    };

    video.addEventListener("timeupdate", handleClipBoundary);
    return () => {
      video.removeEventListener("timeupdate", handleClipBoundary);
    };
  }, [
    clip,
    clipEnd,
    clipStart,
    flushInterval,
    loop,
    mediaElement,
    onEndedProp,
    onTimeUpdateProp,
    seekToAbsoluteTime,
    startTrackedInterval,
    toAbsoluteTime,
  ]);

  useEffect(() => {
    if (!playbackTrackingTarget) {
      return;
    }

    // Flush the OPEN interval AND any already-queued intervals (e.g. one a pause put on the 5s batch
    // timer) via keepalive, so a refresh/close/navigation never drops the last watched span.
    const flushAllKeepalive = () => {
      flushIntervalKeepalive("paused");
      void playbackTracker.current.flush("paused", "keepalive");
      intervalStart.current = null;
    };

    const video = videoRef.current;
    if (video && !video.paused && intervalStart.current === null) {
      startTrackedInterval(roundPlaybackTime(toAbsoluteTime(video.currentTime)));
    }

    const handleVisibilityChange = () => {
      if (document.visibilityState === "hidden") {
        // Flush what was watched up to now, then CLOSE the interval so the hidden span isn't
        // bridged back in when the tab returns to the foreground.
        flushAllKeepalive();
      } else if (document.visibilityState === "visible") {
        // Reopen a fresh interval from the current position if playback is still running.
        const video = videoRef.current;
        if (video && !video.paused) {
          startTrackedInterval(roundPlaybackTime(toAbsoluteTime(video.currentTime)));
        }
      }
    };
    const handlePageHide = () => flushAllKeepalive();

    window.addEventListener("pagehide", handlePageHide);
    document.addEventListener("visibilitychange", handleVisibilityChange);
    return () => {
      window.removeEventListener("pagehide", handlePageHide);
      document.removeEventListener("visibilitychange", handleVisibilityChange);
      flushAllKeepalive();
    };
  }, [flushIntervalKeepalive, playbackTrackingTarget, startTrackedInterval, toAbsoluteTime]);

  useEffect(() => {
    const handler = () => {
      // Fullscreen moves the viewport under a pointer that has not moved, so its last position is stale.
      lastPointerRef.current = null;
      const target = fullscreenTargetRef?.current ?? containerRef.current;
      const ownsFullscreen = target != null && document.fullscreenElement === target;
      if (ownsFullscreen) playerWasFullscreenRef.current = true;
      if (!ownsFullscreen && playerWasFullscreenRef.current) {
        playerWasFullscreenRef.current = false;
        resetInteractionModes({ resumeTracking: true });
      }
      setFullscreen(ownsFullscreen);
      // Leaving fullscreen always restores the cursor (windowed mode never hides it).
      if (!ownsFullscreen) setShowCursor(true);
    };
    // A player mounted into a stage that is already full screen starts out that way.
    if (fullscreenTargetRef?.current != null && document.fullscreenElement === fullscreenTargetRef.current) {
      playerWasFullscreenRef.current = true;
      setFullscreen(true);
    }
    document.addEventListener("fullscreenchange", handler);
    return () => document.removeEventListener("fullscreenchange", handler);
  }, [fullscreenTargetRef, resetInteractionModes]);

  // Asked of the page when the idle timeout ends rather than tracked from enter/leave events: a
  // menu pick removes the item under the pointer and a resize moves the bar away from it, and
  // neither reliably sends a leave.
  const pointerRestsOnControls = useCallback(() => {
    const pointer = lastPointerRef.current;
    if (!pointer) return false;
    const element = document.elementFromPoint?.(pointer.x, pointer.y);
    if (!element) return false;
    // The bar's own box is the shaded padding above the timeline, which does not hold it.
    const controls = controlsRef.current;
    if (controls && element !== controls && controls.contains(element)) return true;
    return mobileOptionsMenuRef.current?.contains(element) === true;
  }, []);

  const resetHideTimer = useCallback(() => {
    setShowControls(true);
    setShowCursor(true);
    if (hideTimer.current) clearTimeout(hideTimer.current);
    if (interactionSnapshotRef.current.active) return;
    const scheduleHide = () => {
      hideTimer.current = setTimeout(() => {
        if (interactionSnapshotRef.current.active) {
          setShowControls(true);
          setShowCursor(true);
          return;
        }
        const video = videoRef.current;
        if (!video || video.paused) return;
        // Still resting on the controls: look again later, since the pointer can leave them
        // without moving (a click that closes a menu or resizes the player).
        if (pointerRestsOnControls()) {
          scheduleHide();
          return;
        }
        setShowControls(false);
        // Only hide the cursor in fullscreen; windowed mode keeps the pointer visible.
        if (document.fullscreenElement) setShowCursor(false);
      }, 3000);
    };
    scheduleHide();
  }, [pointerRestsOnControls]);

  const trackPointer = useCallback((e: React.PointerEvent) => {
    // Only a mouse rests on the controls; a touch or pen can leave without telling the player.
    lastPointerRef.current = e.pointerType === "mouse" ? { x: e.clientX, y: e.clientY } : null;
  }, []);

  // Rebuilt from primitive values, so a refetched but unchanged file does not restart the lookup below.
  const { width, height, frameRate, bitRate, probe } = sourceDetails ?? {};
  const { probeVersion = 0, videoCodecTag, videoProfile, videoLevel, videoBitRate } = probe ?? {};
  const decodeSource = useMemo<HevcSourceDetails>(
    () => ({
      format,
      width,
      height,
      frameRate,
      bitRate,
      probe: { probeVersion, videoCodecTag, videoProfile, videoLevel, videoBitRate },
    }),
    [bitRate, format, frameRate, height, probeVersion, videoBitRate, videoCodecTag, videoLevel, videoProfile, width],
  );
  const plannedDirectEngine = directFormatEngine?.key ?? null;
  useEffect(() => {
    // Decided once the extension runtime has loaded (see compatibilityLookupPending).
    if (browserNeedsLookup && !videoEnginesSettled) return;
    let cancelled = false;
    const probeNeeded = needsCodecProbe(format, videoCodec, audioCodec);
    const settleLookup = () => setCompatibilityLookup({ identity: compatibilityIdentity, pending: false });
    // Moves a source the browser cannot play directly onto a transcode. An empty `resolutions`
    // means no ladder rung is known, which selects a transcode at the source resolution. Nothing is
    // shown about the switch: the quality indicator naming the transcode is the only visible change.
    const applyCompatibilityFallback = (resolutions: string[]) => {
      if (
        compatibilityFallbackAppliedRef.current ||
        autoTranscodeTriedRef.current ||
        selectedQualityRef.current !== "Direct"
      ) {
        return;
      }
      compatibilityFallbackAppliedRef.current = true;
      // Piped transcodes must start at the engine position on the server.
      const restoreTime = sourceRestoreRef.current?.time;
      if (restoreTime != null) setTranscodeStartSec(restoreTime);
      const target = resolutions.length > 0 ? resolutions[resolutions.length - 1] : SOURCE_TRANSCODE_QUALITY;
      selectedQualityRef.current = target;
      setSelectedQuality(target);
    };

    // null when the ladder could not be looked up.
    const ladder = videos.getResolutions(videoId, fileId).then(
      (res) => res ?? [],
      () => null,
    );
    void ladder.then((resolutions) => {
      if (!cancelled && resolutions) setAvailableQualities(resolutions);
    });

    // The browser's codec support does not constrain a decoder that claims this container.
    // Keep the ladder request above so the viewer can still switch quality.
    if (plannedDirectEngine) {
      return () => {
        cancelled = true;
      };
    }

    const codecVerdict: Promise<CodecDecodeVerdict> = probeNeeded
      ? probeVideoStreamDecoding(videoCodec, decodeSource, nativeHlsSupported).catch(() => "unknown" as const)
      : Promise.resolve("unknown");
    void codecVerdict.then(async (videoCodecVerdict) => {
      if (cancelled) return;
      const decision = decideInitialPlayback({
        format,
        videoCodec,
        audioCodec,
        nativeHls: nativeHlsSupported,
        videoCodecVerdict,
      });
      if (decision.start === "direct") {
        // Only a lookup that held the source back has anything to release.
        if (probeNeeded) settleLookup();
        return;
      }
      const resolutions = await ladder;
      if (cancelled) return;
      // With no ladder the transcode endpoint is unproven, so an incompatible container stays on
      // Direct, where failing to demux still raises an error the player can act on. A codec the
      // browser cannot decode has no such recovery: it plays with silent audio, or with audio over a
      // frozen picture, and never fires an error, so transcode it at the source resolution instead.
      if (resolutions) applyCompatibilityFallback(resolutions);
      else if (decision.failsSilently) applyCompatibilityFallback([]);
      settleLookup();
    });
    return () => {
      cancelled = true;
    };
  }, [
    audioCodec,
    compatibilityIdentity,
    decodeSource,
    fileId,
    format,
    browserNeedsLookup,
    nativeHlsSupported,
    plannedDirectEngine,
    videoCodec,
    videoEnginesSettled,
    videoId,
  ]);

  const prepareClipForPlayback = useCallback(() => {
    const video = videoRef.current;
    const currentPosition = roundPlaybackTime(video ? toAbsoluteTime(video.currentTime) : lastSeenTime.current);

    if (!video || !clip || loop) {
      return currentPosition;
    }

    if (
      clipEndedHandled.current ||
      currentPosition >= clipEnd - CLIP_BOUNDARY_TOLERANCE_SEC ||
      currentPosition < clipStart - CLIP_BOUNDARY_TOLERANCE_SEC
    ) {
      const startPosition = roundPlaybackTime(clipStart);
      clipEndedHandled.current = false;
      seekToAbsoluteTime(clipStart, false);
      lastSeenTime.current = startPosition;
      setCurTime(startPosition);
      return startPosition;
    }

    return currentPosition;
  }, [clip, clipEnd, clipStart, loop, seekToAbsoluteTime, toAbsoluteTime]);

  const playVideo = useCallback(() => {
    const video = videoRef.current;
    if (!video) return;
    recordMediaUserPlay();
    prepareClipForPlayback();
    video.play().catch(() => {});
  }, [prepareClipForPlayback, recordMediaUserPlay]);

  const playForExtension = useCallback(async () => {
    const video = videoRef.current;
    if (!video) return;
    recordMediaUserPlay();
    prepareClipForPlayback();
    await video.play();
  }, [prepareClipForPlayback, recordMediaUserPlay]);

  const pauseForExtension = useCallback(() => {
    recordMediaUserPause();
    cancelDeferredPlay();
    videoRef.current?.pause();
  }, [cancelDeferredPlay, recordMediaUserPause]);

  const seekForExtension = useCallback(
    (seconds: number) => {
      if (!Number.isFinite(seconds)) return;
      seekToAbsoluteTime(seconds);
    },
    [seekToAbsoluteTime],
  );

  const toggleForRegisteredControl = useCallback(() => {
    const video = videoRef.current;
    if (!video) return;
    if (video.paused) void playForExtension().catch(() => {});
    else pauseForExtension();
  }, [pauseForExtension, playForExtension]);

  const seekByForRegisteredControl = useCallback(
    (seconds: number) => {
      const video = videoRef.current;
      if (!video || !Number.isFinite(seconds)) return;
      seekToAbsoluteTime(toAbsoluteTime(video.currentTime) + seconds, false);
    },
    [seekToAbsoluteTime, toAbsoluteTime],
  );

  useEffect(() => {
    if (!onPlaybackControlRegister) return;
    return onPlaybackControlRegister({
      play: playForExtension,
      pause: pauseForExtension,
      toggle: toggleForRegisteredControl,
      seekBy: seekByForRegisteredControl,
    });
  }, [
    onPlaybackControlRegister,
    pauseForExtension,
    playForExtension,
    seekByForRegisteredControl,
    toggleForRegisteredControl,
  ]);

  const toggleFullscreen = useCallback(() => {
    const nextFullscreen = !document.fullscreenElement;
    trackPlayerInteraction("fullscreen", { active: nextFullscreen, positionSec: currentTime });
    if (document.fullscreenElement) {
      void document.exitFullscreen();
      return;
    }

    const container = fullscreenTargetRef?.current ?? containerRef.current;
    if (typeof container?.requestFullscreen === "function") {
      void container.requestFullscreen();
      return;
    }

    const video = videoRef.current as
      | (HTMLVideoElement & {
          webkitEnterFullscreen?: () => void;
        })
      | null;
    video?.webkitEnterFullscreen?.();
  }, [currentTime, fullscreenTargetRef, trackPlayerInteraction]);

  useOverlayFocus(showMobileOptions, mobileOptionsMenuRef, () => setShowMobileOptions(false));

  const playerKeyboardBindings = useMemo(() => {
    const surface = extensionSurface === "quick-view" ? ("viewer" as const) : ("player" as const);
    const runWithPlayer = (action: (video: HTMLVideoElement) => void) => {
      const v = videoRef.current;
      if (!v) return;
      if (interactionSnapshotRef.current.active) return;
      action(v);
      resetHideTimer();
    };
    return [
      {
        id: "player.playPause",
        keys: "Space",
        surface,
        action: () =>
          runWithPlayer((v) => {
            if (v.paused) playVideo();
            else {
              recordMediaUserPause();
              v.pause();
            }
          }),
      },
      {
        id: "player.seekBackward",
        keys: "ArrowLeft",
        surface,
        action: () => runWithPlayer(() => seekToAbsoluteTime(currentTime - 5)),
      },
      {
        id: "player.seekForward",
        keys: "ArrowRight",
        surface,
        action: () => runWithPlayer(() => seekToAbsoluteTime(currentTime + 5)),
      },
      {
        id: "player.seekBackwardLarge",
        keys: "Shift+ArrowLeft",
        surface,
        action: () => runWithPlayer(() => seekToAbsoluteTime(currentTime - 10)),
      },
      {
        id: "player.seekForwardLarge",
        keys: "Shift+ArrowRight",
        surface,
        action: () => runWithPlayer(() => seekToAbsoluteTime(currentTime + 10)),
      },
      {
        id: "player.seekBackwardLong",
        keys: "Shift+ArrowDown",
        surface,
        action: () => runWithPlayer(() => seekToAbsoluteTime(currentTime - LONG_SKIP_SECONDS)),
      },
      {
        id: "player.seekForwardLong",
        keys: "Shift+ArrowUp",
        surface,
        action: () => runWithPlayer(() => seekToAbsoluteTime(currentTime + LONG_SKIP_SECONDS)),
      },
      {
        id: "player.volumeUp",
        keys: "ArrowUp",
        surface,
        action: () =>
          runWithPlayer((v) => {
            v.volume = Math.min(1, v.volume + 0.1);
            setVol(v.volume);
            localStorage.setItem(VOLUME_KEY, String(v.volume));
          }),
      },
      {
        id: "player.volumeDown",
        keys: "ArrowDown",
        surface,
        action: () =>
          runWithPlayer((v) => {
            v.volume = Math.max(0, v.volume - 0.1);
            setVol(v.volume);
            localStorage.setItem(VOLUME_KEY, String(v.volume));
          }),
      },
      {
        id: "player.mute",
        keys: "m",
        surface,
        action: () =>
          runWithPlayer((v) => {
            v.muted = !v.muted;
            setMuted(v.muted);
            localStorage.setItem(MUTED_KEY, String(v.muted));
          }),
      },
      {
        id: "player.fullscreen",
        keys: "f",
        surface,
        action: () => runWithPlayer(() => toggleFullscreen()),
      },
      ...Array.from({ length: 10 }, (_, value) => ({
        id: `player.seekPercent.${value}`,
        keys: String(value),
        surface,
        action: () => runWithPlayer(() => seekToAbsoluteTime(timelineStart + timelineDuration * (value / 10))),
      })),
    ];
  }, [
    currentTime,
    extensionSurface,
    playVideo,
    recordMediaUserPause,
    resetHideTimer,
    seekToAbsoluteTime,
    timelineDuration,
    timelineStart,
    toggleFullscreen,
  ]);
  useKeySequence(playerKeyboardBindings, keyboardShortcutsEnabled);

  // A control outside the player, such as the rating, can also take over Space.
  // Let the focused control or its popup consume Escape before releasing focus.
  useEffect(() => {
    if (!keyboardShortcutsEnabled || suspended || extensionSurface === "quick-view") return;
    function handleEscape(event: KeyboardEvent) {
      if (!isPlainEscape(event) || interactionSnapshotRef.current.active || document.fullscreenElement) return;
      const target = event.target;
      if (!(target instanceof HTMLElement) || target !== document.activeElement || target.tabIndex < 0) return;
      if (
        hasPageKeyboardOverlay(target) ||
        target.closest("dialog, [aria-haspopup][aria-expanded=true], [role=combobox][aria-expanded=true]")
      )
        return;
      event.preventDefault();
      target.blur();
    }
    window.addEventListener("keydown", handleEscape);
    return () => window.removeEventListener("keydown", handleEscape);
  }, [keyboardShortcutsEnabled, suspended, extensionSurface]);

  const togglePlay = () => {
    const v = videoRef.current;
    if (!v) return;
    if (v.paused) playVideo();
    else {
      recordMediaUserPause();
      v.pause();
    }
  };

  const doubleTapSeek = useDoubleTapSeek({ onTap: togglePlay, seekBy: seekByForRegisteredControl });

  const updateSeekHover = (event: React.PointerEvent<HTMLDivElement>) => {
    // Touch has no hover; a tap seeks straight away.
    if (event.pointerType === "touch") return;
    const rect = event.currentTarget.getBoundingClientRect();
    if (rect.width <= 0) return;
    const playerTop = containerRef.current?.getBoundingClientRect().top ?? 0;
    setSeekHover({
      fraction: Math.max(0, Math.min(1, (event.clientX - rect.left) / rect.width)),
      // The player clips its content, so a short player gets a smaller tile.
      maxTileHeight: rect.top - playerTop - SEEK_PREVIEW_CHROME_PX,
    });
  };

  const seekTo = (event: React.MouseEvent<HTMLDivElement>) => {
    const v = videoRef.current;
    if (!v) return;
    const rect = event.currentTarget.getBoundingClientRect();
    const pct = Math.max(0, Math.min(1, (event.clientX - rect.left) / rect.width));
    seekToAbsoluteTime(timelineStart + pct * timelineDuration);
  };

  const setVolume = useCallback((pct: number) => {
    const v = videoRef.current;
    if (!v) return;
    v.volume = pct;
    v.muted = false;
    setVol(pct);
    setMuted(false);
    localStorage.setItem(VOLUME_KEY, String(pct));
    localStorage.setItem(MUTED_KEY, "false");
  }, []);

  const setVolumeFromClientX = useCallback(
    (clientX: number) => {
      const track = volumeTrackRef.current;
      if (!track) return;
      const rect = track.getBoundingClientRect();
      setVolume(Math.max(0, Math.min(1, (clientX - rect.left) / rect.width)));
    },
    [setVolume],
  );

  const changeVolume = (event: React.MouseEvent<HTMLDivElement>) => {
    setVolumeFromClientX(event.clientX);
  };

  const startVolumeDrag = (event: React.PointerEvent<HTMLDivElement>) => {
    event.preventDefault();
    setVolumeFromClientX(event.clientX);

    const handlePointerMove = (moveEvent: PointerEvent) => setVolumeFromClientX(moveEvent.clientX);
    const handlePointerUp = () => {
      window.removeEventListener("pointermove", handlePointerMove);
      window.removeEventListener("pointerup", handlePointerUp);
      window.removeEventListener("pointercancel", handlePointerUp);
    };

    window.addEventListener("pointermove", handlePointerMove);
    window.addEventListener("pointerup", handlePointerUp, { once: true });
    window.addEventListener("pointercancel", handlePointerUp, { once: true });
  };

  const changeRate = useCallback((nextRate: number) => {
    if (!Number.isFinite(nextRate)) return;
    const supportedRate = Math.min(PLAYBACK_RATES[PLAYBACK_RATES.length - 1], Math.max(PLAYBACK_RATES[0], nextRate));
    const v = videoRef.current;
    try {
      if (v) v.playbackRate = supportedRate;
    } catch {
      return;
    }
    setRate(supportedRate);
    setShowSpeed(false);
  }, []);

  // Has the next source continue at the current position and play state. Returns that position.
  const keepPlaybackForNextSource = () => {
    const v = videoRef.current;
    // A replacement can fail before it consumes the previous element's restore.
    const pending = sourceRestoreRef.current;
    const time = pending?.time ?? (v ? toAbsoluteTime(v.currentTime) : currentTime);
    const shouldPlay = pending?.shouldPlay ?? (v ? shouldResumePlayback(v) : false);
    sourceRestoreRef.current = { time, shouldPlay };
    holdFrame();
    return time;
  };

  const changeQuality = (quality: string) => {
    setShowQuality(false);
    if (quality === selectedQuality) {
      // Direct is also the initial placeholder while the compatibility lookup is in flight.
      if (quality === "Direct" && compatibilityLookupPending) autoTranscodeTriedRef.current = true;
      return;
    }
    audioTrackLeftDirectRef.current = false;
    const curTime = keepPlaybackForNextSource();
    if (quality === "Direct") {
      // The direct stream of this file always plays its first track.
      if (!directAudioTrackSupported) setChosenAudioTrack(null);
      setTranscodeStartSec(0);
      autoTranscodeTriedRef.current = true;
    } else {
      setTranscodeStartSec(curTime);
    }
    selectedQualityRef.current = quality;
    setSelectedQuality(quality);
  };

  const highestTranscodeQuality = () =>
    availableQualities.length > 0 ? availableQualities[availableQualities.length - 1] : SOURCE_TRANSCODE_QUALITY;

  const changeAudioTrack = (index: number) => {
    setShowAudioTracks(false);
    if (index === audioTrack) return;
    const time = keepPlaybackForNextSource();
    setChosenAudioTrack(index);
    const onDirect = selectedQuality === "Direct";
    // A browser plays a track it cannot decode as silence, without an error to recover from.
    const playsDirectly =
      (directAudioTrackSupported || index === directDefaultAudioTrack) &&
      (directFormatEngine != null || isBrowserCompatibleAudio(selectableAudioTracks[index].codec));
    const useDirect = playsDirectly && (onDirect || audioTrackLeftDirectRef.current);
    setTranscodeStartSec(useDirect ? 0 : time);
    if (useDirect === onDirect) return;
    audioTrackLeftDirectRef.current = !useDirect;
    const quality = useDirect ? "Direct" : highestTranscodeQuality();
    selectedQualityRef.current = quality;
    setSelectedQuality(quality);
  };

  // Fall back to server-side transcoding when the source can't be played directly in the
  // browser — a non-native container (avi, wmv, …) or a native container with an unsupported
  // codec that fails to load. Triggered from the <video> onError handler, after a reachable
  // <source> is rejected twice (see handleDirectSourceRejected), and by the frozen-video watchdog.
  // Picks the highest available ladder rung, or a source-resolution transcode when no ladder
  // entries exist. One-shot per file, and never after the viewer picked Direct themselves.
  const fallbackToTranscode = () => {
    if (autoTranscodeTriedRef.current) return;
    autoTranscodeTriedRef.current = true;
    changeQuality(highestTranscodeQuality());
  };

  // A browser that demuxes the container but cannot decode the video track raises no error: it plays
  // the audio over a frozen picture. Watch Direct playback of a file with a video stream for that and
  // move it to a transcode at the current position, with nothing shown beyond the quality indicator.
  const hasVideoStream = !!videoCodec?.trim();
  useFrozenVideoWatchdog(
    videoRef,
    !activeEngine && isDirectSource && hasVideoStream && !compatibilityLookupPending && !suspended,
    `${videoId}|${fileId ?? ""}|${effectiveStreamUrl}`,
    fallbackToTranscode,
  );

  // A <source> that fails resource selection looks the same whether the browser cannot demux the
  // container or the request itself failed (an error status or a dropped connection). Probe the
  // direct URL before deciding: an unreachable stream is recovered in place like any other network
  // error. A reachable one is retried once too, because a brief outage has usually passed by the
  // time the probe runs; only a stream rejected twice in a row while reachable moves to a transcode.
  const handleDirectSourceRejected = (video: HTMLVideoElement, src: string) => {
    const generation = sourceGenerationRef.current;
    const playIntent = playing || !video.paused ? "play" : "pause";
    void serverAwareFetch(src, {
      headers: { Range: "bytes=0-0" },
      cache: "no-store",
      timeoutMs: SOURCE_PROBE_TIMEOUT_MS,
    })
      .then((response) => {
        void response.body?.cancel();
        if (response.ok) return "reachable";
        return response.status === 400 || response.status === 422 ? "refused" : "unreachable";
      })
      .catch(() => "unreachable")
      .then((outcome) => {
        if (sourceGenerationRef.current !== generation || videoRef.current !== video) return;
        if (outcome === "refused" && chosenAudioTrack != null && directAudioTrackSupported) {
          // The server cannot put this track in the direct stream, so a transcode plays it.
          setDirectAudioTrackRefused(true);
          changeQuality(highestTranscodeQuality());
          audioTrackLeftDirectRef.current = true;
        } else if (outcome !== "reachable") {
          directRetriedGenerationRef.current = null;
          // serverAwareFetch already reported the probe outcome to server availability.
          recordMediaNetworkError(video, playIntent, false);
        } else if (directRetriedGenerationRef.current !== generation) {
          directRetriedGenerationRef.current = generation;
          recordMediaNetworkError(video, playIntent, false);
        } else if (activeEngineKey) {
          // The engine cannot open this file; let the next engine or the browser's <video> try it
          // before giving up on direct playback.
          failActiveEngine();
        } else {
          fallbackToTranscode();
        }
      });
  };

  useEffect(() => {
    // Runs once the mounted element is tracked, and again for a new element (see attachMediaElement).
    if (compatibilityLookupPending || suspended || !mediaElement || mediaElement !== videoRef.current) return;
    const video = videoRef.current;
    if (!video) {
      return;
    }

    const source = sourceRef.current ?? video.querySelector("source");
    const sourceSrcMatches = source?.getAttribute("src") === effectiveStreamUrl;
    const sourceTypeMatches = effectiveSourceType
      ? source?.getAttribute("type") === effectiveSourceType
      : !source?.hasAttribute("type");
    const sourceIsCurrent =
      lastLoadedSourceRef.current === effectiveSourceSignature && sourceSrcMatches && sourceTypeMatches;
    if (sourceIsCurrent && metadataHandledGenerationRef.current === sourceGenerationRef.current) {
      return;
    }
    const isSameVideo = lastLoadedVideoIdRef.current === videoId;
    if (!sourceIsCurrent) {
      sourceGenerationRef.current += 1;
      metadataHandledGenerationRef.current = null;
      lastLoadedSourceRef.current = effectiveSourceSignature;
      lastLoadedVideoIdRef.current = videoId;

      if (source) {
        source.setAttribute("src", effectiveStreamUrl);
        if (effectiveSourceType) {
          source.setAttribute("type", effectiveSourceType);
        } else {
          source.removeAttribute("type");
        }
      }
    }
    const sourceGeneration = sourceGenerationRef.current;

    const pendingRestore = sourceRestoreRef.current;
    const pendingNavigationSeek = navigationSeekIntentRef.current;
    const shouldAutoplayAfterLoad =
      pendingNavigationSeek?.play ??
      pendingRestore?.shouldPlay ??
      (pendingAutostartRef.current || (autostart && !isSameVideo));

    // Capture the current absolute playback position BEFORE video.load() resets the element. If a
    // source reload happens mid-playback (e.g. a transient src refresh) with no explicit restore /
    // clip / resume target, we restore to this position instead of letting the element seek to 0.
    // Only treat it as a real position when the video had already started playing.
    const positionBeforeLoad =
      isSameVideo && video.currentTime > 0.01
        ? selectedQuality === "Direct"
          ? video.currentTime
          : transcodeStartSec + video.currentTime
        : undefined;

    const handleLoadedMetadata = () => {
      if (sourceGenerationRef.current !== sourceGeneration) {
        return;
      }
      const pendingImperativeSeek =
        pendingImperativeSeekRef.current?.mediaIdentity === mediaIdentity ? pendingImperativeSeekRef.current : null;
      metadataHandledGenerationRef.current = sourceGeneration;
      if (sourceRestoreRef.current === pendingRestore) {
        sourceRestoreRef.current = null;
      }
      const mediaDuration =
        selectedQuality === "Direct" && Number.isFinite(video.duration) && video.duration > 0
          ? video.duration
          : duration;
      const configuredStartTime = getConfiguredPlaybackStartTime(
        mediaDuration,
        playerVideoStartPercent,
        playerVideoStartMinDuration,
      );
      const targetTime =
        pendingImperativeSeek?.time ??
        (pendingNavigationSeek ? navigationSeekTo : pendingRestore?.time) ??
        (hasClip
          ? Math.min(Math.max(effectiveResumeTime ?? clipStart, clipStart), clipEndProp ?? mediaDuration)
          : (effectiveResumeTime ?? configuredStartTime)) ??
        positionBeforeLoad;
      if (targetTime != null && Number.isFinite(targetTime)) {
        video.currentTime = selectedQuality === "Direct" ? targetTime : Math.max(0, targetTime - transcodeStartSec);
        setCurTime(roundPlaybackTime(targetTime));
      }

      if (pendingImperativeSeekRef.current === pendingImperativeSeek) {
        pendingImperativeSeekRef.current = null;
      }

      if (pendingNavigationSeek && navigationSeekIntentRef.current?.key === pendingNavigationSeek.key) {
        navigationSeekIntentRef.current = null;
      }

      if (shouldAutoplayAfterLoad || pendingImperativeSeek?.play) {
        pendingAutostartRef.current = false;
        video.play().catch(() => {});
      } else if (pendingNavigationSeek) {
        video.pause();
      }
    };

    if (sourceIsCurrent && video.readyState >= 1) {
      handleLoadedMetadata();
      return;
    }

    // Some engines synchronously apply their own initial seek after dispatching loadedmetadata.
    // Let that finish before restoring the position and starting playback.
    let cancelled = false;
    const onMetadata = () => {
      if (!activeEngineKey) return handleLoadedMetadata();
      queueMicrotask(() => {
        if (!cancelled && videoRef.current === video) handleLoadedMetadata();
      });
    };
    video.addEventListener("loadedmetadata", onMetadata, { once: true });
    if (!sourceIsCurrent) {
      video.load();
    }
    return () => {
      cancelled = true;
      video.removeEventListener("loadedmetadata", onMetadata);
    };
  }, [
    activeEngineKey,
    autostart,
    clipEndProp,
    clipStart,
    compatibilityLookupPending,
    duration,
    effectiveResumeTime,
    effectiveSourceSignature,
    effectiveSourceType,
    effectiveStreamUrl,
    hasClip,
    mediaElement,
    mediaIdentity,
    navigationSeekTo,
    playerVideoStartMinDuration,
    playerVideoStartPercent,
    selectedQuality,
    suspended,
    transcodeStartSec,
    videoId,
  ]);

  // Release the media element's network connection when the player unmounts or moves to another
  // element (an engine falling back to <video>). Without this, leaving a
  // video (back to the list, or advancing to the next item in a queue when the player is keyed by id)
  // leaves the browser holding the open stream/transcode connection until GC. That pins a server-side
  // transcode slot and, after several videos, can exhaust the browser's per-host connection pool so
  // subsequent requests — including the next video's metadata fetch — stall, leaving a blank page.
  useEffect(() => {
    const video = mediaElement;
    return () => {
      if (!video) return;
      try {
        video.pause();
        // Clear the <source> URLs and reload so the element aborts any in-flight download instead of
        // re-selecting the same source. Removing the attribute (not the node) avoids fighting React's
        // own unmount removal.
        video.querySelectorAll("source").forEach((s) => s.removeAttribute("src"));
        video.removeAttribute("src");
        video.load();
        lastLoadedSourceRef.current = null;
      } catch {
        // Ignore — element may already be detached.
      }
    };
  }, [mediaElement]);

  const togglePip = async () => {
    const v = videoRef.current;
    if (!v) return;
    try {
      if (document.pictureInPictureElement) {
        await document.exitPictureInPicture();
      } else {
        await v.requestPictureInPicture();
      }
    } catch {
      // PiP not supported or denied.
    }
  };

  const cycleAbLoop = () => {
    const v = videoRef.current;
    if (!v) return;
    if (abLoop.a == null) {
      setAbLoop({ a: currentTime, b: null });
    } else if (abLoop.b == null) {
      const rawEnd = currentTime;
      const cappedEnd =
        maxLoopDuration > 0 && rawEnd > abLoop.a ? Math.min(rawEnd, abLoop.a + maxLoopDuration) : rawEnd;
      setAbLoop({ a: abLoop.a, b: cappedEnd });
    } else {
      setAbLoop({ a: null, b: null });
    }
  };

  // Faces have a box on nearly every second, which would fill the bar.
  const vrTimeline = useMemo(
    () => ({
      marks: segments
        .filter((segment) => !isFaceTimelineSegment(segment))
        .map((segment) => ({
          start: segment.startSec,
          end: segment.endSec ?? segment.startSec,
          label: segment.title || segment.tagName || segment.performerName || segment.refLabel,
          colour: segment.colorHint,
        })),
      previews: seekPreviewSprites,
    }),
    [segments, seekPreviewSprites],
  );

  const seekPreviewEntry =
    seekHover && seekPreviewSprites
      ? seekPreviewSprites.entries[
          findSpriteIndex(seekPreviewSprites.entries, timelineStart + seekHover.fraction * timelineDuration)
        ]
      : undefined;
  // Fit the tile's own aspect ratio inside the box, so portrait tiles stay small too.
  const seekPreviewBox = compactControls ? SEEK_PREVIEW_COMPACT_BOX : SEEK_PREVIEW_BOX;
  const seekPreviewWidth =
    seekHover && seekPreviewEntry
      ? Math.floor(
          Math.min(
            seekPreviewBox.width,
            Math.min(seekPreviewBox.height, seekHover.maxTileHeight) * (seekPreviewEntry.w / seekPreviewEntry.h),
          ),
        )
      : 0;

  const fmtTime = (value: number) => {
    if (!isFinite(value)) return "0:00";
    const h = Math.floor(value / 3600);
    const m = Math.floor((value % 3600) / 60);
    const sec = Math.floor(value % 60);
    return h > 0
      ? `${h}:${m.toString().padStart(2, "0")}:${sec.toString().padStart(2, "0")}`
      : `${m}:${sec.toString().padStart(2, "0")}`;
  };

  // Without sprites, or in a player too short for a useful tile, the preview is only the time.
  const showSeekPreviewTile = seekPreviewWidth >= 32;
  const seekPreviewContentWidth = showSeekPreviewTile ? seekPreviewWidth : SEEK_TIME_LABEL_WIDTH;
  // clamp() keeps the preview (content plus 1px border) inside the seek bar near either end. A timeline of 0.001 s
  // is the placeholder for a duration that is not known yet.
  const seekPreview =
    seekHover && timelineDuration > 0.001 ? (
      <div
        className="pointer-events-none absolute bottom-full mb-2 -translate-x-1/2 overflow-hidden rounded border border-white/30 bg-black shadow-lg"
        style={{
          left: `clamp(${seekPreviewContentWidth / 2 + 1}px, ${seekHover.fraction * 100}%, calc(100% - ${seekPreviewContentWidth / 2 + 1}px))`,
        }}
        aria-hidden="true"
        data-testid="seek-preview"
      >
        {showSeekPreviewTile && seekPreviewSprites && seekPreviewEntry ? (
          <div style={spriteTileStyle(seekPreviewSprites, seekPreviewEntry, seekPreviewWidth)} />
        ) : null}
        <div
          className="bg-black/80 py-0.5 text-center text-[11px] font-medium text-white tabular-nums"
          style={{ minWidth: seekPreviewContentWidth }}
        >
          {fmtTime(seekHover.fraction * timelineDuration)}
        </div>
      </div>
    ) : null;

  const mediaPlayerExtensionContext = useMemo<MediaPlayerExtensionContext | null>(
    () =>
      extensionSurface
        ? {
            hostType: "video",
            hostId: videoId,
            surface: extensionSurface,
            currentTime,
            duration,
            playing,
            playbackRate: rate,
            intrinsicWidth: intrinsicSize.width,
            intrinsicHeight: intrinsicSize.height,
            contentRect: videoBox,
            play: playForExtension,
            pause: pauseForExtension,
            seek: seekForExtension,
            setPlaybackRate: changeRate,
            // Every rendered contribution receives an owner-bound implementation
            // from createMediaPlayerEntryContext below.
            acquireInteractionMode: () => () => {},
          }
        : null,
    [
      currentTime,
      changeRate,
      duration,
      extensionSurface,
      intrinsicSize.height,
      intrinsicSize.width,
      pauseForExtension,
      playForExtension,
      rate,
      playing,
      seekForExtension,
      videoBox,
      videoId,
    ],
  );
  const mediaPlayerExtensionResetKey = useMemo(
    () => ({ videoId, interactionResetKey }),
    [interactionResetKey, videoId],
  );
  usePublishActiveMedia(
    // oxlint-disable-next-line react/refs -- the context holds ref-reading player callbacks that extensions call from events, not during render
    mediaPlayerExtensionContext
      ? {
          kind: "video",
          id: mediaPlayerExtensionContext.hostId,
          surface: mediaPlayerExtensionContext.surface,
          positionSeconds: mediaPlayerExtensionContext.currentTime,
        }
      : null,
    fullscreen ? 40 : extensionSurface === "quick-view" ? 20 : 10,
  );

  const createMediaPlayerEntryContext = useCallback(
    (entry: SlotEntry<MediaPlayerExtensionContext>) => {
      const ownerKey = JSON.stringify([entry.extensionId ?? null, entry.id]);
      // resetInteractionModes clears every owner token and bumps the generation, which replaces this factory
      // so each slot entry re-mounts with a fresh token for the new generation.
      const ownerToken = Symbol(`${ownerKey}#${interactionGeneration}`);
      return {
        context: {
          acquireInteractionMode: (options?: MediaPlayerInteractionModeOptions) =>
            acquireOwnerInteractionMode(ownerKey, ownerToken, options),
        },
        mount: () => {
          ownerTokensRef.current.set(ownerKey, ownerToken);
          return () => releaseOwner(ownerKey, ownerToken, true);
        },
      };
    },
    [acquireOwnerInteractionMode, interactionGeneration, releaseOwner],
  );

  // The media element's handlers. Attached with addEventListener (below) rather than React props,
  // because React only wires media events on native <video> and an engine renders its own element.
  const mediaEventHandlers: Record<string, (event: Event) => void> = {
    loadedmetadata: (event) => {
      const video = event.currentTarget as HTMLVideoElement;
      if (video && video.playbackRate !== rate) {
        try {
          video.playbackRate = rate;
        } catch {
          setRate(video.playbackRate);
        }
      }
      directRetriedGenerationRef.current = null;
      handleVideoMetricsReady();
      recordMediaMetadataLoaded();
    },
    loadeddata: handleVideoMetricsReady,
    error: (event) => {
      const video = event.currentTarget as HTMLVideoElement;
      const code = video.error?.code;
      // An intentional unload while compatibility lookup is pending may emit ABORTED. It is
      // not a playback failure and must not start media recovery for the previous resource.
      if (compatibilityLookupPending || suspended) return;
      // Only a genuine container/codec failure (DECODE / SRC_NOT_SUPPORTED) warrants swapping to a
      // server transcode. MEDIA_ERR_NETWORK (2) / MEDIA_ERR_ABORTED (1) are transient buffering
      // stalls — recover in place at the same position rather than reloading from 0.
      if (code === MediaError.MEDIA_ERR_DECODE || code === MediaError.MEDIA_ERR_SRC_NOT_SUPPORTED) {
        // An engine that cannot play the stream hands it to the next engine or the browser's
        // <video> first; only a failure there moves direct playback to a transcode.
        if (activeEngineKey) failActiveEngine();
        else if (selectedQuality === "Direct") fallbackToTranscode();
      } else if (code === MediaError.MEDIA_ERR_NETWORK || code === MediaError.MEDIA_ERR_ABORTED) {
        recordMediaNetworkError(
          video,
          playing || !video.paused ? "play" : "pause",
          code === MediaError.MEDIA_ERR_NETWORK,
        );
      }
    },
    waiting: (event) => {
      const video = event.currentTarget as HTMLVideoElement;
      recordMediaWaiting(video, playing || !video.paused ? "play" : "pause");
    },
    stalled: (event) => {
      const video = event.currentTarget as HTMLVideoElement;
      recordMediaStalled(video, playing || !video.paused ? "play" : "pause");
    },
    canplay: (event) => {
      recordMediaCanPlay(event.currentTarget as HTMLVideoElement);
    },
    playing: () => {
      recordMediaPlaying();
    },
    play: () => {
      navigationAutostartSuppressedRef.current = false;
      setPlaying(true);
      onPlaybackStateChange?.(true);
      pendingAutostartRef.current = false;
      const currentPos = prepareClipForPlayback();
      if (!interactionSnapshotRef.current.pauseTracking) {
        pendingTrackingStartRef.current = null;
        startTrackedInterval(currentPos);
      }
      if (!playTriggered.current) {
        playTriggered.current = true;
        onPlay?.();
      }
    },
    pause: () => {
      setPlaying(false);
      onPlaybackStateChange?.(false);
      onPause?.();
      if (intervalStart.current === null && pendingTrackingStartRef.current !== null) {
        startTrackedInterval(pendingTrackingStartRef.current);
      }
      pendingTrackingStartRef.current = null;
      flushInterval("paused");
      intervalStart.current = null;
      trackPlayerInteraction("pause", { positionSec: lastSeenTime.current });
    },
    seeking: () => {
      if (intervalStart.current === null && pendingTrackingStartRef.current !== null) {
        startTrackedInterval(pendingTrackingStartRef.current);
      }
      pendingTrackingStartRef.current = null;
      if (intervalStart.current !== null) {
        flushInterval("active");
        intervalStart.current = null;
      }
      const video = videoRef.current;
      const seekTarget = video ? toAbsoluteTime(video.currentTime) : undefined;
      if (video && seekTarget != null && Number.isFinite(seekTarget)) recordMediaUserSeek(video);
      trackPlayerInteraction("seek", {
        fromSec: lastSeenTime.current,
        toSec: seekTarget != null ? roundPlaybackTime(seekTarget) : undefined,
      });
    },
    seeked: () => {
      if (mediaRecoveryPhase === "healthy") setIsBuffering(false);
      const video = videoRef.current;
      if (video && !video.paused && !interactionSnapshotRef.current.pauseTracking) {
        const time = roundPlaybackTime(toAbsoluteTime(video.currentTime));
        startTrackedInterval(time);
      }
    },
    timeupdate: () => {
      const v = videoRef.current;
      if (v) recordMediaProgress(v);
      const time = roundPlaybackTime(v ? toAbsoluteTime(v.currentTime) : 0);
      setCurTime(time);
      onTimeUpdateProp?.(time);
      // Don't accrue watch time while the tab is backgrounded: a <video> can keep playing and
      // firing timeupdate in a hidden tab, and counting that pollutes engagement/watch data.
      if (document.hidden) return;
      if (intervalStart.current === null && pendingTrackingStartRef.current !== null) {
        startTrackedInterval(pendingTrackingStartRef.current);
      }
      pendingTrackingStartRef.current = null;
      const now = Date.now();
      if (trackingEnabled && intervalStart.current !== null) {
        const wallDt = lastTickAt.current > 0 ? (now - lastTickAt.current) / 1000 : 0;
        const rate = v?.playbackRate ?? 1;
        // Max contiguous media-time advance since the last tick (+ tolerance for jitter/buffering).
        const maxAdvance = Math.max(1, wallDt * rate + 1);
        const advance = time - lastSeenTime.current;
        if (advance >= -0.5 && advance <= maxAdvance) {
          // Contiguous playback → extend the watched interval.
          lastSeenTime.current = time;
          if (now - lastKeepaliveSentAt.current >= 10000) {
            lastKeepaliveSentAt.current = now;
            flushInterval("active");
            intervalStart.current = time;
          }
        } else {
          // Discontinuity (a seek): close the interval at the real last-watched position and reopen at
          // the new one, so the skipped span is never counted as watched.
          flushInterval("active");
          startTrackedInterval(time);
        }
      } else {
        lastSeenTime.current = time;
      }
      lastTickAt.current = now;
    },
    progress: () => {
      const v = videoRef.current;
      if (v && v.buffered.length > 0)
        setBuffered(Math.min(duration, toAbsoluteTime(v.buffered.end(v.buffered.length - 1))));
    },
    ended: () => {
      recordMediaEnded();
      if (loop) {
        flushInterval("active");
        intervalStart.current = null;
        seekToAbsoluteTime(timelineStart, true);
        return;
      }
      // A native ended event is authoritative even if the browser's final timeupdate landed a
      // little before the media boundary. Report the configured end so completed playback clears
      // its resume position instead of reopening at the last fraction of a second.
      lastSeenTime.current = roundPlaybackTime(duration || toAbsoluteTime(videoRef.current?.currentTime ?? 0));
      setPlaying(false);
      flushInterval("ended");
      intervalStart.current = null;
      onEndedProp?.();
    },
  };
  const handleMediaEvent = useEffectEvent((event: Event) => {
    mediaEventHandlers[event.type]?.(event);
  });
  // A layout effect, so these run before the timeupdate listeners of the clip boundary and A-B loop
  // effects, as React's own media props did.
  useLayoutEffect(() => {
    if (!mediaElement) return;
    const listener = (event: Event) => handleMediaEvent(event);
    for (const type of MEDIA_EVENT_TYPES) mediaElement.addEventListener(type, listener);
    return () => {
      for (const type of MEDIA_EVENT_TYPES) mediaElement.removeEventListener(type, listener);
    };
  }, [mediaElement]);

  // What the browser's <video> and an engine's element both receive: the same attributes, and the same
  // <source> and <track> children, which an engine handles like <video> does.
  const mediaElementProps: VideoEngineProps = {
    className: "w-full h-full object-contain cursor-pointer",
    style: showCursor ? videoStyle : { ...videoStyle, cursor: "none" },
    preload: "metadata",
    poster: posterUrl,
    playsInline: true,
    // Anchor subsequent Tab presses to the player without adding a stop before Seek.
    tabIndex: -1,
    onPointerDown: doubleTapSeek.onPointerDown,
    onClick: interactionSnapshot.active
      ? undefined
      : (event) => {
          event.currentTarget.focus({ preventScroll: true });
          doubleTapSeek.onClick(event);
        },
    onDoubleClick: interactionSnapshot.active ? undefined : () => doubleTapSeek.onDoubleClick(toggleFullscreen),
    ...(airplayAvailable ? ({ "x-webkit-airplay": "allow" } as Record<string, string>) : {}),
  };
  const mediaElementChildren = (
    <>
      <source
        ref={sourceRef}
        src={compatibilityLookupPending || suspended ? undefined : effectiveStreamUrl}
        type={effectiveSourceType}
        onError={(e) => {
          // A source the browser cannot demux fails during resource selection, which fires
          // `error` on the <source> and leaves video.error null — so the element's error handler
          // never sees it and the player sits dead with no message. Containers such as flv,
          // mpegts and mpeg-ps reach the user this way, but so does a failed request.
          if (compatibilityLookupPending || suspended) return;
          // Teardown clears the src to abort in-flight downloads; that is not a playback failure.
          const src = e.currentTarget.getAttribute("src");
          if (!src) return;
          const video = videoRef.current;
          if (video?.networkState !== HTMLMediaElement.NETWORK_NO_SOURCE) return;
          if (selectedQuality === "Direct") handleDirectSourceRejected(video, src);
          // A transcode cannot be range-probed like a direct file. Retry it on the next player.
          else if (activeEngineKey) failActiveEngine();
        }}
      />
      {subtitles.map((option) =>
        // Only a chosen track is read from the video, because that can keep the server busy for long.
        option.embedded && option.key !== selectedSubtitle?.key ? null : (
          <track
            // A new element for each source: one that is reused still looks loaded when its source changes.
            key={option.src}
            kind="subtitles"
            src={option.src}
            srcLang={option.language ?? "en"}
            label={option.label}
            default={option.key === selectedSubtitle?.key}
          />
        ),
      )}
    </>
  );
  const EngineComponent = activeEngine?.Component;

  return (
    <div
      ref={containerRef}
      className="relative group w-full h-full flex items-center justify-center bg-black"
      style={{ cursor: showCursor ? undefined : "none" }}
      onPointerMoveCapture={trackPointer}
      onMouseMove={resetHideTimer}
      onMouseLeave={() => {
        lastPointerRef.current = null;
        if (playing && !interactionSnapshotRef.current.active) setShowControls(false);
      }}
    >
      {activeEngine && EngineComponent ? (
        <ExtensionErrorBoundary
          key={`${activeEngine.key}:${activeEngine.revision}`}
          extensionId={activeEngine.extensionId}
          fallbackRender={() => null}
          onError={failActiveEngine}
        >
          <EngineComponent {...mediaElementProps} ref={attachMediaElement}>
            {mediaElementChildren}
          </EngineComponent>
        </ExtensionErrorBoundary>
      ) : (
        <video {...mediaElementProps} ref={attachMediaElement}>
          {mediaElementChildren}
        </video>
      )}
      {/* Black beside the picture, because the poster underneath can have another shape. */}
      <canvas
        ref={heldFrameRef}
        hidden
        aria-hidden="true"
        data-testid="held-frame"
        className="pointer-events-none absolute inset-0 h-full w-full bg-black object-contain"
        style={videoStyle}
      />
      {subtitleMessage ? (
        <div
          role="status"
          className="pointer-events-none absolute left-1/2 top-4 z-10 -translate-x-1/2 rounded bg-black/70 px-3 py-1 text-sm text-white"
        >
          {subtitleMessage}
        </div>
      ) : null}
      <DoubleTapSeekIndicator indicator={doubleTapSeek.indicator} />

      <DetectionBoxes detections={activeDetections} facesById={faceLabelsById} picture={videoBox} />

      {/* oxlint-disable-next-line react/refs -- the context holds ref-reading player callbacks that extensions call from events, not during render */}
      {mediaPlayerExtensionContext ? (
        <div className="pointer-events-none absolute inset-0 z-[4]">
          <ExtensionSlot
            slot={MEDIA_PLAYER_OVERLAY_SLOT}
            context={mediaPlayerExtensionContext}
            contextResetKey={mediaPlayerExtensionResetKey}
            createEntryContext={createMediaPlayerEntryContext}
            wrapperClassName="contents pointer-events-auto"
          />
        </div>
      ) : null}

      <div
        ref={controlsRef}
        inert={interactionSnapshot.hideNativeControls}
        className={`absolute bottom-0 left-0 right-0 z-[5] bg-gradient-to-t from-black/90 via-black/50 to-transparent transition-opacity has-[:focus-visible]:opacity-100 has-[:focus-visible]:pointer-events-auto ${
          showControls && !interactionSnapshot.hideNativeControls ? "opacity-100" : "opacity-0 pointer-events-none"
        }`}
        style={{ padding: "40px 0 0 0" }}
      >
        <div className="px-3">
          <div
            className="relative h-4 flex items-center cursor-pointer group/seek has-[:focus-visible]:ring-2 has-[:focus-visible]:ring-accent"
            onClick={seekTo}
            onPointerMove={updateSeekHover}
            onPointerLeave={() => setSeekHover(null)}
          >
            <input
              type="range"
              className="sr-only"
              aria-label="Seek"
              aria-valuetext={fmtTime(visibleCurrentTime)}
              min={0}
              max={timelineDuration}
              step={1}
              value={visibleCurrentTime}
              onChange={(event) => seekToAbsoluteTime(timelineStart + event.currentTarget.valueAsNumber)}
              onClick={(event) => event.stopPropagation()}
            />
            {seekPreview}
            <div className="w-full h-1 bg-white/20 rounded-full group-hover/seek:h-1.5 transition-all relative">
              <div
                className="absolute top-0 left-0 h-full bg-white/30 rounded-full"
                style={{ width: `${(visibleBuffered / timelineDuration) * 100}%` }}
              />
              <div
                className="absolute top-0 left-0 h-full bg-accent rounded-full"
                style={{ width: `${(visibleCurrentTime / timelineDuration) * 100}%` }}
              />
              {abLoop.a != null && (
                <div
                  className="absolute top-0 h-full bg-accent/25 pointer-events-none"
                  style={{
                    left: `${((abLoop.a - timelineStart) / timelineDuration) * 100}%`,
                    width: abLoop.b != null ? `${((abLoop.b - abLoop.a) / timelineDuration) * 100}%` : "2px",
                  }}
                />
              )}
            </div>
            <div
              className="absolute top-1/2 -translate-y-1/2 w-3 h-3 bg-accent rounded-full opacity-0 group-hover/seek:opacity-100 transition-opacity"
              style={{ left: `${(visibleCurrentTime / timelineDuration) * 100}%`, transform: "translate(-50%, -50%)" }}
            />
          </div>
        </div>

        <div className="flex items-center gap-1 px-2 py-2 text-white md:gap-2 md:px-3">
          {onPrev && (
            <button onClick={onPrev} className="hover:text-accent p-1" title="Previous video">
              <SkipBack className="w-4 h-4 fill-current" />
            </button>
          )}

          <button aria-label={playing ? "Pause" : "Play"} onClick={togglePlay} className="hover:text-accent p-1">
            {playing ? <Pause className="w-5 h-5" /> : <Play className="w-5 h-5" />}
          </button>

          {onNext && (
            <button onClick={onNext} className="hover:text-accent p-1" title="Next video">
              <SkipForward className="w-4 h-4 fill-current" />
            </button>
          )}

          <button
            onClick={() => seekToAbsoluteTime(currentTime - 10)}
            className="hidden hover:text-accent p-1 md:inline-flex"
            title="Back 10s"
          >
            <SkipBack className="w-4 h-4" />
          </button>
          <button
            onClick={() => seekToAbsoluteTime(currentTime + 10)}
            className="hidden hover:text-accent p-1 md:inline-flex"
            title="Forward 10s"
          >
            <SkipForward className="w-4 h-4" />
          </button>

          <button
            aria-label={muted ? "Unmute" : "Mute"}
            onClick={() => {
              const v = videoRef.current;
              if (!v) return;
              v.muted = !v.muted;
              setMuted(v.muted);
              localStorage.setItem(MUTED_KEY, String(v.muted));
            }}
            className="hover:text-accent p-1"
          >
            {muted || vol === 0 ? <VolumeX className="w-4 h-4" /> : <Volume2 className="w-4 h-4" />}
          </button>
          <div
            ref={volumeTrackRef}
            className="hidden w-20 h-3 items-center cursor-pointer group/vol touch-none md:flex has-[:focus-visible]:ring-2 has-[:focus-visible]:ring-accent"
            onClick={changeVolume}
            onPointerDown={startVolumeDrag}
          >
            <input
              type="range"
              className="sr-only"
              aria-label="Volume"
              value={Math.round((muted ? 0 : vol) * 100)}
              onChange={(event) => setVolume(event.currentTarget.valueAsNumber / 100)}
              onClick={(event) => event.stopPropagation()}
            />
            <div className="w-full h-1 bg-white/20 rounded-full relative">
              <div
                className="absolute top-0 left-0 h-full bg-white rounded-full"
                style={{ width: `${(muted ? 0 : vol) * 100}%` }}
              />
            </div>
          </div>

          <span className="ml-1 whitespace-nowrap text-[11px] text-white/70 select-none tabular-nums md:text-xs">
            {fmtTime(visibleCurrentTime)} / {fmtTime(clip ? clipEnd - clipStart : duration)}
          </span>

          <div className="ml-auto flex shrink-0 items-center gap-1 md:gap-2">
            {/* oxlint-disable-next-line react/refs -- the context holds ref-reading player callbacks that extensions call from events, not during render */}
            {!compactControls && mediaPlayerExtensionContext ? (
              <>
                <ExtensionSlot
                  slot={MEDIA_PLAYER_ACTIONS_SLOT}
                  context={mediaPlayerExtensionContext}
                  contextResetKey={mediaPlayerExtensionResetKey}
                  createEntryContext={createMediaPlayerEntryContext}
                  wrapperClassName="contents"
                />
              </>
            ) : null}
            <div className="relative md:hidden">
              <button
                ref={mobileOptionsButtonRef}
                onClick={() => setShowMobileOptions((visible) => !visible)}
                className="p-1 hover:text-accent"
                title="Playback options"
                aria-label="Playback options"
                aria-expanded={showMobileOptions}
              >
                <EllipsisVertical className="h-4 w-4" />
              </button>
              {showMobileOptions
                ? createPortal(
                    <div
                      ref={mobileOptionsMenuRef}
                      tabIndex={-1}
                      className="fixed z-[100] min-w-56 overflow-y-auto rounded border border-border bg-surface p-2 text-sm text-primary shadow-xl"
                      style={mobileOptionsStyle}
                      role="dialog"
                      aria-label="Playback options menu"
                    >
                      <div className="mb-2 px-2 text-xs text-secondary">Video quality</div>
                      <div className="mb-2 grid grid-cols-2 gap-1">
                        <button
                          onClick={() => changeQuality("Direct")}
                          className={`rounded px-2 py-1 hover:bg-card ${selectedQuality === "Direct" ? "bg-card text-accent" : ""}`}
                        >
                          Direct
                        </button>
                        {availableQualities.map((quality) => (
                          <button
                            key={quality}
                            onClick={() => changeQuality(quality)}
                            className={`rounded px-2 py-1 hover:bg-card ${selectedQuality === quality ? "bg-card text-accent" : ""}`}
                          >
                            {quality}
                          </button>
                        ))}
                      </div>
                      {audioTrack != null ? (
                        <>
                          <div className="mb-2 px-2 text-xs text-secondary">Audio track</div>
                          <div className="mb-2 max-h-40 overflow-y-auto">
                            {audioTrackNames.map((name, index) => (
                              <button
                                key={index}
                                onClick={() => changeAudioTrack(index)}
                                aria-pressed={index === audioTrack}
                                className={`block w-full rounded px-2 py-1 text-left hover:bg-card ${index === audioTrack ? "bg-card text-accent" : ""}`}
                              >
                                {name}
                              </button>
                            ))}
                          </div>
                        </>
                      ) : null}
                      <div className="mb-2 px-2 text-xs text-secondary">Playback speed</div>
                      <div className="mb-2 grid grid-cols-4 gap-1">
                        {PLAYBACK_RATES.map((playbackRate) => (
                          <button
                            key={playbackRate}
                            onClick={() => changeRate(playbackRate)}
                            className={`rounded px-2 py-1 hover:bg-card ${playbackRate === rate ? "bg-card text-accent" : ""}`}
                          >
                            {playbackRate}x
                          </button>
                        ))}
                      </div>
                      {effectiveShowAbLoop ? (
                        <button
                          onClick={cycleAbLoop}
                          className="flex w-full items-center gap-2 rounded px-2 py-2 hover:bg-card"
                        >
                          <Repeat className="h-4 w-4" />
                          {abLoop.a == null ? "Set loop start" : abLoop.b == null ? "Set loop end" : "Clear A–B loop"}
                        </button>
                      ) : null}
                      <button
                        onClick={() => setLoop(!loop)}
                        className="flex w-full items-center gap-2 rounded px-2 py-2 hover:bg-card"
                      >
                        <Repeat1 className="h-4 w-4" />
                        {loop ? "Disable video loop" : "Loop video"}
                      </button>
                      {pictureInPictureAvailable ? (
                        <button
                          onClick={togglePip}
                          className="flex w-full items-center gap-2 rounded px-2 py-2 hover:bg-card"
                        >
                          <PictureInPicture2 className="h-4 w-4" />
                          Picture-in-Picture
                        </button>
                      ) : null}
                      {subtitles.length > 0 ? (
                        <>
                          <div className="mb-2 px-2 text-xs text-secondary">Subtitles</div>
                          <div className="mb-2 max-h-40 overflow-y-auto">
                            {[undefined, ...subtitles].map((option) => (
                              <button
                                key={option?.key ?? "off"}
                                onClick={() => changeSubtitle(option)}
                                aria-pressed={option?.key === selectedSubtitle?.key}
                                className={`block w-full rounded px-2 py-1 text-left hover:bg-card ${option?.key === selectedSubtitle?.key ? "bg-card text-accent" : ""}`}
                              >
                                {option?.label ?? "Off"}
                              </button>
                            ))}
                          </div>
                        </>
                      ) : null}
                      {hasFaceDetections ? (
                        <button
                          onClick={() => setFaceOverlayEnabled((enabled) => !enabled)}
                          className="flex w-full items-center gap-2 rounded px-2 py-2 hover:bg-card"
                        >
                          {faceOverlayEnabled ? <Eye className="h-4 w-4" /> : <EyeOff className="h-4 w-4" />}
                          X-ray
                        </button>
                      ) : null}
                      {/* oxlint-disable-next-line react/refs -- the context holds ref-reading player callbacks that extensions call from events, not during render */}
                      {compactControls && hasMediaPlayerActions && mediaPlayerExtensionContext ? (
                        <>
                          <div className="my-2 border-t border-border pt-2 px-2 text-xs text-secondary">
                            Extension actions
                          </div>
                          {/* Let an extension handle the action before its menu contribution is unmounted. */}
                          <div onClick={() => setShowMobileOptions(false)}>
                            <ExtensionSlot
                              slot={MEDIA_PLAYER_ACTIONS_SLOT}
                              context={mediaPlayerExtensionContext}
                              contextResetKey={mediaPlayerExtensionResetKey}
                              createEntryContext={createMediaPlayerEntryContext}
                              wrapperClassName="[&_button]:flex [&_button]:w-full [&_button]:items-center [&_button]:gap-2 [&_button]:rounded [&_button]:px-2 [&_button]:py-2 [&_button]:hover:bg-card"
                            />
                          </div>
                        </>
                      ) : null}
                    </div>,
                    document.body,
                  )
                : null}
            </div>
            <div className="relative hidden md:block">
              <button
                aria-haspopup="menu"
                aria-expanded={showSpeed}
                onClick={() => setShowSpeed(!showSpeed)}
                className={`hover:text-accent p-1 text-xs font-medium flex items-center gap-1 ${rate !== 1 ? "text-accent" : ""}`}
              >
                {rate}x
              </button>
              {showSpeed && (
                <PlaybackMenu label="Playback speed" onClose={() => setShowSpeed(false)}>
                  {PLAYBACK_RATES.map((playbackRate) => (
                    <button
                      key={playbackRate}
                      onClick={() => changeRate(playbackRate)}
                      className={`block w-full text-left px-4 py-1 text-sm hover:bg-card ${playbackRate === rate ? "text-accent" : "text-white"}`}
                    >
                      {playbackRate}x
                    </button>
                  ))}
                </PlaybackMenu>
              )}
            </div>

            {effectiveShowAbLoop && (
              <button
                onClick={cycleAbLoop}
                className={`hidden hover:text-accent p-1 text-xs font-medium items-center gap-1 md:flex ${abLoop.a != null ? "text-accent" : ""}`}
                title={
                  abLoop.a == null ? "Set loop start (A)" : abLoop.b == null ? "Set loop end (B)" : "Clear A-B loop"
                }
              >
                <Repeat className="w-4 h-4" />
                {abLoop.a != null && abLoop.b == null && "A"}
                {abLoop.a != null && abLoop.b != null && "A-B"}
              </button>
            )}

            {(availableQualities.length > 0 || selectedQuality !== "Direct") && (
              <div className="relative hidden md:block">
                <button
                  aria-haspopup="menu"
                  aria-expanded={showQuality}
                  onClick={() => setShowQuality(!showQuality)}
                  className={`hover:text-accent p-1 text-xs font-medium ${selectedQuality !== "Direct" ? "text-accent" : ""}`}
                  title="Video quality"
                >
                  {selectedQuality === "Direct" ? "Direct" : selectedQuality}
                </button>
                {showQuality && (
                  <PlaybackMenu label="Video quality" onClose={() => setShowQuality(false)}>
                    <button
                      onClick={() => changeQuality("Direct")}
                      className={`block w-full text-left px-4 py-1 text-sm hover:bg-card ${selectedQuality === "Direct" ? "text-accent" : "text-white"}`}
                    >
                      Direct
                    </button>
                    {availableQualities.map((quality) => (
                      <button
                        key={quality}
                        onClick={() => changeQuality(quality)}
                        className={`block w-full text-left px-4 py-1 text-sm hover:bg-card ${quality === selectedQuality ? "text-accent" : "text-white"}`}
                      >
                        {quality}
                      </button>
                    ))}
                  </PlaybackMenu>
                )}
              </div>
            )}

            {audioTrack != null && (
              <div className="relative hidden md:block">
                <button
                  onClick={() => setShowAudioTracks(!showAudioTracks)}
                  className={`flex p-1 hover:text-accent ${chosenAudioTrack != null ? "text-accent" : ""}`}
                  title={`Audio track: ${audioTrackNames[audioTrack]}`}
                  aria-label="Audio track"
                  aria-haspopup="menu"
                  aria-expanded={showAudioTracks}
                >
                  <AudioLines className="h-4 w-4" />
                </button>
                {showAudioTracks && (
                  <PlaybackMenu label="Audio tracks" onClose={() => setShowAudioTracks(false)}>
                    {audioTrackNames.map((name, index) => (
                      <button
                        key={index}
                        onClick={() => changeAudioTrack(index)}
                        aria-pressed={index === audioTrack}
                        className={`block w-full whitespace-nowrap px-4 py-1 text-left text-sm hover:bg-card ${index === audioTrack ? "text-accent" : "text-white"}`}
                      >
                        {name}
                      </button>
                    ))}
                  </PlaybackMenu>
                )}
              </div>
            )}

            <button
              onClick={() => setLoop(!loop)}
              className={`hidden hover:text-accent p-1 md:inline-flex ${loop ? "text-accent" : ""}`}
              title={loop ? "Disable loop" : "Loop video"}
            >
              <Repeat1 className="w-4 h-4" />
            </button>

            {pictureInPictureAvailable ? (
              <button
                onClick={togglePip}
                className={`hidden hover:text-accent p-1 md:inline-flex ${pip ? "text-accent" : ""}`}
                title="Picture-in-Picture"
              >
                <PictureInPicture2 className="w-4 h-4" />
              </button>
            ) : null}

            {subtitles.length > 0 && (
              <div className="relative hidden md:block">
                <button
                  onClick={() => setShowSubtitleMenu(!showSubtitleMenu)}
                  className={`flex p-1 hover:text-accent ${selectedSubtitle ? "text-accent" : ""}`}
                  title={`Subtitles: ${selectedSubtitle?.label ?? "Off"}`}
                  aria-label="Subtitles"
                  aria-haspopup="menu"
                  aria-expanded={showSubtitleMenu}
                >
                  <Subtitles className="h-4 w-4" />
                </button>
                {showSubtitleMenu && (
                  <PlaybackMenu label="Subtitles" onClose={() => setShowSubtitleMenu(false)}>
                    {[undefined, ...subtitles].map((option) => (
                      <button
                        key={option?.key ?? "off"}
                        onClick={() => changeSubtitle(option)}
                        aria-pressed={option?.key === selectedSubtitle?.key}
                        className={`block w-full whitespace-nowrap px-4 py-1 text-left text-sm hover:bg-card ${option?.key === selectedSubtitle?.key ? "text-accent" : "text-white"}`}
                      >
                        {option?.label ?? "Off"}
                      </button>
                    ))}
                  </PlaybackMenu>
                )}
              </div>
            )}

            {hasFaceDetections ? (
              <button
                onClick={() => setFaceOverlayEnabled((previous) => !previous)}
                className={`hidden hover:text-accent p-1 md:inline-flex ${faceOverlayEnabled ? "text-accent" : ""}`}
                title="X-ray"
                aria-label="X-ray"
                aria-pressed={faceOverlayEnabled}
              >
                {faceOverlayEnabled ? <Eye className="w-4 h-4" /> : <EyeOff className="w-4 h-4" />}
              </button>
            ) : null}

            {extensionSurface === "detail" && vrAvailable ? (
              <EnterVrButton
                videoRef={videoRef}
                vr={vr ?? FLAT_VR}
                title={vrTitle}
                timeline={vrTimeline}
                smoothSource={
                  !activeEngine && isDirectSource && !compatibilityLookupPending ? effectiveStreamUrl : null
                }
                about={{ videoId, fileId }}
                controls={{
                  ...vrControls,
                  speed: {
                    rate,
                    next: () => changeRate(PLAYBACK_RATES.find((faster) => faster > rate) ?? PLAYBACK_RATES[0]),
                  },
                }}
                transport={{
                  currentTime: () => toAbsoluteTime(videoRef.current?.currentTime ?? 0),
                  duration: () => duration,
                  seek: (seconds) => seekToAbsoluteTime(seconds, false),
                  isSeeking: () => videoRef.current?.seeking ?? false,
                }}
              />
            ) : null}

            <button
              onClick={toggleFullscreen}
              className="shrink-0 hover:text-accent p-1"
              title={fullscreen ? "Exit fullscreen" : "Enter fullscreen"}
              aria-label={fullscreen ? "Exit fullscreen" : "Enter fullscreen"}
            >
              {fullscreen ? <Minimize className="w-4 h-4" /> : <Maximize className="w-4 h-4" />}
            </button>
          </div>
        </div>
      </div>

      {mediaRecoveryPhase === "exhausted" ? (
        <div
          role="alert"
          className="absolute inset-0 z-[5] flex items-center justify-center bg-black/65 px-4 text-center"
        >
          <div>
            <p className="font-medium text-white">Playback could not reconnect.</p>
            <button
              type="button"
              onClick={retryMediaRecovery}
              className="mt-3 rounded-md border border-white/50 px-3 py-1.5 text-sm font-semibold text-white hover:bg-white/10"
            >
              Retry playback
            </button>
          </div>
        </div>
      ) : null}

      {isBuffering && mediaRecoveryPhase !== "exhausted" && (
        <div className="absolute inset-0 flex items-center justify-center pointer-events-none z-[3]">
          <div className="h-12 w-12 rounded-full border-4 border-white/30 border-t-white animate-spin" />
        </div>
      )}

      {!playing && !isBuffering && !interactionSnapshot.hideNativeControls && (
        <div
          data-testid="video-player-paused-affordance"
          className="absolute inset-0 flex items-center justify-center pointer-events-none"
        >
          <div className="bg-black/40 rounded-full p-4">
            <Play className="w-12 h-12 text-white" />
          </div>
        </div>
      )}
    </div>
  );
}

function getPayloadValue(payload: unknown, key: string): unknown {
  if (!payload || typeof payload !== "object" || Array.isArray(payload)) {
    return undefined;
  }

  return (payload as Record<string, unknown>)[key];
}

function getPayloadString(payload: unknown, key: string): string | undefined {
  const value = getPayloadValue(payload, key);
  return typeof value === "string" && value.trim() ? value.trim() : undefined;
}

function getPayloadJsonValue(payload: unknown, key: string): unknown {
  const value = getPayloadValue(payload, key);
  if (typeof value !== "string") {
    return value;
  }

  try {
    return JSON.parse(value);
  } catch {
    return undefined;
  }
}

function readFiniteNumber(value: unknown): number | undefined {
  if (typeof value === "number" && Number.isFinite(value)) {
    return value;
  }

  if (typeof value === "string" && value.trim()) {
    const parsed = Number(value);
    return Number.isFinite(parsed) ? parsed : undefined;
  }

  return undefined;
}

function readNumberArray(value: unknown): number[] {
  if (!Array.isArray(value)) {
    return [];
  }

  return value.map(readFiniteNumber).filter((item): item is number => item != null);
}

function getSegmentKeyframeItems(segment: Segment): unknown[] {
  const keyframes = getPayloadJsonValue(segment.payload, "keyframes");
  return Array.isArray(keyframes) ? keyframes : [];
}

function hasSegmentFaceKeyframes(segment: Segment) {
  if (!isFaceTimelineSegment(segment)) {
    return false;
  }

  return (
    getSegmentKeyframeItems(segment).length > 0 ||
    readNumberArray(getPayloadJsonValue(segment.payload, "bestBbox")).length >= 4
  );
}

function getSegmentFaceKeyframes(segment: Segment): Detection[] {
  const keyframes = getSegmentKeyframeItems(segment);
  const detections = keyframes
    .map((keyframe, index) => createSegmentKeyframeDetection(segment, keyframe, index))
    .filter((detection): detection is Detection => detection != null);

  if (detections.length > 0) {
    return detections;
  }

  const bestBbox = readNumberArray(getPayloadJsonValue(segment.payload, "bestBbox"));
  if (bestBbox.length < 4) {
    return [];
  }

  return [
    createSegmentFaceDetection(
      segment,
      0,
      readFiniteNumber(getPayloadValue(segment.payload, "bestTimeSec")) ?? segment.startSec,
      bestBbox,
      readFiniteNumber(getPayloadValue(segment.payload, "bestScore")) ?? segment.confidence ?? 1,
    ),
  ];
}

function createSegmentKeyframeDetection(segment: Segment, keyframe: unknown, index: number): Detection | null {
  if (!keyframe || typeof keyframe !== "object" || Array.isArray(keyframe)) {
    return null;
  }

  const record = keyframe as Record<string, unknown>;
  const bbox = readNumberArray(record.bbox);
  if (bbox.length < 4) {
    return null;
  }

  return createSegmentFaceDetection(
    segment,
    index,
    readFiniteNumber(record.t) ?? readFiniteNumber(record.timeSec) ?? readFiniteNumber(record.time) ?? segment.startSec,
    bbox,
    readFiniteNumber(record.score) ?? segment.confidence ?? 1,
  );
}

function createSegmentFaceDetection(
  segment: Segment,
  index: number,
  observedAtSec: number,
  bbox: number[],
  score: number,
): Detection {
  const x = bbox[0];
  const y = bbox[1];
  const width = bbox[2] > x ? bbox[2] - x : bbox[2];
  const height = bbox[3] > y ? bbox[3] - y : bbox[3];
  const trackKey = getSegmentTrackKey(segment) ?? `segment:${segment.id}`;

  return {
    id: -(segment.id * 1000 + index + 1),
    hostType: "video",
    hostId: segment.hostId,
    observedAtSec,
    frameWidth: 1,
    frameHeight: 1,
    class: "face",
    score,
    x,
    y,
    w: Math.max(width, 0),
    h: Math.max(height, 0),
    extra: segment.payload,
    refKind: "face",
    refId: segment.refId,
    groupKey: trackKey,
    sourceKey: segment.sourceKey,
    sourceRunId: segment.sourceRunId,
    createdAt: segment.createdAt,
    updatedAt: segment.updatedAt,
  };
}

function isFaceTimelineSegment(segment: Segment) {
  return (
    (segment.kind ?? "").toLowerCase() === "face" ||
    getPayloadString(segment.payload, "refKind")?.toLowerCase() === "face"
  );
}

function getSegmentTrackKey(segment: Segment) {
  return getPayloadString(segment.payload, "trackKey") || undefined;
}

function isTimeWithinSegment(currentTime: number, segment: Segment, toleranceSec: number) {
  const start = segment.startSec;
  const end = Math.max(segment.endSec ?? segment.startSec, segment.startSec + 0.4);
  return currentTime >= start - toleranceSec && currentTime <= end + toleranceSec;
}

function isDetectionWithinSegment(detection: Detection, segment: Segment, toleranceSec: number) {
  if (detection.observedAtSec == null) {
    return false;
  }

  const start = segment.startSec;
  const end = Math.max(segment.endSec ?? segment.startSec, segment.startSec + 0.4);
  return detection.observedAtSec >= start - toleranceSec && detection.observedAtSec <= end + toleranceSec;
}

function getFaceDetectionGroupKey(detection: Detection) {
  return detection.groupKey ?? (detection.refId != null ? `face:${detection.refId}` : `detection:${detection.id}`);
}

function groupFaceDetections(detections: Detection[]) {
  const groups = new Map<string, Detection[]>();
  for (const detection of detections) {
    const key = getFaceDetectionGroupKey(detection);
    const group = groups.get(key) ?? [];
    group.push(detection);
    groups.set(key, group);
  }

  return groups;
}

function getFaceOverlayKey(detection: Detection, trackKey?: string) {
  if (detection.refId != null) {
    return `face:${detection.refId}`;
  }

  return `face-track:${trackKey ?? detection.groupKey ?? detection.id}`;
}

function chooseCurrentFaceOverlay(
  existing: DetectionOverlay,
  candidate: DetectionOverlay,
  currentTime: number,
): DetectionOverlay {
  const existingDelta = Math.abs((existing.observedAtSec ?? currentTime) - currentTime);
  const candidateDelta = Math.abs((candidate.observedAtSec ?? currentTime) - currentTime);
  if (candidateDelta < existingDelta - 0.001) {
    return candidate;
  }

  if (Math.abs(candidateDelta - existingDelta) <= 0.001 && candidate.score > existing.score) {
    return candidate;
  }

  return existing;
}

function interpolateDetection(detections: Detection[], currentTime: number): Detection {
  const timed = detections
    .filter((detection) => detection.observedAtSec != null)
    .sort((left, right) => (left.observedAtSec ?? 0) - (right.observedAtSec ?? 0));

  if (timed.length === 0) {
    return detections[0];
  }

  if (timed.length === 1 || currentTime <= timed[0].observedAtSec!) {
    return timed[0];
  }

  const last = timed[timed.length - 1];
  if (currentTime >= last.observedAtSec!) {
    return last;
  }

  for (let index = 1; index < timed.length; index += 1) {
    const previous = timed[index - 1];
    const next = timed[index];
    const previousTime = previous.observedAtSec ?? currentTime;
    const nextTime = next.observedAtSec ?? previousTime;
    if (currentTime > nextTime) {
      continue;
    }

    const span = Math.max(nextTime - previousTime, 0.001);
    const ratio = Math.min(1, Math.max(0, (currentTime - previousTime) / span));
    const lerp = (left: number, right: number) => left + (right - left) * ratio;
    return {
      ...previous,
      observedAtSec: currentTime,
      score: Math.max(previous.score, next.score),
      x: lerp(previous.x, next.x),
      y: lerp(previous.y, next.y),
      w: lerp(previous.w, next.w),
      h: lerp(previous.h, next.h),
    };
  }

  return last;
}

function PlaybackMenu({ label, onClose, children }: { label: string; onClose: () => void; children: React.ReactNode }) {
  const panelRef = useRef<HTMLDivElement>(null);
  useOverlayFocus(true, panelRef, onClose, "menu");
  return (
    <div
      ref={panelRef}
      role="menu"
      aria-label={label}
      tabIndex={-1}
      onBlur={(event) => {
        if (
          !event.currentTarget.contains(event.relatedTarget) &&
          event.relatedTarget !== event.currentTarget.previousElementSibling
        )
          onClose();
      }}
      className="absolute bottom-full right-0 z-10 mb-2 max-h-60 max-w-xs overflow-y-auto rounded border border-border bg-surface py-1 shadow-lg"
    >
      {children}
    </div>
  );
}
