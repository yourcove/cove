using System.Runtime.CompilerServices;
using System.Text.Json;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services.Health.Checks;

/// <summary>
/// Videos whose generated cover, preview or sprite is absent. Which asset kinds count is an option
/// because libraries that never generate previews should not be flooded with findings.
/// </summary>
internal sealed class MissingAssetsHealthCheck(IThumbnailService thumbnails) : IHealthCheck
{
    public const string MissingAssetsCode = "missing-assets";
    public const string GenerationFailedCode = "asset-generation-failed";
    public const string AssetKindsOption = "assetKinds";
    public const string Cover = "cover";
    public const string Preview = "preview";
    public const string Sprite = "sprite";
    internal static readonly string[] AllAssetKinds = [Cover, Preview, Sprite];
    internal static readonly string[] Fixes = [HealthFixIds.RegenerateAssets, HealthFixIds.Ignore];

    public HealthCheckDescriptor Descriptor { get; } = new(
        HealthCheckIds.MissingAssets,
        "Missing generated assets",
        "Videos whose cover, preview or sprite sheet has not been generated, or whose generation failed.",
        [HealthEntityKinds.Video],
        Fixes);

    // Member-initialized (not a positional record) so EF can compose the paging filter over the projection.
    private sealed class Candidate
    {
        public int VideoId { get; init; }
        public string? ImageBlobId { get; init; }
        public required string Path { get; init; }
    }

    public async IAsyncEnumerable<HealthFinding> ExecuteAsync(HealthCheckContext context, IJobProgress progress, [EnumeratorCancellation] CancellationToken ct)
    {
        var kinds = ParseKinds(context.Option(AssetKindsOption));
        var query = context.Db.Videos.AsNoTracking()
            .Where(video => video.ParentVideoId == null && video.Files.Any(file => file.ZipFileId == null))
            .Select(video => new Candidate { VideoId = video.Id, ImageBlobId = video.ImageBlobId, Path = video.Files.Where(file => file.ZipFileId == null).OrderBy(file => file.Id).Select(file => file.Path).First() });
        var total = await query.CountAsync(ct);
        int? afterId = null;
        var checkedCount = 0;
        while (true)
        {
            ct.ThrowIfCancellationRequested();
            var page = await query.Where(video => afterId == null || video.VideoId > afterId)
                .OrderBy(video => video.VideoId).Take(LibraryFileInspector.BatchSize).ToListAsync(ct);
            if (page.Count == 0) break;
            afterId = page[^1].VideoId;
            foreach (var candidate in page)
            {
                if (!context.InScope(candidate.Path)) continue;
                var finding = Inspect(candidate, kinds);
                if (finding is not null) yield return finding;
            }
            checkedCount += page.Count;
            progress.Report((double)checkedCount / Math.Max(total, 1), $"Checking generated assets ({checkedCount}/{total})");
        }
    }

    internal static string[] ParseKinds(string? option)
    {
        var kinds = (option ?? string.Empty).Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Select(kind => kind.ToLowerInvariant()).Where(AllAssetKinds.Contains).Distinct().ToArray();
        return kinds.Length == 0 ? AllAssetKinds : kinds;
    }

    private HealthFinding? Inspect(Candidate candidate, string[] kinds)
    {
        var missing = MissingKinds(candidate.VideoId, candidate.ImageBlobId, kinds);
        if (missing.Count == 0) return null;
        return new HealthFinding(HealthEntityKinds.Video, candidate.VideoId, 0, MissingAssetsCode, candidate.Path,
            $"Missing {string.Join(", ", missing)}.", SerializeKinds(missing), Fixes);
    }

    internal List<string> MissingKinds(int videoId, string? imageBlobId, IReadOnlyList<string> kinds)
    {
        var missing = new List<string>();
        // A custom cover image replaces the generated thumbnail.
        if (kinds.Contains(Cover) && string.IsNullOrWhiteSpace(imageBlobId) && !File.Exists(thumbnails.GetThumbnailPathForVideo(videoId)))
            missing.Add(Cover);
        if (kinds.Contains(Preview) && !File.Exists(thumbnails.GetPreviewPath(videoId)))
            missing.Add(Preview);
        if (kinds.Contains(Sprite) && (!File.Exists(thumbnails.GetSpritePath(videoId)) || !File.Exists(thumbnails.GetSpriteVttPath(videoId))))
            missing.Add(Sprite);
        return missing;
    }

    internal static string SerializeKinds(IEnumerable<string> kinds)
        => JsonSerializer.Serialize(AllAssetKinds.ToDictionary(kind => kind, kinds.Contains));

    internal static IReadOnlyList<string> DeserializeKinds(string? dataJson)
    {
        if (string.IsNullOrWhiteSpace(dataJson)) return AllAssetKinds;
        try
        {
            var flags = JsonSerializer.Deserialize<Dictionary<string, bool>>(dataJson);
            return flags is null ? AllAssetKinds : AllAssetKinds.Where(kind => flags.TryGetValue(kind, out var set) && set).ToArray();
        }
        catch (JsonException)
        {
            return AllAssetKinds;
        }
    }

    /// <summary>Only whole-catalog runs may close missing-asset issues; failed-generation issues close through regeneration or a re-probe.</summary>
    public IReadOnlyCollection<string>? ClosableCodes(HealthCheckContext context)
        => ParseKinds(context.Option(AssetKindsOption)).Length == AllAssetKinds.Length ? [MissingAssetsCode] : [];

    public async Task<HealthFinding?> ReprobeAsync(HealthCheckContext context, FileHealthIssue issue, CancellationToken ct)
    {
        var candidate = await context.Db.Videos.AsNoTracking()
            .Where(video => video.Id == issue.EntityId && video.ParentVideoId == null && video.Files.Any(file => file.ZipFileId == null))
            .Select(video => new Candidate { VideoId = video.Id, ImageBlobId = video.ImageBlobId, Path = video.Files.Where(file => file.ZipFileId == null).OrderBy(file => file.Id).Select(file => file.Path).First() })
            .FirstOrDefaultAsync(ct);
        if (candidate is null) return null;
        // A failed generation is re-checked against the kinds that were requested when it failed.
        var kinds = issue.Code == GenerationFailedCode ? DeserializeKinds(issue.DataJson) : ParseKinds(context.Option(AssetKindsOption));
        var missing = MissingKinds(candidate.VideoId, candidate.ImageBlobId, kinds);
        if (missing.Count == 0) return null;
        return new HealthFinding(HealthEntityKinds.Video, candidate.VideoId, 0, issue.Code, candidate.Path,
            $"Missing {string.Join(", ", missing)}.", SerializeKinds(missing), Fixes);
    }
}
