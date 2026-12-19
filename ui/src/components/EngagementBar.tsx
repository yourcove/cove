import { Fragment, type ReactNode } from "react";
import { Heart, Star } from "lucide-react";
import type { EngagementBarProps } from "./MediaDetailLayout/types";
import { BookmarkButton } from "./BookmarkButton";
import { useCanBookmark, type BookmarkHostRef } from "../state/bookmarkStates";

function EngagementBookmark({ hostType, hostId }: BookmarkHostRef) {
  const canBookmark = useCanBookmark();
  return canBookmark ? (
    <BookmarkButton
      hostType={hostType}
      hostId={hostId}
      compact
      className="h-auto min-h-9 w-auto min-w-9 rounded-full px-2.5 py-1 sm:min-h-0 sm:min-w-0"
    />
  ) : null;
}

export function EngagementBar({
  primaryContent,
  bookmarkHost,
  actions,
  rating,
  favorite,
  favoritePending,
  ratingReadOnly,
  onFavoriteChange,
  onRatingChange,
  additionalMetrics = [],
  className,
}: EngagementBarProps & { actions?: ReactNode }) {
  const favoriteTitle = favorite ? "Remove favorite" : "Favorite";
  const favoriteAction =
    typeof favorite === "boolean" ? (
      onFavoriteChange ? (
        <button
          type="button"
          aria-pressed={favorite}
          aria-label={favoriteTitle}
          title={favoriteTitle}
          disabled={favoritePending}
          onClick={() => onFavoriteChange(!favorite)}
          className={`inline-flex min-h-9 min-w-9 items-center justify-center gap-1.5 rounded-full border px-2.5 py-1 text-xs font-medium transition hover:border-accent hover:text-foreground disabled:cursor-not-allowed disabled:opacity-60 sm:min-h-0 sm:min-w-0 sm:justify-start ${favorite ? "border-accent/60 bg-accent/10 text-foreground" : "border-border text-secondary"}`}
        >
          <Heart className={["h-3.5 w-3.5", favorite ? "fill-current text-red-300" : "text-muted"].join(" ")} />
        </button>
      ) : (
        <span
          aria-label={favorite ? "Favorite" : "Not favorite"}
          title={favorite ? "Favorite" : "Not favorite"}
          className={`inline-flex min-h-9 min-w-9 items-center justify-center gap-1.5 rounded-full border px-2.5 py-1 text-xs font-medium sm:min-h-0 sm:min-w-0 sm:justify-start ${favorite ? "border-accent/60 bg-accent/10 text-foreground" : "border-border text-secondary"}`}
        >
          <Heart className={["h-3.5 w-3.5", favorite ? "fill-current text-red-300" : "text-muted"].join(" ")} />
        </span>
      )
    ) : null;

  const personalActions = (
    <>
      {favoriteAction}
      {bookmarkHost ? <EngagementBookmark {...bookmarkHost} /> : null}
    </>
  );
  return (
    <div className={["flex flex-wrap items-center gap-2 text-sm text-secondary", className].filter(Boolean).join(" ")}>
      {primaryContent ? (
        <div className="shrink-0">{primaryContent}</div>
      ) : typeof rating === "number" ? (
        <div className="flex shrink-0 items-center gap-2">
          <span className="inline-flex items-center gap-1 rounded-full border border-border px-3 py-1 text-xs font-medium text-foreground">
            <Star className="h-3.5 w-3.5 text-amber-300" />
            Rating {rating}
          </span>
          {onRatingChange && !ratingReadOnly ? (
            <button
              type="button"
              onClick={() => onRatingChange(rating)}
              className="rounded-full border border-border px-3 py-1 text-xs font-medium text-secondary transition hover:border-accent hover:text-foreground"
            >
              Keep {rating}
            </button>
          ) : null}
        </div>
      ) : null}

      <div className="flex min-w-0 max-w-full flex-[1_1_max-content] flex-wrap items-center gap-2">
        <div className="flex w-max max-w-full flex-wrap items-center gap-2 empty:hidden">
          {additionalMetrics.map((metric) => {
            const baseClass = [
              "inline-flex min-h-9 items-center gap-1.5 rounded-full border px-2.5 py-1 text-xs font-medium transition sm:min-h-0",
              metric.active ? "border-accent/60 bg-accent/10 text-foreground" : "border-border text-secondary",
              metric.onClick ? "cursor-pointer hover:border-accent hover:text-foreground" : "",
            ]
              .filter(Boolean)
              .join(" ");
            const showLabel = !metric.icon;
            const tooltip = metric.title ?? metric.label;
            const content = (
              <>
                {metric.icon ? <span className="inline-flex items-center text-muted">{metric.icon}</span> : null}
                {showLabel ? <span className="text-muted">{metric.label}</span> : null}
                <span className="text-foreground">{metric.value}</span>
              </>
            );
            const metricNode = metric.onClick ? (
              <button
                key={metric.label}
                type="button"
                onClick={metric.onClick}
                title={tooltip}
                aria-label={metric.label}
                className={baseClass}
              >
                {content}
              </button>
            ) : (
              <span key={metric.label} title={tooltip} aria-label={metric.label} className={baseClass}>
                {content}
              </span>
            );
            return (
              <Fragment key={metric.label}>
                {metricNode}
                {metric.label === "Likes" ? personalActions : null}
              </Fragment>
            );
          })}
          {!additionalMetrics.some((metric) => metric.label === "Likes") ? personalActions : null}
        </div>
        {actions ? (
          <div className="ml-auto flex w-max max-w-full flex-wrap items-center justify-end gap-1 empty:hidden">
            {actions}
          </div>
        ) : null}
      </div>
    </div>
  );
}
