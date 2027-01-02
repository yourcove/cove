import { activitySorts, type ListSortOption } from "./listSortOptions";
export const AUDIO_SORT_OPTIONS: ListSortOption[] = [
  { value: "updatedAt", label: "Updated At" },
  { value: "createdAt", label: "Created At" },
  { value: "date", label: "Date" },
  { value: "duration", label: "Duration" },
  activitySorts.rating,
  activitySorts.lastRated,
  activitySorts.lastFavorited,
  activitySorts.playCount,
  activitySorts.likes,
  activitySorts.playDuration,
  activitySorts.lastPlayed,
  { value: "file_size", label: "File Size" },
  { value: "file_mod_time", label: "File Modified" },
  { value: "file_count", label: "File Count" },
  { value: "path", label: "Path" },
  { value: "bitrate", label: "Bitrate" },
  { value: "has_video_files", label: "Has Video Track" },
  { value: "track_count", label: "Track Count" },
  { value: "tag_count", label: "Tag Count" },
  { value: "performer_count", label: "Performer Count" },
  { value: "title", label: "Title" },
  { value: "random", label: "Random" },
];

export { AUDIO_MULTI_SORT_KEYS } from "./entityMultiSortKeys";
