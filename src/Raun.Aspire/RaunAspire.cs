using Aspire.Hosting;
using Raun.Mtp;
using Microsoft.Extensions.DependencyInjection;

namespace Raun;

/// <summary>
/// Bootstrap for a Raun suite that drives an Aspire application. Call it from your own
/// <c>Program.cs</c> (with <c>&lt;RaunGenerateProgram&gt;false&lt;/RaunGenerateProgram&gt;</c>).
/// </summary>
/// <remarks>
/// <para>
/// Ships <b>no step classes and no steps</b>. The DSL is yours; everything here is reachable from a
/// step you write, through <c>Context.Services</c> or <see cref="ScenarioContextAspireExtensions.Aspire"/>.
/// </para>
/// <para>
/// The application is built here but <b>started as the run's preflight</b>, so startup and the wait
/// for resource health are a reported, timed test node instead of work that happens before the test
/// platform exists — a failed start is then a failing test rather than a process that exits before
/// anything reports.
/// </para>
/// </remarks>
public static class RaunAspire
{
    /// <summary>Builds the AppHost, runs the suite against it, and disposes it.</summary>
    /// <typeparam name="TAppHost">The AppHost project, via its generated <c>Projects.*</c> type.</typeparam>
    /// <param name="args">The command-line arguments passed to the test executable.</param>
    /// <param name="configure">Declares what to wait for and what to register.</param>
    /// <returns>The process exit code to return from <c>Main</c>: the test platform's own, or 70 when the
    /// run succeeded but the application or the registered services did not stop cleanly.</returns>
    public static async Task<int> RunAsync<TAppHost>(
        string[] args,
        Action<AspireRunOptions>? configure = null)
        where TAppHost : class
    {
        ArgumentNullException.ThrowIfNull(args);

        var options = new AspireRunOptions();
        configure?.Invoke(options);

        // Nothing Aspire-related happens until preflight runs. A discovery request (--list-tests,
        // Test Explorer populating) must not build an AppHost, and must certainly not probe for a
        // container runtime — which is what disposing a built-but-unstarted application does.
        using var host = new AspireApplicationHost(options, token => AspireApplication.BuildAsync<TAppHost>(options, token));

        CoverageSourceProjects? hosted = null;

        var services = new ServiceCollection();
        services.AddSingleton(_ =>
        {
            var application = host.Application;
            if (application is null)
            {
                throw new InvalidOperationException("The Aspire application is not available: preflight has not run.");
            }
            return application;
        });
        options.ApplyServices(services);

        // Disposed by the host, together with the application.
        var provider = services.BuildServiceProvider();
        return await host.RunAsync(
            () => RaunTestApplication.RunAsync(
                args,
                options.Run,
                configure: builder =>
                {
                    options.ApplyTestApplication(builder);
                    hosted = builder.GetCoverageSourceProjects();
                },
                services: provider,
                preflight: ctx =>
                {
                    if (hosted is null)
                    {
                        throw new InvalidOperationException("Preflight ran before the test application was configured.");
                    }
                    return host.StartAsync(hosted, ctx);
                },
                sessionPreflight: options.SessionPreflightCallback),
            provider,
            Console.Error).ConfigureAwait(false);
    }
}
/// <summary>Reaches the running Aspire application from a step.</summary>
public static class ScenarioContextAspireExtensions
{
    /// <summary>
    /// The <see cref="DistributedApplication"/> this run is driving. Aspire's own extensions
    /// (<c>CreateHttpClient</c>, <c>GetEndpoint</c>, <c>GetConnectionStringAsync</c>) hang off it, so
    /// this returns the application rather than wrapping it in a facade that would only forward.
    /// </summary>
    /// <exception cref="InvalidOperationException">The run was not started by
    /// <see cref="RaunAspire.RunAsync{TAppHost}"/>.</exception>
    public static DistributedApplication Aspire(this ScenarioContext context)
    {
        ArgumentNullException.ThrowIfNull(context);

        var application = context.Services?.GetService<DistributedApplication>();
        if (application is null)
        {
            throw new InvalidOperationException(
                "No DistributedApplication is registered. Start the run with "
                + "RaunAspire.RunAsync<TAppHost>(args, ...) from your own Program.cs "
                + "(and set <RaunGenerateProgram>false</RaunGenerateProgram>).");
        }
        return application;
    }
}
