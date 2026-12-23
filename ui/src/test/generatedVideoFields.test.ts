import { beforeEach, describe, expect, it, vi } from "vitest";
import { system } from "../api/client";
import type { Video, VideoCreate } from "../api/types";
import { createFromUrlWithOptionalDownload } from "../utils/createFromUrlDownload";
import { buildSubVideoCreate } from "../utils/subVideoCreation";

vi.mock("../api/client", () => ({ system: { matchDownloaders: vi.fn(), startDownload: vi.fn() } }));

const url = "https://example.com/watch/1";

beforeEach(() => {
  vi.mocked(system.matchDownloaders).mockResolvedValue([
    {
      downloaderId: "example",
      supportedEntity: "Video",
      label: "Example site",
      normalizedUrl: url,
      qualityOptions: [],
    },
  ] as never);
});

describe("values the person did not enter", () => {
  it("marks the title of a sub-video, which is named after its segment", () => {
    const video = { id: 1, title: "Parent", tags: [], performers: [], galleries: [], groups: [], urls: [] };
    const data = buildSubVideoCreate(video as unknown as Video, { startSec: 1, endSec: 2 }, { title: "Interview" });
    expect(data).toMatchObject({ title: "Interview", generatedFields: ["title"] });
  });

  it.each([
    [undefined, "Example site", ["title"]],
    ["My title", "My title", undefined],
  ])("marks a downloader's title only when none was typed (%s)", async (typed, title, generatedFields) => {
    const create = vi.fn(async (_data: VideoCreate) => ({ id: 5 }));
    await createFromUrlWithOptionalDownload({
      requestedUrl: url,
      data: { title: typed } as VideoCreate,
      entity: "Video",
      downloadMode: "now",
      create,
    });
    expect(create.mock.calls[0][0].title).toBe(title);
    expect(create.mock.calls[0][0].generatedFields).toEqual(generatedFields);
  });
});
