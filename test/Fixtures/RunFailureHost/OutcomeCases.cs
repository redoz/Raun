using Microsoft.Extensions.DependencyInjection;
using Raun;
using Raun.Model;

namespace RunFailureHost;

/// <summary>
/// One way for a run to end, chosen with <c>RAUN_FIXTURE_CASE</c> and registered beside the fixture's
/// own scenarios. A test selects it with <c>--treenode-filter "/*/*/OutcomeCases/**"</c>.
/// </summary>
internal static class OutcomeCases
{
    private static readonly TimeSpan Deadline = TimeSpan.FromSeconds(2);

    public static void Register(string name)
    {
        ScenarioDefinition[] scenarios = name switch
        {
            "step-failure" => [Scenario(null, Step(0, "Given a failure", body: _ => throw new InvalidOperationException("broken")))],
            "step-and-teardown" => [Scenario(null, Step(0, "Given a failure", body: context =>
            {
                context.OnTeardown(Cleanup.Required, () => Task.FromException(new IOException("cleanup failed")));
                throw new InvalidOperationException("booking failed");
            }), Step(1, "Teardown", kind: NodeKind.Teardown))],
            "step-timeout" => [Scenario(null, Step(0, "Given a wait", body: WaitForCancellation, timeout: TimeSpan.FromMilliseconds(200)))],
            "between-steps-timeout" =>
                [Scenario(Deadline, DeadlinePassesAfterThisStep(), Step(1, "Given the step the deadline caught", dependsOn: [0]))],
            "disposal-fault" => [Scenario(null, Step(0, "Given a session", body: OpenSession))],
            "two-faults" =>
            [
                Scenario(null, Step(0, "Given a session", body: OpenSession)),
                Scenario(null, [Step(0, "Given another session", body: OpenSession)], id: "outcome-case-2"),
            ],
            "host-cancel" => [Scenario(null, Step(0, "Given a wait", body: WaitForCancellation), Step(1, "Given nothing", dependsOn: [0]))],
            _ => throw new ArgumentException($"Unknown outcome case '{name}'.", nameof(name)),
        };
        foreach (var scenario in scenarios)
        {
            ScenarioRegistry.Register(ScenarioRegistry.ContractVersion, scenario.MethodName, () => scenario);
        }
    }

    private static Task WaitForCancellation(ScenarioContext context) => Task.Delay(Timeout.InfiniteTimeSpan, context.CancellationToken);

    private static Task OpenSession(ScenarioContext context)
    {
        context.Services!.GetRequiredService<Session>();
        return Task.CompletedTask;
    }

    /// <summary>The branch is chosen after the step has finished and before the next one starts, so
    /// that is when the scenario's time runs out.</summary>
    private static ScenarioNode DeadlinePassesAfterThisStep() => new()
    {
        Index = 0, StepId = "step-0", Phase = "Given", OperationName = "Decide", DisplayNameTemplate = "Given a decision",
        DependsOn = [], Invoke = (_, _) => Task.FromResult<object?>(null), Arms = ["if"],
        SelectArm = _ =>
        {
            Thread.Sleep(Deadline * 1.5);
            return 0;
        },
    };

    private static ScenarioNode Step(
        int index, string name, int[]? dependsOn = null, Func<ScenarioContext, Task>? body = null, TimeSpan? timeout = null, NodeKind kind = NodeKind.Step) => new()
    {
        Index = index, StepId = $"step-{index}", Phase = "Given", OperationName = $"Step{index}", DisplayNameTemplate = name,
        DependsOn = dependsOn ?? [], Timeout = timeout, Kind = kind,
        Invoke = async (_, context) =>
        {
            await (body?.Invoke(context) ?? Task.CompletedTask).ConfigureAwait(false);
            return null;
        },
    };

    private static ScenarioDefinition Scenario(TimeSpan? timeout, params ScenarioNode[] nodes) => Scenario(timeout, nodes, "outcome-case");

    private static ScenarioDefinition Scenario(TimeSpan? timeout, ScenarioNode[] nodes, string id) => new()
    {
        ScenarioId = id, DisplayName = id, MethodName = "RunFailureHost.OutcomeCases." + id,
        Namespace = "RunFailureHost", TypeName = "OutcomeCases", Timeout = timeout, Nodes = nodes,
    };
}
