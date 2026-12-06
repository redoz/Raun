namespace Raun.Model;

/// <summary>Why a step was skipped, for code to decide on. <see cref="StepResult.SkipReason"/> says
/// the same for people to read, and nothing decides on its text.</summary>
public enum SkipCause
{
    /// <summary>A step it needs failed or was skipped.</summary>
    Dependency,

    /// <summary>The run's filter left the step out.</summary>
    NotSelected,

    /// <summary>The host cancelled the run.</summary>
    Canceled,

    /// <summary>The scenario ran out of time.</summary>
    ScenarioTimedOut,

    /// <summary>Preflight failed, so no scenario ran.</summary>
    PreflightFailed,

    /// <summary>The scheduler itself failed and could not run the step.</summary>
    SchedulerFault,
}
