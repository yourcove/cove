using System.Collections.Concurrent;
using Cove.Api.Services;
using Cove.Core.Interfaces;
using Microsoft.Extensions.Logging;

namespace Cove.Tests;

public class JobUnitFailuresTests
{
    [Fact]
    public async Task AReportedFailureIsLoggedAndDescribed()
    {
        var logger = new RecordingLogger();
        var failures = new JobUnitFailures(logger);
        var unit = new NullJobUnit("1");

        await failures.RunAsync("First", unit, observed =>
        {
            observed.Complete(JobUnitOutcome.Failed, "The cut file is 34s long; the cut should have left 29s.");
            return Task.CompletedTask;
        });

        Assert.Equal(JobUnitOutcome.Failed, unit.Outcome);
        Assert.Equal("Failed: First: The cut file is 34s long; the cut should have left 29s.", failures.Describe());
        var entry = Assert.Single(logger.Entries);
        Assert.Equal(LogLevel.Warning, entry.Level);
        Assert.Contains("The cut file is 34s long", entry.Message);
    }

    [Fact]
    public async Task AnUnexpectedExceptionIsLoggedDescribedAndStillThrown()
    {
        var logger = new RecordingLogger();
        var failures = new JobUnitFailures(logger);
        var thrown = new InvalidOperationException("The scan service is missing.");

        var caught = await Assert.ThrowsAsync<InvalidOperationException>(
            () => failures.RunAsync("First", new NullJobUnit("1"), _ => throw thrown));

        Assert.Same(thrown, caught);
        Assert.Equal("Failed: First: The scan service is missing.", failures.Describe());
        Assert.Same(thrown, Assert.Single(logger.Entries).Exception);
    }

    [Fact]
    public async Task CancellationAndOtherOutcomesAreNotFailures()
    {
        var logger = new RecordingLogger();
        var failures = new JobUnitFailures(logger);

        await Assert.ThrowsAsync<OperationCanceledException>(
            () => failures.RunAsync("Cancelled", new NullJobUnit("1"), _ => throw new OperationCanceledException()));
        foreach (var outcome in new[] { JobUnitOutcome.Succeeded, JobUnitOutcome.Skipped })
        {
            await failures.RunAsync("Fine", new NullJobUnit("2"), observed =>
            {
                observed.Complete(outcome, "Nothing went wrong.");
                return Task.CompletedTask;
            });
        }

        Assert.Null(failures.Describe());
        Assert.Empty(logger.Entries);
    }

    [Fact]
    public async Task ManyFailuresAreAllLoggedButOnlyTheFirstAreDescribed()
    {
        var logger = new RecordingLogger();
        var failures = new JobUnitFailures(logger);

        for (var index = 1; index <= JobUnitFailures.MaxDescribed + 2; index++)
        {
            await failures.RunAsync($"Video {index}", new NullJobUnit($"{index}"), observed =>
            {
                observed.Complete(JobUnitOutcome.Failed, "Broken.");
                return Task.CompletedTask;
            });
        }

        Assert.Equal(
            "Failed: Video 1: Broken. Video 2: Broken. Video 3: Broken. The log has the reasons for 2 more.",
            failures.Describe());
        Assert.Equal(JobUnitFailures.MaxDescribed + 2, logger.Entries.Count);
    }

    [Fact]
    public async Task ReasonsInTheSummaryAreSeparatedAndCutToLengthButLoggedInFull()
    {
        var logger = new RecordingLogger();
        var failures = new JobUnitFailures(logger);
        var longReason = "ffprobe could not read the file:\n" + new string('x', 2000);

        foreach (var (label, reason) in new[] { ("A", "The primary file is missing on disk: /media/a.mp4"), ("B", longReason) })
        {
            await failures.RunAsync(label, new NullJobUnit(label), observed =>
            {
                observed.Complete(JobUnitOutcome.Failed, reason);
                return Task.CompletedTask;
            });
        }

        var described = failures.Describe();
        Assert.StartsWith("Failed: A: The primary file is missing on disk: /media/a.mp4. B: ffprobe could not read the file: xxx", described);
        Assert.EndsWith("x...", described);
        Assert.True(described!.Length < JobUnitFailures.MaxReasonLength + 100);
        Assert.Contains(logger.Entries, entry => entry.Message.Contains(longReason));
    }

    private sealed class RecordingLogger : ILogger
    {
        public ConcurrentQueue<(LogLevel Level, string Message, Exception? Exception)> Entries { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;

        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(
            LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Entries.Enqueue((logLevel, formatter(state, exception), exception));
    }
}
