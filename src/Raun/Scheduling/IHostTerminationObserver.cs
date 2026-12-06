namespace Raun.Scheduling;

/// <summary>
/// An <see cref="IStepObserver"/> that also wants a last word when the test host is about to be
/// terminated: a step or cleanup did not stop within the cancellation grace, so the process is
/// killed and nothing after this call runs. The call is bounded
/// (<see cref="CancellationWatchdog.TerminationFlushBudget"/>); what does not finish in time is lost.
/// </summary>
internal interface IHostTerminationObserver
{
    /// <summary>Called once, from the watchdog, with the reason the host is being terminated.</summary>
    /// <param name="reason">Why the host is terminated.</param>
    /// <param name="unannounced">Steps that are running without a start having been announced: their
    /// arguments are still being prepared.</param>
    Task OnHostTerminatingAsync(string reason, IReadOnlyList<StepContext> unannounced);
}
