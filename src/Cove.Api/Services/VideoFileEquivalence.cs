using Cove.Core.Entities;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services;

/// <summary>
/// Decides whether two video files carry the same timeline, so that anything bound to one file's
/// timeline (user markers, timed group items) lands on the right frames of the other. The merge and
/// the set-as-primary flow share these pieces; set-as-primary also samples frames (VideoTimelineCheck).
/// </summary>
public static class VideoFileEquivalence
{
    public const int EquivalentPhashDistance = 8;
    public const double EquivalentDurationToleranceSeconds = 1;

    /// <summary>Both hashes known and close, and the running times within tolerance.</summary>
    public static bool AreEquivalent(double sourceDuration, string? sourcePhash, double targetDuration, string? targetPhash)
        => !string.IsNullOrWhiteSpace(sourcePhash) && !string.IsNullOrWhiteSpace(targetPhash)
            && MetadataServerService.ComputePhashHammingDistance(sourcePhash, targetPhash) <= EquivalentPhashDistance
            && SameLength(sourceDuration, targetDuration);

    /// <summary>
    /// <see cref="AreEquivalent"/> when both hashes are known; otherwise the running times alone decide,
    /// so a merge never throws timeline items away just because a file was never fingerprinted.
    /// </summary>
    public static bool AreEquivalentOrSameLength(double sourceDuration, string? sourcePhash, double targetDuration, string? targetPhash)
        => string.IsNullOrWhiteSpace(sourcePhash) || string.IsNullOrWhiteSpace(targetPhash)
            ? SameLength(sourceDuration, targetDuration)
            : AreEquivalent(sourceDuration, sourcePhash, targetDuration, targetPhash);

    /// <summary>
    /// The perceptual hash stored for each of the files that has one. Hashes are never computed here:
    /// decoding a file can take minutes.
    /// </summary>
    public static Task<Dictionary<int, string>> LoadStoredPhashesAsync(CoveContext db, IReadOnlyCollection<int> fileIds, CancellationToken ct)
    {
        var ids = fileIds.ToArray();
        return db.FileFingerprints
            .AsNoTracking()
            .Where(fingerprint => ids.Contains(fingerprint.FileId) && fingerprint.Type == "phash" && fingerprint.Value != "")
            .GroupBy(fingerprint => fingerprint.FileId)
            .Select(group => new { FileId = group.Key, Value = group.Min(fingerprint => fingerprint.Value) })
            .ToDictionaryAsync(row => row.FileId, row => row.Value!, ct);
    }

    /// <summary>
    /// True when the two files have the same size and a stored oshash or md5 in common, so they are
    /// treated as the same file and any timeline bound to one fits the other. An oshash covers only the
    /// size and the first and last 64 KiB, which is what scans already rely on to recognise a copy.
    /// Only stored hashes are read.
    /// </summary>
    public static async Task<bool> HoldTheSameBytesAsync(CoveContext db, BaseFileEntity source, BaseFileEntity target, CancellationToken ct)
    {
        if (source.Id == target.Id) return true;
        if (source.Size != target.Size || source.Size <= 0) return false;
        var sourceFileId = source.Id;
        var targetFileId = target.Id;

        var hashes = await db.FileFingerprints.AsNoTracking()
            .Where(fingerprint => (fingerprint.FileId == sourceFileId || fingerprint.FileId == targetFileId)
                && (fingerprint.Type == "oshash" || fingerprint.Type == "md5") && fingerprint.Value != "")
            .Select(fingerprint => new { fingerprint.FileId, fingerprint.Type, fingerprint.Value })
            .ToListAsync(ct);
        return hashes.Where(hash => hash.FileId == sourceFileId)
            .Any(source => hashes.Any(target => target.FileId == targetFileId && target.Type == source.Type
                && string.Equals(target.Value, source.Value, StringComparison.OrdinalIgnoreCase)));
    }

    private static bool SameLength(double sourceDuration, double targetDuration)
        => sourceDuration > 0 && targetDuration > 0
            && Math.Abs(sourceDuration - targetDuration) <= EquivalentDurationToleranceSeconds;
}
