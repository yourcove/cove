import { describe, expect, test } from "bun:test";
import { errorOf, fakeCove as startFakeCove, file, fileGroup, harbor, harborSmall, SEARCH, search, video, videoGroup } from "./duplicate-fixtures";
import type { RecordedRequest } from "./duplicate-fixtures";
import { json, page, runCli, useTestResources } from "./helpers";

const resources = useTestResources();
const GROUPS = `GET /${SEARCH}/groups`;
const RESOLVE = `POST /${SEARCH}/resolve`;
const MERGE = ["--action", "merge", "--file-handling", "remove"];
const ATTACH = ["--action", "merge", "--file-handling", "attach"];
const REMOVE = ["--action", "remove"];
type Group = Record<string, unknown> & { id: number };

/** Answers group requests by ID from `groups`, which a test may change, and records what is resolved. */
async function cove(groups: Group[], options: { matchType?: string; resolve?: (request: RecordedRequest) => Response; routes?: Parameters<typeof startFakeCove>[1] } = {}) {
  const server = await startFakeCove(resources, {
    [`GET /${SEARCH}`]: () => json({ ...search, matchType: options.matchType ?? "phash" }),
    [GROUPS]: ({ query }) => {
      const matches = query.ids ? groups.filter(group => query.ids!.split(",").slice(0, 50).includes(String(group.id))) : groups.filter(group => ["unresolved", "failed"].includes(group.status as string));
      const size = Number(query.perPage);
      return json({ items: matches.slice((Number(query.page) - 1) * size, Number(query.page) * size), totalCount: matches.length, page: Number(query.page), perPage: size });
    },
    [RESOLVE]: options.resolve ?? (({ body }) => json({ queuedGroupCount: (body as { groupIds: number[] }).groupIds.length, jobId: "job-7" }, 202)),
    ...options.routes,
  });
  return {
    ...server,
    resolve: (...args: string[]) => runCli(["duplicates", "resolve", SEARCH, ...args], { env: server.env }),
    sent: () => server.requests.filter(request => request.method !== "GET").map(request => request.body),
  };
}

const tied: Group = { ...videoGroup, id: 15, position: 2, decisionRule: "tiebreak", videos: [video(201, "Pier", [file(9201, "/media/videos/a/pier.mp4")], 9201), video(202, "Pier", [file(9202, "/media/videos/b/pier.mp4")], 9202)], keepVideoIds: [201] };
const keptElsewhere: Group = { ...videoGroup, id: 16, position: 3, keptElsewhereVideoIds: [102] };
const keepsAll: Group = { ...videoGroup, id: 17, position: 4, keepVideoIds: [101, 102] };

test("wrong combinations are refused before any request", async () => {
  const { resolve, requests } = await cove([videoGroup]);
  const cases: Array<[string[], string]> = [
    [["--group", "12"], "--action"],
    [REMOVE, "--group <id>, or use --all"],
    [["--group", "12", "--all", ...REMOVE], "not both"],
    [["--group", "12", "--action", "merge"], "needs --file-handling"],
    [["--group", "12", "--action", "delete"], "merge, remove"],
    [["--group", "12", ...REMOVE, "--file-handling", "remove"], "only to --action merge"],
    [["--group", "12", ...ATTACH, "--delete-files"], "keeps every file"],
    [["--group", "12", ...ATTACH, "--delete-generated"], "removes no video"],
    [["--group", "12", ...REMOVE, "--plan", "abc"], "only with --yes"],
    [["--group", "12", ...REMOVE, "--delete-files", "--yes"], "needs --plan"],
  ];
  const results = await Promise.all(cases.map(([args]) => resolve(...args, "--json")));
  results.forEach((result, index) => {
    expect(result.exitCode).not.toBe(0);
    expect(errorOf(result.stderr).message).toContain(cases[index]![1]);
  });
  expect(requests).toEqual([]);
});

describe("the preview", () => {
  test("changes nothing, and its command runs exactly the plan it shows", async () => {
    const { resolve, sent, env } = await cove([videoGroup, tied]);
    const preview = await resolve("--group", "15", "--group", "12", ...MERGE, "--delete-files", "--wait", "--json");
    expect(preview.exitCode).toBe(0);
    expect(sent()).toEqual([]);
    const plan = JSON.parse(preview.stdout);
    expect(plan).toMatchObject({
      status: "preview", action: "merge", fileHandling: "remove", deleteFiles: true, deleteGenerated: false,
      totals: { groupCount: 2, skippedGroupCount: 0, tiedGroupCount: 1, removedVideoCount: 2, mergedVideoCount: 0, removedFileCount: 2, deletedFromDiskCount: 2, movedFileCount: 0, removedFileBytes: 608_174_080 + 1_610_612_736 },
    });
    expect(plan.groups[0]).toMatchObject({ id: 12, mergeIntoVideoId: 101, goingVideoIds: [102], goingFileIds: [9102], tied: false });
    expect(preview.stdout).not.toContain("secret-token");
    expect(plan.command).toBe(`cove-cli duplicates resolve ${SEARCH} --group 12 --group 15 --action merge --file-handling remove --delete-files --wait --yes --plan ${plan.plan}`);

    const run = await runCli([...plan.command.split(" ").slice(1).filter((word: string) => word !== "--wait"), "--json"], { env });
    expect(run.stderr).toBe("");
    expect(sent()).toEqual([{ groupIds: [12, 15], action: "merge", fileHandling: "remove", deleteFiles: true, deleteGenerated: false }]);
    expect(JSON.parse(run.stdout)).toMatchObject({ status: "queued", queuedGroupCount: 2, jobId: "job-7", plan: plan.plan });
  });

  test("merge and remove names the kept video, how it was chosen, and what is lost", async () => {
    const { stdout } = await (await cove([videoGroup, tied])).resolve("--group", "12", "--group", "15", ...MERGE, "--no-color");
    expect(stdout).toContain("Group 12 · no. 1 in the web UI · 2 videos · Auto: highest resolution\n");
    expect(stdout).toMatch(/ {2}KEEP {4}video 101 .*receives the metadata\n/);
    expect(stdout).toMatch(/ {2}REMOVE {2}video 102 .*file stays on disk\n/);
    expect(stdout).toContain("Auto: all rules tied");
    expect(stdout).toContain("the last copies tied in every keeper rule");
    expect(stdout).toContain("1 where no keeper rule could decide");
    expect(stdout).toContain("2 videos merged, then removed from Cove");
    expect(stdout).toContain("0 files deleted from disk · 2 files stay");
    expect(stdout).toContain("Generated files of the removed videos stay on disk");
    expect(stdout).toContain("Markers on a copy whose footage is not equivalent");
    expect(stdout).toContain("The next scan adds them back");
    expect(stdout).not.toContain("Clips");
    expect(stdout).not.toContain("reclaimable");
  });

  test("attach shows a merge that removes and frees nothing", async () => {
    const twoFiles: Group = { ...videoGroup, videos: [video(101, "Harbor Walk", [harbor], 9101), video(102, null, [harborSmall, file(9103, "/media/videos/incoming/harbor-walk-480.mp4")], 9102)] };
    const { stdout } = await (await cove([twoFiles])).resolve("--group", "12", ...ATTACH, "--no-color");
    expect(stdout).toMatch(/KEEP {4}video 101 .*receives the metadata and the files/);
    expect(stdout).toMatch(/MERGE {3}video 102 .*files move to video 101/);
    expect(stdout).toContain("1 video merged into the kept videos");
    expect(stdout).toContain("Generated files of the merged videos stay on disk");
    expect(stdout).toContain("2 files moved to the kept videos · frees no space");
    for (const absent of ["REMOVE", "removed", "Markers", "Clips", "next scan"]) expect(stdout).not.toContain(absent);
    const totals = JSON.parse((await (await cove([twoFiles])).resolve("--group", "12", ...ATTACH, "--json")).stdout).totals;
    expect(totals).toMatchObject({ mergedVideoCount: 1, movedFileCount: 2, removedVideoCount: 0, removedFileCount: 0, removedFileBytes: 0, deletedFromDiskCount: 0 });
  });

  test("only remove warns about clips and not about markers", async () => {
    const { stdout } = await (await cove([videoGroup])).resolve("--group", "12", ...REMOVE, "--delete-files", "--delete-generated", "--no-color");
    expect(stdout).toContain("Clips made from a removed video");
    expect(stdout).toMatch(/REMOVE {2}video 102 .*file deleted from disk/);
    expect(stdout).toContain("1 file deleted from disk · 580 MB");
    expect(stdout).toContain("Generated files of the removed videos are deleted");
    expect(stdout).not.toContain("Markers");
    expect(stdout).not.toContain("receives the metadata");
    expect(stdout).not.toContain("next scan");
  });

  test("only remove shows a kept video that goes as a clip of a removed one", async () => {
    const clip = { ...video(150, "Harbor clip", []), parentVideoId: 102 };
    const other: Group = { ...videoGroup, id: 21, position: 5, videos: [clip, video(151, null, [file(9151, "/media/videos/f/clip.mp4")])], keepVideoIds: [150] };
    const { resolve } = await cove([videoGroup, other]);
    const { stdout } = await resolve("--all", ...REMOVE, "--no-color");
    expect(stdout).toMatch(/REMOVE {2}video 150 .*clip of video 102, removed with it/);
    expect(stdout).toContain("Kept in one group but removed by another, as a clip of a removed video: video 150.");
    expect(stdout).toContain("3 videos removed from Cove");
    const merged = (await resolve("--all", ...MERGE, "--no-color")).stdout;
    expect(merged).toMatch(/KEEP {4}video 150/);
    expect(merged).not.toContain("removed with it");
  });

  test("a group that keeps a clip of its own leaving copy cannot be resolved", async () => {
    const own: Group = { ...videoGroup, videos: [{ ...video(101, "Harbor clip", []), parentVideoId: 102 }, videoGroup.videos[1]] };
    const { resolve } = await cove([own]);
    for (const action of [REMOVE, MERGE, ATTACH]) {
      expect(errorOf((await resolve("--group", "12", ...action, "--json")).stderr).message).toContain("is a clip of a copy that would go");
    }
    expect((await resolve("--all", ...REMOVE, "--no-color")).stdout).toContain("1 group whose kept video is a clip of a copy");
  });

  test("names the target when several videos are kept, and a copy kept in another group", async () => {
    const three: Group = { ...videoGroup, keepVideoIds: [103, 101], keptElsewhereVideoIds: [104], videos: [...videoGroup.videos, video(103, null, [file(9104, "/media/videos/c/harbor.mp4")]), video(104, null, [file(9105, "/media/videos/d/harbor.mp4")])] };
    const { stdout } = await (await cove([three])).resolve("--group", "12", ...MERGE, "--no-color");
    expect(stdout).toMatch(/KEEP {4}video 101 .*receives the metadata/);
    expect(stdout).not.toMatch(/video 103 .*receives/);
    expect(stdout).toMatch(/\n {10}video 104 .*kept in another group\n/);
    expect(stdout).toContain("the one with the lowest ID");
    expect(stdout).toContain("1 video merged, then removed");
  });

  test("a file group removes files, and says when the primary file goes", async () => {
    const { resolve, sent } = await cove([fileGroup], { matchType: "files" });
    const { stdout } = await resolve("--group", "13", ...REMOVE, "--no-color");
    expect(stdout).toContain("not one that this group keeps, so file 9001 becomes primary first");
    expect(stdout).toMatch(/REMOVE {2}file 9002 .*primary · file stays on disk/);
    expect(stdout).toContain("1 file removed from Cove · 0 files deleted from disk");
    expect(stdout).not.toContain("Clips");
    expect(stdout).not.toContain("Generated");
    expect(stdout).not.toContain("9003");
    for (const args of [MERGE, [...REMOVE, "--delete-generated"]]) expect((await resolve("--group", "13", ...args, "--json")).exitCode).not.toBe(0);
    expect((await resolve("--group", "13", ...REMOVE, "--yes", "--json")).exitCode).toBe(0);
    expect(sent()).toEqual([{ groupIds: [13], action: "remove", deleteFiles: false, deleteGenerated: false }]);
  });
});

describe("which groups", () => {
  test("a named group that cannot be resolved stops everything", async () => {
    const groups: Group[] = [videoGroup, keptElsewhere, keepsAll, { ...tied, status: "ignored" }, { ...tied, id: 18, status: "resolved" }, { ...tied, id: 19, status: "processing" }, { ...tied, id: 20, keepVideoIds: [] }];
    const { resolve, sent } = await cove(groups);
    const cases: Array<[number, string]> = [[16, "kept in another group"], [17, "every copy is kept"], [15, "not duplicates"], [18, "already resolved"], [19, "being resolved"], [20, "no copy marked to keep"], [99, "99"]];
    const results = await Promise.all(cases.map(([id]) => resolve("--group", "12", "--group", String(id), ...REMOVE, "--yes", "--json")));
    results.forEach((result, index) => {
      expect(result.exitCode).not.toBe(0);
      expect(errorOf(result.stderr).message).toContain(cases[index]![1]);
      expect(errorOf(result.stderr).message).toContain("Nothing was changed");
    });
    expect(sent()).toEqual([]);
  });

  test("--all reads every page, leaves out what cannot be resolved, and sends the exact IDs", async () => {
    const many = Array.from({ length: 60 }, (_, index): Group => ({ ...videoGroup, id: 1_000 + index, position: index, videos: [video(3_000 + index, null, [file(5_000 + index, `/media/videos/a/${index}.mp4`)]), video(4_000 + index, null, [file(6_000 + index, `/media/videos/b/${index}.mp4`)])], keepVideoIds: [3_000 + index] }));
    const { resolve, sent } = await cove([...many, keptElsewhere, { ...videoGroup, status: "failed", error: "Stopped." }]);
    const preview = await resolve("--all", ...REMOVE, "--no-color");
    expect(preview.stdout).toContain("61 groups · 1 left out, with nothing to remove");
    expect(preview.stdout).toContain("61 videos removed from Cove");
    expect(preview.stdout).toContain("36 more groups are not listed here");
    expect(preview.stdout).toContain(" --all --action remove --yes --plan ");
    const run = await resolve("--all", ...REMOVE, "--yes", "--json");
    expect(sent()).toEqual([{ groupIds: [...many.map(group => group.id), 12], action: "remove", deleteFiles: false, deleteGenerated: false }]);
    expect(JSON.parse(run.stdout).groups).toHaveLength(61);
  });

  test("a copy in two groups counts once", async () => {
    const other: Group = { ...videoGroup, id: 21, position: 5, videos: [video(105, null, [file(9106, "/media/videos/e/harbor.mp4")]), videoGroup.videos[1]], keepVideoIds: [105] };
    const { totals } = JSON.parse((await (await cove([videoGroup, other])).resolve("--all", ...REMOVE, "--json")).stdout);
    expect(totals).toMatchObject({ groupCount: 2, removedVideoCount: 1, removedFileCount: 1, removedFileBytes: 608_174_080 });
  });

  test("says when a copy would merge into different kept videos", async () => {
    const other: Group = { ...videoGroup, id: 21, position: 5, videos: [video(105, null, [file(9106, "/media/videos/e/harbor.mp4")]), videoGroup.videos[1]], keepVideoIds: [105] };
    const { resolve } = await cove([videoGroup, other]);
    expect((await resolve("--all", ...ATTACH, "--no-color")).stdout).toContain("different kept videos: video 102.");
    expect((await resolve("--group", "12", ...ATTACH, "--no-color")).stdout).not.toContain("different kept videos");
  });

  test("--all tells groups without a keeper from groups with nothing to remove", async () => {
    const { resolve } = await cove([videoGroup, keepsAll, { ...tied, keepVideoIds: [] }]);
    const { stdout } = await resolve("--all", ...REMOVE, "--no-color");
    expect(stdout).toContain("1 group · 1 left out, with nothing to remove · 1 left out, with no copy marked to keep");
  });

  test("--all with nothing to resolve succeeds without a request to resolve", async () => {
    const { resolve, sent } = await cove([keepsAll]);
    const result = await resolve("--all", ...REMOVE, "--yes", "--json");
    expect(result.exitCode).toBe(0);
    expect(JSON.parse(result.stdout)).toMatchObject({ status: "nothing-to-resolve", queuedGroupCount: 0, totals: { skippedGroupCount: 1 } });
    expect((await resolve("--all", ...REMOVE, "--no-color")).stdout).toContain("Nothing to resolve");
    expect(sent()).toEqual([]);
  });
});

test("--plan stops when the options, keepers, copies or files are different", async () => {
  const groups: Group[] = [videoGroup, tied];
  const { resolve, sent } = await cove(groups);
  const both = ["--group", "12", "--group", "15"];
  const code = JSON.parse((await resolve(...both, ...MERGE, "--json")).stdout).plan as string;
  const attempt = (...args: string[]) => resolve(...args, "--yes", "--plan", code, "--json");
  const expectStopped = async (...args: string[]) => {
    const result = await attempt(...args);
    expect(result.exitCode).not.toBe(0);
    expect(errorOf(result.stderr).code).toBe("DUPLICATE_PLAN_CHANGED");
  };
  await Promise.all([expectStopped(...both, ...ATTACH), expectStopped(...both, ...REMOVE), expectStopped(...both, ...MERGE, "--delete-files"), expectStopped(...both, ...MERGE, "--delete-generated"), expectStopped("--group", "12", ...MERGE)]);
  const small = videoGroup.videos[1]!;
  const changes: Group[] = [
    { ...videoGroup, keepVideoIds: [102] },
    { ...videoGroup, videos: [...videoGroup.videos, video(103, null, [harborSmall])] },
    { ...videoGroup, videos: [...videoGroup.videos, video(103, null, [harborSmall])], keptElsewhereVideoIds: [103] },
    { ...videoGroup, videos: [videoGroup.videos[0], { ...small, files: [harborSmall, file(9107, "/media/videos/incoming/extra.mp4")] }] },
  ];
  for (const changed of changes) {
    groups[0] = changed;
    await expectStopped(...both, ...MERGE);
  }
  expect(sent()).toEqual([]);
  // The order of the answer and a new title are not changes to the plan.
  groups.splice(0, 2, tied, { ...videoGroup, videos: [small, { ...videoGroup.videos[0]!, title: "Harbor" }] });
  expect((await attempt(...both, ...MERGE)).exitCode).toBe(0);
  expect(sent()).toHaveLength(1);
});

describe("running", () => {
  test("prints what was queued and what cancelling the job stops", async () => {
    const { stdout } = await (await cove([videoGroup])).resolve("--group", "12", ...MERGE, "--yes", "--no-color");
    expect(stdout).toContain("Queued 1 group");
    expect(stdout).toMatch(/REMOVE {2}video 102/);
    expect(stdout).toContain("also stops other groups queued for this search");
    expect(stdout).toContain("\ncove-cli jobs cancel job-7 --yes\n");
  });

  test("repeats --server in the commands it prints, so that they reach the same Cove", async () => {
    const { env } = await cove([videoGroup]);
    const { COVE_SERVER: server, ...withoutServer } = env;
    const run = (...args: string[]) => runCli(["--server", server!, "duplicates", "resolve", SEARCH, "--group", "12", ...REMOVE, ...args], { env: withoutServer });
    expect(JSON.parse((await run("--json")).stdout).command).toStartWith(`cove-cli --server '${server}' duplicates resolve ${SEARCH} --group 12`);
    expect((await run("--yes", "--no-color")).stdout).toContain(`cove-cli --server '${server}' jobs cancel job-7 --yes`);
  });

  test("says when Cove queued fewer groups, and finds the job behind an internal claim", async () => {
    let reads = 0;
    const { resolve } = await cove([videoGroup, tied], {
      resolve: () => { reads = 0; return json({ queuedGroupCount: 1, jobId: "~claim" }, 202); },
      // The ID appears a moment after the claim.
      routes: { [`GET /${SEARCH}`]: () => json({ ...search, counts: { ...search.counts, queued: 1 }, resolutionJobId: ++reads > 1 ? "job-6" : null }) },
    });
    const result = await resolve("--all", ...REMOVE, "--yes", "--json");
    expect(result.stderr).toContain("Cove queued 1 of 2 groups");
    const shown = await resolve("--all", ...REMOVE, "--yes", "--no-color");
    expect(shown.stdout).toContain("Queued 1 of 2 groups");
    expect(shown.stdout).toMatch(/Requested +12, 15/);
    expect(JSON.parse(result.stdout)).toMatchObject({ queuedGroupCount: 1, jobId: "job-6" });
  });

  test("--wait follows the queued groups, and shows a marker warning without failing", async () => {
    const warning = "The removed copy's markers were not carried over, because its file is not equivalent to the kept video's, and were removed with it.";
    const groups: Group[] = [videoGroup, tied];
    let polls = 0;
    const { resolve, requests } = await cove(groups, {
      resolve: () => { groups[0] = { ...videoGroup, status: "queued" }; groups[1] = { ...tied, status: "processing" }; return json({ queuedGroupCount: 2, jobId: "job-7" }, 202); },
      routes: {
        [GROUPS]: ({ query }) => {
          if (groups[0]!.status === "queued" && ++polls === 2) {
            groups[0] = { ...videoGroup, status: "resolved", resolvedAt: "2026-07-01T11:00:00Z", error: warning, removedVideoCount: 1, removedBytes: 608_174_080, videos: [videoGroup.videos[0]] };
            groups[1] = { ...tied, status: "resolved", resolvedAt: "2026-07-01T11:00:00Z", removedVideoCount: 1, removedBytes: 0 };
          }
          return json(page(groups.filter(group => query.ids!.split(",").includes(String(group.id)))));
        },
      },
    });
    const result = await resolve("--group", "12", "--group", "15", ...MERGE, "--yes", "--wait", "--interval", "1", "--json");
    expect(result.exitCode).toBe(0);
    expect(result.stderr).toContain("Queued 2 groups as job job-7: 12, 15.");
    expect(JSON.parse(result.stdout)).toMatchObject({ status: "finished", queuedGroupCount: 2, resolvedGroupCount: 2, unresolvedGroupCount: 0, results: [{ id: 12, status: "resolved", warning, error: null, removedCount: 1 }, { id: 15, warning: null }] });
    expect(requests.some(request => request.path.includes("jobs"))).toBe(false);
  });

  test("--wait fails when a group fails or goes back to review, and still prints the rest", async () => {
    const groups: Group[] = [videoGroup, tied, { ...tied, id: 22, position: 6 }];
    const { resolve } = await cove(groups, { resolve: () => {
      groups[0] = { ...videoGroup, status: "resolved", resolvedAt: "2026-07-01T11:00:00Z", removedVideoCount: 1, error: "1 file(s) could not be deleted from disk and will be retried." };
      groups[1] = { ...tied, status: "failed", error: "The video to keep no longer exists." };
      return json({ queuedGroupCount: 3, jobId: "job-7" }, 202);
    } });
    const result = await resolve("--all", ...REMOVE, "--yes", "--wait", "--no-color");
    expect(result.exitCode).not.toBe(0);
    expect(result.stdout).toMatch(/Resolved +1 of 3 groups/);
    expect(result.stdout).toContain("Warning: group 12: 1 file(s) could not be deleted");
    expect(result.stdout).toContain("Error: group 15: The video to keep no longer exists.");
    expect(result.stdout).toContain("Error: group 22: is still to review");
    expect(result.stderr).toContain("2 of 3 groups were not resolved");
  });

  test("--wait reports a group that failed with one copy left, which Cove lists as resolved, and copies already gone", async () => {
    const groups: Group[] = [videoGroup, { ...tied, videos: [...(tied.videos as unknown[]), video(203, "Pier", [file(9203, "/media/videos/c/pier.mp4", { size: 1_048_576 })], 9203)] }];
    const { resolve } = await cove(groups, { resolve: () => {
      groups[0] = { ...videoGroup, status: "resolved", resolvedAt: null, videos: [videoGroup.videos[1]], error: "No video in this group is marked to keep." };
      groups[1] = { ...tied };
      return json({ queuedGroupCount: 2, jobId: "job-7" }, 202);
    } });
    const args = ["--group", "12", "--group", "15", ...REMOVE, "--yes", "--wait"];
    const result = await resolve(...args, "--no-color");
    expect(result.exitCode).not.toBe(0);
    expect(result.stdout).toMatch(/Resolved +0 of 2 groups/);
    expect(result.stdout).toContain("Error: group 12: No video in this group is marked to keep.");
    expect(result.stdout).toContain("Error: group 15: is still to review. Cove did not finish it, or somebody changed it before it was queued. Already gone: 1 video.");
  });

  test("--wait survives a failed poll, but not a server that stays away", async () => {
    for (const [failures, succeeds] of [[2, true], [99, false]] as const) {
      const groups: Group[] = [videoGroup];
      let queued = false, failed = 0;
      const { resolve } = await cove(groups, {
        resolve: () => { queued = true; return json({ queuedGroupCount: 1, jobId: "job-7" }, 202); },
        routes: { [GROUPS]: () => queued && failed++ < failures ? json({ title: "Unavailable" }, 503) : json(page([queued ? { ...videoGroup, status: "resolved", resolvedAt: "2026-07-01T11:00:00Z", removedVideoCount: 1 } : videoGroup])) },
      });
      const result = await resolve("--group", "12", ...REMOVE, "--yes", "--wait", "--interval", "1", "--json");
      expect(result.exitCode === 0).toBe(succeeds);
      if (!succeeds) expect(result.stderr).toContain("Cove may still be resolving the groups");
    }
  }, 15_000);

  test("fails when Cove queued nothing, and offers no command to cancel another job", async () => {
    const { resolve } = await cove([videoGroup], { resolve: () => json({ queuedGroupCount: 0, jobId: "job-5" }, 202) });
    const result = await resolve("--group", "12", ...REMOVE, "--yes", "--no-color");
    expect(result.exitCode).not.toBe(0);
    expect(result.stdout).toBe("");
    expect(result.stderr).toContain("queued none of the groups");
  });

  test("names and waits for more groups than one request can hold", async () => {
    const groups = Array.from({ length: 120 }, (_, index): Group => ({ ...videoGroup, id: 100 + index, position: index }));
    const { resolve, sent } = await cove(groups, { resolve: () => {
      groups.forEach((group, index) => { groups[index] = index === 110 ? { ...group, status: "ignored" } : { ...group, status: "resolved", resolvedAt: "2026-07-01T11:00:00Z", removedVideoCount: 1 }; });
      return json({ queuedGroupCount: 119, jobId: "job-7" }, 202);
    } });
    const ids = groups.map(group => group.id);
    const result = await resolve(...ids.flatMap(id => ["--group", String(id)]), ...REMOVE, "--yes", "--wait", "--json");
    expect(sent()).toMatchObject([{ groupIds: ids }]);
    const finished = JSON.parse(result.stdout);
    expect(finished).toMatchObject({ resolvedGroupCount: 119, unresolvedGroupCount: 1 });
    expect(finished.results.map((item: { id: number }) => item.id)).toEqual(ids);
    expect(result.exitCode).not.toBe(0);
  });

  test("explains a refusal, and warns that groups may be queued after a lost answer", async () => {
    const refused = await cove([videoGroup], { resolve: () => new Response(null, { status: 403 }) });
    expect(errorOf((await refused.resolve("--group", "12", ...MERGE, "--yes", "--json")).stderr).message).toContain("videos.delete and videos.write");
    const named = await cove([videoGroup], { resolve: () => json({ code: "FORBIDDEN", missing: ["videos.delete"] }, 403) });
    expect(errorOf((await named.resolve("--group", "12", ...REMOVE, "--yes", "--json")).stderr).message).toBe("Not permitted (missing: videos.delete).");
    const conflict = await cove([videoGroup], { resolve: () => json("None of the selected groups have a video marked for removal.", 400) });
    expect((await conflict.resolve("--group", "12", ...REMOVE, "--yes", "--json")).exitCode).not.toBe(0);
    const proxy = await cove([videoGroup], { resolve: () => new Response("<html>Forbidden</html>", { status: 403, headers: { "content-type": "text/html" } }) });
    expect(errorOf((await proxy.resolve("--group", "12", ...REMOVE, "--yes", "--json")).stderr).message).not.toContain("may be queued");
    for (const answer of [() => new Response("<html>Bad gateway</html>", { status: 502, headers: { "content-type": "text/html" } }), () => json({ title: "Gateway timeout" }, 504)]) {
      const lost = await cove([videoGroup], { resolve: answer });
      const error = errorOf((await lost.resolve("--group", "12", ...REMOVE, "--yes", "--json")).stderr);
      expect(error.message).toContain("The groups may be queued");
      expect(error.details).toEqual({ searchId: SEARCH, groupIds: [12] });
    }
  });
});
