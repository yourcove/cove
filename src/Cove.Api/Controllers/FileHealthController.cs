using Cove.Api.Services;
using Cove.Api.Services.Health;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Controllers;

[ApiController]
[Route("api/file-health")]
// File Health lists and changes records across the whole library, so like the clean and scan jobs it is
// closed to roles whose view of the library is restricted by content rules.
[RequiresPermission(Permissions.SystemRead)]
[RequiresUnscopedEntityAccess("read")]
public sealed class FileHealthController(
    CoveContext db,
    HealthCheckRegistry registry,
    FileHealthRunService runService,
    FileHealthFixService fixService,
    IJobService jobService,
    CoveConfiguration config,
    ConfigService configService,
    ICurrentPrincipalAccessor? principalAccessor = null) : ControllerBase
{
    private const int MaximumPerPage = 200;
    private bool CanReadFiles => principalAccessor?.Current?.Has(Permissions.FilesRead) == true;
    private CovePrincipal? Principal => principalAccessor?.Current;

    [HttpGet("checks")]
    public ActionResult<FileHealthCatalog> GetCatalog()
        => Ok(new FileHealthCatalog(
            registry.Checks.Select(check => new FileHealthCheckInfo(check.Id, check.DisplayName, check.Description, check.EntityKinds, check.SupportedFixIds)).ToList(),
            registry.Fixes.Select(fix => new FileHealthFixInfo(fix.Id, fix.DisplayName, fix.Description, fix.Destructive, fix.RunsInBackground, fix.RequiredPermission, fix.RequiresInput)).ToList()));

    [HttpGet("settings")]
    public ActionResult<FileHealthSettingsView> GetSettings() => Ok(BuildSettings());

    [HttpPut("settings")]
    [RequiresPermission(Permissions.SystemSettingsWrite)]
    public async Task<ActionResult<FileHealthSettingsView>> SaveSettings([FromBody] FileHealthSettingsUpdate? request)
    {
        if (request is null) return BadRequest(new { message = "Settings are required." });
        if (request.Checks?.Any(check => check is null) == true) return BadRequest(new { message = "Check settings cannot be null." });
        var known = registry.CheckIds.ToHashSet(StringComparer.Ordinal);
        var unknown = (request.Checks ?? []).Select(check => check.CheckId).Where(id => !known.Contains(id ?? string.Empty)).ToArray();
        if (unknown.Length > 0) return BadRequest(new { message = $"Unknown health check: {string.Join(", ", unknown)}." });

        await configService.UpdateFileHealthConfigAsync(current =>
        {
            var checks = new Dictionary<string, Cove.Core.DTOs.FileHealthCheckConfigDto>(current.Checks, StringComparer.Ordinal);
            foreach (var check in request.Checks ?? [])
            {
                var before = checks.GetValueOrDefault(check.CheckId) ?? new Cove.Core.DTOs.FileHealthCheckConfigDto();
                checks[check.CheckId] = before with
                {
                    Enabled = check.Enabled ?? before.Enabled,
                    ShowOnVideos = check.ShowOnVideos ?? before.ShowOnVideos,
                };
            }
            return current with { Checks = checks };
        });
        return Ok(BuildSettings());
    }

    private FileHealthSettingsView BuildSettings()
        => new(
            registry.CheckIds.Select(id =>
            {
                var settings = FileHealthSettings.For(config, id);
                return new FileHealthCheckSettingsView(id, settings.Enabled, settings.ShowOnVideos, settings.EnabledAt);
            }).ToList());

    private string[] DisabledCheckIds => FileHealthSettings.DisabledCheckIds(config, registry.CheckIds);

    [HttpPost("runs")]
    [RequiresPermission(Permissions.LibraryClean, Permissions.JobsRun)]
    public async Task<ActionResult<FileHealthRunStarted>> StartRun([FromBody] FileHealthRunRequest? request, CancellationToken ct)
    {
        request ??= new FileHealthRunRequest();
        // Folder scopes reveal which paths hold problem files, so they need file read access.
        if (request.IncludePaths is { Count: > 0 } && !CanReadFiles)
            return Forbid();
        try
        {
            var started = await runService.StartAsync(JobOwner.FromPrincipal(Principal), Principal, request, ct);
            return Accepted(started);
        }
        catch (FileHealthRunActiveException ex)
        {
            return Conflict(new { message = ex.Message, runId = ex.RunId });
        }
        catch (ArgumentException ex)
        {
            return BadRequest(new { message = ex.Message });
        }
    }

    [HttpGet("runs")]
    public async Task<ActionResult<IReadOnlyList<FileHealthRunInfo>>> ListRuns([FromQuery] int limit = 10, CancellationToken ct = default)
    {
        var runs = await db.FileHealthRuns.AsNoTracking().Include(run => run.Checks)
            .OrderByDescending(run => run.CreatedAt).Take(Math.Clamp(limit, 1, 100)).ToListAsync(ct);
        return Ok(runs.Select(MapRun).ToList());
    }

    [HttpGet("runs/{runId:guid}")]
    public async Task<ActionResult<FileHealthRunInfo>> GetRun(Guid runId, CancellationToken ct)
    {
        var run = await db.FileHealthRuns.AsNoTracking().Include(item => item.Checks).FirstOrDefaultAsync(item => item.Id == runId, ct);
        return run is null ? NotFound() : Ok(MapRun(run));
    }

    [HttpDelete("runs/{runId:guid}")]
    [RequiresPermission(Permissions.LibraryClean)]
    public async Task<IActionResult> DeleteRun(Guid runId, CancellationToken ct)
    {
        var run = await db.FileHealthRuns.FirstOrDefaultAsync(item => item.Id == runId, ct);
        if (run is null) return NotFound();
        if (run.JobId is not null && run.Status is FileHealthRunStatus.Pending or FileHealthRunStatus.Running)
            jobService.Cancel(run.JobId);
        db.FileHealthRuns.Remove(run);
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpGet("issues")]
    public async Task<ActionResult<FileHealthIssuePage>> ListIssues(
        [FromQuery] string? checkId = null,
        // Absent means open. The default is applied below: OpenAPI generation cannot write an enum default for a nullable parameter.
        [FromQuery] FileHealthIssueStatus? status = null,
        [FromQuery] string? code = null,
        [FromQuery] string? entityKind = null,
        [FromQuery] int? entityId = null,
        [FromQuery] string? q = null,
        [FromQuery] bool? fixable = null,
        [FromQuery] string? fixId = null,
        [FromQuery] bool? fixFailed = null,
        [FromQuery] bool includeDisabled = false,
        [FromQuery] string? sort = "lastSeen",
        [FromQuery] int page = 1,
        [FromQuery] int perPage = 50,
        CancellationToken ct = default)
    {
        page = Math.Max(1, page);
        perPage = Math.Clamp(perPage, 1, MaximumPerPage);
        var filter = new FileHealthIssueFilter(checkId, status ?? FileHealthIssueStatus.Open, code, entityKind, entityId, q, fixable, fixId, fixFailed, includeDisabled);
        var query = FileHealthIssueQuery.Apply(db.FileHealthIssues.AsNoTracking(), filter, searchPaths: CanReadFiles, DisabledCheckIds);
        var total = await query.CountAsync(ct);
        query = sort switch
        {
            "firstSeen" => query.OrderByDescending(issue => issue.FirstSeenAt).ThenByDescending(issue => issue.Id),
            "path" when CanReadFiles => query.OrderBy(issue => issue.Path).ThenBy(issue => issue.Id),
            "code" => query.OrderBy(issue => issue.Code).ThenBy(issue => issue.Path).ThenBy(issue => issue.Id),
            _ => query.OrderByDescending(issue => issue.LastSeenAt).ThenByDescending(issue => issue.Id),
        };
        var items = await query.Skip((page - 1) * perPage).Take(perPage).ToListAsync(ct);
        var titles = await LoadTitlesAsync(items, ct);
        var counts = await CountStatusesAsync(filter, ct);
        return Ok(new FileHealthIssuePage(items.Select(issue => MapIssue(issue, titles)).ToList(), total, page, perPage, counts));
    }

    [HttpGet("issues/summary")]
    public async Task<ActionResult<FileHealthSummary>> GetSummary(CancellationToken ct)
    {
        var rows = await db.FileHealthIssues.AsNoTracking()
            .GroupBy(issue => new { issue.CheckId, issue.Code, issue.Status, FixFailed = issue.LastFixStatus == FileHealthFixStatus.Failed })
            .Select(group => new { group.Key.CheckId, group.Key.Code, group.Key.Status, group.Key.FixFailed, Count = group.Count() })
            .ToListAsync(ct);
        // Only a finished run over the whole library shows a check found nothing; a run limited to folders does not, and
        // neither does one whose options made the check look only at known issues. Runs are kept for 30 days, so this
        // reads one row per check and set of options; options are JSON, so the check judges them here rather than in SQL.
        var finished = await db.FileHealthRunChecks.AsNoTracking()
            .Where(check => check.Status == FileHealthRunStatus.Completed && check.CompletedAt != null && check.Run!.IncludePaths.Length == 0)
            .GroupBy(check => new { check.CheckId, check.Run!.OptionsJson })
            .Select(group => new { group.Key.CheckId, CompletedAt = group.Max(check => check.CompletedAt), group.Key.OptionsJson })
            .OrderByDescending(item => item.CompletedAt)
            .ToListAsync(ct);
        var lastChecked = new Dictionary<string, DateTime?>(StringComparer.Ordinal);
        foreach (var item in finished)
        {
            if (lastChecked.ContainsKey(item.CheckId)) continue;
            if (registry.GetCheck(item.CheckId)?.CoversLibrary(FileHealthRunService.ParseOptions(item.OptionsJson)) == true)
                lastChecked[item.CheckId] = item.CompletedAt;
        }
        // Coverage is what the last run that changed it counted; counting it here would read every media file on each
        // request. Only checks that are on report it.
        var states = await db.FileHealthCheckStates.AsNoTracking().Where(state => state.CoverageJson != null).ToListAsync(ct);
        var coverage = states
            .Where(state => FileHealthSettings.For(config, state.CheckId).Enabled)
            .Select(state => (state.CheckId, Coverage: FileHealthExecutionService.ParseCoverage(state.CoverageJson)))
            .ToDictionary(item => item.CheckId, item => item.Coverage, StringComparer.Ordinal);
        var checks = registry.Checks.Select(check =>
        {
            var mine = rows.Where(row => row.CheckId == check.Id).ToList();
            var settings = FileHealthSettings.For(config, check.Id);
            var checkedAt = lastChecked.GetValueOrDefault(check.Id);
            // A run from before the check was last turned back on says nothing about the time it was off.
            if (settings.EnabledAt is { } enabledAt && checkedAt < enabledAt) checkedAt = null;
            return new FileHealthCheckSummary(
                check.Id,
                mine.Where(row => row.Status == FileHealthIssueStatus.Open).Sum(row => row.Count),
                mine.Where(row => row.Status == FileHealthIssueStatus.Ignored).Sum(row => row.Count),
                mine.Where(row => row.Status == FileHealthIssueStatus.Open && row.FixFailed).Sum(row => row.Count),
                mine.Where(row => row.Status == FileHealthIssueStatus.Open).GroupBy(row => row.Code).ToDictionary(group => group.Key, group => group.Sum(row => row.Count)),
                settings.Enabled,
                settings.ShowOnVideos,
                checkedAt,
                coverage.GetValueOrDefault(check.Id));
        }).ToList();
        var runs = await db.FileHealthRuns.AsNoTracking().Include(run => run.Checks).OrderByDescending(run => run.CreatedAt).Take(5).ToListAsync(ct);
        var active = runs.FirstOrDefault(run => run.Status is FileHealthRunStatus.Pending or FileHealthRunStatus.Running);
        var last = runs.FirstOrDefault(run => run.Status is not (FileHealthRunStatus.Pending or FileHealthRunStatus.Running));
        return Ok(new FileHealthSummary(
            // Totals count only checks that are turned on; a disabled check still reports its own numbers.
            checks.Where(check => check.Enabled).Sum(check => check.Open),
            checks.Where(check => check.Enabled).Sum(check => check.Ignored),
            checks.Where(check => check.Enabled).Sum(check => check.FixFailed),
            checks,
            last is null ? null : MapRun(last),
            active is null ? null : MapRun(active)));
    }

    [HttpGet("entities/{entityKind}/{entityId:int}/issues")]
    public async Task<ActionResult<IReadOnlyList<FileHealthIssueView>>> GetEntityIssues(string entityKind, int entityId, CancellationToken ct)
    {
        // A video page shows what its cards count: checks turned off or set not to show on videos are left out.
        var hidden = entityKind == HealthEntityKinds.Video
            ? FileHealthSettings.HiddenOnVideosCheckIds(config, registry.CheckIds)
            : DisabledCheckIds;
        var items = await db.FileHealthIssues.AsNoTracking()
            .Where(issue => issue.EntityKind == entityKind && issue.EntityId == entityId && issue.Status != FileHealthIssueStatus.Resolved && !hidden.Contains(issue.CheckId))
            .OrderByDescending(issue => issue.LastSeenAt).ToListAsync(ct);
        var titles = await LoadTitlesAsync(items, ct);
        return Ok(items.Select(issue => MapIssue(issue, titles)).ToList());
    }

    /// <summary>
    /// A report on one problem file for the user to send to the developers: the verdict now, the container layout and
    /// ffprobe's reading. Names are left out unless asked for; the report reads the file, so it needs file access.
    /// </summary>
    [HttpGet("issues/{issueId:long}/diagnostics")]
    // A method-level requirement replaces the controller's, so system.read is repeated here.
    [RequiresPermission(Permissions.SystemRead, Permissions.FilesRead)]
    public async Task<ActionResult<FileHealthDiagnosticsResponse>> GetDiagnostics(long issueId, [FromQuery] bool includeNames = false, CancellationToken ct = default)
    {
        var response = await HttpContext.RequestServices.GetRequiredService<FileHealthDiagnostics>().BuildAsync(issueId, includeNames, ct);
        return response is null ? NotFound() : Ok(response);
    }

    [HttpPost("issues/{issueId:long}/ignore")]
    [RequiresPermission(Permissions.LibraryClean)]
    public async Task<IActionResult> IgnoreIssue(long issueId, CancellationToken ct)
    {
        var issue = await db.FileHealthIssues.FirstOrDefaultAsync(item => item.Id == issueId, ct);
        if (issue is null) return NotFound();
        if (issue.Status == FileHealthIssueStatus.Resolved) return Conflict(new { message = "The issue is already resolved." });
        issue.Status = FileHealthIssueStatus.Ignored;
        issue.IgnoredAt = DateTime.UtcNow;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpDelete("issues/{issueId:long}/ignore")]
    [RequiresPermission(Permissions.LibraryClean)]
    public async Task<IActionResult> RestoreIssue(long issueId, CancellationToken ct)
    {
        var issue = await db.FileHealthIssues.FirstOrDefaultAsync(item => item.Id == issueId, ct);
        if (issue is null) return NotFound();
        if (issue.Status != FileHealthIssueStatus.Ignored) return Conflict(new { message = "The issue is not ignored." });
        issue.Status = FileHealthIssueStatus.Open;
        issue.IgnoredAt = null;
        await db.SaveChangesAsync(ct);
        return NoContent();
    }

    [HttpPost("issues/{issueId:long}/relink")]
    [RequiresPermission(Permissions.LibraryClean, Permissions.FilesRead)]
    [RequiresUnscopedEntityAccess("read")]
    [RequiresUnscopedEntityAccess("write")]
    public async Task<ActionResult<FileHealthFixResult>> RelinkIssue(long issueId, [FromBody] FileHealthRelinkRequest request, CancellationToken ct)
    {
        if (string.IsNullOrWhiteSpace(request?.NewPath)) return BadRequest(new { message = "A new path is required." });
        var result = await fixService.ApplyAsync(HealthFixIds.RelinkManually,
            new FileHealthFixRequest([issueId], Input: System.Text.Json.JsonSerializer.Serialize(request)), Principal, ct);
        return Ok(result);
    }

    /// <summary>Removing records deletes library data, so it needs the same unscoped access as the clean job.</summary>
    [HttpPost("fixes/remove-record")]
    [RequiresPermission(Permissions.LibraryClean)]
    [RequiresUnscopedEntityAccess("read")]
    [RequiresUnscopedEntityAccess("delete")]
    public Task<ActionResult<FileHealthFixResult>> ApplyRemoveRecord([FromBody] FileHealthFixRequest request, CancellationToken ct)
        => ApplyFixCoreAsync(HealthFixIds.RemoveRecord, request, ct);

    /// <summary>Confirming that a folder is gone deletes the records under it, so it needs the same access as removing records.</summary>
    [HttpPost("fixes/confirm-folder-removed")]
    [RequiresPermission(Permissions.LibraryClean)]
    [RequiresUnscopedEntityAccess("read")]
    [RequiresUnscopedEntityAccess("delete")]
    public Task<ActionResult<FileHealthFixResult>> ApplyConfirmFolderRemoved([FromBody] FileHealthFixRequest request, CancellationToken ct)
        => ApplyFixCoreAsync(HealthFixIds.ConfirmFolderRemoved, request, ct);

    [HttpPost("fixes/{fixId}")]
    [RequiresPermission(Permissions.JobsRun)]
    [RequiresUnscopedEntityAccess("read")]
    [RequiresUnscopedEntityAccess("write")]
    public async Task<ActionResult<FileHealthFixResult>> ApplyFix(string fixId, [FromBody] FileHealthFixRequest request, CancellationToken ct)
    {
        if (fixId is HealthFixIds.RemoveRecord or HealthFixIds.ConfirmFolderRemoved)
            return BadRequest(new { message = $"Use the dedicated {fixId} route." });
        return await ApplyFixCoreAsync(fixId, request, ct);
    }

    private async Task<ActionResult<FileHealthFixResult>> ApplyFixCoreAsync(string fixId, FileHealthFixRequest request, CancellationToken ct)
    {
        var descriptor = registry.DescribeFix(fixId);
        if (descriptor is null) return NotFound(new { message = $"Unknown fix: {fixId}." });
        if (Principal?.Has(descriptor.RequiredPermission) != true && Principal?.Has(Permissions.All) != true)
            return Forbid();
        // Relinking names paths, so it needs file read access on every route that can reach it.
        if (fixId == HealthFixIds.RelinkManually && !CanReadFiles)
            return Forbid();
        if (descriptor.RequiresInput && string.IsNullOrWhiteSpace(request.Input))
            return BadRequest(new { message = "This fix requires input." });
        if (!request.All && request.IssueIds is not { Count: > 0 })
            return BadRequest(new { message = "Select at least one issue." });
        var result = await fixService.ApplyAsync(fixId, request, Principal, ct);
        return result.JobId is null ? Ok(result) : Accepted(result);
    }

    private async Task<FileHealthStatusCounts> CountStatusesAsync(FileHealthIssueFilter filter, CancellationToken ct)
    {
        var unfiltered = FileHealthIssueQuery.Apply(db.FileHealthIssues.AsNoTracking(), filter with { Status = null, FixFailed = null }, searchPaths: CanReadFiles, DisabledCheckIds);
        var rows = await unfiltered.GroupBy(issue => new { issue.Status, FixFailed = issue.LastFixStatus == FileHealthFixStatus.Failed })
            .Select(group => new { group.Key.Status, group.Key.FixFailed, Count = group.Count() }).ToListAsync(ct);
        return new FileHealthStatusCounts(
            rows.Where(row => row.Status == FileHealthIssueStatus.Open).Sum(row => row.Count),
            rows.Where(row => row.Status == FileHealthIssueStatus.Ignored).Sum(row => row.Count),
            rows.Where(row => row.Status == FileHealthIssueStatus.Resolved).Sum(row => row.Count),
            rows.Where(row => row.Status == FileHealthIssueStatus.Open && row.FixFailed).Sum(row => row.Count));
    }

    private async Task<Dictionary<(string Kind, int Id), string?>> LoadTitlesAsync(IReadOnlyList<FileHealthIssue> issues, CancellationToken ct)
    {
        var titles = new Dictionary<(string, int), string?>();
        foreach (var group in issues.GroupBy(issue => issue.EntityKind))
        {
            var ids = group.Select(issue => issue.EntityId).Distinct().ToArray();
            var rows = group.Key switch
            {
                HealthEntityKinds.Video => await db.Videos.AsNoTracking().Where(item => ids.Contains(item.Id)).Select(item => new { item.Id, item.Title }).ToListAsync(ct),
                HealthEntityKinds.Image => await db.Images.AsNoTracking().Where(item => ids.Contains(item.Id)).Select(item => new { item.Id, item.Title }).ToListAsync(ct),
                HealthEntityKinds.Audio => await db.Audios.AsNoTracking().Where(item => ids.Contains(item.Id)).Select(item => new { item.Id, item.Title }).ToListAsync(ct),
                HealthEntityKinds.Text => await db.TextDocuments.AsNoTracking().Where(item => ids.Contains(item.Id)).Select(item => new { item.Id, item.Title }).ToListAsync(ct),
                HealthEntityKinds.Gallery => await db.Galleries.AsNoTracking().Where(item => ids.Contains(item.Id)).Select(item => new { item.Id, item.Title }).ToListAsync(ct),
                _ => [],
            };
            foreach (var row in rows) titles[(group.Key, row.Id)] = row.Title;
        }
        return titles;
    }

    private FileHealthIssueView MapIssue(FileHealthIssue issue, IReadOnlyDictionary<(string Kind, int Id), string?> titles)
    {
        var title = titles.TryGetValue((issue.EntityKind, issue.EntityId), out var found) ? found : null;
        var fileName = issue.Path is null ? null : System.IO.Path.GetFileName(issue.Path);
        // Detail and errors quote ffprobe, IO errors and fix outcomes, which name full paths.
        var redactor = CanReadFiles ? PathRedactor.None : new PathRedactor([issue.Path], fileName ?? "[file]", LibraryFolders);
        return new FileHealthIssueView(
            issue.Id,
            issue.CheckId,
            issue.EntityKind,
            issue.EntityId,
            issue.FileId == 0 ? null : issue.FileId,
            string.IsNullOrWhiteSpace(title) ? fileName : title,
            issue.Code,
            CanReadFiles ? issue.Path : fileName,
            redactor.Text(issue.Detail),
            issue.DataJson,
            issue.ApplicableFixes,
            issue.Status,
            issue.ResolvedReason,
            issue.FirstSeenAt,
            issue.LastSeenAt,
            issue.ResolvedAt,
            issue.IgnoredAt,
            issue.LastFixId is null || issue.LastFixStatus is null ? null
                : new FileHealthLastFix(issue.LastFixId, issue.LastFixStatus.Value, redactor.Text(issue.LastFixError), issue.LastFixAt, issue.FixJobId),
            // Generation failures are not re-checked by runs, so they would never stop looking stale.
            issue.Status == FileHealthIssueStatus.Open && issue.Code != Services.Health.Checks.MissingAssetsHealthCheck.GenerationFailedCode
                && FileHealthSettings.For(config, issue.CheckId).EnabledAt is { } enabledAt && issue.LastSeenAt < enabledAt);
    }

    private IEnumerable<string?> LibraryFolders => config.CovePaths.Select(path => path.Path);

    private FileHealthRunInfo MapRun(FileHealthRun run)
    {
        var redactor = CanReadFiles ? PathRedactor.None : new PathRedactor([], "[file]", [.. run.IncludePaths, .. LibraryFolders]);
        return MapRun(run, redactor);
    }

    private FileHealthRunInfo MapRun(FileHealthRun run, PathRedactor redactor) => new(
        run.Id,
        run.JobId,
        run.Status,
        redactor.Text(run.Error),
        run.CheckIds,
        // Scope folders reveal library layout, so they are only shown to callers who may read paths.
        CanReadFiles ? run.IncludePaths : run.IncludePaths.Select(_ => "…").ToArray(),
        FileHealthRunService.ParseOptions(run.OptionsJson),
        run.CreatedAt,
        run.StartedAt,
        run.CompletedAt,
        run.Checks.OrderBy(check => check.Id).Select(check => new FileHealthRunCheckInfo(
            check.CheckId, check.Status, redactor.Text(check.Error), check.Scanned, check.NewCount, check.StillPresentCount, check.ResolvedCount, check.StartedAt, check.CompletedAt)).ToList());
}
