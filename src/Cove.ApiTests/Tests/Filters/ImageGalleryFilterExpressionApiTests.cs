using System.Net;
using Cove.ApiTests.Builders;
using Cove.ApiTests.Infrastructure;
using Cove.Core.DTOs;
using Cove.Core.Interfaces;

namespace Cove.ApiTests.Tests.Filters;

public sealed class ImageGalleryFilterExpressionApiTests(
    ITestOutputHelper output,
    CoveApiTestFixture fixture) : ApiTest(output, fixture)
{
    [Fact]
    public async Task GivenACombinedFilter_WhenFindingImagesAndGalleries_ThenEveryEndpointAppliesIt()
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = AsUser();
        var suffix = Guid.NewGuid().ToString("N");
        var imageIds = new List<int>();
        var galleryIds = new List<int>();
        foreach (var name in new[] { "alpha", "beta", "gamma" })
        {
            imageIds.Add((await owner.CreateImageAsync(new ImageBuilder().WithTitle($"{name} {suffix}").Build(), ct)).Id);
            galleryIds.Add((await owner.CreateGalleryAsync(new GalleryBuilder().WithTitle($"{name} {suffix}").Build(), ct)).Id);
        }
        static StringCriterion Title(string value) => new() { Value = value, Modifier = CriterionModifier.Includes };
        var images = new FilteredQueryRequest<ImageFilter>
        {
            ObjectFilter = new ImageFilter { TitleCriterion = Title(suffix) },
            FilterExpression = new FilterExpression<ImageFilter>
            {
                Operator = FilterExpressionOperator.Or,
                Children = [new() { Filter = new ImageFilter { TitleCriterion = Title("alpha") } }, new() { Filter = new ImageFilter { TitleCriterion = Title("beta") } }],
            },
        };
        var galleries = new FilteredQueryRequest<GalleryFilter>
        {
            ObjectFilter = new GalleryFilter { TitleCriterion = Title(suffix) },
            FilterExpression = new FilterExpression<GalleryFilter>
            {
                Operator = FilterExpressionOperator.Or,
                Children = [new() { Filter = new GalleryFilter { TitleCriterion = Title("alpha") } }, new() { Filter = new GalleryFilter { TitleCriterion = Title("beta") } }],
            },
        };

        (await owner.FindImagesAsync(images, ct)).Items.Select(image => image.Id).Should().BeEquivalentTo(imageIds.Take(2));
        (await owner.FindImageIdsAsync(images, ct)).Ids.Should().BeEquivalentTo(imageIds.Take(2));
        (await owner.AggregateImagesAsync(images, ct)).Count.Should().Be(2);
        (await owner.FindGalleriesAsync(galleries, ct)).Items.Select(gallery => gallery.Id).Should().BeEquivalentTo(galleryIds.Take(2));
        (await owner.AggregateGalleriesAsync(galleries, ct)).Count.Should().Be(2);
    }

    [Theory]
    [InlineData("/api/images/find")]
    [InlineData("/api/images/find-ids")]
    [InlineData("/api/images/aggregate")]
    [InlineData("/api/galleries/find")]
    [InlineData("/api/galleries/aggregate")]
    public async Task GivenAnInvalidCombinedFilter_WhenRequested_ThenItIsRefused(string path)
        => await AsUser().AssertResponseAsync(HttpMethod.Post, path, HttpStatusCode.BadRequest,
            new { filterExpression = new { @operator = "NOT", children = Array.Empty<object>() } }, TestContext.Current.CancellationToken);
}
