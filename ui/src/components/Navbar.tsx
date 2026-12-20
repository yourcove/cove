import { Settings, BarChart3, Activity, HelpCircle, Menu, X, ChevronDown } from "lucide-react";
import {
  useEffect,
  useLayoutEffect,
  useRef,
  useState,
  type KeyboardEvent as ReactKeyboardEvent,
  type MouseEvent,
  type ReactNode,
} from "react";
import { JobDrawer, useJobCount } from "./JobDrawer";
import { GlobalSearch } from "./GlobalSearch";
import { useRouteRegistry } from "../router/RouteRegistry";
import { useAppConfig } from "../state/AppConfigContext";
import { useExtensions } from "../extensions/ExtensionLoader";
import { useAuth } from "../auth/AuthContext";
import { canShowNavPage } from "../auth/visibility";
import { hasDocumentKeyboardOverlay } from "../utils/overlayState";
import { openTutorialStoryboard } from "./tutorialStoryboardEvents";
import { createManualOpenRequest } from "./ManualContext";
import { buildRouteUrl, type Route } from "../router/location";
import { BUILT_IN_NAVIGATION_ITEMS } from "./navigationItems";
import { FloatingActionMenu } from "./FloatingActionMenu";
import { countVisibleNavItems } from "./navOverflow";
import { LoadedImage } from "./LoadedImage";

interface NavbarProps {
  currentPage: string;
  navigate: (r: any) => void;
}

const DETAIL_PARENT_PAGE: Record<string, string> = {
  dashboard: "home",
  video: "videos",
  audio: "audios",
  text: "texts",
  segment: "segments",
  image: "images",
  performer: "performers",
  gallery: "galleries",
  studio: "studios",
  tag: "tags",
  group: "groups",
};

const NAV_LINK_CLASS =
  "flex items-center gap-1.5 px-3 py-1.5 rounded text-sm font-medium whitespace-nowrap transition-colors cursor-pointer";

/**
 * Items of the "More" overflow menu. The floating menu keeps its items focusable while it is measured, so
 * the mount effect can move focus into it; arrow keys, Home and End then move between the items.
 */
function NavOverflowMenuItems({ children, onClose }: { children: ReactNode; onClose: () => void }) {
  const listRef = useRef<HTMLDivElement>(null);

  const menuItems = () => Array.from(listRef.current?.querySelectorAll<HTMLElement>('[role="menuitem"]') ?? []);

  useEffect(() => {
    const items = menuItems();
    (items.find((item) => item.getAttribute("aria-current") === "page") ?? items[0])?.focus();
  }, []);

  const handleKeyDown = (event: ReactKeyboardEvent<HTMLDivElement>) => {
    const items = menuItems();
    const index = items.indexOf(document.activeElement as HTMLElement);
    let next: number | null = null;
    if (event.key === "ArrowDown") next = (index + 1) % items.length;
    else if (event.key === "ArrowUp") next = (index - 1 + items.length) % items.length;
    else if (event.key === "Home") next = 0;
    else if (event.key === "End") next = items.length - 1;
    else if (event.key === "Escape" || event.key === "Tab") {
      if (event.key === "Escape") event.preventDefault();
      onClose();
      return;
    }
    if (next === null || items.length === 0) return;
    event.preventDefault();
    items[next]?.focus();
  };

  return (
    <div ref={listRef} onKeyDown={handleKeyDown}>
      {children}
    </div>
  );
}

function shouldHandleClientNavigation(event: MouseEvent<HTMLAnchorElement>) {
  return (
    event.button === 0 &&
    !event.metaKey &&
    !event.ctrlKey &&
    !event.shiftKey &&
    !event.altKey &&
    !event.defaultPrevented
  );
}

export function Navbar({ currentPage, navigate }: NavbarProps) {
  const [jobDrawerOpen, setJobDrawerOpen] = useState(false);
  const [mobileMenuOpen, setMobileMenuOpen] = useState(false);
  const mobileMenuToggleRef = useRef<HTMLButtonElement>(null);
  const mobileMenuRef = useRef<HTMLDivElement>(null);
  const [moreMenuOpen, setMoreMenuOpen] = useState(false);
  const [visibleNavCount, setVisibleNavCount] = useState<number | null>(null);
  const navLinksRef = useRef<HTMLDivElement>(null);
  const navMeasureRef = useRef<HTMLDivElement>(null);
  const moreButtonRef = useRef<HTMLButtonElement>(null);
  const jobCount = useJobCount();
  const { routes } = useRouteRegistry();
  const { config } = useAppConfig();
  const customLogo = config?.ui.logoPath?.trim() || undefined;
  const { manifest } = useExtensions();
  const { authEnabled, user, hasPermission } = useAuth();

  // Derive parent page: built-in detail pages use static map, extension detail
  // pages (showInNav=false) resolve to their extension's nav page (showInNav=true)
  let activePage = DETAIL_PARENT_PAGE[currentPage] ?? currentPage;
  if (activePage === currentPage && manifest) {
    const extPage = manifest.pages.find((p) => p.route === currentPage && !p.showInNav);
    if (extPage) {
      const navPage = manifest.pages.find((p) => p.extensionId === extPage.extensionId && p.showInNav);
      if (navPage) activePage = navPage.route;
    }
  }

  const enabledMenuItems = config?.interface.menuItems.length ? config.interface.menuItems : null;

  const extensionNavItems = routes
    .filter((r) => r.navItem)
    .map((r) => ({
      page: r.navItem!.page,
      label: r.navItem!.label,
      icon: r.navItem!.icon,
      order: r.navItem!.order ?? 99,
    }))
    .sort((a, b) => a.order - b.order);
  const canViewStats = hasPermission("system.read");
  const canViewSettings = !authEnabled || !!user;

  useEffect(() => {
    if (!mobileMenuOpen) return;

    const handleClick = (event: globalThis.MouseEvent) => {
      const target = event.target;
      if (!(target instanceof Node)) return;
      if (mobileMenuToggleRef.current?.contains(target) || mobileMenuRef.current?.contains(target)) return;
      setMobileMenuOpen(false);
    };

    const handleKeyDown = (event: KeyboardEvent) => {
      if (event.key !== "Escape" || event.defaultPrevented || event.isComposing) return;
      if (hasDocumentKeyboardOverlay(event.target)) return;
      event.preventDefault();
      event.stopPropagation();
      setMobileMenuOpen(false);
      mobileMenuToggleRef.current?.focus();
    };

    document.addEventListener("click", handleClick, true);
    document.addEventListener("keydown", handleKeyDown);
    return () => {
      document.removeEventListener("click", handleClick, true);
      document.removeEventListener("keydown", handleKeyDown);
    };
  }, [mobileMenuOpen]);

  // Build ordered nav: if menuItems specifies order, use it; otherwise fall back to default
  const allItemsMap = new Map<
    string,
    (typeof BUILT_IN_NAVIGATION_ITEMS)[number] | (typeof extensionNavItems)[number]
  >();
  for (const item of BUILT_IN_NAVIGATION_ITEMS.filter((navItem) => canShowNavPage(navItem.page, hasPermission, user)))
    allItemsMap.set(item.page, item);
  for (const item of extensionNavItems) allItemsMap.set(item.page, item);

  const allNavItems = enabledMenuItems
    ? (enabledMenuItems.map((page) => allItemsMap.get(page)).filter(Boolean) as (
        | (typeof BUILT_IN_NAVIGATION_ITEMS)[number]
        | (typeof extensionNavItems)[number]
      )[])
    : Array.from(allItemsMap.values());

  // Keep as many desktop links inline as fit beside search and the actions; the rest go into the
  // "More" menu. Widths come from an invisible copy of every link (plus the More button), so the
  // decision does not depend on which items happen to be rendered inline right now.
  const navItemsKey = allNavItems.map(({ page, label }) => `${page}\u0000${label}`).join("\u0001");
  useLayoutEffect(() => {
    const container = navLinksRef.current;
    const measure = navMeasureRef.current;
    if (!container || !measure) return;

    const update = () => {
      const availableWidth = container.clientWidth;
      // Zero below the mobile breakpoint, where the desktop links are not displayed at all.
      if (availableWidth <= 0) return;
      const measured = Array.from(measure.children) as HTMLElement[];
      const moreButton = measured.pop();
      const gap = parseFloat(getComputedStyle(measure).columnGap) || 0;
      setVisibleNavCount(
        countVisibleNavItems(
          measured.map((element) => element.getBoundingClientRect().width),
          availableWidth,
          moreButton?.getBoundingClientRect().width ?? 0,
          gap,
        ),
      );
    };

    update();
    if (typeof ResizeObserver === "undefined") return;
    const observer = new ResizeObserver(update);
    observer.observe(container);
    observer.observe(measure);
    return () => observer.disconnect();
  }, [navItemsKey]);

  const inlineNavItems = visibleNavCount === null ? allNavItems : allNavItems.slice(0, visibleNavCount);
  const overflowNavItems = visibleNavCount === null ? [] : allNavItems.slice(visibleNavCount);
  const activeInOverflow = overflowNavItems.some(({ page }) => page === activePage);
  const showMoreMenu = moreMenuOpen && overflowNavItems.length > 0;

  const closeMoreMenu = (restoreFocus: boolean) => {
    setMoreMenuOpen(false);
    if (restoreFocus) moreButtonRef.current?.focus();
  };

  const handleAnchorNavigate = (event: MouseEvent<HTMLAnchorElement>, route: Route) => {
    if (!shouldHandleClientNavigation(event)) return;
    event.preventDefault();
    navigate(route);
  };

  // A custom logo that fails to load falls back to the default one rather than an empty link.
  const defaultLogo = (
    <svg
      viewBox="0 0 347.11 91.99"
      className="h-8 max-w-full text-accent"
      fill="currentColor"
      aria-hidden="true"
      style={{ width: "auto" }}
    >
      <path d="M151.33,91.45c-18.83,2.79-39.54-5.12-50.67-22.58-.64-1-.75-1.73-.04-2.83,2.63-4.07,5.1-8.25,7.64-12.38.3-.49.6-.96.95-1.52,1.21,2.58,2.23,5.08,3.52,7.43,11.87,21.61,43.51,23.89,58.4,4.24,8.25-10.89,7.39-26.67-2.02-37-16.5-18.13-44.49-15.01-56.98,6.48-3.89,6.7-7.15,13.76-10.88,20.55-3.64,6.64-7.16,13.38-12.1,19.2-11.47,13.54-26.02,19.99-43.77,18.62-15.73-1.21-28.44-8.19-37.55-21.13C-6.59,50.05,0,23.82,18.64,10,29.21,2.17,41.14-1.02,54.17.29c11.37,1.15,21.18,5.9,29.5,13.76.97.91,1.05,1.55.24,2.65-2.7,3.67-5.27,7.43-7.66,10.83-3.47-2.67-6.67-5.63-10.32-7.86-18.16-11.1-43.04-1.98-49.42,17.97-3.67,11.47.73,24.46,10.92,32.23,16.13,12.32,39.17,8.83,51.35-7.86,6.03-8.25,10.74-17.28,15.19-26.45,2.84-5.86,5.72-11.72,9.85-16.81,7.55-9.3,17.3-15.05,28.99-17.49,13.35-2.78,25.91-.6,37.35,6.8,11.82,7.65,19.42,18.35,21.29,32.51,2.1,15.89-3.5,29.01-15.35,39.51-7.03,6.23-15.36,9.88-24.8,11.34l.03.03Z" />
      <path d="M296.84,15.08h-7.03v22.74h49.38v14.49h-49.39v24.35h57.31v14.29h-72.98c-.02-.48-.06-.93-.06-1.39,0-22.3-.02-44.61,0-66.91,0-.57.12-1.18.34-1.71,2.74-6.42,5.49-12.84,8.31-19.22.22-.49.97-1.07,1.48-1.07,20.29-.04,40.58-.02,60.86,0,.06,0,.12.02.29.06v14.38h-48.52,0Z" />
      <path d="M216.22,38.1c5,11.29,9.93,22.46,14.99,33.91,2.4-5.6,4.68-10.92,6.96-16.23,7.69-17.94,15.39-35.87,23.06-53.82.43-1.02.95-1.41,2.09-1.39,4.98.07,9.96.03,15.1.03-.15.46-.23.84-.39,1.19-12.77,28.83-25.57,57.65-38.26,86.52-.92,2.08-1.89,2.97-4.24,2.81-3.54-.24-7.12-.13-10.67-.02-1.35.04-1.94-.46-2.47-1.64-10.4-23.21-20.85-46.41-31.28-69.6-2.74-6.1-5.5-12.19-8.24-18.29-.12-.26-.19-.53-.34-.97,5.53,0,10.91-.02,16.28.05.39,0,.94.6,1.14,1.05,5.43,12.09,10.82,24.19,16.29,36.41h-.02Z" />
    </svg>
  );

  return (
    <nav
      className="cove-navbar bg-nav sticky top-0 z-50 shadow-lg shadow-black/30"
      role="navigation"
      aria-label="Main navigation"
    >
      <div className="w-full px-4">
        <div className="flex min-w-0 items-center h-(--navbar-row-height)">
          {/* Logo */}
          <a
            href={buildRouteUrl({ page: "home" })}
            onClick={(event) => handleAnchorNavigate(event, { page: "home" })}
            className="flex min-w-0 items-center gap-2 mr-6 cursor-pointer md:shrink-0"
          >
            {customLogo ? (
              <LoadedImage
                src={customLogo}
                alt={config?.ui.title?.trim() || "Cove"}
                className="h-8 w-auto max-w-[min(100%,200px)] object-contain"
                fallback={defaultLogo}
              />
            ) : (
              defaultLogo
            )}
          </a>

          {/* Hamburger button - mobile only */}
          <button
            ref={mobileMenuToggleRef}
            onClick={() => setMobileMenuOpen(!mobileMenuOpen)}
            className="navbar-mobile-toggle p-2 rounded text-secondary hover:text-foreground mr-2"
            aria-expanded={mobileMenuOpen}
            aria-label="Toggle navigation menu"
          >
            {mobileMenuOpen ? <X className="w-5 h-5" /> : <Menu className="w-5 h-5" />}
          </button>

          {/* Nav items - hidden on mobile; items that do not fit move into the More menu */}
          <div ref={navLinksRef} className="navbar-desktop-links relative min-w-0 flex-1 items-center gap-0.5">
            {inlineNavItems.map(({ page, label, icon: Icon }) => (
              <a
                key={page}
                href={buildRouteUrl({ page })}
                onClick={(event) => handleAnchorNavigate(event, { page })}
                aria-current={activePage === page ? "page" : undefined}
                className={`${NAV_LINK_CLASS} ${
                  activePage === page ? "text-accent" : "text-secondary hover:text-foreground"
                }`}
              >
                {Icon && <Icon className="w-4 h-4" />}
                {label}
              </a>
            ))}
            {overflowNavItems.length > 0 && (
              <button
                ref={moreButtonRef}
                type="button"
                onClick={() => setMoreMenuOpen((open) => !open)}
                onKeyDown={(event) => {
                  if (event.key === "ArrowDown" && !moreMenuOpen) {
                    event.preventDefault();
                    setMoreMenuOpen(true);
                  }
                }}
                aria-haspopup="menu"
                aria-expanded={showMoreMenu}
                aria-label={activeInOverflow ? "More navigation, current page included" : "More navigation"}
                className={`no-glass ${NAV_LINK_CLASS} ${
                  activeInOverflow ? "text-accent" : "text-secondary hover:text-foreground"
                }`}
              >
                More
                <ChevronDown className="w-4 h-4" />
              </button>
            )}
            {/* Invisible copy of every link plus the More button, used only to measure widths */}
            <div className="pointer-events-none invisible absolute inset-0 overflow-hidden" aria-hidden="true">
              <div ref={navMeasureRef} className="flex w-max items-center gap-0.5">
                {allNavItems.map(({ page, label, icon: Icon }) => (
                  <span key={page} className={NAV_LINK_CLASS}>
                    {Icon && <Icon className="w-4 h-4" />}
                    {label}
                  </span>
                ))}
                <span className={NAV_LINK_CLASS}>
                  More
                  <ChevronDown className="w-4 h-4" />
                </span>
              </div>
            </div>
          </div>
          <FloatingActionMenu
            open={showMoreMenu}
            anchorRef={moreButtonRef}
            onClose={() => closeMoreMenu(false)}
            className="min-w-44 p-1"
          >
            <NavOverflowMenuItems onClose={() => closeMoreMenu(true)}>
              {overflowNavItems.map(({ page, label, icon: Icon }) => (
                <a
                  key={page}
                  role="menuitem"
                  href={buildRouteUrl({ page })}
                  onClick={(event) => {
                    const clientNavigation = shouldHandleClientNavigation(event);
                    handleAnchorNavigate(event, { page });
                    if (clientNavigation) setMoreMenuOpen(false);
                  }}
                  aria-current={activePage === page ? "page" : undefined}
                  className={`flex w-full items-center gap-2 rounded px-3 py-2 text-left text-sm font-medium transition ${
                    activePage === page
                      ? "text-accent bg-accent/10"
                      : "text-secondary hover:bg-card-hover hover:text-foreground focus-visible:bg-card-hover focus-visible:text-foreground focus-visible:outline-none"
                  }`}
                >
                  {Icon && <Icon className="w-4 h-4" />}
                  {label}
                </a>
              ))}
            </NavOverflowMenuItems>
          </FloatingActionMenu>

          {/* Spacer */}
          <div className="w-2 shrink-0" />

          <GlobalSearch navigate={navigate} />

          {/* Actions */}
          <div className="flex items-center gap-1 shrink-0">
            {jobCount > 0 && (
              <button
                onClick={() => setJobDrawerOpen(true)}
                className="relative p-2 rounded text-secondary hover:text-foreground"
                title="Jobs"
              >
                <Activity className="w-[18px] h-[18px]" />
                <span className="absolute -top-0.5 -right-0.5 bg-accent text-white text-[10px] rounded-full w-4 h-4 flex items-center justify-center font-bold">
                  {jobCount}
                </span>
              </button>
            )}
            {canViewStats ? (
              <a
                href={buildRouteUrl({ page: "stats" })}
                onClick={(event) => handleAnchorNavigate(event, { page: "stats" })}
                className={`p-2 rounded cursor-pointer ${
                  currentPage === "stats" ? "text-accent" : "text-secondary hover:text-foreground"
                }`}
                title="Statistics"
              >
                <BarChart3 className="w-[18px] h-[18px]" />
              </a>
            ) : null}
            <button
              onClick={() => openTutorialStoryboard(createManualOpenRequest(currentPage, activePage))}
              className="p-2 rounded text-secondary hover:text-foreground"
              title="Help and tutorials"
            >
              <HelpCircle className="w-[18px] h-[18px]" />
            </button>
            {canViewSettings ? (
              <a
                href={buildRouteUrl({ page: "settings" })}
                onClick={(event) => handleAnchorNavigate(event, { page: "settings" })}
                className={`p-2 rounded cursor-pointer ${
                  currentPage === "settings" ? "text-accent" : "text-secondary hover:text-foreground"
                }`}
                title="Settings"
              >
                <Settings className="w-[18px] h-[18px]" />
              </a>
            ) : null}
          </div>
        </div>
      </div>
      <JobDrawer open={jobDrawerOpen} onClose={() => setJobDrawerOpen(false)} onNavigate={navigate} />
      {/* Mobile dropdown menu */}
      {mobileMenuOpen && (
        <div ref={mobileMenuRef} className="navbar-mobile-menu bg-nav border-t border-border shadow-lg">
          <div className="px-4 py-2 space-y-1">
            {allNavItems.map(({ page, label, icon: Icon }) => (
              <a
                key={page}
                href={buildRouteUrl({ page })}
                onClick={(event) => {
                  const clientNavigation = shouldHandleClientNavigation(event);
                  handleAnchorNavigate(event, { page });
                  if (clientNavigation) setMobileMenuOpen(false);
                }}
                aria-current={activePage === page ? "page" : undefined}
                className={`flex items-center gap-2 w-full px-3 py-2 rounded text-sm font-medium transition-colors ${
                  activePage === page
                    ? "text-accent bg-accent/10"
                    : "text-secondary hover:text-foreground hover:bg-surface"
                }`}
              >
                {Icon && <Icon className="w-4 h-4" />}
                {label}
              </a>
            ))}
          </div>
        </div>
      )}
    </nav>
  );
}
