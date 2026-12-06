using System.Text.Json;
using Raun.Coverage.Runtime;

namespace Raun.Mtp;

internal sealed record ResourceResult(string Resource, StatementSnapshot? Snapshot, string? Diagnostic);

internal static class ServiceCheckpointReader
{
    private static readonly JsonSerializerOptions WireOptions = new()
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    internal static async Task<List<ResourceResult>> FlushAsync(string resource, string directory, TimeSpan timeout)
    {
        var nonce = Guid.NewGuid().ToString("N");
        var request = Path.Combine(directory, "flush");
        var results = new Dictionary<string, ResourceResult>(StringComparer.Ordinal);
        var observed = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            await File.WriteAllTextAsync(request + ".tmp", nonce, deadline.Token).ConfigureAwait(false);
            File.Move(request + ".tmp", request, overwrite: true);
            do
            {
                foreach (var marker in Directory.EnumerateFiles(directory, "*.ready"))
                {
                    results.TryAdd(Path.GetFileNameWithoutExtension(marker), new(resource, null, "Service started but has not supplied a checkpoint."));
                }
                foreach (var file in Directory.EnumerateFiles(directory))
                {
                    var extension = Path.GetExtension(file);
                    if (extension is not (".json" or ".final")) { continue; }
                    var instance = Path.GetFileNameWithoutExtension(file);
                    if (results.TryGetValue(instance, out var previous) && previous.Diagnostic is null) { continue; }
                    var written = File.GetLastWriteTimeUtc(file);
                    if (observed.TryGetValue(file, out var read) && read == written) { continue; }
                    observed[file] = written;
                    try
                    {
                        var batch = await ReadAsync(file, instance, deadline.Token).ConfigureAwait(false);
                        bool final = extension == ".final";
                        if (final && batch.Acknowledgement != nonce) { continue; }
                        results[instance] = previous?.Snapshot is not null && batch.Snapshot.Methods.Count == 0 && batch.Snapshot.Diagnostics.Count != 0
                            ? previous with { Diagnostic = string.Join("; ", batch.Snapshot.Diagnostics) }
                            : new(resource, batch.Snapshot, final ? null : "Final checkpoint not acknowledged.");
                    }
                    catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException or InvalidDataException)
                    {
                        results[instance] = new(resource, previous?.Snapshot, error.Message);
                    }
                }
                if (results.Count != 0 && results.Values.All(r => r.Diagnostic is null)) { break; }
                await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token).ConfigureAwait(false);
            }
            while (!deadline.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { /* Retain every completed checkpoint. */ }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            results["error"] = new(resource, null, error.Message);
        }
        if (results.Count == 0) { results["missing"] = new(resource, null, "No instrumented service reported coverage."); }
        return [.. results.Values];
    }

    private static async Task<ServiceBatch> ReadAsync(string path, string instance, CancellationToken token)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > 64 * 1024 * 1024) { throw new InvalidDataException("Service checkpoint exceeds 64 MiB."); }
        var batch = await JsonSerializer.DeserializeAsync<ServiceBatch>(stream, WireOptions, token).ConfigureAwait(false);
        if (batch?.Instance != instance || batch.Snapshot is not { Methods: not null, Hits: not null, Activities: not null, Sources: not null, Diagnostics: not null })
        {
            throw new InvalidDataException("Invalid service checkpoint.");
        }
        return batch;
    }
}
