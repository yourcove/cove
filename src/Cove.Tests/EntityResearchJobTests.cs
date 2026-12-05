using JobInfo = Cove.Core.Interfaces.JobInfo;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Cove.Api.Services;
using Cove.Api.Services.Matching;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Events;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Npgsql;

namespace Cove.Tests;

// Runs the Research job for performers, studios and tags end to end against fake metadata servers,
// the way IdentifyJobTests does for videos.
public sealed partial class EntityResearchJobTests
{
    private const string BrokenEndpoint = "https://broken.example/graphql";
    private const string OneEndpoint = "https://one.example/graphql";
    private const string TwoEndpoint = "https://two.example/graphql";
    // Its tag test teaches the service that this server has no tag search, which the service
    // remembers for the life of the process; no other test asks it for tags.
    private const string NoTagSearchEndpoint = "https://plain.example/graphql";

    [Fact]
    [RequiresPostgres]
    public async Task APerformerWhoseFullNameHasOneRecord_IsLinkedAndFilledIn()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var harness = Harness.Create(database, request => request.Name switch
        {
            "SearchPerformer" => $$"""{ "searchPerformer": [{{PerformerJson("p1", "Jane Example")}}] }""",
            "FindPerformerByID" => $$"""{ "findPerformer": {{PerformerJson(request.Id!, "Jane Example")}} }""",
            _ => throw new InvalidOperationException($"Unexpected query {request.Name}"),
        });
        var id = await harness.AddAsync(new Performer { Name = "jane example" });

        var progress = await harness.RunAsync(PerformerResearchAdapter.Instance, [id], ["One"]);

        var performer = await harness.LoadAsync(db => db.Performers.Include(item => item.RemoteIds).SingleAsync(item => item.Id == id));
        var link = Assert.Single(performer.RemoteIds);
        Assert.Equal(OneEndpoint, link.Endpoint);
        Assert.Equal("p1", link.RemoteId);
        Assert.Equal("Jane Example", performer.Name);
        Assert.Equal(Cove.Core.Enums.GenderEnum.Female, performer.Gender);

        var result = await harness.LoadAsync(db => db.EntityMatchResults.SingleAsync(item => item.PerformerId == id));
        Assert.Equal(VideoMatchOutcomes.Applied, result.Outcome);
        Assert.Equal(OneEndpoint, result.AppliedSource);
        Assert.Equal("p1", result.AppliedRemoteId);
        Assert.Equal(0.95, result.Threshold);
        Assert.True(result.BestConfidence >= 0.95);
        Assert.Contains("\"name\"", result.CandidatesJson);
        Assert.Equal(JobUnitOutcome.Succeeded, Assert.Single(progress.Units).Outcome);
        Assert.Equal("Researched 1 performer: 1 applied, 0 below 95% confidence, 0 with no candidates.", progress.Summary);
    }

    [Fact]
    [RequiresPostgres]
    public async Task TwoRecordsOfOneName_AreStoredForReviewAndNothingIsApplied()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var harness = Harness.Create(database, request => request.Name switch
        {
            "SearchPerformer" => $$"""{ "searchPerformer": [{{PerformerJson("p1", "Jane Example")}}, {{PerformerJson("p2", "Jane Example")}}] }""",
            _ => throw new InvalidOperationException($"Unexpected query {request.Name}"),
        });
        var id = await harness.AddAsync(new Performer { Name = "Jane Example" });

        var progress = await harness.RunAsync(PerformerResearchAdapter.Instance, [id], ["One"]);

        Assert.Empty(await harness.LoadAsync(db => db.Set<PerformerRemoteId>().Where(item => item.PerformerId == id).ToListAsync()));
        var result = await harness.LoadAsync(db => db.EntityMatchResults.SingleAsync(item => item.PerformerId == id));
        Assert.Equal(VideoMatchOutcomes.BelowThreshold, result.Outcome);
        Assert.Null(result.AppliedRemoteId);
        Assert.Contains("\"p1\"", result.CandidatesJson);
        Assert.Contains("\"p2\"", result.CandidatesJson);
        Assert.Contains("\"rival\"", result.CandidatesJson);
        Assert.Equal(JobUnitOutcome.Skipped, Assert.Single(progress.Units).Outcome);
        Assert.Equal("Researched 1 performer: 0 applied, 1 below 95% confidence, 0 with no candidates.", progress.Summary);

        // The Performers page lists them by this filter.
        using var scope = harness.Provider.CreateScope();
        var repository = new PerformerRepository(scope.ServiceProvider.GetRequiredService<CoveContext>());
        async Task<int> CountAsync(string outcome, CriterionModifier modifier = CriterionModifier.Equals)
            => (await repository.FindAsync(
                new PerformerFilter { ResearchOutcomeCriterion = new StringCriterion { Value = outcome, Modifier = modifier } },
                new FindFilter { Page = 1, PerPage = 20 }, TestContext.Current.CancellationToken)).TotalCount;
        Assert.Equal(1, await CountAsync(VideoMatchOutcomes.BelowThreshold));
        Assert.Equal(0, await CountAsync(VideoMatchOutcomes.Applied));
        Assert.Equal(0, await CountAsync(VideoMatchOutcomes.BelowThreshold, CriterionModifier.NotEquals));
        Assert.Equal(1, await CountAsync(VideoMatchOutcomes.Applied, CriterionModifier.NotEquals));
    }

    [Fact]
    [RequiresPostgres]
    public async Task TheLinkedVideos_SettleWhichOfTwoRecordsThePerformerIs()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var harness = Harness.Create(database, request => request.Name switch
        {
            "SearchPerformer" => $$"""{ "searchPerformer": [{{PerformerJson("wrong", "Jane Example")}}, {{PerformerJson("right", "Jane Example")}}] }""",
            "FindPerformerByID" => $$"""{ "findPerformer": {{PerformerJson(request.Id!, "Jane Example")}} }""",
            "FindVideoByID" => $$"""{ "findVideo": {{SceneJson(request.Id!, PerformerJson("right", "Jane Example"))}} }""",
            _ => throw new InvalidOperationException($"Unexpected query {request.Name}"),
        });
        var performer = new Performer { Name = "Jane Example" };
        var video = new Video { Title = "A linked video" };
        video.RemoteIds.Add(new VideoRemoteId { Endpoint = OneEndpoint, RemoteId = "scene-1" });
        video.VideoPerformers.Add(new VideoPerformer { Performer = performer });
        var id = await harness.AddAsync(performer, video);

        var progress = await harness.RunAsync(PerformerResearchAdapter.Instance, [id], ["One"]);

        Assert.Equal("right", (await harness.LoadAsync(db => db.Set<PerformerRemoteId>().SingleAsync(item => item.PerformerId == id))).RemoteId);
        var result = await harness.LoadAsync(db => db.EntityMatchResults.SingleAsync(item => item.PerformerId == id));
        Assert.Equal(VideoMatchOutcomes.Applied, result.Outcome);
        Assert.Contains("\"linked-scenes\"", result.CandidatesJson);
        Assert.StartsWith("Researched 1 performer: 1 applied", progress.Summary);
    }

    [Fact]
    [RequiresPostgres]
    public async Task OneServerFailing_StillAsksTheNextAndReportsTheError()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var harness = Harness.Create(database, request => request.Name switch
        {
            "SearchPerformer" => $$"""{ "searchPerformer": [{{PerformerJson("p1", "Jane Example")}}] }""",
            "FindPerformerByID" => $$"""{ "findPerformer": {{PerformerJson(request.Id!, "Jane Example")}} }""",
            _ => throw new InvalidOperationException($"Unexpected query {request.Name}"),
        });
        var id = await harness.AddAsync(new Performer { Name = "Jane Example" });

        var progress = await harness.RunAsync(PerformerResearchAdapter.Instance, [id], ["Broken Box", "One"]);

        Assert.Equal(OneEndpoint, (await harness.LoadAsync(db => db.Set<PerformerRemoteId>().SingleAsync(item => item.PerformerId == id))).Endpoint);
        Assert.StartsWith("Researched 1 performer: 1 applied, 0 below 95% confidence, 0 with no candidates.", progress.Summary);
        Assert.Contains($"Source errors: Broken Box: Invalid endpoint: {BrokenEndpoint} returned an HTML page (HTTP 404 Not Found)", progress.Summary);
    }

    [Fact]
    [RequiresPostgres]
    public async Task EveryServerFailing_IsAFailureAndNotAPerformerWithNoMatch()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var harness = Harness.Create(database, request => throw new InvalidOperationException($"Unexpected query {request.Name}"));
        var id = await harness.AddAsync(new Performer { Name = "Jane Example" });

        var progress = await harness.RunAsync(PerformerResearchAdapter.Instance, [id], ["Broken Box"]);

        var unit = Assert.Single(progress.Units);
        Assert.Equal(JobUnitOutcome.Failed, unit.Outcome);
        Assert.Contains("Jane Example: Broken Box: Invalid endpoint", unit.Message);
        var result = await harness.LoadAsync(db => db.EntityMatchResults.SingleAsync(item => item.PerformerId == id));
        Assert.Equal(VideoMatchOutcomes.Failed, result.Outcome);
        Assert.Contains("Broken Box: Invalid endpoint", result.Error);
        Assert.StartsWith("Researched 1 performer: 0 applied, 0 below 95% confidence, 0 with no candidates, 1 failed.", progress.Summary);
    }

    [Fact]
    [RequiresPostgres]
    public async Task TheSamePerformerOnTwoServers_TakesItsFieldsFromTheFirstAndLinksBoth()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var harness = Harness.Create(database, request => (request.Host, request.Name) switch
        {
            ("one.example", "SearchPerformer") => $$"""{ "searchPerformer": [{{PerformerJson("one-1", "Jane Example", country: null)}}] }""",
            ("two.example", "SearchPerformer") => $$"""{ "searchPerformer": [{{PerformerJson("two-1", "Jane Example", disambiguation: "from two", height: 180)}}] }""",
            ("one.example", "FindPerformerByID") => $$"""{ "findPerformer": {{PerformerJson("one-1", "Jane Example", height: null)}} }""",
            ("two.example", "FindPerformerByID") => $$"""{ "findPerformer": {{PerformerJson("two-1", "Jane Example", disambiguation: "from two", height: 180)}} }""",
            _ => throw new InvalidOperationException($"Unexpected query {request.Name} to {request.Host}"),
        });
        var id = await harness.AddAsync(new Performer { Name = "Jane Example" });

        var progress = await harness.RunAsync(PerformerResearchAdapter.Instance, [id], ["One", "Two"]);

        var performer = await harness.LoadAsync(db => db.Performers.Include(item => item.RemoteIds).SingleAsync(item => item.Id == id));
        Assert.Equal(["one-1", "two-1"], performer.RemoteIds.OrderBy(item => item.Endpoint).Select(item => item.RemoteId));
        // The identity is the first server's; the second fills in what the first left empty.
        Assert.True(string.IsNullOrEmpty(performer.Disambiguation));
        Assert.Equal(180, performer.HeightCm);
        var result = await harness.LoadAsync(db => db.EntityMatchResults.SingleAsync(item => item.PerformerId == id));
        Assert.Equal(OneEndpoint, result.AppliedSource);
        Assert.Equal("Researched 1 performer: 1 applied, 0 below 95% confidence, 0 with no candidates.", progress.Summary);
    }

    [Fact]
    [RequiresPostgres]
    public async Task APerformerLinkedToEverySelectedServer_IsLeftAloneUnlessARefreshIsAsked()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var harness = Harness.Create(database, request => request.Name switch
        {
            "FindPerformerByID" => $$"""{ "findPerformer": {{PerformerJson(request.Id!, "Jane Renamed")}} }""",
            _ => throw new InvalidOperationException($"Unexpected query {request.Name}"),
        });
        var performer = new Performer { Name = "Jane Example" };
        performer.RemoteIds.Add(new PerformerRemoteId { Endpoint = OneEndpoint, RemoteId = "p1" });
        var id = await harness.AddAsync(performer);

        var skipped = await harness.RunAsync(PerformerResearchAdapter.Instance, [id], ["One"]);

        Assert.Equal("Researched 1 performer: 0 applied, 0 below 95% confidence, 0 with no candidates, 1 already linked.", skipped.Summary);
        Assert.Equal(JobUnitOutcome.Skipped, Assert.Single(skipped.Units).Outcome);
        Assert.Empty(await harness.LoadAsync(db => db.EntityMatchResults.ToListAsync()));
        Assert.Equal("Jane Example", (await harness.LoadAsync(db => db.Performers.SingleAsync(item => item.Id == id))).Name);

        var refreshed = await harness.RunAsync(PerformerResearchAdapter.Instance, [id], ["One"], refreshLinked: true);

        Assert.Equal("Researched 1 performer: 1 applied, 0 below 95% confidence, 0 with no candidates.", refreshed.Summary);
        Assert.Equal("Jane Renamed", (await harness.LoadAsync(db => db.Performers.SingleAsync(item => item.Id == id))).Name);
        Assert.Contains("\"linked\"", (await harness.LoadAsync(db => db.EntityMatchResults.SingleAsync(item => item.PerformerId == id))).CandidatesJson);
    }

    [Fact]
    [RequiresPostgres]
    public async Task ARecordMarkedNotAMatch_IsNeverApplied()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var harness = Harness.Create(database, request => request.Name switch
        {
            "SearchPerformer" => $$"""{ "searchPerformer": [{{PerformerJson("p1", "Jane Example")}}] }""",
            _ => throw new InvalidOperationException($"Unexpected query {request.Name}"),
        });
        var performer = new Performer { Name = "Jane Example" };
        var id = await harness.AddAsync(performer, new EntityMatchRejection { Performer = performer, Endpoint = OneEndpoint, RemoteId = "p1" });

        var progress = await harness.RunAsync(PerformerResearchAdapter.Instance, [id], ["One"]);

        Assert.Empty(await harness.LoadAsync(db => db.Set<PerformerRemoteId>().ToListAsync()));
        var result = await harness.LoadAsync(db => db.EntityMatchResults.SingleAsync(item => item.PerformerId == id));
        Assert.Equal(VideoMatchOutcomes.NoCandidates, result.Outcome);
        Assert.Equal("[]", result.CandidatesJson);
        Assert.Equal("Researched 1 performer: 0 applied, 0 below 95% confidence, 1 with no candidates.", progress.Summary);
    }

    [Fact]
    [RequiresPostgres]
    public async Task ARecordTheServerDeleted_IsNotApplied()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var harness = Harness.Create(database, request => request.Name switch
        {
            "SearchPerformer" => $$"""{ "searchPerformer": [{{PerformerJson("p1", "Jane Example", deleted: true)}}] }""",
            _ => throw new InvalidOperationException($"Unexpected query {request.Name}"),
        });
        var id = await harness.AddAsync(new Performer { Name = "Jane Example" });

        var progress = await harness.RunAsync(PerformerResearchAdapter.Instance, [id], ["One"], minConfidence: 40);

        Assert.Empty(await harness.LoadAsync(db => db.Set<PerformerRemoteId>().ToListAsync()));
        Assert.Equal("Researched 1 performer: 0 applied, 1 below 40% confidence, 0 with no candidates.", progress.Summary);
    }

    [Fact]
    [RequiresPostgres]
    public async Task TheDatabaseDroppingOutMidPerformer_IsWaitedForAndThePerformerResearchedAgain()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var outage = new DatabaseOutage(failures: 2);
        await using var harness = Harness.Create(database, request => request.Name switch
        {
            "SearchPerformer" => $$"""{ "searchPerformer": [{{PerformerJson("p1", "Jane Example")}}] }""",
            "FindPerformerByID" => $$"""{ "findPerformer": {{PerformerJson(request.Id!, "Jane Example")}} }""",
            _ => throw new InvalidOperationException($"Unexpected query {request.Name}"),
        }, outage);
        var id = await harness.AddAsync(new Performer { Name = "Jane Example" });

        outage.Begin();
        var progress = await harness.RunAsync(PerformerResearchAdapter.Instance, [id], ["One"]);

        Assert.Equal(0, outage.Remaining);
        Assert.Equal("p1", (await harness.LoadAsync(db => db.Set<PerformerRemoteId>().SingleAsync(item => item.PerformerId == id))).RemoteId);
        Assert.Equal(VideoMatchOutcomes.Applied, (await harness.LoadAsync(db => db.EntityMatchResults.SingleAsync(item => item.PerformerId == id))).Outcome);
        Assert.Equal(JobUnitOutcome.Succeeded, Assert.Single(progress.Units).Outcome);
    }

    [Fact]
    [RequiresPostgres]
    public async Task AStudioFoundOnlyByItsExactName_IsLinkedWithItsParent()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var harness = Harness.Create(database, request => request.Name switch
        {
            // The search ranks by likeness and leaves the studio of exactly this name out.
            "SearchStudio" => $$"""{ "searchStudio": [{{StudioJson("s9", "Example Filmworks")}}] }""",
            "FindStudio" when request.Id == "network" => $$"""{ "findStudio": {{StudioJson("network", "Example Network")}} }""",
            "FindStudio" => $$"""{ "findStudio": {{StudioJson("s1", "Example Films", "network", "Example Network")}} }""",
            _ => throw new InvalidOperationException($"Unexpected query {request.Name}"),
        });
        var id = await harness.AddAsync(new Studio { Name = "Example Films" });

        var progress = await harness.RunAsync(StudioResearchAdapter.Instance, [id], ["One"]);

        var studio = await harness.LoadAsync(db => db.Studios.Include(item => item.RemoteIds).Include(item => item.Parent).SingleAsync(item => item.Id == id));
        Assert.Equal("s1", Assert.Single(studio.RemoteIds).RemoteId);
        Assert.Equal("Example Network", studio.Parent?.Name);
        var result = await harness.LoadAsync(db => db.EntityMatchResults.SingleAsync(item => item.StudioId == id));
        Assert.Equal(VideoMatchOutcomes.Applied, result.Outcome);
        Assert.Contains("\"s9\"", result.CandidatesJson);
        Assert.Equal("Researched 1 studio: 1 applied, 0 below 95% confidence, 0 with no candidates.", progress.Summary);

        using var scope = harness.Provider.CreateScope();
        var found = await new StudioRepository(scope.ServiceProvider.GetRequiredService<CoveContext>()).FindAsync(
            new StudioFilter { ResearchOutcomeCriterion = new StringCriterion { Value = VideoMatchOutcomes.Applied } },
            new FindFilter { Page = 1, PerPage = 20 }, TestContext.Current.CancellationToken);
        Assert.Equal(id, Assert.Single(found.Items).Id);
    }

    [Fact]
    [RequiresPostgres]
    public async Task AStudioNoServerKnows_HasNoCandidates()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var harness = Harness.Create(database, request => request.Name switch
        {
            "SearchStudio" => """{ "searchStudio": [] }""",
            "FindStudio" => """{ "findStudio": null }""",
            _ => throw new InvalidOperationException($"Unexpected query {request.Name}"),
        });
        var id = await harness.AddAsync(new Studio { Name = "Example Films" });

        var progress = await harness.RunAsync(StudioResearchAdapter.Instance, [id], ["One"]);

        Assert.Equal(VideoMatchOutcomes.NoCandidates, (await harness.LoadAsync(db => db.EntityMatchResults.SingleAsync(item => item.StudioId == id))).Outcome);
        Assert.Equal(JobUnitOutcome.Skipped, Assert.Single(progress.Units).Outcome);
        Assert.Equal("Researched 1 studio: 0 applied, 0 below 95% confidence, 1 with no candidates.", progress.Summary);
    }

    [Fact]
    [RequiresPostgres]
    public async Task ATagTheServersSearchFinds_IsLinkedAndDescribed()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var harness = Harness.Create(database, request => request.Name switch
        {
            "FindTag" when request.Id == null => """{ "findTag": null }""",
            "FindTag" => $$"""{ "findTag": {{TagJson("t1", "Outdoor")}} }""",
            "SearchTag" => $$"""{ "searchTag": [{{TagJson("t1", "Outdoor")}}, {{TagJson("t2", "Outdoor Pool")}}] }""",
            _ => throw new InvalidOperationException($"Unexpected query {request.Name}"),
        });
        var first = await harness.AddAsync(new Tag { Name = "outdoor" });
        var second = await harness.AddAsync(new Tag { Name = "Something Else" });

        var progress = await harness.RunAsync(TagResearchAdapter.Instance, [first, second], ["One"]);

        var tag = await harness.LoadAsync(db => db.Tags.Include(item => item.RemoteIds).SingleAsync(item => item.Id == first));
        Assert.Equal("t1", Assert.Single(tag.RemoteIds).RemoteId);
        Assert.Equal("About Outdoor", tag.Description);
        Assert.Equal(VideoMatchOutcomes.Applied, (await harness.LoadAsync(db => db.EntityMatchResults.SingleAsync(item => item.TagId == first))).Outcome);
        // The search answered for the other tag too, with nothing of its name.
        Assert.Equal(VideoMatchOutcomes.BelowThreshold, (await harness.LoadAsync(db => db.EntityMatchResults.SingleAsync(item => item.TagId == second))).Outcome);
        Assert.Equal("Researched 2 tags: 1 applied, 1 below 95% confidence, 0 with no candidates.", progress.Summary);

        using var scope = harness.Provider.CreateScope();
        var found = await new TagRepository(scope.ServiceProvider.GetRequiredService<CoveContext>()).FindAsync(
            new TagFilter { ResearchOutcomeCriterion = new StringCriterion { Value = VideoMatchOutcomes.BelowThreshold } },
            new FindFilter { Page = 1, PerPage = 20 }, TestContext.Current.CancellationToken);
        Assert.Equal(second, Assert.Single(found.Items).Id);
    }

    [Fact]
    [RequiresPostgres]
    public async Task OneServerAskedUnderTwoSpellings_GivesEachRecordOnce()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var harness = Harness.Create(database, request => request.Name switch
        {
            "FindTag" => $$"""{ "findTag": {{TagJson("t1", "Outdoor")}} }""",
            "SearchTag" => $$"""{ "searchTag": [{{TagJson("t1", "Outdoor")}}] }""",
            _ => throw new InvalidOperationException($"Unexpected query {request.Name}"),
        });
        var id = await harness.AddAsync(new Tag { Name = "Outdoor" });

        using var scope = harness.Provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
        var research = new EntityResearch<Tag, MetadataServerTagMatchDto>(
            db, scope.ServiceProvider.GetRequiredService<MetadataServerService>(), TagResearchAdapter.Instance);
        var tag = await db.Tags.Include(item => item.RemoteIds).SingleAsync(item => item.Id == id, TestContext.Current.CancellationToken);

        // A preview is handed endpoints as they were typed; two that are one configured server must not
        // make the record its own rival, or fail the request on the repeated key.
        var findings = await research.FindAsync(tag, [OneEndpoint, OneEndpoint.ToUpperInvariant()], null, 0.95, TestContext.Current.CancellationToken);

        var only = Assert.Single(findings.Scored);
        Assert.Equal("t1", only.Match.Id);
        Assert.True(only.Scored.Confidence >= 0.95, $"Confidence was {only.Scored.Confidence}");
    }

    [Fact]
    [RequiresPostgres]
    public async Task AServerWithoutATagSearch_IsAskedForTheExactNameAndThatIsNotAnError()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var searches = 0;
        await using var harness = Harness.Create(database, request =>
        {
            switch (request.Name)
            {
                case "FindTag":
                    return $$"""{ "findTag": {{TagJson("t1", "Outdoor")}} }""";
                case "SearchTag":
                    searches++;
                    return GraphQlError("Cannot query field \"searchTag\" on type \"Query\".");
                default:
                    throw new InvalidOperationException($"Unexpected query {request.Name}");
            }
        });
        var first = await harness.AddAsync(new Tag { Name = "Outdoor" });
        var second = await harness.AddAsync(new Tag { Name = "Outdoor " + Guid.NewGuid().ToString("N") });

        var progress = await harness.RunAsync(TagResearchAdapter.Instance, [first, second], ["Plain"]);

        Assert.Equal("t1", (await harness.LoadAsync(db => db.Set<TagRemoteId>().SingleAsync(item => item.TagId == first))).RemoteId);
        // Asked once; after that the server is known to have no tag search.
        Assert.Equal(1, searches);
        Assert.DoesNotContain("Source errors", progress.Summary);
        Assert.StartsWith("Researched 2 tags: 1 applied", progress.Summary);
    }

    [Fact]
    public void ASourceThatIsNotConfigured_IsRefusedBeforeAnythingIsQueued()
    {
        using var provider = new ServiceCollection().BuildServiceProvider();
        var service = new EntityResearchJobService(
            new CapturingJobService(), provider.GetRequiredService<IServiceScopeFactory>(), Configuration(), new EventBus(),
            NullLogger<EntityResearchJobService>.Instance);

        Assert.Throws<ArgumentException>(() => service.BuildOptions(["Nowhere"], null, null, false, null, true));
        var options = service.BuildOptions(["two", OneEndpoint + "/", "Two"], null, null, false, null, true);
        Assert.Equal([TwoEndpoint, OneEndpoint], options.Endpoints);
        Assert.Equal(0.95, options.Threshold);
        Assert.Equal(4, service.BuildOptions(null, null, 80, false, null, true).Endpoints.Count);
        Assert.Equal(0.8, service.BuildOptions(null, OneEndpoint, 80, false, null, true).Threshold);
        Assert.Equal([OneEndpoint], service.BuildOptions(null, OneEndpoint, 80, false, null, true).Endpoints);
    }

    [Fact]
    public void BuildSummary_NamesTheTypeAndListsEachSourceErrorOnce()
    {
        var summary = EntityResearchJobService.BuildSummary(
            new EntityResearchJobService.EntityResearchCounts { Total = 7, Threshold = 0.9, Kind = "studio", Plural = "studios", Applied = 2, BelowThreshold = 1, NoCandidates = 2, AlreadyLinked = 1, Failed = 1 },
            new Dictionary<string, List<string>>
            {
                ["Box A"] = ["one", "two", "three", "four", "five"],
                ["Box B"] = ["boom"],
            });

        Assert.Equal("Researched 7 studios: 2 applied, 1 below 90% confidence, 2 with no candidates, 1 already linked, 1 failed. Source errors: Box A: one | two | three (+2 more); Box B: boom", summary);
    }

    private static string PerformerJson(string id, string name, string? disambiguation = null, bool deleted = false, string? country = null, int? height = 170)
        => $$"""
            {
              "id": {{JsonSerializer.Serialize(id)}}, "name": {{JsonSerializer.Serialize(name)}}, "disambiguation": {{JsonSerializer.Serialize(disambiguation)}},
              "aliases": [], "gender": "FEMALE", "deleted": {{(deleted ? "true" : "false")}}, "merged_into_id": null, "urls": [], "images": [],
              "birth_date": null, "death_date": null, "ethnicity": null, "country": {{JsonSerializer.Serialize(country)}},
              "eye_color": null, "hair_color": null, "height": {{JsonSerializer.Serialize(height)}}, "measurements": null, "breast_type": null,
              "career_start_year": null, "career_end_year": null, "tattoos": [], "piercings": []
            }
            """;

    private static string StudioJson(string id, string name, string? parentId = null, string? parentName = null)
        => $$"""
            {
              "id": {{JsonSerializer.Serialize(id)}}, "name": {{JsonSerializer.Serialize(name)}}, "aliases": [], "urls": [], "images": [],
              "parent": {{(parentId == null ? "null" : JsonSerializer.Serialize(new { id = parentId, name = parentName }))}}
            }
            """;

    private static string TagJson(string id, string name)
        => $$"""{ "id": {{JsonSerializer.Serialize(id)}}, "name": {{JsonSerializer.Serialize(name)}}, "description": {{JsonSerializer.Serialize("About " + name)}}, "aliases": [] }""";

    private static string SceneJson(string id, params string[] performers)
        => $$"""
            {
              "id": {{JsonSerializer.Serialize(id)}}, "title": "A scene", "code": null, "details": null, "director": null, "duration": 120,
              "date": null, "urls": [], "images": [], "studio": null, "tags": [], "fingerprints": [],
              "performers": [{{string.Join(", ", performers.Select(performer => $$"""{ "performer": {{performer}} }"""))}}]
            }
            """;

    private const string ErrorPrefix = "errors:";

    private static string GraphQlError(string message) => ErrorPrefix + message;

    private static CoveConfiguration Configuration() => new()
    {
        Scraping = new ScrapingConfig
        {
            MetadataServers =
            [
                new MetadataServerInstance { Endpoint = BrokenEndpoint, ApiKey = "key", Name = "Broken Box" },
                new MetadataServerInstance { Endpoint = OneEndpoint, ApiKey = "key", Name = "One" },
                new MetadataServerInstance { Endpoint = TwoEndpoint, ApiKey = "key", Name = "Two" },
                new MetadataServerInstance { Endpoint = NoTagSearchEndpoint, ApiKey = "key", Name = "Plain" },
            ],
        },
    };

    /// <summary>One GraphQL request as a fake server sees it.</summary>
    private sealed record ServerRequest(string Host, string Name, string? Id, string? Term);

    private sealed class Harness(ServiceProvider provider, CoveConfiguration config) : IAsyncDisposable
    {
        public ServiceProvider Provider => provider;

        public static Harness Create(CovePostgresDatabase database, Func<ServerRequest, string> respond, DatabaseOutage? outage = null)
        {
            var config = Configuration();
            var httpClient = new HttpClient(new FakeServers(respond));
            var services = new ServiceCollection();
            services.AddDbContext<CoveContext>(options =>
            {
                database.Configure(options);
                if (outage != null)
                    options.AddInterceptors(outage);
            });
            services.AddScoped(scoped =>
            {
                var db = scoped.GetRequiredService<CoveContext>();
                return new MetadataServerService(httpClient, config, db, new NullBlobService(), new NullVideoCoverService(),
                    new TagProvenanceService(db), NullLogger<MetadataServerService>.Instance);
            });
            return new Harness(services.BuildServiceProvider(), config);
        }

        /// <summary>Saves the entities and returns the id of the first.</summary>
        public async Task<int> AddAsync(object first, params object[] others)
        {
            using var scope = provider.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            db.Add(first);
            db.AddRange(others);
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            return (int)db.Entry(first).Property("Id").CurrentValue!;
        }

        public async Task<T> LoadAsync<T>(Func<CoveContext, Task<T>> read)
        {
            using var scope = provider.CreateScope();
            return await read(scope.ServiceProvider.GetRequiredService<CoveContext>());
        }

        public async Task<RecordingProgress> RunAsync<TEntity, TMatch>(
            EntityResearchAdapter<TEntity, TMatch> adapter,
            IReadOnlyList<int> ids,
            List<string> sources,
            int? minConfidence = null,
            bool refreshLinked = false)
            where TEntity : class
        {
            var jobs = new CapturingJobService
            {
                OutageGuard = new DatabaseOutageGuard(provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<DatabaseOutageGuard>.Instance)
                {
                    WaitInterval = TimeSpan.FromMilliseconds(10),
                },
            };
            var service = new EntityResearchJobService(
                jobs, provider.GetRequiredService<IServiceScopeFactory>(), config, new EventBus(),
                NullLogger<EntityResearchJobService>.Instance);
            var queued = service.Queue(adapter, ids, service.BuildOptions(sources, null, minConfidence, refreshLinked, null, true));
            Assert.Equal("research-test", queued.JobId);
            Assert.Equal($"metadata-server:{adapter.Plural}", jobs.Type);

            var progress = new RecordingProgress();
            await jobs.Work!(progress, TestContext.Current.CancellationToken);
            // Shown with a failing test, where the summary says what the run made of each server.
            TestContext.Current.TestOutputHelper?.WriteLine(progress.Summary ?? "(no summary)");
            return progress;
        }

        public ValueTask DisposeAsync() => provider.DisposeAsync();
    }

    [GeneratedRegex(@"query\s+(\w+)")]
    private static partial Regex QueryName();

    private sealed class FakeServers(Func<ServerRequest, string> respond) : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var host = request.RequestUri!.Host;
            if (host == "broken.example")
            {
                return new HttpResponseMessage(HttpStatusCode.NotFound)
                {
                    Content = new StringContent("<!DOCTYPE html><html><body>Not here</body></html>", Encoding.UTF8, "text/html"),
                };
            }

            // The service writes "Query" and "Variables", and leaves a null variable out.
            using var body = JsonDocument.Parse(await request.Content!.ReadAsStringAsync(cancellationToken));
            static JsonElement? Property(JsonElement element, string name)
            {
                if (element.ValueKind != JsonValueKind.Object)
                    return null;
                foreach (var property in element.EnumerateObject())
                {
                    if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
                        return property.Value;
                }
                return null;
            }
            var variables = Property(body.RootElement, "variables");
            string? Variable(string name) => variables is { } all && Property(all, name) is { ValueKind: JsonValueKind.String } value
                ? value.GetString()
                : null;
            var name = QueryName().Match(Property(body.RootElement, "query")!.Value.GetString()!).Groups[1].Value;
            var data = respond(new ServerRequest(host, name, Variable("id"), Variable("term") ?? Variable("name")));
            var json = data.StartsWith(ErrorPrefix, StringComparison.Ordinal)
                ? $$"""{ "errors": [ { "message": {{JsonSerializer.Serialize(data[ErrorPrefix.Length..])}} } ] }"""
                : $$"""{ "data": {{data}} }""";
            return new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(json, Encoding.UTF8, "application/json") };
        }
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
        public string? Type { get; private set; }
        public IJobOutageGuard? OutageGuard { get; init; }
        public string Enqueue(string type, string description, Func<IJobProgress, CancellationToken, Task> work, bool exclusive = true)
        {
            Type = type;
            Work = work;
            return "research-test";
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
