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
    /// <summary>
    /// A match below this does not stand in the way of one from another run. Scored together it would have
    /// taken about this much from the other's confidence at most.
    /// </summary>
    internal const double RivalConfidence = 0.1;

    /// <summary>A match below this is folded away in the list, so nobody is asked to decide on it.</summary>
    private const double PlausibleConfidence = 0.01;

    /// <summary>Whether the matches that are left are what is on the video, and at most some unlikely ones.</summary>
    internal static bool IsSettled(IReadOnlyCollection<VideoMatchResultCandidateDto> left, Func<VideoMatchResultCandidateDto, bool> isLinked)
        => left.Any(isLinked) && left.All(candidate => isLinked(candidate) || candidate.Confidence < PlausibleConfidence);

    /// <param name="earlier">The stored result, its candidates marked as rejected as of now.</param>
    /// <param name="found">This run's own result.</param>
    /// <param name="checkedKeys">Every record the run scored, the ruled out ones included.</param>
    /// <param name="keeps">
    /// Whether an earlier match stays, by its server and whether the video is linked to it: the server did not
    /// answer this run, and can still be asked or holds a link.
    /// </param>
    /// <param name="linkedKeys">The records the video is linked to now.</param>
    /// <returns>The result to store; null when the stored one stays as it is.</returns>
    public static VideoMatchResultDto? Merge(
        VideoMatchResultDto? earlier,
        VideoMatchResultDto found,
        IReadOnlySet<string> checkedKeys,
        Func<string, bool, bool> keeps,
        IReadOnlySet<string> linkedKeys)
    {
        if (earlier == null)
            return found;

        var kept = Kept(earlier, checkedKeys, keeps, linkedKeys);
        // The ones that were ruled out count too: a run that failed must not lose them, or they cannot be taken back.
        var nothingChecked = earlier.Candidates.Count > 0 && earlier.Candidates.All(candidate =>
            !checkedKeys.Contains(KeyOf(candidate)) && keeps(candidate.Endpoint, linkedKeys.Contains(KeyOf(candidate))));
        var merged = found.Candidates.Count == 0
            ? KeepEarlier(earlier, found, kept, nothingChecked, checkedKeys, linkedKeys)
            : Combine(earlier, found, kept, checkedKeys, linkedKeys);
        // What is on the video is remembered through every result that waits, or a later run would not know it.
        return merged is { AppliedSource: null } && IsChoiceOnVideo(earlier, linkedKeys)
            ? merged with { AppliedSource = earlier.AppliedSource, AppliedRemoteId = earlier.AppliedRemoteId }
            : merged;
    }

    /// <summary>
    /// The earlier matches this run did not check. One that was ruled out goes, unless the video is still
    /// linked to it: a later run has to know what the link is.
    /// </summary>
    private static List<VideoMatchResultCandidateDto> Kept(
        VideoMatchResultDto earlier, IReadOnlySet<string> checkedKeys, Func<string, bool, bool> keeps, IReadOnlySet<string> linkedKeys)
        => earlier.Candidates
            .Where(candidate =>
            {
                var linked = linkedKeys.Contains(KeyOf(candidate));
                return !checkedKeys.Contains(KeyOf(candidate)) && keeps(candidate.Endpoint, linked) && (linked || !candidate.Rejected);
            })
            .Select(candidate => candidate with { FoundAt = candidate.FoundAt ?? earlier.EvaluatedAt })
            .ToList();

    /// <summary>
    /// Whether a link the stored result questions is still in question: the linked record and the match that
    /// spoke against it are both left, and this run did not check both of them. Ruling out the linked record
    /// does not settle it, because the link is still on the video.
    /// </summary>
    public static bool LinkStaysQuestioned(
        VideoMatchResultDto? earlier,
        IReadOnlyCollection<VideoMatchResultCandidateDto> found,
        IReadOnlySet<string> checkedKeys,
        Func<string, bool, bool> keeps,
        IReadOnlySet<string> linkedKeys)
        => earlier != null
            && LinkStaysQuestioned(earlier, found, Kept(earlier, checkedKeys, keeps, linkedKeys), checkedKeys, linkedKeys);

    private static bool LinkStaysQuestioned(
        VideoMatchResultDto earlier,
        IReadOnlyCollection<VideoMatchResultCandidateDto> found,
        IReadOnlyCollection<VideoMatchResultCandidateDto> kept,
        IReadOnlySet<string> checkedKeys,
        IReadOnlySet<string> linkedKeys)
    {
        if (earlier.Outcome != VideoMatchOutcomes.LinkQuestioned)
            return false;
        var earlierKeys = earlier.Candidates.Select(KeyOf).ToHashSet();
        bool IsLinked(VideoMatchResultCandidateDto candidate) => linkedKeys.Contains(KeyOf(candidate));
        bool Questions(VideoMatchResultCandidateDto candidate)
            => !IsLinked(candidate) && !candidate.Rejected && IsRival(candidate) && earlierKeys.Contains(KeyOf(candidate));
        return (kept.Any(IsLinked) || (kept.Any(Questions) && checkedKeys.Overlaps(linkedKeys)))
            && kept.Concat(found).Any(Questions);
    }

    private static VideoMatchResultDto? KeepEarlier(
        VideoMatchResultDto earlier,
        VideoMatchResultDto found,
        List<VideoMatchResultCandidateDto> kept,
        bool nothingChecked,
        IReadOnlySet<string> checkedKeys,
        IReadOnlySet<string> linkedKeys)
    {
        // A scraper found a record just now.
        if (found.Outcome == VideoMatchOutcomes.Applied)
            return found with { Candidates = kept };
        if (IsStillApplied(earlier, linkedKeys))
            return null;
        // Nothing of it was checked again. An applied match that is off the video again is the exception.
        if (nothingChecked && earlier.Outcome != VideoMatchOutcomes.Applied)
            return null;
        var live = kept.Where(candidate => !candidate.Rejected).ToList();
        if (live.Count == 0)
            return kept.Count == 0 ? found : found with { Candidates = kept };

        var choiceStands = ChoiceStands(earlier, live);
        var questioned = LinkStaysQuestioned(earlier, [], kept, checkedKeys, linkedKeys);
        var wouldApply = choiceStands && !questioned && earlier.Outcome == VideoMatchOutcomes.WouldApply;
        return earlier with
        {
            RunId = found.RunId,
            EvaluatedAt = found.EvaluatedAt,
            Outcome = questioned ? VideoMatchOutcomes.LinkQuestioned
                : wouldApply ? VideoMatchOutcomes.WouldApply
                : !IsSettled(live, candidate => linkedKeys.Contains(KeyOf(candidate))) ? VideoMatchOutcomes.BelowThreshold
                : IsChoiceOnVideo(earlier, linkedKeys) ? VideoMatchOutcomes.Applied
                : VideoMatchOutcomes.NoCandidates,
            Candidates = kept,
            Records = choiceStands && !questioned ? earlier.Records : [],
            AppliedSource = wouldApply ? earlier.AppliedSource : null,
            AppliedRemoteId = wouldApply ? earlier.AppliedRemoteId : null,
            Error = found.Error,
        };
    }

    private static VideoMatchResultDto Combine(
        VideoMatchResultDto earlier,
        VideoMatchResultDto found,
        List<VideoMatchResultCandidateDto> kept,
        IReadOnlySet<string> checkedKeys,
        IReadOnlySet<string> linkedKeys)
    {
        var live = kept.Where(candidate => !candidate.Rejected).ToList();
        var merged = found with { Candidates = [.. found.Candidates, .. kept] };
        if (found.Outcome is VideoMatchOutcomes.Applied or VideoMatchOutcomes.LinkQuestioned)
            return merged;
        if (LinkStaysQuestioned(earlier, found.Candidates, kept, checkedKeys, linkedKeys))
            return Undecided(merged) with { Outcome = VideoMatchOutcomes.LinkQuestioned };

        var best = found.Candidates.MaxBy(candidate => candidate.Confidence)!;
        if (IsStillApplied(earlier, linkedKeys))
        {
            // A scraper's record leaves nothing to compare a match with, so a match worth a look gets one.
            var stays = IsFromScraper(earlier) ? !IsRival(best) : found.Outcome != VideoMatchOutcomes.WouldApply || !IsAnotherScene(earlier, found, best, linkedKeys);
            if (stays)
                return merged with { Outcome = VideoMatchOutcomes.Applied, AppliedSource = earlier.AppliedSource, AppliedRemoteId = earlier.AppliedRemoteId };
            // Never offered in bulk over what is on the video, however sure that was when it was applied.
            if (!IsFromScraper(earlier))
                return Undecided(merged) with { Outcome = VideoMatchOutcomes.BelowThreshold };
        }
        // The same goes for a link that this run did not check, whatever became of the result since.
        if (IsRival(best)
            && (IsChoiceOnVideo(earlier, linkedKeys) || kept.Any(candidate => linkedKeys.Contains(KeyOf(candidate))))
            && IsAnotherScene(earlier, found, best, linkedKeys))
        {
            return Undecided(merged) with { Outcome = VideoMatchOutcomes.BelowThreshold };
        }

        // The record was found but could not be applied. That is no reason to hide what was there before.
        if (found.Outcome == VideoMatchOutcomes.Failed
            && (earlier.Outcome == VideoMatchOutcomes.Applied || earlier.Candidates.Any(candidate => !candidate.Rejected)))
            merged = merged with { Outcome = VideoMatchOutcomes.BelowThreshold, AppliedSource = null, AppliedRemoteId = null };

        // Nothing was left to decide on this video, and an unlikely match does not change that.
        if (earlier.Outcome == VideoMatchOutcomes.NoCandidates
            && IsSettled([.. found.Candidates, .. live], candidate => linkedKeys.Contains(KeyOf(candidate))))
            return Undecided(merged) with { Outcome = VideoMatchOutcomes.NoCandidates };

        var rivals = live.Where(IsRival).ToList();
        if (rivals.Count == 0)
            return merged;
        // What is new is too weak to question the match an earlier run chose.
        if (best.Confidence < RivalConfidence && ChoiceStands(earlier, live)
            && earlier.Outcome is VideoMatchOutcomes.WouldApply or VideoMatchOutcomes.BelowThreshold)
            return merged with { Outcome = earlier.Outcome, Threshold = earlier.Threshold, Records = earlier.Records, AppliedSource = earlier.AppliedSource, AppliedRemoteId = earlier.AppliedRemoteId };

        if (merged.Records != null && rivals.All(rival => IsSameScene(best, rival)))
        {
            // The kept record is as sure as it was without the other new matches. When one of those speaks
            // against it, it is no reason to take the scene in bulk. The run's own match stays as sure as it is.
            var contested = found.Candidates.Any(candidate => IsRival(candidate) && candidate != best && !IsSameScene(best, candidate));
            if (contested && rivals.Any(rival => rival.Confidence > best.Confidence))
                return merged with { Records = [] };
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
        return Undecided(merged) with
        {
            Outcome = merged.Outcome == VideoMatchOutcomes.WouldApply ? VideoMatchOutcomes.BelowThreshold : merged.Outcome,
        };
    }

    /// <summary>No records, rather than none recorded: the matches were compared and a person has to choose.</summary>
    private static VideoMatchResultDto Undecided(VideoMatchResultDto result)
        => result with { Records = [], AppliedSource = null, AppliedRemoteId = null };

    /// <summary>Every record the earlier run chose is among these, so its choice still holds.</summary>
    private static bool ChoiceStands(VideoMatchResultDto earlier, List<VideoMatchResultCandidateDto> live)
    {
        var liveKeys = live.Select(KeyOf).ToHashSet();
        return earlier.Outcome != VideoMatchOutcomes.Applied
            && earlier.Records is { Count: > 0 } records
            && records.All(record => liveKeys.Contains(MatchScorer.CandidateKey(record.Endpoint, record.RemoteId)));
    }

    /// <summary>Whether the run's best match is another scene than the one that is on the video.</summary>
    private static bool IsAnotherScene(
        VideoMatchResultDto earlier, VideoMatchResultDto found, VideoMatchResultCandidateDto best, IReadOnlySet<string> linkedKeys)
    {
        if (linkedKeys.Contains(KeyOf(best))
            || (found.Records ?? []).Any(record => linkedKeys.Contains(MatchScorer.CandidateKey(record.Endpoint, record.RemoteId))))
            return false;
        var applied = earlier.Candidates.Concat(found.Candidates).Where(candidate => linkedKeys.Contains(KeyOf(candidate)));
        return !applied.Any(candidate => IsSameScene(candidate, best));
    }

    private static bool IsStillApplied(VideoMatchResultDto result, IReadOnlySet<string> linkedKeys)
        => result.Outcome == VideoMatchOutcomes.Applied
            && (IsFromScraper(result)
                || (result.AppliedSource != null && result.AppliedRemoteId != null
                    ? IsChoiceOnVideo(result, linkedKeys)
                    : linkedKeys.Count > 0));

    /// <summary>Whether the video is linked to the record the result chose or applied.</summary>
    private static bool IsChoiceOnVideo(VideoMatchResultDto result, IReadOnlySet<string> linkedKeys)
        => result.AppliedSource != null && result.AppliedRemoteId != null
            && linkedKeys.Contains(MatchScorer.CandidateKey(result.AppliedSource, result.AppliedRemoteId));

    private static bool IsFromScraper(VideoMatchResultDto result)
        => result.AppliedSource?.StartsWith("scraper:", StringComparison.OrdinalIgnoreCase) == true;

    private static bool IsRival(VideoMatchResultCandidateDto candidate) => candidate.Confidence >= RivalConfidence;

    // Only what a result keeps is known here, so without a date or a studio to confirm it, a shared title is
    // not enough.
    private static bool IsSameScene(VideoMatchResultCandidateDto first, VideoMatchResultCandidateDto second)
    {
        // Two records on one server are two scenes, as they are to the scorer.
        if (MatchScorer.CandidateKey(first.Endpoint, "") == MatchScorer.CandidateKey(second.Endpoint, "") || !Same(first.Title, second.Title))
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
