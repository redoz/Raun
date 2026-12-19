using System.Runtime.ExceptionServices;
using Aspire.Hosting;
using Raun.Mtp;

namespace Raun;

/// <summary>
/// Owns the application of one test host: starts it as the preflight body, and stops it when the run
/// has ended, whatever the start is doing at that moment.
/// </summary>
/// <remarks>
/// Starts do not overlap: <see cref="Running.ProcessPreflight"/> retries only after the previous start
/// has ended. The stop does overlap a start, because a cancelled session stops waiting for its preflight.
/// </remarks>
internal sealed class AspireApplicationHost(
    AspireRunOptions options, Func<CancellationToken, Task<IAspireApplication>> build) : IDisposable
{
    /// <summary>
    /// The exit code when every test passed but the application or the suite's services did not stop.
    /// Non-zero, because containers or ports may be left behind for the next run to trip over. Outside
    /// the range Microsoft.Testing.Platform uses (0 to 13), so it cannot be read as a test failure, and
    /// below 126, where shells have meanings of their own.
    /// </summary>
    internal const int ShutdownFailedExitCode = 70;

    private static readonly TimeSpan MaxStartGrace = TimeSpan.FromSeconds(10);

    private readonly CancellationTokenSource _stopping = new();
    private readonly Lock _gate = new();
    private Task _start = Task.CompletedTask;
    private Task _disposal = Task.CompletedTask;
    private IAspireApplication? _application;

    public DistributedApplication? Application => Volatile.Read(ref _application)?.Application;

    /// <summary>Runs the test application, then stops everything it used. A failure to stop is
    /// written to <paramref name="error"/> and never hides the tests' own exit code.</summary>
    public async Task<int> RunAsync(Func<Task<int>> run, IAsyncDisposable services, TextWriter error)
    {
        int exitCode;
        string? failure = null;
        try
        {
            exitCode = await run().ConfigureAwait(false);
        }
        finally
        {
            failure = await StopAsync(services).ConfigureAwait(false);
            if (failure is not null)
            {
                await error.WriteLineAsync(failure).ConfigureAwait(false);
            }
        }

        return exitCode == 0 && failure is not null ? ShutdownFailedExitCode : exitCode;
    }

    /// <summary>
    /// The preflight body: build the app, start it, then wait for each declared resource to report
    /// healthy, logging each transition onto the preflight node. The whole of it shares one
    /// <see cref="AspireRunOptions.StartupTimeout"/> rather than one timeout per resource.
    /// </summary>
    public async Task StartAsync(CoverageSourceProjects hosted, ScenarioContext ctx)
    {
        var ended = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        lock (_gate)
        {
            // Under the lock, so that a stop either sees this start or has already refused it.
            _stopping.Token.ThrowIfCancellationRequested();
            _start = ended.Task;
        }

        try
        {
            await StartCoreAsync(hosted, ctx).ConfigureAwait(false);
        }
        finally
        {
            ended.SetResult();
        }
    }

    public void Dispose() => _stopping.Dispose();

    private async Task StartCoreAsync(CoverageSourceProjects hosted, ScenarioContext ctx)
    {
        await DisposePreviousAsync(ctx).ConfigureAwait(false);

        using var cancelled = CancellationTokenSource.CreateLinkedTokenSource(ctx.CancellationToken, _stopping.Token);
        cancelled.Token.ThrowIfCancellationRequested();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancelled.Token);
        timeout.CancelAfter(options.StartupTimeout);

        var healthy = new List<string>();
        IAspireApplication? application = null;
        try
        {
            ctx.Log("building AppHost");
            application = await build(timeout.Token).ConfigureAwait(false);

            // Published before anything else can throw: from here on the stop disposes it.
            Volatile.Write(ref _application, application);
            timeout.Token.ThrowIfCancellationRequested();

            foreach (var (resource, project) in application.Projects)
            {
                hosted.Add(project);
                ctx.Log($"{resource} runs {project}");
            }

            ctx.Log("starting AppHost");
            await application.StartAsync(timeout.Token).ConfigureAwait(false);

            foreach (var resource in options.WaitForResources)
            {
                var started = ctx.TimeProvider.GetUtcNow();
                await application.WaitForHealthyAsync(resource, timeout.Token).ConfigureAwait(false);

                healthy.Add(resource);
                ctx.Log($"{resource}  Healthy ({(ctx.TimeProvider.GetUtcNow() - started).TotalSeconds:0.0}s)");
            }
        }
        catch (Exception error) when (!cancelled.IsCancellationRequested)
        {
            var timedOut = error is OperationCanceledException && timeout.IsCancellationRequested;
            if (application is null && !timedOut)
            {
                // The AppHost's own code threw; there are no resources to describe.
                ExceptionDispatchInfo.Throw(error);
            }

            var message = await StartupDiagnosis.DescribeAsync(
                timedOut ? $"Aspire startup exceeded the {options.StartupTimeout} StartupTimeout." : $"Aspire startup failed: {error.Message}",
                application, options.WaitForResources, healthy, StartupDiagnosis.LogTimeout, cancelled.Token).ConfigureAwait(false);

            throw timedOut ? new TimeoutException(message, error) : new DistributedApplicationException(message, error);
        }
    }

    /// <summary>A failed start in an earlier session of this host left its application behind; a
    /// retry must not run a second copy next to it.</summary>
    private async Task DisposePreviousAsync(ScenarioContext ctx)
    {
        var disposal = DisposeApplicationAsync();
        if (disposal.IsCompletedSuccessfully) return;

        ctx.Log("disposing the application from the failed earlier start");
        try
        {
            await disposal.WaitAsync(options.ShutdownTimeout, ctx.CancellationToken).ConfigureAwait(false);
        }
        catch (TimeoutException error) when (!disposal.IsCompleted)
        {
            throw new TimeoutException(
                $"The application from the failed earlier start did not stop within the {options.ShutdownTimeout} ShutdownTimeout.", error);
        }
    }

    /// <summary>Stops everything within <see cref="AspireRunOptions.ShutdownTimeout"/>. Returns what
    /// went wrong, or null.</summary>
    private async Task<string?> StopAsync(IAsyncDisposable services)
    {
        // On the pool: a dispose that blocks instead of awaiting must not defeat the bound.
        var stop = Task.Run(() => StopCoreAsync(services));
        try
        {
            await stop.WaitAsync(options.ShutdownTimeout).ConfigureAwait(false);
            return null;
        }
        catch (TimeoutException) when (!stop.IsCompleted)
        {
            return $"Raun: the Aspire application did not stop within the {options.ShutdownTimeout} ShutdownTimeout. Its containers or processes may still be running.";
        }
        catch (Exception error)
        {
            return $"Raun: stopping the Aspire application failed. Its containers or processes may still be running.\n{error}";
        }
    }

    private async Task StopCoreAsync(IAsyncDisposable services)
    {
        Task start;
        lock (_gate)
        {
            // Not awaited: the token is cancelled at once, and a callback that hangs must not stop the disposal.
            _ = _stopping.CancelAsync();
            start = _start;
        }

        // Disposing an application that is still creating resources can leave some of them behind, so a
        // cancelled start gets a moment to end first. One that does not is disposed under its feet.
        var grace = options.ShutdownTimeout == Timeout.InfiniteTimeSpan || options.ShutdownTimeout / 2 > MaxStartGrace
            ? MaxStartGrace
            : options.ShutdownTimeout / 2;
        await start.WaitAsync(grace).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);

        try
        {
            // The services go first, because they may use the application. The container also disposes
            // the application if a step resolved it; disposing it twice is harmless.
            await services.DisposeAsync().ConfigureAwait(false);
        }
        finally
        {
            await DisposeApplicationAsync().ConfigureAwait(false);

            // A build that ignored the cancellation can still deliver an application. This keeps
            // waiting for it after StopAsync has given up, for as long as the process lives.
            await start.ConfigureAwait(false);
            await DisposeApplicationAsync().ConfigureAwait(false);
        }
    }

    // A caller can stop waiting, but the next retry and final shutdown must
    // still observe this exact task, including any late disposal failure.
    private Task DisposeApplicationAsync()
    {
        lock (_gate)
        {
            if (Interlocked.Exchange(ref _application, null) is { } application)
            {
                _disposal = Task.Run(() => application.DisposeAsync().AsTask());
            }
            return _disposal;
        }
    }
}
