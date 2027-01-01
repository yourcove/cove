using System.Collections.Concurrent;
using Cove.Core.Common;
using Cove.Core.Entities;
using Cove.Data;
using Microsoft.EntityFrameworkCore;

namespace Cove.Api.Services;

/// <summary>
/// The files earlier scans refused to import, held in memory for one scan. A file whose size and modified time still
/// match its rejection is not validated again; one that changed, that a forced rescan looks at, or whose rejection no
/// longer stands (<see cref="StillStandsAsync"/>), is. Verdicts reached during the scan are collected here and written
/// once by <see cref="SaveAsync"/>.
/// </summary>
internal sealed class ScanRejectedFileIndex
{
    private const int SaveBatchSize = 500;
    private readonly Dictionary<string, ScanRejectedFile> _known;
    private readonly Dictionary<string, List<string>> _nativePathsByFolder;
    private readonly bool _matchingEnabled;
    private readonly ConcurrentDictionary<string, ScanRejectedFile> _rejected = new(FilesystemPaths.PathComparer);
    private readonly ConcurrentDictionary<string, byte> _seen = new(FilesystemPaths.PathComparer);
    private readonly ConcurrentDictionary<string, byte> _dropped = new(FilesystemPaths.PathComparer);

    private ScanRejectedFileIndex(IEnumerable<ScanRejectedFile> known, bool matchingEnabled)
    {
        _matchingEnabled = matchingEnabled;
        _known = new Dictionary<string, ScanRejectedFile>(FilesystemPaths.PathComparer);
        _nativePathsByFolder = new Dictionary<string, List<string>>(FilesystemPaths.PathComparer);
        foreach (var file in known)
        {
            if (!_known.TryAdd(file.Path, file))
                continue;
            var folder = ScanPath.GetParentStoredFolderPath(file.Path);
            if (folder == null)
                continue;
            if (!_nativePathsByFolder.TryGetValue(folder, out var paths))
                _nativePathsByFolder[folder] = paths = [];
            paths.Add(FilesystemPaths.ToNativePath(file.Path));
        }
    }

    public int Count => _known.Count;

    /// <param name="matchingEnabled">False for a forced rescan, which validates every file again whatever is remembered.</param>
    public static async Task<ScanRejectedFileIndex> LoadAsync(CoveContext db, bool matchingEnabled, CancellationToken ct)
        => new(await db.ScanRejectedFiles.AsNoTracking().ToListAsync(ct), matchingEnabled);

    /// <summary>
    /// Native paths of the remembered files directly inside a directory. Discovery checks these one by one when it skips
    /// listing a verified directory, so a download that finishes in place is still noticed.
    /// </summary>
    public IReadOnlyList<string> FilesIn(string storedFolderPath)
        => _matchingEnabled && _nativePathsByFolder.TryGetValue(storedFolderPath, out var paths) ? paths : [];

    /// <summary>Whether an earlier scan rejected this path, in whatever state the file was then.</summary>
    public bool IsRemembered(string storedPath) => _known.ContainsKey(storedPath);

    /// <summary>
    /// Notes that discovery found this path and says whether it is still the file that was rejected: same size and the same
    /// modified time. Any difference counts, also an older time, because a replacement copied with its original time is a
    /// different file. An unchanged file whose rejection no longer stands is not reported either, so it is validated again.
    /// </summary>
    public async Task<bool> IsUnchangedRejectionAsync(DiscoveredFile file, CancellationToken ct)
    {
        if (!_known.TryGetValue(file.StoredPath, out var known))
            return false;

        _seen.TryAdd(known.Path, 0);
        return _matchingEnabled && known.Size == file.Size && known.ModTime == StoredModTime(file)
            && await StillStandsAsync(known, file.Path, ct);
    }

    /// <summary>
    /// Whether the rejection of an unchanged file still holds. A later version of Cove can accept a container that an
    /// earlier one called truncated, so that check, which reads only box headers, is repeated. Any other rejection stands
    /// until the file changes, and so does this one when the file cannot be read now.
    /// </summary>
    public static async Task<bool> StillStandsAsync(ScanRejectedFile rejection, string nativePath, CancellationToken ct)
    {
        if (rejection.Reason != ScanFileValidator.IsoBmffTruncatedReason)
            return true;
        try
        {
            return await ScanFileValidator.ValidateDeclaredContainerLengthAsync(nativePath, ct) != null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return true;
        }
    }

    /// <summary>Remembers that the file, as discovery saw it, cannot be imported.</summary>
    public void Reject(DiscoveredFile file, string? reason)
        => Remember(file.StoredPath, file.Size, StoredModTime(file), reason);

    /// <summary>
    /// Notes that the file is outside the library, or its last verdict is void, without a verdict to remember. The entry
    /// matches no state a file can have, so every scan validates the file again until one reaches a verdict, and discovery
    /// looks the file up even where it skips listing the directory or was pointed at the file alone.
    /// </summary>
    public void Retry(DiscoveredFile file, string? reason)
        => Remember(file.StoredPath, ScanRejectedFile.RetrySize, DateTime.UnixEpoch, reason);

    private void Remember(string storedPath, long size, DateTime modTime, string? reason)
    {
        var path = _known.TryGetValue(storedPath, out var known) ? known.Path : storedPath;
        _dropped.TryRemove(path, out _);
        _rejected[path] = new ScanRejectedFile
        {
            Path = path,
            Size = size,
            ModTime = modTime,
            Reason = Truncate(reason),
            RejectedAt = DateTime.UtcNow,
        };
    }

    /// <summary>
    /// The modified time as the filesystem reports it, not rounded to seconds like an imported file's: a same-size
    /// replacement written within the same second has to count as a change. Cut to the microseconds the database keeps,
    /// so the value read back compares equal.
    /// </summary>
    private static DateTime StoredModTime(DiscoveredFile file) => StoredModTime(file.ObservedModTime);

    /// <summary>Whether a file on disk with this size and modified time is still the one the rejection is about.</summary>
    public static bool IsSameFile(ScanRejectedFile rejection, long size, DateTime observedModTime)
        => rejection.Size == size && rejection.ModTime == StoredModTime(observedModTime);

    private static DateTime StoredModTime(DateTime observedModTime)
    {
        var observed = observedModTime.Kind == DateTimeKind.Utc ? observedModTime : observedModTime.ToUniversalTime();
        return new DateTime(observed.Ticks - (observed.Ticks % TimeSpan.TicksPerMicrosecond), DateTimeKind.Utc);
    }

    private static string? Truncate(string? reason)
    {
        const int MaxLength = 500;
        if (reason is not { Length: > MaxLength })
            return reason;
        // Half of a surrogate pair cannot be stored.
        return char.IsHighSurrogate(reason[MaxLength - 1]) ? reason[..(MaxLength - 1)] : reason[..MaxLength];
    }

    /// <summary>Forgets a path that validated or is no longer on disk.</summary>
    public void Forget(string storedPath)
    {
        _rejected.TryRemove(storedPath, out _);
        if (_known.TryGetValue(storedPath, out var known))
            _dropped.TryAdd(known.Path, 0);
    }

    /// <summary>
    /// Writes this scan's verdicts. A remembered path the scan did not find in a directory it listed in full is gone, or
    /// no longer something the scan picks up, and is forgotten too. When File Health could not record the scan's findings,
    /// a verdict must not be kept, because later scans would leave the file alone with nothing reporting it. Each one is
    /// then written as a retry entry instead, so the next scan validates the file again and reports it; entries that are
    /// forgotten or already ask for a retry hide nothing and are written either way.
    /// </summary>
    public async Task SaveAsync(IServiceScopeFactory scopeFactory, DirectoryScanContext directories, bool findingsReported, ILogger logger, CancellationToken ct)
    {
        try
        {
            if (!findingsReported)
            {
                foreach (var unreported in _rejected.Values.Where(file => file.Size != ScanRejectedFile.RetrySize).ToList())
                    Remember(unreported.Path, ScanRejectedFile.RetrySize, DateTime.UnixEpoch, unreported.Reason);
            }

            foreach (var known in _known.Values)
            {
                if (_seen.ContainsKey(known.Path) || _rejected.ContainsKey(known.Path))
                    continue;
                var folder = ScanPath.GetParentStoredFolderPath(known.Path);
                if (folder != null && directories.WasFullyEnumerated(folder))
                    _dropped.TryAdd(known.Path, 0);
            }

            var removals = _dropped.Keys.Where(path => !_rejected.ContainsKey(path)).ToList();
            // The reason counts too: StillStandsAsync decides by it whether the file is validated again.
            var upserts = _rejected.Values
                .Where(file => !_known.TryGetValue(file.Path, out var known) || known.Size != file.Size || known.ModTime != file.ModTime || known.Reason != file.Reason)
                .ToList();
            if (removals.Count == 0 && upserts.Count == 0)
                return;

            await using var scope = scopeFactory.CreateAsyncScope();
            var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
            foreach (var chunk in removals.Chunk(SaveBatchSize))
            {
                var rows = await db.ScanRejectedFiles.Where(file => chunk.Contains(file.Path)).ToListAsync(ct);
                db.ScanRejectedFiles.RemoveRange(rows);
                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }

            foreach (var chunk in upserts.Chunk(SaveBatchSize))
            {
                var paths = chunk.Select(file => file.Path).ToArray();
                var rows = await db.ScanRejectedFiles.Where(file => paths.Contains(file.Path)).ToDictionaryAsync(file => file.Path, ct);
                foreach (var file in chunk)
                {
                    if (rows.TryGetValue(file.Path, out var row))
                    {
                        row.Size = file.Size;
                        row.ModTime = file.ModTime;
                        row.Reason = file.Reason;
                        row.RejectedAt = file.RejectedAt;
                    }
                    else
                    {
                        db.ScanRejectedFiles.Add(file);
                    }
                }

                await db.SaveChangesAsync(ct);
                db.ChangeTracker.Clear();
            }

            logger.LogInformation(
                "Rejected scan files updated: {RememberedCount} remembered, {ForgottenCount} forgotten.",
                upserts.Count,
                removals.Count);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Losing this only costs the next scan a repeat validation.
            logger.LogWarning(ex, "Failed to save the files this scan rejected.");
        }
    }
}
