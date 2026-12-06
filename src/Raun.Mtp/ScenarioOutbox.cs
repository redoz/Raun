using System.Collections.Concurrent;

namespace Raun.Mtp;

/// <summary>
/// Sends a scenario's updates to the platform in order, without making anyone wait for a file. The
/// sinks of a run get every event of every scenario one at a time, so a sink that writes a large
/// attachment before it returns holds up all of them. An update with files to write leaves that line:
/// it is sent when they are written, and later updates of the same scenario follow it.
/// </summary>
/// <remarks>The caller serializes <see cref="SendAsync"/>, as the run's event bus does.</remarks>
internal sealed class ScenarioOutbox
{
    private readonly Dictionary<string, Task> _last = new(StringComparer.Ordinal);
    private readonly ConcurrentQueue<Exception> _failures = new();

    /// <summary>Sends an update of one scenario after its earlier ones.</summary>
    /// <param name="scenarioId">The scenario.</param>
    /// <param name="writeFiles">Writes the files the update refers to; null when it has none.</param>
    /// <param name="send">Sends the update.</param>
    public async ValueTask SendAsync(string scenarioId, Action? writeFiles, Func<Task> send)
    {
        if (_last.TryGetValue(scenarioId, out var previous) && previous.IsCompleted)
        {
            _last.Remove(scenarioId);
            previous = null;
        }

        if (writeFiles is null && previous is null)
        {
            await send().ConfigureAwait(false);
            return;
        }

        _last[scenarioId] = SendLaterAsync(previous, writeFiles, send);
    }

    /// <summary>Waits until everything was sent, and throws what went wrong since.</summary>
    public async Task FlushAsync()
    {
        await Task.WhenAll(_last.Values).ConfigureAwait(false);
        if (_failures.TryDequeue(out var failure))
        {
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Throw(failure);
        }
    }

    private async Task SendLaterAsync(Task? previous, Action? writeFiles, Func<Task> send)
    {
        if (previous is not null)
        {
            await previous.ConfigureAwait(false); // never faults
        }

        try
        {
            if (writeFiles is not null)
            {
                await Task.Run(writeFiles).ConfigureAwait(false);
            }

            await send().ConfigureAwait(false);
        }
#pragma warning disable CA1031 // thrown by FlushAsync
        catch (Exception ex)
#pragma warning restore CA1031
        {
            _failures.Enqueue(ex);
        }
    }
}
