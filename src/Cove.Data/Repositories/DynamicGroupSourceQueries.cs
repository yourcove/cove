using Cove.Core.Entities;
using Cove.Data.Services;

namespace Cove.Data.Repositories;

/// <summary>
/// The rows behind the built-in dynamic groups. A group's page and a list filter on that group both read these,
/// so including a dynamic group in a filter matches exactly what its page lists.
/// </summary>
public static class DynamicGroupSourceQueries
{
    public const string FilterSourceKey = "filter";
    public const string SaveForLaterSourceKey = "save-for-later";
    public const string WatchHistorySourceKey = "watch-history";
    public const string ContinueWatchingSourceKey = "continue-watching";

    /// <summary>Save for Later: the user's bookmarks.</summary>
    public static IQueryable<UserBookmark> SaveForLater(CoveContext db, int userId)
        => db.UserBookmarks.Where(bookmark => bookmark.UserId == userId);

    /// <summary>Watch History: everything the user has consumed.</summary>
    public static IQueryable<UserEntityAffinity> WatchHistory(CoveContext db, int userId)
        => db.UserEntityAffinities.Where(affinity => affinity.UserId == userId && affinity.LastConsumedAt != null);

    /// <summary>Continue Watching: videos, audio and segments the user started and has not finished.</summary>
    public static IQueryable<UserEntityAffinity> ContinueWatching(CoveContext db, int userId)
        => db.UserEntityAffinities
            .Where(affinity => affinity.UserId == userId
                && (affinity.HostType == AffinityHostType.Video || affinity.HostType == AffinityHostType.Audio || affinity.HostType == AffinityHostType.Segment)
                && affinity.LastConsumedAt != null
                && affinity.LastPositionSec > 0
                && affinity.CompleteCount == 0)
            .Where(affinity =>
                affinity.HostType == AffinityHostType.Video
                    && db.Videos.Any(video => video.Id == affinity.HostId
                        && (video.MaxDuration <= 0 || affinity.LastPositionSec < video.MaxDuration * 0.95))
                || affinity.HostType == AffinityHostType.Audio
                    && db.Audios.Any(audio => audio.Id == affinity.HostId)
                || affinity.HostType == AffinityHostType.Segment
                    && db.VisibleSegments().Any(segment => segment.Id == affinity.HostId));

    /// <summary>
    /// The ids of <paramref name="hostType"/> items in a built-in per-user group, or null when
    /// <paramref name="sourceKey"/> is not one of them.
    /// </summary>
    public static IQueryable<int>? BuiltInHostIds(CoveContext db, string? sourceKey, int userId, AffinityHostType hostType)
    {
        if (string.Equals(sourceKey, SaveForLaterSourceKey, StringComparison.OrdinalIgnoreCase))
            return SaveForLater(db, userId).Where(bookmark => bookmark.HostType == hostType).Select(bookmark => bookmark.HostId);
        if (string.Equals(sourceKey, WatchHistorySourceKey, StringComparison.OrdinalIgnoreCase))
            return WatchHistory(db, userId).Where(affinity => affinity.HostType == hostType).Select(affinity => affinity.HostId);
        if (string.Equals(sourceKey, ContinueWatchingSourceKey, StringComparison.OrdinalIgnoreCase))
            return ContinueWatching(db, userId).Where(affinity => affinity.HostType == hostType).Select(affinity => affinity.HostId);
        return null;
    }
}
