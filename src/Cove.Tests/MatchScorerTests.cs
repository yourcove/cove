using Cove.Api.Services;
using Cove.Api.Services.Matching;
using Cove.Core.DTOs;
using Cove.Core.Interfaces;

namespace Cove.Tests;

// The confidence a research run and the Tagger give a candidate. Each case is one of the ways the
// earlier pass/fail guards went wrong, or one of the rules the measurements in
// docs/design/match-experiments support.
public sealed class MatchScorerTests
{
    private const string StashDb = "https://stashdb.example/graphql";
    private const string Tpdb = "https://tpdb.example/graphql";
    private const double Default = 0.95;

    [Fact]
    public void OneFingerprintWithAgreeingDuration_IsEnough()
    {
        // The old gate wanted four matched fingerprint rows and declined half of all correct matches.
        var scored = MatchScorer.Score(
            Local(File(1200, "/library/clip.mp4", ("phash", "a1b2c3d4e5f60718"))),
            [Candidate("scene", fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 2)])]);

        Assert.True(Assert.Single(scored).Confidence >= Default);
    }

    [Fact]
    public void ASingleSubmissionWithNothingElseAgreeing_StaysBelowTheDefault()
    {
        var scored = MatchScorer.Score(
            Local(File(1200, "/library/clip.mp4", ("phash", "a1b2c3d4e5f60718"))),
            [Candidate("scene", fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 1)])]);

        Assert.InRange(Assert.Single(scored).Confidence, 0.85, Default - 0.001);
    }

    [Fact]
    public void FingerprintDurationFarFromTheFile_ScoresLow_WhateverTheSubmissions()
    {
        // A close phash with a different duration is the main class of wrong candidate.
        var scored = MatchScorer.Score(
            Local(File(1200, "/library/clip.mp4", ("phash", "a1b2c3d4e5f60718"))),
            [Candidate("scene", duration: 1200, fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1215, submissions: 80)])]);

        Assert.True(Assert.Single(scored).Confidence < 0.3);
    }

    [Fact]
    public void FingerprintWithoutADuration_CannotPassTheCeiling()
    {
        // The old duration guard passed when the value was unknown.
        var scored = MatchScorer.Score(
            Local(File(1200, "/library/clip.mp4", ("oshash", "00000000000012ab"))),
            [Candidate("scene", duration: 1200, fingerprints: [new MetadataServerFingerprintDto("OSHASH", "00000000000012ab", null) { Submissions = 200 }])]);

        var candidate = Assert.Single(scored);
        Assert.True(candidate.Confidence <= MatchScorer.GuardedCeiling);
        Assert.Contains(candidate.Signals, signal => signal.Key == "ceiling-duration");
    }

    [Fact]
    public void SeveralLocalFiles_DoNotAddUp()
    {
        // Evidence is taken from the best file, never summed across files.
        var candidate = Candidate("scene", fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 1)]);
        var oneFile = MatchScorer.Score(Local(File(1200, "/library/clip.mp4", ("phash", "a1b2c3d4e5f60718"))), [candidate]);
        var twoFiles = MatchScorer.Score(
            Local(
                File(1200, "/library/clip.mp4", ("phash", "a1b2c3d4e5f60718")),
                File(1200, "/library/clip-copy.mp4", ("phash", "a1b2c3d4e5f60718"))),
            [candidate]);

        Assert.Equal(oneFile[0].Confidence, twoFiles[0].Confidence);
    }

    [Fact]
    public void TheSameSceneOnTwoServers_IsOneGroup_LedByThePreferredServer()
    {
        var scored = MatchScorer.Score(
            Local(File(1200, "/library/clip.mp4", ("phash", "a1b2c3d4e5f60718"))),
            [
                Candidate("stash-scene", endpoint: StashDb, fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 40)]),
                Candidate("tpdb-scene", endpoint: Tpdb, fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 3)]),
            ]);

        // The less confident record leads when its server is preferred and it still reaches the bar.
        var group = Assert.Single(ResearchPlanner.Group(scored, match => match.Endpoint == Tpdb ? 0 : 1, Default));
        Assert.Equal("tpdb-scene", group.Primary.Match.Id);
        Assert.Equal("stash-scene", Assert.Single(group.Others).Match.Id);
        var dto = ResearchPlanner.ToDto(group);
        var other = Assert.Single(dto.AlsoOn!);
        Assert.Equal((StashDb, "stash-scene"), (other.Endpoint, other.RemoteId));

        // Below the bar nothing is applied unattended, and the most confident record is the one shown.
        var unsure = Assert.Single(ResearchPlanner.Group(scored, match => match.Endpoint == Tpdb ? 0 : 1, 1.01));
        Assert.Equal(scored[0].Match.Id, unsure.Primary.Match.Id);
    }

    [Fact]
    public void DifferentScenes_StayInSeparateGroups_BestFirst()
    {
        var scored = MatchScorer.Score(
            Local(File(1200, "/library/clip.mp4", ("phash", "a1b2c3d4e5f60718"))),
            [
                Candidate("right", endpoint: StashDb, fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 40)]),
                Candidate("other", endpoint: StashDb, title: "Another Scene", duration: 600),
            ]);

        var groups = ResearchPlanner.Group(scored, _ => 0, Default);
        Assert.Equal(["right", "other"], groups.Select(group => group.Primary.Match.Id));
        Assert.All(groups, group => Assert.Empty(group.Others));
    }

    [Theory]
    [InlineData("Some.Scene.Name.1080p.RARBG", "Some Scene Name")]
    [InlineData("Studio_Name_2023.04.05_A-Title", "Studio Name 2023-04-05 A Title")]
    [InlineData("ABC-123 extra-words", "ABC-123 extra words")]
    [InlineData("EvaElfie Sybil BustyInALoveSession 3840x2160 60fps", "Eva Elfie Sybil Busty In A Love Session")]
    [InlineData("Site.XXX.SomeTitle.480p", "Site Some Title")]
    public void SearchWords_DropReleaseNoise_AndKeepDatesAndCodes(string input, string expected)
        => Assert.Equal(expected, ResearchPlanner.CleanQuery(input));

    [Fact]
    public void SearchTerms_AreTheTitleThenTheFileName()
    {
        var video = new Cove.Core.Entities.Video { Title = "My Title 720p" };
        video.Files.Add(new Cove.Core.Entities.VideoFile { Path = "/library/Studio.Scene.Name.2160p.mp4" });

        Assert.Equal(["My Title", "Studio Scene Name"], ResearchPlanner.BuildSearchTerms(video));
    }

    [Fact]
    public void TheSameSceneOnTwoServers_IsOneCandidateNotTwoRivals()
    {
        // Pooling both servers' candidates used to make this "several matches" and skip the video.
        var scored = MatchScorer.Score(
            Local(File(1200, "/library/clip.mp4", ("phash", "a1b2c3d4e5f60718"))),
            [
                Candidate("stash-scene", endpoint: StashDb, fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 40)]),
                Candidate("tpdb-scene", endpoint: Tpdb, fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 3)]),
            ]);

        Assert.All(scored, candidate => Assert.True(candidate.Confidence >= Default));
        Assert.All(scored, candidate => Assert.DoesNotContain(candidate.Signals, signal => signal.Key == "rival"));
        Assert.Equal("tpdb-scene", Assert.Single(scored.Single(candidate => candidate.Match.Id == "stash-scene").SameSceneElsewhere).Id);
    }

    [Fact]
    public void ASharedFingerprintAlone_DoesNotMakeTwoServersRecordsOneScene()
    {
        // The same fingerprint on two differently titled, differently dated records: a fingerprint
        // submitted to the wrong record, or the footage released again as something else.
        var scored = MatchScorer.Score(
            Local(File(1200, "/library/clip.mp4", ("phash", "a1b2c3d4e5f60718"))),
            [
                Candidate("stash-scene", endpoint: StashDb, title: "Rare Beauty", date: "2015-11-13", fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 40)]),
                Candidate("tpdb-scene", endpoint: Tpdb, title: "Not That Many Days Left", date: "2020-11-22", fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 3)]),
            ]);

        Assert.All(scored, candidate => Assert.Empty(candidate.SameSceneElsewhere));
        Assert.All(scored, candidate => Assert.Contains(candidate.Signals, signal => signal.Key == "rival"));
    }

    [Fact]
    public void ASharedFingerprintAndAlikeTitles_AreOneScene()
    {
        Assert.True(MatchScorer.SameScene(
            Candidate("a", endpoint: StashDb, title: "Not that many days left...", fingerprints: [Phash("a1b2c3d4e5f60718", duration: 34, submissions: 2)]),
            Candidate("b", endpoint: Tpdb, title: "Jane Doe - Not That Many Days Left", fingerprints: [Phash("a1b2c3d4e5f60718", duration: 34, submissions: 2)])));
    }

    [Fact]
    public void TwoEntriesOnOneServerWithTheSameEvidence_AreLeftForAPerson()
    {
        // Two server entries for the same footage: fingerprints cannot choose between them.
        var scored = MatchScorer.Score(
            Local(File(1200, "/library/clip.mp4", ("phash", "a1b2c3d4e5f60718"))),
            [
                Candidate("first", title: "Release", fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 40)]),
                Candidate("second", title: "Re-release", fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 40)]),
            ]);

        Assert.All(scored, candidate => Assert.True(candidate.Confidence < Default));
        Assert.All(scored, candidate => Assert.Contains(candidate.Signals, signal => signal.Key == "rival"));
    }

    [Fact]
    public void AnUnlikelyOtherCandidate_DoesNotLowerAStrongOne()
    {
        // The second entry's fingerprint is far off in length: on its own it is a poor candidate, so it
        // must not be reported as a plausible rival to the first.
        var scored = MatchScorer.Score(
            Local(File(1200, "/library/clip.mp4", ("phash", "a1b2c3d4e5f60718"))),
            [
                Candidate("first", title: "Release", fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 40)]),
                Candidate("second", title: "Other", fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1500, submissions: 1)]),
            ]);

        var first = scored.Single(candidate => candidate.Match.Id == "first");
        Assert.DoesNotContain(first.Signals, signal => signal.Key == "rival");
        Assert.True(first.Confidence >= Default);
    }

    [Fact]
    public void TwoEntriesOnOneServer_TheFileNameCanDecide()
    {
        var scored = MatchScorer.Score(
            Local(File(1200, "/library/Studio One/Studio One - 2021-05-12 - Summer Afternoon.mp4", ("phash", "a1b2c3d4e5f60718"))),
            [
                Candidate("other", title: "Compilation Volume Nine", date: "2023-01-01", fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 40)]),
                Candidate("named", title: "Summer Afternoon", date: "2021-05-12", fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 40)]),
            ]);

        Assert.Equal("named", scored[0].Match.Id);
        Assert.True(scored[0].Confidence >= Default);
        Assert.True(scored[1].Confidence < 0.5);
    }

    [Fact]
    public void LoosePhash_NeedsSomethingElseToAgree()
    {
        // Distances 5 to 8 are where another scene's fingerprint turns up, even with a matching length.
        var fingerprints = new List<MetadataServerFingerprintDto> { Phash("a1b2c3d4e5f6071f", duration: 1200, submissions: 3) };
        var opaque = MatchScorer.Score(
            Local(File(1200, "/library/x9f3.mp4", ("phash", "a1b2c3d4e5f60700"))),
            [Candidate("scene", title: "Summer Afternoon", fingerprints: fingerprints)]);
        var named = MatchScorer.Score(
            Local(File(1200, "/library/Summer Afternoon.mp4", ("phash", "a1b2c3d4e5f60700"))),
            [Candidate("scene", title: "Summer Afternoon", fingerprints: fingerprints)]);

        Assert.True(opaque[0].Confidence < Default);
        Assert.True(named[0].Confidence >= Default);
    }

    [Fact]
    public void ACandidateWithNoFingerprintMatch_StopsAtTheCeiling_UnlessItsDurationIsTheFiles()
    {
        // Title, date, studio and the video's own URL all agree, but the scene is a minute longer than
        // the file: a search result like that is not applied at the default.
        var local = Local(File(1200, "/library/Studio One/Studio One - 2021-05-12 - Summer Afternoon.mp4", ("phash", "a1b2c3d4e5f60718"))) with
        {
            Urls = ["https://studio-one.example/scenes/summer-afternoon"],
        };
        MetadataServerVideoMatchDto Scene(int duration) => Candidate("scene", title: "Summer Afternoon", date: "2021-05-12", studio: "Studio One", duration: duration,
            urls: ["https://www.studio-one.example/scenes/summer-afternoon/"]);

        var longer = Assert.Single(MatchScorer.Score(local, [Scene(1260)]));
        Assert.Equal(MatchScorer.GuardedCeiling, longer.Confidence);
        Assert.Contains(longer.Signals, signal => signal.Key == "url");
        Assert.Contains(longer.Signals, signal => signal.Key == "ceiling-text");
        Assert.False(longer.HasFingerprintEvidence);

        var sameLength = Assert.Single(MatchScorer.Score(local, [Scene(1201)]));
        Assert.True(sameLength.Confidence > 0.95);
        Assert.DoesNotContain(sameLength.Signals, signal => signal.Key == "ceiling-text");
        Assert.False(sameLength.HasFingerprintEvidence);
    }

    [Fact]
    public void ASearchResultOfTheWrongLength_IsUnlikelyHoweverWellItsNameFits()
    {
        var scored = MatchScorer.Score(
            Local(File(1200, "/library/Studio One/Studio One - Summer Afternoon.mp4")),
            [Candidate("scene", title: "Summer Afternoon", studio: "Studio One", duration: 2400)]);

        Assert.True(Assert.Single(scored).Confidence < 0.2);
    }

    [Fact]
    public void WordsRunTogetherInAFileName_StillMatchATitle()
    {
        var scored = MatchScorer.Score(
            Local(File(1200, "/library/EvaExample_BustyInALoveSession_3840x2160_60fps.mp4")),
            [Candidate("scene", title: "Busty In A Love Session", duration: 1200)]);

        Assert.Contains(Assert.Single(scored).Signals, signal => signal.Key == "name-title");
    }

    [Fact]
    public void SearchTerms_TryJoinedWordsApart_ThenAsWritten()
    {
        var video = new Cove.Core.Entities.Video { Title = "BedTime Stories" };
        Assert.Equal(["Bed Time Stories", "BedTime Stories"], ResearchPlanner.BuildSearchTerms(video));
    }

    [Fact]
    public void ARejectedCandidate_ScoresZeroAndIsNoRival()
    {
        var local = Local(File(1200, "/library/clip.mp4", ("phash", "a1b2c3d4e5f60718"))) with
        {
            RejectedKeys = new HashSet<string> { MatchScorer.CandidateKey(StashDb, "wrong") },
        };
        var scored = MatchScorer.Score(local,
        [
            Candidate("wrong", title: "Wrong", fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 40)]),
            Candidate("right", title: "Right", fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 40)]),
        ]);

        Assert.Equal("right", scored[0].Match.Id);
        Assert.True(scored[0].Confidence >= Default);
        Assert.Equal(0, scored[1].Confidence);
        Assert.True(scored[1].Match.Rejected);
    }

    [Fact]
    public void ManyFingerprintCandidatesFromOneServer_AreAllHeldBack()
    {
        var candidates = Enumerable.Range(0, MatchScorer.MaxCredibleCandidatesPerServer + 1)
            .Select(index => Candidate($"scene-{index}", title: $"Scene {index}", fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 2)]))
            .ToList();

        var scored = MatchScorer.Score(Local(File(1200, "/library/clip.mp4", ("phash", "a1b2c3d4e5f60718"))), candidates);

        Assert.All(scored, candidate => Assert.True(candidate.Confidence <= 0.5));
    }

    [Fact]
    public void FolderNeighbours_OnlyEverCountInFavour()
    {
        var candidate = Candidate("scene", studio: "Studio One", studioLocalId: 7,
            fingerprints: [Phash("a1b2c3d4e5f60718", duration: 1200, submissions: 1)]);
        var file = File(1200, "/library/clip.mp4", ("phash", "a1b2c3d4e5f60718"));

        var alone = MatchScorer.Score(Local(file), [candidate])[0].Confidence;
        var consistentFolder = MatchScorer.Score(
            Local(file) with { LinkedSiblingCount = 10, SiblingStudioCounts = new Dictionary<int, int> { [7] = 9 } }, [candidate])[0].Confidence;
        var otherStudioFolder = MatchScorer.Score(
            Local(file) with { LinkedSiblingCount = 10, SiblingStudioCounts = new Dictionary<int, int> { [8] = 10 } }, [candidate])[0].Confidence;

        Assert.True(consistentFolder > alone);
        Assert.True(consistentFolder >= Default);
        Assert.Equal(alone, otherStudioFolder);
    }

    [Theory]
    [InlineData("https://www.site.example/view_video.php?viewkey=abc123&t=30", "http://site.example/view_video.php?viewkey=abc123")]
    [InlineData("https://site.example/scenes/one/", "https://www.SITE.example/scenes/one")]
    public void UrlIdentity_TreatsTheSamePageAsEqual(string left, string right)
        => Assert.Equal(MatchScorer.UrlIdentity(left), MatchScorer.UrlIdentity(right));

    [Theory]
    [InlineData("https://site.example/view_video.php?viewkey=abc123", "https://site.example/view_video.php?viewkey=zzz999")]
    [InlineData("https://site.example/scenes/one", "https://site.example/scenes/two")]
    public void UrlIdentity_KeepsDifferentPagesOfOneSiteApart(string left, string right)
        => Assert.NotEqual(MatchScorer.UrlIdentity(left), MatchScorer.UrlIdentity(right));

    [Fact]
    public void UrlIdentity_OfASiteRoot_IsNothing()
        => Assert.Equal(string.Empty, MatchScorer.UrlIdentity("https://site.example/"));

    [Theory]
    [InlineData("""{"URLs":["https://site.example/v/1"],"Code":"1"}""", false)]
    [InlineData("""{"URLs":["https://site.example/v/1"],"Title":"  "}""", false)]
    [InlineData("""{"URLs":["https://site.example/v/1"],"Performers":[]}""", false)]
    [InlineData("""{"URLs":["https://site.example/v/1"],"Title":"A title"}""", true)]
    [InlineData("""{"Performers":[{"Name":"Someone"}]}""", true)]
    public void AScrapeHoldingOnlyItsOwnUrl_DescribesNothing(string resultJson, bool describes)
        => Assert.Equal(describes, IdentifyJobService.ScrapeDescribesVideo(resultJson));

    [Fact]
    public void SecondServer_FillGaps_TakesListsOnlyWhereTheFirstHadNone()
    {
        var request = new MetadataServerVideoImportRequestDto { FieldStrategies = new Dictionary<string, string> { ["details"] = "ignore", ["title"] = "overwrite" } };
        var primary = Candidate("scene", studio: "Studio One") with { TagNames = ["Outdoor"], PerformerNames = [], Urls = [] };

        var fill = ResearchPlanner.BuildSecondaryImportConfig(request, primary, IdentifyMultipleServerModes.FillGaps).FieldStrategies!;

        // Never overwrites what the first server set, and keeps what the caller ignored ignored.
        Assert.Equal("merge", fill["title"]);
        Assert.Equal("ignore", fill["details"]);
        Assert.Equal("ignore", fill["studio"]);
        Assert.Equal("ignore", fill["tags"]);
        Assert.Equal("merge", fill["performers"]);
        Assert.Equal("merge", fill["urls"]);
    }

    [Fact]
    public void SecondServer_LeavesTheReviewsTypedValuesAlone()
    {
        var edits = new VideoReviewEditsDto { Details = "", StudioId = 7, ClearFields = ["date"] };
        var request = VideoHandEdits.Protect(new MetadataServerVideoImportRequestDto { Edits = edits }, VideoReviewEdits.FieldsOf(edits));

        var second = ResearchPlanner.BuildSecondaryImportConfig(request, Candidate("scene"), IdentifyMultipleServerModes.Merge);

        Assert.Null(second.Edits);
        Assert.Equal("ignore", second.FieldStrategies!["details"]);
        Assert.Equal("ignore", second.FieldStrategies!["date"]);
        Assert.Equal("ignore", second.FieldStrategies!["studio"]);
        Assert.Equal("merge", second.FieldStrategies!["title"]);
    }

    [Fact]
    public void SecondServer_Merge_AddsToLists_ButStillNeverASecondStudio()
    {
        var primary = Candidate("scene", studio: "Studio One") with { TagNames = ["Outdoor"], PerformerNames = ["Someone"], Urls = ["https://site.example/v/1"] };

        var merge = ResearchPlanner.BuildSecondaryImportConfig(new MetadataServerVideoImportRequestDto(), primary, IdentifyMultipleServerModes.Merge).FieldStrategies!;

        Assert.Equal("merge", merge["tags"]);
        Assert.Equal("merge", merge["performers"]);
        Assert.Equal("merge", merge["urls"]);
        Assert.Equal("ignore", merge["studio"]);
    }

    [Fact]
    public void ASearchResultMatchingOnlyTitleAndDuration_IsLeftForReview()
    {
        // A file named "Gag Ball Blondie And Squirt" in another performer's folder, and a search result
        // titled "Ball Gag" two seconds off its length: the search found it by those words, and nothing
        // else about the file says it is that scene.
        var local = Local(File(698.67, "/library/Rainbow/Gag Ball Blondie And Squirt.mp4", ("phash", "a1b2c3d4e5f60718")));

        var unsupported = Assert.Single(MatchScorer.Score(local, [Candidate("scene", title: "Ball Gag", studio: "Someone Else", duration: 697)]));
        Assert.Equal(MatchScorer.GuardedCeiling, unsupported.Confidence);
        Assert.Contains(unsupported.Signals, signal => signal.Key == "ceiling-text");

        // The same result from the studio the folder is named for is applied.
        var supported = Assert.Single(MatchScorer.Score(local, [Candidate("scene", title: "Ball Gag", studio: "Rainbow", duration: 697)]));
        Assert.True(supported.Confidence >= Default);
    }

    [Fact]
    public void AFingerprintOnASceneOfAnotherLength_NeedsTheFileNameToAgree()
    {
        // A 12 minute file whose fingerprint was submitted twice to a 41 minute scene. The fingerprint
        // shows only that someone attached such a file to the record.
        var fingerprints = new List<MetadataServerFingerprintDto> { Phash("a1b2c3d4e5f60700", 714, 2) };
        MetadataServerVideoMatchDto Scene() => Candidate("scene", title: "Two Visitors From Abroad", studio: "Studio One", duration: 2462, fingerprints: fingerprints);

        var unnamed = Assert.Single(MatchScorer.Score(
            Local(File(714, "/library/Rainbow/White Cop.mp4", ("phash", "a1b2c3d4e5f60700"))), [Scene()]));
        Assert.Equal(MatchScorer.GuardedCeiling, unnamed.Confidence);
        Assert.Contains(unnamed.Signals, signal => signal.Key == "scene-length");
        Assert.Contains(unnamed.Signals, signal => signal.Key == "ceiling-scene-length");

        // A cut of the scene that says so in its name is the right scene.
        var named = Assert.Single(MatchScorer.Score(
            Local(File(714, "/library/Studio One - Two Visitors From Abroad (cut).mp4", ("phash", "a1b2c3d4e5f60700"))), [Scene()]));
        Assert.True(named.Confidence >= Default);
        Assert.Contains(named.Signals, signal => signal.Key == "scene-length");
        Assert.DoesNotContain(named.Signals, signal => signal.Key == "ceiling-scene-length");

        // A scene of the file's own length is not questioned.
        var sameLength = Assert.Single(MatchScorer.Score(
            Local(File(714, "/library/Rainbow/White Cop.mp4", ("phash", "a1b2c3d4e5f60700"))),
            [Candidate("scene", title: "Two Visitors From Abroad", studio: "Studio One", duration: 715, fingerprints: fingerprints)]));
        Assert.True(sameLength.Confidence >= Default);
        Assert.DoesNotContain(sameLength.Signals, signal => signal.Key == "scene-length");

        // A scene listed under a minute out is questioned too: the fingerprint is the file's length
        // and the record is not, so the file may have been submitted to the wrong scene.
        MetadataServerVideoMatchDto NearlyTheLength() => Candidate("scene", title: "Two Visitors From Abroad", studio: "Studio One", duration: 773, fingerprints: fingerprints);
        var nearlyTheLength = Assert.Single(MatchScorer.Score(
            Local(File(714, "/library/Rainbow/White Cop.mp4", ("phash", "a1b2c3d4e5f60700"))), [NearlyTheLength()]));
        Assert.Equal(MatchScorer.GuardedCeiling, nearlyTheLength.Confidence);
        Assert.Contains(nearlyTheLength.Signals, signal => signal.Key == "scene-length" && signal.Weight == 0 && signal.Detail!.Contains("59 s"));
        Assert.Contains(nearlyTheLength.Signals, signal => signal.Key == "ceiling-scene-length");

        // The studio in the file name does not settle it: a wrong submission is usually to another
        // scene of the same studio or performer.
        var sameStudio = Assert.Single(MatchScorer.Score(
            Local(File(714, "/library/Studio One/White Cop.mp4", ("phash", "a1b2c3d4e5f60700"))), [NearlyTheLength()]));
        Assert.Equal(MatchScorer.GuardedCeiling, sameStudio.Confidence);

        // The scene's own title in the file name does.
        var titled = Assert.Single(MatchScorer.Score(
            Local(File(714, "/library/Two Visitors From Abroad.mp4", ("phash", "a1b2c3d4e5f60700"))), [NearlyTheLength()]));
        Assert.True(titled.Confidence >= Default);
        Assert.DoesNotContain(titled.Signals, signal => signal.Key == "ceiling-scene-length");

        // A few seconds out is how lengths are listed.
        var aFewSecondsOut = Assert.Single(MatchScorer.Score(
            Local(File(714, "/library/Rainbow/White Cop.mp4", ("phash", "a1b2c3d4e5f60700"))),
            [Candidate("scene", title: "Two Visitors From Abroad", studio: "Studio One", duration: 722, fingerprints: fingerprints)]));
        Assert.Equal(sameLength.Confidence, aFewSecondsOut.Confidence);
    }

    [Fact]
    public void AFileOfALengthFewSubmittedToTheScene_IsLeftForReviewEvenWhenNamed()
    {
        // The file names the scene, but the scene is twice as long and 40 of its 42 submissions are
        // that long: a cut of it, or the wrong episode of a series the name is shared with.
        var local = Local(File(714, "/library/Studio One - Two Visitors From Abroad.mp4", ("phash", "a1b2c3d4e5f60700")));
        var rare = Assert.Single(MatchScorer.Score(local,
        [
            Candidate("scene", title: "Two Visitors From Abroad", studio: "Studio One", duration: 1460,
                fingerprints: [Phash("a1b2c3d4e5f60700", 714, 2), Phash("ffff0000ffff0000", 1460, 40)]),
        ]));
        Assert.Equal(MatchScorer.GuardedCeiling, rare.Confidence);
        Assert.Contains(rare.Signals, signal => signal.Key == "ceiling-scene-length");

        // With most submissions the file's length, the record's listed length is what is out.
        var common = Assert.Single(MatchScorer.Score(local,
        [
            Candidate("scene", title: "Two Visitors From Abroad", studio: "Studio One", duration: 1460,
                fingerprints: [Phash("a1b2c3d4e5f60700", 714, 20), Phash("ffff0000ffff0000", 1460, 4)]),
        ]));
        Assert.True(common.Confidence >= Default);
    }

    [Fact]
    public void OfTwoScenesHoldingTheSameFile_TheOneOfItsLengthThatTheFileNamesIsChosen()
    {
        // The file was submitted to both scenes of one performer, far more often to the wrong one,
        // whose record lists another length.
        var local = Local(File(709, "/library/Studio One/029 - Goth Massive Storm.mp4", ("phash", "a1b2c3d4e5f60700")));
        var scored = MatchScorer.Score(local,
        [
            Candidate("wrong", title: "Different Release Entirely", studio: "Studio One", duration: 768, fingerprints: [Phash("a1b2c3d4e5f60700", 708, 28)]),
            Candidate("right", title: "Goth Massive Storm", studio: "Studio One", duration: 709, fingerprints: [Phash("a1b2c3d4e5f60700", 708, 3)]),
        ]);

        var right = scored[0];
        Assert.Equal("right", right.Match.Id);
        Assert.True(right.Confidence >= 0.9);
        var wrong = scored[1];
        Assert.True(wrong.Confidence < 0.1);
        Assert.Contains(wrong.Signals, signal => signal.Key == "scene-length-rival" && signal.Weight < 0);
        Assert.Contains(wrong.Signals, signal => signal.Key == "submissions-shared" && signal.Weight < 0);
        Assert.DoesNotContain(right.Signals, signal => signal.Key is "scene-length-rival" or "submissions-shared");
    }

    [Fact]
    public void BetweenTwoScenesTheFileNamesEqually_SubmissionsStillCount()
    {
        // One scene entered twice: the better-kept record is the one to link.
        var local = Local(File(709, "/library/Studio One/Goth Massive Storm.mp4", ("phash", "a1b2c3d4e5f60700")));
        var scored = MatchScorer.Score(local,
        [
            Candidate("stub", title: "Goth Massive Storm", studio: "Studio One", duration: 709, fingerprints: [Phash("a1b2c3d4e5f60700", 708, 1)]),
            Candidate("kept", title: "Goth Massive Storm", studio: "Studio One", duration: 709, fingerprints: [Phash("a1b2c3d4e5f60700", 708, 40)]),
        ]);

        Assert.Equal("kept", scored[0].Match.Id);
        Assert.All(scored, candidate => Assert.DoesNotContain(candidate.Signals, signal => signal.Key is "scene-length-rival" or "submissions-shared"));
    }

    [Fact]
    public void TwoScenesHoldingTheSameFile_EachSayWhatBothWouldScoreAlone()
    {
        var fingerprints = new List<MetadataServerFingerprintDto> { Phash("a1b2c3d4e5f60700", 714, 20) };
        var local = Local(File(714, "/library/Studio One/clip.mp4", ("phash", "a1b2c3d4e5f60700")));
        var scored = MatchScorer.Score(local,
        [
            Candidate("first", title: "Two Visitors From Abroad", studio: "Studio One", duration: 714, fingerprints: fingerprints),
            Candidate("second", title: "A Different Release", studio: "Studio One", duration: 714, fingerprints: fingerprints),
        ]);

        // The percentage on the row is the share; the line explaining it gives the score each would
        // have alone, so the two are not read as contradicting each other.
        Assert.All(scored, candidate =>
        {
            Assert.True(candidate.Confidence < 0.6);
            var rival = Assert.Single(candidate.Signals, signal => signal.Key == "rival");
            Assert.Contains("Scored alone this candidate would be", rival.Detail);
            Assert.Contains("share against it,", rival.Detail);
        });
    }

    [Fact]
    public void ASearchResultNumberedDifferentlyFromTheFile_CountsAgainstIt()
    {
        var local = Local(File(600, "/library/Studio One/Studio One - Behind The Scenes 2.mp4", ("phash", "a1b2c3d4e5f60718")));

        var scored = MatchScorer.Score(local,
        [
            Candidate("one", title: "Behind The Scenes 1", studio: "Studio One", duration: 600),
            Candidate("two", title: "Behind The Scenes 2", studio: "Studio One", duration: 601),
        ]);

        var one = scored.Single(candidate => candidate.Match.Id == "one");
        var two = scored.Single(candidate => candidate.Match.Id == "two");
        Assert.Contains(one.Signals, signal => signal.Key == "name-number" && signal.Weight < 0);
        Assert.DoesNotContain(two.Signals, signal => signal.Key == "name-number");
        // Both are the file's length, so the other still takes a little of the belief.
        Assert.True(two.Confidence > 0.9);
        Assert.True(one.Confidence < 0.1);
    }

    [Fact]
    public void APerformerOnTheVideoWhoIsNotInTheCast_LeavesTheCandidateForReview()
    {
        // The file is in the studio's folder, so title, duration and studio would apply the scene. The
        // video already has a performer, and the scene lists somebody else.
        var local = Local(File(698.67, "/library/Rainbow/Gag Ball Blondie And Squirt.mp4", ("phash", "a1b2c3d4e5f60718"))) with
        {
            AssignedPerformerIds = new HashSet<int> { 7 },
            PerformerNames = new Dictionary<int, IReadOnlyList<string>> { [7] = ["Destinationkat", "Kat D"] },
        };
        MetadataServerVideoMatchDto Scene(params MetadataServerEntityCandidateDto[] cast)
            => Candidate("scene", title: "Ball Gag", studio: "Rainbow", duration: 697, cast: cast.ToList());

        var someoneElse = Assert.Single(MatchScorer.Score(local, [Scene(Performer("Someone Else", 9))]));
        Assert.True(someoneElse.Confidence <= MatchScorer.GuardedCeiling);
        Assert.Contains(someoneElse.Signals, signal => signal.Key == "performers" && signal.Weight < 0);

        // Even a fingerprint match of the right length stops there: the submission may be wrong.
        var byFingerprint = Assert.Single(MatchScorer.Score(local,
        [
            Candidate("scene", title: "Ball Gag", studio: "Rainbow", duration: 699, cast: [Performer("Someone Else", 9)],
                fingerprints: [Phash("a1b2c3d4e5f60718", 699, 5)]),
        ]));
        Assert.Equal(MatchScorer.GuardedCeiling, byFingerprint.Confidence);
        Assert.Contains(byFingerprint.Signals, signal => signal.Key == "ceiling-cast");

        // The server's record of her is not tied to the library's and spells the name differently.
        var sameByName = Assert.Single(MatchScorer.Score(local, [Scene(Performer("Destination Kat"))]));
        Assert.True(sameByName.Confidence >= Default);
        Assert.Contains(sameByName.Signals, signal => signal.Key == "performers" && signal.Weight > 0);

        // The library knows her by a name the server lists only as an alias.
        var sameByAlias = Assert.Single(MatchScorer.Score(local, [Scene(Performer("Katherine D", 9) with { Aliases = ["DestinationKat"] })]));
        Assert.True(sameByAlias.Confidence >= Default);
        Assert.Contains(sameByAlias.Signals, signal => signal.Key == "performers" && signal.Weight > 0);

        // A longer form of the name is not agreement, and not somebody else either.
        var longerName = Assert.Single(MatchScorer.Score(local, [Scene(Performer("Destinationkat Official"))]));
        Assert.True(longerName.Confidence >= Default);
        Assert.DoesNotContain(longerName.Signals, signal => signal.Key is "performers" or "ceiling-cast");

        // A scene that lists no cast says nothing either way.
        var noCast = Assert.Single(MatchScorer.Score(local, [Scene()]));
        Assert.True(noCast.Confidence >= Default);
        Assert.DoesNotContain(noCast.Signals, signal => signal.Key is "performers" or "ceiling-cast");
    }

    [Fact]
    public void ASuggestedFaceInTheCast_SupportsASearchResult()
    {
        // Title and duration alone are left for review; the face recognised in the video is who the
        // scene lists, which the search did not select on.
        var plain = Local(File(698.67, "/library/misc/Gag Ball Blondie And Squirt.mp4", ("phash", "a1b2c3d4e5f60718")));
        var withFace = plain with
        {
            SuggestedFacePerformerIds = new HashSet<int> { 7 },
            PerformerNames = new Dictionary<int, IReadOnlyList<string>> { [7] = ["Rainbow"] },
        };
        var scene = Candidate("scene", title: "Ball Gag", duration: 697, cast: [Performer("Rainbow", 7)]);
        var other = Candidate("scene", title: "Ball Gag", duration: 697, cast: [Performer("Someone Else", 9)]);

        Assert.Equal(MatchScorer.GuardedCeiling, Assert.Single(MatchScorer.Score(plain, [scene])).Confidence);
        var supported = Assert.Single(MatchScorer.Score(withFace, [scene]));
        Assert.True(supported.Confidence >= Default);
        Assert.Contains(supported.Signals, signal => signal.Key == "faces" && signal.Weight > 0);

        // A suggestion nobody confirmed counts against a cast of somebody else, without the hard stop a
        // performer a person assigned gives.
        var against = Assert.Single(MatchScorer.Score(withFace, [other]));
        Assert.True(against.Confidence < Assert.Single(MatchScorer.Score(plain, [other])).Confidence);
        Assert.Contains(against.Signals, signal => signal.Key == "faces" && signal.Weight < 0);
        Assert.DoesNotContain(against.Signals, signal => signal.Key == "ceiling-cast");
    }

    [Fact]
    public void APerformerKnownSeveralWays_CountsOnce()
    {
        // Named in the file, assigned to the video and recognised by face: still one fact, shared by
        // every scene she is in.
        var named = Local(File(600, "/library/Jane Roe/Jane Roe - Some Other Words.mp4", ("phash", "a1b2c3d4e5f60718")));
        var everyWay = named with
        {
            AssignedPerformerIds = new HashSet<int> { 7 },
            SuggestedFacePerformerIds = new HashSet<int> { 7 },
            PerformerNames = new Dictionary<int, IReadOnlyList<string>> { [7] = ["Jane Roe"] },
        };
        var scene = Candidate("scene", title: "Unrelated Title", duration: 600, cast: [Performer("Jane Roe", 7)]) with { PerformerNames = ["Jane Roe"] };

        var once = Assert.Single(MatchScorer.Score(named, [scene]));
        var thrice = Assert.Single(MatchScorer.Score(everyWay, [scene]));
        Assert.Contains(once.Signals, signal => signal.Key == "name-performers" && signal.Weight > 0);
        Assert.Equal(once.Confidence, thrice.Confidence);
    }

    [Fact]
    public void AVideoWithNoPerformersAndNoFaces_IsScoredWithoutRegardToTheCast()
    {
        var local = Local(File(600, "/library/Studio One/Studio One - A Scene.mp4", ("phash", "a1b2c3d4e5f60718")));

        var withCast = Assert.Single(MatchScorer.Score(local, [Candidate("scene", title: "A Scene", studio: "Studio One", duration: 600, cast: [Performer("Someone", 9)])]));
        var withoutCast = Assert.Single(MatchScorer.Score(local, [Candidate("scene", title: "A Scene", studio: "Studio One", duration: 600)]));

        Assert.Equal(withoutCast.Confidence, withCast.Confidence);
        Assert.DoesNotContain(withCast.Signals, signal => signal.Key is "performers" or "faces" or "ceiling-cast");
    }

    [Fact]
    public void ALinkTheEvidenceContradicts_IsQuestionedAndScoredWithoutTheLink()
    {
        // The file was submitted to two scenes. The video is linked to the one the file does not
        // name; the other carries the file's title and date.
        var file = File(1136, "/library/Studio Two/Studio Two - 2018-07-19 - Plenty Of Action.mp4", ("phash", "a1b2c3d4e5f60700"));
        var linkedKey = MatchScorer.CandidateKey(StashDb, "linked");
        var local = Local(file) with
        {
            LinkedKeys = new HashSet<string> { linkedKey },
            // Put there by the link, so it cannot speak for it.
            Urls = ["https://studio-one.example/scene/1"],
        };
        var candidates = new List<MetadataServerVideoMatchDto>
        {
            Candidate("linked", title: "An Older Release", studio: "Studio One", date: "2012-05-17", duration: 1136,
                urls: ["https://studio-one.example/scene/1"], fingerprints: [Phash("a1b2c3d4e5f60700", 1136, 4)]),
            Candidate("other", title: "Plenty of Action", studio: "Studio Two", date: "2018-07-19", duration: 1136,
                fingerprints: [Phash("a1b2c3d4e5f60700", 1136, 6)]),
        };

        var scored = MatchScorer.Score(local, candidates);

        var top = scored[0];
        Assert.Equal("other", top.Match.Id);
        Assert.True(top.Confidence >= Default);
        Assert.False(top.LinkQuestioned);
        Assert.Contains(top.Signals, signal => signal.Key == "link-questioned");
        var replaced = Assert.Single(top.Match.ReplacesLinks!);
        Assert.Equal((StashDb, "linked"), (replaced.Endpoint, replaced.RemoteId));

        var linked = scored[1];
        Assert.True(linked.LinkQuestioned);
        Assert.True(linked.Confidence < 0.5);
        Assert.DoesNotContain(linked.Signals, signal => signal.Key is "linked" or "url");
        Assert.Null(linked.Match.ReplacesLinks);
    }

    [Fact]
    public void ALinkNothingBetterContradicts_IsKept()
    {
        var file = File(1136, "/library/clip-0042.mp4", ("phash", "a1b2c3d4e5f60700"));
        var local = Local(file) with { LinkedKeys = new HashSet<string> { MatchScorer.CandidateKey(StashDb, "linked") } };

        // A rival holding the same file that the file name says nothing for: no better than the link.
        var scored = MatchScorer.Score(local,
        [
            Candidate("linked", title: "An Older Release", studio: "Studio One", duration: 1136, fingerprints: [Phash("a1b2c3d4e5f60700", 1136, 4)]),
            Candidate("other", title: "Plenty of Action", studio: "Studio Two", duration: 1136, fingerprints: [Phash("a1b2c3d4e5f60700", 1136, 6)]),
        ]);

        Assert.Equal("linked", scored[0].Match.Id);
        Assert.Contains(scored[0].Signals, signal => signal.Key == "linked");
        Assert.All(scored, candidate =>
        {
            Assert.False(candidate.LinkQuestioned);
            Assert.Null(candidate.Match.ReplacesLinks);
            Assert.DoesNotContain(candidate.Signals, signal => signal.Key == "link-questioned");
        });
    }

    [Fact]
    public void ABetterKeptRecordOfTheLinkedScene_DoesNotQuestionTheLink()
    {
        // One release entered twice on a server: the link is to the right scene either way.
        var file = File(1136, "/library/Studio Two - Plenty Of Action.mp4", ("phash", "a1b2c3d4e5f60700"));
        var local = Local(file) with { LinkedKeys = new HashSet<string> { MatchScorer.CandidateKey(StashDb, "stub") } };

        var scored = MatchScorer.Score(local,
        [
            Candidate("stub", title: "Plenty of Action", studio: "Studio Two", date: "2018-07-19", duration: 1136, fingerprints: [Phash("a1b2c3d4e5f60700", 1136, 1)]),
            Candidate("kept", title: "Plenty Of Action!", studio: "Studio Two", date: "2018-07-19", duration: 1137, fingerprints: [Phash("a1b2c3d4e5f60700", 1136, 45)]),
        ]);

        Assert.Equal("stub", scored[0].Match.Id);
        Assert.All(scored, candidate => Assert.False(candidate.LinkQuestioned));
    }

    [Fact]
    public void ApplyingTheSceneThatReplacesALink_RemovesOnlyThatLinkOnOtherServers()
    {
        var video = new Cove.Core.Entities.Video { Id = 1 };
        video.RemoteIds.Add(new Cove.Core.Entities.VideoRemoteId { Endpoint = StashDb, RemoteId = "wrong" });
        video.RemoteIds.Add(new Cove.Core.Entities.VideoRemoteId { Endpoint = Tpdb, RemoteId = "applied" });
        video.RemoteIds.Add(new Cove.Core.Entities.VideoRemoteId { Endpoint = "https://third.example/graphql", RemoteId = "untouched" });
        var replaces = new List<MatchServerRecordDto>
        {
            new() { Endpoint = StashDb, RemoteId = "wrong" },
            // The applied record's own server already holds the new id.
            new() { Endpoint = Tpdb, RemoteId = "applied" },
        };

        var removed = ResearchPlanner.RemoveReplacedLinks(video, new MetadataServerVideoImportRequestDto { Endpoint = Tpdb, VideoId = "applied", ReplacesLinks = replaces });

        Assert.Equal(1, removed);
        Assert.Equal(["applied", "untouched"], video.RemoteIds.Select(link => link.RemoteId).Order());

        // A link that has changed since the candidates were scored is not the one that was doubted.
        video.RemoteIds.Add(new Cove.Core.Entities.VideoRemoteId { Endpoint = StashDb, RemoteId = "relinked-since" });
        Assert.Equal(0, ResearchPlanner.RemoveReplacedLinks(video, new MetadataServerVideoImportRequestDto { Endpoint = Tpdb, VideoId = "applied", ReplacesLinks = replaces }));
    }

    private static MatchLocalVideo Local(params MatchLocalFile[] files) => new() { VideoId = 1, Files = files };

    private static MatchLocalFile File(double duration, string path, params (string Type, string Value)[] fingerprints)
        => new(duration, path, fingerprints.Select(fingerprint => new MatchLocalFingerprint(fingerprint.Type, fingerprint.Value)).ToList());

    private static MetadataServerFingerprintDto Phash(string hash, int? duration, int submissions)
        => new("PHASH", hash, duration) { Submissions = submissions };

    private static MetadataServerVideoMatchDto Candidate(
        string id,
        string endpoint = StashDb,
        string? title = "Scene",
        string? date = null,
        string? studio = null,
        int? studioLocalId = null,
        int? duration = null,
        List<string>? urls = null,
        List<MetadataServerFingerprintDto>? fingerprints = null,
        List<MetadataServerEntityCandidateDto>? cast = null)
        => new(
            Endpoint: endpoint,
            MetadataServerName: endpoint == StashDb ? "StashDB" : "TPDB",
            Id: id,
            Title: title,
            Code: null,
            Date: date,
            Director: null,
            Details: null,
            StudioName: studio,
            ImageUrl: null,
            Duration: duration,
            PerformerNames: [],
            TagNames: [],
            Urls: urls ?? [],
            FingerprintAlgorithms: [],
            MatchCount: 0,
            Fingerprints: fingerprints ?? [],
            StudioCandidate: studio == null ? null : new MetadataServerEntityCandidateDto("studio-remote", studio, studioLocalId != null, studioLocalId),
            PerformerCandidates: cast ?? [],
            TagCandidates: []);

    private static MetadataServerEntityCandidateDto Performer(string name, int? localId = null)
        => new($"remote-{name}", name, localId != null, localId);
}
