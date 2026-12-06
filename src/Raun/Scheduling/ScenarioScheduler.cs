using System.Diagnostics;
using Raun.Model;

namespace Raun.Scheduling;

/// <summary>
/// Executes a <see cref="ScenarioDefinition"/> as a DAG: a node runs only once all its
/// dependencies have passed; independent ready nodes run concurrently (bounded by an optional
/// max-parallelism). When a node fails, its transitive dependents are skipped with a summarizing
/// reason while independent branches continue. Per-step timeouts and scenario cancellation are
/// honored. The scheduler is runner-neutral; reporting flows through an optional
/// <see cref="IStepObserver"/>.
/// </summary>
public sealed partial class ScenarioScheduler
{
    /// <summary>Default real-time grace after cancellation: 60 seconds.</summary>
    public static TimeSpan DefaultCancellationGracePeriod => CancellationWatchdog.DefaultGrace;

    /// <summary>Default independent deadline for each cleanup callback: 60 seconds.</summary>
    public static TimeSpan DefaultCleanupTimeout => TimeSpan.FromSeconds(60);

    private readonly int _maxParallelism;
    private readonly TimeProvider _timeProvider;
    private readonly bool _simulatedTime;
    private readonly TimeSpan _cancellationGracePeriod;
    private readonly TimeSpan _cleanupTimeout;

    /// <param name="maxParallelism">Maximum steps running at once; 0 (default) means unbounded.</param>
    /// <param name="timeProvider">Clock for step <see cref="StepResult.StartedAt"/> stamps and step
    /// resource effects; defaults to <see cref="TimeProvider.System"/>. In simulated-time mode this is
    /// sampled once for the run's base instant; per-step clocks are derived from it.</param>
    /// <param name="simulatedTime">When true, drives a deterministic DAG-correct timeline: each step
    /// gets its own <see cref="SimulatedClock"/> seeded at <c>base + start offset</c>, where a node's
    /// start offset is the MAX of its dependencies' finish offsets (parallel siblings overlap; a join
    /// never starts at the SUM of its parallel deps). Step duration is whatever the step advanced its
    /// clock via <see cref="ScenarioContext.SimulateElapsed"/>. When false (the default) timing is
    /// real and byte-for-byte unchanged.</param>
    /// <param name="cancellationGracePeriod">Real time allowed after cancellation before terminating the test host; defaults to 60 seconds.</param>
    /// <param name="cleanupTimeout">Finite positive real-time deadline per cleanup callback; defaults to 60 seconds.</param>
    public ScenarioScheduler(
        int maxParallelism = 0,
        TimeProvider? timeProvider = null,
        bool simulatedTime = false,
        TimeSpan? cancellationGracePeriod = null,
        TimeSpan? cleanupTimeout = null)
    {
        _maxParallelism = maxParallelism;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _simulatedTime = simulatedTime;
        _cancellationGracePeriod = cancellationGracePeriod ?? CancellationWatchdog.DefaultGrace;
        CancellationWatchdog.ValidateGrace(_cancellationGracePeriod);
        _cleanupTimeout = cleanupTimeout ?? DefaultCleanupTimeout;
        ValidateCleanupTimeout(_cleanupTimeout);
    }


    internal DeadlineClock? DeadlineClock { get; init; }

    internal static void ValidateCleanupTimeout(TimeSpan cleanupTimeout)
    {
        if (cleanupTimeout <= TimeSpan.Zero || cleanupTimeout.TotalMilliseconds > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(cleanupTimeout), cleanupTimeout, "Cleanup timeout must be positive and at most Int32.MaxValue milliseconds.");
        }
    }

    /// <summary>Skip reason recorded on steps a filtered run left out entirely.</summary>
    public const string NotSelectedSkipReason = "not selected";

    /// <summary>Skip reason recorded on steps that never ran because the scenario was canceled.</summary>
    public const string CanceledSkipReason = "scenario canceled";

    /// <summary>Skip reason recorded on steps that never ran because the scenario timed out. Distinct
    /// from <see cref="CanceledSkipReason"/> because a timeout is the suite's own fault, not the host's.</summary>
    public const string TimedOutSkipReason = "scenario timed out";

    /// <summary>Skip reason prefix recorded on steps left unresolved when the scheduler itself failed.</summary>
    private const string SchedulerFaultSkipReason = "scheduler failed";

    /// <param name="definition">The scenario graph to run.</param>
    /// <param name="services">Per-scenario service provider surfaced as <c>ctx.Services</c>.</param>
    /// <param name="observer">Receives step lifecycle callbacks; nothing is raised for steps a filter left out.</param>
    /// <param name="cancellationToken">Cancels the scenario; teardown still runs.</param>
    /// <param name="targets">
    /// When non-null, a filtered run: only these node indices and everything they transitively need
    /// (dependencies, merge sources, guard conditions) run, plus teardown. Every other node is left out
    /// entirely — no observer callback, so neither the runner nor the report ever sees it — and is
    /// recorded as <see cref="StepStatus.Skipped"/> with <see cref="NotSelectedSkipReason"/> so the
    /// returned list still has one result per node. Null runs the whole scenario.
    /// </param>
    public async Task<IReadOnlyList<StepResult>> RunAsync(
        ScenarioDefinition definition,
        IServiceProvider? services = null,
        IStepObserver? observer = null,
        IReadOnlySet<int>? targets = null,
        CancellationToken cancellationToken = default)
    {
        definition.Validate();
        return await new ScenarioRun(this, definition, services, observer, targets, cancellationToken).RunAsync().ConfigureAwait(false);
    }

    /// <summary>Starts a step's span with its identity tags, or returns null when nothing listens.</summary>
    internal static Activity? StartStepActivity(ScenarioDefinition definition, ScenarioNode node, string displayName)
    {
        var activity = RaunTelemetry.Source.StartActivity(displayName, ActivityKind.Internal);
        if (activity is null || !activity.IsAllDataRequested)
        {
            return activity;
        }

        activity.SetTag(RaunTelemetry.Attributes.TestSuiteName, definition.DisplayName);
        activity.SetTag(RaunTelemetry.Attributes.TestCaseName, displayName);
        activity.SetTag(RaunTelemetry.Attributes.Scenario, definition.ScenarioId);
        activity.SetTag(RaunTelemetry.Attributes.Step, node.StepId);
        activity.SetTag(RaunTelemetry.Attributes.StepPhase, node.Phase);
        activity.SetTag(RaunTelemetry.Attributes.StepOperation, node.OperationName);
        if (!string.IsNullOrEmpty(node.SourceFile) && node.SourceLine > 0)
        {
            activity.SetTag(RaunTelemetry.Attributes.CodeFilePath, node.SourceFile);
            activity.SetTag(RaunTelemetry.Attributes.CodeLineNumber, node.SourceLine);
        }

        return activity;
    }

    /// <summary>The instant a scenario's log offsets are measured from: fixed up front in simulated mode,
    /// otherwise the first step's StartedAt. Thread-safe: concurrent first steps agree on one value.</summary>
    internal sealed class ScenarioStart
    {
        private long _ticks = -1;

        public DateTimeOffset Of(DateTimeOffset candidate)
        {
            Interlocked.CompareExchange(ref _ticks, candidate.UtcTicks, -1);
            return new DateTimeOffset(Interlocked.Read(ref _ticks), TimeSpan.Zero);
        }
    }
}
