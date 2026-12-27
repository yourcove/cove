import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { FaceMergedFaces } from "../components/FaceMergedFaces";

const api = vi.hoisted(() => ({ mergedFaces: vi.fn(), undoMerge: vi.fn() }));

vi.mock("../api/client", () => ({ faces: api }));

function renderSection(canWrite = true) {
  const onBusyChange = vi.fn();
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <FaceMergedFaces faceId={5} canWrite={canWrite} onNavigate={vi.fn()} onBusyChange={onBusyChange} />
    </QueryClientProvider>,
  );
  return { onBusyChange, client };
}

describe("FaceMergedFaces", () => {
  beforeEach(() => {
    vi.clearAllMocks();
  });
  afterEach(cleanup);

  it("says so when nothing was merged into the face", async () => {
    api.mergedFaces.mockResolvedValue([]);
    renderSection();

    expect(await screen.findByText("No other faces are merged into this face.")).toBeTruthy();
    expect(api.mergedFaces).toHaveBeenCalledWith(5);
  });

  it("offers to try again when the merged faces fail to load", async () => {
    api.mergedFaces
      .mockRejectedValueOnce(new Error("API Error 500: failed"))
      .mockResolvedValue([{ id: 8, label: "Fragment", canUndo: true }]);
    renderSection();

    expect((await screen.findByRole("alert")).textContent).toContain("Could not load merged faces");
    expect(screen.queryByText("No other faces are merged into this face.")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByText("Fragment")).toBeTruthy();
  });

  it("lists the merged faces, undoes a merge after confirmation, and says where the face went", async () => {
    api.mergedFaces
      .mockResolvedValueOnce([
        {
          id: 8,
          label: "Fragment",
          cause: "Merged with the other faces of its performer",
          mergedAt: "2026-04-02T12:34:56Z",
          canUndo: true,
        },
        { id: 9, label: null, cause: null, canUndo: false },
      ])
      .mockResolvedValue([{ id: 9, label: null, cause: null, canUndo: false }]);
    api.undoMerge.mockResolvedValue({ id: 8 });
    const { onBusyChange, client } = renderSection();
    client.setQueryData(["face", 8], { id: 8, mergedIntoFaceId: 5 });

    const section = await screen.findByRole("region", { name: "Merged faces" });
    expect(
      await within(section).findByText("Merged with the other faces of its performer · 2026-04-02 12:34:56 UTC"),
    ).toBeTruthy();
    // A merge nobody recorded is only counted, and offers no undo.
    expect(within(section).getByText(/Undo is currently unavailable for 1 merge/)).toBeTruthy();
    expect(within(section).getAllByRole("listitem")).toHaveLength(1);
    expect(within(section).getAllByRole("button")).toHaveLength(1);

    fireEvent.click(within(section).getByRole("button", { name: "Undo the merge of Fragment" }));
    expect(api.undoMerge).not.toHaveBeenCalled();
    expect(onBusyChange).toHaveBeenLastCalledWith(true);
    fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Undo merge" }));

    await waitFor(() => expect(api.undoMerge).toHaveBeenCalledWith(8));
    const status = await screen.findByRole("status");
    expect(client.getQueryData(["face", 8])).toEqual({ id: 8 });
    expect(within(status).getByRole("link", { name: "Fragment" }).getAttribute("href")).toBe("/face/8");
    await waitFor(() => expect(screen.queryByRole("button", { name: "Undo the merge of Fragment" })).toBeNull());
    expect(onBusyChange).toHaveBeenLastCalledWith(false);
  });

  it("refreshes stale redirects and merge history after a partial undo", async () => {
    api.mergedFaces.mockResolvedValueOnce([{ id: 8, label: "Fragment", canUndo: true }]).mockResolvedValue([]);
    const detail = "The faces were separated, but refreshing evidence failed.";
    api.undoMerge.mockRejectedValue(new Error("API Error 400: " + JSON.stringify({ detail })));
    const { client } = renderSection();
    client.setQueryData(["face", 8], { id: 8, mergedIntoFaceId: 5 });

    fireEvent.click(await screen.findByRole("button", { name: "Undo the merge of Fragment" }));
    fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Undo merge" }));
    expect((await screen.findByRole("alert")).textContent).toBe(detail);
    await waitFor(() => expect(screen.queryByRole("button", { name: "Undo the merge of Fragment" })).toBeNull());
    expect(client.getQueryData(["face", 8])).toBeUndefined();
  });

  it("says why a merge could not be undone and offers no undo to a user who cannot change faces", async () => {
    api.mergedFaces.mockResolvedValue([{ id: 8, label: "Fragment", cause: "Merged by a user", canUndo: true }]);
    api.undoMerge.mockRejectedValue(new Error('API Error 400: {"detail":"Undo that merge first."}'));
    renderSection();

    fireEvent.click(await screen.findByRole("button", { name: "Undo the merge of Fragment" }));
    fireEvent.click(within(screen.getByRole("dialog")).getByRole("button", { name: "Undo merge" }));
    expect((await screen.findByRole("alert")).textContent).toContain("Undo that merge first.");

    cleanup();
    renderSection(false);
    await screen.findByText("Fragment");
    expect(screen.queryByRole("button")).toBeNull();
  });
});
