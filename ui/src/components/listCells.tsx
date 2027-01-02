import type { Tag, EntityEngagement } from "../api/types";
import type { Route } from "../router/location";
import { createNestedRouteLinkProps } from "./cardNavigation";
import { TagBadge, RatingBadge } from "./shared";
type Navigate = (route: Route) => void;
const MAX_INLINE_PERFORMERS = 3;
const MAX_INLINE_TAGS = 4;

function stopRowClick(event: { stopPropagation: () => void }) {
  event.stopPropagation();
}

/** A link inside a clickable row: it opens its route without also opening the row. */
export function InlineRouteLink({
  label,
  route,
  onNavigate,
  className,
}: {
  label: string;
  route: Route;
  onNavigate: (route: Route) => void;
  className?: string;
}) {
  return (
    <a
      {...createNestedRouteLinkProps<HTMLAnchorElement>(route, () => onNavigate(route))}
      className={`inline-block max-w-full truncate align-bottom text-left text-secondary transition-colors hover:text-accent ${className ?? ""}`}
      title={label}
    >
      {label}
    </a>
  );
}

function OverflowCount({ count }: { count: number }) {
  if (count <= 0) return null;
  return <span className="text-xs text-muted">+{count}</span>;
}

export function renderListStudio(studioId: number | undefined, studioName: string | undefined, onNavigate: Navigate) {
  if (!studioName) return null;
  if (studioId == null)
    return (
      <span className="block truncate" title={studioName}>
        {studioName}
      </span>
    );
  return <InlineRouteLink label={studioName} route={{ page: "studio", id: studioId }} onNavigate={onNavigate} />;
}
export function renderListPerformers(
  performers: readonly { id: number; name: string }[] | undefined,
  onNavigate: Navigate,
) {
  if (!performers?.length) return null;
  const shown = performers.slice(0, MAX_INLINE_PERFORMERS);
  return (
    <span className="flex flex-wrap items-center gap-x-1.5 gap-y-0.5">
      {shown.map((performer, index) => (
        <span key={performer.id} className="inline-flex max-w-full items-center">
          <InlineRouteLink
            label={performer.name}
            route={{ page: "performer", id: performer.id }}
            onNavigate={onNavigate}
          />
          {index < shown.length - 1 ? <span className="text-muted">,</span> : null}
        </span>
      ))}
      <OverflowCount count={performers.length - shown.length} />
    </span>
  );
}
export function renderListTags(tags: readonly Tag[], onNavigate: Navigate) {
  if (tags.length === 0) return null;
  const shown = tags.slice(0, MAX_INLINE_TAGS);
  return (
    <span className="flex flex-wrap items-center gap-1 whitespace-normal wrap-anywhere" onClick={stopRowClick}>
      {shown.map((tag) => (
        <TagBadge
          key={tag.id}
          name={tag.name}
          tag={tag}
          route={{ page: "tag", id: tag.id }}
          onClick={() => onNavigate({ page: "tag", id: tag.id })}
        />
      ))}
      <OverflowCount count={tags.length - shown.length} />
    </span>
  );
}
export function renderListRating(engagement?: EntityEngagement) {
  return engagement?.rating ? (
    <span className="inline-flex justify-center">
      <RatingBadge rating={engagement.rating} />
    </span>
  ) : null;
}
export function ListTitle({ title }: { title: string }) {
  return (
    <button
      data-result-open
      type="button"
      className="block w-full truncate text-left text-sm font-medium text-foreground transition-colors hover:text-accent"
      title={title}
    >
      {title}
    </button>
  );
}
