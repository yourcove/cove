using Cove.Core.Auth;
using Cove.Data;
using Cove.Data.Auth;

namespace Cove.Api.Services;

/// <summary>
/// The principal requests run as while authentication is off: the owner account. If the instance
/// has no owner yet, one is created here. When the owner cannot be read or created (the database
/// is down, or its schema is waiting for a migration to be approved), requests keep running as the
/// owner last seen, unless accounts were changed since (a user edit, a backup restore): that owner
/// may then be someone else, so it is not used again before a fresh lookup. Without a usable owner
/// requests run as a principal without a user, so that the pages that repair that state stay reachable.
/// </summary>
public sealed class AuthBypassPrincipalProvider
{
    // Changes made in this process invalidate the cached owner at once. The lifetime bounds how long
    // a change made elsewhere (another process on the same database, a restore, manual SQL) goes unseen.
    private static readonly TimeSpan CacheLifetime = TimeSpan.FromSeconds(30);

    // After a failed lookup, wait this long before asking the database again, so an outage is not
    // made worse by every request retrying.
    private static readonly TimeSpan FailureBackoff = TimeSpan.FromSeconds(5);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IAuditService? _audit;
    private readonly ILogger<AuthBypassPrincipalProvider> _logger;
    private readonly TimeProvider _time;
    private readonly SemaphoreSlim _lock = new(1, 1);
    private volatile CachedOwner? _cached;
    private DateTimeOffset _lastFailureLoggedAt = DateTimeOffset.MinValue;
    private DateTimeOffset _lastFailureAt = DateTimeOffset.MinValue;

    public AuthBypassPrincipalProvider(
        IServiceScopeFactory scopeFactory,
        ILogger<AuthBypassPrincipalProvider> logger,
        IAuditService? audit = null,
        TimeProvider? time = null)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _audit = audit;
        _time = time ?? TimeProvider.System;
    }

    public async ValueTask<CovePrincipal> GetAsync(string? ip, string? userAgent, CancellationToken ct)
    {
        var cached = StillValid(_cached);
        if (IsFresh(cached))
            return CreatePrincipal(cached.Owner, ip, userAgent);

        // With an owner that is merely due for a refresh, do not queue behind a lookup in progress.
        if (cached is not null)
        {
            if (!await _lock.WaitAsync(0, ct))
                return CreatePrincipal(cached.Owner, ip, userAgent);
        }
        else
        {
            await _lock.WaitAsync(ct);
        }

        try
        {
            cached = StillValid(_cached);
            if (!IsFresh(cached) && _time.GetUtcNow() - _lastFailureAt >= FailureBackoff)
            {
                // Read the version before the lookup, so a change that lands during it is not missed.
                var version = OwnerAccounts.Version;
                using var scope = _scopeFactory.CreateScope();
                var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
                try
                {
                    var owner = await OwnerAccounts.EnsureAsync(db, _audit, _logger, ct);
                    cached = new CachedOwner(owner, version, _time.GetUtcNow());
                    _cached = cached;
                }
                catch (Exception ex) when (ex is not OperationCanceledException)
                {
                    var now = _time.GetUtcNow();
                    _lastFailureAt = now;
                    if (now - _lastFailureLoggedAt >= CacheLifetime)
                    {
                        _lastFailureLoggedAt = now;
                        _logger.LogWarning(ex, "Could not read or create the owner account. Requests keep the owner last seen, or run without a user if there was none, until the database is available and up to date.");
                    }
                }
            }
        }
        finally
        {
            _lock.Release();
        }

        return cached is null ? CreateUserlessPrincipal(ip, userAgent) : CreatePrincipal(cached.Owner, ip, userAgent);
    }

    /// <summary>The cached owner, unless accounts were changed since it was read.</summary>
    private static CachedOwner? StillValid(CachedOwner? cached)
        => cached is not null && cached.Version == OwnerAccounts.Version ? cached : null;

    private bool IsFresh([System.Diagnostics.CodeAnalysis.NotNullWhen(true)] CachedOwner? cached)
        => cached is not null
            && cached.Version == OwnerAccounts.Version
            && _time.GetUtcNow() - cached.ResolvedAt < CacheLifetime;

    private static CovePrincipal CreatePrincipal(OwnerAccountRef owner, string? ip, string? userAgent) => new()
    {
        UserId = owner.Id,
        Username = owner.Username,
        Kind = PrincipalKind.System,
        Roles = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "Owner" },
        Permissions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "*" },
        Ip = ip,
        UserAgent = userAgent,
    };

    private static CovePrincipal CreateUserlessPrincipal(string? ip, string? userAgent) => new()
    {
        UserId = null,
        Username = "system",
        Kind = PrincipalKind.System,
        Roles = new HashSet<string>(),
        Permissions = new HashSet<string> { "*" },
        Ip = ip,
        UserAgent = userAgent,
    };

    private sealed record CachedOwner(OwnerAccountRef Owner, long Version, DateTimeOffset ResolvedAt);
}
