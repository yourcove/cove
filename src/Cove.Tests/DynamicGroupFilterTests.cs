using System.Diagnostics;
using System.Text.Json;
using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;

namespace Cove.Tests;

/// <summary>
/// A groups criterion on a dynamic group matches what the group's own page lists (#1070).
/// </summary>
[RequiresPostgres]
public class DynamicGroupFilterTests
{
    private const int UserId = 7;
    private const int OtherUserId = 8;

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task LikedAtGroup_RespectsRelatedReadAccess(bool listPerformers)
    {
        await using var scope = await CreateContextAsync();
        scope.SignIn(UserId);
        var db = scope.Context;
        var library = await SeedLibraryAsync(db);
        db.Interactions.Add(new Interaction
        {
            UserId = UserId, HostId = library.Alpha.Id, HostType = InteractionHostType.Video,
            Kind = InteractionKind.LikeCount,
        });
        var filter = new { likedAtCriterion = new { modifier = "NOT_NULL" } };
        var group = await AddFilterGroupAsync(db, "Liked", listPerformers
            ? filter
            : new { performerFilterCriterion = new { objectFilter = filter } });
        var performers = new PerformerRepository(db);
        var member = new PerformerFilter { GroupsCriterion = Includes(group).GroupsCriterion };
        async Task<int> CountAsync() => listPerformers
            ? (await performers.FindAsync(member, null, Ct)).TotalCount
            : (await FindVideoIdsAsync(db, Includes(group))).Length;

        Assert.Equal(1, await CountAsync());
        scope.PrincipalAccessor.Set(new CovePrincipal
        {
            UserId = UserId, Username = "restricted", Kind = PrincipalKind.User,
            Roles = new HashSet<string>(),
            Permissions = new HashSet<string> { Permissions.GroupsRead, listPerformers ? Permissions.PerformersRead : Permissions.VideosRead },
            ReadRestrictedEntityKinds = new HashSet<string> { listPerformers ? EntityKinds.Performer : EntityKinds.Video },
        });
        Assert.Equal(0, await CountAsync());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task LikedAtGroup_MatchesAnEarlierLikeOnlyForItsUser(bool viaPerformer)
    {
        await using var scope = await CreateContextAsync();
        scope.SignIn(UserId);
        var (db, library) = (scope.Context, await SeedLibraryAsync(scope.Context));
        var day = new DateTime(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        Interaction Like(int userId, DateTime at) => new()
        {
            UserId = userId, HostId = library.Alpha.Id, HostType = InteractionHostType.Video,
            Kind = InteractionKind.LikeCount, At = at,
        };
        db.Interactions.AddRange(Like(UserId, day), Like(UserId, day.AddDays(2)), Like(OtherUserId, day.AddDays(2)));
        var filter = new
        {
            likedAtCriterion = new { modifier = "BETWEEN", value = day, value2 = day.AddDays(1) },
        };
        var group = await AddFilterGroupAsync(db, "Liked in range", viaPerformer
            ? new { performerFilterCriterion = new { objectFilter = filter } }
            : filter);

        Assert.Equal([library.Alpha.Id], await FindVideoIdsAsync(db, Includes(group)));
        Assert.Equal([library.Alpha.Id], await GroupPageVideoIdsAsync(scope, group));
        scope.SignIn(OtherUserId);
        Assert.Empty(await FindVideoIdsAsync(db, Includes(group)));
        Assert.Empty(await GroupPageVideoIdsAsync(scope, group));
    }

    [Fact]
    public async Task SaveForLater_IncludeAndExclude_MatchTheCurrentUsersBookmarks()
    {
        await using var scope = await CreateContextAsync();
        scope.SignIn(UserId);
        var (db, library) = (scope.Context, await SeedLibraryAsync(scope.Context));
        db.UserBookmarks.AddRange(
            new UserBookmark { UserId = UserId, HostType = AffinityHostType.Video, HostId = library.Alpha.Id },
            new UserBookmark { UserId = UserId, HostType = AffinityHostType.Performer, HostId = library.Alpha.Id },
            new UserBookmark { UserId = OtherUserId, HostType = AffinityHostType.Video, HostId = library.Beta.Id });
        await db.SaveChangesAsync(Ct);

        Assert.Equal([library.Alpha.Id], await FindVideoIdsAsync(db, Includes(library.SaveForLater)));
        Assert.Equal([library.Beta.Id, library.Delta.Id, library.Gamma.Id], await FindVideoIdsAsync(db, ExcludesVia(library.SaveForLater)));
        Assert.Equal([library.Beta.Id, library.Delta.Id, library.Gamma.Id], await FindVideoIdsAsync(db, ExcludesModifier(library.SaveForLater)));
        Assert.Equal(await GroupPageVideoIdsAsync(scope, library.SaveForLater), await FindVideoIdsAsync(db, Includes(library.SaveForLater)));
    }

    [Fact]
    public async Task WatchHistory_IncludeAndExclude_MatchTheCurrentUsersHistory()
    {
        await using var scope = await CreateContextAsync();
        scope.SignIn(UserId);
        var (db, library) = (scope.Context, await SeedLibraryAsync(scope.Context));
        db.UserEntityAffinities.AddRange(
            new UserEntityAffinity { UserId = UserId, HostType = AffinityHostType.Video, HostId = library.Alpha.Id, LastConsumedAt = DateTime.UtcNow },
            new UserEntityAffinity { UserId = UserId, HostType = AffinityHostType.Video, HostId = library.Beta.Id, IsFavorite = true },
            new UserEntityAffinity { UserId = OtherUserId, HostType = AffinityHostType.Video, HostId = library.Gamma.Id, LastConsumedAt = DateTime.UtcNow });
        await db.SaveChangesAsync(Ct);

        Assert.Equal([library.Alpha.Id], await FindVideoIdsAsync(db, Includes(library.WatchHistory)));
        Assert.Equal([library.Beta.Id, library.Delta.Id, library.Gamma.Id], await FindVideoIdsAsync(db, ExcludesVia(library.WatchHistory)));
        Assert.Equal(await GroupPageVideoIdsAsync(scope, library.WatchHistory), await FindVideoIdsAsync(db, Includes(library.WatchHistory)));
    }

    [Fact]
    public async Task ContinueWatching_IncludeAndExclude_UseTheGroupPagesRules()
    {
        await using var scope = await CreateContextAsync();
        scope.SignIn(UserId);
        var (db, library) = (scope.Context, await SeedLibraryAsync(scope.Context));
        var now = DateTime.UtcNow;
        db.UserEntityAffinities.AddRange(
            // Started, a quarter in: continuing.
            new UserEntityAffinity { UserId = UserId, HostType = AffinityHostType.Video, HostId = library.Alpha.Id, LastConsumedAt = now, LastPositionSec = 25 },
            // Watched to the last 5%: finished, not continuing.
            new UserEntityAffinity { UserId = UserId, HostType = AffinityHostType.Video, HostId = library.Beta.Id, LastConsumedAt = now, LastPositionSec = 97 },
            // Completed before: not continuing.
            new UserEntityAffinity { UserId = UserId, HostType = AffinityHostType.Video, HostId = library.Gamma.Id, LastConsumedAt = now, LastPositionSec = 10, CompleteCount = 1 },
            // Another user's progress.
            new UserEntityAffinity { UserId = OtherUserId, HostType = AffinityHostType.Video, HostId = library.Delta.Id, LastConsumedAt = now, LastPositionSec = 10 });
        await db.SaveChangesAsync(Ct);

        Assert.Equal([library.Alpha.Id], await FindVideoIdsAsync(db, Includes(library.ContinueWatching)));
        Assert.Equal([library.Beta.Id, library.Delta.Id, library.Gamma.Id], await FindVideoIdsAsync(db, ExcludesVia(library.ContinueWatching)));
        Assert.Equal(await GroupPageVideoIdsAsync(scope, library.ContinueWatching), await FindVideoIdsAsync(db, Includes(library.ContinueWatching)));
    }

    [Fact]
    public async Task FilterGroup_IncludeAndExclude_MatchTheSavedFiltersResults()
    {
        await using var scope = await CreateContextAsync();
        scope.SignIn(UserId);
        var (db, library) = (scope.Context, await SeedLibraryAsync(scope.Context));
        var group = await AddFilterGroupAsync(db, "Titled a", new { titleCriterion = new StringCriterion { Value = "a", Modifier = CriterionModifier.Includes } }, q: "Alpha");

        Assert.Equal([library.Alpha.Id], await FindVideoIdsAsync(db, Includes(group)));
        Assert.Equal([library.Beta.Id, library.Delta.Id, library.Gamma.Id], await FindVideoIdsAsync(db, ExcludesVia(group)));
        Assert.Equal(await GroupPageVideoIdsAsync(scope, group), await FindVideoIdsAsync(db, Includes(group)));
    }

    [Fact]
    public async Task DynamicGroupCriterion_ComposesWithOtherCriteriaAndFixedGroups()
    {
        await using var scope = await CreateContextAsync();
        scope.SignIn(UserId);
        var (db, library) = (scope.Context, await SeedLibraryAsync(scope.Context));
        db.UserBookmarks.AddRange(
            new UserBookmark { UserId = UserId, HostType = AffinityHostType.Video, HostId = library.Alpha.Id },
            new UserBookmark { UserId = UserId, HostType = AffinityHostType.Video, HostId = library.Beta.Id });
        await db.SaveChangesAsync(Ct);

        var bookmarkedAndTitled = Includes(library.SaveForLater);
        bookmarkedAndTitled.TitleCriterion = new StringCriterion { Value = "Beta", Modifier = CriterionModifier.Equals };
        Assert.Equal([library.Beta.Id], await FindVideoIdsAsync(db, bookmarkedAndTitled));

        // Fixed group Static holds Gamma and Alpha; either group, both groups, and one but not the other.
        Assert.Equal([library.Alpha.Id, library.Beta.Id, library.Gamma.Id],
            await FindVideoIdsAsync(db, new VideoFilter { GroupsCriterion = new MultiIdCriterion { Value = [library.SaveForLater.Id, library.Static.Id] } }));
        Assert.Equal([library.Alpha.Id],
            await FindVideoIdsAsync(db, new VideoFilter { GroupsCriterion = new MultiIdCriterion { Value = [library.SaveForLater.Id, library.Static.Id], Modifier = CriterionModifier.IncludesAll } }));
        Assert.Equal([library.Beta.Id],
            await FindVideoIdsAsync(db, new VideoFilter { GroupsCriterion = new MultiIdCriterion { Value = [library.SaveForLater.Id], Excludes = [library.Static.Id] } }));

        // Inside an expression: bookmarked OR titled Delta.
        var expression = new FilterExpression<VideoFilter>
        {
            Operator = FilterExpressionOperator.Or,
            Children =
            [
                new FilterExpressionNode<VideoFilter> { Filter = Includes(library.SaveForLater) },
                new FilterExpressionNode<VideoFilter> { Filter = new VideoFilter { TitleCriterion = new StringCriterion { Value = "Delta", Modifier = CriterionModifier.Equals } } },
            ],
        };
        Assert.Equal([library.Alpha.Id, library.Beta.Id, library.Delta.Id], await FindVideoIdsAsync(db, null, expression));
    }

    [Fact]
    public async Task FixedGroups_StillMatchTheirStoredItems()
    {
        await using var scope = await CreateContextAsync();
        scope.SignIn(UserId);
        var (db, library) = (scope.Context, await SeedLibraryAsync(scope.Context));

        Assert.Equal([library.Alpha.Id, library.Gamma.Id], await FindVideoIdsAsync(db, Includes(library.Static)));
        Assert.Equal([library.Beta.Id, library.Delta.Id], await FindVideoIdsAsync(db, ExcludesVia(library.Static)));
        Assert.Equal([library.Beta.Id, library.Delta.Id], await FindVideoIdsAsync(db, new VideoFilter { GroupsCriterion = new MultiIdCriterion { Modifier = CriterionModifier.IsNull } }));
    }

    [Fact]
    public async Task StrayFixedItemsOnDynamicGroups_AreIgnored()
    {
        await using var scope = await CreateContextAsync();
        scope.SignIn(UserId);
        var (db, library) = (scope.Context, await SeedLibraryAsync(scope.Context));
        // Stored on Save for Later before #1149 stopped such writes; Delta is not bookmarked.
        db.GroupItems.Add(new GroupItem { GroupId = library.SaveForLater.Id, Kind = GroupItemKind.Video, HostType = "video", HostId = library.Delta.Id, VideoId = library.Delta.Id });
        db.UserBookmarks.Add(new UserBookmark { UserId = UserId, HostType = AffinityHostType.Video, HostId = library.Beta.Id });
        await db.SaveChangesAsync(Ct);

        Assert.Equal([library.Beta.Id], await FindVideoIdsAsync(db, Includes(library.SaveForLater)));
        Assert.Equal([library.Alpha.Id, library.Delta.Id, library.Gamma.Id], await FindVideoIdsAsync(db, ExcludesVia(library.SaveForLater)));
        // "In no group" counts only static groups' items, so the stray item does not put Delta in one.
        Assert.Equal([library.Beta.Id, library.Delta.Id], await FindVideoIdsAsync(db, new VideoFilter { GroupsCriterion = new MultiIdCriterion { Modifier = CriterionModifier.IsNull } }));
        Assert.Equal([library.Alpha.Id, library.Gamma.Id], await FindVideoIdsAsync(db, new VideoFilter { GroupsCriterion = new MultiIdCriterion { Modifier = CriterionModifier.NotNull } }));
    }

    [Fact]
    public async Task FilterGroup_ReferencingAnotherDynamicGroup_Resolves()
    {
        await using var scope = await CreateContextAsync();
        scope.SignIn(UserId);
        var (db, library) = (scope.Context, await SeedLibraryAsync(scope.Context));
        db.UserBookmarks.AddRange(
            new UserBookmark { UserId = UserId, HostType = AffinityHostType.Video, HostId = library.Alpha.Id },
            new UserBookmark { UserId = UserId, HostType = AffinityHostType.Video, HostId = library.Delta.Id });
        await db.SaveChangesAsync(Ct);
        var group = await AddFilterGroupAsync(db, "Saved, not fixed", new
        {
            groupsCriterion = new MultiIdCriterion { Value = [library.SaveForLater.Id], Excludes = [library.Static.Id] },
        });

        Assert.Equal([library.Delta.Id], await FindVideoIdsAsync(db, Includes(group)));
        Assert.Equal([library.Delta.Id], await GroupPageVideoIdsAsync(scope, group));
    }

    [Fact]
    public async Task FilterGroupCycle_IsRejectedOnTheListAndOnTheGroupPage()
    {
        await using var scope = await CreateContextAsync();
        scope.SignIn(UserId);
        var (db, _) = (scope.Context, await SeedLibraryAsync(scope.Context));
        var first = await AddFilterGroupAsync(db, "First", new { });
        var second = await AddFilterGroupAsync(db, "Second", new { groupsCriterion = new MultiIdCriterion { Value = [first.Id] } });
        first.QueryJson = FilterGroupJson(new { groupsCriterion = new MultiIdCriterion { Excludes = [second.Id] } });
        var self = await AddFilterGroupAsync(db, "Self", new { });
        self.QueryJson = FilterGroupJson(new { groupsCriterion = new MultiIdCriterion { Value = [self.Id] } });
        await db.SaveChangesAsync(Ct);

        var direct = await Assert.ThrowsAsync<FilterCriterionException>(() => FindVideoIdsAsync(db, Includes(self)));
        Assert.Contains("\"Self\"", direct.Message);
        await Assert.ThrowsAsync<FilterCriterionException>(() => FindVideoIdsAsync(db, Includes(first)));
        await Assert.ThrowsAsync<FilterCriterionException>(() => GroupPageVideoIdsAsync(scope, second));
        await Assert.ThrowsAsync<FilterCriterionException>(() => GroupPageVideoIdsAsync(scope, self));
    }

    [Fact]
    public async Task Performers_MatchThroughTheirVideosInADynamicGroup()
    {
        await using var scope = await CreateContextAsync();
        scope.SignIn(UserId);
        var (db, library) = (scope.Context, await SeedLibraryAsync(scope.Context));
        db.UserBookmarks.Add(new UserBookmark { UserId = UserId, HostType = AffinityHostType.Video, HostId = library.Beta.Id });
        await db.SaveChangesAsync(Ct);
        var repository = new PerformerRepository(db);

        async Task<string[]> NamesAsync(MultiIdCriterion criterion)
            => (await repository.FindAsync(new PerformerFilter { GroupsCriterion = criterion }, new FindFilter { PerPage = 50, Sort = "name" }, Ct))
                .Items.Select(performer => performer.Name).ToArray();

        Assert.Equal(["Bea"], await NamesAsync(new MultiIdCriterion { Value = [library.SaveForLater.Id] }));
        Assert.Equal(["Ann"], await NamesAsync(new MultiIdCriterion { Excludes = [library.SaveForLater.Id] }));
        // Fixed groups still match through stored items, and excluding one now applies.
        Assert.Equal(["Ann"], await NamesAsync(new MultiIdCriterion { Value = [library.Static.Id] }));
        Assert.Equal(["Bea"], await NamesAsync(new MultiIdCriterion { Excludes = [library.Static.Id] }));
    }

    [Fact]
    public async Task Audio_MatchesPerUserSources_AndRejectsFilterGroups()
    {
        await using var scope = await CreateContextAsync();
        scope.SignIn(UserId);
        var (db, library) = (scope.Context, await SeedLibraryAsync(scope.Context));
        var kept = new Audio { Title = "Kept" };
        var other = new Audio { Title = "Other" };
        db.AddRange(kept, other);
        await db.SaveChangesAsync(Ct);
        db.UserBookmarks.Add(new UserBookmark { UserId = UserId, HostType = AffinityHostType.Audio, HostId = kept.Id });
        await db.SaveChangesAsync(Ct);
        var filterGroup = await AddFilterGroupAsync(db, "Audio filter", new { });
        var repository = new AudioRepository(db);

        var (included, _) = await repository.FindAsync(new AudioFilter { GroupsCriterion = new MultiIdCriterion { Value = [library.SaveForLater.Id] } }, new FindFilter { PerPage = 50 }, Ct);
        Assert.Equal([kept.Id], included.Select(audio => audio.Id).ToArray());
        var (excluded, _) = await repository.FindAsync(new AudioFilter { GroupsCriterion = new MultiIdCriterion { Excludes = [library.SaveForLater.Id] } }, new FindFilter { PerPage = 50 }, Ct);
        Assert.Equal([other.Id], excluded.Select(audio => audio.Id).ToArray());

        await Assert.ThrowsAsync<FilterCriterionException>(() => repository.FindAsync(
            new AudioFilter { GroupsCriterion = new MultiIdCriterion { Value = [filterGroup.Id] } }, new FindFilter { PerPage = 50 }, Ct));
    }

    [Fact]
    public async Task PerUserGroups_FollowTheSignedInUser()
    {
        await using var scope = await CreateContextAsync();
        scope.SignIn(UserId);
        var (db, library) = (scope.Context, await SeedLibraryAsync(scope.Context));
        db.UserBookmarks.Add(new UserBookmark { UserId = UserId, HostType = AffinityHostType.Video, HostId = library.Alpha.Id });
        await db.SaveChangesAsync(Ct);
        scope.SignIn(OtherUserId);

        Assert.Empty(await FindVideoIdsAsync(db, Includes(library.SaveForLater)));
    }

    /// <summary>
    /// Not an assertion of speed: reports how long a 1000-item page takes with a fixed group and with each dynamic
    /// source, to compare them. Runs only with COVE_GROUP_FILTER_TIMINGS=1.
    /// </summary>
    [Fact]
    public async Task QueryTimes_FixedAndDynamicGroups()
    {
        Assert.SkipUnless(Environment.GetEnvironmentVariable("COVE_GROUP_FILTER_TIMINGS") == "1", "Timing report; set COVE_GROUP_FILTER_TIMINGS=1 to run it.");
        await using var scope = await CreateContextAsync();
        scope.SignIn(UserId);
        var db = scope.Context;
        var library = await SeedLibraryAsync(db);
        const int videoCount = 5000;
        var videos = Enumerable.Range(0, videoCount).Select(index => new Video { Title = $"Bulk {index:D5}", MaxDuration = 100 }).ToList();
        db.Videos.AddRange(videos);
        await db.SaveChangesAsync(Ct);
        var now = DateTime.UtcNow;
        for (var index = 0; index < videoCount; index += 2)
        {
            db.GroupItems.Add(new GroupItem { GroupId = library.Static.Id, OrderIndex = index, Kind = GroupItemKind.Video, HostType = "video", HostId = videos[index].Id, VideoId = videos[index].Id });
            db.UserBookmarks.Add(new UserBookmark { UserId = UserId, HostType = AffinityHostType.Video, HostId = videos[index].Id });
            db.UserEntityAffinities.Add(new UserEntityAffinity { UserId = UserId, HostType = AffinityHostType.Video, HostId = videos[index].Id, LastConsumedAt = now, LastPositionSec = 10 });
        }
        await db.SaveChangesAsync(Ct);
        await db.Database.ExecuteSqlRawAsync("ANALYZE", Ct);
        var filterGroup = await AddFilterGroupAsync(db, "Bulk", new { titleCriterion = new StringCriterion { Value = "Bulk", Modifier = CriterionModifier.Includes } });

        var repository = new VideoRepository(db);
        foreach (var (label, group) in new[]
        {
            ("fixed", library.Static), ("save-for-later", library.SaveForLater), ("watch-history", library.WatchHistory),
            ("continue-watching", library.ContinueWatching), ("filter", filterGroup),
        })
        {
            foreach (var (mode, filter) in new[] { ("include", Includes(group)), ("exclude", ExcludesVia(group)) })
            {
                var page = new FindFilter { Page = 1, PerPage = 1000, Sort = "title" };
                await repository.FindAsync(filter, page, Ct);
                var samples = new List<double>();
                for (var run = 0; run < 5; run++)
                {
                    var stopwatch = Stopwatch.StartNew();
                    await repository.FindAsync(filter, page, Ct);
                    samples.Add(stopwatch.Elapsed.TotalMilliseconds);
                }
                samples.Sort();
                TestContext.Current.TestOutputHelper?.WriteLine($"group filter {label} {mode}: median {samples[2]:F1} ms, min {samples[0]:F1} ms (1000-item page of {videoCount + 4} videos)");
            }
        }
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static VideoFilter Includes(Group group) => new() { GroupsCriterion = new MultiIdCriterion { Value = [group.Id] } };

    // The UI excludes a group through the Excludes list.
    private static VideoFilter ExcludesVia(Group group) => new() { GroupsCriterion = new MultiIdCriterion { Excludes = [group.Id] } };

    private static VideoFilter ExcludesModifier(Group group) => new() { GroupsCriterion = new MultiIdCriterion { Value = [group.Id], Modifier = CriterionModifier.Excludes } };

    private static async Task<int[]> FindVideoIdsAsync(CoveContext db, VideoFilter? filter, FilterExpression<VideoFilter>? expression = null)
    {
        var (items, _) = await new VideoRepository(db).FindAsync(filter, new FindFilter { PerPage = 1000, Sort = "title" }, Ct, expression);
        return items.Select(video => video.Id).ToArray();
    }

    private static async Task<int[]> GroupPageVideoIdsAsync(TestContextScope scope, Group group)
    {
        var resolver = new DynamicGroupResolver(scope.Context,
        [
            new SaveForLaterDynamicGroupSource(scope.Context),
            new WatchHistoryDynamicGroupSource(scope.Context),
            new ContinueWatchingDynamicGroupSource(scope.Context),
            new FilterDynamicGroupSource(scope.Context, new VideoRepository(scope.Context), new ImageRepository(scope.Context)),
        ], scope.PrincipalAccessor);
        var page = await resolver.ResolvePageDtosAsync(group.Id, new FindFilter { Page = 1, PerPage = 1000 }, forceRefresh: true, Ct);
        var ids = page.Items.Where(item => item.HostType == "video").Select(item => item.HostId).ToHashSet();
        // In the list's title order, so the two can be compared as arrays.
        return await scope.Context.Videos.Where(video => ids.Contains(video.Id)).OrderBy(video => video.Title).Select(video => video.Id).ToArrayAsync(Ct);
    }

    private static string FilterGroupJson(object objectFilter, string? q = null)
        => JsonSerializer.Serialize(new { entityType = "video", findFilter = new { q }, objectFilter }, JsonSerializerOptions.Web);

    private static async Task<Group> AddFilterGroupAsync(CoveContext db, string name, object objectFilter, string? q = null)
    {
        var group = new Group
        {
            Name = name,
            Kind = GroupKind.Dynamic,
            QuerySourceKey = DynamicGroupResolver.FilterSourceKey,
            QueryJson = FilterGroupJson(objectFilter, q),
            AllowedHostTypes = ["video", "audio"],
        };
        db.Groups.Add(group);
        await db.SaveChangesAsync(Ct);
        return group;
    }

    private sealed record Library(Video Alpha, Video Beta, Video Gamma, Video Delta, Group Static, Group SaveForLater, Group WatchHistory, Group ContinueWatching);

    // Four videos (titles sort Alpha, Beta, Delta, Gamma; ids follow insertion); a fixed group holding Alpha and
    // Gamma; the three built-in groups. Ann appears in Alpha, Bea in Beta.
    private static async Task<Library> SeedLibraryAsync(CoveContext db)
    {
        var ann = new Performer { Name = "Ann" };
        var bea = new Performer { Name = "Bea" };
        var alpha = new Video { Title = "Alpha", MaxDuration = 100, VideoPerformers = [new VideoPerformer { Performer = ann }] };
        var beta = new Video { Title = "Beta", MaxDuration = 100, VideoPerformers = [new VideoPerformer { Performer = bea }] };
        var gamma = new Video { Title = "Gamma", MaxDuration = 100 };
        var delta = new Video { Title = "Delta", MaxDuration = 100 };
        var fixedGroup = new Group { Name = "Static" };
        var saveForLater = new Group { Name = "Save for Later", Kind = GroupKind.Dynamic, QuerySourceKey = DynamicGroupResolver.SaveForLaterSourceKey };
        var watchHistory = new Group { Name = "Watch History", Kind = GroupKind.Dynamic, QuerySourceKey = DynamicGroupResolver.WatchHistorySourceKey };
        var continueWatching = new Group { Name = "Continue Watching", Kind = GroupKind.Dynamic, QuerySourceKey = DynamicGroupResolver.ContinueWatchingSourceKey, AllowedHostTypes = ["video", "audio", "segment"] };
        db.AddRange(alpha, beta, gamma, delta, fixedGroup, saveForLater, watchHistory, continueWatching);
        await db.SaveChangesAsync(Ct);
        db.GroupItems.AddRange(
            new GroupItem { GroupId = fixedGroup.Id, OrderIndex = 0, Kind = GroupItemKind.Video, HostType = "video", HostId = alpha.Id, VideoId = alpha.Id },
            new GroupItem { GroupId = fixedGroup.Id, OrderIndex = 1, Kind = GroupItemKind.Video, HostType = "video", HostId = gamma.Id, VideoId = gamma.Id });
        await db.SaveChangesAsync(Ct);
        return new Library(alpha, beta, gamma, delta, fixedGroup, saveForLater, watchHistory, continueWatching);
    }

    private static CovePrincipal CreatePrincipal(int userId) => new()
    {
        UserId = userId,
        Username = $"user-{userId}",
        Kind = PrincipalKind.User,
        Roles = new HashSet<string>(),
        Permissions = new HashSet<string> { Permissions.All },
    };

    private static async Task<TestContextScope> CreateContextAsync()
    {
        var database = await CovePostgresDatabase.CreateAsync(Ct);
        try
        {
            await using (var seed = database.CreateContext())
            {
                seed.Users.AddRange(new[] { UserId, OtherUserId }.Select(id => new User { Id = id, Username = $"user-{id}", PasswordHash = "test" }));
                await seed.SaveChangesAsync(Ct);
            }
            await database.SyncIdentitySequencesAsync(Ct);
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }

        var principalAccessor = new CurrentPrincipalAccessor();
        return new TestContextScope(database, new FilterTestContext(database.CreateOptions(), principalAccessor), principalAccessor);
    }

    private sealed class FilterTestContext(DbContextOptions<CoveContext> options, ICurrentPrincipalAccessor principalAccessor) : CoveContext(options, principalAccessor);

    private sealed class TestContextScope(CovePostgresDatabase database, CoveContext context, CurrentPrincipalAccessor principalAccessor) : IAsyncDisposable
    {
        public CoveContext Context { get; } = context;
        public CurrentPrincipalAccessor PrincipalAccessor { get; } = principalAccessor;

        // Synchronous: the accessor keeps the principal in an AsyncLocal, which an async helper could not set for its caller.
        public void SignIn(int userId) => PrincipalAccessor.Set(CreatePrincipal(userId));

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            PrincipalAccessor.Set(null);
            await database.DisposeAsync();
        }
    }
}
