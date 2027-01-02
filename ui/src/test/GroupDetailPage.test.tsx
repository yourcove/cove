import { CardSelectionToggle } from "../components/RouteCardLinkOverlay";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { afterEach, describe, expect, it, vi } from "vitest";
import { useState } from "react";
import { GroupDetailPage, matchesTimestampCriterion } from "../pages/GroupDetailPage";
import { sortSeededRandom } from "../utils/seededRandomSort";

const { mockGroups, mockVideos, mockImages, mockSegmentLibrary, mockGoBack, mockSelection } = vi.hoisted(() => ({
  mockGroups: {
    get: vi.fn(),
    find: vi.fn(),
    delete: vi.fn(),
    subGroups: vi.fn(),
    addSubGroup: vi.fn(),
    removeSubGroup: vi.fn(),
    reorderSubGroups: vi.fn(),
    containingGroups: vi.fn(),
    items: {
      page: vi.fn(),
      list: vi.fn(),
      delete: vi.fn(),
      reorder: vi.fn(),
      playbackManifest: vi.fn(),
    },
  },
  mockVideos: {
    find: vi.fn(),
    bulkUpdate: vi.fn(),
  },
  mockImages: {
    bulkUpdate: vi.fn(),
  },
  mockSegmentLibrary: {
    get: vi.fn(),
  },
  mockGoBack: vi.fn(),
  // Most tests never select anything; the bulk edit tests switch to the real selection hook.
  mockSelection: { real: false },
}));

vi.mock("../components/GroupItemFeed", async (importOriginal) => ({
  ...(await importOriginal<typeof import("../components/GroupItemFeed")>()),
  GroupFeedList: ({ items }: { items: import("../api/types").GroupItem[] }) => (
    <div data-testid="feed">{items.map((item) => item.childGroupName ?? item.videoId).join(",")}</div>
  ),
}));

vi.mock("../hooks/useDocumentTitle", () => ({
  useDocumentTitle: () => {},
}));

vi.mock("../api/client", () => ({
  groups: mockGroups,
  videos: mockVideos,
  images: mockImages,
  segmentLibrary: mockSegmentLibrary,
  customFields: { list: vi.fn(async () => []) },
  tagGroups: { list: vi.fn(async () => []) },
  entityImages: {
    groupFrontImageUrl: vi.fn(() => "/front.jpg"),
    uploadGroupFrontImage: vi.fn(),
    deleteGroupFrontImage: vi.fn(),
    groupBackImageUrl: vi.fn(() => "/back.jpg"),
    uploadGroupBackImage: vi.fn(),
    deleteGroupBackImage: vi.fn(),
  },
}));

vi.mock("../components/CompilationPlayer", () => ({
  CompilationPlayer: () => <div data-testid="compilation-player">Compilation Player</div>,
}));

vi.mock("../components/ConfirmDialog", () => ({
  ConfirmDialog: () => null,
}));

vi.mock("../pages/GroupEditModal", () => ({
  GroupEditModal: ({ open }: { open: boolean }) => (open ? <div role="dialog" aria-label="Edit Group Modal" /> : null),
}));

vi.mock("../router/RouteRegistry", () => ({
  ExtensionSlot: () => null,
  useHasExtensionSlot: () => false,
}));

vi.mock("../components/EntityCards", () => ({
  EntityTileFrame: ({
    label,
    onClick,
    body,
    media,
  }: {
    label: string;
    onClick: () => void;
    body: React.ReactNode;
    media: React.ReactNode;
  }) => (
    <div>
      <button type="button" aria-label={label} onClick={onClick}>
        {media}
        {body}
      </button>
      <MockCardCorner />
    </div>
  ),
  GroupTile: ({ group, onClick }: { group: { name: string }; onClick: () => void }) => (
    <button type="button" onClick={onClick}>
      {group.name}
    </button>
  ),
  SegmentTile: ({
    segment,
    onClick,
    onOpenHost,
  }: {
    segment: { title: string };
    onClick: () => void;
    onOpenHost?: () => void;
  }) => (
    <div>
      <button type="button" onClick={onClick}>
        {`Segment card ${segment.title}`}
      </button>
      {onOpenHost ? (
        <button type="button" onClick={onOpenHost}>
          {`Segment host ${segment.title}`}
        </button>
      ) : null}
    </div>
  ),
  VideoCard: ({ video, onClick }: { video: { title?: string; id: number }; onClick: () => void }) => (
    <div>
      <button type="button" onClick={onClick}>
        {video.title || `Video #${video.id}`}
      </button>
      <MockCardCorner />
    </div>
  ),
}));

// The real cards show their list's extra corner button (the reorder handle) beside the selection toggle.
function MockCardCorner() {
  return <CardSelectionToggle onToggle={() => {}} />;
}

vi.mock("../components/QuickViewDialog", () => ({
  QuickViewDialog: () => null,
}));

vi.mock("../components/DetailListToolbar", () => ({
  DetailListToolbar: ({
    availableDisplayModes,
    onDisplayModeChange,
    sortOptions,
    multiSortKeys,
    filterMode,
    filterDefaultKey,
    filter,
    onFilterChange,
    selectedCount,
    onSelectAll,
    selectionActions,
  }: {
    availableDisplayModes?: string[];
    onDisplayModeChange?: (mode: string) => void;
    sortOptions: Array<{ value: string; label: string }>;
    multiSortKeys?: readonly string[];
    filterMode?: string;
    filterDefaultKey?: string;
    filter: Record<string, unknown>;
    onFilterChange: (filter: Record<string, unknown>) => void;
    selectedCount?: number;
    onSelectAll?: () => void;
    selectionActions?: React.ReactNode;
  }) => (
    <>
      {availableDisplayModes?.includes("feed") && <button onClick={() => onDisplayModeChange?.("feed")}>Feed</button>}
      <MockDetailListToolbar
        sortOptions={sortOptions}
        multiSortKeys={multiSortKeys}
        filterMode={filterMode}
        filterDefaultKey={filterDefaultKey}
        filter={filter}
        onFilterChange={onFilterChange}
      />
      {onSelectAll ? (
        <button type="button" onClick={onSelectAll}>
          Select all items
        </button>
      ) : null}
      {selectedCount ? <div data-testid="selection-actions">{selectionActions}</div> : null}
    </>
  ),
  DetailListPagination: () => null,
}));

function MockDetailListToolbar({
  sortOptions,
  multiSortKeys,
  filterMode,
  filterDefaultKey,
  filter,
  onFilterChange,
}: {
  sortOptions: Array<{ value: string; label: string }>;
  multiSortKeys?: readonly string[];
  filterMode?: string;
  filterDefaultKey?: string;
  filter: Record<string, unknown>;
  onFilterChange: (filter: Record<string, unknown>) => void;
}) {
  const [mountedDefaultKey] = useState(filterDefaultKey);
  return (
    <div
      data-testid="group-item-sort-options"
      data-filter-mode={filterMode}
      data-filter-default-key={filterDefaultKey}
      data-mounted-default-key={mountedDefaultKey}
      data-sort={filter.sort}
      data-seed={filter.seed}
      data-multi-sort-keys={multiSortKeys?.join(",")}
    >
      {sortOptions.map((option) => (
        <span key={option.value}>{option.label}</span>
      ))}
      {sortOptions.some((option) => option.value === "order") ? (
        <button type="button" onClick={() => onFilterChange({ ...filter, sort: "random", seed: 2468 })}>
          Use random group sort
        </button>
      ) : null}
    </div>
  );
}

vi.mock("../components/AspectRatingsPanel", () => ({
  AspectRatingsPanel: () => <div>Aspect ratings</div>,
}));

vi.mock("../components/Rating", () => ({
  InteractiveRating: () => <div>Rating</div>,
}));

vi.mock("../components/BulkSelectionActions", () => ({
  BulkSelectionActions: () => null,
}));

vi.mock("../components/useExtensionTabs", () => ({
  useExtensionTabs: (_pageType: string, tabs: Array<{ key: string; label: string }>) => ({
    allTabs: tabs,
    renderExtensionTab: () => null,
  }),
}));

vi.mock("../hooks/useBackNavigation", () => ({
  useBackNavigation: () => ({
    backLabel: "Back to groups",
    goBack: mockGoBack,
  }),
}));

vi.mock("../hooks/useMultiSelect", async (importOriginal) => {
  const actual = await importOriginal<typeof import("../hooks/useMultiSelect")>();
  return {
    ...actual,
    useMultiSelect: (...args: Parameters<typeof actual.useMultiSelect>) =>
      mockSelection.real
        ? actual.useMultiSelect(...args)
        : {
            selectedIds: new Set<number>(),
            toggle: vi.fn(),
            selectAll: vi.fn(),
            selectNone: vi.fn(),
          },
  };
});

vi.mock("../components/SortableList", () => ({
  SortableList: ({ items, renderItem }: { items: any[]; renderItem: (item: any, state: any) => React.ReactNode }) => (
    <div>
      {items.map((item, index) => (
        <div key={item.id}>
          {renderItem(item, {
            dragHandleProps: { role: "button", "aria-label": "Pick up item to reorder" },
            index,
            isDragging: false,
            isOver: false,
          })}
        </div>
      ))}
    </div>
  ),
}));

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({
    hasPermission: () => true,
  }),
}));

function buildGroup(overrides: Record<string, unknown> = {}) {
  return {
    id: 4,
    name: "Summer Compilation",
    aliases: "Summer Mix",
    date: "2026-05-01T00:00:00Z",
    director: "Alex Doe",
    duration: 3600,
    studioId: 11,
    studioName: "Cove Studio",
    description: "A curated compilation.",
    tags: [],
    urls: ["https://example.com/group/4"],
    customFields: {},
    frontImagePath: undefined,
    backImagePath: undefined,
    videoCount: 2,
    subGroupCount: 1,
    containingGroupCount: 3,
    createdAt: "2026-05-01T12:00:00Z",
    updatedAt: "2026-05-01T13:00:00Z",
    ...overrides,
  };
}

function renderPage(id = 4) {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });
  const onNavigate = vi.fn();

  const rendered = render(
    <QueryClientProvider client={queryClient}>
      <GroupDetailPage id={id} onNavigate={onNavigate} />
    </QueryClientProvider>,
  );

  return {
    onNavigate,
    unmountPage: rendered.unmount,
    rerenderPage: (nextId: number) =>
      rendered.rerender(
        <QueryClientProvider client={queryClient}>
          <GroupDetailPage id={nextId} onNavigate={onNavigate} />
        </QueryClientProvider>,
      ),
  };
}

describe("GroupDetailPage", () => {
  afterEach(() => {
    vi.clearAllMocks();
    mockSelection.real = false;
    window.history.replaceState(null, "", "/");
  });

  it("excludes undated items from not-between timestamp filters", () => {
    const criterion = { modifier: "NOT_BETWEEN", value: "-7d", value2: "0d" } as const;
    const reference = new Date("2026-09-12T12:00:00Z");

    expect(matchesTimestampCriterion(undefined, criterion, reference)).toBe(false);
    expect(matchesTimestampCriterion("invalid", criterion, reference)).toBe(false);
    expect(matchesTimestampCriterion("2026-08-01T12:00:00Z", criterion, reference)).toBe(true);
  });

  it("shows a retryable load error and recovers", async () => {
    mockGroups.get
      .mockRejectedValueOnce(new Error("API Error 502: upstream API Error 404"))
      .mockResolvedValueOnce(buildGroup());
    mockGroups.items.list.mockResolvedValue([]);
    mockGroups.items.page.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 40 });
    mockGroups.items.playbackManifest.mockResolvedValue({ items: [] });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockGroups.subGroups.mockResolvedValue([]);
    mockGroups.containingGroups.mockResolvedValue([]);

    renderPage();

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("Could not load group");
    expect(screen.queryByText("Group not found")).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("heading", { name: "Summer Compilation" })).toBeInTheDocument();
  });

  it("keeps the not-found state for a genuine missing group", async () => {
    mockGroups.get.mockRejectedValue(new Error("API Error 404: Not Found"));
    mockGroups.items.playbackManifest.mockResolvedValue({ items: [] });

    renderPage();

    expect(await screen.findByText("Group not found")).toBeInTheDocument();
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });

  it("switches the mixed Items list to a scrolling feed", async () => {
    mockGroups.get.mockResolvedValue(buildGroup());
    mockGroups.items.list.mockResolvedValue([{ id: 21, groupId: 4, orderIndex: 1, kind: "video", videoId: 10 }]);
    mockGroups.items.playbackManifest.mockResolvedValue({ items: [] });
    mockGroups.subGroups.mockResolvedValue([buildGroup({ id: 5, name: "Part two", orderIndexInParent: 0 })]);
    mockGroups.containingGroups.mockResolvedValue([]);
    renderPage();
    fireEvent.click(await screen.findByRole("button", { name: "Feed" }));
    expect(await screen.findByTestId("feed")).toHaveTextContent("Part two,10");
    expect(await screen.findByRole("button", { name: "Start auto-scroll" })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Pick up item to reorder" })).not.toBeInTheDocument();
  });

  it("renders the shared hero layout with metadata above the tabs", async () => {
    mockGroups.get.mockResolvedValue(buildGroup());
    mockGroups.items.list.mockResolvedValue([
      { id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "videoRange", startSec: 1, endSec: 5 },
    ]);
    mockGroups.items.page.mockResolvedValue({
      items: [{ id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "videoRange", startSec: 1, endSec: 5 }],
      totalCount: 1,
      page: 1,
      perPage: 40,
    });
    mockGroups.items.playbackManifest.mockResolvedValue({
      items: [{ groupItemId: 21, videoId: 10, title: "Clip One", startSec: 1, endSec: 5, durationSec: 4 }],
    });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockGroups.subGroups.mockResolvedValue([]);
    mockGroups.containingGroups.mockResolvedValue([]);

    renderPage();

    expect(await screen.findByRole("heading", { name: "Summer Compilation" })).toBeInTheDocument();
    const tablist = screen.getByRole("tablist", { name: "Detail tabs" });
    expect(tablist.parentElement?.parentElement?.parentElement).not.toHaveClass("max-w-7xl");
    expect(screen.getByRole("tab", { name: /^items$/i })).toBeInTheDocument();
    expect(screen.queryByRole("tab", { name: /metadata/i })).not.toBeInTheDocument();
    expect(screen.queryByRole("tab", { name: /^edit$/i })).not.toBeInTheDocument();
    expect(screen.queryByTestId("compilation-player")).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: /^Play/ })).toHaveAttribute(
      "title",
      expect.stringMatching(/^Play the items of this group back to back/),
    );
    // Adding items, sub-groups included, is one entry in the actions menu.
    fireEvent.click(screen.getByTitle("More actions"));
    expect(await screen.findByRole("menuitem", { name: "Add items" })).toBeInTheDocument();
    expect(screen.queryByRole("menuitem", { name: /add sub-group/i })).not.toBeInTheDocument();
    expect(screen.getByText("example.com")).toBeInTheDocument();
    expect(screen.getByText("Kind")).toBeInTheDocument();
    expect(screen.getByText("Static")).toBeInTheDocument();
  });

  it("offers random sorting for group items", async () => {
    mockGroups.get.mockResolvedValue(buildGroup());
    mockGroups.items.list.mockResolvedValue([
      { id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "videoRange", startSec: 1, endSec: 5 },
    ]);
    mockGroups.items.page.mockResolvedValue({
      items: [{ id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "videoRange", startSec: 1, endSec: 5 }],
      totalCount: 1,
      page: 1,
      perPage: 40,
    });
    mockGroups.items.playbackManifest.mockResolvedValue({ items: [] });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockGroups.subGroups.mockResolvedValue([]);
    mockGroups.containingGroups.mockResolvedValue([]);

    renderPage();

    await waitFor(() => {
      const sortOptionLists = screen.getAllByTestId("group-item-sort-options");
      expect(
        sortOptionLists.some(
          (options) => options.textContent?.includes("Item #") && options.textContent.includes("Random"),
        ),
      ).toBe(true);
    });
  });

  it("offers group item drag handles in both the card view and the list view", async () => {
    mockSelection.real = true;
    mockGroups.get.mockResolvedValue(buildGroup());
    mockGroups.items.list.mockResolvedValue([
      { id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "videoRange", startSec: 1, endSec: 5 },
      { id: 22, orderIndex: 1, videoId: 11, title: "Clip Two", kind: "videoRange", startSec: 2, endSec: 6 },
    ]);
    mockGroups.items.page.mockResolvedValue({
      items: [
        { id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "videoRange", startSec: 1, endSec: 5 },
        { id: 22, orderIndex: 1, videoId: 11, title: "Clip Two", kind: "videoRange", startSec: 2, endSec: 6 },
      ],
      totalCount: 2,
      page: 1,
      perPage: 40,
    });
    mockGroups.items.playbackManifest.mockResolvedValue({ items: [] });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockGroups.subGroups.mockResolvedValue([]);
    mockGroups.containingGroups.mockResolvedValue([]);

    window.history.replaceState(null, "", "/group/4?view=grid");
    const grid = renderPage();
    await screen.findByRole("heading", { name: "Summer Compilation" });
    await screen.findByText("Clip One");
    expect(screen.getAllByRole("button", { name: "Pick up item to reorder" })).toHaveLength(2);
    grid.unmountPage();

    window.history.replaceState(null, "", "/group/4?view=list");
    renderPage();
    expect(await screen.findAllByRole("button", { name: "Pick up item to reorder" })).toHaveLength(2);
    const first = screen.getByRole("checkbox", { name: "Select group item Clip One" });
    fireEvent.click(first);
    expect(screen.getByRole("checkbox", { name: "Select group item Clip One" })).toBeChecked();
    fireEvent.keyDown(first, { key: "End" });
    const second = screen.getByRole("button", { name: /Clip Two/ });
    expect(second).toHaveFocus();
    fireEvent.keyDown(second, { key: " " });
    expect(screen.getByRole("checkbox", { name: "Select group item Clip Two" })).toBeChecked();
  });

  it("offers saved filters for group items", async () => {
    mockGroups.get.mockResolvedValue(buildGroup());
    mockGroups.items.list.mockResolvedValue([
      { id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "videoRange", startSec: 1, endSec: 5 },
    ]);
    mockGroups.items.page.mockResolvedValue({
      items: [{ id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "videoRange", startSec: 1, endSec: 5 }],
      totalCount: 1,
      page: 1,
      perPage: 40,
    });
    mockGroups.items.playbackManifest.mockResolvedValue({ items: [] });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockGroups.subGroups.mockResolvedValue([]);
    mockGroups.containingGroups.mockResolvedValue([]);

    renderPage();

    await waitFor(() => {
      const toolbars = screen.getAllByTestId("group-item-sort-options");
      expect(
        toolbars.some(
          (toolbar) =>
            toolbar.textContent?.includes("Item #") &&
            toolbar.dataset.filterMode === "groupitems" &&
            toolbar.dataset.filterDefaultKey === "groupitems-4",
        ),
      ).toBe(true);
    });
  });

  it("remounts group item filters so each group can apply its own default", async () => {
    mockGroups.get.mockImplementation(async (id: number) => buildGroup({ id }));
    mockGroups.items.list.mockResolvedValue([
      { id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "videoRange", startSec: 1, endSec: 5 },
    ]);
    mockGroups.items.page.mockResolvedValue({
      items: [{ id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "videoRange", startSec: 1, endSec: 5 }],
      totalCount: 1,
      page: 1,
      perPage: 40,
    });
    mockGroups.items.playbackManifest.mockResolvedValue({ items: [] });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockGroups.subGroups.mockResolvedValue([]);
    mockGroups.containingGroups.mockResolvedValue([]);

    const { rerenderPage } = renderPage(4);
    await waitFor(() =>
      expect(
        screen
          .getAllByTestId("group-item-sort-options")
          .some((toolbar) => toolbar.dataset.mountedDefaultKey === "groupitems-4"),
      ).toBe(true),
    );

    rerenderPage(5);

    await waitFor(() =>
      expect(
        screen
          .getAllByTestId("group-item-sort-options")
          .some((toolbar) => toolbar.dataset.mountedDefaultKey === "groupitems-5"),
      ).toBe(true),
    );
  });

  it("keeps random group-item sorting stable for a seed and reshuffles for a new seed", () => {
    const ids = [1, 2, 3, 4, 5].map((id) => `item-${id}`);
    const orderForSeed = (seed: number) => sortSeededRandom(ids, (id) => id, seed);
    const firstOrder = orderForSeed(1);
    const repeatedOrder = orderForSeed(1);
    const reshuffledOrder = orderForSeed(2);

    expect(repeatedOrder).toEqual(firstOrder);
    expect(reshuffledOrder).not.toEqual(firstOrder);
  });

  it("opens standalone compilation in the full group-item list order", async () => {
    const items = [
      { id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "videoRange", startSec: 1, endSec: 5 },
      { id: 22, orderIndex: 1, videoId: 11, title: "Clip Two", kind: "videoRange", startSec: 1, endSec: 5 },
      { id: 23, orderIndex: 2, videoId: 12, title: "Clip Three", kind: "videoRange", startSec: 1, endSec: 5 },
    ];
    mockGroups.get.mockResolvedValue(buildGroup());
    mockGroups.items.list.mockResolvedValue(items);
    mockGroups.items.page.mockResolvedValue({ items, totalCount: items.length, page: 1, perPage: 40 });
    mockGroups.items.playbackManifest.mockResolvedValue({
      items: items.map((item) => ({
        groupItemId: item.id,
        videoId: item.videoId,
        title: item.title,
        startSec: 1,
        endSec: 5,
        durationSec: 4,
      })),
    });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockGroups.subGroups.mockResolvedValue([]);
    mockGroups.containingGroups.mockResolvedValue([]);

    const { onNavigate } = renderPage();
    fireEvent.click(await screen.findByRole("button", { name: "Use random group sort" }));
    fireEvent.click(screen.getByTitle(/^Play the items of this group back to back/));

    const expectedOrder = sortSeededRandom(items, (item) => `item-${item.id}`, 2468).map((item) => `item:${item.id}`);
    await waitFor(() =>
      expect(onNavigate).toHaveBeenCalledWith({
        page: "compilation",
        id: 4,
        compilationItemOrder: expectedOrder,
      }),
    );
  });

  it("persists the group item random sort and seed in the URL", async () => {
    window.history.replaceState(null, "", "/group/4");
    mockGroups.get.mockResolvedValue(buildGroup());
    mockGroups.items.list.mockResolvedValue([
      { id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "videoRange", startSec: 1, endSec: 5 },
    ]);
    mockGroups.items.page.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 40 });
    mockGroups.items.playbackManifest.mockResolvedValue({ items: [] });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockGroups.subGroups.mockResolvedValue([]);
    mockGroups.containingGroups.mockResolvedValue([]);

    const { unmountPage } = renderPage();
    fireEvent.click(await screen.findByRole("button", { name: "Use random group sort" }));

    await waitFor(() => {
      expect(window.location.search).toContain("sort=random");
      expect(window.location.search).toContain("seed=2468");
    });

    unmountPage();
    renderPage();

    await waitFor(() => {
      const toolbars = screen.getAllByTestId("group-item-sort-options");
      expect(
        toolbars.some(
          (toolbar) =>
            toolbar.textContent?.includes("Item #") &&
            toolbar.dataset.sort === "random" &&
            toolbar.dataset.seed === "2468",
        ),
      ).toBe(true);
    });
  });

  it("opens the group editor from the hero action", async () => {
    mockGroups.get.mockResolvedValue(buildGroup());
    mockGroups.items.list.mockResolvedValue([
      { id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "videoRange", startSec: 1, endSec: 5 },
    ]);
    mockGroups.items.page.mockResolvedValue({
      items: [{ id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "videoRange", startSec: 1, endSec: 5 }],
      totalCount: 1,
      page: 1,
      perPage: 40,
    });
    mockGroups.items.playbackManifest.mockResolvedValue({
      items: [{ groupItemId: 21, videoId: 10, title: "Clip One", startSec: 1, endSec: 5, durationSec: 4 }],
    });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockGroups.subGroups.mockResolvedValue([]);
    mockGroups.containingGroups.mockResolvedValue([]);

    renderPage();

    await screen.findByRole("heading", { name: "Summer Compilation" });
    fireEvent.click(screen.getByTitle("Edit"));
    expect(await screen.findByRole("dialog", { name: "Edit Group Modal" })).toBeInTheDocument();
  });

  it("adds a subgroup picked in the Add items dialog", async () => {
    mockGroups.get.mockResolvedValue(buildGroup({ subGroupCount: 0 }));
    mockGroups.items.list.mockResolvedValue([]);
    mockGroups.items.page.mockResolvedValue({ items: [], totalCount: 0, page: 1, perPage: 40 });
    mockGroups.items.playbackManifest.mockResolvedValue({ items: [] });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockGroups.subGroups.mockResolvedValue([]);
    mockGroups.containingGroups.mockResolvedValue([]);
    mockGroups.find.mockResolvedValue({
      items: [buildGroup({ id: 8, name: "Nested Group" })],
      totalCount: 1,
      page: 1,
      perPage: 20,
    });
    mockGroups.addSubGroup.mockResolvedValue(undefined);

    renderPage();

    fireEvent.click(await screen.findByTitle("More actions"));
    fireEvent.click(await screen.findByRole("menuitem", { name: "Add items" }));
    fireEvent.change(await screen.findByRole("combobox", { name: "Search groups" }), { target: { value: "Nested" } });
    fireEvent.click(await screen.findByRole("option", { name: /nested group/i }));
    fireEvent.click(screen.getByRole("button", { name: "Add 1" }));

    await waitFor(() => expect(mockGroups.addSubGroup).toHaveBeenCalledWith(4, 8));
  });

  describe("bulk editing the group's items", () => {
    function mockGroupContents(group: Record<string, unknown>, items: Array<Record<string, unknown>>) {
      mockGroups.get.mockResolvedValue(buildGroup(group));
      mockGroups.items.list.mockResolvedValue(items);
      mockGroups.items.page.mockResolvedValue({ items, totalCount: items.length, page: 1, perPage: 40 });
      mockGroups.items.playbackManifest.mockResolvedValue({ items: [] });
      mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });
      mockGroups.subGroups.mockResolvedValue([]);
      mockGroups.containingGroups.mockResolvedValue([]);
    }

    async function selectEverything() {
      mockSelection.real = true;
      renderPage();
      await screen.findByRole("heading", { name: "Summer Compilation" });
      fireEvent.click(await screen.findByRole("button", { name: "Select all items" }));
      return within(await screen.findByTestId("selection-actions"));
    }

    function bulkFieldLabels(dialog: HTMLElement) {
      return within(dialog)
        .getAllByRole("checkbox")
        .map((checkbox) => checkbox.closest("label")?.textContent?.replace("Not changed", "").trim());
    }

    it("edits the selected videos of a static group with the Videos page dialog", async () => {
      mockGroupContents({}, [
        { id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "videoRange", startSec: 1, endSec: 5 },
        { id: 23, orderIndex: 1, videoId: 11, title: "Clip Two", kind: "video" },
      ]);
      mockVideos.bulkUpdate.mockResolvedValue(undefined);

      const actions = await selectEverything();
      expect(actions.getByRole("button", { name: "Remove from group" })).toBeInTheDocument();
      fireEvent.click(actions.getByRole("button", { name: "Edit" }));

      const dialog = await screen.findByRole("dialog", { name: "Edit Videos" });
      expect(dialog).toHaveTextContent("2 selected");
      expect(bulkFieldLabels(dialog)).toEqual(
        expect.arrayContaining(["Rating", "Organized", "Studio", "Date", "Tags", "Performers", "Groups"]),
      );

      fireEvent.click(within(dialog).getByRole("checkbox", { name: /Organized/ }));
      fireEvent.click(within(dialog).getByRole("button", { name: "True" }));
      fireEvent.click(within(dialog).getByRole("button", { name: /^Apply/ }));
      await waitFor(() =>
        expect(mockVideos.bulkUpdate).toHaveBeenCalledWith(expect.objectContaining({ ids: [10, 11] })),
      );
      await waitFor(() => expect(screen.queryByRole("dialog", { name: "Edit Videos" })).not.toBeInTheDocument());
      // Saving refreshes the group's lists and clears the selection.
      await waitFor(() => expect(mockGroups.items.list.mock.calls.length).toBeGreaterThan(1));
      expect(screen.queryByTestId("selection-actions")).not.toBeInTheDocument();
    });

    it("asks which type to edit when the selection mixes videos and images", async () => {
      mockGroupContents({}, [
        { id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "video" },
        { id: 31, orderIndex: 1, imageId: 50, title: "Still One", kind: "image" },
        { id: 32, orderIndex: 2, imageId: 51, title: "Still Two", kind: "image" },
      ]);

      const actions = await selectEverything();
      fireEvent.click(actions.getByRole("button", { name: "Edit" }));

      const menu = await screen.findByRole("menu", { name: "Choose what to edit" });
      expect(
        within(menu)
          .getAllByRole("menuitem")
          .map((item) => item.textContent),
      ).toEqual(["Edit 1 video", "Edit 2 images"]);
      fireEvent.click(within(menu).getByRole("menuitem", { name: "Edit 2 images" }));

      const dialog = await screen.findByRole("dialog", { name: "Edit Images" });
      expect(dialog).toHaveTextContent("2 selected");
      expect(bulkFieldLabels(dialog)).toEqual(expect.arrayContaining(["Photographer", "Galleries"]));
      expect(bulkFieldLabels(dialog)).not.toContain("Groups");
    });

    it("edits a dynamic group's videos without offering dynamic groups as a membership target", async () => {
      mockGroupContents({ kind: "dynamic", queryJson: '{"entityType":"video"}' }, [
        { id: 901, orderIndex: 0, videoId: 10, hostType: "video", hostId: 10, title: "Found One", kind: "video" },
        { id: 902, orderIndex: 1, videoId: 12, hostType: "video", hostId: 12, title: "Found Two", kind: "video" },
      ]);
      mockGroups.find.mockResolvedValue({
        items: [
          { id: 4, name: "Summer Compilation", kind: "dynamic" },
          { id: 9, name: "Summer Picks", kind: "static" },
        ],
        totalCount: 2,
      });

      const actions = await selectEverything();
      // A dynamic group's contents come from its query, so there is nothing to remove from it.
      expect(actions.queryByRole("button", { name: "Remove from group" })).not.toBeInTheDocument();
      fireEvent.click(actions.getByRole("button", { name: "Edit" }));

      const dialog = await screen.findByRole("dialog", { name: "Edit Videos" });
      expect(dialog).toHaveTextContent("2 selected");
      const user = userEvent.setup();
      await user.click(within(dialog).getByRole("checkbox", { name: "Groups" }));
      await user.type(within(dialog).getByPlaceholderText("Search groups..."), "Summer");
      expect(await screen.findByRole("option", { name: /Summer Picks/ })).toBeInTheDocument();
      expect(screen.queryByRole("option", { name: /Summer Compilation/ })).not.toBeInTheDocument();
    });
  });

  it("offers multi-level sorting for group items", async () => {
    const items = [{ id: 21, orderIndex: 0, videoId: 10, title: "Clip One", kind: "video" }];
    mockGroups.get.mockResolvedValue(buildGroup());
    mockGroups.items.list.mockResolvedValue(items);
    mockGroups.items.page.mockResolvedValue({ items, totalCount: 1, page: 1, perPage: 40 });
    mockGroups.items.playbackManifest.mockResolvedValue({ items: [] });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockGroups.subGroups.mockResolvedValue([]);
    mockGroups.containingGroups.mockResolvedValue([]);

    renderPage();

    await waitFor(() => {
      const itemToolbar = screen
        .getAllByTestId("group-item-sort-options")
        .find((options) => options.textContent?.includes("Item #"));
      const keys = itemToolbar?.dataset.multiSortKeys?.split(",") ?? [];
      expect(keys).toEqual(expect.arrayContaining(["kind", "date", "title", "order"]));
      expect(keys).not.toContain("random");
    });
  });

  it("orders group items by each sort clause in turn", async () => {
    const items = [
      { id: 31, orderIndex: 0, imageId: 50, title: "Bravo", kind: "image" },
      { id: 21, orderIndex: 1, videoId: 10, title: "Charlie", kind: "video" },
      { id: 32, orderIndex: 2, imageId: 51, title: "Alpha", kind: "image" },
      { id: 22, orderIndex: 3, videoId: 11, title: "Delta", kind: "video" },
    ];
    mockGroups.get.mockResolvedValue(buildGroup());
    mockGroups.items.list.mockResolvedValue(items);
    mockGroups.items.page.mockResolvedValue({ items, totalCount: items.length, page: 1, perPage: 40 });
    mockGroups.items.playbackManifest.mockResolvedValue({ items: [] });
    mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });
    mockGroups.subGroups.mockResolvedValue([]);
    mockGroups.containingGroups.mockResolvedValue([]);

    // Type descending puts the videos first; inside each type the titles run descending too.
    window.history.replaceState(null, "", "/group/4?view=list&sort=kind&direction=desc&sorts=kind:desc,title:desc");
    renderPage();

    await waitFor(() => {
      const titles = ["Alpha", "Bravo", "Charlie", "Delta"];
      const order = titles
        .map((title) => ({ title, node: screen.queryByText(title) }))
        .filter((entry): entry is { title: string; node: HTMLElement } => entry.node != null)
        .sort((left, right) =>
          left.node.compareDocumentPosition(right.node) & Node.DOCUMENT_POSITION_FOLLOWING ? -1 : 1,
        )
        .map((entry) => entry.title);
      expect(order).toEqual(["Delta", "Charlie", "Bravo", "Alpha"]);
    });
  });

  describe("segment items", () => {
    const segmentItem = {
      id: 31,
      orderIndex: 0,
      kind: "segment",
      hostType: "segment",
      hostId: 501,
      videoId: 10,
      startSec: 65,
      endSec: 75,
      title: "Facial",
    };

    function mockSegmentGroup(item: Record<string, unknown> = segmentItem) {
      mockGroups.get.mockResolvedValue(buildGroup());
      mockGroups.items.list.mockResolvedValue([item]);
      mockGroups.items.page.mockResolvedValue({ items: [item], totalCount: 1, page: 1, perPage: 40 });
      mockGroups.items.playbackManifest.mockResolvedValue({ items: [] });
      mockSegmentLibrary.get.mockResolvedValue({
        id: 501,
        hostType: "video",
        hostId: 10,
        hostTitle: "Source Video",
        startSec: 65,
        endSec: 75,
        title: "Facial",
        kind: "tag",
      });
      mockVideos.find.mockResolvedValue({ items: [], totalCount: 0 });
      mockGroups.subGroups.mockResolvedValue([]);
      mockGroups.containingGroups.mockResolvedValue([]);
    }

    it("opens the segment from its grid card and the source video from its host link", async () => {
      mockSegmentGroup();
      window.history.replaceState(null, "", "/group/4?view=grid");
      const { onNavigate } = renderPage();

      fireEvent.click(await screen.findByRole("button", { name: "Segment card Facial" }));
      expect(onNavigate).toHaveBeenLastCalledWith({ page: "segment", id: 501 });

      fireEvent.click(screen.getByRole("button", { name: "Segment host Facial" }));
      expect(onNavigate).toHaveBeenLastCalledWith({ page: "video", id: 10, seekTo: 65 });
    });

    it("offers the segment and its source video separately in list view", async () => {
      mockSegmentGroup();
      window.history.replaceState(null, "", "/group/4?view=list");
      const { onNavigate } = renderPage();

      const openSegment = await screen.findByRole("link", { name: "Open" });
      const openVideo = screen.getByRole("link", { name: "Open video" });
      expect(openSegment).toHaveAttribute("href", "/segment/501");
      expect(openVideo).toHaveAttribute("href", expect.stringMatching(/^\/video\/10\?(.*&)?t=65\b/));

      fireEvent.click(openSegment);
      expect(onNavigate).toHaveBeenLastCalledWith({ page: "segment", id: 501 });

      fireEvent.click(openVideo);
      expect(onNavigate).toHaveBeenLastCalledWith({ page: "video", id: 10, seekTo: 65 });
    });

    it("finds a static segment item's source video from the loaded segment", async () => {
      // Items added to a static group store the segment only; the API leaves their video id empty.
      mockSegmentGroup({ ...segmentItem, videoId: null });
      window.history.replaceState(null, "", "/group/4?view=list");
      const { onNavigate } = renderPage();

      fireEvent.click(await screen.findByRole("link", { name: "Open video" }));
      expect(onNavigate).toHaveBeenLastCalledWith({ page: "video", id: 10, seekTo: 65 });
      fireEvent.click(screen.getByRole("link", { name: "Open" }));
      expect(onNavigate).toHaveBeenLastCalledWith({ page: "segment", id: 501 });
    });

    it("keeps opening an image-hosted segment's image, which the segment page cannot show", async () => {
      mockSegmentGroup({ ...segmentItem, videoId: null, imageId: 77 });
      mockSegmentLibrary.get.mockResolvedValue({
        id: 501,
        hostType: "image",
        hostId: 77,
        startSec: 0,
        title: "Facial",
        kind: "tag",
      });
      window.history.replaceState(null, "", "/group/4?view=list");
      const { onNavigate } = renderPage();

      fireEvent.click(await screen.findByRole("link", { name: "Open" }));
      expect(onNavigate).toHaveBeenLastCalledWith({ page: "image", id: 77 });
      expect(screen.queryByRole("link", { name: "Open video" })).not.toBeInTheDocument();
    });
  });
});
