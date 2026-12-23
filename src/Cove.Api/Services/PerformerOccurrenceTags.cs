using System.Linq.Expressions;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;

using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services;

/// <summary>
/// A tag on a performer's occurrence in a video, image, audio or text is also a tag of that item. Adding one
/// links the tag to the item, and a person taking the tag off the item takes it off every occurrence there
/// (<see cref="TagProvenanceService.SyncTagSetAsync"/>). Taking it off an occurrence leaves the item's tag.
/// </summary>
internal static class PerformerOccurrenceTags
{
    public const string ContextType = "performer";

    /// <summary>Source key on the item's record of a tag that was linked because a performer's occurrence has it.</summary>
    public const string SourceKey = "performer-occurrence";

    /// <summary>The permission and entity kind that govern editing the item an occurrence belongs to.</summary>
    public static (string Permission, string EntityKind)? HostWriteAccess(AffinityHostType hostType)
        => hostType switch
        {
            AffinityHostType.Video => (Permissions.VideosWrite, EntityKinds.Video),
            AffinityHostType.Image => (Permissions.ImagesWrite, EntityKinds.Image),
            AffinityHostType.Audio => (Permissions.AudiosWrite, EntityKinds.Audio),
            AffinityHostType.Text => (Permissions.TextsWrite, EntityKinds.Text),
            _ => null,
        };

    /// <summary>
    /// Stages the item's own link to <paramref name="tagId"/>. Returns false when the item already has it.
    /// </summary>
    public static async Task<bool> LinkToHostAsync(CoveContext db, AffinityHostType hostType, int hostId, int tagId, CancellationToken ct)
    {
        switch (hostType)
        {
            case AffinityHostType.Video:
                if (await db.Set<VideoTag>().IgnoreQueryFilters().AnyAsync(link => link.VideoId == hostId && link.TagId == tagId, ct))
                    return false;
                db.Set<VideoTag>().Add(new VideoTag { VideoId = hostId, TagId = tagId });
                return true;
            case AffinityHostType.Image:
                if (await db.Set<ImageTag>().IgnoreQueryFilters().AnyAsync(link => link.ImageId == hostId && link.TagId == tagId, ct))
                    return false;
                db.Set<ImageTag>().Add(new ImageTag { ImageId = hostId, TagId = tagId });
                return true;
            // CoveContext maintains the TagIds column of videos and images; audios and texts keep their own.
            case AffinityHostType.Audio:
                if (await db.Set<AudioTag>().IgnoreQueryFilters().AnyAsync(link => link.AudioId == hostId && link.TagId == tagId, ct))
                    return false;
                db.Set<AudioTag>().Add(new AudioTag { AudioId = hostId, TagId = tagId });
                var audio = await db.Audios.FirstAsync(item => item.Id == hostId, ct);
                audio.TagIds = [.. audio.TagIds.Append(tagId).Distinct()];
                return true;
            case AffinityHostType.Text:
                if (await db.Set<TextTag>().IgnoreQueryFilters().AnyAsync(link => link.TextDocumentId == hostId && link.TagId == tagId, ct))
                    return false;
                db.Set<TextTag>().Add(new TextTag { TextDocumentId = hostId, TagId = tagId });
                var text = await db.TextDocuments.FirstAsync(item => item.Id == hostId, ct);
                text.TagIds = [.. text.TagIds.Append(tagId).Distinct()];
                return true;
            default:
                return false;
        }
    }

    /// <summary>
    /// Clears an item's tag links for a scrape or import that replaces them, except the tags a performer's
    /// occurrence on the item still has: those describe the performer, and the source knows nothing of them.
    /// Returns the ids of the tags that stayed. A scrape that has applied its performers too passes the ones it did
    /// not apply itself to <see cref="ReleaseDepartedAsync"/>.
    /// </summary>
    public static async Task<int[]> ClearReplacedLinksAsync<TLink>(
        CoveContext db,
        AffinityHostType hostType,
        int hostId,
        ICollection<TLink> links,
        Func<TLink, int> tagIdOf,
        CancellationToken ct)
    {
        var occurrenceTagIds = await OccurrenceTagIdsAsync(db, hostType, hostId, ct);
        foreach (var link in links.Where(link => !occurrenceTagIds.Contains(tagIdOf(link))).ToList())
            links.Remove(link);
        return links.Select(tagIdOf).ToArray();
    }

    /// <summary>
    /// Takes off the tags in <paramref name="keptTagIds"/> that no performer on the item has any more, because the
    /// same scrape, or a hand edit beside it, took the performer off. Not for metadata server imports: a record from
    /// the next server can put the performer back, and the occurrence's tags would be gone by then.
    /// </summary>
    public static async Task ReleaseDepartedAsync<TLink>(
        CoveContext db,
        ITagProvenanceService tagProvenanceService,
        AffinityHostType hostType,
        int hostId,
        ICollection<TLink> links,
        Func<TLink, int> tagIdOf,
        IReadOnlyCollection<int> keptTagIds,
        CancellationToken ct)
    {
        if (keptTagIds.Count == 0)
            return;

        var released = keptTagIds.Except(await OccurrenceTagIdsAsync(db, hostType, hostId, ct)).ToHashSet();
        if (released.Count == 0)
            return;

        foreach (var link in links.Where(link => released.Contains(tagIdOf(link))).ToList())
            links.Remove(link);
        await ReplacedTagLinks.ForgetDroppedAsync(tagProvenanceService, hostType, hostId, released, [], ct);
    }

    private static async Task<HashSet<int>> OccurrenceTagIdsAsync(CoveContext db, AffinityHostType hostType, int hostId, CancellationToken ct)
    {
        // An occurrence can outlast its performer's link to the item; one like that no longer describes anybody there.
        var performerIds = await PerformerIdsAsync(db, hostType, hostId, ct);
        return (await db.TagApplications.IgnoreQueryFilters().AsNoTracking()
            .Where(application => application.HostType == hostType
                && application.HostId == hostId
                && application.ContextType == ContextType
                && application.ContextId != null
                && performerIds.Contains(application.ContextId.Value))
            .Select(application => application.TagId)
            .Distinct()
            .ToListAsync(ct)).ToHashSet();
    }

    private static Task<List<int>> PerformerIdsAsync(CoveContext db, AffinityHostType hostType, int hostId, CancellationToken ct)
        => hostType switch
        {
            AffinityHostType.Video => PerformerIdsAsync<VideoPerformer>(db, link => link.VideoId == hostId, link => link.PerformerId, ct),
            AffinityHostType.Image => PerformerIdsAsync<ImagePerformer>(db, link => link.ImageId == hostId, link => link.PerformerId, ct),
            AffinityHostType.Audio => PerformerIdsAsync<AudioPerformer>(db, link => link.AudioId == hostId, link => link.PerformerId, ct),
            AffinityHostType.Text => PerformerIdsAsync<TextPerformer>(db, link => link.TextDocumentId == hostId, link => link.PerformerId, ct),
            _ => throw new NotSupportedException($"Performer occurrences are not supported for host type '{hostType}'."),
        };

    /// <summary>
    /// The item's performers with unsaved changes applied. Starts from the stored links, because the loaded ones can
    /// leave out performers the user may not see.
    /// </summary>
    private static async Task<List<int>> PerformerIdsAsync<TLink>(
        CoveContext db,
        Expression<Func<TLink, bool>> isOnItem,
        Expression<Func<TLink, int>> performerIdOf,
        CancellationToken ct)
        where TLink : class
    {
        var stored = await db.Set<TLink>().IgnoreQueryFilters().Where(isOnItem).Select(performerIdOf).ToListAsync(ct);
        var changed = db.ChangeTracker.Entries<TLink>().ToLookup(entry => entry.State, entry => entry.Entity);
        var idOf = performerIdOf.Compile();
        var onItem = isOnItem.Compile();
        return stored
            .Except(changed[EntityState.Deleted].Where(onItem).Select(idOf))
            .Union(changed[EntityState.Added].Where(onItem).Select(idOf))
            .ToList();
    }
}
