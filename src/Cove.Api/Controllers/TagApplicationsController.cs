using System.Globalization;
using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Data;
using Cove.Data.Repositories;

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

using IAuthorizationService = Cove.Core.Auth.IAuthorizationService;

namespace Cove.Api.Controllers;

[ApiController]
[Route("api/tagapplications")]
[RequiresPermission(Permissions.TagsRead)]
public sealed class TagApplicationsController(
    TagApplicationService service,
    CoveContext db,
    IAuthorizationService authorizationService,
    ICurrentPrincipalAccessor principalAccessor) : ControllerBase
{
    [HttpGet]
    public async Task<ActionResult<IReadOnlyList<TagApplicationDto>>> List(
        [FromQuery] string? hostType,
        [FromQuery] int? hostId,
        [FromQuery] string? contextType,
        [FromQuery] int? contextId,
        CancellationToken ct)
    {
        var applications = await service.BuildQuery(hostType, hostId, contextType, contextId)
            .OrderBy(item => item.ContextType)
            .ThenBy(item => item.ContextId)
            .ThenBy(item => item.Tag!.TagGroupId.HasValue ? 0 : 1)
            .ThenBy(item => item.Tag!.TagGroup != null ? item.Tag.TagGroup.SortOrder : int.MaxValue)
            .ThenBy(item => NaturalSort.Key(item.Tag!.TagGroup != null ? item.Tag.TagGroup.Name : null))
            .ThenBy(item => NaturalSort.Key(item.Tag!.SortName ?? item.Tag.Name))
            .ThenBy(item => item.TagId)
            .ToListAsync(ct);

        var favorites = await EngagementQueryHelpers.GetCatalogFavoritesAsync(db, ct);
        return Ok(applications.Select(application => Map(application, favorites)).ToList());
    }

    [HttpPost]
    [RequiresPermission(Permissions.TagsWrite)]
    public async Task<ActionResult<TagApplicationDto>> Create([FromBody] TagApplicationCreateDto dto, CancellationToken ct)
    {
        // A performer occurrence's tag is linked to the item as well, so adding one edits the item.
        if (TagApplicationService.NormalizeContextType(dto.ContextType) == PerformerOccurrenceTags.ContextType
            && TagApplicationService.TryParseHostType(dto.HostType, out var hostType)
            && PerformerOccurrenceTags.HostWriteAccess(hostType) is { } access)
        {
            var decision = await authorizationService.AuthorizeAsync(
                principalAccessor.Current,
                access.Permission,
                new EntityRef(access.EntityKind, dto.HostId.ToString(CultureInfo.InvariantCulture)),
                ct);
            if (!decision.Allowed)
            {
                return StatusCode(StatusCodes.Status403Forbidden, new
                {
                    code = "FORBIDDEN",
                    message = "Tagging a performer's occurrence also tags the item, which requires permission to edit it.",
                });
            }
        }

        try
        {
            var application = await service.AddAsync(dto, ct);
            var favorites = await EngagementQueryHelpers.GetCatalogFavoritesAsync(db, ct);
            return CreatedAtAction(nameof(List), new { hostType = application.HostType.ToString(), hostId = application.HostId }, Map(application, favorites));
        }
        catch (TagApplicationValidationException ex)
        {
            return StatusCode(ex.StatusCode, new { message = ex.Message });
        }
    }

    [HttpDelete("{id:int}")]
    [RequiresPermission(Permissions.TagsWrite)]
    public async Task<IActionResult> Delete(int id, CancellationToken ct)
    {
        var application = await service.DeleteAsync(id, ct);
        return application == null ? NotFound() : NoContent();
    }

    /// <summary>
    /// "Report incorrect detection": removes the AI's host-level tag applications for one (host, tag)
    /// so a wrongly-derived tag drops off this host. Leaves the global threshold and timeline segments
    /// untouched. Use this only for genuine AI mistakes — the "tag is correct but too minor" case is a
    /// threshold adjustment, not a deletion.
    /// </summary>
    [HttpDelete("host/{hostType}/{hostId:int}/tag/{tagId:int}")]
    [RequiresPermission(Permissions.TagsWrite)]
    public async Task<IActionResult> DeleteForHostTag(string hostType, int hostId, int tagId, CancellationToken ct)
    {
        try
        {
            var deleted = await service.DeleteHostTagApplicationsAsync(hostType, hostId, tagId, ct);
            return deleted == 0 ? NotFound() : NoContent();
        }
        catch (TagApplicationValidationException ex)
        {
            return StatusCode(ex.StatusCode, new { message = ex.Message });
        }
    }

    public static TagApplicationDto Map(TagApplication application, CatalogFavorites favorites)
    {
        var tag = application.Tag ?? new Tag { Id = application.TagId, Name = $"Tag #{application.TagId}" };
        return new TagApplicationDto(
            application.Id,
            application.HostType.ToString().ToLowerInvariant(),
            application.HostId,
            application.ContextType,
            application.ContextId,
            MapTag(tag, favorites),
            application.SourceKey,
            string.IsNullOrWhiteSpace(application.SourceRunId) ? null : application.SourceRunId,
            string.IsNullOrWhiteSpace(application.ModelKey) ? null : application.ModelKey,
            application.Confidence,
            application.TotalDurationSec,
            application.HostDurationSec,
            application.CreatedAt.ToString("o"));
    }

    private static TagDto MapTag(Tag tag, CatalogFavorites favorites)
        => new(
            tag.Id,
            tag.Name,
            tag.Description,
            favorites.IsTag(tag.Id),
            tag.Aliases.Select(alias => alias.Alias).ToList(),
            tag.ShowAsSegment,
            tag.SegmentColorOverride,
            tag.SegmentLaneOverride,
            null,
            tag.Color,
            tag.TagGroupId,
            tag.TagGroup?.Name,
            tag.TagGroup?.Color,
            tag.MinOccurrenceSec,
            tag.MinOccurrencePercent,
            HasImage: tag.ImageOverrideBlobId != null || tag.ImageBlobId != null)
        {
            TagGroupSortOrder = tag.TagGroup?.SortOrder,
            SortName = tag.SortName,
        };
}
