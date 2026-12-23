using Cove.ApiTests.Infrastructure;
using Cove.Core.Entities;
using Cove.Data;
using Cove.Data.Migrations;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;

namespace Cove.ApiTests.Tests.Metadata;

// The backfill is raw PostgreSQL, which the in-memory provider cannot run.
public sealed class LinkPerformerOccurrenceTagsPostgresTests
{
    [Fact]
    public async Task LinksOccurrenceTagsToTheirItemsAndRecountsThem()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await PostgreSqlTestDatabase.CreateAsync(ct);
        await using var db = new CoveContext(new DbContextOptionsBuilder<CoveContext>()
            .UseNpgsql(database.ConnectionString, options => options.UseVector())
            .Options);
        var migrations = db.GetService<IMigrationsAssembly>().Migrations.Keys.ToList();
        var id = typeof(LinkPerformerOccurrenceTagsToTheirItems).GetCustomAttributes(typeof(MigrationAttribute), false).Cast<MigrationAttribute>().Single().Id;
        await db.GetService<IMigrator>().MigrateAsync(migrations[migrations.IndexOf(id) - 1], ct);

        var worn = new Tag { Name = "Worn" };
        var both = new Tag { Name = "Already on the item" };
        var gone = new Tag { Name = "On a performer no longer there" };
        var performer = new Performer { Name = "Performer" };
        var former = new Performer { Name = "Former" };
        var video = new Video { Title = "Video", VideoTags = [new VideoTag { Tag = both }], VideoPerformers = [new VideoPerformer { Performer = performer }] };
        var image = new Image { Title = "Image", ImagePerformers = [new ImagePerformer { Performer = performer }] };
        var audio = new Audio { Title = "Audio", AudioPerformers = [new AudioPerformer { Performer = performer }] };
        var text = new TextDocument { Title = "Text", TextPerformers = [new TextPerformer { Performer = performer }] };
        var untouched = new Video { Title = "Untouched" };
        db.AddRange(worn, both, gone, former, video, image, audio, text, untouched);
        await db.SaveChangesAsync(ct);
        TagApplication Occurrence(AffinityHostType hostType, int hostId, Tag tag, Performer on, string source = "user")
            => new() { HostType = hostType, HostId = hostId, TagId = tag.Id, ContextType = "performer", ContextId = on.Id, SourceKey = source };
        db.TagApplications.AddRange(
            Occurrence(AffinityHostType.Video, video.Id, worn, performer),
            // The same tag from two sources makes one link.
            Occurrence(AffinityHostType.Video, video.Id, worn, performer, "ext:example"),
            Occurrence(AffinityHostType.Video, video.Id, both, performer),
            Occurrence(AffinityHostType.Video, video.Id, gone, former),
            Occurrence(AffinityHostType.Image, image.Id, worn, performer),
            Occurrence(AffinityHostType.Audio, audio.Id, worn, performer),
            Occurrence(AffinityHostType.Text, text.Id, worn, performer));
        await db.SaveChangesAsync(ct);

        await db.Database.MigrateAsync(ct);

        db.ChangeTracker.Clear();
        Assert.Equal(new[] { worn.Id, both.Id }.Order(), await db.Set<VideoTag>().Where(link => link.VideoId == video.Id).Select(link => link.TagId).OrderBy(tagId => tagId).ToListAsync(ct));
        Assert.Equal(new[] { worn.Id, both.Id }.Order(), (await db.Videos.SingleAsync(item => item.Id == video.Id, ct)).TagIds.Order());
        Assert.Empty((await db.Videos.SingleAsync(item => item.Id == untouched.Id, ct)).TagIds);
        Assert.Equal(worn.Id, (await db.Set<ImageTag>().SingleAsync(ct)).TagId);
        var savedImage = await db.Images.SingleAsync(ct);
        Assert.Equal([worn.Id], savedImage.TagIds);
        Assert.Equal(1, savedImage.TagCount);
        Assert.Equal(worn.Id, (await db.Set<AudioTag>().SingleAsync(ct)).TagId);
        Assert.Equal([worn.Id], (await db.Audios.SingleAsync(ct)).TagIds);
        Assert.Equal(worn.Id, (await db.Set<TextTag>().SingleAsync(ct)).TagId);
        Assert.Equal([worn.Id], (await db.TextDocuments.SingleAsync(ct)).TagIds);

        var recorded = await db.TagApplications.Where(application => application.SourceKey == "performer-occurrence").ToListAsync(ct);
        Assert.Equal(4, recorded.Count);
        Assert.All(recorded, application => Assert.True(application.TagId == worn.Id && application.ContextType == null));
        var tags = await db.Tags.ToDictionaryAsync(tag => tag.Id, ct);
        Assert.Equal((1, 1), (tags[worn.Id].VideoCount, tags[worn.Id].ImageCount));
        Assert.Equal(1, tags[both.Id].VideoCount);
        Assert.Equal(0, tags[gone.Id].VideoCount);
    }
}
