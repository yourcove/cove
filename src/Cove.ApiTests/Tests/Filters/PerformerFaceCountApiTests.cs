using System.Net;
using Cove.ApiTests.Builders;
using Cove.ApiTests.Infrastructure;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Enums;
using Cove.Core.Interfaces;

namespace Cove.ApiTests.Tests.Filters;

public sealed class PerformerFaceCountApiTests(
    ITestOutputHelper output,
    CoveApiTestFixture fixture) : ApiTest(output, fixture)
{
    [Fact]
    [CoversEndpoint("POST", "/api/performers/find")]
    public async Task GivenPerformersWithFaces_WhenFilteredAndSortedByFaceCount_ThenEachLinkedUnmergedFaceCountsOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        var (none, one, two, three) = await CreatePerformersWithFacesAsync(ct);
        int[] all = [none, one, two, three];

        // The filter agrees with the count and the Faces tab of the performer page.
        foreach (var (performer, count) in new[] { (none, 0), (one, 1), (two, 2), (three, 3) })
        {
            (await AsUser().GetPerformerByIdAsync(performer, ct)).FaceCount.Should().Be(count);
            (await AsUser().GetPerformerFacesAsync(performer, ct)).Should().HaveCount(count);
        }

        var cases = new (CriterionModifier Modifier, int Value, int? Value2, int[] Expected)[]
        {
            (CriterionModifier.Equals, 0, null, [none]),
            (CriterionModifier.Equals, 1, null, [one]),
            (CriterionModifier.Equals, -1, null, []),
            (CriterionModifier.NotEquals, 0, null, [one, two, three]),
            (CriterionModifier.NotEquals, 2, null, [none, one, three]),
            (CriterionModifier.NotEquals, -1, null, all),
            (CriterionModifier.GreaterThan, 0, null, [one, two, three]),
            (CriterionModifier.GreaterThan, 1, null, [two, three]),
            (CriterionModifier.GreaterThan, -1, null, all),
            (CriterionModifier.LessThan, 0, null, []),
            (CriterionModifier.LessThan, 1, null, [none]),
            (CriterionModifier.LessThan, 3, null, [none, one, two]),
            (CriterionModifier.LessThan, -1, null, []),
            (CriterionModifier.Between, 0, 0, [none]),
            (CriterionModifier.Between, 0, 1, [none, one]),
            (CriterionModifier.Between, 2, 3, [two, three]),
            (CriterionModifier.Between, -2, 1, [none, one]),
            (CriterionModifier.Between, -2, -1, []),
            (CriterionModifier.Between, 3, 1, []),
            (CriterionModifier.NotBetween, 0, 1, [two, three]),
            (CriterionModifier.NotBetween, 1, 2, [none, three]),
            (CriterionModifier.NotBetween, -2, 0, [one, two, three]),
            (CriterionModifier.NotBetween, -2, -1, all),
            (CriterionModifier.NotBetween, 3, 1, all),
        };
        foreach (var (modifier, value, value2, expected) in cases)
        {
            var criterion = new IntCriterion { Modifier = modifier, Value = value, Value2 = value2 };
            (await FindIdsAsync(AsUser(), all, criterion, new FindFilter { PerPage = 50 }))
                .Should().BeEquivalentTo(expected, $"{modifier} {value} {value2}");
        }
    }

    [Fact]
    [CoversEndpoint("POST", "/api/performers/find")]
    public async Task GivenPerformersWithFaces_WhenSortedByFaceCount_ThenTiesFollowTheIdInTheSameDirection()
    {
        var ct = TestContext.Current.CancellationToken;
        var (none, one, two, three) = await CreatePerformersWithFacesAsync(ct);
        var alsoNone = await CreatePerformerAsync("also none", ct);
        int[] all = [none, one, two, three, alsoNone];

        (await FindIdsAsync(AsUser(), all, null, new FindFilter { PerPage = 50, Sort = "face_count", Direction = SortDirection.Desc }))
            .Should().Equal(three, two, one, alsoNone, none);
        (await FindIdsAsync(AsUser(), all, null, new FindFilter { PerPage = 50, Sort = "face_count", Direction = SortDirection.Asc }))
            .Should().Equal(none, alsoNone, one, two, three);
        // Together with a rating sort, so the count is joined next to another table.
        (await FindIdsAsync(AsUser(), all, null, new FindFilter
        {
            PerPage = 50,
            Sorts = [new SortClause("rating", SortDirection.Desc), new SortClause("face_count", SortDirection.Desc)],
        })).Should().Equal(three, two, one, alsoNone, none);
        // The count comes first and the name decides the tie, against the id order.
        (await FindIdsAsync(AsUser(), all, null, new FindFilter
        {
            PerPage = 50,
            Sorts = [new SortClause("face_count", SortDirection.Asc), new SortClause("name", SortDirection.Asc)],
        })).Should().Equal(alsoNone, none, one, two, three);
    }

    [Fact]
    [CoversEndpoint("POST", "/api/faces/find")]
    public async Task GivenPerformersWithFaces_WhenFacesAreFilteredByRelatedPerformers_ThenTheFaceCountApplies()
    {
        var ct = TestContext.Current.CancellationToken;
        var (_, one, two, three) = await CreatePerformersWithFacesAsync(ct);

        var found = await AsUser().FindFacesAsync(new FilteredQueryRequest<FaceFilter>
        {
            ObjectFilter = new FaceFilter
            {
                PerformerFilterCriterion = new RelatedFilterCriterion<PerformerFilter>
                {
                    ObjectFilter = new PerformerFilter { FaceCountCriterion = new IntCriterion { Modifier = CriterionModifier.GreaterThan, Value = 1 } },
                },
            },
            FindFilter = new FindFilter { PerPage = 50 },
        }, ct);

        var performerIds = found.Items.Select(face => face.PerformerId).ToArray();
        performerIds.Should().Contain(two).And.Contain(three).And.NotContain(one);
    }

    [Fact]
    [CoversEndpoint("POST", "/api/performers/find")]
    public async Task GivenACallerWithoutFaceAccess_WhenUsingFaceCount_ThenTheFilterIsRejectedAndTheSortRevealsNothing()
    {
        var ct = TestContext.Current.CancellationToken;
        var (none, one, two, three) = await CreatePerformersWithFacesAsync(ct);
        var owner = AsUser();
        var suffix = Guid.NewGuid().ToString("N");
        var roleName = $"Performer reader without faces {suffix}";
        await owner.CreateRoleAsync(new CreateRoleRequest(roleName, "Reads performers and videos but not faces.",
            [Permissions.PerformersRead, Permissions.VideosRead]), ct);
        using var reader = await CreateReaderAsync(roleName, suffix, ct);
        var criterion = new IntCriterion { Modifier = CriterionModifier.Equals, Value = 0 };

        (await reader.Client.SendStatusAsync(HttpMethod.Post, "/api/performers/find", new FilteredQueryRequest<PerformerFilter>
        {
            ObjectFilter = new PerformerFilter { FaceCountCriterion = criterion },
        }, ct)).Should().Be(HttpStatusCode.Forbidden);
        // Neither a condition inside a filter expression nor a filter on related performers is a way around it.
        (await reader.Client.SendStatusAsync(HttpMethod.Post, "/api/performers/find", new FilteredQueryRequest<PerformerFilter>
        {
            FilterExpression = new FilterExpression<PerformerFilter>
            {
                Operator = FilterExpressionOperator.Not,
                Children = [new FilterExpressionNode<PerformerFilter> { Filter = new PerformerFilter { FaceCountCriterion = criterion } }],
            },
        }, ct)).Should().Be(HttpStatusCode.Forbidden);
        (await reader.Client.SendStatusAsync(HttpMethod.Post, "/api/videos/find", new FilteredQueryRequest<VideoFilter>
        {
            ObjectFilter = new VideoFilter
            {
                PerformerFilterCriterion = new RelatedFilterCriterion<PerformerFilter>
                {
                    ObjectFilter = new PerformerFilter { FaceCountCriterion = criterion },
                },
            },
        }, ct)).Should().Be(HttpStatusCode.Forbidden);

        // The performers are created out of face-count order, so the plain id order differs from it.
        int[] all = [none, one, two, three];
        (await FindIdsAsync(reader.Client, all, null, new FindFilter { PerPage = 50, Sort = "face_count", Direction = SortDirection.Desc }))
            .Should().Equal(all.OrderDescending());
        // In a combined sort the count is skipped too: the name decides, not the number of faces.
        (await FindIdsAsync(reader.Client, all, null, new FindFilter
        {
            PerPage = 50,
            Sorts = [new SortClause("face_count", SortDirection.Desc), new SortClause("name", SortDirection.Asc)],
        })).Should().Equal(none, one, three, two);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [CoversEndpoint("POST", "/api/performers/find")]
    public async Task GivenAContentRestrictedReader_WhenUsingFaceCount_ThenOnlyVisiblePerformersAndPermittedCountsAreUsed(bool canReadFaces)
    {
        var ct = TestContext.Current.CancellationToken;
        var (none, one, two, three) = await CreatePerformersWithFacesAsync(ct);
        int[] all = [none, one, two, three];
        var owner = AsUser();
        var suffix = Guid.NewGuid().ToString("N");
        var hiddenTag = await owner.CreateTagAsync($"Face count hidden tag {suffix}", ct);
        await owner.UpdatePerformerAsync(two, new { tagIds = new[] { hiddenTag.Id } }, ct);
        var roleName = $"Restricted performer reader {suffix}";
        var role = await owner.CreateRoleAsync(new CreateRoleRequest(roleName, "Reads performers except one tag.",
            canReadFaces ? [Permissions.PerformersRead, Permissions.FacesRead] : [Permissions.PerformersRead]), ct);
        await owner.CreateContentRuleAsync(new CreateContentRuleRequest(
            role.Id, EntityKinds.Performer, "deny", "tag", $"{{\"tagId\":{hiddenTag.Id}}}", "read"), ct);
        using var reader = await CreateReaderAsync(roleName, suffix, ct);

        // A content rule can lift the query filters from the whole query, so the sort checks the permission itself.
        int[] visible = [none, one, three];
        (await FindIdsAsync(reader.Client, all, null, new FindFilter { PerPage = 50, Sort = "face_count", Direction = SortDirection.Desc }))
            .Should().Equal(canReadFaces ? [three, one, none] : visible.OrderDescending());
        // The same goes for a combined sort: without the permission only the name decides.
        (await FindIdsAsync(reader.Client, all, null, new FindFilter
        {
            PerPage = 50,
            Sorts = [new SortClause("face_count", SortDirection.Desc), new SortClause("name", SortDirection.Asc)],
        })).Should().Equal(canReadFaces ? [three, one, none] : visible);

        if (canReadFaces)
        {
            (await FindIdsAsync(reader.Client, all, new IntCriterion { Modifier = CriterionModifier.GreaterThan, Value = 1 }, new FindFilter { PerPage = 50 }))
                .Should().Equal(three);
            (await FindIdsAsync(reader.Client, all, new IntCriterion { Modifier = CriterionModifier.Equals, Value = 0 }, new FindFilter { PerPage = 50 }))
                .Should().Equal(none);
        }
    }

    private async Task<(int None, int One, int Two, int Three)> CreatePerformersWithFacesAsync(CancellationToken ct)
    {
        var two = await CreatePerformerAsync("two", ct);
        var none = await CreatePerformerAsync("none", ct);
        var three = await CreatePerformerAsync("three", ct);
        var one = await CreatePerformerAsync("one", ct);

        var target = await CreateFaceAsync(one);
        await CreateFaceAsync(two);
        await CreateFaceAsync(two);
        await CreateFaceAsync(three);
        await CreateFaceAsync(three);
        // An ignored face is on the Faces tab, so it counts.
        await CreateFaceAsync(three, ignored: true);
        // A merged face keeps its performer but does not count.
        await AsDbUser().SetFaceMergedIntoAsync(await CreateFaceAsync(one), target, ct);
        await AsDbUser().SetFaceMergedIntoAsync(await CreateFaceAsync(none), target, ct);
        // A face that is only suggested to be the performer does not count.
        await AsDbUser().MaterializeFaceTopSuggestionAsync(await CreateFaceAsync(null), none, "Suggested performer", 0.9f, ct);
        return (none, one, two, three);

        async Task<int> CreateFaceAsync(int? performerId, bool ignored = false)
            => (await AsUser().CreateFaceAsync(new FaceCreateDto($"Face {Guid.NewGuid():N}", performerId, ignored, null), ct)).Id;
    }

    private async Task<int> CreatePerformerAsync(string name, CancellationToken ct)
        => (await AsUser().CreatePerformerAsync(new PerformerBuilder().WithName($"{name} {Guid.NewGuid():N}").Build(), ct)).Id;

    private async Task<CoveAuthSession> CreateReaderAsync(string roleName, string suffix, CancellationToken ct)
    {
        var username = $"performer-reader-{suffix}";
        const string password = "Performer reader password 123!";
        await AsUser().CreateUserAsync(new CreateUserRequest(username, password, Roles: [roleName]), ct);
        return await AsUser().CreateAuthSessionAsync(username, password, ct);
    }

    private static async Task<int[]> FindIdsAsync(CoveClient client, int[] ids, IntCriterion? criterion, FindFilter findFilter)
        => [.. (await client.FindPerformersAsync(new FilteredQueryRequest<PerformerFilter>
        {
            ObjectFilter = new PerformerFilter { FaceCountCriterion = criterion },
            FindFilter = findFilter,
        }, TestContext.Current.CancellationToken)).Items.Select(performer => performer.Id).Where(ids.Contains)];
}
