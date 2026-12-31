using Cove.Api.Controllers;
using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.DTOs;
using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Cove.Core.Events;
using Cove.Core.Interfaces;
using Cove.Data;
using Cove.Data.Repositories;
using Cove.Data.Services;
using Cove.Tests.Postgres;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;

namespace Cove.Tests;

[RequiresPostgres]
public class VideoEngagementControllerTests
{
    [Fact]
    public async Task LikedAt_RespectsVideoReadAccessInPerformerFiltersAndExpressions()
    {
        await using var scope = await CreateContextAsync();
        var ct = TestContext.Current.CancellationToken;
        var db = scope.Context;
        var video = new Video
        {
            Title = "Restricted",
            VideoPerformers = [new VideoPerformer { Performer = new Performer { Name = "Visible" } }],
        };
        db.Add(video);
        await db.SaveChangesAsync(ct);
        scope.PrincipalAccessor.Set(CreatePrincipal(7, Permissions.PerformersRead));
        var service = new UserEngagementService(db, scope.PrincipalAccessor);
        await service.IncrementVideoLikeAsync(video.Id, ct);
        var repository = new PerformerRepository(db);
        var filter = new PerformerFilter { LikedAtCriterion = new TimestampCriterion { Modifier = CriterionModifier.NotNull } };
        Assert.Single((await repository.FindAsync(filter, null, ct)).Items);

        scope.PrincipalAccessor.Set(new CovePrincipal
        {
            UserId = 7,
            Username = "user-7",
            Kind = PrincipalKind.User,
            Roles = new HashSet<string>(),
            Permissions = new HashSet<string> { Permissions.PerformersRead },
            ReadRestrictedEntityKinds = new HashSet<string> { EntityKinds.Performer },
        });
        Assert.Single((await repository.FindAsync(null, null, ct)).Items);
        Assert.Empty((await repository.FindAsync(filter, null, ct)).Items);
        var expression = new FilterExpression<PerformerFilter> { Children = [new() { Filter = filter }] };
        Assert.Empty((await repository.FindAsync(null, null, ct, expression)).Items);
    }

    [Fact]
    public async Task LikedAt_AttributesEachRemainingVideoLikeToPerformersAndGalleryImagesOnlyToGalleries()
    {
        await using var scope = await CreateContextAsync();
        var ct = TestContext.Current.CancellationToken;
        var db = scope.Context;
        var performer = new Performer { Name = "Credit" };
        var gallery = new Gallery { Title = "Collection" };
        var video = new Video
        {
            Title = "Video",
            VideoPerformers = [new VideoPerformer { Performer = performer }],
            VideoGalleries = [new VideoGallery { Gallery = gallery }],
        };
        var image = new Image
        {
            Title = "Image",
            ImagePerformers = [new ImagePerformer { Performer = performer }],
            ImageGalleries = [new ImageGallery { Gallery = gallery }],
        };
        db.AddRange(video, image);
        await db.SaveChangesAsync(ct);
        void SignIn(int id) => scope.PrincipalAccessor.Set(CreatePrincipal(id, Permissions.ImagesRead, Permissions.PerformersRead, Permissions.GalleriesRead));
        SignIn(7);
        var service = new UserEngagementService(db, scope.PrincipalAccessor);
        var october = new DateTime(2024, 10, 1, 0, 0, 0, DateTimeKind.Utc);
        var range = new TimestampCriterion
        {
            Modifier = CriterionModifier.Between, Value = october.ToString("o"), Value2 = october.AddDays(30).ToString("o"),
        };
        var performers = new PerformerRepository(db);
        var galleries = new GalleryRepository(db);
        async Task Check(int performerCount, int galleryCount)
        {
            var credits = await performers.FindAsync(new PerformerFilter { LikedAtCriterion = range }, null, ct);
            var collections = await galleries.FindAsync(new GalleryFilter { LikedAtCriterion = range }, null, ct);
            Assert.Equal(performerCount, credits.TotalCount);
            Assert.Equal(galleryCount, collections.TotalCount);
            Assert.Equal(performerCount, credits.Items.Count);
            Assert.Equal(galleryCount, collections.Items.Count);
        }

        await service.AddHistoricalVideoLikeAsync(video.Id, october, ct);
        await service.AddHistoricalVideoLikeAsync(video.Id, october.AddDays(2), ct);
        await service.AddHistoricalVideoLikeAsync(video.Id, october.AddMonths(1), ct);
        await Check(1, 1);
        SignIn(9);
        await Check(0, 0);
        SignIn(7);
        range.Modifier = CriterionModifier.NotBetween;
        await Check(0, 0);
        range.Modifier = CriterionModifier.Between;
        await service.DeleteLikeAtAsync(AffinityHostType.Video, video.Id, october, ct);
        await Check(1, 1);
        await service.DeleteLikeAtAsync(AffinityHostType.Video, video.Id, october.AddDays(2), ct);
        await Check(0, 0);
        await service.AddHistoricalLikeAsync(AffinityHostType.Image, image.Id, october, ct);
        await Check(0, 1);
        await service.AddHistoricalVideoLikeAsync(video.Id, october, ct);
        await Check(1, 1);
        await service.ResetVideoLikeAsync(video.Id, ct);
        await Check(0, 1);
        await service.ResetImageLikeAsync(image.Id, ct);
        await Check(0, 0);
        range.Modifier = CriterionModifier.IsNull;
        await Check(1, 1);
    }

    [Fact]
    public async Task LikedAt_DistinguishesMediaWithTheSameIdAndCombinesWithLikes()
    {
        await using var scope = await CreateContextAsync();
        var ct = TestContext.Current.CancellationToken;
        var db = scope.Context;
        db.Images.Add(new Image { Id = 1, Title = "Image" });
        db.Audios.Add(new Audio { Id = 1, Title = "Audio" });
        db.TextDocuments.Add(new TextDocument { Id = 1, Title = "Text" });
        await db.SaveChangesAsync(ct);
        scope.PrincipalAccessor.Set(CreatePrincipal(7, Permissions.ImagesRead, Permissions.AudiosRead, Permissions.TextsRead));
        var service = new UserEngagementService(db, scope.PrincipalAccessor);
        var day = new DateTime(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        await service.AddHistoricalLikeAsync(AffinityHostType.Image, 1, day, ct);
        await service.AddHistoricalLikeAsync(AffinityHostType.Audio, 1, day.AddDays(1), ct);
        await service.AddHistoricalLikeAsync(AffinityHostType.Text, 1, day.AddDays(2), ct);

        TimestampCriterion At(int offset) => new() { Value = day.AddDays(offset).ToString("o") };
        var images = new ImageRepository(db);
        var filter = new ImageFilter { LikedAtCriterion = At(0), LikeCounterCriterion = new IntCriterion { Value = 1 } };
        Assert.Equal(1, (await images.FindAsync(filter, null, ct)).TotalCount);
        filter.LikeCounterCriterion.Value = 2;
        Assert.Equal(0, (await images.FindAsync(filter, null, ct)).TotalCount);
        var audio = await AudioFilterQuery.BuildAsync(db, new AudioFilter { LikedAtCriterion = At(1) }, null, ct: ct);
        var texts = await TextDocumentFilterQuery.BuildAsync(db, new TextDocumentFilter { LikedAtCriterion = At(2) }, null, ct: ct);
        Assert.True(await audio.AnyAsync(ct));
        Assert.True(await texts.AnyAsync(ct));
        Assert.False(await (await TextDocumentFilterQuery.BuildAsync(db, new TextDocumentFilter { LikedAtCriterion = At(1) }, null, ct: ct)).AnyAsync(ct));
    }

    [Fact]
    public async Task LikedAt_MatchesAnyRemainingExplicitLikeForCurrentUser()
    {
        await using var scope = await CreateContextAsync();
        var ct = TestContext.Current.CancellationToken;
        var db = scope.Context;
        var video = new Video { Title = "History" };
        db.Videos.Add(video);
        await db.SaveChangesAsync(ct);
        var service = new UserEngagementService(db, scope.PrincipalAccessor);
        var repository = new VideoRepository(db);
        var day = new DateTime(2024, 3, 1, 0, 0, 0, DateTimeKind.Utc);
        async Task<int> Count(CriterionModifier modifier, DateTime? start = null, DateTime? end = null)
        {
            var filter = new VideoFilter
            {
                LikedAtCriterion = new TimestampCriterion { Modifier = modifier, Value = start?.ToString("o") ?? "", Value2 = end?.ToString("o") },
            };
            return (await repository.FindAsync(filter, null, ct)).TotalCount;
        }

        scope.PrincipalAccessor.Set(CreatePrincipal(9));
        await service.AddHistoricalVideoLikeAsync(video.Id, day.AddDays(2), ct);
        scope.PrincipalAccessor.Set(CreatePrincipal(7));
        db.Interactions.Add(new Interaction
        {
            UserId = 7, HostType = InteractionHostType.Video, HostId = video.Id,
            Kind = InteractionKind.DerivedLike, At = day,
        });
        await db.SaveChangesAsync(ct);
        Assert.Equal(0, await Count(CriterionModifier.NotNull));
        await service.AddHistoricalVideoLikeAsync(video.Id, day, ct);
        Assert.Equal(1, await Count(CriterionModifier.Between, day, day.AddDays(1)));
        Assert.Equal(1, await Count(CriterionModifier.Between, day.AddDays(-1), day));
        await service.AddHistoricalVideoLikeAsync(video.Id, day.AddSeconds(-1), ct);
        Assert.Equal(1, await Count(CriterionModifier.LessThan, day));
        Assert.Equal(0, await Count(CriterionModifier.GreaterThan, day));
        await service.AddHistoricalVideoLikeAsync(video.Id, day.AddDays(3), ct);
        Assert.Equal(1, await Count(CriterionModifier.Equals, day));
        Assert.Equal(0, await Count(CriterionModifier.NotEquals, day));
        Assert.Equal(1, await Count(CriterionModifier.Between, day.AddDays(1), day));
        Assert.Equal(0, await Count(CriterionModifier.NotBetween, day, day.AddDays(1)));
        // Likes straddle the range, but only another user liked inside it.
        Assert.Equal(0, await Count(CriterionModifier.Between, day.AddDays(1), day.AddDays(2)));
        Assert.Equal(1, await Count(CriterionModifier.NotBetween, day.AddDays(1), day.AddDays(2)));
        await service.DeleteLikeAtAsync(AffinityHostType.Video, video.Id, day, ct);
        Assert.Equal(0, await Count(CriterionModifier.Between, day, day.AddDays(1)));
        Assert.Equal(1, await Count(CriterionModifier.NotNull));
        await service.DecrementVideoLikeAsync(video.Id, ct);
        Assert.Equal(0, await Count(CriterionModifier.GreaterThan, day));
        Assert.Equal(1, await Count(CriterionModifier.LessThan, day));
        await service.ResetVideoLikeAsync(video.Id, ct);
        Assert.Equal(1, await Count(CriterionModifier.IsNull));
        Assert.Equal(1, await Count(CriterionModifier.NotEquals, day));
        Assert.Equal(1, await Count(CriterionModifier.NotBetween, day, day.AddDays(1)));
        await service.AddHistoricalVideoLikeAsync(video.Id, day.AddDays(1), ct);
        Assert.Equal(1, await Count(CriterionModifier.GreaterThan, day));
        Assert.Equal(0, await Count(CriterionModifier.Equals, day));
    }

    [Fact]
    public async Task DirectMediaLikes_RecordHistoryForImagesAudiosAndTexts()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var principalAccessor = scope.PrincipalAccessor;
        context.Images.Add(new Image { Title = "Liked Image" });
        context.Audios.Add(new Audio { Title = "Liked Audio" });
        context.TextDocuments.Add(new TextDocument { Title = "Liked Text" });
        context.Performers.Add(new Performer { Name = "Aggregate Performer" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        principalAccessor.Set(CreatePrincipal(7, Permissions.ImagesRead, Permissions.AudiosRead, Permissions.TextsRead, Permissions.PerformersRead));
        var service = new UserEngagementService(context, principalAccessor);
        var historicalAt = new DateTime(2022, 7, 3, 12, 0, 0, DateTimeKind.Utc);

        foreach (var (hostType, hostId) in new[]
        {
            (AffinityHostType.Image, await context.Images.Select(item => item.Id).SingleAsync(cancellationToken: TestContext.Current.CancellationToken)),
            (AffinityHostType.Audio, await context.Audios.Select(item => item.Id).SingleAsync(cancellationToken: TestContext.Current.CancellationToken)),
            (AffinityHostType.Text, await context.TextDocuments.Select(item => item.Id).SingleAsync(cancellationToken: TestContext.Current.CancellationToken)),
        })
        {
            var snapshot = await service.IncrementLikeAsync(hostType, hostId, CancellationToken.None);
            Assert.Equal(1, snapshot!.LikeCount);
            snapshot = await service.AddHistoricalLikeAsync(hostType, hostId, historicalAt, CancellationToken.None);
            Assert.Equal(2, snapshot!.LikeCount);

            var history = await service.GetHistoryAsync(hostType, hostId, CancellationToken.None);
            Assert.Equal(2, history!.LikeHistory.Count);
            Assert.Contains(historicalAt.ToString("o"), history.LikeHistory);

            snapshot = await service.DeleteLikeAtAsync(hostType, hostId, historicalAt, CancellationToken.None);
            Assert.Equal(1, snapshot!.LikeCount);
            history = await service.GetHistoryAsync(hostType, hostId, CancellationToken.None);
            Assert.DoesNotContain(historicalAt.ToString("o"), history!.LikeHistory);
            Assert.Single(history.LikeHistory);
        }

        var performerId = await context.Performers.Select(item => item.Id).SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Null(await service.IncrementLikeAsync(AffinityHostType.Performer, performerId, CancellationToken.None));
    }

    [Fact]
    public async Task DeleteLikeAt_RemovesOnlyTheSelectedVideoLike()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var principalAccessor = scope.PrincipalAccessor;
        context.Videos.Add(new Video { Title = "Selected Like Video" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var videoId = await context.Videos.Select(video => video.Id).SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
        principalAccessor.Set(CreatePrincipal(7));
        var service = new UserEngagementService(context, principalAccessor);
        var firstAt = new DateTime(2022, 4, 3, 14, 30, 0, DateTimeKind.Utc);
        var selectedAt = firstAt.AddDays(1);
        await service.AddHistoricalVideoLikeAsync(videoId, firstAt, TestContext.Current.CancellationToken);
        await service.AddHistoricalVideoLikeAsync(videoId, selectedAt, TestContext.Current.CancellationToken);

        var snapshot = await service.DeleteLikeAtAsync(AffinityHostType.Video, videoId, selectedAt, TestContext.Current.CancellationToken);

        Assert.Equal(1, snapshot!.LikeCount);
        var history = await service.GetVideoHistoryAsync(videoId, TestContext.Current.CancellationToken);
        Assert.Equal(firstAt.ToString("o"), Assert.Single(history!.LikeHistory));
    }

    [Fact]
    public async Task AddHistoricalLike_UsesRequestedTimestampAndIncrementsCount()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var principalAccessor = scope.PrincipalAccessor;
        context.Videos.Add(new Video { Title = "Historical Like Video" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var videoId = await context.Videos.Select(video => video.Id).SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
        principalAccessor.Set(CreatePrincipal(7));
        var controller = CreateVideosController(context, principalAccessor);
        var historicalAt = new DateTime(2022, 4, 3, 14, 30, 0, DateTimeKind.Utc);

        var result = await controller.AddHistoricalLike(videoId, new HistoricalLikeDto(historicalAt), CancellationToken.None);

        var ok = Assert.IsType<OkObjectResult>(result.Result);
        Assert.Equal(1, Assert.IsType<int>(ok.Value));
        var history = await new UserEngagementService(context, principalAccessor).GetVideoHistoryAsync(videoId, TestContext.Current.CancellationToken);
        Assert.Equal(historicalAt.ToString("o"), Assert.Single(history!.LikeHistory));
    }

    [Fact]
    public async Task EngagementMutations_EmitTraceSummaries()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var principalAccessor = scope.PrincipalAccessor;

        context.Videos.Add(new Video { Title = "Traceable Video" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var videoId = await context.Videos.Select(video => video.Id).SingleAsync(cancellationToken: TestContext.Current.CancellationToken);

        principalAccessor.Set(CreatePrincipal(7));
        var logger = new RecordingLogger<UserEngagementService>();
        var service = new UserEngagementService(context, principalAccessor, logger: logger);

        Assert.True(await service.RecordInteractionAsync(
            InteractionHostType.Video,
            videoId,
            InteractionKind.OpenDetail,
            cancellationToken: CancellationToken.None));
        Assert.NotNull(await service.SetFavoriteAsync(
            AffinityHostType.Video,
            videoId,
            true,
            CancellationToken.None));
        Assert.NotNull(await service.SetBookmarkedAsync(
            AffinityHostType.Video,
            videoId,
            true,
            CancellationToken.None));
        Assert.NotNull(await service.IncrementVideoLikeAsync(videoId, CancellationToken.None));
        Assert.NotNull(await service.SetVideoRatingAsync(
            videoId,
            80,
            cancellationToken: CancellationToken.None));
        Assert.True(await service.RecordPlaybackIntervalsAsync(new PlaybackIntervalsRequestDto(
            "video",
            videoId,
            Guid.NewGuid(),
            120,
            12,
            "paused",
            [new PlaybackIntervalInputDto(5, 12)],
            Surface: "videoDetail"), CancellationToken.None));

        Assert.Contains(logger.Entries, entry =>
            entry is { Level: LogLevel.Trace, EventId.Id: 2701 }
            && entry.Message.Contains($"Recorded OpenDetail interaction for Video {videoId}", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, entry =>
            entry is { Level: LogLevel.Trace, EventId.Id: 2702 }
            && entry.Message.Contains($"Set favorite for Video {videoId} to True", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, entry =>
            entry is { Level: LogLevel.Trace, EventId.Id: 2704 }
            && entry.Message.Contains($"Updated like count for Video {videoId}; operation=incremented, count=1", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, entry =>
            entry is { Level: LogLevel.Trace, EventId.Id: 2705 }
            && entry.Message.Contains($"Recorded playback for Video {videoId}; state=Paused, submittedIntervals=1, acceptedIntervals=1", StringComparison.Ordinal)
            && entry.Message.Contains("addedWatchedSeconds=7", StringComparison.Ordinal)
            && entry.Message.Contains("surface=videoDetail", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, entry =>
            entry is { Level: LogLevel.Trace, EventId.Id: 2703 }
            && entry.Message.Contains($"Set bookmark for Video {videoId} to True", StringComparison.Ordinal));
        Assert.Contains(logger.Entries, entry =>
            entry is { Level: LogLevel.Trace, EventId.Id: 2706 }
            && entry.Message.Contains($"Applied RatingCreated rating for Video {videoId}; aspect=overall, value=80", StringComparison.Ordinal));
    }

    [Fact]
    public async Task GetById_ReturnsTheFileStreamDetails()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var folder = new Folder { Path = "/library" };
        var video = new Video { Title = "Probed Video" };
        video.Files.Add(new VideoFile
        {
            Basename = "probed.mp4",
            ParentFolder = folder,
            Format = "mp4",
            VideoCodec = "hevc",
            Width = 7680,
            Height = 3840,
            Duration = 60,
            ProbeMetadata = new VideoFileProbeMetadata
            {
                ProbeVersion = 3,
                VideoCodecTag = "hvc1",
                VideoProfile = "Main",
                VideoLevel = 183,
                BitDepth = 8,
                IndexAtStart = true,
                AudioTracks = [new VideoFileAudioTrack { Codec = "aac", Channels = 2, Language = "eng", IsDefault = true, IsOriginal = true, IsVisualImpaired = true }],
                SubtitleTracks = [new VideoFileSubtitleTrack { Codec = "mov_text", IsForced = true, IsCommentary = true, IsDub = true, IsHearingImpaired = true }],
            },
        });
        context.Videos.Add(video);
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        context.ChangeTracker.Clear();
        scope.PrincipalAccessor.Set(CreatePrincipal(7));

        var result = await CreateVideosController(context, scope.PrincipalAccessor).GetById(video.Id, CancellationToken.None);

        var dto = Assert.IsType<VideoDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        var probe = Assert.Single(dto.Files).Probe;
        Assert.NotNull(probe);
        Assert.Equal((3, "hvc1", "Main", 183, 8, true), (probe.ProbeVersion, probe.VideoCodecTag, probe.VideoProfile, probe.VideoLevel, probe.BitDepth, probe.IndexAtStart));
        var track = Assert.Single(probe.AudioTracks!);
        Assert.Equal(("aac", 2, "eng", true), (track.Codec, track.Channels, track.Language, track.IsDefault));
        Assert.Equal((false, false, true, false, true), (track.IsCommentary, track.IsDub, track.IsOriginal, track.IsHearingImpaired, track.IsVisualImpaired));
        var subtitle = Assert.Single(probe.SubtitleTracks!);
        Assert.Equal(("mov_text", false, true), (subtitle.Codec, subtitle.IsDefault, subtitle.IsForced));
        Assert.Equal((true, true, false, true, false), (subtitle.IsCommentary, subtitle.IsDub, subtitle.IsOriginal, subtitle.IsHearingImpaired, subtitle.IsVisualImpaired));

        // Version 2 could take a chapter list for a subtitle track, so its mov_text lists are not shown.
        var stored = await context.VideoFiles.SingleAsync(TestContext.Current.CancellationToken);
        stored.ProbeMetadata.ProbeVersion = 2;
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        context.ChangeTracker.Clear();
        result = await CreateVideosController(context, scope.PrincipalAccessor).GetById(video.Id, CancellationToken.None);
        dto = Assert.IsType<VideoDto>(Assert.IsType<OkObjectResult>(result.Result).Value);
        Assert.Null(Assert.Single(dto.Files).Probe!.SubtitleTracks);
    }

    [Fact]
    public async Task History_HidesWatchedRunsShorterThanTwoSecondsButKeepsThemInTotals()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var principalAccessor = scope.PrincipalAccessor;

        context.Videos.Add(new Video { Title = "Seeked Video" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var videoId = await context.Videos.Select(video => video.Id).SingleAsync(cancellationToken: TestContext.Current.CancellationToken);

        var videosController = CreateVideosController(context, principalAccessor);
        var playbackController = CreatePlaybackController(context, principalAccessor);
        principalAccessor.Set(CreatePrincipal(7));
        var sessionId = Guid.NewGuid();

        // Two touching keepalive chunks (one real watch whose tail chunk is short), then the sub-second runs
        // that holding an arrow key leaves between seeks, then a run of exactly 2s.
        Assert.IsType<NoContentResult>(await playbackController.RecordIntervals(new PlaybackIntervalsRequestDto(
            "video", videoId, sessionId, 600.0, 202.0, "paused",
            [
                new PlaybackIntervalInputDto(10.0, 20.0),
                new PlaybackIntervalInputDto(20.0, 21.5),
                new PlaybackIntervalInputDto(100.0, 100.4),
                new PlaybackIntervalInputDto(105.0, 105.3),
                new PlaybackIntervalInputDto(110.0, 111.9),
                new PlaybackIntervalInputDto(200.0, 202.0),
            ]), CancellationToken.None));

        var historyResult = await videosController.GetHistory(videoId, CancellationToken.None);
        var history = Assert.IsType<VideoHistoryDto>(Assert.IsType<OkObjectResult>(historyResult.Result).Value);

        Assert.Collection(history.AllTimeWatchedIntervals!,
            run => { Assert.Equal(10.0, run.StartSec); Assert.Equal(21.5, run.EndSec); },
            run => { Assert.Equal(200.0, run.StartSec); Assert.Equal(202.0, run.EndSec); });
        var session = Assert.Single(history.Sessions!);
        Assert.Equal(2, session.Intervals.Count);
        // The hidden fragments are still watched time: 11.5 + 0.4 + 0.3 + 1.9 + 2.0.
        Assert.Equal(16.1, history.TotalDistinctWatchedSec!.Value, precision: 5);
    }

    [Fact]
    public async Task VideoActivityAndRating_AreScopedToCurrentUser()
    {
        await using var scope = await CreateContextAsync();
        var context = scope.Context;
        var principalAccessor = scope.PrincipalAccessor;

        context.Videos.Add(new Video { Title = "Scoped Video" });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        var videoId = await context.Videos.Select(video => video.Id).SingleAsync(cancellationToken: TestContext.Current.CancellationToken);

        var videosController = CreateVideosController(context, principalAccessor);
        var playbackController = CreatePlaybackController(context, principalAccessor);

        principalAccessor.Set(CreatePrincipal(7));
        var sessionId = Guid.NewGuid();

        // Record a play (view count)
        Assert.IsType<NoContentResult>(await videosController.RecordPlay(videoId, CancellationToken.None));

        // Send first set of intervals: watched 42.5–48.0 (5.5s), paused
        Assert.IsType<NoContentResult>(await playbackController.RecordIntervals(new PlaybackIntervalsRequestDto(
            "video", videoId, sessionId, 120.0, 48.0, "paused",
            [new PlaybackIntervalInputDto(42.5, 48.0)]), CancellationToken.None));

        // Send second set: watched 66.0–120.0 (54.0s), ended. Total distinct watched = 59.5s of 120s (49.6%),
        // above the 45% completion ratio → IsCompleted = true (coverage-based, independent of end position).
        Assert.IsType<NoContentResult>(await playbackController.RecordIntervals(new PlaybackIntervalsRequestDto(
            "video", videoId, sessionId, 120.0, 120.0, "ended",
            [new PlaybackIntervalInputDto(66.0, 120.0)]), CancellationToken.None));

        var incrementResult = await videosController.IncrementLike(videoId, CancellationToken.None);
        var incrementOk = Assert.IsType<OkObjectResult>(incrementResult.Result);
        Assert.Equal(1, Assert.IsType<int>(incrementOk.Value));

        var ratingResult = await videosController.SetRating(videoId, new VideoRatingDto(88), CancellationToken.None);
        var ratingOk = Assert.IsType<OkObjectResult>(ratingResult.Result);
        Assert.Equal(88, Assert.IsType<int>(ratingOk.Value));

        var audioRatingResult = await videosController.SetRating(videoId, new VideoRatingDto(35, "audio"), CancellationToken.None);
        var audioRatingOk = Assert.IsType<OkObjectResult>(audioRatingResult.Result);
        Assert.Equal(88, Assert.IsType<int>(audioRatingOk.Value));

        var ratingsResult = await videosController.GetRatings(videoId, CancellationToken.None);
        var ratingsOk = Assert.IsType<OkObjectResult>(ratingsResult.Result);
        var ratingsDto = Assert.IsType<EntityRatingsDto>(ratingsOk.Value);
        Assert.Equal(88, ratingsDto.Ratings["overall"]);
        Assert.Equal(35, ratingsDto.Ratings["audio"]);

        var userOneResult = await videosController.GetById(videoId, CancellationToken.None);
        var userOneOk = Assert.IsType<OkObjectResult>(userOneResult.Result);
        var userOneVideo = Assert.IsType<VideoDto>(userOneOk.Value);
        var userOneSnapshot = await new UserEngagementService(context, principalAccessor).GetSnapshotAsync(AffinityHostType.Video, videoId, CancellationToken.None);
        Assert.NotNull(userOneSnapshot);
        Assert.Equal(88, userOneSnapshot.Rating);
        Assert.Equal(0.0, userOneSnapshot.ResumeTime);
        Assert.Equal(59.5, userOneSnapshot.PlayDuration, precision: 5);  // 5.5 + 54.0
        Assert.Equal(2, userOneSnapshot.PlayCount);
        Assert.Equal(1, userOneSnapshot.LikeCount);

        var historyResult = await videosController.GetHistory(videoId, CancellationToken.None);
        var historyOk = Assert.IsType<OkObjectResult>(historyResult.Result);
        var history = Assert.IsType<VideoHistoryDto>(historyOk.Value);
        Assert.Single(history.PlayHistory);
        Assert.Single(history.LikeHistory);
        Assert.NotNull(history.AllTimeWatchedIntervals);
        Assert.Equal(2, history.AllTimeWatchedIntervals!.Count);
        Assert.Equal(42.5, history.AllTimeWatchedIntervals[0].StartSec);
        Assert.Equal(48.0, history.AllTimeWatchedIntervals[0].EndSec);
        Assert.Equal(66.0, history.AllTimeWatchedIntervals[1].StartSec);
        Assert.Equal(120.0, history.AllTimeWatchedIntervals[1].EndSec);
        Assert.Equal(59.5, history.TotalDistinctWatchedSec!.Value, precision: 5);
        Assert.NotNull(history.Sessions);
        var sessionHistory = Assert.Single(history.Sessions!);
        Assert.Equal(sessionId, sessionHistory.SessionId);
        Assert.True(sessionHistory.IsCompleted);
        Assert.Equal(59.5, sessionHistory.TotalWatchedSec, precision: 5);
        Assert.Equal(2, sessionHistory.Intervals.Count);

        context.ChangeTracker.Clear();
        principalAccessor.Set(CreatePrincipal(9));

        var userTwoResult = await videosController.GetById(videoId, CancellationToken.None);
        var userTwoOk = Assert.IsType<OkObjectResult>(userTwoResult.Result);
        var userTwoVideo = Assert.IsType<VideoDto>(userTwoOk.Value);
        var userTwoSnapshot = await new UserEngagementService(context, principalAccessor).GetSnapshotAsync(AffinityHostType.Video, videoId, CancellationToken.None);
        Assert.NotNull(userTwoSnapshot);
        Assert.Null(userTwoSnapshot.Rating);
        Assert.Equal(0d, userTwoSnapshot.ResumeTime);
        Assert.Equal(0d, userTwoSnapshot.PlayDuration);
        Assert.Equal(0, userTwoSnapshot.PlayCount);
        Assert.Equal(0, userTwoSnapshot.LikeCount);

        var userTwoRatingsResult = await videosController.GetRatings(videoId, CancellationToken.None);
        var userTwoRatingsOk = Assert.IsType<OkObjectResult>(userTwoRatingsResult.Result);
        var userTwoRatingsDto = Assert.IsType<EntityRatingsDto>(userTwoRatingsOk.Value);
        Assert.Empty(userTwoRatingsDto.Ratings);

        var affinityRows = await context.UserEntityAffinities.IgnoreQueryFilters().ToListAsync(cancellationToken: TestContext.Current.CancellationToken);
        var affinity = Assert.Single(affinityRows);
        Assert.Equal(7, affinity.UserId);
        Assert.Equal(2, affinity.ViewCount);
        Assert.Equal(1, affinity.LikeCount);
        Assert.Equal(1, affinity.CompleteCount);
        Assert.Equal(59.5, affinity.TotalConsumedSec, precision: 5);

        var playbackSessions = await context.PlaybackSessions.IgnoreQueryFilters().ToListAsync(cancellationToken: TestContext.Current.CancellationToken);
        var playbackSession = Assert.Single(playbackSessions);
        Assert.Equal(7, playbackSession.UserId);
        Assert.Equal(InteractionHostType.Video, playbackSession.HostType);
        Assert.Equal(videoId, playbackSession.HostId);
        Assert.Equal(sessionId, playbackSession.SessionId);
        Assert.True(playbackSession.IsCompleted);
        Assert.Equal(59.5, playbackSession.TotalWatchedSec, precision: 5);
        Assert.Equal(120.0, playbackSession.LastPositionSec);

        var playbackIntervals = await context.PlaybackIntervals.IgnoreQueryFilters().OrderBy(iv => iv.StartSec).ToListAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, playbackIntervals.Count);
        Assert.Equal(playbackSession.Id, playbackIntervals[0].PlaybackSessionId);
        Assert.Equal(7, playbackIntervals[0].UserId);
        Assert.Equal(42.5, playbackIntervals[0].StartSec);
        Assert.Equal(48.0, playbackIntervals[0].EndSec);
        Assert.Equal(66.0, playbackIntervals[1].StartSec);
        Assert.Equal(120.0, playbackIntervals[1].EndSec);

        var ratingRows = await context.Ratings.IgnoreQueryFilters().OrderBy(rating => rating.Aspect).ToListAsync(cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(2, ratingRows.Count);
        Assert.Collection(
            ratingRows,
            rating =>
            {
                Assert.Equal(7, rating.UserId);
                Assert.Equal("audio", rating.Aspect);
                Assert.Equal(35, rating.Value);
            },
            rating =>
            {
                Assert.Equal(7, rating.UserId);
                Assert.Equal("overall", rating.Aspect);
                Assert.Equal(88, rating.Value);
            });

        // Play dates are each user's own: user two neither sees user one's play nor removes it.
        Assert.Empty((await GetHistoryAsync(videosController, videoId)).PlayHistory);
        // A date given to user two on upgrade has no affinity row beside it; -1 still removes it.
        context.Add(new VideoPlayHistory { VideoId = videoId, UserId = 9, PlayedAt = DateTime.UtcNow });
        await context.SaveChangesAsync(TestContext.Current.CancellationToken);
        Assert.Single((await GetHistoryAsync(videosController, videoId)).PlayHistory);
        Assert.IsType<NoContentResult>(await videosController.DeletePlay(videoId, CancellationToken.None));
        Assert.Empty((await GetHistoryAsync(videosController, videoId)).PlayHistory);
        Assert.IsType<NoContentResult>(await videosController.ResetPlayCount(videoId, CancellationToken.None));
        var playDate = Assert.Single(await context.Set<VideoPlayHistory>().IgnoreQueryFilters().ToListAsync(TestContext.Current.CancellationToken));
        Assert.Equal(7, playDate.UserId);

        context.ChangeTracker.Clear();
        // A caller without a user, such as a background job, neither sees nor records play dates.
        principalAccessor.Set(CovePrincipal.System());
        Assert.Empty((await GetHistoryAsync(videosController, videoId)).PlayHistory);
        Assert.IsType<NoContentResult>(await videosController.RecordPlay(videoId, CancellationToken.None));
        Assert.Single(await context.Set<VideoPlayHistory>().IgnoreQueryFilters().ToListAsync(TestContext.Current.CancellationToken));

        principalAccessor.Set(CreatePrincipal(7));
        Assert.Single((await GetHistoryAsync(videosController, videoId)).PlayHistory);
        await new UserEngagementService(context, principalAccessor).ResetAllActivityAsync(TestContext.Current.CancellationToken);
        Assert.Empty(await context.Set<VideoPlayHistory>().IgnoreQueryFilters().ToListAsync(TestContext.Current.CancellationToken));
    }

    private static async Task<VideoHistoryDto> GetHistoryAsync(VideosController controller, int videoId)
        => Assert.IsType<VideoHistoryDto>(Assert.IsType<OkObjectResult>((await controller.GetHistory(videoId, CancellationToken.None)).Result).Value);

    private static VideosController CreateVideosController(CoveContext context, CurrentPrincipalAccessor principalAccessor)
    {
        var repository = new VideoRepository(context);
        var engagementService = new UserEngagementService(context, principalAccessor);
        var memoryCache = new MemoryCache(new MemoryCacheOptions());
        return new VideosController(repository, context, null!, null!, null!, memoryCache, null!, null!, engagementService, new CustomFieldService(context), new EventBus(), null, principalAccessor);
    }

    private static PlaybackController CreatePlaybackController(CoveContext context, CurrentPrincipalAccessor principalAccessor)
    {
        var engagementService = new UserEngagementService(context, principalAccessor);
        return new PlaybackController(engagementService, principalAccessor);
    }

    private static CovePrincipal CreatePrincipal(int userId, params string[] additionalPermissions) => new()
    {
        UserId = userId,
        Username = $"user-{userId}",
        Kind = PrincipalKind.User,
        Roles = new HashSet<string>(),
        Permissions = new HashSet<string>([Permissions.VideosRead, .. additionalPermissions]),
    };

    private static async Task<TestContextScope> CreateContextAsync()
    {
        var ct = TestContext.Current.CancellationToken;
        var database = await CovePostgresDatabase.CreateAsync(ct);
        var principalAccessor = new CurrentPrincipalAccessor();
        var context = new CoveContext(database.CreateOptions(), principalAccessor);
        var scope = new TestContextScope(context, database, principalAccessor);
        try
        {
            context.Users.AddRange(
                new User { Id = 7, Username = "user-7", PasswordHash = "test" },
                new User { Id = 9, Username = "user-9", PasswordHash = "test" });
            await context.SaveChangesAsync(ct);
            await database.SyncIdentitySequencesAsync(ct);
            return scope;
        }
        catch
        {
            await scope.DisposeAsync();
            throw;
        }
    }

    private sealed class TestContextScope(CoveContext context, CovePostgresDatabase database, CurrentPrincipalAccessor principalAccessor) : IAsyncDisposable
    {
        public CoveContext Context { get; } = context;

        public CurrentPrincipalAccessor PrincipalAccessor { get; } = principalAccessor;

        public async ValueTask DisposeAsync()
        {
            await Context.DisposeAsync();
            await database.DisposeAsync();
        }
    }

    private sealed class RecordingLogger<T> : ILogger<T>
    {
        public List<(LogLevel Level, EventId EventId, string Message)> Entries { get; } = [];

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(
            LogLevel logLevel,
            EventId eventId,
            TState state,
            Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Entries.Add((logLevel, eventId, formatter(state, exception)));
    }
}
