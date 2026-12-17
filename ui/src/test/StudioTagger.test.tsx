import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { StudioTagger } from "../components/StudioTagger";
import type { MetadataServerStudioMatch, Studio } from "../api/types";

const mocks = vi.hoisted(() => ({
  research: vi.fn(),
  rejectMatch: vi.fn(),
  restoreRejectedMatch: vi.fn(),
  findMetadataServerByIds: vi.fn(),
  importFromMetadataServer: vi.fn(),
  metadataServers: [
    { endpoint: "https://stash.example/graphql", name: "StashDB" },
    { endpoint: "https://other.example/graphql", name: "OtherDB" },
  ],
}));

vi.mock("../api/client", () => ({
  studios: {
    research: mocks.research,
    rejectMatch: mocks.rejectMatch,
    restoreRejectedMatch: mocks.restoreRejectedMatch,
    findMetadataServerByIds: mocks.findMetadataServerByIds,
    importFromMetadataServer: mocks.importFromMetadataServer,
  },
}));

vi.mock("../state/AppConfigContext", () => ({
  useAppConfig: () => ({ config: { scraping: { metadataServers: mocks.metadataServers } } }),
}));

const studio: Studio = {
  id: 21,
  name: "Local Studio",
  favorite: false,
  organized: false,
  urls: ["https://kept.example"],
  aliases: [],
  tags: [],
  remoteIds: [],
  performerCount: 0,
  childStudioCount: 0,
  videoCount: 0,
  imageCount: 0,
  galleryCount: 0,
  groupCount: 0,
  audioCount: 0,
  textCount: 0,
  createdAt: "2024-01-01T00:00:00Z",
  updatedAt: "2024-01-02T00:00:00Z",
};

const match = (overrides: Partial<MetadataServerStudioMatch> = {}): MetadataServerStudioMatch => ({
  endpoint: "https://stash.example/graphql",
  serverName: "StashDB",
  id: "remote-studio",
  name: "Remote Studio",
  imageUrl: "https://cdn.example/logo.jpg",
  aliases: ["Remote Alias"],
  urls: ["https://remote.example"],
  parentName: "Remote Parent",
  ...overrides,
});

const preview = (...candidates: MetadataServerStudioMatch[]) => ({ threshold: 0.95, candidates, sourceErrors: [] });

function renderTagger(mode: "bulk" | "detail" = "detail", studios: Studio[] = [studio]) {
  const queryClient = new QueryClient({
    defaultOptions: { queries: { retry: false }, mutations: { retry: false } },
  });
  return render(
    <QueryClientProvider client={queryClient}>
      <StudioTagger studios={studios} mode={mode} />
    </QueryClientProvider>,
  );
}

async function search(user: ReturnType<typeof userEvent.setup>) {
  await user.click(await screen.findByRole("button", { name: /^Search$/i }));
  return screen.findByRole("button", { name: /^Apply/ });
}

describe("StudioTagger", () => {
  beforeEach(() => {
    vi.clearAllMocks();
    window.localStorage.clear();
    mocks.research.mockResolvedValue(preview(match()));
    mocks.rejectMatch.mockResolvedValue(undefined);
    mocks.restoreRejectedMatch.mockResolvedValue(undefined);
    mocks.importFromMetadataServer.mockResolvedValue({});
  });

  it("reviews the selected match as a list of facts with the logo and a counted apply button", async () => {
    const user = userEvent.setup();
    renderTagger();
    await search(user);

    expect(await screen.findByAltText("Logo from StashDB")).toBeInTheDocument();
    // Name and parent change, the logo fills an empty field, and both lists gain an entry.
    expect(await screen.findByRole("button", { name: /^Apply 5 changes$/ })).toBeInTheDocument();
    expect(screen.getByText("Aliases")).toBeInTheDocument();
  });

  it("offers the full side-by-side rows behind Adjust", async () => {
    const user = userEvent.setup();
    renderTagger();
    await search(user);

    const adjust = await screen.findByRole("button", { name: "Adjust…" });
    expect(adjust).toHaveAttribute("aria-expanded", "false");
    await user.click(adjust);

    expect(await screen.findByText(/Empty fields are filled from the StashDB/)).toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: "Done adjusting" }));
    expect(screen.queryByText(/Empty fields are filled from the StashDB/)).not.toBeInTheDocument();
  });

  it("does not offer a choice of match when the source returned only one", async () => {
    const user = userEvent.setup();
    renderTagger();
    await search(user);

    expect(screen.queryByRole("button", { name: "Use Remote Studio" })).not.toBeInTheDocument();
    // With nothing to choose between, the row shows no selector at all, not a dot that selects nothing.
    expect(document.querySelectorAll(".rounded-full.border-2")).toHaveLength(0);
  });

  it("names the source in the expanded header instead of repeating what the rows say", async () => {
    const user = userEvent.setup();
    renderTagger();
    await search(user);

    // The name also appears as the Name row's incoming value; the first is the header.
    const header = screen.getAllByText("Remote Studio")[0].closest("div")!;
    expect(header).toHaveTextContent("StashDB");
    expect(header).not.toHaveTextContent("Remote Parent");
  });

  it("lets another match be chosen when the source returned several", async () => {
    const user = userEvent.setup();
    mocks.research.mockResolvedValue(preview(match(), match({ id: "other", name: "Other Studio" })));
    renderTagger();
    await search(user);

    await user.click(await screen.findByRole("button", { name: "Use Other Studio" }));

    expect(await screen.findByRole("button", { name: /^Apply/ })).toBeInTheDocument();
    expect(screen.queryByRole("button", { name: "Use Other Studio" })).not.toBeInTheDocument();
  });

  it("keeps a field the person declines out of the import request", async () => {
    const user = userEvent.setup();
    renderTagger();
    await search(user);

    await user.click(await screen.findByRole("button", { name: "Name: keep current instead" }));
    await user.click(screen.getByRole("button", { name: /^Apply/ }));

    await waitFor(() =>
      expect(mocks.importFromMetadataServer).toHaveBeenCalledWith(
        21,
        expect.objectContaining({
          studioId: "remote-studio",
          fieldStrategies: expect.objectContaining({ name: "ignore" }),
        }),
      ),
    );
  });

  it("researches every server in the preferred order and applies the same studio's other records", async () => {
    const user = userEvent.setup();
    const alsoOn = [{ endpoint: "https://other.example/graphql", serverName: "OtherDB", remoteId: "other-id" }];
    mocks.research.mockResolvedValue(
      preview(match({ metadataServerName: "StashDB", confidence: 0.97, signals: [], alsoOn })),
    );
    renderTagger();
    await search(user);

    // The studio's own name is not sent as words to search for: the run's lookup is what is previewed.
    expect(mocks.research).toHaveBeenCalledWith(21, {
      term: undefined,
      endpoints: ["https://stash.example/graphql", "https://other.example/graphql"],
    });
    expect(screen.getByRole("button", { name: /97% sure/ })).toBeInTheDocument();
    expect(screen.getByText(/Also on OtherDB/)).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: /^Apply/ }));
    await waitFor(() =>
      expect(mocks.importFromMetadataServer).toHaveBeenCalledWith(
        21,
        expect.objectContaining({ endpoint: "https://stash.example/graphql", studioId: "remote-studio", alsoOn }),
      ),
    );
  });

  it("searches for the words typed over the studio's name", async () => {
    const user = userEvent.setup();
    renderTagger();
    const field = await screen.findByDisplayValue("Local Studio");
    await user.clear(field);
    await user.type(field, "Another Name");
    await search(user);

    expect(mocks.research).toHaveBeenCalledWith(21, expect.objectContaining({ term: "Another Name" }));
  });

  it("says which servers could not be asked", async () => {
    const user = userEvent.setup();
    mocks.research.mockResolvedValue({
      ...preview(match()),
      sourceErrors: [{ source: "OtherDB", message: "timed out" }],
    });
    renderTagger();
    await search(user);

    expect(screen.getByText("Could not ask OtherDB (timed out).")).toBeInTheDocument();
  });

  it("applies all only to the studios whose match is sure enough", async () => {
    const user = userEvent.setup();
    const unsure = { ...studio, id: 22, name: "Unsure Studio" };
    mocks.research.mockImplementation((id: number) =>
      Promise.resolve(preview(match({ id: `remote-${id}`, confidence: id === 21 ? 0.99 : 0.6, signals: [] }))),
    );
    renderTagger("bulk", [studio, unsure]);

    await user.click(await screen.findByRole("button", { name: /Search all/i }));
    await screen.findByRole("button", { name: /60% sure/ });
    await user.click(await screen.findByRole("button", { name: /Apply all/i }));

    await waitFor(() => expect(mocks.importFromMetadataServer).toHaveBeenCalledTimes(1));
    expect(mocks.importFromMetadataServer).toHaveBeenCalledWith(21, expect.objectContaining({ studioId: "remote-21" }));
  });

  it("records a match marked as not this studio and takes it out of Apply all", async () => {
    const user = userEvent.setup();
    mocks.research.mockResolvedValue(preview(match({ confidence: 0.99, signals: [] })));
    renderTagger("bulk");
    await user.click(await screen.findByRole("button", { name: /^Search$/i }));
    await screen.findByRole("button", { name: /Apply all \(1\)/ });
    await user.click(await screen.findByRole("button", { name: "Not a match" }));

    await waitFor(() =>
      expect(mocks.rejectMatch).toHaveBeenCalledWith(21, "https://stash.example/graphql", "remote-studio"),
    );
    expect(await screen.findByRole("button", { name: /Marked not a match/ })).toBeInTheDocument();
    expect(screen.getByRole("button", { name: "Apply all" })).toBeDisabled();
  });
  it("narrows the list to the studios whose match reaches the confidence asked for", async () => {
    const user = userEvent.setup();
    const unsure = { ...studio, id: 22, name: "Unsure Studio" };
    const unknown = { ...studio, id: 23, name: "Unknown Studio" };
    mocks.research.mockImplementation((id: number) =>
      Promise.resolve(
        id === 23
          ? preview()
          : preview(match({ id: `remote-${id}`, confidence: id === 21 ? 0.99 : 0.88, signals: [] })),
      ),
    );
    renderTagger("bulk", [studio, unsure, unknown]);

    // Nothing is hidden before a search: there would be nothing left to search.
    await user.click(await screen.findByRole("checkbox", { name: /Only show these/ }));
    expect(screen.getByDisplayValue("Unsure Studio")).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: /Search all/i }));
    await screen.findByRole("button", { name: /99% sure/ });
    await waitFor(() => expect(screen.queryByDisplayValue("Unsure Studio")).not.toBeInTheDocument());
    expect(screen.queryByDisplayValue("Unknown Studio")).not.toBeInTheDocument();
    expect(screen.getByText("(2 hidden)")).toBeInTheDocument();

    // A second pass at a lower confidence brings the next studios in; one with no match stays out.
    const threshold = screen.getByRole("spinbutton", { name: "Minimum confidence for Apply all (percent)" });
    await user.clear(threshold);
    await user.type(threshold, "85");
    expect(await screen.findByDisplayValue("Unsure Studio")).toBeInTheDocument();
    expect(screen.getByText("(1 hidden)")).toBeInTheDocument();

    await user.click(screen.getByRole("checkbox", { name: /Only show these/ }));
    expect(screen.getByDisplayValue("Unknown Studio")).toBeInTheDocument();
  });
});
