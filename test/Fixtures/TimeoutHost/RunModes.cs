#pragma warning disable CA1303 // Output is a fixed machine-readable regression-test protocol, not localized UI.
using Microsoft.Extensions.DependencyInjection;
using Raun;
using Raun.Model;
using Raun.Reporting;
using Raun.Reporting.Html;
using Raun.Running;

namespace TimeoutHost;

/// <summary>Whole runs that end with the host being terminated, for what the report and standard
/// error then say.</summary>
internal static class RunModes
{
    /// <summary>Runs the mode and returns true, or returns false when it is not one of these.</summary>
    public static async Task<bool> TryRunAsync(string mode, string[] arguments)
    {
        switch (mode)
        {
            case "report":
                await RunAsync(arguments[0], [Scenario("healthy scenario", Step(0, "healthy step")), HungAfterRecording()]);
                return true;
            case "report-preparation":
                await RunAsync(arguments[0], [Scenario("preparing scenario", HungInPreparation())]);
                return true;
            case "report-cleanup":
                await RunAsync(arguments[0], [Scenario("leaking scenario", StepWithHungCleanup(), Teardown(1))]);
                return true;
            case "report-disposal":
                await RunAsync(arguments[0], [Scenario("disposing scenario", Step(0, "a step that passed"))], new HungScope());
                return true;
            case "siblings":
                using (var both = new Barrier(2))
                {
                    await RunAsync(arguments[0], [Scenario("wide scenario", Deadlines.Timeout, Hung(0, "left", both), Hung(1, "right", both))]);
                }

                return true;
            case "two-runs":
                using (var both = new Barrier(2))
                {
                    await Task.WhenAll(
                        Loop([Scenario("one", Deadlines.Timeout, Hung(0, "first hung step", both))]).RunAsync(null, new SlowLastWords(), default).AsTask(),
                        Loop([Scenario("two", Deadlines.Timeout, Hung(0, "second hung step", both))]).RunAsync(null, new SlowLastWords(), default).AsTask());
                }

                return true;
            default:
                return false;
        }
    }

    private static async Task RunAsync(string report, ScenarioDefinition[] scenarios, IServiceProvider? services = null)
        => await Loop(scenarios, services).RunAsync(selector: null, new HtmlReportSink(report, TimeProvider.System), CancellationToken.None);

    private static RunLoop Loop(ScenarioDefinition[] scenarios, IServiceProvider? services = null)
        => new(() => scenarios,
            new() { MaxParallelScenarios = 1, CancellationGracePeriod = Deadlines.ShortGrace, CleanupTimeout = Deadlines.Timeout }, services);

    private static ScenarioDefinition HungAfterRecording() => Scenario("hung scenario", Step(0, "hung step", context =>
    {
        context.Log("waiting for the door to open");
        context.AddAttachment("door", "still closed");
        Hang();
    }, Deadlines.Timeout));

    private static ScenarioNode HungInPreparation() => new()
    {
        Index = 0, StepId = "preparing", Phase = "Given", OperationName = "Prepare", DisplayNameTemplate = "step with slow arguments",
        DependsOn = [], Timeout = Deadlines.Timeout, Invoke = (_, _) => Task.FromResult<object?>(null),
        PrepareArguments = _ =>
        {
            Hang();
            return [];
        },
    };

    private static ScenarioNode StepWithHungCleanup() => Step(0, "creating step", context => context.OnTeardown(Cleanup.Required, cleanup =>
    {
        cleanup.Log("stopping the container");
        Hang();
        return Task.CompletedTask;
    }));

    private static ScenarioNode Hung(int index, string name, Barrier together) => Step(index, name, _ =>
    {
        together.SignalAndWait();
        Thread.Sleep(Timeout.Infinite);
    });

    private static void Hang()
    {
        Console.WriteLine("ENTERED");
        Thread.Sleep(Timeout.Infinite);
    }

    private static ScenarioNode Step(int index, string name, Action<ScenarioContext>? body = null, TimeSpan? timeout = null) => new()
    {
        Index = index, StepId = $"step-{index}", Phase = "Given", OperationName = $"Step{index}", DisplayNameTemplate = name,
        DependsOn = [], Timeout = timeout,
        Invoke = (_, context) =>
        {
            body?.Invoke(context);
            return Task.FromResult<object?>(null);
        },
    };

    private static ScenarioNode Teardown(int index) => new()
    {
        Index = index, StepId = "teardown", Phase = "Then", OperationName = "Teardown", DisplayNameTemplate = "Teardown",
        DependsOn = [], Kind = NodeKind.Teardown,
    };

    private static ScenarioDefinition Scenario(string name, params ScenarioNode[] nodes) => Scenario(name, null, nodes);

    private static ScenarioDefinition Scenario(string name, TimeSpan? timeout, params ScenarioNode[] nodes) => new()
    {
        ScenarioId = name, DisplayName = name, MethodName = "Fixture." + name, Namespace = "", TypeName = "Fixture",
        Timeout = timeout, Nodes = nodes,
    };

    /// <summary>Takes its time over the run's last event, as a report being written does.</summary>
    private sealed class SlowLastWords : IRunEventSink
    {
        public async ValueTask PublishAsync(RunEvent evt)
        {
            if (evt is RunFinished)
            {
                Console.WriteLine("LAST_WORDS");
                await Task.Delay(1000);
                Console.WriteLine("LAST_WORDS_SAID");
            }
        }
    }

    /// <summary>A service provider whose scenario scope never finishes disposing.</summary>
    private sealed class HungScope : IServiceProvider, IServiceScopeFactory, IServiceScope
    {
        public IServiceProvider ServiceProvider => this;

        public object? GetService(Type serviceType) => serviceType == typeof(IServiceScopeFactory) ? this : null;

        public IServiceScope CreateScope() => this;

        public void Dispose() => Hang();
    }
}
