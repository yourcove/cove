import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type {
  Detection,
  Face,
  FaceAppearanceGroup,
  FaceAppearanceGroupItem,
  FaceHostTrack,
  FaceImageSources,
} from "../api/types";
import { useState } from "react";
import { FaceAppearanceBreakdown } from "../components/FaceAppearanceBreakdown";
import { type FaceMoveOutcome, MoveOutcomeList } from "../components/faceAppearanceMoves";
import { buildFaceCarouselSampleImageUrls } from "../components/faceComparisonImages";

const api = vi.hoisted(() => ({
  imageSources: vi.fn(),
  hostTracks: vi.fn(),
  appearanceGroupImages: vi.fn(),
  moveAppearances: vi.fn(),
  setCoverFromDetection: vi.fn(),
  deleteCover: vi.fn(),
  uploadCover: vi.fn(),
  findPerformers: vi.fn(),
}));

vi.mock("../api/client", () => ({
  faces: {
    ...api,
    detectionCropUrl: (detectionId: number) => `/crop/${detectionId}`,
  },
  performers: { find: api.findPerformers },
}));

function detection(id: number, hostId: number, observedAtSec: number, score: number, groupKey?: string): Detection {
  return {
    id,
    hostType: "video",
    hostId,
    observedAtSec,
    frameWidth: 1000,
    frameHeight: 1000,
    class: "face",
    score,
    x: 100,
    y: 100,
    w: 200,
    h: 200,
    groupKey,
  } as Detection;
}

function track(groupKey: string, detectionId: number, seconds: number): FaceHostTrack {
  return {
    groupKey,
    firstSeenSeconds: seconds,
    lastSeenSeconds: seconds + 2,
    representativeFrameSeconds: seconds,
    representativeDetectionId: detectionId,
    sampleCount: 2,
    detectionCount: 2,
    suggestedGroup: 0,
  };
}

function groupItem(
  hostType: "video" | "image",
  hostId: number,
  title: string,
  crops: FaceAppearanceGroupItem["crops"] = [],
  otherGalleryCount = 0,
): FaceAppearanceGroupItem {
  return {
    appearance: {
      appearanceId: hostId,
      hostType,
      hostId,
      title,
      thumbnailUrl: "",
      frameSampleCount: 4,
      retainedSpatialSampleCount: 4,
      segmentCount: 1,
    },
    crops,
    otherGalleryCount,
  };
}

function videoGroup(id: number, title: string): FaceAppearanceGroup {
  return {
    kind: "video",
    id,
    title,
    thumbnailUrl: "",
    hostCount: 1,
    frameSampleCount: 4,
    performers: [],
    items: [groupItem("video", id, title)],
  };
}

function galleryGroup(
  items: FaceAppearanceGroupItem[],
  overrides: Partial<FaceAppearanceGroup> = {},
): FaceAppearanceGroup {
  return {
    ...videoGroup(90, "Beach set"),
    kind: "gallery",
    hostCount: items.length,
    items,
    ...overrides,
  };
}

const galleryImages = (count: number) =>
  Array.from({ length: count }, (_, index) =>
    groupItem("image", 200 + index, `Image ${index}`, [{ groupKey: "k", detectionId: 300 + index }]),
  );

const face = { id: 5, coverImageUrl: "/faces/5/image" } as Face;
const videoGroups = [videoGroup(70, "First video"), videoGroup(71, "Second video")];
const unknownCover: FaceImageSources["cover"] = { hasStoredCover: true, detectionId: null, sourceOnFace: false };

function renderBreakdown(
  options: {
    canWrite?: boolean;
    canEditOccurrences?: boolean;
    detections?: Detection[];
    groups?: FaceAppearanceGroup[];
    searchTerm?: string;
  } = {},
) {
  const onNavigate = vi.fn();
  const onChanged = vi.fn();
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  // As the page does: the result of a move is shown outside the list.
  function Harness() {
    const [outcomes, setOutcomes] = useState<FaceMoveOutcome[] | null>(null);
    return (
      <>
        {outcomes ? (
          <MoveOutcomeList outcomes={outcomes} onNavigate={onNavigate} onDismiss={() => setOutcomes(null)} />
        ) : null}
        <FaceAppearanceBreakdown
          face={face}
          faceTitle="Mixed face"
          groups={options.groups ?? videoGroups}
          searchTerm={options.searchTerm}
          detections={options.detections ?? []}
          canWrite={options.canWrite ?? true}
          canEditOccurrences={options.canEditOccurrences ?? true}
          onNavigate={onNavigate}
          onChanged={onChanged}
          onMoved={setOutcomes}
        />
      </>
    );
  }
  render(
    <QueryClientProvider client={client}>
      <Harness />
    </QueryClientProvider>,
  );
  return { onNavigate, onChanged };
}

const select = (name: RegExp) => fireEvent.click(screen.getByRole("button", { name }));

describe("FaceAppearanceBreakdown", () => {
  beforeEach(() => {
    api.hostTracks.mockImplementation(async (_faceId: number, host: { hostId: number }) =>
      host.hostId === 70 ? [track("a", 11, 600), track("b", 12, 1844)] : [track("c", 21, 328)],
    );
    api.imageSources.mockImplementation(async (_faceId: number, ids: number[]) => ({
      cover: unknownCover,
      sources: ids.map((detectionId) => ({
        detectionId,
        hostType: "video",
        hostId: detectionId < 20 ? 70 : 71,
        hostTitle: detectionId < 20 ? "First video" : "Second video",
        observedAtSec: detectionId === 12 ? 1844 : 600,
        segmentId: detectionId === 12 ? 900 : null,
      })),
    }));
  });

  afterEach(() => {
    cleanup();
    vi.clearAllMocks();
  });

  it("shows each video's appearances and opens the face segment, or the video at that time", async () => {
    const { onNavigate } = renderBreakdown();

    const first = await screen.findByRole("region", { name: "First video" });
    fireEvent.click(await within(first).findByRole("link", { name: "Open First video at 30:44" }));
    expect(onNavigate).toHaveBeenLastCalledWith({ page: "segment", id: 900 });

    fireEvent.click(within(first).getByRole("link", { name: "Open First video at 10:00" }));
    expect(onNavigate).toHaveBeenLastCalledWith({ page: "video", id: 70, seekTo: 600 });
    expect(within(screen.getByRole("region", { name: "Second video" })).getAllByRole("listitem")).toHaveLength(1);
  });

  it("starts a long video as a sample spread across it, and still selects every appearance", async () => {
    api.hostTracks.mockImplementation(async (_faceId: number, host: { hostId: number }) =>
      host.hostId === 70 ? Array.from({ length: 30 }, (_, index) => track(`t${index}`, 100 + index, index * 60)) : [],
    );
    api.moveAppearances.mockResolvedValue({
      outcomes: [{ hostType: "video", hostId: 70, createdNewFace: true, alreadyMoved: false, targetFaceId: 40 }],
    });
    renderBreakdown();

    const first = await screen.findByRole("region", { name: "First video" });
    await within(first).findByText("Showing 12 of 30 appearances, spread across the video.");
    expect(within(first).getAllByRole("listitem")).toHaveLength(12);
    // The sample runs from the first appearance to the last.
    expect(within(first).getByRole("button", { name: /Select the appearance in First video at 29:00/ })).toBeTruthy();
    await waitFor(() =>
      expect(api.imageSources).toHaveBeenCalledWith(5, [100, 103, 105, 108, 111, 113, 116, 118, 121, 124, 126, 129]),
    );

    fireEvent.click(within(first).getByRole("button", { name: "Show all 30" }));
    expect(within(first).getAllByRole("listitem")).toHaveLength(30);
    fireEvent.click(within(first).getByRole("button", { name: "Show fewer" }));
    expect(within(first).getAllByRole("listitem")).toHaveLength(12);

    const cards = within(first).getAllByRole("button", { name: /^Select the appearance/ });
    fireEvent.keyDown(document, { key: "g" });
    fireEvent.keyDown(document, { key: "r" });
    expect(cards[0]).toHaveFocus();
    fireEvent.keyDown(cards[0], { key: "End" });
    expect(cards[11]).toHaveFocus();
    fireEvent.keyDown(cards[11], { key: " " });
    fireEvent.keyDown(cards[11], { key: "s" });
    fireEvent.keyDown(cards[11], { key: "b" });
    const choose = screen.getByRole("button", { name: "This is..." });
    expect(choose).toHaveFocus();
    fireEvent.keyDown(choose, { key: "Escape" });
    expect(choose).not.toBeInTheDocument();

    fireEvent.click(within(first).getByRole("button", { name: "Select all 30" }));
    fireEvent.click(screen.getByRole("button", { name: /Not this person/ }));
    fireEvent.click(screen.getByRole("button", { name: "Move" }));
    // Every appearance there is selected, so the whole video moves: no appearances are named.
    await waitFor(() =>
      expect(api.moveAppearances).toHaveBeenCalledWith(5, {
        moves: [{ hostType: "video", hostId: 70, groupKeys: undefined }],
        performerId: undefined,
      }),
    );
  });

  it("moves one of a video's appearances off the face and reports where it went", async () => {
    api.moveAppearances.mockResolvedValue({
      outcomes: [{ hostType: "video", hostId: 70, createdNewFace: false, alreadyMoved: false, targetFaceId: 40 }],
    });
    const { onChanged } = renderBreakdown();

    await screen.findByRole("button", { name: /Select the appearance in First video at 10:00/ });
    select(/Select the appearance in First video at 10:00/);
    fireEvent.click(screen.getByRole("button", { name: /Not this person/ }));
    fireEvent.click(screen.getByRole("button", { name: "Move" }));

    await waitFor(() =>
      expect(api.moveAppearances).toHaveBeenCalledWith(5, {
        moves: [{ hostType: "video", hostId: 70, groupKeys: ["a"] }],
        performerId: undefined,
      }),
    );
    expect(await screen.findByText(/joined the/)).toBeTruthy();
    expect(screen.getByText(/which was left as it is/)).toBeTruthy();
    expect(onChanged).toHaveBeenCalledWith(["video"]);
  });

  it("says who the selected appearances are, in one request that moves whole videos whole", async () => {
    api.moveAppearances.mockResolvedValue({
      outcomes: [
        { hostType: "video", hostId: 70, createdNewFace: false, alreadyMoved: false, targetFaceId: 40 },
        {
          hostType: "video",
          hostId: 71,
          createdNewFace: true,
          alreadyMoved: false,
          targetFaceId: 41,
          linkedPerformerName: "Right Person",
        },
      ],
    });
    api.findPerformers.mockResolvedValue({ items: [{ id: 9, name: "Right Person" }] });
    renderBreakdown();

    await screen.findByRole("button", { name: /Select the appearance in Second video/ });
    select(/Select the appearance in First video at 30:44/);
    select(/Select the appearance in Second video/);
    fireEvent.click(screen.getByRole("button", { name: /This is/ }));
    fireEvent.change(screen.getByRole("combobox", { name: "Search performers" }), { target: { value: "Right" } });
    fireEvent.click(await screen.findByRole("option", { name: "Right Person" }));
    fireEvent.click(screen.getByRole("button", { name: "Move" }));

    await waitFor(() =>
      expect(api.moveAppearances).toHaveBeenCalledWith(5, {
        moves: [
          { hostType: "video", hostId: 70, groupKeys: ["b"] },
          { hostType: "video", hostId: 71, groupKeys: undefined },
        ],
        performerId: 9,
      }),
    );
    expect(api.moveAppearances).toHaveBeenCalledTimes(1);
    // The appearances that joined a face which already existed do not relabel that face.
    const moved = await screen.findByRole("status", { name: "Moved appearances" });
    expect(within(moved).getAllByText(/linked to Right Person/)).toHaveLength(1);
    expect(within(moved).getByText(/which was left as it is/)).toBeTruthy();
  });

  it("keeps the performer results in place while the next keystroke's search loads", async () => {
    // Answered by search text, so no other performer lookup can take the held response.
    let finishSearch: () => void = () => {};
    api.findPerformers.mockImplementation(({ q }: { q: string }) =>
      q === "Rightm"
        ? new Promise((resolve) => {
            finishSearch = () => resolve({ items: [{ id: 10, name: "Rightmost Person" }] });
          })
        : Promise.resolve({ items: q === "Right" ? [{ id: 9, name: "Right Person" }] : [] }),
    );
    renderBreakdown();

    await screen.findByRole("button", { name: /Select the appearance in Second video/ });
    select(/Select the appearance in Second video/);
    fireEvent.click(screen.getByRole("button", { name: /This is/ }));
    const input = screen.getByRole("combobox", { name: "Search performers" });
    fireEvent.change(input, { target: { value: "Right" } });
    const firstResult = await screen.findByRole("option", { name: "Right Person" });

    fireEvent.change(input, { target: { value: "Rightm" } });

    // The earlier results stay mounted instead of flashing to a loading line, but cannot be picked: they
    // answer a search the reviewer has already typed past.
    expect(screen.queryByText("Loading...")).not.toBeInTheDocument();
    expect(screen.getByRole("option", { name: "Right Person" })).toBe(firstResult);
    expect(firstResult).toHaveAttribute("aria-disabled", "true");
    expect(screen.getByRole("listbox")).toHaveAttribute("aria-busy", "true");
    // Nor do they dim, or the list blinks on every keystroke.
    expect(firstResult.className).not.toMatch(/opacity/);

    finishSearch();
    expect(await screen.findByRole("option", { name: "Rightmost Person" })).not.toHaveAttribute("aria-disabled");
  });

  it("says a failed performer search failed and offers a retry, rather than reporting no matches", async () => {
    let failing = true;
    api.findPerformers.mockImplementation(({ q }: { q: string }) =>
      q === "Right" && failing
        ? Promise.reject(new Error("API Error 502: Bad Gateway"))
        : Promise.resolve({ items: q === "Right" ? [{ id: 9, name: "Right Person" }] : [] }),
    );
    renderBreakdown();

    await screen.findByRole("button", { name: /Select the appearance in Second video/ });
    select(/Select the appearance in Second video/);
    fireEvent.click(screen.getByRole("button", { name: /This is/ }));
    fireEvent.change(screen.getByRole("combobox", { name: "Search performers" }), { target: { value: "Right" } });

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("Could not search performers");
    expect(screen.queryByText("No performers found")).not.toBeInTheDocument();

    failing = false;
    fireEvent.click(within(alert).getByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("option", { name: "Right Person" })).toBeInTheDocument();
  });

  it("picks a performer with the keyboard, from the focused search", async () => {
    api.findPerformers.mockResolvedValue({ items: [{ id: 9, name: "Right Person", disambiguation: "Actor" }] });
    renderBreakdown();

    await screen.findByRole("button", { name: /Select the appearance in Second video/ });
    select(/Select the appearance in Second video/);
    fireEvent.click(screen.getByRole("button", { name: /This is/ }));
    const input = screen.getByRole("combobox", { name: "Search performers" });
    expect(input).toHaveFocus();
    fireEvent.change(input, { target: { value: "Right" } });
    expect(await screen.findByRole("option", { name: /Right Person.*\(Actor\)/ })).toBeInTheDocument();
    // Nothing is saved before the move is confirmed.
    expect(screen.queryByRole("option", { name: /Create/ })).not.toBeInTheDocument();
    fireEvent.keyDown(input, { key: "ArrowDown" });
    fireEvent.keyDown(input, { key: "Enter" });

    expect(await screen.findByText(/^Move .* to Right Person\?$/)).toBeInTheDocument();
    expect(api.moveAppearances).not.toHaveBeenCalled();
  });

  it("shows the new faces made by naming one person as the single face the server combined them into", async () => {
    api.moveAppearances.mockResolvedValue({
      outcomes: [
        {
          hostType: "video",
          hostId: 70,
          createdNewFace: true,
          alreadyMoved: false,
          targetFaceId: 41,
          linkedPerformerName: "Right Person",
        },
        {
          hostType: "video",
          hostId: 71,
          createdNewFace: true,
          alreadyMoved: false,
          targetFaceId: 41,
          linkedPerformerName: "Right Person",
        },
      ],
    });
    api.findPerformers.mockResolvedValue({ items: [{ id: 9, name: "Right Person" }] });
    renderBreakdown();

    await screen.findByRole("button", { name: /Select the appearance in Second video/ });
    select(/Select the appearance in First video at 10:00/);
    select(/Select the appearance in Second video/);
    fireEvent.click(screen.getByRole("button", { name: /This is/ }));
    fireEvent.change(screen.getByRole("combobox", { name: "Search performers" }), { target: { value: "Right" } });
    fireEvent.click(await screen.findByRole("option", { name: "Right Person" }));
    fireEvent.click(screen.getByRole("button", { name: "Move" }));

    const moved = await screen.findByRole("status", { name: "Moved appearances" });
    expect(within(moved).getAllByText(/linked to Right Person/)).toHaveLength(2);
    expect(
      within(moved)
        .getAllByRole("link", { name: "new face" })
        .map((link) => link.getAttribute("href")),
    ).toEqual(["/face/41", "/face/41"]);
  });

  it("does not combine new faces when no person is named, since they may be different people", async () => {
    api.moveAppearances.mockResolvedValue({
      outcomes: [
        { hostType: "video", hostId: 70, createdNewFace: true, alreadyMoved: false, targetFaceId: 41 },
        { hostType: "video", hostId: 71, createdNewFace: true, alreadyMoved: false, targetFaceId: 42 },
      ],
    });
    renderBreakdown();

    await screen.findByRole("button", { name: /Select the appearance in Second video/ });
    select(/Select the appearance in First video at 10:00/);
    select(/Select the appearance in Second video/);
    fireEvent.click(screen.getByRole("button", { name: /Not this person/ }));
    fireEvent.click(screen.getByRole("button", { name: "Move" }));

    expect(await screen.findAllByText(/moved to a/)).toHaveLength(2);
    expect(api.moveAppearances.mock.calls[0][1].performerId).toBeUndefined();
  });

  it("shows an appearance that came with a merged face by one of the face's own detections", async () => {
    api.hostTracks.mockResolvedValue([
      { groupKey: "merged", firstSeenSeconds: 600, sampleCount: 2, detectionCount: 0, suggestedGroup: 0 },
    ]);
    renderBreakdown({ detections: [detection(31, 70, 600, 0.9, "merged:span-1")] });

    const first = await screen.findByRole("region", { name: "First video" });
    expect(await within(first).findByRole("img", { name: "Face in First video at 10:00" })).toHaveProperty(
      "src",
      expect.stringContaining("/crop/31"),
    );
  });

  it("says so when a video's appearances had already moved with an earlier one, and shows a server error plainly", async () => {
    api.moveAppearances.mockResolvedValue({
      outcomes: [
        { hostType: "video", hostId: 70, createdNewFace: false, alreadyMoved: true },
        { hostType: "video", hostId: 71, createdNewFace: false, alreadyMoved: false, error: "The provider failed." },
      ],
    });
    renderBreakdown();

    await screen.findByRole("button", { name: /Select the appearance in Second video/ });
    select(/Select the appearance in First video at 10:00/);
    select(/Select the appearance in Second video/);
    fireEvent.click(screen.getByRole("button", { name: /Not this person/ }));
    fireEvent.click(screen.getByRole("button", { name: "Move" }));

    expect(await screen.findByText(/already moved along with/)).toBeTruthy();
    expect(screen.getByText("The provider failed.")).toBeTruthy();
    // What failed stays ticked for another try; what is done does not.
    expect(screen.getByText(/1 appearance in 1 place selected/)).toBeTruthy();
  });

  it("reports a request that failed as a whole against every video in it, and keeps them ticked", async () => {
    api.moveAppearances.mockRejectedValue(new Error('API Error 500: {"error":"The server is restarting."}'));
    renderBreakdown();

    await screen.findByRole("button", { name: /Select the appearance in Second video/ });
    select(/Select the appearance in First video at 10:00/);
    select(/Select the appearance in Second video/);
    fireEvent.click(screen.getByRole("button", { name: /Not this person/ }));
    fireEvent.click(screen.getByRole("button", { name: "Move" }));

    expect(await screen.findAllByText("The server is restarting.")).toHaveLength(2);
    expect(screen.getByText(/2 appearances in 2 places selected/)).toBeTruthy();
  });

  it("says when the cover's source is not recorded, removes it, and sets it from an appearance", async () => {
    api.deleteCover.mockResolvedValue(undefined);
    api.setCoverFromDetection.mockResolvedValue(undefined);
    const { onChanged } = renderBreakdown();

    expect(await screen.findByText(/source not recorded/)).toBeTruthy();
    fireEvent.click(screen.getByRole("button", { name: "Remove cover" }));
    expect(api.deleteCover).not.toHaveBeenCalled();
    fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Remove cover" }));
    await waitFor(() => expect(api.deleteCover).toHaveBeenCalledWith(5));

    fireEvent.click(await screen.findByRole("button", { name: "Use as cover: First video at 30:44" }));
    await waitFor(() => expect(api.setCoverFromDetection).toHaveBeenCalledWith(5, 12));
    await waitFor(() => expect(onChanged).toHaveBeenCalledTimes(2));
  });

  it("does not take one ticked detection group for the whole video when the extension reports no appearances", async () => {
    api.hostTracks.mockResolvedValue([]);
    api.moveAppearances.mockResolvedValue({
      outcomes: [{ hostType: "video", hostId: 70, createdNewFace: true, alreadyMoved: false, targetFaceId: 40 }],
    });
    renderBreakdown({ detections: [detection(11, 70, 600, 0.9, "a"), detection(12, 70, 1844, 0.8, "b")] });

    await screen.findByRole("button", { name: /Select the appearance in First video at 10:00/ });
    select(/Select the appearance in First video at 10:00/);
    fireEvent.click(screen.getByRole("button", { name: /Not this person/ }));
    fireEvent.click(screen.getByRole("button", { name: "Move" }));

    await waitFor(() =>
      expect(api.moveAppearances).toHaveBeenCalledWith(5, {
        moves: [{ hostType: "video", hostId: 70, groupKeys: ["a"] }],
        performerId: undefined,
      }),
    );
  });

  it("without an extension that edits appearances, groups the face's own detections and offers no selection", async () => {
    renderBreakdown({
      canEditOccurrences: false,
      detections: [
        detection(11, 70, 600, 0.9, "t1:span-1"),
        detection(13, 70, 610, 0.8, "t1:span-2"),
        detection(12, 70, 1844, 0.7, "t2"),
      ],
    });

    const first = await screen.findByRole("region", { name: "First video" });
    await waitFor(() => expect(within(first).getAllByRole("listitem")).toHaveLength(2));
    expect(api.hostTracks).not.toHaveBeenCalled();
    expect(screen.queryByRole("button", { name: /Select the appearance/ })).toBeNull();
    expect(screen.queryByRole("button", { name: "Select all" })).toBeNull();
  });

  it("shows a gallery's images in one section without a request for each, and links to the gallery and each image", async () => {
    const { onNavigate } = renderBreakdown({
      groups: [
        galleryGroup(
          [groupItem("image", 200, "Sunset", [{ groupKey: "k", detectionId: 300 }], 1), ...galleryImages(3).slice(1)],
          {
            date: "2030-05-01",
          },
        ),
      ],
    });

    const section = await screen.findByRole("region", { name: "Beach set" });
    expect(within(section).getByRole("img", { name: "Gallery" })).toBeInTheDocument();
    expect(within(section).getByText("2030-05-01 · 3 images")).toBeInTheDocument();
    expect(within(section).getAllByRole("listitem")).toHaveLength(3);
    expect(within(section).getByText("Also in 1 other gallery")).toBeInTheDocument();
    fireEvent.click(within(section).getByRole("link", { name: "Beach set" }));
    expect(onNavigate).toHaveBeenLastCalledWith({ page: "gallery", id: 90 });
    fireEvent.click(within(section).getByRole("link", { name: "Sunset" }));
    expect(onNavigate).toHaveBeenLastCalledWith({ page: "image", id: 200 });
    expect(api.hostTracks).not.toHaveBeenCalled();
    expect(api.appearanceGroupImages).not.toHaveBeenCalled();
  });

  it("moves single appearances of a gallery's images, and an image whole when all of it is selected", async () => {
    api.moveAppearances.mockResolvedValue({ outcomes: [] });
    renderBreakdown({
      groups: [
        galleryGroup([
          groupItem("image", 200, "Two faces", [
            { groupKey: "a", detectionId: 300 },
            { groupKey: "b", detectionId: 301 },
          ]),
          groupItem("image", 201, "One face", [{ groupKey: "a", detectionId: 302 }]),
          groupItem("image", 202, "Unnamed", [{ groupKey: null, detectionId: 303 }]),
        ]),
      ],
    });
    await screen.findByRole("region", { name: "Beach set" });

    fireEvent.click(screen.getAllByRole("button", { name: "Select the appearance in Two faces" })[1]);
    select(/Select the appearance in One face/);
    select(/Select the appearance in Unnamed/);
    select(/Not this person/);
    select(/^Move$/);

    await waitFor(() =>
      expect(api.moveAppearances).toHaveBeenCalledWith(5, {
        moves: [
          { hostType: "image", hostId: 200, groupKeys: ["b"] },
          { hostType: "image", hostId: 201, groupKeys: undefined },
          { hostType: "image", hostId: 202, groupKeys: undefined },
        ],
        performerId: undefined,
      }),
    );
  });

  it("loads the rest of a large gallery when they are asked for", async () => {
    api.appearanceGroupImages.mockResolvedValue(galleryImages(30));
    renderBreakdown({ groups: [galleryGroup(galleryImages(12), { hostCount: 30 })], searchTerm: "beach" });

    const section = await screen.findByRole("region", { name: "Beach set" });
    expect(within(section).getByText("Showing 12 of 30 images.")).toBeInTheDocument();
    fireEvent.click(within(section).getByRole("button", { name: "Show all 30" }));
    await waitFor(() => expect(within(section).getAllByRole("listitem")).toHaveLength(30));
    expect(api.appearanceGroupImages).toHaveBeenCalledWith(5, 90, "beach");
    fireEvent.click(within(section).getByRole("button", { name: "Show fewer" }));
    expect(within(section).getAllByRole("listitem")).toHaveLength(12);
  });

  it("selects every image of a large gallery, also those not shown", async () => {
    api.appearanceGroupImages.mockResolvedValue(galleryImages(30));
    renderBreakdown({ groups: [galleryGroup(galleryImages(12), { hostCount: 30 })] });

    const section = await screen.findByRole("region", { name: "Beach set" });
    fireEvent.click(within(section).getByRole("button", { name: "Select all 30" }));
    expect(await screen.findByText("30 appearances in 30 places selected")).toBeInTheDocument();
    expect(within(section).getAllByRole("listitem")).toHaveLength(12);
    fireEvent.click(within(section).getByRole("button", { name: "Select none" }));
    expect(screen.queryByRole("region", { name: "Selected appearances" })).not.toBeInTheDocument();
  });

  it("says so and selects nothing when the rest of a gallery cannot be loaded", async () => {
    api.appearanceGroupImages.mockRejectedValue(new Error("offline"));
    renderBreakdown({ groups: [galleryGroup(galleryImages(12), { hostCount: 30 })] });

    fireEvent.click(await screen.findByRole("button", { name: "Select all 30" }));
    expect(await screen.findByText("Could not load the other images in this gallery")).toBeInTheDocument();
    expect(screen.queryByRole("region", { name: "Selected appearances" })).not.toBeInTheDocument();
  });

  it("shows a video with its icon and all of its performers as badges", async () => {
    const performers = Array.from({ length: 14 }, (_, index) => ({ id: index + 1, name: `Performer ${index + 1}` }));
    const { onNavigate } = renderBreakdown({ groups: [{ ...videoGroups[0], performers }] });

    const section = await screen.findByRole("region", { name: "First video" });
    expect(within(section).getByRole("img", { name: "Video" })).toBeInTheDocument();
    expect(within(section).getAllByRole("link", { name: /^Performer / })).toHaveLength(14);
    fireEvent.click(within(section).getByRole("link", { name: "Performer 2" }));
    expect(onNavigate).toHaveBeenLastCalledWith({ page: "performer", id: 2 });
  });

  it("folds away a long list of results, with what failed first", () => {
    const outcomes: FaceMoveOutcome[] = Array.from({ length: 30 }, (_, index) => ({
      host: { hostType: "image", hostId: index, title: `Image ${index}` },
      ...(index === 29 ? { error: "No match." } : { targetFaceId: 40, createdNewFace: true }),
    }));
    render(<MoveOutcomeList outcomes={outcomes} onNavigate={vi.fn()} onDismiss={vi.fn()} />);

    expect(screen.getAllByRole("listitem")).toHaveLength(10);
    expect(screen.getAllByRole("listitem")[0]).toHaveTextContent("Image 29: No match.");
    expect(screen.getByText("1 of 30 had a problem.")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Show all 30" }));
    expect(screen.getAllByRole("listitem")).toHaveLength(30);
  });
});

describe("buildFaceCarouselSampleImageUrls", () => {
  const ranked = [1, 2, 3, 4].map((id) => detection(id, 70, id * 10, 0.9 - id * 0.01));
  const crop = (id: number) => `/crop/${id}`;

  it("leaves out the best detection after a cover of unknown source, and the cover's own detection when it is known", () => {
    expect(buildFaceCarouselSampleImageUrls(null, ranked, crop)).toEqual(["/crop/1", "/crop/2", "/crop/3"]);
    expect(buildFaceCarouselSampleImageUrls(face, ranked, crop)).toEqual(["/crop/2", "/crop/3"]);
    expect(buildFaceCarouselSampleImageUrls(face, ranked, crop, 2)).toEqual(["/crop/1", "/crop/3"]);
  });
});
