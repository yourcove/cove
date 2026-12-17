using System.Collections.Concurrent;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Interfaces;

namespace Cove.Api.Services;

// Research for performers, studios and tags: gathering each server's candidates, the remote scenes
// that say who a performer or studio is, and applying a chosen record. Videos have their own path
// (GatherResearchCandidatesAsync).
public partial class MetadataServerService
{
    private const string SearchTagQuery = """
query SearchTag($term: String!) {
    searchTag(term: $term) {
        ... TagFields
    }
}
""" + TagFragment;

    private sealed record MetadataServerSearchTagResponse(List<MetadataServerRemoteTag> SearchTag);

    // A stash-box-like server without searchTag is asked for the tag of that exact name only.
    private static readonly ConcurrentDictionary<string, bool> EndpointsWithoutTagSearch = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>The candidates Research considers for an entity, and the servers that could not be asked.</summary>
    public sealed record EntityResearchCandidates<TMatch>(
        IReadOnlyList<TMatch> Candidates,
        IReadOnlyList<MatchSourceErrorDto> SourceErrors);

    /// <summary>The performers and the studio a server's scene lists, by their ids on that server.</summary>
    public sealed record RemoteSceneEntities(IReadOnlyList<string> PerformerIds, string? StudioId, string? ParentStudioId);

    /// <summary>
    /// The configured server's endpoint as it is configured, for an endpoint stored with a link; the
    /// endpoint itself when no configured server answers to it.
    /// </summary>
    public string ConfiguredEndpointFor(string endpoint)
        => _config.Scraping.MetadataServers.FirstOrDefault(box => EndpointsMatch(box.Endpoint, endpoint))?.Endpoint ?? endpoint;

    /// <summary>
    /// A performer's candidates on each server: the record it is linked to there, otherwise a search
    /// for its name. With <paramref name="term"/>, a search for those words alone. A server that fails
    /// is reported, and the others are still asked.
    /// </summary>
    public Task<EntityResearchCandidates<MetadataServerPerformerMatchDto>> GatherPerformerResearchCandidatesAsync(
        Performer performer,
        IReadOnlyList<string>? endpoints,
        string? term,
        CancellationToken ct)
    {
        var manual = !string.IsNullOrWhiteSpace(term);
        var searchTerm = manual ? term!.Trim() : performer.Name;
        return GatherEntityCandidatesAsync("performer", performer.Id, endpoints, async box =>
        {
            var linkedId = manual ? null : performer.RemoteIds.FirstOrDefault(id => EndpointsMatch(id.Endpoint, box.Endpoint))?.RemoteId;
            if (!string.IsNullOrWhiteSpace(linkedId))
            {
                var linked = await GetRemotePerformerAsync(box, linkedId, ct);
                if (linked != null && !string.IsNullOrWhiteSpace(linked.MergedIntoId))
                    linked = await GetRemotePerformerAsync(box, linked.MergedIntoId, ct) ?? linked;
                if (linked != null)
                    return [ToMatchDto(box, linked)];
            }

            if (string.IsNullOrWhiteSpace(searchTerm))
                return [];
            var response = await SendQueryAsync<MetadataServerSearchPerformerResponse>(box, SearchPerformerQuery, new { term = searchTerm }, ct);
            return response.SearchPerformer
                .DistinctBy(remote => remote.Id)
                .Select(remote => ToMatchDto(box, remote))
                .ToList();
        }, ct);
    }

    /// <summary>A studio's candidates on each server, found as a performer's are.</summary>
    public Task<EntityResearchCandidates<MetadataServerStudioMatchDto>> GatherStudioResearchCandidatesAsync(
        Studio studio,
        IReadOnlyList<string>? endpoints,
        string? term,
        CancellationToken ct)
    {
        var manual = !string.IsNullOrWhiteSpace(term);
        var searchTerm = manual ? term!.Trim() : studio.Name;
        return GatherEntityCandidatesAsync("studio", studio.Id, endpoints, async box =>
        {
            var linkedId = manual ? null : studio.RemoteIds.FirstOrDefault(id => EndpointsMatch(id.Endpoint, box.Endpoint))?.RemoteId;
            if (!string.IsNullOrWhiteSpace(linkedId))
            {
                var linked = (await SendQueryAsync<MetadataServerFindStudioResponse>(box, FindStudioQuery, new { id = linkedId, name = (string?)null }, ct)).FindStudio;
                if (linked != null)
                    return [ToStudioMatchDto(box, linked)];
            }

            if (string.IsNullOrWhiteSpace(searchTerm))
                return [];
            var found = new List<MetadataServerRemoteStudio>();
            // ThePornDB has no searchStudio field, only findStudio(id, name).
            if (!IsThePornDbEndpoint(box.Endpoint))
                found.AddRange((await SendQueryAsync<MetadataServerSearchStudioResponse>(box, SearchStudioQuery, new { term = searchTerm }, ct)).SearchStudio);
            // A search ranks by likeness and may leave the studio of exactly this name out.
            var nameKey = EntityNameRules.StudioIdentityKey(searchTerm);
            if (!found.Any(remote => EntityNameRules.StudioIdentityKey(remote.Name) == nameKey))
            {
                var exact = (await SendQueryAsync<MetadataServerFindStudioResponse>(box, FindStudioQuery, new { id = (string?)null, name = searchTerm }, ct)).FindStudio;
                if (exact != null)
                    found.Add(exact);
            }

            return found.DistinctBy(remote => remote.Id).Select(remote => ToStudioMatchDto(box, remote)).ToList();
        }, ct);
    }

    /// <summary>
    /// A tag's candidates on each server: the record it is linked to there, otherwise the tag of that
    /// exact name and what the server's tag search returns.
    /// </summary>
    public Task<EntityResearchCandidates<MetadataServerTagMatchDto>> GatherTagResearchCandidatesAsync(
        Tag tag,
        IReadOnlyList<string>? endpoints,
        string? term,
        CancellationToken ct)
    {
        var manual = !string.IsNullOrWhiteSpace(term);
        var searchTerm = manual ? term!.Trim() : tag.Name;
        return GatherEntityCandidatesAsync("tag", tag.Id, endpoints, async box =>
        {
            var linkedId = manual ? null : tag.RemoteIds.FirstOrDefault(id => EndpointsMatch(id.Endpoint, box.Endpoint))?.RemoteId;
            if (!string.IsNullOrWhiteSpace(linkedId))
            {
                var linked = (await SendQueryAsync<MetadataServerFindTagResponse>(box, FindTagQuery, new { id = linkedId, name = (string?)null }, ct)).FindTag;
                if (linked != null)
                    return [ToTagMatchDto(box, linked)];
            }

            if (string.IsNullOrWhiteSpace(searchTerm))
                return [];
            var found = new List<MetadataServerRemoteTag>();
            var exact = (await SendQueryAsync<MetadataServerFindTagResponse>(box, FindTagQuery, new { id = (string?)null, name = searchTerm }, ct)).FindTag;
            if (exact != null)
                found.Add(exact);

            var endpointKey = NormalizeEndpoint(box.Endpoint);
            if (!EndpointsWithoutTagSearch.ContainsKey(endpointKey))
            {
                try
                {
                    found.AddRange((await SendQueryAsync<MetadataServerSearchTagResponse>(box, SearchTagQuery, new { term = searchTerm }, ct)).SearchTag);
                }
                catch (InvalidOperationException ex) when (ex.Message.Contains("searchTag", StringComparison.Ordinal))
                {
                    // The server's schema has no tag search. The exact-name lookup above did run, so
                    // this is a narrower search on that server, not a failed one.
                    if (EndpointsWithoutTagSearch.TryAdd(endpointKey, true))
                        _logger.LogInformation("Metadata server {Endpoint} has no tag search; tags are looked up there by exact name until Cove restarts", box.Endpoint);
                }
            }

            return found.DistinctBy(remote => remote.Id).Select(remote => ToTagMatchDto(box, remote)).ToList();
        }, ct);
    }

    // Every server is asked at once, so the wait is the slowest server's rather than the sum. What
    // they return is collected in order of preference.
    private async Task<EntityResearchCandidates<TMatch>> GatherEntityCandidatesAsync<TMatch>(
        string kind,
        int entityId,
        IReadOnlyList<string>? endpoints,
        Func<MetadataServerInstance, Task<List<TMatch>>> fetch,
        CancellationToken ct)
    {
        var candidates = new List<TMatch>();
        var errors = new List<MatchSourceErrorDto>();
        var asked = (endpoints is { Count: > 0 } ? endpoints : ConfiguredEndpoints)
            .Select(endpoint => (Endpoint: endpoint, Fetch: FetchAsync(endpoint)))
            .ToList();
        foreach (var (endpoint, task) in asked)
        {
            try
            {
                candidates.AddRange(await task);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogWarning(ex, "Research query to {Endpoint} failed for {EntityKind} {EntityId}", endpoint, kind, entityId);
                errors.Add(new MatchSourceErrorDto { Source = ServerNameFor(endpoint), Message = ex.Message });
            }
        }

        return new EntityResearchCandidates<TMatch>(candidates, errors);

        async Task<List<TMatch>> FetchAsync(string endpoint)
        {
            // Yielding first keeps a failure in resolving the server inside the task, reported with that server.
            await Task.Yield();
            return await fetch(ResolveBox(endpoint));
        }
    }

    /// <summary>The configured name of the server at the endpoint, or the endpoint when it has none.</summary>
    public string ServerNameFor(string endpoint)
    {
        var name = _config.Scraping.MetadataServers.FirstOrDefault(server => EndpointsMatch(server.Endpoint, endpoint))?.Name;
        return string.IsNullOrWhiteSpace(name) ? endpoint : name;
    }

    /// <summary>Who a server's scene lists; null when the server no longer has the scene. Throws when it cannot be asked.</summary>
    public async Task<RemoteSceneEntities?> GetSceneEntitiesAsync(string endpoint, string sceneId, CancellationToken ct)
    {
        var scene = await GetRemoteVideoAsync(ResolveBox(endpoint), sceneId, ct);
        if (scene == null)
            return null;
        return new RemoteSceneEntities(
            scene.Performers
                .Select(appearance => appearance.Performer?.Id)
                .Where(id => !string.IsNullOrWhiteSpace(id))
                .Select(id => id!)
                .ToList(),
            scene.Studio?.Id,
            scene.Studio?.Parent?.Id);
    }

    /// <summary>
    /// Applies a server's record to the performer, leaving the excluded fields as they were. Does not
    /// save. False when the server no longer has the record.
    /// </summary>
    public async Task<bool> ApplyPerformerResearchAsync(Performer performer, string endpoint, string remoteId, IEnumerable<string>? excludeFields, CancellationToken ct)
    {
        var excluded = NormalizeFieldNames(excludeFields);
        var snapshot = CapturePerformerSnapshot(performer);
        if (!await MergePerformerAsync(performer, endpoint, remoteId, ct))
            return false;
        await RestoreExcludedPerformerFieldsAsync(performer, snapshot, excluded, ct);
        return true;
    }

    /// <summary>As <see cref="ApplyPerformerResearchAsync"/>, for a studio.</summary>
    public async Task<bool> ApplyStudioResearchAsync(Studio studio, string endpoint, string remoteId, IEnumerable<string>? excludeFields, bool createParentStudios, CancellationToken ct)
    {
        var excluded = NormalizeFieldNames(excludeFields);
        var snapshot = CaptureStudioSnapshot(studio);
        if (!await MergeStudioAsync(studio, endpoint, remoteId, ct, createParentStudios))
            return false;
        await RestoreExcludedStudioFieldsAsync(studio, snapshot, excluded, ct);
        return true;
    }

    /// <summary>As <see cref="ApplyPerformerResearchAsync"/>, for a tag; the warnings name what a conflict kept out.</summary>
    public async Task<TagMetadataMergeResult> ApplyTagResearchAsync(Tag tag, string endpoint, string remoteId, IEnumerable<string>? excludeFields, CancellationToken ct)
    {
        var excluded = NormalizeFieldNames(excludeFields);
        var snapshot = CaptureTagSnapshot(tag);
        var imported = await MergeTagWithWarningsAsync(
            tag, endpoint, remoteId, ct,
            importName: !excluded.Contains("name"),
            importAliases: !excluded.Contains("aliases"),
            importDescription: !excluded.Contains("description"));
        if (imported.Imported)
            await RestoreExcludedTagFieldsAsync(tag, snapshot, excluded.Where(field => field != "name" && field != "aliases").ToHashSet(StringComparer.OrdinalIgnoreCase));
        return imported;
    }

    /// <summary>
    /// Adds another server's record of the same performer after the first one was applied. The server
    /// keeps its link whatever the mode; the mode decides whether its fields are used, and they never
    /// replace what is there. Does not save. False when the server no longer has the record.
    /// </summary>
    public async Task<bool> AddSamePerformerRecordAsync(Performer performer, string endpoint, string remoteId, string multipleServers, CancellationToken ct)
    {
        var box = ResolveBox(endpoint);
        if (multipleServers == IdentifyMultipleServerModes.First)
        {
            UpsertRemoteId(performer.RemoteIds, box.Endpoint, remoteId, id => id.Endpoint, id => id.RemoteId, (id, value) => id.RemoteId = value, value => new PerformerRemoteId { Endpoint = box.Endpoint, RemoteId = value });
            return true;
        }

        return await MergePerformerAsync(performer, endpoint, remoteId, new MetadataServerPerformerImportRequestDto
        {
            Endpoint = endpoint,
            PerformerId = remoteId,
            FieldStrategies = SecondaryStrategies(multipleServers, performer.Aliases.Count > 0, performer.Urls.Count > 0, "name", "disambiguation"),
        }, ct);
    }

    /// <summary>As <see cref="AddSamePerformerRecordAsync"/>, for a studio.</summary>
    public async Task<bool> AddSameStudioRecordAsync(Studio studio, string endpoint, string remoteId, string multipleServers, bool createParentStudios, CancellationToken ct)
    {
        var box = ResolveBox(endpoint);
        if (multipleServers == IdentifyMultipleServerModes.First)
        {
            UpsertRemoteId(studio.RemoteIds, box.Endpoint, remoteId, id => id.Endpoint, id => id.RemoteId, (id, value) => id.RemoteId = value, value => new StudioRemoteId { Endpoint = box.Endpoint, RemoteId = value });
            return true;
        }

        return await MergeStudioAsync(studio, endpoint, remoteId, new MetadataServerStudioImportRequestDto
        {
            Endpoint = endpoint,
            StudioId = remoteId,
            FieldStrategies = SecondaryStrategies(multipleServers, studio.Aliases.Count > 0, studio.Urls.Count > 0, "name"),
        }, ct, createParentStudios);
    }

    /// <summary>As <see cref="AddSamePerformerRecordAsync"/>, for a tag.</summary>
    public async Task<TagMetadataMergeResult> AddSameTagRecordAsync(Tag tag, string endpoint, string remoteId, string multipleServers, CancellationToken ct)
    {
        var box = ResolveBox(endpoint);
        if (multipleServers == IdentifyMultipleServerModes.First)
        {
            UpsertRemoteId(tag.RemoteIds, box.Endpoint, remoteId, id => id.Endpoint, id => id.RemoteId, (id, value) => id.RemoteId = value, value => new TagRemoteId { Endpoint = box.Endpoint, RemoteId = value });
            return new TagMetadataMergeResult(true, []);
        }

        return await MergeTagWithWarningsAsync(
            tag, endpoint, remoteId, ct,
            importName: false,
            importAliases: multipleServers == IdentifyMultipleServerModes.Merge || tag.Aliases.Count == 0,
            importDescription: true);
    }

    // How a lower-precedence server's record is merged in: single values only fill fields still
    // empty, the identity stays the first record's, and aliases and URLs are taken when the entity
    // has none (fill-gaps) or added to (merge).
    private static Dictionary<string, string> SecondaryStrategies(string multipleServers, bool hasAliases, bool hasUrls, params string[] identityFields)
    {
        var merge = multipleServers == IdentifyMultipleServerModes.Merge;
        var strategies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in identityFields)
            strategies[field] = "ignore";
        strategies["aliases"] = !merge && hasAliases ? "ignore" : "merge";
        strategies["urls"] = !merge && hasUrls ? "ignore" : "merge";
        return strategies;
    }
}
