using System.Text.RegularExpressions;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Enums;
using Cove.Core.Helpers;
using Cove.Core.Interfaces;
using Microsoft.EntityFrameworkCore;

namespace Cove.Data.Repositories;

/// <summary>
/// Filters videos by the VR layout they play with. Most layouts are not stored: they are worked out from the
/// file's name and size whenever a video is read, so the VR videos are resolved here the same way and the
/// matching ones selected by id. Only VR videos have a layout, so negative conditions match only those too.
/// </summary>
internal static partial class VrLayoutQuery
{
    // How the filter dialog sends several chosen values, see FilterHelpers' other multi-value criteria.
    [GeneratedRegex(@"^\^\(\?:(?<values>[A-Za-z0-9]+(?:\|[A-Za-z0-9]+)*)\)\$\z")]
    private static partial Regex SelectedValuesPattern();

    public static async Task<IQueryable<Video>> ApplyAsync(CoveContext db, IQueryable<Video> query, VideoFilter filter, CancellationToken ct)
    {
        if (filter.VrProjectionCriterion is null && filter.VrStereoModeCriterion is null
            && filter.VrFieldOfViewCriterion is null && filter.VrLayoutSetCriterion is null)
            return query;

        var vrVideos = db.Videos.AsNoTracking().Where(video => video.IsVr);
        var rows = await vrVideos
            .Select(video => new
            {
                video.Id,
                video.ParentVideoId,
                video.VrProjection,
                video.VrFieldOfView,
                video.VrStereoMode,
                PrimaryFileId = video.ParentVideoId != null ? video.ParentVideo!.PrimaryFileId ?? video.PrimaryFileId : video.PrimaryFileId,
            })
            .ToListAsync(ct);
        // A video cut from another without a file of its own plays its parent's.
        var parentIds = rows.Where(row => row.ParentVideoId != null).Select(row => row.ParentVideoId).Distinct().ToArray();
        var files = (await db.VideoFiles.AsNoTracking()
                .Where(file => vrVideos.Any(video => video.Id == file.VideoId) || parentIds.Contains(file.VideoId))
                .Select(file => new { file.Id, file.VideoId, file.Path, file.Width, file.Height })
                .ToListAsync(ct))
            .ToLookup(file => file.VideoId);

        var ids = rows
            .Where(row =>
            {
                var own = files[row.Id];
                var file = (own.Any() || row.ParentVideoId is null ? own : files[row.ParentVideoId.Value])
                    .OrderByDescending(candidate => candidate.Id == row.PrimaryFileId)
                    .ThenBy(candidate => candidate.Id)
                    .FirstOrDefault();
                return Matches(
                    VrDescriptorDetector.Resolve(true, row.VrProjection, row.VrFieldOfView, row.VrStereoMode, file?.Path, file?.Width ?? 0, file?.Height ?? 0)!,
                    filter);
            })
            .Select(row => row.Id)
            .ToArray();
        return query.Where(video => ids.Contains(video.Id));
    }

    private static bool Matches(VrDescriptorDto layout, VideoFilter filter)
        => MatchesValue(layout.Projection.ToString(), filter.VrProjectionCriterion)
            && MatchesValue(layout.StereoMode.ToString(), filter.VrStereoModeCriterion)
            && MatchesFieldOfView(layout, filter.VrFieldOfViewCriterion)
            && (filter.VrLayoutSetCriterion is null || filter.VrLayoutSetCriterion.Value != layout.Inferred);

    private static bool MatchesValue(string value, StringCriterion? criterion)
    {
        if (criterion is null)
            return true;
        var selected = SelectedValuesPattern().Match(criterion.Value ?? "") is { Success: true } match
            ? match.Groups["values"].Value.Split('|')
            : [criterion.Value ?? ""];
        var chosen = selected.Contains(value, StringComparer.OrdinalIgnoreCase);
        return criterion.Modifier switch
        {
            CriterionModifier.NotEquals or CriterionModifier.NotMatchesRegex or CriterionModifier.Excludes => !chosen,
            CriterionModifier.IsNull => false,
            CriterionModifier.NotNull => true,
            _ => chosen,
        };
    }

    private static bool MatchesFieldOfView(VrDescriptorDto layout, IntCriterion? criterion)
    {
        if (criterion is null)
            return true;
        // A flat screen has none.
        var hasOne = layout.Projection != VrProjection.Flat;
        if (criterion.Modifier is CriterionModifier.IsNull or CriterionModifier.NotNull)
            return hasOne == (criterion.Modifier == CriterionModifier.NotNull);

        var (degrees, value, value2) = (layout.FieldOfView, criterion.Value, criterion.Value2 ?? criterion.Value);
        return hasOne && criterion.Modifier switch
        {
            CriterionModifier.NotEquals => degrees != value,
            CriterionModifier.GreaterThan => degrees > value,
            CriterionModifier.LessThan => degrees < value,
            CriterionModifier.Between => degrees >= value && degrees <= value2,
            CriterionModifier.NotBetween => degrees < value || degrees > value2,
            _ => degrees == value,
        };
    }
}
