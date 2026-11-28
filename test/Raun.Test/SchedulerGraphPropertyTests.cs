using System.Collections.Concurrent;
using System.Globalization;
using System.Text;
using Raun.Model;
using Raun.Scheduling;
using Xunit;

// Seeded System.Random is the point here: a failing seed must replay the same graph.
#pragma warning disable CA5394

namespace Raun.Test;

/// <summary>
/// Property tests of the scheduler's graph loop: the real <see cref="ScenarioScheduler"/> runs many
/// seeded random scenario graphs (steps that pass or throw, condition steps with arms, guarded
/// steps, merges, DependsOn and WaitsFor edges, a teardown node) and every run is checked against the
/// scheduler's own rules. A failure names the seed and prints the graph, so it replays exactly.
/// </summary>
public class SchedulerGraphPropertyTests
{
    private const int Seeds = 400;
    private static readonly TimeSpan Generous = TimeSpan.FromSeconds(10);

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(0)] // unbounded
    public async Task Every_generated_graph_runs_by_the_scheduler_rules(int maxParallelism)
    {
        for (var seed = 0; seed < Seeds; seed++)
        {
            var graph = Graph.Generate(seed);
            await graph.RunAndCheckAsync(maxParallelism);
        }
    }

    private enum Body { Pass, Fail }

    /// <summary>One generated node, before it becomes a <see cref="ScenarioNode"/>.</summary>
    private sealed class Spec
    {
        public required int Index { get; init; }
        public required NodeKind Kind { get; init; }
        public int[] DependsOn { get; init; } = [];
        public int[] WaitsFor { get; init; } = [];
        public Guard[] Guards { get; init; } = [];
        public int[] MergeSources { get; init; } = [];
        public Body Body { get; init; }
        public int Yields { get; init; }

        // Condition steps only.
        public int ArmCount { get; init; }
        public int SelectedArm { get; init; }
        public bool SelectThrows { get; init; }
        public bool IsCondition => ArmCount > 0;

        public override string ToString()
        {
            var text = new StringBuilder();
            text.Append(CultureInfo.InvariantCulture, $"{Index}: {Kind}");
            if (IsCondition)
            {
                text.Append(CultureInfo.InvariantCulture, $" cond(arms={ArmCount}, select={(SelectThrows ? "throws" : SelectedArm.ToString(CultureInfo.InvariantCulture))})");
            }

            if (Kind is NodeKind.Step) text.Append(CultureInfo.InvariantCulture, $" body={Body}");
            if (DependsOn.Length > 0) text.Append(CultureInfo.InvariantCulture, $" deps=[{string.Join(",", DependsOn)}]");
            if (WaitsFor.Length > 0) text.Append(CultureInfo.InvariantCulture, $" waits=[{string.Join(",", WaitsFor)}]");
            if (Guards.Length > 0) text.Append(CultureInfo.InvariantCulture, $" guards=[{string.Join(",", Guards.Select(g => $"{g.ConditionIndex}:{g.Arm}"))}]");
            if (MergeSources.Length > 0) text.Append(CultureInfo.InvariantCulture, $" sources=[{string.Join(",", MergeSources)}]");
            return text.ToString();
        }
    }

    private sealed class Graph
    {
        private readonly int _seed;
        private readonly List<Spec> _specs;

        private Graph(int seed, List<Spec> specs)
        {
            _seed = seed;
            _specs = specs;
        }

        private int TeardownIndex => _specs.FindIndex(s => s.Kind == NodeKind.Teardown);

        public static Graph Generate(int seed)
        {
            var rng = new Random(seed);
            var count = rng.Next(1, 13);
            var specs = new List<Spec>(count + 1);

            for (var i = 0; i < count; i++)
            {
                var conditions = specs.Where(s => s.IsCondition).ToList();

                // A merge: one source per distinct arm of an earlier condition, at least two, so they
                // are mutually exclusive the way the generator makes them. Guarded like its condition.
                if (rng.NextDouble() < 0.4 && TryMergeSources(rng, specs, conditions, out var condition, out var sources))
                {
                    specs.Add(new Spec
                    {
                        Index = i,
                        Kind = NodeKind.Merge,
                        MergeSources = sources,
                        Guards = condition.Guards,
                        WaitsFor = PickWaits(rng, specs, []),
                    });
                    continue;
                }

                var guards = Array.Empty<Guard>();
                var dependsOn = new List<int>();
                if (conditions.Count > 0 && rng.NextDouble() < 0.4)
                {
                    // Nested branches stack guards: the node inherits its condition's own guards.
                    var on = conditions[rng.Next(conditions.Count)];
                    var arm = rng.NextDouble() < 0.15 ? Guard.NoArm : rng.Next(on.ArmCount);
                    guards = [.. on.Guards.Where(g => g.ConditionIndex != on.Index), new Guard(on.Index, arm)];
                    if (rng.NextDouble() < 0.7)
                    {
                        dependsOn.Add(on.Index);
                    }
                }

                foreach (var earlier in specs)
                {
                    if (!dependsOn.Contains(earlier.Index) && dependsOn.Count < 3 && rng.NextDouble() < 0.3)
                    {
                        dependsOn.Add(earlier.Index);
                    }
                }

                var isCondition = rng.NextDouble() < 0.3;
                var armCount = isCondition ? rng.Next(2, 4) : 0;
                specs.Add(new Spec
                {
                    Index = i,
                    Kind = NodeKind.Step,
                    DependsOn = [.. dependsOn.Order()],
                    WaitsFor = PickWaits(rng, specs, dependsOn),
                    Guards = guards,
                    Body = rng.NextDouble() < 0.12 ? Body.Fail : Body.Pass,
                    Yields = rng.Next(0, 3),
                    ArmCount = armCount,
                    SelectedArm = isCondition ? (rng.NextDouble() < 0.15 ? Guard.NoArm : rng.Next(armCount)) : 0,
                    SelectThrows = isCondition && rng.NextDouble() < 0.07,
                });
            }

            if (rng.NextDouble() < 0.6)
            {
                specs.Add(new Spec { Index = count, Kind = NodeKind.Teardown });
            }

            return new Graph(seed, specs);
        }

        private static int[] PickWaits(Random rng, List<Spec> earlier, List<int> dependsOn)
            => [.. earlier.Where(s => !dependsOn.Contains(s.Index) && rng.NextDouble() < 0.15).Select(s => s.Index)];

        private static bool TryMergeSources(Random rng, List<Spec> specs, List<Spec> conditions, out Spec condition, out int[] sources)
        {
            condition = null!;
            sources = [];
            if (conditions.Count == 0)
            {
                return false;
            }

            condition = conditions[rng.Next(conditions.Count)];
            var c = condition.Index;
            var byArm = specs
                .Where(s => s.Kind != NodeKind.Teardown)
                .SelectMany(s => s.Guards.Where(g => g.ConditionIndex == c).Select(g => (s.Index, g.Arm)))
                .GroupBy(x => x.Arm)
                .Select(group => group.ElementAt(rng.Next(group.Count())).Index)
                .Order()
                .ToArray();
            if (byArm.Length < 2)
            {
                return false;
            }

            sources = byArm;
            return true;
        }

        public string Describe() =>
            $"seed {_seed}:\n  " + string.Join("\n  ", _specs);

        /// <summary>The status each node must end in, from the scheduler's rules applied in index
        /// order (every edge points from a lower index to a higher one).</summary>
        private StepStatus[] Expected(out int[] selected)
        {
            var status = new StepStatus[_specs.Count];
            var chosen = new int[_specs.Count];
            selected = chosen;
            foreach (var spec in _specs)
            {
                if (spec.Kind == NodeKind.Teardown)
                {
                    status[spec.Index] = StepStatus.Passed; // cleanups here never throw
                    continue;
                }

                var bad = spec.DependsOn.Any(d => status[d] is StepStatus.Failed or StepStatus.Skipped)
                    || spec.WaitsFor.Any(w => status[w] is StepStatus.Failed or StepStatus.Skipped)
                    || spec.Guards.Any(g => status[g.ConditionIndex] is StepStatus.Failed or StepStatus.Skipped);
                var armNotChosen = spec.Guards.Any(g => status[g.ConditionIndex] == StepStatus.Passed && chosen[g.ConditionIndex] != g.Arm);
                var notTaken = spec.DependsOn.Any(d => status[d] == StepStatus.NotTaken)
                    || spec.Guards.Any(g => status[g.ConditionIndex] == StepStatus.NotTaken);

                StepStatus result;
                if (bad)
                {
                    result = StepStatus.Skipped;
                }
                else if (armNotChosen || notTaken)
                {
                    result = StepStatus.NotTaken;
                }
                else if (spec.Kind == NodeKind.Merge)
                {
                    result = spec.MergeSources.Any(s => status[s] is StepStatus.Failed or StepStatus.Skipped) ? StepStatus.Skipped
                        : spec.MergeSources.Any(s => status[s] == StepStatus.Passed) ? StepStatus.Passed
                        : StepStatus.NotTaken;
                }
                else if (spec.Body == Body.Fail || spec.SelectThrows)
                {
                    result = StepStatus.Failed;
                }
                else
                {
                    result = StepStatus.Passed;
                    chosen[spec.Index] = spec.SelectedArm;
                }

                status[spec.Index] = result;
            }

            return status;
        }

        public async Task RunAndCheckAsync(int maxParallelism)
        {
            var count = _specs.Count;
            var recorder = new Recorder(count);
            var definition = new ScenarioDefinition
            {
                ScenarioId = "scn",
                DisplayName = "scenario",
                MethodName = "Ns.Scn", Namespace = "", TypeName = "Ns",
                Nodes = [.. _specs.Select(spec => Build(spec, recorder, registerCleanup: TeardownIndex >= 0))],
            };

            var where = $"maxParallelism {maxParallelism}, {Describe()}";
            IReadOnlyList<StepResult> results;
            try
            {
                results = await new ScenarioScheduler(maxParallelism).RunAsync(definition, observer: recorder)
                    .WaitAsync(Generous);
            }
            catch (TimeoutException)
            {
                Assert.Fail($"RunAsync did not complete within {Generous} ({where})");
                throw;
            }

            var expected = Expected(out var selectedArm);
            var actual = results.Select(r => r.Status).ToArray();

            // 1. Every node ends terminal, one result per node, in node order.
            Assert.True(results.Count == count, $"{results.Count} results for {count} nodes ({where})");
            for (var i = 0; i < count; i++)
            {
                Assert.True(results[i].Node.Index == i, $"result {i} is for node {results[i].Node.Index} ({where})");
                Assert.True(actual[i] is StepStatus.Passed or StepStatus.Failed or StepStatus.Skipped or StepStatus.NotTaken,
                    $"node {i} ended {actual[i]} ({where})");
            }

            // 2-4. Statuses follow the dependency, waits-for and guard rules.
            Assert.True(expected.SequenceEqual(actual),
                $"statuses: expected [{string.Join(", ", expected)}] actual [{string.Join(", ", actual)}] ({where})");

            foreach (var spec in _specs)
            {
                var i = spec.Index;
                var ran = recorder.Starts(i);

                // 6. A body runs at most once, and exactly when the node ran to Passed or Failed.
                Assert.True(ran <= 1, $"node {i} body ran {ran} times ({where})");
                var shouldRun = spec.Kind == NodeKind.Step && actual[i] is StepStatus.Passed or StepStatus.Failed;
                Assert.True((ran == 1) == shouldRun, $"node {i} ({actual[i]}) body ran {ran} times ({where})");

                // The observer: one finish per node; a start for every node except a not-taken one and
                // a merge that passed (resolved, never run). A skipped merge is skipped like any step,
                // start included.
                Assert.True(recorder.ObserverFinishes(i) == 1, $"node {i} finished {recorder.ObserverFinishes(i)} times ({where})");
                var expectedStarts = actual[i] == StepStatus.NotTaken
                    || (spec.Kind == NodeKind.Merge && actual[i] == StepStatus.Passed) ? 0 : 1;
                Assert.True(recorder.ObserverStarts(i) == expectedStarts,
                    $"node {i} ({actual[i]}, {spec.Kind}) observer starts {recorder.ObserverStarts(i)}, expected {expectedStarts} ({where})");

                if (ran == 1)
                {
                    var start = recorder.BodyStart[i];

                    // 2. Started only after every dependency finished passing.
                    foreach (var d in spec.DependsOn)
                    {
                        Assert.True(actual[d] == StepStatus.Passed, $"node {i} ran though dependency {d} is {actual[d]} ({where})");
                        Assert.True(start > recorder.Terminal[d], $"node {i} started before dependency {d} finished ({where}){recorder.Trace()}");
                    }

                    // 3. Started only after every waited-for node was terminal, Passed or NotTaken.
                    foreach (var w in spec.WaitsFor)
                    {
                        Assert.True(actual[w] is StepStatus.Passed or StepStatus.NotTaken, $"node {i} ran though it waits for {w}, which is {actual[w]} ({where})");
                        Assert.True(start > recorder.Terminal[w], $"node {i} started before waited-for {w} was terminal ({where}){recorder.Trace()}");
                    }

                    // 4. A guarded node runs only in the arm its condition selected, after it chose.
                    foreach (var g in spec.Guards)
                    {
                        Assert.True(actual[g.ConditionIndex] == StepStatus.Passed && selectedArm[g.ConditionIndex] == g.Arm,
                            $"node {i} ran on arm {g.Arm} of {g.ConditionIndex}, which is {actual[g.ConditionIndex]} selecting {selectedArm[g.ConditionIndex]} ({where})");
                        Assert.True(start > recorder.Terminal[g.ConditionIndex], $"node {i} started before condition {g.ConditionIndex} chose ({where}){recorder.Trace()}");
                    }
                }

                // A merge resolves after all its sources are terminal, and passes with exactly one.
                if (spec.Kind == NodeKind.Merge && actual[i] != StepStatus.Skipped)
                {
                    foreach (var s in spec.MergeSources)
                    {
                        Assert.True(recorder.Terminal[i] > recorder.Terminal[s], $"merge {i} resolved before source {s} ({where}){recorder.Trace()}");
                    }

                    var passedSources = spec.MergeSources.Count(s => actual[s] == StepStatus.Passed);
                    Assert.True(passedSources == (actual[i] == StepStatus.Passed ? 1 : 0), $"merge {i} {actual[i]} with {passedSources} passed source(s) ({where})");
                }
            }

            // Capacity: never more bodies in flight than maxParallelism allows.
            if (maxParallelism > 0)
            {
                Assert.True(recorder.MaxInFlight <= maxParallelism, $"{recorder.MaxInFlight} bodies in flight at once ({where})");
            }

            // 5. Teardown runs after every other node is terminal: its start and every cleanup come
            //    after the last finish, cleanups in reverse order of the step that registered them.
            var teardown = TeardownIndex;
            if (teardown >= 0)
            {
                var lastFinish = Enumerable.Range(0, count).Where(n => n != teardown).Select(n => recorder.Terminal[n]).DefaultIfEmpty(0).Max();
                Assert.True(recorder.TeardownStart > lastFinish, $"teardown started before every node was terminal ({where}){recorder.Trace()}");

                var cleanups = recorder.Cleanups.ToArray();
                var ranSteps = Enumerable.Range(0, count).Where(n => recorder.Starts(n) == 1).ToArray();
                Assert.True(cleanups.Length == ranSteps.Length,
                    $"{cleanups.Length} cleanups ran for {ranSteps.Length} steps that registered one ({where})");
                Assert.True(cleanups.All(c => c.Seq > lastFinish && c.Seq > recorder.TeardownStart), $"a cleanup ran before teardown ({where}){recorder.Trace()}");
                var owners = cleanups.OrderBy(c => c.Seq).Select(c => c.Owner).ToArray();
                Assert.True(owners.SequenceEqual(ranSteps.Reverse()),
                    $"cleanup owners ran [{string.Join(",", owners)}], expected [{string.Join(",", ranSteps.Reverse())}] ({where})");
                Assert.True(recorder.Terminal[teardown] > cleanups.Select(c => c.Seq).DefaultIfEmpty(0).Max(), $"teardown finished before its cleanups ({where})");
            }
        }

        private static ScenarioNode Build(Spec spec, Recorder recorder, bool registerCleanup)
        {
            var name = $"Op{spec.Index}";
            if (spec.Kind == NodeKind.Teardown)
            {
                return new ScenarioNode
                {
                    Index = spec.Index, StepId = $"step-{spec.Index}", Phase = "Then", OperationName = "Teardown",
                    DisplayNameTemplate = "Teardown", DependsOn = [], Kind = NodeKind.Teardown,
                };
            }

            if (spec.Kind == NodeKind.Merge)
            {
                return new ScenarioNode
                {
                    Index = spec.Index, StepId = $"step-{spec.Index}", Phase = "When", OperationName = "Merge",
                    DisplayNameTemplate = "«merge»", DependsOn = [], MergeSources = spec.MergeSources,
                    Guards = spec.Guards, WaitsFor = spec.WaitsFor, Kind = NodeKind.Merge,
                };
            }

            return new ScenarioNode
            {
                Index = spec.Index,
                StepId = $"step-{spec.Index}",
                Phase = "When",
                OperationName = name,
                DisplayNameTemplate = $"op {spec.Index}",
                DependsOn = spec.DependsOn,
                WaitsFor = spec.WaitsFor,
                Guards = spec.Guards,
                Arms = spec.IsCondition ? [.. Enumerable.Range(0, spec.ArmCount).Select(a => $"arm{a}")] : [],
                SelectArm = spec.IsCondition
                    ? _ => spec.SelectThrows ? throw new InvalidOperationException("select boom") : spec.SelectedArm
                    : null,
                Invoke = async (_, ctx) =>
                {
                    recorder.BodyStarted(spec.Index);
                    try
                    {
                        if (registerCleanup)
                        {
                            ctx.OnTeardown(() =>
                            {
                                recorder.CleanupRan(spec.Index);
                                return Task.CompletedTask;
                            });
                        }

                        for (var y = 0; y < spec.Yields; y++)
                        {
                            await Task.Yield();
                        }
                    }
                    finally
                    {
                        recorder.BodyFinished(spec.Index);
                    }

                    return spec.Body == Body.Fail ? throw new InvalidOperationException($"{name} boom") : (object?)null;
                },
            };
        }
    }

    /// <summary>Stamps every event with one global sequence number, from any thread.</summary>
    private sealed class Recorder(int count) : IStepObserver
    {
        private long _seq;
        private int _inFlight;
        private int _maxInFlight;
        private readonly int[] _bodyStarts = new int[count];
        private readonly int[] _observerStarts = new int[count];
        private readonly int[] _observerFinishes = new int[count];
        private readonly ConcurrentQueue<string> _trace = new();

        public long[] BodyStart { get; } = new long[count];
        public long[] Terminal { get; } = new long[count];
        public long TeardownStart { get; private set; }
        public ConcurrentQueue<(int Owner, long Seq)> Cleanups { get; } = new();
        public int MaxInFlight => Volatile.Read(ref _maxInFlight);

        public int Starts(int i) => Volatile.Read(ref _bodyStarts[i]);
        public int ObserverStarts(int i) => Volatile.Read(ref _observerStarts[i]);
        public int ObserverFinishes(int i) => Volatile.Read(ref _observerFinishes[i]);

        private long Next(string what)
        {
            var seq = Interlocked.Increment(ref _seq);
            _trace.Enqueue($"{seq}:{what}");
            return seq;
        }

        public void BodyStarted(int i)
        {
            Interlocked.Increment(ref _bodyStarts[i]);
            BodyStart[i] = Next($"start {i}");
            var now = Interlocked.Increment(ref _inFlight);
            int seen;
            while (now > (seen = Volatile.Read(ref _maxInFlight)) && Interlocked.CompareExchange(ref _maxInFlight, now, seen) != seen)
            {
            }
        }

        public void BodyFinished(int i)
        {
            Interlocked.Decrement(ref _inFlight);
            Next($"end {i}");
        }

        public void CleanupRan(int owner) => Cleanups.Enqueue((owner, Next($"cleanup {owner}")));

        public Task OnStepStartingAsync(StepContext context)
        {
            Interlocked.Increment(ref _observerStarts[context.Node.Index]);
            var seq = Next($"observer-start {context.Node.Index}");
            if (context.Node.IsTeardown)
            {
                TeardownStart = seq;
            }

            return Task.CompletedTask;
        }

        public Task OnStepFinishedAsync(StepResult result)
        {
            Interlocked.Increment(ref _observerFinishes[result.Node.Index]);
            Terminal[result.Node.Index] = Next($"terminal {result.Node.Index} {result.Status}");
            return Task.CompletedTask;
        }

        public string Trace() => "\n  trace: " + string.Join(" ", _trace);
    }
}
