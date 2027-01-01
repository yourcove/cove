using System.Net;
using Cove.Api.Services.Health;
using Cove.ApiTests.Infrastructure;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Interfaces;

namespace Cove.ApiTests.Tests.FileHealth;

public sealed class FileHealthApiTests(
    ITestOutputHelper output,
    CoveApiTestFixture fixture) : ApiTest(output, fixture)
{
    private const string MissingFiles = "missing-files";
    private const string UnreadableMedia = "unreadable-media";

    [Fact]
    [CoversEndpoint("GET", "/api/file-health/checks")]
    public async Task GivenTheCatalog_WhenListed_ThenBuiltInChecksAndFixesAreDescribed()
    {
        var catalog = await AsUser().GetFileHealthCatalogAsync(TestContext.Current.CancellationToken);

        catalog.Checks.Select(check => check.Id).Should().Contain([MissingFiles, "unreadable-media", "missing-assets"]);
        catalog.Checks.Single(check => check.Id == MissingFiles).SupportedFixes.Should().Contain("remove-record");
        catalog.Fixes.Single(fix => fix.Id == "remove-record").Destructive.Should().BeTrue();
        catalog.Fixes.Single(fix => fix.Id == "confirm-folder-removed").Destructive.Should().BeTrue();
        catalog.Fixes.Single(fix => fix.Id == "relink-manually").RequiresInput.Should().BeTrue();
    }

    [Fact]
    [CoversEndpoint("POST", "/api/file-health/runs")]
    [CoversEndpoint("GET", "/api/file-health/runs")]
    [CoversEndpoint("GET", "/api/file-health/runs/{runId:guid}")]
    [CoversEndpoint("DELETE", "/api/file-health/runs/{runId:guid}")]
    [CoversEndpoint("GET", "/api/file-health/issues")]
    [CoversEndpoint("GET", "/api/file-health/issues/summary")]
    [CoversEndpoint("GET", "/api/file-health/entities/{entityKind}/{entityId:int}/issues")]
    [CoversEndpoint("POST", "/api/file-health/issues/{issueId:long}/ignore")]
    [CoversEndpoint("DELETE", "/api/file-health/issues/{issueId:long}/ignore")]
    [CoversEndpoint("POST", "/api/file-health/fixes/{fixId}")]
    [CoversEndpoint("POST", "/api/file-health/fixes/remove-record")]
    [CoversEndpoint("GET", "/api/videos/{id:int}")]
    public async Task GivenADeletedFile_WhenChecksRun_ThenTheIssueCanBeReviewedIgnoredReprobedAndRemoved()
    {
        var owner = AsUser();
        var ct = TestContext.Current.CancellationToken;
        var suffix = Guid.NewGuid().ToString("N");
        var ffmpeg = await owner.GetFfmpegCapabilitiesAsync(ct);
        ffmpeg.FfmpegFound.Should().BeTrue();
        var fileSystem = AsTestFileSystem();
        var path = await fileSystem.CreateSyntheticVideoAsync(ffmpeg.FfmpegPath!, $"health-missing-{suffix}.mp4", 16, 16, 1, "blue", ct);
        var video = await owner.CreateVideoFromFileAsync(path, ct);
        fileSystem.DeleteLibraryFile(path);

        // Act: run the missing-files check.
        var run = await owner.RunFileHealthChecksAsync(new FileHealthRunRequest([MissingFiles]), ct);

        // Assert: the run and its issue are visible everywhere they should be.
        run.Status.Should().Be(FileHealthRunStatus.Completed);
        run.Checks.Should().ContainSingle(check => check.CheckId == MissingFiles && check.Status == FileHealthRunStatus.Completed);
        (await owner.ListFileHealthRunsAsync(cancellationToken: ct)).Should().Contain(item => item.Id == run.Id);
        var issues = await owner.GetFileHealthIssuesAsync($"?checkId={MissingFiles}&entityKind=video&entityId={video.Id}", ct);
        var issue = issues.Items.Should().ContainSingle().Which;
        issue.Code.Should().Be("orphan");
        // Imported videos have no title yet, so the view falls back to the file name.
        issue.EntityTitle.Should().Be(Path.GetFileName(path));
        issue.Path.Should().Be(path.Replace('\\', '/'));
        issue.ApplicableFixes.Should().Contain(["remove-record", "rescan-library", "relink-manually", "ignore"]);
        issue.LastSeenAt.Should().BeAfter(issue.FirstSeenAt.AddSeconds(-1));
        (await owner.GetEntityFileHealthIssuesAsync("video", video.Id, ct)).Should().ContainSingle(item => item.Id == issue.Id);
        // The "fixable" and fix-id filters translate over the PostgreSQL text[] column.
        (await owner.GetFileHealthIssuesAsync($"?entityKind=video&entityId={video.Id}&fixable=true", ct)).Items.Should().ContainSingle();
        (await owner.GetFileHealthIssuesAsync($"?entityKind=video&entityId={video.Id}&fixable=false", ct)).Items.Should().BeEmpty();
        (await owner.GetFileHealthIssuesAsync($"?entityKind=video&entityId={video.Id}&fixId=relink-manually", ct)).Items.Should().ContainSingle();
        (await owner.GetFileHealthIssuesAsync($"?entityKind=video&entityId={video.Id}&q=%25", ct)).Items.Should().BeEmpty("percent is escaped, not a wildcard");
        var summary = await owner.GetFileHealthSummaryAsync(ct);
        summary.Checks.Single(check => check.CheckId == MissingFiles).Open.Should().BeGreaterThanOrEqualTo(1);
        (await owner.GetVideoByIdAsync(video.Id, ct)).OpenHealthIssueCount.Should().Be(1);

        // Ignore hides it from the open list and the badge; restoring brings it back.
        await owner.IgnoreFileHealthIssueAsync(issue.Id, ct);
        (await owner.GetFileHealthIssuesAsync($"?entityKind=video&entityId={video.Id}", ct)).Items.Should().BeEmpty();
        (await owner.GetFileHealthIssuesAsync($"?entityKind=video&entityId={video.Id}&status=Ignored", ct)).Items.Should().ContainSingle();
        (await owner.GetVideoByIdAsync(video.Id, ct)).OpenHealthIssueCount.Should().Be(0);
        await owner.RestoreFileHealthIssueAsync(issue.Id, ct);

        // Re-probing a still-missing file keeps the issue open and records the failed attempt.
        var reprobe = await owner.ApplyFileHealthFixAsync("re-probe", new FileHealthFixRequest([issue.Id]), ct);
        reprobe.Queued.Should().Be(1);
        (await owner.WaitForTerminalJobAsync(reprobe.JobId!, ct)).Status.Should().Be(JobStatus.Completed);
        var afterReprobe = (await owner.GetFileHealthIssuesAsync($"?entityKind=video&entityId={video.Id}", ct)).Items.Should().ContainSingle().Which;
        afterReprobe.Status.Should().Be(FileHealthIssueStatus.Open);
        afterReprobe.LastFix.Should().NotBeNull();
        afterReprobe.LastFix!.Status.Should().Be(FileHealthFixStatus.Failed);

        // Removing the record deletes the video and closes the issue.
        var removal = await owner.ApplyFileHealthFixAsync("remove-record", new FileHealthFixRequest([issue.Id]), ct);
        removal.Queued.Should().Be(1);
        (await owner.WaitForTerminalJobAsync(removal.JobId!, ct)).Status.Should().Be(JobStatus.Completed);
        var stillOpen = (await owner.GetFileHealthIssuesAsync($"?entityKind=video&entityId={video.Id}", ct)).Items;
        stillOpen.Should().BeEmpty("the removal reported: {0}", string.Join("; ", stillOpen.Select(item => $"{item.LastFix?.Status}: {item.LastFix?.Error}")));
        await owner.AssertResponseAsync($"/api/videos/{video.Id}", HttpStatusCode.NotFound, ct);
        var resolved = (await owner.GetFileHealthIssuesAsync($"?entityKind=video&entityId={video.Id}&status=Resolved", ct)).Items.Should().ContainSingle().Which;
        resolved.ResolvedReason.Should().Be("fixed:remove-record");

        await owner.DeleteFileHealthRunAsync(run.Id, ct);
        await owner.AssertResponseAsync($"/api/file-health/runs/{run.Id:D}", HttpStatusCode.NotFound, ct);
    }

    [Fact]
    public async Task GivenChecksThatHaveNotRunOverTheWholeLibrary_WhenSummarized_ThenOnlyFinishedFullRunsSinceTurnedOnCount()
    {
        var owner = AsUser();
        var ct = TestContext.Current.CancellationToken;
        DateTime? LastChecked(FileHealthSummary summary, string checkId) => summary.Checks.Single(check => check.CheckId == checkId).LastCheckedAt;
        var initial = await owner.GetFileHealthSettingsAsync(ct);

        // Never run: no open issues must not read as checked.
        LastChecked(await owner.GetFileHealthSummaryAsync(ct), MissingFiles).Should().BeNull();

        // A run limited to one folder does not cover the library.
        var folder = AsTestFileSystem().CreateLibraryDirectory($"health-scope-{Guid.NewGuid():N}");
        await owner.RunFileHealthChecksAsync(new FileHealthRunRequest([MissingFiles], [folder]), ct);
        LastChecked(await owner.GetFileHealthSummaryAsync(ct), MissingFiles).Should().BeNull();

        // A full run covers the check it ran, and only that one.
        var full = await owner.RunFileHealthChecksAsync(new FileHealthRunRequest([MissingFiles]), ct);
        var summary = await owner.GetFileHealthSummaryAsync(ct);
        LastChecked(summary, MissingFiles).Should().Be(full.Checks.Single().CompletedAt);
        LastChecked(summary, UnreadableMedia).Should().BeNull();

        // Unreadable media looks at the whole library only when it probes every file, not when it re-checks known issues.
        await owner.RunFileHealthChecksAsync(new FileHealthRunRequest([UnreadableMedia]), ct);
        LastChecked(await owner.GetFileHealthSummaryAsync(ct), UnreadableMedia).Should().BeNull();
        await owner.RunFileHealthChecksAsync(new FileHealthRunRequest([UnreadableMedia], Options: new Dictionary<string, string> { ["probeMode"] = "full" }), ct);
        var probed = (await owner.GetFileHealthSummaryAsync(ct)).Checks.Single(check => check.CheckId == UnreadableMedia);
        probed.LastCheckedAt.Should().NotBeNull();
        // Every media file was probed, and the verdicts are kept so the next full probe skips unchanged files.
        probed.Coverage.Should().NotBeNull();
        probed.Coverage!.Checked.Should().Be(probed.Coverage.Total);
        probed.Coverage.CountedAt.Should().NotBeNull();
        // Checks that keep no count of what they looked at report none.
        (await owner.GetFileHealthSummaryAsync(ct)).Checks.Single(check => check.CheckId == MissingFiles).Coverage.Should().BeNull();

        try
        {
            // Turning the check off and on again drops the coverage until it runs again.
            await owner.SaveFileHealthSettingsAsync(new FileHealthSettingsUpdate([new(MissingFiles, false, true)]), ct);
            await owner.SaveFileHealthSettingsAsync(new FileHealthSettingsUpdate([new(MissingFiles, true, true)]), ct);
            LastChecked(await owner.GetFileHealthSummaryAsync(ct), MissingFiles).Should().BeNull();

            // A check that is off reports no coverage; turned back on, it reports what was stored, without counting again.
            await owner.SaveFileHealthSettingsAsync(new FileHealthSettingsUpdate([new(UnreadableMedia, false, true)]), ct);
            (await owner.GetFileHealthSummaryAsync(ct)).Checks.Single(check => check.CheckId == UnreadableMedia).Coverage.Should().BeNull();
            await owner.SaveFileHealthSettingsAsync(new FileHealthSettingsUpdate([new(UnreadableMedia, true, true)]), ct);
            (await owner.GetFileHealthSummaryAsync(ct)).Checks.Single(check => check.CheckId == UnreadableMedia).Coverage.Should().BeEquivalentTo(probed.Coverage);
        }
        finally
        {
            await owner.SaveFileHealthSettingsAsync(new FileHealthSettingsUpdate(
                initial.Checks.Select(check => new FileHealthCheckSettingsUpdate(check.CheckId, check.Enabled, check.ShowOnVideos)).ToList()), CancellationToken.None);
        }
    }

    [Fact]
    [CoversEndpoint("GET", "/api/file-health/settings")]
    [CoversEndpoint("PUT", "/api/file-health/settings")]
    public async Task GivenACheckHiddenOrTurnedOff_WhenIssuesAreRead_ThenVideosAndListsLeaveThemOutAndRunsRefuseIt()
    {
        var owner = AsUser();
        var ct = TestContext.Current.CancellationToken;
        var suffix = Guid.NewGuid().ToString("N");
        var ffmpeg = await owner.GetFfmpegCapabilitiesAsync(ct);
        var fileSystem = AsTestFileSystem();
        var path = await fileSystem.CreateSyntheticVideoAsync(ffmpeg.FfmpegPath!, $"health-settings-{suffix}.mp4", 16, 16, 1, "red", ct);
        var video = await owner.CreateVideoFromFileAsync(path, ct);
        fileSystem.DeleteLibraryFile(path);
        await owner.RunFileHealthChecksAsync(new FileHealthRunRequest([MissingFiles]), ct);
        (await owner.GetVideoByIdAsync(video.Id, ct)).OpenHealthIssueCount.Should().Be(1);

        var initial = await owner.GetFileHealthSettingsAsync(ct);
        initial.Checks.Should().OnlyContain(check => check.Enabled && check.ShowOnVideos);
        try
        {
            // Shown on File Health only: the video no longer counts it, the list still has it.
            await owner.SaveFileHealthSettingsAsync(new FileHealthSettingsUpdate([new(MissingFiles, true, false)]), ct);
            (await owner.GetVideoByIdAsync(video.Id, ct)).OpenHealthIssueCount.Should().Be(0);
            (await owner.GetEntityFileHealthIssuesAsync("video", video.Id, ct)).Should().BeEmpty();
            (await owner.GetFileHealthIssuesAsync($"?entityKind=video&entityId={video.Id}", ct)).Items.Should().ContainSingle();

            // Turned off: hidden unless asked for, and it cannot be run.
            var off = await owner.SaveFileHealthSettingsAsync(new FileHealthSettingsUpdate([new(MissingFiles, false, true)]), ct);
            off.Checks.Single(check => check.CheckId == MissingFiles).Enabled.Should().BeFalse();
            (await owner.GetFileHealthIssuesAsync($"?entityKind=video&entityId={video.Id}", ct)).Items.Should().BeEmpty();
            (await owner.GetFileHealthIssuesAsync($"?entityKind=video&entityId={video.Id}&includeDisabled=true", ct)).Items.Should().ContainSingle();
            (await owner.GetFileHealthSummaryAsync(ct)).Checks.Single(check => check.CheckId == MissingFiles).Enabled.Should().BeFalse();
            await owner.AssertResponseAsync(HttpMethod.Post, "/api/file-health/runs", HttpStatusCode.BadRequest, new FileHealthRunRequest([MissingFiles]), ct);

            // Changing settings needs the settings permission.
            var token = await owner.CreateApiTokenAsync($"File health settings reader {suffix}", [Permissions.SystemRead], cancellationToken: ct);
            await AsUser(token).AssertResponseAsync(HttpMethod.Put, "/api/file-health/settings", HttpStatusCode.Forbidden, new FileHealthSettingsUpdate([new(MissingFiles, true, true)]), ct);

            // Back on: the old issue returns marked stale until the check runs again.
            await owner.SaveFileHealthSettingsAsync(new FileHealthSettingsUpdate([new(MissingFiles, true, true)]), ct);
            (await owner.GetFileHealthIssuesAsync($"?entityKind=video&entityId={video.Id}", ct)).Items.Should().ContainSingle().Which.Stale.Should().BeTrue();
            await owner.RunFileHealthChecksAsync(new FileHealthRunRequest([MissingFiles]), ct);
            (await owner.GetFileHealthIssuesAsync($"?entityKind=video&entityId={video.Id}", ct)).Items.Should().ContainSingle().Which.Stale.Should().BeFalse();
        }
        finally
        {
            await owner.SaveFileHealthSettingsAsync(new FileHealthSettingsUpdate(
                initial.Checks.Select(check => new FileHealthCheckSettingsUpdate(check.CheckId, check.Enabled, check.ShowOnVideos)).ToList()), CancellationToken.None);
        }
    }

    [Fact]
    [CoversEndpoint("POST", "/api/file-health/issues/{issueId:long}/relink")]
    public async Task GivenAFileMovedOutsideTheLibrary_WhenRelinkedManually_ThenTheRecordPointsAtTheNewPath()
    {
        var owner = AsUser();
        var ct = TestContext.Current.CancellationToken;
        var suffix = Guid.NewGuid().ToString("N");
        var ffmpeg = await owner.GetFfmpegCapabilitiesAsync(ct);
        var fileSystem = AsTestFileSystem();
        var path = await fileSystem.CreateSyntheticVideoAsync(ffmpeg.FfmpegPath!, $"health-moved-{suffix}.mp4", 16, 16, 1, "green", ct);
        var video = await owner.CreateVideoFromFileAsync(path, ct);
        var bytes = await File.ReadAllBytesAsync(path, ct);
        fileSystem.DeleteLibraryFile(path);
        var newPath = fileSystem.CreateLibraryNestedFile($"relinked-{suffix}/{Path.GetFileName(path)}", bytes);

        await owner.RunFileHealthChecksAsync(new FileHealthRunRequest([MissingFiles]), ct);
        var issue = (await owner.GetFileHealthIssuesAsync($"?entityKind=video&entityId={video.Id}", ct)).Items.Should().ContainSingle().Which;

        var wrong = await owner.RelinkFileHealthIssueAsync(issue.Id, fileSystem.CreateTextFile($"not the same bytes {suffix}"), ct);
        wrong.Applied.Should().Be(0);
        var result = await owner.RelinkFileHealthIssueAsync(issue.Id, newPath, ct);
        result.Applied.Should().Be(1);

        var relinked = await owner.GetVideoByIdAsync(video.Id, ct);
        relinked.Files.Should().ContainSingle().Which.Path.Should().Be(newPath.Replace('\\', '/'));
        relinked.OpenHealthIssueCount.Should().Be(0);
        (await owner.GetFileHealthIssuesAsync($"?entityKind=video&entityId={video.Id}&status=Resolved", ct))
            .Items.Should().ContainSingle().Which.ResolvedReason.Should().Be("fixed:relink-manually");
    }

    [Fact]
    [CoversEndpoint("POST", "/api/file-health/runs")]
    [CoversEndpoint("POST", "/api/file-health/fixes/remove-record")]
    [CoversEndpoint("POST", "/api/file-health/fixes/confirm-folder-removed")]
    [CoversEndpoint("POST", "/api/file-health/fixes/{fixId}")]
    public async Task GivenATokenWithoutLibraryPermissions_WhenMutating_ThenRequestsAreForbidden()
    {
        var ct = TestContext.Current.CancellationToken;
        var suffix = Guid.NewGuid().ToString("N");
        var token = await AsUser().CreateApiTokenAsync($"File health reader {suffix}", [Permissions.SystemRead, Permissions.JobsRun], cancellationToken: ct);
        var reader = AsUser(token);

        await reader.GetFileHealthCatalogAsync(ct);
        await reader.AssertResponseAsync(HttpMethod.Post, "/api/file-health/runs", HttpStatusCode.Forbidden, new FileHealthRunRequest([MissingFiles]), ct);
        await reader.AssertResponseAsync(HttpMethod.Post, "/api/file-health/fixes/remove-record", HttpStatusCode.Forbidden, new FileHealthFixRequest([1]), ct);
        await reader.AssertResponseAsync(HttpMethod.Post, "/api/file-health/fixes/confirm-folder-removed", HttpStatusCode.Forbidden, new FileHealthFixRequest([1]), ct);
        // The generic route needs the fix's own permission even when the caller can run jobs.
        await reader.AssertResponseAsync(HttpMethod.Post, "/api/file-health/fixes/ignore", HttpStatusCode.Forbidden, new FileHealthFixRequest([1]), ct);
        await reader.AssertResponseAsync(HttpMethod.Post, "/api/file-health/fixes/nope", HttpStatusCode.NotFound, new FileHealthFixRequest([1]), ct);
    }
    [Fact]
    [CoversEndpoint("GET", "/api/file-health/issues/{issueId:long}/diagnostics")]
    public async Task GivenATruncatedVideo_WhenDiagnosed_ThenTheReportShowsTheMissingBytesWithoutItsName()
    {
        var owner = AsUser();
        var ct = TestContext.Current.CancellationToken;
        var suffix = Guid.NewGuid().ToString("N");
        var ffmpeg = await owner.GetFfmpegCapabilitiesAsync(ct);
        ffmpeg.FfmpegFound.Should().BeTrue();
        var fileSystem = AsTestFileSystem();
        var path = await fileSystem.CreateSyntheticVideoAsync(ffmpeg.FfmpegPath!, $"health-diagnose-{suffix}.mp4", 64, 64, 2, "red", ct);
        await owner.CreateVideoFromFileAsync(path, ct);
        // Cut the copy short, as an interrupted transfer would, and date it so it is not still being written.
        var bytes = await File.ReadAllBytesAsync(path, ct);
        await File.WriteAllBytesAsync(path, bytes[..(bytes.Length * 6 / 10)], ct);
        File.SetLastWriteTimeUtc(path, DateTime.UtcNow.AddMinutes(-5));

        await owner.RunFileHealthChecksAsync(new FileHealthRunRequest(["unreadable-media"], Options: new Dictionary<string, string> { ["probeMode"] = "full" }), ct);
        var issue = (await owner.GetFileHealthIssuesAsync("?checkId=unreadable-media", ct)).Items.Should().ContainSingle(item => item.Path == path).Subject;

        var diagnostics = await owner.GetFileHealthDiagnosticsAsync(issue.Id, cancellationToken: ct);
        diagnostics.Report.File.Name.Should().Be("file.mp4");
        diagnostics.Report.Verdict!.Status.Should().Be("invalid");
        diagnostics.Report.Verdict.RejectedBy.Should().Be("container structure");
        diagnostics.Report.Container!.Boxes.Should().Contain(box => box.MissingBytes > 0);
        diagnostics.Report.FfprobeVersion.Should().StartWith("ffprobe version");
        diagnostics.Markdown.Should().NotContain(suffix);

        var named = await owner.GetFileHealthDiagnosticsAsync(issue.Id, includeNames: true, cancellationToken: ct);
        named.Report.File.Path.Should().Be(path);

        // The report reads the file, so it needs file access; an unknown issue is not found.
        var token = await owner.CreateApiTokenAsync($"File health without files {suffix}", [Permissions.SystemRead], cancellationToken: ct);
        await AsUser(token).AssertResponseAsync(HttpMethod.Get, $"/api/file-health/issues/{issue.Id}/diagnostics", HttpStatusCode.Forbidden, cancellationToken: ct);
        // File access alone is not enough either: the method-level requirement must keep the controller's system.read.
        var filesOnly = await owner.CreateApiTokenAsync($"Files without system read {suffix}", [Permissions.FilesRead], cancellationToken: ct);
        await AsUser(filesOnly).AssertResponseAsync(HttpMethod.Get, $"/api/file-health/issues/{issue.Id}/diagnostics", HttpStatusCode.Forbidden, cancellationToken: ct);
        await owner.AssertResponseAsync(HttpMethod.Get, "/api/file-health/issues/999999999/diagnostics", HttpStatusCode.NotFound, cancellationToken: ct);
    }

    [Fact]
    public async Task GivenARoleWithContentRules_WhenFileHealthIsUsed_ThenEveryRequestIsForbidden()
    {
        var owner = AsUser();
        var ct = TestContext.Current.CancellationToken;
        var suffix = Guid.NewGuid().ToString("N");
        const string password = "File health scopes 123!";
        var scopedTag = await owner.CreateTagAsync($"File health scope {suffix}", ct);
        // Every permission File Health asks for, so only the content rule can be what refuses the requests.
        string[] permissions = [Permissions.SystemRead, Permissions.FilesRead, Permissions.LibraryClean, Permissions.JobsRun, Permissions.VideosRead];

        var scopedRoleName = $"Scoped file health {suffix}";
        var scopedRole = await owner.CreateRoleAsync(new CreateRoleRequest(scopedRoleName, "Sees only part of the library.", permissions), ct);
        await owner.CreateContentRuleAsync(new CreateContentRuleRequest(scopedRole.Id, EntityKinds.Video, "deny", "tag", $"{{\"tagId\":{scopedTag.Id}}}", "read"), ct);
        await owner.CreateUserAsync(new CreateUserRequest($"scoped-health-{suffix}", password, Roles: [scopedRoleName]), ct);
        using var scoped = await owner.CreateAuthSessionAsync($"scoped-health-{suffix}", password, ct);

        var fullRoleName = $"Whole-library file health {suffix}";
        await owner.CreateRoleAsync(new CreateRoleRequest(fullRoleName, "Sees the whole library.", permissions), ct);
        await owner.CreateUserAsync(new CreateUserRequest($"full-health-{suffix}", password, Roles: [fullRoleName]), ct);
        using var full = await owner.CreateAuthSessionAsync($"full-health-{suffix}", password, ct);

        // File Health reports on the whole library, so a role that may not see all of it may neither read nor act on it.
        foreach (var path in new[] { "/api/file-health/checks", "/api/file-health/issues", "/api/file-health/issues/summary", "/api/file-health/runs" })
            await scoped.Client.AssertResponseAsync(path, HttpStatusCode.Forbidden, ct);
        await scoped.Client.AssertResponseAsync(HttpMethod.Post, "/api/file-health/issues/1/ignore", HttpStatusCode.Forbidden, cancellationToken: ct);
        await scoped.Client.AssertResponseAsync(HttpMethod.Post, "/api/file-health/fixes/remove-record", HttpStatusCode.Forbidden, new FileHealthFixRequest([1]), ct);
        await scoped.Client.AssertResponseAsync(HttpMethod.Post, "/api/file-health/fixes/confirm-folder-removed", HttpStatusCode.Forbidden, new FileHealthFixRequest([1]), ct);
        await scoped.Client.AssertResponseAsync(HttpMethod.Post, "/api/file-health/fixes/ignore", HttpStatusCode.Forbidden, new FileHealthFixRequest([1]), ct);
        await scoped.Client.AssertResponseAsync(HttpMethod.Post, "/api/file-health/runs", HttpStatusCode.Forbidden, new FileHealthRunRequest([MissingFiles]), ct);

        await full.Client.AssertResponseAsync("/api/file-health/issues", cancellationToken: ct);
        await full.Client.AssertResponseAsync("/api/file-health/issues/summary", cancellationToken: ct);
    }
}
