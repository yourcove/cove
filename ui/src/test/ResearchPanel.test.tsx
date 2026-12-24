import { QueryClient, QueryClientProvider, useQuery } from "@tanstack/react-query";
import { cleanup, render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { ResearchBin } from "../api/types";
import { ResearchPanel } from "../components/ResearchPanel";
import { RESEARCH_OUTCOMES, RESEARCH_RANGES, readResearchFilter, withResearchFilter } from "../components/researchBins";

const api = vi.hoisted(() => ({ jobs: vi.fn(), history: vi.fn(), load: vi.fn(), bins: vi.fn() }));
vi.mock("../api/client", () => ({ jobs: { list: api.jobs, history: api.history } }));

const filterChanges = vi.fn();
const pageChanges = vi.fn();
let client: QueryClient;

function List({ ids, totalCount = ids.length, filter = {} }: { ids: number[]; totalCount?: number; filter?: object }) {
  const [objectFilter, setObjectFilter] = useState<Record<string, unknown>>({ ...filter });
  return (
    <ResearchPanel
      noun={["video", "videos"]}
      jobType="identify"
      items={ids.map((id) => ({ id }))}
      totalCount={totalCount}
      page={1}
      pageSize={2}
      onPageChange={pageChanges}
      listKey={JSON.stringify(objectFilter)}
      ready
      objectFilter={objectFilter}
      onObjectFilterChange={(next) => {
        filterChanges(next);
        setObjectFilter(next);
      }}
      bins={{ key: [], load: api.bins }}
      results={{
        key: "match-results",
        load: api.load,
        itemId: (result: { videoId: number; runId: string }) => result.videoId,
      }}
      canStart
      renderDialog={({ onStarted, onClose }) => (
        <button
          onClick={() => {
            onStarted({ jobId: "job" });
            onClose();
          }}
        >
          Go
        </button>
      )}
    >
      {(items, results) => (
        <p>
          rows {items.map((item) => item.id).join(",")} runs {results.map((result) => result.runId).join(",")}
        </p>
      )}
    </ResearchPanel>
  );
}

const wrap = (list: React.ReactElement) => <QueryClientProvider client={client}>{list}</QueryClientProvider>;

describe("ResearchPanel", () => {
  beforeEach(() => {
    client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    api.jobs.mockResolvedValue([]);
    api.history.mockResolvedValue([]);
    api.load.mockImplementation(async (ids: number[]) => ids.map((videoId) => ({ videoId, runId: "one" })));
    api.bins.mockResolvedValue([
      { outcome: "BelowThreshold", fromPercent: 95, count: 3 },
      { outcome: "BelowThreshold", fromPercent: 80, count: 4 },
      { outcome: "WouldApply", fromPercent: 95, count: 2 },
      { outcome: "Applied", fromPercent: 80, count: 5 },
      // Applied from a scraper, which gives no confidence.
      { outcome: "Applied", count: 1 },
    ] satisfies ResearchBin[]);
  });
  afterEach(() => {
    cleanup();
    vi.clearAllMocks();
  });

  it("filters by waiting and by confidence apart from each other, beside the page's other criteria", async () => {
    render(wrap(<List ids={[1]} filter={{ organized: true }} />));
    const range = { researchConfidenceCriterion: { value: 80, value2: 94, modifier: "BETWEEN" } };
    const waiting = { researchWaitingCriterion: { value: true } };
    // Any result: 4 that wait and 5 that were applied.
    await userEvent.click(await screen.findByRole("button", { name: "80–94% 9" }));
    expect(filterChanges).toHaveBeenLastCalledWith({ organized: true, ...range });

    // The waiting filter is the page's own; a range keeps it and counts only what waits.
    cleanup();
    render(wrap(<List ids={[1]} filter={{ organized: true, ...waiting }} />));
    const bin = await screen.findByRole("button", { name: "80–94% 4" });
    await userEvent.click(bin);
    expect(filterChanges).toHaveBeenLastCalledWith({ organized: true, ...waiting, ...range });
    expect(bin).toHaveAttribute("aria-pressed", "true");

    await userEvent.click(bin);
    expect(filterChanges).toHaveBeenLastCalledWith({ organized: true, ...waiting });
    // Nothing applied still waits, so that filter goes.
    await userEvent.click(screen.getByRole("button", { name: "Applied 6" }));
    const applied = { researchOutcomeCriterion: { value: "Applied", modifier: "EQUALS" } };
    expect(filterChanges).toHaveBeenLastCalledWith({ organized: true, ...applied });
    expect(screen.getByRole("button", { name: "Review waiting matches (9)" })).toBeInTheDocument();
  });

  it("combines a confidence with a result, and counts each group within the other's choice", async () => {
    render(wrap(<List ids={[1]} />));
    const range = { researchConfidenceCriterion: { value: 80, value2: 94, modifier: "BETWEEN" } };
    const applied = { researchOutcomeCriterion: { value: "Applied", modifier: "EQUALS" } };
    await userEvent.click(await screen.findByRole("button", { name: "80–94% 9" }));
    await userEvent.click(screen.getByRole("button", { name: "Applied 5" }));
    expect(filterChanges).toHaveBeenLastCalledWith({ ...range, ...applied });
    const both = [screen.getByRole("button", { name: "80–94% 5" }), screen.getByRole("button", { name: "Applied 5" })];
    for (const button of both) expect(button).toHaveAttribute("aria-pressed", "true");
    expect(screen.getByRole("button", { name: "Below confidence 4" })).toBeInTheDocument();

    await userEvent.click(both[0]);
    expect(filterChanges).toHaveBeenLastCalledWith(applied);
    await userEvent.click(screen.getByRole("button", { name: "Review waiting matches (9)" }));
    expect(filterChanges).toHaveBeenLastCalledWith({
      researchWaitingCriterion: { value: true },
      researchConfidenceCriterion: { value: 95, value2: 100, modifier: "BETWEEN" },
    });
  });

  it("reads every choice back from the filter it sets", () => {
    for (const range of RESEARCH_RANGES)
      for (const waiting of [true, false])
        expect(readResearchFilter(withResearchFilter({}, { waiting, range }))).toEqual({ waiting, range });
    for (const outcome of RESEARCH_OUTCOMES)
      expect(readResearchFilter(withResearchFilter({}, { outcome }))).toEqual({ waiting: false, outcome });
  });

  it("points to the surest waiting matches before another run", async () => {
    render(wrap(<List ids={[1]} />));
    await userEvent.click(await screen.findByRole("button", { name: "Review waiting matches (9)" }));
    expect(screen.getByRole("button", { name: "95% and above 5" })).toHaveAttribute("aria-pressed", "true");
    expect(filterChanges).toHaveBeenLastCalledWith({
      researchWaitingCriterion: { value: true },
      researchConfidenceCriterion: { value: 95, value2: 100, modifier: "BETWEEN" },
    });
  });

  it("keeps the rows under review while the list and its results change behind them", async () => {
    const { rerender } = render(wrap(<List ids={[1, 2]} totalCount={3} />));
    expect(await screen.findByText("rows 1,2 runs one,one")).toBeInTheDocument();

    // An applied video left the filter and the next one moved up.
    rerender(wrap(<List ids={[2, 3]} totalCount={2} />));
    const next = await screen.findByRole("button", { name: "Show the next 1 video" });
    expect(screen.getByText("rows 1,2 runs one,one")).toBeInTheDocument();
    await userEvent.click(next);
    expect(await screen.findByText("rows 2,3 runs one,one")).toBeInTheDocument();

    // A run stored a newer result.
    api.load.mockImplementation(async (ids: number[]) => ids.map((videoId) => ({ videoId, runId: "two" })));
    await client.invalidateQueries({ queryKey: ["videos"] });
    await userEvent.click(await screen.findByRole("button", { name: "Show newer results" }));
    expect(await screen.findByText("rows 2,3 runs two,two")).toBeInTheDocument();
  });

  it("waits for fresh results instead of showing the ones it remembers", async () => {
    const first = render(wrap(<List ids={[1]} />));
    expect(await screen.findByText("rows 1 runs one")).toBeInTheDocument();
    first.unmount();
    // Applied on the video's own page meanwhile.
    await client.invalidateQueries({ queryKey: ["videos"] });
    api.load.mockImplementation(async (ids: number[]) => ids.map((videoId) => ({ videoId, runId: "two" })));
    render(wrap(<List ids={[1]} />));
    expect(screen.queryByText("rows 1 runs one")).not.toBeInTheDocument();
    expect(await screen.findByText("rows 1 runs two")).toBeInTheDocument();
  });

  it("counts only the chosen result in the range it offers next", async () => {
    api.bins.mockResolvedValue([
      { outcome: "WouldApply", fromPercent: 95, count: 2 },
      { outcome: "WouldApply", fromPercent: 50, count: 1 },
      { outcome: "BelowThreshold", fromPercent: 80, count: 4 },
    ] satisfies ResearchBin[]);
    const filter = withResearchFilter({}, { waiting: true, range: RESEARCH_RANGES[0], outcome: RESEARCH_OUTCOMES[0] });
    render(wrap(<List ids={[1]} filter={filter} />));
    expect(await screen.findByRole("button", { name: "Review 50–79% (1)" })).toBeInTheDocument();
  });

  it("keeps the rows under review when the results cannot be asked again", async () => {
    render(wrap(<List ids={[1]} />));
    expect(await screen.findByText("rows 1 runs one")).toBeInTheDocument();
    api.load.mockRejectedValue(new Error("offline"));
    await client.invalidateQueries({ queryKey: ["videos"] });
    expect(await screen.findByText(/may be out of date/)).toBeInTheDocument();
    expect(screen.getByText("rows 1 runs one")).toBeInTheDocument();

    api.load.mockResolvedValue([]);
    await userEvent.click(screen.getByRole("button", { name: "Try again" }));
    await waitFor(() => expect(screen.queryByText(/may be out of date/)).not.toBeInTheDocument());
    expect(screen.getByText("rows 1 runs one")).toBeInTheDocument();
  });

  it("asks again for a list that another view marked as out of date", async () => {
    const loadList = vi.fn().mockResolvedValue([1]);
    function Page({ research }: { research: boolean }) {
      useQuery({ queryKey: ["videos", "list"], queryFn: loadList, staleTime: Infinity });
      return research ? <List ids={[1]} /> : null;
    }
    const { rerender } = render(wrap(<Page research={false} />));
    await waitFor(() => expect(loadList).toHaveBeenCalledTimes(1));
    await client.invalidateQueries({ queryKey: ["videos"], refetchType: "none" });
    expect(loadList).toHaveBeenCalledTimes(1);
    rerender(wrap(<Page research />));
    await screen.findByText("rows 1 runs one");
    expect(loadList).toHaveBeenCalledTimes(2);
  });

  it("takes off a confidence set by hand, which the counts leave out", async () => {
    const byHand = { researchConfidenceCriterion: { value: 60, modifier: "GREATER_THAN" } };
    render(wrap(<List ids={[1]} filter={{ organized: true, ...byHand }} />));
    await userEvent.click(await screen.findByRole("button", { name: "Applied 6" }));
    expect(filterChanges).toHaveBeenLastCalledWith({
      organized: true,
      researchOutcomeCriterion: { value: "Applied", modifier: "EQUALS" },
    });
  });

  it("does not say that nothing matches when the list goes on elsewhere", async () => {
    render(wrap(<List ids={[]} totalCount={80} filter={withResearchFilter({}, { waiting: true })} />));
    expect(await screen.findByText("No videos are left on this page.")).toBeInTheDocument();
  });

  it("says that the rows are outdated when a run takes them out of the filter", async () => {
    const { rerender } = render(wrap(<List ids={[1]} />));
    expect(await screen.findByText("rows 1 runs one")).toBeInTheDocument();
    api.load.mockImplementation(async (ids: number[]) => ids.map((videoId) => ({ videoId, runId: "two" })));
    rerender(wrap(<List ids={[]} />));
    await client.invalidateQueries({ queryKey: ["videos"] });
    await userEvent.click(await screen.findByRole("button", { name: "Show newer results" }));
    expect(await screen.findByText("rows 1 runs two")).toBeInTheDocument();
  });

  it("offers the next bin when the last page of one is done", async () => {
    render(wrap(<List ids={[1]} filter={withResearchFilter({}, { waiting: true, range: RESEARCH_RANGES[0] })} />));
    await userEvent.click(await screen.findByRole("button", { name: "Review 80–94% (4)" }));
    expect(screen.getByRole("button", { name: "80–94% 4" })).toHaveAttribute("aria-pressed", "true");
  });

  it("explains an empty Link in question bin", async () => {
    render(wrap(<List ids={[]} filter={withResearchFilter({}, { outcome: RESEARCH_OUTCOMES[2] })} />));
    expect(await screen.findByText(/only for videos that already have a link/)).toBeInTheDocument();
    expect(api.load).not.toHaveBeenCalled();
  });

  it("reports the running job as this run, and its summary once it has ended", async () => {
    api.jobs.mockResolvedValue([
      { id: "job", type: "identify", status: "running", unitsCompleted: 12, unitsTotal: 40 },
    ]);
    render(wrap(<List ids={[1]} />));
    expect(await screen.findByText("This run: 12 of 40 videos researched.")).toBeInTheDocument();
    expect(screen.getByText(/Latest result of each video in this list, from all runs/)).toBeInTheDocument();

    api.jobs.mockResolvedValue([]);
    api.history.mockResolvedValue([
      { id: "job", type: "identify", status: "completed", summary: "3 would be applied" },
    ]);
    await userEvent.click(screen.getByRole("button", { name: "Start Research…" }));
    await userEvent.click(screen.getByRole("button", { name: "Go" }));
    await client.invalidateQueries({ queryKey: ["jobs"] });
    await waitFor(() => expect(screen.getByText("This run finished: 3 would be applied")).toBeInTheDocument());
  });
});
