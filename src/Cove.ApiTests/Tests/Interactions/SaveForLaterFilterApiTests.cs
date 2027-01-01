using Cove.Core.DTOs;
using Cove.Core.Interfaces;
using Cove.ApiTests.Builders;
using Cove.ApiTests.Infrastructure;

namespace Cove.ApiTests.Tests.Interactions;

public sealed class SaveForLaterFilterApiTests(
    ITestOutputHelper output,
    CoveApiTestFixture fixture) : ApiTest(output, fixture)
{
    [Fact]
    public async Task GivenMemberSavesAndRemovesVideo_WhenMembersFilterBySaveForLater_ThenEachMemberMatchesOwnSavedVideosAtOnce()
    {
        // Arrange
        var video = await AsUser().CreateVideoAsync(new VideoBuilder().WithTitle($"Saved video {Guid.NewGuid():N}").Build(), TestContext.Current.CancellationToken);
        var eva = AsUser(ApiTestUsers.Eva);
        var anthony = AsUser(ApiTestUsers.Anthony);
        async Task<IEnumerable<int>> FindAsync(CoveClient user, bool saved)
            => (await user.FindVideosAsync(new FilteredQueryRequest<VideoFilter>
            {
                ObjectFilter = new VideoFilter { SaveForLaterCriterion = new BoolCriterion { Value = saved } },
                FindFilter = new FindFilter { Q = video.Title, PerPage = 10 },
            }, TestContext.Current.CancellationToken)).Items.Select(item => item.Id);
        (await FindAsync(eva, saved: true)).Should().BeEmpty();
        (await FindAsync(eva, saved: false)).Should().Equal(video.Id);

        // Act & Assert: the same queries, repeated inside the list cache's lifetime
        await eva.SetVideoBookmarkAsync(video, isSaved: true, TestContext.Current.CancellationToken);
        (await FindAsync(eva, saved: true)).Should().Equal(video.Id);
        (await FindAsync(eva, saved: false)).Should().BeEmpty();
        (await FindAsync(anthony, saved: true)).Should().BeEmpty();
        (await FindAsync(anthony, saved: false)).Should().Equal(video.Id);

        await eva.BulkUpdateVideosAsync(new BulkVideoUpdateDto { Ids = [video.Id], SaveForLater = false }, TestContext.Current.CancellationToken);
        (await FindAsync(eva, saved: true)).Should().BeEmpty();
        (await FindAsync(eva, saved: false)).Should().Equal(video.Id);
    }
}
