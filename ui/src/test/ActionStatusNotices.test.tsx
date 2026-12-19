import { act, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import { authStore } from "../auth/authStore";
import { ActionStatusNotices } from "../components/ActionStatusNotices";
import { reportBatchDownload } from "../utils/reportBatchDownload";

afterEach(() => {
  authStore.clear();
  vi.useRealTimers();
});

it("keeps a partial download summary after the success notice expires, until dismissed", () => {
  vi.useFakeTimers();
  render(<ActionStatusNotices />);

  act(() => {
    reportBatchDownload("video", {
      queuedCount: 1,
      issues: [{ kind: "failed", label: "Second item", reason: "Missing source URL" }],
    });
    reportBatchDownload("image", { queuedCount: 2, issues: [] });
  });

  expect(screen.getAllByRole("status")).toHaveLength(2);
  expect(screen.getByText("Queued 2 images.", { exact: false })).toBeVisible();

  act(() => vi.advanceTimersByTime(10_000));

  expect(screen.getByRole("status")).toHaveTextContent("Failed 1 video.");
  expect(screen.getByRole("status")).toHaveTextContent("Second item: Missing source URL");
  fireEvent.click(screen.getByRole("button", { name: "Dismiss action status" }));
  expect(screen.queryByRole("status")).toBeNull();
});

it("clears retained summaries on sign-out", () => {
  authStore.setUser({ id: "local-user", username: "test", permissions: [] });
  render(<ActionStatusNotices />);

  act(() => reportBatchDownload("image", { queuedCount: 0, issues: [] }));
  expect(screen.getByRole("status")).toHaveTextContent("No image downloads queued.");

  act(() => authStore.clear());
  expect(screen.queryByRole("status")).toBeNull();
});
