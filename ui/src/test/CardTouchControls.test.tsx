import { render, screen } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { AuthContextValue } from "../auth/AuthContext";
import { AuthContext } from "../auth/optionalAuth";
import { bookmarks } from "../api/client";
import {
  AudioTile,
  GalleryTile,
  GroupTile,
  ImageTile,
  PerformerTile,
  StudioTile,
  TagTile,
  TextTile,
  VideoCard,
} from "../components/EntityCards";
import { RatingBanner } from "../components/Rating";

const base = {
  id: 7,
  title: "Harbor walk",
  name: "Harbor walk",
  createdAt: "2026-05-01T00:00:00Z",
  updatedAt: "2026-05-01T00:00:00Z",
  files: [],
  urls: [],
  tags: [],
  performers: [],
  groups: [],
  galleries: [],
  tracks: [],
} as any;
const noop = () => {};

function renderCard(ui: React.ReactElement, auth?: AuthContextValue) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  return render(
    <QueryClientProvider client={client}>
      <AuthContext.Provider value={auth as AuthContextValue}>{ui}</AuthContext.Provider>
    </QueryClientProvider>,
  );
}

/** Hidden only where a mouse on a wide screen can reveal it; an unconditional opacity-0 hides it on touch too. */
function expectHiddenOnlyForMouse(control: HTMLElement) {
  expect(control).not.toHaveClass("opacity-0");
  expect(control).toHaveClass(
    "md:pointer-fine:opacity-0",
    "md:pointer-fine:group-hover:opacity-100",
    "md:pointer-fine:focus-visible:opacity-100",
    "[@media(hover:none)]:opacity-100",
  );
}

const cards = {
  video: () => <VideoCard video={base} onClick={noop} selected={false} onSelect={noop} onQuickView={noop} />,
  image: () => <ImageTile image={base} onClick={noop} selected={false} onSelect={noop} onQuickView={noop} />,
  gallery: () => <GalleryTile gallery={base} onClick={noop} selected={false} onSelect={noop} />,
  group: () => <GroupTile group={base} onClick={noop} selected={false} onSelect={noop} />,
  audio: () => <AudioTile audio={base} onClick={noop} selected={false} onSelect={noop} />,
  text: () => <TextTile text={base} onClick={noop} selected={false} onSelect={noop} />,
  performer: () => <PerformerTile performer={base} onClick={noop} selected={false} onSelect={noop} />,
  studio: () => <StudioTile studio={base} onClick={noop} selected={false} onSelect={noop} />,
  tag: () => <TagTile tag={base} onClick={noop} selected={false} onSelect={noop} />,
};

beforeEach(() => {
  vi.stubGlobal(
    "IntersectionObserver",
    class {
      observe() {}
      unobserve() {}
      disconnect() {}
    },
  );
  vi.spyOn(bookmarks, "batch").mockImplementation(async ({ hostType, hostIds }) =>
    hostIds.map((hostId) => ({ hostType, hostId, saved: false })),
  );
});

afterEach(() => {
  vi.unstubAllGlobals();
  vi.restoreAllMocks();
});

describe("card controls on touch screens", () => {
  it.each(Object.entries(cards))("keeps the %s card's save and select controls visible", (_type, card) => {
    renderCard(card());
    expect(screen.getByRole("button", { name: "Save for Later" })).toBeEnabled();
    expectHiddenOnlyForMouse(screen.getByRole("button", { name: "Save for Later" }));
    expectHiddenOnlyForMouse(screen.getByRole("button", { name: /^Select / }));
  });

  it.each(["video", "image"] as const)("keeps Quick View visible on the %s card", (type) => {
    renderCard(cards[type]());
    const quickView = screen.getByTitle("Quick View");
    expectHiddenOnlyForMouse(quickView);
    expect(quickView).toHaveClass("pointer-coarse:p-1.5");
  });

  it("does not offer Save for Later to a share-link guest", () => {
    const auth = { user: { id: "share", kind: "shareLink" }, hasPermission: () => true } as unknown as AuthContextValue;
    renderCard(cards.video(), auth);
    expect(screen.queryByRole("button", { name: "Save for Later" })).not.toBeInTheDocument();
    expect(screen.getByRole("button", { name: /^Select / })).toBeInTheDocument();
  });

  it("does not offer Save for Later to a user who cannot read that type", () => {
    const auth = {
      user: { id: "3", kind: "user" },
      hasPermission: (permission: string) => !permission.startsWith("performers"),
    } as unknown as AuthContextValue;
    renderCard(cards.performer(), auth);
    expect(screen.queryByRole("button", { name: "Save for Later" })).not.toBeInTheDocument();
    renderCard(cards.video(), auth);
    expect(screen.getByRole("button", { name: "Save for Later" })).toBeInTheDocument();
  });

  it("puts the rating below the controls where they stay visible", () => {
    const { container } = renderCard(<RatingBanner rating={80} />);
    expect(container.querySelector(".rating-banner-container")).toHaveClass(
      "max-md:top-10",
      "pointer-coarse:top-10",
      "[@media(hover:none)]:top-10",
    );
  });
});
