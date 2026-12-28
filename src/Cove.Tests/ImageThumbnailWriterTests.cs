using System.IO.Pipelines;
using Cove.Api.Imaging;
using Cove.Api.Services;

namespace Cove.Tests;

public sealed class ImageThumbnailWriterTests
{
    private const int MaxDimension = 160;

    private static readonly Rgba32 Red = new(255, 0, 0);
    private static readonly Rgba32 Blue = new(0, 0, 255);

    [Theory]
    [InlineData(1200, 800, 1, 160, 107)]
    [InlineData(800, 1200, 1, 107, 160)]
    [InlineData(1200, 800, 3, 160, 107)]
    [InlineData(1200, 800, 6, 107, 160)]
    // The reduced decode of this one is 320x177, which on its own would fit as 160x88.
    [InlineData(1280, 709, 1, 160, 89)]
    [InlineData(1283, 855, 8, 107, 160)]
    public async Task LargeJpeg_IsDecodedAtReducedSize_AndKeepsTheSizeOfAFullDecode(int width, int height, int orientation, int expectedWidth, int expectedHeight)
    {
        var codec = new RecordingCodec();
        var data = TestImages.Encode(LeftRight(width, height), "jpeg", quality: 90, orientation: orientation);

        var thumbnail = await WriteAsync(codec, new MemoryStream(data), ImageOutput.Png);

        Assert.True(codec.LoadedWidth <= width / 2 + 1, $"Decoded {codec.LoadedWidth} of {width} pixels across.");
        Assert.Equal((expectedWidth, expectedHeight), (thumbnail.Width, thumbnail.Height));
        // The red left half of the stored pixels, where the orientation puts it.
        var (red, blue) = orientation switch
        {
            3 => (thumbnail[expectedWidth - 5, 5], thumbnail[5, 5]),
            6 => (thumbnail[5, 5], thumbnail[5, expectedHeight - 5]),
            8 => (thumbnail[5, expectedHeight - 5], thumbnail[5, 5]),
            _ => (thumbnail[5, 5], thumbnail[expectedWidth - 5, 5]),
        };
        Assert.True(red.R > 200 && red.B < 50, $"Expected red, found {red}.");
        Assert.True(blue.B > 200 && blue.R < 50, $"Expected blue, found {blue}.");
    }

    [Fact]
    public async Task RotatedJpeg_IsDecodedAtTheSmallestSizeThatFitsTheStoredPixels()
    {
        var codec = new RecordingCodec();
        var data = TestImages.Encode(LeftRight(1280, 1000), "jpeg", orientation: 6);

        var thumbnail = await WriteAsync(codec, new MemoryStream(data), ImageOutput.Png);

        // 1/8 covers the 160x125 that the stored pixels need; comparing with the upright 125x160 would stop at 1/4.
        Assert.Equal(160, codec.LoadedWidth);
        Assert.Equal((125, 160), (thumbnail.Width, thumbnail.Height));
    }

    [Theory]
    [InlineData("jpeg", 100, 60, 100, 60)]
    [InlineData("jpeg", 160, 160, 160, 160)]
    [InlineData("jpeg", 170, 100, 160, 94)]
    [InlineData("png", 600, 400, 160, 107)]
    [InlineData("webp", 600, 400, 160, 107)]
    [InlineData("gif", 600, 400, 160, 107)]
    [InlineData("tiff", 600, 400, 160, 107)]
    public async Task ImageThatCannotBeReduced_IsDecodedInFull(string format, int width, int height, int expectedWidth, int expectedHeight)
    {
        var codec = new RecordingCodec();
        var data = TestImages.Encode(LeftRight(width, height), format);

        var thumbnail = await WriteAsync(codec, new MemoryStream(data), ImageOutput.Png);

        Assert.Equal(width, codec.LoadedWidth);
        Assert.Equal((expectedWidth, expectedHeight), (thumbnail.Width, thumbnail.Height));
        // Only a JPEG is worth reading twice.
        Assert.Equal(format == "jpeg", codec.Identified);
    }

    [Fact]
    public async Task SourceThatWasAlreadyRead_IsReadFromTheStart()
    {
        var stream = new MemoryStream(TestImages.Encode(LeftRight(1200, 800), "jpeg"));
        stream.Position = 12;

        var thumbnail = await WriteAsync(new RecordingCodec(), stream, ImageOutput.Jpeg(80));

        Assert.Equal((160, 107), (thumbnail.Width, thumbnail.Height));
    }

    [Fact]
    public async Task SourceThatCannotSeek_IsAccepted()
    {
        var data = TestImages.Encode(LeftRight(1200, 800), "jpeg");
        await using var stream = PipeReader.Create(new MemoryStream(data)).AsStream();
        Assert.False(stream.CanSeek);

        var thumbnail = await WriteAsync(new RecordingCodec(), stream, ImageOutput.Png);

        Assert.Equal((160, 107), (thumbnail.Width, thumbnail.Height));
    }

    [Fact]
    public async Task UnreadableSource_ThrowsADecodeException_SoTheCallerCanFallBack()
    {
        await Assert.ThrowsAnyAsync<ImageDecodeException>(() => WriteAsync(new RecordingCodec(), new MemoryStream(new byte[500]), ImageOutput.Png));
    }

    private static async Task<PixelBuffer<Rgba32>> WriteAsync(IImageCodec codec, Stream source, ImageOutput output)
    {
        using var destination = new MemoryStream();
        await ThumbnailService.WriteImageThumbnailAsync(codec, source, destination, MaxDimension, output, TestContext.Current.CancellationToken);
        destination.Position = 0;
        return ImageCodec.Default.DecodePixels<Rgba32>(destination);
    }

    private static PixelBuffer<Rgba32> LeftRight(int width, int height)
    {
        var pixels = new PixelBuffer<Rgba32>(width, height);
        for (var i = 0; i < pixels.Pixels.Length; i++)
            pixels.Pixels[i] = i % width < width / 2 ? Red : Blue;
        return pixels;
    }

    /// <summary>The real codec, which also notes how it was used.</summary>
    private sealed class RecordingCodec : IImageCodec
    {
        public int LoadedWidth { get; private set; }
        public bool Identified { get; private set; }

        public async Task<ILoadedImage> LoadAsync(Stream stream, ImageLoadOptions options = default, CancellationToken cancellationToken = default)
        {
            var image = await ImageCodec.Default.LoadAsync(stream, options, cancellationToken);
            LoadedWidth = image.Width;
            return image;
        }

        public ImageHeader Identify(Stream stream)
        {
            Identified = true;
            return ImageCodec.Default.Identify(stream);
        }

        public Task<ImageHeader> IdentifyAsync(Stream stream, CancellationToken cancellationToken = default) => ImageCodec.Default.IdentifyAsync(stream, cancellationToken);
        public PixelBuffer<TPixel> DecodePixels<TPixel>(Stream stream) where TPixel : unmanaged, IPixel<TPixel> => ImageCodec.Default.DecodePixels<TPixel>(stream);
        public ILoadedImage FromPixels(PixelBuffer<Rgba32> pixels) => ImageCodec.Default.FromPixels(pixels);
    }
}
