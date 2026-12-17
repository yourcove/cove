using Cove.Api.Services;
using Cove.Core.DTOs;
using Cove.Core.Interfaces;

namespace Cove.Tests;

public sealed class LibraryRootAvailabilityTests
{
    private static LibraryRootAvailability Roots(Func<string, bool> probe, params string[] paths)
        => new(paths.Select(path => new LibraryRootAvailability.Root(path, MayBeOffline: false)), probe);

    [Theory]
    [InlineData("/media/drive/videos/a.mp4", "/media/drive/videos")]
    [InlineData("/media/drive/videos", "/media/drive/videos")]
    [InlineData("/media/drive/other/a.mp4", "/media/drive")]
    [InlineData("/media/drive2/a.mp4", null)]
    [InlineData("/elsewhere/a.mp4", null)]
    [InlineData(@"\media\drive\videos\b.mp4", "/media/drive/videos")]
    public void RootForPicksTheMostSpecificRootByWholePathComponents(string path, string? expected)
    {
        // Configured with a trailing separator and out of order on purpose.
        var roots = Roots(_ => true, "/media/drive/", "/media/drive/videos");
        Assert.Equal(expected, roots.RootFor(path)?.Path);
    }

    [Fact]
    public void ARootTypedWithDotSegmentsMatchesTheCanonicalPathsTheScannerStores()
    {
        var roots = Roots(_ => false, "/media/./drive/../drive//");
        Assert.Equal("/media/drive", roots.RootFor("/media/drive/a.mp4")?.Path);
        Assert.NotNull(roots.UnreachableRootFor("/media/drive/a.mp4"));
    }

    [Fact]
    public void ABareFilesystemRootContainsEverything()
        => Assert.Equal("/", Roots(_ => true, "/").RootFor("/data/a.mp4")?.Path);

    [Fact]
    public void ANestedRootIsJudgedOnItsOwnAndEachRootIsProbedOnce()
    {
        var probes = new List<string>();
        var roots = Roots(path => { probes.Add(path); return path == "/media/drive/videos"; }, "/media/drive", "/media/drive/videos");
        Assert.Null(roots.UnreachableRootFor("/media/drive/videos/a.mp4"));
        Assert.Equal("/media/drive", roots.UnreachableRootFor("/media/drive/b.mp4")?.Path);
        Assert.Equal("/media/drive", roots.UnreachableRootFor("/media/drive/c.mp4")?.Path);
        Assert.Equal(["/media/drive"], roots.UnreachableRoots().Select(root => root.Path));
        Assert.Equal(2, probes.Count);
    }

    [Fact]
    public void AProbeThatThrowsCountsAsUnreachable()
        => Assert.NotNull(Roots(_ => throw new UnauthorizedAccessException(), "/locked").UnreachableRootFor("/locked/a.mp4"));

    [Fact]
    public void TheDefaultProbeTreatsMissingAndEmptyFoldersAsUnreachable()
    {
        var root = Path.Combine(Path.GetTempPath(), $"cove-roots-{Guid.NewGuid():N}");
        var missing = Path.Combine(root, "missing");
        var empty = Path.Combine(root, "empty");
        var populated = Path.Combine(root, "populated");
        Directory.CreateDirectory(empty);
        Directory.CreateDirectory(populated);
        File.WriteAllBytes(Path.Combine(populated, "a.mp4"), [1]);
        try
        {
            var roots = new LibraryRootAvailability(new[] { missing, empty, populated }.Select(path => new LibraryRootAvailability.Root(path, false)));
            Assert.NotNull(roots.UnreachableRootFor(Path.Combine(missing, "a.mp4")));
            Assert.NotNull(roots.UnreachableRootFor(Path.Combine(empty, "a.mp4")));
            Assert.Null(roots.UnreachableRootFor(Path.Combine(populated, "a.mp4")));
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    [Fact]
    public void SubjectKeysAreFixedLengthAndIgnoreTrailingSeparators()
    {
        Assert.Equal(LibraryRootAvailability.SubjectKey("/media/drive"), LibraryRootAvailability.SubjectKey("/media/drive/"));
        Assert.Equal(LibraryRootAvailability.SubjectKey("/media/drive"), LibraryRootAvailability.SubjectKey(@"\media\drive"));
        Assert.NotEqual(LibraryRootAvailability.SubjectKey("/media/drive"), LibraryRootAvailability.SubjectKey("/media/drive2"));
        Assert.Equal(64, LibraryRootAvailability.SubjectKey("/media/drive").Length);
    }
}

public sealed class FileHealthConfigNormalizationTests
{
    private static FileHealthConfigDto Dto(bool enabled) => new()
    {
        Checks = new() { ["missing-files"] = new FileHealthCheckConfigDto { Enabled = enabled, ShowOnVideos = true, EnabledAt = new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc) } },
    };

    [Fact]
    public void AnUpdateStampsOnlyTheDisabledToEnabledTransitionAndIgnoresTheCallersTime()
    {
        var now = new DateTime(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);
        var disabled = ConfigService.NormalizeFileHealthConfig(Dto(false), new FileHealthConfig(), now);
        Assert.Null(disabled.Checks["missing-files"].EnabledAt);

        var reenabled = ConfigService.NormalizeFileHealthConfig(Dto(true), disabled, now);
        Assert.Equal(now, reenabled.Checks["missing-files"].EnabledAt);

        var unchanged = ConfigService.NormalizeFileHealthConfig(Dto(true), reenabled, now.AddHours(1));
        Assert.Equal(now, unchanged.Checks["missing-files"].EnabledAt);
    }

    [Fact]
    public void ApplyingAStoredConfigKeepsItsTimesAndAnUpdateKeepsChecksItLeavesOut()
    {
        // Startup: the live config still has the defaults, so nothing turns on and the stored time stays.
        Assert.Equal(new DateTime(2000, 1, 1, 0, 0, 0, DateTimeKind.Utc),
            ConfigService.NormalizeFileHealthConfig(Dto(true), new FileHealthConfig(), replacesWholeSection: true).Checks["missing-files"].EnabledAt);

        var previous = new FileHealthConfig { Checks = new() { ["unreadable-media"] = new FileHealthCheckConfig { Enabled = false } } };
        var updated = ConfigService.NormalizeFileHealthConfig(Dto(true), previous);
        Assert.False(updated.Checks["unreadable-media"].Enabled);
    }

    [Fact]
    public void RestoringABackupThatTurnsAChecksBackOnMarksItsIssuesStale()
    {
        var now = new DateTime(2026, 11, 13, 12, 0, 0, DateTimeKind.Utc);
        var live = new FileHealthConfig
        {
            Checks = new()
            {
                ["missing-files"] = new FileHealthCheckConfig { Enabled = false },
                ["unreadable-media"] = new FileHealthCheckConfig { Enabled = false },
            },
        };
        // The backup has missing-files on with an old time and says nothing about unreadable-media (the default, on).
        var restored = ConfigService.NormalizeFileHealthConfig(Dto(true), live, now, replacesWholeSection: true);
        Assert.Equal(now, restored.Checks["missing-files"].EnabledAt);
        Assert.True(restored.Checks["unreadable-media"].Enabled);
        Assert.Equal(now, restored.Checks["unreadable-media"].EnabledAt);
    }
}
