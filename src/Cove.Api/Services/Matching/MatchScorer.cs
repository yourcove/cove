using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;
using Cove.Core.DTOs;

namespace Cove.Api.Services.Matching;

/// <summary>One local file of the video being researched, with what is needed to compare it to a candidate.</summary>
public sealed record MatchLocalFile(double DurationSeconds, string Path, IReadOnlyList<MatchLocalFingerprint> Fingerprints);

public sealed record MatchLocalFingerprint(string Type, string Value);

/// <summary>
/// Everything known locally about a video that can speak for or against a candidate. Gathered once
/// per video by <see cref="MatchEvidenceService"/>; the scorer itself reads nothing else.
/// </summary>
public sealed record MatchLocalVideo
{
    public int VideoId { get; init; }
    public IReadOnlyList<MatchLocalFile> Files { get; init; } = [];
    public IReadOnlyList<string> Urls { get; init; } = [];
    /// <summary>Remote ids the video is already linked to, as "endpoint::id" keys from <see cref="MatchScorer.CandidateKey"/>.</summary>
    public IReadOnlySet<string> LinkedKeys { get; init; } = new HashSet<string>();
    /// <summary>Candidates a person marked "not a match", as "endpoint::id" keys.</summary>
    public IReadOnlySet<string> RejectedKeys { get; init; } = new HashSet<string>();
    /// <summary>Performers a person, or an earlier import, put on the video.</summary>
    public IReadOnlySet<int> AssignedPerformerIds { get; init; } = new HashSet<int>();
    /// <summary>Library performers whose faces in the video a person confirmed.</summary>
    public IReadOnlySet<int> FacePerformerIds { get; init; } = new HashSet<int>();
    /// <summary>
    /// Library performers that face recognition suggests for a face in the video, where nobody has
    /// confirmed or refused the suggestion yet.
    /// </summary>
    public IReadOnlySet<int> SuggestedFacePerformerIds { get; init; } = new HashSet<int>();
    /// <summary>
    /// The names and aliases of every performer in the three sets above. A server's record of a
    /// performer is often not tied to the library's, so the cast is compared by name as well as by id.
    /// </summary>
    public IReadOnlyDictionary<int, IReadOnlyList<string>> PerformerNames { get; init; } = new Dictionary<int, IReadOnlyList<string>>();
    /// <summary>How many other videos in the same folder are linked to a metadata server.</summary>
    public int LinkedSiblingCount { get; init; }
    /// <summary>Of those, how many have each library studio.</summary>
    public IReadOnlyDictionary<int, int> SiblingStudioCounts { get; init; } = new Dictionary<int, int>();
}

public sealed record ScoredMatch(MetadataServerVideoMatchDto Match, double Confidence, IReadOnlyList<MatchSignalDto> Signals)
{
    /// <summary>Candidates on other servers judged to be this same scene; they are not rivals.</summary>
    public IReadOnlyList<MetadataServerVideoMatchDto> SameSceneElsewhere { get; init; } = [];
    public bool Rejected { get; init; }
    public bool HasFingerprintEvidence { get; init; }
    /// <summary>
    /// The video is linked to this record, and on the evidence alone another scene is the video. Every
    /// candidate of such a video is scored as if the video had no link.
    /// </summary>
    public bool LinkQuestioned { get; init; }
}

/// <summary>
/// Turns the evidence for each candidate into one confidence value, 0 to 1. Each piece of evidence adds
/// or subtracts a weight, the weights are summed, and a logistic function maps the sum to a
/// probability; every contribution is kept so the number can be explained next to the candidate.
///
/// The weights are hand-set from the measurements in docs/design/match-experiments (REPORT.md and
/// REPORT-2.md), not fitted: the labelled data there is one library and cannot support a fit. Two
/// rules hold whatever the weights are, because the measurements support them directly:
/// a candidate found by fingerprint needs a matched fingerprint whose own duration agrees with the
/// file before it can pass <see cref="GuardedCeiling"/>, and a candidate with no fingerprint evidence
/// never passes it.
/// </summary>
public static class MatchScorer
{
    /// <summary>
    /// The most a candidate can score on evidence that needs a person to confirm it. Just under 90%, so
    /// that a run set to apply at 90% leaves these for review.
    /// </summary>
    public const double GuardedCeiling = 0.89;

    // A scene this much longer or shorter than the file is not the same cut of it.
    private const double SceneLengthDiffersSeconds = 60;
    // A server can hold a file's fingerprint on the wrong scene, and once it does every library that
    // matches by fingerprint submits it again, so the count behind it grows without anyone having
    // checked. The length the record itself lists does not come from those submissions. Measured on
    // files held by two scenes of one server (2026-11-27): where one scene was listed at the file's
    // length and the other 10 to 60 s away, the file name carried only the first one's title 22 times
    // and only the second one's 3 times; over a minute away, 44 to 11.
    private const double SceneLengthQuestionedSeconds = 10;
    private const double SceneLengthRivalWeight = -2.0;
    // Fewer than this share of a scene's submissions being the file's length, on a scene of another
    // length, is a cut of it or a wrong submission: the cast was somebody else's in 9 of 23 such
    // candidates whose title was in the file name, against 0 of 27 where most submissions were the
    // file's length.
    private const double RareLengthShare = 0.2;
    private const int RareLengthMinimumSubmissions = 5;

    /// <summary>More fingerprint candidates than this from one server for one video is noise, not evidence.</summary>
    public const int MaxCredibleCandidatesPerServer = 5;

    private const double ManyCandidatesCeiling = 0.50;
    private const int PhashMatchThreshold = 8;
    // A candidate that keeps at least this share of the belief against the other scenes is not lowered.
    private const double RivalShownBelowShare = 0.98;
    private const double DurationAgreementSeconds = 2;

    private const double FingerprintBias = -2.7;
    // Fitted on 3,937 linked videos searched by text with their links hidden (2026-11-26). A search
    // returns about ten scenes and at most one is right, hence the low start.
    private const double TextBias = -5.5;

    public static string CandidateKey(string endpoint, string id)
        => $"{NormalizeEndpoint(endpoint)}::{id}".ToLowerInvariant();

    /// <summary>
    /// Scores the candidates, best first. A record the video is linked to is trusted, unless the
    /// evidence without the link says the video is another scene: then every candidate is scored as
    /// if there were no link and the linked record is marked <see cref="ScoredMatch.LinkQuestioned"/>.
    /// </summary>
    public static IReadOnlyList<ScoredMatch> Score(MatchLocalVideo local, IReadOnlyList<MetadataServerVideoMatchDto> candidates)
    {
        var scored = ScoreCandidates(local, candidates);
        bool IsLinked(MetadataServerVideoMatchDto match) => local.LinkedKeys.Contains(CandidateKey(match.Endpoint, match.Id));
        var linked = candidates.Where(IsLinked).ToList();
        if (linked.Count == 0)
            return scored;

        // What the link itself put on the video cannot speak for the link: its performers and its
        // URLs came from the linked record. Faces come from the footage and stay.
        var unlinked = ScoreCandidates(
            local with { LinkedKeys = new HashSet<string>(), AssignedPerformerIds = new HashSet<int>(), Urls = [] },
            candidates);
        var challenger = unlinked.FirstOrDefault(candidate => !candidate.Rejected);
        if (challenger == null
            || challenger.Confidence <= GuardedCeiling
            || IsLinked(challenger.Match)
            || challenger.SameSceneElsewhere.Any(IsLinked)
            // The same scene entered twice on one server: the other record being better kept does not
            // make the link a wrong one.
            || linked.Any(record => SameRelease(record, challenger.Match)))
        {
            return scored;
        }

        var replaced = linked
            .Select(record => new MatchServerRecordDto { Endpoint = record.Endpoint, ServerName = record.MetadataServerName, RemoteId = record.Id })
            .ToList();
        // The challenger's records on other servers are the same scene, and any of them may be the
        // one a person applies.
        bool IsChallenger(ScoredMatch candidate)
            => ReferenceEquals(candidate, challenger) || challenger.SameSceneElsewhere.Any(other => ReferenceEquals(other, candidate.Match) || (other.Endpoint == candidate.Match.Endpoint && other.Id == candidate.Match.Id));

        return unlinked
            .Select(candidate =>
            {
                MatchSignalDto? note = null;
                if (IsLinked(candidate.Match))
                {
                    note = Signal("link-questioned", "Link in question",
                        $"The video is linked to this scene, but the evidence fits \"{DisplayTitle(challenger.Match)}\" on {challenger.Match.MetadataServerName} better. So the link, and the performers and URLs it put on the video, are not counted for any candidate.",
                        0);
                }
                else if (IsChallenger(candidate))
                {
                    note = Signal("link-questioned", "Link in question",
                        $"The video is linked to \"{DisplayTitle(linked[0])}\" on {linked[0].MetadataServerName}. On the evidence alone this scene fits better. Applying it takes that link's place.",
                        0);
                }

                if (note == null)
                    return candidate;
                var signals = candidate.Signals.Append(note).ToList();
                var isLinked = IsLinked(candidate.Match);
                return candidate with
                {
                    Match = candidate.Match with { Signals = signals, ReplacesLinks = isLinked ? null : replaced },
                    Signals = signals,
                    LinkQuestioned = isLinked,
                };
            })
            .ToList();
    }

    // Two records of one release: the same title, and the same date or length where both give one.
    private static bool SameRelease(MetadataServerVideoMatchDto first, MetadataServerVideoMatchDto second)
    {
        var firstTitle = NormalizeTitle(first.Title);
        if (firstTitle.Length == 0 || firstTitle != NormalizeTitle(second.Title))
            return false;
        if (!string.IsNullOrWhiteSpace(first.Date) && !string.IsNullOrWhiteSpace(second.Date) && first.Date != second.Date)
            return false;
        return first.Duration is not int firstLength || second.Duration is not int secondLength
            || Math.Abs(firstLength - secondLength) <= SceneLengthQuestionedSeconds;
    }

    private static string NormalizeTitle(string? title)
        => new((title ?? string.Empty).Where(char.IsLetterOrDigit).Select(char.ToLowerInvariant).ToArray());

    private static IReadOnlyList<ScoredMatch> ScoreCandidates(MatchLocalVideo local, IReadOnlyList<MetadataServerVideoMatchDto> candidates)
    {
        if (candidates.Count == 0)
            return [];

        var names = FileNameEvidence.From(local.Files.Select(file => file.Path));
        var drafts = candidates.Select(candidate => ScoreAlone(local, names, candidate)).ToList();

        // The same scene held by two servers is one candidate with two records, never a rival to itself.
        var groups = GroupSameSceneAcrossServers(drafts);

        var fingerprintCandidatesPerEndpoint = drafts
            .Where(draft => draft.HasFingerprintEvidence && !draft.Linked)
            .GroupBy(draft => NormalizeEndpoint(draft.Match.Endpoint), StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.Count(), StringComparer.OrdinalIgnoreCase);

        // Scenes that each hold a fingerprint of this very file. Which of them is right cannot be read
        // from the fingerprints, and two things that look like evidence are not.
        var logits = drafts.Select(draft => draft.Logit).ToArray();
        var contested = new List<MatchSignalDto>?[drafts.Count];
        bool HoldsTheFile(Draft draft) => draft.HasFingerprintEvidence && draft.DurationAgrees && !draft.Rejected;
        for (var index = 0; index < drafts.Count; index++)
        {
            var draft = drafts[index];
            if (!HoldsTheFile(draft) || draft.Linked)
                continue;
            var others = Enumerable.Range(0, drafts.Count)
                .Where(other => other != index && groups[other] != groups[index] && HoldsTheFile(drafts[other]))
                .Select(other => drafts[other])
                .ToList();
            if (others.Count == 0)
                continue;

            var added = contested[index] = [];
            // The scene with more submissions is not the likelier one: of 53 such pairs where one had
            // three times the submissions and the file name carried one title, it was the less
            // submitted scene's 38 times. So a scene the file does not name gains nothing from its
            // submissions over one the file does name. Between two the file names equally (one scene
            // entered twice, usually) the submissions still pick the better-kept record.
            var named = others.Where(other => other.Named).ToList();
            if (!draft.Named && named.Count > 0)
            {
                var least = Math.Min(draft.SubmissionsWeight, named.Min(other => other.SubmissionsWeight));
                if (draft.SubmissionsWeight - least > 0.005)
                {
                    logits[index] += least - draft.SubmissionsWeight;
                    added.Add(Signal("submissions-shared", "Submissions not decisive",
                        $"\"{DisplayTitle(named[0].Match)}\" on {named[0].Match.MetadataServerName} holds a fingerprint of this same file and is the one the file name carries the title of. Wrong submissions are copied from library to library, so having more of them does not count for this scene against that one.",
                        least - draft.SubmissionsWeight));
                }
            }

            if (draft.SceneGap > SceneLengthQuestionedSeconds && others.Any(other => other.SceneGap <= DurationAgreementSeconds))
            {
                logits[index] += SceneLengthRivalWeight;
                var right = others.First(other => other.SceneGap <= DurationAgreementSeconds);
                added.Add(Signal("scene-length-rival", "Another scene is the file's length",
                    $"\"{DisplayTitle(right.Match)}\" on {right.Match.MetadataServerName} holds this file too and is listed at its length; this scene is listed {FormatSeconds(draft.SceneGap ?? 0)} away.",
                    SceneLengthRivalWeight));
            }
        }

        var scored = new List<ScoredMatch>(drafts.Count);
        for (var index = 0; index < drafts.Count; index++)
        {
            var draft = drafts[index];
            var signals = new List<MatchSignalDto>(draft.Signals);
            if (contested[index] is { } contestedSignals)
                signals.AddRange(contestedSignals);
            var logit = logits[index];

            if (draft.Rejected)
            {
                signals.Add(Signal("rejected", "Marked not a match", "A person rejected this candidate for this video.", 0));
                scored.Add(Finish(draft, 0, signals, groups, index, drafts));
                continue;
            }

            // A video is one scene, so different scenes compete for the same belief: a candidate keeps
            // the share of its own confidence that its evidence earns against the best record of every
            // other scene. A far weaker candidate takes next to nothing; an equal one takes half.
            Draft? rival = null;
            var rivalLogit = 0.0;
            var othersRelative = 0.0;
            var bestPerSceneCount = 0;
            if (!draft.Linked)
            {
                var bestPerScene = new Dictionary<int, int>();
                for (var other = 0; other < drafts.Count; other++)
                {
                    if (other == index || groups[other] == groups[index] || drafts[other].Rejected)
                        continue;
                    if (!bestPerScene.TryGetValue(groups[other], out var best) || logits[other] > logits[best])
                        bestPerScene[groups[other]] = other;
                }

                bestPerSceneCount = bestPerScene.Count;
                foreach (var other in bestPerScene.Values)
                {
                    othersRelative += Math.Exp(Math.Min(logits[other] - logit, 50));
                    if (rival == null || logits[other] > rivalLogit)
                    {
                        rival = drafts[other];
                        rivalLogit = logits[other];
                    }
                }
            }

            if (rival != null)
            {
                var share = 1 / (1 + othersRelative);
                if (share < RivalShownBelowShare)
                {
                    var shared = Math.Clamp(Sigmoid(logit) * share, 1e-9, 1 - 1e-9);
                    var lowered = Math.Log(shared / (1 - shared));
                    signals.Add(Signal(
                        "rival",
                        "Another candidate is also plausible",
                        $"The evidence also fits \"{DisplayTitle(rival.Match)}\" on {rival.Match.MetadataServerName}. Scored alone this candidate would be {Sigmoid(logit) * 100:0}% sure and that one {Sigmoid(rivalLogit) * 100:0}%. A video is one scene, so the percentage shown is this candidate's share against {(bestPerSceneCount == 1 ? "it" : $"it and {bestPerSceneCount - 1} other {(bestPerSceneCount == 2 ? "scene" : "scenes")}")}, by how strong each one's evidence is.",
                        lowered - logit));
                    logit = lowered;
                }
            }

            var confidence = Sigmoid(logit);
            if (!draft.Linked)
            {
                // Names alone are in many scenes' favour at once. A scene found by search may pass the
                // ceiling only when its duration is the file's: of 2,691 videos with exactly one such
                // result that also matched the name, 2,686 were the linked scene.
                if (!draft.HasFingerprintEvidence && !draft.DurationAgrees && confidence > GuardedCeiling)
                {
                    confidence = GuardedCeiling;
                    signals.Add(Signal("ceiling-text", "No fingerprint match", $"Without a fingerprint match, a candidate whose duration is not within {DurationAgreementSeconds:0} s of the file stops at {GuardedCeiling * 100:0}%.", 0));
                }
                else if (!draft.HasFingerprintEvidence && !draft.Corroborated && confidence > GuardedCeiling)
                {
                    // The search found this scene by the very words its title is made of, and among the
                    // scenes a search returns one is the file's length by chance often enough. Something
                    // the search did not select on has to agree too.
                    confidence = GuardedCeiling;
                    signals.Add(Signal("ceiling-text", "No fingerprint match", $"Without a fingerprint match, a matching title and duration are not enough: nothing in the file name or folder names this scene's studio, cast, date or code, so the candidate stops at {GuardedCeiling * 100:0}%.", 0));
                }
                else if (draft.HasFingerprintEvidence && !draft.DurationAgrees && confidence > GuardedCeiling)
                {
                    confidence = GuardedCeiling;
                    signals.Add(Signal("ceiling-duration", "Fingerprint duration not confirmed", $"The matched fingerprint's duration is not within {DurationAgreementSeconds:0} s of the file, so the candidate stops at {GuardedCeiling * 100:0}%.", 0));
                }
                else if (draft.HasFingerprintEvidence && draft.SceneGap > SceneLengthQuestionedSeconds && !draft.Named && confidence > GuardedCeiling)
                {
                    // The fingerprint shows that a file like this one was submitted to the record, not
                    // that it belongs there. When the record lists a scene of another length, the file
                    // has to name the scene itself: a wrong submission is most often to another scene
                    // of the same performer or studio, so those agreeing settles nothing.
                    confidence = GuardedCeiling;
                    signals.Add(Signal("ceiling-scene-length", "Scene length not confirmed", $"The scene is listed {FormatSeconds(draft.SceneGap ?? 0)} from the file's length and the file name does not carry its title or code, so the candidate stops at {GuardedCeiling * 100:0}%.", 0));
                }
                else if (draft.HasFingerprintEvidence && draft.SceneLengthDiffers && draft.RareLength && confidence > GuardedCeiling)
                {
                    confidence = GuardedCeiling;
                    signals.Add(Signal("ceiling-scene-length", "Scene length not confirmed", $"The scene is a different length from the file and few of its submissions are the file's length: a cut of it, or a file submitted to the wrong scene. The candidate stops at {GuardedCeiling * 100:0}%.", 0));
                }
                else if (draft.CastConflicts && confidence > GuardedCeiling)
                {
                    // Who is in a video is known independently of how the candidate was found. A cast
                    // list can be incomplete or use a name the library does not know, so this asks a
                    // person rather than ruling the scene out.
                    confidence = GuardedCeiling;
                    signals.Add(Signal("ceiling-cast", "Cast not confirmed", $"The scene lists a cast and none of them is a performer known to be in this video, so the candidate stops at {GuardedCeiling * 100:0}%.", 0));
                }

                if (draft.HasFingerprintEvidence
                    && fingerprintCandidatesPerEndpoint.TryGetValue(NormalizeEndpoint(draft.Match.Endpoint), out var count)
                    && count > MaxCredibleCandidatesPerServer
                    && confidence > ManyCandidatesCeiling)
                {
                    confidence = ManyCandidatesCeiling;
                    signals.Add(Signal("ceiling-many", "Too many fingerprint candidates", $"{draft.Match.MetadataServerName} returned {count} fingerprint candidates for this video, which usually means loose matches.", 0));
                }
            }

            scored.Add(Finish(draft, confidence, signals, groups, index, drafts));
        }

        return scored
            .Select((item, index) => (item, index))
            .OrderByDescending(pair => pair.item.Confidence)
            .ThenBy(pair => pair.index)
            .Select(pair => pair.item)
            .ToList();
    }

    private static ScoredMatch Finish(Draft draft, double confidence, List<MatchSignalDto> signals, int[] groups, int index, List<Draft> drafts)
    {
        confidence = Math.Round(Math.Clamp(confidence, 0, 1), 4);
        var elsewhere = new List<MetadataServerVideoMatchDto>();
        for (var other = 0; other < drafts.Count; other++)
        {
            if (other != index && groups[other] == groups[index])
                elsewhere.Add(drafts[other].Match);
        }

        var match = draft.Match with { Confidence = confidence, Signals = signals, Rejected = draft.Rejected };
        return new ScoredMatch(match, confidence, signals)
        {
            SameSceneElsewhere = elsewhere,
            Rejected = draft.Rejected,
            HasFingerprintEvidence = draft.HasFingerprintEvidence,
        };
    }

    private sealed record Draft(
        MetadataServerVideoMatchDto Match,
        double Logit,
        List<MatchSignalDto> Signals,
        bool HasFingerprintEvidence,
        bool DurationAgrees,
        bool Linked,
        bool Rejected,
        // Something other than what found the candidate says it is this scene.
        bool Corroborated,
        bool SceneLengthDiffers,
        // The video's known performers and the scene's cast have nobody in common.
        bool CastConflicts)
    {
        // Seconds between the length the record lists and the file, for a candidate found by a
        // fingerprint that is itself the file's length.
        public double? SceneGap { get; init; }
        // The file name carries the scene's own title or code, or the scene lists the video's URL.
        public bool Named { get; init; }
        // Few of the scene's submissions are the file's length.
        public bool RareLength { get; init; }
        public double SubmissionsWeight { get; init; }
    }

    private static Draft ScoreAlone(MatchLocalVideo local, FileNameEvidence names, MetadataServerVideoMatchDto candidate)
    {
        var key = CandidateKey(candidate.Endpoint, candidate.Id);
        var linked = local.LinkedKeys.Contains(key);
        var rejected = local.RejectedKeys.Contains(key);
        var signals = new List<MatchSignalDto>();
        double logit;
        var durationAgrees = false;
        var sceneLengthDiffers = false;
        double? sceneGap = null;
        var rareLength = false;
        var submissionsCounted = 0.0;

        var fingerprint = BestFileEvidence(local, candidate);
        if (fingerprint != null)
        {
            logit = FingerprintBias;
            if (fingerprint.Exact)
                logit += Add(signals, "exact-hash", "Exact file hash", "A file hash is identical to one submitted for this scene.", 0.3);

            if (fingerprint.PhashDistance is int distance)
            {
                // Distances up to 4 said nothing further once duration agreed; 5 to 8 is where loose
                // matches to other scenes live.
                var weight = distance <= 4 ? 0 : -0.5 * (distance - 4);
                Add(signals, "phash", "Perceptual hash", distance == 0 ? "Identical." : $"{distance} bits apart (0 is identical, 8 is the loosest a server returns).", weight);
                logit += weight;
            }

            var submissionsWeight = 0.7 * Math.Min(Math.Log(1 + fingerprint.Submissions), Math.Log(51));
            if (fingerprint.Submissions > 0)
            {
                submissionsCounted = submissionsWeight;
                logit += Add(signals, "submissions", "Submissions",
                    $"{fingerprint.Submissions} {(fingerprint.Submissions == 1 ? "submission" : "submissions")} behind the matched {(fingerprint.MatchedRows == 1 ? "fingerprint" : "fingerprints")}.",
                    submissionsWeight);
            }

            if (fingerprint.DurationDifference is double difference)
            {
                durationAgrees = difference <= DurationAgreementSeconds;
                logit += Add(signals, "fingerprint-duration", "Fingerprint duration",
                    difference < 1 ? "The file this fingerprint was submitted from is the same length as this one." : $"The file this fingerprint was submitted from is {FormatSeconds(difference)} longer or shorter than this one.",
                    DurationWeight(difference, 5.0, 10));
                if (durationAgrees)
                    sceneGap = SceneDurationDifference(local, candidate);
                if (SceneDurationDifference(local, candidate) is double largeGap && largeGap > SceneLengthDiffersSeconds)
                {
                    sceneLengthDiffers = true;
                    var (atFileLength, all) = SubmissionsAtFileLength(local, candidate);
                    rareLength = all >= RareLengthMinimumSubmissions && atFileLength < RareLengthShare * all;
                    Add(signals, "scene-length", "Scene length",
                        $"The scene itself is {FormatSeconds(candidate.Duration ?? 0)} long, {FormatSeconds(largeGap)} from this file: a cut or a part of it, or a file submitted to the wrong scene.{(rareLength ? $" {atFileLength} of its {all} submissions are the file's length." : string.Empty)}",
                        0);
                }
                else if (sceneGap > SceneLengthQuestionedSeconds)
                {
                    Add(signals, "scene-length", "Scene length",
                        $"The scene is listed as {FormatSeconds(candidate.Duration ?? 0)} long, {FormatSeconds(sceneGap ?? 0)} from this file, though the matched fingerprint is the file's own length. The file may have been submitted to the wrong scene.",
                        0);
                }
            }
            else if (SceneDurationDifference(local, candidate) is double sceneDifference)
            {
                // The server gave no duration for the matched fingerprint. The scene's own duration is a
                // weaker stand-in (one entry can hold several cuts) and does not lift the ceiling.
                logit += Add(signals, "scene-duration", "Scene duration",
                    sceneDifference < 1 ? "The scene's duration equals the file's; the matched fingerprint carries no duration of its own." : $"The scene's duration is {FormatSeconds(sceneDifference)} from the file's; the matched fingerprint carries no duration of its own.",
                    DurationWeight(sceneDifference, 3.5, 10));
            }
            else
            {
                Add(signals, "duration-unknown", "Duration", "No duration to compare.", 0);
            }
        }
        else
        {
            logit = TextBias;
            Add(signals, "no-fingerprint", "No fingerprint match", "Found by search or by its id, not by a fingerprint of this file.", 0);
            if (SceneDurationDifference(local, candidate) is double sceneDifference)
            {
                durationAgrees = sceneDifference <= DurationAgreementSeconds;
                logit += Add(signals, "scene-duration", "Scene duration",
                    sceneDifference < 1 ? "The scene's duration equals the file's." : $"The scene's duration is {FormatSeconds(sceneDifference)} from the file's.",
                    TextDurationWeight(sceneDifference));
            }
        }

        logit += ScoreFileName(names, candidate, signals, fingerprint == null);

        if (ListsVideoUrl(local, candidate, out var sharedUrl))
            logit += Add(signals, "url", "Source URL", $"The scene lists this video's own URL ({sharedUrl}).", 3.0);

        if (candidate.StudioCandidate?.LocalId is int studioId
            && local.LinkedSiblingCount >= 3
            && local.SiblingStudioCounts.TryGetValue(studioId, out var sameStudio))
        {
            var share = (double)sameStudio / local.LinkedSiblingCount;
            if (share >= 0.5)
            {
                logit += Add(signals, "folder", "Folder neighbours",
                    $"{sameStudio} of the {local.LinkedSiblingCount} linked videos in this folder are from {candidate.StudioName}.",
                    (fingerprint == null ? 0.8 : 1.5) * share);
            }
        }

        logit += ScoreCast(local, candidate, signals, fingerprint == null, out var castAgrees, out var castConflicts);

        if (linked)
            logit += Add(signals, "linked", "Already linked", "The video is already linked to this scene.", 6.0);

        bool Agrees(string key) => signals.Any(signal => signal.Key == key && signal.Weight > 0);
        // Who made the scene and when, which a search for the title's words did not select on. A scene
        // found by fingerprint was not selected on its title either, so there the title counts too.
        var corroborated = Agrees("name-studio") || Agrees("name-performers") || Agrees("name-date") || Agrees("name-code")
            || Agrees("url") || Agrees("folder") || castAgrees
            || (fingerprint != null && Agrees("name-title"));

        return new Draft(candidate, logit, signals, fingerprint != null, durationAgrees, linked, rejected, corroborated, sceneLengthDiffers, castConflicts)
        {
            SceneGap = sceneGap,
            Named = Agrees("name-title") || Agrees("name-code") || Agrees("url"),
            RareLength = rareLength,
            SubmissionsWeight = submissionsCounted,
        };
    }

    // Who is in the video, from the performers on it and the faces recognised in it, against the scene's
    // cast. Both are optional: a video with neither is scored exactly as if this did not exist.
    private static double ScoreCast(MatchLocalVideo local, MetadataServerVideoMatchDto candidate, List<MatchSignalDto> signals, bool textOnly, out bool agrees, out bool conflicts)
    {
        agrees = false;
        conflicts = false;
        // A performer on the video whose face is also recognised is one fact about the video, not two.
        var confirmedFaces = local.FacePerformerIds.Where(id => !local.AssignedPerformerIds.Contains(id)).ToHashSet();
        var recognised = confirmedFaces.Concat(local.SuggestedFacePerformerIds.Where(id => !local.AssignedPerformerIds.Contains(id))).ToHashSet();
        if (local.AssignedPerformerIds.Count == 0 && recognised.Count == 0)
            return 0;

        var castIds = candidate.PerformerCandidates
            .Select(performer => performer.LocalId)
            .OfType<int>()
            .ToHashSet();
        // Every name the server knows each of them by: a performer is often in the library under one
        // name and credited on the server under another.
        var castNames = candidate.PerformerCandidates
            .SelectMany(performer => (performer.Aliases ?? []).Prepend(performer.Name))
            .Select(FoldName)
            .Where(name => name.Length > 0)
            .ToList();
        IEnumerable<string> NamesOf(int id) => local.PerformerNames.TryGetValue(id, out var names)
            ? names.Select(FoldName).Where(name => name.Length > 0)
            : [];
        // The same performer: the server's record is tied to the library's, or carries one of its names.
        bool InCast(int id) => castIds.Contains(id) || NamesOf(id).Any(castNames.Contains);
        // Possibly the same performer under a longer or shorter name ("BootyFrutti", "Bootyfrutti Juicy
        // Bits"). Not evidence for the scene, but enough not to call the cast someone else.
        bool MayBeInCast(int id) => NamesOf(id).Any(name => name.Length >= 5
            && castNames.Any(castName => castName.Length >= 5 && (castName.Contains(name) || name.Contains(castName))));

        var weight = textOnly ? 2.0 : 1.2;
        double total = 0;
        // That a performer is in the scene is one fact however many ways it is known: from the file
        // name, from the video's performers, from a face. Every scene of that performer shares it, so
        // counting it three times would lift each of them. Only what a source adds to the strongest
        // one before it counts.
        var counted = signals.Where(signal => signal.Key == "name-performers" && signal.Weight > 0).Sum(signal => signal.Weight);
        double Further(double value)
        {
            var further = Math.Max(0, value - counted);
            counted = Math.Max(counted, value);
            return further;
        }

        var assignedSeen = local.AssignedPerformerIds.Count(InCast);
        if (assignedSeen > 0)
        {
            total += Add(signals, "performers", "Performers",
                $"{assignedSeen} of the {local.AssignedPerformerIds.Count} performers on the video {(assignedSeen == 1 ? "is" : "are")} in the cast.",
                Further(weight * assignedSeen / local.AssignedPerformerIds.Count));
            agrees = true;
        }

        var recognisedSeen = recognised.Count(InCast);
        if (recognisedSeen > 0)
        {
            total += Add(signals, "faces", "Faces",
                $"{recognisedSeen} of the {recognised.Count} performers recognised in the video {(recognisedSeen == 1 ? "is" : "are")} in the cast.",
                Further(weight * recognisedSeen / recognised.Count));
            agrees = true;
        }

        if (assignedSeen > 0 || recognisedSeen > 0 || candidate.PerformerCandidates.Count == 0)
            return total;
        if (local.AssignedPerformerIds.Concat(recognised).Any(MayBeInCast))
            return total;

        // Measured on linked videos with their links hidden (2026-11-27): the linked scene's cast held a
        // recognised performer 98.5% of the times it could be compared, another scene's cast 20% (found
        // by search) to 42% (found by fingerprint). Both weights are well inside what that supports.
        var against = textOnly ? -2.0 : -1.0;
        if (local.AssignedPerformerIds.Count > 0)
        {
            total += Add(signals, "performers", "Performers", "None of the performers on the video are in the cast.", against);
            conflicts = true;
        }

        if (recognised.Count > 0)
        {
            total += Add(signals, "faces", "Faces", "None of the performers recognised in the video are in the cast.", against);
            conflicts |= confirmedFaces.Count > 0;
        }

        return total;
    }

    // "Destination Kat" and "Destinationkat" are one name.
    private static string FoldName(string? name)
        => string.IsNullOrWhiteSpace(name)
            ? string.Empty
            : new string(name.Normalize(NormalizationForm.FormD)
                .Where(character => char.IsLetterOrDigit(character))
                .Select(char.ToLowerInvariant)
                .ToArray());

    // Full weight while the durations agree, then falling away; a large disagreement counts against.
    private static double DurationWeight(double difference, double weight, double farSeconds)
    {
        var closeness = difference <= DurationAgreementSeconds ? 1 : Math.Exp(-(difference - DurationAgreementSeconds) / 4);
        var value = weight * closeness;
        if (difference > farSeconds)
            value -= 2.0;
        if (difference > 30)
            value -= 3.0;
        return value;
    }

    // Without a fingerprint the duration is the strongest evidence there is: 96% of the search results
    // within 2 s of the file were the linked scene, 8% of those 2 to 10 s away, 0.1% of those over a
    // minute away.
    private static double TextDurationWeight(double difference) => difference switch
    {
        <= DurationAgreementSeconds => 4.5,
        <= 10 => 0,
        <= 60 => -1.2,
        _ => -4.0,
    };

    private sealed record FileEvidence(bool Exact, int? PhashDistance, int Submissions, int MatchedRows, double? DurationDifference);

    // Evidence is taken per local file and the best file counts. Summing across files, or across the
    // near phashes of one file, would count the same footage several times.
    private static FileEvidence? BestFileEvidence(MatchLocalVideo local, MetadataServerVideoMatchDto candidate)
    {
        FileEvidence? best = null;
        double bestRank = double.MinValue;
        foreach (var file in local.Files)
        {
            var exact = false;
            int? phashDistance = null;
            var submissions = 0;
            var matchedRows = 0;
            double? durationDifference = null;

            foreach (var remote in candidate.Fingerprints)
            {
                if (string.IsNullOrWhiteSpace(remote.Hash))
                    continue;

                var matched = false;
                foreach (var fingerprint in file.Fingerprints)
                {
                    if (string.IsNullOrWhiteSpace(fingerprint.Value))
                        continue;

                    var type = fingerprint.Type.ToLowerInvariant();
                    if (type == "phash" && string.Equals(remote.Algorithm, "PHASH", StringComparison.OrdinalIgnoreCase))
                    {
                        var distance = MetadataServerService.ComputePhashHammingDistance(fingerprint.Value, remote.Hash);
                        if (distance <= PhashMatchThreshold)
                        {
                            matched = true;
                            phashDistance = phashDistance is int current ? Math.Min(current, distance) : distance;
                        }
                    }
                    else if (type == "oshash" && string.Equals(remote.Algorithm, "OSHASH", StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.Equals(remote.Hash.PadLeft(16, '0'), fingerprint.Value.PadLeft(16, '0'), StringComparison.OrdinalIgnoreCase))
                            matched = exact = true;
                    }
                    else if (type == "md5" && string.Equals(remote.Algorithm, "MD5", StringComparison.OrdinalIgnoreCase))
                    {
                        if (string.Equals(remote.Hash, fingerprint.Value, StringComparison.OrdinalIgnoreCase))
                            matched = exact = true;
                    }
                }

                if (!matched)
                    continue;

                matchedRows++;
                // A server that reports no count still holds at least the one submission that made the row.
                submissions += Math.Max(remote.Submissions ?? 1, 1);
                if (remote.Duration is int remoteDuration && remoteDuration > 0 && file.DurationSeconds > 0)
                {
                    var difference = Math.Abs(file.DurationSeconds - remoteDuration);
                    durationDifference = durationDifference is double current ? Math.Min(current, difference) : difference;
                }
            }

            if (matchedRows == 0)
                continue;

            // Prefer the file whose matched fingerprint agrees on duration, then the tighter match.
            var rank = (durationDifference is double d ? -Math.Min(d, 1000) : -2000) + (exact ? 0.5 : 0) - (phashDistance ?? 0) * 0.01;
            if (best == null || rank > bestRank)
            {
                best = new FileEvidence(exact, phashDistance, submissions, matchedRows, durationDifference);
                bestRank = rank;
            }
        }

        return best;
    }

    // How many of the scene's submissions came from a file of this one's length. A submission sends a
    // perceptual hash and a file hash together, so where there are perceptual hashes only they count.
    private static (int AtFileLength, int All) SubmissionsAtFileLength(MatchLocalVideo local, MetadataServerVideoMatchDto candidate)
    {
        var rows = candidate.Fingerprints.Where(row => row.Duration is > 0).ToList();
        if (rows.Any(row => string.Equals(row.Algorithm, "PHASH", StringComparison.OrdinalIgnoreCase)))
            rows = rows.Where(row => string.Equals(row.Algorithm, "PHASH", StringComparison.OrdinalIgnoreCase)).ToList();

        var atFileLength = 0;
        var all = 0;
        foreach (var row in rows)
        {
            var submissions = Math.Max(row.Submissions ?? 1, 1);
            all += submissions;
            if (local.Files.Any(file => file.DurationSeconds > 0 && Math.Abs(file.DurationSeconds - row.Duration!.Value) <= 3))
                atFileLength += submissions;
        }

        return (atFileLength, all);
    }

    private static double? SceneDurationDifference(MatchLocalVideo local, MetadataServerVideoMatchDto candidate)
    {
        if (candidate.Duration is not int sceneDuration || sceneDuration <= 0)
            return null;

        double? best = null;
        foreach (var file in local.Files)
        {
            if (file.DurationSeconds <= 0)
                continue;
            var difference = Math.Abs(file.DurationSeconds - sceneDuration);
            best = best is double current ? Math.Min(current, difference) : difference;
        }

        return best;
    }

    private static double ScoreFileName(FileNameEvidence names, MetadataServerVideoMatchDto candidate, List<MatchSignalDto> signals, bool textOnly)
    {
        if (names.IsEmpty)
            return 0;

        double total = 0;

        var titleWords = FileNameEvidence.Words(candidate.Title);
        if (titleWords.Count > 0)
        {
            var found = titleWords.Count(names.HasWord);
            var share = (double)found / titleWords.Count;
            // A one-word title is in a great many file names by chance.
            var weight = (textOnly ? 3.9 : 1.5) * share * (titleWords.Count == 1 ? 0.4 : 1);
            if (share >= 0.6)
                total += Add(signals, "name-title", "File name: title", $"{found} of {titleWords.Count} title words are in the file name.", weight);
        }

        // "Clip 1" and "Clip 2" share every word but the one that tells them apart.
        var titleNumbers = titleWords.Where(FileNameEvidence.IsShortNumber).ToList();
        var missing = titleNumbers.Where(number => !names.HasWord(number)).ToList();
        var others = names.ShortNumbers.Where(number => !titleNumbers.Contains(number)).ToList();
        if (textOnly && missing.Count > 0 && others.Count > 0)
            total += Add(signals, "name-number", "File name: number", $"The title says {string.Join(", ", missing)} where the file name says {string.Join(", ", others)}.", -2.0);

        if (!string.IsNullOrWhiteSpace(candidate.StudioName) && names.HasPhrase(StudioNameWithoutNetwork(candidate.StudioName)))
            total += Add(signals, "name-studio", "File name: studio", $"\"{candidate.StudioName}\" is in the file name or folder.", textOnly ? 0.6 : 0.8);

        var performers = candidate.PerformerNames.Where(name => !string.IsNullOrWhiteSpace(name)).Distinct(StringComparer.OrdinalIgnoreCase).ToList();
        if (performers.Count > 0)
        {
            var found = performers.Count(names.HasPhrase);
            if (found > 0)
                total += Add(signals, "name-performers", "File name: performers", $"{found} of {performers.Count} cast names are in the file name or folder.", (textOnly ? 2.1 : 1.0) * found / performers.Count);
        }

        if (TryParseDate(candidate.Date, out var sceneDate) && names.Dates.Count > 0)
        {
            if (names.Dates.Contains(sceneDate))
                total += Add(signals, "name-date", "File name: date", $"The file name carries the scene's date ({sceneDate:yyyy-MM-dd}).", textOnly ? 2.2 : 1.2);
            else
                total += Add(signals, "name-date", "File name: date", $"The file name carries a different date from the scene's ({sceneDate:yyyy-MM-dd}).", -0.5);
        }

        var code = FileNameEvidence.Compact(candidate.Code);
        if (code.Length >= 4 && code.Any(char.IsDigit) && names.HasCompact(code))
            total += Add(signals, "name-code", "File name: code", $"The scene's code ({candidate.Code}) is in the file name.", textOnly ? 2.6 : 1.5);

        return total;
    }

    // ThePornDB names a studio "Network: Studio"; the file name carries the studio alone.
    private static string StudioNameWithoutNetwork(string studioName)
    {
        var separator = studioName.IndexOf(": ", StringComparison.Ordinal);
        return separator > 0 && separator < studioName.Length - 2 ? studioName[(separator + 2)..] : studioName;
    }

    private static bool ListsVideoUrl(MatchLocalVideo local, MetadataServerVideoMatchDto candidate, out string shared)
    {
        shared = string.Empty;
        if (local.Urls.Count == 0 || candidate.Urls.Count == 0)
            return false;

        var remote = candidate.Urls.Select(UrlIdentity).Where(identity => identity.Length > 0).ToHashSet(StringComparer.Ordinal);
        foreach (var url in local.Urls)
        {
            var identity = UrlIdentity(url);
            if (identity.Length > 0 && remote.Contains(identity))
            {
                shared = url;
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// What makes two URLs the same page: host without "www.", path without a trailing slash, and the
    /// query only where it names the page (a "viewkey" style parameter). Same site but another page is
    /// not the same.
    /// </summary>
    internal static string UrlIdentity(string? url)
    {
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return string.Empty;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return string.Empty;

        var host = uri.Host.ToLowerInvariant();
        if (host.StartsWith("www.", StringComparison.Ordinal))
            host = host[4..];
        var path = uri.AbsolutePath.TrimEnd('/').ToLowerInvariant();

        var identifying = uri.Query.TrimStart('?')
            .Split('&', StringSplitOptions.RemoveEmptyEntries)
            .Select(part => part.Split('=', 2))
            .Where(pair => pair.Length == 2 && pair[0].ToLowerInvariant() is "viewkey" or "v" or "id")
            .Select(pair => $"{pair[0].ToLowerInvariant()}={pair[1]}")
            .OrderBy(part => part, StringComparer.Ordinal)
            .ToList();

        // A bare site root identifies nothing.
        if (path.Length == 0 && identifying.Count == 0)
            return string.Empty;

        return identifying.Count == 0 ? $"{host}{path}" : $"{host}{path}?{string.Join('&', identifying)}";
    }

    // Candidates from different servers that are the same scene: a shared fingerprint hash, or the same
    // title with the same date or duration. Two entries on one server are never merged, since choosing
    // between those is the real ambiguity.
    private static int[] GroupSameSceneAcrossServers(List<Draft> drafts)
    {
        var groups = Enumerable.Range(0, drafts.Count).ToArray();
        int Find(int index)
        {
            while (groups[index] != index)
                index = groups[index] = groups[groups[index]];
            return index;
        }

        for (var left = 0; left < drafts.Count; left++)
        {
            for (var right = left + 1; right < drafts.Count; right++)
            {
                var a = drafts[left].Match;
                var b = drafts[right].Match;
                if (string.Equals(NormalizeEndpoint(a.Endpoint), NormalizeEndpoint(b.Endpoint), StringComparison.OrdinalIgnoreCase))
                    continue;
                if (SameScene(a, b))
                    groups[Find(right)] = Find(left);
            }
        }

        for (var index = 0; index < groups.Length; index++)
            groups[index] = Find(index);
        return groups;
    }

    // Two servers' records are one scene when they are titled and dated or timed alike, or when they
    // share a fingerprint and are also titled or dated alike. A shared fingerprint alone is not enough:
    // on a real library about one such pair in twelve was a different scene (a fingerprint submitted to
    // the wrong record) or the same footage released again under another title and date.
    internal static bool SameScene(MetadataServerVideoMatchDto a, MetadataServerVideoMatchDto b)
    {
        var titleA = FileNameEvidence.Compact(a.Title);
        var sameTitle = titleA.Length > 0 && string.Equals(titleA, FileNameEvidence.Compact(b.Title), StringComparison.Ordinal);
        var sameDate = !string.IsNullOrWhiteSpace(a.Date) && string.Equals(a.Date, b.Date, StringComparison.Ordinal);
        var sameDuration = a.Duration is int durationA && b.Duration is int durationB && Math.Abs(durationA - durationB) <= DurationAgreementSeconds;
        if (sameTitle && (sameDate || sameDuration))
            return true;

        var hashes = a.Fingerprints
            .Where(fingerprint => !string.IsNullOrWhiteSpace(fingerprint.Hash))
            .Select(fingerprint => $"{fingerprint.Algorithm}:{fingerprint.Hash}".ToLowerInvariant())
            .ToHashSet(StringComparer.Ordinal);
        var sharedFingerprint = hashes.Count > 0
            && b.Fingerprints.Any(fingerprint => hashes.Contains($"{fingerprint.Algorithm}:{fingerprint.Hash}".ToLowerInvariant()));
        return sharedFingerprint && (sameTitle || sameDate || TitlesAlike(a.Title, b.Title));
    }

    // Most of the shorter title's words are in the other: "Not that many days left..." and
    // "Not That Many Days Left", or a title one server prefixes with the performer.
    private static bool TitlesAlike(string? a, string? b)
    {
        var wordsA = FileNameEvidence.Words(a).Where(word => word.Length > 1).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var wordsB = FileNameEvidence.Words(b).Where(word => word.Length > 1).ToHashSet(StringComparer.OrdinalIgnoreCase);
        if (wordsA.Count == 0 || wordsB.Count == 0)
            return false;
        return (double)wordsA.Count(wordsB.Contains) / Math.Min(wordsA.Count, wordsB.Count) >= 0.6;
    }

    private static bool TryParseDate(string? value, out DateOnly date)
        => DateOnly.TryParseExact(value, "yyyy-MM-dd", CultureInfo.InvariantCulture, DateTimeStyles.None, out date);

    private static double Add(List<MatchSignalDto> signals, string key, string label, string detail, double weight)
    {
        signals.Add(Signal(key, label, detail, weight));
        return weight;
    }

    private static MatchSignalDto Signal(string key, string label, string detail, double weight)
        => new() { Key = key, Label = label, Detail = detail, Weight = Math.Round(weight, 2) };

    private static string DisplayTitle(MetadataServerVideoMatchDto match)
        => string.IsNullOrWhiteSpace(match.Title) ? match.Id : match.Title;

    private static string FormatSeconds(double seconds)
        => seconds < 60 ? $"{Math.Round(seconds):0} s" : $"{Math.Floor(seconds / 60):0} min {Math.Round(seconds % 60):0} s";

    private static double Sigmoid(double value) => 1 / (1 + Math.Exp(-value));

    private static string NormalizeEndpoint(string? endpoint) => (endpoint ?? string.Empty).Trim().TrimEnd('/');
}

/// <summary>
/// What the video's file names and folders say: the words, the dates, and a compact form for finding
/// names and codes written without spaces. Release-style names often carry title, studio, cast and date.
/// </summary>
internal sealed partial class FileNameEvidence
{
    private readonly HashSet<string> _words;
    private readonly string _compact;

    private FileNameEvidence(HashSet<string> words, string compact, HashSet<DateOnly> dates)
    {
        _words = words;
        _compact = compact;
        Dates = dates;
    }

    public IReadOnlySet<DateOnly> Dates { get; }

    public bool IsEmpty => _words.Count == 0;

    public static FileNameEvidence From(IEnumerable<string> paths)
    {
        var words = new HashSet<string>(StringComparer.Ordinal);
        var compact = new StringBuilder();
        var dates = new HashSet<DateOnly>();
        foreach (var path in paths)
        {
            if (string.IsNullOrWhiteSpace(path))
                continue;

            // The file name and the two folders above it: deeper than that is the library root.
            var segments = path.Replace('\\', '/').Split('/', StringSplitOptions.RemoveEmptyEntries);
            var relevant = segments.Skip(Math.Max(0, segments.Length - 3)).ToList();
            if (relevant.Count > 0)
                relevant[^1] = Path.GetFileNameWithoutExtension(relevant[^1]);

            foreach (var segment in relevant)
            {
                foreach (var word in Words(segment))
                    words.Add(word);
                // "BustyInALoveSession" also holds the words busty, in, love and session.
                foreach (var word in Words(JoinedWordBoundary().Replace(segment, " ")))
                    words.Add(word);
                compact.Append(Compact(segment)).Append('/');
                AddDates(segment, dates);
            }
        }

        return new FileNameEvidence(words, compact.ToString(), dates);
    }

    [GeneratedRegex("(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex JoinedWordBoundary();

    public bool HasWord(string word) => _words.Contains(word);

    /// <summary>The one to three digit numbers in the name: a part, an episode, a clip.</summary>
    public IEnumerable<string> ShortNumbers => _words.Where(IsShortNumber);

    public static bool IsShortNumber(string word) => word.Length is >= 1 and <= 3 && word.All(char.IsAsciiDigit);

    /// <summary>A name of one or more words, found with or without separators between them.</summary>
    public bool HasPhrase(string phrase)
    {
        var compact = Compact(phrase);
        // Very short names match inside unrelated words.
        return compact.Length >= 4 && _compact.Contains(compact, StringComparison.Ordinal);
    }

    public bool HasCompact(string compact) => compact.Length > 0 && _compact.Contains(compact, StringComparison.Ordinal);

    public static List<string> Words(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
            return [];

        return NonWord().Split(Fold(value))
            .Where(word => word.Length >= 2 || (word.Length == 1 && char.IsDigit(word[0])))
            .Distinct(StringComparer.Ordinal)
            .ToList();
    }

    public static string Compact(string? value)
        => string.IsNullOrWhiteSpace(value) ? string.Empty : NonWord().Replace(Fold(value), string.Empty);

    // Lower case, accents removed, so "Renée" in a title meets "Renee" in a file name.
    private static string Fold(string value)
    {
        var builder = new StringBuilder(value.Length);
        foreach (var character in value.Normalize(NormalizationForm.FormD))
        {
            if (CharUnicodeInfo.GetUnicodeCategory(character) != UnicodeCategory.NonSpacingMark)
                builder.Append(char.ToLowerInvariant(character));
        }

        return builder.ToString();
    }

    private static void AddDates(string segment, HashSet<DateOnly> dates)
    {
        foreach (Match match in FullDate().Matches(segment))
            TryAdd(dates, match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value);
        foreach (Match match in ShortDate().Matches(segment))
            TryAdd(dates, "20" + match.Groups[1].Value, match.Groups[2].Value, match.Groups[3].Value);
        foreach (Match match in DayFirstDate().Matches(segment))
            TryAdd(dates, match.Groups[3].Value, match.Groups[2].Value, match.Groups[1].Value);
    }

    private static void TryAdd(HashSet<DateOnly> dates, string year, string month, string day)
    {
        if (int.TryParse(year, out var y) && int.TryParse(month, out var m) && int.TryParse(day, out var d)
            && y is >= 1970 and <= 2100 && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(y, m))
        {
            dates.Add(new DateOnly(y, m, d));
        }
    }

    [GeneratedRegex(@"[^\p{L}\p{Nd}]+")]
    private static partial Regex NonWord();

    [GeneratedRegex(@"(?<!\d)((?:19|20)\d{2})[-._ ]?(\d{2})[-._ ]?(\d{2})(?!\d)")]
    private static partial Regex FullDate();

    [GeneratedRegex(@"(?<!\d)(\d{2})[._-](\d{2})[._-](\d{2})(?!\d)")]
    private static partial Regex ShortDate();

    [GeneratedRegex(@"(?<!\d)(\d{2})[._-](\d{2})[._-]((?:19|20)\d{2})(?!\d)")]
    private static partial Regex DayFirstDate();
}
