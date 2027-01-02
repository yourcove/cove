using System.Data.Common;
using System.Text.Json;
using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Cove.Tests;

[RequiresPostgres]
public sealed class ImageGalleryFilterExpressionTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Galleries_FilterByUnratedImagesAndLinkedVideos()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using (var seed = database.CreateContext())
        {
            seed.Users.Add(new User { Id = 1, Username = "reader", PasswordHash = "test" });
            AddImagesInGalleries(seed);
            seed.Galleries.Add(new Gallery { Title = "empty", VideoGalleries = [new VideoGallery { Video = new Video { Title = "other" } }] });
            seed.Galleries.Local.Single(g => g.Title == "with cast").VideoGalleries.Add(new VideoGallery { Video = new Video { Title = "linked" } });
            await seed.SaveChangesAsync(Ct);
            seed.Ratings.Add(new Rating { UserId = 1, HostType = RatingHostType.Image, HostId = seed.Images.Local.Single(i => i.Title == "cast").Id, Value = 80 });
            await seed.SaveChangesAsync(Ct);
        }

        var principal = new CurrentPrincipalAccessor();
        principal.Set(new CovePrincipal
        {
            UserId = 1,
            Username = "reader",
            Kind = PrincipalKind.User,
            Roles = new HashSet<string>(),
            Permissions = new HashSet<string> { Permissions.All },
        });
        await using var context = new CoveContext(database.CreateOptions(), principal);
        var galleries = new GalleryRepository(context);
        var unrated = new GalleryFilter
        {
            ImageFilterCriterion = new()
            {
                Mode = RelatedFilterMode.None,
                ObjectFilter = new ImageFilter { RatingCriterion = new() { Modifier = CriterionModifier.NotNull } },
            },
        };
        Assert.Equal("without cast", Assert.Single((await galleries.FindAsync(unrated, null, Ct)).Items).Title);

        var linked = new GalleryFilter
        {
            VideoFilterCriterion = new() { ObjectFilter = new VideoFilter { TitleCriterion = Text("linked", CriterionModifier.Equals) } },
        };
        Assert.Equal("with cast", Assert.Single((await galleries.FindAsync(linked, null, Ct)).Items).Title);
        var expression = Group<GalleryFilter>(FilterExpressionOperator.Or, new() { Filter = linked }, new() { Filter = unrated });
        Assert.Equal(["with cast", "without cast"], (await galleries.FindAsync(null, new FindFilter { Sort = "title" }, Ct, expression)).Items.Select(g => g.Title));
    }

    [Fact]
    public async Task Galleries_IgnoreMediaTheReaderCannotSee()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using (var seed = database.CreateContext())
        {
            seed.Galleries.Add(new Gallery
            {
                ImageGalleries = [new ImageGallery { Image = new Image { Title = "hidden" } }],
                VideoGalleries = [new VideoGallery { Video = new Video { Title = "hidden" } }],
            });
            await seed.SaveChangesAsync(Ct);
        }

        var reader = new CurrentPrincipalAccessor();
        reader.Set(new CovePrincipal
        {
            UserId = 1,
            Username = "reader",
            Kind = PrincipalKind.User,
            Roles = new HashSet<string>(),
            Permissions = new HashSet<string> { Permissions.GalleriesRead },
        });
        await using var context = new CoveContext(database.CreateOptions(), reader);
        var galleries = new GalleryRepository(context);
        Assert.Single((await galleries.FindAsync(null, null, Ct)).Items);
        foreach (var mode in new[] { RelatedFilterMode.AtLeastOne, RelatedFilterMode.Every, RelatedFilterMode.None })
        {
            var images = new GalleryFilter { ImageFilterCriterion = new() { Mode = mode } };
            var videos = new GalleryFilter { VideoFilterCriterion = new() { Mode = mode } };
            Assert.Empty((await galleries.FindAsync(images, null, Ct)).Items);
            Assert.Empty((await galleries.FindAsync(videos, null, Ct)).Items);
        }
    }

    private static StringCriterion Text(string value, CriterionModifier modifier) => new() { Value = value, Modifier = modifier };
    private static FilterExpressionNode<ImageFilter> ImagePath(string value, CriterionModifier modifier = CriterionModifier.UnderPath)
        => new() { Filter = new ImageFilter { PathCriterion = Text(value, modifier) } };
    private static FilterExpressionNode<GalleryFilter> GalleryPath(string value, CriterionModifier modifier = CriterionModifier.UnderPath)
        => new() { Filter = new GalleryFilter { PathCriterion = Text(value, modifier) } };
    private static FilterExpression<TFilter> Group<TFilter>(FilterExpressionOperator op, params FilterExpressionNode<TFilter>[] children) where TFilter : class
        => new() { Operator = op, Children = [.. children] };

    [Fact]
    public async Task FilterExpression_SavedSearchesIntersectWithPageSearchAcrossLists()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var context = database.CreateContext();
        const string expected = "summer concert stage evening";
        foreach (var name in new[] { expected, "concert stage evening", "summer stage evening", "summer concert evening", "summer concert stage" })
        {
            context.AddRange(new Image { Title = name }, new Gallery { Title = name },
                new Audio { Title = name }, new Performer { Name = name });
        }
        await context.SaveChangesAsync(Ct);

        static FilterExpression<T> Searches<T>(Func<string, T> makeFilter) where T : class
            => new() { Children = new[] { "concert", "stage", "evening" }.Select(term => new FilterExpressionNode<T> { Filter = makeFilter(term) }).ToList() };

        var page = new FindFilter { Q = "summer", Page = 1, PerPage = 10 };
        var images = await new ImageRepository(context).FindAsync(null, page, Ct, Searches(term => new ImageFilter { SearchText = term }));
        var galleries = await new GalleryRepository(context).FindAsync(null, page, Ct, Searches(term => new GalleryFilter { SearchText = term }));
        var audios = await new AudioRepository(context).FindAsync(null, page, Ct, Searches(term => new AudioFilter { SearchText = term }));
        var performers = await new PerformerRepository(context).FindAsync(null, page, Ct, Searches(term => new PerformerFilter { SearchText = term }));

        Assert.Equal(expected, Assert.Single(images.Items).Title);
        Assert.Equal(expected, Assert.Single(galleries.Items).Title);
        Assert.Equal(expected, Assert.Single(audios.Items).Title);
        Assert.Equal(expected, Assert.Single(performers.Items).Name);
    }

    [Theory]
    [InlineData(20_000)]
    [InlineData(0)]
    public async Task ImagePaths_CombineInTheListItsIdsAndItsTotals(int folderLimit)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var context = database.CreateContext();
        AddImages(context);
        await context.SaveChangesAsync(Ct);
        // Small folders are resolved to ids, large ones are tested on the image row.
        var repository = new ImageRepository(context) { FolderImageLimit = folderLimit };

        async Task ExpectAsync(string expected, FilterExpression<ImageFilter> expression, ImageFilter? filter = null, string? q = null)
        {
            string[] titles = expected.Split('|');
            foreach (var sort in new[] { "title", "updated_at" })
            {
                var (items, total) = await repository.FindAsync(filter, new FindFilter { Q = q, Sort = sort }, Ct, expression);
                Assert.Equal(titles, items.Select(image => image.Title).Order(StringComparer.Ordinal));
                Assert.Equal(titles.Length, total);
            }
            var ids = await repository.FindIdsAsync(filter, new FindFilter { Q = q, Sort = "title" }, Ct, expression);
            Assert.Equal(titles, ids.Select(id => context.Images.Single(image => image.Id == id).Title));
            Assert.Equal(titles.Length, (await repository.AggregateAsync(filter, new FindFilter { Q = q }, Ct, expression)).Count);
        }

        await ExpectAsync("a|ab|b", Group(FilterExpressionOperator.Or, ImagePath("/library/a"), ImagePath("/library/b")));
        await ExpectAsync("c|no-file", Group(FilterExpressionOperator.And, ImagePath("/library/a", CriterionModifier.NotUnderPath), ImagePath("/library/b", CriterionModifier.NotUnderPath)));
        await ExpectAsync("b|c|no-file", Group(FilterExpressionOperator.Not, ImagePath("/library/a")));
        // An image with a file in both folders matches two branches.
        await ExpectAsync("a|b", Group(FilterExpressionOperator.JustOne, ImagePath("/library/a"), ImagePath("/library/b")));
        await ExpectAsync("a|c", Group(FilterExpressionOperator.Or, ImagePath("a.jpg", CriterionModifier.Includes), ImagePath("c.jpg", CriterionModifier.Includes)));
        // The conditions outside the expression, and the search, still narrow it.
        await ExpectAsync("b", Group(FilterExpressionOperator.Or, ImagePath("/library/a"), ImagePath("/library/b")), new ImageFilter { TitleCriterion = Text("b", CriterionModifier.Equals) });
        await ExpectAsync("c", Group(FilterExpressionOperator.Or, ImagePath("/library/a"), ImagePath("/library/c")), new ImageFilter { PathCriterion = Text("/library/b", CriterionModifier.NotUnderPath) }, q: "c");
        // A nested group, joined with a condition that needs another table.
        await ExpectAsync("ab|c", Group(FilterExpressionOperator.Or,
            new FilterExpressionNode<ImageFilter> { Group = Group(FilterExpressionOperator.And, ImagePath("/library/a"), ImagePath("/library/b")) },
            new FilterExpressionNode<ImageFilter> { Filter = new ImageFilter { UrlCriterion = Text("example", CriterionModifier.Includes) } }));
    }

    [Fact]
    public async Task GalleryPaths_CombineFolderAndArchiveGalleries()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var context = database.CreateContext();
        Folder FolderAt(string path) => new() { Path = path, ModTime = DateTime.UtcNow };
        context.Galleries.AddRange(
            new Gallery { Title = "folder-a", Folder = FolderAt("/library/a") },
            new Gallery { Title = "folder-c", Folder = FolderAt("/library/c") },
            new Gallery { Title = "archive-b", Files = [new GalleryFile { Basename = "book.zip", ParentFolder = FolderAt("/library/b"), Size = 5, ModTime = DateTime.UtcNow }] },
            new Gallery { Title = "manual" });
        await context.SaveChangesAsync(Ct);
        var repository = new GalleryRepository(context);

        async Task ExpectAsync(string expected, FilterExpression<GalleryFilter> expression, GalleryFilter? filter = null, string? q = null)
        {
            string[] titles = expected.Split('|');
            var (items, total) = await repository.FindAsync(filter, new FindFilter { Q = q, Sort = "title" }, Ct, expression);
            Assert.Equal(titles, items.Select(gallery => gallery.Title));
            Assert.Equal(titles.Length, total);
            Assert.Equal(titles.Length, (await repository.AggregateAsync(filter, new FindFilter { Q = q }, Ct, expression)).Count);
        }

        var either = Group(FilterExpressionOperator.Or, GalleryPath("/library/a"), GalleryPath("/library/b"));
        await ExpectAsync("archive-b|folder-a", either);
        await ExpectAsync("archive-b", either, q: "book");
        await ExpectAsync("folder-a", either, new GalleryFilter { FileCountCriterion = new IntCriterion { Value = 0, Modifier = CriterionModifier.Equals } });
        await ExpectAsync("folder-c|manual", Group(FilterExpressionOperator.And, GalleryPath("/library/a", CriterionModifier.NotUnderPath), GalleryPath("/library/b", CriterionModifier.NotUnderPath)));
        await ExpectAsync("folder-c|manual", Group(FilterExpressionOperator.Not, new FilterExpressionNode<GalleryFilter> { Group = either }));
        await ExpectAsync("archive-b|folder-a", Group(FilterExpressionOperator.JustOne, GalleryPath("/library/a"), GalleryPath("/library/b")));
    }

    [Fact]
    public async Task RelatedPerformers_CanBeRequiredToDiffer()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var context = database.CreateContext();
        var both = new Performer { Name = "Alpha Beta" };
        var other = new Performer { Name = "Beta" };
        context.Images.AddRange(
            new Image { Title = "one", ImagePerformers = [new ImagePerformer { Performer = both }] },
            new Image { Title = "two", ImagePerformers = [new ImagePerformer { Performer = both }, new ImagePerformer { Performer = other }] },
            new Image { Title = "beta only", ImagePerformers = [new ImagePerformer { Performer = other }] });
        context.Galleries.AddRange(
            new Gallery { Title = "one", GalleryPerformers = [new GalleryPerformer { Performer = both }] },
            new Gallery { Title = "two", GalleryPerformers = [new GalleryPerformer { Performer = both }, new GalleryPerformer { Performer = other }] },
            new Gallery { Title = "beta only", GalleryPerformers = [new GalleryPerformer { Performer = other }] });
        await context.SaveChangesAsync(Ct);
        static RelatedFilterCriterion<PerformerFilter> Named(string name)
            => new() { ObjectFilter = new PerformerFilter { NameCriterion = Text(name, CriterionModifier.Includes) } };

        foreach (var (mode, expected) in new[] { (RelatedScopeMatchMode.Reuse, "one|two"), (RelatedScopeMatchMode.Distinct, "two") })
        {
            var scope = new RelatedFilterScope { FilterKey = "performerFilterCriterion", MatchMode = mode };
            var images = Group(FilterExpressionOperator.And,
                new FilterExpressionNode<ImageFilter> { Filter = new ImageFilter { PerformerFilterCriterion = Named("Alpha") } },
                new FilterExpressionNode<ImageFilter> { Filter = new ImageFilter { PerformerFilterCriterion = Named("Beta") } });
            images.RelatedScope = scope;
            var galleries = Group(FilterExpressionOperator.And,
                new FilterExpressionNode<GalleryFilter> { Filter = new GalleryFilter { PerformerFilterCriterion = Named("Alpha") } },
                new FilterExpressionNode<GalleryFilter> { Filter = new GalleryFilter { PerformerFilterCriterion = Named("Beta") } });
            galleries.RelatedScope = scope;

            Assert.Equal(expected.Split('|'), (await new ImageRepository(context).FindAsync(null, new FindFilter { Sort = "title" }, Ct, images)).Items.Select(image => image.Title));
            Assert.Equal(expected.Split('|'), (await new GalleryRepository(context).FindAsync(null, new FindFilter { Sort = "title" }, Ct, galleries)).Items.Select(gallery => gallery.Title));
        }
    }

    [Fact]
    public async Task RelatedGalleries_FindImagesWithoutPerformersInGalleriesThatHaveThem()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var context = database.CreateContext();
        AddImagesInGalleries(context);
        await context.SaveChangesAsync(Ct);
        var repository = new ImageRepository(context);
        var some = new IntCriterion { Value = 0, Modifier = CriterionModifier.GreaterThan };
        var none = new IntCriterion { Value = 0, Modifier = CriterionModifier.Equals };
        ImageFilter Untagged(GalleryFilter galleries) => new()
        {
            PerformerCountCriterion = none,
            GalleryFilterCriterion = new RelatedFilterCriterion<GalleryFilter> { ObjectFilter = galleries },
        };

        async Task ExpectAsync(string expected, ImageFilter filter, FilterExpression<ImageFilter>? expression = null)
        {
            var titles = expected.Split('|');
            var (items, total) = await repository.FindAsync(filter, new FindFilter { Sort = "title" }, Ct, expression);
            Assert.Equal(titles, items.Select(image => image.Title));
            Assert.Equal(titles.Length, total);
            Assert.Equal(titles.Length, (await repository.FindIdsAsync(filter, null, Ct, expression)).Count);
            Assert.Equal(titles.Length, (await repository.AggregateAsync(filter, null, Ct, expression)).Count);
        }

        await ExpectAsync("both|cast", Untagged(new GalleryFilter { PerformerCountCriterion = some }));
        await ExpectAsync("both|cast", Untagged(new GalleryFilter { PerformersCriterion = new MultiIdCriterion { Modifier = CriterionModifier.NotNull } }));
        // The gallery filter may itself ask for a related performer.
        await ExpectAsync("both|cast", Untagged(new GalleryFilter
        {
            PerformerFilterCriterion = new() { ObjectFilter = new PerformerFilter { NameCriterion = Text("Alpha", CriterionModifier.Includes) } },
        }));
        await ExpectAsync("both|cast", new ImageFilter { PerformerCountCriterion = none }, Group(FilterExpressionOperator.And,
            new FilterExpressionNode<ImageFilter> { Filter = new ImageFilter { GalleryFilterCriterion = new() { ObjectFilter = new GalleryFilter { PerformerCountCriterion = some } } } }));
        await ExpectAsync("both|empty|loose", new ImageFilter(), Group(FilterExpressionOperator.Not,
            new FilterExpressionNode<ImageFilter> { Filter = new ImageFilter { GalleryFilterCriterion = new() { Mode = RelatedFilterMode.Every, ObjectFilter = new GalleryFilter { PerformerCountCriterion = some } } } }));
    }

    [Theory]
    [InlineData(RelatedFilterMode.AtLeastOne, false, "both|cast|tagged")]
    [InlineData(RelatedFilterMode.Every, false, "cast|tagged")]
    [InlineData(RelatedFilterMode.None, false, "empty")]
    [InlineData(RelatedFilterMode.AtLeastOne, true, "empty|loose")]
    public async Task RelatedGalleries_ApplyTheRelationshipMode(RelatedFilterMode mode, bool exclude, string expected)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var context = database.CreateContext();
        AddImagesInGalleries(context);
        await context.SaveChangesAsync(Ct);

        var (items, _) = await new ImageRepository(context).FindAsync(new ImageFilter
        {
            GalleryFilterCriterion = new() { Mode = mode, Exclude = exclude, ObjectFilter = new GalleryFilter { TitleCriterion = Text("with cast", CriterionModifier.Equals) } },
        }, new FindFilter { Sort = "title" }, Ct);

        Assert.Equal(expected.Split('|'), items.Select(image => image.Title));
    }

    [Fact]
    public async Task RelatedGalleries_CombineTheirConditionsAndSearch()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var context = database.CreateContext();
        AddImagesInGalleries(context);
        await context.SaveChangesAsync(Ct);

        async Task ExpectAsync(string expected, RelatedFilterCriterion<GalleryFilter> galleries)
        {
            var (items, _) = await new ImageRepository(context).FindAsync(new ImageFilter { GalleryFilterCriterion = galleries }, new FindFilter { Sort = "title" }, Ct);
            Assert.Equal(expected.Split('|', StringSplitOptions.RemoveEmptyEntries), items.Select(image => image.Title));
        }
        GalleryFilter Conditions() => new()
        {
            TitleCriterion = Text("without cast", CriterionModifier.Equals),
            PerformerCountCriterion = new IntCriterion { Value = 0, Modifier = CriterionModifier.GreaterThan },
        };

        // "both" is in one gallery of each kind, but no single gallery meets both conditions.
        await ExpectAsync("", new() { ObjectFilter = Conditions() });
        await ExpectAsync("both|cast|empty|tagged", new() { ObjectFilter = Conditions(), ConditionOperator = RelatedFilterConditionOperator.Or });
        await ExpectAsync("both|empty", new() { FindFilter = new FindFilter { Q = "without" } });
        await ExpectAsync("both|cast|empty|tagged", new()
        {
            FindFilter = new FindFilter { Q = "without" },
            ObjectFilter = new GalleryFilter { TitleCriterion = Text("with cast", CriterionModifier.Equals) },
            ConditionOperator = RelatedFilterConditionOperator.Or,
        });
        await ExpectAsync("both|cast|empty|tagged", new());
        await ExpectAsync("both|cast|empty|tagged", new() { ConditionOperator = RelatedFilterConditionOperator.Or });
    }

    [Theory]
    [InlineData(RelatedFilterMode.AtLeastOne, false, "")]
    [InlineData(RelatedFilterMode.Every, false, "")]
    [InlineData(RelatedFilterMode.None, false, "both|empty")]
    [InlineData(RelatedFilterMode.AtLeastOne, true, "both|cast|empty|loose|tagged")]
    public async Task RelatedGalleries_IgnoreGalleriesTheReaderMayNotSee(RelatedFilterMode mode, bool exclude, string expected)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using (var seed = database.CreateContext())
        {
            var role = new Role { Name = "restricted" };
            seed.Add(role);
            AddImagesInGalleries(seed);
            seed.Images.Add(new Image { Title = "denied" });
            await seed.SaveChangesAsync(Ct);
            var denied = new[]
            {
                (EntityKinds.Gallery, seed.Galleries.Single(gallery => gallery.Title == "with cast").Id),
                (EntityKinds.Image, seed.Images.Single(image => image.Title == "denied").Id),
            };
            foreach (var (kind, id) in denied)
                seed.RoleEntityOverrides.Add(new RoleEntityOverride { RoleId = role.Id, EntityKind = kind, EntityId = id.ToString(System.Globalization.CultureInfo.InvariantCulture), Effect = "deny", AppliesTo = "read" });
            await seed.SaveChangesAsync(Ct);
        }
        var reader = new CurrentPrincipalAccessor();
        reader.Set(new CovePrincipal
        {
            UserId = 1,
            Username = "restricted",
            Kind = PrincipalKind.User,
            Roles = new HashSet<string> { "restricted" },
            Permissions = new HashSet<string> { Permissions.ImagesRead, Permissions.GalleriesRead, Permissions.PerformersRead },
            ReadRestrictedEntityKinds = new HashSet<string> { EntityKinds.Image, EntityKinds.Gallery },
        });
        await using var context = new CoveContext(database.CreateOptions(), reader);
        var galleries = new RelatedFilterCriterion<GalleryFilter> { Mode = mode, Exclude = exclude, ObjectFilter = new GalleryFilter { TitleCriterion = Text("with cast", CriterionModifier.Equals) } };
        var titles = expected.Split('|', StringSplitOptions.RemoveEmptyEntries);
        var images = new ImageRepository(context);

        var direct = await images.FindAsync(new ImageFilter { GalleryFilterCriterion = galleries }, new FindFilter { Sort = "title" }, Ct);
        var combined = await images.FindAsync(null, new FindFilter { Sort = "title" }, Ct,
            Group(FilterExpressionOperator.And, new FilterExpressionNode<ImageFilter> { Filter = new ImageFilter { GalleryFilterCriterion = galleries } }));

        Assert.Equal(titles, direct.Items.Select(image => image.Title));
        Assert.Equal(titles, combined.Items.Select(image => image.Title));
    }

    [Fact]
    public async Task RelatedGalleries_FindTheirFewMatchesBeforeSortingByUpdatedAt()
    {
        var commands = new CommandRecorder();
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var context = database.CreateContext(options => options.AddInterceptors(commands));
        AddImagesInGalleries(context);
        await context.SaveChangesAsync(Ct);
        commands.Texts.Clear();

        var (items, total) = await new ImageRepository(context).FindAsync(new ImageFilter
        {
            GalleryFilterCriterion = new() { ObjectFilter = new GalleryFilter { TitleCriterion = Text("without cast", CriterionModifier.Equals) } },
        }, new FindFilter { Sort = "updated_at" }, Ct);

        Assert.Equal(["both", "empty"], items.Select(image => image.Title).Order(StringComparer.Ordinal));
        Assert.Equal(2, total);
        // Walking the sort's index and testing the galleries of each image takes minutes in a large library.
        var sorted = Assert.Single(commands.Texts, text => text.Split('\n').Any(line => line.Contains("ORDER BY", StringComparison.Ordinal) && line.Contains("\"UpdatedAt\"", StringComparison.Ordinal)));
        Assert.DoesNotContain("image_galleries", sorted, StringComparison.Ordinal);
    }

    [Fact]
    public async Task AnyOfLargeFolders_ReadsTheImagesOnceWithoutTheirFiles()
    {
        var commands = new CommandRecorder();
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using var context = database.CreateContext(options => options.AddInterceptors(commands));
        AddImages(context);
        await context.SaveChangesAsync(Ct);
        commands.Texts.Clear();

        var totals = await new ImageRepository(context) { FolderImageLimit = 0 }.AggregateAsync(
            null, null, Ct, Group(FilterExpressionOperator.Or, ImagePath("/library/a"), ImagePath("/library/b"), ImagePath("/library/c")));

        Assert.Equal(4, totals.Count);
        var sql = Assert.Single(commands.Texts, text => text.Contains("sum(", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(1, sql.Split("FROM images").Length - 1);
        Assert.DoesNotContain("UNION", sql, StringComparison.Ordinal);
        Assert.DoesNotContain("FROM files", sql, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(20_000)]
    [InlineData(0)]
    public async Task Expressions_KeepTheReadScopeOfARestrictedReader(int folderLimit)
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        await using (var seed = database.CreateContext())
        {
            var role = new Role { Name = "restricted" };
            var folder = new Folder { Path = "/library/a", ModTime = DateTime.UtcNow };
            Image ImageAt(string title) => new() { Title = title, Files = [ImageFileAt(folder, title)] };
            var deniedImage = ImageAt("denied");
            var deniedGallery = new Gallery { Title = "denied", Folder = folder };
            seed.AddRange(role, deniedImage, ImageAt("allowed"), deniedGallery, new Gallery { Title = "allowed", Folder = folder });
            await seed.SaveChangesAsync(Ct);
            foreach (var (kind, id) in new[] { (EntityKinds.Image, deniedImage.Id), (EntityKinds.Gallery, deniedGallery.Id) })
                seed.RoleEntityOverrides.Add(new RoleEntityOverride { RoleId = role.Id, EntityKind = kind, EntityId = id.ToString(System.Globalization.CultureInfo.InvariantCulture), Effect = "deny", AppliesTo = "read" });
            await seed.SaveChangesAsync(Ct);
        }
        var reader = new CurrentPrincipalAccessor();
        reader.Set(new CovePrincipal
        {
            UserId = 1,
            Username = "restricted",
            Kind = PrincipalKind.User,
            Roles = new HashSet<string> { "restricted" },
            Permissions = new HashSet<string> { Permissions.ImagesRead, Permissions.GalleriesRead },
            ReadRestrictedEntityKinds = new HashSet<string> { EntityKinds.Image, EntityKinds.Gallery },
        });
        await using var context = new CoveContext(database.CreateOptions(), reader);

        // None of must not bring back what the reader may not see, and any of must not add it.
        var images = new ImageRepository(context) { FolderImageLimit = folderLimit };
        foreach (var expression in new[]
        {
            Group(FilterExpressionOperator.Or, ImagePath("/library/a"), ImagePath("/library/b")),
            Group(FilterExpressionOperator.Not, ImagePath("/library/b")),
        })
        {
            Assert.Equal(["allowed"], (await images.FindAsync(null, null, Ct, expression)).Items.Select(image => image.Title));
            Assert.Single(await images.FindIdsAsync(null, null, Ct, expression));
            Assert.Equal(1, (await images.AggregateAsync(null, null, Ct, expression)).Count);
        }
        foreach (var expression in new[]
        {
            Group(FilterExpressionOperator.Or, GalleryPath("/library/a"), GalleryPath("/library/b")),
            Group(FilterExpressionOperator.Not, GalleryPath("/library/b")),
        })
            Assert.Equal(["allowed"], (await new GalleryRepository(context).FindAsync(null, null, Ct, expression)).Items.Select(gallery => gallery.Title));
    }

    [Fact]
    public async Task DynamicGroup_AppliesTheCombinedImageConditions()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(Ct);
        var principal = new CurrentPrincipalAccessor();
        principal.Set(new CovePrincipal
        {
            UserId = 1,
            Username = "owner",
            Kind = PrincipalKind.User,
            Roles = new HashSet<string>(),
            Permissions = new HashSet<string> { Permissions.All },
        });
        await using var context = new CoveContext(database.CreateOptions(), principal);
        AddImages(context);
        var group = new Group
        {
            Name = "either folder",
            Kind = GroupKind.Dynamic,
            QuerySourceKey = DynamicGroupResolver.FilterSourceKey,
            QueryJson = JsonSerializer.Serialize(new
            {
                entityType = "image",
                objectFilter = new Dictionary<string, object>
                {
                    ["_filterExpression"] = new
                    {
                        @operator = "OR",
                        children = new[] { "/library/b", "/library/c" }.Select(path => new { filter = new { pathCriterion = new { value = path, modifier = "underPath" } } }),
                    },
                },
            }, JsonSerializerOptions.Web),
            AllowedHostTypes = ["image"],
        };
        context.Groups.Add(group);
        await context.SaveChangesAsync(Ct);
        var resolver = new DynamicGroupResolver(context,
            [new FilterDynamicGroupSource(context, new VideoRepository(context), new ImageRepository(context))], principal);

        var page = await resolver.ResolvePageDtosAsync(group.Id, new FindFilter { Page = 1, PerPage = 10 }, forceRefresh: true, Ct);

        var ids = page.Items.Select(item => item.HostId).ToHashSet();
        Assert.Equal(["ab", "b", "c"], context.Images.Where(image => ids.Contains(image.Id)).OrderBy(image => image.Title).Select(image => image.Title!).ToArray());
    }

    // "both" is in a gallery with a performer and in one without; "loose" is in no gallery. Only "tagged" has a performer itself.
    private static void AddImagesInGalleries(CoveContext context)
    {
        var performer = new Performer { Name = "Alpha" };
        Image[] images = [.. new[] { "both", "cast", "empty", "loose" }.Select(title => new Image { Title = title }),
            new Image { Title = "tagged", ImagePerformers = [new ImagePerformer { Performer = performer }] }];
        ImageGallery[] Links(params string[] titles) => [.. titles.Select(title => new ImageGallery { Image = images.Single(image => image.Title == title) })];
        context.Images.AddRange(images);
        context.Galleries.AddRange(
            new Gallery { Title = "with cast", PerformerCount = 1, GalleryPerformers = [new GalleryPerformer { Performer = performer }], ImageGalleries = Links("both", "cast", "tagged") },
            new Gallery { Title = "without cast", ImageGalleries = Links("both", "empty") });
    }

    // "ab" has a file in both folders; "no-file" has none.
    private static void AddImages(CoveContext context)
    {
        var folders = new[] { "a", "b", "c" }.ToDictionary(name => name, name => new Folder { Path = $"/library/{name}", ModTime = DateTime.UtcNow });
        context.Images.AddRange(
            new Image { Title = "a", Files = [ImageFileAt(folders["a"], "a.jpg")] },
            new Image { Title = "ab", Files = [ImageFileAt(folders["a"], "first.jpg"), ImageFileAt(folders["b"], "second.jpg")] },
            new Image { Title = "b", Files = [ImageFileAt(folders["b"], "b.jpg")] },
            new Image { Title = "c", Files = [ImageFileAt(folders["c"], "c.jpg")], Urls = [new ImageUrl { Url = "https://example.test/c" }] },
            new Image { Title = "no-file" });
    }

    private static ImageFile ImageFileAt(Folder folder, string name)
        => new() { Basename = name, ParentFolder = folder, Format = "jpg", Size = 1024, ModTime = DateTime.UtcNow };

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
}
