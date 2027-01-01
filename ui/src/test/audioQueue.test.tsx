import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, fireEvent, render, renderHook, screen, waitFor } from "@testing-library/react";
import type { ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import type { Audio } from "../api/types";
import { BulkSelectionActions } from "../components/BulkSelectionActions";
import { ContextualAudioListView } from "../components/ContextualMediaListViews";
import { useAudioQueueNavigation } from "../hooks/useAudioQueueNavigation";
import { AudiosPage } from "../pages/AudiosPage";
import { AudioQueueProvider, useAudioQueue } from "../state/AudioQueueContext";
import { VideoQueueProvider, useVideoQueue } from "../state/VideoQueueContext";

const { mockAudios } = vi.hoisted(() => ({
  mockAudios: { find: vi.fn(), aggregate: vi.fn(async () => ({ duration: 0, fileSize: 0 })) },
}));

vi.mock("../api/client", async () => ({
  ...(await vi.importActual<typeof import("../api/client")>("../api/client")),
  audios: mockAudios,
  system: {
    listScrapers: async () => [
      { id: "sample", name: "Sample", entityType: "audio", supportedScrapes: ["name"], urls: [] },
    ],
  },
}));
vi.mock("../hooks/useEntityEngagementBatch", () => ({
  useEntityEngagementBatch: () => ({ engagementById: new Map() }),
}));
vi.mock("../state/bookmarkStates", () => ({ usePrefetchBookmarkStates: () => {} }));
vi.mock("../components/ListPage", () => ({
  ListPage: ({ children, onDisplayModeChange }: any) => (
    <>
      <button onClick={() => onDisplayModeChange("tagger")}>Tagger</button>
      <button onClick={() => onDisplayModeChange("list")}>List</button>
      {children}
    </>
  ),
}));
vi.mock("../components/VirtualizedEntityLayouts", () => ({
  VirtualizedEntityGrid: ({ items, renderItem }: any) =>
    items.map((item: Audio) => <div key={item.id}>{renderItem(item)}</div>),
}));
vi.mock("../components/EntityCards", async () => ({
  ...(await vi.importActual<typeof import("../components/EntityCards")>("../components/EntityCards")),
  AudioTile: ({ audio, onClick }: any) => <button onClick={() => onClick()}>{audio.title}</button>,
}));
vi.mock("../state/AppConfigContext", () => ({
  useAppConfig: () => ({ config: { ui: { continuePlaylistDefault: true } } }),
  useOptionalAppConfig: () => ({ config: { ui: { continuePlaylistDefault: true } } }),
}));
vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ user: { kind: "user" }, hasPermission: () => false }),
}));
vi.mock("../components/ExtensionSelectionActions", () => ({ ExtensionSelectionActions: () => null }));

const audio = (id: number, title: string) => ({ id, title, files: [], tags: [], urls: [] }) as unknown as Audio;

function wrapper({ children }: { children: ReactNode }) {
  return (
    <QueryClientProvider client={new QueryClient()}>
      <VideoQueueProvider>
        <AudioQueueProvider>{children}</AudioQueueProvider>
      </VideoQueueProvider>
    </QueryClientProvider>
  );
}

describe("audio queue", () => {
  beforeEach(() => sessionStorage.clear());

  it("follows the list query and leaves the video queue alone", async () => {
    const onNavigate = vi.fn();
    const queryPage = vi.fn().mockResolvedValue({ items: [audio(3, "Third")], totalCount: 3 });
    const items = [audio(1, "First"), audio(2, "Second")];
    const { result } = renderHook(
      () => ({
        navigation: useAudioQueueNavigation({
          items,
          filter: { page: 1, perPage: 2, sort: "title" },
          totalCount: 3,
          infinitePageSize: false,
          queryPage,
          onNavigate,
        }),
        audios: useAudioQueue(),
        videos: useVideoQueue(),
      }),
      { wrapper },
    );
    act(() => result.current.videos.setQueue([1, 9], 9));

    act(() => result.current.navigation.navigateFromList({ page: "audio", id: 2 }));
    expect(onNavigate).toHaveBeenCalledWith({ page: "audio", id: 2 });
    expect(result.current.audios.currentPosition).toBe(2);
    expect(result.current.audios.autoplay).toBe(true);

    await act(async () => {
      await result.current.audios.goNext();
    });
    expect(queryPage).toHaveBeenCalledWith({ page: 2, perPage: 2, sort: "title" });
    expect(result.current.audios.currentId).toBe(3);
    expect(result.current.videos.queue?.itemIds).toEqual([1, 9]);
    expect(result.current.videos.currentId).toBe(9);

    act(() => result.current.navigation.navigateFromList({ page: "video", id: 2 }));
    expect(onNavigate).toHaveBeenLastCalledWith({ page: "video", id: 2 });
    expect(result.current.audios.currentId).toBe(3);
  });

  it("plays the selected audios as a queue in list order", () => {
    const onNavigate = vi.fn();
    const onDone = vi.fn();
    function Queue() {
      const { queueItems, autoplay } = useAudioQueue();
      return <output>{`${queueItems.map((item) => item.title).join(",")} auto:${autoplay}`}</output>;
    }
    render(
      <>
        <BulkSelectionActions
          entityType="audios"
          selectedIds={new Set([3, 1])}
          audioItems={[audio(1, "First"), audio(2, "Second"), audio(3, "Third")]}
          onDone={onDone}
          onNavigate={onNavigate}
        />
        <Queue />
      </>,
      { wrapper },
    );

    fireEvent.click(screen.getByRole("button", { name: "Play" }));

    expect(screen.getByRole("status")).toHaveTextContent("First,Third auto:true");
    expect(onNavigate).toHaveBeenCalledWith({ page: "audio", id: 1 });
    expect(onDone).toHaveBeenCalled();
  });

  function Position() {
    const { currentPosition, queueLength } = useAudioQueue();
    return <output>{`${currentPosition}/${queueLength}`}</output>;
  }

  it.each(["Grid", "Tagger"])("queues the Audios page list from its %s view", async (view) => {
    window.history.replaceState(null, "", "/audios");
    mockAudios.find.mockResolvedValue({ items: [audio(1, "First"), audio(2, "Second")], totalCount: 2 });
    const onNavigate = vi.fn();
    render(
      <>
        <AudiosPage onNavigate={onNavigate} />
        <Position />
      </>,
      { wrapper },
    );
    await screen.findByText("Second");
    if (view !== "Grid") fireEvent.click(screen.getByRole("button", { name: view }));

    fireEvent.click(await screen.findByText("Second"));
    await waitFor(() => expect(onNavigate).toHaveBeenCalledWith({ page: "audio", id: 2 }));
    expect(screen.getByText("2/2")).toBeInTheDocument();
  });

  it.each(["grid", "tagger"] as const)("queues a detail page's audio list from its %s view", async (displayMode) => {
    const onNavigate = vi.fn();
    render(
      <>
        <ContextualAudioListView
          items={[audio(1, "First"), audio(2, "Second")]}
          filter={{ page: 1, perPage: 18 }}
          totalCount={2}
          queryPage={vi.fn()}
          displayMode={displayMode}
          selectedIds={new Set()}
          selecting={false}
          infinitePageSize={false}
          onNavigate={onNavigate}
        />
        <Position />
      </>,
      { wrapper },
    );
    fireEvent.click(await screen.findByText("Second"));
    expect(onNavigate).toHaveBeenCalledWith({ page: "audio", id: 2 });
    expect(screen.getByText("2/2")).toBeInTheDocument();
  });
});
