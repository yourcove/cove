using System.Buffers.Binary;

namespace Cove.Api.Services;

/// <summary>What came of asking for one audio track of an MP4 or QuickTime file.</summary>
internal enum Mp4AudioTrackSelectionStatus
{
    /// <summary>The returned stream plays only the requested audio track.</summary>
    Selected,

    /// <summary>The file has audio tracks, but not one with the requested number.</summary>
    NoSuchTrack,

    /// <summary>The file is not an MP4 or QuickTime file whose tracks can be hidden this way.</summary>
    Unsupported,
}

/// <summary>
/// Serves an MP4 or QuickTime file so that it appears to hold one audio track. Browsers play one
/// audio track and offer no way to choose another. Renaming the <c>trak</c> boxes of the other audio tracks
/// to <c>free</c>, which readers skip, leaves every size and offset in the file as it was, so the response
/// keeps byte ranges and exact seeking and needs no ffmpeg. The file on disk is not changed.
/// </summary>
internal static class Mp4AudioTrackSelector
{
    // Real files stay far below this; the bound stops a corrupt index early.
    private const int MaxBoxesPerLevel = 1024;

    private readonly record struct Box(long Start, int HeaderSize, long Size, uint Type)
    {
        public long ContentStart => Start + HeaderSize;
        public long End => Start + Size;
    }

    private const uint Moov = 0x6D6F6F76;
    private const uint Mvex = 0x6D766578;
    private const uint Trak = 0x7472616B;
    private const uint Tkhd = 0x746B6864;
    private const uint Mdia = 0x6D646961;
    private const uint Hdlr = 0x68646C72;
    private const uint Soun = 0x736F756E;

    /// <summary>
    /// Wraps <paramref name="source"/> so that only the audio track at the zero-based position
    /// <paramref name="audioTrack"/> among the file's audio tracks remains. The wrapper owns the source.
    /// For any other status the source is left open, and its position is undefined.
    /// </summary>
    internal static async Task<(Mp4AudioTrackSelectionStatus Status, Stream? Stream)> SelectAsync(Stream source, int audioTrack, CancellationToken ct)
    {
        try
        {
            if (await FindAsync(source, new Box(0, 0, source.Length, 0), Moov, ct) is not { } moov)
                return (Mp4AudioTrackSelectionStatus.Unsupported, null);

            var tracks = new List<Box>();
            foreach (var box in await ReadBoxesAsync(source, moov, ct))
            {
                // The fragments of a fragmented file refer to the hidden tracks, which browsers reject.
                if (box.Type == Mvex) return (Mp4AudioTrackSelectionStatus.Unsupported, null);
                if (box.Type == Trak && await IsAudioTrackAsync(source, box, ct)) tracks.Add(box);
            }

            if (tracks.Count == 0) return (Mp4AudioTrackSelectionStatus.Unsupported, null);
            if (audioTrack < 0 || audioTrack >= tracks.Count) return (Mp4AudioTrackSelectionStatus.NoSuchTrack, null);

            var patches = new List<BytePatchStream.Patch>();
            for (var index = 0; index < tracks.Count; index++)
            {
                if (index != audioTrack)
                    patches.Add(new BytePatchStream.Patch(tracks[index].Start + 4, "free"u8.ToArray()));
                else if (await EnableTrackPatchAsync(source, tracks[index], ct) is { } enable)
                    patches.Add(enable);
            }

            source.Position = 0;
            return (Mp4AudioTrackSelectionStatus.Selected, new BytePatchStream(source, patches));
        }
        catch (EndOfStreamException)
        {
            return (Mp4AudioTrackSelectionStatus.Unsupported, null);
        }
    }

    private static async Task<bool> IsAudioTrackAsync(Stream source, Box track, CancellationToken ct)
    {
        if (await FindAsync(source, track, Mdia, ct) is not { } media) return false;
        if (await FindAsync(source, media, Hdlr, ct) is not { } handler) return false;
        // version and flags (4 bytes), a reserved or component type (4), then the handler type.
        return BinaryPrimitives.ReadUInt32BigEndian(await ReadAsync(source, handler.ContentStart + 8, 4, ct)) == Soun;
    }

    /// <summary>Files usually enable only their default track, and some players skip a disabled one.</summary>
    private static async Task<BytePatchStream.Patch?> EnableTrackPatchAsync(Stream source, Box track, CancellationToken ct)
    {
        const byte trackEnabled = 0x01;
        if (await FindAsync(source, track, Tkhd, ct) is not { } header) return null;
        var lowFlagsOffset = header.ContentStart + 3;
        var flags = (await ReadAsync(source, lowFlagsOffset, 1, ct))[0];
        return (flags & trackEnabled) != 0 ? null : new BytePatchStream.Patch(lowFlagsOffset, [(byte)(flags | trackEnabled)]);
    }

    private static async Task<Box?> FindAsync(Stream source, Box parent, uint type, CancellationToken ct)
    {
        foreach (var box in await ReadBoxesAsync(source, parent, ct, stopAfter: type))
        {
            if (box.Type == type) return box;
        }
        return null;
    }

    private static async Task<List<Box>> ReadBoxesAsync(Stream source, Box parent, CancellationToken ct, uint? stopAfter = null)
    {
        var boxes = new List<Box>();
        var offset = parent.ContentStart;
        while (offset + 8 <= parent.End && boxes.Count < MaxBoxesPerLevel)
        {
            var header = await ReadAsync(source, offset, 8, ct);
            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var type = BinaryPrimitives.ReadUInt32BigEndian(header.AsSpan(4));
            var headerSize = 8;
            if (size == 1)
            {
                size = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(await ReadAsync(source, offset + 8, 8, ct)), long.MaxValue);
                headerSize = 16;
            }
            else if (size == 0)
            {
                size = parent.End - offset;
            }

            // Also ends a QuickTime list, which may close with a zero terminator.
            if (size < headerSize || size > parent.End - offset) break;
            boxes.Add(new Box(offset, headerSize, size, type));
            if (type == stopAfter) break;
            offset += size;
        }
        return boxes;
    }

    private static async Task<byte[]> ReadAsync(Stream source, long offset, int count, CancellationToken ct)
    {
        var buffer = new byte[count];
        source.Position = offset;
        await source.ReadExactlyAsync(buffer, ct);
        return buffer;
    }
}

/// <summary>A read-only, seekable view of a stream in which a few bytes read differently. Owns the inner stream.</summary>
internal sealed class BytePatchStream(Stream inner, IReadOnlyList<BytePatchStream.Patch> patches) : Stream
{
    internal readonly record struct Patch(long Offset, byte[] Bytes);

    public override bool CanRead => true;
    public override bool CanSeek => true;
    public override bool CanWrite => false;
    public override long Length => inner.Length;
    public override long Position { get => inner.Position; set => inner.Position = value; }

    public override int Read(byte[] buffer, int offset, int count) => Read(buffer.AsSpan(offset, count));

    public override int Read(Span<byte> buffer)
    {
        var start = inner.Position;
        var read = inner.Read(buffer);
        Apply(buffer[..read], start);
        return read;
    }

    public override Task<int> ReadAsync(byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        => ReadAsync(buffer.AsMemory(offset, count), cancellationToken).AsTask();

    public override async ValueTask<int> ReadAsync(Memory<byte> buffer, CancellationToken cancellationToken = default)
    {
        var start = inner.Position;
        var read = await inner.ReadAsync(buffer, cancellationToken);
        Apply(buffer.Span[..read], start);
        return read;
    }

    private void Apply(Span<byte> data, long start)
    {
        foreach (var patch in patches)
        {
            // A read may begin or end inside a patch.
            var from = Math.Max(patch.Offset, start);
            var to = Math.Min(patch.Offset + patch.Bytes.Length, start + data.Length);
            if (from < to)
                patch.Bytes.AsSpan((int)(from - patch.Offset), (int)(to - from)).CopyTo(data[(int)(from - start)..]);
        }
    }

    public override long Seek(long offset, SeekOrigin origin) => inner.Seek(offset, origin);
    public override void Flush() { }
    public override void SetLength(long value) => throw new NotSupportedException();
    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing) inner.Dispose();
        base.Dispose(disposing);
    }

    public override async ValueTask DisposeAsync()
    {
        await inner.DisposeAsync();
        await base.DisposeAsync();
    }
}
