import { activitySorts, type ListSortOption } from "./listSortOptions";
export const PERFORMER_SORT_OPTIONS: ListSortOption[] = [
  { value: "name", label: "Name" },
  activitySorts.rating,
  activitySorts.lastRated,
  { value: "video_count", label: "Video Count" },
  { value: "audio_count", label: "Audio Count" },
  { value: "text_count", label: "Text Count" },
  { value: "image_count", label: "Image Count" },
  { value: "gallery_count", label: "Gallery Count" },
  { value: "face_count", label: "Face Count" },
  { value: "latest_video_date", label: "Latest Video Date" },
  { value: "total_file_size", label: "Total File Size" },
  { value: "tag_count", label: "Tag Count" },
  { value: "career_length", label: "Career Length" },
  activitySorts.lastLiked,
  activitySorts.lastPlayed,
  { value: "measurements", label: "Measurements" },
  activitySorts.likes,
  activitySorts.playCount,
  { value: "birthdate", label: "Birthdate" },
  { value: "height", label: "Height" },
  { value: "weight", label: "Weight" },
  { value: "created_at", label: "Created At" },
  { value: "updated_at", label: "Updated At" },
  { value: "random", label: "Random" },
];

export { PERFORMER_MULTI_SORT_KEYS } from "./entityMultiSortKeys";
