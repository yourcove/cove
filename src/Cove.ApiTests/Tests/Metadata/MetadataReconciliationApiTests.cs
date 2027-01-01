using Cove.ApiTests.Builders;
using Cove.ApiTests.Infrastructure;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Interfaces;

namespace Cove.ApiTests.Tests.Metadata;

public sealed class MetadataReconciliationApiTests(
    ITestOutputHelper output,
    CoveApiTestFixture fixture) : ApiTest(output, fixture)
{
    [Fact]
    [CoversEndpoint("POST", "/api/metadata/identify")]
    public async Task GivenFingerprintMatchedMetadataScene_WhenIdentifyCompletes_ThenRemoteMetadataIsPersisted()
    {
        var member = AsUser(ApiTestUsers.Eva);
        var token = Guid.NewGuid().ToString("N");
        const string matchingMd5 = "aabbccddeeff00112233445566778899";
        var metadataScene = AsMetadataService().CreateScene(
            new MetadataServiceSceneBuilder()
                .WithId($"remote-{token}")
                .WithTitle($"Identified title {token}")
                .WithTag($"Identified tag {token}")
                // The fingerprint's own duration agrees with the file's: that, not a count of matching
                // fingerprints, is what makes the candidate sure enough to apply.
                .WithFingerprint("MD5", matchingMd5, duration: 1)
                .Build());
        var video = await member.CreateVideoAsync(NewVideoWithGeneratedTitle($"Unidentified title {token}"), TestContext.Current.CancellationToken);
        var control = await member.CreateVideoAsync($"Excluded title {token}", TestContext.Current.CancellationToken);
        foreach (var candidate in new[] { video, control })
        {
            for (var index = 0; index < 4; index++)
            {
                await AsDbUser().AttachVideoFileAsync(candidate.Id, duration: 1, size: 1, fingerprints: new Dictionary<string, string> { ["md5"] = matchingMd5 }, cancellationToken: TestContext.Current.CancellationToken);
            }
        }

        var jobId = await member.StartMetadataIdentifyAsync(new IdentifyOptionsDto
        {
            VideoIds = [video.Id],
            Sources = [metadataScene.Endpoint.AbsoluteUri],
            SetCoverImage = false,
            SetTags = true,
            CreateTags = true,
        }, TestContext.Current.CancellationToken);
        var job = await member.WaitForTerminalJobAsync(jobId, TestContext.Current.CancellationToken);
        var identified = await member.GetVideoByIdAsync(video.Id, TestContext.Current.CancellationToken);
        var controlAfter = await member.GetVideoByIdAsync(control.Id, TestContext.Current.CancellationToken);

        job.Type.Should().Be("identify");
        job.Status.Should().Be(JobStatus.Completed);
        job.Error.Should().BeNull();
        identified.Title.Should().Be($"Identified title {token}");
        identified.Tags.Select(tag => tag.Name).Should().Equal($"Identified tag {token}");
        var remoteId = identified.RemoteIds.Should().ContainSingle().Which;
        remoteId.Endpoint.Should().Be(metadataScene.Endpoint.AbsoluteUri);
        remoteId.RemoteId.Should().Be(metadataScene.Id);
        controlAfter.Title.Should().Be($"Excluded title {token}");
        controlAfter.Tags.Should().BeEmpty();
        controlAfter.RemoteIds.Should().BeEmpty();
    }

    [Fact]
    [CoversEndpoint("GET", "/api/videos/{id:int}/research")]
    public async Task GivenVideoWithNoFingerprints_WhenResearchIsPreviewed_ThenTheTitleFindsACandidateTooUnsureToApply()
    {
        // Arrange: nothing but the title connects the video to the scene.
        var ct = TestContext.Current.CancellationToken;
        var member = AsUser(ApiTestUsers.Eva);
        var token = Guid.NewGuid().ToString("N");
        var metadataScene = AsMetadataService().CreateScene(
            new MetadataServiceSceneBuilder()
                .WithId($"remote-{token}")
                .WithTitle($"Previewed title {token}")
                .Build());
        var video = await member.CreateVideoAsync($"Previewed title {token}", ct);

        // Act
        var preview = await member.GetVideoResearchPreviewAsync(video.Id, metadataScene, ct);
        var after = await member.GetVideoByIdAsync(video.Id, ct);

        // Assert: found by its title, capped below the default because no fingerprint backs it, and
        // nothing was applied.
        preview.Threshold.Should().Be(0.95);
        preview.SourceErrors.Should().BeEmpty();
        var candidate = preview.Candidates.Should().ContainSingle().Which;
        candidate.Id.Should().Be(metadataScene.Id);
        candidate.Confidence.Should().BeLessThanOrEqualTo(0.90);
        candidate.Signals.Should().NotBeEmpty();
        after.RemoteIds.Should().BeEmpty();
    }

    [Fact]
    [CoversEndpoint("GET", "/api/videos/{id:int}/match-result")]
    [CoversEndpoint("POST", "/api/videos/{id:int}/match-rejections")]
    [CoversEndpoint("DELETE", "/api/videos/{id:int}/match-rejections")]
    public async Task GivenCandidateMarkedNotAMatch_WhenVideoIsResearched_ThenItIsLeftAloneUntilTheRejectionIsTakenBack()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var member = AsUser(ApiTestUsers.Eva);
        var token = Guid.NewGuid().ToString("N");
        const string matchingMd5 = "99887766554433221100ffeeddccbbaa";
        var metadataScene = AsMetadataService().CreateScene(
            new MetadataServiceSceneBuilder()
                .WithId($"remote-{token}")
                .WithTitle($"Researched title {token}")
                .WithFingerprint("MD5", matchingMd5, duration: 1)
                .Build());
        var video = await member.CreateVideoAsync(NewVideoWithGeneratedTitle($"Unresearched title {token}"), ct);
        await AsDbUser().AttachVideoFileAsync(video.Id, duration: 1, size: 1, fingerprints: new Dictionary<string, string> { ["md5"] = matchingMd5 }, cancellationToken: ct);
        var options = new IdentifyOptionsDto
        {
            VideoIds = [video.Id],
            Sources = [metadataScene.Endpoint.AbsoluteUri],
            SetCoverImage = false,
        };

        // Act: reject the candidate, research, take the rejection back, research again.
        var before = await member.SearchVideoMetadataServiceAsync(video, metadataScene.Scene.Title, metadataScene, ct);
        await member.RejectVideoMatchAsync(video.Id, metadataScene, ct);
        var rejected = await member.SearchVideoMetadataServiceAsync(video, metadataScene.Scene.Title, metadataScene, ct);
        await member.WaitForTerminalJobAsync(await member.StartMetadataIdentifyAsync(options, ct), ct);
        var afterRejectedRun = await member.GetVideoByIdAsync(video.Id, ct);
        var rejectedResult = await member.GetVideoMatchResultAsync(video.Id, ct);

        await member.RestoreRejectedVideoMatchAsync(video.Id, metadataScene, ct);
        await member.WaitForTerminalJobAsync(await member.StartMetadataIdentifyAsync(options, ct), ct);
        var afterRestoredRun = await member.GetVideoByIdAsync(video.Id, ct);
        var appliedResult = await member.GetVideoMatchResultAsync(video.Id, ct);

        // Assert
        var candidate = before.Should().ContainSingle().Which;
        candidate.Rejected.Should().BeFalse();
        candidate.Confidence.Should().BeGreaterThanOrEqualTo(0.95);
        candidate.Signals.Should().Contain(signal => signal.Key == "fingerprint-duration");
        var rejectedCandidate = rejected.Should().ContainSingle().Which;
        rejectedCandidate.Rejected.Should().BeTrue();
        rejectedCandidate.Confidence.Should().Be(0);

        afterRejectedRun.Title.Should().Be($"Unresearched title {token}");
        afterRejectedRun.RemoteIds.Should().BeEmpty();
        rejectedResult.Outcome.Should().Be(VideoMatchOutcomes.NoCandidates);
        rejectedResult.Candidates.Should().BeEmpty();

        afterRestoredRun.Title.Should().Be($"Researched title {token}");
        appliedResult.Outcome.Should().Be(VideoMatchOutcomes.Applied);
        appliedResult.AppliedRemoteId.Should().Be(metadataScene.Id);
        appliedResult.Candidates.Should().ContainSingle().Which.Confidence.Should().BeGreaterThanOrEqualTo(0.95);
    }

    [Fact]
    [CoversEndpoint("POST", "/api/videos/match-results")]
    [CoversEndpoint("POST", "/api/videos/match-results/bins")]
    [CoversEndpoint("POST", "/api/videos/research-scope")]
    public async Task GivenDryRunResult_WhenItIsReviewedAndApplied_ThenOnlyTheReviewedRecordIsSaved()
    {
        // Arrange
        var ct = TestContext.Current.CancellationToken;
        var member = AsUser(ApiTestUsers.Eva);
        var token = Guid.NewGuid().ToString("N");
        const string matchingMd5 = "0123456789abcdef0123456789abcdef";
        var metadataScene = AsMetadataService().CreateScene(
            new MetadataServiceSceneBuilder()
                .WithId($"remote-{token}")
                .WithTitle($"Reviewed title {token}")
                .WithFingerprint("MD5", matchingMd5, duration: 1)
                .Build());
        var video = await member.CreateVideoAsync($"Local title {token}", ct);
        var other = await member.CreateVideoAsync($"Other title {token}", ct);
        await AsDbUser().AttachVideoFileAsync(video.Id, duration: 1, size: 1, fingerprints: new Dictionary<string, string> { ["md5"] = matchingMd5 }, cancellationToken: ct);
        VideoFilter Both() => new() { Ids = [video.Id, other.Id] };

        // Act: a run that only shows what it would apply, then the import of what it chose.
        await member.WaitForTerminalJobAsync(await member.StartMetadataIdentifyAsync(new IdentifyOptionsDto
        {
            VideoIds = [video.Id],
            Sources = [metadataScene.Endpoint.AbsoluteUri],
            SetCoverImage = false,
            DryRun = true,
        }, ct), ct);
        var stored = await member.GetVideoMatchResultsAsync([video.Id, other.Id], ct);
        var bins = await member.GetVideoMatchResultBinsAsync(Both(), ct);
        var withoutResult = await member.GetVideoResearchScopeAsync(Both(), metadataScene, withoutResult: true, ct);

        var result = stored.Should().ContainSingle().Which;
        var candidate = result.Candidates.Should().ContainSingle().Which;
        ReviewedResearchDto Reviewed(string runId, string? title) => new()
        {
            RunId = runId,
            Records =
            [
                new ReviewedResearchRecordDto
                {
                    Endpoint = candidate.Endpoint, RemoteId = candidate.Id, Title = title, StudioName = candidate.StudioName, Date = candidate.Date,
                },
            ],
        };
        var importReplaced = () => member.ImportReviewedVideoAsync(video.Id, metadataScene, Reviewed("another-run", candidate.Title), ct);
        var importChanged = () => member.ImportReviewedVideoAsync(video.Id, metadataScene, Reviewed(result.RunId, "An earlier title"), ct);
        await importReplaced.Should().ThrowAsync<Exception>().WithMessage("*RESEARCH_RESULT_REPLACED*");
        await importChanged.Should().ThrowAsync<Exception>().WithMessage("*RESEARCH_RECORD_CHANGED*");
        var untouched = await member.GetVideoByIdAsync(video.Id, ct);
        await member.ImportReviewedVideoAsync(video.Id, metadataScene, Reviewed(result.RunId, candidate.Title), ct);
        var importAgain = () => member.ImportReviewedVideoAsync(video.Id, metadataScene, Reviewed(result.RunId, candidate.Title), ct);
        await importAgain.Should().ThrowAsync<Exception>().WithMessage("*already been applied*");
        var applied = await member.GetVideoByIdAsync(video.Id, ct);
        var afterBins = await member.GetVideoMatchResultBinsAsync(Both(), ct);
        var scope = await member.GetVideoResearchScopeAsync(Both(), metadataScene, withoutResult: false, ct);

        // Assert
        result.Outcome.Should().Be(VideoMatchOutcomes.WouldApply);
        result.Records.Should().ContainSingle().Which.RemoteId.Should().Be(metadataScene.Id);
        candidate.Linked.Should().BeFalse();
        bins.Select(bin => (bin.Outcome, bin.Count)).Should().BeEquivalentTo([(VideoMatchOutcomes.WouldApply, 1), (VideoMatchOutcomes.NoStoredResult, 1)]);
        withoutResult.VideoIds.Should().Equal(other.Id);
        withoutResult.LinkedVideoIds.Should().BeEmpty();

        untouched.Title.Should().Be($"Local title {token}");
        untouched.RemoteIds.Should().BeEmpty();
        applied.Title.Should().Be($"Reviewed title {token}");
        afterBins.Should().Contain(bin => bin.Outcome == VideoMatchOutcomes.Applied && bin.Count == 1);
        scope.VideoIds.Should().Equal(other.Id);
        scope.LinkedVideoIds.Should().Equal(video.Id);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task GivenLinkInQuestion_WhenTheStoredMatchIsApplied_ThenOnlyTheReviewedLinkCanBeReplaced(bool changed)
    {
        // Arrange: the video is linked to one scene, and its file is the other one.
        var ct = TestContext.Current.CancellationToken;
        var member = AsUser(ApiTestUsers.Eva);
        var token = Guid.NewGuid().ToString("N");
        const string matchingMd5 = "fedcba9876543210fedcba9876543210";
        var linkedScene = AsMetadataService().CreateScene(
            new MetadataServiceSceneBuilder().WithId($"linked-{token}").WithTitle($"Harbour lights {token}").Build());
        var foundScene = AsMetadataService().CreateScene(
            new MetadataServiceSceneBuilder().WithId($"found-{token}").WithTitle($"Wooden bridges {token}").WithFingerprint("MD5", matchingMd5, duration: 1).Build());
        var video = await member.CreateVideoAsync(
            new VideoBuilder().WithTitle($"Local title {token}").WithRemoteId(linkedScene.Endpoint.AbsoluteUri, linkedScene.Id).Build(), ct);
        await AsDbUser().AttachVideoFileAsync(video.Id, duration: 1, size: 1, fingerprints: new Dictionary<string, string> { ["md5"] = matchingMd5 }, cancellationToken: ct);

        // Act
        await member.WaitForTerminalJobAsync(await member.StartMetadataIdentifyAsync(new IdentifyOptionsDto
        {
            VideoIds = [video.Id],
            Sources = [linkedScene.Endpoint.AbsoluteUri],
            SetCoverImage = false,
        }, ct), ct);
        var result = await member.GetVideoMatchResultAsync(video.Id, ct);
        var afterRun = await member.GetVideoByIdAsync(video.Id, ct);
        var candidate = result.Candidates.Single(stored => stored.Id == foundScene.Id);
        var reviewed = new ReviewedResearchDto
        {
            RunId = result.RunId,
            Records = [new ReviewedResearchRecordDto { Endpoint = candidate.Endpoint, RemoteId = candidate.Id, Title = candidate.Title }],
        };
        if (changed)
        {
            await member.UpdateVideoAsync(video.Id, new { remoteIds = new[] { new VideoRemoteIdDto(candidate.Endpoint, "manual") } }, ct);
            var apply = () => member.ImportReviewedVideoAsync(video.Id, foundScene, reviewed, ct, candidate.ReplacesLinks);
            await apply.Should().ThrowAsync<Exception>().WithMessage("*RESEARCH_RESULT_REPLACED*");
            var untouched = await member.GetVideoByIdAsync(video.Id, ct);
            untouched.RemoteIds.Should().ContainSingle().Which.RemoteId.Should().Be("manual");
            untouched.Title.Should().Be(afterRun.Title);
            return;
        }

        await member.ImportReviewedVideoAsync(video.Id, foundScene, reviewed, ct, candidate.ReplacesLinks);
        var applied = await member.GetVideoByIdAsync(video.Id, ct);

        // Assert
        result.Outcome.Should().Be(VideoMatchOutcomes.LinkQuestioned);
        afterRun.RemoteIds.Should().ContainSingle().Which.RemoteId.Should().Be(linkedScene.Id);
        candidate.ReplacesLinks.Should().ContainSingle().Which.RemoteId.Should().Be(linkedScene.Id);
        result.Candidates.Single(stored => stored.Id == linkedScene.Id).ReplacesLinks.Should().BeNull();
        applied.RemoteIds.Should().ContainSingle().Which.RemoteId.Should().Be(foundScene.Id);
    }

    [Fact]
    public async Task GivenVideoHiddenFromARole_WhenStoredResultsAreRead_ThenItIsNeitherShownNorCounted()
    {
        // Arrange: one visible and one hidden video, both researched.
        var ct = TestContext.Current.CancellationToken;
        var owner = AsUser();
        var token = Guid.NewGuid().ToString("N");
        var hiddenTag = await owner.CreateTagAsync($"Research hidden tag {token}", ct);
        var metadataScene = AsMetadataService().CreateScene(new MetadataServiceSceneBuilder().WithId($"remote-{token}").WithTitle($"Elsewhere {token}").Build());
        var visible = await owner.CreateVideoAsync($"Research visible {token}", ct);
        var hidden = await owner.CreateVideoAsync(new VideoBuilder().WithTitle($"Research hidden {token}").WithTags([hiddenTag]).Build(), ct);
        await owner.WaitForTerminalJobAsync(await owner.StartMetadataIdentifyAsync(new IdentifyOptionsDto
        {
            VideoIds = [visible.Id, hidden.Id],
            Sources = [metadataScene.Endpoint.AbsoluteUri],
            SetCoverImage = false,
            DryRun = true,
        }, ct), ct);
        var roleName = $"Research viewer {token}";
        var role = await owner.CreateRoleAsync(new CreateRoleRequest(roleName, "Reads videos without one tag.", [Permissions.VideosRead]), ct);
        await owner.CreateContentRuleAsync(new CreateContentRuleRequest(role.Id, EntityKinds.Video, "deny", "tag", $"{{\"tagId\":{hiddenTag.Id}}}", "read"), ct);
        const string password = "Research viewer password 123!";
        await owner.CreateUserAsync(new CreateUserRequest($"research-{token}", password, Roles: [roleName]), ct);
        using var session = await owner.CreateAuthSessionAsync($"research-{token}", password, ct);
        VideoFilter Both() => new() { Ids = [visible.Id, hidden.Id] };

        // Act
        var ownerResults = await owner.GetVideoMatchResultsAsync([visible.Id, hidden.Id], ct);
        var results = await session.Client.GetVideoMatchResultsAsync([visible.Id, hidden.Id], ct);
        var bins = await session.Client.GetVideoMatchResultBinsAsync(Both(), ct);
        var scope = await session.Client.GetVideoResearchScopeAsync(Both(), metadataScene, withoutResult: false, ct);

        // Assert
        ownerResults.Should().HaveCount(2);
        results.Should().ContainSingle().Which.VideoId.Should().Be(visible.Id);
        bins.Sum(bin => bin.Count).Should().Be(1);
        scope.VideoIds.Concat(scope.LinkedVideoIds).Should().Equal(visible.Id);
    }

    [Fact]
    [CoversEndpoint("POST", "/api/metadata/sync-fingerprints")]
    public async Task GivenSourceFingerprintMappings_WhenSyncCompletes_ThenMatchingLocalFilesAreNormalizedAndUpdated()
    {
        var member = AsUser(ApiTestUsers.Eva);
        const string firstOshash = "a1";
        const string secondOshash = "b2";
        const string controlOshash = "c3";
        const string firstPhash = "00000000000000aa";
        const string secondPhash = "00000000000000bb";
        const string controlPhash = "00000000000000cc";
        var first = await member.CreateVideoAsync($"Fingerprint sync first {Guid.NewGuid():N}", TestContext.Current.CancellationToken);
        var second = await member.CreateVideoAsync($"Fingerprint sync second {Guid.NewGuid():N}", TestContext.Current.CancellationToken);
        var control = await member.CreateVideoAsync($"Fingerprint sync control {Guid.NewGuid():N}", TestContext.Current.CancellationToken);
        await AsDbUser().AttachVideoFileAsync(first.Id, duration: 1, size: 1, fingerprints: new Dictionary<string, string>
        {
            ["oshash"] = firstOshash,
            ["phash"] = "stale-phash",
        }, cancellationToken: TestContext.Current.CancellationToken);
        await AsDbUser().AttachVideoFileAsync(second.Id, duration: 1, size: 1, fingerprints: new Dictionary<string, string>
        {
            ["oshash"] = secondOshash,
        }, cancellationToken: TestContext.Current.CancellationToken);
        await AsDbUser().AttachVideoFileAsync(control.Id, duration: 1, size: 1, fingerprints: new Dictionary<string, string>
        {
            ["oshash"] = controlOshash,
            ["phash"] = controlPhash,
        }, cancellationToken: TestContext.Current.CancellationToken);
        AsMetadataService().SetFingerprintSyncSource(
        [
            new MetadataServiceFingerprintSourceVideo(
            [
                new MetadataServiceFingerprintSourceEntry("oshash", firstOshash.PadLeft(16, '0')),
                new MetadataServiceFingerprintSourceEntry("phash", firstPhash),
            ]),
            new MetadataServiceFingerprintSourceVideo(
            [
                new MetadataServiceFingerprintSourceEntry("oshash", secondOshash.PadLeft(16, '0')),
                new MetadataServiceFingerprintSourceEntry("phash", secondPhash),
            ]),
        ]);

        var jobId = await member.StartMetadataFingerprintSyncAsync(new SyncFingerprintsOptionsDto
        {
            SourceUrl = AsMetadataService().Endpoint.AbsoluteUri,
            ApiKey = MetadataServiceSimulator.ApiKey,
        }, TestContext.Current.CancellationToken);
        var job = await member.WaitForTerminalJobAsync(jobId, TestContext.Current.CancellationToken);
        var firstFingerprints = (await member.GetVideoByIdAsync(first.Id, TestContext.Current.CancellationToken)).Files.Should().ContainSingle().Which.Fingerprints;
        var secondFingerprints = (await member.GetVideoByIdAsync(second.Id, TestContext.Current.CancellationToken)).Files.Should().ContainSingle().Which.Fingerprints;
        var controlFingerprints = (await member.GetVideoByIdAsync(control.Id, TestContext.Current.CancellationToken)).Files.Should().ContainSingle().Which.Fingerprints;

        job.Type.Should().Be("sync-fingerprints");
        job.Status.Should().Be(JobStatus.Completed);
        job.Error.Should().BeNull();
        ToFingerprintMap(firstFingerprints).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["oshash"] = firstOshash.PadLeft(16, '0'),
            ["phash"] = firstPhash,
        });
        ToFingerprintMap(secondFingerprints).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["oshash"] = secondOshash.PadLeft(16, '0'),
            ["phash"] = secondPhash,
        });
        ToFingerprintMap(controlFingerprints).Should().BeEquivalentTo(new Dictionary<string, string>
        {
            ["oshash"] = controlOshash,
            ["phash"] = controlPhash,
        });
    }

    private static IReadOnlyDictionary<string, string> ToFingerprintMap(IEnumerable<FingerprintDto> fingerprints)
        => fingerprints.ToDictionary(fingerprint => fingerprint.Type, fingerprint => fingerprint.Value, StringComparer.OrdinalIgnoreCase);

    // A title that a client enters counts as hand-edited, and Research keeps those.
    private static VideoCreateDto NewVideoWithGeneratedTitle(string title)
        => new(title, null, null, null, null, null, false, null, null, null, null, null, null, null, null) { GeneratedFields = ["title"] };
}
