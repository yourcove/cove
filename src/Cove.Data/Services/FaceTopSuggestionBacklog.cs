namespace Cove.Data.Services;

/// <summary>
/// Wakes the top-suggestion materializer when there may be faces whose suggestion is missing, instead of it
/// checking on a timer. Saving a face that needs one (see <see cref="CoveContext"/>), clearing stored
/// suggestions in bulk and a face provider appearing all signal it. A signal with nothing to do costs one query.
/// </summary>
public static class FaceTopSuggestionBacklog
{
    private static readonly SemaphoreSlim Pending = new(0, 1);

    public static void Signal()
    {
        try
        {
            if (Pending.CurrentCount == 0)
                Pending.Release();
        }
        catch (SemaphoreFullException)
        {
            // Already signalled.
        }
    }

    internal static Task WaitAsync(CancellationToken cancellationToken) => Pending.WaitAsync(cancellationToken);
}
