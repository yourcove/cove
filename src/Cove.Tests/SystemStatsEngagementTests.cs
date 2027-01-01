using Cove.Api.Controllers;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Tests;

/// <summary>The Stats page's playback and engagement totals, which it reads from every user's affinities.</summary>
[RequiresPostgres]
public sealed class SystemStatsEngagementTests
{
    [Fact]
    public async Task PlaybackTotalsArePerMediaTypeAndLikeTotalsCountEveryAffinity()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = new CoveContext(database.CreateOptions());
        var alice = new User { Username = "alice", PasswordHash = "test" };
        var bob = new User { Username = "bob", PasswordHash = "test" };
        db.AddRange(alice, bob);
        await db.SaveChangesAsync(ct);
        db.AddRange(
            new UserEntityAffinity { UserId = alice.Id, HostType = AffinityHostType.Video, HostId = 1, ViewCount = 3, CompleteCount = 1, TotalConsumedSec = 100, LikeCount = 2, IsFavorite = true },
            new UserEntityAffinity { UserId = bob.Id, HostType = AffinityHostType.Video, HostId = 1, ViewCount = 4, CompleteCount = 2, TotalConsumedSec = 50.5 },
            new UserEntityAffinity { UserId = alice.Id, HostType = AffinityHostType.Audio, HostId = 2, ViewCount = 1, TotalConsumedSec = 20 },
            new UserEntityAffinity { UserId = alice.Id, HostType = AffinityHostType.Image, HostId = 3, ViewCount = 6, CompleteCount = 6, TotalConsumedSec = 9 },
            new UserEntityAffinity { UserId = alice.Id, HostType = AffinityHostType.Segment, HostId = 4, ViewCount = 2, TotalConsumedSec = 30 },
            // Performers are not played, but their likes and favorites count towards the totals.
            new UserEntityAffinity { UserId = bob.Id, HostType = AffinityHostType.Performer, HostId = 5, ViewCount = 8, TotalConsumedSec = 1_000, LikeCount = 5, DerivedLikeCount = 7, IsFavorite = true });
        await db.SaveChangesAsync(ct);

        var stats = await GetStatsAsync(db, ct);

        Assert.Equal((7L, 3L, 150.5), (stats.VideoPlayCount, stats.VideoCompleteCount, stats.VideoConsumedSeconds));
        Assert.Equal((1L, 0L, 20d), (stats.AudioPlayCount, stats.AudioCompleteCount, stats.AudioConsumedSeconds));
        Assert.Equal((0L, 0L, 0d), (stats.TextReadCount, stats.TextCompleteCount, stats.TextConsumedSeconds));
        Assert.Equal((6L, 6L, 9d), (stats.ImageViewCount, stats.ImageCompleteCount, stats.ImageConsumedSeconds));
        Assert.Equal((2L, 0L, 30d), (stats.SegmentViewCount, stats.SegmentCompleteCount, stats.SegmentConsumedSeconds));
        Assert.Equal(150.5 + 20 + 30, stats.TotalPlayDuration);
        Assert.Equal((7L, 7L, 2L), (stats.TotalLikes, stats.TotalDerivedLikes, stats.TotalFavorites));
    }

    [Fact]
    public async Task EngagementTotalsAreZeroWithoutAffinities()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = new CoveContext(database.CreateOptions());

        var stats = await GetStatsAsync(db, ct);

        Assert.Equal((0L, 0d, 0L, 0L, 0L), (stats.VideoPlayCount, stats.TotalPlayDuration, stats.TotalLikes, stats.TotalDerivedLikes, stats.TotalFavorites));
    }

    private static async Task<StatsDto> GetStatsAsync(CoveContext db, CancellationToken ct)
    {
        var controller = new SystemController(
            configService: null!,
            ffmpegCapabilities: null!,
            scraperService: null!,
            metadataServerService: null!,
            new CoveConfiguration(),
            db,
            new CurrentPrincipalAccessor(),
            auditService: null!,
            applicationLifetime: null!,
            runtimeLogLevelManager: null!,
            NullLogger<SystemController>.Instance);

        var result = await controller.GetStats(includeFileTotals: false, ct);
        return Assert.IsType<StatsDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
    }
}
