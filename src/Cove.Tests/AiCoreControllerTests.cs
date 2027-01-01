using System.Text.Json;
using Cove.Api.Controllers;
using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Services;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Pgvector;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Tests;

[RequiresPostgres]
public class AiCoreControllerTests
{
    [Fact]
    public async Task FacesController_CanCreateUpdateLinkMergeAndFindSimilarFaces()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var performer = new Performer { Name = "Alex" };
        context.Performers.Add(performer);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var embeddingService = new EmbeddingService(context, []);
        var controller = new FacesController(
            context,
            embeddingService,
            new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>()),
            new FacePerformerPropagationService(context),
            Array.Empty<IFaceLifecycleParticipant>(),
            NullLogger<FacesController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext(),
            },
        };

        var firstCreate = await controller.Create(new FaceCreateDto("Lead", null, false, "ext:ai.faces"), CancellationToken.None);
        var firstCreated = Assert.IsType<CreatedAtActionResult>(firstCreate.Result);
        var firstFace = Assert.IsType<FaceDto>(firstCreated.Value);

        var secondCreate = await controller.Create(new FaceCreateDto("Support", null, false, "ext:ai.faces"), CancellationToken.None);
        var secondCreated = Assert.IsType<CreatedAtActionResult>(secondCreate.Result);
        var secondFace = Assert.IsType<FaceDto>(secondCreated.Value);

        var updateResult = await controller.Update(firstFace.Id, new FaceUpdateDto("Lead Updated", performer.Id, false, "user"), CancellationToken.None);
        var updateOk = Assert.IsType<OkObjectResult>(updateResult.Result);
        var updatedFace = Assert.IsType<FaceDto>(updateOk.Value);
        Assert.Equal("Lead Updated", updatedFace.Label);
        Assert.Equal(performer.Id, updatedFace.PerformerId);
        Assert.Equal("Alex", updatedFace.PerformerName);

        var linkResult = await controller.Link(secondFace.Id, new FaceLinkDto(performer.Id), CancellationToken.None);
        var linkOk = Assert.IsType<OkObjectResult>(linkResult.Result);
        var linkedFace = Assert.IsType<FaceDto>(linkOk.Value);
        Assert.Equal(performer.Id, linkedFace.PerformerId);

        context.Embeddings.AddRange(
            new Embedding
            {
                HostType = EmbeddingHostType.Face,
                HostId = firstFace.Id,
                Kind = "face.arcface",
                KindFamily = "face.arcface",
                Modality = EmbeddingModality.Face,
                IsSemantic = true,
                Dim = 3,
                Vector = new Vector(new[] { 1f, 0f, 0f }),
                SourceKey = "ext:ai.faces",
            },
            new Embedding
            {
                HostType = EmbeddingHostType.Face,
                HostId = secondFace.Id,
                Kind = "face.arcface",
                KindFamily = "face.arcface",
                Modality = EmbeddingModality.Face,
                IsSemantic = true,
                Dim = 3,
                Vector = new Vector(new[] { 0.95f, 0.05f, 0f }),
                SourceKey = "ext:ai.faces",
            });
        var hostImage = new Image { Title = "Still" };
        context.Images.Add(hostImage);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var representativeDetection = new Detection
        {
            HostType = DetectionHostType.Image,
            HostId = hostImage.Id,
            FrameWidth = 1200,
            FrameHeight = 1600,
            Class = "face",
            Score = 0.92f,
            X = 120,
            Y = 180,
            W = 240,
            H = 300,
            RefKind = "face",
            RefId = secondFace.Id,
            SourceKey = "ext:ai.faces",
        };
        context.Detections.Add(representativeDetection);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var similarResult = await controller.GetSimilar(firstFace.Id, "face.arcface", null, null, null, null, null, null, null, null, 1, 5, 5, cancellationToken: CancellationToken.None);
        var similarOk = Assert.IsType<OkObjectResult>(similarResult.Result);
        var similarFaces = Assert.IsType<PaginatedResponse<FaceSimilarDto>>(similarOk.Value);
        var match = Assert.Single(similarFaces.Items);
        Assert.Equal(secondFace.Id, match.Id);
        Assert.Contains($"/api/stream/detection/{representativeDetection.Id}/crop", match.CoverImageUrl, StringComparison.Ordinal);

        var mergeResult = await controller.MergeInto(secondFace.Id, new FaceMergeDto(firstFace.Id), CancellationToken.None);
        var mergeOk = Assert.IsType<OkObjectResult>(mergeResult.Result);
        var mergedFace = Assert.IsType<FaceDto>(mergeOk.Value);
        Assert.Equal(firstFace.Id, mergedFace.MergedIntoFaceId);

        var ignoreResult = await controller.SetIgnored(firstFace.Id, new FaceIgnoreDto(true), CancellationToken.None);
        var ignoreOk = Assert.IsType<OkObjectResult>(ignoreResult.Result);
        var ignoredFace = Assert.IsType<FaceDto>(ignoreOk.Value);
        Assert.True(ignoredFace.Ignored);
    }

    [Fact]
    public async Task FacesController_GetSimilar_HonorsExactCandidateLimitAcrossPages()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var sourceFace = new Face { Label = "Source", PrimarySourceKey = "ext:ai.faces" };
        context.Faces.Add(sourceFace);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var candidateFaces = Enumerable.Range(1, 8)
            .Select(index => new Face { Label = $"Candidate {index}", PrimarySourceKey = $"candidate:{index}" })
            .ToArray();
        context.Faces.AddRange(candidateFaces);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        context.Embeddings.Add(new Embedding
        {
            HostType = EmbeddingHostType.Face,
            HostId = sourceFace.Id,
            Kind = "face.arcface",
            KindFamily = "face.arcface",
            Modality = EmbeddingModality.Face,
            IsSemantic = true,
            Dim = 3,
            Vector = new Vector(new[] { 1f, 0f, 0f }),
            SourceKey = "ext:ai.faces",
        });
        context.Embeddings.AddRange(candidateFaces.Select((face, index) => new Embedding
        {
            HostType = EmbeddingHostType.Face,
            HostId = face.Id,
            Kind = "face.arcface",
            KindFamily = "face.arcface",
            Modality = EmbeddingModality.Face,
            IsSemantic = true,
            Dim = 3,
            Vector = new Vector(new[] { 1f, (index + 1) * 0.1f, 0f }),
            SourceKey = "ext:ai.faces",
        }));
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var controller = new FacesController(
            context,
            new EmbeddingService(context, []),
            new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>()),
            new FacePerformerPropagationService(context),
            Array.Empty<IFaceLifecycleParticipant>(),
            NullLogger<FacesController>.Instance);

        var firstResult = await controller.GetSimilar(sourceFace.Id, "face.arcface", null, null, null, null, null, null, null, null, 1, 5, 5, cancellationToken: CancellationToken.None);
        var firstOk = Assert.IsType<OkObjectResult>(firstResult.Result);
        var firstPage = Assert.IsType<PaginatedResponse<FaceSimilarDto>>(firstOk.Value);
        var result = await controller.GetSimilar(sourceFace.Id, "face.arcface", null, null, null, null, null, null, null, null, 2, 2, 5, cancellationToken: CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var page = Assert.IsType<PaginatedResponse<FaceSimilarDto>>(ok.Value);

        Assert.Equal(5, firstPage.TotalCount);
        Assert.Equal(5, page.TotalCount);
        Assert.Equal(2, page.Items.Count);
        Assert.Equal(firstPage.Items.Skip(2).Take(2).Select(face => face.Id), page.Items.Select(face => face.Id));

        var randomFirstResult = await controller.GetSimilar(sourceFace.Id, "face.arcface", null, "random", "asc", 42, null, null, null, null, 1, 3, 5, cancellationToken: CancellationToken.None);
        var randomFirst = Assert.IsType<PaginatedResponse<FaceSimilarDto>>(Assert.IsType<OkObjectResult>(randomFirstResult.Result).Value);
        var randomSecondResult = await controller.GetSimilar(sourceFace.Id, "face.arcface", null, "random", "asc", 42, null, null, null, null, 2, 3, 5, cancellationToken: CancellationToken.None);
        var randomSecond = Assert.IsType<PaginatedResponse<FaceSimilarDto>>(Assert.IsType<OkObjectResult>(randomSecondResult.Result).Value);
        var randomRepeatResult = await controller.GetSimilar(sourceFace.Id, "face.arcface", null, "random", "asc", 42, null, null, null, null, 1, 3, 5, cancellationToken: CancellationToken.None);
        var randomRepeat = Assert.IsType<PaginatedResponse<FaceSimilarDto>>(Assert.IsType<OkObjectResult>(randomRepeatResult.Result).Value);

        Assert.Equal(randomFirst.Items.Select(face => face.Id), randomRepeat.Items.Select(face => face.Id));
        Assert.Empty(randomFirst.Items.Select(face => face.Id).Intersect(randomSecond.Items.Select(face => face.Id)));
    }

    [Fact]
    public async Task FacesController_List_FiltersByTheFilesFacesAppearIn()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var janeVideo = CreateVideo("jane scene", @"D:\Videos\Jane\2024", "scene.mp4");
        var janeSiblingVideo = CreateVideo("jane-other scene", @"D:\Videos\Jane-Other", "scene.mp4");
        var melissaImage = CreateImage("melissa still", @"D:\Videos\Melissa", "still.jpg");
        context.Videos.AddRange(janeVideo, janeSiblingVideo);
        context.Images.Add(melissaImage);
        var janeFace = new Face { Label = "jane", PrimarySourceKey = "ext:ai.faces:1" };
        var siblingFace = new Face { Label = "sibling", PrimarySourceKey = "ext:ai.faces:2" };
        var melissaFace = new Face { Label = "melissa", PrimarySourceKey = "ext:ai.faces:3" };
        context.Faces.AddRange(janeFace, siblingFace, melissaFace);
        await context.SaveChangesAsync(ct);

        context.FaceAppearances.AddRange(
            new FaceAppearance { FaceId = janeFace.Id, HostType = FaceAppearanceHostType.Video, HostId = janeVideo.Id, SourceKey = "ext:ai.faces" },
            // The same person was also detected in a video outside the folder; it must still match.
            new FaceAppearance { FaceId = janeFace.Id, HostType = FaceAppearanceHostType.Video, HostId = janeSiblingVideo.Id, SourceKey = "ext:ai.faces" },
            new FaceAppearance { FaceId = siblingFace.Id, HostType = FaceAppearanceHostType.Video, HostId = janeSiblingVideo.Id, SourceKey = "ext:ai.faces" },
            // An image id that collides with the Jane video id must not match through the video branch.
            new FaceAppearance { FaceId = melissaFace.Id, HostType = FaceAppearanceHostType.Image, HostId = melissaImage.Id, SourceKey = "ext:ai.faces" });
        await context.SaveChangesAsync(ct);

        var controller = CreateFacesController(context);

        Assert.Equal(["jane"], await ListFaceLabelsAsync(controller, @"D:\Videos\Jane", "UNDER_PATH", ct));
        Assert.Equal(["jane", "sibling"], await ListFaceLabelsAsync(controller, "jane", "INCLUDES", ct));
        Assert.Equal(["melissa"], await ListFaceLabelsAsync(controller, "D:/Videos/Melissa/", null, ct));
        // "Not under" means never seen in that folder, so the face also seen in Jane-Other is still excluded.
        Assert.Equal(["melissa", "sibling"], await ListFaceLabelsAsync(controller, @"D:\Videos\Jane", "NOT_UNDER_PATH", ct));
        Assert.Equal(["jane", "sibling"], await ListFaceLabelsAsync(controller, @"D:\Videos\Melissa", "NOT_UNDER_PATH", ct));
        // A drive covers videos and images alike, and the full path of one file counts as being under itself.
        Assert.Equal(["jane", "melissa", "sibling"], await ListFaceLabelsAsync(controller, @"D:\", "UNDER_PATH", ct));
        Assert.Empty(await ListFaceLabelsAsync(controller, @"D:\", "NOT_UNDER_PATH", ct));
        Assert.Equal(["melissa"], await ListFaceLabelsAsync(controller, "D:/Videos/Melissa/still.jpg", "UNDER_PATH", ct));
        Assert.Equal(["jane", "sibling"], await ListFaceLabelsAsync(controller, "D:/Videos/Jane-Other/scene.mp4", "UNDER_PATH", ct));
        Assert.Empty(await ListFaceLabelsAsync(controller, "D:/Videos/Nobody", "UNDER_PATH", ct));
    }

    [Fact]
    public async Task FacesController_List_FiltersByFoldersInsideAZipArchive()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var archive = new Folder { Path = @"D:\Comics\book.zip#virtual", ModTime = DateTime.UtcNow };
        Image Page(string name)
        {
            var image = new Image { Title = name };
            // The name of an image in an archive keeps the folders it has there.
            image.Files.Add(new ImageFile { Basename = name, ParentFolder = archive, Size = 1024, ModTime = DateTime.UtcNow });
            return image;
        }
        var pages = new[] { Page("chapter1/01.jpg"), Page("chapter10/01.jpg"), Page("cover.jpg"), Page(@"chapter2\01.jpg") };
        var faces = new[] { "one", "ten", "cover", "two" }.Select(label => new Face { Label = label }).ToArray();
        context.Images.AddRange(pages);
        context.Faces.AddRange(faces);
        await context.SaveChangesAsync(ct);
        context.FaceAppearances.AddRange(faces.Zip(pages, (face, page) =>
            new FaceAppearance { FaceId = face.Id, HostType = FaceAppearanceHostType.Image, HostId = page.Id, SourceKey = "ext:ai.faces" }));
        await context.SaveChangesAsync(ct);
        var controller = CreateFacesController(context);

        Assert.Equal(["one"], await ListFaceLabelsAsync(controller, "D:/Comics/book.zip#virtual/chapter1", "UNDER_PATH", ct));
        Assert.Equal(["cover", "ten", "two"], await ListFaceLabelsAsync(controller, "D:/Comics/book.zip#virtual/chapter1", "NOT_UNDER_PATH", ct));
        Assert.Equal(["ten"], await ListFaceLabelsAsync(controller, "D:/Comics/book.zip#virtual/chapter10/01.jpg", "UNDER_PATH", ct));
        Assert.Equal(["cover", "one", "ten", "two"], await ListFaceLabelsAsync(controller, "D:/Comics/book.zip#virtual", "UNDER_PATH", ct));
        Assert.Equal(["two"], await ListFaceLabelsAsync(controller, "D:/Comics/book.zip#virtual/chapter2", "UNDER_PATH", ct));
    }

    [Fact]
    public async Task FacesController_List_PathFilterIgnoresVideosTheReaderCannotOpen()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var ct = TestContext.Current.CancellationToken;
        await using (var seed = database.CreateContext())
        {
            var video = CreateVideo("clip", @"D:\Library\Videos", "clip.mp4");
            var image = CreateImage("still", @"D:\Library\Images", "still.jpg");
            var inVideo = new Face { Label = "in video" };
            var inImage = new Face { Label = "in image" };
            seed.AddRange(video, image, inVideo, inImage);
            await seed.SaveChangesAsync(ct);
            seed.FaceAppearances.AddRange(
                new FaceAppearance { FaceId = inVideo.Id, HostType = FaceAppearanceHostType.Video, HostId = video.Id, SourceKey = "ext:ai.faces" },
                new FaceAppearance { FaceId = inImage.Id, HostType = FaceAppearanceHostType.Image, HostId = image.Id, SourceKey = "ext:ai.faces" });
            await seed.SaveChangesAsync(ct);
        }
        var reader = new CurrentPrincipalAccessor();
        reader.Set(new CovePrincipal
        {
            UserId = 1,
            Username = "images-only",
            Kind = PrincipalKind.User,
            Permissions = new HashSet<string> { Permissions.FacesRead, Permissions.FilesRead, Permissions.ImagesRead },
            Roles = new HashSet<string>(),
        });
        await using var context = new CoveContext(database.CreateOptions(), reader);
        var controller = CreateFacesController(context, reader);

        // The filter must not tell the reader where a video they cannot open is stored.
        Assert.Equal(["in image"], await ListFaceLabelsAsync(controller, "D:/Library", "UNDER_PATH", ct));
        Assert.Equal(["in video"], await ListFaceLabelsAsync(controller, "D:/Library", "NOT_UNDER_PATH", ct));
    }

    [Fact]
    public async Task GetSimilar_RanksOtherPerformersBeforeLimitingAndResistsOneOutlier()
    {
        await using var scope = await CreateContextAsync();
        var db = scope.Context;
        var ct = TestContext.Current.CancellationToken;
        var owner = new Performer { Name = "Owner" };
        var match = new Performer { Name = "Lookalike" };
        var source = new Face { Performer = owner };
        var sibling = new Face { Performer = owner };
        var loose = new Face();
        var first = new Face { Performer = match };
        var duplicate = new Face { Performer = match };
        var second = new Face { Performer = new Performer { Name = "Another" } };
        var ignored = new Face { Performer = new Performer { Name = "Hidden" }, Ignored = true };
        db.AddRange(source, sibling, loose, first, duplicate, second, ignored);
        await db.SaveChangesAsync(ct);
        void Add(Face face, float x, float y) => db.Add(new Embedding
        {
            HostType = EmbeddingHostType.Face, HostId = face.Id, Kind = "face", KindFamily = "test",
            Modality = EmbeddingModality.Face, Dim = 2, Vector = new Vector(new[] { x, y }),
            CreatedAt = DateTime.UtcNow.AddSeconds(db.Embeddings.Local.Count)
        });
        Add(source, 1, 0);
        Add(source, 1, 0);
        Add(source, 0, 1);
        Add(sibling, 0, 1);
        Add(loose, 0, 1);
        Add(first, 1, .1f);
        Add(duplicate, 1, .2f);
        Add(second, .6f, .8f);
        Add(ignored, 1, 0);
        await db.SaveChangesAsync(ct);
        var controller = CreateFacesController(db);
        async Task<PaginatedResponse<FaceSimilarDto>> Search(int limit, string? term = null)
            => Assert.IsType<PaginatedResponse<FaceSimilarDto>>(Assert.IsType<OkObjectResult>(
                (await controller.GetSimilar(source.Id, null, term, "distance", "asc", null,
                    k: limit, otherPerformer: true, cancellationToken: ct)).Result).Value);
        var best = Assert.Single((await Search(1)).Items);
        Assert.Equal(first.Id, best.Id);
        Assert.Equal(2, best.SourceSamples);
        Assert.Equal(1, best.MatchSamples);
        Assert.Equal([first.Id, second.Id], (await Search(2)).Items.Select(x => x.Id));
        Assert.Equal(second.Id, Assert.Single((await Search(1, "Another")).Items).Id);
    }

    [Fact]
    public async Task FacesController_GetSimilar_FiltersByLinkStateAndPath()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var ct = TestContext.Current.CancellationToken;

        var performer = new Performer { Name = "Jane" };
        context.Performers.Add(performer);
        var janeVideo = CreateVideo("jane scene", @"D:\Videos\Jane", "scene.mp4");
        context.Videos.Add(janeVideo);
        var sourceFace = new Face { Label = "source", PrimarySourceKey = "ext:ai.faces:source" };
        var linkedInFolder = new Face { Label = "linked in folder", PrimarySourceKey = "ext:ai.faces:1", Performer = performer };
        var unlinkedInFolder = new Face { Label = "unlinked in folder", PrimarySourceKey = "ext:ai.faces:2" };
        var unlinkedElsewhere = new Face { Label = "unlinked elsewhere", PrimarySourceKey = "ext:ai.faces:3" };
        context.Faces.AddRange(sourceFace, linkedInFolder, unlinkedInFolder, unlinkedElsewhere);
        await context.SaveChangesAsync(ct);

        context.FaceAppearances.AddRange(
            new FaceAppearance { FaceId = linkedInFolder.Id, HostType = FaceAppearanceHostType.Video, HostId = janeVideo.Id, SourceKey = "ext:ai.faces" },
            new FaceAppearance { FaceId = unlinkedInFolder.Id, HostType = FaceAppearanceHostType.Video, HostId = janeVideo.Id, SourceKey = "ext:ai.faces" });
        context.Embeddings.AddRange(new[] { sourceFace, linkedInFolder, unlinkedInFolder, unlinkedElsewhere }.Select((face, index) => new Embedding
        {
            HostType = EmbeddingHostType.Face,
            HostId = face.Id,
            Kind = "face.arcface",
            KindFamily = "face.arcface",
            Modality = EmbeddingModality.Face,
            IsSemantic = true,
            Dim = 3,
            Vector = new Vector(new[] { 1f, index * 0.1f, 0f }),
            SourceKey = "ext:ai.faces",
        }));
        await context.SaveChangesAsync(ct);

        var controller = CreateFacesController(context);

        async Task<string?[]> SimilarLabelsAsync(bool? linked, string? path, bool? otherPerformer = null)
        {
            var result = await controller.GetSimilar(sourceFace.Id, "face.arcface", null, "label", "asc", null, linked, path, null, null, 1, 10, 10, otherPerformer, ct);
            var page = Assert.IsType<PaginatedResponse<FaceSimilarDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
            Assert.Equal(page.Items.Count, page.TotalCount);
            return page.Items.Select(face => face.Label).ToArray();
        }

        Assert.Equal(["linked in folder", "unlinked elsewhere", "unlinked in folder"], await SimilarLabelsAsync(null, null));
        Assert.Equal(["linked in folder"], await SimilarLabelsAsync(null, null, true));
        sourceFace.PerformerId = performer.Id;
        await context.SaveChangesAsync(ct);
        Assert.Empty(await SimilarLabelsAsync(null, null, true));
        Assert.Equal(["unlinked elsewhere", "unlinked in folder"], await SimilarLabelsAsync(false, null));
        Assert.Equal(["unlinked in folder"], await SimilarLabelsAsync(false, @"D:\Videos\Jane"));
    }

    [Fact]
    public async Task FacesController_PathFiltersRequireFileReadPermission()
    {
        await using var scope = await CreateContextAsync();
        var principalAccessor = new CurrentPrincipalAccessor();
        principalAccessor.Set(new CovePrincipal
        {
            UserId = 1,
            Username = "faces-reader",
            Kind = PrincipalKind.User,
            Permissions = new HashSet<string> { Permissions.FacesRead },
            Roles = new HashSet<string>(),
        });
        var controller = CreateFacesController(scope.Context, principalAccessor);
        var ct = TestContext.Current.CancellationToken;

        Assert.IsType<ForbidResult>((await controller.List(path: "/restricted", cancellationToken: ct)).Result);
        Assert.IsType<ForbidResult>((await controller.GetSimilar(1, null, null, null, null, null, path: "/restricted", cancellationToken: ct)).Result);
    }

    private static FacesController CreateFacesController(CoveContext context, ICurrentPrincipalAccessor? principalAccessor = null)
    {
        principalAccessor ??= CreatePrincipalAccessor();
        return new(
            context,
            new EmbeddingService(context, []),
            new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>()),
            new FacePerformerPropagationService(context),
            Array.Empty<IFaceLifecycleParticipant>(),
            NullLogger<FacesController>.Instance,
            principalAccessor: principalAccessor);
    }

    private static CurrentPrincipalAccessor CreatePrincipalAccessor()
    {
        var principalAccessor = new CurrentPrincipalAccessor();
        principalAccessor.Set(CovePrincipal.System());
        return principalAccessor;
    }

    private static async Task<string?[]> ListFaceLabelsAsync(FacesController controller, string path, string? pathModifier, CancellationToken ct)
    {
        var result = await controller.List(path: path, pathModifier: pathModifier, sort: "label", perPage: 50, cancellationToken: ct);
        var page = Assert.IsType<PaginatedResponse<FaceDto>>(Assert.IsType<OkObjectResult>(result.Result).Value);
        return page.Items.Select(face => face.Label).ToArray();
    }

    private static Video CreateVideo(string title, string folderPath, string basename)
    {
        var video = new Video { Title = title };
        video.Files.Add(new VideoFile
        {
            Basename = basename,
            ParentFolder = new Folder { Path = folderPath, ModTime = DateTime.UtcNow },
            Size = 1024,
            ModTime = DateTime.UtcNow,
        });
        return video;
    }

    private static Image CreateImage(string title, string folderPath, string basename)
    {
        var image = new Image { Title = title };
        image.Files.Add(new ImageFile
        {
            Basename = basename,
            ParentFolder = new Folder { Path = folderPath, ModTime = DateTime.UtcNow },
            Size = 1024,
            ModTime = DateTime.UtcNow,
        });
        return image;
    }

    [Fact]
    public async Task FacesController_CanListDetectionsPointingToFace()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var face = new Face { Label = "Lead", PrimarySourceKey = "ext:ai.faces" };
        var image = new Image { Title = "Still" };
        var video = new Video { Title = "Clip" };
        context.Faces.Add(face);
        context.Images.Add(image);
        context.Videos.Add(video);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        context.Detections.AddRange(
            new Detection
            {
                HostType = DetectionHostType.Image,
                HostId = image.Id,
                FrameWidth = 1200,
                FrameHeight = 1600,
                Class = "face",
                Score = 0.92f,
                X = 120,
                Y = 180,
                W = 240,
                H = 300,
                RefKind = "face",
                RefId = face.Id,
                SourceKey = "ext:ai.faces",
            },
            new Detection
            {
                HostType = DetectionHostType.Video,
                HostId = video.Id,
                ObservedAtSec = 33.5,
                FrameWidth = 1920,
                FrameHeight = 1080,
                Class = "face",
                Score = 0.89f,
                X = 640,
                Y = 160,
                W = 220,
                H = 260,
                RefKind = "face",
                RefId = face.Id,
                SourceKey = "ext:ai.faces",
            });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var embeddingService = new EmbeddingService(context, []);
        var controller = new FacesController(
            context,
            embeddingService,
            new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>()),
            new FacePerformerPropagationService(context),
            Array.Empty<IFaceLifecycleParticipant>(),
            NullLogger<FacesController>.Instance);

        var result = await controller.GetDetections(face.Id, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var detections = Assert.IsAssignableFrom<IReadOnlyList<DetectionDto>>(ok.Value);
        Assert.Equal(2, detections.Count);
        Assert.Contains(detections, detection => detection.HostType == DetectionHostType.Image && detection.HostId == image.Id);
        Assert.Contains(detections, detection => detection.HostType == DetectionHostType.Video && detection.HostId == video.Id);
    }

    [Fact]
    public async Task FacePerformerPropagation_RecordsAiFacePerformerFieldProvenance()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        var performer = new Performer { Name = "Alex" };
        var video = new Video { Title = "Clip" };
        var face = new Face { Label = "Alex Face", PrimarySourceKey = "ext:ai.faces" };
        context.AddRange(performer, video, face);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        context.FaceAppearances.Add(new FaceAppearance
        {
            FaceId = face.Id,
            HostType = FaceAppearanceHostType.Video,
            HostId = video.Id,
            SourceKey = "ext:ai.faces",
            SourceRunId = "run-1",
            TopConfidence = 0.92f,
        });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var fieldProvenance = new FieldProvenanceService(context);
        var propagation = new FacePerformerPropagationService(context, fieldProvenance);

        await propagation.ApplyLinkChangeAsync(face.Id, null, performer.Id, CancellationToken.None);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        Assert.True(await context.Set<VideoPerformer>().AnyAsync(item => item.VideoId == video.Id && item.PerformerId == performer.Id, cancellationToken: TestContext.Current.CancellationToken));

        var rows = await fieldProvenance.GetForHostAsync(AffinityHostType.Video, video.Id, TestContext.Current.CancellationToken);
        var performers = Assert.Single(rows, row => row.FieldKey == "performers");
        Assert.Equal("ext:ai.faces", performers.SourceKey);
        Assert.Equal("run-1", performers.SourceRunId);
        Assert.Equal(0.92f, performers.Confidence);
        Assert.True(performers.Value.HasValue);
        Assert.Contains(performers.Value.Value.EnumerateArray(), value => value.GetString() == "Alex");
    }

    [Fact]
    public async Task FacesController_GetById_UsesCanonicalFaceImageRouteWhenCoverExists()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        var face = new Face
        {
            Label = "Lead",
            CoverBlobId = "blob-1",
            PrimarySourceKey = "ext:ai.faces",
        };
        context.Faces.Add(face);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var embeddingService = new EmbeddingService(context, []);
        var controller = new FacesController(
            context,
            embeddingService,
            new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>()),
            new FacePerformerPropagationService(context),
            Array.Empty<IFaceLifecycleParticipant>(),
            NullLogger<FacesController>.Instance);

        var result = await controller.GetById(face.Id, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<FaceDto>(ok.Value);

        Assert.NotNull(dto.CoverImageUrl);
        Assert.StartsWith($"/api/faces/{face.Id}/image?max=640&v=", dto.CoverImageUrl, StringComparison.Ordinal);
        Assert.DoesNotContain("/api/entity-images/", dto.CoverImageUrl, StringComparison.Ordinal);
    }

    [Fact]
    public async Task FacesController_GetById_PropagatesBearerTokenIntoCoverImageUrl()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        var face = new Face
        {
            Label = "Lead",
            CoverBlobId = "blob-1",
            PrimarySourceKey = "ext:ai.faces",
        };
        context.Faces.Add(face);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var embeddingService = new EmbeddingService(context, []);
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers.Authorization = "Bearer owner-token";
        var controller = new FacesController(
            context,
            embeddingService,
            new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>()),
            new FacePerformerPropagationService(context),
            Array.Empty<IFaceLifecycleParticipant>(),
            NullLogger<FacesController>.Instance)
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = httpContext,
            },
        };

        var result = await controller.GetById(face.Id, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var dto = Assert.IsType<FaceDto>(ok.Value);

        Assert.NotNull(dto.CoverImageUrl);
        Assert.Contains("access_token=owner-token", dto.CoverImageUrl, StringComparison.Ordinal);
    }

    [Fact]
    public async Task EntityImageController_GetFaceImage_ReturnsStoredBlob()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var bytes = new byte[] { 1, 2, 3, 4 };

        var face = new Face
        {
            Label = "Lead",
            CoverBlobId = "blob-1",
            PrimarySourceKey = "ext:ai.faces",
        };
        context.Faces.Add(face);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var controller = new EntityImageController(
            context,
            new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>
            {
                ["blob-1"] = (bytes, "image/jpeg"),
            }),
            new StubThumbnailService(),
            new StubStreamService())
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext(),
            },
        };

        var result = await controller.GetFaceImage(face.Id, null, null, CancellationToken.None);
        var file = Assert.IsType<FileStreamResult>(result);

        Assert.Equal("image/jpeg", file.ContentType);
        Assert.Equal("public, max-age=3600", controller.Response.Headers.CacheControl.ToString());
        await using var output = new MemoryStream();
        await file.FileStream.CopyToAsync(output, TestContext.Current.CancellationToken);
        Assert.Equal(bytes, output.ToArray());
    }

    [Theory]
    [InlineData(3200, 1800, 1600, 900)]
    [InlineData(3200, 3600, 1422, 1600)]
    public async Task EntityImageController_GetSegmentImage_WithoutCover_ServesGeneratedStartFrameAtRequestedSize(
        int frameWidth, int frameHeight, int servedWidth, int servedHeight)
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var video = new Video { Title = "Video with a highlight" };
        context.Videos.Add(video);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var segment = new Segment
        {
            HostType = SegmentHostType.Video,
            HostId = video.Id,
            StartSec = 1873.1,
            EndSec = 1909.6,
            SourceKey = "user",
        };
        context.Segments.Add(segment);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        using var frameDirectory = new TemporaryDirectory();
        var thumbnailService = new StubThumbnailService { FrameDirectory = frameDirectory.Path };
        // The start of 1873.1–1909.6, where the segment's hover playback begins.
        var framePath = thumbnailService.GetTimestampedThumbnailPath(video.Id, 1873.1);
        WriteFrame(framePath, frameWidth, frameHeight);
        var controller = new EntityImageController(
            context,
            new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>()),
            thumbnailService,
            new StubStreamService())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var result = await controller.GetSegmentImage(segment.Id, 1600, "v1", CancellationToken.None);

        var file = Assert.IsType<FileStreamResult>(result);
        Assert.Equal("image/jpeg", file.ContentType);
        Assert.Equal("public, max-age=31536000, immutable", controller.Response.Headers.CacheControl.ToString());
        var served = TestImages.Identify(file.FileStream);
        Assert.Equal((servedWidth, servedHeight), (served.Width, served.Height));

        controller.Response.Headers.CacheControl = string.Empty;
        var repeat = await controller.GetSegmentImage(segment.Id, null, null, CancellationToken.None);
        await using var repeatStream = Assert.IsType<FileStreamResult>(repeat).FileStream;
        Assert.Equal("public, max-age=86400", controller.Response.Headers.CacheControl.ToString());
        // Served whole and from its start, with nothing to resize.
        await using var repeatBytes = new MemoryStream();
        await repeatStream.CopyToAsync(repeatBytes, TestContext.Current.CancellationToken);
        Assert.Equal(await File.ReadAllBytesAsync(framePath, TestContext.Current.CancellationToken), repeatBytes.ToArray());
    }

    private static void WriteFrame(string path, int width, int height)
    {
        File.WriteAllBytes(path, TestImages.Jpeg(width, height, new Cove.Api.Imaging.Rgba32(0, 0, 0)));
    }

    [Fact]
    public async Task EntityImageController_GetSegmentImage_WithoutGeneratedFrame_ServesStandInBriefly()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var video = new Video { Title = "Video whose file is offline" };
        context.Videos.Add(video);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var segment = new Segment
        {
            HostType = SegmentHostType.Video,
            HostId = video.Id,
            StartSec = 10,
            EndSec = 20,
            SourceKey = "user",
        };
        context.Segments.Add(segment);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        using var frameDirectory = new TemporaryDirectory();
        var standIn = new byte[] { 9, 8, 7 };
        var streamService = new StubStreamService(standIn, useLongCache: true);
        var controller = new EntityImageController(
            context,
            new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>()),
            // Generating on request would throw.
            new StubThumbnailService { FrameDirectory = frameDirectory.Path },
            streamService)
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var result = await controller.GetSegmentImage(segment.Id, 1600, "v1", CancellationToken.None);

        var file = Assert.IsType<FileStreamResult>(result);
        Assert.Equal("public, max-age=300", controller.Response.Headers.CacheControl.ToString());
        await using var output = new MemoryStream();
        await file.FileStream.CopyToAsync(output, TestContext.Current.CancellationToken);
        Assert.Equal(standIn, output.ToArray());
        // The tile at the start, like the frame it stands in for.
        Assert.Equal(new double?[] { 10 }, streamService.ScreenshotSeconds);
    }

    [Fact]
    public async Task EntityImageController_GetSegmentImage_OnClip_ServesFrameFromSourceVideo()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var source = new Video { Title = "Source video" };
        context.Videos.Add(source);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var clip = new Video { Title = "Clip", ParentVideoId = source.Id, ClipStartSec = 100 };
        context.Videos.Add(clip);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        // Segments on a clip use the source video's timeline, as detections and the player do.
        var segment = new Segment { HostType = SegmentHostType.Video, HostId = clip.Id, StartSec = 120, SourceKey = "user" };
        context.Segments.Add(segment);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        using var frameDirectory = new TemporaryDirectory();
        var thumbnailService = new StubThumbnailService { FrameDirectory = frameDirectory.Path };
        WriteFrame(thumbnailService.GetTimestampedThumbnailPath(source.Id, 120), 640, 360);
        var controller = new EntityImageController(
            context,
            new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>()),
            thumbnailService,
            new StubStreamService())
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var result = await controller.GetSegmentImage(segment.Id, 1600, null, CancellationToken.None);

        Assert.Equal("public, max-age=86400", controller.Response.Headers.CacheControl.ToString());
        // A frame already within max is never enlarged.
        var served = TestImages.Identify(Assert.IsType<FileStreamResult>(result).FileStream);
        Assert.Equal((640, 360), (served.Width, served.Height));
    }

    [Fact]
    public async Task EntityImageController_GetSegmentImage_RemovesUnreadableCachedFrame()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var video = new Video { Title = "Video with a damaged frame" };
        context.Videos.Add(video);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var segment = new Segment { HostType = SegmentHostType.Video, HostId = video.Id, StartSec = 10, EndSec = 20, SourceKey = "user" };
        context.Segments.Add(segment);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        using var frameDirectory = new TemporaryDirectory();
        var thumbnailService = new StubThumbnailService { FrameDirectory = frameDirectory.Path };
        var framePath = thumbnailService.GetTimestampedThumbnailPath(video.Id, 10);
        await File.WriteAllBytesAsync(framePath, [1, 2, 3], TestContext.Current.CancellationToken);
        var standIn = new byte[] { 9, 8, 7 };
        var controller = new EntityImageController(
            context,
            new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>()),
            thumbnailService,
            new StubStreamService(standIn, useLongCache: true))
        {
            ControllerContext = new ControllerContext { HttpContext = new DefaultHttpContext() },
        };

        var result = await controller.GetSegmentImage(segment.Id, null, "v1", CancellationToken.None);

        await using var served = Assert.IsType<FileStreamResult>(result).FileStream;
        Assert.Equal("public, max-age=300", controller.Response.Headers.CacheControl.ToString());
        Assert.False(File.Exists(framePath));
    }

    [Fact]
    public async Task EntityImageController_DeletePerformerImage_RemovesStoredImages()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var performer = new Performer
        {
            Name = "Performer with metadata cover",
            ImageOverrideBlobId = "override-cover",
            ImageBlobId = "metadata-cover",
        };
        context.Performers.Add(performer);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var previousUpdatedAt = performer.UpdatedAt;
        var blobService = new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>());
        var thumbnailService = new StubThumbnailService();

        var controller = new EntityImageController(
            context,
            blobService,
            thumbnailService,
            new StubStreamService());

        var result = await controller.DeletePerformerImage(performer.Id, CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        context.ChangeTracker.Clear();
        var persistedPerformer = await context.Performers.SingleAsync(candidate => candidate.Id == performer.Id, cancellationToken: TestContext.Current.CancellationToken);
        Assert.Null(persistedPerformer.ImageOverrideBlobId);
        Assert.Null(persistedPerformer.ImageBlobId);
        Assert.Equal(["metadata-cover", "override-cover"], blobService.DeletedBlobIds.Order());
        Assert.Equal(["metadata-cover", "override-cover"], thumbnailService.DeletedBlobIds.Order());
        Assert.True(persistedPerformer.UpdatedAt > previousUpdatedAt);
    }

    [Fact]
    public async Task EntityImageController_DeletePerformerImage_DeletesSharedBlobOnce()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var performer = new Performer
        {
            Name = "Performer with shared cover",
            ImageOverrideBlobId = "shared-cover",
            ImageBlobId = "shared-cover",
        };
        context.Performers.Add(performer);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var blobService = new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>());
        var thumbnailService = new StubThumbnailService();
        var controller = new EntityImageController(context, blobService, thumbnailService, new StubStreamService());

        var result = await controller.DeletePerformerImage(performer.Id, CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        Assert.Equal(["shared-cover"], blobService.DeletedBlobIds);
        Assert.Equal(["shared-cover"], thumbnailService.DeletedBlobIds);
    }

    [Fact]
    public async Task EntityImageController_DeleteVideoImage_PersistsDetachBeforeBlobCleanup()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var video = new Video
        {
            Title = "Video with explicit cover",
            ImageBlobId = "video-cover",
        };
        context.Videos.Add(video);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var detachedBeforeCleanup = false;
        var blobService = new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>())
        {
            OnDeleteAsync = async (blobId, ct) =>
            {
                detachedBeforeCleanup = !await context.Videos
                    .AsNoTracking()
                    .AnyAsync(candidate => candidate.ImageBlobId == blobId, ct);
            },
        };
        var controller = new EntityImageController(
            context,
            blobService,
            new StubThumbnailService(),
            new StubStreamService());

        var result = await controller.DeleteVideoImage(video.Id, CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        Assert.True(detachedBeforeCleanup);
        Assert.Equal(["video-cover"], blobService.DeletedBlobIds);
    }

    [Fact]
    public async Task EntityImageController_DeleteVideoImage_LeavesPersistedDetachWhenCleanupFails()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var video = new Video
        {
            Title = "Video with cover cleanup failure",
            ImageBlobId = "video-cover",
        };
        context.Videos.Add(video);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var blobService = new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>())
        {
            OnDeleteAsync = (_, _) => throw new IOException("simulated cleanup failure"),
        };
        var controller = new EntityImageController(
            context,
            blobService,
            new StubThumbnailService(),
            new StubStreamService());

        var result = await controller.DeleteVideoImage(video.Id, CancellationToken.None);

        Assert.IsType<NoContentResult>(result);
        context.ChangeTracker.Clear();
        Assert.Null((await context.Videos.SingleAsync(candidate => candidate.Id == video.Id, cancellationToken: TestContext.Current.CancellationToken)).ImageBlobId);
        Assert.Empty(blobService.DeletedBlobIds);
    }


    [Fact]
    public async Task EntityImageController_GetVideoImage_ReturnsStreamScreenshotWhenNoStoredBlob()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var bytes = new byte[] { 9, 8, 7, 6 };

        var video = new Video { Title = "Video without custom cover" };
        context.Videos.Add(video);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var controller = new EntityImageController(
            context,
            new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>()),
            new StubThumbnailService(),
            new StubStreamService(bytes, "image/webp", useLongCache: true))
        {
            ControllerContext = new ControllerContext
            {
                HttpContext = new DefaultHttpContext(),
            },
        };

        var result = await controller.GetVideoImage(video.Id, null, null, CancellationToken.None);
        var file = Assert.IsType<FileStreamResult>(result);

        Assert.Equal("image/webp", file.ContentType);
        Assert.Equal("public, max-age=86400", controller.Response.Headers.CacheControl.ToString());
    }

    [Fact]
    public async Task FacesController_GetSuggestions_ReturnsEmptyListWhenNoSuggestersRegistered()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        var face = new Face
        {
            Label = "Lead",
            PrimarySourceKey = "ext:ai.faces",
        };
        context.Faces.Add(face);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var embeddingService = new EmbeddingService(context, []);
        var controller = new FacesController(
            context,
            embeddingService,
            new StubBlobService(new Dictionary<string, (byte[] Bytes, string ContentType)>()),
            new FacePerformerPropagationService(context),
            Array.Empty<IFaceLifecycleParticipant>(),
            NullLogger<FacesController>.Instance);

        var result = await controller.GetSuggestions(face.Id, 5, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(result.Result);
        var suggestions = Assert.IsAssignableFrom<IReadOnlyList<FaceSuggestionDto>>(ok.Value);

        Assert.Empty(suggestions);
    }

    [Fact]
    public async Task EmbeddingsController_CanListAndSearchEmbeddingsUsingSQLiteFallback()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        context.Embeddings.AddRange(
            new Embedding
            {
                HostType = EmbeddingHostType.Video,
                HostId = 11,
                Kind = "video.clip",
                KindFamily = "video.clip",
                Modality = EmbeddingModality.Visual,
                IsSemantic = true,
                Dim = 2,
                Vector = new Vector(new[] { 1f, 0f }),
                SourceKey = "ext:ai.clip",
                SectionIndex = 0,
            },
            new Embedding
            {
                HostType = EmbeddingHostType.Video,
                HostId = 12,
                Kind = "video.clip",
                KindFamily = "video.clip",
                Modality = EmbeddingModality.Visual,
                IsSemantic = true,
                Dim = 2,
                Vector = new Vector(new[] { 0f, 1f }),
                SourceKey = "ext:ai.clip",
                SectionIndex = 1,
            });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var embeddingService = new EmbeddingService(context, []);
        var controller = new EmbeddingsController(context, embeddingService, embeddingService);

        var listResult = await controller.List(EmbeddingHostType.Video, null, null, "video.clip", null, null, 1, 20, CancellationToken.None);
        var listOk = Assert.IsType<OkObjectResult>(listResult.Result);
        var list = Assert.IsType<PaginatedResponse<EmbeddingDto>>(listOk.Value);
        Assert.Equal(2, list.TotalCount);

        var searchResult = await controller.Search(
            new EmbeddingSearchRequestDto(
                QueryText: null,
                QueryVector: [0.9f, 0.1f],
                Kind: null,
                KindFamily: "video.clip",
                HostType: EmbeddingHostType.Video,
                HostId: null,
                Modality: EmbeddingModality.Visual,
                IsSemantic: true,
                SourceKey: "ext:ai.clip",
                K: 2),
            CancellationToken.None);

        var searchOk = Assert.IsType<OkObjectResult>(searchResult.Result);
        var matches = Assert.IsAssignableFrom<IReadOnlyList<EmbeddingSearchResultDto>>(searchOk.Value);
        Assert.Equal(2, matches.Count);
        Assert.Equal(11, matches[0].HostId);
        Assert.True(matches[0].Distance < matches[1].Distance);
    }

    [Fact]
    public async Task AiRunsController_CanListAndGetRunProvenance()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;

        context.AiRuns.AddRange(
            new AiRun
            {
                RunKey = "run-a",
                SourceKey = "ext:ai.faces",
                TargetType = AiRunTargetType.Video,
                TargetId = 10,
                Trigger = "manual",
                JobId = "job-1",
                Status = AiRunStatus.Completed,
                StartedAt = DateTime.UtcNow.AddMinutes(-2),
                CompletedAt = DateTime.UtcNow.AddMinutes(-1),
                Summary = JsonDocument.Parse("{" + "\"faces\":4}"),
            },
            new AiRun
            {
                RunKey = "run-b",
                SourceKey = "ext:ai.clip",
                TargetType = AiRunTargetType.Image,
                TargetId = 20,
                Trigger = "scheduled",
                Status = AiRunStatus.Running,
                StartedAt = DateTime.UtcNow,
            });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var controller = new AiRunsController(context);

        var listResult = await controller.List(AiRunTargetType.Video, 10, "ext:ai.faces", null, AiRunStatus.Completed, 1, 20, CancellationToken.None);
        var listOk = Assert.IsType<OkObjectResult>(listResult.Result);
        var list = Assert.IsType<PaginatedResponse<AiRunDto>>(listOk.Value);
        var run = Assert.Single(list.Items);
        Assert.Equal("run-a", run.RunKey);
        Assert.True(run.Summary.HasValue);
        Assert.Equal(4, run.Summary.Value.GetProperty("faces").GetInt32());

        var getResult = await controller.GetById(run.Id, CancellationToken.None);
        var getOk = Assert.IsType<OkObjectResult>(getResult.Result);
        var fetched = Assert.IsType<AiRunDto>(getOk.Value);
        Assert.Equal(run.Id, fetched.Id);
    }

    private static async Task<TestContextScope> CreateContextAsync()
    {
        var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        return new TestContextScope(database.CreateContext(), database);
    }

    private sealed class TemporaryDirectory : IDisposable
    {
        public string Path { get; } = Directory.CreateDirectory(
            System.IO.Path.Combine(System.IO.Path.GetTempPath(), $"cove-segment-frames-{Guid.NewGuid():N}")).FullName;

        public void Dispose()
        {
            try { Directory.Delete(Path, recursive: true); } catch (IOException) { }
        }
    }

    private sealed class TestContextScope(CoveContext context, CovePostgresDatabase database) : IAsyncDisposable
    {
        public CoveContext Context { get; } = context;

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await database.DisposeAsync();
        }
    }

    private sealed class StubBlobService(Dictionary<string, (byte[] Bytes, string ContentType)> blobs) : IBlobService
    {
        public List<string> DeletedBlobIds { get; } = [];
        public Func<string, CancellationToken, Task>? OnDeleteAsync { get; init; }

        public Task<string> StoreBlobAsync(Stream data, string contentType, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<(Stream Stream, string ContentType)?> GetBlobAsync(string blobId, CancellationToken ct = default)
        {
            if (!blobs.TryGetValue(blobId, out var blob))
                return Task.FromResult<(Stream, string)?>(null);

            return Task.FromResult<(Stream, string)?>(
                (new MemoryStream(blob.Bytes, writable: false), blob.ContentType));
        }

        public async Task DeleteBlobAsync(string blobId, CancellationToken ct = default)
        {
            if (OnDeleteAsync != null)
                await OnDeleteAsync(blobId, ct);
            DeletedBlobIds.Add(blobId);
        }

        public Task DeleteBlobIfUnreferencedAsync(string blobId, CancellationToken ct = default)
            => DeleteBlobAsync(blobId, ct);
    }

    private sealed class StubThumbnailService : IThumbnailService
    {
        public List<string> DeletedBlobIds { get; } = [];
        public string? FrameDirectory { get; init; }

        public Task<string?> GetVideoThumbnailPathAsync(int videoId, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<string?> GetImageFilePathAsync(int imageId, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<(Stream stream, string contentType, bool supportsRangeRequests)?> GetImageStreamAsync(int imageId, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<(Stream stream, string contentType, bool supportsRangeRequests)?> GetImageThumbnailStreamAsync(int imageId, int maxDimension, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<(Stream stream, string contentType, bool supportsRangeRequests)?> GetBlobImageThumbnailStreamAsync(string blobId, int maxDimension, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task DeleteVideoGeneratedFilesAsync(int videoId, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task DeleteImageGeneratedFilesAsync(int imageId, CancellationToken ct = default)
            => Task.CompletedTask;

        public Task DeleteBlobGeneratedFilesAsync(string blobId, CancellationToken ct = default)
        {
            DeletedBlobIds.Add(blobId);
            return Task.CompletedTask;
        }

        public Task GenerateVideoThumbnailAsync(int videoId, double? atSeconds = null, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<bool> GenerateImageThumbnailAsync(int imageId, int maxDimension = 640, bool overwrite = false, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task GenerateVideoPreviewAsync(int videoId, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task GenerateVideoSpriteAsync(int videoId, CancellationToken ct = default)
            => throw new NotSupportedException();

        public string GetThumbnailPathForVideo(int videoId)
            => throw new NotSupportedException();

        public string GetTimestampedThumbnailPath(int videoId, double seconds)
            => FrameDirectory == null
                ? throw new NotSupportedException()
                : Path.Combine(FrameDirectory, $"{videoId}_t{(long)Math.Round(seconds * 1000)}ms.jpg");

        public string GetPreviewPath(int videoId)
            => throw new NotSupportedException();

        public string GetSpritePath(int videoId)
            => throw new NotSupportedException();

        public string GetSpriteVttPath(int videoId)
            => throw new NotSupportedException();

        public string StartGenerateAllThumbnails()
            => throw new NotSupportedException();
    }

    private sealed class StubStreamService(byte[]? screenshotBytes = null, string screenshotContentType = "image/jpeg", bool useLongCache = false) : IStreamService
    {
        public List<double?> ScreenshotSeconds { get; } = [];

        public Task<(Stream stream, string contentType, long? fileSize)?> GetVideoStream(int videoId, CancellationToken ct = default)
            => throw new NotSupportedException();

        public Task<(Stream stream, string contentType, bool useLongCache)?> GetVideoScreenshot(int videoId, double? seconds, CancellationToken ct = default)
        {
            if (screenshotBytes == null)
                throw new NotSupportedException();

            ScreenshotSeconds.Add(seconds);
            return Task.FromResult<(Stream, string, bool)?>(
                (new MemoryStream(screenshotBytes, writable: false), screenshotContentType, useLongCache));
        }
    }
}
