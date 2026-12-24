/**
 * Immersive (WebXR) playback of a VR video element.
 *
 * Two paths:
 * - **WebGL** (the default, everywhere): the frame is uploaded as a texture every frame and a full-screen
 *   shader reprojects it per eye, into a projection layer where the browser has the Layers module (Quest
 *   Browser) and a plain `XRWebGLLayer` otherwise. Handles every layout, draws a timeline in the room while
 *   seeking or paused, zooms and recentres, the same whether playback started on the video's page or in a
 *   gallery that lent its renderer.
 * - **Media layer** (only on request, with {@link InSessionVideoOptions.preferMediaLayer}): the video
 *   element is bound to an equirect layer that the compositor samples directly. No per-frame texture
 *   upload, so 8K plays as well as in a native player, but equirectangular only and with no zoom,
 *   recentre or timeline.
 *
 * Controls are controller-only: the trigger toggles play, stick left/right seeks, stick up/down zooms,
 * and B/Y or clicking the stick leaves the video (ending the session, or handing back to whoever opened
 * it). A/X opens and closes the panel, see {@link PlaybackPanel}. While the panel shows, the controllers
 * are pointers, and the trigger or A/X works its buttons and drags along its timeline.
 */
import { DepthTrack } from "./depthTrack";
import { SmoothPlayback } from "./smoothPlayback";
import type { SmoothPlayer } from "./smoothPlayer";
import {
  DEPTH_LEVELS,
  PANEL_HEIGHT,
  PANEL_WIDTH,
  PlaybackPanel,
  PlaybackSettings,
  SHARPNESS_LEVELS,
  type PanelButton,
  type TimelineDetails,
  type ViewerControls,
} from "./playbackPanel";
import { SUBTITLE_HEIGHT, SUBTITLE_WIDTH, Subtitles } from "./subtitles";
import { CAMERA_HALF_SPACING, createCentreSampler, NO_ALIGNMENT, solveNearness, StereoFocus } from "./stereoFocus";

export { formatTime } from "./playbackPanel";
export type { TimelineDetails, TimelineMark, TimelinePreviews, ViewerControls } from "./playbackPanel";

/**
 * How a video's frame maps around the viewer. "flat" is a video on a virtual screen: an ordinary one,
 * or with a stereo mode a 3D film, each eye seeing its own half of the frame.
 */
export type VrProjection = "equirectangular" | "fisheye" | "mkx200" | "flat";
export type VrStereoMode = "mono" | "sideBySide" | "topBottom";

/** Mirrors `VrDescriptorDto` on the server. */
export interface VrDescriptor {
  projection: VrProjection;
  /** Horizontal coverage in degrees: 180 or 360 for equirectangular, the lens angle for fisheye. */
  fieldOfView: number;
  stereoMode: VrStereoMode;
  /** True when the layout was detected from the file rather than set explicitly. */
  inferred?: boolean;
}

/** An ordinary, non-VR video: shown on a virtual screen in front of the viewer. */
export const FLAT_VR: VrDescriptor = { projection: "flat", fieldOfView: 0, stereoMode: "mono" };

/** Short human label for a layout, e.g. "180° SBS", "Fisheye 190° SBS", "MKX200 TB", "3D SBS", "2D". */
export function formatVrLayout(vr: VrDescriptor | null | undefined): string {
  if (!vr) return "VR";
  if (vr.projection === "flat")
    return vr.stereoMode === "sideBySide" ? "3D SBS" : vr.stereoMode === "topBottom" ? "3D TB" : "2D";
  const projection =
    vr.projection === "equirectangular"
      ? `${vr.fieldOfView}°`
      : vr.projection === "mkx200"
        ? `MKX${vr.fieldOfView}`
        : `Fisheye ${vr.fieldOfView}°`;
  const stereo = vr.stereoMode === "sideBySide" ? "SBS" : vr.stereoMode === "topBottom" ? "TB" : "Mono";
  return `${projection} ${stereo}`;
}

/**
 * How the headset reads and moves the playhead. The 2D player supplies one when the video is streamed
 * as a transcode, where the element's own time and duration only cover the segment being streamed.
 */
export interface PlaybackTransport {
  /** Position in the video, in seconds. */
  currentTime(): number;
  /** Length of the video, in seconds. */
  duration(): number;
  /** Moves to a position in the video, in seconds. */
  seek(seconds: number): void;
  /** Whether the last seek is still being carried out. Defaults to the element's `seeking`. */
  isSeeking?(): boolean;
}

export interface InSessionVideoOptions {
  /**
   * Called when the viewer presses B/Y (or the menu button) to leave the video. The playback has already
   * been stopped and the session's previous layers restored by then.
   */
  onExit?: () => void;
  /** Playhead access that understands the stream; defaults to the element's own time. */
  transport?: PlaybackTransport;
  /** The element to draw, re-read every frame, for players that swap their element mid-playback. */
  element?: () => HTMLVideoElement | null;
  /**
   * Draw inside the session owner's own frame loop, context and layer instead of taking the session
   * over. A gallery hands this along with its session so its renderer stays in charge and its loop
   * keeps running; see {@link SessionPresenter}.
   */
  presenter?: SessionPresenter;
  /** Seconds skipped per thumbstick flick. Defaults to 10. */
  seekStepSeconds?: number;
  /**
   * Hand an equirectangular video to the compositor as a media layer where the browser supports one,
   * for the smoothest 8K, at the cost of zoom, recentre and the timeline. Ignored with a presenter.
   */
  preferMediaLayer?: boolean;
  /**
   * The address of the file the element plays, or null while it plays a stream made for it. With this the
   * file is decoded ahead of time, which keeps 8K smooth; the element then answers for that playback.
   */
  smoothSource?: () => string | null;
  /**
   * Addresses that may have a depth track for the file being played, asked in turn; one that has none answers
   * 404. With a track, a flat video ("flat" and "mono") is shown in 3D. The track is a video with the file's own
   * timestamps, covering the same picture, in greys: white is nearest.
   */
  depthTracks?: () => readonly string[];
  /** @deprecated WebGL is the default now; kept so extensions that pass it keep compiling. */
  preferWebGl?: boolean;
  /** Shown on the in-headset panel. */
  title?: string;
  /** Marks and previews for the in-headset timeline, read again on every redraw. */
  timeline?: () => TimelineDetails;
  /** What the panel offers to do to the video, read again on every redraw. */
  controls?: () => ViewerControls;
}

export interface ImmersiveVideoOptions extends Omit<InSessionVideoOptions, "onExit"> {
  /** Called once the session has ended, whichever side ended it. */
  onEnd?: () => void;
  /**
   * Called when the viewer presses back. Return true to keep the session alive and take it over (say,
   * to show a list in it); otherwise the session ends.
   */
  onBack?: (session: object) => boolean;
}

export interface InSessionVideoPlayback {
  /** Which renderer the playback ended up with. */
  readonly mode: "media-layer" | "webgl";
  /** Stops drawing the video and restores the layers the session had before. Does not pause the element. */
  stop(): void;
}

export interface ImmersiveVideoSession {
  /** Which renderer the session ended up with. */
  readonly mode: "media-layer" | "webgl";
  /** Ends the session. Resolves once the runtime has shut it down. */
  end(): Promise<void>;
}

export type ImmersiveSupport =
  | { supported: true }
  | { supported: false; reason: "no-webxr" | "insecure-context" | "no-immersive-vr" };

// ---- Minimal WebXR typings (lib.dom does not ship them) -------------------------------------------------

interface XRSystemLike {
  isSessionSupported(mode: string): Promise<boolean>;
  requestSession(
    mode: string,
    init?: { requiredFeatures?: string[]; optionalFeatures?: string[] },
  ): Promise<XRSessionLike>;
}
export interface XRGamepadLike {
  buttons: ReadonlyArray<{ pressed: boolean }>;
  axes: ReadonlyArray<number>;
}
export interface XRInputSourceLike {
  handedness: string;
  profiles?: ReadonlyArray<string>;
  gamepad?: XRGamepadLike | null;
  /** Where the controller points. */
  targetRaySpace?: object;
}
interface XRViewLike {
  eye: "left" | "right" | "none";
  projectionMatrix: Float32Array;
  transform: { inverse: { matrix: Float32Array } };
}
interface XRViewerPoseLike {
  views: ReadonlyArray<XRViewLike>;
}
interface XRFrameLike {
  getViewerPose(space: unknown): XRViewerPoseLike | null;
  getPose(target: object, space: unknown): { transform: { matrix: Float32Array } } | null;
}
interface XRWebGlLayerLike {
  framebuffer: WebGLFramebuffer | null;
  getViewport(view: XRViewLike): { x: number; y: number; width: number; height: number } | null;
}
export interface XRSessionLike extends EventTarget {
  enabledFeatures?: ReadonlyArray<string>;
  inputSources: Iterable<XRInputSourceLike>;
  renderState: { baseLayer?: XRWebGlLayerLike | null };
  requestReferenceSpace(type: string): Promise<unknown>;
  updateRenderState(state: Record<string, unknown>): void;
  requestAnimationFrame(callback: (time: number, frame: XRFrameLike) => void): number;
  end(): Promise<void>;
}
type XRMediaBindingCtor = new (session: XRSessionLike) => {
  createEquirectLayer(video: HTMLVideoElement, init: Record<string, unknown>): unknown;
};
type XRWebGlLayerCtor = new (session: XRSessionLike, gl: WebGL2RenderingContext) => XRWebGlLayerLike;
/** A layer from the WebXR Layers module: drawn through a binding's per-view sub-images, not a framebuffer. */
interface XRViewSubImageLike {
  colorTexture: WebGLTexture;
  viewport: { x: number; y: number; width: number; height: number };
}
interface XRWebGlBindingLike {
  getViewSubImage(layer: object, view: XRViewLike): XRViewSubImageLike;
  createProjectionLayer?(init: Record<string, unknown>): object;
}
type XRWebGlBindingCtor = new (session: XRSessionLike, gl: WebGL2RenderingContext) => XRWebGlBindingLike;

function isWebGlLayer(layer: object): layer is XRWebGlLayerLike {
  return typeof (layer as XRWebGlLayerLike).getViewport === "function";
}

function xrSystem(): XRSystemLike | undefined {
  return (navigator as Navigator & { xr?: XRSystemLike }).xr;
}

function xrGlobal<T>(name: string): T | undefined {
  return (globalThis as Record<string, unknown>)[name] as T | undefined;
}

// ---- Support detection ---------------------------------------------------------------------------------

/** Whether this browser can start an immersive VR session, and why not when it cannot. */
export async function getImmersiveVrSupport(): Promise<ImmersiveSupport> {
  const xr = xrSystem();
  if (!xr) {
    // Browsers hide navigator.xr entirely outside a secure context, which is the usual reason on a LAN.
    return { supported: false, reason: window.isSecureContext ? "no-webxr" : "insecure-context" };
  }
  try {
    return (await xr.isSessionSupported("immersive-vr"))
      ? { supported: true }
      : { supported: false, reason: "no-immersive-vr" };
  } catch {
    return { supported: false, reason: "no-immersive-vr" };
  }
}

/**
 * The support answer when it needs no asking: a browser with no `navigator.xr` cannot start a session.
 * Lets the buttons render their final state at once instead of after a query settles.
 */
export function immersiveVrSupportIfKnown(): ImmersiveSupport | undefined {
  if (xrSystem()) return undefined;
  return { supported: false, reason: window.isSecureContext ? "no-webxr" : "insecure-context" };
}

export async function isImmersiveVrSupported(): Promise<boolean> {
  return (await getImmersiveVrSupport()).supported;
}

/** Equirect media layers can only show equirectangular video; everything else needs the WebGL path. */
export function canUseMediaLayer(vr: VrDescriptor): boolean {
  return vr.projection === "equirectangular";
}

/** Horizontal half-angle of the virtual screen a flat video is shown on, at zoom 1. */
export const FLAT_SCREEN_HALF_ANGLE = (28 * Math.PI) / 180;

/**
 * Width / height of the picture one eye of a flat video sees. 3D films come packed at full size (each
 * eye keeps its own pixels, doubling the frame) or at half size (each eye squeezed into half the
 * frame, restored on playback). An eye narrower than 1.2:1 side by side, or wider than 2.5:1 over
 * and under, is taken for a squeezed one: no film is shot that tall or that wide. Exported for tests.
 */
export function flatEyeAspect(width: number, height: number, stereoMode: VrStereoMode): number {
  const frame = width > 0 && height > 0 ? width / height : 16 / 9;
  if (stereoMode === "sideBySide") return frame / 2 < 1.2 ? frame : frame / 2;
  if (stereoMode === "topBottom") return frame * 2 > 2.5 ? frame : frame * 2;
  return frame;
}

/** The `XRMediaBinding.createEquirectLayer` init for a layout. Exported for extensions and tests. */
export function equirectLayerInit(vr: VrDescriptor, space: unknown): Record<string, unknown> {
  const full = vr.fieldOfView >= 360;
  return {
    space,
    layout:
      vr.stereoMode === "sideBySide"
        ? "stereo-left-right"
        : vr.stereoMode === "topBottom"
          ? "stereo-top-bottom"
          : "mono",
    centralHorizontalAngle: full ? Math.PI * 2 : Math.PI,
    upperVerticalAngle: Math.PI / 2,
    lowerVerticalAngle: -Math.PI / 2,
    radius: 0, // infinite sphere: no parallax against the room
  };
}

// ---- Session -------------------------------------------------------------------------------------------

/**
 * Options to request an immersive session with so video can later use a media layer. Extensions that open
 * their own session (a 3D gallery, say) should pass these, then hand off with {@link playVideoInSession}.
 */
export function immersiveSessionInit(): { optionalFeatures: string[] } {
  return { optionalFeatures: ["layers", "local-floor"] };
}

const SESSION_REQUEST_TIMEOUT_MS = 15_000;

// Only one immersive session can exist per page. Requesting a second one while the runtime is still
// tearing the previous one down is refused (or hangs) on desktop OpenXR, so requests queue behind the
// previous session's end.
let activeSession: XRSessionLike | null = null;
let activeSessionEnded: Promise<void> | null = null;

/** The immersive session this page currently has open, if any. */
export function currentImmersiveSession(): object | null {
  return activeSession;
}

/**
 * Requests an immersive VR session, ending any session this page still has open first and failing with
 * a clear message instead of hanging when the runtime never answers. Call from a user gesture.
 */
export async function requestImmersiveSession(): Promise<object> {
  const xr = xrSystem();
  if (!xr) throw new Error("WebXR is not available. Immersive playback needs a secure context (HTTPS or localhost).");

  if (activeSession) {
    const previous = activeSession;
    const previousEnded = activeSessionEnded;
    await previous.end().catch(() => {});
    await previousEnded;
  }

  const session = await withTimeout(
    xr.requestSession("immersive-vr", immersiveSessionInit()),
    SESSION_REQUEST_TIMEOUT_MS,
    "The browser did not start a VR session. Check that the headset is awake and SteamVR (or the Oculus runtime) is running, then try again. If it keeps failing, reload the page.",
  );
  activeSession = session;
  activeSessionEnded = new Promise<void>((resolve) => {
    session.addEventListener("end", () => {
      if (activeSession === session) {
        activeSession = null;
        activeSessionEnded = null;
      }
      // Let the runtime finish its own teardown before the next request goes out.
      setTimeout(resolve, 250);
    });
  });
  return session;
}

function withTimeout<T>(promise: Promise<T>, ms: number, message: string): Promise<T> {
  return new Promise<T>((resolve, reject) => {
    const timer = setTimeout(() => reject(new Error(message)), ms);
    promise.then(
      (value) => {
        clearTimeout(timer);
        resolve(value);
      },
      (reason: unknown) => {
        clearTimeout(timer);
        reject(reason instanceof Error ? reason : new Error(String(reason)));
      },
    );
  });
}

/**
 * Starts immersive playback of `video` in a new session. Call from a user gesture (a click), because both
 * `requestSession` and `video.play()` need one. The element keeps its state: when the session ends the 2D
 * player carries on from the same position.
 */
export async function startImmersiveVideo(
  video: HTMLVideoElement,
  vr: VrDescriptor,
  options: ImmersiveVideoOptions = {},
): Promise<ImmersiveVideoSession> {
  const session = (await requestImmersiveSession()) as XRSessionLike;
  let playback: InSessionVideoPlayback | null = null;
  let ended = false;
  session.addEventListener("end", () => {
    if (ended) return;
    ended = true;
    playback?.stop();
    options.onEnd?.();
  });

  try {
    playback = await playVideoInSession(session, video, vr, {
      ...options,
      onExit: () => {
        if (options.onBack?.(session)) {
          // Someone else owns the session from here on; report the playback as over.
          if (!ended) {
            ended = true;
            options.onEnd?.();
          }
          return;
        }
        void session.end().catch(() => {});
      },
    });
    return {
      mode: playback.mode,
      end: async () => {
        if (!ended) await session.end().catch(() => {});
      },
    };
  } catch (error) {
    await session.end().catch(() => {});
    throw error;
  }
}

/**
 * Plays `video` inside an immersive session someone else opened, replacing what the session shows until
 * {@link InSessionVideoPlayback.stop} or the viewer's exit button. The caller should pause its own rendering
 * meanwhile (for three.js, `renderer.setAnimationLoop(null)`), since its output is not composited.
 *
 * `session` is typed loosely so callers can pass a DOM or three.js `XRSession` without casting.
 */
export async function playVideoInSession(
  session: object,
  video: HTMLVideoElement,
  vr: VrDescriptor,
  options: InSessionVideoOptions = {},
): Promise<InSessionVideoPlayback> {
  const xrSession = session as XRSessionLike;
  const presenter = options.presenter;
  // "local" keeps the sphere centred on where the viewer's head was at the start, which is what video wants.
  const space = presenter ? presenter.referenceSpace : await xrSession.requestReferenceSpace("local");
  const previousRenderState = presenter ? null : snapshotRenderState(xrSession);
  const useLayer =
    !presenter &&
    options.preferMediaLayer === true &&
    !options.preferWebGl &&
    canUseMediaLayer(vr) &&
    xrGlobal<XRMediaBindingCtor>("XRMediaBinding") != null &&
    (xrSession.enabledFeatures?.includes("layers") ?? false);

  const element = () => options.element?.() ?? video;
  const transport: PlaybackTransport = options.transport ?? {
    currentTime: () => element().currentTime,
    duration: () => element().duration,
    seek: (seconds) => {
      element().currentTime = seconds;
    },
    isSeeking: () => element().seeking,
  };
  const isSeeking = () => transport.isSeeking?.() ?? element().seeking;

  let render: ((frame: XRFrameLike) => void) | null = null;
  let dispose: () => void = () => {};
  let panel: PlaybackPanel | null = null;
  let pointers: PanelPointers | null = null;
  let webGlRenderer: ReturnType<typeof createWebGlRenderer> | null = null;
  const settings = new PlaybackSettings();
  const focus = new StereoFocus();
  const filmedStereo = isFilmedStereo(vr);
  const { smoothSource } = options;
  let smooth: SmoothPlayback | null = null;
  let depth: DepthTrack | null = null;
  let subtitles: Subtitles | null = null;
  if (useLayer) {
    const MediaBinding = xrGlobal<XRMediaBindingCtor>("XRMediaBinding")!;
    const layer = new MediaBinding(xrSession).createEquirectLayer(video, equirectLayerInit(vr, space));
    xrSession.updateRenderState({ layers: [layer] });
  } else {
    subtitles = new Subtitles(element, transport.currentTime);
    const shownSubtitles = subtitles;
    panel = new PlaybackPanel(
      {
        title: options.title,
        paused: () => element().paused,
        currentTime: transport.currentTime,
        duration: transport.duration,
        smooth: smoothSource ? () => smooth!.label : undefined,
        details: options.timeline,
        controls: options.controls,
        subtitles: () => shownSubtitles.label,
        depth: () => depth?.status ?? null,
        filmedStereo,
        backHint: backButtonHint,
      },
      settings,
      focus,
    );
    webGlRenderer = createWebGlRenderer(
      xrSession,
      element,
      vr,
      space,
      settings,
      focus,
      panel,
      () => smooth?.player ?? null,
      subtitles,
      presenter ? { gl: presenter.gl, layer: presenter.layer as XRWebGlLayerLike } : undefined,
    );
    const renderer = webGlRenderer;
    if (options.depthTracks && vr.projection === "flat" && vr.stereoMode === "mono")
      depth = new DepthTrack(options.depthTracks, renderer.takeDepth);
    if (smoothSource) smooth = new SmoothPlayback(renderer.gl, element, smoothSource, () => settings.smooth);
    pointers = new PanelPointers(xrSession, space, panel, renderer.panelPlacement);
    const hasDepth = () => {
      depth?.look(); // even while it is off, or there would be no button to turn it on
      if (depth?.status !== "ready" || !DEPTH_LEVELS[settings.depth].shift) return null;
      const player = smooth?.player;
      const time = transport.currentTime();
      if (player) return depth.follow(player.shownTime, time);
      const taken = isSeeking() ? null : renderer.pictureTime;
      // A stream made for the video starts its clock where it was asked to begin.
      return depth.follow(taken == null ? null : taken + time - element().currentTime, time);
    };
    render = (frame) => renderer.render(frame, pointers!.update(frame), hasDepth);
    dispose = () => {
      depth?.dispose();
      renderer.dispose();
    };
  }
  // The page's copy of the video is not looked at while the headset shows it; not painting it saves
  // the compositor some work (decoding happens once either way).
  const hiddenElement = video;
  const previousVisibility = hiddenElement.style.visibility;
  hiddenElement.style.visibility = "hidden";

  let stopped = false;
  // Releasing the trigger after a recentre hold raises "select" too; that one must not toggle playback.
  let ignoreSelectUntil = 0;
  const togglePlay = () => {
    void togglePlayback(element());
    panel?.touch();
  };
  const recentre = () => {
    webGlRenderer?.recenter();
    panel?.touch();
  };
  const press = (button: PanelButton, across: number) => {
    const controls = options.controls?.();
    switch (button) {
      case "favorite":
        controls?.favorite?.toggle();
        break;
      case "rating":
        panel?.rateAt(across);
        break;
      case "speed":
        controls?.speed?.next();
        break;
      case "loop":
        controls?.loop?.next();
        break;
      case "segment":
        panel?.markSegment();
        break;
      case "subtitles":
        subtitles?.next();
        break;
      case "focus":
        settings.setFocus(!settings.focus);
        break;
      case "sharpness":
        settings.nextSharpness();
        break;
      case "depth":
        if (depth?.status === "failed") depth.retry();
        else settings.nextDepth();
        break;
      case "zoomReset":
        settings.resetZoom();
        break;
      case "smooth":
        settings.toggleSmooth();
        smooth?.retry();
        break;
    }
  };
  // The trigger or A belongs to the panel when it went down on it, wherever it is let go.
  const scrubber = new Scrubber(transport, isSeeking, (target) => panel?.setSeeking(null, target));
  const hold = (source: XRInputSourceLike): boolean => {
    const kind = pointers?.capture(source) ?? null;
    if (kind === "timeline") scrubber.begin();
    return kind != null;
  };
  const release = (source: XRInputSourceLike) => {
    if (pointers?.release(source) === "timeline") scrubber.end();
  };
  const click = (source: XRInputSourceLike) => {
    const captured = pointers?.captured(source);
    const across = captured?.kind === "button" ? pointers!.stillOn(source, captured.button) : null;
    if (captured?.kind === "button" && across != null) press(captured.button, across);
  };
  const sourceOf = (event: Event) => (event as Event & { inputSource?: XRInputSourceLike }).inputSource;
  const onSelectStart = (event: Event) => {
    const source = sourceOf(event);
    if (source) hold(source);
  };
  const onSelect = (event: Event) => {
    if (performance.now() < ignoreSelectUntil) return;
    const source = sourceOf(event);
    if (source && pointers?.captured(source)) click(source);
    else togglePlay();
  };
  const onSelectEnd = (event: Event) => {
    const source = sourceOf(event);
    if (source) release(source);
  };
  const exit = () => {
    stop();
    options.onExit?.();
  };
  const stop = () => {
    if (stopped) return;
    stopped = true;
    xrSession.removeEventListener("selectstart", onSelectStart);
    xrSession.removeEventListener("select", onSelect);
    xrSession.removeEventListener("selectend", onSelectEnd);
    hiddenElement.style.visibility = previousVisibility;
    presenter?.setFrameRenderer(null);
    smooth?.stop(true);
    dispose();
    if (previousRenderState) {
      try {
        xrSession.updateRenderState(previousRenderState);
      } catch {
        // The session is already ending; there is nothing left to restore.
      }
    }
  };
  const controls = createControllerMapping(xrSession, transport, options.seekStepSeconds ?? 10, isSeeking, {
    exit,
    togglePlay,
    primary: (source, pressed) => {
      if (!pressed) {
        click(source);
        release(source);
      } else if (!panel) {
        togglePlay(); // the media-layer path has no panel to open
      } else if (!hold(source)) {
        panel.toggleOpen();
      }
    },
    recenter: () => {
      ignoreSelectUntil = performance.now() + 1500;
      recentre();
    },
    zoom: (direction) => {
      if (useLayer) return; // no zoom on the media-layer path
      settings.stepZoom(direction);
      panel?.touch();
    },
    seeked: (signedStep, target) => {
      panel?.setSeeking(signedStep, target);
      panel?.touch();
    },
    holdsPanel: (source) => pointers?.captured(source) != null,
  });
  xrSession.addEventListener("selectstart", onSelectStart);
  xrSession.addEventListener("select", onSelect);
  xrSession.addEventListener("selectend", onSelectEnd);
  const step = (frame: XRFrameLike) => {
    smooth?.poll();
    controls.poll();
    // Leaving the video, from a button just polled, takes the renderer with it.
    if (stopped) return;
    const scrubbed = pointers?.scrubbedTo();
    if (scrubbed != null) scrubber.moveTo(scrubbed);
    render?.(frame);
  };

  if (presenter) {
    // The owner's loop calls this every frame; nothing of ours runs outside it.
    presenter.setFrameRenderer((frame) => {
      if (stopped) return;
      step(frame as XRFrameLike);
    });
  } else {
    const loop = (_time: number, frame: XRFrameLike) => {
      if (stopped) return;
      step(frame);
      if (!stopped) xrSession.requestAnimationFrame(loop);
    };
    xrSession.requestAnimationFrame(loop);
  }
  panel?.touch();
  void video.play().catch(() => {});

  return { mode: useLayer ? "media-layer" : "webgl", stop };
}

/** Only a filmed stereo surround has two lenses to line the eyes up with. */
function isFilmedStereo(vr: VrDescriptor): boolean {
  return vr.stereoMode !== "mono" && vr.projection !== "flat";
}

function snapshotRenderState(session: XRSessionLike): Record<string, unknown> {
  const state = session.renderState as { baseLayer?: unknown; layers?: unknown[] };
  // A session uses either a base layer or a layers array, never both.
  return state.layers && state.layers.length > 0
    ? { layers: [...state.layers] }
    : { baseLayer: state.baseLayer ?? null };
}

function togglePlayback(video: HTMLVideoElement) {
  if (video.paused) return video.play().catch(() => {});
  video.pause();
}

// ---- Handing a session between pages ---------------------------------------------------------------------

/**
 * What a session's owner lends to whoever plays a video in it: its WebGL 2 context (already XR
 * compatible), the layer that is the session's base layer, the reference space the owner renders
 * in, and a slot in its frame loop. The owner calls the frame renderer from inside its own XR
 * animation frame while one is set, and resets its own GL state afterwards (three.js:
 * `renderer.resetState()`). The session's render state is never touched, so the owner's loop keeps
 * running and takes over again the moment the renderer is cleared.
 */
export interface SessionPresenter {
  gl: WebGL2RenderingContext;
  /** The layer the owner draws into: an `XRWebGLLayer`, or an `XRProjectionLayer` where the Layers module is in use. */
  layer: object;
  /** The `XRReferenceSpace` the owner renders in; "local" suits video. */
  referenceSpace: object;
  setFrameRenderer(render: ((frame: object) => void) | null): void;
}

/** Why a claimed session came back: the viewer pressed back, or the page holding it went away. */
export type SessionReturnReason = "exit" | "abandoned";

export interface SessionHandoffOptions {
  /**
   * Runs when the page that took the session gives it back. On "exit" the viewer asked to leave the
   * video, so the owner should also bring the browser back; on "abandoned" the browser has moved on
   * and the owner should just resume showing itself in the headset.
   */
  onReturn: (reason: SessionReturnReason) => void;
  /** Runs when nothing claims the session in time (the browser landed on a page without a VR player). */
  onTimeout?: () => void;
  /** How long a claim may take. Defaults to 10 s. */
  timeoutMs?: number;
  /** Lends the owner's renderer to the claimant; strongly recommended for owners with a frame loop. */
  presenter?: SessionPresenter;
}

export interface ClaimedSession {
  session: object;
  /** The owner's renderer to draw with, when it lent one. Pass it to {@link playVideoInSession}. */
  presenter?: SessionPresenter;
  /** Gives the session back to its owner, which resumes whatever it was showing. */
  returnToOwner(reason?: SessionReturnReason): void;
}

let pendingHandoff: { session: object; options: SessionHandoffOptions; timer: number } | null = null;

/**
 * Offers a live immersive session to whatever page the app navigates to next, so a gallery can open a
 * video's page in the browser while the headset stays in VR. The owner stops rendering, calls this, then
 * navigates; the video page claims the session with {@link claimHandedOffSession} and plays into it. When
 * the viewer leaves the video, `onReturn` runs and the owner resumes (the session's previous layers have
 * already been restored). If nothing claims it in time, `onTimeout` runs instead.
 */
export function offerSessionHandoff(session: object, options: SessionHandoffOptions): void {
  cancelSessionHandoff();
  const timer = window.setTimeout(() => {
    if (pendingHandoff?.session !== session) return;
    pendingHandoff = null;
    options.onTimeout?.();
  }, options.timeoutMs ?? 10_000);
  pendingHandoff = { session, options, timer };
}

/** Withdraws an unclaimed offer. */
export function cancelSessionHandoff(): void {
  if (!pendingHandoff) return;
  window.clearTimeout(pendingHandoff.timer);
  pendingHandoff = null;
}

/** Whether a session is waiting to be claimed. */
export function hasHandedOffSession(): boolean {
  return pendingHandoff != null;
}

/** Takes the offered session, if any. The claimant must eventually call `returnToOwner`. */
export function claimHandedOffSession(): ClaimedSession | null {
  if (!pendingHandoff) return null;
  const { session, options, timer } = pendingHandoff;
  window.clearTimeout(timer);
  pendingHandoff = null;
  let returned = false;
  return {
    session,
    presenter: options.presenter,
    returnToOwner: (reason = "exit") => {
      if (returned) return;
      returned = true;
      options.onReturn(reason);
    },
  };
}

// ---- Controls -------------------------------------------------------------------------------------------

// xr-standard gamepad mapping: buttons 0 trigger, 1 squeeze, 2 touchpad, 3 thumbstick, 4 A/X, 5 B/Y;
// axes 0/1 touchpad, 2/3 thumbstick. A/X plays and pauses like the trigger; B/Y goes back, and so
// does clicking the thumbstick, because not every runtime exposes B (Chrome on OpenXR binds the
// Index's B elsewhere). The grip is deliberately not a button here: on the Valve Index it reads as
// pressed whenever the controller is held firmly.
const BACK_BUTTONS = [5, 3];
const PRIMARY_BUTTON = 4;
const STICK_THRESHOLD = 0.6;
const SEEK_REPEAT_MS = 400;
// Holding the stick sideways speeds the seek up in steps, like fast-forward on a remote: the base step
// per repeat for the first while, then 3× it, then 12× it.
const SEEK_TIERS: ReadonlyArray<{ afterMs: number; multiplier: number }> = [
  { afterMs: 0, multiplier: 1 },
  { afterMs: 2000, multiplier: 3 },
  { afterMs: 5000, multiplier: 12 },
];

/** The seek step after the stick has been held for `heldMs`, given the base step. Exported for tests. */
export function seekStepAfter(heldMs: number, baseStep: number): number {
  let multiplier = 1;
  for (const tier of SEEK_TIERS) if (heldMs >= tier.afterMs) multiplier = tier.multiplier;
  return baseStep * multiplier;
}
const ZOOM_REPEAT_MS = 250;

/**
 * The thumbstick as [x, y]. The touchpad (axes 0/1) is only used on controllers that have nothing else:
 * on the Valve Index a resting thumb registers on it.
 */
export function steeringAxes(axes: ReadonlyArray<number>): [number, number] {
  if (axes.length >= 4) return [axes[2] ?? 0, axes[3] ?? 0];
  return [axes[0] ?? 0, axes[1] ?? 0];
}

const describedSources = new WeakSet<object>();
// Whether any controller seen so far exposes a B/Y button (index 5). Chromium's Valve Index binding does
// not, so hints then name only the stick click.
let sawBackButton = false;

/** How to describe "back" in hints, given the controllers seen so far. */
export function backButtonHint(): string {
  return sawBackButton ? "B or stick click" : "Stick click";
}

/** Notes what each controller offers, once, so hints can name the right buttons. */
function describeInputSource(source: XRInputSourceLike) {
  if (describedSources.has(source)) return;
  describedSources.add(source);
  if ((source.gamepad?.buttons.length ?? 0) > 5) sawBackButton = true;
}

export interface ControlHandlers {
  exit: () => void;
  togglePlay: () => void;
  /** A/X went down or was let go. Without this, pressing it is `togglePlay`. */
  primary?: (source: XRInputSourceLike, pressed: boolean) => void;
  zoom: (direction: 1 | -1) => void;
  /** The held stick moved the playhead to `target` in steps of `step`; both null once released. */
  seeked: (step: number | null, target: number | null) => void;
  /** Aim the video at the current gaze again. */
  recenter: () => void;
  /** Whether this controller's trigger is being held on the panel, where holding it means something else. */
  holdsPanel?: (source: XRInputSourceLike) => boolean;
}

const TRIGGER_BUTTON = 0;
// Holding the trigger this long recentres instead of toggling playback.
const RECENTER_HOLD_MS = 700;

// While the stick is held the playhead moves every repeat, but the element is only asked to seek this
// often at most, and only once its previous seek finished: seeking an 8K file every repeat would never
// let a frame decode.
const SEEK_COMMIT_MS = 600;

export function createControllerMapping(
  session: XRSessionLike,
  transport: PlaybackTransport,
  step: number,
  isSeeking: () => boolean,
  handlers: ControlHandlers,
) {
  const exitHeld = new Set<string>();
  const primaryHeld = new Set<string>();
  const triggerDownSince = new Map<string, number>();
  const triggerRecentred = new Set<string>();
  const lastSeekAt = new Map<string, number>();
  const seekHeldSince = new Map<string, number>();
  // The position the held stick has reached, ahead of what the element has been asked for.
  let target: number | null = null;
  let lastCommitAt = 0;
  const commit = (now: number) => {
    if (target == null) return;
    transport.seek(target);
    lastCommitAt = now;
  };
  const lastZoomAt = new Map<string, number>();
  return {
    poll() {
      for (const source of session.inputSources) {
        const gamepad = source.gamepad;
        if (!gamepad) continue;
        const key = source.handedness;
        describeInputSource(source);

        const exitPressed = BACK_BUTTONS.some((index) => gamepad.buttons[index]?.pressed ?? false);
        if (exitPressed && !exitHeld.has(key)) {
          handlers.exit();
          return;
        }
        if (exitPressed) exitHeld.add(key);
        else exitHeld.delete(key);

        const primaryPressed = gamepad.buttons[PRIMARY_BUTTON]?.pressed ?? false;
        if (primaryPressed !== primaryHeld.has(key)) {
          if (handlers.primary) handlers.primary(source, primaryPressed);
          else if (primaryPressed) handlers.togglePlay();
        }
        if (primaryPressed) primaryHeld.add(key);
        else primaryHeld.delete(key);

        const now = performance.now();

        // A held trigger recentres; a short pull is the ordinary "select" the runtime raises on release.
        const triggerPressed = gamepad.buttons[TRIGGER_BUTTON]?.pressed ?? false;
        if (triggerPressed && !handlers.holdsPanel?.(source)) {
          const since = triggerDownSince.get(key) ?? now;
          triggerDownSince.set(key, since);
          if (now - since >= RECENTER_HOLD_MS && !triggerRecentred.has(key)) {
            triggerRecentred.add(key);
            handlers.recenter();
          }
        } else {
          triggerDownSince.delete(key);
          triggerRecentred.delete(key);
        }
        const [x, y] = steeringAxes(gamepad.axes);
        if (Math.abs(x) < STICK_THRESHOLD) {
          if (seekHeldSince.has(key)) {
            // Released: land on the position reached.
            commit(now);
            target = null;
            handlers.seeked(null, null);
          }
          lastSeekAt.delete(key);
          seekHeldSince.delete(key);
        } else {
          const heldSince = seekHeldSince.get(key) ?? now;
          seekHeldSince.set(key, heldSince);
          const last = lastSeekAt.get(key);
          if (last == null || now - last >= SEEK_REPEAT_MS) {
            lastSeekAt.set(key, now);
            const duration = transport.duration();
            const limit = Number.isFinite(duration) && duration > 0 ? duration : Infinity;
            const signedStep = Math.sign(x) * seekStepAfter(now - heldSince, step);
            target = Math.min(Math.max(0, (target ?? transport.currentTime()) + signedStep), limit);
            if (now - lastCommitAt >= SEEK_COMMIT_MS && !isSeeking()) commit(now);
            handlers.seeked(signedStep, target);
          }
        }

        if (Math.abs(y) < STICK_THRESHOLD) {
          lastZoomAt.delete(key);
        } else {
          const last = lastZoomAt.get(key);
          if (last == null || now - last >= ZOOM_REPEAT_MS) {
            lastZoomAt.set(key, now);
            // Stick up (negative y) brings the scene closer.
            handlers.zoom(y < 0 ? 1 : -1);
          }
        }
      }
    },
  };
}

// ---- Where the head is ------------------------------------------------------------------------------------

function eyePosition({ transform }: Pick<XRViewLike, "transform">): number[] {
  const m = transform.inverse.matrix; // world to eye, so the eye sits at -R^T t
  return [0, 4, 8].map((c) => -(m[c] * m[12] + m[c + 1] * m[13] + m[c + 2] * m[14]));
}

/**
 * Where an eye sits relative to the middle of the head, along the video's own axes. `orientation` is the
 * world-to-video matrix. Exported for tests.
 */
export function eyeOffset(
  view: Pick<XRViewLike, "transform">,
  views: readonly Pick<XRViewLike, "transform">[],
  orientation: ArrayLike<number>,
): [number, number, number] {
  const all = views.map(eyePosition);
  const head = [0, 1, 2].map((axis) => all.reduce((sum, position) => sum + position[axis], 0) / all.length);
  return toVideo(
    orientation,
    eyePosition(view).map((v, axis) => v - head[axis]),
  );
}

function toVideo(orientation: ArrayLike<number>, v: readonly number[]): [number, number, number] {
  const along = (row: number) => orientation[row] * v[0] + orientation[row + 3] * v[1] + orientation[row + 6] * v[2];
  return [along(0), along(1), along(2)];
}

/** Zoom spreads angles, and so how far a turned lens moves the picture; a roll stays a roll. */
function zoomedTurn(turn: readonly [number, number, number], zoom: number): readonly [number, number, number] {
  return [turn[0] * zoom, turn[1] * zoom, turn[2]];
}

/** Where the head faces, along the video's own axes: midway between the eyes, whose screens may splay. */
function headDirection(views: readonly Pick<XRViewLike, "transform">[], orientation: ArrayLike<number>) {
  const forward = [2, 6, 10].map((at) => -views.reduce((sum, { transform }) => sum + transform.inverse.matrix[at], 0));
  const length = Math.hypot(...forward) || 1;
  return toVideo(
    orientation,
    forward.map((v) => v / length),
  );
}

// ---- Pointing at the panel --------------------------------------------------------------------------------

// Where the panel sits once shown: this far ahead of the viewer and this far below eye level, in metres.
const HUD_DISTANCE = 1.6;
const HUD_DROP = 0.46;
// Just above the panel's dark part, so that neither covers the other.
const SUBTITLE_DROP = 0.29;
const HUD_WORLD_WIDTH = 1.4;
const HUD_WORLD_HEIGHT = (HUD_WORLD_WIDTH * PANEL_HEIGHT) / PANEL_WIDTH;

/** A controller aimed at the panel: the ray's ends in the room, and the spot on the panel from 0 to 1. */
export interface PanelHit {
  from: readonly [number, number, number];
  to: readonly [number, number, number];
  u: number;
  v: number;
}

/**
 * Where a controller's ray meets the panel's plane, counted from its upper left corner, or null when it
 * points away from it. The spot may lie outside the panel. Exported for tests.
 */
export function aimAtPanel(ray: ArrayLike<number>, placement: HudPlacement): PanelHit | null {
  const { center, right, up } = placement;
  const from = [ray[12], ray[13], ray[14]] as const;
  const direction = [-ray[8], -ray[9], -ray[10]];
  const normal = [
    right[1] * up[2] - right[2] * up[1],
    right[2] * up[0] - right[0] * up[2],
    right[0] * up[1] - right[1] * up[0],
  ];
  const facing = direction[0] * normal[0] + direction[1] * normal[1] + direction[2] * normal[2];
  if (facing > -0.05) return null; // away from the panel, or along it
  const away = [center[0] - from[0], center[1] - from[1], center[2] - from[2]];
  const distance = (away[0] * normal[0] + away[1] * normal[1] + away[2] * normal[2]) / facing;
  if (distance <= 0) return null;
  const to = [
    from[0] + direction[0] * distance,
    from[1] + direction[1] * distance,
    from[2] + direction[2] * distance,
  ] as const;
  const offset = [to[0] - center[0], to[1] - center[1], to[2] - center[2]];
  const along = (axis: ArrayLike<number>) => offset[0] * axis[0] + offset[1] * axis[1] + offset[2] * axis[2];
  return { from, to, u: along(right) / HUD_WORLD_WIDTH + 0.5, v: 0.5 - along(up) / HUD_WORLD_HEIGHT };
}

/** A controller's ray as drawn, with a dot at its end where it lands on the panel. */
interface PointerRay {
  from: readonly [number, number, number];
  to: readonly [number, number, number];
  lands: boolean;
}

function strayRay(m: ArrayLike<number>): PointerRay {
  const end = (axis: number) => m[12 + axis] - m[8 + axis] * HUD_DISTANCE;
  return { from: [m[12], m[13], m[14]], to: [end(0), end(1), end(2)], lands: false };
}

type Captured = { kind: "timeline" } | { kind: "body" } | { kind: "button"; button: PanelButton };

/** Follows what the controllers point at on the panel, and which of them hold their trigger on it. */
class PanelPointers {
  private readonly hits = new Map<XRInputSourceLike, PanelHit>();
  private readonly held = new Map<XRInputSourceLike, Captured>();
  private restedAt: PanelHit | null = null;

  constructor(
    private readonly session: XRSessionLike,
    private readonly space: unknown,
    private readonly panel: PlaybackPanel,
    private readonly placement: () => HudPlacement | null,
  ) {}

  /** Aims every controller again; returns the rays to draw. */
  update(frame: XRFrameLike): PointerRay[] {
    this.hits.clear();
    const placement = this.panel.visible ? this.placement() : null;
    if (!placement) {
      this.panel.setPointer(null);
      return [];
    }
    const rays: PointerRay[] = [];
    let pointer: ReturnType<PlaybackPanel["targetAt"]> = null;
    let spot: PanelHit | null = null;
    for (const source of this.session.inputSources) {
      const pose = source.targetRaySpace ? frame.getPose(source.targetRaySpace, this.space) : null;
      if (!pose) continue;
      const hit = aimAtPanel(pose.transform.matrix, placement);
      if (hit) this.hits.set(source, hit);
      // A drag along the timeline carries on when the hand strays off it.
      const target =
        hit && this.held.get(source)?.kind === "timeline"
          ? ({ kind: "timeline", fraction: this.panel.fractionAt(hit.u) } as const)
          : hit && this.panel.targetAt(hit.u, hit.v);
      if (!hit || !target) {
        // Shown all the same, or there is no telling where to steer from.
        if (this.panel.open) rays.push(strayRay(pose.transform.matrix));
        continue;
      }
      rays.push({ from: hit.from, to: hit.to, lands: true });
      // With both controllers on the panel, the one holding its trigger leads.
      if (!pointer || this.held.has(source)) {
        pointer = target;
        spot = hit;
      }
    }
    // A hand at rest often points at the panel; only one that moves, or holds on, keeps it open.
    const moved = spot && (!this.restedAt || Math.hypot(spot.u - this.restedAt.u, spot.v - this.restedAt.v) > 0.02);
    if (moved || !spot) this.restedAt = spot;
    if (moved || this.held.size > 0) this.panel.touch();
    this.panel.setPointer(pointer);
    return rays;
  }

  /** The trigger or A went down: takes hold of what is pointed at, if that is the panel. */
  capture(source: XRInputSourceLike): Captured["kind"] | null {
    const hit = this.hits.get(source);
    const target = hit && this.panel.targetAt(hit.u, hit.v);
    if (!target) return null;
    this.held.set(source, target.kind === "button" ? target : { kind: target.kind });
    return target.kind;
  }

  captured(source: XRInputSourceLike): Captured | undefined {
    return this.held.get(source);
  }

  release(source: XRInputSourceLike): Captured["kind"] | null {
    const kind = this.held.get(source)?.kind ?? null;
    this.held.delete(source);
    return kind;
  }

  /** How far along the button the controller points, or null when it no longer does. */
  stillOn(source: XRInputSourceLike, button: PanelButton): number | null {
    const hit = this.hits.get(source);
    const target = hit && this.panel.targetAt(hit.u, hit.v);
    return target?.kind === "button" && target.button === button ? target.across : null;
  }

  /** How far along the timeline a dragging controller is, 0 to 1. */
  scrubbedTo(): number | null {
    for (const [source, { kind }] of this.held) {
      const hit = kind === "timeline" ? this.hits.get(source) : undefined;
      if (hit) return this.panel.fractionAt(hit.u);
    }
    return null;
  }
}

/** Dragging along the timeline: the panel follows at once, the video as fast as it can seek. */
export class Scrubber {
  private target: number | null = null;
  private askedFor: number | null = null;
  private askedAt = 0;
  private active = false;

  constructor(
    private readonly transport: PlaybackTransport,
    private readonly isSeeking: () => boolean,
    private readonly show: (target: number | null) => void,
  ) {}

  begin() {
    this.active = true;
  }

  moveTo(fraction: number, now = performance.now()) {
    const duration = this.transport.duration();
    if (!this.active || !Number.isFinite(duration) || duration <= 0) return;
    this.target = fraction * duration;
    this.show(this.target);
    if (this.askedFor == null || (now - this.askedAt >= SEEK_COMMIT_MS && !this.isSeeking())) this.ask(now);
  }

  end() {
    this.ask(performance.now());
    this.active = false;
    this.target = null;
    this.askedFor = null;
    this.show(null);
  }

  private ask(now: number) {
    if (this.target == null || this.target === this.askedFor) return;
    this.transport.seek(this.target);
    this.askedFor = this.target;
    this.askedAt = now;
  }
}

// ---- WebGL path ---------------------------------------------------------------------------------------

const VERTEX_SHADER = `#version 300 es
in vec2 a_position;
out vec2 v_ndc;
void main() {
  v_ndc = a_position;
  gl_Position = vec4(a_position, 0.0, 1.0);
}`;

// Casts a ray per pixel through the inverse view-projection (rotation only, so the video stays at
// infinity) and looks the direction up in the source frame for this eye. Zoom scales the angles, which
// makes the picture larger without moving the viewer off the sphere's centre.
const FRAGMENT_SHADER = `#version 300 es
precision highp float;
in vec2 v_ndc;
out vec4 outColor;
uniform sampler2D u_video;
uniform highp sampler2D u_depth; // how near each part of a flat picture is, 1 nearest
uniform float u_shift;      // how far depth moves things, all of it, in widths of the picture; 0 without depth
uniform float u_relief;     // how much of the depth is applied, 0 to 1
uniform mat4 u_inverseViewProjection;
uniform int u_projection;   // 0 equirect, 1 fisheye (equidistant; MKX200 approximated), 2 flat screen
uniform float u_screenHalfWidth; // flat: half the screen width at unit distance, zoom applied
uniform float u_aspect;     // flat: the frame's width / height
uniform float u_fov;        // radians
uniform int u_stereo;       // 0 mono, 1 side by side, 2 top/bottom
uniform float u_eye;        // 0 left, 1 right
uniform float u_zoom;       // 1 = natural size
uniform vec3 u_eyeOffset;   // this eye from the middle of the head, video axes, in focus distances; 0 when off
uniform float u_cameraX;    // the lens that filmed this eye's picture, likewise
uniform float u_sharpen;    // how much fine detail is brought out; 0 when off
uniform vec3 u_turn;        // small rotation (axis times radians) that straightens a crooked camera
uniform mat3 u_orientation; // world to video: the video's centre sits where the viewer looked at the start
const float PI = 3.141592653589793;

// Depth at a spot, with the screen itself in the middle.
float nearness(vec2 at) {
  return mix(0.5, texture(u_depth, at).r, u_relief);
}

void main() {
  vec4 far = u_inverseViewProjection * vec4(v_ndc, 1.0, 1.0);
  vec3 dir = normalize(u_orientation * (far.xyz / far.w));
  // Follow the ray from the eye to the focus distance (a unit sphere here), then look that spot up from
  // the lens. With focus off both offsets are zero and dir is unchanged.
  float along = dot(u_eyeOffset, dir);
  dir = u_eyeOffset + dir * (sqrt(along * along + 1.0 - dot(u_eyeOffset, u_eyeOffset)) - along);
  dir = normalize(dir - vec3(u_cameraX, 0.0, 0.0));
  dir = normalize(dir + cross(u_turn, dir));
  vec2 uv;
  if (u_projection == 2) {
    // A screen on the plane z = -1 in the video's frame, u_screenHalfWidth wide each side of centre.
    if (dir.z >= -0.001) { outColor = vec4(0.0, 0.0, 0.0, 1.0); return; }
    float t = -1.0 / dir.z;
    float x = dir.x * t;
    float y = dir.y * t;
    float halfHeight = u_screenHalfWidth / u_aspect;
    // Without depth the screen is infinitely far away. With it the screen comes closer, each eye's by half the
    // shift, so that what lies behind it is never further than that: eyes cannot turn outwards.
    float side = 1.0 - 2.0 * u_eye;
    x -= side * u_shift * u_screenHalfWidth;
    if (abs(x) > u_screenHalfWidth || abs(y) > halfHeight) { outColor = vec4(0.02, 0.02, 0.03, 1.0); return; }
    uv = vec2(x / (2.0 * u_screenHalfWidth) + 0.5, 0.5 - y / (2.0 * halfHeight));
    if (u_shift > 0.0) {
      // Room at the sides for the shift, so that it never reaches past the picture.
      uv.x = mix(0.5 * u_shift, 1.0 - 0.5 * u_shift, uv.x);
      // Go from the nearest possible surface to the furthest. The first one met hides those behind it.
      const float STEP = 1.0 / 16.0;
      float level = 1.0;
      float inside = 0.0;
      for (int i = 0; i <= 16; i++) {
        inside = 1.0 - float(i) * STEP;
        if (nearness(vec2(uv.x - side * u_shift * (inside - 0.5), uv.y)) >= inside) break;
        level = inside;
      }
      // Close in on it from the front.
      for (int i = 0; i < 5; i++) {
        float middle = 0.5 * (level + inside);
        if (nearness(vec2(uv.x - side * u_shift * (middle - 0.5), uv.y)) >= middle) inside = middle;
        else level = middle;
      }
      uv.x -= side * u_shift * (level - 0.5);
      // Where the way led behind something near, it ends at that thing's edge, and what is there fills the part
      // only this eye sees. The edge is soft in the depth: step back out of it, or its colours are smeared.
      float texel = side / float(textureSize(u_depth, 0).x);
      float rise = nearness(uv + vec2(2.0 * texel, 0.0)) - nearness(uv - vec2(2.0 * texel, 0.0));
      uv.x -= 3.0 * texel * smoothstep(0.08, 0.2, rise);
    }
  } else if (u_projection == 0) {
    float lon = atan(dir.x, -dir.z) / u_zoom;
    float lat = asin(clamp(dir.y, -1.0, 1.0)) / u_zoom;
    if (abs(lon) > u_fov * 0.5 || abs(lat) > PI * 0.5) { outColor = vec4(0.0, 0.0, 0.0, 1.0); return; }
    uv = vec2(lon / u_fov + 0.5, 0.5 - lat / PI);
  } else {
    float theta = acos(clamp(-dir.z, -1.0, 1.0)) / u_zoom;
    float r = theta / u_fov;
    if (r > 0.5) { outColor = vec4(0.0, 0.0, 0.0, 1.0); return; }
    float phi = atan(dir.y, dir.x);
    uv = vec2(0.5 + r * cos(phi), 0.5 - r * sin(phi));
  }
  if (u_stereo == 1) uv.x = uv.x * 0.5 + u_eye * 0.5;
  else if (u_stereo == 2) uv.y = uv.y * 0.5 + u_eye * 0.5;
  // Bicubic (Catmull-Rom) rather than the hardware's bilinear, which blurs away a third of the fine detail
  // of a 4K video. The hardware's blending does part of the work, so 9 lookups stand in for 16.
  vec2 size = vec2(textureSize(u_video, 0));
  vec2 at = uv * size;
  vec2 mid = floor(at - 0.5) + 0.5;
  vec2 f = at - mid;
  vec2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
  vec2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
  vec2 w3 = f * f * (-0.5 + 0.5 * f);
  vec2 w12 = 1.0 - w0 - w3;
  vec2 p0 = (mid - 1.0) / size;
  vec2 p12 = (mid + (w12 - w1) / w12) / size;
  vec2 p3 = (mid + 2.0) / size;
  vec3 colour =
    (texture(u_video, vec2(p0.x, p0.y)).rgb * w0.x + texture(u_video, vec2(p12.x, p0.y)).rgb * w12.x + texture(u_video, vec2(p3.x, p0.y)).rgb * w3.x) * w0.y +
    (texture(u_video, vec2(p0.x, p12.y)).rgb * w0.x + texture(u_video, vec2(p12.x, p12.y)).rgb * w12.x + texture(u_video, vec2(p3.x, p12.y)).rgb * w3.x) * w12.y +
    (texture(u_video, vec2(p0.x, p3.y)).rgb * w0.x + texture(u_video, vec2(p12.x, p3.y)).rgb * w12.x + texture(u_video, vec2(p3.x, p3.y)).rgb * w3.x) * w3.y;
  if (u_sharpen > 0.0) {
    vec2 o = 0.75 / size;
    vec3 blurred = 0.25 * (texture(u_video, uv + o).rgb + texture(u_video, uv - o).rgb +
      texture(u_video, uv + vec2(o.x, -o.y)).rgb + texture(u_video, uv + vec2(-o.x, o.y)).rgb);
    colour += clamp((colour - blurred) * u_sharpen, -0.12, 0.12); // the limit keeps halos off hard edges
  }
  outColor = vec4(clamp(colour, 0.0, 1.0), 1.0);
}`;

// The strip is a quad placed in the reference space, so it stays where it was when it appeared.
const HUD_VERTEX_SHADER = `#version 300 es
in vec2 a_position;
uniform mat4 u_viewProjection;
uniform vec3 u_center;
uniform vec3 u_right;
uniform vec3 u_up;
uniform vec2 u_size;
out vec2 v_uv;
void main() {
  v_uv = vec2(a_position.x, 1.0 - a_position.y);
  vec3 world = u_center + (a_position.x - 0.5) * u_size.x * u_right + (a_position.y - 0.5) * u_size.y * u_up;
  gl_Position = u_viewProjection * vec4(world, 1.0);
}`;

const HUD_FRAGMENT_SHADER = `#version 300 es
precision mediump float;
in vec2 v_uv;
out vec4 outColor;
uniform sampler2D u_hud;
uniform vec4 u_tint; // a plain colour for the pointer; the panel's picture while its alpha is 0
uniform bool u_round;
void main() {
  if (u_round && distance(v_uv, vec2(0.5)) > 0.5) discard;
  outColor = u_tint.a > 0.0 ? u_tint : texture(u_hud, v_uv);
}`;

// One WebGL context for every session on the page. Creating a fresh xrCompatible context per session is
// what left desktop Chrome unable to start a second session until the page was reloaded.
let sharedContext: WebGL2RenderingContext | null = null;

function getSharedContext(): WebGL2RenderingContext {
  if (sharedContext && !sharedContext.isContextLost()) return sharedContext;
  const canvas = document.createElement("canvas");
  const gl = canvas.getContext("webgl2", {
    xrCompatible: true,
    antialias: false,
    alpha: false,
    preserveDrawingBuffer: false,
  } as WebGLContextAttributes);
  if (!gl) throw new Error("This browser cannot render WebXR through WebGL 2.");
  sharedContext = gl;
  return gl;
}

function createWebGlRenderer(
  session: XRSessionLike,
  element: () => HTMLVideoElement,
  vr: VrDescriptor,
  space: unknown,
  settings: PlaybackSettings,
  focus: StereoFocus,
  hud: PlaybackPanel,
  /** Where the picture comes from instead of the element, while it does. */
  smoothPlayer: () => SmoothPlayer | null,
  subtitles: Subtitles,
  borrowed?: { gl: WebGL2RenderingContext; layer: object },
) {
  const gl = borrowed?.gl ?? getSharedContext();
  const WebGlLayer = xrGlobal<XRWebGlLayerCtor>("XRWebGLLayer");
  if (!WebGlLayer) throw new Error("This browser cannot render WebXR through WebGL 2.");

  const program = linkProgram(gl, VERTEX_SHADER, FRAGMENT_SHADER);
  const buffer = gl.createBuffer();
  gl.bindBuffer(gl.ARRAY_BUFFER, buffer);
  gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([-1, -1, 3, -1, -1, 3]), gl.STATIC_DRAW);
  const vao = gl.createVertexArray();
  gl.bindVertexArray(vao);
  const position = gl.getAttribLocation(program, "a_position");
  gl.enableVertexAttribArray(position);
  gl.vertexAttribPointer(position, 2, gl.FLOAT, false, 0, 0);

  const texture = gl.createTexture();
  gl.bindTexture(gl.TEXTURE_2D, texture);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);

  gl.useProgram(program);
  const uniforms = {
    inverse: gl.getUniformLocation(program, "u_inverseViewProjection"),
    eye: gl.getUniformLocation(program, "u_eye"),
    zoom: gl.getUniformLocation(program, "u_zoom"),
    eyeOffset: gl.getUniformLocation(program, "u_eyeOffset"),
    cameraX: gl.getUniformLocation(program, "u_cameraX"),
    turn: gl.getUniformLocation(program, "u_turn"),
    sharpen: gl.getUniformLocation(program, "u_sharpen"),
    orientation: gl.getUniformLocation(program, "u_orientation"),
    screenHalfWidth: gl.getUniformLocation(program, "u_screenHalfWidth"),
    aspect: gl.getUniformLocation(program, "u_aspect"),
    shift: gl.getUniformLocation(program, "u_shift"),
    relief: gl.getUniformLocation(program, "u_relief"),
  };
  // Where the video's centre points: the viewer's gaze, pitch included, taken once the head has been
  // still for a moment after the video appears (the first frames land while the viewer is still looking
  // at the screen they clicked on), and again whenever they ask to recentre.
  let orientation: Float32Array | null = null;
  const gaze = new GazeSettler();
  gl.uniform1i(gl.getUniformLocation(program, "u_video"), 0);
  gl.uniform1i(gl.getUniformLocation(program, "u_depth"), 1);
  gl.uniform1i(
    gl.getUniformLocation(program, "u_projection"),
    vr.projection === "flat" ? 2 : vr.projection === "equirectangular" ? 0 : 1,
  );
  gl.uniform1f(gl.getUniformLocation(program, "u_fov"), (Math.min(vr.fieldOfView, 360) * Math.PI) / 180);
  gl.uniform1i(
    gl.getUniformLocation(program, "u_stereo"),
    vr.stereoMode === "sideBySide" ? 1 : vr.stereoMode === "topBottom" ? 2 : 0,
  );

  // HUD quad: unit square scaled into place per view.
  const hudProgram = linkProgram(gl, HUD_VERTEX_SHADER, HUD_FRAGMENT_SHADER);
  const hudBuffer = gl.createBuffer();
  gl.bindBuffer(gl.ARRAY_BUFFER, hudBuffer);
  gl.bufferData(gl.ARRAY_BUFFER, new Float32Array([0, 0, 1, 0, 0, 1, 1, 0, 1, 1, 0, 1]), gl.STATIC_DRAW);
  const hudVao = gl.createVertexArray();
  gl.bindVertexArray(hudVao);
  const hudPosition = gl.getAttribLocation(hudProgram, "a_position");
  gl.enableVertexAttribArray(hudPosition);
  gl.vertexAttribPointer(hudPosition, 2, gl.FLOAT, false, 0, 0);
  const hudTexture = createPictureTexture(gl);
  const subtitleTexture = createPictureTexture(gl);
  const depthTexture = createPictureTexture(gl);
  const depthEase = new DepthEase();
  gl.useProgram(hudProgram);
  gl.uniform1i(gl.getUniformLocation(hudProgram, "u_hud"), 0);
  const hudUniforms = {
    viewProjection: gl.getUniformLocation(hudProgram, "u_viewProjection"),
    center: gl.getUniformLocation(hudProgram, "u_center"),
    right: gl.getUniformLocation(hudProgram, "u_right"),
    up: gl.getUniformLocation(hudProgram, "u_up"),
    size: gl.getUniformLocation(hudProgram, "u_size"),
    tint: gl.getUniformLocation(hudProgram, "u_tint"),
    round: gl.getUniformLocation(hudProgram, "u_round"),
  };
  let hudPlacement: HudPlacement | null = null;

  // Where each view is drawn. A plain XRWebGLLayer has one framebuffer with a viewport per view; a
  // projection layer (WebXR Layers module, which three.js prefers where available) hands out a
  // colour texture per view through a binding, which we attach to a framebuffer of our own.
  let layer: object;
  let binding: XRWebGlBindingLike | null = null;
  let ownFramebuffer: WebGLFramebuffer | null = null;
  const Binding = xrGlobal<XRWebGlBindingCtor>("XRWebGLBinding");
  if (borrowed) {
    layer = borrowed.layer;
    if (!isWebGlLayer(layer)) {
      if (!Binding) throw new Error("This browser lent a projection layer but has no XRWebGLBinding to draw into it.");
      binding = new Binding(session, gl);
      ownFramebuffer = gl.createFramebuffer();
    }
  } else if (
    Binding &&
    "createProjectionLayer" in Binding.prototype &&
    (session.enabledFeatures?.includes("layers") ?? false)
  ) {
    // Where the session was granted the Layers module, draw the way a gallery's three.js renderer does:
    // into a projection layer, which is what the Quest Browser composites best. Desktop Chrome exposes
    // createProjectionLayer whether or not the runtime grants "layers", so the method alone is no
    // evidence; a SteamVR session without the feature needs the XRWebGLLayer below.
    binding = new Binding(session, gl);
    layer = binding.createProjectionLayer!({ colorFormat: gl.RGBA8, depthFormat: 0, scaleFactor: 1 });
    session.updateRenderState({ layers: [layer] });
    ownFramebuffer = gl.createFramebuffer();
  } else {
    const webGlLayer = new WebGlLayer(session, gl);
    session.updateRenderState({ baseLayer: webGlLayer });
    layer = webGlLayer;
  }
  const targets = (view: XRViewLike): { x: number; y: number; width: number; height: number } | null => {
    if (isWebGlLayer(layer)) {
      gl.bindFramebuffer(gl.FRAMEBUFFER, layer.framebuffer);
      return layer.getViewport(view);
    }
    const subImage = binding!.getViewSubImage(layer, view);
    gl.bindFramebuffer(gl.FRAMEBUFFER, ownFramebuffer);
    gl.framebufferTexture2D(gl.FRAMEBUFFER, gl.COLOR_ATTACHMENT0, gl.TEXTURE_2D, subImage.colorTexture, 0);
    return subImage.viewport;
  };
  let hasFrame = false;
  let disposed = false;
  let timesPictures = false;
  let pictureTime: number | null = null;
  // Taking a frame from the video waits for its decoder, up to 9 ms with 8K, however little is taken. Within
  // the headset's frame that wait makes it late, so it is done right after one, while there is time to spare.
  // Every time, not just for new frames, and no later: both were measured to make more frames late.
  const afterFrame = new MessageChannel();
  afterFrame.port1.onmessage = () => {
    const player = smoothPlayer();
    if (player && !disposed) {
      player.afterHeadsetFrame();
      return;
    }
    const video = element();
    if (disposed || video.readyState < HTMLMediaElement.HAVE_CURRENT_DATA) return;
    gl.activeTexture(gl.TEXTURE0);
    gl.bindTexture(gl.TEXTURE_2D, texture);
    // Upload state is per context and three.js leaves "flip Y" on for its own textures, which turns
    // a video uploaded through a borrowed context upside down.
    gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, false);
    gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, false);
    gl.pixelStorei(gl.UNPACK_COLORSPACE_CONVERSION_WEBGL, gl.BROWSER_DEFAULT_WEBGL);
    if (timesPictures) {
      // The element's clock runs ahead of its pictures; only the picture itself knows its time.
      const frame = new VideoFrame(video);
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, frame);
      pictureTime = video.seeking ? null : frame.timestamp / 1e6;
      frame.close();
    } else {
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, video);
      pictureTime = null;
    }
    hasFrame = true;
  };
  let hudUploaded = false;
  const subtitlePlace = new FollowingPlacement();
  const sampler = isFilmedStereo(vr) ? createCentreSampler(gl) : null;

  /** Draws flat things hanging in the room, with whatever texture is bound. */
  const drawQuads = (views: readonly XRViewLike[], quads: readonly HudQuad[]) => {
    gl.enable(gl.BLEND);
    gl.blendFunc(gl.SRC_ALPHA, gl.ONE_MINUS_SRC_ALPHA);
    gl.useProgram(hudProgram);
    gl.bindVertexArray(hudVao);
    for (const view of views) {
      const viewport = targets(view);
      if (!viewport) continue;
      gl.viewport(viewport.x, viewport.y, viewport.width, viewport.height);
      gl.uniformMatrix4fv(
        hudUniforms.viewProjection,
        false,
        multiply4(view.projectionMatrix, view.transform.inverse.matrix),
      );
      for (const { center, right, up, width, height, tint, round } of quads) {
        gl.uniform3fv(hudUniforms.center, center);
        gl.uniform3fv(hudUniforms.right, right);
        gl.uniform3fv(hudUniforms.up, up);
        gl.uniform2f(hudUniforms.size, width, height);
        gl.uniform4fv(hudUniforms.tint, tint);
        gl.uniform1i(hudUniforms.round, round ? 1 : 0);
        gl.drawArrays(gl.TRIANGLES, 0, 6);
      }
    }
    gl.disable(gl.BLEND);
  };

  return {
    /** Where the panel hangs in the room, while it shows. */
    panelPlacement: () => hudPlacement,
    /** The time of the picture taken from the element, on its clock; null when unknown or while it seeks. */
    get pictureTime(): number | null {
      return pictureTime;
    },
    /** The depth of the picture shown from now on. */
    takeDepth(picture: VideoFrame) {
      gl.activeTexture(gl.TEXTURE1);
      gl.bindTexture(gl.TEXTURE_2D, depthTexture);
      // Upload state may be a borrowed context's owner's.
      gl.pixelStorei(gl.UNPACK_FLIP_Y_WEBGL, false);
      gl.pixelStorei(gl.UNPACK_PREMULTIPLY_ALPHA_WEBGL, false);
      gl.pixelStorei(gl.UNPACK_COLORSPACE_CONVERSION_WEBGL, gl.BROWSER_DEFAULT_WEBGL);
      gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, picture);
      gl.activeTexture(gl.TEXTURE0);
    },
    /** `hasDepth` says whether the depth taken belongs to the picture shown, or null without any to use. */
    render(frame: XRFrameLike, pointers: readonly PointerRay[] = [], hasDepth: () => boolean | null = () => null) {
      const pose = frame.getViewerPose(space);
      if (!pose) return;
      // A borrowed context may have any state left from its owner's last draw.
      gl.disable(gl.BLEND);
      gl.disable(gl.DEPTH_TEST);
      gl.disable(gl.CULL_FACE);
      gl.disable(gl.SCISSOR_TEST);
      gl.disable(gl.STENCIL_TEST);
      gl.colorMask(true, true, true, true);
      const smoothPicture = smoothPlayer()?.tick() ?? null;
      const picture = smoothPicture ?? texture;
      const matches = hasDepth();
      timesPictures = matches != null;
      const depth = depthEase.advance(DEPTH_LEVELS[settings.depth].shift, matches, performance.now());
      if (depth.shift > 0) {
        gl.activeTexture(gl.TEXTURE1);
        gl.bindTexture(gl.TEXTURE_2D, depthTexture);
      }
      gl.activeTexture(gl.TEXTURE0);
      gl.bindTexture(gl.TEXTURE_2D, picture);
      const video = element();
      afterFrame.port2.postMessage(null);
      if (!hasFrame && !smoothPicture) {
        for (const view of pose.views) {
          const viewport = targets(view);
          if (!viewport) continue;
          gl.enable(gl.SCISSOR_TEST);
          gl.scissor(viewport.x, viewport.y, viewport.width, viewport.height);
          gl.clearColor(0, 0, 0, 1);
          gl.clear(gl.COLOR_BUFFER_BIT);
          gl.disable(gl.SCISSOR_TEST);
        }
        return;
      }
      // The video faces wherever the viewer looked once they had settled, pitch included.
      if (gaze.settled(pose.views[0])) orientation = gazeOrientation(pose.views[0]);
      orientation ??= LEVEL_ORIENTATION;
      gl.useProgram(program);
      gl.bindVertexArray(vao);
      gl.uniform1f(uniforms.zoom, settings.zoom);
      gl.uniformMatrix3fv(uniforms.orientation, false, orientation);
      if (vr.projection === "flat") {
        // Zoom makes the screen larger; the frame's own aspect ratio shapes it.
        gl.uniform1f(uniforms.screenHalfWidth, Math.tan(FLAT_SCREEN_HALF_ANGLE) * settings.zoom);
        gl.uniform1f(uniforms.aspect, flatEyeAspect(video.videoWidth, video.videoHeight, vr.stereoMode));
        gl.uniform1f(uniforms.shift, depth.shift);
        gl.uniform1f(uniforms.relief, depth.relief);
      }
      // Zoom spreads the lenses' pictures apart as if the lenses were.
      const cameraHalfSpacing = CAMERA_HALF_SPACING * settings.zoom;
      let alignment = NO_ALIGNMENT;
      const level = SHARPNESS_LEVELS[settings.sharpness].amount;
      const sharpen = level == null ? 0 : level + upscaleSharpening(pixelsPerDegree(video, vr, settings.zoom));
      gl.uniform1f(uniforms.sharpen, sharpen);
      if (sampler) {
        const now = performance.now();
        const reading = sampler.collect();
        if (reading?.match) {
          if (reading.calibrating) focus.calibration.add(reading.match, reading.gaze);
          else focus.measured(solveNearness(reading.match, reading.gaze, cameraHalfSpacing));
        }
        if (settings.focus && sampler.due(now)) {
          gl.uniformMatrix3fv(uniforms.orientation, false, LEVEL_ORIENTATION);
          gl.uniform3f(uniforms.eyeOffset, 0, 0, 0);
          gl.uniform1f(uniforms.cameraX, 0);
          gl.uniform1f(uniforms.sharpen, 0);
          // The lenses are measured in the picture as filmed; what is being watched, with their turn taken out.
          const lensGaze = focus.nextCalibrationGaze(video.currentTime);
          const [turnX, turnY, turnZ] = lensGaze ? [0, 0, 0] : zoomedTurn(focus.current.turn, settings.zoom);
          if (lensGaze) gl.uniform1f(uniforms.zoom, 1);
          sampler.start(now, lensGaze ?? headDirection(pose.views, orientation), lensGaze != null, (eye, inverse) => {
            const side = eye === 1 ? 1 : -1;
            gl.uniform3f(uniforms.turn, -side * turnX, -side * turnY, -side * turnZ);
            gl.uniformMatrix4fv(uniforms.inverse, false, inverse);
            gl.uniform1f(uniforms.eye, eye);
            gl.drawArrays(gl.TRIANGLES, 0, 3);
          });
          gl.bindTexture(gl.TEXTURE_2D, picture);
          gl.uniformMatrix3fv(uniforms.orientation, false, orientation);
          gl.uniform1f(uniforms.zoom, settings.zoom);
          gl.uniform1f(uniforms.sharpen, sharpen);
        }
        focus.advance(now);
        if (settings.focus) alignment = focus.current;
      }
      for (const view of pose.views) {
        const viewport = targets(view);
        if (!viewport) continue;
        gl.viewport(viewport.x, viewport.y, viewport.width, viewport.height);
        gl.uniformMatrix4fv(uniforms.inverse, false, inverseViewProjection(view));
        gl.uniform1f(uniforms.eye, view.eye === "right" ? 1 : 0);
        const { nearness } = alignment;
        const turn = zoomedTurn(alignment.turn, settings.zoom);
        const offset = eyeOffset(view, pose.views, orientation);
        const side = view.eye === "right" ? 1 : -1;
        gl.uniform3f(uniforms.eyeOffset, offset[0] * nearness, offset[1] * nearness, offset[2] * nearness);
        gl.uniform1f(uniforms.cameraX, side * cameraHalfSpacing * nearness);
        gl.uniform3f(uniforms.turn, -side * turn[0], -side * turn[1], -side * turn[2]);
        gl.drawArrays(gl.TRIANGLES, 0, 3);
      }

      const words = subtitles.text;
      if (words) {
        gl.bindTexture(gl.TEXTURE_2D, subtitleTexture);
        if (subtitles.redraw(words)) {
          gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, subtitles.canvas);
        }
        const place = subtitlePlace.follow(pose.views[0], performance.now());
        const size = { width: SUBTITLE_WORLD_WIDTH, height: SUBTITLE_WORLD_HEIGHT };
        drawQuads(pose.views, [{ ...place, ...size, tint: NO_TINT, round: false }]);
      } else {
        subtitlePlace.reset();
      }
      if (hud.visible) {
        // Place the panel where the viewer is looking when it appears; it then stays there.
        hudPlacement ??= placeHud(pose.views[0]);
        const changed = hud.update();
        gl.bindTexture(gl.TEXTURE_2D, hudTexture);
        if (changed || !hudUploaded) {
          gl.texImage2D(gl.TEXTURE_2D, 0, gl.RGBA, gl.RGBA, gl.UNSIGNED_BYTE, hud.canvas);
          hudUploaded = true;
        }
        drawQuads(pose.views, [
          { ...hudPlacement, width: HUD_WORLD_WIDTH, height: HUD_WORLD_HEIGHT, tint: NO_TINT, round: false },
          ...pointers.flatMap((ray) => pointerQuads(ray, hudPlacement!, pose.views[0])),
        ]);
      } else {
        hudPlacement = null;
      }
      gl.bindVertexArray(null);
    },
    gl,
    /** Aim the video at the current gaze on the next frame. */
    recenter() {
      gaze.recaptureNow();
      hudPlacement = null; // the panel comes along
    },
    dispose() {
      disposed = true;
      afterFrame.port1.close();
      sampler?.dispose();
      if (ownFramebuffer) gl.deleteFramebuffer(ownFramebuffer);
      gl.deleteTexture(texture);
      gl.deleteTexture(hudTexture);
      gl.deleteTexture(subtitleTexture);
      gl.deleteTexture(depthTexture);
      gl.deleteBuffer(buffer);
      gl.deleteBuffer(hudBuffer);
      gl.deleteVertexArray(vao);
      gl.deleteVertexArray(hudVao);
      gl.deleteProgram(program);
      gl.deleteProgram(hudProgram);
    },
  };
}

const DEPTH_EASE_MS = 300;

/**
 * Brings depth in without a jolt. The screen glides to its new distance; the picture's relief rises on it, and
 * goes at once when the depth no longer belongs to the picture, as after a seek. Exported for tests.
 */
export class DepthEase {
  private shift = 0;
  private relief = 0;
  private at: number | null = null;

  /** `matches` is whether the depth belongs to the picture, or null when the video has none in use. */
  advance(wanted: number, matches: boolean | null, now: number): { shift: number; relief: number } {
    const passed = Math.max(0, now - (this.at ?? now));
    this.at = now;
    const target = matches == null ? 0 : wanted;
    this.shift += (target - this.shift) * (1 - Math.exp(-passed / DEPTH_EASE_MS));
    if (Math.abs(target - this.shift) < 1e-5) this.shift = target;
    this.relief = matches ? Math.min(1, this.relief + passed / DEPTH_EASE_MS) : 0;
    return { shift: this.shift, relief: this.relief };
  }
}

/** How many of the video's pixels one eye gets for each degree of view, side to side. */
function pixelsPerDegree(video: HTMLVideoElement, vr: VrDescriptor, zoom: number): number {
  const width = vr.stereoMode === "sideBySide" ? video.videoWidth / 2 : video.videoWidth;
  const degrees = vr.projection === "flat" ? (2 * FLAT_SCREEN_HALF_ANGLE * 180) / Math.PI : vr.fieldOfView;
  return width / (degrees * zoom);
}

/**
 * How much sharpening makes up for a video with fewer pixels than the headset shows. Measured against 8K
 * originals: it brings a 4K video's fine detail back to about the original's, and leaves 8K alone.
 * Exported for tests.
 */
export function upscaleSharpening(pixelsPerDegree: number): number {
  return Math.min(0.5, Math.max(0, (20 - pixelsPerDegree) * 0.035));
}

const NO_TINT = new Float32Array([0, 0, 0, 0]);
const RAY_TINT = new Float32Array([0.54, 0.71, 1, 0.55]);
const DOT_TINT = new Float32Array([1, 1, 1, 0.95]);

interface HudQuad extends HudPlacement {
  width: number;
  height: number;
  tint: Float32Array<ArrayBuffer>;
  round: boolean;
}

function createPictureTexture(gl: WebGL2RenderingContext): WebGLTexture {
  const texture = gl.createTexture();
  gl.bindTexture(gl.TEXTURE_2D, texture);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MIN_FILTER, gl.LINEAR);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_MAG_FILTER, gl.LINEAR);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_S, gl.CLAMP_TO_EDGE);
  gl.texParameteri(gl.TEXTURE_2D, gl.TEXTURE_WRAP_T, gl.CLAMP_TO_EDGE);
  return texture;
}

/** A controller's ray as a thin ribbon turned towards the viewer, and a dot where it meets the panel. */
function pointerQuads({ from, to, lands }: PointerRay, placement: HudPlacement, view: XRViewLike) {
  const ray = [to[0] - from[0], to[1] - from[1], to[2] - from[2]];
  const length = Math.hypot(...ray) || 1;
  const right = Float32Array.from(ray, (v) => v / length);
  const center = Float32Array.from(ray, (v, axis) => from[axis] + v / 2);
  const eye = eyePosition(view);
  const toEye = [eye[0] - center[0], eye[1] - center[1], eye[2] - center[2]];
  const across = [
    toEye[1] * right[2] - toEye[2] * right[1],
    toEye[2] * right[0] - toEye[0] * right[2],
    toEye[0] * right[1] - toEye[1] * right[0],
  ];
  const size = Math.hypot(...across) || 1;
  const up = Float32Array.from(across, (v) => v / size);
  const quads: HudQuad[] = [{ center, right, up, width: length, height: 0.004, tint: RAY_TINT, round: false }];
  if (lands) {
    const dot = { ...placement, center: Float32Array.from(to), width: 0.022, height: 0.022 };
    quads.push({ ...dot, tint: DOT_TINT, round: true });
  }
  return quads;
}

/** No rotation: the video's centre straight ahead in the reference space, horizon level. */
const LEVEL_ORIENTATION = new Float32Array([1, 0, 0, 0, 1, 0, 0, 0, 1]);

// The gaze counts as settled once it has moved less than this for this long.
const GAZE_SETTLE_DEGREES = 3;
const GAZE_SETTLE_MS = 700;
// Give up waiting and take whatever the gaze is after this long.
const GAZE_SETTLE_TIMEOUT_MS = 6000;

/**
 * Decides when to read the viewer's gaze for aiming the video: after the head has held still for a
 * moment, or after a timeout, and again on request. Exported for tests.
 */
export class GazeSettler {
  private lastForward: number[] | null = null;
  private steadySince = 0;
  private startedAt: number | null = null;
  private done = false;
  private forced = false;

  /** Take the next frame's gaze regardless of movement. */
  recaptureNow() {
    this.forced = true;
  }

  /** Whether this frame's gaze should become the video's centre. */
  settled(view: Pick<XRViewLike, "transform">, now = performance.now()): boolean {
    if (this.forced) {
      this.forced = false;
      this.done = true;
      this.lastForward = null;
      return true;
    }
    if (this.done) return false;
    const m = view.transform.inverse.matrix;
    const forward = [-m[2], -m[6], -m[10]];
    this.startedAt ??= now;
    if (this.lastForward) {
      const dot = Math.max(
        -1,
        Math.min(
          1,
          forward[0] * this.lastForward[0] + forward[1] * this.lastForward[1] + forward[2] * this.lastForward[2],
        ),
      );
      const moved = (Math.acos(dot) * 180) / Math.PI;
      if (moved > GAZE_SETTLE_DEGREES) this.steadySince = now;
    } else {
      this.steadySince = now;
    }
    this.lastForward = forward;
    if (now - this.steadySince >= GAZE_SETTLE_MS || now - this.startedAt >= GAZE_SETTLE_TIMEOUT_MS) {
      this.done = true;
      return true;
    }
    return false;
  }
}

/**
 * The rotation that takes world directions into the video's frame, so that the video's centre lies
 * along the viewer's gaze (yaw and pitch, never roll) at the moment it is captured. Column-major
 * 3×3. Exported for tests. Looking straight up or down keeps only the yaw.
 */
export function gazeOrientation(view: Pick<XRViewLike, "transform">): Float32Array {
  const m = view.transform.inverse.matrix;
  // The eye looks down -z in eye space; that direction in world space is minus the third row of R.
  const forward = [-m[2], -m[6], -m[10]];
  const length = Math.hypot(forward[0], forward[1], forward[2]) || 1;
  const f = forward.map((component) => component / length);
  // right = f × up, level with the floor; degenerate when looking straight up or down.
  let right = [-f[2], 0, f[0]];
  const rightLength = Math.hypot(right[0], right[2]);
  if (rightLength < 1e-3) {
    // Fall back to the eye's own right axis, flattened.
    right = [m[0], 0, m[8]];
    const fallback = Math.hypot(right[0], right[2]) || 1;
    right = [right[0] / fallback, 0, right[2] / fallback];
  } else {
    right = [right[0] / rightLength, 0, right[2] / rightLength];
  }
  // up = right × f
  const up = [right[1] * f[2] - right[2] * f[1], right[2] * f[0] - right[0] * f[2], right[0] * f[1] - right[1] * f[0]];
  // Q has columns [right, up, -f] (video axes in world space); we want Q^T, whose columns are Q's rows.
  return new Float32Array([right[0], up[0], -f[0], right[1], up[1], -f[1], right[2], up[2], -f[2]]);
}

export interface HudPlacement {
  center: Float32Array;
  right: Float32Array;
  up: Float32Array;
}

/**
 * A spot ahead of and just below the viewer's current gaze, pitch included, facing them. Exported
 * for tests. The view matrix maps world to eye space; its rotation rows give the eye axes in world
 * space and its translation gives the eye position.
 */
export function placeHud(view: Pick<XRViewLike, "transform">, drop = HUD_DROP): HudPlacement {
  const m = view.transform.inverse.matrix;
  // Eye position: -R^T t.
  const eye = [
    -(m[0] * m[12] + m[1] * m[13] + m[2] * m[14]),
    -(m[4] * m[12] + m[5] * m[13] + m[6] * m[14]),
    -(m[8] * m[12] + m[9] * m[13] + m[10] * m[14]),
  ];
  // The gaze frame: forward along the gaze, right level with the floor, up perpendicular to both.
  const q = gazeOrientation(view);
  // gazeOrientation returns Q^T column-major, so Q's columns are its rows: right, up, -forward.
  const right = [q[0], q[3], q[6]];
  const up = [q[1], q[4], q[7]];
  const forward = [-q[2], -q[5], -q[8]];
  return {
    center: new Float32Array([
      eye[0] + forward[0] * HUD_DISTANCE - up[0] * drop,
      eye[1] + forward[1] * HUD_DISTANCE - up[1] * drop,
      eye[2] + forward[2] * HUD_DISTANCE - up[2] * drop,
    ]),
    right: new Float32Array(right),
    up: new Float32Array(up),
  };
}

const SUBTITLE_WORLD_WIDTH = 1.3;
const SUBTITLE_WORLD_HEIGHT = (SUBTITLE_WORLD_WIDTH * SUBTITLE_HEIGHT) / SUBTITLE_WIDTH;
// Subtitles stay put while the viewer looks around a little, and come along when they look elsewhere.
const FOLLOW_BEYOND_M = 0.55;
const FOLLOWED_M = 0.03;
const FOLLOW_EASE_MS = 180;

/** A place ahead of the viewer that comes along when they turn away from it. Exported for tests. */
export class FollowingPlacement {
  private center: Float32Array | null = null;
  private following = false;
  private at = 0;

  follow(view: Pick<XRViewLike, "transform">, now: number): HudPlacement {
    const wanted = placeHud(view, SUBTITLE_DROP);
    const center = this.center ?? wanted.center;
    const away = Math.hypot(...wanted.center.map((value, axis) => value - center[axis]));
    if (away > FOLLOW_BEYOND_M) this.following = true;
    else if (away < FOLLOWED_M) this.following = false;
    const share = this.following ? 1 - Math.exp(-(now - this.at) / FOLLOW_EASE_MS) : 0;
    this.at = now;
    this.center = center.map((value, axis) => value + (wanted.center[axis] - value) * share);
    return { ...wanted, center: this.center };
  }

  /** The next one starts right ahead. */
  reset() {
    this.center = null;
    this.following = false;
  }
}

function linkProgram(gl: WebGL2RenderingContext, vertexSource: string, fragmentSource: string) {
  const compile = (type: number, source: string) => {
    const shader = gl.createShader(type)!;
    gl.shaderSource(shader, source);
    gl.compileShader(shader);
    if (!gl.getShaderParameter(shader, gl.COMPILE_STATUS))
      throw new Error(gl.getShaderInfoLog(shader) ?? "shader error");
    return shader;
  };
  const program = gl.createProgram()!;
  gl.attachShader(program, compile(gl.VERTEX_SHADER, vertexSource));
  gl.attachShader(program, compile(gl.FRAGMENT_SHADER, fragmentSource));
  gl.linkProgram(program);
  if (!gl.getProgramParameter(program, gl.LINK_STATUS)) throw new Error(gl.getProgramInfoLog(program) ?? "link error");
  return program;
}

/** inverse(projection * view) with the view's translation dropped, column-major. Exported for tests. */
export function inverseViewProjection(view: Pick<XRViewLike, "projectionMatrix" | "transform">): Float32Array {
  const rotation = Float32Array.from(view.transform.inverse.matrix);
  rotation[12] = rotation[13] = rotation[14] = 0;
  return invert4(multiply4(view.projectionMatrix, rotation));
}

function multiply4(a: ArrayLike<number>, b: ArrayLike<number>): Float32Array {
  const out = new Float32Array(16);
  for (let column = 0; column < 4; column++)
    for (let row = 0; row < 4; row++) {
      let sum = 0;
      for (let k = 0; k < 4; k++) sum += a[k * 4 + row] * b[column * 4 + k];
      out[column * 4 + row] = sum;
    }
  return out;
}

function invert4(m: ArrayLike<number>): Float32Array {
  const [a00, a01, a02, a03, a10, a11, a12, a13, a20, a21, a22, a23, a30, a31, a32, a33] = Array.from(m);
  const b00 = a00 * a11 - a01 * a10;
  const b01 = a00 * a12 - a02 * a10;
  const b02 = a00 * a13 - a03 * a10;
  const b03 = a01 * a12 - a02 * a11;
  const b04 = a01 * a13 - a03 * a11;
  const b05 = a02 * a13 - a03 * a12;
  const b06 = a20 * a31 - a21 * a30;
  const b07 = a20 * a32 - a22 * a30;
  const b08 = a20 * a33 - a23 * a30;
  const b09 = a21 * a32 - a22 * a31;
  const b10 = a21 * a33 - a23 * a31;
  const b11 = a22 * a33 - a23 * a32;
  const det = b00 * b11 - b01 * b10 + b02 * b09 + b03 * b08 - b04 * b07 + b05 * b06;
  const inv = det === 0 ? 0 : 1 / det;
  return new Float32Array([
    (a11 * b11 - a12 * b10 + a13 * b09) * inv,
    (a02 * b10 - a01 * b11 - a03 * b09) * inv,
    (a31 * b05 - a32 * b04 + a33 * b03) * inv,
    (a22 * b04 - a21 * b05 - a23 * b03) * inv,
    (a12 * b08 - a10 * b11 - a13 * b07) * inv,
    (a00 * b11 - a02 * b08 + a03 * b07) * inv,
    (a32 * b02 - a30 * b05 - a33 * b01) * inv,
    (a20 * b05 - a22 * b02 + a23 * b01) * inv,
    (a10 * b10 - a11 * b08 + a13 * b06) * inv,
    (a01 * b08 - a00 * b10 - a03 * b06) * inv,
    (a30 * b04 - a31 * b02 + a33 * b00) * inv,
    (a21 * b02 - a20 * b04 - a23 * b00) * inv,
    (a11 * b07 - a10 * b09 - a12 * b06) * inv,
    (a00 * b09 - a01 * b07 + a02 * b06) * inv,
    (a31 * b01 - a30 * b03 - a32 * b00) * inv,
    (a20 * b03 - a21 * b01 + a22 * b00) * inv,
  ]);
}
