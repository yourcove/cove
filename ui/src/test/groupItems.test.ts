import { afterEach, describe, expect, it, vi } from "vitest";
import { addEntriesToGroup } from "../utils/groupItems";

const { mockItems } = vi.hoisted(() => ({
  mockItems: { create: vi.fn(), fromSpans: vi.fn() },
}));

vi.mock("../api/client", () => ({ groups: { items: mockItems } }));

describe("addEntriesToGroup", () => {
  afterEach(() => {
    vi.clearAllMocks();
  });

  it("appends whole items one by one in the order given", async () => {
    mockItems.create.mockResolvedValue({});
    const progress: number[] = [];

    await addEntriesToGroup(
      7,
      [
        { key: "video:3", hostType: "video", hostId: 3, label: "Shown only while choosing" },
        { key: "image:9", hostType: "image", hostId: 9 },
        { key: "audio:4", hostType: "audio", hostId: 4 },
      ],
      (added) => progress.push(added),
    );

    expect(mockItems.fromSpans).not.toHaveBeenCalled();
    expect(
      mockItems.create.mock.calls.map(([groupId, item]) => [groupId, item.kind, item.hostType, item.hostId]),
    ).toEqual([
      [7, "video", "video", 3],
      [7, "image", "image", 9],
      [7, "audio", "audio", 4],
    ]);
    // Every item asks for an index past the end, which the server clamps to "append".
    expect(mockItems.create.mock.calls.every(([, item]) => item.orderIndex >= 1_000_000)).toBe(true);
    // A label is for the dialog; it must not become the item's stored title.
    expect(mockItems.create.mock.calls[0][1].title).toBeUndefined();
    expect(mockItems.create.mock.calls[0][1].videoId).toBe(3);
    expect(progress).toEqual([0, 1, 2, 3]);
  });

  it("sends spans of a video in one request, ahead of whole items", async () => {
    mockItems.fromSpans.mockResolvedValue([]);
    mockItems.create.mockResolvedValue({});

    await addEntriesToGroup(7, [
      { key: "a", videoId: 3, startSec: 10, endSec: 20, title: "Moment" },
      { key: "b", hostType: "video", hostId: 5 },
    ]);

    expect(mockItems.fromSpans).toHaveBeenCalledWith(7, {
      spans: [expect.objectContaining({ videoId: 3, startSec: 10, endSec: 20, title: "Moment" })],
    });
    expect(mockItems.create).toHaveBeenCalledTimes(1);
  });

  it("says how many items made it when one fails part-way", async () => {
    mockItems.create
      .mockResolvedValueOnce({})
      .mockRejectedValueOnce(new Error("This group does not allow image items."));

    await expect(
      addEntriesToGroup(7, [
        { key: "video:3", hostType: "video", hostId: 3 },
        { key: "image:9", hostType: "image", hostId: 9 },
        { key: "video:4", hostType: "video", hostId: 4 },
      ]),
    ).rejects.toThrow("Added 1 of 3 items, then stopped: This group does not allow image items.");
    expect(mockItems.create).toHaveBeenCalledTimes(2);
  });

  it("passes the server's own message through when nothing was added", async () => {
    mockItems.create.mockRejectedValueOnce(new Error("Video was not found."));

    await expect(addEntriesToGroup(7, [{ key: "video:3", hostType: "video", hostId: 3 }])).rejects.toThrow(
      /^Video was not found\.$/,
    );
  });
});
