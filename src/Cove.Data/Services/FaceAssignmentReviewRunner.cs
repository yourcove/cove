using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cove.Data.Services;

/// <summary>
/// Keeps the suspicious-assignment findings current without polling. Whatever changes linked faces' tracks
/// (a link change, an AI run over a file, a face edit) reports it here, and the next read of the findings
/// brings them up to date first. The faces list only starts that work and shows the saved findings meanwhile. The review itself recomputes only the performers whose tracks changed.
/// </summary>
/// <remarks>
/// Reads re-check every saved finding against the current faces and tracks, so a change nobody reported can
/// only delay a new finding; it never shows a wrong one. Nothing has been reviewed when the process starts, so
/// the first read reviews every linked face once.
/// </remarks>
public sealed class FaceAssignmentReviewRunner(ILogger<FaceAssignmentReviewRunner> logger, IServiceScopeFactory? scopes = null)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly FaceAssignmentReview _review = new();
    private long _changes = 1;
    private long _reviewed;
    private int _inBackground;

    /// <summary>Records that linked faces' tracks may have changed.</summary>
    public void LinkedFacesChanged() => Interlocked.Increment(ref _changes);

    /// <summary>How often a change was reported.</summary>
    internal long ChangeCount => Interlocked.Read(ref _changes);

    /// <summary>What the last review compared a performer's appearances with. Waits for a review that is running.</summary>
    internal async Task<IReadOnlyList<FaceAssignmentReview.Reference>> ReferencesForAsync(int performerId, CancellationToken ct)
    {
        await _gate.WaitAsync(ct);
        try
        {
            return _review.ReferencesFor(performerId);
        }
        finally
        {
            _gate.Release();
        }
    }

    /// <summary>
    /// Starts a review of the changes recorded since the last one, if any, for a page that must not wait for it.
    /// Returns the running work, or null when there is none to start.
    /// </summary>
    public Task? RefreshInBackground()
    {
        if (scopes is null || Interlocked.Read(ref _reviewed) >= Interlocked.Read(ref _changes)
            || Interlocked.CompareExchange(ref _inBackground, 1, 0) != 0)
            return null;
        // Not on behalf of the user whose request started it: the findings are shared.
        using (ExecutionContext.SuppressFlow())
            return Task.Run(async () =>
            {
                try
                {
                    await using var scope = scopes.CreateAsyncScope();
                    await EnsureCurrentAsync(scope.ServiceProvider.GetRequiredService<CoveContext>());
                }
                catch (Exception ex)
                {
                    logger.LogWarning(ex, "Could not start the review of suspicious face assignments");
                }
                finally
                {
                    Interlocked.Exchange(ref _inBackground, 0);
                }
            });
    }

    /// <summary>Reviews the changes recorded since the last review, if any.</summary>
    public async Task EnsureCurrentAsync(CoveContext db)
    {
        if (Interlocked.Read(ref _reviewed) >= Interlocked.Read(ref _changes))
            return;
        await _gate.WaitAsync();
        try
        {
            var target = Interlocked.Read(ref _changes);
            if (Interlocked.Read(ref _reviewed) >= target)
                return;
            // Not cancelled with the request: the work is shared by every later read.
            await _review.RefreshAsync(db, CancellationToken.None);
            Interlocked.Exchange(ref _reviewed, target);
        }
        catch (Exception ex)
        {
            // Nothing half-saved may go along with what the request itself saves later.
            db.ChangeTracker.Clear();
            logger.LogWarning(ex, "Could not review suspicious face assignments; showing the findings saved earlier");
        }
        finally
        {
            _gate.Release();
        }
    }
}
