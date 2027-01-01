import { afterEach, describe, expect, it, vi } from "vitest";
import { tagApplications } from "../api/client";
import { syncPerformerContextTags } from "../components/PerformerContextTags";
import type { TagApplication } from "../api/types";

function respond(status: number) {
  const fetchMock = vi.fn(async (..._args: unknown[]) => new Response(status === 204 ? null : "{}", { status }));
  vi.stubGlobal("fetch", fetchMock);
  return fetchMock;
}

const occurrence = { id: 5, contextType: "performer", contextId: 1, tag: { id: 10 } } as TagApplication;

describe("removing a performer occurrence tag", () => {
  afterEach(() => vi.unstubAllGlobals());

  it("succeeds when saving the item already removed the tag from the performer", async () => {
    const fetchMock = respond(404);
    await expect(syncPerformerContextTags("video", 1, [occurrence], { 1: [] }, [1])).resolves.toBeUndefined();
    expect(String(fetchMock.mock.calls[0][0])).toContain("/tagapplications/5");
  });

  it("still reports other failures", async () => {
    respond(403);
    await expect(tagApplications.delete(5)).rejects.toThrow("403");
  });
});
