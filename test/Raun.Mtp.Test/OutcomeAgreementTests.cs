using System.Text.Json;
using System.Text.RegularExpressions;
using Xunit;

namespace Raun.Mtp.Test;

/// <summary>
/// A run says how it went in four places: the step nodes, the scenario node when a scenario is one
/// test, the HTML report and the exit code. They are decided in different code, and a scenario that
/// timed out between two steps was once failed in two of them and green in the other two. Each row
/// runs a real host in both granularities and holds them all to one answer.
/// </summary>
public partial class OutcomeAgreementTests
{
    private const int TestsFailed = 2;
    private const int SessionAborted = 3;

    [Theory]
    [InlineData("step-failure", "Error", "Error", "failed", 0, TestsFailed)]
    [InlineData("step-and-teardown", "Error,Error", "Error", "failed", 0, TestsFailed)]
    [InlineData("step-timeout", "Timeout", "Timeout", "failed", 0, TestsFailed)]
    [InlineData("between-steps-timeout", "Passed,Timeout", "Timeout", "failed", 0, TestsFailed)]
    [InlineData("disposal-fault", "Passed", "Passed", "passed", 1, TestsFailed)]
    [InlineData("two-faults", "Passed", "Passed", "passed", 2, TestsFailed)]
    [InlineData("host-cancel", "Skipped,Skipped", "Skipped", "skipped", 0, SessionAborted)]
    public async Task Nodes_report_and_exit_code_agree(
        string outcomeCase, string steps, string scenario, string reported, int faults, int exitCode)
    {
        var runs = await Task.WhenAll(RunAsync(outcomeCase, "step"), RunAsync(outcomeCase, "scenario"));

        Assert.Equal(steps.Split(','), runs[0].States.Where(s => s.Key.StartsWith("outcome-case:", StringComparison.Ordinal)).OrderBy(s => s.Key).Select(s => s.Value));
        Assert.Equal(scenario, runs[1].States["outcome-case"]);
        Assert.All(runs, run =>
        {
            Assert.Equal(exitCode, run.ExitCode);
            if (outcomeCase == "step-and-teardown")
            {
                var results = run.Report.GetProperty("scenarios")[0].GetProperty("steps");
                Assert.Contains("booking failed", results[0].GetRawText());
                Assert.Contains("cleanup failed", results[1].GetRawText());
            }
            Assert.Equal(reported, run.Report.GetProperty("scenarios")[0].GetProperty("status").GetString());
            Assert.Equal(faults, run.Report.TryGetProperty("faults", out var listed) ? listed.GetArrayLength() : 0);
            Assert.Equal(faults > 0, run.States.ContainsKey(RaunTestFramework.RunFailureUid));
        });
    }

    private sealed record Run(int ExitCode, IReadOnlyDictionary<string, string> States, JsonElement Report);

    private static async Task<Run> RunAsync(string outcomeCase, string granularity)
    {
        var directory = Path.Combine(Path.GetTempPath(), "raun-outcomes", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var trace = Path.Combine(directory, "nodes.log");
            string[] arguments = ["--treenode-filter", "/*/*/OutcomeCases/**", "--report-html", "--report-html-filename", "report.html"];
            var result = await RunFailureHostProcess.RunAsync(
                directory,
                outcomeCase == "host-cancel" ? [.. arguments, "--timeout", "3s"] : arguments,
                new()
                {
                    ["RAUN_FIXTURE_CASE"] = outcomeCase,
                    ["RAUN_TEST_GRANULARITY"] = granularity,
                    ["RAUN_NODE_DEBUG"] = trace,
                });
            return new Run(result.ExitCode, LastStates(await File.ReadAllTextAsync(trace)), await ReadReportAsync(Path.Combine(directory, "report.html")));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    /// <summary>The last state each node was published with; the run's own failure has none in the trace.</summary>
    private static Dictionary<string, string> LastStates(string trace)
    {
        var states = new Dictionary<string, string>();
        foreach (Match node in PublishedNode().Matches(trace))
        {
            states[node.Groups["uid"].Value] = node.Groups["state"].Value;
        }

        if (trace.Contains("run-failure", StringComparison.Ordinal))
        {
            states[RaunTestFramework.RunFailureUid] = "Error";
        }

        return states;
    }

    [GeneratedRegex(@"uid='(?<uid>[^']+)' name='.*?' state=(?<state>\w+?)TestNodeStateProperty")]
    private static partial Regex PublishedNode();

    private static async Task<JsonElement> ReadReportAsync(string path)
    {
        var html = await File.ReadAllTextAsync(path);
        const string marker = "<script id=\"model\" type=\"application/json\">";
        var start = html.IndexOf(marker, StringComparison.Ordinal) + marker.Length;
        using var model = JsonDocument.Parse(html[start..html.IndexOf("</script>", start, StringComparison.Ordinal)]);
        return model.RootElement.Clone();
    }
}
