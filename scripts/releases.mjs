import { readFileSync, readdirSync, writeFileSync, mkdirSync, existsSync } from "node:fs";
import { resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { releaseHistory, parseRelease } from "../ui/src/data/releaseFormat.ts";

const root = fileURLToPath(new URL("../", import.meta.url));
const dir = resolve(root, "docs/releases");
const read = (file) => readFileSync(resolve(dir, file), "utf8");
const files = readdirSync(dir).filter((name) => name.endsWith(".md") && name !== "archive.md");
const articles = files.map((file) => {
  const raw = read(file);
  if (parseRelease(raw).version + ".md" !== file) throw Error("Version mismatch " + file);
  for (const [, asset] of raw.matchAll(/!\[.*?\]\((.*?)\)/g)) {
    if (
      !/^\.\.\/feature-guides\/assets\/[\w-]+\.(png|webp)$/.test(asset) ||
      !existsSync(resolve(dir, asset))
    )
      throw Error("Invalid screenshot " + asset);
  }
  return raw;
});
const history = releaseHistory(articles, read("archive.md"));
const curated = history.filter((r) => r.summary);
const url = (r) => "https://yourcove.net/docs/releases/" + r.version.replaceAll(".", "-") + "/";
const index =
  [
    "# Changelog",
    ...curated.map(
      (r) =>
        "## [" +
        r.version +
        "] - " +
        r.date +
        "\n\n" +
        r.summary +
        "\n\n[Read release notes](" +
        url(r) +
        ")",
    ),
    "[Earlier releases](docs/releases/archive.md)",
  ].join("\n\n") + "\n";

function portable(body) {
  return body.replace(/\[([^\]]+)\]\(#try-[\w-]+\)/g, "**In Cove — $1**");
}

export function buildReleaseDocs() {
  const out = resolve(root, "docs-site/src/content/docs/docs/releases");
  mkdirSync(out, { recursive: true });
  for (const r of curated) {
    const article = portable(r.body).replaceAll(
      "](../feature-guides/assets/",
      "](../../../../../../docs/feature-guides/assets/",
    );
    const details = r.details ? "\n\n## Detailed changelog\n\n" + portable(r.details) : "";
    writeFileSync(
      resolve(out, r.version.replaceAll(".", "-") + ".md"),
      "---\ntitle: Cove " +
        r.version +
        "\ndescription: " +
        JSON.stringify(r.summary) +
        "\n---\n\n" +
        r.date +
        "\n\n" +
        r.summary +
        "\n\n" +
        article +
        details +
        "\n",
    );
  }
  return curated.map((r) => ({ label: "Cove " + r.version, link: new URL(url(r)).pathname }));
}

export function checkPending(names) {
  const required = names.filter((name) => name.endsWith(".required.md"));
  if (required.length)
    throw Error("Resolve required release notes before tagging: " + required.join(", "));
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const [, , command, tag] = process.argv;
  const path = resolve(root, "CHANGELOG.md");
  if (command === "write") writeFileSync(path, index);
  else if (!["check", "preflight"].includes(command) || readFileSync(path, "utf8") !== index)
    throw Error("Run node scripts/releases.mjs write");
  if (tag) {
    const pending = resolve(root, "releases/pending");
    if (command === "preflight" && existsSync(pending)) checkPending(readdirSync(pending));
    const r = curated.find((r) => "v" + r.version === tag);
    if (!r) throw Error("Missing release article for " + tag);
    console.log(
      r.summary +
        "\n\n" +
        portable(r.body).replace(/!\[.*?\]\(\.\.\/feature-guides\/assets\/.*?\)/g, "") +
        "\n\n[Illustrated release notes and detailed changes](" +
        "https://github.com/yourcove/cove/blob/" +
        tag +
        "/docs/releases/" +
        r.version +
        ".md)",
    );
  }
}
