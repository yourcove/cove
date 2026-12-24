using Cove.Core.DTOs;
using Cove.Core.Entities;

namespace Cove.Api.Services.Matching;

/// <summary>
/// Combines what a run found for a video with the result that is stored for it. Finding a match can take many
/// runs, so a run only replaces what it checked again: a match from a server that failed or was not asked
/// stays, and a match that was checked has its new confidence, higher, lower or gone.
/// </summary>
internal static class StoredResultMerge
{
    /// <summary>A match below this is not a rival to anything; the interface folds it away.</summary>
    private const double PlausibleConfidence = 0.01;

    /// <param name="earlier">The stored result, its candidates marked as rejected and linked as of now.</param>
    /// <param name="found">This run's own result.</param>
    /// <param name="checkedKeys">Every record the run scored, the ruled out ones included.</param>
    /// <param name="keeps">Whether earlier matches of a server stay: it can still be asked, and did not answer this run.</param>
    /// <param name="linkedKeys">The records the video is linked to now.</param>
    /// <returns>The result to store; null when the stored one stays as it is.</returns>
    public static VideoMatchResultDto? Merge(
        VideoMatchResultDto? earlier,
        VideoMatchResultDto found,
        IReadOnlySet<string> checkedKeys,
        Func<string, bool> keeps,
        IReadOnlySet<string> linkedKeys)
    {
        if (earlier == null)
            return found;

        var kept = earlier.Candidates.Where(candidate => keeps(candidate.Endpoint) && !checkedKeys.Contains(KeyOf(candidate))).ToList();
        var live = kept
            .Where(candidate => !candidate.Rejected)
            .Select(candidate => candidate with { FoundAt = candidate.FoundAt ?? earlier.EvaluatedAt })
            .ToList();
        var questioned = earlier.Outcome == VideoMatchOutcomes.LinkQuestioned
            && live.Any(candidate => candidate.Linked)
            && live.Any(candidate => !candidate.Linked && IsPlausible(candidate));

        return found.Candidates.Count == 0
            ? KeepEarlier(earlier, found, kept, live, questioned, linkedKeys)
            : Combine(earlier, found, live, questioned, linkedKeys);
    }

    private static VideoMatchResultDto? KeepEarlier(
        VideoMatchResultDto earlier,
        VideoMatchResultDto found,
        List<VideoMatchResultCandidateDto> kept,
        List<VideoMatchResultCandidateDto> live,
        bool questioned,
        IReadOnlySet<string> linkedKeys)
    {
        // A scraper's record was applied, or a scraper found one just now.
        if (found.Outcome == VideoMatchOutcomes.Applied)
            return found;
        if (IsStillApplied(earlier, linkedKeys))
            return null;
        // Nothing of it was checked again. An applied match that is off the video again is the exception.
        if (kept.Count > 0 && kept.Count == earlier.Candidates.Count && earlier.Outcome != VideoMatchOutcomes.Applied)
            return null;
        if (live.Count == 0)
            return found;

        var liveKeys = live.Select(KeyOf).ToHashSet();
        var choiceStands = earlier.Outcome != VideoMatchOutcomes.Applied
            && earlier.Records is { Count: > 0 } records
            && records.All(record => liveKeys.Contains(MatchScorer.CandidateKey(record.Endpoint, record.RemoteId)));
        var wouldApply = choiceStands && earlier.Outcome == VideoMatchOutcomes.WouldApply;
        return earlier with
        {
            RunId = found.RunId,
            EvaluatedAt = found.EvaluatedAt,
            Outcome = questioned ? VideoMatchOutcomes.LinkQuestioned
                : wouldApply ? VideoMatchOutcomes.WouldApply
                : VideoMatchOutcomes.BelowThreshold,
            Candidates = live,
            Records = choiceStands ? earlier.Records : null,
            AppliedSource = wouldApply ? earlier.AppliedSource : null,
            AppliedRemoteId = wouldApply ? earlier.AppliedRemoteId : null,
            Error = found.Error,
        };
    }

    private static VideoMatchResultDto Combine(
        VideoMatchResultDto earlier,
        VideoMatchResultDto found,
        List<VideoMatchResultCandidateDto> live,
        bool questioned,
        IReadOnlySet<string> linkedKeys)
    {
        var merged = found with { Candidates = [.. found.Candidates, .. live] };
        if (found.Outcome is VideoMatchOutcomes.Applied or VideoMatchOutcomes.LinkQuestioned)
            return merged;

        // The match is on the video already, and what the run found is that match or less sure than the run's
        // threshold. A scraper's record leaves no link to compare with, so a new match is worth a look.
        var foundApplied = found.Outcome != VideoMatchOutcomes.WouldApply
            || (found.Records ?? []).Any(record => linkedKeys.Contains(MatchScorer.CandidateKey(record.Endpoint, record.RemoteId)));
        if (foundApplied && !IsFromScraper(earlier) && IsStillApplied(earlier, linkedKeys))
            return merged with { Outcome = VideoMatchOutcomes.Applied, AppliedSource = earlier.AppliedSource, AppliedRemoteId = earlier.AppliedRemoteId };
        if (questioned)
            return merged with { Outcome = VideoMatchOutcomes.LinkQuestioned, Records = null, AppliedSource = null, AppliedRemoteId = null };

        // The record was found but could not be applied. That is no reason to hide what waits for review.
        if (found.Outcome == VideoMatchOutcomes.Failed && earlier.Candidates.Any(candidate => !candidate.Rejected))
            merged = merged with { Outcome = VideoMatchOutcomes.BelowThreshold, AppliedSource = null, AppliedRemoteId = null };

        var rivals = live.Where(IsPlausible).ToList();
        if (rivals.Count == 0)
            return merged;
        var best = found.Candidates.MaxBy(candidate => candidate.Confidence)!;
        if (merged.Records != null && rivals.All(rival => IsSameScene(best, rival)))
        {
            return merged with
            {
                Records = [.. merged.Records, .. rivals.Select(rival => new MatchServerRecordDto
                {
                    Endpoint = rival.Endpoint,
                    ServerName = rival.SourceName,
                    RemoteId = rival.Id,
                    Confidence = rival.Confidence,
                })],
            };
        }

        // The two were never scored against each other, so a person chooses.
        return merged with
        {
            Outcome = merged.Outcome == VideoMatchOutcomes.WouldApply ? VideoMatchOutcomes.BelowThreshold : merged.Outcome,
            Records = null,
            AppliedSource = null,
            AppliedRemoteId = null,
        };
    }

    private static bool IsStillApplied(VideoMatchResultDto result, IReadOnlySet<string> linkedKeys)
        => result.Outcome == VideoMatchOutcomes.Applied
            && (IsFromScraper(result)
                || (result.AppliedSource != null && result.AppliedRemoteId != null
                    ? linkedKeys.Contains(MatchScorer.CandidateKey(result.AppliedSource, result.AppliedRemoteId))
                    : linkedKeys.Count > 0));

    private static bool IsFromScraper(VideoMatchResultDto result)
        => result.AppliedSource?.StartsWith("scraper:", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsPlausible(VideoMatchResultCandidateDto candidate) => candidate.Confidence >= PlausibleConfidence;

    // Only what a result keeps is known here, so without a date or a studio to confirm it, a shared title is
    // not enough.
    private static bool IsSameScene(VideoMatchResultCandidateDto first, VideoMatchResultCandidateDto second)
    {
        if (!Same(first.Title, second.Title))
            return false;
        return string.IsNullOrWhiteSpace(first.Date) || string.IsNullOrWhiteSpace(second.Date)
            ? Same(first.StudioName, second.StudioName)
            : first.Date == second.Date;
    }

    private static bool Same(string? first, string? second)
    {
        var name = Letters(first);
        return name.Length > 0 && name == Letters(second);
    }

    private static string Letters(string? text)
        => new((text ?? string.Empty).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static string KeyOf(VideoMatchResultCandidateDto candidate) => MatchScorer.CandidateKey(candidate.Endpoint, candidate.Id);
}
