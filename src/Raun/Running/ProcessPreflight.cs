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
    private sealed record Attempt(Lazy<Task> Start, CancellationToken Starter)
    {
        // A value not yet created is a start whose first caller is just about to make it.
        public bool Failed => Start.IsValueCreated && (Start.Value.IsFaulted || Start.Value.IsCanceled);
    }

    /// <summary>How long a cancelled session waits for the start it made to stop, so that the next
    /// session does not start a second one beside it. Shorter than the default cancellation grace.</summary>
    private static readonly TimeSpan UnwindBudget = TimeSpan.FromSeconds(5);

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
                    // Invoked outside the lock: the delegate's synchronous part may be long. Through an
                    // async method, so a preflight that throws before it returns a task still yields a
                    // faulted task. Lazy would otherwise cache the exception without ever counting as
                    // created, and every later session would rethrow it instead of retrying.
                    attempt = new Attempt(new Lazy<Task>(() => InvokeAsync(context)), context.CancellationToken);
                }

                current = attempt!;
            }

            if (started)
            {
                await WaitForOwnStartAsync(current.Start.Value, context.CancellationToken).ConfigureAwait(false);
                return;
            }

            context.Log("preflight already ran in this test host; reusing it");
            try
            {
                await current.Start.Value.WaitAsync(context.CancellationToken).ConfigureAwait(false);
                return;
            }
            catch (Exception) when (current.Failed && current.Starter.IsCancellationRequested && !context.CancellationToken.IsCancellationRequested)
            {
                context.Log("the session that was starting preflight was cancelled; starting it again");
            }
        }
    }

    private static async Task WaitForOwnStartAsync(Task start, CancellationToken cancellationToken)
    {
        try
        {
            await start.WaitAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!start.IsCompleted)
        {
            await Task.WhenAny(start, Task.Delay(UnwindBudget, CancellationToken.None)).ConfigureAwait(false);
            throw;
        }
    }

    private async Task InvokeAsync(ScenarioContext context) => await preflight(context).ConfigureAwait(false);
}
