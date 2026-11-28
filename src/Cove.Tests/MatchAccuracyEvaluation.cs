using System.Text;
using System.Text.Json;
using Cove.Api.Services;
using Cove.Api.Services.Matching;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Tests;

// Measures Research on a real library without changing it. Videos that are already linked to a
// metadata server are researched as if they were not, and what Research would apply is compared
// with what they are linked to. It runs the same search, scoring and grouping a run uses.
//
// It never runs on its own. Set COVE_MATCH_EVAL_OUT to a folder. It works in two steps:
//
//  1. Capture (needs COVE_MATCH_EVAL_HOME, a Cove data folder holding cove-config.json, and
//     COVE_MATCH_EVAL_CONNECTION, that library's database). For each sampled video the candidates
//     the servers return and the local evidence are saved to the folder. Every database session is
//     read-only, so a write fails instead of happening, and only queries are sent to the servers.
//     Videos already captured are skipped, so an interrupted run carries on.
//  2. Score (always). The captures are scored with the current weights and the report is written.
//     Without the two capture variables only this step runs, so a change to the weights can be
//     measured in seconds on the same candidates.
public sealed class MatchAccuracyEvaluation
{
    private static readonly double[] Thresholds = [0.99, 0.97, 0.95, 0.90, 0.80, 0.50];
    private static readonly JsonSerializerOptions Json = new() { PropertyNameCaseInsensitive = true };

    [Fact]
    public async Task ResearchAgreesWithExistingLinks()
    {
        var outFolder = Environment.GetEnvironmentVariable("COVE_MATCH_EVAL_OUT");
        if (string.IsNullOrWhiteSpace(outFolder))
            Assert.Skip("Set COVE_MATCH_EVAL_OUT (and, to capture, COVE_MATCH_EVAL_HOME and COVE_MATCH_EVAL_CONNECTION) to run the evaluation.");

        var ct = TestContext.Current.CancellationToken;
        var captureFolder = Path.Combine(outFolder, "captures");
        Directory.CreateDirectory(captureFolder);

        var home = Environment.GetEnvironmentVariable("COVE_MATCH_EVAL_HOME");
        var connection = Environment.GetEnvironmentVariable("COVE_MATCH_EVAL_CONNECTION");
        if (!string.IsNullOrWhiteSpace(home) && !string.IsNullOrWhiteSpace(connection))
            await CaptureAsync(home, connection, captureFolder, ct);

        var captures = new List<Capture>();
        foreach (var file in Directory.EnumerateFiles(captureFolder, "*.json").OrderBy(path => path, StringComparer.Ordinal))
            captures.Add(JsonSerializer.Deserialize<Capture>(await File.ReadAllTextAsync(file, ct), Json)!);
        Assert.NotEmpty(captures);

        var rows = captures.Select(capture => Score(capture, textOnly: false)).ToList();
        // The same videos as if they had no fingerprints: only what the text search found, and no
        // fingerprint evidence.
        var textRows = captures.Where(capture => capture.TextCandidates != null)
            .Select(capture => Score(capture, textOnly: true)).ToList();
        await File.WriteAllTextAsync(Path.Combine(outFolder, "match-eval-text-rows.json"), JsonSerializer.Serialize(textRows), ct);
        await File.WriteAllTextAsync(Path.Combine(outFolder, "match-eval-text-summary.md"), Summarize(textRows), ct);
        // The same search results with the linked scene taken out, as for a video whose scene no server
        // holds: whatever would be applied then is a false match. Reported as unlinked videos.
        var absentRows = captures.Where(capture => capture.Linked && capture.TextCandidates != null)
            .Select(capture => Score(WithoutLinkedScene(capture), textOnly: true)).ToList();
        await File.WriteAllTextAsync(Path.Combine(outFolder, "match-eval-absent-summary.md"), Summarize(absentRows), ct);
        await File.WriteAllTextAsync(Path.Combine(outFolder, "match-eval-rows.json"), JsonSerializer.Serialize(rows), ct);
        await File.WriteAllTextAsync(Path.Combine(outFolder, "match-eval-summary.md"), Summarize(rows), ct);
        await File.WriteAllTextAsync(Path.Combine(outFolder, "match-eval-link-audit.md"), AuditLinks(captures), ct);
    }

    // The linked videos scored as a run scores them, with their links: which links a run would
    // question, and what it would put in their place.
    private static string AuditLinks(List<Capture> captures)
    {
        var text = new StringBuilder();
        var linked = captures.Where(capture => capture.Linked).ToList();
        var lines = new List<string>();
        var kept = 0;
        foreach (var capture in linked)
        {
            var confirmedFaces = capture.FacePerformerIds.ToHashSet();
            var local = new MatchLocalVideo
            {
                VideoId = capture.VideoId,
                Files = capture.Files,
                Urls = capture.Urls,
                LinkedKeys = capture.Truth.ToHashSet(StringComparer.OrdinalIgnoreCase),
                RejectedKeys = capture.RejectedKeys.ToHashSet(),
                AssignedPerformerIds = capture.AssignedPerformerIds.ToHashSet(),
                FacePerformerIds = confirmedFaces,
                SuggestedFacePerformerIds = capture.SuggestedFaces
                    .Where(face => face.Confidence >= FaceMinimum && !confirmedFaces.Contains(face.PerformerId))
                    .Select(face => face.PerformerId).ToHashSet(),
                PerformerNames = capture.PerformerNames.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value),
                LinkedSiblingCount = capture.LinkedSiblingCount,
                SiblingStudioCounts = capture.SiblingStudioCounts,
            };
            var scored = MatchScorer.Score(local, capture.Candidates);
            var questioned = scored.FirstOrDefault(candidate => candidate.LinkQuestioned);
            if (questioned == null)
            {
                if (scored.Any(candidate => local.LinkedKeys.Contains(MatchScorer.CandidateKey(candidate.Match.Endpoint, candidate.Match.Id))))
                    kept++;
                continue;
            }

            var top = scored[0];
            var sameFootage = Hashes(top.Match).Any(Hashes(questioned.Match).ToHashSet(StringComparer.OrdinalIgnoreCase).Contains);
            lines.Add($"- video {capture.VideoId} \"{capture.Title}\" ({string.Join(", ", capture.Files.Select(file => $"{Path.GetFileName(file.Path)} {file.DurationSeconds:0}s"))}): linked {questioned.Match.MetadataServerName} \"{questioned.Match.Title}\" [{questioned.Match.StudioName}, {questioned.Match.Date}, {questioned.Match.Duration}s] {questioned.Confidence:P1} -> {top.Match.MetadataServerName} \"{top.Match.Title}\" [{top.Match.StudioName}, {top.Match.Date}, {top.Match.Duration}s] {top.Confidence:P1}{(sameFootage ? " (shares a fingerprint with the linked record)" : string.Empty)}. {string.Join(", ", top.Signals.Select(signal => $"{signal.Key} {signal.Weight:+0.##;-0.##;0}"))}");
        }

        text.AppendLine($"# Links a run would question ({lines.Count} of {linked.Count} linked videos; {kept} links found and kept)");
        text.AppendLine();
        foreach (var line in lines)
            text.AppendLine(line);
        return text.ToString();
    }

    private static async Task CaptureAsync(string home, string connection, string captureFolder, CancellationToken ct)
    {
        var linkedCount = int.TryParse(Environment.GetEnvironmentVariable("COVE_MATCH_EVAL_LINKED"), out var linked) ? linked : 300;
        var unlinkedCount = int.TryParse(Environment.GetEnvironmentVariable("COVE_MATCH_EVAL_UNLINKED"), out var unlinked) ? unlinked : 150;

        using var configJson = JsonDocument.Parse(await File.ReadAllTextAsync(Path.Combine(home, "cove-config.json"), ct));
        var scraping = configJson.RootElement.GetProperty("scraping").Deserialize<ScrapingConfig>(Json)!;
        var config = new CoveConfiguration { Scraping = scraping };
        var endpoints = scraping.MetadataServers.Select(server => server.Endpoint).ToList();

        // A write in a read-only session is an error, so nothing here can change the library.
        var options = new DbContextOptionsBuilder<CoveContext>()
            .UseNpgsql(connection + ";Options=-c default_transaction_read_only=on", npgsql => npgsql.UseVector())
            .UseQueryTrackingBehavior(QueryTrackingBehavior.NoTracking)
            .Options;

        List<int> linkedIds;
        List<int> unlinkedIds;
        await using (var db = new CoveContext(options))
        {
            linkedIds = Sample(await db.Videos.Where(video => video.RemoteIds.Any() && video.Files.Any()).OrderBy(video => video.Id).Select(video => video.Id).ToListAsync(ct), linkedCount);
            unlinkedIds = Sample(await db.Videos.Where(video => !video.RemoteIds.Any() && video.Files.Any()).OrderBy(video => video.Id).Select(video => video.Id).ToListAsync(ct), unlinkedCount);

            // COVE_MATCH_EVAL_VIDEOS: capture these videos instead of a sample, to look at named cases.
            var named = (Environment.GetEnvironmentVariable("COVE_MATCH_EVAL_VIDEOS") ?? string.Empty)
                .Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
                .Select(int.Parse)
                .ToList();
            if (named.Count > 0)
            {
                linkedIds = await db.Videos.Where(video => named.Contains(video.Id) && video.RemoteIds.Any() && video.Files.Any()).Select(video => video.Id).ToListAsync(ct);
                unlinkedIds = await db.Videos.Where(video => named.Contains(video.Id) && !video.RemoteIds.Any() && video.Files.Any()).Select(video => video.Id).ToListAsync(ct);
            }
        }

        var searchAgain = Environment.GetEnvironmentVariable("COVE_MATCH_EVAL_SEARCH_AGAIN") == "1";
        using var http = new HttpClient();
        foreach (var (videoId, isLinked) in linkedIds.Select(id => (id, true)).Concat(unlinkedIds.Select(id => (id, false))))
        {
            var path = Path.Combine(captureFolder, $"{videoId:D8}.json");
            Capture? earlier = File.Exists(path) ? JsonSerializer.Deserialize<Capture>(await File.ReadAllTextAsync(path, ct), Json) : null;
            if (earlier?.TextCandidates != null && !searchAgain)
                continue;

            await using var db = new CoveContext(options);
            // Searching reads no blobs and sets no covers, so those services are not needed.
            var service = new MetadataServerService(http, config, db, null!, null!,
                new TagProvenanceService(db), NullLogger<MetadataServerService>.Instance);
            var video = await db.Videos
                .Include(entity => entity.Files).ThenInclude(file => file.Fingerprints)
                .Include(entity => entity.RemoteIds)
                .Include(entity => entity.Urls)
                .AsSplitQuery()
                .SingleAsync(entity => entity.Id == videoId, ct);

            var capture = earlier ?? new Capture
            {
                VideoId = videoId,
                Linked = isLinked,
                Title = video.Title,
                Endpoints = endpoints,
                Truth = video.RemoteIds.Select(remote => MatchScorer.CandidateKey(remote.Endpoint, remote.RemoteId)).ToList(),
                TruthEndpoints = video.RemoteIds.Select(remote => remote.Endpoint.TrimEnd('/')).ToList(),
            };

            // Researched as a video nothing is known about: its links are the answer key, not evidence.
            video.RemoteIds.Clear();
            if (isLinked)
            {
                // What the earlier import wrote would give the answer away: the scene's own URLs, and a
                // title that is the scene's title. A newly scanned file has neither.
                video.Urls.Clear();
                video.Title = null;
            }

            if (earlier?.TextCandidates != null)
            {
                // Searched before: search again only when today's cleaning gives different words.
                var term = ResearchPlanner.BuildSearchTerms(video).FirstOrDefault();
                if (term != null && term != earlier.TextTerm && term != earlier.TextTermAgain)
                {
                    earlier.TextTermAgain = term;
                    earlier.TextCandidatesAgain = (await service.GatherResearchCandidatesAsync(video, endpoints, term, ct)).Candidates.ToList();
                    await File.WriteAllTextAsync(path, JsonSerializer.Serialize(earlier), ct);
                }

                continue;
            }

            // What a text search alone finds, for measuring a video no fingerprint finds: the words a
            // run would search for (the file name, for a linked video whose title is hidden).
            capture.TextTerm = ResearchPlanner.BuildSearchTerms(video).FirstOrDefault();
            capture.TextCandidates = capture.TextTerm == null
                ? []
                : (await service.GatherResearchCandidatesAsync(video, endpoints, capture.TextTerm, ct)).Candidates.ToList();
            if (earlier != null)
            {
                await File.WriteAllTextAsync(path, JsonSerializer.Serialize(capture), ct);
                continue;
            }

            var gathered = await service.GatherResearchCandidatesAsync(video, endpoints, null, ct);
            capture.SourceErrors = gathered.SourceErrors.Select(error => $"{error.Source}: {error.Message}").ToList();
            capture.Candidates = gathered.Candidates.ToList();
            var local = await new MatchEvidenceService(db).BuildAsync(video, ct);
            capture.Files = local.Files.ToList();
            capture.Urls = local.Urls.ToList();
            capture.RejectedKeys = local.RejectedKeys.ToList();
            capture.FacePerformerIds = local.FacePerformerIds.ToList();
            capture.AssignedPerformerIds = local.AssignedPerformerIds.ToList();
            capture.SuggestedFaces = await SuggestedFacesAsync(db, videoId, ct);
            capture.PerformerNames = local.PerformerNames.ToDictionary(pair => pair.Key, pair => pair.Value.ToList());
            capture.LinkedSiblingCount = local.LinkedSiblingCount;
            capture.SiblingStudioCounts = local.SiblingStudioCounts.ToDictionary(pair => pair.Key, pair => pair.Value);

            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(capture), ct);
        }
    }

    // Every unconfirmed face's suggestion with its confidence, so the cut-off can be varied afterwards.
    private static async Task<List<SuggestedFace>> SuggestedFacesAsync(CoveContext db, int videoId, CancellationToken ct)
        => await db.FaceAppearances
            .Where(appearance => appearance.HostType == FaceAppearanceHostType.Video && appearance.HostId == videoId)
            .Where(appearance => appearance.Face != null && !appearance.Face.Ignored && appearance.Face.PerformerId == null
                && appearance.Face.TopSuggestionLocalPerformerId != null
                && !db.FaceSuggestionDecisions.Any(decision => decision.FaceId == appearance.FaceId
                    && decision.PerformerId == appearance.Face.TopSuggestionLocalPerformerId
                    && decision.Decision == FaceSuggestionDecisionValues.Reject))
            .Select(appearance => new SuggestedFace
            {
                PerformerId = appearance.Face!.TopSuggestionLocalPerformerId!.Value,
                Confidence = appearance.Face.TopSuggestionConfidence ?? 0,
            })
            .ToListAsync(ct);

    // COVE_MATCH_EVAL_CAST: "off" scores as a library with no performers on its videos and no face
    // recognition, "faces" with face recognition only, "performers" with assigned performers only.
    // COVE_MATCH_EVAL_FACE_MIN: the suggestion confidence that counts, default the shipped one.
    private static readonly string CastMode = Environment.GetEnvironmentVariable("COVE_MATCH_EVAL_CAST") ?? "all";
    private static readonly float FaceMinimum = float.TryParse(Environment.GetEnvironmentVariable("COVE_MATCH_EVAL_FACE_MIN"), out var minimum)
        ? minimum
        : MatchEvidenceService.FaceSuggestionMinimumConfidence;

    private static Row Score(Capture capture, bool textOnly)
    {
        var candidates = textOnly ? capture.TextCandidatesAgain ?? capture.TextCandidates! : capture.Candidates;
        var useFaces = CastMode is "all" or "faces";
        // A linked video's performers were written by the link, so they would agree with the linked
        // scene by construction: they are part of the answer, not evidence. Faces come from the footage.
        var usePerformers = CastMode is "all" or "performers" && !capture.Linked;
        var confirmedFaces = useFaces ? capture.FacePerformerIds.ToHashSet() : [];
        var local = new MatchLocalVideo
        {
            VideoId = capture.VideoId,
            Files = textOnly ? capture.Files.Select(file => file with { Fingerprints = [] }).ToList() : capture.Files,
            Urls = capture.Urls,
            RejectedKeys = capture.RejectedKeys.ToHashSet(),
            AssignedPerformerIds = usePerformers ? capture.AssignedPerformerIds.ToHashSet() : new HashSet<int>(),
            FacePerformerIds = confirmedFaces,
            SuggestedFacePerformerIds = useFaces
                ? capture.SuggestedFaces.Where(face => face.Confidence >= FaceMinimum && !confirmedFaces.Contains(face.PerformerId)).Select(face => face.PerformerId).ToHashSet()
                : new HashSet<int>(),
            PerformerNames = capture.PerformerNames.ToDictionary(pair => pair.Key, pair => (IReadOnlyList<string>)pair.Value),
            LinkedSiblingCount = capture.LinkedSiblingCount,
            SiblingStudioCounts = capture.SiblingStudioCounts,
        };
        var truth = capture.Truth.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var truthEndpoints = capture.TruthEndpoints.ToHashSet(StringComparer.OrdinalIgnoreCase);
        bool IsTruth(MetadataServerVideoMatchDto match) => truth.Contains(MatchScorer.CandidateKey(match.Endpoint, match.Id));

        var row = new Row { VideoId = capture.VideoId, Linked = capture.Linked, Title = capture.Title, SourceErrors = capture.SourceErrors };
        var scored = MatchScorer.Score(local, candidates);
        row.Candidates = scored.Count;
        // Whether the linked scene was found at all, and how sure Research was of it.
        row.TruthConfidence = scored.FirstOrDefault(candidate => IsTruth(candidate.Match))?.Confidence;

        // Every candidate with its evidence and whether it is the linked record, so each piece of
        // evidence can be checked against the answer. Only a record on a server the video is linked to
        // is labelled: it is the linked record or it is not. A record judged to be the linked scene
        // held elsewhere is left unlabelled, because that judgement is itself part of what is measured.
        foreach (var candidate in scored)
        {
            var isTruth = IsTruth(candidate.Match);
            var decidable = isTruth
                || (truthEndpoints.Contains(candidate.Match.Endpoint.TrimEnd('/')) && !candidate.SameSceneElsewhere.Any(IsTruth));
            row.Scored.Add(new ScoredRow
            {
                Server = candidate.Match.MetadataServerName,
                Id = candidate.Match.Id,
                Title = candidate.Match.Title,
                Confidence = candidate.Confidence,
                HasFingerprint = candidate.HasFingerprintEvidence,
                IsLinkedScene = capture.Linked && decidable ? isTruth : null,
                Signals = candidate.Signals.Select(signal => new SignalRow { Key = signal.Key, Weight = signal.Weight, Detail = signal.Detail }).ToList(),
            });
        }

        var top = ResearchPlanner.Group(scored, match => capture.Endpoints.FindIndex(endpoint => string.Equals(endpoint, match.Endpoint, StringComparison.OrdinalIgnoreCase)), 0.95)
            .FirstOrDefault(group => !group.Primary.Rejected);
        if (top != null)
        {
            var members = top.Others.Prepend(top.Primary).ToList();
            row.TopConfidence = members.Max(member => member.Confidence);
            row.TopTitle = top.Primary.Match.Title;
            row.TopServer = top.Primary.Match.MetadataServerName;
            row.TopId = top.Primary.Match.Id;
            row.TopHasFingerprint = top.Primary.HasFingerprintEvidence;
            row.TopSignals = string.Join(", ", top.Primary.Signals.Select(signal => $"{signal.Key} {signal.Weight:+0.##;-0.##;0}"));
            row.TopIsTruth = members.Any(member => IsTruth(member.Match));
            // A different scene on a server the video is linked to contradicts the link. A scene on a
            // server the video has no link to can be neither confirmed nor contradicted.
            row.TopContradictsTruth = !row.TopIsTruth
                && members.Any(member => truthEndpoints.Contains(member.Match.Endpoint.TrimEnd('/')));
            // A server can hold the same footage twice (a re-release, a second studio's release). Picking
            // the other record of the footage the video is linked to is not picking a wrong scene.
            if (row.TopContradictsTruth)
            {
                var linkedHashes = capture.Candidates.Concat(capture.TextCandidates ?? [])
                    .Where(IsTruth)
                    .SelectMany(Hashes)
                    .ToHashSet(StringComparer.OrdinalIgnoreCase);
                row.TopIsSameFootage = members.Any(member => Hashes(member.Match).Any(linkedHashes.Contains));
            }
        }

        return row;
    }

    private static Capture WithoutLinkedScene(Capture capture)
    {
        var copy = JsonSerializer.Deserialize<Capture>(JsonSerializer.Serialize(capture), Json)!;
        var truth = capture.Truth.ToHashSet(StringComparer.OrdinalIgnoreCase);
        var linkedRecords = capture.Candidates.Concat(capture.TextCandidates ?? []).Concat(capture.TextCandidatesAgain ?? [])
            .Where(match => truth.Contains(MatchScorer.CandidateKey(match.Endpoint, match.Id)))
            .ToList();
        var linkedHashes = linkedRecords.SelectMany(Hashes).ToHashSet(StringComparer.OrdinalIgnoreCase);
        // Out go the linked record, any record sharing a fingerprint with it, and any record the scorer
        // itself would call the same scene on another server.
        bool IsLinkedScene(MetadataServerVideoMatchDto match)
            => truth.Contains(MatchScorer.CandidateKey(match.Endpoint, match.Id))
                || Hashes(match).Any(linkedHashes.Contains)
                || linkedRecords.Any(linked => MatchScorer.SameScene(linked, match));
        copy.TextCandidates = copy.TextCandidates?.Where(match => !IsLinkedScene(match)).ToList();
        copy.TextCandidatesAgain = copy.TextCandidatesAgain?.Where(match => !IsLinkedScene(match)).ToList();
        copy.Linked = false;
        copy.Truth = [];
        copy.TruthEndpoints = [];
        return copy;
    }

    private static IEnumerable<string> Hashes(MetadataServerVideoMatchDto match)
        => match.Fingerprints
            .Where(fingerprint => !string.IsNullOrWhiteSpace(fingerprint.Hash))
            .Select(fingerprint => $"{fingerprint.Algorithm}:{fingerprint.Hash.TrimStart('0')}");

    // Evenly spread over the library rather than its newest or oldest corner.
    private static List<int> Sample(List<int> ids, int count)
    {
        if (count <= 0 || ids.Count <= count)
            return count <= 0 ? [] : ids;
        var step = (double)ids.Count / count;
        return Enumerable.Range(0, count).Select(index => ids[(int)(index * step)]).ToList();
    }

    private static string Summarize(List<Row> rows)
    {
        var text = new StringBuilder();
        var linked = rows.Where(row => row.Linked).ToList();
        var unlinked = rows.Where(row => !row.Linked).ToList();
        text.AppendLine($"# Research accuracy on linked videos ({linked.Count} videos, links hidden)");
        text.AppendLine();
        text.AppendLine($"Linked scene found among the candidates: {linked.Count(row => row.TruthConfidence != null)} of {linked.Count}.");
        text.AppendLine($"Videos with a failed source: {rows.Count(row => row.SourceErrors.Count > 0)}.");
        text.AppendLine();
        text.AppendLine("| Threshold | Would apply | Agrees with link | Other record of the same footage | Different scene | Other server only | Agreement of the decidable |");
        text.AppendLine("|---|---|---|---|---|---|---|");
        foreach (var threshold in Thresholds)
        {
            var applied = linked.Where(row => row.TopConfidence >= threshold).ToList();
            var agrees = applied.Count(row => row.TopIsTruth);
            var sameFootage = applied.Count(row => row.TopContradictsTruth && row.TopIsSameFootage);
            var contradicts = applied.Count(row => row.TopContradictsTruth && !row.TopIsSameFootage);
            var undecidable = applied.Count - agrees - contradicts - sameFootage;
            var decidable = agrees + contradicts;
            text.AppendLine($"| {threshold:P0} | {applied.Count} ({Share(applied.Count, linked.Count)}) | {agrees} | {sameFootage} | {contradicts} | {undecidable} | {(decidable == 0 ? "n/a" : Share(agrees, decidable))} |");
        }

        text.AppendLine();
        text.AppendLine("## Would be applied at 95% as a different scene from the linked one");
        foreach (var row in linked.Where(row => row.TopConfidence >= 0.95 && row.TopContradictsTruth && !row.TopIsSameFootage))
            text.AppendLine($"- video {row.VideoId} \"{row.Title}\" -> {row.TopServer} \"{row.TopTitle}\" ({row.TopId}) at {row.TopConfidence:P1}; linked scene scored {(row.TruthConfidence == null ? "not found" : row.TruthConfidence.Value.ToString("P1"))}. {row.TopSignals}");

        text.AppendLine();
        text.AppendLine("## Would be applied at 95% as another record of the same footage as the linked one");
        foreach (var row in linked.Where(row => row.TopConfidence >= 0.95 && row.TopContradictsTruth && row.TopIsSameFootage))
            text.AppendLine($"- video {row.VideoId} \"{row.Title}\" -> {row.TopServer} \"{row.TopTitle}\" ({row.TopId}) at {row.TopConfidence:P1}; linked scene scored {(row.TruthConfidence == null ? "not found" : row.TruthConfidence.Value.ToString("P1"))}.");

        text.AppendLine();
        text.AppendLine("## Linked scene found but below 95%");
        foreach (var row in linked.Where(row => row.TruthConfidence != null && !(row.TopConfidence >= 0.95)).OrderByDescending(row => row.TruthConfidence))
            text.AppendLine($"- video {row.VideoId} \"{row.Title}\": linked scene {row.TruthConfidence:P1}, best {row.TopConfidence:P1} \"{row.TopTitle}\". {row.TopSignals}");

        text.AppendLine();
        text.AppendLine($"# Unlinked videos ({unlinked.Count})");
        text.AppendLine();
        text.AppendLine($"With any candidate: {unlinked.Count(row => row.Candidates > 0)}.");
        foreach (var threshold in Thresholds)
            text.AppendLine($"- at {threshold:P0}: {unlinked.Count(row => row.TopConfidence >= threshold)} would be applied");
        text.AppendLine();
        text.AppendLine("## Unlinked videos that would be applied at 95% (to check by eye)");
        foreach (var row in unlinked.Where(row => row.TopConfidence >= 0.95))
            text.AppendLine($"- video {row.VideoId} \"{row.Title}\" -> {row.TopServer} \"{row.TopTitle}\" at {row.TopConfidence:P1}. {row.TopSignals}");
        text.AppendLine();
        text.AppendLine("## Unlinked videos with a candidate between 50% and 95%");
        foreach (var row in unlinked.Where(row => row.TopConfidence is >= 0.5 and < 0.95).OrderByDescending(row => row.TopConfidence))
            text.AppendLine($"- video {row.VideoId} \"{row.Title}\" -> {row.TopServer} \"{row.TopTitle}\" at {row.TopConfidence:P1}. {row.TopSignals}");
        return text.ToString();
    }

    private static string Share(int part, int whole) => whole == 0 ? "n/a" : $"{100d * part / whole:0.#}%";

    // What was gathered for one video: enough to score it again with no database and no network.
    private sealed class Capture
    {
        public int VideoId { get; set; }
        public bool Linked { get; set; }
        public string? Title { get; set; }
        public List<string> Endpoints { get; set; } = [];
        public List<string> Truth { get; set; } = [];
        public List<string> TruthEndpoints { get; set; } = [];
        public List<string> SourceErrors { get; set; } = [];
        public List<MetadataServerVideoMatchDto> Candidates { get; set; } = [];
        public string? TextTerm { get; set; }
        public List<MetadataServerVideoMatchDto>? TextCandidates { get; set; }
        // A second search, made when the words searched for have changed since the first.
        public string? TextTermAgain { get; set; }
        public List<MetadataServerVideoMatchDto>? TextCandidatesAgain { get; set; }
        public List<MatchLocalFile> Files { get; set; } = [];
        public List<string> Urls { get; set; } = [];
        public List<string> RejectedKeys { get; set; } = [];
        public List<int> FacePerformerIds { get; set; } = [];
        public List<int> AssignedPerformerIds { get; set; } = [];
        public List<SuggestedFace> SuggestedFaces { get; set; } = [];
        public Dictionary<int, List<string>> PerformerNames { get; set; } = [];
        public int LinkedSiblingCount { get; set; }
        public Dictionary<int, int> SiblingStudioCounts { get; set; } = [];
    }

    private sealed class SuggestedFace
    {
        public int PerformerId { get; set; }
        public float Confidence { get; set; }
    }

    private sealed class Row
    {
        public int VideoId { get; set; }
        public bool Linked { get; set; }
        public string? Title { get; set; }
        public int Candidates { get; set; }
        public double? TruthConfidence { get; set; }
        public double? TopConfidence { get; set; }
        public string? TopTitle { get; set; }
        public string? TopServer { get; set; }
        public string? TopId { get; set; }
        public bool TopHasFingerprint { get; set; }
        public bool TopIsTruth { get; set; }
        public bool TopContradictsTruth { get; set; }
        public bool TopIsSameFootage { get; set; }
        public string? TopSignals { get; set; }
        public List<string> SourceErrors { get; set; } = [];
        public List<ScoredRow> Scored { get; set; } = [];
    }

    private sealed class ScoredRow
    {
        public string? Server { get; set; }
        public string? Id { get; set; }
        public string? Title { get; set; }
        public double Confidence { get; set; }
        public bool HasFingerprint { get; set; }
        public bool? IsLinkedScene { get; set; }
        public List<SignalRow> Signals { get; set; } = [];
    }

    private sealed class SignalRow
    {
        public string Key { get; set; } = string.Empty;
        public double Weight { get; set; }
        public string? Detail { get; set; }
    }
}
