using System.Text.Json;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services.Matching;

/// <summary>
/// Gathers what the library knows about a video that the scorer can weigh against a candidate, and
/// keeps the stored outcome of research runs. Reads and writes through the context it is given, so it
/// lives as long as that context does.
/// </summary>
public sealed class MatchEvidenceService(CoveContext db)
{
    /// <summary>How many candidates a stored result keeps.</summary>
    public const int StoredCandidateLimit = 5;

    /// <summary>
    /// How sure face recognition has to be, 0 to 100, before its suggestion for an unconfirmed face
    /// counts as knowing who is in the video.
    /// </summary>
    public const float FaceSuggestionMinimumConfidence = 60;

    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    /// <summary>
    /// The video must have its files (with fingerprints), URLs and remote ids loaded.
    /// </summary>
    public async Task<MatchLocalVideo> BuildAsync(Video video, CancellationToken ct)
    {
        var rejected = await db.VideoMatchRejections.AsNoTracking()
            .Where(rejection => rejection.VideoId == video.Id)
            .Select(rejection => new { rejection.Endpoint, rejection.RemoteId })
            .ToListAsync(ct);

        // A face is either confirmed as a performer or carries what recognition suggests for it. A
        // suggestion a person refused for that face is not one.
        var faces = await db.FaceAppearances.AsNoTracking()
            .Where(appearance => appearance.HostType == FaceAppearanceHostType.Video && appearance.HostId == video.Id)
            .Where(appearance => appearance.Face != null && !appearance.Face.Ignored)
            .Where(appearance => appearance.Face!.PerformerId != null
                || (appearance.Face.TopSuggestionLocalPerformerId != null
                    && appearance.Face.TopSuggestionConfidence >= FaceSuggestionMinimumConfidence
                    && !db.FaceSuggestionDecisions.Any(decision => decision.FaceId == appearance.FaceId
                        && decision.PerformerId == appearance.Face.TopSuggestionLocalPerformerId
                        && decision.Decision == FaceSuggestionDecisionValues.Reject)))
            .Select(appearance => new { appearance.Face!.PerformerId, Suggested = appearance.Face.TopSuggestionLocalPerformerId })
            .Distinct()
            .ToListAsync(ct);
        var facePerformerIds = faces.Where(face => face.PerformerId != null).Select(face => face.PerformerId!.Value).ToHashSet();
        var suggestedPerformerIds = faces
            .Where(face => face.PerformerId == null && face.Suggested != null)
            .Select(face => face.Suggested!.Value)
            .Where(id => !facePerformerIds.Contains(id))
            .ToHashSet();

        // Only a video that has performers or recognised faces pays for this.
        var knownPerformerIds = video.PerformerIds.Concat(facePerformerIds).Concat(suggestedPerformerIds).Distinct().ToList();
        var performerNames = knownPerformerIds.Count == 0
            ? []
            : await db.Performers.AsNoTracking()
                .Where(performer => knownPerformerIds.Contains(performer.Id))
                .Select(performer => new { performer.Id, performer.Name, Aliases = performer.Aliases.Select(alias => alias.Alias).ToList() })
                .ToListAsync(ct);

        // The studio most of the folder's already-linked videos share is evidence for a candidate from
        // that studio. It reflects how the library is organised, so it only ever counts in favour.
        var folderIds = video.Files.Select(file => file.ParentFolderId).Distinct().ToList();
        var siblingStudios = folderIds.Count == 0
            ? []
            : await db.Videos.AsNoTracking()
                .Where(sibling => sibling.Id != video.Id
                    && sibling.RemoteIds.Any()
                    && sibling.Files.Any(file => folderIds.Contains(file.ParentFolderId)))
                .GroupBy(sibling => sibling.StudioId)
                .Select(group => new { StudioId = group.Key, Count = group.Count() })
                .ToListAsync(ct);

        return new MatchLocalVideo
        {
            VideoId = video.Id,
            Files = video.Files
                .Select(file => new MatchLocalFile(
                    file.Duration,
                    string.IsNullOrWhiteSpace(file.Path) ? file.Basename : file.Path,
                    file.Fingerprints.Select(fingerprint => new MatchLocalFingerprint(fingerprint.Type, fingerprint.Value)).ToList()))
                .ToList(),
            Urls = video.Urls.Select(url => url.Url).Where(url => !string.IsNullOrWhiteSpace(url)).ToList(),
            LinkedKeys = video.RemoteIds.Select(remote => MatchScorer.CandidateKey(remote.Endpoint, remote.RemoteId)).ToHashSet(),
            RejectedKeys = rejected.Select(rejection => MatchScorer.CandidateKey(rejection.Endpoint, rejection.RemoteId)).ToHashSet(),
            AssignedPerformerIds = video.PerformerIds.ToHashSet(),
            FacePerformerIds = facePerformerIds,
            SuggestedFacePerformerIds = suggestedPerformerIds,
            PerformerNames = performerNames.ToDictionary(
                performer => performer.Id,
                performer => (IReadOnlyList<string>)performer.Aliases.Prepend(performer.Name).ToList()),
            LinkedSiblingCount = siblingStudios.Sum(group => group.Count),
            SiblingStudioCounts = siblingStudios
                .Where(group => group.StudioId != null)
                .ToDictionary(group => group.StudioId!.Value, group => group.Count),
        };
    }

    /// <summary>Scores the candidates against the video, best first.</summary>
    public async Task<IReadOnlyList<ScoredMatch>> ScoreAsync(Video video, IReadOnlyList<MetadataServerVideoMatchDto> candidates, CancellationToken ct)
    {
        if (candidates.Count == 0)
            return [];

        var local = await BuildAsync(video, ct);
        return MatchScorer.Score(local, candidates);
    }

    /// <summary>Replaces the video's stored result with this run's. Saves on its own.</summary>
    public async Task SaveResultAsync(
        int videoId,
        string runId,
        string outcome,
        double threshold,
        IReadOnlyList<ScoredMatch> scored,
        IReadOnlyList<MatchServerRecordDto>? records,
        string? appliedSource,
        string? appliedRemoteId,
        string? error,
        CancellationToken ct)
    {
        var result = await db.VideoMatchResults.FirstOrDefaultAsync(existing => existing.VideoId == videoId, ct);
        if (result == null)
        {
            result = new VideoMatchResult { VideoId = videoId };
            db.VideoMatchResults.Add(result);
        }

        var kept = scored.Where(candidate => !candidate.Rejected).ToList();
        var best = kept.FirstOrDefault();
        // The best match's own records come first in line for the places, so each can be shown with its
        // evidence when it is the one applied.
        var recordKeys = (records ?? []).Select(record => MatchScorer.CandidateKey(record.Endpoint, record.RemoteId)).ToHashSet();
        var stored = kept
            .OrderBy(candidate => recordKeys.Contains(MatchScorer.CandidateKey(candidate.Match.Endpoint, candidate.Match.Id)) ? 0 : 1)
            .ThenByDescending(candidate => candidate.Confidence)
            .Take(StoredCandidateLimit)
            .OrderByDescending(candidate => candidate.Confidence);
        result.RunId = runId;
        result.EvaluatedAt = DateTime.UtcNow;
        result.Outcome = outcome;
        result.Threshold = threshold;
        result.BestConfidence = best?.Confidence;
        result.CandidatesJson = JsonSerializer.Serialize(stored.Select(ToStoredCandidate).ToList(), JsonOptions);
        result.RecordsJson = records is { Count: > 0 } ? JsonSerializer.Serialize(records, JsonOptions) : null;
        result.RunOutcome = null;
        result.AppliedSource = appliedSource;
        result.AppliedRemoteId = appliedRemoteId;
        result.Error = error;
        await db.SaveChangesAsync(ct);
    }

    public async Task<VideoMatchResultDto?> GetResultAsync(int videoId, CancellationToken ct)
        => (await GetResultsAsync([videoId], ct)).FirstOrDefault();

    /// <summary>
    /// The stored results of the videos that have one, each candidate marked with what has become of it since:
    /// whether a person ruled it out and whether the video is linked to it.
    /// </summary>
    public async Task<IReadOnlyList<VideoMatchResultDto>> GetResultsAsync(IReadOnlyCollection<int> videoIds, CancellationToken ct)
    {
        var results = await db.VideoMatchResults.AsNoTracking().Where(result => videoIds.Contains(result.VideoId)).ToListAsync(ct);
        if (results.Count == 0)
            return [];

        var rejected = (await db.VideoMatchRejections.AsNoTracking()
                .Where(rejection => videoIds.Contains(rejection.VideoId))
                .Select(rejection => new { rejection.VideoId, rejection.Endpoint, rejection.RemoteId })
                .ToListAsync(ct))
            .Select(rejection => (rejection.VideoId, MatchScorer.CandidateKey(rejection.Endpoint, rejection.RemoteId)))
            .ToHashSet();
        var linked = (await db.Set<VideoRemoteId>().AsNoTracking()
                .Where(link => videoIds.Contains(link.VideoId))
                .Select(link => new { link.VideoId, link.Endpoint, link.RemoteId })
                .ToListAsync(ct))
            .Select(link => (link.VideoId, MatchScorer.CandidateKey(link.Endpoint, link.RemoteId)))
            .ToHashSet();

        return results
            .Select(ToDto)
            .Select(result => result with
            {
                Candidates = result.Candidates
                    .Select(candidate => candidate with
                    {
                        Rejected = rejected.Contains((result.VideoId, KeyOf(candidate))),
                        Linked = linked.Contains((result.VideoId, KeyOf(candidate))),
                    })
                    .ToList(),
            })
            .ToList();
    }

    /// <summary>
    /// Moves the video's stored result to where it belongs once a person has marked a candidate as not a
    /// match, or taken that back: a match a run would have applied waits for a person when one of its records
    /// is ruled out, and a result with no candidate left has none to offer. An applied or failed result says
    /// what happened and stays. Saves on its own.
    /// </summary>
    public async Task UpdateForRejectionsAsync(int videoId, CancellationToken ct)
    {
        var stored = await db.VideoMatchResults.FirstOrDefaultAsync(result => result.VideoId == videoId, ct);
        if (stored == null || stored.Outcome is VideoMatchOutcomes.Applied or VideoMatchOutcomes.Failed)
            return;

        var result = (await GetResultsAsync([videoId], ct)).Single();
        if (result.Candidates.Count == 0)
            return;
        var left = result.Candidates.Where(candidate => !candidate.Rejected).ToList();
        var rejected = result.Candidates.Where(candidate => candidate.Rejected).Select(KeyOf).ToHashSet();
        var decided = stored.RunOutcome ?? stored.Outcome;
        var chosenRejected = result.Records?.Any(record => rejected.Contains(MatchScorer.CandidateKey(record.Endpoint, record.RemoteId)))
            ?? (result.AppliedSource != null && result.AppliedRemoteId != null
                && rejected.Contains(MatchScorer.CandidateKey(result.AppliedSource, result.AppliedRemoteId)));
        stored.Outcome = decided switch
        {
            _ when left.Count == 0 => VideoMatchOutcomes.NoCandidates,
            VideoMatchOutcomes.WouldApply when chosenRejected => VideoMatchOutcomes.BelowThreshold,
            // The rival of the linked scene is ruled out, so nothing questions the link any more.
            VideoMatchOutcomes.LinkQuestioned when left.All(candidate => candidate.Linked) => VideoMatchOutcomes.BelowThreshold,
            _ => decided,
        };
        stored.RunOutcome = stored.Outcome == decided ? null : decided;
        stored.BestConfidence = left.Count == 0 ? null : left.Max(candidate => candidate.Confidence);
        await db.SaveChangesAsync(ct);
    }

    /// <summary>
    /// Why the stored result a person reviewed can no longer be applied as they saw it; null when it can.
    /// </summary>
    public async Task<string?> FindReviewProblemAsync(int videoId, ReviewedResearchDto reviewed, CancellationToken ct)
    {
        var result = await GetResultAsync(videoId, ct);
        if (result == null || !string.Equals(result.RunId, reviewed.RunId, StringComparison.Ordinal))
            return "A newer Research run has replaced this result. Review the new one before applying it.";
        if (result.Outcome == VideoMatchOutcomes.Applied)
            return "A match has already been applied to this video. Reload the list to see it.";

        var rejections = (await db.VideoMatchRejections.AsNoTracking()
                .Where(rejection => rejection.VideoId == videoId)
                .Select(rejection => new { rejection.Endpoint, rejection.RemoteId })
                .ToListAsync(ct))
            .Select(rejection => MatchScorer.CandidateKey(rejection.Endpoint, rejection.RemoteId))
            .ToHashSet();
        return reviewed.Records.Any(record => rejections.Contains(MatchScorer.CandidateKey(record.Endpoint, record.RemoteId)))
            ? "This match has been marked as not a match."
            : null;
    }

    private static string KeyOf(VideoMatchResultCandidateDto candidate) => MatchScorer.CandidateKey(candidate.Endpoint, candidate.Id);

    public static VideoMatchResultDto ToDto(VideoMatchResult result) => new()
    {
        VideoId = result.VideoId,
        RunId = result.RunId,
        EvaluatedAt = result.EvaluatedAt,
        Outcome = result.Outcome,
        BestConfidence = result.BestConfidence,
        Threshold = result.Threshold,
        Candidates = JsonSerializer.Deserialize<List<VideoMatchResultCandidateDto>>(result.CandidatesJson, JsonOptions) ?? [],
        AppliedSource = result.AppliedSource,
        AppliedRemoteId = result.AppliedRemoteId,
        Error = result.Error,
        Records = result.RecordsJson == null ? null : JsonSerializer.Deserialize<List<MatchServerRecordDto>>(result.RecordsJson, JsonOptions),
    };

    private static VideoMatchResultCandidateDto ToStoredCandidate(ScoredMatch scored) => new()
    {
        Endpoint = scored.Match.Endpoint,
        SourceName = scored.Match.MetadataServerName,
        Id = scored.Match.Id,
        Title = scored.Match.Title,
        StudioName = scored.Match.StudioName,
        Date = scored.Match.Date,
        Confidence = scored.Confidence,
        Signals = scored.Signals.ToList(),
    };
}
