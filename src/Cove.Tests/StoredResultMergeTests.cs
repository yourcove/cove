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
        Assert.Equal([], merged.Records);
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
        Assert.Equal([], merged.Records);
    }

    [Fact]
    public void AMatchADryRunWouldApply_WaitsForAPersonWhenAnUncheckedOneIsAnotherScene()
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.BelowThreshold, [Match(Other, "a", 0.9)], chosen: (Other, "a")),
            Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "b", 0.99)], chosen: (Asked, "b")))!;

        Assert.Equal(VideoMatchOutcomes.BelowThreshold, merged.Outcome);
        Assert.Equal([], merged.Records);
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

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void AQuestionedLink_StaysQuestionedWhenOnlyOneSideIsCheckedAgain(bool linkedSideChecked)
    {
        // The match of one scene against the link of another; the run reaches one of the two servers.
        var (linkedOn, rivalOn) = linkedSideChecked ? (Asked, Other) : (Other, Asked);
        var earlier = Result(VideoMatchOutcomes.LinkQuestioned, [Match(rivalOn, "b", 0.97), Match(linkedOn, "a", 0.004)]);
        var found = linkedSideChecked
            ? Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "a", 0.99)], chosen: (Asked, "a"))
            : Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "b", 0.97)], chosen: (Asked, "b"));

        var merged = Merge(earlier, found, linked: [(linkedOn, "a")])!;

        Assert.Equal(VideoMatchOutcomes.LinkQuestioned, merged.Outcome);
        Assert.Equal([], merged.Records);
        Assert.Null(merged.AppliedRemoteId);
    }

    [Fact]
    public void AQuestionedLink_IsSettledWhenTheMatchAgainstItIsGone()
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.LinkQuestioned, [Match(Asked, "b", 0.97), Match(Other, "a", 0.1)]),
            Result(VideoMatchOutcomes.BelowThreshold, [Match(Asked, "c", 0.05)], chosen: (Asked, "c")),
            linked: [(Other, "a")])!;

        Assert.NotEqual(VideoMatchOutcomes.LinkQuestioned, merged.Outcome);
    }

    [Fact]
    public void AKeptMatchSurerThanTheNewOnes_IsNotTakenWhenTheNewOnesAreSplit()
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.BelowThreshold, [Match(Other, "b", 0.97, "The Scene", "2020-01-02")], chosen: (Other, "b")),
            Result(VideoMatchOutcomes.BelowThreshold, [Match(Asked, "c", 0.55, "The Scene", "2020-01-02"), Match(Asked, "d", 0.44)], chosen: (Asked, "c")))!;

        Assert.Equal([], merged.Records);
    }

    [Fact]
    public void AnAppliedMatch_StaysAppliedWhenAnotherServerHasTheSameScene()
    {
        VideoMatchResultDto Rerun(string title) => Merge(
            Result(VideoMatchOutcomes.Applied, [Match(Other, "a", 0.99, "The Scene", "2020-01-02")], chosen: (Other, "a")),
            Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "b", 0.98, title, "2020-01-02")], chosen: (Asked, "b")),
            linked: [(Other, "a")])!;

        Assert.Equal(VideoMatchOutcomes.Applied, Rerun("The Scene").Outcome);
        Assert.Equal(VideoMatchOutcomes.BelowThreshold, Rerun("Another Scene").Outcome);
    }

    [Fact]
    public void AWeakMatch_StandsInNobodysWay()
    {
        var sure = Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "a", 0.99)], chosen: (Asked, "a"));
        var kept = Merge(Result(VideoMatchOutcomes.BelowThreshold, [Match(Other, "b", 0.02)], chosen: (Other, "b")), sure)!;
        var found = Merge(
            Result(VideoMatchOutcomes.WouldApply, [Match(Other, "a", 0.99)], chosen: (Other, "a")),
            Result(VideoMatchOutcomes.BelowThreshold, [Match(Asked, "b", 0.02)], chosen: (Asked, "b")))!;

        Assert.All([kept, found], merged =>
        {
            Assert.Equal(VideoMatchOutcomes.WouldApply, merged.Outcome);
            Assert.Equal("a", Assert.Single(merged.Records!).RemoteId);
            Assert.Equal(2, merged.Candidates.Count);
        });
    }

    [Fact]
    public void WhatAScraperApplied_KeepsTheMatchesAndIsNotReplacedByAFailure()
    {
        var scraped = Result(VideoMatchOutcomes.Applied, []) with { AppliedSource = "scraper:site" };

        var applied = Merge(Result(VideoMatchOutcomes.BelowThreshold, [Match(Other, "a", 0.94)], chosen: (Other, "a")), scraped)!;
        var failed = Merge(scraped, Result(VideoMatchOutcomes.Failed, [Match(Asked, "b", 0.99)], chosen: (Asked, "b")))!;

        Assert.Equal(VideoMatchOutcomes.Applied, applied.Outcome);
        Assert.Equal("a", Assert.Single(applied.Candidates).Id);
        Assert.Equal(VideoMatchOutcomes.BelowThreshold, failed.Outcome);
    }

    [Theory]
    [InlineData("a")]
    [InlineData("chosen by hand")]
    public void AnotherScene_IsNeverOfferedInBulkOverAnAppliedMatch(string appliedId)
    {
        // Applied by hand: hardly sure, or not among the stored matches at all.
        var earlier = Result(VideoMatchOutcomes.Applied, [Match(Other, "a", 0.06)], chosen: (Other, "a")) with { AppliedRemoteId = appliedId };

        var merged = Merge(earlier, Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "b", 0.97)], chosen: (Asked, "b")), linked: [(Other, appliedId)])!;

        Assert.Equal(VideoMatchOutcomes.BelowThreshold, merged.Outcome);
        Assert.Equal([], merged.Records);
    }

    [Fact]
    public void RulingOutTheLinkedRecord_DoesNotSettleTheQuestion()
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.LinkQuestioned, [Match(Asked, "b", 0.97), Match(Other, "a", 0.004) with { Rejected = true }]),
            Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "b", 0.97)], chosen: (Asked, "b")),
            linked: [(Other, "a")])!;

        Assert.Equal(VideoMatchOutcomes.LinkQuestioned, merged.Outcome);
    }

    [Fact]
    public void AWeakMatch_DoesNotKeepALinkInQuestion()
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.LinkQuestioned, [Match(Other, "b", 0.97) with { Rejected = true }, Match(Other, "c", 0.02), Match(Asked, "a", 0.1)]),
            Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "a", 0.99)], chosen: (Asked, "a")),
            linked: [(Asked, "a")])!;

        Assert.Equal(VideoMatchOutcomes.WouldApply, merged.Outcome);
    }

    [Theory]
    [InlineData(0.02, VideoMatchOutcomes.Applied)]
    [InlineData(0.5, VideoMatchOutcomes.BelowThreshold)]
    public void WhatAScraperApplied_IsReopenedOnlyByAMatchWorthALook(double confidence, string outcome)
    {
        var scraped = Result(VideoMatchOutcomes.Applied, []) with { AppliedSource = "scraper:site" };

        Assert.Equal(outcome, Merge(scraped, Result(VideoMatchOutcomes.BelowThreshold, [Match(Asked, "b", confidence)], chosen: (Asked, "b")))!.Outcome);
    }

    [Fact]
    public void AnEarlierChoiceThatStands_KeepsItsThreshold()
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.WouldApply, [Match(Other, "a", 0.85)], chosen: (Other, "a")) with { Threshold = 0.8 },
            Result(VideoMatchOutcomes.BelowThreshold, [Match(Asked, "b", 0.02)], chosen: (Asked, "b")))!;

        Assert.Equal(VideoMatchOutcomes.WouldApply, merged.Outcome);
        Assert.Equal(0.8, merged.Threshold);
    }

    [Theory]
    [InlineData("b", VideoMatchOutcomes.LinkQuestioned)]
    [InlineData("another", VideoMatchOutcomes.BelowThreshold)]
    public void ADoubtedLinkThatNoRunCouldCheck_IsNeverReplacedHoweverOftenARunFindsAnotherScene(string foundId, string outcome)
    {
        var stored = Result(VideoMatchOutcomes.LinkQuestioned, [Match(Asked, "b", 0.97), Match(Other, "a", 0.004) with { Rejected = true }]);
        for (var run = 0; run < 3; run++)
        {
            stored = Merge(stored, Result(VideoMatchOutcomes.WouldApply, [Match(Asked, foundId, 0.97)], chosen: (Asked, foundId)), linked: [(Other, "a")])!;
            Assert.Equal(outcome, stored.Outcome);
            Assert.Equal([], stored.Records);
        }
    }

    [Theory]
    [InlineData(VideoMatchOutcomes.WouldApply)]
    [InlineData(VideoMatchOutcomes.BelowThreshold)]
    public void AnotherSceneThanAnUncheckedLink_WaitsHoweverTheStoredResultEnded(string outcome)
    {
        // A person ruled out the match that questioned the link, which confirms the link.
        var stored = Result(VideoMatchOutcomes.BelowThreshold, [Match(Asked, "b", 0.97) with { Rejected = true }, Match(Other, "a", 0.004)]);
        for (var run = 0; run < 2; run++)
        {
            stored = Merge(stored, Result(outcome, [Match(Asked, "c", 0.97)], chosen: (Asked, "c")), linked: [(Other, "a")])!;
            Assert.Equal(VideoMatchOutcomes.BelowThreshold, stored.Outcome);
            Assert.Equal([], stored.Records);
        }
    }

    [Fact]
    public void AMatchAppliedByHand_IsRememberedThroughEveryRunThatFindsAnotherScene()
    {
        var stored = Result(VideoMatchOutcomes.Applied, []) with { AppliedSource = Other, AppliedRemoteId = "by hand" };
        for (var run = 0; run < 3; run++)
        {
            stored = Merge(stored, Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "b", 0.97)], chosen: (Asked, "b")), linked: [(Other, "by hand")])!;
            Assert.Equal(VideoMatchOutcomes.BelowThreshold, stored.Outcome);
            Assert.Equal([], stored.Records);
            Assert.Equal("by hand", stored.AppliedRemoteId);
        }
    }

    [Theory]
    [InlineData(VideoMatchOutcomes.BelowThreshold, false)]
    [InlineData(VideoMatchOutcomes.NoCandidates, true)]
    public void ARunThatCheckedNothing_KeepsWhatWasRuledOutSoItCanBeTakenBack(string earlierOutcome, bool allRuledOut)
    {
        var earlier = Result(earlierOutcome, [Match(Other, "x", 0.97) with { Rejected = true }, Match(Other, "y", 0.3) with { Rejected = allRuledOut }]);

        Assert.Null(Merge(earlier, Result(VideoMatchOutcomes.Failed, [])));
        Assert.Null(Merge(earlier, Result(VideoMatchOutcomes.NoCandidates, [])));
    }

    [Theory]
    [InlineData(null, VideoMatchOutcomes.NoCandidates)]
    [InlineData("a", VideoMatchOutcomes.Applied)]
    public void AVideoWithOnlyItsOwnMatchLeft_DoesNotWaitAgainAfterARunThatFindsNothing(string? appliedId, string outcome)
    {
        // The other scene was ruled out or is gone; a match under 1% asks nobody for a decision.
        var earlier = Result(VideoMatchOutcomes.BelowThreshold, [Match(Asked, "b", 0.97) with { Rejected = true }, Match(Other, "a", 0.9), Match(Other, "c", 0.002)])
            with { AppliedSource = appliedId == null ? null : Other, AppliedRemoteId = appliedId };

        Assert.Equal(outcome, Merge(earlier, Result(VideoMatchOutcomes.NoCandidates, []), linked: [(Other, "a")])!.Outcome);
    }

    [Theory]
    [InlineData(0.002, VideoMatchOutcomes.NoCandidates)]
    [InlineData(0.3, VideoMatchOutcomes.BelowThreshold)]
    public void ASettledVideo_WaitsAgainOnlyForAMatchWorthALook(double confidence, string outcome)
    {
        var settled = Result(VideoMatchOutcomes.NoCandidates, [Match(Asked, "b", 0.97) with { Rejected = true }, Match(Other, "a", 0.9)]);

        Assert.Equal(outcome,
            Merge(settled, Result(VideoMatchOutcomes.BelowThreshold, [Match(Asked, "c", confidence)], chosen: (Asked, "c")), linked: [(Other, "a")])!.Outcome);
    }

    [Fact]
    public void WhatAScraperApplied_DoesNotHideThatAnUncheckedLinkIsAnotherScene()
    {
        var scraped = Result(VideoMatchOutcomes.Applied, [Match(Other, "a", 0.05)]) with { AppliedSource = "scraper:site" };

        Assert.Equal(VideoMatchOutcomes.BelowThreshold,
            Merge(scraped, Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "b", 0.97)], chosen: (Asked, "b")), linked: [(Other, "a")])!.Outcome);
    }

    [Fact]
    public void ALinkTakenOffTheVideo_NoLongerHoldsAnythingBack()
    {
        var stored = Result(VideoMatchOutcomes.LinkQuestioned, [Match(Asked, "b", 0.97), Match(Other, "a", 0.004)]);

        Assert.Equal(VideoMatchOutcomes.WouldApply,
            Merge(stored, Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "b", 0.97)], chosen: (Asked, "b")))!.Outcome);
    }

    [Fact]
    public void TheSameSceneSurerOnAnUncheckedServer_DoesNotHoldBackTheRunsOwnMatch()
    {
        var merged = Merge(
            Result(VideoMatchOutcomes.BelowThreshold, [Match(Other, "a", 0.97, "The Scene", "2020-01-02")], chosen: (Other, "a")),
            Result(VideoMatchOutcomes.WouldApply, [Match(Asked, "b", 0.85, "The Scene", "2020-01-02"), Match(Asked, "c", 0.12)], chosen: (Asked, "b")))!;

        Assert.Equal(VideoMatchOutcomes.WouldApply, merged.Outcome);
        Assert.Equal([], merged.Records);
    }

    private static VideoMatchResultDto? Merge(VideoMatchResultDto? earlier, VideoMatchResultDto found, (string Endpoint, string Id)[]? linked = null)
        => StoredResultMerge.Merge(
            earlier == null ? null : earlier with { RunId = "monday", EvaluatedAt = Monday },
            found,
            found.Candidates.Select(candidate => MatchScorer.CandidateKey(candidate.Endpoint, candidate.Id)).ToHashSet(),
            (endpoint, _) => endpoint == Other,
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
