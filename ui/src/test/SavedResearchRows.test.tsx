import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { Video, VideoMatchResult, VideoMatchResultCandidate } from "../api/types";
import { loadFieldsToBringIn, saveFieldsToBringIn } from "../components/fieldsToBringIn";
import { VideoTagger } from "../components/VideoTagger";

const FIRST = "https://first.example/graphql";
const SECOND = "https://second.example/graphql";

const api = vi.hoisted(() => ({
  findByIds: vi.fn(),
  importRecord: vi.fn(),
  research: vi.fn(),
  rejectMatch: vi.fn(),
  restoreRejectedMatch: vi.fn(),
}));

vi.mock("../api/client", () => ({
  entityImages: { videoCoverUrl: () => "/cover.jpg" },
  system: { listScrapers: async () => [] },
  studios: {},
  tags: {},
  scrapeAttempts: { resolveRelations: async () => ({ tags: [], performers: [], studios: [] }) },
  videos: {
    get: async (id: number) => video(id),
    previewUrl: () => "/preview.mp4",
    compareCover: async () => ({ verdict: "different" }),
    screenshotUrl: () => "/cover.jpg",
    findMetadataServerByIds: api.findByIds,
    importFromMetadataServer: api.importRecord,
    research: api.research,
    rejectMatch: api.rejectMatch,
    restoreRejectedMatch: api.restoreRejectedMatch,
  },
}));

vi.mock("../state/AppConfigContext", () => ({
  useOptionalAppConfig: () => undefined,
  useAppConfig: () => ({
    config: {
      scraping: {
        metadataServers: [
          { name: "First", endpoint: "https://first.example/graphql" },
          { name: "Second", endpoint: "https://second.example/graphql" },
        ],
      },
      ui: {},
    },
  }),
}));

/** What the videos have on them already. */
let onVideo: Partial<Video> = {};
const video = (id: number) =>
  ({
    id,
    title: `Video ${id}`,
    files: [],
    urls: [],
    tags: [],
    performers: [],
    remoteIds: [],
    ...onVideo,
  }) as unknown as Video;

const candidate = (
  endpoint: string,
  id: string,
  confidence: number,
  more: Partial<VideoMatchResultCandidate> = {},
): VideoMatchResultCandidate => ({
  endpoint,
  id,
  sourceName: endpoint === FIRST ? "First" : "Second",
  title: `Record ${id}`,
  confidence,
  signals: [],
  ...more,
});

const record = (endpoint: string, remoteId: string, confidence: number) => ({
  endpoint,
  remoteId,
  serverName: endpoint === FIRST ? "First" : "Second",
  confidence,
});

const result = (videoId: number, more: Partial<VideoMatchResult> = {}): VideoMatchResult => ({
  videoId,
  runId: "run",
  evaluatedAt: "2026-01-02T03:04:05Z",
  outcome: "BelowThreshold",
  threshold: 0.99,
  candidates: [candidate(FIRST, `a${videoId}`, 0.97)],
  records: [record(FIRST, `a${videoId}`, 0.97)],
  ...more,
});

/** The server's full record, titled as the stored result has it. */
const serverRecord = (endpoint: string, id: string, title = `Record ${id}`) => ({
  endpoint,
  serverName: "First",
  id,
  title,
  performerNames: [],
  tagNames: [],
  urls: [],
  fingerprintAlgorithms: [],
  matchCount: 0,
  fingerprints: [],
  performerCandidates: [],
  tagCandidates: [],
});

function renderRows(results: VideoMatchResult[]) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <VideoTagger videos={results.map((entry) => video(entry.videoId))} savedResults={results} />
    </QueryClientProvider>,
  );
}

const setThreshold = (value: number) =>
  fireEvent.change(screen.getByLabelText("Minimum confidence for Apply all (percent)"), {
    target: { value: String(value) },
  });

describe("Tagger rows from stored Research results", () => {
  beforeEach(() => {
    localStorage.clear();
    vi.stubGlobal(
      "IntersectionObserver",
      class {
        observe() {}
        disconnect() {}
        unobserve() {}
      },
    );
    api.findByIds.mockImplementation(async ({ endpoint, ids }: { endpoint: string; ids: string[] }) =>
      ids.map((id) => serverRecord(endpoint, id)),
    );
    api.importRecord.mockResolvedValue({});
    api.rejectMatch.mockResolvedValue(undefined);
    api.restoreRejectedMatch.mockResolvedValue(undefined);
  });
  afterEach(() => {
    cleanup();
    onVideo = {};
    vi.clearAllMocks();
    vi.unstubAllGlobals();
  });

  it("shows the stored match at once, fills in its record by id and never searches", async () => {
    renderRows([result(1)]);
    expect(screen.getByText("Record a1")).toBeInTheDocument();
    expect(screen.getByText(/by a run that applied at 99%/)).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Search all" })).not.toBeInTheDocument();
    await userEvent.click(await screen.findByRole("button", { name: /^Apply( \d+ changes?)?$/ }));
    await waitFor(() => expect(api.importRecord).toHaveBeenCalledTimes(1));
    expect(api.findByIds).toHaveBeenCalledWith({ endpoint: FIRST, ids: ["a1"] });
    expect(api.importRecord.mock.calls[0]).toEqual([
      1,
      expect.objectContaining({
        endpoint: FIRST,
        videoId: "a1",
        reviewed: { runId: "run", records: [expect.objectContaining({ remoteId: "a1", title: "Record a1" })] },
      }),
    ]);
    expect(api.research).not.toHaveBeenCalled();
  });

  it("applies all from the stored records and leaves out what needs a person", async () => {
    renderRows([
      result(1),
      result(2, { outcome: "LinkQuestioned", records: undefined }),
      result(3, { candidates: [candidate(FIRST, "a3", 0.97, { linked: true })] }),
      // Older results: clear with one plausible match, unclear with two.
      result(4, { records: undefined, candidates: [candidate(FIRST, "a4", 0.97), candidate(SECOND, "b4", 0.001)] }),
      result(5, { records: undefined, candidates: [candidate(FIRST, "a5", 0.97), candidate(SECOND, "b5", 0.96)] }),
      result(6, { outcome: "Applied", appliedSource: FIRST, appliedRemoteId: "a6" }),
    ]);
    expect(screen.getByText("Already linked")).toBeInTheDocument();
    expect(screen.getByText(/does not say which match a run would use/)).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "Apply 2 on this page" }));
    expect(await screen.findByText(/Saved 2 videos and removed them/)).toBeInTheDocument();
    expect(api.importRecord.mock.calls.map(([id]) => id).sort()).toEqual([1, 4]);
    // Saved rows leave; the ones that need a person, and the one a run had applied, stay.
    expect(screen.queryByText("Record a1")).not.toBeInTheDocument();
    expect(screen.queryByText("Record a4")).not.toBeInTheDocument();
    for (const id of ["a2", "a3", "a5", "a6"]) expect(screen.getAllByText(`Record ${id}`)).not.toHaveLength(0);
    expect(screen.getByRole("button", { name: "Apply 0 on this page" })).toBeDisabled();
  });

  it("removes a row once it is saved and brings the next one into view", async () => {
    const scrolled: Element[] = [];
    // jsdom has no scrollIntoView.
    Element.prototype.scrollIntoView = function (this: Element) {
      scrolled.push(this);
    };
    // The reviewed row starts above the screen, as when its Apply button is in view.
    const rect = vi
      .spyOn(Element.prototype, "getBoundingClientRect")
      .mockReturnValue({ top: -400, bottom: 300 } as DOMRect);
    renderRows([result(1), result(2)]);
    const list = screen.getByRole("region", { name: "Videos" });
    const apply = await screen.findAllByRole("button", { name: /^Apply( \d+ changes?)?$/ });
    scrolled.length = 0;
    await userEvent.click(apply[0]);
    expect(await screen.findByText(/Saved 1 video and removed it/)).toBeInTheDocument();
    expect(screen.queryByText("Record a1")).not.toBeInTheDocument();
    expect(scrolled).toEqual([list.firstElementChild]);
    expect(list).toHaveTextContent("Record a2");
    expect(list).toHaveFocus();

    await userEvent.click(screen.getByRole("button", { name: /^Apply( \d+ changes?)?$/ }));
    expect(await screen.findByText(/Saved 2 videos .* No rows are left here/)).toBeInTheDocument();
    rect.mockRestore();
    delete (Element.prototype as Partial<Element>).scrollIntoView;
  });

  it("does not let another match take the place of one ruled out while Apply all is running", async () => {
    const answers: (() => void)[] = [];
    api.importRecord.mockImplementation(() => new Promise((resolve) => answers.push(() => resolve({}))));
    let rejected = () => {};
    api.rejectMatch.mockImplementation(() => new Promise<void>((resolve) => (rejected = resolve)));
    renderRows([
      ...[1, 2, 3, 4, 5].map((id) => result(id)),
      result(7, { candidates: [candidate(FIRST, "a7", 0.97), candidate(SECOND, "b7", 0.12)] }),
    ]);
    await waitFor(() => expect(screen.getAllByRole("button", { name: /^Apply( \d+ changes?)?$/ })).toHaveLength(6), {
      timeout: 5000,
    });
    // Ruled out just before the click, and answered while the others are applied.
    await userEvent.click(screen.getAllByRole("button", { name: "Not a match" })[5]);
    await userEvent.click(screen.getByRole("button", { name: "Apply 5 on this page" }));
    await waitFor(() => expect(answers).toHaveLength(5));
    for (const button of screen.getAllByRole("button", { name: "Not a match" })) expect(button).toBeDisabled();
    await act(async () => rejected());
    // The row shows the next candidate by now, but Apply all was not asked to apply that one.
    expect((await screen.findAllByText("Record b7")).length).toBeGreaterThan(0);
    await act(async () => answers.forEach((answer) => answer()));
    await waitFor(() => expect(screen.getByRole("button", { name: "Apply 0 on this page" })).toBeDisabled());
    expect(api.importRecord.mock.calls.map(([id]) => id)).not.toContain(7);
  });

  it("sends nothing for a row that is gone when its record arrives", async () => {
    const answers: (() => void)[] = [];
    api.findByIds.mockImplementation(
      ({ endpoint, ids }: { endpoint: string; ids: string[] }) =>
        new Promise((resolve) => answers.push(() => resolve(ids.map((id) => serverRecord(endpoint, id))))),
    );
    renderRows([result(1)]);
    await userEvent.click(screen.getByRole("button", { name: "Apply 1 on this page" }));
    await waitFor(() => expect(answers).not.toHaveLength(0));
    cleanup();
    await act(async () => answers.forEach((answer) => answer()));
    expect(api.importRecord).not.toHaveBeenCalled();
  });

  it("says which fingerprints matched from the run's evidence, not from the record", async () => {
    const signal = (key: string, weight: number) => ({ key, label: key, weight });
    api.findByIds.mockImplementation(async ({ endpoint, ids }: { endpoint: string; ids: string[] }) =>
      ids.map((id) => ({
        ...serverRecord(endpoint, id),
        fingerprints: [{ algorithm: "phash", hash: "0", duration: 60, submissions: 1 }],
      })),
    );
    renderRows([
      result(1, {
        candidates: [
          candidate(FIRST, "a1", 0.97, { signals: [signal("phash", 0), signal("fingerprint-duration", 0.9)] }),
        ],
      }),
      result(2, { candidates: [candidate(FIRST, "a2", 0.97, { signals: [signal("title", 1)] })] }),
    ]);
    expect(await screen.findByText("No fingerprint matches")).toBeInTheDocument();
    expect(screen.getByText("Fingerprint matches a file about as long as yours")).toBeInTheDocument();
  });

  it("does not put an unlikely match in the place of one ruled out, and offers a search", async () => {
    renderRows([result(1, { candidates: [candidate(FIRST, "a1", 0.97), candidate(SECOND, "b1", 0.002)] })]);
    expect(screen.getByText("97% · needed 99%")).toBeInTheDocument();
    expect(screen.queryByRole("textbox")).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Not a match" }));
    expect(await screen.findByText("Only unlikely matches left")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Undo" })).toBeInTheDocument();
    expect(screen.queryByText("Record b1")).not.toBeInTheDocument();
    expect(screen.getByRole("textbox")).toBeInTheDocument();
  });

  it("opens the search of a row whose matches are still there", async () => {
    renderRows([result(1)]);
    await userEvent.click(screen.getByRole("button", { name: "Search again" }));
    expect(screen.getByRole("textbox")).toBeInTheDocument();
    expect(screen.getByText("97% · needed 99%")).toBeInTheDocument();
    expect(api.research).not.toHaveBeenCalled();
  });

  it("rules out every match at once and takes that back", async () => {
    renderRows([
      result(1, {
        candidates: [
          candidate(FIRST, "a1", 0.8),
          candidate(SECOND, "b1", 0.2),
          candidate(SECOND, "c1", 0.3, { rejected: true }),
        ],
      }),
    ]);
    await userEvent.click(screen.getByRole("button", { name: "None of these (2)" }));
    expect(await screen.findByText("All suggestions rejected")).toBeInTheDocument();
    expect(api.rejectMatch.mock.calls).toEqual([
      [1, FIRST, "a1"],
      [1, SECOND, "b1"],
    ]);
    await userEvent.click(screen.getByRole("button", { name: "Undo all" }));
    // The one ruled out on its own stays ruled out.
    expect(await screen.findByRole("button", { name: "None of these (2)" })).toBeInTheDocument();
    expect(api.restoreRejectedMatch).toHaveBeenCalledTimes(2);
  });

  it("keeps the matches the server took when a later one fails", async () => {
    renderRows([result(1, { candidates: [candidate(FIRST, "a1", 0.8), candidate(SECOND, "b1", 0.2)] })]);
    api.rejectMatch.mockResolvedValueOnce(undefined).mockRejectedValueOnce(new Error("offline"));
    await userEvent.click(screen.getByRole("button", { name: "None of these (2)" }));
    expect(await screen.findByText("offline")).toBeInTheDocument();
    expect(await screen.findByText("20% · needed 99%")).toBeInTheDocument();
    expect(screen.queryByText("All suggestions rejected")).not.toBeInTheDocument();

    // Finishing it lets Undo all take back both, the one that was saved the first time included.
    await userEvent.click(screen.getByRole("button", { name: "Undo all" }));
    await waitFor(() => expect(api.restoreRejectedMatch).toHaveBeenCalledTimes(1));
    api.rejectMatch.mockResolvedValueOnce(undefined).mockRejectedValueOnce(new Error("offline"));
    await userEvent.click(await screen.findByRole("button", { name: "None of these (2)" }));
    await userEvent.click((await screen.findAllByRole("button", { name: "Not a match" }))[0]);
    expect(await screen.findByText("All suggestions rejected")).toBeInTheDocument();
    api.restoreRejectedMatch.mockClear();
    api.restoreRejectedMatch.mockResolvedValueOnce(undefined).mockRejectedValueOnce(new Error("offline"));
    await userEvent.click(screen.getByRole("button", { name: "Undo all" }));
    await screen.findByText("offline");
    await userEvent.click(screen.getByRole("button", { name: "Undo all" }));
    expect(await screen.findByRole("button", { name: "None of these (2)" })).toBeInTheDocument();
    expect(api.restoreRejectedMatch).toHaveBeenCalledTimes(3);
  });

  it("leaves a row out of a bulk apply while its matches are being ruled out", async () => {
    let answer = () => {};
    api.rejectMatch.mockImplementation(() => new Promise<void>((resolve) => (answer = resolve)));
    renderRows([result(1, { candidates: [candidate(FIRST, "a1", 0.97), candidate(SECOND, "b1", 0.2)] })]);
    await userEvent.click(screen.getByRole("button", { name: "None of these (2)" }));
    expect(screen.getByRole("button", { name: "Apply 0 on this page" })).toBeDisabled();
    await act(async () => answer());
    await act(async () => answer());
    expect(await screen.findByText("All suggestions rejected")).toBeInTheDocument();
  });

  it("stays out of a bulk apply until the last of two separate rejections is saved", async () => {
    const answers: (() => void)[] = [];
    api.rejectMatch.mockImplementation(() => new Promise<void>((resolve) => answers.push(resolve)));
    renderRows([
      result(1, {
        candidates: [candidate(FIRST, "a1", 0.97), candidate(SECOND, "b1", 0.2)],
      }),
    ]);
    await userEvent.click(screen.getByRole("button", { name: /1 other match/ }));
    const [chosen, other] = screen.getAllByRole("button", { name: "Not a match" });
    await userEvent.click(other);
    await userEvent.click(chosen);
    await act(async () => answers[0]());
    expect(screen.getByRole("button", { name: "Apply 0 on this page" })).toBeDisabled();
    await act(async () => answers[1]());
    expect(await screen.findByText("All suggestions rejected")).toBeInTheDocument();
  });

  it.each(["BelowThreshold", "LinkQuestioned"])(
    "has nothing left to review with only its own match: %s",
    async (outcome) => {
      renderRows([
        result(1, {
          outcome,
          records: [],
          candidates: [
            candidate(SECOND, "b1", 0.97),
            candidate(FIRST, "a1", 0.9, { linked: true }),
            candidate(SECOND, "c1", 0.002),
          ],
        }),
      ]);
      await userEvent.click(screen.getByRole("button", { name: "Not a match" }));
      expect(await screen.findByText("Nothing left to review")).toBeInTheDocument();
      expect(screen.queryByText(/never compared with each other|Research doubts a link/)).not.toBeInTheDocument();
    },
  );

  it("does not put an unlikely record of the same scene in the place of one ruled out, even at 0%", async () => {
    renderRows([
      result(1, {
        candidates: [candidate(FIRST, "a1", 0.97), candidate(SECOND, "b1", 0.002)],
        records: [record(FIRST, "a1", 0.97), record(SECOND, "b1", 0.002)],
      }),
    ]);
    setThreshold(0);
    await userEvent.click(screen.getByRole("button", { name: "Not a match" }));
    expect(await screen.findByText("Only unlikely matches left")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Undo" })).toBeInTheDocument();
  });

  it("leaves a match that a run held back to the person, also when it is the only one", async () => {
    renderRows([result(1, { records: [] })]);
    expect(screen.getByText(/differ from what is on the video/)).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Apply 0 on this page" })).toBeDisabled();
    expect(await screen.findByRole("button", { name: /^Apply( \d+ changes?)?$/ })).toBeEnabled();
  });

  it("says why rows are left out of a bulk apply", async () => {
    renderRows([
      result(1),
      result(2, { candidates: [candidate(FIRST, "a2", 0.6)] }),
      result(3, { candidates: [candidate(FIRST, "a3", 0.97, { linked: true })] }),
      result(4, { outcome: "LinkQuestioned", records: undefined }),
    ]);
    expect(
      screen.getByText("Left out: 1 under 95% sure, 1 to decide one by one, 1 already linked"),
    ).toBeInTheDocument();
    await waitFor(() => expect(screen.queryByText("Loading details…")).not.toBeInTheDocument());
  });

  it("leaves a folded unlikely match out of Apply all until it has been opened", async () => {
    renderRows([
      result(1, { candidates: [candidate(FIRST, "a1", 0.002)], records: [record(FIRST, "a1", 0.002)] }),
      result(2),
    ]);
    setThreshold(0);
    expect(screen.getByRole("button", { name: "Apply 1 on this page" })).toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: /1 unlikely match hidden/ }));
    expect(screen.getByRole("button", { name: "Apply 2 on this page" })).toBeInTheDocument();
  });

  it("searches the metadata servers whatever the Tagger last used, and keeps what the search found", async () => {
    localStorage.setItem("cove-tagger-config", JSON.stringify({ selectedEndpoint: "scraper:site" }));
    let answer = () => {};
    api.findByIds.mockImplementation(
      ({ endpoint, ids }: { endpoint: string; ids: string[] }) =>
        new Promise((resolve) => (answer = () => resolve(ids.map((id) => serverRecord(endpoint, id))))),
    );
    api.research.mockResolvedValue({
      candidates: [{ ...serverRecord(FIRST, "a1"), confidence: 0.5, signals: [] }],
      sourceErrors: [],
    });
    renderRows([result(1, { outcome: "LinkQuestioned", records: undefined })]);
    await waitFor(() => expect(api.findByIds).toHaveBeenCalled());
    await userEvent.click(screen.getByRole("button", { name: "Search" }));
    expect(await screen.findByText(/50% sure/)).toBeInTheDocument();
    expect(api.research).toHaveBeenCalledTimes(1);
    // The stored match's record, asked for before the search, has nothing to say about the new result.
    await act(async () => answer());
    expect(screen.getByText(/50% sure/)).toBeInTheDocument();
  });

  it("folds a match that was already applied into one line and opens it on request", async () => {
    renderRows([
      result(1, {
        outcome: "Applied",
        appliedSource: SECOND,
        appliedRemoteId: "b1",
        candidates: [
          candidate(FIRST, "a1", 0.97),
          candidate(SECOND, "b1", 0.6, { signals: [{ key: "title", label: "Same title", weight: 2 }] }),
        ],
      }),
      result(2, { outcome: "Applied", appliedSource: "scraper:site", candidates: [], records: undefined }),
    ]);
    // The confidence is the applied record's, not the best match's.
    expect(screen.getByText("Record b1")).toBeInTheDocument();
    expect(screen.getByText(/60% sure/)).toBeInTheDocument();
    expect(screen.getByText(/from a scraper/)).toBeInTheDocument();
    expect(screen.queryByText("No matches found.")).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Not a match" })).not.toBeInTheDocument();
    expect(api.findByIds).not.toHaveBeenCalled();

    await userEvent.click(screen.getByRole("button", { name: "Show match" }));
    const details = within(screen.getByRole("region", { name: "Applied match" }));
    expect(details.getByText("Same title")).toBeInTheDocument();
    expect(details.getByText("Record a1")).toBeInTheDocument();
    expect(details.getByText("2026-01-02 03:04:05 UTC")).toBeInTheDocument();
    // Only the applied record is asked for, and nothing offers to change what is on the video.
    expect(await details.findByText("The record has no more details.")).toBeInTheDocument();
    expect(api.findByIds.mock.calls).toEqual([[{ endpoint: SECOND, ids: ["b1"] }]]);
    expect(screen.queryByRole("button", { name: "Not a match" })).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /^Apply( \d+ changes?)?$/ })).not.toBeInTheDocument();
    await userEvent.click(screen.getByRole("button", { name: "Hide match" }));
    expect(screen.queryByRole("region", { name: "Applied match" })).not.toBeInTheDocument();
  });

  it("says that a match is from an earlier run, and that the latest run had trouble", async () => {
    renderRows([
      result(1, {
        error: "Second: no answer",
        candidates: [candidate(FIRST, "a1", 0.97, { foundAt: "2025-12-01T10:00:00Z" })],
      }),
    ]);
    expect(screen.getByText(/The latest run had a problem. Second: no answer/)).toBeInTheDocument();
    expect(screen.getByText("Found earlier, on 2025-12-01")).toBeInTheDocument();
    // The record has arrived too, so nothing changes after the test.
    expect(await screen.findByRole("button", { name: /^Apply( \d+ changes?)?$/ })).toBeInTheDocument();
  });

  it("lets the record of an applied match be asked for again", async () => {
    api.findByIds.mockRejectedValueOnce(new Error("offline"));
    renderRows([result(1, { outcome: "Applied", appliedSource: FIRST, appliedRemoteId: "a1" })]);
    await userEvent.click(screen.getByRole("button", { name: "Show match" }));
    await userEvent.click(await screen.findByRole("button", { name: "Try again" }));
    expect(await screen.findByText("The record has no more details.")).toBeInTheDocument();
  });

  it("keeps a row that was saved with a warning, so the warning can be read", async () => {
    api.importRecord.mockResolvedValue({ importWarnings: ["The cover could not be saved."] });
    renderRows([result(1)]);
    await userEvent.click(await screen.findByRole("button", { name: /^Apply( \d+ changes?)?$/ }));
    expect(await screen.findByText(/Saved with warnings: The cover could not be saved/)).toBeInTheDocument();
    expect(screen.getByText("Record a1")).toBeInTheDocument();
  });

  it("shows the record a lower threshold would apply before it is applied", async () => {
    renderRows([
      result(1, {
        candidates: [candidate(SECOND, "b1", 0.97), candidate(FIRST, "a1", 0.85)],
        // The first server is preferred, but it is only sure enough at 85% or lower.
        records: [record(FIRST, "a1", 0.85), record(SECOND, "b1", 0.97)],
      }),
    ]);
    await userEvent.click(screen.getByRole("button", { name: "1 other match" }));
    expect(screen.getByRole("button", { name: "Use Record a1" })).toBeInTheDocument();
    setThreshold(80);
    expect(screen.getByRole("button", { name: "Use Record b1" })).toBeInTheDocument();
    expect(screen.getByText("Also on Second")).toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "Apply 1 on this page" }));
    await waitFor(() => expect(api.importRecord).toHaveBeenCalledTimes(1));
    expect(api.importRecord.mock.calls[0][1]).toMatchObject({
      endpoint: FIRST,
      videoId: "a1",
      sameSceneOn: [{ endpoint: SECOND, remoteId: "b1" }],
      reviewed: { records: [{ remoteId: "a1" }, { remoteId: "b1" }] },
    });
  });

  it("fills in every row that can be reviewed, a few at a time, and only the match it shows", async () => {
    const answers: (() => void)[] = [];
    api.findByIds.mockImplementation(
      ({ endpoint, ids }: { endpoint: string; ids: string[] }) =>
        new Promise((resolve) => answers.push(() => resolve(ids.map((id) => serverRecord(endpoint, id))))),
    );
    renderRows([
      result(1, { candidates: [candidate(FIRST, "a1", 0.97), candidate(SECOND, "b1", 0.5)] }),
      result(2),
      result(3, { outcome: "Applied", appliedSource: FIRST, appliedRemoteId: "a3" }),
      result(4),
      result(5),
    ]);
    const asked = () => api.findByIds.mock.calls.map(([request]) => request.ids[0]);
    await waitFor(() => expect(asked()).toEqual(["a1", "a2", "a4"]));
    answers[0]();
    await waitFor(() => expect(asked()).toEqual(["a1", "a2", "a4", "a5"]));
    answers.slice(1).forEach((answer) => answer());
    await waitFor(() => expect(screen.getAllByRole("button", { name: /^Apply( \d+ changes?)?$/ })).toHaveLength(4));
    expect(screen.queryByRole("button", { name: /details/ })).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: "1 other match" }));
    await waitFor(() => expect(asked()).toContain("b1"));
    await userEvent.click(screen.getByRole("button", { name: "Use Record b1" }));
    expect(api.research).not.toHaveBeenCalled();
  });

  it("opens the other matches and the unlikely ones with one click each, with their records", async () => {
    api.findByIds.mockImplementation(async ({ endpoint, ids }: { endpoint: string; ids: string[] }) =>
      ids.map((id) => ({ ...serverRecord(endpoint, id), details: `About ${id}`, performerNames: [`Person ${id}`] })),
    );
    renderRows([
      result(1, {
        candidates: [
          candidate(FIRST, "a1", 0.97),
          candidate(FIRST, "c1", 0.4),
          candidate(SECOND, "b1", 0.001),
          candidate(SECOND, "d1", 0.002),
        ],
      }),
      // Nothing likely: the row folds even its best match away, so nothing is fetched for it.
      result(2, { candidates: [candidate(FIRST, "a2", 0.002), candidate(FIRST, "c2", 0.001)], records: undefined }),
    ]);
    const asked = () => api.findByIds.mock.calls.map(([request]) => request.ids[0]);
    await screen.findByRole("button", { name: "Adjust…" });
    expect(asked()).toEqual(["a1"]);

    await userEvent.click(screen.getByRole("button", { name: "1 other match" }));
    expect(await screen.findByText("About c1")).toBeInTheDocument();
    expect(screen.getByText("Person c1")).toBeInTheDocument();
    expect(asked()).toEqual(["a1", "c1"]);

    const [first, second] = screen.getAllByRole("button", { name: /2 unlikely matches hidden/ });
    await userEvent.click(first);
    expect(await screen.findByText("About b1")).toBeInTheDocument();
    expect(await screen.findByText("About d1")).toBeInTheDocument();
    await userEvent.click(second);
    // Its best match opens as the review and the other one below it.
    expect(await screen.findByText("About c2")).toBeInTheDocument();
    expect(screen.getAllByRole("button", { name: "Adjust…" })).toHaveLength(2);
    expect(asked().sort()).toEqual(["a1", "a2", "b1", "c1", "c2", "d1"]);

    // Choosing one makes it the review; the match it replaces stays open for comparison.
    await userEvent.click(screen.getAllByRole("button", { name: "Review this match instead" })[0]);
    expect(await screen.findByRole("button", { name: "Use Record a1" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Use Record c1" })).not.toBeInTheDocument();
    expect(api.research).not.toHaveBeenCalled();
    expect(api.importRecord).not.toHaveBeenCalled();
  });

  it("stops asking a server that keeps failing, and loads the rest on request", async () => {
    api.findByIds.mockRejectedValue(new Error("Unavailable"));
    renderRows([1, 2, 3, 4, 5, 6, 7, 8, 9].map((id) => result(id)));
    const loadAll = await screen.findByRole("button", { name: "Load all details" });
    expect(api.findByIds.mock.calls.length).toBeLessThan(9);

    api.findByIds.mockImplementation(async ({ endpoint, ids }: { endpoint: string; ids: string[] }) =>
      ids.map((id) => serverRecord(endpoint, id)),
    );
    await userEvent.click(loadAll);
    await waitFor(() => expect(screen.getAllByRole("button", { name: /^Apply( \d+ changes?)?$/ })).toHaveLength(9));
    expect(screen.queryByRole("button", { name: /details/ })).not.toBeInTheDocument();
  });

  it("does not apply a changed or missing record in bulk, and never takes another candidate", async () => {
    let answer = () => {};
    const answered = new Promise<void>((resolve) => (answer = resolve));
    api.findByIds.mockImplementation(async ({ endpoint, ids }: { endpoint: string; ids: string[] }) => {
      await answered;
      return ids[0] === "a1" ? [serverRecord(endpoint, "a1", "Renamed")] : [serverRecord(endpoint, "another")];
    });
    renderRows([result(1), result(2)]);
    // Clicked while the rows are still filling in, so nobody has seen that the records differ.
    await userEvent.click(screen.getByRole("button", { name: "Apply 2 on this page" }));
    answer();

    expect(await screen.findByText(/Applied 0, failed 2/)).toBeInTheDocument();
    expect(screen.getByText(/the title was "Record a1" and is now "Renamed"/)).toBeInTheDocument();
    expect(screen.getAllByText(/no longer has this record/).length).toBeGreaterThan(0);
    expect(api.importRecord).not.toHaveBeenCalled();
    // Each record was asked for once, and Apply all now leaves the changed row out.
    expect(api.findByIds.mock.calls.filter(([request]) => request.ids[0] === "a1")).toHaveLength(1);
    expect(screen.getByRole("button", { name: "Apply 1 on this page" })).toBeInTheDocument();
    // The changed one can still be applied by the person who has now seen it, as it is now.
    await userEvent.click(await screen.findByRole("button", { name: /^Apply( \d+ changes?)?$/ }));
    await waitFor(() => expect(api.importRecord).toHaveBeenCalledTimes(1));
    expect(api.importRecord.mock.calls[0][1].reviewed.records[0].title).toBe("Renamed");
  });

  it("says that no saved candidate remains once all are ruled out, and offers a search", async () => {
    renderRows([result(1)]);
    expect(screen.queryByPlaceholderText("Search query...")).not.toBeVisible();
    await userEvent.click(screen.getByRole("button", { name: "Not a match" }));
    expect(await screen.findByText(/No saved candidates remain/)).toBeInTheDocument();
    expect(screen.queryByText("No matches found.")).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Apply 0 on this page" })).toBeDisabled();
    expect(screen.getByPlaceholderText("Search query...")).toBeVisible();
  });

  it("sends a questioned link to a new search instead of applying over it", async () => {
    renderRows([result(1, { outcome: "LinkQuestioned", records: undefined })]);
    const rows = within(screen.getByRole("region", { name: "Videos" }));
    expect(rows.getByText(/Research doubts a link/)).toBeInTheDocument();
    expect(await rows.findByRole("button", { name: "Adjust…" })).toBeInTheDocument();
    expect(rows.queryByRole("button", { name: /^Apply/ })).not.toBeInTheDocument();
    expect(rows.getByRole("button", { name: "Search" })).toBeInTheDocument();
  });

  const linkedRecord = record(FIRST, "linked", 0.1);
  const questioned = (more: Partial<VideoMatchResultCandidate> = {}, others: VideoMatchResultCandidate[] = []) =>
    result(1, {
      outcome: "LinkQuestioned",
      records: undefined,
      candidates: [
        candidate(SECOND, "found", 0.97, more),
        candidate(FIRST, "linked", 0.004, { linked: true }),
        ...others,
      ],
    });

  it("applies the match that replaces a questioned link without a new search, but never in bulk", async () => {
    renderRows([questioned({ replacesLinks: [linkedRecord] })]);
    const rows = within(screen.getByRole("region", { name: "Videos" }));
    expect(rows.getByText(/Apply this match to replace the link, or keep the link/)).toBeInTheDocument();
    expect(rows.getByPlaceholderText("Search query...")).not.toBeVisible();
    expect(rows.getByRole("button", { name: "Search again" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Apply 0 on this page" })).toBeDisabled();

    await userEvent.click(await rows.findByRole("button", { name: /^Apply( \d+ changes?)?$/ }));
    await waitFor(() => expect(api.importRecord).toHaveBeenCalledTimes(1));
    expect(api.importRecord.mock.calls[0][1]).toMatchObject({
      endpoint: SECOND,
      videoId: "found",
      replacesLinks: [linkedRecord],
    });
    expect(api.research).not.toHaveBeenCalled();
  });

  it("links the found scene on every server where it replaces the questioned link", async () => {
    const replacing = { replacesLinks: [linkedRecord] };
    renderRows([
      questioned(replacing, [
        candidate(FIRST, "found-too", 0.96, replacing),
        candidate("https://third.example/graphql", "over-another-link", 0.96),
        candidate("https://fourth.example/graphql", "earlier-run", 0.96, {
          ...replacing,
          foundAt: "2025-12-01T10:00:00Z",
        }),
      ]),
    ]);
    await userEvent.click(await screen.findByRole("button", { name: /^Apply( \d+ changes?)?$/ }));
    await waitFor(() => expect(api.importRecord).toHaveBeenCalledTimes(1));
    expect(api.importRecord.mock.calls[0][1]).toMatchObject({
      endpoint: SECOND,
      videoId: "found",
      replacesLinks: [linkedRecord],
      sameSceneOn: [record(FIRST, "found-too", 0.96)],
      reviewed: { records: [{ remoteId: "found" }, { remoteId: "found-too" }] },
    });
  });

  it("still asks about the link when a match that was ruled out before the page loaded is taken back", async () => {
    renderRows([{ ...questioned({ replacesLinks: [linkedRecord], rejected: true }), outcome: "NoCandidates" }]);
    expect(screen.getByText("Nothing left to review")).toBeInTheDocument();
    expect(screen.queryByText(/Research doubts a link/)).not.toBeInTheDocument();

    await userEvent.click(screen.getByRole("button", { name: /1 other match/ }));
    await userEvent.click(await screen.findByRole("button", { name: "Undo" }));
    expect(await screen.findByText(/Apply this match to replace the link, or keep the link/)).toBeInTheDocument();
    expect(screen.getByText("Link in question")).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Keep the link" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Apply 0 on this page" })).toBeDisabled();

    await userEvent.click(await screen.findByRole("button", { name: /^Apply( \d+ changes?)?$/ }));
    await waitFor(() => expect(api.importRecord).toHaveBeenCalledTimes(1));
    expect(api.importRecord.mock.calls[0][1]).toMatchObject({ videoId: "found", replacesLinks: [linkedRecord] });
  });

  it("requires a search after undoing Keep the link on a reloaded legacy result", async () => {
    renderRows([{ ...questioned({ rejected: true }), outcome: "NoCandidates", runOutcome: "LinkQuestioned" }]);

    await userEvent.click(screen.getByRole("button", { name: /1 other match/ }));
    await userEvent.click(await screen.findByRole("button", { name: "Undo" }));

    expect(await screen.findByRole("button", { name: "Adjust…" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /^Apply( \d+ changes?)?$/ })).not.toBeInTheDocument();
    expect(screen.getByPlaceholderText("Search query...")).toBeVisible();
    expect(screen.getByRole("button", { name: "Keep the link" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Apply 0 on this page" })).toBeDisabled();
  });

  it("does not apply another match of a questioned video, which replaces no link", async () => {
    renderRows([questioned({ replacesLinks: [linkedRecord] }, [candidate(SECOND, "third", 0.3)])]);
    await userEvent.click(screen.getByRole("button", { name: /1 other match/ }));
    await userEvent.click(await screen.findByRole("button", { name: "Use Record third" }));
    expect(screen.getByText(/Search again to compare both scenes/)).toBeInTheDocument();
    expect(await screen.findByRole("button", { name: "Adjust…" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: /^Apply( \d+ changes?)?$/ })).not.toBeInTheDocument();
    expect(screen.getByPlaceholderText("Search query...")).toBeVisible();
  });

  it.each([
    ["a result that names the replaced link", { replacesLinks: [linkedRecord] }],
    ["an older result", {}],
  ])("keeps the link by ruling out every other match, and takes that back: %s", async (_, more) => {
    renderRows([questioned(more, [candidate(SECOND, "third", 0.3), candidate(SECOND, "unlikely", 0.002)])]);
    expect(screen.queryByRole("button", { name: /None of these/ })).not.toBeInTheDocument();
    const keep = screen.getByRole("button", { name: "Keep the link" });
    expect(keep).toHaveAttribute(
      "title",
      "The video keeps its link. All 3 other matches are marked as not this video, the hidden unlikely ones included.",
    );
    await userEvent.click(keep);
    expect(await screen.findByText("Nothing left to review")).toBeInTheDocument();
    const others = [
      [1, SECOND, "found"],
      [1, SECOND, "third"],
      [1, SECOND, "unlikely"],
    ];
    expect(api.rejectMatch.mock.calls).toEqual(others);
    expect(screen.queryByRole("button", { name: "Keep the link" })).not.toBeInTheDocument();
    expect(screen.queryByPlaceholderText("Search query...")).not.toBeVisible();

    await userEvent.click(screen.getByRole("button", { name: "Undo all" }));
    expect(await screen.findByRole("button", { name: "Keep the link" })).toBeInTheDocument();
    expect(api.restoreRejectedMatch.mock.calls).toEqual(others);
  });

  describe("a match that is another scene than the one on the video", () => {
    beforeEach(() => {
      onVideo = {
        title: "Typed title",
        handEditedFields: ["title"],
        imagePath: "/old-cover.jpg",
        urls: ["https://old.example/1"],
        tags: [{ id: 1, name: "Old tag" }] as Video["tags"],
        performers: [{ id: 1, name: "Old Performer" }] as Video["performers"],
      };
      const known = (localId: number, name: string) => ({ remoteId: name, name, existsLocally: true, localId });
      api.findByIds.mockImplementation(async ({ endpoint, ids }: { endpoint: string; ids: string[] }) =>
        ids.map((id) => ({
          ...serverRecord(endpoint, id),
          imageUrl: "https://second.example/cover.jpg",
          urls: ["https://new.example/2"],
          performerNames: ["New Performer"],
          performerCandidates: [known(2, "New Performer")],
          tagNames: ["New tag"],
          tagCandidates: [known(2, "New tag")],
        })),
      );
    });

    const applied = async () => {
      await userEvent.click(await screen.findByRole("button", { name: /^Apply( \d+ changes?)?$/ }));
      await waitFor(() => expect(api.importRecord).toHaveBeenCalledTimes(1));
      return api.importRecord.mock.calls[0][1];
    };

    it("replaces the cover, performers and URLs, adds tags and keeps a typed title", async () => {
      renderRows([questioned({ replacesLinks: [linkedRecord] })]);
      expect(screen.getByText(/Old tags stay unless you adjust them/)).toBeInTheDocument();
      expect(await applied()).toMatchObject({
        overwriteExplicitCover: true,
        fieldStrategies: { title: "ignore", performers: "overwrite", urls: "overwrite", tags: "merge" },
      });
    });

    it("no longer shows the match as the replacement once the link is kept", async () => {
      renderRows([questioned({ replacesLinks: [linkedRecord] })]);
      expect(await screen.findByRole("radio", { name: "Use First" })).toBeChecked();
      expect(screen.getAllByText(/1 removed/)).toHaveLength(2);

      await userEvent.click(screen.getByRole("button", { name: "Keep the link" }));
      expect(await screen.findByText("Nothing left to review")).toBeInTheDocument();
      expect(screen.getByRole("radio", { name: "Keep current" })).toBeChecked();
      expect(screen.queryByText(/removed/)).not.toBeInTheDocument();
    });

    it("replaces a list again once its tick is set again", async () => {
      renderRows([questioned({ replacesLinks: [linkedRecord] })]);
      const performers = await screen.findByRole("checkbox", { name: "Bring in Performers", checked: true });
      await userEvent.click(performers);
      expect(performers).not.toBeChecked();
      await userEvent.click(performers);
      await userEvent.click(screen.getByRole("checkbox", { name: "Bring in URLs", checked: true }));
      expect(await applied()).toMatchObject({ fieldStrategies: { performers: "overwrite", urls: "ignore" } });
    });

    it("leaves out what the settings leave out", async () => {
      saveFieldsToBringIn({ ...loadFieldsToBringIn(), image: false, performers: false });
      renderRows([questioned({ replacesLinks: [linkedRecord] })]);
      expect(await applied()).toMatchObject({
        overwriteExplicitCover: false,
        fieldStrategies: { performers: "ignore", urls: "overwrite" },
      });
    });

    it("adds to the lists and keeps the cover when no link is in question", async () => {
      renderRows([result(1)]);
      expect(await applied()).toMatchObject({
        overwriteExplicitCover: false,
        fieldStrategies: { performers: "merge", urls: "merge", tags: "merge" },
      });
    });
  });
});
