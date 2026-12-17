using Cove.Api.Services.Matching;
using Cove.Core.Entities;
using Cove.Core.Entities.Auth;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;

namespace Cove.Tests;

// What Research reads from the library about who is in a video.
public sealed class MatchEvidenceServiceTests
{
    [Fact]
    [RequiresPostgres]
    public async Task BuildAsync_ReadsThePerformersOnTheVideoAndTheFacesRecognisedInIt()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);

        int videoId;
        int assigned, confirmed, suggested, refused, unsure;
        await using (var db = database.CreateContext())
        {
            Performer Add(string name, params string[] aliases)
            {
                var performer = new Performer { Name = name };
                foreach (var alias in aliases)
                    performer.Aliases.Add(new PerformerAlias { Alias = alias });
                db.Performers.Add(performer);
                return performer;
            }

            var onTheVideo = Add("Assigned Performer", "An Alias");
            var confirmedFace = Add("Confirmed Face");
            var suggestedFace = Add("Suggested Face");
            var refusedFace = Add("Refused Suggestion");
            var unsureFace = Add("Unsure Suggestion");

            var reviewer = new User { Username = "reviewer", PasswordHash = "test" };
            db.Users.Add(reviewer);

            var video = new Video { Title = "Local Video" };
            video.Files.Add(new VideoFile
            {
                Basename = "local-video.mp4",
                Path = "/library/local-video.mp4",
                ParentFolder = new Folder { Path = "/library" },
                Duration = 120,
            });
            video.VideoPerformers.Add(new VideoPerformer { Performer = onTheVideo });
            db.Videos.Add(video);
            await db.SaveChangesAsync(ct);
            videoId = video.Id;

            Face Seen(Face face)
            {
                db.Faces.Add(face);
                return face;
            }

            var faces = new[]
            {
                Seen(new Face { PerformerId = confirmedFace.Id }),
                Seen(new Face { TopSuggestionPerformerId = suggestedFace.Id, TopSuggestionLocalPerformerId = suggestedFace.Id, TopSuggestionConfidence = 75 }),
                Seen(new Face { TopSuggestionPerformerId = refusedFace.Id, TopSuggestionLocalPerformerId = refusedFace.Id, TopSuggestionConfidence = 90 }),
                Seen(new Face { TopSuggestionPerformerId = unsureFace.Id, TopSuggestionLocalPerformerId = unsureFace.Id, TopSuggestionConfidence = 45 }),
                // Recognised with certainty, and set aside by a person.
                Seen(new Face { Ignored = true, TopSuggestionPerformerId = unsureFace.Id, TopSuggestionLocalPerformerId = unsureFace.Id, TopSuggestionConfidence = 99 }),
            };
            await db.SaveChangesAsync(ct);

            foreach (var face in faces)
                db.FaceAppearances.Add(new FaceAppearance { FaceId = face.Id, HostType = FaceAppearanceHostType.Video, HostId = videoId, SourceKey = "test" });
            db.FaceSuggestionDecisions.Add(new FaceSuggestionDecision { FaceId = faces[2].Id, PerformerId = refusedFace.Id, UserId = reviewer.Id, Decision = FaceSuggestionDecisionValues.Reject });
            await db.SaveChangesAsync(ct);

            (assigned, confirmed, suggested, refused, unsure) = (onTheVideo.Id, confirmedFace.Id, suggestedFace.Id, refusedFace.Id, unsureFace.Id);
        }

        await using (var db = database.CreateContext())
        {
            var video = await db.Videos
                .Include(entity => entity.Files).ThenInclude(file => file.Fingerprints)
                .Include(entity => entity.RemoteIds)
                .Include(entity => entity.Urls)
                .AsSplitQuery()
                .SingleAsync(entity => entity.Id == videoId, ct);

            var local = await new MatchEvidenceService(db).BuildAsync(video, ct);

            Assert.Equal([assigned], local.AssignedPerformerIds);
            Assert.Equal([confirmed], local.FacePerformerIds);
            Assert.Equal([suggested], local.SuggestedFacePerformerIds);
            Assert.DoesNotContain(refused, local.PerformerNames.Keys);
            Assert.DoesNotContain(unsure, local.PerformerNames.Keys);
            Assert.Equal(["Assigned Performer", "An Alias"], local.PerformerNames[assigned]);
            Assert.Equal(["Confirmed Face"], local.PerformerNames[confirmed]);
            Assert.Equal(["Suggested Face"], local.PerformerNames[suggested]);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task BuildAsync_ForAVideoWithNoPerformersAndNoFaces_FindsNobody()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = database.CreateContext();
        var video = new Video { Title = "Local Video" };
        video.Files.Add(new VideoFile { Basename = "local-video.mp4", Path = "/library/local-video.mp4", ParentFolder = new Folder { Path = "/library" }, Duration = 120 });
        db.Videos.Add(video);
        await db.SaveChangesAsync(ct);

        var local = await new MatchEvidenceService(db).BuildAsync(video, ct);

        Assert.Empty(local.AssignedPerformerIds);
        Assert.Empty(local.FacePerformerIds);
        Assert.Empty(local.SuggestedFacePerformerIds);
        Assert.Empty(local.PerformerNames);
    }
}
