using Cove.ApiTests.Builders;
using Cove.ApiTests.Infrastructure;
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
        var video = await member.CreateVideoAsync($"Unidentified title {token}", TestContext.Current.CancellationToken);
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
        var video = await member.CreateVideoAsync($"Unresearched title {token}", ct);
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
}
