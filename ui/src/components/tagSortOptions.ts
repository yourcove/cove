import { activitySorts, type ListSortOption } from "./listSortOptions";
export { TAG_MULTI_SORT_KEYS } from "./entityMultiSortKeys";

export const TAG_SORT_OPTIONS: ListSortOption[] = [
  { value: "name", label: "Name" },
  activitySorts.rating,
  activitySorts.lastRated,
  activitySorts.lastFavorited,
  { value: "tag_group", label: "Tag Group" },
  { value: "video_count", label: "Video Count" },
  { value: "gallery_count", label: "Gallery Count" },
  { value: "group_count", label: "Group Count" },
  { value: "image_count", label: "Image Count" },
  { value: "performer_count", label: "Performer Count" },
  { value: "studio_count", label: "Studio Count" },
  { value: "latest_video_date", label: "Latest Video Date" },
  { value: "total_file_size", label: "Total File Size" },
  { value: "random", label: "Random" },
  { value: "created_at", label: "Created At" },
  { value: "updated_at", label: "Updated At" },
];
