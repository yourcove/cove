import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type { IdentifyDefaultsConfig, ScraperSummary } from "../api/types";
import { loadFieldsToBringIn } from "../components/fieldsToBringIn";
import { IdentifyDialog } from "../components/IdentifyDialog";
import {
  DEFAULT_IDENTIFY_PREFERENCES,
  IDENTIFY_PREFERENCES_STORAGE_KEY,
  applySavedSources,
  loadIdentifyPreferences,
  type IdentifySource,
} from "../components/identifyPreferences";

const api = vi.hoisted(() => ({
  listScrapers: vi.fn(),
  identify: vi.fn(),
  metadataServers: [] as { name: string; endpoint: string }[],
  identifyDefaults: undefined as IdentifyDefaultsConfig | undefined,
}));

vi.mock("../api/client", () => ({
  system: { listScrapers: api.listScrapers },
  metadata: { identify: api.identify },
}));

vi.mock("../state/AppConfigContext", () => ({
  useAppConfig: () => ({
    config: { scraping: { metadataServers: api.metadataServers, identifyDefaults: api.identifyDefaults } },
  }),
}));

function urlScraper(id: string, name: string): ScraperSummary {
  return { id, name, entityType: "Video", supportedScrapes: ["url"], urls: [], sourcePath: `/scrapers/${id}.yml` };
}

function renderDialog() {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  const onClose = vi.fn();
  const result = render(
    <QueryClientProvider client={client}>
      <IdentifyDialog open onClose={onClose} videoIds={[1]} />
    </QueryClientProvider>,
  );
  return { ...result, onClose };
}

const source = (id: string, enabled = true): IdentifySource => ({ id, name: id, type: "scraper", enabled });

describe("identify preferences", () => {
  afterEach(() => localStorage.removeItem(IDENTIFY_PREFERENCES_STORAGE_KEY));

  it("leaves the confidence to the configured default when nothing has been saved", () => {
    expect(loadIdentifyPreferences()).toEqual(DEFAULT_IDENTIFY_PREFERENCES);
    expect(DEFAULT_IDENTIFY_PREFERENCES.minConfidence).toBeUndefined();
  });

  it("keeps saved values and drops malformed ones", () => {
    localStorage.setItem(
      IDENTIFY_PREFERENCES_STORAGE_KEY,
      JSON.stringify({
        sources: [{ id: "scraper:a", enabled: true }, { id: 3 }, "junk"],
        minConfidence: 80,
        markOrganized: "yes",
        createTags: false,
        fieldStrategies: { title: "overwrite", code: "replace" },
        performerGenders: ["Female", "Robot"],
      }),
    );
    expect(loadIdentifyPreferences()).toEqual({
      ...DEFAULT_IDENTIFY_PREFERENCES,
      sources: [{ id: "scraper:a", enabled: true }],
      minConfidence: 80,
      createTags: false,
      fieldStrategies: { title: "overwrite" },
      performerGenders: ["Female"],
    });
  });

  it("falls back to the defaults when storage holds unreadable JSON", () => {
    localStorage.setItem(IDENTIFY_PREFERENCES_STORAGE_KEY, "{not json");
    expect(loadIdentifyPreferences()).toEqual(DEFAULT_IDENTIFY_PREFERENCES);
  });

  it("restores the saved order and state, and adds unseen sources switched off", () => {
    const available = [source("a"), source("b"), source("c"), source("new")];
    const saved = [
      { id: "c", enabled: true },
      { id: "gone", enabled: true },
      { id: "a", enabled: false },
      { id: "b", enabled: true },
    ];
    expect(applySavedSources(available, saved).map((s) => [s.id, s.enabled])).toEqual([
      ["c", true],
      ["a", false],
      ["b", true],
      ["new", false],
    ]);
  });

  it("starts every source switched off when nothing has been saved", () => {
    expect(applySavedSources([source("a"), source("b")], []).every((s) => !s.enabled)).toBe(true);
  });
});

describe("IdentifyDialog remembered choices", () => {
  beforeEach(() => {
    api.metadataServers = [{ name: "Box", endpoint: "https://box.example/graphql" }];
    api.listScrapers.mockResolvedValue([urlScraper("site-a", "Site A")]);
    api.identify.mockResolvedValue({ jobId: "job-1" });
  });

  afterEach(() => {
    cleanup();
    localStorage.clear();
    vi.clearAllMocks();
    api.identifyDefaults = undefined;
  });

  it("keeps an opt-out from the organized default when scrapers arrive late and on the next run", async () => {
    api.identifyDefaults = {
      createTags: true,
      createPerformers: true,
      createStudios: true,
      markOrganized: true,
      autoApplyMinConfidence: 95,
      multipleServers: "fill-gaps",
    };
    let finishLoading!: (scrapers: ScraperSummary[]) => void;
    api.listScrapers.mockReturnValueOnce(
      new Promise<ScraperSummary[]>((resolve) => {
        finishLoading = resolve;
      }),
    );
    const first = renderDialog();
    fireEvent.click(await screen.findByRole("checkbox", { name: /Box/ }));
    fireEvent.click(screen.getByRole("button", { name: "Options" }));
    const organized = screen.getByRole("checkbox", { name: "Mark researched videos as organized" });
    expect(organized).toBeChecked();
    fireEvent.click(organized);
    finishLoading([urlScraper("site-a", "Site A")]);
    await screen.findByRole("checkbox", { name: /Site A/ });
    expect(organized).not.toBeChecked();
    fireEvent.click(screen.getByRole("radio", { name: /Apply matches at/ }));
    fireEvent.click(screen.getByRole("button", { name: /^Research/ }));
    await waitFor(() => expect(first.onClose).toHaveBeenCalled());
    expect(api.identify).toHaveBeenCalledWith(expect.objectContaining({ markOrganized: false }));
    first.unmount();

    renderDialog();
    fireEvent.click(await screen.findByRole("button", { name: "Options" }));
    expect(screen.getByRole("checkbox", { name: "Mark researched videos as organized" })).not.toBeChecked();
  });

  it("ignores an organized choice that was saved before any run", () => {
    localStorage.setItem(IDENTIFY_PREFERENCES_STORAGE_KEY, JSON.stringify({ sources: [], markOrganized: false }));
    expect(loadIdentifyPreferences().markOrganized).toBeUndefined();

    localStorage.setItem(
      IDENTIFY_PREFERENCES_STORAGE_KEY,
      JSON.stringify({ sources: [], markOrganized: false, createTags: true }),
    );
    expect(loadIdentifyPreferences().markOrganized).toBe(false);
  });

  it("opens with no sources selected and the configured confidence", async () => {
    renderDialog();
    expect(await screen.findByRole("checkbox", { name: /Site A/ })).not.toBeChecked();
    expect(screen.getByRole("checkbox", { name: /Box/ })).not.toBeChecked();
    expect(screen.getByRole("button", { name: /^(Preview|Research)/ })).toBeDisabled();
    expect(screen.getByRole("spinbutton", { name: "Minimum confidence to apply (percent)" })).toHaveValue(95);
  });

  it("sends and remembers the last-used sources and options", async () => {
    const first = renderDialog();
    fireEvent.click(await screen.findByRole("checkbox", { name: /Site A/ }));
    fireEvent.click(screen.getByRole("button", { name: "Options" }));
    fireEvent.change(screen.getByRole("spinbutton", { name: "Minimum confidence to apply (percent)" }), {
      target: { value: "80" },
    });
    fireEvent.click(screen.getByRole("checkbox", { name: "Mark researched videos as organized" }));
    fireEvent.click(screen.getByRole("radio", { name: /Apply matches at/ }));
    fireEvent.click(screen.getByRole("button", { name: /^(Preview|Research)/ }));

    await waitFor(() => expect(first.onClose).toHaveBeenCalled());
    expect(api.identify).toHaveBeenCalledWith(
      expect.objectContaining({ sources: ["Site A"], minConfidence: 80, markOrganized: true }),
    );
    first.unmount();

    // A scraper installed since the last run is listed, but not used until the user opts in.
    api.listScrapers.mockResolvedValue([urlScraper("site-a", "Site A"), urlScraper("site-b", "Site B")]);
    renderDialog();
    expect(await screen.findByRole("checkbox", { name: /Site B/ })).not.toBeChecked();
    expect(screen.getByRole("checkbox", { name: /Site A/ })).toBeChecked();
    expect(screen.getByRole("checkbox", { name: /Box/ })).not.toBeChecked();
    fireEvent.click(screen.getByRole("button", { name: "Options" }));
    expect(screen.getByRole("spinbutton", { name: "Minimum confidence to apply (percent)" })).toHaveValue(80);
    expect(screen.getByRole("checkbox", { name: "Mark researched videos as organized" })).toBeChecked();
  });

  it("leaves an unticked field alone for this run, and changes the shared list only when asked", async () => {
    const first = renderDialog();
    fireEvent.click(await screen.findByRole("checkbox", { name: /Box/ }));
    expect(screen.queryByRole("button", { name: "Save as default" })).not.toBeInTheDocument();
    fireEvent.change(screen.getByRole("combobox", { name: /^Title:/ }), { target: { value: "overwrite" } });
    fireEvent.click(screen.getByRole("checkbox", { name: "Details" }));
    fireEvent.click(screen.getByRole("checkbox", { name: "Cover" }));
    expect(screen.queryByRole("combobox", { name: /^Details:/ })).not.toBeInTheDocument();
    fireEvent.click(screen.getByRole("radio", { name: /Apply matches at/ }));
    fireEvent.click(screen.getByRole("button", { name: /^Research/ }));

    await waitFor(() => expect(first.onClose).toHaveBeenCalled());
    const request = api.identify.mock.calls[0][0];
    expect(request.setCoverImage).toBe(false);
    expect(request.fieldStrategies).toMatchObject({ title: "overwrite", details: "ignore", tags: "merge" });
    expect(request.fieldStrategies).not.toHaveProperty("image");
    first.unmount();

    renderDialog();
    expect(await screen.findByRole("checkbox", { name: "Details" })).toBeChecked();
    fireEvent.click(screen.getByRole("checkbox", { name: "Details" }));
    fireEvent.click(screen.getByRole("button", { name: "Save as default" }));
    expect(loadFieldsToBringIn()).toMatchObject({ details: false, image: true });
    expect(screen.queryByRole("button", { name: "Save as default" })).not.toBeInTheDocument();
  });

  it("remembers the source selection without a run", async () => {
    const first = renderDialog();
    fireEvent.click(await screen.findByRole("checkbox", { name: /Box/ }));
    first.unmount();

    renderDialog();
    expect(await screen.findByRole("checkbox", { name: /Site A/ })).not.toBeChecked();
    expect(screen.getByRole("checkbox", { name: /Box/ })).toBeChecked();
    expect(api.identify).not.toHaveBeenCalled();
  });
});
