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

/// <summary>The Stats page's file size and duration totals, which it reads in one pass over the files table.</summary>
[RequiresPostgres]
public sealed class SystemStatsFileTotalsTests
{
    [Fact]
    public async Task FileTotalsAreSummedPerFileTypeAndLeaveGalleryFilesOutOfTheTotal()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = new CoveContext(database.CreateOptions());
        var folder = new Folder { Path = "/library" };
        var modTime = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        db.AddRange(
            new VideoFile { Basename = "a.mp4", ParentFolder = folder, Size = 1_000, Duration = 10.5, ModTime = modTime },
            new VideoFile { Basename = "b.mp4", ParentFolder = folder, Size = 2_000, Duration = 20, ModTime = modTime },
            new ImageFile { Basename = "c.jpg", ParentFolder = folder, Size = 300, ModTime = modTime },
            new AudioFile { Basename = "d.flac", ParentFolder = folder, Size = 40, Duration = 4.25, ModTime = modTime },
            new TextFile { Basename = "e.txt", ParentFolder = folder, Size = 5, ModTime = modTime },
            new GalleryFile { Basename = "f.zip", ParentFolder = folder, Size = 600_000, ModTime = modTime });
        await db.SaveChangesAsync(ct);

        var stats = await GetStatsAsync(db, ct);

        Assert.Equal(3_000, stats.VideoFileSize);
        Assert.Equal(300, stats.ImageFileSize);
        Assert.Equal(40, stats.AudioFileSize);
        Assert.Equal(5, stats.TextFileSize);
        Assert.Equal(3_345, stats.TotalFileSize);
        Assert.Equal(30.5, stats.VideoDuration);
        Assert.Equal(4.25, stats.AudioDuration);
    }

    [Fact]
    public async Task FileTotalsAreZeroWithoutFiles()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = new CoveContext(database.CreateOptions());

        var stats = await GetStatsAsync(db, ct);

        Assert.Equal(0, stats.TotalFileSize);
        Assert.Equal(0, stats.VideoDuration);
        Assert.Equal(0, stats.AudioDuration);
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

        var result = await controller.GetStats(ct);
        return Assert.IsType<StatsDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
    }
}
