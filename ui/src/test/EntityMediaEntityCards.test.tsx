import type { Gallery, Group, Image } from "../api/types";
import { faces } from "../api/client";
import userEvent from "@testing-library/user-event";
import { focusResults } from "../keyboard/resultNavigation";
import { fireEvent, render as renderWithoutProviders, screen, type RenderOptions } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import type { ReactElement, ReactNode } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";

interface OverrideRendererCall {
  targetComponent: string;
  componentProps: Record<string, unknown>;
  renderDefault: () => ReactNode;
}

const { overrideRendererCalls, overrideRenderState } = vi.hoisted(() => ({
  overrideRendererCalls: [] as OverrideRendererCall[],
  overrideRenderState: { replace: true },
}));

// Cards render BookmarkButton, which needs a QueryClientProvider. The wrapper also applies on rerender.
function render(ui: ReactElement, options?: RenderOptions) {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  return renderWithoutProviders(ui, {
    wrapper: ({ children }) => <QueryClientProvider client={queryClient}>{children}</QueryClientProvider>,
    ...options,
  });
}

vi.mock("../extensions/ExtensionLoader", () => ({
  useExtensions: () => ({
    getComponentOverrides: () => [{ targetComponent: "entity.media" }],
  }),
  ExtensionComponentOverrideRenderer: (props: OverrideRendererCall) => {
    overrideRendererCalls.push(props);
    return overrideRenderState.replace ? (
      <div data-testid="entity-media-override">Extension media</div>
    ) : (
      props.renderDefault()
    );
  },
}));

vi.mock("../components/Rating", () => ({
  RatingBanner: () => null,
  RatingBadge: ({ rating }: { rating: number }) => <span>Rating {rating}</span>,
}));

import {
  AudioTile,
  FaceTile,
  GalleryTile,
  GroupTile,
  ImageTile,
  PerformerTile,
  StudioTile,
  TextTile,
  VideoCard,
  VideoTile,
} from "../components/EntityCards";
import { RelatedEntityListRow, RelatedEntityListView } from "../components/RelatedEntityListView";

const video = {
  id: 42,
  title: "Sample Video",
  primaryFileId: 1,
  imagePath: "/video-source.jpg",
  updatedAt: "2026-07-11T00:00:00Z",
  files: [
    {
      id: 1,
      basename: "sample.mp4",
      size: 1000,
      duration: 120,
      width: 1920,
      height: 1080,
    },
  ],
  performers: [],
  groups: [],
  galleries: [],
  tags: [],
  organized: false,
  urls: [],
  remoteIds: [],
  createdAt: "2026-07-11T00:00:00Z",
};

const studio = {
  id: 9,
  name: "Sample Studio",
  imagePath: "/studio.png",
  favorite: false,
  organized: false,
  urls: [],
  aliases: [],
  tags: [],
  remoteIds: [],
  videoCount: 0,
  imageCount: 0,
  galleryCount: 0,
  groupCount: 0,
  performerCount: 0,
  childStudioCount: 0,
  audioCount: 0,
  textCount: 0,
  createdAt: "2026-07-11T00:00:00Z",
  updatedAt: "2026-07-11T00:00:00Z",
};

const gallery = {
  id: 7,
  title: "Sample Gallery",
  coverPath: "/gallery.jpg",
  organized: false,
  urls: [],
  tags: [],
  performers: [],
  imageCount: 0,
  videoCount: 0,
  videoIds: [],
  files: [],
  createdAt: "2026-07-11T00:00:00Z",
  updatedAt: "2026-07-11T00:00:00Z",
};

const group = {
  id: 6,
  name: "Sample Group",
  frontImagePath: "/group.jpg",
  urls: [],
  tags: [],
  videoCount: 0,
  subGroupCount: 0,
  containingGroupCount: 0,
  createdAt: "2026-07-11T00:00:00Z",
  updatedAt: "2026-07-11T00:00:00Z",
};

const audio = {
  id: 5,
  title: "Sample Audio",
  imagePath: "/audio.jpg",
  organized: false,
  urls: [],
  tags: [],
  performers: [],
  tracks: [],
  files: [],
  groups: [],
  createdAt: "2026-07-11T00:00:00Z",
  updatedAt: "2026-07-11T00:00:00Z",
  fileCount: 0,
  maxDuration: 90,
  hasVideoFiles: false,
};

const text = {
  id: 4,
  title: "Sample Text",
  imagePath: "/text.jpg",
  organized: false,
  urls: [],
  tags: [],
  performers: [],
  files: [],
  groups: [],
  createdAt: "2026-07-11T00:00:00Z",
  updatedAt: "2026-07-11T00:00:00Z",
  fileCount: 0,
};

beforeEach(() => {
  overrideRendererCalls.length = 0;
  overrideRenderState.replace = true;
  vi.stubGlobal(
    "IntersectionObserver",
    class {
      observe() {}
      disconnect() {}
      unobserve() {}
    },
  );
});

describe("entity card media contexts", () => {
  const cases = [
    {
      name: "VideoCard",
      renderCard: () => <VideoCard video={video as any} onClick={vi.fn()} />,
      expected: {
        entityType: "video",
        entityId: 42,
        alt: "Sample Video",
        fit: "cover",
        loading: "lazy",
        className: "video-card-preview-image h-full w-full",
      },
    },
    {
      name: "VideoTile",
      renderCard: () => <VideoTile video={video as any} onClick={vi.fn()} />,
      expected: {
        entityType: "video",
        entityId: 42,
        alt: "Sample Video",
        fit: "cover",
        loading: "lazy",
        className: "h-full w-full object-cover",
      },
    },
    {
      name: "PerformerTile",
      renderCard: () => (
        <PerformerTile
          performer={{
            id: 8,
            name: "Sample Performer",
            imagePath: "/performer.jpg",
            tags: [],
          }}
          onClick={vi.fn()}
        />
      ),
      expected: {
        entityType: "performer",
        entityId: 8,
        imageUrl: "/performer.jpg",
        alt: "Sample Performer",
        fit: "cover",
        loading: "lazy",
        className: "h-full w-full",
      },
    },
    {
      name: "StudioTile",
      renderCard: () => <StudioTile studio={studio as any} onClick={vi.fn()} />,
      expected: {
        entityType: "studio",
        entityId: 9,
        imageUrl: "/studio.png",
        alt: "Sample Studio",
        fit: "contain",
        loading: "lazy",
        className: "box-border h-full w-full p-4",
      },
    },
    {
      name: "ImageTile",
      renderCard: () => (
        <ImageTile
          image={
            {
              id: 3,
              title: "Sample Image",
              organized: false,
              urls: [],
              tags: [],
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
        />
      ),
      expected: {
        entityType: "image",
        entityId: 3,
        alt: "Sample Image",
        fit: "cover",
        loading: "lazy",
        className: "h-full w-full",
      },
    },
    {
      name: "GalleryTile",
      renderCard: () => <GalleryTile gallery={gallery as any} onClick={vi.fn()} />,
      expected: {
        entityType: "gallery",
        entityId: 7,
        imageUrl: "/gallery.jpg",
        alt: "Sample Gallery",
        fit: "cover",
        loading: "lazy",
        className: "h-full w-full",
      },
    },
    {
      name: "GroupTile",
      renderCard: () => <GroupTile group={group as any} onClick={vi.fn()} />,
      expected: {
        entityType: "group",
        entityId: 6,
        imageUrl: "/group.jpg",
        alt: "Sample Group",
        fit: "cover",
        loading: "lazy",
        className: "h-full w-full",
      },
    },
    {
      name: "AudioTile",
      renderCard: () => <AudioTile audio={audio as any} onClick={vi.fn()} />,
      expected: {
        entityType: "audio",
        entityId: 5,
        imageUrl: "/audio.jpg",
        alt: "Sample Audio",
        fit: "cover",
        loading: "lazy",
        className: "h-full w-full",
      },
    },
    {
      name: "TextTile",
      renderCard: () => <TextTile text={text as any} onClick={vi.fn()} />,
      expected: {
        entityType: "text",
        entityId: 4,
        imageUrl: "/text.jpg",
        alt: "Sample Text",
        fit: "cover",
        loading: "lazy",
        className: "h-full w-full",
      },
    },
    {
      name: "FaceTile",
      renderCard: () => (
        <FaceTile
          face={
            {
              id: 2,
              label: "Sample Face",
              coverImageUrl: "/face.jpg",
              ignored: false,
              detectionCount: 1,
              videoCount: 0,
              imageCount: 0,
              createdAt: "2026-07-11T00:00:00Z",
              updatedAt: "2026-07-11T00:00:00Z",
              appearanceCount: 1,
              frameSampleCount: 1,
            } as any
          }
          onClick={vi.fn()}
        />
      ),
      expected: {
        entityType: "face",
        entityId: 2,
        imageUrl: "/face.jpg",
        alt: "Sample Face",
        fit: "cover",
        loading: "lazy",
        className: "h-full w-full object-cover transition-transform duration-300 group-hover:scale-[1.02]",
      },
    },
  ];

  it.each(cases)("passes the $name primary visual through entity.media", ({ renderCard, expected }) => {
    render(renderCard());

    expect(overrideRendererCalls).toHaveLength(1);
    expect(overrideRendererCalls[0]?.targetComponent).toBe("entity.media");
    expect(overrideRendererCalls[0]?.componentProps).toMatchObject({
      surface: "card",
      ...expected,
    });
    expect(overrideRendererCalls[0]?.componentProps.imageUrl).toEqual(expect.any(String));
  });
});

describe("studio usage counts", () => {
  it("shows audio and text usage in the card footer", () => {
    render(<StudioTile studio={{ ...studio, audioCount: 4, textCount: 2 } as any} onClick={vi.fn()} />);

    expect(screen.getByTitle("Audios")).toHaveTextContent("4");
    expect(screen.getByTitle("Texts")).toHaveTextContent("2");
  });
});

describe("entity card host boundaries", () => {
  it("replaces both VideoCard visuals while preserving navigation, selection, and overlays", () => {
    const { container } = render(<VideoCard video={video as any} onClick={vi.fn()} selected onSelect={vi.fn()} />);

    expect(screen.getByTestId("entity-media-override").closest(".card-media")).toBe(
      container.querySelector(".card-media"),
    );
    expect(container.querySelector(".card-media img")).not.toBeInTheDocument();
    expect(container.querySelector(".card-media video")).not.toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Open video Sample Video" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Deselect item" })).toBeInTheDocument();
    expect(screen.getByText("2:00")).toBeInTheDocument();
  });

  it("initializes native VideoCard observation when delegation starts after replacement", () => {
    const observe = vi.fn();
    const disconnect = vi.fn();
    vi.stubGlobal(
      "IntersectionObserver",
      class {
        observe = observe;
        disconnect = disconnect;
        unobserve() {}
      },
    );
    const view = render(<VideoCard video={video as any} onClick={vi.fn()} />);

    expect(observe).not.toHaveBeenCalled();

    overrideRenderState.replace = false;
    view.rerender(<VideoCard video={video as any} onClick={vi.fn()} />);

    expect(observe).toHaveBeenCalledTimes(1);
    expect(observe.mock.calls[0]?.[0]).toBeInstanceOf(HTMLVideoElement);

    overrideRenderState.replace = true;
    view.rerender(<VideoCard video={video as any} onClick={vi.fn()} />);

    expect(disconnect).toHaveBeenCalledTimes(1);
  });

  it("keeps AudioTile hover playback host-owned while replacing only its cover", () => {
    const { container } = render(<AudioTile audio={audio as any} onClick={vi.fn()} selected onSelect={vi.fn()} />);

    expect(screen.getByTestId("entity-media-override").closest(".card-media")).toBe(
      container.querySelector(".card-media"),
    );
    expect(container.querySelector(".card-media img")).not.toBeInTheDocument();
    expect(container.querySelector(".card-media audio")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Open Sample Audio" })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Deselect item" })).toBeInTheDocument();
  });

  it("keeps thumbnail clicks, image links and selection separate around replacement media", async () => {
    const user = userEvent.setup();
    const onPreview = vi.fn();
    const onDetails = vi.fn();
    const onSelect = vi.fn();
    const { container } = render(
      <ImageTile
        image={
          {
            id: 3,
            title: "Sample Image",
            organized: false,
            urls: [],
            tags: [],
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
        onDetails={onDetails}
        selected={false}
        onSelect={onSelect}
        onPreview={onPreview}
      />,
    );

    fireEvent.click(container.querySelector(".card-media")!);

    expect(onPreview).toHaveBeenCalledTimes(1);
    const link = screen.getByRole("link", { name: "Sample Image" });
    expect(link).toHaveAttribute("href", "/image/3");
    await user.tab();
    expect(link).toHaveFocus();
    await user.keyboard("{Enter}");
    expect(onDetails).toHaveBeenCalledOnce();
    await user.tab();
    expect(screen.getByRole("button", { name: "Select item" })).toHaveFocus();
    await user.keyboard("{Shift>}{Enter}{/Shift}");
    expect(onSelect).toHaveBeenCalledOnce();
    expect(onPreview).toHaveBeenCalledOnce();
    expect(onDetails).toHaveBeenCalledOnce();
  });
});

describe("entity list media contexts", () => {
  it("keeps list selection separate from opening an item and respects eligibility", () => {
    const onToggle = vi.fn();
    const onNavigate = vi.fn();
    const props = {
      entityType: "groups" as const,
      item: { id: 8, name: "Collection" } as Group,
      onNavigate,
    };
    const view = render(<RelatedEntityListRow {...props} onToggle={onToggle} selected />);
    const checkbox = screen.getByRole("checkbox", {
      name: "Select group Collection",
    });
    expect(checkbox).toBeChecked();
    fireEvent.click(checkbox, { shiftKey: true });
    expect(onToggle).toHaveBeenCalledExactlyOnceWith(8, { range: true });
    expect(onNavigate).not.toHaveBeenCalled();
    view.rerender(<RelatedEntityListRow {...props} onToggle={onToggle} selectable={false} />);
    expect(screen.queryByRole("checkbox")).toBeNull();
    view.rerender(<RelatedEntityListRow {...props} />);
    expect(screen.queryByRole("checkbox")).toBeNull();
    fireEvent.click(screen.getByRole("button", { name: /Collection/ }));
    expect(onNavigate).toHaveBeenCalledOnce();
  });

  it.each(["grid", "list", "wall", "feed", "feed title"] as const)(
    "opens image details with Enter and the same image in the lightbox with Shift+Enter in %s",
    async (target) => {
      const user = userEvent.setup();
      const onNavigate = vi.fn();
      const onImagePreview = vi.fn();
      const items = [31, 42].map((id) => ({
        id,
        title: "Image " + id,
        organized: false,
        urls: [],
        tags: [],
        performers: [],
        galleryCount: 0,
        galleryIds: [],
        galleries: [],
        files: [],
        createdAt: "",
        updatedAt: "",
      }));
      const client = new QueryClient({
        defaultOptions: { queries: { staleTime: Infinity } },
      });
      client.setQueryData(["engagement", "image", "batch", [31, 42]], []);
      const { container } = render(
        <QueryClientProvider client={client}>
          <RelatedEntityListView
            entityType="images"
            items={items}
            displayMode={target === "feed title" ? "feed" : target}
            infinitePageSize={false}
            onNavigate={onNavigate}
            onImagePreview={onImagePreview}
          />
        </QueryClientProvider>,
      );
      if (target === "feed title") screen.getByRole("button", { name: "Image 42" }).focus();
      else focusResults(container, container.querySelectorAll<HTMLElement>("[data-result-item]")[1]);
      await user.keyboard("{Enter}");
      expect(onNavigate).toHaveBeenCalledWith({ page: "image", id: 42 });
      expect(onImagePreview).not.toHaveBeenCalled();
      await user.keyboard("{Shift>}{Enter}{/Shift}");
      expect(onNavigate).toHaveBeenCalledOnce();
      expect(onImagePreview).toHaveBeenCalledOnce();
      expect(onImagePreview).toHaveBeenCalledWith(items[1], 1);
      expect(document.activeElement).toHaveAttribute("aria-keyshortcuts", "Shift+Enter");
      for (const extra of [
        { repeat: true },
        { isComposing: true },
        { ctrlKey: true },
        { metaKey: true },
        { altKey: true },
      ]) {
        fireEvent.keyDown(document.activeElement!, {
          key: "Enter",
          shiftKey: true,
          ...extra,
        });
      }
      expect(onImagePreview).toHaveBeenCalledOnce();
    },
  );

  it("uses the embedded zoom level to size wall columns", () => {
    vi.stubGlobal("innerWidth", 1440);
    const items = Array.from({ length: 8 }, (_, index) => ({
      ...video,
      id: index + 1,
      title: `Wall Video ${index + 1}`,
    }));
    const queryClient = new QueryClient({
      defaultOptions: { queries: { retry: false } },
    });
    queryClient.setQueryData(["engagement", "video", "batch", items.map((item) => item.id)], []);

    const view = render(
      <QueryClientProvider client={queryClient}>
        <RelatedEntityListView
          entityType="videos"
          items={items as any}
          displayMode="wall"
          zoomLevel={2}
          infinitePageSize={false}
          onNavigate={vi.fn()}
        />
      </QueryClientProvider>,
    );

    expect(view.container.firstElementChild?.children).toHaveLength(8);

    view.rerender(
      <QueryClientProvider client={queryClient}>
        <RelatedEntityListView
          entityType="videos"
          items={items as any}
          displayMode="wall"
          zoomLevel={8}
          infinitePageSize={false}
          onNavigate={vi.fn()}
        />
      </QueryClientProvider>,
    );

    expect(view.container.firstElementChild?.children).toHaveLength(2);
  });

  it("routes tag list thumbnails through entity.media without changing the row chrome", () => {
    overrideRenderState.replace = false;
    const { container } = render(
      <RelatedEntityListRow
        entityType="tags"
        item={{ id: 17, name: "List Tag", imagePath: "/list-tag.jpg" } as any}
        onNavigate={vi.fn()}
      />,
    );

    expect(overrideRendererCalls).toHaveLength(1);
    expect(overrideRendererCalls[0]?.componentProps).toMatchObject({
      entityType: "tag",
      entityId: 17,
      surface: "list",
      imageUrl: "/list-tag.jpg",
      alt: "List Tag",
      fit: "cover",
      className: "h-full w-full",
    });
    expect(screen.getByRole("button", { name: /List Tag/i })).toBeInTheDocument();

    const nativeImage = container.querySelector("img") as HTMLImageElement;
    const nativeFallback = nativeImage.nextElementSibling as HTMLElement;
    expect(nativeImage).toHaveAttribute("src", "/list-tag.jpg");
    expect(nativeFallback).toHaveClass("hidden");

    fireEvent.error(nativeImage);
    expect(nativeImage).toHaveStyle({ display: "none" });
    expect(nativeFallback).toHaveStyle({ display: "flex" });
    expect(nativeFallback.querySelector("svg")).toBeInTheDocument();
  });

  it.each([0, 0.5, 1])("shows both gallery counts once at size %s", (zoomLevel) => {
    const gallery: Gallery = {
      id: 42,
      title: "Gallery",
      organized: false,
      urls: [],
      tags: [],
      performers: [{ id: 7, name: "Example Artist", favorite: false }],
      imageCount: 1,
      videoCount: 0,
      videoIds: [],
      files: [],
      createdAt: "",
      updatedAt: "",
    };
    const client = new QueryClient();
    client.setQueryData(["engagement", "gallery", "batch", [42]], []);
    renderWithoutProviders(
      <QueryClientProvider client={client}>
        <RelatedEntityListView
          entityType="galleries"
          displayMode="list"
          zoomLevel={zoomLevel}
          items={[gallery]}
          onNavigate={vi.fn()}
          infinitePageSize={false}
        />
      </QueryClientProvider>,
    );
    expect(screen.getByRole("columnheader", { name: "Performers" })).toBeInTheDocument();
    expect(screen.getByRole("link", { name: "Example Artist" })).toHaveAttribute("href", "/performer/7");
    const cells = screen.getAllByRole("cell");
    expect(cells[4]).toHaveTextContent("Images1");
    expect(cells[5]).toHaveTextContent("Videos0");
  });

  it("renders gallery tag chips with group markers and the video list overflow limits", () => {
    const onNavigate = vi.fn(),
      onToggle = vi.fn();
    const item = {
      ...gallery,
      tags: Array.from({ length: 5 }, (_, id) => ({
        id: id + 1,
        name: "Label " + id,
        tagGroupName: "Genre",
        favorite: false,
        organized: false,
        aliases: [],
        tagGroupColor: "#cc8855",
      })),
      performers: Array.from({ length: 4 }, (_, id) => ({ id: id + 1, name: "Artist " + id, favorite: false })),
    } satisfies Gallery;
    render(
      <RelatedEntityListRow entityType="galleries" item={item} selecting onNavigate={onNavigate} onToggle={onToggle} />,
    );
    expect(screen.getAllByTitle("Tag group: Genre")).toHaveLength(4);
    expect(screen.queryByText("Artist 3")).toBeNull();
    expect(screen.getAllByText("+1")).toHaveLength(2);
    fireEvent.click(screen.getByRole("link", { name: /Label 0/ }));
    expect(onNavigate).toHaveBeenCalledExactlyOnceWith({ page: "tag", id: 1 });
    expect(onToggle).not.toHaveBeenCalled();
  });
  it("resizes gallery columns from the keyboard and selects only eligible rows while preserving other selections", () => {
    const selectIds = vi.fn();
    const items = [1, 2, 3].map((id) => ({ ...gallery, id }) as Gallery);
    const client = new QueryClient();
    client.setQueryData(["engagement", "gallery", "batch", [1, 2, 3]], []);
    renderWithoutProviders(
      <QueryClientProvider client={client}>
        <RelatedEntityListView
          entityType="galleries"
          displayMode="list"
          items={items}
          selectedIds={new Set([1, 99])}
          onToggle={vi.fn()}
          onSelectIds={selectIds}
          isSelectable={(item) => item.id !== 3}
          onNavigate={vi.fn()}
          infinitePageSize={false}
        />
      </QueryClientProvider>,
    );
    const checkbox = screen.getByRole("checkbox", { name: "Select all visible" });
    expect(checkbox).toBePartiallyChecked();
    fireEvent.click(checkbox);
    expect(selectIds).toHaveBeenCalledWith([1, 99, 2]);
    expect(screen.getByText("Thumbnail")).toHaveClass("sr-only");
    expect(screen.queryByRole("separator", { name: "Resize Rating column" })).toBeNull();
    const handle = screen.getByRole("separator", { name: "Resize Title column" });
    const table = screen.getByRole("table");
    const defaults = table.style.getPropertyValue("--fields");
    for (const cell of Array.from(handle.parentElement!.parentElement!.children))
      vi.spyOn(cell, "getBoundingClientRect").mockReturnValue(new DOMRect(0, 0, 120, 28));
    fireEvent.keyDown(handle, { key: "ArrowRight" });
    expect(table.style.getPropertyValue("--fields")).toContain("minmax(0,130fr) minmax(0,110fr)");
    fireEvent.keyDown(handle, { key: "Enter" });
    expect(table.style.getPropertyValue("--fields")).toBe(defaults);
  });
  it("keeps image previews and file metadata at minimum list density", () => {
    const image: Image = {
      id: 12,
      organized: false,
      urls: [],
      galleryIds: [2],
      createdAt: "",
      updatedAt: "",
      files: [
        {
          id: 1,
          path: "/photos/example.jpg",
          basename: "example.jpg",
          format: "jpg",
          width: 1600,
          height: 900,
          size: 2097152,
        },
      ],
      galleryCount: 1,
      galleries: [{ id: 2, title: "Album" }],
      performers: [],
      tags: [],
      tagIds: [88],
      date: "2025-01-03",
    };
    const onNavigate = vi.fn();
    const onImagePreview = vi.fn();
    const onToggle = vi.fn();
    const client = new QueryClient();
    client.setQueryData(
      ["tags", "lookup"],
      [{ id: 88, name: "Image label", tagGroupName: "Genre", tagGroupColor: "#cc8855" }],
    );
    client.setQueryData(
      ["engagement", "image", "batch", [image.id]],
      [{ hostId: image.id, isFavorite: true, rating: 80 }],
    );
    renderWithoutProviders(
      <QueryClientProvider client={client}>
        <RelatedEntityListView
          entityType="images"
          displayMode="list"
          zoomLevel={0}
          items={[image]}
          onNavigate={onNavigate}
          onToggle={onToggle}
          onImagePreview={onImagePreview}
          infinitePageSize={false}
        />
      </QueryClientProvider>,
    );
    expect(screen.getByRole("columnheader", { name: "Tags" })).toBeInTheDocument();
    expect(screen.getByText("2025-01-03")).toBeInTheDocument();
    expect(screen.getByRole("link", { name: /Image label/ })).toHaveAttribute("href", "/tag/88");
    expect(screen.getByTitle("Tag group: Genre")).toBeInTheDocument();
    const preview = screen.getByRole("button", { name: "Preview example.jpg" });
    expect(preview.querySelector("img")).toBeInTheDocument();
    expect(screen.getByText("1600 × 900")).toBeInTheDocument();
    expect(screen.getByText("2 MB")).toBeInTheDocument();
    expect(screen.getByLabelText("Favorite")).toBeInTheDocument();
    expect(screen.getByText("Rating 80")).toBeInTheDocument();
    expect(screen.getByText("Album")).toBeInTheDocument();
    fireEvent.click(preview);
    expect(onImagePreview).toHaveBeenCalledExactlyOnceWith(image, 0);
    expect(onNavigate).not.toHaveBeenCalled();
    expect(onToggle).not.toHaveBeenCalled();
    fireEvent.click(screen.getByText("example.jpg"));
    expect(onNavigate).toHaveBeenCalledExactlyOnceWith({
      page: "image",
      id: 12,
    });
  });

  it("opens image references independently of selection and supports modified clicks", () => {
    const image = {
      id: 3,
      title: "Sample",
      organized: false,
      files: [],
      urls: [],
      studioId: 5,
      studioName: "Studio",
      performers: [{ id: 7, name: "Person", favorite: false }],
      galleryCount: 1,
      galleryIds: [9],
      galleries: [{ id: 9, title: "Album" }],
      tags: [],
      createdAt: "",
      updatedAt: "",
    } as Image;
    const onNavigate = vi.fn();
    const onToggle = vi.fn();
    render(
      <RelatedEntityListRow entityType="images" item={image} selecting onNavigate={onNavigate} onToggle={onToggle} />,
    );
    for (const [name, page, id] of [
      ["Studio", "studio", 5],
      ["Person", "performer", 7],
      ["Album", "gallery", 9],
    ] as const) {
      const link = screen.getByRole("link", { name });
      expect(link).toHaveAttribute("title", name);
      expect(link.closest("button")).toBeNull();
      expect(fireEvent.click(link, { ctrlKey: true })).toBe(true);
      expect(onNavigate).not.toHaveBeenCalled();
      fireEvent.click(link);
      expect(onNavigate).toHaveBeenCalledExactlyOnceWith({ page, id });
      onNavigate.mockClear();
    }
    expect(onToggle).not.toHaveBeenCalled();
    fireEvent.click(screen.getByText("Sample"));
    expect(onToggle).toHaveBeenCalledExactlyOnceWith(3, { range: false });
  });

  it("shows an image row's parent folder on its details line", () => {
    render(
      <RelatedEntityListRow
        entityType="images"
        item={
          {
            id: 21,
            title: "Folder Image",
            studioName: "Folder Studio",
            organized: false,
            urls: [],
            tags: [],
            performers: [],
            galleryCount: 0,
            galleryIds: [],
            galleries: [],
            files: [
              {
                id: 5,
                path: "D:\\collections\\shoot-7\\folder.jpg",
                basename: "folder.jpg",
                format: "jpg",
                width: 1920,
                height: 1080,
                size: 1000,
              },
            ],
          } as any
        }
        onNavigate={vi.fn()}
      />,
    );

    expect(screen.getByText("Folder Studio")).toBeInTheDocument();
    expect(screen.getByText(/folder.jpg · shoot-7/)).toBeInTheDocument();
  });

  it("preserves the native tag icon when a list thumbnail has no image", () => {
    overrideRenderState.replace = false;
    const { container } = render(
      <RelatedEntityListRow
        entityType="tags"
        item={{ id: 18, name: "No Image Tag", hasImage: false } as any}
        onNavigate={vi.fn()}
      />,
    );

    expect(overrideRendererCalls[0]?.componentProps).toMatchObject({
      entityType: "tag",
      entityId: 18,
      surface: "list",
      imageUrl: null,
    });
    expect(container.querySelector("img")).not.toBeInTheDocument();
    expect(container.querySelector("svg")).toBeInTheDocument();
  });

  it("keeps feed tag-chip range selection while opening entity media hover", () => {
    const onToggle = vi.fn();
    const onNavigate = vi.fn();
    const queryClient = new QueryClient({
      defaultOptions: { queries: { retry: false } },
    });
    queryClient.setQueryData(["engagement", "image", "batch", [31]], []);

    render(
      <QueryClientProvider client={queryClient}>
        <RelatedEntityListView
          entityType="images"
          items={[
            {
              id: 31,
              title: "Feed Image",
              organized: false,
              urls: [],
              tags: [{ id: 41, name: "Feed Tag", imagePath: "/feed-tag.jpg" }],
              performers: [],
              galleryCount: 0,
              galleryIds: [],
              galleries: [],
              files: [],
              createdAt: "",
              updatedAt: "",
            } as any,
          ]}
          displayMode="feed"
          infinitePageSize={false}
          selecting
          onToggle={onToggle}
          onNavigate={onNavigate}
        />
      </QueryClientProvider>,
    );

    const tagChip = screen.getByRole("button", { name: "#Feed Tag" });
    fireEvent.mouseEnter(tagChip);

    expect(screen.getByRole("tooltip", { name: "Media for Feed Tag" })).toContainElement(
      screen.getByTestId("entity-media-override"),
    );

    fireEvent.click(tagChip, { shiftKey: true });

    expect(onToggle).toHaveBeenCalledWith(31, { range: true });
    expect(onNavigate).not.toHaveBeenCalled();
  });
});

describe("face source links", () => {
  it.each([
    ["image", "Images", undefined, "/image/42"],
    ["video", "Videos", 12.5, "/video/42?t=12.5"],
    ["video", "Videos", undefined, "/video/42"],
  ] as const)(
    "opens %s from %s with start time %s in a new tab without changing selection",
    async (hostType, title, firstSeenAtSec, href) => {
      const onClick = vi.fn();
      const onSelect = vi.fn();
      const appearances = vi.spyOn(faces, "appearances").mockResolvedValue({
        items: [
          {
            appearanceId: 7,
            hostType,
            hostId: 42,
            title: "Sample source",
            thumbnailUrl: "/thumbnail.jpg",
            frameSampleCount: 1,
            retainedSpatialSampleCount: 1,
            segmentCount: 1,
            firstSeenAtSec,
          },
        ],
        totalCount: 1,
        page: 1,
        perPage: 24,
      });
      try {
        render(
          <FaceTile
            face={{
              id: 2,
              label: "Sample face",
              ignored: false,
              detectionCount: 1,
              videoCount: hostType === "video" ? 1 : 0,
              imageCount: hostType === "image" ? 1 : 0,
              createdAt: "2026-07-11",
              updatedAt: "2026-07-11",
              appearanceCount: 1,
              frameSampleCount: 1,
            }}
            onClick={onClick}
            selecting
            selected
            onSelect={onSelect}
          />,
        );
        fireEvent.click(screen.getByTitle(title));
        const link = await screen.findByRole("link", {
          name: /Sample source.*new tab/i,
        });
        expect(link).toHaveAttribute("href", href);
        expect(link).toHaveAttribute("target", "_blank");
        expect(link).toHaveAttribute("rel", expect.stringContaining("noopener"));
        fireEvent.click(link);
        expect(onClick).not.toHaveBeenCalled();
        expect(onSelect).not.toHaveBeenCalled();
      } finally {
        appearances.mockRestore();
      }
    },
  );
});

describe("entity card names", () => {
  it.each([
    ["gallery", <GalleryTile key="card" gallery={gallery as never} onClick={vi.fn()} />, "Sample Gallery"],
    ["group", <GroupTile key="card" group={group as never} onClick={vi.fn()} />, "Sample Group"],
    ["studio", <StudioTile key="card" studio={studio as never} onClick={vi.fn()} />, "Sample Studio"],
  ])("gives the %s name a tooltip with its full text", (_type, card, name) => {
    render(card);
    expect(screen.getByText(name)).toHaveAttribute("title", name);
  });
});

describe("FaceTile name", () => {
  const face = {
    id: 2,
    label: "Sample Face",
    ignored: false,
    detectionCount: 1,
    videoCount: 0,
    imageCount: 0,
    createdAt: "2026-07-11T00:00:00Z",
    updatedAt: "2026-07-11T00:00:00Z",
    appearanceCount: 1,
    frameSampleCount: 1,
  };

  it("shows the name and update date by default", () => {
    render(<FaceTile face={face} onClick={vi.fn()} />);
    expect(screen.getByRole("heading", { name: "Sample Face" })).toBeInTheDocument();
    expect(screen.getByText(/^Updated /)).toBeInTheDocument();
  });

  it("leaves both out with hideName but keeps the children and the link's name", () => {
    render(
      <FaceTile face={face} onClick={vi.fn()} hideName>
        <span>Card details</span>
      </FaceTile>,
    );
    expect(screen.queryByRole("heading")).not.toBeInTheDocument();
    expect(screen.queryByText(/^Updated /)).not.toBeInTheDocument();
    expect(screen.getAllByText("Card details")).toHaveLength(1);
    expect(screen.getByRole("link", { name: "Open face Sample Face" })).toBeInTheDocument();
  });

  it("marks only linked faces with hideName", () => {
    const { container, rerender } = render(<FaceTile face={face} onClick={vi.fn()} hideName />);
    expect(container.querySelector(".card-body")).not.toHaveClass("border-t-emerald-500/50");
    rerender(<FaceTile face={{ ...face, performerId: 4, performerName: "Sample" }} onClick={vi.fn()} hideName />);
    expect(container.querySelector(".card-body")).toHaveClass("border-t-emerald-500/50");
  });
});
