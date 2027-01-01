using System.Text.Json;
using Cove.Core.Auth;
using Cove.Core.Interfaces;
using Cove.Data.Services;
using Microsoft.Extensions.Primitives;

namespace Cove.Api.Services;

/// <summary>
/// Keeps the scores of recent face review comparisons, so that paging through a performer's suggestions and
/// switching between the review groups does not compare the same faces again. For previews only: the caller
/// authorizes the reviewer and selects the candidates on every request, and saving links always compares afresh.
/// Any library write ends reuse, because a change to another performer can alter a score without changing the
/// candidates. A write that bypasses <see cref="LibraryWriteSignal"/> is picked up when the entry expires.
/// </summary>
public sealed class FaceReviewPreviewCache(LibraryWriteSignal writes, TimeProvider time)
{
    public const int MaxEntries = 32;

    /// <summary>The most candidate faces kept over all entries together: several megabytes of scores.</summary>
    public const int MaxFaces = 100_000;

    private static readonly TimeSpan Lifetime = TimeSpan.FromSeconds(60);

    private readonly Lock _gate = new();
    // The least recently used entry comes first.
    private readonly List<Entry> _entries = [];

    /// <summary>Take the token before reading the candidates, so a write during the read or the comparison is noticed.</summary>
    public IChangeToken GetChangeToken() => writes.GetChangeToken();

    /// <summary>Reports a committed evidence write that the context's interceptor does not see, such as a bulk update.</summary>
    public void SignalWrite() => writes.Signal();

    public async Task<IReadOnlyDictionary<int, FaceReviewSupport>> CompareAsync(
        IFaceReviewEvidenceProvider provider, CovePrincipal reviewer, int performerId, int[] candidateIds,
        IChangeToken writeToken, CancellationToken ct)
    {
        var reviewerId = reviewer.UserId ?? throw new ArgumentException("A reviewer needs a user account.", nameof(reviewer));
        var key = new Key(reviewerId, performerId, DescribeAccess(reviewer));
        // Every candidate counts, also one without support: its missing score is part of the answer.
        var sortedIds = candidateIds.Order().ToArray();

        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            RemoveUnusable();
            // After a write during the selection, the candidates may be older than a comparison kept since.
            var index = writeToken.HasChanged ? -1 : FindIndex(key, provider, sortedIds);
            if (index >= 0)
            {
                var entry = _entries[index];
                _entries.RemoveAt(index);
                _entries.Add(entry);
                return entry.Scores;
            }
        }

        var compared = await provider.CompareAsync(performerId, reviewerId, candidateIds, ct);
        ct.ThrowIfCancellationRequested();

        // Copied, because the provider's dictionary can be a type of its extension and keep that loaded.
        var scores = new Dictionary<int, FaceReviewSupport>();
        foreach (var id in sortedIds)
        {
            if (compared.TryGetValue(id, out var support))
                scores[id] = support;
        }

        if (sortedIds.Length > MaxFaces)
            return scores;

        lock (_gate)
        {
            ct.ThrowIfCancellationRequested();
            RemoveUnusable();
            if (writeToken.HasChanged)
                return scores;

            // An identical request may have finished meanwhile.
            var index = FindIndex(key, provider, sortedIds);
            if (index >= 0)
                _entries.RemoveAt(index);
            _entries.Add(new Entry(key, new WeakReference<IFaceReviewEvidenceProvider>(provider), sortedIds, scores, writeToken, time.GetTimestamp()));
            while (_entries.Count > MaxEntries || _entries.Sum(entry => entry.CandidateIds.Length) > MaxFaces)
                _entries.RemoveAt(0);
        }

        return scores;
    }

    private void RemoveUnusable()
        => _entries.RemoveAll(entry => entry.WriteToken.HasChanged
            || time.GetElapsedTime(entry.StoredAt) >= Lifetime
            || !entry.Provider.TryGetTarget(out _));

    private int FindIndex(Key key, IFaceReviewEvidenceProvider provider, int[] sortedIds)
        => _entries.FindIndex(entry => entry.Key == key
            && entry.Provider.TryGetTarget(out var stored) && ReferenceEquals(stored, provider)
            && entry.CandidateIds.AsSpan().SequenceEqual(sortedIds));

    /// <summary>Everything besides the user that decides what this reviewer may see.</summary>
    private static string DescribeAccess(CovePrincipal reviewer) => JsonSerializer.Serialize(new
    {
        reviewer.Kind,
        reviewer.TokenId,
        Roles = reviewer.Roles.Order(StringComparer.Ordinal),
        Permissions = reviewer.Permissions.Order(StringComparer.Ordinal),
        Restricted = reviewer.ReadRestrictedEntityKinds.Order(StringComparer.Ordinal),
        Granted = reviewer.ReadGrantedEntityKinds.Order(StringComparer.Ordinal),
    });

    private readonly record struct Key(int ReviewerId, int PerformerId, string Access);

    // The provider is held weakly, so an entry does not keep an unloaded extension in memory.
    private sealed record Entry(
        Key Key, WeakReference<IFaceReviewEvidenceProvider> Provider, int[] CandidateIds,
        IReadOnlyDictionary<int, FaceReviewSupport> Scores, IChangeToken WriteToken, long StoredAt);
}
