using System.Runtime.CompilerServices;
using System.Text.Json;
using Cove.Api.Controllers;
using Cove.Api.Services;
using Cove.Api.Services.Health;
using Cove.Api.Services.Health.Checks;
using Cove.Api.Services.Health.Fixes;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace Cove.Tests;

[RequiresPostgres]
public sealed class FileHealthTests : IAsyncLifetime
{
    private string root = null!;
    private CovePostgresDatabase database = null!;
    private DbContextOptions<CoveContext> options = null!;
    private ServiceProvider provider = null!;
    private FakeThumbnails thumbnails = null!;
    private FakeValidator validator = null!;
    private DuplicateSearchJobTests.CapturingJobService jobs = null!;
    private FakeScanService scans = null!;
    private CoveConfiguration config = null!;
    private ConfigService configService = null!;
    private readonly Cove.Core.Events.EventBus eventBus = new();

    public async ValueTask InitializeAsync()
    {
        root = Path.Combine(Path.GetTempPath(), $"cove-health-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        database = await CovePostgresDatabase.CreateAsync();
        options = database.CreateOptions();
        thumbnails = new FakeThumbnails(Path.Combine(root, "generated"));
        validator = new FakeValidator();
        jobs = new DuplicateSearchJobTests.CapturingJobService();
        scans = new FakeScanService();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(options);
        services.AddScoped(_ => new CoveContext(options));
        services.AddScoped<ICurrentPrincipalAccessor>(_ => new CurrentPrincipalAccessor());
        services.AddSingleton<IJobService>(jobs);
        services.AddSingleton<IThumbnailService>(thumbnails);
        services.AddSingleton<IScanFileValidator>(validator);
        // A library folder that exists but is empty counts as unreachable, so it holds a placeholder.
        Directory.CreateDirectory(Path.Combine(root, "library"));
        File.WriteAllBytes(Path.Combine(root, "library", ".keep"), [1]);
        config = new CoveConfiguration { CovePaths = [new CovePath { Path = Path.Combine(root, "library") }] };
        configService = new ConfigService(config, Microsoft.Extensions.Logging.Abstractions.NullLogger<ConfigService>.Instance, Path.Combine(root, "cove-config.json"));
        services.AddSingleton(config);
        services.AddSingleton<IHealthCheck, MissingFilesHealthCheck>();
        services.AddSingleton<IHealthCheck, UnreadableMediaHealthCheck>();
        services.AddSingleton<IHealthCheck, MissingAssetsHealthCheck>();
        services.AddSingleton<IHealthFix, IgnoreFix>();
        services.AddSingleton<IHealthFix, RelinkFileFix>();
        services.AddSingleton<IHealthFix, RemoveRecordFix>();
        services.AddSingleton<IHealthFix, ConfirmFolderRemovedFix>();
        services.AddSingleton<IHealthFix, ReprobeFix>();
        services.AddSingleton<IHealthFix, RegenerateAssetsFix>();
        services.AddSingleton<IHealthFix, RescanLibraryFix>();
        services.AddSingleton<IScanService>(scans);
        services.AddSingleton(sp => new HealthCheckRegistry(sp.GetServices<IHealthCheck>(), sp.GetServices<IHealthFix>()));
        services.AddScoped<FileHealthRunService>();
        services.AddScoped<FileHealthExecutionService>();
        services.AddScoped<FileHealthFixService>();
        services.AddScoped<FileHealthIssueRecorder>();
        // Remove record deletes whole entities through the user deletion path, as Clean does.
        services.AddSingleton<Cove.Core.Events.IEventBus>(eventBus);
        services.AddScoped<CustomFieldService>();
        services.AddScoped<IBlobService>(sp => new DeletionSafetyTests.ReferenceAwareBlobService(sp.GetRequiredService<CoveContext>()));
        services.AddScoped(sp => new ImageDeletionService(sp.GetRequiredService<CoveContext>(), sp.GetRequiredService<CustomFieldService>(),
            sp.GetRequiredService<IThumbnailService>(), blobService: sp.GetRequiredService<IBlobService>()));
        services.AddScoped(sp => new BulkEntityDeletionService(sp.GetRequiredService<CoveContext>(), sp.GetRequiredService<CustomFieldService>(),
            sp.GetRequiredService<ImageDeletionService>(), sp.GetRequiredService<IThumbnailService>(), sp.GetRequiredService<IBlobService>(),
            sp.GetRequiredService<Cove.Core.Events.IEventBus>()));
        provider = services.BuildServiceProvider();
    }

    public async ValueTask DisposeAsync()
    {
        await provider.DisposeAsync();
        await database.DisposeAsync();
        Directory.Delete(root, recursive: true);
    }

    private CoveContext NewDb() => new(options);

    private async Task<(Video Video, VideoFile File)> AddVideoAsync(CoveContext db, string name, bool createFile = true, string? folderPath = null)
    {
        var folderDir = folderPath ?? Path.Combine(root, "library");
        Directory.CreateDirectory(folderDir);
        var storedFolder = folderDir.Replace('\\', '/');
        var folder = await db.Folders.FirstOrDefaultAsync(item => item.Path == storedFolder) ?? new Folder { Path = storedFolder };
        var path = Path.Combine(folderDir, name);
        if (createFile) await File.WriteAllBytesAsync(path, new byte[1024]);
        var file = new VideoFile
        {
            Basename = name,
            ParentFolder = folder,
            Size = 1024,
            ModTime = createFile ? ScanPath.NormalizeFileModTime(File.GetLastWriteTimeUtc(path)) : DateTime.UtcNow,
        };
        var video = new Video { Title = name, Files = [file] };
        db.Videos.Add(video);
        await db.SaveChangesAsync();
        return (video, file);
    }

    private async Task<ImageFile> AddImageAsync(CoveContext db, string name)
    {
        var folderDir = Path.Combine(root, "library");
        Directory.CreateDirectory(folderDir);
        var storedFolder = folderDir.Replace('\\', '/');
        var folder = await db.Folders.FirstOrDefaultAsync(item => item.Path == storedFolder) ?? new Folder { Path = storedFolder };
        var path = Path.Combine(folderDir, name);
        await File.WriteAllBytesAsync(path, new byte[1024]);
        var file = new ImageFile { Basename = name, ParentFolder = folder, Size = 1024, ModTime = ScanPath.NormalizeFileModTime(File.GetLastWriteTimeUtc(path)) };
        db.Images.Add(new Image { Title = name, Files = [file] });
        await db.SaveChangesAsync();
        return file;
    }

    private static async Task<(Guid RunId, IJobProgress Progress)> StartAndRunAsync(ServiceProvider provider, DuplicateSearchJobTests.CapturingJobService jobs, FileHealthRunRequest? request = null)
    {
        Guid runId;
        using (var scope = provider.CreateScope())
        {
            var started = await scope.ServiceProvider.GetRequiredService<FileHealthRunService>().StartAsync(null, null, request ?? new FileHealthRunRequest(), CancellationToken.None);
            runId = started.RunId;
        }
        await jobs.Work!(new SilentProgress(), CancellationToken.None);
        await using (var db = new CoveContext(provider.GetRequiredService<DbContextOptions<CoveContext>>()))
        {
            var run = await db.FileHealthRuns.AsNoTracking().Include(item => item.Checks).SingleAsync(item => item.Id == runId);
            Assert.All(run.Checks, check => Assert.True(check.Status == FileHealthRunStatus.Completed, $"{check.CheckId}: {check.Status} {check.Error}"));
        }
        return (runId, new SilentProgress());
    }

    [Fact]
    public async Task StartPersistsRunAndEnqueuesNonExclusiveJobWithResultUrl()
    {
        using var scope = provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<FileHealthRunService>();
        var started = await service.StartAsync(null, null, new FileHealthRunRequest([HealthCheckIds.MissingFiles]), CancellationToken.None);

        Assert.Equal("file-health", jobs.Type);
        Assert.Equal($"/file-health?run={started.RunId:D}", jobs.ResultUrl);
        await using var db = NewDb();
        var run = await db.FileHealthRuns.Include(item => item.Checks).SingleAsync();
        Assert.Equal(FileHealthRunStatus.Pending, run.Status);
        Assert.Equal("duplicate-job", run.JobId);
        Assert.Equal([HealthCheckIds.MissingFiles], run.CheckIds);
        Assert.Single(run.Checks);
    }

    [Fact]
    public async Task StartRejectsUnknownChecksAndConcurrentRuns()
    {
        using var scope = provider.CreateScope();
        var service = scope.ServiceProvider.GetRequiredService<FileHealthRunService>();
        await Assert.ThrowsAsync<ArgumentException>(() => service.StartAsync(null, null, new FileHealthRunRequest(["nope"]), CancellationToken.None));

        var jobsWithRunning = new DuplicateSearchJobTests.CapturingJobService
        {
            ReturnedJob = new Cove.Core.Interfaces.JobInfo("duplicate-job", "file-health", "x", JobStatus.Running, 0, null, DateTime.UtcNow, null, null),
        };
        var running = new FileHealthRunService(scope.ServiceProvider.GetRequiredService<CoveContext>(), jobsWithRunning,
            scope.ServiceProvider.GetRequiredService<IServiceScopeFactory>(), scope.ServiceProvider.GetRequiredService<HealthCheckRegistry>());
        await running.StartAsync(null, null, new FileHealthRunRequest(), CancellationToken.None);
        await Assert.ThrowsAsync<FileHealthRunActiveException>(() => running.StartAsync(null, null, new FileHealthRunRequest(), CancellationToken.None));
    }

    [Fact]
    public async Task MissingFilesCheckReportsMissingFilesOrphansAndDanglingRowsAndSkipsClips()
    {
        int presentId, missingFileId, orphanId, clipId, danglingId;
        await using (var db = NewDb())
        {
            var (present, _) = await AddVideoAsync(db, "present.mp4");
            var (missingSeed, missingFileSeed) = await AddVideoAsync(db, "missing.mp4", createFile: false);
            var (orphanSeed, _) = await AddVideoAsync(db, "orphan.mp4", createFile: false);
            // Give the missing-file video a second, present file so it is not an orphan.
            var folder = await db.Folders.FirstAsync();
            await File.WriteAllBytesAsync(Path.Combine(root, "library", "second.mp4"), new byte[10]);
            missingSeed.Files.Add(new VideoFile { Basename = "second.mp4", ParentFolder = folder, Size = 10, ModTime = DateTime.UtcNow });
            var clip = new Video { Title = "clip", ParentVideoId = present.Id };
            db.Videos.Add(clip);
            var danglingSeed = new VideoFile { Basename = "dangling.mp4", ParentFolder = folder, Size = 1, ModTime = DateTime.UtcNow };
            db.VideoFiles.Add(danglingSeed);
            await db.SaveChangesAsync();
            (presentId, missingFileId, orphanId, clipId, danglingId) = (present.Id, missingFileSeed.Id, orphanSeed.Id, clip.Id, danglingSeed.Id);
        }

        var (runId, _) = await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));

        await using var verify = NewDb();
        var issues = await verify.FileHealthIssues.ToListAsync();
        var missingFile = Assert.Single(issues, issue => issue.Code == MissingFilesHealthCheck.MissingFileCode);
        Assert.Equal(missingFileId, missingFile.FileId);
        Assert.Contains(HealthFixIds.RelinkManually, missingFile.ApplicableFixes);
        Assert.Contains(HealthFixIds.RemoveRecord, missingFile.ApplicableFixes);
        var orphan = Assert.Single(issues, issue => issue.Code == MissingFilesHealthCheck.OrphanCode);
        Assert.Equal(orphanId, orphan.EntityId);
        Assert.Equal(0, orphan.FileId);
        var dangling = Assert.Single(issues, issue => issue.Code == MissingFilesHealthCheck.DanglingFileCode);
        Assert.Equal(danglingId, dangling.FileId);
        Assert.Equal([HealthFixIds.Reprobe, HealthFixIds.RemoveRecord, HealthFixIds.Ignore], dangling.ApplicableFixes);
        Assert.DoesNotContain(issues, issue => issue.EntityKind == "video" && (issue.EntityId == presentId || issue.EntityId == clipId));
        Assert.All(issues, issue => Assert.Equal(runId, issue.LastSeenRunId));
        var run = await verify.FileHealthRuns.Include(item => item.Checks).SingleAsync();
        Assert.Equal(FileHealthRunStatus.Completed, run.Status);
        Assert.Equal(3, run.Checks.Single().NewCount);
    }

    [Fact]
    public async Task LeftoverArchiveEntriesAreReportedOncePerArchiveOnItsGalleryAndRemovedTogether()
    {
        var archivePath = Path.Combine(root, "library", "set.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
        await File.WriteAllBytesAsync(archivePath, new byte[8]);
        var keptPath = Path.Combine(root, "library", "kept.jpg");
        await File.WriteAllBytesAsync(keptPath, new byte[3]);
        int galleryId, archiveId, mixedImageId;
        int[] oldImageIds;
        await using (var db = NewDb())
        {
            var libraryFolder = new Folder { Path = Path.Combine(root, "library").Replace('\\', '/') };
            var archiveAsFolder = new Folder { Path = archivePath.Replace('\\', '/') };
            // Folders are saved first so each has its id before file paths are derived from them.
            db.Folders.AddRange(libraryFolder, archiveAsFolder);
            await db.SaveChangesAsync();
            // The older import: the archive is a plain folder and the entries carry no archive link.
            var old = Enumerable.Range(1, 3).Select(index => new Image
            {
                Title = $"old {index}",
                Files = [new ImageFile { Basename = $"{index}.jpg", ParentFolder = archiveAsFolder, Size = 3, ModTime = DateTime.UtcNow }],
            }).ToList();
            // An image that also has a real file keeps its record; only the leftover file row goes.
            var mixed = new Image
            {
                Title = "mixed",
                Files =
                [
                    new ImageFile { Basename = "kept.jpg", ParentFolder = libraryFolder, Size = 3, ModTime = DateTime.UtcNow },
                    new ImageFile { Basename = "4.jpg", ParentFolder = archiveAsFolder, Size = 3, ModTime = DateTime.UtcNow },
                ],
            };
            db.Images.AddRange(old);
            db.Images.Add(mixed);
            var gallery = new Gallery { Title = "set", Files = [new GalleryFile { Basename = "set.zip", ParentFolder = libraryFolder, Size = 8, ModTime = DateTime.UtcNow }] };
            db.Galleries.Add(gallery);
            await db.SaveChangesAsync();
            oldImageIds = old.Select(image => image.Id).ToArray();
            mixedImageId = mixed.Id;
            galleryId = gallery.Id;
            archiveId = gallery.Files.Single().Id;
        }

        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        await using (var verify = NewDb())
        {
            var issue = Assert.Single(await verify.FileHealthIssues.ToListAsync());
            Assert.Equal(MissingFilesHealthCheck.LeftoverArchiveEntriesCode, issue.Code);
            Assert.Equal((HealthEntityKinds.Gallery, galleryId, archiveId), (issue.EntityKind, issue.EntityId, issue.FileId));
            Assert.Equal(archivePath.Replace('\\', '/'), issue.Path!.Replace('\\', '/'));
            Assert.Contains("\"entries\":4", issue.DataJson);
            Assert.Contains("\"linkedTwins\":0", issue.DataJson);
            Assert.Contains(HealthFixIds.RescanLibrary, issue.ApplicableFixes);
        }

        // The current scanner imports every entry as a linked record.
        await using (var db = NewDb())
        {
            var virtualFolder = new Folder { Path = archivePath.Replace('\\', '/') + "#virtual" };
            db.Folders.Add(virtualFolder);
            await db.SaveChangesAsync();
            db.Images.AddRange(Enumerable.Range(1, 4).Select(index => new Image
            {
                Title = $"new {index}",
                Files = [new ImageFile { Basename = $"{index}.jpg", ParentFolder = virtualFolder, ZipFileId = archiveId, Size = 3, ModTime = DateTime.UtcNow }],
            }));
            await db.SaveChangesAsync();
        }
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        long issueId;
        await using (var verify = NewDb())
        {
            // The same issue is refreshed rather than a second one opened.
            var issue = Assert.Single(await verify.FileHealthIssues.ToListAsync());
            Assert.Equal(FileHealthIssueStatus.Open, issue.Status);
            Assert.Contains("\"linkedTwins\":4", issue.DataJson);
            Assert.DoesNotContain(HealthFixIds.RescanLibrary, issue.ApplicableFixes);
            Assert.Contains("leftover duplicates", issue.Detail);
            issueId = issue.Id;
        }

        // Removing the archive's leftovers deletes the old records and the mixed image's leftover file row only.
        using (var scope = provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<FileHealthFixService>().ApplyAsync(HealthFixIds.RemoveRecord, new FileHealthFixRequest([issueId]), null, CancellationToken.None);
        await jobs.Work!(new SilentProgress(), CancellationToken.None);
        await using (var verify = NewDb())
        {
            Assert.False(await verify.Images.AnyAsync(image => oldImageIds.Contains(image.Id)));
            var mixed = await verify.Images.Include(image => image.Files).SingleAsync(image => image.Id == mixedImageId);
            Assert.Equal("kept.jpg", Assert.Single(mixed.Files).Basename);
            Assert.Equal(4, await verify.Images.CountAsync(image => image.Title!.StartsWith("new")));
            Assert.True(await verify.Galleries.AnyAsync(gallery => gallery.Id == galleryId));
            Assert.Equal(FileHealthIssueStatus.Resolved, (await verify.FileHealthIssues.SingleAsync()).Status);
        }
    }

    [Fact]
    public async Task LeftoverArchiveTwinsMatchTheEntryPathInsideTheArchiveAndReprobeTracksTheArchive()
    {
        var archivePath = Path.Combine(root, "library", "nested.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
        await File.WriteAllBytesAsync(archivePath, new byte[8]);
        await using (var db = NewDb())
        {
            var libraryFolder = new Folder { Path = Path.Combine(root, "library").Replace('\\', '/') };
            var innerFolder = new Folder { Path = archivePath.Replace('\\', '/') + "/pages" };
            var virtualFolder = new Folder { Path = archivePath.Replace('\\', '/') + "#virtual" };
            db.Folders.AddRange(libraryFolder, innerFolder, virtualFolder);
            await db.SaveChangesAsync();
            var gallery = new Gallery { Title = "nested", Files = [new GalleryFile { Basename = "nested.zip", ParentFolder = libraryFolder, Size = 8, ModTime = DateTime.UtcNow }] };
            db.Galleries.Add(gallery);
            await db.SaveChangesAsync();
            var archiveId = gallery.Files.Single().Id;
            // Old rows live under a folder inside the archive.
            db.Images.AddRange(new[] { "1.jpg", "2.jpg" }.Select(name => new Image
            {
                Title = $"old {name}",
                Files = [new ImageFile { Basename = name, ParentFolder = innerFolder, Size = 3, ModTime = DateTime.UtcNow }],
            }));
            // The scanner stores the full entry path as the basename. Only pages/1.jpg has a true twin; the root-level
            // 2.jpg shares a file name with pages/2.jpg but is a different entry.
            db.Images.AddRange(new[] { "pages/1.jpg", "2.jpg" }.Select(name => new Image
            {
                Title = $"new {name}",
                Files = [new ImageFile { Basename = name, ParentFolder = virtualFolder, ZipFileId = archiveId, Size = 3, ModTime = DateTime.UtcNow }],
            }));
            await db.SaveChangesAsync();
        }

        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        long issueId;
        await using (var verify = NewDb())
        {
            var issue = Assert.Single(await verify.FileHealthIssues.ToListAsync());
            Assert.Equal(MissingFilesHealthCheck.LeftoverArchiveEntriesCode, issue.Code);
            Assert.Contains("\"entries\":2", issue.DataJson);
            Assert.Contains("\"linkedTwins\":1", issue.DataJson);
            Assert.Contains(HealthFixIds.RescanLibrary, issue.ApplicableFixes);
            issueId = issue.Id;
        }

        // The missing twin gets imported; checking again refreshes the issue instead of resolving it.
        await using (var db = NewDb())
        {
            var archiveId = (await db.GalleryFiles.SingleAsync()).Id;
            var virtualFolder = await db.Folders.SingleAsync(folder => folder.Path.EndsWith("#virtual"));
            db.Images.Add(new Image { Title = "new pages/2.jpg", Files = [new ImageFile { Basename = "pages/2.jpg", ParentFolder = virtualFolder, ZipFileId = archiveId, Size = 3, ModTime = DateTime.UtcNow }] });
            await db.SaveChangesAsync();
        }
        using (var scope = provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<FileHealthFixService>().ApplyAsync(HealthFixIds.Reprobe, new FileHealthFixRequest([issueId]), null, CancellationToken.None);
        await jobs.Work!(new SilentProgress(), CancellationToken.None);
        await using (var verify = NewDb())
        {
            var issue = await verify.FileHealthIssues.SingleAsync();
            Assert.Equal(FileHealthIssueStatus.Open, issue.Status);
            Assert.Contains("\"linkedTwins\":2", issue.DataJson);
            Assert.DoesNotContain(HealthFixIds.RescanLibrary, issue.ApplicableFixes);
        }

        // Once the archive itself is gone, its entries are ordinary missing files and the grouped issue resolves.
        File.Delete(archivePath);
        using (var scope = provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<FileHealthFixService>().ApplyAsync(HealthFixIds.Reprobe, new FileHealthFixRequest([issueId]), null, CancellationToken.None);
        await jobs.Work!(new SilentProgress(), CancellationToken.None);
        await using (var verify = NewDb())
            Assert.Equal(FileHealthIssueStatus.Resolved, (await verify.FileHealthIssues.SingleAsync()).Status);
    }

    [Fact]
    public async Task LeftoverArchiveEntriesWithoutAnArchiveRecordAreStillReportedPerEntry()
    {
        var archivePath = Path.Combine(root, "library", "loose.zip");
        Directory.CreateDirectory(Path.GetDirectoryName(archivePath)!);
        await File.WriteAllBytesAsync(archivePath, new byte[8]);
        int[] imageIds;
        await using (var db = NewDb())
        {
            var archiveAsFolder = new Folder { Path = archivePath.Replace('\\', '/') };
            db.Folders.Add(archiveAsFolder);
            await db.SaveChangesAsync();
            var images = Enumerable.Range(1, 2).Select(index => new Image
            {
                Title = $"old {index}",
                Files = [new ImageFile { Basename = $"{index}.jpg", ParentFolder = archiveAsFolder, Size = 3, ModTime = DateTime.UtcNow }],
            }).ToList();
            db.Images.AddRange(images);
            await db.SaveChangesAsync();
            imageIds = images.Select(image => image.Id).ToArray();
        }

        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        await using var verify = NewDb();
        var issues = await verify.FileHealthIssues.OrderBy(issue => issue.EntityId).ToListAsync();
        Assert.All(issues, issue => Assert.Equal((MissingFilesHealthCheck.UnlinkedArchiveEntryCode, HealthEntityKinds.Image, 0), (issue.Code, issue.EntityKind, issue.FileId)));
        Assert.Equal(imageIds, issues.Select(issue => issue.EntityId).ToArray());
    }

    [Fact]
    public async Task SecondRunRefreshesStillPresentClosesVanishedKeepsIgnoredAndReopensRecurrences()
    {
        string missingPath;
        await using (var db = NewDb())
        {
            var (_, missing) = await AddVideoAsync(db, "gone.mp4", createFile: false);
            await AddVideoAsync(db, "gone-too.mp4", createFile: false);
            missingPath = Path.Combine(root, "library", "gone.mp4");
        }
        var (firstRun, _) = await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        long ignoredId, restoredId;
        await using (var db = NewDb())
        {
            var issues = await db.FileHealthIssues.OrderBy(issue => issue.Id).ToListAsync();
            Assert.Equal(2, issues.Count);
            issues[0].Status = FileHealthIssueStatus.Ignored;
            ignoredId = issues[0].Id;
            restoredId = issues[1].Id;
            await db.SaveChangesAsync();
        }
        // The second file comes back; the ignored one stays missing.
        await File.WriteAllBytesAsync(Path.Combine(root, "library", "gone-too.mp4"), new byte[1024]);
        var (secondRun, _) = await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));

        await using (var verify = NewDb())
        {
            var ignored = await verify.FileHealthIssues.SingleAsync(issue => issue.Id == ignoredId);
            Assert.Equal(FileHealthIssueStatus.Ignored, ignored.Status);
            Assert.Equal(secondRun, ignored.LastSeenRunId);
            var restored = await verify.FileHealthIssues.SingleAsync(issue => issue.Id == restoredId);
            Assert.Equal(FileHealthIssueStatus.Resolved, restored.Status);
            Assert.Equal(FileHealthIssueStore.NotFoundReason, restored.ResolvedReason);
            Assert.Equal(firstRun, restored.LastSeenRunId);
            var check = (await verify.FileHealthRuns.Include(run => run.Checks).SingleAsync(run => run.Id == secondRun)).Checks.Single();
            Assert.Equal((0, 1, 1), (check.NewCount, check.StillPresentCount, check.ResolvedCount));
        }

        // It vanishes again: the resolved issue recurs as open instead of a duplicate row.
        File.Delete(Path.Combine(root, "library", "gone-too.mp4"));
        var (thirdRun, _) = await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        await using (var verify = NewDb())
        {
            Assert.Equal(2, await verify.FileHealthIssues.CountAsync());
            var recurred = await verify.FileHealthIssues.SingleAsync(issue => issue.Id == restoredId);
            Assert.Equal(FileHealthIssueStatus.Open, recurred.Status);
            Assert.Equal(thirdRun, recurred.FirstSeenRunId);
            Assert.Null(recurred.ResolvedReason);
        }
        _ = missingPath;
    }

    [Fact]
    public async Task AssetRunsRecheckGenerationFailuresOnlyAndCloseRetiredMissingAssetIssues()
    {
        int failedId, retiredId, untouchedId;
        await using (var db = NewDb())
        {
            failedId = (await AddVideoAsync(db, "failed.mp4")).Video.Id;
            retiredId = (await AddVideoAsync(db, "retired.mp4")).Video.Id;
            // No assets and no recorded failure: the check no longer guesses what a video should have.
            untouchedId = (await AddVideoAsync(db, "untouched.mp4")).Video.Id;
            // An issue from the retired missing-asset scan.
            db.FileHealthIssues.Add(new FileHealthIssue { CheckId = HealthCheckIds.MissingAssets, EntityKind = "video", EntityId = retiredId, Code = MissingAssetsHealthCheck.MissingAssetsCode, Path = "/library/retired.mp4", ApplicableFixes = MissingAssetsHealthCheck.Fixes });
            await db.SaveChangesAsync();
        }
        using (var scope = provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<FileHealthIssueRecorder>().RecordAssetFailureAsync(failedId, null, ["cover", "preview"], "boom", CancellationToken.None);
        thumbnails.Create(failedId, "cover");

        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingAssets]));
        await using (var verify = NewDb())
        {
            var issues = await verify.FileHealthIssues.ToListAsync();
            Assert.DoesNotContain(issues, issue => issue.EntityId == untouchedId);
            Assert.Equal(FileHealthIssueStatus.Resolved, Assert.Single(issues, issue => issue.EntityId == retiredId).Status);
            var failed = Assert.Single(issues, issue => issue.EntityId == failedId);
            Assert.Equal(FileHealthIssueStatus.Open, failed.Status);
            Assert.Equal(["preview"], MissingAssetsHealthCheck.DeserializeKinds(failed.DataJson));
            Assert.Contains("boom", failed.Detail);
        }

        thumbnails.Create(failedId, "preview");
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingAssets]));
        await using (var verify = NewDb())
            Assert.Equal(FileHealthIssueStatus.Resolved, (await verify.FileHealthIssues.SingleAsync(issue => issue.EntityId == failedId)).Status);
    }

    [Fact]
    public async Task AFailedProbeNeverOpensAnIssueForALibraryFileAndKeepsAnOpenOneAsRecorded()
    {
        int truncatedFileId;
        await using (var db = NewDb())
        {
            var (_, truncatedFile) = await AddVideoAsync(db, "truncated.mp4");
            await AddVideoAsync(db, "unprobed.mp4");
            truncatedFileId = truncatedFile.Id;
        }
        var truncatedPath = Path.Combine(root, "library", "truncated.mp4");
        var unprobedPath = Path.Combine(root, "library", "unprobed.mp4");
        validator.Verdicts[truncatedPath] = ScanFileValidationResult.Invalid("the ISO media container is shorter than a declared box");
        var fullSweep = new FileHealthRunRequest([HealthCheckIds.UnreadableMedia],
            Options: new Dictionary<string, string> { [UnreadableMediaHealthCheck.ProbeModeOption] = UnreadableMediaHealthCheck.FullMode });
        await StartAndRunAsync(provider, jobs, fullSweep);

        // ffprobe stops working: the sweep and the scan's own verdicts must not mark the other file, and the truncated
        // file's issue keeps its code and stays open rather than turning into a "probe failed" issue.
        validator.Verdicts[truncatedPath] = ScanFileValidationResult.Failed("ffprobe was not found");
        validator.Verdicts[unprobedPath] = ScanFileValidationResult.Failed("ffprobe was not found");
        await StartAndRunAsync(provider, jobs, fullSweep);
        using (var scope = provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<FileHealthIssueRecorder>().RecordUnreadablePathsAsync(
                [(unprobedPath.Replace('\\', '/'), ScanMediaKind.Video, ScanFileValidationResult.Failed("ffprobe was not found"))], CancellationToken.None);

        await using var verify = NewDb();
        var issue = Assert.Single(await verify.FileHealthIssues.ToListAsync());
        Assert.Equal(truncatedFileId, issue.FileId);
        Assert.Equal(UnreadableMediaHealthCheck.ContainerTruncatedCode, issue.Code);
        Assert.Equal(FileHealthIssueStatus.Open, issue.Status);
    }

    private static FileHealthRunRequest FullProbe(bool reprobeUnchanged = false)
    {
        var options = new Dictionary<string, string> { [UnreadableMediaHealthCheck.ProbeModeOption] = UnreadableMediaHealthCheck.FullMode };
        if (reprobeUnchanged) options[UnreadableMediaHealthCheck.ReprobeUnchangedOption] = "true";
        return new FileHealthRunRequest([HealthCheckIds.UnreadableMedia], Options: options);
    }

    private List<string> TakeProbed()
    {
        var paths = new List<string>();
        while (validator.Probed.TryDequeue(out var path)) paths.Add(Path.GetFileName(path));
        paths.Sort(StringComparer.Ordinal);
        return paths;
    }

    [Fact]
    public async Task AFullProbeSkipsFilesThatReadFineAndHaveNotChangedSinceTheirLastProbe()
    {
        await using (var db = NewDb())
        {
            await AddVideoAsync(db, "bad.mp4");
            await AddVideoAsync(db, "changed.mp4");
            await AddVideoAsync(db, "good.mp4");
        }
        var badPath = Path.Combine(root, "library", "bad.mp4");
        validator.Verdicts[badPath] = ScanFileValidationResult.Invalid("the ISO media container is shorter than a declared box");

        await StartAndRunAsync(provider, jobs, FullProbe());
        Assert.Equal(["bad.mp4", "changed.mp4", "good.mp4"], TakeProbed());

        // Only the file that did not read is probed again, and its issue stays open rather than closing unseen.
        await File.WriteAllBytesAsync(Path.Combine(root, "library", "changed.mp4"), new byte[2048], TestContext.Current.CancellationToken);
        await StartAndRunAsync(provider, jobs, FullProbe());
        Assert.Equal(["bad.mp4", "changed.mp4"], TakeProbed());
        await using (var verify = NewDb())
            Assert.Equal(FileHealthIssueStatus.Open, (await verify.FileHealthIssues.SingleAsync(TestContext.Current.CancellationToken)).Status);

        await StartAndRunAsync(provider, jobs, FullProbe());
        Assert.Equal(["bad.mp4"], TakeProbed());

        // A file rewritten with the same size is told apart by its modified time.
        File.SetLastWriteTimeUtc(Path.Combine(root, "library", "good.mp4"), DateTime.UtcNow.AddMinutes(-5));
        await StartAndRunAsync(provider, jobs, FullProbe());
        Assert.Equal(["bad.mp4", "good.mp4"], TakeProbed());

        // Asking to re-probe unchanged files probes every file again.
        await StartAndRunAsync(provider, jobs, FullProbe(reprobeUnchanged: true));
        Assert.Equal(["bad.mp4", "changed.mp4", "good.mp4"], TakeProbed());
    }

    [Fact]
    public async Task AFullProbeCanBeLimitedToSomeMediaKindsWithoutClosingIssuesOfTheOthers()
    {
        await using (var db = NewDb())
        {
            await AddVideoAsync(db, "clip.mp4");
            await AddImageAsync(db, "broken.jpg");
            await AddImageAsync(db, "photo.jpg");
        }
        validator.Verdicts[Path.Combine(root, "library", "broken.jpg")] = ScanFileValidationResult.Invalid("ffprobe could not read the file");
        await StartAndRunAsync(provider, jobs, FullProbe());
        Assert.Equal(["broken.jpg", "clip.mp4", "photo.jpg"], TakeProbed());

        // A video added since is probed by a sweep of videos alone, and that sweep stores its count too.
        await using (var db = NewDb())
            await AddVideoAsync(db, "later.mp4");
        // Only videos are swept; the image that does not read is still re-probed as an open issue and stays open.
        var videosOnly = FullProbe();
        var options = new Dictionary<string, string>(videosOnly.Options!) { [UnreadableMediaHealthCheck.ProbeKindsOption] = "video", [UnreadableMediaHealthCheck.ReprobeUnchangedOption] = "true" };
        await StartAndRunAsync(provider, jobs, videosOnly with { Options = options });
        Assert.Equal(["broken.jpg", "clip.mp4", "later.mp4"], TakeProbed());
        await using (var verify = NewDb())
        {
            var state = await verify.FileHealthCheckStates.AsNoTracking().SingleAsync(item => item.CheckId == HealthCheckIds.UnreadableMedia, TestContext.Current.CancellationToken);
            var videos = FileHealthExecutionService.ParseCoverage(state.CoverageJson)!.Kinds!.Single(count => count.Kind == "video");
            Assert.Equal((2, 2), (videos.Checked, videos.Total));
        }
        await using (var verify = NewDb())
            Assert.Equal(FileHealthIssueStatus.Open, (await verify.FileHealthIssues.SingleAsync(TestContext.Current.CancellationToken)).Status);

        // A sweep of some kinds does not count as covering the library, and its coverage is split by kind.
        var check = provider.GetRequiredService<HealthCheckRegistry>().GetCheck(HealthCheckIds.UnreadableMedia)!;
        Assert.False(check.CoversLibrary(options));
        Assert.True(check.CoversLibrary(new Dictionary<string, string>(options) { [UnreadableMediaHealthCheck.ProbeKindsOption] = "image, audio,VIDEO" }));
        Assert.True(check.CoversLibrary(new Dictionary<string, string>(options) { [UnreadableMediaHealthCheck.ProbeKindsOption] = "nothing-known" }));
        await using (var db = NewDb())
        {
            var coverage = await check.CountCoverageAsync(db, CancellationToken.None);
            Assert.Equal(
                [new FileHealthCoverageCount("video", 2, 2), new FileHealthCoverageCount("audio", 0, 0), new FileHealthCoverageCount("image", 2, 2)],
                coverage!.Kinds!);
        }
    }

    [Fact]
    public async Task UnreadableMediaCoverageCountsFilesProbedSinceTheyLastChanged()
    {
        int changedFileId;
        await using (var db = NewDb())
        {
            await AddVideoAsync(db, "bad.mp4");
            changedFileId = (await AddVideoAsync(db, "changed.mp4")).File.Id;
            await AddVideoAsync(db, "good.mp4");
            await AddVideoAsync(db, "gone.mp4", createFile: false);
        }
        validator.Verdicts[Path.Combine(root, "library", "bad.mp4")] = ScanFileValidationResult.Invalid("the ISO media container is shorter than a declared box");
        var check = provider.GetRequiredService<HealthCheckRegistry>().GetCheck(HealthCheckIds.UnreadableMedia)!;
        async Task<(int Checked, int Total)> CoverageAsync()
        {
            await using var db = NewDb();
            var coverage = await check.CountCoverageAsync(db, CancellationToken.None);
            Assert.NotNull(coverage);
            return (coverage.Checked, coverage.Total);
        }

        Assert.Equal((0, 4), await CoverageAsync());
        // The default mode probes no file that has no issue.
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.UnreadableMedia]));
        Assert.Equal((0, 4), await CoverageAsync());

        // A file that does not read was probed too: its verdict is known.
        await StartAndRunAsync(provider, jobs, FullProbe());
        Assert.Equal((3, 4), await CoverageAsync());
        // A file that is gone has nothing to probe once Missing files has found it.
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        Assert.Equal((3, 3), await CoverageAsync());

        // A scan that sees a file change makes its verdict stale.
        await using (var db = NewDb())
            await db.VideoFiles.Where(file => file.Id == changedFileId).ExecuteUpdateAsync(update => update.SetProperty(file => file.Size, 2048), TestContext.Current.CancellationToken);
        Assert.Equal((2, 3), await CoverageAsync());

        // Verdicts go with their files.
        await using (var db = NewDb())
            await db.Set<BaseFileEntity>().Where(file => file.Id == changedFileId).ExecuteDeleteAsync(TestContext.Current.CancellationToken);
        await using (var verify = NewDb())
            Assert.Equal(2, await verify.FileHealthProbes.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AFullProbeStoresItsCoverageForTheSummaryEvenWhenItIsStopped()
    {
        await using (var db = NewDb())
        {
            await AddVideoAsync(db, "one.mp4");
            await AddVideoAsync(db, "two.mp4");
        }
        async Task<FileHealthCheckCoverage?> StoredAsync()
        {
            await using var db = NewDb();
            var state = await db.FileHealthCheckStates.AsNoTracking().SingleOrDefaultAsync(item => item.CheckId == HealthCheckIds.UnreadableMedia, TestContext.Current.CancellationToken);
            return FileHealthExecutionService.ParseCoverage(state?.CoverageJson);
        }

        // With nothing stored yet, any run counts, so a new or upgraded library shows its numbers before a full probe.
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.UnreadableMedia]));
        Assert.Equal((0, 2), ((await StoredAsync())!.Checked, (await StoredAsync())!.Total));

        await StartAndRunAsync(provider, jobs, FullProbe());
        var stored = await StoredAsync();
        Assert.NotNull(stored);
        Assert.Equal((2, 2), (stored.Checked, stored.Total));
        Assert.NotNull(stored.CountedAt);

        // The summary reads what the run stored rather than counting: a file added since is not in it until the next run.
        await using (var db = NewDb())
            await AddVideoAsync(db, "three.mp4");
        stored = await StoredAsync();
        Assert.Equal((2, 2), (stored!.Checked, stored.Total));
        // Re-checking known issues adds no verdicts worth counting, so it leaves the stored count alone.
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.UnreadableMedia]));
        stored = await StoredAsync();
        Assert.Equal((2, 2), (stored!.Checked, stored.Total));

        // A full probe that is stopped part way still counts what it got through.
        using (var scope = provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<FileHealthRunService>().StartAsync(null, null, FullProbe(reprobeUnchanged: true), CancellationToken.None);
        using var stop = new CancellationTokenSource();
        validator.OnProbe = _ => stop.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => jobs.Work!(new SilentProgress(), stop.Token));
        validator.OnProbe = null;
        Assert.Equal(3, (await StoredAsync())!.Total);
    }

    [Fact]
    public void StoredCoverageThatCannotBeReadCountsAsNeverCounted()
    {
        var older = FileHealthExecutionService.ParseCoverage("""{"checked":1,"total":2}""");
        Assert.Equal((1, 2), (older!.Checked, older.Total));
        Assert.Null(FileHealthExecutionService.ParseCoverage("not json"));
        Assert.Null(FileHealthExecutionService.ParseCoverage(null));
    }

    [Fact]
    public async Task AFullProbeProbesAsManyFilesAtOnceAsTheScanValidates()
    {
        await using (var db = NewDb())
            for (var index = 0; index < 8; index++)
                await AddVideoAsync(db, $"video-{index}.mp4");
        config.MaxParallelTasks = 4;
        validator.Delay = TimeSpan.FromMilliseconds(150);

        await StartAndRunAsync(provider, jobs, FullProbe());

        Assert.Equal(8, TakeProbed().Count);
        Assert.InRange(validator.MaxInFlight, 2, 4);
    }

    [Fact]
    public async Task AFullProbeMeasuresItsPaceByKindAndKeepsItWhenALaterProbeHasTooFewFiles()
    {
        await using (var db = NewDb())
            for (var index = 0; index < UnreadableMediaHealthCheck.MinimumPaceSample; index++)
                await AddVideoAsync(db, $"video-{index}.mp4");
        config.MaxParallelTasks = 4;
        validator.Delay = TimeSpan.FromMilliseconds(40);
        async Task<FileHealthCoverageCount> VideosAsync()
        {
            await using var db = NewDb();
            var state = await db.FileHealthCheckStates.AsNoTracking().SingleAsync(item => item.CheckId == HealthCheckIds.UnreadableMedia, TestContext.Current.CancellationToken);
            return FileHealthExecutionService.ParseCoverage(state.CoverageJson)!.Kinds!.Single(count => count.Kind == "video");
        }

        // Each probe takes 40 ms and four run at once, so each file adds about 10 ms to the probe.
        await StartAndRunAsync(provider, jobs, FullProbe());
        var measured = (await VideosAsync()).ProbePace;
        Assert.NotNull(measured);
        Assert.InRange(measured.SecondsPerFile, 0.008, 0.05);
        Assert.Equal(UnreadableMediaHealthCheck.MinimumPaceSample, measured.Files);

        // One new file is too few to measure, so the stored probe pace stays; the unchanged files skipped give a skip pace.
        await using (var db = NewDb())
            await AddVideoAsync(db, "new.mp4");
        await StartAndRunAsync(provider, jobs, FullProbe());
        Assert.Equal(["new.mp4"], TakeProbed().Where(name => name == "new.mp4"));
        var kept = await VideosAsync();
        Assert.Equal(measured, kept.ProbePace);
        Assert.NotNull(kept.SkipPace);
        Assert.Equal(UnreadableMediaHealthCheck.MinimumPaceSample, kept.SkipPace.Files);
        Assert.Equal((UnreadableMediaHealthCheck.MinimumPaceSample + 1, UnreadableMediaHealthCheck.MinimumPaceSample + 1), (kept.Checked, kept.Total));
    }

    [Fact]
    public void ReprobingOpenIssuesAndTheSweepShareTheProgressByFile()
    {
        // No open issues: the sweep starts at the beginning of the bar rather than part way along it.
        Assert.Equal(0, UnreadableMediaHealthCheck.ReprobeShare(true, 0, 30_000));
        Assert.Equal(0.1, UnreadableMediaHealthCheck.ReprobeShare(true, 10, 90), 6);
        // Re-checking known issues only: they take the whole bar.
        Assert.Equal(1, UnreadableMediaHealthCheck.ReprobeShare(false, 10, 0));
        // A sweep limited to folders has no total, so the open issues get a fixed share.
        Assert.Equal(0.4, UnreadableMediaHealthCheck.ReprobeShare(true, 10, 0));
    }

    [Fact]
    public void AFewNewFilesBarelyMoveAPaceMeasuredOverManyAndALargeSweepOutweighsIt()
    {
        var stored = new FileHealthPace(0.01, 10_000);
        var few = new FileHealthPace(0.001, 25).BlendInto(stored);
        Assert.InRange(few.SecondsPerFile, 0.0099, 0.01);
        Assert.Equal(FileHealthPace.MaximumWeight, few.Files);

        var many = new FileHealthPace(0.001, 1_000_000).BlendInto(stored);
        Assert.InRange(many.SecondsPerFile, 0.001, 0.0011);

        // Nothing stored yet: the new sample is the pace.
        Assert.Equal(new FileHealthPace(0.5, 30), new FileHealthPace(0.5, 30).BlendInto(null));
    }

    [Fact]
    public async Task UnreadableMediaCheckRecordsValidatorVerdictsAndReprobeClearsThem()
    {
        int badId;
        await using (var db = NewDb())
        {
            var (bad, badFile) = await AddVideoAsync(db, "bad.mp4");
            await AddVideoAsync(db, "good.mp4");
            badId = badFile.Id;
        }
        validator.Verdicts[Path.Combine(root, "library", "bad.mp4")] = ScanFileValidationResult.Invalid("the ISO media container is shorter than a declared box");
        // A retired or unknown mode falls back to re-probing open issues and never sweeps the library.
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.UnreadableMedia],
            Options: new Dictionary<string, string> { [UnreadableMediaHealthCheck.ProbeModeOption] = "changedFiles" }));
        await using (var verify = NewDb())
            Assert.Empty(await verify.FileHealthIssues.ToListAsync());

        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.UnreadableMedia],
            Options: new Dictionary<string, string> { [UnreadableMediaHealthCheck.ProbeModeOption] = UnreadableMediaHealthCheck.FullMode }));
        await using (var verify = NewDb())
        {
            var issue = Assert.Single(await verify.FileHealthIssues.ToListAsync());
            Assert.Equal(UnreadableMediaHealthCheck.ContainerTruncatedCode, issue.Code);
            Assert.Equal(badId, issue.FileId);
            // The file exists, so the fix that only removes records of missing files must not be offered.
            Assert.Equal([HealthFixIds.Reprobe, HealthFixIds.Ignore], issue.ApplicableFixes);
        }

        validator.Verdicts.Clear();
        // The default mode only re-probes open issues, which is enough to close the recovered one.
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.UnreadableMedia]));
        await using (var verify = NewDb())
        {
            var issue = Assert.Single(await verify.FileHealthIssues.ToListAsync());
            Assert.Equal(FileHealthIssueStatus.Resolved, issue.Status);
        }
    }

    [Fact]
    public async Task RemoveRecordFixRemovesAnOrphanThroughTheUserDeletionPath()
    {
        var deletedEventIds = new List<int>();
        using var subscription = eventBus.Subscribe<Cove.Core.Events.EntityEvent>(evt =>
        {
            if (evt.Type == Cove.Core.Events.EventType.VideoDeleted) deletedEventIds.Add(evt.EntityId);
        });
        int orphanId, clipId, liveId;
        await using (var db = NewDb())
        {
            var (orphan, _) = await AddVideoAsync(db, "gone.mp4", createFile: false);
            var (live, _) = await AddVideoAsync(db, "live.mp4");
            var clip = new Video { Title = "orphan clip", ParentVideo = orphan };
            var tag = new Tag { Name = "tag" };
            var definition = new CustomFieldDefinition { Key = "health_fixture", Label = "Health fixture", EntityTypes = [CustomFieldEntityTypes.Video] };
            db.AddRange(clip, tag, definition);
            await db.SaveChangesAsync();
            (orphanId, clipId, liveId) = (orphan.Id, clip.Id, live.Id);
            foreach (var hostId in new[] { orphanId, clipId, liveId })
            {
                db.AddRange(
                    new TagApplication { HostType = AffinityHostType.Video, HostId = hostId, TagId = tag.Id, SourceKey = "test" },
                    new Segment { HostType = SegmentHostType.Video, HostId = hostId, StartSec = 1, SourceKey = "test" },
                    new CustomFieldValue { DefinitionId = definition.Id, EntityType = CustomFieldEntityTypes.Video, EntityId = hostId, TextValue = "x" });
            }
            await db.SaveChangesAsync();
        }
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        long issueId;
        await using (var db = NewDb())
            issueId = (await db.FileHealthIssues.SingleAsync(issue => issue.EntityId == orphanId && issue.Code == MissingFilesHealthCheck.OrphanCode)).Id;

        using (var scope = provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<FileHealthFixService>().ApplyAsync(HealthFixIds.RemoveRecord, new FileHealthFixRequest([issueId]), null, CancellationToken.None);
        await jobs.Work!(new SilentProgress(), CancellationToken.None);

        // The orphan goes with its clip, and neither leaves tag applications, segments or custom field values behind.
        await using var verify = NewDb();
        Assert.Equal([liveId], await verify.Videos.Select(video => video.Id).ToListAsync());
        Assert.Equal([liveId], await verify.TagApplications.Select(item => item.HostId).ToListAsync());
        Assert.Equal([liveId], await verify.Segments.Select(item => item.HostId).ToListAsync());
        Assert.Equal([liveId], await verify.CustomFieldValues.Select(item => item.EntityId).ToListAsync());
        Assert.Equal(new[] { orphanId, clipId }.Order(), deletedEventIds.Order());
        Assert.Equal(FileHealthIssueStatus.Resolved, (await verify.FileHealthIssues.SingleAsync(issue => issue.Id == issueId)).Status);
    }

    [Fact]
    public async Task RemoveRecordFixRemovesADanglingRowWhoseFileExistsAndLeavesTheFile()
    {
        var filePath = Path.Combine(root, "library", "ownerless.mp4");
        int danglingId;
        await using (var db = NewDb())
        {
            Directory.CreateDirectory(Path.GetDirectoryName(filePath)!);
            await File.WriteAllBytesAsync(filePath, new byte[16]);
            var folder = await db.Folders.FirstOrDefaultAsync() ?? new Folder { Path = Path.Combine(root, "library").Replace('\\', '/') };
            var dangling = new VideoFile { Basename = "ownerless.mp4", ParentFolder = folder, Size = 16, ModTime = DateTime.UtcNow };
            db.VideoFiles.Add(dangling);
            await db.SaveChangesAsync();
            danglingId = dangling.Id;
        }
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        long issueId;
        await using (var db = NewDb())
            issueId = (await db.FileHealthIssues.SingleAsync(issue => issue.Code == MissingFilesHealthCheck.DanglingFileCode)).Id;

        using (var scope = provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<FileHealthFixService>().ApplyAsync(HealthFixIds.RemoveRecord, new FileHealthFixRequest([issueId]), null, CancellationToken.None);
        await jobs.Work!(new SilentProgress(), CancellationToken.None);

        // Like Clean, the fix removes the row although its file exists; the file stays for the next scan to import.
        await using var verify = NewDb();
        Assert.False(await verify.VideoFiles.AnyAsync(file => file.Id == danglingId));
        Assert.True(File.Exists(filePath));
        Assert.Equal(FileHealthIssueStatus.Resolved, (await verify.FileHealthIssues.SingleAsync(issue => issue.Id == issueId)).Status);
    }

    [Fact]
    public async Task RemoveRecordFixDeletesOnlyStillMissingRecordsAndResolvesSiblings()
    {
        int missingVideoId, missingFileId, orphanId, reappearedId;
        await using (var db = NewDb())
        {
            var (missing, missingFile) = await AddVideoAsync(db, "partly.mp4", createFile: false);
            var folder = await db.Folders.FirstAsync();
            await File.WriteAllBytesAsync(Path.Combine(root, "library", "partly-2.mp4"), new byte[10]);
            missing.Files.Add(new VideoFile { Basename = "partly-2.mp4", ParentFolder = folder, Size = 10, ModTime = DateTime.UtcNow });
            var (orphan, _) = await AddVideoAsync(db, "orphan.mp4", createFile: false);
            var (reappeared, _) = await AddVideoAsync(db, "back.mp4", createFile: false);
            await db.SaveChangesAsync();
            (missingVideoId, missingFileId, orphanId, reappearedId) = (missing.Id, missingFile.Id, orphan.Id, reappeared.Id);
        }
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        // Add an unrelated missing-assets issue for the orphan so sibling resolution is observable.
        long siblingId;
        await using (var db = NewDb())
        {
            var siblingSeed = new FileHealthIssue { CheckId = HealthCheckIds.MissingAssets, EntityKind = "video", EntityId = orphanId, Code = MissingAssetsHealthCheck.MissingAssetsCode, ApplicableFixes = [HealthFixIds.RegenerateAssets] };
            db.FileHealthIssues.Add(siblingSeed);
            await db.SaveChangesAsync();
            siblingId = siblingSeed.Id;
        }
        await File.WriteAllBytesAsync(Path.Combine(root, "library", "back.mp4"), new byte[1024]);

        FileHealthFixResult result;
        using (var scope = provider.CreateScope())
        {
            var fixes = scope.ServiceProvider.GetRequiredService<FileHealthFixService>();
            result = await fixes.ApplyAsync(HealthFixIds.RemoveRecord, new FileHealthFixRequest(All: true, Filter: new FileHealthIssueFilter(CheckId: HealthCheckIds.MissingFiles)), null, CancellationToken.None);
        }
        Assert.Equal(3, result.Queued);
        Assert.Equal("file-health-fix", jobs.Type);
        await jobs.Work!(new SilentProgress(), CancellationToken.None);

        await using var verify = NewDb();
        Assert.False(await verify.VideoFiles.AnyAsync(file => file.Id == missingFileId));
        Assert.True(await verify.Videos.AnyAsync(video => video.Id == missingVideoId), "a video with a remaining file keeps its record");
        Assert.False(await verify.Videos.AnyAsync(video => video.Id == orphanId));
        Assert.True(await verify.Videos.AnyAsync(video => video.Id == reappearedId), "a file that exists again is never removed");
        var issues = await verify.FileHealthIssues.ToListAsync();
        var back = Assert.Single(issues, issue => issue.EntityId == reappearedId);
        Assert.Equal(FileHealthIssueStatus.Open, back.Status);
        Assert.Equal(FileHealthFixStatus.Failed, back.LastFixStatus);
        Assert.Contains("exists again", back.LastFixError);
        Assert.All(issues.Where(issue => issue.EntityId != reappearedId), issue => Assert.Equal(FileHealthIssueStatus.Resolved, issue.Status));
        var sibling = issues.Single(issue => issue.Id == siblingId);
        Assert.Equal(FileHealthIssueStore.RecordRemovedReason, sibling.ResolvedReason);
        Assert.All(issues, issue => Assert.Null(issue.FixJobId));
    }

    [Fact]
    public async Task ApplySkipsInapplicableResolvedAndBusyIssuesAndIgnoreIsInline()
    {
        long applicable, resolved, busy, wrongFix;
        await using (var db = NewDb())
        {
            FileHealthIssue Make(string code, string[] fixes, FileHealthIssueStatus status = FileHealthIssueStatus.Open, FileHealthFixStatus? fixStatus = null)
                => new() { CheckId = HealthCheckIds.MissingFiles, EntityKind = "video", EntityId = Random.Shared.Next(1, 100000), Code = code, ApplicableFixes = fixes, Status = status, LastFixStatus = fixStatus };
            var a = Make("missing-file", [HealthFixIds.Ignore, HealthFixIds.RemoveRecord]);
            var r = Make("missing-file", [HealthFixIds.Ignore], FileHealthIssueStatus.Resolved);
            // A live claim token marks a worker that is still running; a stale one without a claim is released instead.
            var b = Make("missing-file", [HealthFixIds.Ignore], fixStatus: FileHealthFixStatus.Processing);
            b.FixJobId = "~live-claim";
            var w = Make("dangling-file", [HealthFixIds.RemoveRecord]);
            db.FileHealthIssues.AddRange(a, r, b, w);
            await db.SaveChangesAsync();
            (applicable, resolved, busy, wrongFix) = (a.Id, r.Id, b.Id, w.Id);
        }
        using var scope = provider.CreateScope();
        var fixes = scope.ServiceProvider.GetRequiredService<FileHealthFixService>();
        var result = await fixes.ApplyAsync(HealthFixIds.Ignore, new FileHealthFixRequest([applicable, resolved, busy, wrongFix, 999]), null, CancellationToken.None);

        Assert.Null(result.JobId);
        Assert.Equal(0, result.Queued);
        var reasons = result.Skipped.ToDictionary(item => item.IssueId, item => item.Reason);
        Assert.Contains("already resolved", reasons[resolved]);
        Assert.Contains("still running", reasons[busy]);
        Assert.Contains("does not apply", reasons[wrongFix]);
        Assert.Contains("no longer exists", reasons[999]);
        await using var verify = NewDb();
        Assert.Equal(FileHealthIssueStatus.Ignored, (await verify.FileHealthIssues.SingleAsync(issue => issue.Id == applicable)).Status);
        Assert.Equal(FileHealthIssueStatus.Open, (await verify.FileHealthIssues.SingleAsync(issue => issue.Id == busy)).Status);
    }

    [Fact]
    public async Task RelinkVerifiesSizeAndRepointsTheFileRow()
    {
        int fileId;
        long issueId;
        await using (var db = NewDb())
        {
            var (_, fileSeed) = await AddVideoAsync(db, "moved.mp4", createFile: false);
            fileId = fileSeed.Id;
            var issueSeed = new FileHealthIssue { CheckId = HealthCheckIds.MissingFiles, EntityKind = "video", EntityId = fileSeed.VideoId!.Value, FileId = fileId, Code = "missing-file", ApplicableFixes = [HealthFixIds.RelinkManually] };
            db.FileHealthIssues.Add(issueSeed);
            await db.SaveChangesAsync();
            issueId = issueSeed.Id;
        }
        var outside = Path.Combine(root, "outside");
        Directory.CreateDirectory(outside);
        var outsidePath = Path.Combine(outside, "moved.mp4");
        await File.WriteAllBytesAsync(outsidePath, new byte[1024]);
        var elsewhere = Path.Combine(root, "library", "elsewhere");
        Directory.CreateDirectory(elsewhere);
        var wrongSize = Path.Combine(elsewhere, "wrong.mp4");
        await File.WriteAllBytesAsync(wrongSize, new byte[3]);
        var rightSize = Path.Combine(elsewhere, "right.mp4");
        await File.WriteAllBytesAsync(rightSize, new byte[1024]);

        using var scope = provider.CreateScope();
        var fixes = scope.ServiceProvider.GetRequiredService<FileHealthFixService>();
        var rejected = await fixes.ApplyAsync(HealthFixIds.RelinkManually, new FileHealthFixRequest([issueId], Input: $$"""{"newPath":{{System.Text.Json.JsonSerializer.Serialize(wrongSize)}}}"""), null, CancellationToken.None);
        Assert.Equal(0, rejected.Applied);
        var outsideLibrary = await fixes.ApplyAsync(HealthFixIds.RelinkManually, new FileHealthFixRequest([issueId], Input: $$"""{"newPath":{{System.Text.Json.JsonSerializer.Serialize(outsidePath)}}}"""), null, CancellationToken.None);
        Assert.Equal(0, outsideLibrary.Applied);
        Assert.Contains("configured library folder", (await NewDb().FileHealthIssues.AsNoTracking().SingleAsync(item => item.Id == issueId)).LastFixError);
        // A path another record already uses, as when the moved file was scanned again as a new record, is refused rather than colliding.
        var taken = Path.Combine(elsewhere, "taken.mp4");
        await using (var db = NewDb())
            await AddVideoAsync(db, "taken.mp4", folderPath: elsewhere);
        var collision = await fixes.ApplyAsync(HealthFixIds.RelinkManually, new FileHealthFixRequest([issueId], Input: $$"""{"newPath":{{System.Text.Json.JsonSerializer.Serialize(taken)}}}"""), null, CancellationToken.None);
        Assert.Equal(0, collision.Applied);
        Assert.Contains("already uses the new path", (await NewDb().FileHealthIssues.AsNoTracking().SingleAsync(item => item.Id == issueId)).LastFixError);
        var accepted = await fixes.ApplyAsync(HealthFixIds.RelinkManually, new FileHealthFixRequest([issueId], Input: $$"""{"newPath":{{System.Text.Json.JsonSerializer.Serialize(rightSize)}}}"""), null, CancellationToken.None);
        Assert.Equal(1, accepted.Applied);

        await using var verify = NewDb();
        var file = await verify.VideoFiles.SingleAsync(item => item.Id == fileId);
        Assert.Equal(rightSize.Replace('\\', '/'), file.Path);
        var issue = await verify.FileHealthIssues.SingleAsync(item => item.Id == issueId);
        Assert.Equal(FileHealthIssueStatus.Resolved, issue.Status);
        Assert.Equal(FileHealthIssueStore.FixedReason(HealthFixIds.RelinkManually), issue.ResolvedReason);
        Assert.Contains("size only", issue.LastFixError);
    }

    private async Task<int> SeedRescannableIssuesAsync(int count)
    {
        await using var db = NewDb();
        // The file rows do not exist, so the re-probe after the scan finds nothing left and resolves each issue.
        db.FileHealthIssues.AddRange(Enumerable.Range(1, count).Select(index => new FileHealthIssue
        {
            CheckId = HealthCheckIds.MissingFiles,
            EntityKind = HealthEntityKinds.Video,
            EntityId = index,
            FileId = 1_000_000 + index,
            Code = MissingFilesHealthCheck.MissingFileCode,
            ApplicableFixes = [HealthFixIds.RescanLibrary],
        }));
        await db.SaveChangesAsync();
        return count;
    }

    private async Task<FileHealthFixResult> QueueRescanAsync()
    {
        using var scope = provider.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<FileHealthFixService>()
            .ApplyAsync(HealthFixIds.RescanLibrary, new FileHealthFixRequest(All: true), null, CancellationToken.None);
    }

    [Fact]
    public async Task RescanLibraryFixScansOnceForAJobSpanningSeveralBatches()
    {
        var count = await SeedRescannableIssuesAsync(FileHealthFixService.WorkerBatchSize * 2 + 10);

        var result = await QueueRescanAsync();
        Assert.Equal(count, result.Queued);
        await jobs.Work!(new SilentProgress(), CancellationToken.None);

        Assert.Equal(1, scans.Started);
        await using var verify = NewDb();
        var issues = await verify.FileHealthIssues.ToListAsync();
        Assert.Equal(count, issues.Count);
        Assert.All(issues, issue =>
        {
            Assert.Equal(FileHealthIssueStatus.Resolved, issue.Status);
            Assert.Equal(FileHealthFixStatus.Succeeded, issue.LastFixStatus);
            Assert.Null(issue.FixJobId);
        });
    }

    [Fact]
    public async Task RescanLibraryFixFailsEveryIssueWithTheReasonWhenTheScanCannotRun()
    {
        var count = await SeedRescannableIssuesAsync(3);
        scans.Failure = new InvalidOperationException("The scan could not start.");

        await QueueRescanAsync();
        await Assert.ThrowsAsync<InvalidOperationException>(() => jobs.Work!(new SilentProgress(), CancellationToken.None));

        await using var verify = NewDb();
        var issues = await verify.FileHealthIssues.ToListAsync();
        Assert.Equal(count, issues.Count);
        Assert.All(issues, issue =>
        {
            Assert.Equal(FileHealthIssueStatus.Open, issue.Status);
            Assert.Equal(FileHealthFixStatus.Failed, issue.LastFixStatus);
            Assert.Equal("The scan could not start.", issue.LastFixError);
            Assert.Null(issue.FixJobId);
        });
    }

    [Fact]
    public async Task RecoveryInterruptsRunsAndFailsInFlightFixes()
    {
        await using var db = NewDb();
        db.FileHealthRuns.Add(new FileHealthRun { Status = FileHealthRunStatus.Running, Checks = [new FileHealthRunCheck { CheckId = "x", Status = FileHealthRunStatus.Running }] });
        db.FileHealthRuns.Add(new FileHealthRun { Status = FileHealthRunStatus.Completed, ExpiresAt = DateTime.UtcNow.AddDays(-1) });
        db.FileHealthIssues.Add(new FileHealthIssue { CheckId = "x", EntityKind = "video", EntityId = 1, Code = "c", LastFixStatus = FileHealthFixStatus.Processing, FixJobId = "job" });
        // Resolved issues expire with the same retention as runs; recent ones and anything unresolved stay.
        var stale = DateTime.UtcNow - FileHealthRunService.RunRetention - TimeSpan.FromDays(1);
        db.FileHealthIssues.Add(new FileHealthIssue { CheckId = "x", EntityKind = "video", EntityId = 2, Code = "c", Status = FileHealthIssueStatus.Resolved, ResolvedAt = stale });
        db.FileHealthIssues.Add(new FileHealthIssue { CheckId = "x", EntityKind = "video", EntityId = 3, Code = "c", Status = FileHealthIssueStatus.Resolved, ResolvedAt = DateTime.UtcNow });
        db.FileHealthIssues.Add(new FileHealthIssue { CheckId = "x", EntityKind = "video", EntityId = 4, Code = "c", Status = FileHealthIssueStatus.Ignored, FirstSeenAt = stale, LastSeenAt = stale });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await FileHealthRecoveryService.RecoverAsync(db, DateTime.UtcNow, CancellationToken.None);

        var run = await db.FileHealthRuns.Include(item => item.Checks).SingleAsync();
        Assert.Equal(FileHealthRunStatus.Interrupted, run.Status);
        Assert.Equal(FileHealthRunStatus.Interrupted, run.Checks.Single().Status);
        Assert.Equal([1, 3, 4], await db.FileHealthIssues.OrderBy(item => item.EntityId).Select(item => item.EntityId).ToListAsync());
        var issue = await db.FileHealthIssues.SingleAsync(item => item.EntityId == 1);
        Assert.Equal(FileHealthFixStatus.Failed, issue.LastFixStatus);
        Assert.Null(issue.FixJobId);
        Assert.Equal(FileHealthRecoveryService.InterruptedFixError, issue.LastFixError);
    }

    [Fact]
    public async Task RecorderClosesAssetIssuesOnlyWhenEveryNamedAssetExists()
    {
        int videoId;
        await using (var db = NewDb())
        {
            var (video, _) = await AddVideoAsync(db, "assets.mp4");
            videoId = video.Id;
        }
        using var scope = provider.CreateScope();
        var recorder = scope.ServiceProvider.GetRequiredService<FileHealthIssueRecorder>();
        await recorder.RecordAssetFailureAsync(videoId, null, ["cover", "preview"], "boom", CancellationToken.None);
        thumbnails.Create(videoId, "cover");
        await recorder.RecordAssetsGeneratedAsync([videoId], CancellationToken.None);
        await using (var verify = NewDb())
            Assert.Equal(FileHealthIssueStatus.Open, (await verify.FileHealthIssues.SingleAsync()).Status);
        thumbnails.Create(videoId, "preview");
        await recorder.RecordAssetsGeneratedAsync([videoId], CancellationToken.None);
        await using (var verify = NewDb())
        {
            var issue = await verify.FileHealthIssues.SingleAsync();
            Assert.Equal(FileHealthIssueStatus.Resolved, issue.Status);
            Assert.Equal(FileHealthIssueStore.GeneratedReason, issue.ResolvedReason);
        }
    }

    [Fact]
    public async Task ControllerListsIssuesWithTitlesAndHidesPathsWithoutFileRead()
    {
        int videoId;
        string libraryFolder = config.CovePaths[0].Path;
        await using (var db = NewDb())
        {
            var (video, file) = await AddVideoAsync(db, "titled.mp4", createFile: false);
            videoId = video.Id;
            // Details and fix errors quote ffprobe, IO errors and fix outcomes, which name full paths.
            db.FileHealthIssues.Add(new FileHealthIssue
            {
                CheckId = HealthCheckIds.MissingFiles, EntityKind = "video", EntityId = video.Id, FileId = file.Id, Code = "missing-file", Path = file.Path,
                Detail = $"{file.Path}: Invalid data found when processing input",
                LastFixId = HealthFixIds.RemoveRecord, LastFixStatus = FileHealthFixStatus.Failed, LastFixAt = DateTime.UtcNow,
                LastFixError = $"The library folder {libraryFolder} is missing, empty or cannot be read; nothing was removed.",
                ApplicableFixes = [HealthFixIds.Ignore],
            });
            await db.SaveChangesAsync();
        }
        using var scope = provider.CreateScope();
        var accessor = new CurrentPrincipalAccessor();
        accessor.Set(new CovePrincipal { UserId = 1, Username = "viewer", Kind = PrincipalKind.User, Permissions = new HashSet<string> { Permissions.SystemRead }, Roles = new HashSet<string>() });
        var controller = new FileHealthController(
            scope.ServiceProvider.GetRequiredService<CoveContext>(),
            scope.ServiceProvider.GetRequiredService<HealthCheckRegistry>(),
            scope.ServiceProvider.GetRequiredService<FileHealthRunService>(),
            scope.ServiceProvider.GetRequiredService<FileHealthFixService>(),
            jobs,
            config,
            configService,
            accessor);
        var result = await controller.ListIssues(ct: CancellationToken.None);
        var page = Assert.IsType<FileHealthIssuePage>(Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(result.Result).Value);
        var view = Assert.Single(page.Items);
        Assert.Equal("titled.mp4", view.EntityTitle);
        Assert.Equal("titled.mp4", view.Path);
        Assert.Equal("titled.mp4: Invalid data found when processing input", view.Detail);
        Assert.Equal("The library folder [library folder] is missing, empty or cannot be read; nothing was removed.", view.LastFix!.Error);
        Assert.Equal(videoId, view.EntityId);
        Assert.Equal(1, page.Counts.Open);
        // Searching would probe for paths through the details, so it finds nothing without file access.
        var searched = await controller.ListIssues(q: libraryFolder, ct: CancellationToken.None);
        Assert.Empty(Assert.IsType<FileHealthIssuePage>(Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(searched.Result).Value).Items);
        // With file access the same text is shown and searchable as recorded.
        var reader = NewController(scope);
        var full = Assert.Single(Ok(await reader.ListIssues(q: libraryFolder, ct: CancellationToken.None)).Items);
        Assert.StartsWith(libraryFolder, full.Detail);
        var catalog = Assert.IsType<FileHealthCatalog>(Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(controller.GetCatalog().Result).Value);
        Assert.Equal(3, catalog.Checks.Count);
        Assert.Contains(catalog.Fixes, fix => fix.Id == HealthFixIds.RemoveRecord && fix.Destructive);
    }

    private FileHealthController NewController(IServiceScope scope, params string[] permissions)
    {
        var accessor = new CurrentPrincipalAccessor();
        accessor.Set(new CovePrincipal { UserId = 1, Username = "admin", Kind = PrincipalKind.User, Permissions = new HashSet<string>(permissions.Length == 0 ? [Permissions.SystemRead, Permissions.FilesRead] : permissions), Roles = new HashSet<string>() });
        return new FileHealthController(
            scope.ServiceProvider.GetRequiredService<CoveContext>(),
            scope.ServiceProvider.GetRequiredService<HealthCheckRegistry>(),
            scope.ServiceProvider.GetRequiredService<FileHealthRunService>(),
            scope.ServiceProvider.GetRequiredService<FileHealthFixService>(),
            jobs, config, configService, accessor);
    }

    private static T Ok<T>(Microsoft.AspNetCore.Mvc.ActionResult<T> result)
        => Assert.IsAssignableFrom<T>(Assert.IsType<Microsoft.AspNetCore.Mvc.OkObjectResult>(result.Result).Value);

    private Task SetCheckAsync(string checkId, bool enabled, bool showOnVideos = true)
        => configService.UpdateFileHealthConfigAsync(current => current with
        {
            Checks = new Dictionary<string, Cove.Core.DTOs.FileHealthCheckConfigDto>(current.Checks)
            {
                [checkId] = new() { Enabled = enabled, ShowOnVideos = showOnVideos },
            },
        });

    [Fact]
    public async Task DisabledChecksCannotRunAreLeftOutOfDefaultRunsAndRecordNothing()
    {
        await SetCheckAsync(HealthCheckIds.MissingAssets, enabled: false);
        using (var scope = provider.CreateScope())
        {
            var runs = scope.ServiceProvider.GetRequiredService<FileHealthRunService>();
            var refused = await Assert.ThrowsAsync<ArgumentException>(() => runs.StartAsync(null, null, new FileHealthRunRequest([HealthCheckIds.MissingAssets]), CancellationToken.None));
            Assert.Contains(HealthCheckIds.MissingAssets, refused.Message);
            Assert.Equal([HealthCheckIds.MissingFiles, HealthCheckIds.UnreadableMedia], runs.NormalizeCheckIds(null));
        }

        int videoId;
        await using (var db = NewDb())
            videoId = (await AddVideoAsync(db, "failing.mp4")).Video.Id;
        using (var scope = provider.CreateScope())
        {
            var recorder = scope.ServiceProvider.GetRequiredService<FileHealthIssueRecorder>();
            await recorder.RecordAssetFailureAsync(videoId, null, ["cover"], "boom", CancellationToken.None);
        }
        await using (var verify = NewDb())
            Assert.Empty(await verify.FileHealthIssues.ToListAsync());

        await SetCheckAsync(HealthCheckIds.MissingFiles, enabled: false);
        await SetCheckAsync(HealthCheckIds.UnreadableMedia, enabled: false);
        using (var scope = provider.CreateScope())
            Assert.Throws<ArgumentException>(() => scope.ServiceProvider.GetRequiredService<FileHealthRunService>().NormalizeCheckIds(null));
    }

    [Fact]
    public async Task DisabledAndHiddenChecksAreLeftOutOfListsTotalsAndVideoPagesAndReturnStale()
    {
        int videoId;
        await using (var db = NewDb())
        {
            var (video, file) = await AddVideoAsync(db, "hidden.mp4", createFile: false);
            videoId = video.Id;
            db.FileHealthIssues.AddRange(
                new FileHealthIssue { CheckId = HealthCheckIds.MissingFiles, EntityKind = "video", EntityId = video.Id, FileId = file.Id, Code = "missing-file", Path = file.Path, ApplicableFixes = [HealthFixIds.Ignore], LastSeenAt = DateTime.UtcNow.AddDays(-1) },
                new FileHealthIssue { CheckId = HealthCheckIds.MissingAssets, EntityKind = "video", EntityId = video.Id, Code = "missing-assets", Path = file.Path, ApplicableFixes = [HealthFixIds.Ignore], LastSeenAt = DateTime.UtcNow.AddDays(-1) });
            await db.SaveChangesAsync();
        }

        // Shown on the File Health page but not on videos.
        await SetCheckAsync(HealthCheckIds.MissingAssets, enabled: true, showOnVideos: false);
        using (var scope = provider.CreateScope())
        {
            var controller = NewController(scope);
            Assert.Equal(2, Ok(await controller.ListIssues(ct: CancellationToken.None)).TotalCount);
            var onVideo = Ok(await controller.GetEntityIssues("video", videoId, CancellationToken.None));
            Assert.Equal([HealthCheckIds.MissingFiles], onVideo.Select(issue => issue.CheckId));
            Assert.Equal([HealthCheckIds.MissingAssets], FileHealthSettings.HiddenOnVideosCheckIds(config, scope.ServiceProvider.GetRequiredService<HealthCheckRegistry>().CheckIds));
        }

        // Turned off: hidden from the list, totals and the video unless asked for.
        await SetCheckAsync(HealthCheckIds.MissingAssets, enabled: false);
        using (var scope = provider.CreateScope())
        {
            var controller = NewController(scope);
            var page = Ok(await controller.ListIssues(ct: CancellationToken.None));
            Assert.Equal([HealthCheckIds.MissingFiles], page.Items.Select(issue => issue.CheckId));
            Assert.Equal(1, page.Counts.Open);
            Assert.Equal(2, Ok(await controller.ListIssues(includeDisabled: true, ct: CancellationToken.None)).TotalCount);
            Assert.Single(Ok(await controller.ListIssues(checkId: HealthCheckIds.MissingAssets, ct: CancellationToken.None)).Items);
            var summary = Ok(await controller.GetSummary(CancellationToken.None));
            Assert.Equal(1, summary.Open);
            var assets = Assert.Single(summary.Checks, check => check.CheckId == HealthCheckIds.MissingAssets);
            Assert.False(assets.Enabled);
            Assert.Equal(1, assets.Open);
        }

        // Turned back on: the old issue returns, marked stale until the check runs again.
        await SetCheckAsync(HealthCheckIds.MissingAssets, enabled: true);
        Assert.NotNull(config.FileHealth.Checks[HealthCheckIds.MissingAssets].EnabledAt);
        using (var scope = provider.CreateScope())
        {
            var page = Ok(await NewController(scope).ListIssues(ct: CancellationToken.None));
            Assert.True(Assert.Single(page.Items, issue => issue.CheckId == HealthCheckIds.MissingAssets).Stale);
            Assert.False(Assert.Single(page.Items, issue => issue.CheckId == HealthCheckIds.MissingFiles).Stale);
        }
    }

    [Fact]
    public async Task SettingsEndpointRejectsUnknownChecksAndKeepsWhatAnUpdateLeavesOut()
    {
        using var scope = provider.CreateScope();
        var controller = NewController(scope);
        var initial = Ok(controller.GetSettings());
        Assert.All(initial.Checks, check => Assert.True(check.Enabled && check.ShowOnVideos));

        Assert.IsType<Microsoft.AspNetCore.Mvc.BadRequestObjectResult>((await controller.SaveSettings(new FileHealthSettingsUpdate([new("nope", true, true)]))).Result);

        Ok(await controller.SaveSettings(new FileHealthSettingsUpdate([new(HealthCheckIds.UnreadableMedia, Enabled: false)])));
        var saved = Ok(await controller.SaveSettings(new FileHealthSettingsUpdate([new(HealthCheckIds.MissingFiles, ShowOnVideos: false)])));
        var unreadable = Assert.Single(saved.Checks, check => check.CheckId == HealthCheckIds.UnreadableMedia);
        Assert.False(unreadable.Enabled);
        Assert.True(unreadable.ShowOnVideos);
        var missing = Assert.Single(saved.Checks, check => check.CheckId == HealthCheckIds.MissingFiles);
        Assert.True(missing.Enabled);
        Assert.False(missing.ShowOnVideos);
        // The settings outlive a restart, and a general config save cannot revert them.
        var reloaded = await configService.LoadSavedConfigAsync();
        Assert.False(reloaded!.FileHealth!.Checks[HealthCheckIds.UnreadableMedia].Enabled);
        await configService.SaveConfigAsync(configService.GetConfig() with { FileHealth = null });
        Assert.False(config.FileHealth.Checks[HealthCheckIds.UnreadableMedia].Enabled);
    }

    [Fact]
    public async Task AFailedVrStereoGenerationStaysOpenOnlyForVideosThatCanHaveIt()
    {
        int vrId, flatMonoId;
        await using (var db = NewDb())
        {
            var (vr, _) = await AddVideoAsync(db, "vr.mp4");
            var (flatMono, _) = await AddVideoAsync(db, "flat-mono.mp4");
            vr.IsVr = true;
            // Flagged VR but laid out as a flat single-eye video: there is no second eye to make stereo assets from.
            flatMono.IsVr = true;
            flatMono.VrProjection = Cove.Core.Enums.VrProjection.Flat;
            flatMono.VrStereoMode = Cove.Core.Enums.VrStereoMode.Mono;
            await db.SaveChangesAsync();
            (vrId, flatMonoId) = (vr.Id, flatMono.Id);
        }
        using (var scope = provider.CreateScope())
        {
            var recorder = scope.ServiceProvider.GetRequiredService<FileHealthIssueRecorder>();
            await recorder.RecordAssetFailureAsync(vrId, null, ["vrStereo"], null, CancellationToken.None);
            await recorder.RecordAssetFailureAsync(flatMonoId, null, ["vrStereo"], null, CancellationToken.None);
        }
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingAssets]));
        await using var verify = NewDb();
        var vrIssue = await verify.FileHealthIssues.SingleAsync(issue => issue.EntityId == vrId);
        Assert.Equal(FileHealthIssueStatus.Open, vrIssue.Status);
        Assert.Contains("VR stereo", vrIssue.Detail);
        Assert.Equal(FileHealthIssueStatus.Resolved, (await verify.FileHealthIssues.SingleAsync(issue => issue.EntityId == flatMonoId)).Status);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    public async Task AnUnreachableLibraryFolderIsReportedOnceAndKeepsTheIssuesUnderIt(bool emptyInsteadOfMissing, bool mayBeOffline)
    {
        var offline = Path.Combine(root, "external");
        config.CovePaths.Add(new CovePath { Path = offline, MayBeOffline = mayBeOffline });
        int keptVideoId, goneVideoId;
        long previousIssueId;
        await using (var db = NewDb())
        {
            var (kept, keptFile) = await AddVideoAsync(db, "on-drive.mp4", folderPath: offline);
            await AddVideoAsync(db, "also-on-drive.mp4", folderPath: offline);
            goneVideoId = (await AddVideoAsync(db, "gone.mp4", createFile: false)).Video.Id;
            keptVideoId = kept.Id;
            // Recorded while the drive was connected; the run must not close it just because it cannot look.
            var previous = new FileHealthIssue { CheckId = HealthCheckIds.MissingFiles, EntityKind = "video", EntityId = kept.Id, FileId = keptFile.Id, Code = "missing-file", Path = keptFile.Path, ApplicableFixes = [HealthFixIds.Reprobe, HealthFixIds.RemoveRecord] };
            db.FileHealthIssues.Add(previous);
            await db.SaveChangesAsync();
            previousIssueId = previous.Id;
        }
        Directory.Delete(offline, recursive: true);
        if (emptyInsteadOfMissing) Directory.CreateDirectory(offline);

        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        await using (var verify = NewDb())
        {
            var open = await verify.FileHealthIssues.Where(issue => issue.Status == FileHealthIssueStatus.Open).ToListAsync();
            Assert.Contains(open, issue => issue.EntityId == goneVideoId && issue.Code == MissingFilesHealthCheck.OrphanCode);
            Assert.Contains(open, issue => issue.Id == previousIssueId);
            Assert.DoesNotContain(open, issue => issue.EntityId == keptVideoId && issue.Id != previousIssueId);
            var rootIssues = open.Where(issue => issue.Code == MissingFilesHealthCheck.LibraryPathOfflineCode).ToList();
            if (mayBeOffline)
                Assert.Empty(rootIssues);
            else
            {
                var rootIssue = Assert.Single(rootIssues);
                Assert.Equal(HealthEntityKinds.LibraryPath, rootIssue.EntityKind);
                Assert.Equal(LibraryRootAvailability.SubjectKey(offline), rootIssue.SubjectKey);
                Assert.Equal(0, rootIssue.EntityId);
                Assert.Contains("2 records", rootIssue.Detail);
            }
        }

        // Checking it again says it could not be checked instead of confirming it.
        DateTime seenBefore;
        await using (var db = NewDb())
            seenBefore = (await db.FileHealthIssues.SingleAsync(issue => issue.Id == previousIssueId)).LastSeenAt;
        using (var scope = provider.CreateScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<FileHealthFixService>().ApplyAsync(HealthFixIds.Reprobe, new FileHealthFixRequest([previousIssueId]), null, CancellationToken.None);
            Assert.NotNull(result.JobId);
            await jobs.Work!(new SilentProgress(), CancellationToken.None);
        }
        await using (var verify = NewDb())
        {
            var reprobed = await verify.FileHealthIssues.SingleAsync(issue => issue.Id == previousIssueId);
            Assert.Equal(FileHealthIssueStatus.Open, reprobed.Status);
            Assert.StartsWith("Not checked", reprobed.LastFixError);
            Assert.Equal(seenBefore, reprobed.LastSeenAt);
        }

        // Removing a record on the unreachable folder is refused.
        using (var scope = provider.CreateScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<FileHealthFixService>().ApplyAsync(HealthFixIds.RemoveRecord, new FileHealthFixRequest([previousIssueId]), null, CancellationToken.None);
            Assert.NotNull(result.JobId);
            await jobs.Work!(new SilentProgress(), CancellationToken.None);
        }
        await using (var verify = NewDb())
        {
            Assert.True(await verify.VideoFiles.AnyAsync(file => file.VideoId == keptVideoId));
            var skipped = await verify.FileHealthIssues.SingleAsync(issue => issue.Id == previousIssueId);
            Assert.Equal(FileHealthIssueStatus.Open, skipped.Status);
            Assert.Contains("missing, empty or cannot be read", skipped.LastFixError);
        }

        // The drive comes back: its folder issue closes and the files are judged again.
        Directory.CreateDirectory(offline);
        await File.WriteAllBytesAsync(Path.Combine(offline, "on-drive.mp4"), new byte[1024]);
        await File.WriteAllBytesAsync(Path.Combine(offline, "also-on-drive.mp4"), new byte[1024]);
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        await using (var verify = NewDb())
        {
            var open = await verify.FileHealthIssues.Where(issue => issue.Status == FileHealthIssueStatus.Open).ToListAsync();
            Assert.DoesNotContain(open, issue => issue.Code == MissingFilesHealthCheck.LibraryPathOfflineCode);
            Assert.DoesNotContain(open, issue => issue.Id == previousIssueId);
        }
    }

    /// <summary>Two drives mounted inside the one library folder; the second is then unplugged.</summary>
    private async Task<(string Beta, int OnBetaId, int SharedId, int GalleryId, int GoneId)> UnplugDriveInsideLibraryAsync(bool emptyInsteadOfMissing)
    {
        var alpha = Path.Combine(root, "library", "alpha");
        var beta = Path.Combine(root, "library", "beta_1");
        await using var db = NewDb();
        await AddVideoAsync(db, "live.mp4", folderPath: alpha);
        var gone = (await AddVideoAsync(db, "gone.mp4", createFile: false, folderPath: alpha)).Video;
        var onBeta = (await AddVideoAsync(db, "on-beta.mp4", folderPath: Path.Combine(beta, "deep"))).Video;
        var shared = (await AddVideoAsync(db, "shared.mp4", folderPath: alpha)).Video;
        var betaFolder = new Folder { Path = beta.Replace('\\', '/') };
        db.VideoFiles.Add(new VideoFile { VideoId = shared.Id, Basename = "copy.mp4", ParentFolder = betaFolder, Size = 1024, ModTime = DateTime.UtcNow });
        var gallery = new Gallery { Title = "beta", Folder = betaFolder };
        db.Galleries.Add(gallery);
        await db.SaveChangesAsync();
        Directory.Delete(beta, recursive: true);
        if (emptyInsteadOfMissing) Directory.CreateDirectory(beta);
        return (beta, onBeta.Id, shared.Id, gallery.Id, gone.Id);
    }

    private async Task<FileHealthIssue> ApplyFixAsync(string fixId, long issueId)
    {
        using (var scope = provider.CreateScope())
        {
            var result = await scope.ServiceProvider.GetRequiredService<FileHealthFixService>().ApplyAsync(fixId, new FileHealthFixRequest([issueId]), null, CancellationToken.None);
            Assert.NotNull(result.JobId);
            await jobs.Work!(new SilentProgress(), CancellationToken.None);
        }
        await using var db = NewDb();
        return await db.FileHealthIssues.AsNoTracking().SingleAsync(issue => issue.Id == issueId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ADriveUnpluggedInsideALibraryFolderIsReportedOnceUntilItsFolderIsConfirmedAsRemoved(bool emptyInsteadOfMissing)
    {
        var (beta, onBetaId, sharedId, galleryId, goneId) = await UnplugDriveInsideLibraryAsync(emptyInsteadOfMissing);

        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        long offlineIssueId;
        await using (var verify = NewDb())
        {
            var open = await verify.FileHealthIssues.Where(issue => issue.Status == FileHealthIssueStatus.Open).ToListAsync();
            Assert.Equal(2, open.Count);
            Assert.Contains(open, issue => issue.EntityId == goneId && issue.Code == MissingFilesHealthCheck.OrphanCode);
            var offline = Assert.Single(open, issue => issue.Code == MissingFilesHealthCheck.LibraryPathOfflineCode);
            Assert.Equal(LibraryRootAvailability.SubjectKey(beta), offline.SubjectKey);
            Assert.Contains("3 records", offline.Detail);
            Assert.Equal([HealthFixIds.Reprobe, HealthFixIds.ConfirmFolderRemoved, HealthFixIds.Ignore], offline.ApplicableFixes);
            offlineIssueId = offline.Id;
        }

        var reprobed = await ApplyFixAsync(HealthFixIds.Reprobe, offlineIssueId);
        Assert.Equal(FileHealthIssueStatus.Open, reprobed.Status);
        Assert.StartsWith("Still present", reprobed.LastFixError);

        var confirmed = await ApplyFixAsync(HealthFixIds.ConfirmFolderRemoved, offlineIssueId);
        Assert.Equal(FileHealthIssueStatus.Resolved, confirmed.Status);
        await using (var verify = NewDb())
        {
            Assert.False(await verify.Videos.AnyAsync(video => video.Id == onBetaId));
            Assert.False(await verify.Galleries.AnyAsync(gallery => gallery.Id == galleryId));
            // A record with a file elsewhere keeps it, and records outside the folder are left for their own issue.
            Assert.Equal("shared.mp4", (await verify.VideoFiles.SingleAsync(file => file.VideoId == sharedId)).Basename);
            Assert.True(await verify.Videos.AnyAsync(video => video.Id == goneId));
        }

        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        await using (var verify = NewDb())
            Assert.Equal(goneId, (await verify.FileHealthIssues.SingleAsync(issue => issue.Status == FileHealthIssueStatus.Open)).EntityId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ConfirmingAFolderAsRemovedDeletesNothingOnceItIsBackOrWhenTheWholeLibraryFolderIsOffline(bool wholeLibraryOffline)
    {
        var (beta, onBetaId, _, _, _) = await UnplugDriveInsideLibraryAsync(emptyInsteadOfMissing: false);
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        long issueId;
        await using (var db = NewDb())
            issueId = (await db.FileHealthIssues.SingleAsync(issue => issue.Code == MissingFilesHealthCheck.LibraryPathOfflineCode)).Id;

        if (wholeLibraryOffline)
            Directory.Delete(Path.Combine(root, "library"), recursive: true);
        else
        {
            // Back, but without the file: that is an ordinary missing file now, which this fix does not remove.
            Directory.CreateDirectory(beta);
            await File.WriteAllBytesAsync(Path.Combine(beta, "other.mp4"), [1]);
        }
        var issue = await ApplyFixAsync(HealthFixIds.ConfirmFolderRemoved, issueId);
        Assert.Equal(FileHealthIssueStatus.Open, issue.Status);
        Assert.Contains("nothing was removed", issue.LastFixError);
        await using var verify = NewDb();
        Assert.True(await verify.VideoFiles.AnyAsync(file => file.VideoId == onBetaId));
    }

    [Theory]
    [InlineData("former", true)]
    [InlineData("outer/former", false)]
    public async Task CheckingAFormerLibraryFolderAgainTreatsItAsAFolderInsideTheOneAroundIt(string relativePath, bool judgedOnItsOwn)
    {
        var former = Path.Combine(root, "library", relativePath);
        config.CovePaths.Add(new CovePath { Path = former });
        await using (var db = NewDb())
            await AddVideoAsync(db, "a.mp4", folderPath: former);
        Directory.Delete(Path.Combine(root, "library", relativePath.Split('/')[0]), recursive: true);
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        long issueId;
        await using (var db = NewDb())
            issueId = (await db.FileHealthIssues.SingleAsync()).Id;

        config.CovePaths.RemoveAt(1);
        var issue = await ApplyFixAsync(HealthFixIds.Reprobe, issueId);
        Assert.Equal(judgedOnItsOwn ? FileHealthIssueStatus.Open : FileHealthIssueStatus.Resolved, issue.Status);
        Assert.Equal(judgedOnItsOwn, issue.ApplicableFixes.Contains(HealthFixIds.ConfirmFolderRemoved));
    }

    private sealed class BeforeQuery(string table, Action action) : Microsoft.EntityFrameworkCore.Diagnostics.DbCommandInterceptor
    {
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader>> ReaderExecutingAsync(
            System.Data.Common.DbCommand command, Microsoft.EntityFrameworkCore.Diagnostics.CommandEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<System.Data.Common.DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains(table, StringComparison.OrdinalIgnoreCase)) action();
            return ValueTask.FromResult(result);
        }
    }

    [Fact]
    public async Task ConfirmingAFolderAsRemovedDeletesNothingWhenAnotherDriveIsLostWhileItsRecordsAreChecked()
    {
        var beta = Path.Combine(root, "library", "beta");
        var gamma = Path.Combine(root, "library", "gamma");
        await using (var db = NewDb())
        {
            // Both records have one file in the removed folder and one on the other drive.
            var betaFolder = new Folder { Path = beta.Replace('\\', '/') };
            var video = (await AddVideoAsync(db, "v.mp4", folderPath: gamma)).Video;
            db.VideoFiles.Add(new VideoFile { VideoId = video.Id, Basename = "v.mp4", ParentFolder = betaFolder, Size = 1, ModTime = DateTime.UtcNow });
            var gammaFolder = await db.Folders.SingleAsync(folder => folder.Path == gamma.Replace('\\', '/'));
            await File.WriteAllBytesAsync(Path.Combine(gamma, "i.jpg"), [1]);
            db.Images.Add(new Image
            {
                Title = "shared",
                Files =
                [
                    new ImageFile { Basename = "i.jpg", ParentFolder = betaFolder, Size = 1, ModTime = DateTime.UtcNow },
                    new ImageFile { Basename = "i.jpg", ParentFolder = gammaFolder, Size = 1, ModTime = DateTime.UtcNow },
                ],
            });
            await db.SaveChangesAsync();
        }

        // Videos are inspected while the other drive is connected, images once it is gone.
        var lost = false;
        var hook = new BeforeQuery("FROM images", () =>
        {
            if (!lost) Directory.Delete(gamma, recursive: true);
            lost = true;
        });
        await using var hooked = new CoveContext(database.CreateOptions(builder => builder.AddInterceptors(hook)));
        var outcomes = new FileHealthFixService.OutcomeSink();
        var issue = new FileHealthIssue { Id = 1, CheckId = HealthCheckIds.MissingFiles, EntityKind = HealthEntityKinds.LibraryPath, Code = MissingFilesHealthCheck.LibraryPathOfflineCode, Path = beta.Replace('\\', '/') };
        await new ConfirmFolderRemovedFix().ExecuteAsync(new HealthFixContext(provider, hooked, null, null), [issue], outcomes, new SilentProgress(), CancellationToken.None);

        Assert.True(lost);
        Assert.Contains("gamma", Assert.Single(outcomes.SkippedIssues).Reason);
        await using var verify = NewDb();
        Assert.Equal(2, await verify.VideoFiles.CountAsync());
        Assert.Equal(2, await verify.ImageFiles.CountAsync());
        Assert.Equal(1, await verify.Images.CountAsync());
    }

    [Fact]
    public async Task ADriveInsideALibraryFolderThatMayBeOfflineIsNotReported()
    {
        config.CovePaths[0].MayBeOffline = true;
        var (_, _, _, _, goneId) = await UnplugDriveInsideLibraryAsync(emptyInsteadOfMissing: false);
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        await using var verify = NewDb();
        Assert.Equal(goneId, (await verify.FileHealthIssues.SingleAsync()).EntityId);
    }

    [Fact]
    public async Task AnOfflineSubfolderIssueClosesWhenCheckedAgainAfterItsRecordsMovedElsewhere()
    {
        var moved = Path.Combine(root, "library", "moved");
        VideoFile file;
        await using (var db = NewDb())
            file = (await AddVideoAsync(db, "a.mp4", folderPath: Path.Combine(root, "library", "old"))).File;
        Directory.Move(Path.Combine(root, "library", "old"), moved);
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.MissingFiles]));
        long issueId;
        await using (var db = NewDb())
        {
            issueId = (await db.FileHealthIssues.SingleAsync()).Id;
            // What a scan does when it recognizes the moved file.
            (await db.VideoFiles.SingleAsync(item => item.Id == file.Id)).ParentFolder = new Folder { Path = moved.Replace('\\', '/') };
            await db.SaveChangesAsync();
        }
        Assert.Equal(FileHealthIssueStatus.Resolved, (await ApplyFixAsync(HealthFixIds.Reprobe, issueId)).Status);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UnreadableMediaIssuesOnAnUnreachableFolderStayOpen(bool insideLibraryFolder)
    {
        var offline = insideLibraryFolder ? Path.Combine(root, "library", "external") : Path.Combine(root, "external");
        if (!insideLibraryFolder) config.CovePaths.Add(new CovePath { Path = offline });
        long issueId;
        await using (var db = NewDb())
        {
            var (video, file) = await AddVideoAsync(db, "broken.mp4", folderPath: offline);
            var issue = new FileHealthIssue { CheckId = HealthCheckIds.UnreadableMedia, EntityKind = "video", EntityId = video.Id, FileId = file.Id, Code = "probe-invalid", Path = file.Path, ApplicableFixes = UnreadableMediaHealthCheck.Fixes };
            db.FileHealthIssues.Add(issue);
            await db.SaveChangesAsync();
            issueId = issue.Id;
        }
        Directory.Delete(offline, recursive: true);
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.UnreadableMedia]));
        await using var verify = NewDb();
        Assert.Equal(FileHealthIssueStatus.Open, (await verify.FileHealthIssues.SingleAsync(issue => issue.Id == issueId)).Status);
    }

    private async Task RecordRejectedAsync(params (string Path, ScanFileValidationResult Validation)[] files)
    {
        using var scope = provider.CreateScope();
        await scope.ServiceProvider.GetRequiredService<FileHealthIssueRecorder>()
            .RecordUnreadablePathsAsync(files.Select(file => (file.Path, ScanMediaKind.Video, file.Validation)).ToArray(), CancellationToken.None);
    }

    [Fact]
    public async Task AFileTheScanRefusedToImportIsRecordedByPathAndClosesOnceAScanImportsIt()
    {
        var rejected = Path.Combine(root, "library", "rejected.mp4");
        await File.WriteAllBytesAsync(rejected, new byte[16]);
        int knownFileId;
        await using (var db = NewDb())
            knownFileId = (await AddVideoAsync(db, "known.mp4")).File.Id;
        var truncated = ScanFileValidationResult.Invalid("the ISO media container is shorter than a declared box");

        await RecordRejectedAsync((rejected, truncated), (Path.Combine(root, "library", "known.mp4"), truncated));
        // A second scan refreshes the same issue instead of adding another.
        await RecordRejectedAsync((rejected, truncated));
        await using (var verify = NewDb())
        {
            var issues = await verify.FileHealthIssues.ToListAsync();
            Assert.Equal(2, issues.Count);
            Assert.Contains(issues, issue => issue.EntityKind == HealthEntityKinds.Video && issue.FileId == knownFileId && issue.SubjectKey == null);
            var unimported = Assert.Single(issues, issue => issue.EntityKind == HealthEntityKinds.Unimported);
            Assert.Equal((0, 0), (unimported.EntityId, unimported.FileId));
            Assert.Equal(LibraryRootAvailability.SubjectKey(rejected), unimported.SubjectKey);
            Assert.Equal(UnreadableMediaHealthCheck.ContainerTruncatedCode, unimported.Code);
            Assert.Equal(rejected, unimported.Path);
            Assert.StartsWith("The ISO media container is shorter than a declared box. The scan skipped this file", unimported.Detail);
            Assert.Equal(UnreadableMediaHealthCheck.UnimportedFixes, unimported.ApplicableFixes);
        }

        // Still unreadable: a run keeps it open.
        validator.Verdicts[rejected] = truncated;
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.UnreadableMedia]));
        await using (var verify = NewDb())
            Assert.Equal(FileHealthIssueStatus.Open, (await verify.FileHealthIssues.SingleAsync(issue => issue.EntityKind == HealthEntityKinds.Unimported)).Status);

        using (var scope = provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<FileHealthIssueRecorder>().RecordValidatedPathsAsync([], CancellationToken.None, [rejected]);
        await using (var verify = NewDb())
        {
            var issue = await verify.FileHealthIssues.SingleAsync(item => item.EntityKind == HealthEntityKinds.Unimported);
            Assert.Equal(FileHealthIssueStatus.Resolved, issue.Status);
            Assert.Equal(FileHealthIssueStore.ValidatedReason, issue.ResolvedReason);
        }

        // Refused again later, the same issue reopens.
        await RecordRejectedAsync((rejected, truncated));
        await using (var verify = NewDb())
            Assert.Equal(FileHealthIssueStatus.Open, (await verify.FileHealthIssues.SingleAsync(issue => issue.EntityKind == HealthEntityKinds.Unimported)).Status);
    }

    [Fact]
    public async Task ANotImportedFileThatValidatesStaysOpenWhileTheScanRemembersRefusingIt()
    {
        // An archive can list its images, which is all validation reads, and still fail when the scan extracts them.
        var archive = Path.Combine(root, "library", "broken.zip");
        await File.WriteAllBytesAsync(archive, new byte[16]);
        var modTime = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(archive, modTime);
        await RecordRejectedAsync((archive, ScanFileValidationResult.Invalid("the archive entry could not be read")));
        await using (var db = NewDb())
        {
            db.ScanRejectedFiles.Add(new ScanRejectedFile { Path = archive, Size = 16, ModTime = modTime, Reason = "the archive entry could not be read", RejectedAt = DateTime.UtcNow });
            await db.SaveChangesAsync();
        }

        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.UnreadableMedia]));
        await using (var verify = NewDb())
            Assert.Equal(FileHealthIssueStatus.Open, (await verify.FileHealthIssues.SingleAsync()).Status);

        // The file changed, so the remembered verdict is about another file and the scan will try this one.
        await File.WriteAllBytesAsync(archive, new byte[32]);
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.UnreadableMedia]));
        await using (var verify = NewDb())
            Assert.Equal(FileHealthIssueStatus.Resolved, (await verify.FileHealthIssues.SingleAsync()).Status);
    }

    [Theory]
    [InlineData("the ISO media container is shorter than a declared box", FileHealthIssueStatus.Resolved)]
    // The container check says nothing about a file the scan refused for another reason.
    [InlineData("the file could not be imported", FileHealthIssueStatus.Open)]
    public async Task CheckAgainClosesANotImportedFileOnceTheContainerCheckNoLongerRejectsIt(string reason, FileHealthIssueStatus expected)
    {
        var path = Path.Combine(root, "library", "xmp.mp4");
        await File.WriteAllBytesAsync(path, [.. Box("ftyp", 16, 16, "isom"u8.ToArray()), .. Box("mdat", 40, 40), .. Box("moov", 24, 24), .. "<x:xmpmeta></x:xmpmeta>"u8]);
        var modTime = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
        File.SetLastWriteTimeUtc(path, modTime);
        await RecordRejectedAsync((path, ScanFileValidationResult.Invalid(reason)));
        long issueId;
        await using (var db = NewDb())
        {
            db.ScanRejectedFiles.Add(new ScanRejectedFile { Path = path, Size = new FileInfo(path).Length, ModTime = modTime, Reason = reason });
            await db.SaveChangesAsync();
            issueId = (await db.FileHealthIssues.SingleAsync()).Id;
        }

        using (var scope = provider.CreateScope())
            await scope.ServiceProvider.GetRequiredService<FileHealthFixService>().ApplyAsync(HealthFixIds.Reprobe, new FileHealthFixRequest([issueId]), null, CancellationToken.None);
        await jobs.Work!(new SilentProgress(), CancellationToken.None);

        await using var verify = NewDb();
        Assert.Equal(expected, (await verify.FileHealthIssues.SingleAsync()).Status);
    }

    [Fact]
    public async Task ANotImportedFileClosesWhenGoneReadableImportedOrOutsideTheLibraryAndStaysOpenWhileItsFolderIsOffline()
    {
        var library = Path.Combine(root, "library");
        var offline = Path.Combine(root, "external");
        Directory.CreateDirectory(offline);
        config.CovePaths.Add(new CovePath { Path = offline });
        var invalid = ScanFileValidationResult.Invalid("ffprobe could not read the file");
        string File(string folder, string name) { var path = Path.Combine(folder, name); System.IO.File.WriteAllBytes(path, new byte[16]); return path; }
        var gone = File(library, "gone.mp4");
        var fixedNow = File(library, "fixed.mp4");
        var stillBad = File(library, "still-bad.mp4");
        var unplugged = File(offline, "unplugged.mp4");
        var imported = File(library, "imported.mp4");
        var outside = Path.Combine(root, "elsewhere.mp4");
        await RecordRejectedAsync((gone, invalid), (fixedNow, invalid), (stillBad, invalid), (unplugged, invalid), (imported, invalid), (outside, invalid));
        await using (var db = NewDb())
            Assert.Equal(6, await db.FileHealthIssues.CountAsync());
        // A later scan imported this one; its row is probed on its own from now on.
        await using (var db = NewDb())
            await AddVideoAsync(db, "imported.mp4");

        System.IO.File.Delete(gone);
        validator.Verdicts[stillBad] = invalid;
        Directory.Delete(offline, recursive: true);
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.UnreadableMedia]));

        await using var verify = NewDb();
        var byPath = (await verify.FileHealthIssues.Where(issue => issue.EntityKind == HealthEntityKinds.Unimported).ToListAsync())
            .ToDictionary(issue => issue.Path!, issue => issue.Status);
        Assert.Equal(FileHealthIssueStatus.Resolved, byPath[gone]);
        Assert.Equal(FileHealthIssueStatus.Resolved, byPath[fixedNow]);
        Assert.Equal(FileHealthIssueStatus.Resolved, byPath[imported]);
        Assert.Equal(FileHealthIssueStatus.Resolved, byPath[outside]);
        Assert.Equal(FileHealthIssueStatus.Open, byPath[stillBad]);
        Assert.Equal(FileHealthIssueStatus.Open, byPath[unplugged]);
    }

    [Fact]
    public async Task ATurnedOffUnreadableMediaCheckRecordsNoNotImportedFiles()
    {
        var rejected = Path.Combine(root, "library", "rejected.mp4");
        await File.WriteAllBytesAsync(rejected, new byte[16]);
        await SetCheckAsync(HealthCheckIds.UnreadableMedia, enabled: false);
        await RecordRejectedAsync((rejected, ScanFileValidationResult.Invalid("ffprobe could not read the file")));
        await using var verify = NewDb();
        Assert.Empty(await verify.FileHealthIssues.ToListAsync());
    }

    [Fact]
    public async Task AFailedProbeIsNotRecordedAsNotImportedAndAChangedVerdictKeepsOneIssue()
    {
        var path = Path.Combine(root, "library", "flaky.mp4");
        await File.WriteAllBytesAsync(path, new byte[16]);
        // ffprobe timing out says nothing about the file.
        await RecordRejectedAsync((path, ScanFileValidationResult.Failed("ffprobe timed out")));
        await using (var verify = NewDb())
            Assert.Empty(await verify.FileHealthIssues.ToListAsync());

        await RecordRejectedAsync((path, ScanFileValidationResult.Invalid("ffprobe could not read the file")));
        await RecordRejectedAsync((path, ScanFileValidationResult.Invalid("the ISO media container is shorter than a declared box")));
        await using (var verify = NewDb())
        {
            var issue = Assert.Single(await verify.FileHealthIssues.ToListAsync());
            Assert.Equal(UnreadableMediaHealthCheck.ContainerTruncatedCode, issue.Code);
            Assert.Equal(FileHealthIssueStatus.Open, issue.Status);
        }
    }

    [Fact]
    public async Task ANotImportedFileTheScanNoLongerTriesCloses()
    {
        var library = Path.Combine(root, "library");
        var invalid = ScanFileValidationResult.Invalid("ffprobe could not read the file");
        var byType = Path.Combine(library, "by-type.mp4");
        var byPattern = Path.Combine(library, "samples", "by-pattern.mp4");
        var byIgnoreFile = Path.Combine(library, "ignored", "by-ignore-file.mp4");
        var kept = Path.Combine(library, "kept.mkv");
        foreach (var path in new[] { byType, byPattern, byIgnoreFile, kept })
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, new byte[16]);
            validator.Verdicts[path] = invalid;
        }
        await RecordRejectedAsync((byType, invalid), (byPattern, invalid), (byIgnoreFile, invalid), (kept, invalid));

        // First an exclude pattern and a folder ignore file; the other two are still scanned.
        config.ExcludePatterns = ["samples/"];
        await File.WriteAllTextAsync(Path.Combine(library, "ignored", ".coveignore"), "*.mp4\n");
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.UnreadableMedia]));
        await using (var verify = NewDb())
        {
            var byPath = (await verify.FileHealthIssues.ToListAsync()).ToDictionary(issue => issue.Path!, issue => issue.Status);
            Assert.Equal(FileHealthIssueStatus.Resolved, byPath[byPattern]);
            Assert.Equal(FileHealthIssueStatus.Resolved, byPath[byIgnoreFile]);
            Assert.Equal(FileHealthIssueStatus.Open, byPath[byType]);
            Assert.Equal(FileHealthIssueStatus.Open, byPath[kept]);
        }

        // Then the library folder stops importing videos.
        config.CovePaths[0].ExcludeVideo = true;
        await StartAndRunAsync(provider, jobs, new FileHealthRunRequest([HealthCheckIds.UnreadableMedia]));
        await using (var verify = NewDb())
            Assert.Equal(FileHealthIssueStatus.Resolved, (await verify.FileHealthIssues.SingleAsync(issue => issue.Path == byType)).Status);
    }

    [Fact]
    public async Task TheMigrationsPathKeyMatchesTheAppsSubjectKey()
    {
        // The SubjectKey migration rekeys library-folder issues in SQL; it must produce the key the app computes.
        const string folder = "/media/external drive/videos";
        await using var db = NewDb();
        var key = Cove.Core.Common.FilesystemPaths.PathComparison == StringComparison.OrdinalIgnoreCase
            ? await db.Database.SqlQuery<string>($"SELECT encode(sha256(convert_to(upper({folder}), 'UTF8')), 'hex') AS \"Value\"").SingleAsync()
            : await db.Database.SqlQuery<string>($"SELECT encode(sha256(convert_to({folder}, 'UTF8')), 'hex') AS \"Value\"").SingleAsync();
        Assert.Equal(LibraryRootAvailability.SubjectKey(folder), key);
    }

    private static byte[] Box(string type, int declaredSize, int presentBytes, byte[]? payloadStart = null)
    {
        var bytes = new byte[presentBytes];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes, (uint)declaredSize);
        System.Text.Encoding.ASCII.GetBytes(type).CopyTo(bytes, 4);
        payloadStart?.CopyTo(bytes, 8);
        return bytes;
    }

    [Fact]
    public async Task TheDiagnosticLayoutShowsWhichBoxRunsPastTheEndOfTheFile()
    {
        var path = Path.Combine(root, "library", "cut.mp4");
        await File.WriteAllBytesAsync(path, [.. Box("ftyp", 16, 16, "isom"u8.ToArray()), .. Box("moov", 24, 24), .. Box("mdat", 1_000, 100)]);
        var layout = await FileHealthDiagnostics.ReadIsoBmffLayoutAsync(path, CancellationToken.None);
        Assert.NotNull(layout);
        Assert.Equal("isom", layout.MajorBrand);
        Assert.Equal(["ftyp", "moov", "mdat"], layout.Boxes.Select(box => box.Type));
        Assert.Equal(900, layout.Boxes[^1].MissingBytes);
        Assert.Contains("900 bytes are missing", layout.Summary);

        // A complete movie followed by bytes that are not a box reads differently: nothing is missing from the movie.
        await File.WriteAllBytesAsync(path, [.. Box("ftyp", 16, 16, "isom"u8.ToArray()), .. Box("moov", 24, 24), .. Box("mdat", 40, 40), 0x7f, 0xff, 0xff, 0xff, 0x01, 0x02, 0x03, 0x04, 0x05]);
        layout = await FileHealthDiagnostics.ReadIsoBmffLayoutAsync(path, CancellationToken.None);
        Assert.NotNull(layout);
        Assert.StartsWith("The movie is complete", layout.Summary);
        Assert.Contains("which Cove accepts", layout.Summary);
        Assert.Equal(["ftyp", "moov", "mdat"], layout.Boxes.Select(box => box.Type));
        Assert.Equal(9, layout.TrailingBytes);

        await File.WriteAllTextAsync(path, "not an mp4 at all");
        Assert.Null(await FileHealthDiagnostics.ReadIsoBmffLayoutAsync(path, CancellationToken.None));
    }

    [Fact]
    public async Task TheDiagnosticReportLeavesNamesAndDescriptiveTagsOutUnlessAskedFor()
    {
        var folder = Path.Combine(root, "library", "Family Trip");
        Directory.CreateDirectory(folder);
        var path = Path.Combine(folder, "Grandmas Birthday.mp4");
        await File.WriteAllBytesAsync(path, [.. Box("ftyp", 16, 16, "isom"u8.ToArray()), .. Box("mdat", 500, 64)]);
        var invalid = ScanFileValidationResult.Invalid("the ISO media container is shorter than a declared box");
        validator.Verdicts[path] = invalid;
        await RecordRejectedAsync((path, invalid));
        long issueId;
        await using (var db = NewDb())
            issueId = (await db.FileHealthIssues.SingleAsync()).Id;

        var ffprobeJson = JsonSerializer.Serialize(new
        {
            format = new { filename = path, format_name = "mov,mp4,m4a,3gp,3g2,mj2", duration = "12.5", tags = new { title = "Grandmas Birthday", encoder = "Lavf60.16.100" } },
            streams = new object[] { new { index = 0, codec_type = "video", codec_name = "h264", width = 1920, height = 1080 } },
        });
        Task<FfmpegProcessResult> FakeFfprobe(IReadOnlyList<string> arguments, CancellationToken ct) => Task.FromResult(arguments[0] == "-version"
            ? new FfmpegProcessResult(0, "ffprobe version 7.1 Copyright\nmore", "", false)
            : new FfmpegProcessResult(1, ffprobeJson, $"[mov,mp4 @ 0x1] stream 0, offset 0x30: partial file\n{path}: Invalid data found when processing input", false));

        FileHealthDiagnosticsResponse Build(bool includeNames)
        {
            var diagnostics = new FileHealthDiagnostics(NewDb(), validator, config) { RunFfprobe = FakeFfprobe };
            return diagnostics.BuildAsync(issueId, includeNames, CancellationToken.None).GetAwaiter().GetResult()!;
        }

        var hidden = Build(includeNames: false);
        Assert.Equal("file.mp4", hidden.Report.File.Name);
        Assert.Null(hidden.Report.File.Path);
        Assert.Equal("invalid", hidden.Report.Verdict!.Status);
        Assert.Equal("container structure", hidden.Report.Verdict.RejectedBy);
        Assert.Equal("ffprobe version 7.1 Copyright", hidden.Report.FfprobeVersion);
        Assert.Equal("rejected", hidden.Report.Ffprobe!.Status);
        Assert.Equal(new Dictionary<string, string> { ["encoder"] = "Lavf60.16.100" }, hidden.Report.Ffprobe.FormatTags);
        Assert.Contains("file.mp4: Invalid data found when processing input", hidden.Report.Ffprobe.Errors);
        Assert.Contains("| 1 | `mdat` |", hidden.Markdown);
        foreach (var text in new[] { hidden.Markdown, JsonSerializer.Serialize(hidden.Report) })
        {
            Assert.DoesNotContain("Grandma", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("Family Trip", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain(root, text, StringComparison.OrdinalIgnoreCase);
        }

        var named = Build(includeNames: true);
        Assert.Equal("Grandmas Birthday.mp4", named.Report.File.Name);
        Assert.Equal(path, named.Report.File.Path);
        // Names do not bring descriptive tags with them: those stay out whatever the setting.
        Assert.DoesNotContain("title", named.Report.Ffprobe!.FormatTags.Keys);
    }

    [Fact]
    public async Task TheDiagnosticLayoutCallsAcceptedTailsHarmlessAndNeverPrintsUnsafeBoxTypes()
    {
        var path = Path.Combine(root, "library", "tails.mp4");
        // Zero padding after the last box is what the scan's check accepts.
        await File.WriteAllBytesAsync(path, [.. Box("ftyp", 16, 16, "isom"u8.ToArray()), .. Box("mdat", 16, 16), 0, 0, 0]);
        var layout = await FileHealthDiagnostics.ReadIsoBmffLayoutAsync(path, CancellationToken.None);
        Assert.Contains("padding", layout!.Summary);

        // A 64-bit size: size field 1, then the real size after the type.
        var extended = new byte[24];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(extended, 1);
        "mdat"u8.CopyTo(extended.AsSpan(4));
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(extended.AsSpan(8), 5_000_000_000);
        await File.WriteAllBytesAsync(path, [.. Box("ftyp", 16, 16, "isom"u8.ToArray()), .. extended]);
        layout = await FileHealthDiagnostics.ReadIsoBmffLayoutAsync(path, CancellationToken.None);
        Assert.Equal(16, layout!.Boxes[^1].HeaderSize);
        Assert.Equal(5_000_000_000 - 24, layout.Boxes[^1].MissingBytes);

        // A box type with table or code-span syntax is shown as hex.
        await File.WriteAllBytesAsync(path, [.. Box("ftyp", 16, 16, "isom"u8.ToArray()), .. Box("a|`b", 400, 16)]);
        layout = await FileHealthDiagnostics.ReadIsoBmffLayoutAsync(path, CancellationToken.None);
        Assert.Equal("0x617C6062", layout!.Boxes[^1].Type);
    }

    [Theory]
    [InlineData("<x:xmpmeta keyword=\"123456\"></x:xmpmeta>")]
    [InlineData("<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta></x:xmpmeta><?xpacket end=\"w\"?>")]
    public async Task TheDiagnosticLayoutCallsXmpTextAfterACompleteMovieHarmless(string tail)
    {
        var path = Path.Combine(root, "library", "xmp.mp4");
        var xmp = System.Text.Encoding.ASCII.GetBytes(tail);
        byte[] ftyp = Box("ftyp", 16, 16, "isom"u8.ToArray()), moov = Box("moov", 24, 24), mdat = Box("mdat", 40, 40);

        foreach (var movie in new byte[][] { [.. ftyp, .. moov, .. mdat], [.. ftyp, .. mdat, .. moov] })
        {
            await File.WriteAllBytesAsync(path, [.. movie, .. xmp]);
            var layout = await FileHealthDiagnostics.ReadIsoBmffLayoutAsync(path, CancellationToken.None);
            Assert.StartsWith("The movie is complete", layout!.Summary);
            Assert.Contains("XMP", layout.Summary);
            Assert.Contains("which Cove accepts", layout.Summary);
            Assert.Equal(3, layout.Boxes.Count);
            Assert.Equal(xmp.Length, layout.TrailingBytes);
        }

        // The scan rejects the same text when the movie is incomplete or fragmented, so it is not called harmless there.
        foreach (var movie in new byte[][] { [.. ftyp, .. mdat], [.. ftyp, .. moov], [.. ftyp, .. moov, .. Box("moof", 8, 8), .. mdat] })
        {
            await File.WriteAllBytesAsync(path, [.. movie, .. xmp]);
            var layout = await FileHealthDiagnostics.ReadIsoBmffLayoutAsync(path, CancellationToken.None);
            Assert.DoesNotContain("which Cove accepts", layout!.Summary);
            Assert.True(layout.Boxes[^1].MissingBytes > 0);
        }
    }

    [Theory]
    [InlineData("udta")]
    [InlineData("mdat")]
    // Printable, so the scan reads it as a box, although the report shows the type as hex.
    [InlineData("a|`b")]
    public async Task TheDiagnosticLayoutReportsACutBoxAfterACompleteMovieAsTheScanDoes(string type)
    {
        var path = Path.Combine(root, "library", "cut-tail.mp4");
        await File.WriteAllBytesAsync(path, [.. Box("ftyp", 16, 16, "isom"u8.ToArray()), .. Box("mdat", 40, 40), .. Box("moov", 24, 24), .. Box(type, 64, 20)]);

        Assert.NotNull(await ScanFileValidator.ValidateDeclaredContainerLengthAsync(path, CancellationToken.None));
        var layout = await FileHealthDiagnostics.ReadIsoBmffLayoutAsync(path, CancellationToken.None);
        Assert.Equal(44, layout!.Boxes[^1].MissingBytes);
        Assert.Contains("44 bytes are missing", layout.Summary);
    }

    [Fact]
    public async Task TheDiagnosticReportRedactsTheRecordedPathAndStillReportsAFileItCannotRead()
    {
        var oldPath = Path.Combine(root, "library", "Old Holiday Folder", "beach day.mp4");
        long issueId;
        string currentPath;
        await using (var db = NewDb())
        {
            var (video, file) = await AddVideoAsync(db, "renamed.mp4");
            currentPath = file.Path;
            var issue = new FileHealthIssue
            {
                CheckId = HealthCheckIds.UnreadableMedia, EntityKind = HealthEntityKinds.Video, EntityId = video.Id, FileId = file.Id,
                Code = UnreadableMediaHealthCheck.ProbeInvalidCode, Path = oldPath, Detail = $"{oldPath}: Invalid data found when processing input",
                ApplicableFixes = UnreadableMediaHealthCheck.Fixes,
            };
            db.FileHealthIssues.Add(issue);
            await db.SaveChangesAsync();
            issueId = issue.Id;
        }
        if (!OperatingSystem.IsWindows())
            File.SetUnixFileMode(currentPath, UnixFileMode.None);
        try
        {
            var diagnostics = new FileHealthDiagnostics(NewDb(), validator, config)
            {
                RunFfprobe = (_, _) => Task.FromResult(new FfmpegProcessResult(1, "", "", false)),
            };
            var response = (await diagnostics.BuildAsync(issueId, includeNames: false, CancellationToken.None))!;
            Assert.DoesNotContain("Holiday", response.Markdown, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("beach", response.Markdown, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("renamed", response.Markdown, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("file.mp4: Invalid data found", response.Report.Issue.Detail);
            if (!OperatingSystem.IsWindows() && Environment.UserName != "root")
                Assert.NotNull(response.Report.File.ReadError);
        }
        finally
        {
            if (!OperatingSystem.IsWindows())
                File.SetUnixFileMode(currentPath, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }

    private sealed class FakeScanService : IScanService
    {
        public int Started { get; private set; }
        public Exception? Failure { get; set; }

        public string StartScan(ScanOperationOptions? options = null)
        {
            if (Failure is not null) throw Failure;
            Started++;
            // The capturing job service knows no such job, which the fix treats as a scan that already finished.
            return "scan-job";
        }

        public Task<int> ImportDownloadedVideoAsync(string path, int? videoId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> ImportDownloadedImageAsync(string path, int? imageId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> ImportDownloadedGalleryAsync(string path, int? galleryId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> ImportDownloadedAudioAsync(string path, int? audioId, CancellationToken ct = default) => throw new NotSupportedException();
        public Task<int> ImportDownloadedTextAsync(string path, int? textDocumentId, CancellationToken ct = default) => throw new NotSupportedException();
    }

    private sealed class SilentProgress : IJobProgress
    {
        public void Report(double progress, string? subTask = null) { }
    }

    private sealed class FakeValidator : IScanFileValidator
    {
        public Dictionary<string, ScanFileValidationResult> Verdicts { get; } = new(StringComparer.OrdinalIgnoreCase);
        public System.Collections.Concurrent.ConcurrentQueue<string> Probed { get; } = new();
        /// <summary>How long each validation takes, so tests can see probes overlap.</summary>
        public TimeSpan Delay { get; set; }
        public int MaxInFlight => maxInFlight;
        private int inFlight;
        private int maxInFlight;

        /// <summary>Called with each path as it is probed, for tests that act part way through a run.</summary>
        public Action<string>? OnProbe { get; set; }

        public async Task<ScanFileValidationResult> ValidateAsync(string path, long discoveredSize, DateTime discoveredModTime, ScanMediaKind kind, CancellationToken ct = default)
        {
            Probed.Enqueue(path);
            OnProbe?.Invoke(path);
            var now = Interlocked.Increment(ref inFlight);
            int seen;
            while (now > (seen = Volatile.Read(ref maxInFlight)) && Interlocked.CompareExchange(ref maxInFlight, now, seen) != seen) { }
            try
            {
                if (Delay > TimeSpan.Zero) await Task.Delay(Delay, ct);
                // As the real validator does, a file whose time differs from the one it was given changed while it was read.
                if (File.Exists(path) && File.GetLastWriteTimeUtc(path) != discoveredModTime)
                    return ScanFileValidationResult.Deferred("the file changed while it was being validated");
                return Verdicts.TryGetValue(path, out var verdict) ? verdict : ScanFileValidationResult.Ready();
            }
            finally
            {
                Interlocked.Decrement(ref inFlight);
            }
        }

        public Task<ScanFileValidationResult> ValidateImageContentAsync(string path, CancellationToken ct = default)
            => Task.FromResult(ScanFileValidationResult.Ready());
    }

    private sealed class FakeThumbnails(string directory) : IThumbnailService
    {
        public void Create(int videoId, params string[] kinds)
        {
            Directory.CreateDirectory(directory);
            foreach (var kind in kinds)
            {
                var path = kind switch { "cover" => GetThumbnailPathForVideo(videoId), "preview" => GetPreviewPath(videoId), _ => GetSpritePath(videoId) };
                File.WriteAllBytes(path, [1]);
                if (kind == "sprite") File.WriteAllText(GetSpriteVttPath(videoId), "WEBVTT");
            }
        }

        public string GetThumbnailPathForVideo(int videoId) => Path.Combine(directory, $"{videoId}.jpg");
        public string GetPreviewPath(int videoId) => Path.Combine(directory, $"{videoId}.webm");
        public string GetSpritePath(int videoId) => Path.Combine(directory, $"{videoId}_sprite.jpg");
        public string GetSpriteVttPath(int videoId) => Path.Combine(directory, $"{videoId}_sprite.vtt");
        public string GetTimestampedThumbnailPath(int videoId, double seconds) => Path.Combine(directory, $"{videoId}_{seconds}.jpg");
        public string GetSegmentAnimatedPreviewPath(int videoId, double seconds) => Path.Combine(directory, $"{videoId}_{seconds}.webm");
        public Task<string?> GetVideoThumbnailPathAsync(int videoId, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<string?> GetImageFilePathAsync(int imageId, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<(Stream stream, string contentType, bool supportsRangeRequests)?> GetImageStreamAsync(int imageId, CancellationToken ct = default) => Task.FromResult<(Stream, string, bool)?>(null);
        public Task<(Stream stream, string contentType, bool supportsRangeRequests)?> GetImageThumbnailStreamAsync(int imageId, int maxDimension = 640, CancellationToken ct = default) => Task.FromResult<(Stream, string, bool)?>(null);
        public Task<(Stream stream, string contentType, bool supportsRangeRequests)?> GetBlobImageThumbnailStreamAsync(string blobId, int maxDimension = 640, CancellationToken ct = default) => Task.FromResult<(Stream, string, bool)?>(null);
        public Task DeleteVideoGeneratedFilesAsync(int videoId, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteImageGeneratedFilesAsync(int imageId, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteBlobGeneratedFilesAsync(string blobId, CancellationToken ct = default) => Task.CompletedTask;
        public Task GenerateVideoThumbnailAsync(int videoId, double? atSeconds = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task<bool> GenerateImageThumbnailAsync(int imageId, int maxDimension = 640, bool overwrite = false, CancellationToken ct = default) => Task.FromResult(true);
        public Task GenerateVideoPreviewAsync(int videoId, CancellationToken ct = default) => Task.CompletedTask;
        public Task GenerateSegmentAnimatedPreviewAsync(int videoId, double startSec, double? endSec = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task GenerateVideoSpriteAsync(int videoId, CancellationToken ct = default) => Task.CompletedTask;
        public string StartGenerateAllThumbnails() => "job";
    }
}

public sealed class FileHealthStoreTests
{

    [Fact]
    [RequiresPostgres]
    public async Task ResolvingAnIssueClearsAnInFlightFixSoItCannotStayQueuedForever()
    {
        await using var database = await CovePostgresDatabase.CreateAsync();
        await using var db = database.CreateContext();
        db.FileHealthIssues.Add(new FileHealthIssue { CheckId = "c", EntityKind = "video", EntityId = 1, FileId = 5, Code = "missing-file", LastFixStatus = FileHealthFixStatus.Queued, FixJobId = "job" });
        db.FileHealthIssues.Add(new FileHealthIssue { CheckId = "c", EntityKind = "video", EntityId = 2, FileId = 6, Code = "missing-file", LastFixStatus = FileHealthFixStatus.Succeeded });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        await FileHealthIssueStore.ResolveForFilesAsync(db, [5, 6], null, FileHealthIssueStore.RecordRemovedReason, DateTime.UtcNow, CancellationToken.None);

        db.ChangeTracker.Clear();
        var issues = await db.FileHealthIssues.OrderBy(issue => issue.EntityId).ToListAsync();
        Assert.All(issues, issue => Assert.Equal(FileHealthIssueStatus.Resolved, issue.Status));
        Assert.Null(issues[0].LastFixStatus);
        Assert.Null(issues[0].FixJobId);
        Assert.Equal(FileHealthFixStatus.Succeeded, issues[1].LastFixStatus);
    }

    [Fact]
    [RequiresPostgres]
    public async Task ResolveUnseenKeepsIssuesThatAScanRecordedWhileTheCheckRan()
    {
        await using var database = await CovePostgresDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var startedAt = DateTime.UtcNow.AddMinutes(-10);
        // One issue was last seen before the check started; a scan running alongside recorded the other one (no run id).
        db.FileHealthIssues.Add(new FileHealthIssue { CheckId = HealthCheckIds.UnreadableMedia, EntityKind = "video", EntityId = 1, Code = "probe-invalid", Path = "/lib/old.mp4", LastSeenAt = startedAt.AddMinutes(-1) });
        db.FileHealthIssues.Add(new FileHealthIssue { CheckId = HealthCheckIds.UnreadableMedia, EntityKind = "video", EntityId = 2, Code = "container-truncated", Path = "/lib/new.mp4", LastSeenAt = startedAt.AddMinutes(5) });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        Assert.Equal(1, await FileHealthIssueStore.ResolveUnseenAsync(db, HealthCheckIds.UnreadableMedia, Guid.NewGuid(), [], null, DateTime.UtcNow, CancellationToken.None, startedAt));
        db.ChangeTracker.Clear();
        Assert.Equal(FileHealthIssueStatus.Resolved, (await db.FileHealthIssues.SingleAsync(issue => issue.Path == "/lib/old.mp4")).Status);
        Assert.Equal(FileHealthIssueStatus.Open, (await db.FileHealthIssues.SingleAsync(issue => issue.Path == "/lib/new.mp4")).Status);
    }

    [Fact]
    [RequiresPostgres]
    public async Task ResolveUnseenHonoursClosableCodes()
    {
        await using var database = await CovePostgresDatabase.CreateAsync();
        await using var db = database.CreateContext();
        var runId = Guid.NewGuid();
        db.FileHealthIssues.Add(new FileHealthIssue { CheckId = "missing-assets", EntityKind = "video", EntityId = 1, Code = "missing-assets", Path = "/lib/a.mp4" });
        db.FileHealthIssues.Add(new FileHealthIssue { CheckId = "missing-assets", EntityKind = "video", EntityId = 2, Code = "asset-generation-failed", Path = "/lib/b.mp4" });
        await db.SaveChangesAsync();
        db.ChangeTracker.Clear();

        var startedAt = DateTime.UtcNow;
        Assert.Equal(0, await FileHealthIssueStore.ResolveUnseenAsync(db, "missing-assets", runId, [], [], DateTime.UtcNow, CancellationToken.None, startedAt));
        Assert.Equal(1, await FileHealthIssueStore.ResolveUnseenAsync(db, "missing-assets", runId, [], ["missing-assets"], DateTime.UtcNow, CancellationToken.None, startedAt));
        db.ChangeTracker.Clear();
        var failed = await db.FileHealthIssues.SingleAsync(issue => issue.Code == "asset-generation-failed");
        Assert.Equal(FileHealthIssueStatus.Open, failed.Status);
    }
}

public sealed class FileHealthIssueQueryTests
{
    [Fact]
    [RequiresPostgres]
    public async Task FixableAndFixIdFiltersTranslateOnPostgres()
    {
        await using var database = await CovePostgresDatabase.CreateAsync();
        await using var db = database.CreateContext();
        db.FileHealthIssues.AddRange(
            new FileHealthIssue { CheckId = "c", EntityKind = "video", EntityId = 1, Code = "a", ApplicableFixes = [HealthFixIds.Reprobe, HealthFixIds.Ignore] },
            new FileHealthIssue { CheckId = "c", EntityKind = "video", EntityId = 2, Code = "a", ApplicableFixes = [HealthFixIds.Ignore] },
            new FileHealthIssue { CheckId = "c", EntityKind = "video", EntityId = 3, Code = "a", ApplicableFixes = [HealthFixIds.RemoveRecord] });
        await db.SaveChangesAsync();

        var fixable = await FileHealthIssueQuery.Apply(db.FileHealthIssues, new FileHealthIssueFilter(Fixable: true)).Select(issue => issue.EntityId).OrderBy(id => id).ToListAsync();
        var unfixable = await FileHealthIssueQuery.Apply(db.FileHealthIssues, new FileHealthIssueFilter(Fixable: false)).Select(issue => issue.EntityId).ToListAsync();
        var byFix = await FileHealthIssueQuery.Apply(db.FileHealthIssues, new FileHealthIssueFilter(FixId: HealthFixIds.RemoveRecord)).Select(issue => issue.EntityId).ToListAsync();
        var searched = await FileHealthIssueQuery.Apply(db.FileHealthIssues, new FileHealthIssueFilter(Query: "%")).CountAsync();

        Assert.Equal([1, 3], fixable);
        Assert.Equal([2], unfixable);
        Assert.Equal([3], byFix);
        Assert.Equal(0, searched);
    }
}

public sealed class LibraryFileInspectorTests
{
    [Theory]
    [InlineData("/lib/set.zip/1.jpg", "/lib/set.zip", true)]
    [InlineData("/lib/Set.CBZ/pages/2.jpg", "/lib/Set.CBZ", true)]
    [InlineData("/lib/set.zip/1.jpg", "/lib/other.zip", false)]
    [InlineData("/lib/plain/1.jpg", "/lib/plain", false)]
    [InlineData("/lib/archive.zip", "/lib/archive.zip", false)]
    public void ArchivePrefixExistsResolvesTheEnclosingArchive(string path, string existing, bool expected)
        => Assert.Equal(expected, LibraryFileInspector.ArchivePrefixExists(path, candidate => candidate == existing));

    [Fact]
    [RequiresPostgres]
    public async Task UnlinkedArchiveEntriesStayMissingForCleanButAreMarkedAsLeftoversWhileTheirArchiveExists()
    {
        var root = Path.Combine(Path.GetTempPath(), $"cove-inspector-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        await using var database = await CovePostgresDatabase.CreateAsync();
        try
        {
            var options = database.CreateOptions();
            var archive = Path.Combine(root, "set.zip");
            await File.WriteAllBytesAsync(archive, new byte[4]);
            await using (var db = new CoveContext(options))
            {
                // Older imports stored archive entries with the archive as a folder and no ZipFileId link.
                var folder = new Folder { Path = archive.Replace('\\', '/') };
                db.Images.Add(new Image { Title = "entry", Files = [new ImageFile { Basename = "1.jpg", ParentFolder = folder, Size = 1, ModTime = DateTime.UtcNow }] });
                await db.SaveChangesAsync();
            }
            async Task<(int Missing, int Leftovers)> InspectAsync()
            {
                await using var db = new CoveContext(options);
                var missing = 0;
                var leftovers = 0;
                await LibraryFileInspector.InspectAsync(db, "image", [], new LibraryRootAvailability([]), batch =>
                {
                    missing += batch.Entities.Sum(entity => entity.MissingFiles.Count);
                    leftovers += batch.Entities.Sum(entity => entity.UnlinkedArchiveEntries.Count);
                    return Task.CompletedTask;
                }, NullProgress.Instance, CancellationToken.None);
                return (missing, leftovers);
            }
            // The clean job keeps seeing the row as missing, exactly as before; the leftover marker is additive.
            Assert.Equal((1, 1), await InspectAsync());
            File.Delete(archive);
            Assert.Equal((1, 0), await InspectAsync());
        }
        finally { Directory.Delete(root, recursive: true); }
    }
}
