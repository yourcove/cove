using System.Globalization;
using System.Linq.Expressions;
using System.Text.Json;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Enums;
using Cove.Core.Events;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services.Matching;

/// <summary>What a research run of performers, studios or tags was asked to do.</summary>
public sealed record EntityResearchOptions
{
    /// <summary>The servers to ask, in order of preference.</summary>
    public IReadOnlyList<string> Endpoints { get; init; } = [];
    /// <summary>0 to 1.</summary>
    public double Threshold { get; init; }
    /// <summary>One of <see cref="IdentifyMultipleServerModes"/>.</summary>
    public string MultipleServers { get; init; } = IdentifyMultipleServerModes.FillGaps;
    /// <summary>Ask a server the entity is already linked to again and refresh from its record.</summary>
    public bool RefreshLinked { get; init; }
    public IReadOnlyList<string> ExcludeFields { get; init; } = [];
    public bool CreateParentStudios { get; init; } = true;
}

/// <summary>The same record on several servers as one candidate: the record the fields come from, and the others.</summary>
public sealed record EntityResearchGroup(ScoredEntityMatch Primary, IReadOnlyList<ScoredEntityMatch> Others);

/// <summary>
/// What differs between performers, studios and tags in Research: how one is loaded, what a server
/// is asked for it, what is compared, and how a record is applied. Everything else is shared
/// (<see cref="EntityResearch{TEntity, TMatch}"/>).
/// </summary>
public abstract class EntityResearchAdapter<TEntity, TMatch>
    where TEntity : class
{
    /// <summary>One of <see cref="EntityKinds"/>.</summary>
    public abstract string Kind { get; }
    public abstract string Plural { get; }
    public abstract EventType UpdatedEvent { get; }
    /// <summary>Whether the type's linked videos can say which record it is (tags cannot).</summary>
    public virtual bool HasLinkedScenes => true;

    public abstract int IdOf(TEntity entity);
    public abstract string NameOf(TEntity entity);
    public abstract IEnumerable<(string Endpoint, string RemoteId)> LinksOf(TEntity entity);
    public abstract IQueryable<int> ExistingIds(CoveContext db, IReadOnlyCollection<int> ids);
    public abstract Task<TEntity?> LoadAsync(CoveContext db, int id, CancellationToken ct);
    public abstract Task<MetadataServerService.EntityResearchCandidates<TMatch>> GatherAsync(
        MetadataServerService servers, TEntity entity, IReadOnlyList<string> endpoints, string? term, CancellationToken ct);
    public abstract EntityMatchCandidate ToCandidate(TMatch match);
    public abstract TMatch WithScore(TMatch match, ScoredEntityMatch scored, List<MatchServerRecordDto>? alsoOn);
    public abstract EntityMatchLocal ToLocal(TEntity entity);
    /// <summary>The remote ids of the entity's videos that are linked to a server.</summary>
    public virtual IQueryable<VideoRemoteId> LinkedScenes(CoveContext db, int id) => db.Set<VideoRemoteId>().Where(_ => false);
    /// <summary>The records a scene names for this type.</summary>
    public virtual IEnumerable<string?> RecordsIn(MetadataServerService.RemoteSceneEntities scene) => [];

    /// <summary>Applies the record without saving. Imported is false when the server no longer has it.</summary>
    public abstract Task<(bool Imported, IReadOnlyList<string> Warnings)> ApplyAsync(
        MetadataServerService servers, TEntity entity, string endpoint, string remoteId, EntityResearchOptions options, CancellationToken ct);
    /// <summary>Adds another server's record of the same entity without saving.</summary>
    public abstract Task<(bool Imported, IReadOnlyList<string> Warnings)> AddRecordAsync(
        MetadataServerService servers, TEntity entity, string endpoint, string remoteId, EntityResearchOptions options, CancellationToken ct);

    public abstract Expression<Func<EntityMatchResult, bool>> ResultOf(int id);
    public abstract Expression<Func<EntityMatchRejection, bool>> RejectionOf(int id);
    public abstract void Own(EntityMatchResult result, int id);
    public abstract void Own(EntityMatchRejection rejection, int id);
}

public sealed class PerformerResearchAdapter : EntityResearchAdapter<Performer, MetadataServerPerformerMatchDto>
{
    public static readonly PerformerResearchAdapter Instance = new();

    public override string Kind => EntityKinds.Performer;
    public override string Plural => "performers";
    public override EventType UpdatedEvent => EventType.PerformerUpdated;
    public override int IdOf(Performer entity) => entity.Id;
    public override string NameOf(Performer entity) => entity.Name;
    public override IEnumerable<(string Endpoint, string RemoteId)> LinksOf(Performer entity) => entity.RemoteIds.Select(id => (id.Endpoint, id.RemoteId));
    public override IQueryable<int> ExistingIds(CoveContext db, IReadOnlyCollection<int> ids) => db.Performers.Where(entity => ids.Contains(entity.Id)).Select(entity => entity.Id);

    public override Task<Performer?> LoadAsync(CoveContext db, int id, CancellationToken ct) => db.Performers
        .Include(entity => entity.RemoteIds)
        .Include(entity => entity.Aliases)
        .Include(entity => entity.Urls)
        .AsSplitQuery()
        .FirstOrDefaultAsync(entity => entity.Id == id, ct);

    public override Task<MetadataServerService.EntityResearchCandidates<MetadataServerPerformerMatchDto>> GatherAsync(
        MetadataServerService servers, Performer entity, IReadOnlyList<string> endpoints, string? term, CancellationToken ct)
        => servers.GatherPerformerResearchCandidatesAsync(entity, endpoints, term, ct);

    public override EntityMatchCandidate ToCandidate(MetadataServerPerformerMatchDto match)
        => new(match.Endpoint, match.MetadataServerName, match.Id, match.Name)
        {
            Disambiguation = match.Disambiguation,
            Aliases = match.Aliases,
            Urls = match.Urls,
            Gender = match.Gender,
            BirthDate = match.BirthDate,
            Country = match.Country,
            Deleted = match.Deleted,
        };

    public override MetadataServerPerformerMatchDto WithScore(MetadataServerPerformerMatchDto match, ScoredEntityMatch scored, List<MatchServerRecordDto>? alsoOn)
        => match with { Confidence = scored.Confidence, Signals = scored.Signals.ToList(), Rejected = scored.Rejected, AlsoOn = alsoOn };

    public override EntityMatchLocal ToLocal(Performer entity) => new()
    {
        Kind = Kind,
        Name = entity.Name,
        Disambiguation = entity.Disambiguation,
        Aliases = entity.Aliases.Select(alias => alias.Alias).ToList(),
        Urls = entity.Urls.Select(url => url.Url).ToList(),
        Gender = entity.Gender?.ToString(),
        BirthDate = entity.Birthdate is not { } birthdate ? null : entity.BirthdatePrecision switch
        {
            DatePrecision.Year => birthdate.ToString("yyyy", CultureInfo.InvariantCulture),
            DatePrecision.Month => birthdate.ToString("yyyy-MM", CultureInfo.InvariantCulture),
            _ => birthdate.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture),
        },
        Country = entity.Country,
    };

    public override IQueryable<VideoRemoteId> LinkedScenes(CoveContext db, int id)
        => db.Videos.Where(video => video.VideoPerformers.Any(link => link.PerformerId == id)).SelectMany(video => video.RemoteIds);

    public override IEnumerable<string?> RecordsIn(MetadataServerService.RemoteSceneEntities scene) => scene.PerformerIds;

    public override async Task<(bool Imported, IReadOnlyList<string> Warnings)> ApplyAsync(
        MetadataServerService servers, Performer entity, string endpoint, string remoteId, EntityResearchOptions options, CancellationToken ct)
        => (await servers.ApplyPerformerResearchAsync(entity, endpoint, remoteId, options.ExcludeFields, ct), []);

    public override async Task<(bool Imported, IReadOnlyList<string> Warnings)> AddRecordAsync(
        MetadataServerService servers, Performer entity, string endpoint, string remoteId, EntityResearchOptions options, CancellationToken ct)
        => (await servers.AddSamePerformerRecordAsync(entity, endpoint, remoteId, options.MultipleServers, ct), []);

    public override Expression<Func<EntityMatchResult, bool>> ResultOf(int id) => result => result.PerformerId == id;
    public override Expression<Func<EntityMatchRejection, bool>> RejectionOf(int id) => rejection => rejection.PerformerId == id;
    public override void Own(EntityMatchResult result, int id) => result.PerformerId = id;
    public override void Own(EntityMatchRejection rejection, int id) => rejection.PerformerId = id;
}

public sealed class StudioResearchAdapter : EntityResearchAdapter<Studio, MetadataServerStudioMatchDto>
{
    public static readonly StudioResearchAdapter Instance = new();

    public override string Kind => EntityKinds.Studio;
    public override string Plural => "studios";
    public override EventType UpdatedEvent => EventType.StudioUpdated;
    public override int IdOf(Studio entity) => entity.Id;
    public override string NameOf(Studio entity) => entity.Name;
    public override IEnumerable<(string Endpoint, string RemoteId)> LinksOf(Studio entity) => entity.RemoteIds.Select(id => (id.Endpoint, id.RemoteId));
    public override IQueryable<int> ExistingIds(CoveContext db, IReadOnlyCollection<int> ids) => db.Studios.Where(entity => ids.Contains(entity.Id)).Select(entity => entity.Id);

    public override Task<Studio?> LoadAsync(CoveContext db, int id, CancellationToken ct) => db.Studios
        .Include(entity => entity.Parent)
        .Include(entity => entity.RemoteIds)
        .Include(entity => entity.Aliases)
        .Include(entity => entity.Urls)
        .AsSplitQuery()
        .FirstOrDefaultAsync(entity => entity.Id == id, ct);

    public override Task<MetadataServerService.EntityResearchCandidates<MetadataServerStudioMatchDto>> GatherAsync(
        MetadataServerService servers, Studio entity, IReadOnlyList<string> endpoints, string? term, CancellationToken ct)
        => servers.GatherStudioResearchCandidatesAsync(entity, endpoints, term, ct);

    public override EntityMatchCandidate ToCandidate(MetadataServerStudioMatchDto match)
        => new(match.Endpoint, match.MetadataServerName, match.Id, match.Name)
        {
            Aliases = match.Aliases,
            Urls = match.Urls,
            ParentName = match.ParentName,
        };

    public override MetadataServerStudioMatchDto WithScore(MetadataServerStudioMatchDto match, ScoredEntityMatch scored, List<MatchServerRecordDto>? alsoOn)
        => match with { Confidence = scored.Confidence, Signals = scored.Signals.ToList(), Rejected = scored.Rejected, AlsoOn = alsoOn };

    public override EntityMatchLocal ToLocal(Studio entity) => new()
    {
        Kind = Kind,
        Name = entity.Name,
        Aliases = entity.Aliases.Select(alias => alias.Alias).ToList(),
        Urls = entity.Urls.Select(url => url.Url).ToList(),
        ParentName = entity.Parent?.Name,
    };

    public override IQueryable<VideoRemoteId> LinkedScenes(CoveContext db, int id)
        => db.Videos.Where(video => video.StudioId == id).SelectMany(video => video.RemoteIds);

    // A library studio may be the scene's studio or the network that studio belongs to.
    public override IEnumerable<string?> RecordsIn(MetadataServerService.RemoteSceneEntities scene) => [scene.StudioId, scene.ParentStudioId];

    public override async Task<(bool Imported, IReadOnlyList<string> Warnings)> ApplyAsync(
        MetadataServerService servers, Studio entity, string endpoint, string remoteId, EntityResearchOptions options, CancellationToken ct)
        => (await servers.ApplyStudioResearchAsync(entity, endpoint, remoteId, options.ExcludeFields, options.CreateParentStudios, ct), []);

    public override async Task<(bool Imported, IReadOnlyList<string> Warnings)> AddRecordAsync(
        MetadataServerService servers, Studio entity, string endpoint, string remoteId, EntityResearchOptions options, CancellationToken ct)
        => (await servers.AddSameStudioRecordAsync(entity, endpoint, remoteId, options.MultipleServers, options.CreateParentStudios, ct), []);

    public override Expression<Func<EntityMatchResult, bool>> ResultOf(int id) => result => result.StudioId == id;
    public override Expression<Func<EntityMatchRejection, bool>> RejectionOf(int id) => rejection => rejection.StudioId == id;
    public override void Own(EntityMatchResult result, int id) => result.StudioId = id;
    public override void Own(EntityMatchRejection rejection, int id) => rejection.StudioId = id;
}

public sealed class TagResearchAdapter : EntityResearchAdapter<Tag, MetadataServerTagMatchDto>
{
    public static readonly TagResearchAdapter Instance = new();

    public override string Kind => EntityKinds.Tag;
    public override string Plural => "tags";
    public override EventType UpdatedEvent => EventType.TagUpdated;
    public override bool HasLinkedScenes => false;
    public override int IdOf(Tag entity) => entity.Id;
    public override string NameOf(Tag entity) => entity.Name;
    public override IEnumerable<(string Endpoint, string RemoteId)> LinksOf(Tag entity) => entity.RemoteIds.Select(id => (id.Endpoint, id.RemoteId));
    public override IQueryable<int> ExistingIds(CoveContext db, IReadOnlyCollection<int> ids) => db.Tags.Where(entity => ids.Contains(entity.Id)).Select(entity => entity.Id);

    public override Task<Tag?> LoadAsync(CoveContext db, int id, CancellationToken ct) => db.Tags
        .Include(entity => entity.RemoteIds)
        .Include(entity => entity.Aliases)
        .AsSplitQuery()
        .FirstOrDefaultAsync(entity => entity.Id == id, ct);

    public override Task<MetadataServerService.EntityResearchCandidates<MetadataServerTagMatchDto>> GatherAsync(
        MetadataServerService servers, Tag entity, IReadOnlyList<string> endpoints, string? term, CancellationToken ct)
        => servers.GatherTagResearchCandidatesAsync(entity, endpoints, term, ct);

    public override EntityMatchCandidate ToCandidate(MetadataServerTagMatchDto match)
        => new(match.Endpoint, match.MetadataServerName, match.Id, match.Name) { Aliases = match.Aliases };

    public override MetadataServerTagMatchDto WithScore(MetadataServerTagMatchDto match, ScoredEntityMatch scored, List<MatchServerRecordDto>? alsoOn)
        => match with { Confidence = scored.Confidence, Signals = scored.Signals.ToList(), Rejected = scored.Rejected, AlsoOn = alsoOn };

    public override EntityMatchLocal ToLocal(Tag entity) => new()
    {
        Kind = Kind,
        Name = entity.Name,
        Aliases = entity.Aliases.Select(alias => alias.Alias).ToList(),
    };

    public override async Task<(bool Imported, IReadOnlyList<string> Warnings)> ApplyAsync(
        MetadataServerService servers, Tag entity, string endpoint, string remoteId, EntityResearchOptions options, CancellationToken ct)
    {
        var result = await servers.ApplyTagResearchAsync(entity, endpoint, remoteId, options.ExcludeFields, ct);
        return (result.Imported, result.Warnings);
    }

    public override async Task<(bool Imported, IReadOnlyList<string> Warnings)> AddRecordAsync(
        MetadataServerService servers, Tag entity, string endpoint, string remoteId, EntityResearchOptions options, CancellationToken ct)
    {
        var result = await servers.AddSameTagRecordAsync(entity, endpoint, remoteId, options.MultipleServers, ct);
        return (result.Imported, result.Warnings);
    }

    public override Expression<Func<EntityMatchResult, bool>> ResultOf(int id) => result => result.TagId == id;
    public override Expression<Func<EntityMatchRejection, bool>> RejectionOf(int id) => rejection => rejection.TagId == id;
    public override void Own(EntityMatchResult result, int id) => result.TagId = id;
    public override void Own(EntityMatchRejection rejection, int id) => rejection.TagId = id;
}

/// <summary>What one server's record scored, with the transport record it came from.</summary>
public sealed record ScoredEntity<TMatch>(TMatch Match, ScoredEntityMatch Scored);

/// <summary>What Research found for one entity: the scored candidates and everything that could not be asked.</summary>
public sealed record EntityResearchFindings<TMatch>(
    IReadOnlyList<ScoredEntity<TMatch>> Scored,
    IReadOnlyList<MatchSourceErrorDto> SourceErrors);

/// <summary>
/// Research for one performer, studio or tag: gather the servers' candidates, score them against what
/// the library knows, and keep the stored outcome and the rejections. The job and the Tagger both go
/// through here, so they see the same candidates and the same confidence. Reads and writes through
/// the context it is given, so it lives as long as that context does.
/// </summary>
public sealed class EntityResearch<TEntity, TMatch>(CoveContext db, MetadataServerService servers, EntityResearchAdapter<TEntity, TMatch> adapter)
    where TEntity : class
{
    /// <summary>How many of an entity's linked videos are looked up on each server.</summary>
    public const int ScenesCheckedPerServer = 3;
    // Below this nothing a linked video says would lift a candidate to a threshold anyone would set.
    private const double WorthCheckingScenes = 0.05;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    public EntityResearchAdapter<TEntity, TMatch> Adapter => adapter;

    /// <summary>
    /// Gathers and scores the entity's candidates, best first. The entity's linked videos are looked
    /// up only when no candidate reaches the threshold on what the records themselves say, since that
    /// is when they can change the outcome.
    /// </summary>
    public async Task<EntityResearchFindings<TMatch>> FindAsync(TEntity entity, IReadOnlyList<string> endpoints, string? term, double threshold, CancellationToken ct)
    {
        var gathered = await adapter.GatherAsync(servers, entity, endpoints, term, ct);
        var errors = gathered.SourceErrors.ToList();
        if (gathered.Candidates.Count == 0)
            return new EntityResearchFindings<TMatch>([], errors);

        var id = adapter.IdOf(entity);
        var rejected = await db.EntityMatchRejections.AsNoTracking()
            .Where(adapter.RejectionOf(id))
            .Select(rejection => new { rejection.Endpoint, rejection.RemoteId })
            .ToListAsync(ct);
        var local = adapter.ToLocal(entity) with
        {
            LinkedKeys = adapter.LinksOf(entity)
                .Select(link => MatchScorer.CandidateKey(servers.ConfiguredEndpointFor(link.Endpoint), link.RemoteId))
                .ToHashSet(),
            RejectedKeys = rejected.Select(rejection => MatchScorer.CandidateKey(rejection.Endpoint, rejection.RemoteId)).ToHashSet(),
        };

        // Two of the endpoints asked can be one configured server, which then answers with the same
        // records twice. Each is one candidate: scored twice it would be its own rival.
        var matches = gathered.Candidates
            .Select(match => (Match: match, Candidate: adapter.ToCandidate(match)))
            .DistinctBy(pair => pair.Candidate.Key, StringComparer.OrdinalIgnoreCase)
            .ToList();
        var candidates = matches.Select(pair => pair.Candidate).ToList();
        var scored = EntityMatchScorer.Score(local, candidates);

        var best = scored.FirstOrDefault(candidate => !candidate.Rejected);
        if (adapter.HasLinkedScenes && best is { Linked: false } && best.Confidence < threshold && best.Confidence >= WorthCheckingScenes)
        {
            var askedEndpoints = candidates.Select(candidate => EntityMatchScorer.NormalizeEndpoint(candidate.Endpoint)).ToHashSet(StringComparer.OrdinalIgnoreCase);
            var (scenesChecked, votes) = await CheckLinkedScenesAsync(id, askedEndpoints, errors, ct);
            if (scenesChecked.Count > 0)
                scored = EntityMatchScorer.Score(local with { ScenesChecked = scenesChecked, SceneVotes = votes }, candidates);
        }

        var byKey = matches.ToDictionary(pair => pair.Candidate.Key, pair => pair.Match, StringComparer.OrdinalIgnoreCase);
        return new EntityResearchFindings<TMatch>(
            scored.Select(candidate => new ScoredEntity<TMatch>(byKey[candidate.Candidate.Key], candidate)).ToList(),
            errors);
    }

    // The newest few of the entity's videos that are linked to each asked server, and which records
    // those scenes name. A scene that cannot be fetched is reported and not counted.
    private async Task<(Dictionary<string, int> ScenesChecked, Dictionary<string, int> Votes)> CheckLinkedScenesAsync(
        int id, IReadOnlySet<string> askedEndpoints, List<MatchSourceErrorDto> errors, CancellationToken ct)
    {
        var scenesChecked = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var votes = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var links = await adapter.LinkedScenes(db, id).AsNoTracking()
            .OrderByDescending(link => link.VideoId)
            .Select(link => new { link.Endpoint, link.RemoteId })
            .Take(200)
            .ToListAsync(ct);
        var perServer = links
            .Select(link => new { Endpoint = EntityMatchScorer.NormalizeEndpoint(servers.ConfiguredEndpointFor(link.Endpoint)), link.RemoteId })
            .Where(link => askedEndpoints.Contains(link.Endpoint) && !string.IsNullOrWhiteSpace(link.RemoteId))
            .GroupBy(link => link.Endpoint, StringComparer.OrdinalIgnoreCase);
        foreach (var server in perServer)
        {
            foreach (var link in server.DistinctBy(link => link.RemoteId).Take(ScenesCheckedPerServer))
            {
                MetadataServerService.RemoteSceneEntities? scene;
                try
                {
                    scene = await servers.GetSceneEntitiesAsync(server.Key, link.RemoteId, ct);
                }
                catch (Exception ex) when (!ct.IsCancellationRequested && !DatabaseOutageGuard.IsDatabaseOutage(ex))
                {
                    var source = servers.ServerNameFor(server.Key);
                    if (!errors.Any(error => error.Source == source && error.Message == ex.Message))
                        errors.Add(new MatchSourceErrorDto { Source = source, Message = ex.Message });
                    break;
                }

                if (scene == null)
                    continue;
                scenesChecked[server.Key] = scenesChecked.GetValueOrDefault(server.Key) + 1;
                foreach (var record in adapter.RecordsIn(scene).Where(record => !string.IsNullOrWhiteSpace(record)).Distinct())
                {
                    var key = MatchScorer.CandidateKey(server.Key, record!);
                    votes[key] = votes.GetValueOrDefault(key) + 1;
                }
            }
        }

        return (scenesChecked, votes);
    }

    /// <summary>
    /// Folds the same record on several servers into one group, best group first. Within a group the
    /// fields come from the most preferred server among the records that reach the threshold; when
    /// none does, from the most confident record. A rejected record is never folded into another's group.
    /// </summary>
    public static IReadOnlyList<EntityResearchGroup> Group(IReadOnlyList<ScoredEntityMatch> scored, IReadOnlyList<string> endpointOrder, double threshold)
    {
        int PrecedenceOf(EntityMatchCandidate candidate)
        {
            for (var index = 0; index < endpointOrder.Count; index++)
            {
                if (string.Equals(EntityMatchScorer.NormalizeEndpoint(endpointOrder[index]), EntityMatchScorer.NormalizeEndpoint(candidate.Endpoint), StringComparison.OrdinalIgnoreCase))
                    return index;
            }
            return int.MaxValue;
        }

        var groups = new List<EntityResearchGroup>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var best in scored)
        {
            if (!taken.Add(best.Candidate.Key))
                continue;

            var members = new List<ScoredEntityMatch> { best };
            if (!best.Rejected)
            {
                foreach (var other in scored)
                {
                    if (other.Rejected || taken.Contains(other.Candidate.Key))
                        continue;
                    if (best.SameElsewhere.Any(same => string.Equals(same.Key, other.Candidate.Key, StringComparison.OrdinalIgnoreCase)))
                    {
                        taken.Add(other.Candidate.Key);
                        members.Add(other);
                    }
                }
            }

            var eligible = best.Confidence >= threshold
                ? members.Where(member => member.Confidence >= threshold).ToList()
                : [best];
            var primary = eligible
                .OrderBy(member => PrecedenceOf(member.Candidate))
                .ThenByDescending(member => member.Confidence)
                .First();
            groups.Add(new EntityResearchGroup(
                primary,
                members.Where(member => !ReferenceEquals(member, primary)).OrderBy(member => PrecedenceOf(member.Candidate)).ToList()));
        }

        return groups;
    }

    /// <summary>What Research finds for the entity right now. Nothing is applied or stored.</summary>
    public async Task<EntityResearchPreviewDto<TMatch>> PreviewAsync(TEntity entity, IReadOnlyList<string> endpoints, string? term, CancellationToken ct)
    {
        var threshold = servers.DefaultResearchThreshold;
        var findings = await FindAsync(entity, endpoints, term, threshold, ct);
        var matchOf = findings.Scored.ToDictionary(item => item.Scored.Candidate.Key, item => item.Match, StringComparer.OrdinalIgnoreCase);
        var groups = Group(findings.Scored.Select(item => item.Scored).ToList(), endpoints, threshold);
        return new EntityResearchPreviewDto<TMatch>
        {
            Threshold = threshold,
            Candidates = groups
                .Select(group => adapter.WithScore(
                    matchOf[group.Primary.Candidate.Key],
                    group.Primary,
                    group.Others.Count == 0 ? null : group.Others.Select(ToRecord).ToList()))
                .ToList(),
            SourceErrors = findings.SourceErrors.ToList(),
        };
    }

    public static MatchServerRecordDto ToRecord(ScoredEntityMatch other) => new()
    {
        Endpoint = other.Candidate.Endpoint,
        ServerName = other.Candidate.ServerName,
        RemoteId = other.Candidate.Id,
        Confidence = other.Confidence,
    };

    /// <summary>Replaces the entity's stored result with this run's. Saves on its own.</summary>
    public async Task SaveResultAsync(
        int id,
        string runId,
        string outcome,
        double threshold,
        IReadOnlyList<ScoredEntityMatch> scored,
        string? appliedSource,
        string? appliedRemoteId,
        string? error,
        CancellationToken ct)
    {
        var result = await db.EntityMatchResults.FirstOrDefaultAsync(adapter.ResultOf(id), ct);
        if (result == null)
        {
            result = new EntityMatchResult();
            adapter.Own(result, id);
            db.EntityMatchResults.Add(result);
        }

        var kept = scored.Where(candidate => !candidate.Rejected).ToList();
        result.RunId = runId;
        result.EvaluatedAt = DateTime.UtcNow;
        result.Outcome = outcome;
        result.Threshold = threshold;
        result.BestConfidence = kept.FirstOrDefault()?.Confidence;
        result.CandidatesJson = JsonSerializer.Serialize(
            kept.Take(MatchEvidenceService.StoredCandidateLimit).Select(candidate => new EntityMatchResultCandidateDto
            {
                Endpoint = candidate.Candidate.Endpoint,
                SourceName = candidate.Candidate.ServerName,
                Id = candidate.Candidate.Id,
                Name = candidate.Candidate.Name,
                Disambiguation = candidate.Candidate.Disambiguation,
                Confidence = candidate.Confidence,
                Signals = candidate.Signals.ToList(),
            }).ToList(),
            JsonOptions);
        result.AppliedSource = appliedSource;
        result.AppliedRemoteId = appliedRemoteId;
        result.Error = error;
        await db.SaveChangesAsync(ct);
    }

    public async Task<EntityMatchResultDto?> GetResultAsync(int id, CancellationToken ct)
    {
        var result = await db.EntityMatchResults.AsNoTracking().FirstOrDefaultAsync(adapter.ResultOf(id), ct);
        return result == null ? null : new EntityMatchResultDto
        {
            EntityType = adapter.Kind,
            EntityId = id,
            RunId = result.RunId,
            EvaluatedAt = result.EvaluatedAt,
            Outcome = result.Outcome,
            BestConfidence = result.BestConfidence,
            Threshold = result.Threshold,
            Candidates = JsonSerializer.Deserialize<List<EntityMatchResultCandidateDto>>(result.CandidatesJson, JsonOptions) ?? [],
            AppliedSource = result.AppliedSource,
            AppliedRemoteId = result.AppliedRemoteId,
            Error = result.Error,
        };
    }

    /// <summary>Marks a candidate as not a match for the entity. Saves on its own.</summary>
    public async Task RejectAsync(int id, string endpoint, string remoteId, CancellationToken ct)
    {
        var exists = await db.EntityMatchRejections
            .Where(adapter.RejectionOf(id))
            .AnyAsync(rejection => rejection.Endpoint == endpoint && rejection.RemoteId == remoteId, ct);
        if (exists)
            return;
        var rejection = new EntityMatchRejection { Endpoint = endpoint, RemoteId = remoteId };
        adapter.Own(rejection, id);
        db.EntityMatchRejections.Add(rejection);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>Takes back a "not a match". Saves on its own.</summary>
    public async Task RestoreAsync(int id, string endpoint, string remoteId, CancellationToken ct)
    {
        var rejections = await db.EntityMatchRejections
            .Where(adapter.RejectionOf(id))
            .Where(rejection => rejection.Endpoint == endpoint && rejection.RemoteId == remoteId)
            .ToListAsync(ct);
        if (rejections.Count == 0)
            return;
        db.EntityMatchRejections.RemoveRange(rejections);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// After a person applied a record in the Tagger and it was saved: adds the same record on the
    /// other servers the way a run does, and marks the stored result applied. Returns the warnings
    /// and, when a server's record could not be added, which one and why; the applied record stays.
    /// </summary>
    public async Task<(List<string> Warnings, MatchSourceErrorDto? Failure)> CompleteManualApplyAsync(
        TEntity entity, string endpoint, string remoteId, IReadOnlyList<MatchServerRecordDto>? alsoOn, EntityResearchOptions options, CancellationToken ct)
    {
        var (warnings, failure) = await AddRecordsAsync(entity, endpoint, alsoOn ?? [], options, ct);
        var id = adapter.IdOf(entity);
        var stored = await db.EntityMatchResults.FirstOrDefaultAsync(adapter.ResultOf(id), ct);
        if (stored != null)
        {
            stored.Outcome = VideoMatchOutcomes.Applied;
            stored.AppliedSource = endpoint;
            stored.AppliedRemoteId = remoteId;
            stored.Error = null;
            await db.SaveChangesAsync(ct);
        }

        return (warnings, failure);
    }

    /// <summary>
    /// Adds the same entity's records on other servers once the first is applied and saved. Saves
    /// after each. Stops at the first record that fails and reports it.
    /// </summary>
    public async Task<(List<string> Warnings, MatchSourceErrorDto? Failure)> AddRecordsAsync(
        TEntity entity, string primaryEndpoint, IEnumerable<MatchServerRecordDto> others, EntityResearchOptions options, CancellationToken ct)
    {
        var warnings = new List<string>();
        foreach (var other in others)
        {
            if (string.Equals(EntityMatchScorer.NormalizeEndpoint(other.Endpoint), EntityMatchScorer.NormalizeEndpoint(primaryEndpoint), StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                var added = await adapter.AddRecordAsync(servers, entity, other.Endpoint, other.RemoteId, options, ct);
                if (!added.Imported)
                    throw new InvalidOperationException("The record could not be fetched again to add it.");
                warnings.AddRange(added.Warnings);
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested && !DatabaseOutageGuard.IsDatabaseOutage(ex))
            {
                db.ChangeTracker.Clear();
                servers.ResetTrackedIdentityState();
                return (warnings, new MatchSourceErrorDto { Source = string.IsNullOrWhiteSpace(other.ServerName) ? servers.ServerNameFor(other.Endpoint) : other.ServerName, Message = ex.Message });
            }
        }

        return (warnings, null);
    }
}
