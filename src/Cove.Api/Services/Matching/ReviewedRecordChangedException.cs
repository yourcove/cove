using Cove.Core.DTOs;

namespace Cove.Api.Services.Matching;

/// <summary>
/// A metadata server's record no longer has the title, studio or date the reviewed Research result was stored
/// with. Only those are stored, so a change to anything else goes unnoticed here.
/// </summary>
public sealed class ReviewedRecordChangedException(string changes)
    : InvalidOperationException($"The record has changed on the server since Research found it: {changes}. Open it and review it before applying it.")
{
    public static void ThrowIfChanged(ReviewedResearchDto? reviewed, string endpoint, string remoteId, string? title, string? studioName, string? date)
    {
        var key = MatchScorer.CandidateKey(endpoint, remoteId);
        var seen = reviewed?.Records.FirstOrDefault(record => MatchScorer.CandidateKey(record.Endpoint, record.RemoteId) == key);
        if (seen == null)
            return;

        var changes = new List<string>();
        void Compare(string field, string? before, string? now)
        {
            var (was, isNow) = ((before ?? string.Empty).Trim(), (now ?? string.Empty).Trim());
            if (!string.Equals(was, isNow, StringComparison.Ordinal))
                changes.Add($"the {field} was {Quote(was)} and is now {Quote(isNow)}");
        }

        Compare("title", seen.Title, title);
        Compare("studio", seen.StudioName, studioName);
        Compare("date", seen.Date, date);
        if (changes.Count > 0)
            throw new ReviewedRecordChangedException(string.Join("; ", changes));
    }

    private static string Quote(string value) => value.Length == 0 ? "empty" : $"\"{value}\"";
}
