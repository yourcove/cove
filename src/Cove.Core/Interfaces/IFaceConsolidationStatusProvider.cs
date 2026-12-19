namespace Cove.Core.Interfaces;

/// <summary>
/// No longer read by the host: linking faces does not start a merge check. Kept so extensions built against it
/// still load.
/// A provider's current or recent automatic merge check for a performer. State is waiting, running,
/// completed or failed. The host returns idle when there is no report. A check can cover multiple
/// users' links, so it carries no face identifiers, counts or job details.
/// </summary>
public sealed record FaceConsolidationStatus(string State, int? QuietSeconds = null, bool Merged = false, bool KeptForReview = false);

public interface IFaceConsolidationStatusProvider
{
    FaceConsolidationStatus? GetStatus(int performerId);
}

/// <summary>No longer called by the host: linking faces does not queue a merge check. Kept so extensions built
/// against it still load.
/// Optional acknowledgement for a saved face batch. Return true only after the
/// waiting check is durable. Repeated requests for a performer share a quiet period.</summary>
public interface IFaceConsolidationQueue
{
    Task<bool> EnsureQueuedAsync(int performerId);
}

public sealed record HeldFace(int FaceId, int? MainFaceId, string Reason, int SupportingFiles);

/// <summary>Review previously excluded links individually. Revalidate the exact pair on confirmation.</summary>
public interface IHeldFaceReview
{
    Task<IReadOnlyList<HeldFace>> InspectAsync(int performerId, CancellationToken ct);
    Task<bool> MergeAsync(int performerId, int faceId, int mainFaceId, CancellationToken ct);
}
