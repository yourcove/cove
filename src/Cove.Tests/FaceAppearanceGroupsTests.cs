using Cove.Api.Controllers;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Cove.Core.Enums;
using Cove.Data;
using Cove.Data.Services;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;
using PermissionKeys = Cove.Core.Auth.Permissions;

namespace Cove.Tests;

[RequiresPostgres]
public sealed class FaceAppearanceGroupsTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task ImagesAreGatheredByGallery_AndAnImageInSeveralIsListedOnceUnderTheLargest()
    {
        await using var scope = await Scope.CreateAsync();
        var face = scope.AddFace();
        var small = scope.AddGallery("Small set", new DateOnly(2030, 1, 1));
        var large = scope.AddGallery("Large set", new DateOnly(2020, 1, 1));
        var shared = scope.AddImage("Shared", small, large);
        var second = scope.AddImage("Second", large);
        var loose = scope.AddImage("Loose");
        var video = scope.AddVideo("Video", new DateOnly(2025, 6, 1));
        await scope.SaveAsync();
        foreach (var image in new[] { shared, second, loose })
            scope.AddAppearance(face, FaceAppearanceHostType.Image, image.Id, "key-1", samples: 2);
        scope.AddAppearance(face, FaceAppearanceHostType.Video, video.Id, "a", samples: 3);
        scope.AddAppearance(face, FaceAppearanceHostType.Video, video.Id, "b", samples: 4);
        await scope.SaveAsync();

        var page = await scope.GroupsAsync(face.Id);

        // Newest first, and what has no date last. The small gallery's only image is shown under the large one.
        Assert.Equal([("video", video.Id), ("gallery", large.Id), ("image", loose.Id)], page.Items.Select(item => (item.Kind, item.Id)));
        Assert.Equal(3, page.TotalCount);
        Assert.Equal(7, page.Items[0].FrameSampleCount);
        Assert.Equal("2025-06-01", page.Items[0].Date);
        var gallery = page.Items[1];
        Assert.Equal(2, gallery.HostCount);
        Assert.Equal(4, gallery.FrameSampleCount);
        Assert.Equal([(shared.Id, 1), (second.Id, 0)], gallery.Items.Select(item => (item.Appearance.HostId, item.OtherGalleryCount)));
        Assert.Equal(["Shared", "Second"], gallery.Items.Select(item => item.Appearance.Title));
    }

    [Fact]
    public async Task OfTwoGalleriesWithTheSameImages_TheDatedOneIsShown()
    {
        await using var scope = await Scope.CreateAsync();
        var face = scope.AddFace();
        var undated = scope.AddGallery("Copy", null);
        await scope.SaveAsync();
        var dated = scope.AddGallery("Original", new DateOnly(2024, 5, 4));
        var image = scope.AddImage("Image", undated, dated);
        await scope.SaveAsync();
        scope.AddAppearance(face, FaceAppearanceHostType.Image, image.Id, "k");
        await scope.SaveAsync();

        Assert.Equal(dated.Id, Assert.Single((await scope.GroupsAsync(face.Id)).Items).Id);
    }

    [Theory]
    [InlineData("desc", new[] { "New", "Old", "Undated" })]
    [InlineData("asc", new[] { "Old", "New", "Undated" })]
    public async Task DateSort_KeepsUndatedLast_AcrossPages(string direction, string[] expected)
    {
        await using var scope = await Scope.CreateAsync();
        var face = scope.AddFace();
        var videos = new[] { scope.AddVideo("Undated", null), scope.AddVideo("Old", new DateOnly(2001, 1, 1)), scope.AddVideo("New", new DateOnly(2031, 1, 1)) };
        await scope.SaveAsync();
        foreach (var video in videos)
            scope.AddAppearance(face, FaceAppearanceHostType.Video, video.Id, "a");
        await scope.SaveAsync();

        var titles = new List<string>();
        for (var number = 1; number <= 3; number++)
        {
            var page = await scope.GroupsAsync(face.Id, sort: "date", direction: direction, page: number, perPage: 1);
            Assert.Equal(3, page.TotalCount);
            titles.Add(Assert.Single(page.Items).Title);
        }

        Assert.Equal(expected, titles);
        Assert.Empty((await scope.GroupsAsync(face.Id, page: int.MaxValue, perPage: 1000)).Items);
    }

    [Fact]
    public async Task ALargeGallery_CarriesItsFirstImages_AndHandsOutTheRestOnRequest()
    {
        await using var scope = await Scope.CreateAsync();
        var face = scope.AddFace();
        var gallery = scope.AddGallery("Set", null);
        var images = Enumerable.Range(1, 30).Select(number => scope.AddImage(number == 30 ? "Needle" : $"Image {number}", gallery)).ToList();
        await scope.SaveAsync();
        foreach (var image in images)
            scope.AddAppearance(face, FaceAppearanceHostType.Image, image.Id, "key-1");
        await scope.SaveAsync();

        var group = Assert.Single((await scope.GroupsAsync(face.Id)).Items);
        Assert.Equal(30, group.HostCount);
        Assert.Equal(12, group.Items.Count);
        Assert.Equal(images.Select(image => image.Id), (await scope.ImagesAsync(face.Id, gallery.Id)).Select(item => item.Appearance.HostId));

        // A search for one image narrows the gallery to it, in the list and in the full set alike.
        var found = Assert.Single((await scope.GroupsAsync(face.Id, q: "needle")).Items);
        Assert.Equal(1, found.HostCount);
        Assert.Equal(images[^1].Id, Assert.Single(await scope.ImagesAsync(face.Id, gallery.Id, "needle")).Appearance.HostId);
        // One for the gallery itself keeps them all.
        Assert.Equal(30, Assert.Single((await scope.GroupsAsync(face.Id, q: "set")).Items).HostCount);
        Assert.Equal(30, Assert.Single((await scope.GroupsAsync(face.Id, q: "image")).Items).HostCount);
        Assert.Empty((await scope.GroupsAsync(face.Id, q: "nothing like it")).Items);
    }

    [Fact]
    public async Task Crops_NameEachAppearanceInAnImage_AndIncludeThoseOfMergedFaces()
    {
        await using var scope = await Scope.CreateAsync();
        var face = scope.AddFace();
        var gallery = scope.AddGallery("Set", null);
        var twice = scope.AddImage("Twice", gallery);
        var unnamed = scope.AddImage("Unnamed", gallery);
        await scope.SaveAsync();
        var merged = scope.AddFace(mergedInto: face.Id);
        var other = scope.AddFace();
        await scope.SaveAsync();
        scope.AddAppearance(face, FaceAppearanceHostType.Image, twice.Id, "one");
        scope.AddAppearance(face, FaceAppearanceHostType.Image, twice.Id, "two");
        scope.AddAppearance(face, FaceAppearanceHostType.Image, unnamed.Id, null);
        scope.AddDetection(face, twice.Id, "one", 0.5f);
        var best = scope.AddDetection(face, twice.Id, "one:span-2", 0.9f);
        var fromMerged = scope.AddDetection(merged, twice.Id, "two", 0.4f);
        scope.AddDetection(other, twice.Id, "two", 0.99f);
        var whole = scope.AddDetection(face, unnamed.Id, null, 0.6f);
        await scope.SaveAsync();

        var items = Assert.Single((await scope.GroupsAsync(face.Id)).Items).Items;

        Assert.Equal([new("one", best.Id), new("two", fromMerged.Id)], items[0].Crops);
        Assert.Equal([new FaceAppearanceCropDto(null, whole.Id)], items[1].Crops);
    }

    [Fact]
    public async Task AFaceWithOnlyDetections_IsGroupedToo()
    {
        await using var scope = await Scope.CreateAsync();
        var face = scope.AddFace();
        var gallery = scope.AddGallery("Set", null);
        var image = scope.AddImage("Image", gallery);
        await scope.SaveAsync();
        var detection = scope.AddDetection(face, image.Id, "found", 0.9f);
        await scope.SaveAsync();

        var group = Assert.Single((await scope.GroupsAsync(face.Id)).Items);

        Assert.Equal(("gallery", gallery.Id), (group.Kind, group.Id));
        Assert.Equal([new FaceAppearanceCropDto("found", detection.Id)], Assert.Single(group.Items).Crops);
    }

    [Fact]
    public async Task Performers_AreThoseOfTheVideoGalleryOrImage()
    {
        await using var scope = await Scope.CreateAsync();
        var face = scope.AddFace();
        var gallery = scope.AddGallery("Set", null);
        var inGallery = scope.AddImage("In gallery", gallery);
        var loose = scope.AddImage("Loose");
        var video = scope.AddVideo("Video", null);
        Performer Named(string name) { var performer = new Performer { Name = name }; scope.Context.Add(performer); return performer; }
        // Only a performer who has a picture gets a link to one.
        var (ann, bea, cat, dee) = (Named("Ann"), Named("Bea"), Named("Cat"), Named("Dee"));
        ann.ImageBlobId = "portrait";
        await scope.SaveAsync();
        scope.Context.AddRange(
            new VideoPerformer { VideoId = video.Id, PerformerId = bea.Id },
            new VideoPerformer { VideoId = video.Id, PerformerId = ann.Id },
            new GalleryPerformer { GalleryId = gallery.Id, PerformerId = cat.Id },
            new ImagePerformer { ImageId = loose.Id, PerformerId = dee.Id },
            new ImagePerformer { ImageId = inGallery.Id, PerformerId = dee.Id });
        scope.AddAppearance(face, FaceAppearanceHostType.Image, inGallery.Id, "k");
        scope.AddAppearance(face, FaceAppearanceHostType.Image, loose.Id, "k");
        scope.AddAppearance(face, FaceAppearanceHostType.Video, video.Id, "k");
        await scope.SaveAsync();

        var items = (await scope.GroupsAsync(face.Id)).Items;
        var byKind = items.ToDictionary(item => item.Kind, item => item.Performers.Select(performer => performer.Name).ToArray());

        Assert.Equal(["Ann", "Bea"], byKind["video"]);
        Assert.Equal(["Cat"], byKind["gallery"]);
        Assert.Equal(["Dee"], byKind["image"]);
        var onVideo = items.Single(item => item.Kind == "video").Performers;
        Assert.StartsWith($"/api/performers/{ann.Id}/image", onVideo[0].ImagePath);
        Assert.Null(onVideo[1].ImagePath);
    }

    [Fact]
    public async Task AUserWhoCannotReadGalleriesOrPerformers_SeesTheImagesWithoutThem()
    {
        await using var scope = await Scope.CreateAsync();
        var face = scope.AddFace();
        var gallery = scope.AddGallery("Private set", null);
        var image = scope.AddImage("Image", gallery);
        var performer = new Performer { Name = "Private performer" };
        scope.Context.Add(performer);
        await scope.SaveAsync();
        scope.Context.Add(new ImagePerformer { ImageId = image.Id, PerformerId = performer.Id });
        scope.AddAppearance(face, FaceAppearanceHostType.Image, image.Id, "k");
        await scope.SaveAsync();

        scope.SignIn(PermissionKeys.FacesRead, PermissionKeys.ImagesRead);
        var group = Assert.Single((await scope.GroupsAsync(face.Id)).Items);

        Assert.Equal(("image", image.Id), (group.Kind, group.Id));
        Assert.Empty(group.Performers);
        Assert.Equal(0, Assert.Single(group.Items).OtherGalleryCount);
        Assert.Empty(await scope.ImagesAsync(face.Id, gallery.Id));
    }

    [Fact]
    public async Task AnImageInAHiddenGallery_IsListedUnderTheOneTheUserCanOpen()
    {
        await using var scope = await Scope.CreateAsync();
        var face = scope.AddFace();
        var hidden = scope.AddGallery("Hidden set", null);
        var visible = scope.AddGallery("Visible set", null);
        var shared = scope.AddImage("Shared", hidden, visible);
        var others = new[] { scope.AddImage("Other", hidden), scope.AddImage("Another", hidden) };
        var role = new Role { Name = "Guest" };
        scope.Context.Add(role);
        await scope.SaveAsync();
        scope.Context.Add(new RoleEntityOverride { RoleId = role.Id, EntityKind = EntityKinds.Gallery, EntityId = hidden.Id.ToString(), Effect = "deny", AppliesTo = "read" });
        foreach (var image in others.Prepend(shared))
            scope.AddAppearance(face, FaceAppearanceHostType.Image, image.Id, "k");
        await scope.SaveAsync();
        Assert.Equal(hidden.Id, Assert.Single((await scope.GroupsAsync(face.Id)).Items).Id);

        scope.SignInRestricted("Guest", EntityKinds.Gallery, PermissionKeys.FacesRead, PermissionKeys.ImagesRead, PermissionKeys.GalleriesRead);
        var groups = (await scope.GroupsAsync(face.Id)).Items;

        var gallery = Assert.Single(groups, group => group.Kind == "gallery");
        Assert.Equal(visible.Id, gallery.Id);
        Assert.Equal(0, Assert.Single(gallery.Items).OtherGalleryCount);
        Assert.Equal(others.Select(image => image.Id).Order(), groups.Where(group => group.Kind == "image").Select(group => group.Id).Order());
        Assert.Empty(await scope.ImagesAsync(face.Id, hidden.Id));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task AUserWhoCannotReadImages_SeesNoneOfThem(bool onlyDetections)
    {
        await using var scope = await Scope.CreateAsync();
        var face = scope.AddFace();
        var image = scope.AddImage("Private");
        await scope.SaveAsync();
        scope.AddDetection(face, image.Id, "k", 0.9f);
        if (!onlyDetections)
            scope.AddAppearance(face, FaceAppearanceHostType.Image, image.Id, "k");
        await scope.SaveAsync();
        Assert.Single((await scope.GroupsAsync(face.Id)).Items);

        scope.SignIn(PermissionKeys.FacesRead);

        Assert.Empty((await scope.GroupsAsync(face.Id)).Items);
    }

    [Fact]
    public async Task AMissingFace_IsNotFound()
    {
        await using var scope = await Scope.CreateAsync();
        Assert.IsType<NotFoundResult>((await scope.Controller.GetAppearanceGroups(int.MaxValue, null, null, null, null, cancellationToken: Ct)).Result);
        Assert.IsType<NotFoundResult>((await scope.Controller.GetAppearanceGroupImages(int.MaxValue, 1, null, Ct)).Result);
    }

    private sealed class Scope(CoveContext context, CovePostgresDatabase database, CurrentPrincipalAccessor principal) : IAsyncDisposable
    {
        public CoveContext Context { get; } = context;

        public FacesController Controller { get; } = new(
            context, new EmbeddingService(context, []), null!, new FacePerformerPropagationService(context), [],
            NullLogger<FacesController>.Instance, principalAccessor: principal);

        public static async Task<Scope> CreateAsync()
        {
            var database = await CovePostgresDatabase.CreateAsync(Ct);
            var principal = new CurrentPrincipalAccessor();
            var scope = new Scope(new CoveContext(database.CreateOptions(_ => { }), principal), database, principal);
            scope.SignIn(PermissionKeys.All);
            return scope;
        }

        public void SignIn(params string[] permissions) => principal.Set(new CovePrincipal
        {
            UserId = 7,
            Username = "tester",
            Kind = PrincipalKind.User,
            Roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase),
            Permissions = new HashSet<string>(permissions, StringComparer.OrdinalIgnoreCase),
        });

        public void SignInRestricted(string role, string restrictedKind, params string[] permissions) => principal.Set(new CovePrincipal
        {
            UserId = 7,
            Username = "tester",
            Kind = PrincipalKind.User,
            Roles = new HashSet<string>([role], StringComparer.OrdinalIgnoreCase),
            Permissions = new HashSet<string>(permissions, StringComparer.OrdinalIgnoreCase),
            ReadRestrictedEntityKinds = new HashSet<string>([restrictedKind], StringComparer.OrdinalIgnoreCase),
        });

        public Face AddFace(int? mergedInto = null) => Add(new Face { MergedIntoFaceId = mergedInto });
        public Gallery AddGallery(string title, DateOnly? date) => Add(new Gallery { Title = title, Date = date });
        public Video AddVideo(string title, DateOnly? date) => Add(new Video { Title = title, Date = date });

        public Image AddImage(string title, params Gallery[] galleries)
            => Add(new Image { Title = title, ImageGalleries = galleries.Select(gallery => new ImageGallery { Gallery = gallery }).ToList() });

        public void AddAppearance(Face face, FaceAppearanceHostType hostType, int hostId, string? groupKey, int samples = 1)
            => Add(new FaceAppearance { FaceId = face.Id, HostType = hostType, HostId = hostId, GroupKey = groupKey, SampleCount = samples, SourceKey = "test" });

        public Detection AddDetection(Face face, int imageId, string? groupKey, float score)
            => Add(new Detection
            {
                HostType = DetectionHostType.Image, HostId = imageId, RefKind = "face", RefId = face.Id, GroupKey = groupKey,
                Score = score, Class = "face", SourceKey = "test", FrameWidth = 100, FrameHeight = 100, W = 10, H = 10,
            });

        public Task SaveAsync() => Context.SaveChangesAsync(Ct);

        public async Task<PaginatedResponse<FaceAppearanceGroupDto>> GroupsAsync(int faceId, string? q = null, string? sort = null, string? direction = null, int page = 1, int perPage = 24)
            => Assert.IsType<PaginatedResponse<FaceAppearanceGroupDto>>(Assert.IsType<OkObjectResult>(
                (await Controller.GetAppearanceGroups(faceId, q, sort, direction, null, page, perPage, Ct)).Result).Value);

        public async Task<IReadOnlyList<FaceAppearanceGroupItemDto>> ImagesAsync(int faceId, int galleryId, string? q = null)
            => Assert.IsAssignableFrom<IReadOnlyList<FaceAppearanceGroupItemDto>>(Assert.IsType<OkObjectResult>(
                (await Controller.GetAppearanceGroupImages(faceId, galleryId, q, Ct)).Result).Value);

        private T Add<T>(T entity) where T : class
        {
            Context.Add(entity);
            return entity;
        }

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await database.DisposeAsync();
        }
    }
}
