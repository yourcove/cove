import { render, screen, renderHook } from "@testing-library/react";
import { describe, it, expect, vi } from "vitest";
import { parseDraft, parseRelease, releaseHistory } from "../data/releaseFormat";
import { documentAction } from "../data/documentActions";
import { releases, releaseUrl, visibleReleases } from "../data/changelog";
import ReleasePage, { ReleaseMarkdown } from "../pages/ReleasePage";
import { useListUrlState } from "../hooks/useListUrlState";

const config = vi.hoisted(() => vi.fn(() => ({ status: { version: "1.9.0" } })));
vi.mock("../state/AppConfigContext", () => ({ useAppConfig: config }));
vi.mock("../auth/AuthContext", () => ({ useAuth: () => ({ hasPermission: (key: string) => key === "videos.read" }) }));

describe("Release articles", () => {
  const sample = "# Cove 1.10.0 | 2026-12-29\n\nSummary\n\n## Feature\n\nTry it\n\n## Detailed changelog\n\n- Change";
  it("splits optional sections and sorts numeric versions", () => {
    expect(parseRelease(sample)).toMatchObject({ highlights: ["Feature"], details: "- Change", summary: "Summary" });
    expect(releaseHistory([sample], "## [1.9.0] - 2026-12-20\n\n- Old")[0].version).toBe("1.10.0");
    expect(() => parseRelease(sample.replace("12-29", "02-30"))).toThrow(/Invalid release/);
    expect(() => parseRelease(sample + " [run](#try-missing)")).toThrow(/Unknown example/);
  });
  it("shows a separate upcoming article only for development and nightly versions", () => {
    const sha = "a".repeat(40);
    const source = sample.replace("1.10.0 | 2026-12-29", "next | " + sha);
    const draft = parseDraft(source);
    expect(draft.reviewedThrough).toBe(sha);
    expect(() => parseDraft(source.replace(sha, "HEAD"))).toThrow(/Invalid draft/);
    expect(() => parseRelease(source)).toThrow(/Invalid release/);
    expect(visibleReleases("1.9.1-dev.367", draft)[0]).toBe(draft);
    for (const build of [undefined, "1.9.1", "1.9.1-rc.1"]) expect(visibleReleases(build, draft)).toBe(releases);
    history.replaceState(null, "", releaseUrl("next"));
    render(<ReleasePage />);
    expect(screen.getByText(/Release unavailable/)).toBeTruthy();
  });
  it("opens the bundled draft on development builds when present", () => {
    const files = import.meta.glob("../../../docs/releases/*.md");
    const hasDraft = Object.keys(files).some((path) => path.endsWith("/next.md"));
    config.mockReturnValueOnce({ status: { version: "1.9.1-dev.1" } });
    history.replaceState(null, "", "/releases");
    render(<ReleasePage />);
    expect(screen.getByRole("heading", { level: 1 }).textContent).toBe(
      hasDraft ? "Upcoming release" : "Cove " + releases[0].version,
    );
  });
  it("requires access to every part of related examples", () => {
    expect(documentAction("unlinked-performers", (key) => key === "performers.read")).toBeUndefined();
    expect(documentAction("group-photos", (key) => key === "images.read")).toBeUndefined();
    expect(documentAction("gallery-gaps", (key) => key !== "galleries.read")).toBeUndefined();
    const url = new URL(
      documentAction("unlinked-performers", () => true)!,
      location.origin,
    );
    expect(JSON.parse(url.searchParams.get("filters")!)).toEqual({
      faceCountCriterion: { modifier: "EQUALS", value: 0 },
    });
  });
  it("renders the archive and handles missing versions", () => {
    history.replaceState(null, "", releaseUrl("1.6.1"));
    expect(location.pathname).toBe("/releases");
    const { rerender } = render(<ReleasePage />);
    expect(screen.getByRole("heading", { level: 1 }).textContent).toBe("Cove 1.6.1");
    expect(releases.find((r) => r.version === "1.6.1")?.body).toContain("- ");
    history.replaceState(null, "", releaseUrl("missing"));
    rerender(<ReleasePage />);
    expect(screen.getByText(/Release unavailable/)).toBeTruthy();
  });
  it("allows only registered, authorized examples and local images", () => {
    render(
      <ReleaseMarkdown
        text={
          "[search](#try-large) [blocked](#try-duplicates) [x](javascript:alert) [nav](/settings) ![remote](https://example.com/photo) <script>alert()</script>"
        }
      />,
    );
    expect(screen.getAllByRole("link")).toHaveLength(1);
    expect(screen.queryByRole("img")).toBeNull();
    expect(document.querySelector("script")).toBeNull();
    expect(documentAction("constructor", () => true)).toBeUndefined();
    expect(documentAction("duplicates", () => true)).toBe("/duplicates");
  });
  it.each([
    ["linked-faces", "/faces", { linkedCriterion: { value: true } }],
    ["below-confidence", "/videos", { researchOutcomeCriterion: { value: "BelowThreshold", modifier: "EQUALS" } }],
  ] as const)("opens %s with a temporary filter", (id, path, filters) => {
    expect(documentAction(id, () => false)).toBeUndefined();
    const url = new URL(
      documentAction(id, () => true)!,
      location.origin,
    );
    expect(url.pathname).toBe(path);
    expect(JSON.parse(url.searchParams.get("filters")!)).toEqual(filters);
  });
  it("requires three distinct performers and a favorite woman in the video example", () => {
    for (const permission of ["videos.read", "performers.read"]) {
      expect(documentAction("favorite-trio", (key) => key === permission)).toBeUndefined();
    }
    const url = documentAction("favorite-trio", (key) => ["videos.read", "performers.read"].includes(key));
    expect(url).toMatch(/^\/videos\?/);
    history.replaceState(null, "", url);
    const { result } = renderHook(() =>
      useListUrlState({
        resetKey: "videos",
        defaultFilter: { page: 4, q: "saved search" },
        defaultDisplayMode: "grid",
        allowedDisplayModes: ["grid"],
      }),
    );
    expect(result.current.filter).toMatchObject({ page: 1, q: "" });
    const woman = { modifier: "MATCHES_REGEX", value: "^(?:Female)$", _selectedValues: ["Female"] };
    const man = { modifier: "MATCHES_REGEX", value: "^(?:Male)$", _selectedValues: ["Male"] };
    const related = (objectFilter: Record<string, unknown>) => ({
      filter: { performerFilterCriterion: { objectFilter } },
    });
    expect(result.current.objectFilter).toEqual({
      _filterExpression: {
        operator: "AND",
        children: [
          { filter: { performerCountCriterion: { modifier: "EQUALS", value: 3 } } },
          {
            group: {
              operator: "AND",
              relatedScope: { filterKey: "performerFilterCriterion", matchMode: "distinct" },
              children: [
                related({ genderCriterion: woman, favoriteCriterion: { value: true } }),
                related({ genderCriterion: woman }),
                related({ genderCriterion: man }),
              ],
            },
          },
        ],
      },
    });
  });
  it("opens waiting matches in the Research view with read access", () => {
    expect(documentAction("waiting-research", () => false)).toBeUndefined();
    const url = new URL(
      documentAction("waiting-research", (key) => key === "videos.read")!,
      location.origin,
    );
    expect(url.pathname).toBe("/videos");
    expect(url.searchParams.get("view")).toBe("research");
    expect(JSON.parse(url.searchParams.get("filters")!)).toEqual({ researchWaitingCriterion: { value: true } });
  });
  it("limits settings and guide examples to the relevant permissions", () => {
    expect(documentAction("scanning", (key) => key === "system.read")).toBeUndefined();
    expect(documentAction("scanning", (key) => key === "system.settings.write")).toBe("/settings/library/scanning");
    expect(documentAction("maintenance", (key) => key === "system.read")).toBeUndefined();
    expect(documentAction("updates", (key) => key === "system.update")).toBe("/settings/system-info/updates");
    expect(documentAction("matching-guide", () => false)).toBeUndefined();
    expect(documentAction("images", () => false)).toBeUndefined();
  });
  it.each(["large", "wall", "production"])("reads %s through real list state", (id) => {
    history.replaceState(
      null,
      "",
      documentAction(id, () => true),
    );
    const { result } = renderHook(() =>
      useListUrlState({
        resetKey: "videos",
        defaultFilter: { page: 1 },
        defaultDisplayMode: "grid",
        allowedDisplayModes: ["grid", "wall", "list"],
      }),
    );
    expect(result.current.displayMode).toBe(id === "production" ? "list" : id === "wall" ? "wall" : "grid");
    expect(result.current.filter.sort).toBe(id === "production" ? "production_date" : undefined);
    expect(result.current.filter.direction).toBe(id === "production" ? "desc" : undefined);
    expect(result.current.objectFilter).toEqual(
      id === "large" ? { fileSizeCriterion: { modifier: "GREATER_THAN", value: 2147483648 } } : {},
    );
  });
});
