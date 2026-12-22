using System.Text;
using System.Text.Json;
using Cove.Core.Interfaces;

namespace Cove.Api.Services;

/// <summary>
/// The ffmpeg and ffprobe paths stored in cove-config.json. They choose which program Cove runs, so only
/// the operator may set them: through startup configuration (environment, command line or appsettings) or
/// by editing the file. Every write Cove makes to the file keeps the values it already holds.
/// </summary>
internal sealed record SavedFfmpegPaths(string? Ffmpeg, string? Ffprobe)
{
    private const string FfmpegProperty = "ffmpegPath";
    private const string FfprobeProperty = "ffprobePath";

    public static readonly SavedFfmpegPaths None = new(null, null);

    /// <summary>Read the paths from a config file. A missing file holds none; a malformed one returns null.</summary>
    public static SavedFfmpegPaths? TryRead(string configPath)
    {
        if (!File.Exists(configPath))
            return None;
        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(configPath));
            return From(document.RootElement);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Use each saved path unless startup configuration sets it. An ffmpeg from startup configuration also
    /// replaces the saved ffprobe, which belongs to the ffmpeg it was saved with.
    /// </summary>
    public void ApplyAtStartup(CoveConfiguration config)
    {
        if (!string.IsNullOrWhiteSpace(config.FfmpegPath))
            return;
        config.FfmpegPath = Ffmpeg;
        if (string.IsNullOrWhiteSpace(config.FfprobePath))
            config.FfprobePath = Ffprobe;
    }

    /// <summary>
    /// Replace the paths in another config file's JSON with these. JSON that already holds the same paths
    /// is returned as it is.
    /// </summary>
    public string ReplaceIn(string json)
    {
        using var document = JsonDocument.Parse(json);
        if (document.RootElement.ValueKind != JsonValueKind.Object)
            throw new JsonException("The config is not a JSON object.");
        if (From(document.RootElement) == this)
            return json;

        using var buffer = new MemoryStream();
        using (var writer = new Utf8JsonWriter(buffer, new JsonWriterOptions { Indented = true }))
        {
            writer.WriteStartObject();
            foreach (var property in document.RootElement.EnumerateObject())
            {
                if (!property.NameEquals(FfmpegProperty) && !property.NameEquals(FfprobeProperty))
                    property.WriteTo(writer);
            }
            if (Ffmpeg is not null)
                writer.WriteString(FfmpegProperty, Ffmpeg);
            if (Ffprobe is not null)
                writer.WriteString(FfprobeProperty, Ffprobe);
            writer.WriteEndObject();
        }
        return Encoding.UTF8.GetString(buffer.ToArray());
    }

    private static SavedFfmpegPaths From(JsonElement root) => new(ReadPath(root, FfmpegProperty), ReadPath(root, FfprobeProperty));

    private static string? ReadPath(JsonElement root, string property)
        => root.ValueKind == JsonValueKind.Object
           && root.TryGetProperty(property, out var value)
           && value.ValueKind == JsonValueKind.String
           && value.GetString() is { } path
           && !string.IsNullOrWhiteSpace(path)
            ? path
            : null;
}
