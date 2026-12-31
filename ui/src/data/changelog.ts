import archive from "../../../docs/releases/archive.md?raw";
import { releaseHistory } from "./releaseFormat";
const articles = import.meta.glob<string>("../../../docs/releases/[0-9]*.md", {
  eager: true,
  query: "?raw",
  import: "default",
});
export const releases = releaseHistory(Object.values(articles), archive);

// ASP.NET's SPA fallback treats dotted final path segments as files.
export function releaseUrl(version: string) {
  return "/releases?" + new URLSearchParams({ version });
}
