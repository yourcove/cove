using Cove.ApiTests.Builders;
using Cove.ApiTests.Infrastructure;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Enums;

namespace Cove.ApiTests.Tests.Entities;

/// <summary>
/// A tag on a performer's occurrence is also a tag of the item it is in (#1119): adding one tags the item,
/// removing it from the item removes it from every occurrence there, and removing it from an occurrence
/// leaves the item's tag.
/// </summary>
public sealed class PerformerOccurrenceTagApiTests(
    ITestOutputHelper output,
    CoveApiTestFixture fixture) : ApiTest(output, fixture)
{
    [Theory]
    [InlineData("video", false)]
    [InlineData("video", true)]
    [InlineData("image", false)]
    [InlineData("image", true)]
    [InlineData("audio", false)]
    [InlineData("audio", true)]
    [InlineData("text", false)]
    [InlineData("text", true)]
    [CoversEndpoint("POST", "/api/tagapplications")]
    [CoversEndpoint("DELETE", "/api/tagapplications/{id:int}")]
    public async Task GivenOccurrenceTag_WhenAddedAndRemoved_ThenItemTagFollowsTheRules(string hostType, bool bulk)
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = AsUser();
        var suffix = Guid.NewGuid().ToString("N");
        var tag = await owner.CreateTagAsync($"Occurrence {suffix}", ct);
        var other = await owner.CreateTagAsync($"Other occurrence {suffix}", ct);
        var first = await owner.CreatePerformerAsync(new PerformerBuilder().WithName($"First {suffix}").Build(), ct);
        var second = await owner.CreatePerformerAsync(new PerformerBuilder().WithName($"Second {suffix}").Build(), ct);
        var hostId = await CreateHostAsync(hostType, suffix, first, second, ct);

        var onFirst = await owner.CreateTagApplicationAsync(new TagApplicationCreateDto(hostType, hostId, tag.Id, "user", "performer", first.Id), ct);
        await owner.CreateTagApplicationAsync(new TagApplicationCreateDto(hostType, hostId, tag.Id, "user", "performer", second.Id), ct);
        await owner.CreateTagApplicationAsync(new TagApplicationCreateDto(hostType, hostId, other.Id, "user", "performer", second.Id), ct);
        (await ItemTagIdsAsync(hostType, hostId, ct)).Should().BeEquivalentTo([tag.Id, other.Id]);

        await owner.DeleteTagApplicationAsync(onFirst.Id, ct);
        (await ItemTagIdsAsync(hostType, hostId, ct)).Should().BeEquivalentTo([tag.Id, other.Id]);
        (await OccurrenceTagsAsync(hostType, hostId, ct)).Should().BeEquivalentTo([(second.Id, tag.Id), (second.Id, other.Id)]);

        await owner.CreateTagApplicationAsync(new TagApplicationCreateDto(hostType, hostId, tag.Id, "user", "performer", first.Id), ct);
        await RemoveItemTagAsync(hostType, hostId, tag.Id, keep: other.Id, bulk, ct);
        (await ItemTagIdsAsync(hostType, hostId, ct)).Should().BeEquivalentTo([other.Id]);
        (await OccurrenceTagsAsync(hostType, hostId, ct)).Should().BeEquivalentTo([(second.Id, other.Id)]);
    }

    [Fact]
    [CoversEndpoint("POST", "/api/tagapplications")]
    public async Task GivenOccurrenceTag_WhenAdded_ThenTagPageCountIncludesTheVideo()
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = AsUser();
        var suffix = Guid.NewGuid().ToString("N");
        var tag = await owner.CreateTagAsync($"Counted occurrence {suffix}", ct);
        var performer = await owner.CreatePerformerAsync(new PerformerBuilder().WithName($"Counted {suffix}").Build(), ct);
        var hostId = await CreateHostAsync("video", suffix, performer, performer, ct);

        await owner.CreateTagApplicationAsync(new TagApplicationCreateDto("video", hostId, tag.Id, "user", "performer", performer.Id), ct);

        (await owner.GetTagByIdAsync(tag.Id, ct)).VideoCount.Should().Be(1);
        var applications = await owner.GetTagApplicationsAsync("video", hostId, cancellationToken: ct);
        applications.Should().ContainSingle(application => application.ContextType == null)
            .Which.SourceKey.Should().Be("performer-occurrence");
    }

    [Fact]
    [CoversEndpoint("POST", "/api/tagapplications")]
    public async Task GivenUserWhoCannotEditVideos_WhenOccurrenceTagIsAdded_ThenItIsForbiddenAndNothingChanges()
    {
        var ct = TestContext.Current.CancellationToken;
        const string password = "Occurrence-tag-password-1!";
        var owner = AsUser();
        var suffix = Guid.NewGuid().ToString("N");
        var tag = await owner.CreateTagAsync($"Forbidden occurrence {suffix}", ct);
        var performer = await owner.CreatePerformerAsync(new PerformerBuilder().WithName($"Forbidden {suffix}").Build(), ct);
        var hostId = await CreateHostAsync("video", suffix, performer, performer, ct);
        var roleName = $"Tag editor {suffix}";
        await owner.CreateRoleAsync(new CreateRoleRequest(
            roleName,
            "Edits tags but not videos.",
            [Permissions.TagsRead, Permissions.TagsWrite, Permissions.VideosRead, Permissions.PerformersRead]), ct);
        var username = $"tag-editor-{suffix}";
        await owner.CreateUserAsync(new CreateUserRequest(username, password, Roles: [roleName]), ct);
        using var session = await owner.CreateAuthSessionAsync(username, password, ct);

        var add = () => session.Client.CreateTagApplicationAsync(new TagApplicationCreateDto("video", hostId, tag.Id, "user", "Performer", performer.Id), ct);

        await add.Should().ThrowAsync<InvalidOperationException>().WithMessage("*returned 403 (Forbidden)*");
        (await owner.GetTagApplicationsAsync("video", hostId, cancellationToken: ct)).Should().BeEmpty();
        (await ItemTagIdsAsync("video", hostId, ct)).Should().BeEmpty();
    }

    private async Task<int> CreateHostAsync(string hostType, string suffix, PerformerDto first, PerformerDto second, CancellationToken ct)
    {
        var owner = AsUser();
        var title = $"Occurrence host {suffix}";
        var performers = new[] { first, second }.DistinctBy(performer => performer.Id).ToArray();
        switch (hostType)
        {
            case "video":
                return (await owner.CreateVideoAsync(new VideoBuilder().WithTitle(title).WithPerformers(performers).Build(), ct)).Id;
            case "image":
                var image = new ImageBuilder().WithTitle(title);
                foreach (var performer in performers) image.WithPerformer(performer);
                return (await owner.CreateImageAsync(image.Build(), ct)).Id;
            case "audio":
                var audio = new AudioBuilder().WithTitle(title);
                foreach (var performer in performers) audio.WithPerformer(performer);
                return (await owner.CreateAudioAsync(audio.Build(), ct)).Id;
            default:
                var text = new TextDocumentBuilder().WithTitle(title);
                foreach (var performer in performers) text.WithPerformer(performer);
                return (await owner.CreateTextAsync(text.Build(), ct)).Id;
        }
    }

    private async Task RemoveItemTagAsync(string hostType, int hostId, int tagId, int keep, bool bulk, CancellationToken ct)
    {
        var owner = AsUser();
        var update = new { TagIds = new[] { keep } };
        switch (hostType, bulk)
        {
            case ("video", false): await owner.UpdateVideoAsync(hostId, update, ct); break;
            case ("image", false): await owner.UpdateImageAsync(hostId, update, ct); break;
            case ("audio", false): await owner.UpdateAudioAsync(hostId, update, ct); break;
            case ("text", false): await owner.UpdateTextAsync(hostId, update, ct); break;
            case ("video", true): await owner.BulkUpdateVideosAsync(new BulkVideoUpdateDto { Ids = [hostId], TagIds = [tagId], TagMode = BulkUpdateMode.Remove }, ct); break;
            case ("image", true): await owner.BulkUpdateImagesAsync(new BulkImageUpdateDto { Ids = [hostId], TagIds = [tagId], TagMode = BulkUpdateMode.Remove }, ct); break;
            case ("audio", true): await owner.BulkUpdateAudiosAsync(new BulkAudioUpdateDto { Ids = [hostId], TagIds = [tagId], TagMode = BulkUpdateMode.Remove }, ct); break;
            case ("text", true): await owner.BulkUpdateTextsAsync(new BulkTextDocumentUpdateDto { Ids = [hostId], TagIds = [tagId], TagMode = BulkUpdateMode.Remove }, ct); break;
        }
    }

    private async Task<int[]> ItemTagIdsAsync(string hostType, int hostId, CancellationToken ct)
    {
        var owner = AsUser();
        var tags = hostType switch
        {
            "video" => (await owner.GetVideoByIdAsync(hostId, ct)).Tags,
            "image" => (await owner.GetImageByIdAsync(hostId, ct)).Tags,
            "audio" => (await owner.GetAudioByIdAsync(hostId, ct)).Tags,
            _ => (await owner.GetTextByIdAsync(hostId, ct)).Tags,
        };
        return tags.Select(tag => tag.Id).ToArray();
    }

    private async Task<(int PerformerId, int TagId)[]> OccurrenceTagsAsync(string hostType, int hostId, CancellationToken ct)
        => (await AsUser().GetTagApplicationsAsync(hostType, hostId, cancellationToken: ct))
            .Where(application => application.ContextType == "performer")
            .Select(application => (application.ContextId!.Value, application.Tag.Id))
            .ToArray();
}
