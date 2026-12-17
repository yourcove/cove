namespace Cove.Core.Interfaces;

/// <summary>
/// Read-only comparison against confirmed performer links. Return only supported suggestions,
/// using the weakest observation's best similarity, strongest visible competitor and minimum
/// number of distinct supporting assets. Shared media requires individual review.
/// </summary>
public sealed record FaceReviewSupport(float Similarity, float CompetingSimilarity, int SupportingAssets, bool SharesMedia);

public interface IFaceReviewEvidenceProvider
{
    Task<IReadOnlyDictionary<int, FaceReviewSupport>> CompareAsync(
        int performerId, int reviewerId, IReadOnlyCollection<int> candidateIds, CancellationToken cancellationToken);
}
