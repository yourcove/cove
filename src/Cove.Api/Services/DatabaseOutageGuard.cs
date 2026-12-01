using Cove.Api.Middleware;
using Cove.Core.Interfaces;
using Cove.Data;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace Cove.Api.Services;

/// <summary>
/// Lets a long job sit out the database restarting under it. A crash and its recovery take seconds,
/// longer than the retry built into the connection; a job that gave up there would lose hours of work.
/// </summary>
public sealed class DatabaseOutageGuard(IServiceScopeFactory scopeFactory, ILogger<DatabaseOutageGuard> logger) : IJobOutageGuard
{
    /// <summary>How often a waiting job checks whether the database is back.</summary>
    internal TimeSpan WaitInterval { get; set; } = TimeSpan.FromSeconds(2);

    /// <summary>How long a job waits before it stops with an error.</summary>
    internal TimeSpan WaitLimit { get; set; } = TimeSpan.FromMinutes(10);

    public string WaitingMessage => "Waiting for the database";

    public bool IsOutage(Exception exception) => IsDatabaseOutage(exception);

    // A connection that dropped, or a server that reported itself going down (PostgreSQL's FATAL and
    // PANIC: a crashed backend, a shutdown, recovery). Not a statement the server refused.
    internal static bool IsDatabaseOutage(Exception exception)
    {
        if (DatabaseUnavailableExceptionClassifier.IsTransientDatabaseConnectionFailure(exception))
            return true;
        for (var current = exception; current is not null; current = current.InnerException)
        {
            if (current is PostgresException { Severity: "FATAL" or "PANIC" })
                return true;
        }

        return false;
    }

    public async Task WaitUntilAvailableAsync(CancellationToken ct)
    {
        logger.LogWarning("The database became unavailable under a running job; waiting for it to come back");
        var started = System.Diagnostics.Stopwatch.GetTimestamp();
        // A scope of its own: the job's context may hold the connection that just broke.
        using var scope = scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<CoveContext>();
        while (!await db.Database.CanConnectAsync(ct))
        {
            if (System.Diagnostics.Stopwatch.GetElapsedTime(started) > WaitLimit)
            {
                throw new InvalidOperationException(
                    $"The database stayed unavailable for more than {WaitLimit.TotalMinutes:0} minutes, so the job stopped. Items already finished keep their results.");
            }

            await Task.Delay(WaitInterval, ct);
        }

        logger.LogInformation(
            "The database is back after {Seconds:0.#} seconds; the job carries on", System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds);
    }
}
