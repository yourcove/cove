using Cove.Core.Interfaces;

namespace Cove.Tests;

public sealed class JobItemRunnerTests
{
    [Fact]
    public async Task AnOutageUnderAnItem_IsWaitedOutAndTheItemRunAgain()
    {
        var guard = new FakeGuard();
        var jobs = new Jobs { OutageGuard = guard };
        var progress = new Progress();
        var runs = new List<string>();

        var result = await ((IJobService)jobs).RunItemsAsync(
            ["a", "b", "c"],
            (item, _, _) =>
            {
                runs.Add(item);
                return item == "b" && runs.Count(run => run == "b") < 3 ? throw new OutageException() : Task.CompletedTask;
            },
            progress,
            new JobItemsOptions<string> { ProgressLabel = "Doing item", UnitId = (item, _) => item },
            TestContext.Current.CancellationToken);

        Assert.Equal(["a", "b", "b", "b", "c"], runs);
        Assert.Equal(2, guard.Waits);
        Assert.Equal(3, result.SucceededUnits);
        Assert.Equal(0, result.FailedUnits);
        Assert.Equal(3, progress.DeclaredUnits);
        Assert.Equal(["a", "b", "c"], progress.Units.Select(unit => unit.Id));
        Assert.Contains("Doing item 2/3", progress.Reports);
        Assert.Contains("Waiting for storage: Doing item 2/3", progress.Reports);
    }

    [Fact]
    public async Task AnOutageThatOutlastsTheAttempts_EndsTheRunWithItsError()
    {
        var jobs = new Jobs { OutageGuard = new FakeGuard() };
        var progress = new Progress();
        var runs = new List<string>();

        await Assert.ThrowsAsync<OutageException>(() => ((IJobService)jobs).RunItemsAsync(
            ["a", "b", "c"],
            (item, _, _) =>
            {
                runs.Add(item);
                return item == "b" ? throw new OutageException() : Task.CompletedTask;
            },
            progress,
            new JobItemsOptions<string> { AttemptsPerItem = 2 },
            TestContext.Current.CancellationToken));

        // The item after the outage is never started: the run stopped, it did not move on.
        Assert.Equal(["a", "b", "b"], runs);
        Assert.Equal(JobUnitOutcome.Failed, progress.Units[1].Outcome);
    }

    [Fact]
    public async Task StorageThatNeverComesBack_EndsTheRunWithTheGuardsError()
    {
        var jobs = new Jobs { OutageGuard = new FakeGuard { GiveUp = true } };

        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ((IJobService)jobs).RunItemsAsync(
            ["a", "b"],
            (_, _, _) => throw new OutageException(),
            new Progress(),
            ct: TestContext.Current.CancellationToken));

        Assert.Equal("gave up waiting", error.Message);
    }

    [Fact]
    public async Task AnItemFailingForItsOwnReason_IsRecordedAndNotRunAgain()
    {
        var guard = new FakeGuard();
        var jobs = new Jobs { OutageGuard = guard };
        var progress = new Progress();
        var runs = new List<string>();

        var result = await ((IJobService)jobs).RunItemsAsync(
            ["a", "b", "c"],
            (item, _, _) =>
            {
                runs.Add(item);
                return item == "b" ? throw new InvalidOperationException("bad item") : Task.CompletedTask;
            },
            progress,
            ct: TestContext.Current.CancellationToken);

        Assert.Equal(["a", "b", "c"], runs);
        Assert.Equal(0, guard.Waits);
        Assert.Equal(2, result.SucceededUnits);
        Assert.Equal(1, result.FailedUnits);
        Assert.Equal("bad item", progress.Units[1].Message);
    }

    [Fact]
    public async Task WithoutAGuard_AnOutageIsAnOrdinaryItemFailure()
    {
        var result = await ((IJobService)new Jobs()).RunItemsAsync(
            ["a", "b"],
            (item, _, _) => item == "a" ? throw new OutageException() : Task.CompletedTask,
            new Progress(),
            ct: TestContext.Current.CancellationToken);

        Assert.Equal(1, result.FailedUnits);
        Assert.Equal(1, result.SucceededUnits);
    }

    [Fact]
    public async Task Cancelling_StopsTheRunAsCancelled()
    {
        using var cancel = new CancellationTokenSource();
        var jobs = new Jobs { OutageGuard = new FakeGuard() };

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => ((IJobService)jobs).RunItemsAsync(
            ["a", "b"],
            (_, _, token) =>
            {
                cancel.Cancel();
                token.ThrowIfCancellationRequested();
                return Task.CompletedTask;
            },
            new Progress(),
            ct: cancel.Token));
    }

    private sealed class OutageException : Exception;

    private sealed class FakeGuard : IJobOutageGuard
    {
        public int Waits { get; private set; }
        public bool GiveUp { get; init; }
        public string WaitingMessage => "Waiting for storage";
        public bool IsOutage(Exception exception) => exception is OutageException;
        public Task WaitUntilAvailableAsync(CancellationToken ct)
        {
            Waits++;
            return GiveUp ? throw new InvalidOperationException("gave up waiting") : Task.CompletedTask;
        }
    }

    private sealed class Jobs : IJobService
    {
        public IJobOutageGuard? OutageGuard { get; init; }
        public string Enqueue(string type, string description, Func<IJobProgress, CancellationToken, Task> work, bool exclusive = true) => "job";
        public bool Cancel(string jobId) => false;
        public bool ReorderQueued(string jobId, string? beforeJobId) => false;
        public JobInfo? GetJob(string jobId) => null;
        public IReadOnlyList<JobInfo> GetAllJobs() => [];
        public IReadOnlyList<JobInfo> GetJobHistory() => [];
    }

    private sealed class Progress : IJobProgress
    {
        public List<Unit> Units { get; } = [];
        public List<string> Reports { get; } = [];
        public int DeclaredUnits { get; private set; }

        public void Report(double progress, string? subTask = null)
        {
            lock (Reports)
                Reports.Add(subTask ?? string.Empty);
        }

        public void DeclareUnitCount(int totalUnits) => DeclaredUnits = totalUnits;

        public IJobUnit StartUnit(string unitId, string? label = null)
        {
            var unit = new Unit(unitId);
            lock (Units)
                Units.Add(unit);
            return unit;
        }
    }

    private sealed class Unit(string id) : IJobUnit
    {
        public string Id { get; } = id;
        public JobUnitOutcome? Outcome { get; private set; }
        public string? Message { get; private set; }

        public void Report(double progress, string? message = null)
        {
        }

        public void Complete(JobUnitOutcome outcome, string? message = null)
        {
            Outcome ??= outcome;
            Message ??= message;
        }

        public void Dispose()
        {
        }
    }
}
