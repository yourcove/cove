using System.Buffers.Binary;
using System.Collections.Concurrent;
using System.IO.Compression;
using Cove.Core.Events;
using Cove.Api.Services;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Core.Entities.Galleries.Zip;
using Cove.Data;
using Cove.Plugins;
using Cove.Tests.Postgres;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace Cove.Tests;

public class ScanServiceTests
{
    private const string TinyValidMp4Base64 = "AAAAIGZ0eXBpc29tAAACAGlzb21pc28yYXZjMW1wNDEAAAN1bW9vdgAAAGxtdmhkAAAAAAAAAAAAAAAAAAAD6AAAAMgAAQAAAQAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAgAAAp90cmFrAAAAXHRraGQAAAADAAAAAAAAAAAAAAABAAAAAAAAAMgAAAAAAAAAAAAAAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAABAAAAAAAAAAAAAAAAAABAAAAAABAAAAAQAAAAAAAkZWR0cwAAABxlbHN0AAAAAAAAAAEAAADIAAAEAAABAAAAAAIXbWRpYQAAACBtZGhkAAAAAAAAAAAAAAAAAAAyAAAACgBVxAAAAAAALWhkbHIAAAAAAAAAAHZpZGUAAAAAAAAAAAAAAABWaWRlb0hhbmRsZXIAAAABwm1pbmYAAAAUdm1oZAAAAAEAAAAAAAAAAAAAACRkaW5mAAAAHGRyZWYAAAAAAAAAAQAAAAx1cmwgAAAAAQAAAYJzdGJsAAAAvnN0c2QAAAAAAAAAAQAAAK5hdmMxAAAAAAAAAAEAAAAAAAAAAAAAAAAAAAAAABAAEABIAAAASAAAAAAAAAABFUxhdmM1OS4zNy4xMDAgbGlieDI2NAAAAAAAAAAAAAAAGP//AAAANGF2Y0MBZAAK/+EAF2dkAAqs2V7ARAAAAwAEAAADAMg8SJZYAQAGaOvjyyLA/fj4AAAAABBwYXNwAAAAAQAAAAEAAAAUYnRydAAAAAAAAHZIAAB2SAAAABhzdHRzAAAAAAAAAAEAAAAFAAACAAAAABRzdHNzAAAAAAAAAAEAAAABAAAAOGN0dHMAAAAAAAAABQAAAAEAAAQAAAAAAQAACgAAAAABAAAEAAAAAAEAAAAAAAAAAQAAAgAAAAAcc3RzYwAAAAAAAAABAAAAAQAAAAUAAAABAAAAKHN0c3oAAAAAAAAAAAAAAAUAAALFAAAADAAAAAwAAAAMAAAADAAAABRzdGNvAAAAAAAAAAEAAAOlAAAAYnVkdGEAAABabWV0YQAAAAAAAAAhaGRscgAAAAAAAAAAbWRpcmFwcGwAAAAAAAAAAAAAAAAtaWxzdAAAACWpdG9vAAAAHWRhdGEAAAABAAAAAExhdmY1OS4yNy4xMDAAAAAIZnJlZQAAAv1tZGF0AAACrgYF//+q3EXpvebZSLeWLNgg2SPu73gyNjQgLSBjb3JlIDE2NCByMzA5NSBiYWVlNDAwIC0gSC4yNjQvTVBFRy00IEFWQyBjb2RlYyAtIENvcHlsZWZ0IDIwMDMtMjAyMiAtIGh0dHA6Ly93d3cudmlkZW9sYW4ub3JnL3gyNjQuaHRtbCAtIG9wdGlvbnM6IGNhYmFjPTEgcmVmPTMgZGVibG9jaz0xOjA6MCBhbmFseXNlPTB4MzoweDExMyBtZT1oZXggc3VibWU9NyBwc3k9MSBwc3lfcmQ9MS4wMDowLjAwIG1peGVkX3JlZj0xIG1lX3JhbmdlPTE2IGNocm9tYV9tZT0xIHRyZWxsaXM9MSA4eDhkY3Q9MSBjcW09MCBkZWFkem9uZT0yMSwxMSBmYXN0X3Bza2lwPTEgY2hyb21hX3FwX29mZnNldD0tMiB0aHJlYWRzPTEgbG9va2FoZWFkX3RocmVhZHM9MSBzbGljZWRfdGhyZWFkcz0wIG5yPTAgZGVjaW1hdGU9MSBpbnRlcmxhY2VkPTAgYmx1cmF5X2NvbXBhdD0wIGNvbnN0cmFpbmVkX2ludHJhPTAgYmZyYW1lcz0zIGJfcHlyYW1pZD0yIGJfYWRhcHQ9MSBiX2JpYXM9MCBkaXJlY3Q9MSB3ZWlnaHRiPTEgb3Blbl9nb3A9MCB3ZWlnaHRwPTIga2V5aW50PTI1MCBrZXlpbnRfbWluPTI1IHNjZW5lY3V0PTQwIGludHJhX3JlZnJlc2g9MCByY19sb29rYWhlYWQ9NDAgcmM9Y3JmIG1idHJlZT0xIGNyZj0yMy4wIHFjb21wPTAuNjAgcXBtaW49MCBxcG1heD02OSBxcHN0ZXA9NCBpcF9yYXRpbz0xLjQwIGFxPTE6MS4wMACAAAAAD2WIhAAz//727L4FNhTIwQAAAAhBmiRsQr/+wAAAAAhBnkJ4hf/BgQAAAAgBnmF0Qr/EgAAAAAgBnmNqQr/EgQ==";

    private const string ValidVideoProbeJson = """
        {
          "format": { "duration": "0.2", "bit_rate": "100000" },
          "streams": [
            { "codec_type": "video", "codec_name": "h264", "width": 16, "height": 16, "r_frame_rate": "25/1" }
          ]
        }
        """;
    private const string ValidAudioProbeJson = """
        {
          "format": { "duration": "12.5", "bit_rate": "192000", "tags": { "title": "Track" } },
          "streams": [
            { "codec_type": "audio", "codec_name": "mp3", "sample_rate": "44100", "channels": 2 }
          ]
        }
        """;

    private static readonly TimeProvider ReadyTimeProvider = new OffsetTimeProvider(TimeSpan.FromMinutes(1));
    private static readonly HashSet<string> VideoExtensions = new(StringComparer.OrdinalIgnoreCase) { ".mp4" };
    private static readonly HashSet<string> ImageExtensions = new(StringComparer.OrdinalIgnoreCase) { ".jpg" };
    private static readonly HashSet<string> GalleryExtensions = new(StringComparer.OrdinalIgnoreCase) { ".zip" };
    private static readonly HashSet<string> AudioExtensions = new(StringComparer.OrdinalIgnoreCase) { ".mp3" };
    private static readonly HashSet<string> TextExtensions = new(StringComparer.OrdinalIgnoreCase) { ".epub" };

    [Fact]
    public void NeedsVideoMetadataProbe_ReturnsTrueWhenDurationIsMissing()
    {
        var videoFile = new VideoFile
        {
            Width = 1920,
            Height = 1080,
            Duration = 0,
        };

        Assert.True(ScanService.NeedsVideoMetadataProbe(videoFile));
    }

    [Fact]
    public void NeedsVideoMetadataProbe_ReturnsTrueWhenDimensionsAreMissing()
    {
        var videoFile = new VideoFile
        {
            Width = 0,
            Height = 1080,
            Duration = 307.9,
        };

        Assert.True(ScanService.NeedsVideoMetadataProbe(videoFile));
    }

    [Fact]
    public void NeedsVideoMetadataProbe_ReturnsFalseWhenCoreVideoMetricsExist()
    {
        var videoFile = new VideoFile
        {
            Width = 1920,
            Height = 1080,
            Duration = 307.9,
            ProbeMetadata = new VideoFileProbeMetadata { ProbeVersion = ScanVideoProcessor.CurrentProbeVersion },
        };

        Assert.False(ScanService.NeedsVideoMetadataProbe(videoFile));
    }

    [Fact]
    public void DidFileChangeDuringProbe_ReturnsTrueWhenCopyAdvanced()
    {
        var discoveredModTime = new DateTime(2026, 8, 2, 9, 41, 8, DateTimeKind.Utc);

        Assert.True(ScanFileValidator.DidFileChangeDuringValidation(
            discoveredSize: 368_050_176,
            discoveredModTime,
            currentSize: 2_461_499_588,
            currentModTime: discoveredModTime.AddSeconds(10)));
    }

    [Fact]
    public void DidFileChangeDuringProbe_ReturnsFalseWhenFileStayedStable()
    {
        var modTime = new DateTime(2026, 8, 2, 9, 41, 8, DateTimeKind.Utc);

        Assert.False(ScanFileValidator.DidFileChangeDuringValidation(
            discoveredSize: 2_461_499_588,
            modTime,
            currentSize: 2_461_499_588,
            currentModTime: modTime));
    }

    [Fact]
    public void DidFileChangeDuringProbe_DetectsSameSecondModification()
    {
        var discoveredModTime = new DateTime(2026, 8, 2, 9, 41, 8, 100, DateTimeKind.Utc);

        Assert.True(ScanFileValidator.DidFileChangeDuringValidation(
            discoveredSize: 1_000,
            discoveredModTime,
            currentSize: 1_000,
            currentModTime: discoveredModTime.AddMilliseconds(500)));
    }

    [Fact]
    public void IsFileQuiet_RequiresTheFullQuietPeriod()
    {
        var now = new DateTime(2026, 8, 2, 9, 41, 10, DateTimeKind.Utc);

        Assert.False(ScanFileValidator.IsFileQuiet(now - ScanFileValidator.FileQuietPeriod + TimeSpan.FromMilliseconds(1), now));
        Assert.True(ScanFileValidator.IsFileQuiet(now - ScanFileValidator.FileQuietPeriod, now));
        Assert.True(ScanFileValidator.IsFileQuiet(now.AddMinutes(5), now));
    }

    [Fact]
    public async Task ValidateDeclaredContainerLengthAsync_RejectsTruncatedMp4BoxWithoutReadingPayload()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cove-truncated-{Guid.NewGuid():N}.mp4");
        try
        {
            // Declares a 32-byte ftyp box but provides only its 8-byte header plus four payload bytes.
            await File.WriteAllBytesAsync(path, [0, 0, 0, 32, (byte)'f', (byte)'t', (byte)'y', (byte)'p', 1, 2, 3, 4], TestContext.Current.CancellationToken);

            var failure = await ScanFileValidator.ValidateDeclaredContainerLengthAsync(path, CancellationToken.None);

            Assert.Contains("shorter than a declared box", failure);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(".mp4")]
    [InlineData(".avi")]
    public async Task ValidateDeclaredContainerLengthAsync_LeavesMislabeledMpegTransportStreamToFfprobe(string extension)
    {
        var path = Path.Combine(Path.GetTempPath(), $"cove-mislabeled-ts-{Guid.NewGuid():N}{extension}");
        try
        {
            // Three 188-byte TS packets. Read as ISO boxes, the first packet's bytes declare a box far
            // larger than the file (the same shape as real HLS rips saved as .mp4).
            var bytes = new byte[188 * 3];
            for (var packet = 0; packet < 3; packet++)
            {
                var offset = packet * 188;
                bytes.AsSpan(offset, 188).Fill(0xff);
                bytes[offset] = 0x47;
                bytes[offset + 1] = 0x40;
                bytes[offset + 2] = 0x00;
                bytes[offset + 3] = 0x10;
            }
            bytes[4] = 0x00;
            bytes[5] = 0x00;
            bytes[6] = 0xb0;
            bytes[7] = 0x0d;
            await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);

            var failure = await ScanFileValidator.ValidateDeclaredContainerLengthAsync(path, CancellationToken.None);

            Assert.Null(failure);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(1)]
    [InlineData(7)]
    public async Task ValidateDeclaredContainerLengthAsync_AcceptsShortZeroPaddingAfterCompleteMp4Box(int paddingLength)
    {
        var path = Path.Combine(Path.GetTempPath(), $"cove-padded-{Guid.NewGuid():N}.mp4");
        try
        {
            var bytes = new byte[8 + paddingLength];
            bytes[3] = 8;
            bytes[4] = (byte)'f';
            bytes[5] = (byte)'r';
            bytes[6] = (byte)'e';
            bytes[7] = (byte)'e';
            await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);

            var failure = await ScanFileValidator.ValidateDeclaredContainerLengthAsync(path, CancellationToken.None);

            Assert.Null(failure);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ValidateDeclaredContainerLengthAsync_RejectsNonzeroPartialMp4BoxHeader()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cove-partial-header-{Guid.NewGuid():N}.mp4");
        try
        {
            await File.WriteAllBytesAsync(path, [
                0, 0, 0, 8, (byte)'f', (byte)'r', (byte)'e', (byte)'e',
                0, 1,
            ], TestContext.Current.CancellationToken);

            var failure = await ScanFileValidator.ValidateDeclaredContainerLengthAsync(path, CancellationToken.None);

            Assert.Contains("partial box header", failure);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData("ftyp mdat moov", 1)]
    [InlineData("ftyp mdat moov", 7)]
    [InlineData("ftyp moov mdat", 4)]
    [InlineData("ftyp moov mdat64", 4)]
    public async Task ValidateDeclaredContainerLengthAsync_AcceptsShortNonzeroTailAfterCompleteMovieAndMediaData(string layout, int tailLength)
    {
        var failure = await ValidateIsoBoxesWithTailAsync(layout, Enumerable.Repeat((byte)0xab, tailLength).ToArray());

        Assert.Null(failure);
    }

    [Theory]
    // A copy of a file whose moov follows mdat, cut inside the moov header.
    [InlineData("ftyp mdat")]
    [InlineData("ftyp moov")]
    // A fragmented copy cut inside the header of a later fragment.
    [InlineData("ftyp moov moof mdat")]
    public async Task ValidateDeclaredContainerLengthAsync_RejectsNonzeroTailWithoutCompleteUnfragmentedMovie(string layout)
    {
        var failure = await ValidateIsoBoxesWithTailAsync(layout, [0, 0, 1, 0, (byte)'m', (byte)'o', (byte)'o']);

        Assert.Contains("partial box header", failure);
    }

    // A tail shaped like a real export's: its first eight bytes, read as a box header, declare a size far
    // past the end of the file and a type that is not four printable ASCII characters.
    private static readonly byte[] TrailingJunk =
        [0x01, 0x0c, 0x45, 0x27, 0x15, 0x4e, 0x16, 0x9f, 0x70, 0xea, 0x6e, 0x77, 0xd0, 0xf3, 0xea, 0xf2, 0xd9, 0xb0, 0x0d, 0xc1];

    [Theory]
    [InlineData("ftyp mdat moov")]
    [InlineData("ftyp wide mdat moov")]
    [InlineData("ftyp moov mdat")]
    [InlineData("ftyp moov mdat64")]
    public async Task ValidateDeclaredContainerLengthAsync_AcceptsNonBoxTailAfterCompleteMovieAndMediaData(string layout)
    {
        var failure = await ValidateIsoBoxesWithTailAsync(layout, TrailingJunk);

        Assert.Null(failure);
    }

    [Theory]
    // Declares a size smaller than a box header.
    [InlineData(new byte[] { 0, 0, 0, 3, 0x9f, 0x70, 0xea, 0x6e, 0x77, 0xd0 })]
    // Exactly eight bytes, the shortest tail that is read as a full box header.
    [InlineData(new byte[] { 0x01, 0x0c, 0x45, 0x27, 0x15, 0x4e, 0x16, 0x9f })]
    // Declares an extended size but ends before the 64-bit size field.
    [InlineData(new byte[] { 0, 0, 0, 1, 0x15, 0x4e, 0x16, 0x9f, 0x70, 0xea })]
    public async Task ValidateDeclaredContainerLengthAsync_AcceptsMalformedNonBoxTailAfterCompleteMovieAndMediaData(byte[] tail)
    {

        var failure = await ValidateIsoBoxesWithTailAsync("ftyp mdat moov", tail);

        Assert.Null(failure);
    }

    [Theory]
    [InlineData("ftyp mdat")]
    [InlineData("ftyp moov")]
    [InlineData("ftyp moov moof mdat")]
    public async Task ValidateDeclaredContainerLengthAsync_RejectsNonBoxTailWithoutCompleteUnfragmentedMovie(string layout)
    {
        var failure = await ValidateIsoBoxesWithTailAsync(layout, TrailingJunk);

        Assert.Contains("shorter than a declared box", failure);
    }

    [Theory]
    [InlineData("udta")]
    [InlineData("mdat")]
    public async Task ValidateDeclaredContainerLengthAsync_RejectsTruncatedNamedBoxAfterCompleteMovieAndMediaData(string type)
    {
        // A copy cut inside a later real box, such as trailing user data or a second media data box: its
        // header is a real box header, so the cut is reported.
        byte[] tail = [0, 0, 0, 64, .. System.Text.Encoding.ASCII.GetBytes(type), 1, 2, 3, 4];

        var failure = await ValidateIsoBoxesWithTailAsync("ftyp mdat moov", tail);

        Assert.Contains("shorter than a declared box", failure);
    }

    // Some exports append raw XMP text after the last box. Its first eight bytes read as a box header with a huge size
    // and a printable type, "mpme" or "acke".
    private const string XmpMetaTail = "<x:xmpmeta keyword=\"123456\"></x:xmpmeta>";
    private const string XmpPacketTail = "<?xpacket begin=\"\" id=\"W5M0MpCehiHzreSzNTczkc9d\"?><x:xmpmeta></x:xmpmeta><?xpacket end=\"w\"?>";

    [Theory]
    [InlineData("ftyp mdat moov", XmpMetaTail)]
    [InlineData("ftyp free mdat moov", XmpMetaTail)]
    [InlineData("ftyp moov mdat", XmpMetaTail)]
    [InlineData("ftyp moov mdat64", XmpMetaTail)]
    [InlineData("ftyp mdat moov", XmpPacketTail)]
    [InlineData("ftyp moov mdat", XmpPacketTail)]
    public async Task ValidateDeclaredContainerLengthAsync_AcceptsXmpTextAfterCompleteMovieAndMediaData(string layout, string tail)
    {
        var failure = await ValidateIsoBoxesWithTailAsync(layout, System.Text.Encoding.ASCII.GetBytes(tail));

        Assert.Null(failure);
    }

    [Theory]
    [InlineData("ftyp mdat", XmpMetaTail)]
    [InlineData("ftyp moov", XmpMetaTail)]
    [InlineData("ftyp moov moof mdat", XmpMetaTail)]
    [InlineData("ftyp mdat", XmpPacketTail)]
    [InlineData("ftyp moov", XmpPacketTail)]
    [InlineData("ftyp moov moof mdat", XmpPacketTail)]
    public async Task ValidateDeclaredContainerLengthAsync_RejectsXmpTextWithoutCompleteUnfragmentedMovie(string layout, string tail)
    {
        var failure = await ValidateIsoBoxesWithTailAsync(layout, System.Text.Encoding.ASCII.GetBytes(tail));

        Assert.Contains("shorter than a declared box", failure);
    }

    [Theory]
    // Only the recognized signatures are accepted, not any text or any tail with an unknown printable type.
    [InlineData("<x:xmpmeto keyword=\"123456\">")]
    [InlineData("<?xml version=\"1.0\"?><note/>")]
    [InlineData("plain text after the movie")]
    // Shorter than a signature.
    [InlineData("<x:xmpme")]
    public async Task ValidateDeclaredContainerLengthAsync_RejectsUnrecognizedTextAfterCompleteMovieAndMediaData(string tail)
    {
        var failure = await ValidateIsoBoxesWithTailAsync("ftyp mdat moov", System.Text.Encoding.ASCII.GetBytes(tail));

        Assert.Contains("shorter than a declared box", failure);
    }

    private static async Task<string?> ValidateIsoBoxesWithTailAsync(string layout, byte[] tail)
    {
        var bytes = new List<byte>();
        foreach (var type in layout.Split(' '))
        {
            if (type == "mdat64")
            {
                // Extended-size box: size32 == 1 followed by the 64-bit size after the type.
                bytes.AddRange([0, 0, 0, 1, .. "mdat"u8, 0, 0, 0, 0, 0, 0, 0, 16]);
                continue;
            }
            bytes.AddRange([0, 0, 0, 8, .. System.Text.Encoding.ASCII.GetBytes(type)]);
        }
        bytes.AddRange(tail);

        var path = Path.Combine(Path.GetTempPath(), $"cove-iso-tail-{Guid.NewGuid():N}.mp4");
        try
        {
            await File.WriteAllBytesAsync(path, bytes.ToArray(), TestContext.Current.CancellationToken);
            return await ScanFileValidator.ValidateDeclaredContainerLengthAsync(path, CancellationToken.None);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ValidateDeclaredContainerLengthAsync_RejectsPathologicalIsoBoxCounts()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cove-many-boxes-{Guid.NewGuid():N}.mp4");
        try
        {
            var bytes = new byte[4_097 * 8];
            for (var offset = 0; offset < bytes.Length; offset += 8)
            {
                bytes[offset + 3] = 8;
                bytes[offset + 4] = (byte)'f';
                bytes[offset + 5] = (byte)'r';
                bytes[offset + 6] = (byte)'e';
                bytes[offset + 7] = (byte)'e';
            }
            await File.WriteAllBytesAsync(path, bytes, TestContext.Current.CancellationToken);

            var failure = await ScanFileValidator.ValidateDeclaredContainerLengthAsync(path, CancellationToken.None);

            Assert.Contains("more than 4,096 top-level boxes", failure);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ValidateDeclaredContainerLengthAsync_RejectsTruncatedFiniteMatroskaSegmentWithoutReadingPayload()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cove-truncated-{Guid.NewGuid():N}.mkv");
        try
        {
            await File.WriteAllBytesAsync(path, [
                0x1a, 0x45, 0xdf, 0xa3, 0x84, 0x42, 0x86, 0x81, 0x01,
                0x18, 0x53, 0x80, 0x67, 0x90,
                0, 0, 0, 0, 0, 0, 0, 0,
            ], TestContext.Current.CancellationToken);

            var failure = await ScanFileValidator.ValidateDeclaredContainerLengthAsync(path, CancellationToken.None);

            Assert.Contains("shorter than its declared segment", failure);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(0x88)]
    [InlineData(0xff)]
    public async Task ValidateDeclaredContainerLengthAsync_AcceptsCompleteOrUnknownLengthMatroskaSegment(byte encodedSegmentSize)
    {
        var path = Path.Combine(Path.GetTempPath(), $"cove-matroska-{Guid.NewGuid():N}.mkv");
        try
        {
            await File.WriteAllBytesAsync(path, [
                0x1a, 0x45, 0xdf, 0xa3, 0x84, 0x42, 0x86, 0x81, 0x01,
                0x18, 0x53, 0x80, 0x67, encodedSegmentSize,
                0, 0, 0, 0, 0, 0, 0, 0,
            ], TestContext.Current.CancellationToken);

            var failure = await ScanFileValidator.ValidateDeclaredContainerLengthAsync(path, CancellationToken.None);

            Assert.Null(failure);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ValidateDeclaredContainerLengthAsync_RejectsTruncatedAsfFilePropertiesSizeWithoutReadingPayload()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cove-truncated-{Guid.NewGuid():N}.wmv");
        try
        {
            await File.WriteAllBytesAsync(path, CreateAsfHeaderWithFileProperties(declaredFileSize: 200), TestContext.Current.CancellationToken);

            var failure = await ScanFileValidator.ValidateDeclaredContainerLengthAsync(path, CancellationToken.None);

            Assert.Contains("shorter than the size declared by its file properties", failure);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(0L)]
    [InlineData(134L)]
    public async Task ValidateDeclaredContainerLengthAsync_AcceptsCompleteOrStreamingAsfFile(long declaredFileSize)
    {
        var path = Path.Combine(Path.GetTempPath(), $"cove-asf-{Guid.NewGuid():N}.wmv");
        try
        {
            await File.WriteAllBytesAsync(path, CreateAsfHeaderWithFileProperties((ulong)declaredFileSize), TestContext.Current.CancellationToken);

            var failure = await ScanFileValidator.ValidateDeclaredContainerLengthAsync(path, CancellationToken.None);

            Assert.Null(failure);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ValidateAsync_AcceptsLargeSvgWithBoundedHeaderAndTailChecks()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cove-large-{Guid.NewGuid():N}.svg");
        try
        {
            await File.WriteAllTextAsync(path, $"<svg xmlns=\"http://www.w3.org/2000/svg\"><text>{new string('x', 256 * 1024)}</text></svg>", TestContext.Current.CancellationToken);
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));
            var validator = new ScanFileValidator(probe, new ZipGalleryReader(new ZipFileReader()), ReadyTimeProvider);
            var info = new FileInfo(path);

            var result = await validator.ValidateAsync(path, info.Length, info.LastWriteTimeUtc, ScanMediaKind.Image, TestContext.Current.CancellationToken);

            Assert.Equal(ScanFileValidationStatus.Ready, result.Status);
        }
        finally
        {
            File.Delete(path);
        }
    }

    /// <summary>
    /// The codec reads JPEG, PNG, GIF, WebP, BMP and TIFF. A format it does not, such as QOI or TGA,
    /// is measured by FFprobe instead of being rejected.
    /// </summary>
    [Fact]
    public async Task ValidateAsync_ProbesAnImageFormatTheCodecDoesNotRead()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cove-qoi-{Guid.NewGuid():N}.qoi");
        try
        {
            // A QOI header for a 16x16 RGBA image, then its end marker.
            await File.WriteAllBytesAsync(path, [.. "qoif"u8, 0, 0, 0, 16, 0, 0, 0, 16, 4, 0, 0, 0, 0, 0, 0, 0, 0, 1], TestContext.Current.CancellationToken);
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));
            var validator = new ScanFileValidator(probe, new ZipGalleryReader(new ZipFileReader()), ReadyTimeProvider);
            var info = new FileInfo(path);

            var result = await validator.ValidateAsync(path, info.Length, info.LastWriteTimeUtc, ScanMediaKind.Image, TestContext.Current.CancellationToken);

            Assert.Equal(ScanFileValidationStatus.Ready, result.Status);
            Assert.Equal((16, 16), (result.Width, result.Height));
            Assert.Equal(1, probe.CallCount);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task ValidateAsync_RejectsAJpegThatIsNotOne()
    {
        var path = Path.Combine(Path.GetTempPath(), $"cove-fake-{Guid.NewGuid():N}.jpg");
        try
        {
            await File.WriteAllTextAsync(path, "this is not an image, just some text that is long enough", TestContext.Current.CancellationToken);
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));
            var validator = new ScanFileValidator(probe, new ZipGalleryReader(new ZipFileReader()), ReadyTimeProvider);
            var info = new FileInfo(path);

            var result = await validator.ValidateAsync(path, info.Length, info.LastWriteTimeUtc, ScanMediaKind.Image, TestContext.Current.CancellationToken);

            Assert.Equal(ScanFileValidationStatus.Invalid, result.Status);
            Assert.Equal(0, probe.CallCount);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public void IsMediaTypeExcludedByScanTarget_ReturnsTrueForGalleryArchiveWhenImagesAreExcluded()
    {
        Assert.True(ScanService.IsMediaTypeExcludedByScanTarget(
            ".zip",
            excludeVideo: false,
            excludeImage: true,
            excludeAudio: false,
            excludeText: false,
            VideoExtensions,
            ImageExtensions,
            GalleryExtensions,
            AudioExtensions,
            TextExtensions));
    }

    [Fact]
    public void IsMediaTypeExcludedByScanTarget_ReturnsTrueForTextsWhenTextsAreExcluded()
    {
        Assert.True(ScanService.IsMediaTypeExcludedByScanTarget(
            ".epub",
            excludeVideo: false,
            excludeImage: false,
            excludeAudio: false,
            excludeText: true,
            VideoExtensions,
            ImageExtensions,
            GalleryExtensions,
            AudioExtensions,
            TextExtensions));
    }

    [Fact]
    public void IsMediaTypeExcludedByScanTarget_ReturnsFalseForAllowedMediaTypes()
    {
        Assert.False(ScanService.IsMediaTypeExcludedByScanTarget(
            ".zip",
            excludeVideo: false,
            excludeImage: false,
            excludeAudio: false,
            excludeText: false,
            VideoExtensions,
            ImageExtensions,
            GalleryExtensions,
            AudioExtensions,
            TextExtensions));
    }

    [Fact]
    public void GetChangeReason_ForcedRescanDoesNotMaskConfirmedSizeChange()
    {
        var modTime = DateTime.UtcNow;
        var existing = new ExistingFileScanInfo(
            "/library/video.mp4",
            1,
            ExistingFileKind.Video,
            Size: 100,
            ModTime: modTime,
            NeedsMetadataProbe: false);
        var discovered = new DiscoveredFile(
            "/library/video.mp4",
            "/library/video.mp4",
            ".mp4",
            new FileStat(Size: 101, ModTime: modTime, ObservedModTime: modTime));

        Assert.Equal(
            ScanFileChangeReason.SizeChanged,
            ScanExistingFileIndex.GetChangeReason(existing, discovered, rescan: true));
    }

    [Fact]
    public void GetChangeReason_ForcedRescanDoesNotMaskConfirmedModTimeChange()
    {
        var modTime = DateTime.UtcNow;
        var existing = new ExistingFileScanInfo(
            "/library/video.mp4",
            1,
            ExistingFileKind.Video,
            Size: 100,
            ModTime: modTime,
            NeedsMetadataProbe: false);
        var discoveredModTime = modTime.AddMinutes(1);
        var discovered = new DiscoveredFile(
            "/library/video.mp4",
            "/library/video.mp4",
            ".mp4",
            new FileStat(Size: 100, ModTime: discoveredModTime, ObservedModTime: discoveredModTime));

        Assert.Equal(
            ScanFileChangeReason.ModTimeChanged,
            ScanExistingFileIndex.GetChangeReason(existing, discovered, rescan: true));
    }

    [Fact]
    public void GetChangeReason_ForcedRescanOfUnchangedBytesIsMetadataOnly()
    {
        var modTime = DateTime.UtcNow;
        var existing = new ExistingFileScanInfo(
            "/library/video.mp4",
            1,
            ExistingFileKind.Video,
            Size: 100,
            ModTime: modTime,
            NeedsMetadataProbe: false);
        var discovered = new DiscoveredFile(
            "/library/video.mp4",
            "/library/video.mp4",
            ".mp4",
            new FileStat(Size: 100, ModTime: modTime, ObservedModTime: modTime));

        Assert.Equal(
            ScanFileChangeReason.RescanForced,
            ScanExistingFileIndex.GetChangeReason(existing, discovered, rescan: true));
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_SkipsZeroByteVideoWithoutCreatingLibraryRecord()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await File.WriteAllBytesAsync(Path.Combine(tempRoot, "copying.mp4"), [], TestContext.Current.CancellationToken);
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);

            environment.Service.StartScan();

            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Empty(await db.Videos.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Empty(await db.VideoFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Contains("1 unsettled file deferred", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_SkipsVideoRejectedByFfprobeWithoutCreatingLibraryRecord()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "rejected.mp4"));
            await using var environment = await CreateBareEnvironmentAsync(
                tempRoot,
                new StubMediaProbeService(MediaProbeResult.Rejected("invalid media data")));

            environment.Service.StartScan();

            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Empty(await db.Videos.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Empty(await db.VideoFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Contains("1 invalid media file skipped", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_DoesNotValidateRejectedFileAgainUntilItChanges()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "rejected.mp4");
            await WriteValidVideoAsync(videoPath);
            var probe = new StubMediaProbeService(MediaProbeResult.RejectedContent("invalid media data"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);

            environment.Service.StartScan();
            Assert.Equal(1, probe.CallCount);
            Assert.Contains("1 invalid media file skipped", environment.JobService.LatestSubTask);

            environment.Service.StartScan();
            Assert.Equal(1, probe.CallCount);
            Assert.Contains("0 invalid media files skipped", environment.JobService.LatestSubTask);
            Assert.Contains("1 previously rejected file unchanged", environment.JobService.LatestSubTask);

            await WriteValidVideoAsync(videoPath, minimumLength: 5000);
            environment.Service.StartScan();
            Assert.Equal(2, probe.CallCount);
            Assert.Contains("1 invalid media file skipped", environment.JobService.LatestSubTask);

            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            var remembered = await db.ScanRejectedFiles.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(new FileInfo(videoPath).Length, remembered.Size);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ValidatesRejectedFileAgainWhenItsModifiedTimeMovesBack()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "rejected.mp4");
            await WriteValidVideoAsync(videoPath);
            var probe = new StubMediaProbeService(MediaProbeResult.RejectedContent("invalid media data"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);

            environment.Service.StartScan();
            Assert.Equal(1, probe.CallCount);

            // A replacement copied with its original, older time and the same size is still a different file.
            File.SetLastWriteTimeUtc(videoPath, File.GetLastWriteTimeUtc(videoPath).AddHours(-1));
            environment.Service.StartScan();

            Assert.Equal(2, probe.CallCount);
            Assert.Contains("1 invalid media file skipped", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_DoesNotRememberEmptyFileDeferredOnlyForTheQuietPeriod()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            // Inside the quiet period nothing is known about the file yet, not even that it is empty: an empty text file is a
            // valid document and is deferred the same way.
            var emptyPath = Path.Combine(tempRoot, "empty.mp4");
            await File.WriteAllBytesAsync(emptyPath, [], TestContext.Current.CancellationToken);
            var probe = new StubMediaProbeService(MediaProbeResult.RejectedContent("invalid media data"));
            var clock = new ManualTimeProvider(new DateTimeOffset(File.GetLastWriteTimeUtc(emptyPath), TimeSpan.Zero));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe, clock);

            environment.Service.StartScan();

            Assert.Contains("1 unsettled file deferred", environment.JobService.LatestSubTask);
            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            // No verdict is kept, only an entry that makes the next scan try the file again.
            Assert.Equal(ScanRejectedFile.RetrySize, Assert.Single(await db.ScanRejectedFiles.ToListAsync(TestContext.Current.CancellationToken)).Size);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ValidatesRejectedFileAgainWhenRewrittenWithinTheSameSecond()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "rejected.mp4");
            await WriteValidVideoAsync(videoPath);
            var wholeSecond = new DateTime(2024, 5, 6, 7, 8, 9, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(videoPath, wholeSecond);
            var probe = new StubMediaProbeService(MediaProbeResult.RejectedContent("invalid media data"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);

            environment.Service.StartScan();
            environment.Service.StartScan();
            Assert.Equal(1, probe.CallCount);

            // Same size, same second: only the fraction tells the replacement from the file that was rejected.
            File.SetLastWriteTimeUtc(videoPath, wholeSecond.AddMilliseconds(300));
            environment.Service.StartScan();
            Assert.Equal(2, probe.CallCount);

            environment.Service.StartScan();
            Assert.Equal(2, probe.CallCount);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_DoesNotRememberProbeRejectionThatIsNotAboutContent()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "valid.mp4"));
            // What FFprobe reports for a file it may not read, or a read that fails part-way: a rejection, but not of the data.
            var probe = new StubMediaProbeService(MediaProbeResult.Rejected("Input/output error"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);

            environment.Service.StartScan();
            environment.Service.StartScan();

            Assert.Equal(2, probe.CallCount);
            Assert.Contains("1 invalid media file skipped", environment.JobService.LatestSubTask);
            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            // No verdict is kept, only an entry that makes the next scan try the file again.
            Assert.Equal(ScanRejectedFile.RetrySize, Assert.Single(await db.ScanRejectedFiles.ToListAsync(TestContext.Current.CancellationToken)).Size);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData("{\"error\":{\"code\":-1094995529,\"string\":\"Invalid data found when processing input\"}}", true)]
    [InlineData("{\"error\":{\"code\":-13,\"string\":\"Permission denied\"}}", false)]
    [InlineData("{\"error\":{\"code\":-5,\"string\":\"Input/output error\"}}", false)]
    [InlineData("{\"format\":{}}", false)]
    [InlineData("not json", false)]
    [InlineData("", false)]
    public void FfprobeReportsInvalidDataOnlyForItsInvalidDataError(string json, bool expected)
        => Assert.Equal(expected, FfprobeMediaProbeService.ReportsInvalidData(json));

    [Fact]
    public void UnimportedFileHealthIssueSaysWhenTheFileIsTriedAgain()
    {
        var remembered = ScanFileValidationResult.Invalid("the ISO media container is shorter than a declared box");
        var retried = ScanFileValidationResult.Invalid("Header missing") with { ContentConfirmed = false };

        var rememberedDetail = Cove.Api.Services.Health.Checks.UnreadableMediaHealthCheck.DescribeUnimported("/library/a.mp4", ScanMediaKind.Video, remembered).Detail;
        var retriedDetail = Cove.Api.Services.Health.Checks.UnreadableMediaHealthCheck.DescribeUnimported("/library/b.mp3", ScanMediaKind.Audio, retried).Detail;

        Assert.Contains("when its size or modified time changes", rememberedDetail);
        Assert.Contains("on every scan", retriedDetail);
    }

    [Fact]
    [RequiresPostgres]
    public async Task FileHealthRecorderReportsWhetherRecordingSucceeded()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);
            var scopeFactory = environment.Services.GetRequiredService<IServiceScopeFactory>();

            // The scan remembers its rejections only when this says the findings were recorded.
            Assert.True(await Cove.Api.Services.Health.FileHealthIssueRecorder.RunAsync(scopeFactory, _ => Task.CompletedTask));
            Assert.False(await Cove.Api.Services.Health.FileHealthIssueRecorder.RunAsync(scopeFactory, _ => throw new InvalidOperationException("database unavailable")));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ForcedRescanThatCannotProbeDropsTheEarlierRejection()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "video.mp4"));
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-20));
            var probe = new StubMediaProbeService(MediaProbeResult.RejectedContent("invalid media data"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);

            environment.Service.StartScan();
            Assert.Equal(1, probe.CallCount);

            environment.Service.StartScan();
            environment.Service.StartScan();
            Assert.Contains(environment.JobService.SubTasks, message => message.Contains("1 unchanged folder skipped", StringComparison.Ordinal));
            Assert.Equal(1, probe.CallCount);
            // The forced rescan reaches no verdict at all. The old one must not survive it.
            probe.FailHealth = true;
            probe.Result = MediaProbeResult.ToolUnavailable("FFprobe is unavailable");
            environment.Service.StartScan(new ScanOperationOptions { Rescan = true, Paths = [Path.Combine(tempRoot, "video.mp4")] });
            Assert.Equal(2, probe.CallCount);
            probe.FailHealth = false;

            probe.Result = MediaProbeResult.Succeeded(ValidVideoProbeJson);
            environment.Service.StartScan();

            Assert.Equal(3, probe.CallCount);
            Assert.Contains("1 imported", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ValidatesImportedFileRestoredToItsKnownStateAfterARejection()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "video.mp4");
            await WriteValidVideoAsync(videoPath);
            var originalBytes = await File.ReadAllBytesAsync(videoPath, TestContext.Current.CancellationToken);
            var originalTime = File.GetLastWriteTimeUtc(videoPath);
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);

            environment.Service.StartScan();
            Assert.Contains("1 imported", environment.JobService.LatestSubTask);
            Assert.Equal(1, probe.CallCount);

            // The imported file is overwritten with something unusable, which the scan rejects and remembers.
            await WriteValidVideoAsync(videoPath, minimumLength: 5000);
            probe.Result = MediaProbeResult.RejectedContent("invalid media data");
            environment.Service.StartScan();
            Assert.Equal(2, probe.CallCount);
            Assert.Contains("1 invalid media file skipped", environment.JobService.LatestSubTask);

            // Restored with its original size and time, it looks unchanged to the library. It is still validated once,
            // and the rejection goes.
            await File.WriteAllBytesAsync(videoPath, originalBytes, TestContext.Current.CancellationToken);
            File.SetLastWriteTimeUtc(videoPath, originalTime);
            probe.Result = MediaProbeResult.ToolUnavailable("FFprobe is unavailable");
            environment.Service.StartScan();
            Assert.Equal(3, probe.CallCount);
            probe.Result = MediaProbeResult.Succeeded(ValidVideoProbeJson);
            environment.Service.StartScan();
            Assert.Equal(4, probe.CallCount);

            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                Assert.Empty(await db.ScanRejectedFiles.ToListAsync(TestContext.Current.CancellationToken));
            }

            environment.Service.StartScan();
            Assert.Equal(4, probe.CallCount);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Theory]
    [RequiresPostgres]
    // Rejected by a version that did not recognize the tail; the container check accepts it now.
    [InlineData(XmpMetaTail, "the ISO media container is shorter than a declared box", false, true)]
    [InlineData(XmpMetaTail, "the ISO media container is shorter than a declared box", true, true)]
    // Still cut short, so it stays rejected without a full validation.
    [InlineData("\0\0\0\u0040udta1234", "the ISO media container is shorter than a declared box", false, false)]
    // Rejected for another reason, which the container check says nothing about.
    [InlineData(XmpMetaTail, "invalid media data", false, false)]
    public async Task StartScan_ImportsUnchangedFileOnceTheContainerCheckNoLongerRejectsIt(string tail, string reason, bool scanFileOnly, bool recovers)
    {
        var ct = TestContext.Current.CancellationToken;
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "rejected.mp4");
            await WriteValidVideoAsync(videoPath);
            await File.AppendAllTextAsync(videoPath, tail, ct);
            var modTime = new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(videoPath, modTime);
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                db.ScanRejectedFiles.Add(new ScanRejectedFile
                {
                    Path = ScanPath.NormalizeStoredFilePath(videoPath),
                    Size = new FileInfo(videoPath).Length,
                    ModTime = modTime,
                    Reason = reason,
                });
                await db.SaveChangesAsync(ct);
            }

            environment.Service.StartScan(scanFileOnly ? new ScanOperationOptions { Paths = [videoPath] } : null);

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Equal(recovers ? 1 : 0, await verificationDb.VideoFiles.CountAsync(ct));
            Assert.Equal(recovers ? 0 : 1, await verificationDb.ScanRejectedFiles.CountAsync(ct));
            if (!recovers)
            {
                Assert.Equal(0, probe.CallCount);
                Assert.Contains("1 previously rejected file unchanged", environment.JobService.LatestSubTask);
            }
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_RemembersTheNewReasonWhenARetriedTruncatedFileIsRejectedAgain()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "rejected.mp4");
            await WriteValidVideoAsync(videoPath);
            await File.AppendAllTextAsync(videoPath, XmpMetaTail, ct);
            // Old enough for the scan to verify the directory and skip listing it later.
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-20));
            var probe = new StubMediaProbeService(MediaProbeResult.RejectedContent("invalid media data"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);
            async Task<ScanRejectedFile> UpdateRememberedAsync(string? reason)
            {
                await using var scope = environment.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var remembered = await db.ScanRejectedFiles.SingleAsync(ct);
                remembered.Reason = reason ?? remembered.Reason;
                await db.SaveChangesAsync(ct);
                return remembered;
            }

            // The first scan remembers the file and the second verifies its directory, as after normal use.
            environment.Service.StartScan();
            environment.Service.StartScan();
            Assert.Equal(1, probe.CallCount);
            await UpdateRememberedAsync("the ISO media container is shorter than a declared box");

            // The container check passes now, so the file is validated in full, once.
            environment.Service.StartScan();
            Assert.Equal(2, probe.CallCount);
            Assert.Contains(environment.JobService.SubTasks, task => task.Contains("1 unchanged folder skipped"));
            Assert.Equal("invalid media data", (await UpdateRememberedAsync(null)).Reason);

            environment.Service.StartScan();
            Assert.Equal(2, probe.CallCount);
            Assert.Contains("1 previously rejected file unchanged", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ForcedRescanValidatesRejectedFileAgain()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "rejected.mp4"));
            var probe = new StubMediaProbeService(MediaProbeResult.RejectedContent("invalid media data"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);

            environment.Service.StartScan();
            environment.Service.StartScan(new ScanOperationOptions { Rescan = true });

            Assert.Equal(2, probe.CallCount);
            Assert.Contains("1 invalid media file skipped", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_DoesNotRememberFileWhoseProbeCouldNotRun()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "valid.mp4"));
            var probe = new StubMediaProbeService(MediaProbeResult.ToolUnavailable("FFprobe is unavailable"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);

            environment.Service.StartScan();
            environment.Service.StartScan();

            Assert.Equal(2, probe.CallCount);
            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            // No verdict is kept, only an entry that makes the next scan try the file again.
            Assert.Equal(ScanRejectedFile.RetrySize, Assert.Single(await db.ScanRejectedFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken)).Size);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ForgetsRejectedFileThatWasDeleted()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "rejected.mp4");
            await WriteValidVideoAsync(videoPath);
            await using var environment = await CreateBareEnvironmentAsync(
                tempRoot,
                new StubMediaProbeService(MediaProbeResult.RejectedContent("invalid media data")));

            environment.Service.StartScan();
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                Assert.Single(await db.ScanRejectedFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            }

            File.Delete(videoPath);
            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Empty(await verificationDb.ScanRejectedFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ImportsRejectedFileCompletedInPlaceInsideVerifiedDirectory()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "known.mp4"));
            var placeholderPath = Path.Combine(tempRoot, "downloading.mp4");
            await File.WriteAllBytesAsync(placeholderPath, [], TestContext.Current.CancellationToken);
            File.SetLastWriteTimeUtc(placeholderPath, DateTime.UtcNow.AddMinutes(-30));
            var directoryModTime = DateTime.UtcNow.AddMinutes(-20);
            Directory.SetLastWriteTimeUtc(tempRoot, directoryModTime);
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);

            // The first scan defers the placeholder and remembers it; the second finds it unchanged and can verify the directory.
            environment.Service.StartScan();
            Assert.Contains("1 unsettled file deferred", environment.JobService.LatestSubTask);
            environment.Service.StartScan();
            Assert.Contains("0 unsettled files deferred", environment.JobService.LatestSubTask);

            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                Assert.NotNull((await db.Folders.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).ScanVerifiedAt);
            }

            environment.Service.StartScan();
            Assert.Contains(environment.JobService.SubTasks, message => message.Contains("1 unchanged folder skipped", StringComparison.Ordinal));
            Assert.Contains("1 previously rejected file unchanged", environment.JobService.LatestSubTask);

            // The download finishes in place: the directory entry, and so the directory's modified time, stays as it was.
            await WriteValidVideoAsync(placeholderPath, minimumLength: 5000);
            File.SetLastWriteTimeUtc(placeholderPath, DateTime.UtcNow.AddMinutes(-10));
            Directory.SetLastWriteTimeUtc(tempRoot, directoryModTime);

            environment.Service.StartScan();

            Assert.Contains("1 imported", environment.JobService.LatestSubTask);
            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Equal(2, await verificationDb.VideoFiles.CountAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Empty(await verificationDb.ScanRejectedFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Null((await verificationDb.Folders.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).ScanVerifiedAt);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_RemembersGalleryArchiveWhoseEntriesCannotBeRead()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var imagePath = Path.Combine(tempRoot, "image.jpg");
            await WriteValidImageAsync(imagePath);
            var zipPath = Path.Combine(tempRoot, "broken.zip");
            using (var archive = ZipFile.Open(zipPath, ZipArchiveMode.Create))
                archive.CreateEntryFromFile(imagePath, "image.jpg", CompressionLevel.NoCompression);
            File.Delete(imagePath);

            // Break the entry's local header and leave the central directory intact, as a partly downloaded archive can be.
            var bytes = await File.ReadAllBytesAsync(zipPath, TestContext.Current.CancellationToken);
            bytes[0] = 0;
            bytes[1] = 0;
            await File.WriteAllBytesAsync(zipPath, bytes, TestContext.Current.CancellationToken);
            File.SetLastWriteTimeUtc(zipPath, DateTime.UtcNow.AddMinutes(-10));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);

            environment.Service.StartScan();
            Assert.Contains("1 file failure", environment.JobService.LatestSubTask);

            environment.Service.StartScan();
            Assert.Contains("0 file failures", environment.JobService.LatestSubTask);
            Assert.Contains("1 previously rejected file unchanged", environment.JobService.LatestSubTask);

            // The archive passed validation and failed while it was read, so nothing but this reports it once it is left alone.
            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            var issue = Assert.Single(await db.FileHealthIssues.ToListAsync(TestContext.Current.CancellationToken));
            Assert.EndsWith("broken.zip", issue.Path);
            Assert.Equal(FileHealthIssueStatus.Open, issue.Status);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_DefersRecentlyModifiedFileWithoutRunningProbeThenImportsItLater()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "recent.mp4");
            await WriteValidVideoAsync(videoPath);
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));
            // The clock stands still at the file's modification time, so creating the environment cannot use up the quiet period.
            var clock = new ManualTimeProvider(new DateTimeOffset(File.GetLastWriteTimeUtc(videoPath), TimeSpan.Zero));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe, clock);

            environment.Service.StartScan();

            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                Assert.Empty(await db.VideoFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            }
            Assert.Equal(0, probe.CallCount);
            Assert.Contains("1 unsettled file deferred", environment.JobService.LatestSubTask);

            clock.Advance(ScanFileValidator.FileQuietPeriod + TimeSpan.FromSeconds(1));
            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Single(await verificationDb.VideoFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(1, probe.CallCount);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ReportsUnavailableProbeAsFileFailureRatherThanInvalidMedia()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "valid.mp4"));
            var probe = new StubMediaProbeService(MediaProbeResult.ToolUnavailable("FFprobe is unavailable"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);

            environment.Service.StartScan();

            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Empty(await db.VideoFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Contains("0 invalid media files skipped", environment.JobService.LatestSubTask);
            Assert.Contains("1 file failure", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_DefersFileThatChangesDuringProbeAndImportsItOnRetry()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "changing.mp4");
            await WriteValidVideoAsync(videoPath);
            var mutated = 0;
            var probe = new StubMediaProbeService(
                MediaProbeResult.Succeeded(ValidVideoProbeJson),
                path =>
                {
                    if (Interlocked.Exchange(ref mutated, 1) != 0)
                        return;

                    using var stream = new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.ReadWrite);
                    stream.Position = stream.Length - 1;
                    var original = stream.ReadByte();
                    stream.Position = stream.Length - 1;
                    stream.WriteByte((byte)(original ^ 1));
                });
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);

            environment.Service.StartScan();

            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                Assert.Empty(await db.VideoFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            }
            Assert.Contains("1 unsettled file deferred", environment.JobService.LatestSubTask);

            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Single(await verificationDb.VideoFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_AcceptsVideoStreamWithoutDeclaredDuration()
    {
        const string probeJson = """
            { "streams": [{ "codec_type": "video", "codec_name": "h264", "width": 16, "height": 16 }] }
            """;
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "unknown-duration.mp4"));
            await using var environment = await CreateBareEnvironmentAsync(
                tempRoot,
                new StubMediaProbeService(MediaProbeResult.Succeeded(probeJson)));

            environment.Service.StartScan();

            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            var file = await db.VideoFiles.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(0, file.Duration);
            Assert.Contains("1 imported", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_SkipsCorruptImageWithoutCreatingLibraryRecord()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await File.WriteAllBytesAsync(Path.Combine(tempRoot, "corrupt.jpg"), [1, 2, 3, 4], TestContext.Current.CancellationToken);
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);

            environment.Service.StartScan();

            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Empty(await db.Images.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Empty(await db.ImageFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Contains("1 invalid media file skipped", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_SkipsCorruptGalleryWithoutCreatingLibraryRecord()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await File.WriteAllBytesAsync(Path.Combine(tempRoot, "corrupt.zip"), [1, 2, 3, 4], TestContext.Current.CancellationToken);
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);

            environment.Service.StartScan();

            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Empty(await db.Galleries.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Empty(await db.GalleryFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Contains("1 invalid media file skipped", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ChangedGalleryArchiveReconcilesImagesAndMetadata()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var archivePath = Path.Combine(tempRoot, "gallery.zip");
            CreateGalleryArchive(archivePath, ("removed.jpg", new byte[] { 1 }), ("kept.jpg", new byte[] { 2 }));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();

            int keptImageId;
            await using (var initialScope = environment.Services.CreateAsyncScope())
            {
                var initialDb = initialScope.ServiceProvider.GetRequiredService<CoveContext>();
                keptImageId = (await initialDb.Images.SingleAsync(image => image.Title == "kept", TestContext.Current.CancellationToken)).Id;
            }

            var replacementTime = DateTime.UtcNow.AddMinutes(-1);
            CreateGalleryArchive(archivePath, ("kept.jpg", new byte[] { 3, 4 }), ("added.jpg", new byte[] { 5 }));
            File.SetLastWriteTimeUtc(archivePath, replacementTime);
            var replacementInfo = new FileInfo(archivePath);
            environment.Service.StartScan();

            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            var galleryFile = await db.GalleryFiles.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
            var images = await db.Images
                .Include(image => image.Files)
                .OrderBy(image => image.Title)
                .ToListAsync(cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(replacementInfo.Length, galleryFile.Size);
            Assert.Equal(ScanPath.NormalizeFileModTime(replacementInfo.LastWriteTimeUtc), galleryFile.ModTime);
            Assert.Equal(new[] { "added", "kept" }, images.Select(image => image.Title));
            Assert.Equal(new long[] { 1, 2 }, images.SelectMany(image => image.Files).OrderBy(file => file.Size).Select(file => file.Size));
            Assert.Equal(keptImageId, images.Single(image => image.Title == "kept").Id);
            Assert.Contains("1 updated", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ForcedUnchangedGalleryRescanPreservesExistingImages()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var archivePath = Path.Combine(tempRoot, "gallery.zip");
            CreateGalleryArchive(archivePath, ("image.jpg", new byte[] { 1 }));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();

            int imageId;
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                imageId = (await db.Images.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).Id;
            }

            environment.Service.StartScan(new ScanOperationOptions { Rescan = true });

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Equal(imageId, (await verificationDb.Images.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).Id);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_InvalidChangedGalleryArchivePreservesExistingGallery()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var archivePath = Path.Combine(tempRoot, "gallery.zip");
            CreateGalleryArchive(archivePath, ("image.jpg", new byte[] { 1 }));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();

            GalleryFile originalFile;
            int originalImageId;
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                originalFile = await db.GalleryFiles.AsNoTracking().SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
                originalImageId = (await db.Images.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).Id;
            }

            await File.WriteAllBytesAsync(archivePath, [1, 2, 3, 4, 5], TestContext.Current.CancellationToken);
            File.SetLastWriteTimeUtc(archivePath, DateTime.UtcNow.AddMinutes(-1));
            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            var preservedFile = await verificationDb.GalleryFiles.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(originalFile.Size, preservedFile.Size);
            Assert.Equal(originalFile.ModTime, preservedFile.ModTime);
            Assert.Equal(originalImageId, (await verificationDb.Images.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).Id);
            Assert.Contains("1 invalid media file skipped", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ChangedGalleryArchiveDeduplicatesInternalEntryNames()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var archivePath = Path.Combine(tempRoot, "gallery.zip");
            CreateGalleryArchive(archivePath, ("original.jpg", new byte[] { 1 }));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();

            CreateGalleryArchive(archivePath, ("duplicate.jpg", new byte[] { 2 }), ("duplicate.jpg", new byte[] { 3 }));
            File.SetLastWriteTimeUtc(archivePath, DateTime.UtcNow.AddMinutes(-1));
            environment.Service.StartScan();

            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            var image = await db.Images.Include(item => item.Files).SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal("duplicate", image.Title);
            Assert.Equal(1, image.Files.Single().Size);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_SkipsTruncatedEpubWithoutCreatingLibraryRecord()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await File.WriteAllBytesAsync(Path.Combine(tempRoot, "truncated.epub"), [0x50, 0x4B, 0x03, 0x04], TestContext.Current.CancellationToken);
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);

            environment.Service.StartScan();

            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Empty(await db.TextDocuments.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Empty(await db.TextFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Contains("1 invalid media file skipped", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ValidatesAndImportsAudioWithOneProbe()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await File.WriteAllBytesAsync(Path.Combine(tempRoot, "track.mp3"), [1, 2, 3, 4], TestContext.Current.CancellationToken);
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(ValidAudioProbeJson));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);

            environment.Service.StartScan(new ScanOperationOptions { GenerateAudioPhashes = true });

            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            var audio = await db.Audios.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
            var file = await db.AudioFiles.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal("Track", audio.Title);
            Assert.Equal("mp3", file.AudioCodec);
            Assert.Equal(12.5, file.Duration);
            Assert.Equal(1, probe.CallCount);
            Assert.Contains("1 asset generation failure", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ImportsPreviouslySkippedVideoAfterCopyCompletes()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "copying.mp4");
            await File.WriteAllBytesAsync(videoPath, [], TestContext.Current.CancellationToken);
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);

            environment.Service.StartScan();
            await WriteValidVideoAsync(videoPath);
            environment.Service.StartScan();

            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            var file = await db.VideoFiles.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
            Assert.True(file.Width > 0);
            Assert.True(file.Height > 0);
            Assert.True(file.Duration > 0);
            Assert.Contains("1 imported", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_VerifiesUnchangedDirectoryBeforeSkippingItsFiles()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "known.mp4");
            await WriteValidVideoAsync(videoPath);
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-10));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);

            environment.Service.StartScan();

            await using (var firstScope = environment.Services.CreateAsyncScope())
            {
                var firstDb = firstScope.ServiceProvider.GetRequiredService<CoveContext>();
                Assert.Null((await firstDb.Folders.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).ScanVerifiedAt);
            }

            environment.Service.StartScan();

            await using (var secondScope = environment.Services.CreateAsyncScope())
            {
                var secondDb = secondScope.ServiceProvider.GetRequiredService<CoveContext>();
                Assert.NotNull((await secondDb.Folders.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).ScanVerifiedAt);
            }

            environment.Service.StartScan();

            Assert.Contains(environment.JobService.SubTasks, message => message.Contains("1 unchanged folder skipped", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_RetriesCompletedCopyAfterPartialFileMadeVerifiedDirectoryDirty()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "known.mp4"));
            var firstDirectoryModTime = DateTime.UtcNow.AddMinutes(-20);
            Directory.SetLastWriteTimeUtc(tempRoot, firstDirectoryModTime);
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();
            environment.Service.StartScan();

            var copyingPath = Path.Combine(tempRoot, "copying.mp4");
            await File.WriteAllBytesAsync(copyingPath, [], TestContext.Current.CancellationToken);
            var copyStartedDirectoryModTime = DateTime.UtcNow.AddMinutes(-10);
            Directory.SetLastWriteTimeUtc(tempRoot, copyStartedDirectoryModTime);

            environment.Service.StartScan();

            await using (var partialScope = environment.Services.CreateAsyncScope())
            {
                var partialDb = partialScope.ServiceProvider.GetRequiredService<CoveContext>();
                Assert.Null((await partialDb.Folders.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).ScanVerifiedAt);
            }

            await WriteValidVideoAsync(copyingPath);
            Assert.Equal(copyStartedDirectoryModTime, Directory.GetLastWriteTimeUtc(tempRoot));

            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Equal(2, await verificationDb.VideoFiles.CountAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Contains("1 imported", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ForceRescanBypassesVerifiedDirectory()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "known.mp4"));
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-10));
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);
            environment.Service.StartScan();
            environment.Service.StartScan();
            environment.Service.StartScan();
            Assert.Equal(1, probe.CallCount);

            environment.Service.StartScan(new ScanOperationOptions { Rescan = true });

            Assert.Equal(2, probe.CallCount);
            Assert.Contains("1 updated", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_AssetGenerationScansVerifyAndSkipUnchangedDirectory()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "known.mp4"));
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-10));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            ScanOperationOptions AssetOptions() => new()
            {
                GenerateCovers = true,
                GeneratePreviews = true,
                GenerateSprites = true,
                GeneratePhashes = true,
                GenerateMd5 = true,
            };

            environment.Service.StartScan(AssetOptions());
            environment.Service.StartScan(AssetOptions());

            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                Assert.NotNull((await db.Folders.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).ScanVerifiedAt);
            }

            Assert.DoesNotContain(environment.JobService.SubTasks, message => message.Contains("unchanged folder skipped", StringComparison.Ordinal));

            environment.Service.StartScan(AssetOptions());

            Assert.Contains(environment.JobService.SubTasks, message => message.Contains("1 unchanged folder skipped", StringComparison.Ordinal));
            Assert.Equal(1, environment.ThumbnailService.VideoThumbnailCallCount);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_AssetGenerationFindsNewFileInsideVerifiedDirectory()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "known.mp4"));
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-10));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();
            environment.Service.StartScan();

            // Adding a file changes the directory's modified time, which is what ends the skip.
            await WriteValidVideoAsync(Path.Combine(tempRoot, "new.mp4"), minimumLength: 5000);
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-5));
            environment.Service.StartScan(new ScanOperationOptions { GenerateCovers = true });

            Assert.Contains("1 imported", environment.JobService.LatestSubTask);
            Assert.Equal(1, environment.ThumbnailService.VideoThumbnailCallCount);

            // The import leaves the directory pending, so the next scan reads it again before it can be skipped.
            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Null((await db.Folders.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).ScanVerifiedAt);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_InPlaceChangeInsideVerifiedDirectoryNeedsForcedRescanToRegenerateAssets()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "known.mp4");
            await WriteValidVideoAsync(videoPath);
            var stableDirectoryModTime = DateTime.UtcNow.AddMinutes(-10);
            Directory.SetLastWriteTimeUtc(tempRoot, stableDirectoryModTime);
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();
            environment.Service.StartScan();

            await WriteValidVideoAsync(videoPath, minimumLength: 5000);
            Directory.SetLastWriteTimeUtc(tempRoot, stableDirectoryModTime);
            environment.Service.StartScan(new ScanOperationOptions
            {
                GenerateCovers = true,
                GeneratePreviews = true,
                GenerateSprites = true,
            });

            Assert.Equal(0, environment.ThumbnailService.VideoThumbnailCallCount);
            Assert.Contains(environment.JobService.SubTasks, message => message.Contains("1 unchanged folder skipped", StringComparison.Ordinal));

            environment.Service.StartScan(new ScanOperationOptions
            {
                Rescan = true,
                GenerateCovers = true,
                GeneratePreviews = true,
                GenerateSprites = true,
            });

            Assert.Equal(1, environment.ThumbnailService.VideoThumbnailCallCount);
            Assert.Equal(1, environment.ThumbnailService.VideoPreviewCallCount);
            Assert.Equal(1, environment.ThumbnailService.VideoSpriteCallCount);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [RequiresPostgres]
    public async Task StartScan_MakesStereoscopicVrAssetsOnlyWhenAskedAndOnlyForVrVideos(bool vrStereo)
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "headset_180_sbs.mp4"));
            await WriteValidVideoAsync(Path.Combine(tempRoot, "flat.mp4"), minimumLength: 5000);
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);

            // The 2D cover and preview are asked for either way; they must not bring the 3D ones along.
            environment.Service.StartScan(new ScanOperationOptions
            {
                GenerateCovers = true,
                GeneratePreviews = true,
                GenerateVrStereo = vrStereo,
            });

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            var vrVideoId = (await verificationDb.Videos.SingleAsync(video => video.IsVr, TestContext.Current.CancellationToken)).Id;
            int[] expected = vrStereo ? [vrVideoId] : [];

            Assert.Equal(2, environment.ThumbnailService.VideoThumbnailCallCount);
            Assert.Equal(2, environment.ThumbnailService.VideoPreviewCallCount);
            Assert.Equal(expected, environment.ThumbnailService.VrCardVideoIds);
            Assert.Equal(expected, environment.ThumbnailService.VrPreviewVideoIds);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ExplicitUnchangedAssetGenerationBypassesVerifiedDirectory()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "known.mp4"));
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-10));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();
            environment.Service.StartScan();

            environment.Service.StartScan(new ScanOperationOptions
            {
                IncludeUnchangedFilesInAssetGeneration = true,
                GenerateCovers = true,
            });

            Assert.Equal(1, environment.ThumbnailService.VideoThumbnailCallCount);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ScanPolicyChangeInvalidatesVerifiedDirectory()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "known.mp4"));
            await WriteValidVideoAsync(Path.Combine(tempRoot, "later.covevideo"));
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-10));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();
            environment.Service.StartScan();

            environment.Config.VideoExtensions.Add(".covevideo");
            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Equal(2, await verificationDb.VideoFiles.CountAsync(cancellationToken: TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ConfiguredExcludePatternsSupportGlobsAndLiteralFragments()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        var nestedRoot = Path.Combine(tempRoot, "nested");
        Directory.CreateDirectory(nestedRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "included.mp4"));
            await WriteValidVideoAsync(Path.Combine(tempRoot, "._root.mp4"));
            await WriteValidVideoAsync(Path.Combine(nestedRoot, "._nested.mp4"));
            await WriteValidVideoAsync(Path.Combine(nestedRoot, "Sample-vacation-photo.mp4"));
            await WriteValidVideoAsync(Path.Combine(nestedRoot, "literal-fragment.mp4"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Config.ExcludePatterns =
            [
                "._*",
                "**/Sample-vacation-p*",
                "literal-fragment",
            ];

            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            var file = await verificationDb.VideoFiles.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal("included.mp4", file.Basename);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ConfiguredImageExcludeGlobDoesNotExcludeOtherMediaTypes()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidImageAsync(Path.Combine(tempRoot, "matched.jpg"));
            await WriteValidVideoAsync(Path.Combine(tempRoot, "matched.mp4"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Config.ExcludeImagePatterns = ["**/match*"];

            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Empty(await verificationDb.ImageFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal("matched.mp4", (await verificationDb.VideoFiles.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).Basename);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Theory]
    [InlineData("._*", "nested/deeper/._hidden.mp4", true)]
    [InlineData("*/._*", "nested/._hidden.mp4", true)]
    [InlineData("*/._*", "nested/deeper/._hidden.mp4", false)]
    [InlineData("**/._*", "._hidden.mp4", true)]
    [InlineData("**/._*", "nested/deeper/._hidden.mp4", true)]
    [InlineData("nested\\*.mp4", "nested/FILE.mp4", true)]
    [InlineData("nested/file?.mp4", "nested/file1.mp4", true)]
    [InlineData("nested/file?.mp4", "nested/file10.mp4", false)]
    [InlineData("   ", "nested/file.mp4", false)]
    public void ConfiguredScanPatternMatcher_UsesPathAwareCaseInsensitiveGlobSemantics(
        string pattern,
        string relativePath,
        bool expected)
    {
        var config = new CoveConfiguration { ExcludePatterns = [pattern] };
        var matcher = new ConfiguredScanPatternMatcher(config);
        var fullPath = Path.Combine(Path.GetPathRoot(Environment.CurrentDirectory)!, "library", relativePath.Replace('/', Path.DirectorySeparatorChar));

        Assert.Equal(expected, matcher.IsGloballyExcluded(fullPath, relativePath));
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ConfiguredExcludeGlobAppliesToSelectedFileTarget()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        var nestedRoot = Path.Combine(tempRoot, "nested");
        Directory.CreateDirectory(nestedRoot);

        try
        {
            var excludedPath = Path.Combine(nestedRoot, "selected.mp4");
            await WriteValidVideoAsync(excludedPath);
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Config.ExcludePatterns = ["nested/*.mp4"];

            environment.Service.StartScan(new ScanOperationOptions { Paths = [excludedPath] });

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Empty(await verificationDb.VideoFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ConfiguredExcludeGlobUsesLibraryRootForSelectedDirectoryTarget()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        var nestedRoot = Path.Combine(tempRoot, "nested");
        Directory.CreateDirectory(nestedRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(nestedRoot, "selected.mp4"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Config.ExcludePatterns = ["nested/*.mp4"];

            environment.Service.StartScan(new ScanOperationOptions { Paths = [nestedRoot] });

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Empty(await verificationDb.VideoFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ConfiguredScanPatternMatcher_AppliesGalleryGlobsOnlyToGalleryExtensions()
    {
        var config = new CoveConfiguration { ExcludeGalleryPatterns = ["**/match*"] };
        var matcher = new ConfiguredScanPatternMatcher(config);
        var fullPath = Path.Combine(Path.GetPathRoot(Environment.CurrentDirectory)!, "library", "nested", "matched.zip");

        Assert.True(matcher.IsMediaTypeExcluded(fullPath, "nested/matched.zip", ".zip", ImageExtensions, GalleryExtensions));
        Assert.False(matcher.IsMediaTypeExcluded(fullPath, "nested/matched.jpg", ".jpg", ImageExtensions, GalleryExtensions));
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_SelectiveScanCheckpointDoesNotHideFilesFromLaterFullScan()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        var nestedRoot = Path.Combine(tempRoot, "nested");
        Directory.CreateDirectory(nestedRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(nestedRoot, "known.mp4"));
            await WriteValidImageAsync(Path.Combine(nestedRoot, "not-selected.jpg"));
            Directory.SetLastWriteTimeUtc(nestedRoot, DateTime.UtcNow.AddMinutes(-10));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Config.CovePaths.Add(new CovePath { Path = nestedRoot, ExcludeImage = true });

            var selectiveOptions = new ScanOperationOptions { Paths = [nestedRoot] };
            environment.Service.StartScan(selectiveOptions);
            environment.Service.StartScan(selectiveOptions);
            environment.Service.StartScan(selectiveOptions);

            await using (var selectiveScope = environment.Services.CreateAsyncScope())
            {
                var selectiveDb = selectiveScope.ServiceProvider.GetRequiredService<CoveContext>();
                Assert.Single(await selectiveDb.VideoFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
                Assert.Empty(await selectiveDb.ImageFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
                Assert.Contains(environment.JobService.SubTasks, message => message.Contains("1 unchanged folder skipped", StringComparison.Ordinal));
            }

            environment.Service.StartScan();

            await using var fullScope = environment.Services.CreateAsyncScope();
            var fullDb = fullScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Single(await fullDb.ImageFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_TraversesVerifiedParentToFindChangesInExistingChildDirectory()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        var childDirectory = Path.Combine(tempRoot, "child");
        Directory.CreateDirectory(childDirectory);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "parent.mp4"));
            await WriteValidVideoAsync(Path.Combine(childDirectory, "child.mp4"));
            var oldModTime = DateTime.UtcNow.AddMinutes(-10);
            Directory.SetLastWriteTimeUtc(childDirectory, oldModTime);
            Directory.SetLastWriteTimeUtc(tempRoot, oldModTime);
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();
            environment.Service.StartScan();

            var parentModTime = Directory.GetLastWriteTimeUtc(tempRoot);
            await WriteValidVideoAsync(Path.Combine(childDirectory, "new-child.mp4"));
            Assert.Equal(parentModTime, Directory.GetLastWriteTimeUtc(tempRoot));

            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Equal(3, await verificationDb.VideoFiles.CountAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Contains(environment.JobService.SubTasks, message => message.Contains("1 unchanged folder skipped", StringComparison.Ordinal));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_DoesNotVerifyDirectoriesControlledByIgnoreFiles()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "known.mp4"));
            await WriteValidVideoAsync(Path.Combine(tempRoot, "later.mp4"));
            var ignorePath = Path.Combine(tempRoot, ".coveignore");
            await File.WriteAllTextAsync(ignorePath, "later.mp4\n", TestContext.Current.CancellationToken);
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-10));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();
            environment.Service.StartScan();

            await using (var ignoredScope = environment.Services.CreateAsyncScope())
            {
                var ignoredDb = ignoredScope.ServiceProvider.GetRequiredService<CoveContext>();
                Assert.Null((await ignoredDb.Folders.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).ScanVerifiedAt);
                Assert.Single(await ignoredDb.VideoFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
            }

            File.Delete(ignorePath);
            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Equal(2, await verificationDb.VideoFiles.CountAsync(cancellationToken: TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_DoesNotVerifySymlinkLibraryRoot()
    {
        if (OperatingSystem.IsWindows())
            return;

        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        var targetDirectory = Path.Combine(tempRoot, "target");
        var linkedDirectory = Path.Combine(tempRoot, "linked");
        Directory.CreateDirectory(targetDirectory);

        try
        {
            await WriteValidVideoAsync(Path.Combine(targetDirectory, "known.mp4"));
            Directory.SetLastWriteTimeUtc(targetDirectory, DateTime.UtcNow.AddMinutes(-10));
            Directory.CreateSymbolicLink(linkedDirectory, targetDirectory);
            await using var environment = await CreateBareEnvironmentAsync(linkedDirectory);
            environment.Service.StartScan();
            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Null((await verificationDb.Folders.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).ScanVerifiedAt);
            Assert.Single(await verificationDb.VideoFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_DoesNotVerifyDirectoryContainingSymlinkedMediaFile()
    {
        if (OperatingSystem.IsWindows())
            return;

        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        var libraryRoot = Path.Combine(tempRoot, "library");
        var sourceRoot = Path.Combine(tempRoot, "source");
        Directory.CreateDirectory(libraryRoot);
        Directory.CreateDirectory(sourceRoot);

        try
        {
            var sourcePath = Path.Combine(sourceRoot, "known.mp4");
            await WriteValidVideoAsync(sourcePath);
            File.CreateSymbolicLink(Path.Combine(libraryRoot, "linked.mp4"), sourcePath);
            Directory.SetLastWriteTimeUtc(libraryRoot, DateTime.UtcNow.AddMinutes(-10));
            await using var environment = await CreateBareEnvironmentAsync(libraryRoot);

            environment.Service.StartScan();
            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Null((await verificationDb.Folders.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).ScanVerifiedAt);
            Assert.Single(await verificationDb.VideoFiles.ToListAsync(cancellationToken: TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_RepairsExistingBrokenVideoAfterCopyCompletes()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "copying.mp4");
            await File.WriteAllBytesAsync(videoPath, [], TestContext.Current.CancellationToken);
            await using var environment = await CreateEnvironmentAsync(tempRoot, videoPath);

            int existingFileId;
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var file = await db.VideoFiles.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
                existingFileId = file.Id;
                file.Width = 0;
                file.Height = 0;
                file.Duration = 0;
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            environment.Service.StartScan();
            await WriteValidVideoAsync(videoPath);
            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            var repaired = await verificationDb.VideoFiles.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(existingFileId, repaired.Id);
            Assert.True(repaired.Width > 0);
            Assert.True(repaired.Height > 0);
            Assert.True(repaired.Duration > 0);
            Assert.Contains("1 updated", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ReportsCoverGenerationThatProducesNoFileAsFailure()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "valid.mp4"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);

            environment.Service.StartScan(new ScanOperationOptions { GenerateCovers = true });

            Assert.Contains("1 asset generation failure", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_DoesNotGenerateRequestedAssetsForUnchangedFiles()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "existing.mp4"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();

            environment.Service.StartScan(new ScanOperationOptions
            {
                GenerateCovers = true,
                GeneratePreviews = true,
                GenerateSprites = true,
            });

            Assert.Equal(0, environment.ThumbnailService.VideoThumbnailCallCount);
            Assert.Equal(0, environment.ThumbnailService.VideoPreviewCallCount);
            Assert.Equal(0, environment.ThumbnailService.VideoSpriteCallCount);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ExplicitlyGeneratesRequestedImageAssetsForUnchangedFiles()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidImageAsync(Path.Combine(tempRoot, "existing.jpg"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();

            environment.Service.StartScan(new ScanOperationOptions
            {
                IncludeUnchangedFilesInAssetGeneration = true,
                GenerateImageThumbnails = true,
            });

            Assert.Equal(1, environment.ThumbnailService.ImageThumbnailCallCount);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ExplicitUnchangedAssetGenerationKeepsCaseDistinctLinuxPaths()
    {
        if (!OperatingSystem.IsLinux())
            return;

        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var lowerCasePath = Path.Combine(tempRoot, "video.mp4");
            var upperCasePath = Path.Combine(tempRoot, "VIDEO.mp4");
            await WriteValidVideoAsync(lowerCasePath);
            await WriteValidVideoAsync(upperCasePath, minimumLength: 5000);
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();

            environment.Service.StartScan(new ScanOperationOptions
            {
                Paths = [lowerCasePath, upperCasePath],
                IncludeUnchangedFilesInAssetGeneration = true,
                GenerateCovers = true,
            });

            Assert.Equal(2, environment.ThumbnailService.VideoThumbnailCallCount);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_MetadataRepairDoesNotGenerateRequestedAssets()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "existing.mp4");
            await WriteValidVideoAsync(videoPath);
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();

            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var file = await db.VideoFiles.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
                file.Width = 0;
                file.Height = 0;
                file.Duration = 0;
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            environment.Service.StartScan(new ScanOperationOptions
            {
                Paths = [videoPath],
                GenerateCovers = true,
            });

            Assert.Equal(0, environment.ThumbnailService.VideoThumbnailCallCount);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_GeneratesRequestedAssetsOnlyForNewFiles()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "existing.mp4"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();

            await WriteValidVideoAsync(Path.Combine(tempRoot, "new.mp4"), minimumLength: 5000);
            environment.Service.StartScan(new ScanOperationOptions
            {
                GenerateCovers = true,
                GeneratePreviews = true,
                GenerateSprites = true,
            });

            Assert.Equal(1, environment.ThumbnailService.VideoThumbnailCallCount);
            Assert.Equal(1, environment.ThumbnailService.VideoPreviewCallCount);
            Assert.Equal(1, environment.ThumbnailService.VideoSpriteCallCount);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_GeneratesRequestedAssetsForContentChangedFiles()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "changed.mp4");
            await WriteValidVideoAsync(videoPath);
            await using var environment = await CreateEnvironmentAsync(
                tempRoot,
                videoPath,
                storedModTime: DateTime.UtcNow.AddDays(-1));

            environment.Service.StartScan(new ScanOperationOptions { GenerateCovers = true });

            Assert.Equal(1, environment.ThumbnailService.VideoThumbnailCallCount);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ReportsCumulativeProgressAcrossPages()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            for (var i = 0; i < 257; i++)
                await WriteValidImageAsync(Path.Combine(root.FullName, $"{i}.jpg"));
            await using var environment = await CreateBareEnvironmentAsync(root.FullName);

            environment.Service.StartScan(new ScanOperationOptions { GenerateImageThumbnails = true });

            var messages = environment.JobService.SubTasks;
            Assert.Equal(Enumerable.Range(1, 257).Select(i => $"Generating image assets ({i}/257 files checked)"),
                messages.Where(message => message.StartsWith("Generating image assets (", StringComparison.Ordinal)));
            Assert.Single(messages, message => message.Contains("changed/new file(s) using", StringComparison.Ordinal));
            var fractions = environment.JobService.Fractions.ToArray();
            Assert.Equal(fractions.Order(), fractions);

            environment.JobService.Fractions.Clear();
            environment.Service.StartScan(new ScanOperationOptions { Paths = Directory.GetFiles(root.FullName).ToList() });
            var unchanged = environment.JobService.Fractions.ToArray();
            Assert.Equal(unchanged.Order(), unchanged);
        }
        finally
        {
            root.Delete(recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ReportsImageThumbnailThatProducesNoOutputAsFailure()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidImageAsync(Path.Combine(tempRoot, "valid.jpg"));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot);

            environment.Service.StartScan(new ScanOperationOptions { GenerateImageThumbnails = true });

            Assert.Equal(1, environment.ThumbnailService.ImageThumbnailCallCount);
            Assert.Contains("1 asset generation failure", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_SkipsCaptionSyncForKnownUnchangedVideosDuringNormalScan()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "known.mp4");
            await File.WriteAllBytesAsync(videoPath, [1, 2, 3, 4], TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "known.en.vtt"), "WEBVTT", TestContext.Current.CancellationToken);

            await using var environment = await CreateEnvironmentAsync(tempRoot, videoPath);

            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var db = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            var video = await db.VideoFiles.Include(item => item.Captions).SingleAsync(cancellationToken: TestContext.Current.CancellationToken);

            Assert.Empty(video.Captions);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_TreatsSubSecondStoredModTimeDifferenceAsUnchanged()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "known.mp4");
            await File.WriteAllBytesAsync(videoPath, [1, 2, 3, 4], TestContext.Current.CancellationToken);
            var wholeSecond = new DateTime(DateTime.UtcNow.Ticks / TimeSpan.TicksPerSecond * TimeSpan.TicksPerSecond, DateTimeKind.Utc);
            File.SetLastWriteTimeUtc(videoPath, wholeSecond.AddMilliseconds(500));
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "known.en.vtt"), "WEBVTT", TestContext.Current.CancellationToken);

            await using var environment = await CreateEnvironmentAsync(tempRoot, videoPath, storedModTime: wholeSecond);

            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var db = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            var video = await db.VideoFiles.Include(item => item.Captions).SingleAsync(cancellationToken: TestContext.Current.CancellationToken);

            Assert.Empty(video.Captions);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_SkipsChangedPathWhenExistingFileKindDiffersFromExtension()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var path = Path.Combine(tempRoot, "known.mp3");
            await File.WriteAllBytesAsync(path, [1, 2, 3, 4], TestContext.Current.CancellationToken);
            var oldStoredModTime = DateTime.UtcNow.AddDays(-1);

            await using var environment = await CreateEnvironmentAsync(tempRoot, path, storedModTime: oldStoredModTime);

            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var db = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();

            Assert.Equal(1, await db.Set<BaseFileEntity>().CountAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(0, await db.AudioFiles.CountAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(1, await db.VideoFiles.CountAsync(cancellationToken: TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_RescanSyncsCaptionsForKnownVideos()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "known.mp4");
            await WriteValidVideoAsync(videoPath);
            await File.WriteAllTextAsync(Path.Combine(tempRoot, "known.en.vtt"), "WEBVTT", TestContext.Current.CancellationToken);

            await using var environment = await CreateEnvironmentAsync(tempRoot, videoPath);

            environment.Service.StartScan(new ScanOperationOptions { Rescan = true });

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var db = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            var video = await db.VideoFiles.Include(item => item.Captions).SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
            var caption = Assert.Single(video.Captions);

            Assert.Equal("known.en.vtt", caption.Filename);
            Assert.Equal("en", caption.LanguageCode);
            Assert.Equal("vtt", caption.CaptionType);
            Assert.Equal(16, video.Width);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ForcedRescanDoesNotGenerateFrameCoverForExplicitBlobCover()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "known.mp4");
            await WriteValidVideoAsync(videoPath);

            await using var environment = await CreateEnvironmentAsync(
                tempRoot,
                videoPath,
                imageBlobId: "imported-cover");

            environment.Service.StartScan(new ScanOperationOptions
            {
                Rescan = true,
                GenerateCovers = true,
            });

            Assert.Equal(0, environment.ThumbnailService.VideoThumbnailCallCount);

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var db = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Equal("imported-cover", (await db.Videos.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).ImageBlobId);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ForcedRescanPreservesExistingGeneratedVideoAssets()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "known.mp4");
            await WriteValidVideoAsync(videoPath);
            var thumbnailService = new NoOpThumbnailService(Path.Combine(tempRoot, "generated"));

            await using var environment = await CreateEnvironmentAsync(
                tempRoot,
                videoPath,
                thumbnailService: thumbnailService);
            var generatedAssets = await WriteGeneratedVideoAssetsAsync(thumbnailService, videoId: 1);

            environment.Service.StartScan(new ScanOperationOptions
            {
                Rescan = true,
                GenerateCovers = true,
                GeneratePreviews = true,
                GenerateSprites = true,
            });

            Assert.Equal(0, thumbnailService.VideoThumbnailCallCount);
            Assert.Equal(0, thumbnailService.VideoPreviewCallCount);
            Assert.Equal(0, thumbnailService.VideoSpriteCallCount);
            Assert.Contains("Generating video assets (1/1 files checked)", environment.JobService.SubTasks);
            await AssertGeneratedAssetsUnchangedAsync(generatedAssets);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ForcedRescanPreservesExistingFingerprints()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "known.mp4");
            await WriteValidVideoAsync(videoPath);
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));

            await using var environment = await CreateEnvironmentAsync(
                tempRoot,
                videoPath,
                mediaProbeService: probe);

            const string originalMd5 = "0123456789abcdef0123456789abcdef";
            const string originalPhash = "0123456789abcdef";
            await using (var seedScope = environment.Services.CreateAsyncScope())
            {
                var db = seedScope.ServiceProvider.GetRequiredService<CoveContext>();
                var file = await db.VideoFiles
                    .Include(item => item.Fingerprints)
                    .SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
                file.Fingerprints.Add(new FileFingerprint { Type = "md5", Value = originalMd5 });
                file.Fingerprints.Add(new FileFingerprint { Type = "phash", Value = originalPhash });
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            environment.Service.StartScan(new ScanOperationOptions { Rescan = true });

            Assert.Equal(1, probe.CallCount);
            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            var rescannedFile = await verificationDb.VideoFiles
                .Include(item => item.Fingerprints)
                .SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(originalMd5, Assert.Single(rescannedFile.Fingerprints, item => item.Type == "md5").Value);
            Assert.Equal(originalPhash, Assert.Single(rescannedFile.Fingerprints, item => item.Type == "phash").Value);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ContentChangeRegeneratesPhashForEveryFileAttachedToVideo()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var firstPath = Path.Combine(tempRoot, "first.mp4");
            var secondPath = Path.Combine(tempRoot, "second.mp4");
            await WriteValidVideoAsync(firstPath);
            await WriteValidVideoAsync(secondPath);
            var fingerprints = new PathFingerprintService();
            var oldModTime = DateTime.UtcNow.AddDays(-1);
            await using var environment = await CreateEnvironmentAsync(
                tempRoot,
                firstPath,
                storedModTime: oldModTime,
                fingerprintService: fingerprints);

            await using (var seedScope = environment.Services.CreateAsyncScope())
            {
                var db = seedScope.ServiceProvider.GetRequiredService<CoveContext>();
                var video = await db.Videos.Include(item => item.Files).ThenInclude(file => file.Fingerprints)
                    .SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
                var firstFile = Assert.Single(video.Files);
                firstFile.Fingerprints.Add(new FileFingerprint { Type = "phash", Value = "stale-first" });
                var secondInfo = new FileInfo(secondPath);
                video.Files.Add(new VideoFile
                {
                    Basename = secondInfo.Name,
                    ParentFolderId = firstFile.ParentFolderId,
                    Size = secondInfo.Length,
                    ModTime = oldModTime,
                    Format = "mp4",
                    Duration = 42,
                    Fingerprints = [new FileFingerprint { Type = "phash", Value = "stale-second" }],
                });
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            environment.Service.StartScan(new ScanOperationOptions { GeneratePhashes = true });

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            var files = await verificationDb.VideoFiles.Include(file => file.Fingerprints)
                .OrderBy(file => file.Basename)
                .ToListAsync(TestContext.Current.CancellationToken);
            Assert.Equal(2, files.Count);
            Assert.All(files, file => Assert.Equal($"phash-{file.Basename}", FingerprintValue(file, "phash")));
            Assert.Equal(2, fingerprints.VideoPhashCallCount);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ContentChangePreservesExistingAssetsWhenReplacementGenerationFails()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "known.mp4");
            await WriteValidVideoAsync(videoPath);
            var thumbnailService = new NoOpThumbnailService(Path.Combine(tempRoot, "generated"));

            await using var environment = await CreateEnvironmentAsync(
                tempRoot,
                videoPath,
                storedModTime: DateTime.UtcNow.AddDays(-1),
                thumbnailService: thumbnailService);
            var generatedAssets = await WriteGeneratedVideoAssetsAsync(thumbnailService, videoId: 1);

            environment.Service.StartScan(new ScanOperationOptions
            {
                GenerateCovers = true,
                GeneratePreviews = true,
                GenerateSprites = true,
            });

            Assert.Equal(1, thumbnailService.VideoThumbnailCallCount);
            Assert.Equal(1, thumbnailService.VideoPreviewCallCount);
            Assert.Equal(1, thumbnailService.VideoSpriteCallCount);
            Assert.Contains("1 asset generation failure", environment.JobService.LatestSubTask);
            await AssertGeneratedAssetsUnchangedAsync(generatedAssets);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ApplyFfprobeMetadata_OverwritesStaleCodecAndResolutionOnReEncode()
    {
        // Simulates the reported HEVC -> AV1 in-place re-encode: an already-populated file being re-probed
        // must have its codec/resolution/duration replaced, not silently kept.
        var videoFile = new VideoFile
        {
            Width = 1920,
            Height = 1080,
            Duration = 100,
            BitRate = 5_000_000,
            VideoCodec = "hevc",
            AudioCodec = "aac",
            FrameRate = 25,
        };

        const string json = """
        {
          "format": { "duration": "42.5", "bit_rate": "1000000" },
          "streams": [
            { "codec_type": "video", "codec_name": "av1", "width": 1280, "height": 720, "r_frame_rate": "30/1" },
            { "codec_type": "audio", "codec_name": "opus" }
          ]
        }
        """;

        ScanService.ApplyFfprobeMetadata(videoFile, json);

        Assert.Equal("av1", videoFile.VideoCodec);
        Assert.Equal(1280, videoFile.Width);
        Assert.Equal(720, videoFile.Height);
        Assert.Equal("opus", videoFile.AudioCodec);
        Assert.Equal(42.5, videoFile.Duration);
        Assert.Equal(1_000_000, videoFile.BitRate);
        Assert.Equal(30, videoFile.FrameRate);
        Assert.Equal(ScanVideoProcessor.CurrentProbeVersion, videoFile.ProbeMetadata.ProbeVersion);
    }

    [Theory]
    [InlineData("comment", true, false, false, false, false)]
    [InlineData("dub", false, true, false, false, false)]
    [InlineData("original", false, false, true, false, false)]
    [InlineData("hearing_impaired", false, false, false, true, false)]
    [InlineData("visual_impaired", false, false, false, false, true)]
    public void ApplyFfprobeMetadata_ReadsWhatATrackIsMarkedAs(
        string disposition, bool commentary, bool dub, bool original, bool hearingImpaired, bool visualImpaired)
    {
        var videoFile = new VideoFile();
        var json = $$"""
        {
          "format": { "duration": "60" },
          "streams": [
            { "codec_type": "audio", "codec_name": "aac", "disposition": { "default": 0, "{{disposition}}": 1 } },
            { "codec_type": "subtitle", "codec_name": "subrip", "disposition": { "default": 0, "{{disposition}}": 1 } }
          ]
        }
        """;

        ScanService.ApplyFfprobeMetadata(videoFile, json);

        var expected = (commentary, dub, original, hearingImpaired, visualImpaired);
        var audio = Assert.Single(videoFile.ProbeMetadata.AudioTracks!);
        var subtitle = Assert.Single(videoFile.ProbeMetadata.SubtitleTracks!);
        Assert.Equal(expected, (audio.IsCommentary, audio.IsDub, audio.IsOriginal, audio.IsHearingImpaired, audio.IsVisualImpaired));
        Assert.Equal(expected, (subtitle.IsCommentary, subtitle.IsDub, subtitle.IsOriginal, subtitle.IsHearingImpaired, subtitle.IsVisualImpaired));
        Assert.False(audio.IsDefault || subtitle.IsDefault || subtitle.IsForced);
    }

    // Nominal and average rates as ffprobe reported them for files in a real library.
    [Theory]
    [InlineData("24000/1001", "414036000/17252159", 24000.0 / 1001)] // constant rate keeps its exact nominal value
    [InlineData("30/1", null, 30.0)]                                  // no average reported
    [InlineData("16000/1", "1606285717/55926516", 1606285717.0 / 55926516)] // nominal rate is the MP4 timebase
    [InlineData("12800/1", "115620/4607", 115620.0 / 4607)]           // nominal rate is the MP4 timebase
    [InlineData("60000/1001", "30000/1001", 30000.0 / 1001)]          // MPEG-1 reports its field rate
    [InlineData("25/1", "1158575/53952", 1158575.0 / 53952)]          // variable rate below its nominal ceiling
    [InlineData("90000/1", "0/0", 0.0)]                               // MJPEG timebase and no average: unknown
    [InlineData("1000/1", "0/0", 0.0)]                                // Matroska millisecond timebase: unknown
    [InlineData("30/0", "25/1", 25.0)]                                // unusable nominal rate
    [InlineData("-30/1", null, 0.0)]
    [InlineData("nan/1", null, 0.0)]
    public void ApplyFfprobeMetadata_ChoosesAPlausibleFrameRate(string nominal, string? average, double expected)
    {
        var videoFile = new VideoFile { FrameRate = 16000 };
        var averageProperty = average == null ? "" : $", \"avg_frame_rate\": \"{average}\"";
        var json = $$"""
        {
          "format": { "duration": "10", "bit_rate": "1000000" },
          "streams": [
            { "codec_type": "video", "codec_name": "h264", "width": 1280, "height": 720, "r_frame_rate": "{{nominal}}"{{averageProperty}} }
          ]
        }
        """;

        ScanService.ApplyFfprobeMetadata(videoFile, json);

        Assert.Equal(expected, videoFile.FrameRate, precision: 9);
    }

    [Fact]
    public void ComputeDirectoryScanSignature_ChangesWithTheVideoProbeVersion()
    {
        // A verified folder is skipped while its signature matches, so raising the probe version must change
        // the signature or files in untouched folders would never be re-probed.
        var config = new CoveConfiguration { CovePaths = [new CovePath { Path = "/library" }] };
        ScanTarget[] targets = [new("/library", false, false, false, false, false, "/library")];

        Assert.NotEqual(
            ScanDiscoveryService.ComputeDirectoryScanSignature(config, targets, ScanVideoProcessor.CurrentProbeVersion),
            ScanDiscoveryService.ComputeDirectoryScanSignature(config, targets, ScanVideoProcessor.CurrentProbeVersion + 1));
    }

    [Fact]
    public async Task StartScan_LeavesOutdatedVideoDetailsAloneWhileUpdatesAreOff_AndCatchesUpOnceTheyAreOn()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "known.mp4"));
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-10));
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded("""
            {
              "format": { "format_name": "mov,mp4,m4a,3gp,3g2,mj2", "duration": "0.2", "bit_rate": "100000" },
              "streams": [{ "codec_type": "video", "codec_name": "h264", "width": 16, "height": 16, "r_frame_rate": "25/1" }]
            }
            """));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);
            environment.Service.StartScan();
            Assert.Equal(1, probe.CallCount);
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                await db.Database.ExecuteSqlRawAsync(
                    "UPDATE files SET \"ProbeMetadata\" = '{{\"ProbeVersion\": 1}}'", TestContext.Current.CancellationToken);
            }

            environment.Config.UpdateVideoDetailsAfterUpgrade = false;
            environment.Service.StartScan();
            environment.Service.StartScan();

            Assert.Equal(1, probe.CallCount);
            Assert.Equal(1, await StoredProbeVersionAsync());

            // The folder has not changed since the last scan, and is opened again all the same.
            environment.Config.UpdateVideoDetailsAfterUpgrade = true;
            environment.Service.StartScan();

            Assert.Equal(2, probe.CallCount);
            Assert.Equal(ScanVideoProcessor.CurrentProbeVersion, await StoredProbeVersionAsync());

            async Task<int> StoredProbeVersionAsync()
            {
                await using var scope = environment.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                return (await db.VideoFiles.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken)).ProbeMetadata.ProbeVersion;
            }
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public async Task StartScan_StillProbesNewRescannedAndIncompleteVideosWhileUpdatesAreOff()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);
        try
        {
            var known = Path.Combine(tempRoot, "known.mp4");
            await WriteValidVideoAsync(known);
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded("""
            {
              "format": { "format_name": "mov,mp4,m4a,3gp,3g2,mj2", "duration": "0.2", "bit_rate": "100000" },
              "streams": [{ "codec_type": "video", "codec_name": "h264", "width": 16, "height": 16, "r_frame_rate": "25/1" }]
            }
            """));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);
            environment.Config.UpdateVideoDetailsAfterUpgrade = false;
            environment.Service.StartScan();
            Assert.Equal(1, probe.CallCount);

            await OutdateAsync("");
            environment.Service.StartScan(new ScanOperationOptions { Rescan = true });
            Assert.Equal(2, probe.CallCount);

            // A video without its size and length is not merely outdated.
            await OutdateAsync(", \"VideoFile_Width\" = 0");
            environment.Service.StartScan();
            Assert.Equal(3, probe.CallCount);

            async Task OutdateAsync(string more)
            {
                await using var scope = environment.Services.CreateAsyncScope();
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                await db.Database.ExecuteSqlRawAsync(
                    "UPDATE files SET \"ProbeMetadata\" = '{{\"ProbeVersion\": 1}}'" + more, TestContext.Current.CancellationToken);
                await db.Database.ExecuteSqlRawAsync("UPDATE folders SET \"ScanSignature\" = 'changed'", TestContext.Current.CancellationToken);
            }
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    public void ApplyFfprobeMetadata_DoesNotTakeAChapterListForASubtitleTrack()
    {
        var videoFile = new VideoFile();
        const string json = """
        {
          "streams": [
            { "codec_type": "subtitle", "codec_name": "mov_text", "codec_tag_string": "text", "tags": { "language": "eng" } },
            { "codec_type": "subtitle", "codec_name": "mov_text", "codec_tag_string": "tx3g", "tags": { "language": "fin" } },
            { "codec_type": "subtitle", "codec_name": "subrip", "codec_tag_string": "[0][0][0][0]", "tags": { "language": "swe" } }
          ]
        }
        """;

        ScanService.ApplyFfprobeMetadata(videoFile, json);

        Assert.Equal(["fin", "swe"], videoFile.ProbeMetadata.SubtitleTracks!.Select(track => track.Language));
    }

    [Theory]
    [InlineData(0, null, true)]
    [InlineData(1, null, true)]
    [InlineData(2, null, false)]
    [InlineData(2, "subrip", false)]
    [InlineData(2, "mov_text", true)]
    [InlineData(3, "mov_text", false)]
    public void NeedsVideoMetadataProbe_ProbesAgainOnlyWhereTheResultCanDiffer(int probeVersion, string? subtitleCodec, bool expected)
    {
        var videoFile = new VideoFile
        {
            Width = 1920,
            Height = 1080,
            Duration = 60,
            ProbeMetadata = new VideoFileProbeMetadata
            {
                ProbeVersion = probeVersion,
                SubtitleTracks = subtitleCodec == null ? [] : [new VideoFileSubtitleTrack { Codec = "subrip" }, new VideoFileSubtitleTrack { Codec = subtitleCodec }],
            },
        };

        Assert.Equal(expected, ScanService.NeedsVideoMetadataProbe(videoFile));
    }

    [Fact]
    public void EffectiveProbeVersion_CountsVersion2DetailsAsVersion3AndNoMore()
    {
        // A later version must reach these files again, so they never count as more than version 3.
        Assert.Equal(3, ScanVideoProcessor.EffectiveProbeVersion(2, []));
        Assert.Equal(2, ScanVideoProcessor.EffectiveProbeVersion(2, [new VideoFileSubtitleTrack { Codec = "mov_text" }]));
        Assert.Equal(1, ScanVideoProcessor.EffectiveProbeVersion(1, null));
        Assert.Equal(4, ScanVideoProcessor.EffectiveProbeVersion(4, []));
    }

    [Fact]
    public void ApplyFfprobeMetadata_ReadsStreamDetails()
    {
        var videoFile = new VideoFile();
        const string json = """
        {
          "format": { "duration": "60", "bit_rate": "12500000" },
          "streams": [
            { "codec_type": "video", "codec_name": "hevc", "codec_tag_string": "hev1", "profile": "Main 10", "level": 153,
              "pix_fmt": "yuv420p10le", "color_transfer": "smpte2084", "color_primaries": "bt2020", "bit_rate": "12000000",
              "field_order": "progressive", "width": 3840, "height": 2160, "r_frame_rate": "60/1", "avg_frame_rate": "60/1" },
            { "codec_type": "audio", "codec_name": "aac", "profile": "LC", "channels": 2, "channel_layout": "stereo",
              "sample_rate": "48000", "bit_rate": "256000", "disposition": { "default": 1 }, "tags": { "language": "eng" } },
            { "codec_type": "audio", "codec_name": "ac3", "channels": 6, "channel_layout": "5.1(side)", "sample_rate": "48000",
              "disposition": { "default": 0 }, "tags": { "LANGUAGE": "und", "title": "Commentary" } },
            { "codec_type": "subtitle", "codec_name": "mov_text", "disposition": { "default": 0, "forced": 1 }, "tags": { "language": "fin" } }
          ]
        }
        """;

        ScanService.ApplyFfprobeMetadata(videoFile, json);

        var metadata = videoFile.ProbeMetadata;
        Assert.Equal("hev1", metadata.VideoCodecTag);
        Assert.Equal("Main 10", metadata.VideoProfile);
        Assert.Equal(153, metadata.VideoLevel);
        Assert.Equal("yuv420p10le", metadata.PixelFormat);
        Assert.Equal(10, metadata.BitDepth);
        Assert.Equal("smpte2084", metadata.ColorTransfer);
        Assert.Equal("bt2020", metadata.ColorPrimaries);
        Assert.Equal(12_000_000, metadata.VideoBitRate);
        Assert.Equal("progressive", metadata.FieldOrder);
        Assert.Collection(metadata.AudioTracks!,
            track =>
            {
                Assert.Equal(("aac", "LC", 2, "stereo", 48000), (track.Codec, track.Profile, track.Channels, track.ChannelLayout, track.SampleRate));
                Assert.Equal((256_000L, "eng", null, true), (track.BitRate, track.Language, track.Title, track.IsDefault));
            },
            track =>
            {
                Assert.Equal(("ac3", 6, "5.1(side)"), (track.Codec, track.Channels, track.ChannelLayout));
                Assert.Equal(((long?)null, (string?)null, "Commentary", false), (track.BitRate, track.Language, track.Title, track.IsDefault));
            });
        var subtitle = Assert.Single(metadata.SubtitleTracks!);
        Assert.Equal(("mov_text", "fin", false, true), (subtitle.Codec, subtitle.Language, subtitle.IsDefault, subtitle.IsForced));
        // The scanner reads the index position from the file itself, not from ffprobe's output.
        Assert.Null(metadata.IndexAtStart);
    }

    [Fact]
    public void ApplyFfprobeMetadata_LeavesUnreportedStreamDetailsUnknown()
    {
        var videoFile = new VideoFile();
        const string json = """
        {
          "format": { "duration": "60" },
          "streams": [
            { "codec_type": "video", "codec_name": "h264", "codec_tag_string": "[0][0][0][0]", "profile": "unknown", "level": -99,
              "pix_fmt": "yuvj420p", "bits_per_raw_sample": "8", "color_transfer": "", "width": 640, "height": 480 }
          ]
        }
        """;

        ScanService.ApplyFfprobeMetadata(videoFile, json);

        var metadata = videoFile.ProbeMetadata;
        Assert.Null(metadata.VideoCodecTag);
        Assert.Null(metadata.VideoProfile);
        Assert.Null(metadata.VideoLevel);
        Assert.Equal(8, metadata.BitDepth);
        Assert.Null(metadata.ColorTransfer);
        Assert.Null(metadata.ColorPrimaries);
        Assert.Null(metadata.VideoBitRate);
        Assert.Null(metadata.FieldOrder);
        Assert.Empty(metadata.AudioTracks!);
        Assert.Empty(metadata.SubtitleTracks!);
    }

    [Theory]
    [InlineData("hevc", "hvc1", 183, "hvc1", 183)]
    [InlineData("hevc", "hev1", 0, "hev1", null)]   // 0 is no HEVC level
    [InlineData("av1", "av01", 0, "av01", 0)]       // AV1 level 2.0
    [InlineData("h264", "avc1", -99, "avc1", null)] // ffprobe's unknown level
    [InlineData("rawvideo", "raw ", 0, "raw ", null)] // QuickTime tags can end in a space
    [InlineData("h264", "[27][0][0][0]", 40, null, 40)] // MPEG-TS stream type, not a tag
    [InlineData("h264", "    ", 40, null, 40)]
    public void ApplyFfprobeMetadata_ReadsTheCodecTagAndLevel(string codec, string tag, int level, string? expectedTag, int? expectedLevel)
    {
        var videoFile = new VideoFile();
        var json = $$"""
        {
          "format": { "duration": "10" },
          "streams": [
            { "codec_type": "video", "codec_name": "{{codec}}", "codec_tag_string": "{{tag}}", "level": {{level}}, "width": 640, "height": 480 }
          ]
        }
        """;

        ScanService.ApplyFfprobeMetadata(videoFile, json);

        Assert.Equal(expectedTag, videoFile.ProbeMetadata.VideoCodecTag);
        Assert.Equal(expectedLevel, videoFile.ProbeMetadata.VideoLevel);
    }

    [Theory]
    [InlineData("yuv420p", 8)]
    [InlineData("yuvj420p", 8)]
    [InlineData("nv12", 8)]
    [InlineData("yuv420p10le", 10)]
    [InlineData("yuv422p10be", 10)]
    [InlineData("yuva444p12le", 12)]
    [InlineData("p010le", 10)]
    [InlineData("gbrp10le", 10)]
    [InlineData("gray16le", 16)]
    [InlineData("gray", 8)]
    [InlineData("yuv411p", 8)]
    [InlineData("p210le", 10)]
    [InlineData("rgb24", null)]
    [InlineData("pal8", null)]
    [InlineData("", null)]
    public void BitDepthFromPixelFormat_ReadsTheDepthFromTheFormatName(string pixelFormat, int? expected)
        => Assert.Equal(expected, ScanVideoProcessor.BitDepthFromPixelFormat(pixelFormat));

    public static TheoryData<string, byte[], bool?> Mp4IndexLayouts => new()
    {
        { "index before media", Concat(Box("ftyp", 16), Box("moov", 40), Box("mdat", 100)), true },
        { "index after media", Concat(Box("ftyp", 16), Box("free", 8), Box("mdat", 100), Box("moov", 40)), false },
        { "64-bit media box first", Concat(Box("ftyp", 16), LargeBox("mdat", 100), Box("moov", 40)), false },
        { "64-bit box skipped before the index", Concat(Box("ftyp", 16), LargeBox("free", 24), Box("moov", 40)), true },
        { "64-bit size cut off by the end of the file", Concat(Box("ftyp", 16), Box("free", 1, 12)), null },
        { "QuickTime preview box first", Concat(Box("pnot", 20), Box("moov", 40), Box("mdat", 100)), true },
        // An incomplete download still declares the full size of its media box.
        { "media box longer than the file", Concat(Box("ftyp", 16), Box("mdat", 1_000_000)), false },
        { "box running to the end of the file", Concat(Box("ftyp", 16), Box("free", 0, 24)), null },
        { "box overrunning the file", Concat(Box("ftyp", 16), Box("free", 1_000_000)), null },
        { "box smaller than its header", Concat(Box("ftyp", 16), Box("free", 4, 8)), null },
        { "not an ISO media file", [0x1A, 0x45, 0xDF, 0xA3, 0, 0, 0, 0, 0, 0, 0, 0], null },
        { "empty file", [], null },
    };

    [Theory]
    [MemberData(nameof(Mp4IndexLayouts))]
    public async Task Mp4IndexLocator_FindsWhetherTheIndexPrecedesTheMedia(string layout, byte[] bytes, bool? expected)
    {
        using var stream = new MemoryStream(bytes);
        Assert.True(expected == await Mp4IndexLocator.IsIndexAtStartAsync(stream, TestContext.Current.CancellationToken), layout);
    }

    private static byte[] Box(string type, uint declaredSize, int? actualLength = null)
    {
        var bytes = new byte[actualLength ?? (int)declaredSize];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes, declaredSize);
        System.Text.Encoding.ASCII.GetBytes(type, 0, 4, bytes, 4);
        return bytes;
    }

    private static byte[] LargeBox(string type, int size)
    {
        var bytes = new byte[size];
        System.Buffers.Binary.BinaryPrimitives.WriteUInt32BigEndian(bytes, 1);
        System.Text.Encoding.ASCII.GetBytes(type, 0, 4, bytes, 4);
        System.Buffers.Binary.BinaryPrimitives.WriteUInt64BigEndian(bytes.AsSpan(8), (ulong)size);
        return bytes;
    }

    private static byte[] Concat(params byte[][] boxes) => boxes.SelectMany(box => box).ToArray();

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ReplacesStoredStreamDetailsWhenReprobing()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "known.mp4"));
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-10));
            const string twoAudioTracks = """
            {
              "format": { "format_name": "mov,mp4,m4a,3gp,3g2,mj2", "duration": "0.2", "bit_rate": "100000" },
              "streams": [
                { "codec_type": "video", "codec_name": "h264", "codec_tag_string": "avc1", "width": 16, "height": 16, "r_frame_rate": "25/1" },
                { "codec_type": "audio", "codec_name": "aac", "channels": 2 },
                { "codec_type": "audio", "codec_name": "ac3", "channels": 6 }
              ]
            }
            """;
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(twoAudioTracks));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);
            environment.Service.StartScan();

            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var file = await db.VideoFiles.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
                Assert.Equal("avc1", file.ProbeMetadata.VideoCodecTag);
                Assert.Equal(["aac", "ac3"], file.ProbeMetadata.AudioTracks!.Select(track => track.Codec));
                Assert.True(file.ProbeMetadata.IndexAtStart);
            }

            // Re-probing a file whose stored document already holds tracks replaces them rather than adding to them.
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                await db.Database.ExecuteSqlRawAsync(
                    "UPDATE files SET \"ProbeMetadata\" = jsonb_set(\"ProbeMetadata\", '{{ProbeVersion}}', '1')", TestContext.Current.CancellationToken);
                await db.Database.ExecuteSqlRawAsync("UPDATE folders SET \"ScanSignature\" = 'previous-release'", TestContext.Current.CancellationToken);
            }
            probe.Result = MediaProbeResult.Succeeded("""
            {
              "format": { "format_name": "mov,mp4,m4a,3gp,3g2,mj2", "duration": "0.2", "bit_rate": "100000" },
              "streams": [
                { "codec_type": "video", "codec_name": "h264", "codec_tag_string": "avc1", "width": 16, "height": 16, "r_frame_rate": "25/1" },
                { "codec_type": "audio", "codec_name": "opus", "channels": 2 },
                { "codec_type": "subtitle", "codec_name": "mov_text" }
              ]
            }
            """);
            environment.Service.StartScan();

            Assert.Equal(2, probe.CallCount);
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var file = await db.VideoFiles.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
                Assert.Equal(ScanVideoProcessor.CurrentProbeVersion, file.ProbeMetadata.ProbeVersion);
                Assert.Equal("opus", Assert.Single(file.ProbeMetadata.AudioTracks!).Codec);
                Assert.Equal("mov_text", Assert.Single(file.ProbeMetadata.SubtitleTracks!).Codec);
            }

            // A document written by version 1 holds only the version: its track lists load as not read, and the file is re-read.
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                await db.Database.ExecuteSqlRawAsync(
                    "UPDATE files SET \"ProbeMetadata\" = '{{\"ProbeVersion\": 1}}'", TestContext.Current.CancellationToken);
                await db.Database.ExecuteSqlRawAsync("UPDATE folders SET \"ScanSignature\" = 'previous-release'", TestContext.Current.CancellationToken);
                var file = await db.VideoFiles.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
                Assert.Null(file.ProbeMetadata.VideoCodecTag);
                Assert.Null(file.ProbeMetadata.AudioTracks);
            }
            environment.Service.StartScan();

            Assert.Equal(3, probe.CallCount);
            // Reading the new values changes only the probe document, which is not an update of the video.
            Assert.Contains("0 updated", environment.JobService.LatestSubTask);
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var file = await db.VideoFiles.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
                Assert.Equal("avc1", file.ProbeMetadata.VideoCodecTag);
                Assert.Equal("opus", Assert.Single(file.ProbeMetadata.AudioTracks!).Codec);
            }
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ReprobesUnchangedVideoProbedByAnOlderScanner()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "known.mp4"));
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-10));
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);
            environment.Service.StartScan();
            environment.Service.StartScan();
            Assert.Equal(1, probe.CallCount);

            // The state an upgrade finds: a file probed before probe versions existed, with a frame rate read
            // from the timebase, in a folder verified under the previous release's scan signature.
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var file = await db.VideoFiles.SingleAsync(TestContext.Current.CancellationToken);
                file.ProbeMetadata = new VideoFileProbeMetadata();
                file.FrameRate = 16000;
                foreach (var folder in await db.Folders.ToListAsync(TestContext.Current.CancellationToken))
                    folder.ScanSignature = "previous-release";
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            environment.Service.StartScan();

            Assert.Equal(2, probe.CallCount);
            Assert.Contains("1 updated", environment.JobService.LatestSubTask);
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var file = await db.VideoFiles.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
                Assert.Equal(25, file.FrameRate);
                // ffprobe did not name an MP4 container, so the file's bytes are not walked for the index position.
                Assert.Null(file.ProbeMetadata.IndexAtStart);
                Assert.Equal(ScanVideoProcessor.CurrentProbeVersion, file.ProbeMetadata.ProbeVersion);
            }

            environment.Service.StartScan();

            Assert.Equal(2, probe.CallCount);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_KeepsStoredMetadataWhenAnOutdatedVideoIsAnIncompleteDownload()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var videoPath = Path.Combine(tempRoot, "known.mp4");
            await WriteValidVideoAsync(videoPath);
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-10));
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);
            environment.Service.StartScan();

            // A truncated download that an older release imported before it checked declared container lengths.
            var bytes = await File.ReadAllBytesAsync(videoPath, TestContext.Current.CancellationToken);
            await File.WriteAllBytesAsync(videoPath, bytes[..^10], TestContext.Current.CancellationToken);
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-10));
            var truncated = new FileInfo(videoPath);
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var file = await db.VideoFiles.SingleAsync(TestContext.Current.CancellationToken);
                file.Size = truncated.Length;
                file.ModTime = truncated.LastWriteTimeUtc;
                file.FrameRate = 23.5;
                file.ProbeMetadata = new VideoFileProbeMetadata
                {
                    ProbeVersion = 1,
                    VideoCodecTag = "avc1",
                    AudioTracks = [new VideoFileAudioTrack { Codec = "aac", Channels = 2 }],
                };
                foreach (var folder in await db.Folders.ToListAsync(TestContext.Current.CancellationToken))
                    folder.ScanSignature = "previous-release";
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            // Refused once, which File Health reports; from then on the file counts as unchanged.
            environment.Service.StartScan();
            Assert.Contains("1 invalid media file skipped", environment.JobService.LatestSubTask);
            environment.Service.StartScan();

            Assert.Equal(1, probe.CallCount);
            Assert.Contains("0 invalid media files skipped", environment.JobService.LatestSubTask);
            Assert.DoesNotContain("previously rejected", environment.JobService.LatestSubTask);
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var file = await db.VideoFiles.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
                Assert.Equal(16, file.Width);
                Assert.Equal(23.5, file.FrameRate);
                Assert.Equal(1, file.ProbeMetadata.ProbeVersion);
                Assert.Equal("avc1", file.ProbeMetadata.VideoCodecTag);
                Assert.Equal("aac", Assert.Single(file.ProbeMetadata.AudioTracks!).Codec);
                Assert.Equal(Cove.Api.Services.Health.HealthCheckIds.UnreadableMedia, Assert.Single(await db.FileHealthIssues.ToListAsync(TestContext.Current.CancellationToken)).CheckId);
            }

            // The download finishes: the file validates, so it gets the metadata it was still due.
            await File.WriteAllBytesAsync(videoPath, bytes, TestContext.Current.CancellationToken);
            File.SetLastWriteTimeUtc(videoPath, DateTime.UtcNow.AddMinutes(-5));
            environment.Service.StartScan();

            Assert.Equal(2, probe.CallCount);
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var file = await db.VideoFiles.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
                Assert.Equal(25, file.FrameRate);
                Assert.Equal(ScanVideoProcessor.CurrentProbeVersion, file.ProbeMetadata.ProbeVersion);
            }
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_RetriesAnOutdatedVideoWhenFfprobeRejectsIt()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "known.mp4"));
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-10));
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);
            environment.Service.StartScan();
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var file = await db.VideoFiles.SingleAsync(TestContext.Current.CancellationToken);
                file.ProbeMetadata = new VideoFileProbeMetadata();
                foreach (var folder in await db.Folders.ToListAsync(TestContext.Current.CancellationToken))
                    folder.ScanSignature = "previous-release";
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            // A rejection can be ffprobe failing rather than the file, so the file must not be stamped as probed.
            probe.Result = MediaProbeResult.Rejected("ffprobe exited with code 137");
            environment.Service.StartScan();
            probe.Result = MediaProbeResult.Succeeded(ValidVideoProbeJson);
            environment.Service.StartScan();

            Assert.Equal(3, probe.CallCount);
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var file = await db.VideoFiles.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
                Assert.Equal(ScanVideoProcessor.CurrentProbeVersion, file.ProbeMetadata.ProbeVersion);
            }
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_DoesNotRetryAnOutdatedVideoThatFfprobeReadsWithErrors()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "known.mp4"));
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);
            environment.Service.StartScan();
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                (await db.VideoFiles.SingleAsync(ct)).ProbeMetadata = new VideoFileProbeMetadata();
                await db.SaveChangesAsync(ct);
            }

            probe.Result = MediaProbeResult.Rejected("non-existing PPS 0 referenced") with { CompletedWithErrors = true };
            environment.Service.StartScan();
            environment.Service.StartScan();

            Assert.Equal(2, probe.CallCount);
            Assert.Contains("0 invalid media files skipped", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ReportsAnUpdateWhenAVersionOnlyReprobeFindsNewCaptions()
    {
        var ct = TestContext.Current.CancellationToken;
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "known.mp4"));
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);
            environment.Service.StartScan();
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                (await db.VideoFiles.SingleAsync(ct)).ProbeMetadata = new VideoFileProbeMetadata();
                await db.SaveChangesAsync(ct);
            }

            await File.WriteAllTextAsync(Path.Combine(tempRoot, "known.en.srt"), "1", ct);
            environment.Service.StartScan();

            Assert.Contains("1 updated", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task ProbeMetadataMigration_ClearsTimebasesStoredAsFrameRates()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        await using var db = database.CreateContext();
        var migrator = db.GetService<Microsoft.EntityFrameworkCore.Migrations.IMigrator>();
        var folder = new Folder { Path = "/library" };
        Video AddVideo(string name, params double[] rates)
        {
            var video = new Video { Title = name };
            foreach (var (rate, index) in rates.Select((rate, index) => (rate, index)))
                video.Files.Add(new VideoFile { Basename = $"{name}-{index}.mp4", ParentFolder = folder, FrameRate = rate });
            db.Videos.Add(video);
            return video;
        }
        var timebase = AddVideo("timebase", 16000);
        var mixed = AddVideo("mixed", 90000, 25);
        var normal = AddVideo("normal", 59.94);
        await db.SaveChangesAsync(ct);
        // A clip has no files; creating one copies the rate of its parent.
        var clip = new Video { Title = "clip", ParentVideoId = mixed.Id, MaxFrameRate = 90000 };
        db.Videos.Add(clip);
        await db.SaveChangesAsync(ct);

        await migrator.MigrateAsync("20261225043304_AddCustomFieldDatePrecision", ct);
        await migrator.MigrateAsync("20261225090200_AddVideoFileProbeMetadata", ct);

        db.ChangeTracker.Clear();
        var rates = await db.Videos.ToDictionaryAsync(video => video.Id, video => video.MaxFrameRate, ct);
        Assert.Equal((0d, 25d, 25d, 59.94), (rates[timebase.Id], rates[mixed.Id], rates[clip.Id], rates[normal.Id]));
        Assert.Equal([0, 0, 25, 59.94], (await db.VideoFiles.Select(file => file.FrameRate).ToListAsync(ct)).Order());
        Assert.All(await db.VideoFiles.AsNoTracking().ToListAsync(ct), file => Assert.Equal(0, file.ProbeMetadata.ProbeVersion));
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_ReprobesVideoWrittenWithoutAProbeDocument()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            await WriteValidVideoAsync(Path.Combine(tempRoot, "known.mp4"));
            Directory.SetLastWriteTimeUtc(tempRoot, DateTime.UtcNow.AddMinutes(-10));
            var probe = new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));
            await using var environment = await CreateBareEnvironmentAsync(tempRoot, probe);
            environment.Service.StartScan();

            // A row inserted by a release that predates the column, after this release's migration had run.
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                await db.Database.ExecuteSqlRawAsync("UPDATE files SET \"ProbeMetadata\" = NULL", TestContext.Current.CancellationToken);
                await db.Database.ExecuteSqlRawAsync("UPDATE folders SET \"ScanSignature\" = 'previous-release'", TestContext.Current.CancellationToken);
            }

            environment.Service.StartScan();

            Assert.Equal(2, probe.CallCount);
            // Only the probe version changed, which is not an update of the video.
            Assert.Contains("0 updated", environment.JobService.LatestSubTask);
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var file = await db.VideoFiles.AsNoTracking().SingleAsync(TestContext.Current.CancellationToken);
                Assert.Equal(ScanVideoProcessor.CurrentProbeVersion, file.ProbeMetadata.ProbeVersion);
            }
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_RelinksMovedVideoInsteadOfCreatingDuplicate()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var originalPath = Path.Combine(tempRoot, "original.mp4");
            await WriteValidVideoAsync(originalPath, minimumLength: 70_000);

            await using var environment = await CreateBareEnvironmentAsync(tempRoot);

            // First scan: creates the Video + VideoFile and its oshash identity fingerprint.
            environment.Service.StartScan();

            int videoFileId;
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var seededFile = await db.VideoFiles.Include(f => f.Fingerprints).SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
                videoFileId = seededFile.Id;
                Assert.Contains(seededFile.Fingerprints, fp => fp.Type == "oshash" && !string.IsNullOrEmpty(fp.Value));

                // Stamp the entity so we can prove the move preserves it rather than recreating it.
                var seededVideo = await db.Videos.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
                seededVideo.Title = "Preserve me";
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
            }

            // Move the file to a subfolder (identical bytes -> identical oshash) and remove the original.
            var subDir = Path.Combine(tempRoot, "sub");
            Directory.CreateDirectory(subDir);
            var movedPath = Path.Combine(subDir, "renamed.mp4");
            File.Move(originalPath, movedPath);

            // Second scan: should re-point the existing record, not create a duplicate.
            environment.Service.StartScan();

            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                Assert.Equal(1, await db.Videos.CountAsync(cancellationToken: TestContext.Current.CancellationToken));
                var movedFile = await db.VideoFiles.SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
                Assert.Equal(videoFileId, movedFile.Id);
                Assert.Equal("renamed.mp4", movedFile.Basename);
                Assert.EndsWith("sub/renamed.mp4", movedFile.Path);
                Assert.Equal("Preserve me", (await db.Videos.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).Title);
            }
            Assert.Contains("0 imported, 1 updated", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_AttachesDuplicateFileToExistingEntityInsteadOfCreatingSecondVideo()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var originalPath = Path.Combine(tempRoot, "original.mp4");
            await WriteValidVideoAsync(originalPath, minimumLength: 70_000);

            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();

            // A COPY of the same bytes appears while the original remains on disk: identical content should
            // join the existing video as a second file, not spawn a separate duplicate entity.
            var copyPath = Path.Combine(tempRoot, "copy.mp4");
            File.Copy(originalPath, copyPath);

            environment.Service.StartScan();

            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Equal(1, await db.Videos.CountAsync(cancellationToken: TestContext.Current.CancellationToken));
            Assert.Equal(2, await db.VideoFiles.CountAsync(cancellationToken: TestContext.Current.CancellationToken));
            var video = await db.Videos.Include(v => v.Files).SingleAsync(cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(2, video.Files.Count);
            Assert.Contains(video.Files, f => f.Basename == "original.mp4");
            Assert.Contains(video.Files, f => f.Basename == "copy.mp4");
            Assert.Contains("1 imported, 0 updated", environment.JobService.LatestSubTask);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_AttachesDuplicateToMovedEntityWhenMoveAndCopyAppearTogether()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-scan-{Guid.NewGuid():N}");
        Directory.CreateDirectory(tempRoot);

        try
        {
            var originalPath = Path.Combine(tempRoot, "original.mp4");
            await WriteValidVideoAsync(originalPath, minimumLength: 70_000);

            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Service.StartScan();

            int originalFileId;
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                originalFileId = (await db.VideoFiles.SingleAsync(cancellationToken: TestContext.Current.CancellationToken)).Id;
            }

            var movedPath = Path.Combine(tempRoot, "moved.mp4");
            var copiedPath = Path.Combine(tempRoot, "copied.mp4");
            File.Move(originalPath, movedPath);
            File.Copy(movedPath, copiedPath);

            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            Assert.Equal(1, await verificationDb.Videos.CountAsync(cancellationToken: TestContext.Current.CancellationToken));
            var files = await verificationDb.VideoFiles.OrderBy(file => file.Basename).ToListAsync(cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(2, files.Count);
            Assert.Contains(files, file => file.Id == originalFileId);
            Assert.Single(files.Select(file => file.VideoId).Distinct());
            Assert.Contains(files, file => file.Basename == "moved.mp4");
            Assert.Contains(files, file => file.Basename == "copied.mp4");
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_FolderGalleriesDeduplicateImagesWithinEachFolderAndRemainIdempotent()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-folder-gallery-{Guid.NewGuid():N}");
        var firstFolderPath = Path.Combine(tempRoot, "first");
        var secondFolderPath = Path.Combine(tempRoot, "second");
        Directory.CreateDirectory(firstFolderPath);
        Directory.CreateDirectory(secondFolderPath);

        try
        {
            var firstPath = Path.Combine(firstFolderPath, "first.jpg");
            var duplicatePath = Path.Combine(firstFolderPath, "duplicate.jpg");
            var distinctPath = Path.Combine(firstFolderPath, "distinct.jpg");
            var secondFolderPathname = Path.Combine(secondFolderPath, "shared.jpg");
            await File.WriteAllBytesAsync(firstPath, [1], TestContext.Current.CancellationToken);
            await File.WriteAllBytesAsync(duplicatePath, [2], TestContext.Current.CancellationToken);
            await File.WriteAllBytesAsync(distinctPath, [3], TestContext.Current.CancellationToken);
            await File.WriteAllBytesAsync(secondFolderPathname, [4], TestContext.Current.CancellationToken);

            await using var environment = await CreateBareEnvironmentAsync(tempRoot);
            environment.Config.CreateGalleriesFromFolders = true;

            int firstFolderId;
            int secondFolderId;
            int sharedImageId;
            int distinctImageId;
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var firstFolder = new Folder { Path = NormalizeStoredFolderPath(firstFolderPath) };
                var secondFolder = new Folder { Path = NormalizeStoredFolderPath(secondFolderPath) };
                var sharedImage = new Cove.Core.Entities.Image();
                sharedImage.Files.Add(CreateStoredImageFile(firstPath, firstFolder));
                sharedImage.Files.Add(CreateStoredImageFile(duplicatePath, firstFolder));
                sharedImage.Files.Add(CreateStoredImageFile(secondFolderPathname, secondFolder));
                var distinctImage = new Cove.Core.Entities.Image();
                distinctImage.Files.Add(CreateStoredImageFile(distinctPath, firstFolder));
                db.Images.AddRange(sharedImage, distinctImage);
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
                firstFolderId = firstFolder.Id;
                secondFolderId = secondFolder.Id;
                sharedImageId = sharedImage.Id;
                distinctImageId = distinctImage.Id;
            }

            environment.Service.StartScan();
            environment.Service.StartScan();

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            var galleries = await verificationDb.Galleries
                .Include(gallery => gallery.ImageGalleries)
                .OrderBy(gallery => gallery.FolderId)
                .ToListAsync(TestContext.Current.CancellationToken);
            var files = await verificationDb.ImageFiles.ToListAsync(TestContext.Current.CancellationToken);

            var firstGallery = Assert.Single(galleries, gallery => gallery.FolderId == firstFolderId);
            var secondGallery = Assert.Single(galleries, gallery => gallery.FolderId == secondFolderId);
            Assert.All(galleries, gallery => Assert.Null(gallery.Title));
            Assert.Equal(
                new[] { sharedImageId, distinctImageId }.OrderBy(id => id).ToArray(),
                firstGallery.ImageGalleries.Select(link => link.ImageId).OrderBy(id => id).ToArray());
            Assert.Equal([sharedImageId], secondGallery.ImageGalleries.Select(link => link.ImageId).ToArray());
            Assert.All(galleries, gallery => Assert.Equal(
                gallery.ImageGalleries.Count,
                gallery.ImageGalleries.Select(link => link.ImageId).Distinct().Count()));
            Assert.Equal(
                ["duplicate.jpg", "first.jpg", "shared.jpg"],
                files.Where(file => file.ImageId == sharedImageId).Select(file => file.Basename).OrderBy(name => name).ToArray());
            Assert.Equal(
                ["distinct.jpg"],
                files.Where(file => file.ImageId == distinctImageId).Select(file => file.Basename).ToArray());
            Assert.Equal(3, await verificationDb.Set<ImageGallery>().CountAsync(TestContext.Current.CancellationToken));
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_SelectedForceGalleryHonorsFolderGalleryEligibilityRules()
    {
        var tempRoot = Path.Combine(Path.GetTempPath(), $"cove-folder-gallery-eligibility-{Guid.NewGuid():N}");
        var forcedPath = Path.Combine(tempRoot, "forced");
        var suppressedPath = Path.Combine(tempRoot, "suppressed");
        var ordinaryPath = Path.Combine(tempRoot, "ordinary");
        var existingPath = Path.Combine(tempRoot, "existing");
        var zipBackedPath = Path.Combine(tempRoot, "zip-backed");
        var unattachedPath = Path.Combine(tempRoot, "unattached");
        foreach (var path in new[] { forcedPath, suppressedPath, ordinaryPath, existingPath, zipBackedPath, unattachedPath })
            Directory.CreateDirectory(path);

        try
        {
            await File.WriteAllTextAsync(Path.Combine(forcedPath, ".forcegallery"), string.Empty, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(suppressedPath, ".forcegallery"), string.Empty, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(suppressedPath, ".nogallery"), string.Empty, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(existingPath, ".forcegallery"), string.Empty, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(zipBackedPath, ".forcegallery"), string.Empty, TestContext.Current.CancellationToken);
            await File.WriteAllTextAsync(Path.Combine(unattachedPath, ".forcegallery"), string.Empty, TestContext.Current.CancellationToken);

            var forcedImagePath = await WriteTestImageFileAsync(forcedPath, "forced.jpg", 1);
            var suppressedImagePath = await WriteTestImageFileAsync(suppressedPath, "suppressed.jpg", 2);
            var ordinaryImagePath = await WriteTestImageFileAsync(ordinaryPath, "ordinary.jpg", 3);
            var existingImagePath = await WriteTestImageFileAsync(existingPath, "existing.jpg", 4);
            var zipBackedImagePath = await WriteTestImageFileAsync(zipBackedPath, "zip-backed.jpg", 5);
            var unattachedImagePath = await WriteTestImageFileAsync(unattachedPath, "unattached.jpg", 6);

            await using var environment = await CreateBareEnvironmentAsync(tempRoot);

            int forcedFolderId;
            int existingFolderId;
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var forcedFolder = new Folder { Path = NormalizeStoredFolderPath(forcedPath) };
                var suppressedFolder = new Folder { Path = NormalizeStoredFolderPath(suppressedPath) };
                var ordinaryFolder = new Folder { Path = NormalizeStoredFolderPath(ordinaryPath) };
                var existingFolder = new Folder { Path = NormalizeStoredFolderPath(existingPath) };
                var zipBackedFolder = new Folder { Path = NormalizeStoredFolderPath(zipBackedPath) };
                var unattachedFolder = new Folder { Path = NormalizeStoredFolderPath(unattachedPath) };
                db.Images.AddRange(
                    CreateStoredImage(forcedImagePath, forcedFolder),
                    CreateStoredImage(suppressedImagePath, suppressedFolder),
                    CreateStoredImage(ordinaryImagePath, ordinaryFolder),
                    CreateStoredImage(existingImagePath, existingFolder));
                var zipBackedImage = CreateStoredImage(zipBackedImagePath, zipBackedFolder);
                zipBackedImage.Files.Single().ZipFileId = 1;
                db.Images.Add(zipBackedImage);
                db.ImageFiles.Add(CreateStoredImageFile(unattachedImagePath, unattachedFolder));
                db.Galleries.Add(new Gallery { Folder = existingFolder, Title = "Existing" });
                await db.SaveChangesAsync(TestContext.Current.CancellationToken);
                forcedFolderId = forcedFolder.Id;
                existingFolderId = existingFolder.Id;
            }

            environment.Service.StartScan(new ScanOperationOptions { Paths = [forcedPath] });

            await using var verificationScope = environment.Services.CreateAsyncScope();
            var verificationDb = verificationScope.ServiceProvider.GetRequiredService<CoveContext>();
            var galleries = await verificationDb.Galleries
                .Include(gallery => gallery.ImageGalleries)
                .ToListAsync(TestContext.Current.CancellationToken);

            Assert.Equal(2, galleries.Count);
            Assert.Single(galleries, gallery => gallery.FolderId == existingFolderId && gallery.Title == "Existing");
            var forcedGallery = Assert.Single(galleries, gallery => gallery.FolderId == forcedFolderId);
            Assert.Null(forcedGallery.Title);
            Assert.Single(forcedGallery.ImageGalleries);
        }
        finally
        {
            Directory.Delete(tempRoot, recursive: true);
        }
    }

    private static async Task<string> WriteTestImageFileAsync(string folderPath, string basename, byte value)
    {
        var path = Path.Combine(folderPath, basename);
        await File.WriteAllBytesAsync(path, [value], TestContext.Current.CancellationToken);
        return path;
    }

    private static Cove.Core.Entities.Image CreateStoredImage(string path, Folder folder)
    {
        var image = new Cove.Core.Entities.Image();
        image.Files.Add(CreateStoredImageFile(path, folder));
        return image;
    }

    private static ImageFile CreateStoredImageFile(string path, Folder folder)
    {
        var info = new FileInfo(path);
        return new ImageFile
        {
            Basename = info.Name,
            ParentFolder = folder,
            Size = info.Length,
            ModTime = ScanPath.NormalizeFileModTime(info.LastWriteTimeUtc),
            Format = "jpg",
            Width = 1,
            Height = 1,
        };
    }

    private static byte[] CreateAsfHeaderWithFileProperties(ulong declaredFileSize)
    {
        var bytes = new byte[134];
        new byte[] { 0x30, 0x26, 0xb2, 0x75, 0x8e, 0x66, 0xcf, 0x11, 0xa6, 0xd9, 0x00, 0xaa, 0x00, 0x62, 0xce, 0x6c }.CopyTo(bytes, 0);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(16, 8), 134);
        BinaryPrimitives.WriteUInt32LittleEndian(bytes.AsSpan(24, 4), 1);
        bytes[28] = 1;
        bytes[29] = 2;
        new byte[] { 0xa1, 0xdc, 0xab, 0x8c, 0x47, 0xa9, 0xcf, 0x11, 0x8e, 0xe4, 0x00, 0xc0, 0x0c, 0x20, 0x53, 0x65 }.CopyTo(bytes, 30);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(46, 8), 104);
        BinaryPrimitives.WriteUInt64LittleEndian(bytes.AsSpan(70, 8), declaredFileSize);
        return bytes;
    }

    private static void CreateGalleryArchive(string path, params (string Name, byte[] Contents)[] entries)
    {
        if (File.Exists(path))
            File.Delete(path);

        using var archive = ZipFile.Open(path, ZipArchiveMode.Create);
        foreach (var (name, contents) in entries)
        {
            var entry = archive.CreateEntry(name);
            using var stream = entry.Open();
            stream.Write(contents);
        }
    }

    [Fact]
    [RequiresPostgres]
    public async Task Discovery_DoesNotRetainEnumeratedCandidateObjectsAndDeduplicatesRoots()
    {
        var root = Path.Combine(Path.GetTempPath(), $"scan-paged-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            for (var i = 0; i < 601; i++)
                await File.WriteAllBytesAsync(Path.Combine(root, $"file-{i:D4}.mp4"), [], TestContext.Current.CancellationToken);
            await using var environment = await CreateBareEnvironmentAsync(root);
            var discovery = new ScanDiscoveryService(environment.Services.GetRequiredService<IServiceScopeFactory>(), environment.Config, NullLogger.Instance);
            using var result = await discovery.DiscoverAsync(new ScanOperationOptions { Rescan = true, Paths = [root, Path.Combine(root, "file-0000.mp4")] }, new RecordingProgress(), TestContext.Current.CancellationToken);
            Assert.Equal(601, result.Files.Count);
            Assert.Equal(result.Files.Select(file => file.StoredPath).Order(StringComparer.OrdinalIgnoreCase), result.Files.Select(file => file.StoredPath));
            var weak = FirstCandidateReference(result.Files);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
            Assert.False(weak.IsAlive, "Discovery retains enumerated candidate objects for the whole scan.");
        }
        finally { Directory.Delete(root, true); }
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    private static WeakReference FirstCandidateReference(IEnumerable<DiscoveredFile> files) => new(files.First());

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_LinksCanonicalParentBeforeChildAcrossDirectoryPages()
    {
        var root = Path.Combine(Path.GetTempPath(), $"scan-hierarchy-{Guid.NewGuid():N}");
        var parent = Path.Combine(root, "a-parent");
        var child = Path.Combine(parent, "nested");
        Directory.CreateDirectory(child);
        try
        {
            await WriteValidVideoAsync(Path.Combine(root, "root.mp4"));
            await WriteValidVideoAsync(Path.Combine(parent, "parent.mp4"));
            await WriteValidVideoAsync(Path.Combine(child, "child.mp4"));
            for (var i = 0; i < 254; i++)
            {
                var sibling = Path.Combine(root, $"sibling-{i:D4}");
                Directory.CreateDirectory(sibling);
                await WriteValidVideoAsync(Path.Combine(sibling, "file.mp4"));
            }
            await using var environment = await CreateBareEnvironmentAsync(root);
            environment.Config.EnableMoveDetection = false;
            int parentId;
            await using (var setupScope = environment.Services.CreateAsyncScope())
            {
                var setupDb = setupScope.ServiceProvider.GetRequiredService<CoveContext>();
                var storedParent = new Folder { Path = ScanPath.NormalizeStoredFolderPath(parent) + "/." };
                setupDb.Folders.Add(storedParent);
                await setupDb.SaveChangesAsync(TestContext.Current.CancellationToken);
                parentId = storedParent.Id;
            }
            environment.Service.StartScan(new ScanOperationOptions { Rescan = true });
            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            var nested = await db.Folders.SingleAsync(folder => folder.Path == ScanPath.NormalizeStoredFolderPath(child), TestContext.Current.CancellationToken);
            Assert.Equal(parentId, nested.ParentFolderId);
            Assert.Equal(257, await db.VideoFiles.CountAsync(TestContext.Current.CancellationToken));
        }
        finally { Directory.Delete(root, true); }
    }

    [Fact]
    [RequiresPostgres]
    public async Task StartScan_RecognizesFilesInFolderStoredUnderDifferentlyNormalizedPath()
    {
        // Stash-migrated folders can be stored under a spelling that only canonicalizes to the real
        // directory (seen in the field: `r:( . )( . )/Anal` for `R:\( . )( . )\Anal`). The scan reuses such
        // a folder, so it must also recognize the files already in it instead of inserting duplicates
        // that hit the unique (ParentFolderId, Basename) index on every scan.
        var ct = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"scan-noncanonical-{Guid.NewGuid():N}");
        var library = Path.Combine(root, "library");
        Directory.CreateDirectory(library);
        try
        {
            var existingPath = Path.Combine(library, "existing.mp4");
            await WriteValidVideoAsync(existingPath);
            await WriteValidVideoAsync(Path.Combine(library, "new.mp4"));
            var canonicalFolderPath = ScanPath.NormalizeStoredFolderPath(library);
            var storedFolderPath = canonicalFolderPath + "/.";
            if (OperatingSystem.IsWindows())
                storedFolderPath = char.ToLowerInvariant(storedFolderPath[0]) + storedFolderPath[1..];

            await using var environment = await CreateBareEnvironmentAsync(root);
            environment.Config.EnableMoveDetection = false;
            int folderId, existingFileId, existingVideoId;
            await using (var setupScope = environment.Services.CreateAsyncScope())
            {
                var setupDb = setupScope.ServiceProvider.GetRequiredService<CoveContext>();
                var folder = new Folder { Path = storedFolderPath };
                setupDb.Folders.Add(folder);
                await setupDb.SaveChangesAsync(ct);
                var existingInfo = new FileInfo(existingPath);
                var existingFile = new VideoFile
                {
                    Basename = "existing.mp4",
                    ParentFolderId = folder.Id,
                    Size = existingInfo.Length,
                    ModTime = existingInfo.LastWriteTimeUtc,
                    Format = "mp4",
                    Width = 1920,
                    Height = 1080,
                    Duration = 42,
                };
                var existingVideo = new Video { Title = "Migrated video", Files = [existingFile] };
                setupDb.Videos.Add(existingVideo);
                await setupDb.SaveChangesAsync(ct);
                Assert.Equal(storedFolderPath + "/existing.mp4", existingFile.Path);
                folderId = folder.Id;
                existingFileId = existingFile.Id;
                existingVideoId = existingVideo.Id;
            }

            environment.Service.StartScan();
            Assert.Contains("1 imported", environment.JobService.LatestSubTask);
            Assert.Contains("0 file failures", environment.JobService.LatestSubTask);
            environment.Service.StartScan(new ScanOperationOptions { Rescan = true });
            Assert.Contains("0 imported", environment.JobService.LatestSubTask);
            Assert.Contains("0 file failures", environment.JobService.LatestSubTask);

            await using var scope = environment.Services.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            var storedFolder = await db.Folders.SingleAsync(ct);
            Assert.Equal(folderId, storedFolder.Id);
            Assert.Equal(canonicalFolderPath, storedFolder.Path);

            var files = await db.VideoFiles.OrderBy(file => file.Basename).ToListAsync(ct);
            Assert.Equal(["existing.mp4", "new.mp4"], files.Select(file => file.Basename));
            Assert.All(files, file => Assert.Equal(folderId, file.ParentFolderId));
            Assert.Equal(existingFileId, files[0].Id);
            Assert.Equal(existingVideoId, files[0].VideoId);
            Assert.Equal(canonicalFolderPath + "/existing.mp4", files[0].Path);
            Assert.Equal(canonicalFolderPath + "/new.mp4", files[1].Path);

            var existingVideoRow = await db.Videos.SingleAsync(video => video.Id == existingVideoId, ct);
            Assert.Equal(canonicalFolderPath + "/existing.mp4", existingVideoRow.MinPath);
            Assert.Equal(2, await db.Videos.CountAsync(ct));
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class RecordingProgress : Cove.Core.Interfaces.IJobProgress
    {
        public void Report(double progress, string? subTask = null) { }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    [RequiresPostgres]
    public async Task StartScan_PagesGalleryLinksAndRollsBackLaterPageFailure(bool failLaterPage)
    {
        var ct = TestContext.Current.CancellationToken;
        var root = Path.Combine(Path.GetTempPath(), $"scan-gallery-pages-{Guid.NewGuid():N}");
        var excluded = Path.Combine(root, "excluded");
        Directory.CreateDirectory(excluded);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(excluded, ".nogallery"), "", ct);
            await WriteValidVideoAsync(Path.Combine(root, "trigger.mp4"));
            var failure = new GalleryPageFailure(failLaterPage);
            await using var environment = await CreateBareEnvironmentAsync(root, interceptor: failure);
            environment.Config.CreateGalleriesFromFolders = true;
            await using (var scope = environment.Services.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                var folder = new Folder { Path = ScanPath.NormalizeStoredFolderPath(root) };
                var ignoredFolder = new Folder { Path = ScanPath.NormalizeStoredFolderPath(excluded) };
                db.AddRange(folder, ignoredFolder);
                await db.SaveChangesAsync(ct);
                for (var i = 0; i < 270; i++)
                {
                    var image = new Cove.Core.Entities.Image();
                    image.Files.Add(new ImageFile { ParentFolderId = folder.Id, Basename = $"image-{i}.jpg" });
                    if (i == 0) image.Files.Add(new ImageFile { ParentFolderId = folder.Id, Basename = "same-image-again.jpg" });
                    db.Images.Add(image);
                }
                db.Images.Add(new Cove.Core.Entities.Image { Files = [new ImageFile { ParentFolderId = ignoredFolder.Id, Basename = "excluded.jpg" }] });
                await db.SaveChangesAsync(ct);
            }
            if (failLaterPage)
                Assert.Throws<InvalidOperationException>(() => environment.Service.StartScan());
            else
                environment.Service.StartScan();
            await using var verifyScope = environment.Services.CreateAsyncScope();
            var verify = verifyScope.ServiceProvider.GetRequiredService<CoveContext>();
            if (failLaterPage)
            {
                Assert.Empty(await verify.Galleries.ToListAsync(ct));
                Assert.Empty(await verify.Set<ImageGallery>().ToListAsync(ct));
            }
            else
            {
                var gallery = await verify.Galleries.SingleAsync(ct);
                Assert.Equal(270, gallery.ImageCount);
                Assert.Equal(270, await verify.Set<ImageGallery>().CountAsync(ct));
            }
        }
        finally { Directory.Delete(root, true); }
    }

    private sealed class GalleryPageFailure(bool enabled) : Microsoft.EntityFrameworkCore.Diagnostics.SaveChangesInterceptor
    {
        private int savedLinks;
        public override ValueTask<Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int>> SavingChangesAsync(
            Microsoft.EntityFrameworkCore.Diagnostics.DbContextEventData eventData,
            Microsoft.EntityFrameworkCore.Diagnostics.InterceptionResult<int> result, CancellationToken cancellationToken = default)
        {
            var pending = eventData.Context!.ChangeTracker.Entries<ImageGallery>().Count(entry => entry.State == EntityState.Added);
            if (enabled && pending > 0 && savedLinks >= 256) throw new InvalidOperationException("Injected later gallery page failure");
            savedLinks += pending;
            return ValueTask.FromResult(result);
        }
    }

    private static async Task<TestEnvironment> CreateBareEnvironmentAsync(
        string libraryRoot,
        IMediaProbeService? mediaProbeService = null,
        TimeProvider? timeProvider = null, Microsoft.EntityFrameworkCore.Diagnostics.IInterceptor? interceptor = null)
    {
        var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        ServiceProvider? provider = null;
        try
        {
            var services = new ServiceCollection();
            var dbOptions = database.CreateOptions(builder =>
            {
                if (interceptor != null) builder.AddInterceptors(interceptor);
            });

            services.AddSingleton(dbOptions);
            services.AddScoped<CoveContext>(_ => new TestCoveContext(dbOptions));
            // As in the app: the scan reports to File Health, and only remembers its rejections once that succeeded.
            services.AddScoped(sp => mediaProbeService is StubMediaProbeService { FailHealth: true } ? throw new InvalidOperationException("File Health unavailable") : new Cove.Api.Services.Health.FileHealthIssueRecorder(sp.GetRequiredService<CoveContext>(), new NoOpThumbnailService()));

            provider = services.BuildServiceProvider();

            var config = new CoveConfiguration
            {
                CovePaths = [new CovePath { Path = libraryRoot }],
            };

            var extensionManager = new ExtensionManager(new ExtensionContext
            {
                Configuration = new ConfigurationBuilder().Build(),
                DataDirectory = libraryRoot,
                CoveVersion = "test",
            });

            var jobService = new ImmediateJobService();
            var probeService = mediaProbeService ?? new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));
            var clock = timeProvider ?? ReadyTimeProvider;
            var galleryReader = new ZipGalleryReader(new ZipFileReader());
            var thumbnailService = new NoOpThumbnailService();
            var service = new ScanService(
                jobService,
                provider.GetRequiredService<IServiceScopeFactory>(),
                config,
                new EventBus(),
                new NoOpFingerprintService(),
                thumbnailService,
                new TextExtractionService(),
                galleryReader,
                extensionManager,
                probeService,
                new ScanFileValidator(probeService, galleryReader, clock),
                NullLogger<ScanService>.Instance);

            return new TestEnvironment(database, provider, service, jobService, thumbnailService, config);
        }
        catch
        {
            if (provider != null)
                await provider.DisposeAsync();
            await database.DisposeAsync();
            throw;
        }
    }

    private static async Task<TestEnvironment> CreateEnvironmentAsync(
        string libraryRoot,
        string videoPath,
        DateTime? storedModTime = null,
        IMediaProbeService? mediaProbeService = null,
        TimeProvider? timeProvider = null,
        string? imageBlobId = null,
        NoOpThumbnailService? thumbnailService = null,
        IFingerprintService? fingerprintService = null)
    {
        var database = await CovePostgresDatabase.CreateAsync(TestContext.Current.CancellationToken);
        ServiceProvider? provider = null;
        try
        {
            var services = new ServiceCollection();
            var dbOptions = database.CreateOptions();

            services.AddSingleton(dbOptions);
            services.AddScoped<CoveContext>(_ => new TestCoveContext(dbOptions));
            // As in the app: the scan reports to File Health, and only remembers its rejections once that succeeded.
            services.AddScoped(sp => new Cove.Api.Services.Health.FileHealthIssueRecorder(sp.GetRequiredService<CoveContext>(), new NoOpThumbnailService()));

            provider = services.BuildServiceProvider();
            await using (var scope = provider.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();

                var folder = new Folder
                {
                    Path = NormalizeStoredFolderPath(libraryRoot),
                    ModTime = Directory.GetLastWriteTimeUtc(libraryRoot),
                };

                var video = new Video
                {
                    Title = "Known video",
                    ImageBlobId = imageBlobId,
                };

                var fileInfo = new FileInfo(videoPath);
                var effectiveStoredModTime = storedModTime ?? fileInfo.LastWriteTimeUtc;
                video.Files.Add(new VideoFile
                {
                    Basename = Path.GetFileName(videoPath),
                    ParentFolder = folder,
                    Size = fileInfo.Length,
                    ModTime = effectiveStoredModTime,
                    Format = "mp4",
                    Width = 1920,
                    Height = 1080,
                    Duration = 42,
                    VideoCodec = "h264",
                    AudioCodec = "aac",
                });

                db.Videos.Add(video);
                await db.SaveChangesAsync();
            }
            var jobService = new ImmediateJobService();
            var config = new CoveConfiguration
            {
                CovePaths =
                [
                    new CovePath
                    {
                        Path = libraryRoot,
                    }
                ],
            };

            var extensionManager = new ExtensionManager(new ExtensionContext
            {
                Configuration = new ConfigurationBuilder().Build(),
                DataDirectory = libraryRoot,
                CoveVersion = "test",
            });

            var probeService = mediaProbeService ?? new StubMediaProbeService(MediaProbeResult.Succeeded(ValidVideoProbeJson));
            var clock = timeProvider ?? ReadyTimeProvider;
            var galleryReader = new ZipGalleryReader(new ZipFileReader());
            thumbnailService ??= new NoOpThumbnailService();
            var service = new ScanService(
                jobService,
                provider.GetRequiredService<IServiceScopeFactory>(),
                config,
                new EventBus(),
                fingerprintService ?? new NoOpFingerprintService(),
                thumbnailService,
                new TextExtractionService(),
                galleryReader,
                extensionManager,
                probeService,
                new ScanFileValidator(probeService, galleryReader, clock),
                NullLogger<ScanService>.Instance);

            return new TestEnvironment(database, provider, service, jobService, thumbnailService, config);
        }
        catch
        {
            if (provider != null)
                await provider.DisposeAsync();
            await database.DisposeAsync();
            throw;
        }
    }

    private static async Task<Dictionary<string, byte[]>> WriteGeneratedVideoAssetsAsync(
        NoOpThumbnailService thumbnailService,
        int videoId)
    {
        var assets = new Dictionary<string, byte[]>
        {
            [thumbnailService.GetThumbnailPathForVideo(videoId)] = [1, 2, 3],
            [thumbnailService.GetPreviewPath(videoId)] = [4, 5, 6],
            [thumbnailService.GetSpritePath(videoId)] = [7, 8, 9],
            [thumbnailService.GetSpriteVttPath(videoId)] = [10, 11, 12],
        };

        foreach (var (path, bytes) in assets)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, bytes);
        }

        return assets;
    }

    private static async Task AssertGeneratedAssetsUnchangedAsync(IReadOnlyDictionary<string, byte[]> assets)
    {
        foreach (var (path, expectedBytes) in assets)
        {
            Assert.True(File.Exists(path), $"Expected generated asset to remain: {path}");
            Assert.Equal(expectedBytes, await File.ReadAllBytesAsync(path));
        }
    }

    private static string NormalizeStoredFolderPath(string path)
    {
        var fullPath = Path.GetFullPath(path);
        var root = Path.GetPathRoot(fullPath);
        var normalized = !string.IsNullOrEmpty(root) && string.Equals(fullPath, root, StringComparison.OrdinalIgnoreCase)
            ? root.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
            : fullPath.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

        return normalized.Replace('\\', '/');
    }

    private static async Task WriteValidVideoAsync(string path, int minimumLength = 0)
    {
        var bytes = Convert.FromBase64String(TinyValidMp4Base64);
        if (bytes.Length < minimumLength)
            Array.Resize(ref bytes, minimumLength);
        await File.WriteAllBytesAsync(path, bytes);
    }

    private static async Task WriteValidImageAsync(string path)
    {
        await File.WriteAllBytesAsync(path, TestImages.Jpeg(16, 16));
    }

    private sealed class TestCoveContext(DbContextOptions<CoveContext> options) : CoveContext(options);

    private sealed class OffsetTimeProvider(TimeSpan offset) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => DateTimeOffset.UtcNow.Add(offset);
    }

    private sealed class ManualTimeProvider(DateTimeOffset utcNow) : TimeProvider
    {
        private DateTimeOffset _utcNow = utcNow;

        public override DateTimeOffset GetUtcNow() => _utcNow;

        public void Advance(TimeSpan by) => _utcNow += by;
    }

    private sealed class StubMediaProbeService(MediaProbeResult result, Action<string>? onProbe = null) : IMediaProbeService
    {
        public int CallCount { get; private set; }
        public bool FailHealth { get; set; }
        public MediaProbeResult Result { get; set; } = result;

        public Task<MediaProbeResult> ProbeAsync(string path, CancellationToken ct = default)
        {
            ct.ThrowIfCancellationRequested();
            CallCount++;
            onProbe?.Invoke(path);
            return Task.FromResult(Result);
        }
    }

    private sealed class ImmediateJobService : IJobService
    {
        private int _nextId;
        public ConcurrentQueue<double> Fractions { get; } = new();
        private readonly ConcurrentQueue<string> _subTasks = new();

        public string? LatestSubTask { get; private set; }
        public IReadOnlyList<string> SubTasks => _subTasks.ToArray();

        public void RecordSubTask(string? subTask)
        {
            LatestSubTask = subTask;
            if (subTask != null)
                _subTasks.Enqueue(subTask);
        }

        public string Enqueue(string type, string description, Func<Cove.Core.Interfaces.IJobProgress, CancellationToken, Task> work, bool exclusive = true)
        {
            work(new ImmediateJobProgress(this), CancellationToken.None).GetAwaiter().GetResult();
            return $"job-{Interlocked.Increment(ref _nextId)}";
        }

        public bool Cancel(string jobId) => false;

        public bool ReorderQueued(string jobId, string? beforeJobId) => false;

        public JobInfo? GetJob(string jobId) => null;

        public IReadOnlyList<JobInfo> GetAllJobs() => [];

        public IReadOnlyList<JobInfo> GetJobHistory() => [];
    }

    private sealed class ImmediateJobProgress(ImmediateJobService owner) : Cove.Core.Interfaces.IJobProgress
    {
        public void Report(double progress, string? subTask = null)
        {
            owner.Fractions.Enqueue(progress);
            owner.RecordSubTask(subTask);
        }
    }

    private sealed class NoOpFingerprintService : IFingerprintService
    {
        public Task<string?> ComputeMd5Async(string path, CancellationToken ct = default) => Task.FromResult<string?>(null);

        public Task<string?> ComputeImagePhashAsync(string path, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public ImageSignature? ComputeImageSignature(byte[] data) => null;

        public Task<string?> ComputeVideoPhashAsync(string path, double duration, CancellationToken ct = default) => Task.FromResult<string?>(null);

        public Task<string?> ComputeAudioPhashAsync(string path, CancellationToken ct = default) => Task.FromResult<string?>(null);

        public Task<string?> ComputeTextPhashAsync(string path, CancellationToken ct = default) => Task.FromResult<string?>(null);

        public string StartGenerateVideoPhashes() => "noop";

        public string StartGenerateImagePhashes() => "noop";
    }

    private sealed class PathFingerprintService : IFingerprintService
    {
        private int _videoPhashCallCount;
        public int VideoPhashCallCount => Volatile.Read(ref _videoPhashCallCount);

        public Task<string?> ComputeMd5Async(string path, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<string?> ComputeImagePhashAsync(string path, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public ImageSignature? ComputeImageSignature(byte[] data) => null;
        public Task<string?> ComputeVideoPhashAsync(string path, double duration, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _videoPhashCallCount);
            return Task.FromResult<string?>($"phash-{Path.GetFileName(path)}");
        }
        public Task<string?> ComputeAudioPhashAsync(string path, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public Task<string?> ComputeTextPhashAsync(string path, CancellationToken ct = default) => Task.FromResult<string?>(null);
        public string StartGenerateVideoPhashes() => "noop";
        public string StartGenerateImagePhashes() => "noop";
    }

    private static string FingerprintValue(BaseFileEntity file, string type) =>
        Assert.Single(file.Fingerprints, fingerprint => fingerprint.Type == type).Value;

    private sealed class NoOpThumbnailService(string? generatedRoot = null) : IThumbnailService
    {
        private int _videoThumbnailCallCount;
        private int _videoPreviewCallCount;
        private int _videoSpriteCallCount;
        private int _imageThumbnailCallCount;

        public int VideoThumbnailCallCount => Volatile.Read(ref _videoThumbnailCallCount);
        public int VideoPreviewCallCount => Volatile.Read(ref _videoPreviewCallCount);
        public int VideoSpriteCallCount => Volatile.Read(ref _videoSpriteCallCount);
        public List<int> VrCardVideoIds { get; } = [];
        public List<int> VrPreviewVideoIds { get; } = [];

        public Task<bool> GenerateVrCardAsync(int videoId, bool overwrite, CancellationToken ct = default)
        {
            lock (VrCardVideoIds) VrCardVideoIds.Add(videoId);
            return Task.FromResult(true);
        }

        public Task<bool> GenerateVrPreviewAsync(int videoId, bool overwrite, CancellationToken ct = default)
        {
            lock (VrPreviewVideoIds) VrPreviewVideoIds.Add(videoId);
            return Task.FromResult(true);
        }
        public int ImageThumbnailCallCount => Volatile.Read(ref _imageThumbnailCallCount);

        public Task<string?> GetVideoThumbnailPathAsync(int videoId, CancellationToken ct = default) => Task.FromResult<string?>(null);

        public Task<string?> GetImageFilePathAsync(int imageId, CancellationToken ct = default) => Task.FromResult<string?>(null);

        public Task<(Stream stream, string contentType, bool supportsRangeRequests)?> GetImageStreamAsync(int imageId, CancellationToken ct = default) => Task.FromResult<(Stream stream, string contentType, bool supportsRangeRequests)?>(null);

        public Task<(Stream stream, string contentType, bool supportsRangeRequests)?> GetImageThumbnailStreamAsync(int imageId, int maxDimension = 640, CancellationToken ct = default) => Task.FromResult<(Stream stream, string contentType, bool supportsRangeRequests)?>(null);

        public Task<(Stream stream, string contentType, bool supportsRangeRequests)?> GetBlobImageThumbnailStreamAsync(string blobId, int maxDimension = 640, CancellationToken ct = default) => Task.FromResult<(Stream stream, string contentType, bool supportsRangeRequests)?>(null);

        public Task DeleteVideoGeneratedFilesAsync(int videoId, CancellationToken ct = default) => Task.CompletedTask;

        public Task DeleteImageGeneratedFilesAsync(int imageId, CancellationToken ct = default) => Task.CompletedTask;

        public Task DeleteBlobGeneratedFilesAsync(string blobId, CancellationToken ct = default) => Task.CompletedTask;

        public Task GenerateVideoThumbnailAsync(int videoId, double? atSeconds = null, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _videoThumbnailCallCount);
            return Task.CompletedTask;
        }

        public Task<bool> RegenerateVideoThumbnailAsync(int videoId, double? atSeconds = null, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _videoThumbnailCallCount);
            return Task.FromResult(false);
        }

        public Task<bool> GenerateImageThumbnailAsync(int imageId, int maxDimension = 640, bool overwrite = false, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _imageThumbnailCallCount);
            return Task.FromResult(false);
        }

        public Task GenerateVideoPreviewAsync(int videoId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _videoPreviewCallCount);
            return Task.CompletedTask;
        }
        public Task<bool> RegenerateVideoPreviewAsync(int videoId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _videoPreviewCallCount);
            return Task.FromResult(false);
        }

        public Task GenerateVideoSpriteAsync(int videoId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _videoSpriteCallCount);
            return Task.CompletedTask;
        }

        public Task<bool> RegenerateVideoSpriteAsync(int videoId, CancellationToken ct = default)
        {
            Interlocked.Increment(ref _videoSpriteCallCount);
            return Task.FromResult(false);
        }

        public string GetThumbnailPathForVideo(int videoId) => GetGeneratedPath($"{videoId}.jpg");

        public string GetTimestampedThumbnailPath(int videoId, double seconds) => string.Empty;

        public string GetPreviewPath(int videoId) => GetGeneratedPath($"{videoId}.mp4");

        public string GetSpritePath(int videoId) => GetGeneratedPath($"{videoId}_sprite.jpg");

        public string GetSpriteVttPath(int videoId) => GetGeneratedPath($"{videoId}_thumbs.vtt");

        public string StartGenerateAllThumbnails() => "noop";

        private string GetGeneratedPath(string filename)
            => generatedRoot == null ? string.Empty : Path.Combine(generatedRoot, filename);
    }

    private sealed class TestEnvironment(
        CovePostgresDatabase database,
        ServiceProvider services,
        ScanService service,
        ImmediateJobService jobService,
        NoOpThumbnailService thumbnailService,
        CoveConfiguration config) : IAsyncDisposable
    {
        public ServiceProvider Services { get; } = services;
        public ScanService Service { get; } = service;
        public ImmediateJobService JobService { get; } = jobService;
        public NoOpThumbnailService ThumbnailService { get; } = thumbnailService;
        public CoveConfiguration Config { get; } = config;

        public async ValueTask DisposeAsync()
        {
            await Services.DisposeAsync();
            await database.DisposeAsync();
        }
    }
}
