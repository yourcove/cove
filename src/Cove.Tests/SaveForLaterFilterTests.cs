using Cove.Api.Controllers;
using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Cove.Core.Events;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Data.Services;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using System.Text.Json;

namespace Cove.Tests;

/// <summary>
/// Every list whose items can be saved for later filters by the current user's own saved items.
/// </summary>
[RequiresPostgres]
public class SaveForLaterFilterTests
{
    private const int UserId = 7;
    private const int OtherUserId = 8;

    public static TheoryData<AffinityHostType> HostTypes => new()
    {
        AffinityHostType.Video, AffinityHostType.Image, AffinityHostType.Gallery, AffinityHostType.Audio, AffinityHostType.Text,
        AffinityHostType.Performer, AffinityHostType.Studio, AffinityHostType.Tag, AffinityHostType.Group,
    };

    [Theory]
    [MemberData(nameof(HostTypes))]
    public async Task SavedAndNotSaved_MatchOnlyTheCurrentUsersOwnItems(AffinityHostType hostType)
    {
        await using var scope = await CreateScopeAsync();
        // The current user saved the first item, another user the second, and nobody the third.
        var ids = await CreateHostsAsync(scope, hostType);
        scope.Context.UserBookmarks.AddRange(
            new UserBookmark { UserId = UserId, HostType = hostType, HostId = ids[0] },
            new UserBookmark { UserId = OtherUserId, HostType = hostType, HostId = ids[1] },
            // A saved item of another type with the same id is not this item.
            new UserBookmark { UserId = UserId, HostType = AffinityHostType.Face, HostId = ids[2] });
        await scope.Context.SaveChangesAsync(Ct);

        Assert.Equal([ids[0]], await FindAsync(scope, hostType, saved: true));
        Assert.Equal([ids[1], ids[2]], await FindAsync(scope, hostType, saved: false));

        scope.PrincipalAccessor.Set(Principal(OtherUserId));
        Assert.Equal([ids[1]], await FindAsync(scope, hostType, saved: true));
        Assert.Equal([ids[0], ids[2]], await FindAsync(scope, hostType, saved: false));
    }

    [Theory]
    [MemberData(nameof(HostTypes))]
    public async Task WithoutAUserAccount_NothingIsSaved(AffinityHostType hostType)
    {
        await using var scope = await CreateScopeAsync();
        var ids = await CreateHostsAsync(scope, hostType);
        scope.Context.UserBookmarks.Add(new UserBookmark { UserId = UserId, HostType = hostType, HostId = ids[0] });
        await scope.Context.SaveChangesAsync(Ct);

        scope.PrincipalAccessor.Set(Principal(null));

        Assert.Empty(await FindAsync(scope, hostType, saved: true));
        Assert.Equal(ids, await FindAsync(scope, hostType, saved: false));
    }

    [Theory]
    [MemberData(nameof(HostTypes))]
    public async Task CombinesWithAnotherCriterion(AffinityHostType hostType)
    {
        await using var scope = await CreateScopeAsync();
        var ids = await CreateHostsAsync(scope, hostType);
        scope.Context.UserBookmarks.AddRange(
            new UserBookmark { UserId = UserId, HostType = hostType, HostId = ids[0] },
            new UserBookmark { UserId = UserId, HostType = hostType, HostId = ids[1] });
        scope.Context.UserEntityAffinities.AddRange(
            new UserEntityAffinity { UserId = UserId, HostType = hostType, HostId = ids[1], IsFavorite = true },
            new UserEntityAffinity { UserId = UserId, HostType = hostType, HostId = ids[2], IsFavorite = true });
        await scope.Context.SaveChangesAsync(Ct);

        Assert.Equal([ids[1]], await FindAsync(scope, hostType, saved: true, favorite: true));
        Assert.Equal([ids[2]], await FindAsync(scope, hostType, saved: false, favorite: true));
    }

    [Fact]
    public async Task AppliesInExpressionsRelatedFiltersAndEveryWayToReadAVideoList()
    {
        await using var scope = await CreateScopeAsync();
        var ids = await CreateHostsAsync(scope, AffinityHostType.Video);
        var performer = new Performer { Name = "Saved performer" };
        scope.Context.Performers.Add(performer);
        await scope.Context.SaveChangesAsync(Ct);
        scope.Context.Set<VideoPerformer>().Add(new VideoPerformer { VideoId = ids[2], PerformerId = performer.Id });
        scope.Context.UserBookmarks.AddRange(
            new UserBookmark { UserId = UserId, HostType = AffinityHostType.Video, HostId = ids[0] },
            new UserBookmark { UserId = UserId, HostType = AffinityHostType.Performer, HostId = performer.Id });
        await scope.Context.SaveChangesAsync(Ct);
        var videos = new VideoRepository(scope.Context);
        VideoFilter Saved() => new() { SaveForLaterCriterion = new BoolCriterion { Value = true } };
        VideoFilter WithSavedPerformer() => new()
        {
            PerformerFilterCriterion = new RelatedFilterCriterion<PerformerFilter>
            {
                ObjectFilter = new PerformerFilter { SaveForLaterCriterion = new BoolCriterion { Value = true } },
            },
        };

        Assert.Equal([ids[0]], await videos.FindIdsAsync(Saved(), null, int.MaxValue, Ct));
        Assert.Equal(1, (await videos.AggregateAsync(Saved(), null, Ct)).Count);
        Assert.Equal([ids[2]], await videos.FindIdsAsync(WithSavedPerformer(), null, int.MaxValue, Ct));

        var not = new FilterExpression<VideoFilter> { Operator = FilterExpressionOperator.Not, Children = [new() { Filter = Saved() }] };
        Assert.Equal([ids[1], ids[2]], (await videos.FindIdsAsync(null, null, int.MaxValue, Ct, not)).Order());
        var any = new FilterExpression<VideoFilter> { Operator = FilterExpressionOperator.Or, Children = [new() { Filter = Saved() }, new() { Filter = WithSavedPerformer() }] };
        Assert.Equal([ids[0], ids[2]], (await videos.FindIdsAsync(null, null, int.MaxValue, Ct, any)).Order());
    }

    [Fact]
    public async Task CombinesInExpressionsForImages()
    {
        await using var scope = await CreateScopeAsync();
        var ids = await CreateHostsAsync(scope, AffinityHostType.Image);
        scope.Context.UserBookmarks.Add(new UserBookmark { UserId = UserId, HostType = AffinityHostType.Image, HostId = ids[0] });
        await scope.Context.SaveChangesAsync(Ct);
        var repository = new ImageRepository(scope.Context);
        FilterExpressionNode<ImageFilter> saved = new() { Filter = new ImageFilter { SaveForLaterCriterion = new BoolCriterion { Value = true } } };
        FilterExpressionNode<ImageFilter> second = new() { Filter = new ImageFilter { TitleCriterion = new StringCriterion { Value = "item 2", Modifier = CriterionModifier.Equals } } };

        async Task ExpectAsync(int[] expected, FilterExpression<ImageFilter> expression)
        {
            var (items, total) = await repository.FindAsync(null, null, Ct, expression);
            Assert.Equal(expected, items.Select(item => item.Id).Order());
            Assert.Equal(expected.Length, total);
            Assert.Equal(expected.Length, (await repository.AggregateAsync(null, null, Ct, expression)).Count);
        }

        await ExpectAsync([ids[0], ids[1]], new() { Operator = FilterExpressionOperator.Or, Children = [saved, second] });
        await ExpectAsync([ids[1], ids[2]], new() { Operator = FilterExpressionOperator.Not, Children = [saved] });
    }

    [Fact]
    public async Task CombinesInExpressionsForGalleries()
    {
        await using var scope = await CreateScopeAsync();
        var ids = await CreateHostsAsync(scope, AffinityHostType.Gallery);
        scope.Context.UserBookmarks.Add(new UserBookmark { UserId = UserId, HostType = AffinityHostType.Gallery, HostId = ids[0] });
        await scope.Context.SaveChangesAsync(Ct);
        var repository = new GalleryRepository(scope.Context);
        FilterExpressionNode<GalleryFilter> saved = new() { Filter = new GalleryFilter { SaveForLaterCriterion = new BoolCriterion { Value = true } } };
        FilterExpressionNode<GalleryFilter> second = new() { Filter = new GalleryFilter { TitleCriterion = new StringCriterion { Value = "item 2", Modifier = CriterionModifier.Equals } } };

        async Task ExpectAsync(int[] expected, FilterExpression<GalleryFilter> expression)
        {
            var (items, total) = await repository.FindAsync(null, null, Ct, expression);
            Assert.Equal(expected, items.Select(item => item.Id).Order());
            Assert.Equal(expected.Length, total);
            Assert.Equal(expected.Length, (await repository.AggregateAsync(null, null, Ct, expression)).Count);
        }

        await ExpectAsync([ids[0], ids[1]], new() { Operator = FilterExpressionOperator.Or, Children = [saved, second] });
        await ExpectAsync([ids[1], ids[2]], new() { Operator = FilterExpressionOperator.Not, Children = [saved] });
    }

    // Audios and texts have a filter of their own here, separate from the one of their lists.
    [Theory]
    [InlineData(AffinityHostType.Video, "video")]
    [InlineData(AffinityHostType.Image, "image")]
    [InlineData(AffinityHostType.Audio, "audio")]
    [InlineData(AffinityHostType.Text, "text")]
    public async Task FilterGroup_ResolvesForTheCurrentUser(AffinityHostType hostType, string entityType)
    {
        await using var scope = await CreateScopeAsync();
        var ids = await CreateHostsAsync(scope, hostType);
        scope.Context.UserBookmarks.AddRange(
            new UserBookmark { UserId = UserId, HostType = hostType, HostId = ids[0] },
            new UserBookmark { UserId = OtherUserId, HostType = hostType, HostId = ids[1] });
        await scope.Context.SaveChangesAsync(Ct);
        async Task<List<int>> ResolveAsync(int userId, bool saved)
        {
            scope.PrincipalAccessor.Set(Principal(userId));
            var group = new Group
            {
                Name = "Filter group",
                Kind = GroupKind.Dynamic,
                QuerySourceKey = DynamicGroupResolver.FilterSourceKey,
                QueryJson = JsonSerializer.Serialize(new { entityType, objectFilter = new { saveForLaterCriterion = new { value = saved } } }),
            };
            var source = new FilterDynamicGroupSource(scope.Context, new VideoRepository(scope.Context), new ImageRepository(scope.Context));
            var result = await source.ResolveAsync(group, new DynamicGroupResolveContext(userId, 0, 50, true), Ct);
            Assert.Equal(result.Items.Count, result.TotalCount);
            return [.. result.Items.Select(item => item.HostId).Order()];
        }

        Assert.Equal([ids[0]], await ResolveAsync(UserId, saved: true));
        Assert.Equal([ids[1], ids[2]], await ResolveAsync(UserId, saved: false));
        Assert.Equal([ids[1]], await ResolveAsync(OtherUserId, saved: true));
    }

    // /videos/find answers a repeated query from a cache for a second. The bulk edit writes bookmarks with one
    // SQL statement rather than through SaveChanges, and the refresh after it must still show the change.
    [Fact]
    public async Task VideoList_ReflectsABulkSaveMadeInsideTheCacheWindow_AndIsNeverSharedBetweenUsers()
    {
        await using var scope = await CreateScopeAsync();
        var ids = await CreateHostsAsync(scope, AffinityHostType.Video);
        var controller = new VideosController(
            new VideoRepository(scope.Context), scope.Context, null!, null!, null!, new MemoryCache(new MemoryCacheOptions()), null!, null!,
            new NoOpUserEngagementService(), new CustomFieldService(scope.Context), new EventBus(),
            principalAccessor: scope.PrincipalAccessor, libraryWriteSignal: scope.WriteSignal);
        async Task<List<int>> FindAsync()
        {
            var query = new VideoFilteredQueryRequest { ObjectFilter = new VideoFilter { SaveForLaterCriterion = new BoolCriterion { Value = true } } };
            var response = Assert.IsType<OkObjectResult>(await controller.FindPost(query, Ct));
            return [.. Assert.IsType<PaginatedResponse<VideoDto>>(response.Value).Items.Select(video => video.Id).Order()];
        }

        Assert.Empty(await FindAsync());
        await BulkBookmarks.SetAsync(scope.Context, UserId, AffinityHostType.Video, [ids[0], ids[1]], true, Ct);
        Assert.Equal([ids[0], ids[1]], await FindAsync());

        scope.PrincipalAccessor.Set(Principal(OtherUserId));
        Assert.Empty(await FindAsync());

        scope.PrincipalAccessor.Set(Principal(UserId));
        await BulkBookmarks.SetAsync(scope.Context, UserId, AffinityHostType.Video, [ids[0]], false, Ct);
        Assert.Equal([ids[1]], await FindAsync());
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static async Task<List<int>> FindAsync(Scope scope, AffinityHostType hostType, bool saved, bool? favorite = null)
    {
        var db = scope.Context;
        var page = new FindFilter { PerPage = 50 };
        var savedCriterion = new BoolCriterion { Value = saved };
        var favoriteCriterion = favorite is bool value ? new BoolCriterion { Value = value } : null;
        static async Task<(IEnumerable<int> Ids, int TotalCount)> IdsAsync<T>(Task<(IReadOnlyList<T> Items, int TotalCount)> find) where T : BaseEntity
        {
            var (items, totalCount) = await find;
            return (items.Select(item => item.Id), totalCount);
        }

        var (ids, total) = hostType switch
        {
            AffinityHostType.Video => await IdsAsync(new VideoRepository(db).FindAsync(new VideoFilter { SaveForLaterCriterion = savedCriterion, FavoriteCriterion = favoriteCriterion }, page, Ct)),
            AffinityHostType.Image => await IdsAsync(new ImageRepository(db).FindAsync(new ImageFilter { SaveForLaterCriterion = savedCriterion, FavoriteCriterion = favoriteCriterion }, page, Ct)),
            AffinityHostType.Gallery => await IdsAsync(new GalleryRepository(db).FindAsync(new GalleryFilter { SaveForLaterCriterion = savedCriterion, FavoriteCriterion = favoriteCriterion }, page, Ct)),
            AffinityHostType.Audio => await IdsAsync(new AudioRepository(db).FindAsync(new AudioFilter { SaveForLaterCriterion = savedCriterion, FavoriteCriterion = favoriteCriterion }, page, Ct)),
            AffinityHostType.Text => await IdsAsync(new TextDocumentRepository(db).FindAsync(new TextDocumentFilter { SaveForLaterCriterion = savedCriterion, FavoriteCriterion = favoriteCriterion }, page, Ct)),
            AffinityHostType.Performer => await IdsAsync(new PerformerRepository(db).FindAsync(new PerformerFilter { SaveForLaterCriterion = savedCriterion, FavoriteCriterion = favoriteCriterion }, page, Ct)),
            AffinityHostType.Studio => await IdsAsync(new StudioRepository(db).FindAsync(new StudioFilter { SaveForLaterCriterion = savedCriterion, FavoriteCriterion = favoriteCriterion }, page, Ct)),
            AffinityHostType.Tag => await IdsAsync(new TagRepository(db).FindAsync(new TagFilter { SaveForLaterCriterion = savedCriterion, FavoriteCriterion = favoriteCriterion }, page, Ct)),
            AffinityHostType.Group => await IdsAsync(new GroupRepository(db).FindAsync(new GroupFilter { SaveForLaterCriterion = savedCriterion, FavoriteCriterion = favoriteCriterion }, page, Ct)),
            _ => throw new ArgumentOutOfRangeException(nameof(hostType)),
        };
        // Only the items a test made; the database also has built-in groups.
        var found = ids.Where(scope.HostIds.Contains).Order().ToList();
        Assert.Equal(ids.Count(), total);
        return found;
    }

    private static async Task<List<int>> CreateHostsAsync(Scope scope, AffinityHostType hostType)
    {
        Func<string, BaseEntity> create = hostType switch
        {
            AffinityHostType.Video => name => new Video { Title = name },
            AffinityHostType.Image => name => new Image { Title = name },
            AffinityHostType.Gallery => name => new Gallery { Title = name },
            AffinityHostType.Audio => name => new Audio { Title = name },
            AffinityHostType.Text => name => new TextDocument { Title = name },
            AffinityHostType.Performer => name => new Performer { Name = name },
            AffinityHostType.Studio => name => new Studio { Name = name },
            AffinityHostType.Tag => name => new Tag { Name = name },
            AffinityHostType.Group => name => new Group { Name = name },
            _ => throw new ArgumentOutOfRangeException(nameof(hostType)),
        };
        List<BaseEntity> items = [create("item 1"), create("item 2"), create("item 3")];
        scope.Context.AddRange(items);
        await scope.Context.SaveChangesAsync(Ct);
        scope.HostIds = [.. items.Select(item => item.Id)];
        return [.. items.Select(item => item.Id).Order()];
    }

    private static CovePrincipal Principal(int? userId) => new()
    {
        UserId = userId,
        Username = userId is null ? "token" : $"user-{userId}",
        Kind = userId is null ? PrincipalKind.ApiToken : PrincipalKind.User,
        Roles = new HashSet<string>(),
        Permissions = new HashSet<string> { Permissions.All },
    };

    private static async Task<Scope> CreateScopeAsync()
    {
        var database = await CovePostgresDatabase.CreateAsync(Ct);
        try
        {
            await using (var seed = database.CreateContext())
            {
                seed.Users.AddRange(new User { Id = UserId, Username = "user-7", PasswordHash = "test" }, new User { Id = OtherUserId, Username = "user-8", PasswordHash = "test" });
                await seed.SaveChangesAsync(Ct);
            }
            await database.SyncIdentitySequencesAsync(Ct);
        }
        catch
        {
            await database.DisposeAsync();
            throw;
        }

        var signal = new LibraryWriteSignal();
        var principalAccessor = new TestPrincipalAccessor();
        principalAccessor.Set(Principal(UserId));
        var options = database.CreateOptions(builder => builder.AddInterceptors(new LibraryWriteSignalInterceptor(signal)));
        return new Scope(database, new CoveContext(options, principalAccessor), principalAccessor, signal);
    }

    // The real accessor is async-local, so a principal set while the scope is created would not reach the test.
    private sealed class TestPrincipalAccessor : ICurrentPrincipalAccessor
    {
        public CovePrincipal? Current { get; private set; }
        public void Set(CovePrincipal? principal) => Current = principal;
    }

    private sealed class Scope(CovePostgresDatabase database, CoveContext context, TestPrincipalAccessor principalAccessor, LibraryWriteSignal writeSignal) : IAsyncDisposable
    {
        public CoveContext Context { get; } = context;
        public TestPrincipalAccessor PrincipalAccessor { get; } = principalAccessor;
        public LibraryWriteSignal WriteSignal { get; } = writeSignal;
        public HashSet<int> HostIds { get; set; } = [];

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await database.DisposeAsync();
        }
    }
}
