using Cove.Core.Interfaces;

namespace Cove.Data.Services;

/// <summary>
/// The face link changes made in the current scope (one per request). Link changes are recorded before the
/// face itself is saved, so the faces they affect are re-scored once the request's work is done, all
/// changes together: see <see cref="FaceTopSuggestionService.RefreshAfterLinkChangesAsync"/>.
/// </summary>
public sealed class FaceLinkChangeLog
{
    private readonly List<FaceLinkChange> _changes = [];

    public void Record(FaceLinkChange change)
    {
        lock (_changes)
            _changes.Add(change);
    }

    /// <summary>Returns and forgets the recorded changes.</summary>
    public IReadOnlyList<FaceLinkChange> TakeAll()
    {
        lock (_changes)
        {
            var changes = _changes.ToArray();
            _changes.Clear();
            return changes;
        }
    }
}
