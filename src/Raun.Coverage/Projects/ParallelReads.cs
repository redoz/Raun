using System.Diagnostics.CodeAnalysis;

namespace Raun.Coverage.Projects;

/// <summary>
/// Reads that start as soon as the need for them is known, a few at a time, and are taken by key. The order
/// in which they finish is not visible, so what is built from them does not depend on timing.
/// </summary>
internal sealed class ParallelReads<T>(int limit, StringComparer comparer, CancellationToken cancellationToken) : IAsyncDisposable
{
    private readonly SemaphoreSlim _slots = new(limit);
    private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
    private readonly Dictionary<string, Task<T>> _reads = new(comparer);

    /// <summary>Starts a read unless the key has one.</summary>
    public void Start(string key, Func<CancellationToken, Task<T>> read)
    {
        if (!_reads.ContainsKey(key)) { _reads.Add(key, ReadAsync(read)); }
    }

    public Task<T> TakeAsync(string key) => _reads[key];

    /// <summary>Stops the reads nobody took and waits for them, so that none outlives its reader.</summary>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A read that was taken has reported its failure; one that was not has nobody to report to.")]
    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync().ConfigureAwait(false);
        try { await Task.WhenAll(_reads.Values).ConfigureAwait(false); }
        catch (Exception) { }
        _stop.Dispose();
        _slots.Dispose();
    }

    private async Task<T> ReadAsync(Func<CancellationToken, Task<T>> read)
    {
        await _slots.WaitAsync(_stop.Token).ConfigureAwait(false);
        try { return await read(_stop.Token).ConfigureAwait(false); }
        finally { _slots.Release(); }
    }
}
