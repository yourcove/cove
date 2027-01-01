using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;

namespace Cove.Tests;

/// <summary>
/// Double quotes in a search: the quoted words must occur in order, adjacent and complete inside one value.
/// The tests share a database, so each one searches for words that no other test uses.
/// </summary>
[RequiresPostgres]
public sealed class QuotedPhraseSearchTests(CovePostgresDatabase database) : IClassFixture<CovePostgresDatabase>
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task Videos_QuotedWordsMustBeAdjacentCompleteAndInOneValue()
    {
        await using var db = database.CreateContext();
        var alias = new Performer { Name = "Someone", Aliases = [new() { Alias = "Amber" }] };
        db.Videos.AddRange(
            new Video { Title = "Phrase", Details = "It says Amber, second third." },
            new Video { Title = "Scattered", Details = "Secondly, and thirdly", VideoPerformers = [new() { Performer = alias }] },
            new Video { Title = "Reversed", Details = "third second amber" },
            new Video { Title = "Longer last word", Details = "amber second thirdly" },
            new Video { Title = "Longer first word", Details = "chamber second third" },
            new Video { Title = "Across fields amber", Details = "second third" });
        await db.SaveChangesAsync(Ct);

        Assert.Equal(["Phrase"], await VideoTitles(db, "\"amber second third\""));
        Assert.Equal(["Phrase"], await VideoTitles(db, "“amber second third”"));
        // Without quotes every word still matches on its own.
        string[] separately = ["Across fields amber", "Longer last word", "Phrase", "Reversed", "Scattered"];
        Assert.Equal(separately, await VideoTitles(db, "amber second third"));
        // A quote without a partner is what the search holds while a phrase is being typed.
        Assert.Equal(separately, await VideoTitles(db, "\"amber second third"));
    }

    [Fact]
    public async Task Videos_QuotedPhraseMatchesOneRelatedNameOrPath()
    {
        await using var db = database.CreateContext();
        var folder = new Folder { Path = "/library/videos" };
        var inGroup = new Video { Title = "Group" };
        var group = new Group { Name = "The Cobalt Harbor" };
        db.AddRange(
            new Video { Title = "Alias", VideoPerformers = [new() { Performer = new Performer { Name = "Other", Aliases = [new() { Alias = "Cobalt-Harbor" }] } }] },
            new Video { Title = "Tag", VideoTags = [new() { Tag = new Tag { Name = "Cobalt Harbor View" } }] },
            new Video { Title = "Studio", Studio = new Studio { Name = "Cobalt Harbor Films" } },
            new Video { Title = "Gallery", VideoGalleries = [new() { Gallery = new Gallery { Title = "Cobalt Harbor" } }] },
            inGroup, group,
            new Video { Title = "Path", Files = { VideoFile(folder, "my_cobalt.harbor_01.mp4") } },
            new Video { Title = "Two names", VideoTags = [new() { Tag = new Tag { Name = "Cobalt" } }, new() { Tag = new Tag { Name = "Harbor" } }] },
            new Video { Title = "Longer name", Studio = new Studio { Name = "Cobalt Harborside" } },
            new Video { Title = "Longer path", Files = { VideoFile(folder, "cobalt_harborside.mp4") } },
            new Video { Title = "Two files", Files = { VideoFile(folder, "a_cobalt.mp4"), VideoFile(folder, "harbor_b.mp4") } });
        await db.SaveChangesAsync(Ct);
        db.Add(new GroupItem { GroupId = group.Id, Kind = GroupItemKind.Video, HostType = "video", HostId = inGroup.Id, VideoId = inGroup.Id });
        await db.SaveChangesAsync(Ct);

        string[] expected = ["Alias", "Gallery", "Group", "Path", "Studio", "Tag"];
        Assert.Equal(expected, await VideoTitles(db, "\"cobalt harbor\""));

        // The fallbacks past the candidate caps apply the same rule.
        var capped = await VideoTextSearch.CreateAsync(db, "\"cobalt harbor\"", Ct, memberSubqueryThreshold: 0, pathSubqueryThreshold: 0);
        Assert.Equal(expected, await capped.Apply(db.Videos.AsNoTracking()).OrderBy(video => video.Title).Select(video => video.Title!).ToArrayAsync(Ct));
    }

    [Fact]
    public async Task Videos_PhraseCombinesWithOtherTerms()
    {
        await using var db = database.CreateContext();
        var performer = new Performer { Name = "Dahlia Quill" };
        var folder = new Folder { Path = "/library/mixed" };
        db.Videos.AddRange(
            new Video { Title = "Both", Details = "velvet morning", VideoPerformers = [new() { Performer = performer }] },
            new Video { Title = "Phrase only", Details = "velvet morning" },
            new Video { Title = "Scattered", Details = "morning velvet", VideoPerformers = [new() { Performer = performer }] },
            new Video { Title = "Path", Files = { VideoFile(folder, "dahlia.velvet_morning.mp4") } });
        await db.SaveChangesAsync(Ct);

        // An unquoted word keeps matching the start of a word and a related name.
        Assert.Equal(["Both", "Path"], await VideoTitles(db, "\"velvet morning\" dahl"));
        Assert.Equal(["Both", "Path"], await VideoTitles(db, "dahl \"velvet morning\""));
        Assert.Equal(["Both"], await VideoTitles(db, "\"velvet morning\" \"dahlia quill\""));
        // Empty quotes do not add a term.
        Assert.Equal(["Both", "Path", "Scattered"], await VideoTitles(db, "\"\" \" - \" velvet dahlia"));
    }

    [Theory]
    [InlineData("\"the well-worn harness\"")]
    [InlineData("\"well worn harness\"")]
    [InlineData("\"it's the\"")]
    [InlineData("\"harness (vol.2)\"")]
    [InlineData("\"harness \\ (vol.2)\"")]
    public async Task Videos_PunctuationInsideAPhraseIsAccepted(string query)
    {
        await using var db = database.CreateContext();
        if (!await db.Videos.AnyAsync(video => video.Title == "Punctuated", Ct))
        {
            db.Videos.Add(new Video { Title = "Punctuated", Details = "It's the well-worn harness, vol.2" });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(["Punctuated"], await VideoTitles(db, query));
    }

    [Fact]
    public async Task Videos_RelevancePutsATitleEqualToTheQuotedPhraseFirst()
    {
        await using var db = database.CreateContext();
        db.Videos.AddRange(
            new Video { Title = "Copper Lantern" },
            new Video { Title = "The Copper Lantern Returns", UpdatedAt = DateTime.UtcNow.AddDays(1) },
            new Video { Title = "Mentioned", Details = "a copper lantern", UpdatedAt = DateTime.UtcNow.AddDays(2) });
        await db.SaveChangesAsync(Ct);

        var result = await new VideoRepository(db).FindAsync(null, new FindFilter { Q = "\"copper lantern\"", Sort = "relevance" }, Ct);

        Assert.Equal(["Copper Lantern", "The Copper Lantern Returns", "Mentioned"], result.Items.Select(video => video.Title));
    }

    [Theory]
    [InlineData("\"wouldn't linger\"")]
    [InlineData("\"wouldn’t linger\"")]
    public async Task Videos_StraightAndCurlyApostrophesMatchEachOther(string query)
    {
        await using var db = database.CreateContext();
        if (!await db.Videos.AnyAsync(video => video.Title == "Straight", Ct))
        {
            db.Videos.AddRange(
                new Video { Title = "Straight", Details = "She wouldn't linger." },
                new Video { Title = "Curly", Details = "She wouldn’t linger." });
            await db.SaveChangesAsync(Ct);
        }

        Assert.Equal(["Curly", "Straight"], await VideoTitles(db, query));
    }

    // Cove's managed PostgreSQL uses the C locale, where the server treats only ASCII letters as letters.
    [Fact]
    public async Task QuotedWordsAreCompleteNextToNonAsciiLetters()
    {
        await using var db = database.CreateContext();
        var folder = new Folder { Path = "/library/letters" };
        db.AddRange(
            new Performer { Name = "Complete", Aliases = [new() { Alias = "Zéphyr – vela" }] },
            new Performer { Name = "Accent before", Aliases = [new() { Alias = "évela" }] },
            new Performer { Name = "Accent after", Aliases = [new() { Alias = "velaé" }] },
            new Performer { Name = "Word between", Aliases = [new() { Alias = "zéphyr 東京 vela" }] },
            new Video { Title = "Complete path", Files = { VideoFile(folder, "a_vela.mp4") } },
            new Video { Title = "Longer path", Files = { VideoFile(folder, "évela.mp4") } },
            new Video { Title = "Capital", Details = "with Élodie Marlowe" });
        await db.SaveChangesAsync(Ct);
        var repository = new PerformerRepository(db);

        Assert.Equal(["Complete", "Word between"], Sorted((await repository.FindAsync(null, new FindFilter { Q = "\"vela\"" }, Ct)).Items, item => item.Name));
        Assert.Equal(["Complete"], Sorted((await repository.FindAsync(null, new FindFilter { Q = "\"zéphyr vela\"" }, Ct)).Items, item => item.Name));
        Assert.Equal(["Complete path"], await VideoTitles(db, "\"vela\""));
        Assert.Equal(["Capital"], await VideoTitles(db, "\"Élodie Marlowe\""));
    }

    [Fact]
    public async Task Relevance_PutsATitleThatContainsQuotesFirst()
    {
        await using var db = database.CreateContext();
        const string title = "The \"Tundra\" Tape";
        db.Videos.AddRange(
            new Video { Title = title },
            new Video { Title = "The Tundra Tape", UpdatedAt = DateTime.UtcNow.AddDays(-1) },
            new Video { Title = "Tape about the Tundra", UpdatedAt = DateTime.UtcNow.AddDays(1) });
        db.Images.AddRange(
            new Image { Title = title },
            new Image { Title = "The Tundra Tape", UpdatedAt = DateTime.UtcNow.AddDays(-1) },
            new Image { Title = "Tape about the Tundra", UpdatedAt = DateTime.UtcNow.AddDays(1) });
        await db.SaveChangesAsync(Ct);
        var find = new FindFilter { Q = title, Sort = "relevance" };

        Assert.Equal(title, (await new VideoRepository(db).FindAsync(null, find, Ct)).Items[0].Title);
        Assert.Equal(title, (await new ImageRepository(db).FindAsync(null, find, Ct)).Items[0].Title);
    }

    [Fact]
    public async Task NamedEntities_MatchAQuotedPhraseInTextAliasOrTag()
    {
        await using var db = database.CreateContext();
        var tag = new Tag { Name = "Indigo Meadow" };
        var apart = new Tag { Name = "Meadow of Indigo" };
        db.AddRange(
            tag, apart,
            new Tag { Name = "Tag alias", Aliases = [new() { Alias = "Old Indigo Meadow" }] },
            new Tag { Name = "Indigo Meadowlark" },
            new Performer { Name = "Text", Details = "from indigo meadow" },
            new Performer { Name = "Alias", Aliases = [new() { Alias = "Indigo Meadow" }] },
            new Performer { Name = "Tagged", PerformerTags = [new() { Tag = tag }] },
            new Performer { Name = "Apart", Details = "indigo and meadow", PerformerTags = [new() { Tag = apart }] },
            new Studio { Name = "Text", Details = "from indigo meadow" },
            new Studio { Name = "Alias", Aliases = [new() { Alias = "Indigo Meadow" }] },
            new Studio { Name = "Tagged", StudioTags = [new() { Tag = tag }] },
            new Studio { Name = "Apart", Details = "indigo and meadow", StudioTags = [new() { Tag = apart }] },
            new Group { Name = "Text", Synopsis = "from indigo meadow" },
            new Group { Name = "Tagged", GroupTags = [new() { Tag = tag }] },
            new Group { Name = "Apart", Synopsis = "indigo and meadow", GroupTags = [new() { Tag = apart }] },
            new Face { Label = "Indigo Meadow" },
            new Face { Label = "Linked", Performer = new Performer { Name = "Indigo Meadow Junior" } },
            new Face { Label = "Apart", Performer = new Performer { Name = "Indigo of Meadow" } });
        await db.SaveChangesAsync(Ct);
        var find = new FindFilter { Q = "\"indigo meadow\"" };

        Assert.Equal(["Indigo Meadow", "Tag alias"], Sorted((await new TagRepository(db).FindAsync(null, find, Ct)).Items, item => item.Name));
        Assert.Equal(["Alias", "Indigo Meadow Junior", "Tagged", "Text"], Sorted((await new PerformerRepository(db).FindAsync(null, find, Ct)).Items, item => item.Name));
        Assert.Equal(["Alias", "Tagged", "Text"], Sorted((await new StudioRepository(db).FindAsync(null, find, Ct)).Items, item => item.Name));
        Assert.Equal(["Tagged", "Text"], Sorted((await new GroupRepository(db).FindAsync(null, find, Ct)).Items, item => item.Name));
        Assert.Equal(["Indigo Meadow", "Linked"], Sorted((await new FaceRepository(db).FindAsync(null, find, Ct)).Items, item => item.Label));
    }

    [Theory]
    [InlineData("sample-12345")]
    [InlineData("sample-123")]
    [InlineData("12345")]
    [InlineData("\"sample-12345\"")]
    public async Task Lists_MatchANumberAfterAHyphen(string search)
    {
        await using var db = database.CreateContext();
        db.AddRange(
            new Face { Label = "sample-12345" },
            new Face { Label = "sample-67890" },
            new Video { Title = "sample-12345" },
            new Video { Title = "sample-67890" });
        await db.SaveChangesAsync(Ct);
        var find = new FindFilter { Q = search };

        Assert.Equal(["sample-12345"], (await new FaceRepository(db).FindAsync(null, find, Ct)).Items.Select(face => face.Label).Distinct());
        Assert.Equal(["sample-12345"], (await new VideoRepository(db).FindAsync(null, find, Ct)).Items.Select(video => video.Title).Distinct());
    }

    [Fact]
    public async Task Lists_MatchADateButNotTheStartOfItsDayOrMonth()
    {
        await using var db = database.CreateContext();
        db.AddRange(new Video { Title = "Zephyrine 2031-05-17" }, new Video { Title = "Zephyrine part-1" });
        await db.SaveChangesAsync(Ct);

        async Task<string?[]> TitlesAsync(string search)
            => (await new VideoRepository(db).FindAsync(null, new FindFilter { Q = search }, Ct)).Items.Select(video => video.Title).ToArray();

        Assert.Equal(["Zephyrine 2031-05-17"], await TitlesAsync("2031-05-17"));
        Assert.Equal(["Zephyrine 2031-05-17"], await TitlesAsync("zephyrine 17"));
        Assert.Equal(["Zephyrine part-1"], await TitlesAsync("zephyrine 1"));
    }

    [Fact]
    public async Task MediaLists_MatchAQuotedPhraseInTextRelatedNameOrPath()
    {
        await using var db = database.CreateContext();
        var folder = new Folder { Path = "/library/media" };
        var phraseFolder = new Folder { Path = "/library/Saffron_Bridge" };
        var tag = new Tag { Name = "Saffron Bridge" };
        var performer = new Performer { Name = "Person", Aliases = [new() { Alias = "Saffron Bridge" }] };
        var apart = new Performer { Name = "Bridge Saffron" };
        db.AddRange(
            new Image { Title = "Text", Details = "a saffron bridge" },
            new Image { Title = "Tagged", ImageTags = { new ImageTag { Tag = tag } } },
            new Image { Title = "Performer", ImagePerformers = { new ImagePerformer { Performer = performer } } },
            new Image { Title = "Path", Files = { new ImageFile { Basename = "saffron-bridge.jpg", Path = "/library/media/saffron-bridge.jpg", ParentFolder = folder, Format = "jpg" } } },
            new Image { Title = "Apart", Details = "saffron or bridge", ImagePerformers = { new ImagePerformer { Performer = apart } },
                Files = { new ImageFile { Basename = "bridge-saffron.jpg", Path = "/library/media/bridge-saffron.jpg", ParentFolder = folder, Format = "jpg" } } },
            new Gallery { Title = "Text", Details = "a saffron bridge" },
            new Gallery { Title = "Tagged", GalleryTags = { new GalleryTag { Tag = tag } } },
            new Gallery { Title = "Performer", GalleryPerformers = { new GalleryPerformer { Performer = performer } } },
            new Gallery { Title = "Folder", Folder = phraseFolder },
            new Gallery { Title = "Path", Files = { new GalleryFile { Basename = "saffron.bridge.zip", Path = "/library/media/saffron.bridge.zip", ParentFolder = folder } } },
            new Gallery { Title = "Apart", Details = "saffron or bridge", GalleryPerformers = { new GalleryPerformer { Performer = apart } } },
            new Audio { Title = "Text", Details = "a saffron bridge" },
            new Audio { Title = "Tagged", AudioTags = { new AudioTag { Tag = tag } } },
            new Audio { Title = "Performer", AudioPerformers = { new AudioPerformer { Performer = performer } } },
            new Audio { Title = "Path", Files = { new AudioFile { Basename = "saffron_bridge.mp3", Path = "/library/media/saffron_bridge.mp3", ParentFolder = folder, Format = "mp3" } } },
            new Audio { Title = "Apart", Details = "saffron or bridge", AudioPerformers = { new AudioPerformer { Performer = apart } } },
            new TextDocument { Title = "Text", Details = "a saffron bridge" },
            new TextDocument { Title = "Path", Files = { new TextFile { Basename = "saffron_bridge.txt", Path = "/library/media/saffron_bridge.txt", ParentFolder = folder, Format = "txt" } } },
            new TextDocument { Title = "Apart", Details = "saffron or bridge" });
        await db.SaveChangesAsync(Ct);
        var find = new FindFilter { Q = "\"saffron bridge\"", Sort = "relevance" };

        Assert.Equal(["Path", "Performer", "Tagged", "Text"], Sorted((await new ImageRepository(db).FindAsync(null, find, Ct)).Items, item => item.Title));
        Assert.Equal(["Folder", "Path", "Performer", "Tagged", "Text"], Sorted((await new GalleryRepository(db).FindAsync(null, find, Ct)).Items, item => item.Title));
        Assert.Equal(["Path", "Performer", "Tagged", "Text"], Sorted((await new AudioRepository(db).FindAsync(null, find, Ct)).Items, item => item.Title));
        Assert.Equal(["Path", "Text"], Sorted((await new TextDocumentRepository(db).FindAsync(null, find, Ct)).Items, item => item.Title));

        // The unquoted part must match the same name or path as the phrase, or the same item's text.
        var mixed = new FindFilter { Q = "\"saffron bridge\" jpg" };
        Assert.Equal(["Path"], Sorted((await new ImageRepository(db).FindAsync(null, mixed, Ct)).Items, item => item.Title));
    }

    // Above the limit, paths are tested on a column that joins the paths of all files of an image.
    [Theory]
    [InlineData(100_000)]
    [InlineData(0)]
    public async Task Images_QuotedPhraseMustBeInThePathOfOneFile(int pathThreshold)
    {
        await using var db = database.CreateContext();
        var folder = new Folder { Path = $"/marigold{pathThreshold}" };
        ImageFile File(string name) => new() { Basename = name, ParentFolder = folder, Format = "jpg" };
        db.Images.AddRange(
            new Image { Title = "One file", Files = { File("velvet_canyon.jpg") } },
            new Image { Title = "One of two", Files = { File("a-other.jpg"), File("velvet-canyon-2.jpg") } },
            new Image { Title = "Split over two", Files = { File("a-velvet.jpg"), File("canyon-3.jpg") } },
            new Image { Title = "Reversed", Files = { File("canyon-velvet.jpg") } },
            new Image { Title = "Longer word", Files = { File("velvet-canyons.jpg") } },
            new Image { Title = "Border words in one file", Files = { File($"old-jpg-marigold{pathThreshold}.png") } },
            new Image { Title = "Repeated in one file", Files = { File($"marigold{pathThreshold}.png") } },
            new Image { Title = "Repeated over two", Files = { File($"a.marigold{pathThreshold}"), File("b.png") } },
            new Image { Title = "Whole word", Files = { File($"x-fjord{pathThreshold}.png") } },
            new Image { Title = "Start of a word", Files = { File($"fjord{pathThreshold}s.png") } });
        await db.SaveChangesAsync(Ct);
        var repository = new ImageRepository(db) { PathSubqueryThreshold = pathThreshold };

        async Task<string[]> Titles(string query)
            => Sorted((await repository.FindAsync(null, new FindFilter { Q = query }, Ct)).Items, image => image.Title);

        Assert.Equal(["One file", "One of two"], await Titles($"\"velvet canyon\" marigold{pathThreshold}"));
        // The end of one path and the start of the next are not adjacent.
        Assert.Equal(["Border words in one file"], await Titles($"\"jpg marigold{pathThreshold}\""));
        Assert.Equal(["Repeated in one file"], await Titles($"\"marigold{pathThreshold} marigold{pathThreshold}\""));
        Assert.Equal(["Whole word"], await Titles($"\"fjord{pathThreshold}\""));
        Assert.Equal(["Longer word", "One file", "One of two", "Reversed"], await Titles($"velvet canyon marigold{pathThreshold}"));
    }

    private static VideoFile VideoFile(Folder folder, string name)
        => new() { Basename = name, Path = $"{folder.Path}/{name}", ParentFolder = folder, Format = "mp4" };

    private static string[] Sorted<T>(IEnumerable<T> items, Func<T, string?> name)
        => items.Select(item => name(item)!).Order(StringComparer.Ordinal).ToArray();

    private static async Task<string[]> VideoTitles(CoveContext db, string query)
    {
        var result = await new VideoRepository(db).FindAsync(null, new FindFilter { Q = query }, Ct);
        Assert.Equal(result.TotalCount, result.Items.Count);
        return Sorted(result.Items, video => video.Title);
    }
}
