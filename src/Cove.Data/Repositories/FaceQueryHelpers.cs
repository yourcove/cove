using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Repositories;

/// <summary>Face query predicates shared by the faces list and the similar-faces endpoint.</summary>
public static class FaceQueryHelpers
{
    // A face has no file of its own, so a path criterion matches the files of the videos and images the face
    // appears in. Negated modifiers exclude a face seen in *any* matching file: "not under D:\Videos\Jane"
    // means "never appears in Jane's folder", not "also appears somewhere else".
    public static async Task<IQueryable<Face>> ApplyAppearancePathCriterionAsync(CoveContext db, IQueryable<Face> query, StringCriterion? criterion, CancellationToken ct)
    {
        if (criterion is null)
            return query;
        if (criterion.Modifier is CriterionModifier.UnderPath or CriterionModifier.NotUnderPath)
            return await ApplyAppearanceFolderAsync(db, query, criterion, ct);

        var positiveModifier = criterion.Modifier switch
        {
            CriterionModifier.NotEquals => CriterionModifier.Equals,
            CriterionModifier.Excludes => CriterionModifier.Includes,
            CriterionModifier.NotMatchesRegex => CriterionModifier.MatchesRegex,
            var modifier => modifier,
        };
        var negated = positiveModifier != criterion.Modifier;
        var matching = new StringCriterion { Value = criterion.Value, Modifier = positiveModifier };

        var videoIds = FilterHelpers.ApplyFilePath(db.Videos.AsNoTracking(), matching, video => video.Files).Select(video => video.Id);
        var imageIds = FilterHelpers.ApplyFilePath(db.Images.AsNoTracking(), matching, image => image.Files).Select(image => image.Id);
        var matchingFaceIds = db.FaceAppearances
            .AsNoTracking()
            .Where(appearance =>
                (appearance.HostType == FaceAppearanceHostType.Video && videoIds.Contains(appearance.HostId))
                || (appearance.HostType == FaceAppearanceHostType.Image && imageIds.Contains(appearance.HostId)))
            .Select(appearance => appearance.FaceId);

        return negated
            ? query.Where(face => !matchingFaceIds.Contains(face.Id))
            : query.Where(face => matchingFaceIds.Contains(face.Id));
    }

    // Videos and images are matched in separate queries. In one condition joined by OR, PostgreSQL cannot join the
    // appearances to the files: it lists every matching video and image of the library first, and searches those lists
    // once for each appearance when they outgrow work_mem. For the same reason the negation must stay NOT EXISTS.
    private static async Task<IQueryable<Face>> ApplyAppearanceFolderAsync(CoveContext db, IQueryable<Face> query, StringCriterion criterion, CancellationToken ct)
    {
        var folderFiles = await FolderFiles.FindAsync(db, [FilterHelpers.NormalizeFolderPathValue(criterion.Value)], ct);
        var videoFiles = folderFiles.Among(db.VideoFiles);
        var imageFiles = folderFiles.Among(db.ImageFiles);
        var inVideos = db.FaceAppearances
            .Where(appearance => appearance.HostType == FaceAppearanceHostType.Video && videoFiles.Any(file => file.VideoId == appearance.HostId))
            .Select(appearance => appearance.FaceId);
        var inImages = db.FaceAppearances
            .Where(appearance => appearance.HostType == FaceAppearanceHostType.Image && imageFiles.Any(file => file.ImageId == appearance.HostId))
            .Select(appearance => appearance.FaceId);

        if (criterion.Modifier == CriterionModifier.NotUnderPath)
            return query.Where(face => !inVideos.Any(id => id == face.Id) && !inImages.Any(id => id == face.Id));
        var inEither = inVideos.Concat(inImages);
        return query.Where(face => inEither.Contains(face.Id));
    }
}
