using System.Buffers.Binary;
using System.Text;
using Cove.Api.Services;

namespace Cove.Tests;

public class Mp4AudioTrackSelectorTests
{
    private const int Disabled = 0;
    private const int Enabled = 1;

    [Theory]
    [InlineData(0)]
    [InlineData(1)]
    [InlineData(2)]
    public async Task Select_HidesTheOtherAudioTracksAndKeepsEveryOtherByte(int audioTrack)
    {
        var video = Track("vide", Enabled);
        byte[][] audio = [Track("soun", Enabled), Track("soun", Enabled), Track("soun", Enabled)];
        var subtitles = Track("sbtl", Enabled);
        var file = Movie(video, audio[0], audio[1], subtitles, audio[2]);
        byte[][] served = [.. audio.Select((track, index) => index == audioTrack ? track : Renamed(track, "free"))];

        var result = await ReadSelectedAsync(file, audioTrack);

        Assert.Equal(Movie(video, served[0], served[1], subtitles, served[2]), result);
    }

    /// <summary>Chromium plays no sound when the only audio track left is a disabled one.</summary>
    [Fact]
    public async Task Select_EnablesATrackThatTheFileDisables()
    {
        var file = Movie(Track("vide", Enabled), Track("soun", Enabled), Track("soun", Disabled));

        var result = await ReadSelectedAsync(file, 1);

        Assert.Equal(Movie(Track("vide", Enabled), Renamed(Track("soun", Enabled), "free"), Track("soun", Enabled)), result);
    }

    [Fact]
    public async Task Select_ReadsAnIndexAfterTheMediaDataAndA64BitBoxSize()
    {
        var moov = Box("moov", Track("vide", Enabled), Track("soun", Enabled), Track("soun", Enabled));
        var largeMdat = new byte[16 + 5];
        BinaryPrimitives.WriteUInt32BigEndian(largeMdat, 1);
        Encoding.ASCII.GetBytes("mdat").CopyTo(largeMdat, 4);
        BinaryPrimitives.WriteUInt64BigEndian(largeMdat.AsSpan(8), (ulong)largeMdat.Length);
        byte[] file = [.. Box("ftyp", "isom"u8.ToArray()), .. largeMdat, .. moov];

        var result = await ReadSelectedAsync(file, 1);

        Assert.Equal(file.Length, result.Length);
        Assert.Equal(1, Count(result, "free"));
        Assert.Equal(2, Count(result, "trak"));
    }

    [Fact]
    public async Task Select_PatchesReadsThatStartOrEndInsideAChange()
    {
        var file = Movie(Track("vide", Enabled), Track("soun", Enabled), Track("soun", Disabled));
        var expected = await ReadSelectedAsync(file, 1);
        var (_, stream) = await Mp4AudioTrackSelector.SelectAsync(new MemoryStream(file), 1, TestContext.Current.CancellationToken);
        await using var selected = stream!;

        for (var start = 0; start < file.Length; start++)
        {
            var bytes = new byte[Math.Min(3, file.Length - start)];
            selected.Seek(start, SeekOrigin.Begin);
            await selected.ReadExactlyAsync(bytes, TestContext.Current.CancellationToken);
            Assert.Equal(expected[start..(start + bytes.Length)], bytes);

            selected.Position = start;
            selected.ReadExactly(bytes);
            Assert.Equal(expected[start..(start + bytes.Length)], bytes);
        }
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2)]
    public async Task Select_ReportsATrackThatDoesNotExist(int audioTrack)
    {
        var file = Movie(Track("vide", Enabled), Track("soun", Enabled), Track("soun", Enabled));

        Assert.Equal(Mp4AudioTrackSelectionStatus.NoSuchTrack, await StatusAsync(file, audioTrack));
    }

    [Fact]
    public async Task Select_DoesNotSupportFilesWhoseTracksItCannotHide()
    {
        byte[] fragmented = [.. Box("ftyp", "isom"u8.ToArray()), .. Box("moov", Track("soun", Enabled), Track("soun", Enabled), Box("mvex"))];
        var truncated = Movie(Track("soun", Enabled), Track("soun", Enabled))[..40];

        Assert.Equal(Mp4AudioTrackSelectionStatus.Unsupported, await StatusAsync(fragmented, 0));
        Assert.Equal(Mp4AudioTrackSelectionStatus.Unsupported, await StatusAsync(truncated, 0));
        Assert.Equal(Mp4AudioTrackSelectionStatus.Unsupported, await StatusAsync([0x1A, 0x45, 0xDF, 0xA3, 1, 2, 3, 4, 5, 6, 7, 8], 0));
        Assert.Equal(Mp4AudioTrackSelectionStatus.Unsupported, await StatusAsync([], 0));
        Assert.Equal(Mp4AudioTrackSelectionStatus.Unsupported, await StatusAsync(Movie(Track("vide", Enabled)), 0));
    }

    private static async Task<Mp4AudioTrackSelectionStatus> StatusAsync(byte[] file, int audioTrack)
    {
        var (status, stream) = await Mp4AudioTrackSelector.SelectAsync(new MemoryStream(file), audioTrack, TestContext.Current.CancellationToken);
        Assert.Null(stream);
        return status;
    }

    private static async Task<byte[]> ReadSelectedAsync(byte[] file, int audioTrack)
    {
        var (status, stream) = await Mp4AudioTrackSelector.SelectAsync(new MemoryStream(file), audioTrack, TestContext.Current.CancellationToken);
        Assert.Equal(Mp4AudioTrackSelectionStatus.Selected, status);
        await using var selected = stream!;
        using var content = new MemoryStream();
        await selected.CopyToAsync(content, TestContext.Current.CancellationToken);
        return content.ToArray();
    }

    private static byte[] Movie(params byte[][] tracks)
        => [.. Box("ftyp", "isom"u8.ToArray()), .. Box("moov", [Box("mvhd", new byte[4]), .. tracks]), .. Box("mdat", [1, 2, 3])];

    private static byte[] Track(string handler, int flags)
        => Box("trak",
            Box("tkhd", [0, 0, 0, (byte)flags, 9, 9, 9, 9]),
            Box("mdia", Box("mdhd", new byte[4]), Box("hdlr", new byte[8], Encoding.ASCII.GetBytes(handler), new byte[4])));

    private static byte[] Box(string type, params byte[][] content)
    {
        byte[] box = [0, 0, 0, 0, .. Encoding.ASCII.GetBytes(type), .. content.SelectMany(part => part)];
        BinaryPrimitives.WriteInt32BigEndian(box, box.Length);
        return box;
    }

    private static byte[] Renamed(byte[] box, string type)
    {
        byte[] renamed = [.. box];
        Encoding.ASCII.GetBytes(type).CopyTo(renamed, 4);
        return renamed;
    }

    private static int Count(byte[] data, string type)
        => Encoding.Latin1.GetString(data).Split(type).Length - 1;
}
