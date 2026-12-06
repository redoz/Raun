using System.Diagnostics.CodeAnalysis;
using Raun.Coverage.Runtime;
using Raun.Reporting.Coverage;
using Raun.Reporting.Html;

namespace Raun.Mtp;

/// <summary>Capture directories to pass only to the selected service processes (bind mount for a container).</summary>
public sealed class TraceCoverageResources
{
    private readonly Dictionary<string, string> _directories = new(StringComparer.Ordinal);
    public ICollection<string> ActivitySources { get; } = new List<string>();

    /// <summary>Allocates a private per-resource exchange directory during Aspire preflight.</summary>
    public string DirectoryFor(string resource)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(resource);
        lock (_directories)
        {
            if (!_directories.TryGetValue(resource, out var path))
            {
                path = Directory.CreateTempSubdirectory("raun-coverage-").FullName;
                _directories.Add(resource, path);
            }
            return path;
        }
    }

    internal IAsyncDisposable Begin(HtmlReportSink report)
    {
        try { return new Capture(this, report); }
        catch (InvalidOperationException error) { return new Unavailable(report, error.Message); }
    }

    // Called after the application's last session, including on failure. Never remove a caller-provided path.
    internal void Close()
    {
        foreach (var path in _directories.Values)
        {
            try { Directory.Delete(path, recursive: true); }
            catch (IOException error) { Raun.Diagnostics.DebugTrace.Write("coverage-cleanup", error.Message); }
            catch (UnauthorizedAccessException error) { Raun.Diagnostics.DebugTrace.Write("coverage-cleanup", error.Message); }
        }
        _directories.Clear();
    }

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A report that cannot be written cannot change the test result.")]
    private static async Task ReportAsync(HtmlReportSink report, IReadOnlyList<ReportStatementResource> resources)
    {
        try { await report.SetStatementCoverageAsync(resources).ConfigureAwait(false); }
        catch (Exception error) { Raun.Diagnostics.DebugTrace.Write("statement-coverage-report-failure", error.ToString()); }
    }

    private static Task ReportUnavailableAsync(HtmlReportSink report, string message) => ReportAsync(report, [new("Test host", null, message)]);

    private sealed class Unavailable(HtmlReportSink report, string message) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => new(ReportUnavailableAsync(report, message));
    }

    private sealed class Capture(TraceCoverageResources resources, HtmlReportSink report) : IAsyncDisposable
    {
        private readonly StatementCapture _local = new(resources.ActivitySources);

        [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A failed coverage capture cannot change the test result.")]
        public async ValueTask DisposeAsync()
        {
            try
            {
                var remote = await Task.WhenAll(resources._directories.Select(pair =>
                    ServiceCheckpointReader.FlushAsync(pair.Key, pair.Value, TimeSpan.FromSeconds(5)))).ConfigureAwait(false);
                var results = remote.SelectMany(r => r).Select(r => new ReportStatementResource(r.Resource, r.Snapshot?.ToReport(), r.Diagnostic)).ToList();
                // A host measuring only services still owns the scenario, step and client spans.
                results.Add(new("Test host", _local.Snapshot(requireInstrumentedModule: results.Count == 0).ToReport(), null));
                await ReportAsync(report, results).ConfigureAwait(false);
            }
            catch (Exception error)
            {
                Raun.Diagnostics.DebugTrace.Write("statement-coverage-failure", error.ToString());
                await ReportUnavailableAsync(report, error.Message).ConfigureAwait(false);
            }
            finally { _local.Dispose(); }
        }
    }
}
