import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { GroupsPage } from "../pages/GroupsPage";
import { RouteRegistryProvider } from "../router/RouteRegistry";
import { GROUP_MULTI_SORT_KEYS, GROUP_SORT_OPTIONS } from "../components/groupSortOptions";

const { mockGroups } = vi.hoisted(() => ({
  mockGroups: {
    find: vi.fn(),
    findFiltered: vi.fn(),
    dynamicSources: vi.fn(),
  },
}));

vi.mock("../api/client", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../api/client")>()),
  groups: mockGroups,
  savedFilters: { list: vi.fn(async () => []) },
  customFields: { list: vi.fn(async () => []) },
}));

vi.mock("../state/AppConfigContext", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../state/AppConfigContext")>()),
  useAppConfig: () => ({ config: { ui: {} } }),
  useOptionalAppConfig: () => null,
}));

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ hasPermission: () => true, user: { kind: "user" } }),
}));

function renderGroupsPage() {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={queryClient}>
      <RouteRegistryProvider>
        <GroupsPage onNavigate={vi.fn()} />
      </RouteRegistryProvider>
    </QueryClientProvider>,
  );
}

describe("GroupsPage", () => {
  afterEach(() => {
    vi.clearAllMocks();
    window.history.replaceState(null, "", "/");
  });

  it("offers every sort but Random as a multi-level sort clause", () => {
    expect(GROUP_MULTI_SORT_KEYS).toEqual(
      GROUP_SORT_OPTIONS.map((option) => option.value).filter((key) => key !== "random"),
    );
  });

  it("adds a second sort level and sends both clauses to the server", async () => {
    const user = userEvent.setup();
    mockGroups.find.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 40 });
    mockGroups.findFiltered.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 40 });
    mockGroups.dynamicSources.mockResolvedValue([]);
    window.history.replaceState(null, "", "/groups?sort=date&direction=desc");

    renderGroupsPage();

    await user.click(await screen.findByRole("button", { name: "Add another sort" }));
    const sortDialog = screen.getByRole("dialog", { name: "Sort order" });
    await user.click(within(sortDialog).getByRole("button", { name: "Add sort" }));

    await waitFor(() => {
      const lastCall = [...mockGroups.find.mock.calls, ...mockGroups.findFiltered.mock.calls].at(-1);
      const filter = (lastCall?.[0]?.findFilter ?? lastCall?.[0]) as { sorts?: { key: string }[] } | undefined;
      expect(filter?.sorts?.map((clause) => clause.key)).toEqual(["date", expect.any(String)]);
    });
  });
});
