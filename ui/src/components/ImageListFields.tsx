import { InlineRouteLink } from "./listCells";
import { createNestedRouteLinkProps } from "./cardNavigation";
import { imagePreviewShortcut } from "../keyboard/resultNavigation";
import type { Route } from "../router/location";
import { Heart } from "lucide-react";
import type { EntityEngagement, Image } from "../api/types";

import { listTitleClass } from "./listRowStyles";
import { formatFileSize } from "./shared";

type Navigate = (route: Route) => void;

export function imageListMetadata(image: Image, onNavigate: Navigate) {
  const file = image.files[0];
  const dimensions = file && file.width > 0 && file.height > 0 ? `${file.width} × ${file.height}` : undefined;
  const format = file?.format?.toUpperCase();
  const size = file?.size != null ? formatFileSize(file.size) : undefined;
  const galleries = image.galleries.length
    ? image.galleries.map((g) => ({
        id: g.id,
        name: g.title || `Gallery ${g.id}`,
      }))
    : image.galleryIds.map((id) => ({ id, name: `Gallery ${id}` }));

  return {
    Dimensions: dimensions,
    File: file ? (
      <span className="flex gap-x-2 @min-[1100px]:flex-col">
        <span>{format}</span>
        <span className="text-muted">{size}</span>
      </span>
    ) : null,
    Galleries: galleries.length ? (
      <span className="flex min-w-0 flex-wrap gap-x-1.5 gap-y-0.5">
        {galleries.map(({ id, name }) => (
          <InlineRouteLink key={id} route={{ page: "gallery", id }} label={name} onNavigate={onNavigate} />
        ))}
      </span>
    ) : image.galleryCount ? (
      image.galleryCount === 1 ? (
        "1 gallery"
      ) : (
        image.galleryCount + " galleries"
      )
    ) : null,
  };
}
export function ImageListTitle({
  image,
  title,
  subtitle,
  engagement,
  showDetails,
  onNavigate,
  selecting,
  onPreview,
}: {
  image: Image;
  title: string;
  subtitle: string;
  engagement?: EntityEngagement;
  showDetails: boolean;
  onNavigate: Navigate;
  selecting?: boolean;
  onPreview?: () => void;
}) {
  const route = { page: "image", id: image.id } as const;
  const titleProps = {
    "data-result-open": true,
    title,
    className: `${listTitleClass} text-left hover:text-accent`,
  };
  return (
    <div className="min-w-0 text-xs">
      <div className="flex items-center gap-1.5">
        {selecting ? (
          <button type="button" {...titleProps}>
            {title}
          </button>
        ) : (
          <a
            {...titleProps}
            {...imagePreviewShortcut(onPreview)}
            {...createNestedRouteLinkProps<HTMLAnchorElement>(route, () => onNavigate(route))}
          >
            {title}
          </a>
        )}
        {engagement?.isFavorite && (
          <Heart aria-label="Favorite" className="size-3.5 shrink-0 fill-red-400 text-red-400" />
        )}
        {image.organized && <span className="hidden text-[10px] text-emerald-400 @min-[480px]:inline">Organized</span>}
      </div>
      {subtitle && (
        <div className="mt-0.5 truncate" title={subtitle}>
          {subtitle}
        </div>
      )}
      {showDetails && image.details && (
        <div className="mt-0.5 truncate text-muted" title={image.details}>
          {image.details}
        </div>
      )}
    </div>
  );
}
