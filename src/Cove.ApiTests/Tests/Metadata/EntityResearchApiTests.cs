using Cove.ApiTests.Builders;
using Cove.ApiTests.Infrastructure;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Cove.Core.Interfaces;

namespace Cove.ApiTests.Tests.Metadata;

// Research for performers, studios and tags: the preview, the "not a match" rejection, the queued
// run and its stored result, which behave the same for the three types.
public sealed class EntityResearchApiTests(ITestOutputHelper output, CoveApiTestFixture fixture) : ApiTest(output, fixture)
{
    [Fact]
    [CoversEndpoint("GET", "/api/performers/{id:int}/research")]
    [CoversEndpoint("GET", "/api/performers/{id:int}/match-result")]
    [CoversEndpoint("POST", "/api/performers/{id:int}/match-rejections")]
    [CoversEndpoint("DELETE", "/api/performers/{id:int}/match-rejections")]
    [CoversEndpoint("POST", "/api/performers/research")]
    public async Task GivenPerformerWithOneRecordOfItsName_WhenResearched_ThenTheRejectionIsHonouredUntilTakenBack()
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = AsUser();
        var suffix = Guid.NewGuid().ToString("N");
        var remote = AsMetadataService().CreatePerformer(
            new MetadataServicePerformerBuilder()
                .WithId($"research-performer-{suffix}")
                .WithName($"Research performer {suffix}")
                .WithGender("FEMALE")
                .Build());
        var local = await owner.CreatePerformerAsync(new PerformerBuilder().WithName(remote.Performer.Name).Build(), ct);

        await ResearchLifecycleAsync<MetadataServerPerformerMatchDto>(
            "performers",
            EntityKinds.Performer,
            local.Id,
            remote.Endpoint,
            remote.Id,
            ids => new MetadataServerPerformerBatchTagRequestDto { Ids = ids, Sources = [remote.Endpoint.AbsoluteUri] },
            match => (match.Id, match.Confidence, match.Rejected, match.Signals),
            async () => (await owner.GetPerformerByIdAsync(local.Id, ct)).RemoteIds.Select(id => id.RemoteId).ToList());

        (await owner.GetPerformerByIdAsync(local.Id, ct)).Gender.Should().Be("Female");
    }

    [Fact]
    [CoversEndpoint("GET", "/api/studios/{id:int}/research")]
    [CoversEndpoint("GET", "/api/studios/{id:int}/match-result")]
    [CoversEndpoint("POST", "/api/studios/{id:int}/match-rejections")]
    [CoversEndpoint("DELETE", "/api/studios/{id:int}/match-rejections")]
    [CoversEndpoint("POST", "/api/studios/research")]
    public async Task GivenStudioWithOneRecordOfItsName_WhenResearched_ThenTheRejectionIsHonouredUntilTakenBack()
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = AsUser();
        var suffix = Guid.NewGuid().ToString("N");
        var remote = AsMetadataService().CreateStudio(new MetadataServiceRemoteStudio(
            $"research-studio-{suffix}", $"Research studio {suffix}", [], [$"https://studio-{suffix}.example/"]));
        var local = await owner.CreateStudioAsync(new StudioBuilder().WithName(remote.Studio.Name).Build(), ct);

        await ResearchLifecycleAsync<MetadataServerStudioMatchDto>(
            "studios",
            EntityKinds.Studio,
            local.Id,
            remote.Endpoint,
            remote.Id,
            ids => new MetadataServerStudioBatchTagRequestDto { Ids = ids, Sources = [remote.Endpoint.AbsoluteUri] },
            match => (match.Id, match.Confidence, match.Rejected, match.Signals),
            async () => (await owner.GetStudioByIdAsync(local.Id, ct)).RemoteIds.Select(id => id.RemoteId).ToList());

        (await owner.GetStudioByIdAsync(local.Id, ct)).Urls.Should().Contain($"https://studio-{suffix}.example/");
    }

    [Fact]
    [CoversEndpoint("GET", "/api/tags/{id:int}/research")]
    [CoversEndpoint("GET", "/api/tags/{id:int}/match-result")]
    [CoversEndpoint("POST", "/api/tags/{id:int}/match-rejections")]
    [CoversEndpoint("DELETE", "/api/tags/{id:int}/match-rejections")]
    [CoversEndpoint("POST", "/api/tags/research")]
    public async Task GivenTagWithOneRecordOfItsName_WhenResearched_ThenTheRejectionIsHonouredUntilTakenBack()
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = AsUser();
        var suffix = Guid.NewGuid().ToString("N");
        var remote = AsMetadataService().CreateTag(new MetadataServiceRemoteTag(
            $"research-tag-{suffix}", $"Research tag {suffix}", $"Remote description {suffix}", []));
        var local = await owner.CreateTagAsync(new TagBuilder().WithName(remote.Tag.Name).Build(), ct);

        await ResearchLifecycleAsync<MetadataServerTagMatchDto>(
            "tags",
            EntityKinds.Tag,
            local.Id,
            remote.Endpoint,
            remote.Id,
            ids => new MetadataServerTagBatchTagRequestDto { Ids = ids, Sources = [remote.Endpoint.AbsoluteUri] },
            match => (match.Id, match.Confidence, match.Rejected, match.Signals),
            async () => (await owner.GetTagByIdAsync(local.Id, ct)).RemoteIds.Select(id => id.RemoteId).ToList());

        (await owner.GetTagByIdAsync(local.Id, ct)).Description.Should().Be($"Remote description {suffix}");
    }

    // Preview, reject, run, take the rejection back, run again; with a viewer refused every write.
    private async Task ResearchLifecycleAsync<TMatch>(
        string plural,
        string kind,
        int id,
        Uri endpoint,
        string remoteId,
        Func<List<int>, object> request,
        Func<TMatch, (string Id, double? Confidence, bool Rejected, List<MatchSignalDto>? Signals)> read,
        Func<Task<List<string>>> linkedRemoteIds)
    {
        var ct = TestContext.Current.CancellationToken;
        var owner = AsUser();
        var suffix = Guid.NewGuid().ToString("N");
        const string password = "Research permissions 123!";
        await owner.CreateUserAsync(new CreateUserRequest($"research-viewer-{suffix}", password, Roles: [BuiltinRoles.Viewer]), ct);
        using var viewerSession = await owner.CreateAuthSessionAsync($"research-viewer-{suffix}", password, ct);
        var viewer = viewerSession.Client;

        // A viewer may look, and may not reject, restore or queue a run.
        var viewerPreview = await viewer.GetEntityResearchPreviewAsync<TMatch>(plural, id, endpoint, cancellationToken: ct);
        viewerPreview.Candidates.Should().ContainSingle();
        foreach (var write in new Func<Task>[]
                 {
                     () => viewer.RejectEntityMatchAsync(plural, id, endpoint, remoteId),
                     () => viewer.RestoreRejectedEntityMatchAsync(plural, id, endpoint, remoteId),
                     async () => _ = await viewer.StartEntityResearchAsync(plural, request([id])),
                 })
            await write.Should().ThrowAsync<InvalidOperationException>().WithMessage("*returned 403 (Forbidden)*");

        // The preview finds the one record of this name, sure enough to apply, and changes nothing.
        var preview = await owner.GetEntityResearchPreviewAsync<TMatch>(plural, id, endpoint, cancellationToken: ct);
        preview.Threshold.Should().Be(0.95);
        preview.SourceErrors.Should().BeEmpty();
        var candidate = read(preview.Candidates.Should().ContainSingle().Which);
        candidate.Id.Should().Be(remoteId);
        candidate.Rejected.Should().BeFalse();
        candidate.Confidence.Should().BeGreaterThanOrEqualTo(0.95);
        candidate.Signals.Should().Contain(signal => signal.Key == "name");
        (await linkedRemoteIds()).Should().BeEmpty();
        (await owner.GetEntityMatchResultAsync(plural, id, ct)).Should().BeNull();

        // A search for other words finds nothing, and that is not an error.
        var nothing = await owner.GetEntityResearchPreviewAsync<TMatch>(plural, id, endpoint, $"nothing named {suffix}", ct);
        nothing.Candidates.Should().BeEmpty();
        nothing.SourceErrors.Should().BeEmpty();

        // Rejected, the record scores zero and a run leaves the entity alone.
        await owner.RejectEntityMatchAsync(plural, id, endpoint, remoteId, ct);
        var rejected = read((await owner.GetEntityResearchPreviewAsync<TMatch>(plural, id, endpoint, cancellationToken: ct)).Candidates.Should().ContainSingle().Which);
        rejected.Rejected.Should().BeTrue();
        rejected.Confidence.Should().Be(0);

        var rejectedRun = await owner.StartEntityResearchAsync(plural, request([id]), ct);
        rejectedRun.ItemCount.Should().Be(1);
        var rejectedJob = await owner.WaitForTerminalJobAsync(rejectedRun.JobId, ct);
        rejectedJob.Status.Should().Be(JobStatus.Completed);
        rejectedJob.Type.Should().Be($"metadata-server:{plural}");
        (await linkedRemoteIds()).Should().BeEmpty();
        var rejectedResult = await owner.GetEntityMatchResultAsync(plural, id, ct);
        rejectedResult!.EntityType.Should().Be(kind);
        rejectedResult.EntityId.Should().Be(id);
        rejectedResult.RunId.Should().Be(rejectedRun.RunId);
        rejectedResult.Outcome.Should().Be(VideoMatchOutcomes.NoCandidates);
        rejectedResult.Candidates.Should().BeEmpty();

        // Taken back, the same run applies it and says so.
        await owner.RestoreRejectedEntityMatchAsync(plural, id, endpoint, remoteId, ct);
        var appliedRun = await owner.StartEntityResearchAsync(plural, request([id]), ct);
        (await owner.WaitForTerminalJobAsync(appliedRun.JobId, ct)).Status.Should().Be(JobStatus.Completed);
        (await linkedRemoteIds()).Should().Equal(remoteId);
        var appliedResult = await owner.GetEntityMatchResultAsync(plural, id, ct);
        appliedResult!.Outcome.Should().Be(VideoMatchOutcomes.Applied);
        appliedResult.AppliedSource.Should().Be(endpoint.AbsoluteUri);
        appliedResult.AppliedRemoteId.Should().Be(remoteId);
        appliedResult.Threshold.Should().Be(0.95);
        var stored = appliedResult.Candidates.Should().ContainSingle().Which;
        stored.Id.Should().Be(remoteId);
        stored.Confidence.Should().BeGreaterThanOrEqualTo(0.95);
        stored.Signals.Should().Contain(signal => signal.Key == "name");

        // A source that is not configured is refused, as is an entity that does not exist.
        Func<Task> unknownSource = async () => _ = await owner.GetEntityResearchPreviewAsync<TMatch>(plural, id, new Uri($"https://unknown-{suffix}.example/graphql"), cancellationToken: ct);
        await unknownSource.Should().ThrowAsync<InvalidOperationException>().WithMessage("*returned 400 (BadRequest)*");
        Func<Task> missingEntity = async () => _ = await owner.GetEntityMatchResultAsync(plural, int.MaxValue, ct);
        await missingEntity.Should().ThrowAsync<InvalidOperationException>().WithMessage("*returned 404 (NotFound)*");
    }
}
