using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization;
using Cove.Core.Entities;
using Cove.Core.Interfaces;

namespace Cove.Data.Repositories;

/// <summary>One entity type a saved-filter group lists, with the filter it lists them by.</summary>
public sealed record FilterGroupEntityConfig(string EntityType, FindFilter? FindFilter, JsonElement? ObjectFilter);

/// <summary>
/// Reads a saved-filter group's <see cref="Group.QueryJson"/>. The group's page and a list filter on the group
/// both read it here, so they agree on which filter the group stands for.
/// </summary>
public static class FilterGroupDefinition
{
    public static readonly IReadOnlyList<string> SupportedEntityTypes = ["video", "image", "audio", "text", "segment"];

    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        Converters = { new CriterionModifierJsonConverter(), new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    public static IReadOnlyList<FilterGroupEntityConfig> GetEntityConfigs(string? queryJson, IReadOnlyCollection<string> groupAllowedHostTypes)
    {
        var query = ParseQuery(queryJson);
        var rawEntityTypes = query.EntityTypes?.Count > 0
            ? query.EntityTypes
            : [query.EntityType ?? "video"];
        IReadOnlyCollection<string> allowedHostTypes = groupAllowedHostTypes.Count > 0
            ? groupAllowedHostTypes
            : SupportedEntityTypes.ToList();

        return rawEntityTypes
            .Select(NormalizeEntityType)
            .Where(entityType => SupportedEntityTypes.Contains(entityType))
            .Where(entityType => allowedHostTypes.Contains(entityType, StringComparer.OrdinalIgnoreCase))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(entityType => new FilterGroupEntityConfig(entityType, GetFindFilter(query, entityType), GetObjectFilter(query, entityType)))
            .ToList();
    }

    // Criteria that read the current user's own activity, or that may do so indirectly: another group can be
    // personal, and an extension decides itself what its criteria read.
    private static readonly HashSet<string> UserDependentCriteria = new(StringComparer.OrdinalIgnoreCase)
    {
        nameof(VideoFilter.Rating),
        nameof(VideoFilter.RatingCriterion),
        nameof(VideoFilter.LastRatedAtCriterion),
        nameof(PerformerFilter.Favorite),
        nameof(VideoFilter.FavoriteCriterion),
        nameof(VideoFilter.PerformerFavoriteCriterion),
        nameof(VideoFilter.SaveForLaterCriterion),
        nameof(VideoFilter.LikeCounterCriterion),
        nameof(VideoFilter.LikedAtCriterion),
        nameof(GalleryFilter.LastLikedAtCriterion),
        nameof(VideoFilter.PlayCountCriterion),
        nameof(VideoFilter.PlayDurationCriterion),
        nameof(VideoFilter.LastPlayedAtCriterion),
        nameof(VideoFilter.ResumeTimeCriterion),
        nameof(TextDocumentFilter.LastReadAtCriterion),
        nameof(VideoFilter.GroupId),
        nameof(VideoFilter.GroupsCriterion),
        nameof(VideoFilter.ExtensionCriteria),
    };

    /// <summary>
    /// Whether the filter can match different items for different users, at any depth: in related filters and
    /// filter expressions too. Read restrictions are separate; see <see cref="CoveContext.SharesGroupItemCounts"/>.
    /// </summary>
    public static bool DependsOnUser(string? queryJson)
    {
        if (string.IsNullOrWhiteSpace(queryJson))
            return false;

        try
        {
            using var document = JsonDocument.Parse(queryJson);
            return UsesUserDependentCriterion(document.RootElement);
        }
        catch (JsonException)
        {
            return true;
        }
    }

    private static bool UsesUserDependentCriterion(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject().Any(property =>
            property.Value.ValueKind != JsonValueKind.Null
            && (UserDependentCriteria.Contains(property.Name) || UsesUserDependentCriterion(property.Value))),
        JsonValueKind.Array => element.EnumerateArray().Any(UsesUserDependentCriterion),
        _ => false,
    };

    public static string NormalizeEntityType(string? entityType)
    {
        var normalized = string.IsNullOrWhiteSpace(entityType) ? "video" : entityType.Trim().ToLowerInvariant();
        return normalized.EndsWith('s') ? normalized[..^1] : normalized;
    }

    public static TFilter? DeserializeFilter<TFilter>(JsonElement? objectFilter)
    {
        if (!objectFilter.HasValue || objectFilter.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
            return default;

        try
        {
            return objectFilter.Value.Deserialize<TFilter>(JsonOptions);
        }
        catch (JsonException)
        {
            return default;
        }
    }

    public static FilterExpression<TFilter>? DeserializeExpression<TFilter>(JsonElement? objectFilter) where TFilter : class
    {
        if (!objectFilter.HasValue || objectFilter.Value.ValueKind != JsonValueKind.Object
            || !objectFilter.Value.TryGetProperty("_filterExpression", out var expression))
            return null;
        try
        {
            var result = expression.Deserialize<FilterExpression<TFilter>>(JsonOptions);
            if (!FilterExpressionQuery.TryValidate(result, out var error))
                throw new InvalidOperationException($"Invalid saved filter expression: {error}");
            return result;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static FilterGroupQuery ParseQuery(string? queryJson)
    {
        if (string.IsNullOrWhiteSpace(queryJson))
            return new FilterGroupQuery();

        try
        {
            return JsonSerializer.Deserialize<FilterGroupQuery>(queryJson, JsonOptions) ?? new FilterGroupQuery();
        }
        catch (JsonException)
        {
            return new FilterGroupQuery();
        }
    }

    private static FindFilter? GetFindFilter(FilterGroupQuery query, string entityType)
    {
        if (query.FindFilters != null)
        {
            if (query.FindFilters.TryGetValue(entityType, out var findFilter))
                return findFilter;
            if (query.FindFilters.TryGetValue($"{entityType}s", out findFilter))
                return findFilter;
        }

        return query.FindFilter;
    }

    private static JsonElement? GetObjectFilter(FilterGroupQuery query, string entityType)
    {
        if (query.ObjectFilters != null)
        {
            if (query.ObjectFilters.TryGetValue(entityType, out var objectFilter))
                return objectFilter;
            if (query.ObjectFilters.TryGetValue($"{entityType}s", out objectFilter))
                return objectFilter;
        }

        return string.Equals(NormalizeEntityType(query.EntityType), entityType, StringComparison.OrdinalIgnoreCase)
            ? query.ObjectFilter
            : null;
    }

    private sealed class FilterGroupQuery
    {
        public string? EntityType { get; set; }
        public List<string>? EntityTypes { get; set; }
        public FindFilter? FindFilter { get; set; }
        public Dictionary<string, FindFilter>? FindFilters { get; set; }
        public JsonElement? ObjectFilter { get; set; }
        public Dictionary<string, JsonElement>? ObjectFilters { get; set; }
    }

    private sealed class CriterionModifierJsonConverter : JsonConverter<CriterionModifier>
    {
        public override CriterionModifier Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType == JsonTokenType.String && TryParse(reader.GetString(), out var modifier))
                return modifier;

            if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out var numeric) && Enum.IsDefined(typeof(CriterionModifier), numeric))
                return (CriterionModifier)numeric;

            throw new JsonException($"Invalid criterion modifier token '{reader.TokenType}'.");
        }

        public override void Write(Utf8JsonWriter writer, CriterionModifier value, JsonSerializerOptions options)
            => writer.WriteStringValue(JsonNamingPolicy.CamelCase.ConvertName(value.ToString()));

        private static bool TryParse(string? value, out CriterionModifier modifier)
        {
            modifier = default;
            if (string.IsNullOrWhiteSpace(value))
                return false;

            var normalized = Normalize(value);
            foreach (var name in Enum.GetNames<CriterionModifier>())
            {
                if (!string.Equals(Normalize(name), normalized, StringComparison.OrdinalIgnoreCase))
                    continue;

                modifier = Enum.Parse<CriterionModifier>(name);
                return true;
            }

            return false;
        }

        private static string Normalize(string value)
            => new(value.Where(char.IsLetterOrDigit).ToArray());
    }
}

/// <summary>
/// Tracks the saved-filter groups being expanded on this call path. A saved filter may filter by other groups, so
/// a group whose filter reaches itself, directly or through other groups, would expand forever; that is rejected
/// as a <see cref="FilterCriterionException"/> wherever it happens, on the group's page or in a list filter.
/// </summary>
public static class FilterGroupExpansion
{
    private static readonly AsyncLocal<ImmutableStack<int>?> Expanding = new();

    public static IDisposable Enter(int groupId, string groupName)
    {
        var current = Expanding.Value ?? ImmutableStack<int>.Empty;
        if (current.Contains(groupId))
            throw new FilterCriterionException($"The filter group \"{groupName}\" filters by itself, directly or through other groups.");

        Expanding.Value = current.Push(groupId);
        return new Scope(current);
    }

    private sealed class Scope(ImmutableStack<int> previous) : IDisposable
    {
        public void Dispose() => Expanding.Value = previous;
    }
}
