using Cove.Api.Services.Matching;
using Cove.Core.DTOs;
using Cove.Core.Entities;

namespace Cove.Tests;

/// <summary>
/// What is left of a video's stored result after another run. The run always asks <see cref="Asked"/>;
/// <see cref="Other"/> failed or was not selected.
/// </summary>
public sealed class StoredResultMergeTests
{
    private const string Asked = "https://asked.example/graphql";
    private const string Other = "https://other.example/graphql";
    private static readonly DateTime Monday = new(2026, 1, 5, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Friday = new(2026, 1, 9, 0, 0, 0, DateTimeKind.Utc);

    [Theory]
    [InlineData(VideoMatchOutcomes.Failed)]
    [InlineData(VideoMatchOutcomes.NoCandidates)]
    public void ARunThatCheckedNoneOfTheMatches_LeavesTheResultAsItIs(string outcome)
    {
        var earlier = Result(VideoMatchOutcomes.WouldApply, [Match(Other, "a", 0.97), Match(Other, "b", 0.2)], chosen: (Other, "a"));

        Assert.Null(Merge(earlier, Result(outcome, [])));
    }

    [Fact]
    public void AFailureWithNothingToKeep_IsStored()
    {
        var found = Result(VideoMatchOutcomes.Failed, []);

        Assert.Same(found, Merge(null, found));
        Assert.Same(found, Merge(Result(VideoMatchOutcomes.NoCandidates, []), found));
    }

    [Fact]
    public void TheSameMatchCheckedAgain_HasItsNewConfidenceEvenWhenItIsLower()
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.BelowThreshold, [Match(Asked, "a", 0.96)], chosen: (Asked, "a")),
            Result(VideoMatchOutcomes.BelowThreshold, [Match(Asked, "a", 0.4)], chosen: (Asked, "a")))!;

        Assert.Equal(0.4, Assert.Single(merged.Candidates).Confidence);
        Assert.Null(merged.Candidates[0].FoundAt);
    }

    [Fact]
    public void AMatchItsServerNoLongerReturns_IsGone()
    {
        var earlier = Result(VideoMatchOutcomes.BelowThreshold, [Match(Asked, "a", 0.96), Match(Other, "b", 0.5)], chosen: (Asked, "a"));

        var merged = Merge(earlier, Result(VideoMatchOutcomes.NoCandidates, []))!;

        Assert.Equal("b", Assert.Single(merged.Candidates).Id);
        Assert.Equal(VideoMatchOutcomes.BelowThreshold, merged.Outcome);
        // The match the earlier run chose is gone, and it never chose this one.
        Assert.Null(merged.Records);
        Assert.Equal(Monday, merged.Candidates[0].FoundAt);
    }

    [Fact]
    public void ALessSureMatchFromAnotherServer_JoinsTheSurerOneAndAPersonChooses()
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.BelowThreshold, [Match(Other, "a", 0.9)], chosen: (Other, "a")),
            Result(VideoMatchOutcomes.BelowThreshold, [Match(Asked, "b", 0.6)], chosen: (Asked, "b")))!;

        Assert.Equal(["b", "a"], merged.Candidates.Select(candidate => candidate.Id));
        Assert.Equal(VideoMatchOutcomes.BelowThreshold, merged.Outcome);
        Assert.Null(merged.Records);
    }

    [Fact]
    public void AMatchADryRunWouldApply_WaitsForAPersonWhenAnUncheckedOneIsAnotherScene()
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.BelowThreshold, [Match(Other, "a", 0.9)], chosen: (Other, "a")),
            Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "b", 0.99)], chosen: (Asked, "b")))!;

        Assert.Equal(VideoMatchOutcomes.BelowThreshold, merged.Outcome);
        Assert.Null(merged.Records);
        Assert.Null(merged.AppliedRemoteId);
    }

    [Fact]
    public void TheSameSceneOnTheOtherServer_IsNoRival()
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.BelowThreshold, [Match(Other, "a", 0.9, "The Scene", "2020-01-02")], chosen: (Other, "a")),
            Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "b", 0.99, "The scene!", "2020-01-02")], chosen: (Asked, "b")))!;

        Assert.Equal(VideoMatchOutcomes.WouldApply, merged.Outcome);
        Assert.Equal(["b", "a"], merged.Records!.Select(record => record.RemoteId));
    }

    [Fact]
    public void ASharedTitleAlone_IsNotTheSameScene()
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.BelowThreshold, [Match(Other, "a", 0.9, "Part 1")], chosen: (Other, "a")),
            Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "b", 0.99, "Part 1")], chosen: (Asked, "b")))!;

        Assert.Equal(VideoMatchOutcomes.BelowThreshold, merged.Outcome);
    }

    [Fact]
    public void ARuledOutMatch_DoesNotCountAgainstANewOne()
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.NoCandidates, [Match(Other, "a", 0.9) with { Rejected = true }]),
            Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "b", 0.99)], chosen: (Asked, "b")))!;

        Assert.Equal("b", Assert.Single(merged.Candidates).Id);
        Assert.Equal(VideoMatchOutcomes.WouldApply, merged.Outcome);
    }

    [Theory]
    [InlineData(VideoMatchOutcomes.WouldApply)]
    [InlineData(VideoMatchOutcomes.BelowThreshold)]
    public void AnAppliedMatchFoundAgain_StaysApplied(string outcome)
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.Applied, [Match(Asked, "a", 0.99)], chosen: (Asked, "a")),
            Result(outcome, [Match(Asked, "a", 0.8)], chosen: (Asked, "a")),
            linked: [(Asked, "a")])!;

        Assert.Equal(VideoMatchOutcomes.Applied, merged.Outcome);
        Assert.Equal("a", merged.AppliedRemoteId);
        Assert.Equal(0.8, Assert.Single(merged.Candidates).Confidence);
    }

    [Theory]
    [InlineData(VideoMatchOutcomes.Failed)]
    [InlineData(VideoMatchOutcomes.NoCandidates)]
    public void AnAppliedMatchThatIsNotFoundAgain_StaysApplied(string outcome)
    {
        var earlier = Result(VideoMatchOutcomes.Applied, [Match(Asked, "a", 0.99)], chosen: (Asked, "a"));

        Assert.Null(Merge(earlier, Result(outcome, []), linked: [(Asked, "a")]));
    }

    [Fact]
    public void AnAppliedMatchThatPointsToAnotherSceneNow_IsQuestioned()
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.Applied, [Match(Asked, "a", 0.99)], chosen: (Asked, "a")),
            Result(VideoMatchOutcomes.LinkQuestioned, [Match(Asked, "b", 0.7), Match(Asked, "a", 0.1)]),
            linked: [(Asked, "a")])!;

        Assert.Equal(VideoMatchOutcomes.LinkQuestioned, merged.Outcome);
    }

    [Fact]
    public void AnAppliedMatchThatIsOffTheVideoAgain_WaitsForAPerson()
    {
        var earlier = Result(VideoMatchOutcomes.Applied, [Match(Other, "a", 0.99)], chosen: (Other, "a"));

        var failed = Merge(earlier, Result(VideoMatchOutcomes.Failed, []))!;
        var found = Merge(earlier, Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "b", 0.99)], chosen: (Asked, "b")))!;

        Assert.Equal(VideoMatchOutcomes.BelowThreshold, failed.Outcome);
        Assert.Null(failed.AppliedRemoteId);
        Assert.Equal(VideoMatchOutcomes.BelowThreshold, found.Outcome);
    }

    [Fact]
    public void AQuestionedLinkThatWasNotCheckedAgain_StaysQuestioned()
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.LinkQuestioned, [Match(Other, "b", 0.9), Match(Other, "a", 0.1) with { Linked = true }]),
            Result(VideoMatchOutcomes.BelowThreshold, [Match(Asked, "c", 0.3)], chosen: (Asked, "c")),
            linked: [(Other, "a")])!;

        Assert.Equal(VideoMatchOutcomes.LinkQuestioned, merged.Outcome);
        Assert.Equal(3, merged.Candidates.Count);
    }

    [Fact]
    public void AMatchThatCouldNotBeApplied_DoesNotTurnAWaitingVideoIntoAFailedOne()
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.BelowThreshold, [Match(Asked, "a", 0.9)], chosen: (Asked, "a")),
            Result(VideoMatchOutcomes.Failed, [Match(Asked, "a", 0.96)], chosen: (Asked, "a")))!;

        Assert.Equal(VideoMatchOutcomes.BelowThreshold, merged.Outcome);
        Assert.Equal("a", Assert.Single(merged.Records!).RemoteId);
    }

    private static VideoMatchResultDto? Merge(VideoMatchResultDto? earlier, VideoMatchResultDto found, (string Endpoint, string Id)[]? linked = null)
        => StoredResultMerge.Merge(
            earlier == null ? null : earlier with { RunId = "monday", EvaluatedAt = Monday },
            found,
            found.Candidates.Select(candidate => MatchScorer.CandidateKey(candidate.Endpoint, candidate.Id)).ToHashSet(),
            endpoint => endpoint == Other,
            (linked ?? []).Select(link => MatchScorer.CandidateKey(link.Endpoint, link.Id)).ToHashSet());

    private static VideoMatchResultDto Result(string outcome, List<VideoMatchResultCandidateDto> matches, (string Endpoint, string Id)? chosen = null) => new()
    {
        VideoId = 1,
        RunId = "friday",
        EvaluatedAt = Friday,
        Outcome = outcome,
        Threshold = 0.95,
        Candidates = matches,
        Records = chosen is not { } record ? null
            : [new MatchServerRecordDto { Endpoint = record.Endpoint, RemoteId = record.Id, Confidence = matches.First(match => match.Id == record.Id).Confidence }],
        AppliedSource = outcome is VideoMatchOutcomes.Applied or VideoMatchOutcomes.WouldApply ? chosen?.Endpoint : null,
        AppliedRemoteId = outcome is VideoMatchOutcomes.Applied or VideoMatchOutcomes.WouldApply ? chosen?.Id : null,
    };

    private static VideoMatchResultCandidateDto Match(string endpoint, string id, double confidence, string? title = null, string? date = null)
        => new() { Endpoint = endpoint, Id = id, Confidence = confidence, Title = title ?? $"Scene {id}", Date = date };
}
