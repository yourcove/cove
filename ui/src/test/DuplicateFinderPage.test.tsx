import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import type { ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { DuplicateSearchGroup, DuplicateSearchInfo, Video } from "../api/types";
import {
  copyKey,
  phashDistance,
  rowTones,
  toReviewGroup,
  COMPARISON_ROWS,
} from "../components/duplicates/duplicateModel";
import { DuplicateFinderPage } from "../pages/DuplicateFinderPage";

const mocks = vi.hoisted(() => ({
  getDuplicateSearch: vi.fn(),
  getDuplicateSearchGroups: vi.fn(),
  listDuplicateSearches: vi.fn(),
  startDuplicateSearch: vi.fn(),
  updateDuplicateSearchDecision: vi.fn(),
  resolveDuplicateGroups: vi.fn(),
  assessMerge: vi.fn(),
  ignoreDuplicateGroup: vi.fn(),
  restoreDuplicateGroup: vi.fn(),
  registerKeyboardActions: vi.fn(),
}));

vi.mock("../api/client", () => ({
  videos: {
    getDuplicateSearch: mocks.getDuplicateSearch,
    getDuplicateSearchGroups: mocks.getDuplicateSearchGroups,
    listDuplicateSearches: mocks.listDuplicateSearches,
    startDuplicateSearch: mocks.startDuplicateSearch,
    updateDuplicateSearchDecision: mocks.updateDuplicateSearchDecision,
    resolveDuplicateGroups: mocks.resolveDuplicateGroups,
    assessMerge: mocks.assessMerge,
    ignoreDuplicateGroup: mocks.ignoreDuplicateGroup,
    restoreDuplicateGroup: mocks.restoreDuplicateGroup,
    autoSelectDuplicateKeepers: vi.fn(),
    deleteDuplicateSearch: vi.fn(),
    screenshotUrl: vi.fn(() => "/test-video.jpg"),
    streamUrl: vi.fn(() => "/test-video.mp4"),
    transcodeUrl: vi.fn(() => "/test-video-transcode.mp4"),
  },
  jobs: { get: vi.fn(), cancel: vi.fn() },
  metadata: { libraryFolders: vi.fn(async () => []) },
  entityEngagement: { batch: vi.fn(async () => []) },
}));

vi.mock("../components/VideoPreviewThumbnail", () => ({
  VideoPreviewThumbnail: ({ children }: { children?: ReactNode }) => <div data-testid="preview">{children}</div>,
}));

vi.mock("../components/QuickViewDialog", () => ({ QuickViewDialog: () => null }));

vi.mock("../keyboard/KeyboardShortcutProvider", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../keyboard/KeyboardShortcutProvider")>()),
  useRegisterKeyboardActions: mocks.registerKeyboardActions,
}));

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ hasPermission: () => true }),
}));

const completedSearch: DuplicateSearchInfo = {
  id: "saved-search",
  jobId: "duplicate-search-job",
  matchType: "phash",
  distance: 4,
  durationDiff: 5,
  includePaths: [],
  excludePaths: [],
  minimumDuration: 0,
  keeperRules: [{ type: "resolution" }],
  status: "completed",
  candidateCount: 30_000,
  groupCount: 1,
  videoCount: 2,
  counts: { unresolved: 1, queued: 0, resolved: 0, ignored: 0, failed: 0 },
  reclaimableBytes: 120_000_000,
  removableVideoCount: 1,
  removedBytes: 0,
  removedVideoCount: 0,
  resolutionJobId: null,
  createdAt: "2026-08-25T00:00:00Z",
  startedAt: "2026-08-25T00:00:01Z",
  completedAt: "2026-08-25T00:00:02Z",
  expiresAt: "2026-09-01T00:00:02Z",
};

function video(id: number, width: number, height: number, codec: string, bitRate: number): Video {
  return {
    id,
    title: `Candidate ${id}`,
    organized: false,
    urls: [],
    tags: [],
    performers: [],
    files: [
      {
        id: id * 10,
        path: `/library/candidate-${id}.mp4`,
        basename: `candidate-${id}.mp4`,
        format: "mp4",
        width,
        height,
        duration: 120,
        videoCodec: codec,
        audioCodec: "aac",
        frameRate: 30,
        bitRate,
        size: 120_000_000,
        fingerprints: [{ type: "phash", value: id === 1 ? "ff00ff00ff00ff00" : "ff00ff00ff00ff01" }],
      },
    ],
    primaryFileId: id * 10,
    groups: [],
    galleries: [],
    remoteIds: [],
    createdAt: "2026-08-25T00:00:00Z",
    updatedAt: "2026-08-25T00:00:00Z",
  };
}

const group: DuplicateSearchGroup = {
  id: 7,
  position: 0,
  status: "unresolved",
  videos: [video(1, 3840, 2160, "hevc", 8_000_000), video(2, 1920, 1080, "h264", 4_000_000)],
  keepVideoIds: [1],
  decisionSource: "auto",
  decisionRule: "resolution",
  resolutionAction: null,
  deleteFiles: false,
  error: null,
  resolvedAt: null,
  removedVideoCount: 0,
  removedBytes: 0,
  reclaimableBytes: 120_000_000,
  fileIds: [],
  keepFileIds: [],
};

const nextGroup: DuplicateSearchGroup = {
  ...group,
  id: 8,
  position: 1,
  videos: [video(3, 1920, 1080, "h264", 6_000_000), video(4, 1280, 720, "h264", 3_000_000)],
  keepVideoIds: [3],
};

const storage = new Map<string, string>();
const localStorageStub = {
  getItem: (key: string) => storage.get(key) ?? null,
  setItem: (key: string, value: string) => void storage.set(key, value),
  removeItem: (key: string) => void storage.delete(key),
  clear: () => storage.clear(),
};

function renderPage() {
  return render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <DuplicateFinderPage onNavigate={vi.fn()} />
    </QueryClientProvider>,
  );
}

describe("DuplicateFinderPage", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    storage.clear();
    Object.defineProperty(window, "localStorage", { configurable: true, value: localStorageStub });
    mocks.listDuplicateSearches.mockResolvedValue([]);
    mocks.getDuplicateSearch.mockResolvedValue(completedSearch);
    mocks.getDuplicateSearchGroups.mockResolvedValue({ items: [group], totalCount: 1, page: 1, perPage: 10 });
    mocks.updateDuplicateSearchDecision.mockResolvedValue(undefined);
    mocks.resolveDuplicateGroups.mockResolvedValue({ queuedGroupCount: 1, jobId: "resolve-job" });
    mocks.assessMerge.mockResolvedValue([]);
  });

  afterEach(() => {
    window.history.replaceState({}, "", "/");
  });

  it("starts a search with the remembered settings", async () => {
    window.history.replaceState({}, "", "/duplicates");
    mocks.startDuplicateSearch.mockResolvedValue({ searchId: "new-search", jobId: "job", candidateCount: 10 });
    renderPage();

    fireEvent.click(screen.getByRole("radio", { name: /Identical files/ }));
    fireEvent.click(screen.getByRole("button", { name: /Find duplicates/ }));

    await waitFor(() => expect(mocks.startDuplicateSearch).toHaveBeenCalled());
    expect(mocks.startDuplicateSearch.mock.calls[0][0]).toMatchObject({ matchType: "fingerprint", distance: 0 });
    expect(JSON.parse(window.localStorage.getItem("cove.duplicates.search.v2")!).matchType).toBe("fingerprint");
    await waitFor(() => expect(window.location.search).toContain("search=new-search"));
  });

  it("compares a saved group side by side and highlights the better copy", async () => {
    window.history.replaceState({}, "", "/duplicates?search=saved-search");
    renderPage();

    const card = await screen.findByText("Group 1");
    const article = card.closest("article")!;
    expect(within(article).getByText("Auto: highest resolution")).toBeInTheDocument();
    expect(within(article).getByText("Visual distance 1")).toBeInTheDocument();
    expect(within(article).getByText(/HEVC/)).toBeInTheDocument();
    expect(within(article).getByText("8.0 Mbps")).toBeInTheDocument();
    expect(within(article).getByText("Keeping this copy")).toBeInTheDocument();
    expect(mocks.getDuplicateSearchGroups).toHaveBeenCalledWith(
      "saved-search",
      expect.objectContaining({ status: "unresolved" }),
    );
  });

  it("switches the keeper with one click", async () => {
    window.history.replaceState({}, "", "/duplicates?search=saved-search");
    renderPage();

    fireEvent.click(await screen.findByRole("button", { name: /Keep this instead/ }));

    await waitFor(() =>
      expect(mocks.updateDuplicateSearchDecision).toHaveBeenCalledWith("saved-search", 7, [2], false),
    );
  });

  it("falls back to the last page that still has groups when the requested page is past the end", async () => {
    window.history.replaceState({}, "", "/duplicates?search=saved-search&q=candidate&page=3");
    let releaseLastPage = () => {};
    const lastPageRequested = new Promise<void>((resolve) => (releaseLastPage = resolve));
    mocks.getDuplicateSearchGroups.mockImplementation(async (_searchId: string, options: { page: number }) => {
      if (options.page === 2) await lastPageRequested;
      return { items: options.page === 2 ? [group] : [], totalCount: 11, page: options.page, perPage: 10 };
    });
    const scrollTo = vi.spyOn(window, "scrollTo").mockImplementation(() => undefined);
    try {
      renderPage();

      await waitFor(() =>
        expect(mocks.getDuplicateSearchGroups).toHaveBeenCalledWith(
          "saved-search",
          expect.objectContaining({ page: 2 }),
        ),
      );
      expect(screen.getByText("Loading groups…")).toBeInTheDocument();
      expect(screen.queryByText(/No groups match/)).not.toBeInTheDocument();

      releaseLastPage();
      expect(await screen.findByText("Group 1")).toBeInTheDocument();
      expect(screen.queryByText(/No groups match/)).not.toBeInTheDocument();
      expect(window.location.search).toContain("page=2");
      expect(window.location.search).toContain("q=candidate");
    } finally {
      scrollTo.mockRestore();
    }
  });

  it("moves to the last page with groups once every group on the last page has been handled", async () => {
    window.history.replaceState({}, "", "/duplicates?search=saved-search&page=2");
    let ignored = false;
    mocks.ignoreDuplicateGroup.mockImplementation(async () => {
      ignored = true;
    });
    mocks.restoreDuplicateGroup.mockImplementation(async () => {
      ignored = false;
    });
    mocks.getDuplicateSearchGroups.mockImplementation(async (_searchId: string, options: { page: number }) => ({
      items: options.page === 1 ? [nextGroup] : ignored ? [] : [group],
      totalCount: ignored ? 10 : 11,
      page: options.page,
      perPage: 10,
    }));
    const scrollTo = vi.spyOn(window, "scrollTo").mockImplementation(() => undefined);
    try {
      renderPage();

      const card = (await screen.findByText("Group 1")).closest("article")!;
      fireEvent.click(within(card).getByRole("button", { name: /Not duplicates/ }));

      expect(await screen.findByText("Group 2")).toBeInTheDocument();
      expect(screen.queryByText("Group 1")).not.toBeInTheDocument();
      expect(window.location.search).not.toContain("page=");
      expect(scrollTo).toHaveBeenCalledTimes(1);
      expect(scrollTo).toHaveBeenCalledWith({ top: 0, behavior: "smooth" });

      // Undoing stays possible from the notice after the card has gone, and the page it refills opens again.
      fireEvent.click(screen.getByRole("button", { name: /Undo/ }));
      fireEvent.click(await screen.findByRole("button", { name: "Page 2" }));
      expect(await screen.findByText("Group 1")).toBeInTheDocument();
      expect(window.location.search).toContain("page=2");
    } finally {
      scrollTo.mockRestore();
    }
  });

  it.each([
    { outcome: "resolved", shown: "Group 2", staysOnPage: false },
    { outcome: "failed", shown: "Group 1", staysOnPage: true },
  ] as const)(
    "holds the last page while its last group is being resolved, then shows $shown once it has $outcome",
    async ({ outcome, shown, staysOnPage }) => {
      window.history.replaceState({}, "", "/duplicates?search=saved-search&page=2");
      let state: DuplicateSearchGroup["status"] = "unresolved";
      mocks.resolveDuplicateGroups.mockImplementation(async () => {
        state = "queued";
        return { queuedGroupCount: 1, jobId: "resolve-job" };
      });
      mocks.getDuplicateSearchGroups.mockImplementation(
        async (_searchId: string, options: { page: number; ids?: number[] }) => {
          if (options.ids) return { items: [{ ...group, status: state }], totalCount: 1, page: 1, perPage: 50 };
          return {
            items: options.page === 1 ? [nextGroup] : state === "unresolved" ? [group] : [],
            totalCount: state === "unresolved" ? 11 : 10,
            page: options.page,
            perPage: 10,
          };
        },
      );
      const followUps = () => mocks.getDuplicateSearchGroups.mock.calls.filter(([, options]) => options.ids).length;
      const scrollTo = vi.spyOn(window, "scrollTo").mockImplementation(() => undefined);
      try {
        renderPage();

        const card = (await screen.findByText("Group 1")).closest("article")!;
        fireEvent.click(within(card).getByRole("button", { name: /Merge & remove 1/ }));
        const dialog = await screen.findByRole("dialog");
        fireEvent.click(await within(dialog).findByRole("button", { name: /Merge & remove 1 copy/ }));

        // The emptied page has been loaded and the group is followed by id; its card holds the page.
        await waitFor(() => expect(followUps()).toBeGreaterThan(0));
        expect(screen.getByText("Group 1")).toBeInTheDocument();
        expect(window.location.search).toContain("page=2");
        // One page is left, and the pager still offers the way back to it.
        expect(screen.getByRole("button", { name: "Previous page" })).toBeEnabled();

        state = outcome;
        const seen = followUps();
        await waitFor(() => expect(followUps()).toBeGreaterThan(seen), { timeout: 4000 });
        expect(await screen.findByText(shown)).toBeInTheDocument();
        expect(window.location.search.includes("page=2")).toBe(staysOnPage);
      } finally {
        scrollTo.mockRestore();
      }
    },
    10_000,
  );

  it("shows how many groups match the filter", async () => {
    window.history.replaceState({}, "", "/duplicates?search=saved-search&q=candidate");
    mocks.getDuplicateSearchGroups.mockResolvedValue({ items: [group], totalCount: 23, page: 1, perPage: 10 });
    renderPage();

    expect(await screen.findByText("23 matching groups")).toBeInTheDocument();
  });

  it("counts videos when the search is for files on one video", async () => {
    window.history.replaceState({}, "", "/duplicates?search=saved-search&q=candidate");
    mocks.getDuplicateSearch.mockResolvedValue({ ...completedSearch, matchType: "files" });
    renderPage();

    expect(await screen.findByText("1 matching video")).toBeInTheDocument();
  });

  it.each(["", "&q=%20"])("shows no match count without a filter (%s)", async (query) => {
    window.history.replaceState({}, "", `/duplicates?search=saved-search${query}`);
    renderPage();

    await screen.findByText("Group 1");
    expect(screen.queryByText(/matching group/)).not.toBeInTheDocument();
  });

  it("reviews the files attached to one video and keeps a file by its file id", async () => {
    const base = video(5, 1920, 1080, "h264", 4_000_000);
    const upgraded: Video = {
      ...base,
      title: "Upgraded scene",
      files: [
        { ...base.files[0], id: 51, basename: "scene-1080p.mp4" },
        {
          ...base.files[0],
          id: 52,
          basename: "scene-2160p.mp4",
          width: 3840,
          height: 2160,
          bitRate: 16_000_000,
          size: 400_000_000,
        },
      ],
      primaryFileId: 51,
    };
    mocks.getDuplicateSearch.mockResolvedValue({ ...completedSearch, matchType: "files", videoCount: 2 });
    mocks.getDuplicateSearchGroups.mockResolvedValue({
      items: [{ ...group, id: 9, videos: [upgraded], keepVideoIds: [], fileIds: [51, 52], keepFileIds: [52] }],
      totalCount: 1,
      page: 1,
      perPage: 10,
    });
    window.history.replaceState({}, "", "/duplicates?search=saved-search");
    renderPage();

    const article = (await screen.findByText("Group 1")).closest("article")!;
    expect(within(article).getByText(/2 files on Upgraded scene/)).toBeInTheDocument();
    expect(within(article).getByText("Primary")).toBeInTheDocument();
    expect(within(article).getByText("Keeping this file")).toBeInTheDocument();
    expect(within(article).getByRole("button", { name: /Keep all files/ })).toBeInTheDocument();
    expect(within(article).getAllByText("scene-1080p.mp4").length).toBeGreaterThan(0);
    expect(within(article).getAllByText("scene-2160p.mp4").length).toBeGreaterThan(0);

    fireEvent.click(within(article).getByRole("button", { name: /Keep this instead/ }));
    await waitFor(() =>
      expect(mocks.updateDuplicateSearchDecision).toHaveBeenCalledWith("saved-search", 9, [51], true),
    );

    // Files on one video share their metadata, so resolving never merges even when merge is the saved choice.
    fireEvent.click(within(article).getByRole("button", { name: /Remove 1/ }));
    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).queryByText(/Merge metadata/)).not.toBeInTheDocument();
    fireEvent.click(within(dialog).getByRole("button", { name: /Remove 1 file/ }));
    await waitFor(() =>
      expect(mocks.resolveDuplicateGroups).toHaveBeenCalledWith(
        "saved-search",
        expect.objectContaining({ groupIds: [9], action: "remove" }),
      ),
    );
  });

  it("reviews a merge field by field, warns about markers that stay behind, and remembers the choice", async () => {
    window.history.replaceState({}, "", "/duplicates?search=saved-search");
    mocks.assessMerge.mockResolvedValue([{ videoId: 2, filesEquivalent: false, timelineItemCount: 2 }]);
    renderPage();

    fireEvent.click(await screen.findByRole("button", { name: /Merge & remove 1/ }));
    const dialog = await screen.findByRole("dialog", { name: "Merge videos" });
    expect(within(dialog).getByText("Keep")).toBeInTheDocument();
    expect(within(dialog).getByRole("region", { name: "Files" })).toBeInTheDocument();
    // Removal stays the default files decision; attaching is offered, without a primary-file choice.
    expect(within(dialog).getByLabelText(/Remove the merged video's 1 file/)).toBeChecked();
    expect(within(dialog).getByLabelText(/Attach 1 file to the kept video/)).not.toBeChecked();
    expect(within(dialog).queryByRole("radiogroup", { name: "Primary file after the merge" })).not.toBeInTheDocument();
    expect(await within(dialog).findByRole("alert")).toHaveTextContent(
      "2 timeline items on Candidate 2 will not be carried over",
    );
    expect(mocks.assessMerge).toHaveBeenCalledWith(1, [2], expect.anything());
    fireEvent.click(within(dialog).getByLabelText("Title from source"));
    fireEvent.click(within(dialog).getByLabelText(/Don't ask again/));
    fireEvent.click(await within(dialog).findByRole("button", { name: /Merge & remove 1 copy/ }));

    await waitFor(() =>
      expect(mocks.resolveDuplicateGroups).toHaveBeenCalledWith("saved-search", {
        groupIds: [7],
        action: "merge",
        fileHandling: "remove",
        deleteFiles: false,
        deleteGenerated: true,
        metadata: expect.objectContaining({ fields: expect.objectContaining({ title: "source" }) }),
      }),
    );
    expect(JSON.parse(window.localStorage.getItem("cove.duplicates.resolution.v2")!).confirmEachGroup).toBe(false);
  });

  it("merges a group into one video with its files attached, never deleting from disk, and remembers that", async () => {
    window.history.replaceState({}, "", "/duplicates?search=saved-search");
    // Deleting from disk was the remembered choice; attaching must not carry it along.
    window.localStorage.setItem(
      "cove.duplicates.resolution.v2",
      JSON.stringify({ action: "merge", deleteFiles: true, deleteGenerated: true, confirmEachGroup: true }),
    );
    renderPage();

    fireEvent.click(await screen.findByRole("button", { name: /Merge & remove 1/ }));
    const dialog = await screen.findByRole("dialog", { name: "Merge videos" });
    fireEvent.click(within(dialog).getByLabelText(/Attach 1 file to the kept video/));
    expect(within(dialog).queryByLabelText(/Delete the files from disk/)).not.toBeInTheDocument();
    fireEvent.click(await within(dialog).findByRole("button", { name: /Merge & attach 1 copy/ }));

    await waitFor(() =>
      expect(mocks.resolveDuplicateGroups).toHaveBeenCalledWith(
        "saved-search",
        expect.objectContaining({ groupIds: [7], action: "merge", fileHandling: "attach", deleteFiles: false }),
      ),
    );
    // Attaching is remembered, and the delete-from-disk choice it hides is forgotten rather than left armed.
    await waitFor(() =>
      expect(JSON.parse(window.localStorage.getItem("cove.duplicates.resolution.v2")!)).toMatchObject({
        fileHandling: "attach",
        deleteFiles: false,
      }),
    );
    expect(await screen.findByRole("button", { name: /Merge metadata · attach files/ })).toBeInTheDocument();
  });

  it("resolves every group by attaching when that is the remembered choice", async () => {
    window.history.replaceState({}, "", "/duplicates?search=saved-search");
    window.localStorage.setItem(
      "cove.duplicates.resolution.v2",
      JSON.stringify({
        action: "merge",
        fileHandling: "attach",
        deleteFiles: true,
        deleteGenerated: true,
        confirmEachGroup: true,
      }),
    );
    renderPage();

    expect(await screen.findByRole("button", { name: /Merge & attach 1/ })).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: /Resolve all/ }));
    const dialog = await screen.findByRole("dialog");
    expect(within(dialog).getByText(/Every file stays, attached to the kept video/)).toBeInTheDocument();
    expect(within(dialog).queryByText(/Delete the files from disk/)).not.toBeInTheDocument();
    // No "I understand files will be deleted" acknowledgement stands in the way: nothing is deleted.
    fireEvent.click(within(dialog).getByRole("button", { name: /Merge & attach/ }));

    await waitFor(() =>
      expect(mocks.resolveDuplicateGroups).toHaveBeenCalledWith("saved-search", {
        groupIds: null,
        action: "merge",
        fileHandling: "attach",
        deleteFiles: false,
        deleteGenerated: true,
      }),
    );
  });

  it("keeps the page behind the merge review from scrolling until the review closes", async () => {
    window.history.replaceState({}, "", "/duplicates?search=saved-search");
    renderPage();

    fireEvent.click(await screen.findByRole("button", { name: /Merge & remove 1/ }));
    await screen.findByRole("dialog", { name: "Merge videos" });
    expect(document.body.style.overflow).toBe("hidden");
    fireEvent.keyDown(window, { key: "Escape" });
    await waitFor(() => expect(screen.queryByRole("dialog", { name: "Merge videos" })).not.toBeInTheDocument());
    expect(document.body.style.overflow).toBe("");
  });

  it("sends a typed value with the group, and does not lose it to an Escape meant for a control", async () => {
    window.history.replaceState({}, "", "/duplicates?search=saved-search");
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: /Merge & remove 1/ }));
    const dialog = await screen.findByRole("dialog", { name: "Merge videos" });
    fireEvent.click(await within(dialog).findByRole("button", { name: "Edit Title" }));
    const input = within(dialog).getByRole("textbox", { name: "Edit Title" });
    fireEvent.change(input, { target: { value: "Typed title" } });

    fireEvent.keyDown(input, { key: "Escape" });
    const menu = within(dialog).getByText("Edit another field").closest("details")!;
    menu.open = true;
    fireEvent.keyDown(within(menu).getByText("Edit another field"), { key: "Escape" });
    expect(menu.open).toBe(false);
    expect(within(dialog).getByRole("textbox", { name: "Edit Title" })).toHaveValue("Typed title");

    fireEvent.click(within(dialog).getByRole("button", { name: /Merge & remove 1 copy/ }));
    await waitFor(() =>
      expect(mocks.resolveDuplicateGroups).toHaveBeenCalledWith(
        "saved-search",
        expect.objectContaining({ metadata: expect.objectContaining({ edits: { title: "Typed title" } }) }),
      ),
    );
  });

  it("shows a failed reviewed merge in the review and leaves the group reviewable", async () => {
    window.history.replaceState({}, "", "/duplicates?search=saved-search");
    mocks.resolveDuplicateGroups.mockRejectedValue(new Error("The video to keep no longer exists."));
    renderPage();

    fireEvent.click(await screen.findByRole("button", { name: /Merge & remove 1/ }));
    const dialog = await screen.findByRole("dialog", { name: "Merge videos" });
    fireEvent.click(await within(dialog).findByRole("button", { name: /Merge & remove 1 copy/ }));

    expect(await within(dialog).findByRole("alert")).toBeInTheDocument();
    fireEvent.keyDown(window, { key: "Escape" });
    await waitFor(() => expect(screen.queryByRole("dialog", { name: "Merge videos" })).not.toBeInTheDocument());
    expect(screen.getByRole("button", { name: /Merge & remove 1/ })).toBeEnabled();
  });

  it("leaves out of the review a copy that another group keeps", async () => {
    window.history.replaceState({}, "", "/duplicates?search=saved-search");
    mocks.getDuplicateSearchGroups.mockResolvedValue({
      items: [
        {
          ...group,
          videos: [group.videos[0], group.videos[1], video(3, 1280, 720, "h264", 2_000_000)],
          keptElsewhereVideoIds: [3],
        },
      ],
      totalCount: 1,
      page: 1,
      perPage: 10,
    });
    renderPage();

    fireEvent.click(await screen.findByRole("button", { name: /Merge & remove/ }));
    const dialog = await screen.findByRole("dialog", { name: "Merge videos" });

    expect(await within(dialog).findByRole("button", { name: /Merge & remove 1 copy/ })).toBeInTheDocument();
    expect(within(dialog).queryByText("Candidate 3")).not.toBeInTheDocument();
  });

  it("keeps the policy dialog for a plain removal", async () => {
    window.history.replaceState({}, "", "/duplicates?search=saved-search");
    window.localStorage.setItem(
      "cove.duplicates.resolution.v2",
      JSON.stringify({ action: "remove", deleteFiles: false, deleteGenerated: true, confirmEachGroup: true }),
    );
    renderPage();

    fireEvent.click(await screen.findByRole("button", { name: /Remove 1/ }));
    const dialog = await screen.findByRole("dialog", { name: "Resolve this group" });
    fireEvent.click(within(dialog).getByRole("button", { name: /Remove 1 copy/ }));

    await waitFor(() =>
      expect(mocks.resolveDuplicateGroups).toHaveBeenCalledWith("saved-search", {
        groupIds: [7],
        action: "remove",
        deleteFiles: false,
        deleteGenerated: true,
      }),
    );
  });

  it("scrolls the next group below the sticky navigation and duplicate controls after resolving", async () => {
    mocks.getDuplicateSearchGroups.mockResolvedValue({
      items: [group, nextGroup],
      totalCount: 2,
      page: 1,
      perPage: 10,
    });
    const navbar = document.createElement("nav");
    navbar.className = "cove-navbar";
    document.body.append(navbar);
    const scrollTo = vi.spyOn(window, "scrollTo").mockImplementation(() => undefined);
    const scrollY = vi.spyOn(window, "scrollY", "get").mockReturnValue(200);
    let computedStyle: ReturnType<typeof vi.spyOn> | undefined;

    try {
      window.history.replaceState({}, "", "/duplicates?search=saved-search");
      renderPage();

      const firstArticle = (await screen.findByText("Group 1")).closest("article")!;
      const nextArticle = screen.getByText("Group 2").closest("article")!;
      const controls = screen.getByPlaceholderText(/Filter by title/).parentElement!.parentElement!.parentElement!;
      expect(controls).toHaveClass("md:sticky", "md:top-12");
      nextArticle.scrollIntoView = vi.fn();
      vi.spyOn(navbar, "getBoundingClientRect").mockReturnValue({ height: 48 } as DOMRect);
      vi.spyOn(controls, "getBoundingClientRect").mockReturnValue({ height: 112 } as DOMRect);
      vi.spyOn(nextArticle, "getBoundingClientRect").mockReturnValue({ top: 500 } as DOMRect);

      fireEvent.click(within(firstArticle).getByRole("button", { name: /Merge & remove 1/ }));
      const dialog = await screen.findByRole("dialog");
      const confirm = await within(dialog).findByRole("button", { name: /Merge & remove 1 copy/ });
      const realGetComputedStyle = window.getComputedStyle;
      computedStyle = vi.spyOn(window, "getComputedStyle").mockImplementation((element, pseudoElement) => {
        const style = realGetComputedStyle(element, pseudoElement);
        if (element === controls) Object.defineProperty(style, "position", { configurable: true, value: "sticky" });
        return style;
      });
      fireEvent.click(confirm);

      await waitFor(() => expect(scrollTo).toHaveBeenCalledWith({ top: 524, behavior: "smooth" }));
      expect(nextArticle.scrollIntoView).not.toHaveBeenCalled();
    } finally {
      computedStyle?.mockRestore();
      scrollY.mockRestore();
      scrollTo.mockRestore();
      navbar.remove();
    }
  });

  it("aims the scroll again when the resolved group collapses, until the person scrolls", async () => {
    mocks.getDuplicateSearchGroups.mockResolvedValue({
      items: [group, nextGroup],
      totalCount: 2,
      page: 1,
      perPage: 10,
    });
    const scrollTo = vi.spyOn(window, "scrollTo").mockImplementation(() => undefined);
    const scrollY = vi.spyOn(window, "scrollY", "get").mockReturnValue(200);
    const layoutChanged: Array<() => void> = [];
    const disconnect = vi.fn();
    vi.stubGlobal(
      "ResizeObserver",
      class {
        constructor(callback: () => void) {
          layoutChanged.push(callback);
        }
        observe() {}
        unobserve() {}
        disconnect = disconnect;
      },
    );

    try {
      window.history.replaceState({}, "", "/duplicates?search=saved-search");
      renderPage();

      const firstArticle = (await screen.findByText("Group 1")).closest("article")!;
      const nextArticle = screen.getByText("Group 2").closest("article")!;
      const nextTop = vi.spyOn(nextArticle, "getBoundingClientRect").mockReturnValue({ top: 500 } as DOMRect);

      fireEvent.click(within(firstArticle).getByRole("button", { name: /Merge & remove 1/ }));
      const dialog = await screen.findByRole("dialog");
      fireEvent.click(await within(dialog).findByRole("button", { name: /Merge & remove 1 copy/ }));
      await waitFor(() => expect(scrollTo).toHaveBeenCalledWith({ top: 684, behavior: "smooth" }));
      await waitFor(() => expect(layoutChanged).toHaveLength(1));

      // The page has scrolled, and then the resolved card above collapses by 400px.
      scrollTo.mockClear();
      scrollY.mockReturnValue(684);
      nextTop.mockReturnValue({ top: -384 } as DOMRect);
      layoutChanged[0]();
      await waitFor(() => expect(scrollTo).toHaveBeenCalledWith({ top: 284, behavior: "smooth" }));

      // A layout change that leaves the group in place does not scroll.
      scrollTo.mockClear();
      scrollY.mockReturnValue(284);
      nextTop.mockReturnValue({ top: 16 } as DOMRect);
      layoutChanged[0]();
      await new Promise((resolve) => setTimeout(resolve, 60));
      expect(scrollTo).not.toHaveBeenCalled();

      // Once the person scrolls, the page stops correcting itself.
      fireEvent.wheel(window);
      expect(disconnect).toHaveBeenCalled();
    } finally {
      vi.unstubAllGlobals();
      scrollY.mockRestore();
      scrollTo.mockRestore();
    }
  });

  it("offsets keyboard navigation only for the navbar when the duplicate controls are not sticky", async () => {
    mocks.getDuplicateSearchGroups.mockResolvedValue({
      items: [group, nextGroup],
      totalCount: 2,
      page: 1,
      perPage: 10,
    });
    const navbar = document.createElement("nav");
    navbar.className = "cove-navbar";
    document.body.append(navbar);
    const scrollTo = vi.spyOn(window, "scrollTo").mockImplementation(() => undefined);
    const scrollY = vi.spyOn(window, "scrollY", "get").mockReturnValue(200);
    let computedStyle: ReturnType<typeof vi.spyOn> | undefined;

    try {
      window.history.replaceState({}, "", "/duplicates?search=saved-search");
      renderPage();

      const nextArticle = (await screen.findByText("Group 2")).closest("article")!;
      const controls = screen.getByPlaceholderText(/Filter by title/).parentElement!.parentElement!.parentElement!;
      vi.spyOn(navbar, "getBoundingClientRect").mockReturnValue({ height: 48 } as DOMRect);
      vi.spyOn(controls, "getBoundingClientRect").mockReturnValue({ height: 112 } as DOMRect);
      vi.spyOn(nextArticle, "getBoundingClientRect").mockReturnValue({ top: 500 } as DOMRect);
      const realGetComputedStyle = window.getComputedStyle;
      computedStyle = vi.spyOn(window, "getComputedStyle").mockImplementation((element, pseudoElement) => {
        const style = realGetComputedStyle(element, pseudoElement);
        if (element === controls) Object.defineProperty(style, "position", { configurable: true, value: "static" });
        return style;
      });
      const registrations = [...mocks.registerKeyboardActions.mock.calls]
        .reverse()
        .map(([value]) => value)
        .find((value) => value.some((entry: { id: string }) => entry.id === "duplicates.group.next"));
      const moveNext = registrations!.find((entry: { id: string }) => entry.id === "duplicates.group.next")!;

      act(() => moveNext.action({}));

      expect(scrollTo).toHaveBeenCalledWith({ top: 636, behavior: "smooth" });
      expect(nextArticle).toHaveClass("ring-1");
    } finally {
      computedStyle?.mockRestore();
      scrollY.mockRestore();
      scrollTo.mockRestore();
      navbar.remove();
    }
  });
});

describe("duplicate comparison model", () => {
  it("measures pHash distance", () => {
    expect(phashDistance("ff", "fe")).toBe(1);
    expect(phashDistance("ff", undefined)).toBeNull();
    expect(phashDistance("zz", "ff")).toBeNull();
  });

  it("marks the best value only when copies differ", () => {
    const resolution = COMPARISON_ROWS.find((row) => row.key === "resolution")!;
    const [big, small] = group.videos;
    expect(rowTones(resolution, [big, small], new Map()).tones).toEqual(["best", "worse"]);
    expect(rowTones(resolution, [big, big], new Map())).toEqual({ tones: ["same", "same"], allSame: true });
  });

  it("renders added dates in Cove's ISO date format", () => {
    const added = COMPARISON_ROWS.find((row) => row.key === "added")!;

    expect(added.render(group.videos[0], undefined)).toBe("2026-08-25");
  });
});

describe("file review groups", () => {
  it("turns each file into its own copy keyed by file id, and is safe to apply twice", () => {
    const base = video(5, 1920, 1080, "h264", 4_000_000);
    const withTwoFiles: Video = {
      ...base,
      files: [
        { ...base.files[0], id: 51 },
        { ...base.files[0], id: 52, width: 3840, height: 2160 },
      ],
      primaryFileId: 51,
    };
    const reviewed = toReviewGroup({
      ...group,
      videos: [withTwoFiles],
      keepVideoIds: [],
      fileIds: [51, 52],
      keepFileIds: [52],
    });

    expect(reviewed.videos.map(copyKey)).toEqual([51, 52]);
    expect(reviewed.videos.map((copy) => copy.id)).toEqual([5, 5]);
    expect(reviewed.videos.map((copy) => copy.files.map((file) => file.id))).toEqual([[51], [52]]);
    expect(reviewed.videos.map((copy) => copy.primaryFileId)).toEqual([51, 52]);
    expect(reviewed.keepVideoIds).toEqual([52]);
    expect(toReviewGroup(reviewed)).toBe(reviewed);
    expect(toReviewGroup(group)).toBe(group);
  });
});
