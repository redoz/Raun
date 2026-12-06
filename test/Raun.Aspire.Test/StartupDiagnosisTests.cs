using System.Globalization;
using System.Runtime.CompilerServices;
using Aspire.Hosting.ApplicationModel;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Xunit;

namespace Raun.Aspire.Test;

public class StartupDiagnosisTests
{
    private static readonly TimeSpan Ample = TimeSpan.FromSeconds(30);

    private static Task<string> Describe(FakeApplication application, TimeSpan? logTimeout = null, params string[] awaited)
        => StartupDiagnosis.DescribeAsync("Headline.", application, awaited, healthy: [], logTimeout ?? Ample, CancellationToken.None);

    [Fact]
    public async Task The_message_is_complete_and_readable()
    {
        var application = new FakeApplication
        {
            ResourceNames = ["api", "db", "cache"],
            Instances =
            [
                new ResourceInstance("api-1", "api", "Waiting"),
                new ResourceInstance("cache-1", "cache", "Running", HealthStatus.Healthy),
                new ResourceInstance("db-1", "db", "Exited", ExitCode: 1)
                {
                    HealthReports = [new HealthReportSnapshot("db_check", HealthStatus.Unhealthy, "refused", "System.IO.IOException: no\n   at Frame()")],
                },
            ],
            Logs = (id, _) => id == "db-1" ? FakeApplication.Lines("starting", "bad password") : FakeApplication.Lines(),
        };

        var message = await Describe(application, awaited: ["api", "apj"]);

        Assert.Equal(
            """
            Headline.
              awaited: api, apj
              healthy: (none)
              failed: db - last state Exited, exit code 1
                health check db_check: Unhealthy - refused - System.IO.IOException: no
                log:
                  starting
                  bad password
              pending: api - last state Waiting
                (no log output)
              pending: apj - not in the application model, which has: api, db, cache
            """.ReplaceLineEndings("\n"),
            message);
    }

    [Fact]
    public async Task An_unhealthy_dependency_is_reported_although_nothing_awaited_it()
    {
        var message = await Describe(
            new FakeApplication
            {
                Instances =
                [
                    new ResourceInstance("db-1", "db", "Running", HealthStatus.Unhealthy)
                    {
                        HealthReports = [new HealthReportSnapshot("db_check", null, null, null)],
                    },
                ],
            },
            awaited: "api");

        Assert.Contains("unhealthy: db - last state Running, health Unhealthy", message);
        Assert.Contains("health check db_check: not run yet", message);
        Assert.Contains("pending: api - no state reported", message);
    }

    [Fact]
    public async Task Every_replica_is_described()
    {
        var message = await Describe(
            new FakeApplication
            {
                Instances = [new ResourceInstance("api-1", "api", "Running"), new ResourceInstance("api-2", "api", "Exited", ExitCode: 3)],
                Logs = (id, _) => FakeApplication.Lines($"log of {id}"),
            },
            awaited: "api");

        Assert.Contains("log of api-1", message);
        Assert.Contains("log of api-2", message);
    }

    [Fact]
    public async Task A_log_that_never_ends_is_cut_off_and_what_arrived_is_kept()
    {
        static async IAsyncEnumerable<string> Endless([EnumeratorCancellation] CancellationToken token = default)
        {
            yield return "first line";
            await Task.Delay(Timeout.Infinite, CancellationToken.None); // ignores its token, as a broken orchestrator would
            yield return "never";
        }

        var message = await Describe(
            new FakeApplication { Instances = [new ResourceInstance("api-1", "api", "Running")], Logs = (_, token) => Endless(token) },
            TimeSpan.FromSeconds(1),
            "api");

        Assert.Contains("first line", message);
        Assert.Contains("(the log could not be read in time)", message);
    }

    [Fact]
    public async Task A_log_that_cannot_be_read_does_not_replace_the_failure()
    {
        var message = await Describe(
            new FakeApplication
            {
                Instances = [new ResourceInstance("api-1", "api", "Running")],
                Logs = (_, _) => throw new InvalidOperationException("orchestrator gone"),
            },
            awaited: "api");

        Assert.Contains("Headline.", message);
        Assert.Contains("pending: api - last state Running", message);
        Assert.Contains("orchestrator gone", message);
    }

    [Fact]
    public async Task A_log_is_cut_to_its_last_lines()
    {
        var lines = Enumerable.Range(1, 1000).Select(i => $"line {i.ToString(CultureInfo.InvariantCulture)}.").ToArray();

        var message = await Describe(
            new FakeApplication { Instances = [new ResourceInstance("api-1", "api", "Running")], Logs = (_, _) => FakeApplication.Lines(lines) },
            awaited: "api");

        Assert.Contains("last log lines:", message);
        Assert.DoesNotContain("line 950.", message);
        Assert.Contains("line 951.", message);
        Assert.Contains("line 1000.", message);
    }

    [Fact]
    public async Task The_last_lines_are_the_latest_ones_although_stderr_is_read_before_stdout()
    {
        // Aspire hands over each stream on its own, so a busy stdout comes after the crash on stderr.
        string[] stderr = ["2026-12-06T10:00:09.0000000Z Unhandled exception. BOOM"];
        var stdout = Enumerable.Range(0, 100).Select(i => $"2026-12-06T10:00:0{i / 20}.0000000Z busy {i.ToString(CultureInfo.InvariantCulture)}.");

        var message = await Describe(
            new FakeApplication
            {
                Instances = [new ResourceInstance("api-1", "api", "Finished", ExitCode: 134)],
                Logs = (_, _) => FakeApplication.Lines([.. stderr, .. stdout]),
            },
            awaited: "api");

        Assert.EndsWith("busy 99.\n      2026-12-06T10:00:09.0000000Z Unhandled exception. BOOM", message);
        Assert.Contains("busy 51.", message);
        Assert.DoesNotContain("busy 50.", message);
    }
    [Fact]
    public async Task The_whole_message_stays_bounded_however_much_is_wrong()
    {
        var wide = Enumerable.Repeat(new string('x', 100_000), 200).ToArray();
        var message = await Describe(new FakeApplication
        {
            Instances = [.. Enumerable.Range(0, 20).Select(i => new ResourceInstance($"r{i}", $"r{i}", "Exited", ExitCode: 1))],
            Logs = (_, _) => FakeApplication.Lines(wide),
        });

        Assert.InRange(message.Length, 1, 2 * StartupDiagnosis.MaxInstances * LogTail.MaxLength);
        Assert.Contains("and 12 more resources", message);
    }

    [Fact]
    public async Task Terminal_colours_and_multi_line_entries_become_plain_lines()
    {
        var message = await Describe(
            new FakeApplication
            {
                Instances = [new ResourceInstance("api-1", "api", "Running")],
                Logs = (_, _) => FakeApplication.Lines("\u001b[31mred\u001b[0m\r\n  second"),
            },
            awaited: "api");

        Assert.EndsWith("\n      red\n        second", message);
    }
}
