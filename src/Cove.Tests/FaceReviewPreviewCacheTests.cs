using System.Runtime.CompilerServices;
using Cove.Api.Services;
using Cove.Core.Auth;
using Cove.Core.Entities;
using Cove.Core.Interfaces;
using Cove.Data.Services;
using PermissionKeys = Cove.Core.Auth.Permissions;

namespace Cove.Tests;

public sealed class FaceReviewPreviewCacheTests
{
    private readonly LibraryWriteSignal _writes = new();
    private readonly Clock _clock = new();
    private readonly FaceReviewPreviewCache _cache;

    public FaceReviewPreviewCacheTests() => _cache = new FaceReviewPreviewCache(_writes, _clock);

    [Fact]
    public async Task ReusesAComparisonOfTheSameCandidatesInAnyOrder()
    {
        var provider = new Provider();

        var first = await CompareAsync(provider, [3, 1, 2]);
        var second = await CompareAsync(provider, [1, 2, 3]);

        Assert.Equal(1, provider.Calls);
        // Face 2 has no support. It is part of the key but has no score.
        Assert.Equal([1, 3], first.Keys.Order());
        Assert.Equal(first.OrderBy(pair => pair.Key), second.OrderBy(pair => pair.Key));
    }

    [Fact]
    public async Task ComparesAgainWhenAnyPartOfTheKeyDiffers()
    {
        var provider = new Provider();
        await CompareAsync(provider, [1, 3]);

        // Face 2 has no support, so only the candidate IDs tell this set from the first one.
        await CompareAsync(provider, [1, 2, 3]);
        await CompareAsync(provider, [1, 3], performerId: 6);
        await CompareAsync(provider, [1, 3], Reviewer(userId: 8));
        await CompareAsync(provider, [1, 3], Reviewer(roles: ["Limited"]));
        await CompareAsync(provider, [1, 3], Reviewer(permissions: [PermissionKeys.FacesRead]));
        await CompareAsync(provider, [1, 3], Reviewer(tokenId: Guid.NewGuid()));
        await CompareAsync(provider, [1, 3], Reviewer(restricted: [EntityKinds.Face]));
        await CompareAsync(provider, [1, 3], Reviewer(granted: [EntityKinds.Face]));
        Assert.Equal(9, provider.Calls);

        var replacement = new Provider();
        await CompareAsync(replacement, [1, 3]);
        Assert.Equal(1, replacement.Calls);

        await CompareAsync(provider, [1, 3]);
        Assert.Equal(9, provider.Calls);
    }

    [Fact]
    public async Task ExpiresSixtySecondsAfterTheComparisonFinishedEvenWhenItWasReused()
    {
        var provider = new Provider { OnCompare = _ => { _clock.Advance(TimeSpan.FromSeconds(30)); return Task.CompletedTask; } };
        await CompareAsync(provider, [1]);

        _clock.Advance(TimeSpan.FromSeconds(59));
        await CompareAsync(provider, [1]);
        Assert.Equal(1, provider.Calls);

        _clock.Advance(TimeSpan.FromSeconds(1));
        await CompareAsync(provider, [1]);
        Assert.Equal(2, provider.Calls);
    }

    [Fact]
    public async Task ALibraryWriteEndsReuse()
    {
        var provider = new Provider();
        await CompareAsync(provider, [1]);

        _writes.Signal();
        await CompareAsync(provider, [1]);

        Assert.Equal(2, provider.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task DoesNotKeepAComparisonThatAWriteOvertook(bool writeBeforeComparing)
    {
        var provider = new Provider();
        var token = _cache.GetChangeToken();
        // The write lands either between reading the candidates and comparing them, or during the comparison.
        if (writeBeforeComparing)
            _writes.Signal();
        else
            provider.OnCompare = _ => { _writes.Signal(); return Task.CompletedTask; };

        await _cache.CompareAsync(provider, Reviewer(), 5, [1], token, TestContext.Current.CancellationToken);
        provider.OnCompare = null;
        await CompareAsync(provider, [1]);

        Assert.Equal(2, provider.Calls);
    }

    [Fact]
    public async Task ASlowStaleComparisonDoesNotReplaceANewerOne()
    {
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var provider = new Provider { OnCompare = _ => release.Task };
        var slow = CompareAsync(provider, [1]);
        _writes.Signal();
        provider.OnCompare = null;
        provider.Similarity = .9f;
        await CompareAsync(provider, [1]);

        release.SetResult();
        await slow;

        Assert.Equal(.9f, (await CompareAsync(provider, [1]))[1].Similarity);
        Assert.Equal(2, provider.Calls);
    }

    [Fact]
    public async Task ARequestWhoseCandidatesPredateAWriteDoesNotReuseANewerComparison()
    {
        var provider = new Provider();
        var staleToken = _cache.GetChangeToken();
        _writes.Signal();
        await CompareAsync(provider, [1]);

        await _cache.CompareAsync(provider, Reviewer(), 5, [1], staleToken, TestContext.Current.CancellationToken);
        Assert.Equal(2, provider.Calls);

        // The newer comparison is still there for requests that started after the write.
        await CompareAsync(provider, [1]);
        Assert.Equal(2, provider.Calls);
    }

    [Fact]
    public async Task ACancelledRequestDoesNotGetAKeptComparison()
    {
        var provider = new Provider();
        await CompareAsync(provider, [1]);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _cache.CompareAsync(provider, Reviewer(), 5, [1], _cache.GetChangeToken(), new CancellationToken(canceled: true)));

        Assert.Equal(1, provider.Calls);
    }

    [Fact]
    public async Task DoesNotKeepFailedOrCancelledComparisons()
    {
        var provider = new Provider { OnCompare = _ => throw new InvalidOperationException("Failed") };
        await Assert.ThrowsAsync<InvalidOperationException>(() => CompareAsync(provider, [1]));

        // The provider returns a result although the caller has gone.
        using var cancellation = new CancellationTokenSource();
        provider.OnCompare = _ => { cancellation.Cancel(); return Task.CompletedTask; };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
            _cache.CompareAsync(provider, Reviewer(), 5, [1], _cache.GetChangeToken(), cancellation.Token));

        provider.OnCompare = null;
        await CompareAsync(provider, [1]);
        Assert.Equal(3, provider.Calls);
    }

    [Fact]
    public async Task DropsTheLeastRecentlyUsedComparisonWhenFull()
    {
        var provider = new Provider();
        for (var performerId = 1; performerId <= FaceReviewPreviewCache.MaxEntries; performerId++)
            await CompareAsync(provider, [1], performerId: performerId);
        await CompareAsync(provider, [1], performerId: 1);
        await CompareAsync(provider, [1], performerId: FaceReviewPreviewCache.MaxEntries + 1);
        var calls = provider.Calls;

        await CompareAsync(provider, [1], performerId: 1);
        Assert.Equal(calls, provider.Calls);
        await CompareAsync(provider, [1], performerId: 2);
        Assert.Equal(calls + 1, provider.Calls);
    }

    [Fact]
    public async Task BoundsTheFacesItKeeps()
    {
        var provider = new Provider();
        var tooMany = Enumerable.Range(1, FaceReviewPreviewCache.MaxFaces + 1).ToArray();
        await CompareAsync(provider, [1], performerId: 1);
        await CompareAsync(provider, tooMany, performerId: 2);
        await CompareAsync(provider, tooMany, performerId: 2);
        Assert.Equal(3, provider.Calls);
        // A set that is too large to keep does not push out the others.
        await CompareAsync(provider, [1], performerId: 1);
        Assert.Equal(3, provider.Calls);

        await CompareAsync(provider, tooMany[..^1], performerId: 3);
        await CompareAsync(provider, tooMany[..^1], performerId: 3);
        Assert.Equal(4, provider.Calls);
        await CompareAsync(provider, [1], performerId: 1);
        Assert.Equal(5, provider.Calls);
    }

    [Fact]
    public async Task DoesNotKeepAnUnloadedProviderAlive()
    {
        var provider = await CompareWithATemporaryProviderAsync();

        for (var attempt = 0; attempt < 10 && provider.IsAlive; attempt++)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }

        Assert.False(provider.IsAlive);
        GC.KeepAlive(_cache);
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private async Task<WeakReference> CompareWithATemporaryProviderAsync()
    {
        var provider = new Provider();
        await CompareAsync(provider, [1]);
        return new WeakReference(provider);
    }

    private Task<IReadOnlyDictionary<int, FaceReviewSupport>> CompareAsync(
        Provider provider, int[] candidateIds, CovePrincipal? reviewer = null, int performerId = 5)
        => _cache.CompareAsync(provider, reviewer ?? Reviewer(), performerId, candidateIds, _cache.GetChangeToken(),
            TestContext.Current.CancellationToken);

    private static CovePrincipal Reviewer(int userId = 7, string[]? roles = null, string[]? permissions = null,
        Guid? tokenId = null, string[]? restricted = null, string[]? granted = null) => new()
    {
        UserId = userId,
        Username = "tester",
        Kind = PrincipalKind.User,
        Roles = new HashSet<string>(roles ?? []),
        Permissions = new HashSet<string>(permissions ?? [PermissionKeys.All]),
        TokenId = tokenId,
        ReadRestrictedEntityKinds = new HashSet<string>(restricted ?? []),
        ReadGrantedEntityKinds = new HashSet<string>(granted ?? []),
    };

    // Supports every face with an odd ID.
    private sealed class Provider : IFaceReviewEvidenceProvider
    {
        public int Calls { get; private set; }
        public float Similarity { get; set; } = .7f;
        public Func<CancellationToken, Task>? OnCompare { get; set; }

        public async Task<IReadOnlyDictionary<int, FaceReviewSupport>> CompareAsync(
            int performerId, int reviewerId, IReadOnlyCollection<int> candidateIds, CancellationToken cancellationToken)
        {
            Calls++;
            var support = new FaceReviewSupport(Similarity, .3f, 4, SharesMedia: false, Strong: true);
            if (OnCompare is { } onCompare)
                await onCompare(cancellationToken);
            return candidateIds.Where(id => id % 2 == 1).ToDictionary(id => id, _ => support);
        }
    }

    private sealed class Clock : TimeProvider
    {
        private long _timestamp;
        public override long TimestampFrequency => TimeSpan.TicksPerSecond;
        public override long GetTimestamp() => _timestamp;
        public void Advance(TimeSpan elapsed) => _timestamp += elapsed.Ticks;
    }
}
