using System.Text;
using System.Text.Json;
using Cove.Api.Services.Matching;
using Cove.Core.Common;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Events;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Services;
using Cove.Api.Middleware;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Cove.Api.Services;

/// <summary>The job a Research run was queued as, and the id its stored results share.</summary>
public sealed record QueuedIdentifyRun(string JobId, string RunId);

/// <summary>
/// Runs Research as a host job: for each video, gather candidates from the selected metadata servers,
/// score every one (MatchScorer), and apply the best when its confidence reaches the threshold. What
/// was found and what was not applied is stored per video, so nothing the run saw is lost. The job
/// type keeps the feature's earlier name, "identify".
/// </summary>
public sealed class IdentifyJobService(
    IJobService jobService,
    IServiceScopeFactory scopeFactory,
    CoveConfiguration config,
    IEventBus eventBus,
    ILogger<IdentifyJobService> logger) : IIdentifyService
{
    // How often one video is researched again after the database dropped out under it.
    private const int AttemptsPerVideo = 3;

    /// <summary>How often a run waiting for the database checks whether it is back.</summary>
    internal TimeSpan DatabaseWaitInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>How long a run waits for the database before it stops with an error.</summary>
    internal TimeSpan DatabaseWaitLimit { get; set; } = TimeSpan.FromMinutes(10);

    string IIdentifyService.Start(IdentifyOptionsDto? options) => Queue(options).JobId;

    /// <summary>Queues a run. Performs no authorization: the gate belongs on the caller's route.</summary>
    public QueuedIdentifyRun Queue(IdentifyOptionsDto? opts)
    {
        // One id for every video of this run, so the run's stored results can be listed together.
        var runId = Guid.NewGuid().ToString("N");
        var jobId = jobService.Enqueue("identify", "Researching videos", async (progress, ct) =>
        {
            using var scope = scopeFactory.CreateScope();
            var dbCtx = scope.ServiceProvider.GetRequiredService<CoveContext>();
            var metadataServerSvc = scope.ServiceProvider.GetService<MetadataServerService>();
            var scraperSvc = scope.ServiceProvider.GetService<ScraperService>();
            var scrapeAttemptSvc = scope.ServiceProvider.GetService<ScrapeAttemptService>();
            var evidence = new MatchEvidenceService(dbCtx);

            var videoIds = opts?.VideoIds?.Count > 0
                ? await dbCtx.Videos
                    .Where(video => opts.VideoIds.Contains(video.Id))
                    .Select(video => video.Id)
                    .ToListAsync(ct)
                : await dbCtx.Videos
                    .Select(video => video.Id)
                    .ToListAsync(ct);

            var identifyDefaults = config.Scraping.IdentifyDefaults;
            var threshold = Math.Clamp(opts?.MinConfidence ?? identifyDefaults.AutoApplyMinConfidence, 0, 100) / 100d;
            var dryRun = opts?.DryRun ?? false;
            var multipleServers = IdentifyMultipleServerModes.Normalize(identifyDefaults.MultipleServers);

            // Metadata servers in precedence order: as selected for this run, otherwise as configured.
            var endpoints = ResolveIdentifyMetadataServerEndpoints(opts?.Sources, config.Scraping.MetadataServers)
                ?? config.Scraping.MetadataServers
                    .Select(server => server.Endpoint)
                    .Where(endpoint => !string.IsNullOrWhiteSpace(endpoint))
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .ToList();
            var sourceOrder = endpoints
                .Select((endpoint, index) => new { endpoint, index })
                .ToDictionary(item => item.endpoint, item => item.index, StringComparer.OrdinalIgnoreCase);
            int PrecedenceOf(MetadataServerVideoMatchDto match)
                => sourceOrder.TryGetValue(match.Endpoint, out var index) ? index : int.MaxValue;

            // Which URL-capable video scrapers are enabled as sources (null = all eligible; empty = the
            // caller selected only metadata servers, so the scraper stage is skipped).
            var enabledScraperIds = ResolveIdentifyScraperIds(opts?.Sources, scraperSvc);

            var importConfig = new MetadataServerVideoImportRequestDto
            {
                SetCoverImage = opts?.SetCoverImage ?? true,
                SetTags = opts?.SetTags ?? true,
                SetPerformers = opts?.SetPerformers ?? true,
                SetStudio = opts?.SetStudio ?? true,
                OnlyExistingTags = !(opts?.CreateTags ?? identifyDefaults.CreateTags),
                OnlyExistingPerformers = !(opts?.CreatePerformers ?? identifyDefaults.CreatePerformers),
                OnlyExistingStudio = !(opts?.CreateStudios ?? identifyDefaults.CreateStudios),
                MarkOrganized = opts?.MarkOrganized ?? false,
                FieldStrategies = opts?.FieldStrategies,
                PerformerGenders = opts?.PerformerGenders,
                SkipSingleNamePerformers = opts?.SkipSingleNamePerformers ?? true,
            };

            var total = videoIds.Count;
            var counts = new ResearchCounts { Total = total, Threshold = threshold, DryRun = dryRun };
            // Distinct error messages per source, so a run whose queries failed does not read like one
            // that simply found no matches.
            var sourceErrors = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            var sourceNames = config.Scraping.MetadataServers
                .GroupBy(server => server.Endpoint, StringComparer.OrdinalIgnoreCase)
                .ToDictionary(group => group.Key, group => group.First().Name, StringComparer.OrdinalIgnoreCase);
            void NoteSourceError(string source, string message)
            {
                if (!sourceErrors.TryGetValue(source, out var messages))
                    sourceErrors[source] = messages = [];
                if (!messages.Contains(message, StringComparer.Ordinal))
                    messages.Add(message);
            }

            Task<Video> LoadVideoAsync(int videoId) => dbCtx.Videos
                .Include(entity => entity.Files).ThenInclude(file => file.Fingerprints)
                .Include(entity => entity.VideoTags)
                .Include(entity => entity.VideoPerformers)
                .Include(entity => entity.RemoteIds)
                .Include(entity => entity.Urls)
                .AsSplitQuery()
                .SingleAsync(entity => entity.Id == videoId, ct);

            progress.DeclareUnitCount(total);
            for (var i = 0; i < total; i++)
            {
                ct.ThrowIfCancellationRequested();
                progress.Report((double)(i + 1) / total, $"Researching video {i + 1}/{total}");
                using var unit = progress.StartUnit(videoIds[i].ToString(System.Globalization.CultureInfo.InvariantCulture));
                // The database can restart under a long run: a crash and its recovery take seconds.
                // That is waited for and the video is researched again; it does not end the run.
                for (var attempt = 1; ; attempt++)
                {
                    try
                    {
                        var videoFailures = new List<string>();
                        void RecordFailure(string source, string message)
                        {
                            videoFailures.Add($"{source}: {message}");
                            NoteSourceError(source, message);
                        }

                        dbCtx.ChangeTracker.Clear();
                        metadataServerSvc?.ResetTrackedIdentityState();
                        var video = await LoadVideoAsync(videoIds[i]);
                        var hasFingerprints = video.Files.Any(file => file.Fingerprints.Count > 0);
                        IReadOnlyList<ScoredMatch> scored = [];
                        var outcome = VideoMatchOutcomes.NoCandidates;
                        string? appliedSource = null;
                        string? appliedRemoteId = null;
                        string? mergeSource = null;

                        if (metadataServerSvc != null && endpoints.Count > 0)
                        {
                            // One failing source does not keep the remaining ones from being asked.
                            var gathered = await metadataServerSvc.GatherResearchCandidatesAsync(video, endpoints, null, ct);
                            var candidates = gathered.Candidates;
                            foreach (var error in gathered.SourceErrors)
                                RecordFailure(error.Source, error.Message);

                            try
                            {
                                scored = await evidence.ScoreAsync(video, candidates, ct);
                                foreach (var candidate in scored)
                                {
                                    logger.LogTrace(
                                        "Research video {VideoId}: candidate {CandidateId} '{CandidateTitle}' from {ServerName} scored {Confidence:P1} ({Signals})",
                                        video.Id,
                                        candidate.Match.Id,
                                        candidate.Match.Title,
                                        candidate.Match.MetadataServerName,
                                        candidate.Confidence,
                                        string.Join(", ", candidate.Signals.Select(signal => $"{signal.Key} {signal.Weight:+0.##;-0.##;0}")));
                                }

                                var best = ResearchPlanner.Group(scored, PrecedenceOf, threshold).FirstOrDefault(group => !group.Primary.Rejected);
                                if (scored.Any(candidate => candidate.LinkQuestioned))
                                {
                                    // The video is linked to one scene and the evidence says another. A run
                                    // neither refreshes the video from a link it doubts nor swaps the link
                                    // on its own: what the old record put on the video would stay behind.
                                    outcome = VideoMatchOutcomes.LinkQuestioned;
                                }
                                else if (best != null && best.Primary.Confidence >= threshold)
                                {
                                    // The same scene can clear the bar on several servers. Each such record is
                                    // used; precedence decides which one the fields come from.
                                    var primary = best.Primary.Match;
                                    var others = best.Others
                                        .Where(other => other.Confidence >= threshold)
                                        .Select(other => new MatchServerRecordDto
                                        {
                                            Endpoint = other.Match.Endpoint,
                                            ServerName = other.Match.MetadataServerName,
                                            RemoteId = other.Match.Id,
                                            Confidence = other.Confidence,
                                        })
                                        .ToList();
                                    appliedSource = primary.Endpoint;
                                    appliedRemoteId = primary.Id;

                                    if (dryRun)
                                    {
                                        outcome = VideoMatchOutcomes.WouldApply;
                                    }
                                    else
                                    {
                                        mergeSource = primary.MetadataServerName;
                                        var imported = await metadataServerSvc.MergeVideoWithWarningsAsync(video, primary.Endpoint, primary.Id, importConfig, ct);
                                        if (!imported.Imported)
                                        {
                                            RecordFailure(primary.MetadataServerName, "The scene could not be fetched again to apply it.");
                                            outcome = VideoMatchOutcomes.Failed;
                                        }
                                        else
                                        {
                                            // Saved before the next server's record is merged in: a studio the
                                            // first record created has no id until then, and the merge would
                                            // take the video for one without a studio.
                                            await dbCtx.SaveChangesAsync(ct);
                                            var warnings = imported.Warnings.ToList();
                                            var added = await ResearchPlanner.ApplySecondariesAsync(
                                                dbCtx, metadataServerSvc, video, primary, others, importConfig, multipleServers, logger, ct);
                                            warnings.AddRange(added.Warnings);
                                            // The first server's record is applied and saved; only the
                                            // addition from the failing one is lost.
                                            if (added.Failure is { } failure)
                                                NoteSourceError(failure.Source, failure.Message);

                                            if (warnings.Count > 0)
                                            {
                                                counts.Warnings++;
                                                logger.LogWarning("Research partially updated video {VideoId}: {Warnings}", video.Id, string.Join(" ", warnings));
                                            }
                                            eventBus.Publish(new EntityEvent(EventType.VideoUpdated, "Video", video.Id));
                                            outcome = VideoMatchOutcomes.Applied;
                                        }
                                    }
                                }
                                else if (best != null)
                                {
                                    // Candidates exist but none is sure enough: left for a person, with the
                                    // candidates stored, and not handed to the scrapers.
                                    outcome = VideoMatchOutcomes.BelowThreshold;
                                }
                            }
                            catch (Exception ex) when (!ct.IsCancellationRequested && !IsDatabaseOutage(ex))
                            {
                                logger.LogWarning(ex, "Research failed for video {VideoId}", video.Id);
                                RecordFailure(mergeSource ?? "Metadata servers", ex.Message);
                                outcome = VideoMatchOutcomes.Failed;
                                dbCtx.ChangeTracker.Clear();
                                metadataServerSvc.ResetTrackedIdentityState();
                                video = await LoadVideoAsync(video.Id);
                            }
                        }

                        // Scrapers work from a URL already on the video. A scrape always saves an attempt, so a
                        // dry run leaves them out.
                        if (outcome == VideoMatchOutcomes.NoCandidates && !dryRun && scraperSvc != null && scrapeAttemptSvc != null
                            && (enabledScraperIds == null || enabledScraperIds.Count > 0))
                        {
                            try
                            {
                                var scraperId = await TryScraperResearchVideoAsync(video, enabledScraperIds, opts, identifyDefaults, scraperSvc, scrapeAttemptSvc, ct);
                                if (scraperId != null)
                                {
                                    outcome = VideoMatchOutcomes.Applied;
                                    appliedSource = $"scraper:{scraperId}";
                                }
                            }
                            catch (Exception ex) when (!ct.IsCancellationRequested && !IsDatabaseOutage(ex))
                            {
                                logger.LogWarning(ex, "Scraper research failed for video {VideoId}", video.Id);
                                RecordFailure("Scrapers", ex.Message);
                                dbCtx.ChangeTracker.Clear();
                                metadataServerSvc?.ResetTrackedIdentityState();
                            }
                        }

                        // A video only counts as having no candidates when every query it needed actually ran.
                        if (outcome == VideoMatchOutcomes.NoCandidates && videoFailures.Count > 0)
                            outcome = VideoMatchOutcomes.Failed;

                        dbCtx.ChangeTracker.Clear();
                        await evidence.SaveResultAsync(
                            video.Id, runId, outcome, threshold, scored, appliedSource, appliedRemoteId,
                            videoFailures.Count > 0 ? string.Join("; ", videoFailures) : null, ct);

                        switch (outcome)
                        {
                            case VideoMatchOutcomes.Applied:
                                counts.Applied++;
                                unit.Complete(JobUnitOutcome.Succeeded);
                                break;
                            case VideoMatchOutcomes.WouldApply:
                                counts.WouldApply++;
                                unit.Complete(JobUnitOutcome.Succeeded);
                                break;
                            case VideoMatchOutcomes.BelowThreshold:
                                counts.BelowThreshold++;
                                unit.Complete(JobUnitOutcome.Skipped);
                                break;
                            case VideoMatchOutcomes.LinkQuestioned:
                                counts.LinkQuestioned++;
                                unit.Complete(JobUnitOutcome.Skipped);
                                break;
                            case VideoMatchOutcomes.Failed:
                                counts.Failed++;
                                unit.Complete(JobUnitOutcome.Failed, $"Video {video.Id}: {string.Join("; ", videoFailures)}");
                                break;
                            default:
                                counts.NoCandidates++;
                                unit.Complete(JobUnitOutcome.Skipped);
                                break;
                        }

                        break;
                    }
                    catch (Exception ex) when (!ct.IsCancellationRequested && attempt < AttemptsPerVideo && IsDatabaseOutage(ex))
                    {
                        logger.LogWarning(ex,
                            "The database became unavailable while researching video {VideoId} (attempt {Attempt} of {Attempts}); waiting for it",
                            videoIds[i], attempt, AttemptsPerVideo);
                        dbCtx.ChangeTracker.Clear();
                        metadataServerSvc?.ResetTrackedIdentityState();
                        progress.Report((double)(i + 1) / total, $"Waiting for the database (video {i + 1}/{total})");
                        await WaitForDatabaseAsync(dbCtx, ct);
                    }
                }
            }

            var summary = BuildResearchSummary(counts, sourceErrors);
            progress.SetSummary(summary);
            if (counts.Failed > 0 || sourceErrors.Count > 0)
                logger.LogWarning("Research run {RunId} completed: {Summary}", runId, summary);
            else
                logger.LogInformation("Research run {RunId} completed: {Summary}", runId, summary);
        }, exclusive: false);

        return new QueuedIdentifyRun(jobId, runId);
    }

    // A connection that dropped, or a server that reported itself going down (PostgreSQL's FATAL and
    // PANIC: a crashed backend, a shutdown, recovery). Not a statement the server refused.
    internal static bool IsDatabaseOutage(Exception exception)
    {
        if (DatabaseUnavailableExceptionClassifier.IsTransientDatabaseConnectionFailure(exception))
            return true;
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException { Severity: "FATAL" or "PANIC" })
                return true;
        }

        return false;
    }

    private async Task WaitForDatabaseAsync(CoveContext db, CancellationToken ct)
    {
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        while (!await db.Database.CanConnectAsync(ct))
        {
            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) > DatabaseWaitLimit)
            {
                throw new InvalidOperationException(
                    $"The database stayed unavailable for more than {DatabaseWaitLimit.TotalMinutes:0} minutes, so the run stopped. Videos researched so far keep their results.");
            }

            await Task.Delay(DatabaseWaitInterval, ct);
        }
    }

    internal sealed class ResearchCounts
    {
        public int Total { get; init; }
        /// <summary>0 to 1.</summary>
        public double Threshold { get; init; }
        public bool DryRun { get; init; }
        public int Applied { get; set; }
        public int WouldApply { get; set; }
        public int BelowThreshold { get; set; }
        public int LinkQuestioned { get; set; }
        public int NoCandidates { get; set; }
        public int Failed { get; set; }
        public int Warnings { get; set; }
    }

    // The finished Research job's summary. Every video lands in exactly one count. Failed videos are
    // those a source error left without candidates; source errors are listed even when another source
    // still answered for the video.
    internal static string BuildResearchSummary(ResearchCounts counts, IReadOnlyDictionary<string, List<string>> sourceErrors)
    {
        const int maxMessagesPerSource = 3;
        const int maxMessageLength = 300;

        var summary = new StringBuilder($"Researched {counts.Total} {(counts.Total == 1 ? "video" : "videos")}: ");
        summary.Append(counts.DryRun ? $"{counts.WouldApply} would be applied" : $"{counts.Applied} applied");
        summary.Append($", {counts.BelowThreshold} below {Math.Round(counts.Threshold * 100):0}% confidence");
        if (counts.LinkQuestioned > 0)
            summary.Append($", {counts.LinkQuestioned} linked to a scene the evidence does not support (left as they are; filter videos by Research result to review them)");
        summary.Append($", {counts.NoCandidates} with no candidates");
        if (counts.Failed > 0)
            summary.Append($", {counts.Failed} failed");
        summary.Append('.');
        if (counts.DryRun)
            summary.Append(" Dry run: no video was changed.");
        if (counts.Warnings > 0)
            summary.Append($" {counts.Warnings} saved with skipped conflicting tag names or aliases; see server logs for details.");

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

    private static List<string>? ResolveIdentifyMetadataServerEndpoints(List<string>? sources, IReadOnlyList<MetadataServerInstance> metadataServers)
    {
        if (sources == null || sources.Count == 0)
            return null;

        var endpoints = new List<string>();
        foreach (var source in sources.Select(source => source.Trim()).Where(source => source.Length > 0))
        {
            var server = metadataServers.FirstOrDefault(candidate =>
                string.Equals(candidate.Endpoint, source, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(candidate.Name, source, StringComparison.OrdinalIgnoreCase));

            if (server == null)
                continue;

            if (!endpoints.Contains(server.Endpoint, StringComparer.OrdinalIgnoreCase))
                endpoints.Add(server.Endpoint);
        }

        return endpoints;
    }

    // Resolves which URL-capable video scrapers are enabled as identify sources. Returns null when no
    // explicit sources were given (all scrapers eligible), or the set of scraper ids named in the
    // sources list (empty when the caller selected only metadata servers, so the scraper stage skips).
    private static HashSet<string>? ResolveIdentifyScraperIds(List<string>? sources, ScraperService? scraperSvc)
    {
        if (scraperSvc == null)
            return [];

        var videoScrapers = scraperSvc.GetScrapers()
            .Where(scraper => string.Equals(scraper.EntityType, EntityKinds.Video, StringComparison.OrdinalIgnoreCase)
                && scraper.SupportedScrapes.Any(kind => string.Equals(kind, "URL", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        if (sources == null || sources.Count == 0)
            return null;

        var enabled = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var source in sources.Select(source => source.Trim()).Where(source => source.Length > 0))
        {
            var match = videoScrapers.FirstOrDefault(scraper =>
                string.Equals(scraper.Id, source, StringComparison.OrdinalIgnoreCase) ||
                string.Equals(scraper.Name, source, StringComparison.OrdinalIgnoreCase));
            if (match != null)
                enabled.Add(match.Id);
        }

        return enabled;
    }

    // Applies what a scraper returns for a URL already on the video, and returns the scraper's id, or
    // null when nothing was applied. A scrape carries no duration and no fingerprint, so the URL is the
    // only thing tying it to the file; the checks here are what keeps that from being a guess.
    private async Task<string?> TryScraperResearchVideoAsync(
        Video video,
        HashSet<string>? enabledScraperIds,
        IdentifyOptionsDto? opts,
        IdentifyDefaultsConfig identifyDefaults,
        ScraperService scraperSvc,
        ScrapeAttemptService scrapeAttemptSvc,
        CancellationToken ct)
    {
        // A URL on a video that is linked to a metadata server may have come from that server's record,
        // so it does not say where this file came from.
        if (video.RemoteIds.Count > 0)
            return null;

        var urls = video.Urls
            .OrderBy(item => item.Id)
            .Select(item => item.Url)
            .Where(url => !string.IsNullOrWhiteSpace(url))
            .ToList();

        foreach (var url in urls)
        {
            foreach (var candidate in scraperSvc.FindScrapersForUrl(url, EntityKinds.Video))
            {
                if (enabledScraperIds != null && !enabledScraperIds.Contains(candidate.Id))
                    continue;
                // A scraper that takes any URL was not written for this site.
                if (scraperSvc.IsCatchAllForUrl(url, candidate))
                    continue;

                var attempt = await scrapeAttemptSvc.CreateAttemptAsync(
                    new CreateScrapeAttemptDto(candidate.Id, EntityKinds.Video, video.Id, "url", url, null, null),
                    ct);

                if (attempt.Status != ScrapeAttemptStatuses.Success)
                    continue;
                // A result holding nothing but the URL it was given describes nothing.
                if (!ScrapeDescribesVideo(attempt.ResultJson))
                {
                    logger.LogTrace("Research video {VideoId}: scraper {ScraperId} returned no descriptive field for {Url}", video.Id, candidate.Id, url);
                    continue;
                }

                var applied = await scrapeAttemptSvc.ApplyAttemptAsync(attempt.Id, BuildScraperIdentifyApplyDto(video, opts, identifyDefaults), ct);
                if (applied == null)
                    continue;

                logger.LogTrace("Research video {VideoId}: applied scraper {ScraperId} from URL {Url}", video.Id, candidate.Id, url);
                return candidate.Id;
            }
        }

        return null;
    }

    private static readonly HashSet<string> DescriptiveScrapeFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "Title", "Name", "Details", "Date", "Director", "Studio", "StudioName",
        "Performers", "Performer", "PerformerNames", "Tags", "Tag", "TagNames", "Image", "ImageUrl",
    };

    internal static bool ScrapeDescribesVideo(string? resultJson)
    {
        if (string.IsNullOrWhiteSpace(resultJson))
            return false;

        using var document = JsonDocument.Parse(resultJson);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            return false;

        foreach (var property in document.RootElement.EnumerateObject())
        {
            if (!DescriptiveScrapeFields.Contains(property.Name))
                continue;

            var hasValue = property.Value.ValueKind switch
            {
                JsonValueKind.String => !string.IsNullOrWhiteSpace(property.Value.GetString()),
                JsonValueKind.Array => property.Value.GetArrayLength() > 0,
                JsonValueKind.Object => property.Value.EnumerateObject().Any(),
                _ => false,
            };
            if (hasValue)
                return true;
        }

        return false;
    }

    // Translates the research options into a scraper apply plan: per-field overwrite/merge/ignore plus
    // the create-missing / mark-organized toggles, mirroring the metadata-server import config. As
    // there, "merge" fills a single-value field the video leaves empty.
    private static ApplyVideoScrapeAttemptDto BuildScraperIdentifyApplyDto(Video video, IdentifyOptionsDto? opts, IdentifyDefaultsConfig identifyDefaults)
    {
        var strategies = opts?.FieldStrategies;
        string Strategy(string key) => strategies != null && strategies.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
            ? value.Trim().ToLowerInvariant()
            : "merge";

        static string ModeFor(string strategy) => strategy switch
        {
            "ignore" => "skip",
            "overwrite" => "replace",
            _ => "merge",
        };

        var emptyFields = new Dictionary<string, bool>(StringComparer.OrdinalIgnoreCase)
        {
            ["title"] = string.IsNullOrWhiteSpace(video.Title),
            ["code"] = string.IsNullOrWhiteSpace(video.Code),
            ["details"] = string.IsNullOrWhiteSpace(video.Details),
            ["director"] = string.IsNullOrWhiteSpace(video.Director),
            ["date"] = video.Date == null,
        };
        var replaceFields = new List<string>();
        foreach (var (field, empty) in emptyFields)
        {
            var strategy = Strategy(field);
            if (strategy == "overwrite" || (strategy == "merge" && empty))
                replaceFields.Add(field);
        }
        if (opts?.SetCoverImage ?? true)
            replaceFields.Add("image");

        var collectionModes = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            // Never "replace": that would drop the URL the scrape started from.
            ["urls"] = Strategy("urls") == "ignore" ? "skip" : "merge",
            ["tags"] = (opts?.SetTags ?? true) ? ModeFor(Strategy("tags")) : "skip",
            ["performers"] = (opts?.SetPerformers ?? true) ? ModeFor(Strategy("performers")) : "skip",
            ["studio"] = (opts?.SetStudio ?? true) ? ModeFor(Strategy("studio")) : "skip",
        };

        return new ApplyVideoScrapeAttemptDto(
            ReplaceFields: replaceFields,
            CollectionModes: collectionModes,
            CreateMissingTags: opts?.CreateTags ?? identifyDefaults.CreateTags,
            CreateMissingPerformers: opts?.CreatePerformers ?? identifyDefaults.CreatePerformers,
            CreateMissingStudio: opts?.CreateStudios ?? identifyDefaults.CreateStudios,
            MarkOrganized: opts?.MarkOrganized ?? false);
    }
}
