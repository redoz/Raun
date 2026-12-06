using Raun.Model;
using Raun.Scheduling;
using Xunit;

namespace Raun.Test;

/// <summary>
/// The scenario-wide timeout from <c>[Scenario(Timeout = …)]</c>. Unlike a per-step timeout it has to
/// retain ownership until a cancelled body stops, and leave a failure behind, not a skip,
/// so the run reports red. Teardown still runs, because a timed-out scenario is the case where leaked
/// resources hurt most.
/// </summary>
public class ScenarioTimeoutTests
{
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(10);

    private static ScenarioNode Node(
        int index,
        Func<IStepInputs, ScenarioContext, Task<object?>> invoke,
        int[]? dependsOn = null) => new()
    {
        Index = index,
        StepId = $"step-{index}",
        Phase = "Given",
        OperationName = $"Op{index}",
        DisplayNameTemplate = $"op {index}",
        DependsOn = dependsOn ?? [],
        Invoke = invoke,
    };

    private static ScenarioNode TeardownNode(int index) => new()
    {
        Index = index,
        StepId = $"step-{index}",
        Phase = "Then",
        OperationName = "Teardown",
        DisplayNameTemplate = "Teardown",
        DependsOn = [],
        Kind = NodeKind.Teardown,
        Invoke = (_, _) => Task.FromResult<object?>(null),
    };

    private static ScenarioDefinition Def(TimeSpan? timeout, params ScenarioNode[] nodes) => new()
    {
        ScenarioId = "scn",
        DisplayName = "scenario",
        MethodName = "Ns.Scn", Namespace = "", TypeName = "Ns",
        Timeout = timeout,
        Nodes = nodes,
    };

    private static async Task<T> WithTimeout<T>(Task<T> task)
    {
        var done = await Task.WhenAny(task, Task.Delay(Generous));
        Assert.True(done == task, "operation did not complete within the test timeout");
        return await task;
    }

    [Fact]
    public async Task A_scenario_timeout_keeps_ownership_until_the_body_stops()
    {
        var clock = new ManualClock();
        var canceled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var cleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var lateCleanup = false;
        var def = Def(
            Deadline,
            Node(0, async (_, ctx) =>
            {
                using var registration = ctx.CancellationToken.Register(() => canceled.TrySetResult());
                ctx.OnTeardown(Cleanup.Required, () => { cleanup.TrySetResult(); return Task.CompletedTask; });
                clock.Advance(Deadline);
                await release.Task;
                ctx.OnTeardown(Cleanup.Required, () => { lateCleanup = true; return Task.CompletedTask; });
                return null;
            }),
            Node(1, (_, _) => Task.FromResult<object?>(null), dependsOn: [0]),
            TeardownNode(2));

        var run = new ScenarioScheduler { DeadlineClock = clock.Seam }.RunAsync(def);
        try
        {
            await canceled.Task.WaitAsync(Generous);
            await Task.WhenAny(cleanup.Task, Task.Delay(100));
            Assert.False(cleanup.Task.IsCompleted, "cleanup ran while the timed-out body was alive");
            Assert.False(run.IsCompleted, "scenario released ownership while its body was alive");
        }
        finally
        {
            release.TrySetResult();
        }
        var results = await WithTimeout(run);
        Assert.Equal(StepStatus.Failed, results[0].Status);
        Assert.IsType<TimeoutException>(results[0].Exception);
        Assert.Equal(StepStatus.Skipped, results[1].Status);
        Assert.Equal(ScenarioScheduler.TimedOutSkipReason, results[1].SkipReason);
        Assert.Equal(StepStatus.Passed, results[2].Status);
        Assert.True(cleanup.Task.IsCompleted);
        Assert.True(lateCleanup, "cleanup registered during cancellation grace was lost");
    }

    [Fact]
    public async Task A_cooperative_step_canceled_by_the_timeout_still_fails()
    {
        var clock = new ManualClock();
        var def = Def(
            Deadline,
            Node(0, async (_, ctx) =>
            {
                clock.Advance(Deadline);
                await Task.Delay(TimeSpan.FromSeconds(10), ctx.CancellationToken);
                return null;
            }),
            TeardownNode(1));

        var results = await WithTimeout(new ScenarioScheduler { DeadlineClock = clock.Seam }.RunAsync(def));

        Assert.Equal(StepStatus.Failed, results[0].Status);
        Assert.IsType<TimeoutException>(results[0].Exception);
        Assert.Equal(StepFailureKind.Timeout, results[0].FailureKind);
        Assert.Equal(ScenarioStatus.TimedOut, ScenarioOutcome.Of(results).Status);
    }

    [Fact]
    public async Task A_scenario_inside_its_timeout_runs_normally()
    {
        var def = Def(
            TimeSpan.FromSeconds(10),
            Node(0, (_, _) => Task.FromResult<object?>(null)),
            Node(1, (_, _) => Task.FromResult<object?>(null), dependsOn: [0]),
            TeardownNode(2));

        var results = await WithTimeout(new ScenarioScheduler().RunAsync(def));

        Assert.All(results, r => Assert.Equal(StepStatus.Passed, r.Status));
    }

    [Fact]
    public async Task A_timeout_of_zero_or_less_means_no_timeout()
    {
        // The generator writes whatever the attribute said; 0 is the property's default, i.e. "unset".
        var def = Def(
            TimeSpan.Zero,
            Node(0, async (_, _) => { await Task.Delay(50); return null; }),
            TeardownNode(1));

        var results = await WithTimeout(new ScenarioScheduler().RunAsync(def));

        Assert.All(results, r => Assert.Equal(StepStatus.Passed, r.Status));
    }

    [Fact]
    public async Task A_deadline_that_passes_between_steps_fails_the_next_step()
    {
        var ran = new List<int>();
        var def = Def(
            Deadline,
            Recorded(0, ran),
            Recorded(1, ran, dependsOn: [0]),
            Recorded(2, ran, dependsOn: [1]),
            TeardownNode(3));

        var (results, observer) = await RunWithDeadlineAfter(def, step: 0);

        Assert.Equal([0], ran);
        Assert.Equal(StepStatus.Passed, results[0].Status);
        Assert.Equal(StepStatus.Failed, results[1].Status);
        Assert.True(results[1].TimedOut);
        Assert.Equal(StepFailureKind.Timeout, results[1].FailureKind);
        Assert.Contains("'op 1'", Assert.IsType<TimeoutException>(results[1].Exception).Message, StringComparison.Ordinal);
        Assert.Equal(StepStatus.Skipped, results[2].Status);
        Assert.Equal(ScenarioScheduler.TimedOutSkipReason, results[2].SkipReason);
        Assert.Equal(StepStatus.Passed, results[3].Status);
        var outcome = ScenarioOutcome.Of(results);
        Assert.Equal(ScenarioStatus.TimedOut, outcome.Status);
        Assert.Same(results[1], outcome.Decisive);
        Assert.Equal(["start 0", "finish 0", "start 1", "finish 1", "start 2", "finish 2", "start 3", "finish 3"], observer.Calls);
    }

    [Fact]
    public async Task A_deadline_that_passes_between_steps_fails_one_of_the_steps_that_were_ready()
    {
        var ran = new List<int>();
        var def = Def(Deadline, Recorded(0, ran), Recorded(1, ran, dependsOn: [0]), Recorded(2, ran, dependsOn: [0]));

        var (results, _) = await RunWithDeadlineAfter(def, step: 0);

        Assert.Equal([StepStatus.Passed, StepStatus.Failed, StepStatus.Skipped], results.Select(r => r.Status));
        Assert.Equal(ScenarioScheduler.TimedOutSkipReason, results[2].SkipReason);
    }

    [Fact]
    public async Task A_deadline_that_passes_after_the_last_step_is_not_a_timeout()
    {
        var ran = new List<int>();
        var def = Def(Deadline, Recorded(0, ran), Recorded(1, ran, dependsOn: [0]), TeardownNode(2));

        var (results, _) = await RunWithDeadlineAfter(def, step: 1);

        Assert.All(results, r => Assert.Equal(StepStatus.Passed, r.Status));
    }

    [Fact]
    public async Task A_deadline_with_only_an_untaken_arm_and_a_merge_left_is_not_a_timeout()
    {
        var ran = new List<int>();
        var def = Def(
            Deadline,
            Condition(0, arm: 0),
            Recorded(1, ran, dependsOn: [0], guards: [new Guard(0, 0)]),
            Recorded(2, ran, dependsOn: [0], guards: [new Guard(0, 1)]),
            Recorded(3, ran, dependsOn: [2]),
            Merge(4, sources: [1, 2]));

        var (results, _) = await RunWithDeadlineAfter(def, step: 1);

        Assert.Equal(
            [StepStatus.Passed, StepStatus.Passed, StepStatus.NotTaken, StepStatus.NotTaken, StepStatus.Passed],
            results.Select(r => r.Status));
        Assert.Equal(ScenarioStatus.Passed, ScenarioOutcome.Of(results).Status);
    }

    [Fact]
    public async Task A_deadline_that_passes_after_a_branch_decision_fails_a_step_of_the_arm_that_was_chosen()
    {
        var ran = new List<int>();
        var def = Def(
            Deadline,
            Condition(0, arm: 1),
            Recorded(1, ran, dependsOn: [0], guards: [new Guard(0, 0)]),
            Recorded(2, ran, dependsOn: [0], guards: [new Guard(0, 1)]));

        var (results, _) = await RunWithDeadlineAfter(def, step: 0);

        Assert.Equal([StepStatus.Passed, StepStatus.NotTaken, StepStatus.Failed], results.Select(r => r.Status));
        Assert.True(results[2].TimedOut);
    }

    [Theory]
    [InlineData(NodeKind.Case)]
    [InlineData(NodeKind.Array)]
    public async Task A_deadline_with_plumbing_next_fails_the_step_behind_it(NodeKind plumbing)
    {
        // A reporter hides plumbing, so a failure recorded there would be seen by no one.
        var ran = new List<int>();
        var def = Def(
            Deadline,
            Recorded(0, ran),
            Recorded(1, ran, dependsOn: [0], kind: plumbing),
            Recorded(2, ran, dependsOn: [1]));

        var (results, _) = await RunWithDeadlineAfter(def, step: 0);

        Assert.Equal([StepStatus.Passed, StepStatus.Skipped, StepStatus.Failed], results.Select(r => r.Status));
        Assert.True(results[2].TimedOut);
    }

    [Fact]
    public async Task Plumbing_the_deadline_cuts_short_passes_the_timeout_on_to_the_step_behind_it()
    {
        var clock = new ManualClock();
        var def = Def(
            Deadline,
            Node(0, (_, _) => Task.FromResult<object?>(null)),
            new ScenarioNode
            {
                Index = 1, StepId = "step-1", Phase = "Given", OperationName = "Op1", DisplayNameTemplate = "op 1",
                DependsOn = [0], Kind = NodeKind.Case,
                Invoke = async (_, ctx) =>
                {
                    clock.Advance(Deadline * 2);
                    await Task.Delay(Generous, ctx.CancellationToken);
                    return null;
                },
            },
            Node(2, (_, _) => Task.FromResult<object?>(null), dependsOn: [1]));
        var observer = new Recorder(_ => Task.CompletedTask);

        var results = await WithTimeout(new ScenarioScheduler { DeadlineClock = clock.Seam }.RunAsync(def, observer: observer));

        Assert.Equal([StepStatus.Passed, StepStatus.Skipped, StepStatus.Failed], results.Select(r => r.Status));
        Assert.True(results[2].TimedOut);
        Assert.Equal(["start 0", "finish 0", "start 1", "start 2", "finish 2", "finish 1"], observer.Calls);
    }

    [Fact]
    public async Task A_deadline_after_a_failure_still_says_which_steps_the_failure_skipped()
    {
        var ran = new List<int>();
        var def = Def(
            Deadline,
            Node(0, (_, _) => throw new InvalidOperationException("broken")),
            Recorded(1, ran, dependsOn: [0]),
            TeardownNode(2));

        var (results, _) = await RunWithDeadlineAfter(def, step: 0);

        Assert.Equal("dependency failed: Op0", results[1].SkipReason);
        Assert.Equal(ScenarioStatus.Failed, ScenarioOutcome.Of(results).Status);
    }

    [Fact]
    public async Task A_filtered_run_answers_for_the_deadline_with_a_selected_step()
    {
        var ran = new List<int>();
        var def = Def(
            Deadline,
            Recorded(0, ran),
            Recorded(1, ran, dependsOn: [0]),
            Recorded(2, ran, dependsOn: [0]),
            TeardownNode(3));

        var (cut, _) = await RunWithDeadlineAfter(def, step: 0, targets: new HashSet<int> { 2 });
        var (done, _) = await RunWithDeadlineAfter(def, step: 0, targets: new HashSet<int> { 0 });

        Assert.Equal(ScenarioScheduler.NotSelectedSkipReason, cut[1].SkipReason);
        Assert.Equal(StepStatus.Failed, cut[2].Status);
        Assert.Equal(ScenarioStatus.Passed, ScenarioOutcome.Of(done).Status);
    }

    [Fact]
    public async Task A_host_cancellation_between_steps_fails_nothing()
    {
        using var host = new CancellationTokenSource();
        var clock = new ManualClock();
        var ran = new List<int>();
        var def = Def(Deadline, Recorded(0, ran), Recorded(1, ran, dependsOn: [0]));
        var observer = new Recorder(async result =>
        {
            if (result.Node.Index == 0)
            {
                await host.CancelAsync();
                clock.Advance(Deadline * 2);
                await clock.SeenByTheWatchdog();
            }
        });

        var results = await WithTimeout(
            new ScenarioScheduler { DeadlineClock = clock.Seam }.RunAsync(def, observer: observer, cancellationToken: host.Token));

        Assert.Equal(StepStatus.Skipped, results[1].Status);
        Assert.Equal(ScenarioStatus.Canceled, ScenarioOutcome.Of(results).Status);
    }

    private static readonly TimeSpan Deadline = TimeSpan.FromMinutes(5);

    /// <summary>Runs on a clock that stands still, except that the deadline passes while the
    /// observer hears that <paramref name="step"/> finished: with nothing running.</summary>
    private static async Task<(IReadOnlyList<StepResult> Results, Recorder Observer)> RunWithDeadlineAfter(
        ScenarioDefinition definition, int step, IReadOnlySet<int>? targets = null)
    {
        var clock = new ManualClock();
        var observer = new Recorder(async result =>
        {
            if (result.Node.Index == step)
            {
                clock.Advance(Deadline * 2);
                await clock.SeenByTheWatchdog();
            }
        });
        var results = await WithTimeout(
            new ScenarioScheduler { DeadlineClock = clock.Seam }.RunAsync(definition, observer: observer, targets: targets));
        return (results, observer);
    }

    private sealed class Recorder(Func<StepResult, Task> finished) : IStepObserver
    {
        public List<string> Calls { get; } = [];

        public Task OnStepStartingAsync(StepContext context)
        {
            Calls.Add($"start {context.Node.Index}");
            return Task.CompletedTask;
        }

        public Task OnStepFinishedAsync(StepResult result)
        {
            Calls.Add($"finish {result.Node.Index}");
            return finished(result);
        }
    }

    private static ScenarioNode Recorded(
        int index, List<int> ran, int[]? dependsOn = null, Guard[]? guards = null, NodeKind kind = NodeKind.Step) => new()
    {
        Index = index,
        StepId = $"step-{index}",
        Phase = "Given",
        OperationName = $"Op{index}",
        DisplayNameTemplate = $"op {index}",
        DependsOn = dependsOn ?? [],
        Guards = guards ?? [],
        Kind = kind,
        Invoke = (_, _) =>
        {
            lock (ran) { ran.Add(index); }
            return Task.FromResult<object?>(null);
        },
    };

    private static ScenarioNode Condition(int index, int arm) => new()
    {
        Index = index,
        StepId = $"step-{index}",
        Phase = "Given",
        OperationName = $"Op{index}",
        DisplayNameTemplate = $"op {index}",
        DependsOn = [],
        Arms = ["if", "else"],
        SelectArm = _ => arm,
        Invoke = (_, _) => Task.FromResult<object?>(null),
    };

    private static ScenarioNode Merge(int index, int[] sources) => new()
    {
        Index = index,
        StepId = $"step-{index}",
        Phase = "Given",
        OperationName = $"Op{index}",
        DisplayNameTemplate = $"op {index}",
        DependsOn = [],
        Kind = NodeKind.Merge,
        MergeSources = sources,
    };

    [Fact]
    public async Task Host_cancellation_still_skips_rather_than_fails()
    {
        using var cts = new CancellationTokenSource();
        var def = Def(
            TimeSpan.FromSeconds(30),
            Node(0, async (_, ctx) =>
            {
                await cts.CancelAsync();
                await Task.Delay(TimeSpan.FromSeconds(10), ctx.CancellationToken);
                return null;
            }),
            Node(1, (_, _) => Task.FromResult<object?>(null), dependsOn: [0]),
            TeardownNode(2));

        var results = await WithTimeout(new ScenarioScheduler().RunAsync(def, cancellationToken: cts.Token));

        Assert.Equal(StepStatus.Skipped, results[0].Status);
        Assert.Equal(ScenarioScheduler.CanceledSkipReason, results[0].SkipReason);
        Assert.Equal(StepStatus.Skipped, results[1].Status);
    }
}
