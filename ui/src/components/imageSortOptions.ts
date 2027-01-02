import { activitySorts, type ListSortOption } from "./listSortOptions";
export const IMAGE_SORT_OPTIONS: ListSortOption[] = [
  { value: "updated_at", label: "Updated At" },
  { value: "created_at", label: "Created At" },
  { value: "date", label: "Date" },
  { value: "file_mod_time", label: "File Modification Time" },
  { value: "file_size", label: "File Size" },
  { value: "resolution", label: "Resolution" },
  { value: "path", label: "Path" },
  { value: "title", label: "Title" },
  activitySorts.rating,
  activitySorts.lastRated,
  activitySorts.lastFavorited,
  activitySorts.likes,
  { value: "performer_count", label: "Performer Count" },
  { value: "face_count", label: "Face Count" },
  { value: "tag_count", label: "Tag Count" },
  { value: "random", label: "Random" },
];

export { IMAGE_MULTI_SORT_KEYS } from "./entityMultiSortKeys";
