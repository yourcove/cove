using System.Text.Json;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;

namespace Cove.Tests;

/// <summary>Has Image on studios, tags and groups. Performers are covered by PerformerFilterBehaviorTests.</summary>
[RequiresPostgres]
public class HasImageFilterBehaviorTests
{
    private static readonly FindFilter Page = new() { Page = 1, PerPage = 20 };

    [Theory]
    [InlineData(true, new[] { "Override", "Stored", "StoredAndOverride" })]
    [InlineData(false, new[] { "EmptyIds", "None" })]
    public async Task Studios_MatchStoredImageOrOverride(bool hasImage, string[] expected)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var context = database.CreateContext();
        await SeedStudiosAsync(context);

        var (items, totalCount) = await new StudioRepository(context).FindAsync(
            RoundTrip(new StudioFilter { HasImageCriterion = new BoolCriterion { Value = hasImage } }),
            Page, TestContext.Current.CancellationToken);

        Assert.Equal(expected.Length, totalCount);
        Assert.Equal(expected, items.Select(item => item.Name).Order().ToArray());
    }

    [Theory]
    [InlineData(true, new[] { "Override", "Stored", "StoredAndOverride" })]
    [InlineData(false, new[] { "EmptyIds", "None" })]
    public async Task Tags_MatchStoredImageOrOverride(bool hasImage, string[] expected)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var context = database.CreateContext();
        await SeedTagsAsync(context);

        var (items, totalCount) = await new TagRepository(context).FindAsync(
            RoundTrip(new TagFilter { HasImageCriterion = new BoolCriterion { Value = hasImage } }),
            Page, TestContext.Current.CancellationToken);

        Assert.Equal(expected.Length, totalCount);
        Assert.Equal(expected, items.Select(item => item.Name).Order().ToArray());
    }

    [Theory]
    [InlineData(true, new[] { "Front", "FrontAndBack" })]
    [InlineData(false, new[] { "BackOnly", "Borrowed", "EmptyIds", "None" })]
    public async Task Groups_MatchOnlyTheirOwnFrontImage(bool hasImage, string[] expected)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var context = database.CreateContext();
        await SeedGroupsAsync(context);

        var (items, totalCount) = await new GroupRepository(context).FindAsync(
            RoundTrip(new GroupFilter { HasImageCriterion = new BoolCriterion { Value = hasImage } }),
            Page, TestContext.Current.CancellationToken);

        Assert.Equal(expected.Length, totalCount);
        Assert.Equal(expected, items.Select(item => item.Name).Order().ToArray());
    }

    [Fact]
    public async Task ComposesWithOtherCriteria()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var context = database.CreateContext();
        await SeedStudiosAsync(context);
        await SeedTagsAsync(context);
        await SeedGroupsAsync(context);
        var ct = TestContext.Current.CancellationToken;
        var hasImage = new BoolCriterion { Value = true };

        var (studios, _) = await new StudioRepository(context).FindAsync(
            new StudioFilter { HasImageCriterion = hasImage, NameCriterion = NameIncludes("Stored") }, Page, ct);
        Assert.Equal(["Stored", "StoredAndOverride"], studios.Select(item => item.Name).Order().ToArray());

        var (tags, _) = await new TagRepository(context).FindAsync(
            new TagFilter { HasImageCriterion = hasImage, NameCriterion = NameIncludes("Stored") }, Page, ct);
        Assert.Equal(["Stored", "StoredAndOverride"], tags.Select(item => item.Name).Order().ToArray());

        var (groups, _) = await new GroupRepository(context).FindAsync(
            new GroupFilter { HasImageCriterion = hasImage, NameCriterion = NameIncludes("Back") }, Page, ct);
        Assert.Equal(["FrontAndBack"], groups.Select(item => item.Name).ToArray());
    }

    // The shape saved filters and the API send.
    private static T RoundTrip<T>(T filter)
        => JsonSerializer.Deserialize<T>(JsonSerializer.Serialize(filter))!;

    private static StringCriterion NameIncludes(string text) => new() { Value = text, Modifier = CriterionModifier.Includes };

    private static async Task SeedStudiosAsync(CoveContext context)
    {
        context.Studios.AddRange(
            new Studio { Name = "Stored", ImageBlobId = "blob-stored" },
            new Studio { Name = "Override", ImageOverrideBlobId = "blob-override" },
            new Studio { Name = "StoredAndOverride", ImageBlobId = "blob-both", ImageOverrideBlobId = "blob-both-override" },
            new Studio { Name = "EmptyIds", ImageBlobId = "", ImageOverrideBlobId = "" },
            new Studio { Name = "None" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task SeedTagsAsync(CoveContext context)
    {
        context.Tags.AddRange(
            new Tag { Name = "Stored", ImageBlobId = "blob-stored" },
            new Tag { Name = "Override", ImageOverrideBlobId = "blob-override" },
            new Tag { Name = "StoredAndOverride", ImageBlobId = "blob-both", ImageOverrideBlobId = "blob-both-override" },
            new Tag { Name = "EmptyIds", ImageBlobId = "", ImageOverrideBlobId = "" },
            new Tag { Name = "None" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }

    private static async Task SeedGroupsAsync(CoveContext context)
    {
        var video = new Video { Title = "Item" };
        context.Videos.Add(video);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        context.Groups.AddRange(
            new Group { Name = "Front", FrontImageBlobId = "blob-front" },
            new Group { Name = "FrontAndBack", FrontImageBlobId = "blob-front-2", BackImageBlobId = "blob-back-2" },
            new Group { Name = "BackOnly", BackImageBlobId = "blob-back" },
            new Group { Name = "EmptyIds", FrontImageBlobId = "", BackImageBlobId = "" },
            // Its card shows the video's screenshot, but the group has no image of its own.
            new Group { Name = "Borrowed", GroupItems = [new GroupItem { Kind = GroupItemKind.Video, VideoId = video.Id }] },
            new Group { Name = "None" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
    }
}
