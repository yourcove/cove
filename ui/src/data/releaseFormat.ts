import { documentAction } from "./documentActions.ts";

export function parseRelease(raw: string) {
  const text = raw.replaceAll("\r\n", "\n").trim();
  const header = /^# Cove (\d+\.\d+\.\d+(?:-[\w.-]+)?) \| (\d{4}-\d\d-\d\d)\n\n([^\n]+)(?:\n|$)/.exec(text);
  if (
    !header ||
    !Number.isFinite(Date.parse(header[2])) ||
    new Date(header[2]).toISOString().slice(0, 10) !== header[2]
  )
    throw Error("Invalid release heading, date or summary");
  const [, version, date, summary] = header;
  const [body, details = "", extra] = text.slice(header[0].length).split(/^## Detailed changelog\s*$/m);
  if (extra !== undefined) throw Error("Repeated detailed changelog");
  for (const [, id] of text.matchAll(/\]\(#try-([^)]*)\)/g))
    if (!documentAction(id, () => true)) throw Error("Unknown example " + id);
  const highlights = Array.from(body.matchAll(/^## (.+)$/gm), (m) => m[1])
    .filter((h) => !/^(Security|Upgrade|Breaking)/i.test(h))
    .slice(0, 3);
  return { version, date, summary, body: body.trim(), details: details.trim(), highlights };
}
export function releaseHistory(articles: string[], archive: string) {
  const history = articles.map(parseRelease);
  for (const section of archive.trim().split(/(?=^## \[)/m)) {
    const match = /^## \[([\d.]+)\] - ([\d-]+)\s*/.exec(section);
    if (!match) throw Error("Invalid archive heading");
    history.push({
      version: match[1],
      date: match[2],
      summary: "",
      body: section.slice(match[0].length),
      details: "",
      highlights: [],
    });
  }
  if (new Set(history.map((r) => r.version)).size !== history.length) throw Error("Duplicate release");
  return history.sort(
    (a, b) =>
      b.version.split("-")[0].localeCompare(a.version.split("-")[0], "en", { numeric: true }) ||
      Number(a.version.includes("-")) - Number(b.version.includes("-")) ||
      b.version.localeCompare(a.version, "en", { numeric: true }),
  );
}
