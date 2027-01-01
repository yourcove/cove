using System.Globalization;
using System.Text.Json;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Helpers;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services;

/// <summary>
/// Which of a video's single-value fields hold what a person entered. A metadata source keeps such a
/// field unless the person chooses otherwise.
/// </summary>
public static class VideoHandEdits
{
    private const string UserSourceKey = "user";
    private static readonly string[] SourceKeys = [UserSourceKey, VideoMergeService.ChosenSourceKey];

    /// <summary>The fields as the metadata strategies name them. Provenance stores the names lowercased.</summary>
    private static readonly string[] Fields = ["title", "code", "details", "director", "date", "productionDate", "studio"];
    private const string StudioIdKey = "studio_id";
    private static readonly string[] ProvenanceKeys = [.. Fields.Select(field => field.ToLowerInvariant()), StudioIdKey];

    /// <summary>The values before an edit, to tell afterwards which ones it changed.</summary>
    public sealed record Snapshot(string? Title, string? Code, string? Details, string? Director, string? Date, string? ProductionDate, int? StudioId)
    {
        public static readonly Snapshot Empty = new(null, null, null, null, null, null, null);
    }

    public static Snapshot Capture(Video video) => new(
        video.Title, video.Code, video.Details, video.Director,
        PartialDate.Format(video.Date, video.DatePrecision),
        PartialDate.Format(video.ProductionDate, video.ProductionDatePrecision),
        video.StudioId);

    /// <summary>What a new video starts from when it copies another: a field left empty was not entered.</summary>
    public static Snapshot CopiedFrom(Video source, Video created)
    {
        var (before, after) = (Capture(source), Capture(created));
        return new Snapshot(
            after.Title == null ? null : before.Title,
            after.Code == null ? null : before.Code,
            after.Details == null ? null : before.Details,
            after.Director == null ? null : before.Director,
            after.Date == null ? null : before.Date,
            after.ProductionDate == null ? null : before.ProductionDate,
            after.StudioId == null ? null : before.StudioId);
    }

    /// <summary>
    /// Records the fields an edit changed as entered by a person, except those in <paramref name="generated"/>.
    /// The caller saves, together with the edit. <paramref name="generated"/> takes the names of the request's
    /// properties, so the studio is "studioId" there; "studio" works too.
    /// </summary>
    public static async Task RecordAsync(
        CoveContext db,
        IReadOnlyCollection<(Snapshot Before, Video Video)> edits,
        IReadOnlyCollection<string>? generated,
        CancellationToken ct)
    {
        var changed = edits.Select(edit => (edit.Before, After: Capture(edit.Video), edit.Video.Id)).ToList();
        var rows = new List<(int VideoId, string Key, object? Value)>();
        bool IsGenerated(string name) => generated?.Contains(name, StringComparer.OrdinalIgnoreCase) == true;
        foreach (var field in Fields.Where(field => !IsGenerated(field) && !(field == "studio" && IsGenerated("studioId"))))
        {
            if (field != "studio")
            {
                rows.AddRange(changed
                    .Where(edit => TextOf(edit.Before, field) != TextOf(edit.After, field))
                    .Select(edit => (edit.Id, field.ToLowerInvariant(), (object?)TextOf(edit.After, field))));
                continue;
            }

            var studioEdits = changed.Where(edit => edit.Before.StudioId != edit.After.StudioId).ToList();
            var names = await LoadStudioNamesAsync(db, studioEdits.Select(edit => edit.After.StudioId), ct);
            foreach (var (_, after, id) in studioEdits)
            {
                // The id says which studio it is, whatever it is called later; the name is what people see.
                rows.Add((id, StudioIdKey, after.StudioId));
                if (after.StudioId is not { } studioId)
                    rows.Add((id, "studio", null));
                else if (names.TryGetValue(studioId, out var name))
                    rows.Add((id, "studio", name));
            }
        }
        if (rows.Count == 0)
            return;

        // Two first edits of a field at once would both add its row and one would fail, so the rows are made
        // beforehand, without a value. The value is saved with the video: a record must never describe an edit
        // that failed, or one that another edit replaced. Everyone uses one order, so that nobody deadlocks.
        var ordered = rows.OrderBy(row => row.VideoId).ThenBy(row => row.Key, StringComparer.Ordinal).ToList();
        var videoIds = ordered.Select(row => row.VideoId).ToArray();
        var keys = ordered.Select(row => row.Key).ToArray();
        var now = DateTime.UtcNow;
        // Unlike a query or a save, raw SQL is not retried after a lost connection unless asked.
        await db.Database.CreateExecutionStrategy().ExecuteAsync(() =>
            db.Database.ExecuteSqlInterpolatedAsync($"""
                INSERT INTO field_provenance ("HostType", "HostId", "FieldKey", "SourceKey", "SourceRunId", "ModelKey", "CreatedAt", "UpdatedAt")
                SELECT {(int)AffinityHostType.Video}, edit.video_id, edit.field_key, {UserSourceKey}, '', '', {now}, {now}
                FROM unnest({videoIds}::integer[], {keys}::text[]) AS edit(video_id, field_key)
                ON CONFLICT ("HostType", "HostId", "FieldKey", "SourceKey", "SourceRunId", "ModelKey") DO NOTHING
                """, ct));

        var editedIds = videoIds.Distinct().ToArray();
        var editedKeys = keys.Distinct().ToArray();
        var records = await db.FieldProvenance
            .Where(row => row.HostType == AffinityHostType.Video
                && editedIds.Contains(row.HostId)
                && editedKeys.Contains(row.FieldKey)
                && row.SourceKey == UserSourceKey
                && row.SourceRunId == ""
                && row.ModelKey == "")
            .ToDictionaryAsync(row => (row.HostId, row.FieldKey), ct);
        foreach (var (videoId, key, value) in ordered)
        {
            var record = records[(videoId, key)];
            record.ValueJson = value == null ? null : JsonSerializer.Serialize(value);
            record.UpdatedAt = now;
            // Written even when it looks unchanged: another edit may have replaced it since it was read.
            db.Entry(record).Property(row => row.ValueJson).IsModified = true;
        }
    }

    /// <summary>
    /// The hand-edited fields of each video that has any. The recorded value must still be the current one:
    /// the record of an edit stays after a source replaces the value, and does not protect that value.
    /// </summary>
    public static async Task<Dictionary<int, List<string>>> LoadAsync(CoveContext db, IReadOnlyCollection<Video> videos, CancellationToken ct)
    {
        if (videos.Count == 0)
            return [];

        var ids = videos.Select(video => video.Id).Distinct().ToArray();
        var rows = await db.FieldProvenance.AsNoTracking()
            .Where(row => row.HostType == AffinityHostType.Video
                && ids.Contains(row.HostId)
                && ProvenanceKeys.Contains(row.FieldKey)
                && SourceKeys.Contains(row.SourceKey))
            .Select(row => new { row.HostId, row.FieldKey, row.ValueJson })
            .ToListAsync(ct);
        if (rows.Count == 0)
            return [];

        var rowsByVideo = rows.ToLookup(row => row.HostId);
        var studioNames = await LoadStudioNamesAsync(
            db,
            videos.Where(video => rowsByVideo[video.Id].Any(row => row.FieldKey == "studio")).Select(video => video.StudioId),
            ct);
        var result = new Dictionary<int, List<string>>();
        foreach (var video in videos.DistinctBy(video => video.Id))
        {
            var current = Capture(video);
            bool Recorded(string key, string? value) => !string.IsNullOrWhiteSpace(value)
                && rowsByVideo[video.Id].Any(row => row.FieldKey == key && RecordedText(row.ValueJson) == value.Trim());
            // A studio recorded before its id was has only the name.
            var edited = Fields
                .Where(field => field == "studio"
                    ? current.StudioId is { } studioId
                        && (Recorded(StudioIdKey, studioId.ToString(CultureInfo.InvariantCulture)) || Recorded(field, studioNames.GetValueOrDefault(studioId)))
                    : Recorded(field.ToLowerInvariant(), TextOf(current, field)))
                .ToList();
            if (edited.Count > 0)
                result[video.Id] = edited;
        }
        return result;
    }

    /// <summary>The import settings for one video of an unattended run, which leaves its hand-edited fields alone.</summary>
    public static MetadataServerVideoImportRequestDto Protect(MetadataServerVideoImportRequestDto import, IReadOnlyCollection<string>? handEdited)
    {
        if (handEdited is not { Count: > 0 })
            return import;

        // Without strategies the import overwrites every single value; naming some would turn the rest into "merge".
        var strategies = import.FieldStrategies != null
            ? new Dictionary<string, string>(import.FieldStrategies)
            : Fields.ToDictionary(field => field, _ => "overwrite");
        foreach (var field in handEdited)
            strategies[field] = "ignore";
        return import with { FieldStrategies = strategies };
    }

    private static string? TextOf(Snapshot values, string field) => field switch
    {
        "title" => values.Title,
        "code" => values.Code,
        "details" => values.Details,
        "director" => values.Director,
        "date" => values.Date,
        "productionDate" => values.ProductionDate,
        _ => throw new ArgumentOutOfRangeException(nameof(field), field, null),
    };

    private static string? RecordedText(string? valueJson)
    {
        if (string.IsNullOrWhiteSpace(valueJson))
            return null;
        using var document = JsonDocument.Parse(valueJson);
        return document.RootElement.ValueKind switch
        {
            JsonValueKind.String => document.RootElement.GetString()?.Trim(),
            JsonValueKind.Number => document.RootElement.GetRawText(),
            _ => null,
        };
    }

    private static async Task<Dictionary<int, string>> LoadStudioNamesAsync(CoveContext db, IEnumerable<int?> studioIds, CancellationToken ct)
    {
        var ids = studioIds.OfType<int>().Distinct().ToArray();
        return ids.Length == 0
            ? []
            : await db.Studios.AsNoTracking().Where(studio => ids.Contains(studio.Id)).ToDictionaryAsync(studio => studio.Id, studio => studio.Name, ct);
    }
}
