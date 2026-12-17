using Cove.Api.Services;

namespace Cove.Tests;

public class MetadataServerRateLimitTests
{
    private static readonly MetadataServerRateLimit[] TenSecondsAndAMinute =
        [new(108, TimeSpan.FromMinutes(1)), new(18, TimeSpan.FromSeconds(10))];

    [Theory]
    [InlineData("https://theporndb.net/graphql")]
    [InlineData("https://api.theporndb.net/")]
    [InlineData("api.theporndb.net/graphql")]
    public void EveryAddressOfThePornDb_GetsItsPublishedLimitsWithHeadroom(string endpoint)
    {
        var limits = MetadataServerRequestPolicy.LimitsFor(endpoint);

        Assert.Equal([new(108, TimeSpan.FromMinutes(1)), new(18, TimeSpan.FromSeconds(10))], limits);
        Assert.Equal(TimeSpan.FromSeconds(10), MetadataServerRequestPolicy.ShortestWindow(endpoint));
    }

    [Fact]
    public void AServerThatPublishesNothing_HasNoLimitsOfItsOwn()
    {
        Assert.Empty(MetadataServerRequestPolicy.LimitsFor("https://stashdb.org/graphql"));
        Assert.Null(MetadataServerRequestPolicy.ShortestWindow("https://stashdb.org/graphql"));
    }

    [Fact]
    public void ABurst_GoesAtOnceUpToTheShortWindowAndThenWaitsForIt()
    {
        var pacer = new MetadataServerWindowPacer(TenSecondsAndAMinute, new StoppedClock());

        var waits = Enumerable.Range(0, 20).Select(_ => pacer.Reserve()).ToArray();

        Assert.All(waits[..18], wait => Assert.Equal(TimeSpan.Zero, wait));
        Assert.Equal(TimeSpan.FromSeconds(10), waits[18]);
        Assert.Equal(TimeSpan.FromSeconds(10), waits[19]);
    }

    [Fact]
    public void ALongRun_NeverPutsMoreInAWindowThanItsLimit()
    {
        var clock = new StoppedClock();
        var pacer = new MetadataServerWindowPacer(TenSecondsAndAMinute, clock);
        var sent = new List<DateTimeOffset>();
        for (var i = 0; i < 400; i++)
        {
            // Callers arrive every 150 ms, faster than either limit allows.
            clock.Now += TimeSpan.FromMilliseconds(150);
            sent.Add(clock.Now + pacer.Reserve());
        }

        foreach (var limit in TenSecondsAndAMinute)
        {
            var most = sent.Max(start => sent.Count(at => at >= start && at < start + limit.Per));
            Assert.Equal(limit.Requests, most);
        }
        Assert.Equal(sent.Order(), sent);
    }

    [Fact]
    public void APause_HoldsBackTheNextRequest()
    {
        var pacer = new MetadataServerWindowPacer(TenSecondsAndAMinute, new StoppedClock());

        pacer.PauseFor(TimeSpan.FromSeconds(7));

        Assert.Equal(TimeSpan.FromSeconds(7), pacer.Reserve());
    }

    private sealed class StoppedClock : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
