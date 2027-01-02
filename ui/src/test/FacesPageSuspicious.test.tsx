import { SubviewMenu } from "../components/SubviewMenu";
import userEvent from "@testing-library/user-event";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, expect, it, vi } from "vitest";
import type { CriterionDefinition } from "../components/FilterDialog";
import { FacesPage } from "../pages/FacesPage";

const api = vi.hoisted(() => ({ list: vi.fn(), assignments: vi.fn(), capabilities: vi.fn() }));
vi.mock("../api/client", async (importOriginal) => {
  const actual = await importOriginal<typeof import("../api/client")>();
  return { ...actual, faces: { ...actual.faces, ...api } };
});
vi.mock("../auth/AuthContext", () => ({ useAuth: () => ({ hasPermission: () => true }) }));
vi.mock("../components/ListPage", () => ({
  ListPage: (props: {
    renderOperations: () => React.ReactNode;
    children: React.ReactNode;
    criteriaDefinitions: CriterionDefinition[];
    sortOptions: { value: string; label: string }[];
  }) => (
    <div>
      <SubviewMenu includeToolbar items={[]} />
      {props.renderOperations()}
      <p>Offers: {[...props.criteriaDefinitions, ...props.sortOptions].map((option) => option.label).join(", ")}</p>
      {props.children}
    </div>
  ),
}));
vi.mock("../components/VirtualizedEntityLayouts", () => ({
  VirtualizedEntityGrid: ({
    items,
    renderItem,
  }: {
    items: unknown[];
    renderItem: (item: unknown) => React.ReactNode;
  }) => (
    <div>
      {items.map((item, index) => (
        <div key={index}>{renderItem(item)}</div>
      ))}
    </div>
  ),
}));

const face = {
  id: 17,
  label: "Mixed face",
  performerId: 12,
  performerName: "Jane Doe",
  detectionCount: 1,
  appearanceCount: 1,
  frameSampleCount: 1,
  videoCount: 1,
  imageCount: 0,
  ignored: false,
  createdAt: "2026-01-01T00:00:00Z",
  updatedAt: "2026-01-01T00:00:00Z",
};

beforeEach(() => {
  api.list.mockReset().mockResolvedValue({ items: [face], totalCount: 1, page: 1, perPage: 40 });
  api.capabilities.mockReset().mockResolvedValue({ canGroupSuggestions: true, canEditOccurrences: true });
  api.assignments.mockReset().mockResolvedValue({ items: [], totalCount: 15 });
  window.history.replaceState(null, "", "/faces");
});
afterEach(() => {
  window.history.replaceState(null, "", "/");
});

function renderPage(client = new QueryClient({ defaultOptions: { queries: { retry: false } } })) {
  const onNavigate = vi.fn();
  render(
    <QueryClientProvider client={client}>
      <FacesPage onNavigate={onNavigate} />
    </QueryClientProvider>,
  );
  return onNavigate;
}

it.each(["grid", "list"])(
  "filters the normal %s to suspicious faces, opens them on the review and keeps the filter in the URL",
  async (display) => {
    window.history.replaceState(null, "", `/faces?disp=${display}&q=someone&page=3`);
    renderPage();
    const link = await screen.findByRole("link", { name: /^Open face/ });
    expect(link).toHaveAttribute("href", "/face/17");
    expect(api.assignments).toHaveBeenCalledWith(undefined, 1, 0);

    const suspicious = await screen.findByRole("button", { name: "Suspicious faces (15)" });
    if (display === "grid") await userEvent.setup().keyboard("vvs");
    else fireEvent.click(suspicious);
    const filtered = expect.objectContaining({
      suspicious: true,
      linked: undefined,
      q: undefined,
      sort: "suspicious_count",
      direction: "desc",
      page: 1,
    });
    await waitFor(() => expect(api.list).toHaveBeenLastCalledWith(filtered));

    // Back from a face, or a reload, finds the same list again.
    cleanup();
    api.list.mockClear();
    const onNavigate = renderPage();
    const opened = await screen.findByRole("link", { name: /^Open face/ });
    expect(api.list).toHaveBeenLastCalledWith(filtered);
    expect(opened).toHaveAttribute("href", "/face/17?tab=appearances&show=suspicious");
    fireEvent.click(opened);
    expect(onNavigate).toHaveBeenCalledWith({
      page: "face",
      id: 17,
      detailTab: "appearances",
      appearanceView: "suspicious",
    });
  },
);

it("shows no button when nothing is suspicious", async () => {
  api.assignments.mockResolvedValue({ items: [], totalCount: 0 });
  renderPage();
  await waitFor(() => expect(api.assignments).toHaveBeenCalled());
  await screen.findByText(/Has Suspicious Appearances.*Suspicious Appearances/);
  expect(screen.queryByRole("button", { name: /Suspicious faces/ })).toBeNull();
});

it("does not offer the filter or the sort without the review, but shows a filter that is set", async () => {
  api.capabilities.mockResolvedValue({ canGroupSuggestions: false });
  renderPage();
  await screen.findByRole("link", { name: /^Open face/ });
  expect(screen.getByText(/^Offers:/)).not.toHaveTextContent("Suspicious");
  expect(api.assignments).not.toHaveBeenCalled();

  cleanup();
  const filters = encodeURIComponent(JSON.stringify({ suspiciousCriterion: { value: true } }));
  window.history.replaceState(null, "", `/faces?filters=${filters}`);
  renderPage();
  expect(await screen.findByText(/Has Suspicious Appearances/)).toBeInTheDocument();
});

it("reads the filtered list again when the number changes", async () => {
  const filters = encodeURIComponent(JSON.stringify({ suspiciousCriterion: { value: true } }));
  window.history.replaceState(null, "", `/faces?filters=${filters}`);
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  renderPage(client);
  await screen.findByRole("button", { name: "Suspicious faces (15)" });
  await screen.findByRole("link", { name: /^Open face/ });
  expect(api.list).toHaveBeenCalledTimes(1);
  api.assignments.mockResolvedValue({ items: [], totalCount: 18 });
  await act(async () => {
    await client.invalidateQueries({ queryKey: ["faces", "assignments", "count"] });
  });
  await screen.findByRole("button", { name: "Suspicious faces (18)" });
  await waitFor(() => expect(api.list).toHaveBeenCalledTimes(2));
});
