import { parseDraft, releaseHistory } from "./releaseFormat";
const articles = import.meta.glob<string>("../../../docs/releases/*.md", {
  eager: true,
  query: "?raw",
  import: "default",
});
const {
  "../../../docs/releases/archive.md": archive,
  "../../../docs/releases/next.md": rawDraft,
  ...published
} = articles;
export const releases = releaseHistory(Object.values(published), archive);

// ASP.NET's SPA fallback treats dotted final path segments as files.
export function releaseUrl(version: string) {
  return "/releases?" + new URLSearchParams({ version });
}

const draft = rawDraft === undefined ? undefined : parseDraft(rawDraft);

// Both local builds and nightly.yml use the next patch number with a -dev.N suffix.
export function visibleReleases(build?: string, preview = draft) {
  return preview && build && /^\d+\.\d+\.\d+-dev\.\d+$/.test(build) ? [preview, ...releases] : releases;
}
export function releaseTitle(version: string) {
  return version === "next" ? "Upcoming release" : "Cove " + version;
}
