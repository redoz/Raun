using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.Messages;
using Microsoft.Testing.Platform.TestHost;
using Raun.Model;
using Raun.Reporting;
using Raun.Scheduling;
using Xunit;

namespace Raun.Mtp.Test;

/// <summary>
/// Behavioral tests for the session-scoped MTP sink: a <see cref="MtpReportSink"/> implements
/// <see cref="IRunEventSink"/> and maps each step lifecycle event onto a Microsoft.Testing.Platform
/// <see cref="TestNodeUpdateMessage"/>. start -> <see cref="InProgressTestNodeStateProperty"/>;
/// <see cref="StepStatus.Passed"/> -> <see cref="PassedTestNodeStateProperty"/>;
/// <see cref="StepStatus.Failed"/> splits by exception kind into Failed/Timeout/Error;
/// <see cref="StepStatus.Skipped"/> -> <see cref="SkippedTestNodeStateProperty"/>. Finished updates
/// carry <see cref="TimingProperty"/>, the step's <see cref="TestFileLocationProperty"/>, and the
/// runtime-formatted display name; logs surface as standard output. The observer contract is async:
/// the sink awaits the platform's <see cref="IMessageBus.PublishAsync"/> directly rather than
/// blocking on it.
/// </summary>
public class MtpReportSinkTests
{
    private static readonly DateTimeOffset TestInstant = new(2026, 6, 9, 12, 0, 0, TimeSpan.Zero);

    private static ScenarioNode Node(int index, string stepId, string template, string? file = null, int line = 0, string? group = null, bool synthetic = false) => new()
    {
        Index = index,
        StepId = stepId,
        Phase = "Given",
        OperationName = $"Op{index}",
        DisplayNameTemplate = template,
        SourceFile = file,
        SourceLine = line,
        DependsOn = [],
        GroupId = group,
        Kind = synthetic ? NodeKind.Case : NodeKind.Step,
        Invoke = (_, _) => Task.FromResult<object?>(null),
    };

    private static ScenarioDefinition Definition(string id = "scn", string display = "my scenario", params ScenarioNode[] nodes) => new()
    {
        ScenarioId = id,
        DisplayName = display,
        MethodName = "Ns.Scn", Namespace = "", TypeName = "Ns",
        Nodes = nodes.Length == 0 ? [Node(0, "a", "step a")] : nodes,
    };

    /// <summary>Where the tests that do not care about attachments let them land.</summary>
    private static string AttachmentRoot { get; } =
        Path.Combine(Path.GetTempPath(), "raun-attach-tests", Guid.NewGuid().ToString("N"));

    private static (MtpReportSink Sink, RecordingMessageBus Bus) NewSink()
    {
        var bus = new RecordingMessageBus();
        return (new MtpReportSink(new SessionUid("sess"), bus, new StubProducer(), AttachmentRoot), bus);
    }

    [Fact]
    public async Task Attachments_are_written_under_the_run_s_own_results_directory()
    {
        // They used to land in the machine's temp folder and stay there for ever: invisible to the
        // user, never cleaned up, and an attachment carries whatever the step put in it.
        // The run's results directory is where a run's output belongs — visible, per run, and
        // already the user's to keep or delete.
        var root = Path.Combine(Path.GetTempPath(), "raun-attach-test-" + Guid.NewGuid().ToString("N"));
        try
        {
            var bus = new RecordingMessageBus();
            var sink = new MtpReportSink(new SessionUid("sess"), bus, new StubProducer(), root);
            var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);

            await sink.PublishAsync(new ScenarioStarted(def));
            await sink.PublishAsync(new StepFinished(def, new StepResult
            {
                Node = def.Nodes[0],
                TitleMessage = StepMessage.FromText("step a"),
                Status = StepStatus.Passed,
                StartedAt = DateTimeOffset.UnixEpoch,
                Attachments = new Dictionary<string, string> { ["reminder.txt"] = "hello" },
            }));
            await sink.PublishAsync(new RunFinished());

            var artifact = Assert.Single(bus.Nodes[^1].Properties.OfType<FileArtifactProperty>());
            Assert.StartsWith(root, artifact.FileInfo.FullName, StringComparison.Ordinal);
            Assert.Equal("hello", File.ReadAllText(artifact.FileInfo.FullName));
            Assert.DoesNotContain(':', Path.GetRelativePath(root, artifact.FileInfo.FullName));
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    private static StepFinished Finished(ScenarioDefinition definition, string? attachment = null) => new(definition, new StepResult
    {
        Node = definition.Nodes[0],
        Status = StepStatus.Passed,
        StartedAt = DateTimeOffset.UnixEpoch,
        Attachments = attachment is null ? new Dictionary<string, string>() : new Dictionary<string, string> { [attachment] = "hello" },
    });

    [Fact]
    public async Task A_step_with_attachments_holds_up_neither_the_next_event_nor_its_own_scenarios_order()
    {
        var root = Path.Combine(Path.GetTempPath(), "raun-attach-test-" + Guid.NewGuid().ToString("N"));
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var bus = new SlowForOneNode("slow:a", gate.Task);
        var sink = new MtpReportSink(new SessionUid("sess"), bus, new StubProducer(), root);
        var slow = Definition("slow", nodes: [Node(0, "a", "a"), Node(1, "b", "b")]);
        var other = Definition("other");
        try
        {
            await sink.PublishAsync(new ScenarioStarted(slow));
            await sink.PublishAsync(new ScenarioStarted(other));

            await sink.PublishAsync(Finished(slow, "big")).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            await sink.PublishAsync(new StepStarted(slow, new StepContext { Node = slow.Nodes[1], DisplayName = "b" })).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            await sink.PublishAsync(Finished(other)).AsTask().WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(["other:a"], bus.Sent);

            var finished = sink.PublishAsync(new RunFinished()).AsTask();
            Assert.False(finished.IsCompleted);
            gate.SetResult();
            await finished.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(["other:a", "slow:a", "slow:b"], bus.Sent);
        }
        finally
        {
            if (Directory.Exists(root)) { Directory.Delete(root, recursive: true); }
        }
    }

    /// <summary>A platform that takes one node only after a gate opens.</summary>
    private sealed class SlowForOneNode(string uid, Task gate) : IMessageBus
    {
        private readonly List<string> _sent = [];

        public IReadOnlyList<string> Sent { get { lock (_sent) { return [.. _sent]; } } }

        public async Task PublishAsync(IDataProducer dataProducer, IData data)
        {
            var node = ((TestNodeUpdateMessage)data).TestNode.Uid.Value;
            if (node == uid) { await gate; }
            lock (_sent) { _sent.Add(node); }
        }
    }

    [Fact]
    public async Task A_result_with_attachments_that_could_not_be_sent_fails_the_run_s_last_event()
    {
        var sink = new MtpReportSink(
            new SessionUid("sess"), new SlowForOneNode("scn:a", Task.FromException(new IOException("the client went away"))), new StubProducer(), AttachmentRoot);
        var def = Definition();
        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(Finished(def, "note"));

        var error = await Assert.ThrowsAsync<IOException>(async () => await sink.PublishAsync(new RunFinished()));

        Assert.Equal("the client went away", error.Message);
    }

    [Fact]
    public async Task An_attachment_that_cannot_be_written_is_named_in_the_step_s_output()
    {
        // A file where the attachment folder should be.
        var root = Path.Combine(Path.GetTempPath(), "raun-attach-test-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(root, "", TestContext.Current.CancellationToken);
        try
        {
            var bus = new RecordingMessageBus();
            var sink = new MtpReportSink(new SessionUid("sess"), bus, new StubProducer(), root);
            var def = Definition();
            await sink.PublishAsync(new ScenarioStarted(def));
            await sink.PublishAsync(Finished(def, "request"));
            await sink.PublishAsync(new RunFinished());

            var node = Assert.Single(bus.Nodes);
            Assert.Empty(node.Properties.OfType<FileArtifactProperty>());
            Assert.Contains("[attachment] 'request' could not be written:", Assert.Single(node.Properties.OfType<StandardOutputProperty>()).StandardOutput, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(root);
        }
    }

    [Fact]
    public async Task An_attachment_root_that_stayed_empty_is_removed()
    {
        // Every session creates its own folder; a session that attached nothing must not leave one
        // behind, or a results directory fills up with empty folders one per run.
        var root = Path.Combine(Path.GetTempPath(), "raun-attach-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);

        RaunAttachments.CleanUp(root);

        Assert.False(Directory.Exists(root), "an empty attachment root was left behind");
    }

    [Fact]
    public async Task An_attachment_root_with_files_in_it_is_kept()
    {
        var root = Path.Combine(Path.GetTempPath(), "raun-attach-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, "step"));
        await File.WriteAllTextAsync(Path.Combine(root, "step", "a.txt"), "x");
        try
        {
            RaunAttachments.CleanUp(root);

            Assert.True(Directory.Exists(root), "an attachment the run published was deleted");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Start_publishes_in_progress_update_for_the_step_node()
    {
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var (sink, bus) = NewSink();

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepStarted(def, new StepContext { Node = def.Nodes[0], DisplayName = "step a" }));

        var node = Assert.Single(bus.Nodes);
        Assert.Equal("s:a", node.Uid.Value);
        Assert.NotEmpty(node.Properties.OfType<InProgressTestNodeStateProperty>());
    }

    [Fact]
    public async Task A_step_event_before_its_ScenarioStarted_is_refused()
    {
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var (sink, bus) = NewSink();

        var error = await Assert.ThrowsAsync<InvalidOperationException>(async () =>
            await sink.PublishAsync(new StepStarted(def, new StepContext { Node = def.Nodes[0], DisplayName = "step a" })));

        Assert.Contains("'s'", error.Message, StringComparison.Ordinal);
        Assert.Empty(bus.Nodes);
    }

    [Fact]
    public async Task Published_node_carries_method_identity_for_grouping()
    {
        // Run updates must carry the same namespace/class/method identity discovery emits, so the
        // runner keeps the step nodes grouped under their scenario method rather than re-bucketing
        // them under "<Empty Namespace>" when results arrive.
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var (sink, bus) = NewSink();

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepStarted(def, new StepContext { Node = def.Nodes[0], DisplayName = "step a" }));

        var node = Assert.Single(bus.Nodes);
        Assert.NotEmpty(node.Properties.OfType<TestMethodIdentifierProperty>());
    }

    [Fact]
    public async Task Finished_node_carries_method_identity_for_grouping()
    {
        // The finish update is what the runner settles on when a step completes. If it lacked the
        // method identity, the node would collapse back under "<Empty Namespace>" the instant it
        // passed — grouped while running, nameless once done. So the terminal node must carry it too.
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var (sink, bus) = NewSink();

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("step a"),
            Status = StepStatus.Passed,
            StartedAt = TestInstant,
            Duration = TimeSpan.FromMilliseconds(1),
        }));

        var node = Assert.Single(bus.Nodes);
        Assert.NotEmpty(node.Properties.OfType<TestMethodIdentifierProperty>());
    }

    [Fact]
    public async Task Start_uses_numbered_runtime_formatted_display_name_without_prefix()
    {
        var def = Definition(id: "s", display: "patient booking", nodes: [Node(0, "a", "patient exists")]);
        var (sink, bus) = NewSink();

        // The scheduler computes the formatted name at run time (placeholders resolved); the sink
        // surfaces that, numbered and without the old scenario prefix.
        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepStarted(def, new StepContext { Node = def.Nodes[0], DisplayName = "patient Jane exists" }));

        var node = Assert.Single(bus.Nodes);
        Assert.Equal("1. patient Jane exists", node.DisplayName);
    }

    [Fact]
    public async Task Passed_step_publishes_passed_state()
    {
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var (sink, bus) = NewSink();

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("step a"),
            Status = StepStatus.Passed,
            StartedAt = TestInstant,
            Duration = TimeSpan.FromMilliseconds(5),
        }));

        var node = Assert.Single(bus.Nodes);
        Assert.NotEmpty(node.Properties.OfType<PassedTestNodeStateProperty>());
    }

    [Fact]
    public async Task Failed_assertion_publishes_failed_state_carrying_the_exception()
    {
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var (sink, bus) = NewSink();

        // A genuine xunit.v3.assert failure: its base type is Xunit.Sdk.XunitException, which the
        // sink must recognize as an assertion (Failed), not a generic Error.
        var ex = Assert.ThrowsAny<Exception>(() => Assert.Equal(1, 2));

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("step a"),
            Status = StepStatus.Failed,
            StartedAt = TestInstant,
            Exception = ex,
        }));

        var node = Assert.Single(bus.Nodes);
        var failed = Assert.Single(node.Properties.OfType<FailedTestNodeStateProperty>());
        Assert.Same(ex, failed.Exception);
        Assert.Empty(node.Properties.OfType<ErrorTestNodeStateProperty>());
        Assert.Empty(node.Properties.OfType<TimeoutTestNodeStateProperty>());
    }

    // Assertion libraries Raun must recognize without referencing them. Matching is by type name,
    // so standing in for the real type is exactly what the sink sees.
#pragma warning disable CA1032, CA1064, CA1812, RCS1194 // stand-in exception types, constructed reflectively below
    private sealed class AssertionFailedException : Exception;      // FluentAssertions
    private sealed class ShouldAssertException : Exception;         // Shouldly
    private sealed class NUnitAssertionException : Exception;       // NUnit-style, already matched
#pragma warning restore CA1032, CA1064, CA1812, RCS1194

    [Theory]
    [InlineData(typeof(AssertionFailedException))]
    [InlineData(typeof(ShouldAssertException))]
    [InlineData(typeof(NUnitAssertionException))]
    public async Task An_assertion_library_failure_publishes_failed_state_not_error(Type exceptionType)
    {
        // FluentAssertions raises AssertionFailedException and Shouldly ShouldAssertException;
        // neither ends in "AssertionException", so both used to be reported as unexpected errors.
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var (sink, bus) = NewSink();
        var ex = (Exception)Activator.CreateInstance(exceptionType)!;

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("step a"),
            Status = StepStatus.Failed,
            StartedAt = TestInstant,
            Exception = ex,
        }));

        var node = Assert.Single(bus.Nodes);
        var failed = Assert.Single(node.Properties.OfType<FailedTestNodeStateProperty>());
        Assert.Same(ex, failed.Exception);
        Assert.Empty(node.Properties.OfType<ErrorTestNodeStateProperty>());
    }

    [Fact]
    public async Task Failed_timeout_publishes_timeout_state()
    {
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var (sink, bus) = NewSink();
        var ex = new TimeoutException("step timed out");

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("step a"),
            Status = StepStatus.Failed,
            StartedAt = TestInstant,
            Exception = ex,
            TimedOut = true,
        }));

        var node = Assert.Single(bus.Nodes);
        var timeout =Assert.Single(node.Properties.OfType<TimeoutTestNodeStateProperty>());
        Assert.Same(ex, timeout.Exception);
        Assert.Empty(node.Properties.OfType<FailedTestNodeStateProperty>());
    }

    [Fact]
    public async Task Failed_other_exception_publishes_error_state()
    {
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var (sink, bus) = NewSink();
        var ex = new InvalidOperationException("boom");

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("step a"),
            Status = StepStatus.Failed,
            StartedAt = TestInstant,
            Exception = ex,
        }));

        var node = Assert.Single(bus.Nodes);
        var error = Assert.Single(node.Properties.OfType<ErrorTestNodeStateProperty>());
        Assert.Same(ex, error.Exception);
        Assert.Empty(node.Properties.OfType<FailedTestNodeStateProperty>());
        Assert.Empty(node.Properties.OfType<TimeoutTestNodeStateProperty>());
    }

    [Fact]
    public async Task Skipped_step_publishes_skipped_state_with_reason()
    {
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var (sink, bus) = NewSink();

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("step a"),
            Status = StepStatus.Skipped,
            StartedAt = TestInstant,
            SkipReason = "dependency failed: creating an appointment",
        }));

        var node = Assert.Single(bus.Nodes);
        var skipped = Assert.Single(node.Properties.OfType<SkippedTestNodeStateProperty>());
        Assert.Equal("dependency failed: creating an appointment", skipped.Explanation);
    }

    [Fact]
    public async Task A_step_that_never_started_carries_no_timing()
    {
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var (sink, bus) = NewSink();

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("step a"),
            Status = StepStatus.Skipped,
            StartedAt = null,
            SkipReason = "preflight failed",
        }));

        var node = Assert.Single(bus.Nodes);
        Assert.Empty(node.Properties.OfType<TimingProperty>());
        Assert.NotEmpty(node.Properties.OfType<SkippedTestNodeStateProperty>());
    }

    [Fact]
    public async Task Finished_update_carries_timing_property()
    {
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var (sink, bus) = NewSink();

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepStarted(def, new StepContext { Node = def.Nodes[0], DisplayName = "step a" }));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("step a"),
            Status = StepStatus.Passed,
            StartedAt = TestInstant,
            Duration = TimeSpan.FromMilliseconds(250),
        }));

        var finished = bus.Nodes[^1];
        var timing = Assert.Single(finished.Properties.OfType<TimingProperty>());
        Assert.Equal(TimeSpan.FromMilliseconds(250), timing.GlobalTiming.Duration);
        // The window is StartedAt-anchored: a finish-anchored computation breaks this test.
        Assert.Equal(TestInstant, timing.GlobalTiming.StartTime);
    }

    [Fact]
    public async Task Finished_update_carries_file_location_when_source_is_known()
    {
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a", file: @"C:\src\B.cs", line: 12)]);
        var (sink, bus) = NewSink();

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("step a"),
            Status = StepStatus.Passed,
            StartedAt = TestInstant,
        }));

        var node = Assert.Single(bus.Nodes);
        var location = Assert.Single(node.Properties.OfType<TestFileLocationProperty>());
        Assert.Equal(@"C:\src\B.cs", location.FilePath);
        Assert.Equal(12, location.LineSpan.Start.Line);
    }

    [Fact]
    public async Task Finished_update_uses_the_numbered_results_formatted_display_name()
    {
        var def = Definition(id: "s", display: "booking", nodes: [Node(0, "a", "patient exists")]);
        var (sink, bus) = NewSink();

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("patient Jane exists"),
            Status = StepStatus.Passed,
            StartedAt = TestInstant,
        }));

        var node = Assert.Single(bus.Nodes);
        Assert.Equal("1. patient Jane exists", node.DisplayName);
    }

    [Fact]
    public async Task Group_member_step_is_numbered_with_sub_index()
    {
        var def = Definition(
            id: "s",
            nodes:
            [
                Node(0, "clean", "the database is clean"),
                Node(1, "p", "patient exists", group: "g1"),
                Node(2, "slot", "slot exists", group: "g1"),
            ]);
        var (sink, bus) = NewSink();

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepStarted(def, new StepContext { Node = def.Nodes[1], DisplayName = "patient Jane exists" }));

        var node = Assert.Single(bus.Nodes);
        Assert.Equal("2.1 patient Jane exists", node.DisplayName);
    }

    [Fact]
    public async Task Logs_surface_as_standard_output_on_the_finished_update()
    {
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var (sink, bus) = NewSink();

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("step a"),
            Status = StepStatus.Passed,
            StartedAt = TestInstant,
            LogEntries = [new LogEntry(TimeSpan.Zero, "first line"), new LogEntry(TimeSpan.Zero, "second line")],
        }));

        var node = Assert.Single(bus.Nodes);
        var output = Assert.Single(node.Properties.OfType<StandardOutputProperty>());
        Assert.Contains("first line", output.StandardOutput, StringComparison.Ordinal);
        Assert.Contains("second line", output.StandardOutput, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Resource_events_appear_in_standard_output_in_log_order()
    {
        // The scheduler writes resource events into the step's log stream as they happen, so the
        // sink prints them where they occurred — between the lines before and after — not appended.
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var (sink, bus) = NewSink();

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("step a"),
            Status = StepStatus.Passed,
            StartedAt = TestInstant,
            LogEntries =
            [
                new LogEntry(TimeSpan.Zero, "looking up jane"),
                new LogEntry(TimeSpan.Zero, "[resource] Create String:jane"),
                new LogEntry(TimeSpan.Zero, "done"),
            ],
        }));

        var node = Assert.Single(bus.Nodes);
        var output = Assert.Single(node.Properties.OfType<StandardOutputProperty>()).StandardOutput;
        var lines = output.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.TrimEnd('\r')).ToArray();
        Assert.Equal(["+0.000s looking up jane", "+0.000s [resource] Create String:jane", "+0.000s done"], lines);
    }

    [Fact]
    public async Task Log_entries_render_with_the_time_since_scenario_start()
    {
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var (sink, bus) = NewSink();

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("step a"),
            Status = StepStatus.Passed,
            StartedAt = TestInstant,
            LogEntries =
            [
                new LogEntry(TimeSpan.FromMilliseconds(500), "booked"),
                new LogEntry(TimeSpan.FromMilliseconds(1250), "[resource] Create String:jane"),
            ],
        }));

        var node = Assert.Single(bus.Nodes);
        var output = Assert.Single(node.Properties.OfType<StandardOutputProperty>()).StandardOutput;
        Assert.Contains("+0.500s booked", output, StringComparison.Ordinal);
        Assert.Contains("+1.250s [resource] Create String:jane", output, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Completed_return_title_keeps_the_same_uid_and_step_number()
    {
        var def = Definition(id: "s", nodes: [Node(0, "a", "Given patient Bob")]);
        var (sink, bus) = NewSink();
        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepStarted(def, new StepContext { Node = def.Nodes[0], DisplayName = "Given patient Bob" }));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0], Status = StepStatus.Passed, StartedAt = TestInstant,
            TitleMessage = new StepMessage([new StepMessagePart("Given patient "), new StepMessagePart("bob-42", new ResourceIdentity(typeof(string), "bob-42"))]),
        }));
        var published = bus.Nodes.ToArray();
        Assert.Equal(2, published.Length);
        Assert.Equal("1. Given patient Bob", published[0].DisplayName);
        Assert.Equal("1. Given patient bob-42", published[1].DisplayName);
        Assert.Equal(published[0].Uid.Value, published[1].Uid.Value);
        Assert.Equal("s:a", published[1].Uid.Value);
    }

    [Fact]
    public async Task Each_published_update_carries_the_session_uid()
    {
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var bus = new RecordingMessageBus();
        var sink = new MtpReportSink(new SessionUid("the-session"), bus, new StubProducer(), AttachmentRoot);

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepStarted(def, new StepContext { Node = def.Nodes[0], DisplayName = "step a" }));

        var update = Assert.Single(bus.Updates);
        Assert.Equal("the-session", update.SessionUid.Value);
    }

    [Fact]
    public async Task OnStepFinishedAsync_awaits_the_publish_instead_of_blocking()
    {
        // Proves the sink is genuinely async rather than sync-over-async: against a publish that
        // has not completed yet, the returned task must still be pending. A
        // `.GetAwaiter().GetResult()` implementation would block the calling thread at the call and
        // never return this task (hanging the test) — which is exactly the hazard this guards against.
        var def = Definition(id: "s", nodes: [Node(0, "a", "step a")]);
        var gate = new TaskCompletionSource();
        var sink = new MtpReportSink(new SessionUid("sess"), new GatedMessageBus(gate.Task), new StubProducer(), AttachmentRoot);

        await sink.PublishAsync(new ScenarioStarted(def));
        var task = sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("step a"),
            Status = StepStatus.Passed,
            StartedAt = TestInstant,
        }));

        Assert.False(task.IsCompleted);
        gate.SetResult();
        await task;
    }

    private sealed class StubProducer : IDataProducer
    {
        public Type[] DataTypesProduced => [typeof(TestNodeUpdateMessage)];
        public string Uid => "stub.producer";
        public string Version => "1.0.0";
        public string DisplayName => "stub";
        public string Description => "stub data producer for sink tests";
        public Task<bool> IsEnabledAsync() => Task.FromResult(true);
    }

    private sealed class RecordingMessageBus : IMessageBus
    {
        private readonly List<TestNodeUpdateMessage> updates = [];

        public IReadOnlyList<TestNodeUpdateMessage> Updates
        {
            get { lock (updates) { return [.. updates]; } }
        }

        public IReadOnlyList<TestNode> Nodes => Updates.Select(u => u.TestNode).ToList();

        public Task PublishAsync(IDataProducer dataProducer, IData data)
        {
            if (data is TestNodeUpdateMessage update)
            {
                lock (updates)
                {
                    updates.Add(update);
                }
            }

            return Task.CompletedTask;
        }
    }

    // A bus whose publish completes only when the supplied gate task completes — lets a test observe
    // that the sink awaits the publish rather than blocking on it.
    private sealed class GatedMessageBus(Task gate) : IMessageBus
    {
        public Task PublishAsync(IDataProducer dataProducer, IData data) => gate;
    }

    [Fact]
    public async Task Not_taken_step_is_reported_as_skipped_with_its_reason()
    {
        // Honest tally: a branch that was not chosen did not run, and the runner should say so rather
        // than leave the node in its discovered state and drop it from the count.
        var def = Definition("s", "my scenario", Node(0, "a", "step a"));
        var (sink, bus) = NewSink();

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("step a"),
            Status = StepStatus.NotTaken,
            StartedAt = TestInstant,
            SkipReason = "not taken: IsPriority",
        }));

        var node = Assert.Single(bus.Nodes);
        var skipped = Assert.Single(node.Properties.OfType<SkippedTestNodeStateProperty>());
        Assert.Equal("not taken: IsPriority", skipped.Explanation);
        Assert.Empty(node.Properties.OfType<PassedTestNodeStateProperty>());
    }

    [Fact]
    public async Task Synthetic_merge_nodes_publish_no_updates()
    {
        var merge = Node(0, "m", "«merge appt»", synthetic: true);
        var def = Definition("s", "my scenario", merge);
        var (sink, bus) = NewSink();

        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = merge,
            TitleMessage = StepMessage.FromText("«merge appt»"),
            Status = StepStatus.Passed,
            StartedAt = TestInstant,
        }));

        Assert.Empty(bus.Updates);
    }

    [Fact]
    public async Task Finished_node_carries_the_scenario_tags_as_metadata()
    {
        // The IDE and the TRX read traits off the terminal update, so it must carry them too.
        var def = new ScenarioDefinition
        {
            ScenarioId = "s",
            DisplayName = "my scenario",
            MethodName = "Ns.Scn", Namespace = "", TypeName = "Ns",
            Tags = [new("area", "auth")],
            Nodes = [Node(0, "a", "step a")],
        };
        var (sink, bus) = NewSink();

        await sink.PublishAsync(new ScenarioStarted(def));
        await sink.PublishAsync(new StepFinished(def, new StepResult
        {
            Node = def.Nodes[0],
            TitleMessage = StepMessage.FromText("step a"),
            Status = StepStatus.Passed,
            StartedAt = TestInstant,
            Duration = TimeSpan.FromMilliseconds(1),
        }));

        var node = Assert.Single(bus.Nodes);
        var tag = Assert.Single(node.Properties.OfType<TestMetadataProperty>());
        Assert.Equal(("area", "auth"), (tag.Key, tag.Value));
    }
}
