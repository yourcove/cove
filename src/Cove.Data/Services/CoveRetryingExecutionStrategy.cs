using Microsoft.EntityFrameworkCore.Storage;
using Npgsql.EntityFrameworkCore.PostgreSQL;
using Npgsql.EntityFrameworkCore.PostgreSQL.Infrastructure;

namespace Cove.Data.Services;

/// <summary>
/// Npgsql's retrying strategy, minus command timeouts. Npgsql marks a command that outlived its
/// CommandTimeout as transient, so the stock strategy runs a slow query three more times before failing,
/// holding a connection for four timeouts. A timeout on a connection that still works means the query is
/// slow, not that the server hiccuped, so it fails on the first attempt. Dropped connections, including a
/// timeout that broke its connection, and the other transient failures Npgsql reports are still retried.
/// </summary>
internal sealed class CoveRetryingExecutionStrategy(
    ExecutionStrategyDependencies dependencies,
    int maxRetryCount,
    TimeSpan maxRetryDelay)
    : NpgsqlRetryingExecutionStrategy(dependencies, maxRetryCount, maxRetryDelay, errorCodesToAdd: null)
{
    public const int DefaultMaxRetryCount = 3;
    public static readonly TimeSpan DefaultMaxRetryDelay = TimeSpan.FromSeconds(2);

    protected override bool ShouldRetryOn(Exception exception)
        => !DatabaseConnectionFailure.IsCommandTimeout(exception) && base.ShouldRetryOn(exception);
}

internal static class CoveRetryingExecutionStrategyExtensions
{
    /// <summary>
    /// Retries transient failures with <see cref="CoveRetryingExecutionStrategy"/>. Pair it with
    /// <see cref="DatabaseConnectionFailureInterceptor"/>, which is what tells a timeout that broke its
    /// connection (retried) from one that did not (not retried).
    /// </summary>
    public static NpgsqlDbContextOptionsBuilder EnableCoveRetryOnFailure(
        this NpgsqlDbContextOptionsBuilder builder,
        int maxRetryCount = CoveRetryingExecutionStrategy.DefaultMaxRetryCount,
        TimeSpan? maxRetryDelay = null)
        => builder.ExecutionStrategy(dependencies => new CoveRetryingExecutionStrategy(
            dependencies,
            maxRetryCount,
            maxRetryDelay ?? CoveRetryingExecutionStrategy.DefaultMaxRetryDelay));
}
