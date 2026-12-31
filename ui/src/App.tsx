import { ConfirmationProvider } from "./components/ConfirmationProvider";
import { useState, useEffect, useCallback, useMemo, useRef, lazy, Suspense } from "react";
import { type QueryClient, useMutation, useQuery, useQueryClient } from "@tanstack/react-query";
import { AlertTriangle, CheckCircle2, Database, Loader2 } from "lucide-react";
import { MainContent } from "./components/MainContent";
import { Navbar } from "./components/Navbar";
import { TUTORIAL_STORYBOARD_EVENT, openTutorialStoryboard } from "./components/tutorialStoryboardEvents";
import type { TutorialOpenRequest } from "./components/ManualContext";
import { ErrorBoundary } from "./components/ErrorBoundary";
import { RouteRegistryProvider, useRouteRegistry } from "./router/RouteRegistry";
import { AppConfigProvider, useAppConfig } from "./state/AppConfigContext";
import { ExtensionLoaderProvider, useExtensions } from "./extensions/ExtensionLoader";
import { ExtensionLoadNotice } from "./extensions/ExtensionLoadStatus";
import { InstallAppPrompt } from "./components/InstallAppPrompt";
import { UpdateAvailableBanner } from "./components/UpdateAvailableBanner";
import { canAccessExtensionContribution } from "./extensions/extension-permissions";
import { AudioQueueProvider } from "./state/AudioQueueContext";
import { TextQueueProvider } from "./state/TextQueueContext";
import { VideoQueueProvider } from "./state/VideoQueueContext";
import { SetupWizardPage } from "./pages/SetupWizardPage";
import { LoginPage } from "./pages/LoginPage";
import { AuthBootstrapPage } from "./pages/AuthBootstrapPage";
import { RedeemInvitePage } from "./pages/RedeemInvitePage";
import { AuthProvider, useAuth } from "./auth/AuthContext";
import type { AuthUser } from "./auth/authStore";
import { claimServerPageRedirect, getPostLoginRedirectUrl, isServerPage } from "./auth/postLoginRedirect";
import { auth, database, jobs } from "./api/client";
import { useExtensionNames } from "./components/useExtensionNames";
import { dashboardPrincipalKey, prefetchDashboardPage } from "./pages/dashboardPageQuery";
import { useResetBookmarkStatesOnUserChange } from "./state/bookmarkStates";
import { useKeySequence } from "./hooks/useKeySequence";
import { KeyboardShortcutProvider, useKeyboardShortcuts } from "./keyboard/KeyboardShortcutProvider";
import { KeyboardShortcutsDialog } from "./components/KeyboardShortcutsDialog";
import {
  LOCATION_CHANGE_EVENT,
  Route,
  buildCurrentUrl,
  buildRoutePath,
  buildRouteUrl,
  navigateToUrl,
  resolveContextualDetailRoute,
  parseCurrentRoute,
  parseLegacyHashRoute,
  readStoredRoute,
  resolveCurrentRoute,
  routeFromHistoryState,
  syncRouteHistory,
} from "./router/location";
import { DetailListStateCacheProvider } from "./hooks/useDetailListUrlState";
import { AppFloatingUI } from "./components/AppFloatingUI";
import { ServerAvailabilityBanner } from "./components/ServerAvailabilityBanner";
import { MutationFailureNotice } from "./components/MutationFailureNotice";
import { ActionStatusNotices } from "./components/ActionStatusNotices";
import { StartupGate } from "./components/StartupGate";
import { getApiValidationFailureDetail } from "./utils/requestFailure";
import { ExtensionKeyboardActions } from "./extensions/ExtensionKeyboardActions";
import { DocumentTitleScope } from "./hooks/useDocumentTitle";
import { ThemeGate } from "./components/ThemeGate";
import { DashboardSkeleton } from "./components/DashboardSkeleton";

// The storyboard loads the first time it opens instead of with every page.
const TutorialStoryboardDialog = lazy(() =>
  import("./components/TutorialStoryboardDialog").then((module) => ({ default: module.TutorialStoryboardDialog })),
);

const MIGRATION_PHASE_LABELS: Record<"prepare" | "backup" | "migrate", string> = {
  prepare: "Preparing the database update…",
  backup: "Backing up the database…",
  migrate: "Applying database migrations…",
};

function normalizeRoute(route: Route): Route {
  if (route.page === "logs") {
    return { page: "settings" };
  }

  return route;
}

/** The route the app shows for the current location, resolved the way the app's own route state is. */
function resolveAppRoute(): Route {
  if (window.location.pathname === "/logs") return { page: "settings" };
  return normalizeRoute(parseLegacyHashRoute(window.location.hash) ?? resolveCurrentRoute());
}

/** Which dashboard HomePage shows for a route; null when the route does not render HomePage. */
function homePageDashboard(route: Route): { dashboardId?: number } | null {
  if (route.page === "home" || route.page === "manual") return {};
  if (route.page === "dashboard" && route.id !== undefined) return { dashboardId: route.id };
  return null;
}

// Every page AppRoutes renders itself, so a route can be told apart from an extension's before the
// manifest arrives. Keep in step with the "Built-in pages" block at the end of AppRoutes.
const BUILT_IN_PAGES = new Set<string>([
  "home",
  "dashboard",
  "manual",
  "releases",
  "videos",
  "video",
  "audios",
  "audio",
  "texts",
  "text",
  "video-span",
  "segments",
  "segment",
  "faces",
  "face",
  "performers",
  "performer",
  "studios",
  "studio",
  "tags",
  "tag",
  "galleries",
  "gallery",
  "groups",
  "group",
  "compilation",
  "segments-play",
  "images",
  "image",
  "settings",
  "stats",
  "duplicates",
  "videoparser",
]);

const BUILTIN_ROUTE_PERMISSIONS: Partial<Record<Route["page"], string>> = {
  videos: "videos.read",
  video: "videos.read",
  audios: "audios.read",
  audio: "audios.read",
  texts: "texts.read",
  text: "texts.read",
  "video-span": "segments.read",
  segments: "segments.read",
  segment: "segments.read",
  face: "faces.read",
  performers: "performers.read",
  performer: "performers.read",
  studios: "studios.read",
  studio: "studios.read",
  tags: "tags.read",
  tag: "tags.read",
  galleries: "galleries.read",
  gallery: "galleries.read",
  groups: "groups.read",
  group: "groups.read",
  compilation: "groups.read",
  "segments-play": "segments.read",
  images: "images.read",
  image: "images.read",
  faces: "faces.read",
  videoparser: "videos.read",
  duplicates: "videos.read",
  "file-health": "system.read",
  stats: "system.read",
};

// Lazy-loaded page components for code splitting
const ReleasePage = lazy(() => import("./pages/ReleasePage"));
const VideosPage = lazy(() => import("./pages/VideosPage").then((m) => ({ default: m.VideosPage })));
const AudiosPage = lazy(() => import("./pages/AudiosPage").then((m) => ({ default: m.AudiosPage })));
const TextsPage = lazy(() => import("./pages/TextsPage").then((m) => ({ default: m.TextsPage })));
const SegmentsPage = lazy(() => import("./pages/SegmentsPage").then((m) => ({ default: m.SegmentsPage })));
const PerformersPage = lazy(() => import("./pages/PerformersPage").then((m) => ({ default: m.PerformersPage })));
const StudiosPage = lazy(() => import("./pages/StudiosPage").then((m) => ({ default: m.StudiosPage })));
const TagsPage = lazy(() => import("./pages/TagsPage").then((m) => ({ default: m.TagsPage })));
const GalleriesPage = lazy(() => import("./pages/GalleriesPage").then((m) => ({ default: m.GalleriesPage })));
const GroupsPage = lazy(() => import("./pages/GroupsPage").then((m) => ({ default: m.GroupsPage })));
const ImagesPage = lazy(() => import("./pages/ImagesPage").then((m) => ({ default: m.ImagesPage })));
const SettingsPage = lazy(() => import("./pages/SettingsPage").then((m) => ({ default: m.SettingsPage })));
const StatsPage = lazy(() => import("./pages/StatsPage").then((m) => ({ default: m.StatsPage })));
const VideoDetailPage = lazy(() => import("./pages/VideoDetailPage").then((m) => ({ default: m.VideoDetailPage })));
const AudioDetailPage = lazy(() => import("./pages/AudioDetailPage").then((m) => ({ default: m.AudioDetailPage })));
const TextDetailPage = lazy(() => import("./pages/TextDetailPage").then((m) => ({ default: m.TextDetailPage })));
const SegmentDetailPage = lazy(() =>
  import("./pages/SegmentDetailPage").then((m) => ({ default: m.SegmentDetailPage })),
);
const ResolvedSpanPlayPage = lazy(() =>
  import("./pages/ResolvedSpanPlayPage").then((m) => ({ default: m.ResolvedSpanPlayPage })),
);
const PerformerDetailPage = lazy(() =>
  import("./pages/PerformerDetailPage").then((m) => ({ default: m.PerformerDetailPage })),
);
const StudioDetailPage = lazy(() => import("./pages/StudioDetailPage").then((m) => ({ default: m.StudioDetailPage })));
const TagDetailPage = lazy(() => import("./pages/TagDetailPage").then((m) => ({ default: m.TagDetailPage })));
const GalleryDetailPage = lazy(() =>
  import("./pages/GalleryDetailPage").then((m) => ({ default: m.GalleryDetailPage })),
);
const GroupDetailPage = lazy(() => import("./pages/GroupDetailPage").then((m) => ({ default: m.GroupDetailPage })));
const CompilationPlayerPage = lazy(() =>
  import("./pages/CompilationPlayerPage").then((m) => ({ default: m.CompilationPlayerPage })),
);
const SegmentsPlayPage = lazy(() => import("./pages/SegmentsPlayPage").then((m) => ({ default: m.SegmentsPlayPage })));
const ImageDetailPage = lazy(() => import("./pages/ImageDetailPage").then((m) => ({ default: m.ImageDetailPage })));
const FacesPage = lazy(() => import("./pages/FacesPage").then((m) => ({ default: m.FacesPage })));
const FaceDetailRoute = lazy(() => import("./pages/FaceDetailPage").then((m) => ({ default: m.FaceDetailRoute })));
const FileHealthPage = lazy(() => import("./pages/FileHealthPage").then((m) => ({ default: m.FileHealthPage })));
const DuplicateFinderPage = lazy(() =>
  import("./pages/DuplicateFinderPage").then((m) => ({ default: m.DuplicateFinderPage })),
);

const VideoFilenameParserPage = lazy(() =>
  import("./pages/VideoFilenameParserPage").then((m) => ({ default: m.VideoFilenameParserPage })),
);
const HomePage = lazy(() => import("./pages/HomePage").then((m) => ({ default: m.HomePage })));

export default function App() {
  // Resolve the canonical route up front; the mount effect below only rewrites the URL to match it.
  const [route, setRoute] = useState<Route>(resolveAppRoute);

  useEffect(() => {
    if (window.location.pathname === "/logs") {
      const settingsLogsRoute: Route = { page: "settings" };
      navigateToUrl("/settings/system-info/logs", { replace: true, state: settingsLogsRoute });
      syncRouteHistory("push");
      return;
    }

    const legacyRoute = parseLegacyHashRoute(window.location.hash);
    if (legacyRoute) {
      const normalizedLegacyRoute = normalizeRoute(legacyRoute);
      navigateToUrl(buildCurrentUrl(buildRoutePath(normalizedLegacyRoute), window.location.search), {
        replace: true,
        state: normalizedLegacyRoute,
      });
    } else {
      const currentRoute = resolveCurrentRoute();
      const normalizedCurrentRoute = normalizeRoute(currentRoute);
      if (normalizedCurrentRoute.page !== currentRoute.page || normalizedCurrentRoute.id !== currentRoute.id) {
        navigateToUrl(buildCurrentUrl(buildRoutePath(normalizedCurrentRoute), window.location.search), {
          replace: true,
          state: normalizedCurrentRoute,
        });
      }
    }
    // Redirect /home to / (canonical home URL)
    if (window.location.pathname === "/home") {
      navigateToUrl(buildCurrentUrl("/", window.location.search), { replace: true });
    }

    syncRouteHistory("push");
  }, []);

  useEffect(() => {
    const handleLocationChange = (event: Event) => {
      const replacesCurrentEntry = event instanceof CustomEvent && event.detail?.replace === true;
      syncRouteHistory(event.type === "popstate" ? "history" : replacesCurrentEntry ? "replace" : "push");
      const currentUrl = buildCurrentUrl(window.location.pathname, window.location.search);
      // Recover route from history.state first, then from session-scoped route history.
      // This keeps derived-query provenance available even if a navigation path only preserved the URL.
      const rawState = event instanceof PopStateEvent ? event.state : window.history.state;
      const stateRoute = routeFromHistoryState(rawState);
      setRoute(normalizeRoute(stateRoute ?? readStoredRoute(currentUrl) ?? parseCurrentRoute()));
    };
    window.addEventListener("popstate", handleLocationChange);
    window.addEventListener(LOCATION_CHANGE_EVENT, handleLocationChange);
    return () => {
      window.removeEventListener("popstate", handleLocationChange);
      window.removeEventListener(LOCATION_CHANGE_EVENT, handleLocationChange);
    };
  }, []);

  const navigate = useCallback((r: Route) => {
    const nextRoute = resolveContextualDetailRoute(r);
    const currentUrl = buildCurrentUrl(window.location.pathname, window.location.search);
    const nextUrl = buildRouteUrl(nextRoute);
    if (currentUrl === nextUrl) {
      window.dispatchEvent(new CustomEvent("cove-page-reset", { detail: r.page }));
    } else {
      // Store the full route (including non-URL-serializable fields) in history.state
      // so the location change handler can recover it without URL round-tripping.
      navigateToUrl(nextUrl, {
        state: nextRoute,
        onNavigated: () => {
          setRoute(nextRoute);
          // Browser history traversal restores its own scroll position.
          window.scrollTo(0, 0);
        },
      });
    }
  }, []);

  return (
    <RouteRegistryProvider>
      <AppConfigProvider>
        <ServerAvailabilityBanner />
        <MutationFailureNotice />
        <ActionStatusNotices />
        <StartupGate>
          <AuthGate>
            <ExtensionLoaderProvider>
              <ExtensionLoadNotice />
              <InstallAppPrompt />
              <UpdateAvailableBanner />
              <ThemeGate>
                <KeyboardShortcutProvider>
                  <VideoQueueProvider>
                    <AudioQueueProvider>
                      <TextQueueProvider>
                        <AppFloatingUI />
                        <AppKeyboardShortcuts navigate={navigate} />
                        <ExtensionKeyboardActions route={route} />
                        <ConfirmationProvider>
                          <AppShell route={route} navigate={navigate} />
                        </ConfirmationProvider>
                      </TextQueueProvider>
                    </AudioQueueProvider>
                  </VideoQueueProvider>
                </KeyboardShortcutProvider>
              </ThemeGate>
            </ExtensionLoaderProvider>
          </AuthGate>
        </StartupGate>
      </AppConfigProvider>
    </RouteRegistryProvider>
  );
}

function AppKeyboardShortcuts({ navigate }: { navigate: (route: Route) => void }) {
  const { setShortcutDialogOpen } = useKeyboardShortcuts();

  const globalBindings = useMemo(
    () => [
      { id: "global.shortcuts", keys: "?", surface: "global" as const, action: () => setShortcutDialogOpen(true) },
      { id: "global.help", keys: "", surface: "global" as const, action: () => openTutorialStoryboard() },
      { id: "global.home", keys: "g h", surface: "global" as const, action: () => navigate({ page: "home" }) },
      { id: "global.videos", keys: "g s", surface: "global" as const, action: () => navigate({ page: "videos" }) },
      { id: "global.audios", keys: "g a", surface: "global" as const, action: () => navigate({ page: "audios" }) },
      { id: "global.texts", keys: "g x", surface: "global" as const, action: () => navigate({ page: "texts" }) },
      { id: "global.segments", keys: "g m", surface: "global" as const, action: () => navigate({ page: "segments" }) },
      { id: "global.faces", keys: "g f", surface: "global" as const, action: () => navigate({ page: "faces" }) },
      { id: "global.images", keys: "g i", surface: "global" as const, action: () => navigate({ page: "images" }) },
      { id: "global.groups", keys: "g v", surface: "global" as const, action: () => navigate({ page: "groups" }) },
      {
        id: "global.galleries",
        keys: "g l",
        surface: "global" as const,
        action: () => navigate({ page: "galleries" }),
      },
      {
        id: "global.performers",
        keys: "g p",
        surface: "global" as const,
        action: () => navigate({ page: "performers" }),
      },
      { id: "global.studios", keys: "g u", surface: "global" as const, action: () => navigate({ page: "studios" }) },
      { id: "global.tags", keys: "g t", surface: "global" as const, action: () => navigate({ page: "tags" }) },
      { id: "global.settings", keys: "g z", surface: "global" as const, action: () => navigate({ page: "settings" }) },
      { id: "global.stats", keys: "g d", surface: "global" as const, action: () => navigate({ page: "stats" }) },
    ],
    [navigate, setShortcutDialogOpen],
  );

  useKeySequence(globalBindings);
  return null;
}

/**
 * Wraps the app with AuthProvider once we know whether auth is enabled (from /api/system/status),
 * and renders the LoginPage when auth is required but the user is not yet signed in.
 */
function AuthGate({ children }: { children: React.ReactNode }) {
  const { status } = useAppConfig();
  const authEnabled = !!status?.authEnabled;

  return (
    <AuthProvider authEnabled={authEnabled}>
      <AuthGateInner>{children}</AuthGateInner>
    </AuthProvider>
  );
}

/**
 * Starts what the first screen of a session needs while the extension runtime and the page's code are
 * still loading: the navbar's job queries and, when the destination is a dashboard, its page and data.
 * Each uses the exact query key its consumer reads, so the consumer joins the request instead of
 * repeating it.
 */
function prefetchFirstScreen(queryClient: QueryClient, principalKey: string, route: Route) {
  void queryClient.prefetchQuery({ queryKey: ["jobs"], queryFn: jobs.list });
  void queryClient.prefetchQuery({ queryKey: ["jobs-history"], queryFn: jobs.history });
  const dashboard = homePageDashboard(route);
  if (dashboard) prefetchDashboardPage(queryClient, principalKey, dashboard.dashboardId);
}

/**
 * Prefetches the first screen once per sign-in -- wherever the form was shown, or on a load that finds
 * a session. Signing out re-arms it, so the next principal gets its own.
 */
export function useFirstScreenPrefetch(user: Pick<AuthUser, "id" | "kind"> | null, loading: boolean) {
  const queryClient = useQueryClient();
  const prefetchedForRef = useRef<string | null>(null);
  useEffect(() => {
    if (loading) return;
    if (!user) {
      prefetchedForRef.current = null;
      return;
    }
    const principalKey = dashboardPrincipalKey(user);
    if (prefetchedForRef.current === principalKey) return;
    prefetchedForRef.current = principalKey;
    prefetchFirstScreen(queryClient, principalKey, resolveAppRoute());
  }, [loading, queryClient, user]);
}

function sessionStorageOrUndefined(): Storage | undefined {
  try {
    return window.sessionStorage;
  } catch {
    return undefined;
  }
}

function AuthGateInner({ children }: { children: React.ReactNode }) {
  const { authEnabled, user, loading } = useAuth();
  const { data: bootstrapStatus } = useQuery({
    queryKey: ["auth", "bootstrap-status"],
    queryFn: auth.bootstrapStatus,
    enabled: authEnabled && !user,
  });

  useEffect(() => {
    if (loading || !authEnabled || !user || window.location.pathname !== "/login") {
      return;
    }

    const target = getPostLoginRedirectUrl(window.location.search, window.location.origin);
    if (isServerPage(target)) {
      // A full page load from this page also makes the browser send the access cookie, which it withholds
      // from a link followed from another site.
      if (claimServerPageRedirect(target, Date.now(), sessionStorageOrUndefined())) {
        window.location.replace(target);
        return;
      }
      navigateToUrl("/", { replace: true });
      return;
    }
    navigateToUrl(target, { replace: true });
  }, [authEnabled, loading, user]);

  // After the redirect above, so the destination it reads is the one shown.
  useFirstScreenPrefetch(user, loading);
  useResetBookmarkStatesOnUserChange(user?.id);

  if (window.location.pathname === "/auth/bootstrap") {
    return <AuthBootstrapPage />;
  }
  if (window.location.pathname === "/auth/redeem-invite") {
    return <RedeemInvitePage />;
  }
  if (authEnabled && loading) {
    return (
      <div className="min-h-screen bg-background flex items-center justify-center">
        <div className="animate-spin rounded-full h-8 w-8 border-b-2 border-accent" />
      </div>
    );
  }
  // The owner may have no password while other accounts exist (Cove was used without authentication
  // and users were added), so the sign-in page stays reachable at its own address.
  if (authEnabled && !user && bootstrapStatus?.ownerExists === false && window.location.pathname !== "/login") {
    // Token-first setup: when an unconsumed setup token exists the owner must be created by redeeming
    // it (RedeemInvitePage auto-selects setup mode), not via the password-only bootstrap page. This
    // also covers odd URLs like a double-slashed "//auth/redeem-invite" that miss the exact-path
    // checks above and fall through here. The server enforces the same rule (SETUP_TOKEN_REQUIRED).
    return bootstrapStatus.hasSetupToken ? <RedeemInvitePage /> : <AuthBootstrapPage />;
  }
  if (authEnabled && !user) {
    return <LoginPage />;
  }
  return <>{children}</>;
}

function AppShell({ route, navigate }: { route: Route; navigate: (r: Route) => void }) {
  const { config, configLoading, status, statusLoading } = useAppConfig();
  const { manifest } = useExtensions();
  const { shortcutDialogOpen, setShortcutDialogOpen } = useKeyboardShortcuts();
  const queryClient = useQueryClient();
  const migrateMutation = useMutation({
    meta: { suppressGlobalError: true },
    mutationFn: database.migrate,
    onSuccess: () => {
      queryClient.invalidateQueries({ queryKey: ["system-status"] });
    },
  });
  const [setupDismissed, setSetupDismissed] = useState(() => sessionStorage.getItem("cove-setup-dismissed") === "true");
  const [setupFlowActive, setSetupFlowActive] = useState(false);
  const [tutorialOpen, setTutorialOpen] = useState(false);
  // Mounted from the first opening on, so it keeps its state across closing and reopening.
  const [tutorialLoaded, setTutorialLoaded] = useState(false);
  const hasExtensionGuideTopics = Boolean(manifest?.tutorialTopics?.length || manifest?.featureGuides?.length);
  const extensionNames = useExtensionNames(tutorialOpen && hasExtensionGuideTopics);
  if (tutorialOpen && !tutorialLoaded) setTutorialLoaded(true);
  const [tutorialRequest, setTutorialRequest] = useState<TutorialOpenRequest | undefined>();

  // Show setup wizard if config has no library paths and user hasn't dismissed it
  const needsSetup = config && config.covePaths.filter((p) => p.path.trim() !== "").length === 0 && !setupDismissed;

  // Enter the setup flow whenever setup becomes needed.
  const [prevNeedsSetup, setPrevNeedsSetup] = useState(false);
  if (Boolean(needsSetup) !== prevNeedsSetup) {
    setPrevNeedsSetup(Boolean(needsSetup));
    if (needsSetup) setSetupFlowActive(true);
  }

  useEffect(() => {
    const openTutorial = (event: Event) => {
      setTutorialRequest(event instanceof CustomEvent ? event.detail : undefined);
      setTutorialOpen(true);
    };
    window.addEventListener(TUTORIAL_STORYBOARD_EVENT, openTutorial);
    return () => window.removeEventListener(TUTORIAL_STORYBOARD_EVENT, openTutorial);
  }, []);

  // Null until the first render so a page loaded on a manual route opens the tutorial straight away.
  const [prevRoute, setPrevRoute] = useState<Route | null>(null);
  if (route !== prevRoute) {
    setPrevRoute(route);
    if (route.page === "manual") {
      setTutorialRequest({ topicId: route.manualTopicId, slideId: route.manualSlideId });
      setTutorialOpen(true);
    }
  }

  useEffect(() => {
    if (route.page === "manual") return;

    const params = new URLSearchParams(window.location.search);
    const topicId = params.get("tutorial") ?? undefined;
    if (!topicId) {
      return;
    }

    // oxlint-disable-next-line react/set-state-in-effect -- ?tutorial lives in window.location.search, which is not part of the route state and cannot be read during render
    setTutorialRequest({ topicId, slideId: params.get("tutorialSlide") ?? params.get("slide") ?? undefined });
    setTutorialOpen(true);
  }, [route]);

  // An owner password is not required to use Cove: the owner account exists from the first start and
  // can be given a username and password later, so the wizard is never forced back open for it.
  const showSetupWizard = Boolean(config) && !setupDismissed && (needsSetup || setupFlowActive);

  if (configLoading || statusLoading) {
    return (
      <div className="min-h-screen bg-background flex items-center justify-center">
        <div className="animate-spin rounded-full h-8 w-8 border-b-2 border-accent" />
      </div>
    );
  }

  if (status?.migrationStatusUnknown) {
    return (
      <div className="min-h-screen bg-background flex items-center justify-center px-4">
        <div className="max-w-lg text-center space-y-4 rounded border border-yellow-500/30 bg-surface p-6 shadow-lg">
          <div className="mx-auto flex h-12 w-12 items-center justify-center rounded-full bg-yellow-500/15 text-yellow-200">
            <AlertTriangle className="h-6 w-6" aria-hidden="true" />
          </div>
          <h1 className="text-xl font-semibold text-foreground">Database Status Unavailable</h1>
          <p className="text-sm text-muted-foreground">
            Cove could not determine whether database migrations are pending. Check the server logs before continuing.
          </p>
          {status.migrationStatusError ? (
            <div className="break-words rounded bg-background/70 p-3 text-left text-xs text-muted-foreground">
              {status.migrationStatusError}
            </div>
          ) : null}
        </div>
      </div>
    );
  }

  // Migration gate: block the app until migrations are explicitly applied.
  if (status?.migrationRequired) {
    const migrationError = migrateMutation.error ? getApiValidationFailureDetail(migrateMutation.error) : null;
    const migrationResult = migrateMutation.data;
    // The server runs one migration at a time and reports it, so a reloaded page or another tab shows
    // the run in progress rather than offering to start one.
    const migrationPhase = status.migrationInProgress ?? (migrateMutation.isPending ? "prepare" : null);

    return (
      <div className="min-h-screen bg-background flex items-center justify-center px-4">
        <div className="max-w-lg text-center space-y-4 rounded border border-border bg-surface p-6 shadow-lg">
          <div className="mx-auto flex h-12 w-12 items-center justify-center rounded-full bg-accent/15 text-accent">
            <Database className="h-6 w-6" aria-hidden="true" />
          </div>
          <h1 className="text-xl font-semibold text-foreground">Database Update Required</h1>
          <p className="text-sm text-muted-foreground">
            Cove needs to apply database migrations before the library can open.
          </p>
          {status.pendingMigrations && (
            <div className="text-xs text-muted-foreground bg-surface rounded p-3 text-left">
              <div className="font-medium mb-1">Pending migrations:</div>
              {status.pendingMigrations.map((m) => (
                <div key={m} className="font-mono">
                  {m}
                </div>
              ))}
            </div>
          )}
          {migrationPhase ? (
            <div role="status" className="space-y-2">
              <div className="inline-flex items-center justify-center gap-2 text-sm font-medium text-foreground">
                <Loader2 className="h-4 w-4 animate-spin" aria-hidden="true" />
                {MIGRATION_PHASE_LABELS[migrationPhase]}
              </div>
              <p className="text-xs text-muted-foreground">
                This can take several minutes on a large library. It keeps running if you close or reload this page.
              </p>
            </div>
          ) : (
            <>
              <p className="text-xs text-muted-foreground">
                A database backup will be created before any migration runs.
              </p>
              <button
                type="button"
                onClick={() => migrateMutation.mutate()}
                className="inline-flex items-center justify-center gap-2 rounded bg-accent px-4 py-2 text-sm font-medium text-background transition hover:bg-accent/90"
              >
                <Database className="h-4 w-4" aria-hidden="true" />
                Run Migration
              </button>
            </>
          )}
          {migrationResult?.preMigrationBackupPath ? (
            <div className="rounded bg-background/70 p-3 text-left text-xs text-muted-foreground">
              <div className="mb-1 flex items-center gap-2 font-medium text-foreground">
                <CheckCircle2 className="h-4 w-4 text-green-400" aria-hidden="true" />
                Backup created
              </div>
              <div className="break-all font-mono">{migrationResult.preMigrationBackupPath}</div>
            </div>
          ) : null}
          {migrationError ? (
            <div className="rounded border border-red-500/40 bg-red-500/10 p-3 text-left text-xs text-red-100">
              {migrationError}
            </div>
          ) : null}
        </div>
      </div>
    );
  }

  if (showSetupWizard && config) {
    return (
      <SetupWizardPage
        config={config}
        onComplete={(options) => {
          setSetupFlowActive(false);
          setSetupDismissed(true);
          sessionStorage.setItem("cove-setup-dismissed", "true");
          if (options?.showTutorial) {
            setTutorialRequest({ topicId: "getting-started" });
            setTutorialOpen(true);
          }
        }}
      />
    );
  }

  return (
    <div className="cove-app-shell min-h-screen bg-background text-foreground">
      <a
        href="#main-content"
        className="keyboard-skip"
        onClick={(event) => {
          event.preventDefault();
          document.getElementById("main-content")?.focus();
        }}
      >
        Skip to main content
      </a>
      <Navbar currentPage={route.page} navigate={navigate} />
      <MainContent route={route}>
        <ErrorBoundary>
          <Suspense
            fallback={
              // The dashboard's own loading skeleton, so its page chunk arriving changes nothing on screen.
              route.page === "home" || route.page === "dashboard" ? (
                <DashboardSkeleton />
              ) : (
                <div className="flex items-center justify-center h-64">
                  <div className="animate-spin rounded-full h-8 w-8 border-b-2 border-accent"></div>
                </div>
              )
            }
          >
            <AppRoutes route={route} navigate={navigate} />
          </Suspense>
        </ErrorBoundary>
      </MainContent>
      {tutorialLoaded ? (
        <Suspense fallback={null}>
          <TutorialStoryboardDialog
            open={tutorialOpen}
            onClose={() => {
              setTutorialOpen(false);
              if (route.page === "manual") navigate({ page: "home" });
            }}
            request={tutorialRequest}
            currentPage={route.page}
            extensionTopics={manifest?.tutorialTopics ?? []}
            extensionGuides={manifest?.featureGuides}
            extensionNames={extensionNames}
            onTopicChange={(topicId, slideId) => {
              if (route.page === "manual") {
                navigateToUrl(buildRoutePath({ page: "manual", manualTopicId: topicId, manualSlideId: slideId }), {
                  replace: true,
                  state: { page: "manual", manualTopicId: topicId, manualSlideId: slideId },
                });
              }
            }}
            onAppNavigate={(href) => {
              navigateToUrl(href, { onNavigated: () => setTutorialOpen(false) });
            }}
          />
        </Suspense>
      ) : null}
      <KeyboardShortcutsDialog open={shortcutDialogOpen} onClose={() => setShortcutDialogOpen(false)} />
    </div>
  );
}

export function AppRoutes({ route, navigate }: { route: Route; navigate: (r: Route) => void }) {
  const { routes } = useRouteRegistry();
  const { getPageOverride, resolveComponent, manifest, isPageAwaitingExtensions } = useExtensions();
  const { hasPermission } = useAuth();

  const requiredPermission = BUILTIN_ROUTE_PERMISSIONS[route.page];
  if (requiredPermission && !hasPermission(requiredPermission)) {
    return <AccessDeniedPage navigate={navigate} />;
  }

  // The shell renders before extension modules finish importing; hold a page an extension provides
  // or overrides rather than flash the built-in page or nothing in its place.
  if (isPageAwaitingExtensions(route.page, BUILT_IN_PAGES.has(route.page))) {
    return (
      <div className="flex items-center justify-center h-64">
        <div className="animate-spin rounded-full h-8 w-8 border-b-2 border-accent" />
      </div>
    );
  }

  // 1. Check for page overrides (extension replaces a built-in page)
  const override = getPageOverride(route.page);
  if (override) {
    const Component = resolveComponent(override.extensionId, override.componentName);
    if (Component) {
      // oxlint-disable-next-line react/static-components -- resolved from the extension component registry, which returns a stable reference
      return <Component onNavigate={navigate} />;
    }
  }

  // 2. Check extension-contributed pages (new pages via UIPageDefinition)
  const extPage = manifest?.pages.find((p) => p.route === route.page);
  if (extPage?.componentName) {
    if (!canAccessExtensionContribution(extPage, hasPermission)) {
      return <AccessDeniedPage navigate={navigate} />;
    }
    const Component = resolveComponent(extPage.extensionId ?? "", extPage.componentName);
    if (Component) {
      // Pass id if this is a detail page route
      const props: Record<string, unknown> = { onNavigate: navigate };
      if ("id" in route && route.id !== undefined) {
        props.id = route.id;
      }
      if (route.slug !== undefined) {
        props.slug = route.slug;
      }
      return (
        <DocumentTitleScope title={extPage.label}>
          {/* oxlint-disable-next-line react/static-components -- resolved from the extension component registry, which returns a stable reference */}
          <Component {...props} />
        </DocumentTitleScope>
      );
    }
  }

  // 3. Check route registry (legacy extension routes)
  const extRoute = routes.find((r) => r.page === route.page);
  if (extRoute?.component) {
    const Comp = extRoute.component;
    return <Comp onNavigate={navigate} />;
  }
  if ("id" in route && route.id !== undefined) {
    const extDetail = routes.find((r) => r.page === route.page);
    if (extDetail?.detailComponent) {
      const Comp = extDetail.detailComponent;
      return <Comp id={(route as any).id} onNavigate={navigate} />;
    }
  }

  // 4. Built-in pages
  return (
    <>
      {(route.page === "home" || (route.page === "dashboard" && route.id !== undefined)) && (
        <HomePage dashboardId={route.page === "dashboard" ? route.id : undefined} onNavigate={navigate} />
      )}
      {route.page === "manual" && <HomePage onNavigate={navigate} />}
      {route.page === "releases" && <ReleasePage />}
      {route.page === "videos" && <VideosPage onNavigate={navigate} />}
      {route.page === "video" && route.id !== undefined && (
        <VideoDetailPage
          id={route.id}
          initialSeekTo={route.seekTo}
          initialTab={route.videoTab}
          initialCut={route.cut}
          onNavigate={navigate}
        />
      )}
      {route.page === "audios" && <AudiosPage onNavigate={navigate} />}
      {route.page === "audio" && route.id !== undefined && <AudioDetailPage id={route.id} onNavigate={navigate} />}
      {route.page === "texts" && <TextsPage onNavigate={navigate} />}
      {route.page === "text" && route.id !== undefined && <TextDetailPage id={route.id} onNavigate={navigate} />}
      {route.page === "video-span" && route.id !== undefined && route.spanKey !== undefined && (
        <ResolvedSpanPlayPage
          videoId={route.id}
          spanKey={route.spanKey}
          profileId={route.profileId}
          derivedQueryDescriptor={route.derivedQueryDescriptor}
          onNavigate={navigate}
        />
      )}
      {route.page === "segments" && <SegmentsPage onNavigate={navigate} />}
      {route.page === "segment" && route.id !== undefined && <SegmentDetailPage id={route.id} onNavigate={navigate} />}
      {route.page === "faces" && <FacesPage onNavigate={navigate} />}
      {route.page === "face" && route.id !== undefined && <FaceDetailRoute id={route.id} onNavigate={navigate} />}
      {route.page === "performers" && <PerformersPage onNavigate={navigate} />}
      {route.page === "performer" && route.id !== undefined && (
        <DetailListStateCacheProvider key={`performer-${route.id}`}>
          <PerformerDetailPage id={route.id} onNavigate={navigate} />
        </DetailListStateCacheProvider>
      )}
      {route.page === "studios" && <StudiosPage onNavigate={navigate} />}
      {route.page === "studio" && route.id !== undefined && (
        <DetailListStateCacheProvider key={`studio-${route.id}`}>
          <StudioDetailPage id={route.id} onNavigate={navigate} />
        </DetailListStateCacheProvider>
      )}
      {route.page === "tags" && <TagsPage onNavigate={navigate} />}
      {route.page === "tag" && route.id !== undefined && (
        <DetailListStateCacheProvider key={`tag-${route.id}`}>
          <TagDetailPage id={route.id} onNavigate={navigate} />
        </DetailListStateCacheProvider>
      )}
      {route.page === "galleries" && <GalleriesPage onNavigate={navigate} />}
      {route.page === "gallery" && route.id !== undefined && (
        <DetailListStateCacheProvider key={`gallery-${route.id}`}>
          <GalleryDetailPage id={route.id} onNavigate={navigate} />
        </DetailListStateCacheProvider>
      )}
      {route.page === "groups" && <GroupsPage onNavigate={navigate} />}
      {route.page === "group" && route.id !== undefined && <GroupDetailPage id={route.id} onNavigate={navigate} />}
      {route.page === "compilation" && route.id !== undefined && (
        <CompilationPlayerPage id={route.id} itemOrder={route.compilationItemOrder} onNavigate={navigate} />
      )}
      {route.page === "segments-play" && <SegmentsPlayPage onNavigate={navigate} />}
      {route.page === "images" && <ImagesPage onNavigate={navigate} />}
      {route.page === "image" && route.id !== undefined && <ImageDetailPage id={route.id} onNavigate={navigate} />}
      {route.page === "settings" && <SettingsPage />}
      {route.page === "stats" && <StatsPage onNavigate={navigate} />}
      {route.page === "duplicates" && <DuplicateFinderPage onNavigate={navigate} />}
      {route.page === "file-health" && <FileHealthPage onNavigate={navigate} />}
      {route.page === "videoparser" && <VideoFilenameParserPage onNavigate={navigate} />}
    </>
  );
}

function AccessDeniedPage({ navigate }: { navigate: (r: Route) => void }) {
  return (
    <div className="mx-auto flex min-h-[40vh] max-w-xl flex-col items-center justify-center gap-4 text-center">
      <h1 className="text-2xl font-semibold text-foreground">Access denied</h1>
      <p className="text-sm text-secondary">Your account does not have permission to view this page.</p>
      <button
        onClick={() => navigate({ page: "home" })}
        className="rounded-lg border border-border px-4 py-2 text-sm font-medium text-foreground hover:border-accent hover:text-accent"
      >
        Go home
      </button>
    </div>
  );
}
