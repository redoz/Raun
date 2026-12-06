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
        var scenario = name switch
        {
            "between-steps-timeout" => Scenario(Deadline, DeadlinePassesAfterThisStep(), Step(1, "Given the step the deadline caught", dependsOn: [0])),
            _ => throw new ArgumentException($"Unknown outcome case '{name}'.", nameof(name)),
        };
        ScenarioRegistry.Register(ScenarioRegistry.ContractVersion, scenario.MethodName, () => scenario);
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

    private static ScenarioNode Step(int index, string name, int[]? dependsOn = null, Func<ScenarioContext, Task>? body = null) => new()
    {
        Index = index, StepId = $"step-{index}", Phase = "Given", OperationName = $"Step{index}", DisplayNameTemplate = name,
        DependsOn = dependsOn ?? [],
        Invoke = async (_, context) =>
        {
            await (body?.Invoke(context) ?? Task.CompletedTask).ConfigureAwait(false);
            return null;
        },
    };

    private static ScenarioDefinition Scenario(TimeSpan? timeout, params ScenarioNode[] nodes) => new()
    {
        ScenarioId = "outcome-case", DisplayName = "outcome case", MethodName = "RunFailureHost.OutcomeCases.Case",
        Namespace = "RunFailureHost", TypeName = "OutcomeCases", Timeout = timeout, Nodes = nodes,
    };
}