import { QueryClient, QueryClientProvider } from "@tanstack/react-query";
import { act, fireEvent, render, screen, waitFor, within } from "@testing-library/react";
import { StrictMode, Suspense, use, type ReactNode } from "react";
import { afterEach, beforeEach, describe, expect, it, vi } from "vitest";
import type {
  FileHealthCatalog,
  FileHealthIssue,
  FileHealthIssuePage,
  FileHealthSettings,
  FileHealthSummary,
} from "../api/types";
import { FileHealthDiagnoseDialog } from "../components/health/FileHealthDiagnoseDialog";
import { fixIntersection, automaticFixes, describeProbeEstimate } from "../components/health/healthModel";
import { FileHealthPage } from "../pages/FileHealthPage";
import { navigateToUrl } from "../router/location";

const mocks = vi.hoisted(() => ({
  catalog: vi.fn(),
  summary: vi.fn(),
  listIssues: vi.fn(),
  listRuns: vi.fn(),
  getRun: vi.fn(),
  applyFix: vi.fn(),
  restoreIssue: vi.fn(),
  startRun: vi.fn(),
  settings: vi.fn(),
  saveSettings: vi.fn(),
  diagnostics: vi.fn(),
}));

vi.mock("../api/client", () => ({
  fileHealth: {
    catalog: mocks.catalog,
    summary: mocks.summary,
    listIssues: mocks.listIssues,
    listRuns: mocks.listRuns,
    getRun: mocks.getRun,
    applyFix: mocks.applyFix,
    restoreIssue: mocks.restoreIssue,
    startRun: mocks.startRun,
    settings: mocks.settings,
    saveSettings: mocks.saveSettings,
    diagnostics: mocks.diagnostics,
    deleteRun: vi.fn(),
    ignoreIssue: vi.fn(),
    relinkIssue: vi.fn(),
    entityIssues: vi.fn(),
  },
  jobs: { get: vi.fn() },
  metadata: { libraryFolders: vi.fn(async () => []) },
}));

const auth = vi.hoisted(() => ({ denied: new Set<string>() }));

vi.mock("../auth/AuthContext", () => ({
  useAuth: () => ({ hasPermission: (permission: string) => !auth.denied.has(permission) }),
}));

const catalog: FileHealthCatalog = {
  checks: [
    {
      id: "missing-files",
      displayName: "Missing files",
      description: "Records whose files are gone.",
      entityKinds: ["video"],
      supportedFixes: ["re-probe", "remove-record", "ignore"],
    },
    {
      id: "missing-assets",
      displayName: "Missing generated assets",
      description: "Videos without covers.",
      entityKinds: ["video"],
      supportedFixes: ["regenerate-assets", "ignore"],
    },
  ],
  fixes: [
    {
      id: "re-probe",
      displayName: "Check again",
      description: "Re-run the check.",
      destructive: false,
      runsInBackground: true,
      requiredPermission: "jobs.run",
      requiresInput: false,
    },
    {
      id: "remove-record",
      displayName: "Remove record",
      description: "Delete the record.",
      destructive: true,
      runsInBackground: true,
      requiredPermission: "library.clean",
      requiresInput: false,
    },
    {
      id: "regenerate-assets",
      displayName: "Regenerate assets",
      description: "Generate the assets.",
      destructive: false,
      runsInBackground: true,
      requiredPermission: "jobs.run",
      requiresInput: false,
    },
    {
      id: "ignore",
      displayName: "Ignore",
      description: "Hide the issue.",
      destructive: false,
      runsInBackground: false,
      requiredPermission: "library.clean",
      requiresInput: false,
    },
  ],
};

const summary: FileHealthSummary = {
  open: 3,
  ignored: 0,
  fixFailed: 0,
  checks: [
    {
      checkId: "missing-files",
      open: 2,
      ignored: 0,
      fixFailed: 0,
      openByCode: { "missing-file": 1, "dangling-file": 1 },
    },
    { checkId: "missing-assets", open: 1, ignored: 0, fixFailed: 0, openByCode: { "missing-assets": 1 } },
  ],
  lastRun: null,
  activeRun: null,
};

const settings: FileHealthSettings = {
  checks: [
    { checkId: "missing-files", enabled: true, showOnVideos: true },
    { checkId: "missing-assets", enabled: true, showOnVideos: true },
  ],
};

function issue(overrides: Partial<FileHealthIssue>): FileHealthIssue {
  return {
    id: 1,
    checkId: "missing-files",
    entityKind: "video",
    entityId: 10,
    fileId: 5,
    entityTitle: "Holiday clip",
    code: "missing-file",
    path: "/library/holiday.mp4",
    detail: "The file no longer exists on disk.",
    applicableFixes: ["re-probe", "remove-record", "ignore"],
    status: "open",
    firstSeenAt: "2026-09-18T00:00:00Z",
    lastSeenAt: "2026-09-18T00:00:00Z",
    ...overrides,
  };
}

const issues: FileHealthIssue[] = [
  issue({ id: 1 }),
  issue({
    id: 2,
    entityId: 11,
    entityTitle: "Old dangling row",
    code: "dangling-file",
    applicableFixes: ["remove-record"],
    detail: "The file row has no owning entity.",
  }),
  issue({
    id: 3,
    entityId: 12,
    entityTitle: "Only ignorable",
    code: "orphan",
    applicableFixes: ["ignore"],
    detail: "Its only file is missing.",
  }),
];

function page(items: FileHealthIssue[]): FileHealthIssuePage {
  return {
    items,
    totalCount: items.length,
    page: 1,
    perPage: 50,
    counts: { open: items.length, ignored: 0, resolved: 0, fixFailed: 0 },
  };
}

function renderPage({ staleTime = 0 }: { staleTime?: number } = {}) {
  const client = new QueryClient({
    defaultOptions: { queries: { retry: false, staleTime }, mutations: { retry: false } },
  });
  // The app mounts under StrictMode, which double-invokes state updaters; mirror it so impure updaters show up here.
  const wrapper = ({ children }: { children: ReactNode }) => (
    <StrictMode>
      <QueryClientProvider client={client}>{children}</QueryClientProvider>
    </StrictMode>
  );
  return { client, ...render(<FileHealthPage onNavigate={vi.fn()} />, { wrapper }) };
}

describe("FileHealthPage", () => {
  beforeEach(() => {
    window.history.replaceState(null, "", "/file-health");
    mocks.catalog.mockResolvedValue(catalog);
    mocks.summary.mockResolvedValue(summary);
    mocks.listIssues.mockResolvedValue(page(issues));
    mocks.listRuns.mockResolvedValue([]);
    mocks.applyFix.mockResolvedValue({ queued: 1, applied: 0, skipped: [], jobId: "fix-job" });
    mocks.restoreIssue.mockResolvedValue(undefined);
    mocks.settings.mockResolvedValue(settings);
    mocks.saveSettings.mockImplementation(async () => settings);
    mocks.startRun.mockResolvedValue({ runId: "run-1", jobId: "job-1" });
    // A started run is followed on the page, which loads it; an undefined result would fail the query.
    mocks.getRun.mockImplementation(async (id: string) => ({
      id,
      jobId: "job-1",
      status: "running",
      checkIds: ["missing-assets"],
      includePaths: [],
      options: {},
      createdAt: "2026-11-13T00:00:00Z",
      checks: [],
    }));
  });

  afterEach(() => {
    auth.denied.clear();
    vi.clearAllMocks();
  });

  it("shows one tab per check with its open count and lists the issues", async () => {
    renderPage();
    const nav = await screen.findByRole("navigation", { name: "Checks" });
    expect(await within(nav).findByRole("button", { name: /Missing files/ })).toHaveTextContent("2");
    expect(within(nav).getByRole("button", { name: /Missing generated assets/ })).toHaveTextContent("1");
    expect(await screen.findAllByTestId("health-issue")).toHaveLength(3);
    expect(screen.getByText("Holiday clip")).toBeInTheDocument();
  });

  it("pages from controls above and below the list", async () => {
    mocks.listIssues.mockResolvedValue({ ...page(issues), totalCount: 120 });
    renderPage();
    const top = await screen.findByRole("navigation", { name: "Issue pages" });
    const bottom = screen.getByRole("navigation", { name: "Issue pages (bottom)" });
    const list = screen.getAllByTestId("health-issue");
    // The top pager precedes the first issue; the bottom one follows the last.
    expect(top.compareDocumentPosition(list[0]) & Node.DOCUMENT_POSITION_FOLLOWING).toBeTruthy();
    expect(bottom.compareDocumentPosition(list[list.length - 1]) & Node.DOCUMENT_POSITION_PRECEDING).toBeTruthy();
    fireEvent.click(within(top).getByRole("button", { name: "Next page" }));
    await waitFor(() => expect(mocks.listIssues).toHaveBeenLastCalledWith(expect.objectContaining({ page: 2 })));
    fireEvent.click(within(bottom).getByRole("button", { name: "Next page" }));
    await waitFor(() => expect(mocks.listIssues).toHaveBeenLastCalledWith(expect.objectContaining({ page: 3 })));
  });

  it("says plainly when an issue has no automatic fix", async () => {
    renderPage();
    const rows = await screen.findAllByTestId("health-issue");
    const ignorableOnly = rows[2];
    expect(within(ignorableOnly).getByText("No automatic fix")).toBeInTheDocument();
    expect(within(rows[0]).queryByText("No automatic fix")).not.toBeInTheDocument();
    expect(automaticFixes(issues[2])).toEqual([]);
  });

  it("offers only the fixes every selected issue shares in the bulk bar", async () => {
    renderPage();
    await screen.findAllByTestId("health-issue");
    fireEvent.click(screen.getByLabelText("Select Holiday clip"));
    fireEvent.click(screen.getByLabelText("Select Old dangling row"));
    const bar = await screen.findByTestId("bulk-bar");
    expect(bar).toHaveTextContent("2 selected");
    expect(within(bar).getByRole("button", { name: "Remove record" })).toBeInTheDocument();
    expect(within(bar).queryByRole("button", { name: "Check again" })).not.toBeInTheDocument();
    expect(fixIntersection([issues[0], issues[1]])).toEqual(["remove-record"]);
  });

  it("selects the whole range between two rows on shift-click", async () => {
    const many = Array.from({ length: 6 }, (_, index) =>
      issue({ id: index + 1, entityId: 20 + index, entityTitle: `Clip ${index + 1}` }),
    );
    mocks.listIssues.mockResolvedValue(page(many));
    renderPage();
    await screen.findAllByTestId("health-issue");
    fireEvent.click(screen.getByLabelText("Select Clip 2"));
    fireEvent.click(screen.getByLabelText("Select Clip 5"), { shiftKey: true });
    expect(await screen.findByTestId("bulk-bar")).toHaveTextContent("4 selected");
    const checked = many.map(
      (item) => (screen.getByLabelText(`Select ${item.entityTitle}`) as HTMLInputElement).checked,
    );
    expect(checked).toEqual([false, true, true, true, true, false]);
  });

  it("selects and clears the whole page from the page checkbox, even with rows already selected", async () => {
    renderPage();
    await screen.findAllByTestId("health-issue");
    fireEvent.click(screen.getByLabelText("Select Holiday clip"));
    const pageBox = (await screen.findByLabelText("Select all on this page")) as HTMLInputElement;
    expect(pageBox.checked).toBe(false);
    expect(pageBox.indeterminate).toBe(true);
    fireEvent.click(pageBox);
    expect(await screen.findByTestId("bulk-bar")).toHaveTextContent("3 selected");
    const allBox = screen.getByLabelText("Select all on this page") as HTMLInputElement;
    expect(allBox.checked).toBe(true);
    expect(allBox.indeterminate).toBe(false);
    fireEvent.click(allBox);
    await waitFor(() => expect(screen.queryByTestId("bulk-bar")).not.toBeInTheDocument());
    for (const title of ["Holiday clip", "Old dangling row", "Only ignorable"])
      expect(screen.getByLabelText(`Select ${title}`)).not.toBeChecked();
  });

  it("keeps the selection when a refetch changes the rows but clears it on another page", async () => {
    mocks.listIssues.mockResolvedValue({ ...page(issues), totalCount: 120 });
    const { client } = renderPage();
    await screen.findAllByTestId("health-issue");
    fireEvent.click(screen.getByLabelText("Select Holiday clip"));
    fireEvent.click(screen.getByLabelText("Select Old dangling row"));
    expect(await screen.findByTestId("bulk-bar")).toHaveTextContent("2 selected");

    // A fix resolved one issue; the polled refetch drops its row.
    mocks.listIssues.mockResolvedValue({ ...page([issues[0], issues[2]]), totalCount: 119 });
    await client.refetchQueries({ queryKey: ["file-health", "issues"] });
    await waitFor(() => expect(screen.getAllByTestId("health-issue")).toHaveLength(2));
    expect(screen.getByTestId("bulk-bar")).toHaveTextContent("1 selected");
    expect(screen.getByLabelText("Select Holiday clip")).toBeChecked();

    fireEvent.click(
      within(screen.getByRole("navigation", { name: "Issue pages" })).getByRole("button", { name: "Next page" }),
    );
    await waitFor(() => expect(screen.queryByTestId("bulk-bar")).not.toBeInTheDocument());
    expect(screen.getByLabelText("Select Holiday clip")).not.toBeChecked();
  });

  it("falls back to the last page that still has issues when the requested page is past the end", async () => {
    window.history.replaceState(null, "", "/file-health?check=missing-files&page=9");
    let releaseLastPage = () => {};
    const lastPageRequested = new Promise<void>((resolve) => (releaseLastPage = resolve));
    mocks.listIssues.mockImplementation(async (options: { page: number }) => {
      if (options.page === 2) await lastPageRequested;
      return { ...page(options.page === 2 ? [issues[0]] : []), totalCount: 51, page: options.page };
    });
    const scrollTo = vi.spyOn(window, "scrollTo").mockImplementation(() => undefined);
    try {
      renderPage();
      await waitFor(() => expect(mocks.listIssues).toHaveBeenCalledWith(expect.objectContaining({ page: 2 })));
      // The empty page says nothing about the one being loaded.
      expect(screen.getByText("Loading issues…")).toBeInTheDocument();
      expect(screen.queryByText(/No open issues/)).not.toBeInTheDocument();

      releaseLastPage();
      expect(await screen.findByText("Holiday clip")).toBeInTheDocument();
      expect(window.location.search).toBe("?check=missing-files&page=2");
    } finally {
      scrollTo.mockRestore();
    }
  });

  it("moves to the last page with issues once every issue on the last page is handled", async () => {
    window.history.replaceState(null, "", "/file-health?page=2");
    let handled = false;
    mocks.applyFix.mockImplementation(async () => {
      handled = true;
      return { queued: 0, applied: 1, skipped: [] };
    });
    mocks.listIssues.mockImplementation(async (options: { page: number }) => ({
      ...page(options.page === 1 ? [issues[1]] : handled ? [] : [issues[0]]),
      totalCount: handled ? 50 : 51,
      page: options.page,
    }));
    const scrollTo = vi.spyOn(window, "scrollTo").mockImplementation(() => undefined);
    try {
      const { client } = renderPage();
      const row = (await screen.findByText("Holiday clip")).closest<HTMLElement>("[data-testid=health-issue]")!;
      fireEvent.click(within(row).getByRole("button", { name: "Ignore" }));

      expect(await screen.findByText("Old dangling row")).toBeInTheDocument();
      expect(screen.queryByText("Holiday clip")).not.toBeInTheDocument();
      expect(window.location.search).toBe("");
      expect(scrollTo).toHaveBeenCalledTimes(1);
      expect(scrollTo).toHaveBeenCalledWith({ top: 0, behavior: "smooth" });

      // The page can fill again, for example when a run finds a new issue, and then it opens as usual.
      handled = false;
      await client.refetchQueries({ queryKey: ["file-health", "issues"], type: "active" });
      const pager = await screen.findByRole("navigation", { name: "Issue pages" });
      fireEvent.click(within(pager).getByRole("button", { name: "Next page" }));
      expect(await screen.findByText("Holiday clip")).toBeInTheDocument();
      expect(window.location.search).toBe("?page=2");
    } finally {
      scrollTo.mockRestore();
    }
  });

  it("drops the removed page from the pager when a background fix empties the last page", async () => {
    window.history.replaceState(null, "", "/file-health?page=2");
    let state: "open" | "queued" | "gone" = "open";
    mocks.applyFix.mockImplementation(async () => {
      state = "queued";
      return { queued: 1, applied: 0, skipped: [], jobId: "fix-job" };
    });
    const queued = issue({ id: 1, lastFix: { fixId: "re-probe", status: "queued" } });
    mocks.listIssues.mockImplementation(async (options: { page: number }) => ({
      ...page(options.page === 1 ? [issues[1]] : state === "gone" ? [] : [state === "queued" ? queued : issues[0]]),
      totalCount: state === "gone" ? 50 : 51,
      page: options.page,
    }));
    const scrollTo = vi.spyOn(window, "scrollTo").mockImplementation(() => undefined);
    try {
      // As in the app, a page loaded moments ago is shown from the cache without asking again.
      renderPage({ staleTime: 30_000 });
      const row = (await screen.findByText("Holiday clip")).closest<HTMLElement>("[data-testid=health-issue]")!;
      fireEvent.click(within(row).getByRole("button", { name: "Check again" }));
      await waitFor(() => expect(mocks.listIssues).toHaveBeenCalledTimes(2));
      const pager = () => within(screen.getByRole("navigation", { name: "Issue pages" }));
      fireEvent.click(pager().getByRole("button", { name: "Previous page" }));
      await screen.findByText("Old dangling row");
      fireEvent.click(pager().getByRole("button", { name: "Next page" }));
      await screen.findByText("Holiday clip");

      state = "gone";
      expect(await screen.findByText("Old dangling row", {}, { timeout: 5000 })).toBeInTheDocument();
      expect(window.location.search).toBe("");
      await waitFor(() => expect(screen.queryByRole("navigation", { name: "Issue pages" })).not.toBeInTheDocument());
    } finally {
      scrollTo.mockRestore();
    }
  }, 10_000);

  it("keeps a requested page while the total still belongs to the previous filter", async () => {
    window.history.replaceState(null, "", "/file-health?check=missing-files");
    let releasePage = () => {};
    const pageRequested = new Promise<void>((resolve) => (releasePage = resolve));
    mocks.listIssues.mockImplementation(async (options: { page: number; checkId?: string }) => {
      if (options.page === 3) await pageRequested;
      return {
        ...page([options.page === 3 ? issues[1] : issues[0]]),
        totalCount: options.checkId ? 1 : 120,
        page: options.page,
      };
    });
    renderPage();
    await screen.findByText("Holiday clip");
    act(() => void navigateToUrl("/file-health?page=3"));
    await waitFor(() => expect(mocks.listIssues).toHaveBeenLastCalledWith(expect.objectContaining({ page: 3 })));
    expect(window.location.search).toBe("?page=3");
    releasePage();
    expect(await screen.findByText("Old dangling row")).toBeInTheDocument();
    expect(window.location.search).toBe("?page=3");
  });

  it("does not write an earlier correction over the address when the page is shown again", async () => {
    window.history.replaceState(null, "", "/file-health?check=missing-files&page=9");
    mocks.listIssues.mockImplementation(async (options: { page: number }) => ({
      ...page(options.page === 1 ? [issues[0]] : []),
      totalCount: 1,
      page: options.page,
    }));
    const scrollTo = vi.spyOn(window, "scrollTo").mockImplementation(() => undefined);
    // React hides the page while something beside it loads, and runs its layout effects again when it is shown.
    const never = new Promise<void>(() => {});
    function Loading({ active }: { active: boolean }) {
      if (active) use(never);
      return null;
    }
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const view = (loading: boolean) => (
      <QueryClientProvider client={client}>
        <Suspense fallback={<p>Loading page</p>}>
          <FileHealthPage onNavigate={vi.fn()} />
          <Loading active={loading} />
        </Suspense>
      </QueryClientProvider>
    );
    try {
      const { rerender } = render(view(false));
      await screen.findByText("Holiday clip");
      expect(window.location.search).toBe("?check=missing-files");
      fireEvent.click(screen.getByRole("button", { name: /Missing generated assets/ }));
      await waitFor(() => expect(window.location.search).toBe("?check=missing-assets"));

      await act(async () => rerender(view(true)));
      await screen.findByText("Loading page");
      await act(async () => rerender(view(false)));
      await waitFor(() => expect(screen.queryByText("Loading page")).not.toBeInTheDocument());
      expect(window.location.search).toBe("?check=missing-assets");
    } finally {
      scrollTo.mockRestore();
    }
  });

  it("requires an acknowledgement before a destructive fix is applied", async () => {
    renderPage();
    const rows = await screen.findAllByTestId("health-issue");
    fireEvent.click(within(rows[0]).getByRole("button", { name: "Remove record" }));
    const dialog = await screen.findByRole("dialog");
    const confirm = within(dialog).getByRole("button", { name: "Remove record" });
    expect(confirm).toBeDisabled();
    fireEvent.click(within(dialog).getByRole("checkbox"));
    expect(confirm).toBeEnabled();
    fireEvent.click(confirm);
    await waitFor(() =>
      expect(mocks.applyFix).toHaveBeenCalledWith("remove-record", { issueIds: [1], input: undefined }),
    );
    expect(await screen.findByRole("status")).toHaveTextContent("Remove record: 1 queued");
  });

  it("lets a user without job access confirm that an offline folder was removed", async () => {
    auth.denied.add("jobs.run");
    mocks.catalog.mockResolvedValue({
      ...catalog,
      fixes: [
        ...catalog.fixes,
        { ...catalog.fixes[1], id: "confirm-folder-removed", displayName: "Folder was removed" },
      ],
    });
    mocks.listIssues.mockResolvedValue(
      page([
        issue({
          id: 4,
          entityKind: "library-path",
          entityId: 0,
          fileId: 0,
          entityTitle: undefined,
          code: "library-path-offline",
          path: "/library/drive",
          applicableFixes: ["re-probe", "confirm-folder-removed", "ignore"],
        }),
      ]),
    );
    renderPage();
    const [row] = await screen.findAllByTestId("health-issue");
    expect(within(row).getByRole("button", { name: "Check again" })).toBeDisabled();
    fireEvent.click(within(row).getByRole("button", { name: "Folder was removed" }));
    const dialog = await screen.findByRole("dialog");
    fireEvent.click(within(dialog).getByRole("checkbox"));
    fireEvent.click(within(dialog).getByRole("button", { name: "Folder was removed" }));
    await waitFor(() =>
      expect(mocks.applyFix).toHaveBeenCalledWith("confirm-folder-removed", { issueIds: [4], input: undefined }),
    );
  });

  it("offers only Restore for an ignored issue", async () => {
    mocks.listIssues.mockResolvedValue(page([issue({ id: 9, status: "ignored", ignoredAt: "2026-09-18T00:00:00Z" })]));
    renderPage();
    const rows = await screen.findAllByTestId("health-issue");
    expect(within(rows[0]).queryByRole("button", { name: "Remove record" })).not.toBeInTheDocument();
    fireEvent.click(within(rows[0]).getByRole("button", { name: "Restore" }));
    await waitFor(() => expect(mocks.restoreIssue).toHaveBeenCalledWith(9));
  });

  it("applies a non-destructive fix immediately and refetches", async () => {
    renderPage();
    const rows = await screen.findAllByTestId("health-issue");
    fireEvent.click(within(rows[0]).getByRole("button", { name: "Check again" }));
    await waitFor(() => expect(mocks.applyFix).toHaveBeenCalledWith("re-probe", { issueIds: [1], input: undefined }));
    await waitFor(() => expect(mocks.listIssues.mock.calls.length).toBeGreaterThan(1));
  });

  it("marks a turned-off check and says its issues are hidden", async () => {
    mocks.settings.mockResolvedValue({
      ...settings,
      checks: [settings.checks[0], { checkId: "missing-assets", enabled: false, showOnVideos: true }],
    });
    renderPage();
    const nav = await screen.findByRole("navigation", { name: "Checks" });
    await waitFor(() =>
      expect(within(nav).getByRole("button", { name: /Missing generated assets/ })).toHaveTextContent("Off"),
    );
    expect(screen.getByText(/are hidden because that check is turned off/)).toBeInTheDocument();
  });

  it("starts a run with only the checks that are on", async () => {
    mocks.settings.mockResolvedValue({
      ...settings,
      checks: [{ checkId: "missing-files", enabled: false, showOnVideos: true }, settings.checks[1]],
    });
    renderPage();
    await screen.findAllByTestId("health-issue");
    await waitFor(() => expect(screen.getByRole("button", { name: /Settings/ })).toBeEnabled());
    fireEvent.click(screen.getByRole("button", { name: /Run checks/ }));
    const dialog = await screen.findByRole("dialog");
    const missingFiles = within(dialog).getByRole("checkbox", { name: /Missing files/ });
    expect(missingFiles).toBeDisabled();
    expect(missingFiles).not.toBeChecked();
    fireEvent.click(within(dialog).getByRole("button", { name: "Start" }));
    await waitFor(() =>
      expect(mocks.startRun).toHaveBeenCalledWith({
        checkIds: ["missing-assets"],
        includePaths: [],
        options: { probeMode: "openIssuesOnly" },
      }),
    );
  });

  it("saves the check switches from the settings dialog", async () => {
    renderPage();
    await waitFor(() => expect(screen.getByRole("button", { name: /Settings/ })).toBeEnabled());
    fireEvent.click(screen.getByRole("button", { name: /Settings/ }));
    const dialog = await screen.findByRole("dialog");
    const [, assetsCard] = within(dialog).getAllByRole("listitem");
    fireEvent.click(within(assetsCard).getByRole("checkbox", { name: /Show on videos/ }));
    fireEvent.click(within(dialog).getByRole("button", { name: "Save" }));
    await waitFor(() =>
      expect(mocks.saveSettings).toHaveBeenCalledWith({
        checks: [
          { checkId: "missing-files", enabled: true, showOnVideos: true },
          { checkId: "missing-assets", enabled: true, showOnVideos: false },
        ],
      }),
    );
  });

  it("labels issues that are stale after their check was turned back on", async () => {
    mocks.listIssues.mockResolvedValue(page([issue({ id: 1, stale: true })]));
    renderPage();
    const [row] = await screen.findAllByTestId("health-issue");
    expect(within(row).getByText("Stale")).toBeInTheDocument();
  });
  it("shows a file the scan did not import by its name, without a link", async () => {
    mocks.listIssues.mockResolvedValue(
      page([
        issue({
          id: 1,
          checkId: "unreadable-media",
          entityKind: "unimported",
          entityId: 0,
          fileId: 0,
          entityTitle: null,
          code: "container-truncated",
          path: "/library/broken.mp4",
          applicableFixes: ["re-probe", "ignore"],
        }),
      ]),
    );
    renderPage();
    const [row] = await screen.findAllByTestId("health-issue");
    expect(within(row).getByText("Not imported")).toBeInTheDocument();
    expect(within(row).getByText("broken.mp4")).toBeInTheDocument();
    expect(within(row).queryByRole("link", { name: /broken\.mp4/ })).not.toBeInTheDocument();
  });

  it("offers Show on videos only for checks that report videos", async () => {
    mocks.catalog.mockResolvedValue({
      ...catalog,
      checks: [catalog.checks[0], { ...catalog.checks[1], entityKinds: ["library-path"] }],
    });
    renderPage();
    await waitFor(() => expect(screen.getByRole("button", { name: /Settings/ })).toBeEnabled());
    fireEvent.click(screen.getByRole("button", { name: /Settings/ }));
    const dialog = await screen.findByRole("dialog");
    const [filesCard, otherCard] = within(dialog).getAllByRole("listitem");
    expect(within(filesCard).getByRole("checkbox", { name: /Show on videos/ })).toBeInTheDocument();
    expect(within(otherCard).queryByRole("checkbox", { name: /Show on videos/ })).not.toBeInTheDocument();
  });
  it("diagnoses an unreadable file and copies a report without names by default", async () => {
    const writeText = vi.fn(async () => undefined);
    Object.defineProperty(navigator, "clipboard", { value: { writeText }, configurable: true });
    mocks.listIssues.mockResolvedValue(
      page([
        issue({ id: 7, checkId: "unreadable-media", code: "container-truncated", applicableFixes: ["re-probe"] }),
        issue({ id: 8 }),
      ]),
    );
    mocks.diagnostics.mockImplementation(async (_id: number, includeNames: boolean) => ({
      report: {
        generatedAt: "2026-11-13T00:00:00Z",
        coveVersion: "1.0.0",
        operatingSystem: "Linux",
        includesNames: includeNames,
        issue: { checkId: "unreadable-media", code: "container-truncated", entityKind: "video", imported: true },
        file: { name: includeNames ? "holiday.mp4" : "file.mp4", extension: ".mp4", mediaKind: "video", exists: true },
        verdict: {
          status: "invalid",
          reason: "the ISO media container is shorter than a declared box",
          rejectedBy: "container structure",
        },
        container: null,
        ffprobe: null,
      },
      markdown: includeNames ? "### report holiday.mp4" : "### report file.mp4",
    }));
    renderPage();
    const rows = await screen.findAllByTestId("health-issue");
    expect(within(rows[1]).queryByRole("button", { name: "Diagnose" })).not.toBeInTheDocument();
    fireEvent.click(within(rows[0]).getByRole("button", { name: "Diagnose" }));

    const dialog = await screen.findByRole("dialog");
    expect(await within(dialog).findByText(/invalid: the ISO media container/)).toBeInTheDocument();
    expect(mocks.diagnostics).toHaveBeenLastCalledWith(7, false);
    fireEvent.click(within(dialog).getByRole("button", { name: /Copy report/ }));
    await waitFor(() => expect(writeText).toHaveBeenCalledWith("### report file.mp4"));

    fireEvent.click(within(dialog).getByRole("checkbox", { name: /Include file and folder names/ }));
    await waitFor(() => expect(mocks.diagnostics).toHaveBeenLastCalledWith(7, true));
    expect(await within(dialog).findByText("### report holiday.mp4")).toBeInTheDocument();
  });
  it("stops the timer that resets the copied state when the dialog goes away", async () => {
    Object.defineProperty(navigator, "clipboard", {
      value: { writeText: vi.fn().mockResolvedValue(undefined) },
      configurable: true,
    });
    mocks.diagnostics.mockResolvedValue({ report: { file: { exists: false } }, markdown: "### report" });
    const setTimer = vi.spyOn(window, "setTimeout");
    const clearTimer = vi.spyOn(window, "clearTimeout");
    const client = new QueryClient({ defaultOptions: { queries: { retry: false } } });
    const { unmount } = render(
      <QueryClientProvider client={client}>
        <FileHealthDiagnoseDialog issue={issue({ id: 7 })} onClose={vi.fn()} />
      </QueryClientProvider>,
    );
    const copy = screen.getByRole("button", { name: /Copy report/ });
    await waitFor(() => expect(copy).toBeEnabled());
    fireEvent.click(copy);
    await waitFor(() => expect(setTimer.mock.calls.some(([, delay]) => delay === 2000)).toBe(true));
    const timer = setTimer.mock.results[setTimer.mock.calls.findIndex(([, delay]) => delay === 2000)].value;

    unmount();

    expect(clearTimer).toHaveBeenCalledWith(timer);
    setTimer.mockRestore();
    clearTimer.mockRestore();
  });

  it("says so when the clipboard is unavailable", async () => {
    Object.defineProperty(navigator, "clipboard", { value: undefined, configurable: true });
    mocks.listIssues.mockResolvedValue(
      page([issue({ id: 7, checkId: "unreadable-media", applicableFixes: ["re-probe"] })]),
    );
    mocks.diagnostics.mockResolvedValue({
      report: {
        generatedAt: "2026-11-13T00:00:00Z",
        coveVersion: "1.0.0",
        operatingSystem: "Linux",
        includesNames: false,
        issue: { checkId: "unreadable-media", code: "probe-invalid", entityKind: "video", imported: true },
        file: { name: "file.mp4", extension: ".mp4", mediaKind: "video", exists: false },
      },
      markdown: "### report",
    });
    renderPage();
    const [row] = await screen.findAllByTestId("health-issue");
    fireEvent.click(within(row).getByRole("button", { name: "Diagnose" }));
    const dialog = await screen.findByRole("dialog");
    expect(await within(dialog).findByText("The file could not be found.")).toBeInTheDocument();
    expect(within(dialog).getByRole("checkbox", { name: /Include file and folder names/ })).toHaveFocus();
    fireEvent.click(within(dialog).getByRole("button", { name: /Copy report/ }));
    expect(await within(dialog).findByRole("alert")).toHaveTextContent("Could not reach the clipboard");
  });

  it("offers no search without file access, since paths and details name files", async () => {
    auth.denied.add("files.read");
    renderPage();
    await screen.findAllByTestId("health-issue");
    expect(screen.queryByRole("searchbox", { name: "Search path or detail" })).not.toBeInTheDocument();
  });

  describe("with no open issues", () => {
    function emptySummary(lastCheckedAt: Record<string, string | null>): FileHealthSummary {
      return {
        ...summary,
        open: 0,
        checks: summary.checks.map((check) => ({
          ...check,
          open: 0,
          openByCode: {},
          lastCheckedAt: lastCheckedAt[check.checkId],
        })),
      };
    }

    beforeEach(() => mocks.listIssues.mockResolvedValue(page([])));

    it("says the checks have not run instead of reporting a clean library", async () => {
      mocks.summary.mockResolvedValue(emptySummary({ "missing-files": null, "missing-assets": null }));
      renderPage();
      expect(await screen.findByText("No full check on record")).toBeInTheDocument();
      expect(screen.queryByText(/No open issues match/)).not.toBeInTheDocument();
      const nav = screen.getByRole("navigation", { name: "Checks" });
      expect(within(nav).getByRole("button", { name: /^All/ })).toHaveTextContent("–");
      expect(within(nav).getByRole("button", { name: /Missing files/ })).toHaveTextContent("–");
      fireEvent.click(screen.getByRole("button", { name: "Run checks now" }));
      expect(await screen.findByRole("dialog")).toBeInTheDocument();
    });

    it("names the checks that have not run when only some have", async () => {
      mocks.summary.mockResolvedValue(
        emptySummary({ "missing-files": "2026-11-13T10:00:00Z", "missing-assets": null }),
      );
      renderPage();
      expect(
        await screen.findByText("Missing generated assets has no finished run over the whole library on record."),
      ).toBeInTheDocument();
      expect(screen.getByText(/No open issues from Missing files, checked/)).toBeInTheDocument();
      const nav = screen.getByRole("navigation", { name: "Checks" });
      expect(within(nav).getByRole("button", { name: /^All/ })).toHaveTextContent("–");
      expect(within(nav).getByRole("button", { name: /Missing files/ })).toHaveTextContent("0");
    });

    it("reports a clean library with the oldest check time once every check has run", async () => {
      mocks.summary.mockResolvedValue(
        emptySummary({ "missing-files": "2026-11-13T10:00:00Z", "missing-assets": "2026-11-12T09:00:00Z" }),
      );
      renderPage();
      expect(await screen.findByText("No open issues match.")).toBeInTheDocument();
      expect(screen.getByText(/^Checked .*2026-11-12/)).toBeInTheDocument();
      expect(screen.queryByRole("button", { name: "Run checks now" })).not.toBeInTheDocument();
      expect(
        within(screen.getByRole("navigation", { name: "Checks" })).getByRole("button", { name: /^All/ }),
      ).toHaveTextContent("0");
    });

    it("leaves a turned-off check out of what needs to have run", async () => {
      mocks.settings.mockResolvedValue({
        checks: [settings.checks[0], { checkId: "missing-assets", enabled: false, showOnVideos: true }],
      });
      const base = emptySummary({ "missing-files": "2026-11-13T10:00:00Z", "missing-assets": null });
      mocks.summary.mockResolvedValue({
        ...base,
        checks: base.checks.map((check) => (check.checkId === "missing-assets" ? { ...check, enabled: false } : check)),
      });
      renderPage();
      expect(await screen.findByText("No open issues match.")).toBeInTheDocument();
      const nav = screen.getByRole("navigation", { name: "Checks" });
      expect(within(nav).getByRole("button", { name: /^All/ })).toHaveTextContent("0");
      const off = within(nav).getByRole("button", { name: /Missing generated assets/ });
      await waitFor(() => expect(off).toHaveTextContent("Off"));
      expect(off).not.toHaveTextContent("–");

      fireEvent.click(off);
      expect(await screen.findByText(/This check is turned off, so it does not run/)).toBeInTheDocument();
      expect(screen.queryByRole("button", { name: "Run checks now" })).not.toBeInTheDocument();
    });

    it("keeps the filter's wording and adds what has not run when a filter matches nothing", async () => {
      window.history.replaceState(null, "", "/file-health?code=orphan");
      mocks.summary.mockResolvedValue(
        emptySummary({ "missing-files": "2026-11-13T10:00:00Z", "missing-assets": null }),
      );
      renderPage();
      expect(
        await screen.findByText("Missing generated assets has no finished run over the whole library on record."),
      ).toBeInTheDocument();
      expect(screen.getByText("No open issues match.")).toBeInTheDocument();
      expect(screen.queryByText(/No open issues from/)).not.toBeInTheDocument();
    });

    it("claims neither a clean library nor a missing run before the summary arrives", async () => {
      mocks.summary.mockReturnValue(new Promise(() => {}));
      renderPage();
      expect(await screen.findByText("No open issues match.")).toBeInTheDocument();
      expect(screen.queryByText("No full check on record")).not.toBeInTheDocument();
      expect(screen.queryByText(/^Checked /)).not.toBeInTheDocument();
    });

    it("asks for a full probe before Unreadable media counts as checked", async () => {
      mocks.summary.mockResolvedValue({
        ...emptySummary({ "missing-files": "2026-11-13T10:00:00Z", "missing-assets": "2026-11-13T10:00:00Z" }),
        checks: [
          ...emptySummary({ "missing-files": "2026-11-13T10:00:00Z", "missing-assets": "2026-11-13T10:00:00Z" }).checks,
          {
            checkId: "unreadable-media",
            open: 0,
            ignored: 0,
            fixFailed: 0,
            openByCode: {},
            lastCheckedAt: null,
            coverage: {
              checked: 1000,
              total: 3000,
              countedAt: "2026-11-14T09:00:00Z",
              kinds: [
                {
                  kind: "video",
                  checked: 900,
                  total: 1000,
                  probePace: { secondsPerFile: 0.5, files: 900 },
                  skipPace: { secondsPerFile: 0.01, files: 900 },
                },
                { kind: "audio", checked: 0, total: 0 },
                {
                  kind: "image",
                  checked: 100,
                  total: 2000,
                  probePace: { secondsPerFile: 0.1, files: 100 },
                  skipPace: { secondsPerFile: 0.01, files: 100 },
                },
              ],
            },
          },
        ],
      });
      mocks.catalog.mockResolvedValue({
        ...catalog,
        checks: [
          ...catalog.checks,
          {
            id: "unreadable-media",
            displayName: "Unreadable media",
            description: "Files ffprobe cannot read.",
            entityKinds: ["video"],
            supportedFixes: ["re-probe", "ignore"],
          },
        ],
      });
      renderPage();
      expect(
        await screen.findByText("Unreadable media has no finished run over the whole library on record."),
      ).toBeInTheDocument();
      expect(
        screen.getByText(
          /counts as checked after a run that probes every media file\. 1,000 of 3,000 media files were probed as of .+; the next full probe skips those that read fine/,
        ),
      ).toBeInTheDocument();

      // Running it from here starts from the full probe, the only mode that counts.
      fireEvent.click(screen.getByRole("button", { name: "Run checks now" }));
      const dialog = await screen.findByRole("dialog");
      expect(within(dialog).getByRole("radio", { name: /Every media file/ })).toBeChecked();

      // A stopped or earlier full probe is not lost: the files it probed are skipped unless asked to probe them again.
      expect(
        within(dialog).getByText(
          /1,000 of 3,000 media files were probed as of .+; the next full probe skips those that read fine/,
        ),
      ).toBeInTheDocument();
      // The estimate counts the files left at the pace the last full probe measured for each type.
      expect(
        within(dialog).getByText(
          "2,000 files to probe and 1,000 unchanged files to check: about 4 minutes at the pace measured by earlier full probes.",
        ),
      ).toBeInTheDocument();
      fireEvent.click(within(dialog).getByRole("checkbox", { name: /Also re-probe files that have not changed/ }));
      expect(
        within(dialog).getByText("3,000 files to probe: about 12 minutes at the pace measured by earlier full probes."),
      ).toBeInTheDocument();

      // Each media type shows how far it has got, and a probe can leave some out.
      expect(within(dialog).getByRole("checkbox", { name: /Images.*100 of 2,000 probed/ })).toBeChecked();
      fireEvent.click(within(dialog).getByRole("checkbox", { name: /^Videos/ }));
      fireEvent.click(within(dialog).getByRole("checkbox", { name: /^Audio/ }));
      fireEvent.click(within(dialog).getByRole("checkbox", { name: /^Images/ }));
      expect(within(dialog).getByText("Choose at least one media type.")).toBeInTheDocument();
      expect(within(dialog).getByRole("button", { name: "Start" })).toBeDisabled();
      fireEvent.click(within(dialog).getByRole("checkbox", { name: /^Images/ }));
      fireEvent.click(within(dialog).getByRole("checkbox", { name: /^Videos/ }));
      expect(
        within(dialog).getByText(/only counts as having covered the library after a probe of every type/),
      ).toBeInTheDocument();
      fireEvent.click(within(dialog).getByRole("button", { name: "Start" }));
      await waitFor(() =>
        expect(mocks.startRun).toHaveBeenCalledWith(
          expect.objectContaining({
            options: { probeMode: "full", reprobeUnchanged: "true", probeKinds: "video,image" },
          }),
        ),
      );
    });

    it("disables running from the empty state while a run is in progress", async () => {
      mocks.summary.mockResolvedValue({
        ...emptySummary({ "missing-files": null, "missing-assets": null }),
        activeRun: {
          id: "run-2",
          jobId: "job-2",
          status: "running",
          checkIds: ["missing-files"],
          includePaths: [],
          options: {},
          createdAt: "2026-11-13T00:00:00Z",
          checks: [],
        },
      });
      renderPage();
      expect(await screen.findByRole("button", { name: "Run checks now" })).toBeDisabled();
    });
  });
});

describe("describeProbeEstimate", () => {
  const coverage = {
    checked: 10,
    total: 1_000_010,
    kinds: [
      {
        kind: "video",
        checked: 10,
        total: 10,
        probePace: { secondsPerFile: 0.2, files: 10 },
        skipPace: { secondsPerFile: 0.01, files: 10 },
      },
      { kind: "image", checked: 0, total: 1_000_000, probePace: { secondsPerFile: 0.25, files: 500 } },
    ],
  };

  it("estimates probing the files left and checking the unchanged ones", () => {
    expect(describeProbeEstimate(coverage, ["video", "audio", "image"], false)).toBe(
      "1,000,000 files to probe and 10 unchanged files to check: about 3 days at the pace measured by earlier full probes.",
    );
    expect(describeProbeEstimate(coverage, ["video"], false)).toBe(
      "No unprobed files. A full probe still checks the size and modified time of the 10 unchanged files (under a minute at the pace measured by earlier full probes) and probes again the files that did not read.",
    );
    expect(describeProbeEstimate(coverage, ["video"], true)).toBe(
      "10 files to probe: under a minute at the pace measured by earlier full probes.",
    );
  });

  it("says what it cannot estimate until a full probe has measured it", () => {
    const unmeasured = { ...coverage, kinds: [{ kind: "image", checked: 0, total: 300 }] };
    expect(describeProbeEstimate(unmeasured, ["image"], false)).toBe(
      "300 files to probe. An estimate appears here once a full probe has measured how fast the files read.",
    );
    const neverSkipped = {
      ...coverage,
      kinds: [{ kind: "image", checked: 100, total: 300, probePace: { secondsPerFile: 1, files: 100 } }],
    };
    expect(describeProbeEstimate(neverSkipped, ["image"], false)).toBe(
      "200 files to probe: about 3 minutes at the pace measured by earlier full probes, plus the time to check the size and modified time of the 100 unchanged files.",
    );
    expect(describeProbeEstimate(null, ["image"], false)).toBeNull();
  });
});
