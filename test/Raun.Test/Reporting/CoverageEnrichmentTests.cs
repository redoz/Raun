using Raun.Reporting;
using Raun.Reporting.Coverage;
using Raun.Reporting.Html;
using Xunit;

namespace Raun.Test;

public sealed class CoverageEnrichmentTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), "raun-enrichment-" + Guid.NewGuid().ToString("N"));
    public CoverageEnrichmentTests() => Directory.CreateDirectory(_directory);
    public void Dispose() { Directory.Delete(_directory, true); GC.SuppressFinalize(this); }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Enriches_in_either_arrival_order_and_preserves_run_timestamp(bool coverageFirst)
    {
        var path = Path.Combine(_directory, "report.html");
        var sink = new HtmlReportSink(path, TimeProvider.System, coverageRequested: true);
        var coverage = new ReportCoverage { Status = "available", Diagnostics = ["classified fixture"] };
        await sink.PublishAsync(new RunStarted(0));
        if (coverageFirst) { await sink.SetCoverageAsync(coverage); }
        await sink.PublishAsync(new RunFinished());
        var initial = await File.ReadAllTextAsync(path);
        var timestamp = initial.Split("\"generatedAtUtc\":\"", StringSplitOptions.None)[1].Split('"')[0];
        if (!coverageFirst) { await sink.SetCoverageAsync(coverage); }
        var enriched = await File.ReadAllTextAsync(path);
        Assert.Contains("classified fixture", enriched, StringComparison.Ordinal);
        Assert.Contains(timestamp, enriched, StringComparison.Ordinal);
        Assert.Contains("\"status\":\"available\"", enriched, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task Failed_enrichment_preserves_the_original_report_and_cleans_temporary_file()
    {
        var path = Path.Combine(_directory, "report.html");
        var sink = new HtmlReportSink(path, TimeProvider.System);
        await sink.PublishAsync(new RunStarted(0));
        await sink.PublishAsync(new RunFinished());
        var original = await File.ReadAllBytesAsync(path);
        // An open file can still be replaced on Unix. Occupy the destination to fail the final rename instead.
        var backup = path + ".original";
        File.Move(path, backup);
        Directory.CreateDirectory(path);
        var sentinel = Path.Combine(path, "occupied.txt");
        await File.WriteAllTextAsync(sentinel, "keep destination");
        await Assert.ThrowsAsync<IOException>(() => sink.SetCoverageAsync(new ReportCoverage { Status = "available" }));
        Assert.Equal(original, await File.ReadAllBytesAsync(backup));
        Assert.Equal(sentinel, Assert.Single(Directory.GetFileSystemEntries(path)));
        Assert.Equal("keep destination", await File.ReadAllTextAsync(sentinel));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
        Directory.Delete(path, true);
        File.Move(backup, path);
        Assert.Equal(original, await File.ReadAllBytesAsync(path));
        await sink.SetCoverageAsync(new ReportCoverage { Status = "available" });
        Assert.Contains("\"status\":\"available\"", await File.ReadAllTextAsync(path), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task A_report_another_program_holds_for_a_moment_is_still_enriched(bool fromController)
    {
        var path = Path.Combine(_directory, "report.html");
        var sink = new HtmlReportSink(path, TimeProvider.System, coverageRequested: true);
        await sink.PublishAsync(new RunStarted(0));
        await sink.PublishAsync(new RunFinished());
        Task enrichment;
        using (new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.None))
        {
            var coverage = new ReportCoverage { Status = "available" };
            enrichment = fromController ? HtmlReportSink.EnrichFileAsync(path, coverage) : sink.SetCoverageAsync(coverage);
            await Task.Delay(TimeSpan.FromMilliseconds(300));
        }
        await enrichment;
        Assert.Contains("\"status\":\"available\"", await File.ReadAllTextAsync(path), StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Fact]
    public async Task Statement_coverage_keeps_the_json_the_report_reads()
    {
        var path = Path.Combine(_directory, "report.html");
        var sink = new HtmlReportSink(path, TimeProvider.System);
        await sink.PublishAsync(new RunStarted(0));
        await sink.PublishAsync(new RunFinished());
        await sink.SetStatementCoverageAsync([
            new ReportStatementResource("api", new ReportStatementSnapshot(
                [new(Guid.Empty, 3, "Api", [new("a.cs", 1, 2, 3, 4)])],
                [new(Guid.Empty, 3, "trace", "span", [0, 2])],
                [new("trace", "span", "parent", "GET /", new DateTime(2026, 1, 2, 3, 4, 5, DateTimeKind.Utc), 1.5)],
                [new(Guid.Empty, "a.cs", "text")], ["note"]), null),
            new ReportStatementResource("worker", null, "missing")]);
        Assert.Contains("""
            "statementCoverage":[{"resource":"api","snapshot":{"methods":[{"module":"00000000-0000-0000-0000-000000000000","method":3,"assembly":"Api","spans":[{"path":"a.cs","line":1,"column":2,"endLine":3,"endColumn":4}]}],"hits":[{"module":"00000000-0000-0000-0000-000000000000","method":3,"trace":"trace","span":"span","indices":[0,2]}],"activities":[{"trace":"trace","span":"span","parent":"parent","name":"GET /","start":"2026-01-02T03:04:05Z","durationMs":1.5}],"sources":[{"module":"00000000-0000-0000-0000-000000000000","path":"a.cs","text":"text"}],"diagnostics":["note"]},"diagnostic":null},{"resource":"worker","snapshot":null,"diagnostic":"missing"}]
            """, await File.ReadAllTextAsync(path), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Concurrent_updates_write_complete_documents()
    {
        var path = Path.Combine(_directory, "report.html");
        var sink = new HtmlReportSink(path, TimeProvider.System);
        await sink.PublishAsync(new RunStarted(0));
        await sink.PublishAsync(new RunFinished());
        await Task.WhenAll(Enumerable.Range(0, 8).Select(i => sink.SetCoverageAsync(
            new ReportCoverage { Status = "available", Diagnostics = ["iteration " + i] })));
        var html = await File.ReadAllTextAsync(path);
        Assert.Contains("</html>", html, StringComparison.Ordinal);
        Assert.DoesNotContain("__RAUN_REPORT_JSON__", html, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }
    [Fact]
    public async Task Controller_enrichment_preserves_existing_payload_and_escapes_source_text()
    {
        var path = Path.Combine(_directory, "report.html");
        const string original = """
        <html><script id="model" type="application/json">{"generatedAtUtc":"keep","summary":{"passed":16},"future":{"keep":true},"coverage":{"status":"pending"}}</script><p>unchanged shell</p></html>
        """;
        await File.WriteAllTextAsync(path, original);
        await HtmlReportSink.EnrichFileAsync(path, new ReportCoverage { Status = "available", Diagnostics = ["</script><script>attack</script>"] });
        var html = await File.ReadAllTextAsync(path);
        var start = html.IndexOf('>') + 1;
        var jsonStart = html.IndexOf('>', start) + 1;
        using var json = System.Text.Json.JsonDocument.Parse(html[jsonStart..html.IndexOf("</script>", StringComparison.Ordinal)]);
        Assert.Equal("keep", json.RootElement.GetProperty("generatedAtUtc").GetString());
        Assert.True(json.RootElement.GetProperty("future").GetProperty("keep").GetBoolean());
        Assert.Equal(16, json.RootElement.GetProperty("summary").GetProperty("passed").GetInt32());
        Assert.Equal("available", json.RootElement.GetProperty("coverage").GetProperty("status").GetString());
        Assert.DoesNotContain("<script>attack", html, StringComparison.Ordinal);
        Assert.EndsWith("</script><p>unchanged shell</p></html>", html, StringComparison.Ordinal);
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }

    [Theory]
    [InlineData("<html>unrelated</html>")]
    [InlineData("<script id=\"model\" type=\"application/json\">broken</script>")]
    public async Task Controller_enrichment_rejects_invalid_reports_without_overwriting_them(string original)
    {
        var path = Path.Combine(_directory, "report.html");
        await File.WriteAllTextAsync(path, original);
        var failure = await Record.ExceptionAsync(() => HtmlReportSink.EnrichFileAsync(path, new ReportCoverage { Status = "available" }));
        Assert.NotNull(failure);
        Assert.Equal(original, await File.ReadAllTextAsync(path));
        Assert.Empty(Directory.GetFiles(_directory, "*.tmp"));
    }
}
