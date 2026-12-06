using System.Text;
using Microsoft.Testing.Platform.Extensions.Messages;
using Microsoft.Testing.Platform.Extensions.OutputDevice;
using Microsoft.Testing.Platform.OutputDevice;
using Microsoft.Testing.Platform.Services;
using Raun.Coverage.MicrosoftXml;
using Raun.Mtp.Coverage;
using Raun.Reporting;
using Raun.Reporting.Coverage;
using Raun.Reporting.Html;
using Xunit;

namespace Raun.Coverage.Test;

/// <summary>What happens between a collector's file and the report: the time limit, the write, and what the user is told.</summary>
public sealed class CoverageDeliveryTests : IDisposable
{
    private static readonly ReportCoverage Analysed = new() { Status = "available", Diagnostics = ["analysed"] };

    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("raun-delivery-");
    private readonly Screen _screen = new();
    private readonly CoverageConsole _console = new();

    private string ReportPath => Path.Combine(_directory.FullName, "report.html");

    public CoverageDeliveryTests() => _console.Connect(_screen, _screen);

    public void Dispose() => _directory.Delete(recursive: true);

    [Fact]
    public async Task A_report_that_cannot_be_written_at_first_gets_its_coverage_when_the_run_completes()
    {
        using var coordinator = new CoverageSessionCoordinator(new BoundedAnalysis((_, _) => Task.FromResult(Analysed), _console));
        await coordinator.AttachReportAsync("session", await FinishedReportAsync());
        Block();
        await coordinator.AcceptArtifactAsync("session", Artifact(), TestContext.Current.CancellationToken);
        Unblock();

        await coordinator.CompleteAsync();

        Assert.Contains("\"status\":\"available\"", await ReportAsync(), StringComparison.Ordinal);
        Assert.Empty(_screen.Warnings);
    }

    [Fact]
    public async Task A_report_that_stays_unwritable_is_a_warning_on_the_console()
    {
        using var coordinator = new CoverageSessionCoordinator(new BoundedAnalysis((_, _) => Task.FromResult(Analysed), _console));
        await coordinator.AttachReportAsync("session", await FinishedReportAsync());
        Block();
        await coordinator.AcceptArtifactAsync("session", Artifact(), TestContext.Current.CancellationToken);

        await coordinator.CompleteAsync();

        Assert.Contains("could not be added to the HTML report", Assert.Single(_screen.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_run_that_received_no_coverage_is_a_warning_unless_another_process_adds_it()
    {
        foreach (var elsewhere in new[] { false, true })
        {
            _screen.Warnings.Clear();
            using var coordinator = new CoverageSessionCoordinator(new BoundedAnalysis((_, _) => Task.FromResult(Analysed), _console)) { IsDeliveredElsewhere = elsewhere };
            await coordinator.AttachReportAsync("session", await FinishedReportAsync());

            await coordinator.CompleteAsync();

            Assert.Equal(elsewhere ? 0 : 1, _screen.Warnings.Count);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task A_coverlet_analysis_that_does_not_end_leaves_the_run(bool blocksItsThread)
    {
        using var release = new ManualResetEventSlim();
        await FinishedReportAsync();
        var enricher = Coverlet(async (_, _) =>
        {
            if (blocksItsThread) { release.Wait(TestContext.Current.CancellationToken); }
            await Task.Delay(Timeout.Infinite, TestContext.Current.CancellationToken);
            return Analysed;
        }, TimeSpan.FromMilliseconds(100));

        await enricher.EnrichAsync(TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken);
        release.Set();

        Assert.Contains("did not finish within", await ReportAsync(), StringComparison.Ordinal);
        Assert.Contains("did not finish within", Assert.Single(_screen.Warnings), StringComparison.Ordinal);
    }

    [Fact]
    public async Task The_wait_is_announced_before_either_collectors_analysis_starts()
    {
        var sink = await FinishedReportAsync();
        Task<ReportCoverage> Analyse(FileInfo file, CancellationToken token)
        {
            Assert.Equal("Raun: analysing coverage...", Assert.Single(_screen.Messages));
            return Task.FromResult(Analysed);
        }

        await Coverlet(Analyse).EnrichAsync(TestContext.Current.CancellationToken);
        _screen.Messages.Clear();
        using var coordinator = new CoverageSessionCoordinator(new BoundedAnalysis(Analyse, _console));
        await coordinator.AttachReportAsync("session", sink);
        await coordinator.AcceptArtifactAsync("session", Artifact(), TestContext.Current.CancellationToken);

        Assert.Empty(_screen.Warnings);
        Assert.Contains("\"status\":\"available\"", await ReportAsync(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("MSCV\u0001\u0002")]
    [InlineData("")]
    [InlineData("<coverage />")]
    public void A_file_in_another_format_names_the_option_to_use(string content)
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes(content));
        var error = Assert.Throws<InvalidDataException>(() => MicrosoftCoverageXmlReader.Read(stream));
        Assert.Contains("--coverage-output-format xml", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void An_empty_coverage_file_is_not_taken_for_another_format()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("<results />"));
        var error = Assert.Throws<InvalidDataException>(() => MicrosoftCoverageXmlReader.Read(stream));
        Assert.StartsWith("The collector measured nothing.", error.Message, StringComparison.Ordinal);
        Assert.Equal(OperatingSystem.IsWindows(), MicrosoftCoverageXmlReader.NothingMeasured(new string('x', 190)).Contains("too long", StringComparison.Ordinal));
        Assert.DoesNotContain("too long", MicrosoftCoverageXmlReader.NothingMeasured("short"), StringComparison.Ordinal);
    }

    [Fact]
    public void A_document_without_a_checksum_costs_only_its_own_ranges()
    {
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("""
            <results><modules><module id="build" name="Fixture.dll">
              <source_files><source_file id="0" path="a.cs" /><source_file id="1" path="b.cs" checksum_type="SHA256" checksum="AB" /></source_files>
              <functions><function><ranges>
                <range source_id="0" start_line="1" start_column="1" end_line="1" end_column="2" covered="yes" />
                <range source_id="1" start_line="1" start_column="1" end_line="1" end_column="2" covered="yes" />
              </ranges></function></functions>
            </module></modules></results>
            """));
        var observations = MicrosoftCoverageXmlReader.Read(stream);
        Assert.Equal("b.cs", Assert.Single(Assert.Single(observations.Modules).Ranges).Source.Path);
        Assert.Contains("Fixture.dll: 1 source documents have no checksum", Assert.Single(observations.Diagnostics), StringComparison.Ordinal);
    }

    private CoverletReportEnricher Coverlet(Func<FileInfo, CancellationToken, Task<ReportCoverage>> analyze, TimeSpan? timeout = null)
        => new(() => [new CoverageReportReference(new("coverage-id"), Artifact().FullName, CoverageReportFormat.Custom, "CoverletExtension", "coverlet.json")],
            ReportPath, new BoundedAnalysis(analyze, _console, timeout));

    private async Task<HtmlReportSink> FinishedReportAsync()
    {
        var sink = new HtmlReportSink(ReportPath, TimeProvider.System, true);
        await sink.PublishAsync(new RunStarted(0));
        await sink.PublishAsync(new RunFinished());
        return sink;
    }

    private FileInfo Artifact()
    {
        var file = new FileInfo(Path.Combine(_directory.FullName, "coverage.xml"));
        File.WriteAllText(file.FullName, "<results><modules /></results>");
        return file;
    }

    private Task<string> ReportAsync() => File.ReadAllTextAsync(ReportPath, TestContext.Current.CancellationToken);

    // A directory in the report's place: unlike an open file, it stops the write on every platform.
    private void Block()
    {
        File.Delete(ReportPath);
        Directory.CreateDirectory(ReportPath);
    }

    private void Unblock() => Directory.Delete(ReportPath);

    private sealed class Screen : IServiceProvider, IOutputDevice, IOutputDeviceDataProducer
    {
        public List<string> Messages { get; } = [];
        public List<string> Warnings { get; } = [];
        public string Uid => "screen";
        public string Version => "1.0";
        public string DisplayName => "screen";
        public string Description => "test";
        public Task<bool> IsEnabledAsync() => Task.FromResult(true);
        public object? GetService(Type serviceType) => serviceType == typeof(IOutputDevice) ? this : null;

        public Task DisplayAsync(IOutputDeviceDataProducer producer, IOutputDeviceData data, CancellationToken cancellationToken)
        {
            if (data is WarningMessageOutputDeviceData warning) { Warnings.Add(warning.Message); }
            if (data is TextOutputDeviceData text) { Messages.Add(text.Text); }
            return Task.CompletedTask;
        }
    }
}
