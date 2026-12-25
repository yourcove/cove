using System.Text.RegularExpressions;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace Cove.Api.Services.Matching;

/// <summary>One scene among a video's candidates: the record to take the fields from, and the same scene's records on other servers.</summary>
public sealed record ResearchGroup(ScoredMatch Primary, IReadOnlyList<ScoredMatch> Others);

/// <summary>
/// The decisions the Research job and the Tagger share, so that what the Tagger shows for a video is
/// what a run would do with it: which words are searched for, which records are one scene, and which
/// server's record the fields come from.
/// </summary>
public static partial class ResearchPlanner
{
    // Release-name noise that never appears in a scene's title on a metadata server.
    private static readonly string[] QueryNoise =
    [
        @"\sXXX\s", "1080p", "720p", "2160p", "4K", "KTR", "RARBG", @"\smp4\s",
        // A frame size or rate in the name ("3840x2160", "60fps", "480p") is never part of a title.
        @"\b\d{3,4}x\d{3,4}\b", @"\b\d{2,3}fps\b", @"\b\d{3,4}p\b",
    ];
    private static readonly string[] Months = ["jan", "feb", "mar", "apr", "may", "jun", "jul", "aug", "sep", "oct", "nov", "dec"];

    [GeneratedRegex(@"(\d{2})[-.](\d{2})[-.](\d{4})")]
    private static partial Regex MonthDayYearRegex();

    [GeneratedRegex(@"(\d{1,2}).(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)\.?.(\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex DayMonthNameYearRegex();

    [GeneratedRegex(@"(jan|feb|mar|apr|may|jun|jul|aug|sep|oct|nov|dec)\.?.(\d{1,2}),?.(\d{4})", RegexOptions.IgnoreCase)]
    private static partial Regex MonthNameDayYearRegex();

    [GeneratedRegex(@"(\d{4})[-.](\d{2})[-.](\d{2})")]
    private static partial Regex YearMonthDayRegex();

    [GeneratedRegex(@"([a-zA-Z|tT28|tT38]+-\d+[zZeE]?)")]
    private static partial Regex CodeRegex();

    // "BustyInALoveSession" is four words to a server's search: a lower-case letter then a capital, or
    // the last capital of a run before a lower-case letter ("ALove" is "A Love").
    [GeneratedRegex(@"(?<=[a-z])(?=[A-Z])|(?<=[A-Z])(?=[A-Z][a-z])")]
    private static partial Regex CamelCaseBoundaryRegex();

    [GeneratedRegex(" +")]
    private static partial Regex SpacesRegex();

    /// <summary>
    /// The text searches tried for a video no fingerprint found, in order: its title, then its file
    /// name, each with release-name noise removed. The same cleaning the Tagger's query box shows.
    /// A name with words run together ("BustyInALoveSession") is searched for with the words apart
    /// first, then as written: of 108 linked videos with such a name, the words apart found the
    /// linked scene for 93 and the name as written for 37, and a few titles really are one word
    /// ("BedTime").
    /// </summary>
    public static IReadOnlyList<string> BuildSearchTerms(Video video)
    {
        var terms = new List<string>();
        void Add(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
                return;
            foreach (var cleaned in new[] { CleanQuery(value), CleanQuery(value, splitJoinedWords: false) })
            {
                if (cleaned.Length > 0 && !terms.Contains(cleaned, StringComparer.OrdinalIgnoreCase))
                    terms.Add(cleaned);
            }
        }

        Add(video.Title);
        var file = video.Files.FirstOrDefault(candidate => candidate.Id == video.PrimaryFileId) ?? video.Files.FirstOrDefault();
        if (file != null && !string.IsNullOrWhiteSpace(file.Path))
            Add(Path.GetFileNameWithoutExtension(file.Path.Replace('\\', '/')));
        return terms;
    }

    internal static string CleanQuery(string input, bool splitJoinedWords = true)
    {
        // Dates first, while a dotted date such as 2023.04.05 can still be told from other dots.
        var cleaned = NormalizeDatesAndDashes(input).Replace('.', ' ').Replace('_', ' ');
        foreach (var pattern in QueryNoise)
            cleaned = Regex.Replace(cleaned, pattern, " ", RegexOptions.IgnoreCase);
        // After the noise is gone, so "RARBG" and "4K" are still recognised whole. A release code
        // (all capitals, or dashed) is left as it is.
        if (splitJoinedWords)
        {
            cleaned = string.Join(' ', cleaned.Split(' ', StringSplitOptions.RemoveEmptyEntries)
                .Select(word => IsReleaseCode(word) ? word : CamelCaseBoundaryRegex().Replace(word, " ")));
        }

        return SpacesRegex().Replace(cleaned, " ").Trim();
    }

    private static bool IsReleaseCode(string word) => word.Contains('-') || word.All(character => !char.IsLower(character));

    // Dates are rewritten to yyyy-MM-dd, which is how the servers index them; every other dash becomes
    // a space, except inside a release code such as ABC-123.
    private static string NormalizeDatesAndDashes(string input)
    {
        var output = input;
        var monthDayYear = MonthDayYearRegex().Match(output);
        if (monthDayYear.Success)
            output = output.Replace(monthDayYear.Value, $" {monthDayYear.Groups[1].Value}-{monthDayYear.Groups[2].Value}-{monthDayYear.Groups[3].Value} ");

        var dayMonthName = DayMonthNameYearRegex().Match(output);
        if (dayMonthName.Success)
        {
            var month = Array.IndexOf(Months, dayMonthName.Groups[2].Value.ToLowerInvariant()) + 1;
            output = output.Replace(dayMonthName.Value, $" {dayMonthName.Groups[3].Value}-{month:00}-{dayMonthName.Groups[1].Value.PadLeft(2, '0')} ");
        }

        var monthNameDay = MonthNameDayYearRegex().Match(output);
        if (monthNameDay.Success)
        {
            var month = Array.IndexOf(Months, monthNameDay.Groups[1].Value.ToLowerInvariant()) + 1;
            output = output.Replace(monthNameDay.Value, $" {monthNameDay.Groups[3].Value}-{month:00}-{monthNameDay.Groups[2].Value.PadLeft(2, '0')} ");
        }

        var date = YearMonthDayRegex().Match(output);
        if (date.Success)
        {
            return output[..date.Index].Replace('-', ' ')
                + output.Substring(date.Index, 10).Replace('.', '-')
                + output[(date.Index + 10)..].Replace('-', ' ');
        }

        var code = CodeRegex().Match(output);
        if (code.Success)
        {
            return output[..code.Index].Replace('-', ' ')
                + code.Groups[1].Value
                + output[(code.Index + code.Groups[1].Length)..].Replace('-', ' ');
        }

        return output.Replace('-', ' ');
    }

    /// <summary>
    /// Folds the same scene's records on several servers into one group, best group first. Within a
    /// group the fields come from the most preferred server among the records that reach the
    /// threshold; when none does, from the most confident record. A rejected record is never folded
    /// into another's group.
    /// </summary>
    public static IReadOnlyList<ResearchGroup> Group(
        IReadOnlyList<ScoredMatch> scored,
        Func<MetadataServerVideoMatchDto, int> precedenceOf,
        double threshold)
    {
        var groups = new List<ResearchGroup>();
        var taken = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var best in scored)
        {
            if (!taken.Add(KeyOf(best.Match)))
                continue;

            var members = new List<ScoredMatch> { best };
            if (!best.Rejected)
            {
                foreach (var other in scored)
                {
                    if (other.Rejected || taken.Contains(KeyOf(other.Match)))
                        continue;
                    if (best.SameSceneElsewhere.Any(same => string.Equals(KeyOf(same), KeyOf(other.Match), StringComparison.OrdinalIgnoreCase)))
                    {
                        taken.Add(KeyOf(other.Match));
                        members.Add(other);
                    }
                }
            }

            var eligible = best.Confidence >= threshold
                ? members.Where(member => member.Confidence >= threshold).ToList()
                : [best];
            var primary = eligible
                .OrderBy(member => precedenceOf(member.Match))
                .ThenByDescending(member => member.Confidence)
                .First();
            groups.Add(new ResearchGroup(
                primary,
                members.Where(member => !ReferenceEquals(member, primary)).OrderBy(member => precedenceOf(member.Match)).ToList()));
        }

        return groups;
    }

    /// <summary>
    /// The group's records in order of preference, whatever threshold they were grouped at: the first that
    /// reaches a threshold is the group's primary record there.
    /// </summary>
    public static List<MatchServerRecordDto> RecordsOf(ResearchGroup group, Func<MetadataServerVideoMatchDto, int> precedenceOf)
        => group.Others.Prepend(group.Primary)
            .OrderBy(member => precedenceOf(member.Match))
            .ThenByDescending(member => member.Confidence)
            .Select(member => new MatchServerRecordDto
            {
                Endpoint = member.Match.Endpoint,
                ServerName = member.Match.MetadataServerName,
                RemoteId = member.Match.Id,
                Confidence = member.Confidence,
            })
            .ToList();

    private static string KeyOf(MetadataServerVideoMatchDto match) => MatchScorer.CandidateKey(match.Endpoint, match.Id);

    /// <summary>The group's primary record, carrying where else the scene is held.</summary>
    public static MetadataServerVideoMatchDto ToDto(ResearchGroup group)
        => group.Primary.Match with
        {
            AlsoOn = group.Others.Count == 0
                ? null
                : group.Others
                    .Select(other => new MatchServerRecordDto
                    {
                        Endpoint = other.Match.Endpoint,
                        ServerName = other.Match.MetadataServerName,
                        RemoteId = other.Match.Id,
                        Confidence = other.Confidence,
                    })
                    .ToList(),
        };

    /// <summary>
    /// How a lower-precedence server's record of the same scene is merged in after the first one. It
    /// never replaces what is there: single values only fill fields still empty, the studio is taken
    /// only when the first record named none, and tags, performers and URLs are taken when the first
    /// record had none (fill-gaps) or added to (merge). A field the caller set to ignore stays ignored.
    /// </summary>
    public static MetadataServerVideoImportRequestDto BuildSecondaryImportConfig(
        MetadataServerVideoImportRequestDto importConfig,
        MetadataServerVideoMatchDto primary,
        string multipleServers)
    {
        var requested = importConfig.FieldStrategies;
        bool Ignored(string field) => requested != null && requested.TryGetValue(field, out var value)
            && value?.Trim().ToLowerInvariant() is "ignore" or "skip";

        var merge = multipleServers == IdentifyMultipleServerModes.Merge;
        var strategies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        foreach (var field in new[] { "title", "code", "details", "director", "date", "productionDate" })
            strategies[field] = Ignored(field) ? "ignore" : "merge";
        strategies["studio"] = Ignored("studio") || !string.IsNullOrWhiteSpace(primary.StudioName) ? "ignore" : "merge";
        strategies["tags"] = Ignored("tags") || (!merge && primary.TagNames.Count > 0) ? "ignore" : "merge";
        strategies["performers"] = Ignored("performers") || (!merge && primary.PerformerNames.Count > 0) ? "ignore" : "merge";
        strategies["urls"] = Ignored("urls") || (!merge && primary.Urls.Count > 0) ? "ignore" : "merge";

        // The review's hand edits and overrides belong to the record the person reviewed.
        return importConfig with
        {
            FieldStrategies = strategies,
            OverwriteExplicitCover = false,
            StudioOverride = null,
            PerformerOverrides = null,
            TagOverrides = null,
            AddedTagIds = null,
            RemovedTagIds = null,
            AddedPerformerIds = null,
            RemovedPerformerIds = null,
            Edits = null,
            SameSceneOn = null,
        };
    }

    /// <summary>
    /// Removes the links the applied record takes the place of and returns how many went. Only a link
    /// that still holds the id named is removed: the applied record's own server and the servers of
    /// <see cref="MetadataServerVideoImportRequestDto.SameSceneOn"/> hold the new scene by now.
    /// </summary>
    public static int RemoveReplacedLinks(Video video, MetadataServerVideoImportRequestDto request)
    {
        if (request.ReplacesLinks is not { Count: > 0 })
            return 0;

        bool SameServer(string first, string second) => string.Equals(first.TrimEnd('/'), second.TrimEnd('/'), StringComparison.OrdinalIgnoreCase);
        var stale = video.RemoteIds
            .Where(link => !SameServer(link.Endpoint, request.Endpoint)
                && request.SameSceneOn?.Any(other => SameServer(other.Endpoint, link.Endpoint)) != true
                && request.ReplacesLinks.Any(replaced => SameServer(replaced.Endpoint, link.Endpoint) && replaced.RemoteId == link.RemoteId))
            .ToList();
        foreach (var link in stale)
            video.RemoteIds.Remove(link);
        return stale.Count;
    }

    /// <summary>
    /// Adds the same scene's records on other servers to a video whose primary record is already
    /// applied and saved. Each server keeps its link whatever the mode; the mode decides whether its
    /// fields are used. Saves after each record. Stops at the first record that fails and reports it:
    /// the primary record stays applied.
    /// </summary>
    public static async Task<(List<string> Warnings, (string Source, string Message)? Failure)> ApplySecondariesAsync(
        Cove.Data.CoveContext db,
        MetadataServerService metadataServers,
        Video video,
        MetadataServerVideoMatchDto primary,
        IEnumerable<MatchServerRecordDto> others,
        MetadataServerVideoImportRequestDto importConfig,
        string multipleServers,
        ILogger logger,
        CancellationToken ct)
    {
        var warnings = new List<string>();
        foreach (var other in others)
        {
            if (string.Equals(other.Endpoint, primary.Endpoint, StringComparison.OrdinalIgnoreCase))
                continue;
            try
            {
                if (multipleServers == IdentifyMultipleServerModes.First)
                {
                    var existing = video.RemoteIds.FirstOrDefault(id => string.Equals(id.Endpoint, other.Endpoint, StringComparison.OrdinalIgnoreCase));
                    if (existing == null)
                        video.RemoteIds.Add(new VideoRemoteId { Endpoint = other.Endpoint, RemoteId = other.RemoteId, VideoId = video.Id });
                    else
                        existing.RemoteId = other.RemoteId;
                }
                else
                {
                    var filled = await metadataServers.MergeVideoWithWarningsAsync(
                        video, other.Endpoint, other.RemoteId, BuildSecondaryImportConfig(importConfig, primary, multipleServers), ct);
                    warnings.AddRange(filled.Warnings);
                }
                await db.SaveChangesAsync(ct);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                logger.LogWarning(ex, "Could not add {ServerName}'s record to video {VideoId}", other.ServerName, video.Id);
                db.ChangeTracker.Clear();
                metadataServers.ResetTrackedIdentityState();
                return (warnings, (other.ServerName, ex.Message));
            }
        }

        return (warnings, null);
    }
}
