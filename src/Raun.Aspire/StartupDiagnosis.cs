using System.Globalization;
using System.Text;
using System.Text.RegularExpressions;

namespace Raun;

/// <summary>
/// What the Preflight node says when an application does not come up. It is the primary diagnostic, in
/// the test output and in the HTML report, so it carries the state, the health checks and the last log
/// lines of every resource that could be the cause - not only of the ones that were awaited, because
/// an awaited resource is often just waiting for the one that broke.
/// </summary>
internal static class StartupDiagnosis
{
    /// <summary>Resources beyond this many are counted, not described.</summary>
    internal const int MaxInstances = 8;

    /// <summary>Reading logs goes through Aspire's orchestrator, which may be what is broken.</summary>
    internal static readonly TimeSpan LogTimeout = TimeSpan.FromSeconds(5);

    public static async Task<string> DescribeAsync(
        string headline,
        IAspireApplication? application,
        IReadOnlyList<string> awaited,
        IReadOnlyList<string> healthy,
        TimeSpan logTimeout,
        CancellationToken cancellationToken)
    {
        if (application is null)
        {
            return Format(headline, awaited, healthy, resourceNames: null, [], new Dictionary<string, LogTail>());
        }

        try
        {
            var suspects = Suspects(await application.GetInstancesAsync().WaitAsync(logTimeout, cancellationToken).ConfigureAwait(false), awaited, healthy);
            var logs = await ReadLogsAsync(application, suspects.Take(MaxInstances), logTimeout, cancellationToken).ConfigureAwait(false);
            return Format(headline, awaited, healthy, application.ResourceNames, suspects, logs);
        }
        catch (Exception error)
        {
            // Never let the diagnosis replace the failure it describes.
            return $"{headline}\n  (the resource states could not be read: {error.Message})";
        }
    }

    /// <summary>The instances that could explain the failure, the failed ones first.</summary>
    internal static IReadOnlyList<ResourceInstance> Suspects(
        IReadOnlyList<ResourceInstance> instances, IReadOnlyList<string> awaited, IReadOnlyList<string> healthy)
        => [.. instances
            .Where(instance => instance.HasFailed || instance.IsUnhealthy || IsPending(instance.Resource, awaited, healthy))
            .OrderByDescending(instance => instance.HasFailed)];

    internal static string Format(
        string headline,
        IReadOnlyList<string> awaited,
        IReadOnlyList<string> healthy,
        IReadOnlyList<string>? resourceNames,
        IReadOnlyList<ResourceInstance> suspects,
        IReadOnlyDictionary<string, LogTail> logs)
    {
        var message = new StringBuilder()
            .Append(headline)
            .Append("\n  awaited: ").Append(ListOrNone(awaited))
            .Append("\n  healthy: ").Append(ListOrNone(healthy));

        if (resourceNames is null)
        {
            return message.Append("\n  the AppHost was not built yet").ToString();
        }

        foreach (var instance in suspects.Take(MaxInstances))
        {
            AppendInstance(message, instance, IsPending(instance.Resource, awaited, healthy));
            if (logs.TryGetValue(instance.Id, out var tail))
            {
                tail.AppendTo(message);
            }
        }

        if (suspects.Count > MaxInstances)
        {
            message.Append(CultureInfo.InvariantCulture, $"\n  and {suspects.Count - MaxInstances} more resources that failed or are not healthy");
        }

        var described = suspects.Select(instance => instance.Resource).ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (var resource in awaited.Where(name => IsPending(name, awaited, healthy) && !described.Contains(name)))
        {
            message.Append("\n  pending: ").Append(resource).Append(resourceNames.Contains(resource, StringComparer.OrdinalIgnoreCase)
                ? " - no state reported"
                : $" - not in the application model, which has: {ListOrNone(resourceNames)}");
        }

        return message.ToString();
    }

    private static void AppendInstance(StringBuilder message, ResourceInstance instance, bool pending)
    {
        message.Append("\n  ")
            .Append(instance.HasFailed ? "failed: " : pending ? "pending: " : "unhealthy: ")
            .Append(instance.Resource)
            .Append(" - last state ").Append(instance.State ?? "(none)");
        if (instance.Health is { } health)
        {
            message.Append(", health ").Append(health);
        }

        if (instance.ExitCode is { } exitCode)
        {
            message.Append(CultureInfo.InvariantCulture, $", exit code {exitCode}");
        }

        foreach (var report in instance.HealthReports)
        {
            message.Append("\n    health check ").Append(report.Name).Append(": ").Append(report.Status?.ToString() ?? "not run yet");

            // The exception's first line names the cause; the rest is the health checker's own stack.
            foreach (var detail in new[] { report.Description, report.ExceptionText?.Split('\n')[0] })
            {
                if (!string.IsNullOrWhiteSpace(detail))
                {
                    message.Append(" - ").Append(LogTail.Clean(detail));
                }
            }
        }
    }

    private static async Task<IReadOnlyDictionary<string, LogTail>> ReadLogsAsync(
        IAspireApplication application, IEnumerable<ResourceInstance> instances, TimeSpan timeout, CancellationToken cancellationToken)
    {
        var tails = instances.ToDictionary(instance => instance.Id, _ => new LogTail());
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var token = stop.Token;
        var reads = tails.Select(tail => Task.Run(() => tail.Value.ReadAsync(() => application.ReadLogsAsync(tail.Key, token)), CancellationToken.None)).ToArray();

        // A reader may ignore its token, so the wait itself is bounded too. Whatever arrived is shown.
        await Task.WhenAll(reads).WaitAsync(timeout, cancellationToken).ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        await stop.CancelAsync().ConfigureAwait(ConfigureAwaitOptions.SuppressThrowing);
        return tails;
    }

    private static bool IsPending(string resource, IReadOnlyList<string> awaited, IReadOnlyList<string> healthy)
        => awaited.Contains(resource, StringComparer.OrdinalIgnoreCase) && !healthy.Contains(resource, StringComparer.OrdinalIgnoreCase);

    private static string ListOrNone(IReadOnlyList<string> names) => names.Count == 0 ? "(none)" : string.Join(", ", names);
}

/// <summary>The latest lines of one resource's log, bounded however much the resource writes. Ordered by
/// the timestamp Aspire puts before each line, because it hands over stderr and stdout one after the
/// other: taking the end of that would let a busy stdout push out the exception on stderr.</summary>
internal sealed partial class LogTail
{
    /// <summary>Enough for an unhandled exception with its stack: the line that names it comes first.</summary>
    internal const int MaxLines = 50;
    internal const int MaxLineLength = 500;
    internal const int MaxLength = 12_000;

    private readonly Lock _gate = new();
    private readonly PriorityQueue<string, (DateTimeOffset Time, long Order)> _lines = new();
    private DateTimeOffset _time;
    private long _order;
    private int _length;
    private bool _truncated;
    private string? _incomplete = "the log could not be read in time";

    public async Task ReadAsync(Func<IAsyncEnumerable<string>> open)
    {
        string? error = null;
        try
        {
            await foreach (var entry in open().ConfigureAwait(false))
            {
                Add(entry);
            }
        }
        catch (Exception e)
        {
            error = $"the log could not be read: {Clean(e.Message)}";
        }

        lock (_gate)
        {
            _incomplete = error;
        }
    }

    /// <summary>Adds a log entry, which may span several lines.</summary>
    public void Add(string entry)
    {
        lock (_gate)
        {
            foreach (var raw in entry.AsSpan().TrimEnd().EnumerateLines())
            {
                var line = Clean(raw.ToString());
                // A line without a timestamp continues the one before it.
                if (DateTimeOffset.TryParseExact(line.AsSpan(0, Math.Max(0, line.IndexOf(' ', StringComparison.Ordinal))), "O", CultureInfo.InvariantCulture, DateTimeStyles.None, out var time))
                {
                    _time = time;
                }

                _lines.Enqueue(line, (_time, _order++));
                _length += line.Length;
                while (_lines.Count > MaxLines || _length > MaxLength)
                {
                    _length -= _lines.Dequeue().Length;
                    _truncated = true;
                }
            }
        }
    }

    public void AppendTo(StringBuilder message)
    {
        lock (_gate)
        {
            if (_lines.Count > 0)
            {
                message.Append(_truncated ? "\n    last log lines:" : "\n    log:");
                foreach (var (line, _) in _lines.UnorderedItems.OrderBy(item => item.Priority))
                {
                    message.Append("\n      ").Append(line);
                }
            }

            if (_incomplete is not null)
            {
                message.Append("\n    (").Append(_incomplete).Append(')');
            }
            else if (_lines.Count == 0)
            {
                message.Append("\n    (no log output)");
            }
        }
    }

    /// <summary>One printable line: no terminal colours, and no longer than <see cref="MaxLineLength"/>.</summary>
    internal static string Clean(string line)
    {
        var text = AnsiSequence().Replace(line, "").ReplaceLineEndings(" ").TrimEnd();
        return text.Length <= MaxLineLength ? text : string.Concat(text.AsSpan(0, MaxLineLength), "...");
    }

    [GeneratedRegex(@"\x1B\[[0-?]*[ -/]*[@-~]")]
    private static partial Regex AnsiSequence();
}
