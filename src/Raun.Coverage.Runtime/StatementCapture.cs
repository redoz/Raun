using System.Collections.Concurrent;
using System.Diagnostics;
using System.Reflection;

namespace Raun.Coverage.Runtime;

public sealed record StatementSpan(string Path, int Line, int Column, int EndLine, int EndColumn);
public sealed record StatementMethod(Guid Module, int Method, string Assembly, IReadOnlyList<StatementSpan> Spans);
public sealed record StatementHits(Guid Module, int Method, string Trace, string Span, IReadOnlyList<int> Indices);
public sealed record StatementSource(Guid Module, string Path, string Text);
public sealed record RecordedActivity(string Trace, string Span, string Parent, string Name, DateTime Start, double DurationMs);
public sealed record StatementSnapshot(IReadOnlyList<StatementMethod> Methods, IReadOnlyList<StatementHits> Hits,
    IReadOnlyList<RecordedActivity> Activities, IReadOnlyList<StatementSource> Sources, IReadOnlyList<string> Diagnostics);

public sealed class StatementCapture : IDisposable
{
    private static StatementCapture? _current;
    private static readonly ConcurrentDictionary<int, bool[]> Discard = new();
    private readonly ConcurrentDictionary<(Guid Module, int Method, ActivityTraceId Trace, ActivitySpanId Span), bool[]> _hits = new();
    private readonly ConcurrentQueue<RecordedActivity> _activities = new();
    private readonly ConcurrentDictionary<(ActivityTraceId, ActivitySpanId), byte> _inFlight = new();
    private readonly Dictionary<Guid, List<StatementMethod>> _maps = [];
    private readonly List<StatementSource> _sources = [];
    private readonly HashSet<Assembly> _inspected = [];
    private readonly List<string> _mapDiagnostics = [];
    private readonly object _snapshotGate = new();
    private const int MaximumPayloads = 100_000;
    private const int MaximumActivities = 100_000;
    private int _activityCount;
    private int _limited;
    private readonly ActivityListener _listener;

    public StatementCapture(IEnumerable<string>? activitySources = null)
    {
        var sources = new HashSet<string>(activitySources ?? [], StringComparer.Ordinal) { "Raun", "System.Net.Http", "Microsoft.AspNetCore" };
        _listener = new ActivityListener
        {
            ShouldListenTo = source => sources.Contains(source.Name),
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = static (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStarted = StartActivity,
            ActivityStopped = RecordActivity,
        };
        if (Interlocked.CompareExchange(ref _current, this, null) is not null)
        {
            _listener.Dispose();
            throw new InvalidOperationException("A statement coverage capture is already active.");
        }
        ActivitySource.AddActivityListener(_listener);
    }

    private void StartActivity(Activity activity)
    {
        if (Interlocked.Increment(ref _activityCount) > MaximumActivities)
        {
            Volatile.Write(ref _limited, 1);
            return;
        }
        _inFlight.TryAdd((activity.TraceId, activity.SpanId), 0);
    }

    private void RecordActivity(Activity activity)
    {
        if (!_inFlight.TryRemove((activity.TraceId, activity.SpanId), out _)) { return; }
        _activities.Enqueue(new(activity.TraceId.ToString(), activity.SpanId.ToString(), activity.ParentSpanId.ToString(),
            activity.DisplayName, activity.StartTimeUtc, activity.Duration.TotalMilliseconds));
    }

    internal static bool[] Select(Guid module, int method, int length)
    {
        ServiceCapture.EnsureStarted();
        var capture = Volatile.Read(ref _current);
        if (capture is null) { return Discard.GetOrAdd(length, static n => new bool[n]); }
        var activity = Activity.Current;
        var key = (module, method, activity?.TraceId ?? default, activity?.SpanId ?? default);
        if (capture._hits.TryGetValue(key, out var existing)) { return existing; }
        if (capture._hits.Count >= MaximumPayloads)
        {
            Volatile.Write(ref capture._limited, 1);
            return Discard.GetOrAdd(length, static n => new bool[n]);
        }
        return capture._hits.GetOrAdd(key,
            static (_, size) => new bool[size], length);
    }

    public StatementSnapshot Snapshot(bool requireInstrumentedModule = true)
    {
        lock (_snapshotGate) { return ReadSnapshot(requireInstrumentedModule); }
    }

    private StatementSnapshot ReadSnapshot(bool requireInstrumentedModule)
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic))
        {
            if (!_inspected.Add(assembly)) { continue; }
            using var stream = assembly.GetManifestResourceStream("<DynamicAnalysisData>");
            if (stream is null) { continue; }
            var module = assembly.ManifestModule.ModuleVersionId;
            if (_maps.ContainsKey(module)) { continue; }
            try
            {
                var sources = new Dictionary<string, string>(StringComparer.Ordinal);
                _maps.Add(module, DynamicAnalysisMap.Read(stream, module, assembly.GetName().Name!, sources));
                _sources.AddRange(sources.Select(s => new StatementSource(module, s.Key, s.Value)));
            }
            catch (Exception ex) when (ex is IOException or BadImageFormatException or ArgumentException or OverflowException or IndexOutOfRangeException)
            {
                _mapDiagnostics.Add($"{assembly.GetName().Name}: {ex.Message}");
            }
        }

        var methods = _maps.Values.SelectMany(m => m).ToList();
        var diagnostics = new List<string>(_mapDiagnostics);
        if (!_inFlight.IsEmpty) { diagnostics.Add("Activities were still running at the checkpoint; their hit sets and ancestry may be incomplete."); }
        if (Volatile.Read(ref _limited) != 0) { diagnostics.Add("Capture limit reached; recorded hits and activity ancestry are incomplete."); }
        var lengths = methods.ToDictionary(m => (m.Module, m.Method), m => m.Spans.Count);
        var hits = new List<StatementHits>();
        foreach (var (key, flags) in _hits)
        {
            if (lengths.GetValueOrDefault((key.Module, key.Method)) != flags.Length)
            {
                diagnostics.Add($"No matching span map for {key.Module}, method {key.Method}.");
                continue;
            }
            var indices = Enumerable.Range(0, flags.Length).Where(i => Volatile.Read(ref flags[i])).ToArray();
            hits.Add(new(key.Module, key.Method, key.Trace.ToString(), key.Span.ToString(), indices));
        }
        if (requireInstrumentedModule && methods.Count == 0) { diagnostics.Add("No loaded module supplied a compiler statement map."); }
        return new(methods, hits, _activities.ToArray(), _sources.ToArray(), diagnostics.Distinct().ToArray());
    }

    public void Dispose()
    {
        Interlocked.CompareExchange(ref _current, null, this);
        _listener.Dispose();
    }
}
