using System.Globalization;
using System.Text.Json;
using Cove.Api.Helpers;
using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Enums;
using Cove.Core.Events;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Controllers;

[ApiController]
[Route("api/groups/{groupId:int}")]
[RequiresPermission(Permissions.GroupsRead)]
[RequiresEntityAccess(EntityKinds.Group, Permissions.GroupsRead, RouteValueName = "groupId")]
public class GroupItemsController(
    CoveContext db,
    SegmentSpanResolver spanResolver,
    Cove.Core.Auth.IAuthorizationService authorizationService,
    ICurrentPrincipalAccessor principalAccessor,
    DynamicGroupResolver? dynamicGroups = null,
    IEventBus? eventBus = null) : ControllerBase
{
    [HttpGet("items")]
    [AllowShareLinkAccess]
    public async Task<ActionResult<IReadOnlyList<GroupItemDto>>> List(int groupId, CancellationToken ct)
    {
        var group = await db.Groups.AsNoTracking().FirstOrDefaultAsync(item => item.Id == groupId, ct);
        if (group is null)
            return NotFound();

        if (group.Kind == GroupKind.Dynamic && dynamicGroups is not null)
            return Ok(await dynamicGroups.ResolveDtosAsync(groupId, forceRefresh: false, ct));

        var items = await db.GroupItems.AsNoTracking()
            .Include(item => item.Video).ThenInclude(video => video!.Files)
            .Include(item => item.Image)
            .Include(item => item.ChildGroup)
            .Where(item => item.GroupId == groupId)
            .OrderBy(item => item.OrderIndex)
            .ThenBy(item => item.Id)
            .ToListAsync(ct);

        return Ok(items.Select(MapItem).ToList());
    }

    [HttpGet("items/page")]
    [AllowShareLinkAccess]
    public async Task<ActionResult<PaginatedResponse<GroupItemDto>>> ListPage(
        int groupId,
        [FromQuery] int page = 1,
        [FromQuery] int perPage = 40,
        [FromQuery] string? sort = null,
        [FromQuery] string? direction = null,
        [FromQuery] string? q = null,
        CancellationToken ct = default)
    {
        var group = await db.Groups.AsNoTracking().FirstOrDefaultAsync(item => item.Id == groupId, ct);
        if (group is null)
            return NotFound();

        var findFilter = new FindFilter
        {
            Page = page,
            PerPage = perPage,
            Sort = sort,
            Q = q,
            Direction = string.Equals(direction, "desc", StringComparison.OrdinalIgnoreCase) ? SortDirection.Desc : SortDirection.Asc,
        };

        if (group.Kind != GroupKind.Dynamic)
        {
            var staticQuery = db.GroupItems.AsNoTracking()
                .Include(item => item.Video).ThenInclude(video => video!.Files)
                .Include(item => item.Image)
                .Include(item => item.ChildGroup)
                .Where(item => item.GroupId == groupId);

            if (!string.IsNullOrWhiteSpace(findFilter.Q))
            {
                var searchText = findFilter.Q.Trim();
                staticQuery = staticQuery.Where(item =>
                    (item.Title != null && EF.Functions.ILike(item.Title, $"%{searchText}%"))
                    || (item.Video != null && item.Video.Title != null && EF.Functions.ILike(item.Video.Title, $"%{searchText}%"))
                    || (item.Image != null && item.Image.Title != null && EF.Functions.ILike(item.Image.Title, $"%{searchText}%"))
                    || (item.ChildGroup != null && EF.Functions.ILike(item.ChildGroup.Name, $"%{searchText}%")));
            }

            var totalCount = await staticQuery.CountAsync(ct);
            var desc = findFilter.Direction == SortDirection.Desc;
            staticQuery = (findFilter.Sort ?? "order") switch
            {
                "title" => desc
                    ? staticQuery.OrderByDescending(item => NaturalSort.Key(item.Title ?? item.Video!.Title ?? item.Image!.Title ?? item.ChildGroup!.Name)).ThenByDescending(item => item.Id)
                    : staticQuery.OrderBy(item => NaturalSort.Key(item.Title ?? item.Video!.Title ?? item.Image!.Title ?? item.ChildGroup!.Name)).ThenBy(item => item.Id),
                "kind" => desc
                    ? staticQuery.OrderByDescending(item => item.Kind).ThenByDescending(item => item.OrderIndex)
                    : staticQuery.OrderBy(item => item.Kind).ThenBy(item => item.OrderIndex),
                "created_at" => desc
                    ? staticQuery.OrderByDescending(item => item.CreatedAt).ThenByDescending(item => item.Id)
                    : staticQuery.OrderBy(item => item.CreatedAt).ThenBy(item => item.Id),
                _ => desc
                    ? staticQuery.OrderByDescending(item => item.OrderIndex).ThenByDescending(item => item.Id)
                    : staticQuery.OrderBy(item => item.OrderIndex).ThenBy(item => item.Id),
            };

            var safePage = Math.Max(1, findFilter.Page);
            var infinitePageSize = findFilter.PerPage <= 0;
            var safePerPage = infinitePageSize ? totalCount : Math.Clamp(findFilter.PerPage, 1, 1000);
            var itemsQuery = staticQuery.Skip(infinitePageSize ? 0 : (safePage - 1) * safePerPage);
            if (!infinitePageSize)
                itemsQuery = itemsQuery.Take(safePerPage);

            var items = await itemsQuery.ToListAsync(ct);

            return Ok(new PaginatedResponse<GroupItemDto>(items.Select(MapItem).ToList(), totalCount, safePage, infinitePageSize ? 0 : safePerPage));
        }

        if (dynamicGroups is null)
            return Ok(new PaginatedResponse<GroupItemDto>([], 0, Math.Max(1, page), Math.Clamp(perPage, 1, 1000)));

        return Ok(await dynamicGroups.ResolvePageDtosAsync(groupId, findFilter, forceRefresh: false, ct));
    }

    [HttpPost("items")]
    [RequiresPermission(Permissions.GroupsWrite)]
    [RequiresEntityAccess(EntityKinds.Group, Permissions.GroupsWrite, RouteValueName = "groupId")]
    public async Task<ActionResult<GroupItemDto>> Create(int groupId, [FromBody] GroupItemCreateDto dto, CancellationToken ct)
    {
        var requestedHostId = dto.HostId ?? dto.VideoId;
        if (requestedHostId.HasValue)
            await EnsureHostReadableAsync(NormalizeHostType(dto.HostType, dto.Kind), requestedHostId.Value, ct);
        var group = await GetGroupForStaticItemWriteAsync(groupId, ct);
        if (group is null)
            return NotFound();
        if (group.Kind == GroupKind.Dynamic)
            return BadRequest("Dynamic groups resolve their items from a query. Snapshot the group before editing items.");

        var host = await ResolveCreateHostAsync(groupId, dto, ct);
        if (host.Error is not null)
            return BadRequest(host.Error);
        if (!GroupAllowsHost(group, host.HostType))
            return BadRequest($"This group does not allow {host.HostType} items.");

        var validationError = ValidateItemRange(dto.Kind, dto.StartSec, dto.EndSec);
        if (validationError is not null)
            return BadRequest(validationError);

        // The position counts sub-groups too: they share the items' sequence.
        var insertIndex = GroupContentOrder.MakeRoom(await GroupContentOrder.LoadAsync(db, groupId, ct), dto.OrderIndex);

        var item = new GroupItem
        {
            GroupId = groupId,
            OrderIndex = insertIndex,
            Kind = dto.Kind,
            HostType = host.HostType,
            HostId = host.HostId,
            VideoId = host.VideoId,
            ImageId = host.ImageId,
            ChildGroupId = host.ChildGroupId,
            StartSec = dto.Kind == GroupItemKind.Video ? null : dto.StartSec,
            EndSec = dto.Kind == GroupItemKind.Video ? null : dto.EndSec,
            Title = NormalizeOptionalText(dto.Title) ?? host.DisplayTitle,
            Notes = NormalizeOptionalText(dto.Notes),
            SourceSpanKey = NormalizeOptionalText(dto.SourceSpanKey),
            SourceProfileId = dto.SourceProfileId,
            SourceQueryJson = NormalizeOptionalText(dto.SourceQueryJson),
        };

        db.GroupItems.Add(item);
        await db.SaveChangesAsync(ct);
        PublishGroupUpdate(groupId);
        await LoadItemReferencesAsync(item, ct);

        return CreatedAtAction(nameof(List), new { groupId }, MapItem(item));
    }

    private async Task EnsureHostReadableAsync(string hostType, int hostId, CancellationToken ct)
    {
        var normalizedHostType = hostType.Trim().ToLowerInvariant();
        var permission = normalizedHostType switch
        {
            EntityKinds.Video => Permissions.VideosRead,
            EntityKinds.Audio => Permissions.AudiosRead,
            EntityKinds.Text => Permissions.TextsRead,
            EntityKinds.Image => Permissions.ImagesRead,
            EntityKinds.Performer => Permissions.PerformersRead,
            EntityKinds.Group => Permissions.GroupsRead,
            EntityKinds.Studio => Permissions.StudiosRead,
            EntityKinds.Tag => Permissions.TagsRead,
            EntityKinds.Gallery => Permissions.GalleriesRead,
            EntityKinds.Face => Permissions.FacesRead,
            EntityKinds.Segment => Permissions.SegmentsRead,
            _ => null,
        };
        if (permission is null)
            return;

        var principal = principalAccessor.Current
            ?? throw new UnauthorizedException();
        var result = await authorizationService.AuthorizeAsync(
            principal,
            permission,
            EntityRef.Of(normalizedHostType, hostId),
            ct);
        if (!result.Allowed)
            throw new ForbiddenException(
                result.Reason ?? "The group item host is not accessible.",
                permission,
                EntityRef.Of(normalizedHostType, hostId));

        if (normalizedHostType == EntityKinds.Segment
            && !await db.VisibleSegments().AnyAsync(segment => segment.Id == hostId, ct))
            throw new ForbiddenException(
                "The group item segment host is not accessible through its parent media.",
                permission,
                EntityRef.Of(normalizedHostType, hostId));
    }

    [HttpPut("items/{id:int}")]
    [RequiresPermission(Permissions.GroupsWrite)]
    [RequiresEntityAccess(EntityKinds.Group, Permissions.GroupsWrite, RouteValueName = "groupId")]
    public async Task<ActionResult<GroupItemDto>> Update(int groupId, int id, [FromBody] GroupItemUpdateDto dto, CancellationToken ct)
    {
        var group = await GetGroupForStaticItemWriteAsync(groupId, ct);
        if (group is null)
            return NotFound();
        if (group.Kind == GroupKind.Dynamic)
            return BadRequest("Dynamic groups resolve their items from a query. Snapshot the group before editing items.");

        var item = await db.GroupItems
            .Include(entry => entry.Video)
            .FirstOrDefaultAsync(entry => entry.GroupId == groupId && entry.Id == id, ct);
        if (item is null)
            return NotFound();

        var validationError = ValidateItemRange(dto.Kind, dto.StartSec, dto.EndSec);
        if (validationError is not null)
            return BadRequest(validationError);

        var others = (await GroupContentOrder.LoadAsync(db, groupId, ct)).Where(slot => slot.Item?.Id != id).ToList();
        item.OrderIndex = GroupContentOrder.MakeRoom(others, dto.OrderIndex);

        item.Kind = dto.Kind;
        item.StartSec = dto.Kind == GroupItemKind.Video ? null : dto.StartSec;
        item.EndSec = dto.Kind == GroupItemKind.Video ? null : dto.EndSec;
        item.Title = NormalizeOptionalText(dto.Title);
        item.Notes = NormalizeOptionalText(dto.Notes);

        await db.SaveChangesAsync(ct);
        PublishGroupUpdate(groupId);
        return Ok(MapItem(item));
    }

    [HttpDelete("items/{id:int}")]
    [RequiresPermission(Permissions.GroupsWrite)]
    [RequiresEntityAccess(EntityKinds.Group, Permissions.GroupsWrite, RouteValueName = "groupId")]
    public async Task<IActionResult> Delete(int groupId, int id, CancellationToken ct)
    {
        var group = await GetGroupForStaticItemWriteAsync(groupId, ct);
        if (group is null)
            return NotFound();
        if (group.Kind == GroupKind.Dynamic)
            return BadRequest("Dynamic groups resolve their items from a query. Snapshot the group before editing items.");

        var item = await db.GroupItems.FirstOrDefaultAsync(entry => entry.GroupId == groupId && entry.Id == id, ct);
        if (item is null)
            return NotFound();

        db.GroupItems.Remove(item);
        await ReindexItemsAsync(groupId, [item.Id], ct);
        await db.SaveChangesAsync(ct);
        PublishGroupUpdate(groupId);
        return NoContent();
    }

    [HttpPost("items/remove-hosts")]
    [RequiresPermission(Permissions.GroupsWrite)]
    [RequiresEntityAccess(EntityKinds.Group, Permissions.GroupsWrite, RouteValueName = "groupId")]
    public async Task<IActionResult> RemoveHosts(int groupId, [FromBody] GroupItemsRemoveHostsDto dto, CancellationToken ct)
    {
        var group = await GetGroupForStaticItemWriteAsync(groupId, ct);
        if (group is null)
            return NotFound();
        if (group.Kind == GroupKind.Dynamic)
            return BadRequest("Dynamic groups resolve their items from a query. Snapshot the group before editing items.");

        var hostIds = dto.HostIds.Where(id => id > 0).Distinct().ToArray();
        if (hostIds.Length == 0)
            return Ok(new { removed = 0 });

        var hostType = NormalizeHostType(null, dto.Kind);
        foreach (var hostId in hostIds)
            await EnsureHostReadableAsync(hostType, hostId, ct);
        var items = await db.GroupItems.IgnoreQueryFilters()
            .Where(item => item.GroupId == groupId && item.Kind == dto.Kind && item.HostType.ToLower() == hostType && hostIds.Contains(item.HostId))
            .ToListAsync(ct);

        if (items.Count == 0)
            return Ok(new { removed = 0 });

        var removedItemIds = items.Select(item => item.Id).ToArray();
        db.GroupItems.RemoveRange(items);
        await ReindexItemsAsync(groupId, removedItemIds, ct);
        await db.SaveChangesAsync(ct);
        PublishGroupUpdate(groupId);
        return Ok(new { removed = items.Count });
    }

    [HttpPut("items/reorder")]
    [RequiresPermission(Permissions.GroupsWrite)]
    [RequiresEntityAccess(EntityKinds.Group, Permissions.GroupsWrite, RouteValueName = "groupId")]
    public async Task<IActionResult> Reorder(int groupId, [FromBody] GroupItemsReorderDto dto, CancellationToken ct)
    {
        var group = await GetGroupForStaticItemWriteAsync(groupId, ct);
        if (group is null)
            return NotFound();
        if (group.Kind == GroupKind.Dynamic)
            return BadRequest("Dynamic groups resolve their items from a query. Snapshot the group before editing items.");

        var items = await db.GroupItems.IgnoreQueryFilters()
            .Where(item => item.GroupId == groupId)
            .OrderBy(item => item.OrderIndex)
            .ThenBy(item => item.Id)
            .ToListAsync(ct);
        if (dto.Ids.Count == 0)
            return BadRequest("Reorder payload must contain at least one group item.");

        var duplicateIds = dto.Ids.GroupBy(id => id).Where(group => group.Count() > 1).Select(group => group.Key).ToList();
        if (duplicateIds.Count > 0)
            return BadRequest("Reorder payload must not contain duplicate group items.");

        var expectedIds = items.Select(item => item.Id).ToHashSet();
        var actualIds = dto.Ids.OrderBy(id => id).ToList();
        if (actualIds.Any(id => !expectedIds.Contains(id)))
            return BadRequest("Reorder payload contains a group item that is not in this group.");
        foreach (var item in items.Where(item => dto.Ids.Contains(item.Id)))
            await EnsureHostReadableAsync(item.HostType, item.HostId, ct);

        var orderedItems = items.ToList();
        if (dto.Ids.Count != items.Count)
        {
            var movingIds = dto.Ids.ToHashSet();
            orderedItems = orderedItems.Where(item => !movingIds.Contains(item.Id)).ToList();
            var movingItems = dto.Ids.Select(id => items.First(item => item.Id == id)).ToList();
            var insertIndex = Math.Clamp(dto.StartIndex, 0, orderedItems.Count);
            orderedItems.InsertRange(insertIndex, movingItems);
        }
        else
        {
            orderedItems = dto.Ids.Select(id => items.First(item => item.Id == id)).ToList();
        }

        // Items move among the places items hold; a sub-group between them stays where it is.
        var contents = await GroupContentOrder.LoadAsync(db, groupId, ct);
        var slotsByItemId = contents.Where(slot => slot.Item is not null).ToDictionary(slot => slot.Item!.Id);
        GroupContentOrder.Rearrange(contents, orderedItems.Select(item => slotsByItemId[item.Id]).ToList());

        await db.SaveChangesAsync(ct);
        if (items.Count > 0)
            PublishGroupUpdate(groupId);
        return Ok();
    }

    /// <summary>
    /// Reorders a group's items and sub-groups together, which is how a sub-group is placed among the
    /// items.
    /// </summary>
    [HttpPut("contents/reorder")]
    [RequiresPermission(Permissions.GroupsWrite)]
    [RequiresEntityAccess(EntityKinds.Group, Permissions.GroupsWrite, RouteValueName = "groupId")]
    public async Task<IActionResult> ReorderContents(int groupId, [FromBody] GroupContentsReorderDto dto, CancellationToken ct)
    {
        var group = await GetGroupForStaticItemWriteAsync(groupId, ct);
        if (group is null)
            return NotFound();
        if (group.Kind == GroupKind.Dynamic)
            return BadRequest("Dynamic groups resolve their items from a query. Snapshot the group before editing items.");
        if (dto.Entries.Count == 0)
            return BadRequest("Reorder payload must contain at least one item or sub-group.");

        var contents = await GroupContentOrder.LoadAsync(db, groupId, ct);
        var slotsByItemId = contents.Where(slot => slot.Item is not null).ToDictionary(slot => slot.Item!.Id);
        var slotsBySubGroupId = contents.Where(slot => slot.SubGroup is not null).ToDictionary(slot => slot.SubGroup!.SubGroupId);
        var listed = new List<GroupContentSlot>(dto.Entries.Count);
        foreach (var entry in dto.Entries)
        {
            GroupContentSlot? slot;
            switch (entry.Kind?.Trim().ToLowerInvariant())
            {
                case "item":
                    slotsByItemId.TryGetValue(entry.Id, out slot);
                    break;
                case "group":
                    slotsBySubGroupId.TryGetValue(entry.Id, out slot);
                    break;
                default:
                    return BadRequest("Reorder entries must be of kind 'item' or 'group'.");
            }

            if (slot is null)
                return BadRequest("Reorder payload contains an item or sub-group that is not in this group.");
            if (listed.Contains(slot))
                return BadRequest("Reorder payload must not contain duplicates.");
            listed.Add(slot);
        }

        foreach (var slot in listed)
        {
            if (slot.Item is not null)
                await EnsureHostReadableAsync(slot.Item.HostType, slot.Item.HostId, ct);
            else
                await EnsureHostReadableAsync(EntityKinds.Group, slot.SubGroup!.SubGroupId, ct);
        }

        GroupContentOrder.Rearrange(contents, listed);
        await db.SaveChangesAsync(ct);
        PublishGroupUpdate(groupId);
        return Ok();
    }

    [HttpPost("items/from-spans")]
    [RequiresPermission(Permissions.GroupsWrite)]
    [RequiresEntityAccess(EntityKinds.Group, Permissions.GroupsWrite, RouteValueName = "groupId")]
    public async Task<ActionResult<IReadOnlyList<GroupItemDto>>> CreateFromSpans(int groupId, [FromBody] GroupItemsFromSpansDto dto, CancellationToken ct)
    {
        foreach (var videoId in dto.Spans.Where(span => span.VideoId.HasValue).Select(span => span.VideoId!.Value).Distinct())
            await EnsureHostReadableAsync(EntityKinds.Video, videoId, ct);
        var group = await GetGroupForStaticItemWriteAsync(groupId, ct);
        if (group is null)
            return NotFound();
        if (group.Kind == GroupKind.Dynamic)
            return BadRequest("Dynamic groups resolve their items from a query. Snapshot the group before editing items.");
        if (!GroupAllowsHost(group, "video"))
            return BadRequest("This group does not allow video items.");
        if (dto.Spans.Count == 0)
            return Ok(Array.Empty<GroupItemDto>());

        var items = await db.GroupItems
            .Where(item => item.GroupId == groupId)
            .OrderBy(item => item.OrderIndex)
            .ThenBy(item => item.Id)
            .ToListAsync(ct);
        var nextOrderIndex = await GroupContentOrder.NextIndexAsync(db, groupId, ct);
        var createdItems = new List<GroupItem>();

        foreach (var spanInput in dto.Spans)
        {
            if (spanInput.DerivedQuery is { } derivedQuery)
            {
                if (!spanInput.VideoId.HasValue)
                    return BadRequest("VideoId is required when snapshotting a derived query span.");

                var derivedSpans = await spanResolver.QueryVideoAsync(spanInput.VideoId.Value, new SegmentSpanQueryRequestDto(
                    spanInput.ProfileId,
                    derivedQuery.Operator,
                    derivedQuery.Operands,
                    derivedQuery.MergeGapSec,
                    derivedQuery.MinDurationSec), ct);

                var matchingSpans = !string.IsNullOrWhiteSpace(spanInput.SpanKey)
                    ? derivedSpans.Where(span => string.Equals(span.SpanKey, spanInput.SpanKey, StringComparison.Ordinal)).ToList()
                    : derivedSpans.ToList();

                if (matchingSpans.Count == 0)
                    return BadRequest($"Derived span '{spanInput.SpanKey ?? "<query>"}' was not found.");

                var sourceQueryJson = JsonSerializer.Serialize(derivedQuery);
                foreach (var span in matchingSpans)
                {
                    createdItems.Add(new GroupItem
                    {
                        GroupId = groupId,
                        OrderIndex = nextOrderIndex++,
                        Kind = GroupItemKind.VideoRange,
                        HostType = "video",
                        HostId = spanInput.VideoId.Value,
                        VideoId = spanInput.VideoId.Value,
                        StartSec = span.StartSec,
                        EndSec = span.EndSec,
                        Title = NormalizeOptionalText(spanInput.Title) ?? span.TagName ?? span.Kind,
                        SourceSpanKey = span.SpanKey,
                        SourceProfileId = spanInput.ProfileId,
                        SourceQueryJson = sourceQueryJson,
                        SnapshotAt = DateTime.UtcNow,
                    });
                }

                continue;
            }

            GroupItem item;
            if (!string.IsNullOrWhiteSpace(spanInput.SpanKey))
            {
                if (!spanInput.VideoId.HasValue)
                    return BadRequest("VideoId is required when snapshotting a resolved span.");

                var detail = await spanResolver.GetSpanDetailAsync(spanInput.VideoId.Value, spanInput.SpanKey, spanInput.ProfileId, ct);
                if (detail is null)
                    return BadRequest($"Resolved span '{spanInput.SpanKey}' was not found.");

                item = new GroupItem
                {
                    GroupId = groupId,
                    OrderIndex = nextOrderIndex++,
                    Kind = GroupItemKind.VideoRange,
                    HostType = "video",
                    HostId = detail.VideoId,
                    VideoId = detail.VideoId,
                    StartSec = detail.Span.StartSec,
                    EndSec = detail.Span.EndSec,
                    Title = NormalizeOptionalText(spanInput.Title) ?? detail.Span.TagName ?? detail.Span.Kind ?? detail.VideoTitle,
                    SourceSpanKey = detail.Span.SpanKey,
                    SourceProfileId = detail.ProfileId,
                    SourceQueryJson = null,
                    SnapshotAt = DateTime.UtcNow,
                };
            }
            else
            {
                if (!spanInput.VideoId.HasValue)
                    return BadRequest("VideoId is required when creating a group item from manual span input.");
                if (!await VideoExistsAsync(spanInput.VideoId.Value, ct))
                    return BadRequest("Video was not found.");

                var kind = spanInput.StartSec.HasValue || spanInput.EndSec.HasValue ? GroupItemKind.VideoRange : GroupItemKind.Video;
                var validationError = ValidateItemRange(kind, spanInput.StartSec, spanInput.EndSec);
                if (validationError is not null)
                    return BadRequest(validationError);

                item = new GroupItem
                {
                    GroupId = groupId,
                    OrderIndex = nextOrderIndex++,
                    Kind = kind,
                    HostType = "video",
                    HostId = spanInput.VideoId.Value,
                    VideoId = spanInput.VideoId.Value,
                    StartSec = kind == GroupItemKind.Video ? null : spanInput.StartSec,
                    EndSec = kind == GroupItemKind.Video ? null : spanInput.EndSec,
                    Title = NormalizeOptionalText(spanInput.Title),
                    SourceProfileId = spanInput.ProfileId,
                    SourceQueryJson = null,
                    SnapshotAt = DateTime.UtcNow,
                };
            }

            createdItems.Add(item);
        }

        db.GroupItems.AddRange(createdItems);
        await db.SaveChangesAsync(ct);
        if (createdItems.Count > 0)
            PublishGroupUpdate(groupId);

        foreach (var item in createdItems)
            await LoadItemReferencesAsync(item, ct);

        return Ok(createdItems.Select(MapItem).ToList());
    }

    private void PublishGroupUpdate(int groupId)
        => eventBus?.Publish(new EntityEvent(EventType.GroupUpdated, "Group", groupId));

    [HttpGet("playback-manifest")]
    [AllowShareLinkAccess]
    [RequiresPermission(Permissions.StreamRead)]
    public async Task<ActionResult<GroupPlaybackManifestDto>> GetPlaybackManifest(int groupId, CancellationToken ct)
    {
        var group = await db.Groups.AsNoTracking().FirstOrDefaultAsync(item => item.Id == groupId, ct);
        if (group is null)
            return NotFound();

        // Each group plays its contents in order. A sub-group plays, in full, at the place it holds among
        // the items of the group that contains it, and the same goes for the groups inside it.
        var manifest = new List<GroupPlaybackManifestItemDto>();
        var dynamicIdsUsed = 0;
        // A group reached twice plays once, where it is first reached; this also stops a cycle.
        var visited = new HashSet<int> { group.Id };
        await AppendGroupAsync(group, topSubGroup: null, depth: 0);
        return Ok(new GroupPlaybackManifestDto(manifest));

        async Task AppendGroupAsync(Group current, Group? topSubGroup, int depth)
        {
            var own = await BuildGroupManifestAsync(current, dynamicIdsUsed, ct);
            dynamicIdsUsed += own.DynamicIdsUsed;
            var ownItems = topSubGroup is null
                ? own.Items
                : own.Items
                    .Select(item => item with { SourceGroupId = current.Id, SourceGroupName = current.Name, SourceTopGroupId = topSubGroup.Id })
                    .ToList();

            // A dynamic group's contents come from its query; it has no placed sub-groups.
            var subGroups = current.Kind == GroupKind.Dynamic || depth >= MaxPlaybackSubGroupDepth
                ? []
                : await ReadablePlaybackSubGroupsAsync(current.Id, ct);
            if (subGroups.Count == 0)
            {
                manifest.AddRange(ownItems);
                return;
            }

            var itemPlaces = await db.GroupItems.AsNoTracking()
                .Where(item => item.GroupId == current.Id)
                .ToDictionaryAsync(item => item.Id, item => item.OrderIndex, ct);
            var pending = new Queue<(Group SubGroup, int OrderIndex)>(subGroups);
            foreach (var item in ownItems)
            {
                // Sub-groups placed before this item play first; on a shared number the item does.
                var place = itemPlaces[item.GroupItemId];
                while (pending.Count > 0 && pending.Peek().OrderIndex < place)
                    await AppendSubGroupAsync(pending.Dequeue().SubGroup);
                manifest.Add(item);
            }

            while (pending.Count > 0)
                await AppendSubGroupAsync(pending.Dequeue().SubGroup);

            async Task AppendSubGroupAsync(Group subGroup)
            {
                if (visited.Add(subGroup.Id))
                    await AppendGroupAsync(subGroup, topSubGroup ?? subGroup, depth + 1);
            }
        }
    }

    private const int MaxPlaybackSubGroupDepth = 8;

    /// <summary>
    /// A group's direct sub-groups in order, each with the place it holds among the group's contents.
    /// One the caller may not read is left out, and with it everything below it.
    /// </summary>
    private async Task<List<(Group SubGroup, int OrderIndex)>> ReadablePlaybackSubGroupsAsync(int containingGroupId, CancellationToken ct)
    {
        var relations = await db.Set<GroupRelation>().AsNoTracking()
            .Where(relation => relation.ContainingGroupId == containingGroupId && relation.SubGroup != null)
            .OrderBy(relation => relation.OrderIndex)
            .ThenBy(relation => relation.SubGroupId)
            .Select(relation => new { SubGroup = relation.SubGroup!, relation.OrderIndex })
            .ToListAsync(ct);
        if (relations.Count == 0)
            return [];

        var decisions = await authorizationService.AuthorizeManyAsync(
            principalAccessor.Current,
            Permissions.GroupsRead,
            relations.Select(relation => new EntityRef(EntityKinds.Group, relation.SubGroup.Id.ToString(CultureInfo.InvariantCulture))).ToArray(),
            ct);
        return relations
            .Where((_, index) => decisions[index].Allowed)
            .Select(relation => (relation.SubGroup, relation.OrderIndex))
            .ToList();
    }

    /// <summary>
    /// One group's own playable items. Items of a dynamic group have no stored id, so they are numbered
    /// downwards from -1; <paramref name="dynamicIdOffset"/> keeps those numbers unique across the groups
    /// of one manifest.
    /// </summary>
    private async Task<(List<GroupPlaybackManifestItemDto> Items, int DynamicIdsUsed)> BuildGroupManifestAsync(
        Group group,
        int dynamicIdOffset,
        CancellationToken ct)
    {
        var groupId = group.Id;
        if (group.Kind == GroupKind.Dynamic && dynamicGroups is not null)
        {
            var resolved = await dynamicGroups.ResolveAsync(groupId, forceRefresh: false, ct);
            var playable = resolved
                .Where(IsPlayableManifestItem)
                .ToList();
            var segmentIds = playable.Where(IsSegmentManifestItem).Select(item => item.HostId).Distinct().ToArray();
            var segments = await db.VisibleSegments().AsNoTracking()
                .Include(segment => segment.Tag)
                .Where(segment => segmentIds.Contains(segment.Id))
                .ToDictionaryAsync(segment => segment.Id, ct);
            var videoIds = playable.Select(ResolveVideoId)
                .Concat(segments.Values.Where(segment => segment.HostType == SegmentHostType.Video).Select(segment => (int?)segment.HostId))
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .Distinct()
                .ToArray();
            var audioIds = playable.Where(IsAudioManifestItem).Select(item => item.HostId)
                .Concat(segments.Values.Where(segment => segment.HostType == SegmentHostType.Audio).Select(segment => segment.HostId))
                .Distinct()
                .ToArray();
            var imageIds = playable.Select(ResolveImageId)
                .Concat(segments.Values.Where(segment => segment.HostType == SegmentHostType.Image).Select(segment => (int?)segment.HostId))
                .Where(id => id.HasValue)
                .Select(id => id!.Value)
                .Distinct()
                .ToArray();
            var textIds = playable.Where(IsTextManifestItem).Select(item => item.HostId).Distinct().ToArray();
            var videos = await db.Videos.AsNoTracking()
                .Where(video => videoIds.Contains(video.Id))
                .ToDictionaryAsync(video => video.Id, ct);
            await NameUntitledVideosAsync(videos.Values, ct);
            var audios = await db.Audios.AsNoTracking()
                .Include(audio => audio.Files)
                .Where(audio => audioIds.Contains(audio.Id))
                .ToDictionaryAsync(audio => audio.Id, ct);
            var images = await db.Images.AsNoTracking()
                .Include(image => image.Files)
                .Where(image => imageIds.Contains(image.Id))
                .ToDictionaryAsync(image => image.Id, ct);
            var texts = await db.TextDocuments.AsNoTracking()
                .Include(text => text.Files)
                .Where(text => textIds.Contains(text.Id))
                .ToDictionaryAsync(text => text.Id, ct);

            var dynamicManifest = playable
                .Select((item, index) => BuildManifestItem(item, -(dynamicIdOffset + index + 1), videos, audios, images, texts, segments))
                .Where(item => item is not null)
                .Select(item => item!)
                .ToList();

            return (dynamicManifest, playable.Count);
        }

        var items = (await db.GroupItems.AsNoTracking()
            .Where(item => item.GroupId == groupId)
            .OrderBy(item => item.OrderIndex)
            .ThenBy(item => item.Id)
            .ToListAsync(ct))
            .Where(IsPlayableManifestItem)
            .ToList();

        var staticSegmentIds = items.Where(IsSegmentManifestItem).Select(item => item.HostId).Distinct().ToArray();
        var staticSegments = await db.VisibleSegments().AsNoTracking()
            .Include(segment => segment.Tag)
            .Where(segment => staticSegmentIds.Contains(segment.Id))
            .ToDictionaryAsync(segment => segment.Id, ct);
        var staticVideoIds = items.Select(ResolveVideoId)
            .Concat(staticSegments.Values.Where(segment => segment.HostType == SegmentHostType.Video).Select(segment => (int?)segment.HostId))
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
        var staticAudioIds = items.Where(IsAudioManifestItem).Select(item => item.HostId)
            .Concat(staticSegments.Values.Where(segment => segment.HostType == SegmentHostType.Audio).Select(segment => segment.HostId))
            .Distinct()
            .ToArray();
        var staticImageIds = items.Select(ResolveImageId)
            .Concat(staticSegments.Values.Where(segment => segment.HostType == SegmentHostType.Image).Select(segment => (int?)segment.HostId))
            .Where(id => id.HasValue)
            .Select(id => id!.Value)
            .Distinct()
            .ToArray();
        var staticTextIds = items.Where(IsTextManifestItem).Select(item => item.HostId).Distinct().ToArray();
        var staticVideos = await db.Videos.AsNoTracking()
            .Where(video => staticVideoIds.Contains(video.Id))
            .ToDictionaryAsync(video => video.Id, ct);
        await NameUntitledVideosAsync(staticVideos.Values, ct);
        var staticAudios = await db.Audios.AsNoTracking()
            .Include(audio => audio.Files)
            .Where(audio => staticAudioIds.Contains(audio.Id))
            .ToDictionaryAsync(audio => audio.Id, ct);
        var staticImages = await db.Images.AsNoTracking()
            .Include(image => image.Files)
            .Where(image => staticImageIds.Contains(image.Id))
            .ToDictionaryAsync(image => image.Id, ct);
        var staticTexts = await db.TextDocuments.AsNoTracking()
            .Include(text => text.Files)
            .Where(text => staticTextIds.Contains(text.Id))
            .ToDictionaryAsync(text => text.Id, ct);

        var staticManifest = items
            .Select(item => BuildManifestItem(item, item.Id, staticVideos, staticAudios, staticImages, staticTexts, staticSegments))
            .Where(item => item is not null)
            .Select(item => item!)
            .ToList();

        return (staticManifest, 0);
    }

    private static bool IsPlayableManifestItem(GroupItem item)
        => IsVideoManifestItem(item) || IsAudioManifestItem(item) || IsImageManifestItem(item) || IsTextManifestItem(item) || IsSegmentManifestItem(item);

    private static bool IsPlayableManifestItem(DynamicGroupResolvedItem item)
        => IsVideoManifestItem(item) || IsAudioManifestItem(item) || IsImageManifestItem(item) || IsTextManifestItem(item) || IsSegmentManifestItem(item);

    private static bool IsVideoManifestItem(DynamicGroupResolvedItem item)
        => (item.Kind == GroupItemKind.Video || item.Kind == GroupItemKind.VideoRange)
            && (item.VideoId.HasValue || (string.Equals(item.HostType, "video", StringComparison.OrdinalIgnoreCase) && item.HostId > 0));

    private static bool IsAudioManifestItem(DynamicGroupResolvedItem item)
        => (item.Kind == GroupItemKind.Audio || string.Equals(item.HostType, "audio", StringComparison.OrdinalIgnoreCase))
            && item.HostId > 0;

    private static bool IsImageManifestItem(DynamicGroupResolvedItem item)
        => (item.Kind == GroupItemKind.Image || string.Equals(item.HostType, "image", StringComparison.OrdinalIgnoreCase))
            && (item.ImageId.HasValue || item.HostId > 0);

    private static bool IsTextManifestItem(DynamicGroupResolvedItem item)
        => (item.Kind == GroupItemKind.Text || string.Equals(item.HostType, "text", StringComparison.OrdinalIgnoreCase))
            && item.HostId > 0;

    private static bool IsSegmentManifestItem(DynamicGroupResolvedItem item)
        => (item.Kind == GroupItemKind.Segment || string.Equals(item.HostType, "segment", StringComparison.OrdinalIgnoreCase))
            && item.HostId > 0;

    private static int? ResolveVideoId(DynamicGroupResolvedItem item)
        => item.VideoId ?? (string.Equals(item.HostType, "video", StringComparison.OrdinalIgnoreCase) && item.HostId > 0 ? item.HostId : null);

    private static int? ResolveImageId(DynamicGroupResolvedItem item)
        => item.ImageId ?? (string.Equals(item.HostType, "image", StringComparison.OrdinalIgnoreCase) && item.HostId > 0 ? item.HostId : null);

    private static bool IsVideoManifestItem(GroupItem item)
        => (item.Kind == GroupItemKind.Video || item.Kind == GroupItemKind.VideoRange)
            && (item.VideoId.HasValue || (string.Equals(item.HostType, "video", StringComparison.OrdinalIgnoreCase) && item.HostId > 0));

    private static bool IsAudioManifestItem(GroupItem item)
        => (item.Kind == GroupItemKind.Audio || string.Equals(item.HostType, "audio", StringComparison.OrdinalIgnoreCase))
            && item.HostId > 0;

    private static bool IsImageManifestItem(GroupItem item)
        => (item.Kind == GroupItemKind.Image || string.Equals(item.HostType, "image", StringComparison.OrdinalIgnoreCase))
            && (item.ImageId.HasValue || item.HostId > 0);

    private static bool IsTextManifestItem(GroupItem item)
        => (item.Kind == GroupItemKind.Text || string.Equals(item.HostType, "text", StringComparison.OrdinalIgnoreCase))
            && item.HostId > 0;

    private static bool IsSegmentManifestItem(GroupItem item)
        => (item.Kind == GroupItemKind.Segment || string.Equals(item.HostType, "segment", StringComparison.OrdinalIgnoreCase))
            && item.HostId > 0;

    private static int? ResolveVideoId(GroupItem item)
        => item.VideoId ?? (string.Equals(item.HostType, "video", StringComparison.OrdinalIgnoreCase) && item.HostId > 0 ? item.HostId : null);

    private static int? ResolveImageId(GroupItem item)
        => item.ImageId ?? (string.Equals(item.HostType, "image", StringComparison.OrdinalIgnoreCase) && item.HostId > 0 ? item.HostId : null);

    private static GroupPlaybackManifestItemDto? BuildManifestItem(
        GroupItem item,
        int manifestItemId,
        IReadOnlyDictionary<int, Video> videos,
        IReadOnlyDictionary<int, Audio> audios,
        IReadOnlyDictionary<int, Image> images,
        IReadOnlyDictionary<int, TextDocument> texts,
        IReadOnlyDictionary<int, Segment> segments)
    {
        if (IsVideoManifestItem(item))
        {
            var videoId = ResolveVideoId(item);
            if (!videoId.HasValue)
                return null;

            videos.TryGetValue(videoId.Value, out var video);
            var startSec = item.Kind == GroupItemKind.VideoRange ? item.StartSec ?? 0 : 0;
            var endSec = item.Kind == GroupItemKind.VideoRange ? item.EndSec : null;
            return BuildVideoManifestItem(manifestItemId, "video", videoId.Value, videoId.Value, video, startSec, endSec, item.Title ?? video?.Title);
        }

        if (IsAudioManifestItem(item) && audios.TryGetValue(item.HostId, out var audio))
        {
            return BuildAudioManifestItem(manifestItemId, "audio", audio.Id, audio, item.StartSec ?? 0, item.EndSec, item.Title);
        }

        if (IsImageManifestItem(item))
        {
            var imageId = ResolveImageId(item);
            if (imageId.HasValue && images.TryGetValue(imageId.Value, out var image))
                return BuildImageManifestItem(manifestItemId, "image", image.Id, image, item.Title);
        }

        if (IsTextManifestItem(item) && texts.TryGetValue(item.HostId, out var text))
        {
            return BuildTextManifestItem(manifestItemId, "text", text.Id, text, item.Title);
        }

        if (IsSegmentManifestItem(item) && segments.TryGetValue(item.HostId, out var segment))
        {
            return BuildSegmentManifestItem(manifestItemId, segment, item.Title, videos, audios, images);
        }

        return null;
    }

    private static GroupPlaybackManifestItemDto? BuildManifestItem(
        DynamicGroupResolvedItem item,
        int manifestItemId,
        IReadOnlyDictionary<int, Video> videos,
        IReadOnlyDictionary<int, Audio> audios,
        IReadOnlyDictionary<int, Image> images,
        IReadOnlyDictionary<int, TextDocument> texts,
        IReadOnlyDictionary<int, Segment> segments)
    {
        if (IsVideoManifestItem(item))
        {
            var videoId = ResolveVideoId(item);
            if (!videoId.HasValue)
                return null;

            videos.TryGetValue(videoId.Value, out var video);
            var startSec = item.Kind == GroupItemKind.VideoRange ? item.StartSec ?? 0 : 0;
            var endSec = item.Kind == GroupItemKind.VideoRange ? item.EndSec : null;
            return BuildVideoManifestItem(manifestItemId, "video", videoId.Value, videoId.Value, video, startSec, endSec, item.Title ?? video?.Title);
        }

        if (IsAudioManifestItem(item) && audios.TryGetValue(item.HostId, out var audio))
        {
            return BuildAudioManifestItem(manifestItemId, "audio", audio.Id, audio, item.StartSec ?? 0, item.EndSec, item.Title);
        }

        if (IsImageManifestItem(item))
        {
            var imageId = ResolveImageId(item);
            if (imageId.HasValue && images.TryGetValue(imageId.Value, out var image))
                return BuildImageManifestItem(manifestItemId, "image", image.Id, image, item.Title);
        }

        if (IsTextManifestItem(item) && texts.TryGetValue(item.HostId, out var text))
        {
            return BuildTextManifestItem(manifestItemId, "text", text.Id, text, item.Title);
        }

        if (IsSegmentManifestItem(item) && segments.TryGetValue(item.HostId, out var segment))
        {
            return BuildSegmentManifestItem(manifestItemId, segment, item.Title, videos, audios, images);
        }

        return null;
    }

    private static GroupPlaybackManifestItemDto BuildVideoManifestItem(
        int manifestItemId,
        string hostType,
        int hostId,
        int videoId,
        Video? video,
        double startSec,
        double? endSec,
        string? title,
        int? segmentId = null)
    {
        double? durationSec = endSec.HasValue
            ? Math.Max(0, endSec.Value - startSec)
            : video?.MaxDuration > 0
                ? video.MaxDuration
                : null;

        return new GroupPlaybackManifestItemDto(
            GroupItemId: manifestItemId,
            HostType: hostType,
            HostId: hostId,
            VideoId: videoId,
            AudioId: null,
            ImageId: null,
            TextId: null,
            SegmentId: segmentId,
            VideoTitle: video?.Title,
            Src: $"/api/stream/video/{videoId}",
            StartSec: startSec,
            EndSec: endSec,
            DurationSec: durationSec,
            DisplayDurationSec: null,
            PosterPath: EntityImageUrls.UnversionedVideoScreenshot(videoId),
            Title: title,
            Format: null,
            HasVideoTrack: false);
    }

    private static GroupPlaybackManifestItemDto BuildAudioManifestItem(
        int manifestItemId,
        string hostType,
        int hostId,
        Audio audio,
        double startSec,
        double? endSec,
        string? title,
        int? segmentId = null)
    {
        var file = audio.Files
            .OrderByDescending(file => file.Duration)
            .ThenBy(file => file.Id)
            .FirstOrDefault();
        double? duration = endSec.HasValue
            ? Math.Max(0, endSec.Value - startSec)
            : file?.Duration > 0
                ? file.Duration
                : audio.MaxDuration > 0
                    ? audio.MaxDuration
                    : null;

        return new GroupPlaybackManifestItemDto(
            GroupItemId: manifestItemId,
            HostType: hostType,
            HostId: hostId,
            VideoId: null,
            AudioId: audio.Id,
            ImageId: null,
            TextId: null,
            SegmentId: segmentId,
            VideoTitle: null,
            Src: $"/api/audios/{audio.Id}/stream",
            StartSec: startSec,
            EndSec: endSec,
            DurationSec: duration,
            DisplayDurationSec: null,
            PosterPath: null,
            Title: title ?? audio.Title ?? audio.MinPath ?? $"Audio {audio.Id}",
            Format: file?.Format,
            HasVideoTrack: file?.HasVideoTrack ?? audio.HasVideoFiles);
    }

    private static GroupPlaybackManifestItemDto BuildImageManifestItem(
        int manifestItemId,
        string hostType,
        int hostId,
        Image image,
        string? title,
        int? segmentId = null)
    {
        var file = image.Files
            .OrderByDescending(file => (long)file.Width * file.Height)
            .ThenBy(file => file.Id)
            .FirstOrDefault();

        return new GroupPlaybackManifestItemDto(
            GroupItemId: manifestItemId,
            HostType: hostType,
            HostId: hostId,
            VideoId: null,
            AudioId: null,
            ImageId: image.Id,
            TextId: null,
            SegmentId: segmentId,
            VideoTitle: null,
            Src: EntityImageUrls.LibraryImage(image.Id),
            StartSec: 0,
            EndSec: null,
            DurationSec: null,
            DisplayDurationSec: null,
            PosterPath: EntityImageUrls.LibraryThumbnail(image.Id),
            Title: title ?? image.Title ?? image.MinPath ?? $"Image {image.Id}",
            Format: file?.Format,
            HasVideoTrack: false);
    }

    private static GroupPlaybackManifestItemDto BuildTextManifestItem(
        int manifestItemId,
        string hostType,
        int hostId,
        TextDocument text,
        string? title)
    {
        var file = text.Files
            .OrderByDescending(file => file.WordCount ?? 0)
            .ThenBy(file => file.Id)
            .FirstOrDefault();

        return new GroupPlaybackManifestItemDto(
            GroupItemId: manifestItemId,
            HostType: hostType,
            HostId: hostId,
            VideoId: null,
            AudioId: null,
            ImageId: null,
            TextId: text.Id,
            SegmentId: null,
            VideoTitle: null,
            Src: $"/api/texts/{text.Id}/file",
            StartSec: 0,
            EndSec: null,
            DurationSec: null,
            DisplayDurationSec: null,
            PosterPath: text.ImageBlobId is null ? null : EntityImageUrls.UnversionedText(text.Id),
            Title: title ?? text.Title ?? text.MinPath ?? $"Text {text.Id}",
            Format: file?.Format,
            HasVideoTrack: false);
    }

    private static GroupPlaybackManifestItemDto? BuildSegmentManifestItem(
        int manifestItemId,
        Segment segment,
        string? title,
        IReadOnlyDictionary<int, Video> videos,
        IReadOnlyDictionary<int, Audio> audios,
        IReadOnlyDictionary<int, Image> images)
    {
        var segmentTitle = title ?? SegmentTitle(segment);
        return segment.HostType switch
        {
            SegmentHostType.Video when videos.TryGetValue(segment.HostId, out var video) => BuildVideoManifestItem(
                manifestItemId,
                "segment",
                segment.Id,
                segment.HostId,
                video,
                segment.StartSec,
                segment.EndSec,
                segmentTitle,
                segment.Id),
            SegmentHostType.Audio when audios.TryGetValue(segment.HostId, out var audio) => BuildAudioManifestItem(
                manifestItemId,
                "segment",
                segment.Id,
                audio,
                segment.StartSec,
                segment.EndSec,
                segmentTitle,
                segment.Id),
            SegmentHostType.Image when images.TryGetValue(segment.HostId, out var image) => BuildImageManifestItem(
                manifestItemId,
                "segment",
                segment.Id,
                image,
                segmentTitle,
                segment.Id),
            _ => null,
        };
    }

    private static string SegmentTitle(Segment segment)
        => segment.Title ?? segment.Tag?.Name ?? segment.Kind ?? $"Segment {segment.Id}";

    private Task<bool> GroupExistsAsync(int groupId, CancellationToken ct)
        => db.Groups.AsNoTracking().AnyAsync(group => group.Id == groupId, ct);

    private Task<Group?> GetGroupForStaticItemWriteAsync(int groupId, CancellationToken ct)
        => db.Groups.AsNoTracking().FirstOrDefaultAsync(group => group.Id == groupId, ct);

    private Task<bool> VideoExistsAsync(int videoId, CancellationToken ct)
        => db.Videos.AsNoTracking().AnyAsync(video => video.Id == videoId, ct);

    private Task<bool> ImageExistsAsync(int imageId, CancellationToken ct)
        => db.Images.AsNoTracking().AnyAsync(image => image.Id == imageId, ct);

    private Task<string?> PerformerNameAsync(int performerId, CancellationToken ct)
        => db.Performers.AsNoTracking()
            .Where(performer => performer.Id == performerId)
            .Select(performer => performer.Name)
            .FirstOrDefaultAsync(ct);

    private Task<string?> StudioNameAsync(int studioId, CancellationToken ct)
        => db.Studios.AsNoTracking()
            .Where(studio => studio.Id == studioId)
            .Select(studio => studio.Name)
            .FirstOrDefaultAsync(ct);

    private Task<string?> TagNameAsync(int tagId, CancellationToken ct)
        => db.Tags.AsNoTracking()
            .Where(tag => tag.Id == tagId)
            .Select(tag => tag.Name)
            .FirstOrDefaultAsync(ct);

    private Task<string?> FaceLabelAsync(int faceId, CancellationToken ct)
        => db.Faces.AsNoTracking()
            .Where(face => face.Id == faceId)
            .Select(face => face.Label ?? $"Face {face.Id}")
            .FirstOrDefaultAsync(ct);

    private Task<string?> SegmentTitleAsync(int segmentId, CancellationToken ct)
        => db.VisibleSegments().AsNoTracking()
            .Where(segment => segment.Id == segmentId)
            .Select(segment => segment.Title ?? (segment.Tag != null ? segment.Tag.Name : null) ?? segment.Kind ?? $"Segment {segment.Id}")
            .FirstOrDefaultAsync(ct);

    private Task<string?> GalleryTitleAsync(int galleryId, CancellationToken ct)
        => db.Galleries.AsNoTracking()
            .Where(gallery => gallery.Id == galleryId)
            .Select(gallery => gallery.Title ?? $"Gallery {gallery.Id}")
            .FirstOrDefaultAsync(ct);

    private Task<string?> AudioTitleAsync(int audioId, CancellationToken ct)
        => db.Audios.AsNoTracking()
            .Where(audio => audio.Id == audioId)
            .Select(audio => audio.Title)
            .FirstOrDefaultAsync(ct);

    private Task<string?> TextTitleAsync(int textDocumentId, CancellationToken ct)
        => db.TextDocuments.AsNoTracking()
            .Where(text => text.Id == textDocumentId)
            .Select(text => text.Title)
            .FirstOrDefaultAsync(ct);

    private async Task LoadItemReferencesAsync(GroupItem item, CancellationToken ct)
    {
        if (item.VideoId.HasValue)
        {
            await db.Entry(item).Reference(entry => entry.Video).LoadAsync(ct);
            if (item.Video is not null)
                await db.Entry(item.Video).Collection(video => video.Files).LoadAsync(ct);
        }
        if (item.ImageId.HasValue)
            await db.Entry(item).Reference(entry => entry.Image).LoadAsync(ct);
        if (item.ChildGroupId.HasValue)
            await db.Entry(item).Reference(entry => entry.ChildGroup).LoadAsync(ct);
    }

    private async Task<GroupItemHostResolution> ResolveCreateHostAsync(int groupId, GroupItemCreateDto dto, CancellationToken ct)
    {
        var hostType = NormalizeHostType(dto.HostType, dto.Kind);
        var hostId = dto.HostId ?? dto.VideoId;
        if (!hostId.HasValue)
            return GroupItemHostResolution.Fail("Group item host id is required.");

        if (hostType == "video")
        {
            if (!await VideoExistsAsync(hostId.Value, ct))
                return GroupItemHostResolution.Fail("Video was not found.");
            return new GroupItemHostResolution(hostType, hostId.Value, hostId.Value, null, null, null, null);
        }

        if (hostType == "image")
        {
            if (!await ImageExistsAsync(hostId.Value, ct))
                return GroupItemHostResolution.Fail("Image was not found.");
            return new GroupItemHostResolution(hostType, hostId.Value, null, hostId.Value, null, null, null);
        }

        if (hostType == "gallery")
        {
            var title = await GalleryTitleAsync(hostId.Value, ct);
            if (title is null)
                return GroupItemHostResolution.Fail("Gallery was not found.");
            return new GroupItemHostResolution(hostType, hostId.Value, null, null, null, NormalizeOptionalText(title), null);
        }

        if (hostType == "audio")
        {
            var title = await AudioTitleAsync(hostId.Value, ct);
            if (title is null)
                return GroupItemHostResolution.Fail("Audio was not found.");
            return new GroupItemHostResolution(hostType, hostId.Value, null, null, null, NormalizeOptionalText(title), null);
        }

        if (hostType == "text")
        {
            var title = await TextTitleAsync(hostId.Value, ct);
            if (title is null)
                return GroupItemHostResolution.Fail("Text document was not found.");
            return new GroupItemHostResolution(hostType, hostId.Value, null, null, null, NormalizeOptionalText(title), null);
        }

        if (hostType == "performer")
        {
            var name = await PerformerNameAsync(hostId.Value, ct);
            if (name is null)
                return GroupItemHostResolution.Fail("Performer was not found.");
            return new GroupItemHostResolution(hostType, hostId.Value, null, null, null, NormalizeOptionalText(name), null);
        }

        if (hostType == "studio")
        {
            var name = await StudioNameAsync(hostId.Value, ct);
            if (name is null)
                return GroupItemHostResolution.Fail("Studio was not found.");
            return new GroupItemHostResolution(hostType, hostId.Value, null, null, null, NormalizeOptionalText(name), null);
        }

        if (hostType == "tag")
        {
            var name = await TagNameAsync(hostId.Value, ct);
            if (name is null)
                return GroupItemHostResolution.Fail("Tag was not found.");
            return new GroupItemHostResolution(hostType, hostId.Value, null, null, null, NormalizeOptionalText(name), null);
        }

        if (hostType == "face")
        {
            var label = await FaceLabelAsync(hostId.Value, ct);
            if (label is null)
                return GroupItemHostResolution.Fail("Face was not found.");
            return new GroupItemHostResolution(hostType, hostId.Value, null, null, null, NormalizeOptionalText(label), null);
        }

        if (hostType == "segment")
        {
            var title = await SegmentTitleAsync(hostId.Value, ct);
            if (title is null)
                return GroupItemHostResolution.Fail("Segment was not found.");
            return new GroupItemHostResolution(hostType, hostId.Value, null, null, null, NormalizeOptionalText(title), null);
        }

        if (hostType == "group")
        {
            if (hostId.Value == groupId)
                return GroupItemHostResolution.Fail("A group item cannot point to its containing group.");
            if (!await GroupExistsAsync(hostId.Value, ct))
                return GroupItemHostResolution.Fail("Child group was not found.");
            return new GroupItemHostResolution(hostType, hostId.Value, null, null, hostId.Value, null, null);
        }

        return GroupItemHostResolution.Fail($"Group items do not support host type '{hostType}'.");
    }

    private async Task ReindexItemsAsync(int groupId, int[] excludedItemIds, CancellationToken ct)
    {
        var remaining = (await GroupContentOrder.LoadAsync(db, groupId, ct))
            .Where(slot => slot.Item is null || !excludedItemIds.Contains(slot.Item.Id))
            .ToList();
        GroupContentOrder.Renumber(remaining);
    }

    private static string? ValidateItemRange(GroupItemKind kind, double? startSec, double? endSec)
    {
        if (kind != GroupItemKind.VideoRange)
            return null;

        if (!startSec.HasValue || !endSec.HasValue)
            return "Video range items require both StartSec and EndSec.";
        if (endSec.Value < startSec.Value)
            return "Group item end must be greater than or equal to the start.";
        return null;
    }

    private static string? NormalizeOptionalText(string? value)
        => string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    /// <summary>
    /// Gives each video with no title its file name to show instead, as <see cref="VideoTitle"/> does
    /// for a video whose files are loaded. The videos are untracked copies, so nothing is saved.
    /// </summary>
    private async Task NameUntitledVideosAsync(IEnumerable<Video> videos, CancellationToken ct)
    {
        var untitled = videos.Where(video => string.IsNullOrWhiteSpace(video.Title)).ToDictionary(video => video.Id);
        if (untitled.Count == 0)
            return;

        var ids = untitled.Keys.ToArray();
        var names = await db.VideoFiles.AsNoTracking()
            .Where(file => file.VideoId != null && ids.Contains(file.VideoId.Value))
            .OrderBy(file => file.Id)
            .Select(file => new { VideoId = file.VideoId!.Value, file.Basename })
            .ToListAsync(ct);
        foreach (var name in names.GroupBy(file => file.VideoId))
            untitled[name.Key].Title = name.First().Basename;
    }

    private static string? VideoTitle(Video? video)
        => !string.IsNullOrWhiteSpace(video?.Title)
            ? video.Title
            : video?.Files.OrderBy(file => file.Id).FirstOrDefault()?.Basename;

    private static string NormalizeHostType(string? hostType, GroupItemKind kind)
    {
        if (!string.IsNullOrWhiteSpace(hostType))
            return hostType.Trim().ToLowerInvariant();

        return kind switch
        {
            GroupItemKind.Image => "image",
            GroupItemKind.Gallery => "gallery",
            GroupItemKind.Group => "group",
            GroupItemKind.Audio => "audio",
            GroupItemKind.Text => "text",
            GroupItemKind.Performer => "performer",
            GroupItemKind.Studio => "studio",
            GroupItemKind.Tag => "tag",
            GroupItemKind.Face => "face",
            GroupItemKind.Segment => "segment",
            _ => "video",
        };
    }

    private static bool GroupAllowsHost(Group group, string hostType)
    {
        if (group.AllowedHostTypes.Count == 0)
            return string.Equals(hostType, "video", StringComparison.OrdinalIgnoreCase);

        return group.AllowedHostTypes.Contains(hostType, StringComparer.OrdinalIgnoreCase);
    }

    private static GroupItemDto MapItem(GroupItem item) => new(
        item.Id,
        item.GroupId,
        item.OrderIndex,
        item.Kind,
        item.VideoId,
        VideoTitle(item.Video),
        item.HostType,
        item.HostId,
        item.ImageId,
        item.Image?.Title,
        item.ChildGroupId,
        item.ChildGroup?.Name,
        item.StartSec,
        item.EndSec,
        item.Title,
        item.Notes,
        item.SourceSpanKey,
        item.SourceProfileId,
        item.SourceQueryJson,
        item.SnapshotAt?.ToString("o"),
        item.CreatedAt.ToString("o"),
        item.UpdatedAt.ToString("o"));

    private sealed record GroupItemHostResolution(
        string HostType,
        int HostId,
        int? VideoId,
        int? ImageId,
        int? ChildGroupId,
        string? DisplayTitle,
        string? Error)
    {
        public static GroupItemHostResolution Fail(string error) => new(string.Empty, 0, null, null, null, null, error);
    }
}
