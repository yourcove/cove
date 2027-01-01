import { render, screen } from "@testing-library/react";
import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { afterEach, describe, expect, it, vi } from "vitest";
import { galleries, groups, images, performers, studios, videos } from "../api/client";
import {
  GalleriesPopoverContent,
  GroupsPopoverContent,
  ImagesPopoverContent,
  PerformersPopoverContent,
  StudiosPopoverContent,
  VideosPopoverContent,
} from "../components/EntityCards";

const popovers = [
  { name: "videos", api: videos, Content: VideosPopoverContent },
  { name: "images", api: images, Content: ImagesPopoverContent },
  { name: "performers", api: performers, Content: PerformersPopoverContent },
  { name: "galleries", api: galleries, Content: GalleriesPopoverContent },
  { name: "studios", api: studios, Content: StudiosPopoverContent },
  { name: "groups", api: groups, Content: GroupsPopoverContent },
];

afterEach(() => {
  vi.restoreAllMocks();
});

describe("count popovers while their list loads", () => {
  it.each(popovers)("shows a readable loading message for $name", ({ api, Content }) => {
    vi.spyOn(api as { find: () => Promise<unknown> }, "find").mockReturnValue(new Promise(() => {}));

    render(
      <QueryClientProvider client={new QueryClient()}>
        <Content filter={{}} />
      </QueryClientProvider>,
    );

    expect(screen.getByText(/^Loading/).textContent).toBe("Loading...");
  });
});
