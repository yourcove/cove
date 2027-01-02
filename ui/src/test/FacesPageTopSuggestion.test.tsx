import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { Face, FaceTopSuggestion } from "../api/types";
import { FacesPage, TopSuggestionFooter } from "../pages/FacesPage";

const api = vi.hoisted(() => ({ list: vi.fn(), recordSuggestionDecision: vi.fn() }));
vi.mock("../api/client", async (importOriginal) => {
  const actual = await importOriginal<typeof import("../api/client")>();
  return { ...actual, faces: { ...actual.faces, ...api } };
});
vi.mock("../auth/AuthContext", () => ({ useAuth: () => ({ hasPermission: () => true }) }));
vi.mock("../components/ListPage", () => ({
  ListPage: ({ children }: { children: React.ReactNode }) => <div>{children}</div>,
}));
vi.mock("../components/VirtualizedEntityLayouts", () => ({
  VirtualizedEntityGrid: ({ items, renderItem }: { items: Face[]; renderItem: (face: Face) => React.ReactNode }) =>
    items.map((item) => <div key={item.id}>{renderItem(item)}</div>),
}));
vi.mock("../hooks/useSuspiciousFaceCount", () => ({ useSuspiciousFaceCount: () => 0 }));

const suggestion = { performerId: 12, performerName: "Sample Person", confidence: 98 } as FaceTopSuggestion;
const face = { id: 7, label: "face-0007", primarySourceKey: "face-0007", topSuggestion: suggestion } as Face;

function renderFooter(props: Partial<React.ComponentProps<typeof TopSuggestionFooter>> = {}) {
  const handlers = { onOpenCompare: vi.fn(), onLinkSuggestion: vi.fn(), onRejectSuggestion: vi.fn() };
  render(
    <TopSuggestionFooter
      face={face}
      suggestion={suggestion}
      onNavigate={vi.fn()}
      canReadPerformers={false}
      canWriteFaces
      {...handlers}
      {...props}
    />,
  );
  return handlers;
}

describe("TopSuggestionFooter", () => {
  it("leaves the suggestion heading to the list column", () => {
    renderFooter({ compact: true });
    expect(screen.queryByText("Top suggestion")).not.toBeInTheDocument();
    expect(screen.getByText("Sample Person")).toBeInTheDocument();
  });

  it("offers Link, Compare and Reject in that order", () => {
    renderFooter();
    expect(screen.getByText("Top suggestion")).toBeInTheDocument();
    expect(screen.getAllByRole("button").map((button) => button.getAttribute("aria-label"))).toEqual([
      "Link top suggestion",
      "Compare top suggestion",
      "Reject top suggestion",
    ]);
  });

  it("says that Link uses the top suggestion, without the face's own name", () => {
    renderFooter({ face: { ...face, label: "Other Person" } });
    expect(screen.getByRole("button", { name: "Link top suggestion" })).toHaveAttribute(
      "title",
      "Link to top suggestion: Sample Person",
    );
    expect(screen.queryByText(/Other Person/)).not.toBeInTheDocument();
  });

  it("rejects the shown suggestion without linking or comparing", () => {
    const handlers = renderFooter();
    fireEvent.click(screen.getByRole("button", { name: "Reject top suggestion" }));
    expect(handlers.onRejectSuggestion).toHaveBeenCalledExactlyOnceWith(suggestion);
    expect(handlers.onLinkSuggestion).not.toHaveBeenCalled();
    expect(handlers.onOpenCompare).not.toHaveBeenCalled();
  });

  it("disables the buttons while a decision is saving", () => {
    renderFooter({ actionDisabled: true });
    for (const button of screen.getAllByRole("button")) expect(button).toBeDisabled();
  });

  it("shows no buttons without write access", () => {
    renderFooter({ canWriteFaces: false });
    expect(screen.queryByRole("button")).not.toBeInTheDocument();
  });
});

describe("FacesPage", () => {
  const otherFace = {
    ...face,
    id: 8,
    topSuggestion: { ...suggestion, performerId: 13, performerName: "Other Person" },
  };
  const namedFace = { ...face, id: 9, label: "Stored Name", topSuggestion: undefined } as Face;

  beforeEach(() => {
    window.history.replaceState(null, "", "/faces");
    localStorage.clear();
    api.list.mockReset();
    api.recordSuggestionDecision.mockReset();
    // The first load answers; later reloads stay pending, as when several faces are decided in a row.
    api.list
      .mockResolvedValueOnce({
        items: [{ ...face, coverImageUrl: "/cover-7" }, otherFace, namedFace],
        totalCount: 3,
        page: 1,
        perPage: 40,
      })
      .mockReturnValue(new Promise(() => {}));
  });

  function renderPage() {
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    render(
      <QueryClientProvider client={client}>
        <FacesPage onNavigate={vi.fn()} />
      </QueryClientProvider>,
    );
  }

  it("opens an external suggestion without changing the selected row", async () => {
    window.history.replaceState(null, "", "/faces?view=list");
    const external = { ...suggestion, performerId: 0, externalUrl: "https://example.org/person" };
    api.list
      .mockReset()
      .mockResolvedValue({ items: [{ ...face, topSuggestion: external }], totalCount: 1, page: 1, perPage: 40 });
    renderPage();
    const box = await screen.findByRole("checkbox", { name: /^Select face / });
    fireEvent.click(box);
    expect(box).toBeChecked();
    const link = screen.getByRole("link", { name: "Sample Person" });
    expect(fireEvent.click(link, { ctrlKey: true })).toBe(true);
    expect(box).toBeChecked();
  });

  it("selects a range with named list checkboxes", async () => {
    window.history.replaceState(null, "", "/faces?view=list");
    renderPage();
    const boxes = await screen.findAllByRole("checkbox", { name: /^Select face / });
    expect(boxes[2]).toHaveAccessibleName("Select face Stored Name");
    fireEvent.click(boxes[0]);
    fireEvent.click(boxes[2], { shiftKey: true });
    for (const box of boxes) expect(box).toBeChecked();
    const all = screen.getByRole("checkbox", { name: "Select all visible" });
    expect(all).toBeChecked();
    fireEvent.click(all);
    for (const box of boxes) expect(box).not.toBeChecked();
  });

  it("rejects the suggestion of the clicked face and stops offering it before the list reloads", async () => {
    api.recordSuggestionDecision.mockResolvedValue({ ...face, topSuggestion: undefined });
    renderPage();
    expect(await screen.findByText("Sample Person")).toBeInTheDocument();

    fireEvent.click(screen.getAllByRole("button", { name: "Reject top suggestion" })[0]);

    await waitFor(() => expect(screen.queryByText("Sample Person")).not.toBeInTheDocument());
    expect(api.recordSuggestionDecision).toHaveBeenCalledExactlyOnceWith(
      7,
      expect.objectContaining({ performerId: 12, decision: "reject" }),
    );
    expect(screen.getByText("Other Person")).toBeInTheDocument();
    // The decision response has no cover for a face that the list shows with a detection crop.
    expect(document.querySelector('img[src*="/cover-7"]')).not.toBeNull();
  });

  it("shows the stored name of a face without a suggestion", async () => {
    renderPage();
    expect(await screen.findByText("Stored Name")).toBeInTheDocument();
    expect(screen.queryByText("face-0007")).not.toBeInTheDocument();
  });
});
