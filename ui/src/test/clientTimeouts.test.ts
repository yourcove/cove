import { afterEach, describe, expect, it, vi } from "vitest";
import { database, extensions, faces, metadata, scrapeAttempts, system, videoAlignments } from "../api/client";
import { resetServerAvailabilityForTests } from "../state/serverAvailability";

function pendingJsonResponse() {
  let resolve!: (response: Response) => void;
  let signal: AbortSignal | null | undefined;
  vi.stubGlobal(
    "fetch",
    vi.fn((_input: RequestInfo | URL, init?: RequestInit) => {
      signal = init?.signal;
      return new Promise<Response>((resolveFetch) => {
        resolve = resolveFetch;
      });
    }),
  );
  return {
    get signal() {
      return signal;
    },
    finish() {
      resolve(new Response("{}", { status: 200, headers: { "Content-Type": "application/json" } }));
    },
  };
}

describe("API client timeout policies", () => {
  it("lets ad hoc alignment finish beyond 15 seconds and preserves cancellation", async () => {
    vi.useFakeTimers();
    const fetchRequest = pendingJsonResponse();
    const controller = new AbortController();
    const request = videoAlignments.analyze(1, 2, 3, controller.signal);
    await vi.advanceTimersByTimeAsync(60_000);
    expect(fetchRequest.signal?.aborted).toBe(false);
    controller.abort();
    expect(fetchRequest.signal?.aborted).toBe(true);
    fetchRequest.finish();
    await request;
  });

  afterEach(() => {
    vi.useRealTimers();
    vi.unstubAllGlobals();
    resetServerAvailabilityForTests();
  });

  it("reads the Stats counts without the file totals, which load apart with a longer timeout", async () => {
    vi.useFakeTimers();
    const countsRequest = pendingJsonResponse();
    const counts = system.stats();
    expect(vi.mocked(fetch).mock.calls[0][0]).toBe("/api/system/stats?includeFileTotals=false");
    countsRequest.finish();
    await counts;

    const totalsRequest = pendingJsonResponse();
    const controller = new AbortController();
    const totals = system.statsFileTotals(controller.signal);
    expect(vi.mocked(fetch).mock.calls[0][0]).toBe("/api/system/stats/files");
    await vi.advanceTimersByTimeAsync(5 * 60_000);
    expect(totalsRequest.signal?.aborted).toBe(false);
    controller.abort();
    expect(totalsRequest.signal?.aborted).toBe(true);
    totalsRequest.finish();
    await totals;
  });

  it("gives synchronous scraper work more than the default timeout", async () => {
    vi.useFakeTimers();
    const fetchRequest = pendingJsonResponse();

    const request = scrapeAttempts.create({} as Parameters<typeof scrapeAttempts.create>[0]);
    await vi.advanceTimersByTimeAsync(15_000);

    expect(fetchRequest.signal?.aborted).toBe(false);
    fetchRequest.finish();
    await request;
  });

  it("allows two minutes for batch face linking to recheck suggestions and save links", async () => {
    vi.useFakeTimers();
    const fetchRequest = pendingJsonResponse();

    const request = faces.batchLink({ performerId: 1, faceIds: [2, 3], reviewCategory: "suggested" });
    await vi.advanceTimersByTimeAsync(119_999);
    expect(fetchRequest.signal?.aborted).toBe(false);

    await vi.advanceTimersByTimeAsync(1);
    expect(fetchRequest.signal?.aborted).toBe(true);
    fetchRequest.finish();
    await request;
  });

  it("does not time out database maintenance", async () => {
    vi.useFakeTimers();
    const fetchRequest = pendingJsonResponse();

    const request = database.migrate();
    await vi.advanceTimersByTimeAsync(60 * 60_000);

    expect(fetchRequest.signal?.aborted).toBe(false);
    fetchRequest.finish();
    await request;
  });

  it("does not time out extension installation", async () => {
    vi.useFakeTimers();
    const fetchRequest = pendingJsonResponse();

    const request = extensions.registryInstall("extension", "1.0.0");
    await vi.advanceTimersByTimeAsync(60 * 60_000);

    expect(fetchRequest.signal?.aborted).toBe(false);
    fetchRequest.finish();
    await request;
  });

  it.each([
    ["library roots", () => metadata.libraryFolders(undefined, false)],
    ["a library subfolder", () => metadata.libraryFolders("/media/large", true)],
  ])("gives library folder listing of %s the long timeout", async (_label, list) => {
    vi.useFakeTimers();
    const fetchRequest = pendingJsonResponse();

    const request = list();
    await vi.advanceTimersByTimeAsync(60_000);
    expect(fetchRequest.signal?.aborted).toBe(false);

    await vi.advanceTimersByTimeAsync(60_000);
    expect(fetchRequest.signal?.aborted).toBe(true);
    fetchRequest.finish();
    await request;
  });
});
