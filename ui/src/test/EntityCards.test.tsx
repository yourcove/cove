import {
  act,
  fireEvent,
  render as renderWithoutProviders,
  screen,
  waitFor,
  within,
  type RenderOptions,
} from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";

vi.mock("../components/Rating", () => ({
  RatingBanner: () => null,
  RatingBadge: () => null,
}));

import {
  AudioTile,
  GalleryPreviewList,
  GalleryTile,
  GroupTile,
  hasImageReferences,
  ImageTile,
  PerformerTile,
  StudioHeaderImage,
  TextTile,
  VideoCard,
  VideoCardPopovers,
  VideoTile,
} from "../components/EntityCards";
import { fileOps, images, tags as tagsApi } from "../api/client";
import { DetailsTab, FileInfoTab } from "../pages/VideoDetailPage";
import { performers } from "../api/client";
import { mediaCacheRevision } from "../api/mediaCacheRevisions";

const videoFile = {
  id: 10,
  basename: "alpha.mp4",
  path: "C:\\library\\alpha.mp4",
  size: 1_048_576,
  duration: 120,
  width: 1920,
  height: 1080,
  frameRate: 29.97,
  bitRate: 2_400_000,
  videoCodec: "H264",
  audioCodec: "AAC",
  format: "mp4",
  fingerprints: [],
};

const baseVideo = {
  id: 42,
  title: "Sample Video",
  updatedAt: "2024-01-12T00:00:00Z",
  files: [videoFile],
  performers: [],
  groups: [],
  galleries: [],
  tags: [],
  studioName: null,
  studioId: null,
  resumeTime: 0,
  rating: null,
  likeCounter: 1,
  organized: false,
  details: null,
  date: null,
  playCount: 0,
};

const baseGallery = {
  id: 7,
  title: "Sample Gallery",
  date: null,
  details: null,
  photographer: null,
  organized: false,
  coverPath: undefined,
  studioId: null,
  studioName: null,
  urls: [],
  tags: [],
  performers: [],
  imageCount: 12,
  videoCount: 3,
  videoIds: [],
  folderPath: null,
  files: [],
  customFields: undefined,
  createdAt: "2024-01-11T00:00:00Z",
  updatedAt: "2024-01-12T00:00:00Z",
};

// Cards render BookmarkButton, which needs a QueryClientProvider. The wrapper also applies on rerender.
function render(ui: React.ReactElement, options?: RenderOptions) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return renderWithoutProviders(ui, {
    wrapper: ({ children }) => <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>,
    ...options,
  });
}

beforeEach(() => {
  vi.restoreAllMocks();
  vi.stubGlobal(
    "IntersectionObserver",
    class {
      observe() {}
      disconnect() {}
      unobserve() {}
    },
  );
});

afterEach(() => {
  vi.useRealTimers();
  vi.unstubAllGlobals();
});

describe("VideoCard navigation", () => {
  it("displays the filename and hover controls for an untitled list result with tag IDs", () => {
    const video = {
      ...baseVideo,
      title: null,
      tagIds: [42],
      performers: [{ id: 9, name: "Test performer", imagePath: null }],
    };
    render(<VideoCard video={video as any} onClick={vi.fn()} />);
    expect(screen.getByText("alpha.mp4")).toBeInTheDocument();
    expect(screen.getByTitle("Tags")).toBeInTheDocument();
    expect(screen.getByTitle("Performers")).toBeInTheDocument();
    expect(screen.queryByText("Untitled")).not.toBeInTheDocument();
  });

  it("uses the first available file on tiles but prefers a matching primary file", () => {
    const video = {
      ...baseVideo,
      title: null,
      primaryFileId: 999,
      files: [videoFile, { ...videoFile, id: 11, basename: "beta.mp4" }],
    };
    const { rerender } = render(<VideoTile video={video as any} onClick={vi.fn()} />);
    expect(screen.getByText("alpha.mp4")).toBeInTheDocument();
    rerender(<VideoTile video={{ ...video, primaryFileId: 11 } as any} onClick={vi.fn()} />);
    expect(screen.getByText("beta.mp4")).toBeInTheDocument();
  });

  it("shows the video placeholder when the cover image fails to load", () => {
    const { container } = render(<VideoCard video={baseVideo as any} onClick={vi.fn()} />);

    fireEvent.error(container.querySelector(".video-card-preview-image")!);

    expect(container.querySelector(".video-card-cover-fallback")).toBeVisible();
    expect(container.querySelector(".video-card-preview-image")).not.toBeInTheDocument();
  });

  it("renders the main video surface as a real link", () => {
    const onClick = vi.fn();
    render(<VideoCard video={baseVideo as any} onClick={onClick} />);

    expect(screen.getByRole("link", { name: /Open video Sample Video/i })).toHaveAttribute("href", "/video/42");
    expect(onClick).not.toHaveBeenCalled();
  });

  it("navigates in-place on a plain left click through the video link", () => {
    const onClick = vi.fn();
    render(<VideoCard video={baseVideo as any} onClick={onClick} />);

    fireEvent.click(screen.getByRole("link", { name: /Open video Sample Video/i }));

    expect(onClick).toHaveBeenCalledTimes(1);
  });

  it("lets modified clicks fall through to normal browser link behavior", () => {
    const onClick = vi.fn();
    render(<VideoCard video={baseVideo as any} onClick={onClick} />);

    fireEvent.click(screen.getByRole("link", { name: /Open video Sample Video/i }), { ctrlKey: true });

    expect(onClick).not.toHaveBeenCalled();
  });

  it("renders performer badges as real links without triggering video navigation on modified clicks", () => {
    const onClick = vi.fn();
    const onNavigate = vi.fn();

    render(
      <VideoCard
        video={
          {
            ...baseVideo,
            performers: [{ id: 7, name: "Alice Example", imagePath: null }],
          } as any
        }
        onClick={onClick}
        onNavigate={onNavigate}
      />,
    );

    const performerLink = screen.getByRole("link", { name: /Alice Example/i });
    fireEvent.click(performerLink, { ctrlKey: true });

    expect(performerLink).toHaveAttribute("href", "/performer/7");
    expect(onClick).not.toHaveBeenCalled();
    expect(onNavigate).not.toHaveBeenCalled();
  });

  it("renders performer popover items as real links", () => {
    vi.useFakeTimers();

    render(
      <VideoCardPopovers
        video={
          {
            ...baseVideo,
            performers: [{ id: 9, name: "Popover Performer", imagePath: null }],
          } as any
        }
      />,
    );

    fireEvent.mouseEnter(screen.getByTitle("Performers"));
    act(() => {
      vi.advanceTimersByTime(250);
    });

    expect(screen.getByRole("link", { name: /Popover Performer/i })).toHaveAttribute("href", "/performer/9");
  });

  it("navigates to gallery popover items when no navigation callback is provided", () => {
    window.history.replaceState(null, "", "/images");
    render(<GalleryPreviewList galleries={[{ id: 17, title: "Linked Gallery" }]} />);

    fireEvent.click(screen.getByRole("link", { name: "Linked Gallery" }));

    expect(window.location.pathname).toBe("/gallery/17");
    window.history.replaceState(null, "", "/");
  });

  it("does not create hover media for tag references without an image", () => {
    vi.useFakeTimers();
    const fetchMock = vi.fn<typeof fetch>(
      async () => new Response(JSON.stringify([]), { status: 200, headers: { "Content-Type": "application/json" } }),
    );
    vi.stubGlobal("fetch", fetchMock);

    render(
      <VideoCardPopovers
        video={
          {
            ...baseVideo,
            tags: [
              { id: 9, name: "Featured", description: "List preview", videoCount: 12, hasImage: false },
              { id: 10, name: "Second tag", hasImage: true },
            ],
          } as any
        }
      />,
    );

    fireEvent.mouseEnter(screen.getByTitle("Tags"));
    act(() => {
      vi.advanceTimersByTime(250);
    });
    fireEvent.mouseEnter(screen.getByRole("link", { name: "Featured" }));

    expect(screen.getByRole("link", { name: "Featured" })).toHaveAttribute("href", "/tag/9");
    expect(screen.getByRole("link", { name: "Featured" }).closest(".space-y-1")).not.toBeNull();
    expect(screen.queryByRole("tooltip", { name: "Media for Featured" })).not.toBeInTheDocument();
    // The description still gets a popup, without media.
    expect(screen.getByRole("tooltip", { name: "About Featured" })).toHaveTextContent("List preview");
    expect(screen.queryByRole("img", { name: "Featured" })).not.toBeInTheDocument();
    fireEvent.mouseEnter(screen.getByRole("link", { name: "Second tag" }));
    expect(screen.getByRole("img", { name: "Second tag" })).toHaveAttribute(
      "src",
      `/api/tags/10/image?max=640&r=${mediaCacheRevision("entityImages").r}`,
    );
    expect(fetchMock.mock.calls.some(([url]) => String(url).startsWith("/api/tags/"))).toBe(false);
  });

  it("renders a likes counter instead of the legacy O badge", () => {
    render(
      <VideoCard
        video={baseVideo as any}
        engagement={{
          hostId: 42,
          isFavorite: false,
          resumeTime: 0,
          playDuration: 0,
          playCount: 0,
          likeCount: 1,
          derivedLikeCount: 0,
          pageVisitCount: 0,
          completeCount: 0,
        }}
        onClick={vi.fn()}
      />,
    );

    expect(screen.getByTitle("Likes: 1")).toBeInTheDocument();
    expect(screen.queryByText(/^O$/)).not.toBeInTheDocument();
  });

  it("does not render a favorite card control when the card is not favorited", () => {
    render(
      <VideoCard
        video={baseVideo as any}
        engagement={{
          hostId: 42,
          isFavorite: false,
          resumeTime: 0,
          playDuration: 0,
          playCount: 0,
          likeCount: 0,
          derivedLikeCount: 0,
          pageVisitCount: 0,
          completeCount: 0,
        }}
        onClick={vi.fn()}
      />,
    );

    expect(screen.queryByTitle("Favorite")).not.toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Favorite" })).not.toBeInTheDocument();
  });

  it("renders a non-interactive favorite indicator when the card is favorited", () => {
    render(
      <VideoCard
        video={baseVideo as any}
        engagement={{
          hostId: 42,
          isFavorite: true,
          resumeTime: 0,
          playDuration: 0,
          playCount: 0,
          likeCount: 0,
          derivedLikeCount: 0,
          pageVisitCount: 0,
          completeCount: 0,
        }}
        onClick={vi.fn()}
      />,
    );

    expect(screen.getByTitle("Favorite")).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Favorite" })).not.toBeInTheDocument();
  });

  const clipVideo = { ...baseVideo, clipStartSec: 35, clipEndSec: 95 } as any;

  // The scrub zone is 100px wide, so clientX is the percentage along the video.
  function getScrubZone(container: HTMLElement) {
    const scrubZone = container.querySelector(".cursor-ew-resize") as HTMLDivElement;
    expect(scrubZone).not.toBeNull();
    vi.spyOn(scrubZone, "getBoundingClientRect").mockReturnValue({
      x: 0,
      y: 0,
      left: 0,
      top: 0,
      right: 100,
      bottom: 40,
      width: 100,
      height: 40,
      toJSON: () => ({}),
    } as DOMRect);
    return scrubZone;
  }

  it("shows the hovered absolute timestamp above the video scrub preview bar", () => {
    // Hovering starts the sprite load. Keep it in flight so it cannot settle after this synchronous test.
    vi.stubGlobal(
      "fetch",
      vi.fn(() => new Promise<Response>(() => {})),
    );
    const { container } = render(<VideoCard video={clipVideo} onClick={vi.fn()} />);
    const scrubZone = getScrubZone(container);

    fireEvent.mouseEnter(scrubZone, { clientX: 50 });
    expect(screen.getByText("1:05")).toBeInTheDocument();

    fireEvent.mouseLeave(scrubZone);
    expect(screen.queryByText("1:05")).not.toBeInTheDocument();
  });

  it("opens the video at the clicked scrub time", () => {
    const onClick = vi.fn();
    const onNavigate = vi.fn();
    const { container } = render(<VideoCard video={clipVideo} onClick={onClick} onNavigate={onNavigate} />);
    const scrubZone = getScrubZone(container);

    fireEvent.mouseMove(scrubZone, { clientX: 50 });
    fireEvent.click(scrubZone, { clientX: 50 });

    expect(onNavigate).toHaveBeenCalledWith({ page: "video", id: 42, seekTo: 65 });
    expect(onClick).not.toHaveBeenCalled();
  });

  it("ignores modifier clicks on the scrub bar", () => {
    const onNavigate = vi.fn();
    const { container } = render(<VideoCard video={clipVideo} onClick={vi.fn()} onNavigate={onNavigate} />);

    fireEvent.click(getScrubZone(container), { clientX: 50, ctrlKey: true });

    expect(onNavigate).not.toHaveBeenCalled();
  });

  it("keeps scrub times inside the video at the far right edge", () => {
    const onNavigate = vi.fn();
    // A 60 second clip: 99.5% along is 59.7 seconds in, which must not round up to the clip end.
    const { container } = render(<VideoCard video={clipVideo} onClick={vi.fn()} onNavigate={onNavigate} />);

    fireEvent.click(getScrubZone(container), { clientX: 99.5 });

    expect(onNavigate).toHaveBeenCalledWith({ page: "video", id: 42, seekTo: 94 });
  });
});

describe("PerformerTile country flag", () => {
  it("keeps the name-row flag navigable while exposing only the country tooltip", async () => {
    vi.spyOn(performers, "countries").mockResolvedValue([
      { value: "CA", code: "CA", name: "Canada", performerCount: 1, isCustom: false },
    ]);
    const onClick = vi.fn();
    render(<PerformerTile performer={{ id: 7, name: "Card performer", country: "CA" }} onClick={onClick} />);

    const flag = await screen.findByLabelText("Canada");
    expect(flag).toHaveTextContent("🇨🇦");
    expect(flag).not.toHaveTextContent("Canada");
    expect(flag.closest("a")).toHaveAttribute("href", "/performer/7");
    expect(flag.closest("a")?.parentElement).toContainElement(screen.getByText("Card performer"));

    fireEvent.click(flag);
    expect(onClick).toHaveBeenCalledTimes(1);
  });
});

describe("PerformerTile", () => {
  it("shows the performer fallback instead of an image when no image is present", () => {
    const { container } = render(
      <PerformerTile performer={{ id: 7, name: "No Photo Performer", tags: [] }} onClick={vi.fn()} />,
    );

    expect(screen.getByRole("link", { name: /Open performer No Photo Performer/i })).toHaveAttribute(
      "href",
      "/performer/7",
    );
    expect(container.querySelector("img")).not.toBeInTheDocument();
  });

  it("shows the performer likes count", () => {
    render(<PerformerTile performer={{ id: 7, name: "Liked Performer", tags: [], likeCount: 4 }} onClick={vi.fn()} />);

    expect(screen.getByTitle("Likes: 4")).toBeInTheDocument();
  });

  it("shows exact ages for complete dates and possible ranges for partial dates", () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date("2037-03-02T12:00:00Z"));
    const { rerender } = render(
      <PerformerTile
        performer={{
          id: 7,
          name: "Summary Performer",
          gender: "Female",
          birthdate: "2000-09-10",
          tags: [],
          videoCount: 3,
          imageCount: 2,
        }}
        referenceDate="2026-09-09"
        onClick={vi.fn()}
      />,
    );

    expect(screen.getByText("25 years old")).toHaveAttribute("title", "2000-09-10, now 36 years old");
    expect(screen.getByRole("link", { name: "25 years old; 2000-09-10, now 36 years old" })).toHaveAttribute(
      "href",
      "/performer/7",
    );
    expect(screen.getByRole("link", { name: "25 years old; 2000-09-10, now 36 years old" })).toHaveAttribute(
      "tabindex",
      "-1",
    );
    expect(screen.getByLabelText("Female")).toBeInTheDocument();
    expect(
      screen.getByText("25 years old").compareDocumentPosition(screen.getByLabelText("Female")) &
        Node.DOCUMENT_POSITION_FOLLOWING,
    ).toBeTruthy();
    expect(screen.getByLabelText("Female").parentElement).toHaveClass("ml-auto");
    expect(screen.queryByText("2000-09-10")).not.toBeInTheDocument();
    expect(screen.getByTitle("Videos")).toHaveTextContent("3");
    expect(screen.getByTitle("Images")).toHaveTextContent("2");

    rerender(
      <PerformerTile
        performer={{ id: 7, name: "Summary Performer", birthdate: "2000", tags: [] }}
        referenceDate="2026-09-09"
        onClick={vi.fn()}
      />,
    );
    expect(screen.getByText("25–26 years old")).toBeInTheDocument();

    rerender(
      <PerformerTile
        performer={{ id: 7, name: "Summary Performer", birthdate: "2000-09", tags: [] }}
        referenceDate="2026-09"
        onClick={vi.fn()}
      />,
    );
    expect(screen.getByText("25–26 years old")).toBeInTheDocument();
  });

  it("shows current age when a card has no historical reference date", () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date("2037-03-02T12:00:00Z"));

    render(
      <PerformerTile
        performer={{ id: 7, name: "Summary Performer", birthdate: "2000-03-01", tags: [] }}
        onClick={vi.fn()}
      />,
    );

    expect(screen.getByText("37 years old")).toHaveAttribute("title", "2000-03-01, now 37 years old");
    expect(screen.queryByText("2000-03-01")).not.toBeInTheDocument();
  });

  it("uses age at death instead of a hypothetical current age", () => {
    vi.useFakeTimers();
    vi.setSystemTime(new Date("2037-03-02T12:00:00Z"));

    render(
      <PerformerTile
        performer={{ id: 7, name: "Summary Performer", birthdate: "1980-03-01", deathDate: "2020-02-29", tags: [] }}
        onClick={vi.fn()}
      />,
    );

    expect(screen.getByText("39 years old")).toHaveAttribute("title", "1980-03-01, 39 years old at death");
  });

  it.each([
    ["Male", "Male", "text-blue-400"],
    ["TransgenderFemale", "Transgender female", "text-pink-400"],
    ["TransgenderMale", "Transgender male", "text-blue-400"],
    ["Intersex", "Intersex", null],
    ["NonBinary", "Non-binary", "text-orange-400"],
  ])("shows an accessible icon for %s", (gender, label, colorClass) => {
    render(<PerformerTile performer={{ id: 7, name: "Summary Performer", gender, tags: [] }} onClick={vi.fn()} />);

    const icon = screen.getByLabelText(label);
    expect(icon).toHaveAttribute("title", label);
    expect(icon.closest("a")).toHaveAttribute("href", "/performer/7");
    expect(icon.closest("a")).toHaveAttribute("tabindex", "-1");
    expect(icon.closest("a")).toHaveClass("relative", "z-10", "ml-auto");
    expect([...icon.classList].filter((className) => className.startsWith("text-"))).toEqual(
      colorClass ? [colorClass] : [],
    );
  });

  it("does not render an empty foreground link for an unknown gender", () => {
    render(
      <PerformerTile
        performer={{ id: 7, name: "Summary Performer", gender: "UnknownValue", tags: [] }}
        onClick={vi.fn()}
      />,
    );

    expect(screen.getAllByRole("link")).toHaveLength(1);
    expect(screen.getByRole("link", { name: "Open performer Summary Performer" })).toHaveAttribute(
      "href",
      "/performer/7",
    );
  });
});

describe("GalleryTile", () => {
  it("shows a formatted gallery date below the title", () => {
    render(<GalleryTile gallery={{ ...baseGallery, date: "2024-01-15" } as any} onClick={vi.fn()} />);

    expect(screen.getByText("Sample Gallery")).toBeInTheDocument();
    expect(screen.getByText("2024-01-15")).toBeInTheDocument();
  });

  it("does not reserve date content when a gallery is undated", () => {
    const { container } = render(<GalleryTile gallery={baseGallery as any} onClick={vi.fn()} />);

    expect(container.querySelector(".card-body")).toHaveTextContent("Sample Gallery");
    expect(container.querySelector(".card-body p + p")).not.toBeInTheDocument();
  });

  it("shows the aggregate like count from gallery engagement", () => {
    const { container } = render(
      <GalleryTile gallery={baseGallery as any} engagement={{ likeCount: 6 } as any} onClick={vi.fn()} />,
    );

    expect(screen.getByTitle("Likes: 6")).toBeInTheDocument();
    expect(container.querySelector(".card-popovers")?.lastElementChild).toBe(screen.getByTitle("Likes: 6"));
  });

  it("uses media-enabled tag links in the shared reference popover", () => {
    vi.useFakeTimers();
    render(
      <GalleryTile
        gallery={
          { ...baseGallery, tags: [{ id: 19, name: "Animated Gallery Tag", imagePath: "/gallery-tag.jpg" }] } as any
        }
        onClick={vi.fn()}
      />,
    );

    fireEvent.mouseEnter(screen.getByTitle("Tags"));
    act(() => vi.advanceTimersByTime(250));
    fireEvent.mouseEnter(screen.getByRole("link", { name: "Animated Gallery Tag" }));

    expect(screen.getByRole("tooltip", { name: "Media for Animated Gallery Tag" })).toContainElement(
      screen.getByRole("img", { name: "Animated Gallery Tag" }),
    );
  });

  it("shows image and video counts once in the footer popovers", () => {
    const { container } = render(<GalleryTile gallery={baseGallery as any} onClick={vi.fn()} />);

    const imagesButton = screen.getByTitle("Images");
    const videosButton = screen.getByTitle("Videos");

    expect(imagesButton).toHaveTextContent("12");
    expect(imagesButton.querySelector("svg")).toBeInTheDocument();
    expect(videosButton).toHaveTextContent("3");
    expect(videosButton.querySelector("svg")).toBeInTheDocument();
    expect(screen.queryByLabelText("12 images")).not.toBeInTheDocument();
    expect(screen.queryByLabelText("3 videos")).not.toBeInTheDocument();
    expect(container.querySelector(".card-body")).not.toHaveTextContent("12 images");
  });

  it("uses a square media frame so gallery cards match image-card dimensions", () => {
    const { container } = render(<GalleryTile gallery={baseGallery as any} onClick={vi.fn()} />);

    expect(container.querySelector(".aspect-square")).toBeInTheDocument();
    expect(container.querySelector(".aspect-video")).not.toBeInTheDocument();
  });

  it("uses the effective gallery cover endpoint when no explicit cover path is present", () => {
    const { container } = render(<GalleryTile gallery={baseGallery as any} onClick={vi.fn()} />);

    expect((container.querySelector("img") as HTMLImageElement | null)?.getAttribute("src")).toContain(
      "/api/galleries/7/cover",
    );
  });

  it("scrubs only while the navigation overlay pointer is within the gallery media", async () => {
    const findSpy = vi.spyOn(images, "find").mockResolvedValue({ items: [{ id: 55 }], totalCount: 12 } as any);
    const { container } = render(<GalleryTile gallery={baseGallery as any} onClick={vi.fn()} />);
    const scrubber = screen.getByTestId("gallery-scrub-thumbnail");
    vi.spyOn(scrubber, "getBoundingClientRect").mockReturnValue({
      left: 10,
      right: 110,
      top: 20,
      bottom: 120,
      width: 100,
      height: 100,
    } as DOMRect);
    const overlay = container.querySelector('a[aria-label="Open gallery Sample Gallery"]')!;

    fireEvent.mouseMove(overlay, { clientX: 60, clientY: 160 });
    expect(findSpy).not.toHaveBeenCalled();

    fireEvent.mouseMove(overlay, { clientX: 60, clientY: 60 });
    await waitFor(() => expect(findSpy).toHaveBeenCalledOnce());
    await waitFor(() => expect(scrubber.querySelectorAll("img")).toHaveLength(2));
    fireEvent.load(scrubber.querySelectorAll("img")[1]!);
    expect(scrubber.querySelectorAll("img")).toHaveLength(1);

    fireEvent.mouseMove(overlay, { clientX: 60, clientY: 160 });
    expect(scrubber.querySelectorAll("img")).toHaveLength(1);
    expect((scrubber.querySelector("img") as HTMLImageElement).src).toContain("/api/galleries/7/cover");
  });

  it("shows the studio logo overlay and shared studio and performer popovers", () => {
    render(
      <GalleryTile
        gallery={
          {
            ...baseGallery,
            studioId: 9,
            studioName: "Studio Nine",
            performers: [{ id: 11, name: "Performer One", imagePath: null }],
          } as any
        }
        onClick={vi.fn()}
      />,
    );

    expect(screen.getByAltText("Studio Nine")).toHaveAttribute("src", expect.stringContaining("/api/studios/9/image"));
    expect(screen.getByTitle("Studio")).toBeInTheDocument();
    expect(screen.getByTitle("Performers")).toBeInTheDocument();
  });

  it("links the studio logo to the studio page", () => {
    const onNavigate = vi.fn();
    render(
      <GalleryTile
        gallery={{ ...baseGallery, studioId: 9, studioName: "Studio Nine" } as any}
        onClick={vi.fn()}
        onNavigate={onNavigate}
      />,
    );

    const studioLink = screen.getByRole("link", { name: "Studio Nine" });
    expect(studioLink).toHaveAttribute("href", "/studio/9");

    fireEvent.click(studioLink);
    expect(onNavigate).toHaveBeenCalledWith({ page: "studio", id: 9 });
  });
});

describe("StudioHeaderImage", () => {
  it("renders the studio logo as a link to the studio page", () => {
    const onNavigate = vi.fn();
    render(<StudioHeaderImage studioId={9} studioName="Studio Nine" onNavigate={onNavigate} />);

    const studioLink = screen.getByRole("link", { name: "Studio Nine" });
    expect(studioLink).toHaveAttribute("href", "/studio/9");
    expect(studioLink.querySelector("img")).toHaveAttribute("src", expect.stringContaining("/api/studios/9/image"));

    fireEvent.click(studioLink);
    expect(onNavigate).toHaveBeenCalledWith({ page: "studio", id: 9 });
  });

  it("leaves modified clicks to the browser so the studio can open in a new tab", () => {
    const onNavigate = vi.fn();
    render(<StudioHeaderImage studioId={9} studioName="Studio Nine" onNavigate={onNavigate} />);

    const notPrevented = fireEvent.click(screen.getByRole("link", { name: "Studio Nine" }), { ctrlKey: true });
    expect(notPrevented).toBe(true);
    expect(onNavigate).not.toHaveBeenCalled();
  });

  it("removes the link when the studio has no logo and retries for another studio", () => {
    const { container, rerender } = render(<StudioHeaderImage studioId={9} studioName="Studio Nine" />);

    fireEvent.error(screen.getByAltText("Studio Nine"));
    expect(container).toBeEmptyDOMElement();

    rerender(<StudioHeaderImage studioId={10} studioName="Studio Ten" />);
    expect(screen.getByRole("link", { name: "Studio Ten" })).toHaveAttribute("href", "/studio/10");
  });
});

describe("ImageTile", () => {
  it("uses media-enabled tag links in its tag popover", () => {
    vi.useFakeTimers();
    render(
      <ImageTile
        image={
          {
            id: 3,
            title: "Sample Image",
            organized: false,
            urls: [],
            tags: [{ id: 23, name: "Animated Image Tag", imagePath: "/image-tag.jpg" }],
            performers: [],
            galleryCount: 0,
            galleryIds: [],
            galleries: [],
            files: [],
            createdAt: "",
            updatedAt: "",
          } as any
        }
        onClick={vi.fn()}
      />,
    );

    fireEvent.mouseEnter(screen.getByTitle("Tags"));
    act(() => vi.advanceTimersByTime(250));
    fireEvent.mouseEnter(screen.getByRole("link", { name: "Animated Image Tag" }));

    expect(screen.getByRole("tooltip", { name: "Media for Animated Image Tag" })).toContainElement(
      screen.getByRole("img", { name: "Animated Image Tag" }),
    );
  });

  it("shows the tag badge for a list entry that carries only tag ids and resolves them when opened", async () => {
    const lookup = vi.spyOn(tagsApi, "lookup").mockResolvedValue([
      { id: 23, name: "Listed Tag", favorite: false, hasImage: false },
      { id: 24, name: "Other Listed Tag", favorite: false, hasImage: false },
    ]);
    render(
      <ImageTile
        image={
          {
            id: 3,
            title: "Sample Image",
            organized: false,
            urls: [],
            tags: [],
            tagIds: [23, 24],
            performers: [],
            galleryCount: 0,
            galleryIds: [],
            galleries: [],
            files: [],
            createdAt: "",
            updatedAt: "",
          } as any
        }
        onClick={vi.fn()}
      />,
    );

    const tagsButton = screen.getByTitle("Tags");
    expect(tagsButton).toHaveTextContent("2");
    expect(lookup).not.toHaveBeenCalled();

    fireEvent.click(tagsButton);

    expect(await screen.findByRole("link", { name: "Listed Tag" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Other Listed Tag" })).toBeInTheDocument();
    expect(lookup).toHaveBeenCalledTimes(1);
  });
});

describe("hasImageReferences", () => {
  it("counts a list entry's tag ids as references", () => {
    expect(hasImageReferences({ tags: [], tagIds: [23], performers: [], galleryCount: 0, groups: [] })).toBe(true);
    expect(hasImageReferences({ tags: [], tagIds: [], performers: [], galleryCount: 0, groups: [] })).toBe(false);
  });
});

describe.each([
  {
    name: "AudioTile",
    renderTile: (relations: Record<string, unknown> = {}) =>
      render(
        <AudioTile
          audio={
            {
              id: 81,
              title: "Sample Audio",
              date: "2026-08-20",
              maxDuration: 90,
              hasVideoFiles: false,
              tracks: [],
              files: [],
              performers: [],
              tags: [],
              groups: [],
              organized: false,
              ...relations,
            } as any
          }
          onClick={vi.fn()}
          onNavigate={vi.fn()}
        />,
      ),
  },
  {
    name: "TextTile",
    renderTile: (relations: Record<string, unknown> = {}) =>
      render(
        <TextTile
          text={
            {
              id: 82,
              title: "Sample Text",
              date: "2026-08-20",
              files: [],
              performers: [],
              tags: [],
              groups: [],
              organized: false,
              ...relations,
            } as any
          }
          onClick={vi.fn()}
          onNavigate={vi.fn()}
        />,
      ),
  },
])("$name video-card parity", ({ renderTile }) => {
  it("uses the video-card studio overlay and body metadata treatment", () => {
    const { container } = renderTile({ studioId: 9, studioName: "Studio Nine" });

    const studioLink = screen.getByRole("link", { name: "Studio Nine" });
    expect(studioLink).toHaveAttribute("href", "/studio/9");
    expect(studioLink.closest("[data-studio-overlay]")).toHaveClass("absolute", "right-0", "top-0");
    expect(studioLink.querySelector("img")).toHaveAttribute("src", expect.stringContaining("/api/studios/9/image"));
    expect(container.querySelector(".card-body")).toHaveTextContent("2026-08-20");
    expect(container.querySelector(".card-body")).toHaveTextContent("Studio Nine");

    const logo = studioLink.querySelector("img")!;
    fireEvent.error(logo);
    expect(logo).toHaveStyle({ display: "none" });
    expect(studioLink.querySelector("span")).not.toHaveStyle({ display: "none" });
  });

  it("shows performers directly and repeats relation counts in the standard separated footer", () => {
    const { container } = renderTile({
      performers: [{ id: 11, name: "Performer One", imagePath: null }],
      tags: [{ id: 12, name: "Tag One" }],
      groups: [{ id: 13, name: "Group One" }],
    });

    expect(container.querySelector(".performer-badge")).toHaveTextContent("Performer One");
    expect(screen.getByTitle("Performers")).toHaveTextContent("1");
    expect(screen.getByTitle("Tags")).toHaveTextContent("1");
    expect(screen.getByTitle("Groups")).toHaveTextContent("1");
    expect(container.querySelector(".card-popovers")?.previousElementSibling).toBeInstanceOf(HTMLHRElement);
  });

  it("keeps the standard empty footer and omits studio space without a studio", () => {
    const { container } = renderTile();

    expect(container.querySelector("[data-studio-overlay]")).not.toBeInTheDocument();
    expect(container.querySelector(".card-popovers")).toBeInTheDocument();
  });
});

describe("AudioTile nested navigation", () => {
  it.each([
    ["studio overlay", () => screen.getByRole("link", { name: "Studio Nine" })],
    ["performer badge", (container: HTMLElement) => container.querySelector(".performer-badge")!],
    ["relation footer", (container: HTMLElement) => container.querySelector(".card-popovers")!],
  ])("does not start hover playback when the pointer moves onto the %s", (_label, getTarget) => {
    vi.useFakeTimers();
    const play = vi.spyOn(HTMLMediaElement.prototype, "play").mockResolvedValue();
    vi.spyOn(HTMLMediaElement.prototype, "pause").mockImplementation(() => {});
    const { container } = render(
      <AudioTile
        audio={
          {
            id: 81,
            title: "Sample Audio",
            studioId: 9,
            studioName: "Studio Nine",
            maxDuration: 90,
            hasVideoFiles: false,
            tracks: [],
            files: [],
            performers: [{ id: 11, name: "Performer One", imagePath: null }],
            tags: [{ id: 12, name: "Tag One" }],
            groups: [],
            organized: false,
          } as any
        }
        onClick={vi.fn()}
        onNavigate={vi.fn()}
      />,
    );

    fireEvent.mouseEnter(container.querySelector("article")!);
    act(() => vi.advanceTimersByTime(500));
    fireEvent.mouseEnter(getTarget(container));
    act(() => vi.advanceTimersByTime(1100));

    expect(play).not.toHaveBeenCalled();
  });
});

describe("GroupTile", () => {
  it("uses hover popovers for dynamic mixed group counts", async () => {
    const fetchMock = vi.fn(
      async () =>
        new Response(
          JSON.stringify({
            items: [
              {
                id: -1,
                groupId: 4,
                orderIndex: 0,
                kind: "video",
                videoId: 10,
                videoTitle: "Dynamic Video",
                hostType: "video",
                hostId: 10,
                title: "Dynamic Video",
                createdAt: "2026-05-01T00:00:00Z",
                updatedAt: "2026-05-01T00:00:00Z",
              },
              {
                id: -2,
                groupId: 4,
                orderIndex: 1,
                kind: "image",
                imageId: 20,
                imageTitle: "Group Image",
                hostType: "image",
                hostId: 20,
                title: "Group Image",
                createdAt: "2026-05-01T00:00:00Z",
                updatedAt: "2026-05-01T00:00:00Z",
              },
              {
                id: -3,
                groupId: 4,
                orderIndex: 2,
                kind: "audio",
                hostType: "audio",
                hostId: 30,
                title: "Group Audio",
                createdAt: "2026-05-01T00:00:00Z",
                updatedAt: "2026-05-01T00:00:00Z",
              },
              {
                id: -4,
                groupId: 4,
                orderIndex: 3,
                kind: "text",
                hostType: "text",
                hostId: 40,
                title: "Group Text",
                createdAt: "2026-05-01T00:00:00Z",
                updatedAt: "2026-05-01T00:00:00Z",
              },
              {
                id: -5,
                groupId: 4,
                orderIndex: 4,
                kind: "segment",
                hostType: "segment",
                hostId: 50,
                title: "Group Segment",
                createdAt: "2026-05-01T00:00:00Z",
                updatedAt: "2026-05-01T00:00:00Z",
              },
            ],
            totalCount: 5,
            page: 1,
            perPage: 0,
          }),
          { status: 200 },
        ),
    );
    vi.stubGlobal("fetch", fetchMock);

    render(
      <GroupTile
        group={
          {
            id: 4,
            name: "Mixed Dynamic Group",
            kind: "dynamic",
            frontImagePath: null,
            tags: [],
            videoCount: 1,
            imageCount: 1,
            audioCount: 1,
            textCount: 1,
            segmentCount: 1,
            subGroupCount: 0,
            itemCount: 5,
            createdAt: "2026-05-01T00:00:00Z",
            updatedAt: "2026-05-01T00:00:00Z",
          } as any
        }
        onClick={vi.fn()}
      />,
    );

    expect(screen.getByTitle("Videos").tagName).toBe("BUTTON");
    expect(screen.getByTitle("Images").tagName).toBe("BUTTON");
    expect(screen.getByTitle("Audios").tagName).toBe("BUTTON");
    expect(screen.getByTitle("Texts").tagName).toBe("BUTTON");
    expect(screen.getByTitle("Segments").tagName).toBe("BUTTON");

    fireEvent.mouseEnter(screen.getByTitle("Videos"));

    expect(await screen.findByText("Dynamic Video")).toBeInTheDocument();
    expect(fetchMock).toHaveBeenCalledWith(
      "/api/groups/4/items/page?page=1&perPage=0&sort=order&direction=asc",
      expect.any(Object),
    );
  });
});

describe("FileInfoTab", () => {
  it.each([
    { canDeleteFromDisk: false, action: "Remove record", fromDisk: false },
    { canDeleteFromDisk: true, action: "Remove record", fromDisk: false },
    { canDeleteFromDisk: true, action: "Delete from disk", fromDisk: true },
  ])(
    "requires an explicit file deletion choice ($action, disk permission $canDeleteFromDisk)",
    async ({ canDeleteFromDisk, action, fromDisk }) => {
      const deleteFile = vi.spyOn(fileOps, "delete").mockResolvedValue(undefined);
      try {
        render(
          <FileInfoTab
            files={[videoFile, { ...videoFile, id: 11, basename: "beta.mp4" }]}
            primaryFileId={10}
            canDeleteFiles
            canDeleteFromDisk={canDeleteFromDisk}
          />,
        );

        const open = screen.getByRole("button", { name: "Delete video file" });
        fireEvent.click(open);
        const dialog = screen.getByRole("dialog", { name: "Delete video file" });
        expect(within(dialog).getByText(/beta.mp4/)).toBeInTheDocument();
        expect(Boolean(within(dialog).queryByRole("button", { name: "Delete from disk" }))).toBe(canDeleteFromDisk);
        fireEvent.click(within(dialog).getByRole("button", { name: "Cancel" }));
        expect(dialog).not.toBeInTheDocument();
        expect(deleteFile).not.toHaveBeenCalled();

        fireEvent.click(open);
        fireEvent.keyDown(screen.getByRole("dialog", { name: "Delete video file" }), { key: "Escape" });
        expect(screen.queryByRole("dialog", { name: "Delete video file" })).not.toBeInTheDocument();
        expect(deleteFile).not.toHaveBeenCalled();

        fireEvent.click(open);
        fireEvent.click(screen.getByRole("button", { name: action }));
        await waitFor(() => expect(deleteFile).toHaveBeenCalledExactlyOnceWith(11, fromDisk));
      } finally {
        deleteFile.mockRestore();
      }
    },
  );

  it("renders every underlying video file", () => {
    render(
      <FileInfoTab
        files={
          [
            videoFile,
            {
              ...videoFile,
              id: 11,
              basename: "beta.mp4",
              path: "D:\\archive\\beta.mp4",
            },
          ] as any
        }
      />,
    );

    expect(screen.getByText("C:\\library\\alpha.mp4")).toBeInTheDocument();
    expect(screen.getByText("D:\\archive\\beta.mp4")).toBeInTheDocument();
    expect(screen.getByText("File 1 of 2")).toBeInTheDocument();
    expect(screen.getByText("File 2 of 2")).toBeInTheDocument();
  });

  it("links pHash fingerprints to an exact video filter isolated from saved list defaults", () => {
    const onNavigate = vi.fn();
    render(
      <FileInfoTab
        files={
          [
            {
              ...videoFile,
              fingerprints: [
                { type: "phash", value: "abc123" },
                { type: "oshash", value: "def456" },
              ],
            },
          ] as any
        }
        onNavigate={onNavigate}
      />,
    );

    const pHashLink = screen.getByRole("link", { name: "abc123" });
    expect(pHashLink).toHaveAttribute(
      "href",
      "/videos?q=&page=1&filters=%7B%22fingerprintCriterion%22%3A%7B%22type%22%3A%22phash%22%2C%22value%22%3A%22abc123%22%2C%22modifier%22%3A%22EQUALS%22%7D%7D",
    );
    expect(pHashLink.className).toContain("focus-visible:ring-2");
    expect(screen.queryByRole("link", { name: "def456" })).not.toBeInTheDocument();

    fireEvent.click(pHashLink);

    expect(onNavigate).toHaveBeenCalledWith({
      page: "videos",
      listFilter: { q: "", page: 1 },
      listObjectFilter: {
        fingerprintCriterion: { type: "phash", value: "abc123", modifier: "EQUALS" },
      },
    });
  });

  it("suspends the player while comparing and drops a comparison whose files have gone", () => {
    const files = [videoFile, { ...videoFile, id: 11, basename: "beta.mp4", path: "D:\\archive\\beta.mp4" }];
    const otherFiles = [{ ...videoFile, id: 20 }];
    vi.spyOn(HTMLMediaElement.prototype, "pause").mockImplementation(() => undefined);
    const onOpenChange = vi.fn();
    const tab = (list: typeof files, primary: number) => (
      <FileInfoTab
        sourceVideo={{ ...baseVideo, files: list, primaryFileId: primary } as any}
        files={list as any}
        videoId={42}
        primaryFileId={primary}
        onAlignmentDialogOpenChange={onOpenChange}
      />
    );
    const { rerender } = render(tab(files, 10));

    fireEvent.click(screen.getByRole("button", { name: "Compare with primary" }));
    expect(onOpenChange).toHaveBeenLastCalledWith(true);

    rerender(tab(otherFiles, 20));
    expect(screen.queryByRole("dialog", { name: "Compare with the primary file" })).not.toBeInTheDocument();
    expect(onOpenChange).toHaveBeenLastCalledWith(false);

    rerender(tab(files, 10));
    expect(screen.queryByRole("dialog", { name: "Compare with the primary file" })).not.toBeInTheDocument();
  });

  it("compares a file with the primary file in the duplicate finder's compare dialog", () => {
    const files = [videoFile, { ...videoFile, id: 11, basename: "beta.mp4", path: "D:\\archive\\beta.mp4" }];
    vi.spyOn(HTMLMediaElement.prototype, "pause").mockImplementation(() => undefined);
    render(
      <FileInfoTab
        sourceVideo={{ ...baseVideo, files, primaryFileId: 10 } as any}
        files={files as any}
        videoId={42}
        primaryFileId={10}
      />,
    );

    const compare = screen.getAllByRole("button", { name: "Compare with primary" });
    expect(compare).toHaveLength(1);
    fireEvent.click(compare[0]);

    const dialog = screen.getByRole("dialog", { name: "Compare with the primary file" });
    expect(within(dialog).queryByText("Keep")).not.toBeInTheDocument();
    expect(within(dialog).queryByText("Remove")).not.toBeInTheDocument();
    const sources = Array.from(dialog.querySelectorAll("video")).map((element) => element.getAttribute("src") ?? "");
    expect(sources).toHaveLength(2);
    expect(sources[0]).toContain("/stream/video/42");
    expect(sources[0]).toContain("fileId=10");
    expect(sources[1]).toContain("fileId=11");
  });
});

describe("DetailsTab performers", () => {
  it("shows performer age at video date and uses a paired grid for multiple performers", () => {
    const video = {
      ...baseVideo,
      date: "2024-01-12",
      remoteIds: [],
      urls: [],
      customFields: undefined,
      performers: [
        { id: 7, name: "Alice Example", birthdate: "2000-01-10", imagePath: null },
        { id: 8, name: "Beth Example", birthdate: "1998-03-01", imagePath: null },
      ],
    };

    render(<DetailsTab video={video as any} onNavigate={vi.fn()} />);

    expect(screen.getByText("24 years old")).toBeInTheDocument();

    const performerGrid = screen.getByText("Performers").nextElementSibling as HTMLElement;
    expect(performerGrid.className).toContain("grid");
    expect(performerGrid.className).toContain("grid-cols-2");

    expect(screen.getByRole("link", { name: /Alice Example/i }).className).toContain("absolute inset-0");
    expect(screen.getByRole("link", { name: /Beth Example/i }).className).toContain("absolute inset-0");
  });
});

describe("DetailsTab director", () => {
  it("navigates to videos with an exact director filter", () => {
    const onNavigate = vi.fn();
    const video = {
      ...baseVideo,
      director: "Alex Example",
      remoteIds: [],
      urls: [],
      customFields: undefined,
    };

    render(<DetailsTab video={video as any} onNavigate={onNavigate} />);

    const directorLink = screen.getByRole("link", { name: "Alex Example" });
    expect(directorLink).toHaveAttribute(
      "href",
      "/videos?filters=%7B%22directorCriterion%22%3A%7B%22value%22%3A%22Alex+Example%22%2C%22modifier%22%3A%22EQUALS%22%7D%7D",
    );

    fireEvent.click(directorLink);

    expect(onNavigate).toHaveBeenCalledWith({
      page: "videos",
      listObjectFilter: {
        directorCriterion: { value: "Alex Example", modifier: "EQUALS" },
      },
    });

    onNavigate.mockClear();
    fireEvent.click(directorLink, { ctrlKey: true });
    expect(onNavigate).not.toHaveBeenCalled();
  });
});

describe("DetailsTab tag hover", () => {
  it("renders supplied static media without fetching tag details", () => {
    const fetchMock = vi.fn<typeof fetch>(
      async () => new Response(JSON.stringify([]), { status: 200, headers: { "Content-Type": "application/json" } }),
    );
    vi.stubGlobal("fetch", fetchMock);
    const video = {
      ...baseVideo,
      remoteIds: [],
      urls: [],
      customFields: undefined,
      tags: [
        {
          id: 9,
          name: "Featured",
          imagePath: "/tag.jpg",
          description: "Preview description",
          favorite: false,
          organized: true,
          aliases: [],
          videoCount: 12,
        },
      ],
    };
    render(<DetailsTab video={video as any} onNavigate={vi.fn()} />);

    fireEvent.mouseEnter(screen.getByRole("link", { name: "Featured" }));

    expect(screen.getByRole("tooltip", { name: "Media for Featured" })).toContainElement(
      screen.getByRole("img", { name: "Featured" }),
    );
    expect(screen.getByRole("img", { name: "Featured" })).toHaveAttribute("src", "/tag.jpg");
    expect(fetchMock.mock.calls.some(([url]) => String(url).startsWith("/api/tags/"))).toBe(false);
  });
});
