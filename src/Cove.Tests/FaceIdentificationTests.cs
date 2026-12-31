using System.Reflection;
using Cove.Api.Controllers;
using Cove.Api.Imaging;
using Cove.Core.Auth;
using Cove.Core.Entities.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Plugins;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Tests;

public sealed class FaceIdentificationTests
{
    [Fact]
    public void IdentificationRequiresOnlyFaceAndPerformerRead()
    {
        var action = typeof(FacesController).GetMethod(nameof(FacesController.Identify))!;
        var permission = Assert.Single(action.GetCustomAttributes<RequiresPermissionAttribute>());
        Assert.Equal(PermissionMode.All, permission.Mode);
        Assert.Equal([Permissions.FacesRead, Permissions.PerformersRead], permission.Permissions);
    }

    [Fact]
    public async Task InvalidImageFailsBeforeIdentification()
    {
        using var data = new MemoryStream([1, 2, 3]);
        var form = new FaceIdentificationForm { Image = new FormFile(data, 0, data.Length, "image", "input.jpg") };
        var response = await Controller(null!, new Provider()).Identify(form, TestContext.Current.CancellationToken);
        Assert.IsType<BadRequestObjectResult>(response.Result);
    }

    private sealed class Provider(params FaceProbe[] probes) : IFaceIdentificationProvider
    {
        public int Calls { get; private set; }
        public FaceProbe[] Retry { get; init; } = [];

        public Task<IReadOnlyList<FaceProbe>> IdentifyAsync(Stream jpeg, int width, int height, double? minSimilarity, CancellationToken ct)
        {
            Assert.Equal(ImageFormat.Jpeg, ImageCodec.Default.Identify(jpeg).Format);
            Calls++;
            Assert.Equal(Calls == 1 ? (300, 160) : (750, 400), (width, height));
            if (Calls == 2)
            {
                jpeg.Position = 0;
                var pixels = ImageCodec.Default.DecodePixels<Rgba32>(jpeg);
                Assert.InRange(pixels[20, 20].G, 125, 131);
                Assert.True(pixels[375, 200].G < 5);
            }
            jpeg.Dispose(); // The upload client disposes its multipart stream.
            return Task.FromResult<IReadOnlyList<FaceProbe>>(Calls == 1 ? probes : Retry);
        }
    }

    private static FacesController Controller(CoveContext db, IFaceIdentificationProvider? provider)
    {
        var exchange = new ExtensionServiceExchange();
        if (provider != null) exchange.Publish("test", provider);
        return new FacesController(db, null!, null!, null!, [], NullLogger<FacesController>.Instance, serviceExchange: exchange);
    }

    private static async Task<FaceIdentificationForm> Upload()
    {
        using var image = ImageCodec.Default.FromPixels(new PixelBuffer<Rgba32>(300, 160, new Rgba32(0, 0, 0)));
        var stream = new MemoryStream();
        await image.SaveAsync(stream, ImageOutput.Png, TestContext.Current.CancellationToken);
        return new() { Image = new FormFile(stream, 0, stream.Length, "image", "input.png") };
    }

    [Fact]
    public async Task RetryClipsBoxesToTheOriginalImageAndDropsPaddingOnlyDetections()
    {
        var provider = new Provider
        {
            Retry = [
                new(.92, new(210, 165, 100, 110), []),
                new(.81, new(450, 160, 110, 150), []),
                new(.70, new(10, 10, 40, 40), [])
            ]
        };
        var form = await Upload();
        form.IncludeAnnotatedImage = true;
        var response = await Controller(null!, provider).Identify(form, TestContext.Current.CancellationToken);
        var dto = Assert.IsType<FaceIdentificationDto>(Assert.IsType<OkObjectResult>(response.Result).Value);
        Assert.Equal(2, provider.Calls);
        Assert.Equal(2, dto.FaceCount);
        Assert.Equal(new FaceBox(0, 45, 85, 110), dto.Faces[0].BoundingBox);
        Assert.Equal(new FaceBox(225, 40, 75, 120), dto.Faces[1].BoundingBox);
        Assert.Equal(.92, dto.Faces[0].DetectionConfidence);
        using var annotated = new MemoryStream(dto.AnnotatedImage!);
        var pixels = ImageCodec.Default.DecodePixels<Rgba32>(annotated);
        Assert.Equal((300, 160), (pixels.Width, pixels.Height));
        Assert.True(pixels[0, 100].G > 80);
    }

    [Fact]
    public async Task UnknownFaceDoesNotTriggerRetry()
    {
        var provider = new Provider(new FaceProbe(.9, new(20, 10, 120, 140), []));
        var result = await Controller(null!, provider).Identify(await Upload(), TestContext.Current.CancellationToken);
        Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(1, provider.Calls);
    }

    [Fact, RequiresPostgres]
    public async Task MultiFaceFiltersAndRanksEachBoxWithoutWriting()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        var accessor = new CurrentPrincipalAccessor();
        await using var db = new CoveContext(database.CreateOptions(), accessor);
        var performer = new Performer { Name = "A & B" };
        var first = new Face { Performer = performer };
        var second = new Face { Performer = performer };
        var ignored = new Face { Performer = new Performer { Name = "Ignored" }, Ignored = true };
        var hidden = new Face { Performer = new Performer { Name = "Hidden" } };
        var role = new Role { Name = "Restricted" };
        db.AddRange(first, second, ignored, hidden, role);
        await db.SaveChangesAsync(ct);
        db.RoleEntityOverrides.Add(new RoleEntityOverride
        {
            RoleId = role.Id, EntityKind = EntityKinds.Performer, EntityId = hidden.Performer!.Id.ToString(),
            Effect = "deny", AppliesTo = "read",
        });
        await db.SaveChangesAsync(ct);
        db.ChangeTracker.Clear();
        accessor.Set(new CovePrincipal
        {
            UserId = 7, Username = "tester", Kind = PrincipalKind.User, Roles = new HashSet<string> { role.Name },
            Permissions = new HashSet<string> { Permissions.FacesRead, Permissions.PerformersRead },
            ReadRestrictedEntityKinds = new HashSet<string> { EntityKinds.Performer },
        });
        var provider = new Provider(
            new(.98, new(20, 50, 80, 80), [new(ignored.Id, .99), new(hidden.Id, .97), new(first.Id, .7), new(second.Id, .85)]),
            new(.95, new(180, 50, 90, 90), [new(first.Id, .2)]));
        var form = await Upload();
        form.MinSimilarity = .5;
        form.IncludeAnnotatedImage = true;
        var response = await Controller(db, provider).Identify(form, ct);
        var result = Assert.IsType<FaceIdentificationDto>(Assert.IsType<OkObjectResult>(response.Result).Value);
        Assert.Equal(1, provider.Calls);
        Assert.Equal(2, result.FaceCount);
        Assert.Equal(second.Id, Assert.Single(result.Faces[0].Matches).FaceId);
        Assert.Empty(result.Faces[1].Matches);
        using var annotated = new MemoryStream(result.AnnotatedImage!);
        var pixels = ImageCodec.Default.DecodePixels<Rgba32>(annotated);
        Assert.True(pixels[20, 75].G > 80);
        Assert.True(pixels[180, 75].G > 80);
        Assert.Empty(db.ChangeTracker.Entries());
    }

    [Fact]
    public async Task EmptyDetectionsAreSuccessAndMissingProviderIsUnavailable()
    {
        var ct = TestContext.Current.CancellationToken;
        var provider = new Provider();
        var result = await Controller(null!, provider).Identify(await Upload(), ct);
        Assert.Equal(2, provider.Calls);
        var dto = Assert.IsType<FaceIdentificationDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Empty(dto.Faces);
        Assert.Null(dto.AnnotatedImage);
        var unavailable = await Controller(null!, null).Identify(await Upload(), ct);
        Assert.Equal(503, Assert.IsType<ObjectResult>(unavailable.Result).StatusCode);
    }
}
