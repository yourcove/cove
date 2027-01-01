using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services;

/// <summary>
/// Save for Later for a whole selection: who may write it, and the set-based write the bulk edit
/// endpoints use instead of one toggle per item.
/// </summary>
public static class BulkBookmarks
{
    /// <summary>The read permission that gates Save for Later for a host type, or null when the type has none.</summary>
    public static string? RequiredPermission(AffinityHostType hostType) => hostType switch
    {
        AffinityHostType.Video => Permissions.VideosRead,
        AffinityHostType.Audio => Permissions.AudiosRead,
        AffinityHostType.Text => Permissions.TextsRead,
        AffinityHostType.Image => Permissions.ImagesRead,
        AffinityHostType.Performer => Permissions.PerformersRead,
        AffinityHostType.Face => Permissions.FacesRead,
        AffinityHostType.Tag => Permissions.TagsRead,
        AffinityHostType.Studio => Permissions.StudiosRead,
        AffinityHostType.Gallery => Permissions.GalleriesRead,
        AffinityHostType.Group => Permissions.GroupsRead,
        AffinityHostType.Segment => Permissions.SegmentsRead,
        _ => null,
    };

    /// <summary>
    /// Bookmarks belong to a user account, so the principal needs a user id as well as the host
    /// type's permission. Returns that user id when the principal may bookmark the host type.
    /// </summary>
    public static bool TryGetUserId(CovePrincipal? principal, AffinityHostType hostType, out int userId)
    {
        userId = principal?.UserId ?? 0;
        return principal?.UserId is not null && RequiredPermission(hostType) is { } permission && principal.Has(permission);
    }

    /// <summary>
    /// Saves every host for later, or removes every one, in one statement. Hosts already in the
    /// requested state are left as they are. The engagement row's IsBookmarked flag, which the
    /// recommenders read, is kept in step the same way the single-item toggle keeps it.
    /// Each new bookmark is a microsecond older than the one before it, so the Save for Later group, which lists
    /// newest first, keeps a stable order within the batch instead of a tie.
    /// </summary>
    public static async Task SetAsync(CoveContext db, int userId, AffinityHostType hostType, IEnumerable<int> hostIds, bool saved, CancellationToken ct)
    {
        var ids = hostIds.Where(id => id > 0).Distinct().ToArray();
        if (ids.Length == 0)
            return;

        // A raw statement bypasses SaveChanges, so its own transaction is what tells short-lived list caches that the
        // library changed. Inside a caller's transaction, the caller's commit does.
        await using var transaction = db.Database.CurrentTransaction is null ? await db.Database.BeginTransactionAsync(ct) : null;
        var type = (int)hostType;
        var now = DateTime.UtcNow;
        if (saved)
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                WITH saved AS (
                    INSERT INTO user_bookmarks ("UserId", "HostType", "HostId", "CreatedAt")
                    SELECT {userId}, {type}, host_id, {now} - (position - 1) * INTERVAL '1 microsecond'
                    FROM unnest({ids}) WITH ORDINALITY AS selection(host_id, position)
                    ON CONFLICT ("UserId", "HostType", "HostId") DO NOTHING
                )
                INSERT INTO user_entity_affinities ("UserId", "HostType", "HostId", "IsFavorite", "IsBookmarked", "CreatedAt", "UpdatedAt")
                SELECT {userId}, {type}, host_id, {false}, {true}, {now}, {now} FROM unnest({ids}) AS host_id
                ON CONFLICT ("UserId", "HostType", "HostId") DO UPDATE
                    SET "IsBookmarked" = TRUE, "UpdatedAt" = EXCLUDED."UpdatedAt"
                    WHERE NOT user_entity_affinities."IsBookmarked"
                """, ct);
        }
        else
        {
            await db.Database.ExecuteSqlInterpolatedAsync($"""
                WITH removed AS (
                    DELETE FROM user_bookmarks
                    WHERE "UserId" = {userId} AND "HostType" = {type} AND "HostId" = ANY({ids})
                )
                UPDATE user_entity_affinities
                SET "IsBookmarked" = FALSE, "UpdatedAt" = {now}
                WHERE "UserId" = {userId} AND "HostType" = {type} AND "HostId" = ANY({ids}) AND "IsBookmarked"
                """, ct);
        }
        if (transaction is not null)
            await transaction.CommitAsync(ct);
    }
}
