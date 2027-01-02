import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { FaceDetailRoute } from "../pages/FaceDetailPage";
import { navigateToUrl, routeFromHistoryState } from "../router/location";

const { mockFaces, mockPerformers, mockEntityEngagement, mockGoBack, mockAuth, noDeleteImpact } = vi.hoisted(() => ({
  noDeleteImpact: {
    detectionCount: 0,
    embeddingCount: 0,
    segmentCount: 0,
    hasCoverImage: false,
    releasedMergedFaceCount: 0,
  },
  mockFaces: {
    get: vi.fn(),
    similar: vi.fn(),
    review: vi.fn(),
    assignments: vi.fn(),
    suspiciousAppearances: vi.fn(),
    similarAppearances: vi.fn(),
    held: vi.fn(),
    mergeHeld: vi.fn(),
    detectionCropUrl: (id: number) => "/crop/" + id,
    keepSuspiciousAppearances: vi.fn(),
    appearances: vi.fn(),
    appearanceGroups: vi.fn(),
    detections: vi.fn(),
    imageSources: async () => ({ cover: { hasStoredCover: false, sourceOnFace: false }, sources: [] }),
    deleteImpact: vi.fn(),
    update: vi.fn(),
    createPerformer: vi.fn(),
    link: vi.fn(),
    batchLink: vi.fn(),
    recordSuggestionDecision: vi.fn(),
    setIgnored: vi.fn(),
    mergeInto: vi.fn(),
    mergedFaces: vi.fn(),
    undoMerge: vi.fn(),
    delete: vi.fn(),
    list: vi.fn(),
    capabilities: vi.fn(),
    markNotPresent: vi.fn(),
    moveAppearances: vi.fn(),
    hostTracks: vi.fn(),
    split: vi.fn(),
    suggestions: vi.fn(),
  },
  mockPerformers: {
    find: vi.fn(),
  },
  mockEntityEngagement: {
    get: vi.fn(),
    setFavorite: vi.fn(),
    setRating: vi.fn(),
  },
  mockGoBack: vi.fn(),
  mockAuth: { canWrite: false, readsPerformers: true },
}));

vi.mock("../hooks/useDocumentTitle", () => ({
  useDocumentTitle: () => {},
}));

vi.mock("../hooks/useResolvedKeybindingOverrides", () => ({
  useResolvedKeybindingOverrides: () => ({}),
}));

vi.mock("../api/client", () => ({
  faces: mockFaces,
  performers: mockPerformers,
  entityEngagement: mockEntityEngagement,
}));

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({
    user: { kind: "user" },
    hasPermission: (permission: string) =>
      permission === "performers.read" ? mockAuth.readsPerformers : permission.endsWith(".read") || mockAuth.canWrite,
  }),
}));

vi.mock("../hooks/useBackNavigation", () => ({
  useBackNavigation: () => ({
    backLabel: "Back to faces",
    goBack: mockGoBack,
  }),
}));

function renderPage() {
  const queryClient = new QueryClient({
    defaultOptions: {
      // The app's client keeps data fresh for 30 seconds, so a tab that mounts does not refetch what the page has.
      queries: { retry: false, staleTime: 30_000 },
      mutations: { retry: false },
    },
  });
  const onNavigate = vi.fn();

  mockFaces.list.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 500 });

  // Rendered as App renders it: a route that gives each face its own page.
  const page = (faceId: number) => (
    <QueryClientProvider client={queryClient}>
      <FaceDetailRoute id={faceId} onNavigate={onNavigate} />
    </QueryClientProvider>
  );
  const { rerender, unmount } = render(page(7));

  return { onNavigate, unmount, queryClient, showFace: (faceId: number) => rerender(page(faceId)) };
}

describe("FaceDetailPage", () => {
  beforeEach(() => {
    mockFaces.mergedFaces.mockResolvedValue([]);
    mockFaces.similar.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 18 });
  });

  afterEach(() => {
    window.history.replaceState(null, "", "/");
    // Reset, not only clear: an implementation one test installs must not answer the next test's requests.
    vi.resetAllMocks();
    vi.restoreAllMocks();
    mockAuth.canWrite = false;
    mockAuth.readsPerformers = true;
  });

  it("shows a retryable load error and recovers", async () => {
    mockFaces.get.mockRejectedValueOnce(new Error("API Error 502: upstream API Error 404")).mockResolvedValueOnce({
      id: 7,
      label: "Recovered face",
      ignored: false,
      detectionCount: 0,
      videoCount: 0,
      appearanceCount: 0,
      frameSampleCount: 0,
      imageCount: 0,
      createdAt: "2026-04-01T12:00:00Z",
      updatedAt: "2026-04-02T12:00:00Z",
    });
    mockFaces.similar.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 18 });
    mockFaces.detections.mockResolvedValue([]);
    mockFaces.appearances.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
    mockFaces.appearanceGroups.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
    mockEntityEngagement.get.mockResolvedValue(null);

    renderPage();

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("Could not load face");
    expect(screen.queryByText("Face not found")).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("heading", { name: "Recovered face" })).toBeInTheDocument();
  });

  it("keeps the not-found state for a genuine missing face", async () => {
    mockFaces.get.mockRejectedValue(new Error("API Error 404: Not Found"));
    mockFaces.similar.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 18 });
    mockFaces.appearances.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
    mockFaces.appearanceGroups.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
    mockEntityEngagement.get.mockResolvedValue(null);

    renderPage();

    expect(await screen.findByText("Face not found")).toBeInTheDocument();
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });

  describe("a face merged into another face", () => {
    const baseFace = {
      label: "",
      ignored: false,
      detectionCount: 0,
      videoCount: 0,
      appearanceCount: 0,
      frameSampleCount: 0,
      imageCount: 0,
      createdAt: "2026-04-01T12:00:00Z",
      updatedAt: "2026-04-02T12:00:00Z",
    };
    const mainFace = {
      ...baseFace,
      id: 9,
      label: "Main face",
      performerId: 12,
      performerName: "Jane Doe",
      appearanceCount: 40,
    };
    const fragment = { ...baseFace, id: 7, label: "Fragment", performerId: 12, performerName: "Jane Doe" };
    const notice = "The face you opened was merged into this face, so this face opened instead.";
    // jsdom does not scroll; the page scrolls to the top when it opens another face.
    let scrollTo: ReturnType<typeof vi.spyOn>;
    beforeEach(() => {
      scrollTo = vi.spyOn(window, "scrollTo").mockImplementation(() => {});
    });

    function mockFacesWhere(fragmentMergedInto: () => number | undefined, otherFace: (faceId: number) => unknown) {
      mockFaces.get.mockImplementation(async (faceId: number) =>
        faceId === 7 ? { ...fragment, mergedIntoFaceId: fragmentMergedInto() } : otherFace(faceId),
      );
      mockFaces.similar.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 18 });
      mockFaces.detections.mockResolvedValue([]);
      mockFaces.appearances.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
      mockFaces.appearanceGroups.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
      mockEntityEngagement.get.mockResolvedValue(null);
      mockFaces.capabilities.mockResolvedValue({ canEditOccurrences: false, canSuggest: false });
      mockFaces.deleteImpact.mockResolvedValue(noDeleteImpact);
    }

    it("opens the face it was merged into, on the same tab, in place of the merged face", async () => {
      mockFacesWhere(
        () => 9,
        () => mainFace,
      );
      const filters = encodeURIComponent(JSON.stringify({ linkedCriterion: { value: false } }));
      window.history.replaceState(null, "", `/face/7?tab=similar&filters=${filters}&page=3`);
      const historyLength = window.history.length;

      const { showFace } = renderPage();

      await waitFor(() => expect(window.location.pathname).toBe("/face/9"));
      // The tab and filters carry over; the page number belonged to the merged face's list.
      expect(window.location.search).toBe(`?tab=similar&filters=${filters}`);
      expect(window.history.length).toBe(historyLength);
      expect(routeFromHistoryState(window.history.state)).toMatchObject({ page: "face", id: 9 });
      expect(scrollTo).toHaveBeenCalledWith(0, 0);

      // App renders the route the URL now names.
      showFace(9);
      const note = (await screen.findByText(notice)).parentElement as HTMLElement;
      expect(note).toHaveFocus();
      fireEvent.click(within(note).getByRole("button", { name: "Dismiss merge notice" }));
      expect(screen.queryByText(notice)).not.toBeInTheDocument();
      // Focus moves to the selected tab rather than being lost with the note.
      expect(screen.getByRole("tab", { name: /Similar Performers/i })).toHaveFocus();

      // A later, ordinary visit to the face says nothing.
      showFace(8);
      showFace(9);
      expect(await screen.findByRole("heading", { name: "Jane Doe" })).toBeInTheDocument();
      expect(screen.queryByText(notice)).not.toBeInTheDocument();
    });

    // A face extension merges a face into the performer's other faces in the background right after it is
    // linked; the job drawer refreshes the open face when that job ends.
    it("moves on when an open page's face is merged in the background", async () => {
      let mergedInto: number | undefined;
      mockFacesWhere(
        () => mergedInto,
        () => mainFace,
      );
      window.history.replaceState(null, "", "/face/7?tab=similar");
      const { queryClient } = renderPage();
      expect(await screen.findByRole("heading", { name: "Jane Doe" })).toBeInTheDocument();

      mergedInto = 9;
      await act(() => queryClient.invalidateQueries());

      await waitFor(() => expect(window.location.pathname).toBe("/face/9"));
      expect(window.location.search).toBe("?tab=similar");
    });

    it("stays and offers the face it was merged into while the user is busy on the page", async () => {
      mockAuth.canWrite = true;
      let mergedInto: number | undefined;
      mockFacesWhere(
        () => mergedInto,
        () => mainFace,
      );
      window.history.replaceState(null, "", "/face/7");
      const { queryClient } = renderPage();
      expect(await screen.findByRole("heading", { name: "Jane Doe" })).toBeInTheDocument();
      fireEvent.click(screen.getByTitle("More actions"));
      fireEvent.click(screen.getByRole("button", { name: "Merge" }));
      expect(await screen.findByText("Merge into another face")).toBeInTheDocument();

      mergedInto = 9;
      await act(() => queryClient.invalidateQueries());

      const openThatFace = await screen.findByRole("button", { name: "Open that face" });
      expect(window.location.pathname).toBe("/face/7");
      // Closing the dialog does not make the page leave after all; the user decides.
      fireEvent.keyDown(window, { key: "Escape" });
      await waitFor(() => expect(screen.queryByText("Merge into another face")).not.toBeInTheDocument());
      expect(window.location.pathname).toBe("/face/7");
      fireEvent.click(openThatFace);
      expect(window.location.pathname).toBe("/face/9");
    });

    it("stays while similar faces are ticked for a batch not yet sent", async () => {
      mockAuth.canWrite = true;
      let mergedInto: number | undefined;
      mockFacesWhere(
        () => mergedInto,
        () => mainFace,
      );
      mockFaces.review.mockResolvedValue({
        items: [similarFace({ id: 17, label: "Lookalike A" })],
        totalCount: 1,
        page: 1,
        perPage: 18,
      });
      window.history.replaceState(null, "", "/face/7?tab=review");
      const { queryClient } = renderPage();
      fireEvent.click(await findSelectButton("Lookalike A"));

      mergedInto = 9;
      await act(() => queryClient.invalidateQueries({ queryKey: ["face", 7], exact: true }));

      expect(await screen.findByRole("button", { name: "Open that face" })).toBeInTheDocument();
      expect(window.location.pathname).toBe("/face/7");
    });

    it("replaces the merged face's history entry after the user merges it", async () => {
      mockAuth.canWrite = true;
      mockFacesWhere(
        () => undefined,
        () => mainFace,
      );
      // Listed unlinked, so the candidate shows its own label.
      const candidate = { ...mainFace, performerId: undefined, performerName: undefined };
      mockFaces.mergeInto.mockResolvedValue({ ...fragment, mergedIntoFaceId: 9 });
      window.history.replaceState(null, "", "/face/7");
      const historyLength = window.history.length;
      const { onNavigate, showFace } = renderPage();
      mockFaces.list.mockResolvedValue({ items: [candidate], totalCount: 1, page: 1, perPage: 6 });
      expect(await screen.findByRole("heading", { name: "Jane Doe" })).toBeInTheDocument();

      fireEvent.click(screen.getByTitle("More actions"));
      fireEvent.click(screen.getByRole("button", { name: "Merge" }));
      fireEvent.change(screen.getByPlaceholderText("Search by face label or performer"), {
        target: { value: "Main" },
      });
      fireEvent.click(await screen.findByText("Main face"));

      await waitFor(() => expect(window.location.pathname).toBe("/face/9"));
      expect(window.history.length).toBe(historyLength);
      expect(onNavigate).not.toHaveBeenCalled();
      // The user merged it, so the face that opens has nothing to explain.
      showFace(9);
      expect(await screen.findByRole("heading", { name: "Jane Doe" })).toBeInTheDocument();
      expect(screen.queryByText(notice)).not.toBeInTheDocument();
    });

    it("leaves the page the user went on to alone when their merge finishes later", async () => {
      mockAuth.canWrite = true;
      mockFacesWhere(
        () => undefined,
        () => mainFace,
      );
      const candidate = { ...mainFace, performerId: undefined, performerName: undefined };
      let finishMerge: (face: unknown) => void = () => {};
      mockFaces.mergeInto.mockReturnValue(new Promise((resolve) => (finishMerge = resolve)));
      window.history.replaceState(null, "", "/face/7");
      const { unmount } = renderPage();
      mockFaces.list.mockResolvedValue({ items: [candidate], totalCount: 1, page: 1, perPage: 6 });
      expect(await screen.findByRole("heading", { name: "Jane Doe" })).toBeInTheDocument();
      fireEvent.click(screen.getByTitle("More actions"));
      fireEvent.click(screen.getByRole("button", { name: "Merge" }));
      fireEvent.change(screen.getByPlaceholderText("Search by face label or performer"), {
        target: { value: "Main" },
      });
      fireEvent.click(await screen.findByText("Main face"));

      act(() => navigateToUrl("/faces?q=jane&page=3"));
      unmount();
      await act(async () => finishMerge({ ...fragment, mergedIntoFaceId: 9 }));

      expect(window.location.pathname + window.location.search).toBe("/faces?q=jane&page=3");
    });

    it("stays and says so when the face it was merged into cannot be opened", async () => {
      mockFacesWhere(
        () => 9,
        () => {
          throw new Error("API Error 403: Forbidden");
        },
      );
      window.history.replaceState(null, "", "/face/7");

      renderPage();

      expect(await screen.findByText(/You cannot open that face\./)).toBeInTheDocument();
      expect(screen.getByText(/This face was merged into another face/)).toBeInTheDocument();
      expect(window.location.pathname).toBe("/face/7");
    });

    it("offers to try again when the face it was merged into fails to load", async () => {
      let failures = 1;
      mockFacesWhere(
        () => 9,
        () => {
          if (failures-- > 0) throw new Error("API Error 502: Bad Gateway");
          return mainFace;
        },
      );
      window.history.replaceState(null, "", "/face/7");

      renderPage();

      fireEvent.click(await screen.findByRole("button", { name: "Try again" }));
      await waitFor(() => expect(window.location.pathname).toBe("/face/9"));
    });
  });

  it("renders face metadata and similar faces", async () => {
    mockFaces.get.mockResolvedValue({
      id: 7,
      label: "Jane Cluster",
      performerId: 12,
      performerName: "Jane Doe",
      coverImageUrl: "/img/faces/7.jpg",
      ignored: false,
      mergedIntoFaceId: undefined,
      detectionCount: 18,
      videoCount: 4,
      appearanceCount: 6,
      frameSampleCount: 11,
      imageCount: 2,
      topSuggestion: undefined,
      primarySourceKey: "detector.facebox",
      createdAt: "2026-04-01T12:00:00Z",
      updatedAt: "2026-04-02T12:00:00Z",
    });
    mockFaces.similar.mockResolvedValue({
      items: [
        {
          id: 17,
          label: "Similar Jane",
          performerId: undefined,
          performerName: undefined,
          coverImageUrl: "/img/faces/17.jpg",
          ignored: false,
          mergedIntoFaceId: undefined,
          detectionCount: 9,
          videoCount: 3,
          imageCount: 1,
          primarySourceKey: "detector.facebox",
          createdAt: "2026-03-30T12:00:00Z",
          updatedAt: "2026-04-03T12:00:00Z",
          appearanceCount: 4,
          frameSampleCount: 7,
          distance: 0.1234,
        },
      ],
      totalCount: 20,
      page: 1,
      perPage: 18,
    });
    mockFaces.detections.mockResolvedValue([]);
    mockFaces.appearances.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
    mockFaces.appearanceGroups.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
    mockEntityEngagement.get.mockResolvedValue(null);

    const { onNavigate } = renderPage();

    // A linked face shows the performer's name (faceDisplayName prefers performerName over label).
    expect(await screen.findByRole("heading", { name: "Jane Doe" })).toBeInTheDocument();

    fireEvent.click(screen.getByRole("tab", { name: /Similar Performers/i }));

    expect(await screen.findByText(/One face per other performer/)).toBeInTheDocument();
    expect(await screen.findByText("Similar Jane")).toBeInTheDocument();
    expect(screen.getAllByRole("button", { name: "Page 2" })).toHaveLength(2);
    expect(screen.getByRole("navigation", { name: "Pagination above results" })).toBeInTheDocument();
    expect(screen.getByRole("navigation", { name: "Pagination" })).toBeInTheDocument();
    expect(mockFaces.similar).toHaveBeenCalledWith(7, expect.objectContaining({ k: 250, otherPerformer: true }));
    expect(screen.getByRole("option", { name: "Random" })).toBeInTheDocument();
    expect(screen.getAllByRole("combobox").length).toBeGreaterThanOrEqual(2);

    // A similar face opens on its own Similar Performers tab, so a chain of similar faces stays one click apart.
    const similarLink = screen.getByRole("link", { name: "Open face Similar Jane" });
    expect(similarLink).toHaveAttribute("href", "/face/17?tab=similar");
    fireEvent.click(similarLink);
    expect(onNavigate).toHaveBeenCalledWith({ page: "face", id: 17, detailTab: "similar" });

    onNavigate.mockClear();
    fireEvent.click(screen.getByRole("button", { name: "List" }));
    fireEvent.click(await screen.findByRole("button", { name: /^Similar Jane/ }));
    expect(onNavigate).toHaveBeenCalledTimes(1);
    expect(onNavigate).toHaveBeenCalledWith({ page: "face", id: 17, detailTab: "similar" });
  });

  it("lists the merged faces on the History tab and not on the overview", async () => {
    mockFaces.get.mockResolvedValue({
      id: 7,
      label: "Jane Cluster",
      ignored: false,
      detectionCount: 0,
      videoCount: 0,
      appearanceCount: 0,
      frameSampleCount: 0,
      imageCount: 0,
      createdAt: "2026-04-01T12:00:00Z",
      updatedAt: "2026-04-02T12:00:00Z",
    });
    mockFaces.detections.mockResolvedValue([]);
    mockFaces.appearances.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
    mockEntityEngagement.get.mockResolvedValue(null);
    mockFaces.mergedFaces.mockResolvedValue([{ id: 8, label: "Fragment", cause: "Merged by a user", canUndo: true }]);

    renderPage();

    expect(await screen.findByRole("heading", { name: "Jane Cluster" })).toBeInTheDocument();
    expect(screen.queryByRole("region", { name: "Merged faces" })).toBeNull();
    // The list can be long, so it is asked for only when the tab is opened.
    expect(mockFaces.mergedFaces).not.toHaveBeenCalled();

    fireEvent.click(screen.getByRole("tab", { name: "History" }));

    const section = await screen.findByRole("region", { name: "Merged faces" });
    expect(await within(section).findByText("Fragment")).toBeInTheDocument();
    expect(window.location.search).toBe("?tab=history");
  });

  it("uses the back navigation hook", async () => {
    mockFaces.get.mockResolvedValue({
      id: 7,
      label: "Jane Cluster",
      performerId: undefined,
      performerName: undefined,
      coverImageUrl: undefined,
      ignored: false,
      mergedIntoFaceId: undefined,
      detectionCount: 3,
      videoCount: 1,
      appearanceCount: 1,
      frameSampleCount: 1,
      imageCount: 0,
      topSuggestion: undefined,
      primarySourceKey: undefined,
      createdAt: "2026-04-01T12:00:00Z",
      updatedAt: "2026-04-02T12:00:00Z",
    });
    mockFaces.similar.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 18 });
    mockFaces.detections.mockResolvedValue([]);
    mockFaces.appearances.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
    mockFaces.appearanceGroups.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
    mockEntityEngagement.get.mockResolvedValue(null);

    renderPage();
    await screen.findByRole("heading", { name: "Jane Cluster" });

    fireEvent.click(screen.getByRole("button", { name: "Back to faces" }));
    expect(mockGoBack).toHaveBeenCalled();
  });

  function mockLinkedFaceWithSimilar(items: Record<string, unknown>[]) {
    mockAuth.canWrite = true;
    mockFaces.get.mockResolvedValue(linkedFace);
    mockFaces.capabilities.mockResolvedValue({ canEditOccurrences: false, canSuggest: false });
    mockFaces.deleteImpact.mockResolvedValue(noDeleteImpact);
    mockFaces.similar.mockResolvedValue({ items, totalCount: items.length, page: 1, perPage: 18 });
    mockFaces.review.mockResolvedValue({ items, totalCount: items.length, page: 1, perPage: 18 });
    mockFaces.detections.mockResolvedValue([]);
    mockFaces.appearances.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
    mockFaces.appearanceGroups.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
    mockEntityEngagement.get.mockResolvedValue(null);
  }

  it("ignores obsolete filters and shows one profile per other performer", async () => {
    const filters = encodeURIComponent(
      JSON.stringify({
        otherPerformerCriterion: { value: false },
        linkedCriterion: { value: false },
        pathCriterion: { value: "old" },
      }),
    );
    window.history.replaceState(null, "", `/face/7?tab=similar&filters=${filters}`);
    mockLinkedFaceWithSimilar([similarFace({ id: 17, performerId: 15, sourceSamples: 32, matchSamples: 3 })]);
    renderPage();
    await waitFor(() =>
      expect(mockFaces.similar).toHaveBeenCalledWith(7, expect.objectContaining({ otherPerformer: true })),
    );
    expect(mockFaces.similar.mock.calls[0][1].linked).toBeUndefined();
    expect(mockFaces.similar.mock.calls[0][1].path).toBeUndefined();
    expect(await screen.findByText(/One face per other performer/)).toBeInTheDocument();
    expect(await screen.findByText("Samples · source 32 · match 3")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /^Filters\b/ })).toBeNull();
  });

  it("keeps look-alike browsing separate from performer-wide review", async () => {
    mockLinkedFaceWithSimilar([similarFace({ id: 17, label: "Lookalike" })]);
    mockFaces.review.mockResolvedValue({
      items: [
        {
          ...similarFace({ id: 21, label: "Fragment" }),
          topSuggestion: { performerName: "Jane Doe", localPerformerId: 12, confidence: 83 },
        },
      ],
      totalCount: 1,
      page: 1,
      perPage: 18,
    });
    renderPage();
    fireEvent.click(await screen.findByRole("tab", { name: /Similar Performers/ }));
    await screen.findByText("Lookalike");
    expect(selectButton("Lookalike")).toBeNull();
    expect(screen.queryByText(/Select all .* unlinked/)).toBeNull();
    fireEvent.click(screen.getByRole("tab", { name: /Review Faces/ }));
    expect(await screen.findByText(/83%/)).toBeInTheDocument();
    expect(mockFaces.review).toHaveBeenCalledWith(
      12,
      expect.objectContaining({ category: "review", sort: "confidence" }),
      { signal: expect.any(AbortSignal) },
    );
    expect(window.location.search).toContain("tab=review");
    expect(selectButton("Fragment")).toBeInTheDocument();
  });

  it("only sends an explicit override when a rejected face is picked for linking", async () => {
    mockLinkedFaceWithSimilar([]);
    mockFaces.review.mockImplementation(async (_id, { category }) => {
      const items =
        category === "rejected"
          ? [similarFace({ id: 42, label: "Earlier rejection", rejectedForSourcePerformer: true })]
          : [];
      return { items, totalCount: items.length, page: 1, perPage: 18 };
    });
    mockFaces.batchLink.mockResolvedValue({ linked: [42], rejected: [], skipped: [], failed: [] });
    window.history.replaceState(null, "", "/face/7?tab=review");
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: "View rejected" }));
    fireEvent.click(await findSelectButton("Earlier rejection"));
    fireEvent.click(screen.getByRole("button", { name: /Link 1 face to Jane Doe, including 1 marked/ }));
    await waitFor(() =>
      expect(mockFaces.batchLink).toHaveBeenCalledWith({
        performerId: 12,
        reviewCategory: "rejected",
        faceIds: [],
        overrideRejectFaceIds: [42],
      }),
    );
  });

  it("checks fresh evidence without changing the selection or offering a different performer to link", async () => {
    HTMLDialogElement.prototype.showModal = function () {
      this.open = true;
    };
    HTMLDialogElement.prototype.close = function () {
      this.open = false;
    };
    mockLinkedFaceWithSimilar([similarFace({ id: 17, label: "Fragment" })]);
    mockFaces.suggestions.mockResolvedValue([
      { performerId: 21, performerName: "New match", confidence: 74, why: "Local evidence", evidence: [] },
    ]);
    window.history.replaceState(null, "", "/face/7?tab=review");
    renderPage();
    fireEvent.click(await findSelectButton("Fragment"));
    expect(mockFaces.suggestions).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Check evidence for Fragment" }));
    const dialog = await screen.findByRole("dialog", { name: "Current face evidence" });
    expect(await within(dialog).findByText("New match")).toBeInTheDocument();
    expect(mockFaces.suggestions).toHaveBeenCalledWith(17);
    expect(within(dialog).queryByRole("button", { name: "Accept" })).toBeNull();
    fireEvent.click(within(dialog).getByRole("button", { name: "Close" }));
    expect(screen.getByText("1 selected")).toBeInTheDocument();
  });

  it.each([
    [false, true],
    [true, false],
  ])("requires face write and performer read for review (%s, %s)", async (canWrite, readsPerformers) => {
    mockLinkedFaceWithSimilar([]);
    mockAuth.canWrite = canWrite;
    mockAuth.readsPerformers = readsPerformers;
    window.history.replaceState(null, "", "/face/7?tab=review");
    renderPage();
    expect(await screen.findByRole("tab", { name: "Overview" })).toHaveAttribute("aria-selected", "true");
    expect(screen.queryByRole("tab", { name: "Review Faces" })).toBeNull();
    expect(mockFaces.review).not.toHaveBeenCalled();
  });

  it("starts with nothing selected, so a page where only a few faces match takes a few clicks", async () => {
    mockLinkedFaceWithSimilar([
      similarFace({ id: 17, label: "Lookalike A" }),
      similarFace({ id: 18, label: "Other", performerId: 40, performerName: "Someone Else" }),
      similarFace({ id: 19, label: "Lookalike B" }),
      similarFace({ id: 20, label: "Lookalike C" }),
      similarFace({ id: 22, label: "Ignored one", ignored: true }),
    ]);
    mockFaces.batchLink.mockResolvedValue({ linked: [19], rejected: [], skipped: [], failed: [] });

    renderPage();
    await screen.findByRole("heading", { name: "Jane Doe" });
    fireEvent.click(screen.getByRole("tab", { name: /Review Faces/i }));
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });

    // Nothing is picked for the reviewer, and nothing is linked or marked without being selected.
    expect(within(bar).getByText("Select the faces that are Jane Doe to link them.")).toBeInTheDocument();
    expect(within(bar).queryByRole("button", { name: /^Link / })).not.toBeInTheDocument();
    // A face linked to someone else or an ignored face cannot be selected.
    expect(selectButton("Someone Else")).toBeNull();
    expect(selectButton("Ignored one")).toBeNull();

    fireEvent.click(selectButton("Lookalike B")!);
    expect(within(bar).getByText("1 selected")).toBeInTheDocument();
    fireEvent.click(within(bar).getByRole("button", { name: "Link 1 face to Jane Doe" }));

    await waitFor(() =>
      expect(mockFaces.batchLink).toHaveBeenCalledWith({
        performerId: 12,
        faceIds: [19],
        reviewCategory: "review",
        overrideRejectFaceIds: [],
      }),
    );
    expect(mockFaces.link).not.toHaveBeenCalled();
    expect(await within(bar).findByRole("status")).toHaveTextContent("Linked 1 face to Jane Doe.");
    // The faces left unselected were not marked as someone else, and the selection is cleared for the next pick.
    expect(within(bar).queryByText("1 selected")).not.toBeInTheDocument();
  });

  it("selects every unlinked face on the page in one click for a page that is all one person", async () => {
    mockLinkedFaceWithSimilar([
      similarFace({ id: 17, label: "Lookalike A" }),
      similarFace({ id: 18, label: "Other", performerId: 40, performerName: "Someone Else" }),
      similarFace({ id: 19, label: "Lookalike B" }),
      similarFace({ id: 20, label: "Lookalike C" }),
    ]);
    mockFaces.batchLink.mockResolvedValue({ linked: [17, 20], rejected: [], skipped: [], failed: [] });

    const { queryClient } = renderPage();
    // A performer list can be filtered and sorted by the number of linked faces.
    queryClient.setQueryData(["performers", "list"], { items: [] });
    await screen.findByRole("heading", { name: "Jane Doe" });
    fireEvent.click(screen.getByRole("tab", { name: /Review Faces/i }));
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });

    fireEvent.click(within(bar).getByRole("button", { name: "Select all 3 unlinked" }));
    expect(within(bar).getByText("3 selected")).toBeInTheDocument();
    // The one look-alike that is someone else is taken out again; a click on a card while selecting selects it
    // instead of opening it, as in the other grids.
    fireEvent.click(screen.getByRole("heading", { name: "Lookalike B" }));
    expect(within(bar).getByText("2 selected")).toBeInTheDocument();
    fireEvent.click(within(bar).getByRole("button", { name: "Link 2 faces to Jane Doe" }));

    await waitFor(() =>
      expect(mockFaces.batchLink).toHaveBeenCalledWith({
        performerId: 12,
        faceIds: [17, 20],
        reviewCategory: "review",
        overrideRejectFaceIds: [],
      }),
    );
    await waitFor(() => expect(queryClient.getQueryState(["performers", "list"])?.isInvalidated).toBe(true));
  });

  it("selects a range with Shift, and inverts and clears the selection", async () => {
    mockLinkedFaceWithSimilar([
      similarFace({ id: 17, label: "Lookalike A" }),
      similarFace({ id: 18, label: "Lookalike B" }),
      similarFace({ id: 19, label: "Lookalike C" }),
      similarFace({ id: 20, label: "Lookalike D" }),
    ]);

    renderPage();
    await screen.findByRole("heading", { name: "Jane Doe" });
    fireEvent.click(screen.getByRole("tab", { name: /Review Faces/i }));
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });

    fireEvent.click(await findSelectButton("Lookalike A"));
    fireEvent.click(selectButton("Lookalike C")!, { shiftKey: true });
    expect(within(bar).getByText("3 selected")).toBeInTheDocument();

    fireEvent.click(within(bar).getByRole("button", { name: "Invert" }));
    expect(within(bar).getByText("1 selected")).toBeInTheDocument();
    expect(selectButton("Lookalike D")).toHaveAttribute("aria-pressed", "true");

    fireEvent.click(within(bar).getByRole("button", { name: "Deselect all" }));
    expect(within(bar).getByText("Select the faces that are Jane Doe to link them.")).toBeInTheDocument();
  });

  it("marks the selected faces as someone else on request", async () => {
    mockLinkedFaceWithSimilar([
      similarFace({ id: 17, label: "Lookalike A" }),
      similarFace({ id: 19, label: "Not her" }),
      similarFace({ id: 21, label: "Turned down", rejectedForSourcePerformer: true }),
    ]);
    mockFaces.batchLink.mockResolvedValue({ linked: [], rejected: [19], skipped: [], failed: [] });

    renderPage();
    await screen.findByRole("heading", { name: "Jane Doe" });
    fireEvent.click(screen.getByRole("tab", { name: /Review Faces/i }));
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
    // A face already marked as someone else says so.
    expect(screen.getByText("Not Jane Doe")).toBeInTheDocument();

    // A face already marked needs no new mark, so with only it selected there is nothing to mark.
    fireEvent.click(await findSelectButton("Turned down"));
    expect(within(bar).getByRole("button", { name: "Mark as not Jane Doe" })).toBeDisabled();

    fireEvent.click(selectButton("Not her")!);
    fireEvent.click(within(bar).getByRole("button", { name: "Mark 1 as not Jane Doe" }));
    await waitFor(() =>
      expect(mockFaces.batchLink).toHaveBeenCalledWith({ performerId: 12, faceIds: [], rejectFaceIds: [19] }),
    );
    expect(await within(bar).findByRole("status")).toHaveTextContent("Remembered 1 face as not Jane Doe.");
  });

  it("leaves faces marked as someone else out of bulk selection, and links one picked on its own as an override", async () => {
    mockLinkedFaceWithSimilar([
      similarFace({ id: 17, label: "Lookalike A" }),
      similarFace({ id: 21, label: "Turned down", rejectedForSourcePerformer: true }),
      similarFace({ id: 19, label: "Lookalike B" }),
    ]);
    mockFaces.batchLink.mockResolvedValue({ linked: [17, 19, 21], rejected: [], skipped: [], failed: [] });

    renderPage();
    await screen.findByRole("heading", { name: "Jane Doe" });
    fireEvent.click(screen.getByRole("tab", { name: /Review Faces/i }));
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });

    // Select all, Invert and a Shift range never pick a marked face, so a bulk pick cannot undo a mark.
    fireEvent.click(within(bar).getByRole("button", { name: "Select all 2 unlinked" }));
    expect(selectButton("Turned down")).toHaveAttribute("aria-pressed", "false");
    fireEvent.click(within(bar).getByRole("button", { name: "Deselect all" }));
    fireEvent.click(await findSelectButton("Lookalike A"));
    fireEvent.click(selectButton("Lookalike B")!, { shiftKey: true });
    expect(within(bar).getByText("2 selected")).toBeInTheDocument();
    expect(selectButton("Turned down")).toHaveAttribute("aria-pressed", "false");
    fireEvent.click(within(bar).getByRole("button", { name: "Invert" }));
    expect(within(bar).getByText("Select the faces that are Jane Doe to link them.")).toBeInTheDocument();

    // Picked on its own, it is linked after all, as an override the server needs to link it and turn the mark
    // into an accept.
    fireEvent.click(within(bar).getByRole("button", { name: "Select all 2 unlinked" }));
    fireEvent.click(selectButton("Turned down")!);
    fireEvent.click(
      within(bar).getByRole("button", { name: "Link 3 faces to Jane Doe, including 1 marked as not Jane Doe" }),
    );
    await waitFor(() =>
      expect(mockFaces.batchLink).toHaveBeenCalledWith({
        performerId: 12,
        faceIds: [17, 19],
        reviewCategory: "review",
        overrideRejectFaceIds: [21],
      }),
    );
  });

  it("drops a marked face picked on its own when the selection is inverted", async () => {
    mockLinkedFaceWithSimilar([
      similarFace({ id: 17, label: "Lookalike A" }),
      similarFace({ id: 21, label: "Turned down", rejectedForSourcePerformer: true }),
      similarFace({ id: 19, label: "Lookalike B" }),
      similarFace({ id: 20, label: "Lookalike C" }),
    ]);
    mockFaces.batchLink.mockResolvedValue({ linked: [19, 20], rejected: [], skipped: [], failed: [] });

    renderPage();
    await screen.findByRole("heading", { name: "Jane Doe" });
    fireEvent.click(screen.getByRole("tab", { name: /Review Faces/i }));
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });

    // The faces that are someone else are ticked first, then the selection is inverted to link the rest.
    fireEvent.click(await findSelectButton("Lookalike A"));
    fireEvent.click(selectButton("Turned down")!);
    fireEvent.click(within(bar).getByRole("button", { name: "Invert" }));
    expect(selectButton("Turned down")).toHaveAttribute("aria-pressed", "false");
    fireEvent.click(within(bar).getByRole("button", { name: "Link 2 faces to Jane Doe" }));
    await waitFor(() =>
      expect(mockFaces.batchLink).toHaveBeenCalledWith({
        performerId: 12,
        faceIds: [19, 20],
        reviewCategory: "review",
        overrideRejectFaceIds: [],
      }),
    );
  });

  it("does not let a marked face picked on its own become the start of a Shift range", async () => {
    mockLinkedFaceWithSimilar([
      similarFace({ id: 17, label: "Lookalike A" }),
      similarFace({ id: 18, label: "Lookalike B" }),
      similarFace({ id: 21, label: "Turned down", rejectedForSourcePerformer: true }),
      similarFace({ id: 19, label: "Lookalike C" }),
    ]);

    renderPage();
    await screen.findByRole("heading", { name: "Jane Doe" });
    fireEvent.click(screen.getByRole("tab", { name: /Review Faces/i }));
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
    fireEvent.click(await findSelectButton("Lookalike A"));
    fireEvent.click(selectButton("Turned down")!);
    fireEvent.click(selectButton("Lookalike C")!, { shiftKey: true });

    // The range runs from Lookalike A, the last face picked by the grid, over the unmarked faces.
    expect(selectButton("Lookalike B")).toHaveAttribute("aria-pressed", "true");
    expect(within(bar).getByText("4 selected")).toBeInTheDocument();
  });

  it("says how to link a face when every unlinked face shown is marked as someone else", async () => {
    mockLinkedFaceWithSimilar([similarFace({ id: 21, label: "Turned down", rejectedForSourcePerformer: true })]);

    renderPage();
    await screen.findByRole("heading", { name: "Jane Doe" });
    fireEvent.click(screen.getByRole("tab", { name: /Review Faces/i }));
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
    expect(
      within(bar).getByText("Every unlinked face here is marked as not Jane Doe. Select one to link it after all."),
    ).toBeInTheDocument();
    expect(await findSelectButton("Turned down")).toBeEnabled();
  });

  it("keeps a failed face selected when the refreshed list no longer shows the faces that were linked", async () => {
    mockLinkedFaceWithSimilar([]);
    let batchSent = false;
    const failing = similarFace({ id: 18, label: "Lookalike B" });
    mockFaces.review.mockImplementation(async () => {
      const items = batchSent ? [failing] : [similarFace({ id: 17, label: "Lookalike A" }), failing];
      return { items, totalCount: items.length, page: 1, perPage: 18 };
    });
    mockFaces.batchLink.mockImplementation(async () => {
      batchSent = true;
      return { linked: [17], rejected: [], skipped: [], failed: [{ faceId: 18, error: "Host update failed." }] };
    });
    window.history.replaceState(null, "", "/face/7?tab=review");

    renderPage();
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
    fireEvent.click(await findSelectButton("Lookalike A"));
    fireEvent.click(selectButton("Lookalike B")!);
    fireEvent.click(within(bar).getByRole("button", { name: "Link 2 faces to Jane Doe" }));

    expect(await within(bar).findByText(/1 face could not be linked/)).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByRole("heading", { name: "Lookalike A", level: 3 })).toBeNull());
    expect(within(bar).getByText("1 selected")).toBeInTheDocument();
    expect(selectButton("Lookalike B")).toHaveAttribute("aria-pressed", "true");

    // The next change starts from what is shown.
    fireEvent.click(selectButton("Lookalike B")!);
    expect(within(bar).queryByText("1 selected")).not.toBeInTheDocument();
  });

  it("keeps a failed override selected as an override, and forgets it on another page", async () => {
    mockLinkedFaceWithSimilar([]);
    mockFaces.review.mockImplementation(async (_faceId: number, options: { page?: number }) => ({
      items:
        options.page === 2
          ? [similarFace({ id: 40, label: "Page two" })]
          : [similarFace({ id: 21, label: "Turned down", rejectedForSourcePerformer: true })],
      totalCount: 36,
      page: options.page ?? 1,
      perPage: 18,
    }));
    mockFaces.batchLink.mockResolvedValue({
      linked: [],
      rejected: [],
      skipped: [],
      failed: [{ faceId: 21, error: "Host update failed." }],
    });
    window.history.replaceState(null, "", "/face/7?tab=review");

    renderPage();
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
    fireEvent.click(await findSelectButton("Turned down"));
    const linkName = "Link 1 face to Jane Doe, including 1 marked as not Jane Doe";
    fireEvent.click(within(bar).getByRole("button", { name: linkName }));
    expect(await within(bar).findByText(/1 face could not be linked/)).toBeInTheDocument();

    fireEvent.click(within(bar).getByRole("button", { name: linkName }));
    await waitFor(() => expect(mockFaces.batchLink).toHaveBeenCalledTimes(2));
    expect(mockFaces.batchLink.mock.calls[1][0]).toEqual({
      performerId: 12,
      faceIds: [],
      reviewCategory: "review",
      overrideRejectFaceIds: [21],
    });
    await within(bar).findByText(/1 face could not be linked/);

    fireEvent.click(screen.getAllByRole("button", { name: "Page 2" })[0]);
    await screen.findByRole("heading", { name: "Page two", level: 3 });
    fireEvent.click(screen.getAllByRole("button", { name: "Page 1" })[0]);
    await screen.findByRole("heading", { name: "Turned down", level: 3 });
    expect(within(bar).queryByText("1 selected")).not.toBeInTheDocument();
  });

  it("drops a selected face from the selection when it is marked as someone else meanwhile", async () => {
    let marked = false;
    mockLinkedFaceWithSimilar([]);
    mockFaces.review.mockImplementation(async () => ({
      items: [
        similarFace({ id: 17, label: "Lookalike A" }),
        similarFace({ id: 18, label: "Marked elsewhere", rejectedForSourcePerformer: marked }),
      ],
      totalCount: 2,
      page: 1,
      perPage: 18,
    }));
    mockFaces.batchLink.mockResolvedValue({ linked: [17], rejected: [], skipped: [], failed: [] });
    window.history.replaceState(null, "", "/face/7?tab=review");

    const { queryClient } = renderPage();
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
    fireEvent.click(await findSelectButton("Lookalike A"));
    fireEvent.click(selectButton("Marked elsewhere")!);
    expect(within(bar).getByText("2 selected")).toBeInTheDocument();

    marked = true;
    await act(async () => {
      await queryClient.invalidateQueries({ queryKey: ["faces", "review", 12] });
    });

    // The pick was made before the mark, so it does not override it.
    expect(await within(bar).findByText("1 selected")).toBeInTheDocument();
    fireEvent.click(within(bar).getByRole("button", { name: "Link 1 face to Jane Doe" }));
    await waitFor(() =>
      expect(mockFaces.batchLink).toHaveBeenCalledWith({
        performerId: 12,
        faceIds: [17],
        reviewCategory: "review",
        overrideRejectFaceIds: [],
      }),
    );
  });

  it("keeps the faces a batch could not link selected for the next try", async () => {
    mockLinkedFaceWithSimilar([
      similarFace({ id: 17, label: "Lookalike A" }),
      similarFace({ id: 18, label: "Lookalike B" }),
    ]);
    mockFaces.batchLink.mockResolvedValue({
      linked: [17],
      rejected: [],
      skipped: [],
      failed: [{ faceId: 18, error: "Host update failed." }],
    });
    window.history.replaceState(null, "", "/face/7?tab=review");

    renderPage();
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
    fireEvent.click(within(bar).getByRole("button", { name: "Select all 2 unlinked" }));
    fireEvent.click(within(bar).getByRole("button", { name: "Link 2 faces to Jane Doe" }));

    expect(await within(bar).findByText(/1 face could not be linked/)).toBeInTheDocument();
    expect(within(bar).getByText("1 selected")).toBeInTheDocument();
    expect(selectButton("Lookalike B")).toHaveAttribute("aria-pressed", "true");
  });

  it("does not open a face that cannot be selected while a selection is being made", async () => {
    mockLinkedFaceWithSimilar([
      similarFace({ id: 17, label: "Lookalike A" }),
      similarFace({ id: 18, label: "Other", performerId: 40, performerName: "Someone Else" }),
    ]);

    const { onNavigate } = renderPage();
    await screen.findByRole("heading", { name: "Jane Doe" });
    fireEvent.click(screen.getByRole("tab", { name: /Review Faces/i }));
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
    fireEvent.click(screen.getByRole("link", { name: "Open face Lookalike A" }));
    expect(onNavigate).toHaveBeenCalledWith(expect.objectContaining({ page: "face", id: 17 }));
    onNavigate.mockClear();

    fireEvent.click(await findSelectButton("Lookalike A"));
    fireEvent.click(screen.getByRole("heading", { name: "Someone Else", level: 3 }));
    fireEvent.click(screen.getByRole("button", { name: "Someone Else" }));
    expect(onNavigate).not.toHaveBeenCalled();
    expect(within(bar).getByText("1 selected")).toBeInTheDocument();
  });

  it("clears the selection when another page of similar faces is shown", async () => {
    mockLinkedFaceWithSimilar([]);
    mockFaces.review.mockImplementation(async (_faceId: number, options: { page?: number }) => ({
      items: [similarFace({ id: options.page === 2 ? 40 : 17, label: options.page === 2 ? "Page two" : "Page one" })],
      totalCount: 36,
      page: options.page ?? 1,
      perPage: 18,
    }));
    window.history.replaceState(null, "", "/face/7?tab=review");

    renderPage();
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
    fireEvent.click(await findSelectButton("Page one"));
    expect(within(bar).getByText("1 selected")).toBeInTheDocument();

    fireEvent.click(screen.getAllByRole("button", { name: "Page 2" })[0]);
    await screen.findByRole("heading", { name: "Page two", level: 3 });
    expect(within(bar).queryByText("1 selected")).not.toBeInTheDocument();
  });

  it("says Select all covers the loaded faces with endless scrolling, in list view", async () => {
    mockLinkedFaceWithSimilar([
      similarFace({ id: 17, label: "Lookalike A" }),
      similarFace({ id: 18, label: "Lookalike B" }),
    ]);
    window.history.replaceState(null, "", "/face/7?tab=review&view=list&perPage=0");

    renderPage();
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
    expect(await within(bar).findByRole("button", { name: "Select all 2 loaded" })).toBeInTheDocument();
    expect(screen.queryByRole("checkbox", { name: "Select all visible" })).toBeNull();
    fireEvent.click(screen.getByRole("checkbox", { name: "Select face Lookalike A" }));
    expect(within(bar).getByRole("button", { name: "Select all 2 loaded" })).toBeInTheDocument();
  });

  it.each(["review", "similar"])("loads the next page of %s in endless list mode", async (tab) => {
    mockLinkedFaceWithSimilar([]);
    const query = tab === "review" ? mockFaces.review : mockFaces.similar;
    query.mockImplementation(async (_id, { page, perPage }) => ({
      items: [similarFace({ id: page, label: "Page " + page + " fragment" })],
      totalCount: 61,
      page,
      perPage,
    }));
    window.history.replaceState(null, "", "/face/7?tab=" + tab + "&view=list&perPage=0");
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: "Load more faces" }));
    expect(await screen.findByText("Page 2 fragment")).toBeInTheDocument();
    expect(screen.getByText("Page 1 fragment")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Load more faces" })).toBeNull();
  });

  it("holds the selection while a batch saves and until the refreshed page arrives", async () => {
    const before = [similarFace({ id: 17, label: "Lookalike A" }), similarFace({ id: 18, label: "Lookalike B" })];
    mockLinkedFaceWithSimilar(before);
    let batchSent = false;
    let finishRefresh: () => void = () => {};
    const heldRefresh = new Promise((resolve) => {
      finishRefresh = () =>
        resolve({
          items: [{ ...before[0], performerId: 12, performerName: "Jane Doe" }, before[1]],
          totalCount: 2,
          page: 1,
          perPage: 18,
        });
    });
    mockFaces.review.mockImplementation(() =>
      batchSent ? heldRefresh : Promise.resolve({ items: before, totalCount: 2, page: 1, perPage: 18 }),
    );
    mockFaces.batchLink.mockImplementation(async () => {
      batchSent = true;
      return { linked: [17], rejected: [], skipped: [], failed: [] };
    });

    renderPage();
    await screen.findByRole("heading", { name: "Jane Doe" });
    fireEvent.click(screen.getByRole("tab", { name: /Review Faces/i }));
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
    fireEvent.click(await findSelectButton("Lookalike A"));
    fireEvent.click(within(bar).getByRole("button", { name: "Link 1 face to Jane Doe" }));

    // Until the refreshed page arrives the old one cannot be sent again or changed.
    expect(await within(bar).findByRole("button", { name: "Saving..." })).toBeDisabled();
    fireEvent.click(selectButton("Lookalike B")!);
    expect(within(bar).getByText("1 selected")).toBeInTheDocument();
    await act(async () => finishRefresh());
    expect(await within(bar).findByRole("status")).toHaveTextContent("Linked 1 face to Jane Doe.");
    expect(mockFaces.batchLink).toHaveBeenCalledTimes(1);
    // The selection starts again, and only the face left unlinked can be in it.
    expect(within(bar).getByRole("button", { name: "Select all 1 unlinked" })).toBeEnabled();
  });

  it("keeps the outcome of the batch that leaves no faces to review", async () => {
    mockLinkedFaceWithSimilar([]);
    let batchSent = false;
    const remaining = [similarFace({ id: 17, label: "Last one" })];
    mockFaces.review.mockImplementation(async () => {
      const items = batchSent ? [] : remaining;
      return { items, totalCount: items.length, page: 1, perPage: 18 };
    });
    mockFaces.batchLink.mockImplementation(async () => {
      batchSent = true;
      return { linked: [17], rejected: [], skipped: [], failed: [] };
    });
    window.history.replaceState(null, "", "/face/7?tab=review");

    renderPage();
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
    expect(mockFaces.review).toHaveBeenCalledWith(12, expect.objectContaining({ category: "review" }), {
      signal: expect.any(AbortSignal),
    });
    fireEvent.click(within(bar).getByRole("button", { name: "Select all 1 unlinked" }));
    fireEvent.click(within(bar).getByRole("button", { name: "Link 1 face to Jane Doe" }));

    expect(await screen.findByText("No other suggested faces are left to review for Jane Doe.")).toBeInTheDocument();
    expect(
      within(screen.getByRole("region", { name: "Link faces to Jane Doe" })).getByRole("status"),
    ).toHaveTextContent("Linked 1 face to Jane Doe.");
  });

  it("groups potential issues and hides empty sections", async () => {
    mockLinkedFaceWithSimilar([]);
    mockFaces.capabilities.mockResolvedValue({ canGroupSuggestions: true, canReviewHeldFaces: true });
    mockFaces.assignments.mockResolvedValue({ items: [], totalCount: 0 });
    mockFaces.held.mockResolvedValue([]);
    window.history.replaceState(null, "", "/face/7?tab=review");
    renderPage();
    const modes = await screen.findByRole("group", { name: "Review candidates" });
    expect(
      within(modes)
        .getAllByRole("button")
        .map((button) => button.textContent),
    ).toEqual(["Ready to link", "Needs a look", "Conflicts"]);
    expect(screen.getByRole("button", { name: "View rejected" })).toBeInTheDocument();
    fireEvent.click(within(modes).getByText("Conflicts"));
    await waitFor(() => expect(mockFaces.held).toHaveBeenCalledWith(12));
    await waitFor(() => expect(mockFaces.assignments).toHaveBeenCalled());
    await waitFor(() => expect(document.querySelector("details")).toBeNull());
    expect(screen.getByText("No conflicts found.")).toBeInTheDocument();
    expect(mockFaces.review).toHaveBeenCalledWith(
      12,
      expect.objectContaining({ category: "conflicts", sort: "distance" }),
      { signal: expect.any(AbortSignal) },
    );
  });

  it.each([
    ["paged", ""],
    ["endless", "&perPage=0"],
  ])("stops a %s comparison when the reviewer changes group or leaves the review", async (_mode, search) => {
    mockLinkedFaceWithSimilar([]);
    const signals: AbortSignal[] = [];
    mockFaces.review.mockImplementation((_id, _options, { signal }: { signal: AbortSignal }) => {
      signals.push(signal);
      return new Promise(() => {});
    });
    window.history.replaceState(null, "", "/face/7?tab=review" + search);
    renderPage();
    await waitFor(() => expect(signals).toHaveLength(1));
    expect(signals[0].aborted).toBe(false);

    fireEvent.click(screen.getByRole("button", { name: "Conflicts" }));
    await waitFor(() => expect(signals).toHaveLength(2));
    expect(signals.map((signal) => signal.aborted)).toEqual([true, false]);

    fireEvent.click(screen.getByRole("tab", { name: /Similar Performers/ }));
    await waitFor(() => expect(signals[1].aborted).toBe(true));
    expect(signals).toHaveLength(2);
  });

  it("shows failed conflict checks and lets the reviewer retry", async () => {
    mockLinkedFaceWithSimilar([]);
    mockFaces.review.mockRejectedValueOnce(new Error("Could not check suggestions"));
    window.history.replaceState(null, "", "/face/7?tab=review&searchMode=issues");
    renderPage();
    const status = await screen.findByText("Unavailable", { selector: "summary span" });
    expect(status.closest("details")).toHaveAttribute("open");
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    await waitFor(() => expect(mockFaces.review).toHaveBeenCalledTimes(2));
    await waitFor(() => expect(screen.queryByText("Possible Conflicts")).toBeNull());
  });

  it("hides possible conflicts once the last one is linked", async () => {
    mockLinkedFaceWithSimilar([]);
    const items = [similarFace({ id: 28, label: "Close match" })];
    mockFaces.review.mockResolvedValueOnce({ items, totalCount: 1, page: 1, perPage: 18 });
    mockFaces.batchLink.mockResolvedValue({ linked: [28], rejected: [], skipped: [], failed: [] });
    window.history.replaceState(null, "", "/face/7?tab=review&searchMode=conflicts");
    renderPage();
    fireEvent.click(await findSelectButton("Close match"));
    fireEvent.click(screen.getByRole("button", { name: "Link 1 face to Jane Doe" }));
    expect(await screen.findByText("Linked 1 face to Jane Doe.")).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByText("Possible Conflicts")).toBeNull());
  });

  it("offers individual confirmation only for independently supported held faces", async () => {
    mockLinkedFaceWithSimilar([]);
    mockFaces.capabilities.mockResolvedValue({ canReviewHeldFaces: true });
    mockFaces.held.mockResolvedValue([
      { evidence: { faceId: 32, mainFaceId: 7, reason: "separated", supportingFiles: 0 } },
      { evidence: { faceId: 33, mainFaceId: 7, reason: "ready", supportingFiles: 3 } },
    ]);
    window.history.replaceState(null, "", "/face/7?tab=review");
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: "Conflicts" }));
    fireEvent.click(await screen.findByText("Held Apart"));
    expect(await screen.findByText(/recorded separation/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Review merge" }));
    expect(mockFaces.mergeHeld).not.toHaveBeenCalled();
    fireEvent.click(await screen.findByRole("button", { name: "Merge faces" }));
    await waitFor(() => expect(mockFaces.mergeHeld).toHaveBeenCalledWith(12, 33, 7));
  });

  const suspicious = (appearanceId: number, overrides: object = {}) => ({
    appearanceId,
    hostType: "video",
    hostId: appearanceId,
    title: "Video " + appearanceId,
    seconds: 75,
    detectionId: 1000 + appearanceId,
    groupKey: "track-" + appearanceId,
    similarity: -0.07,
    supportingFiles: 0,
    ...overrides,
  });

  function showDisagreement(concern: "mixed" | "weakLink") {
    mockLinkedFaceWithSimilar([]);
    mockFaces.capabilities.mockResolvedValue({ canGroupSuggestions: true, canEditOccurrences: true });
    mockFaces.review.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 18 });
    mockFaces.assignments.mockResolvedValue({
      totalCount: 1,
      items: [
        {
          id: 33,
          faceId: 17,
          performerId: 12,
          performerName: "Jane Doe",
          concern,
          assignmentVersion: "revision",
          referenceDetectionId: 55,
          suspiciousCount: 99,
          comparedCount: 1098,
          preview: [suspicious(20), suspicious(21), suspicious(22, { hostType: "image", seconds: null })],
        },
      ],
    });
    window.history.replaceState(null, "", "/face/7?tab=review&searchMode=assignments");
    return renderPage();
  }

  it("shows a face with many suspicious appearances once and leads to their review", async () => {
    mockFaces.keepSuspiciousAppearances.mockResolvedValue({ keptCount: 99 });
    const { onNavigate } = showDisagreement("mixed");
    expect(await screen.findAllByRole("article")).toHaveLength(1);
    expect(screen.getByText(/Possible mixed identity/)).toBeInTheDocument();
    expect(screen.getByText("99 suspicious of 1,098 compared")).toBeInTheDocument();
    expect(screen.getByAltText("Reference")).toHaveAttribute("src", "/crop/55");
    expect(screen.getAllByAltText("Similarity").map((image) => image.getAttribute("src"))).toEqual([
      "/crop/1020",
      "/crop/1021",
      "/crop/1022",
    ]);
    // The previews only inform: three pictures cannot decide what happens to the others.
    expect(screen.queryByRole("checkbox")).toBeNull();
    expect(screen.queryByRole("button", { name: /Separate|Move/ })).toBeNull();

    const review = screen.getByRole("link", { name: "Review 99 appearances" });
    expect(review).toHaveAttribute("href", "/face/17?tab=appearances&show=suspicious");
    fireEvent.click(review);
    expect(onNavigate).toHaveBeenCalledWith({
      page: "face",
      id: 17,
      detailTab: "appearances",
      appearanceView: "suspicious",
    });

    // Keeping all of them hides many appearances nobody looked at, so it asks first.
    fireEvent.click(screen.getByRole("button", { name: "Keep assignment" }));
    expect(mockFaces.keepSuspiciousAppearances).not.toHaveBeenCalled();
    fireEvent.click(within(await screen.findByRole("dialog")).getByRole("button", { name: "Keep assignment" }));
    await waitFor(() =>
      expect(mockFaces.keepSuspiciousAppearances).toHaveBeenCalledWith(17, { all: true, expectedCount: 99 }),
    );
  });

  it("confirms a whole-face performer change separately from moving a track", async () => {
    mockPerformers.find.mockResolvedValue({ items: [{ id: 31, name: "Another performer" }] });
    mockFaces.link.mockResolvedValue({ id: 17, performerId: 31 });
    showDisagreement("weakLink");
    expect(await screen.findByText(/Possibly incorrect link/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Change performer for whole face" }));
    fireEvent.change(screen.getByLabelText("Search performers"), { target: { value: "another" } });
    fireEvent.click(await screen.findByRole("option", { name: "Another performer" }));
    expect(await screen.findByText(/All appearances on face #17/)).toBeInTheDocument();
    expect(mockFaces.link).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Change performer" }));
    await waitFor(() =>
      expect(mockFaces.link).toHaveBeenCalledWith(17, {
        performerId: 31,
        assignmentFindingId: 33,
        assignmentVersion: "revision",
      }),
    );
  });

  it("reviews a specific linked appearance without offering bulk linking", async () => {
    mockLinkedFaceWithSimilar([]);
    mockFaces.capabilities.mockResolvedValue({ canGroupSuggestions: true, canEditOccurrences: true });
    mockFaces.review.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 18 });
    const finding = {
      id: 33,
      faceId: 7,
      performerId: 12,
      performerName: "Jane Doe",
      suspiciousCount: 1,
      comparedCount: 9,
      referenceDetectionId: 45,
      preview: [
        suspicious(8, {
          detectionId: 44,
          otherDetectionId: 46,
          otherPerformerId: 13,
          otherName: "Other performer",
          supportingFiles: 4,
        }),
      ],
    };
    let kept = false;
    mockFaces.assignments.mockImplementation(async () => ({ items: kept ? [] : [finding], totalCount: kept ? 0 : 1 }));
    mockFaces.keepSuspiciousAppearances.mockImplementation(async () => {
      kept = true;
      return { keptCount: 1 };
    });
    window.history.replaceState(null, "", "/face/7?tab=review");
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: "Conflicts" }));
    fireEvent.click(await screen.findByText("Suspicious Assignments"));
    expect(await screen.findByText("Other performer")).toBeInTheDocument();
    expect(screen.getByAltText("Current reference")).toHaveAttribute("src", "/crop/45");
    expect(screen.getByAltText("Appearance to review")).toHaveAttribute("src", "/crop/44");
    expect(screen.getByAltText("Suggested reference")).toHaveAttribute("src", "/crop/46");
    expect(screen.getByText("Does the middle appearance belong to Jane Doe?")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Inspect source" })).toHaveAttribute("target", "_blank");
    expect(screen.queryByRole("region", { name: "Link faces to Jane Doe" })).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Keep assignment" }));
    await waitFor(() => expect(mockFaces.keepSuspiciousAppearances).toHaveBeenCalledWith(7, { appearanceIds: [8] }));
    expect(await screen.findByText(/Kept this assignment/)).toBeInTheDocument();
    expect(screen.queryByText("Suspicious Assignments")).toBeNull();
    expect(mockFaces.batchLink).not.toHaveBeenCalled();
  });

  it("moves a single suspicious appearance by name, to the performer it resembles", async () => {
    showDisagreement("mixed");
    mockFaces.assignments.mockResolvedValue({
      totalCount: 1,
      items: [
        {
          id: 33,
          faceId: 17,
          performerId: 12,
          performerName: "Jane Doe",
          suspiciousCount: 1,
          comparedCount: 9,
          preview: [suspicious(8, { otherPerformerId: 13, otherName: "Other performer", supportingFiles: 4 })],
        },
      ],
    });
    mockFaces.moveAppearances.mockResolvedValue({
      outcomes: [
        {
          hostType: "video",
          hostId: 8,
          targetFaceId: 90,
          createdNewFace: true,
          alreadyMoved: false,
          linkedPerformerName: "Other performer",
        },
      ],
    });
    fireEvent.click(await screen.findByRole("button", { name: "Move to Other performer" }));
    expect(mockFaces.moveAppearances).not.toHaveBeenCalled();
    fireEvent.click(await screen.findByRole("button", { name: "Move appearance" }));
    await waitFor(() =>
      expect(mockFaces.moveAppearances).toHaveBeenCalledWith(17, {
        moves: [{ hostType: "video", hostId: 8, groupKeys: ["track-8"], appearanceIds: [8] }],
        performerId: 13,
        combineWithFaceId: undefined,
      }),
    );
    expect(await screen.findByText("Moved to Other performer.")).toBeInTheDocument();
  });

  describe("suspicious appearances", () => {
    const suspiciousPage = (items: object[], overrides: object = {}) => ({
      items,
      totalCount: items.length,
      page: 1,
      perPage: 60,
      suspiciousCount: items.length,
      lessSuspiciousCount: 0,
      comparedCount: 1098,
      notComparedCount: 0,
      hasReference: true,
      concern: "mixed",
      referenceDetectionId: 55,
      ...overrides,
    });

    function openSuspicious(url = "/face/7?tab=appearances&show=suspicious") {
      mockLinkedFaceWithSimilar([]);
      mockAuth.canWrite = true;
      mockFaces.capabilities.mockResolvedValue({ canGroupSuggestions: true, canEditOccurrences: true });
      mockFaces.appearanceGroups.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
      window.history.replaceState(null, "", url);
      return renderPage();
    }
    const card = (name: string) =>
      screen.findByRole("button", { name: new RegExp("^(Select|Clear|Deselect) .*" + name + "\\b") });
    const moved = (hostId: number, overrides: object = {}) => ({
      hostType: "video",
      hostId,
      targetFaceId: 90,
      createdNewFace: true,
      alreadyMoved: false,
      ...overrides,
    });
    const confirmMove = async () => {
      const button = await screen.findByRole("button", { name: "Move" });
      await act(async () => {
        fireEvent.click(button);
      });
    };

    it("keeps the choice between all and suspicious in the URL, through a reload and Back", async () => {
      mockFaces.suspiciousAppearances.mockResolvedValue(suspiciousPage([suspicious(20)]));
      const first = openSuspicious("/face/7?tab=appearances");
      const choice = await screen.findByRole("group", { name: "Appearances to show" });
      expect(within(choice).getByRole("button", { name: "All" })).toHaveAttribute("aria-pressed", "true");
      expect(mockFaces.suspiciousAppearances).not.toHaveBeenCalled();
      fireEvent.click(within(choice).getByRole("button", { name: "Suspicious" }));
      expect(await screen.findByText("1 suspicious of 1,098 compared")).toBeInTheDocument();
      expect(window.location.search).toBe("?tab=appearances&show=suspicious");
      first.unmount();

      renderPage();
      expect(await screen.findByText("1 suspicious of 1,098 compared")).toBeInTheDocument();

      act(() => {
        window.history.replaceState(null, "", "/face/7?tab=appearances");
        window.dispatchEvent(new PopStateEvent("popstate"));
      });
      await waitFor(() => expect(screen.queryByText("1 suspicious of 1,098 compared")).toBeNull());
      expect(
        within(screen.getByRole("group", { name: "Appearances to show" })).getByRole("button", { name: "All" }),
      ).toHaveAttribute("aria-pressed", "true");
    });

    it("moves a selection made on two pages, always naming the appearances", async () => {
      const second = suspicious(21, { hostId: 20, title: "Video 20", groupKey: "other-track", seconds: 90 });
      mockFaces.suspiciousAppearances.mockImplementation(async (_id: number, { page }: { page: number }) =>
        suspiciousPage(page === 1 ? [suspicious(20)] : [second], { totalCount: 61, suspiciousCount: 61 }),
      );
      openSuspicious();
      fireEvent.click(await card("Video 20 at 1:15"));
      fireEvent.click(screen.getByRole("button", { name: "Next" }));
      await screen.findByText("Page 2 of 2");
      fireEvent.click(await card("Video 20 at 1:30"));
      expect(screen.getByText("2 appearances in 1 place selected")).toBeInTheDocument();

      mockFaces.moveAppearances.mockResolvedValue({ outcomes: [moved(20)] });
      fireEvent.click(screen.getByRole("button", { name: "Not this person" }));
      expect(await screen.findByText(/Only the selected appearances move/)).toBeInTheDocument();
      await confirmMove();
      expect(await screen.findByRole("link", { name: "new face" })).toHaveAttribute("href", "/face/90");
      await waitFor(() =>
        expect(mockFaces.moveAppearances).toHaveBeenCalledWith(7, {
          moves: [{ hostType: "video", hostId: 20, groupKeys: ["track-20", "other-track"], appearanceIds: [20, 21] }],
          performerId: undefined,
          combineWithFaceId: undefined,
        }),
      );
      await waitFor(() => expect(screen.queryByRole("region", { name: "Selected appearances" })).toBeNull());
    });

    it("says that the last video also blocks the face when everything is selected", async () => {
      mockFaces.suspiciousAppearances.mockResolvedValue(suspiciousPage([suspicious(20)], { comparedCount: 1 }));
      openSuspicious();
      fireEvent.click(await card("Video 20"));
      fireEvent.click(screen.getByRole("button", { name: "Not this person" }));
      expect(await screen.findByText(/These are all appearances of this face/)).toBeInTheDocument();
    });

    it("does not combine new faces into a face the performer already had", async () => {
      const items = Array.from({ length: 12 }, (_, index) => suspicious(20 + index));
      mockFaces.suspiciousAppearances.mockResolvedValue(suspiciousPage(items));
      mockPerformers.find.mockResolvedValue({ items: [{ id: 31, name: "John Smith" }] });
      mockFaces.moveAppearances.mockImplementation(async (_id: number, { moves }: { moves: { hostId: number }[] }) => ({
        outcomes: moves.map(({ hostId }) =>
          moved(hostId, { targetFaceId: 55, createdNewFace: false, linkedPerformerName: "John Smith" }),
        ),
      }));
      openSuspicious();
      fireEvent.click(await screen.findByRole("button", { name: "Select all on this page" }));
      fireEvent.click(screen.getByRole("button", { name: "This is..." }));
      fireEvent.change(screen.getByLabelText("Search performers"), { target: { value: "john" } });
      fireEvent.click(await screen.findByRole("option", { name: "John Smith" }));
      await confirmMove();
      await waitFor(() => expect(mockFaces.moveAppearances).toHaveBeenCalledTimes(2));
      expect(mockFaces.moveAppearances.mock.calls[1][1].combineWithFaceId).toBeUndefined();
    });

    it("sends a long move in parts that end up on one face, and keeps only what failed selected", async () => {
      const items = Array.from({ length: 12 }, (_, index) => suspicious(20 + index));
      mockFaces.suspiciousAppearances.mockResolvedValue(suspiciousPage(items));
      mockPerformers.find.mockResolvedValue({ items: [{ id: 31, name: "John Smith" }] });
      mockFaces.moveAppearances.mockImplementation(async (_id: number, { moves }: { moves: { hostId: number }[] }) => ({
        outcomes: moves.map(({ hostId }) =>
          hostId === 31
            ? moved(hostId, { targetFaceId: null, createdNewFace: false, error: "The provider failed." })
            : moved(hostId, { createdNewFace: hostId < 30, linkedPerformerName: "John Smith" }),
        ),
      }));
      openSuspicious();
      fireEvent.click(await screen.findByRole("button", { name: "Select all on this page" }));
      fireEvent.click(screen.getByRole("button", { name: "This is..." }));
      fireEvent.change(screen.getByLabelText("Search performers"), { target: { value: "john" } });
      fireEvent.click(await screen.findByRole("option", { name: "John Smith" }));
      await confirmMove();
      expect(await screen.findByText(/The provider failed/)).toBeInTheDocument();
      expect(mockFaces.moveAppearances).toHaveBeenCalledTimes(2);
      const [first, later] = mockFaces.moveAppearances.mock.calls.map((call) => call[1]);
      expect(first.moves).toHaveLength(10);
      expect(first.combineWithFaceId).toBeUndefined();
      expect(later).toEqual({
        moves: [30, 31].map((id) => ({
          hostType: "video",
          hostId: id,
          groupKeys: ["track-" + id],
          appearanceIds: [id],
        })),
        performerId: 31,
        combineWithFaceId: 90,
      });
      expect(await screen.findByText("1 appearance in 1 place selected")).toBeInTheDocument();
      expect(await card("Video 31")).toHaveAttribute("aria-pressed", "true");
    });

    it("adds similar appearances to the selection, marked and removable, and says when there are more", async () => {
      mockFaces.suspiciousAppearances.mockResolvedValue(suspiciousPage([suspicious(20), suspicious(21)]));
      mockFaces.similarAppearances.mockResolvedValue({
        items: [suspicious(21), suspicious(70, { similarity: 0.41 })],
        totalCount: 510,
        selectionCompared: 1,
      });
      openSuspicious();
      fireEvent.click(await card("Video 20"));
      fireEvent.click(screen.getByRole("button", { name: "Select similar" }));
      await waitFor(() => expect(mockFaces.similarAppearances).toHaveBeenCalledWith(7, [20]));
      expect(await screen.findByText(/Added 2 of 510 similar appearances, the closest first/)).toBeInTheDocument();
      expect(screen.getByText("3 appearances in 3 places selected")).toBeInTheDocument();
      expect(screen.getAllByText("Added as similar", { selector: "span" })).toHaveLength(2);
      const added = screen.getByRole("region", { name: "Added as similar" });
      fireEvent.click(within(added).getByRole("button", { name: /Video 70/ }));
      expect(screen.getByText("2 appearances in 2 places selected")).toBeInTheDocument();
      expect(within(added).getByRole("button", { name: /Video 70/ })).toHaveAttribute("aria-pressed", "false");

      // Cleared means "not this one": another search leaves it as it is, and says so.
      fireEvent.click(screen.getByRole("button", { name: "Select similar" }));
      expect(await screen.findByText(/1 appearance that you cleared before stays cleared/)).toBeInTheDocument();
      expect(within(added).getByRole("button", { name: /Video 70/ })).toHaveAttribute("aria-pressed", "false");

      fireEvent.click(screen.getByRole("button", { name: "Clear" }));
      expect(screen.queryByText("Added as similar")).toBeNull();
    });

    it("keeps the selection while the reviewer looks at all appearances", async () => {
      mockFaces.suspiciousAppearances.mockResolvedValue(suspiciousPage([suspicious(20)]));
      openSuspicious();
      fireEvent.click(await card("Video 20"));
      const choice = screen.getByRole("group", { name: "Appearances to show" });
      fireEvent.click(within(choice).getByRole("button", { name: "All" }));
      await waitFor(() => expect(screen.queryByRole("region", { name: "Selected appearances" })).toBeNull());
      fireEvent.click(within(choice).getByRole("button", { name: "Suspicious" }));
      expect(await screen.findByText("1 appearance in 1 place selected")).toBeInTheDocument();
    });

    it("drops the selection when the whole face is linked to someone else", async () => {
      mockFaces.suspiciousAppearances.mockResolvedValue(suspiciousPage([suspicious(20)]));
      const { queryClient } = openSuspicious();
      fireEvent.click(await card("Video 20"));
      expect(screen.getByText("1 appearance in 1 place selected")).toBeInTheDocument();
      mockFaces.get.mockResolvedValue({ ...linkedFace, performerId: 13, performerName: "Alex Sample" });
      await act(async () => {
        await queryClient.invalidateQueries({ queryKey: ["face", 7] });
      });
      await waitFor(() => expect(screen.queryByRole("region", { name: "Selected appearances" })).toBeNull());
      expect(await card("Video 20")).toHaveAttribute("aria-pressed", "false");
    });

    it("does not select an appearance again that was marked as correct", async () => {
      mockFaces.suspiciousAppearances.mockResolvedValue(suspiciousPage([suspicious(20), suspicious(21)]));
      mockFaces.keepSuspiciousAppearances.mockResolvedValue({ keptCount: 0 });
      mockFaces.similarAppearances.mockResolvedValue({ items: [suspicious(21)], totalCount: 1, selectionCompared: 1 });
      openSuspicious();
      fireEvent.click(await card("Video 21"));
      fireEvent.click(screen.getByRole("button", { name: "Correct" }));
      expect(await screen.findByText(/Nothing to mark/)).toBeInTheDocument();
      fireEvent.click(await card("Video 20"));
      fireEvent.click(screen.getByRole("button", { name: "Select similar" }));
      expect(await screen.findByText(/No other appearance on this face looks like/)).toBeInTheDocument();
      expect(screen.getByText("1 appearance in 1 place selected")).toBeInTheDocument();
    });

    it("lets the reviewer clear one selected appearance that has left the list", async () => {
      mockFaces.suspiciousAppearances.mockResolvedValueOnce(suspiciousPage([suspicious(20), suspicious(21)]));
      mockFaces.suspiciousAppearances.mockResolvedValue(suspiciousPage([suspicious(21)]));
      const { queryClient } = openSuspicious();
      fireEvent.click(await screen.findByRole("button", { name: "Select all on this page" }));
      await act(async () => {
        await queryClient.invalidateQueries({ queryKey: ["face", 7, "suspicious-appearances"] });
      });
      expect(await screen.findByText("1 appearance selected outside this page")).toBeInTheDocument();
      fireEvent.keyDown(document, { key: "g" });
      fireEvent.keyDown(document, { key: "r" });
      expect(await card("Video 21")).toHaveFocus();
      fireEvent.click(await card("Video 20"));
      expect(screen.getByText("1 appearance in 1 place selected")).toBeInTheDocument();
    });

    it("cannot clear the selection while similar appearances are being looked up", async () => {
      mockFaces.suspiciousAppearances.mockResolvedValue(suspiciousPage([suspicious(20)]));
      mockFaces.similarAppearances.mockReturnValue(new Promise(() => {}));
      openSuspicious();
      fireEvent.click(await card("Video 20"));
      fireEvent.click(screen.getByRole("button", { name: "Select similar" }));
      expect(await screen.findByRole("button", { name: "Comparing..." })).toBeDisabled();
      expect(screen.getByRole("button", { name: "Clear" })).toBeDisabled();
    });

    it("marks every suspicious appearance as correct after a confirmation, and not with a selection", async () => {
      mockFaces.suspiciousAppearances.mockResolvedValueOnce(
        suspiciousPage([suspicious(20)], { totalCount: 74, suspiciousCount: 74 }),
      );
      // The refused attempt reads the page again, and the dialog then names the new number.
      mockFaces.suspiciousAppearances.mockResolvedValueOnce(
        suspiciousPage([suspicious(20)], { totalCount: 75, suspiciousCount: 75 }),
      );
      mockFaces.suspiciousAppearances.mockResolvedValue(suspiciousPage([]));
      mockFaces.keepSuspiciousAppearances.mockReset();
      mockFaces.keepSuspiciousAppearances.mockRejectedValueOnce(new Error("Connection lost"));
      mockFaces.keepSuspiciousAppearances.mockResolvedValue({ keptCount: 75 });
      openSuspicious();
      const all = await screen.findByRole("button", {
        name: "Mark all as correct",
      });
      fireEvent.keyDown(document, { key: "g" });
      fireEvent.keyDown(document, { key: "r" });
      const appearance = screen.getByRole("button", {
        name: /^Select the appearance/,
      });
      expect(appearance).toHaveFocus();
      fireEvent.keyDown(appearance, { key: " " });
      expect(all).toBeDisabled();
      fireEvent.click(screen.getByRole("button", { name: /^Select the appearance/ }));
      expect(all).toBeEnabled();

      fireEvent.click(all);
      expect(await screen.findByText("Mark 74 appearances as correct?")).toBeInTheDocument();
      expect(screen.getByText(/also on the other pages/)).toBeInTheDocument();
      expect(mockFaces.keepSuspiciousAppearances).not.toHaveBeenCalled();
      const dialog = screen.getByRole("dialog");
      await act(async () => {
        fireEvent.keyDown(dialog, {
          key: "Enter",
          ctrlKey: true,
        });
      });
      expect(await screen.findByText("Connection lost")).toBeInTheDocument();
      expect(mockFaces.keepSuspiciousAppearances).toHaveBeenLastCalledWith(7, { all: true, expectedCount: 74 });
      expect(await screen.findByText("Mark 75 appearances as correct?")).toBeInTheDocument();
      await act(async () => {
        expect(dialog.contains(document.activeElement)).toBe(true);
        fireEvent.keyDown(document.activeElement!, { key: "Enter", metaKey: true });
      });
      expect(mockFaces.keepSuspiciousAppearances).toHaveBeenLastCalledWith(7, { all: true, expectedCount: 75 });
      expect(await screen.findByText(/Marked 75 appearances as correct/)).toBeInTheDocument();
      expect(await screen.findByText(/Nothing suspicious to review/)).toBeInTheDocument();
      expect(screen.queryByRole("button", { name: "Mark all as correct" })).toBeNull();
    });

    it("shows a picture of the performer that an appearance resembles", async () => {
      mockFaces.suspiciousAppearances.mockResolvedValue(
        suspiciousPage([suspicious(20, { otherPerformerId: 13, otherName: "Maria Lopez", otherDetectionId: 77 })]),
      );
      openSuspicious();
      expect(await screen.findByText("Possibly Maria Lopez")).toBeInTheDocument();
      expect(screen.getByAltText("Reference for Maria Lopez")).toHaveAttribute("src", expect.stringContaining("77"));
    });

    it("does not load all appearances first when the page opens on the suspicious ones", async () => {
      mockFaces.suspiciousAppearances.mockResolvedValue(suspiciousPage([suspicious(20)]));
      openSuspicious();
      expect(await screen.findByText("1 suspicious of 1,098 compared")).toBeInTheDocument();
      expect(mockFaces.appearanceGroups).not.toHaveBeenCalled();
    });

    it("says when the selection has nothing to compare with", async () => {
      mockFaces.suspiciousAppearances.mockResolvedValue(suspiciousPage([suspicious(20)]));
      mockFaces.similarAppearances.mockResolvedValue({ items: [], totalCount: 0, selectionCompared: 0 });
      openSuspicious();
      fireEvent.click(await card("Video 20"));
      fireEvent.click(screen.getByRole("button", { name: "Select similar" }));
      expect(await screen.findByText(/None of the selected appearances has a usable face sample/)).toBeInTheDocument();
    });

    it("hides appearances that are marked as correct", async () => {
      mockFaces.suspiciousAppearances
        .mockResolvedValueOnce(suspiciousPage([suspicious(20)]))
        .mockResolvedValue(suspiciousPage([]));
      mockFaces.keepSuspiciousAppearances.mockResolvedValue({ keptCount: 1 });
      openSuspicious();
      fireEvent.click(await card("Video 20"));
      fireEvent.click(screen.getByRole("button", { name: "Correct" }));
      await waitFor(() => expect(mockFaces.keepSuspiciousAppearances).toHaveBeenCalledWith(7, { appearanceIds: [20] }));
      expect(await screen.findByText(/Marked 1 appearance as correct/)).toBeInTheDocument();
      expect(await screen.findByText(/Nothing suspicious to review/)).toBeInTheDocument();
    });

    it("does not offer a move for an appearance that cannot be named", async () => {
      mockFaces.suspiciousAppearances.mockResolvedValue(suspiciousPage([suspicious(20, { groupKey: null })]));
      openSuspicious();
      fireEvent.click(await card("Video 20"));
      expect(screen.getByRole("button", { name: "Not this person" })).toBeDisabled();
      expect(screen.getByText(/cannot be told from another one/)).toBeInTheDocument();
    });

    it.each([
      ["nothing is suspicious", {}, /This does not mean that every appearance is correct/],
      ["there is no reference", { hasReference: false }, /has no trusted reference for Jane Doe/],
      [
        "nothing could be compared",
        { comparedCount: 0, notComparedCount: 3 },
        /None of the appearances of this face could be compared/,
      ],
      ["some could not be compared", { notComparedCount: 3 }, /3 appearances could not be compared/],
    ])("explains an empty list when %s", async (_case, overrides, message) => {
      mockFaces.suspiciousAppearances.mockResolvedValue(suspiciousPage([], { concern: null, ...overrides }));
      openSuspicious();
      expect(
        await screen.findByText(
          (_text, element) => element?.tagName === "P" && message.test(element.textContent ?? ""),
        ),
      ).toBeInTheDocument();
    });
  });

  describe("while the face capabilities load", () => {
    const reviewedCategories = () => mockFaces.review.mock.calls.map(([, options]) => options.category);

    function openWithPendingCapabilities(search = "") {
      mockLinkedFaceWithSimilar([similarFace({ id: 17, label: "Candidate" })]);
      let answer!: (capabilities: object) => void;
      let fail!: (error: Error) => void;
      mockFaces.capabilities.mockImplementation(
        () =>
          new Promise((resolve, reject) => {
            answer = resolve;
            fail = reject;
          }),
      );
      window.history.replaceState(null, "", "/face/7?tab=review" + search);
      renderPage();
      return {
        answer: (capabilities: object) => act(async () => answer(capabilities)),
        fail: () => act(async () => fail(new Error("API Error 500: Example"))),
      };
    }

    it("waits, then loads only the ready faces", async () => {
      const capabilities = openWithPendingCapabilities();
      expect(await screen.findByText("Loading faces for review...")).toBeInTheDocument();
      expect(mockFaces.review).not.toHaveBeenCalled();

      await capabilities.answer({ canGroupSuggestions: true });
      expect(await findSelectButton("Candidate")).toBeInTheDocument();
      expect(reviewedCategories()).toEqual(["ready"]);
    });

    it.each(["has no provider", "fails"])("falls back to every suggestion when the check %s", async (outcome) => {
      const capabilities = openWithPendingCapabilities();
      expect(await screen.findByText("Loading faces for review...")).toBeInTheDocument();
      expect(mockFaces.review).not.toHaveBeenCalled();

      if (outcome === "fails") await capabilities.fail();
      else await capabilities.answer({ canGroupSuggestions: false });
      expect(await findSelectButton("Candidate")).toBeInTheDocument();
      expect(reviewedCategories()).toEqual(["review"]);
      expect(screen.queryByRole("button", { name: "Ready to link" })).toBeNull();
    });

    it("loads a group that does not depend on them at once", async () => {
      openWithPendingCapabilities("&searchMode=rejected");
      expect(await findSelectButton("Candidate")).toBeInTheDocument();
      expect(reviewedCategories()).toEqual(["rejected"]);
    });

    it("lets the reviewer choose Needs a look without waiting", async () => {
      openWithPendingCapabilities();
      fireEvent.click(await screen.findByRole("button", { name: "Needs a look" }));
      expect(await findSelectButton("Candidate")).toBeInTheDocument();
      expect(reviewedCategories()).toEqual(["review"]);
    });

    it("keeps Needs a look individual until the check shows that bulk selection is safe", async () => {
      const capabilities = openWithPendingCapabilities();
      const items = [17, 18, 19].map((id) => similarFace({ id, label: "Candidate " + id }));
      mockFaces.review.mockResolvedValue({ items, totalCount: 3, page: 1, perPage: 18 });
      fireEvent.click(await screen.findByRole("button", { name: "Needs a look" }));
      const first = await findSelectButton("Candidate 17");
      expect(screen.queryByRole("button", { name: /Select all/ })).toBeNull();

      fireEvent.click(first);
      fireEvent.click(await findSelectButton("Candidate 19"), { shiftKey: true });
      expect(screen.getByText("2 selected")).toBeInTheDocument();
      expect(screen.queryByRole("button", { name: /Select all|^Invert$/ })).toBeNull();

      await capabilities.answer({ canGroupSuggestions: false });
      expect(await screen.findByRole("button", { name: "Select all on this page" })).toBeInTheDocument();
    });
  });

  it("keeps the list and a failed face's selection while a failed capabilities check runs again", async () => {
    mockLinkedFaceWithSimilar([similarFace({ id: 17, label: "Candidate" })]);
    mockFaces.capabilities.mockRejectedValue(new Error("API Error 500: Example"));
    mockFaces.batchLink.mockResolvedValue({
      linked: [],
      rejected: [],
      skipped: [],
      failed: [{ faceId: 17, error: "Example" }],
    });
    window.history.replaceState(null, "", "/face/7?tab=review");
    renderPage();
    fireEvent.click(await findSelectButton("Candidate"));
    const checksBefore = mockFaces.capabilities.mock.calls.length;
    // The refresh after a batch covers the capabilities too. Hold this check to see the review meanwhile.
    let fail!: (error: Error) => void;
    mockFaces.capabilities.mockImplementation(
      () =>
        new Promise((_resolve, reject) => {
          fail = reject;
        }),
    );
    fireEvent.click(screen.getByRole("button", { name: "Link 1 face to Jane Doe" }));

    await waitFor(() => expect(mockFaces.capabilities.mock.calls.length).toBeGreaterThan(checksBefore));
    expect(await screen.findByText(/1 face could not be linked/)).toBeInTheDocument();
    expect(selectButton("Candidate")).toHaveAttribute("aria-pressed", "true");

    await act(async () => fail(new Error("API Error 500: Example")));
    expect(await screen.findByRole("button", { name: "Link 1 face to Jane Doe" })).toBeEnabled();
    expect(selectButton("Candidate")).toHaveAttribute("aria-pressed", "true");
  });

  it("previews ready matches, lets the reviewer remove exceptions and keeps faces that need a look individual", async () => {
    mockLinkedFaceWithSimilar([]);
    mockFaces.capabilities.mockResolvedValue({ canGroupSuggestions: true });
    mockFaces.review.mockImplementation(async (_id, { category }) => {
      const items = (category === "review" ? [17, 18, 19] : [17, 18]).map((id) => ({
        ...similarFace({ id, label: "Candidate " + id }),
        support: {
          similarity: 0.62,
          competingSimilarity: 0.32,
          supportingAssets: category === "review" ? 1 : 5,
          sharesMedia: category === "review",
        },
      }));
      return { items, totalCount: items.length, page: 1, perPage: 18 };
    });
    mockFaces.batchLink.mockResolvedValue({ linked: [17], rejected: [], skipped: [], failed: [] });
    window.history.replaceState(null, "", "/face/7?tab=review");
    renderPage();
    expect(await screen.findAllByText(/5 supporting files/)).toHaveLength(2);
    expect(mockFaces.review).toHaveBeenCalledWith(12, expect.objectContaining({ category: "ready", sort: "support" }), {
      signal: expect.any(AbortSignal),
    });
    expect(screen.queryByText(/selected$/)).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Select all 2 unlinked" }));
    fireEvent.click(await findSelectButton("Candidate 18"));
    expect(mockFaces.batchLink).not.toHaveBeenCalled();
    fireEvent.click(screen.getByRole("button", { name: "Link 1 face to Jane Doe" }));
    await waitFor(() =>
      expect(mockFaces.batchLink).toHaveBeenCalledWith(
        expect.objectContaining({ performerId: 12, faceIds: [17], reviewCategory: "ready" }),
      ),
    );
    const needsLook = screen.getByRole("button", { name: "Needs a look" });
    await waitFor(() => expect(needsLook).toBeEnabled());
    fireEvent.click(needsLook);
    await waitFor(() =>
      expect(mockFaces.review).toHaveBeenCalledWith(12, expect.objectContaining({ category: "review" }), {
        signal: expect.any(AbortSignal),
      }),
    );
    expect(await screen.findAllByText(/1 supporting file ·/)).toHaveLength(3);
    expect(screen.getAllByText(/Shared media ·/)).toHaveLength(3);
    expect(screen.queryByText(/Select all/)).toBeNull();
    fireEvent.click(await findSelectButton("Candidate 17"));
    expect(screen.queryByRole("button", { name: /Select all|^Invert$/ })).toBeNull();
    fireEvent.click(await findSelectButton("Candidate 19"), { shiftKey: true });
    expect(mockFaces.batchLink).toHaveBeenCalledTimes(1);
    fireEvent.click(screen.getByRole("button", { name: "Link 2 faces to Jane Doe" }));
    await waitFor(() =>
      expect(mockFaces.batchLink).toHaveBeenLastCalledWith(
        expect.objectContaining({ performerId: 12, faceIds: [17, 19], reviewCategory: "review" }),
      ),
    );
  });

  it("separates conflicting suggestions and requires individual selection", async () => {
    mockLinkedFaceWithSimilar([]);
    mockFaces.review.mockImplementation(async (_id, { category }) => ({
      items:
        category === "conflicts"
          ? [
              {
                ...similarFace({ id: 25, label: "Check me" }),
                topSuggestion: { performerName: "Someone Else", confidence: 72 },
              },
            ]
          : [],
      totalCount: category === "conflicts" ? 1 : 0,
      page: 1,
      perPage: 18,
    }));
    window.history.replaceState(null, "", "/face/7?tab=review");
    const { onNavigate } = renderPage();
    fireEvent.click(await screen.findByRole("button", { name: "Conflicts" }));
    const section = await screen.findByText("Possible Conflicts");
    expect(section).toHaveTextContent("1");
    expect(section.closest("details")).not.toHaveAttribute("open");
    expect(screen.queryByRole("textbox", { name: "Search list" })).toBeNull();
    fireEvent.click(section);
    expect(await screen.findByText(/Suggested for Someone Else/)).toBeInTheDocument();
    expect(screen.queryByText(/Select all/)).toBeNull();
    fireEvent.click(screen.getByRole("link", { name: "Open face Check me" }));
    expect(onNavigate).toHaveBeenCalledWith({ page: "face", id: 25 });
    fireEvent.click(await findSelectButton("Check me"));
    expect(screen.queryByText("Invert")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Needs a look" }));
    await waitFor(() => expect(screen.queryByText("1 selected")).toBeNull());
  });

  it("refreshes the similar list after a failed batch, since part of it may already be saved", async () => {
    mockLinkedFaceWithSimilar([
      similarFace({ id: 17, label: "Lookalike A" }),
      similarFace({ id: 18, label: "Lookalike B" }),
    ]);
    mockFaces.batchLink.mockRejectedValue(new Error("API Error 500: Internal Server Error"));

    renderPage();
    await screen.findByRole("heading", { name: "Jane Doe" });
    fireEvent.click(screen.getByRole("tab", { name: /Review Faces/i }));
    const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
    fireEvent.click(await findSelectButton("Lookalike B"));
    const callsBefore = mockFaces.review.mock.calls.length;

    fireEvent.click(within(bar).getByRole("button", { name: "Mark 1 as not Jane Doe" }));

    expect(await within(bar).findByRole("alert")).toHaveTextContent("Internal Server Error");
    await waitFor(() => expect(mockFaces.review.mock.calls.length).toBeGreaterThan(callsBefore));
    // A failed batch keeps the selection, so it can be sent again.
    expect(within(bar).getByText("1 selected")).toBeInTheDocument();
  });

  it("offers no review for the similar faces of a face that is not linked yet", async () => {
    mockAuth.canWrite = true;
    mockFaces.get.mockResolvedValue({
      ...linkedFace,
      label: "Unlinked lead",
      performerId: undefined,
      performerName: undefined,
    });
    mockFaces.capabilities.mockResolvedValue({ canEditOccurrences: false, canSuggest: false });
    mockFaces.deleteImpact.mockResolvedValue(noDeleteImpact);
    mockFaces.suggestions.mockResolvedValue([]);
    mockFaces.similar.mockResolvedValue({
      items: [similarFace({ id: 17, label: "Lookalike A" })],
      totalCount: 1,
      page: 1,
      perPage: 18,
    });
    mockFaces.detections.mockResolvedValue([]);
    mockFaces.appearances.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
    mockFaces.appearanceGroups.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
    mockEntityEngagement.get.mockResolvedValue(null);

    renderPage();
    await screen.findByRole("heading", { name: "Unlinked lead" });
    fireEvent.click(screen.getByRole("tab", { name: /Similar Performers/i }));
    await screen.findByText("Lookalike A");

    expect(screen.queryByRole("tab", { name: "Review Faces" })).toBeNull();
    expect(selectButton("Lookalike A")).toBeNull();
  });

  it("corrects a wrong appearance from the Appears In tab", async () => {
    mockAuth.canWrite = true;
    mockFaces.get.mockResolvedValue(linkedFace);
    mockFaces.capabilities.mockResolvedValue({ canEditOccurrences: true, canSuggest: false });
    mockFaces.deleteImpact.mockResolvedValue(noDeleteImpact);
    mockFaces.similar.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 18 });
    mockFaces.detections.mockResolvedValue([]);
    mockFaces.appearanceGroups.mockResolvedValue({
      items: [
        {
          kind: "video",
          id: 5,
          title: "Wrong person video",
          thumbnailUrl: "/thumb/5.jpg",
          hostCount: 1,
          frameSampleCount: 4,
          performers: [],
          items: [
            {
              appearance: {
                appearanceId: 91,
                hostType: "video",
                hostId: 5,
                title: "Wrong person video",
                thumbnailUrl: "/thumb/5.jpg",
                frameSampleCount: 4,
                retainedSpatialSampleCount: 2,
                segmentCount: 1,
              },
              crops: [],
              otherGalleryCount: 0,
            },
          ],
        },
      ],
      totalCount: 1,
      page: 1,
      perPage: 24,
    });
    mockFaces.hostTracks.mockResolvedValue([
      { groupKey: "a", sampleCount: 2, detectionCount: 2, firstSeenSeconds: 12, suggestedGroup: 0 },
    ]);
    mockFaces.moveAppearances.mockResolvedValue({
      outcomes: [{ hostType: "video", hostId: 5, targetFaceId: 44, createdNewFace: true, alreadyMoved: false }],
    });
    mockEntityEngagement.get.mockResolvedValue(null);

    renderPage();
    await screen.findByRole("heading", { name: "Jane Doe" });
    fireEvent.click(screen.getByRole("tab", { name: /Appears In/i }));

    // The only appearance in the video is someone else, so the face is not in that video at all.
    fireEvent.click(await screen.findByRole("button", { name: /Select the appearance in Wrong person video/ }));
    fireEvent.click(screen.getByRole("button", { name: /Not this person/ }));
    fireEvent.click(screen.getByRole("button", { name: "Move" }));
    await waitFor(() =>
      expect(mockFaces.moveAppearances).toHaveBeenCalledWith(7, {
        moves: [{ hostType: "video", hostId: 5, groupKeys: undefined }],
        performerId: undefined,
      }),
    );
    expect(await screen.findByText(/moved to a/)).toBeInTheDocument();
  });

  it("shows a gallery as one card, with corrections only on the videos and images outside galleries", async () => {
    mockAuth.canWrite = true;
    mockFaces.get.mockResolvedValue(linkedFace);
    mockFaces.capabilities.mockResolvedValue({ canEditOccurrences: true, canSuggest: false });
    mockFaces.deleteImpact.mockResolvedValue(noDeleteImpact);
    mockFaces.similar.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 18 });
    mockFaces.detections.mockResolvedValue([]);
    mockEntityEngagement.get.mockResolvedValue(null);
    const group = (kind: "gallery" | "image", id: number, title: string, hostCount: number) => ({
      kind,
      id,
      title,
      thumbnailUrl: "",
      date: "2030-05-01",
      hostCount,
      frameSampleCount: hostCount,
      performers: [{ id: 3, name: "Jane Doe" }],
      items: [
        {
          appearance: {
            appearanceId: id,
            hostType: "image",
            hostId: id,
            title,
            thumbnailUrl: "",
            frameSampleCount: 1,
            retainedSpatialSampleCount: 1,
            segmentCount: 0,
          },
          crops: [],
          otherGalleryCount: 0,
        },
      ],
    });
    mockFaces.appearanceGroups.mockResolvedValue({
      items: [group("gallery", 5, "Beach set", 34), group("image", 5, "Loose image", 1)],
      totalCount: 2,
      page: 1,
      perPage: 24,
    });
    window.history.replaceState(null, "", "/face/7?tab=appearances&view=grid");

    renderPage();

    expect(await screen.findByRole("link", { name: "Open Beach set" })).toHaveAttribute("href", "/gallery/5");
    expect(screen.getByRole("link", { name: "Open Loose image" })).toHaveAttribute("href", "/image/5");
    expect(screen.getByTitle("Images: 34")).toBeInTheDocument();
    expect(screen.getAllByRole("img", { name: "Gallery" })).not.toHaveLength(0);
    expect(screen.getAllByRole("link", { name: "Jane Doe" }).map((link) => link.getAttribute("href"))).toContain(
      "/performer/3",
    );
    expect(screen.getAllByRole("button", { name: "Separate" })).toHaveLength(1);
    expect(screen.getAllByRole("button", { name: "Not present" })).toHaveLength(1);
  });

  describe("searches keep their results in place while the next keystroke loads", () => {
    function mockUnlinkedFace() {
      mockAuth.canWrite = true;
      mockFaces.get.mockResolvedValue({
        ...linkedFace,
        label: "Unlinked lead",
        performerId: undefined,
        performerName: undefined,
      });
      mockFaces.capabilities.mockResolvedValue({ canEditOccurrences: false, canSuggest: false });
      mockFaces.deleteImpact.mockResolvedValue(noDeleteImpact);
      mockFaces.suggestions.mockResolvedValue([]);
      mockFaces.similar.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 18 });
      mockFaces.detections.mockResolvedValue([]);
      mockFaces.appearances.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
      mockFaces.appearanceGroups.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
      mockEntityEngagement.get.mockResolvedValue(null);
    }

    /**
     * Answers searches by their text, holding back the one for `heldQuery` until `finish` is called. Any
     * other call the page makes gets an empty page, so it cannot take a response meant for the search.
     */
    function answerSearches<T>(mock: ReturnType<typeof vi.fn>, answers: Record<string, T>, heldQuery: string) {
      const held = { finish: () => {} };
      const empty = { items: [], totalCount: 0, page: 1, perPage: 6 };
      mock.mockImplementation((options?: { q?: string }) => {
        const q = options?.q ?? "";
        if (q !== heldQuery) return Promise.resolve(answers[q] ?? empty);
        return new Promise((resolve) => {
          held.finish = () => resolve(answers[q]);
        });
      });
      return held;
    }

    const performerPage = (id: number, name: string) => ({ items: [{ id, name }], totalCount: 1, page: 1, perPage: 6 });

    it("tells performers with the same name apart by their disambiguation in Link to performer", async () => {
      mockUnlinkedFace();
      renderPage();
      mockPerformers.find.mockResolvedValue({
        items: [
          { id: 9, name: "Alex Example", disambiguation: "Northern Studio" },
          { id: 10, name: "Alex Example", disambiguation: "Southern Studio" },
        ],
        totalCount: 2,
        page: 1,
        perPage: 100,
      });
      mockFaces.link.mockResolvedValue({ ...linkedFace, performerId: 10, performerName: "Alex Example" });
      await screen.findByRole("heading", { name: "Unlinked lead" });
      fireEvent.change(screen.getByLabelText("Link to performer"), { target: { value: "Alex" } });

      expect(await screen.findByRole("option", { name: /Northern Studio/ })).toBeInTheDocument();
      // Creating here would skip the face's image; the page's own Create Performer sets it.
      expect(screen.queryByText(/^Create “/)).not.toBeInTheDocument();
      fireEvent.click(screen.getByRole("option", { name: /Southern Studio/ }));
      await waitFor(() => expect(mockFaces.link).toHaveBeenCalledWith(7, { performerId: 10 }));
    });

    it("in Link to performer", async () => {
      mockUnlinkedFace();
      renderPage();
      const search = answerSearches(
        mockPerformers.find,
        { Alex: performerPage(9, "Alexa Example"), Alexi: performerPage(10, "Alexis Example") },
        "Alexi",
      );
      await screen.findByRole("heading", { name: "Unlinked lead" });
      const input = screen.getByPlaceholderText("Search performers");
      fireEvent.change(input, { target: { value: "Alex" } });
      const firstResult = await screen.findByRole("option", { name: /Alexa Example/ });
      const listbox = screen.getByRole("listbox");
      expect(listbox.parentElement).toBe(document.body);
      expect(input).toHaveAttribute("aria-controls", listbox.id);
      fireEvent.keyDown(input, { key: "ArrowDown" });

      fireEvent.change(input, { target: { value: "Alexi" } });

      expect(screen.queryByText("Loading...")).not.toBeInTheDocument();
      expect(screen.getByRole("option", { name: /Alexa Example/ })).toBe(firstResult);
      expect(firstResult).toHaveAttribute("aria-disabled", "true");
      expect(listbox).toHaveAttribute("aria-busy", "true");
      expect(firstResult.className).not.toMatch(/opacity/);
      fireEvent.click(firstResult);
      fireEvent.keyDown(input, { key: "Enter" });
      expect(mockFaces.link).not.toHaveBeenCalled();

      search.finish();
      expect(await screen.findByRole("option", { name: /Alexis Example/ })).not.toHaveAttribute("aria-disabled");
      expect(listbox).not.toHaveAttribute("aria-busy");

      mockFaces.link.mockResolvedValue({ ...linkedFace, performerId: 10, performerName: "Alexis Example" });
      fireEvent.keyDown(input, { key: "ArrowDown" });
      fireEvent.keyDown(input, { key: "Enter" });
      await waitFor(() => expect(mockFaces.link).toHaveBeenCalledWith(7, { performerId: 10 }));
      expect(screen.queryByRole("listbox")).not.toBeInTheDocument();
    });

    it("says it is searching, not that nothing matched, while text after an empty answer loads", async () => {
      mockUnlinkedFace();
      renderPage();
      const search = answerSearches(
        mockPerformers.find,
        { Zz: { items: [], totalCount: 0, page: 1, perPage: 6 }, Zza: performerPage(11, "Zza Example") },
        "Zza",
      );
      await screen.findByRole("heading", { name: "Unlinked lead" });
      const input = screen.getByPlaceholderText("Search performers");
      fireEvent.change(input, { target: { value: "Zz" } });
      expect(await screen.findByText("No performers found")).toBeInTheDocument();

      fireEvent.change(input, { target: { value: "Zza" } });

      expect(screen.queryByText("No performers found")).not.toBeInTheDocument();
      expect(screen.getByText("Loading...")).toBeInTheDocument();
      search.finish();
      expect(await screen.findByRole("option", { name: /Zza Example/ })).not.toHaveAttribute("aria-disabled");
    });

    it("in the merge target search", async () => {
      mockUnlinkedFace();
      renderPage();
      const target = (id: number, label: string) => ({
        items: [{ ...linkedFace, id, label, performerId: undefined, performerName: undefined }],
        totalCount: 1,
        page: 1,
        perPage: 6,
      });
      const search = answerSearches(
        mockFaces.list,
        { Target: target(30, "Target one"), "Target t": target(31, "Target two") },
        "Target t",
      );
      await screen.findByRole("heading", { name: "Unlinked lead" });
      fireEvent.click(screen.getByTitle("More actions"));
      fireEvent.click(screen.getByRole("button", { name: "Merge" }));
      const input = screen.getByPlaceholderText("Search by face label or performer");
      fireEvent.change(input, { target: { value: "Target" } });
      const firstResult = await screen.findByRole("button", { name: /Target one/ });

      fireEvent.change(input, { target: { value: "Target t" } });

      expect(screen.queryByText("Searching faces...")).not.toBeInTheDocument();
      expect(screen.getByRole("button", { name: /Target one/ })).toBe(firstResult);
      expect(firstResult).toBeDisabled();
      expect(firstResult.className).not.toMatch(/opacity/);

      search.finish();
      expect(await screen.findByRole("button", { name: /Target two/ })).toBeEnabled();
    });

    it("says a failed performer search failed, offers a retry, and holds Create Performer back meanwhile", async () => {
      mockUnlinkedFace();
      renderPage();
      let failing = true;
      mockPerformers.find.mockImplementation(({ q }: { q?: string }) =>
        q === "Alexis" && failing
          ? Promise.reject(new Error("API Error 502: Bad Gateway"))
          : Promise.resolve(
              q === "Alexis" ? performerPage(10, "Alexis Example") : { items: [], totalCount: 0, page: 1, perPage: 6 },
            ),
      );
      await screen.findByRole("heading", { name: "Unlinked lead" });
      const createPerformer = screen.getByRole("button", { name: "Create Performer" });
      expect(createPerformer).toBeEnabled();

      fireEvent.change(screen.getByPlaceholderText("Search performers"), { target: { value: "Alexis" } });

      // A failure is not "no matches": the performer may well exist, so creating one now could duplicate it.
      const alert = await screen.findByRole("alert");
      expect(alert).toHaveTextContent("Could not search performers");
      expect(screen.queryByText("No performers found")).not.toBeInTheDocument();
      expect(createPerformer).toBeDisabled();
      expect(createPerformer).toHaveAttribute("title", expect.stringMatching(/search failed/i));

      // Clearing the text drops the failed search, and typing it again brings the failure back.
      const input = screen.getByPlaceholderText("Search performers");
      fireEvent.change(input, { target: { value: "" } });
      expect(createPerformer).toBeEnabled();
      fireEvent.change(input, { target: { value: "Alexis" } });
      await waitFor(() => expect(createPerformer).toBeDisabled());

      failing = false;
      fireEvent.click(within(await screen.findByRole("alert")).getByRole("button", { name: "Try again" }));
      expect(await screen.findByRole("option", { name: /Alexis Example/ })).not.toHaveAttribute("aria-disabled");
      expect(screen.queryByRole("alert")).not.toBeInTheDocument();
      expect(createPerformer).toBeEnabled();
    });

    it("finds a performer that Create Performer just made, after a search that did not", async () => {
      mockUnlinkedFace();
      renderPage();
      let created = false;
      mockPerformers.find.mockImplementation(() =>
        Promise.resolve(
          created ? performerPage(12, "New Example") : { items: [], totalCount: 0, page: 1, perPage: 100 },
        ),
      );
      mockFaces.createPerformer.mockImplementation(() => {
        created = true;
        return Promise.resolve({ ...linkedFace, performerId: 12, performerName: "New Example" });
      });
      await screen.findByRole("heading", { name: "Unlinked lead" });
      const input = screen.getByPlaceholderText("Search performers");
      fireEvent.change(input, { target: { value: "New Example" } });
      expect(await screen.findByText("No performers found")).toBeInTheDocument();

      fireEvent.click(screen.getByRole("button", { name: "Create Performer" }));
      const dialog = await screen.findByRole("dialog");
      fireEvent.click(within(dialog).getByRole("button", { name: /create/i }));
      await waitFor(() => expect(mockFaces.createPerformer).toHaveBeenCalled());

      fireEvent.focus(input);
      expect(await screen.findByRole("option", { name: "New Example" })).toBeInTheDocument();
    });

    it("says a failed merge target search failed and offers a retry", async () => {
      mockUnlinkedFace();
      renderPage();
      let failing = true;
      mockFaces.list.mockImplementation((options?: { q?: string }) =>
        options?.q === "Target" && failing
          ? Promise.reject(new Error("API Error 502: Bad Gateway"))
          : Promise.resolve({
              items:
                options?.q === "Target"
                  ? [{ ...linkedFace, id: 30, label: "Target one", performerId: undefined, performerName: undefined }]
                  : [],
              totalCount: 1,
              page: 1,
              perPage: 6,
            }),
      );
      await screen.findByRole("heading", { name: "Unlinked lead" });
      fireEvent.click(screen.getByTitle("More actions"));
      fireEvent.click(screen.getByRole("button", { name: "Merge" }));
      fireEvent.change(screen.getByPlaceholderText("Search by face label or performer"), {
        target: { value: "Target" },
      });

      const alert = await screen.findByRole("alert");
      expect(alert).toHaveTextContent("Could not search faces");
      expect(screen.queryByText("No merge targets matched that search.")).not.toBeInTheDocument();

      failing = false;
      fireEvent.click(within(alert).getByRole("button", { name: "Try again" }));
      expect(await screen.findByRole("button", { name: /Target one/ })).toBeEnabled();
    });
  });

  describe("list settings in the URL", () => {
    function mockLinkedFaceWithManySimilar() {
      mockFaces.get.mockResolvedValue(linkedFace);
      mockFaces.similar.mockResolvedValue({
        items: [similarFace({ label: "Similar Jane" })],
        totalCount: 40,
        page: 1,
        perPage: 18,
      });
      mockFaces.detections.mockResolvedValue([]);
      mockFaces.appearances.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
      mockFaces.appearanceGroups.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
      mockEntityEngagement.get.mockResolvedValue(null);
    }
    const urlParam = (key: string) => new URLSearchParams(window.location.search).get(key);

    it("records the Similar Performers page and search in the URL", async () => {
      window.history.replaceState(null, "", "/face/7?tab=similar");
      mockLinkedFaceWithManySimilar();

      renderPage();
      await screen.findByText("Similar Jane");
      fireEvent.click(screen.getAllByRole("button", { name: "Page 2" })[0]);
      await waitFor(() => expect(urlParam("page")).toBe("2"));
      fireEvent.change(screen.getByPlaceholderText("Search…"), { target: { value: "Jane" } });
      await waitFor(() => expect(urlParam("q")).toBe("Jane"));
      expect(urlParam("tab")).toBe("similar");
    });

    it("restores the Similar Performers list from a URL that carries its settings", async () => {
      window.history.replaceState(null, "", "/face/7?tab=similar&page=2&q=Jane&view=list");
      mockLinkedFaceWithManySimilar();

      renderPage();

      await waitFor(() =>
        expect(mockFaces.similar).toHaveBeenCalledWith(7, expect.objectContaining({ page: 2, q: "Jane" })),
      );
      expect(screen.getByPlaceholderText("Search…")).toHaveValue("Jane");
      // List view shows rows rather than tiles.
      expect(await screen.findByRole("button", { name: /^Similar Jane/ })).toBeInTheDocument();
    });

    // App gives each face its own page, but the lists must follow the URL even when the page is reused.
    it("starts another face's lists from their defaults", async () => {
      window.history.replaceState(null, "", "/face/7?tab=similar&page=2&q=Jane");
      mockLinkedFaceWithManySimilar();

      const { showFace } = renderPage();
      await waitFor(() =>
        expect(mockFaces.similar).toHaveBeenCalledWith(7, expect.objectContaining({ page: 2, q: "Jane" })),
      );

      act(() => {
        navigateToUrl("/face/8?tab=similar");
      });
      showFace(8);

      // Only the list asks for face 8's similar faces, at its defaults; the badge reads the same answer.
      await waitFor(() => expect(mockFaces.similar.mock.calls.filter(([faceId]) => faceId === 8)).toHaveLength(1));
      expect(mockFaces.similar.mock.calls.find(([faceId]) => faceId === 8)?.[1]).toEqual(
        expect.objectContaining({ page: 1, perPage: 18, q: undefined }),
      );
      expect(await screen.findByPlaceholderText("Search…")).toHaveValue("");
      expect(urlParam("page")).toBeNull();
    });

    it("brings a list's settings back when its tab is picked again", async () => {
      window.history.replaceState(null, "", "/face/7?tab=similar&page=2&q=Jane");
      mockLinkedFaceWithManySimilar();

      renderPage();
      await screen.findByText("Similar Jane");
      fireEvent.click(screen.getByRole("tab", { name: /Overview/i }));
      await waitFor(() => expect(urlParam("tab")).toBeNull());
      expect(urlParam("page")).toBeNull();

      fireEvent.click(screen.getByRole("tab", { name: /Similar Performers/i }));
      await waitFor(() => expect(urlParam("page")).toBe("2"));
      expect(urlParam("q")).toBe("Jane");
      expect(screen.getByPlaceholderText("Search…")).toHaveValue("Jane");
    });

    it("does not carry one tab's list settings into the other", async () => {
      window.history.replaceState(null, "", "/face/7?tab=similar&page=2&q=Jane");
      mockLinkedFaceWithManySimilar();

      renderPage();
      await screen.findByText("Similar Jane");
      fireEvent.click(screen.getByRole("tab", { name: /Appears In/i }));

      await waitFor(() => expect(urlParam("tab")).toBe("appearances"));
      expect(urlParam("page")).toBeNull();
      expect(urlParam("q")).toBeNull();
      // The face reports its appearance count, so the only request is the list's own.
      await waitFor(() => expect(mockFaces.appearanceGroups).toHaveBeenCalledTimes(1));
      expect(mockFaces.appearanceGroups).toHaveBeenCalledWith(
        7,
        expect.objectContaining({ page: 1, q: undefined, sort: "date", direction: "desc" }),
      );
      expect(mockFaces.appearances).not.toHaveBeenCalled();
    });

    it("keeps the review category and discovery pagination independent", async () => {
      mockLinkedFaceWithSimilar([similarFace({ id: 17, label: "Fragment" })]);
      mockLinkedFaceWithManySimilar();
      window.history.replaceState(null, "", "/face/7?tab=similar&page=2");
      renderPage();
      await screen.findByText("Similar Jane");
      fireEvent.click(await screen.findByRole("tab", { name: /Review Faces/ }));
      fireEvent.click(await screen.findByRole("button", { name: "View rejected" }));
      await waitFor(() => expect(urlParam("searchMode")).toBe("rejected"));
      expect(urlParam("page")).toBeNull();
      fireEvent.click(screen.getByRole("tab", { name: /Similar Performers/ }));
      await waitFor(() => expect(urlParam("page")).toBe("2"));
      expect(urlParam("searchMode")).toBeNull();
      fireEvent.click(screen.getByRole("tab", { name: /Review Faces/ }));
      await waitFor(() => expect(urlParam("searchMode")).toBe("rejected"));
    });
  });

  describe("reviewing similar faces across tabs and faces", () => {
    function mockReviewableFace() {
      mockAuth.canWrite = true;
      mockFaces.get.mockImplementation(async (faceId: number) => ({ ...linkedFace, id: faceId }));
      mockFaces.capabilities.mockResolvedValue({ canEditOccurrences: false, canSuggest: false });
      mockFaces.deleteImpact.mockResolvedValue(noDeleteImpact);
      mockFaces.detections.mockResolvedValue([]);
      mockFaces.appearances.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
      mockFaces.appearanceGroups.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
      mockEntityEngagement.get.mockResolvedValue(null);
    }
    const page = (items: Record<string, unknown>[]) => ({
      items,
      totalCount: items.length,
      page: 1,
      perPage: 18,
    });

    async function selectAndLink(label: string) {
      const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
      fireEvent.click(await findSelectButton(label));
      fireEvent.click(within(bar).getByRole("button", { name: "Link 1 face to Jane Doe" }));
      await waitFor(() => expect(mockFaces.batchLink).toHaveBeenCalledTimes(1));
      return bar;
    }

    it("says when the list could not be refreshed and offers to try again", async () => {
      mockReviewableFace();
      let batchSent = false;
      let refreshFails = true;
      mockFaces.review.mockImplementation(() =>
        !batchSent
          ? Promise.resolve(page([similarFace({ id: 17, label: "Keep" })]))
          : refreshFails
            ? Promise.reject(new Error("API Error 504: Gateway Timeout"))
            : Promise.resolve(
                page([similarFace({ id: 17, label: "Keep", performerId: 12, performerName: "Jane Doe" })]),
              ),
      );
      mockFaces.batchLink.mockImplementation(async () => {
        batchSent = true;
        return { linked: [17], rejected: [], skipped: [], failed: [] };
      });
      window.history.replaceState(null, "", "/face/7?tab=review");

      renderPage();
      const bar = await selectAndLink("Keep");

      const alert = await within(bar).findByRole("alert");
      expect(alert).toHaveTextContent("could not be refreshed");

      refreshFails = false;
      fireEvent.click(within(alert).getByRole("button", { name: "Try again" }));
      await waitFor(() => expect(within(bar).queryByRole("alert")).not.toBeInTheDocument());
      expect(within(bar).getByText("No faces here can be linked to Jane Doe.")).toBeInTheDocument();
    });

    // A list can show a face as an ordinary candidate after the reviewer marked it as someone else, for example
    // another face's list cached from before that mark. Selected there, the face goes only as an ordinary
    // candidate, never as an override, so the server leaves it alone; the review reports that.
    it("sends a face another face's old list shows unmarked only as a candidate the server refuses", async () => {
      mockReviewableFace();
      mockFaces.suggestions.mockResolvedValue([]);
      mockFaces.review.mockResolvedValue(page([similarFace({ id: 18, label: "Not them" })]));
      mockFaces.batchLink.mockResolvedValue({
        linked: [],
        rejected: [],
        skipped: [{ faceId: 18, reason: "Face is marked as not this performer." }],
        failed: [],
      });
      window.history.replaceState(null, "", "/face/7?tab=review");

      renderPage();
      const bar = await selectAndLink("Not them");
      expect(mockFaces.batchLink).toHaveBeenCalledWith({
        performerId: 12,
        faceIds: [18],
        reviewCategory: "review",
        overrideRejectFaceIds: [],
      });
      expect(await within(bar).findByRole("status")).toHaveTextContent(
        "Left 1 face unchanged: Face is marked as not this performer.",
      );
    });

    it("marks every face's similar list out of date after a batch, not only the reviewed face's", async () => {
      mockReviewableFace();
      mockFaces.review.mockResolvedValue(page([similarFace({ id: 18, label: "Not them" })]));
      mockFaces.similar.mockImplementation(async (faceId: number) =>
        faceId === 20 ? page([]) : page([similarFace({ id: 18, label: "Not them" })]),
      );
      mockFaces.batchLink.mockResolvedValue({ linked: [], rejected: [18], skipped: [], failed: [] });
      // Face 20, which the batch does not touch, was looked at first and its list is cached.
      window.history.replaceState(null, "", "/face/20?tab=similar");
      const { showFace } = renderPage();
      showFace(20);
      await waitFor(() => expect(mockFaces.similar).toHaveBeenCalledWith(20, expect.anything()));
      act(() => navigateToUrl("/face/7?tab=review"));
      showFace(7);
      const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
      fireEvent.click(await findSelectButton("Not them"));
      fireEvent.click(within(bar).getByRole("button", { name: "Mark 1 as not Jane Doe" }));
      expect(await within(bar).findByRole("status")).toHaveTextContent("Remembered 1 face");

      act(() => navigateToUrl("/face/20?tab=similar"));
      showFace(20);
      await waitFor(() => expect(mockFaces.similar.mock.calls.filter(([faceId]) => faceId === 20)).toHaveLength(2));
    });

    it("holds every face's review while any face's batch is saving", async () => {
      mockReviewableFace();
      mockFaces.review.mockImplementation(async (faceId: number) =>
        page([similarFace({ id: faceId === 12 ? 30 : 18, label: faceId === 12 ? "Not them" : "Not them" })]),
      );
      let finishBatch: () => void = () => {};
      mockFaces.batchLink.mockImplementation(
        () =>
          new Promise((resolve) => {
            finishBatch = () => resolve({ linked: [], rejected: [18], skipped: [], failed: [] });
          }),
      );
      window.history.replaceState(null, "", "/face/7?tab=review");

      const { showFace } = renderPage();
      const bar = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
      fireEvent.click(await findSelectButton("Not them"));
      fireEvent.click(within(bar).getByRole("button", { name: "Mark 1 as not Jane Doe" }));
      await waitFor(() => expect(mockFaces.batchLink).toHaveBeenCalledTimes(1));

      // Face 20, linked to the same performer, is opened while face 7's batch saves: two batches at once could
      // race, so its review waits and says why.
      act(() => navigateToUrl("/face/20?tab=review"));
      showFace(20);
      const bar20 = await screen.findByRole("region", { name: "Link faces to Jane Doe" });
      expect(
        await within(bar20).findByText("Another face's batch is saving. This review waits until it is done."),
      ).toBeInTheDocument();
      expect(within(bar20).getByRole("button", { name: "Select all 1 unlinked" })).toBeDisabled();
      fireEvent.click(await findSelectButton("Not them"));
      expect(within(bar20).queryByText("1 selected")).not.toBeInTheDocument();

      await act(async () => finishBatch());
      await waitFor(() => expect(within(bar20).getByRole("button", { name: "Select all 1 unlinked" })).toBeEnabled());
      expect(within(bar20).queryByText(/Another face's batch is saving/)).not.toBeInTheDocument();
    });

    it("starts a selection afresh on another face", async () => {
      mockReviewableFace();
      mockFaces.review.mockImplementation(async (faceId: number) =>
        faceId === 12
          ? page([similarFace({ id: 17, label: "Keep" })])
          : page([similarFace({ id: 30, label: "Other" })]),
      );
      window.history.replaceState(null, "", "/face/7?tab=review");

      const { showFace } = renderPage();
      fireEvent.click(await findSelectButton("Keep"));
      expect(screen.getByText("1 selected")).toBeInTheDocument();

      act(() => navigateToUrl("/face/8?tab=review"));
      showFace(8);
      await screen.findByRole("heading", { name: "Keep", level: 3 });
      expect(screen.queryByText("1 selected")).not.toBeInTheDocument();
    });

    it("shows no Similar Performers count, rather than 0, while no answer at the defaults exists", async () => {
      mockReviewableFace();
      mockFaces.similar.mockResolvedValue({ ...page([similarFace({ id: 17, label: "Keep" })]), totalCount: 40 });
      window.history.replaceState(null, "", "/face/7?tab=similar&page=2");

      renderPage();
      await screen.findByText("Keep");
      expect(screen.getByRole("tab", { name: /Similar Performers/i })).not.toHaveTextContent(/\d/);

      fireEvent.click(screen.getByRole("tab", { name: /Overview/i }));
      await waitFor(() => expect(screen.getByRole("tab", { name: /Similar Performers/i })).toHaveTextContent("40"));
    });

    it("asks for the appearance count only when the face does not report one", async () => {
      mockReviewableFace();
      mockFaces.similar.mockResolvedValue(page([]));
      mockFaces.appearances.mockResolvedValue({ items: [], totalCount: 5, page: 1, perPage: 24 });
      mockFaces.appearanceGroups.mockResolvedValue({ items: [], totalCount: 5, page: 1, perPage: 24 });

      const { unmount } = renderPage();
      await screen.findByRole("heading", { name: "Jane Doe" });
      expect(screen.getByRole("tab", { name: /Appears In/i })).toHaveTextContent("6");
      expect(mockFaces.appearances).not.toHaveBeenCalled();
      unmount();

      mockFaces.get.mockImplementation(async (faceId: number) => ({ ...linkedFace, id: faceId, appearanceCount: 0 }));
      renderPage();
      await screen.findByRole("heading", { name: "Jane Doe" });
      await waitFor(() => expect(screen.getByRole("tab", { name: /Appears In/i })).toHaveTextContent("5"));
      expect(mockFaces.appearances).toHaveBeenCalledTimes(1);
    });

    it("starts each face's lists from its own defaults, not from another face's last settings", async () => {
      mockReviewableFace();
      mockFaces.similar.mockResolvedValue(page([]));
      mockFaces.appearances.mockResolvedValue({ items: [], totalCount: 60, page: 1, perPage: 24 });
      mockFaces.appearanceGroups.mockResolvedValue({ items: [], totalCount: 60, page: 1, perPage: 24 });
      window.history.replaceState(null, "", "/face/7?tab=appearances&page=2");

      const { showFace } = renderPage();
      await waitFor(() =>
        expect(mockFaces.appearanceGroups).toHaveBeenCalledWith(7, expect.objectContaining({ page: 2 })),
      );
      // Leaving the tab keeps its settings for this face only.
      fireEvent.click(screen.getByRole("tab", { name: /Overview/i }));

      act(() => {
        navigateToUrl("/face/8");
      });
      showFace(8);
      await screen.findAllByRole("tab", { name: /Appears In/i });
      fireEvent.click(screen.getByRole("tab", { name: /Appears In/i }));

      await waitFor(() => expect(mockFaces.appearanceGroups).toHaveBeenCalledWith(8, expect.anything()));
      expect(
        mockFaces.appearanceGroups.mock.calls.filter(([faceId]) => faceId === 8).map(([, options]) => options.page),
      ).toEqual([1]);
    });

    it("asks for a face's similar faces once when the tab opens at its defaults, and once at another page size", async () => {
      mockReviewableFace();
      mockFaces.similar.mockResolvedValue(page([similarFace({ id: 17, label: "Keep" })]));
      window.history.replaceState(null, "", "/face/7?tab=similar");

      const { unmount } = renderPage();
      await screen.findByText("Keep");
      expect(mockFaces.similar).toHaveBeenCalledTimes(1);
      unmount();

      mockFaces.similar.mockClear();
      // List view: the endless grid is virtualized and needs a layout this test environment lacks.
      window.history.replaceState(null, "", "/face/7?tab=similar&perPage=infinite&view=list");
      renderPage();
      await screen.findByText("Keep");
      expect(mockFaces.similar).toHaveBeenCalledTimes(1);
      expect(mockFaces.similar).toHaveBeenCalledWith(7, expect.objectContaining({ perPage: 60 }));
    });

    it("shows Appears In list view by pages even when the link asks for endless scrolling", async () => {
      mockReviewableFace();
      mockFaces.similar.mockResolvedValue(page([]));
      mockFaces.appearances.mockResolvedValue({ items: [], totalCount: 60, page: 1, perPage: 24 });
      mockFaces.appearanceGroups.mockResolvedValue({ items: [], totalCount: 60, page: 1, perPage: 24 });
      window.history.replaceState(null, "", "/face/7?tab=appearances&perPage=infinite");

      renderPage();

      await waitFor(() =>
        expect(mockFaces.appearanceGroups).toHaveBeenCalledWith(7, expect.objectContaining({ perPage: 24 })),
      );
      expect(await screen.findAllByRole("button", { name: "Page 2" })).not.toHaveLength(0);
      expect(screen.queryByText(/NaN|Infinity/)).not.toBeInTheDocument();
    });
  });

  describe("active tab in the URL", () => {
    function mockLinkedFace() {
      mockFaces.get.mockResolvedValue(linkedFace);
      mockFaces.similar.mockResolvedValue({
        items: [similarFace({ label: "Similar Jane" })],
        totalCount: 1,
        page: 1,
        perPage: 18,
      });
      mockFaces.detections.mockResolvedValue([]);
      mockFaces.appearances.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
      mockFaces.appearanceGroups.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
      mockEntityEngagement.get.mockResolvedValue(null);
    }

    it("opens the tab the URL names", async () => {
      window.history.replaceState(null, "", "/face/7?tab=similar");
      mockLinkedFace();

      renderPage();

      expect(await screen.findByText(/One face per other performer/)).toBeInTheDocument();
      expect(screen.getByRole("tab", { name: /Similar Performers/i })).toHaveAttribute("aria-selected", "true");
    });

    it("records the selected tab in the URL and drops it for Overview", async () => {
      window.history.replaceState(null, "", "/face/7");
      mockLinkedFace();

      renderPage();
      await screen.findByRole("heading", { name: "Jane Doe" });

      fireEvent.click(screen.getByRole("tab", { name: /Similar Performers/i }));
      expect(await screen.findByText(/One face per other performer/)).toBeInTheDocument();
      expect(new URLSearchParams(window.location.search).get("tab")).toBe("similar");

      fireEvent.click(screen.getByRole("tab", { name: /Overview/i }));
      await waitFor(() =>
        expect(screen.getByRole("tab", { name: /Overview/i })).toHaveAttribute("aria-selected", "true"),
      );
      expect(new URLSearchParams(window.location.search).has("tab")).toBe(false);
    });

    // App gives each face its own page, but the tab must follow the URL even when the page is reused.
    it("opens another face on the tab its own URL names", async () => {
      window.history.replaceState(null, "", "/face/7?tab=similar");
      mockLinkedFace();

      const { showFace } = renderPage();
      expect(await screen.findByText(/One face per other performer/)).toBeInTheDocument();

      act(() => {
        navigateToUrl("/face/8");
      });
      showFace(8);

      await waitFor(() =>
        expect(screen.getByRole("tab", { name: /Overview/i })).toHaveAttribute("aria-selected", "true"),
      );
      expect(screen.queryByText(/One face per other performer/)).not.toBeInTheDocument();
    });

    it("falls back to Overview for a tab the page does not have", async () => {
      window.history.replaceState(null, "", "/face/7?tab=bogus");
      mockLinkedFace();

      renderPage();
      await screen.findByRole("heading", { name: "Jane Doe" });

      expect(screen.getByRole("tab", { name: /Overview/i })).toHaveAttribute("aria-selected", "true");
      expect(screen.queryByText(/One face per other performer/)).not.toBeInTheDocument();
    });
  });

  describe("FaceDetailPage header performer", () => {
    function mockHeaderFace(face: Record<string, unknown>) {
      mockFaces.get.mockResolvedValue(face);
      mockFaces.capabilities.mockResolvedValue({ canEditOccurrences: false, canSuggest: false });
      mockFaces.deleteImpact.mockResolvedValue(noDeleteImpact);
      mockFaces.detections.mockResolvedValue([]);
      mockFaces.appearances.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
      mockFaces.appearanceGroups.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 24 });
      mockFaces.similar.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 18 });
      mockEntityEngagement.get.mockResolvedValue(null);
    }

    it("links a linked face's performer from the header", async () => {
      mockHeaderFace(linkedFace);
      const { onNavigate } = renderPage();

      const chip = await screen.findByRole("link", { name: "Linked to Jane Doe" });
      expect(chip).toHaveAttribute("href", "/performer/12");
      // The Overview tab's Linked Performer section links the same way.
      const overviewLink = screen.getByRole("link", { name: "Jane Doe" });
      expect(overviewLink).toHaveAttribute("href", "/performer/12");

      // A modified click leaves the browser to open the link in a new tab.
      expect(fireEvent.click(chip, { ctrlKey: true })).toBe(true);
      expect(fireEvent.click(overviewLink, { ctrlKey: true })).toBe(true);
      expect(onNavigate).not.toHaveBeenCalled();

      fireEvent.click(chip);
      expect(onNavigate).toHaveBeenCalledWith({ page: "performer", id: 12 });
      expect(screen.queryByText("Unlinked")).not.toBeInTheDocument();
    });

    it("shows the performer without a link to a user who cannot read performers, by id when it has no name", async () => {
      mockAuth.readsPerformers = false;
      mockHeaderFace({ ...linkedFace, performerName: undefined });
      renderPage();

      await screen.findByRole("heading", { level: 1 });
      // The header chip, not the Overview tab's own performer name, which also names the performer.
      const headerChip = screen.getAllByText("Performer #12").find((element) => element.closest(".basis-full"));
      expect(headerChip).toBeDefined();
      expect(headerChip?.closest("a")).toBeNull();
      expect(screen.queryByRole("link", { name: "Linked to Performer #12" })).not.toBeInTheDocument();
      expect(screen.queryByRole("link", { name: "Performer #12" })).not.toBeInTheDocument();
    });

    it("says an unlinked face is unlinked and marks a suggested title", async () => {
      mockHeaderFace({
        ...linkedFace,
        label: undefined,
        performerId: undefined,
        performerName: undefined,
        topSuggestion: { performerId: 12, performerName: "Jane Doe", confidence: 0.9 },
      });
      renderPage();

      expect(await screen.findByRole("heading", { level: 1, name: "Jane Doe (suggested)" })).toBeInTheDocument();
      expect(screen.getByText("Unlinked")).toBeInTheDocument();
      expect(screen.queryByRole("link", { name: "Linked to Jane Doe" })).not.toBeInTheDocument();
    });
  });
});

const linkedFace = {
  id: 7,
  label: "Dracuina",
  performerId: 12,
  performerName: "Jane Doe",
  ignored: false,
  detectionCount: 18,
  videoCount: 4,
  appearanceCount: 6,
  frameSampleCount: 11,
  imageCount: 2,
  createdAt: "2026-04-01T12:00:00Z",
  updatedAt: "2026-04-02T12:00:00Z",
};

function similarFace(overrides: Record<string, unknown>) {
  return {
    id: 17,
    ignored: false,
    detectionCount: 9,
    videoCount: 3,
    imageCount: 1,
    createdAt: "2026-03-30T12:00:00Z",
    updatedAt: "2026-04-03T12:00:00Z",
    appearanceCount: 4,
    frameSampleCount: 7,
    distance: 0.1234,
    ...overrides,
  };
}

/** The selection toggle of the similar face card titled `label`, or null when that face cannot be selected. */
function selectButton(label: string) {
  const card = screen.getByRole("heading", { name: label, level: 3 }).closest(".entity-card");
  if (!card) throw new Error(`No card for ${label}`);
  return within(card as HTMLElement).queryByRole("button", {
    name: (name) => name === `Select ${label}` || name === `Deselect ${label}`,
  });
}

async function findSelectButton(label: string) {
  await screen.findByRole("heading", { name: label, level: 3 });
  const button = selectButton(label);
  if (!button) throw new Error(`${label} cannot be selected`);
  return button;
}
