namespace Cove.Core.Entities;

/// <summary>Well-known values for <see cref="VideoMatchResult.Outcome"/>.</summary>
public static class VideoMatchOutcomes
{
    /// <summary>The best candidate cleared the threshold and was applied.</summary>
    public const string Applied = "Applied";
    /// <summary>A dry run: the best candidate cleared the threshold and would have been applied.</summary>
    public const string WouldApply = "WouldApply";
    /// <summary>Candidates were found, none sure enough to apply without a person looking.</summary>
    public const string BelowThreshold = "BelowThreshold";
    public const string NoCandidates = "NoCandidates";
    /// <summary>
    /// The video is linked to a scene, and on the evidence alone it is another one. Nothing was
    /// applied: the stored candidates are scored without the link, for a person to decide.
    /// </summary>
    public const string LinkQuestioned = "LinkQuestioned";
    /// <summary>A source could not be queried, so the video was neither matched nor ruled out.</summary>
    public const string Failed = "Failed";
    /// <summary>
    /// Not an outcome a run stores: the filter value for an item no run has stored a result for. It may still
    /// have been researched, because a run stores nothing for one it skipped.
    /// </summary>
    public const string NoStoredResult = "NoStoredResult";
}

/// <summary>
/// What research has found for one video so far: the outcome and the best candidates with their confidence
/// and the evidence behind it. One row per video. A later run replaces what it checked again; candidates
/// from servers it did not ask, or that did not answer, stay.
/// </summary>
public class VideoMatchResult
{
    public int Id { get; set; }
    public int VideoId { get; set; }
    /// <summary>Shared by every video of one run, so a run can be listed as a whole.</summary>
    public string RunId { get; set; } = string.Empty;
    public DateTime EvaluatedAt { get; set; } = DateTime.UtcNow;
    public string Outcome { get; set; } = VideoMatchOutcomes.NoCandidates;
    /// <summary>0 to 1; null when there were no candidates.</summary>
    public double? BestConfidence { get; set; }
    /// <summary>The confidence a candidate had to reach in this run, 0 to 1.</summary>
    public double Threshold { get; set; }
    /// <summary>The top candidates, as a JSON array of VideoMatchResultCandidateDto.</summary>
    public string CandidatesJson { get; set; } = "[]";
    /// <summary>The metadata server endpoint or "scraper:&lt;id&gt;" whose record was applied.</summary>
    public string? AppliedSource { get; set; }
    public string? AppliedRemoteId { get; set; }
    /// <summary>What went wrong in the latest run, also when an earlier outcome stands because of it.</summary>
    public string? Error { get; set; }
    /// <summary>
    /// The best match's records, one per server that holds the scene, in the run's order of preference, as a
    /// JSON array of MatchServerRecordDto. The first that reaches a threshold is the one a run at that
    /// threshold takes the fields from. Null when the run left no such choice: nothing was found, the link is
    /// in question, or the result is older than this column. Empty when matches of several runs, or what is on
    /// the video, point at different scenes, so a person has to choose.
    /// </summary>
    public string? RecordsJson { get; set; }
    /// <summary>
    /// What the run itself decided, kept while "not a match" has moved <see cref="Outcome"/> away from it, so
    /// that taking the rejection back restores it. Null while the two are the same.
    /// </summary>
    public string? RunOutcome { get; set; }

    public Video? Video { get; set; }
}

/// <summary>A candidate a person marked "not a match" for a video. Later runs and searches honour it.</summary>
public class VideoMatchRejection
{
    public int Id { get; set; }
    public int VideoId { get; set; }
    public string Endpoint { get; set; } = string.Empty;
    public string RemoteId { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Video? Video { get; set; }
}
