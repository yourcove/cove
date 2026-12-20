import { LOCATION_CHANGE_EVENT, navigateToUrl } from "../router/location";
import { useKeySequence } from "../hooks/useKeySequence";
import { pushOverlay } from "../utils/overlayState";
import { useEffect, useId, useLayoutEffect, useMemo, useRef, useState, useSyncExternalStore } from "react";
import { createPortal } from "react-dom";
import { useQuery } from "@tanstack/react-query";
import {
  BookOpenText,
  Building2,
  Film,
  FolderOpen,
  Headphones,
  ImageIcon,
  Layers,
  Loader2,
  Search,
  Tag,
  Users,
  X,
  ChevronLeft,
  ChevronRight,
  CornerDownLeft,
} from "lucide-react";
import { globalSearch, videos, galleries, images, entityImages } from "../api/client";
import type { GlobalSearchEntityType, InteractionHostType } from "../api/types";
import { useAuth } from "../auth/AuthContext";
import { canReadEntity } from "../auth/visibility";
import { trackInteraction } from "../utils/interactionTracking";
import { getServerAvailability, subscribeToServerAvailability } from "../state/serverAvailability";
import { SERVER_UNAVAILABLE_DETAIL } from "../utils/requestFailure";

interface Props {
  navigate: (r: any) => void;
}

type SearchGroup = {
  key: GlobalSearchEntityType;
  label: string;
  icon: React.ComponentType<{ className?: string }>;
  items: { id: number; title: string; subtitle?: string; route: any; hostType: InteractionHostType }[];
};

type SearchPresentation = {
  key: GlobalSearchEntityType;
  label: string;
  icon: React.ComponentType<{ className?: string }>;
  hostType: InteractionHostType;
  page: string;
};

const GLOBAL_SEARCH_DEBOUNCE_MS = 100;
const SEARCH_PRESENTATIONS: Record<GlobalSearchEntityType, SearchPresentation> = {
  video: { key: "video", label: "Videos", icon: Film, hostType: "video", page: "video" },
  performer: { key: "performer", label: "Performers", icon: Users, hostType: "performer", page: "performer" },
  studio: { key: "studio", label: "Studios", icon: Building2, hostType: "studio", page: "studio" },
  tag: { key: "tag", label: "Tags", icon: Tag, hostType: "tag", page: "tag" },
  gallery: { key: "gallery", label: "Galleries", icon: FolderOpen, hostType: "gallery", page: "gallery" },
  image: { key: "image", label: "Images", icon: ImageIcon, hostType: "image", page: "image" },
  group: { key: "group", label: "Groups", icon: Layers, hostType: "group", page: "group" },
  audio: { key: "audio", label: "Audios", icon: Headphones, hostType: "audio", page: "audio" },
  text: { key: "text", label: "Texts", icon: BookOpenText, hostType: "text", page: "text" },
};

type Result = SearchGroup["items"][number];

function thumbnail(type: GlobalSearchEntityType, id: number) {
  switch (type) {
    case "video":
      return videos.screenshotUrl(id);
    case "gallery":
      return galleries.coverUrl(id, undefined, 400);
    case "image":
      return images.thumbnailUrl(id, 400);
    case "performer":
      return entityImages.performerImageUrl(id, undefined, 320);
    case "studio":
      return entityImages.studioImageUrl(id, undefined, 320);
    case "group":
      return entityImages.groupFrontImageUrl(id, undefined, 320);
    case "audio":
      return entityImages.audioImageUrl(id, undefined, 320);
    case "text":
      return entityImages.textImageUrl(id, undefined, 320);
    case "tag":
      return undefined;
  }
}

function rankGroups(groups: SearchGroup[], term: string) {
  const query = term.toLowerCase();
  function score(item: Result) {
    const title = item.title.toLowerCase();
    if (title === query) return 4;
    if (title.startsWith(query)) return 3;
    if (title.includes(query)) return 2;
    return 1;
  }
  // Preserve server relevance within each tier. Prefer named destinations for exact ties.
  const priority = ["performer", "studio", "tag", "group"];
  function weight(group: SearchGroup) {
    const match = score(group.items[0]);
    return match === 4
      ? match + priority.length - (priority.includes(group.key) ? priority.indexOf(group.key) : priority.length)
      : match;
  }
  return groups
    .filter((g) => g.items.length)
    .map((g) => ({ ...g, items: [...g.items].sort((a, b) => score(b) - score(a)) }))
    .sort((a, b) => weight(b) - weight(a));
}

function subscribeToLocation(notify: () => void) {
  window.addEventListener("popstate", notify);
  window.addEventListener(LOCATION_CHANGE_EVENT, notify);
  return () => {
    window.removeEventListener("popstate", notify);
    window.removeEventListener(LOCATION_CHANGE_EVENT, notify);
  };
}

function browserSearch() {
  return window.location.pathname === "/" ? new URLSearchParams(window.location.search).get("search") : null;
}

export function GlobalSearch({ navigate }: Props) {
  const launcher = useRef<HTMLButtonElement>(null);
  const [open, setOpen] = useState(false);
  const linkedTerm = useSyncExternalStore(subscribeToLocation, browserSearch);
  function dismiss() {
    setOpen(false);
    if (linkedTerm === null) return;
    const url = new URL(window.location.href);
    url.searchParams.delete("search");
    navigateToUrl(url.pathname + url.search + url.hash, { replace: true, state: window.history.state });
  }
  const bindings = useMemo(
    () => [{ id: "global.search", keys: "g /", surface: "global" as const, action: () => setOpen(true) }],
    [],
  );
  useKeySequence(bindings);
  return (
    <>
      <button
        type="button"
        ref={launcher}
        aria-label="Search"
        aria-haspopup="dialog"
        title="Search"
        onClick={() => setOpen(true)}
        className="rounded-lg p-2 text-secondary hover:bg-input hover:text-foreground focus-visible:outline-accent"
      >
        <Search className="size-5" />
      </button>
      {(open || linkedTerm !== null) &&
        createPortal(
          <SearchDialog
            key={linkedTerm}
            initialTerm={linkedTerm ?? ""}
            navigate={navigate}
            launcher={launcher}
            dismiss={dismiss}
          />,
          document.body,
        )}
    </>
  );
}

function SearchDialog({
  initialTerm,
  navigate,
  dismiss,
  launcher,
}: Props & { initialTerm: string; launcher: React.RefObject<HTMLButtonElement | null>; dismiss: () => void }) {
  const dialog = useRef<HTMLDialogElement>(null);
  const input = useRef<HTMLInputElement>(null);
  const [scope, setScope] = useState<GlobalSearchEntityType | null>(null);
  useLayoutEffect(() => {
    const node = dialog.current!;
    const previous = document.activeElement;
    const overflow = document.body.style.overflow;
    const release = pushOverlay();
    document.body.style.overflow = "hidden";
    const trigger = launcher.current;
    const field = input.current;
    node.showModal();
    input.current?.focus();
    return () => {
      field?.blur();
      node.close();
      trigger?.blur();
      document.body.style.overflow = overflow;
      release();
      if (previous !== trigger && previous instanceof HTMLElement && previous.isConnected)
        previous.focus({ preventScroll: true });
    };
  }, [launcher]);
  const [term, setTerm] = useState(initialTerm);
  const [committedTerm, setCommittedTerm] = useState("");
  const normalizedTerm = term.trim();
  const lastTrackedSearchKey = useRef("");
  const { hasPermission } = useAuth();
  const serverAvailability = useSyncExternalStore(
    subscribeToServerAvailability,
    getServerAvailability,
    getServerAvailability,
  );

  // Short terms commit immediately; longer terms are debounced.
  const [prevNormalizedTerm, setPrevNormalizedTerm] = useState(normalizedTerm);
  if (prevNormalizedTerm !== normalizedTerm) {
    setPrevNormalizedTerm(normalizedTerm);
    if (normalizedTerm.length < 2) setCommittedTerm(normalizedTerm);
  }

  useEffect(() => {
    if (normalizedTerm.length < 2) return;
    const timeout = window.setTimeout(() => setCommittedTerm(normalizedTerm), GLOBAL_SEARCH_DEBOUNCE_MS);
    return () => window.clearTimeout(timeout);
  }, [normalizedTerm]);

  const readableEntities = useMemo(
    () => ({
      videos: canReadEntity("video", hasPermission),
      performers: canReadEntity("performer", hasPermission),
      studios: canReadEntity("studio", hasPermission),
      tags: canReadEntity("tag", hasPermission),
      galleries: canReadEntity("gallery", hasPermission),
      images: canReadEntity("image", hasPermission),
      groups: canReadEntity("group", hasPermission),
      audios: canReadEntity("audio", hasPermission),
      texts: canReadEntity("text", hasPermission),
    }),
    [hasPermission],
  );

  const searchableLabels = useMemo(() => {
    const labels: string[] = [];
    if (readableEntities.videos) labels.push("videos");
    if (readableEntities.performers) labels.push("performers");
    if (readableEntities.studios) labels.push("studios");
    if (readableEntities.tags) labels.push("tags");
    if (readableEntities.galleries) labels.push("galleries");
    if (readableEntities.images) labels.push("images");
    if (readableEntities.groups) labels.push("groups");
    if (readableEntities.audios) labels.push("audios");
    if (readableEntities.texts) labels.push("texts");
    return labels;
  }, [readableEntities]);
  const panelId = useId();
  const tabBar = useRef<HTMLDivElement>(null);
  const categories = useMemo(
    () => [
      null,
      ...Object.values(SEARCH_PRESENTATIONS)
        .filter((p) => searchableLabels.includes(p.label.toLowerCase()))
        .map((p) => p.key),
    ],
    [searchableLabels],
  );
  const shortcuts = useMemo(() => {
    function cycle(step: number) {
      setScope((current) => categories[(categories.indexOf(current) + step + categories.length) % categories.length]);
      input.current?.focus();
    }
    return [
      {
        id: "search.previousCategory",
        keys: "Alt+ArrowLeft",
        surface: "overlay" as const,
        global: true,
        action: () => cycle(-1),
      },
      {
        id: "search.nextCategory",
        keys: "Alt+ArrowRight",
        surface: "overlay" as const,
        global: true,
        action: () => cycle(1),
      },
    ];
  }, [categories]);
  useKeySequence(shortcuts);
  useLayoutEffect(() => {
    tabBar.current
      ?.querySelector<HTMLElement>('[aria-selected="true"]')
      ?.scrollIntoView?.({ block: "nearest", inline: "nearest" });
  }, [scope]);
  function moveTab(event: React.KeyboardEvent<HTMLButtonElement>, index: number) {
    if (event.altKey || event.metaKey || event.ctrlKey) return;
    let next;
    switch (event.key) {
      case "Home":
        next = 0;
        break;
      case "End":
        next = categories.length - 1;
        break;
      case "ArrowLeft":
        next = (index + categories.length - 1) % categories.length;
        break;
      case "ArrowRight":
        next = (index + 1) % categories.length;
        break;
      default:
        return;
    }
    event.preventDefault();
    setScope(categories[next]);
    tabBar.current?.querySelectorAll("button")[next]?.focus();
  }
  const limit = scope ? 25 : 8;
  const { data, isFetching, isError, refetch } = useQuery({
    queryKey: ["global-search", committedTerm, limit, searchableLabels.join(",")],
    enabled: committedTerm.length >= 2 && searchableLabels.length > 0,
    queryFn: ({ signal }) => globalSearch.find(committedTerm, limit, signal),
  });

  const resultMatchesInput = committedTerm === normalizedTerm;
  const groupsData = useMemo<SearchGroup[]>(
    () =>
      resultMatchesInput
        ? (data?.groups ?? []).flatMap((group) => {
            const presentation = SEARCH_PRESENTATIONS[group.type];
            if (!presentation) return [];
            return [
              {
                key: presentation.key,
                label: presentation.label,
                icon: presentation.icon,
                items: group.items.map((item) => ({
                  id: item.id,
                  title: item.title,
                  subtitle: item.subtitle ?? undefined,
                  route: { page: presentation.page, id: item.id },
                  hostType: presentation.hostType,
                })),
              },
            ];
          })
        : [],
    [data, resultMatchesInput],
  );
  const activeLabels = useMemo(
    () => (scope ? [SEARCH_PRESENTATIONS[scope].label.toLowerCase()] : searchableLabels),
    [scope, searchableLabels],
  );
  const failedLabels = resultMatchesInput
    ? (data?.failedTypes ?? [])
        .filter((type) => !scope || type === scope)
        .map((type) => SEARCH_PRESENTATIONS[type]?.label ?? type)
    : [];
  const allSearchesFailed = activeLabels.length > 0 && failedLabels.length === activeLabels.length;
  const searchFailed = resultMatchesInput && (isError || allSearchesFailed);
  const isWaiting = normalizedTerm.length >= 2 && (!resultMatchesInput || (isFetching && !data));
  const ranked = useMemo(() => rankGroups(groupsData, normalizedTerm), [groupsData, normalizedTerm]);
  const first = ranked[0]?.items[0];
  const best = !scope && first?.title.toLowerCase() === normalizedTerm.toLowerCase() ? first : null;
  const visible = best
    ? rankGroups(
        ranked.map((group) => ({ ...group, items: group.items.filter((item) => item !== best) })),
        normalizedTerm,
      )
    : ranked.filter((group) => !scope || group.key === scope);
  const flatResults = [...(best ? [best] : []), ...visible.flatMap((group) => group.items)];
  const target = flatResults[0];
  useEffect(() => {
    if (committedTerm.length < 2 || !resultMatchesInput || isFetching || searchFailed || activeLabels.length === 0) {
      return;
    }

    const resultCount = flatResults.length;
    const searchKey = `${committedTerm}|${activeLabels.join(",")}|${resultCount}`;
    if (lastTrackedSearchKey.current === searchKey) {
      return;
    }

    lastTrackedSearchKey.current = searchKey;
    trackInteraction({
      hostType: "search",
      kind: "searchQuery",
      meta: {
        query: committedTerm,
        resultCount,
        scopes: activeLabels,
        source: "globalSearch",
      },
    });
  }, [committedTerm, flatResults.length, isFetching, resultMatchesInput, activeLabels, searchFailed]);

  const handleSelect = (item: SearchGroup["items"][number], rank: number) => {
    trackInteraction({
      hostType: item.hostType,
      hostId: item.id,
      kind: "searchSelect",
      meta: {
        query: committedTerm,
        rank,
        source: "globalSearch",
      },
    });
    dismiss();
    navigate(item.route);
  };
  function chooseScope(key: GlobalSearchEntityType | null) {
    setScope(key);
    input.current?.focus();
  }
  function move(event: React.KeyboardEvent<HTMLDialogElement>) {
    if (event.nativeEvent.isComposing) return;
    if (event.key === "Escape") {
      event.preventDefault();
      dismiss();
      return;
    }
    if (!target || isWaiting || searchFailed) return;
    const cards = Array.from(event.currentTarget.querySelectorAll<HTMLButtonElement>("[data-card]"));
    if (event.target === input.current || tabBar.current?.contains(event.target as Node)) {
      if (event.key === "Enter" && event.target === input.current) {
        event.preventDefault();
        cards[0]?.click();
      }
      if (event.key === "ArrowDown") {
        event.preventDefault();
        cards[0]?.focus();
      }
      return;
    }
    const current = event.target as HTMLButtonElement;
    const index = cards.indexOf(current);
    if (index < 0 || !event.key.startsWith("Arrow")) return;
    event.preventDefault();
    if (event.key === "ArrowLeft" || event.key === "ArrowRight") {
      cards[index + (event.key === "ArrowLeft" ? -1 : 1)]?.focus();
      return;
    }
    const up = event.key === "ArrowUp";
    const row = up ? cards.slice(0, index).reverse() : cards.slice(index + 1);
    const next = row.find((card) => card.offsetTop !== current.offsetTop);
    if (!next) {
      if (up) input.current?.focus();
      return;
    }
    const distance = (card: HTMLElement) =>
      Math.abs(card.getBoundingClientRect().left - current.getBoundingClientRect().left);
    row
      .filter((card) => card.offsetTop === next.offsetTop)
      .sort((a, b) => distance(a) - distance(b))[0]
      .focus();
  }
  function card(group: SearchGroup, item: Result, featured = false) {
    const Icon = group.icon;
    const src = thumbnail(group.key, item.id);
    const shape =
      group.key === "performer"
        ? "aspect-[2/3]"
        : group.key === "group"
          ? "aspect-[3/4]"
          : group.key === "video" || group.key === "studio"
            ? "aspect-video"
            : "aspect-square";
    return (
      <button
        type="button"
        data-card=""
        key={item.id}
        onClick={() => handleSelect(item, flatResults.indexOf(item) + 1)}
        className={`group flex shrink-0 gap-2 rounded-xl border p-1.5 text-left hover:border-accent focus-visible:outline-2 focus-visible:outline-accent ${item === target ? "border-accent/70 bg-accent/10" : "border-transparent hover:bg-input"} ${featured ? "w-full items-center gap-4 p-3" : group.key === "tag" ? "items-center bg-input px-3" : "flex-col " + (scope ? "w-full" : shape === "aspect-video" ? "w-52 md:w-60" : "w-36")}`}
      >
        <span
          className={`relative flex shrink-0 items-center justify-center overflow-hidden rounded-lg bg-black/20 text-muted ${group.key === "tag" ? "size-6" : featured ? (group.key === "performer" ? shape + " h-24 md:h-36" : "size-24 md:size-32") : shape + " w-full"}`}
        >
          <Icon className="size-5" />
          {src && (
            <img
              alt=""
              loading="lazy"
              src={src}
              onError={(e) => (e.currentTarget.hidden = true)}
              className={`absolute inset-0 size-full bg-input ${group.key === "studio" ? "object-contain p-2" : "object-cover"}`}
            />
          )}
        </span>
        <span className="min-w-0 max-w-full flex-1">
          {!featured && <span className="sr-only">{group.key} </span>}
          {featured && (
            <span className="mb-1 flex items-center gap-1 text-xs capitalize text-accent">
              <Icon className="size-4" />
              {group.key}
            </span>
          )}
          <span className={`block truncate font-semibold ${featured ? "text-lg md:text-2xl" : "text-sm"}`}>
            {item.title}
          </span>
          {item.subtitle && <span className="mt-1 block truncate text-xs text-secondary">{item.subtitle}</span>}
        </span>
        {featured && (
          <span className="mr-3 hidden items-center gap-2 text-sm text-secondary md:flex">
            Open <CornerDownLeft className="size-4" />
          </span>
        )}
      </button>
    );
  }
  return (
    <dialog
      ref={dialog}
      aria-modal="true"
      aria-label="Global search"
      onCancel={dismiss}
      onKeyDown={move}
      onClick={(e) => {
        if (e.target === e.currentTarget) dismiss();
      }}
      className="fixed inset-0 m-auto h-dvh max-h-none w-screen max-w-none overflow-hidden bg-surface p-0 text-foreground shadow-2xl backdrop:bg-black/70 backdrop:backdrop-blur-sm md:h-[86dvh] md:w-[88vw] md:max-w-6xl md:rounded-2xl md:border md:border-border"
    >
      <div className="flex h-full flex-col">
        <div className="flex items-center gap-3 pl-5 pr-16 py-4">
          <Search className="size-5 text-muted" />
          <input
            ref={input}
            type="search"
            aria-label="Search all..."
            placeholder="Search all..."
            value={term}
            onChange={(e) => setTerm(e.target.value)}
            className="min-w-0 flex-1 bg-transparent text-lg border-b border-transparent focus-visible:border-secondary/60 focus-visible:outline-hidden md:text-xl"
          />
        </div>
        <div
          role="tablist"
          ref={tabBar}
          aria-label="Search categories"
          className="flex shrink-0 gap-2 overflow-x-auto border-b border-border px-4"
        >
          {categories.map((key, index) => (
            <button
              type="button"
              key={key ?? "all"}
              role="tab"
              id={panelId + "-" + (key ?? "all")}
              aria-controls={panelId}
              aria-selected={scope === key}
              tabIndex={scope === key ? 0 : -1}
              onKeyDown={(e) => moveTab(e, index)}
              onClick={() => setScope(key)}
              className="border-b-2 border-transparent px-3 py-2 text-sm font-medium text-secondary hover:text-foreground aria-selected:border-accent aria-selected:text-accent focus-visible:-outline-offset-2 focus-visible:outline-accent"
            >
              {key ? SEARCH_PRESENTATIONS[key].label : "All"}
            </button>
          ))}
        </div>
        <div
          role="tabpanel"
          id={panelId}
          aria-labelledby={panelId + "-" + (scope ?? "all")}
          className="flex-1 space-y-4 overflow-y-auto overscroll-contain p-4 md:px-6"
        >
          <div role="status" className="sr-only">
            {isWaiting
              ? "Searching"
              : searchFailed
                ? "Search failed"
                : target
                  ? `Showing ${flatResults.length} results. Enter opens ${target.title}, ${target.hostType}`
                  : normalizedTerm.length >= 2
                    ? "No results"
                    : ""}
          </div>
          {searchableLabels.length === 0 ? (
            <div className="px-4 py-6 text-sm text-secondary">
              No searchable libraries are available for this account.
            </div>
          ) : normalizedTerm.length < 2 ? (
            <div className="px-4 py-6 text-sm text-secondary">
              Type at least 2 characters to search {activeLabels.join(", ")}.
            </div>
          ) : isWaiting ? (
            <div className="flex items-center gap-2 px-4 py-6 text-sm text-secondary">
              <Loader2 className="h-4 w-4 animate-spin" /> Searching...
            </div>
          ) : searchFailed ? (
            <div role="alert" className="space-y-2 px-4 py-5 text-sm">
              <p className="font-medium text-foreground">Search could not be completed.</p>
              <p className="text-secondary">
                {serverAvailability === "available"
                  ? scope
                    ? "Search failed for " + SEARCH_PRESENTATIONS[scope].label + "."
                    : "Cove could not load any searchable library."
                  : SERVER_UNAVAILABLE_DETAIL}
              </p>
              <button
                type="button"
                onClick={() => void refetch()}
                className="rounded-md border border-border px-2.5 py-1 text-xs font-semibold text-foreground hover:border-accent hover:text-accent"
              >
                Try again
              </button>
            </div>
          ) : (
            <div key={scope + normalizedTerm}>
              {failedLabels.length > 0 ? (
                <div className="border-b border-border px-3 py-2 text-xs text-amber-300">
                  Search failed for {failedLabels.join(", ")}.
                </div>
              ) : null}
              {!target ? (
                <div className="px-4 py-6 text-sm text-secondary">
                  {failedLabels.length > 0 ? (
                    <>No results found in the searches that completed for &ldquo;{normalizedTerm}&rdquo;.</>
                  ) : (
                    <>No results found for &ldquo;{normalizedTerm}&rdquo;.</>
                  )}
                </div>
              ) : (
                <>
                  {best && (
                    <section>
                      <h2 className="mb-2 font-semibold">Best match</h2>
                      {card(ranked[0], best, true)}
                    </section>
                  )}
                  {visible.map((group) => {
                    const items = group.items;
                    return (
                      <section key={group.key} className="mt-4">
                        <div className="flex items-center gap-2">
                          <group.icon className="size-4 text-secondary" />
                          <h2 className="mr-auto font-semibold">{group.label}</h2>
                          {scope ? (
                            items.length === limit && <span className="text-xs text-muted">First {limit} matches</span>
                          ) : (
                            <>
                              <button
                                type="button"
                                className="px-2 py-1 text-sm text-accent"
                                onClick={() => chooseScope(group.key)}
                              >
                                Expand {group.label.toLowerCase()}
                              </button>
                              {items.length > 1 &&
                                [-1, 1].map((dir) => (
                                  <button
                                    type="button"
                                    key={dir}
                                    aria-label={(dir < 0 ? "Previous " : "Next ") + group.label}
                                    className="rounded border border-border p-1 hover:border-accent"
                                    onClick={(e) => {
                                      const track = e.currentTarget.parentElement?.nextElementSibling;
                                      track?.scrollBy({ left: dir * track.clientWidth * 0.85 });
                                    }}
                                  >
                                    {dir < 0 ? <ChevronLeft className="size-4" /> : <ChevronRight className="size-4" />}
                                  </button>
                                ))}
                            </>
                          )}
                        </div>
                        <div
                          className={
                            scope
                              ? "grid grid-cols-2 gap-2 py-2 sm:grid-cols-3 lg:grid-cols-4"
                              : "flex gap-2 overflow-x-auto p-1"
                          }
                        >
                          {items.map((item) => card(group, item))}
                        </div>
                      </section>
                    );
                  })}
                </>
              )}
            </div>
          )}
        </div>
        <button
          type="button"
          aria-label="Close search"
          onClick={dismiss}
          className="absolute right-4 top-3 rounded-lg p-2 text-secondary hover:bg-input"
        >
          <X className="size-5" />
        </button>
        <div className="hidden gap-6 border-t border-border px-6 py-3 text-xs text-secondary md:flex">
          <span>↓ Focus results</span>
          <span>← ↑ ↓ → Navigate</span>
          <span>Enter Open</span>
          <span className="ml-auto">Esc Close</span>
        </div>
      </div>
    </dialog>
  );
}
