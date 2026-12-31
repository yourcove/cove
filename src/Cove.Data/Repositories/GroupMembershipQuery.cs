using System.Linq.Expressions;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Query;

namespace Cove.Data.Repositories;

/// <summary>
/// How one list's items belong to groups, for <see cref="GroupMembershipQuery"/>.
/// </summary>
/// <param name="EntityLabel">Plural name of the listed items, for error messages.</param>
/// <param name="FixedGroupIds">The groups whose stored items hold the listed item.</param>
/// <param name="MemberHostType">Which kind of dynamic-group item counts as the listed item, or one it is matched through.</param>
/// <param name="Lift">Turns the ids of <paramref name="MemberHostType"/> items in a group into a test on the listed item.</param>
/// <param name="FilterGroupHostIdsAsync">The ids a saved-filter group lists for this host, or null when saved-filter groups cannot filter it.</param>
internal sealed record GroupMembershipHost<T>(
    string EntityLabel,
    Func<CoveContext, Expression<Func<T, IEnumerable<int>>>> FixedGroupIds,
    AffinityHostType MemberHostType,
    Func<IQueryable<int>, Expression<Func<T, bool>>> Lift,
    Func<CoveContext, Group, CancellationToken, Task<IQueryable<int>?>>? FilterGroupHostIdsAsync);

/// <summary>
/// Applies a groups criterion. A static group matches its stored items. A dynamic group matches what its own page
/// lists: the current user's bookmarks or history, or its saved filter's results, as subqueries of the list query.
/// Items stored on a dynamic group by mistake never count.
/// </summary>
internal static class GroupMembershipQuery
{
    public static readonly GroupMembershipHost<Video> Videos = new(
        "videos",
        _ => video => video.GroupItems.Select(item => item.GroupId),
        AffinityHostType.Video,
        ids => video => ids.Any(id => id == video.Id),
        VideoIdsAsync);

    public static readonly GroupMembershipHost<Audio> Audios = new(
        "audio",
        db => audio => db.GroupItems
            .Where(item => item.HostType == "audio" && item.HostId == audio.Id && item.Kind == GroupItemKind.Audio)
            .Select(item => item.GroupId),
        AffinityHostType.Audio,
        ids => audio => ids.Any(id => id == audio.Id),
        null);

    public static readonly GroupMembershipHost<TextDocument> Texts = new(
        "texts",
        db => text => db.GroupItems
            .Where(item => item.HostType == "text" && item.HostId == text.Id && item.Kind == GroupItemKind.Text)
            .Select(item => item.GroupId),
        AffinityHostType.Text,
        ids => text => ids.Any(id => id == text.Id),
        null);

    /// <summary>A performer is in a group when one of their videos is.</summary>
    public static readonly GroupMembershipHost<Performer> Performers = new(
        "performers",
        _ => performer => performer.VideoPerformers.SelectMany(link => link.Video!.GroupItems.Select(item => item.GroupId)),
        AffinityHostType.Video,
        ids => performer => performer.VideoPerformers.Any(link => ids.Any(id => id == link.VideoId)),
        VideoIdsAsync);

    public static async Task<IQueryable<T>> ApplyAsync<T>(
        CoveContext db,
        IQueryable<T> query,
        MultiIdCriterion? criterion,
        GroupMembershipHost<T> host,
        CancellationToken ct)
    {
        if (criterion == null)
            return query;

        if (criterion.Modifier is CriterionModifier.IsNull or CriterionModifier.NotNull)
        {
            // "In any group" means a stored item of a static group; a stray item on a dynamic group is not one.
            var staticGroupIds = db.Groups.Where(group => group.Kind == GroupKind.Static).Select(group => group.Id);
            return MultiIdCriterionQueryHelper.Apply(query, criterion, Restrict(host.FixedGroupIds(db), staticGroupIds));
        }

        var values = Positive(criterion.Value);
        var excludes = Positive(criterion.Excludes);
        var required = Positive(criterion.RequiredIds);
        var referenced = values.Concat(excludes).Concat(required).Distinct().ToArray();
        if (referenced.Length == 0)
            return query;

        var fixedGroupIds = host.FixedGroupIds(db);
        // Classified past read authorization, so a dynamic group the user cannot read is never taken for a static one
        // and matched by stray stored items; it then matches nothing.
        var dynamicIds = await db.Groups.IgnoreQueryFilters().AsNoTracking()
            .Where(group => referenced.Contains(group.Id) && group.Kind == GroupKind.Dynamic)
            .Select(group => group.Id)
            .ToListAsync(ct);
        // Only static groups: the stored items are the whole answer, so the query stays what it always was.
        if (dynamicIds.Count == 0)
            return MultiIdCriterionQueryHelper.Apply(query, criterion, fixedGroupIds);

        var dynamicGroups = await db.Groups.AsNoTracking()
            .Where(group => dynamicIds.Contains(group.Id))
            .ToDictionaryAsync(group => group.Id, ct);

        var parameter = Expression.Parameter(typeof(T), "item");
        var members = new Dictionary<int, Expression>();
        foreach (var id in referenced)
        {
            Expression<Func<T, bool>> member = dynamicGroups.TryGetValue(id, out var group)
                ? await DynamicMemberAsync(db, group, host, ct)
                : dynamicIds.Contains(id)
                    ? _ => false
                    : FixedMember(fixedGroupIds, id);
            members[id] = ReplacingExpressionVisitor.Replace(member.Parameters[0], parameter, member.Body);
        }

        Expression? body = null;
        if (values.Length > 0)
        {
            var any = Combine(values.Select(id => members[id]), Expression.OrElse);
            var all = Combine(values.Select(id => members[id]), Expression.AndAlso);
            body = criterion.Modifier switch
            {
                CriterionModifier.Excludes => Expression.Not(any),
                CriterionModifier.IncludesAll => all,
                CriterionModifier.ExcludesAll => Expression.Not(all),
                _ => any,
            };
        }
        if (excludes.Length > 0)
            body = And(body, Expression.Not(Combine(excludes.Select(id => members[id]), Expression.OrElse)));
        if (required.Length > 0)
            body = And(body, Combine(required.Select(id => members[id]), Expression.AndAlso));

        return body == null ? query : query.Where(Expression.Lambda<Func<T, bool>>(body, parameter));
    }

    private static async Task<Expression<Func<T, bool>>> DynamicMemberAsync<T>(CoveContext db, Group group, GroupMembershipHost<T> host, CancellationToken ct)
    {
        // The group pages resolve nothing without a signed-in user, so neither does the filter.
        if (EngagementQueryHelpers.CurrentUserId(db) is not int userId)
            return _ => false;

        if (string.Equals(group.QuerySourceKey, DynamicGroupSourceQueries.FilterSourceKey, StringComparison.OrdinalIgnoreCase))
        {
            if (host.FilterGroupHostIdsAsync == null)
                throw new FilterCriterionException($"Filter groups such as \"{group.Name}\" can't filter {host.EntityLabel} yet.");
            var ids = await host.FilterGroupHostIdsAsync(db, group, ct);
            return ids == null ? _ => false : host.Lift(ids);
        }

        var builtIn = DynamicGroupSourceQueries.BuiltInHostIds(db, group.QuerySourceKey, userId, host.MemberHostType);
        // A source this build does not know lists nothing on the group's page either.
        return builtIn == null ? _ => false : host.Lift(builtIn);
    }

    private static async Task<IQueryable<int>?> VideoIdsAsync(CoveContext db, Group group, CancellationToken ct)
    {
        var config = FilterGroupDefinition.GetEntityConfigs(group.QueryJson, group.AllowedHostTypes)
            .FirstOrDefault(entity => entity.EntityType == "video");
        if (config == null)
            return null;

        using var expansion = FilterGroupExpansion.Enter(group.Id, group.Name);
        // Its own repository: the search plan a repository caches belongs to the outer list's search text.
        var videos = await new VideoRepository(db).BuildFilteredQueryAsync(
            FilterGroupDefinition.DeserializeFilter<VideoFilter>(config.ObjectFilter) ?? new VideoFilter(),
            new FindFilter { Q = config.FindFilter?.Q },
            allowReadScopeOptimization: false,
            ct: ct,
            expression: FilterGroupDefinition.DeserializeExpression<VideoFilter>(config.ObjectFilter));
        return videos.Select(video => video.Id);
    }

    private static Expression<Func<T, bool>> FixedMember<T>(Expression<Func<T, IEnumerable<int>>> fixedGroupIds, int groupId)
    {
        var groupIdParameter = Expression.Parameter(typeof(int), "groupId");
        var any = Expression.Call(
            typeof(Enumerable),
            nameof(Enumerable.Any),
            [typeof(int)],
            fixedGroupIds.Body,
            Expression.Lambda<Func<int, bool>>(Expression.Equal(groupIdParameter, Expression.Constant(groupId)), groupIdParameter));
        return Expression.Lambda<Func<T, bool>>(any, fixedGroupIds.Parameters);
    }

    private static Expression<Func<T, IEnumerable<int>>> Restrict<T>(Expression<Func<T, IEnumerable<int>>> groupIds, IQueryable<int> allowed)
    {
        Expression<Func<IEnumerable<int>, IEnumerable<int>>> restrict = ids => ids.Where(id => allowed.Contains(id));
        return Expression.Lambda<Func<T, IEnumerable<int>>>(
            ReplacingExpressionVisitor.Replace(restrict.Parameters[0], groupIds.Body, restrict.Body),
            groupIds.Parameters);
    }

    private static int[] Positive(IEnumerable<int>? ids)
        => ids?.Where(id => id > 0).Distinct().ToArray() ?? [];

    private static Expression Combine(IEnumerable<Expression> parts, Func<Expression, Expression, BinaryExpression> combine)
        => parts.Aggregate((left, right) => combine(left, right));

    private static Expression And(Expression? left, Expression right)
        => left == null ? right : Expression.AndAlso(left, right);
}
