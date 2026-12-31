import {
  readFileSync,
  readdirSync,
  writeFileSync,
  mkdirSync,
  existsSync,
  unlinkSync,
} from "node:fs";
import { resolve } from "node:path";
import { fileURLToPath } from "node:url";
import { releaseHistory, parseRelease, parseDraft } from "../ui/src/data/releaseFormat.ts";

const root = fileURLToPath(new URL("../", import.meta.url));
const dir = resolve(root, "docs/releases");
const read = (file) => readFileSync(resolve(dir, file), "utf8");
const files = readdirSync(dir).filter(
  (name) => name.endsWith(".md") && name !== "archive.md" && name !== "next.md",
);
function validateAssets(raw) {
  for (const [, asset] of raw.matchAll(/!\[.*?\]\((.*?)\)/g)) {
    if (
      !/^\.\.\/feature-guides\/assets\/[\w-]+\.(png|webp)$/.test(asset) ||
      !existsSync(resolve(dir, asset))
    )
      throw Error("Invalid screenshot " + asset);
  }
  return raw;
}
const draftPath = resolve(dir, "next.md");
const draft = existsSync(draftPath) ? parseDraft(validateAssets(read("next.md"))) : undefined;
const articles = files.map((file) => {
  const raw = validateAssets(read(file));
  if (parseRelease(raw).version + ".md" !== file) throw Error("Version mismatch " + file);
  return raw;
});
const history = releaseHistory(articles, read("archive.md"));
const curated = history.filter((r) => r.summary);
const url = (r) => "https://yourcove.net/docs/releases/" + r.version.replaceAll(".", "-") + "/";
function changelog(entries) {
  return (
    [
      "# Changelog",
      ...entries.map(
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
    ].join("\n\n") + "\n"
  );
}
const index = changelog(curated);

function portable(body) {
  return body.replace(/\[([^\]]+)\]\(#try-[\w-]+\)/g, "**In Cove — $1**");
}

export function buildReleaseDocs(preview = false) {
  const out = resolve(root, "docs-site/src/content/docs/docs/releases");
  mkdirSync(out, { recursive: true });
  const showDraft = preview && draft;
  const entries = showDraft ? [draft, ...curated] : curated;
  const draftPage = resolve(out, "next.md");
  if (!showDraft && existsSync(draftPage)) unlinkSync(draftPage);
  const title = (r) => (r.version === "next" ? "Upcoming release (preview)" : "Cove " + r.version);
  for (const r of entries) {
    const article = portable(r.body).replaceAll(
      "](../feature-guides/assets/",
      "](../../../../../../docs/feature-guides/assets/",
    );
    const details = r.details ? "\n\n## Detailed changelog\n\n" + portable(r.details) : "";
    writeFileSync(
      resolve(out, r.version.replaceAll(".", "-") + ".md"),
      "---\ntitle: " +
        title(r) +
        "\ndescription: " +
        JSON.stringify(r.summary) +
        "\n---\n\n" +
        (r.date || "**In development.** Features may change before release.") +
        "\n\n" +
        r.summary +
        "\n\n" +
        article +
        details +
        "\n",
    );
  }
  return entries.map((r) => ({ label: title(r), link: new URL(url(r)).pathname }));
}

export function checkPending(names) {
  const required = names.filter((name) => name.endsWith(".required.md"));
  if (required.length)
    throw Error("Resolve required release notes before tagging: " + required.join(", "));
}

// Match the tag gate in .github/workflows/release.yml before changing any files.
function validateTag(tag) {
  const match =
    /^v(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)\.(?:0|[1-9]\d*)(?:-([0-9A-Za-z-]+(?:\.[0-9A-Za-z-]+)*))?$/.exec(
      tag,
    );
  const identifiers = match?.[1]?.split(".") ?? [];
  if (!match || identifiers[0] === "dev" || identifiers.some((id) => /^0\d+$/.test(id)))
    throw Error("Invalid release tag: " + tag);
}

function promoteDraft(raw, tag, date) {
  parseDraft(raw);
  if (!/^\d{4}-\d{2}-\d{2}$/.test(date)) throw Error("Expected YYYY-MM-DD");
  const article = raw.replace(/^# Cove next .+/, "# Cove " + tag.slice(1) + " | " + date);
  parseRelease(article);
  return article;
}

if (process.argv[1] && resolve(process.argv[1]) === fileURLToPath(import.meta.url)) {
  const [, , command, tag] = process.argv;
  const path = resolve(root, "CHANGELOG.md");
  const pending = resolve(root, "releases/pending");
  if (command === "finalize" || command === "preflight") {
    validateTag(tag);
    if (existsSync(pending)) checkPending(readdirSync(pending));
  }
  if (command === "finalize") {
    const raw = promoteDraft(read("next.md"), tag, process.argv[4]);
    const updated = releaseHistory([...articles, raw], read("archive.md")).filter((r) => r.summary);
    writeFileSync(resolve(dir, tag.slice(1) + ".md"), raw, { flag: "wx" });
    writeFileSync(path, changelog(updated));
    unlinkSync(draftPath);
  } else if (command === "write") writeFileSync(path, index);
  else if (!["check", "preflight"].includes(command) || readFileSync(path, "utf8") !== index)
    throw Error("Run node scripts/releases.mjs write");
  if (command === "preflight" && draft) throw Error("Finalize next.md before tagging");
  if (tag && command !== "finalize") {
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
