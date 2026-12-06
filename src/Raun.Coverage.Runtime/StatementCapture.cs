using System.Collections.Concurrent;
using System.Diagnostics;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Raun.Coverage.Runtime;

public sealed record StatementSpan(string Path, int Line, int Column, int EndLine, int EndColumn);
public sealed record StatementMethod(Guid Module, int Method, string Assembly, IReadOnlyList<StatementSpan> Spans);
public sealed record StatementHits(Guid Module, int Method, string Trace, string Span, IReadOnlyList<int> Indices);
public sealed record StatementSource(Guid Module, string Path, string Text);
public sealed record RecordedActivity(string Trace, string Span, string Parent, string Name, DateTime Start, double DurationMs);
public sealed record StatementSnapshot(IReadOnlyList<StatementMethod> Methods, IReadOnlyList<StatementHits> Hits,
    IReadOnlyList<RecordedActivity> Activities, IReadOnlyList<StatementSource> Sources, IReadOnlyList<string> Diagnostics);

/// <summary>How much one capture keeps. What comes after that is left out, and the snapshot says so.</summary>
internal sealed record CaptureLimits(int Payloads = 100_000, int Activities = 100_000);

/// <summary>What a capture has recorded so far, as counters that only grow. Two equal values mean nothing was added.</summary>
internal readonly record struct CaptureProgress(int Payloads, long Hits, int Activities, bool Running, bool Limited, int Maps);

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
    private readonly CaptureLimits _limits;
    private int _payloadCount;
    private int _activityCount;
    private int _limited;
    private readonly ActivityListener _listener;

    /// <summary>Starts the process's one capture.</summary>
    /// <param name="activitySources">Activity sources to record besides the built-in ones.</param>
    public StatementCapture(IEnumerable<string>? activitySources = null) : this(activitySources, null) { }

    /// <param name="activitySources">Activity sources to record besides the built-in ones.</param>
    /// <param name="limits">How much to keep.</param>
    /// <param name="attached">
    /// Whether the process's probes write here. One capture at a time can have them; a test uses a detached
    /// one to stand in for another process.
    /// </param>
    internal StatementCapture(IEnumerable<string>? activitySources, CaptureLimits? limits, bool attached = true)
    {
        _limits = limits ?? new CaptureLimits();
        var sources = new HashSet<string>(activitySources ?? [], StringComparer.Ordinal) { "Raun", "System.Net.Http", "Microsoft.AspNetCore" };
        _listener = new ActivityListener
        {
            ShouldListenTo = source => sources.Contains(source.Name),
            Sample = static (ref ActivityCreationOptions<ActivityContext> _) => ActivitySamplingResult.AllData,
            SampleUsingParentId = static (ref ActivityCreationOptions<string> _) => ActivitySamplingResult.AllData,
            ActivityStarted = StartActivity,
            ActivityStopped = RecordActivity,
        };
        if (attached && Interlocked.CompareExchange(ref _current, this, null) is not null)
        {
            _listener.Dispose();
            throw new InvalidOperationException("A statement coverage capture is already active.");
        }
        ActivitySource.AddActivityListener(_listener);
    }

    private void StartActivity(Activity activity)
    {
        if (Interlocked.Increment(ref _activityCount) > _limits.Activities)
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
        return capture is null ? Discarded(length) : capture.Payload(module, method, length);
    }

    internal bool[] Payload(Guid module, int method, int length)
    {
        var activity = Activity.Current;
        var key = (module, method, activity?.TraceId ?? default, activity?.SpanId ?? default);
        if (_hits.TryGetValue(key, out var existing)) { return existing; }
        // Counted here because ConcurrentDictionary.Count takes every lock, and this runs in the service's own calls.
        if (Volatile.Read(ref _payloadCount) >= _limits.Payloads)
        {
            if (Volatile.Read(ref _limited) == 0) { Volatile.Write(ref _limited, 1); }
            return Discarded(length);
        }
        var created = new bool[length];
        if (!_hits.TryAdd(key, created)) { return _hits[key]; }
        Interlocked.Increment(ref _payloadCount);
        return created;
    }

    private static bool[] Discarded(int length) => Discard.GetOrAdd(length, static n => new bool[n]);

    internal CaptureProgress Progress()
    {
        int maps;
        lock (_snapshotGate)
        {
            InspectAssemblies();
            maps = _maps.Count + _mapDiagnostics.Count;
        }
        return new(Volatile.Read(ref _payloadCount), _hits.Sum(pair => (long)pair.Value.AsSpan().Count(true)),
            _activities.Count, !_inFlight.IsEmpty, Volatile.Read(ref _limited) != 0, maps);
    }

    public StatementSnapshot Snapshot(bool requireInstrumentedModule = true)
    {
        lock (_snapshotGate) { return ReadSnapshot(requireInstrumentedModule); }
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "One assembly that cannot be read must not end the capture.")]
    private void InspectAssemblies()
    {
        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies().Where(a => !a.IsDynamic))
        {
            if (!_inspected.Add(assembly)) { continue; }
            try
            {
                using var stream = assembly.GetManifestResourceStream("<DynamicAnalysisData>");
                if (stream is null) { continue; }
                var module = assembly.ManifestModule.ModuleVersionId;
                if (_maps.ContainsKey(module)) { continue; }
                var sources = new Dictionary<string, string>(StringComparer.Ordinal);
                _maps.Add(module, DynamicAnalysisMap.Read(stream, module, assembly.GetName().Name!, sources));
                _sources.AddRange(sources.Select(s => new StatementSource(module, s.Key, s.Value)));
            }
            catch (Exception ex)
            {
                _mapDiagnostics.Add($"{assembly.GetName().Name}: {ex.Message}");
            }
        }
    }

    private StatementSnapshot ReadSnapshot(bool requireInstrumentedModule)
    {
        InspectAssemblies();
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
