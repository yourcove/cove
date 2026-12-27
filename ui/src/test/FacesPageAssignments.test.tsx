import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, fireEvent, render, screen } from "@testing-library/react";
import { afterEach, expect, it, vi } from "vitest";
import { FacesPage } from "../pages/FacesPage";

const api = vi.hoisted(() => ({ list: vi.fn(), assignments: vi.fn(), capabilities: vi.fn() }));
vi.mock("../api/client", async (importOriginal) => {
  const actual = await importOriginal<typeof import("../api/client")>();
  return { ...actual, faces: { ...actual.faces, ...api } };
});
vi.mock("../auth/AuthContext", () => ({ useAuth: () => ({ hasPermission: () => true }) }));
vi.mock("../components/ListPage", () => ({
  ListPage: ({ renderOperations }: { renderOperations: () => React.ReactNode }) => <div>{renderOperations()}</div>,
}));

afterEach(() => {
  window.history.replaceState(null, "", "/");
});

function renderPage() {
  api.list.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 40 });
  api.capabilities.mockResolvedValue({ canGroupSuggestions: true, canEditOccurrences: true });
  api.assignments.mockResolvedValue({
    totalCount: 1,
    items: [
      {
        id: 33,
        faceId: 17,
        performerId: 12,
        performerName: "Jane Doe",
        concern: "mixed",
        suspiciousCount: 75,
        comparedCount: 195,
        preview: [{ appearanceId: 20, hostType: "image", hostId: 6, similarity: -0.07, supportingFiles: 0 }],
      },
    ],
  });
  const onNavigate = vi.fn();
  render(
    <QueryClientProvider client={new QueryClient({ defaultOptions: { queries: { retry: false } } })}>
      <FacesPage onNavigate={onNavigate} />
    </QueryClientProvider>,
  );
  return onNavigate;
}

it("lists each suspicious face once and is found again with Back or a reload", async () => {
  window.history.replaceState(null, "", "/faces");
  const onNavigate = renderPage();
  fireEvent.click(await screen.findByRole("button", { name: "Suspicious assignments (1)" }));
  expect(await screen.findByText("75 suspicious of 195 compared")).toBeInTheDocument();
  expect(screen.getAllByRole("article")).toHaveLength(1);
  expect(new URLSearchParams(window.location.search).get("assignments")).toBe("true");
  fireEvent.click(screen.getByRole("link", { name: "Review 75 appearances" }));
  expect(onNavigate).toHaveBeenCalledWith(expect.objectContaining({ id: 17, appearanceView: "suspicious" }));

  cleanup();
  renderPage();
  expect(await screen.findByText("75 suspicious of 195 compared")).toBeInTheDocument();

  act(() => {
    window.history.replaceState(null, "", "/faces");
    window.dispatchEvent(new PopStateEvent("popstate"));
  });
  expect(await screen.findByRole("button", { name: "Suspicious assignments (1)" })).toBeInTheDocument();
});
