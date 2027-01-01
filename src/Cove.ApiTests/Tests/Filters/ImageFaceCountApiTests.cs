using System.Net;
using Cove.ApiTests.Infrastructure;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Enums;
using Cove.Core.Interfaces;

namespace Cove.ApiTests.Tests.Filters;

public sealed class ImageFaceCountApiTests(
    ITestOutputHelper output,
    CoveApiTestFixture fixture) : ApiTest(output, fixture)
{
    [Fact]
    [CoversEndpoint("POST", "/api/images/find")]
    public async Task GivenImagesWithFaces_WhenFilteredAndSortedByFaceCount_ThenEachDifferentUnmergedFaceCountsOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var (none, one, two, three) = await CreateImagesWithFacesAsync(ct);
        int[] all = [none, one, two, three];

        // The filter agrees with the faces that the image page lists.
        foreach (var (image, count) in new[] { (none, 0), (one, 1), (two, 2), (three, 3) })
        {
            var dto = await AsUser().GetImageByIdAsync(image, ct);
            (await AsUser().GetImageFacesAsync(dto, ct)).Should().HaveCount(count);
        }

        var cases = new (CriterionModifier Modifier, int Value, int? Value2, int[] Expected)[]
        {
            (CriterionModifier.Equals, 0, null, [none]),
            (CriterionModifier.Equals, 1, null, [one]),
            (CriterionModifier.Equals, -1, null, []),
            (CriterionModifier.NotEquals, 0, null, [one, two, three]),
            (CriterionModifier.NotEquals, 2, null, [none, one, three]),
            (CriterionModifier.GreaterThan, 0, null, [one, two, three]),
            (CriterionModifier.GreaterThan, 1, null, [two, three]),
            (CriterionModifier.GreaterThan, -1, null, all),
            (CriterionModifier.LessThan, 0, null, []),
            (CriterionModifier.LessThan, 1, null, [none]),
            (CriterionModifier.LessThan, 3, null, [none, one, two]),
            (CriterionModifier.Between, 0, 1, [none, one]),
            (CriterionModifier.Between, 2, 3, [two, three]),
            (CriterionModifier.NotBetween, 0, 1, [two, three]),
            (CriterionModifier.NotBetween, 1, 2, [none, three]),
        };
        foreach (var (modifier, value, value2, expected) in cases)
        {
            var criterion = new IntCriterion { Modifier = modifier, Value = value, Value2 = value2 };
            (await FindIdsAsync(AsUser(), all, criterion, new FindFilter { PerPage = 50 }))
                .Should().BeEquivalentTo(expected, $"{modifier} {value} {value2}");
        }

        (await FindIdsAsync(AsUser(), all, null, new FindFilter { PerPage = 50, Sort = "face_count", Direction = SortDirection.Desc }))
            .Should().Equal(three, two, one, none);
        (await FindIdsAsync(AsUser(), all, null, new FindFilter { PerPage = 50, Sort = "face_count", Direction = SortDirection.Asc }))
            .Should().Equal(none, one, two, three);
        // Together with a rating sort, so the count is joined next to another table.
        (await FindIdsAsync(AsUser(), all, null, new FindFilter
        {
            PerPage = 50,
            Sorts = [new SortClause("rating", SortDirection.Desc), new SortClause("face_count", SortDirection.Desc)],
        })).Should().Equal(three, two, one, none);
    }

    [Fact]
    [CoversEndpoint("POST", "/api/images/find")]
    public async Task GivenACallerWithoutFaceAccess_WhenUsingFaceCount_ThenTheFilterIsRejectedAndTheSortRevealsNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var (none, one, two, three) = await CreateImagesWithFacesAsync(ct);
        var owner = AsUser();
        var suffix = Guid.NewGuid().ToString("N");
        var roleName = $"Image reader without faces {suffix}";
        await owner.CreateRoleAsync(new CreateRoleRequest(roleName, "Reads images but not faces.", [Permissions.ImagesRead]), ct);
        var username = $"image-reader-{suffix}";
        const string password = "Image reader password 123!";
        await owner.CreateUserAsync(new CreateUserRequest(username, password, Roles: [roleName]), ct);
        using var reader = await owner.CreateAuthSessionAsync(username, password, ct);

        (await reader.Client.SendStatusAsync(HttpMethod.Post, "/api/images/find", new FilteredQueryRequest<ImageFilter>
        {
            ObjectFilter = new ImageFilter { FaceCountCriterion = new IntCriterion { Modifier = CriterionModifier.Equals, Value = 0 } },
        }, ct)).Should().Be(HttpStatusCode.Forbidden);

        // The images are created out of face-count order, so the plain id order differs from it.
        int[] all = [none, one, two, three];
        (await FindIdsAsync(reader.Client, all, null, new FindFilter { PerPage = 50, Sort = "face_count", Direction = SortDirection.Desc }))
            .Should().Equal(all.OrderDescending());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [CoversEndpoint("POST", "/api/images/find")]
    public async Task GivenAContentRestrictedReader_WhenUsingFaceCount_ThenOnlyVisibleImagesAndPermittedCountsAreUsed(bool canReadFaces)
    {
        var ct = TestContext.Current.CancellationToken;
        var (none, one, two, three) = await CreateImagesWithFacesAsync(ct);
        int[] all = [none, one, two, three];
        var owner = AsUser();
        var suffix = Guid.NewGuid().ToString("N");
        var hiddenTag = await owner.CreateTagAsync($"Face count hidden tag {suffix}", ct);
        await owner.UpdateImageAsync(two, new { tagIds = new[] { hiddenTag.Id } }, ct);
        var roleName = $"Restricted image reader {suffix}";
        var role = await owner.CreateRoleAsync(new CreateRoleRequest(roleName, "Reads images except one tag.",
            canReadFaces ? [Permissions.ImagesRead, Permissions.FacesRead] : [Permissions.ImagesRead]), ct);
        await owner.CreateContentRuleAsync(new CreateContentRuleRequest(
            role.Id, EntityKinds.Image, "deny", "tag", $"{{\"tagId\":{hiddenTag.Id}}}", "read"), ct);
        var username = $"restricted-reader-{suffix}";
        const string password = "Restricted reader password 123!";
        await owner.CreateUserAsync(new CreateUserRequest(username, password, Roles: [roleName]), ct);
        using var reader = await owner.CreateAuthSessionAsync(username, password, ct);

        // A content rule can lift the query filters from the whole query, so the sort checks the permission itself.
        int[] visible = [none, one, three];
        (await FindIdsAsync(reader.Client, all, null, new FindFilter { PerPage = 50, Sort = "face_count", Direction = SortDirection.Desc }))
            .Should().Equal(canReadFaces ? [three, one, none] : visible.OrderDescending());

        if (canReadFaces)
        {
            (await FindIdsAsync(reader.Client, all, new IntCriterion { Modifier = CriterionModifier.GreaterThan, Value = 1 }, new FindFilter { PerPage = 50 }))
                .Should().Equal(three);
            (await FindIdsAsync(reader.Client, all, new IntCriterion { Modifier = CriterionModifier.Equals, Value = 0 }, new FindFilter { PerPage = 50 }))
                .Should().Equal(none);
        }
    }

    private async Task<(int None, int One, int Two, int Three)> CreateImagesWithFacesAsync(CancellationToken ct)
    {
        var two = await CreateImageAsync("two");
        var none = await CreateImageAsync("none");
        var three = await CreateImageAsync("three");
        var one = await CreateImageAsync("one");
        var faces = new List<int>();
        for (var index = 0; index < 4; index++)
            faces.Add((await AsUser().CreateFaceAsync(new FaceCreateDto($"Face {index}", null, false, null), ct)).Id);
        var merged = faces[3];

        await AddAsync(one, faces[0]);
        // The same face detected twice, and a face merged into another, do not add to the count.
        await AddAsync(one, faces[0], "second-source");
        await AddAsync(one, merged);
        await AddAsync(two, faces[0]);
        await AddAsync(two, faces[1]);
        await AddAsync(three, faces[0]);
        await AddAsync(three, faces[1]);
        await AddAsync(three, faces[2]);
        await AsDbUser().SetFaceMergedIntoAsync(merged, faces[1], ct);
        // A video whose id equals an image's must not add to that image's count; host ids repeat between types.
        await AsDbUser().CreateFaceAppearanceAsync(faces[2], FaceAppearanceHostType.Video, none, 1, 1, 1, 0, 1, 0.9f, cancellationToken: ct);
        return (none, one, two, three);

        async Task<int> CreateImageAsync(string name)
            => (await AsUser().CreateImageAsync($"Face count {name} {Guid.NewGuid():N}", ct)).Id;

        Task AddAsync(int image, int face, string source = "api-test")
            => AsDbUser().CreateFaceAppearanceAsync(face, FaceAppearanceHostType.Image, image, 1, 1, 0, null, null, 0.9f, source, cancellationToken: ct);
    }

    private static async Task<int[]> FindIdsAsync(CoveClient client, int[] ids, IntCriterion? criterion, FindFilter findFilter)
        => [.. (await client.FindImagesAsync(new FilteredQueryRequest<ImageFilter>
        {
            ObjectFilter = new ImageFilter { Ids = [.. ids], FaceCountCriterion = criterion },
            FindFilter = findFilter,
        }, TestContext.Current.CancellationToken)).Items.Select(image => image.Id)];
}
