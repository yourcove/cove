using Cove.Api.Helpers;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Enums;
using Cove.Core.Helpers;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services;

/// <summary>
/// The single values and custom fields a person typed in the Tagger's review beside a match, as the video's
/// edit form would save them. They win over the source, and are saved and recorded as hand-edited together with the match.
/// </summary>
public static class VideoReviewEdits
{
    private static readonly string[] Clearable = ["date", "productionDate", "studioId"];

    /// <summary>The edited fields, by the names that import strategies and hand edits use.</summary>
    public static List<string> FieldsOf(VideoReviewEditsDto? edits)
    {
        if (edits == null)
            return [];

        var fields = new List<string>();
        if (edits.Title != null) fields.Add("title");
        if (edits.Code != null) fields.Add("code");
        if (edits.Details != null) fields.Add("details");
        if (edits.Director != null) fields.Add("director");
        if (edits.Date != null || Clears(edits, "date")) fields.Add("date");
        if (edits.ProductionDate != null || Clears(edits, "productionDate")) fields.Add("productionDate");
        if (edits.StudioId != null || Clears(edits, "studioId")) fields.Add("studio");
        return fields;
    }

    /// <summary>What cannot be saved, or null. Checked before the match is applied, so nothing is half done.</summary>
    public static async Task<string?> ValidateAsync(CoveContext db, VideoReviewEditsDto? edits, CancellationToken ct)
    {
        if (edits?.ClearFields?.FirstOrDefault(field => !Clearable.Contains(field, StringComparer.OrdinalIgnoreCase)) is { } unknown)
            return $"'{unknown}' cannot be cleared here. Send an empty text to clear a text field.";
        if (edits?.StudioId is { } studioId && !await db.Studios.AnyAsync(studio => studio.Id == studioId, ct))
            return "The chosen studio is no longer in the library.";
        try
        {
            // Without a video it only checks the values.
            await SetCustomFieldsAsync(db, [], edits, ct);
        }
        catch (ArgumentException exception)
        {
            return exception.Message;
        }
        return null;
    }

    /// <summary>Applies and records the edits. The caller saves.</summary>
    public static async Task ApplyAsync(CoveContext db, Video video, VideoReviewEditsDto? edits, CancellationToken ct)
    {
        if (edits == null)
            return;

        static string? Text(string value) => string.IsNullOrWhiteSpace(value) ? null : value;
        var before = VideoHandEdits.Capture(video);
        if (edits.Title != null) video.Title = Text(edits.Title);
        if (edits.Code != null) video.Code = Text(edits.Code);
        if (edits.Details != null) video.Details = Text(edits.Details);
        if (edits.Director != null) video.Director = Text(edits.Director);
        if (edits.Date != null || Clears(edits, "date"))
            (video.Date, video.DatePrecision) = Parse(Clears(edits, "date") ? null : edits.Date);
        if (edits.ProductionDate != null || Clears(edits, "productionDate"))
            (video.ProductionDate, video.ProductionDatePrecision) = Parse(Clears(edits, "productionDate") ? null : edits.ProductionDate);
        if (Clears(edits, "studioId"))
        {
            video.Studio = null;
            video.StudioId = null;
        }
        else if (edits.StudioId is { } studioId)
        {
            video.Studio = await db.Studios.FirstAsync(studio => studio.Id == studioId, ct);
            video.StudioId = studioId;
        }

        await VideoHandEdits.RecordAsync(db, [(before, video)], null, ct);
        if ((await SetCustomFieldsAsync(db, [video.Id], edits, ct)).Count > 0)
            MetadataCollectionUpdater.Touch(video);
    }

    private static Task<IReadOnlySet<int>> SetCustomFieldsAsync(CoveContext db, int[] videoIds, VideoReviewEditsDto? edits, CancellationToken ct)
        => new CustomFieldService(db).ApplyBulkValuesAsync(CustomFieldEntityTypes.Video, videoIds, edits?.CustomFields, BulkUpdateMode.Set, [], ct);

    private static (DateOnly?, DatePrecision) Parse(string? value)
    {
        var date = PartialDate.Parse(value);
        return (date.Value, date.Precision);
    }

    private static bool Clears(VideoReviewEditsDto edits, string field) => edits.ClearFields?.Contains(field, StringComparer.OrdinalIgnoreCase) == true;
}
