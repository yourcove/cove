using System.Buffers.Binary;
using System.Text;

namespace Cove.Api.Services;

/// <summary>
/// Finds whether an MP4 or QuickTime file stores its index (the <c>moov</c> box) before its media data
/// (<c>mdat</c>). ffprobe does not report the order, so this walks the top-level box headers, reading a few
/// bytes per box instead of the file.
/// </summary>
internal static class Mp4IndexLocator
{
    // Real files put moov or mdat within the first handful of boxes; the bound stops a corrupt file early.
    private const int MaxTopLevelBoxes = 64;

    /// <summary>
    /// True when <c>moov</c> precedes <c>mdat</c>, false when <c>mdat</c> comes first, and null when the file is
    /// not an ISO base media file, cannot be read, or its box structure is broken before either box.
    /// </summary>
    internal static async Task<bool?> IsIndexAtStartAsync(string path, CancellationToken ct)
    {
        try
        {
            await using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete, 1, useAsync: true);
            return await IsIndexAtStartAsync(stream, ct);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    internal static async Task<bool?> IsIndexAtStartAsync(Stream stream, CancellationToken ct)
    {
        var header = new byte[16];
        var length = stream.Length;
        long offset = 0;
        for (var box = 0; box < MaxTopLevelBoxes && offset + 8 <= length; box++)
        {
            stream.Position = offset;
            if (!await ReadExactlyAsync(stream, header.AsMemory(0, 8), ct))
                return null;

            var type = Encoding.ASCII.GetString(header, 4, 4);
            if (box == 0 && !ScanFileValidator.IsoBmffLeadingBoxTypes.Contains(type, StringComparer.Ordinal))
                return null;
            if (type == "moov")
                return true;
            if (type == "mdat")
                return false;

            long size = BinaryPrimitives.ReadUInt32BigEndian(header);
            var headerSize = 8;
            if (size == 1)
            {
                if (!await ReadExactlyAsync(stream, header.AsMemory(8, 8), ct))
                    return null;
                size = (long)Math.Min(BinaryPrimitives.ReadUInt64BigEndian(header.AsSpan(8)), long.MaxValue);
                headerSize = 16;
            }
            else if (size == 0)
            {
                // The box runs to the end of the file, so neither box follows it.
                return null;
            }

            if (size < headerSize || size > length - offset)
                return null;
            offset += size;
        }

        return null;
    }

    private static async Task<bool> ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken ct)
    {
        try
        {
            await stream.ReadExactlyAsync(buffer, ct);
            return true;
        }
        catch (EndOfStreamException)
        {
            return false;
        }
    }
}
