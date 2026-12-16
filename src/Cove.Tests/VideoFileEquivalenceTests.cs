using Cove.Api.Services;
using Cove.Core.Entities;
using Cove.Tests.Postgres;

namespace Cove.Tests;

/// <summary>
/// Two files that hold the same bytes share a timeline without any pHash: the set-as-primary flow
/// relies on this to skip decoding a file whose oshash or md5 matches the current primary.
/// </summary>
public sealed class VideoFileEquivalenceTests
{
    [Fact]
    [RequiresPostgres]
    public async Task FilesOfOneSizeSharingAStoredContentHashHoldTheSameBytes()
    {
        await using var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        var ct = TestContext.Current.CancellationToken;
        var folder = new Folder { Path = "/library/same-bytes" };
        VideoFile File(string name, long size, params (string Type, string Value)[] hashes) => new()
        {
            ParentFolder = folder,
            Basename = name,
            Size = size,
            Duration = 60,
            Fingerprints = hashes.Select(hash => new FileFingerprint { Type = hash.Type, Value = hash.Value }).ToList(),
        };

        var primary = File("primary.mp4", 1000, ("oshash", "aaaa"), ("md5", "m1"), ("phash", "ffff"));
        var copy = File("copy.mp4", 1000, ("oshash", "AAAA"));
        var md5Copy = File("md5-copy.mp4", 1000, ("oshash", "bbbb"), ("md5", "m1"));
        var resized = File("resized.mp4", 999, ("oshash", "aaaa"));
        var samePhash = File("same-phash.mp4", 1000, ("oshash", "cccc"), ("phash", "ffff"));
        var crossedTypes = File("crossed.mp4", 1000, ("md5", "aaaa"));
        var blank = File("blank.mp4", 1000, ("oshash", ""));
        var blankPrimary = File("blank-primary.mp4", 1000, ("oshash", ""));
        await using (var db = database.CreateContext())
        {
            db.Videos.Add(new Video { Files = [primary, copy, md5Copy, resized, samePhash, crossedTypes, blank, blankPrimary] });
            await db.SaveChangesAsync(ct);
        }

        await using var verify = database.CreateContext();
        Task<bool> Same(VideoFile a, VideoFile b) => VideoFileEquivalence.HoldTheSameBytesAsync(verify, a, b, ct);
        Assert.True(await Same(primary, copy));
        Assert.True(await Same(primary, md5Copy));
        Assert.False(await Same(primary, resized));
        Assert.False(await Same(primary, samePhash));
        Assert.False(await Same(primary, crossedTypes));
        Assert.False(await Same(blankPrimary, blank));
    }
}
