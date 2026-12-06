using System.Runtime.CompilerServices;
using Aspire.Hosting;
using Aspire.Hosting.ApplicationModel;
using Aspire.Hosting.Testing;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Diagnostics.HealthChecks;

namespace Raun;

/// <summary>What preflight needs from a built AppHost, so that its failure paths can be tested
/// without one.</summary>
internal interface IAspireApplication : IAsyncDisposable
{
    DistributedApplication Application { get; }

    /// <summary>Every resource in the app model, whether or not it has started.</summary>
    IReadOnlyList<string> ResourceNames { get; }

    IEnumerable<(string Resource, string ProjectPath)> Projects { get; }

    Task StartAsync(CancellationToken cancellationToken);

    Task WaitForHealthyAsync(string resource, CancellationToken cancellationToken);

    /// <summary>The last known state of every resource instance. A resource with replicas has several.</summary>
    Task<IReadOnlyList<ResourceInstance>> GetInstancesAsync();

    /// <summary>The log lines an instance has written so far. Completes; does not follow the log.</summary>
    IAsyncEnumerable<string> ReadLogsAsync(string instanceId, CancellationToken cancellationToken);
}

/// <summary>The last known state of one running copy of a resource.</summary>
internal sealed record ResourceInstance(
    string Id,
    string Resource,
    string? State,
    HealthStatus? Health = null,
    int? ExitCode = null)
{
    public IReadOnlyList<HealthReportSnapshot> HealthReports { get; init; } = [];

    public bool HasFailed => State == KnownResourceStates.FailedToStart
        || State == KnownResourceStates.RuntimeUnhealthy
        || ExitCode is not (null or 0);

    /// <summary>Aspire reports a health status only while the resource is running.</summary>
    public bool IsUnhealthy => Health is not (null or HealthStatus.Healthy);
}

/// <summary>The real application, built from an AppHost project.</summary>
internal sealed class AspireApplication(DistributedApplication application) : IAspireApplication
{
    private readonly DistributedApplicationModel _model = application.Services.GetRequiredService<DistributedApplicationModel>();

    public DistributedApplication Application => application;

    public IReadOnlyList<string> ResourceNames => [.. _model.Resources.Select(resource => resource.Name)];

    public IEnumerable<(string Resource, string ProjectPath)> Projects => HostedProjects.Of(_model);

    public static async Task<IAspireApplication> BuildAsync<TAppHost>(AspireRunOptions options, CancellationToken cancellationToken)
        where TAppHost : class
    {
        var builder = await DistributedApplicationTestingBuilder.CreateAsync<TAppHost>(cancellationToken).ConfigureAwait(false);
        try
        {
            options.ApplyBuilder(builder);
            return new AspireApplication(await builder.BuildAsync(cancellationToken).ConfigureAwait(false));
        }
        catch
        {
            // The AppHost's own Main is running on another thread and goes on to start the
            // application, even when the wait for the build was cancelled. Disposing the builder stops it.
            await DisposeQuietlyAsync(builder).ConfigureAwait(false);
            throw;
        }
    }

    public Task StartAsync(CancellationToken cancellationToken) => application.StartAsync(cancellationToken);

    public Task WaitForHealthyAsync(string resource, CancellationToken cancellationToken)
        => application.ResourceNotifications.WaitForResourceHealthyAsync(resource, cancellationToken);

    public async Task<IReadOnlyList<ResourceInstance>> GetInstancesAsync()
    {
        // A watch first replays the last state of every instance, without waiting. TryGetCurrentState
        // would need an instance id: it finds nothing under the name of a resource that has replicas.
        var instances = new Dictionary<string, ResourceInstance>();
        using var replayed = new CancellationTokenSource();
        var states = application.ResourceNotifications.WatchAsync(replayed.Token).GetAsyncEnumerator(replayed.Token);
        await using (states.ConfigureAwait(false))
        {
            while (true)
            {
                var next = states.MoveNextAsync().AsTask();
                if (!next.IsCompleted)
                {
                    // Nothing more to replay. The enumerator can only be disposed once this read has ended.
                    await replayed.CancelAsync().ConfigureAwait(false);
                    await ((Task)next).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
                    break;
                }

                if (!await next.ConfigureAwait(false))
                {
                    break;
                }

                var (id, name, snapshot) = (states.Current.ResourceId, states.Current.Resource.Name, states.Current.Snapshot);
                instances[id] = new ResourceInstance(id, name, snapshot.State?.Text, snapshot.HealthStatus, snapshot.ExitCode)
                {
                    HealthReports = snapshot.HealthReports.IsDefault ? [] : snapshot.HealthReports,
                };
            }
        }

        return [.. instances.Values];
    }
    public async IAsyncEnumerable<string> ReadLogsAsync(string instanceId, [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var logs = application.Services.GetRequiredService<ResourceLoggerService>();
        await foreach (var batch in logs.GetAllAsync(instanceId).WithCancellation(cancellationToken).ConfigureAwait(false))
        {
            foreach (var line in batch)
            {
                yield return line.Content;
            }
        }
    }

    public ValueTask DisposeAsync() => application.DisposeAsync();

    /// <summary>The build's own exception is the one to report.</summary>
    private static async Task DisposeQuietlyAsync(IDistributedApplicationTestingBuilder builder)
        => await Task.Run(() => builder.DisposeAsync().AsTask()).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
}
