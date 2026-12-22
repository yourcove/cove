import { useCallback } from "react";
import type { Audio, FindFilter, Image, PaginatedResponse, TextDocument, Video } from "../api/types";
import { images } from "../api/client";
import { canReadEntity } from "../auth/visibility";
import { useAuth } from "../auth/AuthContext";
import { useOptionalAppConfig } from "../state/AppConfigContext";
import { getImageDisplayTitle } from "../utils/imageDisplay";
import { usePaginatedImageLightbox } from "../hooks/usePaginatedImageLightbox";
import { useAudioQueueNavigation } from "../hooks/useAudioQueueNavigation";
import { useTextQueueNavigation } from "../hooks/useTextQueueNavigation";
import { useVideoQueueNavigation } from "../hooks/useVideoQueueNavigation";
import { Lightbox, type LightboxImage } from "./Lightbox";
import { RelatedEntityListView, type RelatedEntityListViewProps } from "./RelatedEntityListView";

interface ContextualListProps<TItem extends { id: number }> {
  items: TItem[];
  filter: FindFilter;
  totalCount: number;
  queryPage: (filter: FindFilter) => Promise<PaginatedResponse<TItem>>;
  onNavigate: (route: any) => void;
}

type ContextualVideoListViewProps = ContextualListProps<Video> &
  Omit<RelatedEntityListViewProps<Video>, "entityType" | "items" | "onNavigate">;

export function ContextualVideoListView({
  items,
  filter,
  totalCount,
  queryPage,
  onNavigate,
  ...listProps
}: ContextualVideoListViewProps) {
  const { navigateFromList } = useVideoQueueNavigation({
    items,
    filter,
    totalCount,
    infinitePageSize: listProps.infinitePageSize,
    queryPage,
    onNavigate,
  });
  return <RelatedEntityListView entityType="videos" items={items} onNavigate={navigateFromList} {...listProps} />;
}

type ContextualAudioListViewProps = ContextualListProps<Audio> &
  Omit<RelatedEntityListViewProps<Audio>, "entityType" | "items" | "onNavigate">;

export function ContextualAudioListView({
  items,
  filter,
  totalCount,
  queryPage,
  onNavigate,
  ...listProps
}: ContextualAudioListViewProps) {
  const { navigateFromList } = useAudioQueueNavigation({
    items,
    filter,
    totalCount,
    infinitePageSize: listProps.infinitePageSize,
    queryPage,
    onNavigate,
  });
  return <RelatedEntityListView entityType="audios" items={items} onNavigate={navigateFromList} {...listProps} />;
}

type ContextualTextListViewProps = ContextualListProps<TextDocument> &
  Omit<RelatedEntityListViewProps<TextDocument>, "entityType" | "items" | "onNavigate">;

export function ContextualTextListView({
  items,
  filter,
  totalCount,
  queryPage,
  onNavigate,
  ...listProps
}: ContextualTextListViewProps) {
  const { navigateFromList } = useTextQueueNavigation({
    items,
    filter,
    totalCount,
    infinitePageSize: listProps.infinitePageSize,
    queryPage,
    onNavigate,
  });
  return <RelatedEntityListView entityType="texts" items={items} onNavigate={navigateFromList} {...listProps} />;
}

type ContextualImageListViewProps = ContextualListProps<Image> &
  Omit<
    RelatedEntityListViewProps<Image>,
    "entityType" | "items" | "onNavigate" | "onImagePreview" | "onImageDetails"
  > & {
    interactionSource: string;
    interactionMeta?: Record<string, unknown>;
    // Extends the underlying infinite list so the lightbox can navigate past its loaded results.
    fetchMoreImages?: () => Promise<Image[]>;
  };

export function ContextualImageListView({
  items,
  filter,
  totalCount,
  queryPage,
  onNavigate,
  interactionSource,
  interactionMeta,
  fetchMoreImages,
  ...listProps
}: ContextualImageListViewProps) {
  const appConfig = useOptionalAppConfig();
  const { hasPermission, user } = useAuth();
  const canEngage = canReadEntity("image", hasPermission) && (user?.kind === "user" || user?.kind === "system");
  const toLightboxImage = useCallback(
    (image: Image): LightboxImage => ({
      id: image.id,
      src: images.imageUrl(image.id),
      title: getImageDisplayTitle(image),
      interactionSource,
      interactionMeta,
      references: image,
    }),
    [interactionMeta, interactionSource],
  );
  const lightbox = usePaginatedImageLightbox({
    items,
    filter,
    totalCount,
    infinitePageSize: listProps.infinitePageSize,
    queryPage,
    toLightboxImage,
    fetchMoreItems: fetchMoreImages,
  });

  return (
    <>
      <RelatedEntityListView
        entityType="images"
        items={items}
        onNavigate={onNavigate}
        onImagePreview={(image) => lightbox.openImage(image.id)}
        onImageDetails={(image) => onNavigate({ page: "image", id: image.id })}
        {...listProps}
      />
      {lightbox.lightboxProps.open ? (
        <Lightbox
          {...lightbox.lightboxProps}
          slideshowDelay={appConfig?.config?.ui.slideshowDelay}
          canEngage={canEngage}
        />
      ) : null}
    </>
  );
}
