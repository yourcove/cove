using System.Collections.Concurrent;
using System.Net;
using System.Threading.RateLimiting;

namespace Cove.Api.Services;

/// <summary>
/// A request to a metadata server that failed. <see cref="Transient"/> says the same request may well
/// succeed if sent again: the server was busy, timed out or hit an internal error.
/// </summary>
internal sealed class MetadataServerRequestException(string message, bool transient, int retries = 0, TimeSpan? retryAfter = null)
    : InvalidOperationException(message)
{
    public bool Transient { get; } = transient;

    /// <summary>How many more times the request is worth sending.</summary>
    public int Retries { get; } = retries;

    /// <summary>How long the server asked to be left alone, when it said.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;
}

/// <summary>
/// How Cove treats the metadata servers it asks: no faster than each server's configured requests per
/// minute, and a failed read is sent again a couple of times before it is reported.
/// </summary>
internal static class MetadataServerRequestPolicy
{
    /// <summary>Waits before the first and the second retry.</summary>
    internal static readonly TimeSpan[] RetryDelays = [TimeSpan.FromSeconds(1), TimeSpan.FromSeconds(3)];

    /// <summary>The longest a server's Retry-After is obeyed; a longer one fails the request instead.</summary>
    internal static readonly TimeSpan LongestRetryAfter = TimeSpan.FromSeconds(30);

    // A server that answers with an error of its own (HTTP 200) is asked once more: tpdb's "maximum
    // request handling time exceeded" and fansdb's search errors both come and go between identical
    // requests, while an error that follows from the request itself would only fail again.
    internal const int RetriesForServerError = 1;
    internal const int RetriesForUnavailable = 2;

    private static readonly ConcurrentDictionary<(string Endpoint, int PerMinute), RateLimiter> Limiters = new();

    internal static bool IsTransient(HttpStatusCode status)
        => status is HttpStatusCode.RequestTimeout or HttpStatusCode.TooManyRequests || (int)status >= 500;

    /// <summary>An error the server will give again however often it is asked.</summary>
    internal static bool IsPermanentError(string message)
        => message.Contains("authorized", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Cannot query field", StringComparison.OrdinalIgnoreCase)
            || message.Contains("Unknown ", StringComparison.Ordinal);

    internal static TimeSpan? RetryAfter(HttpResponseMessage response)
    {
        var header = response.Headers.RetryAfter;
        if (header?.Delta is TimeSpan delta)
            return delta;
        if (header?.Date is DateTimeOffset date)
            return date - DateTimeOffset.UtcNow;
        return null;
    }

    /// <summary>
    /// Holds a request back until the server's requests-per-minute allows it. A quarter of a minute's
    /// requests may go at once, so a single lookup never waits; a long run settles at the configured rate.
    /// </summary>
    internal static async Task PaceAsync(string endpoint, int perMinute, CancellationToken ct)
    {
        if (perMinute <= 0)
            return;
        var limiter = Limiters.GetOrAdd((endpoint.Trim().TrimEnd('/').ToLowerInvariant(), perMinute), static key => new TokenBucketRateLimiter(new TokenBucketRateLimiterOptions
        {
            TokenLimit = Math.Max(1, key.PerMinute / 4),
            TokensPerPeriod = 1,
            ReplenishmentPeriod = TimeSpan.FromMinutes(1) / key.PerMinute,
            AutoReplenishment = true,
            QueueLimit = int.MaxValue,
            QueueProcessingOrder = QueueProcessingOrder.OldestFirst,
        }));
        using var lease = await limiter.AcquireAsync(1, ct);
    }
}
