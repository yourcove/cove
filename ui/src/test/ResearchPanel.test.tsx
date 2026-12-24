import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useState } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { ResearchBin } from "../api/types";
import { ResearchPanel } from "../components/ResearchPanel";
import { RESEARCH_BINS, activeResearchBin, withResearchBin } from "../components/researchBins";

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
      { outcome: "Applied", count: 5 },
    ] satisfies ResearchBin[]);
  });
  afterEach(() => {
    cleanup();
    vi.clearAllMocks();
  });

  it("sets the page's filter from a bin, beside its other criteria, and takes it off again", async () => {
    render(wrap(<List ids={[1]} filter={{ organized: true }} />));
    const bin = await screen.findByRole("button", { name: "80–94% 4" });
    await userEvent.click(bin);
    expect(filterChanges).toHaveBeenLastCalledWith({
      organized: true,
      researchOutcomeCriterion: { value: "BelowThreshold", modifier: "EQUALS" },
      researchConfidenceCriterion: { value: 80, value2: 94, modifier: "BETWEEN" },
    });
    expect(bin).toHaveAttribute("aria-pressed", "true");
    await userEvent.click(bin);
    expect(filterChanges).toHaveBeenLastCalledWith({ organized: true });
  });

  it("says that the confidence bins hold only what waits for review", async () => {
    render(wrap(<List ids={[1]} />));
    const waiting = await screen.findByRole("group", { name: "Waiting for review" });
    const other = screen.getByRole("group", { name: "Other results" });
    expect(within(other).getByRole("button", { name: /^Applied/ })).toBeInTheDocument();
    expect(screen.queryByText(/Only matches waiting for review are shown/)).not.toBeInTheDocument();
    await userEvent.click(within(waiting).getByRole("button", { name: /^80–94%/ }));
    expect(screen.getByText(/Only matches waiting for review are shown/)).toBeInTheDocument();
    await userEvent.click(within(other).getByRole("button", { name: /^Applied/ }));
    expect(screen.queryByText(/Only matches waiting for review are shown/)).not.toBeInTheDocument();
  });

  it("reads every bin back from the filter it sets", () => {
    for (const bin of RESEARCH_BINS) expect(activeResearchBin(withResearchBin({}, bin))).toBe(bin);
    expect(activeResearchBin({})).toBeUndefined();
  });

  it("points to the surest waiting matches before another run", async () => {
    render(wrap(<List ids={[1]} />));
    await userEvent.click(await screen.findByRole("button", { name: "Review waiting matches (7)" }));
    expect(screen.getByRole("button", { name: "95% and above 3" })).toHaveAttribute("aria-pressed", "true");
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
    render(wrap(<List ids={[1]} filter={withResearchBin({}, RESEARCH_BINS[1])} />));
    await userEvent.click(await screen.findByRole("button", { name: "Review 80–94% (4)" }));
    expect(screen.getByRole("button", { name: "80–94% 4" })).toHaveAttribute("aria-pressed", "true");
  });

  it("explains an empty Link in question bin", async () => {
    render(wrap(<List ids={[]} filter={withResearchBin({}, RESEARCH_BINS[5])} />));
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
