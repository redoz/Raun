using System.Globalization;
using Raun;
using Raun.Model;

namespace Raun.Reporting.Html;

/// <summary>
/// Builds the deterministic <see cref="HtmlReportModel"/> from the run-event stream. All layout
/// (lane packing, resource rollup, ms-offset reduction) happens here — not in the renderer — so the
/// JSON is snapshot-testable. Drive it with <see cref="OnRunStarted"/> (the canonical
/// scenario order), <see cref="OnScenarioStarted"/>, one <see cref="OnStepFinished"/> per terminal
/// step, then <see cref="Build"/>. Scenarios run concurrently, so step events of different
/// scenarios interleave; each is routed by its definition, and the report keeps the run's order.
/// </summary>
internal sealed class HtmlReportModelBuilder(HtmlReportSourceOptions? sourceOptions = null)
{
    private readonly List<ScenarioAccumulator> _scenarios = [];
    private readonly Dictionary<string, ScenarioAccumulator> _byId = new(StringComparer.Ordinal);

    /// <summary>Whether the data captured with each resource goes into the report.</summary>
    public bool IncludeSnapshots { get; set; } = true;

    /// <summary>Lays the scenarios out in the run's canonical order before any of them starts.</summary>
    public void OnRunStarted(IReadOnlyList<ScenarioDefinition>? scenarios)
    {
        if (scenarios is null)
        {
            return;
        }

        foreach (var definition in scenarios)
        {
            if (Find(definition.ScenarioId) is null)
            {
                Add(definition);
            }
        }
    }

    public void OnScenarioStarted(ScenarioDefinition definition, TimeSpan waited = default, Type? waitedFor = null)
    {
        var acc = Find(definition.ScenarioId);
        if (acc is null)
        {
            // RunStarted may carry no order (its Scenarios is optional): append as they come.
            acc = Add(definition);
        }

        acc.Started = true;
        acc.Waited = waited;
        acc.WaitedFor = waitedFor;
    }

    /// <summary>Notes a step as running, so a run that ends without its result can still show it.</summary>
    public void OnStepStarted(ScenarioDefinition definition, Scheduling.StepContext context, DateTimeOffset at)
        => Find(definition.ScenarioId)?.StepStarted(context, at);

    public void OnStepFinished(ScenarioDefinition definition, StepResult result)
    {
        var acc = Find(definition.ScenarioId)
                  ?? throw new InvalidOperationException(
                      $"StepFinished for '{definition.ScenarioId}' before its ScenarioStarted.");
        acc.Add(result);
    }

    public void OnScenarioFinished(ScenarioDefinition definition)
    {
        if (Find(definition.ScenarioId) is { } acc)
        {
            acc.Finished = true;
        }
    }

    /// <param name="generatedAtUtc">When the report is written.</param>
    /// <param name="abortedAt">Set when the run is ending because the host is being terminated: the
    /// instant it gave up. Steps still running then get the failure they have no result for, and a
    /// scenario that had not finished is not reported as passed.</param>
    public HtmlReportModel Build(string generatedAtUtc, DateTimeOffset? abortedAt = null)
    {
        if (abortedAt is { } at)
        {
            foreach (var scenario in _scenarios)
            {
                scenario.CutShort(at);
            }
        }

        // A scenario the run never launched (cancellation mid-run, a faulted sibling, a mis-declared
        // token halting further admission) has nothing to report — it never had a Status, and
        // without this filter Build() below would default it to "passed" with zero steps.
        var scenarios = _scenarios.Where(s => s.Started).Select((s, index) => s.Build(index, sourceOptions, IncludeSnapshots)).ToList();

        // Wall clock: earliest start to latest end over the scenarios that ran, not the sum — with
        // concurrent scenarios the sum would count overlapping time twice.
        var ran = _scenarios.Where(s => s.HasSteps).ToList();
        var totalMs = 0d;
        if (ran.Count > 0)
        {
            var origin = ran.Min(s => s.Start);
            totalMs = ran.Max(s => (s.Start - origin).TotalMilliseconds + s.DurationMs);
        }

        var summary = new ReportSummary
        {
            Passed = scenarios.Count(s => s.Status == "passed"),
            Failed = scenarios.Count(s => s.Status == "failed"),
            Skipped = scenarios.Count(s => s.Status == "skipped"),
            TotalMs = totalMs,
        };

        return new HtmlReportModel
        {
            GeneratedAtUtc = generatedAtUtc,
            Summary = summary,
            Scenarios = scenarios,
        };
    }

    private ScenarioAccumulator? Find(string scenarioId)
        => _byId.GetValueOrDefault(scenarioId);

    private ScenarioAccumulator Add(ScenarioDefinition definition)
    {
        var accumulator = new ScenarioAccumulator(definition);
        _scenarios.Add(accumulator);
        _byId.Add(definition.ScenarioId, accumulator);
        return accumulator;
    }

    private sealed class ScenarioAccumulator(ScenarioDefinition definition)
    {
        private readonly List<StepResult> _results = [];
        public ScenarioDefinition Definition { get; } = definition;

        /// <summary>Set by <see cref="HtmlReportModelBuilder.OnScenarioStarted"/>. False means the run never launched this
        /// scenario (cancellation mid-run, a faulted sibling, a mis-declared token halting further
        /// admission) — it has no place in the report, just as it has no MTP node.</summary>
        public bool Started { get; set; }

        public TimeSpan Waited { get; set; }

        public Type? WaitedFor { get; set; }

        /// <summary>The steps that ran or were skipped by the scheduler; a step with no start has no
        /// place on a timeline.</summary>
        private IEnumerable<(DateTimeOffset StartedAt, TimeSpan Duration)> Timed
        {
            get
            {
                foreach (var result in _results)
                {
                    if (result.StartedAt is { } startedAt)
                    {
                        yield return (startedAt, result.Duration);
                    }
                }
            }
        }

        public bool HasSteps => Timed.Any();

        public DateTimeOffset Start => Timed.Any() ? Timed.Min(r => r.StartedAt) : DateTimeOffset.UnixEpoch;

        /// <summary>Latest step end relative to <see cref="Start"/>, in ms; 0 with no timed steps.</summary>
        public double DurationMs => Timed.Any()
            ? Timed.Max(r => Ms(r.StartedAt - Start) + Ms(r.Duration))
            : 0;

        /// <summary>Set when the scenario's last result is in.</summary>
        public bool Finished { get; set; }

        /// <summary>True once the run was terminated with this scenario unfinished.</summary>
        private bool _cutShort;

        private readonly Dictionary<int, (Scheduling.StepContext Context, DateTimeOffset At)> _running = [];

        public void StepStarted(Scheduling.StepContext context, DateTimeOffset at) => _running[context.Node.Index] = (context, at);

        public void Add(StepResult result)
        {
            _running.Remove(result.Node.Index);
            _results.Add(result);
        }

        /// <summary>The run was terminated at <paramref name="at"/>. A step still running never
        /// reports, so it is given the failure it is; the scenario, unfinished, cannot have passed.</summary>
        public void CutShort(DateTimeOffset at)
        {
            if (!Started || Finished)
            {
                return;
            }

            _cutShort = true;
            foreach (var (context, announcedAt) in _running.Values.OrderBy(running => running.Context.Node.Index))
            {
                // What the step recorded until now is what says why it hangs.
                var step = context.Running?.Invoke();
                var recorded = step?.Context;
                var startedAt = step?.StartedAt ?? announcedAt;
                _results.Add(new StepResult
                {
                    Node = context.Node,
                    TitleMessage = StepMessage.FromText(context.DisplayName),
                    Status = StepStatus.Failed,
                    StartedAt = startedAt,
                    Duration = at > startedAt ? at - startedAt : TimeSpan.Zero, // a simulated start can lie ahead of the clock
                    NoteMessages = recorded?.NoteMessages ?? [],
                    LogEntries = recorded?.LogEntries ?? [],
                    Attachments = recorded?.Attachments ?? new Dictionary<string, string>(),
                    Effects = recorded?.Resources.Effects ?? [],
                    Links = recorded?.Resources.Links ?? [],
                    TraceId = recorded?.Activity?.TraceId.ToString(),
                    SpanId = recorded?.Activity?.SpanId.ToString(),
                    Exception = new InvalidOperationException(
                        $"Step '{context.DisplayName}' did not finish: it was still running when the test host was terminated."),
                });
            }

            _running.Clear();
        }

        public ReportScenario Build(int scenarioIndex, HtmlReportSourceOptions? sourceOptions, bool includeSnapshots)
        {
            var start = Start;

            var ordered = _results.OrderBy(r => r.Node.Index).ToList();
            var lanes = PackLanes(ordered, start);
            // Ordinary steps share the MTP labels; the HTML report gives unnumbered Setup an explicit zero.
            var labels = StepNumbering.Compute(Definition);

            // Actual CLR identities are the sole lookup key. Labels never participate in identity.
            var identities = new Dictionary<ResourceIdentity, string>();
            string ResourceId(ResourceIdentity identity)
            {
                if (!identities.TryGetValue(identity, out var id))
                {
                    id = "r" + scenarioIndex.ToString(CultureInfo.InvariantCulture) + "-"
                        + identities.Count.ToString(CultureInfo.InvariantCulture);
                    identities.Add(identity, id);
                }

                return id;
            }

            ReportMessage Message(StepMessage message, string prefix = "")
            {
                var text = prefix + message.Text;
                if (!message.Parts.Any(part => part.Resource.HasValue)) { return new ReportMessage { Text = text }; }
                var parts = new List<ReportMessagePart>();
                if (prefix.Length > 0) { parts.Add(new ReportMessagePart { Text = prefix }); }
                parts.AddRange(message.Parts.Select(part => new ReportMessagePart
                {
                    Text = part.Text,
                    ResourceId = part.Resource is { } identity ? ResourceId(identity) : null,
                    Data = includeSnapshots ? part.Snapshot ?? part.Data : null,
                    DataTruncated = includeSnapshots && part.Snapshot is null && part.DataTruncated,
                }));
                return new ReportMessage { Text = text, Parts = parts };
            }

            // Timer-prefixed: "+1.234s ...".
            ReportMessage LogLine(LogEntry entry) => Message(entry.Content ?? StepMessage.FromText(string.Empty),
                "+" + entry.Elapsed.TotalSeconds.ToString("0.000", CultureInfo.InvariantCulture) + "s ");

            IReadOnlyList<ReportMessage> Log(IReadOnlyList<LogEntry> entries)
            {
                var log = ReportLog.Limit(entries);
                return log.Omitted is null
                    ? [.. log.Beginning.Select(LogLine)]
                    : [.. log.Beginning.Select(LogLine), new ReportMessage { Text = log.Omitted, Truncated = true }, .. log.End.Select(LogLine)];
            }

            var steps = new List<ReportStep>(ordered.Count);
            for (var i = 0; i < ordered.Count; i++)
            {
                var r = ordered[i];
                var offset = r.StartedAt is { } startedAt ? Ms(startedAt - start) : 0;
                steps.Add(new ReportStep
                {
                    StepId = r.Node.StepId,
                    Index = r.Node.Index,
                    Label = r.Node.IsSetup ? "0" : labels[r.Node.Index],
                    IsLifecycle = r.Node.IsSetup || r.Node.IsTeardown,
                    IsBranchBinding = r.Node.Kind == NodeKind.Case,
                    IsValueMerge = r.Node.Kind == NodeKind.Merge,
                    IsGroupArray = r.Node.Kind == NodeKind.Array,
                    Phase = r.Node.Phase,
                    DisplayName = r.DisplayName,
                    TitleMessage = Message(r.TitleMessage),
                    NoteMessages = r.NoteMessages.Select(note => Message(note)).ToList(),
                    LogMessages = Log(r.LogEntries),
                    Status = StatusText(r.Status),
                    OffsetMs = offset,
                    DurationMs = Ms(r.Duration),
                    Lane = lanes[i],
                    // The report graph includes value, ordering, guard, and merge edges.
                    DependsOn = r.Node.DependsOn.Concat(r.Node.WaitsFor)
                        .Concat(r.Node.Guards.Select(guard => guard.ConditionIndex))
                        .Concat(r.Node.MergeSources).Distinct().Order().ToArray(),
                    Dependencies = r.Node.WaitsFor.Count == 0 && r.Node.Guards.Count == 0 && r.Node.MergeSources.Count == 0 ? null
                        : r.Node.DependsOn.Select(index => new ReportDependency(index, "dependency"))
                            .Concat(r.Node.WaitsFor.Select(index => new ReportDependency(index, "ordering")))
                            .Concat(r.Node.Guards.Select(guard => new ReportDependency(guard.ConditionIndex, "condition")))
                            .Concat(r.Node.MergeSources.Select(index => new ReportDependency(index, "alternative")))
                            .Distinct().ToArray(),
                    Guards = r.Node.Guards.Count == 0 ? null : r.Node.Guards,
                    Arms = r.Node.Arms.Count == 0 ? null : r.Node.Arms,
                    GroupId = r.Node.GroupId,
                    Notes = r.Notes,
                    TraceId = r.TraceId,
                    SpanId = r.SpanId,
                    Attachments = r.Attachments
                        .OrderBy(a => a.Key, StringComparer.Ordinal)
                        .Select(a => new ReportAttachment { Name = a.Key, Value = a.Value })
                        .ToList(),
                    Effects = r.Effects.Select(e => new ReportEffect
                    {
                        ResourceId = ResourceId(e.Identity),
                        Effect = e.Effect.ToString(),
                        ActionName = e.Action?.Name,
                        Label = e.Label,
                        Type = e.Identity.Kind.DisplayName,
                        Key = e.Identity.Key.ToString(),
                        OffsetMs = Ms(e.Timestamp - start),
                        Data = !includeSnapshots ? null : e.DataSnapshotCaptured ? e.DataSnapshot : e.Data?.ToString(),
                    }).ToList(),
                    Exception = r.Exception?.ToString(),
                    SkipReason = r.SkipReason,
                });
            }

            // Preserve explicit role-named links. Only actual effects add resource activity.
            // The same endpoints under different roles remain distinct.
            var references = new List<ReportLink>();
            var seenRelations = new HashSet<(ResourceIdentity, ResourceIdentity, string)>();
            foreach (var r in ordered)
            {
                foreach (var relation in r.Links)
                {
                    var subjectType = relation.Source.Kind.DisplayName;
                    var subjectKey = relation.Source.Key.ToString();
                    var targetType = relation.Target.Kind.DisplayName;
                    var targetKey = relation.Target.Key.ToString();
                    if (!seenRelations.Add((relation.Source, relation.Target, relation.Role)))
                    {
                        continue;
                    }

                    references.Add(new ReportLink
                    {
                        SourceId = ResourceId(relation.Source),
                        TargetId = ResourceId(relation.Target),
                        SourceType = subjectType,
                        SourceKey = subjectKey,
                        TargetType = targetType,
                        TargetKey = targetKey,
                        Role = relation.Role,
                    });
                }
            }

            // Mentions and lineage endpoints get entries, but only actual effects add activity.
            var events = ordered.SelectMany(r => r.Effects).ToLookup(e => e.Identity);
            // Choose a stable column name from frozen evidence in authored order. A fallback from
            // an earlier key-only observation must not hide a subsequently observed readable name.
            var resourceLabels = ordered.SelectMany(result => result.Effects.Select(effect => (effect.Identity, effect.Label))
                .Concat(result.TitleMessage.Parts.Concat(result.NoteMessages.SelectMany(note => note.Parts))
                    .Concat(result.LogEntries.SelectMany(entry => entry.Content?.Parts ?? []))
                    .Where(part => part.Resource.HasValue).Select(part => (Identity: part.Resource!.Value, part.Label))))
                .Where(observation => !string.IsNullOrWhiteSpace(observation.Label)
                    && !string.Equals(observation.Label, ResourcePresentation.Display(observation.Identity), StringComparison.Ordinal))
                .ToLookup(observation => observation.Identity, observation => observation.Label);

            var resources = identities.Select(pair => new ReportResource
            {
                Id = pair.Value,
                Label = resourceLabels[pair.Key].FirstOrDefault(),
                QualifiedType = pair.Key.Kind.QualifiedName,
                Type = pair.Key.Kind.DisplayName,
                Key = pair.Key.Key.ToString(),
                Events = events[pair.Key].Select(e => new ReportResourceEvent
                {
                    Effect = e.Effect.ToString(),
                        ActionName = e.Action?.Name,
                    OffsetMs = Ms(e.Timestamp - start),
                    StepId = e.StepId ?? string.Empty,
                }).ToList(),
            }).ToList();

            var status = ScenarioOutcome.Of(ordered).Status switch
            {
                // Stopped between two steps: what ran passed, the scenario did not get to.
                ScenarioStatus.Passed when _cutShort => "skipped",
                ScenarioStatus.Passed => "passed",
                ScenarioStatus.Failed or ScenarioStatus.TimedOut => "failed",
                _ => "skipped",
            };

            var durationMs = steps.Count == 0 ? 0 : steps.Max(s => s.OffsetMs + s.DurationMs);

            return new ReportScenario
            {
                ScenarioId = Definition.ScenarioId,
                DisplayName = Definition.DisplayName,
                ClassDisplayName = Definition.ClassDisplayName,
                MethodName = Definition.MethodName,
                SourceUrl = sourceOptions?.GetUrl(Definition.SourceFile, Definition.SourceLine),
                TypeSourceUrl = sourceOptions?.GetUrl(Definition.TypeSourceFile, Definition.TypeSourceLine),
                StartedAtUtc = start.UtcDateTime.ToString("O", CultureInfo.InvariantCulture),
                DurationMs = durationMs,
                Status = status,
                Steps = steps,
                Resources = resources,
                Links = references,
                Uses = Definition.Uses.Select(u => $"{u.Resource.Name}:{u.Mode}").ToList(),
                Tags = Definition.Tags.Count == 0 ? null : Definition.Tags.Select(t => new ReportTag(t.Key, t.Value)).ToList(),
                WaitedMs = Ms(Waited),
                WaitedFor = WaitedFor?.Name,
            };
        }

        // Greedy interval packing: a step takes the first lane whose last bar ended at/before its start.
        private static int[] PackLanes(List<StepResult> ordered, DateTimeOffset start)
        {
            var laneEnds = new List<double>();
            var lanes = new int[ordered.Count];
            for (var i = 0; i < ordered.Count; i++)
            {
                var s = ordered[i].StartedAt is { } startedAt ? Ms(startedAt - start) : 0;
                var e = s + Ms(ordered[i].Duration);
                var lane = -1;
                for (var l = 0; l < laneEnds.Count; l++)
                {
                    if (laneEnds[l] <= s) { lane = l; break; }
                }

                if (lane < 0) { lane = laneEnds.Count; laneEnds.Add(e); }
                else { laneEnds[lane] = e; }

                lanes[i] = lane;
            }

            return lanes;
        }

        private static double Ms(TimeSpan span) => span.TotalMilliseconds;

        private static string StatusText(StepStatus status) => status switch
        {
            StepStatus.Passed => "passed",
            StepStatus.Failed => "failed",
            StepStatus.Skipped => "skipped",
            // A branch arm that was not chosen is a decision, not a skip: its own status, so a scenario
            // whose executed steps all passed stays passed however many arms it did not take.
            StepStatus.NotTaken => "not-taken",
            _ => throw new ArgumentOutOfRangeException(nameof(status), status, null),
        };
    }
}
