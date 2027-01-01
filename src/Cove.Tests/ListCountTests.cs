using System.Data.Common;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Cove.Tests;

[RequiresPostgres]
public sealed class ListCountTests
{
    // Counting reads every match. The video list takes its total from the aggregate request,
    // so a skipped count must not reach the database at all.
    [Fact]
    public async Task SkipCount_ReturnsThePageWithoutRunningACountQuery()
    {
        var commands = new CommandRecorder();
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext(options => options.AddInterceptors(commands));
        db.Videos.AddRange(new Video { Title = "Needle one" }, new Video { Title = "Needle two" }, new Video { Title = "Other" });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        var repository = new VideoRepository(db);

        var counted = await repository.FindAsync(null, new FindFilter { Q = "needle", Sort = "title" }, TestContext.Current.CancellationToken);
        Assert.Contains(commands.Texts, text => text.Contains("COUNT(", StringComparison.OrdinalIgnoreCase));
        commands.Clear();
        var uncounted = await repository.FindAsync(null, new FindFilter { Q = "needle", Sort = "title", SkipCount = true }, TestContext.Current.CancellationToken);

        Assert.Equal(2, counted.TotalCount);
        Assert.Equal(FindFilter.UncountedTotal, uncounted.TotalCount);
        Assert.Equal(counted.Items.Select(video => video.Id), uncounted.Items.Select(video => video.Id));
        Assert.DoesNotContain(commands.Texts, text => text.Contains("COUNT(", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task ImageSkipCount_ReturnsThePageWithoutRunningACountQuery()
    {
        var commands = new CommandRecorder();
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var db = database.CreateContext(options => options.AddInterceptors(commands));
        db.Images.AddRange(new Image { Title = "Needle one" }, new Image { Title = "Needle two" }, new Image { Title = "Other" });
        await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        // With more matches than are found before sorting, the total needs a query of its own.
        var repository = new ImageRepository(db) { FilterFirstLimit = 0, PathSubqueryThreshold = 0 };

        var counted = await repository.FindAsync(null, new FindFilter { Q = "needle", Sort = "title" }, TestContext.Current.CancellationToken);
        Assert.Contains(commands.Texts, text => text.Contains("COUNT(", StringComparison.OrdinalIgnoreCase));
        commands.Clear();
        var uncounted = await repository.FindAsync(null, new FindFilter { Q = "needle", Sort = "title", SkipCount = true }, TestContext.Current.CancellationToken);
        Assert.DoesNotContain(commands.Texts, text => text.Contains("COUNT(", StringComparison.OrdinalIgnoreCase));
        // A request for the count alone has no page to return, so it still counts.
        var countOnly = await repository.FindAsync(null, new FindFilter { Q = "needle", PerPage = 0, SkipCount = true }, TestContext.Current.CancellationToken);

        Assert.Equal(2, counted.TotalCount);
        Assert.Equal(FindFilter.UncountedTotal, uncounted.TotalCount);
        Assert.Equal(counted.Items.Select(image => image.Id), uncounted.Items.Select(image => image.Id));
        Assert.Equal(2, countOnly.TotalCount);
    }

    [Fact]
    public async Task FilteredImageDateSort_CountsTheMatchesItFoundFirst()
    {
        var ct = TestContext.Current.CancellationToken;
        var commands = new CommandRecorder();
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = database.CreateContext(options => options.AddInterceptors(commands));
        db.Images.AddRange(new Image { Organized = true }, new Image { Organized = true }, new Image());
        await db.SaveChangesAsync(ct);

        var result = await new ImageRepository(db).FindAsync(new ImageFilter { Organized = true }, new FindFilter { Sort = "date" }, ct);

        Assert.Equal(2, result.TotalCount);
        Assert.DoesNotContain(commands.Texts, text => text.Contains("COUNT(", StringComparison.OrdinalIgnoreCase));
    }

    // Only a page that may be past the middle needs the total to choose the end to read from.
    [Theory]
    [InlineData(2, false)]
    [InlineData(3, true)]
    public async Task UncountedDeepImagePage_CountsOnlyWhenItMayBePastTheMiddle(int page, bool counts)
    {
        var ct = TestContext.Current.CancellationToken;
        var commands = new CommandRecorder();
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = database.CreateContext(options => options.AddInterceptors(commands));
        db.Images.AddRange(Enumerable.Range(0, 10).Select(_ => new Image()));
        await db.SaveChangesAsync(ct);
        await db.Database.ExecuteSqlRawAsync("ANALYZE images", ct);

        var result = await new ImageRepository(db) { DeepPageOffset = 0 }
            .FindAsync(null, new FindFilter { Page = page, PerPage = 3, Sort = "date", SkipCount = true }, ct);

        Assert.Equal(3, result.Items.Count);
        Assert.Equal(counts, commands.Texts.Any(text => text.Contains("COUNT(", StringComparison.OrdinalIgnoreCase)));
    }

    // The read scope of a restricted user replaces the authorization function that the query filter runs for each
    // image. Sorting the matches must not bring it back; only loading the page's own images runs it.
    [Theory]
    [InlineData(null, "date")]
    [InlineData("shared", "date")]
    [InlineData("shared", null)]
    public async Task FilteredImageSort_KeepsTheReadScopeOfARestrictedUser(string? search, string? sort)
    {
        var ct = TestContext.Current.CancellationToken;
        var commands = new CommandRecorder();
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using (var seed = database.CreateContext())
        {
            var role = new Role { Name = "restricted" };
            var denied = new Image { Title = "denied", Details = "shared", Organized = true };
            seed.AddRange(role, denied, new Image { Title = "allowed", Details = "shared", Organized = true }, new Image());
            await seed.SaveChangesAsync(ct);
            seed.RoleEntityOverrides.Add(new RoleEntityOverride
            {
                RoleId = role.Id,
                EntityKind = EntityKinds.Image,
                EntityId = denied.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Effect = "deny",
                AppliesTo = "read",
            });
            await seed.SaveChangesAsync(ct);
        }
        var principal = new CovePrincipal
        {
            UserId = 1,
            Username = "restricted",
            Kind = PrincipalKind.User,
            Roles = new HashSet<string> { "restricted" },
            Permissions = new HashSet<string> { Permissions.ImagesRead },
            ReadRestrictedEntityKinds = new HashSet<string> { EntityKinds.Image },
        };
        await using var db = new CoveContext(database.CreateOptions(options => options.AddInterceptors(commands)), new FixedPrincipalAccessor(principal));

        var result = await new ImageRepository(db).FindAsync(new ImageFilter { Organized = true }, new FindFilter { Q = search, Sort = sort }, ct);

        Assert.Equal(["allowed"], result.Items.Select(image => image.Title));
        Assert.Equal(1, result.TotalCount);

        // Finding the matches reads the images directly; sorting them reads them through a subquery.
        var idQueries = commands.Texts.Where(text => System.Text.RegularExpressions.Regex.IsMatch(text, "^SELECT i\\d?\\.\"Id\"\nFROM (images|\\()")).ToArray();
        Assert.Equal(2, idQueries.Length);
        Assert.All(idQueries, text => Assert.DoesNotContain("cove_authz_can_read", text, StringComparison.Ordinal));
        Assert.Contains(commands.Texts, text => text.Contains("cove_authz_can_read", StringComparison.Ordinal));
    }

    // A search with more matches than FilterFirstLimit still finds them first when indexes can find them all.
    [Theory]
    [InlineData(100_000, true)]
    [InlineData(0, false)]
    public async Task ImageSearch_FindsMoreMatchesFirstWhenThePathsAreResolved(int pathThreshold, bool findsFirst)
    {
        var ct = TestContext.Current.CancellationToken;
        var commands = new CommandRecorder();
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = database.CreateContext(options => options.AddInterceptors(commands));
        var folder = new Folder { Path = "/library" };
        db.Images.AddRange(Enumerable.Range(0, 3).Select(i => new Image { Files = { new ImageFile { Basename = $"needle{i}.jpg", ParentFolder = folder, Format = "jpg" } } }));
        await db.SaveChangesAsync(ct);

        var seedCommands = commands.Texts.Count;

        var result = await new ImageRepository(db) { FilterFirstLimit = 1, PathSubqueryThreshold = pathThreshold }
            .FindAsync(null, new FindFilter { Q = "needle", Page = 1, PerPage = 2, Sort = "path" }, ct);

        Assert.Equal(2, result.Items.Count);
        Assert.Equal(3, result.TotalCount);
        // Only matches found first give the total without a query of its own.
        Assert.Equal(!findsFirst, commands.Texts.Skip(seedCommands).Any(text => text.Contains("COUNT(", StringComparison.OrdinalIgnoreCase)));
    }

    [Fact]
    public async Task ImageSearch_DoesNotMatchTheNameOfATagHiddenFromTheReader()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using (var seed = database.CreateContext())
        {
            var role = new Role { Name = "restricted" };
            var hidden = new Tag { Name = "Hidden" };
            seed.AddRange(role, new Image { Title = "image", ImageTags = { new ImageTag { Tag = hidden }, new ImageTag { Tag = new Tag { Name = "Visible" } } } });
            await seed.SaveChangesAsync(ct);
            seed.RoleEntityOverrides.Add(new RoleEntityOverride
            {
                RoleId = role.Id,
                EntityKind = EntityKinds.Tag,
                EntityId = hidden.Id.ToString(System.Globalization.CultureInfo.InvariantCulture),
                Effect = "deny",
                AppliesTo = "read",
            });
            await seed.SaveChangesAsync(ct);
        }
        var principal = new CovePrincipal
        {
            UserId = 1,
            Username = "restricted",
            Kind = PrincipalKind.User,
            Roles = new HashSet<string> { "restricted" },
            Permissions = new HashSet<string> { Permissions.ImagesRead, Permissions.TagsRead },
            // Restricted images switch off the query filters of the image query, which must not reveal the names.
            ReadRestrictedEntityKinds = new HashSet<string> { EntityKinds.Tag, EntityKinds.Image },
        };
        await using var db = new CoveContext(database.CreateOptions(), new FixedPrincipalAccessor(principal));
        var repository = new ImageRepository(db);

        Assert.Equal(1, (await repository.FindAsync(null, new FindFilter { Q = "visible" }, ct)).TotalCount);
        Assert.Equal(0, (await repository.FindAsync(null, new FindFilter { Q = "hidden" }, ct)).TotalCount);
    }

    private sealed class FixedPrincipalAccessor(CovePrincipal principal) : ICurrentPrincipalAccessor
    {
        public CovePrincipal? Current => principal;
        public void Set(CovePrincipal? value) => throw new NotSupportedException();
    }

    private sealed class CommandRecorder : DbCommandInterceptor
    {
        private readonly List<string> texts = [];
        public IReadOnlyList<string> Texts => texts;
        public void Clear() => texts.Clear();

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            texts.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }

        public override ValueTask<InterceptionResult<object>> ScalarExecutingAsync(DbCommand command, CommandEventData eventData, InterceptionResult<object> result, CancellationToken cancellationToken = default)
        {
            texts.Add(command.CommandText);
            return base.ScalarExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
