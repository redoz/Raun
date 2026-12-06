using System.Runtime.CompilerServices;
using Aspire.Hosting;

namespace Raun.Aspire.Test;

/// <summary>An application without an AppHost behind it. Starts and stops at once unless told otherwise.</summary>
internal sealed class FakeApplication : IAspireApplication
{
    private readonly TaskCompletionSource _disposed = new(TaskCreationOptions.RunContinuationsAsynchronously);

    public Func<CancellationToken, Task> OnStart { get; init; } = _ => Task.CompletedTask;

    public Func<string, CancellationToken, Task> OnWait { get; init; } = (_, _) => Task.CompletedTask;

    public Func<Task> OnDispose { get; init; } = () => Task.CompletedTask;

    public Func<string, CancellationToken, IAsyncEnumerable<string>> Logs { get; init; } = (_, _) => Lines();

    public IReadOnlyList<ResourceInstance> Instances { get; init; } = [];

    public IReadOnlyList<string> ResourceNames { get; init; } = ["api"];

    public int DisposeCount { get; private set; }

    /// <summary>Completes when disposal has been asked for.</summary>
    public Task Disposed => _disposed.Task;

    public DistributedApplication Application { get; } =
        (DistributedApplication)RuntimeHelpers.GetUninitializedObject(typeof(DistributedApplication));

    public IEnumerable<(string Resource, string ProjectPath)> Projects => [];

    public Task StartAsync(CancellationToken cancellationToken) => OnStart(cancellationToken);

    public Task WaitForHealthyAsync(string resource, CancellationToken cancellationToken) => OnWait(resource, cancellationToken);

    public Task<IReadOnlyList<ResourceInstance>> GetInstancesAsync() => Task.FromResult(Instances);

    public IAsyncEnumerable<string> ReadLogsAsync(string instanceId, CancellationToken cancellationToken) => Logs(instanceId, cancellationToken);

    public async ValueTask DisposeAsync()
    {
        DisposeCount++;
        _disposed.TrySetResult();
        await OnDispose();
    }

    public static async IAsyncEnumerable<string> Lines(params string[] lines)
    {
        foreach (var line in lines)
        {
            await Task.Yield();
            yield return line;
        }
    }
}
