using Cove.Core.Entities;
using Cove.Core.Enums;
using Cove.Core.Interfaces;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;

namespace Cove.Tests;

[RequiresPostgres]
public class FaceRelatedPerformerFilterTests
{
    private const int LinkedFemale = 9101;
    private const int LinkedMale = 9102;
    private const int LinkedNoGender = 9103;
    private const int SuggestedFemale = 9104;
    private const int SuggestedMale = 9105;
    private const int NoSuggestion = 9106;
    private const int ReferenceOnlySuggestion = 9107;
    private const int DecidedSuggestedFemale = 9108;
    private const int LinkedMaleWithStaleFemaleSuggestion = 9109;

    // The nested performer filter is matched against the linked performer, or for an unlinked face the
    // local performer of the top suggestion the row shows. A face with no such performer has nothing to
    // match: "none" leaves it out too, and only the legacy exclude flag keeps it.
    [Theory]
    [InlineData(RelatedFilterMode.AtLeastOne, false, null, new[] { LinkedFemale, SuggestedFemale })]
    [InlineData(RelatedFilterMode.Every, false, null, new[] { LinkedFemale, SuggestedFemale })]
    [InlineData(RelatedFilterMode.AtLeastOne, false, true, new[] { LinkedFemale })]
    [InlineData(RelatedFilterMode.AtLeastOne, false, false, new[] { SuggestedFemale })]
    [InlineData(RelatedFilterMode.None, false, null, new[] { LinkedMale, LinkedNoGender, SuggestedMale, LinkedMaleWithStaleFemaleSuggestion })]
    [InlineData(RelatedFilterMode.AtLeastOne, true, null, new[] { LinkedMale, LinkedNoGender, SuggestedMale, NoSuggestion, ReferenceOnlySuggestion, DecidedSuggestedFemale, LinkedMaleWithStaleFemaleSuggestion })]
    public async Task MatchesTheLinkedOrSuggestedPerformer(RelatedFilterMode mode, bool exclude, bool? linked, int[] expectedFaceIds)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var fixture = await EntityListSortBehaviorHarnessTests.SortHarnessFixture.CreateAsync();
        fixture.ActivatePrincipal();
        var db = fixture.Context;
        var userId = db.CurrentPrincipalForReadOptimization!.UserId!.Value;

        var female = new Performer { Id = 9001, Name = "Gender Female", Gender = GenderEnum.Female };
        var male = new Performer { Id = 9002, Name = "Gender Male", Gender = GenderEnum.Male };
        var unknown = new Performer { Id = 9003, Name = "Gender Unknown" };
        db.AddRange(female, male, unknown);
        db.AddRange(
            new Face { Id = LinkedFemale, Performer = female },
            new Face { Id = LinkedMale, Performer = male },
            new Face { Id = LinkedNoGender, Performer = unknown },
            Suggested(SuggestedFemale, female.Id, female.Id),
            Suggested(SuggestedMale, male.Id, male.Id),
            new Face { Id = NoSuggestion },
            // A provider's reference performer that has no local performer yet.
            Suggested(ReferenceOnlySuggestion, -5, null),
            // This user rejected the stored suggestion, so the row no longer shows that performer.
            Suggested(DecidedSuggestedFemale, female.Id, female.Id),
            new Face { Id = LinkedMaleWithStaleFemaleSuggestion, Performer = male, TopSuggestionPerformerId = female.Id, TopSuggestionLocalPerformerId = female.Id, TopSuggestionConfidence = 90 });
        await db.SaveChangesAsync(ct);
        db.Add(new FaceSuggestionDecision { FaceId = DecidedSuggestedFemale, PerformerId = female.Id, UserId = userId, Decision = FaceSuggestionDecisionValues.Reject });
        await db.SaveChangesAsync(ct);

        var (items, totalCount) = await new FaceRepository(db).FindAsync(
            new FaceFilter
            {
                Ids = [LinkedFemale, LinkedMale, LinkedNoGender, SuggestedFemale, SuggestedMale, NoSuggestion, ReferenceOnlySuggestion, DecidedSuggestedFemale, LinkedMaleWithStaleFemaleSuggestion],
                PerformerFilterCriterion = new RelatedFilterCriterion<PerformerFilter>
                {
                    ObjectFilter = new PerformerFilter { GenderCriterion = new StringCriterion { Modifier = CriterionModifier.Equals, Value = "Female" } },
                    Mode = mode,
                    Exclude = exclude,
                },
                LinkedCriterion = linked.HasValue ? new BoolCriterion { Value = linked.Value } : null,
            },
            new FindFilter { Page = 1, PerPage = 50 },
            ct);

        Assert.Equal(expectedFaceIds.Order(), items.Select(face => face.Id).Order());
        Assert.Equal(expectedFaceIds.Length, totalCount);
        Assert.All(items.Where(face => face.PerformerId != null), face => Assert.NotNull(face.Performer));
    }

    private static Face Suggested(int id, int performerId, int? localPerformerId)
        => new()
        {
            Id = id,
            TopSuggestionPerformerId = performerId,
            TopSuggestionLocalPerformerId = localPerformerId,
            TopSuggestionConfidence = 90,
            TopSuggestionComputedAt = DateTime.UtcNow,
        };
}
