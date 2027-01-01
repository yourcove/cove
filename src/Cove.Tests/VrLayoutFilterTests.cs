using Cove.Core.Entities;
using Cove.Core.Enums;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Tests.Postgres;

namespace Cove.Tests;

public class VrLayoutFilterTests
{
    private static StringCriterion Is(string value, CriterionModifier modifier = CriterionModifier.Equals) => new() { Value = value, Modifier = modifier };

    [Fact]
    [RequiresPostgres]
    public async Task LayoutFilters_MatchDetectedAndStoredLayoutsOfVrVideosOnly()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var context = new CoveContext(database.CreateOptions());
        var folder = new Folder { Path = "/library" };
        Video Create(string title, string fileName, int width, int height, bool isVr = true) => new()
        {
            Title = title,
            IsVr = isVr,
            Files = [new VideoFile { Basename = fileName, ParentFolder = folder, Width = width, Height = height }],
        };
        var overridden = Create("overridden", "walk_180_LR.mp4", 5760, 2880);
        overridden.VrProjection = VrProjection.Fisheye;
        overridden.VrFieldOfView = 190;
        overridden.VrStereoMode = VrStereoMode.SideBySide;
        var parent = Create("mkx", "beach_MKX200.mp4", 5760, 2880);
        context.Videos.AddRange(
            Create("half dome", "forest_180_LR.mp4", 5760, 2880),
            Create("sphere", "city_360_TB.mp4", 4096, 4096),
            Create("film", "Film.HSBS.mkv", 1920, 1080),
            Create("ordinary", "city_360_TB (2).mp4", 4096, 4096, isVr: false),
            overridden,
            parent,
            new Video { Title = "clip of mkx", IsVr = true, ParentVideo = parent, ClipStartSec = 1, ClipEndSec = 2 });
        await context.SaveChangesAsync(ct);

        async Task<string[]> Titles(VideoFilter filter)
        {
            var (videos, _) = await new VideoRepository(context).FindAsync(filter, new FindFilter { PerPage = 50 }, ct);
            return videos.Select(video => video.Title!).Order(StringComparer.Ordinal).ToArray();
        }

        Assert.Equal(["overridden"], await Titles(new() { VrProjectionCriterion = Is("fisheye") }));
        Assert.Equal(["clip of mkx", "mkx"], await Titles(new() { VrProjectionCriterion = Is("mkx200") }));
        Assert.Equal(["clip of mkx", "film", "mkx"], await Titles(new() { VrProjectionCriterion = Is("^(?:mkx200|flat)$", CriterionModifier.MatchesRegex) }));
        // Leaving a projection out still means a VR video with another one.
        Assert.Equal(["film", "half dome", "overridden", "sphere"], await Titles(new() { VrProjectionCriterion = Is("mkx200", CriterionModifier.NotEquals) }));
        Assert.Equal(["sphere"], await Titles(new() { VrStereoModeCriterion = Is("topBottom") }));
        Assert.Equal(["sphere"], await Titles(new() { VrFieldOfViewCriterion = new() { Value = 360 } }));
        // A flat screen has no field of view, so it is not "less than" anything.
        Assert.Equal(["half dome"], await Titles(new() { VrFieldOfViewCriterion = new() { Value = 190, Modifier = CriterionModifier.LessThan } }));
        Assert.Equal(["overridden"], await Titles(new() { VrLayoutSetCriterion = new() { Value = true } }));
        Assert.Equal(["clip of mkx", "film", "half dome", "mkx", "sphere"], await Titles(new() { VrLayoutSetCriterion = new() { Value = false } }));
        Assert.Equal(["half dome"], await Titles(new()
        {
            VrProjectionCriterion = Is("equirectangular"),
            VrStereoModeCriterion = Is("sideBySide"),
        }));
    }
}
