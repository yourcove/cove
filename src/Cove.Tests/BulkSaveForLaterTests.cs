using Cove.Api.Controllers;
using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Cove.Tests;

/// <summary>
/// The bulk edit endpoints save a whole selection for later, or remove it, for the current user in
/// one request. Items already in the requested state are left alone, and a caller who may not
/// bookmark the selection is refused before anything else in the request is written.
/// </summary>
[RequiresPostgres]
public class BulkSaveForLaterTests
{
    private const int UserId = 7;
    private const int OtherUserId = 8;

    // Every host type with a bulk edit endpoint.
    public static TheoryData<AffinityHostType> HostTypes => new()
    {
        AffinityHostType.Video, AffinityHostType.Image, AffinityHostType.Gallery, AffinityHostType.Audio, AffinityHostType.Text,
        AffinityHostType.Performer, AffinityHostType.Studio, AffinityHostType.Tag, AffinityHostType.Group,
    };

    [Theory]
    [MemberData(nameof(HostTypes))]
    public async Task AddingAMixedSelection_SavesEveryItemOnceAndKeepsExistingBookmarks(AffinityHostType hostType)
    {
        await using var scope = await CreateScopeAsync();
        var ids = await CreateHostsAsync(scope.Context, hostType, 3);
        var alreadySavedAt = DateTime.UtcNow.AddDays(-3);
        scope.Context.UserBookmarks.AddRange(
            new UserBookmark { UserId = UserId, HostType = hostType, HostId = ids[0], CreatedAt = alreadySavedAt },
            new UserBookmark { UserId = OtherUserId, HostType = hostType, HostId = ids[1], CreatedAt = alreadySavedAt });
        await scope.Context.SaveChangesAsync(Ct);

        Assert.IsType<OkObjectResult>(await BulkSaveForLaterAsync(scope, hostType, [ids[0], ids[1]], true));

        var saved = await BookmarksAsync(scope.Context, UserId, hostType);
        Assert.Equal([ids[0], ids[1]], saved.Keys.Order());
        // Saving an item that was already saved leaves its bookmark as it was.
        Assert.Equal(alreadySavedAt, saved[ids[0]], TimeSpan.FromMilliseconds(1));
        Assert.Equal([ids[1]], (await BookmarksAsync(scope.Context, OtherUserId, hostType)).Keys);
        Assert.Equal([ids[0], ids[1]], await BookmarkedAffinityIdsAsync(scope.Context, UserId, hostType));

        // Repeating the request changes nothing.
        var savedBefore = saved;
        Assert.IsType<OkObjectResult>(await BulkSaveForLaterAsync(scope, hostType, [ids[0], ids[1]], true));
        Assert.Equal(savedBefore, await BookmarksAsync(scope.Context, UserId, hostType));
        Assert.Equal([ids[0], ids[1]], await BookmarkedAffinityIdsAsync(scope.Context, UserId, hostType));
    }

    [Theory]
    [MemberData(nameof(HostTypes))]
    public async Task RemovingAMixedSelection_RemovesOnlyTheCurrentUsersBookmarks(AffinityHostType hostType)
    {
        await using var scope = await CreateScopeAsync();
        var ids = await CreateHostsAsync(scope.Context, hostType, 3);
        Assert.IsType<OkObjectResult>(await BulkSaveForLaterAsync(scope, hostType, [ids[0], ids[2]], true));
        scope.Context.UserBookmarks.Add(new UserBookmark { UserId = OtherUserId, HostType = hostType, HostId = ids[0], CreatedAt = DateTime.UtcNow });
        await scope.Context.SaveChangesAsync(Ct);

        // ids[1] was never saved; removing it with the others is a no-op for it.
        Assert.IsType<OkObjectResult>(await BulkSaveForLaterAsync(scope, hostType, ids, false));

        Assert.Empty(await BookmarksAsync(scope.Context, UserId, hostType));
        Assert.Empty(await BookmarkedAffinityIdsAsync(scope.Context, UserId, hostType));
        Assert.Equal([ids[0]], (await BookmarksAsync(scope.Context, OtherUserId, hostType)).Keys);

        // Repeating the request changes nothing.
        Assert.IsType<OkObjectResult>(await BulkSaveForLaterAsync(scope, hostType, ids, false));
        Assert.Empty(await BookmarksAsync(scope.Context, UserId, hostType));
        Assert.Equal([ids[0]], (await BookmarksAsync(scope.Context, OtherUserId, hostType)).Keys);
    }

    [Fact]
    public async Task Saving_FlagsAnExistingEngagementRowWithoutTouchingItsFavorite()
    {
        await using var scope = await CreateScopeAsync();
        var ids = await CreateHostsAsync(scope.Context, AffinityHostType.Video, 1);
        var favoritedAt = DateTime.UtcNow.AddDays(-1);
        scope.Context.UserEntityAffinities.Add(new UserEntityAffinity { UserId = UserId, HostType = AffinityHostType.Video, HostId = ids[0], IsFavorite = true, FavoritedAt = favoritedAt, ViewCount = 4 });
        await scope.Context.SaveChangesAsync(Ct);

        Assert.IsType<OkObjectResult>(await BulkSaveForLaterAsync(scope, AffinityHostType.Video, ids, true));

        var affinity = await scope.Context.UserEntityAffinities.AsNoTracking().IgnoreQueryFilters().SingleAsync(Ct);
        Assert.True(affinity.IsBookmarked);
        Assert.True(affinity.IsFavorite);
        Assert.Equal(4, affinity.ViewCount);
    }

    [Fact]
    public async Task RemovingItemsThatWereNeverSaved_CreatesNoEngagementRows()
    {
        await using var scope = await CreateScopeAsync();
        var ids = await CreateHostsAsync(scope.Context, AffinityHostType.Video, 2);

        Assert.IsType<OkObjectResult>(await BulkSaveForLaterAsync(scope, AffinityHostType.Video, ids, false));

        Assert.Empty(await scope.Context.UserBookmarks.IgnoreQueryFilters().ToListAsync(Ct));
        Assert.Empty(await scope.Context.UserEntityAffinities.IgnoreQueryFilters().ToListAsync(Ct));
    }

    [Fact]
    public async Task ItemsSavedTogether_GetDistinctSaveTimesSoTheGroupOrderIsStable()
    {
        await using var scope = await CreateScopeAsync();
        var ids = await CreateHostsAsync(scope.Context, AffinityHostType.Video, 4);

        Assert.IsType<OkObjectResult>(await BulkSaveForLaterAsync(scope, AffinityHostType.Video, ids, true));

        var saved = await BookmarksAsync(scope.Context, UserId, AffinityHostType.Video);
        Assert.Equal(ids.Count, saved.Values.Distinct().Count());
    }

    public static TheoryData<AffinityHostType, string> RefusedCallers => new()
    {
        // Has write access but not the read permission that Save for Later is gated on.
        { AffinityHostType.Video, "missing-permission" },
        { AffinityHostType.Audio, "missing-permission" },
        // An API token or auth-disabled install without an owning user has no bookmarks of its own.
        { AffinityHostType.Video, "no-user" },
        { AffinityHostType.Audio, "no-user" },
    };

    [Theory]
    [MemberData(nameof(RefusedCallers))]
    public async Task CallerWhoMayNotBookmark_IsRefusedAndNothingElseIsWritten(AffinityHostType hostType, string caller)
    {
        await using var scope = await CreateScopeAsync();
        var ids = await CreateHostsAsync(scope.Context, hostType, 2);
        var hostPermission = hostType == AffinityHostType.Video ? "videos" : "audios";
        scope.PrincipalAccessor.Set(caller == "no-user"
            ? Principal(null, Permissions.All)
            : Principal(UserId, $"{hostPermission}.write"));

        IActionResult result = hostType == AffinityHostType.Video
            ? await VideosController(scope).BulkUpdate(new BulkVideoUpdateDto { Ids = ids, Organized = true, SaveForLater = true }, Ct)
            : await AudiosController(scope).BulkUpdate(new BulkAudioUpdateDto { Ids = ids, Organized = true, SaveForLater = true }, Ct);

        Assert.IsType<ForbidResult>(result);
        scope.PrincipalAccessor.Set(Principal(UserId, Permissions.All));
        Assert.Empty(await scope.Context.UserBookmarks.IgnoreQueryFilters().ToListAsync(Ct));
        var organized = hostType == AffinityHostType.Video
            ? await scope.Context.Videos.AsNoTracking().IgnoreQueryFilters().Where(item => item.Organized).CountAsync(Ct)
            : await scope.Context.Audios.AsNoTracking().IgnoreQueryFilters().Where(item => item.Organized).CountAsync(Ct);
        Assert.Equal(0, organized);
    }

    [Fact]
    public async Task OtherFieldsWithoutSaveForLater_StillNeedNoBookmarkPermission()
    {
        await using var scope = await CreateScopeAsync();
        var ids = await CreateHostsAsync(scope.Context, AffinityHostType.Audio, 1);
        scope.PrincipalAccessor.Set(Principal(null, Permissions.All));

        Assert.IsType<OkObjectResult>(await AudiosController(scope).BulkUpdate(new BulkAudioUpdateDto { Ids = ids, Organized = true }, Ct));
        Assert.True(await scope.Context.Audios.AsNoTracking().Where(item => item.Id == ids[0]).Select(item => item.Organized).SingleAsync(Ct));
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<IActionResult> BulkSaveForLaterAsync(Scope scope, AffinityHostType hostType, List<int> ids, bool saved)
    {
        scope.PrincipalAccessor.Set(Principal(UserId, Permissions.All));
        return hostType switch
        {
            AffinityHostType.Video => VideosController(scope).BulkUpdate(new BulkVideoUpdateDto { Ids = ids, SaveForLater = saved }, Ct),
            AffinityHostType.Audio => AudiosController(scope).BulkUpdate(new BulkAudioUpdateDto { Ids = ids, SaveForLater = saved }, Ct),
            AffinityHostType.Performer => PerformersController(scope).BulkUpdate(new BulkPerformerUpdateDto { Ids = ids, SaveForLater = saved }, Ct),
            AffinityHostType.Image => new ImagesController(null!, scope.Context, new NoOpUserEngagementService(), null!, null!, null!, principalAccessor: scope.PrincipalAccessor)
                .BulkUpdate(new BulkImageUpdateDto { Ids = ids, SaveForLater = saved }, Ct),
            AffinityHostType.Gallery => new GalleriesController(null!, scope.Context, new NoOpUserEngagementService(), null!, principalAccessor: scope.PrincipalAccessor)
                .BulkUpdate(new BulkGalleryUpdateDto { Ids = ids, SaveForLater = saved }, Ct),
            AffinityHostType.Text => new TextsController(scope.Context, null!, null!, null!, null!, null!, principalAccessor: scope.PrincipalAccessor)
                .BulkUpdate(new BulkTextDocumentUpdateDto { Ids = ids, SaveForLater = saved }, Ct),
            AffinityHostType.Studio => new StudiosController(null!, null!, scope.Context, new NoOpUserEngagementService(), principalAccessor: scope.PrincipalAccessor)
                .BulkUpdate(new BulkStudioUpdateDto { Ids = ids, SaveForLater = saved }, Ct),
            AffinityHostType.Tag => new TagsController(null!, scope.Context, null!, new NoOpUserEngagementService(), principalAccessor: scope.PrincipalAccessor)
                .BulkUpdate(new BulkTagUpdateDto { Ids = ids, SaveForLater = saved }, Ct),
            AffinityHostType.Group => new GroupsController(null!, scope.Context, new NoOpUserEngagementService(), principalAccessor: scope.PrincipalAccessor)
                .BulkUpdate(new BulkGroupUpdateDto { Ids = ids, SaveForLater = saved }, Ct),
            _ => throw new ArgumentOutOfRangeException(nameof(hostType)),
        };
    }

    private static VideosController VideosController(Scope scope) => new(
        null!, scope.Context, null!, null!, null!, null!, null!, null!, new NoOpUserEngagementService(), null!, null!,
        principalAccessor: scope.PrincipalAccessor);

    private static AudiosController AudiosController(Scope scope) => new(
        scope.Context, null!, null!, null!, null!, principalAccessor: scope.PrincipalAccessor);

    private static PerformersController PerformersController(Scope scope) => new(
        null!, null!, null!, scope.Context, new NoOpUserEngagementService(), null!, principalAccessor: scope.PrincipalAccessor);

    private static Task<List<int>> CreateHostsAsync(CoveContext context, AffinityHostType hostType, int count) => hostType switch
    {
        AffinityHostType.Video => AddAsync(context, count, index => new Video { Title = $"video {index}" }),
        AffinityHostType.Image => AddAsync(context, count, index => new Image { Title = $"image {index}" }),
        AffinityHostType.Gallery => AddAsync(context, count, index => new Gallery { Title = $"gallery {index}" }),
        AffinityHostType.Audio => AddAsync(context, count, index => new Audio { Title = $"audio {index}" }),
        AffinityHostType.Text => AddAsync(context, count, index => new TextDocument { Title = $"text {index}" }),
        AffinityHostType.Performer => AddAsync(context, count, index => new Performer { Name = $"performer {index}" }),
        AffinityHostType.Studio => AddAsync(context, count, index => new Studio { Name = $"studio {index}" }),
        AffinityHostType.Tag => AddAsync(context, count, index => new Tag { Name = $"tag {index}" }),
        AffinityHostType.Group => AddAsync(context, count, index => new Group { Name = $"group {index}" }),
        _ => throw new ArgumentOutOfRangeException(nameof(hostType)),
    };

    private static async Task<List<int>> AddAsync<T>(CoveContext context, int count, Func<int, T> create) where T : BaseEntity
    {
        var items = Enumerable.Range(1, count).Select(create).ToList();
        context.AddRange(items);
        await context.SaveChangesAsync(Ct);
        return items.Select(item => item.Id).ToList();
    }

    private static Task<Dictionary<int, DateTime>> BookmarksAsync(CoveContext context, int userId, AffinityHostType hostType)
        => context.UserBookmarks.AsNoTracking().IgnoreQueryFilters()
            .Where(bookmark => bookmark.UserId == userId && bookmark.HostType == hostType)
            .ToDictionaryAsync(bookmark => bookmark.HostId, bookmark => bookmark.CreatedAt, Ct);

    private static async Task<List<int>> BookmarkedAffinityIdsAsync(CoveContext context, int userId, AffinityHostType hostType)
        => await context.UserEntityAffinities.AsNoTracking().IgnoreQueryFilters()
            .Where(affinity => affinity.UserId == userId && affinity.HostType == hostType && affinity.IsBookmarked)
            .Select(affinity => affinity.HostId)
            .OrderBy(id => id)
            .ToListAsync(Ct);

    private static CovePrincipal Principal(int? userId, string permission) => new()
    {
        UserId = userId,
        Username = userId is null ? "token" : $"user-{userId}",
        Kind = userId is null ? PrincipalKind.ApiToken : PrincipalKind.User,
        Roles = new HashSet<string>(),
        Permissions = new HashSet<string> { permission },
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

        var principalAccessor = new CurrentPrincipalAccessor();
        principalAccessor.Set(Principal(UserId, Permissions.All));
        return new Scope(database, new ScopedContext(database.CreateOptions(), principalAccessor), principalAccessor);
    }

    private sealed class ScopedContext(DbContextOptions<CoveContext> options, ICurrentPrincipalAccessor principalAccessor) : CoveContext(options, principalAccessor);

    private sealed class Scope(CovePostgresDatabase database, CoveContext context, CurrentPrincipalAccessor principalAccessor) : IAsyncDisposable
    {
        public CoveContext Context { get; } = context;
        public CurrentPrincipalAccessor PrincipalAccessor { get; } = principalAccessor;

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            PrincipalAccessor.Set(null);
            await database.DisposeAsync();
        }
    }
}
