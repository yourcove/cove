using System.IO.Pipelines;
using Cove.Api.Imaging;
using Cove.Api.Services;
using Cove.Core.Entities;

namespace Cove.Tests;

public sealed class DetectionCropRendererTests
{
    private static readonly Rgba32 Marker = new(230, 30, 30);
    private static readonly Rgba32 Background = new(30, 60, 200);

    [Theory]
    // The crop is 720 pixels wide: 1/2 leaves 360 for a crop of 320, 1/4 would leave too few.
    [InlineData(320, 1200)]
    [InlineData(160, 600)]
    [InlineData(64, 300)]
    // No reduction leaves enough pixels.
    [InlineData(640, 2400)]
    public async Task LargeJpeg_IsDecodedOnlyAsLargeAsTheCropNeeds(int maximum, int expectedLoadedWidth)
    {
        var codec = new RecordingImageCodec();

        var crop = await RenderAsync(codec, Photo("jpeg"), UprightBox(), maximum);

        Assert.Equal(expectedLoadedWidth, codec.LoadedWidth);
        Assert.Equal((maximum, maximum), (crop.Width, crop.Height));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(3)]
    [InlineData(4)]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(7)]
    [InlineData(8)]
    public async Task ReducedJpeg_IsCutInTheSamePlaceAsAFullDecode(int orientation)
    {
        // A stream that cannot seek is always decoded in full.
        var data = Photo("jpeg", orientation);
        var detection = OrientedBox(orientation);
        var codec = new RecordingImageCodec();
        var reduced = await RenderAsync(codec, data, detection, 160);
        await using var stream = PipeReader.Create(new MemoryStream(data)).AsStream();
        var full = await RenderAsync(ImageCodec.Default, stream, detection, 160);

        Assert.True(codec.LoadedWidth < 2400);
        AssertCutInTheSamePlace(full, reduced);
    }

    [Fact]
    public async Task PixelBoxOfAFrame_IsScaledToTheFullSize()
    {
        var detection = UprightBox();
        (detection.X, detection.Y, detection.W, detection.H) = (detection.X * 1200, detection.Y * 800, detection.W * 1200, detection.H * 800);
        (detection.FrameWidth, detection.FrameHeight) = (1200, 800);

        var expected = await RenderAsync(ImageCodec.Default, Photo("jpeg"), UprightBox(), 160);
        var actual = await RenderAsync(ImageCodec.Default, Photo("jpeg"), detection, 160);

        AssertCutInTheSamePlace(expected, actual);
    }

    [Theory]
    [InlineData("png")]
    [InlineData("webp")]
    public async Task OtherFormats_AreDecodedInFull(string format)
    {
        var codec = new RecordingImageCodec();

        var crop = await RenderAsync(codec, Photo(format), UprightBox(), 160);

        Assert.False(codec.Identified);
        Assert.Equal(2400, codec.LoadedWidth);
        Assert.Equal((160, 160), (crop.Width, crop.Height));
        Assert.True(MarkerShare(crop) is > 0.2 and < 0.5);
    }

    [Fact]
    public async Task CropSmallerThanTheMaximum_KeepsItsSize()
    {
        var detection = new Detection { X = 0.5f, Y = 0.5f, W = 0.05f, H = 0.05f };

        var crop = await RenderAsync(ImageCodec.Default, Photo("jpeg"), detection, 640);

        // 2400 * 0.05 * 1.8, rounded up from the box's whole pixels.
        Assert.InRange(crop.Width, 216, 218);
        Assert.Equal(crop.Width, crop.Height);
    }

    [Fact]
    public async Task EmptyBoxOrUnreadableImage_GivesNoCrop()
    {
        var cancellation = TestContext.Current.CancellationToken;

        Assert.Null(await DetectionCropRenderer.RenderAsync(new Detection(), new MemoryStream(Photo("jpeg")), cancellationToken: cancellation));
        Assert.Null(await DetectionCropRenderer.RenderAsync(UprightBox(), new MemoryStream([0xFF, 0xD8, 0xFF, 1, 2, 3]), cancellationToken: cancellation));
    }

    /// <summary>The marker covers the detection, so its edges show where a crop was cut. Rounding may move them by a pixel.</summary>
    private static void AssertCutInTheSamePlace(PixelBuffer<Rgba32> expected, PixelBuffer<Rgba32> actual)
    {
        Assert.Equal((expected.Width, expected.Height), (actual.Width, actual.Height));
        Assert.True(MarkerShare(expected) is > 0.2 and < 0.5, $"The marker covers {MarkerShare(expected):P0}.");
        var different = expected.Pixels.Zip(actual.Pixels).Count(pair => IsMarker(pair.First) != IsMarker(pair.Second));
        Assert.True(different < expected.Pixels.Length * 0.02, $"{different} of {expected.Pixels.Length} pixels are on another side of an edge.");
    }

    /// <summary>A box of 400x400 pixels at (1500, 300) in the 2400x1600 photo.</summary>
    private static Detection UprightBox() => Box(1500, 300, 400, 400, 2400, 1600);

    /// <summary>The same stored pixels as <see cref="UprightBox"/>, where the orientation shows them.</summary>
    private static Detection OrientedBox(int orientation)
    {
        const int w = 2400, h = 1600, x = 1500, y = 300, side = 400;
        return orientation switch
        {
            2 => Box(w - x - side, y, side, side, w, h),
            3 => Box(w - x - side, h - y - side, side, side, w, h),
            4 => Box(x, h - y - side, side, side, w, h),
            5 => Box(y, x, side, side, h, w),
            6 => Box(h - y - side, x, side, side, h, w),
            7 => Box(h - y - side, w - x - side, side, side, h, w),
            8 => Box(y, w - x - side, side, side, h, w),
            _ => Box(x, y, side, side, w, h),
        };
    }

    private static Detection Box(float x, float y, float width, float height, float imageWidth, float imageHeight)
        => new() { X = x / imageWidth, Y = y / imageHeight, W = width / imageWidth, H = height / imageHeight };

    private static byte[] Photo(string format, int orientation = 1)
    {
        var pixels = new PixelBuffer<Rgba32>(2400, 1600);
        for (var i = 0; i < pixels.Pixels.Length; i++)
            pixels.Pixels[i] = i % 2400 is >= 1500 and < 1900 && i / 2400 is >= 300 and < 700 ? Marker : Background;
        return TestImages.Encode(pixels, format, orientation: orientation);
    }

    private static bool IsMarker(Rgba32 pixel) => pixel.R > pixel.B;

    private static double MarkerShare(PixelBuffer<Rgba32> crop) => crop.Pixels.Count(IsMarker) / (double)crop.Pixels.Length;

    private static Task<PixelBuffer<Rgba32>> RenderAsync(IImageCodec codec, byte[] data, Detection detection, int maximum)
        => RenderAsync(codec, new MemoryStream(data), detection, maximum);

    private static async Task<PixelBuffer<Rgba32>> RenderAsync(IImageCodec codec, Stream stream, Detection detection, int maximum)
    {
        await using var crop = await DetectionCropRenderer.RenderAsync(codec, detection, stream, maximum, context: null, TestContext.Current.CancellationToken);
        Assert.NotNull(crop);
        return ImageCodec.Default.DecodePixels<Rgba32>(crop);
    }
}
