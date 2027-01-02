import { activitySorts } from "./listSortOptions";
export const GALLERY_SORT_OPTIONS = [
  { value: "updated_at", label: "Updated At" },
  { value: "created_at", label: "Created At" },
  { value: "date", label: "Date" },
  { value: "studio", label: "Studio" },
  { value: "file_mod_time", label: "File Modification Time" },
  { value: "file_count", label: "File Count" },
  { value: "path", label: "Path" },
  { value: "title", label: "Title" },
  { value: "code", label: "Studio Code" },
  { value: "photographer", label: "Photographer" },
  { value: "organized", label: "Organized" },
  activitySorts.rating,
  activitySorts.lastRated,
  activitySorts.lastFavorited,
  activitySorts.likes,
  activitySorts.lastLiked,
  { value: "image_count", label: "Image Count" },
  { value: "video_count", label: "Video Count" },
  { value: "performer_count", label: "Performer Count" },
  { value: "tag_count", label: "Tag Count" },
  { value: "typical_resolution", label: "Typical Resolution" },
  { value: "random", label: "Random" },
];

export { GALLERY_MULTI_SORT_KEYS } from "./entityMultiSortKeys";
