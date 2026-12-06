using Raun.Scheduling;

namespace Raun.Running;

/// <summary>
/// How a run behaves: its limits and deadlines. Everything that starts a run takes this one type, so a
/// new setting reaches <see cref="RunLoop"/>, the test application and Aspire at once. What a run is
/// made of (services, preflight, scenarios) is not a setting and is passed beside it.
/// </summary>
public record RunOptions
{
    /// <summary>
    /// How many scenarios may run at once. <c>0</c> (the default) means
    /// <see cref="Environment.ProcessorCount"/>; <c>1</c> runs scenarios one after another. Scenarios
    /// that contend for the same thing declare it with <c>[Uses&lt;T&gt;]</c>.
    /// </summary>
    public int MaxParallelScenarios
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    }

    /// <summary>How many steps of one scenario may run at once; <c>0</c> (the default) means unbounded.</summary>
    public int MaxParallelSteps
    {
        get;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            field = value;
        }
    }

    /// <summary>
    /// How long work may take to stop after it was cancelled, before the test host is terminated.
    /// 60 seconds by default; zero allows no grace. Always real time.
    /// </summary>
    public TimeSpan CancellationGracePeriod
    {
        get;
        set
        {
            CancellationWatchdog.ValidateGrace(value);
            field = value;
        }
    } = ScenarioScheduler.DefaultCancellationGracePeriod;

    /// <summary>
    /// How long each cleanup, and the disposal of a scenario's service scope, may take before it has
    /// timed out. 60 seconds by default; must be positive. Always real time.
    /// </summary>
    public TimeSpan CleanupTimeout
    {
        get;
        set
        {
            ScenarioScheduler.ValidateCleanupTimeout(value);
            field = value;
        }
    } = ScenarioScheduler.DefaultCleanupTimeout;

    /// <summary>
    /// Runs scenarios on a deterministic simulated timeline that only moves when a step calls
    /// <see cref="ScenarioContext.SimulateElapsed"/>. For report samples; off by default.
    /// </summary>
    public bool SimulateTime { get; set; }
}
