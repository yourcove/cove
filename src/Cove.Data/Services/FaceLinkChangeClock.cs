namespace Cove.Data.Services;

/// <summary>
/// When a face was last linked to or unlinked from a performer in this process. A link changes which performer
/// other faces most resemble, but their stored top suggestions are left alone while the user is linking, so
/// they do not shift underfoot. Once links have stopped changing for a while, the materializer re-scores every
/// stored suggestion computed before the last change.
/// </summary>
/// <remarks>Kept in memory: after a restart, stored suggestions are refreshed after the next link change.</remarks>
public sealed class FaceLinkChangeClock(TimeProvider? time = null)
{
    private readonly TimeProvider _time = time ?? TimeProvider.System;
    private long _lastChangeTicks;

    /// <summary>How long links must stay unchanged before stale suggestions are re-scored.</summary>
    public static readonly TimeSpan QuietPeriod = TimeSpan.FromMinutes(5);

    public void LinksChanged() => Interlocked.Exchange(ref _lastChangeTicks, _time.GetUtcNow().UtcTicks);

    /// <summary>The last link change, once <see cref="QuietPeriod"/> has passed since it; otherwise null.</summary>
    public DateTime? SettledChange()
    {
        var ticks = Interlocked.Read(ref _lastChangeTicks);
        if (ticks == 0)
            return null;
        var changedAt = new DateTime(ticks, DateTimeKind.Utc);
        return _time.GetUtcNow().UtcDateTime - changedAt >= QuietPeriod ? changedAt : null;
    }
}
