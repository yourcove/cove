import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { cleanup, fireEvent, render, screen, waitFor } from "@testing-library/react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import { IdentifyDialog } from "../components/IdentifyDialog";
import { IDENTIFY_PREFERENCES_STORAGE_KEY } from "../components/identifyPreferences";

const api = vi.hoisted(() => ({
  listScrapers: vi.fn(),
  identify: vi.fn(),
  researchScope: vi.fn(),
  servers: [
    { name: "First", endpoint: "https://first.example/graphql" },
    { name: "Second", endpoint: "https://second.example/graphql" },
  ],
}));

vi.mock("../api/client", () => ({
  system: { listScrapers: api.listScrapers },
  metadata: { identify: api.identify },
  videos: { researchScope: api.researchScope },
}));

vi.mock("../state/AppConfigContext", () => ({
  useAppConfig: () => ({ config: { scraping: { metadataServers: api.servers } } }),
}));

const list = { objectFilter: { organized: false } };

function renderDialog(videoIds: number[] = []) {
  const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
  render(
    <QueryClientProvider client={client}>
      <IdentifyDialog open onClose={() => {}} videoIds={videoIds} list={list} />
    </QueryClientProvider>,
  );
}

const start = () => screen.getByRole("button", { name: /^(Preview|Research)/ });

describe("starting Research from a list", () => {
  beforeEach(() => {
    // A source is only asked once a person has switched it on.
    localStorage.setItem(
      IDENTIFY_PREFERENCES_STORAGE_KEY,
      JSON.stringify({
        sources: api.servers.map((server) => ({ id: `metadata-server:${server.endpoint}`, enabled: true })),
      }),
    );
    api.listScrapers.mockResolvedValue([]);
    api.identify.mockResolvedValue({ jobId: "job", runId: "run" });
    api.researchScope.mockImplementation(async ({ withoutResult }: { withoutResult: boolean }) =>
      withoutResult ? { videoIds: [1, 2], linkedVideoIds: [3] } : { videoIds: [1, 2, 4], linkedVideoIds: [3, 5] },
    );
  });
  afterEach(() => {
    cleanup();
    vi.clearAllMocks();
    localStorage.removeItem(IDENTIFY_PREFERENCES_STORAGE_KEY);
  });

  it("counts the videos, skips the linked ones by default and sends exactly those ids", async () => {
    renderDialog();
    expect(start()).toBeDisabled();
    expect(await screen.findByText(/skips 1 video already linked/)).toBeInTheDocument();

    fireEvent.click(screen.getByRole("radio", { name: "All videos matching the filters" }));
    expect(await screen.findByText(/skips 2 videos already linked/)).toBeInTheDocument();
    fireEvent.click(screen.getByRole("checkbox", { name: /Include videos already linked/ }));
    expect(screen.getByText("5 videos")).toBeInTheDocument();
    fireEvent.click(screen.getByRole("radio", { name: /Don't apply anything/ }));
    fireEvent.click(start());

    await waitFor(() => expect(api.identify).toHaveBeenCalledTimes(1));
    expect(api.identify.mock.calls[0][0]).toMatchObject({ videoIds: [1, 2, 4, 3, 5], dryRun: true });
  });

  it("asks again when the servers change", async () => {
    renderDialog();
    await screen.findByText(/skips 1 video/);
    fireEvent.click(screen.getByRole("checkbox", { name: /Second/ }));
    await waitFor(() =>
      expect(api.researchScope).toHaveBeenLastCalledWith(
        expect.objectContaining({ endpoints: ["https://first.example/graphql"], withoutResult: true, ...list }),
      ),
    );
  });

  it("cannot start with nothing to research, which would research the whole library", async () => {
    api.researchScope.mockResolvedValue({ videoIds: [], linkedVideoIds: [3] });
    renderDialog();
    expect(await screen.findByText("0 videos")).toBeInTheDocument();
    expect(start()).toBeDisabled();
    fireEvent.click(start());
    expect(api.identify).not.toHaveBeenCalled();
  });

  it("cannot start when the videos could not be counted", async () => {
    api.researchScope.mockRejectedValue(new Error("offline"));
    renderDialog();
    expect(await screen.findByText(/could not be counted/)).toBeInTheDocument();
    expect(start()).toBeDisabled();
  });

  it("does not start a run that applies nothing without a metadata server, which would only wipe results", async () => {
    api.listScrapers.mockResolvedValue([{ id: "site", name: "Site", entityType: "video", supportedScrapes: ["URL"] }]);
    localStorage.setItem(
      IDENTIFY_PREFERENCES_STORAGE_KEY,
      JSON.stringify({
        sources: [
          ...api.servers.map((server) => ({ id: `metadata-server:${server.endpoint}`, enabled: false })),
          { id: "scraper:site", enabled: true },
        ],
      }),
    );
    renderDialog([7]);
    expect(await screen.findByRole("checkbox", { name: /Site/ })).toBeChecked();
    expect(start()).toBeDisabled();
    expect(screen.getByRole("alert")).toHaveTextContent("asks only metadata servers");
    fireEvent.click(screen.getByRole("radio", { name: /Apply matches at/ }));
    expect(start()).toBeEnabled();
  });

  it("takes an explicit selection as it is, linked videos included", async () => {
    renderDialog([7, 8]);
    expect(screen.getByRole("radio", { name: "Selected videos (2)" })).toBeChecked();
    fireEvent.click(start());
    await waitFor(() => expect(api.identify).toHaveBeenCalledTimes(1));
    expect(api.identify.mock.calls[0][0].videoIds).toEqual([7, 8]);
    expect(api.researchScope).not.toHaveBeenCalled();
  });

  it("opens on the choice that applies nothing, until the person keeps the other one", async () => {
    renderDialog([7]);
    expect(screen.getByRole("radio", { name: /Don't apply anything/ })).toBeChecked();
    expect(start()).toHaveTextContent("Preview 1 video");
    // Applying once does not carry over to the next run.
    fireEvent.click(screen.getByRole("radio", { name: /Apply matches at/ }));
    expect(start()).toHaveTextContent("Research 1 video");
    fireEvent.click(start());
    await waitFor(() => expect(api.identify).toHaveBeenCalledTimes(1));
    expect(api.identify.mock.calls[0][0].dryRun).toBeUndefined();
    cleanup();
    renderDialog([7]);
    expect(screen.getByRole("radio", { name: /Don't apply anything/ })).toBeChecked();

    fireEvent.click(screen.getByRole("radio", { name: /Apply matches at/ }));
    fireEvent.click(screen.getByRole("checkbox", { name: /every time I open Research/ }));
    fireEvent.click(start());
    await waitFor(() => expect(api.identify).toHaveBeenCalledTimes(2));
    cleanup();
    renderDialog([7, 8]);
    expect(screen.getByRole("radio", { name: /Apply matches at/ })).toBeChecked();
    expect(start()).toHaveTextContent("Research 2 videos");
  });

  it("warns when the threshold is lower than the default", () => {
    renderDialog();
    fireEvent.click(screen.getByRole("radio", { name: /Apply matches at/ }));
    expect(screen.queryByText(/lower than your default/)).not.toBeInTheDocument();
    fireEvent.change(screen.getByLabelText("Minimum confidence to apply (percent)"), { target: { value: "80" } });
    expect(screen.getByText(/lower than your default of 95%/)).toBeInTheDocument();
  });
});
