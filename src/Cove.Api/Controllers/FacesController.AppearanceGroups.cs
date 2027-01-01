using Cove.Api.Services;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Enums;
using Cove.Core.Helpers;
using Cove.Data;
using Cove.Data.Repositories;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Controllers;

public partial class FacesController
{
    /// <summary>How many of a gallery's images its entry carries; the rest are asked for when the user wants them.</summary>
    private const int GalleryPreviewImageCount = 12;

    private const string VideoKind = "video";
    private const string ImageKind = "image";
    private const string GalleryKind = "gallery";

    /// <summary>One video or image the face appears in, with its appearances there added up.</summary>
    private sealed record AppearanceHost(
        int AppearanceId,
        FaceAppearanceHostType HostType,
        int HostId,
        int SampleCount,
        int RetainedSpatialSampleCount,
        int SegmentCount,
        double? FirstSeenAtSec,
        double? LastSeenAtSec,
        float? TopConfidence,
        string?[] GroupKeys);

    private sealed record AppearanceMedia(string? Title, DateOnly? Date, DatePrecision DatePrecision, DateTime UpdatedAt = default);

    private sealed record AppearanceGroup(string Kind, int Id, AppearanceMedia? Media, List<AppearanceHost> Hosts)
    {
        public string Title => Media?.Title ?? $"{char.ToUpperInvariant(Kind[0])}{Kind[1..]} {Id}";
        public int SampleCount { get; } = Hosts.Sum(host => host.SampleCount);
        public double? FirstSeenAtSec { get; } = Hosts.Min(host => host.FirstSeenAtSec);
        public double? LastSeenAtSec { get; } = Hosts.Max(host => host.LastSeenAtSec);
        public float? TopConfidence { get; } = Hosts.Max(host => host.TopConfidence);
    }

    private sealed record AppearanceGroups(List<AppearanceGroup> Groups, Dictionary<int, int> GalleryCountByImage);

    /// <summary>
    /// What a face appears in, with the images of a gallery gathered into one entry. An image in several galleries is
    /// listed once, under the gallery that holds most of this face's images.
    /// </summary>
    [HttpGet("{id:int}/appearance-groups")]
    public async Task<ActionResult<PaginatedResponse<FaceAppearanceGroupDto>>> GetAppearanceGroups(
        int id,
        [FromQuery] string? q,
        [FromQuery] string? sort,
        [FromQuery] string? direction,
        [FromQuery] int? seed,
        [FromQuery] int page = 1,
        [FromQuery] int perPage = 24,
        CancellationToken cancellationToken = default)
    {
        page = Math.Max(page, 1);
        perPage = Math.Clamp(perPage, 1, ListPaging.MaxPerPage);
        if (!await db.Faces.AsNoTracking().AnyAsync(face => face.Id == id, cancellationToken))
            return NotFound();

        var (groups, galleryCounts) = await LoadAppearanceGroupsAsync(id, q, cancellationToken);
        var pageGroups = SortAppearanceGroups(groups, sort, direction, seed)
            .Skip((int)Math.Min((page - 1L) * perPage, int.MaxValue))
            .Take(perPage)
            .ToList();

        var items = await BuildGroupItemsAsync(
            id,
            pageGroups.SelectMany(group => group.Hosts.Take(GalleryPreviewImageCount)).ToList(),
            pageGroups.Where(group => group.Kind != GalleryKind).ToDictionary(group => (group.Hosts[0].HostType, group.Id), group => group.Title),
            galleryCounts,
            cancellationToken);
        var performers = await LoadGroupPerformersAsync(pageGroups, cancellationToken);

        return Ok(new PaginatedResponse<FaceAppearanceGroupDto>(
            pageGroups.Select(group => new FaceAppearanceGroupDto(
                group.Kind,
                group.Id,
                group.Title,
                group.Kind switch
                {
                    GalleryKind => EntityImageUrls.GalleryCover(ControllerContext.HttpContext, group.Id, group.Media!.UpdatedAt),
                    _ => ResolveAppearanceThumbnailUrl(group.Hosts[0].HostType, group.Id),
                },
                group.Media is null ? null : PartialDate.Format(group.Media.Date, group.Media.DatePrecision),
                group.Hosts.Count,
                group.SampleCount,
                group.FirstSeenAtSec,
                group.LastSeenAtSec,
                group.TopConfidence,
                performers.GetValueOrDefault((group.Kind, group.Id)) ?? [],
                group.Hosts.Take(GalleryPreviewImageCount).Select(host => items[(host.HostType, host.HostId)]).ToList())).ToList(),
            groups.Count,
            page,
            perPage));
    }

    /// <summary>Every image a gallery's entry stands for, under the same search as the list it was shown in.</summary>
    [HttpGet("{id:int}/appearance-groups/gallery/{galleryId:int}")]
    public async Task<ActionResult<IReadOnlyList<FaceAppearanceGroupItemDto>>> GetAppearanceGroupImages(
        int id,
        int galleryId,
        [FromQuery] string? q,
        CancellationToken cancellationToken = default)
    {
        if (!await db.Faces.AsNoTracking().AnyAsync(face => face.Id == id, cancellationToken))
            return NotFound();

        var (groups, galleryCounts) = await LoadAppearanceGroupsAsync(id, q, cancellationToken);
        var hosts = groups.FirstOrDefault(group => group.Kind == GalleryKind && group.Id == galleryId)?.Hosts ?? [];
        var items = await BuildGroupItemsAsync(id, hosts, [], galleryCounts, cancellationToken);
        return Ok(hosts.Select(host => items[(host.HostType, host.HostId)]).ToList());
    }

    // A face can be in thousands of images, so this reads only what sorting and searching need, in one small query for
    // each table. Combining them into one statement made PostgreSQL misjudge the row counts and take many times longer.
    private async Task<AppearanceGroups> LoadAppearanceGroupsAsync(int faceId, string? q, CancellationToken cancellationToken)
    {
        var hosts = await LoadAppearanceHostsAsync(faceId, cancellationToken);
        var videoIds = hosts.Where(host => host.HostType == FaceAppearanceHostType.Video).Select(host => host.HostId).ToArray();
        var imageHosts = hosts.Where(host => host.HostType == FaceAppearanceHostType.Image).OrderBy(host => host.HostId).ToList();
        var imageIds = imageHosts.Select(host => host.HostId).ToArray();

        var links = imageIds.Length == 0
            ? []
            // The images were already read under this user's permissions and the galleries are below, so checking both
            // again for every link would only cost a restricted user time.
            : await db.Set<ImageGallery>()
                .IgnoreQueryFilters()
                .AsNoTracking()
                .Where(link => imageIds.Contains(link.ImageId))
                .Select(link => new { link.ImageId, link.GalleryId })
                .ToListAsync(cancellationToken);
        // Leaves out the galleries this user cannot open, so their images are listed as if they were not in them.
        var galleries = await LoadGalleryMediaAsync(links.Select(link => link.GalleryId).Distinct().ToArray(), cancellationToken);
        links.RemoveAll(link => !galleries.ContainsKey(link.GalleryId));

        var imagesInGallery = links.CountBy(link => link.GalleryId).ToDictionary();
        var galleryCounts = links.CountBy(link => link.ImageId).ToDictionary();
        var galleryByImage = links
            .GroupBy(link => link.ImageId)
            .ToDictionary(
                group => group.Key,
                // Two copies of a gallery hold the same images. The one with a date can be placed in the list.
                group => group
                    .OrderByDescending(link => imagesInGallery[link.GalleryId])
                    .ThenByDescending(link => galleries[link.GalleryId].Date.HasValue)
                    .ThenBy(link => link.GalleryId)
                    .First().GalleryId);

        var videos = await LoadVideoMediaAsync(videoIds, cancellationToken);
        var looseImageIds = imageIds.Where(imageId => !galleryByImage.ContainsKey(imageId)).ToArray();
        var looseImages = await LoadImageMediaAsync(looseImageIds, cancellationToken);

        var groups = hosts
            .Where(host => host.HostType == FaceAppearanceHostType.Video)
            .Select(host => new AppearanceGroup(VideoKind, host.HostId, videos.GetValueOrDefault(host.HostId), [host]))
            .Concat(imageHosts
                .Where(host => !galleryByImage.ContainsKey(host.HostId))
                .Select(host => new AppearanceGroup(ImageKind, host.HostId, looseImages.GetValueOrDefault(host.HostId), [host])))
            .Concat(imageHosts
                .Where(host => galleryByImage.ContainsKey(host.HostId))
                .GroupBy(host => galleryByImage[host.HostId])
                .Select(group => new AppearanceGroup(GalleryKind, group.Key, galleries[group.Key], group.ToList())))
            .ToList();

        if (!string.IsNullOrWhiteSpace(q))
            groups = await SearchAppearanceGroupsAsync(groups, q.Trim(), cancellationToken);

        return new AppearanceGroups(groups, galleryCounts);
    }

    // A gallery found by its own title keeps all its images. Otherwise it keeps those whose own title matches.
    private async Task<List<AppearanceGroup>> SearchAppearanceGroupsAsync(List<AppearanceGroup> groups, string term, CancellationToken cancellationToken)
    {
        bool Matches(string text) => text.Contains(term, StringComparison.OrdinalIgnoreCase);
        // "image" also finds the images that are listed under a gallery.
        bool MatchesGroup(AppearanceGroup group) => Matches(group.Title) || Matches(group.Kind) || (group.Kind == GalleryKind && Matches(ImageKind));

        var unmatchedImageIds = groups
            .Where(group => group.Kind == GalleryKind && !MatchesGroup(group))
            .SelectMany(group => group.Hosts.Select(host => host.HostId))
            .ToArray();
        var imageTitles = unmatchedImageIds.Length == 0 ? [] : await LoadImageDisplayTitlesAsync(unmatchedImageIds, cancellationToken);

        var found = new List<AppearanceGroup>();
        foreach (var group in groups)
        {
            if (MatchesGroup(group))
            {
                found.Add(group);
                continue;
            }

            if (group.Kind != GalleryKind)
                continue;
            var matching = group.Hosts
                .Where(host => Matches(ResolveAppearanceTitle(host.HostType, host.HostId, imageTitles, imageTitles)))
                .ToList();
            if (matching.Count > 0)
                found.Add(new AppearanceGroup(group.Kind, group.Id, group.Media, matching));
        }

        return found;
    }

    private async Task<List<AppearanceHost>> LoadAppearanceHostsAsync(int faceId, CancellationToken cancellationToken)
    {
        var rows = await db.FaceAppearances
            .AsNoTracking()
            .Where(appearance => appearance.FaceId == faceId)
            .Select(appearance => new
            {
                appearance.Id,
                appearance.HostType,
                appearance.HostId,
                appearance.SampleCount,
                appearance.RetainedSpatialSampleCount,
                appearance.SegmentCount,
                appearance.FirstSeenAtSec,
                appearance.LastSeenAtSec,
                appearance.TopConfidence,
                appearance.GroupKey,
            })
            .ToListAsync(cancellationToken);
        if (rows.Count == 0)
        {
            var items = await BuildFallbackAppearanceItemsAsync(faceId, cancellationToken);
            int[] HostIdsOf(string kind) => items.Where(item => item.HostType == kind).Select(item => item.HostId).ToArray();
            var videoIds = HostIdsOf(VideoKind);
            var imageIds = HostIdsOf(ImageKind);
            // Detections are not limited to what the user can open, as appearances are.
            var readableVideoIds = videoIds.Length == 0 ? [] : await db.Videos.AsNoTracking()
                .Where(video => videoIds.Contains(video.Id)).Select(video => video.Id).ToHashSetAsync(cancellationToken);
            var readableImageIds = imageIds.Length == 0 ? [] : await db.Images.AsNoTracking()
                .Where(image => imageIds.Contains(image.Id)).Select(image => image.Id).ToHashSetAsync(cancellationToken);
            return items
                .Where(item => (item.HostType == VideoKind ? readableVideoIds : readableImageIds).Contains(item.HostId))
                .Select(item => new AppearanceHost(
                    item.AppearanceId,
                    item.HostType == VideoKind ? FaceAppearanceHostType.Video : FaceAppearanceHostType.Image,
                    item.HostId,
                    item.FrameSampleCount,
                    item.RetainedSpatialSampleCount,
                    item.SegmentCount,
                    item.FirstSeenAtSec,
                    item.LastSeenAtSec,
                    item.TopConfidence,
                    []))
                .ToList();
        }

        return rows
            .GroupBy(row => (row.HostType, row.HostId))
            .Select(group => new AppearanceHost(
                group.OrderByDescending(row => row.TopConfidence ?? 0).ThenBy(row => row.Id).First().Id,
                group.Key.HostType,
                group.Key.HostId,
                group.Sum(row => row.SampleCount),
                group.Sum(row => row.RetainedSpatialSampleCount),
                group.Sum(row => row.SegmentCount),
                group.Min(row => row.FirstSeenAtSec),
                group.Max(row => row.LastSeenAtSec),
                group.Max(row => row.TopConfidence),
                group.OrderBy(row => row.Id).Select(row => Clean(row.GroupKey)).Distinct().ToArray()))
            .ToList();
    }

    private static IEnumerable<AppearanceGroup> SortAppearanceGroups(List<AppearanceGroup> groups, string? sort, string? direction, int? seed)
    {
        var normalized = (sort ?? string.Empty).Trim().ToLowerInvariant();
        var ascending = ResolveSortDirection(direction, normalized is "title" or "host_type");
        if (normalized == "random")
            return OrderSeededRandom(groups, group => group.Hosts[0].AppearanceId, seed, ascending);

        var ordered = normalized switch
        {
            "title" => ascending
                ? groups.OrderBy(group => group.Title, NaturalStringComparer.Instance)
                : groups.OrderByDescending(group => group.Title, NaturalStringComparer.Instance),
            "host_type" => OrderBy(groups, group => group.Kind, ascending),
            "sample_count" => OrderBy(groups, group => group.SampleCount, ascending),
            "confidence" => OrderBy(groups, group => group.TopConfidence ?? float.MinValue, ascending),
            "first_seen" => OrderBy(groups, group => group.FirstSeenAtSec ?? double.MinValue, ascending),
            "last_seen" => OrderBy(groups, group => group.LastSeenAtSec ?? group.FirstSeenAtSec ?? double.MinValue, ascending),
            // What has no date comes last in either direction.
            _ => OrderBy(groups, group => group.Media?.Date ?? (ascending ? DateOnly.MaxValue : DateOnly.MinValue), ascending),
        };
        return ordered
            .ThenBy(group => group.Title, NaturalStringComparer.Instance)
            .ThenBy(group => group.Kind, StringComparer.Ordinal)
            .ThenBy(group => group.Id);
    }

    private async Task<Dictionary<(FaceAppearanceHostType, int), FaceAppearanceGroupItemDto>> BuildGroupItemsAsync(
        int faceId,
        List<AppearanceHost> hosts,
        Dictionary<(FaceAppearanceHostType, int), string> knownTitles,
        Dictionary<int, int> galleryCounts,
        CancellationToken cancellationToken)
    {
        var imageIds = hosts.Where(host => host.HostType == FaceAppearanceHostType.Image).Select(host => host.HostId).ToArray();
        var untitledImageIds = imageIds.Where(imageId => !knownTitles.ContainsKey((FaceAppearanceHostType.Image, imageId))).ToArray();
        var imageTitles = untitledImageIds.Length == 0 ? [] : await LoadImageDisplayTitlesAsync(untitledImageIds, cancellationToken);
        var crops = await LoadImageCropsAsync(faceId, hosts.Where(host => host.HostType == FaceAppearanceHostType.Image).ToList(), imageIds, cancellationToken);

        return hosts.ToDictionary(
            host => (host.HostType, host.HostId),
            host => new FaceAppearanceGroupItemDto(
                new FaceAppearanceDto(
                    host.AppearanceId,
                    host.HostType == FaceAppearanceHostType.Video ? VideoKind : ImageKind,
                    host.HostId,
                    knownTitles.GetValueOrDefault((host.HostType, host.HostId)) ?? ResolveAppearanceTitle(host.HostType, host.HostId, imageTitles, imageTitles),
                    ResolveAppearanceThumbnailUrl(host.HostType, host.HostId),
                    host.SampleCount,
                    host.RetainedSpatialSampleCount,
                    host.SegmentCount,
                    host.FirstSeenAtSec,
                    host.LastSeenAtSec,
                    host.TopConfidence),
                crops.GetValueOrDefault(host.HostId) ?? [],
                host.HostType == FaceAppearanceHostType.Image ? Math.Max(galleryCounts.GetValueOrDefault(host.HostId) - 1, 0) : 0));
    }

    // The face as each image shows it, read for all of them at once instead of by a request for each image.
    private async Task<Dictionary<int, IReadOnlyList<FaceAppearanceCropDto>>> LoadImageCropsAsync(
        int faceId,
        List<AppearanceHost> images,
        int[] imageIds,
        CancellationToken cancellationToken)
    {
        if (imageIds.Length == 0)
            return [];

        var faceRefIds = await FaceMergedIds.LoadWithMergedAsync(db, faceId, cancellationToken);
        var detections = (await db.Detections
                .AsNoTracking()
                .Where(detection => detection.HostType == DetectionHostType.Image
                    && imageIds.Contains(detection.HostId)
                    && detection.RefId != null
                    && faceRefIds.Contains(detection.RefId.Value)
                    && detection.RefKind != null
                    && detection.RefKind.ToLower() == "face")
                .Select(detection => new { detection.Id, detection.HostId, detection.GroupKey, detection.Score, detection.Extra })
                .ToListAsync(cancellationToken))
            .OrderByDescending(detection => ReadDetectionRoleIsBest(detection.Extra) ? 1 : 0)
            .ThenByDescending(detection => ReadDetectionCoverQualityScore(detection.Extra))
            .ThenByDescending(detection => detection.Score)
            .ThenBy(detection => detection.Id)
            .ToLookup(detection => detection.HostId, detection => (detection.Id, GroupKey: TrackKeyOf(detection.GroupKey)));

        return images.ToDictionary(
            image => image.HostId,
            image =>
            {
                var found = detections[image.HostId].ToList();
                // Without stored appearances, the detections say which ones there are.
                var keys = image.GroupKeys.Length > 0 ? image.GroupKeys : found.Select(detection => detection.GroupKey).Distinct().ToArray();
                // One that has no name cannot be told apart in a move, so the image is then offered as a whole.
                if (keys.Length == 0 || keys.Contains(null))
                    return [new FaceAppearanceCropDto(null, found.Select(detection => (int?)detection.Id).FirstOrDefault())];
                return (IReadOnlyList<FaceAppearanceCropDto>)keys
                    .Select(key => new FaceAppearanceCropDto(
                        key,
                        found.Where(detection => detection.GroupKey == key || keys.Length == 1).Select(detection => (int?)detection.Id).FirstOrDefault()))
                    .ToList();
            });
    }

    /// <summary>The key of the appearance a detection belongs to: a long one is stored in spans, each with its own suffix.</summary>
    private static string? TrackKeyOf(string? detectionGroupKey)
    {
        var key = Clean(detectionGroupKey);
        var span = key?.LastIndexOf(":span-", StringComparison.Ordinal) ?? -1;
        return span > 0 ? key![..span] : key;
    }

    private async Task<Dictionary<(string Kind, int Id), IReadOnlyList<FaceAppearanceGroupPerformerDto>>> LoadGroupPerformersAsync(
        List<AppearanceGroup> groups,
        CancellationToken cancellationToken)
    {
        int[] IdsOf(string kind) => groups.Where(group => group.Kind == kind).Select(group => group.Id).ToArray();
        var videoIds = IdsOf(VideoKind);
        var galleryIds = IdsOf(GalleryKind);
        var imageIds = IdsOf(ImageKind);

        var links = new List<(string Kind, int Id, int PerformerId)>();
        if (videoIds.Length > 0)
            links.AddRange((await db.Set<VideoPerformer>().AsNoTracking().Where(link => videoIds.Contains(link.VideoId))
                .Select(link => new { link.VideoId, link.PerformerId }).ToListAsync(cancellationToken)).Select(link => (VideoKind, link.VideoId, link.PerformerId)));
        if (galleryIds.Length > 0)
            links.AddRange((await db.Set<GalleryPerformer>().AsNoTracking().Where(link => galleryIds.Contains(link.GalleryId))
                .Select(link => new { link.GalleryId, link.PerformerId }).ToListAsync(cancellationToken)).Select(link => (GalleryKind, link.GalleryId, link.PerformerId)));
        if (imageIds.Length > 0)
            links.AddRange((await db.Set<ImagePerformer>().AsNoTracking().Where(link => imageIds.Contains(link.ImageId))
                .Select(link => new { link.ImageId, link.PerformerId }).ToListAsync(cancellationToken)).Select(link => (ImageKind, link.ImageId, link.PerformerId)));
        if (links.Count == 0)
            return [];

        var performerIds = links.Select(link => link.PerformerId).Distinct().ToArray();
        // Leaves out the performers this user cannot see.
        var performers = (await db.Performers.AsNoTracking().Where(performer => performerIds.Contains(performer.Id))
                .Select(performer => new Performer
                {
                    Id = performer.Id,
                    Name = performer.Name,
                    ImageBlobId = performer.ImageBlobId,
                    ImageOverrideBlobId = performer.ImageOverrideBlobId,
                    UpdatedAt = performer.UpdatedAt,
                }).ToListAsync(cancellationToken))
            .ToDictionary(
                performer => performer.Id,
                performer => new FaceAppearanceGroupPerformerDto(performer.Id, performer.Name, EntityImageUrls.PerformerOrNull(ControllerContext.HttpContext, performer)));
        return links
            .Where(link => performers.ContainsKey(link.PerformerId))
            .GroupBy(link => (link.Kind, link.Id))
            .ToDictionary(
                group => group.Key,
                group => (IReadOnlyList<FaceAppearanceGroupPerformerDto>)group
                    .Select(link => performers[link.PerformerId])
                    .OrderBy(performer => performer.Name, NaturalStringComparer.Instance)
                    .ThenBy(performer => performer.Id)
                    .ToList());
    }

    private async Task<Dictionary<int, AppearanceMedia>> LoadGalleryMediaAsync(int[] galleryIds, CancellationToken cancellationToken)
    {
        if (galleryIds.Length == 0)
            return [];
        var galleries = await db.Galleries
            .AsNoTracking()
            .Where(gallery => galleryIds.Contains(gallery.Id))
            .Select(gallery => new
            {
                gallery.Id,
                gallery.Title,
                gallery.Date,
                gallery.DatePrecision,
                gallery.UpdatedAt,
                Basename = gallery.Files.OrderBy(file => file.Id).Select(file => file.Basename).FirstOrDefault(),
                FolderPath = gallery.Folder != null ? gallery.Folder.Path : null,
            })
            .ToListAsync(cancellationToken);
        return galleries.ToDictionary(
            gallery => gallery.Id,
            gallery => new AppearanceMedia(
                // Untitled, a gallery goes by its file or folder name, as on its card.
                Clean(gallery.Title) ?? Clean(gallery.Basename) ?? Clean(gallery.FolderPath?.TrimEnd('/', '\\').Split('/', '\\')[^1]),
                gallery.Date,
                gallery.DatePrecision,
                gallery.UpdatedAt));
    }

    private async Task<Dictionary<int, AppearanceMedia>> LoadVideoMediaAsync(int[] videoIds, CancellationToken cancellationToken)
    {
        if (videoIds.Length == 0)
            return [];
        return (await db.Videos.AsNoTracking().Where(video => videoIds.Contains(video.Id))
                .Select(video => new
                {
                    video.Id,
                    video.Title,
                    Basename = video.PrimaryFile != null
                        ? video.PrimaryFile.Basename
                        : video.Files.OrderBy(file => file.Id).Select(file => file.Basename).FirstOrDefault(),
                    video.Date,
                    video.DatePrecision,
                }).ToListAsync(cancellationToken))
            .ToDictionary(video => video.Id, video => new AppearanceMedia(Clean(video.Title) ?? Clean(video.Basename), video.Date, video.DatePrecision));
    }

    private async Task<Dictionary<int, AppearanceMedia>> LoadImageMediaAsync(int[] imageIds, CancellationToken cancellationToken)
    {
        if (imageIds.Length == 0)
            return [];
        return (await db.Images.AsNoTracking().Where(image => imageIds.Contains(image.Id))
                .Select(image => new
                {
                    image.Id,
                    image.Title,
                    Basename = image.Files.OrderBy(file => file.Id).Select(file => file.Basename).FirstOrDefault(),
                    image.Date,
                    image.DatePrecision,
                }).ToListAsync(cancellationToken))
            .ToDictionary(image => image.Id, image => new AppearanceMedia(Clean(image.Title) ?? Clean(image.Basename), image.Date, image.DatePrecision));
    }
}
