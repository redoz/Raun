using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.CommandLine;
using Raun.Running;

namespace Raun.Mtp;

/// <summary>
/// Registers Raun's run-shaping command-line options with Microsoft.Testing.Platform. Each overrides
/// one setting of the suite's <see cref="RunOptions"/> for a single run.
/// </summary>
internal sealed class RunOptionsProvider : ICommandLineOptionsProvider
{
    internal const string MaxParallelStepsOption = "max-parallel-steps";
    internal const string MaxParallelScenariosOption = "max-parallel-scenarios";

    /// <summary>The suite's settings with what the command line says in their place. A copy, so a
    /// setting without a command-line option comes through as it is.</summary>
    internal static RunOptions Override(RunOptions options, IServiceProvider services) => options with
    {
        MaxParallelScenarios = ScenarioParallelism.Resolve(services, options.MaxParallelScenarios),
        MaxParallelSteps = StepParallelism.Resolve(services, options.MaxParallelSteps),
        CancellationGracePeriod = CancellationGrace.Resolve(services, options.CancellationGracePeriod),
        CleanupTimeout = CleanupTimeout.Resolve(services, options.CleanupTimeout),
    };

    public string Uid => "raun.mtp.run";
    public string Version => "1.0.0";
    public string DisplayName => "Raun run options";
    public string Description => "Controls how Raun runs scenarios.";

    public Task<bool> IsEnabledAsync() => Task.FromResult(true);

    public IReadOnlyCollection<CommandLineOption> GetCommandLineOptions() =>
    [
        new CommandLineOption(MaxParallelScenariosOption,
            "Maximum scenarios running at once. 0 means the processor count; 1 runs scenarios one after another. Overrides the suite's code default.",
            ArgumentArity.ExactlyOne, isHidden: false),
        new CommandLineOption(MaxParallelStepsOption,
            "Maximum steps running at once per scenario. 0 means unbounded; 1 runs steps one at a time within each scenario. Overrides the suite's code default.",
            ArgumentArity.ExactlyOne, isHidden: false),
        new CommandLineOption(CancellationGrace.Option,
            "Milliseconds allowed for work to stop after cancellation before terminating the whole test host. 0 means no grace. Overrides the suite's code default (60000).",
            ArgumentArity.ExactlyOne, isHidden: false),
        new CommandLineOption(CleanupTimeout.Option,
            "Milliseconds allowed for each cleanup before requesting its own cancellation. Must be positive; cancellation grace applies afterward. Overrides the suite's code default (60000).",
            ArgumentArity.ExactlyOne, isHidden: false),
    ];

    public Task<ValidationResult> ValidateOptionArgumentsAsync(CommandLineOption commandOption, string[] arguments)
        => commandOption.Name == MaxParallelScenariosOption && !ScenarioParallelism.TryParse(arguments, out _)
            ? ValidationResult.InvalidTask($"'--{MaxParallelScenariosOption}' requires an integer of 0 or more.")
            : commandOption.Name == MaxParallelStepsOption && !StepParallelism.TryParse(arguments, out _)
                ? ValidationResult.InvalidTask($"'--{MaxParallelStepsOption}' requires an integer of 0 or more.")
                : commandOption.Name == CancellationGrace.Option && !CancellationGrace.TryParse(arguments, out _)
                ? ValidationResult.InvalidTask($"'--{CancellationGrace.Option}' requires an integer from 0 through {int.MaxValue}.")
                : commandOption.Name == CleanupTimeout.Option && !CleanupTimeout.TryParse(arguments, out _)
                    ? ValidationResult.InvalidTask($"'--{CleanupTimeout.Option}' requires an integer from 1 through {int.MaxValue}.")
                    : ValidationResult.ValidTask;

    public Task<ValidationResult> ValidateCommandLineOptionsAsync(ICommandLineOptions commandLineOptions)
        => ValidationResult.ValidTask;
}
