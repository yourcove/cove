using System.Net;
using Cove.Core.DTOs;
using NetVips;

namespace Cove.Api.Imaging;

internal static class FaceIdentificationImage
{
    public static byte[] Render(byte[] jpeg, IReadOnlyList<IdentifiedFaceDto> faces)
    {
        if (faces.Count == 0) return jpeg;
        using var source = Image.NewFromBuffer(jpeg);
        using var rgb = source.Colourspace(Enums.Interpretation.Srgb);
        var size = Math.Clamp(rgb.Width / 55, 12, 48);
        using var result = rgb.Mutate(canvas =>
        {
            foreach (var face in faces)
            {
                var (x, y, w, h) = face.BoundingBox;
                var top = face.Matches.FirstOrDefault();
                double[] color = top is null ? [255, 190, 60] : [50, 240, 160];
                for (var i = 0; i < Math.Min(size / 5, Math.Min(w, h) / 2); i++)
                    canvas.DrawRect(color, x + i, y + i, w - i * 2, h - i * 2);
                var label = top is null ? "Unknown" : FormattableString.Invariant($"{top.PerformerName}  {top.Similarity:F2}");
                using var mask = Image.Text(WebUtility.HtmlEncode(label), font: $"sans {size}");
                var left = Math.Clamp(x, 0, Math.Max(0, rgb.Width - mask.Width - 8));
                var above = y - mask.Height - 8;
                var row = above >= 0 ? above : y;
                canvas.DrawRect(color, left, row, mask.Width + 8, mask.Height + 8, fill: true);
                canvas.DrawMask([0, 0, 0], mask, left + 4, row + 4);
            }
        });
        return result.JpegsaveBuffer(q: 92, keep: Enums.ForeignKeep.None);
    }
}
