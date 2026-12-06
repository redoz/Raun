using System.Text.Json;
using Raun.Coverage.Runtime;

namespace Raun.Mtp;

internal sealed record ResourceResult(string Resource, StatementSnapshot? Snapshot, string? Diagnostic);

/// <summary>
/// The test host's side of the exchange with a measured service. The service can write to the directory, so
/// what is in it is not trusted: links are neither read nor written through, and sizes and counts are limited.
/// </summary>
internal static class ServiceCheckpointReader
{
    internal const int MaximumFiles = 1000;
    private const int MaximumLength = 64 * 1024 * 1024;

    private static readonly JsonSerializerOptions WireOptions = new()
    {
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true,
    };

    internal static async Task<List<ResourceResult>> FlushAsync(string resource, string directory, TimeSpan timeout)
    {
        var nonce = Guid.NewGuid().ToString("N");
        var results = new Dictionary<string, ResourceResult>(StringComparer.Ordinal);
        var observed = new Dictionary<string, DateTime>(StringComparer.Ordinal);
        var incompatible = new HashSet<string>(StringComparer.Ordinal);
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            await RequestAsync(directory, nonce, deadline.Token).ConfigureAwait(false);
            do
            {
                var files = Directory.EnumerateFiles(directory).Take(MaximumFiles + 1).ToArray();
                if (files.Length > MaximumFiles) { throw new InvalidDataException($"The capture directory holds more than {MaximumFiles} files."); }
                foreach (var marker in files.Where(file => Path.GetExtension(file) == ".ready"))
                {
                    results.TryAdd(Path.GetFileNameWithoutExtension(marker), new(resource, null, "Service started but has not supplied a checkpoint."));
                }
                foreach (var file in files)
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
                        // Opening something that is not a file (a pipe, say) can block, whatever the token says.
                        var batch = await Task.Run(() => ReadAsync(file, instance, deadline.Token), deadline.Token).WaitAsync(deadline.Token).ConfigureAwait(false);
                        bool final = extension == ".final";
                        if (final && batch.Acknowledgement != nonce) { continue; }
                        results[instance] = previous?.Snapshot is not null && batch.Snapshot.Methods.Count == 0 && batch.Snapshot.Diagnostics.Count != 0
                            ? previous with { Diagnostic = string.Join("; ", batch.Snapshot.Diagnostics) }
                            : new(resource, batch.Snapshot, final ? null : "Final checkpoint not acknowledged.");
                    }
                    catch (Exception error) when (error is IOException or JsonException or UnauthorizedAccessException or InvalidDataException or NotSupportedException)
                    {
                        if (error is NotSupportedException) { incompatible.Add(instance); }
                        results[instance] = new(resource, previous?.Snapshot, error.Message);
                    }
                }
                if (results.Count != 0 && results.All(r => r.Value.Diagnostic is null || incompatible.Contains(r.Key))) { break; }
                await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token).ConfigureAwait(false);
            }
            while (!deadline.IsCancellationRequested);
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { /* Retain every completed checkpoint. */ }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidDataException)
        {
            results["error"] = new(resource, null, error.Message);
        }
        if (results.Count == 0) { results["missing"] = new(resource, null, "No instrumented service reported coverage."); }
        return [.. results.Values];
    }

    // A link left under a name the host is known to write would redirect that write to any file of the user's.
    // A new file under a name nobody can guess, then a rename, replaces whatever is there and follows nothing.
    private static async Task RequestAsync(string directory, string nonce, CancellationToken token)
    {
        var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
        var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        await using (stream.ConfigureAwait(false))
        {
            await stream.WriteAsync(System.Text.Encoding.UTF8.GetBytes(nonce), token).ConfigureAwait(false);
        }
        File.Move(temporary, Path.Combine(directory, "flush"), overwrite: true);
    }

    private static async Task<ServiceBatch> ReadAsync(string path, string instance, CancellationToken token)
    {
        if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint)) { throw new InvalidDataException("A service checkpoint is a link, which is not read."); }
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);
        if (stream.Length > MaximumLength) { throw new InvalidDataException("Service checkpoint exceeds 64 MiB."); }
        // Only as much as was measured: the file can grow while it is read.
        var json = new byte[(int)stream.Length];
        await stream.ReadExactlyAsync(json, token).ConfigureAwait(false);
        // Before the rest: another version's records may not parse as this one's.
        if (VersionOf(json) is var version && version != ServiceBatch.CurrentVersion)
        {
            throw new NotSupportedException($"The service writes capture format {version} and this test host reads {ServiceBatch.CurrentVersion}."
                + " Rebuild the service image with the Raun.Coverage.Runtime version the tests use.");
        }
        var batch = JsonSerializer.Deserialize<ServiceBatch>(json, WireOptions);
        if (batch?.Instance != instance || batch.Snapshot is not { Methods: not null, Hits: not null, Activities: not null, Sources: not null, Diagnostics: not null })
        {
            throw new InvalidDataException("Invalid service checkpoint.");
        }
        return batch;
    }

    /// <summary>Zero for a file from before the format had a version.</summary>
    private static int VersionOf(byte[] json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.ValueKind == JsonValueKind.Object && document.RootElement.TryGetProperty(nameof(ServiceBatch.Version), out var value)
            && value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var version) ? version : 0;
    }
}
