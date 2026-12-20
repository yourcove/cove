import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen } from "@testing-library/react";
import { describe, expect, it, vi } from "vitest";
import type { Stats } from "../api/types";
import { StatsPage } from "../pages/StatsPage";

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
  videoFileSize: 0,
  imageFileSize: 0,
  audioFileSize: 0,
  textFileSize: 0,
  totalFileSize: 0,
  videoDuration: 640 * day + 3 * hour + 43,
  audioDuration: 2 * hour + 20 * 60 + 3,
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

vi.mock("../api/client", () => ({
  system: { stats: vi.fn(async () => stats) },
}));

describe("StatsPage", () => {
  it("shows durations in days, hours and minutes like the media list totals", async () => {
    render(
      <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
        <StatsPage />
      </QueryClientProvider>,
    );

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
});
