using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Storage;

namespace Cove.Tests;

[RequiresPostgres]
public class RepositorySortBehaviorTests : IAsyncLifetime
{
    private CovePostgresDatabase? _database;

    [Fact]
    public async Task TagRepository_VideoCountSort_UsesVideoAssociations()
    {
        await using var context = CreateContext();
        var busy = new Tag { Name = "Busy", CreatedAt = new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc) };
        var quiet = new Tag { Name = "Quiet", CreatedAt = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc) };

        context.Videos.AddRange(
            CreateVideoWithTag("first", busy),
            CreateVideoWithTag("second", busy),
            CreateVideoWithTag("third", quiet));
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new TagRepository(context);
        var (items, totalCount) = await repository.FindAsync(filter: null, new FindFilter { Page = 1, PerPage = 20, Sort = "video_count", Direction = Cove.Core.Enums.SortDirection.Desc }, ct: TestContext.Current.CancellationToken);

        Assert.Equal(2, totalCount);
        Assert.Equal(["Busy", "Quiet"], items.Select(tag => tag.Name).ToArray());
    }

    [Fact]
    public async Task TagRepository_SupportsRequestedCountAndUpdatedAtSorts()
    {
        await using var context = CreateContext();

        var countsLeader = new Tag
        {
            Name = "Counts Leader",
            UpdatedAt = new DateTime(2024, 1, 12, 0, 0, 0, DateTimeKind.Utc),
        };

        var lighter = new Tag
        {
            Name = "Lighter",
            UpdatedAt = new DateTime(2024, 1, 10, 0, 0, 0, DateTimeKind.Utc),
        };

        var quiet = new Tag
        {
            Name = "Quiet",
            UpdatedAt = new DateTime(2024, 1, 8, 0, 0, 0, DateTimeKind.Utc),
        };

        countsLeader.ImageTags.Add(new ImageTag { Tag = countsLeader, Image = new Image { Title = "image-1" } });
        countsLeader.ImageTags.Add(new ImageTag { Tag = countsLeader, Image = new Image { Title = "image-2" } });
        countsLeader.GalleryTags.Add(new GalleryTag { Tag = countsLeader, Gallery = new Gallery { Title = "gallery-1" } });
        countsLeader.GalleryTags.Add(new GalleryTag { Tag = countsLeader, Gallery = new Gallery { Title = "gallery-2" } });
        countsLeader.GroupTags.Add(new GroupTag { Tag = countsLeader, Group = new Group { Name = "group-1" } });
        countsLeader.GroupTags.Add(new GroupTag { Tag = countsLeader, Group = new Group { Name = "group-2" } });
        countsLeader.PerformerTags.Add(new PerformerTag { Tag = countsLeader, Performer = new Performer { Name = "performer-1" } });
        countsLeader.PerformerTags.Add(new PerformerTag { Tag = countsLeader, Performer = new Performer { Name = "performer-2" } });
        countsLeader.StudioTags.Add(new StudioTag { Tag = countsLeader, Studio = new Studio { Name = "studio-1" } });
        countsLeader.StudioTags.Add(new StudioTag { Tag = countsLeader, Studio = new Studio { Name = "studio-2" } });

        lighter.ImageTags.Add(new ImageTag { Tag = lighter, Image = new Image { Title = "image-3" } });
        lighter.GalleryTags.Add(new GalleryTag { Tag = lighter, Gallery = new Gallery { Title = "gallery-3" } });
        lighter.GroupTags.Add(new GroupTag { Tag = lighter, Group = new Group { Name = "group-3" } });
        lighter.PerformerTags.Add(new PerformerTag { Tag = lighter, Performer = new Performer { Name = "performer-3" } });
        lighter.StudioTags.Add(new StudioTag { Tag = lighter, Studio = new Studio { Name = "studio-3" } });

        context.Tags.AddRange(countsLeader, lighter, quiet);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new TagRepository(context);

        var (galleryItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "gallery_count", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (groupItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "group_count", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (imageItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "image_count", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (performerItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "performer_count", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (studioItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "studio_count", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (updatedItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "updated_at", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);

        Assert.Equal(["Counts Leader", "Lighter", "Quiet"], galleryItems.Select(tag => tag.Name).ToArray());
        Assert.Equal(["Counts Leader", "Lighter", "Quiet"], groupItems.Select(tag => tag.Name).ToArray());
        Assert.Equal(["Counts Leader", "Lighter", "Quiet"], imageItems.Select(tag => tag.Name).ToArray());
        Assert.Equal(["Counts Leader", "Lighter", "Quiet"], performerItems.Select(tag => tag.Name).ToArray());
        Assert.Equal(["Counts Leader", "Lighter", "Quiet"], studioItems.Select(tag => tag.Name).ToArray());
        Assert.Equal(["Counts Leader", "Lighter", "Quiet"], updatedItems.Select(tag => tag.Name).ToArray());
    }

    [Fact]
    public async Task StudioRepository_VideoCountSort_UsesVideoAssociations()
    {
        await using var context = CreateContext();
        var busiest = new Studio { Name = "Busiest", CreatedAt = new DateTime(2024, 1, 2, 0, 0, 0, DateTimeKind.Utc) };
        var quieter = new Studio { Name = "Quieter", CreatedAt = new DateTime(2024, 1, 1, 0, 0, 0, DateTimeKind.Utc) };

        busiest.Videos.Add(new Video { Title = "one" });
        busiest.Videos.Add(new Video { Title = "two" });
        quieter.Videos.Add(new Video { Title = "three" });

        context.Studios.AddRange(busiest, quieter);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new StudioRepository(context);
        var (items, totalCount) = await repository.FindAsync(filter: null, new FindFilter { Page = 1, PerPage = 20, Sort = "video_count", Direction = Cove.Core.Enums.SortDirection.Desc }, ct: TestContext.Current.CancellationToken);

        Assert.Equal(2, totalCount);
        Assert.Equal(["Busiest", "Quieter"], items.Select(studio => studio.Name).ToArray());
    }

    [Fact]
    public async Task StudioRepository_SupportsRequestedCountRatingAndUpdatedAtSorts()
    {
        await using var context = CreateContext();

        var alphaTag = new Tag { Name = "Alpha Tag" };
        var betaTag = new Tag { Name = "Beta Tag" };

        var highestRated = new Studio
        {
            Name = "Highest Rated",
            UpdatedAt = new DateTime(2024, 1, 12, 0, 0, 0, DateTimeKind.Utc),
        };

        var countsLeader = new Studio
        {
            Name = "Counts Leader",
            UpdatedAt = new DateTime(2024, 1, 10, 0, 0, 0, DateTimeKind.Utc),
        };

        var unrated = new Studio
        {
            Name = "Unrated",
            UpdatedAt = new DateTime(2024, 1, 8, 0, 0, 0, DateTimeKind.Utc),
        };

        countsLeader.Galleries.Add(new Gallery { Title = "g1" });
        countsLeader.Galleries.Add(new Gallery { Title = "g2" });
        countsLeader.Images.Add(new Image { Title = "i1" });
        countsLeader.Images.Add(new Image { Title = "i2" });
        countsLeader.Children.Add(new Studio { Name = "Child Studio" });
        countsLeader.StudioTags.Add(new StudioTag { Studio = countsLeader, Tag = alphaTag });
        countsLeader.StudioTags.Add(new StudioTag { Studio = countsLeader, Tag = betaTag });

        highestRated.Galleries.Add(new Gallery { Title = "g3" });
        highestRated.Images.Add(new Image { Title = "i3" });

        unrated.Images.Add(new Image { Title = "i4" });

        context.Studios.AddRange(highestRated, countsLeader, unrated);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        AddRating(context, RatingHostType.Studio, highestRated.Id, 95);
        AddRating(context, RatingHostType.Studio, countsLeader.Id, 40);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new StudioRepository(context);
        var rootStudioFilter = new StudioFilter
        {
            ParentCountCriterion = new IntCriterion { Value = 0, Modifier = CriterionModifier.Equals },
        };

        var (allItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "name", Direction = Cove.Core.Enums.SortDirection.Asc }, TestContext.Current.CancellationToken);
        var (parentItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "parent_count", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (galleryItems, _) = await repository.FindAsync(rootStudioFilter, new FindFilter { Page = 1, PerPage = 20, Sort = "gallery_count", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (imageItems, _) = await repository.FindAsync(rootStudioFilter, new FindFilter { Page = 1, PerPage = 20, Sort = "image_count", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (ratingItems, _) = await repository.FindAsync(rootStudioFilter, new FindFilter { Page = 1, PerPage = 20, Sort = "rating", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (childItems, _) = await repository.FindAsync(rootStudioFilter, new FindFilter { Page = 1, PerPage = 20, Sort = "child_count", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (tagItems, _) = await repository.FindAsync(rootStudioFilter, new FindFilter { Page = 1, PerPage = 20, Sort = "tag_count", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (updatedItems, _) = await repository.FindAsync(rootStudioFilter, new FindFilter { Page = 1, PerPage = 20, Sort = "updated_at", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);

        Assert.Contains(allItems, studio => studio.Name == "Child Studio");
    Assert.Equal("Child Studio", parentItems.First().Name);
        Assert.Equal(["Counts Leader", "Highest Rated", "Unrated"], galleryItems.Select(studio => studio.Name).ToArray());
        Assert.Equal(["Counts Leader", "Unrated", "Highest Rated"], imageItems.Select(studio => studio.Name).ToArray());
        Assert.Equal(["Highest Rated", "Counts Leader", "Unrated"], ratingItems.Select(studio => studio.Name).ToArray());
        Assert.Equal(["Counts Leader", "Unrated", "Highest Rated"], childItems.Select(studio => studio.Name).ToArray());
        Assert.Equal(["Counts Leader", "Unrated", "Highest Rated"], tagItems.Select(studio => studio.Name).ToArray());
        Assert.Equal(["Highest Rated", "Counts Leader", "Unrated"], updatedItems.Select(studio => studio.Name).ToArray());
    }

    [Fact]
    public async Task GalleryRepository_KeepsUnratedItemsLastAndMatchesFolderBackedPaths()
    {
        await using var context = CreateContext();

        var ratedFolderGallery = new Gallery
        {
            Title = "folder-gallery",
            Folder = new Folder { Path = @"C:\library\matched-folder", ModTime = new DateTime(2024, 1, 12, 0, 0, 0, DateTimeKind.Utc) },
        };

        var unratedFileGallery = new Gallery
        {
            Title = "file-gallery",
        };
        unratedFileGallery.Files.Add(new GalleryFile
        {
            Basename = "set.zip",
            ParentFolder = new Folder { Path = @"C:\library\other-folder", ModTime = new DateTime(2024, 1, 10, 0, 0, 0, DateTimeKind.Utc) },
            ModTime = new DateTime(2024, 1, 10, 0, 0, 0, DateTimeKind.Utc),
            Size = 1024,
        });

        context.Galleries.AddRange(ratedFolderGallery, unratedFileGallery);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        AddRating(context, RatingHostType.Gallery, ratedFolderGallery.Id, 80);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new GalleryRepository(context);

        var (ratingItems, ratingCount) = await repository.FindAsync(filter: null, new FindFilter { Page = 1, PerPage = 20, Sort = "rating", Direction = Cove.Core.Enums.SortDirection.Desc }, ct: TestContext.Current.CancellationToken);

        var (pathItems, pathCount) = await repository.FindAsync(new GalleryFilter
            {
                PathCriterion = new StringCriterion
                {
                    Value = @"C:\library\matched-folder",
                    Modifier = CriterionModifier.Equals,
                },
            }, new FindFilter { Page = 1, PerPage = 20, Sort = "title", Direction = Cove.Core.Enums.SortDirection.Asc }, TestContext.Current.CancellationToken);

        Assert.Equal(2, ratingCount);
        Assert.Equal(["folder-gallery", "file-gallery"], ratingItems.Select(gallery => gallery.Title ?? string.Empty).ToArray());
        Assert.Equal(1, pathCount);
        Assert.Equal(["folder-gallery"], pathItems.Select(gallery => gallery.Title ?? string.Empty).ToArray());
    }

    [Fact]
    public async Task GroupRepository_SupportsDateRatingAndCreatedAtSorts()
    {
        await using var context = CreateContext();
        var newest = new Group
        {
            Name = "Newest",
            Date = new DateOnly(2024, 1, 12),
        };
        var older = new Group
        {
            Name = "Older",
            Date = new DateOnly(2024, 1, 10),
        };
        var undated = new Group
        {
            Name = "Undated",
        };

        context.Groups.AddRange(newest, older, undated);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        AddRating(context, RatingHostType.Group, newest.Id, 90);
        AddRating(context, RatingHostType.Group, older.Id, 50);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        newest.CreatedAt = new DateTime(2024, 1, 12, 0, 0, 0, DateTimeKind.Utc);
        older.CreatedAt = new DateTime(2024, 1, 10, 0, 0, 0, DateTimeKind.Utc);
        undated.CreatedAt = new DateTime(2024, 1, 8, 0, 0, 0, DateTimeKind.Utc);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new GroupRepository(context);

        var (dateItems, dateCount) = await repository.FindAsync(filter: null, new FindFilter { Page = 1, PerPage = 20, Sort = "date", Direction = Cove.Core.Enums.SortDirection.Desc }, ct: TestContext.Current.CancellationToken);

        var (ratingItems, ratingCount) = await repository.FindAsync(filter: null, new FindFilter { Page = 1, PerPage = 20, Sort = "rating", Direction = Cove.Core.Enums.SortDirection.Desc }, ct: TestContext.Current.CancellationToken);

        var (createdItems, createdCount) = await repository.FindAsync(filter: null, new FindFilter { Page = 1, PerPage = 20, Sort = "created_at", Direction = Cove.Core.Enums.SortDirection.Desc }, ct: TestContext.Current.CancellationToken);

        Assert.Equal(3, dateCount);
        Assert.Equal(["Newest", "Older", "Undated"], dateItems.Select(group => group.Name).ToArray());
        Assert.Equal(3, ratingCount);
        Assert.Equal(["Newest", "Older", "Undated"], ratingItems.Select(group => group.Name).ToArray());
        Assert.Equal(3, createdCount);
        Assert.Equal(["Newest", "Older", "Undated"], createdItems.Select(group => group.Name).ToArray());
    }

    [Fact]
    public async Task PerformerRepository_SupportsComputedCareerFavoritePlaybackMeasurementHeightAndPlayCountSorts()
    {
        await using var context = CreateContext();

        var leader = new Performer
        {
            Name = "Leader",
            HeightCm = 190,
            Measurements = "100A-24-36",
            CareerStart = new DateOnly(2010, 1, 1),
            CareerEnd = new DateOnly(2024, 1, 1),
        };

        var middle = new Performer
        {
            Name = "Middle",
            HeightCm = 165,
            Measurements = "32B-24-32",
            CareerStart = new DateOnly(2018, 1, 1),
            CareerEnd = new DateOnly(2024, 1, 1),
        };

        var compact = new Performer
        {
            Name = "Compact",
            HeightCm = 150,
            Measurements = "9A-23-30",
            CareerStart = new DateOnly(2020, 1, 1),
            CareerEnd = new DateOnly(2024, 1, 1),
        };

        var quiet = new Performer
        {
            Name = "Quiet",
            HeightCm = 0,
        };

        var leaderVideo = new Video
        {
            Title = "leader-video",
        };
        leaderVideo.VideoPerformers.Add(new VideoPerformer { Video = leaderVideo, Performer = leader });

        var middleVideo = new Video
        {
            Title = "middle-video",
        };
        middleVideo.VideoPerformers.Add(new VideoPerformer { Video = middleVideo, Performer = middle });

        var compactVideo = new Video
        {
            Title = "compact-video",
        };
        compactVideo.VideoPerformers.Add(new VideoPerformer { Video = compactVideo, Performer = compact });

        context.Performers.AddRange(leader, middle, compact, quiet);
        context.Videos.AddRange(leaderVideo, middleVideo, compactVideo);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        AddVideoAffinity(context, leaderVideo.Id, viewCount: 12, likeCount: 8, lastConsumedAt: new DateTime(2024, 1, 15, 12, 0, 0, DateTimeKind.Utc));
        AddVideoAffinity(context, middleVideo.Id, viewCount: 4, likeCount: 2, lastConsumedAt: new DateTime(2024, 1, 10, 12, 0, 0, DateTimeKind.Utc));
        AddVideoAffinity(context, compactVideo.Id, viewCount: 1, likeCount: 1, lastConsumedAt: new DateTime(2024, 1, 5, 12, 0, 0, DateTimeKind.Utc));
        AddLikeInteraction(context, leaderVideo.Id, new DateTime(2024, 1, 16, 12, 0, 0, DateTimeKind.Utc));
        AddLikeInteraction(context, middleVideo.Id, new DateTime(2024, 1, 11, 12, 0, 0, DateTimeKind.Utc));
        AddLikeInteraction(context, compactVideo.Id, new DateTime(2024, 1, 6, 12, 0, 0, DateTimeKind.Utc));
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new PerformerRepository(context);

        var (careerItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "career_length", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (favoriteItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "last_like_at", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (playedItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "last_played_at", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (heightDescItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "height", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (heightAscItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "height", Direction = Cove.Core.Enums.SortDirection.Asc }, TestContext.Current.CancellationToken);
        var (measurementItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "measurements", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (favoritesItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "like_counter", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (playCountItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "play_count", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);

        Assert.Equal(["Leader", "Middle", "Compact", "Quiet"], careerItems.Select(performer => performer.Name).ToArray());
        Assert.Equal(["Leader", "Middle", "Compact", "Quiet"], favoriteItems.Select(performer => performer.Name).ToArray());
        Assert.Equal(["Leader", "Middle", "Compact", "Quiet"], playedItems.Select(performer => performer.Name).ToArray());
        Assert.Equal(["Leader", "Middle", "Compact", "Quiet"], heightDescItems.Select(performer => performer.Name).ToArray());
        Assert.Equal(["Compact", "Middle", "Leader", "Quiet"], heightAscItems.Select(performer => performer.Name).ToArray());
        Assert.Equal(["Leader", "Middle", "Compact", "Quiet"], measurementItems.Select(performer => performer.Name).ToArray());
        Assert.Equal(["Leader", "Middle", "Compact", "Quiet"], favoritesItems.Select(performer => performer.Name).ToArray());
        Assert.Equal(["Leader", "Middle", "Compact", "Quiet"], playCountItems.Select(performer => performer.Name).ToArray());
    }

    [Fact]
    public async Task PerformerRepository_CompoundEngagementSortsUseBirthdateToBreakTies()
    {
        await using var context = CreateContext();

        var mostLiked = new Performer { Name = "Most Liked", Birthdate = new DateOnly(2000, 1, 1) };
        var olderTie = new Performer { Name = "Older Tie", Birthdate = new DateOnly(1980, 1, 1) };
        var youngerTie = new Performer { Name = "Younger Tie", Birthdate = new DateOnly(1990, 1, 1) };
        var mostLikedVideo = new Video { Title = "most-liked", VideoPerformers = { new VideoPerformer { Performer = mostLiked } } };
        var olderTieVideo = new Video { Title = "older-tie", VideoPerformers = { new VideoPerformer { Performer = olderTie } } };
        var youngerTieVideo = new Video { Title = "younger-tie", VideoPerformers = { new VideoPerformer { Performer = youngerTie } } };

        context.Performers.AddRange(mostLiked, olderTie, youngerTie);
        context.Videos.AddRange(mostLikedVideo, olderTieVideo, youngerTieVideo);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        AddVideoAffinity(context, mostLikedVideo.Id, viewCount: 10, likeCount: 10, lastConsumedAt: new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        AddVideoAffinity(context, olderTieVideo.Id, viewCount: 5, likeCount: 5, lastConsumedAt: new DateTime(2024, 5, 1, 0, 0, 0, DateTimeKind.Utc));
        AddVideoAffinity(context, youngerTieVideo.Id, viewCount: 5, likeCount: 5, lastConsumedAt: new DateTime(2024, 5, 1, 0, 0, 0, DateTimeKind.Utc));
        AddLikeInteraction(context, mostLikedVideo.Id, new DateTime(2024, 6, 1, 0, 0, 0, DateTimeKind.Utc));
        AddLikeInteraction(context, olderTieVideo.Id, new DateTime(2024, 5, 1, 0, 0, 0, DateTimeKind.Utc));
        AddLikeInteraction(context, youngerTieVideo.Id, new DateTime(2024, 5, 1, 0, 0, 0, DateTimeKind.Utc));
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new PerformerRepository(context);
        async Task<IReadOnlyList<string>> SortNames(string sortKey)
        {
            var (items, _) = await repository.FindAsync(null, new FindFilter
            {
                Page = 1,
                PerPage = 20,
                Sorts =
                [
                    new SortClause(sortKey, Cove.Core.Enums.SortDirection.Desc),
                    new SortClause("birthdate", Cove.Core.Enums.SortDirection.Asc),
                ],
            });
            return items.Select(performer => performer.Name).ToArray();
        }

        var expected = new[] { "Most Liked", "Older Tie", "Younger Tie" };
        Assert.Equal(expected, await SortNames("like_counter"));
        Assert.Equal(expected, await SortNames("play_count"));
        Assert.Equal(expected, await SortNames("last_like_at"));
        Assert.Equal(expected, await SortNames("last_played_at"));
    }

    [Fact]
    public async Task RatingSorts_OrderUnratedBelowZeroRatedInBothDirections()
    {
        await using var context = CreateContext();

        context.Performers.AddRange(
            new Performer { Name = "Performer Low" },
            new Performer { Name = "Performer High" },
            new Performer { Name = "Performer Zero" },
            new Performer { Name = "Performer Unrated" });

        context.Images.AddRange(
            new Image { Title = "Image Low" },
            new Image { Title = "Image High" },
            new Image { Title = "Image Zero" },
            new Image { Title = "Image Unrated" });

        context.Groups.AddRange(
            new Group { Name = "Group Low" },
            new Group { Name = "Group High" },
            new Group { Name = "Group Zero" },
            new Group { Name = "Group Unrated" });

        context.Studios.AddRange(
            new Studio { Name = "Studio Low" },
            new Studio { Name = "Studio High" },
            new Studio { Name = "Studio Zero" },
            new Studio { Name = "Studio Unrated" });

        context.Galleries.AddRange(
            new Gallery { Title = "Gallery Low" },
            new Gallery { Title = "Gallery High" },
            new Gallery { Title = "Gallery Zero" },
            new Gallery { Title = "Gallery Unrated" });

        context.Videos.AddRange(
            new Video { Title = "Video Low" },
            new Video { Title = "Video High" },
            new Video { Title = "Video Zero" },
            new Video { Title = "Video Unrated" });

        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        AddRating(context, RatingHostType.Performer, context.Performers.Single(entity => entity.Name == "Performer Low").Id, 20);
        AddRating(context, RatingHostType.Performer, context.Performers.Single(entity => entity.Name == "Performer High").Id, 80);
        AddRating(context, RatingHostType.Performer, context.Performers.Single(entity => entity.Name == "Performer Zero").Id, 0);
        AddRating(context, RatingHostType.Image, context.Images.Single(entity => entity.Title == "Image Low").Id, 20);
        AddRating(context, RatingHostType.Image, context.Images.Single(entity => entity.Title == "Image High").Id, 80);
        AddRating(context, RatingHostType.Image, context.Images.Single(entity => entity.Title == "Image Zero").Id, 0);
        AddRating(context, RatingHostType.Group, context.Groups.Single(entity => entity.Name == "Group Low").Id, 20);
        AddRating(context, RatingHostType.Group, context.Groups.Single(entity => entity.Name == "Group High").Id, 80);
        AddRating(context, RatingHostType.Group, context.Groups.Single(entity => entity.Name == "Group Zero").Id, 0);
        AddRating(context, RatingHostType.Studio, context.Studios.Single(entity => entity.Name == "Studio Low").Id, 20);
        AddRating(context, RatingHostType.Studio, context.Studios.Single(entity => entity.Name == "Studio High").Id, 80);
        AddRating(context, RatingHostType.Studio, context.Studios.Single(entity => entity.Name == "Studio Zero").Id, 0);
        AddRating(context, RatingHostType.Gallery, context.Galleries.Single(entity => entity.Title == "Gallery Low").Id, 20);
        AddRating(context, RatingHostType.Gallery, context.Galleries.Single(entity => entity.Title == "Gallery High").Id, 80);
        AddRating(context, RatingHostType.Gallery, context.Galleries.Single(entity => entity.Title == "Gallery Zero").Id, 0);
        AddRating(context, RatingHostType.Video, context.Videos.Single(entity => entity.Title == "Video Low").Id, 20);
        AddRating(context, RatingHostType.Video, context.Videos.Single(entity => entity.Title == "Video High").Id, 80);
        AddRating(context, RatingHostType.Video, context.Videos.Single(entity => entity.Title == "Video Zero").Id, 0);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var ct = TestContext.Current.CancellationToken;
        var performerRepository = new PerformerRepository(context);
        var imageRepository = new ImageRepository(context);
        var groupRepository = new GroupRepository(context);
        var studioRepository = new StudioRepository(context);
        var galleryRepository = new GalleryRepository(context);
        var videoRepository = new VideoRepository(context);

        // Each order is checked through the single-key sort and through a compound sort, which build
        // their rating keys separately. Unrated sorts below a rating of 0 in both directions. Groups have
        // no compound sorts, so only their single-key sort is checked.
        foreach (var direction in new[] { Cove.Core.Enums.SortDirection.Asc, Cove.Core.Enums.SortDirection.Desc })
        {
            string[] Expected(string prefix)
            {
                string[] ascending = [$"{prefix} Unrated", $"{prefix} Zero", $"{prefix} Low", $"{prefix} High"];
                return direction == Cove.Core.Enums.SortDirection.Asc ? ascending : ascending.Reverse().ToArray();
            }

            foreach (var findFilter in new[]
            {
                new FindFilter { Page = 1, PerPage = 20, Sort = "rating", Direction = direction },
                new FindFilter { Page = 1, PerPage = 20, Sorts = [new SortClause("rating", direction), new SortClause("created_at", Cove.Core.Enums.SortDirection.Asc)] },
            })
            {
                var (performerItems, _) = await performerRepository.FindAsync(filter: null, findFilter, ct: ct);
                var (imageItems, _) = await imageRepository.FindAsync(filter: null, findFilter, ct: ct);
                var (studioItems, _) = await studioRepository.FindAsync(filter: null, findFilter, ct: ct);
                var (galleryItems, _) = await galleryRepository.FindAsync(filter: null, findFilter, ct: ct);
                var (videoItems, _) = await videoRepository.FindAsync(filter: null, findFilter, ct: ct);

                Assert.Equal(Expected("Performer"), performerItems.Select(performer => performer.Name).ToArray());
                Assert.Equal(Expected("Image"), imageItems.Select(image => image.Title ?? string.Empty).ToArray());
                if (findFilter.Sorts is not { Count: > 0 })
                {
                    var (groupItems, _) = await groupRepository.FindAsync(filter: null, findFilter, ct: ct);
                    Assert.Equal(Expected("Group"), groupItems.Select(group => group.Name).ToArray());
                }
                Assert.Equal(Expected("Studio"), studioItems.Select(studio => studio.Name).ToArray());
                Assert.Equal(Expected("Gallery"), galleryItems.Select(gallery => gallery.Title ?? string.Empty).ToArray());
                Assert.Equal(Expected("Video"), videoItems.Select(video => video.Title ?? string.Empty).ToArray());
            }
        }
    }

    [Fact]
    public async Task VideoRepository_SupportsParityVideoSorts()
    {
        await using var context = CreateContext();

        var alphaStudio = new Studio { Name = "Alpha Studio" };
        var betaStudio = new Studio { Name = "Beta Studio" };

        var youngerPerformer = new Performer { Name = "Younger", Birthdate = new DateOnly(2004, 1, 1) };
        var olderPerformer = new Performer { Name = "Older", Birthdate = new DateOnly(1984, 1, 1) };

        var alphaVideo = CreateVideoWithFile(
            "alpha-video",
            folderPath: @"C:\library\a",
            basename: "a.mp4",
            fileModTime: new DateTime(2024, 1, 5, 0, 0, 0, DateTimeKind.Utc),
            code: "A-002",
            studio: alphaStudio,
            performer: youngerPerformer,
            fingerprints: [new FileFingerprint { Type = "phash", Value = "00aa" }]);
        alphaVideo.Date = new DateOnly(2024, 1, 20);

        var betaVideo = CreateVideoWithFile(
            "beta-video",
            folderPath: @"C:\library\z",
            basename: "z.mp4",
            fileModTime: new DateTime(2024, 1, 10, 0, 0, 0, DateTimeKind.Utc),
            code: "B-001",
            studio: betaStudio,
            performer: olderPerformer,
            fingerprints: [new FileFingerprint { Type = "phash", Value = "00ff" }]);
        betaVideo.Date = new DateOnly(2024, 1, 20);

        context.Videos.AddRange(alphaVideo, betaVideo);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        // last_like_at follows the latest LikeCount interaction shown in like history, not favorite state.
        context.Interactions.AddRange(
            new Interaction { UserId = TestUserId, HostType = InteractionHostType.Video, HostId = alphaVideo.Id, Kind = InteractionKind.LikeCount, At = new DateTime(2024, 1, 10, 12, 0, 0, DateTimeKind.Utc) },
            new Interaction { UserId = TestUserId, HostType = InteractionHostType.Video, HostId = betaVideo.Id, Kind = InteractionKind.LikeCount, At = new DateTime(2024, 1, 5, 12, 0, 0, DateTimeKind.Utc) });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new VideoRepository(context);

        var (fileModItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "file_mod_time", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (favoriteItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "last_like_at", Direction = Cove.Core.Enums.SortDirection.Desc }, TestContext.Current.CancellationToken);
        var (pathItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "path", Direction = Cove.Core.Enums.SortDirection.Asc }, TestContext.Current.CancellationToken);
        var (phashItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "phash", Direction = Cove.Core.Enums.SortDirection.Asc }, TestContext.Current.CancellationToken);
        var (ageItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "performer_age", Direction = Cove.Core.Enums.SortDirection.Asc }, TestContext.Current.CancellationToken);
        var (studioItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "studio", Direction = Cove.Core.Enums.SortDirection.Asc }, TestContext.Current.CancellationToken);
        var (codeItems, _) = await repository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "code", Direction = Cove.Core.Enums.SortDirection.Asc }, TestContext.Current.CancellationToken);

        Assert.Equal(["beta-video", "alpha-video"], fileModItems.Select(video => video.Title ?? string.Empty).ToArray());
        Assert.Equal(["alpha-video", "beta-video"], favoriteItems.Select(video => video.Title ?? string.Empty).ToArray());
        Assert.Equal(["alpha-video", "beta-video"], pathItems.Select(video => video.Title ?? string.Empty).ToArray());
        Assert.Equal(["alpha-video", "beta-video"], phashItems.Select(video => video.Title ?? string.Empty).ToArray());
        Assert.Equal(["alpha-video", "beta-video"], ageItems.Select(video => video.Title ?? string.Empty).ToArray());
        Assert.Equal(["alpha-video", "beta-video"], studioItems.Select(video => video.Title ?? string.Empty).ToArray());
        Assert.Equal(["alpha-video", "beta-video"], codeItems.Select(video => video.Title ?? string.Empty).ToArray());
    }

    [Fact]
    public async Task RandomSort_RespectsAscendingAndDescendingAcrossRepositories()
    {
        await using var context = CreateContext();

        context.Performers.AddRange(
            new Performer { Name = "Performer One" },
            new Performer { Name = "Performer Two" },
            new Performer { Name = "Performer Three" },
            new Performer { Name = "Performer Four" },
            new Performer { Name = "Performer Five" },
            new Performer { Name = "Performer Six" });
        context.Tags.AddRange(
            new Tag { Name = "Tag One" },
            new Tag { Name = "Tag Two" },
            new Tag { Name = "Tag Three" },
            new Tag { Name = "Tag Four" },
            new Tag { Name = "Tag Five" },
            new Tag { Name = "Tag Six" });
        context.Studios.AddRange(
            new Studio { Name = "Studio One" },
            new Studio { Name = "Studio Two" },
            new Studio { Name = "Studio Three" },
            new Studio { Name = "Studio Four" },
            new Studio { Name = "Studio Five" },
            new Studio { Name = "Studio Six" });
        context.Galleries.AddRange(
            new Gallery { Title = "Gallery One" },
            new Gallery { Title = "Gallery Two" },
            new Gallery { Title = "Gallery Three" },
            new Gallery { Title = "Gallery Four" },
            new Gallery { Title = "Gallery Five" },
            new Gallery { Title = "Gallery Six" });
        context.Images.AddRange(
            new Image { Title = "Image One" },
            new Image { Title = "Image Two" },
            new Image { Title = "Image Three" },
            new Image { Title = "Image Four" },
            new Image { Title = "Image Five" },
            new Image { Title = "Image Six" });
        context.Groups.AddRange(
            new Group { Name = "Group One" },
            new Group { Name = "Group Two" },
            new Group { Name = "Group Three" },
            new Group { Name = "Group Four" },
            new Group { Name = "Group Five" },
            new Group { Name = "Group Six" });
        context.Videos.AddRange(
            new Video { Title = "Video One" },
            new Video { Title = "Video Two" },
            new Video { Title = "Video Three" },
            new Video { Title = "Video Four" },
            new Video { Title = "Video Five" },
            new Video { Title = "Video Six" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        const int seed = 17;
        var performerRepository = new PerformerRepository(context);
        var tagRepository = new TagRepository(context);
        var studioRepository = new StudioRepository(context);
        var galleryRepository = new GalleryRepository(context);
        var imageRepository = new ImageRepository(context);
        var groupRepository = new GroupRepository(context);
        var videoRepository = new VideoRepository(context);

        var (performerAsc, _) = await performerRepository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "random", Direction = Cove.Core.Enums.SortDirection.Asc, Seed = seed }, TestContext.Current.CancellationToken);
        var (performerDesc, _) = await performerRepository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "random", Direction = Cove.Core.Enums.SortDirection.Desc, Seed = seed }, TestContext.Current.CancellationToken);
        var (tagAsc, _) = await tagRepository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "random", Direction = Cove.Core.Enums.SortDirection.Asc, Seed = seed }, TestContext.Current.CancellationToken);
        var (tagDesc, _) = await tagRepository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "random", Direction = Cove.Core.Enums.SortDirection.Desc, Seed = seed }, TestContext.Current.CancellationToken);
        var (studioAsc, _) = await studioRepository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "random", Direction = Cove.Core.Enums.SortDirection.Asc, Seed = seed }, TestContext.Current.CancellationToken);
        var (studioDesc, _) = await studioRepository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "random", Direction = Cove.Core.Enums.SortDirection.Desc, Seed = seed }, TestContext.Current.CancellationToken);
        var (galleryAsc, _) = await galleryRepository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "random", Direction = Cove.Core.Enums.SortDirection.Asc, Seed = seed }, TestContext.Current.CancellationToken);
        var (galleryDesc, _) = await galleryRepository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "random", Direction = Cove.Core.Enums.SortDirection.Desc, Seed = seed }, TestContext.Current.CancellationToken);
        var (imageAsc, _) = await imageRepository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "random", Direction = Cove.Core.Enums.SortDirection.Asc, Seed = seed }, TestContext.Current.CancellationToken);
        var (imageDesc, _) = await imageRepository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "random", Direction = Cove.Core.Enums.SortDirection.Desc, Seed = seed }, TestContext.Current.CancellationToken);
        var (groupAsc, _) = await groupRepository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "random", Direction = Cove.Core.Enums.SortDirection.Asc, Seed = seed }, TestContext.Current.CancellationToken);
        var (groupDesc, _) = await groupRepository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "random", Direction = Cove.Core.Enums.SortDirection.Desc, Seed = seed }, TestContext.Current.CancellationToken);
        var (videoAsc, _) = await videoRepository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "random", Direction = Cove.Core.Enums.SortDirection.Asc, Seed = seed }, TestContext.Current.CancellationToken);
        var (videoDesc, _) = await videoRepository.FindAsync(null, new FindFilter { Page = 1, PerPage = 20, Sort = "random", Direction = Cove.Core.Enums.SortDirection.Desc, Seed = seed }, TestContext.Current.CancellationToken);

        Assert.NotEqual(["Performer One", "Performer Two", "Performer Three", "Performer Four", "Performer Five", "Performer Six"], performerAsc.Select(item => item.Name).ToArray());
        Assert.NotEqual(["Tag One", "Tag Two", "Tag Three", "Tag Four", "Tag Five", "Tag Six"], tagAsc.Select(item => item.Name).ToArray());
        Assert.NotEqual(["Studio One", "Studio Two", "Studio Three", "Studio Four", "Studio Five", "Studio Six"], studioAsc.Select(item => item.Name).ToArray());
        Assert.NotEqual(["Gallery One", "Gallery Two", "Gallery Three", "Gallery Four", "Gallery Five", "Gallery Six"], galleryAsc.Select(item => item.Title ?? string.Empty).ToArray());
        Assert.NotEqual(["Image One", "Image Two", "Image Three", "Image Four", "Image Five", "Image Six"], imageAsc.Select(item => item.Title ?? string.Empty).ToArray());
        Assert.NotEqual(["Group One", "Group Two", "Group Three", "Group Four", "Group Five", "Group Six"], groupAsc.Select(item => item.Name).ToArray());
        Assert.NotEqual(["Video One", "Video Two", "Video Three", "Video Four", "Video Five", "Video Six"], videoAsc.Select(item => item.Title ?? string.Empty).ToArray());
        Assert.Equal(performerAsc.Select(item => item.Name).Reverse().ToArray(), performerDesc.Select(item => item.Name).ToArray());
        Assert.Equal(tagAsc.Select(item => item.Name).Reverse().ToArray(), tagDesc.Select(item => item.Name).ToArray());
        Assert.Equal(studioAsc.Select(item => item.Name).Reverse().ToArray(), studioDesc.Select(item => item.Name).ToArray());
        Assert.Equal(galleryAsc.Select(item => item.Title ?? string.Empty).Reverse().ToArray(), galleryDesc.Select(item => item.Title ?? string.Empty).ToArray());
        Assert.Equal(imageAsc.Select(item => item.Title ?? string.Empty).Reverse().ToArray(), imageDesc.Select(item => item.Title ?? string.Empty).ToArray());
        Assert.Equal(groupAsc.Select(item => item.Name).Reverse().ToArray(), groupDesc.Select(item => item.Name).ToArray());
        Assert.Equal(videoAsc.Select(item => item.Title ?? string.Empty).Reverse().ToArray(), videoDesc.Select(item => item.Title ?? string.Empty).ToArray());
    }

    [Theory]
    [InlineData(Cove.Core.Enums.SortDirection.Desc, new[] { "1440p landscape", "1080p portrait", "1080p landscape" })]
    [InlineData(Cove.Core.Enums.SortDirection.Asc, new[] { "1080p landscape", "1080p portrait", "1440p landscape" })]
    public async Task VideoRepository_ResolutionSort_RanksOnTheLongEdgeRatherThanOrientation(
        Cove.Core.Enums.SortDirection direction,
        string[] expected)
    {
        // Cove stores display dimensions, so a rotated 1080p recording is held as 1080x1920. Sorting
        // on height alone would rank it above a 1440p video purely because its axes are transposed,
        // while its badge and every resolution filter still call it 1080p. Resolution has to mean one
        // thing, so the sort reads the long edge like they do.
        await using var context = CreateContext();
        var folder = new Folder { Path = "Z:/cove" };
        context.Videos.AddRange(
            CreateVideoWithDimensions("1080p landscape", folder, "landscape.mp4", 1920, 1080),
            CreateVideoWithDimensions("1080p portrait", folder, "portrait.mp4", 1080, 1920),
            CreateVideoWithDimensions("1440p landscape", folder, "high.mp4", 2560, 1440));
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new VideoRepository(context);
        var (items, _) = await repository.FindAsync(
            filter: null,
            new FindFilter { Page = 1, PerPage = 20, Sort = "resolution", Direction = direction },
            ct: TestContext.Current.CancellationToken);

        Assert.Equal(expected, items.Select(video => video.Title).ToArray());
    }

    // Undated videos count as the oldest: first from oldest, last from newest. Missing titles follow the
    // provider's null order, but a compound sort must place them where the single sort does.
    [Theory]
    [InlineData("date", Cove.Core.Enums.SortDirection.Asc, new[] { "missing", "older", "newer" })]
    [InlineData("date", Cove.Core.Enums.SortDirection.Desc, new[] { "newer", "older", "missing" })]
    [InlineData("title", Cove.Core.Enums.SortDirection.Asc, null)]
    [InlineData("title", Cove.Core.Enums.SortDirection.Desc, null)]
    public async Task VideoRepository_DateAndTitleSorts_PlaceMissingValuesAlikeInSingleAndCompoundSorts(
        string key,
        Cove.Core.Enums.SortDirection direction,
        string[]? expected)
    {
        await using var context = CreateContext();
        context.Videos.AddRange(
            new Video { Title = "b newer", Date = new DateOnly(2024, 1, 1), Details = "newer" },
            new Video { Title = "a older", Date = new DateOnly(2020, 1, 1), Details = "older" },
            new Video { Details = "missing" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new VideoRepository(context);
        var (single, _) = await repository.FindAsync(
            filter: null,
            new FindFilter { Page = 1, PerPage = 20, Sort = key, Direction = direction },
            ct: TestContext.Current.CancellationToken);
        var (compound, _) = await repository.FindAsync(
            filter: null,
            new FindFilter { Page = 1, PerPage = 20, Sorts = [new SortClause(key, direction), new SortClause("updated_at", direction)] },
            ct: TestContext.Current.CancellationToken);

        if (expected != null)
            Assert.Equal(expected, single.Select(video => video.Details).ToArray());
        Assert.Equal(single.Select(video => video.Details).ToArray(), compound.Select(video => video.Details).ToArray());
    }

    // PostgreSQL uses an expression index only for the identical expression, so this fails when a date sort
    // key and the migration that built its index drift apart.
    [Theory]
    [InlineData("images", false)]
    [InlineData("images", true)]
    [InlineData("galleries", false)]
    [InlineData("galleries", true)]
    [InlineData("groups", false)]
    [InlineData("groups", true)]
    public async Task DateSorts_ReadTheUndatedFirstIndexInsteadOfSorting(string table, bool descending)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = CreateContext();
        var sql = table switch
        {
            "images" => ImageRepository.ApplyImageDateSort(context.Images.IgnoreQueryFilters(), descending).AsSingleQuery().Select(image => image.Id).ToQueryString(),
            "galleries" => GalleryRepository.ApplyGalleryDateSort(context.Galleries.IgnoreQueryFilters(), descending).AsSingleQuery().Select(gallery => gallery.Id).ToQueryString(),
            _ => GroupRepository.ApplyGroupDateSort(context.Groups.IgnoreQueryFilters(), descending).AsSingleQuery().Select(group => group.Id).ToQueryString(),
        };

        // On an empty table a sequential scan and sort is cheapest, so rule it out to see which index can serve the order.
        await using var transaction = await context.Database.BeginTransactionAsync(ct);
        await context.Database.ExecuteSqlRawAsync("SET LOCAL enable_seqscan = off; SET LOCAL enable_sort = off", ct);
        await using var explain = context.Database.GetDbConnection().CreateCommand();
        explain.Transaction = transaction.GetDbTransaction();
        explain.CommandText = "EXPLAIN " + sql;
        var plan = new List<string>();
        await using (var reader = await explain.ExecuteReaderAsync(ct))
        {
            while (await reader.ReadAsync(ct))
                plan.Add(reader.GetString(0));
        }

        Assert.Contains(plan, line => line.Contains($"\"IX_{table}_Date_undated_first\" on {table}", StringComparison.Ordinal));
        Assert.DoesNotContain(plan, line => line.Contains("Sort", StringComparison.Ordinal));
    }

    // Deep pages skip every image before them, so the date index must hold all that the sort reads.
    [Fact]
    public async Task ImageDateSort_IsServedFromTheIndexAlone()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = CreateContext();
        var sql = ImageRepository.ApplyImageDateSort(context.Images.IgnoreQueryFilters(), desc: true).AsSingleQuery().Select(image => image.Id).ToQueryString();

        await using var transaction = await context.Database.BeginTransactionAsync(ct);
        await context.Database.ExecuteSqlRawAsync("SET LOCAL enable_seqscan = off; SET LOCAL enable_bitmapscan = off; SET LOCAL enable_sort = off", ct);
        await using var explain = context.Database.GetDbConnection().CreateCommand();
        explain.Transaction = transaction.GetDbTransaction();
        explain.CommandText = "EXPLAIN " + sql;
        var plan = (string?)await explain.ExecuteScalarAsync(ct);

        Assert.StartsWith("Index Only Scan Backward using \"IX_images_Date_undated_first\"", plan, StringComparison.Ordinal);
    }

    // A search finds its matches before it sorts, whatever the sort, up to FilterFirstLimit or, with the path matches
    // resolved to ids, up to PathSubqueryThreshold. Every route returns the same pages and total.
    [Theory]
    [InlineData("path", 0, 0)]
    [InlineData("path", 0, 100_000)]
    [InlineData("path", 20_000, 0)]
    [InlineData("path", 20_000, 100_000)]
    [InlineData("created_at", 0, 0)]
    [InlineData("created_at", 20_000, 100_000)]
    public async Task SearchedImageSorts_ReturnTheSamePagesWhetherOrNotMatchesAreFoundFirst(string sort, int limit, int pathThreshold)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = CreateContext();
        var folder = new Folder { Path = "/library" };
        Image WithFile(string name, int day) => new()
        {
            Title = name[..1],
            CreatedAt = new DateTime(2024, 1, day, 0, 0, 0, DateTimeKind.Utc),
            Files = { new ImageFile { Basename = name, ParentFolder = folder, Format = "jpg" } },
        };
        context.Images.AddRange(WithFile("c-needles.jpg", 3), WithFile("b-other.jpg", 4), WithFile("a-needle.jpg", 1), WithFile("b-needle.jpg", 2));
        await context.SaveChangesAsync(ct);
        var repository = new ImageRepository(context) { FilterFirstLimit = limit, PathSubqueryThreshold = pathThreshold };

        var first = await repository.FindAsync(null, new FindFilter { Q = "needle", Page = 1, PerPage = 2, Sort = sort }, ct);
        var second = await repository.FindAsync(null, new FindFilter { Q = "needle", Page = 2, PerPage = 2, Sort = sort }, ct);

        Assert.Equal(["a", "b"], first.Items.Select(image => image.Title));
        Assert.Equal(["c"], second.Items.Select(image => image.Title));
        Assert.Equal(3, first.TotalCount);
        Assert.Equal(3, second.TotalCount);
    }

    // Whether the matches are found first, and how paths are matched, must not change the order in any sort. The
    // images match by title, tag, performer and path, so relevance has every kind of match to order.
    [Theory]
    [InlineData("")]
    [InlineData("relevance")]
    [InlineData("random")]
    [InlineData("title")]
    [InlineData("path,created_at")]
    public async Task SearchedImages_KeepTheirOrderOnEveryRoute(string sort)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = CreateContext();
        var folder = new Folder { Path = "/library" };
        ImageFile File(string name) => new() { Basename = name, ParentFolder = folder, Format = "jpg" };
        context.Images.AddRange(
            new Image { Title = "path", Files = { File("xneedle.jpg") } },
            new Image { Title = "partial performer", ImagePerformers = { new ImagePerformer { Performer = new Performer { Name = "Needle Artist" } } } },
            new Image { Title = "exact tag", ImageTags = { new ImageTag { Tag = new Tag { Name = "Needle" } } } },
            new Image { Title = "partial tag", Files = { File("yneedle.jpg") }, ImageTags = { new ImageTag { Tag = new Tag { Name = "Needle work" } } } },
            new Image { Title = "Needle" },
            new Image { Title = "other", Files = { File("other.jpg") } });
        await context.SaveChangesAsync(ct);
        var keys = sort.Split(',', StringSplitOptions.RemoveEmptyEntries);

        async Task<string[]> Titles(int limit, int pathThreshold)
        {
            var repository = new ImageRepository(context) { FilterFirstLimit = limit, PathSubqueryThreshold = pathThreshold };
            var titles = new List<string>();
            foreach (var page in new[] { 1, 2, 3 })
            {
                var find = new FindFilter { Q = "needle", Page = page, PerPage = 2, Seed = 7 };
                if (keys.Length == 1)
                    find.Sort = keys[0];
                else if (keys.Length > 1)
                    find.Sorts = [.. keys.Select(key => new SortClause(key, Cove.Core.Enums.SortDirection.Asc))];
                titles.AddRange((await repository.FindAsync(null, find, ct)).Items.Select(image => image.Title!));
            }
            return [.. titles];
        }

        var expected = await Titles(limit: 0, pathThreshold: 100_000);
        Assert.Equal(5, expected.Distinct().Count());
        if (sort is "" or "relevance")
            Assert.Equal(["Needle", "exact tag", "partial tag", "partial performer", "path"], expected);
        Assert.Equal(expected, await Titles(limit: 0, pathThreshold: 0));
        Assert.Equal(expected, await Titles(limit: 20_000, pathThreshold: 100_000));
        Assert.Equal(expected, await Titles(limit: 20_000, pathThreshold: 0));
    }

    // One path match is resolved to an id, but the tag matches exceed both limits, so the list is read in its order.
    [Theory]
    [InlineData(1)]
    [InlineData(100_000)]
    public async Task SearchedImages_WithFewPathsAndManyTagMatches_KeepTheirOrder(int pathThreshold)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = CreateContext();
        var tag = new Tag { Name = "Needle" };
        Image At(string title, int day) => new() { Title = title, CreatedAt = new DateTime(2024, 1, day, 0, 0, 0, DateTimeKind.Utc) };
        var byPath = At("b", 2);
        byPath.Files.Add(new ImageFile { Basename = "needle.jpg", ParentFolder = new Folder { Path = "/library" }, Format = "jpg" });
        var tagged = new[] { At("c", 3), At("a", 1), At("d", 4) };
        foreach (var image in tagged)
            image.ImageTags.Add(new ImageTag { Tag = tag });
        context.Images.AddRange([byPath, .. tagged, At("other", 5)]);
        await context.SaveChangesAsync(ct);

        var (items, total) = await new ImageRepository(context) { FilterFirstLimit = 1, PathSubqueryThreshold = pathThreshold }
            .FindAsync(null, new FindFilter { Q = "needle", Page = 1, PerPage = 3, Sort = "created_at" }, ct);

        Assert.Equal(["a", "b", "c"], items.Select(image => image.Title));
        Assert.Equal(4, total);
    }

    // A filtered date or title sort finds up to FilterFirstLimit matches before it sorts. Both paths return the
    // same pages and total, and a limit equal to the number of matches still counts as all of them.
    [Theory]
    [InlineData("date", 0)]
    [InlineData("date", 3)]
    [InlineData("date", 20_000)]
    [InlineData("title", 0)]
    [InlineData("title", 3)]
    [InlineData("title", 20_000)]
    public async Task FilteredImageSorts_ReturnTheSamePagesWhetherOrNotMatchesAreFoundFirst(string sort, int limit)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = CreateContext();
        context.Images.AddRange(
            new Image { Title = "b", Date = new DateOnly(2021, 1, 1), Organized = true },
            new Image { Title = "x", Date = new DateOnly(2022, 1, 1) },
            new Image { Title = "a", Organized = true },
            new Image { Title = "c", Date = new DateOnly(2023, 1, 1), Organized = true });
        await context.SaveChangesAsync(ct);
        var repository = new ImageRepository(context) { FilterFirstLimit = limit };
        var filter = new ImageFilter { Organized = true };

        var first = await repository.FindAsync(filter, new FindFilter { Page = 1, PerPage = 2, Sort = sort }, ct);
        var second = await repository.FindAsync(filter, new FindFilter { Page = 2, PerPage = 2, Sort = sort, SkipCount = true }, ct);

        Assert.Equal(["a", "b"], first.Items.Select(image => image.Title));
        Assert.Equal(3, first.TotalCount);
        Assert.Equal(["c"], second.Items.Select(image => image.Title));
        Assert.Equal(FindFilter.UncountedTotal, second.TotalCount);
    }

    // Pages past the middle are read from the end of the list. They must hold what reading from the start gives,
    // with ties, undated and nameless images, a short last page and a page past the end.
    [Fact]
    public async Task DeepImagePages_ReadFromTheEnd_MatchPagesReadFromTheStart()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var context = CreateContext();
        var date = new DateOnly(2021, 1, 1);
        context.Images.AddRange(
            new Image { Title = "b", Date = date },
            new Image { Title = "b", Date = date },
            new Image { Title = "a" },
            new Image(),
            new Image { Title = "" },
            new Image { Title = "c", Date = date.AddDays(1) },
            new Image { Title = "image 10", Date = date.AddDays(-1) },
            new Image { Title = "image 9" });
        await context.SaveChangesAsync(ct);
        var fromStart = new ImageRepository(context) { DeepPageOffset = int.MaxValue };
        var fromEnd = new ImageRepository(context) { DeepPageOffset = 0 };

        foreach (var sort in new[] { "title", "date", "updated_at", "created_at" })
        foreach (var direction in new[] { Cove.Core.Enums.SortDirection.Asc, Cove.Core.Enums.SortDirection.Desc })
        foreach (var skipCount in new[] { true, false })
        foreach (var filter in new[] { null, new ImageFilter { Organized = false } })
        for (var page = 1; page <= 4; page++)
        {
            var find = new FindFilter { Page = page, PerPage = 3, Sort = sort, Direction = direction, SkipCount = skipCount };
            var expected = await fromStart.FindAsync(filter, find, ct);
            var actual = await fromEnd.FindAsync(filter, find, ct);

            Assert.Equal(page switch { 1 or 2 => 3, 3 => 2, _ => 0 }, expected.Items.Count);
            Assert.Equal(expected.Items.Select(image => image.Id), actual.Items.Select(image => image.Id));
            Assert.Equal(expected.TotalCount, actual.TotalCount);
        }
    }

    // Undated images, galleries and groups count as the oldest, as videos do: first from oldest, last from
    // newest, alike in a single date sort and in a compound sort that starts with date.
    [Theory]
    [InlineData("image", Cove.Core.Enums.SortDirection.Asc, new[] { "missing", "older", "newer" })]
    [InlineData("image", Cove.Core.Enums.SortDirection.Desc, new[] { "newer", "older", "missing" })]
    [InlineData("gallery", Cove.Core.Enums.SortDirection.Asc, new[] { "missing", "older", "newer" })]
    [InlineData("gallery", Cove.Core.Enums.SortDirection.Desc, new[] { "newer", "older", "missing" })]
    [InlineData("group", Cove.Core.Enums.SortDirection.Asc, new[] { "missing", "older", "newer" })]
    [InlineData("group", Cove.Core.Enums.SortDirection.Desc, new[] { "newer", "older", "missing" })]
    public async Task DateSorts_PlaceUndatedImagesGalleriesAndGroupsAsOldestInSingleAndCompoundSorts(
        string entity,
        Cove.Core.Enums.SortDirection direction,
        string[] expected)
    {
        await using var context = CreateContext();
        var newer = new DateOnly(2024, 1, 1);
        var older = new DateOnly(2020, 1, 1);
        var single = new FindFilter { Page = 1, PerPage = 20, Sort = "date", Direction = direction };
        var compound = new FindFilter { Page = 1, PerPage = 20, Sorts = [new SortClause("date", direction), new SortClause("updated_at", direction)] };
        var ct = TestContext.Current.CancellationToken;
        string[] singleOrder;
        string[] compoundOrder;

        switch (entity)
        {
            case "image":
            {
                context.Images.AddRange(new Image { Title = "newer", Date = newer }, new Image { Title = "older", Date = older }, new Image { Title = "missing" });
                await context.SaveChangesAsync(ct);
                var repository = new ImageRepository(context);
                singleOrder = (await repository.FindAsync(null, single, ct)).Items.Select(image => image.Title!).ToArray();
                compoundOrder = (await repository.FindAsync(null, compound, ct)).Items.Select(image => image.Title!).ToArray();
                break;
            }
            case "gallery":
            {
                context.Galleries.AddRange(new Gallery { Title = "newer", Date = newer }, new Gallery { Title = "older", Date = older }, new Gallery { Title = "missing" });
                await context.SaveChangesAsync(ct);
                var repository = new GalleryRepository(context);
                singleOrder = (await repository.FindAsync(null, single, ct)).Items.Select(gallery => gallery.Title!).ToArray();
                compoundOrder = (await repository.FindAsync(null, compound, ct)).Items.Select(gallery => gallery.Title!).ToArray();
                break;
            }
            default:
            {
                context.Groups.AddRange(new Group { Name = "newer", Date = newer }, new Group { Name = "older", Date = older }, new Group { Name = "missing" });
                await context.SaveChangesAsync(ct);
                var repository = new GroupRepository(context);
                singleOrder = (await repository.FindAsync(null, single, ct)).Items.Select(group => group.Name).ToArray();
                compoundOrder = (await repository.FindAsync(null, compound, ct)).Items.Select(group => group.Name).ToArray();
                break;
            }
        }

        Assert.Equal(expected, singleOrder);
        Assert.Equal(expected, compoundOrder);
    }

    [Theory]
    [InlineData(Cove.Core.Enums.SortDirection.Asc, new[] { "missing", "shot first", "shot later" })]
    [InlineData(Cove.Core.Enums.SortDirection.Desc, new[] { "shot later", "shot first", "missing" })]
    public async Task VideoRepository_ProductionDateSort_IgnoresReleaseDateAndTreatsMissingAsOldest(
        Cove.Core.Enums.SortDirection direction,
        string[] expected)
    {
        await using var context = CreateContext();
        // Release dates run the other way, so ordering by them would fail.
        context.Videos.AddRange(
            new Video { Title = "a", Date = new DateOnly(2020, 1, 1), ProductionDate = new DateOnly(2023, 1, 1), Details = "shot later" },
            new Video { Title = "b", Date = new DateOnly(2024, 1, 1), ProductionDate = new DateOnly(2019, 1, 1), Details = "shot first" },
            new Video { Title = "c", Date = new DateOnly(2022, 1, 1), Details = "missing" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new VideoRepository(context);
        var (single, _) = await repository.FindAsync(
            filter: null,
            new FindFilter { Page = 1, PerPage = 20, Sort = "production_date", Direction = direction },
            ct: TestContext.Current.CancellationToken);
        var (compound, _) = await repository.FindAsync(
            filter: null,
            new FindFilter { Page = 1, PerPage = 20, Sorts = [new SortClause("production_date", direction), new SortClause("updated_at", direction)] },
            ct: TestContext.Current.CancellationToken);

        Assert.Equal(expected, single.Select(video => video.Details).ToArray());
        Assert.Equal(expected, compound.Select(video => video.Details).ToArray());
    }

    // Performer ages count from a video's production date, else its release date; videos without an age go last.
    [Theory]
    [InlineData(Cove.Core.Enums.SortDirection.Asc, new[] { "shot at 10", "released at 15", "shot at 20", "undated" })]
    [InlineData(Cove.Core.Enums.SortDirection.Desc, new[] { "shot at 20", "released at 15", "shot at 10", "undated" })]
    public async Task VideoRepository_PerformerAgeSort_UsesProductionDateBeforeReleaseDate(
        Cove.Core.Enums.SortDirection direction,
        string[] expected)
    {
        await using var context = CreateContext();
        var performer = new Performer { Name = "dated performer", Birthdate = new DateOnly(2000, 6, 1) };
        void Add(string details, DateOnly? releaseDate, DateOnly? productionDate)
        {
            var video = new Video { Title = details, Date = releaseDate, ProductionDate = productionDate, Details = details };
            video.VideoPerformers.Add(new VideoPerformer { Video = video, Performer = performer });
            context.Videos.Add(video);
        }
        // Release dates alone would put "shot at 10" at 24 and leave "shot at 20" without an age.
        Add("shot at 10", new DateOnly(2024, 7, 1), new DateOnly(2010, 7, 1));
        Add("released at 15", new DateOnly(2015, 7, 1), null);
        Add("shot at 20", null, new DateOnly(2020, 7, 1));
        Add("undated", null, null);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var (items, _) = await new VideoRepository(context).FindAsync(
            filter: null,
            new FindFilter { Page = 1, PerPage = 20, Sort = "performer_age", Direction = direction },
            ct: TestContext.Current.CancellationToken);

        Assert.Equal(expected, items.Select(video => video.Details).ToArray());
    }

    [Theory]
    [InlineData(false, new[] { 3, 4, 2, 1 })]
    [InlineData(true, new[] { 1, 2, 4, 3 })]
    public void VideoListWithCompilations_ProductionDateSort_TreatsUndatedVideosAndCompilationsAsOldest(bool descending, int[] expected)
    {
        var entries = new[]
        {
            new Cove.Api.Controllers.VideosController.VideoListEntryKey { Kind = "video", Id = 1, Date = new DateOnly(2020, 1, 1), ProductionDate = new DateOnly(2024, 1, 1) },
            new Cove.Api.Controllers.VideosController.VideoListEntryKey { Kind = "video", Id = 2, Date = new DateOnly(2025, 1, 1), ProductionDate = new DateOnly(2019, 1, 1) },
            new Cove.Api.Controllers.VideosController.VideoListEntryKey { Kind = "compilation", Id = 3, Date = new DateOnly(2021, 1, 1) },
            new Cove.Api.Controllers.VideosController.VideoListEntryKey { Kind = "video", Id = 4 },
        };

        var ordered = Cove.Api.Controllers.VideosController.ApplyVideoListEntrySorting(entries.AsQueryable(), "production_date", descending, seed: null);

        Assert.Equal(expected, ordered.Select(entry => entry.Id).ToArray());
    }

    // The Videos list with compilation groups orders its combined rows itself; undated rows count as the oldest there too.
    [Theory]
    [InlineData(false, new[] { 3, 2, 1 })]
    [InlineData(true, new[] { 1, 2, 3 })]
    public void VideoListWithCompilations_DateSort_TreatsMissingDatesAsOldest(bool descending, int[] expected)
    {
        var entries = new[]
        {
            new Cove.Api.Controllers.VideosController.VideoListEntryKey { Kind = "video", Id = 1, Date = new DateOnly(2024, 1, 1) },
            new Cove.Api.Controllers.VideosController.VideoListEntryKey { Kind = "video", Id = 2, Date = new DateOnly(2020, 1, 1) },
            new Cove.Api.Controllers.VideosController.VideoListEntryKey { Kind = "video", Id = 3 },
        };

        var ordered = Cove.Api.Controllers.VideosController.ApplyVideoListEntrySorting(entries.AsQueryable(), "date", descending, seed: null);

        Assert.Equal(expected, ordered.Select(entry => entry.Id).ToArray());
    }

    private static Video CreateVideoWithDimensions(string title, Folder folder, string basename, int width, int height)
    {
        var video = new Video { Title = title };
        video.Files.Add(new VideoFile
        {
            Basename = basename,
            ParentFolder = folder,
            Path = $"{folder.Path}/{basename}",
            Size = 1_000,
            Duration = 10,
            Width = width,
            Height = height,
            ModTime = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc),
        });
        return video;
    }

    private static Video CreateVideoWithTag(string title, Tag tag)
    {
        var video = new Video { Title = title };
        video.VideoTags.Add(new VideoTag { Video = video, Tag = tag });
        return video;
    }

    private static Video CreateVideoWithFile(
        string title,
        string folderPath,
        string basename,
        DateTime fileModTime,
        string code,
        Studio studio,
        Performer performer,
        IEnumerable<FileFingerprint> fingerprints)
    {
        var video = new Video
        {
            Title = title,
            Code = code,
            Studio = studio,
        };

        video.VideoPerformers.Add(new VideoPerformer { Video = video, Performer = performer });

        var file = new VideoFile
        {
            Video = video,
            Basename = basename,
            ParentFolder = new Folder { Path = folderPath, ModTime = fileModTime },
            Format = "mp4",
            Width = 1920,
            Height = 1080,
            Duration = 120,
            VideoCodec = "h264",
            AudioCodec = "aac",
            FrameRate = 30,
            BitRate = 1_000_000,
            Size = 1024,
            ModTime = fileModTime,
        };

        foreach (var fingerprint in fingerprints)
        {
            file.Fingerprints.Add(fingerprint);
        }

        video.Files.Add(file);

        return video;
    }

    private const int TestUserId = 1;

    private static void AddRating(CoveContext context, RatingHostType hostType, int hostId, int? value)
    {
        if (value.HasValue)
            context.Ratings.Add(new Rating { UserId = TestUserId, HostType = hostType, HostId = hostId, Value = value.Value });
    }

    [Fact]
    public async Task VideoRepository_RatingNullFilters_SeparateRatedAndUnrated()
    {
        await using var context = CreateContext();
        var rated = new Video { Title = "rated" };
        var unrated = new Video { Title = "unrated" };
        context.Videos.AddRange(rated, unrated);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        context.Ratings.Add(new Rating { UserId = TestUserId, HostType = RatingHostType.Video, HostId = rated.Id, Value = 80 });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new VideoRepository(context);

        // NotNull => only entities the current user has rated; IsNull => only unrated.
        var (notNull, _) = await repository.FindAsync(new VideoFilter { RatingCriterion = new IntCriterion { Modifier = CriterionModifier.NotNull } }, new FindFilter { Page = 1, PerPage = 20 }, TestContext.Current.CancellationToken);
        var (isNull, _) = await repository.FindAsync(new VideoFilter { RatingCriterion = new IntCriterion { Modifier = CriterionModifier.IsNull } }, new FindFilter { Page = 1, PerPage = 20 }, TestContext.Current.CancellationToken);

        Assert.Equal(["rated"], notNull.Select(video => video.Title ?? string.Empty).ToArray());
        Assert.Equal(["unrated"], isNull.Select(video => video.Title ?? string.Empty).ToArray());
    }

    private static void AddVideoAffinity(CoveContext context, int videoId, int viewCount = 0, int likeCount = 0, DateTime? lastConsumedAt = null)
    {
        context.UserEntityAffinities.Add(new UserEntityAffinity { UserId = TestUserId, HostType = AffinityHostType.Video, HostId = videoId, ViewCount = viewCount, LikeCount = likeCount, LastConsumedAt = lastConsumedAt });
    }

    private static void AddLikeInteraction(CoveContext context, int videoId, DateTime at)
    {
        context.Interactions.Add(new Interaction { UserId = TestUserId, HostType = InteractionHostType.Video, HostId = videoId, Kind = InteractionKind.LikeCount, At = at });
    }

    async ValueTask IAsyncLifetime.InitializeAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        _database = await CovePostgresDatabase.CreateAsync(ct);
        await using var context = _database.CreateContext();
        context.Users.Add(new User { Id = TestUserId, Username = "test-user", PasswordHash = "test" });
        await context.SaveChangesAsync(ct);
        await _database.SyncIdentitySequencesAsync(ct);
    }

    async ValueTask IAsyncDisposable.DisposeAsync()
    {
        if (_database != null)
            await _database.DisposeAsync();
    }

    private CoveContext CreateContext()
    {
        var principalAccessor = new CurrentPrincipalAccessor();
        principalAccessor.Set(new CovePrincipal
        {
            UserId = TestUserId,
            Username = "test-user",
            Kind = PrincipalKind.User,
            Permissions = new HashSet<string> { "*" },
            Roles = new HashSet<string>(),
        });

        return new CoveContext(_database!.CreateOptions(), principalAccessor);
    }
}
