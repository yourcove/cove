import { expect, test } from "bun:test";
import { json, runCli, useTestResources } from "./helpers";

const resources = useTestResources();
const httpWarning = "warning: credentials will be sent over plain HTTP.\n";
const names = ["save-for-later", "bookmarks"];
const saved = [
  { hostType: "video", hostId: 42, createdAt: "2026-07-02T10:00:00.0000000Z" },
  { hostType: "performer", hostId: 7, createdAt: "2026-07-01T10:00:00.0000000Z" },
];

async function runBoth(args: string[], respond: () => Response) {
  const requests: string[] = [];
  const { url } = resources.startServer(request => {
    const { pathname, search } = new URL(request.url);
    requests.push(`${request.method} ${pathname}${search}`);
    return respond();
  });
  const results = [];
  for (const name of names) {
    results.push(await runCli([name, ...args], { env: await resources.cliEnvironment({ server: url, token: "secret" }) }));
  }
  return { requests, results };
}

test("save-for-later lists the current user's bookmark records, and bookmarks gives the same result", async () => {
  const expected = [
    { args: ["list"], stdout: `Items saved for later\n${JSON.stringify(saved, null, 2)}\n`, stderr: httpWarning },
    { args: ["list", "--json"], stdout: `${JSON.stringify(saved, null, 2)}\n`, stderr: "" },
    { args: ["list", "--output", "jsonl"], stdout: saved.map(item => `${JSON.stringify(item)}\n`).join(""), stderr: "" },
  ];
  for (const { args, stdout, stderr } of expected) {
    const { requests, results } = await runBoth(args, () => json(saved));
    for (const result of results) expect(result).toEqual({ stdout, stderr, exitCode: 0 });
    expect(requests).toEqual(["GET /api/me/bookmarks", "GET /api/me/bookmarks"]);
  }

  const { requests } = await runBoth(["list", "--param", "example=1"], () => json(saved));
  expect(requests).toEqual(["GET /api/me/bookmarks?example=1", "GET /api/me/bookmarks?example=1"]);

  const empty = await runBoth(["list"], () => json([]));
  for (const result of empty.results) expect(result).toEqual({ stdout: "No items saved for later\n", stderr: httpWarning, exitCode: 0 });
});

test("save-for-later and bookmarks fail the same way", async () => {
  const { results: [primary, alias] } = await runBoth(["list", "--json"], () => json({ code: "FORBIDDEN", missing: [] }, 403));
  expect(primary!.exitCode).not.toBe(0);
  expect(alias).toEqual(primary!);

  const { requests, results: [unknown, aliasUnknown] } = await runBoth(["show", "42"], () => json(saved));
  expect(unknown!.exitCode).toBe(2);
  expect(aliasUnknown!.exitCode).toBe(2);
  expect(requests).toEqual([]);
});

test("help lists save-for-later with the account commands and shows the bookmarks alias", async () => {
  const root = await runCli(["--help"]);
  const catalog = root.stdout.slice(root.stdout.indexOf("Catalog:"), root.stdout.indexOf("Account:"));
  const account = root.stdout.slice(root.stdout.indexOf("Account:"), root.stdout.indexOf("Help:"));
  expect(account).toContain("  save-for-later|bookmarks ");
  expect(catalog).not.toContain("bookmarks");
  expect(catalog).not.toContain("save-for-later");

  const help = await Promise.all(names.flatMap(name => [runCli(["help", name]), runCli([name, "--help"])]));
  for (const result of help) {
    expect(result).toEqual(help[0]!);
    expect(result.exitCode).toBe(0);
    expect(result.stdout).toContain("Usage: cove-cli save-for-later|bookmarks");
  }
});
