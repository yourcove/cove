import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { fireEvent, render, screen, waitFor } from "@testing-library/react";
import { expect, it, vi } from "vitest";
import { videos } from "../api/client";
import { VideoFilenameParserPage } from "../pages/VideoFilenameParserPage";

vi.mock("../api/client", () => ({ videos: { find: vi.fn(), update: vi.fn() } }));

it("marks parsed values as generated, but not the ones the person corrected", async () => {
  vi.mocked(videos.find).mockResolvedValue({
    items: [
      { id: 1, organized: false, files: [{ basename: "first.mp4" }] },
      { id: 2, organized: false, files: [{ basename: "second.mp4" }] },
    ],
    totalCount: 2,
  } as never);
  vi.mocked(videos.update).mockResolvedValue({} as never);
  render(
    <QueryClientProvider client={new QueryClient()}>
      <VideoFilenameParserPage onNavigate={() => {}} />
    </QueryClientProvider>,
  );

  fireEvent.click(screen.getByRole("button", { name: "Find" }));
  const title = await screen.findByDisplayValue(/^first$/i);
  fireEvent.change(title, { target: { value: "My title" } });
  for (const box of screen.getByRole("table").querySelectorAll('tbody input[type="checkbox"]')) fireEvent.click(box);
  fireEvent.click(screen.getByRole("button", { name: "Apply" }));

  await waitFor(() => expect(videos.update).toHaveBeenCalledTimes(2));
  expect(videos.update).toHaveBeenCalledWith(1, { title: "My title", generatedFields: ["date"] });
  expect(videos.update).toHaveBeenCalledWith(2, {
    title: expect.stringMatching(/^second$/i),
    generatedFields: ["title", "date"],
  });
});
