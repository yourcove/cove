using Cove.Api.Services.Matching;
using Cove.Core.Entities;

namespace Cove.Tests;

// The confidence Research gives a metadata server's record of a performer, studio or tag.
public sealed class EntityMatchScorerTests
{
    private const string Server = "https://one.example/graphql";
    private const string OtherServer = "https://two.example/graphql";
    private const double Threshold = 0.95;

    private static EntityMatchLocal Performer(string name = "Jane Example") => new() { Kind = EntityKinds.Performer, Name = name };

    private static EntityMatchCandidate Candidate(string id, string name, string endpoint = Server)
        => new(endpoint, endpoint == Server ? "One" : "Two", id, name);

    private static ScoredEntityMatch Only(EntityMatchLocal local, EntityMatchCandidate candidate)
        => Assert.Single(EntityMatchScorer.Score(local, [candidate]));

    [Fact]
    public void TheOnlyRecordOfAFullName_IsSureEnoughToApply()
    {
        var scored = Only(Performer(), Candidate("a", "jane example"));

        Assert.True(scored.Confidence >= Threshold, $"{scored.Confidence:P1}");
        Assert.Contains(scored.Signals, signal => signal.Key == "name" && signal.Weight > 0);
    }

    [Fact]
    public void AOneWordPerformerName_StopsAtTheCeilingUntilSomethingElseAgrees()
    {
        var alone = Only(Performer("Jane"), Candidate("a", "Jane"));
        var withBirthDate = Only(
            Performer("Jane") with { BirthDate = "1990-04-02" },
            Candidate("a", "Jane") with { BirthDate = "1990-04-02" });

        Assert.Equal(MatchScorer.GuardedCeiling, alone.Confidence);
        Assert.Contains(alone.Signals, signal => signal.Key == "ceiling-name");
        Assert.True(withBirthDate.Confidence >= Threshold);
    }

    [Fact]
    public void AOneWordName_IsEnoughForATagAndAStudio()
    {
        var tag = Only(new EntityMatchLocal { Kind = EntityKinds.Tag, Name = "Outdoor" }, Candidate("t", "outdoor"));
        var studio = Only(new EntityMatchLocal { Kind = EntityKinds.Studio, Name = "Example" }, Candidate("s", "Example"));

        Assert.True(tag.Confidence >= Threshold);
        Assert.True(studio.Confidence >= Threshold);
    }

    [Fact]
    public void ANameThatIsOnlyAnAliasOfTheRecord_IsLeftForAPerson()
    {
        var scored = Only(Performer(), Candidate("a", "Janet Sample") with { Aliases = ["Jane Example"] });

        Assert.True(scored.Confidence < Threshold);
        Assert.True(scored.Confidence > 0.5);
        Assert.Contains(scored.Signals, signal => signal.Key == "name-alias");
    }

    [Fact]
    public void ARecordOfAnotherName_IsUnlikely()
    {
        var scored = Only(Performer(), Candidate("a", "Jane Exemplar"));

        Assert.True(scored.Confidence < 0.05);
        Assert.Contains(scored.Signals, signal => signal.Key == "name-differs");
    }

    [Fact]
    public void TwoRecordsOfOneNameOnAServer_ShareTheBeliefAndNeitherIsApplied()
    {
        var scored = EntityMatchScorer.Score(Performer(), [Candidate("a", "Jane Example"), Candidate("b", "Jane Example")]);

        Assert.All(scored, candidate =>
        {
            Assert.InRange(candidate.Confidence, 0.4, 0.6);
            Assert.Contains(candidate.Signals, signal => signal.Key == "rival");
        });
    }

    [Fact]
    public void ABirthDateTellsTwoRecordsOfOneNameApart()
    {
        var scored = EntityMatchScorer.Score(
            Performer() with { BirthDate = "1990-04-02" },
            [
                Candidate("wrong", "Jane Example") with { BirthDate = "1985-01-01" },
                Candidate("right", "Jane Example") with { BirthDate = "1990-04-02" },
            ]);

        Assert.Equal("right", scored[0].Candidate.Id);
        Assert.True(scored[0].Confidence >= Threshold);
        Assert.True(scored[1].Confidence < 0.1);
    }

    [Theory]
    [InlineData("1990", "1990-04-02", "Same birth year")]
    [InlineData("1990-04", "1990-04-02", "Same birth month")]
    [InlineData("1990-04-02", "1990-04-02", "Same birth date")]
    public void ABirthDateIsComparedAsPreciselyAsBothSidesKnowIt(string local, string remote, string label)
    {
        var scored = Only(Performer() with { BirthDate = local }, Candidate("a", "Jane Example") with { BirthDate = remote });

        Assert.Contains(scored.Signals, signal => signal.Key == "birthdate" && signal.Label == label && signal.Weight > 0);
    }

    [Theory]
    [InlineData("disambiguation")]
    [InlineData("birthdate")]
    [InlineData("gender")]
    public void ARecordThatContradictsTheLibrary_StopsAtTheCeilingWhateverElseAgrees(string field)
    {
        var local = Performer() with { Urls = ["https://example.com/jane-example"], Disambiguation = "the first", BirthDate = "1990-04-02", Gender = "Female" };
        var candidate = Candidate("a", "Jane Example") with
        {
            Urls = ["https://www.example.com/jane-example/"],
            Disambiguation = field == "disambiguation" ? "the second" : "The First",
            BirthDate = field == "birthdate" ? "1991-04-02" : "1990-04-02",
            Gender = field == "gender" ? "MALE" : "FEMALE",
        };

        var scored = Only(local, candidate);

        Assert.True(scored.Confidence <= MatchScorer.GuardedCeiling);
        Assert.Contains(scored.Signals, signal => signal.Key == field && signal.Weight < 0);
    }

    [Fact]
    public void ASharedPageUrl_CountsForAPerformer_AndASharedSiteForAStudio()
    {
        var performer = Only(
            Performer("Jane") with { Urls = ["https://example.com/models/jane"] },
            Candidate("a", "Jane") with { Urls = ["https://www.example.com/models/jane/"] });
        var otherPage = Only(
            Performer("Jane") with { Urls = ["https://example.com/models/jane"] },
            Candidate("a", "Jane") with { Urls = ["https://example.com/models/janet"] });
        var studio = Only(
            new EntityMatchLocal { Kind = EntityKinds.Studio, Name = "Example Films", Urls = ["https://www.example.com/"] },
            Candidate("s", "Example") with { Aliases = ["Example Films"], Urls = ["https://example.com"] });

        Assert.Contains(performer.Signals, signal => signal.Key == "url");
        Assert.True(performer.Confidence >= Threshold);
        Assert.DoesNotContain(otherPage.Signals, signal => signal.Key == "url");
        Assert.Contains(studio.Signals, signal => signal.Key == "url");
        Assert.True(studio.Confidence >= Threshold);
    }

    [Fact]
    public void TheLinkedVideos_TellTwoRecordsOfOneNameApart()
    {
        var local = Performer() with
        {
            ScenesChecked = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [Server] = 3 },
            SceneVotes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase) { [MatchScorer.CandidateKey(Server, "right")] = 2 },
        };

        var scored = EntityMatchScorer.Score(local, [Candidate("wrong", "Jane Example"), Candidate("right", "Jane Example")]);

        Assert.Equal("right", scored[0].Candidate.Id);
        Assert.True(scored[0].Confidence >= Threshold, $"{scored[0].Confidence:P1}");
        Assert.Contains(scored[0].Signals, signal => signal.Key == "linked-scenes" && signal.Weight > 0);
        Assert.Contains(scored[1].Signals, signal => signal.Key == "linked-scenes" && signal.Weight < 0);
    }

    [Fact]
    public void ARejectedRecord_ScoresZeroAndIsNoRival()
    {
        var local = Performer() with { RejectedKeys = new HashSet<string> { MatchScorer.CandidateKey(Server, "no") } };

        var scored = EntityMatchScorer.Score(local, [Candidate("no", "Jane Example"), Candidate("yes", "Jane Example")]);

        Assert.Equal("yes", scored[0].Candidate.Id);
        Assert.True(scored[0].Confidence >= Threshold);
        Assert.True(scored[1].Rejected);
        Assert.Equal(0, scored[1].Confidence);
    }

    [Fact]
    public void TheLinkedRecord_IsTrustedOverAnotherOfTheSameName()
    {
        var local = Performer() with { LinkedKeys = new HashSet<string> { MatchScorer.CandidateKey(Server, "linked") } };

        var scored = EntityMatchScorer.Score(local, [Candidate("other", "Jane Example"), Candidate("linked", "Jane Example")]);

        Assert.Equal("linked", scored[0].Candidate.Id);
        Assert.True(scored[0].Linked);
        Assert.True(scored[0].Confidence >= 0.99);
        Assert.True(scored[1].Confidence < Threshold);
    }

    [Fact]
    public void TheLinkedRecord_StaysTrustedWhenTheServerRenamedOrCorrectedIt()
    {
        var local = Performer() with
        {
            BirthDate = "1990-04-02",
            Gender = "Female",
            LinkedKeys = new HashSet<string> { MatchScorer.CandidateKey(Server, "linked") },
        };

        var scored = Only(local, Candidate("linked", "Jane Renamed") with { BirthDate = "1991-04-02", Gender = "MALE" });

        Assert.True(scored.Confidence >= Threshold, $"{scored.Confidence:P1}");
        Assert.All(scored.Signals.Where(signal => signal.Key is "name-differs" or "birthdate" or "gender"), signal => Assert.Equal(0, signal.Weight));
        Assert.Contains(scored.Signals, signal => signal.Key == "name-differs");
    }

    [Fact]
    public void ADeletedRecord_IsNeverSureEnoughToApply()
    {
        var scored = Only(Performer(), Candidate("a", "Jane Example") with { Deleted = true });

        Assert.True(scored.Confidence <= 0.5);
        Assert.Contains(scored.Signals, signal => signal.Key == "ceiling-deleted");
    }

    [Fact]
    public void TheSamePerformerOnTwoServers_IsOneCandidateNotARival()
    {
        var scored = EntityMatchScorer.Score(Performer(), [Candidate("a", "Jane Example"), Candidate("b", "Jane Example", OtherServer)]);

        Assert.All(scored, candidate =>
        {
            Assert.True(candidate.Confidence >= Threshold);
            Assert.Single(candidate.SameElsewhere);
            Assert.DoesNotContain(candidate.Signals, signal => signal.Key == "rival");
        });
    }

    [Fact]
    public void RecordsOnTwoServersWithDifferentBirthDates_AreDifferentPerformers()
    {
        var first = Candidate("a", "Jane Example") with { BirthDate = "1990-04-02" };
        var second = Candidate("b", "Jane Example", OtherServer) with { BirthDate = "1985-01-01" };

        Assert.False(EntityMatchScorer.SameRecord(EntityKinds.Performer, first, second));
        Assert.True(EntityMatchScorer.SameRecord(EntityKinds.Performer, first, second with { BirthDate = "1990" }));
        Assert.True(EntityMatchScorer.SameRecord(EntityKinds.Tag, Candidate("a", "Outdoor"), Candidate("b", "outdoor", OtherServer)));
        // One server telling its two Janes apart says nothing about the other server's only Jane.
        Assert.True(EntityMatchScorer.SameRecord(EntityKinds.Performer, first, second with { BirthDate = null, Disambiguation = "the dancer" }));
        Assert.False(EntityMatchScorer.SameRecord(
            EntityKinds.Performer,
            first with { Disambiguation = "the singer" },
            second with { BirthDate = null, Disambiguation = "the dancer" }));
    }

    [Fact]
    public void AStudioParent_SupportsOrCountsAgainstTheRecord()
    {
        var local = new EntityMatchLocal { Kind = EntityKinds.Studio, Name = "Example", ParentName = "Example Network" };

        var same = Only(local, Candidate("s", "Example") with { ParentName = "example network" });
        var other = Only(local, Candidate("s", "Example") with { ParentName = "Another Network" });

        Assert.Contains(same.Signals, signal => signal.Key == "parent" && signal.Weight > 0);
        Assert.Contains(other.Signals, signal => signal.Key == "parent" && signal.Weight < 0);
        Assert.True(same.Confidence > other.Confidence);
    }
}
