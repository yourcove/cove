using System.Collections.Concurrent;
using System.Net;
using System.Threading.RateLimiting;
using Cove.Core.Common;

namespace Cove.Api.Services;

/// <summary>
/// A request to a metadata server that failed. <see cref="Transient"/> says the same request may well
/// succeed if sent again: the server was busy, timed out or hit an internal error.
/// </summary>
internal sealed class MetadataServerRequestException(string message, bool transient, int retries = 0, TimeSpan? retryAfter = null, bool rateLimited = false)
    : InvalidOperationException(message)
{
    public bool Transient { get; } = transient;

    /// <summary>How many more times the request is worth sending.</summary>
    public int Retries { get; } = retries;

    /// <summary>How long the server asked to be left alone, when it said.</summary>
    public TimeSpan? RetryAfter { get; } = retryAfter;

    /// <summary>The server answered 429 Too Many Requests.</summary>
    public bool RateLimited { get; } = rateLimited;
}

/// <summary>At most <see cref="Requests"/> requests in any <see cref="Per"/>.</summary>
internal sealed record MetadataServerRateLimit(int Requests, TimeSpan Per);

/// <summary>
/// How Cove treats the metadata servers it asks: no faster than each server's configured requests per
/// minute nor than the limits a known server publishes, and a failed read is sent again a couple of times
/// before it is reported.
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

    /// <summary>
    /// The limits servers publish, by registrable domain, so every host and path of one site shares them.
    /// They hold whatever requests per minute the user configured, because a user's setting that is too
    /// high gets everyone on that install blocked. Add a server here when it announces a limit.
    /// </summary>
    internal static readonly IReadOnlyDictionary<string, MetadataServerRateLimit[]> PublishedLimits =
        new Dictionary<string, MetadataServerRateLimit[]>(StringComparer.OrdinalIgnoreCase)
        {
            // December 2026: 120 a minute per user, plus a Cloudflare rule of 20 in 10 seconds.
            ["theporndb.net"] = [new(120, TimeSpan.FromMinutes(1)), new(20, TimeSpan.FromSeconds(10))],
        };

    /// <summary>
    /// The share of a published limit Cove uses. The server counts requests as they arrive, and network
    /// jitter can bunch requests that left evenly spaced.
    /// </summary>
    internal const double PublishedLimitHeadroom = 0.9;

    /// <summary>
    /// What Cove calls itself when a server has no User-Agent of its own configured. HttpClient sends none
    /// by default, and firewalls such as Cloudflare refuse requests without one.
    /// </summary>
    internal static readonly string DefaultUserAgent = $"Cove/{CoveVersion.Numeric} (+https://github.com/yourcove/cove)";

    private static readonly ConcurrentDictionary<(string Endpoint, int PerMinute), RateLimiter> Limiters = new();
    private static readonly ConcurrentDictionary<string, MetadataServerWindowPacer> Pacers = new(StringComparer.OrdinalIgnoreCase);

    /// <summary>Sends <paramref name="configured"/> as written, or <see cref="DefaultUserAgent"/> when it is blank.</summary>
    internal static void SetUserAgent(HttpRequestMessage request, string? configured)
        => request.Headers.TryAddWithoutValidation("User-Agent", string.IsNullOrWhiteSpace(configured) ? DefaultUserAgent : configured.Trim());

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

    /// <summary>The limits <paramref name="endpoint"/>'s site publishes, scaled by the headroom; empty when it publishes none.</summary>
    internal static IReadOnlyList<MetadataServerRateLimit> LimitsFor(string? endpoint)
        => PublishedLimits.TryGetValue(RegistrableDomain(endpoint), out var limits)
            ? limits.Select(limit => limit with { Requests = Math.Max(1, (int)(limit.Requests * PublishedLimitHeadroom)) }).ToArray()
            : [];

    /// <summary>
    /// Holds a request back until the server's configured requests-per-minute allows it — a quarter of a
    /// minute's requests may go at once, so a single lookup never waits — and then until every limit the
    /// server publishes allows it.
    /// </summary>
    internal static async Task PaceAsync(string endpoint, int perMinute, CancellationToken ct)
    {
        if (perMinute > 0)
        {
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

        if (PacerFor(endpoint) is { } pacer)
            await pacer.WaitAsync(ct);
    }

    /// <summary>
    /// Holds back every request to a server with published limits for <paramref name="wait"/>, after it
    /// answered 429: requests already queued would otherwise keep arriving while it is refusing them. A
    /// wait longer than <see cref="LongestRetryAfter"/> is cut to it, so a lookup is reported as failed
    /// rather than left hanging for minutes.
    /// </summary>
    internal static void Pause(string endpoint, TimeSpan wait)
        => PacerFor(endpoint)?.PauseFor(wait < LongestRetryAfter ? wait : LongestRetryAfter);

    /// <summary>The shortest window a server publishes, which is how long its rate limiter needs to forget us.</summary>
    internal static TimeSpan? ShortestWindow(string endpoint)
        => LimitsFor(endpoint) is { Count: > 0 } limits ? limits.Min(limit => limit.Per) : null;

    private static MetadataServerWindowPacer? PacerFor(string endpoint)
    {
        var domain = RegistrableDomain(endpoint);
        if (!PublishedLimits.ContainsKey(domain))
            return null;
        return Pacers.GetOrAdd(domain, static (_, limits) => new MetadataServerWindowPacer(limits, TimeProvider.System), LimitsFor(endpoint));
    }

    /// <summary>
    /// Reduces an endpoint to its registrable domain: the last two DNS labels of the host, with any
    /// leading "www." dropped (api.theporndb.net -> theporndb.net, www.fansdb.cc -> fansdb.cc). This is a
    /// deliberate simplification that treats multi-label public suffixes (e.g. ".co.uk") as two labels,
    /// which is sufficient for the single-site metadata servers in use here.
    /// </summary>
    internal static string RegistrableDomain(string? endpoint)
    {
        if (string.IsNullOrWhiteSpace(endpoint))
            return string.Empty;

        var trimmed = endpoint.Trim();
        if (!Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) || string.IsNullOrEmpty(uri.Host))
            Uri.TryCreate("https://" + trimmed, UriKind.Absolute, out uri);

        var host = uri?.Host;
        if (string.IsNullOrEmpty(host))
            return string.Empty;

        var labels = host.Split('.', StringSplitOptions.RemoveEmptyEntries);
        return labels.Length <= 2 ? host : $"{labels[^2]}.{labels[^1]}";
    }
}

/// <summary>
/// Spaces requests so that no window of any limit ever holds more than its count, however many callers
/// ask at once: each caller is given the earliest send time every limit allows and that time is booked
/// for it, so the next caller is placed after it.
/// </summary>
internal sealed class MetadataServerWindowPacer(IReadOnlyList<MetadataServerRateLimit> limits, TimeProvider time)
{
    private readonly object _gate = new();
    private readonly Queue<DateTimeOffset> _sent = new();
    private readonly TimeSpan _longestWindow = limits.Max(limit => limit.Per);
    private DateTimeOffset _pausedUntil = DateTimeOffset.MinValue;
    private DateTimeOffset _lastBooked = DateTimeOffset.MinValue;

    public async Task WaitAsync(CancellationToken ct)
    {
        var wait = Reserve();
        if (wait > TimeSpan.Zero)
            await Task.Delay(wait, time, ct);
    }

    /// <summary>Books the earliest send time every limit allows and returns how long until it.</summary>
    internal TimeSpan Reserve()
    {
        lock (_gate)
        {
            var now = time.GetUtcNow();
            while (_sent.Count > 0 && _sent.Peek() <= now - _longestWindow)
                _sent.Dequeue();

            // Never before an earlier booking, so callers go in the order they asked.
            var at = new[] { now, _pausedUntil, _lastBooked }.Max();
            foreach (var limit in limits)
            {
                // The send that has to leave the window first: with it gone, this one makes `Requests`.
                var inWindow = _sent.Where(sent => sent > at - limit.Per).ToArray();
                if (inWindow.Length >= limit.Requests)
                {
                    var leaving = inWindow[inWindow.Length - limit.Requests] + limit.Per;
                    if (leaving > at)
                        at = leaving;
                }
            }

            _sent.Enqueue(at);
            _lastBooked = at;
            return at - now;
        }
    }

    internal void PauseFor(TimeSpan wait)
    {
        lock (_gate)
        {
            var until = time.GetUtcNow() + wait;
            if (until > _pausedUntil)
                _pausedUntil = until;
        }
    }
}
