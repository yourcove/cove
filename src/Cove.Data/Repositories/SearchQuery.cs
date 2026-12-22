using System.Text;

namespace Cove.Data.Repositories;

/// <summary>
/// A free-text search split into its double-quoted phrases and the text outside them. A quote without a
/// partner is not a phrase, so a search still matches word by word while a phrase is being typed. A search
/// without a phrase keeps its text exactly as entered.
/// </summary>
internal sealed record SearchQuery
{
    /// <summary>The whole search, without the quotes when they mark a phrase.</summary>
    public required string Text { get; init; }

    /// <summary>
    /// The lowercase values that equal this search: a title can be the text of a phrase, or contain the
    /// quotes itself.
    /// </summary>
    public required IReadOnlyList<string> ExactTexts { get; init; }

    /// <summary>The stretches of text outside the phrases, which a related name contains as they are written.</summary>
    public required IReadOnlyList<string> UnquotedRuns { get; init; }

    /// <summary>The distinct lowercase words outside the phrases, which match separately.</summary>
    public required IReadOnlyList<string> Terms { get; init; }

    public required IReadOnlyList<SearchPhrase> Phrases { get; init; }

    /// <summary>False when the search holds only punctuation, which does not narrow a text or path search.</summary>
    public bool HasWords => Terms.Count > 0 || Phrases.Count > 0;

    public static SearchQuery? Parse(string? search)
    {
        if (string.IsNullOrWhiteSpace(search))
            return null;

        // Mobile keyboards replace straight quotes with curly ones.
        var parts = search.Replace('“', '"').Replace('”', '"').Split('"');
        var phrases = new List<SearchPhrase>();
        var runs = new List<string>();
        for (var index = 0; index < parts.Length; index++)
        {
            var words = NormalizeWords(parts[index]);
            if (words.Length == 0)
                continue;
            var isClosedQuote = index % 2 == 1 && index < parts.Length - 1;
            if (isClosedQuote)
                phrases.Add(new SearchPhrase(parts[index].Trim(), words));
            else
                runs.Add(parts[index].Trim());
        }

        if (phrases.Count == 0)
        {
            var text = search.Trim();
            return new SearchQuery { Text = text, ExactTexts = [text.ToLowerInvariant()], UnquotedRuns = [text], Terms = FullTextSearchHelpers.TokenizeSearchTerms(text), Phrases = [] };
        }

        var unquoted = string.Join(' ', parts.Select(part => part.Trim()).Where(part => part.Length > 0));
        return new SearchQuery
        {
            Text = unquoted,
            ExactTexts = [unquoted.ToLowerInvariant(), search.Trim().ToLowerInvariant()],
            UnquotedRuns = runs,
            Terms = FullTextSearchHelpers.TokenizeSearchTerms(string.Join(' ', runs)),
            Phrases = phrases.Distinct().ToArray(),
        };
    }

    /// <summary>Lowercases the letters and digits of a value and puts one space between its words.</summary>
    internal static string NormalizeWords(string value)
        => string.Join(' ', new string(value.Select(c => char.IsLetterOrDigit(c) ? char.ToLowerInvariant(c) : ' ').ToArray())
            .Split(' ', StringSplitOptions.RemoveEmptyEntries));
}

/// <summary>Words that must occur complete, in order and adjacent inside one value.</summary>
/// <param name="Typed">The phrase as entered, with its punctuation.</param>
/// <param name="Words">The lowercase words of the phrase, separated by single spaces.</param>
internal sealed record SearchPhrase(string Typed, string Words)
{
    // The characters that separate words, as NormalizeWords sees them. PostgreSQL's own \W depends on the
    // locale of the database: in the C locale of the managed server it includes every accented letter.
    private static readonly string Separators = BuildSeparators();

    /// <summary>
    /// A regular expression that finds the phrase in a lowercase name or path, where any punctuation can
    /// separate the words. The words hold only letters and digits, so they need no escaping.
    /// </summary>
    public string Pattern => $"(?:^|{Separators}){Words.Replace(" ", Separators + "+")}(?:$|{Separators})";

    /// <summary>
    /// The phrase as a <c>to_tsquery</c> operand. Each search vector joins its fields into one document, so
    /// every alternative stays within one weight: otherwise the last word of a title and the first word of
    /// the details would count as adjacent. PostgreSQL indexes a hyphenated word or a value such as "vol.2"
    /// as a unit of its own, which only the phrase as entered matches; the plain words match the rest. In
    /// the C locale a word with a curly apostrophe is also one unit, so a straight one is tried as both.
    /// </summary>
    public string ToTsQuery(string weights = "ABCD")
        => "(" + string.Join(" | ", weights.SelectMany(weight => new[] { Quote(Typed), Quote(Typed.Replace('\'', '’')), Quote(Words) }.Distinct()
            .Select(text => $"{text}:{weight}"))) + ")";

    private static string Quote(string text)
        => "'" + new string(text.Select(c => char.IsControl(c) ? ' ' : c).ToArray())
            .Replace(@"\", @"\\").Replace("'", "''") + "'";

    private static string BuildSeparators()
    {
        var builder = new StringBuilder("[");
        for (var code = 1; code <= char.MaxValue; code++)
        {
            if (!IsSeparator(code))
                continue;
            var first = code;
            while (code < char.MaxValue && IsSeparator(code + 1))
                code++;
            builder.Append($@"\u{first:x4}-\u{code:x4}");
        }
        return builder.Append(@"\U00010000-\U0010ffff]").ToString();

        static bool IsSeparator(int code) => !char.IsLetterOrDigit((char)code) && !char.IsSurrogate((char)code);
    }
}
