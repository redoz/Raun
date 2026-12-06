using Xunit;

namespace Raun.Mtp.Test;

/// <summary>
/// A failure outside every step, seen from outside the process: what a real Microsoft.Testing.Platform
/// host prints and which exit code it returns. The fixture's first scenario resolves a scoped service
/// whose <c>Dispose</c> throws; its second scenario is healthy.
/// </summary>
public class RunFailureProcessTests
{
    [Fact]
    public async Task A_failure_outside_every_step_fails_the_real_host_and_names_the_scenario_and_the_cause()
    {
        var result = await RunFailureHostProcess.RunAsync();

        Assert.Equal(2, result.ExitCode); // the platform's "at least one test failed"
        Assert.Contains("failed Raun run", result.Output, StringComparison.Ordinal);
        Assert.Contains("a scenario whose session cannot be closed", result.Output, StringComparison.Ordinal);
        Assert.Contains("the session could not be closed", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("Unhandled exception", result.Output + result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_other_scenarios_still_run_and_the_summary_is_printed()
    {
        var result = await RunFailureHostProcess.RunAsync();

        // Two scenarios of setup, one step and teardown each, all passed, and the one failed run node.
        Assert.Contains("total: 7", result.Output, StringComparison.Ordinal);
        Assert.Contains("failed: 1", result.Output, StringComparison.Ordinal);
        Assert.Contains("succeeded: 6", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Scenarios_generated_for_another_contract_fail_the_real_host_and_say_what_to_rebuild()
    {
        var result = await RunFailureHostProcess.RunAsync(environment: new() { ["RAUN_FIXTURE_STALE_CONTRACT"] = "1" });

        var all = result.Output + result.Error;
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("generated for a different Raun", all, StringComparison.Ordinal);
        Assert.Contains("'RunFailureHost'", all, StringComparison.Ordinal);
        Assert.Contains("Rebuild", all, StringComparison.Ordinal);
        Assert.DoesNotContain("stale code ran", all, StringComparison.Ordinal);
    }
}
