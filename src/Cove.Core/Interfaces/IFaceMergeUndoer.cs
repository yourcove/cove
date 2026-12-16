namespace Cove.Core.Interfaces;

/// <summary>What a provider knows about a merge it made: when, and in a few words why.</summary>
public sealed record FaceMergeDescription(int MergedFaceId, DateTime? MergedAt, string? Cause);

/// <summary>The result of asking a provider to undo a merge.</summary>
public sealed record FaceMergeUndoOutcome(bool Handled, bool Succeeded, string? Error = null)
{
    /// <summary>The provider did not make this merge, or kept no record of it.</summary>
    public static readonly FaceMergeUndoOutcome NotHandled = new(false, false);
    public static readonly FaceMergeUndoOutcome Success = new(true, true);

    public static FaceMergeUndoOutcome Failure(string error) => new(true, false, error);
}

/// <summary>
/// Implemented by a face provider that merges faces itself and can separate them again. A provider's merge moves
/// evidence the host knows nothing about, such as the provider's own identity for the face, so only the provider
/// can undo it. The host itself restores the rows moved by a manual merge.
/// </summary>
public interface IFaceMergeUndoer
{
    /// <summary>
    /// Before restoring a manual merge, the host asks providers to remember the user's decision to keep
    /// these face keys apart. Implementations must tolerate retries and ignore keys they do not manage.
    /// </summary>
    Task KeepApartAsync(string sourceKey, string targetKey, CancellationToken cancellationToken = default)
        => Task.CompletedTask;

    /// <summary>The merges among <paramref name="mergedFaceIds"/> that this provider made and can still undo.</summary>
    Task<IReadOnlyList<FaceMergeDescription>> DescribeAsync(
        IReadOnlyCollection<int> mergedFaceIds,
        CancellationToken cancellationToken = default);

    /// <summary>
    /// Makes <paramref name="mergedFaceId"/> a face of its own again: what the merge moved to
    /// <paramref name="targetFaceId"/> returns to it, and it is no longer marked as merged. The host calls this
    /// with a token that is not cancelled when the client goes away: an undo that has begun should finish.
    /// </summary>
    Task<FaceMergeUndoOutcome> TryUndoAsync(
        int mergedFaceId,
        int targetFaceId,
        CancellationToken cancellationToken = default);
}
