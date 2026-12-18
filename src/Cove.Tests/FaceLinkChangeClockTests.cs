using Cove.Data.Services;
using Xunit;

namespace Cove.Tests;

public sealed class FaceLinkChangeClockTests
{
    [Fact]
    public void SettlesOnlyAfterLinksStopChangingForTheQuietPeriod()
    {
        var time = new ManualTime(new DateTimeOffset(2026, 12, 18, 12, 0, 0, TimeSpan.Zero));
        var clock = new FaceLinkChangeClock(time);
        Assert.Null(clock.SettledChange());

        clock.LinksChanged();
        var firstChange = time.GetUtcNow().UtcDateTime;
        time.Advance(FaceLinkChangeClock.QuietPeriod - TimeSpan.FromSeconds(1));
        Assert.Null(clock.SettledChange());

        // Another link while the user is still linking restarts the wait and moves the cut-off.
        clock.LinksChanged();
        var secondChange = time.GetUtcNow().UtcDateTime;
        time.Advance(TimeSpan.FromSeconds(2));
        Assert.Null(clock.SettledChange());
        time.Advance(FaceLinkChangeClock.QuietPeriod);
        Assert.Equal(secondChange, clock.SettledChange());
        Assert.NotEqual(firstChange, clock.SettledChange());
    }

    private sealed class ManualTime(DateTimeOffset now) : TimeProvider
    {
        private DateTimeOffset _now = now;
        public override DateTimeOffset GetUtcNow() => _now;
        public void Advance(TimeSpan by) => _now += by;
    }
}
