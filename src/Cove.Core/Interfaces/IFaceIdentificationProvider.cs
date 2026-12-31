namespace Cove.Core.Interfaces;

/// <summary>Searches from an upright JPEG without adding it or its embeddings to the library.
/// Return boxes in display pixels and local face IDs only. Cove resolves visible performers.</summary>
public interface IFaceIdentificationProvider
{
    Task<IReadOnlyList<FaceProbe>> IdentifyAsync(Stream jpeg, int width, int height,
        double? minSimilarity, CancellationToken ct);
}

public sealed record FaceProbe(double DetectionConfidence, FaceBox BoundingBox, IReadOnlyList<FaceCandidate> Candidates);
public sealed record FaceBox(int X, int Y, int Width, int Height);
public sealed record FaceCandidate(int FaceId, double Similarity);
