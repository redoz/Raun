namespace Raun.Running;

/// <summary>
/// Makes a preflight run once per host process rather than once per run.
/// </summary>
/// <remarks>
/// <para>
/// One host can serve many sessions: an IDE in server mode, or a mutation-testing tool such as
/// Stryker.NET, which reuses one host for every test run it requests. Preflight is run-level setup —
/// typically starting an application — so running it again in each session would start a second copy
/// next to the first, which usually fails and skips every scenario.
/// </para>
/// <para>
/// Every session still reports its own preflight node. A later session waits for the start that is
/// already running, or passes straight away when that start succeeded. A start that failed or was
/// cancelled is retried by the next session, so a fixed environment (a container runtime started,
/// say) does not need a new host.
/// </para>
/// </remarks>
public sealed class ProcessPreflight
{
    private readonly Func<ScenarioContext, Task> preflight;
    private readonly object gate = new();
    private Attempt? attempt;

    /// <summary>One start of the preflight, and the token of the session that made it.</summary>
    private sealed class Attempt
    {
        private readonly TaskCompletionSource<Task> published = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public CancellationToken Starter { get; }
        public Task Start { get; }
        public bool Failed => Start.IsFaulted || Start.IsCanceled;

        public Attempt(CancellationToken starter)
        {
            Starter = starter;
            Start = published.Task.Unwrap();
        }

        public void Publish(Task start) => published.SetResult(start);
    }

    /// <summary>Wraps <paramref name="preflight"/> so that every run in this process shares one start of it.</summary>
    public ProcessPreflight(Func<ScenarioContext, Task> preflight)
    {
        ArgumentNullException.ThrowIfNull(preflight);
        this.preflight = preflight;
    }

    /// <summary>
    /// Builds the body of each session's preflight node: the process-wide <paramref name="preflight"/>
    /// (started once, shared by every session), then <paramref name="sessionPreflight"/> (run in
    /// every session). <see langword="null"/> when there is neither, so no preflight node exists.
    /// </summary>
    public static Func<ScenarioContext, Task>? Compose(
        Func<ScenarioContext, Task>? preflight,
        Func<ScenarioContext, Task>? sessionPreflight)
    {
        Func<ScenarioContext, Task>? process = preflight is null ? null : new ProcessPreflight(preflight).RunAsync;
        if (sessionPreflight is null)
        {
            return process;
        }

        return async context =>
        {
            if (process is not null)
            {
                await process(context).ConfigureAwait(false);
            }

            context.Log("running session preflight");
            await sessionPreflight(context).ConfigureAwait(false);
        };
    }

    /// <summary>The body of one run's preflight node: starts the preflight, waits for the start
    /// another run made, or returns at once when that start succeeded. A start that failed or was
    /// cancelled is made again: by the next run, or by a run that was waiting when the run that made
    /// it was cancelled.</summary>
    public async Task RunAsync(ScenarioContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        while (true)
        {
            Attempt current;
            bool started;
            lock (gate)
            {
                started = attempt is null || attempt.Failed;
                if (started)
                {
                    // Publish a cancellable wait before invoking any synchronous startup code.
                    attempt = new Attempt(context.CancellationToken);
                }

                current = attempt!;
            }

            if (started)
            {
                // This session owns the delegate's scope. Only joiners may abandon
                // their wait; the scheduler supervises the owner's cancellation grace.
                current.Publish(InvokeAsync(context));
                await current.Start.ConfigureAwait(false);
                return;
            }

            context.Log("preflight already ran in this test host; reusing it");
            try
            {
                await current.Start.WaitAsync(context.CancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception) when (current.Failed && current.Starter.IsCancellationRequested && !context.CancellationToken.IsCancellationRequested)
            {
                context.Log("the session that was starting preflight was cancelled; starting it again");
            }
        }
    }

    private async Task InvokeAsync(ScenarioContext context) => await preflight(context).ConfigureAwait(false);
}
