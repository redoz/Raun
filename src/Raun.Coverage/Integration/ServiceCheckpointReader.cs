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

    /// <summary>
    /// Asks the service for its final checkpoint and collects what every instance wrote. The service and the
    /// host replace and read the same files at the same time, and a scanner may hold one too. So a failed file
    /// operation is tried again until the time is up, and is reported only if it was still failing then.
    /// </summary>
    internal static async Task<List<ResourceResult>> FlushAsync(string resource, string directory, TimeSpan timeout)
    {
        var exchange = new Exchange(resource, directory);
        using var deadline = new CancellationTokenSource(timeout);
        try
        {
            while (!await exchange.StepAsync(deadline.Token).ConfigureAwait(false))
            {
                await Task.Delay(TimeSpan.FromMilliseconds(100), deadline.Token).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (deadline.IsCancellationRequested) { /* Retain every completed checkpoint. */ }
        return exchange.Finish();
    }

    private sealed class Exchange(string resource, string directory)
    {
        private readonly string _nonce = Guid.NewGuid().ToString("N");
        private readonly Dictionary<string, ResourceResult> _results = new(StringComparer.Ordinal);
        private readonly Dictionary<string, DateTime> _read = new(StringComparer.Ordinal);
        private readonly Dictionary<string, string> _unreadable = new(StringComparer.Ordinal);
        private readonly HashSet<string> _incompatible = new(StringComparer.Ordinal);
        private bool _requested;
        private string? _problem;

        /// <summary>One round. Returns whether there is nothing left to wait for.</summary>
        public async Task<bool> StepAsync(CancellationToken token)
        {
            string[] files;
            try
            {
                _problem = null;
                if (!_requested) { Request(); }
            }
            catch (Exception error) when (IsFileError(error)) { _problem = error.Message; }
            try { files = Directory.EnumerateFiles(directory).Take(MaximumFiles + 1).ToArray(); }
            catch (Exception error) when (IsFileError(error))
            {
                _problem = error.Message;
                return error is DirectoryNotFoundException;
            }
            if (files.Length > MaximumFiles)
            {
                _problem = $"The capture directory holds more than {MaximumFiles} files.";
                return true;
            }
            foreach (var file in files.Where(file => Path.GetExtension(file) is ".ready" or ".json" or ".final"))
            {
                _results.TryAdd(Path.GetFileNameWithoutExtension(file), new(resource, null, "Service started but has not supplied a checkpoint."));
            }
            foreach (var file in files.Where(file => Path.GetExtension(file) is ".json" or ".final")) { await ReadCheckpointAsync(file, token).ConfigureAwait(false); }
            return _requested && _results.Count != 0 && _results.All(result => result.Value.Diagnostic is null || _incompatible.Contains(result.Key));
        }

        public List<ResourceResult> Finish()
        {
            foreach (var (file, error) in _unreadable)
            {
                var instance = Path.GetFileNameWithoutExtension(file);
                if (_results[instance] is { Diagnostic: not null } result) { _results[instance] = result with { Diagnostic = error }; }
            }
            List<ResourceResult> results = [.. _results.Values];
            if (_problem is not null) { results.Add(new(resource, null, _problem)); }
            if (results.Count == 0) { results.Add(new(resource, null, "No instrumented service reported coverage.")); }
            return results;
        }

        // A link left under a name the host is known to write would redirect that write to any file of the user's.
        // A new file under a name nobody can guess, then a rename, replaces whatever is there and follows nothing.
        private void Request()
        {
            var temporary = Path.Combine(directory, Guid.NewGuid().ToString("N") + ".tmp");
            try
            {
                using (var stream = new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None))
                {
                    stream.Write(System.Text.Encoding.UTF8.GetBytes(_nonce));
                }
                File.Move(temporary, Path.Combine(directory, "flush"), overwrite: true);
                _requested = true;
            }
            finally
            {
                if (!_requested) { Remove(temporary); }
            }
        }

        private static void Remove(string temporary)
        {
            try { File.Delete(temporary); }
            catch (Exception error) when (IsFileError(error)) { /* The whole directory is removed when the run ends. */ }
        }
        private async Task ReadCheckpointAsync(string file, CancellationToken token)
        {
            var instance = Path.GetFileNameWithoutExtension(file);
            var previous = _results[instance];
            if (previous.Diagnostic is null) { return; }
            DateTime written = default;
            try
            {
                written = File.GetLastWriteTimeUtc(file);
                if (_read.TryGetValue(file, out var read) && read == written) { return; }
                // Opening something that is not a file (a pipe, say) can block, whatever the token says.
                var batch = await Task.Run(() => ReadAsync(file, instance, token), token).WaitAsync(token).ConfigureAwait(false);
                _read[file] = written;
                _unreadable.Remove(file);
                bool final = Path.GetExtension(file) == ".final";
                if (final && batch.Acknowledgement != _nonce) { return; }
                _results[instance] = previous.Snapshot is not null && batch.Snapshot.Methods.Count == 0 && batch.Snapshot.Diagnostics.Count != 0
                    ? previous with { Diagnostic = string.Join("; ", batch.Snapshot.Diagnostics) }
                    : new(resource, batch.Snapshot, final ? null : "Final checkpoint not acknowledged.");
            }
            catch (Exception error) when (IsFileError(error)) { _unreadable[file] = error.Message; }
            catch (Exception error) when (error is JsonException or InvalidDataException or NotSupportedException)
            {
                // A file is replaced as a whole, so reading this one again gives the same answer.
                _read[file] = written;
                _unreadable.Remove(file);
                if (error is NotSupportedException) { _incompatible.Add(instance); }
                _results[instance] = previous with { Diagnostic = error.Message };
            }
        }
    }

    private static bool IsFileError(Exception error) => error is IOException or UnauthorizedAccessException;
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
