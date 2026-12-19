using Microsoft.Extensions.DependencyInjection;
using Raun.Model;
using Raun.Reporting;
using Raun.Running;
using Xunit;

namespace Raun.Test;

/// <summary>
/// One test host can serve many sessions (an IDE in server mode, Stryker.NET reusing a host for every
/// mutant). Each session is a separate <see cref="RunLoop"/>, sharing one <see cref="ProcessPreflight"/>.
/// </summary>
public class ProcessPreflightTests
{
    private static readonly ScenarioDefinition Scenario = new()
    {
        ScenarioId = "a",
        DisplayName = "a",
        MethodName = "Ns.a", Namespace = "", TypeName = "Ns",
        Nodes =
        [
            new ScenarioNode
            {
                Index = 0,
                StepId = "step",
                Phase = "Given",
                OperationName = "Op",
                DisplayNameTemplate = "op",
                DependsOn = [],
                Invoke = (_, _) => Task.FromResult<object?>(null),
            },
        ],
    };

    private sealed class Recorder : IRunEventSink
    {
        public List<StepFinished> Finished { get; } = [];

        public ValueTask PublishAsync(RunEvent evt)
        {
            if (evt is StepFinished finished)
            {
                lock (Finished) { Finished.Add(finished); }
            }

            return default;
        }

        public StepStatus StatusOf(string stepId) => Assert.Single(Finished, e => e.Result.Node.StepId == stepId).Result.Status;
    }

    private static async Task<Recorder> Session(ProcessPreflight preflight)
        => await Session(preflight.RunAsync);

    private static async Task<Recorder> Session(Func<ScenarioContext, Task>? preflight, CancellationToken cancellationToken = default)
    {
        var sink = new Recorder();
        await new RunLoop(() => [Scenario], preflight: preflight)
            .RunAsync(selector: null, sink, cancellationToken);
        return sink;
    }

    [Fact]
    public async Task The_session_preflight_runs_in_every_session_after_the_shared_start()
    {
        var calls = new List<string>();
        var preflight = ProcessPreflight.Compose(
            _ => { calls.Add("start"); return Task.CompletedTask; },
            _ => { calls.Add("reset"); return Task.CompletedTask; });

        await Session(preflight);
        var second = await Session(preflight);

        Assert.Equal(["start", "reset", "reset"], calls);
        Assert.Equal(StepStatus.Passed, second.StatusOf("step"));
    }

    [Fact]
    public async Task A_failed_session_preflight_skips_only_its_own_session()
    {
        var starts = 0;
        var resets = 0;
        var preflight = ProcessPreflight.Compose(
            _ => { starts++; return Task.CompletedTask; },
            _ => ++resets == 1
                ? Task.FromException(new InvalidOperationException("database locked"))
                : Task.CompletedTask);

        var first = await Session(preflight);
        var second = await Session(preflight);

        Assert.Equal(1, starts);
        Assert.Equal(StepStatus.Failed, first.StatusOf("preflight"));
        Assert.Equal(StepStatus.Skipped, first.StatusOf("step"));
        Assert.Equal(StepStatus.Passed, second.StatusOf("step"));
    }

    [Fact]
    public async Task The_session_preflight_does_not_run_when_the_start_fails()
    {
        var resets = 0;
        var preflight = ProcessPreflight.Compose(
            _ => Task.FromException(new InvalidOperationException("container runtime not running")),
            _ => { resets++; return Task.CompletedTask; });

        var session = await Session(preflight);

        Assert.Equal(0, resets);
        Assert.Equal(StepStatus.Skipped, session.StatusOf("step"));
    }

    [Fact]
    public async Task A_session_preflight_alone_gets_its_own_preflight_node()
    {
        var resets = 0;
        var preflight = ProcessPreflight.Compose(null, _ => { resets++; return Task.CompletedTask; });

        var session = await Session(preflight);

        Assert.Equal(1, resets);
        Assert.Equal(StepStatus.Passed, session.StatusOf("preflight"));
    }

    [Fact]
    public async Task A_successful_preflight_runs_once_for_every_session_of_the_host()
    {
        var runs = 0;
        var preflight = new ProcessPreflight(_ => { Interlocked.Increment(ref runs); return Task.CompletedTask; });

        var first = await Session(preflight);
        var second = await Session(preflight);

        Assert.Equal(1, runs);
        Assert.Equal(StepStatus.Passed, second.StatusOf("preflight"));
        Assert.Equal(StepStatus.Passed, second.StatusOf("step"));
        Assert.Equal(StepStatus.Passed, first.StatusOf("step"));
    }

    [Fact]
    public async Task Concurrent_sessions_wait_for_the_same_start()
    {
        var runs = 0;
        var release = new TaskCompletionSource();
        var preflight = new ProcessPreflight(async _ => { Interlocked.Increment(ref runs); await release.Task; });

        var first = Session(preflight);
        var second = Session(preflight);
        release.SetResult();
        var sessions = await Task.WhenAll(first, second);

        Assert.Equal(1, runs);
        Assert.All(sessions, s => Assert.Equal(StepStatus.Passed, s.StatusOf("step")));
    }

    [Fact]
    public async Task A_session_that_joined_a_start_whose_session_was_cancelled_starts_its_own()
    {
        using var firstSession = new CancellationTokenSource();
        var runs = 0;
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var unwind = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var preflight = new ProcessPreflight(async ctx =>
        {
            if (Interlocked.Increment(ref runs) > 1)
            {
                return;
            }

            entered.SetResult();
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, ctx.CancellationToken);
            }
            finally
            {
                await unwind.Task; // a container runtime that takes a while to stop
            }
        });

        var first = Session(preflight.RunAsync, firstSession.Token);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
        await firstSession.CancelAsync();
        var joined = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var second = Session(ctx => { var run = preflight.RunAsync(ctx); joined.SetResult(); return run; });
        await joined.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(first.IsCompleted, "the cancelled session left its start running");
        unwind.SetResult();

        Assert.Equal(StepStatus.Skipped, (await first.WaitAsync(TimeSpan.FromSeconds(5))).StatusOf("preflight"));
        var secondSession = await second.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(StepStatus.Passed, secondSession.StatusOf("preflight"));
        Assert.Equal(StepStatus.Passed, secondSession.StatusOf("step"));
        Assert.Equal(2, runs);
    }

    [Fact]
    public async Task Joining_session_can_cancel_during_synchronous_startup()
    {
        using var session = new CancellationTokenSource();
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var joining = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var preflight = new ProcessPreflight(_ =>
        {
            entered.SetResult();
            release.Wait(TestContext.Current.CancellationToken);
            return Task.CompletedTask;
        });
        var owner = Task.Run(() => Session(preflight), TestContext.Current.CancellationToken);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        var waiter = Task.Run(() => Session(ctx =>
        {
            joining.SetResult();
            return preflight.RunAsync(ctx);
        }, session.Token), TestContext.Current.CancellationToken);
        try
        {
            await joining.Task.WaitAsync(TimeSpan.FromSeconds(10));
            await session.CancelAsync();
            Assert.Equal(StepStatus.Skipped, (await waiter.WaitAsync(TimeSpan.FromSeconds(5))).StatusOf("preflight"));
            Assert.False(owner.IsCompleted);
        }
        finally
        {
            release.Set();
            await Task.WhenAll(owner, waiter);
        }
        Assert.Equal(StepStatus.Passed, (await owner).StatusOf("step"));
    }

    [Fact]
    public async Task Owner_keeps_its_scope_through_slow_unwind_and_reports_the_late_fault()
    {
        using var session = new CancellationTokenSource();
        using var provider = new ServiceCollection().AddScoped(_ => new MemoryStream()).BuildServiceProvider();
        var entered = new TaskCompletionSource<MemoryStream>(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cause = new InvalidOperationException("late startup fault");
        var attempts = 0;
        var preflight = new ProcessPreflight(async ctx =>
        {
            if (Interlocked.Increment(ref attempts) > 1) return;
            entered.SetResult(ctx.Services!.GetRequiredService<MemoryStream>());
            await release.Task;
            throw cause;
        });
        var sink = new Recorder();
        var run = new RunLoop(() => [Scenario], services: provider, preflight: preflight.RunAsync)
            .RunAsync(null, sink, session.Token);
        var stream = await entered.Task.WaitAsync(TimeSpan.FromSeconds(10));
        await session.CancelAsync();
        var waiter = Session(preflight);
        try
        {
            // Cross the old five-second abandonment boundary while holding the delegate open.
            await Task.Delay(TimeSpan.FromSeconds(6), TestContext.Current.CancellationToken);
            Assert.True(stream.CanWrite);
            Assert.False(run.IsCompleted);
            Assert.False(waiter.IsCompleted);
            Assert.Equal(1, attempts);
        }
        finally { release.SetResult(); }

        await run;
        Assert.False(stream.CanWrite);
        Assert.Same(cause, Assert.Single(sink.Finished, e => e.Result.Node.StepId == "preflight").Result.Exception);
        Assert.Equal(StepStatus.Passed, (await waiter).StatusOf("step"));
        Assert.Equal(2, attempts);
    }

    [Fact]
    public async Task A_failed_preflight_is_retried_by_the_next_session()
    {
        var runs = 0;
        var preflight = new ProcessPreflight(_ => ++runs == 1
            ? Task.FromException(new InvalidOperationException("container runtime not running"))
            : Task.CompletedTask);

        var first = await Session(preflight);
        var second = await Session(preflight);

        Assert.Equal(2, runs);
        Assert.Equal(StepStatus.Skipped, first.StatusOf("step"));
        Assert.Equal(StepStatus.Passed, second.StatusOf("step"));
    }

    [Fact]
    public async Task A_preflight_that_throws_before_returning_a_task_is_retried_by_the_next_session()
    {
        // Not async: the exception leaves the delegate itself, there is no task to carry it.
        var runs = 0;
        var preflight = new ProcessPreflight(_ => ++runs == 1
            ? throw new InvalidOperationException("container runtime not running")
            : Task.CompletedTask);

        var first = await Session(preflight);
        var second = await Session(preflight);

        Assert.Equal(2, runs);
        Assert.Equal(StepStatus.Failed, first.StatusOf("preflight"));
        Assert.Equal(StepStatus.Skipped, first.StatusOf("step"));
        Assert.Equal(StepStatus.Passed, second.StatusOf("preflight"));
        Assert.Equal(StepStatus.Passed, second.StatusOf("step"));
    }
}
