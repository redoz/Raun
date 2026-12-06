#pragma warning disable CA1303 // Output is a fixed machine-readable regression-test protocol, not localized UI.
using System.Diagnostics;
using Raun;
using Raun.Model;
using Raun.Scheduling;

namespace TimeoutHost;

/// <summary>A trace listener that asks Raun for its source while that source is being created. Only a
/// process that has not run a scenario yet can show it.</summary>
internal static class EarlyListener
{
    public static async Task RunAsync()
    {
        var listener = new ActivityListener { ShouldListenTo = source => source.Name == RaunTelemetry.Source.Name };
        ActivitySource.AddActivityListener(listener);
        await ReportAsync("WITH_LISTENER");
        listener.Dispose();
        await ReportAsync("WITHOUT_LISTENER");
    }

    private static async Task ReportAsync(string label)
    {
        var definition = new ScenarioDefinition
        {
            ScenarioId = "traced", DisplayName = "traced", MethodName = "Fixture.Traced", Namespace = "", TypeName = "Fixture",
            Nodes =
            [
                new ScenarioNode
                {
                    Index = 0, StepId = "step", Phase = "Given", OperationName = "Step", DisplayNameTemplate = "step",
                    DependsOn = [], Invoke = (_, _) => Task.FromResult<object?>(null),
                },
            ],
        };
        try
        {
            var results = await new ScenarioScheduler().RunAsync(definition);
            Console.WriteLine($"{label}:{results[0].Status}");
        }
        catch (Exception ex) when (ex is InvalidOperationException or TypeInitializationException)
        {
            Console.WriteLine($"{label}:{ex.GetType().Name}:{ex.Message}");
        }
    }
}
