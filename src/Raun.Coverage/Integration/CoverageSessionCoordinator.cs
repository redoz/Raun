using System.Diagnostics.CodeAnalysis;
using System.Security.Cryptography;
using Raun.Reporting.Coverage;
using Raun.Reporting.Html;

namespace Raun.Mtp.Coverage;

internal sealed class CoverageSessionCoordinator(BoundedAnalysis analysis) : IDisposable
{
    private readonly SemaphoreSlim _gate = new(1);
    private readonly Dictionary<string, SessionState> _sessions = new(StringComparer.Ordinal);

    /// <summary>
    /// Whether another process adds the coverage after this one has ended, as with Coverlet. Receiving none
    /// here is then normal, and nothing to warn about.
    /// </summary>
    public bool IsDeliveredElsewhere { get; set; }

    public async Task AttachReportAsync(string session, HtmlReportSink report)
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            var state = State(session);
            state.Report = report;
            state.IsDelivered = false;
            await DeliverAsync(state).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task AcceptArtifactAsync(string session, FileInfo file, CancellationToken cancellationToken)
    {
        try { await _gate.WaitAsync(cancellationToken).ConfigureAwait(false); }
        catch (OperationCanceledException) { return; }
        try
        {
            var state = State(session);
            var checksum = await ChecksumAsync(file).ConfigureAwait(false);
            if (checksum is not null && state.Artifacts.Contains(checksum)) { return; }
            state.Coverage = await analysis.RunAsync(() => file, cancellationToken).ConfigureAwait(false);
            state.IsDelivered = false;
            if (checksum is not null && state.Coverage.Status != "unavailable") { state.Artifacts.Add(checksum); }
            await DeliverAsync(state).ConfigureAwait(false);
        }
        finally { _gate.Release(); }
    }

    public async Task DrainAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        _gate.Release();
    }

    /// <summary>
    /// Ends the run for coverage: waits for a delivery in progress, tries again where the report could not be
    /// written, and tells every report that asked for coverage and received none that none is coming. Without
    /// this such a report says "waiting for coverage data" forever.
    /// </summary>
    public async Task CompleteAsync()
    {
        await _gate.WaitAsync().ConfigureAwait(false);
        try
        {
            foreach (var state in _sessions.Values.Where(state => state.Report is not null))
            {
                if (state.Coverage is null)
                {
                    state.Coverage = BoundedAnalysis.Unavailable("No coverage data was received before the run ended.");
                    if (!IsDeliveredElsewhere) { await analysis.WarnIfUnavailableAsync(state.Coverage).ConfigureAwait(false); }
                }
                if (await DeliverAsync(state).ConfigureAwait(false) is { } error)
                {
                    await analysis.Console.WarnAsync("coverage could not be added to the HTML report, which still shows it as pending: " + error.Message).ConfigureAwait(false);
                }
            }
        }
        finally { _gate.Release(); }
    }

    /// <summary>Gives the report its coverage unless it has it. Returns what went wrong.</summary>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Coverage enrichment is best effort and must preserve test results.")]
    private static async Task<Exception?> DeliverAsync(SessionState state)
    {
        if (state.IsDelivered || state.Report is null || state.Coverage is null) { return null; }
        try
        {
            await state.Report.SetCoverageAsync(state.Coverage, CancellationToken.None).ConfigureAwait(false);
            state.IsDelivered = true;
            return null;
        }
        catch (Exception error)
        {
            Raun.Diagnostics.DebugTrace.Write("coverage-report-failure", error.ToString());
            return error;
        }
    }

    /// <summary>Null when the file cannot be read; the analysis then says why.</summary>
    private static async Task<string?> ChecksumAsync(FileInfo file)
    {
        try
        {
            using var stream = file.OpenRead();
            return Convert.ToHexString(await SHA256.HashDataAsync(stream).ConfigureAwait(false));
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException) { return null; }
    }

    private SessionState State(string session)
    {
        if (!_sessions.TryGetValue(session, out var state))
        {
            state = new SessionState();
            _sessions.Add(session, state);
        }
        return state;
    }

    public void Dispose() { _gate.Dispose(); _sessions.Clear(); }

    private sealed class SessionState
    {
        public HtmlReportSink? Report { get; set; }
        public ReportCoverage? Coverage { get; set; }
        public bool IsDelivered { get; set; }
        public HashSet<string> Artifacts { get; } = new(StringComparer.Ordinal);
    }
}
