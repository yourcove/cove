using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;

namespace Cove.Tests;

/// <summary>The Videos list's Research filters: what the last run stored, and how sure its best candidate was.</summary>
public sealed class VideoResearchFilterTests
{
    [Fact]
    [RequiresPostgres]
    public async Task ConfidenceRanges_FollowTheShownPercentAndNeitherOverlapNorLeaveAGap()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var context = new CoveContext(database.CreateOptions());
        // 7 has a result without a confidence and 8 no result at all.
        double?[] confidences = [1, 0.95, 0.9499, 0.80, 0.7999, 0.4999, null];
        context.Videos.AddRange(Enumerable.Range(1, 8).Select(id => new Video { Id = id, Title = $"Video {id}" }));
        context.VideoMatchResults.AddRange(confidences.Select((confidence, index) => new VideoMatchResult
        {
            VideoId = index + 1,
            RunId = "run",
            Outcome = confidence == null ? VideoMatchOutcomes.NoCandidates : VideoMatchOutcomes.BelowThreshold,
            BestConfidence = confidence,
        }));
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var repository = new VideoRepository(context);

        async Task<List<int>> FindAsync(VideoFilter filter)
            => [.. (await repository.FindIdsAsync(filter, new FindFilter(), int.MaxValue, TestContext.Current.CancellationToken)).Order()];
        Task<List<int>> ConfidenceAsync(CriterionModifier modifier, int value, int? value2 = null)
            => FindAsync(new VideoFilter { ResearchConfidenceCriterion = new IntCriterion { Modifier = modifier, Value = value, Value2 = value2 } });

        Assert.Equal([1, 2], await ConfidenceAsync(CriterionModifier.Between, 95, 100));
        Assert.Equal([3, 4], await ConfidenceAsync(CriterionModifier.Between, 80, 94));
        Assert.Equal([5], await ConfidenceAsync(CriterionModifier.Between, 50, 79));
        Assert.Equal([6], await ConfidenceAsync(CriterionModifier.Between, 0, 49));
        Assert.Equal([3], await ConfidenceAsync(CriterionModifier.Equals, 94));
        Assert.Equal([1], await ConfidenceAsync(CriterionModifier.GreaterThan, 95));
        Assert.Equal([5, 6], await ConfidenceAsync(CriterionModifier.LessThan, 80));
        Assert.Equal([1, 2, 5, 6, 7, 8], await ConfidenceAsync(CriterionModifier.NotBetween, 80, 94));

        Assert.Equal([8], await FindAsync(new VideoFilter
        {
            ResearchOutcomeCriterion = new StringCriterion { Value = VideoMatchOutcomes.NoStoredResult },
        }));
        // Waiting is asked apart from the confidence and combines with it.
        await context.VideoMatchResults.Where(result => result.VideoId == 1).ExecuteUpdateAsync(
            set => set.SetProperty(result => result.Outcome, VideoMatchOutcomes.WouldApply), TestContext.Current.CancellationToken);
        await context.VideoMatchResults.Where(result => result.VideoId == 3).ExecuteUpdateAsync(
            set => set.SetProperty(result => result.Outcome, VideoMatchOutcomes.Applied), TestContext.Current.CancellationToken);
        Assert.Equal([1, 2, 4, 5, 6], await FindAsync(new VideoFilter { ResearchWaitingCriterion = new BoolCriterion { Value = true } }));
        Assert.Equal([3, 7, 8], await FindAsync(new VideoFilter { ResearchWaitingCriterion = new BoolCriterion { Value = false } }));
        Assert.Equal([4], await FindAsync(new VideoFilter
        {
            ResearchWaitingCriterion = new BoolCriterion { Value = true },
            ResearchConfidenceCriterion = new IntCriterion { Modifier = CriterionModifier.Between, Value = 80, Value2 = 94 },
        }));
        Assert.Equal([2], await FindAsync(new VideoFilter
        {
            ResearchOutcomeCriterion = new StringCriterion { Value = VideoMatchOutcomes.BelowThreshold },
            ResearchConfidenceCriterion = new IntCriterion { Modifier = CriterionModifier.Between, Value = 95, Value2 = 100 },
        }));
    }
}
