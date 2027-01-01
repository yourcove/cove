using System.Text.RegularExpressions;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Microsoft.EntityFrameworkCore;
using Pgvector.EntityFrameworkCore;

namespace Cove.Tests;

public class CompoundSortQueryShapeTests
{
    [Fact]
    public void CompoundEngagementSortJoinsEachUserScopedTableOnce()
    {
        using var context = CreatePostgresContext();
        var compound = CompoundSortQuery<Video>.Create(
            context,
            context.Videos.IgnoreQueryFilters(),
            userId: 42,
            AffinityHostType.Video,
            RatingHostType.Video,
            includeAffinity: true,
            includeRating: true);
        compound.AppendRating(descending: true);
        compound.AppendAffinityInt(nameof(UserEntityAffinity.ViewCount), descending: true);

        var sql = compound.Finish(video => video.Id, descending: true).Take(25).Select(video => video.Id).ToQueryString();

        Assert.Equal(1, CountOccurrences(sql, "user_entity_affinities"));
        Assert.Equal(1, CountOccurrences(sql, "ratings"));
        Assert.DoesNotContain("(SELECT", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void CompoundMetadataSortDoesNotJoinEngagementTables()
    {
        using var context = CreatePostgresContext();
        var compound = CompoundSortQuery<Video>.Create(
            context,
            context.Videos.IgnoreQueryFilters(),
            userId: 42,
            AffinityHostType.Video,
            RatingHostType.Video,
            includeAffinity: false,
            includeRating: false);
        compound.Append(video => video.UpdatedAt, descending: true);
        compound.Append(video => video.Title, descending: false);

        var sql = compound.Finish(video => video.Id, descending: true).Take(25).Select(video => video.Id).ToQueryString();

        Assert.DoesNotContain("user_entity_affinities", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("ratings", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("like_counter")]
    [InlineData("last_like_at")]
    public void GalleryAggregateCompoundSortTranslatesForPostgres(string key)
    {
        using var context = CreatePostgresContext();
        var repository = new GalleryRepository(context);
        var registry = repository.CreateGalleryMultiSortRegistry(currentUserId: 42);
        var compound = CompoundSortQuery<Gallery>.Create(
            context,
            context.Galleries.IgnoreQueryFilters(),
            userId: 42,
            affinityHostType: null,
            RatingHostType.Gallery,
            includeAffinity: false,
            includeRating: false);
        registry.Apply(compound,
        [
            new SortClause(key, Cove.Core.Enums.SortDirection.Desc),
            new SortClause("date", Cove.Core.Enums.SortDirection.Desc),
        ]);

        var sql = compound.Finish(gallery => gallery.Id, descending: true).Take(25).Select(gallery => gallery.Id).ToQueryString();

        Assert.Contains("ORDER BY", sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains(key == "like_counter" ? "user_entity_affinities" : "interactions", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void JsonCustomFieldPathFilterAndSortTranslateForPostgres(bool descending)
    {
        using var context = CreatePostgresContext();
        var criterion = new CustomFieldCriterion
        {
            Key = "structured_metadata",
            JsonPath = "/profile/score",
            Type = CustomFieldTypes.Number,
            Modifier = CriterionModifier.GreaterThan,
            Value = "15",
        };

        var filterSql = context.Videos
            .IgnoreQueryFilters()
            .ApplyCustomFieldCriterion(context, CustomFieldEntityTypes.Video, criterion)
            .Select(video => video.Id)
            .ToQueryString();
        var sortSql = context.Videos
            .IgnoreQueryFilters()
            .ApplyCustomFieldSort(context, CustomFieldEntityTypes.Video, "custom-json:number:structured_metadata:%2Fprofile%2Fscore", desc: descending)
            .Select(video => video.Id)
            .ToQueryString();

        Assert.Contains("custom_field_json_paths", filterSql, StringComparison.Ordinal);
        Assert.Contains("\"Filterable\"", filterSql, StringComparison.Ordinal);
        Assert.Contains("public.cove_json_pointer_number", filterSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("'/profile/score'", filterSql, StringComparison.Ordinal);
        Assert.Contains("\"JsonValue\" IS NOT NULL", filterSql, StringComparison.Ordinal);
        Assert.Contains("ORDER BY", sortSql, StringComparison.OrdinalIgnoreCase);
        Assert.Matches(", [a-z][a-z0-9]*\\.\"Id\"" + (descending ? " DESC" : "") + "\\s*$", sortSql);
        Assert.Contains("LEFT JOIN", sortSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("\"Sortable\"", sortSql, StringComparison.Ordinal);
        Assert.Contains("public.cove_json_pointer_number", sortSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("'/profile/score'", sortSql, StringComparison.Ordinal);
        Assert.Contains("\"JsonValue\" IS NOT NULL", sortSql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(CriterionModifier.NotNull, "EXISTS")]
    [InlineData(CriterionModifier.IsNull, "NOT EXISTS")]
    public void JsonCustomFieldPresenceFilterUsesRowExistenceWithoutJsonExtraction(
        CriterionModifier modifier,
        string expectedOperator)
    {
        using var context = CreatePostgresContext();
        var sql = context.Videos
            .IgnoreQueryFilters()
            .ApplyCustomFieldCriterion(context, CustomFieldEntityTypes.Video, new CustomFieldCriterion
            {
                Key = "structured_metadata",
                Type = CustomFieldTypes.Json,
                Modifier = modifier,
            })
            .Select(video => video.Id)
            .ToQueryString();

        Assert.Contains(expectedOperator, sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("custom_field_values", sql, StringComparison.Ordinal);
        Assert.Contains("custom_field_definitions", sql, StringComparison.Ordinal);
        Assert.Contains("\"EntityId\"", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("custom_field_json_paths", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("cove_json_pointer", sql, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(CriterionModifier.NotNull, "EXISTS")]
    [InlineData(CriterionModifier.IsNull, "NOT EXISTS")]
    public void LongTextCustomFieldPresenceFilterUsesRowExistenceWithoutReadingContents(
        CriterionModifier modifier,
        string expectedOperator)
    {
        using var context = CreatePostgresContext();
        var sql = context.Videos
            .IgnoreQueryFilters()
            .ApplyCustomFieldCriterion(context, CustomFieldEntityTypes.Video, new CustomFieldCriterion
            {
                Key = "notes",
                Type = CustomFieldTypes.LongText,
                Modifier = modifier,
            })
            .Select(video => video.Id)
            .ToQueryString();

        Assert.Contains(expectedOperator, sql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("custom_field_values", sql, StringComparison.Ordinal);
        Assert.Contains("custom_field_definitions", sql, StringComparison.Ordinal);
        Assert.Contains("\"EntityId\"", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("LongTextValue", sql, StringComparison.Ordinal);
    }

    [Fact]
    public void JsonTextCustomFieldFilterUsesBoundedIndexKeyWhileSortUsesFullText()
    {
        using var context = CreatePostgresContext();
        var criterion = new CustomFieldCriterion
        {
            Key = "structured_metadata",
            JsonPath = "/profile/name",
            Type = CustomFieldTypes.Text,
            Modifier = CriterionModifier.Equals,
            Value = new string('x', CustomFieldJsonDbFunctions.TextIndexKeyByteLength + 100),
        };

        var filterSql = context.Videos
            .IgnoreQueryFilters()
            .ApplyCustomFieldCriterion(context, CustomFieldEntityTypes.Video, criterion)
            .Select(video => video.Id)
            .ToQueryString();
        var sortSql = context.Videos
            .IgnoreQueryFilters()
            .ApplyCustomFieldSort(context, CustomFieldEntityTypes.Video, "custom-json:text:structured_metadata:%2Fprofile%2Fname", desc: false)
            .Select(video => video.Id)
            .ToQueryString();

        Assert.Contains("public.cove_json_pointer_text_index_key", filterSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("public.cove_json_pointer_text", filterSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("'/profile/name'", filterSql, StringComparison.Ordinal);
        Assert.Contains(" = ", filterSql, StringComparison.Ordinal);
        Assert.DoesNotContain("public.cove_json_pointer_text_index_key", sortSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("public.cove_json_pointer_text", sortSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("ORDER BY", sortSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("LEFT JOIN", sortSql, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("'/profile/name'", sortSql, StringComparison.Ordinal);
    }

    // Single and compound video sorts order dates and titles the same way. Dates order by the key the
    // undated-first expression indexes in the AddVideoProductionDate migration cover, so undated videos count
    // as the oldest; titles keep the natural-collated order IX_videos_Title_natural serves, without a null flag.
    [Theory]
    [InlineData("date", false, "COALESCE(v.\"Date\", DATE '-infinity')")]
    [InlineData("date", true, "COALESCE(v.\"Date\", DATE '-infinity') DESC")]
    [InlineData("production_date", false, "COALESCE(v.\"ProductionDate\", DATE '-infinity')")]
    [InlineData("production_date", true, "COALESCE(v.\"ProductionDate\", DATE '-infinity') DESC")]
    [InlineData("title", false, "v.\"Title\" COLLATE cove_natural")]
    [InlineData("title", true, "v.\"Title\" COLLATE cove_natural DESC")]
    public void VideoDateAndTitleSorts_OrderSingleAndCompoundSortsAlike(string key, bool descending, string expectedPrefix)
    {
        using var context = CreatePostgresContext();
        var repository = new VideoRepository(context);
        var direction = descending ? Cove.Core.Enums.SortDirection.Desc : Cove.Core.Enums.SortDirection.Asc;
        var videos = context.Videos.IgnoreQueryFilters();

        var single = Collapse(repository.ApplySorting(videos, key, descending).Select(video => video.Id).ToQueryString());
        var compound = Collapse(repository.ApplyMultiSorting(videos,
            [new SortClause(key, direction), new SortClause("updated_at", direction)],
            VideoRepository.CreateMultiSortRegistry()).Select(video => video.Id).ToQueryString());

        Assert.EndsWith("ORDER BY " + expectedPrefix + ", v.\"Id\"" + (descending ? " DESC" : ""), single, StringComparison.Ordinal);
        Assert.Contains("ORDER BY " + expectedPrefix + ", ", compound, StringComparison.Ordinal);
    }

    // Performer ages translate on PostgreSQL and count from the production date before the release date in
    // the video-level filter, the related-performer filter, and the sort.
    [Fact]
    public void VideoPerformerAges_TranslateForPostgresFromProductionDateThenReleaseDate()
    {
        using var context = CreatePostgresContext();
        var comparison = VideoPerformerAge.Comparison(new IntCriterion { Modifier = CriterionModifier.Between, Value = 18, Value2 = 25 })!;

        var videoFilter = VideoPerformerAge.WhereAnyPerformer(context.Videos.IgnoreQueryFilters(), comparison).Select(video => video.Id).ToQueryString();
        var linkFilter = VideoPerformerAge.WhereLinks(context.Set<VideoPerformer>().IgnoreQueryFilters(), comparison).Select(link => link.VideoId).ToQueryString();
        var sort = new VideoRepository(context).ApplySorting(context.Videos.IgnoreQueryFilters(), "performer_age", desc: true).Select(video => video.Id).ToQueryString();

        foreach (var sql in new[] { videoFilter, linkFilter, sort })
            Assert.Matches(@"COALESCE\(\w+\.""ProductionDate"", \w+\.""Date""\)", sql);
        Assert.Contains("max(", sort, StringComparison.OrdinalIgnoreCase);
    }

    // Image, gallery and group date sorts order by the inlined COALESCE(date, '-infinity') key that their
    // undated-first expression indexes cover, alone and as the first clause of a compound sort. A captured
    // DateOnly.MinValue would be sent as a parameter, and PostgreSQL would scan and sort the whole table.
    [Theory]
    [InlineData("image", false)]
    [InlineData("image", true)]
    [InlineData("gallery", false)]
    [InlineData("gallery", true)]
    [InlineData("group", false)]
    [InlineData("group", true)]
    public void DateSorts_OrderByTheUndatedFirstIndexKey(string entity, bool descending)
    {
        using var context = CreatePostgresContext();
        var direction = descending ? Cove.Core.Enums.SortDirection.Desc : Cove.Core.Enums.SortDirection.Asc;
        SortClause[] clauses = [new SortClause("date", direction), new SortClause("updated_at", direction)];
        string single;
        string compound;
        switch (entity)
        {
            case "image":
                single = ImageRepository.ApplyImageDateSort(context.Images.IgnoreQueryFilters(), descending).Select(image => image.Id).ToQueryString();
                compound = FinishCompound(context, context.Images.IgnoreQueryFilters(), RatingHostType.Image, ImageRepository.CreateImageMultiSortRegistry(), clauses, image => image.Id);
                break;
            case "gallery":
                single = GalleryRepository.ApplyGalleryDateSort(context.Galleries.IgnoreQueryFilters(), descending).Select(gallery => gallery.Id).ToQueryString();
                compound = FinishCompound(context, context.Galleries.IgnoreQueryFilters(), RatingHostType.Gallery, new GalleryRepository(context).CreateGalleryMultiSortRegistry(currentUserId: 42), clauses, gallery => gallery.Id);
                break;
            default:
                single = GroupRepository.ApplyGroupDateSort(context.Groups.IgnoreQueryFilters(), descending).Select(group => group.Id).ToQueryString();
                compound = FinishCompound(context, context.Groups.IgnoreQueryFilters(), RatingHostType.Group, GroupRepository.CreateGroupMultiSortRegistry(), clauses, group => group.Id);
                break;
        }

        var key = @"COALESCE\((\w+)\.""Date"", DATE '-infinity'\)" + (descending ? " DESC" : "");
        Assert.Matches("ORDER BY " + key + @", \1\.""Id""" + (descending ? " DESC" : "") + "$", Collapse(single).TrimEnd());
        Assert.Matches("ORDER BY " + key + ", ", Collapse(compound));
    }

    // The image title sort orders by the key its two expression indexes cover, alone and as the first clause
    // of a compound sort, and never looks the file name up in the files table.
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ImageTitleSort_OrdersByTheIndexedDisplayTitle(bool descending)
    {
        using var context = CreatePostgresContext();
        var direction = descending ? Cove.Core.Enums.SortDirection.Desc : Cove.Core.Enums.SortDirection.Asc;
        SortClause[] clauses = [new SortClause("title", direction), new SortClause("updated_at", direction)];

        var single = ImageRepository.ApplyDisplayTitleSort(context.Images.IgnoreQueryFilters(), descending).Select(image => image.Id).ToQueryString();
        var compound = FinishCompound(context, context.Images.IgnoreQueryFilters(), RatingHostType.Image, ImageRepository.CreateImageMultiSortRegistry(), clauses, image => image.Id);

        var key = @"COALESCE\(NULLIF\((\w+)\.""Title"", ''\), regexp_replace\(\1\.""MinPath"", '[^']+', ''\)" + (descending ? @", ''\)" : @"\)") + " COLLATE cove_natural" + (descending ? " DESC" : "");
        Assert.Matches("ORDER BY " + key + @", \1\.""Id""" + (descending ? " DESC" : "") + "$", Collapse(single).TrimEnd());
        Assert.Matches("ORDER BY " + key + ", ", Collapse(compound));
    }

    private static string FinishCompound<T>(
        CoveContext context,
        IQueryable<T> query,
        RatingHostType ratingHostType,
        CompoundSortRegistry<T> registry,
        IReadOnlyList<SortClause> clauses,
        System.Linq.Expressions.Expression<Func<T, int>> id) where T : class
    {
        var compound = CompoundSortQuery<T>.Create(context, query, userId: 42, affinityHostType: null, ratingHostType, includeAffinity: false, includeRating: false);
        registry.Apply(compound, clauses);
        return compound.Finish(id, clauses[0].Direction == Cove.Core.Enums.SortDirection.Desc).Select(id).ToQueryString();
    }

    private static CoveContext CreatePostgresContext()
    {
        var options = new DbContextOptionsBuilder<CoveContext>()
            .UseNpgsql(
                "Host=localhost;Database=query_shape;Username=query_shape;Password=query_shape",
                npgsql => npgsql.UseVector())
            .Options;

        return new CoveContext(options);
    }

    private static string Collapse(string sql) => Regex.Replace(sql, @"\s+", " ");

    private static int CountOccurrences(string value, string fragment)
    {
        var count = 0;
        var offset = 0;
        while ((offset = value.IndexOf(fragment, offset, StringComparison.Ordinal)) >= 0)
        {
            count++;
            offset += fragment.Length;
        }

        return count;
    }
}
