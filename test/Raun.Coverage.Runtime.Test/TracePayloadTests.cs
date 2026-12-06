using System.Diagnostics;
using Raun.Coverage.Runtime;
using Xunit;

namespace Raun.Coverage.Runtime.Test;

// One capture at a time has the process's probes: tests that open one share this collection.
[Collection(nameof(TracePayloadTests))]
public sealed class TracePayloadTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Using_initializer_measures_selection_independently_of_deferred_code(bool enabled)
    {
        using var capture = new StatementCapture();
        using var stream = new MemoryStream();
        TraceFixture.TernaryInitializerSubject.Check(enabled, _ => stream);
        Assert.Equal(!enabled, stream.CanRead);
        var snapshot = capture.Snapshot();
        var lines = Assert.Single(snapshot.Sources, s => s.Path.EndsWith("TernaryInitializerSubject.cs", StringComparison.Ordinal)).Text.Split('\n');
        var points = snapshot.Methods.SelectMany(m => m.Spans.Select((span, i) => (m, span, i)))
            .Where(s => s.i > 0 && s.span.Path.EndsWith("TernaryInitializerSubject.cs", StringComparison.Ordinal) && s.span.Line == s.span.EndLine)
            .ToArray();
        foreach (var (token, hit) in new[] { ("enabled", true), ("create(() => 42)", enabled), ("null", !enabled), ("42", false) })
        {
            var point = Assert.Single(points, p => lines[p.span.Line][p.span.Column..p.span.EndColumn] == token);
            Assert.Equal(hit, snapshot.Hits.Any(h => h.Module == point.m.Module && h.Method == point.m.Method && h.Indices.Contains(point.i)));
        }
    }
    [Theory]
    [InlineData("return")]
    [InlineData("throw")]
    [InlineData("argument throws")]
    public void Null_guard_probes_measure_only_the_helper_call(string outcome)
    {
        using var capture = new StatementCapture();
        int calls = 0;
        var upstream = new ArgumentNullException(nameof(outcome));
        object? Read()
        {
            calls++;
            if (outcome == "argument throws") { throw upstream; }
            return outcome == "return" ? this : null;
        }
        if (outcome == "return") { TraceFixture.NullGuardSubject.Check(Read); }
        else if (outcome == "throw") { Assert.Throws<ArgumentNullException>("read()", () => TraceFixture.NullGuardSubject.Check(Read)); }
        else { Assert.Same(upstream, Assert.Throws<ArgumentNullException>(() => TraceFixture.NullGuardSubject.Check(Read))); }
        Assert.Equal(1, calls);
        var snapshot = capture.Snapshot();
        AssertGuardEdges(snapshot, "ThrowIfNull(", outcome == "throw", outcome == "return");
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Text_and_numeric_guards_record_their_own_outcomes(bool valid)
    {
        using var capture = new StatementCapture();
        if (valid)
        {
            TraceFixture.NullGuardSubject.CheckText(() => "ok");
            TraceFixture.NullGuardSubject.CheckNumber(() => 0);
        }
        else
        {
            Assert.Throws<ArgumentException>("read()", () => TraceFixture.NullGuardSubject.CheckText(() => ""));
            Assert.Throws<ArgumentOutOfRangeException>("count", () => TraceFixture.NullGuardSubject.CheckNumber(() => -1));
        }
        var snapshot = capture.Snapshot();
        AssertGuardEdges(snapshot, "ThrowIfNullOrEmpty(", !valid, valid);
        AssertGuardEdges(snapshot, "ThrowIfNegative<", !valid, valid);
    }

    private static void AssertGuardEdges(StatementSnapshot snapshot, string call, bool threw, bool returned)
    {
        var source = Assert.Single(snapshot.Sources, s => s.Path.EndsWith("NullGuardSubject.cs", StringComparison.Ordinal));
        int line = Array.FindIndex(source.Text.Split('\n'), text => text.Contains(call, StringComparison.Ordinal));
        var measured = snapshot.Methods.SelectMany(m => m.Spans.Select((span, i) => (m, span, i)))
            .Where(s => s.i != 0 && s.span.Path.EndsWith("NullGuardSubject.cs.raun-edges", StringComparison.Ordinal))
            .Where(s => s.span.Line == line)
            .OrderBy(s => s.span.Column).ToArray();
        Assert.Equal(2, measured.Length);
        var taken = measured.Select(s => snapshot.Hits.Any(h => h.Module == s.m.Module && h.Method == s.m.Method && h.Indices.Contains(s.i))).ToArray();
        Assert.Equal([threw, returned], taken);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Local_initializer_records_the_non_null_or_throw_path(bool present)
    {
        using var capture = new StatementCapture();
        int calls = 0;
        var task = TraceFixture.CoalesceSubject.RequireAsync(() =>
        {
            calls++;
            return Task.FromResult(present ? "ok" : null);
        });
        if (present) { Assert.Equal("ok", await task); }
        else { Assert.Equal("missing", (await Assert.ThrowsAsync<InvalidOperationException>(() => task)).Message); }
        Assert.Equal(1, calls);
        var snapshot = capture.Snapshot();
        var method = Assert.Single(snapshot.Methods, m => m.Spans.Any(s => s.Path.EndsWith("CoalesceSubject.cs", StringComparison.Ordinal)));
        var hits = Assert.Single(snapshot.Hits, h => h.Module == method.Module && h.Method == method.Method).Indices;
        var lines = Assert.Single(snapshot.Sources, s => s.Path == method.Spans[0].Path).Text.Split('\n');
        foreach (var (token, taken) in new[] { ("??", present), ("throw new InvalidOperationException(\"missing\")", !present) })
        {
            var index = Assert.Single(Enumerable.Range(1, method.Spans.Count - 1), i =>
            {
                var span = method.Spans[i];
                return span.Line == span.EndLine && lines[span.Line][span.Column..span.EndColumn] == token;
            });
            Assert.Equal(taken, hits.Contains(index));
        }
    }

    [Fact]
    public void Throwing_left_operand_does_not_record_either_edge()
    {
        using var capture = new StatementCapture();
        Assert.Throws<FormatException>(() => TraceFixture.ShortCircuitSubject.Or(() => throw new FormatException(), () => throw new InvalidOperationException()));
        var snapshot = capture.Snapshot();
        foreach (var hit in snapshot.Hits)
        {
            var method = snapshot.Methods.Single(m => m.Module == hit.Module && m.Method == hit.Method);
            Assert.DoesNotContain(hit.Indices.Where(i => i != 0), i => method.Spans[i].Path.EndsWith("ShortCircuitSubject.cs.raun-edges", StringComparison.Ordinal));
        }
    }

    [Fact]
    public void Nested_operators_record_independent_decisions_on_one_line()
    {
        using var capture = new StatementCapture();
        Assert.True(TraceFixture.ShortCircuitSubject.Nested(false, false, true));
        var snapshot = capture.Snapshot();
        var source = Assert.Single(snapshot.Sources, s => s.Path.EndsWith("ShortCircuitSubject.cs", StringComparison.Ordinal));
        var line = source.Text.Split('\n').Single(s => s.Contains("Nested(", StringComparison.Ordinal));
        var columns = snapshot.Hits.SelectMany(h =>
        {
            var method = snapshot.Methods.Single(m => m.Module == h.Module && m.Method == h.Method);
            return h.Indices.Where(i => i != 0).Select(i => method.Spans[i]);
        }).Where(s => s.Path == source.Path + ".raun-edges").Select(s => s.Column).Order().ToArray();
        Assert.Equal([line.IndexOf("&&", StringComparison.Ordinal) + 1, line.IndexOf("||", StringComparison.Ordinal)], columns);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void Short_circuit_probes_record_enter_or_bypass_independent_of_result(bool and, bool enter)
    {
        using var capture = new StatementCapture();
        int leftCalls = 0, rightCalls = 0;
        bool Left() { leftCalls++; return and == enter; }
        bool Right() { rightCalls++; return !and; }
        var result = and ? TraceFixture.ShortCircuitSubject.And(Left, Right) : TraceFixture.ShortCircuitSubject.Or(Left, Right);
        Assert.Equal(!and, result);
        Assert.Equal(1, leftCalls);
        Assert.Equal(enter ? 1 : 0, rightCalls);
        var snapshot = capture.Snapshot();
        var hit = Assert.Single(snapshot.Hits.SelectMany(h =>
        {
            var method = snapshot.Methods.Single(m => m.Module == h.Module && m.Method == h.Method);
            return h.Indices.Where(i => i != 0).Select(i => method.Spans[i]);
        }), s => s.Path.EndsWith("ShortCircuitSubject.cs.raun-edges", StringComparison.Ordinal));
        var source = Assert.Single(snapshot.Sources, s => s.Path.EndsWith("ShortCircuitSubject.cs", StringComparison.Ordinal));
        var line = source.Text.Split('\n')[hit.Line];
        Assert.Equal(line.IndexOf(and ? "&&" : "||", StringComparison.Ordinal) + (enter ? 0 : 1), hit.Column);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Implicit_else_and_coalesce_record_only_the_selected_edges(bool ready)
    {
        using var capture = new StatementCapture();
        var input = new TaskCompletionSource<string?>(TaskCreationOptions.RunContinuationsAsynchronously);
        if (ready) { input.SetResult("value"); }
        var calls = 0;
        var result = TraceFixture.ImplicitSubject.ReadAsync(input.Task, () => calls++);
        if (!ready) { input.SetResult(null); }
        Assert.Equal(ready ? "value" : "empty", await result);
        Assert.Equal(ready ? 1 : 0, calls);
        var snapshot = capture.Snapshot();
        var method = Assert.Single(snapshot.Methods, m => m.Spans.Any(s => s.Path.EndsWith("ImplicitSubject.cs.raun-edges", StringComparison.Ordinal)));
        var hits = Assert.Single(snapshot.Hits, h => h.Module == method.Module && h.Method == method.Method).Indices;
        var edges = method.Spans.Select((span, i) => (span, i)).Where(pair => pair.span.Path.EndsWith(".raun-edges", StringComparison.Ordinal)).OrderBy(pair => pair.span.Column).ToArray();
        Assert.Equal(2, edges.Length);
        Assert.Equal(ready, hits.Contains(edges[0].i));
        Assert.Equal(!ready, hits.Contains(edges[1].i));
        var source = Assert.Single(snapshot.Sources, s => s.Path.EndsWith("ImplicitSubject.cs", StringComparison.Ordinal));
        var lines = source.Text.Split('\n');
        foreach (var (token, taken) in new[] { ("??", ready), ("\"empty\"", !ready) })
        {
            var index = Assert.Single(Enumerable.Range(1, method.Spans.Count - 1), i =>
            {
                var span = method.Spans[i];
                return span.Path == source.Path && span.Line == span.EndLine && lines[span.Line][span.Column..span.EndColumn] == token;
            });
            Assert.Equal(taken, hits.Contains(index));
        }
    }

    [Fact]
    public void Switch_records_selected_returns_and_throw_but_not_a_rejected_guard()
    {
        using var capture = new StatementCapture();
        int evaluations = 0, guards = 0;
        Assert.Equal(22, TraceFixture.SwitchSubject.Choose(() => ++evaluations, () => ++guards > 1));
        Assert.Equal(1, evaluations);
        Assert.Equal(1, guards);
        Assert.Throws<ArgumentOutOfRangeException>(() => TraceFixture.SwitchSubject.Choose(() => -1, () => throw new InvalidOperationException()));
        var snapshot = capture.Snapshot();
        var method = Assert.Single(snapshot.Methods, m => m.Spans.Any(s => s.Path.EndsWith("SwitchSubject.cs", StringComparison.Ordinal)));
        var source = Assert.Single(snapshot.Sources, s => s.Path == method.Spans[0].Path);
        var lines = source.Text.Split('\n');
        var hits = snapshot.Hits.Where(h => h.Module == method.Module && h.Method == method.Method).SelectMany(h => h.Indices).ToHashSet();
        foreach (var (arm, taken) in new[] { ("11", false), ("22", true), ("33", false), ("throw new ArgumentOutOfRangeException(nameof(input))", true) })
        {
            var index = Assert.Single(Enumerable.Range(1, method.Spans.Count - 1), i =>
            {
                var span = method.Spans[i];
                return span.Line == span.EndLine && lines[span.Line][span.Column..span.EndColumn] == arm;
            });
            Assert.Equal(taken, hits.Contains(index));
        }
    }

    [Fact]
    public void Ternary_returns_record_only_the_selected_arm_under_each_span()
    {
        using var root = new Activity("scenario").SetIdFormat(ActivityIdFormat.W3C).Start();
        using var capture = new StatementCapture();
        var evaluations = 0;
        using (var step = new Activity("first").Start())
        {
            Assert.Equal(11, TraceFixture.TernarySubject.Choose(() => ++evaluations == 1));
        }
        using (var step = new Activity("second").Start())
        {
            Assert.Equal(22, TraceFixture.TernarySubject.Choose(() => ++evaluations == 1));
        }
        Assert.Equal(2, evaluations);
        var snapshot = capture.Snapshot();
        var method = Assert.Single(snapshot.Methods, m => m.Spans.Any(s => s.Path.EndsWith("TernarySubject.cs", StringComparison.Ordinal)));
        var hits = snapshot.Hits.Where(h => h.Module == method.Module && h.Method == method.Method).ToArray();
        Assert.Contains(snapshot.Sources, s => s.Module == method.Module && s.Path == method.Spans[0].Path);
        Assert.Equal(2, hits.Length);
        var exclusive = hits.Select(h => Assert.Single(h.Indices.Except(hits.Single(other => other.Span != h.Span).Indices)))
            .Select(i => method.Spans[i]).OrderBy(s => s.Line).ToArray();
        Assert.Equal([(5, 10, 12), (6, 10, 12)], exclusive.Select(s => (s.Line, s.Column, s.EndColumn)).ToArray());
    }

    [Fact]
    public void UnsupportedMapCannotBecomeAnEmptyCoverageReport()
    {
        using var stream = new MemoryStream("DAMD\x00\x03"u8.ToArray());
        var error = Assert.Throws<BadImageFormatException>(() =>
            DynamicAnalysisMap.Read(stream, Guid.Empty, "fixture", new Dictionary<string, string>(StringComparer.Ordinal)));
        Assert.Contains("Unsupported", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task SiblingSpansKeepSharedAndExclusiveHitsAcrossAwait()
    {
        using var root = new Activity("run").SetIdFormat(ActivityIdFormat.W3C).Start();
        using var capture = new StatementCapture();
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        async Task Invoke(bool first)
        {
            using var step = new Activity(first ? "A" : "B").Start();
            await TraceFixture.Subject.ExerciseAsync(first, gate.Task);
        }

        var a = Invoke(true);
        var b = Invoke(false);
        Assert.False(a.IsCompleted);
        Assert.False(b.IsCompleted);
        gate.SetResult();
        await Task.WhenAll(a, b);
        var snapshot = capture.Snapshot();
        Assert.Empty(snapshot.Diagnostics);
        int row = typeof(TraceFixture.Subject).GetMethod(nameof(TraceFixture.Subject.ExerciseAsync))!.MetadataToken & 0x00ffffff;
        var method = Assert.Single(snapshot.Methods, m => m.Module == typeof(TraceFixture.Subject).Module.ModuleVersionId && m.Method == row);
        var mapped = Assert.Single(snapshot.Methods.SelectMany(m => m.Spans), s => s.Path.EndsWith("MappedProbe.cs", StringComparison.Ordinal));
        Assert.Equal((300, 8, 300, 19), (mapped.Line, mapped.Column, mapped.EndLine, mapped.EndColumn));
        var hits = snapshot.Hits.Where(h => h.Module == method.Module && h.Method == method.Method).ToArray();
        Assert.Equal(2, hits.Length);
        Assert.NotEmpty(hits[0].Indices.Intersect(hits[1].Indices));
        Assert.Single(hits[0].Indices.Except(hits[1].Indices));
        Assert.Single(hits[1].Indices.Except(hits[0].Indices));
        Assert.NotEqual(hits[0].Span, hits[1].Span);
        Assert.All(hits, h => Assert.Equal(root.TraceId.ToString(), h.Trace));
    }

    [Fact]
    public async Task WorkWithoutExecutionContextIsNotAssignedToTheCallingTest()
    {
        using var root = new Activity("scenario").SetIdFormat(ActivityIdFormat.W3C).Start();
        using var capture = new StatementCapture();
        Task<int> detached;
        using (ExecutionContext.SuppressFlow())
        {
            detached = Task.Run(() => TraceFixture.Subject.ExerciseAsync(true, Task.CompletedTask), TestContext.Current.CancellationToken);
        }
        Assert.Equal(1, await detached);
        var hits = Assert.Single(capture.Snapshot().Hits);
        Assert.Equal(default(ActivityTraceId).ToString(), hits.Trace);
        Assert.Equal(default(ActivitySpanId).ToString(), hits.Span);
    }

    [Fact]
    public async Task ASecondSessionDoesNotInheritTheFirstSessionsHitBits()
    {
        IReadOnlyList<int> first;
        using (var capture = new StatementCapture())
        {
            await TraceFixture.Subject.ExerciseAsync(true, Task.CompletedTask);
            first = Assert.Single(capture.Snapshot().Hits).Indices;
        }
        using var next = new StatementCapture();
        await TraceFixture.Subject.ExerciseAsync(false, Task.CompletedTask);
        var second = Assert.Single(next.Snapshot().Hits).Indices;
        Assert.Single(first.Except(second));
        Assert.Single(second.Except(first));
    }
}
