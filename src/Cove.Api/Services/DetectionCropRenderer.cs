using Cove.Core.Entities;
using Cove.Api.Imaging;

namespace Cove.Api.Services;

public static class DetectionCropRenderer
{
    public const double DefaultContext = 1.8;

    public static Task<MemoryStream?> RenderAsync(
        Detection detection,
        Stream sourceStream,
        int? maxDimension = null,
        double? context = null,
        CancellationToken cancellationToken = default)
        => RenderAsync(ImageCodec.Default, detection, sourceStream, maxDimension, context, cancellationToken);

    internal static async Task<MemoryStream?> RenderAsync(
        IImageCodec codec,
        Detection detection,
        Stream sourceStream,
        int? maxDimension,
        double? context,
        CancellationToken cancellationToken)
    {
        try
        {
            var maximum = Math.Clamp(maxDimension.GetValueOrDefault(640), 64, 2048);
            var header = await ReducedDecode.ReadHeaderAsync(codec, sourceStream, cancellationToken);
            // The full size decides what is cut, so the crop does not depend on a reduced decode.
            var crop = header is null ? null : BuildRectangle(header.DisplaySize, detection, context);
            ImageLoadOptions options = default;
            // The whole image has to stay large enough for the part that is cut from it.
            if (header is not null && crop is { } wanted && wanted.Width > maximum)
                options = ReducedDecode.ToFit(header, Scale(header.DisplaySize, (double)maximum / wanted.Width));

            using var image = await codec.LoadAsync(sourceStream, options, cancellationToken);
            image.AutoOrient();

            var decodedSize = new PixelSize(image.Width, image.Height);
            var fullSize = header?.DisplaySize ?? decodedSize;
            crop ??= BuildRectangle(fullSize, detection, context);
            if (crop is not { } rectangle)
                return null;

            image.Crop(MapToDecoded(rectangle, fullSize, decodedSize));
            if (rectangle.Width > maximum)
                image.Resize(new PixelSize(maximum, maximum));

            var output = new MemoryStream();
            await image.SaveAsync(output, ImageOutput.Jpeg(88), cancellationToken);
            output.Position = 0;
            return output;
        }
        catch when (!cancellationToken.IsCancellationRequested)
        {
            return null;
        }
    }

    private static PixelSize Scale(PixelSize size, double factor)
        => new((int)Math.Ceiling(size.Width * factor), (int)Math.Ceiling(size.Height * factor));

    private static PixelRect MapToDecoded(PixelRect rectangle, PixelSize full, PixelSize decoded)
    {
        if (decoded == full)
            return rectangle;

        var scaleX = (double)decoded.Width / full.Width;
        var scaleY = (double)decoded.Height / full.Height;
        var width = (int)Math.Round(rectangle.Width * scaleX);
        var height = (int)Math.Round(rectangle.Height * scaleY);
        return new PixelRect(
            Clamp((int)Math.Round(rectangle.X * scaleX), 0, decoded.Width - width),
            Clamp((int)Math.Round(rectangle.Y * scaleY), 0, decoded.Height - height),
            width,
            height);
    }

    /// <summary>The square to cut around the detection.</summary>
    private static PixelRect? BuildRectangle(PixelSize image, Detection detection, double? context)
    {
        var (imageWidth, imageHeight) = image;
        if (imageWidth <= 0 || imageHeight <= 0 || detection.W <= 0 || detection.H <= 0)
            return null;

        var normalized = detection.X >= 0
            && detection.Y >= 0
            && detection.X <= 1.000001f
            && detection.Y <= 1.000001f
            && detection.W <= 1.000001f
            && detection.H <= 1.000001f;
        var x = (double)detection.X;
        var y = (double)detection.Y;
        var width = (double)detection.W;
        var height = (double)detection.H;
        if (normalized)
        {
            x *= imageWidth;
            width *= imageWidth;
            y *= imageHeight;
            height *= imageHeight;
        }
        else if (detection.FrameWidth > 0 && detection.FrameHeight > 0)
        {
            x = x / detection.FrameWidth * imageWidth;
            width = width / detection.FrameWidth * imageWidth;
            y = y / detection.FrameHeight * imageHeight;
            height = height / detection.FrameHeight * imageHeight;
        }

        var left = Clamp((int)Math.Floor(x), 0, imageWidth - 1);
        var top = Clamp((int)Math.Floor(y), 0, imageHeight - 1);
        var right = Clamp((int)Math.Ceiling(x + width), left + 1, imageWidth);
        var bottom = Clamp((int)Math.Ceiling(y + height), top + 1, imageHeight);
        var boxWidth = Math.Max(1, right - left);
        var boxHeight = Math.Max(1, bottom - top);
        var contextScale = Math.Clamp(context ?? DefaultContext, 1.0, 4.0);
        var side = Math.Clamp((int)Math.Ceiling(Math.Max(boxWidth, boxHeight) * contextScale), 1, Math.Min(imageWidth, imageHeight));
        var headroomFactor = Math.Clamp((contextScale - 1.0) / (DefaultContext - 1.0), 0.0, 1.0);
        var centerX = left + boxWidth / 2.0;
        var centerY = top + boxHeight / 2.0 - boxHeight * 0.1 * headroomFactor;
        var cropLeft = Clamp((int)Math.Round(centerX - side / 2.0), 0, Math.Max(0, imageWidth - side));
        var cropTop = Clamp((int)Math.Round(centerY - side / 2.0), 0, Math.Max(0, imageHeight - side));
        return new PixelRect(cropLeft, cropTop, side, side);
    }

    private static int Clamp(int value, int min, int max)
        => value < min ? min : value > max ? max : value;
}
