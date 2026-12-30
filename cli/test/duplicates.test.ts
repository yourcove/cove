import { describe, expect, test } from "bun:test";
import { DUPLICATE_MATCH_TYPES, KEEPER_RULES, parseKeeperRules } from "../src/duplicates";
import { json, page, runCli, useTestResources } from "./helpers";

const resources = useTestResources();
const SEARCH = "3f2b8c1e-7a54-4d0b-9c66-5e1f0a2d4b83";
const ROOT = "/api/videos/duplicate-searches";

interface RecordedRequest { method: string; path: string; query: Record<string, string>; body?: unknown }

function file(id: number, path: string, extra: Record<string, unknown> = {}): Record<string, unknown> {
  return { id, path, basename: path.split("/").at(-1), format: "mp4", width: 1920, height: 1080, duration: 1450, videoCodec: "h264", audioCodec: "aac", frameRate: 25, bitRate: 8_100_000, size: 1_610_612_736, fingerprints: [], ...extra };
}

function video(id: number, title: string | null, files: unknown[], primaryFileId?: number): Record<string, unknown> {
  return { id, title, files, primaryFileId, performers: [], tags: [], imagePath: `/api/images/video/${id}?token=secret-token` };
}

const harbor = file(9101, "/media/videos/sorted/harbor-walk.mp4");
const harborSmall = file(9102, "/media/videos/incoming/harbor-walk-720.mp4", { width: 1280, height: 720, bitRate: 3_200_000, size: 608_174_080 });
const videoGroup = {
  id: 12, position: 0, status: "unresolved", videos: [video(101, "Harbor Walk", [harbor], 9101), video(102, null, [harborSmall], 9102)],
  keepVideoIds: [101], decisionSource: "auto", decisionRule: "resolution", error: null, reclaimableBytes: 608_174_080, fileIds: [], keepFileIds: [], keptElsewhereVideoIds: [],
};
const fileGroup = {
  id: 13, position: 1, status: "unresolved",
  videos: [video(57, "Garden", [
    file(9001, "/media/videos/sorted/garden-4k.mkv", { width: 3840, height: 2160, videoCodec: "hevc" }),
    file(9002, "/media/videos/sorted/garden.mp4", { size: 476_053_504 }),
    file(9003, "/media/videos/sorted/garden-new.mp4"),
  ], 9002)],
  keepVideoIds: [], decisionSource: "manual", decisionRule: null, error: null, reclaimableBytes: 476_053_504, fileIds: [9001, 9002], keepFileIds: [9001], keptElsewhereVideoIds: [],
};
const search = {
  id: SEARCH, jobId: "job-1", matchType: "fingerprint", distance: 4, durationDiff: 5, includePaths: [], excludePaths: [], minimumDuration: 0,
  keeperRules: [{ type: "codec", values: ["av1", "hevc"] }, { type: "resolution", values: null }], status: "completed", error: null,
  candidateCount: 40, groupCount: 2, videoCount: 4, counts: { unresolved: 2, queued: 0, resolved: 0, ignored: 0, failed: 0 }, reclaimableBytes: 608_174_080,
  removableVideoCount: 1, createdAt: "2026-07-01T10:00:00Z", completedAt: "2026-07-01T10:01:00Z", expiresAt: "2026-07-08T10:00:00Z",
};

/** A Cove stand-in: `routes` maps "METHOD path" to an answer; paths are relative to the searches endpoint. */
async function fakeCove(routes: Record<string, (request: RecordedRequest) => Response>): Promise<{ env: NodeJS.ProcessEnv; requests: RecordedRequest[] }> {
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

const noContent = (): Response => new Response(null, { status: 204 });
const errorOf = (stderr: string): { code: string; message: string; details?: Record<string, unknown> } => JSON.parse(stderr).error;

describe("keeper rules", () => {
  test("keep the order given, split codecs, and join consecutive path rules", () => {
    expect(parseKeeperRules(["path:/sorted/", "path:Archive, old", "Resolution", "codec: av1, hevc", "size-smallest"])).toEqual([
      { type: "path", values: ["/sorted/", "Archive, old"] },
      { type: "resolution" },
      { type: "codec", values: ["av1", "hevc"] },
      { type: "size-smallest" },
    ]);
    // Only the first colon separates the rule from its value.
    expect(parseKeeperRules(["path:D:\\Videos"])).toEqual([{ type: "path", values: ["D:\\Videos"] }]);
  });

  test("an unknown rule is rejected with every valid rule", () => {
    for (const rule of ["quality", "toString", ""]) {
      let message = "";
      try { parseKeeperRules([rule]); } catch (error) { message = (error as Error).message; }
      expect(message).toContain("Unknown keeper rule");
      for (const valid of Object.keys(KEEPER_RULES)) expect(message).toContain(valid);
      expect(message).toContain("path:<path-text>");
    }
  });

  test("rules Cove would silently drop or shorten are rejected", () => {
    const cases: Array<[string[], string]> = [
      [["codec"], "needs a value"], [["path:"], "needs a value"], [["codec:av1,,hevc"], "empty entry"],
      [["resolution:1080"], "does not take a value"], [["bitrate", "resolution", "bitrate"], "only be used once"],
      [["path:/a", "resolution", "path:/b"], "one after another"],
      [Array.from({ length: 17 }, (_, index) => index % 2 ? "resolution" : "bitrate"), "at most 16 keeper rules"],
      [Array.from({ length: 33 }, (_, index) => `path:/folder-${index}`), "at most 32 values"],
      [[`codec:${Array.from({ length: 33 }, (_, index) => `c${index}`).join(",")}`], "at most 32 values"],
    ];
    for (const [rules, message] of cases) expect(() => parseKeeperRules(rules)).toThrow(message);
    expect(parseKeeperRules(Array.from({ length: 32 }, (_, index) => `path:/folder-${index}`))[0]!.values).toHaveLength(32);
  });
});

describe("duplicates search", () => {
  const started = { searchId: SEARCH, jobId: "job-1", candidateCount: 0 };

  test("sends every option and keeps the rule order", async () => {
    const { env, requests } = await fakeCove({ "POST ": () => json(started, 202) });
    const result = await runCli(["duplicates", "search", "--match-type", "phash", "--distance", "0", "--duration-diff", "2.5", "--include", "/media/videos/a", "--include", "/media/videos/b",
      "--exclude", "/media/videos/a/old", "--min-duration", "60", "--keeper-rule", "size-smallest", "--keeper-rule", "path:/sorted/", "--keeper-rule", "bitrate", "--json"], { env });
    expect(result.stderr).toBe("");
    expect(requests).toEqual([{ method: "POST", path: "", query: {}, body: {
      matchType: "phash", distance: 0, durationDiff: 2.5, includePaths: ["/media/videos/a", "/media/videos/b"], excludePaths: ["/media/videos/a/old"], minimumDuration: 60,
      keeperRules: [{ type: "size-smallest" }, { type: "path", values: ["/sorted/"] }, { type: "bitrate" }],
    } }]);
    expect(JSON.parse(result.stdout)).toEqual(started);
  });

  test("defaults to identical files and leaves the rest to Cove", async () => {
    const { env, requests } = await fakeCove({ "POST ": () => json(started, 202) });
    const result = await runCli(["duplicates", "search", "--no-color"], { env });
    expect(result.exitCode).toBe(0);
    expect(requests[0]!.body).toEqual({ matchType: "fingerprint" });
    expect(result.stdout).toContain(SEARCH);
  });

  test("rejects values that Cove would silently change", async () => {
    const { env, requests } = await fakeCove({});
    const cases: Array<[string[], string]> = [
      [["--match-type", "visual"], DUPLICATE_MATCH_TYPES.join(", ")],
      [["--match-type", "phash", "--distance", "17"], "from 0 to 16"],
      [["--match-type", "phash", "--duration-diff", "3601"], "from 0 to 3600"],
      [["--min-duration", "-1"], "from 0 to 86400"],
      [["--distance", "4"], "only to --match-type phash"],
      [["--match-type", "title", "--duration-diff", "4"], "only to --match-type phash"],
      [["--include", "videos"], "not an absolute path"],
      [["--exclude", "/"], "cannot be the root folder"],
      [["--include", "/ "], "cannot be the root folder"],
      [["--keeper-rule", "quality"], "Unknown keeper rule “quality”"],
    ];
    await Promise.all(cases.map(async ([args, message]) => {
      const result = await runCli(["duplicates", "search", ...args, "--json"], { env });
      expect(result.exitCode).toBe(2);
      expect(errorOf(result.stderr).message).toContain(message);
    }));
    expect(requests).toEqual([]);
  });

  test("names files.read only for an empty 403 to a request with paths", async () => {
    const run = async (response: () => Response, ...args: string[]): Promise<ReturnType<typeof errorOf>> => {
      const { env } = await fakeCove({ "POST ": response });
      return errorOf((await runCli(["duplicates", "search", ...args, "--json"], { env })).stderr);
    };
    const empty = (): Response => new Response(null, { status: 403 });
    expect((await run(empty, "--include", "/media/videos/a")).message).toContain("missing: files.read");
    expect((await run(empty, "--keeper-rule", "path:/sorted/")).message).toContain("missing: files.read");
    expect((await run(empty)).code).toBe("HTTP_403");
    expect(await run(() => json({ code: "LOCKED", message: "Access is locked." }, 403), "--include", "/media/videos/a")).toMatchObject({ code: "LOCKED", message: "Access is locked." });
  });

  test("--wait polls until the search completes and prints its summary", async () => {
    let polls = 0;
    const { env, requests } = await fakeCove({
      "POST ": () => json(started, 202),
      [`GET /${SEARCH}`]: () => json({ ...search, status: ["pending", "running"][polls++] ?? "completed" }),
    });
    const result = await runCli(["duplicates", "search", "--wait", "--interval", "1", "--json"], { env });
    expect(result.exitCode).toBe(0);
    expect(requests.map(request => `${request.method} ${request.path}`)).toEqual(["POST ", ...Array(3).fill(`GET /${SEARCH}`)]);
    expect(JSON.parse(result.stdout)).toEqual(search);
  }, 15_000);

  test("--wait fails when the search does not complete", async () => {
    for (const [status, error, message] of [["failed", "The comparison limit was reached.", "The comparison limit was reached."], ["cancelled", null, "status cancelled"], ["interrupted", "The server stopped.", "The server stopped."]] as const) {
      const { env } = await fakeCove({ "POST ": () => json(started, 202), [`GET /${SEARCH}`]: () => json({ ...search, status, error }) });
      const result = await runCli(["duplicates", "search", "--wait", "--json"], { env });
      expect(result.exitCode).toBe(1);
      expect(JSON.parse(result.stdout).status).toBe(status);
      expect(errorOf(result.stderr)).toMatchObject({ code: "DUPLICATE_SEARCH_FAILED", details: { searchId: SEARCH, status } });
      expect(errorOf(result.stderr).message).toContain(message);
    }
  });

  test("--wait names the search when polling fails", async () => {
    const { env } = await fakeCove({ "POST ": () => json(started, 202), [`GET /${SEARCH}`]: () => json({ message: "Busy" }, 503) });
    const result = await runCli(["duplicates", "search", "--wait", "--json"], { env });
    expect(result.exitCode).toBe(1);
    expect(errorOf(result.stderr)).toMatchObject({ code: "HTTP_503", details: { searchId: SEARCH } });
  });
});

describe("duplicates groups", () => {
  const groupsRoute = `GET /${SEARCH}/groups`;

  test("JSON holds a compact group without image URLs, and --full holds the API's objects", async () => {
    const { env } = await fakeCove({ [groupsRoute]: () => json(page([videoGroup, fileGroup])) });
    const compact = await runCli(["duplicates", "groups", SEARCH, "--json"], { env });
    expect(compact.stdout).not.toContain("secret-token");
    const parsed = JSON.parse(compact.stdout);
    expect(parsed.totalCount).toBe(2);
    expect(parsed.groups[0]).toEqual({
      id: 12, position: 0, status: "unresolved", error: null, decisionSource: "auto", decisionRule: "resolution", reclaimableBytes: 608_174_080, keepVideoIds: [101], keptElsewhereVideoIds: [], fileIds: [], keepFileIds: [],
      videos: [
        { id: 101, title: "Harbor Walk", files: [{ id: 9101, path: "/media/videos/sorted/harbor-walk.mp4", basename: "harbor-walk.mp4", width: 1920, height: 1080, duration: 1450, bitRate: 8_100_000, frameRate: 25, videoCodec: "h264", size: 1_610_612_736, primary: true }] },
        { id: 102, title: null, files: [{ id: 9102, path: "/media/videos/incoming/harbor-walk-720.mp4", basename: "harbor-walk-720.mp4", width: 1280, height: 720, duration: 1450, bitRate: 3_200_000, frameRate: 25, videoCodec: "h264", size: 608_174_080, primary: true }] },
      ],
    });
    expect(parsed.groups[1]).toMatchObject({ fileIds: [9001, 9002], keepFileIds: [9001], videos: [{ id: 57, files: [{ id: 9001, primary: false }, { id: 9002, primary: true }, { id: 9003, primary: false }] }] });

    const lines = await runCli(["duplicates", "groups", SEARCH, "--output", "jsonl"], { env });
    expect(lines.stdout.trim().split("\n").map(line => JSON.parse(line))).toEqual(parsed.groups);

    const full = await runCli(["duplicates", "groups", SEARCH, "--full", "--json"], { env });
    expect(JSON.parse(full.stdout)).toEqual({ groups: [videoGroup, fileGroup], totalCount: 2 });

    const fullLines = await runCli(["duplicates", "groups", SEARCH, "--full", "--output", "jsonl"], { env });
    expect(fullLines.stdout.trim().split("\n").map(line => JSON.parse(line))).toEqual([videoGroup, fileGroup]);

    const human = await runCli(["duplicates", "groups", SEARCH, "--full"], { env });
    expect(human.exitCode).toBe(2);
  });

  test("human output compares the copies of a video group", async () => {
    const { env } = await fakeCove({ [groupsRoute]: () => json(page([{ ...videoGroup, keptElsewhereVideoIds: [102] }, { ...videoGroup, id: 14, status: "failed", error: "The file is in use.", decisionRule: "tiebreak" }])) });
    const { stdout } = await runCli(["duplicates", "groups", SEARCH, "--no-color"], { env });
    expect(stdout).toContain("To review");
    expect(stdout).toContain("Group 12 · no. 1 in the web UI · 2 videos · Auto: highest resolution · 580 MB reclaimable");
    expect(stdout).toContain("  KEEP  video 101  1920×1080  24:10  8.1 Mbps  H.264  1.5 GB\n        /media/videos/sorted/harbor-walk.mp4\n");
    expect(stdout).toContain("        video 102  1280×720   24:10  3.2 Mbps  H.264  580 MB  kept in another group\n        /media/videos/incoming/harbor-walk-720.mp4");
    expect(stdout).toContain("Group 14 · no. 1 in the web UI · 2 videos · Failed · Auto: all rules tied");
    expect(stdout).toContain("Error: The file is in use.");
  });

  test("human output lists every file of a video and marks the primary one", async () => {
    const twoFiles = { ...videoGroup, videos: [video(101, "Harbor Walk", [harborSmall, harbor], 9101), video(102, "Pier", [])] };
    const { env } = await fakeCove({ [groupsRoute]: () => json(page([twoFiles])) });
    const { stdout } = await runCli(["duplicates", "groups", SEARCH, "--no-color"], { env });
    expect(stdout).toMatch(/KEEP {2}video 101 +2 files · 2\.1 GB\n/);
    expect(stdout).toMatch(/ {10}file 9102 .*580 MB\n {10}\/media\/videos\/incoming\/harbor-walk-720\.mp4/);
    expect(stdout).toMatch(/ {10}file 9101 .*1\.5 GB +primary\n {10}\/media\/videos\/sorted\/harbor-walk\.mp4/);
    expect(stdout.match(/primary/g)).toHaveLength(1);
    expect(stdout).toMatch(/video 102 +Pier · no files/);
  });

  test("human output lists the files under review of a file group and marks the primary one", async () => {
    const { env } = await fakeCove({ [groupsRoute]: () => json(page([fileGroup])) });
    const { stdout } = await runCli(["duplicates", "groups", SEARCH, "--no-color"], { env });
    expect(stdout).toContain("Group 13 · no. 2 in the web UI · 2 files on video 57 · Chosen by you · 454 MB reclaimable");
    expect(stdout).toMatch(/KEEP {2}file 9001 +3840×2160 .*HEVC +1\.5 GB\n/);
    expect(stdout).toMatch(/ {8}file 9002 .*454 MB +primary\n/);
    expect(stdout).not.toContain("garden-new.mp4");
  });

  test("compact JSON and JSONL keep the file name when Cove hides paths", async () => {
    const { basename: _, ...unnamed } = harborSmall;
    const { env } = await fakeCove({ [groupsRoute]: () => json(page([{ ...videoGroup, videos: [video(101, null, [{ ...harbor, path: "" }]), video(102, null, [{ ...unnamed, path: "" }])] }])) });
    const names = [{ path: "", basename: "harbor-walk.mp4" }, { path: "", basename: null }];
    const namesOf = (group: { videos: Array<{ files: Array<{ path: string; basename: string | null }> }> }) => group.videos.flatMap(item => item.files.map(({ path, basename }) => ({ path, basename })));

    const compact = await runCli(["duplicates", "groups", SEARCH, "--json"], { env });
    expect(namesOf(JSON.parse(compact.stdout).groups[0])).toEqual(names);
    const lines = await runCli(["duplicates", "groups", SEARCH, "--output", "jsonl"], { env });
    expect(namesOf(JSON.parse(lines.stdout))).toEqual(names);
    for (const { stdout } of [compact, lines]) expect(stdout).not.toContain("secret-token");
  });

  test("human output falls back to the file name when Cove hides paths", async () => {
    const { env } = await fakeCove({ [groupsRoute]: () => json(page([{ ...videoGroup, videos: [video(101, null, [{ ...harbor, path: "" }])] }])) });
    expect((await runCli(["duplicates", "groups", SEARCH, "--no-color"], { env })).stdout).toContain("\n        harbor-walk.mp4");
  });

  test("calls the message of a resolved group a warning and that of a failed group an error", async () => {
    const { env } = await fakeCove({ [groupsRoute]: () => json(page([{ ...videoGroup, status: "resolved", resolvedAt: "2026-07-01T11:00:00Z", error: "1 file(s) could not be deleted." }, { ...videoGroup, id: 14, status: "resolved", resolvedAt: null, error: "No video in this group is marked to keep." }, { ...fileGroup, status: "failed", error: "The footage differs." }])) });
    const { stdout } = await runCli(["duplicates", "groups", SEARCH, "--status", "all", "--no-color"], { env });
    expect(stdout).toContain("  Warning: 1 file(s) could not be deleted.");
    expect(stdout).toContain("  Error: The footage differs.");
    // Cove lists a failed group as resolved when one copy is left.
    expect(stdout).toContain("  Error: No video in this group is marked to keep.");
  });

  test("passes the filters on and reads pages of at most 50", async () => {
    const all = Array.from({ length: 120 }, (_, index) => ({ ...videoGroup, id: index + 1 }));
    const { env, requests } = await fakeCove({ [groupsRoute]: ({ query }) => json(page(all.slice((Number(query.page) - 1) * Number(query.perPage), Number(query.page) * Number(query.perPage)), 120)) });
    const read = async (...args: string[]): Promise<{ ids: number[]; queries: Record<string, string>[] }> => {
      requests.length = 0;
      const result = await runCli(["duplicates", "groups", SEARCH, ...args, "--json"], { env });
      return { ids: JSON.parse(result.stdout).groups.map((group: { id: number }) => group.id), queries: requests.filter(request => request.path.endsWith("/groups")).map(request => request.query) };
    };
    expect(await read()).toMatchObject({ ids: { length: 25 }, queries: [{ status: "unresolved", page: "1", perPage: "25" }] });
    const limited = await read("--limit", "60", "--status", "all", "--sort-by", "reclaimable", "--query", "harbor");
    expect(limited.ids).toEqual(Array.from({ length: 60 }, (_, index) => index + 1));
    expect(limited.queries).toEqual(["1", "2"].map(number => ({ status: "all", sort: "reclaimable", q: "harbor", page: number, perPage: "50" })));
    expect((await read("--unlimited")).ids).toHaveLength(120);
    expect(await read("--page", "3", "--per-page", "10")).toMatchObject({ ids: { 0: 21, length: 10 }, queries: [{ page: "3", perPage: "10" }] });
  });

  test("--group asks for those groups only and reports unknown IDs", async () => {
    const { env, requests } = await fakeCove({ [groupsRoute]: () => json(page([videoGroup])) });
    const found = await runCli(["duplicates", "groups", SEARCH, "--group", "12", "--json"], { env });
    expect(found.exitCode).toBe(0);
    expect(requests.at(-1)!.query).toEqual({ ids: "12", page: "1", perPage: "1" });

    const missing = await runCli(["duplicates", "groups", SEARCH, "--group", "12", "--group", "99", "--json"], { env });
    expect(missing.exitCode).toBe(1);
    expect(errorOf(missing.stderr)).toMatchObject({ code: "DUPLICATE_GROUP_NOT_FOUND", details: { groupIds: [99] } });
  });

  test("many --group IDs are shown as one list", async () => {
    const groups = Array.from({ length: 30 }, (_, index) => ({ ...videoGroup, id: index + 1 }));
    const { env } = await fakeCove({ [groupsRoute]: () => json(page(groups)) });
    const { stdout } = await runCli(["duplicates", "groups", SEARCH, ...groups.flatMap(group => ["--group", String(group.id)]), "--no-color"], { env });
    expect(stdout).toContain("1-30 of 30");
    expect(stdout).not.toContain("Page 1/");
  });

  test("fails for a search that has not completed instead of listing no groups", async () => {
    for (const status of ["running", "failed"]) {
      const { env, requests } = await fakeCove({ [`GET /${SEARCH}`]: () => json({ ...search, status }), [groupsRoute]: () => json(page([])) });
      const result = await runCli(["duplicates", "groups", SEARCH, "--json"], { env });
      expect(result.exitCode).toBe(1);
      expect(result.stdout).toBe("");
      expect(errorOf(result.stderr)).toMatchObject({ code: "DUPLICATE_SEARCH_NOT_COMPLETED", details: { status } });
      expect(requests).toHaveLength(1);
    }
  });

  test("rejects combinations and values that Cove would ignore", async () => {
    const { env, requests } = await fakeCove({});
    const many = Array.from({ length: 51 }, (_, index) => ["--group", String(index + 1)]).flat();
    const cases: Array<[string[], string]> = [
      [["--group", "12", "--status", "all"], "--group cannot be combined with --status"],
      [many, "at most 50 --group"],
      [["--status", "done"], "unresolved, queued, resolved, ignored, failed, all"],
      [["--sort-by", "size"], "position, reclaimable, largest, members, recent"],
      [["--per-page", "51"], "between 1 and 50"],
    ];
    await Promise.all(cases.map(async ([args, message]) => {
      const result = await runCli(["duplicates", "groups", SEARCH, ...args, "--json"], { env });
      expect(result.exitCode).toBe(2);
      expect(errorOf(result.stderr).message).toContain(message);
    }));
    expect((await runCli(["duplicates", "groups", "latest", "--json"], { env })).exitCode).toBe(2);
    expect(requests).toEqual([]);
  });
});

describe("duplicates keep", () => {
  const routes = (matchType: string, group: { id: number }, patch: () => Response = noContent): Record<string, () => Response> => ({
    [`GET /${SEARCH}`]: () => json({ ...search, matchType }),
    [`GET /${SEARCH}/groups`]: () => json(page([group])),
    [`PATCH /${SEARCH}/groups/${group.id}`]: patch,
  });
  const writes = (requests: RecordedRequest[]): RecordedRequest[] => requests.filter(request => request.method !== "GET");

  test("sends video IDs for a video group and file IDs for a file group", async () => {
    const videos = await fakeCove(routes("fingerprint", videoGroup));
    const kept = await runCli(["duplicates", "keep", SEARCH, "12", "--video", "101", "--video", "102", "--json"], { env: videos.env });
    expect(kept.stderr).toBe("");
    expect(writes(videos.requests)).toEqual([{ method: "PATCH", path: `/${SEARCH}/groups/12`, query: {}, body: { keepVideoIds: [101, 102] } }]);
    expect(JSON.parse(kept.stdout)).toEqual({ searchId: SEARCH, groupId: 12, decisionSource: "manual", keepVideoIds: [101, 102], keepFileIds: [] });

    const files = await fakeCove(routes("files", fileGroup));
    const keptFile = await runCli(["duplicates", "keep", SEARCH, "13", "--file", "9002", "--no-color"], { env: files.env });
    expect(keptFile.stdout).toContain("9002");
    // Cove requires keepVideoIds in the body, also for a file group.
    expect(writes(files.requests)[0]!.body).toEqual({ keepVideoIds: [], keepFileIds: [9002] });
  });

  test("rejects the wrong kind, strangers and ignored groups before writing", async () => {
    const videos = await fakeCove(routes("fingerprint", videoGroup));
    const files = await fakeCove(routes("files", fileGroup));
    const ignored = await fakeCove(routes("fingerprint", { ...videoGroup, status: "ignored" } as typeof videoGroup));
    const cases: Array<[typeof videos, string[], number, string]> = [
      [videos, ["12", "--file", "9101"], 2, "holds separate videos. Use --video with one or more of: 101, 102"],
      [files, ["13", "--video", "57"], 2, "holds the files of one video. Use --file with one or more of: 9001, 9002"],
      [videos, ["12", "--video", "103"], 2, "Not in group 12: video 103"],
      [files, ["13", "--file", "9003"], 2, "Not in group 13: file 9003"],
      [videos, ["12"], 2, "at least one copy"],
      [videos, ["12", "--video", "101", "--file", "9101"], 2, "not both"],
      [ignored, ["12", "--video", "101"], 1, "marked as not duplicates"],
    ];
    for (const [cove, args, exitCode, message] of cases) {
      const result = await runCli(["duplicates", "keep", SEARCH, ...args, "--json"], { env: cove.env });
      expect(result.exitCode).toBe(exitCode);
      expect(errorOf(result.stderr).message).toContain(message);
    }
    expect([videos, files, ignored].flatMap(cove => writes(cove.requests))).toEqual([]);
  });

  test("reports a group that is not in the search", async () => {
    const { env, requests } = await fakeCove({ [`GET /${SEARCH}/groups`]: () => json(page([])) });
    const result = await runCli(["duplicates", "keep", SEARCH, "99", "--video", "101", "--json"], { env });
    expect(errorOf(result.stderr).code).toBe("DUPLICATE_GROUP_NOT_FOUND");
    expect(writes(requests)).toEqual([]);
  });

  test("explains an empty 403 and passes a conflict on", async () => {
    const hidden = await fakeCove(routes("fingerprint", videoGroup, () => new Response(null, { status: 403 })));
    const forbidden = await runCli(["duplicates", "keep", SEARCH, "12", "--video", "101", "--json"], { env: hidden.env });
    expect(errorOf(forbidden.stderr)).toMatchObject({ code: "FORBIDDEN", status: 403 });
    expect(errorOf(forbidden.stderr).message).toContain("outside what your account can see");

    const busy = await fakeCove(routes("fingerprint", videoGroup, () => json({ message: "This group is already being resolved." }, 409)));
    const conflict = await runCli(["duplicates", "keep", SEARCH, "12", "--video", "101", "--json"], { env: busy.env });
    expect(errorOf(conflict.stderr)).toMatchObject({ status: 409, message: "This group is already being resolved." });
  });
});

describe("duplicates auto-select", () => {
  const route = `POST /${SEARCH}/auto-select`;
  const answer = (): Response => json({ updatedGroupCount: 1, changedGroupCount: 1 });

  test("reuses the search's rules and leaves manual choices alone", async () => {
    const { env, requests } = await fakeCove({ [`GET /${SEARCH}`]: () => json(search), [route]: answer });
    const result = await runCli(["duplicates", "auto-select", SEARCH, "--json"], { env });
    const keeperRules = [{ type: "codec", values: ["av1", "hevc"] }, { type: "resolution" }];
    expect(requests.at(-1)!.body).toEqual({ rules: keeperRules, overwriteManual: false });
    expect(JSON.parse(result.stdout)).toEqual({ searchId: SEARCH, updatedGroupCount: 1, changedGroupCount: 1, overwriteManual: false, keeperRules });
  });

  test("sends new rules in order, the groups and an explicit overwrite", async () => {
    const { env, requests } = await fakeCove({ [route]: answer });
    const result = await runCli(["duplicates", "auto-select", SEARCH, "--keeper-rule", "size-smallest", "--keeper-rule", "bitrate", "--group", "12", "--group", "13", "--overwrite-manual", "--no-color"], { env });
    expect(requests).toEqual([{ method: "POST", path: `/${SEARCH}/auto-select`, query: {}, body: { rules: [{ type: "size-smallest" }, { type: "bitrate" }], groupIds: [12, 13], overwriteManual: true } }]);
    expect(result.stdout).toContain("1 of 2 named updated");
  });

  test("stops when the search's folder rule is hidden, and names files.read", async () => {
    const hidden = await fakeCove({ [`GET /${SEARCH}`]: () => json({ ...search, keeperRules: [{ type: "path", values: [] }, { type: "resolution" }] }), [route]: answer });
    const stopped = await runCli(["duplicates", "auto-select", SEARCH, "--json"], { env: hidden.env });
    expect(stopped.exitCode).toBe(1);
    expect(errorOf(stopped.stderr).message).toContain("files.read");
    expect(hidden.requests.every(request => request.method === "GET")).toBe(true);

    const refused = await fakeCove({ [route]: () => new Response(null, { status: 403 }) });
    const forbidden = await runCli(["duplicates", "auto-select", SEARCH, "--keeper-rule", "path:/sorted/", "--json"], { env: refused.env });
    expect(errorOf(forbidden.stderr).message).toContain("missing: files.read");
  });
});

test("ignore and unignore use POST and DELETE and name a missing permission", async () => {
  const path = `/${SEARCH}/groups/12/ignore`;
  const { env, requests } = await fakeCove({ [`POST ${path}`]: noContent, [`DELETE ${path}`]: noContent });
  expect(JSON.parse((await runCli(["duplicates", "ignore", SEARCH, "12", "--json"], { env })).stdout)).toEqual({ searchId: SEARCH, groupId: 12, status: "ignored" });
  expect((await runCli(["duplicates", "unignore", SEARCH, "12", "--no-color"], { env })).stdout).toContain("Returned to review");
  expect(requests).toEqual([{ method: "POST", path, query: {} }, { method: "DELETE", path, query: {} }]);

  const refused = await fakeCove({ [`POST ${path}`]: () => json({ code: "FORBIDDEN", missing: ["videos.write"] }, 403) });
  expect(errorOf((await runCli(["duplicates", "ignore", SEARCH, "12", "--json"], { env: refused.env })).stderr).message).toBe("Not permitted (missing: videos.write).");
});

test("list and show print searches", async () => {
  const item = { id: SEARCH, matchType: "phash", distance: 4, status: "completed", groupCount: 2, videoCount: 4, unresolvedCount: 1, scoped: true, createdAt: "2026-07-01T10:00:00Z", completedAt: null };
  const files = { ...item, id: "00000000-0000-4000-8000-0000000000f1", matchType: "files", groupCount: 5, videoCount: 5, unresolvedCount: 3, scoped: false };
  const { env, requests } = await fakeCove({ "GET ": () => json([item, files]), [`GET /${SEARCH}`]: () => json({ ...search, includePaths: ["/media/videos/a"], keeperRules: [{ type: "path", values: ["/sorted/", "/archive/"] }, ...search.keeperRules] }) });
  const list = await runCli(["duplicates", "list", "--no-color"], { env });
  expect(list.stdout).toContain(SEARCH);
  expect(list.stdout).toMatch(/Looks the same +Limited +completed +2 +1 /);
  expect(list.stdout).toMatch(/Files on one video +All +completed +5 +3 /);
  expect(requests[0]!.query).toEqual({ limit: "10" });
  expect(JSON.parse((await runCli(["duplicates", "list", "--limit", "50", "--json"], { env })).stdout)).toEqual({ searches: [item, files] });

  const show = await runCli(["duplicates", "show", SEARCH, "--no-color"], { env });
  expect(show.stdout).toContain("path:/sorted/ → path:/archive/ → codec:av1,hevc → resolution");
  expect(show.stdout).toContain("580 MB in 1 video");
  expect(show.stdout).toMatch(/Compared +40 videos/);
  expect(show.stdout).toContain("/media/videos/a");
});

test("delete needs --yes, and a running search is refused with the job to cancel", async () => {
  const { env, requests } = await fakeCove({ [`DELETE /${SEARCH}`]: noContent });
  expect((await runCli(["duplicates", "delete", SEARCH], { env })).exitCode).toBe(2);
  expect(requests).toEqual([]);
  expect(JSON.parse((await runCli(["duplicates", "delete", SEARCH, "--yes", "--json"], { env })).stdout)).toEqual({ id: SEARCH, deleted: true });

  const resolving = await fakeCove({ [`DELETE /${SEARCH}`]: () => json({ message: "Wait for queued groups." }, 409), [`GET /${SEARCH}`]: () => json(search) });
  expect(errorOf((await runCli(["duplicates", "delete", SEARCH, "--yes", "--json"], { env: resolving.env })).stderr).message).toBe("Wait for queued groups.");

  const running = await fakeCove({ [`DELETE /${SEARCH}`]: () => json({ message: "Cancel the running search." }, 409), [`GET /${SEARCH}`]: () => json({ ...search, status: "running" }) });
  const refused = await runCli(["duplicates", "delete", SEARCH, "--yes", "--json"], { env: running.env });
  expect(errorOf(refused.stderr)).toMatchObject({ code: "DUPLICATE_SEARCH_RUNNING", details: { jobId: "job-1" } });
  expect(errorOf(refused.stderr).message).toContain("cove-cli jobs cancel job-1 --yes");
});

test("a missing search is explained", async () => {
  const { env } = await fakeCove({});
  for (const args of [["show", SEARCH], ["groups", SEARCH], ["delete", SEARCH, "--yes"], ["ignore", SEARCH, "12"]]) {
    const result = await runCli(["duplicates", ...args, "--json"], { env });
    expect(result.exitCode).toBe(1);
    expect(errorOf(result.stderr)).toMatchObject({ code: "DUPLICATE_SEARCH_NOT_FOUND", status: 404 });
  }
});

test("completion offers the match types and keeper rules", async () => {
  const { stdout } = await runCli(["completion", "bash"], { env: await resources.cliEnvironment() });
  for (const value of ["auto-select", "remoteId", "size-smallest", "codec:", "reclaimable"]) expect(stdout).toContain(value);
});
