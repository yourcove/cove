import { Maximize2 } from "lucide-react";
import { useCallback, useEffect, useRef, useState, type MouseEvent, type ReactNode } from "react";
import { entityImages, videos } from "../api/client";
import type { Video } from "../api/types";
import { EntityMedia, type EntityMediaFit, type EntityMediaSurface } from "./EntityMedia";
import { formatDuration } from "./shared";
import { isPlainPrimaryClick } from "./cardNavigation";
import { findSpriteIndex, spriteCaptureTime, useVideoSpritesLoad } from "../hooks/useVideoSprites";
import { VideoCoverImage } from "./VideoCoverImage";
import { LoadedImage } from "./LoadedImage";

function NativeVideoPreview({
  coverUrl,
  coverAlt,
  previewUrl,
  onError,
  fit,
}: {
  coverUrl: string;
  coverAlt: string;
  previewUrl: string;
  onError?: () => void;
  fit: EntityMediaFit;
}) {
  const videoRef = useRef<HTMLVideoElement>(null);

  useEffect(() => {
    const video = videoRef.current;
    if (!video) return;

    const observer = new IntersectionObserver((entries) => {
      entries.forEach((entry) => {
        if (entry.intersectionRatio > 0) video.play().catch(() => {});
        else video.pause();
      });
    });
    observer.observe(video);
    return () => observer.disconnect();
  }, []);

  return (
    <>
      <VideoCoverImage
        src={coverUrl}
        alt={coverAlt}
        className="video-card-preview-image h-full w-full"
        fallbackClassName="video-card-cover-fallback"
        style={{ objectFit: fit }}
        loading="lazy"
      />
      <video
        ref={videoRef}
        disableRemotePlayback
        playsInline
        muted
        loop
        preload="none"
        src={previewUrl}
        onError={onError}
        className="video-card-preview-video"
        style={{ objectFit: fit }}
      />
    </>
  );
}

function OriginalPreview({
  id,
  start,
  duration,
  bottom,
  alignRight,
}: {
  id: number;
  start: number;
  duration: number;
  bottom: number;
  alignRight: boolean;
}) {
  const ref = useRef<HTMLVideoElement>(null);
  const [time, setTime] = useState(start);
  const [failed, setFailed] = useState(false);
  useEffect(() => {
    const player = ref.current!;
    player.src = videos.streamUrl(id);
    return () => {
      player.pause();
      player.removeAttribute("src");
      player.load();
    };
  }, [id]);
  return (
    <div
      className="original-video-preview absolute top-full z-40 aspect-video min-w-full w-[min(22rem,65vw)] overflow-hidden rounded bg-black shadow-xl"
      style={{ [alignRight ? "right" : "left"]: 0, transform: `translateY(max(-100%, ${8 - bottom}px))` }}
    >
      <video
        ref={ref}
        muted
        playsInline
        autoPlay
        disableRemotePlayback
        className="h-full w-full cursor-ew-resize object-contain"
        onError={() => setFailed(true)}
        onLoadedMetadata={(event) => {
          event.currentTarget.currentTime = time;
        }}
        onTimeUpdate={(event) => {
          const player = event.currentTarget;
          if (duration > 0 && player.currentTime >= start + duration) player.currentTime = start;
          setTime(player.currentTime);
        }}
        onEnded={(event) => {
          event.currentTarget.currentTime = start;
          void event.currentTarget.play().catch(() => {});
        }}
        onMouseMove={(event) => {
          const player = event.currentTarget;
          const { left, width } = player.getBoundingClientRect();
          const length = duration || player.duration - start;
          if (!width || !Number.isFinite(length) || length <= 0) return;
          const target = start + Math.min(1, Math.max(0, (event.clientX - left) / width)) * length;
          player.currentTime = target;
          setTime(target);
        }}
      />
      <span className="pointer-events-none absolute bottom-1 left-1 rounded bg-black/75 px-1 text-xs text-white">
        {failed ? "Preview unavailable" : formatDuration(time)}
      </span>
      {duration > 0 && (
        <div className="pointer-events-none absolute inset-x-0 bottom-0 h-1 bg-white/30">
          <div className="h-full bg-accent" style={{ width: ((time - start) / duration) * 100 + "%" }} />
        </div>
      )}
    </div>
  );
}

export function VideoPreviewThumbnail({
  video,
  fit,
  surface = "card",
  coverWidth = 1280,
  originalPreview = false,
  streamFallback = false,
  enableScrubbing = true,
  onScrubClick,
  className = "",
  children,
}: {
  video: Video;
  fit: EntityMediaFit;
  surface?: EntityMediaSurface;
  coverWidth?: number;
  originalPreview?: boolean;
  streamFallback?: boolean;
  enableScrubbing?: boolean;
  /** Called with the media time under the pointer when the scrub bar is clicked. */
  onScrubClick?: (seconds: number) => void;
  className?: string;
  children?: ReactNode;
}) {
  const [failedPreview, setFailedPreview] = useState<number | null>(null);
  const thumbnail = useRef<HTMLDivElement>(null);
  const [anchor, setAnchor] = useState<DOMRect | null>(null);
  const [override, setOverride] = useState<"shift" | "button" | null>(null);
  const [dismissed, setDismissed] = useState(false);
  const canHover = window.matchMedia?.("(hover: hover) and (pointer: fine)").matches !== false;
  const enabled = canHover && (streamFallback || originalPreview);
  const streaming =
    enabled && anchor != null && !dismissed && (override != null || (streamFallback && failedPreview === video.id));

  useEffect(() => {
    const element = thumbnail.current;
    if (!enabled || !element) return;
    // The grid's navigation link covers the thumbnail and is its sibling.
    const root = element.closest<HTMLElement>(".video-card") ?? element;
    function enter(event: globalThis.MouseEvent) {
      setAnchor(thumbnail.current!.getBoundingClientRect());
      if (event.shiftKey) setOverride("shift");
    }
    function leave() {
      setDismissed(false);
      setAnchor(null);
      setOverride(null);
    }
    root.addEventListener("mouseenter", enter);
    root.addEventListener("mouseleave", leave);
    return () => {
      root.removeEventListener("mouseenter", enter);
      root.removeEventListener("mouseleave", leave);
      leave();
    };
  }, [enabled, video.id]);

  useEffect(() => {
    if (!anchor) return;
    function key(event: KeyboardEvent) {
      if (event.key === "Shift" && event.type === "keydown" && !event.repeat) setDismissed(false);
      if (event.key === "Shift")
        setOverride((previous) => (previous === "button" ? previous : event.type === "keydown" ? "shift" : null));
      if (event.key === "Escape") {
        setDismissed(true);
        setOverride(null);
      }
    }
    function reset() {
      setDismissed(false);
      setOverride(null);
      setAnchor(null);
    }
    window.addEventListener("keydown", key);
    window.addEventListener("keyup", key);
    window.addEventListener("blur", reset);
    return () => {
      window.removeEventListener("keydown", key);
      window.removeEventListener("keyup", key);
      window.removeEventListener("blur", reset);
    };
  }, [anchor]);
  const file = video.files.find((candidate) => candidate.id === video.primaryFileId);
  const clipDuration =
    typeof video.clipStartSec === "number" && typeof video.clipEndSec === "number"
      ? Math.max(0, video.clipEndSec - video.clipStartSec)
      : undefined;
  const duration = clipDuration ?? file?.duration ?? 0;
  const coverUrl = entityImages.videoCoverUrl(video.id, video.updatedAt, coverWidth);
  const previewUrl = videos.previewUrl(video.id);
  const coverAlt = video.imagePath ? video.title || "" : "";
  // The pointer's media time; the time shown and opened is derived from it during render.
  const [hoveredSeconds, setHoveredSeconds] = useState<number | null>(null);
  // Load the sprite list on a card's first hover only, so a grid does not fetch one per card.
  const [spritesRequestedFor, setSpritesRequestedFor] = useState<number | null>(null);
  const { status: spritesStatus, sprites } = useVideoSpritesLoad(spritesRequestedFor === video.id ? video.id : null);
  // Touch screens have no hover to scrub with, and iOS Safari turns a tap on a hover-reactive strip into a
  // hover that never clicks. Without a precise hover pointer the strip is left out and taps open the card.
  // Scrub frames are cut from the sprite sheet, so a video without one has no frames to show and loses the strip.
  const canScrub = !streaming && enableScrubbing && duration > 0 && spritesStatus !== "missing" && canHover;
  // A strip removed under the pointer never sees it leave, so forget the hover rather than bring it back later.
  if (!canScrub && hoveredSeconds != null) setHoveredSeconds(null);
  // A sprite list whose sheet image is gone still has no frames to show; stop asking once one fails to load.
  const [framesFailedFor, setFramesFailedFor] = useState<number | null>(null);
  const clipStart = video.clipStartSec ?? 0;

  // The frame shown while scrubbing is the sprite tile covering the hovered time, so open the video at the moment
  // that tile was captured. Keep the time inside a clip and short of its end so playback does not stop at once.
  // Some Stash sprite lists have cue times that do not match the video; their tiles do not cover the hovered time,
  // so fall back to it. Without sprites, round down so the far right edge stays inside the video.
  const shownSecondsFor = (hovered: number) => {
    if (sprites) {
      const entry = sprites.entries[findSpriteIndex(sprites.entries, hovered)];
      const tileLength = entry.end - entry.start;
      if (tileLength > 0 && hovered < entry.end + tileLength) {
        const captured = spriteCaptureTime(sprites, entry);
        return Math.min(Math.max(clipStart, captured), Math.max(clipStart, clipStart + duration - 1));
      }
    }
    return Math.floor(hovered);
  };

  const scrubSeconds = hoveredSeconds != null ? shownSecondsFor(hoveredSeconds) : null;
  const scrubPercent =
    duration > 0 && scrubSeconds != null
      ? Math.min(100, Math.max(0, ((scrubSeconds - clipStart) / duration) * 100))
      : 0;
  const scrubTimestamp = scrubSeconds != null ? formatDuration(scrubSeconds) : null;
  const scrubTimestampPercent = scrubSeconds != null ? Math.min(88, Math.max(12, scrubPercent)) : 0;
  // Wait for the sprite list before showing a frame, so a video found to have none never shows a broken image. If
  // the list could not be fetched, try the frames anyway; one that fails to load stops them.
  const scrubImageUrl =
    (sprites || spritesStatus === "failed") && scrubSeconds != null && framesFailedFor !== video.id
      ? videos.screenshotUrl(video.id, video.updatedAt, scrubSeconds)
      : null;

  const hoveredSecondsAt = useCallback(
    (event: MouseEvent<HTMLDivElement>) => {
      const rect = event.currentTarget.getBoundingClientRect();
      const percent = Math.min(1, Math.max(0, (event.clientX - rect.left) / Math.max(1, rect.width)));
      return clipStart + percent * duration;
    },
    [clipStart, duration],
  );

  const updateScrubPreview = useCallback(
    (event: MouseEvent<HTMLDivElement>) => {
      if (duration <= 0) return;
      setHoveredSeconds(hoveredSecondsAt(event));
    },
    [duration, hoveredSecondsAt],
  );

  return (
    <div
      ref={thumbnail}
      className={`video-card-preview card-media relative aspect-video ${streaming ? "!overflow-visible" : "overflow-hidden"} bg-black ${className}`.trim()}
    >
      <EntityMedia
        entityType="video"
        entityId={video.id}
        surface={surface}
        imageUrl={coverUrl}
        alt={coverAlt}
        fit={fit}
        loading="lazy"
        className="video-card-preview-image h-full w-full"
        renderDefault={() => (
          <NativeVideoPreview
            onError={streamFallback ? () => setFailedPreview(video.id) : undefined}
            coverUrl={coverUrl}
            coverAlt={coverAlt}
            previewUrl={previewUrl}
            fit={fit}
          />
        )}
      />
      {enabled && (
        <button
          type="button"
          title="Preview original video (Shift + Hover)"
          aria-label="Preview original video"
          aria-expanded={streaming}
          onBlur={() => {
            if (!thumbnail.current?.matches(":hover")) {
              setDismissed(false);
              setAnchor(null);
              setOverride(null);
            }
          }}
          className={`absolute z-10 rounded bg-black/70 p-1 text-white hover:bg-black/90 focus-visible:opacity-100 ${surface === "card" ? "bottom-1 left-8" : "top-1 left-1"} ${anchor ? "" : "opacity-0"}`}
          onClick={(event) => {
            event.stopPropagation();
            event.preventDefault();
            setAnchor(thumbnail.current!.getBoundingClientRect());
            setDismissed(false);
            setOverride("button");
          }}
        >
          <Maximize2 size={15} />
        </button>
      )}
      {streaming && (
        <OriginalPreview
          key={video.id}
          id={video.id}
          start={clipStart}
          duration={duration}
          bottom={anchor.bottom}
          alignRight={anchor.left > window.innerWidth / 2}
        />
      )}
      {scrubImageUrl ? (
        <LoadedImage
          src={scrubImageUrl}
          alt=""
          className="absolute inset-0 z-[7] h-full w-full"
          style={{ objectFit: fit }}
          draggable={false}
          onError={() => setFramesFailedFor(video.id)}
        />
      ) : null}
      {children}
      {canScrub ? (
        <div
          className="absolute inset-x-0 bottom-0 z-[9] h-10 cursor-ew-resize"
          onMouseEnter={(event) => {
            setSpritesRequestedFor(video.id);
            updateScrubPreview(event);
          }}
          onMouseMove={updateScrubPreview}
          onMouseLeave={() => setHoveredSeconds(null)}
          onClick={(event) => {
            // Keep an enclosing link or card from also handling the click.
            event.preventDefault();
            event.stopPropagation();
            // Modifier clicks would replace the list in this tab instead of opening a new one, so ignore them.
            if (isPlainPrimaryClick(event)) onScrubClick?.(shownSecondsFor(hoveredSecondsAt(event)));
          }}
          aria-hidden="true"
        >
          {scrubTimestamp ? (
            <div
              className="pointer-events-none absolute bottom-4 -translate-x-1/2 whitespace-nowrap rounded bg-black/80 px-1.5 py-0.5 text-[10px] font-medium text-white shadow"
              style={{ left: `${scrubTimestampPercent}%` }}
            >
              {scrubTimestamp}
            </div>
          ) : null}
          <div
            className={`absolute inset-x-1 bottom-1 h-1 rounded-full bg-black/55 transition-opacity ${scrubSeconds != null ? "opacity-100" : "opacity-0"}`}
          >
            <div className="h-full rounded-full bg-accent" style={{ width: `${scrubPercent}%` }} />
          </div>
        </div>
      ) : null}
    </div>
  );
}
