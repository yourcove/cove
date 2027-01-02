import { EntityDetailTabs } from "../components/EntityDetailTabs";
import { savedFilters } from "../api/client";
import type { FindFilter } from "../api/types";
import { SavedFilterMenu } from "../components/SavedFilterMenu";
import { editableComposition } from "../utils/savedFilterComposition";
import { MainContent } from "../components/MainContent";
import { InteractiveRating } from "../components/Rating";
import { BatchDownloadOptionsDialog } from "../components/BatchDownloadOptionsDialog";
import { useKeySequence } from "../hooks/useKeySequence";
import { FeedCardFrame, FeedPortraitMediaFrame } from "../components/FeedCardFrame";
import { WallMediaCard } from "../components/WallMediaCard";
import { VirtualizedWallColumns } from "../components/VirtualizedEntityLayouts";
import { RouteCardLinkOverlay } from "../components/RouteCardLinkOverlay";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { useRef, useState } from "react";
import { describe, expect, it, vi } from "vitest";
import { EditModal } from "../components/EditModal";
import { EntityCardGrid } from "../components/EntityCardGrid";
import { EntityTileFrame, PopoverButton } from "../components/EntityCards";
import { FloatingActionMenu } from "../components/FloatingActionMenu";
import { ListPage } from "../components/ListPage";
import { KeyboardShortcutProvider, useRegisterKeyboardActions } from "../keyboard/KeyboardShortcutProvider";
import { RouteRegistryProvider } from "../router/RouteRegistry";

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ user: null }),
}));
vi.mock("../state/AppConfigContext", () => ({
  useAppConfig: () => ({ config: { ui: {} } }),
  useOptionalAppConfig: () => ({ config: { ui: {} } }),
}));
vi.mock("../extensions/ExtensionLoader", () => ({
  useExtensions: () => ({ getListFiltersForEntity: () => [], getListSortsForEntity: () => [], manifest: null }),
}));

function Results({ change, toggle }: { change: () => void; toggle: (id: number, range?: boolean) => void }) {
  const [selected, setSelected] = useState<Set<number>>(new Set());
  return (
    <ListPage
      title="Tags"
      filter={{ page: 1, perPage: 4 }}
      totalCount={12}
      isLoading={false}
      onFilterChange={change}
      selectedIds={selected}
      onSelectNone={() => setSelected(new Set())}
      selectionActions={<button>Example action</button>}
    >
      <EntityCardGrid>
        {[1, 2, 3, 4].map((id) => (
          <EntityTileFrame
            key={id}
            route={{ page: "tag", id }}
            label={`Open tag ${id}`}
            selected={selected.has(id)}
            selecting={selected.size > 0}
            onSelect={(options) => {
              toggle(id, options?.range);
              const next = new Set(selected);
              if (next.has(id)) next.delete(id);
              else next.add(id);
              setSelected(next);
            }}
            onClick={vi.fn()}
            media={null}
            body={<button>Nested {id}</button>}
          />
        ))}
      </EntityCardGrid>
    </ListPage>
  );
}

function setupResults() {
  const change = vi.fn(),
    toggle = vi.fn();
  render(
    <QueryClientProvider client={new QueryClient()}>
      <RouteRegistryProvider>
        <KeyboardShortcutProvider>
          <Results change={change} toggle={toggle} />
        </KeyboardShortcutProvider>
      </RouteRegistryProvider>
    </QueryClientProvider>,
  );
  return { change, toggle, user: userEvent.setup() };
}

describe("Keyboard navigation", () => {
  it.each([true, false])(
    "waits for the new view before focusing results unless interrupted (%s)",
    async (interrupt) => {
      const change = vi.fn();
      const client = new QueryClient();
      const renderList = (pending: boolean) => (
        <QueryClientProvider client={client}>
          <RouteRegistryProvider>
            <KeyboardShortcutProvider>
              <ListPage
                title="Videos"
                filter={{ page: 1, perPage: 4 }}
                totalCount={1}
                onFilterChange={vi.fn()}
                displayMode="grid"
                availableDisplayModes={["grid", "list"]}
                onDisplayModeChange={change}
                showsPreviousResults={pending}
              >
                <div data-result-item>
                  <button data-result-open>{pending ? "Old" : "New"}</button>
                </div>
              </ListPage>
            </KeyboardShortcutProvider>
          </RouteRegistryProvider>
        </QueryClientProvider>
      );
      const user = userEvent.setup();
      const { rerender } = render(renderList(true));
      await user.keyboard("vl");
      expect(change).toHaveBeenCalledWith("list");
      await user.keyboard("vvg");
      expect(change).toHaveBeenLastCalledWith("grid");
      expect(screen.getByText("Old")).not.toHaveFocus();
      if (interrupt) await user.keyboard("/");
      expect(document.activeElement?.hasAttribute("data-list-search")).toBe(interrupt);
      rerender(renderList(false));
      expect(document.activeElement === screen.getByText("New")).toBe(!interrupt);
    },
  );
  it("keeps tab keys stable and focuses the selected toolbar view once its results arrive", async () => {
    const change = vi.fn();
    const page = (loading: boolean) => (
      <KeyboardShortcutProvider>
        <EntityDetailTabs tabs={[{ key: "videos", label: "Videos" }]} activeTab="videos" onTabChange={change} />
        <div data-subview-results>
          <button data-subview="Vertical Viewer" data-layout-key="k">
            Vertical Viewer
          </button>
          <button data-subview="Suspicious" data-mnemonic="s">
            Suspicious
          </button>
          {loading ? (
            <p data-subview-loading>Loading</p>
          ) : (
            <div data-result-list>
              <div data-result-item>
                <button data-result-select>Appearance</button>
              </div>
            </div>
          )}
        </div>
      </KeyboardShortcutProvider>
    );
    const { rerender } = render(page(true));
    const user = userEvent.setup();
    await user.keyboard("vv");
    expect(screen.getByRole("menuitem", { name: "Videos" })).toHaveAttribute("aria-keyshortcuts", "v");
    expect(screen.getByRole("menuitem", { name: "Vertical Viewer" })).toHaveAttribute("aria-keyshortcuts", "k");
    await user.keyboard("s");
    rerender(page(false));
    await waitFor(() => expect(screen.getByText("Appearance")).toHaveFocus());
  });
  it("chooses enabled detail tabs with v v, arrows or a mnemonic without stealing typing", async () => {
    const change = vi.fn();
    render(
      <KeyboardShortcutProvider>
        <input aria-label="Draft" />
        <EntityDetailTabs
          tabs={[
            { key: "videos", label: "Videos" },
            { key: "images", label: "Images", disabled: true },
            { key: "history", label: "History" },
          ]}
          activeTab="videos"
          onTabChange={change}
        />
      </KeyboardShortcutProvider>,
    );
    const user = userEvent.setup();
    const field = screen.getByRole("textbox");
    await user.type(field, "vvh");
    expect(field).toHaveValue("vvh");
    const trigger = screen.getByRole("tab", { name: "Videos" });
    trigger.focus();
    await user.keyboard("vv");
    const menu = screen.getByRole("menu", { name: "Switch view" });
    expect(within(menu).queryByText("Images")).toBeNull();
    await user.keyboard("{ArrowDown}{Escape}");
    expect(trigger).toHaveFocus();
    expect(change).not.toHaveBeenCalled();
    await user.keyboard("vv{ArrowDown}{Enter}");
    expect(change).toHaveBeenCalledWith("history");
    await user.keyboard("vvh");
    expect(change).toHaveBeenCalledTimes(2);
  });
  it("lets rating arrows and digits adjust stars without seeking a playing video", async () => {
    const seek = vi.fn(),
      rate = vi.fn();
    function Player() {
      useKeySequence([
        { id: "player.seekForward", keys: "ArrowRight", surface: "player", action: seek },
        { id: "player.seekPercent.4", keys: "4", surface: "player", action: seek },
      ]);
      return <InteractiveRating value={40} onChange={rate} />;
    }
    render(
      <KeyboardShortcutProvider>
        <Player />
      </KeyboardShortcutProvider>,
    );
    const user = userEvent.setup();
    await user.tab();
    await user.keyboard("{ArrowRight}4");
    expect(rate.mock.calls).toEqual([[60], [80]]);
    expect(seek).not.toHaveBeenCalled();
  });
  it("allows modified Save shortcuts in fields without capturing letters remapped to Save", async () => {
    const save = vi.fn(),
      filters = vi.fn();
    function Editor() {
      useRegisterKeyboardActions([
        { id: "detail.video.save", surface: "detail", bindings: ["q", "Ctrl+s"], action: save },
        { id: "list.savedFilters", surface: "list", action: filters },
      ]);
      return <textarea aria-label="Draft" />;
    }
    render(
      <KeyboardShortcutProvider>
        <Editor />
      </KeyboardShortcutProvider>,
    );
    const user = userEvent.setup();
    const field = screen.getByRole("textbox");
    field.focus();
    await user.keyboard("q{Shift>}F{/Shift}");
    expect(field).toHaveValue("qF");
    expect(save).not.toHaveBeenCalled();
    expect(filters).not.toHaveBeenCalled();
    await user.keyboard("{Control>}s{/Control}");
    expect(save).toHaveBeenCalledOnce();
    field.blur();
    await user.keyboard("q{Shift>}F{/Shift}");
    expect(save).toHaveBeenCalledTimes(2);
    expect(filters).toHaveBeenCalledOnce();
  });

  it("saves pending list search text before the debounce expires", async () => {
    const client = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity } } });
    client.setQueryData(["saved-filters", "videos"], []);
    function SearchPage() {
      const [filter, setFilter] = useState<FindFilter>({ page: 1, q: "previous" });
      return (
        <ListPage
          title="Videos"
          savedFilterScope="videos"
          filter={filter}
          totalCount={0}
          isLoading={false}
          onFilterChange={setFilter}
        >
          <div />
        </ListPage>
      );
    }
    const create = vi.spyOn(savedFilters, "create").mockImplementation(() => new Promise(() => {}));
    try {
      render(
        <QueryClientProvider client={client}>
          <RouteRegistryProvider>
            <KeyboardShortcutProvider>
              <SearchPage />
            </KeyboardShortcutProvider>
          </RouteRegistryProvider>
        </QueryClientProvider>,
      );
      const search = screen.getByLabelText("Search list");
      search.focus();
      fireEvent.change(search, { target: { value: "  new request  " } });
      fireEvent.keyDown(search, { key: "s", metaKey: true });
      const name = screen.getByLabelText("Filter name");
      fireEvent.change(name, { target: { value: "Test" } });
      fireEvent.keyDown(name, { key: "Enter" });
      await waitFor(() => expect(create).toHaveBeenCalledOnce());
      expect(JSON.parse(create.mock.calls[0][0].findFilter ?? "{}")).toMatchObject({ q: "new request" });
    } finally {
      create.mockRestore();
    }
  });

  it("saves from list search and keeps combination shortcuts inside the saved filters dialog", async () => {
    const client = new QueryClient({ defaultOptions: { queries: { staleTime: Infinity } } });
    client.setQueryData(
      ["saved-filters", "videos"],
      [
        { id: 1, mode: "videos", name: "One", findFilter: '{"q":"sample"}' },
        { id: 2, mode: "videos", name: "Two", findFilter: "{}" },
      ],
    );
    render(
      <QueryClientProvider client={client}>
        <KeyboardShortcutProvider>
          <input aria-label="Search list" />
          <SavedFilterMenu
            mode="videos"
            currentFilter={{ page: 1 }}
            onApplyFilter={vi.fn()}
            composition={editableComposition({})}
          />
        </KeyboardShortcutProvider>
      </QueryClientProvider>,
    );
    const user = userEvent.setup();
    await user.click(screen.getByLabelText("Search list"));
    await user.keyboard("{Control>}s{/Control}");
    expect(screen.getByLabelText("Filter name")).toHaveFocus();
    await user.keyboard("{Escape}");
    expect(screen.getByLabelText("Search saved filters")).toHaveFocus();
    await user.keyboard("{Meta>}s{/Meta}");
    expect(screen.getByLabelText("Filter name")).toHaveFocus();
    await user.keyboard("{Escape}{Tab}{ArrowDown}{ArrowRight}");
    expect(screen.getByRole("button", { name: 'Actions for saved filter "Two"' })).toHaveFocus();
    await user.keyboard("{ArrowUp}{ArrowRight}");
    expect(screen.getByRole("button", { name: 'Add "One" to combination' })).toHaveFocus();
    await user.keyboard("{Enter}{Control>}s{/Control}");
    expect(screen.queryByLabelText("Filter name")).not.toBeInTheDocument();
    await user.tab();
    expect(screen.getByLabelText("Combine included filters")).toHaveFocus();
  });

  it("keeps the selection behind a batch download overlay", async () => {
    const { user } = setupResults();
    await user.keyboard("gr ");
    const close = vi.fn();
    render(<BatchDownloadOptionsDialog open entity="Video" itemCount={1} onClose={close} onConfirm={vi.fn()} />);
    const button = screen.getByRole("button", { name: "Close batch download options dialog" });
    expect(button).toHaveFocus();
    await user.keyboard("grsb{Escape}");
    expect(button).toHaveFocus();
    expect(close).toHaveBeenCalledOnce();
    expect(screen.getByText("1 selected")).toBeInTheDocument();
  });
  it("keeps list shortcuts behind unmarked full-screen overlays", async () => {
    const { user } = setupResults();
    await user.keyboard("gr ");
    render(
      <div className="fixed inset-0">
        <button>Close overlay</button>
      </div>,
    );
    const button = screen.getByText("Close overlay");
    button.focus();
    await user.keyboard("grsb{Escape}");
    expect(button).toHaveFocus();
    expect(screen.getByText("1 selected")).toBeInTheDocument();
  });
  it("exits result navigation after G R and returns arrows to the page", async () => {
    const { user, change } = setupResults();
    await user.keyboard("gr");
    expect(screen.getByRole("link", { name: "Open tag 1" })).toHaveFocus();
    await user.keyboard("{Escape}");
    expect(document.body).toHaveFocus();
    await user.keyboard("{ArrowRight}");
    expect(change).toHaveBeenLastCalledWith(expect.objectContaining({ page: 2 }));
  });
  it("clears the grid selection on Escape and returns to the current card", async () => {
    const { user } = setupResults();
    await user.keyboard("gr {End} ");
    expect(screen.getByText("2 selected")).toBeInTheDocument();
    await user.keyboard("{Escape}");
    expect(screen.queryByRole("group", { name: "Selection actions" })).toBeNull();
    expect(screen.getByRole("link", { name: "Open tag 4" })).toHaveFocus();
    await user.keyboard("{Escape}");
    expect(document.body).toHaveFocus();
  });
  it("leaves Escape to open overlays, text editing, and pending shortcut sequences", async () => {
    const { user } = setupResults();
    await user.keyboard("gr s{Escape}");
    const selected = screen.getByText("1 selected");
    const overlay = document.createElement("div");
    overlay.setAttribute("role", "dialog");
    document.body.append(overlay);
    try {
      await user.keyboard("{Escape}");
      expect(selected).toBeInTheDocument();
    } finally {
      overlay.remove();
    }
    await user.keyboard("/example{Escape}");
    expect(selected).toBeInTheDocument();
  });
  it("keeps viewer shortcuts out of a nested menu", () => {
    const action = vi.fn();
    function Viewer() {
      useKeySequence([{ id: "viewer.next", keys: "ArrowRight", surface: "viewer", action }]);
      return (
        <div role="dialog" data-keyboard-viewer>
          <button>Viewer</button>
          <div role="menu">
            <button>Nested option</button>
          </div>
        </div>
      );
    }
    render(
      <KeyboardShortcutProvider>
        <Viewer />
      </KeyboardShortcutProvider>,
    );
    fireEvent.keyDown(screen.getByText("Nested option"), { key: "ArrowRight" });
    expect(action).not.toHaveBeenCalled();
    fireEvent.keyDown(screen.getByText("Viewer"), { key: "ArrowRight" });
    expect(action).toHaveBeenCalledOnce();
  });
  it("moves between portrait and landscape feed items once per item", async () => {
    const user = userEvent.setup();
    const open = (id: number) => (
      <RouteCardLinkOverlay label={"Open " + id} onClick={vi.fn()} route={{ page: "video", id }} />
    );
    render(
      <EntityCardGrid>
        <FeedCardFrame header={null} title="One" media={<WallMediaCard title="One">{open(1)}</WallMediaCard>} />
        <FeedCardFrame
          header={null}
          title="Two"
          media={
            <FeedPortraitMediaFrame title="Two" media={<WallMediaCard title="Two" />}>
              {open(2)}
            </FeedPortraitMediaFrame>
          }
        />
      </EntityCardGrid>,
    );
    const links = screen.getAllByRole("link");
    expect(document.querySelectorAll("[data-result-item]")).toHaveLength(2);
    links.forEach((link, i) =>
      vi
        .spyOn(link.parentElement!.closest<HTMLElement>("[data-result-item]")!, "getBoundingClientRect")
        .mockReturnValue(new DOMRect(0, i * 110, 100, 100)),
    );
    links[0].focus();
    await user.keyboard("{ArrowDown}");
    expect(links[1]).toHaveFocus();
    await user.keyboard("{ArrowUp}");
    expect(links[0]).toHaveFocus();
  });
  it.each([true, false])("moves across wall columns (infinite %s)", async (infinitePageSize) => {
    const user = userEvent.setup();
    render(
      <VirtualizedWallColumns
        columns={[[1], [2]]}
        infinitePageSize={infinitePageSize}
        getItemKey={(id) => id}
        renderItem={(id) => (
          <WallMediaCard title={"Item " + id}>
            <RouteCardLinkOverlay route={{ page: "video", id }} label={"Open " + id} onClick={vi.fn()} />
          </WallMediaCard>
        )}
      />,
    );
    const links = screen.getAllByRole("link");
    links.forEach((link, i) =>
      vi
        .spyOn(link.closest<HTMLElement>("[data-result-item]")!, "getBoundingClientRect")
        .mockReturnValue(new DOMRect(i * 120, 0, 100, 100)),
    );
    links[0].focus();
    await user.keyboard("{ArrowRight}");
    expect(links[1]).toHaveFocus();
  });
  it("moves through results without paging, selects a range and reaches the selection bar", async () => {
    const { user, change, toggle } = setupResults();
    await user.keyboard("gr");
    expect(screen.getByRole("link", { name: "Open tag 1" })).toHaveFocus();
    screen
      .getAllByRole("link")
      .forEach((link, i) =>
        vi.spyOn(link.parentElement!, "getBoundingClientRect").mockReturnValue(new DOMRect(i * 100, 0, 90, 90)),
      );
    await user.keyboard("{ArrowRight} ");
    expect(change).not.toHaveBeenCalled();
    expect(toggle).toHaveBeenLastCalledWith(2, false);
    expect(screen.getByRole("button", { name: "Deselect item" })).toHaveFocus();
    await user.keyboard("{End}{Shift>} {/Shift}");
    expect(toggle).toHaveBeenLastCalledWith(4, true);
    await user.keyboard("sb");
    expect(screen.getByRole("group", { name: "Selection actions" })).toContainElement(
      document.activeElement as HTMLElement,
    );
    await user.keyboard("gr");
    expect(screen.getAllByRole("button", { name: "Deselect item" })[1]).toHaveFocus();
    fireEvent.keyDown(document.body, { key: "ArrowRight" });
    expect(change).toHaveBeenCalledWith(expect.objectContaining({ page: 2 }));
  });
  it("uses the current grid geometry and leaves nested controls alone", async () => {
    const { user, toggle } = setupResults();
    const links = screen.getAllByRole("link");
    links.forEach((link, i) =>
      vi
        .spyOn(link.parentElement!, "getBoundingClientRect")
        .mockReturnValue(new DOMRect((i % 2) * 100, Math.floor(i / 2) * 100, 90, 90)),
    );
    links[1].focus();
    await user.keyboard("{ArrowDown}");
    expect(links[3]).toHaveFocus();
    await user.keyboard("{ArrowLeft}{ArrowUp}");
    expect(links[0]).toHaveFocus();
    screen.getByText("Nested 1").focus();
    await user.keyboard(" ");
    expect(toggle).not.toHaveBeenCalled();
  });
  it("enters a card popover from the keyboard and returns to its trigger", async () => {
    const user = userEvent.setup();
    render(
      <>
        <button>Outside</button>
        <PopoverButton icon={null} title="Tags" count={1}>
          <a href="/tags">Example tag</a>
        </PopoverButton>
      </>,
    );
    const trigger = screen.getByTitle("Tags");
    trigger.focus();
    await user.keyboard("{Enter}");
    expect(screen.getByText("Example tag")).toHaveFocus();
    await user.keyboard("{Escape}");
    expect(trigger).toHaveFocus();
    expect(screen.queryByText("Example tag")).toBeNull();
    await user.keyboard("{Enter}");
    await user.click(screen.getByText("Outside"));
    expect(screen.queryByText("Example tag")).toBeNull();
    expect(screen.getByText("Outside")).toHaveFocus();
  });
  it("moves from the search box to results with Down", async () => {
    const { user } = setupResults();
    await user.keyboard("/");
    expect(screen.getByRole("textbox", { name: "Search list" })).toHaveFocus();
    await user.keyboard("{ArrowDown}");
    expect(screen.getByRole("link", { name: "Open tag 1" })).toHaveFocus();
    await user.keyboard("/example{ArrowDown}");
    expect(screen.getByRole("textbox", { name: "Search list" })).toHaveFocus();
  });
  it("keeps Tab in the editor and restores the opener", async () => {
    function Editor() {
      const [open, setOpen] = useState(false);
      return (
        <>
          <button onClick={() => setOpen(true)}>Start</button>
          <EditModal open={open} onClose={() => setOpen(false)} title="Edit">
            <input aria-label="Name" />
          </EditModal>
        </>
      );
    }
    const user = userEvent.setup();
    render(<Editor />);
    const start = screen.getByText("Start");
    start.focus();
    await user.keyboard("{Enter}");
    const dialog = screen.getByRole("dialog");
    expect(dialog).toContainElement(document.activeElement as HTMLElement);
    screen.getByRole("textbox").focus();
    await user.tab();
    expect(within(dialog).getByRole("button")).toHaveFocus();
    await user.tab({ shift: true });
    expect(screen.getByRole("textbox")).toHaveFocus();
    await user.keyboard("{Escape}");
    expect(start).toHaveFocus();
  });
  it("opens a menu from its trigger, skips disabled items, wraps and returns on Escape", async () => {
    function Menu() {
      const [open, setOpen] = useState(false);
      const ref = useRef<HTMLButtonElement>(null);
      return (
        <>
          <button ref={ref} onClick={() => setOpen(true)}>
            Actions
          </button>
          <FloatingActionMenu open={open} onClose={() => setOpen(false)} anchorRef={ref}>
            <button>First</button>
            <button disabled>Disabled</button>
            <a href="/videos">Last</a>
          </FloatingActionMenu>
        </>
      );
    }
    const user = userEvent.setup();
    render(<Menu />);
    const start = screen.getByText("Actions");
    start.focus();
    await user.keyboard("{Enter}");
    expect(screen.getByText("First")).toHaveFocus();
    await user.keyboard("{ArrowDown}");
    expect(screen.getByText("Last")).toHaveFocus();
    await user.keyboard("{ArrowDown}");
    expect(screen.getByText("First")).toHaveFocus();
    await user.keyboard("{Escape}");
    expect(start).toHaveFocus();
    expect(screen.queryByRole("menu")).toBeNull();
  });
});

it("starts Tab in page content after opening or switching pages and keeps the navbar reachable backwards", async () => {
  const user = userEvent.setup();
  const view = (page: "home" | "videos") => (
    <>
      <nav className="cove-navbar">
        <a href="/">Home</a>
        <a href="/videos">Videos</a>
      </nav>
      <MainContent route={{ page }}>
        <button>Skip to results</button>
        <input aria-label="Search list" />
      </MainContent>
    </>
  );
  const { rerender } = render(view("videos"));
  await user.tab();
  expect(screen.getByText("Skip to results")).toHaveFocus();
  await user.tab({ shift: true });
  expect(screen.getByText("Videos")).toHaveFocus();
  rerender(view("videos"));
  expect(screen.getByRole("main")).toHaveFocus();
  screen.getByText("Home").focus();
  rerender(view("home"));
  await user.tab();
  expect(screen.getByText("Skip to results")).toHaveFocus();
  await user.tab();
  rerender(view("home"));
  expect(screen.getByLabelText("Search list")).toHaveFocus();
  screen.getByText("Home").focus();
  window.dispatchEvent(new CustomEvent("cove-page-reset"));
  expect(screen.getByRole("main")).toHaveFocus();
});
