using Microsoft.Extensions.DependencyInjection;
using Raun.Model;
using Raun.Reporting;
using Raun.Running;
using Raun.Scheduling;
using Xunit;

namespace Raun.Test;

/// <summary>Invocation lifetime owns scenario scope and contention, including timeout grace.</summary>
public class TimeoutOwnershipTests
{
    [Theory]
    [InlineData(1, 10, "Step")]
    [InlineData(10, 1, "Scenario")]
    [InlineData(1, 2, "Step")]
    [InlineData(2, 1, "Scenario")]
    [InlineData(1, 1, "Scenario")]
    [InlineData(3, 10, "Step")]
    [InlineData(4, 4, null)]
    public async Task Completion_checks_deadlines_before_the_next_poll(int step, int scenario, string? owner)
    {
        // Only the synchronous body and its completion see the elapsed time. The
        // watchdog thread still sees the instant before the body started.
        Thread? completing = null;
        var clock = new DeadlineClock(() => Thread.CurrentThread == Volatile.Read(ref completing)
            ? System.Diagnostics.Stopwatch.Frequency * 3 / 1000 : 0);
        var definition = Definition("between-polls", (_, _) =>
        {
            Volatile.Write(ref completing, Thread.CurrentThread);
            return Task.FromResult<object?>(null);
        }, TimeSpan.FromMilliseconds(scenario), TimeSpan.FromMilliseconds(step));
        var results = await new ScenarioScheduler { DeadlineClock = clock }.RunAsync(definition);
        Assert.Equal(StepStatus.Passed, results[1].Status);
        if (owner is null)
        {
            Assert.Equal(StepStatus.Passed, results[0].Status);
            return;
        }

        Assert.Equal(StepStatus.Failed, results[0].Status);
        Assert.StartsWith(owner + " '", Assert.IsType<TimeoutException>(results[0].Exception).Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scope_and_exclusive_admission_wait_for_the_timed_out_body(bool scenarioTimeout)
    {
        using var provider = new ServiceCollection().AddScoped(_ => new Scoped()).BuildServiceProvider();
        var clock = new ManualClock();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var successor = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        Scoped? captured = null;
        var cleaned = false;
        var first = Definition("first", async (_, ctx) =>
        {
            captured = ctx.Services!.GetRequiredService<Scoped>();
            using var registration = ctx.CancellationToken.Register(() => canceled.TrySetResult());
            ctx.OnTeardown(Cleanup.Required, () => { Assert.False(captured.Disposed); cleaned = true; return Task.CompletedTask; });
            entered.TrySetResult();
            await release.Task;
            Assert.False(captured.Disposed);
            return null;
        }, scenarioTimeout ? TimeSpan.FromMilliseconds(100) : null, scenarioTimeout ? null : TimeSpan.FromMilliseconds(100));
        var second = Definition("second", (_, _) =>
        {
            Assert.True(cleaned);
            Assert.True(captured!.Disposed);
            successor.TrySetResult();
            return Task.FromResult<object?>(null);
        });
        var loop = new RunLoop(() => [first, second], new() { MaxParallelScenarios = 2, CancellationGracePeriod = TimeSpan.FromSeconds(5) }, services: provider) { DeadlineClock = clock.Seam };
        var run = loop.RunAsync(null, new Sink(), CancellationToken.None).AsTask();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(200));
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await Task.WhenAny(successor.Task, Task.Delay(100));
            Assert.False(captured!.Disposed);
            Assert.False(cleaned);
            Assert.False(successor.Task.IsCompleted);
        }
        finally { release.TrySetResult(); }
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(successor.Task.IsCompleted);
    }

    [Fact]
    public async Task Cancellation_callbacks_keep_ownership_after_the_body_returns()
    {
        var clock = new ManualClock();
        var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var stopped = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleaned = false;
        CancellationTokenRegistration registration = default;
        var definition = Definition("callback", async (_, ctx) =>
        {
            registration = ctx.CancellationToken.Register(() =>
            {
                entered.TrySetResult();
                release.Task.GetAwaiter().GetResult();
            });
            ctx.OnTeardown(Cleanup.Required, () => { cleaned = true; return Task.CompletedTask; });
            registered.TrySetResult();
            await entered.Task;
            stopped.TrySetResult();
            return null;
        }, stepTimeout: TimeSpan.FromMilliseconds(50));
        var run = new ScenarioScheduler { DeadlineClock = clock.Seam }.RunAsync(definition);
        try
        {
            await registered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(100));
            await stopped.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(cleaned);
            Assert.False(run.IsCompleted);
        }
        finally { release.TrySetResult(); }
        var results = await run.WaitAsync(TimeSpan.FromSeconds(5));
        registration.Dispose();
        Assert.Equal(StepStatus.Failed, results[0].Status);
        Assert.True(cleaned);
    }

    [Fact]
    public async Task Host_cancellation_wins_over_a_later_scenario_deadline()
    {
        using var host = new CancellationTokenSource();
        var clock = new ManualClock();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var definition = Definition("host", async (_, ctx) =>
        {
            using var registration = ctx.CancellationToken.Register(() => canceled.TrySetResult());
            entered.TrySetResult();
            await release.Task;
            return null;
        }, scenarioTimeout: TimeSpan.FromMilliseconds(150));
        var run = new ScenarioScheduler { DeadlineClock = clock.Seam }.RunAsync(definition, cancellationToken: host.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await host.CancelAsync();
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(250));
            await clock.SeenByTheWatchdog().WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { release.TrySetResult(); }
        var results = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(StepStatus.Skipped, results[0].Status);
        Assert.Equal(ScenarioScheduler.CanceledSkipReason, results[0].SkipReason);
    }

    [Fact]
    public async Task Step_timeout_wins_over_later_host_cancellation()
    {
        using var host = new CancellationTokenSource();
        var clock = new ManualClock();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var definition = Definition("step-first", async (_, ctx) =>
        {
            using var registration = ctx.CancellationToken.Register(() => canceled.TrySetResult());
            entered.TrySetResult();
            await release.Task;
            return null;
        }, stepTimeout: TimeSpan.FromMilliseconds(50));
        var run = new ScenarioScheduler { DeadlineClock = clock.Seam }.RunAsync(definition, cancellationToken: host.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(60));
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            await host.CancelAsync();
            await clock.SeenByTheWatchdog().WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { release.TrySetResult(); }
        var results = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(StepStatus.Failed, results[0].Status);
        Assert.IsType<TimeoutException>(results[0].Exception);
    }

    [Fact]
    public async Task Step_timeout_wins_over_a_later_scenario_timeout()
    {
        var clock = new ManualClock();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var definition = Definition("step-before-scenario", async (_, ctx) =>
        {
            using var registration = ctx.CancellationToken.Register(() => canceled.TrySetResult());
            entered.TrySetResult();
            await release.Task;
            return null;
        }, scenarioTimeout: TimeSpan.FromMilliseconds(150), stepTimeout: TimeSpan.FromMilliseconds(50));
        var run = new ScenarioScheduler { DeadlineClock = clock.Seam }.RunAsync(definition);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(60));
            await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            clock.Advance(TimeSpan.FromMilliseconds(250));
            await clock.SeenByTheWatchdog().WaitAsync(TimeSpan.FromSeconds(5));
        }
        finally { release.TrySetResult(); }
        var results = await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(StepStatus.Failed, results[0].Status);
        var error = Assert.IsType<TimeoutException>(results[0].Exception);
        Assert.StartsWith("Step '", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Scenario_cancellation_propagates_before_latching_child_deadlines()
    {
        using var root = new CancellationTokenSource();
        using var child = new CancellationTokenSource();
        using var watchdog = new CancellationWatchdog(TimeSpan.FromSeconds(5), CancellationToken.None);
        using var scenario = watchdog.Watch(root, TimeSpan.FromMilliseconds(1), "scenario", isScenario: true);
        using var operation = watchdog.Watch(child, TimeSpan.FromMilliseconds(1), "child");
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = child.Token.Register(() => canceled.TrySetResult());
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(scenario.TimedOut);
        Assert.False(operation.TimedOut, "scenario cancellation was already requested before the child deadline was processed");
    }

    [Fact]
    public async Task A_child_deadline_that_passes_while_the_watchdog_is_mid_pass_does_not_beat_the_scenario_deadline()
    {
        // The supervising thread can lose the processor between looking at the scenario and looking
        // at a step. Time that passes in that gap must not let the step's deadline latch as its own
        // timeout while the scenario, which started earlier and has the same deadline, was judged
        // "not yet": the clock below jumps exactly there.
        var clock = new JumpingClock();
        using var root = new CancellationTokenSource();
        using var child = new CancellationTokenSource();
        using var watchdog = new CancellationWatchdog(TimeSpan.FromSeconds(5), CancellationToken.None, clock.Read);
        using var scenario = watchdog.Watch(root, TimeSpan.FromMilliseconds(100), "scenario", isScenario: true);
        using var operation = watchdog.Watch(child, TimeSpan.FromMilliseconds(100), "child");
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = child.Token.Register(() => canceled.TrySetResult());

        clock.JumpAfterNextRead(before: TimeSpan.FromMilliseconds(50), after: TimeSpan.FromMilliseconds(500));

        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(scenario.TimedOut);
        Assert.False(operation.TimedOut, "the scenario deadline had passed too, and the scenario owns the timeout");
    }

    [Fact]
    public async Task A_step_deadline_earlier_than_the_scenario_deadline_owns_its_timeout_however_late_both_are_seen()
    {
        var clock = new JumpingClock();
        using var root = new CancellationTokenSource();
        using var child = new CancellationTokenSource();
        using var watchdog = new CancellationWatchdog(TimeSpan.FromSeconds(5), CancellationToken.None, clock.Read);
        using var scenario = watchdog.Watch(root, TimeSpan.FromMilliseconds(150), "scenario", isScenario: true);
        using var operation = watchdog.Watch(child, TimeSpan.FromMilliseconds(50), "child");
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = child.Token.Register(() => canceled.TrySetResult());

        clock.JumpAfterNextRead(before: TimeSpan.FromMilliseconds(10), after: TimeSpan.FromMilliseconds(500));

        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(operation.TimedOut, "the step's deadline passed 100 ms before the scenario's");
        Assert.True(scenario.TimedOut);
    }

    [Fact]
    public async Task A_run_cancelled_while_the_watchdog_looks_never_stops_a_step_before_its_scenario()
    {
        // The host token is not the watchdog's to lock: it can be cancelled while a pass is part-way
        // through the operations. Here that happens as the pass times out one step, before it looks
        // at the next. A step stopped for the run while its scenario's token is still live reports
        // the cancellation as its own failure.
        using var host = new CancellationTokenSource();
        var armed = false;
        var readsThisPass = 0;
        (bool Step, bool Scenario)? afterHostCancel = null;
        using var scenarioSource = new CancellationTokenSource();
        using var timedOutSource = new CancellationTokenSource();
        using var stepSource = new CancellationTokenSource();
        var seen = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        long Read()
        {
            if (Thread.CurrentThread.Name == "Raun cancellation watchdog" && Volatile.Read(ref armed) && ++readsThisPass == 2)
            {
                host.Cancel(); // the pass's second reading of the clock: the first step's cancellation
            }

            return 0;
        }

        void Looked()
        {
            readsThisPass = 0;
            if (host.IsCancellationRequested && afterHostCancel is null)
            {
                afterHostCancel = (stepSource.IsCancellationRequested, scenarioSource.IsCancellationRequested);
                seen.TrySetResult();
            }
        }

        using var watchdog = new CancellationWatchdog(TimeSpan.FromSeconds(5), host.Token, Read, afterPass: Looked);
        using var scenario = watchdog.Watch(scenarioSource, null, "scenario", isScenario: true);
        using var timedOut = watchdog.WatchBeforeItsTimeoutStarts(timedOutSource, TimeSpan.Zero, "timed-out step");
        using var step = watchdog.Watch(stepSource, null, "step");

        Volatile.Write(ref armed, true);
        timedOut.StartTimeout();
        await seen.Task.WaitAsync(TimeSpan.FromSeconds(5));

        Assert.False(afterHostCancel!.Value.Step && !afterHostCancel.Value.Scenario,
            "the step was cancelled for the run while its scenario's token was still live");
    }

    [Fact]
    public async Task A_timeout_does_not_count_until_it_is_started()
    {
        var clock = new ManualClock();
        using var source = new CancellationTokenSource();
        using var watchdog = new CancellationWatchdog(TimeSpan.FromSeconds(5), CancellationToken.None, clock.Read, afterPass: clock.Looked);
        using var operation = watchdog.WatchBeforeItsTimeoutStarts(source, TimeSpan.FromMilliseconds(100), "step");
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var registration = source.Token.Register(() => canceled.TrySetResult());

        clock.Advance(TimeSpan.FromSeconds(10));
        await clock.SeenByTheWatchdog().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(source.IsCancellationRequested);

        operation.StartTimeout();
        clock.Advance(TimeSpan.FromMilliseconds(99));
        await clock.SeenByTheWatchdog().WaitAsync(TimeSpan.FromSeconds(5));
        Assert.False(source.IsCancellationRequested);

        clock.Advance(TimeSpan.FromMilliseconds(1));
        await canceled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(operation.TimedOut);
    }

    [Fact]
    public async Task Time_a_step_spends_before_its_body_is_handed_to_a_thread_is_not_taken_from_its_timeout()
    {
        // A note is formatted at the launch, before the body is handed to a thread; this one takes
        // ten seconds of the deadline clock.
        var clock = new ManualClock();
        var ran = false;
        var definition = Definition("queued", async (_, ctx) =>
        {
            ran = true;
            await clock.SeenByTheWatchdog();
            ctx.CancellationToken.ThrowIfCancellationRequested();
            return null;
        }, stepTimeout: TimeSpan.FromMilliseconds(100), whileFormattingANote: () => clock.Advance(TimeSpan.FromSeconds(10)));

        var results = await new ScenarioScheduler { DeadlineClock = clock.Seam }.RunAsync(definition).WaitAsync(TimeSpan.FromSeconds(5));

        Assert.True(ran);
        Assert.Null(results[0].Exception);
        Assert.Equal(StepStatus.Passed, results[0].Status);
    }

    /// <summary>A clock that stands still until told to jump, and then jumps between two reads.</summary>
    private sealed class JumpingClock
    {
        private readonly object gate = new();
        private long now;
        private long? afterNextRead;

        public long Read()
        {
            lock (gate)
            {
                var value = now;
                if (afterNextRead is { } next)
                {
                    now = next;
                    afterNextRead = null;
                }

                return value;
            }
        }

        public void JumpAfterNextRead(TimeSpan before, TimeSpan after)
        {
            lock (gate)
            {
                now = Ticks(before);
                afterNextRead = Ticks(after);
            }
        }

        private static long Ticks(TimeSpan time) => (long)(time.TotalSeconds * System.Diagnostics.Stopwatch.Frequency);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(2147483648)]
    public void Invalid_grace_is_rejected(double milliseconds)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new ScenarioScheduler(cancellationGracePeriod: TimeSpan.FromMilliseconds(milliseconds)));
        Assert.Throws<ArgumentOutOfRangeException>(() => new RunLoop(() => [], new() { CancellationGracePeriod = TimeSpan.FromMilliseconds(milliseconds) }));
    }

    private static ScenarioDefinition Definition(string id, Func<IStepInputs, ScenarioContext, Task<object?>> body,
        TimeSpan? scenarioTimeout = null, TimeSpan? stepTimeout = null, Action? whileFormattingANote = null) => new()
    {
        ScenarioId = id, DisplayName = id, MethodName = id, Namespace = "", TypeName = "", Timeout = scenarioTimeout,
        Uses = [new ContendedResourceUse(typeof(Database), LockMode.Exclusive)],
        Nodes =
        [
            new ScenarioNode
            {
                Index = 0, StepId = id + "-body", Phase = "Given", OperationName = "Body",
                DisplayNameTemplate = id, DependsOn = [], Timeout = stepTimeout, Invoke = body,
                FormatNoteMessages = whileFormattingANote is null ? [] : [(_, _) => { whileFormattingANote(); return StepMessage.FromText(""); }],
            },
            new ScenarioNode
            {
                Index = 1, StepId = id + "-cleanup", Phase = "Then", OperationName = "Teardown",
                DisplayNameTemplate = "Teardown", DependsOn = [], Kind = NodeKind.Teardown,
                Invoke = (_, _) => Task.FromResult<object?>(null),
            },
        ],
    };

    [ExclusiveResource]
    private readonly struct Database : IContendedResource;
    private sealed class Scoped : IDisposable
    {
        public bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }
    private sealed class Sink : IRunEventSink
    {
        public ValueTask PublishAsync(RunEvent evt) => ValueTask.CompletedTask;
    }
}
