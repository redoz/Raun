using System.Text.Json;
using Raun.Coverage.Runtime;
using Raun.Mtp;
using Raun.Reporting;
using Raun.Reporting.Html;
using Xunit;

namespace Raun.Coverage.Test;

public sealed class ServiceCheckpointTests
{
    [Fact]
    public async Task CrashedServiceRetainsItsCheckpointAndCannotAcknowledgeWithAnOldFinal()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var hit = new StatementHits(Guid.NewGuid(), 3, "trace", "span", [1]);
            var checkpoint = new StatementSnapshot([], [hit], [], [], []);
            var batch = new ServiceBatch(ServiceBatch.CurrentVersion, "instance", null, checkpoint);
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "instance.json"), JsonSerializer.Serialize(batch), TestContext.Current.CancellationToken);
            var stale = batch with { Acknowledgement = "old-session", Snapshot = checkpoint with { Hits = [] } };
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "instance.final"), JsonSerializer.Serialize(stale), TestContext.Current.CancellationToken);
            var result = Assert.Single(await ServiceCheckpointReader.FlushAsync("api", directory.FullName, TimeSpan.FromSeconds(1)));
            Assert.Equal("api", result.Resource);
            Assert.NotNull(result.Diagnostic);
            Assert.Equal(hit.Module, Assert.Single(result.Snapshot!.Hits).Module);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task A_checkpoint_that_is_held_open_at_first_is_read_later()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var path = Path.Combine(directory.FullName, "instance.json");
            var batch = new ServiceBatch(ServiceBatch.CurrentVersion, "instance", null, new StatementSnapshot([], [], [], [], []));
            await File.WriteAllTextAsync(path, JsonSerializer.Serialize(batch), TestContext.Current.CancellationToken);
            Task<List<ResourceResult>> flush;
            using (new FileStream(path, FileMode.Open, FileAccess.ReadWrite, FileShare.None))
            {
                flush = ServiceCheckpointReader.FlushAsync("api", directory.FullName, TimeSpan.FromSeconds(3));
                await Task.Delay(TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
            }
            var result = Assert.Single(await flush);

            Assert.NotNull(result.Snapshot);
            Assert.Equal("Final checkpoint not acknowledged.", result.Diagnostic);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task A_request_that_can_never_be_written_is_reported_next_to_what_was_collected()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            directory.CreateSubdirectory("flush").CreateSubdirectory("occupied");
            var batch = new ServiceBatch(ServiceBatch.CurrentVersion, "instance", null, new StatementSnapshot([], [], [], [], []));
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "instance.json"), JsonSerializer.Serialize(batch), TestContext.Current.CancellationToken);

            var results = await ServiceCheckpointReader.FlushAsync("api", directory.FullName, TimeSpan.FromSeconds(1));

            Assert.Equal(2, results.Count);
            Assert.NotNull(results[0].Snapshot);
            Assert.NotNull(results[1].Diagnostic);
            Assert.Empty(directory.GetFiles("*.tmp"));
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task A_service_built_with_another_version_says_to_rebuild_it()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            // What a service wrote before the format had a version.
            await File.WriteAllTextAsync(Path.Combine(directory.FullName, "instance.json"),
                """{"Instance":"instance","Acknowledgement":null,"Snapshot":{"Methods":[],"Hits":[],"Activities":[],"Sources":[],"Diagnostics":[]}}""", TestContext.Current.CancellationToken);

            // It will not answer any better: the host does not wait for the whole limit.
            var flush = ServiceCheckpointReader.FlushAsync("api", directory.FullName, TimeSpan.FromMinutes(10));
            var result = Assert.Single(await flush.WaitAsync(TimeSpan.FromSeconds(30), TestContext.Current.CancellationToken));

            Assert.Null(result.Snapshot);
            Assert.Contains("Rebuild the service image", result.Diagnostic, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task Links_a_service_left_are_neither_written_through_nor_read()
    {
        var root = Directory.CreateTempSubdirectory();
        try
        {
            var directory = root.CreateSubdirectory("capture").FullName;
            var victim = Path.Combine(root.FullName, "victim.txt");
            var batch = new ServiceBatch(ServiceBatch.CurrentVersion, "instance", null, new StatementSnapshot([], [], [], [], []));
            var contents = JsonSerializer.Serialize(batch);
            await File.WriteAllTextAsync(victim, contents, TestContext.Current.CancellationToken);
            try
            {
                foreach (var name in new[] { "flush", "flush.tmp", "instance.json" }) { File.CreateSymbolicLink(Path.Combine(directory, name), victim); }
            }
            catch (IOException error) when (OperatingSystem.IsWindows()) { Assert.Skip("This account may not create links: " + error.Message); }

            var result = Assert.Single(await ServiceCheckpointReader.FlushAsync("api", directory, TimeSpan.FromSeconds(1)));

            Assert.Equal(contents, await File.ReadAllTextAsync(victim, TestContext.Current.CancellationToken));
            Assert.Null(result.Snapshot);
            Assert.Contains("is a link", result.Diagnostic, StringComparison.Ordinal);
        }
        finally { root.Delete(recursive: true); }
    }

    [Fact]
    public async Task A_directory_filled_by_a_service_is_not_read()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            for (var i = 0; i <= ServiceCheckpointReader.MaximumFiles; i++) { await File.WriteAllBytesAsync(Path.Combine(directory.FullName, i + ".json"), [], TestContext.Current.CancellationToken); }
            var result = Assert.Single(await ServiceCheckpointReader.FlushAsync("api", directory.FullName, TimeSpan.FromSeconds(30)));
            Assert.Contains("more than", result.Diagnostic, StringComparison.Ordinal);
        }
        finally { directory.Delete(recursive: true); }
    }

    [Fact]
    public async Task A_second_capture_whose_report_cannot_be_written_does_not_fail_the_run()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var report = new HtmlReportSink(directory.FullName, TimeProvider.System);
            await report.PublishAsync(new RunStarted(0));
            await Assert.ThrowsAnyAsync<Exception>(async () => await report.PublishAsync(new RunFinished()));
            using var active = new StatementCapture();

            await new TraceCoverageResources().Begin(report).DisposeAsync();
        }
        finally { directory.Delete(recursive: true); }
    }
}
