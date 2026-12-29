using Cove.Api.Imaging;

namespace Cove.Tests;

/// <summary>The real codec, which also notes how it was used.</summary>
internal sealed class RecordingImageCodec : IImageCodec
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
