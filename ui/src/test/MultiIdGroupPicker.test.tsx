import { render, screen } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { describe, expect, it, vi } from "vitest";
import { MultiIdEditor } from "../components/MultiIdFilterEditor";
import { AUDIO_CRITERIA, VIDEO_CRITERIA } from "../components/filterCriteriaCatalogs";
import type { GroupFilterHost } from "../utils/groupFilterSupport";

const { groupsFind } = vi.hoisted(() => ({ groupsFind: vi.fn() }));

vi.mock("../api/client", async (importOriginal) => {
  const actual = await importOriginal<typeof import("../api/client")>();
  return { ...actual, groups: { ...actual.groups, find: groupsFind } };
});

const GROUPS = [
  { id: 1, name: "Road Trip", kind: "static" },
  {
    id: 2,
    name: "Save for Later",
    kind: "dynamic",
    querySourceKey: "save-for-later",
    allowedHostTypes: ["video", "audio", "text"],
  },
  {
    id: 3,
    name: "Continue Watching",
    kind: "dynamic",
    querySourceKey: "continue-watching",
    allowedHostTypes: ["video", "audio", "segment"],
  },
  { id: 4, name: "Long Videos", kind: "dynamic", querySourceKey: "filter", allowedHostTypes: ["video"] },
];

async function renderPicker(groupFilterHost: GroupFilterHost) {
  groupsFind.mockResolvedValue({ items: GROUPS, totalCount: GROUPS.length });
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <MultiIdEditor
        entityType="groups"
        modifiers={["INCLUDES", "EXCLUDES"]}
        onChange={() => {}}
        groupFilterHost={groupFilterHost}
      />
    </QueryClientProvider>,
  );
  await screen.findByText("Road Trip");
}

describe("Groups filter picker", () => {
  it("offers every group kind a video list can filter by", async () => {
    await renderPicker("video");

    for (const name of ["Save for Later", "Continue Watching", "Long Videos"])
      expect(screen.getByText(name)).toBeInTheDocument();
  });

  it("hides dynamic groups a text list cannot filter by", async () => {
    await renderPicker("text");

    expect(screen.getByText("Save for Later")).toBeInTheDocument();
    expect(screen.queryByText("Continue Watching")).not.toBeInTheDocument();
    expect(screen.queryByText("Long Videos")).not.toBeInTheDocument();
  });

  it("is told which items each list's Groups criterion matches", () => {
    expect(VIDEO_CRITERIA.find((criterion) => criterion.id === "groups")?.groupFilterHost).toBe("video");
    expect(AUDIO_CRITERIA.find((criterion) => criterion.id === "groups")?.groupFilterHost).toBe("audio");
  });
});
