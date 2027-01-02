import type { ListCategory } from "../api/types";

export interface ListSortOption {
  value: string;
  label: string;
  category?: ListCategory;
  extensionName?: string;
  activityOrder?: number;
}

function activity(value: string, label: string, activityOrder: number): ListSortOption {
  return { value, label, category: "activity", activityOrder };
}

export const activitySorts = {
  lastFavorited: activity("favorited_at", "Last Favorited", 0),
  rating: activity("rating", "Rating", 1),
  lastRated: activity("last_rated_at", "Last Rated", 2),
  likes: activity("like_counter", "Likes", 3),
  lastLiked: activity("last_like_at", "Last Liked", 4),
  playCount: activity("play_count", "Play Count", 5),
  lastPlayed: activity("last_played_at", "Last Played", 6),
  playDuration: activity("play_duration", "Play Duration", 7),
  resumeTime: activity("resume_time", "Resume Time", 8),
  readCount: activity("read_count", "Read Count", 9),
  lastRead: activity("last_read_at", "Last Read", 10),
  readDuration: activity("read_duration", "Read Duration", 11),
};
