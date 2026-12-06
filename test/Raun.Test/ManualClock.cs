using System.Diagnostics;
using Raun.Scheduling;

namespace Raun.Test;

/// <summary>The clock deadlines are measured on, moved by the test.</summary>
internal sealed class ManualClock
{
    private readonly object gate = new();
    private long now;
    private int looks;
    private readonly List<(int At, TaskCompletionSource Seen)> waiters = [];

    public DeadlineClock Seam => new(Read, Looked);

    public long Read()
    {
        lock (gate) { return now; }
    }

    public void Advance(TimeSpan by)
    {
        lock (gate) { now += (long)(by.TotalSeconds * Stopwatch.Frequency); }
    }

    public void Looked()
    {
        lock (gate)
        {
            looks++;
            foreach (var (at, seen) in waiters)
            {
                if (looks >= at) seen.TrySetResult();
            }
        }
    }

    /// <summary>Completes when the watchdog has finished a look it began after this call. The
    /// look in progress may have read the clock before the call, so it is the one after it.</summary>
    public Task SeenByTheWatchdog()
    {
        lock (gate)
        {
            var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            waiters.Add((looks + 2, seen));
            return seen.Task;
        }
    }
}
