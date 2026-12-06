using System.Diagnostics;
using System.Reflection;
using Xunit;

namespace Raun.Mtp.Test;

/// <summary>Runs the RunFailureHost fixture, a real Microsoft.Testing.Platform host, in a process of its own.</summary>
internal static class RunFailureHostProcess
{
    public static async Task<(int ExitCode, string Output, string Error)> RunAsync(
        string? resultsDirectory = null, string[]? arguments = null, Dictionary<string, string>? environment = null)
    {
        var root = new DirectoryInfo(AppContext.BaseDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "Raun.slnx"))) root = root.Parent;
        Assert.NotNull(root);
        var configuration = typeof(RunFailureHostProcess).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;
        var start = new ProcessStartInfo("dotnet")
        {
            UseShellExecute = false, CreateNoWindow = true,
            RedirectStandardOutput = true, RedirectStandardError = true,
        };
        start.ArgumentList.Add(Path.Combine(root.FullName, "test", "Fixtures", "RunFailureHost", "bin", configuration, "net10.0", "RunFailureHost.dll"));
        start.ArgumentList.Add("--no-ansi");
        start.ArgumentList.Add("--results-directory");
        start.ArgumentList.Add(resultsDirectory ?? Path.Combine(Path.GetTempPath(), "raun-run-failure-host", Guid.NewGuid().ToString("N")));
        foreach (var argument in arguments ?? [])
        {
            start.ArgumentList.Add(argument);
        }

        // The platform localizes its output; the assertions read the English text.
        start.Environment["DOTNET_CLI_UI_LANGUAGE"] = "en";
        foreach (var (name, value) in environment ?? [])
        {
            start.Environment[name] = value;
        }

        using var process = Process.Start(start)!;
        var output = process.StandardOutput.ReadToEndAsync();
        var error = process.StandardError.ReadToEndAsync();
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(60));
        try
        {
            await process.WaitForExitAsync(deadline.Token);
            return (process.ExitCode, await output, await error);
        }
        finally
        {
            if (!process.HasExited)
            {
                process.Kill(entireProcessTree: true);
                await process.WaitForExitAsync();
            }
        }
    }
}
