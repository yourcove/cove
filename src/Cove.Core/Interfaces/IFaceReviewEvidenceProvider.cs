namespace Cove.Core.Interfaces;

/// <summary>
/// Read-only comparison against confirmed performer links. Return only supported suggestions,
/// using the weakest observation's best similarity, strongest visible competitor and minimum
/// number of distinct supporting assets. Shared media requires individual review. <c>Strong</c> marks a match
/// supported across several distinct assets; the rest are weaker matches for individual review.
/// </summary>
public sealed record FaceReviewSupport(float Similarity, float CompetingSimilarity, int SupportingAssets, bool SharesMedia, bool Strong);

public interface IFaceReviewEvidenceProvider
{
    /// <summary>
    /// Return every supported match, strong and weaker, each marked by <see cref="FaceReviewSupport.Strong"/>, in
    /// one comparison: the competitor check reads every other performer's vectors, so callers that need both
    /// groups must not pay for it twice.
    /// </summary>
    Task<IReadOnlyDictionary<int, FaceReviewSupport>> CompareAsync(
        int performerId, int reviewerId, IReadOnlyCollection<int> candidateIds, CancellationToken cancellationToken);
}
