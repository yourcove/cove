namespace Cove.Api.Imaging;

/// <summary>
/// Helps callers that need only a small version of an image. The codec can decode a JPEG at a reduced
/// size, which takes much less memory and time than decoding all pixels of a large photo to throw most
/// of them away. The caller has to know the size of the image first, to say which size it needs.
/// </summary>
internal static class ReducedDecode
{
    /// <summary>
    /// The header of a JPEG, or null when a reduced decode is not possible. Other formats cannot be
    /// reduced, and reading the header of a GIF or WebP reads the whole file. The stream stays where it was.
    /// </summary>
    public static async Task<ImageHeader?> ReadHeaderAsync(IImageCodec codec, Stream stream, CancellationToken cancellationToken)
    {
        if (!stream.CanSeek)
            return null;

        var start = stream.Position;
        var signature = new byte[3];
        var read = await stream.ReadAtLeastAsync(signature, signature.Length, throwOnEndOfStream: false, cancellationToken);
        stream.Position = start;
        if (read < signature.Length || signature is not [0xFF, 0xD8, 0xFF])
            return null;

        var header = codec.Identify(stream);
        stream.Position = start;
        return header;
    }

    /// <summary>
    /// Asks for an image of at least <paramref name="uprightSize"/>. The codec compares the target with
    /// the pixels as they are stored, before <see cref="ILoadedImage.AutoOrient"/> turns them.
    /// </summary>
    public static ImageLoadOptions ToFit(ImageHeader header, PixelSize uprightSize)
        => new(header.SwapsAxes ? new PixelSize(uprightSize.Height, uprightSize.Width) : uprightSize);
}
