import { useMutation, useQueryClient } from "@tanstack/react-query";
import { audios, galleries, groups, images, performers, studios, tags, texts, videos } from "../api/client";
import type {
  BulkAudioUpdate,
  BulkGalleryUpdate,
  BulkGroupUpdate,
  BulkImageUpdate,
  BulkPerformerUpdate,
  BulkStudioUpdate,
  BulkTagUpdate,
  BulkTextUpdate,
  BulkVideoUpdate,
  CustomFieldEntityType,
} from "../api/types";
import {
  AUDIO_BULK_FIELDS,
  BulkEditDialog,
  GALLERY_BULK_FIELDS,
  GROUP_BULK_FIELDS,
  IMAGE_BULK_FIELDS,
  PERFORMER_BULK_FIELDS,
  STUDIO_BULK_FIELDS,
  TAG_BULK_FIELDS,
  TEXT_BULK_FIELDS,
  VIDEO_BULK_FIELDS,
  type BulkEditField,
} from "./BulkEditDialog";

/** The bulk edit fields each entity's list page offers. */
export const BULK_EDIT_FIELDS = {
  videos: VIDEO_BULK_FIELDS,
  images: IMAGE_BULK_FIELDS,
  galleries: GALLERY_BULK_FIELDS,
  performers: PERFORMER_BULK_FIELDS,
  groups: GROUP_BULK_FIELDS,
  studios: STUDIO_BULK_FIELDS,
  tags: TAG_BULK_FIELDS,
  audios: AUDIO_BULK_FIELDS,
  texts: TEXT_BULK_FIELDS,
} satisfies Record<string, BulkEditField[]>;

export type BulkEditEntityType = keyof typeof BULK_EDIT_FIELDS;

/**
 * Entities whose bulk endpoint accepts custom field values. Only these get the Custom fields section in the
 * bulk edit dialog; the others stay without it until their bulk DTOs gain `customFields` and `customFieldMode`.
 */
const BULK_CUSTOM_FIELD_ENTITY_TYPES: Partial<Record<BulkEditEntityType, CustomFieldEntityType>> = {
  videos: "video",
  performers: "performer",
};

type BulkUpdatePayloadByEntity = {
  videos: BulkVideoUpdate;
  images: BulkImageUpdate;
  galleries: BulkGalleryUpdate;
  performers: BulkPerformerUpdate;
  groups: BulkGroupUpdate;
  studios: BulkStudioUpdate;
  tags: BulkTagUpdate;
  audios: BulkAudioUpdate;
  texts: BulkTextUpdate;
};
type BulkUpdatePayload = BulkUpdatePayloadByEntity[BulkEditEntityType];

function runBulkUpdate(entityType: BulkEditEntityType, payload: BulkUpdatePayload) {
  switch (entityType) {
    case "videos":
      return videos.bulkUpdate(payload as BulkVideoUpdate);
    case "images":
      return images.bulkUpdate(payload as BulkImageUpdate);
    case "galleries":
      return galleries.bulkUpdate(payload as BulkGalleryUpdate);
    case "performers":
      return performers.bulkUpdate(payload as BulkPerformerUpdate);
    case "groups":
      return groups.bulkUpdate(payload as BulkGroupUpdate);
    case "studios":
      return studios.bulkUpdate(payload as BulkStudioUpdate);
    case "tags":
      return tags.bulkUpdate(payload as BulkTagUpdate);
    case "audios":
      return audios.bulkUpdate(payload as BulkAudioUpdate);
    case "texts":
      return texts.bulkUpdate(payload as BulkTextUpdate);
  }
}

export function bulkEditTitle(entityType: BulkEditEntityType) {
  return `Edit ${entityType.charAt(0).toUpperCase()}${entityType.slice(1)}`;
}

interface Props {
  entityType: BulkEditEntityType;
  ids: number[];
  onClose: () => void;
  /** Runs after the update is saved and every cached query has been marked stale. */
  onSaved: () => void;
}

/**
 * The bulk edit dialog for one entity type, wired to that type's bulk update endpoint. List pages open it
 * from their selection bar; pages that list several types (a group's items) open it once per type.
 */
export function BulkEditEntityDialog({ entityType, ids, onClose, onSaved }: Props) {
  const queryClient = useQueryClient();
  const bulkEditMut = useMutation<void, Error, Record<string, unknown>>({
    mutationFn: async (values) => {
      await runBulkUpdate(entityType, { ids, ...values } as BulkUpdatePayload);
    },
    onSuccess: () => {
      queryClient.invalidateQueries();
      onSaved();
    },
  });

  return (
    <BulkEditDialog
      open
      onClose={onClose}
      title={bulkEditTitle(entityType)}
      selectedCount={ids.length}
      fields={BULK_EDIT_FIELDS[entityType]}
      customFieldEntityType={BULK_CUSTOM_FIELD_ENTITY_TYPES[entityType]}
      onApply={(values) => bulkEditMut.mutate(values)}
      isPending={bulkEditMut.isPending}
    />
  );
}
