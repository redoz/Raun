using System.Diagnostics.CodeAnalysis;
using Microsoft.Testing.Platform.Extensions.OutputDevice;
using Microsoft.Testing.Platform.OutputDevice;

namespace Raun.Mtp.Coverage;

/// <summary>What coverage tells the person running the tests. Says nothing until it is connected.</summary>
internal sealed class CoverageConsole
{
    private IOutputDevice? _output;
    private IOutputDeviceDataProducer? _producer;

    public void Connect(IServiceProvider services, IOutputDeviceDataProducer producer)
    {
        _output = services.GetService(typeof(IOutputDevice)) as IOutputDevice;
        _producer = producer;
    }

    public Task SayAsync(string message) => DisplayAsync(new TextOutputDeviceData("Raun: " + message));

    public Task WarnAsync(string message) => DisplayAsync(new WarningMessageOutputDeviceData("Raun: " + message));

    [SuppressMessage("Design", "CA1031:Do not catch general exception types", Justification = "A message that cannot be shown must not cost the run its coverage or its exit code.")]
    private async Task DisplayAsync(IOutputDeviceData message)
    {
        if (_output is null || _producer is null) { return; }
        try { await _output.DisplayAsync(_producer, message, CancellationToken.None).ConfigureAwait(false); }
        catch (Exception error) { Raun.Diagnostics.DebugTrace.Write("coverage-console-failure", error.ToString()); }
    }
}
