using System.Diagnostics.CodeAnalysis;
using System.Text.Json;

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
        var sources = Environment.GetEnvironmentVariable(ActivitySourcesVariable)?.Split(';', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        _ = ServeAsync(directory, () => new StatementCapture(sources), TimeProvider.System, CancellationToken.None);
        return true;
    }

    /// <summary>Writes checkpoints and answers flush requests until the directory is gone or the token is cancelled.</summary>
    internal static async Task ServeAsync(string directory, Func<StatementCapture> open, TimeProvider time, CancellationToken cancellationToken)
    {
        using var writer = new ServiceCheckpointWriter(directory, open, time);
        await Task.CompletedTask.ConfigureAwait(ConfigureAwaitOptions.ForceYielding);
        using var timer = new PeriodicTimer(TimeSpan.FromMilliseconds(100), time);
        try
        {
            while (Directory.Exists(directory))
            {
                // A full disk or a file held by a scanner may be over by the next tick.
                try { await writer.StepAsync(cancellationToken).ConfigureAwait(false); }
                catch (Exception error) when (error is IOException or UnauthorizedAccessException) { }
                await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
    }
}

/// <summary>
/// One service process's side of the exchange. Each process has files of its own, named after its instance:
/// <c>.ready</c> when it started, <c>.json</c> for the periodic checkpoint, <c>.final</c> for the answer to a
/// flush request. A file is replaced as a whole, so the last complete one survives a crash.
/// </summary>
internal sealed class ServiceCheckpointWriter(string directory, Func<StatementCapture> open, TimeProvider time) : IDisposable
{
    internal static readonly TimeSpan Interval = TimeSpan.FromSeconds(5);
    private static readonly TimeSpan RetryInterval = TimeSpan.FromSeconds(1);

    private readonly string _instance = Guid.NewGuid().ToString("N");
    private StatementCapture _capture = open();
    private DateTimeOffset _next = time.GetUtcNow();
    private CaptureProgress? _published;
    private string? _acknowledged;
    private string? _unpublishedAnswer;
    private bool _announced;

    public async Task StepAsync(CancellationToken cancellationToken)
    {
        if (!_announced)
        {
            await File.WriteAllBytesAsync(FileOf(".ready"), [], cancellationToken).ConfigureAwait(false);
            _announced = true;
        }
        var nonce = await ReadRequestAsync(cancellationToken).ConfigureAwait(false);
        if (nonce is not null && nonce != _acknowledged) { await AnswerAsync(nonce, cancellationToken).ConfigureAwait(false); }
        else if (time.GetUtcNow() >= _next) { await CheckpointAsync(nonce, cancellationToken).ConfigureAwait(false); }
    }

    public void Dispose() => _capture.Dispose();

    private async Task<string?> ReadRequestAsync(CancellationToken cancellationToken)
    {
        var path = Path.Combine(directory, "flush");
        if (!File.Exists(path)) { return null; }
        // The host may replace the request at any moment; reading it must not stand in the way.
        using var reader = new StreamReader(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete));
        return await reader.ReadToEndAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task AnswerAsync(string nonce, CancellationToken cancellationToken)
    {
        // The next interval opens before the answer is visible, because the host can start its next session as
        // soon as it is. The answer is complete on disk by then, so a rename that fails is only repeated.
        if (_unpublishedAnswer != nonce)
        {
            await WriteAsync(FileOf(".final.tmp"), nonce, cancellationToken).ConfigureAwait(false);
            _capture.Dispose();
            _capture = open();
            _published = null;
            _unpublishedAnswer = nonce;
        }
        File.Move(FileOf(".final.tmp"), FileOf(".final"), overwrite: true);
        _acknowledged = nonce;
        _next = time.GetUtcNow() + Interval;
    }

    private async Task CheckpointAsync(string? nonce, CancellationToken cancellationToken)
    {
        _next = time.GetUtcNow() + RetryInterval;
        var progress = _capture.Progress();
        if (progress != _published)
        {
            await WriteAsync(FileOf(".json.tmp"), nonce, cancellationToken).ConfigureAwait(false);
            File.Move(FileOf(".json.tmp"), FileOf(".json"), overwrite: true);
            _published = progress;
        }
        _next = time.GetUtcNow() + Interval;
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A failed snapshot must be reported without taking down the service.")]
    private async Task WriteAsync(string path, string? nonce, CancellationToken cancellationToken)
    {
        StatementSnapshot snapshot;
        try { snapshot = _capture.Snapshot(); }
        catch (Exception error) { snapshot = new([], [], [], [], [error.Message]); }
        var stream = File.Create(path);
        await using (stream.ConfigureAwait(false))
        {
            await JsonSerializer.SerializeAsync(stream, new ServiceBatch(ServiceBatch.CurrentVersion, _instance, nonce, snapshot), cancellationToken: cancellationToken).ConfigureAwait(false);
        }
    }

    private string FileOf(string extension) => Path.Combine(directory, _instance + extension);
}

/// <summary>
/// What a service writes for the test host. The two can be built from different package versions (a service
/// image is built separately), so raise <see cref="CurrentVersion"/> whenever this or a record in it changes.
/// </summary>
public sealed record ServiceBatch(int Version, string Instance, string? Acknowledgement, StatementSnapshot Snapshot)
{
    /// <summary>The format this build writes and reads.</summary>
    public static int CurrentVersion => 1;
}
