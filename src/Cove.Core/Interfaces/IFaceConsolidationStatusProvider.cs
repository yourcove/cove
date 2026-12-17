namespace Cove.Core.Interfaces;

/// <summary>
/// A provider's current or recent automatic merge check for a performer. State is waiting, running,
/// completed or failed. The host returns idle when there is no report. A check can cover multiple
/// users' links, so it carries no face identifiers, counts or job details.
/// </summary>
public sealed record FaceConsolidationStatus(string State, int? QuietSeconds = null, bool Merged = false, bool KeptForReview = false);

public interface IFaceConsolidationStatusProvider
{
    FaceConsolidationStatus? GetStatus(int performerId);
}

/// <summary>Optional acknowledgement for a saved face batch. Return true only after the
/// waiting check is durable. Repeated requests for a performer share a quiet period.</summary>
public interface IFaceConsolidationQueue
{
    Task<bool> EnsureQueuedAsync(int performerId);
}
