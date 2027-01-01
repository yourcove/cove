import { json } from "./helpers";
import type { useTestResources } from "./helpers";

export const SEARCH = "3f2b8c1e-7a54-4d0b-9c66-5e1f0a2d4b83";
export const ROOT = "/api/videos/duplicate-searches";

export interface RecordedRequest { method: string; path: string; query: Record<string, string>; body?: unknown }

export function file(id: number, path: string, extra: Record<string, unknown> = {}): Record<string, unknown> {
  return { id, path, basename: path.split("/").at(-1), format: "mp4", width: 1920, height: 1080, duration: 1450, videoCodec: "h264", audioCodec: "aac", frameRate: 25, bitRate: 8_100_000, size: 1_610_612_736, fingerprints: [], ...extra };
}

export function video(id: number, title: string | null, files: unknown[], primaryFileId?: number): Record<string, unknown> {
  return { id, title, files, primaryFileId, performers: [], tags: [], imagePath: `/api/images/video/${id}?token=secret-token` };
}

export const harbor = file(9101, "/media/videos/sorted/harbor-walk.mp4");
export const harborSmall = file(9102, "/media/videos/incoming/harbor-walk-720.mp4", { width: 1280, height: 720, bitRate: 3_200_000, size: 608_174_080 });
export const videoGroup = {
  id: 12, position: 0, status: "unresolved", videos: [video(101, "Harbor Walk", [harbor], 9101), video(102, null, [harborSmall], 9102)],
  keepVideoIds: [101], decisionSource: "auto", decisionRule: "resolution", error: null, reclaimableBytes: 608_174_080, fileIds: [], keepFileIds: [], keptElsewhereVideoIds: [],
};
export const fileGroup = {
  id: 13, position: 1, status: "unresolved",
  videos: [video(57, "Garden", [
    file(9001, "/media/videos/sorted/garden-4k.mkv", { width: 3840, height: 2160, videoCodec: "hevc" }),
    file(9002, "/media/videos/sorted/garden.mp4", { size: 476_053_504 }),
    file(9003, "/media/videos/sorted/garden-new.mp4"),
  ], 9002)],
  keepVideoIds: [], decisionSource: "manual", decisionRule: null, error: null, reclaimableBytes: 476_053_504, fileIds: [9001, 9002], keepFileIds: [9001], keptElsewhereVideoIds: [],
};
export const search = {
  id: SEARCH, jobId: "job-1", matchType: "fingerprint", distance: 4, durationDiff: 5, includePaths: [], excludePaths: [], minimumDuration: 0,
  keeperRules: [{ type: "codec", values: ["av1", "hevc"] }, { type: "resolution", values: null }], status: "completed", error: null,
  candidateCount: 40, groupCount: 2, videoCount: 4, counts: { unresolved: 2, queued: 0, resolved: 0, ignored: 0, failed: 0 }, reclaimableBytes: 608_174_080,
  removableVideoCount: 1, createdAt: "2026-07-01T10:00:00Z", completedAt: "2026-07-01T10:01:00Z", expiresAt: "2026-07-08T10:00:00Z",
};

/** A Cove stand-in: `routes` maps "METHOD path" to an answer; paths are relative to the searches endpoint. */
export async function fakeCove(resources: ReturnType<typeof useTestResources>, routes: Record<string, (request: RecordedRequest) => Response>): Promise<{ env: NodeJS.ProcessEnv; requests: RecordedRequest[] }> {
  const requests: RecordedRequest[] = [];
  const { url } = resources.startServer(async request => {
    const { pathname, searchParams } = new URL(request.url);
    const text = await request.text();
    const recorded = { method: request.method, path: pathname.replace(ROOT, ""), query: Object.fromEntries(searchParams), ...(text ? { body: JSON.parse(text) } : {}) };
    requests.push(recorded);
    const route = routes[`${recorded.method} ${recorded.path}`];
    if (route) return route(recorded);
    // A test that lists groups needs a completed search behind them.
    if (recorded.method === "GET" && recorded.path === `/${SEARCH}` && routes[`GET /${SEARCH}/groups`]) return json(search);
    return json({ title: "Not Found", status: 404 }, 404);
  });
  return { env: await resources.cliEnvironment({ server: url, token: "test-token" }), requests };
}

export const noContent = (): Response => new Response(null, { status: 204 });
export const errorOf = (stderr: string): { code: string; message: string; details?: Record<string, unknown> } => JSON.parse(stderr).error;
