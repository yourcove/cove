using Cove.Api.Controllers;
using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Cove.Core.Events;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Data.Services;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Cove.Tests;

/// <summary>
/// A dynamic group's page resolves its contents from its query and ignores fixed group items, so the video edit
/// endpoints refuse to store one there instead of reporting a success that never shows (issue #1069).
/// </summary>
[RequiresPostgres]
public class DynamicGroupItemWriteTests
{
    [Theory]
    [InlineData(BulkUpdateMode.Add)]
    [InlineData(BulkUpdateMode.Set)]
    public async Task BulkUpdate_RejectsDynamicGroupAndStoresNothing(BulkUpdateMode mode)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await SeedSignedInUserAsync(database);
        var (db, principal) = CreateContext(database);
        await using (db)
        {
            var video = new Video { Title = "Bulk target" };
            var saveForLater = new Group { Name = "Save for Later", Kind = GroupKind.Dynamic, QuerySourceKey = DynamicGroupResolver.SaveForLaterSourceKey };
            var series = new Group { Name = "Series", Kind = GroupKind.Static };
            db.AddRange(video, saveForLater, series);
            await db.SaveChangesAsync(ct);
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = CreateController(db, principal, cache);

            var result = await controller.BulkUpdate(new BulkVideoUpdateDto
            {
                Ids = [video.Id],
                Organized = true,
                GroupIds = [new VideoGroupInputDto(series.Id), new VideoGroupInputDto(saveForLater.Id)],
                GroupMode = mode,
            }, ct);

            var problem = Assert.IsType<ValidationProblemDetails>(Assert.IsAssignableFrom<ObjectResult>(result).Value);
            var message = Assert.Single(problem.Errors[nameof(BulkVideoUpdateDto.GroupIds)]);
            Assert.Contains("\"Save for Later\" is a dynamic group", message);

            db.ChangeTracker.Clear();
            Assert.False(await db.GroupItems.AnyAsync(ct));
            Assert.False(await db.Videos.Where(item => item.Id == video.Id).Select(item => item.Organized).SingleAsync(ct));
        }
    }

    [Theory]
    [InlineData(BulkUpdateMode.Add)]
    [InlineData(BulkUpdateMode.Set)]
    public async Task BulkUpdate_StillAddsVideosToOrdinaryGroup(BulkUpdateMode mode)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await SeedSignedInUserAsync(database);
        var (db, principal) = CreateContext(database);
        await using (db)
        {
            var first = new Video { Title = "First" };
            var second = new Video { Title = "Second" };
            var series = new Group { Name = "Series", Kind = GroupKind.Static };
            db.AddRange(first, second, series);
            await db.SaveChangesAsync(ct);
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = CreateController(db, principal, cache);

            var result = await controller.BulkUpdate(new BulkVideoUpdateDto
            {
                Ids = [first.Id, second.Id],
                GroupIds = [new VideoGroupInputDto(series.Id)],
                GroupMode = mode,
            }, ct);

            Assert.IsType<OkObjectResult>(result);
            db.ChangeTracker.Clear();
            var stored = await db.GroupItems.Where(item => item.GroupId == series.Id).Select(item => item.VideoId).ToListAsync(ct);
            Assert.Equal(new int?[] { first.Id, second.Id }.Order(), stored.Order());
        }
    }

    [Fact]
    public async Task BulkUpdate_RemoveStillClearsAStrayItemFromADynamicGroup()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await SeedSignedInUserAsync(database);
        var (db, principal) = CreateContext(database);
        await using (db)
        {
            var video = new Video { Title = "Stray" };
            var saveForLater = new Group { Name = "Save for Later", Kind = GroupKind.Dynamic, QuerySourceKey = DynamicGroupResolver.SaveForLaterSourceKey };
            db.AddRange(video, saveForLater);
            await db.SaveChangesAsync(ct);
            // Stored before this fix, when bulk Edit still accepted dynamic groups.
            db.GroupItems.Add(new GroupItem { GroupId = saveForLater.Id, VideoId = video.Id, HostId = video.Id, Kind = GroupItemKind.Video });
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = CreateController(db, principal, cache);

            var result = await controller.BulkUpdate(new BulkVideoUpdateDto
            {
                Ids = [video.Id],
                GroupIds = [new VideoGroupInputDto(saveForLater.Id)],
                GroupMode = BulkUpdateMode.Remove,
            }, ct);

            Assert.IsType<OkObjectResult>(result);
            db.ChangeTracker.Clear();
            Assert.False(await db.GroupItems.AnyAsync(ct));
        }
    }

    [Fact]
    public async Task BulkUpdate_RejectsDynamicGroupHeldByOnlySomeOfTheVideos()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await SeedSignedInUserAsync(database);
        var (db, principal) = CreateContext(database);
        await using (db)
        {
            var holder = new Video { Title = "Holds a stray item" };
            var other = new Video { Title = "Holds nothing" };
            var watchHistory = new Group { Name = "Watch History", Kind = GroupKind.Dynamic, QuerySourceKey = DynamicGroupResolver.WatchHistorySourceKey };
            db.AddRange(holder, other, watchHistory);
            await db.SaveChangesAsync(ct);
            db.GroupItems.Add(new GroupItem { GroupId = watchHistory.Id, VideoId = holder.Id, HostId = holder.Id, Kind = GroupItemKind.Video });
            await db.SaveChangesAsync(ct);
            db.ChangeTracker.Clear();
            using var cache = new MemoryCache(new MemoryCacheOptions());
            var controller = CreateController(db, principal, cache);

            var result = await controller.BulkUpdate(new BulkVideoUpdateDto
            {
                Ids = [holder.Id, other.Id],
                GroupIds = [new VideoGroupInputDto(watchHistory.Id)],
                GroupMode = BulkUpdateMode.Add,
            }, ct);

            Assert.IsType<ValidationProblemDetails>(Assert.IsAssignableFrom<ObjectResult>(result).Value);
            db.ChangeTracker.Clear();
            Assert.Equal([holder.Id], await db.GroupItems.Select(item => item.VideoId!.Value).ToListAsync(ct));
        }
    }

    private static VideosController CreateController(CoveContext db, CurrentPrincipalAccessor principal, IMemoryCache cache)
    {
        var eventBus = new EventBus();
        var engagement = new UserEngagementService(db, principal, eventBus);
        return new VideosController(
            new VideoRepository(db),
            db,
            null!,
            null!,
            null!,
            cache,
            null!,
            null!,
            engagement,
            new CustomFieldService(db),
            eventBus,
            null,
            principal);
    }

    private const int SignedInUserId = 7;

    private static async Task SeedSignedInUserAsync(CovePostgresDatabase database)
    {
        await using (var seed = database.CreateContext())
        {
            seed.Users.Add(new User { Id = SignedInUserId, Username = "group-write-test", PasswordHash = "unused" });
            await seed.SaveChangesAsync(TestContext.Current.CancellationToken);
        }
        await database.SyncIdentitySequencesAsync(TestContext.Current.CancellationToken);
    }

    // Synchronous on purpose: the accessor keeps the principal in an AsyncLocal, which an awaited async method
    // would not flow back to the test.
    private static (CoveContext Context, CurrentPrincipalAccessor Principal) CreateContext(CovePostgresDatabase database)
    {
        var principal = new CurrentPrincipalAccessor();
        principal.Set(new CovePrincipal
        {
            UserId = SignedInUserId,
            Username = "group-write-test",
            Kind = PrincipalKind.User,
            Roles = new HashSet<string>(),
            Permissions = new HashSet<string> { Permissions.VideosRead, Permissions.VideosWrite, Permissions.GroupsRead },
        });
        return (new CoveContext(database.CreateOptions(), principal), principal);
    }
}
