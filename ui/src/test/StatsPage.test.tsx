import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, within } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import type { Stats, StatsFileTotals } from "../api/types";
import { StatsPage } from "../pages/StatsPage";
import { createAppQueryClient } from "../queryClient";

const day = 86_400;
const hour = 3_600;

const stats: Stats = {
  videoCount: 0,
  imageCount: 0,
  galleryCount: 0,
  performerCount: 0,
  studioCount: 0,
  tagCount: 0,
  groupCount: 0,
  audioCount: 0,
  textCount: 0,
  segmentCount: 0,
  faceCount: 0,
  faceAppearanceCount: 0,
  embeddingCount: 0,
  detectionCount: 0,
  tagApplicationCount: 0,
  aiRunCount: 0,
  totalPlayDuration: 3 * day + 4 * hour + 5 * 60,
  videoPlayCount: 0,
  audioPlayCount: 0,
  textReadCount: 0,
  imageViewCount: 0,
  segmentViewCount: 0,
  videoCompleteCount: 0,
  audioCompleteCount: 0,
  textCompleteCount: 0,
  imageCompleteCount: 0,
  segmentCompleteCount: 0,
  videoConsumedSeconds: 2 * day + 7 * hour + 30 * 60,
  audioConsumedSeconds: 45 * 60 + 12,
  textConsumedSeconds: 9,
  imageConsumedSeconds: 0,
  segmentConsumedSeconds: 26 * hour,
  totalLikes: 0,
  totalDerivedLikes: 0,
  totalFavorites: 0,
};

const fileTotals: StatsFileTotals = {
  videoFileSize: 0,
  imageFileSize: 0,
  audioFileSize: 0,
  textFileSize: 0,
  totalFileSize: 0,
  videoDuration: 640 * day + 3 * hour + 43,
  audioDuration: 2 * hour + 20 * 60 + 3,
};

const statsResponse = vi.hoisted(() => ({ current: undefined as Stats | undefined }));
const fileTotalsResponse = vi.hoisted(() => ({
  current: undefined as (() => Promise<StatsFileTotals>) | undefined,
}));

vi.mock("../api/client", () => ({
  system: {
    stats: vi.fn(async () => statsResponse.current),
    statsFileTotals: vi.fn(() => fileTotalsResponse.current!()),
  },
}));

function renderStats(
  response: Stats,
  files: () => Promise<StatsFileTotals> = async () => fileTotals,
  client = new QueryClient({ defaultOptions: { queries: { retry: false } } }),
) {
  statsResponse.current = response;
  fileTotalsResponse.current = files;
  return render(
    <QueryClientProvider client={client}>
      <StatsPage />
    </QueryClientProvider>,
  );
}

// Numbers are formatted in the runtime's locale, as on the page, so the expected text is built the same
// way. Testing Library collapses whitespace in the page's text, including no-break spaces.
function text(value: string) {
  return value.replace(/\s+/g, " ");
}

function exact(value: number) {
  return text(value.toLocaleString());
}

function estimate(value: number) {
  return text(
    `≈${new Intl.NumberFormat(undefined, { notation: "compact", maximumSignificantDigits: 3 }).format(value)}`,
  );
}

function card(label: string) {
  return screen.getByText(label).closest(".rounded-lg") as HTMLElement;
}

describe("StatsPage", () => {
  it("shows durations in days, hours and minutes like the media list totals", async () => {
    renderStats(stats);

    expect(await screen.findByText("640d 3h 0m")).toBeTruthy();
    expect(screen.getByText("2h 20m")).toBeTruthy();
    expect(screen.getByText("3d 4h 5m")).toBeTruthy();
    expect(screen.getByText("2d 7h 30m")).toBeTruthy();
    expect(screen.getByText("45m 12s")).toBeTruthy();
    expect(screen.getByText("9s")).toBeTruthy();
    expect(screen.getByText("1d 2h 0m")).toBeTruthy();
    expect(screen.getByText("0s")).toBeTruthy();
    expect(screen.queryByText(/^\d+:\d{2}(:\d{2})?$/)).toBeNull();
  });

  it("shows every count exactly when none is an estimate", async () => {
    renderStats({ ...stats, segmentCount: 1_234_567, videoCount: 10, estimatedCounts: [] });

    expect(await screen.findByText(exact(1_234_567))).toBeTruthy();
    expect(screen.getByText(`${exact(1_234_577)} total entities`)).toBeTruthy();
    expect(screen.queryByText("Estimated")).toBeNull();
    expect(screen.queryByText(/≈/)).toBeNull();
  });

  it("rounds and marks only the counts the API reports as estimates", async () => {
    renderStats({
      ...stats,
      videoCount: 34_881,
      segmentCount: 54_115_532,
      tagApplicationCount: 1_473_896,
      detectionCount: 355_752,
      estimatedCounts: ["segmentCount", "tagApplicationCount"],
    });

    expect(await screen.findByText(estimate(54_115_532))).toBeTruthy();
    expect(screen.getByText(estimate(1_473_896))).toBeTruthy();
    expect(screen.getByText(exact(355_752))).toBeTruthy();
    expect(screen.getByText(exact(34_881))).toBeTruthy();
    expect(screen.getAllByText("Estimated")).toHaveLength(2);

    const segments = card("Segments");
    expect(within(segments).getByText("Estimated")).toBeTruthy();
    expect(segments.getAttribute("title")).toMatch(/estimate/i);
    expect(within(card("Detections")).queryByText("Estimated")).toBeNull();

    // Segments are part of the total, so it is an estimate too.
    const total = screen.getByText(`${estimate(34_881 + 54_115_532)} total entities`);
    expect(total.getAttribute("title")).toMatch(/estimate/i);
  });

  it("marks the total as an estimate when an entity count is one", async () => {
    renderStats({
      ...stats,
      videoCount: 2_512_345,
      imageCount: 8_765_432,
      tagCount: 20,
      estimatedCounts: ["videoCount", "imageCount"],
    });

    expect(await screen.findByText(estimate(2_512_345))).toBeTruthy();
    expect(within(card("Images")).getByText("Estimated")).toBeTruthy();
    expect(within(card("Tags")).queryByText("Estimated")).toBeNull();
    expect(screen.getByText(`${estimate(2_512_345 + 8_765_432 + 20)} total entities`)).toBeTruthy();
  });
});

describe("StatsPage file totals", () => {
  it("shows the counts while the file totals are still being added up", async () => {
    let resolve: (totals: StatsFileTotals) => void = () => {};
    renderStats({ ...stats, videoCount: 34_881 }, () => new Promise((done) => (resolve = done)));

    expect(await screen.findByText(exact(34_881))).toBeTruthy();
    expect(screen.getByText("Adding up file sizes and durations...")).toBeTruthy();
    expect(screen.queryByText("Total File Size")).toBeNull();

    resolve({ ...fileTotals, totalFileSize: 2048 });
    expect(await screen.findByText("Total File Size")).toBeTruthy();
    expect(screen.queryByText("Adding up file sizes and durations...")).toBeNull();
  });

  it("keeps the rest of the page when the file totals fail", async () => {
    renderStats({ ...stats, videoCount: 34_881 }, async () => {
      throw new Error("API request timed out after 315000 ms.");
    });

    expect(await screen.findByText("Failed to load file totals: API request timed out after 315000 ms.")).toBeTruthy();
    expect(screen.getByText(exact(34_881))).toBeTruthy();
    expect(screen.getByText("Video Plays")).toBeTruthy();
  });
});

describe("StatsPage file totals retries", () => {
  it("does not scan every file again after the file totals fail", async () => {
    const files = vi.fn(async (): Promise<StatsFileTotals> => {
      throw new Error("API Error 504: query timeout");
    });
    // The app's query client retries a failed query once; the file totals opt out of that.
    renderStats(stats, files, createAppQueryClient());

    expect(await screen.findByText(/Failed to load file totals/)).toBeTruthy();
    await new Promise((resolve) => setTimeout(resolve, 1_500));
    expect(files).toHaveBeenCalledTimes(1);
  });
});
