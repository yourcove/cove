import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { useEffect, useState } from "react";
import { afterEach, describe, expect, it, vi } from "vitest";
import { AudioDetailPage } from "../pages/AudioDetailPage";
import { TextDetailPage } from "../pages/TextDetailPage";
import { AudioQueueProvider, useAudioQueue } from "../state/AudioQueueContext";
import { TextQueueProvider, useTextQueue } from "../state/TextQueueContext";

const {
  mockAudios,
  mockTexts,
  mockTags,
  mockPerformers,
  mockGroups,
  mockEntityImages,
  mockPlayback,
  mockSetFavorite,
  mockSetRating,
  mockGoBack,
  mockTrackInteraction,
  mockHasPermission,
  mockGoToOrigin,
  mockNavigateToUrl,
  audioPlayer,
} = vi.hoisted(() => ({
  mockAudios: {
    get: vi.fn(),
    update: vi.fn(),
    delete: vi.fn(),
    incrementLike: vi.fn(),
    streamUrl: vi.fn((id: number) => `/api/audios/${id}/stream`),
  },
  mockTexts: {
    get: vi.fn(),
    update: vi.fn(),
    delete: vi.fn(),
    incrementLike: vi.fn(),
    content: vi.fn(),
    fileUrl: vi.fn((id: number) => `/api/texts/${id}/file`),
  },
  mockTags: {
    find: vi.fn(),
  },
  mockPerformers: {
    find: vi.fn(),
  },
  mockGroups: {
    find: vi.fn(),
  },
  mockEntityImages: {
    uploadAudioImage: vi.fn(),
    deleteAudioImage: vi.fn(),
    uploadTextImage: vi.fn(),
    deleteTextImage: vi.fn(),
    studioImageUrl: vi.fn((id: number) => `/studio-${id}.jpg`),
    groupFrontImageUrl: vi.fn((id: number) => `/group-${id}.jpg`),
    tagImageUrl: vi.fn((id: number) => `/tag-${id}.jpg`),
  },
  mockPlayback: {
    recordIntervals: vi.fn(() => Promise.resolve()),
  },
  mockSetFavorite: vi.fn(),
  mockSetRating: vi.fn(),
  mockGoBack: vi.fn(),
  mockTrackInteraction: vi.fn(),
  mockHasPermission: vi.fn((_permission: string) => true),
  mockGoToOrigin: vi.fn(),
  mockNavigateToUrl: vi.fn(),
  audioPlayer: { props: {} as Record<string, any> },
}));

vi.mock("../hooks/useDocumentTitle", () => ({
  useDocumentTitle: () => {},
}));

vi.mock("../api/client", () => ({
  audios: mockAudios,
  texts: mockTexts,
  tags: mockTags,
  performers: mockPerformers,
  groups: mockGroups,
  entityImages: mockEntityImages,
  playback: mockPlayback,
}));

vi.mock("../hooks/useEntityEngagement", () => ({
  useEntityEngagement: () => ({
    engagement: {
      playCount: 2,
      playDuration: 120,
      pageVisitCount: 3,
      resumeTime: 18,
      likeCount: 0,
      derivedLikeCount: 0,
      completeCount: 0,
    },
    favorite: false,
    rating: 4,
    setFavorite: mockSetFavorite,
    setRating: mockSetRating,
    favoritePending: false,
  }),
}));

vi.mock("../components/BookmarkButton", () => ({
  BookmarkButton: () => <div>Bookmark</div>,
}));

vi.mock("../components/AspectRatingsPanel", () => ({
  AspectRatingsPanel: () => <div>Rating Breakdown</div>,
}));

vi.mock("../components/AudioPlayer", () => ({
  AudioPlayer: (props: { title: string }) => {
    audioPlayer.props = props;
    return <div>Audio Player {props.title}</div>;
  },
}));

vi.mock("../components/VideoPlayer", () => ({
  VideoPlayer: () => <div>Video Player</div>,
}));

vi.mock("../components/Rating", () => ({
  InteractiveRating: ({ value }: { value: number }) => <div>Rating {value}</div>,
  RatingBanner: ({ rating }: { rating?: number }) => <div>Rating Banner {rating ?? ""}</div>,
}));

vi.mock("../hooks/useBackNavigation", () => ({
  useBackNavigation: () => ({
    backLabel: "Back",
    goBack: mockGoBack,
    goToOrigin: mockGoToOrigin,
  }),
}));

vi.mock("../router/location", async () => ({
  ...(await vi.importActual<typeof import("../router/location")>("../router/location")),
  navigateToUrl: mockNavigateToUrl,
}));

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({
    user: { kind: "user", uiPreferences: { tracking: { enabled: true } } },
    hasPermission: mockHasPermission,
  }),
}));

vi.mock("../utils/interactionTracking", async () => {
  const actual = await vi.importActual<typeof import("../utils/interactionTracking")>("../utils/interactionTracking");
  return {
    ...actual,
    createPlaybackSessionId: () => "test-session",
    trackInteraction: mockTrackInteraction,
  };
});

function buildAudio(overrides: Record<string, unknown> = {}) {
  return {
    id: 14,
    title: "Night Drive",
    organized: true,
    studioId: 9,
    studioName: "After Hours",
    date: "2026-05-04",
    urls: ["https://example.com/audio/14"],
    tags: [{ id: 2, name: "Synthwave", color: null, tagGroupColor: null, provenance: undefined }],
    performers: [{ id: 7, name: "Riley Hart", imagePath: undefined }],
    tracks: [{ id: 1, orderIndex: 0, title: "Intro", startSec: 0, endSec: 42 }],
    files: [
      {
        id: 1,
        path: "C:/audio/night-drive.mp3",
        basename: "night-drive.mp3",
        format: "mp3",
        duration: 240,
        audioCodec: "mp3",
        bitRate: 320000,
        sampleRate: 44100,
        channels: 2,
        size: 6_291_456,
        hasVideoTrack: false,
      },
    ],
    groups: [{ id: 5, name: "Late Night Mix", videoIndex: 0 }],
    customFields: {},
    createdAt: "2026-05-04T00:00:00Z",
    updatedAt: "2026-05-04T01:00:00Z",
    fileCount: 1,
    maxDuration: 240,
    hasVideoFiles: false,
    details: "Cruising soundtrack.",
    code: undefined,
    ...overrides,
  };
}

function buildText(overrides: Record<string, unknown> = {}) {
  return {
    id: 22,
    title: "Project Notes",
    organized: true,
    studioId: 3,
    studioName: "Docs Lab",
    date: "2026-05-06",
    urls: ["https://example.com/text/22"],
    tags: [{ id: 4, name: "Reference", color: null, tagGroupColor: null, provenance: undefined }],
    performers: [{ id: 7, name: "Dana Lee", imagePath: undefined }],
    files: [
      {
        id: 2,
        path: "C:/docs/project-notes.md",
        basename: "project-notes.md",
        format: "md",
        pageCount: 4,
        wordCount: 1200,
        excerptText: "Working notes for wave 5.",
        size: 4096,
      },
    ],
    groups: [{ id: 8, name: "Wave 5", videoIndex: 0 }],
    customFields: {},
    createdAt: "2026-05-06T00:00:00Z",
    updatedAt: "2026-05-06T01:00:00Z",
    fileCount: 1,
    maxWordCount: 1200,
    maxPageCount: 4,
    details: "Project planning notes.",
    code: undefined,
    ...overrides,
  };
}

function renderWithQueryClient(ui: React.ReactNode) {
  const queryClient = new QueryClient({
    defaultOptions: {
      queries: { retry: false },
      mutations: { retry: false },
    },
  });

  return render(
    <QueryClientProvider client={queryClient}>
      <AudioQueueProvider>
        <TextQueueProvider>{ui}</TextQueueProvider>
      </AudioQueueProvider>
    </QueryClientProvider>,
  );
}

describe("Audio and text detail pages", () => {
  afterEach(() => {
    vi.clearAllMocks();
    sessionStorage.clear();
    mockHasPermission.mockImplementation(() => true);
    mockAudios.get.mockReset();
    mockTexts.get.mockReset();
    mockTexts.content.mockReset();
  });

  it("renders the audio detail flow with the reusable audio player and tracks tab", async () => {
    mockAudios.get.mockResolvedValue(buildAudio());

    renderWithQueryClient(<AudioDetailPage id={14} onNavigate={vi.fn()} />);

    expect(await screen.findByRole("heading", { name: "Night Drive" })).toBeInTheDocument();
    expect(screen.getByText("Audio Player Night Drive")).toBeInTheDocument();
    expect(screen.getByRole("tab", { name: /edit/i })).toBeInTheDocument();
    const audioFavorite = screen.getByRole("button", { name: "Favorite" });
    fireEvent.click(audioFavorite);
    expect(mockSetFavorite).toHaveBeenCalledWith(true);
    expect(screen.queryByRole("tab", { name: /related/i })).not.toBeInTheDocument();
    expect(mockTrackInteraction).toHaveBeenCalledWith(
      expect.objectContaining({ hostType: "audio", hostId: 14, kind: "pageVisit" }),
    );

    expect(await screen.findByRole("heading", { name: "Groups" })).toBeInTheDocument();
    expect(screen.getByText("Late Night Mix")).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Performer" })).toBeInTheDocument();

    const tabs = screen.getByRole("tablist", { name: /detail tabs/i });
    fireEvent.click(within(tabs).getByRole("tab", { name: /tracks/i }));

    expect(await screen.findByText("Intro")).toBeInTheDocument();
  });

  it.each([
    { performers: [], performerHeading: undefined },
    { performers: [{ id: 7, name: "Riley Hart", imagePath: undefined }], performerHeading: "Performer" },
    {
      performers: [
        { id: 7, name: "Riley Hart", imagePath: undefined },
        { id: 8, name: "Morgan Lee", imagePath: undefined },
      ],
      performerHeading: "Performers",
    },
  ])("aligns shared audio details for $performerHeading performers", async ({ performers, performerHeading }) => {
    mockAudios.get.mockResolvedValue(buildAudio({ performers }));

    renderWithQueryClient(<AudioDetailPage id={14} onNavigate={vi.fn()} />);

    const details = await screen.findByText("Cruising soundtrack.");
    const tagsHeading = screen.getByRole("heading", { name: "Tags" });
    const urlsHeading = screen.getByRole("heading", { name: "URLs" });
    const performerHeadings = screen.queryAllByRole("heading", { name: /Performers?/ });

    expect(screen.queryByRole("heading", { name: "Notes" })).not.toBeInTheDocument();
    expect(screen.queryByRole("heading", { name: "Source URLs" })).not.toBeInTheDocument();
    expect(performerHeadings.map((heading) => heading.textContent)).toEqual(performerHeading ? [performerHeading] : []);
    const orderedSections = [details, tagsHeading, ...performerHeadings, urlsHeading];
    for (const [index, section] of orderedSections.slice(1).entries()) {
      expect(orderedSections[index].compareDocumentPosition(section) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    }
  });

  it("lets a read-only viewer like audio and text", async () => {
    mockHasPermission.mockImplementation((permission: string) => permission.endsWith(".read"));
    mockAudios.get.mockResolvedValue(buildAudio());
    mockAudios.incrementLike.mockResolvedValue(1);
    mockTexts.get.mockResolvedValue(buildText());
    mockTexts.content.mockResolvedValue({ format: "md", renderMode: "markdown", content: "Notes" });
    mockTexts.incrementLike.mockResolvedValue(1);

    const audioView = renderWithQueryClient(<AudioDetailPage id={14} onNavigate={vi.fn()} />);
    expect(await screen.findByRole("heading", { name: "Night Drive" })).toBeInTheDocument();
    expect(screen.queryByRole("tab", { name: /edit/i })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Likes" }));
    await waitFor(() => expect(mockAudios.incrementLike).toHaveBeenCalledWith(14));
    audioView.unmount();

    renderWithQueryClient(<TextDetailPage id={22} onNavigate={vi.fn()} />);
    expect(await screen.findByRole("heading", { name: "Project Notes" })).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Likes" }));
    await waitFor(() => expect(mockTexts.incrementLike).toHaveBeenCalledWith(22));
  });

  it("labels the shared audio edit field Details", async () => {
    mockAudios.get.mockResolvedValue(buildAudio());

    renderWithQueryClient(<AudioDetailPage id={14} onNavigate={vi.fn()} />);
    fireEvent.click(await screen.findByRole("tab", { name: "Edit" }));

    const detailsLabel = screen.getByText("Details", { selector: "label" });
    expect(detailsLabel.nextElementSibling).toHaveValue("Cruising soundtrack.");
    expect(screen.queryByText("Description", { selector: "label" })).not.toBeInTheDocument();
  });

  it("saves only the audio fields the user changed", async () => {
    mockAudios.get.mockResolvedValue(buildAudio());
    mockAudios.update.mockResolvedValue(undefined);

    renderWithQueryClient(<AudioDetailPage id={14} onNavigate={vi.fn()} />);
    fireEvent.click(await screen.findByRole("tab", { name: "Edit" }));

    const detailsLabel = screen.getByText("Details", { selector: "label" });
    fireEvent.change(detailsLabel.nextElementSibling!, { target: { value: "Updated soundtrack." } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));

    await waitFor(() => expect(mockAudios.update).toHaveBeenCalledWith(14, { details: "Updated soundtrack." }));
  });

  it("shows the audio Save in the accent color only while there are unsaved changes", async () => {
    mockAudios.get.mockResolvedValue(buildAudio());

    renderWithQueryClient(<AudioDetailPage id={14} onNavigate={vi.fn()} />);
    fireEvent.click(await screen.findByRole("tab", { name: "Edit" }));

    const save = screen.getByRole("button", { name: "Save" });
    expect(save).not.toHaveClass("bg-accent");
    const details = screen.getByText("Details", { selector: "label" }).nextElementSibling!;
    fireEvent.change(details, { target: { value: "Updated soundtrack." } });
    expect(save).toHaveClass("bg-accent");
    fireEvent.change(details, { target: { value: "Cruising soundtrack." } });
    expect(save).not.toHaveClass("bg-accent");
  });

  it("keeps unsaved audio edits when the audio refetches with other changes", async () => {
    mockAudios.get.mockResolvedValue(buildAudio({ organized: false }));
    mockAudios.update.mockResolvedValue(buildAudio({ organized: true, code: "SCRAPED-1" }));

    renderWithQueryClient(<AudioDetailPage id={14} onNavigate={vi.fn()} />);
    fireEvent.click(await screen.findByRole("tab", { name: "Edit" }));

    const details = screen.getByText("Details", { selector: "label" }).nextElementSibling!;
    fireEvent.change(details, { target: { value: "Unsaved draft" } });
    fireEvent.click(screen.getByTitle("Mark organized"));

    await waitFor(() => expect(screen.getByTitle("Organized")).toBeInTheDocument());
    expect(details).toHaveValue("Unsaved draft");
    // An untouched field follows the refetched audio.
    expect(screen.getByText("Code", { selector: "label" }).nextElementSibling).toHaveValue("SCRAPED-1");
  });

  it("keeps unsaved text edits when the text refetches with other changes", async () => {
    mockTexts.get.mockResolvedValue(buildText({ organized: false }));
    mockTexts.content.mockResolvedValue("# Notes");
    mockTexts.update.mockResolvedValue(buildText({ organized: true }));

    renderWithQueryClient(<TextDetailPage id={22} onNavigate={vi.fn()} />);
    fireEvent.click(await screen.findByRole("tab", { name: "Edit" }));

    fireEvent.change(screen.getByDisplayValue("Project Notes"), { target: { value: "Unsaved draft" } });
    fireEvent.click(screen.getByTitle("Mark organized"));

    await waitFor(() => expect(screen.getByTitle("Organized")).toBeInTheDocument());
    expect(screen.getByDisplayValue("Unsaved draft")).toBeInTheDocument();
  });

  it("shows the word and page counts of a text once, in its details", async () => {
    mockTexts.get.mockResolvedValue(buildText());
    mockTexts.content.mockResolvedValue({ format: "md", renderMode: "markdown", content: "Notes" });

    renderWithQueryClient(<TextDetailPage id={22} onNavigate={vi.fn()} />);

    expect(await screen.findByText("Words")).toBeInTheDocument();
    expect(screen.getByText("Pages")).toBeInTheDocument();
    expect(screen.getAllByText(Intl.NumberFormat().format(1200))).toHaveLength(1);
    expect(screen.getAllByText("4")).toHaveLength(1);
  });

  it("saves only the text fields the user changed", async () => {
    mockTexts.get.mockResolvedValue(buildText());
    mockTexts.content.mockResolvedValue("# Notes");
    mockTexts.update.mockResolvedValue(undefined);

    renderWithQueryClient(<TextDetailPage id={22} onNavigate={vi.fn()} />);
    fireEvent.click(await screen.findByRole("tab", { name: "Edit" }));

    fireEvent.change(screen.getByDisplayValue("Project Notes"), { target: { value: "Renamed Notes" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));

    await waitFor(() => expect(mockTexts.update).toHaveBeenCalledWith(22, { title: "Renamed Notes" }));
  });

  it("switches to the shared video player when an audio file carries video", async () => {
    mockAudios.get.mockResolvedValue(
      buildAudio({
        files: [
          {
            id: 3,
            path: "C:/audio/live-session.mp4",
            basename: "live-session.mp4",
            format: "mp4",
            duration: 180,
            audioCodec: "aac",
            bitRate: 192000,
            sampleRate: 48000,
            channels: 2,
            size: 7_340_032,
            hasVideoTrack: true,
          },
        ],
        hasVideoFiles: true,
      }),
    );

    renderWithQueryClient(<AudioDetailPage id={14} onNavigate={vi.fn()} />);

    expect(await screen.findByRole("heading", { name: "Night Drive" })).toBeInTheDocument();
    expect(screen.getByText("Video Player")).toBeInTheDocument();
    expect(screen.queryByText(/Audio Player/i)).not.toBeInTheDocument();
    expect(screen.queryByTestId("media-detail-layout-media-frame")).not.toBeInTheDocument();
  });

  it("shows a retryable load error when the audio request fails", async () => {
    mockAudios.get
      .mockRejectedValueOnce(new Error("API Error 502: upstream API Error 404"))
      .mockResolvedValueOnce(buildAudio({ title: "Recovered audio" }));

    renderWithQueryClient(<AudioDetailPage id={14} onNavigate={vi.fn()} />);

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("Could not load audio");
    expect(screen.queryByText(/was not found/i)).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("heading", { name: "Recovered audio" })).toBeInTheDocument();
  });

  it("keeps the not-found state for a genuine missing audio item", async () => {
    mockAudios.get.mockRejectedValue(new Error("API Error 404: Not Found"));

    renderWithQueryClient(<AudioDetailPage id={14} onNavigate={vi.fn()} />);

    expect(await screen.findByText("Audio #14 was not found.")).toBeInTheDocument();
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });

  it("renders markdown text content and records a reading interval on exit", async () => {
    mockTexts.get.mockResolvedValue(buildText());
    mockTexts.content.mockResolvedValue({
      format: "md",
      renderMode: "markdown",
      content: "# Chapter One\n\nHello from the reader.",
    });

    const view = renderWithQueryClient(<TextDetailPage id={22} onNavigate={vi.fn()} />);

    expect(await screen.findByRole("heading", { name: "Project Notes" })).toBeInTheDocument();
    expect(await screen.findAllByText("Chapter One")).not.toHaveLength(0);
    expect(screen.getByRole("tab", { name: /edit/i })).toBeInTheDocument();
    const textFavorite = screen.getByRole("button", { name: "Favorite" });
    fireEvent.click(textFavorite);
    expect(mockSetFavorite).toHaveBeenCalledWith(true);
    expect(screen.queryByRole("tab", { name: /related/i })).not.toBeInTheDocument();

    const tabs = screen.getByRole("tablist", { name: /detail tabs/i });
    fireEvent.click(within(tabs).getByRole("tab", { name: /details/i }));
    expect(await screen.findByRole("heading", { name: "Groups" })).toBeInTheDocument();
    expect(screen.getByText("Wave 5")).toBeInTheDocument();
    expect(screen.getByRole("heading", { name: "Performers" })).toBeInTheDocument();

    view.unmount();

    await waitFor(() =>
      expect(mockPlayback.recordIntervals).toHaveBeenCalledWith(
        expect.objectContaining({ hostType: "text", hostId: 22 }),
      ),
    );
  });

  it("shows a retryable load error when the text request fails", async () => {
    mockTexts.get
      .mockRejectedValueOnce(new Error("API Error 502: upstream API Error 404"))
      .mockResolvedValueOnce(buildText({ title: "Recovered text" }));
    mockTexts.content.mockResolvedValue({
      format: "md",
      renderMode: "markdown",
      content: "Recovered content",
    });

    renderWithQueryClient(<TextDetailPage id={22} onNavigate={vi.fn()} />);

    const alert = await screen.findByRole("alert");
    expect(alert).toHaveTextContent("Could not load text");
    expect(screen.queryByText(/was not found/i)).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: "Try again" }));
    expect(await screen.findByRole("heading", { name: "Recovered text" })).toBeInTheDocument();
  });

  it("keeps the not-found state for a genuine missing text document", async () => {
    mockTexts.get.mockRejectedValue(new Error("API Error 404: Not Found"));

    renderWithQueryClient(<TextDetailPage id={22} onNavigate={vi.fn()} />);

    expect(await screen.findByText("Text document #22 was not found.")).toBeInTheDocument();
    expect(screen.queryByRole("alert")).not.toBeInTheDocument();
  });
});

describe("Audio queue playback", () => {
  const titles: Record<number, string> = { 14: "First song", 15: "Second song", 16: "Third song" };

  function QueuedAudioPage({ ids, openId, autoplay }: { ids: number[]; openId: number; autoplay: boolean }) {
    const [id, setId] = useState(openId);
    const { setQueue } = useAudioQueue();
    useEffect(() => setQueue(ids, openId, undefined, { autoplay }), [autoplay, ids, openId, setQueue]);
    // navigateToUrl is how the page replaces a deleted audio's history entry.
    useEffect(() => {
      mockNavigateToUrl.mockImplementation((url: string) => setId(Number(url.split("/").at(-1))));
    }, []);
    return (
      <>
        <button onClick={() => setId(15)}>Open 15</button>
        <AudioDetailPage id={id} onNavigate={(route) => setId(route.id)} />
      </>
    );
  }

  async function renderQueue(options: { ids?: number[]; openId?: number; autoplay?: boolean } = {}) {
    mockAudios.get.mockImplementation(async (id: number) => buildAudio({ id, title: titles[id] }));
    mockAudios.delete.mockResolvedValue(undefined);
    const { ids = [14, 15, 16], openId = 14, autoplay = false } = options;
    renderWithQueryClient(<QueuedAudioPage ids={ids} openId={openId} autoplay={autoplay} />);
    await screen.findByText(`Audio Player ${titles[openId]}`);
  }

  afterEach(() => {
    vi.clearAllMocks();
    sessionStorage.clear();
    mockAudios.get.mockReset();
  });

  it("starts the next audio when one ends and auto-advance is on", async () => {
    await renderQueue({ autoplay: true });
    expect(audioPlayer.props.autostart).toBe(false);

    act(() => {
      // The browser reports a pause before the end.
      audioPlayer.props.onPlaybackStateChange(false);
      audioPlayer.props.onPause();
      audioPlayer.props.onEnded();
    });

    expect(await screen.findByText("Audio Player Second song")).toBeInTheDocument();
    expect(audioPlayer.props.autostart).toBe(true);
    expect(screen.getByTitle("Show selected queue")).toHaveTextContent("2/3");
  });

  it("stays on the ended audio when auto-advance is off", async () => {
    await renderQueue();
    await act(async () => audioPlayer.props.onEnded());
    expect(screen.getByText("Audio Player First song")).toBeInTheDocument();
  });

  it.each([true, false])("keeps the playback state when moving by hand (playing: %s)", async (playing) => {
    await renderQueue();
    act(() => audioPlayer.props.onPlaybackStateChange(playing));
    act(() => audioPlayer.props.onNext());
    await screen.findByText("Audio Player Second song");
    expect(audioPlayer.props.autostart).toBe(playing);
  });

  it("keeps the current audio on screen while the next one loads", async () => {
    await renderQueue();
    let load!: () => void;
    mockAudios.get.mockImplementation(
      (id: number) => new Promise((resolve) => (load = () => resolve(buildAudio({ id, title: titles[id] })))),
    );
    await act(async () => audioPlayer.props.onNext());
    expect(screen.getByText("Audio Player First song")).toBeInTheDocument();
    await act(async () => load());
    expect(await screen.findByText("Audio Player Second song")).toBeInTheDocument();
  });

  it("offers previous and next only where the queue has them", async () => {
    await renderQueue({ ids: [14, 15] });
    expect(audioPlayer.props.onPrev).toBeUndefined();
    act(() => audioPlayer.props.onNext());
    await screen.findByText("Audio Player Second song");
    expect(audioPlayer.props.onPrev).toBeDefined();
    expect(audioPlayer.props.onNext).toBeUndefined();
  });

  it("opens an audio chosen in the queue panel, and clears the queue", async () => {
    await renderQueue();
    fireEvent.click(screen.getByTitle("Show selected queue"));
    expect(screen.getByText("3 audios")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: /Audio 16/ }));
    expect(await screen.findByText("Audio Player Third song")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("button", { name: "Clear" }));
    expect(screen.queryByTitle("Show selected queue")).not.toBeInTheDocument();
  });

  async function deleteShownAudio() {
    fireEvent.click(screen.getByTitle("More actions"));
    fireEvent.click(await screen.findByRole("button", { name: "Delete" }));
    fireEvent.click(await screen.findByRole("button", { name: "Delete Audio" }));
  }

  it("saves Organized for the audio it was set on when the queue moves on before the reply", async () => {
    await renderQueue();
    let reply!: () => void;
    mockAudios.update.mockImplementation(
      (id: number) => new Promise((resolve) => (reply = () => resolve(buildAudio({ id, title: titles[id] })))),
    );
    fireEvent.click(screen.getByTitle("Organized"));
    await waitFor(() => expect(mockAudios.update).toHaveBeenCalledWith(14, { organized: false }));
    act(() => audioPlayer.props.onNext());
    await screen.findByText("Audio Player Second song");
    await act(async () => {
      reply();
      // Let the reply reach the cache and the page before looking.
      await new Promise((resolve) => setTimeout(resolve, 50));
    });
    expect(screen.getByText("Audio Player Second song")).toBeInTheDocument();
  });

  it("starts the chosen audio even when the current one ends while it loads", async () => {
    await renderQueue();
    let load!: () => void;
    mockAudios.get.mockImplementation(
      (id: number) => new Promise((resolve) => (load = () => resolve(buildAudio({ id, title: titles[id] })))),
    );
    act(() => audioPlayer.props.onPlaybackStateChange(true));
    await act(async () => audioPlayer.props.onNext());
    act(() => {
      audioPlayer.props.onPlaybackStateChange(false);
      audioPlayer.props.onPause();
      audioPlayer.props.onEnded();
    });
    await act(async () => load());
    await screen.findByText("Audio Player Second song");
    expect(audioPlayer.props.autostart).toBe(true);
  });

  it("does not start an audio opened outside the queue controls when the current one ends", async () => {
    await renderQueue();
    let load!: () => void;
    mockAudios.get.mockImplementation(
      (id: number) => new Promise((resolve) => (load = () => resolve(buildAudio({ id, title: titles[id] })))),
    );
    act(() => audioPlayer.props.onPlaybackStateChange(true));
    await act(async () => fireEvent.click(screen.getByRole("button", { name: "Open 15" })));
    act(() => {
      audioPlayer.props.onPlaybackStateChange(false);
      audioPlayer.props.onPause();
      audioPlayer.props.onEnded();
    });
    await act(async () => load());
    await screen.findByText("Audio Player Second song");
    expect(audioPlayer.props.autostart).toBe(false);
  });

  it("likes the audio on screen while the next one loads", async () => {
    await renderQueue();
    mockAudios.incrementLike.mockResolvedValue(1);
    mockAudios.get.mockImplementation(() => new Promise(() => {}));
    await act(async () => audioPlayer.props.onNext());
    fireEvent.click(screen.getByRole("button", { name: "Likes" }));
    await waitFor(() => expect(mockAudios.incrementLike).toHaveBeenCalledWith(14));
  });

  it("does not start playback for a move from an audio that opened paused", async () => {
    await renderQueue();
    act(() => audioPlayer.props.onPlaybackStateChange(true));
    // Any way of opening another audio replaces the source without a pause event.
    fireEvent.click(screen.getByRole("button", { name: "Open 15" }));
    await screen.findByText("Audio Player Second song");
    expect(audioPlayer.props.autostart).toBe(false);
    act(() => audioPlayer.props.onNext());
    await screen.findByText("Audio Player Third song");
    expect(audioPlayer.props.autostart).toBe(false);
  });

  it("moves on to the next audio after deleting the current one", async () => {
    await renderQueue();
    await deleteShownAudio();
    await waitFor(() =>
      expect(mockNavigateToUrl).toHaveBeenCalledWith("/audio/15", expect.objectContaining({ replace: true })),
    );
    expect(mockAudios.delete).toHaveBeenCalledWith(14, expect.anything());
    expect(mockGoToOrigin).not.toHaveBeenCalled();
  });

  it("keeps playing after deleting the current audio", async () => {
    await renderQueue();
    act(() => audioPlayer.props.onPlaybackStateChange(true));
    await deleteShownAudio();
    await screen.findByText("Audio Player Second song");
    expect(audioPlayer.props.autostart).toBe(true);
  });

  it("leaves the page after deleting the last queued audio", async () => {
    await renderQueue({ openId: 16 });
    await deleteShownAudio();
    await waitFor(() => expect(mockGoToOrigin).toHaveBeenCalled());
    expect(mockNavigateToUrl).not.toHaveBeenCalled();
  });
});

describe("Text queue", () => {
  const titles: Record<number, string> = { 22: "First text", 23: "Second text", 24: "Third text" };

  function QueuedTextPage({ ids, openId }: { ids: number[]; openId: number }) {
    const [id, setId] = useState(openId);
    const { setQueue } = useTextQueue();
    useEffect(() => setQueue(ids, openId), [ids, openId, setQueue]);
    // navigateToUrl is how the page replaces a deleted text's history entry.
    useEffect(() => {
      mockNavigateToUrl.mockImplementation((url: string) => setId(Number(url.split("/").at(-1))));
    }, []);
    return (
      <>
        <button onClick={() => setId(22)}>Open 22</button>
        <TextDetailPage id={id} onNavigate={(route) => setId(route.id)} />
      </>
    );
  }

  async function renderQueue(ids = [22, 23, 24], openId = 22) {
    mockTexts.get.mockImplementation(async (id: number) => buildText({ id, title: titles[id], organized: false }));
    mockTexts.content.mockImplementation(async (id: number) => ({
      content: `Body of ${titles[id]}`,
      format: "txt",
      renderMode: "plain",
    }));
    mockTexts.delete.mockResolvedValue(undefined);
    renderWithQueryClient(<QueuedTextPage ids={ids} openId={openId} />);
    await screen.findByText(`Body of ${titles[openId]}`);
  }

  async function deleteCurrent() {
    fireEvent.click(screen.getByTitle("More actions"));
    fireEvent.click(screen.getByRole("button", { name: "Delete" }));
    fireEvent.click(screen.getByRole("button", { name: "Delete Text" }));
  }

  afterEach(() => {
    vi.clearAllMocks();
    sessionStorage.clear();
    mockTexts.get.mockReset();
    mockTexts.content.mockReset();
  });

  it("moves through the queue with the buttons and stops at its ends", async () => {
    await renderQueue([22, 23]);
    expect(screen.getByRole("button", { name: "Previous text" })).toBeDisabled();
    fireEvent.click(screen.getByRole("button", { name: "Next text" }));

    expect(await screen.findByText("Body of Second text")).toBeInTheDocument();
    expect(screen.getByTitle("Show selected queue")).toHaveTextContent("2/2");
    expect(screen.getByRole("button", { name: "Next text" })).toBeDisabled();

    fireEvent.click(screen.getByRole("button", { name: "Previous text" }));
    expect(await screen.findByText("Body of First text")).toBeInTheDocument();
  });

  it("follows the page when it goes back to a queued text", async () => {
    await renderQueue();
    fireEvent.click(screen.getByRole("button", { name: "Next text" }));
    await screen.findByText("Body of Second text");
    fireEvent.click(screen.getByRole("button", { name: "Open 22" }));
    await screen.findByText("Body of First text");
    expect(screen.getByTitle("Show selected queue")).toHaveTextContent("1/3");
  });

  it("opens a text chosen in the queue panel, which has no auto-advance, and clears the queue", async () => {
    await renderQueue();
    fireEvent.click(screen.getByTitle("Show selected queue"));
    expect(screen.getByText("Reading Queue")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Auto" })).not.toBeInTheDocument();

    fireEvent.click(screen.getByRole("button", { name: /Text 24/ }));
    await screen.findByText("Body of Third text");
    expect(screen.getByTitle("Show selected queue")).toHaveTextContent("3/3");

    fireEvent.click(screen.getByRole("button", { name: "Clear" }));
    expect(screen.queryByTitle("Show selected queue")).not.toBeInTheDocument();
  });

  it("acts on the text on screen while the next one loads", async () => {
    await renderQueue();
    let saved!: () => void;
    let load!: () => void;
    mockTexts.update.mockImplementation(
      (id: number) =>
        new Promise((resolve) => (saved = () => resolve(buildText({ id, title: titles[id], organized: true })))),
    );
    mockTexts.incrementLike.mockResolvedValue(1);
    mockTexts.get.mockImplementation(
      (id: number) =>
        new Promise((resolve) => (load = () => resolve(buildText({ id, title: titles[id], organized: false })))),
    );
    await act(async () => fireEvent.click(screen.getByRole("button", { name: "Next text" })));
    expect(screen.getByText("Body of First text")).toBeInTheDocument();
    const loadSecond = load;

    fireEvent.click(screen.getByRole("button", { name: "Likes" }));
    fireEvent.click(screen.getByTitle("Mark organized"));
    await waitFor(() => expect(mockTexts.update).toHaveBeenCalledWith(22, { organized: true }));
    expect(mockTexts.incrementLike).toHaveBeenCalledWith(22);

    await act(async () => loadSecond());
    await screen.findByText("Body of Second text");
    await act(async () => {
      saved();
      // Let the reply reach the cache and the page before looking.
      await new Promise((resolve) => setTimeout(resolve, 50));
    });
    expect(screen.getByText("Body of Second text")).toBeInTheDocument();
    expect(screen.getByTitle("Mark organized")).toBeInTheDocument();
  });

  it("counts the time each text was open for that text", async () => {
    await renderQueue();
    fireEvent.click(screen.getByRole("button", { name: "Next text" }));
    await screen.findByText("Body of Second text");
    expect(mockPlayback.recordIntervals).toHaveBeenCalledTimes(1);
    expect(mockPlayback.recordIntervals).toHaveBeenCalledWith(
      expect.objectContaining({ hostType: "text", hostId: 22, state: "ended" }),
    );
  });

  it("moves on to the next text after deleting the current one", async () => {
    await renderQueue();
    await deleteCurrent();
    expect(await screen.findByText("Body of Second text")).toBeInTheDocument();
    expect(mockTexts.delete).toHaveBeenCalledWith(22, expect.anything());
    expect(mockNavigateToUrl).toHaveBeenCalledWith("/text/23", expect.objectContaining({ replace: true }));
    expect(screen.getByTitle("Show selected queue")).toHaveTextContent("1/2");
    expect(mockGoToOrigin).not.toHaveBeenCalled();
  });

  /** Presses Next and leaves the next text loading; returns the function that lets it arrive. */
  async function startNext() {
    let load!: () => void;
    mockTexts.get.mockImplementation(
      (id: number) => new Promise((resolve) => (load = () => resolve(buildText({ id, title: titles[id] })))),
    );
    await act(async () => fireEvent.click(screen.getByRole("button", { name: "Next text" })));
    return load;
  }

  it("closes a delete dialog opened for the text on screen when the next one arrives", async () => {
    await renderQueue();
    const load = await startNext();
    fireEvent.click(screen.getByTitle("More actions"));
    fireEvent.click(screen.getByRole("button", { name: "Delete" }));
    expect(screen.getByText(/Delete "First text"/)).toBeInTheDocument();

    await act(async () => load());
    await screen.findByText("Body of Second text");
    expect(screen.queryByText(/This cannot be undone/)).not.toBeInTheDocument();
  });

  it("deletes the text on screen while the next one loads, and stays with the next one", async () => {
    await renderQueue();
    const load = await startNext();
    await deleteCurrent();
    await waitFor(() => expect(mockTexts.delete).toHaveBeenCalledWith(22, expect.anything()));
    await waitFor(() => expect(screen.queryByText(/This cannot be undone/)).not.toBeInTheDocument());

    await act(async () => load());
    await screen.findByText("Body of Second text");
    expect(mockTexts.delete).toHaveBeenCalledTimes(1);
    expect(mockGoToOrigin).not.toHaveBeenCalled();
    expect(mockNavigateToUrl).not.toHaveBeenCalled();
  });

  it("keeps the next text's edit form open when the save of the previous one finishes", async () => {
    await renderQueue();
    let saved!: () => void;
    mockTexts.update.mockImplementation(
      () => new Promise((resolve) => (saved = () => resolve(buildText({ title: "Renamed" })))),
    );
    fireEvent.click(screen.getByRole("tab", { name: "Edit" }));
    fireEvent.change(screen.getByDisplayValue("First text"), { target: { value: "Renamed" } });
    fireEvent.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() => expect(mockTexts.update).toHaveBeenCalled());

    fireEvent.click(screen.getByRole("button", { name: "Next text" }));
    fireEvent.change(await screen.findByDisplayValue("Second text"), { target: { value: "Unsaved draft" } });
    await act(async () => {
      saved();
      // Let the reply reach the page before looking.
      await new Promise((resolve) => setTimeout(resolve, 50));
    });
    expect(screen.getByDisplayValue("Unsaved draft")).toBeInTheDocument();
  });

  it("does not open the next text once the user has left while its list page loads", async () => {
    let answer!: () => void;
    const onNavigate = vi.fn();
    mockTexts.get.mockImplementation(async (id: number) => buildText({ id, title: titles[id] }));
    mockTexts.content.mockResolvedValue({ content: "Body", format: "txt", renderMode: "plain" });
    function LeavablePage() {
      const [open, setOpen] = useState(true);
      const { setQueue } = useTextQueue();
      useEffect(
        () =>
          setQueue([22], 22, undefined, {
            startIndex: 0,
            totalCount: 2,
            loadNext: () =>
              new Promise((resolve) => {
                answer = () => resolve({ items: [{ id: 23 }], hasMore: false, totalCount: 2 });
              }),
          }),
        [setQueue],
      );
      return (
        <>
          <button onClick={() => setOpen(false)}>Leave</button>
          {open ? <TextDetailPage id={22} onNavigate={onNavigate} /> : null}
        </>
      );
    }
    renderWithQueryClient(<LeavablePage />);
    fireEvent.click(await screen.findByRole("button", { name: "Next text" }));
    fireEvent.click(screen.getByRole("button", { name: "Leave" }));
    await act(async () => {
      answer();
      await new Promise((resolve) => setTimeout(resolve, 0));
    });
    expect(onNavigate).not.toHaveBeenCalled();
  });

  it("moves with the [ and ] keys", async () => {
    await renderQueue();
    fireEvent.keyDown(document, { key: "]" });
    expect(await screen.findByText("Body of Second text")).toBeInTheDocument();
    fireEvent.keyDown(document, { key: "[" });
    expect(await screen.findByText("Body of First text")).toBeInTheDocument();
  });

  it("leaves the page after deleting the last queued text", async () => {
    await renderQueue([22, 23], 23);
    await deleteCurrent();
    await waitFor(() => expect(mockGoToOrigin).toHaveBeenCalled());
  });
});
