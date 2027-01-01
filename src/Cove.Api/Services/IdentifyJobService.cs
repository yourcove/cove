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
using Microsoft.EntityFrameworkCore;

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
            // It leaves the scrapers out, so it would ask nobody and store "no candidates" for every new video.
            if (dryRun && endpoints.Count == 0)
                throw new InvalidOperationException("A run that applies nothing asks only metadata servers, and none is selected.");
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
                MarkOrganized = opts?.MarkOrganizedChoice ?? identifyDefaults.MarkOrganized,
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

            static bool SameEndpoint(string first, string second)
                => string.Equals(first.Trim().TrimEnd('/'), second.Trim().TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
            // A match from a server that is no longer set up cannot be applied, so it only stays to say what a
            // link on the video is.
            bool IsConfigured(string endpoint) => config.Scraping.MetadataServers.Any(server => SameEndpoint(server.Endpoint, endpoint));

            Task<Video> LoadVideoAsync(int videoId) => dbCtx.Videos
                .Include(entity => entity.Files).ThenInclude(file => file.Fingerprints)
                .Include(entity => entity.VideoTags)
                .Include(entity => entity.VideoPerformers)
                .Include(entity => entity.RemoteIds)
                .Include(entity => entity.Urls)
                .AsSplitQuery()
                .SingleAsync(entity => entity.Id == videoId, ct);

            // One video at a time: they share this run's context and its pacing of the metadata servers.
            // The runner tracks each as a unit, reports progress, and waits out a database restart
            // before researching the video again, which is why every attempt starts from a clean context.
            var batch = await jobService.RunItemsAsync(
                videoIds,
                async (videoId, unit, _) =>
                {
                    var videoFailures = new List<string>();
                    void RecordFailure(string source, string message)
                    {
                        videoFailures.Add($"{source}: {message}");
                        NoteSourceError(source, message);
                    }

                    dbCtx.ChangeTracker.Clear();
                    metadataServerSvc?.ResetTrackedIdentityState();
                    var video = await LoadVideoAsync(videoId);
                    var hasFingerprints = video.Files.Any(file => file.Fingerprints.Count > 0);
                    IReadOnlyList<ScoredMatch> scored = [];
                    var outcome = VideoMatchOutcomes.NoCandidates;
                    string? appliedSource = null;
                    string? appliedRemoteId = null;
                    string? mergeSource = null;
                    var waitsForAPerson = false;
                    // Which servers were checked in full: only their earlier matches are replaced.
                    IReadOnlyList<string> answered = [];
                    bool KeepsEarlier(string endpoint, bool linked) => (linked || IsConfigured(endpoint)) && !answered.Any(other => SameEndpoint(other, endpoint));
                    // The best match's record on each server, so that applying it later chooses as this run would.
                    IReadOnlyList<MatchServerRecordDto>? records = null;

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
                            answered = gathered.AnsweredEndpoints;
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
                            var linkQuestioned = scored.Any(candidate => candidate.LinkQuestioned)
                                || await evidence.LinkStaysQuestionedAsync(video.Id, scored, KeepsEarlier, ct);
                            if (best != null && !linkQuestioned)
                                records = ResearchPlanner.RecordsOf(best, PrecedenceOf);
                            if (linkQuestioned)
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

                                waitsForAPerson = await evidence.WaitsForAPersonAsync(video.Id, threshold, scored, records, KeepsEarlier, ct);
                                if (dryRun || waitsForAPerson)
                                {
                                    // Saving it beside the earlier matches is what turns it into one to review.
                                    outcome = VideoMatchOutcomes.WouldApply;
                                }
                                else
                                {
                                    mergeSource = primary.MetadataServerName;
                                    // Nobody looks at this apply, so it never replaces what a person entered.
                                    var videoImport = VideoHandEdits.Protect(importConfig, await RefreshHandEditedAsync(dbCtx, video, ct));
                                    var imported = await metadataServerSvc.MergeVideoWithWarningsAsync(video, primary.Endpoint, primary.Id, videoImport, ct);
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
                                            dbCtx, metadataServerSvc, video, primary, others, videoImport, multipleServers, logger, ct);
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
                        catch (Exception ex) when (!ct.IsCancellationRequested && !DatabaseOutageGuard.IsDatabaseOutage(ex))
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
                            var scraperId = await TryScraperResearchVideoAsync(dbCtx, video, enabledScraperIds, opts, identifyDefaults, scraperSvc, scrapeAttemptSvc, ct);
                            if (scraperId != null)
                            {
                                outcome = VideoMatchOutcomes.Applied;
                                appliedSource = $"scraper:{scraperId}";
                            }
                        }
                        catch (Exception ex) when (!ct.IsCancellationRequested && !DatabaseOutageGuard.IsDatabaseOutage(ex))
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
                        video.Id, runId, outcome, threshold, scored, records, appliedSource, appliedRemoteId,
                        videoFailures.Count > 0 ? string.Join("; ", videoFailures) : null,
                        KeepsEarlier, ct);
                    if (waitsForAPerson && outcome == VideoMatchOutcomes.WouldApply)
                        outcome = VideoMatchOutcomes.BelowThreshold;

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
                            if (waitsForAPerson)
                                counts.Contested++;
                            else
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
                },
                progress,
                new JobItemsOptions<int>
                {
                    UnitId = (videoId, _) => videoId.ToString(System.Globalization.CultureInfo.InvariantCulture),
                    ProgressLabel = "Researching video",
                },
                ct);
            // A video that failed outside the handling above (deleted mid-run, say) is a failure too.
            counts.Failed = Math.Max(counts.Failed, batch.FailedUnits);

            var summary = BuildResearchSummary(counts, sourceErrors);
            progress.SetSummary(summary);
            if (counts.Failed > 0 || sourceErrors.Count > 0)
                logger.LogWarning("Research run {RunId} completed: {Summary}", runId, summary);
            else
                logger.LogInformation("Research run {RunId} completed: {Summary}", runId, summary);
        }, exclusive: false);

        return new QueuedIdentifyRun(jobId, runId);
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
        /// <summary>Sure enough, but a match this run did not check points at another scene.</summary>
        public int Contested { get; set; }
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
        if (counts.Contested > 0)
            summary.Append($", {counts.Contested} left for you to review because another match points at a different scene");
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

    // The sources can take a while to answer, and the person may have edited the video since it was loaded.
    private static async Task<List<string>?> RefreshHandEditedAsync(CoveContext dbCtx, Video video, CancellationToken ct)
    {
        await dbCtx.Entry(video).ReloadAsync(ct);
        return (await VideoHandEdits.LoadAsync(dbCtx, [video], ct)).GetValueOrDefault(video.Id);
    }

    // Applies what a scraper returns for a URL already on the video, and returns the scraper's id, or
    // null when nothing was applied. A scrape carries no duration and no fingerprint, so the URL is the
    // only thing tying it to the file; the checks here are what keeps that from being a guess.
    private async Task<string?> TryScraperResearchVideoAsync(
        CoveContext dbCtx,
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

                var handEdited = await RefreshHandEditedAsync(dbCtx, video, ct);
                var applied = await scrapeAttemptSvc.ApplyAttemptAsync(attempt.Id, BuildScraperIdentifyApplyDto(video, opts, identifyDefaults, handEdited), ct);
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
    // there, "merge" fills a single-value field the video leaves empty, and a hand-edited field is left alone.
    internal static ApplyVideoScrapeAttemptDto BuildScraperIdentifyApplyDto(Video video, IdentifyOptionsDto? opts, IdentifyDefaultsConfig identifyDefaults, IReadOnlyCollection<string>? handEdited = null)
    {
        var strategies = opts?.FieldStrategies;
        string Strategy(string key) => handEdited?.Contains(key, StringComparer.OrdinalIgnoreCase) == true ? "ignore" : strategies != null && strategies.TryGetValue(key, out var value) && !string.IsNullOrWhiteSpace(value)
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
            MarkOrganized: opts?.MarkOrganizedChoice ?? identifyDefaults.MarkOrganized);
    }
}
