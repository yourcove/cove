using Cove.Api.Services.Matching;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;

namespace Cove.Tests;

/// <summary>What a person sees and does with the stored result of a Research run.</summary>
public sealed class VideoResearchResultTests
{
    private const string First = "https://first.example/graphql";
    private const string Second = "https://second.example/graphql";

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    [RequiresPostgres]
    public async Task Bins_CoverEveryMatchingVideoOnceAndIgnoreTheChosenBin()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var context = new CoveContext(database.CreateOptions());
        context.Videos.AddRange(Enumerable.Range(1, 9).Select(id => new Video { Id = id, Title = id == 9 ? "Elsewhere" : "Matching", Organized = id != 9 }));
        AddResult(context, 1, VideoMatchOutcomes.BelowThreshold, 0.97);
        AddResult(context, 2, VideoMatchOutcomes.BelowThreshold, 0.95);
        AddResult(context, 3, VideoMatchOutcomes.BelowThreshold, 0.9499);
        AddResult(context, 4, VideoMatchOutcomes.BelowThreshold, 0.004);
        AddResult(context, 5, VideoMatchOutcomes.Applied, 1);
        AddResult(context, 6, VideoMatchOutcomes.WouldApply, 0.99);
        AddResult(context, 9, VideoMatchOutcomes.Applied, 1);
        await context.SaveChangesAsync(Ct);

        var bins = await ((IVideoResearchBins)new VideoRepository(context)).CountAsync(
            new VideoFilter
            {
                Organized = true,
                ResearchOutcomeCriterion = new StringCriterion { Value = VideoMatchOutcomes.Applied },
                ResearchConfidenceCriterion = new IntCriterion { Value = 100 },
                ResearchWaitingCriterion = new BoolCriterion { Value = true },
            },
            null, null, Ct);

        int Count(string outcome, int? from = null) => bins.SingleOrDefault(bin => bin.Outcome == outcome && bin.FromPercent == from)?.Count ?? 0;
        Assert.Equal(2, Count(VideoMatchOutcomes.BelowThreshold, 95));
        Assert.Equal(1, Count(VideoMatchOutcomes.BelowThreshold, 80));
        Assert.Equal(0, Count(VideoMatchOutcomes.BelowThreshold, 50));
        Assert.Equal(1, Count(VideoMatchOutcomes.BelowThreshold, 0));
        Assert.Equal(1, Count(VideoMatchOutcomes.Applied, 95));
        Assert.Equal(1, Count(VideoMatchOutcomes.WouldApply, 95));
        Assert.Equal(2, Count(VideoMatchOutcomes.NoStoredResult));
        Assert.Equal(8, bins.Sum(bin => bin.Count));
    }

    [Fact]
    [RequiresPostgres]
    public async Task SomeoneWhoCannotReadVideos_GetsNeitherCountsNorResults()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using (var owner = new CoveContext(database.CreateOptions()))
        {
            owner.Videos.Add(new Video { Id = 1, Title = "Hidden" });
            AddResult(owner, 1, VideoMatchOutcomes.BelowThreshold, 0.97);
            await owner.SaveChangesAsync(Ct);
        }
        var principals = new CurrentPrincipalAccessor();
        principals.Set(new CovePrincipal
        {
            UserId = 1,
            Username = "tags-only",
            Kind = PrincipalKind.User,
            Permissions = new HashSet<string> { Permissions.TagsRead },
            Roles = new HashSet<string>(),
        });
        await using var context = new CoveContext(database.CreateOptions(), principals);

        Assert.Empty(await ((IVideoResearchBins)new VideoRepository(context)).CountAsync(null, null, null, Ct));
        Assert.Empty(await new MatchEvidenceService(context).GetResultsAsync([1], Ct));
    }

    [Fact]
    [RequiresPostgres]
    public async Task NotAMatch_MovesTheResultAndTakingItBackRestoresIt()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var context = new CoveContext(database.CreateOptions());
        context.Videos.Add(new Video { Id = 1, Title = "Video" });
        AddResult(context, 1, VideoMatchOutcomes.WouldApply, 0.99, [(First, "a", 0.99), (Second, "b", 0.6)], records: [(First, "a", 0.99)]);
        await context.SaveChangesAsync(Ct);
        var evidence = new MatchEvidenceService(context);

        // The match a run would have applied is ruled out: the other one waits for a person.
        await RejectAsync(context, evidence, First, "a");
        var one = await evidence.GetResultAsync(1, Ct);
        Assert.Equal(VideoMatchOutcomes.BelowThreshold, one!.Outcome);
        Assert.Equal(0.6, one.BestConfidence);
        Assert.Equal([true, false], one.Candidates.Select(candidate => candidate.Rejected).ToList());

        // With nothing left, the candidates are still there to say so and to be taken back.
        await RejectAsync(context, evidence, Second, "b");
        var none = await evidence.GetResultAsync(1, Ct);
        Assert.Equal(VideoMatchOutcomes.NoCandidates, none!.Outcome);
        Assert.Null(none.BestConfidence);
        Assert.Equal(2, none.Candidates.Count);

        context.VideoMatchRejections.RemoveRange(context.VideoMatchRejections);
        await context.SaveChangesAsync(Ct);
        await evidence.UpdateForRejectionsAsync(1, Ct);
        var restored = await evidence.GetResultAsync(1, Ct);
        Assert.Equal(VideoMatchOutcomes.WouldApply, restored!.Outcome);
        Assert.Equal(0.99, restored.BestConfidence);
    }

    [Fact]
    [RequiresPostgres]
    public async Task RulingOutTheRivalOfALinkedScene_EndsTheQuestionAndAnAppliedResultStays()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var context = new CoveContext(database.CreateOptions());
        var questioned = new Video { Id = 1, Title = "Questioned" };
        questioned.RemoteIds.Add(new VideoRemoteId { Endpoint = First, RemoteId = "linked" });
        context.Videos.AddRange(questioned, new Video { Id = 2, Title = "Applied" });
        AddResult(context, 1, VideoMatchOutcomes.LinkQuestioned, 0.9, [(First, "rival", 0.9), (First, "linked", 0.1)]);
        AddResult(context, 2, VideoMatchOutcomes.Applied, 0.99, [(First, "rival", 0.99)]);
        await context.SaveChangesAsync(Ct);
        var evidence = new MatchEvidenceService(context);

        await RejectAsync(context, evidence, First, "rival", videoId: 1);
        await RejectAsync(context, evidence, First, "rival", videoId: 2);

        var result = await evidence.GetResultAsync(1, Ct);
        // Only what is on the video is left, so nothing waits for a person.
        Assert.Equal(VideoMatchOutcomes.NoCandidates, result!.Outcome);
        Assert.Equal(VideoMatchOutcomes.LinkQuestioned, result.RunOutcome);
        Assert.True(result.Candidates.Single(candidate => candidate.Id == "linked").Linked);
        Assert.Equal(VideoMatchOutcomes.Applied, (await evidence.GetResultAsync(2, Ct))!.Outcome);
    }

    [Fact]
    [RequiresPostgres]
    public async Task RulingOutTheOtherScene_ReturnsAVideoToTheMatchThatWasAppliedToIt()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var context = new CoveContext(database.CreateOptions());
        var video = new Video { Id = 1, Title = "Video" };
        video.RemoteIds.Add(new VideoRemoteId { Endpoint = First, RemoteId = "applied" });
        context.Videos.Add(video);
        AddResult(context, 1, VideoMatchOutcomes.BelowThreshold, 0.97, [(Second, "other", 0.97), (First, "applied", 0.9), (Second, "unlikely", 0.002)], records: []);
        await context.SaveChangesAsync(Ct);
        await context.VideoMatchResults.ExecuteUpdateAsync(
            set => set.SetProperty(result => result.AppliedSource, First).SetProperty(result => result.AppliedRemoteId, "applied"), Ct);
        context.ChangeTracker.Clear();
        var evidence = new MatchEvidenceService(context);

        await RejectAsync(context, evidence, Second, "other");
        Assert.Equal(VideoMatchOutcomes.Applied, (await evidence.GetResultAsync(1, Ct))!.Outcome);

        context.VideoMatchRejections.RemoveRange(context.VideoMatchRejections);
        await context.SaveChangesAsync(Ct);
        await evidence.UpdateForRejectionsAsync(1, Ct);
        Assert.Equal(VideoMatchOutcomes.BelowThreshold, (await evidence.GetResultAsync(1, Ct))!.Outcome);
    }

    [Fact]
    [RequiresPostgres]
    public async Task ARuledOutRecordTheVideoIsStillLinkedTo_StaysStoredAfterARunThatChecksIt()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var context = new CoveContext(database.CreateOptions());
        var video = new Video { Id = 1, Title = "Video" };
        video.RemoteIds.Add(new VideoRemoteId { Endpoint = First, RemoteId = "linked" });
        context.Videos.Add(video);
        AddResult(context, 1, VideoMatchOutcomes.LinkQuestioned, 0.97, [(Second, "b", 0.97), (First, "linked", 0.004)]);
        await context.SaveChangesAsync(Ct);
        var evidence = new MatchEvidenceService(context);
        await RejectAsync(context, evidence, First, "linked");
        static ScoredMatch Scored(string endpoint, string id, double confidence, bool rejected = false) => new(
            new MetadataServerVideoMatchDto(endpoint, "Server", id, id, null, null, null, null, null, null, null, [], [], [], [], 0, [], null, [], []),
            confidence,
            []) { Rejected = rejected };
        Task Save(string outcome, ScoredMatch[] scored, Func<string, bool, bool> keeps)
            => evidence.SaveResultAsync(1, "next", outcome, 0.95, scored,
                [new MatchServerRecordDto { Endpoint = Second, RemoteId = "b", Confidence = 0.97 }], null, null, null, keeps, Ct);

        // Both servers are asked, then only the one that does not hold the link.
        await Save(VideoMatchOutcomes.LinkQuestioned, [Scored(Second, "b", 0.97), Scored(First, "linked", 0.004, rejected: true)], (_, _) => false);
        var both = (await evidence.GetResultAsync(1, Ct))!;
        Assert.Equal(["b", "linked"], both.Candidates.Select(candidate => candidate.Id));
        Assert.Equal(0.97, both.BestConfidence);
        await Save(VideoMatchOutcomes.WouldApply, [Scored(Second, "b", 0.97)], (endpoint, _) => endpoint == First);
        Assert.Equal(VideoMatchOutcomes.LinkQuestioned, (await evidence.GetResultAsync(1, Ct))!.Outcome);
    }

    [Fact]
    [RequiresPostgres]
    public async Task TheLinksAMatchReplaces_AreGivenOnlyWhileApplyingItRemovesNoOther()
    {
        const string third = "https://third.example/graphql";
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var context = new CoveContext(database.CreateOptions());
        var video = new Video { Id = 1, Title = "Video" };
        video.RemoteIds.Add(new VideoRemoteId { Endpoint = First, RemoteId = "linked" });
        video.RemoteIds.Add(new VideoRemoteId { Endpoint = third, RemoteId = "not-checked" });
        context.Videos.Add(video);
        await context.SaveChangesAsync(Ct);
        var evidence = new MatchEvidenceService(context);
        static ScoredMatch Scored(string endpoint, string id, double confidence, params MatchServerRecordDto[] replaces) => new(
            new MetadataServerVideoMatchDto(endpoint, "Server", id, id, null, null, null, null, null, null, null, [], [], [], [], 0, [], null, [], [])
            {
                ReplacesLinks = replaces.Length > 0 ? [.. replaces] : null,
            },
            confidence,
            []);
        var linked = new MatchServerRecordDto { Endpoint = First, RemoteId = "linked" };
        await evidence.SaveResultAsync(1, "run", VideoMatchOutcomes.LinkQuestioned, 0.95,
            [
                Scored(First, "found", 0.97, linked),
                Scored(Second, "found-too", 0.96, linked),
                Scored(third, "found-as-well", 0.96, linked),
                Scored(First, "linked", 0.004),
            ],
            null, null, null, null, (_, _) => false, Ct);
        async Task<List<string>> ReplacingAsync()
            => (await evidence.GetResultAsync(1, Ct))!.Candidates
                .Where(candidate => candidate.ReplacesLinks?.Single().RemoteId == "linked")
                .Select(candidate => candidate.Id)
                .ToList();

        // The third server's link was not questioned, and a match from that server would overwrite it.
        Assert.Equal(["found", "found-too"], await ReplacingAsync());

        var request = new MetadataServerVideoImportRequestDto
        {
            Endpoint = First,
            VideoId = "found",
            ReplacesLinks = [linked],
            SameSceneOn = [new MatchServerRecordDto { Endpoint = Second, RemoteId = "found-too" }],
            Reviewed = new ReviewedResearchDto { RunId = "run", Records = [
                new ReviewedResearchRecordDto { Endpoint = First, RemoteId = "found" },
                new ReviewedResearchRecordDto { Endpoint = Second, RemoteId = "found-too" },
            ] },
        };
        Assert.Null(await evidence.FindReviewProblemAsync(1, request, Ct));

        // Linked by hand to the same scene on another server: that link is no reason to replace itself.
        video.RemoteIds.Add(new VideoRemoteId { Endpoint = Second, RemoteId = "found-too" });
        await context.SaveChangesAsync(Ct);
        Assert.Equal(["found"], await ReplacingAsync());
        Assert.Contains("no longer be replaced", await evidence.FindReviewProblemAsync(1, request, Ct));
        Assert.Null(await evidence.FindReviewProblemAsync(1, request with { SameSceneOn = null }, Ct));

        // The questioned link has given way to another one, which the run did not know.
        video.RemoteIds.Single(link => link.Endpoint == First).RemoteId = "chosen-since";
        await context.SaveChangesAsync(Ct);
        Assert.Empty(await ReplacingAsync());
    }

    [Fact]
    [RequiresPostgres]
    public async Task AReviewedResult_IsRefusedOnceANewerRunOrARejectionCameIn()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var context = new CoveContext(database.CreateOptions());
        context.Videos.Add(new Video { Id = 1, Title = "Video" });
        AddResult(context, 1, VideoMatchOutcomes.BelowThreshold, 0.97, [(First, "a", 0.97)]);
        await context.SaveChangesAsync(Ct);
        var evidence = new MatchEvidenceService(context);
        var reviewed = new ReviewedResearchDto { RunId = "run", Records = [new ReviewedResearchRecordDto { Endpoint = First, RemoteId = "a" }] };
        var request = new MetadataServerVideoImportRequestDto { Reviewed = reviewed, Endpoint = First, VideoId = "a" };

        Assert.Null(await evidence.FindReviewProblemAsync(1, request, Ct));
        Assert.Contains("newer Research run", await evidence.FindReviewProblemAsync(1, request with { Reviewed = reviewed with { RunId = "earlier" } }, Ct));
        await RejectAsync(context, evidence, First, "a");
        Assert.Contains("not a match", await evidence.FindReviewProblemAsync(1, request, Ct));
    }

    [Fact]
    public void AChangedRecord_IsNamedAndOnlyForTheFieldsAResultKeeps()
    {
        var reviewed = new ReviewedResearchDto
        {
            Records = [new ReviewedResearchRecordDto { Endpoint = First, RemoteId = "a", Title = "Before", StudioName = null, Date = "2020-01-02" }],
        };

        ReviewedRecordChangedException.ThrowIfChanged(reviewed, First, "a", "Before ", "", "2020-01-02");
        ReviewedRecordChangedException.ThrowIfChanged(reviewed, First, "another", "Anything", null, null);
        ReviewedRecordChangedException.ThrowIfChanged(null, First, "a", "Anything", null, null);
        var error = Assert.Throws<ReviewedRecordChangedException>(
            () => ReviewedRecordChangedException.ThrowIfChanged(reviewed, First, "a", "After", "Studio", "2020-01-02"));
        Assert.Contains("the title was \"Before\" and is now \"After\"; the studio was empty and is now \"Studio\"", error.Message);
    }

    private static async Task RejectAsync(CoveContext context, MatchEvidenceService evidence, string endpoint, string remoteId, int videoId = 1)
    {
        context.VideoMatchRejections.Add(new VideoMatchRejection { VideoId = videoId, Endpoint = endpoint, RemoteId = remoteId });
        await context.SaveChangesAsync(Ct);
        await evidence.UpdateForRejectionsAsync(videoId, Ct);
    }

    private static void AddResult(
        CoveContext context, int videoId, string outcome, double confidence,
        (string Endpoint, string Id, double Confidence)[]? candidates = null,
        (string Endpoint, string Id, double Confidence)[]? records = null)
        => context.VideoMatchResults.Add(new VideoMatchResult
        {
            VideoId = videoId,
            RunId = "run",
            Outcome = outcome,
            BestConfidence = confidence,
            CandidatesJson = System.Text.Json.JsonSerializer.Serialize(
                (candidates ?? []).Select(item => new VideoMatchResultCandidateDto { Endpoint = item.Endpoint, Id = item.Id, Confidence = item.Confidence }),
                System.Text.Json.JsonSerializerOptions.Web),
            RecordsJson = records == null ? null : System.Text.Json.JsonSerializer.Serialize(
                records.Select(item => new MatchServerRecordDto { Endpoint = item.Endpoint, RemoteId = item.Id, Confidence = item.Confidence }),
                System.Text.Json.JsonSerializerOptions.Web),
        });
}
