using System.Linq.Expressions;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using Cove.Core.Entities;
using Microsoft.EntityFrameworkCore;
using NpgsqlTypes;

namespace Cove.Data.Repositories;

public static class FullTextSearchHelpers
{
    private const string SearchVectorProperty = "SearchVector";
    private const string SearchConfig = "simple";

    private static readonly MethodInfo EnumerableAnyMethod = typeof(Enumerable)
        .GetMethods(BindingFlags.Public | BindingFlags.Static)
        .First(m => m.Name == nameof(Enumerable.Any)
            && m.GetParameters().Length == 2);

    /// <summary>
    /// Augments a free-text search result with relational matches against applied tags and
    /// performers, returning the union (distinct) of the two. Tag matching is whole-word
    /// (including aliases) so that searching "1F" does not match a tag named "1F1M". Performer
    /// matching is substring (including aliases) to mirror video search behavior. Descriptions
    /// are intentionally not handled here because every entity already indexes its description
    /// field in its full-text <c>SearchVector</c>.
    /// </summary>
    /// <param name="textQuery">The full-text search result to extend.</param>
    /// <param name="baseQuery">The pre-text-search (already scoped/filtered) query to match against.</param>
    /// <param name="search">The raw search term.</param>
    /// <param name="tagSelectors">Selectors projecting an entity to its applied tags.</param>
    /// <param name="performerSelectors">Selectors projecting an entity to its applied performers.</param>
    public static IQueryable<T> ApplyRelationalMatches<T>(
        IQueryable<T> textQuery,
        IQueryable<T> baseQuery,
        string? search,
        Expression<Func<T, IEnumerable<Tag>>>[]? tagSelectors = null,
        Expression<Func<T, IEnumerable<Performer>>>[]? performerSelectors = null)
        where T : BaseEntity
    {
        if (SearchQuery.Parse(search) is not { } parsed)
            return textQuery;

        var tagMatches = TagMatches(parsed);
        var performerMatches = PerformerMatches(parsed);

        var entityParam = Expression.Parameter(typeof(T), "entity");
        Expression? body = null;

        foreach (var selector in tagSelectors ?? [])
            body = OrElse(body, BuildAnyMatch(selector, entityParam, tagMatches));

        foreach (var selector in performerSelectors ?? [])
            body = OrElse(body, BuildAnyMatch(selector, entityParam, performerMatches));

        if (body is null)
            return textQuery;

        var predicate = Expression.Lambda<Func<T, bool>>(body, entityParam);
        return UnionMatchesById(baseQuery, textQuery, baseQuery.Where(predicate));
    }

    /// <summary>
    /// Unions a file-path substring match into an existing free-text result so the main search box
    /// also finds file-backed entities by their file path (not just title). Paths are stored in
    /// forward-slash form, so the term's backslashes are normalized before matching. Substring
    /// matching is used rather than the full-text vector because PostgreSQL tokenizes paths into
    /// lexemes (e.g. "clip.mp4" -> "clip", "mp4") that don't reliably match a partial path the user
    /// types. Combines candidate IDs like <see cref="ApplyRelationalMatches"/>.
    /// </summary>
    public static IQueryable<T> ApplyFilePathMatch<T, TFile>(
        IQueryable<T> textQuery,
        IQueryable<T> baseQuery,
        string? search,
        Expression<Func<T, IEnumerable<TFile>>> filesSelector)
        where T : BaseEntity
        where TFile : BaseFileEntity
    {
        if (SearchQuery.Parse(search) is not { HasWords: true } parsed)
            return textQuery;

        // Every term and phrase must match the SAME file's path (all ANDed inside files.Any) rather than
        // being spread across different files of a multi-file entity.
        var fileMatches = On<TFile>(file => file.Path, PathMatches(parsed.Terms, parsed.Phrases));

        var entityParam = Expression.Parameter(typeof(T), "entity");
        var body = BuildAnyMatch(filesSelector, entityParam, fileMatches);
        var predicate = Expression.Lambda<Func<T, bool>>(body, entityParam);
        return UnionMatchesById(baseQuery, textQuery, baseQuery.Where(predicate));
    }

    /// <summary>
    /// Unions entities that have a name, alias or path containing the search into an existing free-text
    /// result. The text outside quotes must occur as it is written, and each quoted phrase as a phrase.
    /// </summary>
    /// <param name="collectionSelector">Selects the values of which one must match.</param>
    /// <param name="valueSelector">Optionally selects one more value that can match instead.</param>
    public static IQueryable<T> ApplyNameMatches<T>(
        IQueryable<T> textQuery,
        IQueryable<T> baseQuery,
        string? search,
        Expression<Func<T, IEnumerable<string>>> collectionSelector,
        Expression<Func<T, string>>? valueSelector = null)
        where T : BaseEntity
    {
        if (SearchQuery.Parse(search) is not { } parsed)
            return textQuery;

        var nameMatches = NameMatches(parsed);
        var entityParam = Expression.Parameter(typeof(T), "entity");
        var body = BuildAnyMatch(collectionSelector, entityParam, nameMatches);
        if (valueSelector is not null)
            body = Expression.OrElse(body, Replace(On(valueSelector, nameMatches), entityParam));
        return UnionMatchesById(baseQuery, textQuery, baseQuery.Where(Expression.Lambda<Func<T, bool>>(body, entityParam)));
    }

    /// <summary>A tag whose name or one alias holds the search as whole words.</summary>
    internal static Expression<Func<Tag, bool>> TagMatches(SearchQuery search)
        => NameOrAliasMatches<Tag, TagAlias>(tag => tag.Name, tag => tag.Aliases, alias => alias.Alias, WholeWordMatches(search));

    /// <summary>A performer whose name or one alias holds the search.</summary>
    internal static Expression<Func<Performer, bool>> PerformerMatches(SearchQuery search)
        => NameOrAliasMatches<Performer, PerformerAlias>(performer => performer.Name, performer => performer.Aliases, alias => alias.Alias, NameMatches(search));

    private static Expression<Func<T, bool>> NameOrAliasMatches<T, TAlias>(
        Expression<Func<T, string>> name,
        Expression<Func<T, IEnumerable<TAlias>>> aliases,
        Expression<Func<TAlias, string>> alias,
        Expression<Func<string, bool>> predicate)
    {
        var param = Expression.Parameter(typeof(T), "entity");
        return Expression.Lambda<Func<T, bool>>(
            Expression.OrElse(Replace(On(name, predicate), param), BuildAnyMatch(aliases, param, On(alias, predicate))), param);
    }

    internal static Expression<Func<string, bool>> NameMatches(SearchQuery search)
        => AllOf(search.UnquotedRuns.Select(run =>
        {
            var lower = run.ToLowerInvariant();
            return (Expression<Func<string, bool>>)(name => name.ToLower().Contains(lower));
        }).Concat(search.Phrases.Select(PhraseMatches)));

    private static Expression<Func<string, bool>> WholeWordMatches(SearchQuery search)
        => AllOf(search.UnquotedRuns.Select(run =>
        {
            var wordTerm = $" {run.ToLowerInvariant()} ";
            return (Expression<Func<string, bool>>)(name => (" " + name.ToLower() + " ").Contains(wordTerm));
        }).Concat(search.Phrases.Select(PhraseMatches)));

    /// <summary>
    /// A file path that contains every term, in any order, and every phrase. Terms are split on separators
    /// (whitespace, _, -, ., +, /, …), which makes separators interchangeable — the way Stash treats them —
    /// so "foo slut", "foo_slut", "foo-bar", etc. all match a file named "foo_bar_slut".
    /// </summary>
    internal static Expression<Func<string, bool>> PathMatches(IEnumerable<string> terms, IEnumerable<SearchPhrase> phrases)
    {
        // The plain substring checks on the words of a phrase are cheaper than its pattern and run first.
        var phraseList = phrases.ToArray();
        return AllOf(terms.Concat(phraseList.SelectMany(phrase => phrase.Words.Split(' '))).Distinct()
            .Select(term => (Expression<Func<string, bool>>)(path => path.ToLower().Contains(term)))
            .Concat(phraseList.Select(PhraseMatches)));
    }

    internal static Expression<Func<string, bool>> PhraseMatches(SearchPhrase phrase)
    {
        var pattern = phrase.Pattern;
        return value => Regex.IsMatch(value.ToLower(), pattern);
    }

    private static Expression<Func<string, bool>> AllOf(IEnumerable<Expression<Func<string, bool>>> predicates)
    {
        var param = Expression.Parameter(typeof(string), "value");
        return Expression.Lambda<Func<string, bool>>(
            predicates.Select(predicate => Replace(predicate, param)).Aggregate(Expression.AndAlso), param);
    }

    /// <summary>Applies a predicate to the value a selector reads from an entity.</summary>
    internal static Expression<Func<T, bool>> On<T, TValue>(Expression<Func<T, TValue>> selector, Expression<Func<TValue, bool>> predicate)
        => Expression.Lambda<Func<T, bool>>(Replace(predicate, selector.Body), selector.Parameters);

    internal static Expression<Func<T, bool>> On<T>(Expression<Func<T, string>> selector, Expression<Func<string, bool>> predicate)
        => On<T, string>(selector, predicate);

    private static Expression Replace<T, TResult>(Expression<Func<T, TResult>> lambda, Expression argument)
        => new ParameterReplacer(lambda.Parameters[0], argument).Visit(lambda.Body)!;

    /// <summary>
    /// Combines match queries by projecting only their entity IDs, then intersects those candidates
    /// with the original scoped query. The outer query preserves authorization and caller filters,
    /// while the narrow UNION ALL avoids DISTINCT sorting complete entity rows.
    /// </summary>
    public static IQueryable<T> UnionMatchesById<T>(IQueryable<T> baseQuery, params IQueryable<T>[] matchQueries)
        where T : BaseEntity
    {
        if (matchQueries.Length == 0)
            return baseQuery.Where(_ => false);

        var matchingIds = matchQueries[0].Select(entity => entity.Id);
        foreach (var matchQuery in matchQueries.Skip(1))
            matchingIds = matchingIds.Concat(matchQuery.Select(entity => entity.Id));

        return baseQuery.Where(entity => matchingIds.Contains(entity.Id));
    }

    private static readonly MethodInfo StringToLowerMethod =
        typeof(string).GetMethod(nameof(string.ToLower), Type.EmptyTypes)!;
    private static readonly MethodInfo StringContainsMethod =
        typeof(string).GetMethod(nameof(string.Contains), [typeof(string)])!;

    /// <summary>
    /// Splits free-text search input into lowercase alphanumeric tokens, treating every non-alphanumeric
    /// character (space, _, -, ., +, /, …) as a separator. Matches how <see cref="BuildTextQuery"/>
    /// tokenizes for full-text search, so file-path matching and title matching stay consistent.
    /// </summary>
    internal static List<string> TokenizeSearchTerms(string search)
    {
        var tokens = new List<string>();
        var token = new StringBuilder();

        void Flush()
        {
            if (token.Length == 0)
                return;
            var value = token.ToString();
            if (!tokens.Contains(value))
                tokens.Add(value);
            token.Clear();
        }

        foreach (var ch in search)
        {
            if (char.IsLetterOrDigit(ch))
                token.Append(char.ToLowerInvariant(ch));
            else
                Flush();
        }

        Flush();
        return tokens;
    }

    private static Expression OrElse(Expression? left, Expression right)
        => left is null ? right : Expression.OrElse(left, right);

    private static Expression BuildAnyMatch<T, TElement>(
        Expression<Func<T, IEnumerable<TElement>>> collectionSelector,
        ParameterExpression entityParam,
        Expression<Func<TElement, bool>> elementPredicate)
    {
        var collectionBody = new ParameterReplacer(collectionSelector.Parameters[0], entityParam)
            .Visit(collectionSelector.Body)!;
        var anyMethod = EnumerableAnyMethod.MakeGenericMethod(typeof(TElement));
        return Expression.Call(anyMethod, collectionBody, elementPredicate);
    }

    private sealed class ParameterReplacer(ParameterExpression from, Expression to) : ExpressionVisitor
    {
        protected override Expression VisitParameter(ParameterExpression node)
            => node == from ? to : base.VisitParameter(node);
    }

    public static bool IsActive(CoveContext db, string? search)
        => !string.IsNullOrWhiteSpace(search);

    public static IQueryable<T> Apply<T>(
        CoveContext db,
        IQueryable<T> query,
        string? search)
        where T : BaseEntity
    {
        var textQuery = BuildTextQuery(SearchQuery.Parse(search));
        if (textQuery is null)
            return query;

        return query.Where(entity => EF.Property<NpgsqlTsVector>(entity, SearchVectorProperty)
            .Matches(EF.Functions.ToTsQuery(SearchConfig, textQuery)));
    }

    public static bool ShouldOrderByRelevance(CoveContext db, string? search, string? explicitSort)
        => IsActive(db, search) && (string.IsNullOrWhiteSpace(explicitSort) || IsRelevanceSort(explicitSort));

    public static bool IsRelevanceSort(string? sort)
        => string.Equals(sort, "relevance", StringComparison.OrdinalIgnoreCase);

    /// <param name="tiePriority">Optionally puts the matching entities first among those with the same relevance.</param>
    public static IQueryable<T> OrderByRelevance<T>(
        CoveContext db,
        IQueryable<T> query,
        string? search,
        Expression<Func<T, bool>>? tiePriority = null)
        where T : BaseEntity
    {
        var textQuery = BuildTextQuery(SearchQuery.Parse(search));
        if (textQuery is null)
            return query;

        var ordered = query
            .OrderByDescending(entity => EF.Property<NpgsqlTsVector>(entity, SearchVectorProperty)
                .Rank(EF.Functions.ToTsQuery(SearchConfig, textQuery)));
        if (tiePriority is not null)
            ordered = ordered.ThenByDescending(tiePriority);

        return ordered
            .ThenByDescending(entity => entity.UpdatedAt)
            .ThenBy(entity => entity.Id);
    }

    public static IQueryable<T> OrderByExactThenRelevance<T>(
        CoveContext db,
        IQueryable<T> query,
        string? search,
        Expression<Func<T, string?>> titleSelector,
        IReadOnlyList<Expression<Func<T, string?>>>? phraseSelectors = null,
        IReadOnlyList<Expression<Func<T, bool>>>? candidatePriorities = null)
        where T : BaseEntity
    {
        if (SearchQuery.Parse(search) is not { } parsed)
            return query;

        var entityParam = Expression.Parameter(typeof(T), "entity");
        var title = new ParameterReplacer(titleSelector.Parameters[0], entityParam)
            .Visit(titleSelector.Body)!;
        var exactTitle = Expression.Lambda<Func<T, bool>>(
            Expression.AndAlso(
                Expression.NotEqual(title, Expression.Constant(null, typeof(string))),
                parsed.ExactTexts
                    .Select(text => (Expression)Expression.Equal(Expression.Call(title, StringToLowerMethod), Expression.Constant(text)))
                    .Aggregate(Expression.OrElse)),
            entityParam);

        IOrderedQueryable<T> ordered = query.OrderByDescending(exactTitle);

        if (phraseSelectors is { Count: > 0 })
        {
            Expression? exactPhraseBody = null;
            foreach (var selector in phraseSelectors)
            {
                var field = new ParameterReplacer(selector.Parameters[0], entityParam)
                    .Visit(selector.Body)!;
                var fieldContainsPhrase = Expression.AndAlso(
                    Expression.NotEqual(field, Expression.Constant(null, typeof(string))),
                    parsed.ExactTexts
                        .Select(text => (Expression)Expression.Call(
                            Expression.Call(field, StringToLowerMethod), StringContainsMethod, Expression.Constant(text)))
                        .Aggregate(Expression.OrElse));
                exactPhraseBody = OrElse(exactPhraseBody, fieldContainsPhrase);
            }

            ordered = ordered.ThenByDescending(
                Expression.Lambda<Func<T, bool>>(exactPhraseBody!, entityParam));
        }

        var textQuery = BuildTextQuery(parsed);
        if (textQuery is not null)
        {
            ordered = ordered.ThenByDescending(entity => EF.Property<NpgsqlTsVector>(entity, SearchVectorProperty)
                .Rank(EF.Functions.ToTsQuery(SearchConfig, textQuery)));
        }

        foreach (var priority in candidatePriorities ?? [])
        {
            if (textQuery is null)
            {
                ordered = ordered.ThenByDescending(priority);
                continue;
            }

            Expression<Func<T, bool>> unranked = entity => EF.Property<NpgsqlTsVector>(entity, SearchVectorProperty)
                .Rank(EF.Functions.ToTsQuery(SearchConfig, textQuery)) == 0;
            var body = new ParameterReplacer(priority.Parameters[0], unranked.Parameters[0]).Visit(priority.Body)!;
            ordered = ordered.ThenByDescending(Expression.Lambda<Func<T, bool>>(
                Expression.Condition(unranked.Body, body, Expression.Constant(false)), unranked.Parameters));
        }

        return ordered
            .ThenByDescending(entity => entity.UpdatedAt)
            .ThenBy(entity => entity.Id);
    }

    internal static Expression<Func<T, bool>> Or<T>(Expression<Func<T, bool>> first, Expression<Func<T, bool>> second)
        => Expression.Lambda<Func<T, bool>>(Expression.OrElse(first.Body, Replace(second, first.Parameters[0])), first.Parameters);

    internal static Expression<Func<T, bool>> And<T>(Expression<Func<T, bool>> first, Expression<Func<T, bool>> second)
        => Expression.Lambda<Func<T, bool>>(Expression.AndAlso(first.Body, Replace(second, first.Parameters[0])), first.Parameters);

    /// <summary>
    /// Builds a <c>to_tsquery</c> expression in which every part of the search must match. A word outside
    /// quotes matches the start of a word (e.g. "sa" matches "sapphix", "small ho" matches "small hole"),
    /// and a quoted phrase matches complete, adjacent words. Returns <c>null</c> when the search has no
    /// letters or digits.
    /// </summary>
    internal static string? BuildTextQuery(SearchQuery? search)
    {
        if (search is not { HasWords: true })
            return null;
        return string.Join(" & ", search.Terms.Select(term => PrefixQuery(term)).Concat(search.Phrases.Select(phrase => phrase.ToTsQuery())));
    }

    /// <summary>
    /// Matches the words that start with a term, optionally only in the fields with one weight. PostgreSQL reads
    /// a hyphen before a number as a minus sign and indexes "face-12345" as "face" and "-12345", so a number also
    /// matches with the hyphen. One or two digits match only a complete number that way, because a date
    /// often has a month or day that starts with them.
    /// </summary>
    internal static string PrefixQuery(string term, string weight = "")
    {
        if (!term.All(char.IsAsciiDigit))
            return $"{term}:*{weight}";
        var hyphenated = term.Length > 2 ? $":*{weight}" : weight.Length > 0 ? $":{weight}" : "";
        return $"({term}:*{weight} | '-{term}'{hyphenated})";
    }
}
