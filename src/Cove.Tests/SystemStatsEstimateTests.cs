using Cove.Api.Controllers;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Mvc;
using System.Data.Common;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Tests;

/// <summary>
/// The Stats page reports PostgreSQL's row estimate for tables large enough that an exact count is slow,
/// and an exact count otherwise.
/// </summary>
[RequiresPostgres]
public sealed class SystemStatsEstimateTests
{
    [Fact]
    public async Task LargeTableCountUsesTheAnalysedEstimateOnlyWhenAllowedAndLargeEnough()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = new CoveContext(database.CreateOptions());

        db.Tags.AddRange(Enumerable.Range(0, 5).Select(i => new Tag { Name = $"Analysed {i}" }));
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlRawAsync("ANALYZE tags", ct);
        var analysed = await db.Tags.CountAsync(ct);

        // Rows deleted after ANALYZE leave the table's pages in place, so they are gone from the exact
        // count but still in the estimate.
        await db.Tags.Where(tag => tag.Name.StartsWith("Analysed ") && tag.Name != "Analysed 0").ExecuteDeleteAsync(ct);
        var exact = await db.Tags.CountAsync(ct);
        Assert.NotEqual(analysed, exact);

        Assert.Equal(analysed, await SystemController.EstimateRowCountAsync<Tag>(db, ct));
        Assert.Equal((analysed, true), await SystemController.CountLargeTableAsync(db, db.Tags, allowEstimate: true, estimateMinRows: 1, ct));
        Assert.Equal((exact, false), await SystemController.CountLargeTableAsync(db, db.Tags, allowEstimate: false, estimateMinRows: 1, ct));
        Assert.Equal((exact, false), await SystemController.CountLargeTableAsync(db, db.Tags, allowEstimate: true, estimateMinRows: 1_000_000, ct));
    }

    [Fact]
    public async Task EstimateFollowsTableGrowthSinceTheLastAnalyse()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = new CoveContext(database.CreateOptions());

        // Auto-analyse during the second batch can count only committed rows while measuring
        // pages already allocated to uncommitted inserts. Keep the manual ANALYZE as the baseline.
        await db.Database.ExecuteSqlRawAsync("ALTER TABLE tags SET (autovacuum_enabled = false)", ct);
        db.Tags.AddRange(Enumerable.Range(0, 3_000).Select(i => new Tag { Name = $"Before analyse {i}" }));
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlRawAsync("ANALYZE tags", ct);
        var analysed = await db.Tags.CountAsync(ct);

        // AI analysis keeps inserting between autovacuum's analyses, which wait for about 10 % of a large
        // table to change. The estimate scales the analysed row density by the table's current size, as
        // PostgreSQL's planner does, so it follows that growth instead of lagging until the next analyse.
        db.Tags.AddRange(Enumerable.Range(0, 6_000).Select(i => new Tag { Name = $"After analyse {i}" }));
        await db.SaveChangesAsync(ct);
        var exact = await db.Tags.CountAsync(ct);

        var estimate = await SystemController.EstimateRowCountAsync<Tag>(db, ct);

        Assert.True(estimate > analysed * 2, $"estimate {estimate} still near the analysed {analysed} rows; exact {exact}");
        Assert.InRange(estimate, exact * 0.9, exact * 1.1);
    }

    [Fact]
    public async Task StatsNameTheCountsThatAreEstimatesByTheirJsonNames()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = new CoveContext(database.CreateOptions());
        db.Detections.AddRange(Enumerable.Range(0, 20).Select(i => new Detection
        {
            HostType = DetectionHostType.Video,
            HostId = i,
            Class = "person",
            SourceKey = "test",
        }));
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlRawAsync("ANALYZE", ct);

        var estimated = await GetStatsAsync(db, estimateThreshold: 1, ct);
        var exact = await GetStatsAsync(db, estimateThreshold: SystemController.StatsEstimateMinRows, ct);

        // Only detections have rows; the other large tables are empty and keep their exact count.
        Assert.Equal(["detectionCount"], estimated.EstimatedCounts);
        Assert.Equal(20, estimated.DetectionCount);
        Assert.Empty(exact.EstimatedCounts);

        var json = System.Text.Json.JsonSerializer.SerializeToElement(estimated, new System.Text.Json.JsonSerializerOptions(System.Text.Json.JsonSerializerDefaults.Web));
        Assert.Equal("detectionCount", Assert.Single(json.GetProperty("estimatedCounts").EnumerateArray()).GetString());
        Assert.Equal(20, json.GetProperty("detectionCount").GetInt32());
    }

    [Fact]
    public async Task FilteredCallersGetEstimatesOnlyForTablesWithoutAQueryFilter()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        var principalAccessor = new CurrentPrincipalAccessor();
        await using var db = new CoveContext(database.CreateOptions(), principalAccessor);

        var tag = new Tag { Name = "Applied" };
        db.Tags.Add(tag);
        await db.SaveChangesAsync(ct);
        db.TagApplications.AddRange(Enumerable.Range(0, 20).Select(i => new TagApplication
        {
            HostType = AffinityHostType.Tag,
            HostId = tag.Id,
            TagId = tag.Id,
            SourceRunId = $"run {i}",
        }));
        db.Detections.AddRange(Enumerable.Range(0, 20).Select(i => new Detection
        {
            HostType = DetectionHostType.Video,
            HostId = i,
            Class = "person",
            SourceKey = "test",
        }));
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlRawAsync("ANALYZE", ct);

        // The owner's read filters are bypassed, so both large tables may report the estimate.
        var owner = await GetStatsAsync(db, estimateThreshold: 1, ct);
        Assert.Equal(["detectionCount", "tagApplicationCount"], owner.EstimatedCounts.Where(IsAiCount).Order());

        // A member's tag applications go through the TagApplication query filter, so they stay exact.
        // Detections have no query filter: the member's exact count would be an unfiltered count(*) too.
        principalAccessor.Set(new CovePrincipal
        {
            UserId = 2,
            Username = "member",
            Kind = PrincipalKind.User,
            Roles = new HashSet<string> { "member" },
            Permissions = new HashSet<string> { Permissions.SystemRead, Permissions.TagsRead },
        });
        Assert.False(SystemController.MayEstimateRowCount<TagApplication>(db));
        Assert.True(SystemController.MayEstimateRowCount<Detection>(db));

        var member = await GetStatsAsync(db, estimateThreshold: 1, ct);
        Assert.Equal(["detectionCount"], member.EstimatedCounts.Where(IsAiCount));
        Assert.Equal(20, member.TagApplicationCount);
    }

    [Fact]
    public async Task EntityCountsSkipTheReadFilterWhenItGivesEveryRowTheSameAnswer()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        var principalAccessor = new CurrentPrincipalAccessor();
        await using var db = new CoveContext(database.CreateOptions(), principalAccessor);

        db.Tags.AddRange(Enumerable.Range(0, 20).Select(i => new Tag { Name = $"Tag {i}" }));
        db.Studios.AddRange(Enumerable.Range(0, 20).Select(i => new Studio { Name = $"Studio {i}" }));
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlRawAsync("ANALYZE", ct);

        // The owner's read filters are bypassed: both tables are counted whole, so they may be estimated.
        var owner = await GetStatsAsync(db, estimateThreshold: 1, ct);
        Assert.Contains("tagCount", owner.EstimatedCounts);
        Assert.Contains("studioCount", owner.EstimatedCounts);
        Assert.Equal(20, owner.TagCount);
        Assert.Equal(20, owner.StudioCount);

        // A member who may read every tag sees the whole table; one who may read no studio sees none.
        principalAccessor.Set(Member([], Permissions.SystemRead, Permissions.TagsRead));
        Assert.True(db.ReadFilterAnswerForEveryRow<Tag>());
        Assert.False(db.ReadFilterAnswerForEveryRow<Studio>());

        var member = await GetStatsAsync(db, estimateThreshold: 1, ct);
        Assert.Contains("tagCount", member.EstimatedCounts);
        Assert.DoesNotContain("studioCount", member.EstimatedCounts);
        Assert.Equal(20, member.TagCount);
        Assert.Equal(0, member.StudioCount);

        // Rules scope this member's tag reads, so the filter is evaluated per row and the count stays exact.
        principalAccessor.Set(Member([EntityKinds.Tag], Permissions.SystemRead, Permissions.TagsRead));
        Assert.Null(db.ReadFilterAnswerForEveryRow<Tag>());

        var scoped = await GetStatsAsync(db, estimateThreshold: 1, ct);
        Assert.DoesNotContain("tagCount", scoped.EstimatedCounts);
        Assert.Equal(await db.Tags.CountAsync(ct), scoped.TagCount);
    }

    [Fact]
    public async Task ReadFilterAnswerMatchesWhatTheReadFilterLetsThrough()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        var principalAccessor = new CurrentPrincipalAccessor();
        await using var db = new CoveContext(database.CreateOptions(), principalAccessor);
        db.AddRange(
            new Video { Title = "Video" },
            new Image { Title = "Image" },
            new Gallery { Title = "Gallery" },
            new Performer { Name = "Performer" },
            new Studio { Name = "Studio" },
            new Tag { Name = "Tag" },
            new Group { Name = "Group" },
            new Audio { Title = "Audio" },
            new TextDocument { Title = "Text" },
            new Face { Label = "Face", PrimarySourceKey = "test" });
        await db.SaveChangesAsync(ct);

        // The whole-table count stands in for the filtered count, so the helper's answer must be what the
        // entity's query filters let through, for the owner, a reader of everything, a reader of nothing and a reader of each kind alone.
        string[] readPermissions =
        [
            Permissions.VideosRead, Permissions.ImagesRead, Permissions.GalleriesRead, Permissions.PerformersRead,
            Permissions.StudiosRead, Permissions.TagsRead, Permissions.GroupsRead, Permissions.AudiosRead,
            Permissions.TextsRead, Permissions.FacesRead,
        ];
        // Readers of one kind each tell which permission each answer follows.
        CovePrincipal?[] readers =
        [
            null,
            Member([], [Permissions.SystemRead, .. readPermissions]),
            Member([], Permissions.SystemRead),
            .. readPermissions.Select(permission => Member([], Permissions.SystemRead, permission)),
        ];
        foreach (var reader in readers)
        {
            principalAccessor.Set(reader);
            await AssertAnswerMatchesFilterAsync(db.Videos);
            await AssertAnswerMatchesFilterAsync(db.Images);
            await AssertAnswerMatchesFilterAsync(db.Galleries);
            await AssertAnswerMatchesFilterAsync(db.Performers);
            await AssertAnswerMatchesFilterAsync(db.Studios);
            await AssertAnswerMatchesFilterAsync(db.Tags);
            await AssertAnswerMatchesFilterAsync(db.Groups);
            await AssertAnswerMatchesFilterAsync(db.Audios);
            await AssertAnswerMatchesFilterAsync(db.TextDocuments);
            await AssertAnswerMatchesFilterAsync(db.Faces);
        }

        // The helper answers for these ten types and no other, so the checks above cover all it answers.
        principalAccessor.Set(null);
        var answered = db.Model.GetEntityTypes()
            .Where(entityType => typeof(CoveContext)
                .GetMethod(nameof(CoveContext.ReadFilterAnswerForEveryRow), System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!
                .MakeGenericMethod(entityType.ClrType)
                .Invoke(db, null) is not null)
            .Select(entityType => entityType.ClrType)
            .ToHashSet();
        Assert.Equal(10, answered.Count);

        // A reader whose reads of one kind are scoped by rules gets no answer for that kind alone, so its count
        // keeps the filter that evaluates each row.
        (string Kind, Func<bool?> Answer)[] scopedKinds =
        [
            (EntityKinds.Video, () => db.ReadFilterAnswerForEveryRow<Video>()),
            (EntityKinds.Image, () => db.ReadFilterAnswerForEveryRow<Image>()),
            (EntityKinds.Gallery, () => db.ReadFilterAnswerForEveryRow<Gallery>()),
            (EntityKinds.Performer, () => db.ReadFilterAnswerForEveryRow<Performer>()),
            (EntityKinds.Studio, () => db.ReadFilterAnswerForEveryRow<Studio>()),
            (EntityKinds.Tag, () => db.ReadFilterAnswerForEveryRow<Tag>()),
            (EntityKinds.Group, () => db.ReadFilterAnswerForEveryRow<Group>()),
            (EntityKinds.Audio, () => db.ReadFilterAnswerForEveryRow<Audio>()),
            (EntityKinds.Text, () => db.ReadFilterAnswerForEveryRow<TextDocument>()),
        ];
        foreach (var (kind, _) in scopedKinds)
        {
            principalAccessor.Set(Member([kind], [Permissions.SystemRead, .. readPermissions]));
            Assert.All(scopedKinds, other => Assert.Equal(other.Kind == kind ? null : true, other.Answer()));
            Assert.True(db.ReadFilterAnswerForEveryRow<Face>());
        }

        async Task AssertAnswerMatchesFilterAsync<TEntity>(DbSet<TEntity> set) where TEntity : class
        {
            var answer = db.ReadFilterAnswerForEveryRow<TEntity>();
            Assert.True(answer.HasValue, $"{typeof(TEntity).Name} has no answer");
            var all = await set.IgnoreQueryFilters().CountAsync(ct);
            Assert.Equal(1, all);
            Assert.Equal(answer.Value ? all : 0, await set.CountAsync(ct));
        }
    }

    [Fact]
    public async Task ExactEntityCountsLeaveOutThePerRowAuthorizationCall()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        var principalAccessor = new CurrentPrincipalAccessor();
        var commands = new CommandRecorder();
        await using var db = new CoveContext(database.CreateOptions(builder => builder.AddInterceptors(commands)), principalAccessor);
        string[] entityTables =
        [
            .. new[] { typeof(Video), typeof(Image), typeof(Gallery), typeof(Performer), typeof(Studio), typeof(Tag), typeof(Group), typeof(Audio), typeof(TextDocument), typeof(Face) }
                .Select(type => db.Model.FindEntityType(type)!.GetTableName()!),
        ];

        // The function is not parallel safe, so naming it anywhere in a count keeps PostgreSQL to one worker.
        IEnumerable<string> EntityCounts() => commands.Texts.Where(text =>
            System.Text.RegularExpressions.Regex.Match(text, @"^SELECT count\(\*\)::int\s+FROM (\w+) AS") is { Success: true } count
            && entityTables.Contains(count.Groups[1].Value));

        CovePrincipal?[] unscopedReaders =
        [
            null,
            Member([], Permissions.SystemRead, Permissions.VideosRead, Permissions.ImagesRead, Permissions.TagsRead),
        ];
        foreach (var reader in unscopedReaders)
        {
            principalAccessor.Set(reader);
            commands.Texts.Clear();
            await GetStatsAsync(db, estimateThreshold: long.MaxValue, ct);
            Assert.NotEmpty(EntityCounts());
            Assert.All(EntityCounts(), text => Assert.DoesNotContain("cove_authz_can_read", text));
        }

        // A reader whose tag reads are scoped keeps the per-row call in the tag count.
        principalAccessor.Set(Member([EntityKinds.Tag], Permissions.SystemRead, Permissions.TagsRead));
        commands.Texts.Clear();
        await GetStatsAsync(db, estimateThreshold: long.MaxValue, ct);
        var tagTable = db.Model.FindEntityType(typeof(Tag))!.GetTableName();
        Assert.Contains(EntityCounts(), text => text.Contains($"FROM {tagTable} AS", StringComparison.Ordinal) && text.Contains("cove_authz_can_read", StringComparison.Ordinal));
    }

    private sealed class CommandRecorder : DbCommandInterceptor
    {
        public List<string> Texts { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Texts.Add(command.CommandText);
            return ValueTask.FromResult(result);
        }
    }

    // With a threshold of one row every table with rows is estimated, so these tests pick out the AI counts.
    private static bool IsAiCount(string name)
        => name is "segmentCount" or "faceAppearanceCount" or "embeddingCount" or "detectionCount" or "tagApplicationCount";

    private static CovePrincipal Member(HashSet<string> readRestrictedEntityKinds, params string[] permissions) => new()
    {
        ReadRestrictedEntityKinds = readRestrictedEntityKinds,
        UserId = 2,
        Username = "member",
        Kind = PrincipalKind.User,
        Roles = new HashSet<string> { "member" },
        Permissions = permissions.ToHashSet(),
    };

    private static async Task<StatsDto> GetStatsAsync(CoveContext db, long estimateThreshold, CancellationToken ct)
    {
        var controller = new SystemController(
            configService: null!,
            ffmpegCapabilities: null!,
            scraperService: null!,
            metadataServerService: null!,
            new CoveConfiguration(),
            db,
            new CurrentPrincipalAccessor(),
            auditService: null!,
            applicationLifetime: null!,
            runtimeLogLevelManager: null!,
            NullLogger<SystemController>.Instance)
        {
            StatsEstimateThreshold = estimateThreshold,
        };

        var result = await controller.GetStats(ct: ct);
        return Assert.IsType<StatsDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
    }
}
