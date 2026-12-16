using System.Data.Common;
using System.Diagnostics;
using System.Net.Sockets;
using Cove.Data;
using Cove.Data.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Npgsql;

namespace Cove.Tests.Postgres;

public sealed class CoveRetryingExecutionStrategyTests
{
    public static TheoryData<Exception> RetriedFailures() => new()
    {
        new NpgsqlException("Exception while reading from stream", new SocketException((int)SocketError.ConnectionReset)),
        new NpgsqlException("Exception while reading from stream", new EndOfStreamException()),
        new PostgresException("could not serialize access due to concurrent update", "ERROR", "ERROR", PostgresErrorCodes.SerializationFailure),
        // A timeout whose connection broke: the server stopped answering, which is worth another attempt.
        BrokenConnectionTimeout(),
    };

    [Theory]
    [MemberData(nameof(RetriedFailures))]
    public void TransientFailuresOtherThanACommandTimeout_AreRetried(Exception failure)
    {
        using var db = CreateContextWithoutServer();
        var attempts = 0;

        var result = db.Database.CreateExecutionStrategy().Execute(() =>
        {
            attempts++;
            if (attempts == 1)
                throw failure;
            return "ok";
        });

        Assert.Equal("ok", result);
        Assert.Equal(2, attempts);
    }

    [Fact]
    public void CommandTimeout_IsNotRetried()
    {
        using var db = CreateContextWithoutServer();
        var attempts = 0;

        var thrown = Assert.Throws<NpgsqlException>(() => db.Database.CreateExecutionStrategy().Execute<int>(() =>
        {
            attempts++;
            throw CommandTimeout();
        }));

        Assert.Equal(1, attempts);
        Assert.True(DatabaseConnectionFailure.IsCommandTimeout(thrown));
    }

    [Fact]
    [RequiresPostgres]
    public async Task RealCommandTimeout_RunsTheStatementOnce()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        var counter = new SleepCommandCounter();
        await using var db = database.CreateContext(options => options
            .UseNpgsql(database.DataSource, npgsql => npgsql.EnableCoveRetryOnFailure(maxRetryDelay: TimeSpan.FromMilliseconds(50)))
            .AddInterceptors(DatabaseConnectionFailureInterceptor.Instance, counter));
        db.Database.SetCommandTimeout(1);

        var stopwatch = Stopwatch.StartNew();
        var exception = await Assert.ThrowsAnyAsync<Exception>(() => SleepQuery(db).ToListAsync(ct));
        stopwatch.Stop();

        Assert.IsNotType<RetryLimitExceededException>(exception);
        Assert.True(DatabaseConnectionFailure.IsCommandTimeout(exception));
        Assert.Equal(1, counter.Executions);
        Assert.True(stopwatch.Elapsed < TimeSpan.FromSeconds(2), $"The timed-out statement took {stopwatch.Elapsed}.");
    }

    // Pins what the test above guards against: Npgsql's stock strategy runs a timed-out statement again.
    [Fact]
    [RequiresPostgres]
    public async Task StockNpgsqlStrategy_RetriesARealCommandTimeout()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var database = await CovePostgresDatabase.CreateAsync(ct);
        var counter = new SleepCommandCounter();
        await using var db = database.CreateContext(options => options
            .UseNpgsql(database.DataSource, npgsql => npgsql.EnableRetryOnFailure(1, TimeSpan.FromMilliseconds(50), null))
            .AddInterceptors(counter));
        db.Database.SetCommandTimeout(1);

        await Assert.ThrowsAsync<RetryLimitExceededException>(() => SleepQuery(db).ToListAsync(ct));

        Assert.Equal(2, counter.Executions);
    }

    // A query rather than ExecuteSqlRaw: EF runs queries through the execution strategy, but not raw
    // non-query SQL, which it cannot assume is safe to repeat.
    private static IQueryable<int> SleepQuery(CoveContext db)
        => db.Database.SqlQueryRaw<int>("SELECT 1 AS \"Value\" FROM pg_sleep(10)");

    private static CoveContext CreateContextWithoutServer()
        => new(new DbContextOptionsBuilder<CoveContext>()
            .UseNpgsql("Host=cove-retry-test.invalid", npgsql => npgsql.UseVector().EnableCoveRetryOnFailure(maxRetryDelay: TimeSpan.Zero))
            .Options);

    private static NpgsqlException CommandTimeout()
        => new("Exception while reading from stream", new TimeoutException("Timeout during reading attempt"));

    private static NpgsqlException BrokenConnectionTimeout()
    {
        var exception = CommandTimeout();
        DatabaseConnectionFailure.MarkConnectionBroken(exception);
        return exception;
    }

    private sealed class SleepCommandCounter : DbCommandInterceptor
    {
        private int _executions;

        public int Executions => Volatile.Read(ref _executions);

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command,
            CommandEventData eventData,
            InterceptionResult<DbDataReader> result,
            CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("pg_sleep", StringComparison.Ordinal))
                Interlocked.Increment(ref _executions);
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }
}
