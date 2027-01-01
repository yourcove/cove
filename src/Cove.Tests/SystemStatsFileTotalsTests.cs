using Cove.Api.Controllers;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Tests;

/// <summary>
/// The Stats page's file size and duration totals, which it reads apart from the counts in one pass over
/// the files table.
/// </summary>
[RequiresPostgres]
public sealed class SystemStatsFileTotalsTests
{
    private static readonly DateTime ModTime = new(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);

    [Fact]
    public async Task FileTotalsAreSummedPerFileTypeAndLeaveGalleryFilesOutOfTheTotal()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = new CoveContext(database.CreateOptions());
        var folder = new Folder { Path = "/library" };
        db.AddRange(
            new VideoFile { Basename = "a.mp4", ParentFolder = folder, Size = 1_000, Duration = 10.5, ModTime = ModTime },
            new VideoFile { Basename = "b.mp4", ParentFolder = folder, Size = 2_000, Duration = 20, ModTime = ModTime },
            new ImageFile { Basename = "c.jpg", ParentFolder = folder, Size = 300, ModTime = ModTime },
            new AudioFile { Basename = "d.flac", ParentFolder = folder, Size = 40, Duration = 4.25, ModTime = ModTime },
            new TextFile { Basename = "e.txt", ParentFolder = folder, Size = 5, ModTime = ModTime },
            new GalleryFile { Basename = "f.zip", ParentFolder = folder, Size = 600_000, ModTime = ModTime });
        await db.SaveChangesAsync(ct);

        var totals = await GetFileTotalsAsync(db, ct);

        Assert.Equal(
            new StatsFileTotalsDto(
                VideoFileSize: 3_000,
                ImageFileSize: 300,
                AudioFileSize: 40,
                TextFileSize: 5,
                TotalFileSize: 3_345,
                VideoDuration: 30.5,
                AudioDuration: 4.25),
            totals);

        // Callers of the stats endpoint from before the split still get the same totals there.
        var stats = await GetStatsAsync(db, ct);
        Assert.Equal(
            totals,
            new StatsFileTotalsDto(
                stats.VideoFileSize,
                stats.ImageFileSize,
                stats.AudioFileSize,
                stats.TextFileSize,
                stats.TotalFileSize,
                stats.VideoDuration,
                stats.AudioDuration));
    }

    [Fact]
    public async Task FileTotalsAreZeroWithoutFiles()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = new CoveContext(database.CreateOptions());

        Assert.Equal(new StatsFileTotalsDto(0, 0, 0, 0, 0, 0, 0), await GetFileTotalsAsync(db, ct));
    }

    [Fact]
    public async Task StatsWithoutFileTotalsLeaveThemAtZeroAndKeepTheCounts()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = new CoveContext(database.CreateOptions());
        db.AddRange(
            new Video { Title = "Counted" },
            new VideoFile { Basename = "a.mp4", ParentFolder = new Folder { Path = "/library" }, Size = 1_000, Duration = 10, ModTime = ModTime });
        await db.SaveChangesAsync(ct);

        var stats = await GetStatsAsync(db, ct, includeFileTotals: false);

        Assert.Equal(1, stats.VideoCount);
        Assert.Equal(0, stats.VideoFileSize);
        Assert.Equal(0, stats.TotalFileSize);
        Assert.Equal(0, stats.VideoDuration);
    }

    private static async Task<StatsDto> GetStatsAsync(CoveContext db, CancellationToken ct, bool includeFileTotals = true)
    {
        var result = await CreateController(db).GetStats(includeFileTotals, ct);
        return Assert.IsType<StatsDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
    }

    private static async Task<StatsFileTotalsDto> GetFileTotalsAsync(CoveContext db, CancellationToken ct)
    {
        var result = await CreateController(db).GetStatsFileTotals(ct);
        return Assert.IsType<StatsFileTotalsDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
    }

    private static SystemController CreateController(CoveContext db)
        => new(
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
}
