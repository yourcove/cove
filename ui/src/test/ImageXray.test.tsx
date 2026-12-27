import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { Detection } from "../api/types";

const { mockImages, mockFaces, permissions } = vi.hoisted(() => ({
  mockImages: {
    get: vi.fn(),
    imageUrl: vi.fn((id: number) => `/image-${id}.jpg`),
    thumbnailUrl: vi.fn(() => "/thumb.jpg"),
    incrementLike: vi.fn(),
    detections: { list: vi.fn() },
  },
  mockFaces: { imageFaces: vi.fn(), get: vi.fn(), markNotPresent: vi.fn() },
  permissions: { denied: new Set<string>() },
}));

vi.mock("../api/client", () => ({
  images: mockImages,
  faces: mockFaces,
  entityImages: {},
  playback: { recordIntervals: vi.fn(() => Promise.resolve()) },
}));
vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({
    user: { kind: "user" },
    hasPermission: (permission: string) => !permissions.denied.has(permission),
  }),
}));
vi.mock("../auth/optionalAuth", () => ({
  useOptionalAuth: () => ({ hasPermission: (permission: string) => !permissions.denied.has(permission) }),
}));
vi.mock("../hooks/useDocumentTitle", () => ({ useDocumentTitle: () => {} }));
vi.mock("../hooks/useFaceCapabilities", () => ({ useFaceCapabilities: () => ({ canEditOccurrences: true }) }));
vi.mock("../components/useConfirmation", () => ({ useConfirmation: () => () => Promise.resolve(true) }));
vi.mock("../hooks/useBackNavigation", () => ({
  useBackNavigation: () => ({ backLabel: "Back", goBack: vi.fn() }),
}));
vi.mock("../hooks/useEntityEngagement", () => ({
  useEntityEngagement: () => ({ engagement: { likeCount: 0 }, setFavorite: vi.fn(), setRating: vi.fn() }),
}));
vi.mock("../router/RouteRegistry", () => ({ ExtensionSlot: () => null }));
vi.mock("../components/AspectRatingsPanel", () => ({ AspectRatingsPanel: () => null }));
vi.mock("../components/Rating", () => ({ InteractiveRating: () => null }));
vi.mock("../components/ExtensionEntityActions", () => ({ ExtensionEntityActions: () => null }));
vi.mock("../components/FaceSplitDialog", () => ({
  FaceSplitDialog: ({ onSplit }: { onSplit: () => void }) => <button onClick={onSplit}>Finish separating</button>,
}));
vi.mock("../utils/interactionTracking", () => ({
  createPlaybackSessionId: () => "test-session",
  trackInteraction: vi.fn(),
}));

import { Lightbox } from "../components/Lightbox";
import { ImageDetailPage } from "../pages/ImageDetailPage";

const XRAY_KEY = "cove.image.faceOverlay";

function box(id: number, refId: number | undefined, overrides: Partial<Detection> = {}): Detection {
  return {
    id,
    hostType: "image",
    hostId: 12,
    frameWidth: 1,
    frameHeight: 1,
    class: "face",
    score: 0.9,
    x: 0.5,
    y: 0.25,
    w: 0.1,
    h: 0.2,
    refKind: "face",
    refId,
    sourceKey: "test",
    createdAt: "2026-05-01T12:00:00Z",
    updatedAt: "2026-05-01T12:00:00Z",
    ...overrides,
  };
}

const face = (id: number, overrides: Record<string, unknown> = {}) => ({
  id,
  appearanceCount: 1,
  frameSampleCount: 1,
  videoCount: 0,
  imageCount: 1,
  hostTrackCount: 1,
  ...overrides,
});

const image = {
  id: 12,
  title: "Mirror portrait",
  performers: [],
  tags: [],
  galleries: [],
  groups: [],
  files: [],
  urls: [],
  customFields: {},
  createdAt: "2026-05-01T12:00:00Z",
  updatedAt: "2026-05-01T12:00:00Z",
};

// Every image element is 800x400 at the stage's origin, and its picture is square: 400x400, 200 from the left.
const LAYOUT = {
  offsetLeft: 0,
  offsetTop: 0,
  offsetWidth: 800,
  offsetHeight: 400,
  naturalWidth: 1000,
  naturalHeight: 1000,
};

let restoreLayout: () => void;
const observers = new Set<() => void>();

beforeEach(() => {
  const saved: [object, string, PropertyDescriptor | undefined][] = [];
  for (const [property, value] of Object.entries(LAYOUT)) {
    const prototype = HTMLImageElement.prototype;
    saved.push([prototype, property, Object.getOwnPropertyDescriptor(prototype, property)]);
    Object.defineProperty(prototype, property, { configurable: true, get: () => value });
  }
  restoreLayout = () => {
    for (const [target, property, descriptor] of saved) {
      if (descriptor) Object.defineProperty(target, property, descriptor);
      else delete (target as Record<string, unknown>)[property];
    }
  };
  vi.stubGlobal(
    "ResizeObserver",
    class {
      callback: () => void;
      constructor(callback: () => void) {
        this.callback = callback;
      }
      observe() {
        observers.add(this.callback);
        this.callback();
      }
      disconnect() {
        observers.delete(this.callback);
      }
    },
  );
  window.localStorage.removeItem(XRAY_KEY);
  permissions.denied.clear();
  mockImages.get.mockResolvedValue(image);
  mockImages.detections.list.mockResolvedValue([box(1, 33)]);
  mockFaces.imageFaces.mockResolvedValue([face(33, { performerId: 3, performerName: "Jane Example" })]);
});

afterEach(() => {
  restoreLayout();
  vi.unstubAllGlobals();
  vi.clearAllMocks();
  mockFaces.get.mockReset();
});

// The app counts loaded data as fresh for 30 seconds.
const newClient = () =>
  new QueryClient({ defaultOptions: { queries: { retry: false, staleTime: 30_000 }, mutations: { retry: false } } });

function withClient(children: React.ReactNode, client = newClient()) {
  return render(<QueryClientProvider client={client}>{children}</QueryClientProvider>);
}

const allBoxes = () => Array.from(document.querySelectorAll<HTMLElement>("[data-detection-box]"));
const xrayButton = () => screen.getByRole("button", { name: "X-ray" });
async function load(element: HTMLElement) {
  await act(async () => {
    fireEvent.load(element);
  });
}

describe("X-ray on the image page", () => {
  async function renderPage(client?: QueryClient) {
    const view = withClient(<ImageDetailPage id={12} onNavigate={vi.fn()} />, client);
    await load(await screen.findByAltText("Mirror portrait"));
    return view;
  }

  it("turns the boxes on and off, places them on the visible picture and remembers the choice", async () => {
    const view = await renderPage();
    const button = await screen.findByRole("button", { name: "X-ray" });
    expect(button).toHaveAttribute("aria-pressed", "false");
    expect(allBoxes()).toHaveLength(0);

    fireEvent.click(button);
    expect(button).toHaveAttribute("aria-pressed", "true");
    const label = await screen.findByText("face 90% · Jane Example");
    expect(label.parentElement).toHaveStyle({ left: "200px", top: "100px", width: "40px", height: "80px" });
    expect(label.parentElement!.parentElement).toHaveStyle({ left: "200px", top: "0px", width: "400px" });
    // The button is over the picture, but does not open the viewer.
    expect(screen.queryByRole("button", { name: "Close (Esc)" })).not.toBeInTheDocument();

    view.unmount();
    const second = await renderPage();
    expect(await screen.findByText("face 90% · Jane Example")).toBeInTheDocument();
    fireEvent.click(xrayButton());
    expect(allBoxes()).toHaveLength(0);
    second.unmount();
    await renderPage();
    expect(await screen.findByRole("button", { name: "X-ray" })).toHaveAttribute("aria-pressed", "false");
  });

  it("shows every box of one face, and the label or number of a face without a performer", async () => {
    window.localStorage.setItem(XRAY_KEY, "true");
    mockImages.detections.list.mockResolvedValue([
      box(1, 33),
      box(2, 33, { x: 0.1 }),
      box(3, 40),
      box(4, 41),
      box(5, undefined, { class: "hand", refKind: undefined }),
    ]);
    mockFaces.imageFaces.mockResolvedValue([
      face(33, { performerId: 3, performerName: "Jane Example" }),
      face(40, { label: "Person by the window" }),
      face(41),
    ]);
    await renderPage();

    expect(await screen.findAllByText("face 90% · Jane Example")).toHaveLength(2);
    expect(screen.getByText("face 90% · Person by the window")).toBeInTheDocument();
    expect(screen.getByText("face 90% · face #41")).toBeInTheDocument();
    expect(allBoxes()).toHaveLength(4);
  });

  it("names the box of a merged face after the face it was merged into", async () => {
    window.localStorage.setItem(XRAY_KEY, "true");
    mockImages.detections.list.mockResolvedValue([box(1, 50)]);
    mockFaces.get.mockImplementation((id: number) =>
      Promise.resolve(
        id === 33 ? face(33, { performerId: 3, performerName: "Jane Example" }) : face(id, { mergedIntoFaceId: 33 }),
      ),
    );
    await renderPage();

    expect(await screen.findByText("face 90% · Jane Example")).toBeInTheDocument();
  });

  it("shows the new name when the page opens again soon after a face was linked elsewhere", async () => {
    window.localStorage.setItem(XRAY_KEY, "true");
    mockFaces.imageFaces.mockResolvedValue([face(33, { label: "Person by the window" })]);
    const client = newClient();
    const view = await renderPage(client);
    await screen.findByText("face 90% · Person by the window");
    view.unmount();

    mockFaces.imageFaces.mockResolvedValue([face(33, { performerId: 3, performerName: "Jane Example" })]);
    mockImages.detections.list.mockResolvedValue([box(1, 33), box(2, 33, { x: 0 })]);
    await renderPage(client);
    await waitFor(() => expect(screen.getAllByText("face 90% · Jane Example")).toHaveLength(2));
  });

  it("moves the boxes when the image changes size", async () => {
    window.localStorage.setItem(XRAY_KEY, "true");
    await renderPage();
    const label = await screen.findByText("face 90% · Jane Example");

    Object.defineProperty(HTMLImageElement.prototype, "offsetWidth", { configurable: true, get: () => 200 });
    act(() => observers.forEach((notify) => notify()));
    expect(label.parentElement!.parentElement).toHaveStyle({ left: "0px", top: "100px", width: "200px" });
    expect(label.parentElement).toHaveStyle({ left: "100px", width: "20px" });
  });

  it("loads no names for the boxes while X-ray is off", async () => {
    mockImages.detections.list.mockResolvedValue([box(1, 50)]);
    await renderPage();
    await screen.findByRole("button", { name: "X-ray" });
    await screen.findAllByRole("tab", { name: /faces/i });

    expect(mockFaces.get).not.toHaveBeenCalled();
    expect(mockFaces.imageFaces).toHaveBeenCalledTimes(1);
  });

  it("has no button on an image without face boxes", async () => {
    window.localStorage.setItem(XRAY_KEY, "true");
    mockImages.detections.list.mockResolvedValue([]);
    await renderPage();

    await waitFor(() => expect(mockImages.detections.list).toHaveBeenCalledWith(12));
    expect(screen.queryByRole("button", { name: "X-ray" })).not.toBeInTheDocument();
    expect(allBoxes()).toHaveLength(0);
  });

  it("does not ask for boxes without the permission to read segments, and keeps the Faces tab", async () => {
    window.localStorage.setItem(XRAY_KEY, "true");
    permissions.denied.add("segments.read");
    await renderPage();

    expect((await screen.findAllByRole("tab", { name: /faces/i })).length).toBeGreaterThan(0);
    expect(mockImages.detections.list).not.toHaveBeenCalled();
    expect(screen.queryByRole("button", { name: "X-ray" })).not.toBeInTheDocument();
  });

  it("shows boxes without names when the user cannot read faces", async () => {
    window.localStorage.setItem(XRAY_KEY, "true");
    permissions.denied.add("faces.read");
    await renderPage();

    expect(await screen.findByText("face 90% · face #33")).toBeInTheDocument();
    expect(mockFaces.imageFaces).not.toHaveBeenCalled();
    expect(mockFaces.get).not.toHaveBeenCalled();
  });

  it("loads the boxes again after a face is separated or marked as not present", async () => {
    window.localStorage.setItem(XRAY_KEY, "true");
    mockFaces.markNotPresent.mockResolvedValue({});
    await renderPage();
    await screen.findByText("face 90% · Jane Example");

    mockImages.detections.list.mockResolvedValue([box(1, 60)]);
    mockFaces.imageFaces.mockResolvedValue([face(60, { performerId: 4, performerName: "Alex Sample" })]);
    fireEvent.click(screen.getByRole("button", { name: "Finish separating" }));
    expect(await screen.findByText("face 90% · Alex Sample")).toBeInTheDocument();

    fireEvent.click(screen.getAllByRole("tab", { name: /faces/i })[0]);
    mockImages.detections.list.mockResolvedValue([box(1, 61)]);
    mockFaces.imageFaces.mockResolvedValue([face(61, { label: "Someone else" })]);
    fireEvent.click(await screen.findByRole("button", { name: "Mark face not present in this image" }));
    expect(await screen.findByText("face 90% · Someone else")).toBeInTheDocument();
  });

  it("shares the setting with the viewer that opens over it", async () => {
    await renderPage();
    await screen.findByRole("button", { name: "X-ray" });
    fireEvent.keyDown(window, { key: "f" });
    await screen.findByRole("button", { name: "Close (Esc)" });

    const [onPage, inViewer] = screen.getAllByRole("button", { name: "X-ray" });
    fireEvent.click(inViewer);
    expect(onPage).toHaveAttribute("aria-pressed", "true");
    expect(inViewer).toHaveAttribute("aria-pressed", "true");
  });
});

describe("X-ray in the fullscreen viewer", () => {
  function renderViewer() {
    const onClose = vi.fn();
    withClient(
      <Lightbox
        images={[12, 13].map((id) => ({ id, src: `/${id}.jpg`, title: `Image ${id}` }))}
        initialIndex={0}
        open
        onClose={onClose}
      />,
    );
    return { onClose };
  }

  beforeEach(() => {
    mockImages.detections.list.mockImplementation((id: number) =>
      Promise.resolve([box(id, id === 12 ? 33 : 40, id === 12 ? {} : { x: 0 })]),
    );
    mockFaces.imageFaces.mockImplementation((id: number) =>
      Promise.resolve([
        id === 12
          ? face(33, { performerId: 3, performerName: "Jane Example" })
          : face(40, { performerId: 4, performerName: "Alex Sample" }),
      ]),
    );
  });

  it("asks for boxes only while X-ray is on, and only for the image it shows", async () => {
    renderViewer();
    await load(screen.getByAltText("Image 12"));
    expect(mockImages.detections.list).not.toHaveBeenCalled();

    fireEvent.click(xrayButton());
    expect(await screen.findByText("face 90% · Jane Example")).toBeInTheDocument();
    expect(mockImages.detections.list.mock.calls).toEqual([[12]]);

    fireEvent.keyDown(document, { key: "ArrowRight" });
    // The previous image stays up until the next has loaded, but its boxes are gone and the new ones wait.
    await waitFor(() => expect(mockImages.detections.list).toHaveBeenCalledWith(13));
    expect(allBoxes()).toHaveLength(0);

    await load(screen.getByAltText("Image 13"));
    expect(await screen.findByText("face 90% · Alex Sample")).toBeInTheDocument();
    expect(allBoxes()).toHaveLength(1);

    fireEvent.click(xrayButton());
    expect(allBoxes()).toHaveLength(0);
  });

  it("keeps the boxes on the image while it is zoomed and moved, and lets clicks through", async () => {
    window.localStorage.setItem(XRAY_KEY, "true");
    const { onClose } = renderViewer();
    const shown = screen.getByAltText("Image 12");
    await load(shown);
    const layer = (await screen.findByText("face 90% · Jane Example")).parentElement!.parentElement!;
    expect(layer).toHaveClass("pointer-events-none");
    expect(layer).toHaveStyle({ transform: shown.style.transform });

    fireEvent.click(shown);
    expect(shown).toHaveStyle({ transform: "scale(2) translate(0px, 0px)" });
    expect(layer.style.transform).toBe(shown.style.transform);

    Object.defineProperty(shown, "setPointerCapture", { value: vi.fn() });
    const pointer = { pointerId: 1, isPrimary: true, pointerType: "mouse" };
    fireEvent.pointerDown(shown, { ...pointer, clientX: 100, clientY: 100 });
    fireEvent.pointerMove(shown, { ...pointer, clientX: 160, clientY: 80 });
    expect(shown).toHaveStyle({ transform: "scale(2) translate(30px, -10px)" });
    expect(layer.style.transform).toBe(shown.style.transform);
    expect(layer).not.toHaveClass("transition-transform");
    fireEvent.pointerUp(shown, { ...pointer, clientX: 160, clientY: 80 });

    fireEvent.wheel(shown, { deltaY: -1 });
    expect(shown.style.transform).toContain("scale(2.25)");
    expect(layer.style.transform).toBe(shown.style.transform);
    expect(onClose).not.toHaveBeenCalled();
  });

  it("moves the boxes with the image during a swipe, and shows those of the next image after it", async () => {
    window.localStorage.setItem(XRAY_KEY, "true");
    renderViewer();
    const shown = screen.getByAltText("Image 12");
    await load(shown);
    const layer = (await screen.findByText("face 90% · Jane Example")).parentElement!.parentElement!;
    Object.defineProperty(shown, "setPointerCapture", { value: vi.fn() });
    const finger = { pointerId: 1, isPrimary: true, pointerType: "touch", clientY: 100 };
    fireEvent.pointerDown(shown, { ...finger, clientX: 300 });
    fireEvent.pointerMove(shown, { ...finger, clientX: 100 });
    expect(shown).toHaveStyle({ transform: "scale(1) translate(-200px, 0px)" });
    expect(layer.style.transform).toBe(shown.style.transform);

    await load(screen.getByAltText("Image 13"));
    fireEvent.pointerUp(shown, { ...finger, clientX: 100 });
    expect(await screen.findByText("face 90% · Alex Sample")).toBeInTheDocument();
    expect(allBoxes()).toHaveLength(1);
  });

  it("says when the image has no faces, and keeps the button for the next image", async () => {
    window.localStorage.setItem(XRAY_KEY, "true");
    mockImages.detections.list.mockResolvedValue([]);
    renderViewer();
    await load(screen.getByAltText("Image 12"));

    await waitFor(() => expect(xrayButton()).toHaveAttribute("title", "X-ray (no faces found)"));
  });

  it("has no button and asks for nothing without the permission to read segments", async () => {
    window.localStorage.setItem(XRAY_KEY, "true");
    permissions.denied.add("segments.read");
    renderViewer();
    await load(screen.getByAltText("Image 12"));

    expect(screen.queryByRole("button", { name: "X-ray" })).not.toBeInTheDocument();
    expect(mockImages.detections.list).not.toHaveBeenCalled();
    expect(allBoxes()).toHaveLength(0);
  });
});
