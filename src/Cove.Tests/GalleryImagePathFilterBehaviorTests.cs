using System.Data.Common;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Cove.Core.Common;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Cove.Tests;

[RequiresPostgres]
public class GalleryImagePathFilterBehaviorTests
{
    [Fact]
    public async Task GalleryPathCriterion_UnderPath_MatchesGalleryFolderWithoutPrefixCollisions()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var context = database.CreateContext();
        context.Galleries.AddRange(
            new Gallery { Title = "folder", Folder = new Folder { Path = @"C:\library\matching", ModTime = DateTime.UtcNow } },
            new Gallery { Title = "nested", Folder = new Folder { Path = @"C:\library\matching\nested", ModTime = DateTime.UtcNow } },
            new Gallery { Title = "prefix-only", Folder = new Folder { Path = @"C:\library\matching-other", ModTime = DateTime.UtcNow } });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new GalleryRepository(context);
        var filter = new GalleryFilter
        {
            PathCriterion = new StringCriterion
            {
                Value = @"C:\library\matching\",
                Modifier = CriterionModifier.UnderPath,
            },
        };

        var (items, totalCount) = await repository.FindAsync(filter, new FindFilter { Page = 1, PerPage = 50 }, TestContext.Current.CancellationToken);

        Assert.Equal(2, totalCount);
        Assert.Equal(["folder", "nested"], items.Select(gallery => gallery.Title ?? string.Empty).Order().ToArray());
    }

    [Fact]
    public async Task ImagePathCriterion_UnderPath_UsesFolderBoundaries()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var context = database.CreateContext();
        context.Images.AddRange(
            CreateImageWithFile("direct", @"C:\library\matching", "direct.jpg"),
            CreateImageWithFile("nested", @"C:\library\matching\nested", "nested.jpg"),
            CreateImageWithFile("prefix-only", @"C:\library\matching-other", "other.jpg"));
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new ImageRepository(context);
        var filter = new ImageFilter
        {
            PathCriterion = new StringCriterion
            {
                Value = @"C:\library\matching",
                Modifier = CriterionModifier.UnderPath,
            },
        };

        var (items, totalCount) = await repository.FindAsync(filter, new FindFilter { Page = 1, PerPage = 50 }, TestContext.Current.CancellationToken);

        Assert.Equal(2, totalCount);
        Assert.Equal(["direct", "nested"], items.Select(image => image.Title ?? string.Empty).Order().ToArray());
    }

    [Fact]
    public async Task ImagePathCriterion_UnderPath_UsesPlatformPathCaseSemantics()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var context = database.CreateContext();
        context.Images.AddRange(
            CreateImageWithFile("exact-case", "/library/Media", "exact.jpg"),
            CreateImageWithFile("different-case", "/library/media", "different.jpg"));
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new ImageRepository(context);
        var (items, totalCount) = await repository.FindAsync(new ImageFilter { PathCriterion = new StringCriterion { Value = "/library/Media", Modifier = CriterionModifier.UnderPath } }, new FindFilter { Page = 1, PerPage = 50 }, TestContext.Current.CancellationToken);

        Assert.Equal(FilesystemPaths.PathComparison == StringComparison.OrdinalIgnoreCase ? 2 : 1, totalCount);
        Assert.Contains(items, image => image.Title == "exact-case");
        if (FilesystemPaths.PathComparison == StringComparison.Ordinal) Assert.DoesNotContain(items, image => image.Title == "different-case");
    }

    [Fact]
    public async Task GalleryPathCriterion_Equals_UsesFullNormalizedPath()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var context = database.CreateContext();
        context.Galleries.AddRange(
            CreateGalleryWithFile("match", folderPath: @"C:\library\matching", basename: "cover.jpg"),
            CreateGalleryWithFile("same-name-other-folder", folderPath: @"C:\library\other", basename: "cover.jpg"));
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new GalleryRepository(context);
        var filter = new GalleryFilter
        {
            PathCriterion = new StringCriterion
            {
                Value = @"C:\library\matching\cover.jpg",
                Modifier = CriterionModifier.Equals,
            },
        };

        var (items, totalCount) = await repository.FindAsync(filter, new FindFilter { Page = 1, PerPage = 50 }, TestContext.Current.CancellationToken);

        Assert.Equal(1, totalCount);
        Assert.Equal(["match"], items.Select(gallery => gallery.Title ?? string.Empty).ToArray());
    }

    [Fact]
    public async Task ImagePathCriterion_RegexAndNullModifiers_UseFullPathSemantics()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var context = database.CreateContext();
        context.Images.AddRange(
            CreateImageWithFile("regex-match", folderPath: @"C:\library\matching", basename: "still.jpg"),
            CreateImageWithFile("regex-miss", folderPath: @"C:\library\other", basename: "still.jpg"),
            new Image { Title = "missing-file" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new ImageRepository(context);

        var (regexItems, regexCount) = await repository.FindAsync(new ImageFilter
            {
                PathCriterion = new StringCriterion
                {
                    Value = "matching/.+[.]jpg$",
                    Modifier = CriterionModifier.MatchesRegex,
                },
            }, new FindFilter { Page = 1, PerPage = 50 }, TestContext.Current.CancellationToken);

        var (nullItems, nullCount) = await repository.FindAsync(new ImageFilter
            {
                PathCriterion = new StringCriterion
                {
                    Value = string.Empty,
                    Modifier = CriterionModifier.IsNull,
                },
            }, new FindFilter { Page = 1, PerPage = 50 }, TestContext.Current.CancellationToken);

        var (notNullItems, notNullCount) = await repository.FindAsync(new ImageFilter
            {
                PathCriterion = new StringCriterion
                {
                    Value = string.Empty,
                    Modifier = CriterionModifier.NotNull,
                },
            }, new FindFilter { Page = 1, PerPage = 50 }, TestContext.Current.CancellationToken);

        Assert.Equal(1, regexCount);
        Assert.Equal(["regex-match"], regexItems.Select(image => image.Title ?? string.Empty).ToArray());
        Assert.Equal(1, nullCount);
        Assert.Equal(["missing-file"], nullItems.Select(image => image.Title ?? string.Empty).ToArray());
        Assert.Equal(2, notNullCount);
        Assert.Equal(["regex-match", "regex-miss"], notNullItems.Select(image => image.Title ?? string.Empty).OrderBy(title => title).ToArray());
    }

    [Theory]
    [InlineData(CriterionModifier.MatchesRegex, @"^/media/.*[.]jpg$", "media-jpg|mixed")]
    [InlineData(CriterionModifier.MatchesRegex, @"[.]jpg$", "media-jpg|mixed")]
    [InlineData(CriterionModifier.MatchesRegex, @"[.]JPG$", "media-jpg|mixed")]
    [InlineData(CriterionModifier.MatchesRegex, @"^(?!/media/)", "mixed|other-png")]
    [InlineData(CriterionModifier.MatchesRegex, @"^(?!.*[.]jpg$)", "mixed|other-png")]
    [InlineData(CriterionModifier.MatchesRegex, @"^$", "")]
    [InlineData(CriterionModifier.NotMatchesRegex, @"^/media/", "missing-file|other-png")]
    [InlineData(CriterionModifier.NotMatchesRegex, @"^(?!/media/)", "media-jpg|missing-file")]
    [InlineData(CriterionModifier.NotMatchesRegex, @"^$", "media-jpg|missing-file|mixed|other-png")]
    public async Task ImagePathCriterion_RegexAnchorsMatchEachFilePath(CriterionModifier modifier, string pattern, string expectedTitles)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        await using var context = database.CreateContext();
        var mixed = CreateImageWithFile("mixed", folderPath: "/other/three", basename: "c.png");
        mixed.Files.Add(new ImageFile
        {
            Basename = "d.jpg",
            ParentFolder = new Folder { Path = "/media/four", ModTime = DateTime.UtcNow },
            Format = "jpg",
            Width = 800,
            Height = 600,
            Size = 1024,
            ModTime = DateTime.UtcNow,
        });
        context.Images.AddRange(
            CreateImageWithFile("media-jpg", folderPath: "/media/one", basename: "a.jpg"),
            CreateImageWithFile("other-png", folderPath: "/other/two", basename: "b.png"),
            mixed,
            new Image { Title = "missing-file" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);

        var repository = new ImageRepository(context);
        var (items, totalCount) = await repository.FindAsync(
            new ImageFilter { PathCriterion = new StringCriterion { Value = pattern, Modifier = modifier } },
            new FindFilter { Page = 1, PerPage = 50 },
            TestContext.Current.CancellationToken);

        string[] expected = expectedTitles.Length == 0 ? [] : expectedTitles.Split('|');
        Assert.Equal(expected, items.Select(image => image.Title ?? string.Empty).Order(StringComparer.Ordinal).ToArray());
        Assert.Equal(expected.Length, totalCount);
    }

    [Theory]
    [InlineData("/library/a", CriterionModifier.UnderPath, "below|both|direct")]
    [InlineData("/library/a", CriterionModifier.NotUnderPath, "missing-file|on-drive|page-1|page-10|page-2|sibling")]
    [InlineData("/library/a/", CriterionModifier.UnderPath, "below|both|direct")]
    [InlineData("/library/a/direct.jpg", CriterionModifier.UnderPath, "direct")]
    [InlineData("/library/a/direct.jpg", CriterionModifier.NotUnderPath, "below|both|missing-file|on-drive|page-1|page-10|page-2|sibling")]
    [InlineData("/library/book.zip#virtual", CriterionModifier.UnderPath, "page-1|page-10|page-2")]
    [InlineData("/library/book.zip#virtual/chapter2", CriterionModifier.UnderPath, "page-2")]
    [InlineData(@"C:\", CriterionModifier.UnderPath, "on-drive")]
    [InlineData("C:", CriterionModifier.UnderPath, "on-drive")]
    [InlineData("C:/", CriterionModifier.NotUnderPath, "below|both|direct|missing-file|page-1|page-10|page-2|sibling")]
    [InlineData("/library/book.zip#virtual/chapter1", CriterionModifier.UnderPath, "page-1")]
    [InlineData("/library/book.zip#virtual/chapter1", CriterionModifier.NotUnderPath, "below|both|direct|missing-file|on-drive|page-10|page-2|sibling")]
    [InlineData("/nowhere", CriterionModifier.UnderPath, "")]
    [InlineData("/nowhere", CriterionModifier.NotUnderPath, "below|both|direct|missing-file|on-drive|page-1|page-10|page-2|sibling")]
    public async Task ImagePathCriterion_FolderConditionsFindTheFilesInTheListAndItsTotals(string path, CriterionModifier modifier, string expectedTitles)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var context = database.CreateContext();
        var folders = new[] { "/library/a", "/library/a/b", "/library/ab", "/library/c", "/library/book.zip#virtual", @"C:\pictures" }
            .ToDictionary(folder => folder, folder => new Folder { Path = folder, ModTime = DateTime.UtcNow });
        // An image in an archive keeps the folders it has there in its name.
        Image ImageAt(string title, params (string Folder, string Name)[] files) => new()
        {
            Title = title,
            Files = [.. files.Select(file => new ImageFile { Basename = file.Name, ParentFolder = folders[file.Folder], Format = "jpg", Size = 1024, ModTime = DateTime.UtcNow })],
        };
        context.Images.AddRange(
            ImageAt("both", ("/library/a", "both-1.jpg"), ("/library/a/b", "both-2.jpg"), ("/library/c", "both-3.jpg")),
            ImageAt("direct", ("/library/a", "direct.jpg")),
            ImageAt("below", ("/library/a/b", "below.jpg")),
            ImageAt("sibling", ("/library/ab", "sibling.jpg")),
            ImageAt("page-1", ("/library/book.zip#virtual", "chapter1/01.jpg")),
            ImageAt("page-10", ("/library/book.zip#virtual", "chapter10/01.jpg")),
            ImageAt("page-2", ("/library/book.zip#virtual", @"chapter2\01.jpg")),
            ImageAt("on-drive", (@"C:\pictures", "drive.jpg")),
            ImageAt("missing-file"));
        await context.SaveChangesAsync(ct);
        string[] expected = expectedTitles.Length == 0 ? [] : expectedTitles.Split('|');

        // By image id; above the limit, totals by folder id and the page by the paths kept on the image rows; and
        // with another condition on the images, both by those paths.
        foreach (var (limit, organized) in new (int, bool?)[] { (20_000, null), (0, null), (0, false) })
        {
            var repository = new ImageRepository(context) { FolderImageLimit = limit };
            var filter = new ImageFilter { Organized = organized, PathCriterion = new StringCriterion { Value = path, Modifier = modifier } };

            var (items, _) = await repository.FindAsync(filter, new FindFilter { Page = 1, PerPage = 50 }, ct);
            var totals = await repository.AggregateAsync(filter, null, ct);

            Assert.Equal(expected, items.Select(image => image.Title ?? string.Empty).Order(StringComparer.Ordinal).ToArray());
            Assert.Equal(expected.Length, totals.Count);
            Assert.Equal(expected.Length, (await repository.FindIdsAsync(filter, null, ct)).Count);
        }
    }

    [Theory]
    [InlineData(CriterionModifier.UnderPath)]
    [InlineData(CriterionModifier.NotUnderPath)]
    public async Task ImagePathCriterion_LargeFolderWithASearch_TestsThePathOnTheImageRow(CriterionModifier modifier)
    {
        var ct = TestContext.Current.CancellationToken;
        var commands = new CommandRecorder();
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var context = database.CreateContext(options => options.AddInterceptors(commands));
        context.Images.AddRange(CreateImageWithFile("needle inside", "/library/a", "1.jpg"), CreateImageWithFile("needle outside", "/library/b", "2.jpg"));
        await context.SaveChangesAsync(ct);
        var repository = new ImageRepository(context) { FolderImageLimit = 0 };
        var filter = new ImageFilter { PathCriterion = new StringCriterion { Value = "/library/a", Modifier = modifier } };

        var searched = await repository.AggregateAsync(filter, new FindFilter { Q = "needle" }, ct);
        var alone = await repository.AggregateAsync(filter, null, ct);

        // The search reads the image rows anyway, so joining the files of a large folder would only add to it.
        Assert.Equal((1, 1), (searched.Count, alone.Count));
        var totals = commands.Texts.Where(text => text.Contains("sum(", StringComparison.OrdinalIgnoreCase)).ToArray();
        Assert.Equal(2, totals.Length);
        Assert.DoesNotContain("FROM files", totals[0], StringComparison.Ordinal);
        Assert.Contains("FROM files", totals[1], StringComparison.Ordinal);
        Assert.DoesNotContain("NOT IN", totals[1], StringComparison.Ordinal);
    }

    [Fact]
    public async Task ImagePathCriterion_LargeFolder_ReadsThePageWithoutCollectingItsMatchesFirst()
    {
        var ct = TestContext.Current.CancellationToken;
        var commands = new CommandRecorder();
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var context = database.CreateContext(options => options.AddInterceptors(commands));
        var inside = CreateImageWithFile("inside", "/library/a", "1.jpg");
        foreach (var name in new[] { "copy-1.jpg", "copy-2.jpg" })
            inside.Files.Add(new ImageFile { Basename = name, ParentFolder = inside.Files.First().ParentFolder, Format = "jpg", Size = 1024, ModTime = DateTime.UtcNow });
        context.Images.AddRange(inside, CreateImageWithFile("outside", "/library/b", "2.jpg"));
        await context.SaveChangesAsync(ct);
        var filter = new ImageFilter { PathCriterion = new StringCriterion { Value = "/library/a", Modifier = CriterionModifier.UnderPath } };

        async Task<int> CountMatchCollectionsAsync(int folderLimit, string sort = "date")
        {
            commands.Texts.Clear();
            var (items, _) = await new ImageRepository(context) { FolderImageLimit = folderLimit }
                .FindAsync(filter, new FindFilter { Sort = sort, SkipCount = true }, ct);
            Assert.Equal(["inside"], items.Select(image => image.Title));
            return commands.Texts.Count(text => text.Contains("FROM images", StringComparison.Ordinal) && text.Contains("ORDER BY (SELECT 1)", StringComparison.Ordinal) && !text.Contains("OFFSET", StringComparison.Ordinal));
        }

        // Finding the first 20,000 matches of a folder read most of a large library, only to learn that there are more.
        Assert.Equal(0, await CountMatchCollectionsAsync(folderLimit: 0));
        Assert.Equal(1, await CountMatchCollectionsAsync(folderLimit: 20_000));
        // The few images of a small folder are sorted alone in every order.
        Assert.Equal(1, await CountMatchCollectionsAsync(folderLimit: 20_000, sort: "updated_at"));
        // Three files of one image are over this limit, but do not make the folder large.
        Assert.Equal(1, await CountMatchCollectionsAsync(folderLimit: 2));
    }

    [Theory]
    [InlineData(20_000)]
    [InlineData(0)]
    public async Task ImagePathCriterion_KeepsTheReadScopeOfARestrictedReader(int folderLimit)
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using (var seed = database.CreateContext())
        {
            var role = new Role { Name = "restricted" };
            var folder = new Folder { Path = "/library/a", ModTime = DateTime.UtcNow };
            Image ImageAt(string title) => new() { Title = title, Files = [new ImageFile { Basename = title, ParentFolder = folder, Format = "jpg", Size = 1024, ModTime = DateTime.UtcNow }] };
            var denied = ImageAt("denied");
            seed.AddRange(role, denied, ImageAt("allowed"), CreateImageWithFile("elsewhere", "/library/b", "3.jpg"));
            await seed.SaveChangesAsync(ct);
            seed.RoleEntityOverrides.Add(new RoleEntityOverride { RoleId = role.Id, EntityKind = EntityKinds.Image, EntityId = denied.Id.ToString(System.Globalization.CultureInfo.InvariantCulture), Effect = "deny", AppliesTo = "read" });
            await seed.SaveChangesAsync(ct);
        }
        var reader = new CurrentPrincipalAccessor();
        reader.Set(new CovePrincipal
        {
            UserId = 1,
            Username = "restricted",
            Kind = PrincipalKind.User,
            Roles = new HashSet<string> { "restricted" },
            Permissions = new HashSet<string> { Permissions.ImagesRead },
            ReadRestrictedEntityKinds = new HashSet<string> { EntityKinds.Image },
        });
        await using var context = new CoveContext(database.CreateOptions(), reader);
        var repository = new ImageRepository(context) { FolderImageLimit = folderLimit };

        foreach (var (modifier, expected) in new[] { (CriterionModifier.UnderPath, "allowed"), (CriterionModifier.NotUnderPath, "elsewhere") })
        {
            var filter = new ImageFilter { PathCriterion = new StringCriterion { Value = "/library/a", Modifier = modifier } };
            Assert.Equal([expected], (await repository.FindAsync(filter, new FindFilter { Sort = "date" }, ct)).Items.Select(image => image.Title));
            Assert.Equal(1, (await repository.AggregateAsync(filter, null, ct)).Count);
        }
    }

    private sealed class CommandRecorder : DbCommandInterceptor
    {
        public List<string> Texts { get; } = [];

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            Texts.Add(command.CommandText);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    private static Gallery CreateGalleryWithFile(string title, string folderPath, string basename)
    {
        var gallery = new Gallery
        {
            Title = title,
        };

        gallery.Files.Add(new GalleryFile
        {
            Basename = basename,
            ParentFolder = new Folder { Path = folderPath, ModTime = DateTime.UtcNow },
            Size = 1024,
            ModTime = DateTime.UtcNow,
        });

        return gallery;
    }

    private static Image CreateImageWithFile(string title, string folderPath, string basename)
    {
        var image = new Image
        {
            Title = title,
        };

        image.Files.Add(new ImageFile
        {
            Basename = basename,
            ParentFolder = new Folder { Path = folderPath, ModTime = DateTime.UtcNow },
            Format = "jpg",
            Width = 800,
            Height = 600,
            Size = 1024,
            ModTime = DateTime.UtcNow,
        });

        return image;
    }
}
