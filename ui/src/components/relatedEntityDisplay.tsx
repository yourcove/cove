import { Film, Headphones, SquareDashed, Users, type LucideIcon } from "lucide-react";
import type { RelatedEntityType } from "./filterCriteriaTypes";

const RELATED_ENTITY_NOUNS: Partial<Record<RelatedEntityType, string>> = {
  performers: "performer",
  videos: "video",
  audios: "audio",
  segments: "segment",
};

/** The singular noun for the items a related criterion matches, such as "performer"; undefined for other types. */
export function relatedEntityNoun(entityType: RelatedEntityType | undefined): string | undefined {
  return entityType ? RELATED_ENTITY_NOUNS[entityType] : undefined;
}

/** The icon for the items a related criterion matches; videos and unknown types use the film icon. */
export function relatedEntityIcon(entityType: RelatedEntityType | undefined): LucideIcon {
  if (entityType === "performers") return Users;
  if (entityType === "audios") return Headphones;
  if (entityType === "segments") return SquareDashed;
  return Film;
}

/** Renders the icon for the items a related criterion matches. */
export function RelatedEntityIcon({
  entityType,
  className,
}: {
  entityType: RelatedEntityType | undefined;
  className?: string;
}) {
  if (entityType === "performers") return <Users className={className} />;
  if (entityType === "audios") return <Headphones className={className} />;
  if (entityType === "segments") return <SquareDashed className={className} />;
  return <Film className={className} />;
}
