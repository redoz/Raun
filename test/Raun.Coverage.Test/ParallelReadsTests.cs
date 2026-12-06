using Raun.Coverage.Projects;
using Xunit;

namespace Raun.Coverage.Test;

public sealed class ParallelReadsTests
{
    [Fact]
    public async Task Reads_run_together_up_to_the_limit_and_are_taken_by_key()
    {
        var running = 0;
        var full = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var reads = new ParallelReads<int>(2, StringComparer.Ordinal, TestContext.Current.CancellationToken);
        await using var reading = reads.ConfigureAwait(true);
        for (var i = 0; i < 5; i++)
        {
            var value = i;
            reads.Start("project " + value, async _ =>
            {
                Assert.True(Interlocked.Increment(ref running) <= 2);
                if (Volatile.Read(ref running) == 2) { full.TrySetResult(); }
                await release.Task;
                Interlocked.Decrement(ref running);
                return value;
            });
        }
        reads.Start("project 0", _ => throw new InvalidOperationException("The key already has a read."));

        await full.Task.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        release.SetResult();

        Assert.Equal(4, await reads.TakeAsync("project 4"));
        Assert.Equal(0, await reads.TakeAsync("project 0"));
    }

    [Fact]
    public async Task Disposing_stops_the_reads_that_were_not_taken()
    {
        var stopped = false;
        var reads = new ParallelReads<int>(1, StringComparer.Ordinal, TestContext.Current.CancellationToken);
        reads.Start("project", async token =>
        {
            try { await Task.Delay(Timeout.Infinite, token); }
            finally { stopped = true; }
            return 0;
        });

        await reads.DisposeAsync();

        Assert.True(stopped);
    }
}
