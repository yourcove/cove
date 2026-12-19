namespace Cove.Core.Interfaces;

/// <summary>A face's performer link changing from <paramref name="OldPerformerId"/> to <paramref name="NewPerformerId"/>.</summary>
public sealed record FaceLinkChange(int FaceId, int? OldPerformerId, int? NewPerformerId);

/// <summary>
/// Optional companion to <see cref="IFaceSuggester"/>. Linking or unlinking a face changes the suggestions of
/// the faces that resemble it, but only of a few of them. The host stores each unlinked face's top suggestion,
/// and after link changes it re-scores only the faces a provider names here, instead of every face.
/// </summary>
/// <remarks>
/// Name every unlinked face whose top suggestion from this provider could change, and as few others as
/// possible: each one named is re-scored while the request that changed the links waits. Faces not named
/// keep their stored suggestion until they are next re-scored.
/// </remarks>
public interface IFaceLinkImpactProvider
{
    Task<IReadOnlyCollection<int>> FindFacesToRescoreAsync(
        IReadOnlyCollection<FaceLinkChange> changes,
        CancellationToken cancellationToken = default);
}
