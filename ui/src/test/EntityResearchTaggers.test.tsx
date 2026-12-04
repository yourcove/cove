import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { render, screen, waitFor } from "@testing-library/react";
import userEvent from "@testing-library/user-event";
import type { ReactElement } from "react";
import { beforeEach, describe, expect, it, vi } from "vitest";
import { PerformerTagger } from "../components/PerformerTagger";
import { TagTagger } from "../components/TagTagger";
import type { Performer, Tag } from "../api/types";

// The performer and tag Taggers preview Research the way the video and studio Taggers do: every chosen
// server is asked, each candidate carries its confidence, and an apply adds the other servers' records.

const FIRST = "https://first.example/graphql";
const SECOND = "https://second.example/graphql";

const mocks = vi.hoisted(() => ({
  performerResearch: vi.fn(),
  performerImport: vi.fn(),
  performerReject: vi.fn(),
  previewScrape: vi.fn(),
  tagResearch: vi.fn(),
  tagImport: vi.fn(),
  tagReject: vi.fn(),
  listScrapers: vi.fn(),
}));

vi.mock("../api/client", () => ({
  system: { listScrapers: mocks.listScrapers },
  scrapeAttempts: { resolveRelations: vi.fn().mockResolvedValue({ tags: [], performers: [], studios: [] }) },
  performers: {
    research: mocks.performerResearch,
    rejectMatch: mocks.performerReject,
    restoreRejectedMatch: vi.fn(),
    previewScrape: mocks.previewScrape,
    importFromMetadataServer: mocks.performerImport,
    findMetadataServerByIds: vi.fn(),
    applyScraped: vi.fn(),
  },
  tags: {
    research: mocks.tagResearch,
    rejectMatch: mocks.tagReject,
    restoreRejectedMatch: vi.fn(),
    importFromMetadataServer: mocks.tagImport,
    findMetadataServerByIds: vi.fn(),
  },
}));

vi.mock("../state/AppConfigContext", () => ({
  useSfwMode: () => false,
  useAppConfig: () => ({
    config: {
      scraping: {
        metadataServers: [
          { endpoint: "https://first.example/graphql", name: "First" },
          { endpoint: "https://second.example/graphql", name: "Second" },
        ],
        identifyDefaults: { autoApplyMinConfidence: 90 },
      },
    },
  }),
}));

const performer = (id: number, name: string): Performer => ({
  id,
  name,
  favorite: false,
  urls: [],
  aliases: [],
  tags: [],
  remoteIds: [],
  videoCount: 0,
  imageCount: 0,
  galleryCount: 0,
  groupCount: 0,
  audioCount: 0,
  textCount: 0,
  createdAt: "2024-01-01T00:00:00Z",
  updatedAt: "2024-01-02T00:00:00Z",
});

const tag = (id: number, name: string): Tag =>
  ({
    id,
    name,
    favorite: false,
    organized: false,
    aliases: [],
    remoteIds: [],
    createdAt: "2024-01-01T00:00:00Z",
    updatedAt: "2024-01-02T00:00:00Z",
  }) as unknown as Tag;

const performerMatch = (id: string, confidence: number, extra: object = {}) => ({
  endpoint: FIRST,
  metadataServerName: "First",
  serverName: "",
  id,
  name: `Remote ${id}`,
  deleted: false,
  aliases: [],
  urls: [],
  confidence,
  signals: [{ key: "name", label: "Name", detail: "The names are the same.", weight: 3 }],
  ...extra,
});

const tagMatch = (id: string, confidence: number, extra: object = {}) => ({
  endpoint: FIRST,
  metadataServerName: "First",
  id,
  name: `Remote ${id}`,
  aliases: [],
  confidence,
  signals: [],
  ...extra,
});

const preview = (...candidates: object[]) => ({ threshold: 0.9, candidates, sourceErrors: [] });

function renderWithClient(ui: ReactElement) {
  const queryClient = new QueryClient({ defaultOptions: { queries: { retry: false }, mutations: { retry: false } } });
  return render(<QueryClientProvider client={queryClient}>{ui}</QueryClientProvider>);
}

beforeEach(() => {
  vi.clearAllMocks();
  window.localStorage.clear();
  mocks.listScrapers.mockResolvedValue([
    { id: "scraper", name: "Scraper", entityType: "performer", supportedScrapes: ["name"], urls: [], sourcePath: "" },
  ]);
  mocks.performerImport.mockResolvedValue({});
  mocks.tagImport.mockResolvedValue({});
  mocks.performerReject.mockResolvedValue(undefined);
  mocks.tagReject.mockResolvedValue(undefined);
});

describe("PerformerTagger with Research", () => {
  it("asks every metadata server by default and shows each candidate's confidence and evidence", async () => {
    const user = userEvent.setup();
    const alsoOn = [{ endpoint: SECOND, serverName: "Second", remoteId: "second-id" }];
    mocks.performerResearch.mockResolvedValue(preview(performerMatch("a", 0.96, { alsoOn })));
    renderWithClient(<PerformerTagger performers={[performer(1, "Jane Example")]} mode="detail" />);

    await user.click(await screen.findByRole("button", { name: /^Search$/i }));

    await waitFor(() =>
      expect(mocks.performerResearch).toHaveBeenCalledWith(1, { term: undefined, endpoints: [FIRST, SECOND] }),
    );
    await user.click(await screen.findByRole("button", { name: /96% sure/ }));
    expect(screen.getByText(/The names are the same\./)).toBeInTheDocument();
    expect(screen.getByText(/Also on Second/)).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: /^Apply/ }));
    await waitFor(() =>
      expect(mocks.performerImport).toHaveBeenCalledWith(
        1,
        expect.objectContaining({ endpoint: FIRST, performerId: "a", alsoOn }),
      ),
    );
  });

  it("asks only the one server chosen as the source", async () => {
    const user = userEvent.setup();
    mocks.performerResearch.mockResolvedValue(preview());
    renderWithClient(<PerformerTagger performers={[performer(1, "Jane Example")]} mode="detail" />);

    await user.selectOptions(await screen.findByRole("combobox"), "Second");
    await user.click(screen.getByRole("button", { name: /^Search$/i }));

    await waitFor(() =>
      expect(mocks.performerResearch).toHaveBeenCalledWith(1, { term: undefined, endpoints: [SECOND] }),
    );
  });

  it("still asks a scraper through the scraper, not Research", async () => {
    const user = userEvent.setup();
    mocks.previewScrape.mockResolvedValue({ scraped: { name: "Scraped Jane" } });
    renderWithClient(<PerformerTagger performers={[performer(1, "Jane Example")]} mode="detail" />);

    await user.selectOptions(await screen.findByRole("combobox"), await screen.findByText("Scraper (Scraper)"));
    await user.click(screen.getByRole("button", { name: /^Search$/i }));

    await waitFor(() => expect(mocks.previewScrape).toHaveBeenCalledTimes(1));
    expect(mocks.performerResearch).not.toHaveBeenCalled();
    // A scraper's result is not a guess among candidates, so it carries no confidence.
    expect(screen.queryByText(/% sure/)).not.toBeInTheDocument();
  });

  it("applies all only to the performers at or above the confidence asked for, and never a rejected match", async () => {
    const user = userEvent.setup();
    mocks.performerResearch.mockImplementation((id: number) =>
      Promise.resolve(preview(performerMatch(`remote-${id}`, id === 1 ? 0.97 : id === 2 ? 0.5 : 0.99))),
    );
    renderWithClient(
      <PerformerTagger performers={[performer(1, "Sure"), performer(2, "Unsure"), performer(3, "Rejected")]} />,
    );
    await user.click(await screen.findByRole("button", { name: /hide already tagged|show already tagged/i }));

    await user.click(await screen.findByRole("button", { name: /Search all/i }));
    await screen.findByRole("button", { name: /Apply all \(2\)/ });
    await user.click(screen.getAllByRole("button", { name: "Not a match" })[2]);
    await waitFor(() => expect(mocks.performerReject).toHaveBeenCalledWith(3, FIRST, "remote-3"));

    await user.click(await screen.findByRole("button", { name: /Apply all \(1\)/ }));

    await waitFor(() => expect(mocks.performerImport).toHaveBeenCalledTimes(1));
    expect(mocks.performerImport).toHaveBeenCalledWith(1, expect.objectContaining({ performerId: "remote-1" }));
  });
});

describe("PerformerTagger rows the list is hiding", () => {
  it("neither searches nor applies an already tagged performer while those are hidden", async () => {
    const user = userEvent.setup();
    const tagged = { ...performer(9, "Already Tagged"), remoteIds: [{ endpoint: FIRST, remoteId: "linked" }] };
    mocks.performerResearch.mockImplementation((id: number) =>
      Promise.resolve(preview(performerMatch(`remote-${id}`, 0.99))),
    );
    renderWithClient(<PerformerTagger performers={[tagged, performer(1, "Untagged")]} />);

    expect(await screen.findByDisplayValue("Untagged")).toBeInTheDocument();
    expect(screen.queryByDisplayValue("Already Tagged")).not.toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: /Search all/i }));

    // One row on the list, one search, one row for Apply all.
    await screen.findByRole("button", { name: /Apply all \(1\)/ });
    expect(mocks.performerResearch).toHaveBeenCalledTimes(1);
    expect(mocks.performerResearch).toHaveBeenCalledWith(1, expect.anything());

    await user.click(screen.getByRole("button", { name: /Apply all \(1\)/ }));
    await waitFor(() => expect(mocks.performerImport).toHaveBeenCalledTimes(1));
    expect(mocks.performerImport).toHaveBeenCalledWith(1, expect.anything());
  });
});

describe("TagTagger with Research", () => {
  it("asks every metadata server by default, shows the confidence and applies the other servers' records", async () => {
    const user = userEvent.setup();
    const alsoOn = [{ endpoint: SECOND, serverName: "Second", remoteId: "second-id" }];
    mocks.tagResearch.mockResolvedValue(preview(tagMatch("t", 0.93, { alsoOn })));
    renderWithClient(<TagTagger tags={[tag(7, "Outdoors")]} mode="detail" />);

    await user.click(await screen.findByRole("button", { name: /^Search$/i }));

    await waitFor(() =>
      expect(mocks.tagResearch).toHaveBeenCalledWith(7, { term: undefined, endpoints: [FIRST, SECOND] }),
    );
    expect(await screen.findByRole("button", { name: /93% sure/ })).toBeInTheDocument();
    expect(screen.getByText(/Also on Second/)).toBeInTheDocument();

    await user.click(screen.getByRole("button", { name: "Save" }));
    await waitFor(() =>
      expect(mocks.tagImport).toHaveBeenCalledWith(7, expect.objectContaining({ endpoint: FIRST, tagId: "t", alsoOn })),
    );
  });

  it("hides matches under 1% sure until they are asked for", async () => {
    const user = userEvent.setup();
    mocks.tagResearch.mockResolvedValue(preview(tagMatch("likely", 0.8), tagMatch("unlikely", 0.001)));
    renderWithClient(<TagTagger tags={[tag(7, "Outdoors")]} mode="detail" />);

    await user.click(await screen.findByRole("button", { name: /^Search$/i }));

    expect(await screen.findByText("Remote likely")).toBeInTheDocument();
    expect(screen.queryByText("Remote unlikely")).not.toBeInTheDocument();
    await user.click(screen.getByRole("button", { name: /unlikely/i }));
    expect(screen.getByText("Remote unlikely")).toBeInTheDocument();
  });

  it("records a match marked as not a match", async () => {
    const user = userEvent.setup();
    mocks.tagResearch.mockResolvedValue(preview(tagMatch("t", 0.93)));
    renderWithClient(<TagTagger tags={[tag(7, "Outdoors")]} mode="detail" />);

    await user.click(await screen.findByRole("button", { name: /^Search$/i }));
    await user.click(await screen.findByRole("button", { name: "Not a match" }));

    await waitFor(() => expect(mocks.tagReject).toHaveBeenCalledWith(7, FIRST, "t"));
    expect(await screen.findByRole("button", { name: /Marked not a match/ })).toBeInTheDocument();
  });
});
