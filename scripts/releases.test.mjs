import { test } from "node:test";
import assert from "node:assert/strict";
import { execFileSync } from "node:child_process";
import { fileURLToPath } from "node:url";

const check = (tag) =>
  execFileSync(
    process.execPath,
    [fileURLToPath(new URL("./releases.mjs", import.meta.url)), "check", tag],
    { encoding: "utf8", stdio: "pipe" },
  );

test("index matches articles and the release body works outside Cove", () => {
  const notes = check("v1.9.0");
  assert.match(notes, /Duplicate Finder/);
  assert.match(notes, /docs\/releases\/1\.9\.0\.md/);
  assert.doesNotMatch(notes, /#try-|assets\//);
  assert.throws(() => check("v0.0.0"), /Missing release article/);
});

import { checkPending } from "./releases.mjs";
test("tag preflight identifies unresolved upgrade or security notes", () => {
  checkPending(["optional.md"]);
  assert.throws(() => checkPending(["optional.md", "upgrade.required.md"]), /upgrade.required.md/);
});

import { cpSync, existsSync, mkdtempSync, readFileSync, rmSync, writeFileSync } from "node:fs";
import { tmpdir } from "node:os";
import { join } from "node:path";
test("a draft stays out of publication until explicitly finalized", (t) => {
  const root = mkdtempSync(join(tmpdir(), "cove-release-"));
  t.after(() => rmSync(root, { recursive: true, force: true }));
  for (const path of [
    "scripts/releases.mjs",
    "ui/src/data/documentActions.ts",
    "ui/src/data/releaseFormat.ts",
    "docs/releases/archive.md",
  ]) {
    cpSync(new URL("../" + path, import.meta.url), join(root, path));
  }
  const run = (...args) =>
    execFileSync(process.execPath, [join(root, "scripts/releases.mjs"), ...args], {
      encoding: "utf8",
      stdio: "pipe",
    });
  const draft = join(root, "docs/releases/next.md");
  const index = join(root, "CHANGELOG.md");
  const sha = "a".repeat(40);
  writeFileSync(
    draft,
    "# Cove next | " + sha + "\n\nPreview summary\n\n## Feature\n\n[Browse](#try-videos)\n",
  );
  run("write");
  assert.doesNotMatch(readFileSync(index, "utf8"), /Preview summary|next/);
  assert.throws(() => run("preflight", "v2.0.0"), /Finalize next/);
  for (const tag of ["v01.2.3", "v1.2.3-dev.1", "v1.2.3-rc..2", "v1.2.3-rc.01"]) {
    assert.throws(() => run("finalize", tag, "2027-02-03"), /Invalid release tag/);
    assert.equal(existsSync(draft), true);
  }
  assert.throws(() => run("finalize", "v2.0.0", "2027-02-30"), /Invalid release/);
  assert.equal(existsSync(draft), true);
  run("finalize", "v2.0.0", "2027-02-03");
  assert.equal(existsSync(draft), false);
  assert.match(readFileSync(index, "utf8"), /Preview summary/);
  assert.doesNotMatch(readFileSync(join(root, "docs/releases/2.0.0.md"), "utf8"), new RegExp(sha));
  assert.match(run("preflight", "v2.0.0"), /In Cove/);
});
