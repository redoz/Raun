using System.Runtime.InteropServices;
using System.Text.Json;
using System.Text.Encodings.Web;
using Raun.Reporting.Coverage;
using Raun.Reporting;

namespace Raun.Reporting.Html;

/// <summary>
/// Subscribes to the run-event stream, accumulates the <see cref="HtmlReportModel"/>, and on
/// <see cref="RunFinished"/> renders the embedded template with the model's JSON and writes one
/// self-contained HTML file. Best-effort I/O: a write failure propagates out of
/// <see cref="OnRunFinishedAsync"/> so the <see cref="RunEventBus"/> records it in
/// <see cref="RunEventBus.Failures"/> and the host logs it — a broken report must never fail
/// the run. A host constructs one when the report was asked for (under Microsoft.Testing.Platform,
/// <c>--report-html</c>).
/// </summary>
public sealed class HtmlReportSink : RunEventSink
{
    private static readonly JsonSerializerOptions SerializerOptions =
        new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping,
        };

    private readonly string _path;
    private readonly TimeProvider _timeProvider;
    private readonly HtmlReportModelBuilder _builder;

    private readonly object _gate = new();
    private HtmlReportModel? _model;
    private ReportCoverage? _coverage;
    private IReadOnlyList<ReportStatementResource>? _statementCoverage;
    private Task _lastWrite = Task.CompletedTask;

    public HtmlReportSink(string path, TimeProvider timeProvider) : this(path, timeProvider, false) { }

    public HtmlReportSink(string path, TimeProvider timeProvider, bool coverageRequested) : this(path, timeProvider, coverageRequested, null) { }

    /// <summary>Creates a report sink with optional repository source links.</summary>
    public HtmlReportSink(string path, TimeProvider timeProvider, bool coverageRequested, HtmlReportSourceOptions? sourceOptions)
    {
        sourceOptions?.Validate();
        _builder = new HtmlReportModelBuilder(sourceOptions);
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(timeProvider);
        _coverage = coverageRequested ? new ReportCoverage() : null;
        _path = path;
        _timeProvider = timeProvider;
    }

    /// <summary>Whether the report includes the data captured with each resource. On by default; Raun does
    /// not redact it.</summary>
    public bool IncludeSnapshots { get => _builder.IncludeSnapshots; init => _builder.IncludeSnapshots = value; }

    protected override ValueTask OnRunStartedAsync(RunStarted e)
    {
        _builder.OnRunStarted(e.Scenarios);
        return default;
    }

    protected override ValueTask OnScenarioStartedAsync(ScenarioStarted e)
    {
        _builder.OnScenarioStarted(e.Definition, e.Waited, e.WaitedFor);
        return default;
    }

    protected override ValueTask OnStepStartedAsync(StepStarted e)
    {
        _builder.OnStepStarted(e.Definition, e.Context, _timeProvider.GetUtcNow());
        return default;
    }

    protected override ValueTask OnStepFinishedAsync(StepFinished e)
    {
        _builder.OnStepFinished(e.Definition, e.Result);
        return default;
    }

    protected override ValueTask OnScenarioFinishedAsync(ScenarioFinished e)
    {
        _builder.OnScenarioFinished(e.Definition);
        return default;
    }

    protected override ValueTask OnRunFinishedAsync(RunFinished e)
    {
        lock (_gate)
        {
            var now = _timeProvider.GetUtcNow();
            foreach (var step in e.Unannounced)
            {
                _builder.OnStepStarted(step.Definition, step.Context, now);
            }

            _model = _builder.Build(now.UtcDateTime.ToString("O"), e.AbortReason is null ? null : now) with
            {
                Aborted = e.AbortReason,
                Faults = e.Faults.Count == 0 ? null : e.Faults.Select(fault => fault.Message).ToList(),
                NotRun = e.NotRun is null ? null : Describe(e.NotRun),
            };
            return new ValueTask(QueueWrite(CancellationToken.None));
        }
    }

    private static string Describe(ScenariosNotRun notRun)
        => string.Create(System.Globalization.CultureInfo.InvariantCulture, $"{notRun.Count} of {notRun.Selected} scenarios did not run: ")
            + (notRun.Cause == RunStopCause.Canceled
                ? "the run was cancelled."
                : "the run was asked to stop, as --maximum-failed-tests does.");

    /// <summary>Enriches the retained run, or retains coverage until the run finishes.</summary>
    public Task SetCoverageAsync(ReportCoverage coverage, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(coverage);
        lock (_gate)
        {
            _coverage = coverage;
            return _model is null ? Task.CompletedTask : QueueWrite(cancellationToken);
        }
    }

    /// <summary>Adds trace-correlated statement hits independently of whole-run branch coverage.</summary>
    public Task SetStatementCoverageAsync(IReadOnlyList<ReportStatementResource> resources)
    {
        ArgumentNullException.ThrowIfNull(resources);
        lock (_gate)
        {
            _statementCoverage = resources;
            return _model is null ? Task.CompletedTask : QueueWrite(CancellationToken.None);
        }
    }

    /// <summary>Enriches a completed report when a collector publishes from the controller process.</summary>
    public static async Task EnrichFileAsync(string path, ReportCoverage coverage, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrEmpty(path);
        ArgumentNullException.ThrowIfNull(coverage);
        // Spliced as bytes: a large model is neither decoded nor built up again to add one property.
        var html = await HtmlReportWriter.WhenUnlockedAsync(() => File.ReadAllBytesAsync(path, cancellationToken), cancellationToken).ConfigureAwait(false);
        var markerStart = html.AsSpan().IndexOf(ModelStart);
        if (markerStart < 0) { throw new InvalidDataException("The file does not contain a Raun report payload."); }
        var start = markerStart + ModelStart.Length;
        var length = html.AsSpan(start).IndexOf("</script>"u8);
        if (length < 0) { throw new InvalidDataException("The Raun report payload is incomplete."); }
        using var payload = JsonDocument.Parse(html.AsMemory(start, length));
        if (payload.RootElement.ValueKind != JsonValueKind.Object) { throw new InvalidDataException("The Raun report payload must be an object."); }
        await HtmlReportWriter.WriteAsync(path, async stream =>
        {
            await stream.WriteAsync(html.AsMemory(0, start), cancellationToken).ConfigureAwait(false);
            var json = new EmbeddedJsonStream(stream);
            await using (json.ConfigureAwait(false))
            {
                WriteOtherProperties(json, payload.RootElement);
                await JsonSerializer.SerializeAsync(json, coverage, SerializerOptions, cancellationToken).ConfigureAwait(false);
                await json.WriteAsync("}"u8.ToArray(), cancellationToken).ConfigureAwait(false);
            }
            await stream.WriteAsync(html.AsMemory(start + length), cancellationToken).ConfigureAwait(false);
        }).ConfigureAwait(false);
    }

    private static ReadOnlySpan<byte> ModelStart => "<script id=\"model\" type=\"application/json\">"u8;

    /// <summary>Opens the object, copies every property but the coverage, and names the coverage to come.</summary>
    private static void WriteOtherProperties(Stream json, JsonElement model)
    {
        json.Write("{"u8);
        foreach (var property in model.EnumerateObject().Where(property => !property.NameEquals("coverage"u8)))
        {
            json.Write("\""u8);
            json.Write(JsonMarshal.GetRawUtf8PropertyName(property));
            json.Write("\":"u8);
            json.Write(JsonMarshal.GetRawUtf8Value(property.Value));
            json.Write(","u8);
        }
        json.Write("\"coverage\":"u8);
    }

    private Task QueueWrite(CancellationToken cancellationToken)
    {
        var previous = _lastWrite;
        var completion = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        _lastWrite = completion.Task;
        return WriteAsync(previous, completion, _model! with { Coverage = _coverage, StatementCoverage = _statementCoverage }, cancellationToken);
    }

    private async Task WriteAsync(Task previous, TaskCompletionSource completion, HtmlReportModel model, CancellationToken cancellationToken)
    {
        try
        {
            await previous.ConfigureAwait(false);
            await HtmlReportWriter.WriteAsync(_path, async stream =>
            {
                await stream.WriteAsync(HtmlReportTemplate.BeforeModel, cancellationToken).ConfigureAwait(false);
                var json = new EmbeddedJsonStream(stream);
                await using (json.ConfigureAwait(false))
                {
                    await JsonSerializer.SerializeAsync(json, model, SerializerOptions, cancellationToken).ConfigureAwait(false);
                }
                await stream.WriteAsync(HtmlReportTemplate.AfterModel, cancellationToken).ConfigureAwait(false);
            }).ConfigureAwait(false);
        }
        finally
        {
            // The queue baton always completes, so a failed write cannot poison a later update.
            completion.TrySetResult();
        }
    }
}
