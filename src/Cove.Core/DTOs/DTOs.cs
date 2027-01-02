using System.ComponentModel;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cove.Core.Enums;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Core.Helpers;

namespace Cove.Core.DTOs;

/// <summary>Generic request for POST-based filtered queries.</summary>
public class FilteredQueryRequest<TFilter> where TFilter : class, new()
{
    public FindFilter? FindFilter { get; set; }
    public TFilter? ObjectFilter { get; set; }
    public FilterExpression<TFilter>? FilterExpression { get; set; }
    public List<int>? Ids { get; set; }
}

public class VideoFilteredQueryRequest : FilteredQueryRequest<VideoFilter>;

public class PerformerFilteredQueryRequest : FilteredQueryRequest<PerformerFilter>;

public record GlobalSearchItemDto(int Id, string Title, string? Subtitle);
public record GlobalSearchGroupDto(string Type, IReadOnlyList<GlobalSearchItemDto> Items);
public record GlobalSearchResponseDto(IReadOnlyList<GlobalSearchGroupDto> Groups, IReadOnlyList<string> FailedTypes);

// ===== VIDEO DTOs =====
public record VideoDto(
    int Id, string? Title, string? Code, string? Details, string? Director,
    string? Date, bool Organized, bool IsVr, int? StudioId, string? StudioName,
    string? Captions,
    List<string> Urls, List<TagDto> Tags, List<PerformerSummaryDto> Performers,
    List<VideoFileDto> Files,
    List<GroupSummaryDto> Groups, List<GallerySummaryDto> Galleries,
    List<VideoRemoteIdDto> RemoteIds, Dictionary<string, object>? CustomFields, string CreatedAt, string UpdatedAt,
    List<TagApplicationDto>? ContextTagApplications = null,
    List<FieldProvenanceDto>? FieldProvenance = null,
    int? ParentVideoId = null,
    string? ParentVideoTitle = null,
    double? ClipStartSec = null,
    double? ClipEndSec = null,
    int ChildVideoCount = 0,
    string? ImagePath = null,
    IReadOnlyList<string>? ImportWarnings = null)
{
    // Not a positional parameter: that would change the constructor and Deconstruct that extensions
    // compiled against Cove 1.4 bind to. See src/Cove.Sdk/README.md.
    public int? PrimaryFileId { get; init; }

    /// <summary>
    /// VR layout for players. Null when the video is not VR. Explicit values win; otherwise the
    /// layout is inferred from the file name and dimensions and <see cref="VrDescriptorDto.Inferred"/> is set.
    /// </summary>
    public VrDescriptorDto? Vr { get; init; }

    /// <summary>When the video was shot, as a partial date; <see cref="Date"/> is when it was released.</summary>
    public string? ProductionDate { get; init; }

    /// <summary>
    /// On list entries, the ids of the item's tags; <c>Tags</c> is then empty. A list repeats the same
    /// few hundred tags across every item, so lists send ids and clients resolve them through the tag
    /// lookup. Null on detail responses, which carry the full tags.
    /// </summary>
    public List<int>? TagIds { get; init; }

    /// <summary>Open file health issues recorded for the video; non-positional for the same binary-compatibility reason.</summary>
    public int OpenHealthIssueCount { get; init; }

    /// <summary>
    /// The single-value fields that hold what a person entered (<c>title</c>, <c>code</c>, <c>details</c>,
    /// <c>director</c>, <c>date</c>, <c>productionDate</c>, <c>studio</c>), which a metadata source does not
    /// replace unless the person chooses so. Sent on lists and details; non-positional, see src/Cove.Sdk/README.md.
    /// </summary>
    public List<string>? HandEditedFields { get; init; }
}

/// <summary>How a VR video should be projected. <paramref name="FieldOfView"/> is the horizontal
/// coverage in degrees: 180 and 360 for equirectangular, the lens angle (e.g. 190, 200) for fisheye, 0 for flat.</summary>
public record VrDescriptorDto(VrProjection Projection, int FieldOfView, VrStereoMode StereoMode, bool Inferred = false);

public record VideoListEntryDto(string Kind, int Id, VideoDto? Video = null, GroupDto? Group = null);

public record VideoRemoteIdDto(string Endpoint, string RemoteId);

public record VideoGroupInputDto(int GroupId, int VideoIndex = 0);
public record VideoCreateDto(
    string? Title, string? Code, string? Details, string? Director,
    [param: PartialDate] string? Date, int? Rating, bool Organized, int? StudioId,
    string? Captions,
    List<string>? Urls, List<int>? TagIds, List<int>? PerformerIds, List<int>? GalleryIds,
    List<VideoGroupInputDto>? Groups, List<VideoRemoteIdDto>? RemoteIds = null, Dictionary<string, object>? CustomFields = null,
    int? ParentVideoId = null, double? ClipStartSec = null, double? ClipEndSec = null, bool IsVr = false)
{
    // Not positional, see src/Cove.Sdk/README.md.
    [PartialDate]
    public string? ProductionDate { get; init; }

    /// <summary>
    /// Fields in this request that a person did not enter, such as a title parsed from a file name. They are
    /// saved, but not treated as hand-edited; see <see cref="VideoDto.HandEditedFields"/>.
    /// Names: title, code, details, director, date, productionDate, studioId.
    /// Not positional, see src/Cove.Sdk/README.md.
    /// </summary>
    public List<string>? GeneratedFields { get; init; }
}

public record VideoUpdateDto(
    string? Title, string? Code, string? Details, string? Director,
    [param: PartialDate] string? Date, int? Rating, bool? Organized, int? StudioId,
    string? Captions,
    List<string>? Urls, List<int>? TagIds, List<int>? PerformerIds, List<int>? GalleryIds,
    List<VideoGroupInputDto>? Groups, List<VideoRemoteIdDto>? RemoteIds, Dictionary<string, object>? CustomFields,
    double? ClipStartSec = null, double? ClipEndSec = null, bool? IsVr = null,
    List<string>? ClearFields = null)
{
    /// <summary>Sets an explicit VR layout. Clear it with <c>"vr"</c> in <see cref="ClearFields"/> to go back to detection.
    /// Not positional, see src/Cove.Sdk/README.md.</summary>
    public VrDescriptorDto? Vr { get; init; }

    /// <summary>Sets the production date. Clear it with <c>"productionDate"</c> in <see cref="ClearFields"/>.</summary>
    [PartialDate]
    public string? ProductionDate { get; init; }

    /// <summary>
    /// Fields in this request that a person did not enter, such as a title parsed from a file name. They are
    /// saved, but not treated as hand-edited; see <see cref="VideoDto.HandEditedFields"/>.
    /// Names: title, code, details, director, date, productionDate, studioId.
    /// Not positional, see src/Cove.Sdk/README.md.
    /// </summary>
    public List<string>? GeneratedFields { get; init; }
}

// ===== PERFORMER DTOs =====
public record PerformerDto(
    int Id, string Name, string? Disambiguation, string? Gender,
    [param: PartialDate] string? Birthdate, [param: PartialDate] string? DeathDate, string? Ethnicity, string? Country,
    string? EyeColor, string? HairColor, int? HeightCm, int? Weight,
    string? Measurements, string? FakeTits, double? PenisLength, string? Circumcised,
    [param: PartialDate] string? CareerStart, [param: PartialDate] string? CareerEnd, string? Tattoos, string? Piercings,
    bool Favorite, string? Details,
    List<string> Urls, List<string> Aliases, List<TagDto> Tags,
    List<PerformerRemoteIdDto> RemoteIds,
    int VideoCount, int ImageCount, int GalleryCount, int GroupCount, int AudioCount, int TextCount,
    string? ImagePath, Dictionary<string, object>? CustomFields, string CreatedAt, string UpdatedAt,
    List<FieldProvenanceDto>? FieldProvenance = null, int FaceCount = 0, int LikeCount = 0)
{
    // Not positional, see src/Cove.Sdk/README.md. What an import from a metadata server could not
    // do in full, such as another server's record of the same performer that could not be added.
    public IReadOnlyList<string>? ImportWarnings { get; init; }
}

public record PerformerRemoteIdDto(string Endpoint, string RemoteId);

public record PerformerCountryOptionDto(string Value, string? Code, string Name, int PerformerCount, bool IsCustom);

// System.Text.Json needs the attribute once the record has a second public constructor.
[method: JsonConstructor]
public record PerformerSummaryDto(int Id, string Name, string? Disambiguation, string? Gender, string? Birthdate, bool Favorite, string? ImagePath, int VideoCount = 0, int ImageCount = 0, int GalleryCount = 0, int AudioCount = 0, int TextCount = 0, string? Country = null, [param: PartialDate] string? DeathDate = null)
{
    // Binary-compatibility shims for extensions compiled against Cove 1.3, before Country and DeathDate
    // were appended to the primary constructor.
    [EditorBrowsable(EditorBrowsableState.Never)]
    public PerformerSummaryDto(int Id, string Name, string? Disambiguation, string? Gender, string? Birthdate, bool Favorite, string? ImagePath, int VideoCount, int ImageCount, int GalleryCount, int AudioCount, int TextCount)
        : this(Id, Name, Disambiguation, Gender, Birthdate, Favorite, ImagePath, VideoCount, ImageCount, GalleryCount, AudioCount, TextCount, null, null)
    {
    }

    [EditorBrowsable(EditorBrowsableState.Never)]
    public void Deconstruct(out int Id, out string Name, out string? Disambiguation, out string? Gender, out string? Birthdate, out bool Favorite, out string? ImagePath, out int VideoCount, out int ImageCount, out int GalleryCount, out int AudioCount, out int TextCount)
        => Deconstruct(out Id, out Name, out Disambiguation, out Gender, out Birthdate, out Favorite, out ImagePath, out VideoCount, out ImageCount, out GalleryCount, out AudioCount, out TextCount, out _, out _);
}

public record GallerySummaryDto(int Id, string? Title, string? Date);

public record PerformerCreateDto(
    string Name, string? Disambiguation, string? Gender,
    [param: PartialDate] string? Birthdate, [param: PartialDate] string? DeathDate, string? Ethnicity, string? Country,
    string? EyeColor, string? HairColor, int? HeightCm, int? Weight,
    string? Measurements, string? FakeTits, double? PenisLength, string? Circumcised,
    [param: PartialDate] string? CareerStart, [param: PartialDate] string? CareerEnd, string? Tattoos, string? Piercings,
    bool Favorite, int? Rating, string? Details,
    List<string>? Urls, List<string>? Aliases, List<int>? TagIds, List<PerformerRemoteIdDto>? RemoteIds = null, Dictionary<string, object>? CustomFields = null);

public record PerformerUpdateDto(
    string? Name, string? Disambiguation, string? Gender,
    [param: PartialDate] string? Birthdate, [param: PartialDate] string? DeathDate, string? Ethnicity, string? Country,
    string? EyeColor, string? HairColor, int? HeightCm, int? Weight,
    string? Measurements, string? FakeTits, double? PenisLength, string? Circumcised,
    [param: PartialDate] string? CareerStart, [param: PartialDate] string? CareerEnd, string? Tattoos, string? Piercings,
    bool? Favorite, int? Rating, string? Details,
    List<string>? Urls, List<string>? Aliases, List<int>? TagIds, List<PerformerRemoteIdDto>? RemoteIds,
    Dictionary<string, object>? CustomFields, List<string>? ClearFields = null);

// ===== TAG DTOs =====
public record TagProvenanceDto(
    string SourceKey,
    string? SourceRunId,
    string? ModelKey,
    float? Confidence,
    string AppliedAt,
    string? ContextType = null,
    int? ContextId = null,
    double? TotalDurationSec = null,
    double? HostDurationSec = null);

public record FieldProvenanceDto(
    string FieldKey,
    string SourceKey,
    string? SourceRunId,
    string? ModelKey,
    JsonElement? Value,
    float? Confidence,
    string CreatedAt);

public record TagDto(
    int Id,
    string Name,
    string? Description,
    bool Favorite,
    List<string> Aliases,
    bool? ShowAsSegment = null,
    string? SegmentColorOverride = null,
    int? SegmentLaneOverride = null,
    List<TagProvenanceDto>? Provenance = null,
    string? Color = null,
    int? TagGroupId = null,
    string? TagGroupName = null,
    string? TagGroupColor = null,
    double? MinOccurrenceSec = null,
    double? MinOccurrencePercent = null,
    Dictionary<string, object>? CustomFields = null,
    bool IsDerived = false,
    bool CanRemove = true,
    double? EffectiveDurationSec = null,
    double? EffectiveDurationPercent = null,
    bool Organized = false,
    bool CanReportIncorrect = false,
    bool HasImage = false)
{
    public int? TagGroupSortOrder { get; init; }
    public string? SortName { get; init; }
}

/// <summary>A tag as lists need it to show an item's tag ids: the fields a card or chip renders.</summary>
public record TagLookupDto(
    int Id,
    string Name,
    string? Description,
    string? Color,
    int? TagGroupId,
    string? TagGroupName,
    string? TagGroupColor,
    int? TagGroupSortOrder,
    string? SortName,
    bool Favorite,
    bool HasImage);

public record TagListDto(
    int Id,
    string Name,
    string? Description,
    bool Favorite,
    List<string> Aliases,
    int VideoCount,
    int SegmentCount,
    int ImageCount,
    int GalleryCount,
    int GroupCount,
    int PerformerCount,
    int StudioCount,
    int AudioCount,
    int TextCount,
    string? ImagePath,
    bool? ShowAsSegment = null,
    string? SegmentColorOverride = null,
    int? SegmentLaneOverride = null,
    string? Color = null,
    int? TagGroupId = null,
    string? TagGroupName = null,
    string? TagGroupColor = null,
    double? MinOccurrenceSec = null,
    double? MinOccurrencePercent = null,
    bool Organized = false)
{
    public int? TagGroupSortOrder { get; init; }
    public string? SortName { get; init; }
}

public record TagDetailDto(
    int Id, string Name, string? SortName, string? Description, bool Favorite,
    List<string> Aliases, List<TagDto> Parents, List<TagDto> Children,
    int VideoCount, int PerformerCount, int ImageCount, int GalleryCount,
    int StudioCount, int GroupCount, int AudioCount, int TextCount, int SegmentCount,
    Dictionary<string, object>? CustomFields, string CreatedAt, string UpdatedAt,
    bool? ShowAsSegment = null, string? SegmentColorOverride = null, int? SegmentLaneOverride = null,
    string? Color = null, int? TagGroupId = null, string? TagGroupName = null, string? TagGroupColor = null,
    double? MinOccurrenceSec = null, double? MinOccurrencePercent = null, List<TagRemoteIdDto>? RemoteIds = null,
    bool Organized = false,
    List<FieldProvenanceDto>? FieldProvenance = null,
    IReadOnlyList<string>? ImportWarnings = null);

public record TagRemoteIdDto(string Endpoint, string RemoteId);

public record TagSegmentWallDto(
    int Id,
    string? Title,
    double StartSec,
    double? EndSec,
    string Kind,
    string SourceKey,
    float? Confidence,
    int VideoId,
    string VideoTitle);

public record TagGraphNodeDto(
    int Id,
    string Name,
    bool Favorite,
    string? Description,
    string? ImagePath,
    int? TagGroupId,
    string? TagGroupName,
    string? TagGroupColor,
    List<int> ParentIds,
    List<int> ChildIds,
    int TotalUsageCount,
    int VideoCount,
    int SegmentCount,
    int ImageCount,
    int GalleryCount,
    int GroupCount,
    int PerformerCount,
    int StudioCount);
public record TagGraphLinkDto(int SourceId, int TargetId);
public record TagGraphResponseDto(List<TagGraphNodeDto> Items, List<TagGraphLinkDto> Links, int TotalCount);

public record TagGroupDto(int Id, string Name, string? Description, string? Color, int SortOrder, int TagCount, string CreatedAt, string UpdatedAt);
public record TagGroupCreateDto(string Name, string? Description = null, string? Color = null, int? SortOrder = null);
public record TagGroupUpdateDto(string? Name = null, string? Description = null, string? Color = null, int? SortOrder = null);

public record TagApplicationDto(
    int Id,
    string HostType,
    int HostId,
    string? ContextType,
    int? ContextId,
    TagDto Tag,
    string SourceKey,
    string? SourceRunId,
    string? ModelKey,
    float? Confidence,
    double? TotalDurationSec,
    double? HostDurationSec,
    string AppliedAt);

public record TagApplicationCreateDto(
    string HostType,
    int HostId,
    int TagId,
    string SourceKey = "user",
    string? ContextType = null,
    int? ContextId = null,
    string? SourceRunId = null,
    string? ModelKey = null,
    float? Confidence = null,
    double? TotalDurationSec = null,
    double? HostDurationSec = null);

public record TagCreateDto(
    string Name,
    string? SortName,
    string? Description,
    bool Favorite,
    List<string>? Aliases,
    List<int>? ParentIds,
    List<int>? ChildIds,
    bool? ShowAsSegment = null,
    string? SegmentColorOverride = null,
    int? SegmentLaneOverride = null,
    string? Color = null,
    int? TagGroupId = null,
    double? MinOccurrenceSec = null,
    double? MinOccurrencePercent = null,
    Dictionary<string, object>? CustomFields = null,
    List<TagRemoteIdDto>? RemoteIds = null,
    bool Organized = false);
/// <summary>One alias to add to a tag, appended on the server so a concurrent change to its other aliases is kept.</summary>
public record TagAliasAddDto
{
    public string Alias { get; init; } = string.Empty;
}

/// <summary>One alias to add to a studio, appended on the server so a concurrent change to its other aliases is kept.</summary>
public record StudioAliasAddDto
{
    public string Alias { get; init; } = string.Empty;
}

public record TagUpdateDto(
    string? Name,
    string? SortName,
    string? Description,
    bool? Favorite,
    List<string>? Aliases,
    List<int>? ParentIds,
    List<int>? ChildIds,
    Dictionary<string, object>? CustomFields,
    bool? ShowAsSegment = null,
    string? SegmentColorOverride = null,
    int? SegmentLaneOverride = null,
    string? Color = null,
    int? TagGroupId = null,
    double? MinOccurrenceSec = null,
    double? MinOccurrencePercent = null,
    List<TagRemoteIdDto>? RemoteIds = null,
    bool? Organized = null,
    List<string>? ClearFields = null);

// ===== STUDIO DTOs =====
public record StudioDto(int Id, string Name, int? ParentId, string? ParentName, bool Favorite, string? Details, bool Organized,
    List<string> Urls, List<string> Aliases, List<TagDto> Tags, List<StudioRemoteIdDto> RemoteIds,
    int VideoCount, int ImageCount, int GalleryCount, int GroupCount, int PerformerCount, int ChildStudioCount, int AudioCount, int TextCount,
    string? ImagePath, Dictionary<string, object>? CustomFields, string CreatedAt, string UpdatedAt,
    List<FieldProvenanceDto>? FieldProvenance = null)
{
    // Not positional, see src/Cove.Sdk/README.md. What an import from a metadata server could not
    // do in full, such as another server's record of the same studio that could not be added.
    public IReadOnlyList<string>? ImportWarnings { get; init; }
}

public record StudioRemoteIdDto(string Endpoint, string RemoteId);

public record StudioCreateDto(string Name, int? ParentId, int? Rating, bool Favorite, string? Details, bool Organized,
    List<string>? Urls, List<string>? Aliases, List<int>? TagIds, List<StudioRemoteIdDto>? RemoteIds = null, Dictionary<string, object>? CustomFields = null);

public record StudioUpdateDto(string? Name, int? ParentId, int? Rating, bool? Favorite, string? Details, bool? Organized,
    List<string>? Urls, List<string>? Aliases, List<int>? TagIds, List<StudioRemoteIdDto>? RemoteIds,
    Dictionary<string, object>? CustomFields, List<string>? ClearFields = null);

// ===== GALLERY DTOs =====
public record GalleryDto(int Id, string? Title, string? Code, string? Date, string? Details, string? Photographer,
    bool Organized, int? StudioId, string? StudioName,
    List<string> Urls, List<TagDto> Tags, List<PerformerSummaryDto> Performers,
    int ImageCount, int VideoCount, List<int> VideoIds, string? FolderPath, List<GalleryFileInfoDto> Files,
    Dictionary<string, object>? CustomFields, string CreatedAt, string UpdatedAt,
    string? CoverPath = null, int? CoverImageId = null,
    string? BackCoverPath = null,
    List<FieldProvenanceDto>? FieldProvenance = null,
    // Filename/folder-name fallback for display when Title is null (scan no longer stores the
    // filename as Title). Prefers a zip-gallery file basename, else the folder name. Null when neither
    // is available; the UI falls back to "Gallery {id}".
    string? DisplayName = null);

public record GalleryFileInfoDto(int Id, string Path, long Size, string ModTime, List<FingerprintDto> Fingerprints);

public record GalleryCreateDto(string? Title, string? Code, [param: PartialDate] string? Date, string? Details, string? Photographer,
    int? Rating, bool Organized, int? StudioId, List<string>? Urls, List<int>? TagIds, List<int>? PerformerIds, List<int>? VideoIds, Dictionary<string, object>? CustomFields = null);

public record GalleryUpdateDto(string? Title, string? Code, [param: PartialDate] string? Date, string? Details, string? Photographer,
    int? Rating, bool? Organized, int? StudioId, List<string>? Urls, List<int>? TagIds, List<int>? PerformerIds,
    List<int>? VideoIds, Dictionary<string, object>? CustomFields, List<string>? ClearFields = null);

// ===== IMAGE DTOs =====
public record ImageDto(int Id, string? Title, string? Code, string? Details, string? Photographer,
    bool Organized, int? StudioId, string? StudioName, string? Date,
    List<string> Urls, List<TagDto> Tags, List<PerformerSummaryDto> Performers,
    int GalleryCount, List<int> GalleryIds, List<GallerySummaryDto> Galleries, List<GroupSummaryDto> Groups, List<ImageFileDto> Files, Dictionary<string, object>? CustomFields, string CreatedAt, string UpdatedAt,
    List<TagApplicationDto>? ContextTagApplications = null,
    List<FieldProvenanceDto>? FieldProvenance = null)
{
    /// <summary>
    /// On list entries, the ids of the item's tags; <c>Tags</c> is then empty. A list repeats the same
    /// few hundred tags across every item, so lists send ids and clients resolve them through the tag
    /// lookup. Null on detail responses, which carry the full tags.
    /// </summary>
    public List<int>? TagIds { get; init; }
}

public record ImageFileDto(int Id, string Path, string Basename, string Format, int Width, int Height, long Size);

public record ImageCreateDto(string? Title, string? Code, string? Details, string? Photographer,
    int? Rating, bool Organized, int? StudioId, [param: PartialDate] string? Date,
    List<string>? Urls, List<int>? TagIds, List<int>? PerformerIds, List<int>? GalleryIds, List<VideoGroupInputDto>? GroupIds, Dictionary<string, object>? CustomFields = null);

public record ImageUpdateDto(string? Title, string? Code, string? Details, string? Photographer,
    int? Rating, bool? Organized, int? StudioId, [param: PartialDate] string? Date,
    List<string>? Urls, List<int>? TagIds, List<int>? PerformerIds, List<int>? GalleryIds,
    List<VideoGroupInputDto>? GroupIds, Dictionary<string, object>? CustomFields, List<string>? ClearFields = null);

// ===== AUDIO DTOs =====
public record AudioDto(
    int Id, string? Title, string? Code, string? Details, bool Organized,
    int? StudioId, string? StudioName, string? Date,
    List<string> Urls, List<TagDto> Tags, List<PerformerSummaryDto> Performers,
    List<AudioTrackDto> Tracks, List<AudioFileDto> Files, List<GroupSummaryDto> Groups,
    Dictionary<string, object>? CustomFields, string CreatedAt, string UpdatedAt,
    int FileCount, double MaxDuration, bool HasVideoFiles, string? ImagePath = null,
    List<TagApplicationDto>? ContextTagApplications = null,
    List<FieldProvenanceDto>? FieldProvenance = null)
{
    /// <summary>
    /// On list entries, the ids of the item's tags; <c>Tags</c> is then empty. A list repeats the same
    /// few hundred tags across every item, so lists send ids and clients resolve them through the tag
    /// lookup. Null on detail responses, which carry the full tags.
    /// </summary>
    public List<int>? TagIds { get; init; }
}

public record AudioFileDto(
    int Id, string Path, string Basename, string Format, double Duration,
    string AudioCodec, long BitRate, int? SampleRate, int? Channels, long Size,
    bool HasVideoTrack);

public record AudioTrackDto(int Id, int OrderIndex, string? Title, double StartSec, double? EndSec);

public record AudioCreateDto(
    string? Title, string? Code, string? Details, bool Organized, int? StudioId,
    [param: PartialDate] string? Date, List<string>? Urls, List<int>? TagIds, List<int>? PerformerIds,
    List<VideoGroupInputDto>? GroupIds, Dictionary<string, object>? CustomFields = null);

public record AudioUpdateDto(
    string? Title, string? Code, string? Details, bool? Organized, int? StudioId,
    [param: PartialDate] string? Date, List<string>? Urls, List<int>? TagIds, List<int>? PerformerIds,
    List<VideoGroupInputDto>? GroupIds, Dictionary<string, object>? CustomFields,
    List<string>? ClearFields = null);

// ===== TEXT DTOs =====
public record TextDocumentDto(
    int Id, string? Title, string? Code, string? Details, bool Organized,
    int? StudioId, string? StudioName, string? Date,
    List<string> Urls, List<TagDto> Tags, List<PerformerSummaryDto> Performers,
    List<TextFileDto> Files, List<GroupSummaryDto> Groups,
    Dictionary<string, object>? CustomFields, string CreatedAt, string UpdatedAt,
    int FileCount, int? MaxWordCount, int? MaxPageCount, string? ImagePath = null,
    List<TagApplicationDto>? ContextTagApplications = null,
    List<FieldProvenanceDto>? FieldProvenance = null)
{
    /// <summary>
    /// On list entries, the ids of the item's tags; <c>Tags</c> is then empty. A list repeats the same
    /// few hundred tags across every item, so lists send ids and clients resolve them through the tag
    /// lookup. Null on detail responses, which carry the full tags.
    /// </summary>
    public List<int>? TagIds { get; init; }
}

public record TextFileDto(
    int Id, string Path, string Basename, string Format, int? PageCount,
    int? WordCount, string? ExcerptText, long Size);

public record TextContentDto(string Format, string RenderMode, string Content);

public record TextDocumentCreateDto(
    string? Title, string? Code, string? Details, bool Organized, int? StudioId,
    [param: PartialDate] string? Date, List<string>? Urls, List<int>? TagIds, List<int>? PerformerIds,
    List<VideoGroupInputDto>? GroupIds, Dictionary<string, object>? CustomFields = null);

public record TextDocumentUpdateDto(
    string? Title, string? Code, string? Details, bool? Organized, int? StudioId,
    [param: PartialDate] string? Date, List<string>? Urls, List<int>? TagIds, List<int>? PerformerIds,
    List<VideoGroupInputDto>? GroupIds, Dictionary<string, object>? CustomFields,
    List<string>? ClearFields = null);

// ===== GROUP DTOs =====
public record GroupDto(int Id, string Name, string? Aliases, string? Date,
    int? StudioId, string? StudioName, string? Director, string? Description,
    List<string> Urls, List<TagDto> Tags, int VideoCount, int ItemCount, bool IsCompilation, int SubGroupCount, int ContainingGroupCount,
    Dictionary<string, object>? CustomFields, string CreatedAt, string UpdatedAt,
    string? FrontImagePath, string? BackImagePath,
    GroupKind Kind = GroupKind.Static,
    string? QuerySourceKey = null,
    string? QueryJson = null,
    string? LastResolvedAt = null,
    int? CachedItemCount = null,
    bool ShowInVideoLists = false,
    List<string>? AllowedHostTypes = null,
    int SortOrder = 0,
    int ImageCount = 0,
    int AudioCount = 0,
    int TextCount = 0,
    int GalleryCount = 0,
    int PerformerCount = 0,
    int StudioCount = 0,
    int TagItemCount = 0,
    int FaceCount = 0,
    int SegmentCount = 0,
    List<FieldProvenanceDto>? FieldProvenance = null)
{
    /// <summary>
    /// Where this group sits in the group that contains it, in the sequence its items share. Set only
    /// when the group is listed as a sub-group.
    /// </summary>
    public int? OrderIndexInParent { get; init; }
}

public record GroupSummaryDto(int Id, string Name, int VideoIndex);

public record GroupItemDto(
    int Id,
    int GroupId,
    int OrderIndex,
    GroupItemKind Kind,
    int? VideoId,
    string? VideoTitle,
    string HostType,
    int HostId,
    int? ImageId,
    string? ImageTitle,
    int? ChildGroupId,
    string? ChildGroupName,
    double? StartSec,
    double? EndSec,
    string? Title,
    string? Notes,
    string? SourceSpanKey,
    int? SourceProfileId,
    string? SourceQueryJson,
    string? SnapshotAt,
    string CreatedAt,
    string UpdatedAt);

public record GroupItemCreateDto(
    int OrderIndex,
    GroupItemKind Kind,
    int? VideoId,
    string? HostType,
    int? HostId,
    double? StartSec,
    double? EndSec,
    string? Title,
    string? Notes,
    string? SourceSpanKey,
    int? SourceProfileId,
    string? SourceQueryJson = null);

public record GroupItemUpdateDto(
    int OrderIndex,
    GroupItemKind Kind,
    double? StartSec,
    double? EndSec,
    string? Title,
    string? Notes);

public record GroupItemsReorderDto(List<int> Ids, int StartIndex = 0);

/// <summary>One of a group's direct contents: <c>Kind</c> is "item" (a group item id) or "group" (a sub-group id).</summary>
public record GroupContentRefDto(string Kind, int Id);

/// <summary>
/// The listed contents in their new order. They take the places they hold between them now; anything
/// not listed stays where it is.
/// </summary>
public record GroupContentsReorderDto(List<GroupContentRefDto> Entries);

public record GroupItemsRemoveHostsDto(GroupItemKind Kind, List<int> HostIds);

public record GroupItemSpanInputDto(
    string? SpanKey,
    int? VideoId,
    double? StartSec,
    double? EndSec,
    string? Title,
    int? ProfileId,
    SegmentSpanDerivedQueryDto? DerivedQuery = null);

public record GroupItemsFromSpansDto(List<GroupItemSpanInputDto> Spans);

public record GroupPlaybackManifestItemDto(
    int GroupItemId,
    string HostType,
    int HostId,
    int? VideoId,
    int? AudioId,
    int? ImageId,
    int? TextId,
    int? SegmentId,
    string? VideoTitle,
    string Src,
    double StartSec,
    double? EndSec,
    double? DurationSec,
    double? DisplayDurationSec,
    string? PosterPath,
    string? Title,
    string? Format = null,
    bool HasVideoTrack = false)
{
    /// <summary>The sub-group this item is played from. Null for the requested group's own items.</summary>
    public int? SourceGroupId { get; init; }

    /// <summary>Name of the sub-group this item is played from. Null for the requested group's own items.</summary>
    public string? SourceGroupName { get; init; }

    /// <summary>
    /// The direct sub-group of the requested group this item is reached through: the same as
    /// <see cref="SourceGroupId"/> unless the item is nested deeper. Null for the group's own items.
    /// </summary>
    public int? SourceTopGroupId { get; init; }
}

public record GroupPlaybackManifestDto(List<GroupPlaybackManifestItemDto> Items);

public record GroupCreateDto(string Name, string? Aliases, [param: PartialDate] string? Date,
    int? Rating, int? StudioId, string? Director, string? Description,
    List<string>? Urls, List<int>? TagIds, Dictionary<string, object>? CustomFields = null,
    GroupKind? Kind = null,
    string? QuerySourceKey = null,
    string? QueryJson = null,
    bool? ShowInVideoLists = null,
    List<string>? AllowedHostTypes = null,
    int? SortOrder = null);

public record GroupUpdateDto(string? Name, string? Aliases, [param: PartialDate] string? Date,
    int? Rating, int? StudioId, string? Director, string? Description,
    List<string>? Urls, List<int>? TagIds, Dictionary<string, object>? CustomFields,
    GroupKind? Kind = null,
    string? QuerySourceKey = null,
    string? QueryJson = null,
    bool? ShowInVideoLists = null,
    List<string>? AllowedHostTypes = null,
    int? SortOrder = null,
    List<string>? ClearFields = null);

public record GroupQueryUpdateDto(string QuerySourceKey, string? QueryJson = null, int? CacheTtlSec = null);

// ===== SHARED DTOs =====
public record VideoFileDto(int Id, string Path, string Basename, string Format,
    int Width, int Height, double Duration, string VideoCodec, string AudioCodec,
    double FrameRate, long BitRate, long Size, List<FingerprintDto> Fingerprints,
    List<CaptionDto>? Captions = null)
{
    /// <summary>
    /// Why generation cannot read this source - almost always an incomplete download. Null when the
    /// file is fine. Added as an init property rather than a positional parameter: widening the
    /// primary constructor would change its arity and break every extension already compiled
    /// against the current shape (see the Compatibility / ABI section of src/Cove.Sdk/README.md).
    /// </summary>
    public string? SourceUnreadableReason { get; init; }

    /// <summary>
    /// Stream details the scanner read with ffprobe. List responses leave out the track lists. An init property
    /// for the same reason as <see cref="SourceUnreadableReason"/>.
    /// </summary>
    public VideoFileProbeDto? Probe { get; init; }
}

/// <summary>
/// Stream details of a video file. Each value is null when ffprobe did not report it or the file has not been
/// probed by a scanner that reads it. Init properties, so values can be added without breaking extensions.
/// </summary>
public record VideoFileProbeDto
{
    public int ProbeVersion { get; init; }
    public string? VideoCodecTag { get; init; }
    public string? VideoProfile { get; init; }
    public int? VideoLevel { get; init; }
    public string? PixelFormat { get; init; }
    public int? BitDepth { get; init; }
    public string? ColorTransfer { get; init; }
    public string? ColorPrimaries { get; init; }
    public long? VideoBitRate { get; init; }
    public string? FieldOrder { get; init; }
    public bool? IndexAtStart { get; init; }
    public List<VideoFileAudioTrackDto>? AudioTracks { get; init; }
    public List<VideoFileSubtitleTrackDto>? SubtitleTracks { get; init; }
}

public record VideoFileAudioTrackDto
{
    public string Codec { get; init; } = string.Empty;
    public string? Profile { get; init; }
    public int? Channels { get; init; }
    public string? ChannelLayout { get; init; }
    public int? SampleRate { get; init; }
    public long? BitRate { get; init; }
    public string? Language { get; init; }
    public string? Title { get; init; }
    public bool IsDefault { get; init; }
    public bool IsCommentary { get; init; }
    public bool IsDub { get; init; }
    public bool IsOriginal { get; init; }
    public bool IsHearingImpaired { get; init; }
    public bool IsVisualImpaired { get; init; }
}

public record VideoFileSubtitleTrackDto
{
    public string Codec { get; init; } = string.Empty;
    public string? Language { get; init; }
    public string? Title { get; init; }
    public bool IsDefault { get; init; }
    public bool IsForced { get; init; }
    public bool IsCommentary { get; init; }
    public bool IsDub { get; init; }
    public bool IsOriginal { get; init; }
    public bool IsHearingImpaired { get; init; }
    public bool IsVisualImpaired { get; init; }
}

public record CaptionDto(int Id, string LanguageCode, string CaptionType, string Filename);

public record FingerprintDto(string Type, string Value);

public record FileBackedCreateDto(string FilePath);

public record TagSummaryDto(int Id, string Name);

public sealed record ResolvedSpan(
    string SpanKey,
    SegmentHostType HostType,
    int HostId,
    double StartSec,
    double EndSec,
    string? SourceKey,
    string? Kind,
    int? TagId,
    string? TagName,
    string? ColorHint,
    int? Lane,
    bool CollapsedToInstant,
    IReadOnlyList<int> SegmentIds);

public record ResolvedSpanIntervalDto(double StartSec, double EndSec);

public record ResolvedSpanDetailDto(
    ResolvedSpan Span,
    int VideoId,
    string? VideoTitle,
    IReadOnlyList<ResolvedSpanIntervalDto> Intervals,
    int ProfileId,
    int ProfileVersion);

public record VideoResolvedSpansDto(
    IReadOnlyList<ResolvedSpan> Spans,
    int ProfileId,
    int ProfileVersion);

public record ResolvedSpanListDto(IReadOnlyList<ResolvedSpan> Spans);

public record SegmentSpanOperandDto(
    string? SourceKey,
    string? Kind,
    List<int>? TagIds,
    float? MinConfidence,
    List<long>? RefIds = null);

public record SegmentSpanQueryRequestDto(
    int? Profile,
    string Operator,
    List<SegmentSpanOperandDto> Operands,
    double? MergeGapSec,
    double? MinDurationSec);

public record SegmentDisplayProfileDto(
    int Id,
    string Name,
    string? Description,
    int? UserId,
    bool IsSystem,
    bool IsDefault,
    int Version,
    string CreatedAt,
    string UpdatedAt);

public record SegmentDisplayProfileCreateDto(
    string Name,
    string? Description,
    bool IsDefault);

public record SegmentDisplayProfileUpdateDto(
    string Name,
    string? Description);

public record SegmentDistinctValueDto(
    string Value,
    int Count);

public record SegmentDisplayProfilePreviewRequestDto(
    int VideoId,
    List<SegmentDisplayRuleCreateDto> Rules);

// ===== Segment Span Search =====

public record SegmentSpanDerivedQueryDto(
    string Operator,
    List<SegmentSpanOperandDto> Operands,
    double? MergeGapSec,
    double? MinDurationSec);

public record SegmentSpanCombination(
    bool MatchAny,
    List<SegmentSpanSearchRequestDto> Included,
    List<SegmentSpanSearchRequestDto> Excluded);

public record SegmentSpanSearchRequestDto(
    int? Profile,
    SegmentSpanDerivedQueryDto? DerivedQuery,
    int? Page,
    int? PerPage,
    string? Sort,
    string? Direction,
    string? Q,
    string? VideoTitle,
    int[]? VideoIds,
    int[]? ExcludeVideoIds,
    int[]? TagIds = null,
    string? Kind = null,
    string? SourceKey = null,
    long[]? RefIds = null,
    int[]? PerformerIds = null,
    float? Confidence = null,
    float? Confidence2 = null,
    string? ConfidenceModifier = null,
    double? DurationSec = null,
    double? DurationSec2 = null,
    string? DurationModifier = null,
    string? Title = null,
    string? TitleModifier = null,
    string? HostType = null,
    string? SourceCategory = null,
    string? SourceRunId = null,
    string? SourceRunIdModifier = null,
    string? ColorHint = null,
    string? ColorHintModifier = null,
    bool? HasImage = null,
    bool? HasPayload = null,
    double? StartSec = null,
    double? StartSec2 = null,
    string? StartSecModifier = null,
    double? EndSec = null,
    double? EndSec2 = null,
    string? EndSecModifier = null,
    string? CreatedAt = null,
    string? CreatedAt2 = null,
    string? CreatedAtModifier = null,
    string? UpdatedAt = null,
    string? UpdatedAt2 = null,
    string? UpdatedAtModifier = null,
    int? Seed = null,
    int? TagDepth = null,
    int[]? VideoTagIds = null,
    int? VideoTagDepth = null)
{
    public SegmentSpanCombination? Combination { get; init; }
}

public record SegmentSpanSearchResultItemDto(
    ResolvedSpan Span,
    int VideoId,
    string? VideoTitle,
    string? VideoUpdatedAt,
    int ProfileId)
{
    /// <summary>
    /// The segment whose image the span shows: its earliest-starting segment, whose cover frame is closest
    /// to where hovering the span starts playing.
    /// </summary>
    public int? CoverSegmentId { get; init; }

    /// <summary>
    /// Version of the span's cover image: the UpdatedAt of <see cref="CoverSegmentId"/>. Choosing a cover
    /// touches the segment, not its video.
    /// </summary>
    public string? CoverVersion { get; init; }

    // The face or performer a face or performer span refers to, read from its first segment. Null for every
    // other span, derived-query spans included.
    public SegmentSpanReferenceDto? Reference { get; init; }

    // The highest confidence among the span's segments, the value the segment_confidence sort orders by.
    // Null when none of them has one, and for every derived-query span.
    public float? Confidence { get; init; }
}

public sealed record SegmentSpanReferenceDto
{
    public int? FaceId { get; init; }
    public string? FaceLabel { get; init; }
    public string? FaceSourceKey { get; init; }
    public int? PerformerId { get; init; }
    public string? PerformerName { get; init; }
}

public record SegmentSpanSearchResponseDto(
    IReadOnlyList<SegmentSpanSearchResultItemDto> Items,
    // TotalCount is exact when known cheaply (the full result was materialized this request); it is -1
    // when the page was served via early termination without resolving every video — in that case the
    // caller should use HasMore for navigation and fetch the exact total from the spans/count endpoint.
    int TotalCount,
    int Page,
    int PerPage,
    bool HasMore = false)
{
    /// <summary>
    /// How many videos' spans were still being brought up to date when this page was read: the first
    /// build after an upgrade, a rebuild after the profile's rules changed, or a bulk import. The page
    /// and its total can be incomplete until it reaches zero. Always zero for a derived query.
    /// </summary>
    public int PendingVideoCount { get; init; }
}

public record SegmentSpanCountResponseDto(int TotalCount, double Duration)
{
    /// <summary>See <see cref="SegmentSpanSearchResponseDto.PendingVideoCount"/>.</summary>
    public int PendingVideoCount { get; init; }
}

public static class ResolvedSpanKeys
{
    public static string Create(int videoId, int profileId, string? sourceKey, string? kind, int? tagId, double startSec, double endSec)
    {
        var payload = $"v1|{videoId}|{profileId}|{sourceKey ?? string.Empty}|{kind ?? string.Empty}|{tagId?.ToString() ?? string.Empty}|{ToMilliseconds(startSec)}|{ToMilliseconds(endSec)}";
        var hashBytes = SHA1.HashData(Encoding.UTF8.GetBytes(payload));
        return Convert.ToHexString(hashBytes[..8]).ToLowerInvariant();
    }

    public static string CreateDerivedQuery(string? kind, double startSec, double endSec)
        => $"dq-{NormalizeDerivedKind(kind)}-{ToMilliseconds(startSec)}-{ToMilliseconds(endSec)}";

    public static bool TryParseDerivedQuery(string spanKey, out string kind, out double startSec, out double endSec)
    {
        kind = string.Empty;
        startSec = 0;
        endSec = 0;

        if (string.IsNullOrWhiteSpace(spanKey))
            return false;

        var parts = spanKey.Split('-', 4, StringSplitOptions.None);
        if (parts.Length != 4 || !string.Equals(parts[0], "dq", StringComparison.Ordinal))
            return false;

        if (string.IsNullOrWhiteSpace(parts[1]))
            return false;

        if (!long.TryParse(parts[2], out var startMs) || !long.TryParse(parts[3], out var endMs))
            return false;

        kind = parts[1];
        startSec = startMs / 1000d;
        endSec = endMs / 1000d;
        return true;
    }

    private static long ToMilliseconds(double seconds) => (long)Math.Round(seconds * 1000, MidpointRounding.AwayFromZero);

    private static string NormalizeDerivedKind(string? kind) =>
        string.IsNullOrWhiteSpace(kind) ? "derived" : kind.Trim().ToLowerInvariant();
}

public record SegmentDto(
    int Id,
    SegmentHostType HostType,
    int HostId,
    double StartSec,
    double? EndSec,
    int? TagId,
    string? TagName,
    string? Kind,
    long? RefId,
    JsonElement? Payload,
    string SourceKey,
    string? SourceRunId,
    float? Confidence,
    string? Title,
    string? ColorHint,
    string CreatedAt,
    string UpdatedAt,
    List<FieldProvenanceDto>? FieldProvenance = null);

public record SegmentRecordDto(
    int Id,
    SegmentHostType HostType,
    int HostId,
    string? HostTitle,
    double StartSec,
    double? EndSec,
    int? TagId,
    string? TagName,
    string? Kind,
    long? RefId,
    string? RefLabel,
    int? PerformerId,
    string? PerformerName,
    JsonElement? Payload,
    string SourceKey,
    string? SourceRunId,
    float? Confidence,
    string? Title,
    string? ColorHint,
    string CreatedAt,
    string UpdatedAt,
    List<FieldProvenanceDto>? FieldProvenance = null)
{
    /// <summary>
    /// A segment library row as the API returns it. The segments endpoints and extensions that list
    /// segments through <see cref="Interfaces.ISegmentRepository"/> map rows the same way.
    /// </summary>
    public static SegmentRecordDto FromLibraryItem(Interfaces.SegmentLibraryItem item, IReadOnlyList<FieldProvenanceDto>? fieldProvenance = null) => new(
        item.Segment.Id,
        item.Segment.HostType,
        item.Segment.HostId,
        item.VideoTitle,
        item.Segment.StartSec,
        item.Segment.EndSec,
        item.Segment.TagId,
        item.TagName,
        item.Segment.Kind,
        item.Segment.RefId,
        item.RefLabel,
        item.PerformerId,
        item.PerformerName,
        item.Segment.Payload != null ? item.Segment.Payload.RootElement.Clone() : (JsonElement?)null,
        item.Segment.SourceKey,
        item.Segment.SourceRunId,
        item.Segment.Confidence,
        item.Segment.Title,
        item.Segment.ColorHint,
        item.Segment.CreatedAt.ToString("o"),
        item.Segment.UpdatedAt.ToString("o"),
        fieldProvenance?.ToList());
}

public record SegmentCreateDto(
    double StartSec,
    double? EndSec,
    int? TagId,
    string? Kind,
    long? RefId,
    JsonElement? Payload,
    string? SourceKey,
    string? SourceRunId,
    float? Confidence,
    string? Title,
    string? ColorHint);

public record SegmentUpdateDto(
    double StartSec,
    double? EndSec,
    int? TagId,
    string? Kind,
    long? RefId,
    JsonElement? Payload,
    string SourceKey,
    string? SourceRunId,
    float? Confidence,
    string? Title,
    string? ColorHint);

public record SegmentDisplayRuleDto(
    int Id,
    string? SourceKey,
    string? Kind,
    int? TagId,
    string? TagName,
    string? TagCategory,
    SegmentHostType? HostType,
    bool Visible,
    float? MinConfidence,
    double? MinDurationSec,
    double? MergeGapSec,
    bool CollapseToInstant,
    string? ColorOverride,
    int? Lane,
    int? Priority,
    int? UserId,
    string CreatedAt,
    string UpdatedAt);

public record SegmentDisplayRuleCreateDto(
    string? SourceKey,
    string? Kind,
    int? TagId,
    string? TagCategory,
    SegmentHostType? HostType,
    bool Visible,
    float? MinConfidence,
    double? MinDurationSec,
    double? MergeGapSec,
    bool CollapseToInstant,
    string? ColorOverride,
    int? Lane,
    int? Priority);

public record SegmentDisplayRuleUpdateDto(
    string? SourceKey,
    string? Kind,
    int? TagId,
    string? TagCategory,
    SegmentHostType? HostType,
    bool Visible,
    float? MinConfidence,
    double? MinDurationSec,
    double? MergeGapSec,
    bool CollapseToInstant,
    string? ColorOverride,
    int? Lane,
    int? Priority);

/// <summary>
/// A profile's complete rule list, saved in one transaction so the profile is rebuilt once. A rule with an
/// <c>Id</c> updates that rule, one without adds a rule, and the profile's rules left out are deleted.
/// <c>ExpectedVersion</c> is the profile version the list was edited from; the save is refused with 409 if
/// the rules have changed since.
/// </summary>
public record SegmentDisplayRulesReplaceDto(
    int ExpectedVersion,
    List<SegmentDisplayRuleReplaceItemDto> Rules);

/// <summary>A rule as it is created, plus the id of the rule it replaces, if any.</summary>
public record SegmentDisplayRuleReplaceItemDto(
    int? Id,
    string? SourceKey,
    string? Kind,
    int? TagId,
    string? TagCategory,
    SegmentHostType? HostType,
    bool Visible,
    float? MinConfidence,
    double? MinDurationSec,
    double? MergeGapSec,
    bool CollapseToInstant,
    string? ColorOverride,
    int? Lane,
    int? Priority)
    : SegmentDisplayRuleCreateDto(SourceKey, Kind, TagId, TagCategory, HostType, Visible, MinConfidence, MinDurationSec, MergeGapSec, CollapseToInstant, ColorOverride, Lane, Priority);

/// <summary>The profile and its rules after a save; <c>Changed</c> is false when the save matched what was stored.</summary>
public record SegmentDisplayRulesSavedDto(
    SegmentDisplayProfileDto Profile,
    IReadOnlyList<SegmentDisplayRuleDto> Rules,
    bool Changed);

public record DetectionDto(
    int Id,
    DetectionHostType HostType,
    int HostId,
    double? ObservedAtSec,
    int FrameWidth,
    int FrameHeight,
    string Class,
    float Score,
    float X,
    float Y,
    float W,
    float H,
    JsonElement? Extra,
    string? RefKind,
    long? RefId,
    string? GroupKey,
    string SourceKey,
    string? SourceRunId,
    string CreatedAt,
    string UpdatedAt);

public record DetectionCreateDto(
    double? ObservedAtSec,
    int FrameWidth,
    int FrameHeight,
    string Class,
    float Score,
    float X,
    float Y,
    float W,
    float H,
    JsonElement? Extra,
    string? RefKind,
    long? RefId,
    string? GroupKey,
    string? SourceKey,
    string? SourceRunId);

public record DetectionUpdateDto(
    double? ObservedAtSec,
    int FrameWidth,
    int FrameHeight,
    string Class,
    float Score,
    float X,
    float Y,
    float W,
    float H,
    JsonElement? Extra,
    string? RefKind,
    long? RefId,
    string? GroupKey,
    string SourceKey,
    string? SourceRunId);

public record FaceDto(
    int Id,
    string? Label,
    int? PerformerId,
    string? PerformerName,
    string? CoverImageUrl,
    bool Ignored,
    int? MergedIntoFaceId,
    int DetectionCount,
    int VideoCount,
    int ImageCount,
    string? PrimarySourceKey,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    int AppearanceCount = 0,
    int FrameSampleCount = 0,
    FaceTopSuggestionDto? TopSuggestion = null,
    List<FieldProvenanceDto>? FieldProvenance = null,
    // 1-based position of this face among all (non-merged) faces linked to the same performer, with the
    // total. Lets the UI disambiguate "<performer> 1/2/3…" when a performer has multiple linked faces.
    // 0/0 when unlinked or when the ordinal wasn't computed for this response.
    int PerformerFaceIndex = 0,
    int PerformerFaceCount = 0);

public record FaceCreateDto(
    string? Label,
    int? PerformerId,
    bool Ignored,
    string? PrimarySourceKey);

public record FaceUpdateDto(
    string? Label,
    int? PerformerId,
    bool Ignored,
    string? PrimarySourceKey);

public record FaceLinkDto(int? PerformerId, bool SetPerformerImage = false)
{
    public int? AssignmentFindingId { get; init; }
    public string? AssignmentVersion { get; init; }
}

public record FaceBatchLinkTopSuggestionDto(
    IReadOnlyList<int> FaceIds,
    // When true, top suggestions that are reference (SAIE) matches without a local performer are
    // created via their provider (which may scrape a configured metadata server) and then linked.
    // When false (default) such faces are skipped.
    bool CreateFromReference = false,
    // A face whose top matches conflict (the same face matched two or more different performers) is
    // skipped unless LinkConflicting is true. When linking conflicts, MergeConflicting merges every
    // competing match into the top one; otherwise the single top match is linked directly.
    bool LinkConflicting = false,
    bool MergeConflicting = false);

/// <summary>
/// Links reviewed faces to one chosen performer, and remembers the faces the reviewer skipped as not
/// being that performer (a per-user reject decision, the same one a rejected suggestion records).
/// A face in <see cref="FaceIds"/> that the user already marked as not this performer is left alone; to link
/// it the reviewer lists it in <see cref="OverrideRejectFaceIds"/>, which links it and turns the reject into
/// an accept. An override gets the same checks as any face to link: a merged, ignored or already linked face is
/// left alone. A face in both <see cref="FaceIds"/> and <see cref="OverrideRejectFaceIds"/> is taken as an
/// override; a face in both <see cref="OverrideRejectFaceIds"/> and <see cref="RejectFaceIds"/> is refused, and
/// so is the request.
/// </summary>
public record FaceBatchLinkDto(
    int PerformerId,
    IReadOnlyList<int> FaceIds,
    IReadOnlyList<int>? RejectFaceIds = null,
    IReadOnlyList<int>? OverrideRejectFaceIds = null)
{
    public string? ReviewCategory { get; init; }
}

public record FaceReviewItemDto(FaceDto Face, float? Distance)
{
    public FaceReviewSupport? Support { get; init; }
}

public record FaceBatchLinkResultDto(
    IReadOnlyList<int> Linked,
    IReadOnlyList<int> Rejected,
    IReadOnlyList<FaceBatchSkippedDto> Skipped,
    IReadOnlyList<FaceBatchFailedDto> Failed);

public record FaceBatchDeleteDto(IReadOnlyList<int> FaceIds);

public record FaceBatchOperationResultDto(
    IReadOnlyList<int> Succeeded,
    IReadOnlyList<FaceBatchSkippedDto> Skipped,
    IReadOnlyList<FaceBatchFailedDto> Failed);

public record FaceBatchSkippedDto(int FaceId, string Reason);

public record FaceBatchFailedDto(int FaceId, string Error);

public record FaceCreatePerformerDto(
    string Name,
    bool SetPerformerImage = true);

public record FaceHostFaceDto(
    int Id,
    string? Label,
    int? PerformerId,
    string? PerformerName,
    string? CoverImageUrl,
    int AppearanceCount,
    int FrameSampleCount,
    int VideoCount,
    int ImageCount,
    double? FirstSeenAtSec,
    double? LastSeenAtSec,
    float? TopConfidence,
    // How many separate appearances (tracked face runs) this face has on THIS host, as opposed to the
    // library-wide AppearanceCount above. More than one means the face was detected as several distinct
    // runs here, which is what makes a within-host split meaningful.
    int HostTrackCount = 1)
{
    public string? SuggestedPerformerName { get; init; }
    public string? PrimarySourceKey { get; init; }
}

/// <summary>
/// One tracked appearance of a face on a single host, as reported by an <c>IFaceOccurrenceEditor</c>.
/// <paramref name="GroupKey"/> identifies it for a split; <paramref name="RepresentativeDetectionId"/>
/// is its best detection, renderable through the existing detection-crop stream route.
/// </summary>
public record FaceHostTrackDto(
    string GroupKey,
    double? FirstSeenSeconds,
    double? LastSeenSeconds,
    int SampleCount,
    int DetectionCount,
    double? RepresentativeFrameSeconds,
    float? TopConfidence,
    int? RepresentativeDetectionId,
    // Which person the provider believes this appearance belongs to, among those sharing the face on
    // this host. 0 is the most-represented. Lets a caller offer a split rather than ask for one.
    int SuggestedGroup = 0);

public record FaceSplitDto(string HostType, int HostId, IReadOnlyList<string> GroupKeys);

public record FaceOccurrenceHostDto(string HostType, int HostId);

public record FaceOccurrenceSplitResultDto(
    bool FaceFound,
    bool HostHadFace,
    bool GroupKeysMatched,
    bool WouldEmptyFace,
    int MovedAppearanceCount,
    int MovedDetectionCount,
    int MovedSegmentCount,
    int MovedEmbeddingCount,
    int TargetFaceId,
    bool CreatedNewFace,
    bool MergedIntoExistingFace);

public record FaceNotPresentResultDto(
    bool FaceFound,
    bool HostHadFace,
    int MovedHostCount,
    int? TargetFaceId,
    bool CreatedNewFace,
    bool MergedIntoTarget,
    bool SourceFaceEmptied);

/// <summary>
/// Appearances of a face to move off it, and optionally the performer they really are. A host with no
/// <see cref="FaceMoveAppearancesHostDto.GroupKeys"/> moves everything the face has there.
/// </summary>
public record FaceMoveAppearancesDto(IReadOnlyList<FaceMoveAppearancesHostDto> Moves, int? PerformerId = null)
{
    /// <summary>
    /// A face that an earlier part of the same move created and linked to <see cref="PerformerId"/>. A long move can be
    /// sent in parts; the faces this part creates are combined into that one, so one person ends up with one new face.
    /// Ignored when that face is no longer linked to the performer.
    /// </summary>
    public int? CombineWithFaceId { get; init; }
}

public record FaceMoveAppearancesHostDto(string HostType, int HostId, IReadOnlyList<string>? GroupKeys = null)
{
    /// <summary>
    /// The appearances that <see cref="GroupKeys"/> stood for when the user chose them. A key is only a number within a
    /// file, so another analysis can give it to someone else. Nothing on the host moves unless the keys still name
    /// exactly these.
    /// </summary>
    public IReadOnlyList<int>? AppearanceIds { get; init; }
}

public record FaceMoveAppearancesResultDto(IReadOnlyList<FaceMoveAppearancesOutcomeDto> Outcomes);

/// <summary>What happened to the appearances asked to move on one video or image.</summary>
public record FaceMoveAppearancesOutcomeDto(
    string HostType,
    int HostId,
    int? TargetFaceId,
    bool CreatedNewFace,
    // Nothing was left to move: an earlier move in the same request had already taken these along.
    bool AlreadyMoved,
    string? LinkedPerformerName,
    string? Error);

/// <summary>What the installed face providers can do, so the UI shows only actions that will work.</summary>
public record FaceCapabilitiesDto(bool CanEditOccurrences, bool CanSuggest)
{
    public bool CanGroupSuggestions { get; init; }
    public bool CanReviewHeldFaces { get; init; }
}

public record FaceMergeDto(int TargetFaceId);

/// <summary>A face that was merged into the face being looked at, and whether that merge can be undone.</summary>
public record FaceMergedFaceDto(
    int Id,
    string? Label,
    DateTime? MergedAt,
    // In a few words what made the merge: the user, or what a face provider says about its own merge.
    string? Cause,
    bool CanUndo);

public record FaceIgnoreDto(bool Ignored);

public record FaceDeleteImpactDto(
    int DetectionCount,
    int EmbeddingCount,
    int SegmentCount,
    bool HasCoverImage,
    int ReleasedMergedFaceCount);

public record FaceSuggestionDecisionDto(
    int PerformerId,
    string Decision,
    bool SetPerformerImage = false,
    // The other competing matches when Decision is "merge". Each id mirrors PerformerId (a real performer
    // id or a provider-encoded reference id). Null/empty for accept and reject.
    IReadOnlyList<int>? SecondaryPerformerIds = null,
    // Set when accepting a reference (metadata-server) match that resolved to an existing local performer
    // (PerformerId is the positive local id). The host records this server's remote id on that performer
    // and, when ReferenceUpdateMetadata is true, scrapes the server to refresh it.
    string? ReferenceEndpoint = null,
    string? ReferenceExternalId = null,
    bool ReferenceUpdateMetadata = false);

public record FaceSuggestionEvidenceDto(
    int FaceId,
    string? ThumbnailUrl,
    float Similarity);

public record FaceSuggestionDto(
    int PerformerId,
    string PerformerName,
    string? CoverImageUrl,
    float Confidence,
    string Why,
    IReadOnlyList<FaceSuggestionEvidenceDto> Evidence,
    int? LocalPerformerId = null,
    string? ExternalUrl = null,
    bool LocalPerformerHasImage = false,
    bool LocalPerformerIsLocalOnly = false,
    // Set when 2+ reference matches from different sources compete for the same face. All competing
    // suggestions for a face share the same id, so the UI can group them into a single "possible
    // duplicate" choice (use one, use the other, or merge them).
    string? ConflictGroupId = null,
    // True when this is a reference (metadata-server) match and linking it will scrape/refresh the
    // performer from that server (the "Update existing performers from metadata servers" setting is on).
    // The compare UI hides the "use face image for this local performer" option in that case, since the
    // performer's image will come from the metadata server instead.
    bool ReferenceWillRefreshFromMetadata = false,
    // For a reference (metadata-server) match, the originating server's GraphQL endpoint and that
    // server's id for this performer. Carried back on accept so the host can record the remote id on the
    // (possibly already-existing) local performer and, when enabled, scrape it. Null for non-reference
    // suggestions.
    string? ReferenceEndpoint = null,
    string? ReferenceExternalId = null);

public record FaceSimilarDto(
    int Id,
    string? Label,
    int? PerformerId,
    string? PerformerName,
    string? CoverImageUrl,
    bool Ignored,
    int? MergedIntoFaceId,
    int DetectionCount,
    int VideoCount,
    int ImageCount,
    string? PrimarySourceKey,
    DateTime CreatedAt,
    DateTime UpdatedAt,
    int AppearanceCount,
    int FrameSampleCount,
    float Distance)
{
    // An init property rather than a positional parameter, so extensions built against the
    // earlier constructor keep binding to it.
    /// <summary>
    /// The current user has rejected this face for the performer linked to the face the similar
    /// faces were searched from.
    /// </summary>
    public bool RejectedForSourcePerformer { get; init; }
    public int? SourceSamples { get; init; }
    public int? MatchSamples { get; init; }
}

public record EmbeddingDto(
    int Id,
    EmbeddingHostType HostType,
    int HostId,
    string Kind,
    string? KindFamily,
    EmbeddingModality Modality,
    bool IsSemantic,
    int Dim,
    float[] Vector,
    int SectionIndex,
    double? StartSec,
    double? EndSec,
    string SourceKey,
    string? SourceRunId,
    JsonElement? Meta,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public record EmbeddingSearchRequestDto(
    string? QueryText,
    float[]? QueryVector,
    string? Kind,
    string? KindFamily,
    EmbeddingHostType? HostType,
    int? HostId,
    EmbeddingModality? Modality,
    bool? IsSemantic,
    string? SourceKey,
    int K = 20);

public record EmbeddingSearchResultDto(
    int EmbeddingId,
    EmbeddingHostType HostType,
    int HostId,
    string Kind,
    string? KindFamily,
    EmbeddingModality Modality,
    bool IsSemantic,
    int SectionIndex,
    double? StartSec,
    double? EndSec,
    string SourceKey,
    string? SourceRunId,
    float Distance);

public record AiRunDto(
    int Id,
    string RunKey,
    string SourceKey,
    AiRunTargetType TargetType,
    int TargetId,
    string? Trigger,
    string? JobId,
    AiRunStatus Status,
    DateTime StartedAt,
    DateTime? CompletedAt,
    string? LoadPolicy,
    double? FrameIntervalSec,
    bool? Vr,
    JsonElement? Request,
    JsonElement? Models,
    JsonElement? Summary,
    string? Error,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public record AiDataSelectorDto(
    string? SourceKey,
    string? SourceRunId,
    string? Model,
    string? Modality,
    string? HostType,
    int? HostId,
    List<string>? Kinds);

public record AiDataPurgeRequestDto(
    string? SourceKey,
    string? SourceRunId,
    string? Model,
    string? Modality,
    string? HostType,
    int? HostId,
    List<string>? Kinds,
    bool DryRun = false)
{
    public AiDataSelectorDto ToSelectorDto()
        => new(SourceKey, SourceRunId, Model, Modality, HostType, HostId, Kinds);
}

public record AiDataSummaryItemDto(
    string Kind,
    string? Detail,
    string SourceKey,
    string? SourceRunId,
    string? Model,
    string HostType,
    int Count);

public record AiDataSummaryDto(
    IReadOnlyList<AiDataSummaryItemDto> Items,
    IReadOnlyDictionary<string, int> Totals,
    int TotalCount);

public record AiDataPurgeResultDto(IReadOnlyDictionary<string, int> RemovedCounts);

public record PaginatedResponse<T>(
    IReadOnlyList<T> Items,
    int TotalCount,
    int Page,
    int PerPage,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] double? AggregateDuration = null);

public record StatsDto(
    int VideoCount,
    int ImageCount,
    int GalleryCount,
    int PerformerCount,
    int StudioCount,
    int TagCount,
    int GroupCount,
    int AudioCount,
    int TextCount,
    int SegmentCount,
    int FaceCount,
    int FaceAppearanceCount,
    int EmbeddingCount,
    int DetectionCount,
    int TagApplicationCount,
    int AiRunCount,
    long VideoFileSize,
    long ImageFileSize,
    long AudioFileSize,
    long TextFileSize,
    long TotalFileSize,
    double VideoDuration,
    double AudioDuration,
    double TotalPlayDuration,
    long VideoPlayCount,
    long AudioPlayCount,
    long TextReadCount,
    long ImageViewCount,
    long SegmentViewCount,
    long VideoCompleteCount,
    long AudioCompleteCount,
    long TextCompleteCount,
    long ImageCompleteCount,
    long SegmentCompleteCount,
    double VideoConsumedSeconds,
    double AudioConsumedSeconds,
    double TextConsumedSeconds,
    double ImageConsumedSeconds,
    double SegmentConsumedSeconds,
    long TotalLikes,
    long TotalDerivedLikes,
    long TotalFavorites)
{
    /// <summary>
    /// The JSON names of the counts that are PostgreSQL's row estimate instead of an exact count, such as
    /// <c>segmentCount</c>. Empty when every count is exact.
    /// </summary>
    public IReadOnlyList<string> EstimatedCounts { get; init; } = [];
}

/// <summary>
/// The library's file size and duration totals. Reading them scans every file, which takes seconds on a
/// library with millions of files, so <c>GET /api/system/stats/files</c> serves them apart from the counts.
/// </summary>
public record StatsFileTotalsDto(
    long VideoFileSize,
    long ImageFileSize,
    long AudioFileSize,
    long TextFileSize,
    long TotalFileSize,
    double VideoDuration,
    double AudioDuration);

// ===== AUTH DTOs =====
public record LoginRequest(string Username, string Password);
public record LoginResponse(string Token, string Username);
public record ApiKeyResponse(string ApiKey);

// ===== CONFIG DTOs =====
public record SystemStatusDto(
    string Version,
    string? AppDir,
    string? ConfigFile,
    string DatabasePath,
    bool MigrationRequired = false,
    string[]? PendingMigrations = null,
    bool AuthEnabled = false,
    bool MigrationStatusUnknown = false,
    string? MigrationStatusError = null)
{
    /// <summary>
    /// The step of a database migration now running — "prepare", "backup" or "migrate" — or null when
    /// none is. Lets a page opened during the migration show its progress instead of offering to start it.
    /// </summary>
    public string? MigrationInProgress { get; init; }

    /// <summary>
    /// Whether the interface hides adult-oriented fields and features. Reported here, not only in the
    /// config, so it reaches users who cannot read the system configuration.
    /// </summary>
    public bool SfwMode { get; init; }

    /// <summary>
    /// How long the browser waits for a normal request, in seconds; 0 means no limit. Reported here so it
    /// reaches users who cannot read the system configuration.
    /// </summary>
    public int RequestTimeoutSeconds { get; init; } = CoveConfiguration.DefaultRequestTimeoutSeconds;
}

public record CoveConfigDto
{
    public List<CovePathDto> CovePaths { get; init; } = [];
    public string? GeneratedPath { get; init; }
    public string? CachePath { get; init; }
    public string Host { get; init; } = "0.0.0.0";
    public int Port { get; init; } = 5073;
    /// <summary>Memory the managed database keeps for caching, in MB; applied on restart.</summary>
    public int DatabaseCacheMb { get; init; } = PostgresConfig.DefaultSharedBuffersMb;
    public int? VisualSearchMemoryMb { get; init; }
    public int VisualSearchMemoryLimitMb => CoveConfiguration.VisualSearchMemoryLimitMb;
    /// <summary>How long the browser waits for a normal request, in seconds; 0 means no limit. Null keeps the current value.</summary>
    public int? RequestTimeoutSeconds { get; init; }
    // Mirrors CoveConfiguration: fresh-install default leaves ~3 logical processors free.
    public int MaxParallelTasks { get; init; } = System.Math.Max(1, System.Environment.ProcessorCount - 3);
    public int MaxConcurrentDownloads { get; init; } = 3;
    /// <summary>Highest frame height a download may ask for when a request wants the best available quality. 0 means no limit.</summary>
    public int MaxDownloadHeight { get; init; }
    public List<DownloaderPathOverrideDto> DownloaderPathOverrides { get; init; } = [];
    public List<DownloaderSiteCredentialDto> DownloaderSiteCredentials { get; init; } = [];
    public bool CalculateMd5 { get; init; }
    /// <summary>The ffmpeg Cove runs. Read-only: a settings save or config restore ignores it.</summary>
    public string? FfmpegPath { get; init; }
    /// <summary>The ffprobe Cove runs. Read-only: a settings save or config restore ignores it.</summary>
    public string? FfprobePath { get; init; }
    public int MaxStreamingTranscodeSize { get; init; }
    // Unified hardware-acceleration policy: "off" | "auto" | "nvenc" | "qsv" | "vaapi" | "amf" | "videotoolbox".
    // Nullable so the server can tell a real value from "absent" (old config) and migrate the legacy fields below.
    public string? HardwareAcceleration { get; init; }
    public int HardwareEncodeSessionLimit { get; init; }
    public string? FfmpegInputArgs { get; init; }
    public string? FfmpegOutputArgs { get; init; }
    public string PreviewPreset { get; init; } = "slow";

    // ---- Legacy ffmpeg fields (deserialized from older cove-config.json for one-time migration in
    // ConfigService.ApplyToLive; never re-emitted by GetConfig, so they disappear after the next save). ----
    [System.Obsolete("Migrated into HardwareAcceleration")] public bool? EnableFfmpegHwAccel { get; init; }
    [System.Obsolete("Migrated into HardwareAcceleration")] public string? TranscodeHardwareAcceleration { get; init; }
    [System.Obsolete("Migrated into FfmpegInputArgs")] public string? TranscodeInputArgs { get; init; }
    [System.Obsolete("Migrated into FfmpegOutputArgs")] public string? TranscodeOutputArgs { get; init; }
    [System.Obsolete("Migrated into FfmpegInputArgs")] public string? LiveTranscodeInputArgs { get; init; }
    [System.Obsolete("Migrated into FfmpegOutputArgs")] public string? LiveTranscodeOutputArgs { get; init; }
    [System.Obsolete("Removed; was never read")] public int? MaxTranscodeSize { get; init; }
    public string PreviewAudio { get; init; } = "false";
    public List<string> VideoExtensions { get; init; } = [];
    public List<string> ImageExtensions { get; init; } = [];
    public List<string> GalleryExtensions { get; init; } = [];
    public List<string> AudioExtensions { get; init; } = [];
    public List<string> TextExtensions { get; init; } = [];
    public List<string> ExcludePatterns { get; init; } = [];
    public List<string> ExcludeImagePatterns { get; init; } = [];
    public List<string> ExcludeGalleryPatterns { get; init; } = [];
    public bool CreateGalleriesFromFolders { get; init; }
    /// <summary>Whether a scan reads the technical details of unchanged videos again when a new release needs it. Omit it to keep the current choice.</summary>
    public bool? UpdateVideoDetailsAfterUpgrade { get; init; }
    public bool WriteImageThumbnails { get; init; }
    public bool CreateImageClipsFromVideos { get; init; }
    public string GalleryCoverRegex { get; init; } = "(poster|cover|folder|board)\\.[^\\.]+$";
    public bool DeleteGeneratedDefault { get; init; } = true;
    public string LogLevel { get; init; } = "Info";
    public InterfaceConfigDto Interface { get; init; } = new();
    public UiConfigDto Ui { get; init; } = new();
    public SecurityConfigDto Security { get; init; } = new();
    public ScrapingConfigDto Scraping { get; init; } = new();
    /// <summary>Null when a client omits the section; the stored update settings are then kept.</summary>
    public UpdatesConfigDto? Updates { get; init; }
    /// <summary>Null when a client omits the section; the stored File Health settings are then kept.</summary>
    public FileHealthConfigDto? FileHealth { get; init; }
    public List<CustomFieldDefinitionDto> CustomFieldDefinitions { get; init; } = [];
    public Dictionary<string, Dictionary<string, object?>> PluginConfigurations { get; init; } = [];
    public List<string> DisabledPlugins { get; init; } = [];
}

public record CustomFieldDefinitionDto
{
    public int Id { get; init; }
    public string Key { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Type { get; init; } = "text";
    public List<string> EntityTypes { get; init; } = [];
    public List<string> Options { get; init; } = [];
    public bool Filterable { get; init; } = true;
    public bool Sortable { get; init; }
    public bool IsMultiValue { get; init; }
    public List<CustomFieldJsonPathDefinitionDto> JsonPaths { get; init; } = [];
    public int DisplayOrder { get; init; }
    public string? CreatedAt { get; init; }
    public string? UpdatedAt { get; init; }
}

public record CustomFieldJsonPathDefinitionDto
{
    public string Path { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Type { get; init; } = "text";
    public bool Filterable { get; init; } = true;
    public bool Sortable { get; init; }
}

public record CustomFieldDefinitionCreateDto
{
    public string? Key { get; init; }
    public string Label { get; init; } = string.Empty;
    public string Type { get; init; } = "text";
    public List<string> EntityTypes { get; init; } = [];
    public List<string> Options { get; init; } = [];
    public bool Filterable { get; init; } = true;
    public bool Sortable { get; init; }
    public bool IsMultiValue { get; init; }
    public List<CustomFieldJsonPathDefinitionDto> JsonPaths { get; init; } = [];
    public int? DisplayOrder { get; init; }
}

public record CustomFieldDefinitionUpdateDto
{
    public string? Key { get; init; }
    public string? Label { get; init; }
    public string? Type { get; init; }
    public List<string>? EntityTypes { get; init; }
    public List<string>? Options { get; init; }
    public bool? Filterable { get; init; }
    public bool? Sortable { get; init; }
    public bool? IsMultiValue { get; init; }
    public List<CustomFieldJsonPathDefinitionDto>? JsonPaths { get; init; }
    public int? DisplayOrder { get; init; }
}

public record CustomFieldDefinitionSyncDto
{
    public int? Id { get; init; }
    public string Key { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string Type { get; init; } = "text";
    public List<string> EntityTypes { get; init; } = [];
    public List<string> Options { get; init; } = [];
    public bool Filterable { get; init; } = true;
    public bool Sortable { get; init; }
    public bool IsMultiValue { get; init; }
    public List<CustomFieldJsonPathDefinitionDto> JsonPaths { get; init; } = [];
    public int? DisplayOrder { get; init; }
}

public record BookmarkDto(AffinityHostType HostType, int HostId, string CreatedAt);
public record BookmarkBatchRequestDto(AffinityHostType HostType, List<int> HostIds);
public record BookmarkToggleDto(AffinityHostType HostType, int HostId, bool Saved);
public record BookmarkStateDto(AffinityHostType HostType, int HostId, bool Saved, string? CreatedAt);

public record DynamicGroupSourceDto(string Key, string DisplayName);

public record CovePathDto
{
    public string Path { get; init; } = "";
    public bool ExcludeVideo { get; init; }
    public bool ExcludeImage { get; init; }
    public bool ExcludeAudio { get; init; }
    public bool ExcludeText { get; init; }
    public bool MayBeOffline { get; init; }
}

public record DownloaderPathOverrideDto
{
    public string DownloaderId { get; init; } = string.Empty;
    public string? Site { get; init; }
    public string Path { get; init; } = string.Empty;
}

/// <summary>
/// A downloader site login. This DTO is also the cove-config.json shape, so it carries the password,
/// but the config API never returns it: <see cref="HasPassword"/> reports whether one is stored, and a
/// blank <see cref="Password"/> on save keeps the stored password for the same <see cref="Id"/>.
/// </summary>
public record DownloaderSiteCredentialDto
{
    public string Id { get; init; } = string.Empty;
    public string Site { get; init; } = string.Empty;
    public string Username { get; init; } = string.Empty;
    public string? Password { get; init; }
    public bool HasPassword { get; init; }
}

public record InterfaceConfigDto
{
    public string? Language { get; init; }
    public List<string> MenuItems { get; init; } = [];
    public bool HandyConnectionEnabled { get; init; }
    public string? HandyKey { get; init; }
    public int? DefaultDurationForImages { get; init; }
    public bool DisableDropdownCreatePerformer { get; init; }
    public bool DisableDropdownCreateStudio { get; init; }
    public bool DisableDropdownCreateTag { get; init; }
}

public record UiConfigDto
{
    public string? Title { get; init; }
    public string? FaviconPath { get; init; }
    public string? LogoPath { get; init; }
    public bool TroubleshootingModeEnabled { get; init; }
    public bool SfwMode { get; init; }
    public bool AbbreviateCounters { get; init; }
    public RatingSystemOptionsDto RatingSystemOptions { get; init; } = new();
    public bool ShowStudioAsText { get; init; }
    public string? CustomCss { get; init; }
    public string? CustomJs { get; init; }
    public bool EnableCSSCustomization { get; init; }
    public bool EnableJSCustomization { get; init; }
    public string? CustomLocalesPath { get; init; }
    public bool AutostartVideo { get; init; } = true;
    public bool AutostartVideoOnPlaySelected { get; init; } = true;
    public bool AutoplayOnListClick { get; init; }
    public int MaxLoopDuration { get; init; }
    public bool AlwaysResumeOnPlayback { get; init; } = true;
    public double PlayerVideoStartPercent { get; init; }
    public double PlayerVideoStartMinDuration { get; init; }
    public bool ContinuePlaylistDefault { get; init; }
    public bool ShowAbLoopControls { get; init; } = true;
    public bool ShowScrubberSprites { get; init; } = true;
    public bool SortSearchesByRelevance { get; init; } = true;
    public bool SoundOnPreview { get; init; }
    public double PreviewSegmentDuration { get; init; } = 0.75;
    public int PreviewSegments { get; init; } = 12;
    public string PreviewExcludeStart { get; init; } = "0";
    public string PreviewExcludeEnd { get; init; } = "0";
    public bool WallShowTitle { get; init; } = true;
    public int WallPlayback { get; init; } = 1;
    public string WallPreviewType { get; init; } = "video";
    public string ImageObjectFit { get; init; } = "contain";
    public string VideoObjectFit { get; init; } = "cover";
    public string FeedVideoSource { get; init; } = "preview";
    public bool FeedVideoSound { get; init; }
    public double FeedVideoStartPercent { get; init; }
    public double FeedVideoStartMinDuration { get; init; }
    public bool DeleteFileDefault { get; init; }
    public int SlideshowDelay { get; init; } = 5000;
    public bool NoBrowser { get; init; }
    public bool NotificationsEnabled { get; init; } = true;
    public Dictionary<string, string> KeybindingOverrides { get; init; } = [];
}

public record RatingSystemOptionsDto
{
    public RatingSystemType Type { get; init; } = RatingSystemType.Stars;
    public RatingStarPrecision StarPrecision { get; init; } = RatingStarPrecision.Full;
}

public record SecurityConfigDto
{
    public bool Enabled { get; init; }
    public string? Username { get; init; }
    public bool AllowAnonymousShareLinks { get; init; } = true;
    public bool EnforceDefaultDeny { get; init; } = true;
    public List<string>? KnownProxies { get; init; } = [];
    public List<string>? TrustedHosts { get; init; } = [];
    public string? NewPassword { get; init; }
}

public record FileHealthConfigDto
{
    public Dictionary<string, FileHealthCheckConfigDto> Checks { get; init; } = [];
}

public record FileHealthCheckConfigDto
{
    public bool Enabled { get; init; } = true;
    public bool ShowOnVideos { get; init; } = true;
    public DateTime? EnabledAt { get; init; }
}

public record UpdatesConfigDto
{
    public bool CheckEnabled { get; init; } = true;
    public string Channel { get; init; } = "auto";
    public int CheckIntervalHours { get; init; } = 12;
    public bool ShowBanner { get; init; } = true;
    public string AutoUpdate { get; init; } = "off";
    public string AutoUpdateWindow { get; init; } = "03:00-05:00";
}

public record ScrapingConfigDto
{
    public List<string> ScraperDirectories { get; init; } = [];
    public List<MetadataServerDto> MetadataServers { get; init; } = [];
    public List<ScraperPreferenceDto> ScraperPreferences { get; init; } = [];
    public IdentifyDefaultsConfigDto IdentifyDefaults { get; init; } = new();
    public ScrapeApplyDefaultsConfigDto ScrapeApplyDefaults { get; init; } = new();
    public MetadataBatchDefaultsConfigDto MetadataBatchDefaults { get; init; } = new();
}

public record ScrapeApplyDefaultsConfigDto
{
    public bool CreateMissingTags { get; init; } = true;
    public bool CreateMissingPerformers { get; init; } = true;
    public bool CreateMissingStudio { get; init; } = true;
    public bool MarkOrganized { get; init; }
    public bool HydratePerformers { get; init; }
}

public record ScraperPreferenceDto
{
    public string EntityType { get; init; } = "";
    public string Site { get; init; } = "";
    public string ScraperId { get; init; } = "";
}

public record IdentifyDefaultsConfigDto
{
    public bool CreateTags { get; init; } = true;
    public bool CreatePerformers { get; init; } = true;
    public bool CreateStudios { get; init; } = true;
    public bool MarkOrganized { get; init; }
    /// <summary>The confidence, in percent, a candidate must reach to be applied without a person looking.</summary>
    public int AutoApplyMinConfidence { get; init; } = 95;
    /// <summary>"first", "fill-gaps" or "merge": what happens when several servers hold the same scene.</summary>
    public string MultipleServers { get; init; } = "fill-gaps";
    // No longer read; see IdentifyDefaultsConfig.
    public int? AutoApplyMinFingerprintMatches { get; init; } = 4;
    public int? AutoApplyMaxDurationDifferenceSeconds { get; init; } = 5;
    public int? AutoApplyMaxPhashDistance { get; init; }
}

public record MetadataBatchDefaultsConfigDto
{
    public bool RefreshAlreadyTagged { get; init; }
    public bool CreateParentStudios { get; init; } = true;
    public List<string> ExcludeFields { get; init; } = [];
}

public record MetadataServerDto
{
    public string Endpoint { get; init; } = "";
    public string ApiKey { get; init; } = "";
    public string Name { get; init; } = "";
    public int MaxRequestsPerMinute { get; init; } = 240;
    public string UserAgent { get; init; } = "";
}

public record MetadataServerValidationResultDto(bool Valid, string Status, string? Username);

public record MetadataServerPerformerMatchDto(
    string Endpoint,
    string MetadataServerName,
    string Id,
    string Name,
    string? Disambiguation,
    string? Gender,
    string? BirthDate,
    string? Country,
    string? ImageUrl,
    bool Deleted,
    string? MergedIntoId,
    List<string> Aliases,
    List<string> Urls
)
{
    /// <summary>
    /// Every image the source has for the performer, in the source's order. They are candidates for the
    /// person to pick from in the scrape review; Cove still stores a single performer image. An init
    /// property rather than a positional parameter so the record keeps its constructor arity.
    /// </summary>
    public List<string> ImageUrls { get; init; } = [];

    // Research: not positional, see src/Cove.Sdk/README.md.
    /// <summary>0 to 1: how sure Cove is that this record is the library's one. Null when not scored.</summary>
    public double? Confidence { get; init; }

    /// <summary>What the confidence is made of, one entry per piece of evidence.</summary>
    public List<MatchSignalDto>? Signals { get; init; }

    /// <summary>A person marked this candidate as not a match.</summary>
    public bool Rejected { get; init; }

    /// <summary>The same record on other metadata servers, among the candidates.</summary>
    public List<MatchServerRecordDto>? AlsoOn { get; init; }
}

public record MetadataServerPerformerImportRequestDto
{
    public string Endpoint { get; init; } = string.Empty;
    public string PerformerId { get; init; } = string.Empty;
    public Dictionary<string, string>? FieldStrategies { get; init; }

    /// <summary>
    /// The source image to store. Honoured only when it is one of the images the source lists for this
    /// performer; anything else falls back to the source's first image.
    /// </summary>
    public string? ImageUrl { get; init; }

    /// <summary>The same performer's records on other servers, added the way a research run adds them.</summary>
    public List<MatchServerRecordDto>? AlsoOn { get; init; }
}

public record MetadataServerStudioMatchDto(
    string Endpoint,
    string MetadataServerName,
    string Id,
    string Name,
    string? ImageUrl,
    List<string> Aliases,
    List<string> Urls,
    string? ParentName
)
{
    // Research: not positional, see src/Cove.Sdk/README.md.
    /// <summary>0 to 1: how sure Cove is that this record is the library's one. Null when not scored.</summary>
    public double? Confidence { get; init; }

    /// <summary>What the confidence is made of, one entry per piece of evidence.</summary>
    public List<MatchSignalDto>? Signals { get; init; }

    /// <summary>A person marked this candidate as not a match.</summary>
    public bool Rejected { get; init; }

    /// <summary>The same record on other metadata servers, among the candidates.</summary>
    public List<MatchServerRecordDto>? AlsoOn { get; init; }
}

public record MetadataServerStudioImportRequestDto
{
    public string Endpoint { get; init; } = string.Empty;
    public string StudioId { get; init; } = string.Empty;
    public Dictionary<string, string>? FieldStrategies { get; init; }

    /// <summary>The same studio's records on other servers, added the way a research run adds them.</summary>
    public List<MatchServerRecordDto>? AlsoOn { get; init; }
}

public record MetadataServerTagMatchDto(
    string Endpoint,
    string MetadataServerName,
    string Id,
    string Name,
    string? Description,
    List<string> Aliases
)
{
    // Research: not positional, see src/Cove.Sdk/README.md.
    /// <summary>0 to 1: how sure Cove is that this record is the library's one. Null when not scored.</summary>
    public double? Confidence { get; init; }

    /// <summary>What the confidence is made of, one entry per piece of evidence.</summary>
    public List<MatchSignalDto>? Signals { get; init; }

    /// <summary>A person marked this candidate as not a match.</summary>
    public bool Rejected { get; init; }

    /// <summary>The same record on other metadata servers, among the candidates.</summary>
    public List<MatchServerRecordDto>? AlsoOn { get; init; }
}

public record MetadataServerTagImportRequestDto(string Endpoint, string TagId)
{
    /// <summary>The same tag's records on other servers, added the way a research run adds them.</summary>
    public List<MatchServerRecordDto>? AlsoOn { get; init; }
}

public record MetadataServerFindByIdsRequestDto(string Endpoint, List<string> Ids);

public record MetadataServerBatchTagItemResultDto(
    int LocalId,
    string LocalName,
    string Outcome,
    string? RemoteId = null,
    string? Message = null
);

public record MetadataServerBatchTagResultDto(
    int Processed,
    int Updated,
    int Skipped,
    int Failed,
    List<MetadataServerBatchTagItemResultDto> Items
);

public record MetadataServerPerformerBatchTagRequestDto
{
    public string Endpoint { get; init; } = string.Empty;
    public List<int>? Ids { get; init; }
    public PerformerFilter? Filter { get; init; }
    public bool SelectAll { get; init; }
    public bool RefreshAlreadyTagged { get; init; }
    public List<string>? ExcludeFields { get; init; }

    /// <summary>
    /// The metadata servers a research run asks, by endpoint or name, in order of preference. Empty
    /// uses <see cref="Endpoint"/> alone when it is set, otherwise every configured server.
    /// </summary>
    public List<string>? Sources { get; init; }

    /// <summary>
    /// The confidence, in percent, a candidate must reach to be applied in this run. Null uses the
    /// configured default.
    /// </summary>
    public int? MinConfidence { get; init; }
}

public record MetadataServerStudioBatchTagRequestDto
{
    public string Endpoint { get; init; } = string.Empty;
    public List<int>? Ids { get; init; }
    public StudioFilter? Filter { get; init; }
    public bool SelectAll { get; init; }
    public bool RefreshAlreadyTagged { get; init; }
    public List<string>? ExcludeFields { get; init; }
    public bool CreateParentStudios { get; init; } = true;

    /// <summary>
    /// The metadata servers a research run asks, by endpoint or name, in order of preference. Empty
    /// uses <see cref="Endpoint"/> alone when it is set, otherwise every configured server.
    /// </summary>
    public List<string>? Sources { get; init; }

    /// <summary>
    /// The confidence, in percent, a candidate must reach to be applied in this run. Null uses the
    /// configured default.
    /// </summary>
    public int? MinConfidence { get; init; }
}

public record MetadataServerTagBatchTagRequestDto
{
    public string Endpoint { get; init; } = string.Empty;
    public List<int>? Ids { get; init; }
    public TagFilter? Filter { get; init; }
    public bool SelectAll { get; init; }
    public bool RefreshAlreadyTagged { get; init; }
    public List<string>? ExcludeFields { get; init; }

    /// <summary>
    /// The metadata servers a research run asks, by endpoint or name, in order of preference. Empty
    /// uses <see cref="Endpoint"/> alone when it is set, otherwise every configured server.
    /// </summary>
    public List<string>? Sources { get; init; }

    /// <summary>
    /// The confidence, in percent, a candidate must reach to be applied in this run. Null uses the
    /// configured default.
    /// </summary>
    public int? MinConfidence { get; init; }
}

public record MetadataServerEntityCandidateDto(
    string RemoteId,
    string Name,
    bool ExistsLocally,
    int? LocalId,
    string? Disambiguation = null
)
{
    // Init property rather than a positional parameter: shipped extensions hold this record's constructor
    // arity. Carries the remote gender as the metadata server spells it, so the tagger can filter its
    // preview by the same performer genders the import filters by when it writes.
    public string? Gender { get; init; }

    // Init property for the same reason. The library entity's own name when ExistsLocally, which differs
    // from Name when the match was by remote id or by alias, so the tagger can show what the video gets.
    public string? LocalName { get; init; }

    // Init property for the same reason. The other names the metadata server knows a performer by, so a
    // performer the library holds under one of them can be recognised as the same person.
    public IReadOnlyList<string> Aliases { get; init; } = [];
}

public record MetadataServerVideoEntityOverrideDto
{
    public string RemoteId { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string Action { get; init; } = string.Empty;
    public int? LocalId { get; init; }
}

public record MetadataServerVideoMatchDto(
    string Endpoint,
    string MetadataServerName,
    string Id,
    string? Title,
    string? Code,
    string? Date,
    string? Director,
    string? Details,
    string? StudioName,
    string? ImageUrl,
    int? Duration,
    List<string> PerformerNames,
    List<string> TagNames,
    List<string> Urls,
    List<string> FingerprintAlgorithms,
    int MatchCount,
    List<MetadataServerFingerprintDto> Fingerprints,
    MetadataServerEntityCandidateDto? StudioCandidate,
    List<MetadataServerEntityCandidateDto> PerformerCandidates,
    List<MetadataServerEntityCandidateDto> TagCandidates
)
{
    // Not positional, see src/Cove.Sdk/README.md.
    public string? ProductionDate { get; init; }

    /// <summary>
    /// How sure Cove is that this candidate is the video's scene, 0 to 1. Null where no video was
    /// scored against it (a lookup by id alone).
    /// </summary>
    public double? Confidence { get; init; }

    /// <summary>What the confidence is made of, one entry per piece of evidence.</summary>
    public List<MatchSignalDto>? Signals { get; init; }

    /// <summary>A person marked this candidate as not a match for the video.</summary>
    public bool Rejected { get; init; }

    /// <summary>The same scene's records on other metadata servers, among the video's candidates.</summary>
    public List<MatchServerRecordDto>? AlsoOn { get; init; }

    /// <summary>
    /// Records the video is linked to that the evidence says are another scene than this one. Applying
    /// this candidate is meant to take their place.
    /// </summary>
    public List<MatchServerRecordDto>? ReplacesLinks { get; init; }
}

/// <summary>One server's record of a scene.</summary>
public record MatchServerRecordDto
{
    public string Endpoint { get; init; } = string.Empty;
    public string ServerName { get; init; } = string.Empty;
    public string RemoteId { get; init; } = string.Empty;
    public double? Confidence { get; init; }
}

/// <summary>A source that could not be asked, and why.</summary>
public record MatchSourceErrorDto
{
    public string Source { get; init; } = string.Empty;
    public string Message { get; init; } = string.Empty;
}

/// <summary>
/// What Research finds for one video right now: each scene among the candidates once, best first,
/// with the confidence a run would act on. Nothing is applied or stored.
/// </summary>
public record VideoResearchPreviewDto
{
    /// <summary>0 to 1: the confidence at which a run applies a candidate.</summary>
    public double Threshold { get; init; }
    public List<MetadataServerVideoMatchDto> Candidates { get; init; } = [];
    public List<MatchSourceErrorDto> SourceErrors { get; init; } = [];
}

public record MetadataServerFingerprintDto(string Algorithm, string Hash, int? Duration)
{
    // Not positional, see src/Cove.Sdk/README.md. How many people submitted this hash for the scene.
    public int? Submissions { get; init; }
}

/// <summary>One piece of evidence for or against a candidate, as shown beside it.</summary>
public record MatchSignalDto
{
    public string Key { get; init; } = string.Empty;
    public string Label { get; init; } = string.Empty;
    public string? Detail { get; init; }
    /// <summary>Positive speaks for the candidate, negative against, zero is a note.</summary>
    public double Weight { get; init; }
}

/// <summary>What the last research run found for a video.</summary>
public record VideoMatchResultDto
{
    public int VideoId { get; init; }
    public string RunId { get; init; } = string.Empty;
    public DateTime EvaluatedAt { get; init; }
    public string Outcome { get; init; } = string.Empty;
    /// <summary>The original outcome when rejections changed the displayed outcome.</summary>
    public string? RunOutcome { get; init; }
    public double? BestConfidence { get; init; }
    /// <summary>The confidence a candidate had to reach in that run, 0 to 1.</summary>
    public double Threshold { get; init; }
    public List<VideoMatchResultCandidateDto> Candidates { get; init; } = [];
    public string? AppliedSource { get; init; }
    public string? AppliedRemoteId { get; init; }
    public string? Error { get; init; }
    /// <summary>
    /// The best match's records in the run's order of preference: the first that reaches a threshold is the
    /// one to apply there, and the others that reach it are the same scene elsewhere. Null when the run left
    /// no such choice, and empty when matches point at different scenes, so a person has to make it.
    /// </summary>
    public List<MatchServerRecordDto>? Records { get; init; }
}

/// <summary>Asks for the stored results of these videos, a page of a list at a time.</summary>
public record VideoMatchResultsRequestDto
{
    public List<int> VideoIds { get; init; } = [];
}

/// <summary>How many of the matching videos have a stored result of one kind.</summary>
public record ResearchBinDto
{
    /// <summary>One of VideoMatchOutcomes, NoStoredResult included.</summary>
    public string Outcome { get; init; } = string.Empty;
    /// <summary>How sure the best match is: the lowest whole percent of the range. Null without a confidence.</summary>
    public int? FromPercent { get; init; }
    public int Count { get; init; }
}

/// <summary>
/// Which videos a Research run would take: those a filter matches, set against the metadata servers it
/// would ask.
/// </summary>
public class VideoResearchScopeRequestDto : FilteredQueryRequest<VideoFilter>
{
    /// <summary>The metadata servers the run would ask, by endpoint.</summary>
    public List<string> Endpoints { get; set; } = [];
    /// <summary>Only videos no run has stored a result for, whatever result the filter asks for.</summary>
    public bool WithoutResult { get; set; }
}

public record VideoResearchScopeDto
{
    /// <summary>The matching videos that are linked to none of the servers.</summary>
    public List<int> VideoIds { get; init; } = [];
    /// <summary>The matching videos that are linked to at least one of them.</summary>
    public List<int> LinkedVideoIds { get; init; } = [];
}

/// <summary>
/// The stored result a person reviewed, as it was shown to them. An import that carries it is refused when
/// what it would save is no longer that.
/// </summary>
public record ReviewedResearchDto
{
    public string RunId { get; init; } = string.Empty;
    /// <summary>The records the import takes, with the fields a stored result keeps of each.</summary>
    public List<ReviewedResearchRecordDto> Records { get; init; } = [];
}

public record ReviewedResearchRecordDto
{
    public string Endpoint { get; init; } = string.Empty;
    public string RemoteId { get; init; } = string.Empty;
    public string? Title { get; init; }
    public string? StudioName { get; init; }
    public string? Date { get; init; }
}

public record VideoMatchResultCandidateDto
{
    public string Endpoint { get; init; } = string.Empty;
    public string SourceName { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string? Title { get; init; }
    public string? StudioName { get; init; }
    public string? Date { get; init; }
    public double Confidence { get; init; }
    public List<MatchSignalDto> Signals { get; init; } = [];
    /// <summary>
    /// When the candidate was last checked, if that was before the result's own run: that run did not ask its
    /// server, or got no answer. Null when the run checked it.
    /// </summary>
    public DateTime? FoundAt { get; init; }
    /// <summary>A person marked the candidate as not a match since the run. Not stored with it.</summary>
    public bool Rejected { get; init; }
    /// <summary>The video is linked to this record now. Not stored with it.</summary>
    public bool Linked { get; init; }
    /// <summary>
    /// The questioned links this candidate is meant to take the place of. Given only while applying it would
    /// remove no other link; null for a result stored before runs kept it.
    /// </summary>
    public List<MatchServerRecordDto>? ReplacesLinks { get; init; }
}

public record VideoMatchRejectionDto
{
    public string Endpoint { get; init; } = string.Empty;
    public string RemoteId { get; init; } = string.Empty;
}

/// <summary>
/// What Research finds for one performer, studio or tag right now: each record among the candidates
/// once, best first, with the confidence a run would act on. Nothing is applied or stored.
/// </summary>
public record EntityResearchPreviewDto<TMatch>
{
    /// <summary>0 to 1: the confidence at which a run applies a candidate.</summary>
    public double Threshold { get; init; }
    public List<TMatch> Candidates { get; init; } = [];
    public List<MatchSourceErrorDto> SourceErrors { get; init; } = [];
}

/// <summary>What the last research run found for a performer, studio or tag.</summary>
public record EntityMatchResultDto
{
    /// <summary>One of EntityKinds: performer, studio or tag.</summary>
    public string EntityType { get; init; } = string.Empty;
    public int EntityId { get; init; }
    public string RunId { get; init; } = string.Empty;
    public DateTime EvaluatedAt { get; init; }
    /// <summary>One of VideoMatchOutcomes.</summary>
    public string Outcome { get; init; } = string.Empty;
    public double? BestConfidence { get; init; }
    /// <summary>The confidence a candidate had to reach in that run, 0 to 1.</summary>
    public double Threshold { get; init; }
    public List<EntityMatchResultCandidateDto> Candidates { get; init; } = [];
    public string? AppliedSource { get; init; }
    public string? AppliedRemoteId { get; init; }
    public string? Error { get; init; }
}

public record EntityMatchResultCandidateDto
{
    public string Endpoint { get; init; } = string.Empty;
    public string SourceName { get; init; } = string.Empty;
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    public string? Disambiguation { get; init; }
    public double Confidence { get; init; }
    public List<MatchSignalDto> Signals { get; init; } = [];
}

/// <summary>The job a research run of performers, studios or tags was queued as.</summary>
public record EntityResearchQueuedDto
{
    public string JobId { get; init; } = string.Empty;
    /// <summary>Shared by the stored result of every entity of the run.</summary>
    public string RunId { get; init; } = string.Empty;
    public int ItemCount { get; init; }
}

/// <summary>
/// A tagger cover decision that pixels, not URLs, can answer: does the incoming cover show the same
/// image the video already carries, and if so, is it worth taking for its resolution alone.
/// </summary>
public record VideoCoverComparisonRequestDto
{
    public string ImageUrl { get; init; } = string.Empty;
}

public record VideoCoverImageDto
{
    public int Width { get; init; }
    public int Height { get; init; }
    public int ByteSize { get; init; }
}

public record VideoCoverComparisonDto
{
    /// <summary>
    /// <c>same</c>: the same image, with nothing to gain by taking it. <c>upgrade</c>: the same image at a
    /// higher resolution, worth suggesting. <c>differs</c>: a genuine choice between two covers.
    /// <c>unavailable</c>: one of the two could not be read, so the caller keeps its URL-based default.
    /// </summary>
    public string Verdict { get; init; } = VideoCoverComparisonVerdicts.Unavailable;
    /// <summary>Hamming distance between the two perceptual hashes; null when one could not be computed.</summary>
    public int? Distance { get; init; }
    public VideoCoverImageDto? Current { get; init; }
    public VideoCoverImageDto? Candidate { get; init; }
}

public static class VideoCoverComparisonVerdicts
{
    public const string Same = "same";
    public const string Upgrade = "upgrade";
    public const string Differs = "differs";
    public const string Unavailable = "unavailable";
}

public record MetadataServerVideoImportRequestDto
{
    public string Endpoint { get; init; } = string.Empty;
    public string VideoId { get; init; } = string.Empty;
    public bool SetCoverImage { get; init; } = true;
    // When false (default), the remote cover only replaces an auto-generated frame cover; an explicitly
    // set cover (upload or chosen frame, i.e. ImageBlobId != null) is preserved. The tagger sets this true
    // when the user explicitly chose to replace. Identify leaves it false so it never clobbers a user cover.
    public bool OverwriteExplicitCover { get; init; }
    public bool SetTags { get; init; } = true;
    public bool SetPerformers { get; init; } = true;
    public bool SetStudio { get; init; } = true;
    public bool OnlyExistingTags { get; init; }
    public bool OnlyExistingPerformers { get; init; }
    public bool OnlyExistingStudio { get; init; }
    public bool MarkOrganized { get; init; }
    public List<string>? ExcludedTagNames { get; init; }
    public List<string>? ExcludedPerformerNames { get; init; }
    public MetadataServerVideoEntityOverrideDto? StudioOverride { get; init; }
    public List<MetadataServerVideoEntityOverrideDto>? PerformerOverrides { get; init; }
    public List<MetadataServerVideoEntityOverrideDto>? TagOverrides { get; init; }
    public Dictionary<string, string>? FieldStrategies { get; init; }
    // The performer genders to keep, as the metadata server spells them (matched after stripping
    // punctuation and casing, with "Unknown" standing for a performer whose gender it does not state).
    // Null applies no filter; an empty list allows no gender at all.
    public List<string>? PerformerGenders { get; init; }
    public bool SkipSingleNamePerformers { get; init; }
    // Hand edits made in the review beside the import, as the video's edit form would make them: library
    // tags and performers added through search, and current ones taken off. Applied after the import.
    public List<int>? AddedTagIds { get; init; }
    public List<int>? RemovedTagIds { get; init; }
    public List<int>? AddedPerformerIds { get; init; }
    public List<int>? RemovedPerformerIds { get; init; }
    // The same scene's records on other servers. Each is linked to the video after this record is
    // applied, and its fields are used as the "several servers" setting says.
    public List<MatchServerRecordDto>? SameSceneOn { get; init; }
    // Links to another scene that this record takes the place of. Each is removed from the video
    // once this record is applied; a video is one scene.
    public List<MatchServerRecordDto>? ReplacesLinks { get; init; }
    // Set when the record comes from a stored Research result: refuses the import when that result or a
    // record it names is no longer what the person reviewed.
    public ReviewedResearchDto? Reviewed { get; init; }
    // Single values the person typed in the review. They win over this record and the others of the scene.
    public VideoReviewEditsDto? Edits { get; init; }
}

/// <summary>
/// Single values that a person typed in the review of a match or a merge, saved together with it. A field left out is
/// not edited; an empty text clears it.
/// </summary>
public record VideoReviewEditsDto
{
    public string? Title { get; init; }
    public string? Code { get; init; }
    public string? Details { get; init; }
    public string? Director { get; init; }
    [PartialDate]
    public string? Date { get; init; }
    [PartialDate]
    public string? ProductionDate { get; init; }
    public int? StudioId { get; init; }
    /// <summary>Clears "date", "productionDate" or "studioId".</summary>
    public List<string>? ClearFields { get; init; }
    /// <summary>Custom field values by key; null clears one. Custom fields that are not listed keep their values.</summary>
    public Dictionary<string, object?>? CustomFields { get; init; }
}

public record MetadataServerEndpointDto(string Endpoint);

public record ScraperSummaryDto(
    string Id,
    string Name,
    string EntityType,
    List<string> SupportedScrapes,
    List<string> Urls,
    string SourcePath,
    List<string>? PreferenceSites = null
);

public record CreateScrapeAttemptDto(
    string ScraperId,
    string EntityType,
    int? EntityId,
    string InputKind,
    string? Url,
    string? Name,
    Dictionary<string, object>? Fragment);

public record ScrapeAttemptDto(
    Guid Id,
    string ScraperId,
    string EntityType,
    int? EntityId,
    string InputKind,
    string? InputJson,
    string? ResultJson,
    string? CandidateResultsJson,
    string? EntitySnapshotJson,
    string Status,
    string? Error,
    string CreatedAt,
    string? AppliedAt);

public record ApplyVideoScrapeAttemptDto(
    List<string>? ReplaceFields,
    Dictionary<string, string>? CollectionModes,
    bool CreateMissingTags = true,
    bool CreateMissingPerformers = true,
    bool CreateMissingStudio = true,
    bool MarkOrganized = false,
    bool HydratePerformers = false,
    int? SelectedCandidateIndex = null,
    List<ScrapeCollectionItemSelectionDto>? TagSelections = null,
    List<ScrapeCollectionItemSelectionDto>? PerformerSelections = null)
{
    // Init properties rather than positional parameters: shipped extensions hold this record's constructor
    // arity. Hand edits made in the review beside the scrape, as the video's edit form would make them.
    public List<int>? AddedTagIds { get; init; }
    public List<int>? RemovedTagIds { get; init; }
    public List<int>? AddedPerformerIds { get; init; }
    public List<int>? RemovedPerformerIds { get; init; }
    /// <summary>
    /// A library studio the review linked the scraped studio to for this video alone; set in place of
    /// looking the scraped name up, when the studio mode is not "skip".
    /// </summary>
    public int? LinkedStudioId { get; init; }
    /// <summary>Single values the person typed in the review of a video's scrape. They win over the scrape.</summary>
    public VideoReviewEditsDto? Edits { get; init; }
}

public record ScrapeCollectionItemSelectionDto(string? Name, string? Action);

// Lets the scrape dialog ask the backend which scraped names already resolve to an existing
// entity (by name or alias) using the exact same matcher the apply path uses, so its
// "matches existing" vs "will create" prediction stays in lockstep with save behavior.
public record ResolveScrapeRelationsRequestDto
{
    public List<string> Performers { get; init; } = [];
    public List<string> Tags { get; init; } = [];
    public List<string> Studios { get; init; } = [];
}

// One entry per requested name that matched an existing entity. MatchedName is the existing
// entity's primary name, which differs from Input when the match was via an alias.
public record ScrapeRelationMatchDto(string Input, string MatchedName);

public record ResolveScrapeRelationsResultDto
{
    public List<ScrapeRelationMatchDto> Performers { get; init; } = [];
    public List<ScrapeRelationMatchDto> Tags { get; init; } = [];
    public List<ScrapeRelationMatchDto> Studios { get; init; } = [];
}

public record PerformerScrapeUrlRequestDto(string? Url, bool CreateMissingTags = true);

public record PerformerScrapeRequestDto(string? InputKind, string? ScraperId, string? Url, string? Name, bool CreateMissingTags = true);

public record PerformerScrapePreviewDto(ScrapedPerformerDto Scraped, string InputKind, string? SourceValue);

public record PerformerApplyScrapedRequestDto
{
    public ScrapedPerformerDto Scraped { get; init; } = new();
    public bool CreateMissingTags { get; init; } = true;
    public List<string>? ReplaceFields { get; init; }
    public Dictionary<string, string>? CollectionModes { get; init; }
}

public record DownloaderDescriptorDto(
    string Id,
    string Name,
    string SupportedEntity,
    List<string> SupportedUrlPatterns,
    List<string> Capabilities
);

public record DownloaderQualityOptionDto(string Id, string Label, string? Description = null)
{
    public int? Width { get; init; }
    public int? Height { get; init; }
}

public record DownloaderMatchDto(
    string DownloaderId,
    string DownloaderName,
    string SupportedEntity,
    string NormalizedUrl,
    string? Label,
    List<DownloaderQualityOptionDto> QualityOptions,
    string? SourceUrl = null
);

public record DownloaderMatchRequestDto(string Url);

public record DownloaderPreflightRequestDto
{
    public string Url { get; init; } = string.Empty;
    public string Entity { get; init; } = string.Empty;
    public int? EntityId { get; init; }
}

public record DownloaderPreflightResponseDto(bool IsDuplicate, string? DuplicateReason);

public record DownloaderStartRequestDto
{
    public string DownloaderId { get; init; } = string.Empty;
    public string Url { get; init; } = string.Empty;
    public string? SourceUrl { get; init; }
    public string Entity { get; init; } = string.Empty;
    public int? EntityId { get; init; }
    public string? QualityId { get; init; }
    public bool AutoApplyMetadata { get; init; }
    public bool AllowDuplicateDownload { get; init; }
    /// <summary>Null means the Scraping → scrape apply defaults from Cove's settings.</summary>
    public bool? CreateMissingTags { get; init; }
    /// <summary>Null means the Scraping → scrape apply defaults from Cove's settings.</summary>
    public bool? CreateMissingPerformers { get; init; }
    /// <summary>Null means the Scraping → scrape apply defaults from Cove's settings.</summary>
    public bool? CreateMissingStudio { get; init; }
    /// <summary>Null means the Scraping → scrape apply defaults from Cove's settings.</summary>
    public bool? MarkOrganized { get; init; }
}

public record DownloaderBatchItemDto
{
    public string? DownloaderId { get; init; }
    public string Url { get; init; } = string.Empty;
    public string? SourceUrl { get; init; }
    public string Entity { get; init; } = string.Empty;
    public int? EntityId { get; init; }
    public string? QualityId { get; init; }
    public string? Label { get; init; }
    public string? Title { get; init; }
    public bool CreateEntityIfMissing { get; init; }
    public bool AutoApplyMetadata { get; init; }
    /// <summary>Null means the Scraping → scrape apply defaults from Cove's settings.</summary>
    public bool? CreateMissingTags { get; init; }
    /// <summary>Null means the Scraping → scrape apply defaults from Cove's settings.</summary>
    public bool? CreateMissingPerformers { get; init; }
    /// <summary>Null means the Scraping → scrape apply defaults from Cove's settings.</summary>
    public bool? CreateMissingStudio { get; init; }
    /// <summary>Null means the Scraping → scrape apply defaults from Cove's settings.</summary>
    public bool? MarkOrganized { get; init; }
    public List<int>? GalleryIds { get; init; }
    public List<VideoGroupInputDto>? GroupIds { get; init; }
}

public record DownloaderBatchStartIssueDto(string Kind, string Label, string Reason);

public record DownloaderBatchFollowUpDto
{
    public bool ScrapeVideos { get; init; }
    public bool AutoApplyMetadata { get; init; }
    public bool AllowDuplicateDownloads { get; init; }
    /// <summary>Null means the Scraping → scrape apply defaults from Cove's settings.</summary>
    public bool? CreateMissingTags { get; init; }
    /// <summary>Null means the Scraping → scrape apply defaults from Cove's settings.</summary>
    public bool? CreateMissingPerformers { get; init; }
    /// <summary>Null means the Scraping → scrape apply defaults from Cove's settings.</summary>
    public bool? CreateMissingStudio { get; init; }
    /// <summary>Null means the Scraping → scrape apply defaults from Cove's settings.</summary>
    public bool? MarkOrganized { get; init; }
    public GenerateOptionsDto? Generate { get; init; }
}

public record DownloaderBatchStartRequestDto
{
    public List<DownloaderBatchItemDto> Items { get; init; } = [];
    public DownloaderBatchFollowUpDto FollowUp { get; init; } = new();
    public bool PreflightBeforeQueue { get; init; } = true;
}

// ===== PLAYBACK TRACKING DTOs =====
public record PlaybackIntervalInputDto(double StartSec, double EndSec);

public record PlaybackIntervalsRequestDto(
    string HostType,
    int HostId,
    Guid SessionId,
    double MediaDurationSec,
    double CurrentPositionSec,
    string State,
    List<PlaybackIntervalInputDto> Intervals,
    string? Surface = null,
    string? ScopeKey = null,
    string? ParentHostType = null,
    int? ParentHostId = null,
    string? ItemHostType = null,
    int? ItemHostId = null,
    int? GroupItemId = null,
    int? SegmentId = null,
    double? ClipStartSec = null,
    double? ClipEndSec = null,
    bool? Autoplay = null,
    bool? Muted = null,
    bool? Fullscreen = null,
    double? PlaybackRate = null,
    string? Route = null,
    string? Referrer = null,
    string? RecommendationSource = null,
    JsonElement? Context = null);

public record PlaybackIntervalDto(double StartSec, double EndSec, string RecordedAt);

public record VideoPlaybackSessionDto(
    Guid SessionId,
    string StartedAt,
    string LastSeenAt,
    string? EndedAt,
    string State,
    double MediaDurationSec,
    double TotalWatchedSec,
    double? LastPositionSec,
    bool IsCompleted,
    List<PlaybackIntervalDto> Intervals);

// Non-playback events timeline (pause, seek, search, filter, etc.)
public record InteractionEventDto(string Kind, string At, JsonElement? Meta = null);

public record VideoRatingDto(int? Value, string Aspect = "overall");

public record EntityEngagementDto(
    int HostId,
    bool IsFavorite,
    int? Rating,
    double ResumeTime,
    double PlayDuration,
    int PlayCount,
    string? LastPlayedAt,
    int LikeCount,
    int DerivedLikeCount,
    int PageVisitCount,
    int CompleteCount,
    string? LastLikedAt = null);

public record EntityRatingsDto(int HostId, Dictionary<string, int> Ratings);

public record EntityFavoriteDto(bool IsFavorite);

public record HistoricalLikeDto(DateTime At);

public record EntityEngagementBatchRequestDto(AffinityHostType HostType, List<int> HostIds);

public record EngagementInteractionWriteDto(
    string HostType,
    int? HostId,
    string Kind,
    JsonElement? Meta = null);

public record EngagementInteractionDto(
    int Id,
    string HostType,
    int? HostId,
    string Kind,
    string At,
    JsonElement? Meta = null);

public record VideoHistoryDto(
    List<string> PlayHistory,
    List<string> LikeHistory,
    /// <summary>Non-playback engagement events (search, filter, likes, etc.).</summary>
    List<InteractionEventDto>? Events = null,
    /// <summary>Merged watched intervals across all sessions (the unique sections this user has ever watched).</summary>
    List<PlaybackIntervalDto>? AllTimeWatchedIntervals = null,
    /// <summary>Total unique seconds watched across all sessions.</summary>
    double? TotalDistinctWatchedSec = null,
    /// <summary>Per-session playback history.</summary>
    List<VideoPlaybackSessionDto>? Sessions = null);

// ===== BULK UPDATE DTOs =====
public enum BulkUpdateMode { Set, Add, Remove }

public record BulkVideoUpdateDto
{
    public List<int> Ids { get; init; } = [];
    public List<string>? ClearFields { get; init; }
    public int? Rating { get; init; }
    public bool? Favorite { get; init; }
    public bool? Organized { get; init; }
    public bool? IsVr { get; init; }
    /// <summary>The VR layout to store. A <c>vr</c> entry in <see cref="ClearFields"/> goes back to detection.</summary>
    public VrDescriptorDto? Vr { get; init; }
    public int? StudioId { get; init; }
    [PartialDate]
    public string? Date { get; init; }
    public string? Code { get; init; }
    public string? Director { get; init; }
    public List<int>? TagIds { get; init; }
    public BulkUpdateMode TagMode { get; init; } = BulkUpdateMode.Add;
    public List<int>? PerformerIds { get; init; }
    public BulkUpdateMode PerformerMode { get; init; } = BulkUpdateMode.Add;
    /// <summary>
    /// Custom field values keyed by definition key. Only the keys present are touched; each key's
    /// values are merged into every selected entity according to <see cref="CustomFieldMode"/>.
    /// Clear a field on every selected entity with a <c>customFields.&lt;key&gt;</c> entry in <see cref="ClearFields"/>.
    /// </summary>
    public Dictionary<string, object?>? CustomFields { get; init; }
    public BulkUpdateMode CustomFieldMode { get; init; } = BulkUpdateMode.Add;
    public List<int>? GalleryIds { get; init; }
    public BulkUpdateMode GalleryMode { get; init; } = BulkUpdateMode.Add;
    public List<VideoGroupInputDto>? GroupIds { get; init; }
    public BulkUpdateMode GroupMode { get; init; } = BulkUpdateMode.Add;
    /// <summary>Saves every selected item for later for the current user (true) or removes them (false).</summary>
    public bool? SaveForLater { get; init; }
}

public record BulkPerformerUpdateDto
{
    public List<int> Ids { get; init; } = [];
    public List<string>? ClearFields { get; init; }
    public int? Rating { get; init; }
    public bool? Favorite { get; init; }
    public string? Gender { get; init; }
    public string? Country { get; init; }
    public string? Details { get; init; }
    public List<int>? TagIds { get; init; }
    public BulkUpdateMode TagMode { get; init; } = BulkUpdateMode.Add;
    /// <inheritdoc cref="BulkVideoUpdateDto.CustomFields"/>
    public Dictionary<string, object?>? CustomFields { get; init; }
    public BulkUpdateMode CustomFieldMode { get; init; } = BulkUpdateMode.Add;
    /// <summary>Saves every selected item for later for the current user (true) or removes them (false).</summary>
    public bool? SaveForLater { get; init; }
}

public record BulkImageUpdateDto
{
    public List<int> Ids { get; init; } = [];
    public List<string>? ClearFields { get; init; }
    public int? Rating { get; init; }
    public bool? Favorite { get; init; }
    public bool? Organized { get; init; }
    public int? StudioId { get; init; }
    [PartialDate]
    public string? Date { get; init; }
    public string? Code { get; init; }
    public string? Details { get; init; }
    public string? Photographer { get; init; }
    public List<int>? TagIds { get; init; }
    public BulkUpdateMode TagMode { get; init; } = BulkUpdateMode.Add;
    public List<int>? PerformerIds { get; init; }
    public BulkUpdateMode PerformerMode { get; init; } = BulkUpdateMode.Add;
    public List<int>? GalleryIds { get; init; }
    public BulkUpdateMode GalleryMode { get; init; } = BulkUpdateMode.Add;
    /// <summary>Saves every selected item for later for the current user (true) or removes them (false).</summary>
    public bool? SaveForLater { get; init; }
}

public record BulkGalleryUpdateDto
{
    public List<int> Ids { get; init; } = [];
    public List<string>? ClearFields { get; init; }
    public int? Rating { get; init; }
    public bool? Favorite { get; init; }
    public bool? Organized { get; init; }
    public int? StudioId { get; init; }
    [PartialDate]
    public string? Date { get; init; }
    public string? Code { get; init; }
    public string? Details { get; init; }
    public string? Photographer { get; init; }
    public List<int>? TagIds { get; init; }
    public BulkUpdateMode TagMode { get; init; } = BulkUpdateMode.Add;
    public List<int>? PerformerIds { get; init; }
    public BulkUpdateMode PerformerMode { get; init; } = BulkUpdateMode.Add;
    /// <summary>Saves every selected item for later for the current user (true) or removes them (false).</summary>
    public bool? SaveForLater { get; init; }
}

public record BulkAudioUpdateDto
{
    public List<int> Ids { get; init; } = [];
    public List<string>? ClearFields { get; init; }
    public bool? Organized { get; init; }
    public int? StudioId { get; init; }
    [PartialDate]
    public string? Date { get; init; }
    public string? Code { get; init; }
    public string? Details { get; init; }
    public List<int>? TagIds { get; init; }
    public BulkUpdateMode TagMode { get; init; } = BulkUpdateMode.Add;
    public List<int>? PerformerIds { get; init; }
    public BulkUpdateMode PerformerMode { get; init; } = BulkUpdateMode.Add;
    /// <inheritdoc cref="BulkVideoUpdateDto.CustomFields"/>
    public Dictionary<string, object?>? CustomFields { get; init; }
    public BulkUpdateMode CustomFieldMode { get; init; } = BulkUpdateMode.Add;
    /// <summary>Saves every selected item for later for the current user (true) or removes them (false).</summary>
    public bool? SaveForLater { get; init; }
}

public record BulkTextDocumentUpdateDto
{
    public List<int> Ids { get; init; } = [];
    public List<string>? ClearFields { get; init; }
    public bool? Organized { get; init; }
    public int? StudioId { get; init; }
    [PartialDate]
    public string? Date { get; init; }
    public string? Code { get; init; }
    public string? Details { get; init; }
    public List<int>? TagIds { get; init; }
    public BulkUpdateMode TagMode { get; init; } = BulkUpdateMode.Add;
    public List<int>? PerformerIds { get; init; }
    public BulkUpdateMode PerformerMode { get; init; } = BulkUpdateMode.Add;
    /// <summary>Saves every selected item for later for the current user (true) or removes them (false).</summary>
    public bool? SaveForLater { get; init; }
}

public record BulkStudioUpdateDto
{
    public List<int> Ids { get; init; } = [];
    public List<string>? ClearFields { get; init; }
    public int? Rating { get; init; }
    public bool? Favorite { get; init; }
    public string? Details { get; init; }
    public bool? Organized { get; init; }
    public List<int>? TagIds { get; init; }
    public BulkUpdateMode TagMode { get; init; } = BulkUpdateMode.Add;
    /// <summary>Saves every selected item for later for the current user (true) or removes them (false).</summary>
    public bool? SaveForLater { get; init; }
}

public record BulkTagUpdateDto
{
    public List<int> Ids { get; init; } = [];
    public List<string>? ClearFields { get; init; }
    public string? Description { get; init; }
    public string? Color { get; init; }
    public int? TagGroupId { get; init; }
    public double? MinOccurrenceSec { get; init; }
    public double? MinOccurrencePercent { get; init; }
    public bool? Organized { get; init; }
    public bool? Favorite { get; init; }
    public int? Rating { get; init; }
    public List<int>? ParentIds { get; init; }
    public BulkUpdateMode ParentMode { get; init; } = BulkUpdateMode.Add;
    public List<int>? ChildIds { get; init; }
    public BulkUpdateMode ChildMode { get; init; } = BulkUpdateMode.Add;
    /// <summary>Saves every selected item for later for the current user (true) or removes them (false).</summary>
    public bool? SaveForLater { get; init; }
}

public record BulkGroupUpdateDto
{
    public List<int> Ids { get; init; } = [];
    public List<string>? ClearFields { get; init; }
    public int? Rating { get; init; }
    public int? StudioId { get; init; }
    [PartialDate]
    public string? Date { get; init; }
    public string? Director { get; init; }
    public string? Description { get; init; }
    public List<int>? TagIds { get; init; }
    public BulkUpdateMode TagMode { get; init; } = BulkUpdateMode.Add;
    public bool? ShowInVideoLists { get; init; }
    /// <summary>Saves every selected item for later for the current user (true) or removes them (false).</summary>
    public bool? SaveForLater { get; init; }
}

// ===== MERGE DTOs =====
public record VideoMergeDto(int TargetId, List<int> SourceIds)
{
    // Not positional parameters: that would change the constructor and Deconstruct that extensions
    // compiled against Cove 1.4 bind to. See src/Cove.Sdk/README.md.
    public VideoMergeMetadataDto? Metadata { get; init; }
    /// <summary>What happens to the merged copies' files. Omitted means attach them to the kept video.</summary>
    public VideoMergeFileHandlingDto? FileHandling { get; init; }
}

/// <summary>
/// <paramref name="Mode"/> is "attach" (the files move onto the kept video) or "remove" (the files leave
/// with the merged copy, which is deleted like any other video; the delete flags apply as they do there).
/// </summary>
public record VideoMergeFileHandlingDto(string Mode = "attach", bool DeleteFiles = false, bool DeleteGenerated = true)
{
    public const string AttachMode = "attach";
    public const string RemoveMode = "remove";
}

/// <summary>Asks, before a merge, what removing the source videos' files would do to their timeline-bound items.</summary>
public record VideoMergeAssessRequestDto(int TargetId, List<int> SourceIds);

/// <param name="FilesEquivalent">The source's primary file is equivalent to the target's, so its markers can move.</param>
/// <param name="TimelineItemCount">User markers and timed group items on the source that depend on its timeline.</param>
public record VideoMergeAssessmentDto(int VideoId, bool FilesEquivalent, int TimelineItemCount);

// Omitted scalar choices follow the default policy: an empty kept value is filled from the source and a
// conflict keeps the kept value. Omitted list choices keep the combined collections. Empty lists clear
// visible items.
public record VideoMergeMetadataDto(
    Dictionary<string, string>? Fields = null,
    List<int>? TagIds = null,
    List<int>? PerformerIds = null,
    List<int>? GalleryIds = null,
    List<string>? Urls = null,
    List<VideoRemoteIdDto>? RemoteIds = null,
    Dictionary<string, string>? CustomFields = null)
{
    // Not a positional parameter, for the reason given on VideoMergeDto.
    /// <summary>What a person typed in the review. It wins over the choice of a side for the same field.</summary>
    public VideoReviewEditsDto? Edits { get; init; }
}
public record PerformerMergeDto(int TargetId, List<int> SourceIds);
public record TagMergeDto(int TargetId, List<int> SourceIds);
public record StudioMergeDto(int TargetId, List<int> SourceIds);

// ===== GROUP HIERARCHY DTOs =====
public record AddSubGroupDto(int SubGroupId, int? OrderIndex = null, string? Description = null);
public record ReorderSubGroupsDto(List<int> SubGroupIds);

// ===== BATCH/BULK DTOs =====
public record BatchDeleteDto(List<int> Ids, bool DeleteFiles = false, bool DeleteGenerated = false);

// The duplicate-search records below describe the original single-deletion workflow. The review workflow's
// contracts live in Cove.Api; these remain only so already-compiled extensions that reference them still load.
public sealed record DuplicateSearchRequestDto(
    string MatchType = "fingerprint",
    int Distance = 8,
    double? DurationDiff = 10);

public sealed record DuplicateSearchStartDto(Guid SearchId, string JobId, int CandidateCount);

public sealed record DuplicateSearchInfoDto(
    Guid Id,
    string? JobId,
    string MatchType,
    int Distance,
    double DurationDiff,
    string Status,
    string? Error,
    int CandidateCount,
    int GroupCount,
    int VideoCount,
    int UnkeptVideoCount,
    int UnkeptFileCount,
    long UnkeptBytes,
    string? DeletionJobId,
    DateTime CreatedAt,
    DateTime? StartedAt,
    DateTime? CompletedAt,
    DateTime ExpiresAt);

public sealed record DuplicateSearchGroupDecisionDto(IReadOnlyList<int> KeepVideoIds);

public sealed record DuplicateSearchDeleteRequestDto(bool DeleteFiles = false, bool DeleteGenerated = false);

public sealed record DuplicateSearchGroupDto(
    int Id,
    int Position,
    IReadOnlyList<VideoDto> Videos,
    IReadOnlyList<int> KeepVideoIds);

public sealed record DuplicateSearchGroupPageDto(
    IReadOnlyList<DuplicateSearchGroupDto> Items,
    int TotalCount,
    int Page,
    int PerPage,
    bool HasMore);

public interface IEntityMutationResult
{
    IReadOnlyList<int> EntityIds { get; }
}

public sealed record BulkUpdateResult([property: JsonIgnore] IReadOnlyList<int> EntityIds) : IEntityMutationResult
{
    public int Updated => EntityIds.Count;
}

public sealed record BulkDeleteResult([property: JsonIgnore] IReadOnlyList<int> EntityIds) : IEntityMutationResult
{
    public int Deleted => EntityIds.Count;
}

public sealed record BulkDeleteWithSkippedResult(
    [property: JsonIgnore] IReadOnlyList<int> EntityIds,
    int Skipped) : IEntityMutationResult
{
    public int Deleted => EntityIds.Count;
}

// ===== FILE OPERATION DTOs =====
public record MoveFilesDto(List<int> FileIds, string DestinationPath);
public record DeleteFilesDto(List<int> FileIds, bool DeleteFromDisk);
public record FileSetFingerprintsDto(int FileId, List<FingerprintEntryDto> Fingerprints);
public record FingerprintEntryDto(string Type, string Value);
public record VideoAssignFileDto(int FileId);
public record VideoSplitMetadataDto(
    string? Title = null, string? Code = null, string? Details = null, string? Director = null,
    [param: PartialDate] string? Date = null, bool IsVr = false, int? StudioId = null,
    List<string>? Urls = null, List<int>? TagIds = null, List<int>? PerformerIds = null,
    List<int>? GalleryIds = null, Dictionary<string, object>? CustomFields = null);

public record VideoSplitFileDto(int FileId, string? Title = null, string? Details = null, string? Director = null,
    VideoSplitMetadataDto? Metadata = null);
public record VideoSetPrimaryFileDto(
    int FileId,
    string Resolution = "direct",
    List<Cove.Core.Services.AlignmentAnchor>? Anchors = null,
    List<VideoTimedDependencyRef>? DeleteDependencies = null,
    int? ExpectedPrimaryFileId = null);
public record VideoTimedDependencyRef(string Kind, int Id);
public record GallerySetCoverDto(int ImageId);
public record EntityImageCoverSourceDto(int? ImageId = null, int? VideoId = null);

// ===== GALLERY ADVANCED DTOs =====
public record GalleryAddImagesDto(List<int> ImageIds);
public record GalleryRemoveImagesDto(List<int> ImageIds);
public record GalleryChapterDto(int Id, string Title, int ImageIndex, int GalleryId, string CreatedAt, string UpdatedAt);
public record GalleryChapterCreateDto(string Title, int ImageIndex);
public record GalleryChapterUpdateDto(string? Title, int? ImageIndex);

// ===== GROUP ADVANCED DTOs =====
public record GroupSubGroupsDto(List<GroupSubGroupEntryDto> SubGroups);
public record GroupSubGroupEntryDto(int GroupId, int VideoIndex);

// ===== METADATA OPERATION DTOs =====
/// <summary>A folder offered in the selective scan/generate picker. <see cref="HasChildren"/> lets the
/// UI show an expand affordance only for folders that actually contain subfolders.</summary>
public record LibraryFolderDto(string Name, string Path, bool HasChildren);

public record ScanOptionsDto
{
    public List<string>? Paths { get; init; }
    public bool ScanGenerators { get; init; }
    public bool ScanGenerateCovers { get; init; }
    public bool ScanGeneratePreviews { get; init; }
    public bool ScanGenerateSprites { get; init; }
    /// <summary>For VR videos, also make the stereoscopic cover and preview clip a headset shows.</summary>
    public bool ScanGenerateVrStereo { get; init; }
    public bool ScanGeneratePhashes { get; init; }
    public bool ScanGenerateMd5 { get; init; }
    public bool ScanGenerateThumbnails { get; init; }
    public bool ScanGenerateImagePhashes { get; init; }
    public bool ScanGenerateAudioPhashes { get; init; }
    public bool ScanGenerateTextPhashes { get; init; }
    public bool Rescan { get; init; }
}

public record GenerateOptionsDto
{
    public bool Thumbnails { get; init; } = true;
    public bool Previews { get; init; }
    public bool Sprites { get; init; }
    /// <summary>For VR videos, also make the stereoscopic (both eyes) cover and preview clip a headset shows.
    /// The ordinary cover, preview and sprites of a VR video are always one eye, for flat screens.</summary>
    public bool VrStereo { get; init; }
    /// <summary>The frame at the start of each video segment without a chosen cover, shown as its picture.
    /// Without it a segment shows the sprite tile at its start.</summary>
    public bool SegmentCovers { get; init; }
    /// <summary>The segment kinds (such as "tag" or "face", compared without case; "" for segments without one)
    /// Segment Covers makes frames for. Null means every kind except face.</summary>
    public List<string>? SegmentCoverKinds { get; init; }
    public bool Phashes { get; init; }
    public bool Md5 { get; init; }
    public bool ImageThumbnails { get; init; }
    public bool ImagePhashes { get; init; }
    public bool GalleryThumbnails { get; init; }
    public bool AudioPhashes { get; init; }
    public bool TextPhashes { get; init; }
    public bool Overwrite { get; init; }
    public List<int>? VideoIds { get; init; }
    public List<int>? ImageIds { get; init; }
    public List<int>? AudioIds { get; init; }
    public List<int>? TextIds { get; init; }
    public List<string>? Paths { get; init; }
}

public record CleanOptionsDto
{
    public List<string>? Paths { get; init; }
    public bool DryRun { get; init; }
}

public record ExportOptionsDto
{
    public bool IncludeVideos { get; init; } = true;
    public bool IncludePerformers { get; init; } = true;
    public bool IncludeStudios { get; init; } = true;
    public bool IncludeTags { get; init; } = true;
    public bool IncludeGalleries { get; init; } = true;
    public bool IncludeGroups { get; init; } = true;
}

public record ImportOptionsDto
{
    public string FilePath { get; init; } = "";
    public bool DuplicateHandling { get; init; } // true = overwrite
}

public record SyncFingerprintsOptionsDto
{
    public string? SourceUrl { get; init; }
    public string? ApiKey { get; init; }
}

// ===== IDENTIFY/TAGGER DTOs =====
public record IdentifyOptionsDto
{
    public List<string>? Sources { get; init; }
    public List<int>? VideoIds { get; init; }
    public bool SetCoverImage { get; init; } = true;
    public bool SetTags { get; init; } = true;
    public bool SetPerformers { get; init; } = true;
    public bool SetStudio { get; init; } = true;
    public bool? CreateTags { get; init; }
    public bool? CreatePerformers { get; init; }
    public bool? CreateStudios { get; init; }
    public bool MarkOrganized { get => MarkOrganizedChoice ?? false; init => MarkOrganizedChoice = value; }
    /// <summary>
    /// What the caller set <see cref="MarkOrganized"/> to. Null when it was not set, which uses the configured
    /// default. Separate because shipped extensions bind to <see cref="MarkOrganized"/> as a plain bool.
    /// </summary>
    [JsonIgnore]
    public bool? MarkOrganizedChoice { get; private init; }
    // No longer read: several plausible candidates now lower each other's confidence instead. Kept
    // because shipped extensions and saved requests set it.
    public bool SkipMultipleMatches { get; init; } = true;
    /// <summary>
    /// The confidence, in percent, a candidate must reach to be applied in this run. Null uses the
    /// configured default.
    /// </summary>
    public int? MinConfidence { get; init; }
    /// <summary>Score and record what would be applied, without changing any video.</summary>
    public bool DryRun { get; init; }
    public bool SkipSingleNamePerformers { get; init; } = true;
    public Dictionary<string, string>? FieldStrategies { get; init; }
    // The performer genders to keep, as the metadata server spells them (matched after stripping
    // punctuation and casing, with "Unknown" standing for a performer whose gender it does not state).
    // Null applies no filter; an empty list allows no gender at all.
    public List<string>? PerformerGenders { get; init; }
}

// ===== DATABASE OPERATION DTOs =====
public record BackupResultDto(string BackupPath, long SizeBytes, string Timestamp);

public record ConfigBackupResultDto(string BackupPath, long SizeBytes, string Timestamp);

public record WipeResultDto(string Message, string BackupPath, string Timestamp, string? ConfigBackupPath);
public record RestoreBackupRequestDto(string BackupPath);
public record RestoreBackupResultDto(string Message, string BackupPath, string? PreRestoreBackupPath);
public record DatabaseMigrationResultDto(
    string Message,
    string[] AppliedMigrations,
    string[] PendingMigrations,
    string? PreMigrationBackupPath,
    bool MigrationRequired);

// ===== SCRAPER DTOs =====
public record ScrapeUrlDto(string Url, string ContentType);

public record ScrapedVideoDto
{
    public string? SourceScraperId { get; init; }
    public string? Title { get; init; }
    public string? Code { get; init; }
    public string? Details { get; init; }
    public string? Director { get; init; }
    public string? Date { get; init; }
    public string? ImageUrl { get; init; }
    public List<string> Urls { get; init; } = [];
    public string? StudioName { get; init; }
    public List<string> PerformerNames { get; init; } = [];
    public List<string> TagNames { get; init; } = [];
}

public record ScrapedPerformerDto
{
    public string? SourceScraperId { get; init; }
    public string? Name { get; init; }
    public string? Disambiguation { get; init; }
    public string? Gender { get; init; }
    public string? Birthdate { get; init; }
    public string? Country { get; init; }
    public string? Ethnicity { get; init; }
    public string? EyeColor { get; init; }
    public string? HairColor { get; init; }
    public int? HeightCm { get; init; }
    public int? Weight { get; init; }
    public string? Measurements { get; init; }
    public string? Tattoos { get; init; }
    public string? Piercings { get; init; }
    public string? Details { get; init; }
    public string? ImageUrl { get; init; }
    public List<string> Urls { get; init; } = [];
    public List<string> Aliases { get; init; } = [];
    public List<string> TagNames { get; init; } = [];
}

public record ScrapedGalleryDto
{
    public string? Title { get; init; }
    public string? Code { get; init; }
    public string? Date { get; init; }
    public string? Details { get; init; }
    public string? Photographer { get; init; }
    public string? ImageUrl { get; init; }
    public List<string> Urls { get; init; } = [];
    public string? StudioName { get; init; }
    public List<string> PerformerNames { get; init; } = [];
    public List<string> TagNames { get; init; } = [];
}

public record ScrapedImageDto
{
    public string? SourceScraperId { get; init; }
    public string? Title { get; init; }
    public string? Date { get; init; }
    public string? Details { get; init; }
    public string? Photographer { get; init; }
    public string? ImageUrl { get; init; }
    public List<string> Urls { get; init; } = [];
    public string? StudioName { get; init; }
    public List<string> PerformerNames { get; init; } = [];
    public List<string> TagNames { get; init; } = [];
    public string? GalleryTitle { get; init; }
}

public record ScrapedAudioDto
{
    public string? Title { get; init; }
    public string? Code { get; init; }
    public string? Date { get; init; }
    public string? Details { get; init; }
    public string? ImageUrl { get; init; }
    public List<string> Urls { get; init; } = [];
    public string? StudioName { get; init; }
    public List<string> PerformerNames { get; init; } = [];
    public List<string> TagNames { get; init; } = [];
}

public record ScrapedTextDto
{
    public string? Title { get; init; }
    public string? Code { get; init; }
    public string? Date { get; init; }
    public string? Details { get; init; }
    public string? ImageUrl { get; init; }
    public List<string> Urls { get; init; } = [];
    public string? StudioName { get; init; }
    public List<string> PerformerNames { get; init; } = [];
    public List<string> TagNames { get; init; } = [];
}

public record ScrapedGroupDto
{
    public string? SourceScraperId { get; init; }
    public string? Name { get; init; }
    public List<string> Aliases { get; init; } = [];
    public int? Duration { get; init; }
    public string? Date { get; init; }
    public string? Director { get; init; }
    public string? Details { get; init; }
    public string? Synopsis { get; init; }
    public int? Rating { get; init; }
    public string? ImageUrl { get; init; }
    public List<string> Urls { get; init; } = [];
    public string? StudioName { get; init; }
    public List<string> TagNames { get; init; } = [];
}

public record VideoScrapeFingerprint(string Type, string Value, double? Duration = null);

public record VideoScrapeFile
{
    public string Path { get; init; } = string.Empty;
    public string? Format { get; init; }
    public int? Width { get; init; }
    public int? Height { get; init; }
    public double? DurationSeconds { get; init; }
    public string? VideoCodec { get; init; }
    public string? AudioCodec { get; init; }
    public double? FrameRate { get; init; }
    public long? BitRate { get; init; }
    public long? SizeBytes { get; init; }
    public List<VideoScrapeFingerprint> Fingerprints { get; init; } = [];
}

public record VideoScrapeInput
{
    public int? LocalVideoId { get; init; }
    public string? Url { get; init; }
    public List<string> Urls { get; init; } = [];
    public string? Title { get; init; }
    public string? Code { get; init; }
    public string? Date { get; init; }
    public string? Details { get; init; }
    public string? Director { get; init; }
    public List<VideoScrapeFile> Files { get; init; } = [];
}

public record PerformerScrapeInput
{
    public int? LocalPerformerId { get; init; }
    public string? Url { get; init; }
    public List<string> Urls { get; init; } = [];
    public string? Name { get; init; }
    public string? Disambiguation { get; init; }
    public string? Gender { get; init; }
    public string? Birthdate { get; init; }
    public string? Country { get; init; }
    public string? Ethnicity { get; init; }
    public string? EyeColor { get; init; }
    public string? HairColor { get; init; }
    public int? HeightCm { get; init; }
    public int? Weight { get; init; }
    public string? Measurements { get; init; }
    public string? Details { get; init; }
    public List<string> Aliases { get; init; } = [];
}

public record GalleryScrapeInput
{
    public int? LocalGalleryId { get; init; }
    public string? Url { get; init; }
    public List<string> Urls { get; init; } = [];
    public string? Title { get; init; }
    public string? Code { get; init; }
    public string? Date { get; init; }
    public string? Details { get; init; }
    public string? Photographer { get; init; }
}

public record ImageScrapeInput
{
    public int? LocalImageId { get; init; }
    public string? Url { get; init; }
    public List<string> Urls { get; init; } = [];
    public string? Title { get; init; }
    public string? Date { get; init; }
    public string? Details { get; init; }
    public string? Photographer { get; init; }
}

public record AudioScrapeInput
{
    public int? LocalAudioId { get; init; }
    public string? Url { get; init; }
    public List<string> Urls { get; init; } = [];
    public string? Title { get; init; }
    public string? Code { get; init; }
    public string? Date { get; init; }
    public string? Details { get; init; }
}

public record TextScrapeInput
{
    public int? LocalTextId { get; init; }
    public string? Url { get; init; }
    public List<string> Urls { get; init; } = [];
    public string? Title { get; init; }
    public string? Code { get; init; }
    public string? Date { get; init; }
    public string? Details { get; init; }
}

public record GroupScrapeInput
{
    public int? LocalGroupId { get; init; }
    public string? Url { get; init; }
    public List<string> Urls { get; init; } = [];
    public string? Name { get; init; }
    public string? Aliases { get; init; }
    public int? Duration { get; init; }
    public string? Date { get; init; }
    public string? Director { get; init; }
    public string? Details { get; init; }
    public string? Synopsis { get; init; }
}

// ===== SCRAPER EXECUTION REQUEST DTOs =====
public record RecomputeDerivedCountsResult(int EntitiesRecomputed);
public record ScrapeUrlRequest(string ScraperId, string EntityType, string Url);
public record ScrapeNameRequest(string ScraperId, string EntityType, string Name);
public record ScrapeFragmentRequest(string ScraperId, string EntityType, Dictionary<string, object> Fragment);
public record ScraperMatchUrlRequest(string Url, string? EntityType = null);

// ===== PLUGIN DTOs =====
public record PluginDto(string Id, string Name, string Description, string Version, bool Enabled, List<PluginTaskDto> Tasks, List<PluginSettingSchemaDto>? Settings = null, string? Url = null);
public record PluginSettingSchemaDto(string Name, string Type, string? DisplayName, string? Description);
public record PluginTaskDto(string Name, string Description);
public record RunPluginTaskDto(string PluginId, string TaskName, Dictionary<string, string>? Args);
public record PluginSettingsDto(Dictionary<string, bool> EnabledMap);

// ===== DIRECTORY LISTING =====
public record DirectoryEntryDto(string Path, bool IsDirectory);
