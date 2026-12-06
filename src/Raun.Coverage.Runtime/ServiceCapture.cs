using System.Text.Json;
using System.Diagnostics.CodeAnalysis;

namespace Raun.Coverage.Runtime;

/// <summary>Starts coverage in an owned service when its host supplied a private capture directory.</summary>
public static class ServiceCapture
{
    public const string DirectoryVariable = "RAUN_STATEMENT_CAPTURE_DIRECTORY";
    public const string ActivitySourcesVariable = "RAUN_STATEMENT_ACTIVITY_SOURCES";
    private static readonly Lazy<bool> Started = new(Start);

    internal static void EnsureStarted() => _ = Started.Value;

    private static bool Start()
    {
        var directory = Environment.GetEnvironmentVariable(DirectoryVariable);
        if (string.IsNullOrEmpty(directory) || !Directory.Exists(directory)) { return false; }
        _ = ServeAsync(directory);
        return true;
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A checkpoint failure must be reported without taking down the service.")]
    private static async Task ServeAsync(string directory)
    {
        var sources = Environment.GetEnvironmentVariable(ActivitySourcesVariable)?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var capture = new StatementCapture(sources);
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        // Each replica has a separate file. Atomic replacement leaves its last complete
        // checkpoint readable if the service dies in the middle of the next write.
        var instance = Guid.NewGuid().ToString("N");
        var response = Path.Combine(directory, instance + ".json");
        var request = Path.Combine(directory, "flush");
        string? acknowledged = null;
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100));
        var next = DateTime.UtcNow;
        try
        {
            File.WriteAllBytes(Path.Combine(directory, instance + ".ready"), []);
            while (Directory.Exists(directory))
            {
                var nonce = File.Exists(request) ? await File.ReadAllTextAsync(request).ConfigureAwait(false) : null;
                bool final = nonce != acknowledged;
                if (final || DateTime.UtcNow >= next)
                {
                    ServiceBatch batch;
                    try { batch = new ServiceBatch(instance, nonce, capture.Snapshot()); }
                    catch (Exception error)
                    {
                        batch = new ServiceBatch(instance, nonce, new([], [], [], [], [error.Message]));
                    }
                    // A final answer must remain readable even when the next session has
                    // already started collecting periodic checkpoints.
                    var destination = final ? Path.Combine(directory, instance + ".final") : response;
                    using (var stream = File.Create(destination + ".tmp"))
                    {
                        await JsonSerializer.SerializeAsync(stream, batch).ConfigureAwait(false);
                    }
                    if (final)
                    {
                        capture.Dispose();
                        capture = new StatementCapture(sources);
                    }
                    // Opening the next interval precedes publishing the acknowledgement:
                    // the host can start the next session as soon as the rename completes.
                    File.Move(destination + ".tmp", destination, overwrite: true);
                    acknowledged = nonce;
                    next = DateTime.UtcNow.AddSeconds(5);
                }
                await timer.WaitForNextTickAsync().ConfigureAwait(false);
            }
        }
        catch (IOException) { /* Host reports a missed acknowledgement as partial. */ }
        catch (UnauthorizedAccessException) { /* Service behavior is independent of capture. */ }
        finally { capture.Dispose(); }
    }
}

public sealed record ServiceBatch(string Instance, string? Acknowledgement, StatementSnapshot Snapshot);
