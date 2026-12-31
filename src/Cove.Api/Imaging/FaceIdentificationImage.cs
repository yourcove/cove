using System.Net;
using Cove.Core.DTOs;
using Cove.Core.Interfaces;
using NetVips;

namespace Cove.Api.Imaging;

internal static class FaceIdentificationImage
{
    // Tight crops can leave the detector too little context. Limit the added pixels for large uploads.
    public static byte[] AddBorder(byte[] jpeg, out PixelRect original)
    {
        using var source = Image.NewFromBuffer(jpeg);
        var x = Math.Clamp(source.Width * 3 / 4, 1, 1024);
        var y = Math.Clamp(source.Height * 3 / 4, 1, 1024);
        original = new PixelRect(x, y, source.Width, source.Height);
        using var padded = source.Embed(x, y, source.Width + 2 * x, source.Height + 2 * y,
            extend: Enums.Extend.Background, background: [128]);
        return padded.JpegsaveBuffer(q: 95, keep: Enums.ForeignKeep.None);
    }

    public static IReadOnlyList<FaceProbe> RemoveBorder(IReadOnlyList<FaceProbe> probes, PixelRect original)
    {
        var mapped = new List<FaceProbe>(probes.Count);
        foreach (var probe in probes)
        {
            var (x, y, w, h) = probe.BoundingBox;
            var box = PixelRect.Intersect(original, new PixelRect(x, y, w, h));
            if (!box.IsEmpty)
                mapped.Add(probe with { BoundingBox = new FaceBox(box.X - original.X, box.Y - original.Y, box.Width, box.Height) });
        }
        return mapped;
    }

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
