using JobInfo = Cove.Core.Interfaces.JobInfo;
using System.Net;
using System.Text;
using Cove.Api.Services;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Events;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Cove.Tests;

// Runs the bulk Research job (job type "identify") end to end against two metadata servers, one of
// which answers with an HTML page instead of GraphQL (issue #270).
public sealed class IdentifyJobTests
{
    private const string BrokenEndpoint = "https://broken.example/graphql";
    private const string GoodEndpoint = "https://good.example/graphql";

    [Fact]
    [RequiresPostgres]
    public async Task OneSourceFailing_StillTriesTheNextSourceAndReportsTheError()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var run = await RunIdentifyAsync(database, ["Broken Box", "Good Box"]);

        var video = await run.LoadVideoAsync();
        Assert.Equal("Remote Video", video.Title);
        var remoteId = Assert.Single(video.RemoteIds);
        Assert.Equal(GoodEndpoint, remoteId.Endpoint);
        Assert.Equal("remote-video-1", remoteId.RemoteId);

        var unit = Assert.Single(run.Progress.Units);
        Assert.Equal(JobUnitOutcome.Succeeded, unit.Outcome);
        Assert.StartsWith("Researched 1 video: 1 applied, 0 below 95% confidence, 0 with no candidates.", run.Progress.Summary);
        Assert.Contains(
            $"Source errors: Broken Box: Invalid endpoint: {BrokenEndpoint} returned an HTML page (HTTP 404 Not Found) instead of a GraphQL response",
            run.Progress.Summary);
    }

    [Fact]
    [RequiresPostgres]
    public async Task TheDatabaseDroppingOutMidVideo_IsWaitedForAndTheVideoResearchedAgain()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var outage = new DatabaseOutage(failures: 2);
        await using var run = await RunIdentifyAsync(database, ["Good Box"], outage: outage);

        Assert.Equal(0, outage.Remaining);
        var video = await run.LoadVideoAsync();
        Assert.Equal("Remote Video", video.Title);
        Assert.Equal("remote-video-1", Assert.Single(video.RemoteIds).RemoteId);
        Assert.Equal(VideoMatchOutcomes.Applied, (await run.LoadResultAsync()).Outcome);
        var unit = Assert.Single(run.Progress.Units);
        Assert.Equal(JobUnitOutcome.Succeeded, unit.Outcome);
        Assert.StartsWith("Researched 1 video: 1 applied", run.Progress.Summary);
    }

    [Fact]
    [RequiresPostgres]
    public async Task ADatabaseThatKeepsDroppingOut_StopsTheRunWithItsError()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var outage = new DatabaseOutage(failures: int.MaxValue);

        var error = await Assert.ThrowsAnyAsync<Exception>(() => RunIdentifyAsync(database, ["Good Box"], outage: outage));

        Assert.True(DatabaseOutageGuard.IsDatabaseOutage(error));
    }

    [Fact]
    public void AServerGoingDown_IsAnOutage_AndARefusedStatementIsNot()
    {
        Assert.True(DatabaseOutageGuard.IsDatabaseOutage(new DbUpdateException("save", new PostgresException("could not open file", "PANIC", "PANIC", "58P01"))));
        Assert.True(DatabaseOutageGuard.IsDatabaseOutage(new PostgresException("the database system is in recovery mode", "FATAL", "FATAL", "57P03")));
        Assert.False(DatabaseOutageGuard.IsDatabaseOutage(new DbUpdateException("save", new PostgresException("duplicate key", "ERROR", "ERROR", "23505"))));
        Assert.False(DatabaseOutageGuard.IsDatabaseOutage(new InvalidOperationException("not the database")));
    }

    [Fact]
    [RequiresPostgres]
    public async Task EverySourceFailing_ReportsTheVideoAsFailedRatherThanUnmatched()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var run = await RunIdentifyAsync(database, ["Broken Box"]);

        var video = await run.LoadVideoAsync();
        Assert.Equal("Local Video", video.Title);
        Assert.Empty(video.RemoteIds);

        var unit = Assert.Single(run.Progress.Units);
        Assert.Equal(JobUnitOutcome.Failed, unit.Outcome);
        Assert.Contains("Broken Box: Invalid endpoint", unit.Message);
        Assert.Contains("HTTP 404", unit.Message);
        Assert.StartsWith("Researched 1 video: 0 applied, 0 below 95% confidence, 0 with no candidates, 1 failed.", run.Progress.Summary);
        Assert.Contains($"Broken Box: Invalid endpoint: {BrokenEndpoint}", run.Progress.Summary);
    }

    [Fact]
    [RequiresPostgres]
    public async Task EveryVideoGetsAStoredResult_WithItsCandidatesAndTheirEvidence()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var run = await RunIdentifyAsync(database, ["Good Box"]);

        var result = await run.LoadResultAsync();
        Assert.Equal(VideoMatchOutcomes.Applied, result.Outcome);
        Assert.Equal(GoodEndpoint, result.AppliedSource);
        Assert.Equal("remote-video-1", result.AppliedRemoteId);
        Assert.Equal(0.95, result.Threshold);
        Assert.True(result.BestConfidence >= 0.95);
        Assert.Contains("\"fingerprint-duration\"", result.CandidatesJson);
    }

    [Theory]
    [RequiresPostgres]
    [InlineData(true, null, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    [InlineData(false, null, false)]
    public async Task AnAppliedMatch_IsMarkedOrganizedByTheDefaultUnlessTheRunSaysOtherwise(bool byDefault, bool? asked, bool organized)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var run = await RunIdentifyAsync(
            database,
            ["Good Box"],
            options => asked is { } choice ? options with { MarkOrganized = choice } : options,
            defaults: new IdentifyDefaultsConfig { MarkOrganized = byDefault });

        var video = await run.LoadVideoAsync();
        Assert.Equal("Remote Video", video.Title);
        Assert.Equal(organized, video.Organized);
    }

    [Fact]
    [RequiresPostgres]
    public async Task AVideoWithoutAnAppliedMatch_IsNotMarkedOrganizedByTheDefault()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var run = await RunIdentifyAsync(
            database,
            ["Good Box"],
            options => options with { MinConfidence = 100 },
            defaults: new IdentifyDefaultsConfig { MarkOrganized = true });

        Assert.Equal(VideoMatchOutcomes.BelowThreshold, (await run.LoadResultAsync()).Outcome);
        Assert.False((await run.LoadVideoAsync()).Organized);
    }

    [Theory]
    [InlineData(true, null, true)]
    [InlineData(true, false, false)]
    [InlineData(false, true, true)]
    public void AScraperApply_MarksOrganizedByTheDefaultUnlessTheRunSaysOtherwise(bool byDefault, bool? asked, bool organized)
    {
        var dto = IdentifyJobService.BuildScraperIdentifyApplyDto(
            new Video(),
            asked is { } choice ? new IdentifyOptionsDto { MarkOrganized = choice } : new IdentifyOptionsDto(),
            new IdentifyDefaultsConfig { MarkOrganized = byDefault });

        Assert.Equal(organized, dto.MarkOrganized);
    }

    [Fact]
    [RequiresPostgres]
    public async Task DryRun_RecordsWhatWouldBeAppliedAndChangesNothing()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var run = await RunIdentifyAsync(database, ["Good Box"], options => options with { DryRun = true });

        var video = await run.LoadVideoAsync();
        Assert.Equal("Local Video", video.Title);
        Assert.Empty(video.RemoteIds);
        var result = await run.LoadResultAsync();
        Assert.Equal(VideoMatchOutcomes.WouldApply, result.Outcome);
        Assert.Contains("\"remoteId\":\"remote-video-1\"", result.RecordsJson);
        Assert.StartsWith("Researched 1 video: 1 would be applied, 0 below 95% confidence, 0 with no candidates. Dry run: no video was changed.", run.Progress.Summary);
    }

    [Fact]
    [RequiresPostgres]
    public async Task DryRunWithoutAMetadataServer_FailsInsteadOfStoringNoCandidates()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);

        var failure = await Assert.ThrowsAsync<InvalidOperationException>(
            () => RunIdentifyAsync(database, ["scraper:site"], options => options with { DryRun = true }));

        Assert.Contains("asks only metadata servers", failure.Message);
        await using var db = new CoveContext(database.CreateOptions());
        Assert.Empty(db.VideoMatchResults);
    }

    [Fact]
    [RequiresPostgres]
    public async Task ARunWhoseServerFails_KeepsTheEarlierMatchesOfThatServerOnly()
    {
        static string Candidates(params string[] endpoints) => System.Text.Json.JsonSerializer.Serialize(
            endpoints.Select(endpoint => new VideoMatchResultCandidateDto { Endpoint = endpoint, Id = "earlier", Title = "Earlier", Confidence = 0.9 }),
            System.Text.Json.JsonSerializerOptions.Web);
        static async Task<VideoMatchResult> RerunAsync(List<string> sources, string candidates)
        {
            await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
            await using var run = await RunIdentifyAsync(database, sources,
                configure: options => options with { DryRun = true },
                stored: new VideoMatchResult { RunId = "before", Outcome = VideoMatchOutcomes.BelowThreshold, BestConfidence = 0.9, CandidatesJson = candidates });
            return await run.LoadResultAsync();
        }

        // Nothing could be checked: the result stands, with what went wrong.
        var failed = await RerunAsync(["Broken Box"], Candidates(BrokenEndpoint));
        Assert.Equal(VideoMatchOutcomes.BelowThreshold, failed.Outcome);
        Assert.Equal("before", failed.RunId);
        Assert.Contains("Broken Box", failed.Error);

        // One server answered and no longer has its match; the other one's stays beside the new one.
        var partly = await RerunAsync(["Good Box", "Broken Box"], Candidates(GoodEndpoint, BrokenEndpoint));
        Assert.Equal(VideoMatchOutcomes.BelowThreshold, partly.Outcome);
        Assert.Equal(2, partly.CandidatesJson.Split("\"endpoint\"").Length - 1);
        Assert.Contains("remote-video-1", partly.CandidatesJson);
        Assert.Contains(BrokenEndpoint, partly.CandidatesJson);
        Assert.Contains("Broken Box", partly.Error);

        // A server that was not asked keeps its match too.
        var other = await RerunAsync(["Good Box"], Candidates(BrokenEndpoint));
        Assert.Contains(BrokenEndpoint, other.CandidatesJson);
        Assert.Null(other.Error);
    }

    [Fact]
    [RequiresPostgres]
    public async Task AMatchAgainstAQuestionedLink_IsNotAppliedByARunThatCannotCheckTheLink()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var run = await RunIdentifyAsync(database, ["Good Box"],
            arrange: (video, _) => video.RemoteIds.Add(new VideoRemoteId { Endpoint = BrokenEndpoint, RemoteId = "linked" }),
            stored: new VideoMatchResult
            {
                RunId = "before",
                Outcome = VideoMatchOutcomes.LinkQuestioned,
                CandidatesJson = System.Text.Json.JsonSerializer.Serialize(
                    new[]
                    {
                        new VideoMatchResultCandidateDto { Endpoint = GoodEndpoint, Id = "remote-video-1", Confidence = 0.97 },
                        new VideoMatchResultCandidateDto { Endpoint = BrokenEndpoint, Id = "linked", Confidence = 0.004 },
                    },
                    System.Text.Json.JsonSerializerOptions.Web),
            });

        Assert.Equal("linked", Assert.Single((await run.LoadVideoAsync()).RemoteIds).RemoteId);
        Assert.Equal(VideoMatchOutcomes.LinkQuestioned, (await run.LoadResultAsync()).Outcome);
    }

    [Theory]
    [RequiresPostgres]
    [InlineData(0.9, false, false)]
    [InlineData(0.05, false, true)]
    [InlineData(0.9, true, false)]
    public async Task AMatchIsNotAppliedWhileOneTheRunDidNotCheckPointsAtAnotherScene(double earlierConfidence, bool appliedBefore, bool applies)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var run = await RunIdentifyAsync(database, ["Good Box"],
            arrange: (video, _) =>
            {
                if (appliedBefore)
                    video.RemoteIds.Add(new VideoRemoteId { Endpoint = BrokenEndpoint, RemoteId = "earlier" });
            },
            stored: new VideoMatchResult
            {
                RunId = "before",
                Outcome = appliedBefore ? VideoMatchOutcomes.Applied : VideoMatchOutcomes.BelowThreshold,
                AppliedSource = appliedBefore ? BrokenEndpoint : null,
                AppliedRemoteId = appliedBefore ? "earlier" : null,
                CandidatesJson = System.Text.Json.JsonSerializer.Serialize(
                    new[] { new VideoMatchResultCandidateDto { Endpoint = BrokenEndpoint, Id = "earlier", Title = "Earlier", Confidence = earlierConfidence } },
                    System.Text.Json.JsonSerializerOptions.Web),
            });

        var linked = (await run.LoadVideoAsync()).RemoteIds.Select(link => link.RemoteId);
        var result = await run.LoadResultAsync();
        if (applies)
        {
            Assert.Contains("remote-video-1", linked);
            Assert.Equal(VideoMatchOutcomes.Applied, result.Outcome);
            return;
        }
        Assert.DoesNotContain("remote-video-1", linked);
        Assert.Equal(VideoMatchOutcomes.BelowThreshold, result.Outcome);
        Assert.Equal("[]", result.RecordsJson);
        Assert.Contains("1 left for you to review because another match points at a different scene", run.Progress.Summary);
        Assert.StartsWith("Researched 1 video: 0 applied, 0 below", run.Progress.Summary);
    }

    [Fact]
    [RequiresPostgres]
    public async Task ACandidateBelowTheRunsThreshold_IsStoredAndNotApplied()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var run = await RunIdentifyAsync(database, ["Good Box"], options => options with { MinConfidence = 99 });

        var video = await run.LoadVideoAsync();
        Assert.Equal("Local Video", video.Title);
        Assert.Empty(video.RemoteIds);
        var result = await run.LoadResultAsync();
        Assert.Equal(VideoMatchOutcomes.BelowThreshold, result.Outcome);
        Assert.Contains("remote-video-1", result.CandidatesJson);
        // Which record applying it later should use, chosen by the run.
        Assert.Contains("\"remoteId\":\"remote-video-1\"", result.RecordsJson);
        Assert.Equal(JobUnitOutcome.Skipped, Assert.Single(run.Progress.Units).Outcome);
        Assert.StartsWith("Researched 1 video: 0 applied, 1 below 99% confidence, 0 with no candidates.", run.Progress.Summary);
    }

    [Fact]
    [RequiresPostgres]
    public async Task ALinkedVideoTheEvidenceSaysIsAnotherScene_IsLeftAsItIsAndStoredForReview()
    {
        // The file is held by two scenes. The video is linked to the one its file name does not name.
        static string Scene(string id, string title, string date) => $$"""
            {
              "id": "{{id}}", "title": "{{title}}", "code": null, "details": null, "director": null, "duration": 120,
              "date": "{{date}}", "urls": [], "images": [], "studio": null, "tags": [], "performers": [],
              "fingerprints": [ { "algorithm": "OSHASH", "hash": "0000000000001a2b", "duration": 120 } ]
            }
            """;
        var linked = Scene("linked-scene", "An Older Release", "2012-05-17");
        var other = Scene("other-scene", "Plenty of Action", "2018-07-19");

        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var run = await RunIdentifyAsync(database, ["Good Box"],
            arrange: (video, file) =>
            {
                file.Basename = "2018-07-19 - Plenty Of Action.mp4";
                file.Path = "/library/2018-07-19 - Plenty Of Action.mp4";
                video.RemoteIds.Add(new VideoRemoteId { Endpoint = GoodEndpoint, RemoteId = "linked-scene" });
            },
            respond: body => body.Contains("FindVideosByVideoFingerprints", StringComparison.Ordinal)
                ? $$"""{ "findVideosByVideoFingerprints": [[{{linked}}, {{other}}]] }"""
                : $$"""{ "findVideo": {{linked}} }""");

        var video = await run.LoadVideoAsync();
        Assert.Equal("Local Video", video.Title);
        Assert.Equal("linked-scene", Assert.Single(video.RemoteIds).RemoteId);

        var result = await run.LoadResultAsync();
        Assert.Equal(VideoMatchOutcomes.LinkQuestioned, result.Outcome);
        Assert.Null(result.AppliedRemoteId);
        // A person decides this one, so no record is named as the one to apply.
        Assert.Null(result.RecordsJson);
        Assert.Contains("\"link-questioned\"", result.CandidatesJson);
        Assert.StartsWith("{\"endpoint\"", result.CandidatesJson.TrimStart('['));
        Assert.Equal(JobUnitOutcome.Skipped, Assert.Single(run.Progress.Units).Outcome);
        Assert.Contains("1 linked to a scene the evidence does not support", run.Progress.Summary);

        // The Videos page lists them by this filter.
        using var scope = run.Provider.CreateScope();
        var repository = new Cove.Data.Repositories.VideoRepository(scope.ServiceProvider.GetRequiredService<CoveContext>());
        async Task<int> CountAsync(string outcome, CriterionModifier modifier = CriterionModifier.Equals)
            => (await repository.FindAsync(
                new VideoFilter { ResearchOutcomeCriterion = new StringCriterion { Value = outcome, Modifier = modifier } },
                new FindFilter { Page = 1, PerPage = 20 }, TestContext.Current.CancellationToken)).TotalCount;
        Assert.Equal(1, await CountAsync(VideoMatchOutcomes.LinkQuestioned));
        Assert.Equal(0, await CountAsync(VideoMatchOutcomes.Applied));
        Assert.Equal(0, await CountAsync(VideoMatchOutcomes.LinkQuestioned, CriterionModifier.NotEquals));
        Assert.Equal(1, await CountAsync(VideoMatchOutcomes.Applied, CriterionModifier.NotEquals));
        Assert.Equal(0, await CountAsync(VideoMatchOutcomes.NoStoredResult));
        Assert.Equal(1, await CountAsync(VideoMatchOutcomes.NoStoredResult, CriterionModifier.NotEquals));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [RequiresPostgres]
    public async Task OverwritingFields_KeepsTheOnesAPersonEdited(bool namesTheStrategies)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        const string remote = """
            { "id": "remote-video-1", "title": "Remote Video", "code": "REMOTE-1", "details": "Remote details", "director": null,
              "duration": 120, "date": null, "urls": [], "images": [], "studio": null, "tags": [], "performers": [],
              "fingerprints": [{ "algorithm": "OSHASH", "hash": "0000000000001a2b", "duration": 120 }] }
            """;
        await using var run = await RunIdentifyAsync(
            database,
            ["Good Box"],
            options => namesTheStrategies
                ? options with { FieldStrategies = new() { ["title"] = "overwrite", ["code"] = "overwrite", ["details"] = "overwrite" } }
                : options,
            arrange: (video, _) =>
            {
                video.Code = "LOCAL-1";
                video.Details = "My own note";
            },
            respond: body => body.Contains("FindVideosByVideoFingerprints", StringComparison.Ordinal)
                ? $$"""{ "findVideosByVideoFingerprints": [[{{remote}}]] }"""
                : $$"""{ "findVideo": {{remote}} }""",
            seed: async (db, video) =>
            {
                var provenance = new FieldProvenanceService(db);
                await provenance.RecordAsync(AffinityHostType.Video, video.Id, "details", "My own note", "user");
                // Replaced since the person typed it, so it is not their value any more.
                await provenance.RecordAsync(AffinityHostType.Video, video.Id, "code", "TYPED-1", "user");
            });

        var video = await run.LoadVideoAsync();
        Assert.Equal("My own note", video.Details);
        Assert.Equal("REMOTE-1", video.Code);
        Assert.Equal("Remote Video", video.Title);
    }

    [Fact]
    public void AScraperApply_KeepsTheFieldsAPersonEdited()
    {
        var dto = IdentifyJobService.BuildScraperIdentifyApplyDto(
            new Video { Title = "Typed", Details = "Scraped before" },
            new IdentifyOptionsDto { FieldStrategies = new() { ["title"] = "overwrite", ["details"] = "overwrite", ["studio"] = "overwrite" } },
            new IdentifyDefaultsConfig(),
            ["title", "studio"]);

        Assert.DoesNotContain("title", dto.ReplaceFields!);
        Assert.Contains("details", dto.ReplaceFields!);
        Assert.Equal("skip", dto.CollectionModes!["studio"]);
    }

    [Fact]
    public void BuildResearchSummary_ListsEachSourceErrorOnceAndCapsTheRest()
    {
        var summary = IdentifyJobService.BuildResearchSummary(
            new IdentifyJobService.ResearchCounts { Total = 6, Threshold = 0.95, Applied = 2, BelowThreshold = 1, NoCandidates = 2, Failed = 1 },
            new Dictionary<string, List<string>>
            {
                ["Box A"] = ["one", "two", "three", "four", "five"],
                ["Box B"] = ["boom"],
            });

        Assert.Equal("Researched 6 videos: 2 applied, 1 below 95% confidence, 2 with no candidates, 1 failed. Source errors: Box A: one | two | three (+2 more); Box B: boom", summary);
    }

    [Fact]
    [RequiresPostgres]
    public async Task AnEditMadeWhileResearchRuns_IsKept()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        const string remote = """
            { "id": "remote-video-1", "title": "Remote Video", "code": "REMOTE-1", "details": "Remote details", "director": null,
              "duration": 120, "date": null, "urls": [], "images": [], "studio": null, "tags": [], "performers": [],
              "fingerprints": [{ "algorithm": "OSHASH", "hash": "0000000000001a2b", "duration": 120 }] }
            """;
        var edited = false;
        await using var run = await RunIdentifyAsync(database, ["Good Box"], respond: body =>
        {
            if (!body.Contains("FindVideosByVideoFingerprints", StringComparison.Ordinal))
                return $$"""{ "findVideo": {{remote}} }""";
            if (!edited)
            {
                edited = true;
                Task.Run(async () =>
                {
                    await using var db = database.CreateContext();
                    var video = await db.Videos.SingleAsync();
                    var before = VideoHandEdits.Capture(video);
                    video.Details = "Typed during Research";
                    await VideoHandEdits.RecordAsync(db, [(before, video)], null, default);
                    await db.SaveChangesAsync();
                }).GetAwaiter().GetResult();
            }
            return $$"""{ "findVideosByVideoFingerprints": [[{{remote}}]] }""";
        });

        await using var check = database.CreateContext();
        var after = await check.Videos.SingleAsync(TestContext.Current.CancellationToken);
        Assert.True(edited);
        Assert.Equal("REMOTE-1", after.Code);
        Assert.Equal("Typed during Research", after.Details);
    }

    private static async Task<IdentifyRun> RunIdentifyAsync(
        CovePostgresDatabase database,
        List<string> sources,
        Func<IdentifyOptionsDto, IdentifyOptionsDto>? configure = null,
        Action<Video, VideoFile>? arrange = null,
        Func<string, string>? respond = null,
        DatabaseOutage? outage = null,
        VideoMatchResult? stored = null,
        Func<CoveContext, Video, Task>? seed = null,
        IdentifyDefaultsConfig? defaults = null)
    {
        var config = new CoveConfiguration
        {
            Scraping = new ScrapingConfig
            {
                MetadataServers =
                [
                    new MetadataServerInstance { Endpoint = BrokenEndpoint, ApiKey = "key", Name = "Broken Box" },
                    new MetadataServerInstance { Endpoint = GoodEndpoint, ApiKey = "key", Name = "Good Box" },
                ],
                IdentifyDefaults = defaults ?? new IdentifyDefaultsConfig(),
            },
        };

        var httpClient = new HttpClient(new TwoServerHandler(respond));
        var services = new ServiceCollection();
        services.AddDbContext<CoveContext>(options =>
        {
            database.Configure(options);
            if (outage != null)
                options.AddInterceptors(outage);
        });
        services.AddScoped(provider =>
        {
            var db = provider.GetRequiredService<CoveContext>();
            return new MetadataServerService(httpClient, config, db, new NullBlobService(), new NullVideoCoverService(),
                new TagProvenanceService(db), NullLogger<MetadataServerService>.Instance);
        });
        var provider = services.BuildServiceProvider();

        int videoId;
        using (var scope = provider.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            var video = new Video { Title = "Local Video" };
            var file = new VideoFile
            {
                Basename = "local-video.mp4",
                Path = "/library/local-video.mp4",
                ParentFolder = new Folder { Path = "/library" },
                Duration = 120,
            };
            file.Fingerprints.Add(new FileFingerprint { Type = "oshash", Value = "1a2b" });
            video.Files.Add(file);
            arrange?.Invoke(video, file);
            db.Videos.Add(video);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            if (seed != null)
            {
                await seed(db, video);
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }
            videoId = video.Id;
            if (stored != null)
            {
                stored.VideoId = videoId;
                db.VideoMatchResults.Add(stored);
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }
        }

        var jobs = new CapturingJobService
        {
            OutageGuard = new DatabaseOutageGuard(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<DatabaseOutageGuard>.Instance)
            {
                WaitInterval = TimeSpan.FromMilliseconds(10),
            },
        };
        var research = new IdentifyJobService(
            jobs, provider.GetRequiredService<IServiceScopeFactory>(), config, new EventBus(),
            NullLogger<IdentifyJobService>.Instance);
        var options = new IdentifyOptionsDto
        {
            VideoIds = [videoId],
            Sources = sources,
            SetCoverImage = false,
        };
        research.Queue(configure?.Invoke(options) ?? options);

        var progress = new RecordingProgress();
        outage?.Begin();
        await jobs.Work!(progress, TestContext.Current.CancellationToken);
        return new IdentifyRun(provider, videoId, progress);
    }

    // The connection dropping as a save commits, which is where a crashing server takes a run.
    private sealed class DatabaseOutage(int failures) : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        private bool _begun;

        public int Remaining { get; private set; } = failures;

        public void Begin() => _begun = true;

        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result,
            CancellationToken cancellationToken = default)
        {
            if (_begun && Remaining > 0)
            {
                Remaining--;
                throw new NpgsqlException("Exception while reading from stream", new EndOfStreamException());
            }

            return base.SavingChangesAsync(eventData, result, cancellationToken);
        }
    }

    private sealed record IdentifyRun(ServiceProvider Provider, int VideoId, RecordingProgress Progress) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => Provider.DisposeAsync();

        public async Task<Video> LoadVideoAsync()
        {
            using var scope = Provider.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<CoveContext>().Videos
                .Include(video => video.RemoteIds)
                .SingleAsync(video => video.Id == VideoId, TestContext.Current.CancellationToken);
        }

        public async Task<VideoMatchResult> LoadResultAsync()
        {
            using var scope = Provider.CreateScope();
            return await scope.ServiceProvider.GetRequiredService<CoveContext>().VideoMatchResults
                .SingleAsync(result => result.VideoId == VideoId, TestContext.Current.CancellationToken);
        }
    }

    private sealed class TwoServerHandler(Func<string, string>? respond = null) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            if (request.RequestUri?.Host == "broken.example")
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent("<!DOCTYPE html><html><body>Not here</body></html>", Encoding.UTF8, "text/html"),
                };
            }

            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            var data = respond?.Invoke(body) ?? (body.Contains("FindVideosByVideoFingerprints", StringComparison.Ordinal)
                ? $$"""{ "findVideosByVideoFingerprints": [[{{RemoteVideoJson}}]] }"""
                : $$"""{ "findVideo": {{RemoteVideoJson}} }""");
            return new HttpResponseMessage(HttpStatusCode.OK)
            {
                Content = new StringContent($$"""{ "data": {{data}} }""", Encoding.UTF8, "application/json"),
            };
        }
    }

    private const string RemoteVideoJson = """
        {
          "id": "remote-video-1",
          "title": "Remote Video",
          "code": null,
          "details": null,
          "director": null,
          "duration": 120,
          "date": null,
          "urls": [],
          "images": [],
          "studio": null,
          "tags": [],
          "performers": [],
          "fingerprints": [
            { "algorithm": "OSHASH", "hash": "0000000000001a2b", "duration": 120 }
          ]
        }
        """;

    private sealed class RecordingProgress : IJobProgress
    {
        public List<RecordingUnit> Units { get; } = [];
        public string? Summary { get; private set; }

        public void Report(double progress, string? subTask = null)
        {
        }

        public void SetSummary(string summary) => Summary = summary;

        public IJobUnit StartUnit(string unitId, string? label = null)
        {
            var unit = new RecordingUnit();
            Units.Add(unit);
            return unit;
        }
    }

    private sealed class RecordingUnit : IJobUnit
    {
        public JobUnitOutcome? Outcome { get; private set; }
        public string? Message { get; private set; }

        public void Report(double progress, string? message = null)
        {
        }

        public void Complete(JobUnitOutcome outcome, string? message = null)
        {
            Outcome ??= outcome;
            Message ??= message;
        }

        public void Dispose()
        {
        }
    }

    private sealed class CapturingJobService : IJobService
    {
        public Func<IJobProgress, CancellationToken, Task>? Work { get; private set; }
        public IJobOutageGuard? OutageGuard { get; init; }
        public string Enqueue(string type, string description, Func<IJobProgress, CancellationToken, Task> work, bool exclusive = true)
        {
            Work = work;
            return "identify-test";
        }
        public bool Cancel(string jobId) => false;
        public bool ReorderQueued(string jobId, string? beforeJobId) => false;
        public JobInfo? GetJob(string jobId) => null;
        public IReadOnlyList<JobInfo> GetAllJobs() => [];
        public IReadOnlyList<JobInfo> GetJobHistory() => [];
    }

    private sealed class NullBlobService : IBlobService
    {
        public Task<string> StoreBlobAsync(Stream data, string contentType, CancellationToken ct = default)
            => Task.FromResult("blob-fixture");

        public Task<(Stream Stream, string ContentType)?> GetBlobAsync(string blobId, CancellationToken ct = default)
            => Task.FromResult<(Stream Stream, string ContentType)?>(null);

        public Task DeleteBlobAsync(string blobId, CancellationToken ct = default)
            => Task.CompletedTask;
    }

    private sealed class NullVideoCoverService : IVideoCoverService
    {
        public Task<bool> TryApplyRemoteCoverAsync(Video video, string? imageUrl, CancellationToken ct = default)
            => Task.FromResult(true);

        public Task<FetchedImage?> TryFetchImageAsync(string? imageUrl, CancellationToken ct = default)
            => Task.FromResult<FetchedImage?>(null);
    }
}
