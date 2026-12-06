using System.Text.Json;
using Xunit;

namespace Raun.Test;

/// <summary>What standard error and the report say when the host is terminated.</summary>
public class TimeoutProcessReportTests
{
    [Fact]
    public async Task The_report_is_written_before_the_host_is_terminated_with_what_the_hung_step_recorded()
    {
        // The report used to be written only when the run finished, so a step that never returned
        // took every other scenario's results with it when the host was killed.
        var (error, model) = await RunToTerminationAsync("report");

        Assert.Contains(
            "step 'hung step' in scenario 'hung scenario' (which exceeded its timeout of 00:00:03) did not stop within cancellation grace",
            error, StringComparison.Ordinal);
        Assert.Contains("did not stop within cancellation grace", model.GetProperty("aborted").GetString(), StringComparison.Ordinal);
        Assert.Equal("passed", StepOf(model, "healthy scenario", "healthy step").GetProperty("status").GetString());
        var hung = StepOf(model, "hung scenario", "hung step");
        Assert.Equal("failed", hung.GetProperty("status").GetString());
        Assert.Contains("waiting for the door to open", Assert.Single(hung.GetProperty("logMessages").EnumerateArray()).GetProperty("text").GetString(), StringComparison.Ordinal);
        Assert.Equal("still closed", Assert.Single(hung.GetProperty("attachments").EnumerateArray()).GetProperty("value").GetString());
    }

    [Fact]
    public async Task A_step_that_hangs_while_its_arguments_are_prepared_is_named()
    {
        var (error, model) = await RunToTerminationAsync("report-preparation");

        Assert.Contains("step 'step with slow arguments' in scenario 'preparing scenario'", error, StringComparison.Ordinal);
        Assert.Equal("failed", StepOf(model, "preparing scenario", "step with slow arguments").GetProperty("status").GetString());
    }

    [Fact]
    public async Task The_report_of_a_hung_cleanup_shows_the_teardown_and_what_it_logged()
    {
        var (error, model) = await RunToTerminationAsync("report-cleanup");

        Assert.Contains("cleanup registration #0 from step 'Step0' in scenario 'leaking scenario'", error, StringComparison.Ordinal);
        Assert.Equal("passed", StepOf(model, "leaking scenario", "creating step").GetProperty("status").GetString());
        var teardown = StepOf(model, "leaking scenario", "Teardown");
        Assert.Equal("failed", teardown.GetProperty("status").GetString());
        Assert.Contains("stopping the container", Assert.Single(teardown.GetProperty("logMessages").EnumerateArray()).GetProperty("text").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_service_scope_that_never_finishes_disposing_terminates_the_host_with_a_report()
    {
        var (error, model) = await RunToTerminationAsync("report-disposal");

        Assert.Contains("disposal of the service scope of scenario 'disposing scenario'", error, StringComparison.Ordinal);
        Assert.Equal("passed", StepOf(model, "disposing scenario", "a step that passed").GetProperty("status").GetString());
    }

    [Fact]
    public async Task A_scenario_timeout_names_itself_and_every_step_that_did_not_stop()
    {
        var (error, model) = await RunToTerminationAsync("siblings");

        Assert.Contains(
            "scenario 'wide scenario' exceeded its timeout of 00:00:03. step 'left' in scenario 'wide scenario', "
            + "step 'right' in scenario 'wide scenario' did not stop within cancellation grace",
            error, StringComparison.Ordinal);
        Assert.Equal("failed", StepOf(model, "wide scenario", "left").GetProperty("status").GetString());
        Assert.Equal("failed", StepOf(model, "wide scenario", "right").GetProperty("status").GetString());
    }

    [Fact]
    public async Task One_watchdog_ends_the_process_when_several_give_up_at_once()
    {
        // The second one used to kill the process, or start another report, while the first one's
        // report was being written.
        var result = await TimeoutHostProcess.RunAsync("two-runs");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("first hung step", result.Error, StringComparison.Ordinal);
        Assert.Contains("second hung step", result.Error, StringComparison.Ordinal);
        Assert.Equal(
            ["LAST_WORDS", "LAST_WORDS_SAID"],
            result.Output.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    /// <summary>Runs a mode that hangs past its grace; returns what it said and the report it left.</summary>
    private static async Task<(string Error, JsonElement Model)> RunToTerminationAsync(string mode)
    {
        var directory = Path.Combine(Path.GetTempPath(), "raun-terminated-report", Guid.NewGuid().ToString("N"));
        var report = Path.Combine(directory, "report.html");
        try
        {
            var result = await TimeoutHostProcess.RunAsync(mode, report);

            Assert.True(result.ExitCode != 0, $"Output: {result.Output}; Error: {result.Error}");
            Assert.Contains("Terminating the test host", result.Error, StringComparison.Ordinal);
            Assert.DoesNotContain("COMPLETED", result.Output, StringComparison.Ordinal);
            Assert.Equal([report], Directory.GetFiles(directory));
            var html = await File.ReadAllTextAsync(report, TestContext.Current.CancellationToken);
            const string marker = "<script id=\"model\" type=\"application/json\">";
            var start = html.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
            using var model = JsonDocument.Parse(html[start..html.IndexOf("</script>", start, StringComparison.Ordinal)]);
            return (result.Error, model.RootElement.Clone());
        }
        finally
        {
            if (Directory.Exists(directory)) Directory.Delete(directory, recursive: true);
        }
    }

    private static JsonElement StepOf(JsonElement model, string scenario, string step)
        => model.GetProperty("scenarios").EnumerateArray()
            .Single(s => s.GetProperty("displayName").GetString() == scenario)
            .GetProperty("steps").EnumerateArray()
            .Single(s => s.GetProperty("displayName").GetString() == step);
}
