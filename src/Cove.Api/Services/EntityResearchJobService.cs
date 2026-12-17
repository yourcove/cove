using System.Text;
using Cove.Api.Services.Matching;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Events;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services;

/// <summary>
/// Runs Research for performers, studios or tags as a host job, the way <see cref="IdentifyJobService"/>
/// does for videos: for each entity, gather candidates from the selected metadata servers, score every
/// one, and apply the best when its confidence reaches the threshold. What was found and what was not
/// applied is stored per entity.
/// </summary>
public sealed class EntityResearchJobService(
    IJobService jobService,
    IServiceScopeFactory scopeFactory,
    CoveConfiguration config,
    IEventBus eventBus,
    ILogger<EntityResearchJobService> logger)
{
    /// <summary>
    /// Turns a request into a run's options. The sources name servers by endpoint or name, in order of
    /// preference; without any, <paramref name="endpoint"/> alone when given, otherwise every
    /// configured server. Throws <see cref="ArgumentException"/> for a source that is not configured.
    /// </summary>
    public EntityResearchOptions BuildOptions(
        IEnumerable<string>? sources,
        string? endpoint,
        int? minConfidence,
        bool refreshLinked,
        IEnumerable<string>? excludeFields,
        bool createParentStudios)
    {
        var servers = config.Scraping.MetadataServers;
        var requested = (sources ?? []).Select(source => source.Trim()).Where(source => source.Length > 0).ToList();
        if (requested.Count == 0 && !string.IsNullOrWhiteSpace(endpoint))
            requested.Add(endpoint.Trim());

        var endpoints = new List<string>();
        foreach (var source in requested)
        {
            var server = servers.FirstOrDefault(candidate =>
                    string.Equals(EntityMatchScorer.NormalizeEndpoint(candidate.Endpoint), EntityMatchScorer.NormalizeEndpoint(source), StringComparison.OrdinalIgnoreCase)
                    || string.Equals(candidate.Name, source, StringComparison.OrdinalIgnoreCase))
                ?? throw new ArgumentException($"Configured metadata-server endpoint not found: {source}");
            if (!endpoints.Contains(server.Endpoint, StringComparer.OrdinalIgnoreCase))
                endpoints.Add(server.Endpoint);
        }

        if (requested.Count == 0)
        {
            endpoints = servers
                .Select(server => server.Endpoint)
                .Where(value => !string.IsNullOrWhiteSpace(value))
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();
        }

        if (endpoints.Count == 0)
            throw new ArgumentException("No metadata server is configured.");

        var defaults = config.Scraping.IdentifyDefaults;
        return new EntityResearchOptions
        {
            Endpoints = endpoints,
            Threshold = Math.Clamp(minConfidence ?? defaults.AutoApplyMinConfidence, 0, 100) / 100d,
            MultipleServers = IdentifyMultipleServerModes.Normalize(defaults.MultipleServers),
            RefreshLinked = refreshLinked,
            ExcludeFields = (excludeFields ?? []).ToList(),
            CreateParentStudios = createParentStudios,
        };
    }

    /// <summary>The options a manual apply in the Tagger adds other servers' records with.</summary>
    public EntityResearchOptions ManualApplyOptions(bool createParentStudios = true) => new()
    {
        Threshold = Math.Clamp(config.Scraping.IdentifyDefaults.AutoApplyMinConfidence, 0, 100) / 100d,
        MultipleServers = IdentifyMultipleServerModes.Normalize(config.Scraping.IdentifyDefaults.MultipleServers),
        CreateParentStudios = createParentStudios,
    };

    /// <summary>Queues a run. Performs no authorization: the gate belongs on the caller's route.</summary>
    public QueuedIdentifyRun Queue<TEntity, TMatch>(
        EntityResearchAdapter<TEntity, TMatch> adapter,
        IReadOnlyList<int> ids,
        EntityResearchOptions options,
        JobOwner? owner = null)
        where TEntity : class
    {
        // One id for every entity of this run, so the run's stored results can be listed together.
        var runId = Guid.NewGuid().ToString("N");
        var jobId = jobService.EnqueueFor(owner, $"metadata-server:{adapter.Plural}", $"Researching {ids.Count} {(ids.Count == 1 ? adapter.Kind : adapter.Plural)}", async (progress, ct) =>
        {
            using var scope = scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            var servers = scope.ServiceProvider.GetRequiredService<MetadataServerService>();
            var research = new EntityResearch<TEntity, TMatch>(db, servers, adapter);

            var entityIds = await adapter.ExistingIds(db, ids).OrderBy(id => id).ToListAsync(ct);
            var counts = new EntityResearchCounts { Total = entityIds.Count, Threshold = options.Threshold, Kind = adapter.Kind, Plural = adapter.Plural };
            // Distinct error messages per source, so a run whose queries failed does not read like one
            // that simply found no matches.
            var sourceErrors = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            void NoteSourceError(string source, string message)
            {
                if (!sourceErrors.TryGetValue(source, out var messages))
                    sourceErrors[source] = messages = [];
                if (!messages.Contains(message, StringComparer.Ordinal))
                    messages.Add(message);
            }

            // One entity at a time: they share this run's context and its pacing of the metadata
            // servers. The runner tracks each as a unit and waits out a database restart before
            // researching the entity again, which is why every attempt starts from a clean context.
            var batch = await jobService.RunItemsAsync(
                entityIds,
                async (entityId, unit, _) =>
                {
                    var failures = new List<string>();
                    void RecordFailure(string source, string message)
                    {
                        failures.Add($"{source}: {message}");
                        NoteSourceError(source, message);
                    }

                    db.ChangeTracker.Clear();
                    servers.ResetTrackedIdentityState();
                    var entity = await adapter.LoadAsync(db, entityId, ct)
                        ?? throw new InvalidOperationException($"The {adapter.Kind} no longer exists.");

                    // Without a refresh, a server the entity is already linked to is not asked again.
                    var linkedEndpoints = adapter.LinksOf(entity)
                        .Select(link => EntityMatchScorer.NormalizeEndpoint(servers.ConfiguredEndpointFor(link.Endpoint)))
                        .ToHashSet(StringComparer.OrdinalIgnoreCase);
                    var endpoints = options.RefreshLinked
                        ? options.Endpoints
                        : options.Endpoints.Where(endpoint => !linkedEndpoints.Contains(EntityMatchScorer.NormalizeEndpoint(endpoint))).ToList();
                    if (endpoints.Count == 0)
                    {
                        counts.AlreadyLinked++;
                        unit.Complete(JobUnitOutcome.Skipped, "Already linked to every selected server");
                        return;
                    }

                    IReadOnlyList<ScoredEntityMatch> scored = [];
                    var outcome = VideoMatchOutcomes.NoCandidates;
                    string? appliedSource = null;
                    string? appliedRemoteId = null;
                    try
                    {
                        var findings = await research.FindAsync(entity, endpoints, null, options.Threshold, ct);
                        foreach (var error in findings.SourceErrors)
                            RecordFailure(error.Source, error.Message);
                        scored = findings.Scored.Select(item => item.Scored).ToList();
                        foreach (var candidate in scored)
                        {
                            logger.LogTrace(
                                "Research {EntityKind} {EntityId}: candidate {CandidateId} '{CandidateName}' from {ServerName} scored {Confidence:P1} ({Signals})",
                                adapter.Kind, entityId, candidate.Candidate.Id, candidate.Candidate.Name, candidate.Candidate.ServerName, candidate.Confidence,
                                string.Join(", ", candidate.Signals.Select(signal => $"{signal.Key} {signal.Weight:+0.##;-0.##;0}")));
                        }

                        var best = EntityResearch<TEntity, TMatch>.Group(scored, options.Endpoints, options.Threshold)
                            .FirstOrDefault(group => !group.Primary.Rejected);
                        if (best != null && best.Primary.Confidence >= options.Threshold && !best.Primary.Candidate.Deleted)
                        {
                            var primary = best.Primary.Candidate;
                            appliedSource = primary.Endpoint;
                            appliedRemoteId = primary.Id;
                            var applied = await adapter.ApplyAsync(servers, entity, primary.Endpoint, primary.Id, options, ct);
                            if (!applied.Imported)
                            {
                                RecordFailure(primary.ServerName, "The record could not be fetched again to apply it.");
                                outcome = VideoMatchOutcomes.Failed;
                            }
                            else
                            {
                                await db.SaveChangesAsync(ct);
                                var warnings = applied.Warnings.ToList();
                                // The same record can clear the bar on several servers. Each such
                                // record is used; precedence decided which one the fields came from.
                                var others = best.Others
                                    .Where(other => other.Confidence >= options.Threshold && !other.Candidate.Deleted)
                                    .Select(EntityResearch<TEntity, TMatch>.ToRecord);
                                var added = await research.AddRecordsAsync(entity, primary.Endpoint, others, options, ct);
                                warnings.AddRange(added.Warnings);
                                // The first server's record is applied and saved; only the addition
                                // from the failing one is lost.
                                if (added.Failure is { } failure)
                                    NoteSourceError(failure.Source, failure.Message);
                                if (warnings.Count > 0)
                                {
                                    counts.Warnings++;
                                    logger.LogWarning("Research partially updated {EntityKind} {EntityId}: {Warnings}", adapter.Kind, entityId, string.Join(" ", warnings));
                                }

                                eventBus.Publish(new EntityEvent(adapter.UpdatedEvent, char.ToUpperInvariant(adapter.Kind[0]) + adapter.Kind[1..], entityId));
                                outcome = VideoMatchOutcomes.Applied;
                            }
                        }
                        else if (best != null)
                        {
                            // Candidates exist but none is sure enough: left for a person, with the candidates stored.
                            outcome = VideoMatchOutcomes.BelowThreshold;
                        }
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested && !DatabaseOutageGuard.IsDatabaseOutage(ex))
                    {
                        logger.LogWarning(ex, "Research failed for {EntityKind} {EntityId}", adapter.Kind, entityId);
                        RecordFailure(appliedSource == null ? "Metadata servers" : servers.ServerNameFor(appliedSource), ex.Message);
                        outcome = VideoMatchOutcomes.Failed;
                        appliedSource = null;
                        appliedRemoteId = null;
                    }

                    // An entity only counts as having no candidates when every query it needed actually ran.
                    if (outcome == VideoMatchOutcomes.NoCandidates && failures.Count > 0)
                        outcome = VideoMatchOutcomes.Failed;

                    db.ChangeTracker.Clear();
                    servers.ResetTrackedIdentityState();
                    await research.SaveResultAsync(
                        entityId, runId, outcome, options.Threshold, scored,
                        outcome == VideoMatchOutcomes.Applied ? appliedSource : null,
                        outcome == VideoMatchOutcomes.Applied ? appliedRemoteId : null,
                        failures.Count > 0 ? string.Join("; ", failures) : null, ct);

                    switch (outcome)
                    {
                        case VideoMatchOutcomes.Applied:
                            counts.Applied++;
                            unit.Complete(JobUnitOutcome.Succeeded);
                            break;
                        case VideoMatchOutcomes.BelowThreshold:
                            counts.BelowThreshold++;
                            unit.Complete(JobUnitOutcome.Skipped);
                            break;
                        case VideoMatchOutcomes.Failed:
                            counts.Failed++;
                            unit.Complete(JobUnitOutcome.Failed, $"{adapter.NameOf(entity)}: {string.Join("; ", failures)}");
                            break;
                        default:
                            counts.NoCandidates++;
                            unit.Complete(JobUnitOutcome.Skipped);
                            break;
                    }
                },
                progress,
                new JobItemsOptions<int>
                {
                    UnitId = (entityId, _) => entityId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ProgressLabel = $"Researching {adapter.Kind}",
                },
                ct);
            // An entity that failed outside the handling above (deleted mid-run, say) is a failure too.
            counts.Failed = Math.Max(counts.Failed, batch.FailedUnits);

            var summary = BuildSummary(counts, sourceErrors);
            progress.SetSummary(summary);
            if (counts.Failed > 0 || sourceErrors.Count > 0)
                logger.LogWarning("Research run {RunId} completed: {Summary}", runId, summary);
            else
                logger.LogInformation("Research run {RunId} completed: {Summary}", runId, summary);
        // Exclusive, as the batch tag jobs these routes queued before were: a run rewrites performers,
        // studios and tags, and creates the ones a match brings with it, which a scan must not race.
        }, exclusive: true);

        return new QueuedIdentifyRun(jobId, runId);
    }

    internal sealed class EntityResearchCounts
    {
        public int Total { get; init; }
        /// <summary>0 to 1.</summary>
        public double Threshold { get; init; }
        public string Kind { get; init; } = string.Empty;
        public string Plural { get; init; } = string.Empty;
        public int Applied { get; set; }
        public int BelowThreshold { get; set; }
        public int NoCandidates { get; set; }
        public int AlreadyLinked { get; set; }
        public int Failed { get; set; }
        public int Warnings { get; set; }
    }

    // The finished job's summary. Every entity lands in exactly one count; source errors are listed
    // even when another source still answered for the entity.
    internal static string BuildSummary(EntityResearchCounts counts, IReadOnlyDictionary<string, List<string>> sourceErrors)
    {
        const int maxMessagesPerSource = 3;
        const int maxMessageLength = 300;

        var summary = new StringBuilder($"Researched {counts.Total} {(counts.Total == 1 ? counts.Kind : counts.Plural)}: ");
        summary.Append($"{counts.Applied} applied");
        summary.Append($", {counts.BelowThreshold} below {Math.Round(counts.Threshold * 100):0}% confidence");
        summary.Append($", {counts.NoCandidates} with no candidates");
        if (counts.AlreadyLinked > 0)
            summary.Append($", {counts.AlreadyLinked} already linked");
        if (counts.Failed > 0)
            summary.Append($", {counts.Failed} failed");
        summary.Append('.');
        if (counts.Warnings > 0)
            summary.Append($" {counts.Warnings} saved with skipped conflicting names or aliases; see server logs for details.");

        if (sourceErrors.Count > 0)
        {
            summary.Append(" Source errors: ");
            summary.AppendJoin("; ", sourceErrors.Select(pair =>
            {
                var messages = pair.Value
                    .Take(maxMessagesPerSource)
                    .Select(message => message.Length > maxMessageLength ? message[..maxMessageLength] + "…" : message);
                var more = pair.Value.Count > maxMessagesPerSource ? $" (+{pair.Value.Count - maxMessagesPerSource} more)" : string.Empty;
                return $"{pair.Key}: {string.Join(" | ", messages)}{more}";
            }));
        }

        return summary.ToString();
    }
}
