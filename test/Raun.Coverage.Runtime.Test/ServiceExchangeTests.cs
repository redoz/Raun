using System.Diagnostics;
using Raun.Mtp;
using Xunit;

namespace Raun.Coverage.Runtime.Test;

/// <summary>
/// The service's writer and the test host's reader, run against each other. The instrumented TraceFixture
/// stands in for the service's code.
/// </summary>
[Collection(nameof(TracePayloadTests))]
public sealed class ServiceExchangeTests : IDisposable
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    private readonly DirectoryInfo _root = Directory.CreateTempSubdirectory("raun-exchange-");
    private readonly ActivitySource _source = new("Raun.Coverage.Runtime.Test.Service");
    private readonly CancellationTokenSource _stop = new();

    private string Exchange { get; }

    public ServiceExchangeTests() => Exchange = _root.CreateSubdirectory("capture").FullName;

    public void Dispose()
    {
        // A service that a failed test left running would keep the probes from the next one.
        _stop.Cancel();
        _stop.Dispose();
        _source.Dispose();
        _root.Delete(recursive: true);
    }

    [Fact]
    public async Task Each_session_receives_its_own_hits_and_activities_with_a_final_answer()
    {
        var service = Serve(Attached);
        var first = await RequestAsync("first request", takeBranch: true);
        var one = Assert.Single(await FlushAsync());
        var second = await RequestAsync("second request", takeBranch: false);
        var two = Assert.Single(await FlushAsync());
        await StopAsync(service);

        AssertSession(one, first, "first request");
        AssertSession(two, second, "second request");
        Assert.NotEqual(Assert.Single(one.Snapshot!.Hits).Indices, Assert.Single(two.Snapshot!.Hits).Indices);

        static void AssertSession(ResourceResult result, string trace, string name)
        {
            Assert.Null(result.Diagnostic);
            Assert.Empty(result.Snapshot!.Diagnostics);
            Assert.Equal(trace, Assert.Single(result.Snapshot.Hits).Trace);
            var activity = Assert.Single(result.Snapshot.Activities);
            Assert.Equal((name, trace), (activity.Name, activity.Trace));
        }
    }

    [Fact]
    public async Task Every_replica_answers_for_itself()
    {
        using var replica = new StatementCapture(null, null, attached: false);
        var services = new[] { Serve(Attached), Serve(() => replica) };
        var method = replica.Snapshot().Methods.First(method => method.Spans.Count > 1);
        replica.Payload(method.Module, method.Method, method.Spans.Count)[1] = true;
        var trace = await RequestAsync("request", takeBranch: true);
        await WaitForFilesAsync("*.ready", 2);

        var results = await FlushAsync();
        await Task.WhenAll(services.Select(StopAsync));

        Assert.Equal(2, results.Count);
        Assert.All(results, result => Assert.Null(result.Diagnostic));
        Assert.Single(results, result => result.Snapshot!.Hits.Any(hits => hits.Trace == trace));
        Assert.Single(results, result => result.Snapshot!.Hits.Any(hits => hits.Method == method.Method && hits.Indices.SequenceEqual([1])));
    }

    [Fact]
    public async Task A_capture_that_reached_its_limit_says_so_and_keeps_what_it_has()
    {
        var service = Serve(() => new StatementCapture([_source.Name], new CaptureLimits(Payloads: 1)));
        var first = await RequestAsync("first request", takeBranch: true);
        await RequestAsync("second request", takeBranch: true);
        var result = Assert.Single(await FlushAsync());
        await StopAsync(service);

        Assert.Equal(first, Assert.Single(result.Snapshot!.Hits).Trace);
        Assert.Contains("Capture limit reached", Assert.Single(result.Snapshot.Diagnostics), StringComparison.Ordinal);
    }

    [Fact]
    public async Task An_answer_that_cannot_be_published_at_first_arrives_complete()
    {
        var service = Serve(Attached);
        var trace = await RequestAsync("request", takeBranch: true);
        var instance = Path.GetFileNameWithoutExtension(Assert.Single(await WaitForFilesAsync("*.ready", 1)));
        // A directory in the answer's place stops the rename on every platform.
        var blocked = Directory.CreateDirectory(Path.Combine(Exchange, instance + ".final"));

        var flush = FlushAsync();
        await WaitForFilesAsync(instance + ".final.tmp", 1);
        await Task.Delay(TimeSpan.FromMilliseconds(300), TestContext.Current.CancellationToken);
        blocked.Delete();
        var result = Assert.Single(await flush);
        await StopAsync(service);

        Assert.Null(result.Diagnostic);
        Assert.Equal(trace, Assert.Single(result.Snapshot!.Hits).Trace);
    }

    [Fact]
    public async Task An_unchanged_checkpoint_is_not_written_again()
    {
        var clock = new SkippingClock();
        using var writer = new ServiceCheckpointWriter(Exchange, Attached, clock);
        await RequestAsync("first request", takeBranch: true);
        Assert.True(await CheckpointIsWrittenAsync());
        Assert.False(await CheckpointIsWrittenAsync());

        await RequestAsync("second request", takeBranch: true);
        Assert.True(await CheckpointIsWrittenAsync());

        async Task<bool> CheckpointIsWrittenAsync()
        {
            foreach (var file in Directory.GetFiles(Exchange, "*.json")) { File.Delete(file); }
            clock.Skip(ServiceCheckpointWriter.Interval);
            await writer.StepAsync(TestContext.Current.CancellationToken);
            return Directory.GetFiles(Exchange, "*.json").Length == 1;
        }
    }

    [Fact]
    public async Task The_service_stops_capturing_when_the_directory_is_gone()
    {
        var service = Serve(Attached);
        // The first checkpoint is complete: no file in the directory is open any more.
        await WaitForFilesAsync("*.json", 1);
        Directory.Move(Exchange, Exchange + "-gone");

        await service.WaitAsync(Patience, TestContext.Current.CancellationToken);
    }

    private StatementCapture Attached() => new([_source.Name]);

    private Task Serve(Func<StatementCapture> open) => ServiceCapture.ServeAsync(Exchange, open, TimeProvider.System, _stop.Token);

    private async Task StopAsync(Task service)
    {
        await _stop.CancelAsync();
        await service.WaitAsync(Patience, TestContext.Current.CancellationToken);
    }

    private Task<List<ResourceResult>> FlushAsync() => ServiceCheckpointReader.FlushAsync("api", Exchange, Patience);

    /// <summary>Runs the measured code under an activity of its own and returns the trace.</summary>
    private async Task<string> RequestAsync(string name, bool takeBranch)
    {
        Activity.Current = null;
        using var activity = _source.StartActivity(name) ?? throw new InvalidOperationException("Nothing is capturing.");
        await TraceFixture.Subject.ExerciseAsync(takeBranch, Task.CompletedTask);
        return activity.TraceId.ToString();
    }

    private async Task<string[]> WaitForFilesAsync(string pattern, int count)
    {
        var waited = Stopwatch.StartNew();
        while (true)
        {
            var files = Directory.GetFiles(Exchange, pattern);
            if (files.Length >= count) { return files; }
            Assert.True(waited.Elapsed < Patience, $"No {pattern} appeared.");
            await Task.Delay(TimeSpan.FromMilliseconds(20), TestContext.Current.CancellationToken);
        }
    }

    private sealed class SkippingClock : TimeProvider
    {
        private TimeSpan _skipped;
        public void Skip(TimeSpan time) => _skipped += time;
        public override DateTimeOffset GetUtcNow() => base.GetUtcNow() + _skipped;
    }
}
