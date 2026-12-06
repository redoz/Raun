using System.Collections.Concurrent;
using Microsoft.Extensions.DependencyInjection;
using Raun.Model;
using Raun.Reporting;
using Raun.Running;
using Xunit;

namespace Raun.Test;

public sealed class AsyncServiceScopeTests
{
    [Theory]
    [InlineData("success")]
    [InlineData("failure")]
    [InlineData("cancellation")]
    public async Task Async_only_services_are_disposed_once_after_required_cleanup(string outcome)
    {
        using var cancellation = new CancellationTokenSource();
        var service = new AsyncOnly(() => ValueTask.CompletedTask);
        await using var provider = new ServiceCollection().AddScoped(_ => service).BuildServiceProvider();
        var cleanupRan = false;
        var definition = TeardownTimeoutTests.Definition(ctx =>
        {
            Assert.Same(service, ctx.Services!.GetRequiredService<AsyncOnly>());
            ctx.OnTeardown(Cleanup.Required, cleanup =>
            {
                Assert.Same(service, cleanup.Services!.GetRequiredService<AsyncOnly>());
                Assert.Equal(0, service.Disposals);
                cleanupRan = true;
                return Task.CompletedTask;
            });
        }, body: ctx =>
        {
            if (outcome == "failure") throw new InvalidOperationException("step failed");
            if (outcome == "cancellation")
            {
                cancellation.Cancel();
                ctx.CancellationToken.ThrowIfCancellationRequested();
            }
            return Task.CompletedTask;
        });
        var sink = new Sink();
        await new RunLoop(() => [definition], services: provider)
            .RunAsync(null, sink, cancellation.Token);
        Assert.True(cleanupRan);
        Assert.Equal(1, service.Disposals);
        Assert.Single(sink.Events.OfType<RunFinished>());
    }

    [Fact]
    public async Task Exclusive_admission_and_run_completion_wait_for_async_disposal()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var service = new AsyncOnly(async () => { entered.SetResult(); await release.Task; });
        await using var provider = new ServiceCollection().AddScoped(_ => service).BuildServiceProvider();
        var successorRan = false;
        var first = TeardownTimeoutTests.Definition(ctx => ctx.Services!.GetRequiredService<AsyncOnly>(),
            uses: [new ContendedResourceUse(typeof(Exclusive), LockMode.Exclusive)]);
        var second = new ScenarioDefinition
        {
            ScenarioId = "successor", DisplayName = "successor", MethodName = "Scope.Successor", Namespace = "", TypeName = "Scope",
            Uses = first.Uses,
            Nodes = [new ScenarioNode
            {
                Index = 0, StepId = "next", Phase = "Then", OperationName = "Next", DisplayNameTemplate = "next",
                DependsOn = [], Invoke = (_, _) => { successorRan = true; return Task.FromResult<object?>(null); },
            }],
        };
        var run = new RunLoop(() => [first, second], new() { MaxParallelScenarios = 2 }, services: provider)
            .RunAsync(null, new Sink(), CancellationToken.None).AsTask();
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(successorRan);
            Assert.False(run.IsCompleted);
        }
        finally { release.TrySetResult(); }
        await run.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.True(successorRan);
        Assert.Equal(1, service.Disposals);
    }

    [Fact]
    public async Task Disposal_failure_drains_siblings_and_publishes_RunFinished_before_rethrowing()
    {
        var siblingEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseSibling = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var disposalEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var error = new InvalidOperationException("dispose failed");
        var service = new AsyncOnly(() => { disposalEntered.SetResult(); throw error; });
        await using var provider = new ServiceCollection().AddScoped(_ => service).BuildServiceProvider();
        var first = TeardownTimeoutTests.Definition(ctx => ctx.Services!.GetRequiredService<AsyncOnly>(),
            body: async _ => await siblingEntered.Task);
        var second = new ScenarioDefinition
        {
            ScenarioId = "sibling", DisplayName = "sibling", MethodName = "Scope.Sibling", Namespace = "", TypeName = "Scope",
            Nodes = [new ScenarioNode
            {
                Index = 0, StepId = "sibling", Phase = "Then", OperationName = "Sibling", DisplayNameTemplate = "sibling",
                DependsOn = [], Invoke = async (_, _) => { siblingEntered.SetResult(); await releaseSibling.Task; return null; },
            }],
        };
        var sink = new Sink();
        var run = new RunLoop(() => [first, second], new() { MaxParallelScenarios = 2 }, services: provider)
            .RunAsync(null, sink, CancellationToken.None).AsTask();
        try
        {
            await disposalEntered.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(run.IsCompleted);
        }
        finally { releaseSibling.TrySetResult(); }
        var actual = await Assert.ThrowsAsync<ScenarioRunException>(() => run);
        Assert.Same(error, actual.InnerException);
        Assert.Contains("dispose failed", actual.Message, StringComparison.Ordinal);
        Assert.Equal(1, service.Disposals);
        Assert.Contains(sink.Events.OfType<ScenarioFinished>(), e => e.Definition.ScenarioId == "sibling");
        Assert.Single(sink.Events.OfType<RunFinished>());
    }

    [Fact]
    public async Task Skipped_scenario_formatting_scopes_also_dispose_async_only_services()
    {
        var instances = new List<AsyncOnly>();
        await using var provider = new ServiceCollection()
            .AddScoped(_ =>
            {
                var instance = new AsyncOnly(() => ValueTask.CompletedTask);
                instances.Add(instance);
                return instance;
            })
            .AddScoped(sp =>
            {
                sp.GetRequiredService<AsyncOnly>();
                return new ResourceIdentityResolver();
            }).BuildServiceProvider();
        var definition = TeardownTimeoutTests.Definition(_ => throw new InvalidOperationException("must not run"));
        var sink = new Sink();
        await new RunLoop(() => [definition], services: provider,
            preflight: _ => throw new InvalidOperationException("preflight failed"))
            .RunAsync(null, sink, CancellationToken.None);
        Assert.Equal(2, instances.Count);
        Assert.All(instances, instance => Assert.Equal(1, instance.Disposals));
        Assert.All(sink.Events.OfType<StepFinished>().Where(e => e.Definition == definition),
            e => Assert.Equal(StepStatus.Skipped, e.Result.Status));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Disposal_that_outlasts_its_deadline_is_waited_for_and_fails_the_run(bool skipped)
    {
        var clock = new ManualClock();
        var disposed = false;
        var service = new AsyncOnly(async () =>
        {
            clock.Advance(TimeSpan.FromSeconds(61));
            await clock.SeenByTheWatchdog();
            disposed = true;
        });
        await using var provider = new ServiceCollection()
            .AddScoped(_ => service)
            .AddScoped(sp =>
            {
                sp.GetRequiredService<AsyncOnly>();
                return new ResourceIdentityResolver();
            }).BuildServiceProvider();
        var definition = TeardownTimeoutTests.Definition(_ => { });
        var sink = new Sink();
        var loop = new RunLoop(() => [definition], services: provider,
            preflight: skipped ? _ => throw new InvalidOperationException("preflight failed") : null) { DeadlineClock = clock.Seam };

        var error = await Record.ExceptionAsync(() => loop.RunAsync(null, sink, CancellationToken.None).AsTask().WaitAsync(TimeSpan.FromSeconds(10)));

        Assert.True(disposed);
        var faults = (error as AggregateException)?.InnerExceptions ?? [error!];
        var fault = Assert.Single(faults.Cast<ScenarioRunException>(), f => f.ScenarioId == definition.ScenarioId);
        Assert.IsType<TimeoutException>(fault.InnerException);
        Assert.Contains("disposal of the service scope of scenario 'cleanup scenario'", fault.Message, StringComparison.Ordinal);
        Assert.Contains(sink.Events.OfType<ScenarioFinished>(), e => e.Definition == definition);
        Assert.Single(sink.Events.OfType<RunFinished>());
    }

    [Fact]
    public async Task A_preflight_scope_that_cannot_be_disposed_fails_the_run_and_the_scenarios_still_run()
    {
        var instances = 0;
        await using var provider = new ServiceCollection()
            .AddScoped(_ => Interlocked.Increment(ref instances) == 1
                ? new AsyncOnly(() => throw new InvalidOperationException("preflight scope is stuck"))
                : new AsyncOnly(() => ValueTask.CompletedTask))
            .BuildServiceProvider();
        var definition = TeardownTimeoutTests.Definition(ctx => ctx.Services!.GetRequiredService<AsyncOnly>());
        var sink = new Sink();

        var fault = await Assert.ThrowsAsync<ScenarioRunException>(() => new RunLoop(() => [definition], services: provider,
                preflight: ctx => { ctx.Services!.GetRequiredService<AsyncOnly>(); return Task.CompletedTask; })
            .RunAsync(null, sink, CancellationToken.None).AsTask());

        Assert.Equal(Preflight.ScenarioId, fault.ScenarioId);
        Assert.Contains("preflight scope is stuck", fault.Message, StringComparison.Ordinal);
        var finished = Assert.Single(sink.Events.OfType<ScenarioFinished>(), e => e.Definition == definition);
        Assert.Equal(ScenarioStatus.Passed, finished.Outcome.Status);
        Assert.Single(sink.Events.OfType<RunFinished>());
    }

    [Fact]
    public async Task A_skipped_scenario_whose_scope_cannot_be_disposed_does_not_hide_the_ones_after_it()
    {
        await using var provider = new ServiceCollection()
            .AddScoped(_ => new AsyncOnly(() => throw new InvalidOperationException("stuck")))
            .AddScoped(sp =>
            {
                sp.GetRequiredService<AsyncOnly>();
                return new ResourceIdentityResolver();
            }).BuildServiceProvider();
        var definitions = new[] { "one", "two" }.Select(id => new ScenarioDefinition
        {
            ScenarioId = id, DisplayName = id, MethodName = id, Namespace = "", TypeName = "", Nodes = TeardownTimeoutTests.Definition(_ => { }).Nodes,
        }).ToList();
        var sink = new Sink();

        var error = await Assert.ThrowsAsync<AggregateException>(() => new RunLoop(() => definitions, services: provider,
                preflight: _ => throw new InvalidOperationException("preflight failed"))
            .RunAsync(null, sink, CancellationToken.None).AsTask());

        Assert.Equal(
            [Preflight.ScenarioId, "one", "two"], error.InnerExceptions.Cast<ScenarioRunException>().Select(e => e.ScenarioId));
        Assert.Equal(
            [Preflight.ScenarioId, "one", "two"], sink.Events.OfType<ScenarioFinished>().Select(e => e.Definition.ScenarioId));
    }

    private sealed class AsyncOnly(Func<ValueTask> dispose) : IAsyncDisposable
    {
        public int Disposals { get; private set; }
        public ValueTask DisposeAsync() { Disposals++; return dispose(); }
    }
    [ExclusiveResource]
    public sealed class Exclusive;
    private sealed class Sink : IRunEventSink
    {
        public ConcurrentQueue<RunEvent> Events { get; } = new();
        public ValueTask PublishAsync(RunEvent evt) { Events.Enqueue(evt); return ValueTask.CompletedTask; }
    }
}
