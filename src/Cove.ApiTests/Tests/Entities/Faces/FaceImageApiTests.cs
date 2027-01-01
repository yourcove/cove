using Cove.ApiTests.Infrastructure;
using Cove.Core.DTOs;
using Cove.Core.Interfaces;

namespace Cove.ApiTests.Tests.Entities.Faces;

public sealed class FaceImageApiTests(
    ITestOutputHelper output,
    CoveApiTestFixture fixture) : ApiTest(output, fixture)
{
    [Fact]
    [CoversEndpoint("POST", "/api/faces/identify")]
    public async Task GivenOrientedPortrait_WhenMemberIdentifiesAnUnknownFace_ThenTheUprightBoxIsReturnedWithoutSavingTheFace()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var portrait = ApiTestImages.OrientedJpeg(320, 240, orientation: 6);

        // Act
        var result = await AsUser(ApiTestUsers.Eva).IdentifyFacesAsync(portrait, includeAnnotatedImage: true, ct);
        var library = await AsUser().FindFacesAsync(cancellationToken: ct);

        // Assert
        (result.Width, result.Height).Should().Be((240, 320));
        var face = result.Faces.Should().ContainSingle().Which;
        face.BoundingBox.Should().Be(new FaceBox(60, 80, 120, 160));
        face.Matches.Should().BeEmpty();
        result.AnnotatedImage.Should().NotBeNull();
        ApiTestImages.Size(result.AnnotatedImage!).Should().Be((240, 320));
        library.TotalCount.Should().Be(0);
    }

    [Fact]
    [CoversEndpoint("POST", "/api/faces/{id:int}/image")]
    [CoversEndpoint("GET", "/api/faces/{id:int}/image")]
    [CoversEndpoint("DELETE", "/api/faces/{id:int}/image")]
    public async Task GivenFace_WhenImageIsUploadedReadAndDeleted_ThenPublicImageLifecycleIsObservable()
    {
        // Arrange
        var face = await AsUser().CreateFaceAsync(new FaceCreateDto("Image candidate", null, false, null), TestContext.Current.CancellationToken);
        var image = ApiTestImages.OnePixelPng();

        // Act
        await AsUser(ApiTestUsers.Eva).UploadFaceImageAsync(face, image, TestContext.Current.CancellationToken);
        var uploaded = await AsUser(ApiTestUsers.Eva).GetFaceImageAsync(face, TestContext.Current.CancellationToken);
        var faceWithImage = await AsUser().GetFaceByIdAsync(face.Id, TestContext.Current.CancellationToken);
        await AsUser(ApiTestUsers.Eva).DeleteFaceImageAsync(face, TestContext.Current.CancellationToken);
        var faceWithoutImage = await AsUser().GetFaceByIdAsync(face.Id, TestContext.Current.CancellationToken);
        var readAfterDelete = () => AsUser().GetFaceImageAsync(face);

        // Assert
        uploaded.MediaType.Should().Be("image/png");
        uploaded.Content.Should().Equal(image);
        faceWithImage.CoverImageUrl.Should().Contain($"/api/faces/{face.Id}/image");
        faceWithoutImage.CoverImageUrl.Should().BeNull();
        await readAfterDelete.Should().ThrowAsync<InvalidOperationException>()
            .WithMessage("*returned 404 (NotFound)*");
    }
}
