using Aspire.Hosting;
using Microsoft.Extensions.Diagnostics.HealthChecks;
using Raun.Mtp;
using Xunit;

namespace Raun.Aspire.Test;

/// <summary>Starting and stopping the application, with a fake in place of the AppHost.</summary>
public class AspireApplicationHostTests
{
    private static readonly TimeSpan Short = TimeSpan.FromMilliseconds(200);
    private static readonly TimeSpan Ample = TimeSpan.FromSeconds(30);

    private sealed class Services(Func<Task>? onDispose = null) : IAsyncDisposable
    {
        public async ValueTask DisposeAsync() => await (onDispose?.Invoke() ?? Task.CompletedTask);
    }

    private static AspireRunOptions WaitingFor(params string[] resources)
    {
        var options = new AspireRunOptions { StartupTimeout = Ample, ShutdownTimeout = Ample };
        options.WaitFor(resources);
        return options;
    }

    private static AspireApplicationHost HostOf(AspireRunOptions options, params FakeApplication[] applications)
    {
        var remaining = new Queue<FakeApplication>(applications);
        return new AspireApplicationHost(options, _ => Task.FromResult<IAspireApplication>(remaining.Dequeue()));
    }

    private static ScenarioContext Context(CancellationToken cancellationToken = default)
        => new("preflight", "Preflight", services: null, cancellationToken);

    private static Task Start(AspireApplicationHost host, ScenarioContext? context = null)
        => host.StartAsync(new CoverageSourceProjects(), context ?? Context());

    /// <summary>Runs a suite whose tests produce <paramref name="exitCode"/> against <paramref name="application"/>.</summary>
    private static async Task<(int ExitCode, string Error)> Run(
        AspireRunOptions options, FakeApplication application, int exitCode, Services? services = null)
    {
        using var host = HostOf(options, application);
        using var error = new StringWriter();
        var actual = await host.RunAsync(
            async () =>
            {
                await Start(host);
                return exitCode;
            },
            services ?? new Services(),
            error);
        return (actual, error.ToString());
    }

    [Fact]
    public async Task A_start_waits_for_every_declared_resource_and_exposes_the_application()
    {
        var waited = new List<string>();
        var application = new FakeApplication
        {
            OnWait = (resource, _) =>
            {
                waited.Add(resource);
                return Task.CompletedTask;
            },
        };
        using var host = HostOf(WaitingFor("postgres", "api"), application);

        await Start(host);

        Assert.Equal(["postgres", "api"], waited);
        Assert.Same(application.Application, host.Application);
    }

    [Fact]
    public async Task A_startup_timeout_says_what_is_pending_and_why()
    {
        var options = WaitingFor("postgres", "api");
        options.StartupTimeout = Short;
        using var host = HostOf(options, new FakeApplication
        {
            OnWait = (resource, token) => resource == "api" ? Task.Delay(Timeout.Infinite, token) : Task.CompletedTask,
            Instances =
            [
                new ResourceInstance("postgres-1", "postgres", "Running", HealthStatus.Healthy),
                new ResourceInstance("api-1", "api", "Running", HealthStatus.Unhealthy),
            ],
            Logs = (id, _) => FakeApplication.Lines($"log of {id}"),
        });

        var error = await Assert.ThrowsAsync<TimeoutException>(() => Start(host));

        Assert.Contains("exceeded the 00:00:00.2000000 StartupTimeout", error.Message);
        Assert.Contains("healthy: postgres", error.Message);
        Assert.Contains("pending: api - last state Running, health Unhealthy", error.Message);
        Assert.Contains("log of api-1", error.Message);
        Assert.DoesNotContain("log of postgres-1", error.Message);
    }

    [Fact]
    public async Task A_startup_timeout_while_building_says_so()
    {
        var options = WaitingFor("api");
        options.StartupTimeout = Short;
        using var host = new AspireApplicationHost(options, async token =>
        {
            await Task.Delay(Timeout.Infinite, token);
            return new FakeApplication();
        });

        var error = await Assert.ThrowsAsync<TimeoutException>(() => Start(host));

        Assert.Contains("the AppHost was not built yet", error.Message);
    }

    [Fact]
    public async Task A_resource_that_fails_to_start_is_reported_with_its_exit_code_and_log()
    {
        var cause = new DistributedApplicationException("Stopped waiting for resource 'api'.");
        using var host = HostOf(WaitingFor("api"), new FakeApplication
        {
            OnWait = (_, _) => Task.FromException(cause),
            Instances = [new ResourceInstance("api-1", "api", "Finished", ExitCode: 134)],
            Logs = (_, _) => FakeApplication.Lines("Unhandled exception. BOOM"),
        });

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => Start(host));

        Assert.Same(cause, error.InnerException);
        Assert.Contains("Stopped waiting for resource 'api'.", error.Message);
        Assert.Contains("failed: api - last state Finished, exit code 134", error.Message);
        Assert.Contains("Unhandled exception. BOOM", error.Message);
    }

    [Fact]
    public async Task An_application_that_throws_while_starting_is_diagnosed_the_same_way()
    {
        using var host = HostOf(WaitingFor("api"), new FakeApplication
        {
            OnStart = _ => Task.FromException(new InvalidOperationException("no container runtime")),
            Instances = [new ResourceInstance("db-1", "db", "RuntimeUnhealthy")],
        });

        var error = await Assert.ThrowsAsync<DistributedApplicationException>(() => Start(host));

        Assert.Contains("no container runtime", error.Message);
        Assert.Contains("failed: db - last state RuntimeUnhealthy", error.Message);
    }

    [Fact]
    public async Task An_exception_from_the_AppHosts_own_code_is_not_wrapped()
    {
        var cause = new InvalidOperationException("the AppHost threw");
        using var host = new AspireApplicationHost(WaitingFor("api"), _ => Task.FromException<IAspireApplication>(cause));

        Assert.Same(cause, await Assert.ThrowsAsync<InvalidOperationException>(() => Start(host)));
    }

    [Fact]
    public async Task A_retry_disposes_the_application_of_the_failed_start_first()
    {
        var failed = new FakeApplication { OnStart = _ => Task.FromException(new InvalidOperationException("first")) };
        var retried = new FakeApplication();
        var disposedBeforeBuild = false;
        var builds = 0;
        using var host = new AspireApplicationHost(WaitingFor(), _ =>
        {
            disposedBeforeBuild = failed.Disposed.IsCompleted;
            return Task.FromResult<IAspireApplication>(builds++ == 0 ? failed : retried);
        });
        await Assert.ThrowsAsync<DistributedApplicationException>(() => Start(host));

        await Start(host);

        Assert.True(disposedBeforeBuild);
        Assert.Equal(1, failed.DisposeCount);
        Assert.Same(retried.Application, host.Application);
    }

    [Fact]
    public async Task A_retry_does_not_wait_forever_for_the_failed_application_to_stop()
    {
        var options = WaitingFor();
        options.ShutdownTimeout = Short;
        using var host = HostOf(options, new FakeApplication
        {
            OnStart = _ => Task.FromException(new InvalidOperationException("first")),
            OnDispose = () => Task.Delay(Timeout.Infinite),
        });
        await Assert.ThrowsAsync<DistributedApplicationException>(() => Start(host));

        var error = await Assert.ThrowsAsync<TimeoutException>(() => Start(host));

        Assert.Contains("ShutdownTimeout", error.Message);
    }

    [Fact]
    public async Task A_third_start_cannot_replace_an_application_whose_disposal_timed_out()
    {
        var options = WaitingFor();
        options.ShutdownTimeout = Short;
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new FakeApplication
        {
            OnStart = _ => Task.FromException(new InvalidOperationException("first")),
            OnDispose = () => release.Task,
        };
        var next = new FakeApplication();
        using var host = HostOf(options, first, next);
        await Assert.ThrowsAsync<DistributedApplicationException>(() => Start(host));
        await Assert.ThrowsAsync<TimeoutException>(() => Start(host));
        try { await Assert.ThrowsAsync<TimeoutException>(() => Start(host)); }
        finally { release.SetResult(); }
        options.ShutdownTimeout = Ample;
        await Start(host);
        Assert.Same(next.Application, host.Application);
        Assert.Equal(1, first.DisposeCount);
    }

    [Fact]
    public async Task Cancelled_disposal_wait_preserves_the_failure_for_retry_and_shutdown()
    {
        using var session = new CancellationTokenSource();
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var first = new FakeApplication
        {
            OnStart = _ => Task.FromException(new InvalidOperationException("first")),
            OnDispose = async () => { await session.CancelAsync(); await release.Task; },
        };
        using var host = HostOf(WaitingFor(), first, new FakeApplication());
        await Assert.ThrowsAsync<DistributedApplicationException>(() => Start(host));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Start(host, Context(session.Token)));
        var failure = new InvalidOperationException("late disposal fault");
        release.SetException(failure);
        Assert.Same(failure, await Assert.ThrowsAsync<InvalidOperationException>(() => Start(host)));
        using var error = new StringWriter();
        Assert.Equal(AspireApplicationHost.ShutdownFailedExitCode,
            await host.RunAsync(() => Task.FromResult(0), new Services(), error));
        Assert.Contains(failure.Message, error.ToString());
        Assert.Equal(1, first.DisposeCount);
    }

    [Fact]
    public async Task A_cancelled_session_is_a_cancellation_and_not_a_startup_failure()
    {
        using var session = new CancellationTokenSource();
        using var host = HostOf(WaitingFor("api"), new FakeApplication
        {
            OnWait = async (_, token) =>
            {
                await session.CancelAsync();
                token.ThrowIfCancellationRequested();
            },
        });

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Start(host, Context(session.Token)));
    }

    [Fact]
    public async Task An_application_built_after_the_run_has_ended_is_disposed_before_the_run_returns()
    {
        // The session was cancelled and stopped waiting for its preflight, which is still building.
        var application = new FakeApplication { OnStart = _ => throw new InvalidOperationException("must not start") };
        using var host = new AspireApplicationHost(WaitingFor(), async token =>
        {
            // Ends only once the run is stopping, and delivers an application all the same.
            await Task.Delay(Timeout.Infinite, token).ContinueWith(_ => { }, TaskScheduler.Default);
            return application;
        });
        using var error = new StringWriter();
        Task? start = null;

        var exitCode = await host.RunAsync(
            () =>
            {
                start = Start(host);
                return Task.FromResult(3);
            },
            new Services(),
            error);

        Assert.Equal(3, exitCode);
        Assert.Equal("", error.ToString());
        Assert.Equal(1, application.DisposeCount);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start!);
    }

    [Fact]
    public async Task An_application_built_after_the_stop_gave_up_waiting_is_still_disposed()
    {
        var options = WaitingFor();
        options.ShutdownTimeout = Short;
        var built = new TaskCompletionSource<IAspireApplication>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var host = new AspireApplicationHost(options, _ => built.Task);
        using var error = new StringWriter();
        Task? start = null;
        await host.RunAsync(
            () =>
            {
                start = Start(host);
                return Task.FromResult(3);
            },
            new Services(),
            error);
        Assert.Contains("did not stop within", error.ToString());

        var application = new FakeApplication();
        built.SetResult(application);

        await application.Disposed.WaitAsync(Ample);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start!);
    }

    [Fact]
    public async Task A_start_that_ignores_cancellation_is_disposed_anyway()
    {
        var options = WaitingFor();
        options.ShutdownTimeout = TimeSpan.FromSeconds(2);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var application = new FakeApplication
        {
            OnStart = _ => release.Task,
            OnDispose = () =>
            {
                release.SetCanceled();
                return Task.CompletedTask;
            },
        };
        using var host = HostOf(options, application);
        using var error = new StringWriter();
        Task? start = null;

        await host.RunAsync(
            () =>
            {
                start = Start(host);
                return Task.FromResult(3);
            },
            new Services(),
            error);

        Assert.Equal("", error.ToString());
        Assert.Equal(1, application.DisposeCount);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => start!);
    }

    [Fact]
    public async Task A_start_after_the_run_has_ended_is_refused()
    {
        using var host = HostOf(WaitingFor());
        await host.RunAsync(() => Task.FromResult(0), new Services(), TextWriter.Null);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => Start(host));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(2)]
    public async Task A_clean_stop_keeps_the_exit_code(int exitCode)
    {
        var application = new FakeApplication();

        var run = await Run(WaitingFor(), application, exitCode);

        Assert.Equal((exitCode, ""), run);
        Assert.Equal(1, application.DisposeCount);
    }

    [Theory]
    [InlineData(0, AspireApplicationHost.ShutdownFailedExitCode)]
    [InlineData(2, 2)]
    public async Task A_disposal_error_is_printed_and_does_not_hide_a_test_failure(int exitCode, int expected)
    {
        var application = new FakeApplication { OnDispose = () => Task.FromException(new InvalidOperationException("DISPOSE-BOOM")) };

        var run = await Run(WaitingFor(), application, exitCode);

        Assert.Equal(expected, run.ExitCode);
        Assert.Contains("DISPOSE-BOOM", run.Error);
    }

    [Theory]
    [InlineData(0, AspireApplicationHost.ShutdownFailedExitCode)]
    [InlineData(2, 2)]
    public async Task A_disposal_that_blocks_is_abandoned_after_the_shutdown_timeout(int exitCode, int expected)
    {
        var options = WaitingFor();
        options.ShutdownTimeout = Short;
        using var release = new ManualResetEventSlim();
        var application = new FakeApplication
        {
            OnDispose = () =>
            {
                release.Wait(Ample);
                return Task.CompletedTask;
            },
        };

        var run = await Run(options, application, exitCode);
        release.Set();

        Assert.Equal(expected, run.ExitCode);
        Assert.Contains("did not stop within the 00:00:00.2000000 ShutdownTimeout", run.Error);
    }

    [Fact]
    public async Task A_service_that_fails_to_dispose_does_not_leave_the_application_running()
    {
        var application = new FakeApplication();

        var run = await Run(WaitingFor(), application, 2, new Services(() => Task.FromException(new InvalidOperationException("SERVICE-BOOM"))));

        Assert.Equal(2, run.ExitCode);
        Assert.Contains("SERVICE-BOOM", run.Error);
        Assert.Equal(1, application.DisposeCount);
    }

    [Fact]
    public async Task A_run_that_throws_still_stops_the_application()
    {
        var application = new FakeApplication();
        using var host = HostOf(WaitingFor(), application);

        await Assert.ThrowsAsync<InvalidOperationException>(() => host.RunAsync(
            async () =>
            {
                await Start(host);
                throw new InvalidOperationException("run");
            },
            new Services(),
            TextWriter.Null));

        Assert.Equal(1, application.DisposeCount);
    }
}
