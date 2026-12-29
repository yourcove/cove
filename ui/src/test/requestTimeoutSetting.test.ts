import { afterEach, beforeEach, expect, it, vi } from "vitest";
import { database, faces, segmentSpans, system } from "../api/client";
import { extensionFetch } from "../extensions/extension-api";
import { resetServerAvailabilityForTests } from "../state/serverAvailability";

let status: { requestTimeoutSeconds?: number };

beforeEach(() => {
  vi.useFakeTimers();
  vi.stubGlobal(
    "fetch",
    vi.fn((input: RequestInfo | URL, init?: RequestInit) =>
      String(input) === "/api/system/status"
        ? Promise.resolve(new Response(JSON.stringify(status), { status: 200 }))
        : new Promise<Response>((_resolve, reject) => {
            init?.signal?.addEventListener("abort", () => reject(init.signal?.reason));
          }),
    ),
  );
});

afterEach(() => {
  resetServerAvailabilityForTests();
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

/** How many seconds pass before the request times out, or null when it is still waiting after two hours. */
async function secondsUntilTimeout(send: () => Promise<unknown>): Promise<number | null> {
  const startedAt = Date.now();
  let endedAt: number | null = null;
  send().catch((error: unknown) => {
    if (error instanceof DOMException && error.name === "TimeoutError") endedAt = Date.now();
  });
  await vi.advanceTimersByTimeAsync(2 * 60 * 60_000);
  return endedAt === null ? null : (endedAt - startedAt) / 1000;
}

const normalRequest = () => system.getConfig();
const slowRequest = () => segmentSpans.search({});
const faceReviewRequest = () => faces.review(1, { category: "ready" }, { signal: new AbortController().signal });

it.each([
  { setting: undefined, normal: 15, slow: 120 },
  { setting: 15, normal: 15, slow: 120 },
  { setting: 60, normal: 60, slow: 120 },
  { setting: 600, normal: 600, slow: 600 },
  { setting: 0, normal: null, slow: null },
])("waits for requests as the setting $setting says", async ({ setting, normal, slow }) => {
  status = { requestTimeoutSeconds: setting };
  await system.status();

  expect(await secondsUntilTimeout(normalRequest)).toBe(normal);
  expect(await secondsUntilTimeout(slowRequest)).toBe(slow);
  expect(await secondsUntilTimeout(faceReviewRequest)).toBe(slow);
});

it("stops a performer face review when its caller cancels it", async () => {
  const controller = new AbortController();
  const review = faces.review(1, { category: "ready" }, { signal: controller.signal });
  controller.abort(new Error("Left the review"));
  await expect(review).rejects.toThrow("Left the review");
});

it("applies a lowered setting to the requests after it", async () => {
  status = { requestTimeoutSeconds: 0 };
  await system.status();
  status = { requestTimeoutSeconds: 15 };
  await system.status();

  expect(await secondsUntilTimeout(normalRequest)).toBe(15);
});

it("leaves the limits that extensions choose and requests without a limit alone", async () => {
  status = { requestTimeoutSeconds: 60 };
  await system.status();

  expect(await secondsUntilTimeout(() => extensionFetch("/api/plugins/example", { timeoutMs: 5_000 }))).toBe(5);
  expect(await secondsUntilTimeout(() => extensionFetch("/api/plugins/example"))).toBeNull();
  expect(await secondsUntilTimeout(() => database.migrate())).toBeNull();
});
