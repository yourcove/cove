using System.Globalization;

using Cove.Core.DTOs;
using Cove.Core.Entities;

namespace Cove.Api.Services.Matching;

/// <summary>
/// Everything known locally about a performer, studio or tag that can speak for or against a
/// metadata server's record of one. Gathered once per entity by <see cref="EntityResearchService"/>;
/// the scorer itself reads nothing else. A field a type does not have stays empty.
/// </summary>
public sealed record EntityMatchLocal
{
    /// <summary>One of <see cref="EntityKinds"/>: performer, studio or tag.</summary>
    public string Kind { get; init; } = EntityKinds.Performer;
    public string Name { get; init; } = string.Empty;
    public string? Disambiguation { get; init; }
    public IReadOnlyList<string> Aliases { get; init; } = [];
    public IReadOnlyList<string> Urls { get; init; } = [];
    public string? Gender { get; init; }
    /// <summary>"yyyy", "yyyy-MM" or "yyyy-MM-dd", as precisely as the library knows it.</summary>
    public string? BirthDate { get; init; }
    public string? Country { get; init; }
    public string? ParentName { get; init; }
    /// <summary>Records the entity is already linked to, as keys from <see cref="MatchScorer.CandidateKey"/>.</summary>
    public IReadOnlySet<string> LinkedKeys { get; init; } = new HashSet<string>();
    /// <summary>Candidates a person marked "not a match", as the same keys.</summary>
    public IReadOnlySet<string> RejectedKeys { get; init; } = new HashSet<string>();
    /// <summary>
    /// How many of the entity's videos that are linked to a server were looked up there, by server
    /// endpoint. A performer's or studio's linked scenes name their cast and studio by remote id.
    /// </summary>
    public IReadOnlyDictionary<string, int> ScenesChecked { get; init; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
    /// <summary>Of those scenes, how many list each record, by candidate key.</summary>
    public IReadOnlyDictionary<string, int> SceneVotes { get; init; } = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
}

/// <summary>A metadata server's record of a performer, studio or tag, reduced to what is compared.</summary>
public sealed record EntityMatchCandidate(string Endpoint, string ServerName, string Id, string Name)
{
    public string? Disambiguation { get; init; }
    public IReadOnlyList<string> Aliases { get; init; } = [];
    public IReadOnlyList<string> Urls { get; init; } = [];
    public string? Gender { get; init; }
    public string? BirthDate { get; init; }
    public string? Country { get; init; }
    public string? ParentName { get; init; }
    /// <summary>The server marks the record deleted. It is shown, and never applied by a run.</summary>
    public bool Deleted { get; init; }

    public string Key => MatchScorer.CandidateKey(Endpoint, Id);
}

public sealed record ScoredEntityMatch(EntityMatchCandidate Candidate, double Confidence, IReadOnlyList<MatchSignalDto> Signals)
{
    /// <summary>Candidates on other servers judged to be this same record; they are not rivals.</summary>
    public IReadOnlyList<EntityMatchCandidate> SameElsewhere { get; init; } = [];
    public bool Rejected { get; init; }
    public bool Linked { get; init; }
}

/// <summary>
/// Turns the evidence for each candidate record of a performer, studio or tag into one confidence
/// value, 0 to 1, the way <see cref="MatchScorer"/> does for videos: each piece of evidence adds or
/// subtracts a weight, the sum goes through a logistic function, and every contribution is kept so the
/// number can be explained next to the candidate.
///
/// These types have no fingerprints, so the name carries most of the weight and the rules below keep
/// a name from deciding more than it can:
/// a candidate whose only agreement is an alias, or a one-word performer name, stops at
/// <see cref="MatchScorer.GuardedCeiling"/>; so does one that contradicts the library on
/// disambiguation, birth date or gender; and two records of one name on a server share the belief, so
/// neither is applied without something to tell them apart.
/// </summary>
public static class EntityMatchScorer
{
    // The weights are hand-set. Measured against linked entities with their links hidden: see
    // EntityMatchAccuracyEvaluation in Cove.Tests.
    private const double Bias = -1.8;
    private const double LinkedWeight = 6.0;
    private const double NameWeight = 5.0;
    private const double AliasWeight = 2.5;
    private const double AliasToAliasWeight = 1.0;
    private const double NameDiffersWeight = -3.0;
    private const double DisambiguationWeight = 2.0;
    private const double DisambiguationDiffersWeight = -3.0;
    private const double UrlWeight = 4.0;
    private const double StudioUrlWeight = 3.5;
    private const double BirthDayWeight = 3.0;
    private const double BirthMonthWeight = 2.0;
    private const double BirthYearWeight = 1.0;
    private const double BirthDateDiffersWeight = -4.0;
    private const double GenderWeight = 0.3;
    private const double GenderDiffersWeight = -3.0;
    private const double CountryWeight = 0.6;
    private const double CountryDiffersWeight = -1.0;
    private const double ParentWeight = 1.5;
    private const double ParentDiffersWeight = -1.0;
    private const double OneSceneWeight = 3.0;
    private const double SeveralScenesWeight = 4.5;
    private const double NoSceneWeight = -2.0;
    private const double DeletedCeiling = 0.50;
    // A candidate that keeps at least this share of the belief against the other records is not lowered.
    private const double RivalShownBelowShare = 0.98;

    /// <summary>Scores the candidates, best first.</summary>
    public static IReadOnlyList<ScoredEntityMatch> Score(EntityMatchLocal local, IReadOnlyList<EntityMatchCandidate> candidates)
    {
        if (candidates.Count == 0)
            return [];

        var drafts = candidates.Select(candidate => ScoreAlone(local, candidate)).ToList();
        var groups = GroupSameRecordAcrossServers(local.Kind, drafts);

        var scored = new List<ScoredEntityMatch>(drafts.Count);
        for (var index = 0; index < drafts.Count; index++)
        {
            var draft = drafts[index];
            var signals = new List<MatchSignalDto>(draft.Signals);
            var elsewhere = Enumerable.Range(0, drafts.Count)
                .Where(other => other != index && groups[other] == groups[index])
                .Select(other => drafts[other].Candidate)
                .ToList();

            if (draft.Rejected)
            {
                signals.Add(Signal("rejected", "Marked not a match", $"A person rejected this candidate for this {local.Kind}.", 0));
                scored.Add(new ScoredEntityMatch(draft.Candidate, 0, signals) { Rejected = true, Linked = draft.Linked, SameElsewhere = elsewhere });
                continue;
            }

            var logit = draft.Logit;
            // An entity is one record, so different records compete for the same belief: a candidate
            // keeps the share its evidence earns against the best record of every other group.
            if (!draft.Linked)
            {
                var bestPerGroup = new Dictionary<int, int>();
                for (var other = 0; other < drafts.Count; other++)
                {
                    if (other == index || groups[other] == groups[index] || drafts[other].Rejected)
                        continue;
                    if (!bestPerGroup.TryGetValue(groups[other], out var best) || drafts[other].Logit > drafts[best].Logit)
                        bestPerGroup[groups[other]] = other;
                }

                if (bestPerGroup.Count > 0)
                {
                    var othersRelative = bestPerGroup.Values.Sum(other => Math.Exp(Math.Min(drafts[other].Logit - logit, 50)));
                    var share = 1 / (1 + othersRelative);
                    if (share < RivalShownBelowShare)
                    {
                        var rival = drafts[bestPerGroup.Values.MaxBy(other => drafts[other].Logit)];
                        var shared = Math.Clamp(Sigmoid(logit) * share, 1e-9, 1 - 1e-9);
                        var lowered = Math.Log(shared / (1 - shared));
                        signals.Add(Signal(
                            "rival",
                            "Another candidate is also plausible",
                            $"The evidence also fits {Describe(rival.Candidate)} on {rival.Candidate.ServerName}. Scored alone this candidate would be {Sigmoid(logit) * 100:0}% sure and that one {Sigmoid(rival.Logit) * 100:0}%. A {local.Kind} is one record, so the percentage shown is this candidate's share against {(bestPerGroup.Count == 1 ? "it" : $"it and {bestPerGroup.Count - 1} more")}, by how strong each one's evidence is.",
                            lowered - logit));
                        logit = lowered;
                    }
                }
            }

            var confidence = Sigmoid(logit);
            if (!draft.Linked)
            {
                if (draft.Conflict is { } conflict && confidence > MatchScorer.GuardedCeiling)
                {
                    confidence = MatchScorer.GuardedCeiling;
                    signals.Add(Signal("ceiling-conflict", "Contradicts the library", $"{conflict} A candidate the library contradicts stops at {MatchScorer.GuardedCeiling * 100:0}% for a person to decide.", 0));
                }
                else if (!draft.Independent && draft.NameOnlyReason is { } reason && confidence > MatchScorer.GuardedCeiling)
                {
                    confidence = MatchScorer.GuardedCeiling;
                    signals.Add(Signal("ceiling-name", "Only the name agrees", $"{reason} With nothing else agreeing, the candidate stops at {MatchScorer.GuardedCeiling * 100:0}% for a person to decide.", 0));
                }
            }

            if (draft.Candidate.Deleted && confidence > DeletedCeiling)
            {
                confidence = DeletedCeiling;
                signals.Add(Signal("ceiling-deleted", "Deleted on the server", $"{draft.Candidate.ServerName} marks this record deleted. It is never applied without a person.", 0));
            }

            scored.Add(new ScoredEntityMatch(draft.Candidate, confidence, signals) { Linked = draft.Linked, SameElsewhere = elsewhere });
        }

        return scored
            .OrderByDescending(candidate => candidate.Confidence)
            .ThenByDescending(candidate => candidate.Linked)
            .ToList();
    }

    private sealed record Draft(EntityMatchCandidate Candidate, double Logit, List<MatchSignalDto> Signals)
    {
        public bool Linked { get; init; }
        public bool Rejected { get; init; }
        /// <summary>Something other than the name agrees: a URL, a birth date, a disambiguation, a linked scene.</summary>
        public bool Independent { get; init; }
        /// <summary>Why the name alone is not enough for this candidate; null when it is.</summary>
        public string? NameOnlyReason { get; init; }
        /// <summary>What the candidate contradicts the library on; null when nothing.</summary>
        public string? Conflict { get; init; }
    }

    private static Draft ScoreAlone(EntityMatchLocal local, EntityMatchCandidate candidate)
    {
        var signals = new List<MatchSignalDto>();
        var logit = Bias;
        var key = candidate.Key;
        var linked = local.LinkedKeys.Contains(key);
        var independent = false;
        string? nameOnlyReason = null;
        string? conflict = null;
        var isPerformer = local.Kind == EntityKinds.Performer;

        if (linked)
            logit += Add(signals, "linked", "Already linked", $"The {local.Kind} is linked to this record.", LinkedWeight);

        // What speaks against a record the entity is linked to is shown and not counted: a person or
        // an earlier run made that link, and a server renaming or correcting its record is the
        // ordinary reason for the two to differ.
        double Against(string signalKey, string label, string detail, double weight)
            => linked
                ? Add(signals, signalKey, label, detail + " The link is trusted, so this does not count against the record.", 0)
                : Add(signals, signalKey, label, detail, weight);

        // Name and aliases.
        var localName = EntityNameRules.NameKey(local.Name);
        var candidateName = EntityNameRules.NameKey(candidate.Name);
        var localAliases = Keys(local.Aliases);
        var candidateAliases = Keys(candidate.Aliases);
        if (localName == candidateName)
        {
            logit += Add(signals, "name", "Same name", $"Both are named \"{candidate.Name.Trim()}\".", NameWeight);
            if (isPerformer && WordCount(local.Name) < 2)
                nameOnlyReason = "A one-word name is shared by many performers.";
        }
        else if (candidateAliases.Contains(localName))
        {
            logit += Add(signals, "name-alias", "Listed as an alias", $"{candidate.ServerName} lists \"{local.Name.Trim()}\" as another name of \"{candidate.Name.Trim()}\".", AliasWeight);
            nameOnlyReason = "The name is only an alias of this record.";
        }
        else if (localAliases.Contains(candidateName))
        {
            logit += Add(signals, "name-alias", "An alias in the library", $"The library lists \"{candidate.Name.Trim()}\" as an alias of \"{local.Name.Trim()}\".", AliasWeight);
            nameOnlyReason = "The record's name is only an alias in the library.";
        }
        else if (localAliases.Overlaps(candidateAliases))
        {
            var shared = local.Aliases.First(alias => candidateAliases.Contains(EntityNameRules.NameKey(alias)));
            logit += Add(signals, "name-alias", "A shared alias", $"Both list \"{shared.Trim()}\" as an alias.", AliasToAliasWeight);
            nameOnlyReason = "Only an alias is shared.";
        }
        else
        {
            logit += Against("name-differs", "Another name", $"Neither \"{candidate.Name.Trim()}\" nor any alias of it is a name the library has for this {local.Kind}.", NameDiffersWeight);
            nameOnlyReason = "The names differ.";
        }

        // Disambiguation: the server's way of telling two performers of one name apart.
        var localDisambiguation = EntityNameRules.DisambiguationKey(local.Disambiguation);
        var candidateDisambiguation = EntityNameRules.DisambiguationKey(candidate.Disambiguation);
        if (localDisambiguation.Length > 0 && candidateDisambiguation.Length > 0)
        {
            if (localDisambiguation == candidateDisambiguation)
            {
                logit += Add(signals, "disambiguation", "Same disambiguation", $"Both say \"{candidate.Disambiguation!.Trim()}\".", DisambiguationWeight);
                independent = true;
            }
            else
            {
                logit += Against("disambiguation", "Another disambiguation", $"The library says \"{local.Disambiguation!.Trim()}\", the record \"{candidate.Disambiguation!.Trim()}\".", DisambiguationDiffersWeight);
                conflict = "The disambiguation differs.";
            }
        }

        // URLs. A performer's page is one page; a studio is often only its site.
        var isStudio = local.Kind == EntityKinds.Studio;
        var candidateUrls = candidate.Urls.Select(url => UrlKey(url, isStudio)).Where(identity => identity.Length > 0).ToHashSet(StringComparer.Ordinal);
        var sharedUrl = local.Urls.FirstOrDefault(url => UrlKey(url, isStudio) is { Length: > 0 } identity && candidateUrls.Contains(identity));
        if (sharedUrl != null)
        {
            logit += Add(signals, "url", "Same URL", $"Both list {sharedUrl.Trim()}.", isStudio ? StudioUrlWeight : UrlWeight);
            independent = true;
        }

        // Birth date, as precisely as both sides know it.
        if (TryParsePartialDate(local.BirthDate, out var localBirth) && TryParsePartialDate(candidate.BirthDate, out var candidateBirth))
        {
            var agreed = AgreedPrecision(localBirth, candidateBirth);
            if (agreed == 0)
            {
                logit += Against("birthdate", "Another birth date", $"The library says {local.BirthDate}, the record {candidate.BirthDate}.", BirthDateDiffersWeight);
                conflict ??= "The birth date differs.";
            }
            else
            {
                var (weight, what) = agreed switch
                {
                    3 => (BirthDayWeight, "Same birth date"),
                    2 => (BirthMonthWeight, "Same birth month"),
                    _ => (BirthYearWeight, "Same birth year"),
                };
                logit += Add(signals, "birthdate", what, $"The library says {local.BirthDate}, the record {candidate.BirthDate}.", weight);
                independent |= agreed >= 2;
            }
        }

        var localGender = Letters(local.Gender);
        var candidateGender = Letters(candidate.Gender);
        if (localGender.Length > 0 && candidateGender.Length > 0)
        {
            if (localGender == candidateGender)
            {
                logit += Add(signals, "gender", "Same gender", $"Both say {candidate.Gender!.Trim()}.", GenderWeight);
            }
            else
            {
                logit += Against("gender", "Another gender", $"The library says {local.Gender!.Trim()}, the record {candidate.Gender!.Trim()}.", GenderDiffersWeight);
                conflict ??= "The gender differs.";
            }
        }

        // Countries are written as a code by some servers and a name by others; only like is compared with like.
        var localCountry = Letters(local.Country);
        var candidateCountry = Letters(candidate.Country);
        if (localCountry.Length > 0 && candidateCountry.Length > 0 && (localCountry.Length == 2) == (candidateCountry.Length == 2))
        {
            logit += localCountry == candidateCountry
                ? Add(signals, "country", "Same country", $"Both say {candidate.Country!.Trim()}.", CountryWeight)
                : Against("country", "Another country", $"The library says {local.Country!.Trim()}, the record {candidate.Country!.Trim()}.", CountryDiffersWeight);
        }

        if (!string.IsNullOrWhiteSpace(local.ParentName) && !string.IsNullOrWhiteSpace(candidate.ParentName))
        {
            logit += EntityNameRules.NameKey(local.ParentName) == EntityNameRules.NameKey(candidate.ParentName)
                ? Add(signals, "parent", "Same parent studio", $"Both belong to \"{candidate.ParentName.Trim()}\".", ParentWeight)
                : Against("parent", "Another parent studio", $"The library says \"{local.ParentName.Trim()}\", the record \"{candidate.ParentName.Trim()}\".", ParentDiffersWeight);
        }

        // The entity's videos that are linked to this server name their cast and studio by remote id.
        if (local.ScenesChecked.TryGetValue(NormalizeEndpoint(candidate.Endpoint), out var scenesChecked) && scenesChecked > 0)
        {
            var votes = local.SceneVotes.GetValueOrDefault(key);
            var owner = isPerformer ? "performer's" : "studio's";
            if (votes > 0)
            {
                logit += Add(signals, "linked-scenes", "In the linked videos",
                    $"{votes} of {scenesChecked} of this {owner} videos checked on {candidate.ServerName} list this record.",
                    votes >= 2 ? SeveralScenesWeight : OneSceneWeight);
                independent = true;
            }
            else
            {
                logit += Against("linked-scenes", "Not in the linked videos",
                    $"None of {scenesChecked} of this {owner} videos checked on {candidate.ServerName} list this record.",
                    NoSceneWeight);
            }
        }

        return new Draft(candidate, logit, signals)
        {
            Linked = linked,
            Rejected = local.RejectedKeys.Contains(key),
            Independent = independent,
            NameOnlyReason = nameOnlyReason,
            Conflict = conflict,
        };
    }

    // Records on different servers that are the same performer, studio or tag. Two records on one
    // server are never merged: choosing between those is the real ambiguity.
    private static int[] GroupSameRecordAcrossServers(string kind, List<Draft> drafts)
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
                var a = drafts[left].Candidate;
                var b = drafts[right].Candidate;
                if (string.Equals(NormalizeEndpoint(a.Endpoint), NormalizeEndpoint(b.Endpoint), StringComparison.OrdinalIgnoreCase))
                    continue;
                if (SameRecord(kind, a, b))
                    groups[Find(right)] = Find(left);
            }
        }

        for (var index = 0; index < groups.Length; index++)
            groups[index] = Find(index);
        return groups;
    }

    /// <summary>
    /// Two servers' records are one performer when they share a page URL or a name, unless their
    /// birth dates differ or each has a disambiguation and the two differ (a server adds one only
    /// when it has to tell two performers apart, so one side lacking it says nothing); one studio
    /// when they share a site or a name; one tag when they share a name.
    /// </summary>
    internal static bool SameRecord(string kind, EntityMatchCandidate a, EntityMatchCandidate b)
    {
        var sameName = EntityNameRules.NameKey(a.Name) == EntityNameRules.NameKey(b.Name);
        if (kind == EntityKinds.Tag)
            return sameName;

        var isStudio = kind == EntityKinds.Studio;
        var urls = a.Urls.Select(url => UrlKey(url, isStudio)).Where(identity => identity.Length > 0).ToHashSet(StringComparer.Ordinal);
        var sharedUrl = b.Urls.Any(url => UrlKey(url, isStudio) is { Length: > 0 } identity && urls.Contains(identity));
        if (isStudio)
            return sharedUrl || sameName;

        var birthDatesDiffer = TryParsePartialDate(a.BirthDate, out var birthA) && TryParsePartialDate(b.BirthDate, out var birthB)
            && AgreedPrecision(birthA, birthB) == 0;
        if (birthDatesDiffer)
            return false;
        if (sharedUrl)
            return true;
        var disambiguationA = EntityNameRules.DisambiguationKey(a.Disambiguation);
        var disambiguationB = EntityNameRules.DisambiguationKey(b.Disambiguation);
        return sameName && (disambiguationA.Length == 0 || disambiguationB.Length == 0 || disambiguationA == disambiguationB);
    }

    private static string UrlKey(string? url, bool siteIsEnough)
    {
        var identity = MatchScorer.UrlIdentity(url);
        if (identity.Length > 0 || !siteIsEnough)
            return identity;
        // A studio's URL is often its site and nothing more.
        if (string.IsNullOrWhiteSpace(url) || !Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri))
            return string.Empty;
        if (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps)
            return string.Empty;
        var host = uri.Host.ToLowerInvariant();
        return host.StartsWith("www.", StringComparison.Ordinal) ? host[4..] : host;
    }

    private readonly record struct PartialBirthDate(int Year, int? Month, int? Day);

    private static bool TryParsePartialDate(string? value, out PartialBirthDate date)
    {
        date = default;
        var parts = (value ?? string.Empty).Trim().Split('-');
        if (parts.Length is < 1 or > 3 || parts[0].Length != 4 || !int.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out var year))
            return false;
        int? month = null;
        int? day = null;
        if (parts.Length >= 2)
        {
            if (!int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out var parsedMonth) || parsedMonth is < 1 or > 12)
                return false;
            month = parsedMonth;
        }
        if (parts.Length == 3)
        {
            if (!int.TryParse(parts[2], NumberStyles.None, CultureInfo.InvariantCulture, out var parsedDay) || parsedDay is < 1 or > 31)
                return false;
            day = parsedDay;
        }

        date = new PartialBirthDate(year, month, day);
        return true;
    }

    // 0 when the two dates disagree on a part both give; otherwise how many parts both give and agree
    // on: 1 the year, 2 the month too, 3 the day too.
    private static int AgreedPrecision(PartialBirthDate a, PartialBirthDate b)
    {
        if (a.Year != b.Year)
            return 0;
        if (a.Month == null || b.Month == null)
            return 1;
        if (a.Month != b.Month)
            return 0;
        if (a.Day == null || b.Day == null)
            return 2;
        return a.Day == b.Day ? 3 : 0;
    }

    private static HashSet<string> Keys(IEnumerable<string> names)
        => names.Where(name => !string.IsNullOrWhiteSpace(name)).Select(EntityNameRules.NameKey).ToHashSet(StringComparer.Ordinal);

    private static int WordCount(string? name)
        => (name ?? string.Empty).Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    private static string Letters(string? value)
        => new((value ?? string.Empty).Where(char.IsLetter).Select(char.ToLowerInvariant).ToArray());

    private static string Describe(EntityMatchCandidate candidate)
        => string.IsNullOrWhiteSpace(candidate.Disambiguation)
            ? $"\"{candidate.Name.Trim()}\""
            : $"\"{candidate.Name.Trim()}\" ({candidate.Disambiguation.Trim()})";

    private static double Add(List<MatchSignalDto> signals, string key, string label, string detail, double weight)
    {
        signals.Add(Signal(key, label, detail, weight));
        return weight;
    }

    private static MatchSignalDto Signal(string key, string label, string detail, double weight)
        => new() { Key = key, Label = label, Detail = detail, Weight = Math.Round(weight, 2) };

    private static double Sigmoid(double value) => 1 / (1 + Math.Exp(-value));

    internal static string NormalizeEndpoint(string? endpoint) => (endpoint ?? string.Empty).Trim().TrimEnd('/');
}
