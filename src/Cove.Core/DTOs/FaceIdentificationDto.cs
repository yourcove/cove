using Cove.Core.Interfaces;

namespace Cove.Core.DTOs;

public sealed record FaceIdentificationDto(int Width, int Height, IReadOnlyList<IdentifiedFaceDto> Faces,
    byte[]? AnnotatedImage)
{
    public int FaceCount => Faces.Count;
}

public sealed record IdentifiedFaceDto(int Index, double DetectionConfidence, FaceBox BoundingBox,
    IReadOnlyList<FaceIdentificationMatchDto> Matches);

public sealed record FaceIdentificationMatchDto(int PerformerId, string PerformerName, int FaceId, double Similarity);
