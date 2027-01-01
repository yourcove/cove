/**
 * The video list as a wall in the headset: the same page of the same list the browser shows, as a
 * curved grid of cards. Move around with the thumbstick or by pointing; the focused card plays its
 * preview; the trigger opens it. Opening a card takes the browser to the video's page and hands the
 * session to its player, which draws into this wall's renderer from inside this wall's frame loop;
 * back in the video returns to the wall and brings the browser back to the list. Holding the trigger puts
 * the wall in front of the viewer again, and the Move button drags it to where they want it.
 *
 * Loaded on demand, since three.js is the only reason this file is heavy.
 */
import * as THREE from "three";
import type { Video } from "../api/types";
import { navigateToUrl } from "../router/location";
import { mediaCacheRevision } from "../api/mediaCacheRevisions";
import {
  cancelSessionHandoff,
  formatVrLayout,
  GazeSettler,
  offerSessionHandoff,
  requestImmersiveSession,
  type SessionPresenter,
  type SessionReturnReason,
} from "./immersiveVideo";
import {
  nextFilterChoice,
  vrListChoices,
  WALL_FILTERS,
  WALL_SORTS,
  wallSort,
  withWallFilters,
  type VrListChoice,
  type VrListSource,
  type WallFilterChoice,
} from "./vrListRegistry";

// Layout, in metres. Everything sits on a cylinder around the viewer so it faces them at the same distance.
const RADIUS = 2.6;
const GAP = 0.05;
// Cards keep a 16:9 cover with a band under it for the title, details and performers.
const BAND_RATIO = 0.15 / 0.66;
const COVER_RATIO = 9 / 16;
// The rows sit around this height, unless they need the room down to GRID_TOP - GRID_HEIGHT.
const GRID_CENTRE_Y = -0.02;
const GRID_TOP = 0.87;
const GRID_HEIGHT = 2.05;

/** How many videos a page can hold, and how wide a card can be, in metres. */
const PAGE_COUNTS = [8, 12, 18, 24, 32, 40, 60];
const DEFAULT_COUNT = 3;
export const CARD_SIZES = [
  { label: "XS", width: 0.4 },
  { label: "S", width: 0.5 },
  { label: "M", width: 0.65 },
  { label: "L", width: 0.8 },
  { label: "XL", width: 1 },
] as const;
const DEFAULT_SIZE = 2;
// The wall gets more rows once it would be wider than this, and wraps further around the viewer only
// when there is no room for another row. It stops where they would have to turn right around.
const EASY_ARC = (130 * Math.PI) / 180;
const WIDEST_ARC = (240 * Math.PI) / 180;
// The first card to get the focus is at most this far to the left, so that it is in view.
const FIRST_FOCUS_ANGLE = -(50 * Math.PI) / 180;

interface Grid {
  columns: number;
  rows: number;
  /** How many of the wanted cards there is room for. */
  count: number;
}

/** How to arrange cards of this width on a wall this far away. Exported for tests. */
export function gridFor(wanted: number, cardWidth: number, radius: number): Grid {
  const mostRows = Math.max(1, Math.floor((GRID_HEIGHT + GAP) / (cardHeightFor(cardWidth) + GAP)));
  const columnsWithin = (arc: number) => Math.max(1, Math.floor((arc * radius) / (cardWidth + GAP)));
  let rows = Math.min(2, mostRows);
  while (rows < mostRows && Math.ceil(wanted / rows) > columnsWithin(EASY_ARC)) rows++;
  const columns = Math.min(columnsWithin(WIDEST_ARC), Math.ceil(wanted / rows));
  return { columns, rows, count: Math.min(wanted, columns * rows) };
}

function cardHeightFor(width: number): number {
  return width * (COVER_RATIO + BAND_RATIO);
}

// How far the wall hangs above eye level, and how much further away than RADIUS; the viewer can move both.
// Lower than eye level by default, since looking slightly down is what stays comfortable.
const DEFAULT_HEIGHT = -0.35;
const HEIGHT_LIMITS = [-1.4, 0.8] as const;
const DISTANCE_LIMITS = [-1.4, 2.5] as const;
// Metres per second at which a fully pushed stick moves the wall while it is held.
const DISTANCE_SPEED = 1.2;
const DISTANCE_STEP = 0.2;
// A button that moves the wall slides out from under the pointer. Until the controller turns this far,
// pulling the trigger again presses the same button, not whatever is now behind it.
const REPEAT_WITHIN = Math.cos((3 * Math.PI) / 180);
// Hold the trigger this long to recentre, as in a video.
const RECENTRE_HOLD_MS = 700;
// Looking up or down more than this while recentring means lying back, so the wall tilts along.
const RECLINED = (25 * Math.PI) / 180;
const FLOOR_BELOW_EYES = 1.5;
const TOOLBAR_Y = 1.0;
const TOOLBAR_ROW = 0.16;
const HEADER_Y = 1.5;
const BUTTON_HEIGHT = 0.12;
const FOCUS_SCALE = 1.06;
const FOCUS_RING = 0.03;
// Rest on a card this long before its preview clip starts playing on it.
const PREVIEW_DELAY_MS = 350;
// Thumbstick: deflection that counts as a move, and how often a held stick repeats.
const STICK_THRESHOLD = 0.6;
const STICK_REPEAT_MS = 320;
// How long an offered session waits for the video page before the wall takes over again.
const HANDOFF_TIMEOUT_MS = 10_000;

// Canvas texture size per card. 512 wide is sharp at these sizes on current headsets without costing much memory.
const TEXTURE_WIDTH = 512;
const TEXTURE_HEIGHT = Math.round(TEXTURE_WIDTH * (COVER_RATIO + BAND_RATIO));
const COVER_PX = Math.round(TEXTURE_WIDTH * COVER_RATIO);

// xr-standard gamepad: 5 is B/Y, 4 is A/X, 3 is the thumbstick click. B or the stick click leaves;
// A opens the focused card like the trigger. Never the grip: on the Valve Index it reads as pressed
// while the controller is simply held.
const BACK_BUTTONS = [5, 3];
const OPEN_BUTTON = 4;

const STEREO_CARDS_KEY = "cove.vr.wall.stereo";
const SHOWING_KEY = "cove.vr.wall.showing";
/** What "all videos" was remembered as before there were more choices. */
const SHOW_FLAT_KEY = "cove.vr.wall.flat";
const COUNT_KEY = "cove.vr.wall.items";
const CARD_SIZE_KEY = "cove.vr.wall.card";
const HEIGHT_KEY = "cove.vr.wall.height";
const DISTANCE_KEY = "cove.vr.wall.distance";

type Action =
  | { kind: "video"; video: Video }
  | { kind: "page"; delta: number }
  | { kind: "stereo" }
  | { kind: "showing" }
  | { kind: "sort" }
  | { kind: "filter"; key: keyof WallFilterChoice }
  | { kind: "items"; delta: number }
  | { kind: "size"; delta: number }
  | { kind: "distance"; delta: number }
  | { kind: "move" };

type SelectEvent = "selectstart" | "select" | "selectend";

type Plane = THREE.Mesh<THREE.PlaneGeometry, THREE.MeshBasicMaterial>;

/** Anything the pointer or the stick can land on: a card or a toolbar button. */
interface Widget {
  mesh: Plane;
  action: Action;
  /** Where it is on the wall: metres along it from the middle, and height. */
  along: number;
  y: number;
  ring: Plane;
  /** The plane a card's preview clip plays on, made when the card is first focused. */
  preview: Plane | null;
  dispose: () => void;
}

export interface VrWallHooks {
  /** Bring the browser to a video's page. */
  navigate: (target: { page: string; id?: number }) => void;
  /** The session ended, whichever side ended it. */
  onEnd: () => void;
  onError: (message: string) => void;
  /** The headset went to a video (the browser is on its page) or came back to the wall. */
  onStateChange: (state: WallState) => void;
}

export type WallState = "browsing" | "watching";

// One wall at a time. It outlives the list page so the browser can show a video's page while the
// headset stays in the session, and so the page can pick the wall up again when it comes back.
let activeWall: VrWall | null = null;

export function getActiveWall(): VrWall | null {
  return activeWall;
}

function setActiveWall(wall: VrWall | null) {
  activeWall = wall;
}

// One renderer for every wall session on the page. A fresh WebGL context per session leaves desktop
// Chrome unable to start a second immersive session until the page is reloaded.
let sharedRenderer: THREE.WebGLRenderer | null = null;

function getRenderer(): THREE.WebGLRenderer {
  if (sharedRenderer) return sharedRenderer;
  const renderer = new THREE.WebGLRenderer({ antialias: true, alpha: false });
  renderer.xr.enabled = true;
  renderer.xr.setReferenceSpaceType("local");
  renderer.setPixelRatio(1);
  sharedRenderer = renderer;
  return renderer;
}

/**
 * Runs `setSession` with `createProjectionLayer` hidden when the session was not granted "layers".
 * three.js draws into a projection layer whenever that method exists, and offers no option to turn this
 * off. Desktop Chrome has the method even where SteamVR does not grant the feature, and the headset then
 * never gets a frame. Without the method three.js uses an XRWebGLLayer. Exported for tests.
 */
export async function withGrantedLayersOnly(session: object, setSession: () => Promise<void>): Promise<void> {
  const prototype = (globalThis as { XRWebGLBinding?: { prototype: object } }).XRWebGLBinding?.prototype;
  const method = prototype && Object.getOwnPropertyDescriptor(prototype, "createProjectionLayer");
  const granted = (session as { enabledFeatures?: readonly string[] }).enabledFeatures?.includes("layers") ?? false;
  if (!prototype || !method || granted) return setSession();
  Reflect.deleteProperty(prototype, "createProjectionLayer");
  try {
    await setSession();
  } finally {
    Object.defineProperty(prototype, "createProjectionLayer", method);
  }
}

// ---- Theme: the same colours as the page, read from Cove's CSS variables -------------------------------------

interface Theme {
  background: string;
  card: string;
  border: string;
  foreground: string;
  secondary: string;
  muted: string;
  accent: string;
}

function readTheme(): Theme {
  const style = getComputedStyle(document.documentElement);
  const read = (name: string, fallback: string) => style.getPropertyValue(name).trim() || fallback;
  return {
    background: read("--color-background", "#16181d"),
    card: read("--color-card", "#1e2028"),
    border: read("--color-border", "#2a2d38"),
    foreground: read("--color-foreground", "#e8eaf0"),
    secondary: read("--color-secondary", "#9ea3b0"),
    muted: read("--color-muted", "#6b7085"),
    accent: read("--color-accent", "#4f8ff7"),
  };
}

function readText(key: string): string | null {
  try {
    return localStorage.getItem(key);
  } catch {
    return null;
  }
}

function readFlag(key: string, fallback: boolean): boolean {
  try {
    const value = localStorage.getItem(key);
    return value == null ? fallback : value === "1";
  } catch {
    return fallback;
  }
}

function writeFlag(key: string, value: boolean) {
  try {
    localStorage.setItem(key, value ? "1" : "0");
  } catch {
    // The choice still applies to this session.
  }
}

/** The index of the stored choice in `choices`. */
function readChoice(key: string, choices: readonly (string | number)[], fallback: number): number {
  try {
    const index = choices.map(String).indexOf(localStorage.getItem(key) ?? "");
    return index >= 0 ? index : fallback;
  } catch {
    return fallback;
  }
}

function readMetres(key: string, fallback: number, [low, high]: readonly [number, number]): number {
  try {
    const stored = localStorage.getItem(key);
    const value = stored == null ? NaN : Number(stored);
    return Number.isFinite(value) ? clamp(value, low, high) : fallback;
  } catch {
    return fallback;
  }
}

function clamp(value: number, low: number, high: number): number {
  return Math.min(high, Math.max(low, value));
}

/**
 * Where to put the wall for a viewer whose head has this pose: their position and heading, and with
 * `reclining` also their pitch when they are clearly lying back. Angles in radians, `yaw` to the left and
 * `pitch` up, as three.js turns things. Exported for tests.
 */
export function placementFor(head: ArrayLike<number>, reclining: boolean) {
  const forward = [-head[8]!, -head[9]!, -head[10]!] as const;
  const pitch = Math.asin(clamp(forward[1], -1, 1));
  return {
    position: [head[12]!, head[13]!, head[14]!] as const,
    yaw: Math.atan2(-forward[0], -forward[2]),
    pitch: reclining && Math.abs(pitch) > RECLINED ? pitch : 0,
  };
}

/** The wall while a controller drags it: what it was when the drag began, and where the controller aimed. */
interface WallDrag {
  controller: THREE.XRTargetRaySpace;
  turn: THREE.Quaternion;
  height: number;
  aim: WallAim;
}

interface WallAim {
  heading: number;
  /** Rise per metre away. */
  slope: number;
}

export class VrWall {
  private readonly renderer = getRenderer();
  private readonly theme = readTheme();
  private readonly scene = new THREE.Scene();
  private readonly camera = new THREE.PerspectiveCamera(70, 1, 0.05, 100);
  /** Sits at the viewer's head, turned the way they faced when the wall was last put in front of them. */
  private readonly anchor = new THREE.Group();
  /** Everything on the wall, at the height the viewer chose. */
  private readonly wall = new THREE.Group();
  private readonly floorRing: THREE.Object3D;
  private readonly raycaster = new THREE.Raycaster();
  private readonly controllers: THREE.XRTargetRaySpace[] = [];
  private readonly controllerListeners: {
    controller: THREE.XRTargetRaySpace;
    type: SelectEvent;
    listener: () => void;
  }[] = [];
  private readonly exitHeld = new Set<string>();
  private readonly openHeld = new Set<string>();
  private readonly stickMovedAt = new Map<string, number>();
  private readonly describedSources = new WeakSet<object>();
  private readonly previewVideo = document.createElement("video");
  private previewTextures: { left: THREE.VideoTexture; right: THREE.VideoTexture } | null = null;
  private previewWidget: Widget | null = null;
  private previewTimer: number | null = null;
  private videos: Video[] = [];
  private cards: Widget[] = [];
  private toolbar: Widget[] = [];
  private focused: Widget | null = null;
  private header: Plane | null = null;
  private page: number;
  /** The browser page we last asked for, so its echo is not taken for the user paging in the browser. */
  private announcedBrowserPage: number | null = null;
  private totalCount = 0;
  private stereoCards = readFlag(STEREO_CARDS_KEY, true);
  /** The id of one of {@link vrListChoices}. */
  private showingId = readText(SHOWING_KEY) ?? (readFlag(SHOW_FLAT_KEY, false) ? "all" : "vr");
  /** All at "any" each time, so that a forgotten filter never hides videos. */
  private filters: WallFilterChoice = {};
  /** Where in {@link WALL_SORTS} the order is; null for the browser's. */
  private sortIndex: number | null = null;
  private sortSeed = 0;
  private countIndex = readChoice(COUNT_KEY, PAGE_COUNTS, DEFAULT_COUNT);
  private sizeIndex = readChoice(
    CARD_SIZE_KEY,
    CARD_SIZES.map((size) => size.label),
    DEFAULT_SIZE,
  );
  private hasBackButton = false;
  private height = readMetres(HEIGHT_KEY, DEFAULT_HEIGHT, HEIGHT_LIMITS);
  private distance = readMetres(DISTANCE_KEY, 0, DISTANCE_LIMITS);
  private grid = this.fittingGrid();
  /** Puts the wall in front of the viewer once the headset is on and still. */
  private readonly gaze = new GazeSettler();
  private placed = false;
  /** The viewer has begun to use the wall, so it must no longer move by itself. */
  private used = false;
  private recentreWanted = false;
  private triggerHeld: { controller: THREE.XRTargetRaySpace; since: number; recentred: boolean } | null = null;
  private drag: WallDrag | null = null;
  private repeat: { action: Action; aims: Map<THREE.XRTargetRaySpace, THREE.Vector3> } | null = null;
  private lastFrameAt = 0;
  private session: XRSession | null = null;
  private loading = false;
  /** Counts page loads, so that only the latest one is shown. */
  private loads = 0;
  private disposed = false;
  private stateValue: WallState = "browsing";
  private hooks: VrWallHooks;
  /** While a video page borrows the session, it draws the video from inside our frame loop. */
  private frameRenderer: ((frame: object) => void) | null = null;

  constructor(
    private source: VrListSource,
    /** The list page's path and query, so leaving a video brings the browser back to it. */
    private returnUrl: string,
    hooks: VrWallHooks,
  ) {
    this.hooks = hooks;
    this.page = wallPageFor(source, this.pageSize);
    this.scene.background = new THREE.Color(this.theme.background);
    this.floorRing = createFloorRing(this.theme.border);
    this.anchor.add(this.wall);
    this.scene.add(this.anchor, this.floorRing);
    this.placeWall();

    this.previewVideo.muted = true;
    this.previewVideo.loop = true;
    this.previewVideo.playsInline = true;
    this.previewVideo.preload = "auto";
    this.previewVideo.addEventListener("loadedmetadata", () => this.onPreviewReady());
    this.previewVideo.addEventListener("error", () => {
      // No clip yet (Cove makes them in the generate job, never on request): the card keeps its still.
      this.previewWidget = null;
    });

    for (const index of [0, 1]) {
      const controller = this.renderer.xr.getController(index);
      controller.clear();
      controller.add(createPointerRay(this.theme.accent));
      const listeners: Record<SelectEvent, () => void> = {
        selectstart: () => this.onSelectStart(controller),
        select: () => this.onSelect(controller),
        selectend: () => this.onSelectEnd(controller),
      };
      for (const type of ["selectstart", "select", "selectend"] as const) {
        controller.addEventListener(type, listeners[type]);
        this.controllerListeners.push({ controller, type, listener: listeners[type] });
      }
      this.scene.add(controller);
      this.controllers.push(controller);
    }
  }

  get state(): WallState {
    return this.stateValue;
  }

  private get radius(): number {
    return RADIUS + this.distance;
  }

  private get cardWidth(): number {
    return CARD_SIZES[this.sizeIndex]!.width;
  }

  /** Cards per wall page: as many as were asked for and fit. */
  private get pageSize(): number {
    return this.grid.count;
  }

  private fittingGrid(): Grid {
    return gridFor(PAGE_COUNTS[this.countIndex]!, this.cardWidth, this.radius);
  }

  /** Lets a newly mounted list page receive this wall's events and become where "back" leads. */
  attachPage(hooks: VrWallHooks, url: string) {
    this.hooks = hooks;
    this.returnUrl = url;
  }

  /**
   * The browser's list changed: a different list, page or filters, or a different list page
   * altogether. A new list reloads from its start; the browser paging by itself jumps the wall to the
   * wall page holding that browser page's first item; our own page announcements are ignored.
   */
  setSource(source: VrListSource, url?: string) {
    const previous = this.source;
    this.source = source;
    if (url) this.returnUrl = url;
    if (source.key !== previous.key) {
      this.announcedBrowserPage = null;
      this.page = wallPageFor(source, this.pageSize);
      void this.loadPage(this.page, false);
      return;
    }
    if (source.page !== previous.page && source.page !== this.announcedBrowserPage) {
      const target = wallPageFor(source, this.pageSize);
      if (target !== this.page) {
        this.page = target;
        void this.loadPage(this.page, false);
      }
    }
  }

  /**
   * Shows the wall. Pass a live session to take one over (a video page handing back the session it
   * started); otherwise a new one is requested, which must happen from a click.
   */
  async start(existingSession?: object): Promise<void> {
    if (activeWall && activeWall !== this) await activeWall.end();
    setActiveWall(this);
    const session = (existingSession ?? (await requestImmersiveSession())) as XRSession;
    this.session = session;
    session.addEventListener("end", () => this.dispose());
    await withGrantedLayersOnly(session, () => this.renderer.xr.setSession(session));
    connectExistingControllers(session);
    this.renderer.setAnimationLoop(this.renderFrame);
    this.buildToolbar();
    await this.loadPage(this.page, false);
  }

  async end(): Promise<void> {
    cancelSessionHandoff();
    await this.session?.end().catch(() => {});
    this.dispose();
  }

  // ---- Frame loop and input -----------------------------------------------------------------------------------

  private readonly renderFrame = (_time: number, frame?: XRFrame) => {
    if (this.frameRenderer) {
      // The video page paints into our layer with our context; our own scene stays out of the way.
      if (frame) this.frameRenderer(frame);
      this.renderer.resetState();
      return;
    }
    const now = performance.now();
    const passed = Math.min(100, now - this.lastFrameAt) / 1000;
    this.lastFrameAt = now;
    this.pollButtons();
    if (this.disposed) return;
    if (this.triggerHeld && !this.triggerHeld.recentred && now - this.triggerHeld.since >= RECENTRE_HOLD_MS) {
      this.triggerHeld.recentred = true;
      this.recentreWanted = true;
    }
    if (frame) this.followHead(frame);
    if (this.drag) {
      this.dragWall(this.drag, passed);
    } else {
      this.pollStick();
      this.pollPointer();
    }
    this.renderer.render(this.scene, this.camera);
  };

  // ---- Where the wall is ----------------------------------------------------------------------------------------

  /** Puts the wall in front of the viewer at the start, and whenever they ask for it. */
  private followHead(frame: XRFrame) {
    const space = this.renderer.xr.getReferenceSpace();
    const pose = space && frame.getViewerPose(space);
    const view = pose?.views[0];
    if (!pose || !view) return;
    const settled = this.gaze.settled(view) && !this.used;
    if (this.placed && !settled && !this.recentreWanted) return;
    const { position, yaw, pitch } = placementFor(pose.transform.matrix, this.recentreWanted);
    this.anchor.position.set(...position);
    this.anchor.rotation.set(pitch, yaw, 0, "YXZ");
    this.floorRing.position.set(position[0], position[1] - FLOOR_BELOW_EYES, position[2]);
    this.placed = true;
    this.recentreWanted = false;
  }

  private placeWall() {
    this.wall.position.y = this.height;
    this.arrangeCards();
    for (const { mesh, along, y } of this.toolbar) placeOnWall(mesh, along, y, this.radius);
    if (this.header) placeOnWall(this.header, 0, HEADER_Y, this.radius);
  }

  /** Where a controller aims, seen from the way the wall was turned when the drag began. */
  private aimOf(controller: THREE.XRTargetRaySpace, turn: THREE.Quaternion): WallAim {
    const ray = rayOf(controller).applyQuaternion(turn.clone().invert());
    return { heading: Math.atan2(ray.x, -ray.z), slope: ray.y / Math.max(0.2, Math.hypot(ray.x, ray.z)) };
  }

  /** The wall goes where the controller aims; the stick pushes it away or pulls it closer. */
  private dragWall({ controller, turn, height, aim }: WallDrag, passed: number) {
    let push = 0;
    for (const source of this.session?.inputSources ?? []) {
      const y = source.gamepad && source.gamepad.axes.length >= 4 ? (source.gamepad.axes[3] ?? 0) : 0;
      if (Math.abs(y) > Math.max(0.2, Math.abs(push))) push = y;
    }
    this.distance = clamp(this.distance - push * DISTANCE_SPEED * passed, ...DISTANCE_LIMITS);
    const now = this.aimOf(controller, turn);
    this.height = clamp(height + (now.slope - aim.slope) * this.radius, ...HEIGHT_LIMITS);
    this.anchor.quaternion
      .copy(turn)
      .multiply(new THREE.Quaternion().setFromAxisAngle(new THREE.Vector3(0, 1, 0), aim.heading - now.heading));
    this.placeWall();
  }

  /** After a change of card size, count or distance: another arrangement, and another page if it holds more or less. */
  private refit() {
    const firstItem = (this.page - 1) * this.pageSize;
    const before = this.pageSize;
    this.grid = this.fittingGrid();
    if (this.loading) return; // it notices by itself when the page arrives
    if (this.pageSize !== before) void this.loadPage(Math.floor(firstItem / this.pageSize) + 1, true);
    else this.placeWall();
  }

  private remember(key: string, value: number | string) {
    try {
      localStorage.setItem(key, typeof value === "number" ? String(Math.round(value * 100) / 100) : value);
    } catch {
      // The choice still applies to this session.
    }
  }

  private endDrag() {
    if (!this.drag) return;
    this.drag = null;
    this.remember(HEIGHT_KEY, this.height);
    this.remember(DISTANCE_KEY, this.distance);
    this.refit();
    this.refreshToolbar();
    this.refreshHeader();
  }

  /** What we lend to the video page: our context, layer, reference space and a slot in the frame loop. */
  private presenter(): SessionPresenter | undefined {
    const layer = this.renderer.xr.getBaseLayer();
    const referenceSpace = this.renderer.xr.getReferenceSpace();
    if (!layer || !referenceSpace) return undefined;
    return {
      gl: this.renderer.getContext() as WebGL2RenderingContext,
      layer,
      referenceSpace,
      setFrameRenderer: (render) => {
        this.frameRenderer = render;
      },
    };
  }

  private pollButtons() {
    for (const source of this.session?.inputSources ?? []) {
      if (!this.describedSources.has(source)) {
        this.describedSources.add(source);
        if ((source.gamepad?.buttons.length ?? 0) > 5 && !this.hasBackButton) {
          this.hasBackButton = true;
          this.refreshHeader();
        }
      }
      const pressed = BACK_BUTTONS.some((index) => source.gamepad?.buttons[index]?.pressed ?? false);
      if (pressed && !this.exitHeld.has(source.handedness)) void this.end();
      if (pressed) this.exitHeld.add(source.handedness);
      else this.exitHeld.delete(source.handedness);

      const open = source.gamepad?.buttons[OPEN_BUTTON]?.pressed ?? false;
      if (open && !this.openHeld.has(source.handedness) && this.focused && this.stateValue === "browsing") {
        this.activate(this.focused.action);
      }
      if (open) this.openHeld.add(source.handedness);
      else this.openHeld.delete(source.handedness);
    }
  }

  /** The thumbstick moves the focus between cards and buttons, like arrow keys on the list page. */
  private pollStick() {
    for (const source of this.session?.inputSources ?? []) {
      const axes = source.gamepad?.axes;
      if (!axes) continue;
      // Only the thumbstick (axes 2/3); the Index's touchpad reads a resting thumb as input.
      const [x, y] = axes.length >= 4 ? [axes[2] ?? 0, axes[3] ?? 0] : [0, 0];
      const key = source.handedness;
      if (Math.abs(x) < STICK_THRESHOLD && Math.abs(y) < STICK_THRESHOLD) {
        this.stickMovedAt.delete(key);
        continue;
      }
      const now = performance.now();
      const last = this.stickMovedAt.get(key);
      if (last != null && now - last < STICK_REPEAT_MS) continue;
      this.stickMovedAt.set(key, now);
      this.used = true;
      const direction = Math.abs(x) >= Math.abs(y) ? (x > 0 ? "right" : "left") : y < 0 ? "up" : "down";
      this.moveFocus(direction);
    }
  }

  /** Pointing at something focuses it; the stick then carries on from there. */
  private pollPointer() {
    for (const controller of this.controllers) {
      if (!controller.visible) continue;
      const hit = this.hitWidget(controller);
      if (hit && hit !== this.focused) {
        this.setFocus(hit);
        return;
      }
    }
  }

  private get widgets(): Widget[] {
    return [...this.cards, ...this.toolbar];
  }

  private hitWidget(controller: THREE.XRTargetRaySpace): Widget | null {
    const { repeat } = this;
    if (repeat) {
      const aim = repeat.aims.get(controller);
      if (aim && aim.dot(rayOf(controller)) > REPEAT_WITHIN) {
        const button = this.toolbar.find((widget) => sameAction(widget.action, repeat.action));
        if (button) return button;
      }
      repeat.aims.delete(controller);
    }
    this.raycaster.setFromXRController(controller);
    const widgets = this.widgets;
    const [intersection] = this.raycaster.intersectObjects(
      widgets.map((widget) => widget.mesh),
      false,
    );
    return intersection ? (widgets.find((widget) => widget.mesh === intersection.object) ?? null) : null;
  }

  private moveFocus(direction: "left" | "right" | "up" | "down") {
    const from = this.focused ?? this.cards[0] ?? this.toolbar[0];
    if (!from) return;
    if (!this.focused) {
      this.setFocus(from);
      return;
    }
    // Along the wall, one metre of arc counts the same as one metre of height; off-axis distance is
    // penalised so the stick lands on the neighbour, not the nearest thing in a diagonal.
    let best: Widget | null = null;
    let bestScore = Infinity;
    for (const widget of this.widgets) {
      if (widget === from) continue;
      const dx = widget.along - from.along;
      const dy = widget.y - from.y;
      let along: number;
      let across: number;
      switch (direction) {
        case "right":
          along = dx;
          across = dy;
          break;
        case "left":
          along = -dx;
          across = dy;
          break;
        case "up":
          along = dy;
          across = dx;
          break;
        case "down":
          along = -dy;
          across = dx;
          break;
      }
      if (along < 0.02) continue;
      const score = along + Math.abs(across) * 2.5;
      if (score < bestScore) {
        bestScore = score;
        best = widget;
      }
    }
    if (best) this.setFocus(best);
  }

  private setFocus(widget: Widget | null) {
    if (widget === this.focused) return;
    if (this.focused) {
      this.focused.mesh.scale.setScalar(1);
      this.focused.ring.visible = false;
    }
    this.focused = widget;
    this.stopPreview();
    if (!widget) return;
    widget.mesh.scale.setScalar(FOCUS_SCALE);
    widget.ring.visible = true;
    if (widget.action.kind === "video") {
      this.previewTimer = window.setTimeout(() => this.startPreview(widget), PREVIEW_DELAY_MS);
    }
  }

  private onSelectStart(controller: THREE.XRTargetRaySpace) {
    if (this.stateValue !== "browsing" || this.disposed) return;
    this.used = true;
    // Only when pointed at: the button keeps the focus after a drag, and must not catch the next hold.
    if (this.hitWidget(controller)?.action.kind === "move") {
      this.triggerHeld = null;
      const turn = this.anchor.quaternion.clone();
      this.drag = { controller, turn, height: this.height, aim: this.aimOf(controller, turn) };
      this.refreshHeader();
    } else if (!this.drag) {
      this.triggerHeld = { controller, since: performance.now(), recentred: false };
    }
  }

  private onSelectEnd(controller: THREE.XRTargetRaySpace) {
    if (this.triggerHeld?.controller === controller) this.triggerHeld = null;
    if (this.drag?.controller === controller) this.endDrag();
  }

  private onSelect(controller: THREE.XRTargetRaySpace) {
    if (this.stateValue !== "browsing" || this.disposed || this.drag) return;
    // Letting go after holding the trigger to recentre opens nothing.
    if (this.triggerHeld?.controller === controller && this.triggerHeld.recentred) return;
    // The trigger acts on what the controller points at, or on what the stick moved the focus to.
    const widget = this.hitWidget(controller) ?? this.focused;
    if (widget) this.activate(widget.action);
  }

  private activate(action: Action) {
    switch (action.kind) {
      case "video":
        if (!this.loading) this.openVideo(action.video);
        break;
      case "page": {
        const pages = Math.max(1, Math.ceil(this.totalCount / this.pageSize));
        const next = this.page + action.delta;
        if (!this.loading && next >= 1 && next <= pages) void this.loadPage(next, true);
        break;
      }
      case "items": {
        const index = this.countIndex + action.delta;
        // More than fit now would change nothing to see.
        const full = action.delta > 0 && this.pageSize < PAGE_COUNTS[this.countIndex]!;
        if (action.delta === 0 || !PAGE_COUNTS[index] || full || this.loading) break;
        this.countIndex = index;
        this.remember(COUNT_KEY, PAGE_COUNTS[index]!);
        this.refit();
        this.refreshToolbar();
        break;
      }
      case "size": {
        const size = CARD_SIZES[this.sizeIndex + action.delta];
        if (action.delta === 0 || !size || this.loading) break;
        this.sizeIndex += action.delta;
        this.remember(CARD_SIZE_KEY, size.label);
        const before = this.pageSize;
        this.refit();
        if (this.pageSize === before) this.layoutCards();
        this.refreshToolbar();
        break;
      }
      case "distance":
        if (action.delta === 0) break;
        this.distance = clamp(this.distance + action.delta, ...DISTANCE_LIMITS);
        this.remember(DISTANCE_KEY, this.distance);
        this.refit();
        this.refreshToolbar();
        this.repeat = { action, aims: new Map(this.controllers.map((controller) => [controller, rayOf(controller)])) };
        break;
      case "move":
        // Held rather than pressed, see onSelectStart.
        break;
      case "stereo":
        this.stereoCards = !this.stereoCards;
        writeFlag(STEREO_CARDS_KEY, this.stereoCards);
        this.layoutCards();
        this.refreshToolbar();
        break;
      case "showing": {
        // These are server-side restrictions, so the page and count change with them.
        const choices = vrListChoices();
        const at = choices.findIndex(({ id }) => id === this.showing.id);
        this.showingId = choices[(at + 1) % choices.length]!.id;
        this.remember(SHOWING_KEY, this.showingId);
        void this.loadPage(1, true);
        break;
      }
      case "sort": {
        const next = this.sortIndex == null ? 0 : this.sortIndex + 1;
        this.sortIndex = next < WALL_SORTS.length ? next : null;
        // A new order each time random is chosen.
        this.sortSeed = Math.floor(Math.random() * 1_000_000_000);
        this.refreshToolbar();
        void this.loadPage(1, true);
        break;
      }
      case "filter":
        this.filters = nextFilterChoice(this.filters, action.key);
        this.refreshToolbar();
        void this.loadPage(1, true);
        break;
    }
  }

  /** What the list is narrowed to; VR videos when the extension that added the choice is gone. */
  private get showing(): VrListChoice {
    const choices = vrListChoices();
    return choices.find(({ id }) => id === this.showingId) ?? choices[0]!;
  }

  // ---- Toolbar ---------------------------------------------------------------------------------------------------

  private button(label: string, width: number, along: number, y: number, action: Action, accent = false): Widget {
    const mesh = new THREE.Mesh(
      new THREE.PlaneGeometry(width, BUTTON_HEIGHT),
      new THREE.MeshBasicMaterial({
        map: labelTexture(
          label,
          width,
          BUTTON_HEIGHT,
          accent ? this.theme.accent : this.theme.card,
          this.theme.foreground,
        ),
      }),
    );
    placeOnWall(mesh, along, y, this.radius);
    const ring = makeRing(width, BUTTON_HEIGHT, this.theme.accent);
    mesh.add(ring);
    this.wall.add(mesh);
    return { mesh, action, along, y, ring, preview: null, dispose: () => mesh.material.map?.dispose() };
  }

  private buildToolbar() {
    const focusedAction = this.focused && this.toolbar.includes(this.focused) ? this.focused.action : null;
    this.clearWidgets(this.toolbar);
    const pages = Math.max(1, Math.ceil(this.totalCount / this.pageSize));
    type Button = { label: string; width: number; action: Action; accent?: boolean };
    const list: Button[] = [
      { label: "◀", width: 0.14, action: { kind: "page", delta: -1 } },
      { label: `Page ${this.page} / ${pages}`, width: 0.42, action: { kind: "page", delta: 0 } },
      { label: "▶", width: 0.14, action: { kind: "page", delta: 1 } },
      {
        label: this.stereoCards ? "Cards: 3D" : "Cards: 2D",
        width: 0.34,
        action: { kind: "stereo" },
        accent: this.stereoCards,
      },
      {
        label: `Showing: ${this.showing.label}`,
        width: 0.5,
        action: { kind: "showing" },
        accent: this.showing.id !== "vr",
      },
      {
        label: `Sort: ${this.sortIndex == null ? "as in browser" : WALL_SORTS[this.sortIndex]!.label}`,
        width: 0.56,
        action: { kind: "sort" },
        accent: this.sortIndex != null,
      },
    ];
    const filters: Button[] = WALL_FILTERS.map(({ key, label, width, options }) => {
      const chosen = options.find(({ id }) => id === this.filters[key]);
      return {
        label: `${label}: ${chosen?.label ?? "any"}`,
        width,
        action: { kind: "filter", key },
        accent: chosen != null,
      };
    });
    const arrangement: Button[] = [
      { label: "−", width: 0.12, action: { kind: "size", delta: -1 } },
      { label: `Card size: ${CARD_SIZES[this.sizeIndex]!.label}`, width: 0.4, action: { kind: "size", delta: 0 } },
      { label: "+", width: 0.12, action: { kind: "size", delta: 1 } },
      { label: "−", width: 0.12, action: { kind: "items", delta: -1 } },
      { label: `${this.pageSize} per page`, width: 0.34, action: { kind: "items", delta: 0 } },
      { label: "+", width: 0.12, action: { kind: "items", delta: 1 } },
      { label: "−", width: 0.12, action: { kind: "distance", delta: -DISTANCE_STEP } },
      {
        label: `Distance ${this.radius.toFixed(1)} m`,
        width: 0.44,
        action: { kind: "distance", delta: 0 },
      },
      { label: "+", width: 0.12, action: { kind: "distance", delta: DISTANCE_STEP } },
      { label: "Hold to move", width: 0.42, action: { kind: "move" } },
    ];
    for (const [row, buttons] of [list, filters, arrangement].entries()) {
      const total = buttons.reduce((sum, button) => sum + button.width, 0) + GAP * (buttons.length - 1);
      let offset = -total / 2;
      for (const { label, width, action, accent } of buttons) {
        const widget = this.button(label, width, offset + width / 2, TOOLBAR_Y + row * TOOLBAR_ROW, action, accent);
        this.toolbar.push(widget);
        if (focusedAction && sameAction(action, focusedAction)) this.setFocus(widget);
        offset += width + GAP;
      }
    }
  }

  private refreshToolbar() {
    if (this.toolbar.length > 0) this.buildToolbar();
  }

  // ---- Previews: the focused card plays its clip, one eye per half for VR videos ------------------------------

  private startPreview(widget: Widget) {
    if (this.disposed || widget.action.kind !== "video" || this.focused !== widget) return;
    this.previewWidget = widget;
    this.previewVideo.src = previewUrl(widget.action.video);
    this.previewVideo.load();
  }

  private onPreviewReady() {
    const widget = this.previewWidget;
    if (!widget || this.focused !== widget) return;
    const video = this.previewVideo;
    // Two 16:9 views side by side, or a single view for mono and flat videos.
    const stereo = video.videoWidth >= video.videoHeight * 3;
    if (!this.previewTextures) {
      const make = () => {
        const texture = new THREE.VideoTexture(video);
        texture.colorSpace = THREE.SRGBColorSpace;
        return texture;
      };
      this.previewTextures = { left: make(), right: make() };
    }
    const { left, right } = this.previewTextures;
    left.repeat.set(stereo ? 0.5 : 1, 1);
    left.offset.set(0, 0);
    right.repeat.set(stereo ? 0.5 : 1, 1);
    // In 2D mode both eyes see the left view.
    right.offset.set(stereo && this.stereoCards ? 0.5 : 0, 0);

    if (!widget.preview) {
      const width = this.cardWidth;
      const coverHeight = width * COVER_RATIO;
      const cardHeight = cardHeightFor(width);
      const plane = new THREE.Mesh(
        new THREE.PlaneGeometry(width, coverHeight),
        new THREE.MeshBasicMaterial({ map: left }),
      );
      plane.position.set(0, cardHeight / 2 - coverHeight / 2, 0.003);
      plane.onBeforeRender = (_renderer, _scene, camera) => {
        plane.material.map = isRightEye(camera) ? right : left;
      };
      widget.mesh.add(plane);
      widget.preview = plane;
    }
    widget.preview.visible = true;
    void video.play().catch(() => {});
  }

  private stopPreview() {
    if (this.previewTimer != null) {
      window.clearTimeout(this.previewTimer);
      this.previewTimer = null;
    }
    if (this.previewWidget?.preview) this.previewWidget.preview.visible = false;
    this.previewWidget = null;
    if (this.previewVideo.src) {
      this.previewVideo.pause();
      this.previewVideo.removeAttribute("src");
      this.previewVideo.load();
    }
  }

  // ---- Opening a video --------------------------------------------------------------------------------------

  /**
   * Hands the session to the video's page: the browser navigates there, its player claims the session
   * and paints into our loop, and when the viewer presses back the page gives the session back and we
   * resume, bringing the browser back to the list.
   */
  private openVideo(video: Video) {
    const session = this.session;
    if (!session) return;
    this.stopPreview();
    this.endDrag();
    this.triggerHeld = null;
    this.setState("watching");
    offerSessionHandoff(session, {
      presenter: this.presenter(),
      timeoutMs: HANDOFF_TIMEOUT_MS,
      onReturn: (reason) => this.resume(reason),
      onTimeout: () => {
        this.hooks.onError("The video page did not take over the headset; back to the list.");
        this.resume("abandoned");
      },
    });
    this.hooks.navigate({ page: "video", id: video.id });
  }

  /** Shows the wall again. After a deliberate exit the browser comes back to the list page too. */
  private resume(reason: SessionReturnReason) {
    if (this.disposed) return;
    // The button that brought us here may still be held; don't let it act on the wall as well.
    for (const source of this.session?.inputSources ?? []) {
      this.exitHeld.add(source.handedness);
      this.openHeld.add(source.handedness);
    }
    this.frameRenderer = null;
    this.renderer.resetState();
    this.setState("browsing");
    if (reason === "exit") navigateToUrl(this.returnUrl);
  }

  private setState(state: WallState) {
    this.stateValue = state;
    this.hooks.onStateChange(state);
  }

  // ---- The wall -----------------------------------------------------------------------------------------------

  private async loadPage(page: number, announce: boolean): Promise<void> {
    this.loading = true;
    const load = ++this.loads;
    const source = this.source;
    const size = this.pageSize;
    try {
      const result = await source.fetchPage(
        page,
        size,
        withWallFilters(this.showing.narrow, this.filters),
        wallSort(this.sortIndex, this.sortSeed),
      );
      // The list or its filters changed while this page was on its way; whatever replaced it is loading its own.
      if (this.disposed || this.source !== source || load !== this.loads) return;
      if (size !== this.pageSize) {
        // The wall was moved or resized meanwhile, and holds more or fewer cards now.
        return await this.loadPage(Math.floor(((page - 1) * size) / this.pageSize) + 1, announce);
      }
      this.page = page;
      this.totalCount = result.totalCount;
      this.videos = result.items;
      this.layoutCards();
      this.refreshToolbar();
      if (announce && source.setPage) {
        // Keep the browser on the page holding this wall page's first card.
        const browserPage = Math.floor(((page - 1) * this.pageSize) / Math.max(1, source.perPage)) + 1;
        if (browserPage !== source.page) {
          this.announcedBrowserPage = browserPage;
          source.setPage(browserPage);
        }
      }
    } catch (error) {
      if (load === this.loads) this.hooks.onError(error instanceof Error ? error.message : String(error));
    } finally {
      if (load === this.loads) this.loading = false;
    }
  }

  private layoutCards() {
    const focusedId = this.focused?.action.kind === "video" ? this.focused.action.video.id : null;
    this.clearWidgets(this.cards);
    const width = this.cardWidth;
    const cardHeight = cardHeightFor(width);
    for (const video of this.videos) {
      const mesh = new THREE.Mesh(
        new THREE.PlaneGeometry(width, cardHeight),
        new THREE.MeshBasicMaterial({ color: 0xffffff }),
      );
      const textures = videoCardTextures(video, this.stereoCards, this.theme);
      mesh.material.map = textures.left;
      // Each eye samples its own view of the scene, which is what makes a VR card look solid.
      mesh.onBeforeRender = (_renderer, _scene, camera) => {
        mesh.material.map = isRightEye(camera) ? textures.right : textures.left;
      };
      mesh.material.needsUpdate = true;
      const ring = makeRing(width, cardHeight, this.theme.accent);
      mesh.add(ring);
      this.wall.add(mesh);
      const widget: Widget = {
        mesh,
        action: { kind: "video", video },
        along: 0,
        y: 0,
        ring,
        preview: null,
        dispose: textures.dispose,
      };
      this.cards.push(widget);
      if (video.id === focusedId) this.setFocus(widget);
    }
    this.arrangeCards();
    if (!this.focused) {
      const first = this.cards.find((card) => card.along / this.radius >= FIRST_FOCUS_ANGLE) ?? this.cards[0];
      if (first) this.setFocus(first);
    }
    this.refreshHeader();
  }

  private arrangeCards() {
    const { columns, rows } = this.grid;
    const cardHeight = cardHeightFor(this.cardWidth);
    const height = rows * (cardHeight + GAP) - GAP;
    const top = Math.min(GRID_TOP, GRID_CENTRE_Y + height / 2) - cardHeight / 2;
    this.cards.forEach((card, index) => {
      card.along = ((index % columns) - (columns - 1) / 2) * (this.cardWidth + GAP);
      card.y = top - Math.floor(index / columns) * (cardHeight + GAP);
      placeOnWall(card.mesh, card.along, card.y, this.radius);
    });
  }

  private refreshHeader() {
    const pages = Math.max(1, Math.ceil(this.totalCount / this.pageSize));
    this.header?.removeFromParent();
    disposeMesh(this.header);
    const back = this.hasBackButton ? "B or stick click" : "Stick click";
    const { id, label } = this.showing;
    const counts = `${this.totalCount} ${id === "vr" ? "VR " : ""}videos${id === "vr" || id === "all" ? "" : ` (${label})`}`;
    this.header = createHeader(
      `${this.source.label}  ·  ${counts}  ·  page ${this.page}/${pages}`,
      this.drag
        ? "Aim where the wall should go  ·  Stick ▲ ▼: farther, closer  ·  Let go when done"
        : `Stick: move  ·  Trigger or A: open  ·  Hold trigger: recentre  ·  ${back}: leave VR`,
      this.theme,
    );
    placeOnWall(this.header, 0, HEADER_Y, this.radius);
    this.wall.add(this.header);
  }

  private clearWidgets(widgets: Widget[]) {
    if (widgets === this.cards) this.stopPreview();
    for (const widget of widgets) {
      if (this.focused === widget) this.focused = null;
      widget.mesh.removeFromParent();
      widget.dispose();
      widget.ring.geometry.dispose();
      widget.ring.material.dispose();
      if (widget.preview) {
        widget.preview.geometry.dispose();
        widget.preview.material.dispose();
      }
      widget.mesh.geometry.dispose();
      widget.mesh.material.dispose();
    }
    widgets.length = 0;
  }

  private dispose() {
    if (this.disposed) return;
    this.disposed = true;
    cancelSessionHandoff();
    this.renderer.setAnimationLoop(null);
    for (const { controller, type, listener } of this.controllerListeners) {
      controller.removeEventListener(type, listener);
      controller.clear();
      controller.removeFromParent();
    }
    this.clearWidgets(this.cards);
    this.clearWidgets(this.toolbar);
    this.previewTextures?.left.dispose();
    this.previewTextures?.right.dispose();
    this.previewTextures = null;
    disposeMesh(this.header);
    if (activeWall === this) setActiveWall(null);
    this.hooks.onEnd();
  }
}

/** The direction a controller points in. */
function rayOf(controller: THREE.Object3D): THREE.Vector3 {
  return new THREE.Vector3(0, 0, -1).transformDirection(controller.matrixWorld);
}

function sameAction(a: Action, b: Action): boolean {
  if (a.kind === "filter" && b.kind === "filter") return a.key === b.key;
  return a.kind === b.kind && ("delta" in a ? a.delta : 0) === ("delta" in b ? b.delta : 0);
}

/** The wall page holding the first item of the browser's current page. Exported for tests. */
export function wallPageFor(source: Pick<VrListSource, "page" | "perPage">, pageSize: number): number {
  const firstItem = Math.max(0, source.page - 1) * Math.max(1, source.perPage);
  return Math.floor(firstItem / Math.max(1, pageSize)) + 1;
}

// ---- URLs -----------------------------------------------------------------------------------------------------

const entityImageRevision = mediaCacheRevision("entityImages").r;
const coverUrl = (video: Video, max = 640) =>
  `/api/videos/${video.id}/image?max=${max}&v=${encodeURIComponent(video.updatedAt)}` +
  (entityImageRevision ? `&r=${entityImageRevision}` : "");
/** Both eyes' flat view of the scene side by side (each 16:9); made by the generate job. */
const stereoCardUrl = (video: Video) =>
  `/api/stream/video/${video.id}/vr-card?v=${encodeURIComponent(video.updatedAt)}`;
/** The stereoscopic clip for VR videos, the ordinary preview clip for flat ones. */
const previewUrl = (video: Video) =>
  video.isVr
    ? `/api/stream/video/${video.id}/vr-preview?v=${encodeURIComponent(video.updatedAt)}`
    : `/api/stream/video/${video.id}/preview?v=${encodeURIComponent(video.updatedAt)}`;

// ---- Geometry helpers -----------------------------------------------------------------------------------------

/** Puts a plane this many metres along the wall from its middle and at this height, facing the viewer. */
function placeOnWall(mesh: THREE.Object3D, along: number, y: number, radius: number) {
  const angle = along / radius;
  mesh.position.set(Math.sin(angle) * radius, y, -Math.cos(angle) * radius);
  mesh.rotation.y = -angle;
}

/** three.js enables layer 1 on the left XR camera and layer 2 on the right one. */
function isRightEye(camera: THREE.Camera): boolean {
  return camera.layers.isEnabled(2) && !camera.layers.isEnabled(1);
}

/** An accent-coloured plane just behind a widget, shown while it has the focus. */
function makeRing(width: number, height: number, colour: string): Plane {
  const ring = new THREE.Mesh(
    new THREE.PlaneGeometry(width + FOCUS_RING, height + FOCUS_RING),
    new THREE.MeshBasicMaterial({ color: colour }),
  );
  ring.position.z = -0.004;
  ring.visible = false;
  return ring;
}

// ---- Textures ----------------------------------------------------------------------------------------------

function toTexture(canvas: HTMLCanvasElement) {
  const texture = new THREE.CanvasTexture(canvas);
  texture.colorSpace = THREE.SRGBColorSpace;
  texture.anisotropy = 4;
  return texture;
}

/** A rounded label the size of a button; 512 px per metre keeps text crisp. */
function labelTexture(text: string, width: number, height: number, background: string, colour: string) {
  const canvas = document.createElement("canvas");
  canvas.width = Math.round(width * 512);
  canvas.height = Math.round(height * 512);
  const context = canvas.getContext("2d")!;
  context.fillStyle = background;
  roundedRect(context, 0, 0, canvas.width, canvas.height, 12);
  context.fill();
  context.fillStyle = colour;
  context.font = `600 ${Math.round(canvas.height * 0.42)}px system-ui, sans-serif`;
  context.textBaseline = "middle";
  context.textAlign = "center";
  context.fillText(ellipsize(context, text, canvas.width - 32), canvas.width / 2, canvas.height / 2);
  return toTexture(canvas);
}

function roundedRect(c: CanvasRenderingContext2D, x: number, y: number, w: number, h: number, r: number) {
  c.beginPath();
  c.moveTo(x + r, y);
  c.arcTo(x + w, y, x + w, y + h, r);
  c.arcTo(x + w, y + h, x, y + h, r);
  c.arcTo(x, y + h, x, y, r);
  c.arcTo(x, y, x + w, y, r);
  c.closePath();
}

interface CardTextures {
  left: THREE.CanvasTexture;
  right: THREE.CanvasTexture;
  dispose: () => void;
}

/** "8K", "4K", "1080p"… from the larger frame side, which for side-by-side VR is the width. */
export function resolutionLabel(width: number, height: number): string {
  const size = Math.max(width, height);
  if (size >= 7680) return "8K";
  if (size >= 5760) return "6K";
  if (size >= 4096) return "5K";
  if (size >= 3840) return "4K";
  if (size >= 2560) return "2.5K";
  if (size >= 1920) return "1080p";
  if (size >= 1280) return "720p";
  return `${height}p`;
}

function displayTitle(video: Video): string {
  if (video.title) return video.title;
  const file = video.files.find((candidate) => candidate.id === video.primaryFileId) ?? video.files[0];
  return file?.basename ?? `Video ${video.id}`;
}

/** The second line under a card's title, in the spirit of Cove's card footer. Exported for tests. */
export function cardDetails(
  video: Pick<Video, "studioName" | "date" | "files" | "primaryFileId"> & { rating?: number | null },
): string {
  const file = video.files.find((candidate) => candidate.id === video.primaryFileId) ?? video.files[0];
  const parts: string[] = [];
  if (typeof video.rating === "number") parts.push(`★ ${(video.rating / 20).toFixed(1)}`);
  if (video.studioName) parts.push(video.studioName);
  if (video.date) parts.push(video.date);
  if (file?.duration) parts.push(formatDuration(file.duration));
  if (file?.width && file?.height) parts.push(resolutionLabel(file.width, file.height));
  return parts.join("  ·  ");
}

/**
 * A card per eye. Both start with the flat cover; when Cove's stereoscopic card image arrives (each
 * eye's view side by side) the left half goes to the left eye and the right half to the right, so the
 * scene has depth on the wall. With 3D cards off, for mono videos and for flat videos, both eyes get
 * the same view.
 */
function videoCardTextures(video: Video, stereoCards: boolean, theme: Theme): CardTextures {
  const make = () => {
    const canvas = document.createElement("canvas");
    canvas.width = TEXTURE_WIDTH;
    canvas.height = TEXTURE_HEIGHT;
    return { context: canvas.getContext("2d")!, canvas };
  };
  const left = make();
  const right = make();
  const textures = { left: toTexture(left.canvas), right: toTexture(right.canvas) };
  const details = cardDetails(video);
  const performers = video.performers.map((performer) => performer.name).join(", ");

  const drawFrame = (
    target: { context: CanvasRenderingContext2D },
    texture: THREE.CanvasTexture,
    image?: HTMLImageElement,
    eye?: "left" | "right",
  ) => {
    const context = target.context;
    context.fillStyle = theme.card;
    context.fillRect(0, 0, TEXTURE_WIDTH, TEXTURE_HEIGHT);
    if (image) drawCover(context, image, TEXTURE_WIDTH, COVER_PX, eye);

    // Footer: title, details, performers.
    context.fillStyle = theme.card;
    context.fillRect(0, COVER_PX, TEXTURE_WIDTH, TEXTURE_HEIGHT - COVER_PX);
    context.fillStyle = theme.border;
    context.fillRect(0, COVER_PX, TEXTURE_WIDTH, 2);
    context.textAlign = "left";
    context.textBaseline = "middle";
    context.fillStyle = theme.foreground;
    context.font = "600 25px system-ui, sans-serif";
    context.fillText(ellipsize(context, displayTitle(video), TEXTURE_WIDTH - 24), 12, COVER_PX + 22);
    context.fillStyle = theme.secondary;
    context.font = "500 20px system-ui, sans-serif";
    context.fillText(ellipsize(context, details, TEXTURE_WIDTH - 24), 12, COVER_PX + 56);
    context.fillStyle = theme.accent;
    context.fillText(ellipsize(context, performers, TEXTURE_WIDTH - 24), 12, COVER_PX + 88);

    // Badge: layout for VR videos, "2D" for the rest.
    badge(context, video.isVr ? formatVrLayout(video.vr) : "2D", 10, 10);
    texture.needsUpdate = true;
  };

  const drawBoth = (image?: HTMLImageElement, imageIsStereo = false) => {
    // A side-by-side image is split per eye in 3D mode; otherwise both eyes get its left half.
    drawFrame(left, textures.left, image, imageIsStereo ? "left" : undefined);
    drawFrame(right, textures.right, image, imageIsStereo ? (stereoCards ? "right" : "left") : undefined);
  };

  drawBoth();
  let stereoLoaded = false;
  const cover = new Image();
  cover.decoding = "async";
  cover.onload = () => {
    if (!stereoLoaded) drawBoth(cover, cover.naturalWidth >= cover.naturalHeight * 3);
  };
  cover.src = coverUrl(video);

  const stereo = new Image();
  if (video.isVr) {
    stereo.decoding = "async";
    stereo.onload = () => {
      stereoLoaded = true;
      // Two 16:9 views side by side; a mono video comes back as a single 16:9 view.
      drawBoth(stereo, stereo.naturalWidth >= stereo.naturalHeight * 3);
    };
    stereo.src = stereoCardUrl(video);
  }

  return {
    ...textures,
    dispose: () => {
      cover.onload = null;
      stereo.onload = null;
      cover.src = "";
      stereo.src = "";
      textures.left.dispose();
      textures.right.dispose();
    },
  };
}

/** Cover-fit: fill the slot, crop the overflow. With `eye` set, only that half of the image is used. */
function drawCover(
  context: CanvasRenderingContext2D,
  image: HTMLImageElement,
  width: number,
  height: number,
  eye?: "left" | "right",
) {
  const sourceWidth = eye ? image.naturalWidth / 2 : image.naturalWidth;
  const sourceX = eye === "right" ? image.naturalWidth / 2 : 0;
  const scale = Math.max(width / sourceWidth, height / image.naturalHeight);
  const drawWidth = sourceWidth * scale;
  const drawHeight = image.naturalHeight * scale;
  context.save();
  context.beginPath();
  context.rect(0, 0, width, height);
  context.clip();
  context.drawImage(
    image,
    sourceX,
    0,
    sourceWidth,
    image.naturalHeight,
    (width - drawWidth) / 2,
    (height - drawHeight) / 2,
    drawWidth,
    drawHeight,
  );
  context.restore();
}

function badge(context: CanvasRenderingContext2D, text: string, x: number, y: number) {
  context.font = "600 20px system-ui, sans-serif";
  const width = context.measureText(text).width + 16;
  context.fillStyle = "rgba(0, 0, 0, 0.65)";
  context.fillRect(x, y, width, 30);
  context.fillStyle = "#ffffff";
  context.textAlign = "left";
  context.textBaseline = "middle";
  context.fillText(text, x + 8, y + 15);
}

function ellipsize(context: CanvasRenderingContext2D, text: string, maxWidth: number) {
  if (context.measureText(text).width <= maxWidth) return text;
  let end = text.length;
  while (end > 1 && context.measureText(`${text.slice(0, end)}…`).width > maxWidth) end--;
  return `${text.slice(0, end)}…`;
}

function formatDuration(seconds: number) {
  const total = Math.round(seconds);
  const hours = Math.floor(total / 3600);
  const minutes = Math.floor((total % 3600) / 60);
  const secs = String(total % 60).padStart(2, "0");
  return hours > 0 ? `${hours}:${String(minutes).padStart(2, "0")}:${secs}` : `${minutes}:${secs}`;
}

// ---- Scenery -----------------------------------------------------------------------------------------------

function createHeader(text: string, hint: string, theme: Theme) {
  const canvas = document.createElement("canvas");
  canvas.width = 1024;
  canvas.height = 96;
  const context = canvas.getContext("2d")!;
  context.fillStyle = theme.foreground;
  context.font = "600 40px system-ui, sans-serif";
  context.textAlign = "center";
  context.textBaseline = "middle";
  context.fillText(ellipsize(context, text, 1000), 512, 36);
  context.fillStyle = theme.muted;
  context.font = "28px system-ui, sans-serif";
  context.fillText(hint, 512, 78);
  const mesh = new THREE.Mesh(
    new THREE.PlaneGeometry(1.6, 0.15),
    new THREE.MeshBasicMaterial({ map: toTexture(canvas), transparent: true }),
  );
  return mesh;
}

function createFloorRing(colour: string) {
  const ring = new THREE.Mesh(
    new THREE.RingGeometry(1.2, 1.24, 64),
    new THREE.MeshBasicMaterial({ color: colour, side: THREE.DoubleSide }),
  );
  ring.rotation.x = -Math.PI / 2;
  ring.position.y = -FLOOR_BELOW_EYES;
  return ring;
}

/**
 * three.js connects its controllers only when the session reports input sources being added. A
 * session taken over from a video page already has its controllers, so that report never comes and
 * the pointers stay hidden and deaf to the trigger; replaying it for the sources already there
 * connects them. Harmless on a new session, whose sources arrive later. Exported for tests.
 */
export function connectExistingControllers(session: Pick<XRSession, "inputSources" | "dispatchEvent">) {
  const added = [...session.inputSources];
  if (added.length === 0) return;
  session.dispatchEvent(Object.assign(new Event("inputsourceschange"), { added, removed: [] }));
}

function createPointerRay(colour: string) {
  const geometry = new THREE.BufferGeometry().setFromPoints([new THREE.Vector3(0, 0, 0), new THREE.Vector3(0, 0, -1)]);
  const line = new THREE.Line(geometry, new THREE.LineBasicMaterial({ color: colour }));
  line.scale.z = RADIUS + DISTANCE_LIMITS[1] + 1;
  return line;
}

function disposeMesh(mesh: Plane | null) {
  if (!mesh) return;
  mesh.geometry.dispose();
  mesh.material.map?.dispose();
  mesh.material.dispose();
}
