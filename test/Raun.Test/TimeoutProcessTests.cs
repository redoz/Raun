using Xunit;

namespace Raun.Test;

/// <summary>Exercises hard termination in a separate host, never in the test runner. The waits are real,
/// so the cases are spread over classes, which run side by side.</summary>
public class TimeoutProcessTests
{
    [Theory]
    [InlineData("scenario")]
    [InlineData("step")]
    [InlineData("synchronous")]
    [InlineData("preparation")]
    [InlineData("callback")]
    [InlineData("host")]
    public async Task Uncooperative_work_terminates_the_host_after_grace(string mode)
    {
        var result = await TimeoutHostProcess.RunAsync(mode);
        Assert.Contains(mode == "preparation" ? "PREPARATION" : "BODY", result.Output, StringComparison.Ordinal);
        Assert.True(result.ExitCode != 0, $"Expected fatal exit after {mode} entered user code. Output: {result.Output}; Error: {result.Error}");
        Assert.Contains("Terminating the test host", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("EARLY_CLEANUP", result.Output, StringComparison.Ordinal);
        Assert.DoesNotContain("COMPLETED", result.Output, StringComparison.Ordinal);
        if (mode != "preparation") Assert.Contains("CANCELED", result.Output, StringComparison.Ordinal);
        Assert.Contains("step 'hung step' in scenario 'timeout fixture'", result.Error, StringComparison.Ordinal);
        if (mode == "host") Assert.Contains("the run was cancelled.", result.Error, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Cooperative_work_drains_cleans_up_and_disarms_termination()
    {
        var result = await TimeoutHostProcess.RunAsync("cooperative");
        Assert.Equal(0, result.ExitCode);
        Assert.Contains("RESULT:Failed", result.Output, StringComparison.Ordinal);
        Assert.Contains("SAFE_CLEANUP", result.Output, StringComparison.Ordinal);
        Assert.Contains("COMPLETED", result.Output, StringComparison.Ordinal);
        Assert.Empty(result.Error);
    }

    [Fact]
    public async Task A_listener_that_reads_the_source_too_early_is_told_so_and_fails_no_later_scenario()
    {
        // The failure used to stay for the life of the process: every later scenario failed too.
        var result = await TimeoutHostProcess.RunAsync("early-listener");

        Assert.Contains("WITH_LISTENER:InvalidOperationException:", result.Output, StringComparison.Ordinal);
        Assert.Contains("RaunTelemetry.SourceName", result.Output, StringComparison.Ordinal);
        Assert.Contains("WITHOUT_LISTENER:Passed", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Hard_termination_bypasses_blocked_managed_shutdown()
    {
        var result = await TimeoutHostProcess.RunAsync("process-exit");
        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("Terminating the test host", result.Error, StringComparison.Ordinal);
        Assert.DoesNotContain("PROCESS_EXIT_HANDLER", result.Output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Already_canceled_host_with_zero_grace_launches_no_body_and_does_not_terminate()
    {
        var result = await TimeoutHostProcess.RunAsync("already-canceled");
        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("BODY", result.Output, StringComparison.Ordinal);
        Assert.Contains("RESULT:Skipped", result.Output, StringComparison.Ordinal);
        Assert.Contains("COMPLETED", result.Output, StringComparison.Ordinal);
        Assert.Empty(result.Error);
    }

    [Fact]
    public async Task A_deadline_before_invocation_prevents_entry_without_killing_the_host()
    {
        var result = await TimeoutHostProcess.RunAsync("slow-startup");
        Assert.Equal(0, result.ExitCode);
        Assert.DoesNotContain("BODY", result.Output, StringComparison.Ordinal);
        Assert.Contains("RESULT:Failed", result.Output, StringComparison.Ordinal);
        Assert.Contains("COMPLETED", result.Output, StringComparison.Ordinal);
        Assert.Empty(result.Error);
    }
}
