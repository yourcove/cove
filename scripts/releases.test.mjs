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
