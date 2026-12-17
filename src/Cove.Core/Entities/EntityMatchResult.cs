namespace Cove.Core.Entities;

/// <summary>
/// What the latest research run found for one performer, studio or tag: the outcome and the best
/// candidates with their confidence and the evidence behind it. One row per entity; a later run
/// replaces it. Exactly one of the three ids is set, and the row goes when its entity does. Videos
/// keep their own table, <see cref="VideoMatchResult"/>; the outcomes are the same
/// (<see cref="VideoMatchOutcomes"/>).
/// </summary>
public class EntityMatchResult
{
    public int Id { get; set; }
    public int? PerformerId { get; set; }
    public int? StudioId { get; set; }
    public int? TagId { get; set; }
    /// <summary>Shared by every entity of one run, so a run can be listed as a whole.</summary>
    public string RunId { get; set; } = string.Empty;
    public DateTime EvaluatedAt { get; set; } = DateTime.UtcNow;
    public string Outcome { get; set; } = VideoMatchOutcomes.NoCandidates;
    /// <summary>0 to 1; null when there were no candidates.</summary>
    public double? BestConfidence { get; set; }
    /// <summary>The confidence a candidate had to reach in this run, 0 to 1.</summary>
    public double Threshold { get; set; }
    /// <summary>The top candidates, as a JSON array of EntityMatchResultCandidateDto.</summary>
    public string CandidatesJson { get; set; } = "[]";
    /// <summary>The metadata server endpoint whose record was applied.</summary>
    public string? AppliedSource { get; set; }
    public string? AppliedRemoteId { get; set; }
    public string? Error { get; set; }

    public Performer? Performer { get; set; }
    public Studio? Studio { get; set; }
    public Tag? Tag { get; set; }
}

/// <summary>
/// A candidate a person marked "not a match" for a performer, studio or tag. Later runs and searches
/// honour it. Exactly one of the three ids is set.
/// </summary>
public class EntityMatchRejection
{
    public int Id { get; set; }
    public int? PerformerId { get; set; }
    public int? StudioId { get; set; }
    public int? TagId { get; set; }
    public string Endpoint { get; set; } = string.Empty;
    public string RemoteId { get; set; } = string.Empty;
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    public Performer? Performer { get; set; }
    public Studio? Studio { get; set; }
    public Tag? Tag { get; set; }
}
