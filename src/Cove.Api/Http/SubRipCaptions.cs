using System.Text;
using System.Text.RegularExpressions;

namespace Cove.Api.Http;

internal static partial class SubRipCaptions
{
    // WebVTT accepts SRT cue numbers as identifiers. Only timing lines need decimal points.
    [GeneratedRegex(@"^\s*([0-9]{2,}:[0-9]{2}:[0-9]{2}),([0-9]{3})\s*-->\s*([0-9]{2,}:[0-9]{2}:[0-9]{2}),([0-9]{3})\b")]
    private static partial Regex TimingLine();

    internal static async Task WriteWebVttAsync(Stream source, Stream destination, CancellationToken ct)
    {
        using var reader = new StreamReader(source, leaveOpen: true);
        await using var writer = new StreamWriter(destination, new UTF8Encoding(false), leaveOpen: true) { NewLine = "\n" };
        await writer.WriteAsync("WEBVTT\n\n".AsMemory(), ct);
        while (await reader.ReadLineAsync(ct) is { } line)
        {
            var cue = TimingLine().Replace(line, "$1.$2 --> $3.$4");
            await writer.WriteLineAsync(cue.AsMemory(), ct);
        }
    }
}
