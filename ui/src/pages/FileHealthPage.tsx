import { SubviewMenu } from "../components/SubviewMenu";
import { useCallback, useEffect, useLayoutEffect, useMemo, useRef, useState } from "react";
import { keepPreviousData, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import {
  AlertTriangle,
  CheckCircle2,
  CircleDashed,
  ChevronDown,
  History,
  Loader2,
  Play,
  RotateCcw,
  Search,
  Settings2,
  Trash2,
  X,
} from "lucide-react";
import { fileHealth, jobs as jobsApi } from "../api/client";
import type {
  FileHealthIssue,
  FileHealthFixInfo,
  FileHealthIssueFilter,
  FileHealthIssueStatus,
  FileHealthRunInfo,
  FileHealthRunRequest,
  FileHealthSettingsUpdate,
} from "../api/types";
import { useAuth } from "../auth/AuthContext";
import { useMultiSelect } from "../hooks/useMultiSelect";
import { PaginationControls } from "../components/PaginationControls";
import { AnchoredPopover } from "../components/duplicates/AnchoredPopover";
import { FileHealthFixDialog, type FixTarget } from "../components/health/FileHealthFixDialog";
import { FileHealthIssueRow } from "../components/health/FileHealthIssueRow";
import { FileHealthDiagnoseDialog } from "../components/health/FileHealthDiagnoseDialog";
import { FileHealthRunSetup } from "../components/health/FileHealthRunSetup";
import { FileHealthSettingsDialog } from "../components/health/FileHealthSettingsDialog";
import {
  ENTITY_KIND_LABELS,
  isCheckEnabled,
  PAGE_SIZES,
  CONFIRM_FOLDER_REMOVED_FIX,
  RELINK_FIX,
  REMOVE_RECORD_FIX,
  UNREADABLE_MEDIA_CHECK,
  STATUS_FILTERS,
  checkCoverage,
  describeProbeProgress,
  type CheckCoverage,
  describeCode,
  fixIntersection,
  formatWhen,
} from "../components/health/healthModel";
import { LOCATION_CHANGE_EVENT, navigateToUrl } from "../router/location";

interface Props {
  onNavigate: (route: any) => void;
}

interface UrlState {
  run?: string;
  check?: string;
  status: FileHealthIssueStatus;
  code?: string;
  q: string;
  page: number;
  fixable?: boolean;
  entityKind?: string;
  entityId?: number;
}

function readUrlState(): UrlState {
  const params = new URLSearchParams(window.location.search);
  const status = params.get("status");
  const entityId = Number(params.get("entityId"));
  return {
    run: params.get("run") ?? undefined,
    check: params.get("check") ?? undefined,
    status: status === "ignored" || status === "resolved" ? status : "open",
    code: params.get("code") ?? undefined,
    q: params.get("q") ?? "",
    page: Math.max(1, Number(params.get("page")) || 1),
    fixable: params.get("fixable") === "true" ? true : undefined,
    entityKind: params.get("entityKind") ?? undefined,
    entityId: Number.isFinite(entityId) && entityId > 0 ? entityId : undefined,
  };
}

function writeUrlState(state: UrlState) {
  const params = new URLSearchParams();
  if (state.run) params.set("run", state.run);
  if (state.check) params.set("check", state.check);
  if (state.status !== "open") params.set("status", state.status);
  if (state.code) params.set("code", state.code);
  if (state.q) params.set("q", state.q);
  if (state.page > 1) params.set("page", String(state.page));
  if (state.fixable) params.set("fixable", "true");
  if (state.entityKind && state.entityId) {
    params.set("entityKind", state.entityKind);
    params.set("entityId", String(state.entityId));
  }
  const query = params.toString();
  window.history.replaceState(window.history.state, "", `${window.location.pathname}${query ? `?${query}` : ""}`);
}

type Notice = { tone: "info" | "success" | "error"; message: string };

const RUNNING_STATUSES = new Set(["pending", "running"]);

export function FileHealthPage({ onNavigate }: Props) {
  void onNavigate;
  const queryClient = useQueryClient();
  const { hasPermission } = useAuth();
  const canRun = hasPermission("library.clean") && hasPermission("jobs.run");
  const canReadFiles = hasPermission("files.read");

  const [url, setUrl] = useState<UrlState>(readUrlState);
  // Back/forward and in-app links to this page change the URL without remounting; keep the state in step.
  useEffect(() => {
    const sync = () => setUrl(readUrlState());
    window.addEventListener(LOCATION_CHANGE_EVENT, sync);
    window.addEventListener("popstate", sync);
    return () => {
      window.removeEventListener(LOCATION_CHANGE_EVENT, sync);
      window.removeEventListener("popstate", sync);
    };
  }, []);
  const updateUrl = useCallback((patch: Partial<UrlState>) => {
    setUrl((current) => {
      const next = { ...current, ...patch };
      writeUrlState(next);
      return next;
    });
  }, []);
  const [pageSize, setPageSize] = useState<number>(50);
  const [queryDraft, setQueryDraft] = useState(url.q);
  const [setupOpen, setSetupOpen] = useState(false);
  const [setupProbeMode, setSetupProbeMode] = useState<string | undefined>();
  const [settingsOpen, setSettingsOpen] = useState(false);
  const [historyOpen, setHistoryOpen] = useState(false);
  const [notice, setNotice] = useState<Notice | null>(null);
  const [diagnosing, setDiagnosing] = useState<FileHealthIssue | null>(null);
  const [fixTarget, setFixTarget] = useState<
    (FixTarget & { issueIds?: number[]; filter?: FileHealthIssueFilter }) | null
  >(null);
  const historyButtonRef = useRef<HTMLButtonElement>(null);

  useEffect(() => {
    const timer = window.setTimeout(() => {
      if (queryDraft !== url.q) updateUrl({ q: queryDraft, page: 1 });
    }, 300);
    return () => window.clearTimeout(timer);
  }, [queryDraft, url.q, updateUrl]);

  useEffect(() => {
    if (!notice || notice.tone === "error") return;
    const timer = window.setTimeout(() => setNotice(null), 5000);
    return () => window.clearTimeout(timer);
  }, [notice]);

  const catalogQuery = useQuery({
    queryKey: ["file-health", "catalog"],
    queryFn: () => fileHealth.catalog(),
    staleTime: 5 * 60_000,
  });
  const checks = useMemo(() => catalogQuery.data?.checks ?? [], [catalogQuery.data]);
  const fixes = useMemo(
    () => new Map<string, FileHealthFixInfo>((catalogQuery.data?.fixes ?? []).map((fix) => [fix.id, fix])),
    [catalogQuery.data],
  );

  const settingsQuery = useQuery({
    queryKey: ["file-health", "settings"],
    queryFn: () => fileHealth.settings(),
    staleTime: 60_000,
  });
  const settings = settingsQuery.data ?? null;
  const disabledChecks = checks.filter((check) => !isCheckEnabled(settings, check.id));

  const summaryQuery = useQuery({
    queryKey: ["file-health", "summary"],
    queryFn: () => fileHealth.summary(),
    refetchInterval: (query) => (query.state.data?.activeRun ? 2000 : false),
  });
  const summary = summaryQuery.data;
  const activeRun = summary?.activeRun ?? null;

  const runQuery = useQuery({
    queryKey: ["file-health", "run", url.run],
    queryFn: () => fileHealth.getRun(url.run!),
    enabled: Boolean(url.run),
    refetchInterval: (query) => (query.state.data && RUNNING_STATUSES.has(query.state.data.status) ? 1000 : false),
  });
  const run = runQuery.data ?? null;
  const runIsRunning = Boolean(run && RUNNING_STATUSES.has(run.status));
  const jobQuery = useQuery({
    queryKey: ["job", run?.jobId],
    queryFn: () => jobsApi.get(run!.jobId!),
    enabled: Boolean(runIsRunning && run?.jobId),
    refetchInterval: 1000,
    retry: false,
  });
  const previousRunning = useRef(false);
  useEffect(() => {
    if (previousRunning.current && !runIsRunning) {
      void queryClient.invalidateQueries({ queryKey: ["file-health"] });
    }
    previousRunning.current = runIsRunning;
  }, [runIsRunning, queryClient]);

  const filter: FileHealthIssueFilter = useMemo(
    () => ({
      checkId: url.check,
      status: url.status,
      code: url.code,
      query: url.q || undefined,
      fixable: url.fixable,
      entityKind: url.entityKind,
      entityId: url.entityId,
    }),
    [url.check, url.status, url.code, url.q, url.fixable, url.entityKind, url.entityId],
  );
  const issuesQuery = useQuery({
    queryKey: ["file-health", "issues", filter, url.page, pageSize],
    queryFn: () => fileHealth.listIssues({ ...filter, page: url.page, perPage: pageSize }),
    placeholderData: keepPreviousData,
    refetchInterval: (query) =>
      query.state.data?.items.some(
        (issue) => issue.lastFix?.status === "queued" || issue.lastFix?.status === "processing",
      )
        ? 2000
        : false,
  });
  const issues = useMemo(() => issuesQuery.data?.items ?? [], [issuesQuery.data]);
  const totalPages = Math.max(1, Math.ceil((issuesQuery.data?.totalCount ?? 0) / pageSize));
  // Handling every issue on the last page empties it, so the page in the URL can end up past the end. Pull it back to
  // the last page that has issues. An issue whose fix is queued, running or failed is still listed, so it holds the page.
  const [correctedUrl, setCorrectedUrl] = useState<UrlState | null>(null);
  if (issuesQuery.isSuccess && !issuesQuery.isPlaceholderData && url.page > totalPages) {
    const corrected = { ...url, page: totalPages };
    setUrl(corrected);
    setCorrectedUrl(corrected);
  }
  // Only a correction that still applies is written here: writing on every change could overwrite the address of a
  // page navigated to, and React runs this again when it shows a page it had hidden.
  useLayoutEffect(() => {
    if (correctedUrl && correctedUrl === url) writeUrlState(correctedUrl);
  }, [correctedUrl, url]);
  useEffect(() => {
    if (!correctedUrl) return;
    window.scrollTo({ top: 0, behavior: "smooth" });
    // The page just left is cached as empty. It can fill again, and the cached result would then send the user
    // straight back here.
    queryClient.removeQueries({ queryKey: ["file-health", "issues"], type: "inactive" });
    // The page now shown may come from the cache with the old total, whose pager still offers the page just left.
    void queryClient.invalidateQueries({ queryKey: ["file-health", "issues"] }, { cancelRefetch: false });
  }, [correctedUrl, queryClient]);
  // An empty page kept on screen while another one loads says nothing about what is coming.
  const awaitingIssues = issuesQuery.isLoading || (issuesQuery.isPlaceholderData && issues.length === 0);
  // Refetches while fixes run must not drop the selection; a new filter, page or page size starts afresh.
  const selectionResetKey = JSON.stringify([filter, url.page, pageSize]);
  const {
    selectedIds: selected,
    toggle,
    selectAll,
    selectNone,
  } = useMultiSelect(issues, { preserveOnItemsChange: true, resetKey: selectionResetKey });
  const selectedIssues = useMemo(() => issues.filter((issue) => selected.has(issue.id)), [issues, selected]);
  const allOnPageSelected = issues.length > 0 && selectedIssues.length === issues.length;
  const pageCheckboxRef = useRef<HTMLInputElement>(null);
  useEffect(() => {
    if (pageCheckboxRef.current)
      pageCheckboxRef.current.indeterminate = selectedIssues.length > 0 && !allOnPageSelected;
  }, [selectedIssues.length, allOnPageSelected]);
  const bulkFixes = useMemo(
    () => fixIntersection(selectedIssues).filter((fix) => fix !== RELINK_FIX),
    [selectedIssues],
  );

  const invalidate = () => queryClient.invalidateQueries({ queryKey: ["file-health"] });
  const reportError = (what: string) => (error: unknown) =>
    setNotice({ tone: "error", message: `${what}: ${error instanceof Error ? error.message : "request failed"}` });

  const startMutation = useMutation({
    mutationFn: (request: FileHealthRunRequest) => fileHealth.startRun(request),
    onError: reportError("Could not start the run"),
    onSuccess: (started) => {
      setSetupOpen(false);
      updateUrl({ run: started.runId });
      void invalidate();
    },
  });
  const saveSettingsMutation = useMutation({
    mutationFn: (update: FileHealthSettingsUpdate) => fileHealth.saveSettings(update),
    onSuccess: () => {
      setSettingsOpen(false);
      setNotice({ tone: "success", message: "File Health settings saved." });
      void invalidate();
      // Video badges and the scan and generate defaults read these settings too.
      void queryClient.invalidateQueries({ queryKey: ["videos"] });
      void queryClient.invalidateQueries({ queryKey: ["video"] });
      void queryClient.invalidateQueries({ queryKey: ["system-config"] });
    },
  });

  const deleteRunMutation = useMutation({
    mutationFn: (runId: string) => fileHealth.deleteRun(runId),
    onError: reportError("Could not delete the run"),
    onSuccess: (_, runId) => {
      if (url.run === runId) updateUrl({ run: undefined });
      void invalidate();
    },
  });
  const restoreMutation = useMutation({
    mutationFn: (issueId: number) => fileHealth.restoreIssue(issueId),
    onError: reportError("Could not restore the issue"),
    onSuccess: () => {
      setNotice({ tone: "success", message: "Issue restored to the open list." });
      void invalidate();
    },
  });
  const applyMutation = useMutation({
    mutationFn: ({
      fixId,
      issueIds,
      filter: all,
      input,
    }: {
      fixId: string;
      issueIds?: number[];
      filter?: FileHealthIssueFilter;
      input?: string;
    }) => fileHealth.applyFix(fixId, all ? { all: true, filter: all, input } : { issueIds, input }),
    onError: reportError("Fix failed"),
    onSuccess: (result, variables) => {
      const fixName = fixes.get(variables.fixId)?.displayName ?? variables.fixId;
      const parts: string[] = [];
      if (result.queued > 0) parts.push(`${result.queued} queued`);
      if (result.applied > 0) parts.push(`${result.applied} applied`);
      if (result.skipped.length > 0) parts.push(`${result.skipped.length} skipped`);
      const skippedDetail =
        result.skipped.length > 0 && result.skipped.length <= 3
          ? ` (${result.skipped.map((item) => item.reason).join("; ")})`
          : "";
      setNotice({
        tone: result.queued + result.applied > 0 ? "success" : "info",
        message: `${fixName}: ${parts.join(", ") || "nothing to do"}${skippedDetail}`,
      });
      setFixTarget(null);
      selectNone();
      void invalidate();
    },
  });

  const requestFix = (fixId: string, issueIds: number[], matchingFilter = false) => {
    const fix = fixes.get(fixId);
    if (!fix) return;
    const count = matchingFilter ? (issuesQuery.data?.totalCount ?? 0) : issueIds.length;
    if (!fix.destructive && !fix.requiresInput) {
      applyMutation.mutate(matchingFilter ? { fixId, filter } : { fixId, issueIds });
      return;
    }
    applyMutation.reset();
    setFixTarget({ fix, count, matchingFilter, issueIds, filter: matchingFilter ? filter : undefined });
  };

  const canApply = (fixId: string) => {
    const fix = fixes.get(fixId);
    if (!fix) return false;
    if (fix.id === RELINK_FIX && !canReadFiles) return false;
    // The fixes that delete records have their own routes gated only by their permission; every other fix goes through
    // the jobs-gated fixes route as well.
    if (fix.id === REMOVE_RECORD_FIX || fix.id === CONFIRM_FOLDER_REMOVED_FIX)
      return hasPermission(fix.requiredPermission);
    return hasPermission("jobs.run") && hasPermission(fix.requiredPermission);
  };

  const activeCheck = checks.find((check) => check.id === url.check) ?? null;
  const codeOptions = useMemo(() => {
    const counts =
      summary?.checks
        // The All tab hides turned-off checks, so their codes are not offered there.
        .filter((check) => (url.check ? check.checkId === url.check : check.enabled !== false))
        .flatMap((check) => Object.entries(check.openByCode)) ?? [];
    const merged = new Map<string, number>();
    for (const [code, count] of counts) merged.set(code, (merged.get(code) ?? 0) + count);
    return [...merged.entries()].sort((a, b) => b[1] - a[1]);
  }, [summary, url.check]);
  // What an empty list speaks for: the open tab's check, or on All every check. A turned-off check does not run, so
  // it never counts, here or in the tab badges.
  const coverage = useMemo(
    () =>
      summary
        ? checkCoverage(
            summary.checks.filter((check) => check.enabled !== false && (!url.check || check.checkId === url.check)),
          )
        : null,
    [summary, url.check],
  );
  const checkNames = (items: { checkId: string }[]) =>
    items.map((item) => checks.find((check) => check.id === item.checkId)?.displayName ?? item.checkId).join(", ");
  const openRunSetup = (probeMode?: string) => {
    startMutation.reset();
    setSetupProbeMode(probeMode);
    setSetupOpen(true);
  };

  const pageCheckbox = (
    <label className="inline-flex cursor-pointer items-center gap-2 text-xs text-secondary hover:text-foreground">
      <input
        ref={pageCheckboxRef}
        type="checkbox"
        checked={allOnPageSelected}
        onChange={() => (allOnPageSelected ? selectNone() : selectAll())}
        className="h-4 w-4 accent-accent"
      />
      Select all on this page
    </label>
  );

  return (
    <div className="mx-auto flex max-w-6xl flex-col gap-4 p-4">
      <header className="flex flex-wrap items-start justify-between gap-3">
        <div>
          <h1 className="text-xl font-semibold text-foreground">File Health</h1>
          <p className="mt-1 max-w-2xl text-sm text-secondary">
            Missing files, unreadable media and failed asset generation. Findings stay here until you fix them, ignore
            them, or a later run no longer sees them.
          </p>
          {summary?.lastRun ? (
            <p className="mt-1 text-xs text-muted">
              Last run {formatWhen(summary.lastRun.completedAt ?? summary.lastRun.createdAt)} · {summary.lastRun.status}
              {summary.lastRun.error ? ` · ${summary.lastRun.error}` : ""}
            </p>
          ) : null}
        </div>
        <div className="flex items-center gap-2">
          <button
            type="button"
            disabled={!settings}
            onClick={() => {
              saveSettingsMutation.reset();
              setSettingsOpen(true);
            }}
            className="inline-flex items-center gap-1 rounded-md border border-border px-3 py-2 text-sm text-secondary hover:text-foreground disabled:opacity-60"
          >
            <Settings2 className="h-4 w-4" /> Settings
          </button>
          <button
            ref={historyButtonRef}
            type="button"
            onClick={() => setHistoryOpen((value) => !value)}
            className="inline-flex items-center gap-1 rounded-md border border-border px-3 py-2 text-sm text-secondary hover:text-foreground"
          >
            <History className="h-4 w-4" /> Runs
          </button>
          <button
            type="button"
            disabled={!canRun || Boolean(activeRun)}
            onClick={() => openRunSetup()}
            title={
              !canRun
                ? "Needs the library.clean and jobs.run permissions"
                : activeRun
                  ? "A run is already in progress"
                  : undefined
            }
            className="inline-flex items-center gap-2 rounded-md bg-accent px-4 py-2 text-sm font-medium text-white hover:bg-accent-hover disabled:opacity-60"
          >
            {activeRun ? <Loader2 className="h-4 w-4 animate-spin" /> : <Play className="h-4 w-4" />}
            Run checks
          </button>
        </div>
      </header>

      {run ? (
        <RunPanel
          run={run}
          progress={jobQuery.data?.progress}
          subTask={jobQuery.data?.subTask}
          checks={checks}
          onDismiss={() => updateUrl({ run: undefined })}
        />
      ) : null}
      {!run && activeRun ? (
        <button
          type="button"
          onClick={() => updateUrl({ run: activeRun.id })}
          className="rounded-lg border border-border bg-card px-3 py-2 text-left text-sm text-secondary hover:text-foreground"
        >
          <Loader2 className="mr-2 inline h-4 w-4 animate-spin" /> A run is in progress. Show its progress.
        </button>
      ) : null}

      {notice ? (
        <div
          role="status"
          className={`flex items-start justify-between gap-3 rounded-lg border px-3 py-2 text-sm ${
            notice.tone === "error"
              ? "border-red-500/40 bg-red-500/10 text-red-200"
              : notice.tone === "success"
                ? "border-green-500/40 bg-green-500/10 text-green-200"
                : "border-border bg-card text-secondary"
          }`}
        >
          <span>{notice.message}</span>
          <button
            type="button"
            aria-label="Dismiss"
            onClick={() => setNotice(null)}
            className="opacity-70 hover:opacity-100"
          >
            <X className="h-4 w-4" />
          </button>
        </div>
      ) : null}

      <nav className="flex flex-wrap gap-1 border-b border-border" aria-label="Checks">
        <CheckTab
          label="All"
          count={summary?.open}
          unchecked={summary?.checks.some((check) => check.enabled !== false && !check.lastCheckedAt)}
          active={!url.check}
          onClick={() => updateUrl({ check: undefined, code: undefined, page: 1 })}
        />
        {checks.map((check) => {
          const stats = summary?.checks.find((item) => item.checkId === check.id);
          return (
            <CheckTab
              key={check.id}
              label={check.displayName}
              count={stats?.open}
              failed={stats?.fixFailed}
              unchecked={stats != null && stats.enabled !== false && !stats.lastCheckedAt}
              off={!isCheckEnabled(settings, check.id)}
              active={url.check === check.id}
              onClick={() => updateUrl({ check: check.id, code: undefined, page: 1 })}
            />
          );
        })}
      </nav>
      {activeCheck ? <p className="-mt-2 text-xs text-secondary">{activeCheck.description}</p> : null}
      {activeCheck && !isCheckEnabled(settings, activeCheck.id) ? (
        <p className="-mt-2 text-xs text-amber-200">
          This check is turned off. Its issues are kept but hidden everywhere else, and it does not run until you turn
          it on in the settings.
        </p>
      ) : null}
      {!activeCheck && disabledChecks.length > 0 ? (
        <p className="-mt-2 text-xs text-muted">
          Issues of {disabledChecks.map((check) => check.displayName).join(", ")} are hidden because{" "}
          {disabledChecks.length === 1 ? "that check is" : "those checks are"} turned off. Open a check&apos;s tab to
          see them.
        </p>
      ) : null}

      <div className="flex flex-wrap items-center gap-2">
        <div className="inline-flex rounded-md border border-border p-0.5" role="group" aria-label="Status">
          <SubviewMenu
            items={STATUS_FILTERS.map((option) => ({
              label: option.label,
              active: url.status === option.value,
              select: () => updateUrl({ status: option.value, page: 1 }),
            }))}
          />
          {STATUS_FILTERS.map((option) => {
            const count = issuesQuery.data?.counts[option.value];
            return (
              <button
                key={option.value}
                type="button"
                onClick={() => updateUrl({ status: option.value, page: 1 })}
                aria-pressed={url.status === option.value}
                className={`rounded px-2.5 py-1 text-xs ${url.status === option.value ? "bg-accent text-white" : "text-secondary hover:text-foreground"}`}
              >
                {option.label}
                {count != null ? <span className="ml-1 opacity-70">{count.toLocaleString()}</span> : null}
              </button>
            );
          })}
        </div>
        {/* Paths and details name files, so searching them needs file access, as the server enforces. */}
        {canReadFiles ? (
          <label className="relative">
            <Search className="pointer-events-none absolute left-2 top-1/2 h-3.5 w-3.5 -translate-y-1/2 text-muted" />
            <input
              type="search"
              aria-label="Search path or detail"
              value={queryDraft}
              onChange={(event) => setQueryDraft(event.target.value)}
              placeholder="Search path or detail"
              className="rounded-md border border-border bg-background py-1.5 pl-7 pr-2 text-xs text-foreground"
            />
          </label>
        ) : null}
        {codeOptions.length > 0 ? (
          <select
            aria-label="Issue type"
            value={url.code ?? ""}
            onChange={(event) => updateUrl({ code: event.target.value || undefined, page: 1 })}
            className="rounded-md border border-border bg-background px-2 py-1.5 text-xs text-foreground"
          >
            <option value="">All types</option>
            {codeOptions.map(([code, count]) => (
              <option key={code} value={code}>
                {describeCode(code)} ({count.toLocaleString()})
              </option>
            ))}
          </select>
        ) : null}
        <label className="inline-flex items-center gap-1.5 text-xs text-secondary">
          <input
            type="checkbox"
            checked={Boolean(url.fixable)}
            onChange={(event) => updateUrl({ fixable: event.target.checked || undefined, page: 1 })}
            className="h-3.5 w-3.5 accent-accent"
          />
          Only fixable
        </label>
        {url.entityKind && url.entityId ? (
          <button
            type="button"
            title="Show issues for the whole library"
            onClick={() => updateUrl({ entityKind: undefined, entityId: undefined, page: 1 })}
            className="inline-flex items-center gap-1.5 rounded-md border border-accent/40 bg-accent/15 px-2 py-1.5 text-xs text-accent hover:bg-accent/25"
          >
            Only {ENTITY_KIND_LABELS[url.entityKind] ?? url.entityKind} #{url.entityId}
            <span className="inline-flex items-center gap-0.5 border-l border-accent/40 pl-1.5 font-medium">
              <X className="h-3 w-3" />
              Show all
            </span>
          </button>
        ) : null}
        <select
          aria-label="Page size"
          value={pageSize}
          onChange={(event) => {
            setPageSize(Number(event.target.value));
            updateUrl({ page: 1 });
          }}
          className="ml-auto rounded-md border border-border bg-background px-2 py-1.5 text-xs text-foreground"
        >
          {PAGE_SIZES.map((size) => (
            <option key={size} value={size}>
              {size} per page
            </option>
          ))}
        </select>
      </div>

      {selectedIssues.length > 0 ? (
        <div
          className="flex flex-wrap items-center gap-2 rounded-lg border border-accent/40 bg-accent/5 px-3 py-2 text-sm"
          data-testid="bulk-bar"
        >
          {pageCheckbox}
          <span className="text-foreground">{selectedIssues.length.toLocaleString()} selected</span>
          {bulkFixes.length === 0 ? (
            <span className="text-xs text-muted">The selected issues share no fix.</span>
          ) : null}
          {bulkFixes.map((fixId) => {
            const fix = fixes.get(fixId);
            return (
              <button
                key={fixId}
                type="button"
                disabled={!canApply(fixId) || applyMutation.isPending}
                onClick={() =>
                  requestFix(
                    fixId,
                    selectedIssues.map((issue) => issue.id),
                  )
                }
                className={`rounded-md border px-2 py-1 text-xs disabled:opacity-50 ${fix?.destructive ? "border-red-500/40 text-red-300 hover:bg-red-500/10" : "border-border text-secondary hover:text-foreground"}`}
              >
                {fix?.displayName ?? fixId}
              </button>
            );
          })}
          {issuesQuery.data && issuesQuery.data.totalCount > issues.length && bulkFixes.length > 0 ? (
            <span className="text-xs text-muted">
              Or apply to all {issuesQuery.data.totalCount.toLocaleString()} matching:{" "}
              {bulkFixes.map((fixId) => (
                <button
                  key={fixId}
                  type="button"
                  disabled={!canApply(fixId)}
                  onClick={() => requestFix(fixId, [], true)}
                  className="ml-1 underline hover:text-foreground disabled:opacity-50"
                >
                  {fixes.get(fixId)?.displayName ?? fixId}
                </button>
              ))}
            </span>
          ) : null}
          <button type="button" onClick={selectNone} className="ml-auto text-xs text-secondary hover:text-foreground">
            Clear
          </button>
        </div>
      ) : issues.length > 0 ? (
        <div className="flex items-center gap-2 px-3 py-2 text-sm text-secondary">{pageCheckbox}</div>
      ) : null}

      {totalPages > 1 ? (
        <nav aria-label="Issue pages" className="flex flex-wrap items-center justify-center gap-1">
          <PaginationControls page={url.page} totalPages={totalPages} goTo={(page) => updateUrl({ page })} />
        </nav>
      ) : null}

      {awaitingIssues ? (
        <p className="flex items-center gap-2 text-sm text-muted">
          <Loader2 className="h-4 w-4 animate-spin" /> Loading issues…
        </p>
      ) : issuesQuery.isError ? (
        <p className="text-sm text-red-300">
          {issuesQuery.error instanceof Error ? issuesQuery.error.message : "Issues could not be loaded."}
        </p>
      ) : issues.length === 0 ? (
        <EmptyIssues
          status={url.status}
          coverage={coverage}
          checkNames={checkNames}
          filtered={Boolean(url.q || url.code || url.fixable || url.entityKind || url.entityId != null)}
          checkOff={Boolean(activeCheck && !isCheckEnabled(settings, activeCheck.id))}
          canRun={canRun}
          running={Boolean(activeRun)}
          // Unreadable media counts as checked only after a full probe, so that is what running it from here offers.
          onRun={() =>
            openRunSetup(
              coverage?.unchecked.some((check) => check.checkId === UNREADABLE_MEDIA_CHECK) ? "full" : undefined,
            )
          }
        />
      ) : (
        <ul className="space-y-2">
          {issues.map((issue) => (
            <FileHealthIssueRow
              key={issue.id}
              issue={issue}
              fixes={fixes}
              selected={selected.has(issue.id)}
              onToggle={(shiftKey) => toggle(issue.id, { range: shiftKey })}
              canApply={canApply}
              onFix={(fixId, target) => requestFix(fixId, [target.id])}
              onRestore={(target) => restoreMutation.mutate(target.id)}
              canRestore={hasPermission("library.clean")}
              onDiagnose={canReadFiles && issue.checkId === UNREADABLE_MEDIA_CHECK ? setDiagnosing : undefined}
            />
          ))}
        </ul>
      )}
      {issues.length > 0 && url.status === "ignored" ? (
        <p className="text-xs text-muted">
          <RotateCcw className="mr-1 inline h-3 w-3" /> Ignored issues are never reopened by a run. Restore one to
          review it again.
        </p>
      ) : null}
      {totalPages > 1 ? (
        <nav aria-label="Issue pages (bottom)" className="flex flex-wrap items-center justify-center gap-1 py-2">
          <PaginationControls
            page={url.page}
            totalPages={totalPages}
            goTo={(page) => {
              updateUrl({ page });
              window.scrollTo({ top: 0, behavior: "smooth" });
            }}
          />
        </nav>
      ) : null}

      {setupOpen ? (
        <FileHealthRunSetup
          open
          checks={checks}
          settings={settings}
          isPending={startMutation.isPending}
          error={startMutation.error instanceof Error ? startMutation.error.message : null}
          initialProbeMode={setupProbeMode}
          probeCoverage={summary?.checks.find((check) => check.checkId === UNREADABLE_MEDIA_CHECK)?.coverage}
          onStart={(request) => startMutation.mutate(request)}
          onClose={() => setSetupOpen(false)}
        />
      ) : null}
      {diagnosing ? <FileHealthDiagnoseDialog issue={diagnosing} onClose={() => setDiagnosing(null)} /> : null}
      {settingsOpen && settings ? (
        <FileHealthSettingsDialog
          checks={checks}
          settings={settings}
          canEdit={hasPermission("system.settings.write")}
          isPending={saveSettingsMutation.isPending}
          error={saveSettingsMutation.error instanceof Error ? saveSettingsMutation.error.message : null}
          onSave={(update) => saveSettingsMutation.mutate(update)}
          onClose={() => setSettingsOpen(false)}
        />
      ) : null}
      <FileHealthFixDialog
        target={fixTarget}
        isPending={applyMutation.isPending}
        error={applyMutation.error instanceof Error ? applyMutation.error.message : null}
        onConfirm={(input) => {
          if (!fixTarget) return;
          applyMutation.mutate(
            fixTarget.filter
              ? { fixId: fixTarget.fix.id, filter: fixTarget.filter, input }
              : { fixId: fixTarget.fix.id, issueIds: fixTarget.issueIds, input },
          );
        }}
        onClose={() => setFixTarget(null)}
      />
      <AnchoredPopover open={historyOpen} anchorRef={historyButtonRef} onClose={() => setHistoryOpen(false)}>
        <RunHistory
          activeId={url.run}
          onSelect={(runId) => {
            updateUrl({ run: runId });
            setHistoryOpen(false);
          }}
          onDelete={(runId) => deleteRunMutation.mutate(runId)}
          canDelete={hasPermission("library.clean")}
        />
      </AnchoredPopover>
    </div>
  );
}

/**
 * An empty open list only means "healthy" once the checks in view have looked; issues that scans record do not
 * count as looking. A check without a finished run over the whole library is named so it can be run.
 */
function EmptyIssues({
  status,
  coverage,
  checkNames,
  filtered,
  checkOff,
  canRun,
  running,
  onRun,
}: {
  status: FileHealthIssueStatus;
  /** Null while the summary loads or when it could not be read. */
  coverage: CheckCoverage | null;
  checkNames: (items: { checkId: string }[]) => string;
  /** A search, type, fixable or entity filter narrows the list, so "no issues" is about the filter. */
  filtered: boolean;
  checkOff: boolean;
  canRun: boolean;
  running: boolean;
  onRun: () => void;
}) {
  const frame = "rounded-lg border border-dashed border-border px-4 py-8 text-center text-sm text-secondary";
  if (status !== "open") return <div className={frame}>No {status} issues match.</div>;
  if (checkOff) return <div className={frame}>No open issues match. This check is turned off, so it does not run.</div>;
  // Without the summary nothing is known about coverage, so neither "clean" nor "not checked" may be claimed.
  if (!coverage || coverage.checked.length + coverage.unchecked.length === 0)
    return <div className={frame}>No open issues match.</div>;

  if (coverage.unchecked.length === 0) {
    return (
      <div className={frame}>
        <CheckCircle2 className="mx-auto mb-2 h-6 w-6 text-green-400" />
        <p>No open issues match.</p>
        <p className="mt-1 text-xs text-muted">
          Checked {formatWhen(coverage.checkedSince)}. Run the checks to look for new ones.
        </p>
      </div>
    );
  }

  const unchecked = checkNames(coverage.unchecked);
  const verb = coverage.unchecked.length > 1 ? "have" : "has";
  const unprobed = coverage.unchecked.find((check) => check.checkId === UNREADABLE_MEDIA_CHECK);
  const needsFullProbe = unprobed !== undefined;
  const probeProgress = describeProbeProgress(unprobed?.coverage);
  const neverChecked = coverage.checked.length === 0;
  return (
    <div className={frame}>
      <CircleDashed className="mx-auto mb-2 h-6 w-6 text-muted" />
      {filtered ? (
        <p>No open issues match.</p>
      ) : neverChecked ? (
        <p className="font-medium text-foreground">No full check on record</p>
      ) : (
        <p>
          No open issues from {checkNames(coverage.checked)}, checked {formatWhen(coverage.checkedSince)}.
        </p>
      )}
      <p className="mt-1">
        {unchecked} {verb} no finished run over the whole library on record
        {neverChecked && !filtered ? ", so problems may not be listed here yet." : "."}
      </p>
      {needsFullProbe ? (
        <p className="mt-1 text-xs text-muted">
          Unreadable media counts as checked after a run that probes every media file.
          {probeProgress ? ` ${probeProgress}` : null}
        </p>
      ) : null}
      {canRun ? (
        <button
          type="button"
          onClick={onRun}
          disabled={running}
          title={running ? "A run is already in progress" : undefined}
          className="mt-3 inline-flex items-center gap-2 rounded-md bg-accent px-3 py-1.5 text-sm font-medium text-white hover:bg-accent-hover disabled:opacity-60"
        >
          {running ? <Loader2 className="h-4 w-4 animate-spin" /> : <Play className="h-4 w-4" />} Run checks now
        </button>
      ) : null}
    </div>
  );
}

function CheckTab({
  label,
  count,
  failed,
  unchecked,
  off,
  active,
  onClick,
}: {
  label: string;
  count?: number;
  failed?: number;
  /** The check, or one of the checks in the tab, has not finished a run over the whole library. */
  unchecked?: boolean;
  off?: boolean;
  active: boolean;
  onClick: () => void;
}) {
  return (
    <button
      type="button"
      onClick={onClick}
      aria-current={active ? "page" : undefined}
      className={`-mb-px inline-flex items-center gap-1.5 border-b-2 px-3 py-2 text-sm ${active ? "border-accent text-foreground" : "border-transparent text-secondary hover:text-foreground"}`}
    >
      <span className={off ? "opacity-60" : undefined}>{label}</span>
      {off ? (
        <span className="rounded-full bg-black/20 px-1.5 text-[11px] uppercase tracking-wide text-muted">Off</span>
      ) : null}
      {count === 0 && unchecked ? (
        // Zero from a check that never looked is not a clean result; issues recorded by scans still show as a count.
        <span className="rounded-full bg-black/20 px-1.5 text-[11px] text-muted" title="No full check on record">
          <span aria-hidden="true">–</span>
          <span className="sr-only">no full check on record</span>
        </span>
      ) : count != null ? (
        <span
          className={`rounded-full px-1.5 text-[11px] ${count > 0 ? "bg-accent/15 text-accent" : "bg-black/20 text-muted"}`}
        >
          {count.toLocaleString()}
        </span>
      ) : null}
      {failed ? (
        <span className="inline-flex items-center gap-0.5 text-[11px] text-red-300" title={`${failed} fixes failed`}>
          <AlertTriangle className="h-3 w-3" /> {failed}
        </span>
      ) : null}
    </button>
  );
}

function RunPanel({
  run,
  progress,
  subTask,
  checks,
  onDismiss,
}: {
  run: FileHealthRunInfo;
  progress?: number;
  subTask?: string;
  checks: { id: string; displayName: string }[];
  onDismiss: () => void;
}) {
  const running = RUNNING_STATUSES.has(run.status);
  return (
    <section className="rounded-lg border border-border bg-card p-3" aria-label="Run progress">
      <div className="flex items-center justify-between gap-3">
        <div className="flex items-center gap-2 text-sm text-foreground">
          {running ? (
            <Loader2 className="h-4 w-4 animate-spin text-accent" />
          ) : run.status === "completed" ? (
            <CheckCircle2 className="h-4 w-4 text-green-400" />
          ) : (
            <AlertTriangle className="h-4 w-4 text-red-300" />
          )}
          {running ? `Checking… ${progress != null ? `${Math.round(progress * 100)}%` : ""}` : `Run ${run.status}`}
          {run.error ? <span className="text-xs text-red-300">{run.error}</span> : null}
        </div>
        <button type="button" onClick={onDismiss} aria-label="Hide run" className="text-muted hover:text-foreground">
          <X className="h-4 w-4" />
        </button>
      </div>
      {running && subTask ? <p className="mt-1 truncate text-xs text-secondary">{subTask}</p> : null}
      {running ? (
        <div className="mt-2 h-1.5 overflow-hidden rounded bg-black/30">
          <div className="h-full bg-accent transition-all" style={{ width: `${Math.round((progress ?? 0) * 100)}%` }} />
        </div>
      ) : null}
      <ul className="mt-2 grid gap-1 text-xs sm:grid-cols-2">
        {run.checks.map((check) => (
          <li key={check.checkId} className="flex items-center justify-between rounded bg-black/10 px-2 py-1">
            <span className="text-foreground">
              {checks.find((item) => item.id === check.checkId)?.displayName ?? check.checkId}
            </span>
            <span className="text-muted">
              {check.status === "completed"
                ? `${check.newCount} new · ${check.stillPresentCount} still present · ${check.resolvedCount} resolved`
                : check.status === "failed"
                  ? `failed${check.error ? `: ${check.error}` : ""}`
                  : check.status}
            </span>
          </li>
        ))}
      </ul>
      {run.includePaths.length > 0 ? (
        <p className="mt-2 text-[11px] text-muted">Limited to {run.includePaths.join(", ")}</p>
      ) : null}
    </section>
  );
}

function RunHistory({
  activeId,
  onSelect,
  onDelete,
  canDelete,
}: {
  activeId?: string;
  onSelect: (runId: string) => void;
  onDelete: (runId: string) => void;
  canDelete: boolean;
}) {
  const runsQuery = useQuery({ queryKey: ["file-health", "runs"], queryFn: () => fileHealth.listRuns(10) });
  const runs = runsQuery.data ?? [];
  return (
    <div className="w-80 p-2 text-sm">
      <p className="px-1 pb-1 text-xs font-semibold uppercase tracking-wide text-muted">Recent runs</p>
      {runs.length === 0 ? <p className="px-1 py-2 text-xs text-secondary">No runs yet.</p> : null}
      <ul className="max-h-72 space-y-1 overflow-y-auto">
        {runs.map((run) => (
          <li
            key={run.id}
            className={`flex items-center gap-2 rounded px-2 py-1 ${run.id === activeId ? "bg-accent/10" : "hover:bg-black/10"}`}
          >
            <button type="button" onClick={() => onSelect(run.id)} className="min-w-0 flex-1 text-left">
              <span className="block truncate text-foreground">{formatWhen(run.createdAt)}</span>
              <span className="block text-[11px] text-muted">
                {run.status} · {run.checkIds.length} {run.checkIds.length === 1 ? "check" : "checks"}
                {run.status === "completed"
                  ? ` · ${run.checks.reduce((sum, check) => sum + check.newCount, 0)} new`
                  : ""}
              </span>
            </button>
            {canDelete ? (
              <button
                type="button"
                aria-label="Delete run"
                onClick={() => onDelete(run.id)}
                className="text-muted hover:text-red-300"
              >
                <Trash2 className="h-3.5 w-3.5" />
              </button>
            ) : null}
          </li>
        ))}
      </ul>
      <p className="mt-2 px-1 text-[11px] text-muted">
        <ChevronDown className="mr-1 inline h-3 w-3" /> Runs are kept for 30 days; issues are kept until resolved.
      </p>
    </div>
  );
}

export function openFileHealthForEntity(entityKind: string, entityId: number) {
  navigateToUrl(`/file-health?entityKind=${encodeURIComponent(entityKind)}&entityId=${entityId}`, {
    state: { page: "file-health" },
  });
}
