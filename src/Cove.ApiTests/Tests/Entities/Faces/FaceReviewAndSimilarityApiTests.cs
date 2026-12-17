using System.Net;
using Cove.ApiTests.Builders;
using Cove.ApiTests.Infrastructure;
using Cove.Core.DTOs;

namespace Cove.ApiTests.Tests.Entities.Faces;

public sealed class FaceReviewAndSimilarityApiTests(
    ITestOutputHelper output,
    CoveApiTestFixture fixture) : ApiTest(output, fixture)
{
    [Fact]
    [CoversEndpoint("GET", "/api/faces/review/assignments")]
    [CoversEndpoint("POST", "/api/faces/review/performer/{performerId:int}/assignments/{findingId:int}/keep")]
    [CoversEndpoint("POST", "/api/faces/{id:int}/assignments/{findingId:int}/move")]
    [CoversEndpoint("GET", "/api/faces/review/performer/{performerId:int}/held")]
    [CoversEndpoint("POST", "/api/faces/{id:int}/review/performer/{performerId:int}/merge-held/{mainFaceId:int}")]
    public async Task AssignmentReview_WithoutEvidenceProvider_BlocksReadsAndDecisions()
    {
        var ct = TestContext.Current.CancellationToken;
        var client = AsUser();
        var performer = await client.CreatePerformerAsync(new PerformerBuilder().Build(), ct);
        var face = await client.CreateFaceAsync(new FaceCreateDto("Linked face", performer.Id, false, null), ct);

        (await client.SendStatusAsync(HttpMethod.Get, $"/api/faces/review/performer/{performer.Id}/held", null, ct))
            .Should().Be(HttpStatusCode.Forbidden);
        (await client.SendStatusAsync(HttpMethod.Post, $"/api/faces/{face.Id}/review/performer/{performer.Id}/merge-held/1", null, ct))
            .Should().Be(HttpStatusCode.Forbidden);
        (await client.SendStatusAsync(HttpMethod.Get, "/api/faces/review/assignments", null, ct))
            .Should().Be(HttpStatusCode.Forbidden);
        (await client.SendStatusAsync(HttpMethod.Post, $"/api/faces/review/performer/{performer.Id}/assignments/1/keep", null, ct))
            .Should().Be(HttpStatusCode.Forbidden);
        (await client.SendStatusAsync(HttpMethod.Post, $"/api/faces/{face.Id}/assignments/1/move?unlink=false", null, ct))
            .Should().Be(HttpStatusCode.Forbidden);
    }

    [Fact]
    [CoversEndpoint("GET", "/api/faces/review/performer/{performerId:int}/consolidation")]
    public async Task PerformerReview_ReportsIdleWithoutAConsolidationProvider()
    {
        var ct = TestContext.Current.CancellationToken;
        var performer = await AsUser().CreatePerformerAsync(new PerformerBuilder().Build(), ct);
        (await AsUser().GetFaceConsolidationAsync(performer.Id, ct)).State.Should().Be("idle");
    }

    [Fact]
    [CoversEndpoint("GET", "/api/faces/review/unlinked")]
    public async Task GivenMixedFaceStates_WhenUnlinkedReviewIsRead_ThenOnlyReviewableFacesAreReturned()
    {
        // Arrange
        var performer = await AsUser().CreatePerformerAsync(new PerformerBuilder().Build(), TestContext.Current.CancellationToken);
        var eligible = await AsUser().CreateFaceAsync(new FaceCreateDto("Review candidate", null, false, null), TestContext.Current.CancellationToken);
        var linked = await AsUser().CreateFaceAsync(new FaceCreateDto("Linked candidate", performer.Id, false, null), TestContext.Current.CancellationToken);
        var ignored = await AsUser().CreateFaceAsync(new FaceCreateDto("Ignored candidate", null, true, null), TestContext.Current.CancellationToken);
        var merged = await AsUser().CreateFaceAsync(new FaceCreateDto("Merged candidate", null, false, null), TestContext.Current.CancellationToken);
        var mergeTarget = await AsUser().CreateFaceAsync(new FaceCreateDto("Merge survivor", null, false, null), TestContext.Current.CancellationToken);
        await AsUser().MergeFaceIntoAsync(merged.Id, mergeTarget.Id, TestContext.Current.CancellationToken);

        // Act
        var review = await AsUser(ApiTestUsers.Eva).GetUnlinkedFaceReviewAsync(take: 100, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        review.Select(face => face.Id).Should().BeEquivalentTo([eligible.Id, mergeTarget.Id]);
        review.Should().OnlyContain(face =>
            face.PerformerId == null
            && !face.Ignored
            && face.MergedIntoFaceId == null);
        review.Should().NotContain(face => face.Id == linked.Id || face.Id == ignored.Id || face.Id == merged.Id);
    }

    [Fact]
    [CoversEndpoint("GET", "/api/faces/review/performer/{performerId:int}")]
    public async Task PerformerReview_DeduplicatesVisualCandidatesAcrossLinkedFacesAndKeepsRejections()
    {
        var ct = TestContext.Current.CancellationToken;
        var performer = await AsUser().CreatePerformerAsync(new PerformerBuilder().Build(), ct);
        var first = await AsUser().CreateFaceAsync(new FaceCreateDto("First", performer.Id, false, null), ct);
        var second = await AsUser().CreateFaceAsync(new FaceCreateDto("Second", performer.Id, false, null), ct);
        var candidate = await AsUser().CreateFaceAsync(new FaceCreateDto("Candidate", null, false, null), ct);
        var ignored = await AsUser().CreateFaceAsync(new FaceCreateDto("Ignored", null, true, null), ct);
        foreach (var face in new[] { first, second, candidate, ignored })
            await AsDbUser().CreateFaceEmbeddingAsync(face.Id, [1f, 0.1f, 0f], "face.review.v1", ct);

        var visual = await AsUser().GetPerformerFaceReviewAsync(performer.Id, "visual", ct);
        visual.Items.Select(row => row.Face.Id).Should().Equal(candidate.Id);
        visual.Items[0].Distance.Should().NotBeNull();
        await AsUser().BatchLinkFacesAsync(new FaceBatchLinkDto(performer.Id, [], [candidate.Id]), ct);
        (await AsUser().GetPerformerFaceReviewAsync(performer.Id, "visual", ct)).Items.Should().BeEmpty();
        var rejected = await AsUser().GetPerformerFaceReviewAsync(performer.Id, "rejected", ct);
        rejected.Items.Select(row => row.Face.Id).Should().Equal(candidate.Id);
    }

    [Fact]
    [CoversEndpoint("GET", "/api/faces/{id:int}/similar")]
    public async Task GivenFaceEmbeddings_WhenSimilarFacesAreRead_ThenVisibleMatchesAreRankedAndFiltered()
    {
        // Arrange
        const string kindFamily = "face.api-test.v1";
        var source = await AsUser().CreateFaceAsync(new FaceCreateDto("Similarity source", null, false, null), TestContext.Current.CancellationToken);
        var nearest = await AsUser().CreateFaceAsync(new FaceCreateDto("Selected nearest", null, false, null), TestContext.Current.CancellationToken);
        var farther = await AsUser().CreateFaceAsync(new FaceCreateDto("Selected farther", null, false, null), TestContext.Current.CancellationToken);
        var hiddenByQuery = await AsUser().CreateFaceAsync(new FaceCreateDto("Hidden candidate", null, false, null), TestContext.Current.CancellationToken);
        var mergedCandidate = await AsUser().CreateFaceAsync(new FaceCreateDto("Selected merged", null, false, null), TestContext.Current.CancellationToken);
        var mergeTarget = await AsUser().CreateFaceAsync(new FaceCreateDto("Merged survivor", null, false, null), TestContext.Current.CancellationToken);
        var hostImage = await AsUser().CreateImageAsync($"Similarity host {Guid.NewGuid():N}", TestContext.Current.CancellationToken);
        var nearestDetection = await AsUser().CreateImageFaceDetectionAsync(hostImage, nearest, TestContext.Current.CancellationToken);
        await AsUser().MergeFaceIntoAsync(mergedCandidate.Id, mergeTarget.Id, TestContext.Current.CancellationToken);

        await AsDbUser().CreateFaceEmbeddingAsync(source.Id, [1f, 0f, 0f], kindFamily, TestContext.Current.CancellationToken);
        await AsDbUser().CreateFaceEmbeddingAsync(nearest.Id, [0.99f, 0.01f, 0f], kindFamily, TestContext.Current.CancellationToken);
        await AsDbUser().CreateFaceEmbeddingAsync(farther.Id, [0.8f, 0.2f, 0f], kindFamily, TestContext.Current.CancellationToken);
        await AsDbUser().CreateFaceEmbeddingAsync(hiddenByQuery.Id, [0.9f, 0.1f, 0f], kindFamily, TestContext.Current.CancellationToken);
        await AsDbUser().CreateFaceEmbeddingAsync(mergedCandidate.Id, [0.999f, 0.001f, 0f], kindFamily, TestContext.Current.CancellationToken);

        // Act
        var similar = await AsUser(ApiTestUsers.Eva).GetSimilarFacesAsync(source.Id, kindFamily, query: "Selected", perPage: 10, candidateCount: 10, cancellationToken: TestContext.Current.CancellationToken);

        // Assert
        similar.TotalCount.Should().Be(2);
        similar.Items.Select(face => face.Id).Should().Equal(nearest.Id, farther.Id);
        similar.Items[0].Distance.Should().BeLessThan(similar.Items[1].Distance);
        similar.Items[0].CoverImageUrl.Should().Contain($"/api/stream/detection/{nearestDetection.Id}/crop");
        similar.Items.Should().NotContain(face => face.Id == hiddenByQuery.Id || face.Id == mergedCandidate.Id);
    }
}
