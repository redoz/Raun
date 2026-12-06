using System.Diagnostics.CodeAnalysis;
using Raun.Reporting.Coverage;

namespace Raun.Mtp.Coverage;

/// <summary>
/// Runs one coverage analysis so that it always ends in something a report can show. The host cannot exit
/// while it waits, and the analysis opens the solution and starts <c>dotnet msbuild</c> per project: without
/// a limit it is a test run that hangs at its end. Both collectors go through here.
/// </summary>
internal sealed class BoundedAnalysis(
    Func<FileInfo, CancellationToken, Task<ReportCoverage>> analyze, CoverageConsole? console = null, TimeSpan? timeout = null)
{
    internal static readonly TimeSpan DefaultTimeout = TimeSpan.FromMinutes(10);

    private readonly TimeSpan _timeout = timeout ?? DefaultTimeout;

    public CoverageConsole Console { get; } = console ?? new CoverageConsole();

    /// <summary>Finds the collector's file and analyses it. What <paramref name="locate"/> throws becomes the reason coverage is unavailable.</summary>
    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "Coverage is best effort: whatever fails, the test results stand and the report says why it has no coverage.")]
    public async Task<ReportCoverage> RunAsync(Func<FileInfo> locate, CancellationToken cancellationToken)
    {
        using var budget = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        ReportCoverage coverage;
        try
        {
            var file = locate();
            await Console.SayAsync("analysing coverage...").ConfigureAwait(false);
            budget.CancelAfter(_timeout);

            // On another thread and with WaitAsync: work that blocks or ignores its token must not hold the run either.
            coverage = await Task.Run(() => analyze(file, budget.Token), budget.Token).WaitAsync(budget.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            coverage = Unavailable("Coverage analysis was cancelled.");
        }
        catch (OperationCanceledException) when (budget.IsCancellationRequested)
        {
            coverage = Unavailable($"Coverage analysis did not finish within {_timeout} and was stopped.");
        }
        catch (Exception error)
        {
            Raun.Diagnostics.DebugTrace.Write("coverage-analysis-failure", error.ToString());
            coverage = Unavailable(error.Message);
        }
        await WarnIfUnavailableAsync(coverage).ConfigureAwait(false);
        return coverage;
    }

    public Task WarnIfUnavailableAsync(ReportCoverage coverage) => coverage.Status == "unavailable"
        ? Console.WarnAsync("the report has no branch coverage. " + string.Join(" ", coverage.Diagnostics)) : Task.CompletedTask;

    public static ReportCoverage Unavailable(string reason) => new() { Status = "unavailable", Diagnostics = [reason] };
}
