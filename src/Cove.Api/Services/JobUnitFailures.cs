using Cove.Core.Interfaces;

namespace Cove.Api.Services;

/// <summary>
/// Keeps why units failed after their job ends. A unit's message only passes through the job's current
/// status, which the final summary replaces, so without this a finished job says how many failed and
/// nothing else. Each failure is logged as it happens, and the first few are kept for the summary.
/// </summary>
internal sealed class JobUnitFailures(ILogger logger)
{
    /// <summary>How many reasons the summary spells out. The log has every one.</summary>
    internal const int MaxDescribed = 3;

    /// <summary>Longest reason the summary repeats: ffprobe can report a damaged file in many lines.</summary>
    internal const int MaxReasonLength = 300;

    private readonly object _lock = new();
    private readonly List<string> _described = [];
    private int _count;

    /// <summary>
    /// Runs one unit's work, recording a failure whether the work reports it or throws it. The exception
    /// itself still goes to the caller, which is what turns it into a failed unit.
    /// </summary>
    public async Task RunAsync(string label, IJobUnit unit, Func<IJobUnit, Task> work)
    {
        try
        {
            await work(new ObservedUnit(this, label, unit));
        }
        catch (Exception ex) when (ex is not OperationCanceledException && unit.Outcome is null)
        {
            Record(label, ex.Message, ex);
            throw;
        }
    }

    /// <summary>The sentences to add to the job's summary, or null when nothing failed.</summary>
    public string? Describe()
    {
        lock (_lock)
        {
            if (_count == 0)
                return null;
            var rest = _count - _described.Count;
            return $"Failed: {string.Join(" ", _described)}{(rest > 0 ? $" The log has the reasons for {rest} more." : string.Empty)}";
        }
    }

    private void Record(string label, string? reason, Exception? exception)
    {
        reason = string.IsNullOrWhiteSpace(reason) ? "No reason was given." : reason;
        logger.LogWarning(exception, "{Label} failed: {Reason}", label, reason);
        lock (_lock)
        {
            _count++;
            if (_described.Count < MaxDescribed)
                _described.Add($"{label}: {AsSentence(reason)}");
        }
    }

    /// <summary>The reason on one line, cut to length, and ended so that the next one does not run into it.</summary>
    private static string AsSentence(string reason)
    {
        var text = string.Join(' ', reason.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        if (text.Length > MaxReasonLength)
            return $"{text[..MaxReasonLength].TrimEnd()}...";
        return text[^1] is '.' or '!' or '?' ? text : text + ".";
    }

    private sealed class ObservedUnit(JobUnitFailures failures, string label, IJobUnit inner) : IJobUnit
    {
        public JobUnitOutcome? Outcome => inner.Outcome;

        public void Report(double progress, string? message = null) => inner.Report(progress, message);

        public void Complete(JobUnitOutcome outcome, string? message = null)
        {
            // Only a unit's first outcome counts, so a later one must not be recorded either.
            if (outcome == JobUnitOutcome.Failed && inner.Outcome is null)
                failures.Record(label, message, exception: null);
            inner.Complete(outcome, message);
        }

        public void Dispose() => inner.Dispose();
    }
}
