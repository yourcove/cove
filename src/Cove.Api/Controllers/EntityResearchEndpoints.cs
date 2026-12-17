using Cove.Api.Services;
using Cove.Api.Services.Matching;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.AspNetCore.Mvc;

namespace Cove.Api.Controllers;

/// <summary>
/// The Research endpoints performers, studios and tags share. Each controller keeps its own routes
/// and permissions and hands the work here, so the three behave alike.
/// </summary>
internal static class EntityResearchEndpoints
{
    /// <summary>
    /// What Research finds for the entity right now, without applying or storing anything. With a
    /// term, a search for those words. The endpoints, in order of preference, limit and order the
    /// servers; all configured ones otherwise.
    /// </summary>
    public static async Task<ActionResult<EntityResearchPreviewDto<TMatch>>> PreviewAsync<TEntity, TMatch>(
        ControllerBase controller,
        CoveContext db,
        MetadataServerService servers,
        EntityResearchAdapter<TEntity, TMatch> adapter,
        TEntity? entity,
        string? term,
        string[]? endpoint,
        CancellationToken ct)
        where TEntity : class
    {
        if (entity == null)
            return controller.NotFound();

        var endpoints = (endpoint ?? [])
            .Select(value => value.Trim())
            .Where(value => value.Length > 0)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToList();
        var unknown = endpoints.FirstOrDefault(value => !servers.ConfiguredEndpoints.Contains(value, StringComparer.OrdinalIgnoreCase));
        if (unknown != null)
            return controller.BadRequest(new { message = $"Configured metadata-server endpoint not found: {unknown}" });

        var order = endpoints.Count > 0 ? endpoints : servers.ConfiguredEndpoints.ToList();
        return controller.Ok(await new EntityResearch<TEntity, TMatch>(db, servers, adapter).PreviewAsync(entity, order, term, ct));
    }

    /// <summary>What the last research run found for the entity; no content when it has not been researched.</summary>
    public static async Task<ActionResult<EntityMatchResultDto>> MatchResultAsync<TEntity, TMatch>(
        ControllerBase controller,
        CoveContext db,
        MetadataServerService servers,
        EntityResearchAdapter<TEntity, TMatch> adapter,
        int id,
        CancellationToken ct)
        where TEntity : class
    {
        if (!await ExistsAsync(db, adapter, id, ct))
            return controller.NotFound();

        var result = await new EntityResearch<TEntity, TMatch>(db, servers, adapter).GetResultAsync(id, ct);
        return result == null ? controller.NoContent() : controller.Ok(result);
    }

    /// <summary>Marks a candidate as not a match for the entity. Later research runs and searches honour it.</summary>
    public static async Task<IActionResult> RejectAsync<TEntity, TMatch>(
        ControllerBase controller,
        CoveContext db,
        MetadataServerService servers,
        EntityResearchAdapter<TEntity, TMatch> adapter,
        int id,
        VideoMatchRejectionDto dto,
        CancellationToken ct)
        where TEntity : class
    {
        var endpoint = dto.Endpoint.Trim();
        var remoteId = dto.RemoteId.Trim();
        if (endpoint.Length == 0 || remoteId.Length == 0)
            return controller.BadRequest(new { message = "A rejection needs the candidate's endpoint and id." });
        if (!await ExistsAsync(db, adapter, id, ct))
            return controller.NotFound();

        await new EntityResearch<TEntity, TMatch>(db, servers, adapter).RejectAsync(id, endpoint, remoteId, ct);
        return controller.NoContent();
    }

    /// <summary>Takes back a "not a match".</summary>
    public static async Task<IActionResult> RestoreAsync<TEntity, TMatch>(
        ControllerBase controller,
        CoveContext db,
        MetadataServerService servers,
        EntityResearchAdapter<TEntity, TMatch> adapter,
        int id,
        string? endpoint,
        string? remoteId,
        CancellationToken ct)
        where TEntity : class
    {
        if (!await ExistsAsync(db, adapter, id, ct))
            return controller.NotFound();

        await new EntityResearch<TEntity, TMatch>(db, servers, adapter).RestoreAsync(id, (endpoint ?? string.Empty).Trim(), (remoteId ?? string.Empty).Trim(), ct);
        return controller.NoContent();
    }

    /// <summary>
    /// Queues a research run of the selected entities after checking the caller may write each one.
    /// </summary>
    public static async Task<ActionResult<EntityResearchQueuedDto>> QueueAsync<TEntity, TMatch>(
        ControllerBase controller,
        EntityResearchAdapter<TEntity, TMatch> adapter,
        IReadOnlyList<int> ids,
        string permission,
        IEnumerable<string>? sources,
        string? endpoint,
        int? minConfidence,
        bool refreshLinked,
        IEnumerable<string>? excludeFields,
        bool createParentStudios,
        CancellationToken ct)
        where TEntity : class
    {
        if (ids.Count == 0)
            return controller.BadRequest(new { message = $"No {adapter.Plural} selected" });

        var services = controller.HttpContext.RequestServices;
        var principal = services.GetRequiredService<ICurrentPrincipalAccessor>().Current;
        if (principal == null)
            return controller.Forbid();

        var authorization = services.GetRequiredService<IAuthorizationService>();
        foreach (var id in ids)
        {
            var result = await authorization.AuthorizeAsync(principal, permission, new EntityRef(adapter.Kind, id.ToString(System.Globalization.CultureInfo.InvariantCulture)), ct);
            if (!result.Allowed)
                return controller.Forbid();
        }

        var jobs = services.GetRequiredService<EntityResearchJobService>();
        EntityResearchOptions options;
        try
        {
            options = jobs.BuildOptions(sources, endpoint, minConfidence, refreshLinked, excludeFields, createParentStudios);
        }
        catch (ArgumentException exception)
        {
            return controller.BadRequest(new { message = exception.Message });
        }

        var run = jobs.Queue(adapter, ids, options, JobOwner.FromPrincipal(principal));
        return controller.Ok(new EntityResearchQueuedDto { JobId = run.JobId, RunId = run.RunId, ItemCount = ids.Count });
    }

    /// <summary>
    /// After a person applied a record and it was saved: adds the same record on the other servers the
    /// way a run does and marks the stored result applied. Returns what could not be done in full.
    /// </summary>
    public static async Task<IReadOnlyList<string>> CompleteManualApplyAsync<TEntity, TMatch>(
        ControllerBase controller,
        CoveContext db,
        MetadataServerService servers,
        EntityResearchAdapter<TEntity, TMatch> adapter,
        TEntity entity,
        string endpoint,
        string remoteId,
        IReadOnlyList<MatchServerRecordDto>? alsoOn,
        CancellationToken ct)
        where TEntity : class
    {
        var jobs = controller.HttpContext.RequestServices.GetRequiredService<EntityResearchJobService>();
        var (warnings, failure) = await new EntityResearch<TEntity, TMatch>(db, servers, adapter)
            .CompleteManualApplyAsync(entity, endpoint, remoteId, alsoOn, jobs.ManualApplyOptions(), ct);
        if (failure != null)
            warnings.Add($"{failure.Source}'s record could not be added: {failure.Message}");
        return warnings;
    }

    private static async Task<bool> ExistsAsync<TEntity, TMatch>(CoveContext db, EntityResearchAdapter<TEntity, TMatch> adapter, int id, CancellationToken ct)
        where TEntity : class
        => await Microsoft.EntityFrameworkCore.EntityFrameworkQueryableExtensions.AnyAsync(adapter.ExistingIds(db, [id]), ct);
}
