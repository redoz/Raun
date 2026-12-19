using System.Linq;
using System.Text.Json;
using Raun;
using Raun.Model;
using Raun.Reporting.Html;
using Raun.Running;
using Raun.Testing;
using Xunit;

namespace Raun.Test;

public class HtmlReportModelBuilderTests
{
    private static readonly DateTimeOffset T0 = new(2026, 6, 9, 12, 0, 0, TimeSpan.Zero);
    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly JsonSerializerOptions WebJson = new(JsonSerializerDefaults.Web);

    private static ScenarioNode Node(int index, string stepId, string phase, string template,
        int[]? dependsOn = null, string? group = null, bool isSetup = false, bool isTeardown = false, Guard[]? guards = null, int[]? mergeSources = null, int[]? waitsFor = null, string[]? arms = null) => new()
    {
        Index = index, StepId = stepId, Phase = phase, OperationName = $"Op{index}",
        DisplayNameTemplate = template, DependsOn = dependsOn ?? [], GroupId = group, Kind = isSetup ? NodeKind.Setup : isTeardown ? NodeKind.Teardown : mergeSources is { Length: > 0 } ? NodeKind.Merge : NodeKind.Step,
        Arms = arms ?? [], Guards = guards ?? [], MergeSources = mergeSources ?? [], WaitsFor = waitsFor ?? [],
        Invoke = (_, _) => Task.FromResult<object?>(null),
    };

    private static ScenarioDefinition Def(params ScenarioNode[] nodes) => new()
    {
        ScenarioId = "scn", DisplayName = "customer books", MethodName = "Ns.Booking", Namespace = "", TypeName = "Ns",
        ClassDisplayName = "Appointment booking", Nodes = nodes,
    };

    private static ScenarioDefinition Def(string id, params ScenarioNode[] nodes) => new()
    {
        ScenarioId = id, DisplayName = id, MethodName = "Ns." + id, Namespace = "", TypeName = "", Nodes = nodes,
    };

    private static StepResult Result(ScenarioNode node, DateTimeOffset? startedAt, double ms,
        StepStatus status = StepStatus.Passed, IReadOnlyList<ResourceObservation>? effects = null,
        IReadOnlyList<string>? logs = null, IReadOnlyList<ResourceLink>? lineage = null,
        IReadOnlyDictionary<string, string>? attachments = null) => new()
    {
        Node = node, TitleMessage = StepMessage.FromText(node.DisplayNameTemplate), Status = status,
        StartedAt = startedAt, Duration = TimeSpan.FromMilliseconds(ms),
        Effects = effects ?? [], LogEntries = [.. (logs ?? []).Select(line => new LogEntry(TimeSpan.Zero, line))], Links = lineage ?? [],
        Attachments = attachments ?? new Dictionary<string, string>(),
    };

    [System.ComponentModel.DisplayName("Approve <now>")]
    private sealed class ApprovedAttribute : UpdatedAttribute;

    [Fact]
    public void Report_dependencies_include_branch_guards_merge_sources_and_ordering_edges()
    {
        var condition = Node(0, "condition", "Given", "condition");
        var branch = Node(1, "branch", "When", "branch", guards: [new Guard(0, 0)]);
        var merge = Node(2, "merge", "When", "merge", mergeSources: [1]);
        var later = Node(3, "later", "Then", "later", dependsOn: [0], waitsFor: [2, 0]);
        var definition = Def(condition, branch, merge, later);
        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(definition);
        foreach (var node in definition.Nodes) { builder.OnStepFinished(definition, Result(node, T0, 1)); }
        var steps = Assert.Single(builder.Build("now").Scenarios).Steps;
        Assert.Equal([0], steps[1].DependsOn);
        Assert.Equal([1], steps[2].DependsOn);
        Assert.Equal([0, 2], steps[3].DependsOn);
        using var branchJson = JsonDocument.Parse(JsonSerializer.Serialize(steps[1]));
        Assert.Equal("condition", branchJson.RootElement.GetProperty("Dependencies")[0].GetProperty("Kind").GetString());
        using var mergeJson = JsonDocument.Parse(JsonSerializer.Serialize(steps[2]));
        Assert.Equal("alternative", mergeJson.RootElement.GetProperty("Dependencies")[0].GetProperty("Kind").GetString());
        using var orderingJson = JsonDocument.Parse(JsonSerializer.Serialize(steps[3]));
        Assert.Equal(["dependency", "ordering", "ordering"], orderingJson.RootElement.GetProperty("Dependencies").EnumerateArray().Select(item => item.GetProperty("Kind").GetString()));
    }

    [Fact]
    public void Report_marks_only_synthetic_pattern_binding_rows_as_branch_plumbing()
    {
        var binding = new ScenarioNode
        {
            Index = 0, StepId = "binding", Phase = "When", OperationName = "Case",
            DisplayNameTemplate = "case Waitlisted waitlisted", Kind = NodeKind.Case, DependsOn = [],
            Invoke = (_, _) => Task.FromResult<object?>(null),
        };
        var ordinary = Node(1, "ordinary", "Then", "case Waitlisted waitlisted");
        var definition = Def(binding, ordinary);
        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(definition);
        foreach (var node in definition.Nodes) { builder.OnStepFinished(definition, Result(node, T0, 1)); }
        var steps = Assert.Single(builder.Build("binding").Scenarios).Steps;
        using var hidden = JsonDocument.Parse(JsonSerializer.Serialize(steps[0]));
        Assert.True(hidden.RootElement.GetProperty("IsBranchBinding").GetBoolean());
        using var visible = JsonDocument.Parse(JsonSerializer.Serialize(steps[1]));
        Assert.False(visible.RootElement.TryGetProperty("IsBranchBinding", out _));
    }

    [Fact]
    public void Report_marks_only_the_array_of_an_array_group_as_plumbing()
    {
        var element = Node(0, "element", "Given", "a user exists");
        var array = new ScenarioNode
        {
            Index = 1, StepId = "array", Phase = "Given", OperationName = "Array",
            DisplayNameTemplate = "array users", Kind = NodeKind.Array, DependsOn = [0],
            Invoke = (_, _) => Task.FromResult<object?>(Array.Empty<object>()),
        };
        var definition = Def(element, array);
        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(definition);
        foreach (var node in definition.Nodes) { builder.OnStepFinished(definition, Result(node, T0, 1)); }
        var steps = Assert.Single(builder.Build("array").Scenarios).Steps;
        using var visible = JsonDocument.Parse(JsonSerializer.Serialize(steps[0]));
        Assert.False(visible.RootElement.TryGetProperty("IsGroupArray", out _));
        using var hidden = JsonDocument.Parse(JsonSerializer.Serialize(steps[1]));
        Assert.True(hidden.RootElement.GetProperty("IsGroupArray").GetBoolean());
    }

    [Theory]
    [InlineData("Merge")]
    [InlineData("Unchanged")]
    public void Report_marks_only_synthetic_value_merges_as_plumbing(string operation)
    {
        var merge = new ScenarioNode
        {
            Index = 0, StepId = "merge", Phase = "When", OperationName = operation,
            DisplayNameTemplate = "merge appointment", Kind = NodeKind.Merge, MergeSources = [1], DependsOn = [],
        };
        var ordinary = Node(1, "ordinary", "Then", "merge appointment");
        var definition = Def(merge, ordinary);
        var builder = new HtmlReportModelBuilder(); builder.OnScenarioStarted(definition);
        foreach (var node in definition.Nodes) { builder.OnStepFinished(definition, Result(node, T0, 1)); }
        var steps = Assert.Single(builder.Build("merge").Scenarios).Steps;
        using var hidden = JsonDocument.Parse(JsonSerializer.Serialize(steps[0]));
        Assert.True(hidden.RootElement.GetProperty("IsValueMerge").GetBoolean());
        using var visible = JsonDocument.Parse(JsonSerializer.Serialize(steps[1]));
        Assert.False(visible.RootElement.TryGetProperty("IsValueMerge", out _));
    }

    [Fact]
    public void Report_preserves_nested_branch_paths_and_source_arm_labels()
    {
        var outer = Node(0, "outer", "When", "priority", arms: ["if (priority)", "else"]);
        var inner = Node(1, "inner", "When", "outcome", guards: [new Guard(0, 0)], arms: ["case Booked booked", "default"]);
        var leaf = Node(2, "leaf", "Then", "verified", guards: [new Guard(0, 0), new Guard(1, 1)]);
        var definition = Def(outer, inner, leaf);
        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(definition);
        foreach (var node in definition.Nodes) { builder.OnStepFinished(definition, Result(node, T0, 1)); }
        var steps = Assert.Single(builder.Build("branches").Scenarios).Steps;
        using var condition = JsonDocument.Parse(JsonSerializer.Serialize(steps[1]));
        Assert.Equal(["case Booked booked", "default"], condition.RootElement.GetProperty("Arms").EnumerateArray().Select(item => item.GetString()));
        using var branch = JsonDocument.Parse(JsonSerializer.Serialize(steps[2]));
        Assert.Equal([0, 1], branch.RootElement.GetProperty("Guards").EnumerateArray().Select(item => item.GetProperty("ConditionIndex").GetInt32()));
        Assert.Equal([0, 1], branch.RootElement.GetProperty("Guards").EnumerateArray().Select(item => item.GetProperty("Arm").GetInt32()));
    }

    [Fact]
    public void Different_relationship_kinds_recorded_by_later_steps_both_survive_in_history()
    {
        var first = Node(0, "first", "When", "reference");
        var second = Node(1, "second", "When", "consume", dependsOn: [0]);
        var definition = Def(first, second);
        var subject = new ResourceIdentity("booking", "a");
        var target = new ResourceIdentity("patient", "p");
        var builder = new HtmlReportModelBuilder();
        builder.OnRunStarted([definition]); builder.OnScenarioStarted(definition);
        builder.OnStepFinished(definition, Result(first, T0, 1, lineage: [new ResourceLink { Source = subject, Target = target, Role = "Patient" }]));
        builder.OnStepFinished(definition, Result(second, T0.AddMilliseconds(2), 1, lineage: [new ResourceLink { Source = subject, Target = target, Role = "Slot" }]));
        var relationships = Assert.Single(builder.Build("history").Scenarios).Links;
        Assert.Equal(["Patient", "Slot"], relationships.Select(edge => edge.Role));
        Assert.All(relationships, edge => { Assert.Equal(relationships[0].SourceId, edge.SourceId); Assert.Equal(relationships[0].TargetId, edge.TargetId); });
    }

    [Theory]
    [InlineData("effect")]
    [InlineData("title")]
    [InlineData("note")]
    [InlineData("log")]
    public void Resource_columns_use_the_first_captured_name_in_step_order(string source)
    {
        var first = Node(0, "first", "Given", "key only");
        var named = Node(1, "named", "Given", "named", dependsOn: [0]);
        var later = Node(2, "later", "When", "renamed", dependsOn: [1]);
        var definition = Def(first, named, later);
        var identity = new ResourceIdentity("patient", "42");
        var message = new StepMessage([new StepMessagePart("42", identity) { Label = "Jane <Doe>" }]);
        var builder = new HtmlReportModelBuilder();
        builder.OnRunStarted([definition]); builder.OnScenarioStarted(definition);
        // Completion order must not choose the column name, and later names must not overwrite it.
        builder.OnStepFinished(definition, Result(later, T0.AddMilliseconds(2), 1, effects:
            [new ResourceObservation { Identity = identity, Effect = ResourceEffect.Update, Label = "Janet", Timestamp = T0 }]));
        builder.OnStepFinished(definition, new StepResult
        {
            Node = named, Status = StepStatus.Passed, StartedAt = T0.AddMilliseconds(1),
            Effects = source == "effect" ? [new ResourceObservation { Identity = identity, Effect = ResourceEffect.Read, Label = "Jane <Doe>", Timestamp = T0 }] : [],
            TitleMessage = source == "title" ? message : StepMessage.FromText("named"),
            NoteMessages = source == "note" ? [message] : [],
            LogEntries = source == "log" ? [new LogEntry { Elapsed = TimeSpan.Zero, Content = message }] : [],
        });
        builder.OnStepFinished(definition, Result(first, T0, 1, effects:
            [new ResourceObservation { Identity = identity, Effect = ResourceEffect.Read, Label = "patient:42", Timestamp = T0 }]));
        var scenario = Assert.Single(builder.Build("labels").Scenarios);
        var resource = Assert.Single(scenario.Resources);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(resource));
        Assert.True(json.RootElement.TryGetProperty("Label", out var label), "Resource columns must receive the captured label.");
        Assert.Equal("Jane <Doe>", label.GetString());
        Assert.Equal("42", resource.Key);
        Assert.Equal("Janet", Assert.Single(scenario.Steps[2].Effects).Label);
    }

    [Fact]
    public void Custom_action_names_preserve_semantic_verbs_in_effects_and_history()
    {
        var node = Node(0, "a", "When", "approve");
        var definition = Def(node);
        var builder = new HtmlReportModelBuilder();
        builder.OnRunStarted([definition]);
        builder.OnScenarioStarted(definition);
        builder.OnStepFinished(definition, Result(node, T0, 1, effects: [new ResourceObservation
        {
            Effect = ResourceEffect.Update, Action = ResourceAction.For<ApprovedAttribute>(),
            Identity = new ResourceIdentity("patient", "42"), Label = "Jane <Doe>", Timestamp = T0,
        }]));
        var scenario = Assert.Single(builder.Build("x").Scenarios);
        var effect = Assert.Single(Assert.Single(scenario.Steps).Effects);
        Assert.Equal("Update", effect.Effect);
        Assert.Equal("Approve <now>", effect.ActionName);
        Assert.Equal("Jane <Doe>", effect.Label);
        var history = Assert.Single(Assert.Single(scenario.Resources).Events);
        Assert.Equal("Update", history.Effect);
        Assert.Equal("Approve <now>", history.ActionName);
    }

    [Fact]
    public void Structured_messages_keep_scoped_identities_and_recording_time_snapshots()
    {
        var node = Node(0, "a", "Then", "legacy");
        var first = Def("first", node);
        var second = Def("second", node);
        var left = new ResourceIdentity(typeof(Left.Seed), "key:/<\"&");
        var right = new ResourceIdentity(typeof(Right.Seed), "key:/<\"&");
        var mention = new StepMessage([new StepMessagePart("Use <", null), new StepMessagePart("Seed:key", left),
            new StepMessagePart(" id", right), new StepMessagePart("preview", left, "<script>\nold snapshot", true)]);
        var builder = new HtmlReportModelBuilder();
        builder.OnRunStarted([first, second]);
        foreach (var definition in new[] { first, second })
        {
            builder.OnScenarioStarted(definition);
            builder.OnStepFinished(definition, new StepResult
            {
                Node = node, Status = StepStatus.Passed, StartedAt = T0, TitleMessage = mention,
                NoteMessages = [mention], LogEntries = [new LogEntry { Elapsed = TimeSpan.FromSeconds(1), Content = mention }],
            });
        }

        using var json = JsonDocument.Parse(JsonSerializer.Serialize(builder.Build("x")));
        var scenarios = json.RootElement.GetProperty("Scenarios");
        var resources = scenarios[0].GetProperty("Resources");
        Assert.Equal(2, resources.GetArrayLength());
        var id = resources[0].GetProperty("Id").GetString();
        Assert.NotEqual(id, resources[1].GetProperty("Id").GetString());
        Assert.NotEqual(id, scenarios[1].GetProperty("Resources")[0].GetProperty("Id").GetString());
        Assert.NotEqual(resources[0].GetProperty("QualifiedType").GetString(), resources[1].GetProperty("QualifiedType").GetString());
        Assert.All(resources.EnumerateArray(), resource => Assert.Empty(resource.GetProperty("Events").EnumerateArray()));
        var step = scenarios[0].GetProperty("Steps")[0];
        Assert.Empty(step.GetProperty("Effects").EnumerateArray());
        Assert.Empty(scenarios[0].GetProperty("Links").EnumerateArray());
        foreach (var message in new[] { step.GetProperty("TitleMessage"), step.GetProperty("NoteMessages")[0], step.GetProperty("LogMessages")[0] })
        {
            var part = message.GetProperty("Parts").EnumerateArray().Last();
            Assert.Equal(id, part.GetProperty("ResourceId").GetString());
            Assert.Equal("<script>\nold snapshot", part.GetProperty("Data").GetString());
            Assert.True(part.GetProperty("DataTruncated").GetBoolean());
        }

        Assert.Equal("+1.000s " + mention.Text, step.GetProperty("LogMessages")[0].GetProperty("Text").GetString());
        Assert.DoesNotContain("<script>", JsonSerializer.Serialize(builder.Build("x")), StringComparison.Ordinal);
    }

    [Fact]
    public void Effects_and_lineage_share_actual_identity_tokens_without_label_collision()
    {
        var node = Node(0, "a", "When", "a");
        var def = Def(node);
        var left = new ResourceIdentity(typeof(Left.Seed), "same");
        var right = new ResourceIdentity(typeof(Right.Seed), "same");
        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(def);
        builder.OnStepFinished(def, Result(node, T0, 10, effects:
        [
            new ResourceObservation { Effect = ResourceEffect.Create, Identity = left, StepId = "a", Timestamp = T0 },
            new ResourceObservation { Effect = ResourceEffect.Read, Identity = right, StepId = "a", Timestamp = T0 },
        ], lineage:
        [
            new ResourceLink { Source = left, Target = right, Role = "Patient" },
            new ResourceLink { Source = right, Target = left, Role = "Patient" },
        ]));
        var model = builder.Build("x");
        var scenario = Assert.Single(model.Scenarios);
        Assert.Equal(2, scenario.Resources.Count);
        Assert.Equal(2, scenario.Links.Count);
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(scenario));
        var root = json.RootElement;
        var ids = root.GetProperty("Resources").EnumerateArray().Select(r => r.GetProperty("Id").GetString()).ToArray();
        Assert.Equal(ids, root.GetProperty("Steps")[0].GetProperty("Effects").EnumerateArray().Select(e => e.GetProperty("ResourceId").GetString()));
        Assert.Equal(ids[0], root.GetProperty("Links")[0].GetProperty("SourceId").GetString());
        Assert.Equal(ids[1], root.GetProperty("Links")[0].GetProperty("TargetId").GetString());
    }

    private static class Left { internal readonly struct Seed; }
    private static class Right { internal readonly struct Seed; }
    [Fact]
    public void Notes_are_first_class_report_data_even_for_skipped_steps()
    {
        var node = Node(0, "r", "Then", "check the result");
        var def = Def(node);
        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(def);
        builder.OnStepFinished(def, new StepResult
        {
            Node = node, TitleMessage = StepMessage.FromText(node.DisplayNameTemplate), Status = StepStatus.Skipped,
            StartedAt = T0, NoteMessages = [StepMessage.FromText("Why <this> matters"), StepMessage.FromText("A second explanation")], LogEntries = [new LogEntry(TimeSpan.Zero, "A log line")],
        });
        var step = Assert.Single(Assert.Single(builder.Build("2026-10-13T00:00:00Z").Scenarios).Steps);
        Assert.Equal(["Why <this> matters", "A second explanation"], step.Notes);
        Assert.Equal(["+0.000s A log line"], step.LogMessages.Select(line => line.Text));
        Assert.Contains("Notes", JsonSerializer.Serialize(step, JsonOptions), StringComparison.Ordinal);
    }

    private static ReportStep StepWithLogs(params string[] logs)
    {
        var node = Node(0, "a", "When", "a");
        var definition = Def(node);
        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(definition);
        builder.OnStepFinished(definition, Result(node, T0, 1, logs: logs));
        return Assert.Single(Assert.Single(builder.Build("x").Scenarios).Steps);
    }

    [Fact]
    public void A_plain_log_line_is_written_once()
    {
        var json = JsonSerializer.Serialize(StepWithLogs("only once"));
        Assert.Equal(2, json.Split("only once").Length);
        Assert.Contains("\"LogMessages\":[{\"Text\":\"\\u002B0.000s only once\"}]", json, StringComparison.Ordinal);
    }

    [Fact]
    public void An_ordinary_long_log_is_kept_whole()
    {
        var logs = Enumerable.Range(0, 3_000).Select(i => $"line {i} " + new string('x', 100)).ToArray();
        Assert.Equal(logs.Select(line => "+0.000s " + line), StepWithLogs(logs).LogMessages.Select(line => line.Text));
    }

    [Fact]
    public void A_runaway_log_keeps_its_beginning_and_end_around_a_marker()
    {
        var logs = Enumerable.Range(0, 100_000).Select(i => $"line {i} " + new string('x', 100)).ToArray();
        var lines = StepWithLogs(logs).LogMessages;
        Assert.Equal("+0.000s " + logs[0], lines[0].Text);
        Assert.Equal("+0.000s " + logs[^1], lines[^1].Text);
        var marker = Assert.Single(lines, line => line.Truncated);
        Assert.InRange(lines.Sum(line => line.Text.Length), 400_000, 600_000);
        // The marker counts every line that is not there, in full or in part.
        Assert.Contains($"{(100_000 - (lines.Count - 1)).ToString("N0", System.Globalization.CultureInfo.InvariantCulture)} log lines", marker.Text, StringComparison.Ordinal);
    }

    [Fact]
    public void A_runaway_log_line_keeps_its_beginning_and_end()
    {
        var lines = StepWithLogs("first" + new string('x', 3_000_000) + "last").LogMessages;
        Assert.Equal(3, lines.Count);
        Assert.StartsWith("+0.000s firstx", lines[0].Text, StringComparison.Ordinal);
        Assert.True(lines[1].Truncated);
        Assert.Contains("characters left out of this report", lines[1].Text, StringComparison.Ordinal);
        Assert.EndsWith("xlast", lines[2].Text, StringComparison.Ordinal);
        Assert.InRange(lines.Sum(line => line.Text.Length), 400_000, 600_000);
    }

    [Fact]
    public void Attachments_are_carried_per_step_ordered_by_name()
    {
        var n0 = Node(0, "r", "When", "When a travel reminder is sent");
        var def = Def(n0);

        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(def);
        builder.OnStepFinished(def, Result(n0, T0, 10, attachments: new Dictionary<string, string>
        {
            ["reminder"] = "Hi Sven, plan your trip.",
            ["audit"] = "sent by admin",
        }));

        var step = Assert.Single(Assert.Single(builder.Build(generatedAtUtc: "2026-09-06T00:00:00Z").Scenarios).Steps);
        Assert.Equal(["audit", "reminder"], step.Attachments.Select(a => a.Name));
        Assert.Equal("Hi Sven, plan your trip.", step.Attachments[1].Value);
    }

    [Fact]
    public void Lifecycle_metadata_uses_node_flags_and_setup_is_zero_without_renumbering_user_steps()
    {
        var setup = Node(0, "setup", "Setup", "Setup", isSetup: true);
        var ordinary = Node(1, "ordinary", "Given", "Teardown");
        var teardown = Node(2, "teardown", "Then", "Cleanup", isTeardown: true);
        var definition = Def(setup, ordinary, teardown);
        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(definition);
        foreach (var node in definition.Nodes)
        {
            builder.OnStepFinished(definition, Result(node, T0, 1));
        }
        using var json = JsonDocument.Parse(JsonSerializer.Serialize(builder.Build("x")));
        var steps = json.RootElement.GetProperty("Scenarios")[0].GetProperty("Steps");
        Assert.Equal("0", steps[0].GetProperty("Label").GetString());
        Assert.Equal("1", steps[1].GetProperty("Label").GetString());
        Assert.Equal("2", steps[2].GetProperty("Label").GetString());
        Assert.True(steps[0].GetProperty("IsLifecycle").GetBoolean());
        Assert.False(steps[1].TryGetProperty("IsLifecycle", out _));
        Assert.True(steps[2].GetProperty("IsLifecycle").GetBoolean());
        Assert.False(steps[0].TryGetProperty("IsTeardown", out _));
        Assert.False(steps[1].TryGetProperty("IsTeardown", out _));
        Assert.True(steps[2].GetProperty("IsTeardown").GetBoolean());
    }

    [Fact]
    public void Builds_the_expected_json_model()
    {
        var n0 = Node(0, "p", "Given", "Given patient Jane exists");
        var n1 = Node(1, "s", "Given", "Given an available slot exists");
        var n2 = Node(2, "c", "When", "When creating an appointment", dependsOn: [0, 1]);
        var def = Def(n0, n1, n2);

        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(def);
        builder.OnStepFinished(def, Result(n0, T0, 40, effects:
        [
            new ResourceObservation
            {
                Effect = ResourceEffect.Create, Identity = new ResourceIdentity(typeof(string), "Jane"),
                StepId = "p", Timestamp = T0.AddMilliseconds(1),
            },
        ]));
        builder.OnStepFinished(def, Result(n1, T0, 30));                 // concurrent with n0 → lane 1
        builder.OnStepFinished(def, Result(n2, T0.AddMilliseconds(40), 50,
            attachments: new Dictionary<string, string> { ["confirmation"] = "booked #1" }));

        var model = builder.Build(generatedAtUtc: "2026-06-09T12:00:01Z");
        var json = JsonSerializer.Serialize(model, JsonOptions);
        Snapshot.Verify(json);
    }

    [Fact]
    public void Overlapping_steps_are_packed_into_separate_lanes()
    {
        var n0 = Node(0, "a", "Given", "a");
        var n1 = Node(1, "b", "Given", "b");
        var def = Def(n0, n1);

        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(def);
        builder.OnStepFinished(def, Result(n0, T0, 100));               // [0,100)
        builder.OnStepFinished(def, Result(n1, T0.AddMilliseconds(10), 50)); // [10,60) overlaps → lane 1

        var scenario = Assert.Single(builder.Build("x").Scenarios);
        Assert.Equal(0, scenario.Steps[0].Lane);
        Assert.Equal(1, scenario.Steps[1].Lane);
    }

    [Fact]
    public void Sequential_steps_reuse_lane_zero()
    {
        var n0 = Node(0, "a", "Given", "a");
        var n1 = Node(1, "b", "When", "b", dependsOn: [0]);
        var def = Def(n0, n1);

        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(def);
        builder.OnStepFinished(def, Result(n0, T0, 50));                // [0,50)
        builder.OnStepFinished(def, Result(n1, T0.AddMilliseconds(50), 50)); // [50,100) no overlap → lane 0

        var scenario = Assert.Single(builder.Build("x").Scenarios);
        Assert.Equal(0, scenario.Steps[0].Lane);
        Assert.Equal(0, scenario.Steps[1].Lane);
    }

    [Fact]
    public void Resource_effects_roll_up_into_one_lifeline_per_identity()
    {
        var n0 = Node(0, "a", "Given", "a");
        var def = Def(n0);
        var id = new ResourceIdentity(typeof(string), "Jane");

        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(def);
        builder.OnStepFinished(def, Result(n0, T0, 10, effects:
        [
            new ResourceObservation { Effect = ResourceEffect.Create, Identity = id, StepId = "a", Timestamp = T0.AddMilliseconds(2) },
        ]));

        var scenario = Assert.Single(builder.Build("x").Scenarios);
        var resource = Assert.Single(scenario.Resources);
        Assert.Equal("String", resource.Type);
        Assert.Equal("Jane", resource.Key);
        Assert.Equal("Create", Assert.Single(resource.Events).Effect);
    }

    [Fact]
    public void Recorded_relations_become_lineage_references()
    {
        var n0 = Node(0, "c", "When", "When creating an appointment");
        var def = Def(n0);
        var appointment = new ResourceIdentity(typeof(string), "appt-1");
        var patient = new ResourceIdentity(typeof(string), "Jane");
        var slot = new ResourceIdentity(typeof(int), "7");

        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(def);
        builder.OnStepFinished(def, Result(n0, T0, 10, lineage:
        [
            new ResourceLink { Source = appointment, Target = patient, Role = "Patient" },
            new ResourceLink { Source = appointment, Target = slot, Role = "Slot" },
        ]));

        var scenario = Assert.Single(builder.Build("x").Scenarios);
        Assert.Equal(2, scenario.Links.Count);

        var aggregation = scenario.Links.Single(e => e.Role == "Patient");
        Assert.Equal("String", aggregation.SourceType);
        Assert.Equal("appt-1", aggregation.SourceKey);
        Assert.Equal("String", aggregation.TargetType);
        Assert.Equal("Jane", aggregation.TargetKey);

        var composition = scenario.Links.Single(e => e.Role == "Slot");
        Assert.Equal("appt-1", composition.SourceKey);
        Assert.Equal("Int32", composition.TargetType);
        Assert.Equal("7", composition.TargetKey);
    }

    [Fact]
    public void A_step_with_no_relations_yields_no_references()
    {
        var n0 = Node(0, "t", "Then", "Then the appointment should exist");
        var def = Def(n0);

        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(def);
        builder.OnStepFinished(def, Result(n0, T0, 10, effects:
        [
            new ResourceObservation { Effect = ResourceEffect.Read, Identity = new ResourceIdentity(typeof(string), "Jane"), StepId = "t", Timestamp = T0.AddMilliseconds(1) },
        ]));

        var scenario = Assert.Single(builder.Build("x").Scenarios);
        Assert.Empty(scenario.Links);
    }

    [Fact]
    public void Multiple_subjects_on_one_target_yield_multiple_relations()
    {
        var n0 = Node(0, "w", "When", "When transferring between accounts");
        var def = Def(n0);
        var from = new ResourceIdentity(typeof(string), "acc-from");
        var to = new ResourceIdentity(typeof(string), "acc-to");
        var bank = new ResourceIdentity(typeof(string), "Bank");

        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(def);
        builder.OnStepFinished(def, Result(n0, T0, 10, lineage:
        [
            new ResourceLink { Source = from, Target = bank, Role = "Patient" },
            new ResourceLink { Source = to, Target = bank, Role = "Patient" },
        ]));

        var scenario = Assert.Single(builder.Build("x").Scenarios);
        Assert.Equal(2, scenario.Links.Count);
        Assert.Contains(scenario.Links, e => e.SourceKey == "acc-from" && e.TargetKey == "Bank");
        Assert.Contains(scenario.Links, e => e.SourceKey == "acc-to" && e.TargetKey == "Bank");
    }

    [Fact]
    public void A_repeated_relation_is_deduped_across_steps()
    {
        var n0 = Node(0, "a", "When", "When step a");
        var n1 = Node(1, "b", "When", "When step b");
        var def = Def(n0, n1);
        var appointment = new ResourceIdentity(typeof(string), "appt-1");
        var patient = new ResourceIdentity(typeof(string), "Jane");

        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(def);
        builder.OnStepFinished(def, Result(n0, T0, 10, lineage:
            [new ResourceLink { Source = appointment, Target = patient, Role = "Patient" }]));
        builder.OnStepFinished(def, Result(n1, T0, 10, lineage:
            [new ResourceLink { Source = appointment, Target = patient, Role = "Patient" }]));

        var scenario = Assert.Single(builder.Build("x").Scenarios);
        Assert.Single(scenario.Links);
    }

    [Fact]
    public void Scenarios_follow_the_RunStarted_order_whatever_order_they_started_and_finished_in()
    {
        var first = Def("first", Node(0, "a", "Given", "a"));
        var second = Def("second", Node(0, "b", "Given", "b"));

        var builder = new HtmlReportModelBuilder();
        builder.OnRunStarted([first, second]);
        builder.OnScenarioStarted(second);                         // admitted first
        builder.OnStepFinished(second, Result(second.Nodes[0], T0, 10));
        builder.OnScenarioStarted(first);
        builder.OnStepFinished(first, Result(first.Nodes[0], T0.AddMilliseconds(5), 10));

        var model = builder.Build("2026-09-06T00:00:00Z");
        Assert.Equal(["first", "second"], model.Scenarios.Select(s => s.ScenarioId));
    }

    [Fact]
    public void Interleaved_step_events_land_on_their_own_scenarios()
    {
        var a = Def("a", Node(0, "a0", "Given", "a0"), Node(1, "a1", "Then", "a1", dependsOn: [0]));
        var b = Def("b", Node(0, "b0", "Given", "b0"));

        var builder = new HtmlReportModelBuilder();
        builder.OnRunStarted([a, b]);
        builder.OnScenarioStarted(a);
        builder.OnScenarioStarted(b);
        builder.OnStepFinished(a, Result(a.Nodes[0], T0, 10));
        builder.OnStepFinished(b, Result(b.Nodes[0], T0, 10));
        builder.OnStepFinished(a, Result(a.Nodes[1], T0.AddMilliseconds(10), 10));

        var model = builder.Build("2026-09-06T00:00:00Z");
        Assert.Equal(2, model.Scenarios[0].Steps.Count);
        Assert.Single(model.Scenarios[1].Steps);
    }

    [Fact]
    public void Total_is_the_wall_span_across_overlapping_scenarios_not_their_sum()
    {
        var a = Def("a", Node(0, "a0", "Given", "a0"));
        var b = Def("b", Node(0, "b0", "Given", "b0"));

        var builder = new HtmlReportModelBuilder();
        builder.OnRunStarted([a, b]);
        builder.OnScenarioStarted(a);
        builder.OnScenarioStarted(b);
        builder.OnStepFinished(a, Result(a.Nodes[0], T0, 100));                      // 0..100
        builder.OnStepFinished(b, Result(b.Nodes[0], T0.AddMilliseconds(50), 100));  // 50..150

        Assert.Equal(150, builder.Build("2026-09-06T00:00:00Z").Summary.TotalMs);
    }

    [Fact]
    public void A_scenario_that_never_started_contributes_nothing_to_the_wall_span()
    {
        var a = Def("a", Node(0, "a0", "Given", "a0"));
        var never = Def("never", Node(0, "n0", "Given", "n0"));

        var builder = new HtmlReportModelBuilder();
        builder.OnRunStarted([a, never]);
        builder.OnScenarioStarted(a);
        builder.OnStepFinished(a, Result(a.Nodes[0], T0, 40));

        var model = builder.Build("2026-09-06T00:00:00Z");
        Assert.Equal(40, model.Summary.TotalMs);
        var scenario = Assert.Single(model.Scenarios);
        Assert.Equal("a", scenario.ScenarioId);
        Assert.Equal(1, model.Summary.Passed);
    }

    [Fact]
    public void An_empty_run_builds_an_empty_model()
    {
        var builder = new HtmlReportModelBuilder();
        builder.OnRunStarted([]);

        var model = builder.Build("2026-09-06T00:00:00Z");
        Assert.Empty(model.Scenarios);
        Assert.Equal(0, model.Summary.TotalMs);
        Assert.Equal(0, model.Summary.Passed);
        Assert.Equal(0, model.Summary.Failed);
        Assert.Equal(0, model.Summary.Skipped);
    }

    [Fact]
    public void A_branch_not_taken_is_its_own_status_and_leaves_the_scenario_passed()
    {
        // A not-taken arm is a decision, not a skip: the step reads "not taken", and a scenario
        // whose every executed step passed is passed, however many arms it did not take.
        var def = Def("branch", Node(0, "c", "Given", "Condition"), Node(1, "arm", "When", "Arm"));

        var builder = new HtmlReportModelBuilder();
        builder.OnRunStarted([def]);
        builder.OnScenarioStarted(def);
        builder.OnStepFinished(def, Result(def.Nodes[0], T0, 10));
        builder.OnStepFinished(def, Result(def.Nodes[1], T0, 0, StepStatus.NotTaken));

        var model = builder.Build("2026-09-06T00:00:00Z");
        Assert.Equal("not-taken", model.Scenarios[0].Steps[1].Status);
        Assert.Equal("passed", model.Scenarios[0].Status);
        Assert.Equal(1, model.Summary.Passed);
        Assert.Equal(0, model.Summary.Skipped);
    }

    [Fact]
    public void Scenarios_skipped_by_a_failed_preflight_carry_no_time_and_leave_the_wall_span_to_what_ran()
    {
        // A failed preflight (the "raun" scenario) really ran for 40 ms; the two selected scenarios
        // were skip-published with no StartedAt (see RunLoop.SkipScenarioAsync), so they must not
        // move the wall-span origin.
        var preflight = Def("raun", Node(0, "pf", "Given", "Preflight"));
        var a = Def("a", Node(0, "a0", "Given", "a0"));
        var b = Def("b", Node(0, "b0", "Given", "b0"));

        var builder = new HtmlReportModelBuilder();
        builder.OnRunStarted([preflight, a, b]);
        builder.OnScenarioStarted(preflight);
        builder.OnStepFinished(preflight, Result(preflight.Nodes[0], T0, 40, StepStatus.Failed));
        builder.OnScenarioStarted(a);
        builder.OnStepFinished(a, Result(a.Nodes[0], null, 0, StepStatus.Skipped));
        builder.OnScenarioStarted(b);
        builder.OnStepFinished(b, Result(b.Nodes[0], null, 0, StepStatus.Skipped));

        var model = builder.Build("2026-09-06T00:00:00Z");
        Assert.Equal(40, model.Summary.TotalMs);
        Assert.Equal(["raun", "a", "b"], model.Scenarios.Select(s => s.ScenarioId));
        Assert.Equal(0, model.Scenarios[1].Steps[0].OffsetMs);
        Assert.Equal(0, model.Scenarios[1].DurationMs);
        Assert.Equal("skipped", model.Scenarios[1].Status);
    }

    [Fact]
    public void Uses_and_wait_are_carried_per_scenario()
    {
        var def = new ScenarioDefinition
        {
            ScenarioId = "w", DisplayName = "w", MethodName = "Ns.w", Namespace = "", TypeName = "Ns", Nodes = [Node(0, "x", "Given", "x")],
            Uses = [new ContendedResourceUse(typeof(ExclusiveDb), LockMode.Exclusive), new ContendedResourceUse(typeof(SharedCatalog), LockMode.Shared)],
        };

        var builder = new HtmlReportModelBuilder();
        builder.OnRunStarted([def]);
        builder.OnScenarioStarted(def, waited: TimeSpan.FromMilliseconds(1234), waitedFor: typeof(ExclusiveDb));
        builder.OnStepFinished(def, Result(def.Nodes[0], T0, 10));

        var scenario = Assert.Single(builder.Build("2026-09-06T00:00:00Z").Scenarios);
        Assert.Equal(["ExclusiveDb:Exclusive", "SharedCatalog:Shared"], scenario.Uses);
        Assert.Equal(1234, scenario.WaitedMs);
        Assert.Equal("ExclusiveDb", scenario.WaitedFor);
    }

    [Fact]
    public void Tags_are_carried_per_scenario_and_left_out_when_there_are_none()
    {
        var tagged = new ScenarioDefinition
        {
            ScenarioId = "t", DisplayName = "t", MethodName = "Ns.t", Namespace = "", TypeName = "Ns", Nodes = [Node(0, "x", "Given", "x")],
            Tags = [new ScenarioTag("area", "auth"), new ScenarioTag("owner", "payments")],
        };
        var plain = new ScenarioDefinition
        {
            ScenarioId = "p", DisplayName = "p", MethodName = "Ns.p", Namespace = "", TypeName = "Ns", Nodes = [Node(0, "x", "Given", "x")],
        };

        var builder = new HtmlReportModelBuilder();
        builder.OnRunStarted([tagged, plain]);
        foreach (var def in new[] { tagged, plain })
        {
            builder.OnScenarioStarted(def);
            builder.OnStepFinished(def, Result(def.Nodes[0], T0, 10));
        }

        var scenarios = builder.Build("2026-09-06T00:00:00Z").Scenarios;
        using var taggedJson = JsonDocument.Parse(JsonSerializer.Serialize(scenarios[0], WebJson));
        using var plainJson = JsonDocument.Parse(JsonSerializer.Serialize(scenarios[1], WebJson));

        Assert.Equal(
            ["area=auth", "owner=payments"],
            taggedJson.RootElement.GetProperty("tags").EnumerateArray()
                .Select(t => t.GetProperty("key").GetString() + "=" + t.GetProperty("value").GetString()));
        Assert.False(plainJson.RootElement.TryGetProperty("tags", out _));
    }

    [Fact]
    public void Step_labels_are_the_numbering_the_runner_shows_not_the_node_index()
    {
        // A standalone step is "1"; a parallel group shares "2" with sub-numbers. The MTP tree already
        // names steps this way, and the report must not call the same node something else.
        var n0 = Node(0, "a", "Given", "a");
        var n1 = Node(1, "b", "When", "b", dependsOn: [0], group: "g1");
        var n2 = Node(2, "c", "When", "c", dependsOn: [0], group: "g1");
        var def = Def(n0, n1, n2);

        var builder = new HtmlReportModelBuilder();
        builder.OnScenarioStarted(def);
        builder.OnStepFinished(def, Result(n0, T0, 10));
        builder.OnStepFinished(def, Result(n1, T0.AddMilliseconds(10), 5));
        builder.OnStepFinished(def, Result(n2, T0.AddMilliseconds(10), 5));

        var steps = builder.Build("now").Scenarios.Single().Steps;

        Assert.Equal(["1", "2.1", "2.2"], steps.Select(s => s.Label));
    }
}
