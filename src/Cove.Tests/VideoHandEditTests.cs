using Cove.Api.Controllers;
using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Events;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Data.Services;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace Cove.Tests;

// A field a person edits is reported as hand-edited while it holds their value, so a source does not
// replace it unasked.
[RequiresPostgres]
public sealed class VideoHandEditTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RankedVideoPage_PreservesOrderAndFileVisibility(bool canReadFiles)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        var first = new Video { Title = "First in storage" };
        var second = new Video();
        db.AddRange(first, second);
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        second.PrimaryFileId = 7;
        second.Files.Add(new VideoFile { Id = 7, Path = "/library/clip.mp4", Basename = "clip.mp4", Size = 1234 });
        var presenter = new VideosController.VideoListPresenter(
            db, new CustomFieldService(db), new DefaultHttpContext(), canReadFiles, null, null);
        var page = await presenter.MapAsync([second, first], Ct);
        Assert.Equal(new[] { second.Id, first.Id }, page.Select(dto => dto.Id));
        Assert.Equal(7, page[0].PrimaryFileId);
        var file = Assert.Single(page[0].Files);
        Assert.Equal("clip.mp4", file.Basename);
        Assert.Equal(1234, file.Size);
        Assert.Equal(canReadFiles ? "/library/clip.mp4" : "", file.Path);
    }

    [Fact]
    public async Task SavingTheEditForm_MarksOnlyTheFieldsItChanged_OnTheDetailAndTheList()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var (first, second) = (new Studio { Name = "First Studio" }, new Studio { Name = "Second Studio" });
        var video = new Video { Title = "Scraped title", Details = "Scraped details", Studio = first };
        db.AddRange(video, second);
        await db.SaveChangesAsync(Ct);
        var controller = CreateController(db, cache);

        // The form sends the title it was given too; only what differs is an edit.
        var updated = Value(await controller.Update(video.Id, Update() with
        {
            Title = "Scraped title",
            Details = "My own note",
            ProductionDate = "2020-05",
            StudioId = second.Id,
        }, Ct));

        string[] expected = ["details", "productionDate", "studio"];
        Assert.Equal(expected, updated.HandEditedFields!.Order());
        Assert.DoesNotContain(updated.FieldProvenance!, entry => entry.FieldKey == "title");

        db.ChangeTracker.Clear();
        var found = (OkObjectResult)await CreateController(db, cache).FindPost(new VideoFilteredQueryRequest(), Ct);
        var list = (PaginatedResponse<VideoDto>)found.Value!;
        Assert.Equal(expected, Assert.Single(list.Items).HandEditedFields!.Order());
    }

    [Fact]
    public async Task AValueASourceHasSinceReplaced_OrThatWasCleared_IsNoLongerHandEdited()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var video = new Video { Title = "Title" };
        db.Add(video);
        await db.SaveChangesAsync(Ct);
        var controller = CreateController(db, cache);
        await controller.Update(video.Id, Update() with { Details = "My own note", Code = "MINE-1" }, Ct);

        video.Details = "Details the person took from the source";
        await db.SaveChangesAsync(Ct);
        var updated = Value(await controller.Update(video.Id, Update() with { Code = "" }, Ct));

        Assert.Empty(updated.HandEditedFields!);
    }

    [Fact]
    public async Task CreatingAndBulkEditing_MarkTheTypedFields()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var controller = CreateController(db, cache);
        var result = (CreatedAtActionResult)(await controller.Create(
            new VideoCreateDto("Typed title", null, null, null, null, null, false, null, null, null, null, null, null, null), Ct)).Result!;
        var created = (VideoDto)result.Value!;
        Assert.Equal(["title"], created.HandEditedFields!);

        await controller.BulkUpdate(new BulkVideoUpdateDto { Ids = [created.Id], Director = "Typed director", Date = "2021" }, Ct);

        db.ChangeTracker.Clear();
        var video = await db.Videos.SingleAsync(Ct);
        var edited = await VideoHandEdits.LoadAsync(db, [video], Ct);
        Assert.Equal(["date", "director", "title"], edited[video.Id].Order());
    }

    [Fact]
    public async Task ASubVideo_DoesNotCountWhatItCopiedFromItsParentAsTyped()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var file = new VideoFile { Basename = "a.mp4", Path = "/library/a.mp4", ParentFolder = new Folder { Path = "/library" }, Duration = 100 };
        var parent = new Video { Title = "Scraped title", Code = "SCRAPED-1", Details = "Scraped details", Director = "Scraped director", Date = new DateOnly(2020, 1, 2), Files = [file] };
        db.Add(parent);
        await db.SaveChangesAsync(Ct);
        parent.PrimaryFileId = file.Id;
        await db.SaveChangesAsync(Ct);
        db.ChangeTracker.Clear();
        var controller = CreateController(db, cache);

        // The parent's own values, as the UI sends them, except for the generated title and the typed director.
        async Task<VideoDto> CreateFromAsync(int parentId, string? date) => (VideoDto)((ObjectResult)(await controller.Create(
            new VideoCreateDto("Segment name", "SCRAPED-1", "Scraped details", "Typed director", date, null, false, null, null, null, null, null, null, null,
                ParentVideoId: parentId, ClipStartSec: 10, ClipEndSec: 20) { GeneratedFields = ["title"] }, Ct)).Result!).Value!;
        var child = await CreateFromAsync(parent.Id, "2020-01-02");
        Assert.Equal(["director"], child.HandEditedFields!);

        await controller.Update(child.Id, Update() with { Date = "2021" }, Ct);
        Assert.Empty((await CreateFromAsync(child.Id, "2021")).HandEditedFields!);
        Assert.Empty((await CreateFromAsync(child.Id, null)).HandEditedFields!);
    }

    [Fact]
    public async Task AGeneratedValue_IsSavedButNotHandEdited()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var video = new Video { Title = "Old" };
        db.Add(video);
        await db.SaveChangesAsync(Ct);

        var updated = Value(await CreateController(db, cache).Update(
            video.Id, Update() with { Title = "Parsed", Date = "2021", GeneratedFields = ["title"] }, Ct));

        Assert.Equal("Parsed", updated.Title);
        Assert.Equal(["date"], updated.HandEditedFields!);
    }

    [Fact]
    public async Task RenamingTheStudio_KeepsTheEdit()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var studio = new Studio { Name = "Old name" };
        var video = new Video { Title = "Title" };
        db.AddRange(studio, video);
        await db.SaveChangesAsync(Ct);
        await CreateController(db, cache).Update(video.Id, Update() with { StudioId = studio.Id }, Ct);

        studio.Name = "New name";
        await db.SaveChangesAsync(Ct);

        Assert.Equal(["studio"], (await VideoHandEdits.LoadAsync(db, [video], Ct))[video.Id]);
    }

    private static async Task<string> EditedAsync(CovePostgresDatabase database, int id)
    {
        await using var db = database.CreateContext();
        var edited = await VideoHandEdits.LoadAsync(db, [await db.Videos.SingleAsync(v => v.Id == id, Ct)], Ct);
        return string.Join(",", edited.GetValueOrDefault(id) ?? []);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AFailedSave_KeepsTheEarlierEdit(bool bulk)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var video = new Video { Title = "T" };
        db.Add(video);
        await db.SaveChangesAsync(Ct);
        await CreateController(db, cache).Update(video.Id, Update() with { Director = "Mine" }, Ct);
        Assert.Equal("director", await EditedAsync(database, video.Id));
        await using var other = database.CreateContext();
        await Assert.ThrowsAnyAsync<Exception>(async () =>
        {
            if (bulk) await CreateController(other, cache).BulkUpdate(new BulkVideoUpdateDto { Ids = [video.Id], Director = "New", TagIds = [987654] }, Ct);
            else await CreateController(other, cache).Update(video.Id, Update() with { Director = "New", StudioId = 987654 }, Ct);
        });
        await using var check = database.CreateContext();
        Assert.Equal("Mine", (await check.Videos.SingleAsync(Ct)).Director);
        Assert.Equal("director", await EditedAsync(database, video.Id));
    }

    [Fact]
    public async Task OverlappingEdits_EndHandEdited()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var seed = database.CreateContext();
        var videos = Enumerable.Range(0, 60).Select(i => new Video { Title = $"T{i}" }).ToList();
        seed.AddRange(videos);
        await seed.SaveChangesAsync(Ct);
        async Task Put(int id, string details)
        {
            await using var db = database.CreateContext();
            using var cache = new MemoryCache(new MemoryCacheOptions());
            await CreateController(db, cache).Update(id, Update() with { Details = details }, Ct);
        }
        var lost = 0;
        foreach (var video in videos)
        {
            await Task.WhenAll(Task.Run(() => Put(video.Id, "a")), Task.Run(() => Put(video.Id, "b")));
            if (await EditedAsync(database, video.Id) != "details") lost++;
        }
        Assert.True(lost == 0, $"{lost} of 60 not hand-edited");
    }

    [Fact]
    public async Task MergingTheStudio_KeepsTheEdit()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var (target, source) = (new Studio { Name = "Target" }, new Studio { Name = "Source" });
        var video = new Video { Title = "T" };
        db.AddRange(target, source, video);
        await db.SaveChangesAsync(Ct);
        await CreateController(db, cache).Update(video.Id, Update() with { StudioId = source.Id }, Ct);
        await using var mergeDb = database.CreateContext();
        await new StudioMergeService(mergeDb).MergeAsync(target.Id, [source.Id], Ct);
        await using var check = database.CreateContext();
        Assert.Equal(target.Id, (await check.Videos.SingleAsync(Ct)).StudioId);
        Assert.Equal("studio", await EditedAsync(database, video.Id));
    }

    [Theory]
    [InlineData("studio")]
    [InlineData("studioId")]
    public async Task AGeneratedStudio_IsNotHandEdited(string name)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var studio = new Studio { Name = "S" };
        var video = new Video { Title = "T" };
        db.AddRange(studio, video);
        await db.SaveChangesAsync(Ct);
        await CreateController(db, cache).Update(video.Id, Update() with { StudioId = studio.Id, GeneratedFields = [name] }, Ct);
        Assert.Equal("", await EditedAsync(database, video.Id));
    }

    [Fact]
    public async Task SplittingAFile_CountsOnlyWhatWasTyped()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var db = database.CreateContext();
        using var cache = new MemoryCache(new MemoryCacheOptions());
        var folder = new Folder { Path = "/library" };
        var video = new Video { Title = "Scraped", Details = "Scraped details", Code = "C-1", Files = [
            new VideoFile { Basename = "a.mp4", Path = "/library/a.mp4", ParentFolder = folder, Duration = 100 },
            new VideoFile { Basename = "b.mp4", Path = "/library/b.mp4", ParentFolder = folder, Duration = 50 }] };
        db.Add(video);
        await db.SaveChangesAsync(Ct);
        video.PrimaryFileId = video.Files.First().Id;
        await db.SaveChangesAsync(Ct);
        var fileId = video.Files.Last().Id;
        db.ChangeTracker.Clear();
        var metadata = System.Text.Json.JsonSerializer.Deserialize<VideoSplitMetadataDto>("{\"title\":\"Scraped\",\"details\":\"My details\"}", new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web))!;
        var result = await CreateController(db, cache).SplitFile(video.Id, new VideoSplitFileDto(fileId, Metadata: metadata), Ct);
        Assert.IsType<OkObjectResult>(result);
        var split = await db.Videos.AsNoTracking().OrderByDescending(v => v.Id).FirstAsync(Ct);
        Assert.Equal("details", await EditedAsync(database, split.Id));
    }

    // Another edit replaces the record between the read and the save, and the record read already held the new value.
    [Fact]
    public async Task AnEditSavedOverAnother_LeavesItsOwnRecord()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var a = database.CreateContext();
        var video = new Video { Title = "T" };
        a.Add(video);
        await a.SaveChangesAsync(Ct);
        async Task EditAsync(CoveContext db, Video v, string details)
        {
            var before = VideoHandEdits.Capture(v);
            v.Details = details;
            await VideoHandEdits.RecordAsync(db, [(before, v)], null, Ct);
        }
        await EditAsync(a, video, "b");
        await a.SaveChangesAsync(Ct);
        video.Details = "from a source";
        await a.SaveChangesAsync(Ct);

        await using var second = database.CreateContext();
        var secondVideo = await second.Videos.SingleAsync(Ct);
        await EditAsync(second, secondVideo, "b");
        await using (var first = database.CreateContext())
        {
            await EditAsync(first, await first.Videos.SingleAsync(Ct), "a");
            await first.SaveChangesAsync(Ct);
        }
        await second.SaveChangesAsync(Ct);

        await using var check = database.CreateContext();
        var final = await check.Videos.SingleAsync(Ct);
        Assert.Equal("b", final.Details);
        Assert.Equal(["details"], (await VideoHandEdits.LoadAsync(check, [final], Ct)).GetValueOrDefault(final.Id) ?? []);
    }

    private static VideoUpdateDto Update()
        => new(null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null);

    private static T Value<T>(ActionResult<T> result) => (T)((ObjectResult)result.Result!).Value!;

    private static VideosController CreateController(CoveContext db, IMemoryCache cache)
    {
        var eventBus = new EventBus();
        var principal = new CurrentPrincipalAccessor();
        return new VideosController(
            new VideoRepository(db), db, null!, null!, null!, cache, null!, null!,
            new UserEngagementService(db, principal, eventBus), new CustomFieldService(db), eventBus,
            new TagProvenanceService(db), principal, new FieldProvenanceService(db))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };
    }
}
