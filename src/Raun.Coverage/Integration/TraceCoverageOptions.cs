using Microsoft.Testing.Platform.CommandLine;
using Microsoft.Testing.Platform.Extensions;
using Microsoft.Testing.Platform.Extensions.CommandLine;

namespace Raun.Mtp.Coverage;

internal sealed class TraceCoverageOptions : ICommandLineOptionsProvider
{
    public string Uid => "raun.mtp.tracecoverage";
    public string Version => "1.0.0";
    public string DisplayName => "Raun statement coverage";
    public string Description => "Adds trace-correlated compiler statement hits to the HTML report.";
    public Task<bool> IsEnabledAsync() => Task.FromResult(true);
    public IReadOnlyCollection<CommandLineOption> GetCommandLineOptions() =>
        [new CommandLineOption("trace-coverage", Description, ArgumentArity.Zero, isHidden: false)];
    public Task<ValidationResult> ValidateOptionArgumentsAsync(CommandLineOption commandOption, string[] arguments) => ValidationResult.ValidTask;
    public Task<ValidationResult> ValidateCommandLineOptionsAsync(ICommandLineOptions commandLineOptions) =>
        commandLineOptions.IsOptionSet("trace-coverage") && !commandLineOptions.IsOptionSet("report-html")
            ? ValidationResult.InvalidTask("--trace-coverage requires --report-html.")
            : ValidationResult.ValidTask;
}
