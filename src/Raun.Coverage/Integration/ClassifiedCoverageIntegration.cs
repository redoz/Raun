using Microsoft.Testing.Platform.Builder;
using Microsoft.Testing.Platform.Services;
using Raun.Reporting.Coverage;
using Raun.Reporting.Html;
using Raun.Coverage;
using Raun.Coverage.Projects;

namespace Raun.Mtp.Coverage;

internal sealed class ClassifiedCoverageIntegration : IRaunCoverageIntegration
{
    private readonly CoverageSessionCoordinator _coordinator;
    private readonly CoverageSourceProjects _hostedByThisProcess;
    private CoverletReportEnricher? _coverletReport;
    private readonly CoverageConsole _console = new();
    private readonly TraceCoverageResources _resources;
    private readonly bool _traceEnabled;

    public ClassifiedCoverageIntegration(ITestApplicationBuilder builder)
    {
        var invocationDirectory = Directory.GetCurrentDirectory();
        var factories = CoverageRegistration.For(builder).Factories.ToArray();
        var resources = CoverageRegistration.For(builder).StatementResources;
        _traceEnabled = resources is not null;
        _resources = resources ?? new();
        builder.CommandLine.AddProvider(() => new TraceCoverageOptions());
        var sourceConfiguration = new CoverageSourceConfiguration();
        _hostedByThisProcess = builder.GetCoverageSourceProjects();
        var hostedByTestHost = new HostedProjectsHandoff();
        builder.TestHostControllers.AddEnvironmentVariableProvider(_ => hostedByTestHost);

        async Task<ReportCoverage> AnalyzeAsync(
            FileInfo file, IReadOnlyCollection<string> hostedProjectFiles, CoverageConsole console, CancellationToken token)
        {
            if (sourceConfiguration.Error is { } error) { return BoundedAnalysis.Unavailable(error); }

            var sourceDirectory = SolutionLocator.SourceDirectory(invocationDirectory, System.Reflection.Assembly.GetEntryAssembly()?.Location);
            var analysis = await ClassifiedCoverageAnalyzer.AnalyzeWithWarningsAsync(
                file.FullName, sourceDirectory, sourceConfiguration.Scope, factories, hostedProjectFiles, token).ConfigureAwait(false);
            foreach (var warning in analysis.Warnings)
            {
                await console.WarnAsync("coverage: " + warning).ConfigureAwait(false);
            }

            return analysis.Report;
        }

        _coordinator = new CoverageSessionCoordinator(
            new BoundedAnalysis((file, token) => AnalyzeAsync(file, _hostedByThisProcess.Paths, _console, token), _console));
        builder.TestHost.AddDataConsumer(services =>
        {
            var options = services.GetCommandLineOptions();
            var enabled = options.IsOptionSet("report-html") && (options.IsOptionSet("coverage") || options.IsOptionSet("coverlet"));
            if (enabled) { sourceConfiguration.Initialize(services, invocationDirectory); }
            _coordinator.IsDeliveredElsewhere = options.IsOptionSet("coverlet");
            var consumer = new CoverageArtifactConsumer(_coordinator, enabled);
            _console.Connect(services, consumer);
            return consumer;
        });

        builder.TestHostControllers.AddProcessLifetimeHandler(services =>
        {
            var options = services.GetCommandLineOptions();
            var reportPath = options.IsOptionSet("coverlet") ? Raun.Mtp.HtmlReport.HtmlReportPath.Resolve(services) : null;
            if (reportPath is not null) { sourceConfiguration.Initialize(services, invocationDirectory); }
            var console = new CoverageConsole();
            var enricher = new CoverletReportEnricher(
                () => (services.GetService(typeof(ITestCoverageResult)) as ITestCoverageResult)?.Reports ?? [], reportPath,
                new BoundedAnalysis(async (file, token) =>
                {
                    var hosted = hostedByTestHost.Take(out var problem);
                    if (problem is null) { return await AnalyzeAsync(file, hosted, console, token).ConfigureAwait(false); }
                    await console.WarnAsync("coverage: " + problem).ConfigureAwait(false);
                    var report = await AnalyzeAsync(file, hosted, console, token).ConfigureAwait(false);
                    return report with { Diagnostics = [problem, .. report.Diagnostics] };
                }, console));
            console.Connect(services, enricher);
            return _coverletReport = enricher;
        });
    }
    public Task AttachReportAsync(string session, HtmlReportSink report) => _coordinator.AttachReportAsync(session, report);

    public IAsyncDisposable? BeginStatementCapture(HtmlReportSink report, bool requested) =>
        requested || _traceEnabled ? _resources.Begin(report) : null;

    public async Task CompleteAsync()
    {
        if (HostedProjectsHandoff.FileNamedByController is { } file)
        {
            if (HostedProjectsHandoff.Leave(file, _hostedByThisProcess.Paths) is { } problem)
            {
                await _console.WarnAsync("coverage: " + problem).ConfigureAwait(false);
            }
        }

        if (_coverletReport is not null) { await _coverletReport.EnrichAsync().ConfigureAwait(false); }
        await _coordinator.CompleteAsync().ConfigureAwait(false);
    }

    public void Dispose()
    {
        _resources.Close();
        _coordinator.Dispose();
    }
}
