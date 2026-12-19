import { act, cleanup, render, screen } from "@testing-library/react";
import { createElement } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import type { JobInfo } from "../api/types";
import {
  buildSetupStepList,
  recordProgressSample,
  resolveOwnerBackStep,
  SetupImportProgressCard,
} from "../pages/SetupWizardPage";

describe("optional owner password step", () => {
  it("comes after the content step in every setup path, and only while the owner has no password", () => {
    expect(buildSetupStepList("stash", true)).toEqual(["welcome", "source", "stash-config", "owner", "theme", "done"]);
    expect(buildSetupStepList("fresh", true)).toEqual([
      "welcome",
      "source",
      "paths",
      "confirm",
      "owner",
      "theme",
      "done",
    ]);
    expect(buildSetupStepList("backup", true)).toEqual([
      "welcome",
      "source",
      "backup-restore",
      "owner",
      "theme",
      "done",
    ]);
    expect(buildSetupStepList("stash", false)).toEqual(["welcome", "source", "stash-config", "theme", "done"]);
  });

  it("goes back to the content step it followed", () => {
    expect(resolveOwnerBackStep("stash")).toBe("stash-config");
    expect(resolveOwnerBackStep("fresh")).toBe("confirm");
    expect(resolveOwnerBackStep("backup")).toBe("backup-restore");
  });
});

describe("setup import progress samples", () => {
  it("records a sample only when progress has moved", () => {
    const history = recordProgressSample([], 1000, 0.1);
    expect(history).toEqual([{ time: 1000, progress: 0.1 }]);
    expect(recordProgressSample(history, 2000, 0.1)).toBe(history);
    expect(recordProgressSample(history, 3000, 0.2)).toEqual([
      { time: 1000, progress: 0.1 },
      { time: 3000, progress: 0.2 },
    ]);
  });

  it("ignores progress before the job reports any", () => {
    expect(recordProgressSample([], 1000, 0)).toEqual([]);
  });

  it("keeps only the samples from the last 30 seconds", () => {
    const history = [
      { time: 1000, progress: 0.1 },
      { time: 20000, progress: 0.2 },
    ];
    expect(recordProgressSample(history, 40000, 0.3)).toEqual([
      { time: 20000, progress: 0.2 },
      { time: 40000, progress: 0.3 },
    ]);
  });
});

describe("setup import progress card", () => {
  afterEach(() => {
    cleanup();
    vi.useRealTimers();
  });

  const startedAt = new Date(0).toISOString();
  const runningJob = (progress: number): JobInfo => ({
    id: "job-1",
    type: "stash-import",
    description: "Import from Stash",
    status: "running",
    progress,
    startedAt,
  });

  it("keeps rendering while it samples progress for a running import", () => {
    vi.useFakeTimers({ now: 0 });
    const { rerender } = render(createElement(SetupImportProgressCard, { job: runningJob(0.1) }));

    act(() => {
      vi.advanceTimersByTime(2000);
    });
    rerender(createElement(SetupImportProgressCard, { job: runningJob(0.2) }));
    act(() => {
      vi.advanceTimersByTime(1000);
    });

    expect(screen.getByText("Import from Stash")).toBeInTheDocument();
    expect(screen.getByText("~16s remaining")).toBeInTheDocument();
  });
});
