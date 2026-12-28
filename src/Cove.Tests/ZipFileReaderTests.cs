using System.Buffers.Binary;
using System.IO.Compression;
using Cove.Core.Entities.Galleries.Zip;

namespace Cove.Tests;

public sealed class ZipFileReaderTests : IDisposable
{
    private readonly string _archivePath = Path.Combine(Path.GetTempPath(), $"cove-zip-reader-{Guid.NewGuid():N}.zip");

    public void Dispose() => File.Delete(_archivePath);

    [Theory]
    [InlineData(CompressionLevel.NoCompression)]
    [InlineData(CompressionLevel.Optimal)]
    public async Task ExtractEntryAsync_AllocatesTheBufferInTheSizeOfTheEntry(CompressionLevel level)
    {
        var data = WriteArchive(300_000, level);

        await using var stream = await new ZipFileReader().ExtractEntryAsync(_archivePath, "photo.jpg", TestContext.Current.CancellationToken);

        var memory = Assert.IsType<MemoryStream>(stream);
        Assert.Equal(0, memory.Position);
        Assert.Equal(data, memory.ToArray());
        Assert.Equal(data.Length, memory.Capacity);
    }

    [Fact]
    public async Task ExtractEntryAsync_DoesNotAllocateAnImplausibleSizeThatTheArchiveStates()
    {
        var data = WriteArchive(300_000, CompressionLevel.Optimal);
        StateUncompressedSize(2_000_000_000);

        await using var stream = await new ZipFileReader().ExtractEntryAsync(_archivePath, "photo.jpg", TestContext.Current.CancellationToken);

        var memory = Assert.IsType<MemoryStream>(stream);
        Assert.Equal(data, memory.ToArray());
        Assert.InRange(memory.Capacity, data.Length, 64 * 1024 * 1024);
    }

    private byte[] WriteArchive(int size, CompressionLevel level)
    {
        var data = new byte[size];
        new Random(1).NextBytes(data);
        using var archive = ZipFile.Open(_archivePath, ZipArchiveMode.Create);
        using var entry = archive.CreateEntry("photo.jpg", level).Open();
        entry.Write(data);
        return data;
    }

    /// <summary>Changes the uncompressed size of the only entry in the central directory, which readers go by.</summary>
    private void StateUncompressedSize(uint size)
    {
        var file = File.ReadAllBytes(_archivePath);
        var header = file.AsSpan().LastIndexOf("PK\u0001\u0002"u8);
        Assert.True(header >= 0);
        BinaryPrimitives.WriteUInt32LittleEndian(file.AsSpan(header + 24), size);
        File.WriteAllBytes(_archivePath, file);
    }
}
