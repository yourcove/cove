namespace Cove.Core.DTOs;

public record FaceOverviewDto(
    int Id,
    string? Label,
    int? PerformerId,
    string? PerformerName,
    string? CoverImageUrl,
    bool Ignored,
    int? MergedIntoFaceId,
    int DetectionCount,
    int AppearanceCount,
    int FrameSampleCount,
    int VideoCount,
    int ImageCount,
    FaceTopSuggestionDto? TopSuggestion,
    string? PrimarySourceKey,
    DateTime CreatedAt,
    DateTime UpdatedAt);

public record FaceTopSuggestionDto(
    int PerformerId,
    string PerformerName,
    string? CoverImageUrl,
    float Confidence,
    int? LocalPerformerId = null,
    string? ExternalUrl = null,
    bool LocalPerformerHasImage = false,
    bool LocalPerformerIsLocalOnly = false);

public record FaceAppearanceDto(
    int AppearanceId,
    string HostType,
    int HostId,
    string Title,
    string ThumbnailUrl,
    int FrameSampleCount,
    int RetainedSpatialSampleCount,
    int SegmentCount,
    double? FirstSeenAtSec,
    double? LastSeenAtSec,
    float? TopConfidence);

public record FaceAppearancesResponseDto(
    IReadOnlyList<FaceAppearanceDto> Items,
    int TotalVideos,
    int TotalImages);

/// <summary>
/// One entry of a face's appearances when its images are gathered by gallery: a video, a gallery, or an image that
/// is in no gallery the user can open.
/// </summary>
/// <param name="Kind">"video", "gallery" or "image".</param>
/// <param name="HostCount">The videos or images of the face in this entry: 1 except for a gallery.</param>
/// <param name="Items">A gallery's first images, or the one video or image itself.</param>
public record FaceAppearanceGroupDto(
    string Kind,
    int Id,
    string Title,
    string ThumbnailUrl,
    string? Date,
    int HostCount,
    int FrameSampleCount,
    double? FirstSeenAtSec,
    double? LastSeenAtSec,
    float? TopConfidence,
    IReadOnlyList<FaceAppearanceGroupPerformerDto> Performers,
    IReadOnlyList<FaceAppearanceGroupItemDto> Items);

/// <summary>A performer of a video, gallery or image.</summary>
public record FaceAppearanceGroupPerformerDto(int Id, string Name, string? ImagePath);

/// <param name="Crops">The separate appearances of the face in an image. Empty for a video.</param>
/// <param name="OtherGalleryCount">How many more galleries the image is in, besides the one it is listed under.</param>
public record FaceAppearanceGroupItemDto(
    FaceAppearanceDto Appearance,
    IReadOnlyList<FaceAppearanceCropDto> Crops,
    int OtherGalleryCount);

/// <param name="GroupKey">What a move names this appearance by, or null when only the whole image can be moved.</param>
/// <param name="DetectionId">The detection that shows the face, when one is stored.</param>
public record FaceAppearanceCropDto(string? GroupKey, int? DetectionId);
